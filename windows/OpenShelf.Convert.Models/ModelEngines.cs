using System.Text;

namespace OpenShelf.Convert.Models;

/// <summary>Meshes (STL, OBJ, PLY, 3MF, AMF, OFF, glTF) to each other, built in. Every object is repaired on the way
/// (<see cref="MeshRepair"/>), since the result usually goes to a slicer.</summary>
public sealed class MeshEngine : IConversionEngine
{
    public bool CanConvert(FileKind kind, OutputFormat format) => kind == FileKind.Model && ConversionCatalog.ModelFormats.Contains(format);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionRequest request, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            var source = FileKinds.ResolveLink(request.SourcePath);
            return [Finish(source, request, progress, 0, cancellationToken)];
        }, cancellationToken);

    /// <summary>Reads <paramref name="mesh"/>, repairs it and writes the result; <paramref name="from"/> is how far the work already is.</summary>
    internal static string Finish(string mesh, ConversionRequest request, IProgress<double>? progress, double from, CancellationToken cancellationToken)
    {
        IProgress<double> Part(double start, double share) => new Share(progress, from + (1 - from) * start, (1 - from) * share);

        var objects = ModelFiles.Read(mesh, Part(0, 0.5), cancellationToken, Path.GetFileName(request.SourcePath))
            .Select(o => MeshRepair.Repair(o, cancellationToken)).Where(o => o.TriangleCount > 0).ToList();
        if (objects.Count == 0) throw ModelFiles.Empty(Path.GetFileName(request.SourcePath));
        // What an STL calls itself is rarely what the file is called.
        if (objects.Count == 1) objects[0].Name = request.SourceStem;
        progress?.Report(from + (1 - from) * 0.7);
        var destination = request.OutputPath($"{request.SourceStem}.{request.Format.FileExtension()}");
        try
        {
            ModelFiles.Write(destination, request.Format, objects, Part(0.7, 0.3), cancellationToken);
        }
        catch
        {
            try { File.Delete(destination); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        progress?.Report(1);
        return destination;
    }

    private sealed class Share(IProgress<double>? progress, double start, double share) : IProgress<double>
    {
        public void Report(double value) => progress?.Report(start + share * value);
    }
}

/// <summary>CAD solids (STEP, IGES, BREP) to meshes. Mayo's command-line converter, built on OpenCASCADE, turns the exact surfaces into
/// triangles; the rest is the same as for any mesh.</summary>
public sealed class CadEngine(ToolRunner? runner = null) : IConversionEngine
{
    private readonly ToolRunner _runner = runner ?? ToolRunners.Default;

    /// <summary>Mayo's finest named quality: at most 0.05 % of the model's size off the true surface and at most 5° per step, so a round
    /// part up to 100 mm across stays within 0.05 mm. Its "UserDefined" quality takes millimetres but uses a thousandth of what is asked.</summary>
    private const string Settings = "[meshing]\nmeshingQuality=VeryPrecise\n";

    public bool CanConvert(FileKind kind, OutputFormat format) => kind == FileKind.Cad && ConversionCatalog.ModelFormats.Contains(format);

    public bool CanConvert(ConversionRequest request) =>
        CanConvert(FileKinds.Of(request.SourcePath), request.Format) && request.ToolsOrDefault.Mayo is not null;

    /// <summary>Plain log lines instead of a progress display, which needs a real console window. Every path is absolute.</summary>
    public static IReadOnlyList<string> Arguments(string settings, string source, string mesh) =>
        ["--no-progress", "--use-settings", settings, "--export", mesh, source];

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var mayo = request.ToolsOrDefault.Mayo ?? throw new MissingToolException("Mayo");
        var source = Path.GetFullPath(FileKinds.ResolveLink(request.SourcePath));
        var name = Path.GetFileName(source);
        if (new FileInfo(source) is { Exists: true, Length: 0 }) throw ConversionException.Failed($"“{name}” is empty.");
        var workspace = Path.Combine(Path.GetTempPath(), "shiftdrop-cad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            string settings = Path.Combine(workspace, "mayo.ini"), mesh = Path.Combine(workspace, "model.stl");
            await File.WriteAllTextAsync(settings, Settings, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            progress?.Report(0.05);
            try
            {
                // It looks for opencascade.conf, which points to its own resources, in the working folder.
                var invocation = new ToolInvocation(mayo, Arguments(settings, source, mesh))
                    { WorkingDirectory = Path.GetDirectoryName(mayo), Timeout = TimeSpan.FromMinutes(30) };
                await _runner(invocation, line => { if (line.Contains("Exporting", StringComparison.Ordinal)) progress?.Report(0.6); }, cancellationToken).ConfigureAwait(false);
            }
            catch (ProcessFailure e) when (!e.TimedOut)
            {
                throw ConversionException.Failed($"“{name}” couldn’t be opened as a CAD model. It may be damaged or hold no solid shape.");
            }
            // 84 bytes is an STL without a single triangle.
            if (!File.Exists(mesh) || new FileInfo(mesh).Length <= 84) throw ModelFiles.Empty(name);
            progress?.Report(0.7);
            return [await Task.Run(() => MeshEngine.Finish(mesh, request, progress, 0.7, cancellationToken), cancellationToken).ConfigureAwait(false)];
        }
        finally
        {
            try { Directory.Delete(workspace, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

/// <summary>Registers the 3D model engines.</summary>
public static class ModelEngines
{
    public static void Register(EngineRegistry registry)
    {
        registry.Register(new MeshEngine());
        registry.Register(new CadEngine());
    }
}
