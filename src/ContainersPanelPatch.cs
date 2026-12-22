using System;
using System.Linq;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using EFT.UI.Insurance;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.UI;
using Mask = UnityEngine.UI.Mask;

namespace BackpackGunSlot
{
    [HarmonyPatch(typeof(ContainersPanel), nameof(ContainersPanel.Show))]
    internal static class ContainersPanelShowPatch
    {
        [HarmonyPostfix]
        private static void Postfix(ContainersPanel __instance, ItemContext __0,
            InventoryEquipment __1, InventoryController __2, EFT.SkillManager __3,
            InsuranceCompany __4, bool __5)
        {
            try
            {
                var binding = __instance.GetComponent<BackpackSlotBinding>();
                if (binding == null) binding = __instance.gameObject.AddComponent<BackpackSlotBinding>();
                binding.Initialize(__instance, __0, __1, __2, __3, __4, __5);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Backpack slot initialization failed: " + e);
            }
        }
    }

    [HarmonyPatch(typeof(ContainersPanel), nameof(ContainersPanel.Close))]
    internal static class ContainersPanelClosePatch
    {
        // Unbind before vanilla disposes the equipment views and their contexts.
        [HarmonyPrefix]
        private static void Prefix(ContainersPanel __instance)
        {
            var binding = __instance.GetComponent<BackpackSlotBinding>();
            if (binding != null) binding.Shutdown();
            BackpackSlotBinding.RemoveOrphans(__instance);
        }
    }

    internal sealed class BackpackSlotBinding : MonoBehaviour
    {
        private const string InjectedName = "BackpackGunSlot_ONPACK";
        internal const float SlotGap = 8;
        internal const float SmgLength = .7f;
        private ContainersPanel _panel;
        private ItemContext _parentContext;
        private ItemContext _backpackContext;
        private InventoryEquipment _equipment;
        private InventoryController _controller;
        private EFT.SkillManager _skills;
        private InsuranceCompany _insurance;
        private SlotView _view;
        private RectTransform _viewHost;
        private LayoutElement _rowLayout;
        private RectTransform _clip;
        private EquipmentTab _tab;
        private int _nextTabSearch;
        private GridView[] _grids;
        private int _nextGridSearch;
        private ILayoutElement[] _rowElements;
        // GetWorldCorners only writes into an IL2CPP array, a C# one is copied in and left empty.
        private static Il2CppStructArray<Vector3> _corners;
        private static Il2CppStructArray<Vector3> Corners => _corners ??= new Il2CppStructArray<Vector3>(4);
        // Full hierarchy searches are too slow to repeat every frame.
        private const int SearchInterval = 30;
        private Slot _boundSlot;
        private bool _inRaid;
        private bool _running;
        private string _caption;
        private SlotView _backpackView;
        private CanvasGroup _fade;
        private int _hiddenPlacements;
        // Last visible grid edge, so the slot doesn't jump while the grids are hidden.
        private float _knownGridsRight = float.MinValue;
        private const int MaxHiddenPlacements = 10;
        private Canvas.WillRenderCanvases _place;

        public BackpackSlotBinding(IntPtr pointer) : base(pointer) { }

        [HideFromIl2Cpp]
        internal void Initialize(ContainersPanel panel, ItemContext context,
            InventoryEquipment equipment, InventoryController controller,
            EFT.SkillManager skills, InsuranceCompany insurance, bool inRaid)
        {
            Shutdown();
            RemoveOrphans(panel);
            _panel = panel;
            _parentContext = context;
            _equipment = equipment;
            _controller = controller;
            _skills = skills;
            _insurance = insurance;
            _inRaid = inRaid;
            _running = true;
            RefreshSafely();
        }

        private void LateUpdate()
        {
            if (_running) RefreshSafely();
        }

        // LateUpdate runs before layout, which makes the slot hop a frame on first open.
        private void OnEnable()
        {
            Unhook();
            _place = DelegateSupport.ConvertDelegate<Canvas.WillRenderCanvases>(new Action(PlaceAfterLayout));
            Canvas.add_willRenderCanvases(_place);
        }

        [HideFromIl2Cpp]
        private void Unhook()
        {
            if (_place != null) Canvas.remove_willRenderCanvases(_place);
            _place = null;
        }

        [HideFromIl2Cpp]
        private void PlaceAfterLayout()
        {
            if (!_running || _view == null || _viewHost == null || _backpackView == null) return;
            try { PlaceSlot(_backpackView); }
            catch (Exception e)
            {
                Shutdown();
                Plugin.Log.LogError("Backpack slot placement failed; reopen inventory after correcting the problem: " + e);
            }
        }

        [HideFromIl2Cpp]
        private void RefreshSafely()
        {
            try { Refresh(); }
            catch (Exception e)
            {
                Shutdown();
                Plugin.Log.LogError("Backpack slot refresh failed; reopen inventory after correcting the problem: " + e);
            }
        }

        [HideFromIl2Cpp]
        private void Refresh()
        {
            var backpackSlot = _equipment?.GetSlot(EquipmentSlot.Backpack);
            var pack = backpackSlot?.ContainedItem?.TryCast<CompoundItem>();
            var wanted = Plugin.SlotName.Value?.Trim();
            Slot slot = null;
            if (Plugin.ModEnabled.Value && !string.IsNullOrEmpty(wanted) && pack?.Slots != null)
                foreach (var candidate in pack.Slots)
                    if (candidate != null && candidate.Name == wanted) { slot = candidate; break; }
            SlotView backpackView = null;
            var map = _panel._slotViews;
            if (map != null && map.ContainsKey(EquipmentSlot.Backpack)) backpackView = map[EquipmentSlot.Backpack];
            if (backpackView == null || !backpackView.gameObject.activeInHierarchy ||
                !_controller.IsAllowedToSeeSlot(backpackSlot, EquipmentSlot.Backpack) ||
                !BackpackWeaponSlot.IsOpened(pack, _controller)) slot = null;

            if (slot == null)
            {
                ReleaseView();
                return;
            }
            if (!Interop.Same(slot, _boundSlot) || _view == null)
            {
                ReleaseView();
                // A scene-global doll can belong to another inventory, so only use this panel's.
                var tab = FindEquipmentTab();
                var gun = BackpackSlotIcon.Of(slot);
                bool holster = gun == GunClass.Pistol && tab != null && tab._holsterSlot != null;
                var template = tab == null ? null : holster ? tab._holsterSlot : tab._seconaryWeaponSlot;
                if (template == null) return;
                var packIcon = backpackView._slotPlace;
                if (packIcon == null) return;
                var sourceSize = template.Rt().rect.size;
                Vector2 size = sourceSize;
                if (!holster)
                {
                    float width = packIcon.rect.width;
                    float length = width * Mathf.Max(sourceSize.x, sourceSize.y) /
                        Mathf.Max(1, Mathf.Min(sourceSize.x, sourceSize.y));
                    size = new Vector2(width, gun == GunClass.Smg ? length * SmgLength : length);
                }
                _viewHost = new GameObject("BackpackGunSlot_Host", Il2CppType.Of<RectTransform>(),
                    Il2CppType.Of<LayoutElement>()).GetComponent<RectTransform>();
                _viewHost.SetParent(backpackView.transform, false);
                _viewHost.SetAsLastSibling();
                _viewHost.anchorMin = _viewHost.anchorMax = _viewHost.pivot = new Vector2(0, 1);
                _viewHost.sizeDelta = size;
                _viewHost.GetComponent<LayoutElement>().ignoreLayout = true;
                _fade = _viewHost.gameObject.AddComponent<CanvasGroup>();
                _fade.alpha = 0;
                _fade.blocksRaycasts = false;
                _hiddenPlacements = 0;
                _rowLayout = backpackView.gameObject.AddComponent<LayoutElement>();
                _rowLayout.layoutPriority = 2;
                var mask = backpackView.GetComponentInParent<RectMask2D>();
                if (mask != null) _clip = mask.rectTransform;
                else
                {
                    var stencil = backpackView.GetComponentInParent<Mask>();
                    _clip = stencil != null ? stencil.rectTransform : null;
                }
                _view = Instantiate(template, _viewHost, false);
                _view.gameObject.name = InjectedName;
                _view.gameObject.AddComponent<BackpackSlotMarker>().Vertical = !holster;
                _view.gameObject.AddComponent<BackpackSlotTooltip>().Bind(slot);
                // Cloned visual, not a bound ItemView, so just destroy it.
                foreach (var icon in _view.GetComponentsInChildren<ItemView>(true))
                    DestroyImmediate(icon.gameObject);
                _view.Start();
                _backpackContext = _parentContext.CreateChild(pack);
                _view.Show(slot, _backpackContext, _controller, ItemUiContext.Instance,
                    _skills, _insurance, !_inRaid);
                _view.gameObject.name = InjectedName;
                var rect = _view.Rt();
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
                rect.anchoredPosition = Vector2.zero;
                rect.localScale = Vector3.one;
                rect.localRotation = Quaternion.identity;
                rect.sizeDelta = size;
                if (!holster && _view._slotPlace != null)
                {
                    var place = _view._slotPlace;
                    place.anchorMin = Vector2.zero;
                    place.anchorMax = Vector2.one;
                    place.offsetMin = new Vector2(6, 6);
                    place.offsetMax = new Vector2(-6, -28);
                    place.localRotation = Quaternion.identity;
                    _view.ScaleItem(place.rect.size);
                }
                var layout = _view.GetComponent<LayoutElement>();
                if (layout == null) layout = _view.gameObject.AddComponent<LayoutElement>();
                layout.ignoreLayout = true;
                if (_view.SlotBackImage != null)
                {
                    var ghost = BackpackSlotIcon.For(gun);
                    if (ghost == null && template.SlotBackImage != null) ghost = template.SlotBackImage.sprite;
                    if (ghost != null) _view.SetSlotBackImage(ghost);
                    if (!holster) ConfigurePortraitBackground(_view, size);
                }
                // Different mask hierarchy: rebind or a nested canvas draws past the search clipping.
                foreach (var canvas in _view.GetComponentsInChildren<Canvas>(true))
                    canvas.overrideSorting = false;
                foreach (var graphic in _view.GetComponentsInChildren<MaskableGraphic>(true))
                {
                    graphic.maskable = true;
                    graphic.RecalculateMasking();
                    graphic.RecalculateClipping();
                }
                _boundSlot = slot;
                _caption = null;
                if (Plugin.DebugLogging.Value)
                    Plugin.Log.LogDebug("Bound backpack weapon slot on " + pack.StringTemplateId);
            }
            _backpackView = backpackView;
            if (_caption != Plugin.Caption.Value)
            {
                _caption = Plugin.Caption.Value;
                if (_view._headerText != null) _view._headerText.text = _caption;
                if (_view._slotHeader != null && _view._slotHeader._headerText != null)
                    _view._slotHeader._headerText.text = _caption;
            }
        }

        [HideFromIl2Cpp]
        private void PlaceSlot(SlotView backpackView)
        {
            var parent = _viewHost.parent.AsRect();
            var corners = Corners;
            // The holster prefab draws its header above its rect, the weapon prefab inside it.
            float headerRise = 0;
            if (_view._slotHeader != null)
            {
                _view._slotHeader.Rt().GetWorldCorners(corners);
                headerRise = parent.InverseTransformPoint(corners[1]).y - _viewHost.localPosition.y;
            }
            backpackView._slotPlace.GetWorldCorners(corners);
            Vector3 iconCorner = parent.InverseTransformPoint(corners[0]);
            var position = new Vector2(iconCorner.x, iconCorner.y - SlotGap);

            float gridsRight = float.MinValue;
            if (_grids == null || Time.frameCount >= _nextGridSearch || _grids.Any(g => g == null))
            {
                _grids = backpackView.GetComponentsInChildren<GridView>(true)
                    .Where(g => !g.transform.IsChildOf(_viewHost)).ToArray();
                _nextGridSearch = Time.frameCount + SearchInterval;
            }
            foreach (var grid in _grids)
            {
                if (!grid.gameObject.activeInHierarchy) continue;
                var gridRect = grid.Rt();
                if (gridRect.rect.width <= 0) continue;
                gridRect.GetWorldCorners(corners);
                gridsRight = Mathf.Max(gridsRight, parent.InverseTransformPoint(corners[2]).x);
            }
            if (gridsRight > float.MinValue) _knownGridsRight = gridsRight;
            else if (_knownGridsRight > float.MinValue) gridsRight = _knownGridsRight;
            // Unsearched packs have grids that were never laid out, stay hidden until searched.
            else if (_grids.Length > 0 && _fade != null && _fade.alpha < 1) return;
            if (gridsRight > float.MinValue && _clip != null)
            {
                _clip.GetWorldCorners(corners);
                float visibleRight = parent.InverseTransformPoint(corners[2]).x;
                float x = gridsRight + SlotGap;
                if (x + _viewHost.sizeDelta.x <= visibleRight)
                {
                    var header = backpackView._slotHeader != null
                        ? backpackView._slotHeader.Rt() : backpackView._slotPlace;
                    header.GetWorldCorners(corners);
                    position = new Vector2(x, parent.InverseTransformPoint(corners[1]).y);
                }
            }

            position.y -= headerRise;
            Vector3 current = _viewHost.localPosition;
            bool moved = (new Vector2(current.x, current.y) - position).sqrMagnitude > .25f;
            if (moved) _viewHost.localPosition = new Vector3(position.x, position.y, 0);
            if (_fade != null && _fade.alpha < 1)
            {
                if ((!moved && _hiddenPlacements > 0) || _hiddenPlacements >= MaxHiddenPlacements)
                {
                    _fade.alpha = 1;
                    _fade.blocksRaycasts = true;
                }
                _hiddenPlacements++;
            }

            // Our element outranks the row layout, carry its height or tall grids get squashed.
            float needed = parent.rect.yMax - (position.y - _viewHost.sizeDelta.y);
            _rowElements ??= backpackView.GetComponents<ILayoutElement>()
                .Where(e => !Interop.Same(e, _rowLayout)).ToArray();
            needed = WithLayoutHeight(needed, _rowElements);
            if (Mathf.Abs(_rowLayout.minHeight - needed) > .5f)
                _rowLayout.minHeight = needed;
        }

        internal static float WithLayoutHeight(float needed, ILayoutElement[] elements)
        {
            foreach (var element in elements)
            {
                var component = element.TryCast<Component>();
                if (component == null) continue;
                var behaviour = element.TryCast<Behaviour>();
                if (behaviour != null && !behaviour.enabled) continue;
                needed = Mathf.Max(needed, Mathf.Max(element.minHeight, element.preferredHeight));
            }
            return needed;
        }

        internal static void ConfigurePortraitBackground(SlotView view, Vector2 size)
        {
            if (view.SlotBackImage == null) return;
            var image = view.SlotBackImage;
            var rect = image.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            rect.pivot = new Vector2(.5f, .5f);
            rect.anchoredPosition = new Vector2(0, -14);
            rect.sizeDelta = new Vector2(Mathf.Max(1, size.y - 44), Mathf.Max(1, size.x - 16));
            rect.localRotation = Quaternion.Euler(0, 0, 90);
            image.preserveAspect = true;
        }

        [HideFromIl2Cpp]
        private EquipmentTab FindEquipmentTab()
        {
            if (_tab != null || Time.frameCount < _nextTabSearch) return _tab;
            _nextTabSearch = Time.frameCount + SearchInterval;
            for (var parent = _panel.transform.parent; parent != null; parent = parent.parent)
            {
                var tabs = parent.GetComponentsInChildren<EquipmentTab>(true);
                var activeTabs = tabs.Where(t => t.gameObject.activeInHierarchy).ToArray();
                if (activeTabs.Length == 1) return _tab = activeTabs[0];
                if (tabs.Length == 1) return _tab = tabs[0];
                if (tabs.Length > 1) return null;
            }
            return null;
        }

        [HideFromIl2Cpp]
        private void ReleaseView()
        {
            var view = _view;
            var context = _backpackContext;
            var host = _viewHost;
            var rowLayout = _rowLayout;
            _viewHost = null;
            _rowLayout = null;
            _fade = null;
            _backpackView = null;
            _knownGridsRight = float.MinValue;
            _clip = null;
            _grids = null;
            _rowElements = null;
            _view = null;
            _backpackContext = null;
            _boundSlot = null;
            _caption = null;
            try
            {
                if (view != null) view.Close();
            }
            finally
            {
                if (view != null)
                {
                    view.gameObject.SetActive(false);
                    view.transform.SetParent(null, false);
                    Destroy(view.gameObject);
                }
                if (host != null)
                {
                    host.gameObject.SetActive(false);
                    host.SetParent(null, false);
                    Destroy(host.gameObject);
                }
                if (rowLayout != null) Destroy(rowLayout);
                context?.Dispose();
            }
        }

        internal static void RemoveOrphans(ContainersPanel panel)
        {
            var container = panel._slotViewsContainer;
            if (container == null) return;
            // Snapshot since Close changes the hierarchy. Marker match leaves vanilla's SPEC view alone.
            var children = container.GetComponentsInChildren<BackpackSlotMarker>(true)
                .Select(m => m.transform).ToArray();
            foreach (var child in children)
            {
                var view = child.GetComponent<SlotView>();
                if (view == null) continue;
                try { view.Close(); }
                catch (Exception e) { Plugin.Log.LogError("Orphan backpack slot cleanup failed: " + e); }
                finally
                {
                    child.gameObject.SetActive(false);
                    // Detach now so a same-frame reopen can't clone it.
                    child.SetParent(null, false);
                    Destroy(child.gameObject);
                }
            }
        }

        [HideFromIl2Cpp]
        internal void Shutdown()
        {
            _running = false;
            try { ReleaseView(); }
            catch (Exception e) { Plugin.Log.LogError("Backpack slot cleanup failed: " + e); }
            _panel = null;
            _tab = null;
            _nextTabSearch = 0;
            _parentContext = null;
            _equipment = null;
            _controller = null;
            _skills = null;
            _insurance = null;
        }

        private void OnDisable()
        {
            Unhook();
            Shutdown();
        }

        private void OnDestroy()
        {
            Unhook();
            Shutdown();
        }
    }

    internal sealed class BackpackSlotMarker : MonoBehaviour
    {
        internal bool Vertical;

        public BackpackSlotMarker(IntPtr pointer) : base(pointer) { }
    }
}
