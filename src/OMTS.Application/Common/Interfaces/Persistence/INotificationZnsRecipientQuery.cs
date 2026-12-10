using OMTS.Domain.Enums;

namespace OMTS.Application.Common.Interfaces.Persistence;

/// <summary>What the ZNS message of a notification needs to know about its recipient.</summary>
public interface INotificationZnsRecipientQuery
{
    /// <summary>The account, or null when there is none.</summary>
    Task<NotificationZnsRecipient?> FindAsync(Guid accountId, CancellationToken cancellationToken);
}

/// <param name="CustomerCode">The code of the trader's customer profile (KH000123); null for staff and for a trader with no profile.</param>
public sealed record NotificationZnsRecipient(SubjectType SubjectType, string DisplayName, string? PhoneNumber, string? CustomerCode);
