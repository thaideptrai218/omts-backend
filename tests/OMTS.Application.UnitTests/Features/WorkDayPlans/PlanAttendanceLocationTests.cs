using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Labor.AttendanceSheet;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>
/// The attendance sessions and the location rules (owner decisions of 01/12/2026): a session is opened at the place of the work by the person in charge or the Owner, a scan records a time only while it is open, near
/// the point of the session and on a device that has not recorded another person; every refused scan is kept as evidence, and a time typed in after a refusal needs a reason and shows as "Nghi vấn" on the sheet.
/// </summary>
public sealed partial class PlanAttendanceSessionTests
{
    private const string OwnerToken = "fake:z-owner";

    private static Task<Result<AttendanceSessionOpened>> OpenAsync(WorkDayPlanAttendanceService service, WorkDayPlan plan, string action = "CheckIn", string? location = null) =>
        service.OpenSessionAsync(plan.Id, new OpenAttendanceSessionRequest(action, location is null ? null : OwnerToken, location), default);

    private static AttendanceRequestDraft Draft(AppError? error) => Assert.IsType<AttendanceRequestDraft>(error!.Details!["requestDraft"]);

    // ---- The distance rule ----

    [Theory]
    [InlineData(0, null, true)]
    [InlineData(200, null, true)]
    [InlineData(201, null, false)]
    [InlineData(150, 0, true)]
    [InlineData(151, 0, false)]
    [InlineData(230, 80, true)]
    [InlineData(231, 80, false)]
    [InlineData(250, 100, true)]
    [InlineData(251, 100, false)]
    [InlineData(250, 500, true)]
    [InlineData(251, 500, false)]
    public void A_scan_is_near_enough_within_the_radius_plus_the_accuracy_of_the_position_or_the_allowance_when_it_has_none_at_most_100_metres(int distance, int? accuracy, bool within)
    {
        Assert.Equal(within, AttendanceLocationRules.IsWithin(distance, 150, accuracy, gpsAllowanceMeters: 50));
    }

    [Theory]
    [InlineData(0, 150)]
    [InlineData(50, 200)]
    [InlineData(100, 250)]
    [InlineData(500, 250)]
    public void The_allowance_of_a_position_with_no_accuracy_is_that_of_the_settings_at_most_100_metres(int allowance, int allowed)
    {
        Assert.Equal(allowed, AttendanceLocationRules.AllowedMeters(150, null, allowance));
    }

    [Fact]
    public void A_stored_coordinate_has_four_decimals()
    {
        Assert.Equal(10.1235m, AttendanceLocationRules.RoundCoordinate(10.123456m));
        Assert.Equal(-106.0000m, AttendanceLocationRules.RoundCoordinate(-105.99996m));
    }

    [Fact]
    public void The_distance_between_two_positions_is_the_great_circle_distance_in_metres()
    {
        Assert.Equal(0, AttendanceLocationRules.DistanceMeters(OriginLat, OriginLng, OriginLat, OriginLng));
        Assert.InRange(AttendanceLocationRules.DistanceMeters(OriginLat, OriginLng, OriginLat + 0.0009m, OriginLng), 99, 101);
        // Hà Nội to Hồ Chí Minh City is about 1,138 km as the crow flies.
        Assert.InRange(AttendanceLocationRules.DistanceMeters(21.0278m, 105.8342m, 10.8231m, 106.6297m), 1_130_000, 1_146_000);
    }

    [Fact]
    public void A_device_label_is_a_short_name_of_the_hash()
    {
        Assert.Equal("#abcdef", AttendanceLocationRules.DeviceLabel("abcdef0123"));
        Assert.Equal(string.Empty, AttendanceLocationRules.DeviceLabel(null));
    }

    [Fact]
    public async Task A_scan_inside_the_radius_records_the_time_and_keeps_the_distance_and_the_hashed_device_as_evidence()
    {
        var w = new World();
        w.AddMember(w.Morning, null);

        var result = await Scan(Build(w), w, w.Morning, checkIn: true, NorthOfOrigin(100), "device-lan");

        Assert.True(result.IsSuccess);
        Assert.InRange(result.Value!.DistanceMeters!.Value, 99, 101);
        Assert.Equal(AttendanceMethod.PlanCode, Assert.Single(w.Store.Attendance).CheckInMethod);
        var attempt = Assert.Single(w.Sessions.Attempts);
        Assert.Equal((AttendanceScanOutcome.Accepted, (string?)null, w.Lan.Id), (attempt.Outcome, attempt.ReasonCode, attempt.EmployeeId));
        Assert.Equal(result.Value.DistanceMeters, attempt.DistanceMeters);
        Assert.Equal(w.Hasher.Hash("device-lan"), attempt.DeviceHash);
        Assert.DoesNotContain("device-lan", attempt.DeviceHash);
        Assert.Equal("z-lan", attempt.ZaloUserId);
        Assert.Equal((10.0009m, 106.0000m), (attempt.Latitude, attempt.Longitude));
    }

    [Fact]
    public async Task A_zalo_session_with_no_accuracy_allows_the_gps_allowance_and_a_browser_session_its_own_accuracy_at_most_100_metres()
    {
        var zalo = new World();
        zalo.AddMember(zalo.Morning, null);
        var inside = await Scan(Build(zalo), zalo, zalo.Morning, true, NorthOfOrigin(190), "d");

        var zaloFar = new World();
        zaloFar.AddMember(zaloFar.Morning, null);
        var outside = await Scan(Build(zaloFar), zaloFar, zaloFar.Morning, true, NorthOfOrigin(210), "d");

        var near = new World();
        near.AddMember(near.Morning, null);
        near.SessionFor(near.Morning, true).AccuracyMeters = 80;
        var accepted = await Scan(Build(near), near, near.Morning, true, NorthOfOrigin(200), "d");

        var far = new World();
        far.AddMember(far.Morning, null);
        far.SessionFor(far.Morning, true).AccuracyMeters = 500;
        var refused = await Scan(Build(far), far, far.Morning, true, NorthOfOrigin(260), "d");

        Assert.True(inside.IsSuccess);
        Assert.Equal((AttendanceScanReasons.TooFar, 200), (Reason(outside.Error), outside.Error!.Details!["allowedMeters"]));
        Assert.True(accepted.IsSuccess);
        Assert.Equal((AttendanceScanReasons.TooFar, 250), (Reason(refused.Error), refused.Error!.Details!["allowedMeters"]));
    }

    [Fact]
    public async Task A_session_keeps_the_gps_allowance_of_the_settings_it_opened_with()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.Cooperative.AttendanceGpsAllowanceMeters = 0;
        var service = Build(w);
        var opened = await OpenAsync(service, w.Morning, "CheckIn", NorthOfOrigin(0));
        w.Cooperative.AttendanceGpsAllowanceMeters = 100;

        var scan = await Scan(service, w, w.Morning, true, NorthOfOrigin(160), "d");

        Assert.Equal(0, opened.Value!.Session.GpsAllowanceMeters);
        Assert.Equal((AttendanceScanReasons.TooFar, 150), (Reason(scan.Error), scan.Error!.Details!["allowedMeters"]));
    }

    [Fact]
    public async Task A_scan_too_far_records_nothing_keeps_the_refusal_and_offers_a_request_for_the_time()
    {
        var w = new World();
        w.AddMember(w.Morning, null);

        var result = await Scan(Build(w), w, w.Morning, checkIn: true, NorthOfOrigin(820), "device-lan");

        var error = result.Error!;
        Assert.Equal((ErrorKind.Conflict, AttendanceScanReasons.TooFar), (error.Kind, Reason(error)));
        Assert.InRange((int)error.Details!["distanceMeters"]!, 819, 821);
        Assert.Contains("Bạn đang cách nơi điểm danh", error.Message.Text);
        Assert.Empty(w.Store.Attendance);
        var attempt = Assert.Single(w.Sessions.Attempts);
        Assert.Equal((AttendanceScanOutcome.Refused, AttendanceScanReasons.TooFar), (attempt.Outcome, attempt.ReasonCode));
        Assert.Equal(attempt.Id, error.Details["scanAttemptId"]);
        var draft = Draft(error);
        Assert.Equal(("MissedCheckIn", Today, "06:00", attempt.Id, w.Morning.Id, "KNL000001"), (draft.Type, draft.Day, draft.RequestedTime, draft.ScanAttemptId, draft.PlanId, draft.PlanCode));
        Assert.Equal(attempt.DistanceMeters, draft.DistanceMeters);
    }

    [Fact]
    public async Task A_check_out_refused_offers_a_missed_check_out_request()
    {
        var w = new World();
        w.AddMember(w.Morning, null);

        var result = await Scan(Build(w), w, w.Morning, checkIn: false, NorthOfOrigin(500), "d");

        Assert.Equal("MissedCheckOut", Draft(result.Error).Type);
        Assert.False(Assert.Single(w.Sessions.Attempts).IsCheckIn);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not a position")]
    public async Task A_scan_without_a_position_zalo_accepts_is_refused_and_kept_when_the_session_needs_one(string? location)
    {
        var w = new World();
        w.AddMember(w.Morning, null);

        var result = await Scan(Build(w), w, w.Morning, checkIn: true, location, "d");

        Assert.Equal(AttendanceScanReasons.LocationRequired, Reason(result.Error));
        Assert.NotNull(Draft(result.Error));
        Assert.Empty(w.Store.Attendance);
        var attempt = Assert.Single(w.Sessions.Attempts);
        Assert.Equal((AttendanceScanReasons.LocationRequired, (int?)null, (decimal?)null), (attempt.ReasonCode, attempt.DistanceMeters, attempt.Latitude));
    }

    [Fact]
    public async Task A_scan_while_zalo_does_not_answer_is_a_service_error_and_keeps_nothing()
    {
        var w = new World();
        w.AddMember(w.Morning, null);

        var result = await Scan(Build(w), w, w.Morning, checkIn: true, "down", "d");

        Assert.Equal(ErrorKind.ServiceUnavailable, result.Error!.Kind);
        Assert.Empty(w.Sessions.Attempts);
        Assert.Empty(w.Store.Attendance);
    }

    [Fact]
    public async Task A_session_that_does_not_require_a_position_takes_a_scan_without_one()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.SessionFor(w.Morning, true).RequireLocation = false;

        var result = await Scan(Build(w), w, w.Morning, checkIn: true, locationToken: null, "d");

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value!.DistanceMeters);
        Assert.Equal(AttendanceScanOutcome.Accepted, Assert.Single(w.Sessions.Attempts).Outcome);
    }

    [Fact]
    public async Task A_scan_without_a_device_id_is_invalid_and_keeps_nothing()
    {
        var w = new World();
        w.AddMember(w.Morning, null);

        var result = await Scan(Build(w), w, w.Morning, checkIn: true, NorthOfOrigin(0), deviceId: " ");

        Assert.Equal("Device ID", result.Error!.Details!["field"]);
        Assert.Empty(w.Sessions.Attempts);
    }

    // ---- The Zalo exchange, the binding of the token and the throttle ----

    [Fact]
    public async Task The_position_is_exchanged_with_zalo_once_and_before_the_transaction_and_the_zalo_user_is_kept()
    {
        var w = new World();
        w.AddMember(w.Morning, null);

        var accepted = await Scan(Build(w), w, w.Morning, checkIn: true, NorthOfOrigin(10), "d");
        var tooFar = new World();
        tooFar.AddMember(tooFar.Morning, null);
        var refused = await Scan(Build(tooFar), tooFar, tooFar.Morning, checkIn: true, NorthOfOrigin(900), "d");

        Assert.True(accepted.IsSuccess);
        Assert.Equal((1, false), (w.ZaloLocationCalls, w.ZaloCalledInTransaction));
        Assert.Equal((1, false), (tooFar.ZaloLocationCalls, tooFar.ZaloCalledInTransaction));
        Assert.Equal("z-lan", Assert.Single(tooFar.Sessions.Attempts).ZaloUserId);
        Assert.Equal(AttendanceScanReasons.TooFar, Reason(refused.Error));
    }

    [Fact]
    public async Task An_employee_whose_account_is_not_linked_to_zalo_gets_no_position_and_is_asked_to_send_a_request()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.LanAccount.ZaloAccountId = null;

        var result = await Scan(Build(w), w, w.Morning, checkIn: true, NorthOfOrigin(0), "d");

        Assert.Equal(AttendanceScanReasons.LocationRequired, Reason(result.Error));
        Assert.NotNull(Draft(result.Error));
        Assert.Equal(0, w.ZaloLocationCalls);
        Assert.Empty(w.Store.Attendance);
        Assert.Null(Assert.Single(w.Sessions.Attempts).ZaloUserId);
    }

    [Fact]
    public async Task An_access_token_of_another_zalo_user_is_not_taken_and_its_location_token_is_never_exchanged()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        var service = Build(w);
        var session = w.SessionFor(w.Morning, true);
        w.Codes["code"] = new PlanAttendanceCodeContent(w.Morning.Id, true, session.Id);

        var result = await service.ScanAsync(new ScanPlanAttendance("code", "fake:z-bao", NorthOfOrigin(0), "d"), default);

        Assert.Equal(AttendanceScanReasons.LocationRequired, Reason(result.Error));
        Assert.Equal(0, w.ZaloLocationCalls);
        Assert.Empty(w.Store.Attendance);
    }

    [Fact]
    public async Task A_refusal_for_an_expired_code_or_a_closed_session_keeps_the_distance_of_a_member_and_none_for_a_stranger()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        var service = Build(w);
        var session = w.SessionFor(w.Morning, true);
        w.Codes["late"] = new PlanAttendanceCodeContent(w.Morning.Id, true, session.Id, Expired: true);
        w.Codes["live"] = new PlanAttendanceCodeContent(w.Morning.Id, true, session.Id);

        await service.ScanAsync(new ScanPlanAttendance("late", w.CallerToken, NorthOfOrigin(300), "d1"), default);
        session.ClosedAt = w.Clock.GetUtcNow();
        await service.ScanAsync(new ScanPlanAttendance("live", w.CallerToken, NorthOfOrigin(400), "d2"), default);
        w.Caller = w.Bao;
        await service.ScanAsync(new ScanPlanAttendance("live", w.CallerToken, NorthOfOrigin(500), "d3"), default);

        var kept = w.Sessions.Attempts.OrderBy(a => a.At).ThenBy(a => a.DeviceHash).ToList();
        Assert.Equal(3, kept.Count);
        var late = kept.Single(a => a.ReasonCode == AttendanceScanReasons.CodeExpired);
        var closed = kept.Single(a => a.ReasonCode == AttendanceScanReasons.SessionClosed && a.EmployeeId == w.Lan.Id);
        var stranger = kept.Single(a => a.EmployeeId == w.Bao.Id);
        Assert.InRange(late.DistanceMeters!.Value, 299, 301);
        Assert.InRange(closed.DistanceMeters!.Value, 399, 401);
        Assert.Null(stranger.DistanceMeters);
    }

    [Fact]
    public async Task An_employee_over_the_scan_limit_is_refused_before_anything_is_looked_at_or_kept()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.Throttle.Denied = true;

        var result = await Scan(Build(w), w, w.Morning, checkIn: true, NorthOfOrigin(0), "d");

        Assert.Equal(ErrorKind.TooManyRequests, result.Error!.Kind);
        Assert.Equal(0, w.ZaloLocationCalls);
        Assert.Empty(w.Sessions.Attempts);
        Assert.Empty(w.Store.Attendance);
    }

    [Fact]
    public async Task The_scan_that_loses_the_race_for_a_device_is_rolled_back_and_its_refusal_is_kept()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        var service = Build(w);
        // The save of the time goes through, the save of the scan hits the unique index of the device.
        w.Unit.SkipBeforeFailure = 1;
        w.Unit.FailNextSave = new DuplicateRecordException(new InvalidOperationException("unique index"));

        var result = await Scan(service, w, w.Morning, checkIn: true, NorthOfOrigin(10), "shared");

        Assert.Equal((ErrorKind.Conflict, AttendanceScanReasons.DeviceUsed), (result.Error!.Kind, Reason(result.Error)));
        Assert.Empty(w.Store.Attendance);
        var kept = Assert.Single(w.Sessions.Attempts);
        Assert.Equal((AttendanceScanOutcome.Refused, AttendanceScanReasons.DeviceUsed), (kept.Outcome, kept.ReasonCode));
        Assert.Equal(kept.Id, result.Error.Details!["scanAttemptId"]);
        Assert.NotNull(Draft(result.Error));
    }

    // ---- The device rule ----

    [Fact]
    public async Task A_device_that_recorded_one_person_in_the_session_is_refused_for_another_and_the_refusal_is_kept()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.AddMember(w.Morning, null, w.Bao);
        var service = Build(w);
        var first = await Scan(service, w, w.Morning, true, NorthOfOrigin(10), "shared-phone");
        w.Caller = w.Bao;

        var second = await Scan(service, w, w.Morning, true, NorthOfOrigin(10), "shared-phone");
        var own = await Scan(service, w, w.Morning, true, NorthOfOrigin(10), "own-phone");

        Assert.True(first.IsSuccess);
        Assert.Equal(AttendanceScanReasons.DeviceUsed, Reason(second.Error));
        Assert.True(own.IsSuccess);
        Assert.Equal(1, w.Store.Attendance.Count(a => a.EmployeeId == w.Bao.Id));
        var refused = Assert.Single(w.Sessions.Attempts, a => a.Outcome == AttendanceScanOutcome.Refused);
        Assert.Equal((w.Bao.Id, AttendanceScanReasons.DeviceUsed), (refused.EmployeeId, refused.ReasonCode));
    }

    [Fact]
    public async Task The_same_person_scanning_again_from_the_same_device_is_the_time_already_recorded_not_a_device_refusal()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        var service = Build(w);
        await Scan(service, w, w.Morning, true, NorthOfOrigin(0), "phone");

        var again = await Scan(service, w, w.Morning, true, NorthOfOrigin(0), "phone");

        Assert.Equal(ErrorKind.Conflict, again.Error!.Kind);
        Assert.Null(Reason(again.Error));
        Assert.Single(w.Sessions.Attempts);
    }

    // ---- The session and the code ----

    [Fact]
    public async Task A_scan_of_a_code_of_a_closed_or_ended_session_is_refused_and_kept()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        var service = Build(w);
        var session = w.SessionFor(w.Morning, true);
        w.Codes["old"] = new PlanAttendanceCodeContent(w.Morning.Id, true, session.Id);
        w.Clock.Advance(TimeSpan.FromMinutes(16));

        var ended = await service.ScanAsync(new ScanPlanAttendance("old", "fake:z-lan", NorthOfOrigin(0), "d"), default);
        session.ExpiresAt = w.Clock.GetUtcNow().AddMinutes(5);
        session.ClosedAt = w.Clock.GetUtcNow();
        var closed = await service.ScanAsync(new ScanPlanAttendance("old", "fake:z-lan", NorthOfOrigin(0), "d"), default);

        Assert.All(new[] { ended, closed }, r => Assert.Equal(AttendanceScanReasons.SessionClosed, Reason(r.Error)));
        Assert.Equal(2, w.Sessions.Attempts.Count(a => a.ReasonCode == AttendanceScanReasons.SessionClosed));
        Assert.Empty(w.Store.Attendance);
    }

    [Fact]
    public async Task A_genuine_code_past_its_grace_is_refused_as_expired_and_kept_but_a_made_up_code_leaves_no_trace()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        var service = Build(w);
        var session = w.SessionFor(w.Morning, true);
        w.Codes["late"] = new PlanAttendanceCodeContent(w.Morning.Id, true, session.Id, Expired: true);

        var late = await service.ScanAsync(new ScanPlanAttendance("late", "fake:z-lan", NorthOfOrigin(0), "d"), default);
        var madeUp = await service.ScanAsync(new ScanPlanAttendance("nonsense", "fake:z-lan", NorthOfOrigin(0), "d"), default);

        Assert.Equal((ErrorKind.Validation, AttendanceScanReasons.CodeExpired), (late.Error!.Kind, Reason(late.Error)));
        Assert.Equal("QR code", late.Error.Details!["field"]);
        Assert.Equal(AttendanceScanReasons.CodeExpired, Assert.Single(w.Sessions.Attempts).ReasonCode);
        Assert.Equal(ErrorKind.Validation, madeUp.Error!.Kind);
        Assert.Null(Reason(madeUp.Error));
        Assert.Empty(w.Store.Attendance);
    }

    [Fact]
    public async Task A_person_not_on_the_plan_is_refused_as_before_and_the_scan_is_kept_with_no_request_to_send()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.Caller = w.Bao;

        var result = await Scan(Build(w), w, w.Morning, true, NorthOfOrigin(0), "d");

        Assert.Equal((ErrorKind.Validation, "Plan member"), (result.Error!.Kind, result.Error.Details!["field"]));
        Assert.False(result.Error.Details.ContainsKey("requestDraft"));
        Assert.Equal(AttendanceScanReasons.NotMember, Assert.Single(w.Sessions.Attempts).ReasonCode);
    }

    [Fact]
    public async Task The_owner_opens_a_session_with_the_zalo_position_and_gets_its_first_code()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.Cooperative.AttendanceRadiusMeters = 300;
        w.Cooperative.AttendanceSessionMinutes = 30;

        var opened = await OpenAsync(Build(w), w.Morning, "CheckIn", NorthOfOrigin(0));

        var session = opened.Value!.Session;
        Assert.Equal(("CheckIn", "Zalo", 300, true, "Chủ HTX"), (session.Action, session.LocationSource, session.RadiusMeters, session.IsOpen, session.OpenedBy));
        Assert.Equal(Start.AddMinutes(30), session.ExpiresAt);
        Assert.Equal((1, 0), (session.MemberCount, session.ScannedCount));
        Assert.Equal(session.Id, opened.Value.Code.SessionId);
        Assert.Equal(session.ExpiresAt, opened.Value.Code.SessionExpiresAt);
        Assert.Equal(30, opened.Value.Code.LifetimeSeconds);
        var kept = Assert.Single(w.Sessions.Sessions);
        Assert.Equal((AttendanceLocationSource.Zalo, w.Owner.Id), (kept.LocationSource, kept.OpenedByAccountId));
        Assert.InRange(kept.OriginLatitude!.Value, OriginLat - 0.000001m, OriginLat + 0.000001m);
        Assert.Contains(w.Audit.Added, e => e.Action == "AttendanceSession.Opened");
    }

    [Fact]
    public async Task A_session_opened_from_the_web_keeps_the_browser_as_the_source_and_the_accuracy_rounded_up()
    {
        var w = new World();

        var opened = await Build(w).OpenSessionAsync(w.Morning.Id, new OpenAttendanceSessionRequest("CheckOut", BrowserLocation: new BrowserLocation(10.1m, 106.1m, 12.2m)), default);

        Assert.Equal(("CheckOut", "Browser", 13), (opened.Value!.Session.Action, opened.Value.Session.LocationSource, opened.Value.Session.AccuracyMeters));
        Assert.False(Assert.Single(w.Sessions.Sessions).IsCheckIn);
    }

    [Fact]
    public async Task A_session_is_not_opened_without_the_position_of_the_person_or_with_one_that_is_not_valid()
    {
        var w = new World();
        var service = Build(w);

        var none = await service.OpenSessionAsync(w.Morning.Id, new OpenAttendanceSessionRequest("CheckIn"), default);
        var rejected = await service.OpenSessionAsync(w.Morning.Id, new OpenAttendanceSessionRequest("CheckIn", OwnerToken, "not a position"), default);
        var outOfRange = await service.OpenSessionAsync(w.Morning.Id, new OpenAttendanceSessionRequest("CheckIn", BrowserLocation: new BrowserLocation(91m, 0m, 5m)), default);
        var noAction = await service.OpenSessionAsync(w.Morning.Id, new OpenAttendanceSessionRequest("Later", OwnerToken, NorthOfOrigin(0)), default);

        Assert.Equal(AttendanceScanReasons.LocationRequired, Reason(none.Error));
        Assert.Equal("Location token", rejected.Error!.Details!["field"]);
        Assert.Equal("Browser location", outOfRange.Error!.Details!["field"]);
        Assert.Equal("Action", noAction.Error!.Details!["field"]);
        Assert.Empty(w.Sessions.Sessions);
    }

    [Fact]
    public async Task A_cooperative_that_does_not_require_a_position_opens_a_session_without_one()
    {
        var w = new World();
        w.Cooperative.AttendanceRequireLocation = false;

        var opened = await Build(w).OpenSessionAsync(w.Morning.Id, new OpenAttendanceSessionRequest("CheckIn"), default);

        var session = Assert.Single(w.Sessions.Sessions);
        Assert.Equal((false, (decimal?)null, (AttendanceLocationSource?)null), (session.RequireLocation, session.OriginLatitude, session.LocationSource));
        Assert.True(opened.IsSuccess);
    }

    [Theory]
    [InlineData(WorkDayPlanStatus.Staffing)]
    [InlineData(WorkDayPlanStatus.Ready)]
    public async Task A_session_is_opened_only_once_the_plan_is_locked(WorkDayPlanStatus status)
    {
        var w = new World();
        w.Morning.Status = status;

        var opened = await OpenAsync(Build(w), w.Morning, "CheckIn", NorthOfOrigin(0));

        Assert.Equal(WorkDayPlanGateRules.PlanNotLocked, Reason(opened.Error));
        Assert.Empty(w.Sessions.Sessions);
    }

    [Fact]
    public async Task One_session_is_open_per_plan_and_action_and_a_session_that_ended_is_closed_when_the_next_opens()
    {
        var w = new World();
        var service = Build(w);
        var first = await OpenAsync(service, w.Morning, "CheckIn", NorthOfOrigin(0));
        var checkOut = await OpenAsync(service, w.Morning, "CheckOut", NorthOfOrigin(0));

        var again = await OpenAsync(service, w.Morning, "CheckIn", NorthOfOrigin(0));
        w.Clock.Advance(TimeSpan.FromMinutes(20));
        var next = await OpenAsync(service, w.Morning, "CheckIn", NorthOfOrigin(0));

        Assert.True(first.IsSuccess);
        Assert.True(checkOut.IsSuccess);
        Assert.Equal((ErrorKind.Conflict, WorkDayPlanAttendanceService.SessionAlreadyOpen), (again.Error!.Kind, Reason(again.Error)));
        Assert.Equal(first.Value!.Session.Id, again.Error.Details!["sessionId"]);
        Assert.True(next.IsSuccess);
        var old = w.Sessions.Sessions.Single(s => s.Id == first.Value.Session.Id);
        Assert.Equal(old.ExpiresAt, old.ClosedAt);
        Assert.Equal(1, w.Sessions.Sessions.Count(s => s.IsCheckIn && s.ClosedAt is null));
    }

    [Fact]
    public async Task A_session_is_extended_from_its_end_or_from_now_once_it_ended_and_never_after_it_was_closed()
    {
        var w = new World();
        var service = Build(w);
        var opened = (await OpenAsync(service, w.Morning, "CheckIn", NorthOfOrigin(0))).Value!.Session;

        var extended = await service.ExtendSessionAsync(w.Morning.Id, opened.Id, default);
        w.Clock.Advance(TimeSpan.FromMinutes(40));
        var revived = await service.ExtendSessionAsync(w.Morning.Id, opened.Id, default);
        await service.CloseSessionAsync(w.Morning.Id, opened.Id, default);
        var afterClose = await service.ExtendSessionAsync(w.Morning.Id, opened.Id, default);

        Assert.Equal(Start.AddMinutes(30), extended.Value!.ExpiresAt);
        Assert.Equal(Start.AddMinutes(55), revived.Value!.ExpiresAt);
        Assert.True(revived.Value.IsOpen);
        Assert.Equal(AttendanceScanReasons.SessionClosed, Reason(afterClose.Error));
        Assert.Equal(ErrorKind.NotFound, (await service.ExtendSessionAsync(w.Afternoon.Id, opened.Id, default)).Error!.Kind);
        Assert.Contains(w.Audit.Added, e => e.Action == "AttendanceSession.Extended");
    }

    [Fact]
    public async Task A_session_is_never_extended_past_four_hours_from_its_opening()
    {
        var w = new World();
        var service = Build(w);
        var opened = (await OpenAsync(service, w.Morning, "CheckIn", NorthOfOrigin(0))).Value!.Session;

        // Open for 15 minutes, then 15 more each time: the extension that ends exactly 4 h after opening is allowed, the next is not.
        Result<AttendanceSessionView> last = null!;
        for (var i = 0; i < 15; i++)
        {
            last = await service.ExtendSessionAsync(w.Morning.Id, opened.Id, default);
            Assert.True(last.IsSuccess);
        }

        Assert.Equal(Start.AddHours(4), last.Value!.ExpiresAt);
        var tooLong = await service.ExtendSessionAsync(w.Morning.Id, opened.Id, default);
        Assert.Equal((ErrorKind.Conflict, WorkDayPlanAttendanceService.SessionTooLong), (tooLong.Error!.Kind, Reason(tooLong.Error)));
        Assert.Equal(Start.AddHours(4), w.Sessions.Sessions.Single().ExpiresAt);
    }

    [Fact]
    public async Task The_session_says_whether_it_can_be_extended_and_how_far_a_scan_may_be()
    {
        var w = new World();
        var service = Build(w);
        var opened = (await OpenAsync(service, w.Morning, "CheckIn", NorthOfOrigin(0))).Value!.Session;

        Assert.Equal((true, 200), (opened.CanExtend, opened.AllowedMeters));

        // Extend up to 4 hours: after the last extension that fits, no further one does; an ended or closed session cannot be extended either.
        var last = opened;
        for (var i = 0; i < 15; i++)
        {
            last = (await service.ExtendSessionAsync(w.Morning.Id, opened.Id, default)).Value!;
        }

        Assert.Equal((Start.AddHours(4), false), (last.ExpiresAt, last.CanExtend));
        var live = (await service.GetSessionAsync(w.Morning.Id, "CheckIn", default)).Value!.Session;
        Assert.False(live.CanExtend);

        var other = new World();
        var browser = (await Build(other).OpenSessionAsync(other.Morning.Id, new OpenAttendanceSessionRequest("CheckIn", BrowserLocation: new BrowserLocation(10m, 106m, 80m)), default)).Value!.Session;
        Assert.Equal((230, true), (browser.AllowedMeters, browser.CanExtend));
        var closed = (await Build(other).CloseSessionAsync(other.Morning.Id, browser.Id, default)).Value!;
        Assert.False(closed.CanExtend);
    }

    [Fact]
    public async Task Closing_a_session_kills_its_codes_and_closing_twice_changes_nothing()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        var service = Build(w);
        var opened = (await OpenAsync(service, w.Morning, "CheckIn", NorthOfOrigin(0))).Value!;
        w.Codes["shown"] = new PlanAttendanceCodeContent(w.Morning.Id, true, opened.Session.Id);

        var closed = await service.CloseSessionAsync(w.Morning.Id, opened.Session.Id, default);
        var closedAt = w.Sessions.Sessions.Single().ClosedAt;
        w.Clock.Advance(TimeSpan.FromMinutes(1));
        var twice = await service.CloseSessionAsync(w.Morning.Id, opened.Session.Id, default);
        var code = await service.IssueCodeAsync(w.Morning.Id, "CheckIn", default);
        var scan = await service.ScanAsync(new ScanPlanAttendance("shown", "fake:z-lan", NorthOfOrigin(0), "d"), default);

        Assert.False(closed.Value!.IsOpen);
        Assert.Equal(closedAt, w.Sessions.Sessions.Single().ClosedAt);
        Assert.False(twice.Value!.IsOpen);
        Assert.Equal(WorkDayPlanAttendanceService.NoOpenSession, Reason(code.Error));
        Assert.Equal(AttendanceScanReasons.SessionClosed, Reason(scan.Error));
        Assert.Empty(w.Store.Attendance);
    }

    [Fact]
    public async Task The_code_comes_from_the_open_session_and_is_refused_without_one_or_once_it_ended()
    {
        var w = new World();
        var service = Build(w);

        var none = await service.IssueCodeAsync(w.Morning.Id, "CheckIn", default);
        var opened = (await OpenAsync(service, w.Morning, "CheckIn", NorthOfOrigin(0))).Value!;
        var issued = await service.IssueCodeAsync(w.Morning.Id, "checkin", default);
        w.Clock.Advance(TimeSpan.FromMinutes(16));
        var ended = await service.IssueCodeAsync(w.Morning.Id, "CheckIn", default);
        var otherAction = await service.IssueCodeAsync(w.Morning.Id, "CheckOut", default);

        Assert.Equal(WorkDayPlanAttendanceService.NoOpenSession, Reason(none.Error));
        Assert.Equal((opened.Session.Id, "CheckIn"), (issued.Value!.SessionId, issued.Value.Action));
        Assert.Equal(AttendanceScanReasons.SessionClosed, Reason(ended.Error));
        Assert.Equal(WorkDayPlanAttendanceService.NoOpenSession, Reason(otherAction.Error));
    }

    [Fact]
    public async Task The_live_session_lists_who_scanned_with_the_distance_and_the_scans_it_refused()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.AddMember(w.Morning, null, w.Bao);
        var service = Build(w);
        await OpenAsync(service, w.Morning, "CheckIn", NorthOfOrigin(0));
        await Scan(service, w, w.Morning, true, NorthOfOrigin(40), "lan-phone");
        w.Clock.Advance(TimeSpan.FromMinutes(1));
        w.Caller = w.Bao;
        await Scan(service, w, w.Morning, true, NorthOfOrigin(900), "bao-phone");

        var live = (await service.GetSessionAsync(w.Morning.Id, "CheckIn", default)).Value!;

        Assert.Equal((2, 1, true), (live.Session.MemberCount, live.Session.ScannedCount, live.Session.IsOpen));
        Assert.NotNull(live.Code);
        var scanned = Assert.Single(live.Scanned);
        Assert.Equal(("Lan", "NV001"), (scanned.Name, scanned.Code));
        Assert.InRange(scanned.DistanceMeters!.Value, 39, 41);
        var refused = Assert.Single(live.Refused);
        Assert.Equal(("Bảo", "0912345678", AttendanceScanReasons.TooFar), (refused.Name, refused.PhoneNumber, refused.ReasonCode));
        Assert.Equal("Quá xa nơi điểm danh", refused.Reason);
        Assert.Equal(ErrorKind.NotFound, (await service.GetSessionAsync(w.Morning.Id, "CheckOut", default)).Error!.Kind);
    }

    // ---- A time typed in after a refusal, the plan and the sheet ----

    [Fact]
    public async Task A_time_recorded_by_hand_after_a_refused_scan_needs_a_reason_and_the_plan_shows_the_person_as_suspicious()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.AddMember(w.Morning, null, w.Bao);
        var service = Build(w);
        w.Caller = w.Bao;
        await Scan(service, w, w.Morning, true, NorthOfOrigin(900), "bao-phone");
        var bao = w.Morning.Members.Single(m => m.EmployeeId == w.Bao.Id);
        var lan = w.Morning.Members.Single(m => m.EmployeeId == w.Lan.Id);

        var without = await service.RecordForMemberAsync(w.Morning.Id, bao.Id, true, " ", default);
        var tooLong = await service.RecordForMemberAsync(w.Morning.Id, bao.Id, true, new string('x', 1001), default);
        var withReason = await service.RecordForMemberAsync(w.Morning.Id, bao.Id, true, "Điện thoại hết pin", default);
        w.Clock.Advance(TimeSpan.FromMinutes(1));
        var otherAction = await service.RecordForMemberAsync(w.Morning.Id, bao.Id, false, null, default);
        var unrefused = await service.RecordForMemberAsync(w.Morning.Id, lan.Id, true, null, default);

        Assert.Equal("Reason", without.Error!.Details!["field"]);
        Assert.Equal("Reason", tooLong.Error!.Details!["field"]);
        Assert.True(otherAction.IsSuccess);
        Assert.True(withReason.IsSuccess);
        Assert.True(unrefused.IsSuccess);
        var record = w.Store.Attendance.Single(a => a.EmployeeId == w.Bao.Id);
        Assert.Equal((AttendanceMethod.Manual, "Điện thoại hết pin"), (record.CheckInMethod, record.CheckInReason));
        var shown = withReason.Value!.Members!.Single(m => m.EmployeeId == w.Bao.Id);
        Assert.True(shown.Suspicious);
        Assert.Equal(AttendanceScanReasons.TooFar, Assert.Single(shown.RefusedScans!).ReasonCode);
        Assert.Null(shown.CheckInEvidence);
        Assert.False(unrefused.Value!.Members!.Single(m => m.EmployeeId == w.Lan.Id).Suspicious);
    }

    [Fact]
    public async Task A_scanned_time_shows_its_evidence_on_the_plan()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        var service = Build(w);
        await OpenAsync(service, w.Morning, "CheckIn", NorthOfOrigin(0));
        await Scan(service, w, w.Morning, true, NorthOfOrigin(35), "lan-phone");

        var plan = (await service.RecordForMemberAsync(w.Morning.Id, w.Morning.Members.Single().Id, false, null, default)).Value!;

        var member = Assert.Single(plan.Members!);
        var evidence = member.CheckInEvidence!;
        Assert.Equal((true, "Zalo", "Chủ HTX"), (evidence.Accepted, evidence.LocationSource, evidence.SessionOpenedBy));
        Assert.InRange(evidence.DistanceMeters!.Value, 34, 36);
        Assert.Equal(AttendanceLocationRules.DeviceLabel(w.Hasher.Hash("lan-phone")), evidence.DeviceLabel);
        Assert.False(member.Suspicious);
        Assert.Equal(AttendanceMethod.PlanCode, member.CheckInMethod);
        Assert.Null(member.CheckOutEvidence);
    }

    private static SheetCard CardOf(World w, AttendanceEvidenceIndex evidence)
    {
        var members = w.Morning.Members.ToList();
        var data = new SheetData([w.Lan], w.Store.Attendance, w.Store.Rows, members, [], [], [], evidence);
        return AttendanceSheetBuilder.Build(data, Today, Today, w.Clock.GetUtcNow().AddHours(8)).Single().Days.Single().Cards.Single();
    }

    [Fact]
    public async Task The_sheet_shows_how_each_time_was_recorded_with_its_scan_and_marks_a_card_suspicious_when_a_scan_was_refused()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        var service = Build(w);
        await Scan(service, w, w.Morning, true, NorthOfOrigin(820), "phone-a");
        var names = new Dictionary<Guid, string> { [w.Owner.Id] = "Chủ HTX" };

        // Refused only: no time, but the card is suspicious and lists the refusal.
        var refusedOnly = CardOf(w, new AttendanceEvidenceIndex(w.Sessions.Attempts, [], names));
        Assert.Equal((true, (string?)null, (AttendanceEvidence?)null), (refusedOnly.Suspicious, refusedOnly.CheckInMethod, refusedOnly.CheckInEvidence));
        var refusedScan = Assert.Single(refusedOnly.RefusedScans);
        Assert.Equal((AttendanceScanReasons.TooFar, "CheckIn"), (refusedScan.ReasonCode, refusedScan.Action));
        Assert.InRange(refusedScan.DistanceMeters!.Value, 819, 821);

        // Then the person in charge records the time by hand: still suspicious, method Manual, no scan behind it.
        w.Store.Attendance.Add(new Attendance { EmployeeId = w.Lan.Id, Date = Today, CheckInAt = Start, CheckInMethod = AttendanceMethod.Manual });
        var manual = CardOf(w, new AttendanceEvidenceIndex(w.Sessions.Attempts, [], names));
        Assert.Equal((true, "Manual", (AttendanceEvidence?)null), (manual.Suspicious, manual.CheckInMethod, manual.CheckInEvidence));

        // Then the person scans from close by: the QR time carries its evidence and the earlier refusal still shows.
        w.Store.Attendance.Clear();
        w.Caller = w.Lan;
        await Scan(service, w, w.Morning, true, NorthOfOrigin(20), "phone-b");
        var scanned = CardOf(w, new AttendanceEvidenceIndex(w.Sessions.Attempts, [], names));
        Assert.Equal(("QR", true), (scanned.CheckInMethod, scanned.Suspicious));
        Assert.Equal((true, "Zalo", "Chủ HTX"), (scanned.CheckInEvidence!.Accepted, scanned.CheckInEvidence.LocationSource, scanned.CheckInEvidence.SessionOpenedBy));
        Assert.Null(scanned.CheckOutMethod);
    }

    [Fact]
    public async Task A_time_an_approved_request_recorded_after_a_refused_scan_shows_as_a_request_with_the_refused_scan_as_evidence()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        var service = Build(w);
        await Scan(service, w, w.Morning, true, NorthOfOrigin(820), "phone-a");
        var attempt = w.Sessions.Attempts.Single();
        w.Store.Attendance.Add(new Attendance { EmployeeId = w.Lan.Id, Date = Today, CheckInAt = Start, CheckInMethod = AttendanceMethod.Request });
        var request = new EmployeeRequest
        {
            EmployeeId = w.Lan.Id, Type = EmployeeRequestType.MissedCheckIn, FromDate = Today, ToDate = Today, ScanAttemptId = attempt.Id, ScanAttempt = attempt,
        };

        var card = CardOf(w, new AttendanceEvidenceIndex(w.Sessions.Attempts, [request], new Dictionary<Guid, string> { [w.Owner.Id] = "Chủ HTX" }));

        Assert.Equal(("Request", true), (card.CheckInMethod, card.Suspicious));
        Assert.Equal((false, AttendanceScanReasons.TooFar, "Zalo"), (card.CheckInEvidence!.Accepted, card.CheckInEvidence.ReasonCode, card.CheckInEvidence.LocationSource));
        Assert.InRange(card.CheckInEvidence.DistanceMeters!.Value, 819, 821);
    }

    [Theory]
    [InlineData(AttendanceScanReasons.LocationRequired, true)]
    [InlineData(AttendanceScanReasons.TooFar, true)]
    [InlineData(AttendanceScanReasons.DeviceUsed, true)]
    [InlineData(AttendanceScanReasons.SessionClosed, true)]
    [InlineData(AttendanceScanReasons.CodeExpired, true)]
    [InlineData(AttendanceScanReasons.NotMember, false)]
    [InlineData(null, false)]
    public void Only_the_refusals_that_point_at_the_scan_make_a_card_suspicious(string? reason, bool suspicious)
    {
        Assert.Equal(suspicious, AttendanceScanReasons.IsSuspicious(reason));
    }
}
