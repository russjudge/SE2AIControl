using Keen.Game2.Client.UI.TerminalScreen.ControlPanel.Views;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2AIControl.Game;

/// <summary>
/// The plugin's features and every game hook/member each one needs. SE2Core checks everything exists before
/// patching, then patches only complete features (one ON/OFF log line each).
///
///   Blocks   - the AI Control block, added to the game's world definitions as they load.
///   Settings - its settings and route, kept in the block's own saved data.
///   Server   - the server tick: flying, recording, fighting.
///   Client   - the client tick: where the player is, and keeping their stick out of the AI's way.
///   Lights   - noticing the lights key while recording.
///   Markers  - the route's GPS markers.
///   Toolbars - the block's own entries on toolbars.
///   Panel    - its settings on the terminal's Control page.
///   Hud      - the lines on screen.
/// </summary>
[FeatureDeclarations]
internal static class Hooks
{
    public static Feature Blocks = null!, Settings = null!, Server = null!, Client = null!, Lights = null!, Markers = null!, Toolbars = null!, Panel = null!, Hud = null!;

    public static void Declare()
    {
        Blocks = Feature.Define("AI Control block", Game.Blocks.Declare);
        Settings = Feature.Define("Settings kept with saves", SettingsStore.Declare, Blocks);
        Server = Feature.Define("Flying ships", f =>
        {
            ShipParts.Declare(f);
            f.Prefix(typeof(Scene), "Tick", typeof(Hooks), nameof(SceneTickPrefix));
        }, Settings);
        Client = Feature.Define("The player's place and stick", ClientSide.Declare, Server);
        Lights = Feature.Define("Recording the lights key", f => f.Postfix(typeof(CubeGridComponent), "ToggleLights_Impl", typeof(Hooks), nameof(LightsPostfix)), Server);
        Markers = Feature.Define("GPS markers of routes", _ => { }, Client);
        Toolbars = Feature.Define("Toolbar actions", ToolbarActions.Declare, Server);
        Panel = Feature.Define("Settings on the Control page", f => f.Postfix(typeof(BlockControlsScreen), ".ctor", typeof(Hooks), nameof(BlockControlsPostfix)), Server);
        Hud = Feature.Define("Messages on screen", _ => { }, Server);
    }

    /// <summary>Engine thread, 1 Hz (called by the plugin's pump).</summary>
    public static void Tick()
    {
        if (!_watchingExit)
        {
            _watchingExit = true;
            Singleton<VRageCore>.Instance.OnApplicationExiting += OnExit;
        }
        if (Sessions.Server == null)
            Server.Run(ServerSide.Forget);
        if (Sessions.Client == null)
            Client.Run(ClientSide.Forget);
        Hud.Run(Game.Hud.EnsureInstalled);
    }

    private static bool _watchingExit;

    /// <summary>The game says it quits, before it takes anything apart: the last sure chance to free what is ours.</summary>
    private static void OnExit()
    {
        ServerSide.Exit();
    }

    /// <summary>Every scene tick (client, server and others). Must stay cheap for scenes that aren't ours.</summary>
    private static void SceneTickPrefix(Scene __instance)
    {
        var server = Sessions.Server;
        if (server != null && ReferenceEquals(__instance, server.Scene))
        {
            Server.Run(() => ServerSide.Tick(server));
            return;
        }
        var client = Sessions.Client;
        if (client != null && ReferenceEquals(__instance, client.Scene))
            Client.Run(() => ClientSide.Tick(client));
    }

    private static void LightsPostfix(CubeGridComponent __instance) => Lights.Run(() => ServerSide.LightsToggled(__instance));

    private static void BlockControlsPostfix(BlockControlsScreen __instance) => Panel.Run(() => AiPanel.AddTo(__instance));
}
