namespace OpenShelf.Convert.Models;

/// <summary>Cancellation and progress while a model is read.</summary>
internal sealed class ReadContext(IProgress<double>? progress, CancellationToken cancellationToken)
{
    private int _ticks;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    public FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);

    /// <summary>Called for every line or item; does something now and then.</summary>
    public void Tick(Stream stream)
    {
        if ((++_ticks & 0xFFFF) == 0) Report(stream);
    }

    public void Tick()
    {
        if ((++_ticks & 0xFFFF) == 0) CancellationToken.ThrowIfCancellationRequested();
    }

    public void Report(Stream stream)
    {
        CancellationToken.ThrowIfCancellationRequested();
        if (stream.Length > 0) progress?.Report((double)stream.Position / stream.Length);
    }
}

/// <summary>Cancellation and progress while a model is written.</summary>
internal sealed class WriteContext(long triangles, IProgress<double>? progress, CancellationToken cancellationToken)
{
    private long _done;

    public void Advance(int count)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _done += count;
        progress?.Report(Math.Min(1, (double)_done / Math.Max(1, triangles)));
    }
}

/// <summary>Reads and writes mesh files by their extension. What is read is in millimetres with Z up.</summary>
public static class ModelFiles
{
    /// <summary>The objects in the file, untouched. Throws <see cref="ConversionException"/> with a message for people.</summary>
    /// <param name="name">What to call the file in messages, when it stands in for another one.</param>
    public static IReadOnlyList<Mesh> Read(string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default, string? name = null)
    {
        name ??= Path.GetFileName(path);
        var context = new ReadContext(progress, cancellationToken);
        List<Mesh> meshes;
        try
        {
            if (new FileInfo(path) is { Exists: true, Length: 0 }) throw ConversionException.Failed($"“{name}” is empty.");
            meshes = FileKinds.ExtensionOf(path) switch
            {
                "stl" => StlFormat.Read(path, context),
                "obj" => ObjFormat.Read(path, context),
                "ply" => PlyFormat.Read(path, context),
                "off" => OffFormat.Read(path, context),
                "3mf" => ThreeMfReader.Read(path, context),
                "amf" => AmfReader.Read(path, context),
                "glb" or "gltf" => GltfReader.Read(path, context),
                var other => throw ConversionException.Unsupported(other.ToUpperInvariant()),
            };
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or System.Xml.XmlException or System.Text.Json.JsonException
            or FormatException or OverflowException or ArgumentException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            throw ConversionException.Failed($"“{name}” is damaged or in a format ShiftDrop can’t read.");
        }
        meshes.RemoveAll(mesh => mesh.TriangleCount == 0);
        return meshes.Count > 0 ? meshes : throw Empty(name);
    }

    internal static ConversionException Empty(string name) => ConversionException.Failed($"“{name}” has no 3D surface to convert.");

    public static void Write(string path, OutputFormat format, IReadOnlyList<Mesh> meshes, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var context = new WriteContext(meshes.Sum(mesh => (long)mesh.TriangleCount), progress, cancellationToken);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        switch (format)
        {
            case OutputFormat.Stl: StlFormat.Write(stream, meshes, context); break;
            case OutputFormat.ThreeMf: ThreeMfWriter.Write(stream, meshes, context); break;
            case OutputFormat.Obj: ObjFormat.Write(stream, meshes, context); break;
            case OutputFormat.Ply: PlyFormat.Write(stream, meshes, context); break;
            default: throw ConversionException.Unsupported($"3D models to {format.Title()}");
        }
    }
}
