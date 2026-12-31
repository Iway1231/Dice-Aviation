using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using HarmonyLib;
using UnityEngine;

namespace Aviation;

// The turn goes on only after the airships are back at their moorings. The game ends the fight when the computer of every
// player has reported that it is over, so each one simply reports later, when its own picture of the flight has finished.
internal static class Homecoming
{
    const float Limit = 25f, Rest = 0.5f; // never holds a turn longer than this; a short look at the moored ship

    sealed class Report { public CombatData.__c__DisplayClass30_0 Fight; public float Since; }
    static readonly List<Report> Waiting = new();
    static float _home; // when the last airship arrives
    static bool _send;

    public static void Expect(float arrival) => _home = Mathf.Max(_home, arrival);

    // False: not yet.
    public static bool MayReport(CombatData.__c__DisplayClass30_0 fight)
    {
        if (_send || Pace.For(fight.__4__this) <= 0f) return true;
        foreach (var w in Waiting) if (w.Fight.Pointer == fight.Pointer) return false;
        Waiting.Add(new Report { Fight = fight, Since = Time.time });
        return false;
    }

    public static void Frame()
    {
        for (int i = Waiting.Count - 1; i >= 0; i--)
        {
            var w = Waiting[i];
            float waited = Time.time - w.Since;
            if (waited < Rest || Time.time < _home + Rest && waited < Limit) continue;
            Waiting.RemoveAt(i);
            if (w.Fight.__4__this == null || Player.LocalPlayer == null) continue; // the match was left
            _send = true;
            try { w.Fight.Method_Internal_Void_PDM_0(); }
            finally { _send = false; }
            Plugin.L.LogInfo($"Airship is back, the turn goes on after {waited:0.0} s.");
        }
    }
}

public sealed class Clock : MonoBehaviour
{
    public Clock(IntPtr pointer) : base(pointer) { }
    void Update()
    {
        try { Homecoming.Frame(); } catch (Exception e) { Plugin.Report("return of the airship", e); }
        try { Visuals.ArmourIcon(); } catch (Exception e) { Plugin.Report("armour icon", e); }
        try { Flak.Frame(); } catch (Exception e) { Plugin.Report("arrows", e); }
        try { Updater.Frame(); } catch (Exception e) { Plugin.Report("update message", e); }
    }
}

[HarmonyPatch(typeof(CombatData.__c__DisplayClass30_0), nameof(CombatData.__c__DisplayClass30_0.Method_Internal_Void_PDM_0))]
static class ReportHook
{
    static bool Prefix(CombatData.__c__DisplayClass30_0 __instance)
    {
        try { return Homecoming.MayReport(__instance); } catch (Exception e) { Plugin.Report("end of the fight", e); return true; }
    }
}
