using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Unity.Mathematics;

namespace Aviation;

// Towers shoot at a landing party. Runs inside the game's simulation with whole numbers only, so every computer gets the same result.
internal static class Counter
{
    sealed class Raid { public int Losses, Landed; }
    static readonly Dictionary<(IntPtr grid, IntPtr deployment), Raid> Raids = new();

    public static void Start(CombatGrid combat)
    {
        var stale = new List<(IntPtr, IntPtr)>();
        foreach (var key in Raids.Keys) if (key.grid == combat.Pointer) stale.Add(key);
        foreach (var key in stale) Raids.Remove(key);

        var defender = combat.Island.Owner;
        var deployments = combat.deployments;
        for (int i = 0; i < deployments.Length; i++)
        {
            var d = deployments[i];
            var attacker = d.Owner;
            if (attacker == null || attacker.Pointer == defender.Pointer || d.Deploy.Length == 0) continue;
            if (!Landing.IsMooring(attacker.Island, d.SourceBuilding.value)) continue;
            int troops = 0;
            for (int k = 0; k < d.Counts.Length; k++) troops += d.Counts[k];
            int losses = Math.Min(Fire(combat, d.Deploy[0]), troops / 2);
            Raids[(combat.Pointer, d.Pointer)] = new Raid { Losses = losses };
            Plugin.L.LogInfo($"Airship landing: {troops} soldiers, towers shoot down {losses}.");
        }
    }

    // Tower: range 0x0, period 0x4, position 0x14, 44 bytes each.
    static int Fire(CombatGrid combat, int2 at)
    {
        var list = Raw.Ptr(combat.Pointer, 0xc8);
        if (list == IntPtr.Zero) return 0;
        var items = Raw.Ptr(list, 0x10);
        int total = 0;
        for (int i = 0, n = Raw.ListCount(list); i < n; i++)
        {
            int o = 0x20 + i * 44;
            int range = Raw.Int(items, o), period = Raw.Int(items, o + 4);
            int dx = Raw.Int(items, o + 0x14) - at.x, dy = Raw.Int(items, o + 0x18) - at.y;
            if (period <= 0 || dx * dx + dy * dy > range * range) continue;
            total += Math.Clamp((40 + period / 2) / period, 1, 3); // castle 1, guard tower 2, improved tower 3
        }
        return total;
    }

    public static void Landed(CombatGrid combat, Deployment deployment, int before)
    {
        if (!Raids.TryGetValue((combat.Pointer, deployment.Pointer), out var raid)) return;
        int now = Raw.ListCount(Raw.Ptr(combat.Pointer, 0xa0));
        for (int id = before; id < now; id++)
            if (raid.Landed++ % 2 == 1 && raid.Losses > 0)
            {
                raid.Losses--;
                combat.UnitDie(combat.Island.Owner, new Unit.Id(id), new float3 { y = -1f });
            }
    }
}

[HarmonyPatch(typeof(CombatGrid), nameof(CombatGrid.Init))]
static class CombatInitHook
{
    // The ground under a ship is made walkable for its crew. Under an airship that would open walls and cliffs,
    // so while the fight is being set up only the free landing cells are given, then the full list is put back.
    static void Prefix(IslandGrid islandGrid, Il2CppReferenceArray<Deployment> deployments, out List<(Deployment, Il2CppStructArray<int2>)> __state)
    {
        var changed = new List<(Deployment, Il2CppStructArray<int2>)>();
        __state = changed;
        Plugin.Try("landing cells", () =>
        {
            var defender = islandGrid.island.Owner;
            for (int i = 0; i < deployments.Length; i++)
            {
                var d = deployments[i];
                var owner = d.Owner;
                if (owner == null || owner.Pointer == defender.Pointer || !Landing.IsMooring(owner.Island, d.SourceBuilding.value)) continue;
                changed.Add((d, d.Walkable));
                d._Walkable_k__BackingField = d.Deploy;
            }
        });
    }

    static void Postfix(CombatGrid __instance, List<(Deployment, Il2CppStructArray<int2>)> __state)
    {
        foreach (var (deployment, cells) in __state) deployment._Walkable_k__BackingField = cells;
        Plugin.Try("combat start", () => Counter.Start(__instance));
    }
}

[HarmonyPatch(typeof(CombatGrid), nameof(CombatGrid.StepDeployment))]
static class StepDeploymentHook
{
    static void Prefix(CombatGrid __instance, out int __state) => __state = Raw.ListCount(Raw.Ptr(__instance.Pointer, 0xa0));
    static void Postfix(CombatGrid __instance, Deployment __0, int __state)
    {
        try { if (Raw.ListCount(Raw.Ptr(__instance.Pointer, 0xa0)) > __state) Counter.Landed(__instance, __0, __state); }
        catch (Exception e) { Plugin.Report("tower fire", e); }
    }
}
