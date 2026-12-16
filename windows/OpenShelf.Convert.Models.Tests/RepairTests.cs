using static OpenShelf.Convert.Models.Tests.Shapes;

namespace OpenShelf.Convert.Models.Tests;

public class RepairTests
{
    private static Mesh Join(params Mesh[] meshes)
    {
        var all = new Mesh();
        foreach (var mesh in meshes)
        {
            var first = all.Vertices.Count;
            all.Vertices.AddRange(mesh.Vertices);
            all.Indices.AddRange(mesh.Indices.Select(i => i + first));
        }
        return all;
    }

    private static Mesh InsideOut(Mesh mesh, Func<int, bool>? which = null)
    {
        var result = new Mesh { Vertices = [.. mesh.Vertices], Indices = [.. mesh.Indices] };
        for (var t = 0; t < mesh.TriangleCount; t++)
            if (which?.Invoke(t) ?? true) (result.Indices[t * 3 + 1], result.Indices[t * 3 + 2]) = (result.Indices[t * 3 + 2], result.Indices[t * 3 + 1]);
        return result;
    }

    private static Mesh Without(Mesh mesh, params int[] triangles)
    {
        var result = new Mesh { Vertices = [.. mesh.Vertices] };
        for (var t = 0; t < mesh.TriangleCount; t++) if (!triangles.Contains(t)) result.Indices.AddRange(mesh.Indices.GetRange(t * 3, 3));
        return result;
    }

    [Fact]
    public void ASoundMeshIsLeftAlone()
    {
        var ball = Ball(10, 40, 20);
        var repaired = MeshRepair.Repair(ball);
        Assert.Equal(ball.TriangleCount, repaired.TriangleCount);
        Assert.Equal(ball.SignedVolume, repaired.SignedVolume, 1e-9);
        var triangles = (Mesh m) => Enumerable.Range(0, m.TriangleCount).Select(t => (m.Vertices[m.Indices[t * 3]], m.Vertices[m.Indices[t * 3 + 1]], m.Vertices[m.Indices[t * 3 + 2]]));
        Assert.Equal(triangles(ball), triangles(repaired));
    }

    [Fact]
    public void LooseTrianglesShareTheirCornersAgain()
    {
        var repaired = MeshRepair.Repair(Loose(Ball(10, 40, 20)));
        Assert.Equal(Ball(10, 40, 20).Vertices.Count, repaired.Vertices.Count);
        Assert.True(IsWatertight(repaired));
    }

    [Fact]
    public void CornersOffByRoundingAreJoined()
    {
        var random = new Random(5);
        var loose = Loose(Ball(50, 60, 30));
        for (var i = 0; i < loose.Vertices.Count; i++)
            loose.Vertices[i] += new Vec3(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5) * 2e-5;
        var repaired = MeshRepair.Repair(loose);
        Assert.True(IsWatertight(repaired));
        Assert.Equal(Ball(50, 60, 30).TriangleCount, repaired.TriangleCount);
    }

    [Fact]
    public void TrianglesWithoutAreaGoAndNoCrackIsLeft()
    {
        // The bottom edge has an extra point in the middle, held by a triangle that is only a line.
        var cube = Cube(10);
        var middle = cube.Vertices.Count;
        cube.Vertices.Add(new Vec3(5, 0, 0));
        var t = Enumerable.Range(0, 12).First(i => { var f = cube.Indices.GetRange(i * 3, 3); return f.Contains(0) && f.Contains(1) && f.Contains(5); });
        cube.Indices.RemoveRange(t * 3, 3);
        cube.AddTriangle(0, middle, 5);
        cube.AddTriangle(middle, 1, 5);
        cube.AddTriangle(0, 1, middle);        // the sliver, between the front and the bottom
        cube.AddTriangle(3, 3, 4);             // and one that uses a corner twice
        var repaired = MeshRepair.Repair(cube);
        Assert.True(IsWatertight(repaired));
        Assert.Equal(1000, repaired.SignedVolume, 1e-9);
        Assert.Equal(14, repaired.TriangleCount);
        for (var i = 0; i < repaired.TriangleCount; i++)
        {
            var (a, b, c) = (repaired.Vertices[repaired.Indices[i * 3]], repaired.Vertices[repaired.Indices[i * 3 + 1]], repaired.Vertices[repaired.Indices[i * 3 + 2]]);
            Assert.True(Vec3.Cross(b - a, c - a).Length > 1);
        }
    }

    [Fact]
    public void ASliverStaysWhenCuttingWouldCrowdAnEdge()
    {
        // M lies on AB, and M and F already share an edge: one more triangle there would make a sound mesh unsound.
        var folded = new Mesh { Vertices = [default, new Vec3(10, 0, 0), new Vec3(5, 0, 0), new Vec3(5, 8, 0)], Indices = [0, 1, 2, 1, 0, 3, 0, 2, 3, 2, 1, 3] };
        Assert.True(IsWatertight(folded));
        var repaired = MeshRepair.Repair(folded);
        Assert.True(IsWatertight(repaired));
        Assert.Equal(4, repaired.TriangleCount);
    }

    [Fact]
    public void TrianglesFacingTheWrongWayAreTurned()
    {
        var ball = Ball(10, 40, 20);
        var some = MeshRepair.Repair(InsideOut(ball, t => t % 7 == 0));
        Assert.True(IsWatertight(some));
        Assert.Equal(ball.SignedVolume, some.SignedVolume, 1e-6);
        Assert.Equal(ball.SignedVolume, MeshRepair.Repair(InsideOut(ball)).SignedVolume, 1e-6);
        Assert.Equal(ball.SignedVolume, MeshRepair.Repair(InsideOut(ball, t => t % 7 != 0)).SignedVolume, 1e-6);
    }

    [Fact]
    public void AHollowStaysHollow()
    {
        var hollow = Join(Cube(10), InsideOut(Box(new Vec3(2, 2, 2), new Vec3(5, 5, 5))));
        Assert.Equal(1000 - 125, MeshRepair.Repair(hollow).SignedVolume, 1e-9);
        Assert.Equal(1000 - 125, MeshRepair.Repair(InsideOut(hollow)).SignedVolume, 1e-9);
        // Separate parts are judged each on their own.
        var parts = Join(Cube(10), InsideOut(Box(new Vec3(20, 0, 0), new Vec3(1, 1, 1))));
        Assert.Equal(1001, MeshRepair.Repair(parts).SignedVolume, 1e-9);
    }

    [Fact]
    public void MissingTrianglesAndTinyGapsAreClosed()
    {
        var repaired = MeshRepair.Repair(Without(Cube(10), 3, 8, 0));
        Assert.True(IsWatertight(repaired));
        Assert.Equal(1000, repaired.SignedVolume, 1e-9);

        // All triangles round one point of a fine ball: a six-sided gap of about a hundredth of its size.
        var ball = Ball(50, 400, 200);
        var point = 1 + 99 * 400 + 7;
        var around = Enumerable.Range(0, ball.TriangleCount).Where(t => ball.Indices.GetRange(t * 3, 3).Contains(point)).ToArray();
        Assert.Equal(6, around.Length);
        var patched = MeshRepair.Repair(Without(ball, around));
        Assert.True(IsWatertight(patched));
        Assert.Equal(ball.TriangleCount - 2, patched.TriangleCount);
        Assert.Equal(ball.SignedVolume, patched.SignedVolume, ball.SignedVolume * 1e-5);
    }

    [Fact]
    public void WhatMayBeMeantIsLeft()
    {
        // A box without a lid, a sheet, and a lone triangle.
        Assert.Equal(10, MeshRepair.Repair(Without(Cube(10), 2, 3)).TriangleCount);
        var sheet = new Mesh { Vertices = [default, new Vec3(1, 0, 0), new Vec3(1, 1, 0), new Vec3(0, 1, 0)], Indices = [0, 1, 2, 0, 2, 3] };
        Assert.Equal(2, MeshRepair.Repair(sheet).TriangleCount);
        Assert.Equal(1, MeshRepair.Repair(Without(sheet, 0)).TriangleCount);
        // Two cubes that share an edge: four triangles meet there.
        var touching = Join(Cube(1), Box(new Vec3(1, 1, 0), new Vec3(1, 1, 1)));
        var repaired = MeshRepair.Repair(touching);
        Assert.Equal(24, repaired.TriangleCount);
        Assert.Equal(2, repaired.SignedVolume, 1e-9);
        // A Möbius strip has no outside.
        var strip = new Mesh();
        for (var i = 0; i < 12; i++)
        {
            var (sin, cos) = Math.SinCos(i * Math.PI / 6);
            var (sinHalf, cosHalf) = Math.SinCos(i * Math.PI / 12);
            foreach (var side in new[] { -1, 1 }) strip.Vertices.Add(new Vec3((5 + side * cosHalf) * cos, (5 + side * cosHalf) * sin, side * sinHalf));
        }
        for (var i = 0; i < 12; i++)
        {
            int a = i * 2, b = a + 1, c = i == 11 ? 1 : a + 2, d = i == 11 ? 0 : a + 3;
            strip.Indices.AddRange([a, b, c, b, d, c]);
        }
        Assert.Equal(24, MeshRepair.Repair(strip).TriangleCount);
    }

    [Fact]
    public void PointsThatAreNowhereAreDropped()
    {
        var cube = Cube(10);
        cube.Vertices.Add(new Vec3(double.NaN, 0, 0));
        cube.AddTriangle(0, 1, 8);
        Assert.Equal(12, MeshRepair.Repair(cube).TriangleCount);
        Assert.Equal(0, MeshRepair.Repair(new Mesh { Vertices = [default], Indices = [0, 0, 0] }).TriangleCount);
    }
}
