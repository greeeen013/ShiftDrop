namespace OpenShelf.Core;

/// <summary>One trigger opens a wheel of categories, or each wheel has its own keys.</summary>
public enum WheelLayout { Single, Separate }

/// <summary>Where converted files go.</summary>
public enum SaveLocation { Ask, BesideOriginal, Folder }

/// <summary>Settings this fork adds to OpenShelf, kept in the free-form values of <see cref="IPreferences"/> so a missing or
/// odd value simply means the default.</summary>
public static class AppOptions
{
    public const string WheelLayoutKey = "wheel.layout", BitrateInWheelKey = "wheel.bitrate",
        SaveLocationKey = "save.location", SaveFolderKey = "save.folder", LanguageKey = "ui.language", PasteImagesKey = "paste.images";

    public static WheelLayout GetWheelLayout(this IPreferences p) =>
        p.GetJson(WheelLayoutKey) == "separate" ? WheelLayout.Separate : WheelLayout.Single;
    public static void SetWheelLayout(this IPreferences p, WheelLayout v) => p.SetJson(WheelLayoutKey, v == WheelLayout.Separate ? "separate" : null);

    /// <summary>Resting on MP3 offers bitrates in the wheel. Default on.</summary>
    public static bool GetBitrateInWheel(this IPreferences p) => p.GetJson(BitrateInWheelKey) != "false";
    public static void SetBitrateInWheel(this IPreferences p, bool v) => p.SetJson(BitrateInWheelKey, v ? null : "false");

    public static SaveLocation GetSaveLocation(this IPreferences p) => p.GetJson(SaveLocationKey) switch
    {
        "beside" => SaveLocation.BesideOriginal,
        "folder" => SaveLocation.Folder,
        _ => SaveLocation.Ask,
    };
    public static void SetSaveLocation(this IPreferences p, SaveLocation v) => p.SetJson(SaveLocationKey, v switch
    {
        SaveLocation.BesideOriginal => "beside", SaveLocation.Folder => "folder", _ => null,
    });

    /// <summary>The folder for <see cref="SaveLocation.Folder"/>; Downloads\Converted until one is chosen.</summary>
    public static string GetSaveFolder(this IPreferences p) => p.GetJson(SaveFolderKey) is { Length: > 0 } folder
        ? folder
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Converted");
    public static void SetSaveFolder(this IPreferences p, string? v) => p.SetJson(SaveFolderKey, string.IsNullOrWhiteSpace(v) ? null : v);

    /// <summary>Ctrl+V in an Explorer folder or on the desktop saves a copied picture there as a PNG file. Default on.</summary>
    public static bool GetPasteImages(this IPreferences p) => p.GetJson(PasteImagesKey) != "false";
    public static void SetPasteImages(this IPreferences p, bool v) => p.SetJson(PasteImagesKey, v ? null : "false");

    /// <summary>"en" or "cs". English until changed.</summary>
    public static string GetLanguage(this IPreferences p) => p.GetJson(LanguageKey) == "cs" ? "cs" : "en";
    public static void SetLanguage(this IPreferences p, string v) => p.SetJson(LanguageKey, v == "cs" ? "cs" : null);
}
