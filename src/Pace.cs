using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using DiceKingdoms.Interface;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace Aviation;

// The game gives every crossing 5 seconds and then starts the fight. An airship needs longer, so where one lands
// the crossing, the wait and the fight's clock are all moved by the same time. Everybody has the same list of
// landings, so the move is the same on every computer.
internal static class Pace
{
    public const float Extra = 2.5f, Return = 1.4f, Boarding = 2.6f; // seconds for the soldiers to come back on board
    static readonly HashSet<IntPtr> Slow = new();

    public static void Set(CombatData data, Il2CppReferenceArray<Deployment> deployments)
    {
        Slow.Remove(data.Pointer);
        var defender = data.Island.Owner;
        for (int i = 0; i < deployments.Length; i++)
        {
            var owner = deployments[i].Owner;
            if (owner == null || owner.Pointer == defender.Pointer || !Landing.IsMooring(owner.Island, deployments[i].SourceBuilding.value)) continue;
            Slow.Add(data.Pointer);
            return;
        }
    }

    public static float For(CombatData data) => data != null && Slow.Contains(data.Pointer) ? Extra : 0f;
}

[HarmonyPatch(typeof(CombatData), nameof(CombatData.DoPrepareCombat))]
static class PaceHook
{
    static void Prefix(CombatData __instance, Il2CppReferenceArray<Deployment> __0) => Plugin.Try("pace", () => Pace.Set(__instance, __0));
}

[HarmonyPatch(typeof(CombatInterface), nameof(CombatInterface.OnPrepareCombat))]
static class CrossingHook { static void Prefix(CombatData data, ref float delay) => delay += Pace.For(data); }

[HarmonyPatch(typeof(CombatData.__c__DisplayClass30_0.ObjectCompilerGeneratedNPrivateSealedIEnumerator1ObjectIEnumeratorIDisposableInObObObUnique),
    nameof(CombatData.__c__DisplayClass30_0.ObjectCompilerGeneratedNPrivateSealedIEnumerator1ObjectIEnumeratorIDisposableInObObObUnique.MoveNext))]
static class WaitHook
{
    static void Prefix(CombatData.__c__DisplayClass30_0.ObjectCompilerGeneratedNPrivateSealedIEnumerator1ObjectIEnumeratorIDisposableInObObObUnique __instance)
    {
        if (__instance.__1__state == 0) __instance.__4__this.delay += Pace.For(__instance.__4__this.__4__this);
    }
}

[HarmonyPatch(typeof(CombatData.__c__DisplayClass30_0), nameof(CombatData.__c__DisplayClass30_0._DoPrepareCombat_b__3))]
static class ClockHook
{
    static void Postfix(CombatData.__c__DisplayClass30_0 __instance, ref float __result) => __result -= Pace.For(__instance.__4__this);
}

[HarmonyPatch(typeof(ShipVisual), nameof(ShipVisual.SailBack))]
static class ReturnHook
{
    static void Prefix(ShipVisual __instance, ref float duration) { if (Visuals.IsAirship(__instance)) duration = Flak.IsDown(__instance) ? 0.5f : duration * Pace.Return + Pace.Boarding; }
}
