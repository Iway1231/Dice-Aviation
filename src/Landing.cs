using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using DiceKingdoms.Interface;
using System.Runtime.InteropServices;
using BepInEx.Unity.IL2CPP.Hook;
using HarmonyLib;
using Il2CppInterop.Common;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Unity.Mathematics;

namespace Aviation;

internal static unsafe class Landing
{
    // The game uses the same code for planning, for the host's decision and for pictures; these say what it works on now.
    public static bool Airship, Host, Planning, Prefab;

    public static bool IsMooring(Island island, int building)
    {
        if (island == null || island.grid == null) return false;
        foreach (var b in island.grid.Buildings)
            if (b.id.value == building) return b.type != null && b.type.name == Content.Mooring;
        return false;
    }

    // 2 grass, 3 sand, 5 meteorite, 6 pier
    public static bool Passable(int ground) => ground is 2 or 3 or 5 or 6;

    static readonly (int x, int y)[] Cells = { (0, 0), (-1, 0), (0, 1), (-1, 1), (0, -1), (-1, -1) };
    static int2[] _x, _y; // the four rotations, asked from the game once

    static void Rotations()
    {
        if (_x != null) return;
        var x = new int2[4]; _y = new int2[4];
        for (int o = 0; o < 4; o++)
        {
            var t = At(default, o);
            x[o] = t.TransformVector(new int2 { x = 1, y = 0 });
            _y[o] = t.TransformVector(new int2 { x = 0, y = 1 });
        }
        _x = x;
    }

    static GridTransform At(int2 position, int orientation) => new()
    {
        position = position,
        orientation = new GridTransform.Orientation((GridTransform.Orientation.Value)orientation),
    };

    public static bool Find(Island island, IntPtr occupied, IntPtr components, int2 wanted, int2 target, bool search, out GridTransform result)
    {
        Rotations();
        var grid = island.grid.Pointer;
        var ground = new Layer(Raw.Ptr(grid, 0x138), 4);
        var buildings = new Layer(Raw.Ptr(grid, 0x108), 8);
        var ships = new Layer(occupied, 1);
        var parts = new Layer(components, 8);
        long part = parts.Long(target.x, target.y), home = buildings.Long(target.x, target.y);

        var nature = new Layer(Raw.Ptr(grid, 0x128), 8); // a flag, then the kind
        bool clear = true; // asks for open ground, not only for a place without buildings

        bool Free(int x, int y) => ground.Has(x, y) && Passable(ground.Int(x, y)) && !buildings.Bool(x, y) && !ships.Bool(x, y) && !(clear && Blocked(x, y));
        bool Blocked(int x, int y)
        {
            if (ground.Int(x, y) == 5) return true; // the meteorite itself
            if (!nature.Bool(x, y)) return false;
            return (NatureTile)(int)(nature.Long(x, y) >> 32) is NatureTile.TREE or NatureTile.ROCK or NatureTile.SCORCHED_EARTH or NatureTile.LAVA;
        }
        bool Touches(int x, int y) => (home & 0xff) != 0 && buildings.Has(x, y) && buildings.Long(x, y) == home;
        bool Reaches(int x, int y) => parts.Long(x, y) == part || Touches(x + 1, y) || Touches(x - 1, y) || Touches(x, y + 1) || Touches(x, y - 1);
        // An airship takes 2 by 3 tiles, and all of them have to be free.
        int Best(int px, int py, int needed, out int orientation)
        {
            int best = 0; orientation = 0;
            if (!Free(px, py)) return 0;
            for (int o = 0; o < 4; o++)
            {
                int free = 0; bool reach = false;
                for (int c = 0; c < Cells.Length; c++)
                {
                    var (cx, cy) = Cells[c];
                    int x = px + cx * _x[o].x + cy * _y[o].x, y = py + cx * _x[o].y + cy * _y[o].y;
                    if (Free(x, y)) { free++; if (c < 2) reach |= Reaches(x, y); }
                    else if (c < 2) { reach = false; free = 0; break; }
                }
                if (!reach || free < needed) continue;
                int score = free * 4; // room for the soldiers first, then room in front of the ramp
                for (int cx = -1; cx <= 0; cx++) if (Free(px + cx * _x[o].x + 2 * _y[o].x, py + cx * _x[o].y + 2 * _y[o].y)) score++;
                if (score > best) { best = score; orientation = o; }
            }
            return best;
        }

        result = At(wanted, 0);
        if (Best(wanted.x, wanted.y, Cells.Length, out int turn) > 0) { result = At(wanted, turn); return true; }
        if (!search) return false;
        // The host has to land what was planned, also when another airship has taken the place meanwhile:
        // the nearest free 2 by 3, and only if the island has none, a place among trees and rocks, then a tighter one.
        int nearest = int.MaxValue;
        foreach (var (needed, open) in new[] { (Cells.Length, true), (Cells.Length, false), (2, false) })
        {
            clear = open;
            for (int y = 0; y < ground.H; y++)
                for (int x = 0; x < ground.W; x++)
                {
                    int dx = x - wanted.x, dy = y - wanted.y, d = dx * dx + dy * dy;
                    if (d < nearest && Best(x, y, needed, out turn) > 0) { nearest = d; result = At(new int2 { x = x, y = y }, turn); }
                }
            if (nearest != int.MaxValue) break;
        }
        return nearest != int.MaxValue;
    }

    // Picks the ship or the airship by the tile under the mouse: the game always sends the last free dock.
    public static void Choose(CombatInterface view)
    {
        Airship = false; Planning = false;
        var data = view.Data;
        var owner = data?.Owner;
        var docks = data?.AvailableDocks;
        if (owner == null || docks == null || docks.Count == 0) return;
        int air = -1, sea = -1;
        for (int i = 0; i < docks.Count; i++) if (IsMooring(owner.Island, docks[i].value)) air = i; else sea = i;
        if (air < 0) { Previews.Show(view, false); return; }

        bool land = false;
        var pointer = view.tilePointer.Pointer;
        if (Raw.Bool(pointer, 0x90) && Raw.Ptr(pointer, 0x98) != IntPtr.Zero)
        {
            var grid = Raw.Ptr(Raw.Ptr(pointer, 0x98), GridOffset(owner.Island));
            int x = Raw.Int(pointer, 0xa0), y = Raw.Int(pointer, 0xa4);
            int ground = new Layer(Raw.Ptr(grid, 0x138), 4).Int(x, y);
            land = Passable(ground) && ground != 3;
        }
        Airship = land || sea < 0;
        int chosen = Airship ? air : sea, last = docks.Count - 1;
        if (chosen != last) { var id = docks[chosen]; docks[chosen] = docks[last]; docks[last] = id; }
        Planning = true;
        Previews.Show(view, Airship);
    }

    static int _gridOffset;
    static int GridOffset(Island island)
    {
        if (_gridOffset != 0) return _gridOffset;
        var grid = island.grid.Pointer;
        for (int at = 0x10; at < 0x200; at += 8) if (Raw.Ptr(island.Pointer, at) == grid) return _gridOffset = at;
        throw new InvalidOperationException("grid field not found");
    }

    // Leaves only the cells that soldiers can really stand on.
    public static void Trim(Deployment deployment, Island island)
    {
        var grid = island.grid.Pointer;
        var ground = new Layer(Raw.Ptr(grid, 0x138), 4);
        var buildings = new Layer(Raw.Ptr(grid, 0x108), 8);
        var keep = new List<int2>();
        var deploy = deployment.Deploy;
        for (int i = 0; i < deploy.Length; i++)
        {
            int x = deploy[i].x >> 1, y = deploy[i].y >> 1;
            if (ground.Has(x, y) && Passable(ground.Int(x, y)) && !buildings.Bool(x, y)) keep.Add(deploy[i]);
        }
        if (keep.Count == 0) { Plugin.L.LogWarning("An airship has no free cell to land on."); return; }
        var cells = new Il2CppStructArray<int2>(keep.ToArray());
        deployment._Deploy_k__BackingField = cells;
        // Walkable stays whole: the game works out the ship's position from it. Counter narrows it for the fight only.
        deployment._Exit_k__BackingField = cells;
    }
}

[HarmonyPatch(typeof(GroundTileExtension), nameof(GroundTileExtension.IsWaterOrSand))]
static class GroundHook
{
    // Answers instead of the game and never calls the original: that function is so short that its own jump for water
    // lands in the bytes a hook overwrites, and calling it through any hook crashes the game.
    static bool Prefix(GroundTile groundTile, ref bool __result)
    {
        int ground = (int)groundTile;
        __result = ground is 0 or 1 or 3 || Landing.Planning && Landing.Airship && Landing.Passable(ground); // water, rock, sand
        return false;
    }
}

[HarmonyPatch(typeof(CombatPhase), nameof(CombatPhase.ComputeShore))]
static class ShoreHook
{
    static void Postfix(Island island, Il2CppSystem.Collections.Generic.List<int2> shores) => Plugin.Try("shore", () =>
    {
        var grid = island.grid.Pointer;
        var ground = new Layer(Raw.Ptr(grid, 0x138), 4);
        var buildings = new Layer(Raw.Ptr(grid, 0x108), 8);
        var known = new HashSet<(int, int)>();
        for (int i = 0; i < shores.Count; i++) known.Add((shores[i].x, shores[i].y));
        for (int y = 0; y < ground.H; y++)
            for (int x = 0; x < ground.W; x++)
                if (Landing.Passable(ground.Int(x, y)) && !buildings.Bool(x, y) && known.Add((x, y))) shores.Add(new int2 { x = x, y = y });
    });
}

// Where a ship or an airship may land. The game asks this for every shore tile while the mouse moves, so it is hooked
// at the native level, without Harmony's objects for every call. Ships go straight to the game's own code.
internal static unsafe class Debark
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate GridTransform* Native(GridTransform* result, IntPtr island, IntPtr occupied, IntPtr components, int2 ship, int2 target, byte* valid, IntPtr method);

    static Native _original, _mine;
    static INativeDetour _detour;

    public static void Install()
    {
        var method = AccessTools.Method(typeof(Deployment.Ship), nameof(Deployment.Ship.BestDebarkTransform));
        var field = Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(method);
        var info = (IntPtr)field.GetValue(null);
        _mine = Hook;
        _detour = INativeDetour.CreateAndApply(*(IntPtr*)info, _mine, out _original);
    }

    static GridTransform* Hook(GridTransform* result, IntPtr island, IntPtr occupied, IntPtr components, int2 ship, int2 target, byte* valid, IntPtr method)
    {
        try
        {
            if (Landing.Airship && island != IntPtr.Zero)
            {
                bool found = Landing.Find(new Island(island), occupied, components, ship, target, Landing.Host, out var where);
                if (found || !Landing.Host)
                {
                    *result = where;
                    *valid = found ? (byte)1 : (byte)0;
                    return result;
                }
            }
        }
        catch (Exception e) { Plugin.Report("landing place", e); }
        return _original(result, island, occupied, components, ship, target, valid, method);
    }
}

[HarmonyPatch(typeof(Deployment), nameof(Deployment.AttackDeployment))]
static class DeploymentHook
{
    static void Prefix(Player owner, Building.Id sourceDock)
    {
        Landing.Airship = false; Landing.Host = true; Landing.Planning = false;
        Plugin.Try("deployment start", () => Landing.Airship = Landing.IsMooring(owner.Island, sourceDock.value));
    }
    static void Postfix(Deployment __result, Island island)
    {
        if (Landing.Airship && __result != null) Plugin.Try("deployment", () => Landing.Trim(__result, island));
        Landing.Airship = Landing.Host = false;
    }
}

[HarmonyPatch(typeof(CombatInterface), nameof(CombatInterface.UpdatePlanning))]
static class PlanningHook
{
    static void Prefix(CombatInterface __instance) => Plugin.Try("planning", () => Landing.Choose(__instance));
    static void Postfix(CombatInterface __instance)
    {
        Landing.Airship = Landing.Planning = false;
        Plugin.Try("preview height", () => Previews.Lift(__instance.shipPreview));
    }
}

[HarmonyPatch(typeof(CombatInterface), nameof(CombatInterface.InputSelect))]
static class SelectHook
{
    static void Prefix(CombatInterface __instance)
    {
        if (__instance.isActiveAndEnabled) Plugin.Try("select", () => Landing.Choose(__instance));
    }
    static void Postfix() => Landing.Airship = Landing.Planning = false;
}
