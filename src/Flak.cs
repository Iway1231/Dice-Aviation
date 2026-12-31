using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using DiceKingdoms.Interface;
using Unity.Mathematics;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Aviation;

// The shots at an airship in flight, as seen: arrows from the towers, soldiers falling from the deck, and the airship
// blowing up when its health is gone. What happens has been decided by Counter; here it only happens at the right moment.
internal static class Flak
{
    const float ArrowTime = 0.55f;

    sealed class Shot
    {
        public Vector3 From, Last; public float Remain, Launch = -1f; public Transform Arrow;
    }

    sealed class Target
    {
        public ShipVisual Ship; public IntPtr Deployment; public int Troops, Health, Full, Keep, Taken; public bool Falls;
        public float Until, Next, Smoke; public readonly List<Shot> Shots = new();
    }

    static readonly List<Target> Targets = new();
    static readonly Dictionary<IntPtr, int> Fallen = new();
    static readonly Dictionary<IntPtr, float> Downed = new(); // by ship, until when

    public static bool IsDown(ShipVisual ship) => Downed.TryGetValue(ship.Pointer, out float until) && Time.time < until;

    public static void Prepare(CombatData data)
    {
        var island = data.Island;
        var all = new List<Deployment>();
        for (int i = 0; i < data.Deployments.Count; i++) all.Add(data.Deployments[i]);
        foreach (var r in Counter.Plan(island, all))
        {
            var d = r.Deployment;
            Fallen.Remove(d.Pointer);
            var ship = d.ShipVisual;
            if (ship == null || !Visuals.IsAirship(ship)) continue;
            Downed.Remove(ship.Pointer);
            Armour.Of(ship, d.Owner);
            Flight.Shore(ship, r.Shore / (float)r.Length, Pace.Over(r.Inland));
            var target = new Target { Ship = ship, Deployment = d.Pointer, Troops = r.Troops, Falls = r.Down, Health = r.Health, Full = r.Health, Keep = r.Troops - r.Most, Until = Time.time + 40f };
            foreach (var g in r.Hits)
                target.Shots.Add(new Shot { Remain = g.Remain / 16f, From = island.grid.transform.TransformPoint(new Vector3(g.X / 16f, Mathf.Max(1f, g.Height), g.Y / 16f)) });
            if (target.Shots.Count > 0) Targets.Add(target);
        }
    }

    // One soldier of this landing has been seen falling.
    public static bool Took(IntPtr deployment)
    {
        if (!Fallen.TryGetValue(deployment, out int n) || n == 0) return false;
        Fallen[deployment] = n - 1;
        return true;
    }

    public static void Frame()
    {
        Debris.Frame();
        for (int i = Targets.Count - 1; i >= 0; i--)
        {
            var t = Targets[i];
            float part = 0f;
            var way = t.Ship == null || Time.time > t.Until ? Flight.Way.Over : Flight.Outbound(t.Ship, out part);
            if (way == Flight.Way.Waiting) continue;
            if (way == Flight.Way.Over) { End(i); continue; }
            Fly(t, part);
            if (t.Falls && (t.Health <= 0 || part > 0.96f)) { Explode(t); End(i); }
        }
    }

    static void Fly(Target t, float part)
    {
        var ship = t.Ship.transform;
        var aim = ship.TransformPoint(new Vector3(-0.5f, 0.6f, 0.2f));
        float left = Flight.Left(t.Ship);
        for (int i = 0; i < t.Shots.Count; i++) // in the order of the flight
        {
            var s = t.Shots[i];
            if (s.Launch < 0f)
            {
                bool near = left <= s.Remain && part > 0.12f;
                if (Time.time < t.Next || !near && part < 0.78f || part > 0.92f) break;
                t.Next = Time.time + (part < 0.78f ? 0.11f : 0.03f); // the last arrows are off before it touches the ground
                s.Launch = Time.time;
                s.Last = s.From;
                if (Visuals.Arrow != null)
                {
                    var go = UnityEngine.Object.Instantiate(Visuals.Arrow);
                    go.transform.position = s.From;
                    go.SetActive(true);
                    s.Arrow = go.transform;
                }
            }
            float f = (Time.time - s.Launch) / ArrowTime;
            if (f >= 1f)
            {
                if (s.Arrow != null) UnityEngine.Object.Destroy(s.Arrow.gameObject);
                t.Shots.RemoveAt(i--);
                t.Health -= Counter.Damage;
                if (++t.Taken % Counter.HitsPerSoldier == 0 && t.Ship.unitVisuals.Count > t.Keep) Drop(t, aim - s.From);
                Debris.Puff("fire", aim, 0.35f, 0.25f);
                continue;
            }
            if (s.Arrow == null) continue;
            var at = Vector3.Lerp(s.From, aim, f) + Vector3.up * (4f * f * (1f - f));
            var ahead = at - s.Last;
            s.Arrow.position = at;
            s.Arrow.rotation = Quaternion.LookRotation(ahead.sqrMagnitude > 1e-6f ? ahead : aim - s.From, Vector3.up);
            s.Last = at;
        }
        if (t.Health <= t.Full / 2 && Time.time > t.Smoke) // badly hit: it trails smoke
        {
            t.Smoke = Time.time + 0.12f;
            Debris.Puff("smoke", ship.TransformPoint(new Vector3(-0.5f + Random.Range(-0.3f, 0.3f), 1.9f, -1.1f)), Random.Range(0.3f, 0.5f), 0.9f);
        }
    }

    static void Drop(Target t, Vector3 push)
    {
        var crew = t.Ship.unitVisuals;
        if (crew == null || crew.Count == 0) return;
        int last = crew.Count - 1;
        var man = crew[last];
        crew.RemoveAt(last);
        Fallen.TryGetValue(t.Deployment, out int n);
        Fallen[t.Deployment] = n + 1;
        if (man == null) return;
        push.y = 0f;
        push = push.normalized * 0.4f;
        man.OnDie(new float3 { x = push.x, y = 0.3f, z = push.z });
        man.gameObject.SetActive(false);
    }

    static void Explode(Target t)
    {
        var ship = t.Ship.transform;
        var middle = ship.TransformPoint(new Vector3(-0.5f, 1.6f, 0f));
        while (t.Ship.unitVisuals.Count > 0) Drop(t, new Vector3(Random.Range(-1f, 1f), 0f, Random.Range(-1f, 1f)));
        Fallen[t.Deployment] = t.Troops;
        Downed[t.Ship.Pointer] = Time.time + 90f;
        Debris.Blast(t.Ship, middle, ship.rotation);
        if (t.Ship.hideParent != null) t.Ship.hideParent.SetActive(false);
    }

    static void End(int i)
    {
        int late = 0;
        foreach (var s in Targets[i].Shots) if (s.Launch < 0f) late++;
        if (late > 0 && !Targets[i].Falls) Plugin.L.LogInfo($"{late} arrows did not leave in time.");
        foreach (var s in Targets[i].Shots) if (s.Arrow != null) UnityEngine.Object.Destroy(s.Arrow.gameObject);
        Targets.RemoveAt(i);
    }
}

// Pieces, fire and smoke, moved by hand; low-poly like everything in the game.
internal static class Debris
{
    public static readonly Dictionary<string, GameObject> Kinds = new();

    sealed class Piece { public Transform Body; public Vector3 Speed, Turn; public float Born, Life, Size; public bool Falls; }
    static readonly List<Piece> Pieces = new();

    static Piece Make(string kind, Vector3 at, Material look)
    {
        if (Pieces.Count > 160 || !Kinds.TryGetValue(kind, out var model) || model == null) return null;
        var go = UnityEngine.Object.Instantiate(model);
        go.transform.position = at;
        go.transform.rotation = Random.rotation;
        go.SetActive(true);
        if (look != null) go.GetComponentInChildren<MeshRenderer>(true).sharedMaterial = look;
        var piece = new Piece { Body = go.transform, Born = Time.time };
        Pieces.Add(piece);
        return piece;
    }

    public static void Puff(string kind, Vector3 at, float size, float life)
    {
        var p = Make(kind, at, null);
        if (p == null) return;
        p.Size = size; p.Life = life; p.Speed = new Vector3(Random.Range(-0.2f, 0.2f), 0.5f, Random.Range(-0.2f, 0.2f));
        p.Body.localScale = Vector3.one * 0.05f;
    }

    public static void Blast(ShipVisual ship, Vector3 at, Quaternion heading)
    {
        // The hull's own material carries the player's colour.
        Material look = null;
        foreach (var r in ship.GetComponentsInChildren<MeshRenderer>(true)) if (r.enabled && r.name == "airship") look = r.sharedMaterial;
        for (int i = 0; i < 26; i++)
        {
            var kind = i < 9 ? "fire" : i < 15 ? "flame" : "smoke";
            var p = Make(kind, at + heading * new Vector3(Random.Range(-0.5f, 0.5f), Random.Range(-0.4f, 0.4f), Random.Range(-1.3f, 1.3f)), null);
            if (p == null) break;
            p.Speed = Random.onUnitSphere * Random.Range(0.8f, 2.2f) + Vector3.up * 0.6f;
            p.Size = Random.Range(0.7f, 1.5f); p.Life = kind == "smoke" ? Random.Range(1.2f, 2.2f) : Random.Range(0.5f, 0.9f);
            p.Body.localScale = Vector3.one * 0.1f;
        }
        for (int i = 0; i < 34; i++)
        {
            var p = Make(i % 4 == 0 ? "scrap-wood" : i % 2 == 0 ? "scrap-team" : "scrap-cloth", at + heading * new Vector3(Random.Range(-0.6f, 0.6f), Random.Range(-0.5f, 0.6f), Random.Range(-1.4f, 1.4f)), look);
            if (p == null) break;
            p.Speed = Random.onUnitSphere * Random.Range(1.5f, 4f) + Vector3.up * 2f;
            p.Turn = Random.onUnitSphere * 400f; p.Life = 4f; p.Falls = true; p.Size = Random.Range(0.8f, 1.8f);
            p.Body.localScale = Vector3.one * p.Size;
        }
        var wreck = Make("wreck", at + Vector3.down * 1.4f, null);
        if (wreck == null) return;
        wreck.Body.rotation = heading; wreck.Size = 1f; wreck.Falls = true; wreck.Life = 5f; wreck.Speed = heading * new Vector3(0f, 0.5f, 1.2f); wreck.Turn = new Vector3(35f, 10f, 25f);
    }

    public static void Frame()
    {
        float dt = Time.deltaTime;
        for (int i = Pieces.Count - 1; i >= 0; i--)
        {
            var p = Pieces[i];
            float age = (Time.time - p.Born) / Mathf.Max(0.01f, p.Life);
            if (p.Body == null) { Pieces.RemoveAt(i); continue; }
            if (age >= 1f || p.Falls && p.Body.position.y < -1.2f) { UnityEngine.Object.Destroy(p.Body.gameObject); Pieces.RemoveAt(i); continue; }
            if (p.Falls)
            {
                p.Speed += Vector3.down * 7f * dt;
                p.Body.Rotate(p.Turn * dt, Space.World);
            }
            else
            {
                p.Speed *= Mathf.Exp(-1.8f * dt);
                p.Body.localScale = Vector3.one * (p.Size * Mathf.Sin(Mathf.PI * Mathf.Sqrt(age))); // swells fast, fades slowly
            }
            p.Body.position += p.Speed * dt;
        }
    }
}
