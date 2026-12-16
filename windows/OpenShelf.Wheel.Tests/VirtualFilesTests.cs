using System.Text;
using OpenShelf.Core;
using OpenShelf.Wheel;

namespace OpenShelf.Wheel.Tests;

public sealed class VirtualFilesTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
    private readonly string _folder = Directory.CreateTempSubdirectory("sd-virtual-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private static byte[] Descriptor(params (string Name, bool Folder, long? Size)[] items)
    {
        var bytes = new byte[4 + items.Length * 592];
        BitConverter.TryWriteBytes(bytes, items.Length);
        for (var i = 0; i < items.Length; i++)
        {
            var at = bytes.AsSpan(4 + i * 592, 592);
            BitConverter.TryWriteBytes(at, (items[i].Folder ? 4u : 0) | (items[i].Size is null ? 0 : 0x40u));
            if (items[i].Folder) BitConverter.TryWriteBytes(at[36..], 0x10u);
            BitConverter.TryWriteBytes(at[64..], (uint)((items[i].Size ?? 0) >> 32));
            BitConverter.TryWriteBytes(at[68..], (uint)(items[i].Size ?? 0));
            Encoding.Unicode.GetBytes(items[i].Name, at[72..]);
        }
        return bytes;
    }

    private string[] Save(params (string Name, bool Folder, long? Size)[] items) =>
        VirtualFiles.SaveAll(VirtualFiles.Parse(Descriptor(items)), _folder, _ => Png);

    [Fact]
    public void ReadsNamesSizesAndFolders()
    {
        var entries = VirtualFiles.Parse(Descriptor(("kód.png", false, 5_000_000_000), ("Fotky", true, null)));
        Assert.Equal(new VirtualFiles.Entry("kód.png", false, 5_000_000_000), entries[0]);
        Assert.Equal(new VirtualFiles.Entry("Fotky", true, null), entries[1]);
    }

    [Fact]
    public void AShortOrLyingListIsNotReadPastItsEnd()
    {
        Assert.Empty(VirtualFiles.Parse([1, 0]));
        var bytes = Descriptor(("a.png", false, 1));
        BitConverter.TryWriteBytes(bytes, 999);
        Assert.Single(VirtualFiles.Parse(bytes));
    }

    [Fact]
    public void SavesAPictureAndGivesANamelessOneItsExtension()
    {
        Assert.Equal(Path.Combine(_folder, "BLADE-QR.png"), Assert.Single(Save(("BLADE-QR.png", false, 7))));
        Assert.Equal(Path.Combine(_folder, "image.png"), Assert.Single(Save(("image", false, 7))));
    }

    [Fact]
    public void FoldersKeepTheirShape()
    {
        var top = Save(("Fotky", true, null), (@"Fotky\a.png", false, 7), (@"Fotky\b.png", false, 7));
        Assert.Equal(Path.Combine(_folder, "Fotky"), Assert.Single(top));
        Assert.Equal(2, Directory.GetFiles(top[0]).Length);
    }

    [Theory]
    [InlineData(@"..\..\evil.png")]
    [InlineData(@"C:\Windows\evil.png")]
    [InlineData(@"\\server\share\evil.png")]
    [InlineData("a/../../evil.png")]
    [InlineData("evil.png:stream")]
    public void ANameCannotLeadOutsideTheFolder(string name)
    {
        foreach (var path in Save((name, false, 7)))
            Assert.StartsWith(_folder + Path.DirectorySeparatorChar, Path.GetFullPath(path));
        Assert.All(Directory.GetFiles(_folder, "*", SearchOption.AllDirectories), f => Assert.Contains("evil", f));
    }

    [Theory]
    [InlineData("NUL.png", "_NUL.png")]
    [InlineData("com1", "_com1")]
    [InlineData("a?b.png", "a_b.png")]
    public void ReservedNamesAreChanged(string name, string expected) => Assert.Equal(expected, Assert.Single(VirtualFiles.SafeParts(name)));

    [Fact]
    public void ResultsOfAWorkingCopyGoToDownloads()
    {
        var copy = Path.Combine(BorrowedFiles.Root, "abc", "x.png");
        Assert.True(BorrowedFiles.Contains(copy));
        Assert.Equal(BorrowedFiles.Downloads, OutputNaming.FolderFor(copy));
        Assert.Equal(_folder, OutputNaming.FolderFor(Path.Combine(_folder, "x.png")));
        Assert.False(BorrowedFiles.Contains(BorrowedFiles.Root + "Other" + Path.DirectorySeparatorChar + "x.png"));
    }
}
