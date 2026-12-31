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
    public const int Damage = 10, Health = 120, Armoured = 180;

    // Position in sixteenths of a tile, seen from the defended island. Range in the same measure.
    public struct Gun { public int X, Y, Range, Shots; public float Height; }

    public sealed class Raid
    {
        public Deployment Deployment;
        public int Troops, Health, Towers, Landed;
        public bool Plated;
        public long X, Y, ToX, ToY; // the course
        public readonly List<Gun> Hits = new(); // one entry for every arrow
        public bool Down => Hits.Count * Damage >= Health;
        // An airship that falls takes everybody with it.
        public int Most => Troops / (Plated ? 4 : 2);
        public int Losses => Down ? Troops : Math.Min(Hits.Count, Most);
    }
    static readonly Dictionary<(IntPtr grid, IntPtr deployment), Raid> Raids = new();

    static bool IsRaid(Deployment d, Island defended) =>
        d.Owner != null && d.Owner.Pointer != defended.Owner.Pointer && d.Deploy.Length > 0 && Landing.IsMooring(d.Owner.Island, d.SourceBuilding.value);

    // All airships that attack an island in this turn, with the arrows that hit them. A tower has a fixed number of arrows and
    // shares them among the airships it reaches: always at the one with the fewest hits, and no longer at one that is falling.
    public static List<Raid> Plan(Island defended, IEnumerable<Deployment> deployments)
    {
        var raids = new List<Raid>();
        foreach (var d in deployments) if (IsRaid(d, defended)) raids.Add(Course(defended, d));
        if (raids.Count == 0) return raids;
        foreach (var b in defended.grid.Buildings)
        {
            if (b.type == null || !Tower(b.type, out int range, out int period, out var offset, out float height)) continue;
            var at = b.transform.TransformCombat(offset);
            // castle and guard tower 1 arrow, improved tower 2
            var gun = new Gun { X = 8 * at.x + 4, Y = 8 * at.y + 4, Range = 8 * range, Height = height, Shots = b.type.name == BuildingTypeName.GUARD_TOWER_UP ? 2 : 1 };
            var near = raids.FindAll(r => Reaches(gun, r.X, r.Y, r.ToX, r.ToY));
            foreach (var r in near) r.Towers++;
            for (int shot = 0; shot < gun.Shots; shot++)
            {
                Raid aim = null;
                foreach (var r in near) if (!r.Down && (aim == null || r.Hits.Count < aim.Hits.Count)) aim = r;
                aim?.Hits.Add(gun);
            }
        }
        return raids;
    }

    static Raid Course(Island defended, Deployment d)
    {
        var raid = new Raid { Deployment = d, Plated = Content.Plated(d.Owner) };
        raid.Health = raid.Plated ? Armoured : Health;
        for (int k = 0; k < d.Counts.Length; k++) raid.Troops += d.Counts[k];
        var cell = d.Deploy[0];
        raid.ToX = raid.X = 8 * cell.x + 4; raid.ToY = raid.Y = 8 * cell.y + 4; // a tile has two combat cells a side
        foreach (var b in d.Owner.Island.grid.Buildings)
        {
            if (b.id.value != d.SourceBuilding.value) continue;
            var p = b.transform.position;
            var here = defended.grid.transform.InverseTransformPoint(d.Owner.Island.grid.transform.TransformPoint(new UnityEngine.Vector3(p.x, 0f, p.y)));
            raid.X = (long)Math.Round(here.x * 16d); raid.Y = (long)Math.Round(here.z * 16d);
            break;
        }
        return raid;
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

        var all = new List<Deployment>();
        for (int i = 0; i < combat.deployments.Length; i++) all.Add(combat.deployments[i]);
        foreach (var r in Plan(combat.Island, all))
        {
            Raids[(combat.Pointer, r.Deployment.Pointer)] = r;
            Plugin.L.LogInfo($"Airship landing: {r.Troops} soldiers, health {r.Health}, {r.Towers} towers on its way hit it {r.Hits.Count} times and shot down {r.Losses}{(r.Down ? ", the airship is destroyed" : "")}.");
        }
    }

    public static void Landed(CombatGrid combat, Deployment deployment, int before)
    {
        if (!Raids.TryGetValue((combat.Pointer, deployment.Pointer), out var raid)) return;
        int now = Raw.ListCount(Raw.Ptr(combat.Pointer, 0xa0));
        for (int id = before; id < now; id++)
            if (raid.Landed++ >= raid.Troops - raid.Losses) // the last ones: their figures have already fallen from the deck
            {
                if (Flak.Took(raid.Deployment.Pointer)) Crew.Vanish(combat.unitVisuals[id]);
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
