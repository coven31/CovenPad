using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;
using CommunityToolkit.Mvvm.ComponentModel;
using CovenPad.Core.Models;
using CovenPad.Server;

namespace CovenPad.Desktop;

/// <summary>One UI language for windows, bindings and tray actions. Never translate user data.</summary>
public sealed class Language : ObservableObject
{
    public static Language Current { get; } = new();
    private string _code = "ru";
    public string Code => _code;
    public event Action? Changed;

    public static string T(string ru, string en) => Current.Code == "en" ? en : ru;
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(T("ru-RU", "en-US"));
    public static string ServerLabel(ServerState state) => state switch
    {
        ServerState.Ready => T("Сервер готов", "Server ready"),
        ServerState.Starting => T("Запуск сервера…", "Starting server…"),
        ServerState.Stopping => T("Остановка сервера…", "Stopping server…"),
        ServerState.Stopped => T("Сервер остановлен", "Server stopped"),
        ServerState.PortInUse => T("Порт занят", "Port in use"),
        _ => T("Ошибка сервера", "Server error")
    };

    internal void Apply(string? code)
    {
        if (SetProperty(ref _code, code == "en" ? "en" : "ru", nameof(Code)))
            Changed?.Invoke();
    }
}

public sealed class DisplayValueConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        TransferDirection.Upload => Language.T("С телефона", "From phone"),
        TransferDirection.Download => Language.T("На телефон", "To phone"),
        PairingRequestStatus.Pending => Language.T("Ожидает", "Pending"),
        PairingRequestStatus.Approving => Language.T("Проверка", "Approving"),
        PairingRequestStatus.Approved => Language.T("Разрешено", "Approved"),
        PairingRequestStatus.Rejected => Language.T("Отклонено", "Rejected"),
        PairingRequestStatus.Completed => Language.T("Завершено", "Complete"),
        PairingRequestStatus.Expired => Language.T("Истекло", "Expired"),
        true => Language.T("Доверено", "Trusted"),
        false => Language.T("Отозвано", "Revoked"),
        DateTimeOffset date => date.LocalDateTime.ToString("g", Language.Culture),
        long timestamp => DateTimeOffset.FromUnixTimeMilliseconds(timestamp).LocalDateTime.ToString("g", Language.Culture),
        _ => "—"
    };
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class ActivePageConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values[1] is Type page && page.IsInstanceOfType(values[0]);
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A one-way binding, including on headers that have no inherited DataContext.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension(string ru, string en) : MarkupExtension, IValueConverter
{
    public override object ProvideValue(IServiceProvider serviceProvider) => AsBinding().ProvideValue(serviceProvider);
    internal System.Windows.Data.Binding AsBinding() =>
        new System.Windows.Data.Binding(nameof(Language.Code))
        {
            Source = Language.Current, Mode = BindingMode.OneWay, Converter = this
        };

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is "en" ? en : ru;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
