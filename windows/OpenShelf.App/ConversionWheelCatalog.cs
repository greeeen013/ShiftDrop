using System.IO;
using OpenShelf.Convert;
using OpenShelf.Core;
using OpenShelf.Settings;
using Settings = OpenShelf.Settings;
using Engine = OpenShelf.Convert;

namespace OpenShelf.App;

/// <summary>
/// What the Convert and Tools wheels offer: the conversion catalog turned into
/// wedges, each running a batch with the progress card and putting results back
/// on the shelf they came from. Tools are supplied separately.
/// </summary>
public sealed class ConversionWheelCatalog(
    IPreferences preferences,
    IProgressService progress,
    IToastService toasts,
    IShelfService shelves) : IWheelCatalog
{
    /// <summary>The Tools wheel; set once the tools exist.</summary>
    public Func<IReadOnlyList<string>, WheelContent>? ToolsProvider { get; set; }

    /// <summary>Shows the output-options window for a format and returns the options to use, or null when cancelled.
    /// Set once that window exists; until then Alt converts with the saved settings.</summary>
    public Func<OutputFormat, IReadOnlyList<string>, ScreenPoint, Task<ConversionOptions?>>? OptionsPrompt { get; set; }

    /// <summary>Raised with the files a batch wrote, so watched folders never treat them as arrivals.</summary>
    public event Action<IReadOnlyList<string>>? Saved;

    public WheelContent Convert(IReadOnlyList<string> paths)
    {
        var tools = ExternalToolsProvider.Default.Current;
        var formats = ConversionCatalog.Formats(paths, tools, MediaProbe.HasAudioTrack);
        if (formats.Count == 0)
            return new WheelContent([], MissingToolAdvice.EmptyMessage(paths, formats, tools) ?? "Nothing to convert these to");

        var entries = formats
            .Select(format => new WheelEntry(
                Id: "convert." + format.Id(),
                Title: format.Title(),
                Run: run => RunAsync(format, run),
                HasOptions: format.HasOptions())
            {
                Submenu = format == OutputFormat.Mp3 && preferences.GetBitrateInWheel() ? () => Bitrates(format) : null,
            })
            .ToList();
        // With little more than ZIP to offer, say what would help: above the wheel in short, and in full from a wedge of its own.
        if (MissingToolAdvice.Instructions(paths, formats, tools) is { } instructions)
            entries.Insert(0, new WheelEntry("help.convert", "How to", run => { toasts.Show(instructions, run.Pointer); return Task.CompletedTask; }));
        return new WheelContent(entries, MissingToolAdvice.EmptyMessage(paths, formats, tools));
    }

    /// <summary>The sizes MP3 usually comes in; dropping on MP3 itself uses the saved setting.</summary>
    private WheelContent Bitrates(OutputFormat format)
    {
        var entries = new[] { 320, 256, 192, 128 }.Select(kbps => new WheelEntry(
            Id: "convert." + format.Id(),
            Title: $"{kbps} kbps",
            Run: run => RunAsync(format, run, CurrentOptions() with { Audio = new AudioOptions { BitrateKbps = kbps } }))).ToList();
        return new WheelContent(entries) { Title = format.Title() };
    }

    /// <summary>The same formats, for results that go straight on into another app: those that give one file per original.</summary>
    public WheelContent Carry(IReadOnlyList<string> paths)
    {
        var formats = ConversionCatalog.Formats(paths, ExternalToolsProvider.Default.Current, MediaProbe.HasAudioTrack)
            .Where(format => format.FileExtension() is not null && paths.All(path => SaveTarget.OneFilePerSource(path, format)));
        return new WheelContent(formats.Select(format => new WheelEntry("convert." + format.Id(), format.Title(), run => RunAsync(format, run))
        {
            Carry = files => CarryConversion.Start(files, format, CurrentOptions()),
        }).ToList());
    }

    public WheelEntry? Keep(IReadOnlyList<string> paths) => !paths.All(BorrowedFiles.Contains) ? null :
        new WheelEntry("action.save", "Save", run =>
        {
            try
            {
                if (SaveTarget.Keep(preferences, run) is not { } kept) return Task.CompletedTask;
                Saved?.Invoke(kept);
                toasts.Show(kept.Count == 1 ? $"Saved {Path.GetFileName(kept[0])}" : $"Saved {kept.Count} files", run.Pointer);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                toasts.Show(exception.Message, run.Pointer);
            }
            return Task.CompletedTask;
        }, "circle-arrow-down");

    public WheelContent Tools(IReadOnlyList<string> paths) =>
        ToolsProvider?.Invoke(paths) ?? new WheelContent([], "Tools arrive in a later build");

    /// <summary>Runs one format over the files, as a wedge does. Also used by watched folders and the command line.</summary>
    public async Task<BatchResult?> RunAsync(OutputFormat format, WheelRun run, ConversionOptions? chosenOptions = null)
    {
        var options = chosenOptions ?? CurrentOptions();
        if (chosenOptions is null && run.OptionsRequested && format.HasOptions() && OptionsPrompt is { } prompt)
        {
            var chosen = await prompt(format, run.Paths, run.Pointer);
            if (chosen is null) return null;
            options = chosen;
        }

        SaveTarget? target;
        try { target = SaveTarget.Resolve(preferences, format, run); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            toasts.Show(L.T("The folder for converted files can't be used. Check it in Settings."), run.Pointer);
            return null;
        }
        if (target is null) return null;

        using var cancel = new CancellationTokenSource();
        var jobs = ConversionRunner.Jobs(run.Paths, format).Count;
        var card = progress.Begin(ConversionRunner.Title(format), jobs, run.Pointer, cancel);
        var reporter = new Progress<BatchProgress>(p => card.Report(p.Completed, p.Fraction, p.CurrentFile));
        try
        {
            var result = await Task.Run(() => ConversionRunner.Default.ConvertAsync(
                run.Paths, format, options, reporter, cancel.Token,
                written =>
                {
                    var saved = target.Apply(written);
                    Saved?.Invoke(saved);
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => shelves.AddResults(saved, run.SourceShelf));
                },
                target.Folder));
            card.Finish(Summary(format, result));
            return result;
        }
        catch (Exception exception)
        {
            card.Finish(exception.Message);
            return null;
        }
        finally
        {
            card.Dispose();
        }
    }

    /// <summary>The saved output settings, as the engines take them.</summary>
    public ConversionOptions CurrentOptions() => ToOptions(preferences.GetOutput());

    public static ConversionOptions ToOptions(OutputSettings settings) => new()
    {
        ImageQuality = settings.Image.Quality,
        KeepMetadata = settings.Image.KeepsMetadata,
        Video = new VideoOptions
        {
            Codec = Map<Engine.VideoCodec>(settings.Video.Codec),
            Quality = Map<Engine.VideoQuality>(settings.Video.Quality),
            CustomMbps = settings.Video.Quality == Settings.VideoQuality.Custom ? settings.Video.CustomMbps : null,
            LargestSize = settings.Video.MaxSize switch
            {
                VideoMaxSize.Uhd4K => VideoSize.UltraHD4K,
                VideoMaxSize.P1080 => VideoSize.FullHD1080,
                VideoMaxSize.P720 => VideoSize.HD720,
                VideoMaxSize.P480 => VideoSize.SD480,
                _ => VideoSize.Original,
            },
        },
        Audio = new AudioOptions { BitrateKbps = settings.Audio.Kbps },
        Gif = new GifOptions
        {
            Width = Map<Engine.GifWidth>(settings.Gif.Width),
            FramesPerSecond = settings.Gif.FrameRate,
        },
    };

    private static T Map<T>(Enum value) where T : struct, Enum =>
        Enum.TryParse<T>(value.ToString(), ignoreCase: true, out var mapped) ? mapped : default;

    private static string Summary(OutputFormat format, BatchResult result)
    {
        var saved = result.Jobs.Count(job => job.Succeeded);
        var failed = result.Failures;
        var name = format == OutputFormat.Extract ? null : format.Title();
        if (result.Cancelled)
            return saved == 0 ? "Cancelled" : $"Cancelled · {saved} saved";
        if (failed.Count == 0)
        {
            if (name is null) return saved == 1 ? "Unpacked" : $"Unpacked {saved} archives";
            if (format.IsArchive()) return $"Made a {name}";
            return saved == 1 ? $"Converted to {name}" : $"Converted {saved} files to {name}";
        }
        if (saved == 0)
            return failed.Count == 1 ? failed[0] : $"{failed[0]} (and {failed.Count - 1} more failed)";
        return $"{saved} saved · {failed.Count} failed: {failed[0]}";
    }
}
