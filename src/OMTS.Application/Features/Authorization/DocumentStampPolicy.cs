namespace OMTS.Application.Features.Authorization;

/// <summary>A save request that carries who made the document and when; <see cref="WithoutStamp"/> is what a caller who may not choose them sends.</summary>
public interface IStampedRequest<TSelf> where TSelf : IStampedRequest<TSelf>
{
    /// <summary>
    /// The same request with every person and time field emptied, so the document takes the caller and the server's time (or keeps what it has).
    /// A date the document cannot be saved without is set to the date of <paramref name="now"/>.
    /// </summary>
    TSelf WithoutStamp(DateTimeOffset now);
}

/// <summary>
/// Who stamps a document: the person who made it and the time it carries. Only the Cooperative Owner may name another person or a time of
/// their own choosing. Any other account (Accountant, Zone Manager, staff with the right to create or edit the document) is stamped by the
/// system: the person is the caller on create and stays as saved on an edit, the time is the server's now on create and stays as saved on an
/// edit.
/// <para>
/// The rule is enforced by <b>ignoring</b>, never by refusing: for a non-Owner caller a service empties the person and time fields of the
/// request (<see cref="ForCallerAsync{TRequest}"/>) before it reads them, so the existing "left out" behaviour of each document gives
/// now and the caller on create and the stored values on an edit. The answer always shows the values actually saved. A document made by
/// the system (checkout, the customer's own app) is not covered: nobody there chooses a stamp.
/// </para>
/// </summary>
public sealed class DocumentStampPolicy(ZoneAccessGuard zoneAccess, TimeProvider timeProvider)
{
    /// <summary>True for the Cooperative Owner: the only account whose person and time fields are read from the request.</summary>
    public Task<bool> MayChooseAsync(CancellationToken cancellationToken) => zoneAccess.IsCooperativeOwnerAsync(cancellationToken);

    /// <summary>The request as the caller may make it: whole for the Owner, without its person and time fields for anyone else.</summary>
    public async Task<TRequest> ForCallerAsync<TRequest>(TRequest request, CancellationToken cancellationToken) where TRequest : IStampedRequest<TRequest> =>
        await MayChooseAsync(cancellationToken) ? request : request.WithoutStamp(timeProvider.GetUtcNow());
}
