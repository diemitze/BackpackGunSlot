using System;
using System.Collections.Generic;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.AssetsManager;
using EFT.CameraControl;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppSystem.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using Tasks = Il2CppSystem.Threading.Tasks;

namespace BackpackGunSlot.GunOnPack
{
    // Own root, not a bag child (pooled loot takes children along). Tied to the bag at two points.
    internal abstract class Mount
    {
        internal static Vector3? Eye;

        private const float RendererCheckEvery = 2f;
        private const float DistanceSlack = 1.05f;

        internal bool PlacementDirty;
        internal float NextPoll;

        private Item _gun, _failedGun;
        private Il2CppSystem.Action _unsubscribe;
        private Tasks.Task _bundles;
        private Tasks.Task<GameObject> _creating;
        private string _building;
        // Guns still being built for a mount that moved on, pooled when they arrive.
        private static readonly List<Tasks.Task<GameObject>> Abandoned = new List<Tasks.Task<GameObject>>();
        private bool _changed, _loading;
        private float _retryAt;
        private string _state = "new";

        private GameObject _model, _pivot;
        private WeaponPrefab _weapon;
        // Pooled guns keep whatever layer we gave them, so the next user (weapon modding screen) must get them back.
        private KeyValuePair<Transform, int>[] _layers;
        private Renderer[] _renderers = Array.Empty<Renderer>();
        // Stay off when shown, or they flash white (muzzle flashes, light beams).
        private bool[] _offByModel = Array.Empty<bool>();
        // Parts the model was built from, minus magazine cartridges.
        private string _builtFrom;
        private ShadowCastingMode[] _shadowModes = Array.Empty<ShadowCastingMode>();
        private Renderer _mainRenderer;
        private readonly List<Behaviour> _quieted = new List<Behaviour>();

        private Renderer _packRenderer;
        private Mesh _packMesh;
        private float _nextRendererCheck;
        private PackFrame _frame;
        private Vector3[] _packPoints;
        private object _top, _bottom;
        private Vector3 _restTop, _restBottom;
        private bool _placed, _onGround;

        private bool _hidden, _tooFar, _shadowsOff, _posed;
        private float _distance = -1f;

        protected float Lean;

        protected string Source = "";

        internal abstract Il2CppObjectBase Owner { get; }
        internal abstract bool Alive { get; }
        internal bool HasGun => _gun != null || _failedGun != null;

        protected abstract CompoundItem Pack { get; }
        protected abstract bool Wanted { get; }
        protected virtual bool HideGun => false;
        protected virtual bool CanStand => false;

        protected virtual bool Rebound => false;

        protected abstract Renderer FindPackRenderer();

        // Points are null if the mesh cannot be read; waiting while it is read back from the GPU.
        protected abstract bool Measure(Renderer renderer, out PackFrame frame, out Box box, out Vector3[] points, out bool waiting);

        protected abstract object Attach(Vector3 meshPoint);

        protected abstract bool Pose(object attachment, out Matrix4x4 meshToWorld);

        internal static Slot GunSlot(CompoundItem pack)
        {
            string name = Feature.SlotName;
            foreach (var slot in pack.Slots)
                if (slot.Name == name) return slot;
            return null;
        }

        public override string ToString() => $"{GetType().Name} {Pack?.TemplateId}";

        internal string Describe() =>
            $"{this} gun {(_gun ?? _failedGun)?.TemplateId}: {_state}, placed {_placed}, hidden {_hidden}, model {_model != null}, " +
            $"pivot {(_pivot == null ? "none" : _pivot.activeInHierarchy ? "at " + _pivot.transform.position : "inactive")}, " +
            (_distance >= 0f ? $"distance {_distance:0.0} m (eye {Eye}), " : "") +
            $"pack renderer {(_packRenderer == null ? "none" : $"enabled {_packRenderer.enabled}, forced off {_packRenderer.forceRenderingOff}, active {_packRenderer.gameObject.activeInHierarchy}")}";

        protected void State(string state)
        {
            if (state == _state) return;
            _state = state;
            if (Feature.Debugging)
                Plugin.Log.LogInfo($"{this} gun {_gun?.TemplateId}: {state}");
        }

        // Gives up on this gun only; the next one gets a fresh try.
        internal void Fail(Exception e)
        {
            Plugin.Log.LogError($"Could not show {_gun?.TemplateId} on {this}: {e}");
            var gun = _gun;
            try { Clear(); }
            catch (Exception x) { Plugin.Log.LogError($"Cleanup failed too: {x}"); }
            _failedGun = gun;
        }

        // ---- polled a few times a second ----

        internal void Poll()
        {
            var pack = Feature.Enabled.Value && Wanted ? Pack : null;
            Item gun = pack == null ? null : GunSlot(pack)?.ContainedItem?.TryCast<Weapon>();
            if (_failedGun != null)
            {
                if (Interop.Same(gun, _failedGun)) return;
                _failedGun = null;
            }
            if (!Interop.Same(gun, _gun))
            {
                if (gun == null) State(pack == null ? "gone: no pack" : "gone: slot empty");
                Clear();
                _gun = gun;
                if (gun != null) _unsubscribe = gun.ChildrenChanged.Subscribe((Il2CppSystem.Action<Item>)(Action<Item>)(_ => _changed = true));
                _changed = gun != null;
            }
            if (_gun == null) return;

            if (_changed && !_loading && Time.unscaledTime >= _retryAt)
            {
                _changed = false;
                // A bot topping up the magazine also changes children; rebuilding then gave an untextured model.
                if (_model == null || Build(_gun) != _builtFrom) Load(_gun);
            }
            if (_model == null)
            {
                if (!_loading && !_changed) Reload("model lost, reloading");
                return;
            }
            if (_pivot == null || !_model.transform.IsChildOf(_pivot.transform))
            {
                Reload("model was taken by something else, reloading");
                return;
            }
            if (!_placed || PlacementDirty || _packRenderer == null || Rebound || (CanStand && Standing() != _onGround) || PackReplaced())
                Place();
            if (_placed) UpdateDistance();
        }

        private void Reload(string why)
        {
            State(why);
            ReleaseModel(returnToPool: false);
            _changed = true;
            _retryAt = Time.unscaledTime + 1f;
        }

        // A bot's pack model is rebuilt when its inventory changes (looting); don't wait for the next check.
        private bool PackReplaced()
        {
            float now = Time.unscaledTime;
            if (now < _nextRendererCheck && !(_hidden && !_tooFar && !HideGun)) return false;
            _nextRendererCheck = now + RendererCheckEvery;
            return FindPackRenderer() != _packRenderer || RendererMesh(_packRenderer) != _packMesh;
        }

        private static Mesh RendererMesh(Renderer r)
        {
            var skinned = r.TryCast<SkinnedMeshRenderer>();
            if (skinned != null) return skinned.sharedMesh;
            var filter = r.GetComponent<MeshFilter>();
            return filter != null ? filter.sharedMesh : null;
        }

        private bool Standing() => Pose(_top, out var m) && m.MultiplyVector(_frame.Up).normalized.y > 0.7f;

        // ---- loading the gun's model ----

        private static string Build(Item gun)
        {
            var parts = new System.Text.StringBuilder();
            // Cartridges are the only things in stack slots, and they are leaves.
            foreach (var part in gun.GetAllItems().Each())
                if (part.CurrentAddress?.Container?.TryCast<StackSlot>() == null)
                    parts.Append(part.Id).Append(';');
            return parts.ToString();
        }

        // Polled rather than awaited: a continuation could resume off the main thread.
        private void Load(Item gun)
        {
            _building = Build(gun);
            _loading = true;
            State("loading");
            _bundles = EasyAssetsExtensions.WaitForAllBundlesJob(gun.GetAllBundleTokens(),
                (Il2CppSystem.Action)(Action)(() => { }), CancellationToken.None, null);
        }

        private void PumpLoad()
        {
            if (!_loading) return;
            if (_bundles != null)
            {
                if (!_bundles.IsCompleted) return;
                ThrowIfFailed(_bundles);
                _bundles = null;
                if (Singleton<ObjectsFactory>.Instantiated)
                    _creating = Singleton<ObjectsFactory>.Instance.CreateItemAsync(
                        _gun, ECameraType.Default, null, false, JobYieldPriority.General, CancellationToken.None);
                if (_creating == null) NoModel();
                return;
            }
            if (_creating == null || !_creating.IsCompleted) return;
            var task = _creating;
            _creating = null;
            ThrowIfFailed(task);
            var model = task.Result;
            if (model == null)
            {
                NoModel();
                return;
            }
            _loading = false;
            if (!Alive)
            {
                AssetPoolObject.ReturnToPool(model, true);
                return;
            }
            ReleaseModel(returnToPool: true);
            try { Adopt(model); }
            catch
            {
                if (!Interop.Same(model, _model)) AssetPoolObject.ReturnToPool(model, true);
                throw;
            }
            _builtFrom = _building;
            State("loaded");
        }

        private static void ThrowIfFailed(Tasks.Task task)
        {
            if (task.IsFaulted || task.IsCanceled)
                throw new InvalidOperationException("loading the gun failed: " + task.Exception?.ToString());
        }

        private void NoModel()
        {
            _loading = false;
            State("the game returned no model, retrying");
            _changed = true;
            _retryAt = Time.unscaledTime + 1f;
        }

        private void Abandon()
        {
            if (_creating != null) Abandoned.Add(_creating);
            _creating = null;
            _bundles = null;
            _loading = false;
        }

        internal static void DrainAbandoned()
        {
            for (int i = Abandoned.Count - 1; i >= 0; i--)
            {
                var task = Abandoned[i];
                if (!task.IsCompleted) continue;
                Abandoned.RemoveAt(i);
                try
                {
                    if (!task.IsFaulted && !task.IsCanceled && task.Result != null)
                        AssetPoolObject.ReturnToPool(task.Result, true);
                }
                catch (Exception e) { Plugin.Log.LogWarning($"Discarded load failed: {e.Message}"); }
            }
        }

        private void Adopt(GameObject model)
        {
            _model = model;
            _weapon = model.GetComponent<WeaponPrefab>();
            QuietScripts.Quiet(model, _quieted);

            _renderers = model.GetComponentsInChildren<Renderer>(true);
            _shadowModes = new ShadowCastingMode[_renderers.Length];
            _offByModel = new bool[_renderers.Length];
            _mainRenderer = null;
            float biggest = -1f;
            for (int i = 0; i < _renderers.Length; i++)
            {
                var r = _renderers[i];
                _shadowModes[i] = r.shadowCastingMode;
                _offByModel[i] = r.forceRenderingOff;
                if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) continue;
                float size = r.bounds.size.sqrMagnitude;
                if (size > biggest)
                {
                    biggest = size;
                    _mainRenderer = r;
                }
            }

            // Nothing should bump into a gun on someone's back.
            foreach (var part in model.GetComponentsInChildren<AssetPoolObject>(true))
            {
                var colliders = part.Colliders;
                if (colliders == null) continue;
                for (int i = 0; i < colliders.Count; i++)
                {
                    var collider = colliders[i];
                    if (collider != null && collider.enabled)
                    {
                        part.StoreCollider(collider);
                        collider.enabled = false;
                    }
                }
            }

            _pivot = new GameObject("PackGun");
            UnityEngine.Object.DontDestroyOnLoad(_pivot);
            model.transform.SetParent(_pivot.transform, false);
            _pivot.SetActive(false);
            _placed = false;
        }

        // ---- placing it on the bag ----

        private void Place()
        {
            _placed = false;
            _packRenderer = FindPackRenderer();
            Box pack = default;
            bool waiting = false;
            if (_packRenderer == null || !Measure(_packRenderer, out _frame, out pack, out _packPoints, out waiting))
            {
                State(_packRenderer == null ? "waiting: no pack model"
                    : waiting ? "waiting: reading the pack mesh" : "waiting: pack could not be measured");
                _pivot.SetActive(false);
                return;
            }
            _top = Attach(_frame.Out(pack.Center));
            _bottom = null;
            if (!Pose(_top, out Matrix4x4 pose))
            {
                State("waiting: pack has no pose");
                _pivot.SetActive(false);
                return;
            }
            PlacementDirty = false;
            _packMesh = RendererMesh(_packRenderer);
            _nextRendererCheck = Time.unscaledTime + RendererCheckEvery;
            _onGround = CanStand && Standing();
            bool right = Feature.Side.Value == PackSide.Right;

            var links = _weapon != null && _weapon._objectInstance != null
                ? _weapon._objectInstance.GetComponent<TransformLinks>() : null;
            var root = links != null ? links.GetTransform(ECharacterWeaponBones.Weapon_root) : null;
            if (root == null) throw new InvalidOperationException("weapon has no Weapon_root");

            // The pivot is scaled like the pack, so pivot units are pack mesh units.
            var pivotTransform = _pivot.transform;
            float scale = pose.MultiplyVector(_frame.Up).magnitude;
            pivotTransform.localScale = Vector3.one * (scale > 0.01f ? scale : 1f);
            _pivot.SetActive(true);
            _model.SetActive(true);
            var modelTransform = _model.transform;
            modelTransform.localPosition = Vector3.zero;
            modelTransform.localRotation = Quaternion.identity;
            modelTransform.localScale = Vector3.one;

            // Guns point along -Y of Weapon_root with their top along +Z.
            Quaternion rootRotation = Quaternion.Inverse(pivotTransform.rotation) * root.rotation;
            Quaternion toGun = Quaternion.Inverse(Quaternion.LookRotation(rootRotation * Vector3.down, rootRotation * Vector3.forward));
            var gun = MeasureGun(pivotTransform, toGun);

            var inPack = Placement.GunBoxInPack(gun);
            var origin = Placement.Origin(pack, inPack, right, _onGround);
            float top = origin.y + inPack.Max.y, bottom = origin.y + inPack.Min.y;
            float side = Placement.SideAt(_packPoints, pack, right, bottom, top, origin.z + inPack.Min.z, origin.z + inPack.Max.z);
            origin.x = Placement.Against(side, inPack, right);
            var pivot = new Vector3(origin.x + inPack.Center.x, Placement.PivotHeight(pack, bottom, top), origin.z + inPack.Center.z);

            float strap = Mathf.Clamp(pivot.y, pack.Min.y, pack.Max.y);
            float low = Mathf.Min(Mathf.Max(bottom, pack.Min.y + 0.03f), strap);
            _top = Attach(_frame.Out(new Vector3(side, strap, pivot.z)));
            _bottom = strap - low >= 0.1f ? Attach(_frame.Out(new Vector3(side, low, pivot.z))) : null;
            _restTop = _frame.Out(pivot);
            _restBottom = _frame.Out(new Vector3(pivot.x, low, pivot.z));

            modelTransform.localRotation = Quaternion.LookRotation(
                Placement.ToPivot(Placement.GunToPack(Vector3.forward)),
                Placement.ToPivot(Placement.GunToPack(Vector3.up))) * toGun;
            modelTransform.localPosition = Placement.ToPivot(origin - pivot);
            if (_layers == null)
            {
                var all = _model.GetComponentsInChildren<Transform>(true);
                _layers = new KeyValuePair<Transform, int>[all.Length];
                for (int i = 0; i < all.Length; i++) _layers[i] = new KeyValuePair<Transform, int>(all[i], all[i].gameObject.layer);
            }
            TransformTools.SetLayersRecursively(_model, _packRenderer.gameObject.layer,
                new Il2CppStringArray(new[] { "Shells" }));

            _placed = true;
            _posed = false;
            State("placed");
            UpdateDistance();
            SetHidden(ShouldHide(), force: true);
            Follow();
            if (Feature.Debugging)
                Plugin.Log.LogInfo($"Placed {_gun.TemplateId} on {this}: pack {pack.Min}..{pack.Max}, gun {gun.Min}..{gun.Max}, " +
                                   $"side {side:0.000}, origin {origin}, pivot {pivot}, " +
                                   $"tied at {strap:0.000}{(_bottom != null ? $" and {low:0.000}" : "")}, " +
                                   $"{(Lean > 0f ? $"sling leaning {Lean:0}, " : "")}scale {scale:0.000}, on ground {_onGround}, " +
                                   $"measured from {Source} ({_packRenderer.name}, {_packMesh?.name})");
        }

        private Box MeasureGun(Transform pivot, Quaternion toGun)
        {
            var gun = Box.Empty;
            foreach (var filter in _model.GetComponentsInChildren<MeshFilter>(false))
            {
                // Disabled renderers count: the game switches off all of a new bot's until it activates.
                var r = filter.GetComponent<MeshRenderer>();
                if (filter.sharedMesh == null || r == null || r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) continue;
                var b = filter.sharedMesh.bounds;
                var box = new Box { Min = b.min, Max = b.max };
                for (int i = 0; i < 8; i++)
                    gun.Add(toGun * pivot.InverseTransformPoint(filter.transform.TransformPoint(box.Corner(i))));
            }
            if (!gun.Valid) throw new InvalidOperationException("weapon has no visible mesh");
            return gun;
        }

        // ---- every frame ----

        internal void Tick()
        {
            PumpLoad();
            if (!_placed || _model == null || _pivot == null) return;
            if (_packRenderer == null)
            {
                State("pack model replaced");
                _placed = false;
                _pivot.SetActive(false);
                return;
            }
            SetHidden(ShouldHide(), force: false);
        }

        internal void Follow()
        {
            if (!_placed || _hidden || _pivot == null || _packRenderer == null) return;
            // Unseen last frame, not even a shadow: skip it, it catches up when visible.
            if (_posed && !_packRenderer.isVisible && (_mainRenderer == null || !_mainRenderer.isVisible)) return;
            if (!Pose(_top, out Matrix4x4 pose))
            {
                // Bones gone mid-frame (model swap): don't leave the gun frozen in the air, re-place it.
                State("lost the pack pose, re-placing");
                _pivot.SetActive(false);
                _placed = false;
                NextPoll = 0f;
                return;
            }
            _posed = true;

            Vector3 position = pose.MultiplyPoint3x4(_restTop);
            Vector3 up = pose.MultiplyVector(_frame.Up);
            if (_bottom != null && Pose(_bottom, out Matrix4x4 lower))
            {
                Vector3 along = position - lower.MultiplyPoint3x4(_restBottom);
                if (along.sqrMagnitude > 1e-6f) up = along;
            }
            up.Normalize();
            // Up is exact; back only has to be square to it.
            Vector3 back = pose.MultiplyVector(_frame.Back);
            back -= up * Vector3.Dot(back, up);
            if (back.sqrMagnitude < 1e-8f) back = pose.MultiplyVector(_frame.Back);
            _pivot.transform.SetPositionAndRotation(position, Quaternion.LookRotation(-back, up));
        }

        // ---- what is drawn ----

        // Measured from the bones: a skinned renderer's own transform can be anywhere.
        private void UpdateDistance()
        {
            bool far = false, shadowless = false;
            if (Eye.HasValue && _packRenderer != null && Pose(_top, out Matrix4x4 pose))
            {
                _distance = (pose.MultiplyPoint3x4(_restTop) - Eye.Value).magnitude;
                float draw = Feature.DrawDistance.Value, shadow = Feature.ShadowDistance.Value;
                // A little slack each way, so nothing flickers at the line.
                far = draw > 0f && _distance > draw * (_tooFar ? 1f : DistanceSlack);
                shadowless = shadow <= 0f || _distance > shadow * (_shadowsOff ? 1f : DistanceSlack);
            }
            _tooFar = far;
            if (shadowless != _shadowsOff) SetShadows(!shadowless);
        }

        private bool ShouldHide() => _tooFar || HideGun || !_packRenderer.gameObject.activeInHierarchy ||
                                     !_packRenderer.enabled || _packRenderer.forceRenderingOff;

        private void SetHidden(bool hidden, bool force)
        {
            if (hidden == _hidden && !force) return;
            _hidden = hidden;
            State(!hidden ? "shown" : _tooFar ? "hidden: beyond draw distance" : "hidden with the pack");
            // The bag going away is often the game swapping its model: look for the new one next frame.
            if (hidden && !_tooFar) NextPoll = 0f;
            for (int i = 0; i < _renderers.Length; i++)
                if (_renderers[i] != null) _renderers[i].forceRenderingOff = hidden || _offByModel[i];
            if (!hidden) _posed = false;
        }

        private void SetShadows(bool on)
        {
            _shadowsOff = !on;
            for (int i = 0; i < _renderers.Length; i++)
                if (_renderers[i] != null) _renderers[i].shadowCastingMode = on ? _shadowModes[i] : ShadowCastingMode.Off;
        }

        // ---- letting go ----

        internal void Clear()
        {
            _top = _bottom = null;
            Abandon();
            _changed = false;
            _unsubscribe?.Invoke();
            _unsubscribe = null;
            _gun = null;
            _builtFrom = null;
            ReleaseModel(returnToPool: true);
        }

        // Also when something else took the model, or its next user gets a gun with its animator off.
        private void ReleaseModel(bool returnToPool)
        {
            for (int i = 0; i < _renderers.Length; i++)
            {
                if (_renderers[i] == null) continue;
                _renderers[i].forceRenderingOff = _offByModel[i];
                _renderers[i].shadowCastingMode = _shadowModes[i];
            }
            QuietScripts.Restore(_quieted);
            _renderers = Array.Empty<Renderer>();
            _shadowModes = Array.Empty<ShadowCastingMode>();
            _offByModel = Array.Empty<bool>();
            _mainRenderer = null;

            if (returnToPool && _model != null && _pivot != null && _model.transform.IsChildOf(_pivot.transform))
            {
                // The pool resets the gun's animator, which only works on an active object.
                _model.transform.SetParent(null, false);
                _model.transform.localScale = Vector3.one;
                _model.SetActive(true);
                if (_layers != null)
                    foreach (var pair in _layers)
                        if (pair.Key != null) pair.Key.gameObject.layer = pair.Value;
                var poolObject = _model.GetComponent<AssetPoolObject>();
                AssetPoolObject.ReturnToPool(_model, true);
                // A pool that is already being torn down (raid end) leaves the gun active in the scene.
                if (_model != null && poolObject != null && !poolObject.IsInPool) UnityEngine.Object.Destroy(_model);
            }
            _layers = null;
            _model = null;
            _weapon = null;
            _placed = false;
            _hidden = _tooFar = _shadowsOff = false;
            _distance = -1f;
            if (_pivot != null) UnityEngine.Object.Destroy(_pivot);
            _pivot = null;
        }
    }
}
