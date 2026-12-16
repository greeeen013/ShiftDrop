using System.IO;
using OpenShelf.Convert;
using OpenShelf.Core;

namespace OpenShelf.App;

/// <summary>Converts into a temporary folder for a drag that is already under way (see <see cref="CarryJob"/>).</summary>
public static class CarryConversion
{
    private static readonly TimeSpan Keep = TimeSpan.FromDays(2);

    public static string Root => Path.Combine(Path.GetTempPath(), "ShiftDrop", "Carry");

    public static CarryJob Start(IReadOnlyList<string> paths, OutputFormat format, ConversionOptions options)
    {
        var extension = format.FileExtension() ?? throw new InvalidOperationException("This format can't be carried.");
        var folder = Path.Combine(Root, Guid.NewGuid().ToString("N")[..8]);
        var work = Path.Combine(folder, ".work");
        Directory.CreateDirectory(work);

        var jobs = ConversionRunner.Jobs(paths, format);
        // Empty stand-ins: some apps check during the hover that the file exists and what kind it is.
        var files = new List<string>();
        foreach (var sources in jobs)
        {
            var file = OutputNaming.UniquePath(folder, Path.GetFileNameWithoutExtension(sources[0].TrimEnd('\\', '/')), extension);
            File.WriteAllBytes(file, []);
            files.Add(file);
        }

        var cancel = new CancellationTokenSource();
        CarryJob? job = null;
        var started = new TaskCompletionSource();
        var completion = Task.Run<IReadOnlyList<string>>(async () =>
        {
            await started.Task.ConfigureAwait(false);
            var progress = new Progress(p => job!.Fraction = (p.Completed + (p.Fraction ?? 0)) / Math.Max(1, p.Total));
            // Its own runner: a long batch in the background must not hold up a drag.
            var result = await new ConversionRunner().ConvertAsync(paths, format, options, progress, cancel.Token, destinationDirectory: work).ConfigureAwait(false);
            if (result.Cancelled) throw new OperationCanceledException();
            if (result.Failures is { Count: > 0 } failures) throw new InvalidOperationException(failures[0]);
            for (var i = 0; i < files.Count; i++)
            {
                var written = result.Jobs[i].Outputs;
                if (written.Count != 1) throw new InvalidOperationException("The conversion made more than one file.");
                File.Move(written[0], files[i], overwrite: true);
            }
            return files;
        });
        job = new CarryJob(format.Title(), files, completion, cancel);
        started.SetResult();
        // Nobody may be waiting when a cancelled job fails.
        _ = completion.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        return job;
    }

    /// <summary>Removes results of earlier drags. They stay for a while because the receiving app may still be reading them.</summary>
    public static void CleanUp()
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            foreach (var folder in Directory.GetDirectories(Root))
            {
                try { if (DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) > Keep) Directory.Delete(folder, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Reports on the calling thread, so the label under the pointer is never behind.</summary>
    private sealed class Progress(Action<BatchProgress> report) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => report(value);
    }
}
