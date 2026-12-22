using EFT.InventoryLogic;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using UnityEngine;

namespace BackpackGunSlot
{
    [HarmonyPatch(typeof(SlotView), nameof(SlotView.SetupItemView))]
    internal static class BackpackWeaponItemRotationPatch
    {
        [HarmonyPostfix]
        private static void Postfix(SlotView __instance)
        {
            var marker = __instance.GetComponent<BackpackSlotMarker>();
            if (marker == null || !marker.Vertical) return;
            var itemView = __instance.ItemView;
            if (itemView == null) return;
            itemView.ItemRotation = ItemRotation.Vertical;
            __instance.ScaleItem(__instance._slotPlace.rect.size);
        }
    }

    [HarmonyPatch(typeof(SlotView), nameof(SlotView.ScaleItem))]
    internal static class BackpackWeaponItemScalePatch
    {
        [HarmonyPrefix]
        private static void Prefix(SlotView __instance, ref Vector2 __0)
        {
            var marker = __instance.GetComponent<BackpackSlotMarker>();
            if (marker == null || !marker.Vertical) return;
            // UpdateScale fits the unrotated image, so transpose the bounds for a vertical icon.
            __0 = new Vector2(__0.y, __0.x);
        }
    }
}
