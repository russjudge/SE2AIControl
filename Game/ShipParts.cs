using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2AIControl.Game;

/// <summary>The blocks of the ship that matter to its AI Control: connectors, seats, guns. Looked up once a second.
/// Server scene thread only.</summary>
internal sealed class ShipParts
{
    private static MethodBase? _toggleParking, _toggleLights;

    public required CubeGridComponent Grid { get; init; }
    public List<ConnectorComponent> Connectors { get; } = new();
    public List<BlockToolbarServerComponent> SeatToolbars { get; } = new();
    public Guns Guns { get; } = new();
    /// <summary>Where the ship's nose is, grid local: ahead of its cockpit, or else where the arrow on the block points.</summary>
    public Vector3 Forward { get; private set; } = Vector3.Forward;

    public static void Declare(Feature f)
    {
        _toggleParking = f.NeedMethod(typeof(CubeGridComponent), "ToggleParkingBrakesInternal", Type.EmptyTypes);
        _toggleLights = f.NeedMethod(typeof(CubeGridComponent), "ToggleLights_Impl", Type.EmptyTypes);
    }

    public void Refresh(CubeBlockComponent ai)
    {
        Connectors.Clear();
        SeatToolbars.Clear();
        Grid.VisitAllBlocksWithComponent<ConnectorComponent>(Connectors.Add, false);
        Vector3? cockpit = null;
        Grid.VisitAllBlocksWithComponent<SeatComponent>(seat =>
        {
            bool controls = false;
            foreach (var c in seat.Entity.Components)
                if (c is BlockToolbarServerComponent bar)
                {
                    SeatToolbars.Add(bar);
                    controls = true;
                }
            if (controls)
                cockpit ??= Vector3.Transform(Vector3.Forward, seat.Entity.Data.GetRelativeTransform().Orientation);
        }, false);
        Forward = Vector3.Normalize(cockpit ?? Vector3.Transform(Vector3.Forward, ai.Data.GetRelativeTransform().Orientation));
        Guns.Refresh(Grid);
    }

    public bool Docked => Connectors.Any(c => c.Entity.CompositionData != null && c.IsConnected);
    public bool Parked => Grid.HasActiveParkingBrake;
    public void ToggleParking() => _toggleParking!.Invoke(Grid, null);
    public void ToggleLights() => _toggleLights!.Invoke(Grid, null);

    /// <summary>One step towards being free of docks and landing gear. Call about once a second until neither holds.</summary>
    public void LetGo()
    {
        if (Parked)
            ToggleParking();
        else
            foreach (var c in Connectors.Where(c => c.Entity.CompositionData != null && c.IsConnected))
                c.RequestDisconnect();
    }

    public static bool Usable(ConnectorComponent c) =>
        c.Entity.CompositionData != null && c.Entity.TryGet<PowerableBlockComponent>() is { Functional: true, Enabled: true };

    public static CubeGridComponent? GridOf(ConnectorComponent c) => c.Entity.TryGet<CubeBlockComponent>()?.Grid;

    public static int[] CellOf(Entity block) => block.TryGet<CubeBlockComponent>() is { } b && b.GetFirstOccupiedCell() is var c ? new[] { c.X, c.Y, c.Z } : new[] { 0, 0, 0 };

    public static bool IsAt(Entity block, int[] cell) => block.CompositionData != null && cell.Length >= 3 && CellOf(block).AsSpan().SequenceEqual(cell.AsSpan(0, 3));

    public static bool IsStatic(Entity grid)
    {
        foreach (var c in grid.Components)
            if (c is GridPhysicsComponent p)
                return p.GridMotionType == Keen.VRage.Physics.Data.BodyArgs.Motion.Static;
        return false;
    }

    /// <summary>A grid's middle, speed and size.</summary>
    public static (Vector3D Position, Vector3 Velocity, double Radius) Read(Entity grid)
    {
        double radius = grid.Data.TryGet<BoundingBoxData>(out var bb) ? (bb.BoundingBox.Max - bb.BoundingBox.Min).Length() * 0.5 : 5;
        Vector3 velocity = grid.Data.TryGet<RigidBodyData>(out var body) ? body.LinearVelocity : Vector3.Zero;
        return (WorldTransform.Transform((Vector3D)ShipControl.Middle(grid), grid.Data.GetWorldTransform()), velocity, radius);
    }
}
