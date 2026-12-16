using System.Runtime.InteropServices;

namespace OpenShelf.Convert.Models;

/// <summary>A point or direction in millimetres, Z up.</summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public double Length => Math.Sqrt(Dot(this, this));
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
}

public readonly record struct Bounds(Vec3 Min, Vec3 Max)
{
    public Vec3 Size => Max - Min;
    public double Diagonal => Size.Length;

    public static Bounds Of(ReadOnlySpan<Vec3> points)
    {
        if (points.IsEmpty) return default;
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        foreach (var p in points)
        {
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); minZ = Math.Min(minZ, p.Z);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
        }
        return new Bounds(new Vec3(minX, minY, minZ), new Vec3(maxX, maxY, maxZ));
    }

    public bool Contains(Bounds other) =>
        Min.X <= other.Min.X && Min.Y <= other.Min.Y && Min.Z <= other.Min.Z && Max.X >= other.Max.X && Max.Y >= other.Max.Y && Max.Z >= other.Max.Z;
}

/// <summary>One object: points, and triangles as three indices each, counter-clockwise seen from outside.</summary>
public sealed class Mesh(string? name = null)
{
    public string? Name { get; set; } = name;
    public List<Vec3> Vertices { get; set; } = [];
    public List<int> Indices { get; set; } = [];

    public int TriangleCount => Indices.Count / 3;
    public ReadOnlySpan<Vec3> VertexSpan => CollectionsMarshal.AsSpan(Vertices);
    public ReadOnlySpan<int> IndexSpan => CollectionsMarshal.AsSpan(Indices);
    public Bounds Bounds => Bounds.Of(VertexSpan);

    public void AddTriangle(int a, int b, int c)
    {
        Indices.Add(a);
        Indices.Add(b);
        Indices.Add(c);
    }

    /// <summary>Volume inside the surface; negative when it is inside out. Meaningful for closed surfaces only.</summary>
    public double SignedVolume
    {
        get
        {
            if (Vertices.Count == 0) return 0;
            var vertices = VertexSpan;
            var indices = IndexSpan;
            var origin = vertices[0];
            double sum = 0;
            for (var i = 0; i + 2 < indices.Length; i += 3)
                sum += Vec3.Dot(vertices[indices[i]] - origin, Vec3.Cross(vertices[indices[i + 1]] - origin, vertices[indices[i + 2]] - origin));
            return sum / 6;
        }
    }

    /// <summary>A copy moved by <paramref name="transform"/>; a mirroring one also turns the triangles round, so outside stays outside.</summary>
    public Mesh Transformed(in Affine transform, string? name = null)
    {
        var result = new Mesh(name ?? Name) { Vertices = new List<Vec3>(Vertices.Count), Indices = new List<int>(Indices) };
        foreach (var vertex in Vertices) result.Vertices.Add(transform.Apply(vertex));
        if (transform.Determinant < 0)
            for (var i = 0; i + 2 < result.Indices.Count; i += 3)
                (result.Indices[i + 1], result.Indices[i + 2]) = (result.Indices[i + 2], result.Indices[i + 1]);
        return result;
    }
}

/// <summary>A placement: where the X, Y and Z axes and the origin go.</summary>
public readonly record struct Affine(Vec3 X, Vec3 Y, Vec3 Z, Vec3 Origin)
{
    public static Affine Identity { get; } = new(new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1), default);
    public static Affine Scale(double factor) => new(new Vec3(factor, 0, 0), new Vec3(0, factor, 0), new Vec3(0, 0, factor), default);

    public Vec3 Direction(Vec3 v) => X * v.X + Y * v.Y + Z * v.Z;
    public Vec3 Apply(Vec3 v) => Direction(v) + Origin;
    public double Determinant => Vec3.Dot(X, Vec3.Cross(Y, Z));

    /// <summary>This placement first, then <paramref name="outer"/>.</summary>
    public Affine Then(in Affine outer) => new(outer.Direction(X), outer.Direction(Y), outer.Direction(Z), outer.Apply(Origin));
}

/// <summary>Gives equal points one index, so triangles that touch share their corners.</summary>
internal sealed class VertexWelder
{
    private int[] _table;
    private int _mask;
    public List<Vec3> Vertices { get; }

    public VertexWelder(int expected = 0)
    {
        var size = 1024;
        while (size < expected * 2L && size < 1 << 30) size <<= 1;
        _table = new int[size];
        _mask = size - 1;
        Vertices = new List<Vec3>(expected);
    }

    public int Add(Vec3 point)
    {
        // -0 and 0 are the same place.
        point = new Vec3(point.X + 0.0, point.Y + 0.0, point.Z + 0.0);
        var slot = Hash(point) & _mask;
        while (_table[slot] != 0)
        {
            var existing = Vertices[_table[slot] - 1];
            if (existing.X == point.X && existing.Y == point.Y && existing.Z == point.Z) return _table[slot] - 1;
            slot = (slot + 1) & _mask;
        }
        Vertices.Add(point);
        _table[slot] = Vertices.Count;
        if (Vertices.Count * 2L > _table.Length && _table.Length < 1 << 30) Grow();
        return Vertices.Count - 1;
    }

    private void Grow()
    {
        _table = new int[_table.Length * 2];
        _mask = _table.Length - 1;
        for (var i = 0; i < Vertices.Count; i++)
        {
            var slot = Hash(Vertices[i]) & _mask;
            while (_table[slot] != 0) slot = (slot + 1) & _mask;
            _table[slot] = i + 1;
        }
    }

    private static int Hash(Vec3 p)
    {
        unchecked
        {
            var h = (ulong)BitConverter.DoubleToInt64Bits(p.X) * 0x9E3779B97F4A7C15UL;
            h = (h ^ (h >> 32) ^ (ulong)BitConverter.DoubleToInt64Bits(p.Y)) * 0xC2B2AE3D27D4EB4FUL;
            h = (h ^ (h >> 32) ^ (ulong)BitConverter.DoubleToInt64Bits(p.Z)) * 0x165667B19E3779F9UL;
            return (int)((h ^ (h >> 32)) & 0x7FFFFFFF);
        }
    }
}
