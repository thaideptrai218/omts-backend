using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Filters;
using OMTS.Api.Common;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Messages;
using OMTS.Application.Features.Authorization;

namespace OMTS.Api.Filters;

/// <summary>
/// Global gate for authenticated requests: while a temporary password is in use (ACCOUNT-02 step 6), only endpoints marked
/// <see cref="AllowWhenPasswordChangeRequiredAttribute"/> stay reachable. Signing in no longer asks for a verified phone number
/// (owner decision of 06/12/2026: the Mini App identifies people by their Zalo link, the web needs none). Runs before
/// <see cref="RequirePermissionAttribute"/>.
/// </summary>
public sealed class AccountStateGateFilter(ICurrentUser currentUser, PermissionService permissionService) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var metadata = context.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any()
            || context.HttpContext.User.Identity?.IsAuthenticated != true
            || currentUser.AccountId is not { } accountId)
        {
            return;
        }

        var access = await permissionService.GetAccessAsync(accountId, context.HttpContext.RequestAborted);
        if (access is null)
        {
            return;
        }

        if (access.RequiresPasswordChange && !metadata.OfType<AllowWhenPasswordChangeRequiredAttribute>().Any())
        {
            context.Result = ProblemResults.Create(StatusCodes.Status403Forbidden, UserMessages.PasswordChangeRequired);
        }
    }
}
