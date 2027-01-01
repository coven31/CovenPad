using CovenPad.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using static CovenPad.Desktop.Language;

namespace CovenPad.Desktop.ViewModels;

internal static class FileProgress
{
    public static string Size(double bytes)
    {
        string[] units = [T("Б", "B"), T("КиБ", "KiB"), T("МиБ", "MiB"), T("ГиБ", "GiB")];
        var index = 0;
        while (bytes >= 1024 && index < units.Length - 1) { bytes /= 1024; index++; }
        return $"{bytes.ToString(index == 0 ? "0" : "0.#", Culture)} {units[index]}";
    }

    public static string Rate(long bytes, long total, long elapsedMs, long baseline = 0)
    {
        if (elapsedMs < 150 || bytes <= baseline || total <= bytes) return "";
        var speed = 1000d * (bytes - baseline) / elapsedMs;
        var seconds = (long)Math.Ceiling((total - bytes) / speed);
        var eta = seconds switch
        {
            >= 3600 => $"{seconds / 3600} {T("ч", "h")} {seconds % 3600 / 60} {T("мин", "min")}",
            >= 60 => $"{seconds / 60} {T("мин", "min")} {seconds % 60} {T("с", "s")}",
            _ => $"{seconds} {T("с", "s")}"
        };
        return $"{Size(speed)}/{T("с", "s")} · {T($"осталось: {eta}", $"{eta} left")}";
    }
}

public sealed class TransferRow : ObservableObject
{
    private TransferInfo _transfer;
    private long _start;
    private long _last;
    private long _baseline;
    public string Id => _transfer.Id;
    public long CreatedAt => _transfer.CreatedAt;
    public string OriginalName => _transfer.OriginalName;
    public string Size => FileProgress.Size(_transfer.SizeBytes);
    public double Percent => _transfer.ProgressPercent;
    internal bool Active => _transfer.State is not (TransferState.Completed or TransferState.Cancelled or TransferState.Failed);
    public bool CanCancel => _transfer.Direction == TransferDirection.Upload &&
        _transfer.State is TransferState.Created or TransferState.Queued or TransferState.Uploading
                         or TransferState.Paused or TransferState.Interrupted;
    public string Direction => _transfer.Direction == TransferDirection.Upload
        ? T("С телефона", "From phone") : T("На телефон", "To phone");
    public string Progress => _transfer.State switch
    {
        TransferState.Completed => _transfer.Direction == TransferDirection.Download
            ? T("Доступен для скачивания", "Ready for download") : T("Получено", "Received"),
        TransferState.Cancelled => T("Отменено", "Cancelled"),
        TransferState.Failed => T("Ошибка", "Failed"),
        TransferState.Verifying => T("Проверка", "Verifying"),
        TransferState.Queued => T("В очереди", "Queued"),
        _ => $"{Percent.ToString("0.#", Culture)}%  {RateOrStatus()}"
    };

    private string RateOrStatus()
    {
        var rate = FileProgress.Rate(_transfer.ReceivedBytes, _transfer.SizeBytes, _last - _start, _baseline);
        if (rate.Length > 0) return rate;
        return _transfer.State switch
        {
            TransferState.Uploading when _last > 0 && Percent >= 100 => T("Проверка", "Verifying"),
            TransferState.Uploading when _last > 0 => T("Получение", "Receiving"),
            TransferState.Paused => T("Пауза", "Paused"),
            _ => T("Ожидание телефона", "Waiting for phone")
        };
    }

    internal TransferRow(TransferInfo transfer, long now = 0)
    {
        _transfer = transfer;
        _start = _last = now;
        _baseline = transfer.ReceivedBytes;
    }

    internal void Update(TransferInfo transfer, long now)
    {
        if (_last == 0 || now - _last > 10_000 || transfer.ReceivedBytes < _baseline)
        {
            _start = now;
            _baseline = transfer.ReceivedBytes;
        }
        _last = now;
        _transfer = transfer;
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(CanCancel));
    }

    internal void ExpireSpeed(long now)
    {
        if (_last == 0 || now - _last <= 10_000 || _transfer.State != TransferState.Uploading) return;
        _start = _last = 0;
        OnPropertyChanged(nameof(Progress));
    }

    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Direction));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(Size));
    }
}
