using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;

namespace CovenPad.Server.Auth;

/// <summary>
/// Helpers for the unified cookie authentication scheme. Identity is carried by a
/// "device_id" claim; endpoints resolve the device and enforce permissions.
/// </summary>
public static class CovenPadAuth
{
    public const string DeviceIdClaim = "device_id";
    // Browsers cap persistent cookies at about 400 days. Refresh on return.
    public static readonly TimeSpan DeviceSessionLifetime = TimeSpan.FromDays(400);

    public static string? GetDeviceId(ClaimsPrincipal? user) =>
        user?.FindFirst(DeviceIdClaim)?.Value;

    public static async Task SignInDeviceAsync(HttpContext ctx, DeviceInfo device)
    {
        var claims = new[]
        {
            new Claim(DeviceIdClaim, device.Id),
            new Claim(ClaimTypes.Name, device.DisplayName),
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await ctx.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties
            {
                IsPersistent = true,
                ExpiresUtc = DateTimeOffset.UtcNow.Add(DeviceSessionLifetime)
            });
    }

    public static Task SignOutAsync(HttpContext ctx) =>
        ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

    /// <summary>
    /// Resolves the current device from the authenticated principal and enforces trust
    /// and an optional permission. Returns a ProblemDetails result on failure.
    /// </summary>
    public static async Task<(DeviceInfo? Device, IResult? Error)> RequireDeviceAsync(
        HttpContext ctx, IDeviceRepository? devices, DevicePermission? permission = null, bool refresh = false)
    {
        if (devices is null)
            return (null, Results.Problem(statusCode: 503, title: "Device store unavailable", type: "devices_unavailable"));

        var deviceId = GetDeviceId(ctx.User);
        if (deviceId is null)
            return (null, Results.Problem(statusCode: 401, title: "Требуется авторизация", type: "unauthorized"));

        var device = ctx.Features.Get<DeviceInfo>();
        if (refresh || device?.Id != deviceId)
        {
            device = await devices.GetByIdAsync(deviceId, ctx.RequestAborted);
            ctx.Features.Set(device);
        }
        if (device is null || !device.IsTrusted)
            return (null, Results.Problem(statusCode: 401, title: "Сессия недействительна", type: "invalid_session"));

        if (permission is not null && !device.Permissions.Has(permission.Value))
            return (null, Results.Problem(statusCode: 403, title: "Недостаточно разрешений", type: "forbidden"));

        return (device, null);
    }
}
