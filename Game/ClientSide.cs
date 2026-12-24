using System.Reflection;
using Avalonia.Threading;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.GameSystems.GPS;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.NetworkStories;
using SE2Core;
using CockpitInput = Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent;

namespace SE2AIControl.Game;

/// <summary>
/// The player's half: where the player is, which seat they are in, keeping their stick out of the way while the AI
/// flies the ship they sit in, and the route's GPS markers. Client scene thread, except where noted.
/// </summary>
internal static class ClientSide
{
    /// <summary>Begins with a character that is never shown or typed, so no marker of the player's own is taken for ours.</summary>
    public const string MarkerPrefix = "\u2063AI ";
    private const int MostMarkers = 60, MarkersAtOnce = 5;

    private static FieldInfo? _block, _targetMode;
    private static MethodBase? _switchMode, _readStick;
    private static Session? _session;
    private static ClientPlayersSessionComponent? _players;
    private static CockpitInput? _handler;
    private static CubeBlockComponent? _seat;
    private static bool _switchedMode, _blocked;
    private static long _seatAt, _markersAt;
    private static readonly Dictionary<string, long> InFlight = new();

    public static void Declare(Feature f)
    {
        _block = f.NeedField(typeof(CockpitInput), "_observedBlock");
        _targetMode = f.NeedField(typeof(CockpitInput), "_targetBasedGyro");
        _switchMode = f.NeedMethod(typeof(CockpitInput), "SwitchGyroMode", new[] { typeof(bool) });
        _readStick = f.NeedMethod(typeof(CockpitInput), "UpdateControlData", Type.EmptyTypes);
        f.Prefix(typeof(CockpitInput), "UpdateControlData", typeof(ClientSide), nameof(StickPrefix));
        f.Prefix(typeof(CockpitInput), "UpdateRotationData", typeof(ClientSide), nameof(StickPrefix));
    }

    public static void Tick(Session client)
    {
        if (!ReferenceEquals(client, _session))
        {
            Forget();
            _session = client;
            _players = client.SessionComponents.Components.OfType<ClientPlayersSessionComponent>().FirstOrDefault();
        }
        var player = _players?.LocalPlayerController;
        var body = player?.GetTopObservableEntity();
        Board.Player = body?.CompositionData == null ? null : body.Data.GetWorldTransform().Position;
        FindSeat(player);
        YieldStick();
        Hooks.Markers.Run(() => PlaceMarkers(client));
    }

    /// <summary>The world is gone. Nothing of it may be touched any more.</summary>
    public static void Forget()
    {
        _session = null;
        _players = null;
        _handler = null;
        _seat = null;
        _switchedMode = _blocked = false;
        InFlight.Clear();
        Board.Seat = null;
        Board.Player = null;
    }

    private static void FindSeat(PlayerControllerComponent? player)
    {
        CockpitInput? handler = null;
        if (player != null)
            for (int i = player.ControlledEntities.Count - 1; i >= 0 && handler == null; i--)
                handler = player.ControlledEntities[i].InputHandler?.TryGet<CockpitInput>();
        var seat = handler == null ? null : _block!.GetValue(handler) as CubeBlockComponent;
        if (seat?.Entity.CompositionData == null || seat.Grid == null)
            seat = null;
        if (!ReferenceEquals(handler, _handler))
        {
            _handler = handler;
            _switchedMode = _blocked = false;
        }
        long now = Environment.TickCount64;
        if (seat == null)
            Board.Seat = null;
        else if (!ReferenceEquals(seat, _seat) || now - _seatAt > 250)
        {
            _seatAt = now;
            Board.Seat = ServerSide.KeyOf(seat);
        }
        _seat = seat;
    }

    /// <summary>While the AI flies this ship, aiming with the mouse must not turn it either.</summary>
    private static void YieldStick()
    {
        if (_handler == null || _seat == null)
            return;
        bool blocked = Board.FliesOwnShip;
        if (blocked == _blocked)
            return;
        _blocked = blocked;
        if (blocked && _targetMode!.GetValue(_handler) is true)
        {
            _switchMode!.Invoke(_handler, new object[] { false });
            _switchedMode = true;
        }
        else if (!blocked)
        {
            if (_switchedMode)
                _switchMode!.Invoke(_handler, new object[] { true });
            _switchedMode = false;
            _readStick!.Invoke(_handler, null);   // keys held right now count again
        }
    }

    private static bool StickPrefix(CockpitInput __instance) => !(Board.FliesOwnShip && _seat != null && ReferenceEquals(__instance, _handler));

    // ------------------------------------------------------------------ GPS markers

    /// <summary>Makes the player's GPS list show the routes: adds what is missing and removes what is out of date.</summary>
    private static void PlaceMarkers(Session client)
    {
        long now = Environment.TickCount64;
        if (now - _markersAt < 1000 || Board.Markers is not { } wanted)
            return;
        _markersAt = now;
        var data = client.Get<IPerPlayerDataClient>();
        if (!data.IsReplicated)
            return;
        var list = data.GetPerPlayerData<GPSMarkersData>(client.Get<ClientPlayersSessionComponent>().LocalPlayerIdentity).GPSMarkers;
        foreach (var old in InFlight.Where(p => p.Value < now).Select(p => p.Key).ToList())
            InFlight.Remove(old);
        var missing = new Dictionary<string, Vector3D>();
        foreach (var m in Thin(wanted))
            missing[m.Name] = m.Position;
        var remove = new List<GPSMarker>();
        foreach (var m in list)
        {
            if (!m.Name.StartsWith(MarkerPrefix, StringComparison.Ordinal))
                continue;
            if (missing.TryGetValue(m.Name, out var at) && Vector3D.Distance(at, m.Position) < 1)
                missing.Remove(m.Name);
            else
                remove.Add(m);
        }
        var add = missing.Where(m => !InFlight.ContainsKey(m.Key) && remove.All(r => r.Name != m.Key)).Take(MarkersAtOnce).ToList();
        remove = remove.Take(MarkersAtOnce).ToList();
        if (add.Count + remove.Count == 0)
            return;
        foreach (var m in add)
            InFlight[m.Key] = now + 5000;
        // On the UI thread, like the game's own GPS screen.
        Dispatcher.UIThread.Post(() => Hooks.Markers.Run(() =>
        {
            foreach (var m in remove)
                GPSMarkersData.RemoveMarker(client, m).SkipWait();
            var cfg = Singleton<DefinitionManager>.Instance.GetConfiguration<GPSMarkersConfiguration>();
            foreach (var m in add)
                GPSMarkersData.AddMarker(client, new GPSMarkerParams(cfg.PlayerMadeMarkerType, m.Key, m.Value, cfg.DefaultIcon, new ColorSRGB((byte)60, (byte)230, (byte)160, (byte)255), "Recorded by AI Control")).SkipWait();
        }));
    }

    /// <summary>A long flight sets hundreds of markers; past a point only every so many are shown. All of them are flown.</summary>
    private static IEnumerable<RouteMarker> Thin(IReadOnlyList<RouteMarker> all)
    {
        int every = Math.Max(1, (int)Math.Ceiling(all.Count / (double)MostMarkers));
        for (int i = 0; i < all.Count; i++)
            if (i % every == 0 || i == all.Count - 1)
                yield return all[i];
    }
}
