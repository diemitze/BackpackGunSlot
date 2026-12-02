using System;
using System.Collections.Generic;
using EFT;
using EFT.CameraControl;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace BackpackGunSlot.GunOnPack
{
    /// <summary>
    /// Tracks every body and every dropped pack that could carry a gun, and drives their mounts:
    /// polled a few times a second for what to show, posed every frame just before rendering.
    /// </summary>
    internal sealed class MountManager
    {
        private const float PollEvery = 0.15f;
        private const float ReportEvery = 5f;

        private readonly List<Mount> _mounts = new List<Mount>();
        private float _nextReport;

        internal void Track(PlayerBody body, bool yours) => Add(new WornMount(body, yours), body);

        internal void Track(LootItem loot)
        {
            if (loot.Item is CompoundItem pack && Mount.GunSlot(pack) != null) Add(new LooseMount(loot, pack), loot);
        }

        internal void Forget(object owner)
        {
            for (int i = _mounts.Count - 1; i >= 0; i--)
                if (ReferenceEquals(_mounts[i].Owner, owner)) RemoveAt(i);
        }

        internal void ClearAll()
        {
            for (int i = _mounts.Count - 1; i >= 0; i--) RemoveAt(i);
        }

        internal void SettingsChanged()
        {
            foreach (var mount in _mounts) mount.PlacementDirty = true;
        }

        /// <summary>LateUpdate: what to show. Allowed to be a frame behind.</summary>
        internal void Tick()
        {
            if (_mounts.Count == 0) return;
            float now = Time.unscaledTime;
            if (Feature.Debugging && now >= _nextReport) Report(now);
            Mount.Eye = Eye();
            for (int i = _mounts.Count - 1; i >= 0; i--)
            {
                var mount = _mounts[i];
                if (!mount.Alive)
                {
                    RemoveAt(i);
                    continue;
                }
                // One bad pack or modded gun must not stop the rest.
                try
                {
                    if (now >= mount.NextPoll)
                    {
                        mount.NextPoll = now + PollEvery;
                        mount.Poll();
                    }
                    mount.Tick();
                }
                catch (Exception e) { mount.Fail(e); }
            }
        }

        /// <summary>Application.onBeforeRender: after every LateUpdate, so the bones have their final pose.</summary>
        internal void Render()
        {
            for (int i = _mounts.Count - 1; i >= 0; i--)
            {
                var mount = _mounts[i];
                try { mount.Follow(); }
                catch (Exception e) { mount.Fail(e); }
            }
        }

        private void Add(Mount mount, object owner)
        {
            Forget(owner);
            // Staggered, so a wave of spawns does not all poll on one frame.
            mount.NextPoll = Time.unscaledTime + UnityEngine.Random.value * PollEvery;
            _mounts.Add(mount);
        }

        private void RemoveAt(int i)
        {
            var mount = _mounts[i];
            _mounts.RemoveAt(i);
            try { mount.Clear(); }
            catch (Exception e) { Plugin.Log.LogError($"Removing the gun from {mount} failed: {e}"); }
        }

        private void Report(float now)
        {
            _nextReport = now + ReportEvery;
            int guns = 0;
            foreach (var mount in _mounts) if (mount.HasGun) guns++;
            Plugin.Log.LogInfo($"Tracking {_mounts.Count} packs, {guns} with a gun");
            foreach (var mount in _mounts) if (mount.HasGun) Plugin.Log.LogInfo("  " + mount.Describe());
        }

        /// <summary>Where the player is looking from, for the draw and shadow distances.</summary>
        private static Vector3? Eye()
        {
            var camera = CameraManager.Exist ? CameraManager.Instance.Camera : null;
            if (camera == null) camera = Camera.main;
            return camera != null ? camera.transform.position : (Vector3?)null;
        }
    }
}
