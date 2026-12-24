using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Keen.VRage.Library.Mathematics;

namespace SE2AIControl;

/// <summary>Saves refer to these by number: never reorder.</summary>
public enum Behavior { Follow, FreeRoam, FollowDefend, FreeRoamDefend, FollowOffensive, FreeRoamOffensive }

/// <summary>What happens at a point of a recorded route. Saves refer to these by number.</summary>
public enum StepKind { Marker, Toolbar, Lights, Park, Unpark, Dock, Undock, FireOn, FireOff }

/// <summary>One point of a recorded route: be there, wait as long as the pilot did, then do what the pilot did.</summary>
public sealed record RouteStep
{
    [JsonPropertyName("k")] public StepKind Kind { get; init; }
    [JsonPropertyName("x")] public double X { get; init; }
    [JsonPropertyName("y")] public double Y { get; init; }
    [JsonPropertyName("z")] public double Z { get; init; }
    /// <summary>How the ship was turned (grid to world).</summary>
    [JsonPropertyName("q")] public float[] Q { get; init; } = { 0, 0, 0, 1 };
    /// <summary>Fastest the pilot flew on the way here, m/s.</summary>
    [JsonPropertyName("v")] public float Speed { get; init; }
    /// <summary>Seconds the ship stood still since the step before.</summary>
    [JsonPropertyName("w")] public float Wait { get; init; }
    /// <summary>Toolbar: seat cell x,y,z, toolbar, page, slot. Dock and Undock: the ship's connector's cell.</summary>
    [JsonPropertyName("n")] public int[]? Data { get; init; }
    /// <summary>Dock: where the other connector was.</summary>
    [JsonPropertyName("d")] public double[]? Dock { get; init; }

    [JsonIgnore] public Vector3D Position => new(X, Y, Z);
    [JsonIgnore] public Quaternion Orientation => Q.Length == 4 ? Quaternion.Normalize(new Quaternion(Q[0], Q[1], Q[2], Q[3])) : Quaternion.Identity;
}

/// <summary>Everything one AI Control block remembers, beyond what the game keeps itself (name, on/off).</summary>
public sealed record AiSettings
{
    public const int LeastRange = 10, MostRange = 500, LeastInterval = 1, MostInterval = 60, MostSteps = 1500;

    public Behavior Behavior { get; init; } = Behavior.Follow;
    /// <summary>Name of the ship to follow; empty = the player.</summary>
    public string FollowShip { get; init; } = "";
    /// <summary>Where that ship was last. Ships have no id that survives a save: name and place find it again.</summary>
    public double[]? FollowAt { get; init; }
    public int Min { get; init; } = 20;
    public int Max { get; init; } = 100;
    /// <summary>While recording: set a marker by itself every so many seconds.</summary>
    public bool AutoMark { get; init; } = true;
    public int Interval { get; init; } = 5;
    public RouteStep[] Route { get; init; } = Array.Empty<RouteStep>();
    public bool Playing { get; init; }
    /// <summary>The step playback is on its way to.</summary>
    public int Step { get; init; }
    /// <summary>The block has the ship's controls. A ship saved like that comes back with its stick still held.</summary>
    public bool Flown { get; init; }

    [JsonIgnore] public bool Follows => Behavior is Behavior.Follow or Behavior.FollowDefend or Behavior.FollowOffensive;
    [JsonIgnore] public bool Defends => Behavior is Behavior.FollowDefend or Behavior.FreeRoamDefend;
    [JsonIgnore] public bool Attacks => Behavior is Behavior.FollowOffensive or Behavior.FreeRoamOffensive;

    public AiSettings WithMin(int min) { min = Math.Clamp(min, LeastRange, MostRange); return this with { Min = min, Max = Math.Max(Max, min) }; }
    public AiSettings WithMax(int max) { max = Math.Clamp(max, LeastRange, MostRange); return this with { Max = max, Min = Math.Min(Min, max) }; }

    private AiSettings Checked() => (this with
    {
        Behavior = Enum.IsDefined(Behavior) ? Behavior : Behavior.Follow,
        FollowShip = FollowShip ?? "",
        FollowAt = FollowAt is { Length: 3 } ? FollowAt : null,
        Interval = Math.Clamp(Interval, LeastInterval, MostInterval),
        Route = Route ?? Array.Empty<RouteStep>(),
        Step = Math.Clamp(Step, 0, Route?.Length ?? 0),
    }).WithMin(Min).WithMax(Max);

    // ------------------------------------------------------------------ kept behind the block's name in its saved data

    /// <summary>Marks where a block's name ends and its settings begin. Never typed, never shown.</summary>
    private const string Mark = "\u2063\u2063AI1:";

    public static string Append(string? name, AiSettings s)
    {
        using var packed = new MemoryStream();
        using (var zip = new BrotliStream(packed, CompressionLevel.Fastest, true))
            JsonSerializer.Serialize(zip, s);
        return Strip(name) + Mark + Convert.ToBase64String(packed.GetBuffer(), 0, (int)packed.Length);
    }

    public static string Strip(string? name)
    {
        name ??= "";
        int at = name.IndexOf(Mark, StringComparison.Ordinal);
        return at < 0 ? name : name[..at];
    }

    /// <summary>Null when the name carries no settings. Throws when it does but they can't be read.</summary>
    public static AiSettings? Read(string? name)
    {
        int at = name?.IndexOf(Mark, StringComparison.Ordinal) ?? -1;
        if (at < 0)
            return null;
        using var zip = new BrotliStream(new MemoryStream(Convert.FromBase64String(name![(at + Mark.Length)..])), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<AiSettings>(zip)?.Checked();
    }
}
