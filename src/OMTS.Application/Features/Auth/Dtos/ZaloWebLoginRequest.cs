using System.ComponentModel.DataAnnotations;
using OMTS.Application.Common.Validation;

namespace OMTS.Application.Features.Auth.Dtos;

/// <summary>"Đăng nhập bằng Zalo" on the web, after Zalo sent the browser back with an authorization code.</summary>
/// <param name="Code">The <c>code</c> Zalo put on the web callback.</param>
/// <param name="CodeVerifier">The PKCE verifier the web made before sending the browser to Zalo (RFC 7636: 43 to 128 characters).</param>
/// <param name="DeviceId">Random id of this browser, base64url, at most 128 characters; missing or empty means no device.</param>
public sealed record ZaloWebLoginRequest(
    [Required, MaxLength(ZaloLinkRequest.MaxTokenLength)] string Code,
    [Required, MinLength(43), MaxLength(128), RegularExpression("^[A-Za-z0-9._~-]+$")] string CodeVerifier,
    string? DeviceName = null,
    [MaxLength(DeviceIds.MaxLength), RegularExpression(DeviceIds.AllowedPattern)] string? DeviceId = null);
