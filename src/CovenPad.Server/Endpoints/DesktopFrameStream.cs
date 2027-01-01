using System.Buffers.Binary;
using System.Diagnostics;
using CovenPad.Core.Models;
using CovenPad.Server.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CovenPad.Server;

/// <summary>Send a bounded run of frames in one private HTTPS response. Avoid a network
/// round trip per JPEG on high frame rates. Each write finishes before the next capture.</summary>
internal sealed class DesktopFrameStream(DesktopFrameQueue frames,
    int maxEdge, string monitor, int quality, int fps, Guid since) : IResult
{
    public async Task ExecuteAsync(HttpContext context)
    {
        var stopping = context.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);
        try { await StreamAsync(context, lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private async Task StreamAsync(HttpContext context, CancellationToken ct)
    {
        var id = CovenPadAuth.GetDeviceId(context.User)!;
        var expiry = (await context.AuthenticateAsync()).Properties?.ExpiresUtc;
        if (expiry is null) return;
        var response = context.Response;
        response.ContentType = "application/vnd.covenpad.frames";
        var writer = response.BodyWriter;
        var header = new byte[52];
        using var timer = new DesktopFrameTimer();
        var clock = Stopwatch.StartNew();
        var period = 1000d / fps;
        double deadline = 0, lastFrame = 0;
        var unchanged = 0;
        DesktopPoint? lastCursor = null;
        // Periodic renewal also bounds the lifetime of a stream if a browser disappears.
        while (clock.Elapsed.TotalSeconds < 30 && unchanged < fps)
        {
            await timer.DelayAsync(deadline - clock.Elapsed.TotalMilliseconds, ct);
            var now = clock.Elapsed.TotalMilliseconds;
            deadline = Math.Max(deadline + period, now + period / 2);
            ct.ThrowIfCancellationRequested();

            var capture = await frames.CaptureAsync(id, maxEdge, monitor, quality, ct, timer, expiry);
            if (capture is null) break;
            var (frame, throttled) = capture.Value;
            ct.ThrowIfCancellationRequested();
            if (throttled && now - lastFrame < 1000) continue;
            // The monitor ID fixes the geometry for this response. Re-query on a display change.
            if (frame?.FrameId is not { } frameId || frame.Monitor != monitor) break;
            lastFrame = now;
            var length = since == frameId ? 0 : frame.Jpeg.Length;
            unchanged = length == 0 && lastCursor == frame.Cursor ? unchanged + 1 : 0;
            since = frameId;
            lastCursor = frame.Cursor;

            // v1: little-endian JPEG length (zero = cursor only), physical X/Y (-1 = off
            // display), elapsed milliseconds and the same ASCII GUID as /frame, then JPEG.
            BinaryPrimitives.WriteInt32LittleEndian(header, length);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), frame.Cursor?.X ?? -1);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), frame.Cursor?.Y ?? -1);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), (int)now);
            frameId.TryFormat(header.AsSpan(16), out _, "D");
            header.CopyTo(writer.GetMemory(header.Length));
            writer.Advance(header.Length);
            var result = length == 0 ? await writer.FlushAsync(ct) : await writer.WriteAsync(frame.Jpeg, ct);
            if (result.IsCanceled || result.IsCompleted) break;
        }
    }
}
