namespace CovenPad.Core.Models;

public enum TransferDirection { Upload, Download }

public sealed record ResumeUploadRequest(string FileName, long SizeBytes, string Sha256, int ReceivedCount, string ReceivedSha256);

public sealed class TransferLimitException(int limit) : InvalidOperationException("Достигнут лимит одновременных передач")
{
    public int Limit { get; } = limit;
}

public enum TransferState
{
    Created,
    Queued,
    Uploading,
    Downloading,
    Paused,
    Interrupted,
    Verifying,
    Completed,
    Cancelled,
    Failed
}

public sealed class TransferInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DeviceId { get; set; } = string.Empty;
    public TransferDirection Direction { get; set; }
    public string OriginalName { get; set; } = string.Empty;
    public string? StorageName { get; set; }
    public long SizeBytes { get; set; }
    public long ReceivedBytes { get; set; }
    public TransferState State { get; set; } = TransferState.Created;
    public string? ContentType { get; set; }
    // The expected hash of an upload from a resumable client, then the verified hash on completion.
    public string? Sha256 { get; set; }
    public long CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long? CompletedAt { get; set; }
    public string? ErrorCode { get; set; }
    public int ChunkSize { get; set; } = 4 * 1024 * 1024;
    public HashSet<int> ReceivedChunks { get; set; } = new();
    public double ProgressPercent => State == TransferState.Completed ? 100 :
        SizeBytes <= 0 ? 0 : Math.Min(100.0, ReceivedBytes * 100.0 / SizeBytes);
}

public sealed class TransferProgress
{
    public string TransferId { get; set; } = string.Empty;
    public long ReceivedBytes { get; set; }
    public long TotalBytes { get; set; }
    public double Percent { get; set; }
    public double? CurrentSpeedBps { get; set; }
    public double? AverageSpeedBps { get; set; }
    public double? EtaSeconds { get; set; }
    public TransferState State { get; set; }
}

public sealed class TextMessage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DeviceId { get; set; } = string.Empty;
    public TransferDirection Direction { get; set; }
    public string Content { get; set; } = string.Empty;
    public long CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public bool Pinned { get; set; }
}

public enum TimerActionType { PauseMedia, StopMedia, MuteAudio, FadeOutAndPause }

public enum TimerStatus { Active, Completed, Cancelled, Expired }

public sealed class TimerInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public long CreatedAtUtc { get; set; }
    public long EndsAtUtc { get; set; }
    public TimerActionType ActionType { get; set; }
    public TimerStatus Status { get; set; } = TimerStatus.Active;
    public int FadeDurationSeconds { get; set; }
    public string? TargetMediaSessionId { get; set; }
    public long? RemainingSeconds { get; set; }
}

public sealed class FeatureAvailability
{
    public bool Available { get; set; }
    public string? Reason { get; set; }
}

public sealed class CapabilityState
{
    public FeatureAvailability Media { get; set; } = new();
    public FeatureAvailability Audio { get; set; } = new();
    public FeatureAvailability Files { get; set; } = new() { Available = true };
    public FeatureAvailability BluetoothReceiver { get; set; } = new() { Available = false, Reason = "Не проверено" };
    public FeatureAvailability DesktopIntegration { get; set; } = new() { Reason = "Рабочий стол недоступен" };
}
