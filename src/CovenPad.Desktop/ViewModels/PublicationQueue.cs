using System.Collections.ObjectModel;
using System.IO;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Validation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static CovenPad.Desktop.Language;

namespace CovenPad.Desktop.ViewModels;

public sealed partial class PendingFile : ObservableObject
{
    internal string Path { get; }
    internal string DeviceId { get; }
    internal bool Started { get; set; }
    internal long StartedAt { get; set; }
    internal long Length { get; set; }
    public string Name { get; }
    public string Recipient { get; }
    [ObservableProperty] private double _percent;
    [ObservableProperty] private string _status = T("В очереди", "Queued");
    [ObservableProperty] private bool _failed;
    [ObservableProperty] private bool _cancelling;

    internal PendingFile(DeviceInfo target, string path)
    {
        DeviceId = target.Id;
        Recipient = target.DisplayName;
        Path = path;
        Name = System.IO.Path.GetFileName(path);
    }

    internal void Update(long bytes, long now)
    {
        Percent = Length > 0 ? Math.Clamp(bytes * 100d / Length, 0, 100) : 0;
        var rate = FileProgress.Rate(bytes, Length, now - StartedAt);
        Status = $"{Percent.ToString("0.#", Culture)}%  {rate}".TrimEnd();
    }

    internal void RefreshLanguage()
    {
        if (!Started) Status = T("В очереди", "Queued");
        else if (Failed) Status = T("Ошибка подготовки. Повторите попытку.", "Preparation failed. Please retry.");
        else if (Cancelling) Status = T("Отмена…", "Cancelling…");
        else Status = $"{Percent.ToString("0.#", Culture)}%";
    }
}

/// <summary>UI-owned queue. Each item retains the recipient selected when the files were added.</summary>
public sealed partial class PublicationQueue(IFileTransferService files) : IAsyncDisposable
{
    private PendingFile? _active;
    private CancellationTokenSource? _cancellation;
    private bool _stopping;
    public ObservableCollection<PendingFile> Items { get; } = [];
    internal Task Completion { get; private set; } = Task.CompletedTask;
    internal event Action<TransferInfo>? Published;

    internal int Enqueue(DeviceInfo device, IEnumerable<string> paths)
    {
        if (_stopping || !device.IsTrusted || !device.Permissions.Has(DevicePermission.FileReceive)) return 0;
        var added = 0;
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) continue;
            Items.Add(new PendingFile(device, path));
            added++;
        }
        Start();
        return added;
    }

    [RelayCommand]
    private void Cancel(PendingFile job)
    {
        if (job == _active)
        {
            job.Cancelling = true;
            job.Status = T("Отмена…", "Cancelling…");
            _cancellation?.Cancel();
        }
        else Items.Remove(job);
    }

    internal bool CancelForDevice(string id)
    {
        var jobs = Items.Where(job => job.DeviceId == id).ToArray();
        foreach (var job in jobs) Cancel(job);
        return jobs.Length > 0;
    }

    [RelayCommand]
    private void Retry(PendingFile job)
    {
        if (!job.Failed || _stopping || !Items.Contains(job)) return;
        job.Failed = job.Started = false;
        job.Percent = 0;
        job.Status = T("В очереди", "Queued");
        Start();
    }

    private void Start()
    {
        if (!_stopping && Completion.IsCompleted) Completion = ProcessAsync();
    }

    private async Task ProcessAsync()
    {
        while (!_stopping && Items.FirstOrDefault(x => !x.Started) is { } job)
        {
            _active = job;
            job.Started = true;
            job.Status = T("Подготовка…", "Preparing…");
            using var cancel = new CancellationTokenSource();
            _cancellation = cancel;
            var ct = cancel.Token;
            try
            {
                var length = await Task.Run(() =>
                {
                    var info = new FileInfo(job.Path);
                    return info.Exists ? info.Length : throw new FileNotFoundException();
                }, ct);
                if (length > TransferValidator.MaxFileSizeBytes) throw new ArgumentOutOfRangeException(nameof(length));
                job.Length = length;
                job.StartedAt = Environment.TickCount64;
                var progress = new Progress<long>(n =>
                {
                    if (_cancellation == cancel && !ct.IsCancellationRequested)
                        job.Update(n, Environment.TickCount64);
                });
                var transfer = await Task.Run(() => files.CreateDownloadAsync(job.DeviceId, job.Path, progress, ct), ct);
                Items.Remove(job);
                Published?.Invoke(transfer);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { Items.Remove(job); }
            catch (Exception ex)
            {
                job.Failed = true;
                job.Cancelling = false;
                job.Status = ex switch
                {
                    FileNotFoundException => T("Выберите существующий файл. Папки не поддерживаются.", "Choose an existing file. Folders are unsupported."),
                    ArgumentOutOfRangeException => T("Файл больше 100 ГиБ.", "The file exceeds 100 GiB."),
                    UnauthorizedAccessException => T("Проверьте доступ к файлу и разрешение устройства.", "Check file and device permissions."),
                    _ => T("Проверьте доступ к файлу и место на диске.", "Check that the file is readable and the disk has free space.")
                };
            }
            finally
            {
                _cancellation = null;
                _active = null;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        _cancellation?.Cancel();
        await Completion;
        Items.Clear();
    }
}
