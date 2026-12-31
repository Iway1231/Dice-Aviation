using System;
using System.Collections.Generic;
using DiceKingdoms.Interface;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Unity.Mathematics;
using UnityEngine;

namespace Aviation;

// How an airship moves: straight up from the mooring, a turn onto its course, level flight, braking, a turn, a soft landing.
// Only the picture: the game decides when it leaves and arrives, the fight does not depend on it.
internal sealed class Flight
{
    public const string PropellerName = "propeller", RampName = "ramp";
    const float Climb = 4f;
    static readonly Vector3 Middle = new(-0.5f, 0, 0); // the hull's centre, seen from the ship's origin
    static readonly Dictionary<IntPtr, Flight> All = new();

    Vector3 _from, _to;                    // centre of the hull at both ends
    Quaternion _fromTurn, _course, _toTurn;
    Vector3 _rest;                         // where the ship itself hangs after landing
    bool _hovers, _started;
    float _height, _begun;                 // airships that fly together keep to different heights
    float _spin, _phase;
    ShipVisual _ship;
    Transform _propeller, _ramp;
    float[] _way;                          // the part of the way covered, by time; empty for an even flight
    float _wait, _open;                    // seconds on the ground before take-off; the ramp's angle

    public static void Begin(ShipVisual ship, Vector3 destination, Vector3 forward, bool home)
    {
        if (!All.TryGetValue(ship.Pointer, out var f) || f._propeller == null) All[ship.Pointer] = f = new Flight { _propeller = Find(ship.transform, PropellerName), _ramp = Find(ship.transform, RampName) };
        f._ship = ship;
        var t = ship.transform;
        f._fromTurn = t.rotation;
        f._toTurn = Quaternion.LookRotation(forward, Vector3.up);
        f._from = t.position + f._fromTurn * Middle;
        f._to = destination + f._toTurn * Middle;
        var way = f._to - f._from; way.y = 0;
        f._course = way.sqrMagnitude > 0.01f ? Quaternion.LookRotation(way, Vector3.up) : f._toTurn;
        f._rest = destination;
        f._hovers = !home;
        f._started = false;
        f._way = null;
        f._begun = Time.time;
        int lane = 0;
        foreach (var other in All.Values) if (other != f && Time.time - other._begun < 3f) lane++;
        f._height = Climb + lane % 3 * 3.2f;
        if (!home && ship.hideParent != null) ship.hideParent.SetActive(true); // the one before may have been shot down
        f._wait = home ? Pace.Boarding : 0f;
        if (!home) f._open = 0f;
        f._phase = way.x + way.z; // several airships do not sway in step
    }

    public enum Way { Waiting, Flying, Over }

    // The way to the enemy, and which part of it is done. The game starts a crossing a few frames after it is ordered.
    public static Way Outbound(ShipVisual ship, out float part)
    {
        part = 0f;
        var p = ship.Pointer;
        if (!All.TryGetValue(p, out var f) || !f._hovers) return Way.Over;
        if (!Raw.Bool(p, 0x90)) return f._started ? Way.Over : Way.Waiting;
        float start = Raw.Float(p, 0xa8), end = Raw.Float(p, 0xac);
        part = end > start ? Mathf.Clamp01((Time.time - start) / (end - start)) : 1f;
        return Way.Flying;
    }

    static Transform Find(Transform root, string name)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
        return null;
    }

    // Airships that stand on somebody's island now, also while the soldiers come back on board.
    public static readonly List<ShipVisual> Standing = new();
    static int _counted = -1;
    public static List<ShipVisual> OnGround()
    {
        if (_counted == Time.frameCount) return Standing;
        _counted = Time.frameCount;
        Standing.Clear();
        foreach (var f in All.Values)
        {
            if (f._ship == null || f._ship.hideParent == null || !f._ship.hideParent.activeSelf) continue;
            bool flying = Raw.Bool(f._ship.Pointer, 0x90);
            if (f._hovers ? !flying && f._started : flying && f._wait > 0f && (Time.time - Raw.Float(f._ship.Pointer, 0xa8) < f._wait || f.Low())) Standing.Add(f._ship);
        }
        return Standing;
    }

    // Just off the ground: nobody can walk below it yet.
    bool Low() => Part() < 0.5f && _ship.transform.position.y < _from.y + 1.3f;
    float Part() { float start = Raw.Float(_ship.Pointer, 0xa8), end = Raw.Float(_ship.Pointer, 0xac); return (Time.time - start - _wait) / Mathf.Max(0.1f, end - start - _wait); }

    // Straight-line way left to the landing place, seen from above.
    public static float Left(ShipVisual ship)
    {
        if (!All.TryGetValue(ship.Pointer, out var f)) return 0f;
        var d = ship.transform.TransformPoint(Middle) - f._to; d.y = 0f;
        return d.magnitude;
    }

    public const float Leaving = 0.14f, Arrival = 0.88f; // when the way over the ground starts and ends, as parts of the flight

    // Where the island begins (part of the way) and how many seconds the airship may take over it.
    static readonly Dictionary<IntPtr, (float shore, float seconds)> Shores = new();
    public static void Shore(ShipVisual ship, float shore, float seconds) => Shores[ship.Pointer] = (shore, seconds);

    // Fast over the sea, slow over the island, with soft changes: two speeds chosen so that the shore is passed in time.
    static float[] Course(float shore, float seconds, float duration)
    {
        const int n = 200;
        float knee = Mathf.Clamp(Arrival - seconds / duration, 0.34f, 0.8f);
        var sea = new float[n + 1]; var land = new float[n + 1];
        for (int i = 1; i <= n; i++)
        {
            float t = (i - 0.5f) / n, on = Smooth(t, Leaving, Leaving + 0.16f) * (1f - Smooth(t, Arrival - 0.12f, Arrival)), slow = Smooth(t, knee - 0.07f, knee + 0.07f);
            sea[i] = sea[i - 1] + on * (1f - slow) / n;
            land[i] = land[i - 1] + on * slow / n;
        }
        int k = Mathf.RoundToInt(knee * n);
        float det = sea[k] * land[n] - land[k] * sea[n];
        if (Mathf.Abs(det) < 1e-6f) return null;
        float fast = (shore * land[n] - land[k]) / det, gentle = (sea[k] - shore * sea[n]) / det;
        if (gentle <= 0f || fast <= gentle) return null; // hardly any sea on the way
        var way = new float[n + 1];
        for (int i = 0; i <= n; i++) way[i] = fast * sea[i] + gentle * land[i];
        return way;
    }

    float Along(float t)
    {
        if (_way == null || _way.Length == 0) return Travel(t, Leaving, Arrival);
        float at = Mathf.Clamp01(t) * (_way.Length - 1);
        int i = Mathf.Min((int)at, _way.Length - 2);
        return Mathf.Lerp(_way[i], _way[i + 1], at - i);
    }

    static float Smooth(float t, float from, float to)
    {
        t = Mathf.Clamp01((t - from) / (to - from));
        return t * t * t * (t * (6f * t - 15f) + 10f);
    }

    // Way covered: speed grows evenly, stays, and falls evenly (a part a of the time each).
    static float Travel(float t, float from, float to)
    {
        const float a = 0.35f;
        t = Mathf.Clamp01((t - from) / (to - from));
        float top = 1f / (1f - a);
        if (t < a) return top * t * t / (2f * a);
        if (t > 1f - a) return 1f - top * (1f - t) * (1f - t) / (2f * a);
        return top * (t - a / 2f);
    }

    public static void Frame(ShipVisual ship)
    {
        if (!All.TryGetValue(ship.Pointer, out var f)) return;
        var p = ship.Pointer;
        bool flying = Raw.Bool(p, 0x90);
        float now = Time.time + f._phase;
        bool open = !flying && f._hovers, leaves = false;
        if (flying)
        {
            f._started = true;
            float start = Raw.Float(p, 0xa8), end = Raw.Float(p, 0xac);
            float left = Time.time - start - f._wait;
            float t = Mathf.Clamp01(left / Mathf.Max(0.1f, end - start - f._wait));
            if (f._way == null)
                f._way = f._hovers && Shores.TryGetValue(p, out var s) ? Course(s.shore, s.seconds, Mathf.Max(0.1f, end - start)) ?? Array.Empty<float>() : Array.Empty<float>();
            f.Place(ship.transform, t, now); // also while waiting, or the game would already pull it along
            leaves = f._wait > 0f && left > -0.7f;
            open = f._wait > 0f ? left < -0.7f : t > 0.9f;
        }
        else if (f._hovers) ship.transform.position = f._rest + new Vector3(0, 0.02f * Mathf.Sin(now * 1.6f), 0);

        f._spin = Mathf.MoveTowards(f._spin, flying ? 900f : f._hovers ? 160f : 0f, 500f * Time.deltaTime);
        f._open = Mathf.MoveTowards(f._open, open ? 120f : 0f, 170f * Time.deltaTime);
        if (f._ramp != null) f._ramp.localRotation = Quaternion.Euler(f._open, 0, 0);
        Crew.OnBoard(ship, leaves);
        if (f._spin > 0 && f._propeller != null) f._propeller.Rotate(0, 0, f._spin * Time.deltaTime, Space.Self);
    }

    void Place(Transform ship, float t, float now)
    {
        float up = Smooth(t, 0f, 0.26f) * (1f - Smooth(t, 0.74f, 1f));
        float way = Along(t);
        // Faster means nose down, braking means nose up; seen as the change of speed.
        const float d = 0.02f;
        float push = (Along(t + d) - 2f * way + Along(t - d)) / (d * d);
        float free = Mathf.Clamp01(Mathf.Min(t, 1f - t) / 0.12f); // no swaying at the mooring and on the ground

        var turn = Quaternion.Slerp(_fromTurn, _course, Smooth(t, 0.1f, 0.34f));
        turn = Quaternion.Slerp(turn, _toTurn, Smooth(t, 0.7f, 0.92f));
        turn *= Quaternion.Euler(free * (Mathf.Clamp(push * 0.9f, -6f, 6f) + 1.2f * Mathf.Sin(now * 1.3f)), 0, free * 2.2f * Mathf.Sin(now * 0.9f));

        var middle = Vector3.Lerp(_from, _to, way);
        middle.y += up * _height + free * 0.1f * Mathf.Sin(now * 1.6f);
        ship.rotation = turn;
        ship.position = middle - turn * Middle;
    }
}

[HarmonyPatch(typeof(ShipVisual), nameof(ShipVisual.SailTo))]
static class SailToHook
{
    static void Prefix(ShipVisual __instance, ref float3 destinationPosition, float3 destinationForward, float duration)
    {
        try
        {
            if (!Visuals.IsAirship(__instance)) return;
            var dock = __instance.positionAtDock;
            var to = destinationPosition;
            bool home = (new Vector3(to.x, to.y, to.z) - new Vector3(dock.x, dock.y, dock.z)).sqrMagnitude < 0.01f;
            if (home) { if (!Flak.IsDown(__instance)) Homecoming.Expect(Time.time + duration); } else destinationPosition.y = to.y += Visuals.Hover;
            Flight.Begin(__instance, new Vector3(to.x, to.y, to.z), new Vector3(destinationForward.x, destinationForward.y, destinationForward.z), home);
        }
        catch (Exception e) { Plugin.Report("flight", e); }
    }
}

// No way around the islands: the game then takes the straight line, which Flight replaces frame by frame.
[HarmonyPatch(typeof(ShipVisual.__c__DisplayClass34_0), nameof(ShipVisual.__c__DisplayClass34_0.Method_Internal_Void_Il2CppStructArray_1_float3_0))]
static class SailPathHook
{
    static void Prefix(ShipVisual.__c__DisplayClass34_0 __instance, ref Il2CppStructArray<float3> __0)
    {
        try { if (Visuals.IsAirship(__instance.__4__this)) __0 = null; } catch (Exception e) { Plugin.Report("flight path", e); }
    }
}

[HarmonyPatch(typeof(ShipVisual), nameof(ShipVisual.Update))]
static class ShipUpdateHook
{
    static void Postfix(ShipVisual __instance)
    {
        try { Armour.Frame(__instance); Flight.Frame(__instance); } catch (Exception e) { Plugin.Report("flight frame", e); }
    }
}
