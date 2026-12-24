using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using SE2Core;

namespace SE2AIControl.Game;

/// <summary>A few lines on the left of the screen while the AI records or flies the ship the player sits in, and short
/// messages. UI thread, except <see cref="EnsureInstalled"/>.</summary>
internal static class Hud
{
    private const double MessageSeconds = 7;
    private const int MaxMessages = 4;

    private static int _installState; // 0 = not yet, 1 = installing, 2 = done
    private static Border? _panel;
    private static TextBlock? _text;
    private static readonly List<(string Text, DateTime Until)> Shown = new();

    /// <summary>Engine thread, 1 Hz: install once the main window exists.</summary>
    public static void EnsureInstalled()
    {
        if (!Hooks.Hud.On || !UiReady.Check())
            return; // too early: touching Dispatcher.UIThread now would black-screen the game (see UiReady)
        if (Interlocked.CompareExchange(ref _installState, 1, 0) != 0)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            bool ok = false;
            Hooks.Hud.Run(() => ok = Install());
            Interlocked.Exchange(ref _installState, ok ? 2 : 0);
        });
    }

    private static bool Install()
    {
        var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        var layer = window == null ? null : OverlayLayer.GetOverlayLayer(window);
        if (layer == null)
            return false;
        _text = new TextBlock { Foreground = Brushes.White, FontSize = 15, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
        _panel = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(170, 10, 14, 20)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(200, 60, 230, 160)),
            BorderThickness = new Thickness(2, 0, 0, 0),
            Padding = new Thickness(12, 8),
            Child = _text,
            IsHitTestVisible = false,
            IsVisible = false,
        };
        Canvas.SetLeft(_panel, 30);
        Canvas.SetTop(_panel, 560);   // below the panels of Mining Scout and Remote Control
        layer.Children.Add(_panel);
        new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => Hooks.Hud.Run(Update)).Start();
        Log.Write("HUD installed.");
        return true;
    }

    private static void Update()
    {
        var now = DateTime.UtcNow;
        while (Board.Messages.TryDequeue(out var m))
        {
            Shown.RemoveAll(s => s.Text == m);
            Shown.Add((m, now.AddSeconds(MessageSeconds)));
            if (Shown.Count > MaxMessages)
                Shown.RemoveAt(0);
        }
        Shown.RemoveAll(s => s.Until < now);
        var lines = new List<string>();
        if (Board.HudLine is { } line)
            lines.Add(line);
        lines.AddRange(Shown.Select(s => s.Text));
        _panel!.IsVisible = lines.Count > 0;
        if (lines.Count > 0)
            _text!.Text = string.Join("\n", lines);
    }
}
