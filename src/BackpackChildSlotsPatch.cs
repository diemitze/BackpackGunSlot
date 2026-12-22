using System;
using System.Linq;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace BackpackGunSlot
{
    internal static class BackpackWeaponSlot
    {
        internal static bool Matches(Slot slot) => slot != null &&
            slot.Name == Plugin.SlotName.Value?.Trim();

        internal static bool IsGunPack(CompoundItem item) => item?.Slots != null &&
            item.Slots.Any(Matches) && item.Slots.All(Matches);

        // Like SearchableView: contents show once opened. Slots aren't searched, so the gun shows at once.
        internal static bool IsOpened(Item pack, ItemController viewer)
        {
            var searchable = pack?.TryCast<SearchableItem>();
            var search = viewer?.SearchController?.TryCast<EFT.IPlayerSearchController>();
            return searchable == null || search == null || search.IsSearched(searchable);
        }
    }

    [HarmonyPatch(typeof(SearchableSlotView), nameof(SearchableSlotView.CreateSlots))]
    internal static class BackpackSpecialSlotsPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(SearchableSlotView __instance, Item __0)
        {
            if (__instance._specSlotHeader != null)
                __instance._specSlotHeader.gameObject.SetActive(true);
            var pack = __0?.TryCast<CompoundItem>();
            // The equipped pack draws this slot with the ON BACK prefab, so skip vanilla's SPEC slot.
            if (!BackpackWeaponSlot.IsGunPack(pack)) return true;
            if (__instance._specSlotsPanel != null)
                __instance._specSlotsPanel.gameObject.SetActive(false);
            if (__instance._specSlotHeader != null)
                __instance._specSlotHeader.gameObject.SetActive(false);
            return false;
        }

        [HarmonyPostfix]
        private static void Postfix(SearchableSlotView __instance, Item __0)
        {
            var pack = __0?.TryCast<CompoundItem>();
            if (pack?.Slots == null || !pack.Slots.Any(BackpackWeaponSlot.Matches) ||
                __instance._specSlotsPanel == null) return;
            foreach (var view in __instance._specSlotsPanel.GetComponentsInChildren<SlotView>(true))
            {
                if (!BackpackWeaponSlot.Matches(view.Slot) ||
                    view.GetComponent<BackpackSlotMarker>() != null) continue;
                // Keep the object for vanilla's registered disposal callback.
                view.Close();
                view.gameObject.SetActive(false);
            }
        }
    }

    [HarmonyPatch(typeof(ContainedGridsView), nameof(ContainedGridsView.Show), new[]
    {
        typeof(CompoundItem), typeof(ItemContext), typeof(Il2CppReferenceArray<GridView>),
        typeof(Il2CppReferenceArray<SlotView>), typeof(ItemController), typeof(FilterPanel),
        typeof(ItemUiContext), typeof(bool)
    })]
    internal static class LayoutPresetSlotsPatch
    {
        // Terraframe ships a preset slot view bound to nothing, ours would pair with it and throw.
        [HarmonyPrefix]
        private static void Prefix(ref Il2CppReferenceArray<SlotView> __3)
        {
            if (__3 != null && __3.Any(v => v == null))
                __3 = new Il2CppReferenceArray<SlotView>(__3.Where(v => v != null).ToArray());
        }
    }

    [HarmonyPatch(typeof(ItemSpecificationPanel), nameof(ItemSpecificationPanel.CreateModSlots))]
    internal static class BackpackInspectionSlotsPatch
    {
        internal static IntPtr Listing;

        [HarmonyPrefix]
        private static bool Prefix(ItemSpecificationPanel __instance, CompoundItem __0)
        {
            Listing = IntPtr.Zero;
            if (!BackpackWeaponSlot.IsGunPack(__0)) return true;
            // The empty custom slot renders as a white tile, so only show the panel with a gun in it.
            bool hasGun = __0.Slots.Any(s => s.ContainedItem != null);
            __instance._modsPanel.gameObject.SetActive(hasGun);
            if (hasGun) Listing = __0.Pointer;
            return hasGun;
        }

        [HarmonyFinalizer]
        private static void Finalizer() => Listing = IntPtr.Zero;

        [HarmonyPostfix]
        private static void Postfix(ItemSpecificationPanel __instance, CompoundItem __0)
        {
            if (!BackpackWeaponSlot.IsGunPack(__0) || __instance._modsContainer == null) return;
            foreach (var view in __instance._modsContainer.GetComponentsInChildren<ModSlotView>(true))
                if (BackpackWeaponSlot.Matches(view.Slot) && view._slotName != null)
                    view._slotName.text = Plugin.Caption.Value;
        }
    }

    // AllSlots recurses into the mounted gun's parts, list only the pack's own slot.
    [HarmonyPatch(typeof(CompoundItem), nameof(CompoundItem.AllSlots), MethodType.Getter)]
    internal static class BackpackListedSlotsPatch
    {
        [HarmonyPostfix]
        private static void Postfix(CompoundItem __instance, ref Il2CppSystem.Collections.Generic.IEnumerable<Slot> __result)
        {
            if (__instance.Pointer != BackpackInspectionSlotsPatch.Listing) return;
            var own = new Il2CppSystem.Collections.Generic.List<Slot>();
            foreach (var slot in __instance.Slots) own.Add(slot);
            __result = own.Cast<Il2CppSystem.Collections.Generic.IEnumerable<Slot>>();
        }
    }
}
