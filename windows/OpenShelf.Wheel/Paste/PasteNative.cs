using System.Runtime.InteropServices;

namespace OpenShelf.Wheel;

/// <summary>Win32 calls used only by the picture paste: clipboard formats, the focused window of another app, a hook thread's message loop.</summary>
internal static class PasteNative
{
    public const uint CF_BITMAP = 2, CF_DIB = 8, CF_UNICODETEXT = 13, CF_HDROP = 15, CF_DIBV5 = 17;
    public const uint WM_QUIT = 0x12, PM_NOREMOVE = 0;

    [StructLayout(LayoutKind.Sequential)]
    public struct GUITHREADINFO
    {
        public int cbSize, flags;
        public nint hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public int caretLeft, caretTop, caretRight, caretBottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam, lParam;
        public uint time;
        public int x, y;
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetGUIThreadInfo(uint threadId, ref GUITHREADINFO info);
    [DllImport("user32.dll")] public static extern nint GetParent(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint FindWindowEx(nint parent, nint after, string? className, string? title);
    [DllImport("user32.dll")] public static extern int GetMessage(out MSG msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool PeekMessage(out MSG msg, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool PostThreadMessage(uint threadId, uint message, nint wParam, nint lParam);

    private static readonly Lazy<uint[]> PictureFormats = new(() =>
        [CF_DIB, CF_DIBV5, CF_BITMAP, RegisterClipboardFormat("PNG"), RegisterClipboardFormat("image/png")]);

    private static readonly Lazy<uint[]> FileFormats = new(() =>
    [
        CF_HDROP, RegisterClipboardFormat("FileGroupDescriptorW"), RegisterClipboardFormat("FileGroupDescriptor"),
        RegisterClipboardFormat("Shell IDList Array"),
    ]);

    /// <summary>Asks without opening the clipboard, so it is safe on any thread and never blocks another app.</summary>
    public static ClipboardOffer Offer() => new(
        Image: PictureFormats.Value.Any(f => f != 0 && IsClipboardFormatAvailable(f)),
        Files: FileFormats.Value.Any(f => f != 0 && IsClipboardFormatAvailable(f)),
        Text: IsClipboardFormatAvailable(CF_UNICODETEXT));

    /// <summary>The window with the keyboard focus in <paramref name="foreground"/>'s thread, or 0.</summary>
    public static nint FocusOf(nint foreground)
    {
        var thread = Native.GetWindowThreadProcessId(foreground, out _);
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.hwndFocus : 0;
    }
}
