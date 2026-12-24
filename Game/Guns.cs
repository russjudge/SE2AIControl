using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;

namespace SE2AIControl.Game;

/// <summary>
/// The weapons on a grid. Turrets aim and shoot at enemies by themselves; the fixed ones are fired from here, by the same
/// switch the game's own turrets use. Server scene thread only.
/// </summary>
internal sealed class Guns
{
    private const double DrySeconds = 6, DryRest = 30;

    private readonly List<ProjectileWeaponComponent> _all = new(), _fixed = new();
    private readonly HashSet<ProjectileWeaponComponent> _firing = new();
    private readonly Dictionary<ProjectileWeaponComponent, double> _emptySince = new(), _dryUntil = new();

    public IReadOnlyList<ProjectileWeaponComponent> Fixed => _fixed;
    /// <summary>Why no gun fires although one is on target, or empty.</summary>
    public string Held { get; private set; } = "";

    public void Refresh(CubeGridComponent grid)
    {
        _all.Clear();
        _fixed.Clear();
        grid.VisitAllBlocksWithComponent<ProjectileWeaponComponent>(w =>
        {
            _all.Add(w);
            if (w.Entity.TryGet<AutoTargetingComponent>() == null)
                _fixed.Add(w);
        }, true);
        _firing.RemoveWhere(w => w.Entity.CompositionData == null);
        foreach (var gone in _dryUntil.Keys.Concat(_emptySince.Keys).Where(w => w.Entity.CompositionData == null).ToList())
        {
            _dryUntil.Remove(gone);
            _emptySince.Remove(gone);
        }
    }

    public static bool Works(ProjectileWeaponComponent w) =>
        w.Entity.CompositionData != null && w.Entity.TryGet<FunctionalBlockComponent>()?.Working != false;

    /// <summary>Not proven to be out of ammunition. That can only be told by trying: a gun loads when it is fired.</summary>
    private bool Ready(ProjectileWeaponComponent w, double now) => Works(w) && !(_dryUntil.TryGetValue(w, out double t) && now < t);

    public bool AnyReady(double now) => _all.Any(w => Ready(w, now));
    public bool AnyWorking => _all.Any(Works);
    public bool AnyFiring => _all.Any(w => Works(w) && w.IsShooting);
    public bool FixedFiring => _fixed.Any(w => w.Entity.CompositionData != null && w.IsShooting);

    /// <summary>How far the ready guns reach, m; 0 without any.</summary>
    public double Reach(double now) => _all.Where(w => Ready(w, now)).Select(RangeOf).DefaultIfEmpty(0).Max();

    private static double RangeOf(ProjectileWeaponComponent w) => w.LoadedProjectile is { Range: > 0 } p ? p.Range : 600;

    /// <summary>Which way most fixed guns point, grid local; null without any that are ready.</summary>
    public Vector3? Facing(double now)
    {
        var groups = _fixed.Where(w => Ready(w, now)).Select(LocalForward).GroupBy(v => new Vector3I((int)MathF.Round(v.X), (int)MathF.Round(v.Y), (int)MathF.Round(v.Z)));
        var most = groups.OrderByDescending(g => g.Count()).FirstOrDefault();
        return most == null ? null : Vector3.Normalize(most.First());
    }

    private static Vector3 LocalForward(ProjectileWeaponComponent w) =>
        Vector3.Transform(Vector3.Transform(Vector3.Forward, w.GetProjectileTransform().Orientation), w.Entity.Data.GetRelativeTransform().Orientation);

    /// <summary>Where to aim to hit something that moves.</summary>
    public Vector3D Lead(Vector3D from, Vector3 ownVelocity, Vector3D target, Vector3 targetVelocity)
    {
        double speed = _fixed.Select(w => w.LoadedProjectile).OfType<SimulatedProjectileDefinition>().Select(p => (double)p.Velocity).Where(v => v > 1).DefaultIfEmpty(0).Average();
        if (speed <= 0)
            return target;
        Vector3D relative = (Vector3D)(targetVelocity - ownVelocity), at = target;
        for (int i = 0; i < 3; i++)
            at = target + relative * Math.Min(5, Vector3D.Distance(from, at) / speed);
        return at;
    }

    /// <summary>
    /// Where the ship's nose has to point, seen from its middle, for one of its guns to hit the spot: guns sit off to a
    /// side, and what they pass by at that distance may be a person.
    /// </summary>
    public Vector3D Sight(Vector3D aim, Vector3D ship, double now)
    {
        if (Facing(now) is not { } facing)
            return aim;
        double nearest = double.MaxValue;
        Vector3D shift = new(0, 0, 0);
        foreach (var w in _fixed)
        {
            if (!Ready(w, now) || Vector3.Dot(LocalForward(w), facing) < 0.95f)
                continue;
            var (muzzle, forward) = Barrel(w);
            Vector3D side = muzzle - ship;
            side -= forward * Vector3D.Dot(side, forward);
            if (side.Length() < nearest)
                (nearest, shift) = (side.Length(), side);
        }
        return aim - shift;
    }

    private static (Vector3D Muzzle, Vector3D Forward) Barrel(ProjectileWeaponComponent w)
    {
        var block = w.Entity.Data.GetWorldTransform();
        var barrel = w.GetProjectileTransform();
        return (WorldTransform.Transform((Vector3D)barrel.Position, block),
            (Vector3D)WorldTransform.TransformDirection(Vector3.Transform(Vector3.Forward, barrel.Orientation), block));
    }

    /// <summary>What is between a gun and its target - a wall, a rock, someone else's ship, a part of its own - or null.</summary>
    private static string? InTheWay(Vector3D from, Vector3D to, CubeGridComponent own, Entity target, Session server)
    {
        Vector3D way = to - from;
        double length = way.Length();
        // The gun's own body may reach past its muzzle: if that is all it hits, look again from just ahead.
        foreach (double skip in new[] { 0.0, 1.5 })
        {
            if (length <= skip + 0.5)
                return null;
            Vector3D start = from + way / length * skip;
            using Buffer<SweepQueryHit, Inline4<SweepQueryHit>> hits = default;
            var ray = new RayCastArgs(in start, (Vector3)(to - start));
            server.Get<IPhysics>().CastRay(hits, in ray, CollisionPreset.Closest);
            if (hits.Count == 0)
                return null;
            var hit = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, hits[0].Body));
            if (hit == null)
                return "something";
            if (ReferenceEquals(hit, target) || target.TryGet<CubeGridComponent>()?.GetAllGridsInShip().Contains(hit) == true)
                return null;
            if (hit.TryGet<CubeGridComponent>() is not { } grid)
                return "rock or ground";
            if (!ServerSide.SameShip(own, grid))
                return $"'{grid.DisplayName}'";
            if (Vector3D.Distance(hits[0].Position, from) > 1.5)
                return "its own ship";
        }
        return "its own ship";
    }

    /// <summary>Fires every fixed gun that points at the target closely enough, and holds the others.</summary>
    /// <param name="friends">Never shoot past these closely.</param>
    public void FireAt(Vector3D aim, double radius, IReadOnlyList<(Vector3D Position, double Radius)> friends, CubeGridComponent own, Entity target, double now)
    {
        string held = "";
        bool any = false;
        foreach (var w in _fixed)
        {
            if (!Ready(w, now))
            {
                Set(w, false);
                continue;
            }
            var (muzzle, forward) = Barrel(w);
            Vector3D to = aim - muzzle;
            double along = Vector3D.Dot(to, forward), off = (to - forward * along).Length();
            bool shoot = along > 0 && along < RangeOf(w) * 0.95 && off < Math.Max(Math.Max(1, along * 0.015), radius * 0.7);
            string? blocked = null;
            foreach (var (at, size) in shoot ? friends : Array.Empty<(Vector3D, double)>())
            {
                Vector3D past = at - muzzle;
                double beside = Vector3D.Dot(past, forward);
                if (beside > 0 && beside < along + 50 && (past - forward * beside).Length() < size + 3)
                    blocked = "someone";
            }
            if (shoot)
                blocked ??= InTheWay(muzzle, aim, own, target, ServerSide.World);
            if (blocked != null)
            {
                shoot = false;
                held = $"holding fire: {blocked} in the way";
            }
            any |= shoot;
            Set(w, shoot);
            CheckAmmo(w, shoot, now);
        }
        Held = any ? "" : held;
    }

    private void CheckAmmo(ProjectileWeaponComponent w, bool shoot, double now)
    {
        bool empty = shoot && !w.IsReloading && w.Entity.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var d) && d.Ammo <= 0 && !d.HasUnlimitedAmmo;
        if (!empty)
            _emptySince.Remove(w);
        else if (!_emptySince.TryGetValue(w, out double since))
            _emptySince[w] = now;
        else if (now - since > DrySeconds)
        {
            _dryUntil[w] = now + DryRest;
            _emptySince.Remove(w);
        }
    }

    /// <summary>Replaying the pilot's trigger.</summary>
    public void FireAll(bool on)
    {
        foreach (var w in _fixed.Where(w => w.Entity.CompositionData != null))
            Set(w, on && Works(w));
    }

    private void Set(ProjectileWeaponComponent w, bool on)
    {
        if (on)
        {
            _firing.Add(w);
            if (!w.IsShooting)
                w.IsShooting = true;
        }
        else if (_firing.Remove(w) && w.Entity.CompositionData != null && w.IsShooting)
            w.IsShooting = false;
    }

    /// <summary>Takes the finger off every trigger it pulled.</summary>
    public void CeaseFire()
    {
        foreach (var w in _firing.ToList())
            Set(w, false);
    }
}
