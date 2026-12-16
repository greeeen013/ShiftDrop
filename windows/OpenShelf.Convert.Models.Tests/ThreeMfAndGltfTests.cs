using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using static OpenShelf.Convert.Models.Tests.Shapes;

namespace OpenShelf.Convert.Models.Tests;

public class ThreeMfTests
{
    private const string Core = "http://schemas.microsoft.com/3dmanufacturing/core/2015/02";
    private const string Production = "http://schemas.microsoft.com/3dmanufacturing/production/2015/06";
    private const string Relations = "<?xml version=\"1.0\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Target=\"/3D/3dmodel.model\" Id=\"rel-1\" Type=\"http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel\"/></Relationships>";

    private static string Model(string resources, string build, string unit = "millimeter") =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><model unit=\"{unit}\" xmlns=\"{Core}\" xmlns:p=\"{Production}\" requiredextensions=\"p\"><resources>{resources}</resources><build>{build}</build></model>";

    private static string Object(int id, Mesh mesh, string attributes = "type=\"model\"")
    {
        var text = new StringBuilder($"<object id=\"{id}\" {attributes}><mesh><vertices>");
        foreach (var v in mesh.Vertices) text.Append(FormattableString.Invariant($"<vertex x=\"{v.X}\" y=\"{v.Y}\" z=\"{v.Z}\"/>"));
        text.Append("</vertices><triangles>");
        for (var i = 0; i < mesh.Indices.Count; i += 3) text.Append($"<triangle v1=\"{mesh.Indices[i]}\" v2=\"{mesh.Indices[i + 1]}\" v3=\"{mesh.Indices[i + 2]}\" paint_color=\"4\"/>");
        return text.Append("</triangles></mesh></object>").ToString();
    }

    [Theory]
    [InlineData("micron", 0.001), InlineData("millimeter", 1), InlineData("centimeter", 10), InlineData("inch", 25.4), InlineData("foot", 304.8), InlineData("meter", 1000)]
    public void UnitsApplyToPointsAndPlacements(string unit, double factor)
    {
        using var czech = new CzechCulture();
        using var temp = new TempDir();
        var path = temp.Zip("a.3mf", ("_rels/.rels", Relations), ("3D/3dmodel.model", Model(Object(1, Cube(1.5)), "<item objectid=\"1\" transform=\"1 0 0 0 1 0 0 0 1 2.5 0 -1\"/>", unit)));
        var read = Assert.Single(ModelFiles.Read(path));
        AssertClose(new Vec3(2.5, 0, -1) * factor, read.Bounds.Min, factor * 1e-9);
        AssertClose(new Vec3(4, 1.5, 0.5) * factor, read.Bounds.Max, factor * 1e-9);
    }

    [Fact]
    public void ComponentsArePlacedInsideTheirPlacedObject()
    {
        using var temp = new TempDir();
        // Object 3 holds the box twice, the second turned 90 degrees about Z and lifted; the build then moves and doubles all of it.
        var resources = Object(1, Box(default, new Vec3(1, 2, 3)), "type=\"model\" name=\"Leg\"")
            + "<object id=\"3\" type=\"model\"><components><component objectid=\"1\"/><component objectid=\"1\" transform=\"0 1 0 -1 0 0 0 0 1 0 0 10\"/></components></object>";
        var path = temp.Zip("a.3mf", ("3D/3dmodel.model", Model(resources, "<item objectid=\"3\" transform=\"2 0 0 0 2 0 0 0 2 100 0 0\"/>")));
        var read = ModelFiles.Read(path);
        Assert.Equal(2, read.Count);
        Assert.Equal("Leg", read[0].Name);
        AssertClose(new Vec3(100, 0, 0), read[0].Bounds.Min);
        AssertClose(new Vec3(102, 4, 6), read[0].Bounds.Max);
        AssertClose(new Vec3(96, 0, 20), read[1].Bounds.Min);
        AssertClose(new Vec3(100, 2, 26), read[1].Bounds.Max);
        Assert.Equal(2 * 6 * 8, Volume(read), 1e-9);
    }

    [Fact]
    public void AMirroredObjectStaysRightSideOut()
    {
        using var temp = new TempDir();
        var path = temp.Zip("a.3mf", ("3D/3dmodel.model", Model(Object(1, Cube(2)), "<item objectid=\"1\" transform=\"-1 0 0 0 1 0 0 0 1 0 0 0\"/>")));
        Assert.Equal(8, Volume(ModelFiles.Read(path)), 1e-9);
    }

    /// <summary>The layout Bambu Studio, OrcaSlicer and Creality Print save: the main model only refers to objects in parts of their own.</summary>
    [Fact]
    public void ReadsObjectsFromOtherParts()
    {
        using var temp = new TempDir();
        var main = Model("<object id=\"8\" p:UUID=\"00000001-61cb-4c03-9d28-80fed5dfa1dc\" type=\"model\"><components>"
                + "<component p:path=\"/3D/Objects/object_1.model\" objectid=\"1\" p:UUID=\"00010000-b206-40ff-9872-83e8017abed1\" transform=\"1 0 0 0 1 0 0 0 1 0 0 5\"/>"
                + "<component p:path=\"/3D/Objects/object_1.model\" objectid=\"2\" transform=\"1 0 0 0 1 0 0 0 1 20 0 5\"/></components></object>",
            "<item objectid=\"8\" p:UUID=\"0000000a-b1ec-4553-aec9-835e5b724bb4\" transform=\"1 0 0 0 1 0 0 0 1 128 128 0\" printable=\"1\"/>");
        var part = Model(Object(1, Cube(10)) + Object(2, Cube(4), "type=\"other\""), "");
        var path = temp.Zip("plate.3mf", ("[Content_Types].xml", "<x/>"), ("_rels/.rels", Relations), ("3D/3dmodel.model", main),
            ("3D/Objects/object_1.model", part), ("Metadata/model_settings.config", "<config/>"));
        // The second is a modifier volume, which isn't part of the print.
        var only = Assert.Single(ModelFiles.Read(path));
        AssertClose(new Vec3(128, 128, 5), only.Bounds.Min);
        AssertClose(new Vec3(138, 138, 15), only.Bounds.Max);
    }

    [Fact]
    public void ObjectsNobodyPlacedAreStillRead()
    {
        using var temp = new TempDir();
        var path = temp.Zip("a.3mf", ("3D/3dmodel.model", Model(Object(1, Cube(2)) + "<object id=\"2\"><components><component objectid=\"1\"/></components></object>", "")));
        Assert.Single(ModelFiles.Read(path));
        path = temp.Zip("b.3mf", ("3D/3dmodel.model", Model(Object(1, Cube(2), "type=\"support\""), "<item objectid=\"1\"/>")));
        Assert.Single(ModelFiles.Read(path));
    }

    [Theory]
    [InlineData("<object id=\"1\"><components><component objectid=\"2\"/></components></object><object id=\"2\"><components><component objectid=\"1\"/></components></object>")]
    [InlineData("<object id=\"1\"><components><component objectid=\"9\"/></components></object>")]
    [InlineData("<object id=\"1\"><mesh><vertices><vertex x=\"0\" y=\"0\" z=\"0\"/></vertices><triangles><triangle v1=\"0\" v2=\"1\" v3=\"2\"/></triangles></mesh></object>")]
    public void CirclesAndMissingPiecesAreDamage(string resources)
    {
        using var temp = new TempDir();
        var path = temp.Zip("a.3mf", ("3D/3dmodel.model", Model(resources, "<item objectid=\"1\"/>")));
        Assert.Contains("is damaged", Assert.Throws<ConversionException>(() => ModelFiles.Read(path)).Message);
    }

    [Fact]
    public void WritesAPackageSlicersAccept()
    {
        using var czech = new CzechCulture();
        using var temp = new TempDir();
        ModelFiles.Write(temp.Combine("a.3mf"), OutputFormat.ThreeMf, [Cube(1.5, "A \"b\" <c>\n")]);
        using var zip = ZipFile.OpenRead(temp.Combine("a.3mf"));
        Assert.Equal(["[Content_Types].xml", "_rels/.rels", "3D/3dmodel.model"], zip.Entries.Select(e => e.FullName));
        foreach (var entry in zip.Entries) using (var stream = entry.Open()) XDocument.Load(stream);
        using var part = zip.GetEntry("3D/3dmodel.model")!.Open();
        var model = XDocument.Load(part).Root!;
        XNamespace core = Core;
        Assert.Equal(core + "model", model.Name);
        Assert.Equal("millimeter", model.Attribute("unit")!.Value);
        var item = Assert.Single(model.Element(core + "build")!.Elements());
        var body = Assert.Single(model.Element(core + "resources")!.Elements());
        Assert.Equal(body.Attribute("id")!.Value, item.Attribute("objectid")!.Value);
        Assert.Equal("A \"b\" <c>", body.Attribute("name")!.Value);
        Assert.Equal(8, body.Descendants(core + "vertex").Count());
        Assert.Contains(body.Descendants(core + "vertex"), v => v.Attribute("x")!.Value == "1.5");
    }
}

public class GltfTests
{
    /// <summary>A GLB of the cube: 16-bit indices, then float positions 16 bytes apart.</summary>
    private static (string Json, byte[] Data) CubeGltf(double size, string nodes, string extra = "", string buffer = "")
    {
        var cube = Cube(size);
        var data = new byte[36 * 2 + 8 * 16];
        for (var i = 0; i < 36; i++) BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)cube.Indices[i]);
        for (var i = 0; i < 8; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(72 + i * 16), (float)cube.Vertices[i].X);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(76 + i * 16), (float)cube.Vertices[i].Y);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(80 + i * 16), (float)cube.Vertices[i].Z);
        }
        return ($$"""
            {"asset":{"version":"2.0"},{{extra}}"scene":0,"scenes":[{"nodes":[0]}],"nodes":{{nodes}},
             "meshes":[{"name":"Cube","primitives":[{"attributes":{"POSITION":1},"indices":0}]}],
             "accessors":[{"bufferView":0,"componentType":5123,"count":36,"type":"SCALAR"},{"bufferView":1,"componentType":5126,"count":8,"type":"VEC3"}],
             "bufferViews":[{"buffer":0,"byteLength":72},{"buffer":0,"byteOffset":72,"byteLength":128,"byteStride":16}],
             "buffers":[{"byteLength":{{data.Length}}{{buffer}}}]}
            """, data);
    }

    private static byte[] Glb(string json, byte[] data)
    {
        var text = Encoding.UTF8.GetBytes(json.PadRight((Encoding.UTF8.GetByteCount(json) + 3) / 4 * 4));
        var result = new List<byte>("glTF"u8.ToArray());
        result.AddRange(BitConverter.GetBytes(2));
        result.AddRange(BitConverter.GetBytes(12 + 8 + text.Length + 8 + data.Length));
        result.AddRange(BitConverter.GetBytes(text.Length)); result.AddRange("JSON"u8); result.AddRange(text);
        result.AddRange(BitConverter.GetBytes(data.Length)); result.AddRange("BIN\0"u8); result.AddRange(data);
        return [.. result];
    }

    [Fact]
    public void MetresWithYUpBecomeMillimetresWithZUp()
    {
        using var czech = new CzechCulture();
        using var temp = new TempDir();
        // The child stands 0.1 m above its parent, which is moved 1 m along X and turned a quarter about Y.
        var (json, data) = CubeGltf(0.01, """[{"translation":[1,0,0],"rotation":[0,0.70710678118,0,0.70710678118],"children":[1]},{"name":"Part","mesh":0,"translation":[0,0.1,0],"scale":[1,2,1]}]""");
        var read = Assert.Single(ModelFiles.Read(temp.File("a.glb", Glb(json, data))));
        Assert.Equal("Part", read.Name);
        AssertClose(new Vec3(1000, 0, 100), read.Bounds.Min, 1e-3);
        AssertClose(new Vec3(1010, 10, 120), read.Bounds.Max, 1e-3);
        Assert.Equal(2000, read.SignedVolume, 1e-2);
        Assert.True(IsWatertight(read));
    }

    [Fact]
    public void ReadsDataBesideAndInsideTheFile()
    {
        using var temp = new TempDir();
        var (json, data) = CubeGltf(1, """[{"mesh":0}]""", buffer: ",\"uri\":\"my%20data.bin\"");
        var path = temp.File("a.gltf", json);
        Assert.Equal("“a.gltf” needs the file “my data.bin”, which isn’t next to it.", Assert.Throws<ConversionException>(() => ModelFiles.Read(path)).Message);
        temp.File("my data.bin", data);
        Assert.Equal(1e9, Volume(ModelFiles.Read(path)), 1);
        (json, _) = CubeGltf(1, """[{"mesh":0}]""", buffer: $",\"uri\":\"data:application/octet-stream;base64,{System.Convert.ToBase64String(data)}\"");
        Assert.Equal(1e9, Volume(ModelFiles.Read(temp.File("b.gltf", json))), 1);
        // Nowhere else on the disk or the network.
        foreach (var uri in new[] { "../secret.bin", "C:/Windows/win.ini", "//server/share/x.bin", "https://example.com/x.bin" })
        {
            (json, _) = CubeGltf(1, """[{"mesh":0}]""", buffer: $",\"uri\":\"{uri}\"");
            Assert.Contains("isn’t next to it", Assert.Throws<ConversionException>(() => ModelFiles.Read(temp.File("c.gltf", json))).Message);
        }
    }

    [Fact]
    public void CompressedFilesAndCirclesAreRefused()
    {
        using var temp = new TempDir();
        var (json, data) = CubeGltf(1, """[{"mesh":0}]""", "\"extensionsRequired\":[\"KHR_draco_mesh_compression\"],");
        Assert.Contains("Draco", Assert.Throws<ConversionException>(() => ModelFiles.Read(temp.File("a.glb", Glb(json, data)))).Message);
        (json, data) = CubeGltf(1, """[{"mesh":0,"children":[0,0]}]""");
        Assert.Contains("is damaged", Assert.Throws<ConversionException>(() => ModelFiles.Read(temp.File("b.glb", Glb(json, data)))).Message);
    }
}
