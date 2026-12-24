using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Multiplayer.SecureIds;
using SE2Core;

namespace SE2AIControl.Game;

/// <summary>
/// The server's tick: keeps the list of our blocks, carries out what the screens and toolbars ask for and lets each
/// block's <see cref="AiBrain"/> do its work. Server scene thread only.
/// </summary>
internal static class ServerSide
{
    private const double ScanEvery = 0.5, PublishEvery = 0.25;
    private const string MarkerPrefix = ClientSide.MarkerPrefix;

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly Dictionary<PowerableBlockComponent, AiBrain> All = new();
    private static readonly Dictionary<string, double> LastLogged = new();
    private static Session? _session;
    private static double _nextScan, _nextPublish, _started;
    private static int _nextId = 1;
    private static object? _asked;
    private static volatile bool _quitting;
    private static Vector3D? _playerAt;
    private static Vector3 _playerSpeed;
    private static double _playerTime;

    private static double Now => Clock.Elapsed.TotalSeconds;
    private static double _time, _lastTick;     // runs only while the world does: waits don't run out in a pause
    public static Session World => _session!;
    /// <summary>The grid of the cockpit or control station the player sits in.</summary>
    public static CubeGridComponent? SeatGrid { get; private set; }
    /// <summary>Where the player is and how fast they move.</summary>
    public static (Vector3D Position, Vector3 Velocity)? PlayerSpot => _playerAt is { } at ? (at, _playerSpeed) : null;

    public static void Tick(Session server)
    {
        if (_quitting)
        {
            int flying = All.Values.Count(b => b.Flying);
            Forget();   // here, on the thread that uses what it frees
            if (flying > 0)
                Log.Write($"The game is quitting: {flying} ship(s) in flight cleaned up.");
            return;
        }
        _time += Math.Clamp(Now - _lastTick, 0, 0.1);
        _lastTick = Now;
        double now = _time;
        if (!ReferenceEquals(server, _session))
        {
            Forget();
            _session = server;
            _started = now;
            Log.Write("World running.");
        }
        while (Board.ToServer.TryDequeue(out var c))
            Guard("command " + c.What, () => Obey(c));
        if (now >= _nextScan)
        {
            _nextScan = now + ScanEvery;
            Guard("scan", () => { Scan(server); SeatGrid = FindSeat(server); });
            _asked = null;
        }
        Guard("selection", () => FindSelected(server));
        TrackPlayer(now);
        var charge = new Dictionary<CubeGridComponent, AiBrain>();
        foreach (var brain in All.Values.OrderBy(b => b.Id).ToList())
        {
            if (!brain.Alive)
                continue;
            bool first = !brain.Block.Working || charge.TryAdd(brain.Grid, brain);
            try { brain.Tick(first, now); }
            catch (Exception e)
            {
                Trouble($"AI {brain.Id}", e);
                Guard($"stopping AI {brain.Id}", () => brain.Release());   // never leave a stick held by code that fails
            }
        }
        var seat = SeatGrid;
        var own = seat == null ? null : All.Values.Where(b => b.Alive && ReferenceEquals(b.Grid, seat) && b.Block.Working).OrderBy(b => b.Id).FirstOrDefault();
        Board.FliesOwnShip = own?.Flying == true;
        if (now >= _nextPublish)
        {
            _nextPublish = now + PublishEvery;
            Guard("screens", () => Publish(server, own, now));
        }
    }

    /// <summary>The game is quitting. The world goes on for a moment: nothing new may be made in it.</summary>
    public static void Exit() => _quitting = true;

    /// <summary>The world is gone, or another one is running. Nothing of it may be touched any more.</summary>
    public static void Forget()
    {
        if (_session == null)
            return;
        // The one thing that outlives the world and is ours to free. Left behind, the game reports a crash as it quits.
        foreach (var brain in All.Values)
            Guard("the collision look-ahead", brain.DropProbe);
        All.Clear();
        SeatGrid = null;
        _session = null;
        _playerAt = null;
        _nextScan = _nextPublish = 0;
        Asteroids.Forget();
        Board.Forget();
    }

    /// <summary>One thing going wrong must not stop the rest, nor fill the log.</summary>
    private static void Guard(string what, Action work)
    {
        try { work(); }
        catch (Exception e) { Trouble(what, e); }
    }

    private static void Trouble(string what, Exception e)
    {
        if (LastLogged.TryGetValue(what, out double t) && Now - t < 10)
            return;
        LastLogged[what] = Now;
        Log.Write($"Trouble with {what}: {e}");
    }

    // ------------------------------------------------------------------ the world

    private static AiBrain? BrainOf(PowerableBlockComponent block)
    {
        if (All.TryGetValue(block, out var b))
            return b;
        if (!Blocks.IsOurs(block.Definition?.Guid) || block.Grid == null)
            return null;
        b = All[block] = new AiBrain(block) { Id = _nextId++ };
        var s = b.Settings;
        Log.Write($"Found {b}: {s.Behavior}, follows {(s.FollowShip.Length == 0 ? "the player" : $"'{s.FollowShip}'")}, {s.Min}-{s.Max} m, route of {s.Route.Length} steps{(s.Playing ? $", playing step {s.Step + 1}" : "")}.");
        b.AfterLoad(pasted: _time - _started > 30);
        return b;
    }

    private static void Scan(Session server)
    {
        var seen = new HashSet<PowerableBlockComponent>();
        foreach (var e in server.GetEntitiesOfType<PowerableBlockComponent>())
            if (e.TryGet<PowerableBlockComponent>() is { } block && BrainOf(block) != null)
                seen.Add(block);
        foreach (var gone in All.Keys.Where(b => !seen.Contains(b)).ToList())
        {
            var brain = All[gone];
            All.Remove(gone);
            Guard("a removed block", brain.Gone);
        }
    }

    private static CubeGridComponent? FindSeat(Session server)
    {
        if (Board.Seat is not { } key)
            return null;
        CubeGridComponent? best = null;
        double nearest = 500;
        foreach (var e in server.GetEntitiesOfType<SeatComponent>())
            if (e.TryGet<CubeBlockComponent>() is { } block && Matches(block, key, out double distance) && distance < nearest)
                (best, nearest) = (block.Grid, distance);
        return best;
    }

    private static void TrackPlayer(double now)
    {
        if (Board.Player is not Vector3D at)
        {
            _playerAt = null;
            return;
        }
        double dt = now - _playerTime;
        if (_playerAt is { } before && dt < 0.1)
            return;
        // Taken over a tenth of a second and smoothed: the client moves the player in steps of its own.
        Vector3 speed = _playerAt is { } last && dt < 1 ? (Vector3)((at - last) / dt) : Vector3.Zero;
        _playerSpeed = speed.Length() > 300 ? Vector3.Zero : _playerSpeed * 0.6f + speed * 0.4f;
        _playerAt = at;
        _playerTime = now;
    }

    public static BlockKey KeyOf(CubeBlockComponent block) => new(block.Definition.Guid, block.GetFirstOccupiedCell(), block.Data.GetWorldTransform().Position);

    private static bool Matches(CubeBlockComponent block, BlockKey key, out double distance)
    {
        distance = double.MaxValue;
        if (block.Grid == null || block.Definition?.Guid != key.Definition || block.GetFirstOccupiedCell() != key.Cell)
            return false;
        distance = Vector3D.Distance(block.Data.GetWorldTransform().Position, key.Position);
        return true;
    }

    public static bool SameShip(CubeGridComponent a, CubeGridComponent b) => ReferenceEquals(a, b) || a.GetAllGridsInShip().Contains(b.Entity);

    /// <summary>Other ships of the same owner.</summary>
    private static IEnumerable<(Entity Entity, CubeGridComponent Grid)> Fleet(CubeGridComponent own)
    {
        if (own.Entity.TryGet<OwnershipComponent>() is not { } mine)
            yield break;
        var joined = own.GetAllGridsInShip().ToHashSet();
        foreach (var e in _session!.GetEntitiesOfType<CubeGridComponent>())
            if (!ReferenceEquals(e, own.Entity) && !joined.Contains(e) && e.TryGet<CubeGridComponent>() is { } grid
                && e.TryGet<OwnershipComponent>() is { } theirs && theirs.Owner.Equals(mine.Owner))
                yield return (e, grid);
    }

    /// <summary>After a load: the ship of that name nearest to where it was.</summary>
    public static Entity? FindShip(CubeGridComponent own, string name, double[]? at)
    {
        var named = Fleet(own).Where(f => f.Grid.DisplayName.ToString() == name).Select(f => f.Entity).ToList();
        if (named.Count == 0)
            return null;
        Vector3D place = at is { Length: 3 } ? new Vector3D(at[0], at[1], at[2]) : own.Entity.Data.GetWorldTransform().Position;
        return named.MinBy(e => Vector3D.Distance(ShipParts.Read(e).Position, place));
    }

    // ------------------------------------------------------------------ for the screens

    private static void Publish(Session server, AiBrain? own, double now)
    {
        var views = new List<AiView>();
        var markers = new List<RouteMarker>();
        foreach (var b in All.Values.Where(b => b.Alive).OrderBy(b => b.Id))
        {
            b.Remember();
            bool selected = Board.Found?.Id == b.Id;
            var ships = Array.Empty<ShipChoice>();
            if (selected)
            {
                var here = ShipParts.Read(b.Grid.Entity);
                ships = Fleet(b.Grid).Select(f => (Grid: f.Grid, Spot: ShipParts.Read(f.Entity)))
                    .Select(f => new ShipChoice(f.Grid.DisplayName.ToString(), f.Spot.Position, Math.Max(0, Vector3D.Distance(f.Spot.Position, here.Position) - f.Spot.Radius - here.Radius)))
                    .Where(f => f.Distance <= Tuning.PickRange).OrderBy(f => f.Name).ThenBy(f => f.Position.X).Take(12).ToArray();
            }
            views.Add(new AiView(b.Id, b.Name, b.Ship, b.Settings, b.Status, b.Recorder != null, ships));
            int n = 0;
            foreach (var step in b.Recorder?.Steps ?? b.Settings.Route)
                if (step.Kind == StepKind.Marker)
                    markers.Add(new RouteMarker($"{MarkerPrefix}{b.Ship} route {++n}", step.Position));
        }
        Board.Blocks = views;
        // Not right after loading: blocks are still coming in, and markers of theirs would be taken for leftovers.
        Board.Markers = now - _started > 15 ? markers : null;
        Board.HudLine = own == null ? null
            : own.Recorder != null ? $"AI CONTROL - {own.Status}"
            : own.Flying ? $"AI CONTROL is flying this ship\n{own.Status}"
            : null;
    }

    /// <summary>The terminal knows blocks by secure ids; find out which of ours the selected one is.</summary>
    private static void FindSelected(Session server)
    {
        if (Board.Selected is not EntityId key || key.Equals(_asked))
            return;
        _asked = key;
        var entity = server.SessionComponents.Components.OfType<ISecureEntityIds>().FirstOrDefault()?.TryGetEntity(key, null);
        if (entity?.TryGet<PowerableBlockComponent>() is { } block && BrainOf(block) is { } b)
            Board.Found = new FoundBlock(key, b.Id);
    }

    // ------------------------------------------------------------------ what players ask for

    private static void Obey(ServerCommand c)
    {
        if (All.Values.FirstOrDefault(b => b.Id == c.Id) is not { Alive: true } b)
            return;
        var s = b.Settings;
        switch (c.What)
        {
            case Command.SetBehavior when Enum.IsDefined((Behavior)c.Value): b.SetBehavior((Behavior)c.Value); break;
            case Command.FollowPlayer: b.Follow(null); break;
            case Command.FollowShip when c.Ship != null: b.Follow(c.Ship); break;
            case Command.SetMin: b.Change(s.WithMin(c.Value)); break;
            case Command.SetMax: b.Change(s.WithMax(c.Value)); break;
            case Command.SetAutoMark: b.Change(s with { AutoMark = c.Value != 0 }); break;
            case Command.SetInterval: b.Change(s with { Interval = Math.Clamp(c.Value, AiSettings.LeastInterval, AiSettings.MostInterval) }); break;
            case Command.ClearRoute: b.ClearRoute(); break;
            case Command.Record or Command.Mark or Command.Play: Use(b.Block, c.What); break;
        }
    }

    /// <summary>The three actions that are on toolbars too.</summary>
    public static bool Use(PowerableBlockComponent block, Command what)
    {
        if (_session == null || BrainOf(block) is not { Alive: true } b)
            return false;
        switch (what)
        {
            case Command.Record: b.ToggleRecording(); return true;
            case Command.Mark: b.SetMarker(); return true;
            case Command.Play: b.TogglePlaying(); return true;
            default: return false;
        }
    }

    /// <summary>The ship's lights were switched by a pilot.</summary>
    public static void LightsToggled(CubeGridComponent grid)
    {
        foreach (var b in All.Values)
            if (b.Recorder != null && b.Alive && ReferenceEquals(b.Grid, grid))
                b.Recorder.Lights();
    }
}
