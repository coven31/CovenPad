using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Services;
using Screen = System.Windows.Forms.Screen;

namespace CovenPad.Desktop.Services;

/// <summary>On-demand capture and input on one explicitly selected display.</summary>
public sealed partial class WindowsRemoteDesktopService : IRemoteDesktopService, IDisposable
{
    private readonly object _captureLock = new();
    private readonly DesktopFramePacer _pacer = new();
    private readonly DesktopInput _input;
    private readonly System.Threading.Timer _idle;
    private DesktopFrameEncoder? _encoder;
    private Bitmap? _source;
    private Graphics? _capture;
    private bool _disposed;
    private long _lastFrame;
    private long _lastActivity;
    public event Action? ActivityStarted;

    public WindowsRemoteDesktopService()
    {
        _input = new DesktopInput(TrySend, ReleaseLeft, keyboard: TrySendKeyboard);
        _idle = new System.Threading.Timer(_ =>
        {
            lock (_captureLock)
                if (Stopwatch.GetElapsedTime(_lastFrame).TotalSeconds >= 5) ResetBuffers();
        });
    }

    private static string Id(Screen screen)
    {
        // Include bounds so topology changes cannot redirect an existing touch to a different area.
        var bounds = screen.Bounds;
        var name = Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(screen.DeviceName));
        return $"{name}_{bounds.X}_{bounds.Y}_{bounds.Width}_{bounds.Height}";
    }

    public IReadOnlyList<DesktopMonitor> GetMonitors() => Screen.AllScreens
        .OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y)
        .Select(s => new DesktopMonitor(Id(s), s.Bounds.Width, s.Bounds.Height, s.Primary)).ToArray();

    private static Screen? FindScreen(string? monitor) => monitor is null ? Screen.PrimaryScreen :
        Screen.AllScreens.FirstOrDefault(s => Id(s) == monitor);

    public DesktopCapture CaptureFrame(int? maxEdge, string? monitor = null, int quality = 75)
    {
        lock (_captureLock)
        {
            var now = Stopwatch.GetTimestamp();
            if (_disposed) return default;
            if (!_pacer.TryBegin(now, out var retryAfter)) return new(null, Throttled: true) { RetryAfter = retryAfter };
            var screen = FindScreen(monitor);
            if (screen is null || !GetCursorPos(out var cursor))
            {
                ResetBuffers();
                return default;
            }
            _lastFrame = now;
            _idle.Change(5_500, Timeout.Infinite);
            var bounds = screen.Bounds;
            DesktopPoint? position = bounds.Contains(cursor)
                ? new(cursor.X - bounds.Left, cursor.Y - bounds.Top) : null;
            try
            {
                if (_source?.Size != bounds.Size)
                {
                    ResetBuffers();
                    _source = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
                    _capture = Graphics.FromImage(_source);
                    _encoder = new DesktopFrameEncoder();
                }
                _capture!.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                // Embed the cursor unless the client draws it separately at phone scale.
                if (maxEdge is null && position.HasValue)
                {
                    var arrow = System.Windows.Forms.Cursors.Arrow;
                    arrow.Draw(_capture, new Rectangle(cursor.X - bounds.Left - arrow.HotSpot.X,
                        cursor.Y - bounds.Top - arrow.HotSpot.Y, arrow.Size.Width, arrow.Size.Height));
                }
                var frame = _encoder!.Encode(_source, Id(screen), position, maxEdge ?? 1280, quality);
                ReportActivity();
                return new(frame);
            }
            catch (Exception ex) when (ex is ExternalException or ArgumentException)
            {
                // A switch to a secure desktop or a disconnected display invalidates the surfaces.
                ResetBuffers();
                return default;
            }
        }
    }

    private void ResetBuffers()
    {
        _capture?.Dispose();
        _source?.Dispose();
        _encoder?.Dispose();
        _capture = null;
        _source = null;
        _encoder = null;
    }

    public bool SendPointer(DesktopPointer command, string deviceId) => _input.Send(command, deviceId);
    public bool SendKeyboard(DesktopKeyboard command, string deviceId) => _input.SendKeyboard(command, deviceId);
    public void ReleasePointer(string? deviceId = null) => _input.Release(deviceId);

    private static bool ReleaseLeft() => SendInput(1, [new Input { Mouse = new MouseInput { Flags = 0x0004 } }],
        Marshal.SizeOf<Input>()) == 1;

    private bool TrySend(DesktopPointer command)
    {
        var screen = FindScreen(command.Monitor);
        if (screen is null || !GetCursorPos(out var cursor)) return false;
        var bounds = screen.Bounds;
        if (command.Action == "hold") return bounds.Contains(cursor);
        if (command.Action == "down" && GetAsyncKeyState(1) < 0) return false;
        var current = new DesktopPoint(cursor.X - bounds.Left, cursor.Y - bounds.Top);
        var inputs = BuildInputs(command, bounds, System.Windows.Forms.SystemInformation.VirtualScreen, current);
        if (inputs.Length == 0) return false;
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent > 0) ReportActivity();
        if (sent < inputs.Length && sent > 0 && inputs[sent - 1].Mouse.Flags is 0x0002 or 0x0008)
            SendInput(1, [new Input { Mouse = new MouseInput { Flags = inputs[sent - 1].Mouse.Flags << 1 } }], Marshal.SizeOf<Input>());
        return sent == inputs.Length;
    }

    internal static Input[] BuildInputs(DesktopPointer command, Rectangle display, Rectangle desktop, DesktopPoint current)
    {
        if (!desktop.Contains(display) || !command.TryResolve(display.Width, display.Height, current, out var target)) return [];
        if (command.Action == "wheel")
            return [new Input { Mouse = new MouseInput { Flags = 0x0800, Data = unchecked((uint)command.Wheel!.Value) } }];
        var clicks = command.Action switch { "left" or "right" => 1, "double" => 2, _ => 0 };
        var inputs = new Input[(target.HasValue ? 1 : 0) + clicks * 2 + (command.Action == "down" ? 1 : 0)];
        var index = 0;
        if (target is { } point)
        {
            // Aim at the pixel centre; relative SendInput would apply Windows mouse acceleration.
            inputs[index++].Mouse = new MouseInput
            {
                X = (int)((display.Left - desktop.Left + point.X + .5) * 65536 / desktop.Width),
                Y = (int)((display.Top - desktop.Top + point.Y + .5) * 65536 / desktop.Height),
                Flags = 0xC001 // MOVE | ABSOLUTE | VIRTUALDESK
            };
        }
        if (command.Action == "down") inputs[index].Mouse = new MouseInput { Flags = 0x0002 };
        var right = command.Action == "right";
        for (var i = 0; i < clicks; i++)
        {
            inputs[index++].Mouse = new MouseInput { Flags = right ? 0x0008u : 0x0002u };
            inputs[index++].Mouse = new MouseInput { Flags = right ? 0x0010u : 0x0004u };
        }
        return inputs;
    }

    private void ReportActivity()
    {
        var now = Environment.TickCount64;
        var previous = Interlocked.Exchange(ref _lastActivity, now);
        if (previous == 0 || now - previous > 10_000) ActivityStarted?.Invoke();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Input
    {
        public uint Type;
        private InputValue _value;
        public MouseInput Mouse { readonly get => _value.Mouse; set => _value.Mouse = value; }
        public KeyboardInput Keyboard { readonly get => _value.Keyboard; set => _value.Keyboard = value; }
    }

    // Let the runtime align the native INPUT union on both x86 and x64.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputValue
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int size);

    public void Dispose()
    {
        _input.Dispose();
        lock (_captureLock)
        {
            _disposed = true;
            _idle.Dispose();
            ResetBuffers();
        }
    }
}
