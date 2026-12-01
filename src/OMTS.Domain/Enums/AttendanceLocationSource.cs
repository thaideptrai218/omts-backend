namespace OMTS.Domain.Enums;

/// <summary>Where the position of an attendance session came from: the Zalo Mini App (exchanged by the server) or the browser of the web app, which is easier to fake.</summary>
public enum AttendanceLocationSource
{
    Zalo,
    Browser,
}
