using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Relations;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2AIControl.Game;

/// <summary>An armed enemy: a ship, a station or someone on foot.</summary>
internal sealed class Enemy
{
    public required Entity Body;
    /// <summary>Null for a person.</summary>
    public CubeGridComponent? Grid;
    /// <summary>A person who has been seen with a gun in hand; they may put it away in between.</summary>
    public bool Armed;
    public Guns Guns { get; } = new();
    public double NextLook;
    public bool Person => Grid == null;
    public string Name => Grid?.DisplayName.ToString() ?? "armed NPC";
    public bool Alive => Body.CompositionData != null && (Grid != null || Body.TryGet<CharacterLifeComponent>()?.IsAlive == true);

    public (Vector3D Position, Vector3 Velocity, double Radius) Read()
    {
        if (Grid != null)
            return ShipParts.Read(Body);
        // The middle of the body: its position is at the feet.
        Vector3D at = BoundingBoxData.TryGetWorldAABB(Body.Data) is { } box ? box.Center : Body.Data.GetWorldTransform().Position;
        return (at, Body.Data.TryGet<RigidBodyData>(out var body) ? body.LinearVelocity : Vector3.Zero, 0.9);
    }

    /// <summary>Which way is up for a person; nothing for a ship.</summary>
    public Vector3D Up => Grid != null ? new Vector3D(0, 0, 0) : (Vector3D)Vector3.Transform(Vector3.Up, Body.Data.GetWorldTransform().Orientation);

    /// <summary>Looks at a person's hands. The game's own NPCs shoot with what they hold there.</summary>
    public bool Shooting()
    {
        var gun = Body.TryGet<ToolsComponent>()?.CurrentTool?.TryGet<GunToolComponent>();
        Armed |= gun != null;
        return gun?.IsShooting == true;
    }
}

/// <summary>
/// Decides whether the ship is in danger, and from whom. The game says who is hostile (its own NPC pirates, the same test
/// turrets use) but not who fired a shot, so "shooting at it" is: a hostile gun firing within its reach of the ship.
/// Server scene thread only.
/// </summary>
internal sealed class Threats
{
    private readonly Dictionary<Entity, Enemy> _known = new();
    private double _next, _lastSeen = double.NegativeInfinity;

    private readonly List<Entity> _people = new();

    /// <summary>Everyone alive nearby who is no enemy, where they are now: not to be shot.</summary>
    public IEnumerable<(Vector3D Position, double Radius)> Bystanders()
    {
        foreach (var e in _people)
            if (e.CompositionData != null)
                yield return (BoundingBoxData.TryGetWorldAABB(e.Data) is { } box ? box.Center : e.Data.GetWorldTransform().Position, 1);
    }

    /// <summary>The enemy to deal with now, if any.</summary>
    public Enemy? Current { get; private set; }

    public void Clear()
    {
        Current = null;
        _known.Clear();
        _people.Clear();
        _lastSeen = double.NegativeInfinity;
    }

    /// <param name="leash">Enemies further than this from what the ship follows are left alone.</param>
    public void Update(Session server, CubeGridComponent own, Vector3D ship, Vector3D? followed, bool attack, double leash, double now)
    {
        if (now < _next)
            return;
        _next = now + 0.5;
        var relations = server.SessionComponents.Components.OfType<IRelations>().FirstOrDefault();
        var owner = own.Entity.TryGet<OwnershipComponent>();
        if (relations == null || owner == null)
            return;
        Enemy? best = null;
        double bestScore = double.MaxValue;
        var near = new HashSet<Entity>();
        foreach (var e in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (ReferenceEquals(e, own.Entity) || e.TryGet<CubeGridComponent>() is not { } grid || e.TryGet<OwnershipComponent>() is not { } theirs)
                continue;
            if (relations.GetRelationFromOwners(owner.Owner, theirs.Owner) != RelationState.Hostile)
                continue;
            var (at, velocity, radius) = ShipParts.Read(e);
            double distance = Math.Max(0, Vector3D.Distance(at, ship) - radius);
            Vector3D closestTo = ship;
            if (followed is { } f && Vector3D.Distance(at, f) - radius < distance)
                (distance, closestTo) = (Math.Max(0, Vector3D.Distance(at, f) - radius), f);
            if (distance > Tuning.SeeThreats)
                continue;
            if (followed is { } leader && Vector3D.Distance(at, leader) - radius > leash)
                continue;   // going after it would mean leaving what it follows
            near.Add(e);
            if (!_known.TryGetValue(e, out var enemy))
                _known[e] = enemy = new Enemy { Body = e, Grid = grid };
            if (now >= enemy.NextLook)
            {
                enemy.NextLook = now + 2;
                enemy.Guns.Refresh(grid);
            }
            if (!enemy.Guns.AnyWorking)
                continue;
            bool shooting = enemy.Guns.AnyFiring && distance < enemy.Guns.Reach(now) * 1.2;
            Vector3D towards = closestTo - at;
            double closing = towards.Length() > 1 ? Vector3D.Dot((Vector3D)velocity, towards / towards.Length()) : 0;
            bool threat = shooting || distance < Tuning.TooNear || distance < Tuning.Approaching && closing > 2 || attack && distance < Tuning.AttackRange
                // Once it is one it stays one until it is well away: no dithering at the edge.
                || ReferenceEquals(enemy, Current);
            if (!threat)
                continue;
            double score = distance * (shooting ? 0.4 : 1) * (ReferenceEquals(enemy, Current) ? 0.7 : 1);
            if (score < bestScore)
                (best, bestScore) = (enemy, score);
        }
        _people.Clear();
        foreach (var e in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (e.TryGet<OwnershipComponent>() is not { } theirs || relations.GetRelationFromOwners(owner.Owner, theirs.Owner) != RelationState.Hostile)
            {
                if (e.TryGet<CharacterLifeComponent>()?.IsAlive != false)
                    _people.Add(e);
                continue;
            }
            if (!_known.TryGetValue(e, out var enemy))
                enemy = new Enemy { Body = e };
            if (!enemy.Alive)
                continue;
            var (at, velocity, _) = enemy.Read();
            double distance = Vector3D.Distance(at, ship);
            Vector3D closestTo = ship;
            if (followed is { } f && Vector3D.Distance(at, f) is var other)
            {
                if (other > leash)
                    continue;
                if (other < distance)
                    (distance, closestTo) = (other, f);
            }
            if (distance > Tuning.SeePeople)
                continue;
            near.Add(e);
            _known[e] = enemy;
            bool shooting = enemy.Shooting();
            if (!enemy.Armed)
                continue;
            Vector3D towards = closestTo - at;
            double closing = towards.Length() > 1 ? Vector3D.Dot((Vector3D)velocity, towards / towards.Length()) : 0;
            if (!(distance < Tuning.PersonNear || distance < Tuning.PersonApproaching && (shooting || closing > 0.5) || attack || ReferenceEquals(enemy, Current)))
                continue;
            double score = distance * (shooting ? 0.4 : 1) * (ReferenceEquals(enemy, Current) ? 0.7 : 1);
            if (score < bestScore)
                (best, bestScore) = (enemy, score);
        }
        foreach (var gone in _known.Keys.Where(k => !near.Contains(k)).ToList())
            _known.Remove(gone);
        if (best != null)
        {
            if (!ReferenceEquals(best, Current))
                Log.Write($"'{own.DisplayName}': threat '{best.Name}', {Math.Min(Vector3D.Distance(best.Read().Position, ship), followed is { } who ? Vector3D.Distance(best.Read().Position, who) : double.MaxValue):0} m away.");
            Current = best;
            _lastSeen = now;
        }
        else if (Current != null && (!Current.Alive || Current.Body.TryGet<OwnershipComponent>() is not { } still || relations.GetRelationFromOwners(owner.Owner, still.Owner) != RelationState.Hostile || now - _lastSeen > Tuning.ThreatMemory))
        {
            Log.Write($"'{own.DisplayName}': the threat is over.");
            Current = null;
        }
    }
}
