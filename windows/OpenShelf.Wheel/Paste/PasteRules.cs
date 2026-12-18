using System.Globalization;
using OpenShelf.Core;

namespace OpenShelf.Wheel;

/// <summary>What is on the clipboard, as far as pasting a picture into a folder is concerned.</summary>
internal readonly record struct ClipboardOffer(bool Image, bool Files, bool Text);

/// <summary>
/// When Ctrl+V in Explorer should save the clipboard's picture as a file. Pure, so it is tested without a clipboard or a hook.
/// Explorer itself pastes nothing from a clipboard that holds only a picture, so the key is never taken away from it.
/// </summary>
internal static class PasteRules
{
    public const int VK_V = 0x56;

    /// <summary>Ctrl+V and nothing else: Ctrl+Shift+V, Ctrl+Alt+V (AltGr) and Win combinations are other commands.</summary>
    public static bool IsPasteChord(int virtualKey, Modifiers held) => virtualKey == VK_V && held == Modifiers.Control;

    /// <summary>A folder window of Explorer (Windows 10 and 11) or the desktop.</summary>
    public static bool IsExplorerWindow(string windowClass) => windowClass is "CabinetWClass" or "ExploreWClass" || IsDesktop(windowClass);

    public static bool IsDesktop(string windowClass) => windowClass is "Progman" or "WorkerW";

    /// <summary>
    /// The keyboard focus is on the list of files itself (DirectUIHWND in a folder, SysListView32 on the desktop, both inside
    /// SHELLDLL_DefView), not in the rename box, the address bar, the search box or the navigation pane, where Ctrl+V pastes text.
    /// </summary>
    public static bool IsFolderView(string focusClass, string focusParentClass) =>
        focusClass is "DirectUIHWND" or "SysListView32" && focusParentClass == "SHELLDLL_DefView";

    /// <summary>
    /// Only a picture. Files (and virtual files from mail or a browser) are pasted by Explorer itself. A picture that comes with
    /// text is a rendering of something else (cells copied in Excel, a passage in Word), not a picture the user copied.
    /// </summary>
    public static bool ShouldSave(ClipboardOffer offer) => offer.Image && !offer.Files && !offer.Text;

    /// <summary>"Pasted image 2026-12-18 175701", like the names Windows gives screenshots.</summary>
    public static string BaseName(DateTime now) =>
        L.T("Pasted image") + " " + now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);
}
