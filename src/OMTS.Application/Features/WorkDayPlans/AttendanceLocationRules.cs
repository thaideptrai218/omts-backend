namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>The reason codes of a refused scan of an attendance code (the <c>reasonCode</c> of the 409, and the reason kept with the scan).</summary>
public static class AttendanceScanReasons
{
    /// <summary>No position of the employee could be had (location off, no token, a token Zalo did not accept).</summary>
    public const string LocationRequired = "LOCATION_REQUIRED";

    /// <summary>The employee is further from the point of the session than the radius allows.</summary>
    public const string TooFar = "TOO_FAR";

    /// <summary>The device already recorded a time of another employee in the session.</summary>
    public const string DeviceUsed = "DEVICE_USED";

    /// <summary>The session was closed or has ended.</summary>
    public const string SessionClosed = "SESSION_CLOSED";

    /// <summary>The code is genuine but past its expiry and the grace after it (a photo of a code sent on).</summary>
    public const string CodeExpired = "CODE_EXPIRED";

    /// <summary>The employee is not a confirmed person of the plan.</summary>
    public const string NotMember = "NOT_MEMBER";

    /// <summary>The refusals that make a cell of the attendance sheet "Nghi vấn": everything but a scan of someone who is not on the plan, who has no cell there.</summary>
    public static bool IsSuspicious(string? reasonCode) => reasonCode is LocationRequired or TooFar or DeviceUsed or SessionClosed or CodeExpired;

    /// <summary>The refusal as the person in charge reads it on the screen of the session and the sheet.</summary>
    public static string Label(string? reasonCode) => reasonCode switch
    {
        LocationRequired => "Không lấy được vị trí",
        TooFar => "Quá xa điểm điểm danh",
        DeviceUsed => "Điện thoại đã quét cho người khác",
        SessionClosed => "Phiên điểm danh đã đóng",
        CodeExpired => "Mã đã hết hạn",
        NotMember => "Không thuộc kế hoạch",
        _ => reasonCode ?? string.Empty,
    };
}

/// <summary>The measures of the location check of an attendance scan.</summary>
public static class AttendanceLocationRules
{
    /// <summary>The accuracy of the position of the session, in metres, counts for at most this much more distance.</summary>
    public const int MaxAccuracyAllowanceMeters = 100;

    private const double EarthRadiusMeters = 6_371_000;

    /// <summary>The great-circle distance in whole metres between two positions (haversine).</summary>
    public static int DistanceMeters(decimal fromLatitude, decimal fromLongitude, decimal toLatitude, decimal toLongitude)
    {
        var (lat1, lat2) = (ToRadians((double)fromLatitude), ToRadians((double)toLatitude));
        var dLat = lat2 - lat1;
        var dLng = ToRadians((double)(toLongitude - fromLongitude));
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(lat1) * Math.Cos(lat2) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return (int)Math.Round(2 * EarthRadiusMeters * Math.Asin(Math.Min(1, Math.Sqrt(a))), MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// The furthest a scan may be from the point of the session: the radius plus the accuracy of the position (at most <see cref="MaxAccuracyAllowanceMeters"/>), or, when the position carries no accuracy
    /// (a Zalo position), the GPS allowance of the settings (also at most <see cref="MaxAccuracyAllowanceMeters"/>).
    /// </summary>
    public static int AllowedMeters(int radiusMeters, int? accuracyMeters, int gpsAllowanceMeters) =>
        radiusMeters + Math.Clamp(accuracyMeters ?? gpsAllowanceMeters, 0, MaxAccuracyAllowanceMeters);

    public static bool IsWithin(int distanceMeters, int radiusMeters, int? accuracyMeters, int gpsAllowanceMeters) =>
        distanceMeters <= AllowedMeters(radiusMeters, accuracyMeters, gpsAllowanceMeters);

    /// <summary>A coordinate as it is kept: four decimals, about 11 metres, enough to show where a scan was and too coarse to follow a person.</summary>
    public static decimal RoundCoordinate(decimal degrees) => decimal.Round(degrees, 4, MidpointRounding.AwayFromZero);

    /// <summary>A short name of a hashed device, enough to see that two scans came from the same one.</summary>
    public static string DeviceLabel(string? deviceHash) => string.IsNullOrEmpty(deviceHash) ? string.Empty : $"#{deviceHash[..6]}";

    private static double ToRadians(double degrees) => degrees * Math.PI / 180;
}
