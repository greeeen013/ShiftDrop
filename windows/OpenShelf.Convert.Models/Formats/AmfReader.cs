using System.Globalization;
using System.IO.Compression;
using System.Xml;

namespace OpenShelf.Convert.Models;

/// <summary>AMF: XML, plain or zipped, with units and optional placements (a "constellation").</summary>
internal static class AmfReader
{
    private sealed record Instance(string Object, Vec3 Move, Vec3 Turn);

    public static List<Mesh> Read(string path, ReadContext context)
    {
        using var file = context.Open(path);
        var zipped = file.ReadByte() == 'P' && file.ReadByte() == 'K';
        file.Position = 0;
        if (!zipped) return Read(file, context);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".amf", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("No model in the AMF.");
        using var inner = entry.Open();
        return Read(inner, context);
    }

    private static List<Mesh> Read(Stream stream, ReadContext context)
    {
        var objects = new Dictionary<string, Mesh>();
        var instances = new List<Instance>();
        var unit = 1.0;
        Mesh? mesh = null;
        string? instanceOf = null, element = null;
        var numbers = new Dictionary<string, double>();
        double N(string name) => numbers.GetValueOrDefault(name);
        void EndInstance()
        {
            if (instanceOf is not null) instances.Add(new Instance(instanceOf, new Vec3(N("deltax"), N("deltay"), N("deltaz")) * unit, new Vec3(N("rx"), N("ry"), N("rz"))));
        }
        using var xml = XmlReader.Create(stream, ThreeMfReader.Settings);
        while (xml.Read())
        {
            switch (xml.NodeType)
            {
                case XmlNodeType.Element:
                    element = xml.LocalName;
                    switch (element)
                    {
                        case "amf":
                            unit = xml.GetAttribute("unit")?.ToLowerInvariant() switch
                            {
                                null or "" or "millimeter" or "mm" => 1,
                                "micron" or "micrometer" => 0.001,
                                "meter" => 1000,
                                "inch" => 25.4,
                                "feet" or "foot" => 304.8,
                                _ => throw new InvalidDataException("Unknown AMF unit."),
                            };
                            break;
                        case "object":
                            mesh = objects[xml.GetAttribute("id") ?? objects.Count.ToString(CultureInfo.InvariantCulture)] = new Mesh();
                            break;
                        case "metadata" when mesh is { Vertices.Count: 0 } && xml.GetAttribute("type") == "name":
                            element = "name";
                            break;
                        case "instance":
                            instanceOf = xml.GetAttribute("objectid");
                            numbers.Clear();
                            if (xml.IsEmptyElement) EndInstance();
                            break;
                        case "vertex" or "triangle":
                            numbers.Clear();
                            break;
                    }
                    break;
                case XmlNodeType.Text when element == "name":
                    mesh!.Name = xml.Value.Trim();
                    break;
                case XmlNodeType.Text when element is "x" or "y" or "z" or "v1" or "v2" or "v3" or "deltax" or "deltay" or "deltaz" or "rx" or "ry" or "rz":
                    numbers[element] = double.Parse(xml.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                    break;
                case XmlNodeType.EndElement:
                    element = null;
                    switch (xml.LocalName)
                    {
                        case "vertex" when mesh is not null:
                            context.Tick();
                            mesh.Vertices.Add(new Vec3(numbers["x"], numbers["y"], numbers["z"]) * unit);
                            break;
                        case "triangle" when mesh is not null:
                            context.Tick();
                            int a = checked((int)numbers["v1"]), b = checked((int)numbers["v2"]), c = checked((int)numbers["v3"]), count = mesh.Vertices.Count;
                            if ((uint)a >= count || (uint)b >= count || (uint)c >= count) throw new InvalidDataException("A triangle uses a point that isn’t there.");
                            mesh.AddTriangle(a, b, c);
                            break;
                        case "object":
                            mesh = null;
                            break;
                        case "instance":
                            EndInstance();
                            break;
                    }
                    break;
            }
        }
        // Constellations may hold constellations; what isn't an object here is left out rather than misplaced.
        var placed = instances.Where(i => objects.ContainsKey(i.Object)).Select(i => objects[i.Object].Transformed(Placement(i))).ToList();
        return placed.Count > 0 ? placed : [.. objects.Values];
    }

    /// <summary>Turned about X, then Y, then Z (degrees), then moved.</summary>
    private static Affine Placement(Instance instance)
    {
        static (double Sin, double Cos) Of(double degrees) => Math.SinCos(degrees * Math.PI / 180);
        var (sx, cx) = Of(instance.Turn.X);
        var (sy, cy) = Of(instance.Turn.Y);
        var (sz, cz) = Of(instance.Turn.Z);
        var aboutX = new Affine(new Vec3(1, 0, 0), new Vec3(0, cx, sx), new Vec3(0, -sx, cx), default);
        var aboutY = new Affine(new Vec3(cy, 0, -sy), new Vec3(0, 1, 0), new Vec3(sy, 0, cy), default);
        var aboutZ = new Affine(new Vec3(cz, sz, 0), new Vec3(-sz, cz, 0), new Vec3(0, 0, 1), instance.Move);
        return aboutX.Then(aboutY).Then(aboutZ);
    }
}
