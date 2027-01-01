using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Validation;
using CovenPad.Server.Auth;
using CovenPad.Server.Contracts;
using CovenPad.Server.Hubs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;

namespace CovenPad.Server;

public static class ApiEndpointExtensions
{
    private static string PairingCookieName(string requestId) => $"covenpad_pairing_{requestId}";

    public static WebApplication MapApiV1(this WebApplication app, IServiceProvider services)
    {
        // Capture application services once via closures (reliable for minimal APIs).
        var media = services.GetService<IMediaService>();
        var audio = services.GetService<IAudioService>();
        var files = services.GetService<IFileTransferService>();
        var exchange = services.GetService<ITextExchangeService>();
        var pairing = services.GetService<IPairingService>();
        var timer = services.GetService<ITimerService>();
        var caps = services.GetService<ICapabilityService>();
        var desktop = services.GetService<IRemoteDesktopService>();
        var devices = services.GetService<IDeviceRepository>();
        var transfers = services.GetService<ITransferRepository>();
        var texts = services.GetService<ITextRepository>();
        var revision = services.GetRequiredService<StateRevisionCounter>();

        var api = app.MapGroup("/api/v1");
        api.MapDesktop(devices, desktop);

        async Task<CapabilityState> CapabilitiesAsync(HttpContext ctx, DeviceInfo device)
        {
            var state = await caps!.GetCapabilitiesAsync(ctx.RequestAborted);
            var reason = !device.Permissions.Has(DevicePermission.DesktopControl) ? "Нет разрешения на управление рабочим столом"
                : !DesktopEndpoints.IsSecureLan(ctx) ? "Для рабочего стола нужен HTTPS в локальной сети"
                : desktop is null ? "Рабочий стол недоступен" : null;
            state.DesktopIntegration = new FeatureAvailability { Available = reason is null, Reason = reason };
            return state;
        }

        // Helper: require an authenticated, trusted device with a permission.
        Task<(DeviceInfo? Device, IResult? Error)> Require(HttpContext ctx, DevicePermission? p = null) =>
            CovenPadAuth.RequireDeviceAsync(ctx, devices, p);

        async Task<(TransferInfo? Transfer, IResult? Error)> RequireOwnedTransfer(
            HttpContext ctx, string transferId, TransferDirection? direction = null)
        {
            var (device, error) = await Require(ctx);
            if (error is not null) return (null, error);
            if (transfers is null) return (null, FilesUnavailable());
            var transfer = direction is null
                ? await transfers.GetByIdAsync(transferId, ctx.RequestAborted)
                : await transfers.GetSummaryAsync(transferId, ctx.RequestAborted);
            if (transfer is null) return (null, Results.NotFound());
            if (transfer.DeviceId != device!.Id || !device.Permissions.CanAccessFile(transfer.Direction)
                || (direction.HasValue && transfer.Direction != direction))
                return (null, Results.Problem(statusCode: 403, title: "Нет доступа к передаче", type: "forbidden"));
            return (transfer, null);
        }

        // ---------- Me / capabilities / state ----------
        api.MapGet("/me", async (HttpContext ctx) =>
        {
            var (device, error) = await Require(ctx);
            if (error is not null) return error;
            return Results.Ok(new
            {
                deviceId = device!.Id,
                displayName = device.DisplayName,
                clientPlatform = device.ClientPlatform,
                installationShortId = device.InstallationShortId,
                permissions = ContractMapper.MapPermissions(device.Permissions),
                serverVersion = CovenPad.Core.AppInfo.Version
            });
        });

        api.MapGet("/capabilities", async (HttpContext ctx) =>
        {
            var (device, error) = await Require(ctx);
            if (error is not null) return error;
            return caps is null
                ? Results.Problem(statusCode: 503, title: "Capabilities unavailable", type: "caps_unavailable")
                : Results.Ok(await CapabilitiesAsync(ctx, device!));
        });

        api.MapGet("/state", async (HttpContext ctx) =>
        {
            var (device, error) = await Require(ctx);
            if (error is not null) return error;
            // Return only modules the current device is permitted to access.
            var perms = device!.Permissions;
            var mediaSnap = (media is not null && perms.Has(DevicePermission.MediaRead))
                ? await media.GetSnapshotAsync(ctx.RequestAborted) : null;
            var audioSnap = (audio is not null && perms.Has(DevicePermission.AudioRead))
                ? await audio.GetSnapshotAsync(ctx.RequestAborted) : null;
            IEnumerable<TransferInfo> activeTransfers = transfers is not null
                && (perms.Has(DevicePermission.FileReceive) || perms.Has(DevicePermission.FileSend))
                ? (await transfers.GetActiveAsync(ctx.RequestAborted, device.Id))
                    .Where(t => t.DeviceId == device.Id && perms.CanAccessFile(t.Direction))
                : Enumerable.Empty<TransferInfo>();
            var timerInfo = (timer is not null && perms.Has(DevicePermission.TimerControl))
                ? await timer.GetAsync(ctx.RequestAborted) : null;
            var capState = caps is null ? null : await CapabilitiesAsync(ctx, device);
            return Results.Ok(new
            {
                revision = revision.Current,
                timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                media = mediaSnap,
                audio = audioSnap,
                activeTransfers = activeTransfers.Select(t => new { t.Id, t.OriginalName, t.State, t.ReceivedBytes, t.SizeBytes }),
                timer = timerInfo,
                capabilities = capState
            });
        });

        // ---------- Pairing ----------
        // Owner actions (create invite, approve, reject) are restricted to loopback
        // (the Windows owner). Mobile clients can only submit/poll/complete requests.
        api.MapPost("/pairing/invite", async (HttpContext ctx) =>
        {
            if (!IsOwnerRequest(ctx)) return Results.Problem(statusCode: 403, title: "Только локальный владелец может создать приглашение", type: "forbidden");
            if (pairing is null) return Results.Problem(statusCode: 503, title: "Pairing unavailable", type: "pairing_unavailable");
            var invite = await pairing.CreateInviteAsync();
            return Results.Ok(new PairingInviteResponse(invite.Id, invite.VerificationCode, invite.ExpiresAt.ToUnixTimeMilliseconds()));
        });

        api.MapPost("/pairing/approve/{requestId}", async (HttpContext ctx, string requestId, UpdatePermissionsRequest req) =>
        {
            if (!IsOwnerRequest(ctx)) return Results.Problem(statusCode: 403, title: "Только локальный владелец может подтвердить", type: "forbidden");
            if (pairing is null) return Results.Problem(statusCode: 503, title: "Pairing unavailable", type: "pairing_unavailable");
            if (req.Permissions is null) return Results.BadRequest();
            var permissions = ContractMapper.MapPermissions(req.Permissions);
            if (!permissions.HasValidDesktopPermissions)
                return Results.Problem(statusCode: 400, title: "Для клавиатуры нужен доступ к рабочему столу", type: "invalid_permissions");
            var device = await pairing.ApproveRequestAsync(requestId, permissions);
            if (device is null)
            {
                pairing.WriteDiagnostic("Ошибка подтверждения: заявка недействительна или истекла");
                return Results.Problem(statusCode: 410, title: "Запрос недействителен или истёк", type: "request_invalid");
            }
            return Results.Ok(new { deviceId = device.Id, displayName = device.DisplayName });
        });

        api.MapPost("/pairing/reject/{requestId}", async (HttpContext ctx, string requestId) =>
        {
            if (!IsOwnerRequest(ctx)) return Results.Problem(statusCode: 403, title: "Только локальный владелец может отклонить", type: "forbidden");
            if (pairing is null) return Results.Problem(statusCode: 503, title: "Pairing unavailable", type: "pairing_unavailable");
            await pairing.RejectRequestAsync(requestId);
            return Results.Ok(new { rejected = requestId });
        });

        api.MapPost("/pairing/request", async (HttpContext ctx, PairingRequestSubmitRequest req) =>
        {
            if (pairing is null) return Results.Problem(statusCode: 503, title: "Pairing unavailable", type: "pairing_unavailable");
            if (string.IsNullOrWhiteSpace(req.InviteId)) return Results.BadRequest();
            try
            {
                var request = await pairing.CreatePairingRequestAsync(
                    req.InviteId,
                    req.DeviceName,
                    req.VerificationCode,
                    ctx.RequestAborted,
                    req.InstallationId,
                    ClientPlatformDetector.Detect(ctx.Request.Headers.UserAgent.ToString()));
                ctx.Response.Cookies.Append(PairingCookieName(request.Id), request.ClientToken, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = ctx.Request.IsHttps,
                    Path = "/api/v1/pairing",
                    Expires = request.ExpiresAt,
                    IsEssential = true
                });
                return Results.Ok(new { requestId = request.Id, status = request.Status.ToString(), deviceName = request.DeviceName });
            }
            catch (InvalidOperationException ex)
            {
                pairing.WriteDiagnostic("Ошибка создания заявки: приглашение недействительно или истекло");
                return Results.Problem(statusCode: 410, title: ex.Message, type: "invite_invalid");
            }
        });

        api.MapGet("/pairing/request/{requestId}", async (HttpContext ctx, string requestId) =>
        {
            if (pairing is null) return Results.Problem(statusCode: 503, title: "Pairing unavailable", type: "pairing_unavailable");
            var request = await pairing.GetPairingRequestAsync(requestId);
            if (request is null || !IsPairingClient(ctx, request)) return Results.NotFound();
            return Results.Ok(new { requestId = request.Id, status = request.Status.ToString(), deviceName = request.DeviceName, expired = request.IsExpired });
        });

        api.MapPost("/pairing/complete", async (HttpContext ctx, PairingCompleteRequest req) =>
        {
            if (pairing is null) return Results.Problem(statusCode: 503, title: "Pairing unavailable", type: "pairing_unavailable");
            if (string.IsNullOrWhiteSpace(req.RequestId)) return Results.BadRequest();
            var request = await pairing.GetPairingRequestAsync(req.RequestId);
            if (request is null || !IsPairingClient(ctx, request)) return Results.NotFound();
            var device = await pairing.CompletePairingAsync(req.RequestId);
            if (device is null)
                return Results.Problem(statusCode: 410, title: "Запрос ещё не подтверждён владельцем или истёк", type: "pairing_not_approved");
            // Issue the session to THIS mobile client in response to its own request.
            await CovenPadAuth.SignInDeviceAsync(ctx, device);
            ctx.Response.Cookies.Delete(PairingCookieName(request.Id), new CookieOptions { Path = "/api/v1/pairing" });
            pairing.WriteDiagnostic("Сессия сопряжения выдана мобильному клиенту");
            return Results.Ok(new { deviceId = device.Id, displayName = device.DisplayName });
        });

        api.MapPost("/logout", async (HttpContext ctx) =>
        {
            if (CovenPadAuth.GetDeviceId(ctx.User) is { } id) desktop?.ReleasePointer(id);
            await CovenPadAuth.SignOutAsync(ctx);
            return Results.Ok(new { loggedOut = true });
        });

        // ---------- Media ----------
        IResult MediaUnavailable() => Results.Problem(statusCode: 409, title: "Медиаплеер недоступен", type: "media_not_available");
        var mediaGroup = api.MapGroup("/media");
        mediaGroup.MapGet("/", async (HttpContext ctx) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.MediaRead);
            if (error is not null) return error;
            return media is null ? MediaUnavailable() : Results.Ok(await media.GetSnapshotAsync());
        });
        mediaGroup.MapGet("/sessions", async (HttpContext ctx) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.MediaRead);
            if (error is not null) return error;
            return media is null ? MediaUnavailable() : Results.Ok(await media.GetSessionsAsync());
        });
        mediaGroup.MapPost("/select", async (HttpContext ctx, string sessionId) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.MediaControl);
            if (error is not null) return error;
            return media is null ? MediaUnavailable() : Results.Ok(new { selected = await media.SelectSessionAsync(sessionId) });
        });
        mediaGroup.MapPost("/play", MediaCommand(media, devices, m => m.PlayAsync()));
        mediaGroup.MapPost("/pause", MediaCommand(media, devices, m => m.PauseAsync()));
        mediaGroup.MapPost("/toggle", MediaCommand(media, devices, m => m.ToggleAsync()));
        mediaGroup.MapPost("/next", MediaCommand(media, devices, m => m.NextAsync()));
        mediaGroup.MapPost("/previous", MediaCommand(media, devices, m => m.PreviousAsync()));
        mediaGroup.MapPost("/seek", async (HttpContext ctx, MediaSeekRequest req) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.MediaControl);
            if (error is not null) return error;
            if (req.PositionMs < 0 || req.PositionMs > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond)
                return Results.Problem(statusCode: 400, title: "Некорректная позиция", type: "validation_error");
            return media is null ? MediaUnavailable() : Results.Ok(new { seeked = await media.SeekAsync(TimeSpan.FromMilliseconds(req.PositionMs)) });
        });
        mediaGroup.MapGet("/artwork/{artworkId}", async (HttpContext ctx, string artworkId) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.MediaRead);
            if (error is not null) return error;
            if (media is null) return MediaUnavailable();
            var bytes = await media.GetArtworkAsync(artworkId);
            return bytes is null ? Results.NotFound() : Results.File(bytes, "image/jpeg");
        });

        // ---------- Audio ----------
        IResult AudioUnavailable() => Results.Problem(statusCode: 409, title: "Аудио недоступно", type: "audio_not_available");
        var audioGroup = api.MapGroup("/audio");
        audioGroup.MapGet("/", async (HttpContext ctx) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.AudioRead);
            if (error is not null) return error;
            return audio is null ? AudioUnavailable() : Results.Ok(await audio.GetSnapshotAsync());
        });
        audioGroup.MapPut("/volume", async (HttpContext ctx, VolumeRequest req) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.AudioControl);
            if (error is not null) return error;
            if (audio is null) return AudioUnavailable();
            if (req.Value is < 0 or > 100) return Results.Problem(statusCode: 400, title: "Громкость должна быть 0–100", type: "validation_error");
            await audio.SetMasterVolumeAsync(req.Value);
            return Results.Ok(new { volume = req.Value });
        });
        audioGroup.MapPut("/mute", async (HttpContext ctx, MuteRequest req) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.AudioControl);
            if (error is not null) return error;
            if (audio is null) return AudioUnavailable();
            await audio.SetMuteAsync(req.Muted);
            return Results.Ok(new { muted = req.Muted });
        });
        audioGroup.MapGet("/sessions", async (HttpContext ctx) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.AudioRead);
            if (error is not null) return error;
            return audio is null ? AudioUnavailable() : Results.Ok(await audio.GetSessionsAsync());
        });
        audioGroup.MapPut("/sessions/{sessionId}/volume", async (HttpContext ctx, string sessionId, SessionVolumeRequest req) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.AudioControl);
            if (error is not null) return error;
            if (audio is null) return AudioUnavailable();
            if (req.Value is < 0 or > 100) return Results.Problem(statusCode: 400, title: "Громкость должна быть 0–100", type: "validation_error");
            var ok = await audio.SetSessionVolumeAsync(sessionId, req.Value);
            return ok ? Results.Ok(new { sessionId, volume = req.Value }) : Results.NotFound();
        });
        audioGroup.MapPut("/sessions/{sessionId}/mute", async (HttpContext ctx, string sessionId, SessionMuteRequest req) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.AudioControl);
            if (error is not null) return error;
            if (audio is null) return AudioUnavailable();
            var ok = await audio.SetSessionMuteAsync(sessionId, req.Muted);
            return ok ? Results.Ok(new { sessionId, muted = req.Muted }) : Results.NotFound();
        });
        audioGroup.MapGet("/devices", async (HttpContext ctx) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.AudioRead);
            if (error is not null) return error;
            return audio is null ? AudioUnavailable() : Results.Ok(await audio.GetOutputDevicesAsync());
        });

        // ---------- Transfers / files ----------
        IResult FilesUnavailable() => Results.Problem(statusCode: 409, title: "Передача файлов недоступна", type: "files_not_available");
        IResult StorageError() => Results.Problem(statusCode: 500, title: "Не удалось записать файл на компьютере", type: "storage_error");
        var transferGroup = api.MapGroup("/transfers");
        transferGroup.MapGet("/", async (HttpContext ctx) =>
        {
            var (device, error) = await Require(ctx);
            if (error is not null) return error;
            var send = device!.Permissions.Has(DevicePermission.FileSend);
            var receive = device.Permissions.Has(DevicePermission.FileReceive);
            if (!send && !receive)
                return Results.Problem(statusCode: 403, title: "Недостаточно разрешений", type: "forbidden");
            if (transfers is null) return FilesUnavailable();
            TransferDirection? direction = send && receive ? null : send ? TransferDirection.Upload : TransferDirection.Download;
            var owned = await transfers.GetRecentForDeviceAsync(device.Id, 100, ctx.RequestAborted, direction);
            return Results.Ok(owned.Where(t => t.DeviceId == device.Id && device.Permissions.CanAccessFile(t.Direction))
                .Select(t => new
                {
                    t.Id, t.DeviceId, t.Direction, t.OriginalName, t.StorageName, t.SizeBytes, t.ReceivedBytes,
                    t.State, t.ContentType, t.Sha256, t.CreatedAt, t.CompletedAt, t.ErrorCode, t.ChunkSize, t.ProgressPercent
                }));
        });
        transferGroup.MapPost("/", async (HttpContext ctx, CreateTransferRequest req) =>
        {
            var (device, error) = await Require(ctx, DevicePermission.FileSend);
            if (error is not null) return error;
            if (files is null) return FilesUnavailable();
            try
            {
                var transfer = await files.CreateUploadAsync(device!.Id, req.FileName, req.SizeBytes, req.ContentType, req.Sha256, ctx.RequestAborted);
                var chunkCount = TransferValidator.ChunkCount(transfer.SizeBytes, transfer.ChunkSize);
                return Results.Ok(new { transferId = transfer.Id, chunkSize = transfer.ChunkSize, chunkCount, receivedChunks = Array.Empty<int>(), state = transfer.State.ToString() });
            }
            catch (UnauthorizedAccessException)
            {
                return Results.Problem(statusCode: 403, title: "Нет доступа для записи файла", type: "forbidden");
            }
            catch (IOException) { return StorageError(); }
            catch (ArgumentException ex)
            {
                return Results.Problem(statusCode: 400, title: ex.Message, type: "invalid_transfer");
            }
            catch (TransferLimitException ex)
            {
                return Results.Problem(statusCode: 409, title: ex.Message, type: "transfer_limit",
                    extensions: new Dictionary<string, object?> { ["limit"] = ex.Limit });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Problem(statusCode: 409, title: ex.Message, type: "transfer_state");
            }
        });
        transferGroup.MapDelete("/", async (HttpContext ctx) =>
        {
            var (device, error) = await Require(ctx);
            if (error is not null) return error;
            var send = device!.Permissions.Has(DevicePermission.FileSend);
            var receive = device.Permissions.Has(DevicePermission.FileReceive);
            if (!send && !receive)
                return Results.Problem(statusCode: 403, title: "Недостаточно разрешений", type: "forbidden");
            if (files is null) return FilesUnavailable();
            TransferDirection? direction = send && receive ? null : send ? TransferDirection.Upload : TransferDirection.Download;
            var removed = await files.ClearHistoryAsync(device.Id, direction, ctx.RequestAborted);
            return Results.Ok(new { removed });
        });
        transferGroup.MapGet("/{transferId}", async (HttpContext ctx, string transferId) =>
        {
            var (transfer, error) = await RequireOwnedTransfer(ctx, transferId);
            return error ?? Results.Ok(transfer);
        });
        transferGroup.MapPost("/{transferId}/resume", async (HttpContext ctx, string transferId, ResumeUploadRequest request) =>
        {
            var (_, error) = await RequireOwnedTransfer(ctx, transferId, TransferDirection.Upload);
            if (error is not null) return error;
            if (files is null) return FilesUnavailable();
            try
            {
                var transfer = await files.ResumeUploadAsync(transferId, request, ctx.RequestAborted);
                return Results.Ok(new
                {
                    transferId = transfer.Id, transfer.ChunkSize, transfer.ReceivedChunks,
                    chunkCount = TransferValidator.ChunkCount(transfer.SizeBytes, transfer.ChunkSize)
                });
            }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: ex.Message, type: "invalid_resume"); }
            catch (InvalidDataException ex) { return Results.Problem(statusCode: 409, title: ex.Message, type: "resume_mismatch"); }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
            {
                return Results.Problem(statusCode: 409, title: ex.Message, type: "resume_changed");
            }
            catch (IOException) { return Results.Problem(statusCode: 409, title: "Невозможно прочитать временный файл", type: "resume_unavailable"); }
        });
        transferGroup.MapPut("/{transferId}/chunks/{chunkIndex}", async (HttpContext ctx, string transferId, int chunkIndex) =>
        {
            var (transfer, error) = await RequireOwnedTransfer(ctx, transferId, TransferDirection.Upload);
            if (error is not null) return error;
            if (files is null) return FilesUnavailable();
            var chunkCount = TransferValidator.ChunkCount(transfer!.SizeBytes, transfer.ChunkSize);
            if (chunkIndex < 0 || chunkIndex >= chunkCount)
                return Results.Problem(statusCode: 400, title: "Недопустимый номер части файла", type: "chunk_error");
            var expectedSize = (int)Math.Min(transfer.ChunkSize, transfer.SizeBytes - (long)chunkIndex * transfer.ChunkSize);
            if (ctx.Request.ContentLength is long contentLength && contentLength != expectedSize)
                return Results.Problem(statusCode: 400, title: $"Ожидалась часть размером {expectedSize} байт", type: "chunk_error");
            try
            {
                var t = await files.WriteChunkAsync(transferId, chunkIndex, ctx.Request.Body, ctx.RequestAborted);
                return Results.Ok(new ChunkUploadResult(true, t.ReceivedBytes, t.ProgressPercent));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                return Results.Problem(statusCode: 400, title: ex.Message, type: "chunk_error");
            }
            catch (IOException ex) when (ex is not BadHttpRequestException && !ctx.RequestAborted.IsCancellationRequested)
            {
                return StorageError();
            }
        });
        transferGroup.MapPost("/{transferId}/complete", async (HttpContext ctx, string transferId, CompleteTransferRequest? req) =>
        {
            var (_, error) = await RequireOwnedTransfer(ctx, transferId, TransferDirection.Upload);
            if (error is not null) return error;
            if (files is null) return FilesUnavailable();
            try
            {
                var t = await files.CompleteAsync(transferId, req?.Sha256, ctx.RequestAborted);
                return Results.Ok(new { transferId = t.Id, state = t.State.ToString(), storageName = t.StorageName, sha256 = t.Sha256 });
            }
            catch (IOException) { return StorageError(); }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException)
            {
                return Results.Problem(statusCode: 409, title: ex.Message, type: "complete_error");
            }
        });
        transferGroup.MapPost("/{transferId}/cancel", async (HttpContext ctx, string transferId) =>
        {
            var (_, error) = await RequireOwnedTransfer(ctx, transferId, TransferDirection.Upload);
            if (error is not null) return error;
            if (files is null) return FilesUnavailable();
            try
            {
                await files.CancelAsync(transferId, ctx.RequestAborted);
                return Results.Ok(new { cancelled = transferId });
            }
            catch (IOException) { return StorageError(); }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException)
            {
                return Results.Problem(statusCode: 409, title: ex.Message, type: "cancel_error");
            }
        });
        transferGroup.MapGet("/{transferId}/download", async (HttpContext ctx, string transferId) =>
        {
            var (transfer, error) = await RequireOwnedTransfer(ctx, transferId, TransferDirection.Download);
            if (error is not null) return error;
            if (files is null) return FilesUnavailable();
            var stream = await files.OpenDownloadAsync(transferId, ctx.RequestAborted);
            if (stream is null) return Results.NotFound();
            return Results.File(stream, transfer!.ContentType ?? "application/octet-stream", transfer.OriginalName, enableRangeProcessing: true);
        });

        // ---------- Text ----------
        IResult TextUnavailable() => Results.Problem(statusCode: 409, title: "Обмен текстом недоступен", type: "text_not_available");
        var textGroup = api.MapGroup("/text");
        textGroup.MapGet("/", async (HttpContext ctx) =>
        {
            var (device, error) = await Require(ctx);
            if (error is not null) return error;
            if (!device!.Permissions.Has(DevicePermission.TextSend) && !device.Permissions.Has(DevicePermission.TextReceive))
                return Results.Problem(statusCode: 403, title: "Недостаточно разрешений", type: "forbidden");
            if (exchange is null) return TextUnavailable();
            var owned = await exchange.GetRecentForDeviceAsync(device.Id, ctx.RequestAborted);
            return Results.Ok(owned.Where(m => m.DeviceId == device.Id && device.Permissions.CanAccessText(m.Direction)));
        });
        textGroup.MapPost("/", async (HttpContext ctx, SendTextRequest req) =>
        {
            var (device, error) = await Require(ctx, DevicePermission.TextSend);
            if (error is not null) return error;
            if (exchange is null) return TextUnavailable();
            var (ok, err) = TextValidator.Validate(req.Content);
            if (!ok) return Results.Problem(statusCode: 400, title: err, type: "invalid_text");
            TextMessage msg;
            if (!string.IsNullOrWhiteSpace(req.DeviceId) && req.DeviceId != device!.Id)
            {
                // Publishing from Windows to a selected device is an owner action.
                if (!IsOwnerRequest(ctx))
                    return Results.Problem(statusCode: 403, title: "Только владелец компьютера может выбрать получателя", type: "forbidden");
                var target = await devices!.GetByIdAsync(req.DeviceId, ctx.RequestAborted);
                if (target is null || !target.IsTrusted || !target.Permissions.Has(DevicePermission.TextReceive))
                    return Results.Problem(statusCode: 400, title: "Получатель недоступен или не имеет разрешения на получение текста", type: "invalid_recipient");
                msg = await exchange.SendToDeviceAsync(target.Id, req.Content, ctx.RequestAborted);
            }
            else
            {
                msg = await exchange.SendAsync(device!.Id, req.Content, ctx.RequestAborted);
            }
            return Results.Ok(msg);
        });
        textGroup.MapDelete("/{messageId}", async (HttpContext ctx, string messageId) =>
        {
            var (device, error) = await Require(ctx);
            if (error is not null) return error;
            if (!device!.Permissions.Has(DevicePermission.TextSend) && !device.Permissions.Has(DevicePermission.TextReceive))
                return Results.Problem(statusCode: 403, title: "Недостаточно разрешений", type: "forbidden");
            if (texts is null && exchange is null) return TextUnavailable();
            var message = exchange is not null
                ? await exchange.GetByIdAsync(messageId, ctx.RequestAborted)
                : await texts!.GetByIdAsync(messageId, ctx.RequestAborted);
            if (message is null) return Results.NotFound();
            if (message.DeviceId != device!.Id || !device.Permissions.CanAccessText(message.Direction))
                return Results.Problem(statusCode: 403, title: "Нет доступа к сообщению", type: "forbidden");
            if (exchange is not null) await exchange.DeleteAsync(message, ctx.RequestAborted);
            else await texts!.RemoveAsync(messageId, ctx.RequestAborted);
            return Results.Ok(new { removed = messageId });
        });
        textGroup.MapDelete("/", async (HttpContext ctx) =>
        {
            var (device, error) = await Require(ctx);
            if (error is not null) return error;
            if (!device!.Permissions.Has(DevicePermission.TextSend) && !device.Permissions.Has(DevicePermission.TextReceive))
                return Results.Problem(statusCode: 403, title: "Недостаточно разрешений", type: "forbidden");
            if (texts is null && exchange is null) return TextUnavailable();
            TransferDirection? direction = !device.Permissions.Has(DevicePermission.TextReceive) ? TransferDirection.Upload
                : !device.Permissions.Has(DevicePermission.TextSend) ? TransferDirection.Download : null;
            if (exchange is not null) await exchange.ClearForDeviceAsync(device.Id, ctx.RequestAborted, direction);
            else await texts!.ClearForDeviceAsync(device.Id, ctx.RequestAborted, direction);
            return Results.Ok(new { cleared = true });
        });

        // ---------- Timer ----------
        var timerGroup = api.MapGroup("/timer");
        timerGroup.MapGet("/", async (HttpContext ctx) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.TimerControl);
            if (error is not null) return error;
            return timer is null
                ? Results.Problem(statusCode: 503, title: "Timer unavailable", type: "timer_unavailable")
                : Results.Ok(await timer.GetAsync());
        });
        timerGroup.MapPost("/", async (HttpContext ctx, CreateTimerRequest req) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.TimerControl);
            if (error is not null) return error;
            if (timer is null) return Results.Problem(statusCode: 503, title: "Timer unavailable", type: "timer_unavailable");
            if (req.Minutes <= 0 || req.Minutes > 24 * 60) return Results.Problem(statusCode: 400, title: "Некорректное время", type: "invalid_timer");
            if (req.FadeSeconds is < 0) return Results.Problem(statusCode: 400, title: "Некорректная длительность затухания", type: "invalid_timer");
            if (!Enum.TryParse<TimerActionType>(req.Action, true, out var action) || !Enum.IsDefined(action))
                return Results.Problem(statusCode: 400, title: "Недопустимое действие", type: "invalid_timer_action");
            var info = await timer.StartAsync(TimeSpan.FromMinutes(req.Minutes), action, req.FadeSeconds ?? 0);
            return Results.Ok(info);
        });
        timerGroup.MapPost("/extend", async (HttpContext ctx, ExtendTimerRequest req) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.TimerControl);
            if (error is not null) return error;
            if (timer is null) return Results.Problem(statusCode: 503, title: "Timer unavailable", type: "timer_unavailable");
            if (req.Minutes <= 0 || req.Minutes > 24 * 60)
                return Results.Problem(statusCode: 400, title: "Некорректное время", type: "invalid_timer");
            try
            {
                await timer.ExtendAsync(TimeSpan.FromMinutes(req.Minutes));
                return Results.Ok(await timer.GetAsync());
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return Results.Problem(statusCode: 400, title: ex.Message, type: "invalid_timer");
            }
            catch (InvalidOperationException ex)
            {
                return Results.Problem(statusCode: 409, title: ex.Message, type: "timer_not_active");
            }
        });
        timerGroup.MapDelete("/", async (HttpContext ctx) =>
        {
            var (_, error) = await Require(ctx, DevicePermission.TimerControl);
            if (error is not null) return error;
            if (timer is null) return Results.Problem(statusCode: 503, title: "Timer unavailable", type: "timer_unavailable");
            await timer.CancelAsync();
            return Results.Ok(new { cancelled = true });
        });

        return app;
    }

    private static bool IsPairingClient(HttpContext ctx, DevicePairingRequest request)
    {
        if (!ctx.Request.Cookies.TryGetValue(PairingCookieName(request.Id), out var token) || string.IsNullOrEmpty(token))
            return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(token),
            Encoding.UTF8.GetBytes(request.ClientToken));
    }

    private static bool IsOwnerRequest(HttpContext ctx)
    {
        if (!IsLoopback(ctx)) return false;
        var host = ctx.Request.Host;
        if (!host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            && (!System.Net.IPAddress.TryParse(host.Host, out var hostIp) || !System.Net.IPAddress.IsLoopback(hostIp)))
            return false;

        var origins = ctx.Request.Headers.Origin;
        if (origins.Count == 0) return true; // non-browser owner/API clients
        var expectedOrigin = $"{ctx.Request.Scheme}://{host}";
        return origins.Any(origin => string.Equals(origin, expectedOrigin, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsLoopback(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        return ip is not null && System.Net.IPAddress.IsLoopback(ip);
    }

    private static Delegate MediaCommand(IMediaService? media, IDeviceRepository? devices, Func<IMediaService, Task<bool>> command) =>
        async (HttpContext ctx) =>
        {
            var (_, error) = await CovenPadAuth.RequireDeviceAsync(ctx, devices, DevicePermission.MediaControl);
            if (error is not null) return error;
            if (media is null) return Results.Problem(statusCode: 409, title: "Медиаплеер недоступен", type: "media_not_available");
            var ok = await command(media);
            return ok ? Results.Ok(new { success = true }) : Results.Problem(statusCode: 409, title: "Команда не выполнена", type: "command_failed");
        };
}
