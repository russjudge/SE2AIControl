namespace SE2AIControl;

/// <summary>Numbers worth changing after flying with it.</summary>
internal static class Tuning
{
    public const double Cruise = 60;              // m/s, following and fighting
    public const double SlowestReplay = 4;        // m/s, a recorded route is never flown slower than this
    public const double PickRange = 100;          // m, ships offered to follow
    public const double SeeThreats = 1500;        // m from this ship or what it follows
    public const double AttackRange = 1000;       // m, Offensive goes for armed enemies this near
    public const double TooNear = 400;            // m, an armed enemy this near is a threat even if it keeps still
    public const double Approaching = 1000;       // m, one that comes closer is a threat from here on
    public const double SeePeople = 400;          // m, armed enemies on foot are looked for this far
    public const double PersonNear = 150;         // m, one this near is a threat
    public const double PersonApproaching = 250;  // m, or one that comes closer or shoots from here on
    public const double ThreatMemory = 4;         // s to stay on guard after a threat is gone
    public const double RunTo = 600;              // m ahead, when running away
}
