using OMTS.Application.Common.Models;

namespace OMTS.Application.Common.Interfaces.Messaging;

/// <summary>
/// One Zalo Notification Service (ZNS) message: a template of the Official Account filled with <paramref name="Data"/> and sent to a phone number. <paramref name="PhoneNumber"/> is in the
/// international form Zalo asks for (84912345678); <paramref name="TrackingId"/> names the message in the Zalo reports.
/// </summary>
public sealed record ZnsMessage(string PhoneNumber, string TemplateId, IReadOnlyDictionary<string, string> Data, string TrackingId);

/// <summary>
/// The ZNS channel of the Official Account: a message that rings the phone of someone who has the Zalo app, since a Mini App cannot push by itself. Provider errors and timeouts are returned as a
/// failed <see cref="DeliveryResult"/>, never thrown; the business change that wanted the message is never undone by it.
/// </summary>
public interface IZnsSender
{
    Task<DeliveryResult> SendAsync(ZnsMessage message, CancellationToken cancellationToken = default);
}
