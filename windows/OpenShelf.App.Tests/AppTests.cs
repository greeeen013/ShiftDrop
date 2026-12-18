using System.IO;
using OpenShelf.App;
using OpenShelf.Convert;
using OpenShelf.Core;
using Xunit;

namespace OpenShelf.App.Tests;

public class MemoryPreferences : System.Reflection.DispatchProxy
{
    public Dictionary<string, string?> Values { get; } = [];
    public static (IPreferences, MemoryPreferences) Create()
    {
        var p = Create<IPreferences, MemoryPreferences>();
        return (p, (MemoryPreferences)(object)p);
    }
    protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case "GetJson": return Values.GetValueOrDefault((string)args![0]!);
            case "SetJson": Values[(string)args![0]!] = (string?)args[1]; return null;
            default: return method.ReturnType is { IsValueType: true } t && t != typeof(void) ? Activator.CreateInstance(t) : null;
        }
    }
}

public class SaveTargetTests
{
    private static WheelRun Run(bool unattended) => new([@"C:\x\a.m4a"], default, false, null) { Unattended = unattended };

    [Fact]
    public void Defaults_ask_english_single_wheel()
    {
        var (p, _) = MemoryPreferences.Create();
        Assert.Equal(SaveLocation.Ask, p.GetSaveLocation());
        Assert.Equal(WheelLayout.Single, p.GetWheelLayout());
        Assert.Equal("en", p.GetLanguage());
        Assert.True(p.GetBitrateInWheel());
        Assert.True(p.GetPasteImages());
    }

    [Fact]
    public void Pasting_pictures_is_stored_only_when_turned_off()
    {
        var (p, memory) = MemoryPreferences.Create();
        p.SetPasteImages(false);
        Assert.False(p.GetPasteImages());
        Assert.Equal("false", memory.Values[AppOptions.PasteImagesKey]);
        p.SetPasteImages(true);
        Assert.True(p.GetPasteImages());
        Assert.Null(memory.Values[AppOptions.PasteImagesKey]);
    }

    [Fact]
    public void Unattended_runs_never_ask_and_save_beside_the_original()
    {
        var (p, _) = MemoryPreferences.Create();
        Assert.Equal(new SaveTarget(Folder: null), SaveTarget.Resolve(p, OutputFormat.Mp3, Run(true)));
    }

    [Fact]
    public void Beside_the_original_works_for_the_wheel_too()
    {
        var (p, _) = MemoryPreferences.Create();
        p.SetSaveLocation(SaveLocation.BesideOriginal);
        var target = SaveTarget.Resolve(p, OutputFormat.Mp3, Run(false));
        Assert.NotNull(target);
        Assert.Null(target!.Folder);
        Assert.Null(target.File);
    }

    [Fact]
    public void One_folder_is_created_and_used()
    {
        var (p, _) = MemoryPreferences.Create();
        var folder = Path.Combine(Path.GetTempPath(), "os-test-" + Guid.NewGuid().ToString("N"), "Converted");
        p.SetSaveLocation(SaveLocation.Folder);
        p.SetSaveFolder(folder);
        Assert.Equal(folder, SaveTarget.Resolve(p, OutputFormat.Mp3, Run(false))!.Folder);
        Assert.True(Directory.Exists(folder));
        Directory.Delete(Path.GetDirectoryName(folder)!, true);
    }

    [Theory]
    [InlineData("a.pdf", OutputFormat.Jpg, false)]   // a picture per page
    [InlineData("a.png", OutputFormat.Jpg, true)]
    [InlineData("a.m4a", OutputFormat.Mp3, true)]
    [InlineData("a.zip", OutputFormat.Extract, false)]
    [InlineData("a.step", OutputFormat.Stl, true)]
    public void Knows_which_formats_give_one_file(string name, OutputFormat format, bool one) =>
        Assert.Equal(one, SaveTarget.OneFilePerSource(name, format));
}

public class ModelWheelTests
{
    /// <summary>Stands in for a service these tests don't look at.</summary>
    public class Nothing : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
            method!.ReturnType is { IsValueType: true } type && type != typeof(void) ? Activator.CreateInstance(type) : null;
    }

    public class Toasts : System.Reflection.DispatchProxy
    {
        public List<string> Shown { get; } = [];
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "Show") Shown.Add((string)args![0]!);
            return null;
        }
    }

    private static (ConversionWheelCatalog Catalog, Toasts Toasts) Catalog()
    {
        var toasts = System.Reflection.DispatchProxy.Create<IToastService, Toasts>();
        return (new ConversionWheelCatalog(MemoryPreferences.Create().Item1, System.Reflection.DispatchProxy.Create<IProgressService, Nothing>(), toasts,
            System.Reflection.DispatchProxy.Create<IShelfService, Nothing>()), (Toasts)(object)toasts);
    }

    [Fact]
    public async Task A_fusion_file_says_how_to_export_it()
    {
        var (catalog, toasts) = Catalog();
        string[] files = [@"C:\nonexistent\a.f3d"];
        var content = catalog.Convert(files);
        Assert.Equal(["help.convert", "convert.zip"], content.Entries.Select(e => e.Id));
        Assert.Equal("Export it from Fusion first", content.EmptyMessage);
        await content.Entries[0].Run(new WheelRun(files, default, false, null));
        Assert.Contains("File > Export > STEP or 3MF", Assert.Single(toasts.Shown));
        Assert.DoesNotContain(catalog.Convert([@"C:\nonexistent\a.stl"]).Entries, e => e.Id == "help.convert");
    }

    [Fact]
    public async Task A_model_converts_in_the_middle_of_a_drag()
    {
        OpenShelf.Convert.Models.ModelEngines.Register(EngineRegistry.Default);
        var (catalog, _) = Catalog();
        var folder = Directory.CreateTempSubdirectory("sd-test-").FullName;
        var source = Path.Combine(folder, "Part.obj");
        File.WriteAllText(source, "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 1\nf 1 3 2\nf 1 2 4\nf 2 3 4\nf 3 1 4\n");
        var entries = catalog.Carry([source]).Entries;
        Assert.Equal(["convert.stl", "convert.3mf", "convert.ply", "convert.zip"], entries.Select(e => e.Id));
        var job = entries[0].Carry!([source]);
        var file = Assert.Single(await job.Completion);
        Assert.Equal("Part.stl", Path.GetFileName(file));
        Assert.Equal(84 + 4 * 50, new FileInfo(file).Length);
        Directory.Delete(Path.GetDirectoryName(file)!, true);
        Directory.Delete(folder, true);
    }
}

public class UserDataTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sd-test-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private void Put(string folder, string text)
    {
        Directory.CreateDirectory(Path.Combine(_root, folder, "tools"));
        File.WriteAllText(Path.Combine(_root, folder, "tools", "a.txt"), text);
    }

    [Fact]
    public void Old_data_moves_to_the_new_name_once()
    {
        Put("OpenShelf", "old");
        Assert.True(UserData.BringAlong(_root));
        Assert.Equal("old", File.ReadAllText(Path.Combine(_root, "ShiftDrop", "tools", "a.txt")));
        Assert.False(Directory.Exists(Path.Combine(_root, "OpenShelf")));
        Assert.False(UserData.BringAlong(_root));
    }

    [Fact]
    public void Existing_new_data_is_never_replaced()
    {
        Put("OpenShelf", "old");
        Put("ShiftDrop", "new");
        Assert.False(UserData.BringAlong(_root));
        Assert.Equal("new", File.ReadAllText(Path.Combine(_root, "ShiftDrop", "tools", "a.txt")));
        Assert.True(Directory.Exists(Path.Combine(_root, "OpenShelf")));
    }
}

public class LanguageTests : IDisposable
{
    public void Dispose() => L.Language = "en";

    [Fact]
    public void English_is_untouched()
    {
        L.Language = "en";
        Assert.Equal("Convert", L.T("Convert"));
    }

    [Theory]
    [InlineData("Convert", "Převést")]
    [InlineData("Converted 3 files to MP3", "Převedeno na MP3, souborů: 3")]
    [InlineData("More · 2 of 3", "Další · 2 z 3")]
    [InlineData("Something nobody translated", "Something nobody translated")]
    [InlineData("STEP needs Mayo", "STEP potřebuje Mayo")]
    [InlineData("STEP needs Mayo. Install it in Settings → Extra Formats.", "STEP potřebuje Mayo. Nainstaluješ ho v Nastavení → Další formáty.")]
    [InlineData("STEP and IGES need Mayo", "STEP a IGES potřebují Mayo")]
    [InlineData("Export it from Fusion first", "Nejdřív exportuj z programu Fusion")]
    [InlineData("“a.glb” has no 3D surface to convert.", "V „a.glb“ není žádný 3D povrch k převedení.")]
    [InlineData("Pasted image", "Vložený obrázek")]
    [InlineData("Vložený obrázek 2026-12-18 175701.png saved", "Uloženo: Vložený obrázek 2026-12-18 175701.png")]
    [InlineData("Couldn't save the picture here", "Obrázek sem nejde uložit")]
    [InlineData("", "")]
    public void Czech_covers_fixed_and_filled_in_text(string english, string czech)
    {
        L.Language = "cs";
        Assert.Equal(czech, L.T(english));
    }

    [Theory]
    [InlineData("a.f3d", "Ve Fusion dej File > Export")]
    [InlineData("a.ipt", "Soubory z programu Inventor ShiftDrop neumí číst. Vyexportuj z něj")]
    [InlineData("a.step", "Nainstaluješ ho v Nastavení")]
    [InlineData("a.mkv", "Nainstaluješ ho v Nastavení")]
    public void Instructions_are_translated(string file, string czech)
    {
        L.Language = "cs";
        IReadOnlyList<string> paths = [@"C:\nonexistent\" + file];
        Assert.Contains(czech, L.T(MissingToolAdvice.Instructions(paths, ConversionCatalog.Formats(paths, ExternalTools.None), ExternalTools.None)!));
    }

    [Fact]
    public void Every_tool_description_is_translated()
    {
        L.Language = "cs";
        Assert.All(OpenShelf.Install.ToolSources.All, tool => Assert.NotEqual(tool.Description, L.T(tool.Description)));
    }

    [Fact]
    public void Unknown_languages_fall_back_to_english()
    {
        L.Language = "xx";
        Assert.Equal("en", L.Language);
    }
}

public class ModelRepairToolTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("sd-repair-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    /// <summary>A 10 mm cube as text STL; the last triangles can be left out.</summary>
    private string Cube(int skip)
    {
        string[] p = ["0 0 0", "10 0 0", "10 10 0", "0 10 0", "0 0 10", "10 0 10", "10 10 10", "0 10 10"];
        int[][] t = [[0, 2, 1], [0, 3, 2], [4, 5, 6], [4, 6, 7], [0, 1, 5], [0, 5, 4], [1, 2, 6], [1, 6, 5], [2, 3, 7], [2, 7, 6], [3, 0, 4], [3, 4, 7]];
        var path = Path.Combine(_folder, "Držák.stl");
        File.WriteAllText(path, "solid x\n" + string.Concat(t.SkipLast(skip).Select(f =>
            $"facet normal 0 0 0\nouter loop\nvertex {p[f[0]]}\nvertex {p[f[1]]}\nvertex {p[f[2]]}\nendloop\nendfacet\n")) + "endsolid x\n");
        return path;
    }

    [Fact]
    public void A_missing_triangle_is_closed_and_the_original_stays()
    {
        var source = Cube(skip: 1);
        var original = File.ReadAllBytes(source);
        var (path, before, after) = ModelRepairTool.Repair(source, _folder);
        Assert.Equal("Držák Repaired.stl", Path.GetFileName(path));
        Assert.Equal((3, 0), (before, after));
        Assert.Equal(84 + 12 * 50, new FileInfo(path).Length);
        Assert.Equal(original, File.ReadAllBytes(source));
    }

    [Fact]
    public void A_big_opening_is_reported_rather_than_hidden()
    {
        var (_, _, after) = ModelRepairTool.Repair(Cube(skip: 2), _folder);
        Assert.Equal(4, after);
        Assert.Contains("4 bad edges remain", ModelRepairTool.Describe(4, after));
    }

    [Fact]
    public void A_sound_model_says_so() => Assert.Equal((0, 0), ModelRepairTool.Repair(Cube(skip: 0), _folder) is var r ? (r.Before, r.After) : default);
}
