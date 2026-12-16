using System.Runtime.InteropServices;

namespace OpenShelf.Convert.Models;

/// <summary>Wavefront OBJ: shared points and polygons, no units (millimetres by custom). Colours and textures are left out.</summary>
internal static class ObjFormat
{
    public static List<Mesh> Read(string path, ReadContext context)
    {
        using var stream = context.Open(path);
        var reader = new LineReader(stream);
        var points = new List<Vec3>();
        var meshes = new List<Mesh>();
        Mesh? mesh = null;
        // Points are numbered through the whole file; each object keeps only its own.
        var local = new List<int>();     // point -> index in the current mesh + 1
        var used = new List<int>();
        var corners = new List<int>();
        void Begin(string? name)
        {
            foreach (var point in used) local[point] = 0;
            used.Clear();
            mesh = new Mesh(name);
            meshes.Add(mesh);
        }

        string? pending = null;
        while (reader.Next(out var line))
        {
            context.Tick(stream);
            if (line[^1] == '\\')
            {
                line = Continued(reader, line);
            }
            var word = Words.Take(ref line);
            if (word.IsEmpty || word[0] == '#') continue;
            if (word is [(byte)'v'])
            {
                points.Add(Words.Point(ref line));
                local.Add(0);
            }
            else if (word is [(byte)'o'])
            {
                pending = Words.Text(line) ?? "";
            }
            else if (word is [(byte)'f'])
            {
                if (pending is not null || mesh is null)
                {
                    Begin(pending is { Length: > 0 } ? pending : null);
                    pending = null;
                }
                corners.Clear();
                while (Words.Take(ref line) is { IsEmpty: false } corner)
                {
                    if (corner[0] == '#') break;
                    var slash = corner.IndexOf((byte)'/');
                    var number = Words.Integer(slash < 0 ? corner : corner[..slash]);
                    var index = number < 0 ? points.Count + number : number - 1;
                    if (index < 0 || index >= points.Count) throw new InvalidDataException("A face uses a point that isn’t there.");
                    if (local[index] == 0)
                    {
                        mesh!.Vertices.Add(points[index]);
                        local[index] = mesh.Vertices.Count;
                        used.Add(index);
                    }
                    corners.Add(local[index] - 1);
                }
                Polygon.Add(mesh!, CollectionsMarshal.AsSpan(corners));
            }
        }
        return meshes;
    }

    private static byte[] Continued(LineReader reader, ReadOnlySpan<byte> line)
    {
        var all = new List<byte>();
        while (true)
        {
            var more = line[^1] == '\\';
            all.AddRange(more ? line[..^1] : line);
            all.Add((byte)' ');
            if (!more || !reader.Next(out line)) return [.. all];
        }
    }

    public static void Write(Stream stream, IReadOnlyList<Mesh> meshes, WriteContext context)
    {
        using var output = new Utf8Output(stream);
        output.Write("# Written by ShiftDrop, millimetres\n"u8);
        var offset = 1;
        for (var number = 0; number < meshes.Count; number++)
        {
            var mesh = meshes[number];
            output.Write("o "u8).Write(OneLine(mesh.Name) ?? $"Object{number + 1}").Write("\n"u8);
            foreach (var v in mesh.Vertices) output.Write("v "u8).Number(v.X).Write(" "u8).Number(v.Y).Write(" "u8).Number(v.Z).Write("\n"u8);
            for (var i = 0; i < mesh.Indices.Count; i += 3)
            {
                output.Write("f "u8).Number(mesh.Indices[i] + offset).Write(" "u8).Number(mesh.Indices[i + 1] + offset)
                    .Write(" "u8).Number(mesh.Indices[i + 2] + offset).Write("\n"u8);
                if (i % 12288 == 0) context.Advance(4096);
            }
            offset += mesh.Vertices.Count;
        }
    }

    private static string? OneLine(string? name)
    {
        name = name?.ReplaceLineEndings(" ").Trim();
        return name is { Length: > 0 } ? name : null;
    }
}
