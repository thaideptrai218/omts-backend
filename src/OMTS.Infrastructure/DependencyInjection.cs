using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OMTS.Application.Features.Verification;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Addresses;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Interfaces.Ocr;
using OMTS.Application.Common.Interfaces.Payments;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Interfaces.Reports;
using OMTS.Application.Common.Interfaces.Storage;
using OMTS.Application.Features.Cultivation.Cycles;
using OMTS.Application.Features.Notifications;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Application.Features.Sales.PurchaseRequests;
using OMTS.Application.Features.Sales.QualityClaims;
using OMTS.Application.Features.Traceability.Origin;
using OMTS.Infrastructure.AddressLookup;
using OMTS.Infrastructure.Bootstrap;
using OMTS.Infrastructure.HealthChecks;
using OMTS.Infrastructure.Identity;
using OMTS.Infrastructure.Identity.Revocation;
using OMTS.Infrastructure.Jobs;
using OMTS.Infrastructure.Messaging;
using OMTS.Infrastructure.Messaging.Fakes;
using OMTS.Infrastructure.Ocr;
using OMTS.Infrastructure.Ocr.Gemini;
using OMTS.Infrastructure.Ocr.Qwen;
using OMTS.Application.Features.Farming.Rafts.FormScan;
using OMTS.Application.Features.Farming.Zones.BoundaryScan;
using OMTS.Infrastructure.Payments;
using OMTS.Infrastructure.Payments.Checkout;
using OMTS.Infrastructure.Persistence;
using OMTS.Infrastructure.Persistence.Interceptors;
using OMTS.Infrastructure.Persistence.Queries;
using OMTS.Infrastructure.Persistence.Repositories;
using OMTS.Infrastructure.Persistence.Repositories.Sales;
using OMTS.Infrastructure.Persistence.Repositories.Workforce;
using OMTS.Infrastructure.Persistence.Seed;
using OMTS.Infrastructure.Reports;
using OMTS.Infrastructure.Storage;
using OMTS.Infrastructure.Zalo;
using StackExchange.Redis;

namespace OMTS.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "OmtsDb";

    /// <summary>Registers persistence and external adapters.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<PermissionCacheInvalidationInterceptor>();
        services.AddSingleton<SessionRevocationInterceptor>();
        // Scoped (it reads the current user): works because AddDbContext builds the options per scope.
        // Switching to DbContext pooling or a context factory would need another way to pass the user.
        services.AddScoped<AuditableEntityStampInterceptor>();
        services.AddScoped<PushOutboxInterceptor>();
        services.AddDbContext<OmtsDbContext>((provider, options) =>
        {
            options.AddOmtsInterceptors(provider);

            // Resolved lazily so the API can start (e.g. /health, tests) before a database is configured.
            var connectionString = configuration.GetConnectionString(ConnectionStringName);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    $"Connection string '{ConnectionStringName}' is not set. " +
                    $"Run: dotnet user-secrets set \"ConnectionStrings:{ConnectionStringName}\" \"<value>\" --project src/OMTS.Api");
            }

            options.UseSqlServer(connectionString);
        });
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IDocumentNumberAllocator, DocumentNumberAllocator>();
        services.AddScoped<IAccountRepository, AccountRepository>();
        services.AddScoped<IWorkDayPlanRepository, WorkDayPlanRepository>();
        services.AddScoped<ILoginSessionRepository, LoginSessionRepository>();
        services.AddScoped<IAccessGrantRepository, AccessGrantRepository>();
        services.AddScoped<IFarmingZoneRepository, FarmingZoneRepository>();
        services.AddScoped<IAuditEventRepository, AuditEventRepository>();
        services.AddScoped<IAuditEventQuery, AuditEventQuery>();
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<IRelatedRecordQuery, RelatedRecordQuery>();
        services.AddScoped<ISentInvoiceQrCodeQuery, SentInvoiceQrCodeQuery>();
        services.AddScoped<IZoneRecipientQuery, ZoneRecipientQuery>();
        services.AddScoped<IMandatorySmsRecipientQuery, MandatorySmsRecipientQuery>();
        services.AddScoped<INotificationZnsRecipientQuery, NotificationZnsRecipientQuery>();
        services.AddScoped<IVerificationCodeRepository, VerificationCodeRepository>();
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<ICustomerReferences, CustomerReferences>();
        services.AddScoped<ICustomerListQuery, CustomerListReader>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IPurchaseRequestRepository, PurchaseRequestRepository>();
        services.AddScoped<ICooperativeOwnerQuery, CooperativeOwnerQuery>();
        services.AddScoped<ICooperativeRepository, CooperativeRepository>();
        services.AddScoped<ILandingRepository, LandingRepository>();
        services.AddScoped<IEmployeeRepository, EmployeeRepository>();
        services.AddScoped<ISalesProductRepository, SalesProductRepository>();
        services.AddScoped<IEmployeeWorkRecords, EmployeeWorkRecords>();
        services.AddScoped<IEmployeeEndingReader, EmployeeEndingReader>();
        services.AddScoped<IJobTypeRepository, JobTypeRepository>();
        services.AddScoped<IEmployeeSalaryRepository, EmployeeSalaryRepository>();
        services.AddScoped<IAttendanceSettingsRepository, AttendanceSettingsRepository>();
        services.AddScoped<IWorkShiftRepository, WorkShiftRepository>();
        services.AddScoped<IPayrollRepository, PayrollRepository>();
        services.AddScoped<IPayrollSheetRepository, PayrollSheetRepository>();
        services.AddScoped<IPayrollWorkReader, PayrollWorkReader>();
        services.AddScoped<IWagePaymentRepository, WagePaymentRepository>();
        services.AddScoped<IPayrollReader, PayrollReader>();
        services.AddScoped<IWorkAssignmentRepository, WorkAssignmentRepository>();
        services.AddScoped<IAttendanceRepository, AttendanceRepository>();
        services.AddScoped<IAttendanceSheetRepository, AttendanceSheetRepository>();
        services.AddScoped<IAttendanceSessionRepository, AttendanceSessionRepository>();
        services.AddScoped<IEmployeeRequestRepository, EmployeeRequestRepository>();
        services.AddScoped<IWorkEmployeeReader, WorkEmployeeReader>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IRaftRepository, RaftRepository>();
        services.AddScoped<ILaneIncidentRepository, LaneIncidentRepository>();
        services.AddScoped<ILaneProgressRepository, LaneProgressRepository>();
        services.AddScoped<INurseryBatchRepository, NurseryBatchRepository>();
        services.AddScoped<ICultivationCycleRepository, CultivationCycleRepository>();
        services.AddScoped<ICultivationLogRepository, CultivationLogRepository>();
        services.AddScoped<IMaterialUsageRepository, MaterialUsageRepository>();
        services.AddScoped<ISeedingRecordRepository, SeedingRecordRepository>();
        services.AddScoped<IHarvestLotRepository, HarvestLotRepository>();
        services.AddScoped<IRecordEmployeeStore, RecordEmployeeStore>();
        services.AddScoped<IHarvestLotSalesQuery, HarvestLotSalesQuery>();
        services.AddScoped<IHarvestLotReferenceQuery, HarvestLotReferenceQuery>();
        services.AddScoped<ILotTraceQuery, LotTraceQuery>();
        services.AddScoped<IProvenancePageQuery, ProvenancePageQuery>();
        services.AddScoped<IWithdrawalNoticeQuery, WithdrawalNoticeQuery>();
        services.AddScoped<IPurchaseRequestFulfilment, PurchaseRequestFulfilmentQuery>();
        services.AddScoped<IQualityClaimRepository, QualityClaimRepository>();
        services.AddScoped<IInvoiceSalesReturnCheck, InvoiceSalesReturnCheck>();
        services.AddScoped<ISalesReturnRepository, SalesReturnRepository>();
        services.AddScoped<ISalesPriceAdjustmentRepository, SalesPriceAdjustmentRepository>();
        services.AddScoped<ISalesInvoiceRepository, SalesInvoiceRepository>();
        services.AddScoped<ISalesInvoiceSearchReader, SalesInvoiceSearchReader>();
        services.AddScoped<IOperationsDashboardQuery, OperationsDashboardQuery>();
        services.AddScoped<ICustomerPaymentRepository, CustomerPaymentRepository>();
        services.AddScoped<ICustomerDebtAdjustmentRepository, CustomerDebtAdjustmentRepository>();
        services.AddScoped<IPendingSaleRepository, PendingSaleRepository>();
        services.AddScoped<ITraderCheckoutRepository, TraderCheckoutRepository>();
        services.AddOptions<ProvenanceOptions>()
            .Bind(configuration.GetSection(ProvenanceOptions.SectionName))
            .Validate(o => o.HasWebAddress(), ProvenanceOptions.InvalidPublicBaseUrl)
            .ValidateOnStart();
        services.AddScoped<ICustomerDebtQuery, CustomerDebtQuery>();
        services.AddScoped<ISalesPerformanceQuery, SalesPerformanceQuery>();
        services.AddScoped<IProductStockReportQuery, ProductStockReportQuery>();
        services.AddScoped<IPurchaseReportQuery, PurchaseReportQuery>();
        services.AddScoped<IEndOfDayReportQuery, EndOfDayReportQuery>();
        services.AddScoped<IFinancialReportQuery, FinancialReportQuery>();
        services.AddScoped<IPriceTrendsQuery, PriceTrendsQuery>();
        services.AddScoped<IPostSaleIssuesQuery, PostSaleIssuesQuery>();
        services.AddScoped<IReportFilterLookup, ReportFilterLookup>();
        services.AddScoped<SeedLotRepository>();
        services.AddScoped<ISeedLotRepository>(provider => provider.GetRequiredService<SeedLotRepository>());
        services.AddScoped<ISeedLotUsageQuery>(provider => provider.GetRequiredService<SeedLotRepository>());
        services.AddScoped<ISeedLotRegisterQuery, SeedLotRegisterQuery>();
        services.AddScoped<ICultivationCycleQuery, CultivationCycleQuery>();
        services.AddScoped<IZoneLicenseRepository, ZoneLicenseRepository>();
        services.AddScoped<IRaftMaterialCostQuery, RaftMaterialCostQuery>();
        services.AddScoped<IStoredFileReferenceQuery, StoredFileReferenceQuery>();
        services.AddScoped<ISupplierRepository, SupplierRepository>();
        services.AddScoped<IFarmingInputItemRepository, FarmingInputItemRepository>();
        services.AddScoped<IProductStockRepository, ProductStockRepository>();
        services.AddScoped<IProductCategoryRepository, ProductCategoryRepository>();
        services.AddScoped<IProductListQuery, ProductListReader>();
        services.AddScoped<IProductDisposalRepository, ProductDisposalRepository>();
        services.AddScoped<ISalesOrderRepository, SalesOrderRepository>();
        services.AddScoped<IHarvestPlanRepository, HarvestPlanRepository>();
        services.AddScoped<IInputStockRepository, InputStockRepository>();
        services.AddScoped<IInputUnitRepository, InputUnitRepository>();
        services.AddScoped<IInputItemCategoryRepository, InputItemCategoryRepository>();
        services.AddScoped<IVatRateRepository, VatRateRepository>();
        services.AddScoped<IInputItemListQuery, InputItemListReader>();
        services.AddScoped<IInputIssueRepository, InputIssueRepository>();
        services.AddScoped<IInputIssueTypeRepository, InputIssueTypeRepository>();
        services.AddScoped<IInputMovementQuery, InputMovementReader>();
        services.AddScoped<IPurchaseReceiptRepository, PurchaseReceiptRepository>();
        services.AddScoped<ISupplierPaymentRepository, SupplierPaymentRepository>();
        services.AddScoped<IPurchaseDocumentCodeQuery, PurchaseDocumentCodeQuery>();
        services.AddScoped<ISupplierDebtQuery, SupplierDebtQuery>();
        services.AddScoped<ICashAccountRepository, CashAccountRepository>();
        services.AddScoped<ICashVoucherTypeRepository, CashVoucherTypeRepository>();
        services.AddScoped<ICashVoucherRepository, CashVoucherRepository>();
        services.AddScoped<ICashPartyRepository, CashPartyRepository>();
        services.AddScoped<ICashBookQuery, CashBookReader>();
        services.AddScoped<IWaterMeasurementRepository, WaterMeasurementRepository>();
        services.AddSingleton<IStatusCatalog, StatusCatalog>();

        services.AddOptions<JwtOptions>().Bind(configuration.GetSection(JwtOptions.SectionName));
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddSessionRevocation(configuration);
        services.AddSingleton<IVerificationCodeHasher, HmacVerificationCodeHasher>();
        services.AddSingleton<IAttendanceQrCodes, HmacAttendanceQrCodes>();
        services.AddSingleton<IPlanAttendanceCodes, HmacPlanAttendanceCodes>();
        services.AddSingleton<IAttendanceDeviceHasher, HmacAttendanceDeviceHasher>();
        services.AddOptions<VerificationLimitOptions>().Bind(configuration.GetSection(VerificationLimitOptions.SectionName));
        services.AddOptions<OMTS.Application.Features.Purchasing.Payments.SupplierSmsBudgetOptions>().Bind(configuration.GetSection(OMTS.Application.Features.Purchasing.Payments.SupplierSmsBudgetOptions.SectionName));
        services.AddSingleton<IPasswordHasher, PasswordHasher>();

        services.AddMessaging(configuration);
        services.AddFileStorage(configuration);
        services.AddOcr(configuration);
        services.AddZalo(configuration);
        services.AddPayments(configuration);
        services.AddCheckout(configuration);
        services.AddZalo(configuration);
        services.AddAddressLookup(configuration);
        services.AddSingleton<ISpreadsheetWriter, ClosedXmlSpreadsheetWriter>();
        services.AddSingleton<ISpreadsheetReader, ClosedXmlSpreadsheetReader>();
        services.AddSingleton<IReportDocumentRenderer, ReportDocumentExcelRenderer>();
        services.AddSingleton<IReportDocumentRenderer, ReportDocumentPdfRenderer>();

        services.AddScoped<AddressCodeBackfill>();
        services.AddScoped<RetiredSeasonalPasswordCleanup>();
        services.AddScoped<DeploymentBootstrapper>();
        services.AddScoped<OwnerPasswordReset>();

        // FARM-03 expiring zone license reminder (formerly JOB-06)
        services.AddOptions<ZoneLicenseReminderOptions>().Bind(configuration.GetSection(ZoneLicenseReminderOptions.SectionName));
        services.AddSingleton<ZoneLicenseReminderJob>();
        services.AddHostedService<ZoneLicenseReminderHostedService>();

        // Overdue water measurement reminder (formerly JOB-05)
        services.AddOptions<WaterMeasurementOverdueOptions>().Bind(configuration.GetSection(WaterMeasurementOverdueOptions.SectionName));
        services.AddSingleton<WaterMeasurementOverdueJob>();
        services.AddHostedService<WaterMeasurementOverdueHostedService>();

        // Work-day plans: the check-in and recording gates (on unless WorkPlans:RequirePlan is false)
        services.AddOptions<OMTS.Application.Features.WorkDayPlans.WorkPlanOptions>().Bind(configuration.GetSection(OMTS.Application.Features.WorkDayPlans.WorkPlanOptions.SectionName));

        // LABOR-01: Left from the day after the last working day
        services.AddOptions<EmploymentEndOptions>().Bind(configuration.GetSection(EmploymentEndOptions.SectionName));
        services.AddSingleton<EmploymentEndJob>();
        services.AddHostedService<EmploymentEndHostedService>();

        // GFR-05: harvest lots still for sale after the days before automatic close, and the warning the day before
        services.AddOptions<HarvestLotAutoCloseOptions>().Bind(configuration.GetSection(HarvestLotAutoCloseOptions.SectionName));
        services.AddSingleton<HarvestLotAutoCloseJob>();
        // Council of 03/11 (PM answer 12/11/2026): the sales awaiting a VietQR transfer are stopped at the end of the business day, by the hosted service just before the close check
        services.AddSingleton<PendingSaleEndOfDayStopJob>();
        services.AddSingleton<OMTS.Application.Features.Harvest.IHarvestAutoCloseSchedule, HarvestAutoCloseSchedule>();
        services.AddHostedService<HarvestLotAutoCloseHostedService>();

        // Raft photos, license files, cover photos and certificate files no record points to (cooperative logos are never touched)
        services.AddOptions<OrphanFileCleanupOptions>()
            .Bind(configuration.GetSection(OrphanFileCleanupOptions.SectionName))
            .Validate(o => o.GracePeriod >= OrphanFileCleanupOptions.MinimumGracePeriod, $"{OrphanFileCleanupOptions.SectionName}:GracePeriod must be at least 01:00:00.")
            .ValidateOnStart();
        services.AddSingleton<OrphanFileCleanupJob>();
        services.AddHostedService<OrphanFileCleanupHostedService>();

        // The coordinates of attendance sessions and scans do not outlive 90 days (the distance stays)
        services.AddOptions<AttendanceCoordinateCleanupOptions>()
            .Bind(configuration.GetSection(AttendanceCoordinateCleanupOptions.SectionName))
            .Validate(o => o.Retention >= AttendanceCoordinateCleanupOptions.MinimumRetention, $"{AttendanceCoordinateCleanupOptions.SectionName}:Retention must be at least 7.00:00:00.")
            .ValidateOnStart();
        services.AddSingleton<AttendanceCoordinateCleanupJob>();
        services.AddHostedService<AttendanceCoordinateCleanupHostedService>();

        // Sessions that expired or were revoked long ago (and the device, address and browser they carry)
        services.AddOptions<LoginSessionCleanupOptions>()
            .Bind(configuration.GetSection(LoginSessionCleanupOptions.SectionName))
            .Validate(o => o.Retention >= LoginSessionCleanupOptions.MinimumRetention, $"{LoginSessionCleanupOptions.SectionName}:Retention must be at least 1.00:00:00.")
            .ValidateOnStart();
        services.AddSingleton<LoginSessionCleanupJob>();
        services.AddHostedService<LoginSessionCleanupHostedService>();

        // Invitations to a work-day plan that were not answered before their deadline expire, every minute
        services.AddOptions<WorkDayPlanExpiryOptions>().Bind(configuration.GetSection(WorkDayPlanExpiryOptions.SectionName));
        services.AddSingleton<WorkDayPlanExpiryJob>();
        services.AddHostedService<WorkDayPlanExpiryHostedService>();
        services.AddHealthChecks().AddReadinessChecks();

        return services;
    }

    /// <summary>
    /// Interceptors every <see cref="OmtsDbContext"/> needs (audit stamps, permission cache invalidation,
    /// push after commit); also used by tests that swap the database provider.
    /// </summary>
    public static DbContextOptionsBuilder AddOmtsInterceptors(this DbContextOptionsBuilder options, IServiceProvider provider) =>
        options.AddInterceptors(
            provider.GetRequiredService<AuditableEntityStampInterceptor>(),
            provider.GetRequiredService<PermissionCacheInvalidationInterceptor>(),
            provider.GetRequiredService<SessionRevocationInterceptor>(),
            provider.GetRequiredService<PushOutboxInterceptor>());

    // Redis or the database is picked when first resolved, from the final configuration. Without a Redis connection
    // string (and with Mode=Sql) nothing connects to Redis and every request is checked against the database.
    private static void AddSessionRevocation(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SessionRevocationOptions>()
            .Bind(configuration.GetSection(SessionRevocationOptions.SectionName))
            .Configure(o => o.RedisConnectionString = configuration.GetConnectionString(SessionRevocationOptions.RedisConnectionStringName))
            .Validate(o => o.IsValid(out _), $"Invalid {SessionRevocationOptions.SectionName} configuration; see the README.")
            .ValidateOnStart();

        services.AddSingleton<RevocationSweepSignal>();
        services.AddSingleton<RedisCircuitBreaker>();
        services.AddSingleton<IConnectionMultiplexer>(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<SessionRevocationOptions>>().Value;
            var redis = ConfigurationOptions.Parse(settings.RedisConnectionString!);
            // Never fail the host because Redis is down, and never queue commands for a Redis that is not there.
            redis.AbortOnConnectFail = false;
            redis.BacklogPolicy = BacklogPolicy.FailFast;
            redis.ConnectTimeout = (int)Math.Max(settings.CommandTimeout.TotalMilliseconds, 2000);
            redis.SyncTimeout = (int)settings.CommandTimeout.TotalMilliseconds;
            redis.AsyncTimeout = (int)settings.CommandTimeout.TotalMilliseconds;
            return ConnectionMultiplexer.Connect(redis);
        });
        services.AddSingleton<RedisSessionRevocationStore>();
        services.AddSingleton<SqlSessionRevocationStore>();
        services.AddSingleton<ISessionRevocationStore>(provider => provider.GetRequiredService<IOptions<SessionRevocationOptions>>().Value.UseRedis
            ? provider.GetRequiredService<RedisSessionRevocationStore>()
            : provider.GetRequiredService<SqlSessionRevocationStore>());
        services.AddHostedService<SessionRevocationSweeper>();
    }

    // Providers are picked when first resolved, from the final configuration (tests and environments
    // override it after this method runs).
    private static void AddMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<EmailOptions>().Bind(configuration.GetSection(EmailOptions.SectionName));
        services.AddOptions<SmsOptions>()
            .Bind(configuration.GetSection(SmsOptions.SectionName))
            .Validate(
                o => o.MandatoryTimeoutSeconds is >= SmsOptions.MinMandatoryTimeoutSeconds and <= SmsOptions.MaxMandatoryTimeoutSeconds,
                $"{SmsOptions.SectionName}:MandatoryTimeoutSeconds must be from {SmsOptions.MinMandatoryTimeoutSeconds} to {SmsOptions.MaxMandatoryTimeoutSeconds}.")
            .ValidateOnStart();
        services.AddOptions<PushOptions>().Bind(configuration.GetSection(PushOptions.SectionName));

        services.AddSingleton<FakeEmailSender>();
        services.AddSingleton<FakeSmsSender>();
        services.AddSingleton<FakePushSender>();
        services.AddSingleton<SmtpEmailSender>();

        services.AddSingleton<IEmailSender>(provider => provider.GetRequiredService<IOptions<EmailOptions>>().Value.Provider switch
        {
            EmailOptions.FakeProvider => provider.GetRequiredService<FakeEmailSender>(),
            EmailOptions.SmtpProvider => provider.GetRequiredService<SmtpEmailSender>(),
            var other => throw UnknownProvider(EmailOptions.SectionName, other),
        });
        // Only a fake exists for SMS until its provider ticket; push goes out through ZNS (Zns). The fakes are configured for Development
        // only; elsewhere the default "None" fails every send, so nothing pretends a code or alert was delivered.
        services.AddSingleton<ISmsSender>(provider => provider.GetRequiredService<IOptions<SmsOptions>>().Value.Provider switch
        {
            SmsOptions.FakeProvider => provider.GetRequiredService<FakeSmsSender>(),
            SmsOptions.NoneProvider => ActivatorUtilities.CreateInstance<UnconfiguredSmsSender>(provider),
            var other => throw UnknownProvider(SmsOptions.SectionName, other),
        });
        services.AddSingleton<ITraderMessageSender, SmsTraderMessageSender>();
        services.AddSingleton<IPushSender>(provider => provider.GetRequiredService<IOptions<PushOptions>>().Value.Provider switch
        {
            PushOptions.FakeProvider => provider.GetRequiredService<FakePushSender>(),
            PushOptions.NoneProvider => ActivatorUtilities.CreateInstance<UnconfiguredPushSender>(provider),
            PushOptions.ZnsProvider => ActivatorUtilities.CreateInstance<ZnsPushSender>(provider),
            var other => throw UnknownProvider(PushOptions.SectionName, other),
        });

        services.AddScoped<PushOutbox>();
        services.AddScoped<IPushOutbox>(provider => provider.GetRequiredService<PushOutbox>());
        services.AddScoped<IMandatorySmsOutbox>(provider => provider.GetRequiredService<PushOutbox>());
        services.AddSingleton<MandatorySmsDelivery>();

        // Resolves the configured adapters at startup, so a configuration error stops the host right away.
        services.AddHostedService<ExternalServicesStartupCheck>();
    }

    private static void AddFileStorage(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<StorageOptions>().Bind(configuration.GetSection(StorageOptions.SectionName));
        services.AddSingleton<LocalFileUrlSigner>();
        services.AddSingleton<LocalFileStorage>();
        services.AddSingleton<AzureBlobFileStorage>();
        services.AddSingleton<R2FileStorage>();
        services.AddSingleton<IFileStorage>(provider => provider.GetRequiredService<IOptions<StorageOptions>>().Value.Provider switch
        {
            StorageOptions.LocalProvider => provider.GetRequiredService<LocalFileStorage>(),
            StorageOptions.AzureBlobProvider => provider.GetRequiredService<AzureBlobFileStorage>(),
            StorageOptions.R2Provider => provider.GetRequiredService<R2FileStorage>(),
            var other => throw UnknownProvider(StorageOptions.SectionName, other),
        });
    }

    private static void AddOcr(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OcrOptions>()
            .Bind(configuration.GetSection(OcrOptions.SectionName))
            // The recognizer waits the meter reader's timeout plus 2 s, so the client's own timeout (the whole fallback chain's budget) fires first and answers TIMEOUT.
            .Configure<IOptions<OcrProviderOptions>>((ocr, provider) =>
            {
                if (provider.Value.ReadsWithModel)
                {
                    ocr.TimeoutSeconds = (int)Math.Ceiling(provider.Value.MeterTimeoutSeconds) + 2;
                }
            });
        services.AddOptions<OcrProviderOptions>().Bind(configuration.GetSection(OcrProviderOptions.SectionName));
        services.AddSingleton<FakeOcrService>();
        services.AddSingleton<NotConfiguredOcrService>();
        // The per-call timeout is the reader's (a linked token): the HttpClient's own 100 s must not cut a 90 s read short.
        // RedactLoggedHeaders: the default HttpClient logging writes request headers at Trace level; the API key header must never show.
        services.AddHttpClient<GeminiVisionClient>(http => http.Timeout = Timeout.InfiniteTimeSpan)
            .RedactLoggedHeaders(["x-goog-api-key"]);
        services.AddHttpClient<QwenVisionClient>(http => http.Timeout = Timeout.InfiniteTimeSpan)
            .RedactLoggedHeaders(["Authorization"]);
        // The vision client the readers use: Qwen when it is the provider; Gemini, followed by Qwen when Ocr:Fallback=Qwen, otherwise.
        // Transient: the typed HttpClients must not be kept.
        services.AddTransient<IGeminiVisionClient>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<OcrProviderOptions>>();
            if (options.Value.Provider == OcrProviderOptions.QwenProvider)
            {
                return provider.GetRequiredService<QwenVisionClient>();
            }

            var gemini = provider.GetRequiredService<GeminiVisionClient>();
            return options.Value.UsesQwenFallback
                ? new FallbackVisionClient(
                    gemini, OcrProviderOptions.GeminiProvider, provider.GetRequiredService<QwenVisionClient>(), OcrProviderOptions.QwenProvider,
                    options, provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<FallbackVisionClient>>())
                : gemini;
        });
        // Gemini or Qwen read with their APIs; Fake only in Development/tests. Unset or unknown fails closed: no readings,
        // MSG-WATER-01 and manual entry, instead of fabricated values.
        services.AddTransient<IOcrService>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<OcrProviderOptions>>().Value;
            // A mistake stops the host (the startup check resolves this service) instead of leaving every photo unread.
            if (options.Validate() is { } problem)
            {
                throw new InvalidOperationException($"{OcrProviderOptions.SectionName}:Provider is '{options.Provider}' but {problem}");
            }

            switch (options.Provider)
            {
                case OcrProviderOptions.GeminiProvider:
                case OcrProviderOptions.QwenProvider:
                    return new GeminiMeterOcrService(provider.GetRequiredService<IGeminiVisionClient>());
                case OcrProviderOptions.FakeProvider:
                    return provider.GetRequiredService<FakeOcrService>();
                default:
                    return provider.GetRequiredService<NotConfiguredOcrService>();
            }
        });

        // Asynchronous photo scans (licence map, raft form): the in-process queue and the reader of each scan.
        services.AddSingleton<InMemoryScanQueue>();
        services.AddSingleton<IScanQueue>(provider => provider.GetRequiredService<InMemoryScanQueue>());
        services.AddHostedService(provider => provider.GetRequiredService<InMemoryScanQueue>());
        services.AddTransient<IZoneMapReader>(provider => provider.GetRequiredService<IOptions<OcrProviderOptions>>().Value.Provider switch
        {
            OcrProviderOptions.GeminiProvider or OcrProviderOptions.QwenProvider => new GeminiZoneMapReader(provider.GetRequiredService<IGeminiVisionClient>()),
            OcrProviderOptions.FakeProvider => new FakeScanReader(),
            _ => new NotConfiguredScanReader(),
        });
        services.AddTransient<IRaftFormReader>(provider => provider.GetRequiredService<IOptions<OcrProviderOptions>>().Value.Provider switch
        {
            OcrProviderOptions.GeminiProvider or OcrProviderOptions.QwenProvider => new GeminiRaftFormReader(provider.GetRequiredService<IGeminiVisionClient>()),
            OcrProviderOptions.FakeProvider => new FakeScanReader(),
            _ => new NotConfiguredScanReader(),
        });
    }

    private static void AddPayments(this IServiceCollection services, IConfiguration configuration)
    {
        // A text that is no number already fails the binding, and ValidateOnStart brings that to startup too.
        services.AddOptions<PaymentNotificationOptions>()
            .Bind(configuration.GetSection(PaymentNotificationOptions.SectionName))
            .Validate(
                o => o.TimeoutSeconds is >= PaymentNotificationOptions.MinTimeoutSeconds and <= PaymentNotificationOptions.MaxTimeoutSeconds,
                $"{PaymentNotificationOptions.SectionName}:TimeoutSeconds must be from {PaymentNotificationOptions.MinTimeoutSeconds} to {PaymentNotificationOptions.MaxTimeoutSeconds} seconds.")
            .ValidateOnStart();
        services.AddOptions<PaymentProviderOptions>().Bind(configuration.GetSection(PaymentProviderOptions.SectionName));
        services.AddSingleton<FakePaymentNotificationService>();
        services.AddSingleton<IPaymentNotificationService>(provider =>
        {
            var name = provider.GetRequiredService<IOptions<PaymentProviderOptions>>().Value.Provider;
            return name switch
            {
                PaymentProviderOptions.FakeProvider when provider.GetRequiredService<IHostEnvironment>().IsDevelopment() =>
                    provider.GetRequiredService<FakePaymentNotificationService>(),
                PaymentProviderOptions.FakeProvider or PaymentProviderOptions.NoneProvider => new UnconfiguredPaymentNotificationService(),
                PaymentProviderOptions.PayOsProvider => ActivatorUtilities.CreateInstance<PayOsPaymentNotificationService>(provider),
                var other => throw UnknownProvider(PaymentProviderOptions.SectionName, other),
            };
        });
        // API-13: the same provider reads the incoming notifications; no real provider yet.
        services.AddSingleton<FakeBankNotificationParser>();
        services.AddSingleton<IBankNotificationParser>(provider =>
        {
            var name = provider.GetRequiredService<IOptions<PaymentProviderOptions>>().Value.Provider;
            return name switch
            {
                PaymentProviderOptions.FakeProvider when provider.GetRequiredService<IHostEnvironment>().IsDevelopment() =>
                    provider.GetRequiredService<FakeBankNotificationParser>(),
                PaymentProviderOptions.FakeProvider or PaymentProviderOptions.NoneProvider or PaymentProviderOptions.PayOsProvider => new UnconfiguredBankNotificationParser(),
                var other => throw UnknownProvider(PaymentProviderOptions.SectionName, other),
            };
        });
    }

    /// <summary>The list of provinces and wards and the tax registry: public services that need no key, called with a timeout and a limit on the size of the answer.</summary>
    internal static void AddAddressLookup(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AddressLookupOptions>().Bind(configuration.GetSection(AddressLookupOptions.SectionName));
        services.AddHttpClient<IAdministrativeUnitSource, OpenApiVnAdministrativeUnitSource>((provider, http) =>
            Configure(http, provider.GetRequiredService<IOptions<AddressLookupOptions>>().Value, options => options.AdministrativeUnitsBaseUrl));
        // The standard client logging writes the URL of each call, which holds the tax code that was looked up: the adapter logs the failures itself, without it.
        services.AddLogging(logging => logging.AddFilter("System.Net.Http.HttpClient." + nameof(ITaxRegistry), LogLevel.None));
        services.AddHttpClient<ITaxRegistry, VietQrTaxRegistry>((provider, http) =>
            Configure(http, provider.GetRequiredService<IOptions<AddressLookupOptions>>().Value, options => options.TaxRegistryBaseUrl));

        static void Configure(HttpClient http, AddressLookupOptions options, Func<AddressLookupOptions, string> baseUrl)
        {
            http.BaseAddress = new Uri(baseUrl(options));
            http.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
            http.MaxResponseContentBufferSize = options.MaxResponseBytes;
        }
    }

    internal static void AddZalo(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ZaloOptions>().Bind(configuration.GetSection(ZaloOptions.SectionName));
        services.AddHttpClient<GraphZaloOpenApi>((provider, http) =>
        {
            var zalo = provider.GetRequiredService<IOptions<ZaloOptions>>().Value;
            http.BaseAddress = new Uri(zalo.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(zalo.TimeoutSeconds);
        })
        // Zalo answers -501 to a caller outside Vietnam: Zalo:ProxyUrl sends this client (and no other) through a Vietnamese proxy.
        // A bad URL throws here, when the Graph adapter is built at startup, like a missing App secret.
        .ConfigurePrimaryHttpMessageHandler(provider =>
            ZaloProxyHandlerFactory.Create(provider.GetRequiredService<IOptions<ZaloOptions>>().Value));
        // ZNS (the message that rings an invited employee's phone): Graph sends through the Official Account when Zalo:Zns:AccessToken is set, Fake only logs, otherwise nothing is sent.
        services.AddOptions<ZnsOptions>().Bind(configuration.GetSection(ZnsOptions.SectionName));
        services.AddOptions<OMTS.Application.Features.WorkDayPlans.WorkInvitationZnsOptions>().Bind(configuration.GetSection(OMTS.Application.Features.WorkDayPlans.WorkInvitationZnsOptions.SectionName));
        services.AddOptions<OMTS.Application.Features.Verification.VerificationCodeZnsOptions>().Bind(configuration.GetSection(OMTS.Application.Features.Verification.VerificationCodeZnsOptions.SectionName));
        services.AddOptions<NotificationZnsOptions>().Bind(configuration.GetSection(NotificationZnsOptions.SectionName));
        services.AddOptions<ProvenanceZnsOptions>().Bind(configuration.GetSection(ProvenanceZnsOptions.SectionName));
        services.AddHttpClient<GraphZnsSender>((provider, http) =>
        {
            var zns = provider.GetRequiredService<IOptions<ZnsOptions>>().Value;
            http.BaseAddress = new Uri(zns.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(provider.GetRequiredService<IOptions<ZaloOptions>>().Value.TimeoutSeconds);
        })
        .ConfigurePrimaryHttpMessageHandler(provider => ZaloProxyHandlerFactory.Create(provider.GetRequiredService<IOptions<ZaloOptions>>().Value));
        // The token of the Official Account is renewed through its refresh token; the new pair is kept in the database (ZnsCredentials).
        services.AddHttpClient<IZnsTokenRefresher, ZaloOaTokenClient>((provider, http) =>
        {
            http.BaseAddress = new Uri(provider.GetRequiredService<IOptions<ZnsOptions>>().Value.OAuthBaseUrl);
            http.Timeout = TimeSpan.FromSeconds(provider.GetRequiredService<IOptions<ZaloOptions>>().Value.TimeoutSeconds);
        })
        .ConfigurePrimaryHttpMessageHandler(provider => ZaloProxyHandlerFactory.Create(provider.GetRequiredService<IOptions<ZaloOptions>>().Value));
        // The stored tokens of the Official Account are protected with Data Protection; its keys must outlive the server, so DataProtection:KeysPath names a folder that stays (a container volume).
        var dataProtection = services.AddDataProtection().SetApplicationName("omts");
        if (configuration["DataProtection:KeysPath"] is { Length: > 0 } keysPath)
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        }

        services.AddSingleton<ZnsTokenService>();
        services.AddSingleton<IZnsAccessTokens>(provider => provider.GetRequiredService<ZnsTokenService>());
        // ZNS leaves through a queue read by a background sender, so a request never waits for Zalo.
        services.AddSingleton<ZnsQueue>();
        services.AddSingleton<OMTS.Application.Common.Interfaces.Messaging.IZnsOutbox>(provider => provider.GetRequiredService<ZnsQueue>());
        services.AddHostedService<ZnsDeliveryHostedService>();
        services.AddHostedService<ZnsTokenRefreshHostedService>();
        services.AddSingleton<FakeZnsSender>();
        services.AddTransient<OMTS.Application.Common.Interfaces.Messaging.IZnsSender>(provider =>
            provider.GetRequiredService<IOptions<ZaloOptions>>().Value.Provider switch
            {
                ZaloOptions.GraphProvider => provider.GetRequiredService<GraphZnsSender>(),
                ZaloOptions.FakeProvider => provider.GetRequiredService<FakeZnsSender>(),
                _ => provider.GetRequiredService<GraphZnsSender>(),
            });
        services.AddSingleton<FakeZaloOpenApi>();
        services.AddSingleton<NotConfiguredZaloOpenApi>();
        // Unset fails closed (MSG04, nobody is linked) instead of trusting tokens nobody checked.
        services.AddTransient<IZaloOpenApi>(provider => provider.GetRequiredService<IOptions<ZaloOptions>>().Value switch
        {
            { Provider: ZaloOptions.GraphProvider, AppSecret: var secret } when string.IsNullOrWhiteSpace(secret) =>
                throw new InvalidOperationException(
                    $"{ZaloOptions.SectionName}:AppSecret is required when {ZaloOptions.SectionName}:Provider is Graph (user-secrets or environment variable)."),
            { Provider: ZaloOptions.GraphProvider } => provider.GetRequiredService<GraphZaloOpenApi>(),
            { Provider: ZaloOptions.FakeProvider } => provider.GetRequiredService<FakeZaloOpenApi>(),
            { Provider: "" } => provider.GetRequiredService<NotConfiguredZaloOpenApi>(),
            var other => throw UnknownProvider(ZaloOptions.SectionName, other.Provider),
        });
    }

    /// <summary>
    /// The trader payments of the Zalo Mini App (decision of 21/11/2026): Checkout SDK + payOS. <c>Fake</c> only in Development, as <c>Payments:Provider</c>; elsewhere it
    /// acts as unset, and unset answers MSG04 to every checkout. The report to Zalo goes through <c>Zalo:ProxyUrl</c> like the other Zalo calls.
    /// </summary>
    internal static void AddCheckout(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<CheckoutOptions>()
            .Bind(configuration.GetSection(CheckoutOptions.SectionName))
            .Validate(o => o.TimeoutSeconds is >= 1 and <= 120, $"{CheckoutOptions.SectionName}:TimeoutSeconds must be between 1 and 120.")
            .Validate(
                o => o.Provider is "" or CheckoutOptions.PayOsProvider or CheckoutOptions.FakeProvider,
                $"{CheckoutOptions.SectionName}:Provider must be empty, {CheckoutOptions.PayOsProvider} or {CheckoutOptions.FakeProvider}.")
            .ValidateOnStart();
        services.AddHttpClient<PayOsGateway>((provider, http) =>
        {
            var checkout = provider.GetRequiredService<IOptions<CheckoutOptions>>().Value;
            http.BaseAddress = new Uri(checkout.PayOsBaseUrl);
            http.Timeout = TimeSpan.FromSeconds(checkout.TimeoutSeconds);
        });
        services.AddHttpClient<ZaloCheckoutClient>((provider, http) =>
        {
            var checkout = provider.GetRequiredService<IOptions<CheckoutOptions>>().Value;
            http.BaseAddress = new Uri(checkout.ZaloPaymentBaseUrl);
            http.Timeout = TimeSpan.FromSeconds(checkout.TimeoutSeconds);
        })
        .ConfigurePrimaryHttpMessageHandler(provider => ZaloProxyHandlerFactory.Create(provider.GetRequiredService<IOptions<ZaloOptions>>().Value));
        services.AddSingleton<FakePayOsGateway>();
        services.AddSingleton<FakeZaloCheckout>();
        services.AddTransient<IPayOsGateway>(provider => UsesFakeCheckout(provider)
            ? provider.GetRequiredService<FakePayOsGateway>()
            : provider.GetRequiredService<PayOsGateway>());
        services.AddTransient<IZaloCheckout>(provider => UsesFakeCheckout(provider)
            ? provider.GetRequiredService<FakeZaloCheckout>()
            : provider.GetRequiredService<ZaloCheckoutClient>());
        services.AddHostedService<TraderCheckoutReportService>();
    }

    private static bool UsesFakeCheckout(IServiceProvider provider) =>
        provider.GetRequiredService<IOptions<CheckoutOptions>>().Value.Provider == CheckoutOptions.FakeProvider
        && provider.GetRequiredService<IHostEnvironment>().IsDevelopment();

    private static InvalidOperationException UnknownProvider(string section, string value) =>
        new($"Unknown {section}:Provider '{value}'. See the README for the supported providers.");

    private static void AddReadinessChecks(this IHealthChecksBuilder builder)
    {
        // Degraded, never Unhealthy: without Redis requests are slower but still correctly checked.
        builder.AddTypeActivatedCheck<SessionRevocationReadinessCheck>(
            SessionRevocationReadinessCheck.Name, failureStatus: HealthStatus.Degraded, tags: [DeploymentReadinessCheck.Tag]);

        foreach (var kind in Enum.GetValues<ReadinessCheckKind>())
        {
            var tags = kind is ReadinessCheckKind.Database or ReadinessCheckKind.Migrations
                ? new[] { DeploymentReadinessCheck.Tag, DeploymentReadinessCheck.DatabaseTag }
                : new[] { DeploymentReadinessCheck.Tag };
            builder.AddTypeActivatedCheck<DeploymentReadinessCheck>(ToCheckName(kind), failureStatus: null, tags: tags, args: [kind]);
        }
    }

    // "StatusCatalog" → "status-catalog", the name listed by /health/ready when the check fails.
    private static string ToCheckName(ReadinessCheckKind kind) =>
        string.Concat(kind.ToString().Select((c, i) => i > 0 && char.IsUpper(c) ? $"-{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()));
}


