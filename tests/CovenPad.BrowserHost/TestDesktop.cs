using System.Drawing;
using System.Drawing.Imaging;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Services;

// Solid-color JPEGs and an in-memory cursor. This host never creates the Windows capture or input service.
internal sealed class TestDesktop : IRemoteDesktopService, IDisposable
{
    private readonly DesktopFrame[] _frames = [MakeFrame("A", 800, 450), MakeFrame("B", 400, 640)];
    private readonly DesktopFrame[] _alternate = [MakeFrame("A", 800, 450, true), MakeFrame("B", 400, 640, true)];
    private int _animation;
    private readonly object _gate = new();
    private readonly DesktopInput _input;
    private DesktopPoint _cursor = new(100, 100);
    private string? _selected = "A";
    private bool _pressed, _moved, _released;
    private int _wheel;
    private readonly List<DesktopKeyboard> _keys = [];
    public event Action? ActivityStarted;

    public TestDesktop()
    {
        _input = new DesktopInput(Apply, () =>
        {
            lock (_gate)
            {
                _released = _pressed;
                _pressed = false;
                return true;
            }
        }, keyboard: command =>
        {
            lock (_gate)
            {
                if (command.Monitor != _selected) return false;
                _keys.Add(command);
                return true;
            }
        });
    }

    private static DesktopFrame MakeFrame(string monitor, int width, int height, bool alternate = false)
    {
        using var bitmap = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.Clear(alternate ? Color.Gold : monitor == "A" ? Color.SteelBlue : Color.DarkSeaGreen);
        using var jpeg = new MemoryStream();
        bitmap.Save(jpeg, ImageFormat.Jpeg);
        return new DesktopFrame(jpeg.ToArray(), width, height, null, Guid.NewGuid(), monitor);
    }

    public IReadOnlyList<DesktopMonitor> GetMonitors() =>
        _frames.Select(f => new DesktopMonitor(f.Monitor!, f.Width, f.Height, f.Monitor == "A")).ToArray();

    public void Animate(bool enabled)
    {
        lock (_gate) _animation = enabled ? 1 : 0;
    }

    public DesktopCapture CaptureFrame(int? maxEdge, string? monitor = null, int quality = 75)
    {
        ActivityStarted?.Invoke();
        lock (_gate)
        {
            var frames = _animation != 0 && _animation++ % 2 == 1 ? _alternate : _frames;
            var frame = frames.SingleOrDefault(f => f.Monitor == (monitor ?? "A"));
            if (frame is null) return default;
            return new(frame with { Cursor = frame.Monitor == _selected ? _cursor : null });
        }
    }

    private bool Apply(DesktopPointer command)
    {
        var frame = _frames.SingleOrDefault(f => f.Monitor == command.Monitor);
        if (frame is null) return false;
        lock (_gate)
        {
            var start = command.Monitor == _selected ? _cursor : new DesktopPoint(-1, -1);
            if (!command.TryResolve(frame.Width, frame.Height, start, out var target)) return false;
            if (target.HasValue)
            {
                _selected = command.Monitor;
                _cursor = target.Value;
            }
            if (command.Action == "down") _pressed = true;
            if (command.Action == "move" && _pressed && start != _cursor) _moved = true;
            if (command.Action == "wheel") _wheel += command.Wheel!.Value;
            return true;
        }
    }

    public void CheckDrag(bool released)
    {
        lock (_gate)
            if (_selected != "B" || _wheel != -240 || !_moved || _pressed == released || _released != released)
                throw new InvalidOperationException("Unexpected test display, wheel, drag or release state.");
    }

    public bool SendPointer(DesktopPointer command, string deviceId) => _input.Send(command, deviceId);
    public bool SendKeyboard(DesktopKeyboard command, string deviceId) => _input.SendKeyboard(command, deviceId);
    public void CheckKeyboard()
    {
        lock (_gate)
        {
            if (_keys.Any(k => k.Monitor != "A") ||
                string.Concat(_keys.Select(k => k.Text ?? $"<{k.Key}>")) != "Привет, Windows!🌍<Backspace><ArrowLeft><Ctrl+A><Enter>")
                throw new InvalidOperationException("The virtual keyboard did not receive the expected input sequence.");
        }
    }
    public void ReleasePointer(string? deviceId = null) => _input.Release(deviceId);
    public void Dispose() => _input.Dispose();
}
