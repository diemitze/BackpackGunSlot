using System;
using EFT.Interactive;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UnityEngine.Rendering;

namespace BackpackGunSlot.GunOnPack
{
    internal sealed class LooseMount : Mount
    {
        private readonly LootItem _loot;
        private readonly CompoundItem _pack;
        private Transform _meshTransform;

        internal LooseMount(LootItem loot, CompoundItem pack)
        {
            _loot = loot;
            _pack = pack;
        }

        internal override Il2CppObjectBase Owner => _loot;
        internal override bool Alive => _loot != null && Interop.Same(_loot.Item, _pack);
        protected override bool Wanted => Feature.ShowDropped.Value;
        protected override bool CanStand => true;
        protected override CompoundItem Pack => _pack;

        protected override Renderer FindPackRenderer()
        {
            MeshRenderer best = null;
            int most = 0;
            foreach (var r in _loot.GetComponentsInChildren<MeshRenderer>(false))
            {
                var filter = r.GetComponent<MeshFilter>();
                if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly || filter == null || filter.sharedMesh == null ||
                    filter.sharedMesh.vertexCount <= most) continue;
                most = filter.sharedMesh.vertexCount;
                best = r;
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
            _meshTransform = renderer.transform;
            var filter = renderer.GetComponent<MeshFilter>();
            var mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null) return false;
            var bounds = mesh.bounds;

            if (PackMeshes.TryGet(mesh, 0, out var data, out waiting))
            {
                if (!data.Measured)
                {
                    var f = Placement.AlongBag(Placement.LooseFrame(bounds.size), data.Vertices, 0f, out data.Lean);
                    data.Frame = f;
                    data.Points = Array.ConvertAll(data.Vertices, p => f.In(p));
                    data.Box = Placement.Trimmed(data.Points, 0f);
                    data.Measured = true;
                }
                frame = data.Frame;
                box = data.Box;
                points = data.Points;
                Lean = data.Lean;
                Source = "dropped mesh";
                return true;
            }
            if (waiting) return false;

            Source = "bounds";
            frame = Placement.LooseFrame(bounds.size);
            var corners = new Box { Min = bounds.min, Max = bounds.max };
            box = Box.Empty;
            for (int i = 0; i < 8; i++) box.Add(frame.In(corners.Corner(i)));
            return true;
        }

        protected override object Attach(Vector3 meshPoint) => null;

        protected override bool Pose(object attachment, out Matrix4x4 meshToWorld)
        {
            meshToWorld = _meshTransform != null ? _meshTransform.localToWorldMatrix : default;
            return _meshTransform != null;
        }
    }
}
