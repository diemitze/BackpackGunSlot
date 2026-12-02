using System;
using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace BackpackGunSlot.GunOnPack
{
    /// <summary>
    /// A pack worn by a player or bot. The bag is a skinned mesh, so the gun is skinned the same way:
    /// each tie point follows the bones that move the nearest bit of the bag, weighted as the game
    /// weights them there.
    /// </summary>
    internal sealed class WornMount : Mount
    {
        private const int Neighbours = 24;
        private const float MinorBone = 0.01f;

        private readonly PlayerBody _body;
        private readonly bool _yours;
        private SkinnedMeshRenderer _skin;
        private Transform _rootBone;
        private Transform[] _bones;
        private Matrix4x4[] _bindposes;
        private Vector3[] _vertices;
        private BoneWeight[] _weights;

        /// <summary>The bones that move one point of the bag, and how much each counts.</summary>
        private sealed class Skin
        {
            internal int[] Bones;
            internal float[] Weights;
        }

        internal WornMount(PlayerBody body, bool yours)
        {
            _body = body;
            _yours = yours;
        }

        internal override object Owner => _body;
        internal override bool Alive => _body != null;
        protected override bool Wanted => true;
        protected override CompoundItem Pack =>
            _body != null ? _body.Equipment?.GetSlot(EquipmentSlot.Backpack)?.ContainedItem as CompoundItem : null;

        /// <summary>
        /// The game binds a pack model to the body's skeleton when it dresses the body and empties its
        /// bones when it puts the model away (Diz.Skinning.Skin), so a changed root bone means the
        /// bones this gun follows are no longer the bag's.
        /// </summary>
        protected override bool Rebound => _skin != null && _skin.rootBone != _rootBone;

        /// <summary>Your own gun is in the way of the camera in first person.</summary>
        protected override bool HideGun => _yours && _body.PointOfView.Value == EPointOfView.FirstPerson;

        /// <summary>The bag's main mesh: the skinned renderer with the most vertices.</summary>
        protected override Renderer FindPackRenderer()
        {
            if (!_body.SlotViews.TryGetByKey(EquipmentSlot.Backpack, out var view) || view?.Dresses == null) return null;
            SkinnedMeshRenderer best = null;
            foreach (var dress in view.Dresses)
            {
                var renderers = dress != null ? dress.GetRenderers() : null;
                if (renderers == null) continue;
                foreach (var r in renderers)
                    if (r is SkinnedMeshRenderer s && s != null && s.sharedMesh != null &&
                        (best == null || s.sharedMesh.vertexCount > best.sharedMesh.vertexCount))
                        best = s;
            }
            return best;
        }

        protected override bool Measure(Renderer renderer, out PackFrame frame, out Box box, out Vector3[] points, out bool waiting)
        {
            frame = default;
            box = default;
            points = null;
            waiting = false;
            Lean = 0f;
            _skin = (SkinnedMeshRenderer)renderer;
            _rootBone = _skin.rootBone;
            _bones = _skin.bones;
            if (_bones == null || _bones.Length == 0) return false;
            foreach (var bone in _bones)
                if (bone == null) return false;

            var mesh = _skin.sharedMesh;
            if (!PackMeshes.TryGet(mesh, _bones.Length, out var data, out waiting) || data.Bindposes.Length != _bones.Length)
                return !waiting && MeasureBounds(out frame, out box);
            _bindposes = data.Bindposes;
            _vertices = data.Vertices;
            _weights = data.Weights;
            if (data.Measured)
            {
                frame = data.Frame;
                box = data.Box;
                points = data.Points;
                Lean = data.Lean;
                Source = "spine bones (shared)";
                return true;
            }

            var centre = Vector3.zero;
            foreach (var v in _vertices) centre += v;
            centre /= _vertices.Length;
            bool fromSkeleton = SpineFrame(centre, out frame);
            if (!fromSkeleton && !BodyFrame(centre, out frame)) return false;
            Source = fromSkeleton ? "spine bones" : "the wearer's spine";
            frame = Placement.AlongBag(frame, _vertices, 0.35f, out Lean);
            var f = frame;
            points = Array.ConvertAll(_vertices, p => f.In(p));
            box = Placement.Trimmed(points);

            // Shared by every bag of this model, unless it came from this body's current pose.
            if (fromSkeleton)
            {
                data.Frame = frame;
                data.Box = box;
                data.Points = points;
                data.Lean = Lean;
                data.Measured = true;
            }
            return true;
        }

        /// <summary>The frame from the lowest and highest spine bones the pack is bound to.</summary>
        private bool SpineFrame(Vector3 centre, out PackFrame frame)
        {
            int low = -1, high = -1, lowRank = int.MaxValue, highRank = int.MinValue;
            for (int i = 0; i < _bones.Length; i++)
            {
                int rank = SpineRank(_bones[i].name);
                if (rank < 0) continue;
                if (rank < lowRank) { lowRank = rank; low = i; }
                if (rank > highRank) { highRank = rank; high = i; }
            }
            frame = default;
            return low >= 0 && high != low && Placement.SkeletonFrame(BindPosition(low), BindPosition(high), centre, out frame);
        }

        private static int SpineRank(string name)
        {
            if (name.EndsWith("Pelvis")) return 0;
            if (name.EndsWith("Spine1")) return 1;
            if (name.EndsWith("Spine2")) return 2;
            if (name.EndsWith("Spine3")) return 3;
            if (name.EndsWith("Ribcage")) return 4;
            if (name.EndsWith("Neck")) return 5;
            return -1;
        }

        private Vector3 BindPosition(int bone) => _bindposes[bone].inverse.MultiplyPoint3x4(Vector3.zero);

        /// <summary>No usable spine in the pack's own bones (some variant meshes): the wearer's spine, as posed now.</summary>
        private bool BodyFrame(Vector3 centre, out PackFrame frame)
        {
            frame = default;
            if (!Pose(Attach(centre), out Matrix4x4 meshToWorld)) return false;
            frame = FromWearer(meshToWorld.inverse);
            return true;
        }

        /// <summary>
        /// The pack's axes from the wearer's skeleton as it stands now, in the space that
        /// <paramref name="worldToMesh"/> maps into: up along the spine (true in any pose, a ragdoll
        /// included), right across the shoulders. Snapped to that space's own axes.
        /// </summary>
        private PackFrame FromWearer(Matrix4x4 worldToMesh)
        {
            var body = _body.transform;
            Vector3 up = WearerSpine(out var spine) ? spine : body.up;
            Vector3 right = WearerShoulders(out var shoulders) ? shoulders : body.right;
            return Placement.Snap(new[] { Vector3.right, Vector3.up, Vector3.forward },
                worldToMesh.MultiplyVector(up), worldToMesh.MultiplyVector(right));
        }

        private bool WearerSpine(out Vector3 up)
        {
            var bones = _body.PlayerBones;
            Transform low = bones != null ? bones.Spine1 : null, high = bones != null ? bones.Neck : null;
            up = low != null && high != null ? high.position - low.position : default;
            return up.sqrMagnitude > 1e-4f;
        }

        private bool WearerShoulders(out Vector3 right)
        {
            var shoulders = _body.PlayerBones != null ? _body.PlayerBones.Shoulders : null;
            // Index 0 is the left shoulder, 1 the right, as the game lists them.
            right = shoulders != null && shoulders.Length >= 2 && shoulders[0] != null && shoulders[1] != null
                ? shoulders[1].position - shoulders[0].position : default;
            return right.sqrMagnitude > 1e-4f;
        }

        /// <summary>Last resort when the mesh cannot be read at all: its bounds, carried by its root bone.</summary>
        private bool MeasureBounds(out PackFrame frame, out Box box)
        {
            frame = default;
            box = default;
            if (_skin.rootBone == null) return false;
            _bones = new[] { _skin.rootBone };
            _bindposes = new[] { Matrix4x4.identity };
            _vertices = null;
            _weights = null;
            Source = "bounds";
            var f = FromWearer(_skin.rootBone.worldToLocalMatrix);
            var bounds = _skin.localBounds;
            var corners = new Box { Min = bounds.min, Max = bounds.max };
            box = Box.Empty;
            for (int i = 0; i < 8; i++) box.Add(f.In(corners.Corner(i)));
            frame = f;
            return true;
        }

        /// <summary>The bones that move the bag's vertices nearest this point, weighted as the game skins them.</summary>
        protected override object Attach(Vector3 meshPoint)
        {
            if (_vertices == null) return new Skin { Bones = new[] { 0 }, Weights = new[] { 1f } };

            int n = Math.Min(Neighbours, _vertices.Length);
            var nearest = new int[n];
            var distance = new float[n];
            for (int i = 0; i < n; i++) distance[i] = float.MaxValue;
            for (int v = 0; v < _vertices.Length; v++)
            {
                float d = (_vertices[v] - meshPoint).sqrMagnitude;
                if (d >= distance[n - 1]) continue;
                int at = n - 1;
                for (; at > 0 && distance[at - 1] > d; at--)
                {
                    distance[at] = distance[at - 1];
                    nearest[at] = nearest[at - 1];
                }
                distance[at] = d;
                nearest[at] = v;
            }

            var total = new float[_bones.Length];
            float sum = 0f;
            foreach (int v in nearest)
            {
                var w = _weights[v];
                total[w.boneIndex0] += w.weight0;
                total[w.boneIndex1] += w.weight1;
                total[w.boneIndex2] += w.weight2;
                total[w.boneIndex3] += w.weight3;
                sum += w.weight0 + w.weight1 + w.weight2 + w.weight3;
            }
            var bones = new List<int>();
            var weights = new List<float>();
            float kept = 0f;
            for (int i = 0; i < total.Length; i++)
            {
                if (total[i] <= sum * MinorBone) continue;
                bones.Add(i);
                weights.Add(total[i]);
                kept += total[i];
            }
            for (int i = 0; i < weights.Count; i++) weights[i] /= kept;
            return new Skin { Bones = bones.ToArray(), Weights = weights.ToArray() };
        }

        /// <summary>Linear blend skinning, as the GPU does it for the bag's own vertices there.</summary>
        protected override bool Pose(object attachment, out Matrix4x4 meshToWorld)
        {
            meshToWorld = default;
            if (!(attachment is Skin skin) || skin.Bones.Length == 0 || _bones == null) return false;
            var m = new Matrix4x4();
            for (int k = 0; k < skin.Bones.Length; k++)
            {
                int index = skin.Bones[k];
                if (index >= _bones.Length || _bones[index] == null) return false;
                var boneToWorld = _bones[index].localToWorldMatrix * _bindposes[index];
                float w = skin.Weights[k];
                for (int e = 0; e < 16; e++) m[e] += boneToWorld[e] * w;
            }
            meshToWorld = m;
            return true;
        }
    }
}
