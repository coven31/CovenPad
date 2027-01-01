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
            // Input permissions may have changed since authentication while the request body was arriving.
            var (_, error) = await CovenPadAuth.RequireDeviceAsync(ctx, devices, DevicePermission.DesktopControl,
                refresh: HttpMethods.IsPost(ctx.Request.Method));
            if (error is not null) return error;
            if (!IsSecureLan(ctx))
                return Results.Problem(statusCode: 403, title: "Для рабочего стола нужен HTTPS в локальной сети", type: "desktop_https_required");
            if (ctx.Request.Headers["X-CovenPad-Desktop"] != "1")
                return Results.Problem(statusCode: 403, title: "Откройте вкладку рабочего стола в CovenPad", type: "forbidden");
            if (desktop is null)
                return Results.Problem(statusCode: 503, title: "Рабочий стол недоступен", type: "desktop_unavailable");
            return await next(context);
        });

        // The group filter requires both services before invoking any endpoint.
        var frames = new DesktopFrameQueue(devices!, desktop!);
        group.MapGet("/monitors", () => Results.Ok(desktop!.GetMonitors()));
        group.MapGet("/frame", async Task<IResult> (HttpContext ctx, int? maxEdge, string? monitor, int? quality, Guid? since) =>
        {
            if (maxEdge is < 640 or > 1920)
                return Results.Problem(statusCode: 400, title: "Некорректный размер кадра", type: "invalid_frame_size");
            if (quality is < 35 or > 90 || !DesktopMonitor.ValidId(monitor))
                return Results.Problem(statusCode: 400, title: "Проверьте монитор и качество изображения", type: "invalid_frame_options");
            var capture = await frames.CaptureAsync(CovenPadAuth.GetDeviceId(ctx.User)!, maxEdge, monitor,
                quality ?? 75, ctx.RequestAborted);
            if (capture is null) return Results.Problem(statusCode: 403, title: "Доступ отозван", type: "forbidden");
            var (frame, throttled) = capture.Value;
            var headers = ctx.Response.Headers;
            if (throttled) headers["X-CovenPad-Throttled"] = "1";
            if (frame is null) return Results.NoContent();
            headers["X-CovenPad-Frame-Stream"] = "1";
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
        group.MapGet("/stream", IResult (int maxEdge, string monitor, int quality, int fps, Guid since) =>
        {
            if (maxEdge is < 640 or > 1920 || quality is < 35 or > 90 || fps is not (30 or 60)
                || !DesktopMonitor.ValidId(monitor) || since == Guid.Empty)
                return Results.Problem(statusCode: 400, title: "Проверьте параметры изображения", type: "invalid_frame_options");
            return new DesktopFrameStream(frames, maxEdge, monitor, quality, fps, since);
        });
        group.MapPost("/pointer", (HttpContext ctx, DesktopPointer request) =>
        {
            if (!request.IsValid())
                return Results.Problem(statusCode: 400, title: "Некорректная команда мыши", type: "invalid_pointer");
            return desktop!.SendPointer(request, CovenPadAuth.GetDeviceId(ctx.User)!)
                ? Results.NoContent()
                : Results.Problem(statusCode: 409, title: "Windows не приняла команду мыши", type: "desktop_unavailable");
        });
        group.MapPost("/keyboard", async (HttpContext ctx, DesktopKeyboard request) =>
        {
            // A device approved for screen and mouse alone must never inherit keyboard access.
            var (device, error) = await CovenPadAuth.RequireDeviceAsync(ctx, devices, DevicePermission.DesktopKeyboard);
            if (error is not null) return error;
            if (!request.IsValid())
                return Results.Problem(statusCode: 400, title: "Некорректный ввод с клавиатуры", type: "invalid_keyboard");
            ctx.RequestAborted.ThrowIfCancellationRequested();
            return desktop!.SendKeyboard(request, device!.Id)
                ? Results.NoContent()
                : Results.Problem(statusCode: 409, title: "Проверьте активное окно Windows", type: "keyboard_unavailable");
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));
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
