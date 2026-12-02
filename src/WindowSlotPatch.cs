using System;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace BackpackGunSlot
{
    public enum LootSlotPlacement { Below, Right }

    // A pack opened in its own window.
    [HarmonyPatch(typeof(GridWindow), nameof(GridWindow.Show))]
    internal static class GridWindowSlotPatch
    {
        [HarmonyPostfix]
        private static void Postfix(GridWindow __instance, CompoundItem __0, ItemController __2, ItemUiContext __3)
        {
            try
            {
                LoosePackSlot.Attach(__instance.transform, __instance._containedGrids, __instance._itemContext, __0, __2, __3,
                    __instance.UI.AddDisposable, "BackpackGunSlot_Window", inLootPanel: false);
            }
            catch (Exception e) { Plugin.Log.LogError("Backpack window slot failed: " + e); }
        }
    }

    // A pack lying on the ground, shown under LOOT in the inventory screen.
    [HarmonyPatch(typeof(SimpleStashPanel), nameof(SimpleStashPanel.Show))]
    internal static class StashPanelSlotPatch
    {
        [HarmonyPostfix]
        private static void Postfix(SimpleStashPanel __instance, CompoundItem __0, InventoryController __1)
        {
            try
            {
                var panel = __instance._simplePanel;
                if (panel == null || __0 is Stash) return;
                LoosePackSlot.Attach(panel._gridsContainer, panel._containedGridsView, __instance._itemContext, __0, __1,
                    ItemUiContext.Instance, __instance.UI.AddDisposable, "BackpackGunSlot_Loot", inLootPanel: true);
            }
            catch (Exception e) { Plugin.Log.LogError("Backpack loot panel slot failed: " + e); }
        }
    }

    // The ON PACK slot beside a pack that is not worn. It uses the character screen's weapon slot
    // (holster for pistols), as on a worn pack, and the small SPEC slot only if the character screen
    // has never been built. Like the worn pack's slot it sits in a holder of its own size: the weapon
    // slot stretches its item area over its whole rect, and draws its header above that rect.
    // The loot panel scrolls and has room to the right, so there the row grows to hold the slot
    // and it can stand upright beside the grids.
    internal static class LoosePackSlot
    {
        private static SlotView _specTemplate, _weaponTemplate, _holsterTemplate;

        internal static void Attach(Transform host, ContainedGridsView grids, ItemContext context, CompoundItem pack,
            ItemController controller, ItemUiContext uiContext, Action<Action> addDisposable, string name, bool inLootPanel)
        {
            if (!Plugin.ModEnabled.Value || pack?.Slots == null || grids == null) return;
            var slot = pack.Slots.FirstOrDefault(BackpackWeaponSlot.Matches);
            if (slot == null) return;
            if (pack.CurrentAddress?.Container is Slot { ParentItem: InventoryEquipment }) return;

            var gun = BackpackSlotIcon.Of(slot);
            var weaponTemplate = FindWeaponTemplate(gun == GunClass.Pistol);
            // A slot that was never laid out has no size to copy.
            if (weaponTemplate != null && ((RectTransform)weaponTemplate.transform).rect.width < 10f) weaponTemplate = null;
            var template = weaponTemplate ?? FindSpecTemplate();
            if (template == null) return;
            bool right = inLootPanel && Plugin.LootSlot.Value == LootSlotPlacement.Right;
            bool upright = right && weaponTemplate != null && gun != GunClass.Pistol;
            // In a stacking window the layout puts the slot under the grids. The loot panel's layout
            // would stack it under the grid container, whose rect can be shorter than its grids, so
            // there the slot is always placed by hand and the row grown to hold it.
            bool stacked = !inLootPanel && host.GetComponent<VerticalLayoutGroup>() != null;

            var holder = new GameObject(name, typeof(RectTransform), typeof(LayoutElement)).GetComponent<RectTransform>();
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
            view.Show(slot, context, controller, uiContext, null, null);
            if (view._headerText != null) view._headerText.text = Plugin.Caption.Value;
            if (view._slotHeader?._headerText != null) view._slotHeader._headerText.text = Plugin.Caption.Value;
            var viewLayout = view.GetComponent<LayoutElement>() ?? view.gameObject.AddComponent<LayoutElement>();
            viewLayout.ignoreLayout = true;

            var rect = (RectTransform)view.transform;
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
            sync.Bind(holder, view, layout, grids, stacked, right, pack, controller, inLootPanel ? (RectTransform)host : null);
            addDisposable(() =>
            {
                if (sync != null)
                {
                    sync.Release();
                    UnityEngine.Object.Destroy(sync);
                }
                if (view != null) view.Close();
                if (holder == null) return;
                holder.gameObject.SetActive(false);
                holder.SetParent(null, false);
                UnityEngine.Object.Destroy(holder.gameObject);
            });
            if (Plugin.DebugLogging.Value)
                Plugin.Log.LogDebug($"{name} slot on {pack.TemplateId}, stacked={stacked}, right={right}, upright={upright}");
        }

        // Sizes the weapon slot to fill the holder, as the worn pack's slot fills its host: upright
        // turned like the worn slot, the gun's silhouette while empty, clipped by the panel's scroll
        // mask like the grids beside it.
        private static void FitWeaponSlot(RectTransform holder, SlotView view, SlotView template, GunClass gun, bool upright)
        {
            var size = ((RectTransform)template.transform).rect.size;
            if (upright)
            {
                float length = Mathf.Max(size.x, size.y) * (gun == GunClass.Smg ? BackpackSlotBinding.SmgLength : 1f);
                size = new Vector2(Mathf.Min(size.x, size.y), length);
            }
            // Sized first: the upright item area stretches over the holder.
            holder.sizeDelta = size;
            var rect = (RectTransform)view.transform;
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
            var ghost = BackpackSlotIcon.For(gun) ?? template.SlotBackImage?.sprite;
            if (view.SlotBackImage != null && ghost != null) view.SetSlotBackImage(ghost);
            if (upright) BackpackSlotBinding.ConfigurePortraitBackground(view, size);
            foreach (var canvas in view.GetComponentsInChildren<Canvas>(true))
                canvas.overrideSorting = false;
            foreach (var graphic in view.GetComponentsInChildren<MaskableGraphic>(true))
            {
                graphic.maskable = true;
                graphic.RecalculateMasking();
                graphic.RecalculateClipping();
            }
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

    // Shows the loose pack's slot once the pack is open and keeps it beside the grids.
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
        private static readonly Vector3[] Corners = new Vector3[4];

        // grow: a host in a scrolling layout. It is kept tall enough to hold the slot, or on a short
        // screen the slot could sit below the end of the scroll range.
        internal void Bind(RectTransform holder, SlotView view, LayoutElement layout, ContainedGridsView grids,
            bool stacked, bool right, CompoundItem pack, ItemController controller, RectTransform grow)
        {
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
                _hostElements = grow.GetComponents<ILayoutElement>();
                _grow = grow.gameObject.AddComponent<LayoutElement>();
                _grow.layoutPriority = 2;
            }
            LateUpdate();
        }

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

            var parent = (RectTransform)_holder.parent;
            GridBounds(parent, out Vector2 min, out Vector2 max);
            // Below the grids with a gap, or upright to their right when the panel is wide enough.
            float gap = BackpackSlotBinding.SlotGap, width = _holder.rect.width;
            var at = new Vector2(min.x, min.y - gap);
            if (_right && FitsRight(parent, max.x + gap + width)) at = new Vector2(max.x + gap, max.y);
            if (((Vector2)_holder.localPosition - at).sqrMagnitude > .25f) _holder.localPosition = at;
            if (_grow == null) return;

            // From the host's top edge down to the slot's bottom, never less than the host asks for itself.
            float needed = parent.rect.yMax - (at.y - _holder.rect.height);
            foreach (var element in _hostElements)
                if (!(element is Behaviour { enabled: false }) && !(element is UnityEngine.Object o && o == null))
                    needed = Mathf.Max(needed, Mathf.Max(element.minHeight, element.preferredHeight));
            if (Mathf.Abs(_grow.minHeight - needed) > .5f) _grow.minHeight = needed;
        }

        // The slot's header draws above its rect. Lower the slot by that much inside the holder and
        // make the holder that much taller, so the header is part of what is placed and spaced.
        // Measured each frame: the header is laid out after the slot is shown.
        private void FitHeader()
        {
            var rect = (RectTransform)_view.transform;
            // Stretched over the holder (upright), it already leaves room for its header.
            if (rect.anchorMin != rect.anchorMax) return;
            rect.GetWorldCorners(Corners);
            float top = _holder.InverseTransformPoint(Corners[1]).y, bottom = _holder.InverseTransformPoint(Corners[0]).y;
            if (_view._slotHeader != null)
            {
                ((RectTransform)_view._slotHeader.transform).GetWorldCorners(Corners);
                top = Mathf.Max(top, _holder.InverseTransformPoint(Corners[1]).y);
            }
            // Holder space: its top edge is y = 0.
            if (Mathf.Abs(top) > .5f)
            {
                rect.anchoredPosition -= new Vector2(0, top);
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
        private void GridBounds(RectTransform parent, out Vector2 min, out Vector2 max)
        {
            min = new Vector2(float.MaxValue, float.MaxValue);
            max = new Vector2(float.MinValue, float.MinValue);
            if (_grids.GridViews != null)
                foreach (var grid in _grids.GridViews)
                {
                    if (grid == null || !grid.gameObject.activeInHierarchy) continue;
                    var gridRect = (RectTransform)grid.transform;
                    if (gridRect.rect.width <= 0) continue;
                    gridRect.GetWorldCorners(Corners);
                    min = Vector2.Min(min, parent.InverseTransformPoint(Corners[0]));
                    max = Vector2.Max(max, parent.InverseTransformPoint(Corners[2]));
                }
            if (min.x <= max.x) return;
            ((RectTransform)_grids.transform).GetWorldCorners(Corners);
            min = parent.InverseTransformPoint(Corners[0]);
            max = parent.InverseTransformPoint(Corners[2]);
        }

        // Within the panel's visible width, so a narrow screen puts the slot below instead.
        private bool FitsRight(RectTransform parent, float right)
        {
            if (_clip == null) return true;
            _clip.GetWorldCorners(Corners);
            return right <= parent.InverseTransformPoint(Corners[2]).x;
        }
    }
}
