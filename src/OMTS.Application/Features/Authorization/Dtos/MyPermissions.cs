namespace OMTS.Application.Features.Authorization.Dtos;

/// <summary>Response of GET /me/permissions, used to build web/mobile menus.</summary>
/// <param name="RequiresPhoneVerification">
/// Always false since 06/12/2026: signing in on the web no longer asks for a verified phone number (the Mini App identifies people by their Zalo
/// link). Kept for the web and app builds that read it.
/// </param>
public sealed record MyPermissions(
    Guid AccountId,
    string SubjectType,
    bool IsCooperativeOwner,
    bool RequiresPasswordChange,
    bool RequiresPhoneVerification,
    IReadOnlyList<FunctionAccess> Functions,
    IReadOnlyList<GrantView> Grants);
