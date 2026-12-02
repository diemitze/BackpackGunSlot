using System.Collections.Generic;
using Diz.Binding;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace BackpackGunSlot.GunOnPack
{
    // Every body (players, bots, menu previews) and every dropped pack is tracked from creation to disposal.

    [HarmonyPatch(typeof(PlayerBody), nameof(PlayerBody.Init), new[] {
        typeof(BodyCustomization), typeof(InventoryEquipment), typeof(BindableState<Item>), typeof(int),
        typeof(EPlayerSide), typeof(string), typeof(Dictionary<EquipmentSlot, Transform>), typeof(bool) })]
    internal static class BodyInitPatch
    {
        [HarmonyPostfix]
        private static void Postfix(PlayerBody __instance, bool isYourPlayer) =>
            Feature.Manager?.Track(__instance, isYourPlayer);
    }

    [HarmonyPatch(typeof(PlayerBody), nameof(PlayerBody.Dispose))]
    internal static class BodyDisposePatch
    {
        [HarmonyPrefix]
        private static void Prefix(PlayerBody __instance) => Feature.Manager?.Forget(__instance);
    }

    [HarmonyPatch(typeof(LootItem), nameof(LootItem.Init))]
    internal static class LootInitPatch
    {
        [HarmonyPostfix]
        private static void Postfix(LootItem __instance) => Feature.Manager?.Track(__instance);
    }

    [HarmonyPatch(typeof(LootItem), nameof(LootItem.Kill))]
    internal static class LootKillPatch
    {
        [HarmonyPrefix]
        private static void Prefix(LootItem __instance) => Feature.Manager?.Forget(__instance);
    }
}
