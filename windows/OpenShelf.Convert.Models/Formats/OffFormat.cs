using System.Runtime.InteropServices;

namespace OpenShelf.Convert.Models;

/// <summary>OFF (Geomview): counts, points, then polygons, as text.</summary>
internal static class OffFormat
{
    public static List<Mesh> Read(string path, ReadContext context)
    {
        using var stream = context.Open(path);
        var reader = new LineReader(stream);
        if (!NextLine(reader, out var line)) throw new InvalidDataException("Not an OFF.");
        var word = Words.Take(ref line);
        // "OFF", or with more per point: "COFF", "NOFF", "STCNOFF". 4OFF and nOFF have other dimensions, and "OFF BINARY" isn't text.
        if (word.Length is < 3 or > 8 || !Words.Is(word[^3..], "off") || word[0] is (byte)'4' or (byte)'n') throw new InvalidDataException("Not an OFF.");
        // The counts may follow on the same line.
        var next = Words.Take(ref line);
        if (next.IsEmpty)
        {
            if (!NextLine(reader, out line)) throw new InvalidDataException("The OFF ends early.");
            next = Words.Take(ref line);
        }
        if (Words.Is(next, "binary")) throw new InvalidDataException("Binary OFF.");
        int pointCount = Words.Integer(next), faceCount = Words.Integer(Words.Take(ref line));
        var mesh = new Mesh();
        for (var i = 0; i < pointCount; i++)
        {
            context.Tick(stream);
            if (!NextLine(reader, out line)) throw new InvalidDataException("The OFF ends early.");
            mesh.Vertices.Add(Words.Point(ref line));
        }
        var corners = new List<int>();
        for (var i = 0; i < faceCount; i++)
        {
            context.Tick(stream);
            if (!NextLine(reader, out line)) throw new InvalidDataException("The OFF ends early.");
            corners.Clear();
            for (var count = Words.Integer(Words.Take(ref line)); count > 0; count--)
            {
                var index = Words.Integer(Words.Take(ref line));
                if (index < 0 || index >= mesh.Vertices.Count) throw new InvalidDataException("A face uses a point that isn’t there.");
                corners.Add(index);
            }
            Polygon.Add(mesh, CollectionsMarshal.AsSpan(corners));
        }
        return [mesh];
    }

    /// <summary>The next line that is not only a comment.</summary>
    private static bool NextLine(LineReader reader, out ReadOnlySpan<byte> line)
    {
        while (reader.Next(out line))
        {
            var comment = line.IndexOf((byte)'#');
            if (comment >= 0) line = line[..comment];
            if (line.IndexOfAnyExcept((byte)' ', (byte)'\t') >= 0) return true;
        }
        return false;
    }
}
