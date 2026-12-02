using System;
using System.Collections.Generic;
using System.Reflection;
using EFT.AssetsManager;
using EFT.CameraControl;
using UnityEngine;

namespace BackpackGunSlot.GunOnPack
{
    /// <summary>
    /// A gun on a pack only has to be drawn, but its model's scripts keep working: lasers raycast and
    /// light up every frame, sights register with the player's own optics (OpticSight.OnEnable clears
    /// the reticle of whatever scope the player is using), animators run. These are switched off
    /// while the gun hangs on a pack and switched back on before the model returns to the pool.
    /// </summary>
    internal static class QuietScripts
    {
        private const BindingFlags Declared =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static readonly string[] PerFrame = { "Update", "LateUpdate", "FixedUpdate", "OnWillRenderObject", "OnRenderObject" };
        private static readonly Dictionary<Type, bool> Known = new Dictionary<Type, bool>();

        /// <summary>Switches off the model's quietable scripts and lists them in <paramref name="quieted"/>.</summary>
        internal static void Quiet(GameObject model, List<Behaviour> quieted)
        {
            quieted.Clear();
            foreach (var behaviour in model.GetComponentsInChildren<Behaviour>(true))
                if (behaviour != null && behaviour.enabled && ShouldQuiet(behaviour.GetType()))
                {
                    behaviour.enabled = false;
                    quieted.Add(behaviour);
                }
        }

        internal static void Restore(List<Behaviour> quieted)
        {
            foreach (var behaviour in quieted)
                if (behaviour != null) behaviour.enabled = true;
            quieted.Clear();
        }

        internal static bool ShouldQuiet(Type type)
        {
            if (Known.TryGetValue(type, out bool quiet)) return quiet;
            if (typeof(WeaponPrefab).IsAssignableFrom(type) || typeof(AssetPoolObject).IsAssignableFrom(type))
                quiet = false; // the pool's own bookkeeping
            else if (typeof(Animator).IsAssignableFrom(type) || typeof(Light).IsAssignableFrom(type) ||
                     typeof(AudioSource).IsAssignableFrom(type) || typeof(LaserBeam).IsAssignableFrom(type) ||
                     typeof(CollimatorSight).IsAssignableFrom(type) || typeof(OpticSight).IsAssignableFrom(type))
                quiet = true;
            else if (typeof(MonoBehaviour).IsAssignableFrom(type))
                quiet = HasPerFrameWork(type);
            Known[type] = quiet;
            return quiet;
        }

        private static bool HasPerFrameWork(Type type)
        {
            for (var t = type; t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                foreach (string name in PerFrame)
                    if (t.GetMethod(name, Declared, null, Type.EmptyTypes, null) != null) return true;
            return false;
        }
    }
}
