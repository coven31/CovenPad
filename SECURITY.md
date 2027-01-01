# Безопасность / Security

Для закрытого сообщения об ошибке безопасности используйте [Report a vulnerability](https://github.com/coven31/CovenPad/security/advisories/new). Укажите версию CovenPad, Windows, iOS и результат, который вы наблюдали. Уберите из примеров реальные имена, адреса и содержимое личных файлов.

Не публикуйте QR-коды, коды сопряжения, ссылки-приглашения, cookie, базу данных, сертификаты, файлы ключей, историю текста, полные журналы или снимки рабочего стола с частными данными.

CovenPad предназначен для ваших устройств в одной доверенной сети. Не перенаправляйте порт в интернет. Включите HTTPS, сравните SHA-256 открытого сертификата с показанным на компьютере и выдавайте телефону только необходимые разрешения. Удалённое управление позволяет видеть экран и управлять указателем в текущем сеансе. Отзовите доступ потерянного устройства в Windows. После прекращения использования удалите профиль с iPhone.

Разрешение на рабочий стол распространяется на все доступные мониторы. Для ввода с клавиатуры нужно дополнительное разрешение. Оно позволяет печатать, запускать действия клавишей Enter и использовать сочетания Ctrl в активном окне Windows. В том числе можно вставить содержимое буфера обмена ПК. Перед вводом проверяйте активное окно. Не передавайте пароли и коды подтверждения. CovenPad не записывает ввод в историю текстовых сообщений, но его могут сохранить клавиатура телефона и приложение в Windows.

Доступ к рабочему столу требует HTTPS в локальной сети. Сервер заново проверяет доверие и разрешение перед каждым захватом в потоке. Скрытие вкладки останавливает сеанс на телефоне. Чтобы забрать разрешение у устройства, на ПК в разделе «Устройства» нажмите **Отключить клавиатуру** или **Отключить рабочий стол**. Вторая кнопка отключает и клавиатуру. Уже отправленные команды могут успеть выполниться.

Перед публикацией файлов проверяйте выбранное устройство. История передач и опубликованные копии хранятся на ПК. Очистка истории прекращает доступ по прежним ссылкам, файлы остаются на диске.

Проверка обновлений в Windows выполняется по кнопке. Запрос к `api.github.com` содержит версию CovenPad в `User-Agent`. Загрузки доступны на [странице выпусков](https://github.com/coven31/CovenPad/releases). Сверяйте SHA-256 перед запуском. Приложение не устанавливает обновления автоматически.

Исправления выпускаются для последней стабильной версии.

## English

[Report a security issue privately](https://github.com/coven31/CovenPad/security/advisories/new). Include your CovenPad, Windows and iOS versions and the observed behavior. Use fictitious names, addresses and files. Keep QR codes, pairing codes, invitation URLs, cookies, databases, certificates, key files, text history, full logs and private screenshots out of public issues.

Use your own devices on a trusted LAN. Keep the port off the public internet. Enable HTTPS and compare the public certificate’s SHA-256 fingerprint with the one displayed on the PC. Grant only the permissions you need. Desktop control allows viewing the screen and operating the mouse in the current Windows session. Revoke lost devices from the Windows app and remove the iPhone profile when you stop using CovenPad.

Desktop permission covers all available monitors. The additional keyboard permission allows typing, triggering actions with Enter and sending Ctrl shortcuts to the active Windows window, including pasting from the PC clipboard. Check the active window first. Avoid typing passwords or verification codes. CovenPad leaves keystrokes out of text history. Your phone keyboard and the Windows application may retain what you type.

Desktop access requires HTTPS on the local network. The server rechecks trust and desktop permission before each capture in a stream. Hiding the tab stops the session on the phone. To revoke access, open **Devices** on the PC and choose **Disable keyboard** or **Disable desktop access**. The latter also revokes keyboard access. Commands already sent may still take effect.

Check the recipient before sharing files. Transfer history and published copies are stored on your PC. Clearing history disables the old links and leaves the files on disk.

The Windows app checks for updates on request. The request to `api.github.com` includes the CovenPad version in the `User-Agent` header. Download updates from [Releases](https://github.com/coven31/CovenPad/releases) and compare SHA-256 before running them. Installation is manual.

Security fixes target the latest stable release.
