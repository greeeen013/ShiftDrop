using System.Runtime.InteropServices;

namespace OpenShelf.Convert.Models;

/// <summary>Makes a surface fit for a slicer without changing its shape: joins points that coincide, takes out triangles without
/// area, turns triangles that face the wrong way and closes tiny gaps. Anything it can't be sure about is left as it was.</summary>
public static class MeshRepair
{
    /// <summary>Distances below this part of the model's size (0.1 µm on 100 mm) are rounding noise.</summary>
    private const double Noise = 1e-6;
    /// <summary>A gap of more than three edges is closed only when it is this small a part of the model; a bigger one may be meant.</summary>
    private const double SmallHole = 0.02;
    private const int MaxHoleEdges = 64, MaxOpenEdges = 200_000;

    /// <summary>A half-edge's partner when there isn't exactly one.</summary>
    private const int Open = -1, Crowded = -2;

    public static Mesh Repair(Mesh source, CancellationToken cancellationToken = default)
    {
        var mesh = Weld(source);
        if (mesh.TriangleCount == 0) return mesh;
        var noise = mesh.Bounds.Diagonal * Noise;
        var twins = Twins(mesh);
        cancellationToken.ThrowIfCancellationRequested();

        if (Count(twins, Open) > 0)
        {
            // Open edges may only be corners that differ in the last digit. Accept joining those when it really closes something.
            var joined = WeldNear(mesh, noise);
            if (joined.TriangleCount > 0)
            {
                var joinedTwins = Twins(joined);
                if (Count(joinedTwins, Open) < Count(twins, Open) && Count(joinedTwins, Crowded) <= Count(twins, Crowded)) (mesh, twins) = (joined, joinedTwins);
            }
            cancellationToken.ThrowIfCancellationRequested();
        }

        // Turning one sliver can leave the next; a handful of rounds settles every real file.
        for (var round = 0; round < 8 && RemoveSlivers(mesh, twins, noise); round++)
        {
            if (mesh.TriangleCount == 0) return mesh;
            twins = Twins(mesh);
            cancellationToken.ThrowIfCancellationRequested();
        }

        MakeConsistent(mesh, twins);
        cancellationToken.ThrowIfCancellationRequested();
        if (Count(twins, Open) > 0 && FillHoles(mesh, twins)) twins = Twins(mesh);
        cancellationToken.ThrowIfCancellationRequested();
        TurnOutward(mesh, twins);
        return mesh;
    }

    /// <summary>Edges that don't join exactly two triangles, which is what slicers complain about. Zero for a closed model.</summary>
    public static int BadEdges(Mesh mesh)
    {
        var twins = Twins(Weld(mesh));
        return Count(twins, Open) + Count(twins, Crowded);
    }

    private static int Count(int[] twins, int what) => twins.AsSpan().Count(what);

    private static int Next(int halfEdge) => halfEdge % 3 == 2 ? halfEdge - 2 : halfEdge + 1;

    /// <summary>One index per place, no triangle that uses a point twice, no unused points.</summary>
    private static Mesh Weld(Mesh source)
    {
        var welder = new VertexWelder(source.Vertices.Count);
        var map = new int[source.Vertices.Count];
        Array.Fill(map, -1);
        var result = new Mesh(source.Name) { Vertices = welder.Vertices, Indices = new List<int>(source.Indices.Count) };
        var vertices = source.VertexSpan;
        var indices = source.IndexSpan;
        int Map(int index, ReadOnlySpan<Vec3> points) => map[index] >= 0 ? map[index] : map[index] = welder.Add(points[index]);
        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if (!vertices[a].IsFinite || !vertices[b].IsFinite || !vertices[c].IsFinite) continue;
            if (vertices[a] == vertices[b] || vertices[b] == vertices[c] || vertices[c] == vertices[a]) continue;
            result.AddTriangle(Map(a, vertices), Map(b, vertices), Map(c, vertices));
        }
        return result;
    }

    /// <summary>Joins points closer than <paramref name="distance"/> to the first of them.</summary>
    private static Mesh WeldNear(Mesh source, double distance)
    {
        var first = new Dictionary<(long, long, long), int>();
        var next = new int[source.Vertices.Count];
        var map = new int[source.Vertices.Count];
        var cell = Math.Max(distance * 2, double.Epsilon);
        var origin = source.Bounds.Min;
        for (var i = 0; i < map.Length; i++)
        {
            var point = source.Vertices[i];
            var at = (point - origin) * (1 / cell);
            long x = (long)at.X, y = (long)at.Y, z = (long)at.Z;
            // With cells twice the distance, only the neighbours on the nearer side can hold a match.
            int sx = at.X - x < 0.5 ? -1 : 1, sy = at.Y - y < 0.5 ? -1 : 1, sz = at.Z - z < 0.5 ? -1 : 1;
            map[i] = -1;
            for (var corner = 0; corner < 8 && map[i] < 0; corner++)
            {
                var key = (x + (corner & 1) * sx, y + (corner >> 1 & 1) * sy, z + (corner >> 2) * sz);
                for (var other = first.GetValueOrDefault(key, -1); other >= 0; other = next[other])
                    if ((source.Vertices[other] - point).Length <= distance) { map[i] = other; break; }
            }
            if (map[i] >= 0) continue;
            map[i] = i;
            next[i] = first.GetValueOrDefault((x, y, z), -1);
            first[(x, y, z)] = i;
        }
        var joined = new Mesh(source.Name) { Vertices = source.Vertices, Indices = new List<int>(source.Indices.Count) };
        foreach (var index in source.Indices) joined.Indices.Add(map[index]);
        return Weld(joined);
    }

    /// <summary>For each half-edge (triangle * 3 + side) the one on the other side, <see cref="Open"/> or <see cref="Crowded"/>.</summary>
    private static int[] Twins(Mesh mesh)
    {
        var indices = mesh.IndexSpan;
        var keys = new ulong[indices.Length];
        var edges = new int[indices.Length];
        for (var i = 0; i < indices.Length; i++)
        {
            uint a = (uint)indices[i], b = (uint)indices[Next(i)];
            keys[i] = a < b ? (ulong)a << 32 | b : (ulong)b << 32 | a;
            edges[i] = i;
        }
        Array.Sort(keys, edges);
        var twins = new int[indices.Length];
        for (var i = 0; i < keys.Length;)
        {
            var end = i + 1;
            while (end < keys.Length && keys[end] == keys[i]) end++;
            if (end - i == 2)
            {
                twins[edges[i]] = edges[i + 1];
                twins[edges[i + 1]] = edges[i];
            }
            else for (var k = i; k < end; k++) twins[edges[k]] = end - i == 1 ? Open : Crowded;
            i = end;
        }
        return twins;
    }

    /// <summary>Takes out triangles whose corners lie on one line. Just dropping one would leave a crack, so the triangle across its
    /// long side is cut at the third corner instead. True when something changed.</summary>
    private static bool RemoveSlivers(Mesh mesh, int[] twins, double noise)
    {
        var vertices = mesh.VertexSpan;
        var indices = CollectionsMarshal.AsSpan(mesh.Indices);
        // Twice the area over the base is the height.
        var slivers = new List<(int Triangle, int Side)>();
        for (var t = 0; t < indices.Length / 3; t++)
        {
            Vec3 a = vertices[indices[t * 3]], b = vertices[indices[t * 3 + 1]], c = vertices[indices[t * 3 + 2]];
            double ab = (b - a).Length, bc = (c - b).Length, ca = (a - c).Length, longest = Math.Max(ab, Math.Max(bc, ca));
            if (Vec3.Cross(b - a, c - a).Length <= noise * longest) slivers.Add((t, longest == ab ? 0 : longest == bc ? 1 : 2));
        }
        if (slivers.Count == 0) return false;

        // The cut adds an edge from the third corner. If there is one already, a third triangle would hang on it.
        var middles = new HashSet<int>();
        foreach (var (t, side) in slivers) middles.Add(indices[t * 3 + (side + 2) % 3]);
        var edges = new HashSet<(int, int)>();
        for (var i = 0; i < indices.Length; i++)
        {
            int a = indices[i], b = indices[Next(i)];
            if (middles.Contains(a) || middles.Contains(b)) edges.Add((Math.Min(a, b), Math.Max(a, b)));
        }

        var touched = new bool[indices.Length / 3];
        var gone = new bool[indices.Length / 3];
        var changed = false;
        foreach (var (t, side) in slivers)
        {
            var twin = twins[t * 3 + side];
            if (touched[t] || twin == Crowded) continue;
            if (twin >= 0)
            {
                var other = twin / 3;
                int from = indices[twin], to = indices[Next(twin)], far = indices[Next(Next(twin))], middle = indices[t * 3 + (side + 2) % 3];
                if (touched[other] || far == middle || !edges.Add((Math.Min(middle, far), Math.Max(middle, far)))) continue;
                touched[other] = true;
                (indices[other * 3], indices[other * 3 + 1], indices[other * 3 + 2]) = (from, middle, far);
                (indices[t * 3], indices[t * 3 + 1], indices[t * 3 + 2]) = (middle, to, far);
            }
            else gone[t] = true;
            touched[t] = changed = true;
        }
        if (!changed) return false;
        var kept = 0;
        for (var t = 0; t < indices.Length / 3; t++)
        {
            if (gone[t]) continue;
            indices.Slice(t * 3, 3).CopyTo(indices[(kept * 3)..]);
            kept++;
        }
        mesh.Indices.RemoveRange(kept * 3, mesh.Indices.Count - kept * 3);
        return true;
    }

    /// <summary>The pieces triangles form across shared edges, numbered from 0 in <paramref name="piece"/>.</summary>
    private static int Pieces(int[] twins, int[] piece, Action<List<int>>? each = null)
    {
        Array.Fill(piece, -1);
        var count = 0;
        var members = new List<int>();
        for (var seed = 0; seed < piece.Length; seed++)
        {
            if (piece[seed] >= 0) continue;
            members.Clear();
            members.Add(seed);
            piece[seed] = count;
            for (var i = 0; i < members.Count; i++)
                for (var side = 0; side < 3; side++)
                {
                    if (twins[members[i] * 3 + side] is not (>= 0 and var twin) || piece[twin / 3] >= 0) continue;
                    piece[twin / 3] = count;
                    members.Add(twin / 3);
                }
            each?.Invoke(members);
            count++;
        }
        return count;
    }

    private static void Turn(Span<int> indices, int triangle) =>
        (indices[triangle * 3 + 1], indices[triangle * 3 + 2]) = (indices[triangle * 3 + 2], indices[triangle * 3 + 1]);

    /// <summary>Makes neighbours face the same way, following the majority of each piece.</summary>
    private static void MakeConsistent(Mesh mesh, int[] twins)
    {
        bool Disagree(int edge, int twin) => mesh.Indices[edge] == mesh.Indices[twin];
        var anything = false;
        for (var edge = 0; edge < twins.Length && !anything; edge++) anything = twins[edge] > edge && Disagree(edge, twins[edge]);
        if (!anything) return;

        var flip = new bool[mesh.TriangleCount];
        var seen = new bool[mesh.TriangleCount];
        var changed = false;
        Pieces(twins, new int[mesh.TriangleCount], members =>
        {
            // Members come in an order where each touches an earlier one.
            var sound = true;
            seen[members[0]] = true;
            var queue = new Queue<int>();
            queue.Enqueue(members[0]);
            while (queue.TryDequeue(out var t))
                for (var side = 0; side < 3; side++)
                {
                    if (twins[t * 3 + side] is not (>= 0 and var twin)) continue;
                    var other = twin / 3;
                    var wanted = flip[t] ^ Disagree(t * 3 + side, twin);
                    if (!seen[other])
                    {
                        seen[other] = true;
                        flip[other] = wanted;
                        queue.Enqueue(other);
                    }
                    else if (flip[other] != wanted) sound = false;
                }
            var turned = members.Count(t => flip[t]);
            // A Möbius strip has no outside: leave it.
            if (!sound) foreach (var t in members) flip[t] = false;
            else if (turned * 2L > members.Count) foreach (var t in members) flip[t] = !flip[t];
            changed |= sound && turned > 0;
        });
        if (!changed) return;
        var indices = CollectionsMarshal.AsSpan(mesh.Indices);
        for (var t = 0; t < flip.Length; t++) if (flip[t]) Turn(indices, t);
        var fresh = Twins(mesh);
        fresh.CopyTo(twins, 0);
    }

    /// <summary>Closes missing triangles and tiny gaps. True when something was added.</summary>
    private static bool FillHoles(Mesh mesh, int[] twins)
    {
        // This many open edges is a surface that never was closed, not one with gaps.
        if (Count(twins, Open) > MaxOpenEdges) return false;
        var indices = mesh.IndexSpan.ToArray();
        // Walking round a hole goes against its edges.
        var next = new Dictionary<int, List<int>>();
        for (var edge = 0; edge < twins.Length; edge++)
        {
            if (twins[edge] != Open) continue;
            if (!next.TryGetValue(indices[Next(edge)], out var ways)) next[indices[Next(edge)]] = ways = [];
            ways.Add(indices[edge]);
        }
        bool Goes(int from, int to) => next.TryGetValue(from, out var ways) && ways.Contains(to);

        var loops = new List<int[]>();
        // Single missing triangles first: they are certain even where several holes meet in a point.
        foreach (var a in next.Keys)
            foreach (var b in next[a].ToArray())
            {
                if (!Goes(a, b) || !next.TryGetValue(b, out var ways) || ways.FindIndex(way => way != a && Goes(way, a)) is not (>= 0 and var at)) continue;
                var c = ways[at];
                loops.Add([a, b, c]);
                next[a].Remove(b);
                next[b].Remove(c);
                next[c].Remove(a);
            }
        var visited = new HashSet<int>();
        foreach (var start in next.Keys)
        {
            var loop = new List<int>();
            var at = start;
            // Where two holes still meet, the way round is ambiguous and both stay.
            while (next.GetValueOrDefault(at) is [var onward] && visited.Add(at))
            {
                loop.Add(at);
                at = onward;
            }
            if (loop.Count is >= 3 and <= MaxHoleEdges && at == start) loops.Add([.. loop]);
        }
        if (loops.Count == 0) return false;

        var piece = new int[mesh.TriangleCount];
        var sizes = new List<int>();
        Pieces(twins, piece, members => sizes.Add(members.Count));
        var pieceAt = new Dictionary<int, int>();
        var interesting = loops.SelectMany(loop => loop).ToHashSet();
        var edges = new HashSet<(int, int)>();
        for (var edge = 0; edge < indices.Length; edge++)
        {
            int a = indices[edge], b = indices[Next(edge)];
            if (twins[edge] == Open) pieceAt[b] = piece[edge / 3];
            if (interesting.Contains(a) && interesting.Contains(b)) edges.Add((Math.Min(a, b), Math.Max(a, b)));
        }

        var small = mesh.Bounds.Diagonal * SmallHole;
        var filled = false;
        foreach (var loop in loops)
        {
            // A flat sheet has fewer triangles than edges round it: that is a sheet, not a hole in something.
            if (sizes[pieceAt[loop[0]]] < loop.Length) continue;
            var points = loop.Select(i => mesh.Vertices[i]).ToArray();
            if (loop.Length > 3 && Bounds.Of(points).Diagonal > small) continue;
            if (loop.Length == 3)
            {
                mesh.AddTriangle(loop[0], loop[1], loop[2]);
                filled = true;
                continue;
            }
            if (Polygon.Triangulate(points) is not { } cut) continue;
            bool IsNew(int a, int b) => Math.Abs(a - b) is 1 || Math.Abs(a - b) == loop.Length - 1 || !edges.Contains((Math.Min(loop[a], loop[b]), Math.Max(loop[a], loop[b])));
            var fits = true;
            for (var i = 0; i < cut.Count && fits; i++) fits = IsNew(cut[i], cut[Next(i)]);
            if (!fits) continue;
            foreach (var corner in cut) mesh.Indices.Add(loop[corner]);
            filled = true;
        }
        return filled;
    }

    /// <summary>Turns closed pieces that are inside out, together with everything in them, so a hollow stays a hollow.</summary>
    private static void TurnOutward(Mesh mesh, int[] twins)
    {
        var piece = new int[mesh.TriangleCount];
        var volumes = new List<double>();
        var bounds = new List<Bounds>();
        var count = Pieces(twins, piece, members =>
        {
            var origin = mesh.Vertices[mesh.Indices[members[0] * 3]];
            double volume = 0;
            var closed = true;
            Vec3 min = origin, max = origin;
            foreach (var t in members)
            {
                for (var side = 0; side < 3; side++)
                {
                    var p = mesh.Vertices[mesh.Indices[t * 3 + side]];
                    min = new Vec3(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
                    max = new Vec3(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
                    closed &= twins[t * 3 + side] != Open;
                }
                volume += Vec3.Dot(mesh.Vertices[mesh.Indices[t * 3]] - origin,
                    Vec3.Cross(mesh.Vertices[mesh.Indices[t * 3 + 1]] - origin, mesh.Vertices[mesh.Indices[t * 3 + 2]] - origin));
            }
            volumes.Add(closed ? volume : 0);
            bounds.Add(new Bounds(min, max));
        });
        var largest = mesh.Bounds.Diagonal;
        var tiny = largest * largest * largest * 1e-12;
        if (!volumes.Any(v => v < -tiny)) return;

        // Only the outermost pieces are judged. A piece counts as inside when its box is, which at worst leaves a wrong one alone.
        var order = Enumerable.Range(0, count).OrderByDescending(i => bounds[i].Diagonal).ToArray();
        var outer = new List<int>();
        var flip = new bool[count];
        long steps = 0;
        foreach (var i in order)
        {
            var around = outer.FindIndex(o => bounds[o].Contains(bounds[i]));
            if ((steps += outer.Count) > 50_000_000) return;
            if (around >= 0) flip[i] = flip[outer[around]];
            else
            {
                outer.Add(i);
                flip[i] = volumes[i] < -tiny;
            }
        }
        var indices = CollectionsMarshal.AsSpan(mesh.Indices);
        for (var t = 0; t < piece.Length; t++) if (flip[piece[t]]) Turn(indices, t);
    }
}
