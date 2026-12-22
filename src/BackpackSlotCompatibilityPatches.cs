using System;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;

namespace BackpackGunSlot
{
    // The window parses the slot id as an EquipmentSlot, so lend it a parsable one for the call.
    // The enum only drives window layout and dog tags. The real Slot keeps the pack's filters.
    [HarmonyPatch(typeof(EquipItemWindow), nameof(EquipItemWindow.Show))]
    internal static class BackpackEquipWindowPatch
    {
        [HarmonyPrefix]
        private static void Prefix(Slot __0, out string __state)
        {
            __state = null;
            // Matches also caches Slot.Name from the real id before it is swapped.
            if (!BackpackWeaponSlot.Matches(__0)) return;
            __state = __0.ID;
            __0._ID_k__BackingField = nameof(EquipmentSlot.FirstPrimaryWeapon);
        }

        [HarmonyFinalizer]
        private static void Finalizer(Slot __0, string __state)
        {
            if (__state != null) __0._ID_k__BackingField = __state;
        }
    }

    // Keeps the gun off the pack's own model. AttachMods is async but takes its container list
    // before the first await, so the filtered list only has to be handed out until it returns.
    [HarmonyPatch(typeof(ObjectsFactory), nameof(ObjectsFactory.AttachMods))]
    internal static class BackpackAttachmentContainersPatch
    {
        internal static IntPtr Attaching;

        [HarmonyPrefix]
        private static void Prefix(ContainerCollection __0)
        {
            var slots = __0?.TryCast<CompoundItem>()?.Slots;
            Attaching = slots != null && slots.Any(BackpackWeaponSlot.Matches) ? __0.Pointer : IntPtr.Zero;
        }

        [HarmonyFinalizer]
        private static void Finalizer() => Attaching = IntPtr.Zero;
    }

    [HarmonyPatch(typeof(CompoundItem), nameof(CompoundItem.Containers), MethodType.Getter)]
    internal static class BackpackContainersPatch
    {
        [HarmonyPostfix]
        private static void Postfix(CompoundItem __instance,
            ref Il2CppSystem.Collections.Generic.IEnumerable<IContainer> __result)
        {
            if (__instance.Pointer != BackpackAttachmentContainersPatch.Attaching) return;
            var kept = new Il2CppSystem.Collections.Generic.List<IContainer>();
            foreach (var slot in __instance.Slots)
                if (!BackpackWeaponSlot.Matches(slot)) kept.Add(slot.Cast<IContainer>());
            foreach (var grid in __instance.Grids) kept.Add(grid.Cast<IContainer>());
            __result = kept.Cast<Il2CppSystem.Collections.Generic.IEnumerable<IContainer>>();
        }
    }
}
