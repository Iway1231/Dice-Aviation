using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Unity.Mathematics;

namespace Aviation;

// Towers shoot at an airship on its way in. Who can reach its course and how many soldiers fall is worked out from the
// buildings with whole numbers only, so every computer gets the same result. Flak shows the shots during the flight; the
// soldiers are taken from the fight when they would have landed, because the game does not know them earlier.
internal static class Counter
{
    // Position in sixteenths of a tile, seen from the defended island. Range in the same measure.
    public struct Gun { public int X, Y, Range, Shots; public float Height; }

    // An airship has 60 health and an arrow takes 10: it takes the castle and two or three towers together to bring one down.
    public const int Health = 60, Damage = 10;

    public static bool Down(List<Gun> guns) => Hits(guns) * Damage >= Health;

    static int Hits(List<Gun> guns)
    {
        int shots = 0;
        foreach (var g in guns) shots += g.Shots;
        return shots;
    }

    sealed class Raid { public int Troops, Losses, Landed; public IntPtr Deployment; }
    static readonly Dictionary<(IntPtr grid, IntPtr deployment), Raid> Raids = new();

    public static int Troops(Deployment d)
    {
        int n = 0;
        for (int k = 0; k < d.Counts.Length; k++) n += d.Counts[k];
        return n;
    }

    public static bool IsRaid(Deployment d, Island defended) =>
        d.Owner != null && d.Owner.Pointer != defended.Owner.Pointer && d.Deploy.Length > 0 && Landing.IsMooring(d.Owner.Island, d.SourceBuilding.value);

    // Every tower that reaches the straight course from the mooring to the landing place.
    public static List<Gun> Guns(Island defended, Deployment raid)
    {
        var result = new List<Gun>();
        var cell = raid.Deploy[0];
        long bx = 8 * cell.x + 4, by = 8 * cell.y + 4, ax = bx, ay = by; // a tile has two combat cells a side
        foreach (var b in raid.Owner.Island.grid.Buildings)
        {
            if (b.id.value != raid.SourceBuilding.value) continue;
            var p = b.transform.position;
            var here = defended.grid.transform.InverseTransformPoint(raid.Owner.Island.grid.transform.TransformPoint(new UnityEngine.Vector3(p.x, 0f, p.y)));
            ax = (long)Math.Round(here.x * 16d); ay = (long)Math.Round(here.z * 16d);
            break;
        }
        foreach (var b in defended.grid.Buildings)
        {
            if (b.type == null || !Tower(b.type, out int range, out int period, out var offset, out float height)) continue;
            var at = b.transform.TransformCombat(offset);
            var gun = new Gun { X = 8 * at.x + 4, Y = 8 * at.y + 4, Range = 8 * range, Height = height, Shots = Math.Clamp((40 + period / 2) / period, 1, 3) }; // castle 1, guard tower 2, improved tower 3
            if (Reaches(gun, ax, ay, bx, by)) result.Add(gun);
        }
        return result;
    }

    public static int Losses(List<Gun> guns, int troops)
    {
        return Down(guns) ? troops : Math.Min(Hits(guns), troops / 2); // an airship that falls takes everybody with it
    }

    static bool Reaches(Gun g, long ax, long ay, long bx, long by)
    {
        long dx = bx - ax, dy = by - ay, px = g.X - ax, py = g.Y - ay, r = g.Range, length = dx * dx + dy * dy, along = px * dx + py * dy;
        if (along <= 0) return px * px + py * py <= r * r;
        if (along >= length) { px = g.X - bx; py = g.Y - by; return px * px + py * py <= r * r; }
        long across = px * dy - py * dx;
        return across * across <= r * r * length;
    }

    // BuildingType.tower: a flag, then range, period, offset, height.
    static bool Tower(BuildingType type, out int range, out int period, out int2 offset, out float height)
    {
        const int at = 0xc8;
        var p = type.Pointer;
        range = Raw.Int(p, at + 4); period = Raw.Int(p, at + 8);
        offset = new int2 { x = Raw.Int(p, at + 12), y = Raw.Int(p, at + 16) };
        height = Raw.Float(p, at + 20);
        return Raw.Bool(p, at) && range > 0 && period > 0;
    }

    public static void Start(CombatGrid combat)
    {
        var stale = new List<(IntPtr, IntPtr)>();
        foreach (var key in Raids.Keys) if (key.grid == combat.Pointer) stale.Add(key);
        foreach (var key in stale) Raids.Remove(key);

        var island = combat.Island;
        var deployments = combat.deployments;
        for (int i = 0; i < deployments.Length; i++)
        {
            var d = deployments[i];
            if (!IsRaid(d, island)) continue;
            int troops = Troops(d);
            var guns = Guns(island, d);
            int losses = Losses(guns, troops);
            Raids[(combat.Pointer, d.Pointer)] = new Raid { Troops = troops, Losses = losses, Deployment = d.Pointer };
            Plugin.L.LogInfo($"Airship landing: {troops} soldiers, {guns.Count} towers on its way shot down {losses}{(Down(guns) ? ", the airship is destroyed" : "")}.");
        }
    }

    public static void Landed(CombatGrid combat, Deployment deployment, int before)
    {
        if (!Raids.TryGetValue((combat.Pointer, deployment.Pointer), out var raid)) return;
        int now = Raw.ListCount(Raw.Ptr(combat.Pointer, 0xa0));
        for (int id = before; id < now; id++)
            if (raid.Landed++ >= raid.Troops - raid.Losses) // the last ones: their figures have already fallen from the deck
            {
                if (Flak.Took(raid.Deployment)) Crew.Vanish(combat.unitVisuals[id]);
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
