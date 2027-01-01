using System.Runtime.InteropServices;
using CovenPad.Core.Models;
using Screen = System.Windows.Forms.Screen;

namespace CovenPad.Desktop.Services;

public sealed partial class WindowsRemoteDesktopService
{
    private const uint Extended = 0x0001, KeyUp = 0x0002, Unicode = 0x0004;
    private const ushort Control = 0x11;

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyboardInput
    {
        public ushort VirtualKey, Scan;
        public uint Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    private bool TrySendKeyboard(DesktopKeyboard command)
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0 || Id(Screen.FromHandle(foreground)) != command.Monitor) return false;
        // A physically held Shift, Ctrl, Alt or Windows key would change the requested action.
        if (GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(Control) < 0 || GetAsyncKeyState(0x12) < 0 ||
            GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0) return false;

        var inputs = BuildKeyboardInputs(command);
        if (inputs.Length == 0 || GetForegroundWindow() != foreground) return false;
        var size = Marshal.SizeOf<Input>();
        var sent = (int)SendInput((uint)inputs.Length, inputs, size);
        // Even if releasing a letter fails, still attempt to release the modifier.
        if (sent != inputs.Length)
            foreach (var release in MissingKeyUps(inputs, sent)) SendInput(1, [release], size);
        if (sent > 0) ReportActivity();
        return sent == inputs.Length;
    }

    internal static Input[] BuildKeyboardInputs(DesktopKeyboard command)
    {
        if (!command.IsValid()) return [];
        static Input Stroke(ushort key, ushort scan = 0, uint flags = 0) => new()
        {
            Type = 1, Keyboard = new KeyboardInput { VirtualKey = key, Scan = scan, Flags = flags }
        };
        if (command.Text is { } text)
        {
            // KEYEVENTF_UNICODE sends UTF-16 directly, independently of the physical layout and clipboard.
            var inputs = new Input[text.Length * 2];
            for (var i = 0; i < text.Length; i++)
            {
                inputs[i * 2] = Stroke(0, text[i], Unicode);
                inputs[i * 2 + 1] = Stroke(0, text[i], Unicode | KeyUp);
            }
            return inputs;
        }

        var key = command.Key!;
        if (key.StartsWith("Ctrl+", StringComparison.Ordinal))
            return [Stroke(Control), Stroke(key[^1]), Stroke(key[^1], flags: KeyUp), Stroke(Control, flags: KeyUp)];
        var code = key switch
        {
            "Backspace" => 0x08, "Tab" => 0x09, "Enter" => 0x0D, "Escape" => 0x1B,
            "ArrowLeft" => 0x25, "ArrowUp" => 0x26, "ArrowRight" => 0x27, "ArrowDown" => 0x28,
            "Delete" => 0x2E, _ => 0
        };
        if (code == 0) return [];
        var flags = code >= 0x25 ? Extended : 0;
        return [Stroke((ushort)code, flags: flags), Stroke((ushort)code, flags: flags | KeyUp)];
    }

    // SendInput may accept a prefix. Release only keys pressed by that prefix, never replay the text.
    internal static Input[] MissingKeyUps(Input[] inputs, int sent)
    {
        if (sent <= 0 || sent >= inputs.Length) return [];
        if (inputs[0].Keyboard.VirtualKey == Control)
            return sent == 2 ? [inputs[2], inputs[3]] : [inputs[3]];
        return sent % 2 == 1 ? [inputs[sent]] : [];
    }
}
