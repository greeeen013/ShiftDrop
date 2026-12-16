using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenShelf.Wheel;

/// <summary>
/// Moves a press of the mouse button that began in another app over to us. Windows keeps sending the mouse to the window that was
/// pressed, so a drag of ours started under that press would never hear a thing. An invisible window goes under the pointer and
/// the press is repeated on it (up and down in one go); from then on the mouse belongs to us, and letting go works as always.
/// </summary>
internal sealed class PressCatcher : IDisposable
{
    private const int MouseHook = 14, LeftDown = 0x201, LeftUp = 0x202;
    private const uint InputMouse = 0, EventMove = 0x1, EventDown = 0x2, EventUp = 0x4;
    private static readonly nint Mark = 0x4F534350;

    private readonly Window _window;
    private readonly Border _surface;
    private readonly HookProc _proc;
    private TaskCompletionSource<bool> _caught = new();
    private nint _hook, _handle;
    private bool _letGo, _repeated;

    public PressCatcher()
    {
        // Alpha 1 of 255: not visible, yet solid to the mouse.
        _surface = new Border { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
        _window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false,
            ShowActivated = false, Focusable = false, ResizeMode = ResizeMode.NoResize, Left = -32000, Top = -32000, Width = 10, Height = 10,
            WindowStartupLocation = WindowStartupLocation.Manual, Content = _surface,
        };
        _surface.MouseLeftButtonDown += (_, e) => { e.Handled = true; _caught.TrySetResult(true); };
        _proc = OnMouse;
    }

    /// <summary>The element to start the drag from.</summary>
    public UIElement Source => _surface;

    /// <summary>Creates the window, out of sight. It takes longer than everything else here, so it is done before it is needed.</summary>
    public void WarmUp()
    {
        if (_handle != 0) return;
        var handle = new WindowInteropHelper(_window).EnsureHandle();
        var style = Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(handle, Native.GWL_EXSTYLE, style | (nint)(Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
        _window.Show();
        _window.UpdateLayout();
        _handle = handle;
        StepAside();
    }

    /// <summary>Puts the window under the pointer.</summary>
    public void Prepare()
    {
        WarmUp();
        _caught = new();
        _letGo = _repeated = false;
        Place(_handle);
    }

    /// <summary>True when the press is ours and the button is still down.</summary>
    public async Task<bool> TakeAsync()
    {
        _hook = SetWindowsHookEx(MouseHook, _proc, GetModuleHandle(null), 0);
        if (_hook == 0) Log.Write($"press: no mouse hook ({Marshal.GetLastWin32Error()})");
        if (!Native.IsDown(Native.VK_LBUTTON)) return false;
        Place(_handle);
        var inputs = new[] { Mouse(EventUp), Mouse(EventDown) };
        if (SendInput(2, inputs, Marshal.SizeOf<INPUT>()) != 2) { Log.Write($"press: not repeated ({Marshal.GetLastWin32Error()})"); return false; }

        var caught = await Task.WhenAny(_caught.Task, Task.Delay(400)) == _caught.Task;
        if (_letGo) Release();
        Log.Write($"press: caught {caught}, let go {_letGo}");
        if (!caught || _letGo)
        {
            // Never leave a button down that nobody holds.
            if (!_letGo && !Native.IsDown(Native.VK_LBUTTON)) Release();
            return false;
        }
        return true;
    }

    /// <summary>Out of the way, so the pointer reaches the app below.</summary>
    public void StepAside()
    {
        if (_hook != 0) { UnhookWindowsHookEx(_hook); _hook = 0; }
        Native.SetWindowPos(_handle, Native.HWND_TOPMOST, -32000, -32000, 10, 10, Native.SWP_NOACTIVATE);
    }

    private static void Place(nint handle)
    {
        const int side = 600;
        var p = Native.CursorPos();
        Native.SetWindowPos(handle, Native.HWND_TOPMOST, p.X - side / 2, p.Y - side / 2, side, side, Native.SWP_NOACTIVATE);
    }

    private static void Release() => SendInput(1, [Mouse(EventUp)], Marshal.SizeOf<INPUT>());

    /// <summary>A mouse move of nothing: makes a running drag look again at whether it should go on.</summary>
    public static void Nudge() => SendInput(1, [Mouse(EventMove)], Marshal.SizeOf<INPUT>());

    /// <summary>Notices the user letting go just before the repeated press, which would otherwise leave the button stuck.</summary>
    private nint OnMouse(int code, nint message, nint info)
    {
        if (code >= 0)
        {
            var ours = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(info).Extra == Mark;
            if (message == LeftDown && ours) _repeated = true;
            else if (message == LeftUp && !ours && !_repeated) _letGo = true;
        }
        return CallNextHookEx(_hook, code, message, info);
    }

    public void Dispose()
    {
        if (_hook != 0) { UnhookWindowsHookEx(_hook); _hook = 0; }
        try { _window.Close(); } catch (InvalidOperationException) { }
    }

    private static INPUT Mouse(uint flags) => new() { Type = InputMouse, Data = new MOUSEINPUT { Flags = flags, Extra = Mark } };

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int X, Y; public uint Data, Flags, Time; public nint Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint Type; public MOUSEINPUT Data; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT { public int X, Y; public uint Data, Flags, Time; public nint Extra; }

    private delegate nint HookProc(int code, nint message, nint info);

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")] private static extern nint SetWindowsHookEx(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
