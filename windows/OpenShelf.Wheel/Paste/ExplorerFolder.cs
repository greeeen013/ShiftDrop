using System.IO;
using System.Runtime.InteropServices;

namespace OpenShelf.Wheel;

/// <summary>
/// The folder shown in an Explorer window (its active tab on Windows 11) or the desktop, through Shell.Application.
/// Use on the UI (STA) thread and dispose when done.
/// </summary>
internal sealed class ExplorerFolder : IDisposable
{
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private const int SVSI_SELECT = 0x1, SVSI_DESELECTOTHERS = 0x4, SVSI_ENSUREVISIBLE = 0x8, SVSI_FOCUSED = 0x10;

    private object? _shell, _windows;
    private readonly dynamic? _document;

    /// <summary>A real directory, never a virtual place such as This PC, a library or search results.</summary>
    public string Path { get; }

    private ExplorerFolder(string path, object? shell, object? windows, object? document)
    {
        Path = path;
        _shell = shell;
        _windows = windows;
        _document = document;
    }

    /// <summary>Null when the window shows no folder of the file system.</summary>
    public static ExplorerFolder? Find(nint foreground)
    {
        object? shell = null, windows = null;
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is null) return Fail("paste: Shell.Application is missing");
            shell = Activator.CreateInstance(type);
            windows = shell is null ? null : type.InvokeMember("Windows", System.Reflection.BindingFlags.InvokeMethod, null, shell, null);
            if (windows is null) return Fail("paste: no shell windows");

            if (PasteRules.IsDesktop(Native.ClassNameOf(foreground)))
            {
                var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                object? view = null;
                try { if (ExplorerSelection.DesktopBrowser(windows) is { } browser) view = ((dynamic)browser).Document; }
                catch (Exception ex) { Log.Write($"paste: desktop view unavailable: {ex.Message}"); }
                return Keep(desktop, view);
            }

            // Every tab of a Windows 11 window is a window of its own in this list, all with the same HWND. Each tab lives in a
            // ShellTabWindowClass child, and the one in front is the active tab. Should no tab say it is that one, take the first.
            var activeTab = PasteNative.FindWindowEx(foreground, 0, "ShellTabWindowClass", null);
            object? chosen = null, first = null;
            foreach (var window in (System.Collections.IEnumerable)windows)
            {
                try
                {
                    if ((long)((dynamic)window).HWND != (long)foreground) continue;
                    first ??= window;
                    if (activeTab != 0 && TabOf(window) == activeTab) { chosen = window; break; }
                }
                catch (Exception ex) { Log.Write($"paste: explorer window skipped: {ex.Message}"); }
            }
            chosen ??= first;
            if (chosen is null) return Fail("paste: no Explorer window found");

            object? document = ((dynamic)chosen).Document;
            string? path = document is null ? null : (string?)((dynamic)document).Folder?.Self?.Path;
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return Fail($"paste: '{path}' is not a folder");
            return Keep(path, document);
        }
        catch (Exception ex)
        {
            Log.Error("paste: ExplorerFolder", ex);
            return Fail(null);
        }

        ExplorerFolder Keep(string path, object? document)
        {
            var found = new ExplorerFolder(path, shell, windows, document);
            shell = windows = null;
            return found;
        }

        ExplorerFolder? Fail(string? why)
        {
            if (why is not null) Log.Write(why);
            Release(ref windows);
            Release(ref shell);
            return null;
        }
    }

    /// <summary>The window of this tab (IShellBrowser::GetWindow), or null where tabs don't exist.</summary>
    private static nint? TabOf(object window)
    {
        if (window is not IComServiceProvider provider) return null;
        var sid = SID_STopLevelBrowser;
        var iid = IID_IShellBrowser;
        if (provider.QueryService(ref sid, ref iid, out var found) != 0 || found is not IOleWindow browser) return null;
        try { return browser.GetWindow(out var hwnd) == 0 ? hwnd : null; }
        finally { Marshal.ReleaseComObject(found); }
    }

    /// <summary>Selects the new file, as Explorer does after a paste. The view lists it only once it hears about it, so this tries a few times.</summary>
    public async Task SelectAsync(string file)
    {
        if (_document is null) return;
        var name = System.IO.Path.GetFileName(file);
        foreach (var delay in new[] { 100, 250, 500, 1000 })
        {
            await Task.Delay(delay);
            try
            {
                dynamic? item = _document.Folder.ParseName(name);
                if (item is null) continue;
                _document.SelectItem(item, SVSI_SELECT | SVSI_DESELECTOTHERS | SVSI_ENSUREVISIBLE | SVSI_FOCUSED);
                string? focused = _document.FocusedItem?.Path;
                if (string.Equals(focused, file, StringComparison.OrdinalIgnoreCase)) return;
            }
            catch (Exception ex) { Log.Write($"paste: select failed: {ex.Message}"); }
        }
    }

    public void Dispose()
    {
        Release(ref _windows);
        Release(ref _shell);
    }

    private static void Release(ref object? com)
    {
        if (com is not null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
        com = null;
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? found);
    }

    /// <summary>IShellBrowser starts with IOleWindow's methods; GetWindow is the only one called.</summary>
    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleWindow
    {
        [PreserveSig] int GetWindow(out nint hwnd);
    }
}
