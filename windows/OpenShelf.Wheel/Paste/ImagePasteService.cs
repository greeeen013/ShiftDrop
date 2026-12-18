using System.IO;
using System.Windows.Threading;
using OpenShelf.Core;

namespace OpenShelf.Wheel;

/// <summary>
/// Ctrl+V in an Explorer folder or on the desktop with a picture on the clipboard saves it there as a PNG and selects it.
/// Explorer can't paste a bare picture, so this only fills that gap. On while <see cref="AppOptions.GetPasteImages"/> is.
/// </summary>
public sealed class ImagePasteService : IDisposable
{
    private readonly IPreferences _preferences;
    private readonly IToastService _toasts;
    private Dispatcher? _dispatcher;
    private PasteKeyWatcher? _watcher;
    private bool _busy, _disposed;

    public ImagePasteService(IPreferences preferences, IToastService toasts)
    {
        _preferences = preferences;
        _toasts = toasts;
    }

    /// <summary>Call on the WPF UI thread.</summary>
    public void Start()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _preferences.Changed += OnPreferencesChanged;
        Sync();
    }

    private void OnPreferencesChanged() => _dispatcher?.BeginInvoke(Sync);

    /// <summary>The hook exists only while the setting is on.</summary>
    private void Sync()
    {
        if (_disposed) return;
        var on = _preferences.GetPasteImages();
        if (on && _watcher is null)
        {
            _watcher = new PasteKeyWatcher(foreground => _dispatcher?.BeginInvoke(() => _ = PasteAsync(foreground)));
            _watcher.Start();
        }
        else if (!on && _watcher is not null)
        {
            _watcher.Dispose();
            _watcher = null;
        }
    }

    private async Task PasteAsync(nint foreground)
    {
        if (_busy || _disposed) return;
        _busy = true;
        try
        {
            if (!PasteRules.ShouldSave(PasteNative.Offer())) return;
            using var folder = ExplorerFolder.Find(foreground);
            if (folder is null) return;
            var png = ClipboardImage.ReadPng();
            if (png is null) { Log.Write("paste: no readable picture on the clipboard"); return; }

            string saved;
            try { saved = Save(folder.Path, png, DateTime.Now); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Write($"paste: can't write in {folder.Path}: {e.Message}");
                _toasts.Show("Couldn't save the picture here", Native.CursorPos());
                return;
            }
            Log.Write($"paste: saved {saved}");
            _toasts.Show($"{Path.GetFileName(saved)} saved", Native.CursorPos());
            await folder.SelectAsync(saved);
        }
        catch (Exception ex) { Log.Error("paste", ex); }
        finally { _busy = false; }
    }

    /// <summary>Writes <paramref name="png"/> into <paramref name="folder"/> under a new name; never replaces a file.</summary>
    internal static string Save(string folder, byte[] png, DateTime now)
    {
        var baseName = PasteRules.BaseName(now);
        for (var attempt = 0; ; attempt++)
        {
            var path = OutputNaming.UniquePath(folder, baseName, "png");
            FileStream file;
            try { file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException) when (attempt < 5 && File.Exists(path)) { continue; }   // taken in the meantime: pick the next name
            try
            {
                using (file) file.Write(png);
                return path;
            }
            catch
            {
                try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                throw;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _preferences.Changed -= OnPreferencesChanged;
        _watcher?.Dispose();
        _watcher = null;
    }
}
