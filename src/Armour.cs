using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using DiceKingdoms.Interface;
using UnityEngine;

namespace Aviation;

// Steel plates on the airships of everybody who has researched them.
internal static class Armour
{
    public const string PartName = "armour";

    sealed class Suit { public Transform Plates; public Player Owner; public Island Home; public float Next; }
    static readonly Dictionary<IntPtr, Suit> Suits = new();

    static Suit For(ShipVisual ship)
    {
        if (Suits.TryGetValue(ship.Pointer, out var s) && s.Plates != null) return s;
        s = new Suit();
        foreach (var t in ship.GetComponentsInChildren<Transform>(true)) if (t.name == PartName) s.Plates = t;
        return Suits[ship.Pointer] = s;
    }

    // A ship that is on its way or only planned belongs to this player.
    public static void Of(ShipVisual ship, Player owner)
    {
        if (!Visuals.IsAirship(ship)) return;
        var s = For(ship);
        s.Owner = owner;
        s.Next = 0f;
        Dress(s);
    }

    // The one at the mooring belongs to whoever has the island.
    public static void Frame(ShipVisual ship)
    {
        if (!Suits.TryGetValue(ship.Pointer, out var s) || s.Plates == null)
        {
            if (!Visuals.IsAirship(ship)) return;
            s = For(ship);
        }
        if (Time.time < s.Next && s.Next < Time.time + 2f) return;
        s.Next = Time.time + 1f;
        if (s.Owner == null)
        {
            if (s.Home == null) s.Home = ship.GetComponentInParent<Island>();
            if (s.Home == null) return;
        }
        Dress(s);
    }

    static void Dress(Suit s)
    {
        if (s.Plates == null) return;
        bool on = Content.Plated(s.Owner ?? s.Home?.Owner);
        if (s.Plates.gameObject.activeSelf != on) s.Plates.gameObject.SetActive(on);
    }
}
