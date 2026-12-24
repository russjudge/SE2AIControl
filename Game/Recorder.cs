using Keen.Game2.Simulation.GameSystems.Toolbars;
using Keen.Game2.Simulation.GameSystems.Toolbars.Actions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2AIControl.Game;

/// <summary>
/// Writes down what a pilot does: where the ship goes, and what is pressed on the way. Docking, landing gear and the
/// guns are read from the ship itself rather than from keys, so it doesn't matter how the pilot worked them. Server
/// scene thread only.
/// </summary>
internal sealed class Recorder
{
    private const double Still = 0.3, LeastMove = 3;

    private readonly ShipParts _parts;
    private readonly List<RouteStep> _steps = new();
    private readonly List<(Entity Seat, BlockToolbarServerComponent.OnTileActivatedSignal.ExternalApi Handler)> _listening = new();
    private readonly Dictionary<ConnectorComponent, bool> _docked = new();
    private readonly List<(StepKind Kind, int[]? Data)> _pressed = new();
    private bool _parked, _firing;
    private double _last = double.NaN, _lastMark, _still, _fastest;

    public RouteStep[] Steps => _steps.ToArray();
    public int Markers => _steps.Count(s => s.Kind == StepKind.Marker);
    public bool Full => _steps.Count >= AiSettings.MostSteps;

    public Recorder(ShipParts parts)
    {
        _parts = parts;
        _parked = parts.Parked;
        _firing = parts.Guns.FixedFiring;
        foreach (var c in parts.Connectors)
            _docked[c] = c.IsConnected;
        foreach (var seat in parts.SeatToolbars.Select(b => b.Entity).Distinct())
        {
            BlockToolbarServerComponent.OnTileActivatedSignal.ExternalApi handler = OnTile;
            BlockToolbarServerComponent.OnTileActivatedSignal.Subscribe(seat, handler);
            _listening.Add((seat, handler));
        }
    }

    public void Close()
    {
        foreach (var (seat, handler) in _listening)
            if (seat.CompositionData != null)
                BlockToolbarServerComponent.OnTileActivatedSignal.Unsubscribe(seat, handler);
        _listening.Clear();
    }

    /// <summary>The pilot pressed a toolbar slot. Our own (stop recording, set marker) are not part of the route.</summary>
    private void OnTile(Entity entity, int toolbarIndex, ToolbarSelection tile, bool success, bool hasReference, bool hasAction)
    {
        try
        {
            if (!hasAction || BlockToolbarServerComponent.TryGetAt(entity, toolbarIndex)?.TryGetTile(tile) is not ToolbarActionTile slot || ToolbarActions.IsOurs(slot.Action))
                return;
            var cell = ShipParts.CellOf(entity);
            _pressed.Add((StepKind.Toolbar, new[] { cell[0], cell[1], cell[2], toolbarIndex, tile.ToolbarIndexIndex, tile.TileIndex }));
        }
        catch (Exception e)
        {
            Log.Write($"Recording: a toolbar slot couldn't be noted: {e.Message}");
        }
    }

    public void Lights() => _pressed.Add((StepKind.Lights, null));

    public void Mark(in ShipState ship) => Add(StepKind.Marker, ship);

    /// <param name="interval">Seconds between markers it sets by itself; 0 = only the pilot sets them.</param>
    public void Tick(in ShipState ship, double interval, double now)
    {
        if (double.IsNaN(_last))
        {
            _last = _lastMark = now;
            Add(StepKind.Marker, ship);
        }
        double dt = Math.Clamp(now - _last, 0, 0.5), speed = ship.Velocity.Length();
        _last = now;
        if (speed < Still)
            _still += dt;
        _fastest = Math.Max(_fastest, speed);

        foreach (var (kind, data) in _pressed)
            Add(kind, ship, data);
        _pressed.Clear();
        foreach (var c in _parts.Connectors)
        {
            if (c.Entity.CompositionData == null)
                continue;
            bool on = c.IsConnected;
            if (_docked.TryGetValue(c, out bool before) && before == on)
                continue;
            _docked[c] = on;
            if (!on && !before)
                continue;   // a connector built just now
            Vector3D? other = on ? c.WorldSpacePivotTransform.Position : null;
            Add(on ? StepKind.Dock : StepKind.Undock, ship, ShipParts.CellOf(c.Entity), other);
        }
        if (_parts.Parked != _parked)
        {
            _parked = !_parked;
            Add(_parked ? StepKind.Park : StepKind.Unpark, ship);
        }
        if (_parts.Guns.FixedFiring != _firing)
        {
            _firing = !_firing;
            Add(_firing ? StepKind.FireOn : StepKind.FireOff, ship);
        }
        if (interval > 0 && now - _lastMark >= interval)
        {
            _lastMark = now;
            if (Vector3D.Distance(_steps[^1].Position, ship.Position) >= LeastMove)
                Add(StepKind.Marker, ship);
        }
    }

    private void Add(StepKind kind, in ShipState ship, int[]? data = null, Vector3D? dock = null)
    {
        if (Full)
            return;
        var q = ship.Orientation;
        _steps.Add(new RouteStep
        {
            Kind = kind, X = Math.Round(ship.Position.X, 2), Y = Math.Round(ship.Position.Y, 2), Z = Math.Round(ship.Position.Z, 2),
            Q = new[] { MathF.Round(q.X, 5), MathF.Round(q.Y, 5), MathF.Round(q.Z, 5), MathF.Round(q.W, 5) },
            Speed = MathF.Round((float)_fastest, 1), Wait = _still >= 1 ? MathF.Round((float)_still, 1) : 0, Data = data,
            Dock = dock is { } d ? new[] { d.X, d.Y, d.Z } : null,
        });
        _still = _fastest = 0;
        if (kind != StepKind.Marker)
            Log.Write($"Recording: {kind} at step {_steps.Count}.");
    }
}
