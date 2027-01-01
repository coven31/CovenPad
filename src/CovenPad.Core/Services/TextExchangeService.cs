using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;

namespace CovenPad.Core.Services;

public sealed class TextExchangeService : ITextExchangeService
{
    private static readonly TimeSpan TransientMessageLifetime = TimeSpan.FromMinutes(15);
    private readonly ITextRepository _repo;
    private readonly object _sync = new();
    private readonly Dictionary<string, List<TextMessage>> _transient = new();

    public event Action<TextMessage>? MessageReceived;
    public event Action<string?>? MessagesRemoved;

    public TextExchangeService(ITextRepository repo) => _repo = repo;

    public async Task<TextMessage> SendAsync(string deviceId, string content, CancellationToken ct = default)
    {
        var message = new TextMessage
        {
            DeviceId = deviceId,
            Direction = TransferDirection.Upload,
            Content = content
        };
        return await PublishAsync(message, ct);
    }

    public async Task<TextMessage> SendToDeviceAsync(string targetDeviceId, string content, CancellationToken ct = default)
    {
        var message = new TextMessage
        {
            DeviceId = targetDeviceId,
            Direction = TransferDirection.Download,
            Content = content
        };
        return await PublishAsync(message, ct);
    }

    private async Task<TextMessage> PublishAsync(TextMessage message, CancellationToken ct)
    {
        var saved = await _repo.AppendAsync(message, ct);
        lock (_sync)
        {
            if (!_transient.TryGetValue(saved.DeviceId, out var messages))
            {
                messages = new List<TextMessage>();
                _transient[saved.DeviceId] = messages;
            }
            messages.RemoveAll(m => m.Id == saved.Id);
            messages.Add(saved);
            TrimTransient(messages);
        }
        // Real-time delivery is independent from persistent history.
        RaiseReceived(saved);
        return saved;
    }

    public async Task<IReadOnlyList<TextMessage>> GetRecentAsync(CancellationToken ct = default)
    {
        var persisted = await _repo.GetRecentAsync(100, ct);
        List<TextMessage> transient;
        lock (_sync)
        {
            foreach (var messages in _transient.Values) messages.RemoveAll(IsExpired);
            transient = _transient.Values.SelectMany(messages => messages).ToList();
        }
        var byId = new Dictionary<string, TextMessage>(StringComparer.Ordinal);
        foreach (var message in persisted) byId[message.Id] = message;
        foreach (var message in transient) byId[message.Id] = message;
        return byId.Values.OrderByDescending(m => m.CreatedAt).Take(100).ToArray();
    }

    public async Task<TextMessage?> GetByIdAsync(string messageId, CancellationToken ct = default)
    {
        lock (_sync)
        {
            foreach (var messages in _transient.Values)
            {
                messages.RemoveAll(IsExpired);
                var message = messages.FirstOrDefault(m => m.Id == messageId);
                if (message is not null) return message;
            }
        }
        return await _repo.GetByIdAsync(messageId, ct);
    }

    public async Task<IReadOnlyList<TextMessage>> GetRecentForDeviceAsync(string deviceId, CancellationToken ct = default)
    {
        var persisted = await _repo.GetRecentForDeviceAsync(deviceId, 100, ct);
        List<TextMessage> transient;
        lock (_sync)
        {
            if (_transient.TryGetValue(deviceId, out var stored))
            {
                stored.RemoveAll(IsExpired);
                transient = stored.ToList();
            }
            else transient = new List<TextMessage>();
        }

        var byId = new Dictionary<string, TextMessage>(StringComparer.Ordinal);
        foreach (var message in persisted)
            if (message.DeviceId == deviceId) byId[message.Id] = message;
        foreach (var message in transient) byId[message.Id] = message;
        return byId.Values.OrderByDescending(m => m.CreatedAt).Take(100).ToArray();
    }

    public async Task DeleteAsync(TextMessage message, CancellationToken ct = default)
    {
        await _repo.RemoveAsync(message.Id, ct);
        lock (_sync)
        {
            if (_transient.TryGetValue(message.DeviceId, out var messages))
                messages.RemoveAll(m => m.Id == message.Id);
        }
        MessagesRemoved?.Invoke(message.DeviceId);
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await _repo.ClearAsync(ct);
        lock (_sync) _transient.Clear();
        MessagesRemoved?.Invoke(null);
    }

    public async Task ClearForDeviceAsync(string deviceId, CancellationToken ct = default, TransferDirection? direction = null)
    {
        await _repo.ClearForDeviceAsync(deviceId, ct, direction);
        lock (_sync)
        {
            if (direction is null) _transient.Remove(deviceId);
            else if (_transient.TryGetValue(deviceId, out var messages))
                messages.RemoveAll(m => m.Direction == direction);
        }
        MessagesRemoved?.Invoke(deviceId);
    }

    public void RaiseReceived(TextMessage message) => MessageReceived?.Invoke(message);

    private static bool IsExpired(TextMessage message) =>
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - message.CreatedAt > TransientMessageLifetime.TotalMilliseconds;

    private static void TrimTransient(List<TextMessage> messages)
    {
        messages.RemoveAll(IsExpired);
        if (messages.Count > 100) messages.RemoveRange(0, messages.Count - 100);
    }
}
