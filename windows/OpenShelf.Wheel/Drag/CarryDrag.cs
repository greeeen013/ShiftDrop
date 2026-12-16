using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using OpenShelf.Core;
using OpenShelf.Ui;

namespace OpenShelf.Wheel;

/// <summary>
/// Hands a running drag over to us: Explorer's own drag is cancelled with Esc while the button stays down, and a new one
/// carrying the converted files takes its place under the same press. If the user lets go before the conversion is done, the
/// drop waits for it, so the receiving app never sees half a file.
/// </summary>
internal static class CarryDrag
{
    private const uint InputKeyboard = 1, KeyUp = 2;

    /// <summary>Cancels the drag in progress in whichever app is in front.</summary>
    public static void CancelSourceDrag()
    {
        var inputs = new INPUT[2];
        inputs[0] = new INPUT { Type = InputKeyboard, Key = new KEYBDINPUT { Vk = 0x1B, Scan = 1 } };
        inputs[1] = new INPUT { Type = InputKeyboard, Key = new KEYBDINPUT { Vk = 0x1B, Scan = 1, Flags = KeyUp } };
        var sent = SendInput(2, inputs, Marshal.SizeOf<INPUT>());
        if (sent != 2) Log.Write($"carry: Esc not sent ({Marshal.GetLastWin32Error()})");
    }

    public enum Outcome { Dropped, NotTaken, Cancelled, Failed }

    /// <summary>Runs the new drag. Returns when it has ended.</summary>
    public static (Outcome Outcome, string? Error) Run(UIElement source, CarryJob job, Action? started = null)
    {
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, job.Files.ToArray());
        string? error = null;
        var cancelled = false;
        using var pill = new CarryPill(job);
        // Our windows never have the focus, so OLE itself doesn't hear Esc; the app in front shouldn't either.
        using var keys = new KeyboardHook();
        keys.Handler = (key, down) =>
        {
            if (key != 0x1B) return false;
            if (down && !cancelled) { cancelled = true; PressCatcher.Nudge(); }
            return true;
        };
        keys.Install();

        void OnQuery(object sender, QueryContinueDragEventArgs e)
        {
            e.Handled = true;
            e.Action = DragAction.Continue;
            try
            {
                if (started is { } once) { started = null; once(); }
                pill.Update();
                if (e.EscapePressed || cancelled) { cancelled = true; e.Action = DragAction.Cancel; return; }
                if ((e.KeyStates & DragDropKeyStates.LeftMouseButton) != 0)
                {
                    // A conversion that already failed has nothing to drop: say so now rather than after the trip.
                    if (job.Completion.IsFaulted) { error = Describe(job.Completion); e.Action = DragAction.Cancel; }
                    return;
                }
                if (!job.Completion.IsCompleted) { pill.Waiting(); WaitFor(job.Completion, () => cancelled); }
                if (cancelled || job.Completion.IsCanceled) { cancelled = true; e.Action = DragAction.Cancel; return; }
                if (job.Completion.IsFaulted) { error = Describe(job.Completion); e.Action = DragAction.Cancel; return; }
                data.SetData(DataFormats.FileDrop, job.Completion.Result.ToArray());
                e.Action = DragAction.Drop;
            }
            catch (Exception ex) { Log.Error("carry query", ex); error = ex.Message; e.Action = DragAction.Cancel; }
        }

        DragDrop.AddQueryContinueDragHandler(source, OnQuery);
        try
        {
            pill.Open();
            // A conversion that fails while the pointer rests would otherwise go unnoticed until it moves.
            _ = job.Completion.ContinueWith(_ => PressCatcher.Nudge(), TaskContinuationOptions.OnlyOnFaulted);
            // Copy only: a target that moves would take the file away from under a second drop.
            var effect = DragDrop.DoDragDrop(source, data, DragDropEffects.Copy);
            Log.Write($"carry: drag ended, effect {effect}, cancelled {cancelled}, error {error ?? "none"}");
            if (error is not null) return (Outcome.Failed, error);
            if (cancelled) return (Outcome.Cancelled, null);
            return (effect == DragDropEffects.None ? Outcome.NotTaken : Outcome.Dropped, null);
        }
        catch (Exception ex)
        {
            Log.Error("carry drag", ex);
            return (Outcome.Failed, ex.Message);
        }
        finally { DragDrop.RemoveQueryContinueDragHandler(source, OnQuery); }
    }

    private static string Describe(Task task) => task.Exception?.InnerException?.Message ?? "Something went wrong";

    /// <summary>Keeps the UI alive until the task ends or the user gives up.</summary>
    private static void WaitFor(Task task, Func<bool> cancelled)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            if (cancelled() || task.IsCompleted) frame.Continue = false;
        };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }

    // The union's largest member is MOUSEINPUT (32 bytes on x64); the padding keeps the size right.
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint Type; public KEYBDINPUT Key; private readonly long _pad; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}

/// <summary>A small label that follows the pointer during a carry: "MP3 · 43%", then "MP3 · ready".</summary>
internal sealed class CarryPill : IDisposable
{
    private readonly CarryJob _job;
    private readonly Window _window;
    private readonly TextBlock _text;
    private readonly Border _bar;
    private readonly DispatcherTimer _timer;
    private nint _handle;
    private bool _waiting;

    private const double BarWidth = 120;

    public CarryPill(CarryJob job)
    {
        _job = job;
        _text = new TextBlock
        {
            FontFamily = Theme.Font, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center,
        };
        _bar = new Border { Height = 3, Width = 0, CornerRadius = new CornerRadius(1.5), Background = Theme.Brush(Theme.Accent), HorizontalAlignment = HorizontalAlignment.Left };
        var track = new Border { Height = 3, Width = BarWidth, CornerRadius = new CornerRadius(1.5), Background = Theme.White(0.18), Child = _bar, Margin = new Thickness(0, 6, 0, 0) };
        _window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false,
            ShowActivated = false, Focusable = false, IsHitTestVisible = false, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight,
            UseLayoutRounding = true, Left = -32000, Top = -32000, WindowStartupLocation = WindowStartupLocation.Manual,
            Content = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 7, 12, 8), Background = Theme.Brush(Theme.Surface, 0.95),
                BorderBrush = Theme.White(0.3), BorderThickness = new Thickness(1),
                Child = new StackPanel { Children = { _text, track } },
            },
        };
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Update();
    }

    public void Open()
    {
        _handle = new WindowInteropHelper(_window).EnsureHandle();
        var style = Native.GetWindowLongPtr(_handle, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(_handle, Native.GWL_EXSTYLE, style | (nint)(Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
        _window.Show();
        Update();
        _timer.Start();
    }

    /// <summary>The button is up and the drop is waiting for the conversion.</summary>
    public void Waiting() { _waiting = true; Update(); }

    public void Update()
    {
        var ready = _job.Completion.IsCompletedSuccessfully;
        var fraction = ready ? 1 : Math.Clamp(_job.Fraction, 0, 1);
        _text.Text = ready ? $"{_job.Title} · {L.T("ready")}"
            : _waiting ? $"{_job.Title} · {fraction * 100:0}% · {L.T("Esc cancels")}"
            : $"{_job.Title} · {fraction * 100:0}%";
        _bar.Width = BarWidth * fraction;
        var p = Native.CursorPos();
        var scale = Native.ScaleAt(p);
        Native.SetWindowPos(_handle, Native.HWND_TOPMOST, p.X + (int)(20 * scale), p.Y + (int)(22 * scale), 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
    }

    public void Dispose()
    {
        _timer.Stop();
        try { _window.Close(); } catch (InvalidOperationException) { }
    }
}
