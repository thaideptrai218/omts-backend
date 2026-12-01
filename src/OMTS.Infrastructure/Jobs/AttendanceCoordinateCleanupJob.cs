using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Persistence;

namespace OMTS.Infrastructure.Jobs;

/// <summary>"Jobs:AttendanceCoordinateCleanup" section.</summary>
public sealed class AttendanceCoordinateCleanupOptions : IDailyJobOptions
{
    public const string SectionName = "Jobs:AttendanceCoordinateCleanup";

    /// <summary>The shortest retention accepted: the sheet shows the evidence of a card for the pay period that is still open.</summary>
    public static readonly TimeSpan MinimumRetention = TimeSpan.FromDays(7);

    /// <summary>False stops the daily run; <see cref="AttendanceCoordinateCleanupJob.RunOnceAsync"/> still works when called.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Daily run time in the business time zone (UTC+7), outside working hours.</summary>
    public TimeOnly RunAt { get; set; } = new(4, 0);

    /// <summary>Off by default: a missed day only delays the clean-up, and a second run finds nothing more to clear.</summary>
    public bool CatchUpOnStart { get; set; }

    /// <summary>How long the coordinates of a session and of a scan are kept; the distance, the device label and the reason stay.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(90);
}

/// <summary>
/// Clears the coordinates of attendance sessions and scans older than <see cref="AttendanceCoordinateCleanupOptions.Retention"/> (90 days). Where a person was is personal data; the distance that backs a recorded
/// time stays, the position it was worked out from does not.
/// </summary>
public sealed class AttendanceCoordinateCleanupJob(IServiceScopeFactory scopes, IOptions<AttendanceCoordinateCleanupOptions> options)
{
    /// <summary>Number of rows cleared; sessions and scans within the retention period before <paramref name="now"/> are kept as they are.</summary>
    public async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAttendanceSessionRepository>().ClearCoordinatesBeforeAsync(now - options.Value.Retention, cancellationToken);
    }
}

/// <summary>Runs <see cref="AttendanceCoordinateCleanupJob"/> once a day at <see cref="AttendanceCoordinateCleanupOptions.RunAt"/> (see <see cref="DailyJobHostedService"/>).</summary>
internal sealed class AttendanceCoordinateCleanupHostedService(
    AttendanceCoordinateCleanupJob job,
    IOptions<AttendanceCoordinateCleanupOptions> options,
    TimeProvider timeProvider,
    ILogger<AttendanceCoordinateCleanupHostedService> logger) : DailyJobHostedService(options.Value, timeProvider, logger)
{
    protected override string JobName => "Attendance coordinate clean-up";

    protected override async Task RunOnceAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var cleared = await job.RunOnceAsync(Clock.GetUtcNow(), cancellationToken);
        Logger.LogInformation("Attendance coordinate clean-up cleared {Count} rows.", cleared);
    }
}
