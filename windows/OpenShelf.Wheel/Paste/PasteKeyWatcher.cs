using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OpenShelf.Wheel;

/// <summary>
/// Notices Ctrl+V in the file list of an Explorer window or the desktop. The low-level hook lives on a thread of its own with its
/// own message loop, so typing anywhere in Windows never waits for ShiftDrop's UI thread, and the callback only asks a few cheap
/// questions (no clipboard, no COM: both fail inside an input-synchronous hook call). The key is always passed on.
/// </summary>
internal sealed class PasteKeyWatcher : IDisposable
{
    private readonly Native.LowLevelKeyboardProc _proc;
    private readonly Action<nint> _pressed;
    private Thread? _thread;
    private uint _threadId;
    private nint _hook;
    private bool _vDown;

    /// <param name="pressed">Called on the hook thread with the Explorer window; must only hand the work over to another thread.</param>
    public PasteKeyWatcher(Action<nint> pressed)
    {
        _pressed = pressed;
        _proc = Callback;
    }

    public void Start()
    {
        if (_thread is not null) return;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "ShiftDrop paste keys" };
        _thread.Start();
        ready.Wait(TimeSpan.FromSeconds(2));
    }

    private void Run(ManualResetEventSlim ready)
    {
        _threadId = Native.GetCurrentThreadId();
        PasteNative.PeekMessage(out _, 0, 0, 0, PasteNative.PM_NOREMOVE);   // makes the message queue, so WM_QUIT can reach it
        using (var process = Process.GetCurrentProcess())
        using (var module = process.MainModule)
            _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(module?.ModuleName), 0);
        if (_hook == 0) Log.Write($"paste hook failed: {Marshal.GetLastWin32Error()}");
        else Log.Write("paste hook installed");
        ready.Set();
        if (_hook == 0) return;

        while (PasteNative.GetMessage(out _, 0, 0, 0) > 0) { }

        Native.UnhookWindowsHookEx(_hook);
        _hook = 0;
        Log.Write("paste hook removed");
    }

    private nint Callback(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            try
            {
                var message = (int)wParam;
                var data = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                if (data.vkCode == PasteRules.VK_V)
                {
                    if (message is Native.WM_KEYUP or Native.WM_SYSKEYUP) _vDown = false;
                    else if (message is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN && !_vDown)   // held keys repeat; one paste per press
                    {
                        _vDown = true;
                        if (PasteRules.IsPasteChord(PasteRules.VK_V, Native.HeldModifiers())) Check();
                    }
                }
            }
            catch (Exception ex) { Log.Error("paste hook", ex); }
        }
        return Native.CallNextHookEx(_hook, code, wParam, lParam);
    }

    private void Check()
    {
        var foreground = Native.GetForegroundWindow();
        if (foreground == 0 || !PasteRules.IsExplorerWindow(Native.ClassNameOf(foreground))) return;
        var focus = PasteNative.FocusOf(foreground);
        var focusClass = focus == 0 ? "" : Native.ClassNameOf(focus);
        var parentClass = focus == 0 ? "" : Native.ClassNameOf(PasteNative.GetParent(focus));
        if (!PasteRules.IsFolderView(focusClass, parentClass))
        {
            ThreadPool.QueueUserWorkItem(_ => Log.Write($"paste: focus is {focusClass} in {parentClass}, not a file list"));   // no file I/O inside the hook
            return;
        }
        _pressed(foreground);
    }

    public void Dispose()
    {
        var thread = _thread;
        if (thread is null) return;
        _thread = null;
        if (_threadId != 0) PasteNative.PostThreadMessage(_threadId, PasteNative.WM_QUIT, 0, 0);
        thread.Join(TimeSpan.FromSeconds(2));
    }
}
