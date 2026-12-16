namespace OpenShelf.Core;

/// <summary>
/// A conversion that runs while its result is already being dragged: the drag carries <see cref="Files"/> (empty stand-ins with the
/// final names), and the drop waits for <see cref="Completion"/> so the receiving app only ever reads finished files.
/// </summary>
/// <param name="Title">"MP3".</param>
/// <param name="Files">Paths that exist from the start and hold the results once <see cref="Completion"/> has finished.</param>
/// <param name="Completion">The files to hand over. Faults with a message fit to show when the conversion fails.</param>
/// <param name="Cancel">Cancels the conversion.</param>
public sealed record CarryJob(string Title, IReadOnlyList<string> Files, Task<IReadOnlyList<string>> Completion, CancellationTokenSource Cancel)
{
    private double _fraction;

    /// <summary>0..1; safe to read and write from any thread.</summary>
    public double Fraction { get => Volatile.Read(ref _fraction); set => Volatile.Write(ref _fraction, value); }
}
