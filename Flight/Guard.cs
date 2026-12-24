using Keen.VRage.Library.Mathematics;

namespace SE2AIControl;

/// <summary>Where to stand to protect someone, and how to get there without flying into them.</summary>
internal static class Guard
{
    /// <summary>A place between the two, or null when they are too close together for the ship to fit.</summary>
    /// <param name="touch">Ship and threat would touch at this distance.</param>
    public static Vector3D? Between(Vector3D followed, Vector3D threat, double low, double high, double touch)
    {
        Vector3D towards = threat - followed;
        double far = towards.Length();
        if (far - touch < low)
            return null;
        double stand = Math.Clamp(far * 0.5, low, Math.Min(low + (high - low) * 0.3, far - touch));
        return followed + towards / far * stand;
    }

    /// <summary>The way to the goal, past the one it follows with room to spare. The collision look-ahead doesn't see people.</summary>
    public static Vector3D Around(Vector3D ship, Vector3D goal, Vector3D center, double keep)
    {
        Vector3D way = goal - ship;
        double length = way.Length();
        if (length < 0.1)
            return goal;
        Vector3D dir = way / length;
        double along = Vector3D.Dot(center - ship, dir);
        if (along <= 0 || along >= length)
            return goal;
        Vector3D past = ship + dir * along - center;
        double beside = past.Length();
        if (beside >= keep)
            return goal;
        Vector3D side = beside > 0.5 ? past / beside : Vector3D.Normalize(Vector3D.Cross(dir, Math.Abs(dir.Y) < 0.9 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0)));
        return center + side * keep * 1.4;
    }

    /// <summary>Slower the nearer it is to them.</summary>
    public static double Careful(Vector3D ship, Vector3D center, double keep, double cruise) =>
        Math.Clamp((Vector3D.Distance(ship, center) - keep * 0.5) * 0.8, 5, cruise);
}
