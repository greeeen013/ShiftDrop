using System.Buffers.Binary;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenShelf.Core;

namespace OpenShelf.Wheel.Tests;

public class PasteRulesTests
{
    [Theory]
    [InlineData(0x56, Modifiers.Control, true)]
    [InlineData(0x56, Modifiers.Control | Modifiers.Shift, false)]
    [InlineData(0x56, Modifiers.Control | Modifiers.Alt, false)]   // AltGr
    [InlineData(0x56, Modifiers.Control | Modifiers.Win, false)]
    [InlineData(0x56, Modifiers.None, false)]
    [InlineData(0x43, Modifiers.Control, false)]                   // Ctrl+C
    public void OnlyCtrlVPastes(int key, Modifiers held, bool expected) => Assert.Equal(expected, PasteRules.IsPasteChord(key, held));

    [Theory]
    [InlineData("CabinetWClass", true)]
    [InlineData("Progman", true)]
    [InlineData("WorkerW", true)]
    [InlineData("#32770", false)]            // a file dialog
    [InlineData("Notepad", false)]
    [InlineData("", false)]
    public void ExplorerWindowsAndTheDesktop(string windowClass, bool expected) => Assert.Equal(expected, PasteRules.IsExplorerWindow(windowClass));

    [Theory]
    [InlineData("DirectUIHWND", "SHELLDLL_DefView", true)]         // a folder's file list
    [InlineData("SysListView32", "SHELLDLL_DefView", true)]        // the desktop
    [InlineData("Edit", "DirectUIHWND", false)]                    // renaming a file
    [InlineData("Edit", "ComboBox", false)]                        // address bar
    [InlineData("SysTreeView32", "NamespaceTreeControl", false)]   // navigation pane
    [InlineData("DirectUIHWND", "DUIViewWndClassName", false)]
    [InlineData("", "", false)]
    public void OnlyTheFileListTakesThePicture(string focus, string parent, bool expected) => Assert.Equal(expected, PasteRules.IsFolderView(focus, parent));

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, false)]    // Explorer pastes files itself
    [InlineData(true, false, true, false)]    // cells copied in Excel
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, false)]
    public void OnlyABarePictureIsSaved(bool image, bool files, bool text, bool expected) =>
        Assert.Equal(expected, PasteRules.ShouldSave(new ClipboardOffer(image, files, text)));

    [Fact]
    public void NamedLikeAWindowsScreenshot() =>
        Assert.Equal("Pasted image 2026-12-18 175701", PasteRules.BaseName(new DateTime(2026, 12, 18, 17, 57, 1)));
}

public sealed class PastedImageSaveTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("sd-paste-").FullName;
    private static readonly DateTime Now = new(2026, 12, 18, 17, 57, 1);

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void WritesTheBytesUnderANewName()
    {
        var path = ImagePasteService.Save(_folder, [1, 2, 3], Now);
        Assert.Equal(Path.Combine(_folder, "Pasted image 2026-12-18 175701.png"), path);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
    }

    [Fact]
    public void NeverReplacesAFile()
    {
        var first = ImagePasteService.Save(_folder, [1], Now);
        var second = ImagePasteService.Save(_folder, [2], Now);
        Assert.Equal(Path.Combine(_folder, "Pasted image 2026-12-18 175701 2.png"), second);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(first));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(second));
    }
}

public class ClipboardImageTests
{
    /// <summary>A packed bottom-up DIB, as the clipboard holds one. <paramref name="rows"/> are listed top row first.</summary>
    private static byte[] Dib(int bitCount, byte[][] rows, int width)
    {
        var bytesPerPixel = bitCount / 8;
        var stride = (width * bytesPerPixel + 3) & ~3;
        var dib = new byte[40 + stride * rows.Length];
        BinaryPrimitives.WriteInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), width);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), rows.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), (ushort)bitCount);
        for (var y = 0; y < rows.Length; y++) rows[rows.Length - 1 - y].CopyTo(dib, 40 + y * stride);
        return dib;
    }

    private static (BitmapSource Image, byte[] Bgra) Decode(byte[] png)
    {
        Assert.True(ClipboardImage.IsPng(png));
        var frame = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[frame.PixelWidth * frame.PixelHeight * 4];
        bgra.CopyPixels(pixels, frame.PixelWidth * 4, 0);
        return (frame, pixels);
    }

    [Fact]
    public void ScreenshotsWithAnEmptyAlphaByteComeOutOpaque()
    {
        // Two rows of two BGRA pixels, alpha 0 as Print Screen leaves it.
        var png = ClipboardImage.DibToPng(Dib(32, [[255, 0, 0, 0, 0, 255, 0, 0], [0, 0, 255, 0, 255, 255, 255, 0]], 2));
        var (image, pixels) = Decode(png!);
        Assert.Equal((2, 2), (image.PixelWidth, image.PixelHeight));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, pixels[0..4]);       // top left: blue
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels[8..12]);      // bottom left: red
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, pixels[12..16]);
    }

    [Fact]
    public void RowsWithPaddingAreReadRight()
    {
        // 24 bits, three pixels wide: each row is padded from 9 to 12 bytes.
        var png = ClipboardImage.DibToPng(Dib(24, [[0, 0, 255, 0, 255, 0, 255, 0, 0], [0, 0, 0, 128, 128, 128, 255, 255, 255]], 3));
        var (image, pixels) = Decode(png!);
        Assert.Equal((3, 2), (image.PixelWidth, image.PixelHeight));
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels[0..4]);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, pixels[8..12]);
        Assert.Equal(new byte[] { 128, 128, 128, 255 }, pixels[16..20]);
    }

    [Fact]
    public void RealTransparencyIsKept()
    {
        var pixels = new byte[] { 0, 0, 255, 128, 0, 255, 0, 255 };
        var source = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 8);
        Assert.Same(source, ClipboardImage.OpaqueIfAlphaIsEmpty(source));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(39)]
    public void TooShortIsNoPicture(int length) => Assert.Null(ClipboardImage.DibToPng(new byte[length]));

    [Fact]
    public void ADamagedHeaderIsNoPicture()
    {
        var dib = new byte[64];
        BinaryPrimitives.WriteInt32LittleEndian(dib, 4000);
        Assert.Null(ClipboardImage.DibToPng(dib));
    }
}
