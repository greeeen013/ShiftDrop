using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace OpenShelf.Convert.Models;

/// <summary>PLY (Stanford), text and both binary kinds. Only positions and faces are read; colours are left out.</summary>
internal static class PlyFormat
{
    private enum Encoding { Text, LittleEndian, BigEndian }
    private enum Scalar { Int8, UInt8, Int16, UInt16, Int32, UInt32, Float32, Float64 }
    private sealed record Property(string Name, Scalar Type, Scalar? CountType);
    private sealed record Element(string Name, int Count, List<Property> Properties);

    public static List<Mesh> Read(string path, ReadContext context)
    {
        using var stream = context.Open(path);
        var reader = new LineReader(stream);
        if (!reader.Next(out var first) || !Words.Is(Words.Take(ref first), "ply")) throw new InvalidDataException("Not a PLY.");
        Encoding? encoding = null;
        var elements = new List<Element>();
        while (true)
        {
            if (!reader.Next(out var line)) throw new InvalidDataException("The PLY header never ends.");
            var word = Words.Take(ref line);
            if (Words.Is(word, "end_header")) break;
            if (Words.Is(word, "format"))
            {
                var kind = Words.Take(ref line);
                encoding = Words.Is(kind, "ascii") ? Encoding.Text : Words.Is(kind, "binary_little_endian") ? Encoding.LittleEndian
                    : Words.Is(kind, "binary_big_endian") ? Encoding.BigEndian : throw new InvalidDataException("Unknown PLY kind.");
            }
            else if (Words.Is(word, "element"))
            {
                var name = Words.Text(Words.Take(ref line)) ?? "";
                elements.Add(new Element(name, Words.Integer(Words.Take(ref line)), []));
            }
            else if (Words.Is(word, "property"))
            {
                if (elements.Count == 0) throw new InvalidDataException("A PLY property belongs to nothing.");
                var type = Words.Take(ref line);
                Scalar? count = null;
                if (Words.Is(type, "list"))
                {
                    count = Type(Words.Take(ref line));
                    type = Words.Take(ref line);
                }
                elements[^1].Properties.Add(new Property(Words.Text(Words.Take(ref line)) ?? "", Type(type), count));
            }
        }
        if (encoding is null) throw new InvalidDataException("The PLY doesn’t say how it is written.");
        if (encoding != Encoding.Text) reader.SkipLineFeed();

        var mesh = new Mesh();
        var corners = new List<int>();
        foreach (var element in elements)
        {
            int x = Index(element, "x"), y = Index(element, "y"), z = Index(element, "z");
            var isPoints = element.Name == "vertex" && x >= 0 && y >= 0 && z >= 0;
            var faces = element.Name == "face" ? element.Properties.FindIndex(p => p.CountType is not null && p.Name is "vertex_indices" or "vertex_index") : -1;
            var values = new double[element.Properties.Count];
            for (var row = 0; row < element.Count; row++)
            {
                context.Tick(stream);
                ReadOnlySpan<byte> line = default;
                if (encoding == Encoding.Text && !reader.Next(out line)) throw new InvalidDataException("The PLY ends early.");
                for (var p = 0; p < values.Length; p++)
                {
                    var property = element.Properties[p];
                    if (property.CountType is { } countType)
                    {
                        var count = (int)Value(reader, encoding.Value, countType, ref line);
                        if (count < 0 || count > 1 << 24) throw new InvalidDataException("A PLY face has an impossible number of corners.");
                        if (p == faces) corners.Clear();
                        for (var i = 0; i < count; i++)
                        {
                            var value = Value(reader, encoding.Value, property.Type, ref line);
                            if (p != faces) continue;
                            if (!(value >= 0 && value < mesh.Vertices.Count)) throw new InvalidDataException("A face uses a point that isn’t there.");
                            corners.Add((int)value);
                        }
                        if (p == faces) Polygon.Add(mesh, CollectionsMarshal.AsSpan(corners));
                    }
                    else values[p] = Value(reader, encoding.Value, property.Type, ref line);
                }
                if (isPoints) mesh.Vertices.Add(new Vec3(values[x], values[y], values[z]));
            }
        }
        return [mesh];
    }

    private static int Index(Element element, string name) => element.Properties.FindIndex(p => p.Name == name && p.CountType is null);

    private static double Value(LineReader reader, Encoding encoding, Scalar type, ref ReadOnlySpan<byte> line)
    {
        if (encoding == Encoding.Text) return Words.Number(Words.Take(ref line));
        var little = encoding == Encoding.LittleEndian;
        Span<byte> b = stackalloc byte[8];
        b = b[..(type switch { Scalar.Int8 or Scalar.UInt8 => 1, Scalar.Int16 or Scalar.UInt16 => 2, Scalar.Float64 => 8, _ => 4 })];
        reader.ReadBytes(b);
        return type switch
        {
            Scalar.Int8 => (sbyte)b[0],
            Scalar.UInt8 => b[0],
            Scalar.Int16 => little ? BinaryPrimitives.ReadInt16LittleEndian(b) : BinaryPrimitives.ReadInt16BigEndian(b),
            Scalar.UInt16 => little ? BinaryPrimitives.ReadUInt16LittleEndian(b) : BinaryPrimitives.ReadUInt16BigEndian(b),
            Scalar.Int32 => little ? BinaryPrimitives.ReadInt32LittleEndian(b) : BinaryPrimitives.ReadInt32BigEndian(b),
            Scalar.UInt32 => little ? BinaryPrimitives.ReadUInt32LittleEndian(b) : BinaryPrimitives.ReadUInt32BigEndian(b),
            Scalar.Float32 => little ? BinaryPrimitives.ReadSingleLittleEndian(b) : BinaryPrimitives.ReadSingleBigEndian(b),
            _ => little ? BinaryPrimitives.ReadDoubleLittleEndian(b) : BinaryPrimitives.ReadDoubleBigEndian(b),
        };
    }

    private static Scalar Type(ReadOnlySpan<byte> word) => Words.Text(word) switch
    {
        "char" or "int8" => Scalar.Int8,
        "uchar" or "uint8" => Scalar.UInt8,
        "short" or "int16" => Scalar.Int16,
        "ushort" or "uint16" => Scalar.UInt16,
        "int" or "int32" => Scalar.Int32,
        "uint" or "uint32" => Scalar.UInt32,
        "float" or "float32" => Scalar.Float32,
        "double" or "float64" => Scalar.Float64,
        _ => throw new InvalidDataException("Unknown PLY number type."),
    };

    public static void Write(Stream stream, IReadOnlyList<Mesh> meshes, WriteContext context)
    {
        using var output = new Utf8Output(stream);
        output.Write("ply\nformat binary_little_endian 1.0\ncomment Written by ShiftDrop, millimetres\nelement vertex "u8)
            .Number(meshes.Sum(m => m.Vertices.Count))
            .Write("\nproperty float x\nproperty float y\nproperty float z\nelement face "u8)
            .Number(meshes.Sum(m => m.TriangleCount))
            .Write("\nproperty list uchar int vertex_indices\nend_header\n"u8);
        Span<byte> point = stackalloc byte[12];
        foreach (var mesh in meshes)
            foreach (var v in mesh.Vertices)
            {
                StlFormat.Put(point, v);
                output.Write(point);
            }
        Span<byte> face = stackalloc byte[13];
        face[0] = 3;
        var offset = 0;
        foreach (var mesh in meshes)
        {
            for (var i = 0; i < mesh.Indices.Count; i += 3)
            {
                for (var corner = 0; corner < 3; corner++) BinaryPrimitives.WriteInt32LittleEndian(face[(1 + corner * 4)..], mesh.Indices[i + corner] + offset);
                output.Write(face);
                if (i % 12288 == 0) context.Advance(4096);
            }
            offset += mesh.Vertices.Count;
        }
    }
}
