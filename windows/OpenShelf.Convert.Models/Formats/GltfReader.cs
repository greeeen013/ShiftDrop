using System.Buffers.Binary;
using System.Text.Json;

namespace OpenShelf.Convert.Models;

/// <summary>glTF and GLB: metres with Y up, turned here into millimetres with Z up. Shape only: materials, skins and animation are left out.</summary>
internal sealed class GltfReader
{
    private const int MaxDepth = 256;

    private readonly JsonElement _root;
    private readonly string _path;
    private readonly byte[]? _binary;
    private readonly ReadContext _context;
    private readonly Dictionary<int, byte[]> _buffers = [];
    private readonly Dictionary<string, List<JsonElement>> _lists = [];
    private readonly HashSet<int> _visited = [];
    private readonly List<Mesh> _meshes = [];

    private GltfReader(JsonElement root, byte[]? binary, string path, ReadContext context)
    {
        _root = root;
        _binary = binary;
        _path = path;
        _context = context;
    }

    public static List<Mesh> Read(string path, ReadContext context)
    {
        var bytes = File.ReadAllBytes(path);
        byte[]? binary = null;
        ReadOnlyMemory<byte> json = bytes;
        if (bytes.AsSpan().StartsWith("glTF"u8))
        {
            json = default;
            for (var at = 12; at + 8 <= bytes.Length;)
            {
                var length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at)));
                var type = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4));
                at += 8;
                if (length > bytes.Length - at) throw new InvalidDataException("The GLB ends early.");
                if (type == 0x4E4F534A) json = bytes.AsMemory(at, length);                      // "JSON"
                else if (type == 0x004E4942) binary ??= bytes.AsSpan(at, length).ToArray();     // "BIN"
                at += length;
            }
        }
        else if (bytes.AsSpan().StartsWith("﻿"u8)) json = json[3..];
        using var document = JsonDocument.Parse(json);
        var reader = new GltfReader(document.RootElement, binary, path, context);
        reader.ReadScene();
        return reader._meshes;
    }

    private void ReadScene()
    {
        if (_root.TryGetProperty("extensionsRequired", out var required)
            && required.EnumerateArray().Any(e => e.GetString() is "KHR_draco_mesh_compression" or "EXT_meshopt_compression" or "KHR_meshopt_compression"))
            throw ConversionException.Failed($"“{Path.GetFileName(_path)}” is compressed in a way ShiftDrop can’t read. Save it without Draco or Meshopt compression.");

        // Y up becomes Z up by a quarter turn about X; metres become millimetres.
        var toPrint = new Affine(new Vec3(1000, 0, 0), new Vec3(0, 0, 1000), new Vec3(0, -1000, 0), default);
        var nodes = List("nodes");
        IEnumerable<int> roots;
        if (List("scenes") is { Count: > 0 } scenes)
        {
            roots = scenes[Integer(_root, "scene", 0)].TryGetProperty("nodes", out var of) ? of.EnumerateArray().Select(n => n.GetInt32()) : [];
        }
        else
        {
            var children = nodes.SelectMany(Children).ToHashSet();
            roots = Enumerable.Range(0, nodes.Count).Where(i => !children.Contains(i));
        }
        foreach (var node in roots) Visit(nodes, node, toPrint, 0);
        // A file of meshes nobody placed.
        if (nodes.Count == 0)
            foreach (var mesh in List("meshes")) AddMesh(mesh, toPrint, null);
    }

    private static IEnumerable<int> Children(JsonElement node) =>
        node.TryGetProperty("children", out var children) ? children.EnumerateArray().Select(c => c.GetInt32()) : [];

    private void Visit(List<JsonElement> nodes, int index, Affine outer, int depth)
    {
        if (depth > MaxDepth || !_visited.Add(index)) throw new InvalidDataException("glTF nodes contain each other.");
        var node = nodes[index];
        var placed = Placement(node).Then(outer);
        if (node.TryGetProperty("mesh", out var mesh)) AddMesh(List("meshes")[mesh.GetInt32()], placed, Text(node, "name"));
        foreach (var child in Children(node)) Visit(nodes, child, placed, depth + 1);
    }

    private static Affine Placement(JsonElement node)
    {
        if (Numbers(node, "matrix") is { Length: 16 } m)
            return new Affine(new Vec3(m[0], m[1], m[2]), new Vec3(m[4], m[5], m[6]), new Vec3(m[8], m[9], m[10]), new Vec3(m[12], m[13], m[14]));
        var t = Numbers(node, "translation") ?? [0, 0, 0];
        var r = Numbers(node, "rotation") ?? [0, 0, 0, 1];
        var s = Numbers(node, "scale") ?? [1, 1, 1];
        double x = r[0], y = r[1], z = r[2], w = r[3];
        return new Affine(
            new Vec3(1 - 2 * (y * y + z * z), 2 * (x * y + z * w), 2 * (x * z - y * w)) * s[0],
            new Vec3(2 * (x * y - z * w), 1 - 2 * (x * x + z * z), 2 * (y * z + x * w)) * s[1],
            new Vec3(2 * (x * z + y * w), 2 * (y * z - x * w), 1 - 2 * (x * x + y * y)) * s[2],
            new Vec3(t[0], t[1], t[2]));
    }

    /// <summary>A mesh's pieces (one per material) together are one object.</summary>
    private void AddMesh(JsonElement source, Affine placed, string? name)
    {
        var mesh = new Mesh(name ?? Text(source, "name"));
        foreach (var piece in source.GetProperty("primitives").EnumerateArray())
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            var mode = Integer(piece, "mode", 4);
            // Modes below 4 are points and lines.
            if (mode is < 4 or > 6 || !piece.GetProperty("attributes").TryGetProperty("POSITION", out var position)) continue;
            var first = mesh.Vertices.Count;
            var positions = Accessor(position.GetInt32(), 3, out var count);
            for (var i = 0; i < count; i++) mesh.Vertices.Add(new Vec3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]));
            var corners = piece.TryGetProperty("indices", out var indices) ? Accessor(indices.GetInt32(), 1, out _) : null;
            var length = corners?.Length ?? count;
            int Corner(int i)
            {
                var index = corners is null ? i : corners[i];
                return index >= 0 && index < count ? first + (int)index : throw new InvalidDataException("A triangle uses a point that isn’t there.");
            }
            if (mode == 4) for (var i = 0; i + 2 < length; i += 3) mesh.AddTriangle(Corner(i), Corner(i + 1), Corner(i + 2));
            else if (mode == 5) for (var i = 0; i + 2 < length; i++) mesh.AddTriangle(Corner(i), Corner(i + 1 + i % 2), Corner(i + 2 - i % 2));
            else for (var i = 1; i + 1 < length; i++) mesh.AddTriangle(Corner(0), Corner(i), Corner(i + 1));
        }
        if (mesh.TriangleCount > 0) _meshes.Add(mesh.Transformed(placed));
    }

    /// <summary>The numbers of an accessor, <paramref name="width"/> per entry.</summary>
    private double[] Accessor(int index, int width, out int count)
    {
        var accessor = List("accessors")[index];
        count = accessor.GetProperty("count").GetInt32();
        if (accessor.GetProperty("type").GetString() != (width == 3 ? "VEC3" : "SCALAR")) throw new InvalidDataException("Unexpected glTF data.");
        var type = accessor.GetProperty("componentType").GetInt32();
        var normalized = accessor.TryGetProperty("normalized", out var flag) && flag.GetBoolean();
        var result = new double[checked(count * width)];
        if (accessor.TryGetProperty("bufferView", out var view))
            Fill(result, view.GetInt32(), Integer(accessor, "byteOffset", 0), count, width, type, normalized);
        if (accessor.TryGetProperty("sparse", out var sparse))
        {
            var changes = sparse.GetProperty("count").GetInt32();
            JsonElement where = sparse.GetProperty("indices"), what = sparse.GetProperty("values");
            var at = new double[changes];
            Fill(at, where.GetProperty("bufferView").GetInt32(), Integer(where, "byteOffset", 0), changes, 1, where.GetProperty("componentType").GetInt32(), false);
            var values = new double[checked(changes * width)];
            Fill(values, what.GetProperty("bufferView").GetInt32(), Integer(what, "byteOffset", 0), changes, width, type, normalized);
            for (var i = 0; i < changes; i++) Array.Copy(values, i * width, result, checked((int)at[i] * width), width);
        }
        return result;
    }

    private void Fill(double[] target, int viewIndex, int offset, int count, int width, int type, bool normalized)
    {
        var view = List("bufferViews")[viewIndex];
        var size = type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new InvalidDataException("Unknown glTF number type.") };
        var stride = Integer(view, "byteStride", size * width);
        var data = Buffer(view.GetProperty("buffer").GetInt32()).AsSpan(Integer(view, "byteOffset", 0), view.GetProperty("byteLength").GetInt32())[offset..];
        for (var i = 0; i < count; i++)
            for (var c = 0; c < width; c++)
            {
                var at = data[checked(i * stride + c * size)..];
                target[i * width + c] = type switch
                {
                    5120 => normalized ? Math.Max((sbyte)at[0] / 127.0, -1) : (sbyte)at[0],
                    5121 => normalized ? at[0] / 255.0 : at[0],
                    5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(at) / 32767.0, -1) : BinaryPrimitives.ReadInt16LittleEndian(at),
                    5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(at) / 65535.0 : BinaryPrimitives.ReadUInt16LittleEndian(at),
                    5125 => BinaryPrimitives.ReadUInt32LittleEndian(at),
                    _ => BinaryPrimitives.ReadSingleLittleEndian(at),
                };
            }
    }

    private byte[] Buffer(int index)
    {
        if (_buffers.TryGetValue(index, out var known)) return known;
        if (Text(List("buffers")[index], "uri") is not { } uri) return _buffers[index] = _binary ?? throw new InvalidDataException("The glTF has no data.");
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return _buffers[index] = System.Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
        // A plain file beside the model; never a web address or a place elsewhere on the disk.
        var name = Uri.UnescapeDataString(uri).Replace('/', Path.DirectorySeparatorChar);
        var folder = Path.GetDirectoryName(Path.GetFullPath(_path))!;
        var file = name.Contains(':') || Path.IsPathRooted(name) ? null : Path.GetFullPath(Path.Combine(folder, name));
        if (file is null || !file.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
            throw ConversionException.Failed($"“{Path.GetFileName(_path)}” needs the file “{Path.GetFileName(name)}”, which isn’t next to it.");
        return _buffers[index] = File.ReadAllBytes(file);
    }

    private List<JsonElement> List(string name) =>
        _lists.TryGetValue(name, out var list) ? list : _lists[name] = _root.TryGetProperty(name, out var found) ? [.. found.EnumerateArray()] : [];

    private static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) ? value.GetString() : null;
    private static int Integer(JsonElement element, string name, int otherwise) => element.TryGetProperty(name, out var value) ? value.GetInt32() : otherwise;
    private static double[]? Numbers(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.EnumerateArray().Select(v => v.GetDouble()).ToArray() : null;
}
