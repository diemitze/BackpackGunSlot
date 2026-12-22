using System;
using System.Collections.Generic;
using EFT.AssetsManager;
using EFT.CameraControl;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace BackpackGunSlot.GunOnPack
{
    // Off while mounted (OpticSight.OnEnable clears the player's reticle). Restored before pooling.
    internal static class QuietScripts
    {
        private static readonly string[] PerFrame = { "Update", "LateUpdate", "FixedUpdate", "OnWillRenderObject", "OnRenderObject" };
        private static readonly Dictionary<IntPtr, bool> Known = new Dictionary<IntPtr, bool>();

        internal static void Quiet(GameObject model, List<Behaviour> quieted)
        {
            quieted.Clear();
            foreach (var behaviour in model.GetComponentsInChildren<Behaviour>(true))
                if (behaviour != null && behaviour.enabled && ShouldQuiet(behaviour))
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

        // GetType() only names the declared wrapper, so this asks IL2CPP for the real class.
        private static bool ShouldQuiet(Behaviour behaviour)
        {
            IntPtr type = IL2CPP.il2cpp_object_get_class(behaviour.Pointer);
            if (Known.TryGetValue(type, out bool quiet)) return quiet;
            if (behaviour.TryCast<WeaponPrefab>() != null || behaviour.TryCast<AssetPoolObject>() != null)
                quiet = false; // the pool's own bookkeeping
            else if (behaviour.TryCast<Animator>() != null || behaviour.TryCast<Light>() != null ||
                     behaviour.TryCast<AudioSource>() != null || behaviour.TryCast<LaserBeam>() != null ||
                     behaviour.TryCast<CollimatorSight>() != null || behaviour.TryCast<OpticSight>() != null)
                quiet = true;
            else if (behaviour.TryCast<MonoBehaviour>() != null)
                quiet = HasPerFrameWork(type);
            Known[type] = quiet;
            return quiet;
        }

        private static bool HasPerFrameWork(IntPtr type)
        {
            // Searches the parent classes too.
            foreach (string name in PerFrame)
                if (IL2CPP.il2cpp_class_get_method_from_name(type, name, 0) != IntPtr.Zero) return true;
            return false;
        }
    }
}
