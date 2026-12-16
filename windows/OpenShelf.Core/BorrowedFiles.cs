namespace OpenShelf.Core;

/// <summary>
/// Files dragged out of a browser or a mail program don't exist on the disk, so ShiftDrop keeps a working copy of them in the temp
/// folder. "Beside the original" means nothing for those: whatever is made from them goes to Downloads.
/// </summary>
public static class BorrowedFiles
{
    private static readonly TimeSpan Keep = TimeSpan.FromDays(14);

    public static string Root { get; } = Path.Combine(Path.GetTempPath(), "ShiftDrop", "Dropped");

    public static string Downloads => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    public static bool Contains(string path) =>
        Path.GetFullPath(path).StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>A fresh folder for one drag, so names never collide.</summary>
    public static string NewFolder() =>
        Directory.CreateDirectory(Path.Combine(Root, Guid.NewGuid().ToString("N")[..8])).FullName;

    /// <summary>Removes copies nobody has needed for two weeks; a shelf may still show the newer ones.</summary>
    public static void CleanUp()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            try { if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(folder) > Keep) Directory.Delete(folder, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
