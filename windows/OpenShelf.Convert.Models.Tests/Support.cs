using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace OpenShelf.Convert.Models.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shiftdrop-models-" + Guid.NewGuid().ToString("N")[..10]);

    public TempDir() => Directory.CreateDirectory(Path);

    public string Combine(string name) => System.IO.Path.Combine(Path, name);

    public string File(string name, string text)
    {
        System.IO.File.WriteAllText(Combine(name), text, new UTF8Encoding(false));
        return Combine(name);
    }

    public string File(string name, byte[] bytes)
    {
        System.IO.File.WriteAllBytes(Combine(name), bytes);
        return Combine(name);
    }

    public string Zip(string name, params (string Entry, string Text)[] entries)
    {
        using var zip = new ZipArchive(System.IO.File.Create(Combine(name)), ZipArchiveMode.Create);
        foreach (var (entry, text) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write(text);
        }
        return Combine(name);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch (IOException) { }
    }
}

/// <summary>Runs a test as a PC set to Czech would, with a decimal comma.</summary>
public sealed class CzechCulture : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;
    public CzechCulture()
    {
        CultureInfo.CurrentCulture = new CultureInfo("cs-CZ");
        Assert.Equal("1,5", 1.5.ToString());
    }
    public void Dispose() => CultureInfo.CurrentCulture = _before;
}

public static class Shapes
{
    private static readonly int[] CubeFaces = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];

    /// <summary>A box of 12 triangles from <paramref name="at"/>.</summary>
    public static Mesh Box(Vec3 at, Vec3 size, string? name = null)
    {
        var mesh = new Mesh(name);
        foreach (var (x, y, z) in new[] { (0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0), (0, 0, 1), (1, 0, 1), (1, 1, 1), (0, 1, 1) })
            mesh.Vertices.Add(at + new Vec3(x * size.X, y * size.Y, z * size.Z));
        mesh.Indices.AddRange(CubeFaces);
        return mesh;
    }

    public static Mesh Cube(double size = 10, string? name = null) => Box(default, new Vec3(size, size, size), name);

    /// <summary>A closed ball of 2 * around * (rings - 1) triangles.</summary>
    public static Mesh Ball(double radius, int around, int rings, Vec3 at = default)
    {
        var mesh = new Mesh();
        mesh.Vertices.Add(at + new Vec3(0, 0, -radius));
        for (var ring = 1; ring < rings; ring++)
            for (var i = 0; i < around; i++)
            {
                var (sinT, cosT) = Math.SinCos(Math.PI * ring / rings);
                var (sinP, cosP) = Math.SinCos(2 * Math.PI * i / around);
                mesh.Vertices.Add(at + new Vec3(radius * sinT * cosP, radius * sinT * sinP, -radius * cosT));
            }
        mesh.Vertices.Add(at + new Vec3(0, 0, radius));
        int At(int ring, int i) => 1 + (ring - 1) * around + i % around;
        for (var i = 0; i < around; i++)
        {
            mesh.AddTriangle(0, At(1, i + 1), At(1, i));
            for (var ring = 1; ring < rings - 1; ring++)
            {
                mesh.AddTriangle(At(ring, i), At(ring, i + 1), At(ring + 1, i + 1));
                mesh.AddTriangle(At(ring, i), At(ring + 1, i + 1), At(ring + 1, i));
            }
            mesh.AddTriangle(mesh.Vertices.Count - 1, At(rings - 1, i), At(rings - 1, i + 1));
        }
        return mesh;
    }

    /// <summary>The same surface as loose triangles that share no points, the way STL stores it.</summary>
    public static Mesh Loose(Mesh mesh)
    {
        var loose = new Mesh(mesh.Name);
        foreach (var index in mesh.Indices)
        {
            loose.Indices.Add(loose.Vertices.Count);
            loose.Vertices.Add(mesh.Vertices[index]);
        }
        return loose;
    }

    /// <summary>Whether every edge has exactly one other triangle, running the other way.</summary>
    public static bool IsWatertight(Mesh mesh)
    {
        var edges = new Dictionary<(int, int), int>();
        for (var i = 0; i < mesh.Indices.Count; i++)
        {
            var edge = (mesh.Indices[i], mesh.Indices[i % 3 == 2 ? i - 2 : i + 1]);
            edges[edge] = edges.GetValueOrDefault(edge) + 1;
        }
        return edges.All(e => e.Value == 1 && edges.GetValueOrDefault((e.Key.Item2, e.Key.Item1)) == 1);
    }

    public static double Volume(IReadOnlyList<Mesh> meshes) => meshes.Sum(m => m.SignedVolume);

    public static Bounds BoundsOf(IReadOnlyList<Mesh> meshes) => Bounds.Of(meshes.SelectMany(m => m.Vertices).ToArray());

    public static void AssertClose(Vec3 expected, Vec3 actual, double tolerance = 1e-4) =>
        Assert.True((expected - actual).Length <= tolerance, $"expected {expected}, got {actual}");

    public static void AssertSame(Mesh expected, IReadOnlyList<Mesh> actual, double relative = 1e-5)
    {
        Assert.Equal(expected.TriangleCount, actual.Sum(m => m.TriangleCount));
        AssertClose(expected.Bounds.Min, BoundsOf(actual).Min);
        AssertClose(expected.Bounds.Max, BoundsOf(actual).Max);
        Assert.Equal(expected.SignedVolume, Volume(actual), Math.Abs(expected.SignedVolume) * relative);
    }
}
