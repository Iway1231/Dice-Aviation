using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Unity.Mathematics;

namespace Aviation;

// Towers shoot at an airship on its way in, and so do the soldiers left at home if the island has an archery range. Over the sea it is fast, over the island slow, so
// the further inland it lands, the more arrows it takes. Who can reach its course and how many soldiers fall is worked out
// with whole numbers only, so every computer gets the same result. Flak shows the shots during the flight; the soldiers are
// taken from the fight when they would have landed, because the game does not know them earlier.
internal static class Counter
{
    public const int Damage = 10, Health = 120, Armoured = 180;
    const int Reload = 48;                          // a tower shoots again after this way over the island (sixteenths of a tile)
    const int AtShore = 4, PerTile = 1;             // the most hits by towers: this many, and more for every tile over the island
    public const int HitsPerSoldier = 2;            // every second arrow fells a soldier
    const int SoldiersPerArrow = 2, MostArrows = 4; // the home guard, at the landing place
    const int GuardRemain = 40;                     // how far from landing the home guard starts to shoot

    // Position in sixteenths of a tile, seen from the defended island. Range in the same measure.
    public struct Gun { public int X, Y, Range, Shots; public float Height; public int Remain; }

    public sealed class Raid
    {
        public Deployment Deployment;
        public int Troops, Health, Towers, Guards, Landed, ByTowers;
        public bool Plated;
        public long X, Y, ToX, ToY; // the course
        public long Length, Shore;  // its length, and where it reaches the island
        public readonly List<Gun> Hits = new(); // one entry for every arrow, in the order of the flight
        public bool Down => Hits.Count * Damage >= Health;
        public float Inland => (Length - Shore) / 16f;
        // An airship that falls takes everybody with it.
        public int Most => Troops / (Plated ? 4 : 2);
        public int Losses => Down ? Troops : Math.Min(Hits.Count / HitsPerSoldier, Most);
    }
    static readonly Dictionary<(IntPtr grid, IntPtr deployment), Raid> Raids = new();

    static bool IsRaid(Deployment d, Island defended) =>
        d.Owner != null && d.Owner.Pointer != defended.Owner.Pointer && d.Deploy.Length > 0 && Landing.IsMooring(d.Owner.Island, d.SourceBuilding.value);

    public static List<Raid> Plan(Island defended, IEnumerable<Deployment> deployments)
    {
        var raids = new List<Raid>();
        var guards = new List<(int building, int soldiers)>();
        foreach (var d in deployments)
        {
            if (IsRaid(d, defended)) raids.Add(Course(defended, d));
            else if (d.Owner != null && d.Owner.Pointer == defended.Owner.Pointer)
            {
                int n = 0;
                for (int k = 0; k < d.Counts.Length && k < d.UnitTypes.Length; k++) if (Fights(d.UnitTypes[k])) n += d.Counts[k];
                if (n > 0) guards.Add((d.SourceBuilding.value, n));
            }
        }
        foreach (var r in raids) Measure(defended, r);
        if (raids.Count == 0) return raids;
        if (!Trained(defended)) guards.Clear();
        Shoot(defended, raids, guards);
        return raids;
    }

    // Towers always shoot. Soldiers can do it only with an archery range: it has to be researched and to stand on the island.
    static bool Trained(Island island)
    {
        bool stands = false;
        foreach (var b in island.grid.Buildings) if (b.type != null && b.type.name == BuildingTypeName.ARCHERY_RANGE) { stands = true; break; }
        if (!stands) return false;
        var st = island.statistics;
        var slots = st?.TechTree?.Slots;
        if (slots == null) return true;
        for (int i = 0; i < slots.Length; i++)
            if (slots[i].technology == TechnologyName.UNLOCK_ARCHERY_RANGE) return st.IsTechnologyLearnt(st.technologies.Get(TechnologyName.UNLOCK_ARCHERY_RANGE));
        return true; // a civilization that has it from the start
    }

    static bool Fights(Unit.Type type) => type is Unit.Type.ARCHER or Unit.Type.SOLDIER or Unit.Type.SORCERER or Unit.Type.TEMPLAR or Unit.Type.WARLOCK;

    // One salvo: when it is fired at each airship (way left to the landing place), or -1 where it cannot be.
    sealed class Salvo { public Gun Gun; public int[] Remain; public int First, Order; public bool Tower; }

    // However many towers there are, only so many can take aim at once: the way over the island decides. So a landing at the
    // edge is possible on a strongly defended island too, and one far inland is dangerous already with a few towers.
    static bool Open(Raid r, int remain) => r.ByTowers < AtShore + PerTile * Math.Max(0, r.Length - r.Shore - remain) / 16;

    // Everybody has a number of arrows and shares them among the airships in reach: always at the one with the fewest hits,
    // and no longer at one that is falling.
    static void Shoot(Island defended, List<Raid> raids, List<(int building, int soldiers)> guards)
    {
        var salvos = new List<Salvo>();
        void Add(Gun gun, int[] remain, bool tower)
        {
            int first = -1;
            foreach (int r in remain) first = Math.Max(first, r);
            if (first >= 0) salvos.Add(new Salvo { Gun = gun, Remain = remain, First = first, Order = salvos.Count, Tower = tower });
        }
        int soldiers = 0, home = -1, most = 0;
        foreach (var (building, n) in guards) { soldiers += n; if (n > most) { most = n; home = building; } }
        Gun? guard = null;
        foreach (var b in defended.grid.Buildings)
        {
            if (b.id.value == home) guard = new Gun { X = 16 * b.transform.position.x + 8, Y = 16 * b.transform.position.y + 8, Range = 16 * 60, Height = 1.2f, Shots = 1 };
            if (b.type == null || !Tower(b.type, out int range, out int period, out var offset, out float height)) continue;
            var at = b.transform.TransformCombat(offset);
            // castle and guard tower 1 arrow a salvo, improved tower 2
            var gun = new Gun { X = 8 * at.x + 4, Y = 8 * at.y + 4, Range = 8 * range, Height = height, Shots = b.type.name == BuildingTypeName.GUARD_TOWER_UP ? 2 : 1 };
            var fired = new List<List<int>>();
            int count = 0;
            foreach (var r in raids) { var l = Salvos(gun, r); fired.Add(l); count = Math.Max(count, l.Count); if (l.Count > 0) r.Towers++; }
            for (int k = 0; k < count; k++)
            {
                var remain = new int[raids.Count];
                for (int i = 0; i < remain.Length; i++) remain[i] = k < fired[i].Count ? fired[i][k] : -1;
                Add(gun, remain, true);
            }
        }
        if (guard != null)
        {
            int arrows = Math.Min(soldiers / SoldiersPerArrow, MostArrows);
            foreach (var r in raids) r.Guards = soldiers;
            for (int k = 0; k < arrows; k++)
            {
                var remain = new int[raids.Count];
                for (int i = 0; i < remain.Length; i++) remain[i] = (int)Math.Min(raids[i].Length, GuardRemain - 6 * k);
                Add(guard.Value, remain, false);
            }
        }
        salvos.Sort((a, b) => a.First != b.First ? b.First.CompareTo(a.First) : a.Order.CompareTo(b.Order));
        foreach (var s in salvos)
            for (int shot = 0; shot < s.Gun.Shots; shot++)
            {
                int aim = -1;
                for (int i = 0; i < raids.Count; i++) if (s.Remain[i] >= 0 && !raids[i].Down && (!s.Tower || Open(raids[i], s.Remain[i])) && (aim < 0 || raids[i].Hits.Count < raids[aim].Hits.Count)) aim = i;
                if (aim < 0) break;
                var gun = s.Gun;
                gun.Remain = s.Remain[aim];
                raids[aim].Hits.Add(gun);
                if (s.Tower) raids[aim].ByTowers++;
            }
    }

    // How long the course is and where it first meets land.
    static void Measure(Island defended, Raid r)
    {
        long dx = r.ToX - r.X, dy = r.ToY - r.Y;
        r.Length = Math.Max(1, Root(dx * dx + dy * dy));
        r.Shore = r.Length;
        var grid = defended.grid;
        var size = grid.size;
        for (long s = 0; s < r.Length; s += 8)
        {
            long x = r.X + dx * s / r.Length, y = r.Y + dy * s / r.Length;
            if (x < 0 || y < 0 || x >= 16L * size.x || y >= 16L * size.y) continue;
            if ((int)grid.Ground(new int2 { x = (int)(x / 16), y = (int)(y / 16) }) == 0) continue;
            r.Shore = s;
            break;
        }
    }

    // One salvo when the airship comes into reach, and another after every stretch it flies in reach over the island.
    static List<int> Salvos(Gun g, Raid r)
    {
        var list = new List<int>();
        long dx = r.ToX - r.X, dy = r.ToY - r.Y, px = g.X - r.X, py = g.Y - r.Y;
        long along = (px * dx + py * dy) / r.Length, across = (px * dy - py * dx) / r.Length, reach = (long)g.Range * g.Range - across * across;
        if (reach < 0) return list;
        long half = Root(reach), from = Math.Max(0, along - half), to = Math.Min(r.Length, along + half);
        if (from > to) return list;
        list.Add((int)(r.Length - from));
        for (long s = Math.Max(from, r.Shore) + Reload; s <= to; s += Reload) list.Add((int)(r.Length - s));
        return list;
    }

    static long Root(long v)
    {
        if (v <= 0) return 0;
        long r = (long)Math.Sqrt(v);
        while (r * r > v) r--;
        while ((r + 1) * (r + 1) <= v) r++;
        return r;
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
            Plugin.L.LogInfo($"Airship landing: {r.Troops} soldiers, health {r.Health}, {r.Inland:0.0} tiles over the island, {r.Towers} towers and {r.Guards} archers at home hit it {r.Hits.Count} times and shot down {r.Losses}{(r.Down ? ", the airship is destroyed" : "")}.");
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
