using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel.Views;
using SE2Core;

namespace SE2AIControl.Game;

/// <summary>
/// The block's settings on the terminal's Control page, under the game's own for the selected block (name and on/off
/// switch). Shown only while one of our blocks is the whole selection. UI thread only.
/// </summary>
internal sealed class AiPanel : UserControl
{
    private static readonly (Behavior Value, string Label)[] Behaviors =
    {
        (Behavior.Follow, "Follow"), (Behavior.FollowDefend, "Follow and Defend"), (Behavior.FollowOffensive, "Follow and Offensive"),
        (Behavior.FreeRoam, "Free Roam"), (Behavior.FreeRoamDefend, "Free Roam and Defend"), (Behavior.FreeRoamOffensive, "Free Roam and Offensive"),
    };

    private readonly BlockControlsScreen _screen;
    private readonly TextBlock _status = Ui.Text("", 18, FontWeight.SemiBold, wrap: true), _min = Ui.Text("", 18, FontWeight.SemiBold), _max = Ui.Text("", 18, FontWeight.SemiBold),
        _interval = Ui.Text("", 18, FontWeight.SemiBold), _route = Ui.Text("", 15, wrap: true), _help = Ui.Text("", 14, wrap: true);
    private readonly List<(Behavior Value, string Label, Button Button)> _behaviors = new();
    private readonly StackPanel _follow = new() { Spacing = 10 }, _roam = new() { Spacing = 10 }, _ships = new() { Spacing = 6 };
    private readonly Button _record, _mark, _play, _clear, _auto;
    private readonly DispatcherTimer _timer;
    private AiView? _now;
    private string _shipsShown = "";

    /// <summary>As the game builds its view: puts the panel below the list of the block's own settings.</summary>
    public static void AddTo(BlockControlsScreen screen)
    {
        var scroll = (screen.Content as Panel)?.Children.OfType<ScrollViewer>().FirstOrDefault();
        if (scroll?.Content is not Control list)
        {
            Log.Write("The Control page is laid out differently than expected; the block's settings can't be shown there.");
            return;
        }
        var panel = new AiPanel(screen);
        if (list is Panel shared)
        {
            shared.Children.Add(panel);   // another plugin got here first
            return;
        }
        scroll.Content = null;
        var both = new StackPanel();
        both.Children.Add(list);
        both.Children.Add(panel);
        scroll.Content = both;
    }

    private AiPanel(BlockControlsScreen screen)
    {
        _screen = screen;
        IsVisible = false;
        var f = Hooks.Panel;
        var page = new StackPanel { Margin = new Thickness(0, 12, 0, 12), Spacing = 10, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.Add(Ui.Section("AI Control"));
        page.Children.Add(_status);

        page.Children.Add(Ui.Section("Behavior"));
        for (int row = 0; row < 2; row++)
        {
            var buttons = new List<Control>();
            foreach (var (value, label) in Behaviors.Skip(row * 3).Take(3))
            {
                var b = Ui.Button(f, label, () => Send(Command.SetBehavior, (int)value), 230);
                _behaviors.Add((value, label, b));
                buttons.Add(b);
            }
            page.Children.Add(Ui.Row(buttons.ToArray()));
        }

        _follow.Children.Add(Ui.Section("Object to follow"));
        _follow.Children.Add(_ships);
        _follow.Children.Add(Ui.Section("Range from it"));
        _follow.Children.Add(Number("Minimum", _min, Command.SetMin, s => s.Min, 10, 50));
        _follow.Children.Add(Number("Maximum", _max, Command.SetMax, s => s.Max, 10, 50));
        page.Children.Add(_follow);

        _roam.Children.Add(Ui.Section("Flight route"));
        _roam.Children.Add(_route);
        _record = Ui.Button(f, "", () => Send(Command.Record));
        _mark = Ui.Button(f, "Set GPS marker", () => Send(Command.Mark));
        _play = Ui.Button(f, "", () => Send(Command.Play));
        _clear = Ui.Button(f, "Clear route", () => Send(Command.ClearRoute));
        _roam.Children.Add(Ui.Row(_record, _mark, _play, _clear));
        _auto = Ui.Button(f, "", () => Send(Command.SetAutoMark, _now?.Settings.AutoMark == true ? 0 : 1), 330);
        _roam.Children.Add(_auto);
        _roam.Children.Add(Number("Seconds between markers", _interval, Command.SetInterval, s => s.Interval, 1, 5));
        page.Children.Add(_roam);
        page.Children.Add(_help);
        Content = page;

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => f.Run(Refresh));
        _timer.Stop();   // that constructor starts it
        AttachedToVisualTree += (_, _) => { _timer.Start(); f.Run(Refresh); };
        DetachedFromVisualTree += (_, _) => { _timer.Stop(); Board.Selected = null; };
    }

    /// <summary>A number with buttons to step it and a box to type it.</summary>
    private Control Number(string label, TextBlock shown, Command set, Func<AiSettings, int> get, int small, int big)
    {
        var f = Hooks.Panel;
        var box = new TextBox { Width = 80, MaxLength = 3 };
        void Typed()
        {
            if (int.TryParse(box.Text?.Trim(), out int value))
                Send(set, value);
            box.Text = "";
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                f.Run(Typed);
        };
        Button Step(int by) => Ui.Button(f, by > 0 ? $"+{by}" : $"{by}", () =>
        {
            Refresh();
            if (_now != null)
                Send(set, Math.Max(1, get(_now.Settings) + by));
        }, 56);
        var name = Ui.Text(label, 14);
        name.MinWidth = 90;
        shown.MinWidth = 64;
        return Ui.Row(name, shown, Step(-big), Step(-small), Step(small), Step(big), box, Ui.Button(f, "Set", Typed, 60));
    }

    private object? Selected() =>
        _screen.DataContext is ControlPanelViewModel vm && vm.BlockTerminalSelection is { Count: 1 } picked && picked[0] is ControlPanelEntityViewModel block
        && Blocks.IsOurs(block.VisualsDetailModel?.BlockDefinition?.Guid) ? block.Model.EntityId : null;

    private void Send(Command what, int value = 0, ShipChoice? ship = null)
    {
        Refresh();   // the selection may just have changed
        if (_now != null)
            Board.ToServer.Enqueue(new ServerCommand(what, _now.Id, value, ship));
    }

    private void Refresh()
    {
        var selected = Selected();
        if (!Equals(selected, Board.Selected))
            Board.Selected = selected;
        IsVisible = selected != null;
        _now = selected != null && Board.Found is { } found && found.Key.Equals(selected) ? Board.Blocks.FirstOrDefault(b => b.Id == found.Id) : null;
        if (selected == null)
            return;
        IsEnabled = _now != null;
        if (_now is not { } now)
        {
            Ui.Set(_status, "Waiting for the block...");
            return;
        }
        var s = now.Settings;
        Ui.Set(_status, now.Status);
        foreach (var (value, label, button) in _behaviors)
            Pick(button, label, s.Behavior == value);
        _follow.IsVisible = s.Follows;
        _roam.IsVisible = !s.Follows;
        Ui.Set(_min, $"{s.Min} m");
        Ui.Set(_max, $"{s.Max} m");
        Ui.Set(_interval, $"{s.Interval} s");
        ShowShips(now);

        int markers = s.Route.Count(r => r.Kind == StepKind.Marker);
        Ui.Set(_route, now.Recording ? "Recording. Fly the route, dock and use your toolbar as usual."
            : s.Route.Length == 0 ? "No route recorded yet."
            : $"Recorded route: {markers} GPS markers and {s.Route.Length - markers} actions.");
        Ui.Label(_record, now.Recording ? "Stop recording" : s.Route.Length > 0 ? "Record a new route" : "Start recording");
        _mark.IsEnabled = now.Recording;
        Ui.Label(_play, s.Playing ? "Stop playback" : "Playback");
        _play.IsEnabled = now.Recording || s.Route.Length > 1;
        _clear.IsEnabled = now.Recording || s.Route.Length > 0;
        Pick(_auto, "Set markers at regular intervals", s.AutoMark);
        Ui.Set(_help, (s.Follows
                ? "It waits while you sit at this ship's controls. When it follows you, the minimum range only limits how near it flies by itself: you can walk up to it. Ships you own within 100 m are listed; once chosen, it follows them anywhere."
                : "Recording a new route replaces the old one. Put this block on your cockpit's toolbar for \"Start / stop recording\", \"Set GPS marker\" and \"Start / stop playback\".")
            + (s.Defends ? s.Follows ? " On a threat it moves between it and what it follows, and shoots." : " On a threat it backs away, and shoots if it can." : "")
            + (s.Attacks ? " It goes after armed enemies, and rams them if it has no weapon or ammunition." + (s.Follows ? " It stays within its maximum range." : "") : ""));
    }

    private static void Pick(Button b, string label, bool on)
    {
        Ui.Label(b, (on ? "\u25CF  " : "\u25CB  ") + label);
        b.Opacity = on ? 1 : 0.7;
    }

    /// <summary>The player, then the ships in reach, and the chosen one even when it is further off.</summary>
    private void ShowShips(AiView now)
    {
        var s = now.Settings;
        ShipChoice? chosen = null;
        if (s.FollowShip.Length > 0)
            chosen = now.Ships.Where(x => x.Name == s.FollowShip).MinBy(x => s.FollowAt is { } at ? Keen.VRage.Library.Mathematics.Vector3D.Distance(x.Position, new Keen.VRage.Library.Mathematics.Vector3D(at[0], at[1], at[2])) : x.Distance);
        int far = s.FollowShip.Length > 0 && chosen == null ? 1 : 0;
        // Rebuilt only when the list itself changes: a button replaced under the mouse loses the click.
        string shown = far + "|" + string.Join("|", now.Ships.Select(x => x.Name));
        if (shown != _shipsShown || _ships.Children.Count == 0)
        {
            _shipsShown = shown;
            _ships.Children.Clear();
            void Add(Action click) => _ships.Children.Add(Ui.Button(Hooks.Panel, "", click, 360));
            Add(() => Send(Command.FollowPlayer));
            if (far > 0)
                Add(() => { });
            for (int i = 0; i < now.Ships.Count; i++)
            {
                int at = i;
                Add(() =>
                {
                    if (_now is { } n && at < n.Ships.Count)
                        Send(Command.FollowShip, 0, n.Ships[at]);
                });
            }
            if (now.Ships.Count == 0)
                _ships.Children.Add(Ui.Text("No other ship of yours within 100 m.", 14));
        }
        Pick((Button)_ships.Children[0], "The player (you)", s.FollowShip.Length == 0);
        if (far > 0)
            Pick((Button)_ships.Children[1], $"{s.FollowShip} (more than 100 m away)", true);
        for (int i = 0; i < now.Ships.Count; i++)
            Pick((Button)_ships.Children[1 + far + i], $"{now.Ships[i].Name}, {now.Ships[i].Distance:0} m", ReferenceEquals(now.Ships[i], chosen));
    }
}
