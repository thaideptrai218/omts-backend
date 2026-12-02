namespace OMTS.Application.Common.Interfaces.Identity;

/// <summary>
/// Turns the device id the Mini App sends with an attendance scan into what is kept: a keyed hash (HMAC-SHA256 with a server key, as 64 lower-case hex characters), so the stored value says nothing about
/// the id and cannot be worked out from a guessed id without the key. The "one device, one person per session" rule is a deterrent, not a proof: an id is chosen by the app.
/// </summary>
public interface IAttendanceDeviceHasher
{
    string Hash(string deviceId);
}
