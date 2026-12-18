using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenShelf.Wheel;

/// <summary>The picture on the clipboard as PNG bytes. Read on the UI (STA) thread.</summary>
internal static class ClipboardImage
{
    private static readonly byte[] PngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// Browsers, Snipping Tool and Office put a PNG on the clipboard as well as a bitmap; it keeps transparency and is saved as it is.
    /// Otherwise the bitmap (Print Screen, Paint) is turned into a PNG. Null when there is no readable picture.
    /// </summary>
    public static byte[]? ReadPng()
    {
        var data = WithRetry(Clipboard.GetDataObject);
        if (data is null) return null;

        foreach (var format in new[] { "PNG", "image/png" })
            if (TryGet(data, format) is { } value && Bytes(value) is { } png && IsPng(png)) return png;

        if (TryGet(data, DataFormats.Dib) is { } dib && Bytes(dib) is { } dibBytes && DibToPng(dibBytes) is { } converted) return converted;

        return WithRetry(Clipboard.GetImage) is { } image ? Encode(image) : null;
    }

    public static bool IsPng(ReadOnlySpan<byte> bytes) => bytes.StartsWith(PngSignature);

    /// <summary>
    /// A packed DIB (CF_DIB: BITMAPINFOHEADER, masks, palette, pixels) as a PNG. Bitmaps that leave the alpha byte at 0, as most
    /// screenshots do, would come out fully transparent, so they are read as opaque instead.
    /// </summary>
    internal static byte[]? DibToPng(byte[] dib)
    {
        if (dib.Length < 40) return null;
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib);
        if (headerSize < 40 || headerSize > dib.Length) return null;
        var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14));
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(16));
        var colorsUsed = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(32));
        const uint BI_BITFIELDS = 3, BI_ALPHABITFIELDS = 6;
        var masks = headerSize == 40 ? compression switch { BI_BITFIELDS => 12, BI_ALPHABITFIELDS => 16, _ => 0 } : 0;
        var palette = colorsUsed != 0 ? colorsUsed : bitCount <= 8 ? 1u << bitCount : 0;
        var pixelOffset = 14 + headerSize + masks + palette * 4;
        if (pixelOffset > 14 + (long)dib.Length) return null;

        // A .bmp file is the DIB behind a 14-byte file header.
        var file = new byte[14 + dib.Length];
        file[0] = (byte)'B'; file[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), (int)pixelOffset);
        dib.CopyTo(file, 14);

        try
        {
            using var stream = new MemoryStream(file);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            return Encode(OpaqueIfAlphaIsEmpty(frame));
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or COMException or OverflowException)
        {
            Log.Write($"paste: clipboard bitmap unreadable: {e.Message}");
            return null;
        }
    }

    internal static BitmapSource OpaqueIfAlphaIsEmpty(BitmapSource source)
    {
        if (source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Pbgra32) return source;
        var stride = source.PixelWidth * 4;
        var pixels = new byte[stride * source.PixelHeight];
        source.CopyPixels(pixels, stride, 0);
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 0) return source;
        return BitmapSource.Create(source.PixelWidth, source.PixelHeight, source.DpiX, source.DpiY, PixelFormats.Bgr32, null, pixels, stride);
    }

    internal static byte[] Encode(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static object? TryGet(IDataObject data, string format)
    {
        try { return data.GetDataPresent(format) ? data.GetData(format) : null; }
        catch (Exception e) when (e is COMException or OutOfMemoryException or ExternalException)
        {
            Log.Write($"paste: clipboard format {format} unreadable: {e.Message}");
            return null;
        }
    }

    private static byte[]? Bytes(object value) => value switch
    {
        byte[] bytes => bytes,
        MemoryStream memory => memory.ToArray(),
        Stream stream => ReadAll(stream),
        _ => null,
    };

    private static byte[] ReadAll(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>Another app may have the clipboard open for a moment.</summary>
    private static T? WithRetry<T>(Func<T?> read) where T : class
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return read(); }
            catch (COMException) when (attempt < 4) { Thread.Sleep(40); }
            catch (COMException e) { Log.Write($"paste: clipboard busy: {e.Message}"); return null; }
        }
    }
}
