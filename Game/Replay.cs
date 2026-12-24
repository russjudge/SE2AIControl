using Keen.Game2.Simulation.GameSystems.Toolbars;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using AlignStatus = Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockCounterpartAlignmentComponent.Status;

namespace SE2AIControl.Game;

/// <summary>Flies a recorded route step by step and does at each one what the pilot did there. Server scene thread only.</summary>
internal sealed class Replay
{
    private const double DockReach = 60, SettleSeconds = 20;

    private readonly ShipParts _parts;
    private readonly ShipControl _control;
    private readonly RouteStep[] _route;
    private readonly Mover _mover;
    private double _since = double.NaN, _nextTry;
    private int _phase;                       // 0 going there, 1 settling, 2 waiting, 3 doing it
    private DockPilot? _dockPilot;
    private ConnectorComponent? _plug, _dock;
    private Vector3D? _from;                  // the start of a short straight move
    private Vector3D _away;                   // straight out of the dock, or off the ground
    private Vector3D? _departFrom;            // it has just been let go of: back off from here first
    private double _departAt;
    private double _lettingGo = double.NaN;    // since when it tries to undock
    private bool _wasHeld, _tracing;
    private bool _landed;                     // it is docked or parked because the route says so

    public int Step { get; private set; }
    public bool Done => Step >= _route.Length;
    public string? Failed { get; private set; }
    public string Detail { get; private set; } = "";

    public Replay(ShipParts parts, ShipControl control, RouteStep[] route, int step, Mover mover)
    {
        (_parts, _control, _route, Step, _mover) = (parts, control, route, step, mover);
    }

    /// <summary>
    /// Where to begin. A route recorded from a dock starts with the ship in it; begun from anywhere else, it starts
    /// where the ship has left the dock.
    /// </summary>
    public static int First(RouteStep[] route, bool held, Vector3D ship)
    {
        int leave = Array.FindIndex(route, s => s.Kind is StepKind.Dock or StepKind.Park or StepKind.Undock or StepKind.Unpark);
        if (leave < 0 || route[leave].Kind is StepKind.Dock or StepKind.Park)
            return 0;
        return held && Vector3D.Distance(route[leave].Position, ship) < 5 ? 0 : leave + 1;
    }

    /// <summary>The ship was taken off the route for a while: take up the current step from its beginning.</summary>
    public void Interrupted()
    {
        Restart();
        _departFrom = null;
        _wasHeld = false;
    }

    private void Restart()
    {
        StopAligning();
        _tracing = false;
        _lettingGo = double.NaN;
        _phase = 0;
        _since = double.NaN;
        _from = null;
        _dockPilot = null;
        _plug = _dock = null;
        _mover.Reset();
    }

    private void Next()
    {
        Restart();
        Step++;
    }

    public FlightCommand Tick(in ShipState ship, Surroundings around, double now)
    {
        if (Done)
            return default;
        var step = _route[Step];
        if (double.IsNaN(_since))
            _since = now;
        Detail = $"step {Step + 1} of {_route.Length}";
        bool held = _parts.Docked || _parts.Parked;
        double dist = Vector3D.Distance(ship.Position, step.Position);

        // However it came loose - this route's own undocking, or a toolbar slot that did it - it backs off straight first.
        if (held)
        {
            _wasHeld = true;
            _departFrom = null;
            _away = WayOut(ship);
        }
        else if (_wasHeld)
        {
            _wasHeld = _landed = false;
            _departFrom = ship.Position;
            _departAt = now;
        }
        if (_departFrom is { } start)
        {
            Detail += ", leaving";
            if (Vector3D.Distance(ship.Position, start) < 4 && now - _departAt < 20)
                return FlightController.FlyLine(ship, start, _away, 5, 1.5, ship.Attitude);
            _departFrom = null;
            Restart();
            _since = now;
        }

        switch (step.Kind)
        {
            case StepKind.Undock or StepKind.Unpark:
                if (step.Wait > 0 && _phase == 0 && held && now - _since < step.Wait)
                {
                    Detail += $", waiting {step.Wait - (now - _since):0} s";
                    return default;
                }
                if (!held)
                {
                    Next();   // it has left, or it never was docked here
                    return FlightController.Hold(ship);
                }
                return LetGo(now);
            case StepKind.Dock:
                if (_parts.Connectors.Any(c => ShipParts.IsAt(c.Entity, step.Data ?? Array.Empty<int>()) && c.IsConnected) && _dockPilot != null)
                {
                    _landed = true;
                    Next();
                    return default;
                }
                break;
        }
        if (held && dist > 3 && !_landed)
            return LetGo(now);   // it isn't where the route goes on
        if (held)
            return Act(step, ship, now, true);

        if (step.Kind == StepKind.Dock)
            return DockAt(step, ship, around, now);

        // Close to a dock it is about to use, the docking itself finds the way; only what was pressed there is left to do.
        if (NearNextDock(step))
        {
            if (step.Kind != StepKind.Marker)
                return Act(step, ship, now, false);
            Next();
            return FlightController.Hold(ship);
        }

        bool exact = step.Wait > 0 || step.Kind == StepKind.Park || Step == _route.Length - 1;
        if (_phase == 0)
        {
            double cruise = Math.Clamp(step.Speed, Tuning.SlowestReplay, 200);
            if (dist < (exact ? 4 : Math.Max(3, ship.Velocity.Length() * 0.35)))
            {
                if (!exact)
                    return Act(step, ship, now, false);
                _phase = 1;
                _since = now;
                _from = ship.Position;
            }
            else if (_tracing || _mover.Obstructed && dist < around.ShipRadius * 2 + 15 && OnRecordedLine(ship.Position))
            {
                // Something is right there, and the pilot went past it all the same: slowly along the same line, turned the same way.
                _tracing = true;
                Detail += $", {dist:0} m to go, slowly";
                Vector3D along = step.Position - _route[Step - 1].Position;
                return FlightController.FlyLine(ship, step.Position, along / along.Length(), 0, 2, Pose(step, ship));
            }
            else
            {
                Detail += _mover.Note.Length > 0 ? $", {dist:0} m to go, {_mover.Note}" : $", {dist:0} m to go";
                return _mover.Go(ship, step.Position, Vector3.Zero, cruise, exact ? 0 : PassSpeed(ship, step, cruise), null, around, now, close: true);
            }
        }
        // The last metres, and holding still there: turned the way the pilot had it.
        var pose = Pose(step, ship);
        Vector3D line = step.Position - _from!.Value;
        double length = line.Length();
        var hold = FlightController.FlyLine(ship, step.Position, length > 0.05 ? line / length : pose.Nose, 0, 1.5, pose);
        if (_phase == 1)
        {
            Detail += ", lining up";
            if (hold.Distance < 0.4 && hold.AlignmentDeg < 3 && hold.Speed < 0.3 || now - _since > SettleSeconds)
            {
                _phase = 2;
                _since = now;
            }
            return hold;
        }
        if (_phase == 2 && now - _since < step.Wait)
        {
            Detail += $", waiting {step.Wait - (now - _since):0} s";
            return hold;
        }
        if (_phase == 2)
        {
            _phase = 3;
            _since = now;
        }
        Act(step, ship, now, false);
        return hold;
    }

    /// <summary>As fast through a point as the bend after it allows.</summary>
    private double PassSpeed(in ShipState ship, RouteStep step, double cruise)
    {
        var after = _route[Step + 1];
        Vector3D a = step.Position - ship.Position, b = after.Position - step.Position;
        double lengths = a.Length() * b.Length(), room = b.Length();
        if (room < 1)
            return after.Wait > 0 || after.Kind != StepKind.Marker ? 1 : Math.Min(cruise, 5);
        double cos = lengths > 0.01 ? Math.Max(0, Vector3D.Dot(a, b) / lengths) : 1;
        double stop = Math.Sqrt(2 * FlightController.BrakeAccel(ship, b / room) * room);   // it must be able to stop there
        return Math.Min(Math.Min(cruise, Math.Clamp(after.Speed, Tuning.SlowestReplay, 200)) * cos * cos, stop);
    }

    private FlightCommand Act(RouteStep step, in ShipState ship, double now, bool held)
    {
        if (held && _phase == 0 && now - _since < step.Wait)
        {
            Detail += $", waiting {step.Wait - (now - _since):0} s";
            return default;
        }
        switch (step.Kind)
        {
            case StepKind.Toolbar when step.Data is { Length: 6 } d:
                var seat = _parts.SeatToolbars.FirstOrDefault(b => ShipParts.IsAt(b.Entity, d))?.Entity;
                if (seat == null)
                    Log.Write($"Playback: the seat for step {Step + 1} is gone; its toolbar press is skipped.");
                else
                    BlockToolbarServerComponent.TryGetAt(seat, d[3])?.ActivateTile(new ToolbarSelection(d[4], d[5]));
                break;
            case StepKind.Lights:
                _parts.ToggleLights();
                break;
            case StepKind.FireOn:
                _parts.Guns.FireAll(true);
                break;
            case StepKind.FireOff:
                _parts.Guns.FireAll(false);
                break;
            case StepKind.Park when !_parts.Parked:
                if (now - _since < 6)
                {
                    Detail += ", locking landing gear";
                    if (now >= _nextTry)
                    {
                        _nextTry = now + 1.5;
                        _parts.ToggleParking();
                    }
                    return default;
                }
                Log.Write($"Playback: the landing gear didn't take hold at step {Step + 1}; going on.");
                break;
        }
        if (step.Kind == StepKind.Park)
            _landed = _parts.Parked;
        Next();
        return FlightController.Hold(ship);
    }

    /// <summary>Lets go of the dock or the ground. Backing off follows by itself once it is free.</summary>
    private FlightCommand LetGo(double now)
    {
        Detail += ", undocking";
        if (double.IsNaN(_lettingGo))
            _lettingGo = now;
        if (now - _lettingGo > 20)
            Failed = "the ship can't let go of where it is docked or parked";
        else if (now >= _nextTry)
        {
            _nextTry = now + 1;
            _parts.LetGo();
        }
        return default;
    }

    private Vector3D WayOut(in ShipState ship)
    {
        var plug = _parts.Connectors.FirstOrDefault(c => c.Entity.CompositionData != null && c.IsConnected);
        return plug != null
            ? -(Vector3D)WorldTransform.TransformDirection(plug.GridSpaceUnitPivot.Forward, _parts.Grid.Entity.Data.GetWorldTransform())
            : (Vector3D)Vector3.Transform(ship.UpAxis, ship.Orientation);
    }

    /// <summary>How the pilot had the ship turned there.</summary>
    private static Attitude Pose(RouteStep step, in ShipState ship)
    {
        var turned = step.Orientation;
        return new Attitude((Vector3D)Vector3.Transform(ship.NoseAxis, turned), (Vector3D)Vector3.Transform(ship.UpAxis, turned));
    }

    /// <summary>On the straight line from the step before to this one, near enough.</summary>
    private bool OnRecordedLine(Vector3D at)
    {
        if (Step == 0)
            return false;
        Vector3D a = _route[Step - 1].Position, line = _route[Step].Position - a;
        double length2 = Vector3D.Dot(line, line);
        if (length2 < 0.01)
            return false;
        double t = Math.Clamp(Vector3D.Dot(at - a, line) / length2, 0, 1);
        return Vector3D.Distance(at, a + line * t) < 5;
    }

    /// <summary>On the final approach: from this step up to the next docking, everything is close to that dock.</summary>
    private bool NearNextDock(RouteStep step)
    {
        int dock = Array.FindIndex(_route, Step + 1, r => r.Kind is StepKind.Dock or StepKind.Undock or StepKind.Park or StepKind.Unpark);
        if (dock < 0 || _route[dock].Kind != StepKind.Dock)
            return false;
        for (int i = Step; i < dock; i++)
            if (Vector3D.Distance(_route[i].Position, _route[dock].Position) >= 40)
                return false;
        return true;
    }

    // ------------------------------------------------------------------ docking

    private FlightCommand DockAt(RouteStep step, in ShipState ship, Surroundings around, double now)
    {
        if (_plug == null || _dock == null || !ShipParts.Usable(_plug) || !ShipParts.Usable(_dock))
        {
            StopAligning();
            _plug = _parts.Connectors.FirstOrDefault(c => ShipParts.IsAt(c.Entity, step.Data ?? Array.Empty<int>()) && ShipParts.Usable(c));
            if (_plug == null)
            {
                Failed = "the ship's connector is gone or switched off";
                return default;
            }
            _dock = FindDock(step, _plug);
            if (_dock == null)
            {
                Detail += ", waiting for the dock to be there and free";
                return Vector3D.Distance(ship.Position, step.Position) > 80
                    ? _mover.Go(ship, step.Position + (ship.Position - step.Position) * (60 / Vector3D.Distance(ship.Position, step.Position)), Vector3.Zero, 20, 0, null, around, now)
                    : FlightController.Hold(ship);
            }
            _dockPilot = new DockPilot(1, around.ShipRadius);
        }
        _dockPilot ??= new DockPilot(1, around.ShipRadius);
        var host = ShipParts.GridOf(_dock)!.Entity.Data.GetWorldTransform();
        Matrix there = _dock.GridSpacePivot, here = _plug.GridSpacePivot;
        Vector3D outward = (Vector3D)WorldTransform.TransformDirection(_dock.GridSpaceUnitPivot.Forward, host);
        var mated = DockMath.Mate(ship.Orientation, here.Translation - _control.MiddlePoint, _plug.GridSpaceUnitPivot.Forward, ship.UpAxis,
            WorldTransform.Transform((Vector3D)there.Translation, host), (Vector3)outward, WorldTransform.TransformDirection(_dock.GridSpaceUnitPivot.Up, host));
        var cmd = _dockPilot.Tick(ship, new DockSight(mated, outward, false), around, now);
        Detail += ", docking: " + _dockPilot.Detail;
        if (_dockPilot.End == DockEnd.Failed)
        {
            Failed = "docking failed: " + _dockPilot.Why;
            StopAligning();
            return default;
        }
        if (!_dockPilot.WantDock)
            StopAligning();
        else if (now >= _nextTry)
        {
            _nextTry = now + 1;
            if (Align is { } align && (align.CurrentStatus & AlignStatus.Aligning) == 0)
                align.RequestStartAligning();   // does nothing until the other connector is in reach
            _plug.RequestConnect();             // nor does this, until the two are in line
        }
        return cmd;
    }

    private MechanicalBlockCounterpartAlignmentComponent? Align =>
        _plug?.Entity.CompositionData == null ? null : _plug.Entity.TryGet<MechanicalBlockCounterpartAlignmentComponent>();

    private void StopAligning()
    {
        if (_plug is { IsConnected: false } && Align is { } align && (align.CurrentStatus & AlignStatus.Aligning) != 0)
            align.RequestStopAligning();
    }

    /// <summary>The connector the pilot docked at: the free one nearest to where it was.</summary>
    private ConnectorComponent? FindDock(RouteStep step, ConnectorComponent plug)
    {
        Vector3D at = step.Dock is { Length: 3 } d ? new Vector3D(d[0], d[1], d[2]) : step.Position;
        ConnectorComponent? best = null;
        double nearest = DockReach;
        var own = _parts.Grid.GetAllGridsInShip().ToHashSet();
        foreach (var e in ServerSide.World.GetEntitiesOfType<ConnectorComponent>())
        {
            if (e.TryGet<ConnectorComponent>() is not { } c || ReferenceEquals(c, plug) || !ShipParts.Usable(c) || c.IsConnected || ShipParts.GridOf(c) is not { } grid
                || ReferenceEquals(grid, _parts.Grid) || own.Contains(grid.Entity) || !plug.IsAllowedCounterpart(c))
                continue;
            double away = Vector3D.Distance(c.WorldSpacePivotTransform.Position, at);
            if (away < nearest)
                (best, nearest) = (c, away);
        }
        return best;
    }
}
