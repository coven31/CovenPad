namespace CovenPad.Desktop.ViewModels;

internal static class DiagnosticText
{
    // Keep the service's original HH:mm:ss prefix and never translate arbitrary user data.
    public static string Localize(string entry)
    {
        if (Language.Current.Code != "en" || entry.Length < 10) return entry;
        var translated = entry[9..] switch
        {
            "Создано приглашение для сопряжения" => "Created a pairing invitation",
            "Получена заявка на сопряжение" => "Received a pairing request",
            "Заявка имеет статус Pending" => "Waiting for approval",
            "Заявка истекла" => "Request expired",
            "Ошибка сохранения подтверждённого устройства" => "Could not save the approved device",
            "Заявка истекла во время подтверждения" => "Request expired during approval",
            "Заявка подтверждена владельцем" => "Owner approved the request",
            "Заявка отклонена владельцем" => "Owner rejected the request",
            "Заявка завершена; ожидалась выдача сессии" => "Request completed; waiting for a session",
            "Доверие устройства отозвано" => "Device access revoked",
            "Разрешён доступ к рабочему столу" => "Desktop access allowed",
            "Отключён доступ к рабочему столу" => "Desktop access disabled",
            "Запись устройства скрыта владельцем" => "Owner removed the device entry",
            "Ошибка подтверждения: заявка недействительна или истекла" => "Approval failed: invalid or expired request",
            "Ошибка создания заявки: приглашение недействительно или истекло" => "Request failed: invalid or expired invitation",
            "Сессия сопряжения выдана мобильному клиенту" => "Session issued to the mobile client",
            "Ошибка создания приглашения" => "Could not create an invitation",
            "Отображена форма подтверждения заявки" => "Opened the approval form",
            "Ошибка подтверждения заявки" => "Could not approve the request",
            "Ошибка отклонения заявки" => "Could not reject the request",
            _ => null
        };
        return translated == null ? entry : entry[..9] + translated;
    }
}
