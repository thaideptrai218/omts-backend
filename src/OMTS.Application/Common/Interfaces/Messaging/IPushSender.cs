using OMTS.Application.Common.Models;

namespace OMTS.Application.Common.Interfaces.Messaging;

/// <summary>
/// Push notification adapter (formerly API-02): delivers to the recipient account (the channel is Zalo ZNS/OA, which
/// finds the person from the account); the real provider is a later ticket, a fake with a dev inbox is used meanwhile.
/// </summary>
public interface IPushSender
{
    Task<DeliveryResult> SendAsync(PushMessage message, CancellationToken cancellationToken = default);
}

/// <param name="RecipientAccountId">The account the push is for; null for a push to an employee of the employee app (<paramref name="RecipientEmployeeId"/>).</param>
/// <param name="RecipientEmployeeId">The employee the push is for (BR-LABOR-04); employees have no account, no notification list and no kept row.</param>
/// <param name="NotificationId">The kept notification the push announces, so the app opens it (ACCOUNT-08.2).</param>
/// <param name="MessageCode">SRS code of <paramref name="Body"/>.</param>
/// <param name="MessageParams">
/// The parameters of <paramref name="MessageCode"/> as a JSON object (<c>MessageParameterJson</c>), so the device shows the
/// text in its own language; null when the message has none.
/// </param>
public sealed record PushMessage(
    Guid? RecipientAccountId,
    string Type,
    string Title,
    string? Body,
    string? RelatedRecordType,
    string? RelatedRecordCode,
    Guid? NotificationId = null,
    string? MessageCode = null,
    Guid? RelatedRecordId = null,
    string? MessageParams = null,
    Guid? RecipientEmployeeId = null);
