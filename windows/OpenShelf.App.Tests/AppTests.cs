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
    public void Knows_which_formats_give_one_file(string name, OutputFormat format, bool one) =>
        Assert.Equal(one, SaveTarget.OneFilePerSource(name, format));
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
    [InlineData("", "")]
    public void Czech_covers_fixed_and_filled_in_text(string english, string czech)
    {
        L.Language = "cs";
        Assert.Equal(czech, L.T(english));
    }

    [Fact]
    public void Unknown_languages_fall_back_to_english()
    {
        L.Language = "xx";
        Assert.Equal("en", L.Language);
    }
}
