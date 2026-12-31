using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using HarmonyLib;
using UnityEngine;

namespace Aviation;

// The attack strength beside a player's name counts only docks. Airships carry soldiers too, so they are added.
// A number on the screen only; what really sails or flies is decided elsewhere.
internal static class Strength
{
    static readonly Dictionary<IntPtr, (float until, int docks, int moorings)> Counted = new();

    public static bool WithAirships(PowerConstants power, Island island, out float strength)
    {
        strength = 0f;
        if (island == null || island.grid == null || island.statistics == null) return false;
        // Asked for every player in every frame; buildings change rarely.
        if (!Counted.TryGetValue(island.Pointer, out var c) || Time.unscaledTime > c.until || c.until > Time.unscaledTime + 1f)
        {
            c = (Time.unscaledTime + 0.5f, 0, 0);
            foreach (var b in island.grid.Buildings)
            {
                if (b.type == null) continue;
                if (b.type.name == Content.Mooring) c.moorings++;
                else if (b.type.name == BuildingTypeName.DOCK) c.docks++;
            }
            if (Counted.Count > 32) Counted.Clear();
            Counted[island.Pointer] = c;
        }
        if (c.moorings == 0) return false;
        var stats = island.statistics;
        int soldiers = Math.Min(stats.Storage.stored.military, (c.docks + c.moorings) * stats.ShipCapacity);
        float best = power.UnitPower(CombatData.SoldierFamilyUnitType(island, (Unit.Family)1));
        if (island.grid.unlockedSoldierFamilies.Contains((Unit.Family)2)) best = Mathf.Max(best, power.UnitPower(CombatData.SoldierFamilyUnitType(island, (Unit.Family)2)));
        strength = soldiers * best;
        return true;
    }
}

[HarmonyPatch(typeof(PowerConstants), nameof(PowerConstants.AttackPower))]
static class StrengthHook
{
    static void Postfix(PowerConstants __instance, Island __0, ref float __result)
    {
        try { if (Strength.WithAirships(__instance, __0, out float strength)) __result = strength; }
        catch (Exception e) { Plugin.Report("attack strength", e); }
    }
}
