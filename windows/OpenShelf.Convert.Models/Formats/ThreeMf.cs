using System.Globalization;
using System.IO.Compression;
using System.Xml;

namespace OpenShelf.Convert.Models;

/// <summary>3MF: a zip of XML. Handles units, placements, objects made of other objects, and the production extension that
/// Bambu Studio, OrcaSlicer and Creality Print use to keep each object in a model file of its own.</summary>
internal static class ThreeMfReader
{
    private const string Production = "http://schemas.microsoft.com/3dmanufacturing/production/2015/06";
    private const string ModelRelation = "http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel";
    /// <summary>A few small objects can refer to each other until they describe more triangles than any PC holds.</summary>
    private const long MaxTriangles = 200_000_000, MaxPlacements = 1_000_000;

    private readonly record struct Reference(string Part, string Id, Affine Transform);

    private sealed class Item
    {
        public string? Name { get; init; }
        /// <summary>False for supports and for the modifier and negative shapes slicers store next to the model.</summary>
        public bool IsModel { get; init; } = true;
        public Mesh? Mesh { get; set; }
        public List<Reference> Components { get; } = [];
    }

    private sealed class Part
    {
        public Dictionary<string, Item> Objects { get; } = [];
        public List<Reference> Build { get; } = [];
    }

    public static List<Mesh> Read(string path, ReadContext context)
    {
        using var zip = ZipFile.OpenRead(path);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries) entries.TryAdd(Normal(entry.FullName), entry);
        var root = RootPart(entries);
        var parts = new Dictionary<string, Part>(StringComparer.OrdinalIgnoreCase);
        Part Load(string name)
        {
            if (parts.TryGetValue(name, out var part)) return part;
            if (!entries.TryGetValue(name, out var entry)) throw new InvalidDataException("A part of the 3MF is missing.");
            using var stream = entry.Open();
            return parts[name] = ReadPart(stream, name, context);
        }

        var main = Load(root);
        var build = main.Build;
        if (build.Count == 0)
        {
            // Nothing placed: take every object that isn't a piece of another one.
            var pieces = main.Objects.Values.SelectMany(o => o.Components).Where(c => string.Equals(c.Part, root, StringComparison.OrdinalIgnoreCase)).Select(c => c.Id).ToHashSet();
            build = main.Objects.Keys.Where(id => !pieces.Contains(id)).Select(id => new Reference(root, id, Affine.Identity)).ToList();
        }

        var result = new List<Mesh>();
        long total = 0, placements = 0;
        var inside = new List<(string, string)>();
        void Place(Reference reference, Affine outer, string? name, bool modelsOnly)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var key = (reference.Part.ToLowerInvariant(), reference.Id);
            if (inside.Contains(key) || ++placements > MaxPlacements) throw new InvalidDataException("3MF objects contain each other.");
            if (!Load(reference.Part).Objects.TryGetValue(reference.Id, out var item)) throw new InvalidDataException("A 3MF object is missing.");
            if (modelsOnly && !item.IsModel) return;
            var placed = reference.Transform.Then(outer);
            name = item.Name ?? name;
            if (item.Mesh is { } mesh)
            {
                total += mesh.TriangleCount;
                if (total > MaxTriangles) throw new InvalidDataException("Too many triangles.");
                result.Add(mesh.Transformed(placed, name));
            }
            inside.Add(key);
            foreach (var component in item.Components) Place(component, placed, name, modelsOnly);
            inside.RemoveAt(inside.Count - 1);
        }

        foreach (var item in build) Place(item, Affine.Identity, null, modelsOnly: true);
        // A file of nothing but such shapes still holds something to convert.
        if (result.Count == 0)
            foreach (var item in build) Place(item, Affine.Identity, null, modelsOnly: false);
        return result;
    }

    private static string Normal(string name) => name.Replace('\\', '/').TrimStart('/');

    /// <summary>The model the package names as its main one, or the usual place.</summary>
    private static string RootPart(Dictionary<string, ZipArchiveEntry> entries)
    {
        if (entries.TryGetValue("_rels/.rels", out var relations))
        {
            using var stream = relations.Open();
            using var xml = XmlReader.Create(stream, Settings);
            while (xml.Read())
                if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "Relationship" && xml.GetAttribute("Type") == ModelRelation
                    && xml.GetAttribute("Target") is { } target && entries.ContainsKey(Normal(target)))
                    return Normal(target);
        }
        if (entries.ContainsKey("3D/3dmodel.model")) return "3D/3dmodel.model";
        return entries.Keys.Where(name => name.EndsWith(".model", StringComparison.OrdinalIgnoreCase)).OrderBy(name => name.Length).FirstOrDefault()
            ?? throw new InvalidDataException("No model in the 3MF.");
    }

    internal static XmlReaderSettings Settings => new()
        { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreWhitespace = true, IgnoreProcessingInstructions = true };

    private static Part ReadPart(Stream stream, string name, ReadContext context)
    {
        var part = new Part();
        var unit = 1.0;
        Item? item = null;
        Mesh? mesh = null;
        using var xml = XmlReader.Create(stream, Settings);
        while (xml.Read())
        {
            if (xml.NodeType == XmlNodeType.EndElement && xml.LocalName == "object") { item = null; mesh = null; }
            if (xml.NodeType != XmlNodeType.Element) continue;
            switch (xml.LocalName)
            {
                case "vertex" when mesh is not null:
                    context.Tick();
                    mesh.Vertices.Add(new Vec3(Number(xml, "x"), Number(xml, "y"), Number(xml, "z")) * unit);
                    break;
                case "triangle" when mesh is not null:
                    context.Tick();
                    int a = Integer(xml, "v1"), b = Integer(xml, "v2"), c = Integer(xml, "v3"), count = mesh.Vertices.Count;
                    if ((uint)a >= count || (uint)b >= count || (uint)c >= count) throw new InvalidDataException("A triangle uses a point that isn’t there.");
                    mesh.AddTriangle(a, b, c);
                    break;
                case "model":
                    unit = xml.GetAttribute("unit") switch
                    {
                        null or "" or "millimeter" => 1,
                        "micron" => 0.001,
                        "centimeter" => 10,
                        "meter" => 1000,
                        "inch" => 25.4,
                        "foot" => 304.8,
                        _ => throw new InvalidDataException("Unknown 3MF unit."),
                    };
                    break;
                case "object":
                    item = new Item
                    {
                        Name = xml.GetAttribute("name") is { Length: > 0 } text ? text : null,
                        IsModel = xml.GetAttribute("type") is null or "" or "model" or "surface" or "solidsupport",
                    };
                    part.Objects[xml.GetAttribute("id") ?? throw new InvalidDataException("A 3MF object has no number.")] = item;
                    if (xml.IsEmptyElement) item = null;
                    break;
                case "mesh" when item is not null:
                    mesh = item.Mesh = new Mesh(item.Name);
                    break;
                case "component" when item is not null:
                    item.Components.Add(Refer(xml, name, unit));
                    break;
                case "item":
                    part.Build.Add(Refer(xml, name, unit));
                    break;
            }
        }
        return part;
    }

    private static Reference Refer(XmlReader xml, string here, double unit) => new(
        xml.GetAttribute("path", Production) is { Length: > 0 } path ? Normal(path) : here,
        xml.GetAttribute("objectid") ?? throw new InvalidDataException("A 3MF item has no object."),
        Placement(xml.GetAttribute("transform"), unit));

    /// <summary>Twelve numbers: where the X, Y and Z axes go, then the move, which is in the file's unit.</summary>
    private static Affine Placement(string? text, double unit)
    {
        if (string.IsNullOrWhiteSpace(text)) return Affine.Identity;
        var n = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => double.Parse(word, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
        if (n.Length != 12 || !n.All(double.IsFinite)) throw new InvalidDataException("A 3MF placement is damaged.");
        return new Affine(new Vec3(n[0], n[1], n[2]), new Vec3(n[3], n[4], n[5]), new Vec3(n[6], n[7], n[8]), new Vec3(n[9], n[10], n[11]) * unit);
    }

    private static double Number(XmlReader xml, string name) =>
        double.Parse(xml.GetAttribute(name) ?? throw new InvalidDataException($"A point has no {name}."), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static int Integer(XmlReader xml, string name) =>
        int.Parse(xml.GetAttribute(name) ?? throw new InvalidDataException($"A triangle has no {name}."), NumberStyles.Integer, CultureInfo.InvariantCulture);
}

/// <summary>Writes plain core 3MF in millimetres, one object per mesh, all where they were.</summary>
internal static class ThreeMfWriter
{
    private const string ContentTypes = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="model" ContentType="application/vnd.ms-package.3dmanufacturing-3dmodel+xml"/></Types>
        """;
    private const string Relations = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Target="/3D/3dmodel.model" Id="rel0" Type="http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel"/></Relationships>
        """;

    public static void Write(Stream stream, IReadOnlyList<Mesh> meshes, WriteContext context)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        void Text(string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
        Text("[Content_Types].xml", ContentTypes);
        Text("_rels/.rels", Relations);

        using var part = zip.CreateEntry("3D/3dmodel.model", CompressionLevel.Fastest).Open();
        using var output = new Utf8Output(part);
        output.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<model unit=\"millimeter\" xml:lang=\"en-US\" xmlns=\"http://schemas.microsoft.com/3dmanufacturing/core/2015/02\">\n"u8)
            .Write("<metadata name=\"Application\">ShiftDrop</metadata>\n<resources>\n"u8);
        for (var number = 0; number < meshes.Count; number++)
        {
            var mesh = meshes[number];
            output.Write("<object id=\""u8).Number(number + 1).Write("\" type=\"model\""u8);
            if (mesh.Name is { Length: > 0 } name) output.Write(" name=\""u8).Write(Escaped(name)).Write("\""u8);
            output.Write("><mesh><vertices>\n"u8);
            foreach (var v in mesh.Vertices)
                output.Write("<vertex x=\""u8).Number(v.X).Write("\" y=\""u8).Number(v.Y).Write("\" z=\""u8).Number(v.Z).Write("\"/>\n"u8);
            output.Write("</vertices><triangles>\n"u8);
            for (var i = 0; i < mesh.Indices.Count; i += 3)
            {
                output.Write("<triangle v1=\""u8).Number(mesh.Indices[i]).Write("\" v2=\""u8).Number(mesh.Indices[i + 1]).Write("\" v3=\""u8).Number(mesh.Indices[i + 2]).Write("\"/>\n"u8);
                if (i % 12288 == 0) context.Advance(4096);
            }
            output.Write("</triangles></mesh></object>\n"u8);
        }
        output.Write("</resources>\n<build>\n"u8);
        for (var number = 0; number < meshes.Count; number++) output.Write("<item objectid=\""u8).Number(number + 1).Write("\"/>\n"u8);
        output.Write("</build>\n</model>\n"u8);
    }

    private static string Escaped(string name) =>
        System.Security.SecurityElement.Escape(new string(name.Where(c => XmlConvert.IsXmlChar(c) && !char.IsControl(c)).ToArray()));
}
