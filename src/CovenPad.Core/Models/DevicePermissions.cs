namespace CovenPad.Core.Models;

public enum DevicePermission
{
    MediaRead,
    MediaControl,
    AudioRead,
    AudioControl,
    FileSend,
    FileReceive,
    TextSend,
    TextReceive,
    TimerControl,
    SystemStatusRead,
    DesktopControl,
    DesktopKeyboard
}

public sealed class DevicePermissions
{
    public HashSet<DevicePermission> Granted { get; } = new();

    public bool Has(DevicePermission p) => Granted.Contains(p);
    public bool HasValidDesktopPermissions => !Has(DevicePermission.DesktopKeyboard) || Has(DevicePermission.DesktopControl);

    public bool CanAccessFile(TransferDirection direction) => direction switch
    {
        TransferDirection.Upload => Has(DevicePermission.FileSend),
        TransferDirection.Download => Has(DevicePermission.FileReceive),
        _ => false
    };

    public bool CanAccessText(TransferDirection direction) => direction switch
    {
        TransferDirection.Upload => Has(DevicePermission.TextSend),
        TransferDirection.Download => Has(DevicePermission.TextReceive),
        _ => false
    };

    public void Grant(DevicePermission p) => Granted.Add(p);

    public void Revoke(DevicePermission p)
    {
        Granted.Remove(p);
        if (p == DevicePermission.DesktopControl) Granted.Remove(DevicePermission.DesktopKeyboard);
    }

    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(Granted);

    public static DevicePermissions FromJson(string? json)
    {
        var result = new DevicePermissions();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var items = System.Text.Json.JsonSerializer.Deserialize<HashSet<DevicePermission>>(json);
            if (items is not null) foreach (var i in items) result.Granted.Add(i);
            if (!result.HasValidDesktopPermissions) result.Revoke(DevicePermission.DesktopKeyboard);
        }
        catch { /* corrupted json -> empty permissions */ }
        return result;
    }
}
