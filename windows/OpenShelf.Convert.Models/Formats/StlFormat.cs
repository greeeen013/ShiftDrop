using System.Buffers.Binary;

namespace OpenShelf.Convert.Models;

/// <summary>STL: bare triangles without units (millimetres by custom), binary or text.</summary>
internal static class StlFormat
{
    private const int HeaderSize = 84, TriangleSize = 50;

    public static List<Mesh> Read(string path, ReadContext context)
    {
        using var stream = context.Open(path);
        return IsBinary(stream) ? [ReadBinary(stream, context)] : ReadText(stream, context);
    }

    /// <summary>Binary files may start with "solid" too, so the size decides first.</summary>
    private static bool IsBinary(Stream stream)
    {
        Span<byte> start = stackalloc byte[512];
        var read = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        start = start[..read];
        if (read >= HeaderSize && stream.Length == HeaderSize + (long)TriangleSize * BinaryPrimitives.ReadUInt32LittleEndian(start[80..])) return true;
        ReadOnlySpan<byte> line = start;
        if (line.StartsWith("﻿"u8)) line = line[3..];
        return !Words.Is(Words.Take(ref line), "solid") || start.Contains((byte)0);
    }

    private static Mesh ReadBinary(Stream stream, ReadContext context)
    {
        if (stream.Length < HeaderSize) throw new InvalidDataException("Too short for an STL.");
        Span<byte> header = stackalloc byte[HeaderSize];
        stream.ReadExactly(header);
        long count = BinaryPrimitives.ReadUInt32LittleEndian(header[80..]);
        var room = stream.Length - HeaderSize;
        // Some programs leave the count at zero.
        if (count == 0 && room > 0 && room % TriangleSize == 0) count = room / TriangleSize;
        if (count * TriangleSize > room) throw new InvalidDataException("The STL ends early.");
        if (count > Array.MaxLength / 3) throw new InvalidDataException("Too many triangles.");

        var welder = new VertexWelder((int)Math.Min(count / 2 + 3, 1 << 26));
        var mesh = new Mesh { Vertices = welder.Vertices, Indices = new List<int>((int)count * 3) };
        var buffer = new byte[TriangleSize * 8192];
        for (long done = 0; done < count;)
        {
            var batch = (int)Math.Min(8192, count - done);
            stream.ReadExactly(buffer, 0, batch * TriangleSize);
            for (var i = 0; i < batch; i++)
            {
                var triangle = buffer.AsSpan(i * TriangleSize + 12, 36);
                for (var corner = 0; corner < 3; corner++)
                    mesh.Indices.Add(welder.Add(new Vec3(
                        BinaryPrimitives.ReadSingleLittleEndian(triangle[(corner * 12)..]),
                        BinaryPrimitives.ReadSingleLittleEndian(triangle[(corner * 12 + 4)..]),
                        BinaryPrimitives.ReadSingleLittleEndian(triangle[(corner * 12 + 8)..]))));
            }
            done += batch;
            context.Report(stream);
        }
        return mesh;
    }

    private static List<Mesh> ReadText(Stream stream, ReadContext context)
    {
        var meshes = new List<Mesh>();
        Mesh? mesh = null;
        VertexWelder? welder = null;
        var corners = new List<int>();
        void Begin(string? name)
        {
            welder = new VertexWelder();
            mesh = new Mesh(name) { Vertices = welder.Vertices };
            meshes.Add(mesh);
        }
        void EndFacet()
        {
            if (corners.Count > 0) Polygon.Add(mesh!, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(corners));
            corners.Clear();
        }

        var reader = new LineReader(stream);
        while (reader.Next(out var line))
        {
            context.Tick(stream);
            while (Words.Take(ref line) is { IsEmpty: false } word)
            {
                if (Words.Is(word, "vertex"))
                {
                    if (mesh is null) Begin(null);
                    corners.Add(welder!.Add(Words.Point(ref line)));
                }
                else if (Words.Is(word, "endfacet")) EndFacet();
                else if (Words.Is(word, "solid")) { EndFacet(); Begin(Words.Text(line)); break; }
                else if (Words.Is(word, "endsolid")) { EndFacet(); break; }
            }
        }
        if (corners.Count > 0) throw new InvalidDataException("The STL ends in the middle of a triangle.");
        return meshes;
    }

    public static void Write(Stream stream, IReadOnlyList<Mesh> meshes, WriteContext context)
    {
        var header = new byte[HeaderSize];
        // Must not start with "solid", or some programs take the file for text.
        "Binary STL, millimetres, written by ShiftDrop"u8.CopyTo(header);
        var total = meshes.Sum(mesh => (long)mesh.TriangleCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(80), checked((uint)total));
        stream.Write(header);

        var buffer = new byte[TriangleSize * 4096];
        var used = 0;
        foreach (var mesh in meshes)
        {
            for (var i = 0; i < mesh.TriangleCount; i++)
            {
                var (a, b, c) = (mesh.Vertices[mesh.Indices[i * 3]], mesh.Vertices[mesh.Indices[i * 3 + 1]], mesh.Vertices[mesh.Indices[i * 3 + 2]]);
                var normal = Vec3.Cross(b - a, c - a);
                var length = normal.Length;
                normal = length > 0 ? normal * (1 / length) : default;
                var at = buffer.AsSpan(used, TriangleSize);
                Put(at, normal);
                Put(at[12..], a);
                Put(at[24..], b);
                Put(at[36..], c);
                at[48] = at[49] = 0;
                used += TriangleSize;
                if (used == buffer.Length)
                {
                    stream.Write(buffer);
                    used = 0;
                    context.Advance(4096);
                }
            }
        }
        stream.Write(buffer, 0, used);
    }

    internal static void Put(Span<byte> target, Vec3 v)
    {
        BinaryPrimitives.WriteSingleLittleEndian(target, (float)v.X);
        BinaryPrimitives.WriteSingleLittleEndian(target[4..], (float)v.Y);
        BinaryPrimitives.WriteSingleLittleEndian(target[8..], (float)v.Z);
    }
}
