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
    public const TechnologyName Plating = (TechnologyName)23;
    public const int Books = 100, PlatingBooks = 80;

    public static BuildingTypes Types;
    public static ShipCapacityTechnology Armour;

    public static bool Plated(Player owner) => Armour != null && owner != null && owner.Island != null && owner.Island.statistics != null && owner.Island.statistics.IsTechnologyLearnt(Armour);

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
            cost = new ResourceAmount { wood = 8, stone = 5, gold = 5, hammer = 1 },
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
        if (!techs.valuesByName.ContainsKey(Plating))
        {
            // A second "ship hold" research that adds nothing to the hold: the game treats it like any other upgrade, and
            // what it does for airships is decided in Counter.
            Armour = new ShipCapacityTechnology { name = Plating, cost = new ResourceAmount { culture = PlatingBooks }, addedFactor = 0, icon = techs.shipHoldOptimization.icon };
            var old = techs.Values;
            var all = new Il2CppReferenceArray<Technology>(old.Length + 1);
            for (int i = 0; i < old.Length; i++) all[i] = old[i];
            all[old.Length] = Armour;
            techs._Values_k__BackingField = all;
            techs.valuesByName[Plating] = Armour;
            Plugin.L.LogInfo($"Armour added as technology {old.Length}, {PlatingBooks} books.");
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

    static bool Ours(TechnologyName name) => name is Research or Plating;

    static bool Placed(TechTree.Slot[] list, TechnologyName name)
    {
        int mine = Array.FindIndex(list, s => s.technology == name);
        if (mine < 0) return false;
        var at = list[mine].position;
        bool linked = false;
        for (int i = 0; i < list.Length; i++)
        {
            if (i == mine) continue;
            if (list[i].position.x == at.x && list[i].position.y == at.y) return false;
            var links = list[i].links;
            for (int k = 0; links != null && k < links.Length; k++) if (links[k].toTechnology == name) linked |= links[k].toSlot == mine;
        }
        return linked;
    }

    static void DropLinks(TechTree.Slot slot)
    {
        var links = slot.links;
        if (links == null) return;
        var keep = new List<TechTree.Slot.Link>();
        for (int k = 0; k < links.Length; k++) if (!Ours(links[k].toTechnology)) keep.Add(links[k]);
        if (keep.Count != links.Length) slot.links = new Il2CppStructArray<TechTree.Slot.Link>(keep.ToArray());
    }

    static bool Free(List<TechTree.Slot> list, int x, int y)
    {
        if (x > 10 || y < 0 || y > 4) return false;
        foreach (var s in list) if (s.position.x == x && s.position.y == y) return false;
        return true;
    }

    // A new cell that needs the one at "parent".
    static void Grow(List<TechTree.Slot> list, int parent, TechnologyName name, string label, int x, int y)
    {
        var above = list[parent];
        var before = above.links;
        int count = before == null ? 0 : before.Length;
        var links = new Il2CppStructArray<TechTree.Slot.Link>(count + 1);
        for (int i = 0; i < count; i++) links[i] = before[i];
        links[count] = new TechTree.Slot.Link { toTechnology = name, toSlot = list.Count };
        above.links = links;
        list.Add(new TechTree.Slot { name = label, technology = name, position = new int2 { x = x, y = y }, links = new Il2CppStructArray<TechTree.Slot.Link>(0) });
    }

    public static void AddToTree(TechTree tree)
    {
        if (tree == null || tree.slots == null || tree.slots.Length == 0) return;
        var slots = tree.slots;
        var now = new TechTree.Slot[slots.Length];
        for (int i = 0; i < now.Length; i++) now[i] = slots[i];
        if (Done.Contains(tree.Pointer) && Array.Exists(now, s => s.technology == Research) || Placed(now, Research) && Placed(now, Plating)) return;
        var techs = tree.technologies;
        if (techs == null || techs.rituals == null) return;

        // Start from the tree without our cells: another mod may have laid it out anew (Japan does).
        int n = now.Length;
        while (n > 0 && Ours(now[n - 1].technology)) n--;
        for (int i = 0; i < n; i++) if (Ours(now[i].technology)) return; // moved by somebody else, leave it
        var list = new List<TechTree.Slot>();
        for (int i = 0; i < n; i++) { DropLinks(now[i]); list.Add(now[i]); }

        int civ = (int)tree.Civilization, parent = -1;
        var wanted = ParentFor(techs, civ);
        if (wanted != null) for (int i = 0; i < n; i++) if (list[i].technology == wanted.Value && Free(list, list[i].position.x + 2, list[i].position.y)) { parent = i; break; }
        if (parent < 0)
        {
            var fit = new List<int>();
            for (int i = 0; i < n; i++)
            {
                var kind = list[i].technology;
                if (list[i].position.x >= 2 && Free(list, list[i].position.x + 2, list[i].position.y) && kind != techs.rituals.name && kind != techs.warlocks.name && kind != techs.unlockWonder.name) fit.Add(i);
            }
            if (fit.Count == 0) { if (Done.Add(tree.Pointer)) Plugin.L.LogWarning($"No free place in the tree of civilization {civ}."); return; }
            parent = fit[(civ & 0x7fffffff) % fit.Count];
        }
        Grow(list, parent, Research, "Airship mooring", list[parent].position.x + 2, list[parent].position.y);

        var from = list[n].position;
        string plated = "none";
        foreach (var (dx, dy) in new[] { (2, 0), (2, 1), (2, -1), (2, 2), (2, -2), (0, 1), (0, -1), (2, 3), (2, -3) })
            if (Free(list, from.x + dx, from.y + dy))
            {
                Grow(list, n, Plating, "Airship armour", from.x + dx, from.y + dy);
                plated = $"{from.x + dx},{from.y + dy}";
                break;
            }
        if (plated == "none") Done.Add(tree.Pointer);

        var grown = new Il2CppReferenceArray<TechTree.Slot>(list.Count);
        for (int i = 0; i < list.Count; i++) grown[i] = list[i];
        tree.slots = grown;
        tree.dependencies?.Clear(); // the game fills it again when asked; it must never be null
        Plugin.L.LogInfo($"Civilization {civ}: airships after {list[parent].technology} at {from.x},{from.y}, armour at {plated}, {tree.slots.Length} cells.");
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
        ["building.24.effect"] = ("Дирижабль висаджує десант на суходіл. Вежі можуть його збити.",
            "Its airship lands troops on enemy land. Towers can shoot it down."),
        ["building.24.lore"] = ("Мури більше не захист.", "Walls are no defence."),
        ["aviation.update.title"] = ("Дирижаблі оновлено", "Airships updated"),
        ["aviation.update.details"] = ("Завантажено версію {version}.\nПерезапустіть гру.",
            "Version {version} is downloaded.\nPlease restart the game."),
        ["technology.22.name"] = ("Повітроплавання", "Aeronautics"),
        ["technology.23.name"] = ("Броньовані дирижаблі", "Armoured airships"),
        ["technology.23.description"] = ("Міцність дирижаблів зростає зі 120 до 180. Від стріл гине не більше чверті десанту замість половини.",
            "Airships get 180 health instead of 120. Arrows fell at most a quarter of the landing party instead of a half."),
        ["technology.22.description"] = ("Дозволяє будувати причал дирижаблів. Вежі стріляють по них завжди, а воїни лише тоді, коли є стрілецький тир.",
            "Allows building the airship mooring. Towers always shoot at airships, soldiers only if there is an archery range."),
    };

    [HarmonyPriority(Priority.First)]
    static bool Prefix(ITextElement.Localized __instance, ref string __result)
    {
        try
        {
            string key = __instance.key;
            if (key == null || !(key.StartsWith("aviation.", StringComparison.Ordinal) || key.StartsWith("building.24.", StringComparison.Ordinal) || key.StartsWith("technology.22.", StringComparison.Ordinal) || key.StartsWith("technology.23.", StringComparison.Ordinal))) return true;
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
