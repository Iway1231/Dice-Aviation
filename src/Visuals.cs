using System;
using System.Collections.Generic;
using System.Linq;
using DiceKingdoms.Game;
using DiceKingdoms.Interface;
using DiceModders.ModCore.Tools;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Unity.Mathematics;
using UnityEngine;

namespace Aviation;

internal static class Visuals
{
    public const string ShipName = "aviation-airship";
    const string DockName = "aviation-mooring";
    public const float Hover = 0.7f; // ships move at the sea's level, half a metre below the ground
    public static ShipVisual Airship;
    public static GameObject Arrow;

    public static void Build()
    {
        if (Airship != null) return;
        var types = Content.Types;
        if (types == null) { Plugin.L.LogError("No building types, the mooring keeps the look of a guard tower."); return; }
        var like = types.guardTower.visualPrefab;
        var material = PaperMaterial(like.gameObject);
        var cells = Cells();

        var ship = Prefabs.Copy(types.dock.visualPrefab.GetComponentInChildren<ShipVisual>(true), ShipName);
        ship.transform.localPosition = Vector3.zero;
        ship.transform.localRotation = Quaternion.identity;
        Hide(ship.gameObject);
        foreach (var collider in ship.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.DestroyImmediate(collider);
        ship.particles = new Il2CppReferenceArray<ParticleSystem>(0);
        // Its own holder: the ship's animation moves everything under the old one and would sink the model by two metres.
        var body = new GameObject("airship-body") { layer = ship.gameObject.layer }.transform;
        body.SetParent(ship.transform, false);
        ship.hideParent = body.gameObject;
        Model(body, ship.transform, "airship", Shapes.Airship(), material, cells);
        var propeller = Model(body, ship.transform, Flight.PropellerName, Shapes.Propeller(), material, cells);
        var hub = Shapes.PropellerHub;
        propeller.position = ship.transform.TransformPoint(new Vector3(hub.X, hub.Y, hub.Z));
        Model(body, ship.transform, Armour.PartName, Shapes.Armour(), material, cells).gameObject.SetActive(false);
        var ramp = Model(body, ship.transform, Flight.RampName, Shapes.Ramp(), material, cells);
        var hinge = Shapes.RampHinge;
        ramp.position = ship.transform.TransformPoint(new Vector3(hinge.X, hinge.Y, hinge.Z));
        var deck = new GameObject("airship-deck") { layer = ship.gameObject.layer }.transform; // where the soldiers stand
        deck.SetParent(ship.transform, false);
        deck.localPosition = new Vector3(0, 0.15f, 0);
        ship.unitVisualsHolder = deck;

        var dock = Prefabs.Copy(like, DockName);
        Hide(dock.gameObject);
        var holder = dock.visual != null ? dock.visual : dock.transform;
        Model(holder, dock.transform, "mooring", Shapes.Tower(), material, cells);
        // Shown by the game instead of the building when its health is gone.
        if (dock.damagedVisual != null) Model(dock.damagedVisual, dock.transform, "mooring-ruin", Shapes.Ruin(), material, cells);
        var moored = UnityEngine.Object.Instantiate(ship, holder);
        moored.name = ShipName;
        moored.transform.position = dock.transform.TransformPoint(new Vector3(0, Shapes.MooredAt, -0.5f));
        moored.transform.rotation = dock.transform.rotation;

        var quiver = new GameObject("aviation-arrow");
        quiver.SetActive(false);
        UnityEngine.Object.DontDestroyOnLoad(quiver);
        Model(quiver.transform, quiver.transform, "arrow", Shapes.Arrow(), material, cells);
        Arrow = quiver;
        foreach (var (name, shape) in new[] { ("fire", Shapes.Puff(Paint.Gold)), ("flame", Shapes.Puff(Paint.Wood)), ("smoke", Shapes.Puff(Paint.Burnt)), ("wreck", Shapes.Wreck()),
            ("scrap-team", Shapes.Scrap(Paint.Team)), ("scrap-cloth", Shapes.Scrap(Paint.Cloth)), ("scrap-wood", Shapes.Scrap(Paint.DarkWood)) })
        {
            var part = new GameObject("aviation-" + name);
            part.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(part);
            Model(part.transform, part.transform, name, shape, material, cells);
            Debris.Kinds[name] = part;
        }

        var type = types.Get(Content.Mooring);
        type.visualPrefab = dock;
        Airship = ship;
        Plugin.L.LogInfo("Mooring and airship models are ready.");
        Plugin.Try("icons", () => Icons(dock));

    }

    static void Hide(GameObject root)
    {
        foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true)) r.enabled = false;
        foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true)) r.enabled = false;
    }

    static Material PaperMaterial(GameObject from)
    {
        var all = from.GetComponentsInChildren<MeshRenderer>(true);
        MeshRenderer best = null; int size = -1;
        foreach (var r in all)
        {
            var mesh = r.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh != null && r.sharedMaterial != null && mesh.vertexCount > size) { size = mesh.vertexCount; best = r; }
        }
        if (best == null) throw new InvalidOperationException("no material on the guard tower");
        return best.sharedMaterial;
    }

    static Transform Model(Transform parent, Transform origin, string name, Shape shape, Material material, Dictionary<Paint, Vector2> cells)
    {
        var mesh = Meshes.Create("aviation-" + name, shape.Points.Select(p => new Vector3(p.X, p.Y, p.Z)).ToArray(),
            shape.Paints.Select(p => cells[p]).ToArray(), shape.Triangles.ToArray());
        var go = new GameObject(name) { layer = origin.gameObject.layer };
        go.transform.SetParent(parent, false);
        go.transform.position = origin.position;
        go.transform.rotation = origin.rotation;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = material;
        return go.transform;
    }

    // Texture cell of every paint: the player's cell is known to the game, the others are the nearest colours.
    static Dictionary<Paint, Vector2> Cells()
    {
        var want = new Dictionary<Paint, Color>
        {
            [Paint.Cloth] = new(0.93f, 0.87f, 0.73f), [Paint.Wood] = new(0.59f, 0.38f, 0.22f), [Paint.DarkWood] = new(0.36f, 0.23f, 0.13f),
            [Paint.Stone] = new(0.6f, 0.6f, 0.6f), [Paint.Metal] = new(0.4f, 0.42f, 0.46f), [Paint.Gold] = new(0.85f, 0.66f, 0.27f),
            [Paint.Burnt] = new(0.13f, 0.12f, 0.17f),
        };
        var result = new Dictionary<Paint, Vector2>();
        foreach (var paint in want.Keys) result[paint] = new Vector2(0.0625f, 0.1875f);
        result[Paint.Team] = new Vector2(0.4375f, 0.8125f);
        try
        {
            var all = Resources.FindObjectsOfTypeAll<ColorPalette>();
            if (all.Length == 0) throw new InvalidOperationException("no palette");
            var palette = all[0];
            int w = palette.Texture.width, h = palette.Texture.height;
            var team = palette.PlayerColorPosition;
            Vector2 Middle(int x, int y) => new((x + 0.5f) / w, (y + 0.5f) / h);
            result[Paint.Team] = Middle(team.x, team.y);
            var log = $"Palette {w}x{h}, team {team.x},{team.y}";
            foreach (var (paint, c) in want)
            {
                float best = float.MaxValue; int bx = 0, by = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        if (x == team.x && y == team.y) continue;
                        var p = palette.Texture.GetPixel(x, y);
                        float d = (p.r - c.r) * (p.r - c.r) + (p.g - c.g) * (p.g - c.g) + (p.b - c.b) * (p.b - c.b);
                        if (d < best) { best = d; bx = x; by = y; }
                    }
                result[paint] = Middle(bx, by);
                log += $", {paint} {bx},{by} ({best:0.000})";
            }
            Plugin.L.LogInfo(log);
        }
        catch (Exception e) { Plugin.Report("palette", e); }
        return result;
    }

    static bool _armourDrawn;

    // The game may load its technologies after the buildings, so this waits for both.
    public static void ArmourIcon()
    {
        var tech = Content.Armour;
        var ship = Airship;
        if (_armourDrawn || tech == null || ship == null || tech.icon == null) return;
        _armourDrawn = true;
        var model = Prefabs.Copy(ship.gameObject, "aviation-armour-icon");
        foreach (var t in model.GetComponentsInChildren<Transform>(true)) if (t.name == Armour.PartName) t.gameObject.SetActive(true);
        var size = tech.icon.rect;
        IconRenderer.PlayerColours("Aviation armour", model, IconView.Building, Mathf.RoundToInt(size.width), Mathf.RoundToInt(size.height), sprites => Plugin.Try("armour icon ready", () =>
        {
            var s = sprites[Math.Min(1, sprites.Length - 1)];
            string like = tech.icon.name;
            s.name = "aviation-armour";
            TextSprites.AddLike("Aviation Armour Text", new List<TextSprites.Entry> { new(s.name, like, () => Sprites.ReadableCopy(s)) }, IconRenderer.CacheKey("Aviation armour"));
            tech.icon = s;
        }));
    }

    static void Icons(BuildingVisual dock)
    {
        var old = dock.icons;
        var size = old[0].rect;
        IconRenderer.PlayerColours("Aviation mooring", dock.gameObject, IconView.Building, Mathf.RoundToInt(size.width), Mathf.RoundToInt(size.height), sprites => Plugin.Try("icons ready", () =>
        {
            var icons = new Il2CppReferenceArray<Sprite>(old.Length);
            var texts = new List<TextSprites.Entry>();
            for (int i = 0; i < old.Length; i++)
            {
                icons[i] = old[i];
                if (i >= sprites.Length || sprites[i] == null || old[i] == null) continue;
                var s = sprites[i];
                s.name = "aviation-" + old[i].name;
                icons[i] = s;
                texts.Add(new TextSprites.Entry(s.name, old[i].name, () => Sprites.ReadableCopy(s)));
            }
            int added = TextSprites.AddLike("Aviation Text", texts, IconRenderer.CacheKey("Aviation mooring"));
            dock.icons = icons;
            Plugin.L.LogInfo($"Icons drawn: {sprites.Length}, for texts: {added}.");
        }));
    }

    public static bool IsAirship(UnityEngine.Object o) => o != null && o.name.StartsWith(ShipName, StringComparison.Ordinal);
}

// While planning, the ghost ship follows the mouse; it turns into an airship over land.
internal static class Previews
{
    static ShipVisual _ship, _air;
    public static void Reset(CombatInterface view) { _ship = view.shipPreview; _air = null; }

    // The game puts planned ships at the sea's level; an airship has to hang over the ground.
    public static void Lift(ShipVisual ship)
    {
        if (!Visuals.IsAirship(ship)) return;
        var p = ship.transform.position;
        if (p.y < 0f) ship.transform.position = new Vector3(p.x, p.y + Visuals.Hover, p.z);
    }

    public static void Show(CombatInterface view, bool air)
    {
        if (Visuals.Airship == null || _ship == null) return;
        if (air && _air == null)
        {
            _air = UnityEngine.Object.Instantiate(Visuals.Airship, _ship.transform.parent);
            _air.name = Visuals.ShipName;
            _air.gameObject.SetActive(true);
            _air.ColoredPaper.CopyFrom(_ship.ColoredPaper);
            Armour.Of(_air, view.Data.Owner);
            _air.gameObject.SetActive(false);
        }
        var wanted = air ? _air : _ship;
        var current = view.shipPreview;
        if (current.Pointer == wanted.Pointer) return;
        current.gameObject.SetActive(false);
        view.shipPreview = wanted;
    }
}

[HarmonyPatch(typeof(CombatInterface), nameof(CombatInterface.OnDataInit))]
static class PreviewHook { static void Postfix(CombatInterface __instance) => Plugin.Try("preview", () => Previews.Reset(__instance)); }

[HarmonyPatch(typeof(CombatInterface), nameof(CombatInterface.OnPlanAttack))]
static class PlanHook
{
    static void Prefix(CombatData attacker, CombatData.AttackPlan plan, CombatInterface __instance, out (bool, bool, bool, int) __state)
    {
        int shown = 0;
        Plugin.Try("plans", () => shown = __instance.shipPreviews.Count);
        __state = (Landing.Airship, Landing.Planning, Landing.Prefab, shown);
        Landing.Airship = Landing.Planning = Landing.Prefab = false;
        Plugin.Try("plan", () => Landing.Airship = Landing.Prefab = Landing.IsMooring(attacker.Owner.Island, plan.sourceDock.value));
    }
    static void Postfix(CombatInterface __instance, CombatData attacker, (bool, bool, bool, int) __state)
    {
        Plugin.Try("planned look", () => { var all = __instance.shipPreviews; for (int i = 0; i < all.Count; i++) { Previews.Lift(all[i]); if (Landing.Prefab && i == all.Count - 1 && all.Count > __state.Item4) Armour.Of(all[i], attacker.Owner); } });
        (Landing.Airship, Landing.Planning, Landing.Prefab, _) = __state;
    }
}

[HarmonyPatch(typeof(CombatInterface), nameof(CombatInterface.OnPrepareCombat))]
static class PrepareHook
{
    public static bool Active;
    static void Prefix() { Active = true; Landing.Prefab = false; }
    static void Postfix(CombatData data)
    {
        Active = false; Landing.Prefab = false;
        Plugin.Try("tower fire", () => Flak.Prepare(data));
    }
}

[HarmonyPatch(typeof(IslandGrid), nameof(IslandGrid.GetBuildingVisual))]
static class DockVisualHook
{
    static void Postfix(BuildingVisual __result)
    {
        if (!PrepareHook.Active) return;
        try { Landing.Prefab = __result != null && Visuals.IsAirship(__result.GetComponentInChildren<ShipVisual>(true)); }
        catch (Exception e) { Plugin.Report("dock look", e); }
    }
}

[HarmonyPatch(typeof(PlayerSkins), nameof(PlayerSkins.GetShipVisualPrefab))]
static class ShipPrefabHook
{
    [HarmonyPriority(Priority.Last)]
    static void Postfix(ref ShipVisual __result) { if (Landing.Prefab && Visuals.Airship != null) __result = Visuals.Airship; }
}

