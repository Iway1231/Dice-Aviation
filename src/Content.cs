using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using DiceKingdoms.Interface;
using DiceKingdoms.Network;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Unity.Mathematics;
using Core = DiceModders.ModCore.ModCore;

namespace Aviation;

internal static class Content
{
    public const BuildingTypeName Mooring = (BuildingTypeName)24;
    public const TechnologyName Research = (TechnologyName)22;
    public const int Books = 60;

    public static BuildingTypes Types;

    public static void AddBuilding(BuildingTypes types)
    {
        if (types == null || types.typesByName == null || types.Types == null || types.guardTower == null) return;
        Types = types;
        if (types.typesByName.ContainsKey(Mooring)) return;
        var like = types.guardTower;
        var type = new BuildingTypeDock
        {
            name = Mooring,
            localPositions = like.localPositions,
            localPositionsInWater = new Il2CppStructArray<int2>(0),
            heightOverrides = new Il2CppStructArray<BuildingType.HeightOverride>(0),
            visualPrefab = like.visualPrefab,
            cost = new ResourceAmount { wood = 6, stone = 3, gold = 3, hammer = 1 },
            tier = 3,
            bulkSize = 1,
            health = 40,
            pillageReward = like.pillageReward,
            remainsReward = new ResourceAmount { wood = 2, stone = 1 },
            hasEffectDescription = true,
        };
        var old = types.Types;
        var all = new Il2CppReferenceArray<BuildingType>(old.Length + 1);
        for (int i = 0; i < old.Length; i++) all[i] = old[i];
        all[old.Length] = type;
        types._Types_k__BackingField = all;
        types.typesByName[Mooring] = type;
        Plugin.L.LogInfo($"Mooring added as building {old.Length}.");
    }

    public static void AddTechnology(Technologies techs)
    {
        if (techs == null || techs.valuesByName == null || techs.Values == null || techs.unlockGuardTower == null) return;
        if (!techs.valuesByName.ContainsKey(Research))
        {
            var tech = new UnlockBuildingTechnology
            {
                name = Research,
                cost = new ResourceAmount { culture = Books },
                buildingTypes = techs.unlockGuardTower.buildingTypes,
                buildingTypeName = Mooring,
            };
            var old = techs.Values;
            var all = new Il2CppReferenceArray<Technology>(old.Length + 1);
            for (int i = 0; i < old.Length; i++) all[i] = old[i];
            all[old.Length] = tech;
            techs._Values_k__BackingField = all;
            techs.valuesByName[Research] = tech;
            Plugin.L.LogInfo($"Research added as technology {old.Length}, {Books} books.");
        }
        var trees = techs.techTrees;
        if (trees != null) for (int i = 0; i < trees.Length; i++) AddToTree(trees[i]);
    }

    // What has to be learned first, and where the new cell goes. Every civilization has its own place.
    static readonly Dictionary<int, TechnologyName> Parents = new();

    static TechnologyName? ParentFor(Technologies techs, int civilization) => civilization switch
    {
        0 => techs.unlockLandCamp.name,
        1 => techs.shipHoldOptimization.name,
        2 => techs.unlockStoneQuarry.name,
        3 => techs.unlockLighthouse.name,
        4 => techs.doubleCleanTile.name,
        _ => null,
    };

    static readonly HashSet<IntPtr> Done = new();

    static bool Placed(TechTree.Slot[] list, int mine)
    {
        var at = list[mine].position;
        bool linked = false;
        for (int i = 0; i < list.Length; i++)
        {
            if (i == mine) continue;
            if (list[i].position.x == at.x && list[i].position.y == at.y) return false;
            var links = list[i].links;
            for (int k = 0; links != null && k < links.Length; k++) if (links[k].toTechnology == Research) linked |= links[k].toSlot == mine;
        }
        return linked;
    }

    static void DropLink(TechTree.Slot slot)
    {
        var links = slot.links;
        if (links == null) return;
        var keep = new List<TechTree.Slot.Link>();
        for (int k = 0; k < links.Length; k++) if (links[k].toTechnology != Research) keep.Add(links[k]);
        if (keep.Count != links.Length) slot.links = new Il2CppStructArray<TechTree.Slot.Link>(keep.ToArray());
    }

    public static void AddToTree(TechTree tree)
    {
        if (tree == null || tree.slots == null) return;
        var slots = tree.slots;
        int n = slots.Length;
        var list = new TechTree.Slot[n];
        int mine = -1;
        for (int i = 0; i < n; i++) { list[i] = slots[i]; if (list[i].technology == Research) mine = i; }
        if (mine >= 0)
        {
            if (Placed(list, mine) || mine != n - 1) return;
            // Another mod has laid the tree out anew (Japan does): take the cell out and find a place again.
            n--;
            Array.Resize(ref list, n);
            for (int i = 0; i < n; i++) DropLink(list[i]);
        }
        var techs = tree.technologies;
        if (n == 0 || techs == null || techs.rituals == null) return;

        bool Free(int2 p)
        {
            if (p.x > 10) return false;
            foreach (var s in list) if (s.position.x == p.x && s.position.y == p.y) return false;
            return true;
        }
        int2 Right(TechTree.Slot s) => new int2 { x = s.position.x + 2, y = s.position.y };

        int civ = (int)tree.Civilization, parent = -1;
        var wanted = ParentFor(techs, civ);
        if (wanted != null) for (int i = 0; i < n; i++) if (list[i].technology == wanted.Value && Free(Right(list[i]))) { parent = i; break; }
        if (parent < 0)
        {
            var fit = new List<int>();
            for (int i = 0; i < n; i++)
            {
                var t = list[i].technology;
                if (list[i].position.x >= 2 && Free(Right(list[i])) && t != techs.rituals.name && t != techs.warlocks.name && t != techs.unlockWonder.name) fit.Add(i);
            }
            if (fit.Count == 0) { if (Done.Add(tree.Pointer)) Plugin.L.LogWarning($"No free place in the tree of civilization {civ}."); return; }
            parent = fit[(civ & 0x7fffffff) % fit.Count];
        }

        var above = list[parent];
        var slot = new TechTree.Slot { name = "Airship mooring", technology = Research, position = Right(above), links = new Il2CppStructArray<TechTree.Slot.Link>(0) };
        var before = above.links;
        int count = before == null ? 0 : before.Length;
        var links = new Il2CppStructArray<TechTree.Slot.Link>(count + 1);
        for (int i = 0; i < count; i++) links[i] = before[i];
        links[count] = new TechTree.Slot.Link { toTechnology = Research, toSlot = n };
        above.links = links;
        var grown = new Il2CppReferenceArray<TechTree.Slot>(n + 1);
        for (int i = 0; i < n; i++) grown[i] = i == parent ? above : list[i];
        grown[n] = slot;
        tree.slots = grown;
        tree.dependencies?.Clear(); // the game fills it again when asked; it must never be null
        var check = tree.slots[n];
        Plugin.L.LogInfo($"Civilization {civ}: research after {above.technology}, cell {check.position.x},{check.position.y}, technology {(int)check.technology}, parent links {tree.slots[parent].links.Length}.");
    }
}

[HarmonyPatch(typeof(BuildingTypes), nameof(BuildingTypes.Init))]
static class TypesHook { static void Postfix(BuildingTypes __instance) => Plugin.Try("building", () => Content.AddBuilding(__instance)); }

[HarmonyPatch(typeof(BuildingSerialization), nameof(BuildingSerialization.Awake))]
static class BuildingNetHook { static void Prefix(BuildingSerialization __instance) => Plugin.Try("building numbers", () => Content.AddBuilding(__instance.buildingTypes)); }

[HarmonyPatch(typeof(Technologies), nameof(Technologies.Init))]
static class TechHook { static void Postfix(Technologies __instance) => Plugin.Try("technology", () => Content.AddTechnology(__instance)); }

[HarmonyPatch(typeof(Technologies), nameof(Technologies.TechTree))]
static class TechLookupHook { static void Postfix(TechTree __result) => Plugin.Try("tree", () => Content.AddToTree(__result)); }

[HarmonyPatch(typeof(TechnologySerialization), nameof(TechnologySerialization.Awake))]
static class TechNetHook { static void Prefix(TechnologySerialization __instance) => Plugin.Try("technology numbers", () => Content.AddTechnology(__instance.technologies)); }

[HarmonyPatch(typeof(TechTree), nameof(TechTree.GetDependencies))]
static class TreeDependencyHook { static void Prefix(TechTree __instance) => Plugin.Try("tree links", () => Content.AddToTree(__instance)); }

[HarmonyPatch(typeof(TechTreeInterface), nameof(TechTreeInterface.Populate))]
static class TreeViewHook { static void Prefix(TechTreeInterface __instance) => Plugin.Try("tree view", () => Content.AddToTree(__instance.TechTree)); }

[HarmonyPatch(typeof(BuildInterface), nameof(BuildInterface.Awake))]
static class BuildMenuHook
{
    static void Postfix(BuildInterface __instance) => Plugin.Try("build menu", () =>
    {
        Content.AddBuilding(__instance.buildingTypes);
        var type = __instance.buildingTypes.Get(Content.Mooring);
        var old = __instance.buildableBuildingTypes;
        for (int i = 0; i < old.Length; i++) if (old[i] != null && old[i].name == Content.Mooring) return;
        var all = new Il2CppReferenceArray<BuildingType>(old.Length + 1);
        for (int i = 0; i < old.Length; i++) all[i] = old[i];
        all[old.Length] = type;
        __instance.buildableBuildingTypes = all;
    });
}

[HarmonyPatch(typeof(ITextElement.Localized), nameof(ITextElement.Localized.Render), MethodType.Getter)]
static class TextHook
{
    static readonly Dictionary<string, (string uk, string en)> Texts = new()
    {
        ["building.24.name"] = ("Причал дирижаблів", "Airship mooring"),
        ["building.24.effect"] = ("Дає один дирижабль. Він висаджує солдатів просто на суходіл ворожого острова. Сторожові вежі та замок поблизу збивають частину десанту.",
            "Provides one airship. It lands soldiers directly on the land of an enemy island. Guard towers and the castle nearby shoot down part of the landing party."),
        ["building.24.lore"] = ("Мури й береги більше не захист.", "Walls and shores are no longer a defence."),
        ["aviation.update.title"] = ("Дирижаблі оновлено", "Airships updated"),
        ["aviation.update.details"] = ("Завантажено версію {version}.\nПерезапустіть гру.",
            "Version {version} is downloaded.\nPlease restart the game."),
        ["technology.22.name"] = ("Повітроплавання", "Aeronautics"),
        ["technology.22.description"] = ("Дозволяє будувати причал дирижаблів.", "Allows building the airship mooring."),
    };

    [HarmonyPriority(Priority.First)]
    static bool Prefix(ITextElement.Localized __instance, ref string __result)
    {
        try
        {
            string key = __instance.key;
            if (key == null || !(key.StartsWith("aviation.", StringComparison.Ordinal) || key.StartsWith("building.24.", StringComparison.Ordinal) || key.StartsWith("technology.22.", StringComparison.Ordinal))) return true;
            if (!Texts.TryGetValue(key, out var text)) return true;
            string language = Core.Texts.Language ?? "";
            __result = (language.StartsWith("uk", StringComparison.OrdinalIgnoreCase) ? text.uk : text.en).Replace("{version}", Updater.NewVersion);
            return false;
        }
        catch (Exception e) { Plugin.Report("text", e); return true; }
    }
}

// At match start the game preloads copies of every building from its own table of amounts, which knows only the built-in ones.
// A missing entry stops the start of the match, so the mooring is added before the table is used.
[HarmonyPatch(typeof(PoolingBuffering.__c__DisplayClass4_0), nameof(PoolingBuffering.__c__DisplayClass4_0._Awake_b__0))]
static class PreloadHook
{
    static void Prefix(PoolingBuffering.__c__DisplayClass4_0 __instance) => Plugin.Try("preload", () =>
    {
        var amounts = __instance.buildingTypeFactors;
        var types = __instance.__4__this.buildingTypes.Types;
        int added = 0;
        for (int i = 0; i < types.Length; i++)
            if (!amounts.ContainsKey(types[i])) { amounts[types[i]] = 1; added++; }
        Plugin.L.LogInfo($"Match start: {added} building(s) added to the preload table.");
    });
}
