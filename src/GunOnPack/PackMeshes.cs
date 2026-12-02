using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace BackpackGunSlot.GunOnPack
{
    /// <summary>
    /// Everything about a pack mesh that is the same for every bag made from it. Every bot wearing
    /// the same pack shares one, so the vertex work is done once per pack model, not once per bot.
    /// </summary>
    internal sealed class MeshData
    {
        internal Vector3[] Vertices;     // mesh space
        internal BoneWeight[] Weights;   // worn packs only
        internal Matrix4x4[] Bindposes;  // worn packs only
        /// <summary>Set by the first mount to measure this mesh (only for pose-free results).</summary>
        internal bool Measured;
        internal PackFrame Frame;
        internal Box Box;
        internal Vector3[] Points;       // Vertices in Frame
        internal float Lean;
    }

    /// <summary>
    /// Pack mesh data, cached per mesh. Meshes without a CPU copy (isReadable false, common for
    /// modded packs) are read back from the graphics card asynchronously, once each.
    /// </summary>
    internal static class PackMeshes
    {
        /// <summary>A mesh being read back from the graphics card, without stalling the frame.</summary>
        private sealed class Readback
        {
            internal readonly Dictionary<int, byte[]> Streams = new Dictionary<int, byte[]>();
            internal int Pending;
            internal bool Failed;
            internal string Why;
        }

        private static readonly Dictionary<Mesh, MeshData> Ready = new Dictionary<Mesh, MeshData>();
        private static readonly Dictionary<Mesh, Readback> Reading = new Dictionary<Mesh, Readback>();
        private static readonly HashSet<Mesh> Unusable = new HashSet<Mesh>();

        internal static void Clear()
        {
            Ready.Clear();
            Reading.Clear();
            Unusable.Clear();
        }

        /// <summary>
        /// The mesh's data once it is there. False while it is still being read
        /// (<paramref name="waiting"/>) or when it cannot be read at all.
        /// </summary>
        internal static bool TryGet(Mesh mesh, int boneCount, out MeshData data, out bool waiting)
        {
            data = null;
            waiting = false;
            if (mesh == null || mesh.vertexCount == 0 || Unusable.Contains(mesh)) return false;
            if (Ready.TryGetValue(mesh, out data)) return true;
            bool skinned = boneCount > 0;
            try
            {
                if (mesh.isReadable)
                {
                    data = new MeshData { Vertices = mesh.vertices };
                    if (skinned)
                    {
                        data.Weights = mesh.boneWeights;
                        data.Bindposes = mesh.bindposes;
                        if (data.Weights.Length != data.Vertices.Length) throw new InvalidOperationException("bone weights do not match vertices");
                    }
                    Keep(mesh, data);
                    return true;
                }
                // No CPU copy (common for modded packs): read it back from the graphics card.
                if (!Reading.TryGetValue(mesh, out var read))
                {
                    read = Start(mesh, skinned);
                    Reading[mesh] = read;
                }
                if (read.Failed) throw new InvalidOperationException(read.Why ?? "readback failed");
                if (read.Pending > 0) { waiting = true; return false; }
                Reading.Remove(mesh);
                data = Decode(mesh, read, boneCount);
                Keep(mesh, data);
                if (Feature.Debugging)
                    Plugin.Log.LogInfo($"Read unreadable mesh {mesh.name} from the graphics card: {data.Vertices.Length} vertices");
                return true;
            }
            catch (Exception e)
            {
                Reading.Remove(mesh);
                Unusable.Add(mesh);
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
                var dead = new List<Mesh>();
                foreach (var key in Ready.Keys) if (key == null) dead.Add(key);
                foreach (var key in dead) Ready.Remove(key);
                Unusable.RemoveWhere(m => m == null);
            }
            Ready[mesh] = data;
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

        private static Readback Start(Mesh mesh, bool skinned)
        {
            var read = new Readback();
            foreach (int stream in StreamsNeeded(mesh, skinned))
            {
                if (read.Streams.ContainsKey(stream)) continue;
                read.Streams[stream] = null;
                var buffer = mesh.GetVertexBuffer(stream);
                if (buffer == null) throw new InvalidOperationException("no vertex buffer " + stream);
                if (!SystemInfo.supportsAsyncGPUReadback)
                {
                    // Rare: a one-off stall instead.
                    using (buffer)
                    {
                        var bytes = new byte[buffer.count * buffer.stride];
                        buffer.GetData(bytes);
                        read.Streams[stream] = bytes;
                    }
                    continue;
                }
                read.Pending++;
                int s = stream;
                AsyncGPUReadback.Request(buffer, request =>
                {
                    try
                    {
                        if (request.hasError) { read.Failed = true; read.Why = "the graphics card reported an error"; }
                        else read.Streams[s] = request.GetData<byte>().ToArray();
                    }
                    catch (Exception e) { read.Failed = true; read.Why = e.Message; }
                    finally
                    {
                        buffer.Dispose();
                        read.Pending--;
                    }
                });
            }
            return read;
        }

        private static MeshData Decode(Mesh mesh, Readback read, int boneCount)
        {
            int n = mesh.vertexCount;
            int ps = mesh.GetVertexAttributeStream(VertexAttribute.Position);
            var data = new MeshData
            {
                Vertices = VertexDecode.Positions(read.Streams[ps], mesh.GetVertexBufferStride(ps),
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
                w = read.Streams[ws];
                wStride = mesh.GetVertexBufferStride(ws);
                wOffset = mesh.GetVertexAttributeOffset(VertexAttribute.BlendWeight);
                wFormat = mesh.GetVertexAttributeFormat(VertexAttribute.BlendWeight);
                wDim = mesh.GetVertexAttributeDimension(VertexAttribute.BlendWeight);
            }
            data.Weights = VertexDecode.Weights(w, wStride, wOffset, wFormat, wDim,
                read.Streams[ix], mesh.GetVertexBufferStride(ix),
                mesh.GetVertexAttributeOffset(VertexAttribute.BlendIndices), mesh.GetVertexAttributeFormat(VertexAttribute.BlendIndices),
                mesh.GetVertexAttributeDimension(VertexAttribute.BlendIndices), n, boneCount);
            data.Bindposes = mesh.bindposes;
            return data;
        }
    }
}
