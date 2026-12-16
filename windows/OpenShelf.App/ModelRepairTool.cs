using System.IO;
using OpenShelf.Convert;
using OpenShelf.Convert.Models;
using OpenShelf.Core;
using OpenShelf.Tools;

namespace OpenShelf.App;

/// <summary>The one-click "Repair" tool: saves a cleaned copy of a 3D model in its own format and says whether a slicer will like it.</summary>
public static class ModelRepairTool
{
    public const string Id = "tool.repair";

    public static void Register(ToolsCatalog tools) =>
        tools.Register(new ToolDefinition(Id, "Repair", "puzzle", paths => ToolsCatalog.AllOfKind(paths, FileKind.Model), 400,
            run => RunAsync(run, tools.Services)));

    private static async Task RunAsync(WheelRun run, ToolServices services)
    {
        using var cancel = new CancellationTokenSource();
        var card = services.Progress.Begin("Repairing", run.Paths.Count, run.Pointer, cancel);
        var reporter = new Progress<BatchProgress>(p => card.Report(p.Completed, p.Fraction, p.CurrentFile));
        int before = 0, after = 0;
        try
        {
            var result = await Task.Run(() => ConversionRunner.Default.RunJobsAsync(
                run.Paths.Select(path => (IReadOnlyList<string>)[path]).ToList(),
                (sources, staging, progress, token) => Task.Run<IReadOnlyList<string>>(() =>
                {
                    var repaired = Repair(sources[0], staging, progress, token);
                    before += repaired.Before;
                    after += repaired.After;
                    return [repaired.Path];
                }, token),
                reporter, cancel.Token));
            if (result.Saved.Count > 0) services.Shelves.AddResults(result.Saved, run.SourceShelf);
            card.Finish(result.Cancelled ? "Cancelled" : result.Failures.Count > 0 ? result.Failures[0] : Describe(before, after));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException) { card.Finish(exception.Message); }
        finally { card.Dispose(); }
    }

    /// <summary>Writes "Name Repaired.stl" into <paramref name="folder"/>; formats that are only read become 3MF.</summary>
    internal static (string Path, int Before, int After) Repair(string source, string folder, IProgress<double>? progress = null, CancellationToken token = default)
    {
        var format = OutputFormats.FromId(FileKinds.ExtensionOf(FileKinds.ResolveLink(source))) is { } own && ConversionCatalog.ModelFormats.Contains(own)
            ? own : OutputFormat.ThreeMf;
        var read = ModelFiles.Read(FileKinds.ResolveLink(source), null, token, Path.GetFileName(source));
        progress?.Report(0.4);
        var before = read.Sum(MeshRepair.BadEdges);
        var repaired = read.Select(mesh => MeshRepair.Repair(mesh, token)).Where(mesh => mesh.TriangleCount > 0).ToList();
        if (repaired.Count == 0) throw ConversionException.Failed($"“{Path.GetFileName(source)}” has no 3D surface to convert.");
        progress?.Report(0.8);
        var (stem, suffix) = OutputNaming.SplitSuffix("Repaired", Path.GetFileNameWithoutExtension(source));
        var path = Path.Combine(folder, $"{stem}{suffix}.{format.FileExtension()}");
        ModelFiles.Write(path, format, repaired, null, token);
        return (path, before, repaired.Sum(MeshRepair.BadEdges));
    }

    internal static string Describe(int before, int after) =>
        after > 0 ? $"Repaired, but {after} bad edges remain. Check the model in the slicer."
        : before > 0 ? $"Repaired {before} bad edges. The model is closed."
        : "No bad edges found. Saved a cleaned copy.";
}
