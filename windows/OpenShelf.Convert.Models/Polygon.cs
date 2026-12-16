namespace OpenShelf.Convert.Models;

/// <summary>Cuts flat polygons into triangles that keep the polygon's direction.</summary>
internal static class Polygon
{
    /// <summary>Beyond this many corners, cutting properly would take too long.</summary>
    private const int MaxCorners = 4096;

    /// <summary>Adds <paramref name="corners"/> (indices into the mesh's points) to <paramref name="mesh"/> as triangles.</summary>
    public static void Add(Mesh mesh, ReadOnlySpan<int> corners)
    {
        if (corners.Length < 3) return;
        if (corners.Length == 3)
        {
            mesh.AddTriangle(corners[0], corners[1], corners[2]);
            return;
        }
        var points = mesh.Vertices;
        if (corners.Length == 4)
        {
            // A quad with a dent must be cut through the dent.
            Vec3 a = points[corners[0]], b = points[corners[1]], c = points[corners[2]], d = points[corners[3]];
            var normal = Vec3.Cross(c - a, d - b);
            var first = Vec3.Dot(Vec3.Cross(b - a, c - a), normal) > 0 && Vec3.Dot(Vec3.Cross(c - a, d - a), normal) > 0;
            if (first)
            {
                mesh.AddTriangle(corners[0], corners[1], corners[2]);
                mesh.AddTriangle(corners[0], corners[2], corners[3]);
            }
            else
            {
                mesh.AddTriangle(corners[1], corners[2], corners[3]);
                mesh.AddTriangle(corners[1], corners[3], corners[0]);
            }
            return;
        }
        var flat = new Vec3[corners.Length];
        for (var i = 0; i < corners.Length; i++) flat[i] = points[corners[i]];
        if (Triangulate(flat) is { } cut)
            for (var i = 0; i < cut.Count; i++) mesh.Indices.Add(corners[cut[i]]);
        else
            for (var i = 1; i + 1 < corners.Length; i++) mesh.AddTriangle(corners[0], corners[i], corners[i + 1]);
    }

    /// <summary>Newell's normal, its length twice the area; right for dented polygons as well.</summary>
    public static Vec3 Normal(ReadOnlySpan<Vec3> points)
    {
        var normal = default(Vec3);
        for (var i = 0; i < points.Length; i++) normal += Vec3.Cross(points[i] - points[0], points[(i + 1) % points.Length] - points[0]);
        return normal;
    }

    /// <summary>Ear clipping. Null when the outline crosses itself or has no area.</summary>
    public static List<int>? Triangulate(ReadOnlySpan<Vec3> points)
    {
        var normal = Normal(points);
        if (points.Length is < 3 or > MaxCorners || !(normal.Length > 0)) return null;
        // Looking along the axis the polygon faces most keeps it from collapsing to a line.
        var flat = new (double X, double Y)[points.Length];
        double ax = Math.Abs(normal.X), ay = Math.Abs(normal.Y), az = Math.Abs(normal.Z);
        for (var i = 0; i < points.Length; i++)
        {
            var p = points[i];
            flat[i] = az >= ax && az >= ay ? (normal.Z > 0 ? (p.X, p.Y) : (p.Y, p.X))
                : ax >= ay ? (normal.X > 0 ? (p.Y, p.Z) : (p.Z, p.Y))
                : (normal.Y > 0 ? (p.Z, p.X) : (p.X, p.Z));
        }
        double Turn(int a, int b, int c) =>
            (flat[b].X - flat[a].X) * (flat[c].Y - flat[a].Y) - (flat[b].Y - flat[a].Y) * (flat[c].X - flat[a].X);

        var left = Enumerable.Range(0, points.Length).ToList();
        var result = new List<int>((points.Length - 2) * 3);
        while (left.Count > 3)
        {
            var ear = -1;
            for (var i = 0; i < left.Count && ear < 0; i++)
            {
                int a = left[(i + left.Count - 1) % left.Count], b = left[i], c = left[(i + 1) % left.Count];
                if (Turn(a, b, c) <= 0) continue;
                var clear = true;
                foreach (var p in left)
                {
                    if (p == a || p == b || p == c || flat[p] == flat[a] || flat[p] == flat[b] || flat[p] == flat[c]) continue;
                    if (Turn(a, b, p) >= 0 && Turn(b, c, p) >= 0 && Turn(c, a, p) >= 0) { clear = false; break; }
                }
                if (clear) ear = i;
            }
            if (ear < 0) return null;
            result.Add(left[(ear + left.Count - 1) % left.Count]);
            result.Add(left[ear]);
            result.Add(left[(ear + 1) % left.Count]);
            left.RemoveAt(ear);
        }
        result.AddRange(left);
        return result;
    }
}
