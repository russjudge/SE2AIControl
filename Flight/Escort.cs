using Keen.VRage.Library.Mathematics;

namespace SE2AIControl;

/// <summary>
/// Following the player: it comes closer when they are too far away, and never gives way when they come closer. The
/// minimum range only limits how near it flies by itself, so the player can walk up to it and board.
/// </summary>
internal sealed class Escort
{
    private bool _coming;

    public void Reset() => _coming = true;

    /// <summary>Where to fly, or null to stay where it is, turned as it is.</summary>
    public (Vector3D Goal, Vector3 Speed)? Next(Vector3D ship, Vector3D player, Vector3 playerSpeed, double low, double high)
    {
        Vector3D rel = ship - player;
        double d = rel.Length(), keep = low + (high - low) * 0.3;
        if (d <= low)
        {
            _coming = false;
            return null;
        }
        Vector3D dir = rel / d;
        double leaving = Math.Max(0, -Vector3D.Dot((Vector3D)playerSpeed, dir));   // only how fast they go away from it counts
        if (d > high || leaving > 2)
            _coming = true;
        else if (d < keep + 2 && leaving < 0.5)
            _coming = false;
        if (!_coming)
            return null;
        // Nearer than it would come by itself it only keeps up in part, so that the gap opens again.
        double share = Math.Clamp((d - low) / (keep - low), 0, 1);
        return (d > keep ? player + dir * keep : ship, (Vector3)(dir * (-leaving * share)));
    }
}
