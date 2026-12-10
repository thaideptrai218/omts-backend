using System.Globalization;

namespace OMTS.Application.Common;

/// <summary>
/// The values of a ZNS template. Zalo refuses the whole message when a value is longer than its parameter allows (-1121) or when one is missing (-1122), so every text is cut to the
/// length its template was registered with and an empty one gets a placeholder.
/// </summary>
public static class ZnsValues
{
    private const string Empty = "Đang cập nhật";

    /// <param name="maxLength">The length shown for the parameter in the template ("Tên khách hàng (30)").</param>
    public static string Text(string? value, int maxLength)
    {
        var text = string.IsNullOrWhiteSpace(value) ? Empty : value.Trim();
        return text.Length <= maxLength ? text : text[..maxLength].TrimEnd();
    }

    /// <summary>A date parameter that shows a moment, in Vietnam time: "13:01:00 20/12/2026".</summary>
    public static string Time(DateTimeOffset at) => at.ToOffset(BusinessClock.UtcOffset).ToString("HH:mm:ss dd/MM/yyyy", CultureInfo.InvariantCulture);

    /// <summary>A date parameter that shows a day: "05/12/2026".</summary>
    public static string Date(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
