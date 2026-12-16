using System.Diagnostics;
using static OpenShelf.Convert.Models.Tests.Shapes;

namespace OpenShelf.Convert.Models.Tests;

public class EngineTests
{
    private static Converter Converter(ToolRunner? runner = null, ExternalTools? tools = null)
    {
        var registry = new EngineRegistry();
        registry.Register(new MeshEngine());
        registry.Register(new CadEngine(runner));
        return new Converter(registry, new ExternalToolsProvider(() => tools ?? ExternalTools.None));
    }

    [Fact]
    public void TheWheelOffersOnlyWhatAnEngineMakes()
    {
        var tools = ExternalTools.None with { Mayo = @"C:\fake\mayo-conv.exe" };
        var converter = Converter(tools: tools);
        foreach (var name in new[] { "a.stl", "a.obj", "a.ply", "a.3mf", "a.amf", "a.off", "a.glb", "a.gltf", "a.step", "a.stp", "a.iges", "a.igs", "a.brep" })
        {
            var path = @"C:\nonexistent\" + name;
            var formats = ConversionCatalog.Formats([path], tools);
            Assert.Equal(OutputFormat.Zip, formats[^1]);
            Assert.True(formats.Count >= 4, name);
            Assert.DoesNotContain(formats, format => format.Matches(Path.GetExtension(name)));
            foreach (var format in formats.SkipLast(1)) Assert.True(converter.CanConvert(new ConversionRequest(path, format) { Tools = tools }), $"{name} to {format}");
        }
        Assert.False(converter.CanConvert(new ConversionRequest(@"C:\nonexistent\a.step", OutputFormat.Stl) { Tools = ExternalTools.None }));
    }

    [Fact]
    public async Task EveryMeshFormatConvertsToEveryOther()
    {
        using var czech = new CzechCulture();
        using var temp = new TempDir();
        var ball = Ball(7.25, 32, 16, new Vec3(1, 2, 3));
        foreach (var from in ConversionCatalog.ModelFormats)
        {
            var source = temp.Combine($"Koule č. {from.Id()}." + from.FileExtension());
            ModelFiles.Write(source, from, [Loose(ball)]);
            foreach (var to in ConversionCatalog.ModelFormats.Where(f => f != from))
            {
                var result = await new ConversionRunner(Converter()).ConvertAsync([source], to);
                var output = Assert.Single(Assert.Single(result.Jobs).Outputs);
                Assert.Equal(Path.ChangeExtension(source, to.FileExtension()), output);
                AssertSame(ball, ModelFiles.Read(output));
                File.Delete(output);
            }
        }
        Assert.Equal(4, Directory.GetFileSystemEntries(temp.Path).Length);
    }

    [Fact]
    public async Task SeveralObjectsStayApartInA3mfAndProgressReachesTheEnd()
    {
        using var temp = new TempDir();
        var source = temp.Combine("two.obj");
        ModelFiles.Write(source, OutputFormat.Obj, [Cube(1, "a"), Box(new Vec3(5, 0, 0), new Vec3(1, 1, 1), "b")]);
        var seen = new List<double>();
        var output = Assert.Single(await Converter().ConvertAsync(new ConversionRequest(source, OutputFormat.ThreeMf), new Reports(seen)));
        Assert.Equal(["a", "b"], ModelFiles.Read(output).Select(m => m.Name));
        Assert.Equal(seen.Order(), seen);
        Assert.Equal(1, seen[^1]);
    }

    [Fact]
    public async Task ABrokenFileLeavesNothingBehind()
    {
        using var temp = new TempDir();
        var source = temp.File("bad.stl", "not a model");
        var result = await new ConversionRunner(Converter()).ConvertAsync([source], OutputFormat.Obj);
        Assert.Equal(["bad.stl: “bad.stl” is damaged or in a format ShiftDrop can’t read."], result.Failures);
        Assert.Equal([source], Directory.GetFileSystemEntries(temp.Path));
    }

    [Fact]
    public async Task AMillionTrianglesTakeSeconds()
    {
        using var temp = new TempDir();
        var source = temp.Combine("big.stl");
        var ball = Ball(80, 1000, 502);
        ModelFiles.Write(source, OutputFormat.Stl, [ball]);
        Assert.Equal(84 + 50L * 1_002_000, new FileInfo(source).Length);
        var watch = Stopwatch.StartNew();
        var output = Assert.Single(await Converter().ConvertAsync(new ConversionRequest(source, OutputFormat.ThreeMf)));
        // About 4 s on a laptop; the limit only catches something quadratic.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), watch.Elapsed.ToString());
        Assert.Equal(ball.TriangleCount, ModelFiles.Read(output).Sum(m => m.TriangleCount));
    }

    private sealed class Reports(List<double> seen) : IProgress<double>
    {
        public void Report(double value) => seen.Add(value);
    }

    // ---- CAD, with a pretend mayo-conv ----

    private const string Mayo = @"C:\Tools Dir\mayo\mayo-conv.exe";
    private static readonly ExternalTools WithMayo = ExternalTools.None with { Mayo = Mayo };

    [Fact]
    public async Task CadGoesThroughMayoAndThenLikeAnyMesh()
    {
        using var temp = new TempDir();
        var source = temp.File("Držák v2.step", "ISO-10303-21;");
        ToolInvocation? call = null;
        string? settings = null;
        ToolRunner fake = (invocation, onLine, _) =>
        {
            call = invocation;
            var arguments = invocation.Arguments.ToList();
            settings = File.ReadAllText(arguments[arguments.IndexOf("--use-settings") + 1]);
            onLine?.Invoke("INFO: \"Importing...\"");
            onLine?.Invoke("INFO: \"Exporting model.stl...\"");
            ModelFiles.Write(arguments[arguments.IndexOf("--export") + 1], OutputFormat.Stl, [Loose(Cube(20))]);
            return Task.CompletedTask;
        };
        foreach (var format in ConversionCatalog.ModelFormats)
        {
            var output = Assert.Single(await Converter(fake, WithMayo).ConvertAsync(new ConversionRequest(source, format)));
            Assert.Equal(temp.Combine("Držák v2." + format.FileExtension()), output);
            var mesh = Assert.Single(ModelFiles.Read(output));
            AssertSame(Cube(20), [mesh]);
            if (format == OutputFormat.ThreeMf) Assert.Equal("Držák v2", mesh.Name);
        }
        Assert.Equal(Mayo, call!.Executable);
        Assert.Equal(@"C:\Tools Dir\mayo", call.WorkingDirectory);
        var workspace = Path.GetDirectoryName(call.Arguments[2])!;
        Assert.Equal(["--no-progress", "--use-settings", Path.Combine(workspace, "mayo.ini"), "--export", Path.Combine(workspace, "model.stl"), source], call.Arguments);
        Assert.Equal("[meshing]\nmeshingQuality=VeryPrecise\n", settings);
        Assert.False(Directory.Exists(workspace));
    }

    [Fact]
    public async Task CadFailuresAreExplained()
    {
        using var temp = new TempDir();
        var source = temp.File("part.igs", "x");
        async Task<string> Message(ToolRunner runner) =>
            (await Assert.ThrowsAnyAsync<Exception>(() => Converter(runner, WithMayo).ConvertAsync(new ConversionRequest(source, OutputFormat.Stl)))).Message;
        Assert.Equal("“part.igs” couldn’t be opened as a CAD model. It may be damaged or hold no solid shape.", await Message((_, _, _) => throw new ProcessFailure("mayo-conv.exe", "CRITICAL: Unknown format")));
        Assert.Equal("mayo-conv.exe took too long and was stopped.", await Message((_, _, _) => throw new ProcessFailure("mayo-conv.exe", "", timedOut: true)));
        Assert.Equal("“part.igs” has no 3D surface to convert.", await Message((_, _, _) => Task.CompletedTask));
        Assert.Equal("“part.igs” has no 3D surface to convert.", await Message((invocation, _, _) => { File.WriteAllBytes(invocation.Arguments[4], new byte[84]); return Task.CompletedTask; }));
        // The real runner, with the program gone.
        Assert.Equal("Mayo isn’t installed any more.", await Message(ToolRunners.Default));
        temp.File("part.igs", "");
        Assert.Equal("“part.igs” is empty.", await Message((_, _, _) => Task.CompletedTask));
        Assert.Equal([source], Directory.GetFileSystemEntries(temp.Path));
    }
}
