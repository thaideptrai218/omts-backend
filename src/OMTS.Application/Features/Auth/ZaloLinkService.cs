using System.Security.Cryptography;
using OMTS.Application.Common;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Models;
using OMTS.Application.Common.Results;
using OMTS.Application.Common.Validation;
using OMTS.Application.Features.Accounts;
using OMTS.Application.Features.Accounts.Dtos;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Auth.Dtos;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Auth;

/// <summary>
/// "Liên kết tài khoản" of the Zalo Mini App, its only way in: no password or verification code on mobile.
/// The Zalo phone number (already verified by Zalo) finds the account the cooperative created and the Zalo user
/// id is kept on it, so the Mini App gets a session again without asking for the number. A trader whose number
/// has no account sends a request instead; the account opens once the Cooperative Owner approves it. A number that has no account but belongs to exactly one working employee without an account (the cooperative
/// recorded the person and their phone) gets an employee account on the spot: no web rights, only the employee area of the Mini App (owner decision of 01/12/2026).
/// </summary>
public sealed class ZaloLinkService(
    IZaloOpenApi zalo,
    IAccountRepository accounts,
    IEmployeeRepository employees,
    ILoginSessionRepository sessions,
    AuthService authService,
    TraderCustomerLinker customerLinker,
    UsernameGenerator usernames,
    IPasswordHasher passwordHasher,
    INotificationDispatcher notifications,
    IStatusCatalog statusCatalog,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    private const int MaxSaveAttempts = 5;

    /// <summary>
    /// Links the account that uses the Zalo phone number and opens a session for it; a working employee with that number and no account gets one first (see the class). 404 ZALO_PHONE_NOT_FOUND
    /// (with <c>maskedPhone</c>) creates nothing: the Mini App then offers <see cref="RequestTraderAccessAsync"/>.
    /// </summary>
    public async Task<Result<ZaloLinked>> LinkAsync(ZaloLinkRequest request, ClientInfo client, CancellationToken cancellationToken)
    {
        var identity = await ReadIdentityAsync(request.ZaloAccessToken, request.PhoneToken, cancellationToken);
        if (!identity.IsSuccess)
        {
            return identity.Error!;
        }

        var (zaloId, phone) = identity.Value;
        var account = await accounts.FindByPhoneAsync(phone, cancellationToken);
        if (account is null && await accounts.FindByZaloAccountIdAsync(zaloId, cancellationToken) is not null)
        {
            // This Zalo user already belongs to another account: no new account is made for them.
            return AppError.Conflict(UserMessages.ZaloAlreadyLinked);
        }

        account ??= await CreateEmployeeAccountAsync(phone, cancellationToken);
        if (account is null)
        {
            return new AppError(ErrorKind.NotFound, UserMessages.ZaloPhoneNotFound, new Dictionary<string, object?>
            {
                ["maskedPhone"] = Masking.Phone(phone),
            });
        }

        if (await accounts.FindByZaloAccountIdAsync(zaloId, cancellationToken) is { } linked && linked.Id != account.Id)
        {
            return AppError.Conflict(UserMessages.ZaloAlreadyLinked);
        }

        if (await RefusalOfAsync(account, cancellationToken, linkingEmployee: true) is { } refused)
        {
            return refused;
        }

        var hidden = await ApplyLinkAsync(account, zaloId, phone, cancellationToken);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateRecordException)
        {
            // Another account took this Zalo user between the check above and this save.
            return AppError.Conflict(UserMessages.ZaloAlreadyLinked);
        }

        // Linking is the explicit act that lets a signed-out device in again: the session it creates is the device's newest.
        var created = await authService.CreateSessionAsync(
            account, request.ClientType, request.DeviceName, client, AuthMethod.ZaloMiniApp, request.DeviceId, cancellationToken);
        return created.IsSuccess ? ZaloLinked.From(created.Value!, hidden) : created.Error!;
    }

    /// <summary>
    /// The account of the one working employee who has this phone number and no account: a Staff account in the employee's name, active, with no password anyone knows and no right on the web (the employee area of the
    /// Mini App only), linked to the employee profile and saved at once so the link that follows finds the employee behind it. Null when no employee fits (none, one that left, one that has an account already), or when
    /// the number was taken meanwhile.
    /// </summary>
    private async Task<Account?> CreateEmployeeAccountAsync(string phone, CancellationToken cancellationToken)
    {
        var found = await employees.FindEmployedWithPhoneAsync(phone, null, cancellationToken);
        if (found is not { AccountId: null } || await employees.GetForEditAsync(found.Id, cancellationToken) is not { AccountId: null, StatusId: StatusIds.Employee.Working } employee)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow();
        var account = new Account
        {
            SubjectType = SubjectType.Staff,
            StatusId = StatusIds.Account.Active,
            Username = await usernames.NewEmployeeUsernameAsync(cancellationToken),
            DisplayName = employee.FullName,
            PhoneNumber = phone,
            // Zalo verified the number.
            PhoneVerifiedAt = now,
            PasswordHash = UnusablePasswordHash(),
        };
        accounts.Add(account);
        employee.AccountId = account.Id;
        audit.Record(new AuditEntry("Account.Created", nameof(Account))
        {
            RecordId = account.Id,
            RecordCode = account.Username,
            ActorAccountId = account.Id,
            After = new { account.DisplayName, account.Username, account.PhoneNumber, account.SubjectType, EmployeeId = employee.Id, EmployeeCode = employee.Code },
            Reason = "Employee linked Zalo with the phone number of the employee profile.",
        });
        // The Owners hear that an account appeared without them making it, with the phone masked.
        await notifications.NotifyAsync(
            await accounts.ListActiveOwnerIdsAsync(cancellationToken),
            new NotificationContent(
                NotificationTypes.EmployeeAccountCreatedViaZalo, "Tài khoản nhân viên được tạo qua Zalo",
                UserMessages.MiniAppNotification($"Tài khoản nhân viên được tạo qua Zalo: {employee.FullName}, SĐT {Masking.Phone(phone)}"), new RelatedRecord(nameof(Employee), employee.Id, employee.Code)),
            cancellationToken);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateRecordException)
        {
            // A parallel link made the account (or took the number) first: read it as the normal path does.
            unitOfWork.DiscardChanges();
            return await accounts.FindByPhoneAsync(phone, cancellationToken);
        }

        return account;
    }

    /// <summary>
    /// A session for the account already linked to this Zalo user (Mini App opened again). A device whose newest session of
    /// this account a user or an administrator ended is refused with 403 ZALO_DEVICE_REVOKED: only <see cref="LinkAsync"/>
    /// opens it again. A session ended by token reuse does not count, so the app may sign in again by itself.
    /// </summary>
    public async Task<Result<AuthTokens>> LoginAsync(ZaloLoginRequest request, ClientInfo client, CancellationToken cancellationToken) =>
        await LoginLinkedAsync(request.ZaloAccessToken, request.ClientType, request.DeviceName, request.DeviceId, AuthMethod.ZaloMiniApp, client, cancellationToken);

    /// <summary>
    /// "Đăng nhập bằng Zalo" on the web: the authorization code is exchanged for a Zalo access token of the same Zalo App as the
    /// Mini App, and the account linked to that Zalo user gets a web session. The web never gets a phone number from Zalo, so
    /// a Zalo user who never linked in the Mini App gets 404 ZALO_NOT_LINKED. The person chose to sign in here, so a device
    /// whose session was ended is not refused (as with the password).
    /// </summary>
    public async Task<Result<AuthTokens>> LoginOnWebAsync(ZaloWebLoginRequest request, ClientInfo client, CancellationToken cancellationToken)
    {
        var token = await zalo.ExchangeWebCodeAsync(request.Code, request.CodeVerifier, cancellationToken);
        if (Refusal(token, UserMessages.ZaloTokenInvalid, ErrorKind.Unauthorized) is { } codeError)
        {
            return codeError;
        }

        return await LoginLinkedAsync(token.Value!, ClientType.Web, request.DeviceName, request.DeviceId, AuthMethod.ZaloWeb, client, cancellationToken);
    }

    private async Task<Result<AuthTokens>> LoginLinkedAsync(
        string zaloAccessToken, ClientType clientType, string? deviceName, string? deviceId, AuthMethod method, ClientInfo client,
        CancellationToken cancellationToken)
    {
        var zaloUser = await zalo.GetUserIdAsync(zaloAccessToken, cancellationToken);
        if (Refusal(zaloUser, UserMessages.ZaloTokenInvalid, ErrorKind.Unauthorized) is { } userError)
        {
            return userError;
        }

        var account = await accounts.FindByZaloAccountIdAsync(zaloUser.Value!, cancellationToken);
        if (account is null)
        {
            return new AppError(ErrorKind.NotFound, UserMessages.ZaloNotLinked);
        }

        if (await RefusalOfAsync(account, cancellationToken) is { } refused)
        {
            return refused;
        }

        // A temporary password issued again after linking (UC72/UC74) still has to be changed on the web.
        if (account.IsTemporaryPasswordExpired(timeProvider.GetUtcNow()))
        {
            return new AppError(ErrorKind.Forbidden, UserMessages.TemporaryPasswordExpired);
        }

        var deviceKey = method == AuthMethod.ZaloMiniApp ? authService.DeviceKeyOf(deviceId) : null;
        if (deviceKey is not null
            && await sessions.GetLatestForDeviceAsync(account.Id, deviceKey, cancellationToken) is { RevokedAt: not null } latest
            && latest.RevokeCause != SessionRevokeCause.TokenReuse)
        {
            return new AppError(ErrorKind.Forbidden, UserMessages.ZaloDeviceRevoked);
        }

        // Concurrent openings of the Mini App conflict on the account's row version; the loser re-reads it.
        for (var attempt = 1; ; attempt++)
        {
            account.RegisterSuccessfulLogin(timeProvider.GetUtcNow());
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken);
                break;
            }
            catch (ConcurrencyConflictException) when (attempt < MaxSaveAttempts)
            {
                await unitOfWork.ReloadAsync(account, cancellationToken);
            }
        }

        return await authService.CreateSessionAsync(account, clientType, deviceName, client, method, deviceId, cancellationToken);
    }

    /// <summary>
    /// A trader whose Zalo number has no account asks the cooperative for one: a trader account in Pending approval,
    /// already linked to the Zalo user, that cannot log in until the Cooperative Owner approves it. The Owners get an
    /// in-app notification. A refused trader may ask again; asking again while pending changes nothing.
    /// </summary>
    public async Task<Result<TraderRequestSent>> RequestTraderAccessAsync(ZaloTraderRequest request, CancellationToken cancellationToken)
    {
        var name = request.DisplayName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > ZaloTraderRequest.MaxDisplayNameLength)
        {
            return AppError.Invalid("Display name");
        }

        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note?.Length > ZaloTraderRequest.MaxNoteLength)
        {
            return AppError.Invalid("Note");
        }

        var identity = await ReadIdentityAsync(request.ZaloAccessToken, request.PhoneToken, cancellationToken);
        if (!identity.IsSuccess)
        {
            return identity.Error!;
        }

        var (zaloId, phone) = identity.Value;
        var account = await accounts.FindByPhoneAsync(phone, cancellationToken);
        if (await accounts.FindByZaloAccountIdAsync(zaloId, cancellationToken) is { } linked && linked.Id != account?.Id)
        {
            return AppError.Conflict(UserMessages.ZaloAlreadyLinked);
        }

        var pending = statusCatalog.CodeOf(StatusIds.Account.PendingApproval);
        var now = timeProvider.GetUtcNow();
        switch (account)
        {
            case null:
                account = new Account
                {
                    SubjectType = SubjectType.Trader,
                    StatusId = StatusIds.Account.PendingApproval,
                    Username = await usernames.NewTraderUsernameAsync(cancellationToken),
                    DisplayName = name,
                    PhoneNumber = phone,
                    // Zalo verified the number; it becomes the login number once approved.
                    PhoneVerifiedAt = now,
                    PasswordHash = UnusablePasswordHash(),
                    ZaloAccountId = zaloId,
                    AccessRequestedAt = now,
                    AccessRequestNote = note,
                };
                accounts.Add(account);
                audit.Record(new AuditEntry("Account.AccessRequested", nameof(Account))
                {
                    RecordId = account.Id,
                    RecordCode = account.Username,
                    ActorAccountId = account.Id,
                    After = new { account.Username, account.DisplayName, account.PhoneNumber, Status = pending, ZaloLinked = true },
                });
                break;

            case { StatusId: StatusIds.Account.PendingApproval }:
                return new TraderRequestSent(pending, account.DisplayName, Masking.Phone(phone));

            case { StatusId: StatusIds.Account.Rejected, SubjectType: SubjectType.Trader }:
                account.StatusId = StatusIds.Account.PendingApproval;
                account.DisplayName = name;
                account.ZaloAccountId = zaloId;
                account.AccessRequestedAt = now;
                account.AccessRequestNote = note;
                account.RejectionReason = null;
                audit.RecordStatusChange(
                    nameof(Account), account.Id, account.Username, StatusIds.Account.Rejected, StatusIds.Account.PendingApproval, actorAccountId: account.Id);
                break;

            default:
                return AppError.Conflict(UserMessages.ZaloAccountExists);
        }

        await notifications.NotifyAsync(
            await accounts.ListActiveOwnerIdsAsync(cancellationToken),
            NotificationTypes.TraderAccessRequested,
            "Trader account request",
            $"{name} ({Masking.Phone(phone)}) asks for a trader account from the Zalo Mini App.",
            nameof(Account),
            account.Username,
            isMandatory: false,
            cancellationToken,
            account.Id);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateRecordException)
        {
            // A parallel request (double tap) took the number or the Zalo user first.
            return AppError.Conflict(UserMessages.ZaloAlreadyLinked);
        }

        return new TraderRequestSent(pending, name, Masking.Phone(phone));
    }

    /// <summary>
    /// The user removes the link from the Mini App (Zalo rule: users delete their own data). The account stays;
    /// every Mini App and web Zalo session of the account ends, on every device, and so does the current session, so the next opening
    /// of the Mini App is a guest until linked again.
    /// </summary>
    public async Task<Result<Done>> UnlinkAsync(Guid accountId, Guid sessionId, CancellationToken cancellationToken)
    {
        var account = await accounts.GetByIdAsync(accountId, cancellationToken);
        if (account is null)
        {
            return AppError.NotFound;
        }

        if (account.ZaloAccountId is not null)
        {
            account.ZaloAccountId = null;
            audit.Record(new AuditEntry("Account.ZaloUnlinked", nameof(Account)) { RecordId = account.Id, RecordCode = account.Username });
        }

        var now = timeProvider.GetUtcNow();
        await sessions.RevokeByMethodAsync(accountId, AuthMethod.ZaloMiniApp, now, "Zalo link removed", cancellationToken);
        await sessions.RevokeByMethodAsync(accountId, AuthMethod.ZaloWeb, now, "Zalo link removed", cancellationToken);
        if (await sessions.GetAsync(sessionId, accountId, cancellationToken) is { } session)
        {
            session.Revoke(now, "Zalo link removed");
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Done.Value;
    }

    /// <summary>The Zalo user id and the Vietnamese phone number behind the Mini App's two tokens.</summary>
    private async Task<Result<(string ZaloId, string Phone)>> ReadIdentityAsync(
        string accessToken, string phoneToken, CancellationToken cancellationToken)
    {
        var zaloUser = await zalo.GetUserIdAsync(accessToken, cancellationToken);
        if (Refusal(zaloUser, UserMessages.ZaloTokenInvalid, ErrorKind.Unauthorized) is { } userError)
        {
            return userError;
        }

        var zaloPhone = await zalo.GetPhoneNumberAsync(accessToken, phoneToken, cancellationToken);
        if (Refusal(zaloPhone, UserMessages.ZaloPhoneTokenInvalid, ErrorKind.Validation) is { } phoneError)
        {
            return phoneError;
        }

        // Accounts use Vietnamese numbers only (ACS shared rules), so another number can neither match nor be used.
        if (PhoneNumbers.Normalize(zaloPhone.Value) is not { } phone)
        {
            return new AppError(ErrorKind.Validation, UserMessages.ZaloPhoneUnsupported, new Dictionary<string, object?>
            {
                ["maskedPhone"] = Masking.Phone(zaloPhone.Value),
            });
        }

        return (zaloUser.Value!, phone);
    }

    private async Task<bool> ApplyLinkAsync(Account account, string zaloId, string phone, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var before = new { ZaloLinked = account.ZaloAccountId is not null, account.PhoneVerifiedAt, account.MustChangePassword };

        account.ZaloAccountId = zaloId;
        // Zalo already verified the number (BR-34), so the phone step of ACS-02 is done.
        var phoneNewlyVerified = account.PhoneVerifiedAt is null;
        if (phoneNewlyVerified)
        {
            account.PhoneVerifiedAt = now;
        }

        if (phoneNewlyVerified && account.SubjectType == SubjectType.Trader)
            await customerLinker.ApplyVerifiedPhoneAsync(account, phone, cancellationToken);
        const bool hidden = false;

        // Mobile has no password: the temporary password of a new staff account is not needed any more.
        if (account.MustChangePassword)
        {
            account.RetireTemporaryPassword(UnusablePasswordHash());
        }

        account.RegisterSuccessfulLogin(now);
        audit.Record(new AuditEntry("Account.ZaloLinked", nameof(Account))
        {
            RecordId = account.Id,
            RecordCode = account.Username,
            ActorAccountId = account.Id,
            Before = before,
            After = new { ZaloLinked = true, account.PhoneVerifiedAt, account.MustChangePassword, OldDocumentsHidden = hidden },
        });
        return hidden;
    }

    /// <summary>
    /// Why the account cannot get a session: a trader request still waiting or refused (with the Owner's reason),
    /// or the rule of the password login (ACS-02): Active, and staff need an effective zone–role pair.
    /// </summary>
    private async Task<AppError?> RefusalOfAsync(Account account, CancellationToken cancellationToken, bool linkingEmployee = false) => account.StatusId switch
    {
        StatusIds.Account.PendingApproval => new AppError(ErrorKind.Forbidden, UserMessages.ZaloApprovalPending),
        StatusIds.Account.Rejected => new AppError(ErrorKind.Forbidden, UserMessages.ZaloRequestRejected, new Dictionary<string, object?>
        {
            ["reason"] = account.RejectionReason,
        }),
        StatusIds.Account.Active when await authService.HasEffectiveAccessAsync(account, cancellationToken, linkingEmployee) => null,
        _ => new AppError(ErrorKind.Forbidden, UserMessages.AccountUnusable),
    };

    // A password nobody knows: these accounts are reached through Zalo, the web through Forgot password.
    private string UnusablePasswordHash() => passwordHasher.Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

    private static AppError? Refusal(ZaloLookup lookup, UserMessage rejected, ErrorKind rejectedKind) => lookup.Outcome switch
    {
        ZaloLookupOutcome.Found when !string.IsNullOrWhiteSpace(lookup.Value) => null,
        ZaloLookupOutcome.Unavailable => new AppError(ErrorKind.ServiceUnavailable, UserMessages.ServiceNotResponding("Zalo")),
        _ => new AppError(rejectedKind, rejected),
    };
}
