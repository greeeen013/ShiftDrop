using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using OpenShelf.Core;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OpenShelf.Wheel;

/// <summary>
/// Takes files out of a drag that has no files on the disk behind it: a picture from a web page, a mail attachment, something inside
/// a ZIP shown by Explorer. Such a drag carries a list of names (FileGroupDescriptorW) and the bytes (FileContents).
/// </summary>
internal static class VirtualFiles
{
    private const string Descriptor = "FileGroupDescriptorW", Contents = "FileContents";
    private const int EntrySize = 592, MaxFiles = 500;
    private const long MaxBytes = 512L * 1024 * 1024;

    /// <param name="Name">May hold a folder: "Photos\a.jpg".</param>
    /// <param name="Size">Null when the source doesn't say.</param>
    internal readonly record struct Entry(string Name, bool IsFolder, long? Size);

    /// <summary>Saves what the drag carries as working copies. Null when it carries nothing usable.</summary>
    public static string[]? Save(System.Windows.IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(Descriptor) && data.GetData(Descriptor) is MemoryStream list && data is ComData com)
            {
                var entries = Parse(list.ToArray());
                if (entries.Sum(e => e.Size ?? 0) > MaxBytes) { Log.Write("virtual files: too big"); return null; }
                var folder = BorrowedFiles.NewFolder();
                var saved = SaveAll(entries, folder, i => Read(com, i, entries[i].Size));
                if (saved.Length > 0) return saved;
            }
            // Some apps drag only the pixels.
            if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
            {
                var path = Path.Combine(BorrowedFiles.NewFolder(), "Image.png");
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(path);
                encoder.Save(file);
                return [path];
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException or ExternalException or NotSupportedException or ArgumentException or OutOfMemoryException)
        {
            Log.Error("virtual files", e);
        }
        return null;
    }

    /// <summary>FILEGROUPDESCRIPTORW: a count, then one 592-byte FILEDESCRIPTORW per item.</summary>
    internal static List<Entry> Parse(byte[] bytes)
    {
        var entries = new List<Entry>();
        if (bytes.Length < 4) return entries;
        var count = Math.Min(BitConverter.ToUInt32(bytes), MaxFiles);
        for (var i = 0; i < count && 4 + (i + 1) * EntrySize <= bytes.Length; i++)
        {
            var at = bytes.AsSpan(4 + i * EntrySize, EntrySize);
            var flags = BitConverter.ToUInt32(at);
            var isFolder = (flags & 0x4) != 0 && (BitConverter.ToUInt32(at[36..]) & 0x10) != 0;
            long? size = (flags & 0x40) != 0 ? (long)BitConverter.ToUInt32(at[64..]) << 32 | BitConverter.ToUInt32(at[68..]) : null;
            var name = Encoding.Unicode.GetString(at[72..]);
            var end = name.IndexOf('\0');
            entries.Add(new Entry(end >= 0 ? name[..end] : name, isFolder, size));
        }
        return entries;
    }

    /// <summary>Writes the items under <paramref name="folder"/> and returns the outermost files and folders.</summary>
    internal static string[] SaveAll(IReadOnlyList<Entry> entries, string folder, Func<int, byte[]?> read)
    {
        var top = new List<string>();
        for (var i = 0; i < entries.Count; i++)
        {
            var parts = SafeParts(entries[i].Name);
            if (parts.Length == 0) continue;
            var path = Path.Combine([folder, .. parts]);
            if (entries[i].IsFolder) Directory.CreateDirectory(path);
            else
            {
                if (read(i) is not { } content) continue;
                if (Path.GetExtension(path).Length == 0) path += ImageExtension(content);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (parts.Length == 1 && File.Exists(path)) path = OutputNaming.UniquePath(folder, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path).TrimStart('.'));
                File.WriteAllBytes(path, content);
                MarkAsDownloaded(path, content);
            }
            var outer = parts.Length == 1 ? path : Path.Combine(folder, parts[0]);
            if (!top.Contains(outer, StringComparer.OrdinalIgnoreCase)) top.Add(outer);
        }
        return [.. top];
    }

    /// <summary>The name comes from a web page or a mail: it must not lead outside the folder or hit a device name.</summary>
    internal static string[] SafeParts(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        return name.Split('\\', '/')
            .Select(part => new string(part.Select(c => bad.Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ').TrimStart(' '))
            .Where(part => part.Length > 0)
            .Select(part => IsDevice(part) ? "_" + part : part)
            .Select(part => part.Length <= 120 ? part : OutputNaming.Truncated(Path.GetFileNameWithoutExtension(part), 100) + Short(Path.GetExtension(part)))
            .ToArray();

        static string Short(string extension) => extension.Length <= 12 ? extension : "";
        static bool IsDevice(string part)
        {
            var stem = part.Split('.')[0].ToUpperInvariant();
            return stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
        }
    }

    internal static string ImageExtension(byte[] content) => content switch
    {
        [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => ".png",
        [0xFF, 0xD8, 0xFF, ..] => ".jpg",
        [(byte)'G', (byte)'I', (byte)'F', (byte)'8', ..] => ".gif",
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => ".webp",
        _ => "",
    };

    /// <summary>Keeps Windows' "this came from the internet" warning for anything that isn't a picture, as a browser download would.</summary>
    private static void MarkAsDownloaded(string path, byte[] content)
    {
        if (ImageExtension(content).Length > 0) return;
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }   // not NTFS
    }

    private static byte[]? Read(ComData data, int index, long? size)
    {
        var format = new FORMATETC
        {
            cfFormat = (short)DataFormats.GetDataFormat(Contents).Id, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = index,
            tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL,
        };
        data.GetData(ref format, out var medium);
        try
        {
            switch (medium.tymed)
            {
                case TYMED.TYMED_HGLOBAL:
                {
                    var from = GlobalLock(medium.unionmember);
                    if (from == 0) return null;
                    try
                    {
                        // The block can be larger than the file.
                        var length = (long)GlobalSize(medium.unionmember);
                        if (size is > 0 && size < length) length = size.Value;
                        if (length > MaxBytes) return null;
                        var bytes = new byte[length];
                        Marshal.Copy(from, bytes, 0, bytes.Length);
                        return bytes;
                    }
                    finally { GlobalUnlock(medium.unionmember); }
                }
                case TYMED.TYMED_ISTREAM:
                {
                    var stream = (IStream)Marshal.GetObjectForIUnknown(medium.unionmember);
                    using var all = new MemoryStream();
                    var buffer = new byte[81920];
                    var got = Marshal.AllocCoTaskMem(sizeof(int));
                    try
                    {
                        while (true)
                        {
                            stream.Read(buffer, buffer.Length, got);
                            var n = Marshal.ReadInt32(got);
                            if (n <= 0) break;
                            all.Write(buffer, 0, n);
                            if (all.Length > MaxBytes) return null;
                        }
                    }
                    finally { Marshal.FreeCoTaskMem(got); Marshal.ReleaseComObject(stream); }
                    return all.ToArray();
                }
                default: return null;
            }
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint memory);
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
}
