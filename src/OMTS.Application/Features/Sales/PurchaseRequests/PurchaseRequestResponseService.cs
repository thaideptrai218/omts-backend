using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Notifications;
using OMTS.Application.Features.Sales.Orders;
using OMTS.Application.Features.Sales.Requests;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Sales.PurchaseRequests;

/// <summary>
/// SALE-03 – only the Cooperative Owner responds (API filter), once, while the request is Awaiting response or Awaiting staff
/// (BR-SALE-02). Owner decision of 29/11/2026: the harvest of the request is planned first (a harvest plan serving its order), and the Owner accepts only once every work day
/// plan of that harvest has enough people (<see cref="PurchaseRequestHarvestPlans"/>). Owner decision of 22/12/2026: a request with no harvest planned is also accepted from
/// weighed lots with enough kg left, which the Owner chooses (<see cref="PurchaseRequestLotStock"/>). The response is saved first; the trader is told afterwards, and a message that is not
/// accepted undoes nothing (GFR-06).
/// </summary>
public sealed class PurchaseRequestResponseService(
    IPurchaseRequestRepository requests,
    PurchaseRequestNotifications notifications,
    PurchaseRequestViews views,
    IPurchaseRequestFulfilment fulfilment,
    PurchaseStaffingService staffing,
    PurchaseRequestHarvestPlans harvestPlans,
    PurchaseRequestLotStock lotStock,
    SalesOrderFromRequestService orderFromRequest,
    INotificationDispatcher dispatcher,
    TraderMessageService traderMessages,
    ICurrentUser currentUser,
    IStatusCatalog statusCatalog,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    /// <summary>
    /// SALE-03.0: the accepted cages are the requested cages or fewer, and any date not before today, also an unchanged one. They are the
    /// cages and the pickup date of the staffing plan; the shifts the staff agreed to become their work assignments. The staff who agreed are
    /// told the request is accepted; those who had not answered yet are told their invitation is closed.
    /// </summary>
    public async Task<Result<PurchaseRequestView>> AcceptAsync(Guid requestId, AcceptPurchaseRequest entry, CancellationToken cancellationToken)
    {
        var (request, refused) = await LoadAwaitingAsync(requestId, entry.RowVersion, PurchaseRequestRules.AllowsResponse, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var note = PurchaseRequestRules.CleanText(entry.Note);
        var invalid = new List<string>();
        if (!PurchaseRequestRules.IsCages(entry.AcceptedCages) || entry.AcceptedCages > PurchaseRequestRules.AgreedCages(request!))
        {
            invalid.Add("Accepted cages");
        }

        var plannedOn = await harvestPlans.PlannedWorkDateAsync(request!, cancellationToken);
        if (entry.PickupDate is not { } pickupDate || pickupDate < timeProvider.Today() || pickupDate < plannedOn)
        {
            invalid.Add("Pickup date");
        }

        if (entry.PayLaterAgreed is null)
        {
            invalid.Add("Pay later");
        }

        if (note?.Length > PurchaseRequestRules.MaxTextLength)
        {
            invalid.Add("Note");
        }

        if (invalid.Count > 0)
        {
            return AppError.InvalidFields(invalid);
        }

        // Owner decision of 29/11/2026: the harvest is planned first, and the request is accepted once every work day plan of it has enough people.
        // Owner decision of 22/12/2026: without a harvest planned, the lots chosen must hold the kg instead.
        IReadOnlyList<string>? lotCodes = null;
        if (entry.HarvestLotIds is { Count: > 0 } lotIds && !await harvestPlans.HasPlanAsync(request!, cancellationToken))
        {
            var chosen = await lotStock.CheckAsync(request!, entry.AcceptedCages!.Value, lotIds, cancellationToken);
            if (!chosen.IsSuccess)
            {
                return chosen.Error!;
            }

            lotCodes = chosen.Value;
        }
        else if (await harvestPlans.AcceptRefusalAsync(request!, cancellationToken) is { } unplanned)
        {
            return unplanned;
        }

        request!.AcceptedCages = entry.AcceptedCages;
        request.AgreedPickupDate = entry.PickupDate;
        request.PayLaterAgreed = entry.PayLaterAgreed;
        await staffing.ActivateAssignmentsAsync(request, cancellationToken);
        var staff = request.ShiftInvitations.Where(i => i.Approved == true).Select(i => i.Employee.AccountId).OfType<Guid>().Distinct().ToList();
        await dispatcher.NotifyAsync(staff, "PURCHASE_SHIFT_CONFIRMED", "HTX đã nhận đơn",
            $"{request.Code}: HTX đã nhận đơn. Xem trạng thái ca ngày {request.WorkDate:dd/MM/yyyy} trong Công việc của tôi.",
            nameof(PurchaseRequest), request.Code, false, cancellationToken, request.Id);
        // Đã đủ người: lời mời chưa trả lời không còn trả lời được, báo để người đó khỏi giữ ngày.
        var unanswered = request.ShiftInvitations.Where(i => i.Approved is null).Select(i => i.Employee.AccountId).OfType<Guid>().Distinct().ToList();
        if (unanswered.Count > 0)
        {
            await dispatcher.NotifyAsync(unanswered, "PURCHASE_SHIFT_CLOSED", "Ca làm đã đóng",
                $"{request.Code}: đơn đã đủ người, không cần trả lời lời mời ca ngày {request.WorkDate:dd/MM/yyyy} nữa.",
                nameof(PurchaseRequest), request.Code, false, cancellationToken, request.Id);
        }
        return await SaveResponseAsync(request, StatusIds.PurchaseRequest.Accepted, note, "PurchaseRequest.Accepted", PurchaseRequestRules.AllowsResponse, cancellationToken, lotCodes);
    }

    /// <summary>
    /// Owner decisions of 29/11/2026: while the request waits for the answer, also once its harvest is planned (the plan does not have enough people, or anything else
    /// changes), the Owner proposes as many or fewer cages than the terms, a price per kg in whole VND and a pickup date (left out, that of the terms), not before today nor
    /// before the work day of the harvest planned; at least one of them other than the terms. The request waits for the trader (MSG-SALE-27), who agrees and the terms change,
    /// sends other terms back, or refuses and the request is cancelled. A request staffed the older way keeps its terms (MSG-GEN-01 on Work plan).
    /// </summary>
    public async Task<Result<PurchaseRequestView>> ProposeAsync(Guid requestId, ProposePurchaseRequest entry, CancellationToken cancellationToken)
    {
        var (request, refused) = await LoadAwaitingAsync(requestId, entry.RowVersion, PurchaseRequestRules.AllowsProposal, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        // A proposal agreed before is the terms now: the next one starts from it.
        PurchaseRequestRules.TakeAgreedProposal(request!);
        var note = PurchaseRequestRules.CleanText(entry.Note);
        var pickup = entry.PickupDate ?? request!.PickupDate;
        var plannedOn = await harvestPlans.PlannedWorkDateAsync(request!, cancellationToken);
        var invalid = new List<string>();
        if (!PurchaseRequestRules.IsCages(entry.Cages) || entry.Cages > request!.RequestedCages)
        {
            invalid.Add("Proposed cages");
        }

        if (!PurchaseRequestRules.IsPricePerKg(entry.PricePerKg))
        {
            invalid.Add("Proposed price per kg");
        }

        if (pickup < timeProvider.Today() || pickup < plannedOn)
        {
            invalid.Add("Proposed pickup date");
        }

        if (note?.Length > PurchaseRequestRules.MaxTextLength)
        {
            invalid.Add("Note");
        }

        if (invalid.Count > 0)
        {
            return AppError.InvalidFields(invalid);
        }

        if (entry.Cages == request!.RequestedCages && entry.PricePerKg == request.PricePerKg && pickup == request.PickupDate)
        {
            return AppError.Invalid("Proposal", "The proposal changes neither the cages, the price per kg nor the pickup date.");
        }

        if (await harvestPlans.HasOlderStaffingAsync(request, cancellationToken))
        {
            return AppError.Invalid("Work plan", "The request is staffed for its cages and date.");
        }

        var before = new { Status = statusCatalog.CodeOf(request.StatusId), Cages = request.RequestedCages, request.PricePerKg, request.PickupDate };
        request.ProposedCages = entry.Cages;
        request.ProposedPricePerKg = entry.PricePerKg;
        request.ProposedPickupDate = pickup;
        request.ProposalNote = note;
        request.ProposedAt = timeProvider.GetUtcNow();
        request.ProposedByAccountId = currentUser.AccountId;
        request.ProposalAgreedAt = null;
        request.StatusId = StatusIds.PurchaseRequest.AwaitingTraderAgreement;
        audit.Record(new AuditEntry("PurchaseRequest.Proposed", PurchaseRequestRules.RecordType)
        {
            RecordId = request.Id,
            RecordCode = request.Code,
            Before = before,
            After = new { Status = statusCatalog.CodeOf(request.StatusId), Cages = request.ProposedCages, PricePerKg = request.ProposedPricePerKg, PickupDate = pickup, Note = note },
        });
        var sending = await notifications.ProposalAsync(request, cancellationToken);
        if (await PurchaseRequestRules.SaveAsync(unitOfWork, request, PurchaseRequestRules.AllowsProposal, r => StatusNameAsync(r, cancellationToken), cancellationToken) is { } lost)
        {
            return lost;
        }

        if (sending is not null)
        {
            await traderMessages.DeliverAsync(sending);
        }

        return (await views.ForStaffAsync([request], cancellationToken))[0];
    }

    /// <summary>
    /// SALE-03.1: only the note is checked, also while the trader has not answered a proposal yet. The shifts the staff agreed to are let go,
    /// and the Draft order the request made is cancelled with the same reason in the same save.
    /// </summary>
    public Task<Result<PurchaseRequestView>> DeclineAsync(Guid requestId, DeclinePurchaseRequest entry, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(() => DeclineCoreAsync(requestId, entry, cancellationToken), result => result.IsSuccess, cancellationToken);

    private async Task<Result<PurchaseRequestView>> DeclineCoreAsync(Guid requestId, DeclinePurchaseRequest entry, CancellationToken cancellationToken)
    {
        var (request, refused) = await LoadAwaitingAsync(requestId, entry.RowVersion, PurchaseRequestRules.AllowsDecline, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var note = PurchaseRequestRules.CleanText(entry.Note);
        if (note is null || note.Length > PurchaseRequestRules.MaxTextLength)
        {
            return AppError.Invalid("Note");
        }

        await staffing.ReleaseAsync(request!, cancellationToken);
        await harvestPlans.CancelPlanAsync(request!, note, cancellationToken);
        await orderFromRequest.CancelDraftAsync(request!, currentUser.AccountId!.Value, note, cancellationToken);
        return await SaveResponseAsync(request!, StatusIds.PurchaseRequest.Declined, note, "PurchaseRequest.Declined", PurchaseRequestRules.AllowsDecline, cancellationToken);
    }

    // SALE-03.0.E1 comes first: a request the trader cancelled answers its status, not a stale form.
    private async Task<(PurchaseRequest? Request, AppError? Refused)> LoadAwaitingAsync(Guid requestId, string? rowVersion, Func<int, bool> allows, CancellationToken cancellationToken)
    {
        var request = await requests.GetAsync(requestId, cancellationToken);
        if (request is null)
        {
            return (null, AppError.NotFound);
        }

        if (!allows(request.StatusId))
        {
            return (null, PurchaseRequestRules.WrongStatus(await StatusNameAsync(request, cancellationToken)));
        }

        return (request, await rowVersions.CheckAsync(request, rowVersion, cancellationToken));
    }

    // SALE-03.0.E1 "shows its status", as the screen reads it: Fulfilled is worked out by the hook and has no status id.
    private async Task<string> StatusNameAsync(PurchaseRequest request, CancellationToken cancellationToken) =>
        request.StatusId == StatusIds.PurchaseRequest.Accepted && (await fulfilment.FulfilledAmongAsync([request.Id], cancellationToken)).Contains(request.Id)
            ? PurchaseRequestRules.FulfilledStatus
            : statusCatalog.DisplayNameOf(request.StatusId);

    private async Task<Result<PurchaseRequestView>> SaveResponseAsync(
        PurchaseRequest request, int newStatusId, string? note, string auditAction, Func<int, bool> allows, CancellationToken cancellationToken,
        IReadOnlyList<string>? lotCodes = null)
    {
        var before = request.StatusId;
        request.StatusId = newStatusId;
        request.ResponseNote = note;
        request.RespondedAt = timeProvider.GetUtcNow();
        request.RespondedByAccountId = currentUser.AccountId;
        audit.Record(new AuditEntry(auditAction, PurchaseRequestRules.RecordType)
        {
            RecordId = request.Id,
            RecordCode = request.Code,
            Before = new { Status = statusCatalog.CodeOf(before) },
            After = new { Status = statusCatalog.CodeOf(newStatusId), request.AcceptedCages, request.AgreedPickupDate, request.PayLaterAgreed, Note = note, HarvestLots = lotCodes },
        });
        var sending = await notifications.ResponseAsync(request, cancellationToken);
        if (await PurchaseRequestRules.SaveAsync(unitOfWork, request, allows, r => StatusNameAsync(r, cancellationToken), cancellationToken) is { } lost)
        {
            return lost;
        }

        if (sending is not null)
        {
            await traderMessages.DeliverAsync(sending);
        }

        return (await views.ForStaffAsync([request], cancellationToken))[0];
    }
}
