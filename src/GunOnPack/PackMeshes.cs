using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace BackpackGunSlot.GunOnPack
{
    // Per-pack-model data shared by every bag made from it, so vertex work is done once.
    internal sealed class MeshData
    {
        internal Vector3[] Vertices;     // mesh space
        internal BoneWeight[] Weights;   // worn packs only
        internal Matrix4x4[] Bindposes;  // worn packs only
        internal Mesh Mesh;
        // Set by the first mount to measure this mesh (pose-free results only).
        internal bool Measured;
        internal PackFrame Frame;
        internal Box Box;
        internal Vector3[] Points;       // Vertices in Frame
        internal float Lean;
    }

    // Per-mesh cache. Meshes with no CPU copy (common for modded packs) use their bounds.
    internal static class PackMeshes
    {
        // Keyed by native pointer, wrappers don't hash by identity.
        private static readonly Dictionary<IntPtr, MeshData> Ready = new Dictionary<IntPtr, MeshData>();
        private static readonly Dictionary<IntPtr, Mesh> Unusable = new Dictionary<IntPtr, Mesh>();

        internal static void Clear()
        {
            Ready.Clear();
            Unusable.Clear();
        }

        // False if the mesh cannot be read at all.
        internal static bool TryGet(Mesh mesh, int boneCount, out MeshData data)
        {
            data = null;
            if (mesh == null || mesh.vertexCount == 0 || Unusable.ContainsKey(mesh.Pointer)) return false;
            if (Ready.TryGetValue(mesh.Pointer, out data)) return true;
            try
            {
                // Never call GetVertexBuffer for the others: the buffer it returns in this game is invalid and crashes it.
                if (!mesh.isReadable)
                {
                    Unusable[mesh.Pointer] = mesh;
                    return false;
                }
                data = new MeshData { Vertices = mesh.vertices.ToArray() };
                if (boneCount > 0)
                {
                    data.Weights = mesh.boneWeights.ToArray();
                    data.Bindposes = mesh.bindposes.ToArray();
                    if (data.Weights.Length != data.Vertices.Length) throw new InvalidOperationException("bone weights do not match vertices");
                }
                Keep(mesh, data);
                return true;
            }
            catch (Exception e)
            {
                Unusable[mesh.Pointer] = mesh;
                Plugin.Log.LogWarning($"Could not read pack mesh {mesh.name}, using its bounds: {e.Message}");
                data = null;
                return false;
            }
        }

        private static void Keep(Mesh mesh, MeshData data)
        {
            // Pack meshes unload with their bundles between raids: drop entries for destroyed ones.
            if (Ready.Count >= 32)
            {
                foreach (var key in Ready.Where(p => p.Value.Mesh == null).Select(p => p.Key).ToList()) Ready.Remove(key);
                foreach (var key in Unusable.Where(p => p.Value == null).Select(p => p.Key).ToList()) Unusable.Remove(key);
            }
            data.Mesh = mesh;
            Ready[mesh.Pointer] = data;
        }
    }
}
