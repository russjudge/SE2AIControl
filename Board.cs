using System.Collections.Concurrent;
using Keen.VRage.Library.Mathematics;

namespace SE2AIControl;

/// <summary>Points at a block in either copy of the world (client and server share no id): what it is, its cell on its
/// grid, and where it is, which tells apart ships that are copies of each other.</summary>
public sealed record BlockKey(Guid Definition, Vector3I Cell, Vector3D Position);

/// <summary>A ship that can be followed.</summary>
public sealed record ShipChoice(string Name, Vector3D Position, double Distance);

/// <summary>One of our blocks as the screens show it. Published by the server tick.</summary>
public sealed record AiView(int Id, string Name, string Ship, AiSettings Settings, string Status, bool Recording, IReadOnlyList<ShipChoice> Ships);

public sealed record RouteMarker(string Name, Vector3D Position);

public enum Command { SetBehavior, FollowPlayer, FollowShip, SetMin, SetMax, SetAutoMark, SetInterval, Record, Mark, Play, ClearRoute }

public sealed record ServerCommand(Command What, int Id, int Value = 0, ShipChoice? Ship = null);

/// <summary>Which of our blocks the one selected on the Control page is.</summary>
public sealed record FoundBlock(object Key, int Id);

/// <summary>Where the threads meet: immutable snapshots one way, queues of commands the other.</summary>
public static class Board
{
    // ---- written by the server tick
    public static volatile IReadOnlyList<AiView> Blocks = Array.Empty<AiView>();
    public static volatile FoundBlock? Found;
    /// <summary>The ship the player sits in is being flown by its AI Control block: the player's stick does nothing.</summary>
    public static volatile bool FliesOwnShip;
    /// <summary>What to show on screen about the ship the player sits in.</summary>
    public static volatile string? HudLine;
    /// <summary>The GPS markers there should be. Null until the world has been looked at.</summary>
    public static volatile IReadOnlyList<RouteMarker>? Markers;

    // ---- written by the client tick
    /// <summary>The cockpit or control station the player sits in.</summary>
    public static volatile BlockKey? Seat;
    /// <summary>Where the player is: a boxed Vector3D.</summary>
    public static volatile object? Player;

    // ---- written by the UI
    public static volatile object? Selected;

    public static readonly ConcurrentQueue<ServerCommand> ToServer = new();
    /// <summary>Short messages for the player, shown for a few seconds.</summary>
    public static readonly ConcurrentQueue<string> Messages = new();

    public static void Forget()
    {
        Blocks = Array.Empty<AiView>();
        Found = null;
        FliesOwnShip = false;
        HudLine = null;
        Markers = null;
        ToServer.Clear();
    }
}
