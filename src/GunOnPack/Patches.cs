using Diz.Binding;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace BackpackGunSlot.GunOnPack
{
    // Tracks every body (players, bots, menu previews) and dropped pack from creation to disposal.

    [HarmonyPatch(typeof(PlayerBody), nameof(PlayerBody.Init), new[] {
        typeof(BodyCustomization), typeof(InventoryEquipment), typeof(BindableState<Item>), typeof(int),
        typeof(EPlayerSide), typeof(string), typeof(Il2CppSystem.Collections.Generic.Dictionary<EquipmentSlot, Transform>), typeof(bool) })]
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

    [HarmonyPatch(typeof(LootItem), nameof(LootItem.Init), new[] {
        typeof(Item), typeof(string), typeof(GameWorld), typeof(bool), typeof(Il2CppReferenceArray<MongoID>), typeof(string), typeof(bool) })]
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
