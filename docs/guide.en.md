# CovenPad user guide

[Home](../README.en.md) · [Русский](guide.ru.md) · [Download CovenPad](https://github.com/coven31/CovenPad/releases/latest)

[Pair an iPhone](#get-connected) · [HTTPS](#https-on-iphone) · [Gestures and displays](#control-windows-from-your-phone) · [Keyboard](#iphone-keyboard) · [Fullscreen](#fullscreen-on-iphone) · [Files](#files-and-history) · [Audio and text](#media-audio-and-text) · [Build](#build-on-windows)

## Get connected

**Switch to English:** the first launch defaults to Russian. On the PC, open **Настройки** (Settings) → **Язык · Language**, choose **English** and click **Сохранить** (Save). On iPhone, tap **English** on the pairing screen. Each device remembers its own choice.

1. Download `CovenPad-1.1.0-Setup.exe` or `CovenPad-1.1.0-win-x64.zip` from [Releases](https://github.com/coven31/CovenPad/releases/latest). Both packages include .NET and require 64-bit Windows 10 version 2004 or later. The installer and application are unsigned. Compare `Get-FileHash .\CovenPad-1.1.0-Setup.exe` in PowerShell with `CovenPad-1.1.0-SHA256SUMS.txt`. Substitute the ZIP name if needed. Run the installer or extract the entire ZIP into an empty folder and open `CovenPad.exe`.
2. Connect both devices to the same trusted network. Wait for the server to become ready in CovenPad. Your phone needs the PC’s LAN address. If the sidebar only shows `127.0.0.1`, check your network and restart the app. The default port is `47892`. Keep it off the public internet.
3. Configure HTTPS before pairing. Desktop control requires it. Plain HTTP leaves session cookies, files and text visible on the network.
4. Choose **Add device** in Windows. Scan the QR code, name the phone and enter the six-digit code shown on the PC. Invitations expire in two minutes or after five incorrect attempts. Approve the request in Windows within five minutes and grant only the permissions you need. Desktop access has a separate **Screen and mouse without further approval (HTTPS)** option.
5. Bookmark the home page in Safari. A saved session normally survives restarts. Clearing site data, private browsing, a changed address or an expired cookie can require a new pairing. Revoke access to lost devices from the Windows app.

**Upgrading:** finish your transfers, exit via the tray and back up `%LOCALAPPDATA%\CovenPad`. Run the new installer in the original installation folder or extract the portable ZIP into a fresh folder. Keep the site data in Safari and reload the page.

### If Safari cannot open the page

Check that your phone is connected to your home Wi-Fi and can reach your PC. Guest networks can block connections between devices. Compare the address and port in Safari with the address in the CovenPad sidebar. If Windows asks for network access, allow it only on a trusted private network. After switching networks, restart CovenPad and create a fresh invitation.

### HTTPS on iPhone

1. Reserve the PC’s address in your router if possible. In CovenPad on Windows, choose **Settings → Export iPhone certificate…**. Check the IP and SHA-256 fingerprint.
2. Transfer only the public `CovenPad.cer` file over a trusted channel. Compare the fingerprint with the one on the PC before installing the profile in **Settings → General → VPN & Device Management**.
3. Under **Settings → General → About → Certificate Trust Settings**, enable full trust for the verified `CovenPad Local <IP>` certificate. Trust is device-wide. Remove the profile when you stop using CovenPad.
4. Enable HTTPS in CovenPad, save, exit via the tray, restart and visit the displayed `https://` address. If Safari warns about the certificate, check the address, profile, trust setting and date. The server certificate is valid for 365 days and tied to the IP. Repeat setup after changing addresses or replacing certificates.

Keep `%LOCALAPPDATA%\CovenPad` private. Windows protects the server key with DPAPI for the current user. CovenPad discards the signing key after issuing the server certificate.

### Returning to CovenPad

Open the bookmark in the same Safari profile. On the same IP address, switching to HTTPS upgrades the existing session to a secure cookie. The browser will no longer send it over HTTP. The cookie is renewed as you use CovenPad and can last up to 400 days. Safari may shorten that period.

**Forget connection** signs out of the browser. To withdraw trust on the PC, choose **Devices → Revoke access** in CovenPad. If you lose your phone, revoke its access even if you expect the browser session to have expired.

## Control Windows from your phone

![CovenPad for Windows preparing files, with the iPhone desktop viewer and trackpad alongside](screenshots/covenpad-en.webp)

- For an existing phone, go to **Devices → Allow desktop access** on the PC. Open **Screen → Connect** on the phone. This permission allows viewing and operating the desktop without another prompt. Grant it only to devices you trust.
- **Trackpad** starts at the current Windows pointer. Slide a finger over the image or the pad below it, lift and continue from another spot. Tap for a left click. **Touch** moves the pointer directly to a location on the image. The separate pad stays in trackpad mode.
- **Scroll** by moving two fingers up or down together over the image or pad. To **drag**, hold for half a second, wait for “Dragging”, then move and release. In trackpad mode, position the cursor on the object first. The PC releases the button if the connection drops.
- Pinch the image or tap **+** and **−** to zoom from 1× to 4×. The view follows the cursor near the edges. Tap the zoom value to fit the monitor again. Windows keeps its resolution and scaling.
- Open **Display settings** to choose a monitor, JPEG quality (Data saver, Balanced or Sharp) and an upper limit of 3, 5, 10, 15, 30 or 60 FPS. The browser remembers your choices. The defaults are Balanced and 5 FPS. If the pointer is on a different monitor, switch to **Touch** and swipe the image to bring it over without clicking.
- Try **30 FPS** for scrolling and **60 FPS** for faster motion. Screen capture, JPEG encoding, Wi-Fi and the phone affect the actual frame rate. If the display lags, select Data saver or a lower rate. When the screen is still, CovenPad slows down and sends cursor positions without resending the image.
- **Stop**, leaving the page or hiding the tab ends the session. Reconnect to resume. Disabling desktop access in Windows revokes screen, mouse and keyboard permissions. Other permissions stay in place.

### iPhone keyboard

![Selecting 60 FPS, typing “Hello, Windows!” and selecting the line with Ctrl+A on a test display](screenshots/keyboard-en.webp)

1. On the PC, open **Devices**, select your iPhone, allow desktop access and click **Allow keyboard**. During initial pairing you can also select **Type in the active window (HTTPS)**. Phones paired in 1.0.0 keep keyboard access off until you grant it. You can use the existing pairing.
2. Tap **Screen → Connect** on your iPhone. Select a display, click the field you want in Windows and tap the keyboard icon above the image. Text goes straight to the active window on that monitor. Switch between Russian and English on the iPhone as usual. If the system keyboard disappears, tap **Type on PC**.
3. The toolbar provides **Enter**, **Backspace**, **Esc**, **Tab** and the arrow keys. Tap **Ctrl** for **A** (select all), **X** (cut), **C** (copy), **V** (paste), **Z** (undo) or **Y** (redo). These shortcuts use the Windows clipboard. To paste from the iPhone, use the system Paste action in **Type on PC** for a single line of up to 256 UTF‑16 code units. Use **Clipboard** for longer text.
4. Tap the chevron on the right to close the panel. On the PC, **Disable keyboard** leaves the screen and mouse available. If you disable and re-enable desktop access, grant keyboard access again.

Check the active window before typing, especially after switching apps. If input is rejected, finish dragging, release any keys held on the PC and click the intended field on the selected monitor. CovenPad keeps keystrokes out of text history and never retries failed input.

### Fullscreen on iPhone

In Safari, open the CovenPad home page and choose **Share → Add to Home Screen**. Launch CovenPad from its icon and select **Screen → Connect → Fullscreen**. Use **Toggle controls** to bring the tools back. The viewer requests the Fullscreen API where supported and otherwise fills the available viewport around the iPhone’s safe areas. Safari may keep its bars visible in a regular tab.

If iOS gives the Home Screen app separate storage, create a new invitation on the PC. Copy the QR link with Camera, launch CovenPad from its icon and choose **Paste a link from the QR code**. Use the same address, port and protocol. Enter the code from the PC and approve the request in Windows.

![Fullscreen landscape view of a demonstration desktop](screenshots/fullscreen.webp)

## Files and history

- **iPhone → PC:** choose one or more files under **Files → Send to computer**. CovenPad sends them in order to `%USERPROFILE%\Downloads\CovenPad\Received`. The queue shows speed, time remaining, pause, resume and cancel. You can visit other pages in CovenPad. iOS may suspend uploads when you leave Safari.
- **Resume after closing Safari:** find the **Incomplete** entry under **Files**, tap **Resume** and select the original file again. CovenPad verifies SHA-256 and skips confirmed chunks. **Send to computer** starts a separate transfer. By default, two incomplete uploads can occupy the available slots. Resume or cancel one to let new uploads start.
- **PC → iPhone:** open **Files** in Windows, select a recipient, drag files from Explorer and confirm the recipient. **Choose files…** also supports multiple files. Each job keeps its original recipient. The speed and time shown on the PC measure preparation of a local copy. Once it is ready, use the download button on the phone. The original files stay in place.
- **Clear history** in Windows applies to all devices. **Clear** on the phone affects just that device and its permitted directions. Finished, cancelled and failed entries disappear, including their download links. Incomplete transfers and files on disk are kept. Publish a new copy to restore a download link.
- In **Settings** on the PC, keep history until cleared (default) or remove old entries after 7, 30 or 90 days. Cleanup runs on startup and once a day.

## Media, audio and text

On the iPhone home page, pause playback, skip a track or adjust the master volume. Open **Media** to seek within a track or **Audio mixer** to change an individual app’s volume. Available controls depend on the player and the permissions you granted.

To share a link or note, open **Clipboard** on your phone or PC, paste the text and send it. If Safari restricts clipboard access, copy the text manually.

![Home, the file queue and the trackpad on iPhone](screenshots/phone-en.webp)

*Screenshots and animation use Windows and WebKit with sample data. The demo illustrates pointer actions, system dialogs and transfer timing. Download prompts vary by iOS version and Safari settings.*

## Language, theme and updates

In **Settings**, choose English or Russian and a light, dark or system theme. Select **Save** on Windows. The mobile browser applies and saves its own choices immediately. You can change languages before pairing. Start at sign-in and saving text history are opt-in settings on the PC.

**Settings → Check for updates** in Windows queries GitHub Releases for the latest stable version. The check requires internet access. Download and installation are manual. Mobile settings include a link to the latest release.

Settings, history, keys and logs are stored under `%LOCALAPPDATA%\CovenPad`. The installer defaults to `%LOCALAPPDATA%\Programs\CovenPad`. For a first installation, choose an empty folder. Uninstalling from Windows keeps your profile, downloads and unrelated files in the installation folder.

## Build on Windows

Install .NET SDK 10.0.4xx and Node.js 24+ with npm. For Windows packages install [Inno Setup 6.7.3](https://jrsoftware.org/isdl.php) with the Russian language file. Set `COVENPAD_ISCC` if installed in a custom location. From the repository root, run `setup.bat` to restore locked packages and build both clients. Run `start.bat` for the desktop application, `test.bat` for tests, and `build.bat` for release packages.

`.\scripts\build.ps1 -BrowserTests` includes Playwright on Chromium and WebKit. The end-to-end tests use `tests/CovenPad.BrowserHost` with Kestrel, HTTPS, a temporary SQLite database, synthetic monitors and virtual mouse and keyboard input. Release builds compare the packaged files by SHA-256 and exercise install, upgrade, rollback and removal in temporary directories. The output is in `artifacts/release/`.

The application combines WPF, ASP.NET Core, SignalR, SQLite, React and TypeScript. [Test report](../TEST_REPORT.md) · [Manual tests](../MANUAL_TESTS.md) · [Known limitations](../KNOWN_LIMITATIONS.md) · [Security](../SECURITY.md) · [License](../LICENSE) · [Third-party notices](../THIRD_PARTY.md)
