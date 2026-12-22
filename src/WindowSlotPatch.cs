using System;
using System.Linq;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.UI;

namespace BackpackGunSlot
{
    public enum LootSlotPlacement { Below, Right }

    [HarmonyPatch(typeof(GridWindow), nameof(GridWindow.Show))]
    internal static class GridWindowSlotPatch
    {
        [HarmonyPostfix]
        private static void Postfix(GridWindow __instance, CompoundItem __0, ItemController __2, ItemUiContext __3)
        {
            try
            {
                LoosePackSlot.Attach(__instance.transform, __instance._containedGrids, __instance._itemContext, __0, __2, __3,
                    __instance.UI, "BackpackGunSlot_Window", inLootPanel: false);
            }
            catch (Exception e) { Plugin.Log.LogError("Backpack window slot failed: " + e); }
        }
    }

    [HarmonyPatch(typeof(SimpleStashPanel), nameof(SimpleStashPanel.Show))]
    internal static class StashPanelSlotPatch
    {
        [HarmonyPostfix]
        private static void Postfix(SimpleStashPanel __instance, CompoundItem __0, InventoryController __1)
        {
            try
            {
                var panel = __instance._simplePanel;
                if (panel == null || __0?.TryCast<Stash>() != null) return;
                LoosePackSlot.Attach(panel._gridsContainer, panel._containedGridsView, __instance._itemContext, __0, __1,
                    ItemUiContext.Instance, __instance.UI, "BackpackGunSlot_Loot", inLootPanel: true);
            }
            catch (Exception e) { Plugin.Log.LogError("Backpack loot panel slot failed: " + e); }
        }
    }

    // Weapon slot (holster for pistols) in its own-size holder: it stretches over its rect, header above.
    internal static class LoosePackSlot
    {
        private static SlotView _specTemplate, _weaponTemplate, _holsterTemplate;

        internal static void Attach(Transform host, ContainedGridsView grids, ItemContext context, CompoundItem pack,
            ItemController controller, ItemUiContext uiContext, UIParent ui, string name, bool inLootPanel)
        {
            if (!Plugin.ModEnabled.Value || pack?.Slots == null || grids == null) return;
            var slot = pack.Slots.FirstOrDefault(BackpackWeaponSlot.Matches);
            if (slot == null) return;
            var parentSlot = pack.CurrentAddress?.Container?.TryCast<Slot>();
            if (parentSlot?.ParentItem?.TryCast<InventoryEquipment>() != null) return;

            var gun = BackpackSlotIcon.Of(slot);
            var weaponTemplate = FindWeaponTemplate(gun == GunClass.Pistol);
            // A slot that was never laid out has no size to copy.
            if (weaponTemplate != null && weaponTemplate.Rt().rect.width < 10f)
            {
                // Re-pick next time, a different tab may have been laid out by then.
                _weaponTemplate = _holsterTemplate = null;
                weaponTemplate = null;
            }
            var template = weaponTemplate != null ? weaponTemplate : FindSpecTemplate();
            if (template == null) return;
            bool right = inLootPanel && Plugin.LootSlot.Value == LootSlotPlacement.Right;
            bool upright = right && weaponTemplate != null && gun != GunClass.Pistol;
            // Loot panel layout would put the slot under a container shorter than its grids, so place by hand.
            bool stacked = !inLootPanel && host.GetComponent<VerticalLayoutGroup>() != null;

            var holder = new GameObject(name, Il2CppType.Of<RectTransform>(), Il2CppType.Of<LayoutElement>())
                .GetComponent<RectTransform>();
            holder.SetParent(host, false);
            holder.SetAsLastSibling();
            holder.anchorMin = holder.anchorMax = holder.pivot = new Vector2(0, 1);
            holder.localScale = Vector3.one;
            var layout = holder.GetComponent<LayoutElement>();
            layout.ignoreLayout = !stacked;

            var view = UnityEngine.Object.Instantiate(template, holder, false);
            view.gameObject.name = name + "_Slot";
            if (weaponTemplate != null)
            {
                // Cloned visual, not a bound ItemView.
                foreach (var icon in view.GetComponentsInChildren<ItemView>(true))
                    UnityEngine.Object.DestroyImmediate(icon.gameObject);
                view.Start();
            }
            view.gameObject.AddComponent<BackpackSlotMarker>().Vertical = upright;
            view.gameObject.AddComponent<BackpackSlotTooltip>().Bind(slot);
            view.Show(slot, context, controller, uiContext, null, null, false);
            if (view._headerText != null) view._headerText.text = Plugin.Caption.Value;
            if (view._slotHeader != null && view._slotHeader._headerText != null)
                view._slotHeader._headerText.text = Plugin.Caption.Value;
            var viewLayout = view.GetComponent<LayoutElement>();
            if (viewLayout == null) viewLayout = view.gameObject.AddComponent<LayoutElement>();
            viewLayout.ignoreLayout = true;

            var rect = view.Rt();
            rect.localScale = Vector3.one;
            rect.localRotation = Quaternion.identity;
            if (weaponTemplate != null) FitWeaponSlot(holder, view, weaponTemplate, gun, upright);
            else
            {
                holder.sizeDelta = rect.rect.size;
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
                rect.anchoredPosition = Vector2.zero;
            }

            var sync = host.gameObject.AddComponent<LooseSlotSync>();
            sync.Bind(holder, view, layout, grids, stacked, right, pack, controller,
                inLootPanel ? host.AsRect() : null);
            ui.AddDisposable((Il2CppSystem.Action)(Action)(() =>
            {
                if (sync != null)
                {
                    sync.Release();
                    UnityEngine.Object.Destroy(sync);
                }
                try
                {
                    if (view != null) view.Close();
                }
                finally
                {
                    if (holder != null)
                    {
                        holder.gameObject.SetActive(false);
                        holder.SetParent(null, false);
                        UnityEngine.Object.Destroy(holder.gameObject);
                    }
                }
            }));
            if (Plugin.DebugLogging.Value)
                Plugin.Log.LogDebug($"{name} slot on {pack.StringTemplateId}, stacked={stacked}, right={right}, upright={upright}");
        }

        // Fills the holder like the worn pack's slot, clipped by the panel's scroll mask.
        private static void FitWeaponSlot(RectTransform holder, SlotView view, SlotView template, GunClass gun, bool upright)
        {
            var size = template.Rt().rect.size;
            if (upright)
            {
                float length = Mathf.Max(size.x, size.y) * (gun == GunClass.Smg ? BackpackSlotBinding.SmgLength : 1f);
                size = new Vector2(Mathf.Min(size.x, size.y), length);
            }
            // Sized first: the upright item area stretches over the holder.
            holder.sizeDelta = size;
            var rect = view.Rt();
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = size;
            if (upright && view._slotPlace != null)
            {
                var place = view._slotPlace;
                place.anchorMin = Vector2.zero;
                place.anchorMax = Vector2.one;
                place.offsetMin = new Vector2(6, 6);
                place.offsetMax = new Vector2(-6, -28);
                place.localRotation = Quaternion.identity;
                view.ScaleItem(place.rect.size);
            }
            var ghost = BackpackSlotIcon.For(gun);
            if (ghost == null && template.SlotBackImage != null) ghost = template.SlotBackImage.sprite;
            if (view.SlotBackImage != null && ghost != null) view.SetSlotBackImage(ghost);
            if (upright) BackpackSlotBinding.ConfigurePortraitBackground(view, size);
            else if (view.SlotBackImage != null) FitLandscapeBackground(view.SlotBackImage);
            foreach (var canvas in view.GetComponentsInChildren<Canvas>(true))
                canvas.overrideSorting = false;
            foreach (var graphic in view.GetComponentsInChildren<MaskableGraphic>(true))
            {
                graphic.maskable = true;
                graphic.RecalculateMasking();
                graphic.RecalculateClipping();
            }
        }

        // The shotgun outline is wider than the cloned slot, so scale it down inside it.
        private static void FitLandscapeBackground(Image image)
        {
            var rect = image.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(.5f, .5f);
            rect.offsetMin = new Vector2(6, 6);
            rect.offsetMax = new Vector2(-6, -28);
            rect.localRotation = Quaternion.identity;
            image.preserveAspect = true;
        }

        private static SlotView FindWeaponTemplate(bool pistol)
        {
            if (_weaponTemplate == null || _holsterTemplate == null)
                foreach (var tab in Resources.FindObjectsOfTypeAll<EquipmentTab>())
                {
                    if (_weaponTemplate == null && tab._seconaryWeaponSlot != null) _weaponTemplate = tab._seconaryWeaponSlot;
                    if (_holsterTemplate == null && tab._holsterSlot != null) _holsterTemplate = tab._holsterSlot;
                }
            return pistol && _holsterTemplate != null ? _holsterTemplate : _weaponTemplate;
        }

        private static SlotView FindSpecTemplate()
        {
            if (_specTemplate != null) return _specTemplate;
            foreach (var view in Resources.FindObjectsOfTypeAll<SearchableSlotView>())
                if (view._specSlotTemplate != null && view.GetComponent<BackpackSlotMarker>() == null)
                    return _specTemplate = view._specSlotTemplate;
            return null;
        }
    }

    internal sealed class LooseSlotSync : MonoBehaviour
    {
        private RectTransform _holder;
        private SlotView _view;
        private LayoutElement _layout;
        private ContainedGridsView _grids;
        private bool _stacked, _right;
        private RectTransform _clip;
        private CompoundItem _pack;
        private ItemController _controller;
        private LayoutElement _grow;
        private ILayoutElement[] _hostElements;
        private Il2CppStructArray<Vector3> _corners;

        public LooseSlotSync(IntPtr pointer) : base(pointer) { }

        // Kept tall enough to hold the slot, or on a short screen it could sit past the scroll range.
        [HideFromIl2Cpp]
        internal void Bind(RectTransform holder, SlotView view, LayoutElement layout, ContainedGridsView grids,
            bool stacked, bool right, CompoundItem pack, ItemController controller, RectTransform grow)
        {
            _corners = new Il2CppStructArray<Vector3>(4);
            _holder = holder;
            _view = view;
            _layout = layout;
            _grids = grids;
            _stacked = stacked;
            _right = right;
            var mask = right ? transform.GetComponentInParent<RectMask2D>() : null;
            _clip = mask != null ? mask.rectTransform : null;
            _pack = pack;
            _controller = controller;
            if (grow != null)
            {
                _hostElements = grow.GetComponents<ILayoutElement>().ToArray();
                _grow = grow.gameObject.AddComponent<LayoutElement>();
                _grow.layoutPriority = 2;
            }
            LateUpdate();
        }

        [HideFromIl2Cpp]
        internal void Release()
        {
            if (_grow != null) Destroy(_grow);
            _grow = null;
        }

        private void LateUpdate()
        {
            if (_holder == null || _view == null || _grids == null) return;
            bool show = _grids.gameObject.activeSelf && BackpackWeaponSlot.IsOpened(_pack, _controller);
            if (_holder.gameObject.activeSelf != show) _holder.gameObject.SetActive(show);
            if (!show)
            {
                if (_grow != null && _grow.minHeight >= 0f) _grow.minHeight = -1f;
                return;
            }
            FitHeader();
            if (_stacked) return;

            var parent = _holder.parent.AsRect();
            GridBounds(parent, out Vector2 min, out Vector2 max);
            float gap = BackpackSlotBinding.SlotGap, width = _holder.rect.width;
            var at = new Vector2(min.x, min.y - gap);
            if (_right && FitsRight(parent, max.x + gap + width)) at = new Vector2(max.x + gap, max.y);
            Vector3 current = _holder.localPosition;
            if ((new Vector2(current.x, current.y) - at).sqrMagnitude > .25f) _holder.localPosition = new Vector3(at.x, at.y, 0);
            if (_grow == null) return;

            float needed = BackpackSlotBinding.WithLayoutHeight(parent.rect.yMax - (at.y - _holder.rect.height), _hostElements);
            if (Mathf.Abs(_grow.minHeight - needed) > .5f) _grow.minHeight = needed;
        }

        // Header draws above the slot's rect: lower the slot and grow the holder. Measured every frame.
        [HideFromIl2Cpp]
        private void FitHeader()
        {
            var rect = _view.Rt();
            // Stretched over the holder (upright), it already leaves room for its header.
            if (rect.anchorMin != rect.anchorMax) return;
            rect.GetWorldCorners(_corners);
            float top = _holder.InverseTransformPoint(_corners[1]).y, bottom = _holder.InverseTransformPoint(_corners[0]).y;
            if (_view._slotHeader != null)
            {
                _view._slotHeader.Rt().GetWorldCorners(_corners);
                top = Mathf.Max(top, _holder.InverseTransformPoint(_corners[1]).y);
            }
            if (Mathf.Abs(top) > .5f)
            {
                rect.anchoredPosition = rect.anchoredPosition - new Vector2(0, top);
                bottom -= top;
            }
            var size = new Vector2(_holder.sizeDelta.x, -bottom);
            if ((_holder.sizeDelta - size).sqrMagnitude > .25f)
            {
                _holder.sizeDelta = size;
                _layout.preferredWidth = _layout.minWidth = size.x;
                _layout.preferredHeight = _layout.minHeight = size.y;
            }
        }

        // The grids themselves: the container's own rect can be shorter than its rows of grids.
        [HideFromIl2Cpp]
        private void GridBounds(RectTransform parent, out Vector2 min, out Vector2 max)
        {
            min = new Vector2(float.MaxValue, float.MaxValue);
            max = new Vector2(float.MinValue, float.MinValue);
            if (_grids.GridViews != null)
                foreach (var grid in _grids.GridViews)
                {
                    if (grid == null || !grid.gameObject.activeInHierarchy) continue;
                    var gridRect = grid.Rt();
                    if (gridRect.rect.width <= 0) continue;
                    gridRect.GetWorldCorners(_corners);
                    min = Vector2.Min(min, Flat(parent.InverseTransformPoint(_corners[0])));
                    max = Vector2.Max(max, Flat(parent.InverseTransformPoint(_corners[2])));
                }
            if (min.x <= max.x) return;
            _grids.Rt().GetWorldCorners(_corners);
            min = Flat(parent.InverseTransformPoint(_corners[0]));
            max = Flat(parent.InverseTransformPoint(_corners[2]));
        }

        private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.y);

        // Within the panel's visible width, so a narrow screen puts the slot below instead.
        [HideFromIl2Cpp]
        private bool FitsRight(RectTransform parent, float right)
        {
            if (_clip == null) return true;
            _clip.GetWorldCorners(_corners);
            return right <= parent.InverseTransformPoint(_corners[2]).x;
        }
    }
}
