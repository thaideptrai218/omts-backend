using Microsoft.EntityFrameworkCore;
using OMTS.Application.Common.Interfaces.Persistence;

namespace OMTS.Infrastructure.Persistence.Repositories;

internal sealed class NotificationZnsRecipientQuery(OmtsDbContext db) : INotificationZnsRecipientQuery
{
    public Task<NotificationZnsRecipient?> FindAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Accounts.AsNoTracking()
            .Where(a => a.Id == accountId)
            .Select(a => new NotificationZnsRecipient(a.SubjectType, a.DisplayName, a.PhoneNumber, a.Customer == null ? null : a.Customer.Code))
            .FirstOrDefaultAsync(cancellationToken);
}
