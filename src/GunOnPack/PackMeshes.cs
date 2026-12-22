using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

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

    // Per-mesh cache. Unreadable meshes (common for modded packs) are read back from the GPU once.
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
            bool skinned = boneCount > 0;
            try
            {
                if (mesh.isReadable)
                {
                    data = new MeshData { Vertices = mesh.vertices.ToArray() };
                    if (skinned)
                    {
                        data.Weights = mesh.boneWeights.ToArray();
                        data.Bindposes = mesh.bindposes.ToArray();
                        if (data.Weights.Length != data.Vertices.Length) throw new InvalidOperationException("bone weights do not match vertices");
                    }
                    Keep(mesh, data);
                    return true;
                }
                // No CPU copy (common for modded packs): read it back from the graphics card.
                data = Decode(mesh, Read(mesh, skinned), boneCount);
                Keep(mesh, data);
                if (Feature.Debugging)
                    Plugin.Log.LogInfo($"Read unreadable mesh {mesh.name} from the graphics card: {data.Vertices.Length} vertices");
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

        private static int[] StreamsNeeded(Mesh mesh, bool skinned)
        {
            var streams = new List<int> { mesh.GetVertexAttributeStream(VertexAttribute.Position) };
            if (skinned)
            {
                if (!mesh.HasVertexAttribute(VertexAttribute.BlendIndices)) throw new InvalidOperationException("no bone indices");
                streams.Add(mesh.GetVertexAttributeStream(VertexAttribute.BlendIndices));
                if (mesh.HasVertexAttribute(VertexAttribute.BlendWeight))
                    streams.Add(mesh.GetVertexAttributeStream(VertexAttribute.BlendWeight));
            }
            return streams.ToArray();
        }

        private static Dictionary<int, byte[]> Read(Mesh mesh, bool skinned)
        {
            var read = new Dictionary<int, byte[]>();
            foreach (int stream in StreamsNeeded(mesh, skinned))
            {
                if (read.ContainsKey(stream)) continue;
                // Async readback is stripped from this game. Always disposed: a kept buffer wrapper crashes on asset unload.
                using var buffer = mesh.GetVertexBuffer(stream);
                if (buffer == null) throw new InvalidOperationException("no vertex buffer " + stream);
                var bytes = new Il2CppStructArray<byte>(buffer.count * buffer.stride);
                buffer.GetData(bytes.Cast<Il2CppSystem.Array>());
                read[stream] = bytes.ToArray();
            }
            return read;
        }

        private static MeshData Decode(Mesh mesh, Dictionary<int, byte[]> read, int boneCount)
        {
            int n = mesh.vertexCount;
            int ps = mesh.GetVertexAttributeStream(VertexAttribute.Position);
            var data = new MeshData
            {
                Vertices = VertexDecode.Positions(read[ps], mesh.GetVertexBufferStride(ps),
                    mesh.GetVertexAttributeOffset(VertexAttribute.Position), mesh.GetVertexAttributeFormat(VertexAttribute.Position),
                    mesh.GetVertexAttributeDimension(VertexAttribute.Position), n)
            };
            // A readback that silently failed comes back as zeros: the vertices must fill the mesh's bounds.
            var bounds = mesh.bounds;
            bounds.Expand(0.02f);
            int inside = 0;
            foreach (var p in data.Vertices) if (bounds.Contains(p)) inside++;
            var spread = Box.Empty;
            foreach (var p in data.Vertices) spread.Add(p);
            if (inside < n * 0.95f || (spread.Max - spread.Min).magnitude < mesh.bounds.size.magnitude * 0.5f)
                throw new InvalidOperationException($"the graphics card returned vertices that do not fit the mesh ({inside} of {n} inside its bounds)");
            if (boneCount == 0) return data;

            int ix = mesh.GetVertexAttributeStream(VertexAttribute.BlendIndices);
            byte[] w = null;
            int wStride = 0, wOffset = 0, wDim = 0;
            var wFormat = VertexAttributeFormat.Float32;
            if (mesh.HasVertexAttribute(VertexAttribute.BlendWeight))
            {
                int ws = mesh.GetVertexAttributeStream(VertexAttribute.BlendWeight);
                w = read[ws];
                wStride = mesh.GetVertexBufferStride(ws);
                wOffset = mesh.GetVertexAttributeOffset(VertexAttribute.BlendWeight);
                wFormat = mesh.GetVertexAttributeFormat(VertexAttribute.BlendWeight);
                wDim = mesh.GetVertexAttributeDimension(VertexAttribute.BlendWeight);
            }
            data.Weights = VertexDecode.Weights(w, wStride, wOffset, wFormat, wDim,
                read[ix], mesh.GetVertexBufferStride(ix),
                mesh.GetVertexAttributeOffset(VertexAttribute.BlendIndices), mesh.GetVertexAttributeFormat(VertexAttribute.BlendIndices),
                mesh.GetVertexAttributeDimension(VertexAttribute.BlendIndices), n, boneCount);
            data.Bindposes = mesh.bindposes.ToArray();
            return data;
        }
    }
}
