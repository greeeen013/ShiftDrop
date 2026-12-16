using System.IO;

namespace OpenShelf.App;

/// <summary>Brings settings, shelves and downloaded tools along from before the app was called ShiftDrop.</summary>
internal static class UserData
{
    private const string OldName = "OpenShelf", NewName = "ShiftDrop";

    /// <summary>Call before anything opens a file in either folder.</summary>
    public static void BringAlong()
    {
        BringAlong(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        BringAlong(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    /// <summary>Renames the old folder in <paramref name="root"/>. Never touches a folder the new name already has, and a failure
    /// (a file in use) leaves everything where it was.</summary>
    internal static bool BringAlong(string root)
    {
        var from = Path.Combine(root, OldName);
        var to = Path.Combine(root, NewName);
        try
        {
            if (!Directory.Exists(from) || Directory.Exists(to)) return false;
            Directory.Move(from, to);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
