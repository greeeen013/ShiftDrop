using System.IO;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using OpenShelf.Convert;
using OpenShelf.Core;

namespace OpenShelf.App;

/// <summary>Where one batch is saved.</summary>
/// <param name="Folder">The folder, or null for beside each original.</param>
/// <param name="File">The exact file chosen in the Save dialog (it may exist: the dialog asked about replacing it), or null for automatic names.</param>
public sealed record SaveTarget(string? Folder, string? File = null)
{
    public static readonly SaveTarget Beside = new(Folder: null);   // named: a bare null would pick the record's copy constructor

    /// <summary>Follows the "Save converted files" setting, asking when it says so. Null when the user cancelled.</summary>
    public static SaveTarget? Resolve(IPreferences preferences, OutputFormat format, WheelRun run)
    {
        switch (preferences.GetSaveLocation())
        {
            case SaveLocation.Folder:
                var folder = preferences.GetSaveFolder();
                Directory.CreateDirectory(folder);
                return new SaveTarget(folder);
            case SaveLocation.Ask when !run.Unattended:
                return Ask(format, run);
            default:
                return Beside;
        }
    }

    private static SaveTarget? Ask(OutputFormat format, WheelRun run)
    {
        var first = run.Paths[0].TrimEnd('\\', '/');
        var start = OutputNaming.FolderFor(Path.GetFullPath(first));
        using var owner = new DialogOwner(run.Pointer);

        if (WritesOneFile(run.Paths, format) && format.FileExtension() is { } extension)
        {
            var title = format.Title();
            var dialog = new SaveFileDialog
            {
                Title = string.Format(L.T("Save as {0}"), title),
                FileName = OutputNaming.VisibleName(Path.GetFileNameWithoutExtension(first)) + "." + extension,
                Filter = $"{title} (*.{extension})|*.{extension}",
                AddExtension = true,
                OverwritePrompt = true,
                InitialDirectory = start,
            };
            if (dialog.ShowDialog(owner.Window) != true) return null;
            var file = Path.GetFullPath(dialog.FileName);
            if (!file.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase)) file += "." + extension;
            // Replacing an original while it is being read would lose it.
            if (run.Paths.Any(p => string.Equals(Path.GetFullPath(p), file, StringComparison.OrdinalIgnoreCase)))
                return new SaveTarget(Path.GetDirectoryName(file));
            return new SaveTarget(Path.GetDirectoryName(file), file);
        }

        var folders = new OpenFolderDialog { Title = L.T("Choose where to save the converted files"), InitialDirectory = start };
        return folders.ShowDialog(owner.Window) == true ? new SaveTarget(folders.FolderName) : null;
    }

    /// <summary>Keeps dragged web pictures and attachments for good, following the same setting. Null when the user cancelled.</summary>
    public static IReadOnlyList<string>? Keep(IPreferences preferences, WheelRun run)
    {
        var folder = BorrowedFiles.Downloads;
        switch (preferences.GetSaveLocation())
        {
            case SaveLocation.Folder: folder = preferences.GetSaveFolder(); break;
            case SaveLocation.Ask:
                using (var owner = new DialogOwner(run.Pointer))
                {
                    if (run.Paths.Count == 1 && System.IO.File.Exists(run.Paths[0]))
                    {
                        var extension = Path.GetExtension(run.Paths[0]);
                        var dialog = new SaveFileDialog
                        {
                            Title = L.T("Save"), FileName = Path.GetFileName(run.Paths[0]), InitialDirectory = folder, OverwritePrompt = true,
                            Filter = extension.Length > 1 ? $"{extension[1..].ToUpperInvariant()} (*{extension})|*{extension}" : "*.*|*.*",
                        };
                        if (dialog.ShowDialog(owner.Window) != true) return null;
                        System.IO.File.Copy(run.Paths[0], dialog.FileName, overwrite: true);
                        return [dialog.FileName];
                    }
                    var folders = new OpenFolderDialog { Title = L.T("Choose where to save the files"), InitialDirectory = folder };
                    if (folders.ShowDialog(owner.Window) != true) return null;
                    folder = folders.FolderName;
                }
                break;
        }
        Directory.CreateDirectory(folder);
        return run.Paths.Select(path => CopyInto(path, folder)).ToList();
    }

    private static string CopyInto(string path, string folder)
    {
        if (!Directory.Exists(path))
        {
            var extension = Path.GetExtension(path).TrimStart('.');
            var file = OutputNaming.UniquePath(folder, Path.GetFileNameWithoutExtension(path), extension.Length == 0 ? null : extension);
            System.IO.File.Copy(path, file);
            return file;
        }
        var target = OutputNaming.UniquePath(folder, Path.GetFileName(path), null);
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(target, Path.GetRelativePath(path, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            System.IO.File.Copy(file, to);
        }
        return target;
    }

    /// <summary>False when one batch can write several files: several sources, or a page or slide per picture.</summary>
    public static bool WritesOneFile(IReadOnlyList<string> paths, OutputFormat format) =>
        format.IsArchive() || (paths.Count == 1 && OneFilePerSource(paths[0], format));

    public static bool OneFilePerSource(string path, OutputFormat format) =>
        format != OutputFormat.Extract
        && !(format is OutputFormat.Jpg or OutputFormat.Png && FileKinds.Of(path) is not (FileKind.Image or FileKind.Video));

    /// <summary>Gives what was written the name chosen in the dialog.</summary>
    public IReadOnlyList<string> Apply(IReadOnlyList<string> written)
    {
        if (File is null || written.Count != 1 || string.Equals(written[0], File, StringComparison.OrdinalIgnoreCase)) return written;
        System.IO.File.Move(written[0], File, overwrite: true);
        return [File];
    }
}

/// <summary>An invisible window at the pointer that owns a dialog, so it opens in front even though the app has no window of its own.</summary>
internal sealed partial class DialogOwner : IDisposable
{
    public Window Window { get; }

    public DialogOwner(ScreenPoint at)
    {
        Window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Opacity = 0, ShowInTaskbar = false, Topmost = true,
            Width = 1, Height = 1, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0,
        };
        Window.Show();
        var handle = new WindowInteropHelper(Window).Handle;
        SetWindowPos(handle, -1, at.X, at.Y, 1, 1, 0);
        // The drop left another app in front; borrow its input queue so Windows lets us come forward.
        var front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var mine = GetCurrentThreadId();
        var attached = front != 0 && front != mine && AttachThreadInput(mine, front, true);
        SetForegroundWindow(handle);
        if (attached) AttachThreadInput(mine, front, false);
        Window.Activate();
    }

    public void Dispose() => Window.Close();

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
