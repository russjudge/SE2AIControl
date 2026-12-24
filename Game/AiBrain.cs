using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2AIControl.Game;

/// <summary>
/// One AI Control block at work: decides every tick what its ship should do and holds the stick while it does.
/// Danger comes first (if it is told to care), then the route or the one it follows. Server scene thread only.
/// </summary>
internal sealed class AiBrain
{
    private readonly record struct Leader(string Name, Vector3D Position, Vector3 Velocity, double Radius, bool Player = false);

    private readonly Escort _escort = new();
    private readonly Threats _threats = new();
    private readonly Mover _mover = new();
    private ShipParts _parts;
    private ShipControl? _control;             // non-null while it flies the ship
    private ShipProbe? _probe;
    private Replay? _replay;
    private Entity? _followed;
    private double _nextParts, _nextProbe, _nextLog, _ramUntil, _backUntil;
    private bool _chasing, _fighting, _heldFire, _inCharge = true;
    private Vector3D? _resumeAt;               // where it left its route to deal with a threat
    private string _doing = "";
    private string? _logged;

    public required int Id { get; init; }
    public PowerableBlockComponent Block { get; }
    public string Status { get; private set; } = "";
    public Recorder? Recorder { get; private set; }
    public bool Flying => _control != null;
    public bool Alive => Block.Entity.CompositionData != null && Block.Grid != null;
    public CubeGridComponent Grid => Block.Grid;
    public string Name => Block.DisplayName.ToString();
    public string Ship => Block.Grid.DisplayName.ToString();
    public AiSettings Settings => SettingsStore.Of(Block);
    public void Change(AiSettings s) => SettingsStore.Set(Block, s);

    public AiBrain(PowerableBlockComponent block)
    {
        Block = block;
        _parts = new ShipParts { Grid = block.Grid };
    }

    /// <summary>A ship saved in flight comes back with its stick still held and its guns perhaps firing.</summary>
    /// <param name="pasted">Placed or pasted while the world runs, so not where its route was going on.</param>
    public void AfterLoad(bool pasted)
    {
        if (pasted && Settings.Playing)
            Change(Settings with { Playing = false, Step = 0 });
        if (!Settings.Flown)
            return;
        Change(Settings with { Flown = false });
        _parts.Refresh(Block);
        foreach (var w in _parts.Guns.Fixed)
            w.IsShooting = false;
        if (ShipControl.ReleaseLeftover(Grid.Entity))
            Log.Write($"'{Ship}' was being flown when the world was saved; its controls were let go of first.");
    }

    // ------------------------------------------------------------------ what players ask for

    public void ToggleRecording()
    {
        if (Recorder != null)
        {
            StopRecording("Recording stopped");
            return;
        }
        if (!Block.Working)
            Board.Messages.Enqueue($"{Name}: switched off, damaged or without power");
        else if (!_inCharge)
            Board.Messages.Enqueue($"{Name}: another AI Control block flies this ship");
        else if (Settings.Follows)
            Board.Messages.Enqueue($"{Name}: choose one of the Free Roam behaviors to record a route");
        else
        {
            StopPlaying(null);
            Release();
            Refresh();
            Recorder = new Recorder(_parts);
            Change(Settings with { Route = Array.Empty<RouteStep>(), Step = 0 });
            Board.Messages.Enqueue($"{Name}: recording this flight");
            Log.Write($"{this}: recording started.");
        }
    }

    private void StopRecording(string why)
    {
        if (Recorder is not { } r)
            return;
        Recorder = null;
        r.Close();
        if (!Alive)
            return;
        if (ShipControl.TryRead(Grid.Entity, ShipControl.Middle(Grid.Entity), out var ship))
            r.Mark(ship);
        Change(Settings with { Route = r.Steps, Step = 0 });
        Board.Messages.Enqueue($"{Name}: {why}, {r.Markers} markers");
        Log.Write($"{this}: {why}, {r.Steps.Length} steps.");
    }

    public void SetMarker()
    {
        if (Recorder == null)
            Board.Messages.Enqueue($"{Name}: start recording first");
        else if (ShipControl.TryRead(Grid.Entity, ShipControl.Middle(Grid.Entity), out var ship))
        {
            Recorder.Mark(ship);
            Board.Messages.Enqueue($"{Name}: marker {Recorder.Markers} set");
        }
    }

    public void TogglePlaying()
    {
        var s = Settings;
        if (s.Playing)
        {
            StopPlaying("Playback stopped");
            return;
        }
        if (Recorder != null)
            StopRecording("Recording stopped");
        s = Settings;
        string? problem = !Block.Working ? "switched off, damaged or without power"
            : !_inCharge ? "another AI Control block flies this ship"
            : s.Follows ? "choose one of the Free Roam behaviors to play a route"
            : s.Route.Length < 2 ? "there is no recorded route" : null;
        if (problem != null)
        {
            Board.Messages.Enqueue($"{Name}: {problem}");
            return;
        }
        Refresh();
        Vector3D at = ShipParts.Read(Grid.Entity).Position;
        Change(s with { Playing = true, Step = Replay.First(s.Route, _parts.Docked || _parts.Parked, at) });
        _replay = null;
        _resumeAt = null;
        Board.Messages.Enqueue($"{Name}: playing the recorded route");
        Log.Write($"{this}: playback started at step {Settings.Step + 1} of {s.Route.Length}.");
    }

    private void StopPlaying(string? why)
    {
        if (!Settings.Playing)
            return;
        Change(Settings with { Playing = false, Step = 0 });
        _replay?.Interrupted();
        _replay = null;
        _resumeAt = null;
        Release();
        if (why == null)
            return;
        Board.Messages.Enqueue($"{Name}: {why}");
        Log.Write($"{this}: {why}.");
    }

    public void ClearRoute()
    {
        StopRecording("Recording stopped");
        StopPlaying(null);
        Change(Settings with { Route = Array.Empty<RouteStep>(), Step = 0 });
    }

    public void SetBehavior(Behavior b)
    {
        Change(Settings with { Behavior = b });
        if (Settings.Follows)
        {
            StopRecording("Recording stopped");
            StopPlaying("Playback stopped");
        }
        _threats.Clear();
        _chasing = _fighting = false;
        Log.Write($"{this}: {b}.");
    }

    public void Follow(ShipChoice? ship)
    {
        _followed = null;
        _chasing = false;
        Change(Settings with { FollowShip = ship?.Name ?? "", FollowAt = ship == null ? null : new[] { ship.Position.X, ship.Position.Y, ship.Position.Z } });
        Log.Write($"{this}: follows {(ship == null ? "the player" : $"'{ship.Name}'")}.");
    }

    // ------------------------------------------------------------------ every tick

    private void Refresh()
    {
        if (!ReferenceEquals(_parts.Grid, Grid))
        {
            // The block's piece of the ship broke off, or was merged into another.
            _parts.Guns.CeaseFire();
            Release();
            StopRecording("Recording stopped");
            _parts = new ShipParts { Grid = Grid };
        }
        _parts.Refresh(Block);
    }

    /// <param name="inCharge">False if another AI Control block on the same ship is.</param>
    public void Tick(bool inCharge, double now)
    {
        _inCharge = inCharge;
        if (!Block.Working || !inCharge)
        {
            StopRecording("Recording stopped");
            Release();
            _threats.Clear();
            Status = inCharge ? !Block.Enabled ? "Off" : !Block.Functional ? "Not finished, or damaged" : "No power" : "Another AI Control block flies this ship";
            return;
        }
        if (now >= _nextParts || !ReferenceEquals(_parts.Grid, Grid))
        {
            _nextParts = now + 1;
            Refresh();
        }
        var s = Settings;
        if (Recorder != null)
        {
            if (ShipControl.TryRead(Grid.Entity, ShipControl.Middle(Grid.Entity), out var piloted))
                Recorder.Tick(piloted, s.AutoMark ? s.Interval : 0, now);
            Status = $"Recording: {Recorder.Markers} markers, {Recorder.Steps.Length - Recorder.Markers} actions";
            if (Recorder.Full)
                StopRecording("The route is full, recording stopped");
            return;
        }

        bool aboard = ServerSide.SeatGrid is { } seat && ServerSide.SameShip(seat, Grid);
        if (ShipParts.IsStatic(Grid.Entity))
        {
            Release();
            Status = "This is a station: it can't fly";
            return;
        }
        Leader? leader = null;
        if (s.Follows && !FindLeader(s, now, out leader, out string missing))
        {
            Release();
            Status = missing;
            return;
        }

        var here = ShipParts.Read(Grid.Entity);
        if (s.Defends || s.Attacks)
            _threats.Update(ServerSide.World, Grid, here.Position, leader?.Position, s.Attacks, s.Attacks && s.Follows ? s.Max + _parts.Guns.Reach(now) : double.MaxValue, now);
        else
            _threats.Clear();
        var enemy = _threats.Current is { Alive: true } e ? e : null;

        // A pilot at the controls has the last word, except over a playback started from there.
        if (aboard && !s.Playing)
        {
            Release();
            Status = s.Follows ? "Waiting: you are at the controls" : "Ready" + (enemy != null ? $". Threat: {enemy.Name}" : "");
            return;
        }
        if (!s.Follows && !s.Playing && enemy == null)
        {
            Release();
            Status = s.Route.Length > 1 ? "Ready to play its route" : "Ready. No route recorded yet";
            return;
        }
        bool held = _parts.Docked || _parts.Parked;
        if (enemy == null && _heldFire)
        {
            // It fired at a threat while docked or parked, and that is over. Once only: a route may fire them too.
            _heldFire = false;
            _parts.Guns.CeaseFire();
        }
        if (held && (s.Follows || enemy != null))
        {
            Release(keepFiring: enemy != null);
            _heldFire = enemy != null;
            if (enemy != null)
            {
                var (at, velocity, radius) = enemy.Read();
                _parts.Guns.FireAt(_parts.Guns.Lead(here.Position, here.Velocity, at, velocity), radius, Friends(leader), Grid, enemy.Body, now);
            }
            Status = (enemy != null ? $"Threat: {enemy.Name}. " : "") + (_parts.Docked ? "The ship is docked: undock it first" : "The ship is parked: release its landing gear first");
            return;
        }
        if (!TakeOver(now) || !ShipControl.TryRead(Grid.Entity, _control!.MiddlePoint, out var ship))
            return;

        ship.Nose = _parts.Forward;
        var around = new Surroundings(_probe!.ShipRadius, _probe.Others, _probe, Array.Empty<ScoutTrack>());
        FlightCommand cmd;
        if (enemy != null)
        {
            if (!_fighting)
            {
                _fighting = true;
                _mover.Reset();
                _ramUntil = _backUntil = 0;
                if (s.Playing)
                {
                    _replay?.Interrupted();
                    _resumeAt ??= ship.Position;
                }
                Board.Messages.Enqueue($"{Ship}: threat, {enemy.Name}");
            }
            cmd = Fight(ref ship, s, enemy, leader, around, now);
        }
        else
        {
            if (_fighting)
            {
                _fighting = false;
                _probe.Target = null;
                _parts.Guns.CeaseFire();
                _mover.Reset();
                _chasing = true;
            }
            if (leader is { } l)
                cmd = FollowLeader(ship, s, l, around, now);
            else if (_resumeAt is { } back)
            {
                double left = Vector3D.Distance(ship.Position, back);
                _doing = $"Going back to where it left its route, {left:0} m";
                cmd = _mover.Go(ship, back, Vector3.Zero, Tuning.Cruise, 0, null, around, now);
                if (left < 5 || _mover.Obstructed && left < around.ShipRadius * 2 + 15)
                {
                    _resumeAt = null;
                    _mover.Reset();
                }
            }
            else
                cmd = Play(ship, s, around, now);
        }
        if (_control == null)
            return;   // it finished or gave up just now
        Grid.Entity.Data.TryRemove<TargetControlData>();   // where a pilot was last aiming; the AI turns the ship
        _control.Write(cmd);
        if (_fighting && _parts.Guns.Held.Length > 0)
            _doing += ", " + _parts.Guns.Held;
        Status = _doing;
        if (now >= _nextLog)
        {
            _nextLog = now + 5;
            string line = $"{this}: {_doing}; {_mover.Debug}";
            if (line != _logged)
                Log.Write($"{line}, {ship.Velocity.Length():0.0} m/s.");
            _logged = line;
        }
    }

    private bool TakeOver(double now)
    {
        if (_control != null)
        {
            if (now >= _nextProbe)
            {
                _nextProbe = now + 1;
                _probe!.Refresh();
                _control.SetSpeedLimiter(off: true);
            }
            return true;
        }
        var middle = ShipControl.Middle(Grid.Entity);
        if (!ShipControl.TryRead(Grid.Entity, middle, out var ship))
        {
            Status = "The ship can't be read";
            return false;
        }
        if (ShipControl.MissingThrust(ship) is { } missing)
        {
            Status = "Can't fly: " + missing;
            return false;
        }
        _control = new ShipControl(Grid.Entity, Grid, () => ToString()) { MiddlePoint = middle };
        _control.Setup();
        _probe = new ShipProbe(ServerSide.World, Grid.Entity, Grid, middle);
        _probe.Refresh();
        _nextProbe = now + 1;
        _mover.Reset();
        _chasing = true;
        Change(Settings with { Flown = true });
        Log.Write($"{this}: takes the controls; {_probe.Summary}.");
        return true;
    }

    /// <summary>Hands off the stick and the triggers.</summary>
    /// <param name="keepFiring">Only the stick: the caller sees to the guns.</param>
    public void Release(bool keepFiring = false)
    {
        if (!keepFiring)
            _parts.Guns.CeaseFire();
        _fighting = false;
        if (_control is not { } control)
            return;
        _control = null;
        _replay?.Interrupted();
        _replay = null;
        var probe = _probe;
        _probe = null;
        control.Release("the collision look-ahead", () => probe?.Dispose());
        if (Alive)
            Change(Settings with { Flown = false });
        // Also when the block itself is gone: the rest of the ship would go on thrusting.
        var ship = _parts.Grid.Entity;
        if (ship.CompositionData == null)
            return;
        control.Release("the stick", () => ShipControl.ReleaseLeftover(ship));
        control.Release("the ship's physics", () => ShipControl.KeepAwake(ship, false));
        Log.Write($"{this}: lets go of the controls.");
    }

    /// <summary>The world is gone: frees the shapes the physics engine keeps for the look-ahead, and touches nothing else.</summary>
    public void DropProbe()
    {
        var probe = _probe;
        _probe = null;
        _control = null;
        probe?.Dispose();
    }

    /// <summary>The block is gone (the world isn't).</summary>
    public void Gone()
    {
        StopRecording("Recording stopped");
        Release();
    }

    // ------------------------------------------------------------------ following

    private bool FindLeader(AiSettings s, double now, out Leader? leader, out string missing)
    {
        leader = null;
        missing = "";
        if (s.FollowShip.Length == 0)
        {
            if (ServerSide.SeatGrid is { } seat)
            {
                if (ServerSide.SameShip(seat, Grid))
                {
                    missing = "Waiting: you are aboard this ship";
                    return false;
                }
                var (at, velocity, radius) = ShipParts.Read(seat.Entity);
                leader = new Leader("you", at, velocity, radius, Player: true);
                return true;
            }
            if (ServerSide.PlayerSpot is not var (position, speed))
            {
                missing = "Waiting: can't tell where you are";
                return false;
            }
            leader = new Leader("you", position, speed, 1, Player: true);
            return true;
        }
        if (_followed?.CompositionData == null || _followed.TryGet<CubeGridComponent>() == null)
            _followed = ServerSide.FindShip(Grid, s.FollowShip, s.FollowAt);
        if (_followed?.TryGet<CubeGridComponent>() is not { } grid)
        {
            missing = $"Can't find '{s.FollowShip}'";
            return false;
        }
        if (ServerSide.SameShip(grid, Grid))
        {
            missing = $"'{s.FollowShip}' is joined to this ship";
            return false;
        }
        var spot = ShipParts.Read(_followed);
        leader = new Leader(grid.DisplayName.ToString(), spot.Position, spot.Velocity, spot.Radius);
        return true;
    }

    /// <summary>Keeps the name and place of the ship it follows up to date, so that a save has them.</summary>
    public void Remember()
    {
        if (_followed?.CompositionData == null || _followed.TryGet<CubeGridComponent>() is not { } grid)
            return;
        var at = ShipParts.Read(_followed).Position;
        var s = Settings;
        if (s.FollowShip.Length > 0 && (s.FollowAt == null || Vector3D.Distance(new Vector3D(s.FollowAt[0], s.FollowAt[1], s.FollowAt[2]), at) > 0.5 || s.FollowShip != grid.DisplayName.ToString()))
            Change(s with { FollowShip = grid.DisplayName.ToString(), FollowAt = new[] { at.X, at.Y, at.Z } });
    }

    /// <summary>The range it keeps, between the middles of both; never so close that they would touch.</summary>
    private static (double Low, double High) Range(AiSettings s, Leader l, double radius)
    {
        double low = Math.Max(s.Min, radius + l.Radius + 5);
        return (low, Math.Max(s.Max, low + 5));
    }

    private FlightCommand FollowLeader(in ShipState ship, AiSettings s, Leader l, Surroundings around, double now)
    {
        var (low, high) = Range(s, l, around.ShipRadius);
        Vector3D rel = ship.Position - l.Position;
        double d = rel.Length();
        if (l.Player)
        {
            _doing = $"Following you, {d:0} m away";
            if (_escort.Next(ship.Position, l.Position, l.Velocity, low, high) is not { } to)
                return FlightController.Hold(ship);
            if (_mover.Note.Length > 0)
                _doing += ", " + _mover.Note;
            return _mover.Go(ship, to.Goal, to.Speed, Tuning.Cruise, 0, Vector3D.Distance(ship.Position, to.Goal) > 60 ? null : l.Position, around, now);
        }
        Vector3D dir = d > 0.1 ? rel / d : new Vector3D(0, 1, 0);
        Vector3D spot = l.Position + dir * (low + (high - low) * 0.3);
        double off = Vector3D.Distance(ship.Position, spot), moving = l.Velocity.Length();
        if (d < low || d > high || moving > 2)
            _chasing = true;
        else if (off < 2 && moving < 0.5 && ship.Velocity.Length() < 0.5)
            _chasing = false;
        _doing = $"Following {l.Name}, {d:0} m away" + (low > s.Min + 0.5 ? $" (it can't get closer than {low:0} m without touching)" : "");
        if (!_chasing)
            return FlightController.Hold(ship);
        if (_mover.Note.Length > 0)
            _doing += ", " + _mover.Note;
        return _mover.Go(ship, spot, l.Velocity, Tuning.Cruise, 0, off > 60 ? null : l.Position, around, now);
    }

    // ------------------------------------------------------------------ the route

    private FlightCommand Play(in ShipState ship, AiSettings s, Surroundings around, double now)
    {
        _replay ??= new Replay(_parts, _control!, s.Route, s.Step, _mover);
        var cmd = _replay.Tick(ship, around, now);
        _doing = "Playing its route: " + _replay.Detail;
        if (_replay.Step != s.Step)
            Change(Settings with { Step = _replay.Step });   // a save picks up from here
        if (_replay.Failed is { } why)
            StopPlaying("Playback stopped: " + why);
        else if (_replay.Done)
            StopPlaying("Playback finished");
        return cmd;
    }

    // ------------------------------------------------------------------ danger

    /// <summary>Who must not be hit: the one it follows, and everyone on foot who is no enemy.</summary>
    private List<(Vector3D Position, double Radius)> Friends(Leader? leader)
    {
        var all = new List<(Vector3D, double)>();
        // Someone sitting in this very ship isn't in the way of its guns.
        double hull = ShipParts.Read(Grid.Entity).Radius;
        bool aboard = ServerSide.SeatGrid is { } seat && ServerSide.SameShip(seat, Grid);
        foreach (var p in _threats.Bystanders())
            if (!aboard || Vector3D.Distance(p.Position, ShipParts.Read(Grid.Entity).Position) > hull)
                all.Add(p);
        if (leader is { } l)
            all.Add((l.Position, l.Radius));
        return all;
    }

    private FlightCommand Fight(ref ShipState ship, AiSettings s, Enemy enemy, Leader? leader, Surroundings around, double now)
    {
        var (at, velocity, radius) = enemy.Read();
        var guns = _parts.Guns;
        bool armed = guns.AnyReady(now);
        if (guns.Facing(now) is { } facing)
            ship.Nose = facing;   // point the guns, not the cockpit
        Vector3D aim = guns.Lead(ship.Position, ship.Velocity, at, velocity);
        guns.FireAt(aim, radius, Friends(leader), Grid, enemy.Body, now);
        aim = guns.Sight(aim, ship.Position, now);
        // Someone on foot stands on something: stay above that.
        Vector3D lift = enemy.Up * around.ShipRadius;
        Vector3D away = ship.Position - at;
        double d = Math.Max(0.1, away.Length());
        away /= d;
        _probe!.Target = null;

        if (s.Defends && leader is { } l)
        {
            // Between the threat and what it protects.
            var (low, high) = Range(s, l, around.ShipRadius);
            _doing = $"Shielding {l.Name} from {enemy.Name}, {d:0} m away";
            Vector3 along = l.Velocity;
            if (Guard.Between(l.Position, at, low, high, around.ShipRadius + radius + 3) is not { } spot)
            {
                // No room there: help from where it is, but not from far off.
                _doing += ", no room between";
                Vector3D rel = ship.Position - l.Position;
                double off = Math.Max(0.1, rel.Length()), stay = low + (high - low) * 0.3;
                spot = off > stay ? l.Position + rel / off * stay : ship.Position;
                lift = new Vector3D(0, 0, 0);
                if (off <= stay)
                    along = Vector3.Zero;   // they may come to it: it doesn't back away
            }
            double keep = around.ShipRadius + l.Radius + 4;
            Vector3D goTo = Guard.Around(ship.Position, spot + lift, l.Position, keep);
            if (goTo != spot + lift)
                along = Vector3.Zero;
            return _mover.Go(ship, goTo, along, Guard.Careful(ship.Position, l.Position, keep, Tuning.Cruise), 0, aim, around, now);
        }
        if (s.Defends)
        {
            _doing = $"Getting away from {enemy.Name}, {d:0} m away";
            // With guns to use it backs off facing the threat; without any it turns and runs.
            Vector3D? face = guns.Facing(now) != null && d < guns.Reach(now) ? aim : null;
            return _mover.Go(ship, ship.Position + away * Tuning.RunTo, Vector3.Zero, Tuning.Cruise * 2, Tuning.Cruise, face, around, now);
        }

        Vector3D goal;
        Vector3 pace = velocity;
        Vector3D? look = aim;
        double arrive = 0, cruise = Tuning.Cruise;
        double touch = around.ShipRadius + radius;
        if (armed)
        {
            double stand = Math.Max(touch + 20, Math.Min(guns.Reach(now) * 0.5, enemy.Person ? 80 : 300));
            goal = at + away * stand + lift;
            _doing = $"Attacking {enemy.Name}, {d:0} m away";
        }
        else if (now < _backUntil && d < touch + 120)
        {
            goal = at + away * (touch + 150);
            _doing = $"Backing off to ram {enemy.Name} again";
        }
        else
        {
            // Ram it: don't look out for this one ship, and don't slow down for it.
            if (d < touch * 1.1 && (ship.Velocity - velocity).Length() < 5)
            {
                if (_ramUntil <= 0)
                    _ramUntil = now + 1.5;
                else if (now > _ramUntil)
                {
                    _backUntil = now + 8;
                    _ramUntil = 0;
                }
            }
            else
                _ramUntil = 0;
            _probe.Target = enemy.Body;
            goal = at;
            arrive = cruise;
            look = at;
            _doing = $"Ramming {enemy.Name}, {d:0} m away";
        }
        if (leader is { } home)
        {
            // Never beyond its range from what it follows.
            double high = Range(s, home, around.ShipRadius).High * 0.95;
            Vector3D from = goal - home.Position;
            if (from.Length() > high)
            {
                goal = home.Position + from / from.Length() * high;
                pace = home.Velocity;
                arrive = 0;
                _doing += ", as far as its range allows";
            }
            double keep = around.ShipRadius + home.Radius + 4;
            Vector3D way = Guard.Around(ship.Position, goal, home.Position, keep);
            if (way != goal)
                (goal, pace, arrive) = (way, Vector3.Zero, 0);
            cruise = Guard.Careful(ship.Position, home.Position, keep, cruise);
        }
        return _mover.Go(ship, goal, pace, cruise, arrive, look, around, now);
    }

    public override string ToString() => Alive ? $"AI {Id} '{Name}' on '{Ship}'" : $"AI {Id}";
}
