using System.Reflection;
using Keen.Game2.Simulation.GameSystems.Toolbars.Actions;
using Keen.Game2.Simulation.StreamedUI.Terminal.ControlPanel;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.UI.PropertyInspector;
using SE2Core;

namespace SE2AIControl.Game;

/// <summary>
/// What our blocks offer on toolbars, next to the game's own on/off. The game saves a toolbar slot as "member so-and-so
/// of type so-and-so"; these are the members it names. Saves refer to them: never rename one. They do nothing
/// themselves, see <see cref="ToolbarActions"/>.
/// </summary>
public static class BlockActions
{
    [Label("Start / stop recording"), ActionIcon("ActionIconTool")]
    public static void ToggleRecording() { }

    [Label("Set GPS marker"), ActionIcon("ActionIconText")]
    public static void SetMarker() { }

    [Label("Start / stop playback"), ActionIcon("ActionIconButton")]
    public static void TogglePlayback() { }
}

/// <summary>
/// Makes the game's toolbars offer and run <see cref="BlockActions"/>. The slots are the game's own types, so toolbars
/// are saved by the game itself; but it looks such members up among its own block pages, where ours can't be. So for
/// slots that name our type the member is filled in, and running one comes here.
/// </summary>
internal static class ToolbarActions
{
    private static readonly string OurType = typeof(BlockActions).FullName!;
    private static FieldInfo? _type, _button;

    public static void Declare(Feature f)
    {
        _type = f.NeedField(typeof(DetailModelToolbarActionBase), "_detailModel");
        _button = f.NeedField(typeof(DetailModelButtonToolbarAction), "_method");
        var hooks = typeof(ToolbarActions);
        f.Postfix(typeof(StreamedControlPanelSessionComponent), "GetAvailableActions", hooks, nameof(AvailablePostfix),
            pick: m => m.GetParameters() is { Length: 2 } p && p[1].ParameterType == typeof(EntityCompositeDefinition));
        foreach (string member in new[] { "get_Valid", "get_Label", "get_IconId", "get_Method", "Equals" })
            f.Prefix(typeof(DetailModelButtonToolbarAction), member, hooks, nameof(FillPrefix), pick: Declared);
        f.Prefix(typeof(DetailModelButtonToolbarAction), "TryRun", hooks, nameof(RunPrefix));
    }

    /// <summary>Of the two Equals the one about toolbar actions, not object's.</summary>
    private static bool Declared(MethodBase m) => m.GetParameters() is var p && (p.Length == 0 || p[0].ParameterType == typeof(IToolbarAction));

    private static MethodInfo Button(string name) => typeof(BlockActions).GetMethod(name)!;

    private static void AvailablePostfix(EntityCompositeDefinition block, List<IToolbarAction> __result)
    {
        if (!Blocks.IsOurs(block))
            return;
        foreach (string action in new[] { nameof(BlockActions.ToggleRecording), nameof(BlockActions.SetMarker), nameof(BlockActions.TogglePlayback) })
            __result.Add(new DetailModelButtonToolbarAction(Button(action)));
    }

    public static bool IsOurs(IToolbarAction? action) => action is DetailModelToolbarActionBase a && IsOurs(a);
    private static bool IsOurs(DetailModelToolbarActionBase action) => action.DetailModelType == OurType;

    private static void FillPrefix(DetailModelToolbarActionBase __instance)
    {
        if (IsOurs(__instance))
            Fill(__instance);
    }

    private static void Fill(DetailModelToolbarActionBase action)
    {
        if (_type!.GetValue(action) == null)
            _type.SetValue(action, typeof(BlockActions));
        if (action is DetailModelButtonToolbarAction b && _button!.GetValue(b) == null && typeof(BlockActions).GetMethod(b.MethodName) is { } method)
            _button.SetValue(b, method);
    }

    /// <summary>Server: a slot with one of ours was used, on a cockpit's toolbar or in some block's list of actions.</summary>
    private static bool RunPrefix(DetailModelToolbarActionBase __instance, BlockToolbarServerComponent toolbar, Entity block, ref bool __result)
    {
        if (!IsOurs(__instance))
            return true;
        __result = Hooks.Toolbars.Run(() => block.TryGet<PowerableBlockComponent>() is { } b && __instance is DetailModelButtonToolbarAction { MethodName: var name } && name switch
        {
            nameof(BlockActions.ToggleRecording) => ServerSide.Use(b, Command.Record),
            nameof(BlockActions.SetMarker) => ServerSide.Use(b, Command.Mark),
            nameof(BlockActions.TogglePlayback) => ServerSide.Use(b, Command.Play),
            _ => false,
        }, false);
        return false;
    }
}
