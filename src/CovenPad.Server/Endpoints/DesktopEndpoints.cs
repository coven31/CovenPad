using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using System.Net;

namespace CovenPad.Server;

internal static class DesktopEndpoints
{
    public static bool IsSecureLan(HttpContext ctx) => ctx.Request.IsHttps && IsLocal(ctx.Connection.RemoteIpAddress);

    public static void MapDesktop(this RouteGroupBuilder api, IDeviceRepository? devices, IRemoteDesktopService? desktop)
    {
        var group = api.MapGroup("/desktop");
        group.AddEndpointFilter(async (context, next) =>
        {
            var ctx = context.HttpContext;
            var (_, error) = await CovenPadAuth.RequireDeviceAsync(ctx, devices, DevicePermission.DesktopControl);
            if (error is not null) return error;
            if (!IsSecureLan(ctx))
                return Results.Problem(statusCode: 403, title: "Для рабочего стола нужен HTTPS в локальной сети", type: "desktop_https_required");
            if (ctx.Request.Headers["X-CovenPad-Desktop"] != "1")
                return Results.Problem(statusCode: 403, title: "Откройте вкладку рабочего стола в CovenPad", type: "forbidden");
            if (desktop is null)
                return Results.Problem(statusCode: 503, title: "Рабочий стол недоступен", type: "desktop_unavailable");
            return await next(context);
        });

        group.MapGet("/monitors", () => Results.Ok(desktop!.GetMonitors()));
        group.MapGet("/frame", (HttpContext ctx, int? maxEdge, string? monitor, int? quality, Guid? since) =>
        {
            if (maxEdge is < 640 or > 1920)
                return Results.Problem(statusCode: 400, title: "Некорректный размер кадра", type: "invalid_frame_size");
            if (quality is < 35 or > 90 || !DesktopMonitor.ValidId(monitor))
                return Results.Problem(statusCode: 400, title: "Проверьте монитор и качество изображения", type: "invalid_frame_options");
            var frame = desktop!.CaptureFrame(maxEdge, monitor, quality ?? 75);
            if (frame is null) return Results.NoContent();
            var headers = ctx.Response.Headers;
            headers["X-CovenPad-Width"] = frame.Width.ToString();
            headers["X-CovenPad-Height"] = frame.Height.ToString();
            if (frame.Monitor is { } id) headers["X-CovenPad-Monitor"] = id;
            if (frame.FrameId.HasValue) headers["X-CovenPad-Frame-Id"] = frame.FrameId.Value.ToString("D");
            if (frame.Cursor is { } cursor)
            {
                headers["X-CovenPad-Cursor-X"] = cursor.X.ToString();
                headers["X-CovenPad-Cursor-Y"] = cursor.Y.ToString();
            }
            // Metadata (including cursor position) is always current even if the image has not changed.
            if (since.HasValue && since == frame.FrameId) return Results.NoContent();
            return Results.File(frame.Jpeg, "image/jpeg");
        });
        group.MapPost("/pointer", (HttpContext ctx, DesktopPointer request) =>
        {
            if (!request.IsValid())
                return Results.Problem(statusCode: 400, title: "Некорректная команда мыши", type: "invalid_pointer");
            return desktop!.SendPointer(request, CovenPadAuth.GetDeviceId(ctx.User)!)
                ? Results.NoContent()
                : Results.Problem(statusCode: 409, title: "Windows не приняла команду мыши", type: "desktop_unavailable");
        });
    }

    private static bool IsLocal(IPAddress? ip)
    {
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        var bytes = ip.GetAddressBytes();
        return bytes is [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];
    }
}
