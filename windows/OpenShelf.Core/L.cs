using System.Text.RegularExpressions;

namespace OpenShelf.Core;

/// <summary>
/// The language switch. The code keeps its English text; the few helpers that put text on screen pass it through <see cref="T"/>, which
/// looks it up in the chosen language. Text without a translation (file names, rare errors) is shown as it is, so nothing can break.
/// </summary>
public static partial class L
{
    private static readonly Lazy<(Dictionary<string, string> Exact, List<(Regex Match, string Text)> Patterns)> Czech = new(() => Build(CzechText));
    private static volatile string _language = "en";

    /// <summary>"en" or "cs".</summary>
    public static string Language { get => _language; set => _language = value == "cs" ? "cs" : "en"; }

    public static string T(string text)
    {
        if (_language != "cs" || string.IsNullOrEmpty(text)) return text;
        var (exact, patterns) = Czech.Value;
        if (exact.TryGetValue(text, out var found)) return found;
        foreach (var (match, format) in patterns)
        {
            var m = match.Match(text);
            if (!m.Success) continue;
            // Parts can be translatable themselves ("Choose a folder: Screenshots").
            var parts = m.Groups.Values.Skip(1).Select(g => (object)(exact.TryGetValue(g.Value, out var part) ? part : g.Value)).ToArray();
            return string.Format(format, parts);
        }
        return text;
    }

    /// <summary>Entries with {0}, {1} become patterns; the rest are looked up directly.</summary>
    private static (Dictionary<string, string>, List<(Regex, string)>) Build(IEnumerable<(string English, string Other)> text)
    {
        var exact = new Dictionary<string, string>();
        var patterns = new List<(Regex, string)>();
        foreach (var (english, other) in text)
        {
            if (!english.Contains("{0}")) { exact[english] = other; continue; }
            var pattern = Regex.Replace(Regex.Escape(english), @"\\\{(\d)}", "(.+?)");
            patterns.Add((new Regex("^" + pattern + "$", RegexOptions.Singleline | RegexOptions.CultureInvariant), other));
        }
        return (exact, patterns);
    }
}
