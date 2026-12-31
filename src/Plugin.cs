using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Core = DiceModders.ModCore.ModCore;

namespace Aviation;

[BepInPlugin(Id, "Dice Aviation", Number)]
[BepInDependency("DiceModders.ModCore")]
public sealed class Plugin : BasePlugin
{
    public const string Id = "dicekingdoms.aviation", Number = "1.6.0";
    internal static ManualLogSource L;
    static readonly HashSet<string> Reported = new();

    public override void Load()
    {
        L = Log;
        // Affects the match, so ModCore makes sure that everybody in the lobby has the mod.
        var on = Core.Mods.Switch(Config, true, true, "Airship mooring: a building that lands soldiers on enemy islands by air.");
        var update = Config.Bind("General", "AutoUpdate", true, "Download new versions of this mod from its GitHub page when the game starts. They are used after a restart.");
        Updater.Start(update.Value);
        if (!on.IsOn) { Log.LogInfo("Switched off in the config."); return; }
        var harmony = new Harmony(Id);
        int ok = 0, bad = 0;
        foreach (var type in new[] { typeof(TypesHook), typeof(BuildingNetHook), typeof(TechHook), typeof(TechLookupHook), typeof(TechNetHook), typeof(TreeDependencyHook), typeof(TreeViewHook),
            typeof(BuildMenuHook), typeof(PreloadHook), typeof(TextHook), typeof(GroundHook), typeof(ShoreHook), typeof(DeploymentHook), typeof(PlanningHook), typeof(SelectHook),
            typeof(PreviewHook), typeof(PlanHook), typeof(PrepareHook), typeof(DockVisualHook), typeof(ShipPrefabHook), typeof(SailToHook), typeof(SailPathHook), typeof(ShipUpdateHook),
            typeof(CombatInitHook), typeof(StepDeploymentHook), typeof(PaceHook), typeof(CrossingHook), typeof(WaitHook), typeof(ClockHook), typeof(ReturnHook), typeof(LeaveShipHook), typeof(BoardShipHook), typeof(UnitStepHook), typeof(SeatHook), typeof(RenewHook), typeof(ReportHook), typeof(StrengthHook), typeof(FallHook) })
        {
            try { harmony.CreateClassProcessor(type).Patch(); ok++; }
            catch (Exception e) { bad++; Log.LogError(type.Name + " not installed: " + e); }
        }
        try { Debark.Install(); ok++; } catch (Exception e) { bad++; Log.LogError("Landing not installed: " + e); }
        AddComponent<Clock>();
        Core.Civilizations.WhenGameDataLoaded(() => Try("visuals", Visuals.Build));
        Log.LogInfo($"Hooks installed: {ok}, failed: {bad}.");
    }

    internal static void Try(string what, Action action)
    {
        try { action(); } catch (Exception e) { Report(what, e); }
    }

    internal static void Report(string what, Exception e)
    {
        if (Reported.Add(what + e.GetType().Name)) L.LogError(what + ": " + e);
    }
}

// Reads of game objects by field offset, for values that the interop layer handles badly (nullables, generic layers).
internal static unsafe class Raw
{
    public static IntPtr Ptr(IntPtr o, int at) => *(IntPtr*)(o + at);
    public static int Int(IntPtr o, int at) => *(int*)(o + at);
    public static float Float(IntPtr o, int at) => *(float*)(o + at);
    public static bool Bool(IntPtr o, int at) => *(byte*)(o + at) != 0;
    public static int ListCount(IntPtr list) => list == IntPtr.Zero ? 0 : Int(list, 0x18);
}

// IslandGrid.Layer<T>: contents at 0x10, size at 0x18, row by row.
internal readonly unsafe struct Layer
{
    readonly byte* _data; readonly int _stride; public readonly int W, H;
    public Layer(IntPtr layer, int stride)
    {
        _stride = stride; W = Raw.Int(layer, 0x18); H = Raw.Int(layer, 0x1c);
        _data = (byte*)Raw.Ptr(layer, 0x10) + 0x20;
    }
    public bool Has(int x, int y) => x >= 0 && y >= 0 && x < W && y < H;
    public byte* At(int x, int y) => _data + (long)(y * W + x) * _stride;
    public bool Bool(int x, int y) => Has(x, y) && *At(x, y) != 0;
    public int Int(int x, int y) => Has(x, y) ? *(int*)At(x, y) : 0;
    public long Long(int x, int y) => Has(x, y) ? *(long*)At(x, y) : long.MinValue;
}
