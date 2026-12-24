using Keen.VRage.Library.Mathematics;

namespace SE2AIControl;

/// <summary>
/// Gets the ship to a point that may be moving. As long as the straight way is free it flies that, matching the point's
/// own speed; when something is in the way it hands over to <see cref="Navigator"/> until the straight way is free again.
/// </summary>
internal sealed class Mover
{
    private const double LookSeconds = 0.1, BlockedSeconds = 1.0, Gap = 4, Side = 3, ClearSide = 5;

    private readonly Navigator _nav = new() { Number = 1 };
    private bool _detour;
    private Vector3D _detourTo;
    private double _nextLook, _nextTry, _blockedSince = double.NaN;
    private double _capAhead = double.MaxValue, _capDrift = double.MaxValue;

    public string Note { get; private set; } = "";
    /// <summary>Something is so near ahead that it can hardly move that way.</summary>
    public bool Obstructed => _detour || _capAhead < 3;
    public string Debug => _detour ? "detour, " + _nav.Debug : $"direct, max {(_capAhead == double.MaxValue ? "-" : _capAhead.ToString("0.0"))} m/s ahead";

    public void Reset()
    {
        _nav.Reset();
        _detour = false;
        _nextLook = 0;
        _blockedSince = double.NaN;
        _capAhead = _capDrift = double.MaxValue;
        Note = "";
    }

    /// <param name="goalSpeed">How fast the goal itself moves, world.</param>
    /// <param name="arriveSpeed">Speed to have left at the goal (to fly on past it).</param>
    /// <param name="face">What to keep the nose on; null = where it is going.</param>
    /// <param name="close">A way known to be free: no extra room at the sides, and right up to things.</param>
    public FlightCommand Go(in ShipState ship, Vector3D goal, Vector3 goalSpeed, double cruise, double arriveSpeed, Vector3D? face, Surroundings around, double now, bool close = false)
    {
        double side = close ? 0 : Side, gap = close ? 1.5 : Gap;
        Vector3D to = goal - ship.Position;
        double dist = to.Length();
        Vector3D dir = dist > 0.01 ? to / dist : ship.NoseWorld;
        if (_detour)
        {
            if (now >= _nextTry)
            {
                _nextTry = now + 1.5;
                if (around.Probe.Clear(ship.Position, dir, Math.Min(dist, 1500), close ? 0 : ClearSide, out _) >= Math.Min(dist, 1500) - 0.5)
                    Reset();
            }
            if (_detour)
            {
                if (Vector3D.Distance(goal, _detourTo) > Math.Max(5, dist * 0.15))
                    _detourTo = goal;
                if (_nav.GaveUp)
                    _nav.Reset();   // things move: keep looking
                var cmd = _nav.Steer(ship, new Destination(_detourTo, 0, null, face), cruise, _nav.WithBlockedSpots(around.Others, now), around, now);
                Note = _nav.Note.Length > 0 ? _nav.Note : "going round something";
                return cmd;
            }
        }

        double speed = ship.Velocity.Length();
        if (now >= _nextLook)
        {
            _nextLook = now + LookSeconds;
            double brake = FlightController.BrakeAccel(ship, dir);
            double look = Math.Min(dist, cruise * cruise / (2 * brake) * 1.2 + gap + 4);
            double clear = around.Probe.Clear(ship.Position, dir, look, side, out _);
            _capAhead = clear >= look - 0.01 ? double.MaxValue : Math.Sqrt(2 * brake * Math.Max(0, clear - gap));
            _capDrift = double.MaxValue;
            if (speed > 0.7)
            {
                Vector3D drift = (Vector3D)ship.Velocity / speed;
                double stop = FlightController.BrakeAccel(ship, drift);
                double need = speed * speed / (2 * stop) * 1.2 + speed * 0.3 + 2;
                double free = around.Probe.Clear(ship.Position, drift, need, side, out _);
                if (free < need - 0.01)
                    _capDrift = Math.Sqrt(2 * stop * Math.Max(0, free - 1 - speed * 0.1));
            }
        }
        if (_capAhead < 1 && dist > 3 && speed < 2)
        {
            if (double.IsNaN(_blockedSince))
                _blockedSince = now;
            if (now - _blockedSince > BlockedSeconds)
            {
                _nav.Reset();
                _detour = true;
                _detourTo = goal;
                _nextTry = now + 4;
                _blockedSince = double.NaN;
            }
        }
        else
            _blockedSince = double.NaN;

        Vector3D aim = face ?? goal;
        Note = "";
        if (speed > _capDrift + 0.5)
        {
            Note = "slowing for something ahead";
            return FlightController.Brake(ship, aim);
        }
        // Seen from the goal: then "arrive at rest" means moving along with it.
        var seen = ship;
        seen.Velocity -= goalSpeed;
        return FlightController.Fly(seen, goal, aim, Math.Min(cruise, _capAhead), 0, arriveSpeed);
    }
}
