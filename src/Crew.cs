using System;
using System.Collections.Generic;
using DiceKingdoms.Interface;
using HarmonyLib;
using UnityEngine;

namespace Aviation;

// How the soldiers of an airship are shown. In the fight they start on the tiles under the ship and gather there again
// at the end; shown as is, they would stand inside the gondola. So whoever is under the ship is shown on its deck, and the
// way between deck and ground is only over the ramp and around the gondola. The fight itself is not touched.
internal static class Crew
{
    const float Speed = 3.6f, Gap = 0.12f;
    // Seen from the ship: +Z is the bow with the ramp, the gondola is one tile wide around x = -0.5.
    static readonly Vector3 Door = new(-0.5f, 0.15f, 0.92f);
    static readonly Vector3 Foot = new(-0.5f, 0f, 1.75f);
    static readonly Vector3[] Corners = { new(-1.45f, 0, 1.6f), new(0.45f, 0, 1.6f), new(-1.45f, 0, -1.75f), new(0.45f, 0, -1.75f) };

    enum Zone { Deck, Down, Up, Ground, Free }

    sealed class Soldier
    {
        public ShipVisual Ship; public UnitVisual Unit;
        public Vector3 At;      // where he is shown, seen from the ship; heights: deck 0.15, ground 0
        public Vector3 Seat; public Zone Zone; public float Start; public bool Fresh, Home; public int Frame;
    }
    static readonly Dictionary<IntPtr, Soldier> Men = new();
    static readonly List<IntPtr> Finished = new();

    // Places on the deck, two files of four, more men between them.
    static Vector3 Place(int n)
    {
        int row = n % 8 / 2;
        return n % 16 < 8 ? new Vector3(n % 2 == 0 ? -0.74f : -0.26f, 0.15f, 0.66f - row * 0.48f) : new Vector3(-0.5f, 0.15f, 0.42f - n % 8 % 4 * 0.42f);
    }

    // The game places the crew for the deck of its own ships, which is longer.
    public static void Seat(ShipVisual ship)
    {
        var crew = ship.unitVisuals;
        for (int i = 0; i < crew.Count; i++) if (crew[i] != null) crew[i].transform.position = ship.transform.TransformPoint(Place(i));
    }

    public static void Leaves(ShipVisual ship, UnitVisual unit)
    {
        int n = 0;
        foreach (var m in Men.Values) if (m.Ship.Pointer == ship.Pointer && !m.Home) n++;
        var at = Place(n); // not where the game has him now: that is a place for its own ships, beside the gondola or below it
        Men[unit.Pointer] = new Soldier { Ship = ship, Unit = unit, At = at, Seat = at, Zone = Zone.Deck, Start = Time.time + n * Gap, Fresh = true };
    }

    // Figures are used again by the game: one that starts anew is no longer the soldier we know.
    public static void Renewed(UnitVisual unit)
    {
        Gone.Remove(unit.Pointer);
        Guests.Remove(unit.Pointer);
        if (!Men.TryGetValue(unit.Pointer, out var m)) return;
        if (m.Fresh) m.Fresh = false; else Men.Remove(unit.Pointer);
    }

    // The fight is over: everybody who is alive goes home.
    public static void Boards(ShipVisual ship, UnitVisual unit)
    {
        int n = 0;
        foreach (var o in Men.Values) if (o.Ship.Pointer == ship.Pointer && o.Home) n++;
        if (!Men.TryGetValue(unit.Pointer, out var m) || m.Ship.Pointer != ship.Pointer)
        {
            var at = ship.transform.InverseTransformPoint(unit.transform.position); at.y = 0f;
            Men[unit.Pointer] = m = new Soldier { Ship = ship, Unit = unit, At = at, Zone = Zone.Ground };
        }
        m.Home = true; m.Seat = Place(n); m.Start = 0f;
        if (m.Zone == Zone.Free) m.Zone = Zone.Ground;
    }

    // Shot down during the flight: he has fallen already and must not be seen falling again at the landing place.
    static readonly HashSet<IntPtr> Gone = new();
    public static void Vanish(UnitVisual unit)
    {
        if (unit == null) return;
        Men.Remove(unit.Pointer);
        Guests.Remove(unit.Pointer);
        Gone.Add(unit.Pointer);
        unit.transform.position = new Vector3(0, -60f, 0);
    }
    public static bool FallsUnseen(UnitVisual unit) => Gone.Remove(unit.Pointer);

    // After the game has placed the soldier for this frame.
    public static void InFight(UnitVisual unit)
    {
        Men.TryGetValue(unit.Pointer, out var m);
        if (m == null || m.Zone == Zone.Free) KeepOut(unit, m?.Ship);
        if (m == null || m.Home) return;
        if (m.Ship == null) { Men.Remove(unit.Pointer); return; }
        var real = m.Ship.transform.InverseTransformPoint(unit.transform.position); real.y = 0f;
        bool under = real.x > -1.24f && real.x < 0.24f && real.z > -1.24f && real.z < 1.24f; // the next free tile's middle is at 0.25
        if (m.Zone == Zone.Free)
        {
            m.At = real;
            if (!under) return;
            m.At = Beside(real, real);
            m.Zone = Zone.Ground;
        }
        Move(m, under, real);
        if (m.Zone != Zone.Free) Show(m);
        if (m.Zone == Zone.Ground) KeepOut(unit, m.Ship); // another airship may stand in his way
    }

    // Everybody else, defenders and the crews of other airships: the ground under an airship is free ground for the game, so
    // they are shown beside the gondola instead of inside it, and walk around it.
    sealed class Guest { public ShipVisual Ship; public Vector3 At; }
    static readonly Dictionary<IntPtr, Guest> Guests = new();

    static void KeepOut(UnitVisual unit, ShipVisual own)
    {
        var ships = Flight.OnGround();
        if (ships.Count == 0) { if (Guests.Count > 0) Guests.Clear(); return; }
        var place = unit.transform.position;
        if (!Guests.TryGetValue(unit.Pointer, out var g))
        {
            foreach (var ship in ships)
            {
                if (own != null && own.Pointer == ship.Pointer) continue;
                var p = ship.transform.InverseTransformPoint(place); p.y = 0f;
                if (!Inside(p)) continue;
                Guests[unit.Pointer] = g = new Guest { Ship = ship, At = Beside(p, p) };
                break;
            }
            if (g == null) return;
        }
        if (g.Ship == null || !ships.Exists(s => s.Pointer == g.Ship.Pointer)) { Guests.Remove(unit.Pointer); return; }
        var real = g.Ship.transform.InverseTransformPoint(place); real.y = 0f;
        bool inside = Inside(real);
        var goal = inside ? Beside(real, g.At) : real;
        float step = Mathf.Max(Speed, (goal - g.At).magnitude * 4f) * Time.deltaTime;
        g.At = Vector3.MoveTowards(g.At, Around(g.At, goal, 2, out _), step);
        if (!inside && (g.At - goal).sqrMagnitude < 1e-4f) { Guests.Remove(unit.Pointer); return; }
        var shown = g.Ship.transform.TransformPoint(g.At);
        unit.transform.position = new Vector3(shown.x, place.y, shown.z);
    }

    static bool Inside(Vector3 p) => p.x > -1.2f && p.x < 0.2f && p.z > -1.25f && p.z < 1.25f;

    // The nearest place next to the gondola; one that is near where he is shown already is preferred.
    static Vector3 Beside(Vector3 p, Vector3 shown)
    {
        var left = new Vector3(-1.32f, 0f, p.z); var right = new Vector3(0.32f, 0f, p.z); var stern = new Vector3(p.x, 0f, -1.42f);
        float Cost(Vector3 q) => (q - p).magnitude + 0.6f * (q - shown).magnitude;
        var best = Cost(left) < Cost(right) ? left : right;
        return Cost(stern) < Cost(best) ? stern : best;
    }

    // On the way home the game no longer moves them; this runs with the ship.
    public static void OnBoard(ShipVisual ship, bool leaves)
    {
        if (Men.Count == 0) return;
        Finished.Clear();
        foreach (var (key, m) in Men)
        {
            if (!m.Home || m.Ship.Pointer != ship.Pointer) continue;
            if (m.Unit == null) { Finished.Add(key); continue; }
            Move(m, true, m.At);
            if (leaves || m.Zone == Zone.Deck && (m.At - m.Seat).sqrMagnitude < 1e-4f)
            {
                m.At = m.Seat;
                Show(m);
                m.Unit.transform.rotation = ship.transform.rotation;
                m.Unit.animator.SetBool(UnitVisual.animatorMove, false);
                Finished.Add(key);
            }
            else
            {
                Show(m);
                if (m.Zone == Zone.Ground) KeepOut(m.Unit, m.Ship);
            }
        }
        foreach (var key in Finished) Men.Remove(key);
    }

    static void Move(Soldier m, bool aboard, Vector3 real)
    {
        if (m.Frame == Time.frameCount) return;
        m.Frame = Time.frameCount;
        var before = m.At;
        float step = Speed * Time.deltaTime;
        if (Time.time >= m.Start)
            switch (m.Zone)
            {
                case Zone.Deck:
                    if (Go(m, aboard ? m.Seat : Door, step) && !aboard) m.Zone = Zone.Down;
                    break;
                case Zone.Down:
                    if (Go(m, Foot, step)) m.Zone = Zone.Ground;
                    break;
                case Zone.Up:
                    if (Go(m, Door, step)) m.Zone = Zone.Deck;
                    break;
                case Zone.Ground:
                    var goal = aboard ? Foot : real;
                    if (!aboard) step = Mathf.Max(step, (goal - m.At).magnitude * 3f * Time.deltaTime); // he is ahead of his picture
                    var next = Around(m.At, goal, 2, out _);
                    if (Go(m, next, step) && next == goal) m.Zone = aboard ? Zone.Up : Zone.Free;
                    break;
            }
        var d = m.At - before; d.y = 0f;
        bool walks = d.sqrMagnitude > 1e-7f;
        if (walks) m.Unit.transform.rotation = m.Ship.transform.rotation * Quaternion.LookRotation(d, Vector3.up);
        if (m.Zone != Zone.Free) m.Unit.animator.SetBool(UnitVisual.animatorMove, walks);
    }

    static bool Go(Soldier m, Vector3 to, float step)
    {
        m.At = Vector3.MoveTowards(m.At, to, step);
        return (m.At - to).sqrMagnitude < 1e-5f;
    }

    static void Show(Soldier m)
    {
        var p = m.Ship.transform.TransformPoint(m.At);
        if (m.Zone == Zone.Ground) p.y = 0f;
        else if (m.Zone is Zone.Down or Zone.Up) // the foot of the ramp is on the ground, whatever the ship's height
        {
            float top = m.Ship.transform.TransformPoint(Door).y;
            p.y = Mathf.Lerp(top, 0f, Mathf.InverseLerp(1.05f, Foot.z, m.At.z));
        }
        m.Unit.transform.position = p;
    }

    // Shortest way that does not cross the gondola: straight, or by one or two of its corners.
    static Vector3 Around(Vector3 from, Vector3 to, int corners, out float length)
    {
        length = Vector3.Distance(from, to);
        if (corners == 0 && Crosses(from, to)) { length = float.MaxValue; return to; }
        if (!Crosses(from, to)) return to;
        var best = to; float shortest = float.MaxValue;
        foreach (var corner in Corners)
        {
            if ((corner - from).sqrMagnitude < 1e-4f || Crosses(from, corner)) continue;
            Around(corner, to, corners - 1, out float rest);
            if (rest == float.MaxValue) continue;
            rest += Vector3.Distance(from, corner);
            if (rest < shortest) { shortest = rest; best = corner; }
        }
        if (shortest < float.MaxValue) length = shortest;
        return best;
    }

    static bool Crosses(Vector3 a, Vector3 b)
    {
        float lo = 0f, hi = 1f;
        return Cut(a.x, b.x, -1.15f, 0.15f, ref lo, ref hi) && Cut(a.z, b.z, -1.15f, 1.15f, ref lo, ref hi) && hi > lo + 1e-4f;
    }

    static bool Cut(float a, float b, float min, float max, ref float lo, ref float hi)
    {
        float d = b - a;
        if (Mathf.Abs(d) < 1e-6f) return a > min && a < max;
        float t0 = (min - a) / d, t1 = (max - a) / d;
        if (t0 > t1) (t0, t1) = (t1, t0);
        lo = Mathf.Max(lo, t0); hi = Mathf.Min(hi, t1);
        return hi > lo;
    }
}

[HarmonyPatch(typeof(ShipVisual), nameof(ShipVisual.RemoveClosestUnitVisual))]
static class LeaveShipHook
{
    static void Postfix(ShipVisual __instance, UnitVisual __result)
    {
        try { if (__result != null && Visuals.IsAirship(__instance)) Crew.Leaves(__instance, __result); } catch (Exception e) { Plugin.Report("soldiers leave", e); }
    }
}

[HarmonyPatch(typeof(ShipVisual), nameof(ShipVisual.AddUnitVisual), typeof(UnitVisual))]
static class BoardShipHook
{
    static void Postfix(ShipVisual __instance, UnitVisual __0)
    {
        try { if (__0 != null && Visuals.IsAirship(__instance)) Crew.Boards(__instance, __0); } catch (Exception e) { Plugin.Report("soldiers board", e); }
    }
}

[HarmonyPatch(typeof(UnitVisual), nameof(UnitVisual.Update))]
static class UnitStepHook
{
    static void Postfix(UnitVisual __instance)
    {
        try { Crew.InFight(__instance); } catch (Exception e) { Plugin.Report("soldiers walk", e); }
    }
}

[HarmonyPatch(typeof(ShipVisual), nameof(ShipVisual.AddUnitVisual), typeof(Unity.Mathematics.int2), typeof(UnitVisual))]
static class SeatHook
{
    static void Postfix(ShipVisual __instance)
    {
        try { if (Visuals.IsAirship(__instance)) Crew.Seat(__instance); } catch (Exception e) { Plugin.Report("soldiers' places", e); }
    }
}

[HarmonyPatch(typeof(UnitVisual), nameof(UnitVisual.Init))]
static class RenewHook
{
    static void Prefix(UnitVisual __instance)
    {
        try { Crew.Renewed(__instance); } catch (Exception e) { Plugin.Report("soldiers", e); }
    }
}

[HarmonyPatch(typeof(UnitVisual), nameof(UnitVisual.OnDie))]
static class FallHook
{
    static bool Prefix(UnitVisual __instance)
    {
        try { return !Crew.FallsUnseen(__instance); } catch (Exception e) { Plugin.Report("fall", e); return true; }
    }
}
