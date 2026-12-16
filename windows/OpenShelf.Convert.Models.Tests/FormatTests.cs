using System.Buffers.Binary;
using System.Text;
using static OpenShelf.Convert.Models.Tests.Shapes;

namespace OpenShelf.Convert.Models.Tests;

public class RoundTripTests
{
    public static TheoryData<OutputFormat> Written => [.. ConversionCatalog.ModelFormats];

    [Theory]
    [MemberData(nameof(Written))]
    public void AnOffCentreBallComesBackTheSame(OutputFormat format)
    {
        using var czech = new CzechCulture();
        using var temp = new TempDir();
        var ball = Ball(12.345678, 48, 24, new Vec3(-30.25, 100.125, 7.5));
        var path = temp.Combine("ball." + format.FileExtension());
        ModelFiles.Write(path, format, [ball]);
        var read = ModelFiles.Read(path);
        AssertSame(ball, read);
        Assert.True(IsWatertight(MeshRepair.Repair(Assert.Single(read))));
    }

    [Theory]
    [MemberData(nameof(Written))]
    public void SeveralObjectsKeepTheirPlaces(OutputFormat format)
    {
        using var temp = new TempDir();
        var path = temp.Combine("two." + format.FileExtension());
        ModelFiles.Write(path, format, [Box(default, new Vec3(1, 2, 3), "Díl & <1>"), Box(new Vec3(10, 0, 0), new Vec3(2, 2, 2), "Second")]);
        var read = ModelFiles.Read(path);
        Assert.Equal(24, read.Sum(m => m.TriangleCount));
        Assert.Equal(6 + 8, Volume(read), 1e-4);
        AssertClose(new Vec3(12, 2, 3), BoundsOf(read).Max);
        if (format is OutputFormat.ThreeMf or OutputFormat.Obj) Assert.Equal(["Díl & <1>", "Second"], read.Select(m => m.Name));
    }

    [Theory]
    [MemberData(nameof(Written))]
    public void TinyAndHugeNumbersSurvive(OutputFormat format)
    {
        using var czech = new CzechCulture();
        using var temp = new TempDir();
        var path = temp.Combine("x." + format.FileExtension());
        ModelFiles.Write(path, format, [Box(new Vec3(-0.00001234, 0, 0), new Vec3(0.00002, 123456.5, 1e-7))]);
        var bounds = BoundsOf(ModelFiles.Read(path));
        Assert.Equal(-0.00001234, bounds.Min.X, 1e-11);
        Assert.Equal(123456.5, bounds.Max.Y, 1e-2);
        Assert.Equal(1e-7, bounds.Max.Z, 1e-13);
    }

    [Fact]
    public void WrittenTextHasDecimalPoints()
    {
        using var czech = new CzechCulture();
        using var temp = new TempDir();
        ModelFiles.Write(temp.Combine("a.obj"), OutputFormat.Obj, [Cube(1.5)]);
        var text = File.ReadAllText(temp.Combine("a.obj"));
        Assert.Contains("v 1.5 1.5 1.5\n", text);
        Assert.DoesNotContain(",", text.Split('\n', 2)[1]);
    }
}

public class StlTests
{
    [Fact]
    public void ReadsTextWithSeveralSolids()
    {
        using var czech = new CzechCulture();
        using var temp = new TempDir();
        var text = Ascii(Cube(2.5), "first part") + Ascii(Box(new Vec3(5, 0, 0), new Vec3(1, 1, 1)), "");
        foreach (var variant in new[] { text, text.Replace("\n", "\r\n"), text.Replace("\n", "\r"), text.ToUpperInvariant(), "﻿" + text })
        {
            var read = ModelFiles.Read(temp.File("a.stl", variant));
            Assert.Equal(2, read.Count);
            Assert.Equal("first part", read[0].Name, ignoreCase: true);
            Assert.Equal(15.625 + 1, Volume(read), 1e-9);
        }
    }

    [Fact]
    public void ReadsNumbersWrittenWithADecimalComma()
    {
        using var temp = new TempDir();
        var read = ModelFiles.Read(temp.File("a.stl", Ascii(Cube(2.5), "x").Replace('.', ',')));
        Assert.Equal(15.625, Volume(read), 1e-9);
    }

    [Fact]
    public void ABinaryFileMayStartWithSolid()
    {
        using var temp = new TempDir();
        ModelFiles.Write(temp.Combine("a.stl"), OutputFormat.Stl, [Cube()]);
        var bytes = File.ReadAllBytes(temp.Combine("a.stl"));
        Assert.Equal(84 + 12 * 50, bytes.Length);
        Assert.False(bytes.AsSpan().StartsWith("solid"u8));
        "solid made by a CAD"u8.CopyTo(bytes);
        AssertSame(Cube(), ModelFiles.Read(temp.File("b.stl", bytes)));
        // Extra bytes at the end are common and harmless.
        AssertSame(Cube(), ModelFiles.Read(temp.File("c.stl", [.. bytes, 0, 0, 0])));
        // So is a count nobody filled in.
        bytes.AsSpan(80, 4).Clear();
        AssertSame(Cube(), ModelFiles.Read(temp.File("d.stl", bytes)));
    }

    [Fact]
    public void NormalsPointOut()
    {
        using var temp = new TempDir();
        ModelFiles.Write(temp.Combine("a.stl"), OutputFormat.Stl, [Cube()]);
        var bytes = File.ReadAllBytes(temp.Combine("a.stl"));
        Assert.Equal(12u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(80)));
        // The first triangle is on the bottom.
        Assert.Equal(-1, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(84 + 8)));
    }

    internal static string Ascii(Mesh mesh, string name)
    {
        var text = new StringBuilder($"solid {name}\n");
        for (var i = 0; i < mesh.Indices.Count; i += 3)
        {
            text.Append("  facet normal 0 0 0\n    outer loop\n");
            for (var c = 0; c < 3; c++)
            {
                var v = mesh.Vertices[mesh.Indices[i + c]];
                text.Append(FormattableString.Invariant($"      vertex {v.X:e6} {v.Y:0.0###} {v.Z:R}\n"));
            }
            text.Append("    endloop\n  endfacet\n");
        }
        return text.Append($"endsolid {name}\n").ToString();
    }
}

public class ObjTests
{
    private const string CubePoints = "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nv 0 0 1\nv 1 0 1\nv 1 1 1\nv 0 1 1\n";

    [Theory]
    [InlineData("f 1 4 3 2\nf 5 6 7 8\nf 1 2 6 5\nf 2 3 7 6\nf 3 4 8 7\nf 4 1 5 8\n")]
    [InlineData("f -8 -5 -6 -7\nf -4 -3 -2 -1\nf -8 -7 -3 -4\nf -7 -6 -2 -3\nf -6 -5 -1 -2\nf -5 -8 -4 -1\n")]
    [InlineData("f 1/1/1 4//1 3/1 2\nf 5 6 7 8 # top\nf 1 2 6 5\nf 2 3 7 6\nf 3 4 \\\n8 7\nf 4 1 5 8\n")]
    public void ReadsPolygonsAndEveryWayOfNumbering(string faces)
    {
        using var temp = new TempDir();
        var read = ModelFiles.Read(temp.File("a.obj", "# comment\nmtllib a.mtl\n" + CubePoints + "vt 0 0\nvn 0 0 1\nusemtl red\ns 1\n" + faces));
        Assert.Equal(12, Assert.Single(read).TriangleCount);
        Assert.Equal(1, Volume(read), 1e-9);
        Assert.True(IsWatertight(read[0]));
    }

    [Fact]
    public void ObjectsTakeOnlyTheirOwnPoints()
    {
        using var temp = new TempDir();
        var read = ModelFiles.Read(temp.File("a.obj", CubePoints + "v 9 9 9\no one\nf 1 2 3\nf 1 3 4\no empty\no two\nf 3 4 9\n"));
        Assert.Equal(["one", "two"], read.Select(m => m.Name));
        Assert.Equal([4, 3], read.Select(m => m.Vertices.Count));
        AssertClose(new Vec3(9, 9, 9), read[1].Bounds.Max);
    }

    [Fact]
    public void CutsDentedPolygonsAlongTheirShape()
    {
        using var temp = new TempDir();
        // An L and an arrowhead: a fan from the first corner would leave the outline.
        var l = Assert.Single(ModelFiles.Read(temp.File("l.obj", "v 2 1 0\nv 1 1 0\nv 1 3 0\nv 0 3 0\nv 0 0 0\nv 2 0 0\nf 1 2 3 4 5 6\n")));
        Assert.Equal(4, l.TriangleCount);
        Assert.Equal(4, Area(l), 1e-9);
        var arrow = Assert.Single(ModelFiles.Read(temp.File("v.obj", "v 0 0 0\nv 2 -2 0\nv 0 3 0\nv -2 -2 0\nf 2 3 4 1\nf 1 2 3 4\n")));
        Assert.Equal(2 * 6, Area(arrow), 1e-9);
    }

    private static double Area(Mesh mesh)
    {
        double sum = 0;
        for (var i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            sum += Vec3.Cross(mesh.Vertices[mesh.Indices[i + 1]] - a, mesh.Vertices[mesh.Indices[i + 2]] - a).Length / 2;
        }
        return sum;
    }
}

public class PlyAndOffTests
{
    private const string Header = "element vertex 8\nproperty double x\nproperty double y\nproperty double z\nproperty uchar red\nelement junk 1\nproperty list uchar short values\nelement face 6\nproperty uchar flag\nproperty list uchar uint vertex_index\nend_header\n";
    private static readonly int[][] Quads = [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]];

    [Fact]
    public void ReadsTextPly()
    {
        using var czech = new CzechCulture();
        using var temp = new TempDir();
        var text = new StringBuilder("ply\nformat ascii 1.0\ncomment hi\n" + Header);
        foreach (var v in Cube(2.5).Vertices) text.Append(FormattableString.Invariant($"{v.X} {v.Y} {v.Z} 255\n"));
        text.Append("3 1 2 3\n");
        foreach (var quad in Quads) text.Append($"7 4 {string.Join(' ', quad)}\n");
        AssertSame(Cube(2.5), ModelFiles.Read(temp.File("a.ply", text.ToString())));
        AssertSame(Cube(2.5), ModelFiles.Read(temp.File("b.ply", text.Replace("\n", "\r\n").ToString())));
    }

    [Theory]
    [InlineData(true, "\n"), InlineData(false, "\n"), InlineData(true, "\r\n"), InlineData(false, "\r\n")]
    public void ReadsBinaryPlyOfBothKinds(bool little, string newLine)
    {
        using var temp = new TempDir();
        var bytes = new List<byte>(Encoding.ASCII.GetBytes($"ply\nformat binary_{(little ? "little" : "big")}_endian 1.0\n{Header}".Replace("\n", newLine)));
        void Put(byte[] value) => bytes.AddRange(little ? value : value.Reverse());
        foreach (var v in Cube(2.5).Vertices)
        {
            // The first number starts with a byte that looks like a line feed.
            Put(BitConverter.GetBytes(v.X)); Put(BitConverter.GetBytes(v.Y)); Put(BitConverter.GetBytes(v.Z));
            bytes.Add(10);
        }
        bytes.Add(2); Put(BitConverter.GetBytes((short)5)); Put(BitConverter.GetBytes((short)6));
        foreach (var quad in Quads)
        {
            bytes.Add(7);
            bytes.Add(4);
            foreach (var i in quad) Put(BitConverter.GetBytes(i));
        }
        AssertSame(Cube(2.5), ModelFiles.Read(temp.File("a.ply", [.. bytes])));
        Assert.Contains("damaged", Assert.Throws<ConversionException>(() => ModelFiles.Read(temp.File("b.ply", [.. bytes[..^5]]))).Message);
    }

    [Theory]
    [InlineData("OFF\n# a cube\n8 6 0\n"), InlineData("OFF 8 6 0\n"), InlineData("COFF\n8 6 12\n")]
    public void ReadsOff(string header)
    {
        using var temp = new TempDir();
        var text = new StringBuilder(header);
        foreach (var v in Cube(3).Vertices) text.Append(FormattableString.Invariant($"{v.X} {v.Y} {v.Z}{(header[0] == 'C' ? " 0.5 0.5 0.5 1" : "")}\n"));
        foreach (var quad in Quads) text.Append($"4  {string.Join(' ', quad)} 255 0 0\n\n");
        AssertSame(Cube(3), ModelFiles.Read(temp.File("a.off", text.ToString())));
    }

    [Fact]
    public void APointCloudHasNothingToConvert()
    {
        using var temp = new TempDir();
        var error = Assert.Throws<ConversionException>(() => ModelFiles.Read(temp.File("scan.ply", "ply\nformat ascii 1.0\nelement vertex 1\nproperty float x\nproperty float y\nproperty float z\nend_header\n1 2 3\n")));
        Assert.Equal("“scan.ply” has no 3D surface to convert.", error.Message);
    }
}

public class AmfTests
{
    [Fact]
    public void ReadsUnitsNamesAndPlacements()
    {
        using var czech = new CzechCulture();
        using var temp = new TempDir();
        var text = new StringBuilder("<?xml version=\"1.0\"?><amf unit=\"inch\"><object id=\"7\"><metadata type=\"name\">Bracket</metadata><mesh><vertices>");
        foreach (var v in Cube(1.5).Vertices) text.Append(FormattableString.Invariant($"<vertex><coordinates><x>{v.X}</x><y>{v.Y}</y><z>{v.Z}</z></coordinates></vertex>"));
        text.Append("</vertices><volume>");
        for (var i = 0; i < 36; i += 3) text.Append($"<triangle><v1>{Cube().Indices[i]}</v1><v2>{Cube().Indices[i + 1]}</v2><v3>{Cube().Indices[i + 2]}</v3></triangle>");
        text.Append("</volume></mesh></object>");
        var plain = Assert.Single(ModelFiles.Read(temp.File("a.amf", text + "</amf>")));
        Assert.Equal("Bracket", plain.Name);
        AssertSame(Cube(1.5 * 25.4), [plain]);
        AssertSame(Cube(1.5 * 25.4), ModelFiles.Read(temp.Zip("b.amf", ("b.amf", text + "</amf>"))));

        var placed = ModelFiles.Read(temp.File("c.amf", text + "<constellation id=\"8\"><instance objectid=\"7\"><deltax>2</deltax><rz>90</rz></instance><instance objectid=\"7\"/></constellation></amf>"));
        Assert.Equal(2, placed.Count);
        AssertClose(new Vec3(0.5 * 25.4, 0, 0), placed[0].Bounds.Min);
        AssertClose(new Vec3(2 * 25.4, 1.5 * 25.4, 1.5 * 25.4), placed[0].Bounds.Max);
    }
}

public class BrokenFileTests
{
    public static TheoryData<string> Extensions => ["stl", "obj", "ply", "3mf", "amf", "off", "glb", "gltf"];

    [Theory]
    [MemberData(nameof(Extensions))]
    public void AnEmptyFileSaysSo(string extension)
    {
        using var temp = new TempDir();
        Assert.Equal($"“a.{extension}” is empty.", Assert.Throws<ConversionException>(() => ModelFiles.Read(temp.File("a." + extension, ""))).Message);
    }

    [Theory]
    [MemberData(nameof(Extensions))]
    public void NonsenseIsAClearError(string extension)
    {
        using var temp = new TempDir();
        var noise = new byte[5000];
        new Random(1).NextBytes(noise);
        foreach (var bytes in new[] { noise, "{\"a\":1}"u8.ToArray(), "hello"u8.ToArray(), [0], "<a><b></a>"u8.ToArray(), "PK\u0003\u0004nothing"u8.ToArray() })
        {
            var error = Assert.Throws<ConversionException>(() => ModelFiles.Read(temp.File("a." + extension, bytes)));
            Assert.Matches("is damaged|has no 3D surface", error.Message);
        }
    }

    [Theory]
    [MemberData(nameof(RoundTripTests.Written), MemberType = typeof(RoundTripTests))]
    public void ACutOffFileIsDamaged(OutputFormat format)
    {
        using var temp = new TempDir();
        var path = temp.Combine("a." + format.FileExtension());
        ModelFiles.Write(path, format, [Ball(5, 30, 20)]);
        var bytes = File.ReadAllBytes(path);
        // An OBJ cut off in the middle of a face number can still be a valid, shorter OBJ; cut it inside the points instead.
        var cut = format == OutputFormat.Obj ? Encoding.UTF8.GetString(bytes).Replace("\nf 2 ", "\nf 99999 ") is var text ? Encoding.UTF8.GetBytes(text) : [] : bytes[..(bytes.Length / 2)];
        var error = Assert.Throws<ConversionException>(() => ModelFiles.Read(temp.File("b." + format.FileExtension(), cut)));
        Assert.Contains("is damaged", error.Message);
    }

    [Fact]
    public void ATextStlCutInATriangleIsDamaged()
    {
        using var temp = new TempDir();
        var text = StlTests.Ascii(Cube(), "x");
        Assert.Contains("is damaged", Assert.Throws<ConversionException>(() => ModelFiles.Read(temp.File("a.stl", text[..text.LastIndexOf("vertex", StringComparison.Ordinal)]))).Message);
    }

    [Fact]
    public void CancellingStopsReading()
    {
        using var temp = new TempDir();
        ModelFiles.Write(temp.Combine("a.stl"), OutputFormat.Stl, [Cube()]);
        Assert.ThrowsAny<OperationCanceledException>(() => ModelFiles.Read(temp.Combine("a.stl"), null, new CancellationToken(true)));
    }
}
