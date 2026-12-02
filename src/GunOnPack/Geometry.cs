using System;
using System.Collections.Generic;
using UnityEngine;

namespace BackpackGunSlot.GunOnPack
{
    // Pure geometry with no native Unity calls, so it can be tested outside the game.

    public struct Box
    {
        public Vector3 Min, Max;

        public static Box Empty => new Box { Min = Vector3.one * float.MaxValue, Max = Vector3.one * float.MinValue };
        public Vector3 Center => (Min + Max) * 0.5f;
        public bool Valid => Max.x >= Min.x && Max.y >= Min.y && Max.z >= Min.z;

        public void Add(Vector3 p)
        {
            Min = Vector3.Min(Min, p);
            Max = Vector3.Max(Max, p);
        }

        public Vector3 Corner(int i) => new Vector3(
            (i & 1) == 0 ? Min.x : Max.x, (i & 2) == 0 ? Min.y : Max.y, (i & 4) == 0 ? Min.z : Max.z);
    }

    // Pack axes in mesh space. (right, up, back) is mirrored vs Unity's forward; ToPivot converts.
    public struct PackFrame
    {
        public Vector3 Right, Up, Back;

        public Vector3 In(Vector3 p) => new Vector3(Vector3.Dot(p, Right), Vector3.Dot(p, Up), Vector3.Dot(p, Back));
        public Vector3 Out(Vector3 p) => Right * p.x + Up * p.y + Back * p.z;
    }

    public static class Placement
    {
        // The gun presses slightly into the bag so no light shows between them.
        public const float Inset = 0.01f;

        // Sling bags lean 30+ degrees and are long (measured on vanilla meshes); ordinary packs lean under 20.
        public const float SlingElongation = 1.4f, SlingLean = 20f;

        public static Vector3 ToPivot(Vector3 v) => new Vector3(v.x, v.y, -v.z);

        // Gun frame to pack frame. Sights face backwards, so the gun's right is the pack's left.
        public static Vector3 GunToPack(Vector3 g) => new Vector3(-g.x, -g.z, g.y);

        public static Box GunBoxInPack(Box gun)
        {
            var box = Box.Empty;
            for (int i = 0; i < 8; i++) box.Add(GunToPack(gun.Corner(i)));
            return box;
        }

        // Long guns hang past the bottom of worn or lying packs, but stop at the bottom when standing.
        public static Vector3 Origin(Box pack, Box gunInPack, bool rightSide, bool onGround)
        {
            float packHeight = pack.Max.y - pack.Min.y, gunLength = gunInPack.Max.y - gunInPack.Min.y;
            float y;
            if (gunLength <= packHeight * 0.95f) y = pack.Center.y - gunInPack.Center.y;
            else if (onGround) y = pack.Min.y + 0.02f - gunInPack.Min.y;
            else y = pack.Max.y + Math.Min(0.08f, (gunLength - packHeight) * 0.2f) - gunInPack.Max.y;
            float z = pack.Center.z - gunInPack.Center.z;
            return new Vector3(Against(rightSide ? pack.Max.x : pack.Min.x, gunInPack, rightSide), y, z);
        }

        public static float Against(float side, Box gunInPack, bool rightSide) =>
            rightSide ? side - gunInPack.Min.x - Inset : side - gunInPack.Max.x + Inset;

        // Outermost bag within the gun's height and depth, else a tapered pack leaves a gap.
        public static float SideAt(Vector3[] points, Box pack, bool rightSide, float yLo, float yHi, float zLo, float zHi)
        {
            float whole = rightSide ? pack.Max.x : pack.Min.x;
            if (points == null) return whole;
            const float margin = 0.02f;
            yLo = Math.Max(yLo, pack.Min.y);
            yHi = Math.Min(yHi, pack.Max.y);
            var outward = new List<float>();
            foreach (var p in points)
                if (p.y >= yLo && p.y <= yHi && p.z >= zLo - margin && p.z <= zHi + margin)
                    outward.Add(rightSide ? p.x : -p.x);
            if (outward.Count < 12) return whole;
            outward.Sort();
            float side = outward[(int)Math.Ceiling((outward.Count - 1) * 0.95f)];
            return rightSide ? Math.Min(side, pack.Max.x) : Math.Max(-side, pack.Min.x);
        }

        public static float PivotHeight(Box pack, float gunBottom, float gunTop) =>
            Mathf.Clamp(pack.Max.y - 0.05f, (gunBottom + gunTop) * 0.5f, gunTop);

        // Dropped pack meshes are Z-up, except duffels modelled lying down along X.
        public static PackFrame LooseFrame(Vector3 size) => size.x > size.z * 1.4f
            ? new PackFrame { Up = Vector3.right, Right = Vector3.up, Back = Vector3.forward }
            : new PackFrame { Up = Vector3.forward, Right = Vector3.right, Back = Vector3.up };

        // Up and back from the skeleton the pack was modelled on, so ragdolls make no difference.
        public static bool SkeletonFrame(Vector3 spineLow, Vector3 spineHigh, Vector3 packCentre, out PackFrame frame)
        {
            frame = default;
            Vector3 up = spineHigh - spineLow;
            if (up.sqrMagnitude < 0.0025f) return false;
            up.Normalize();
            Vector3 back = packCentre - (spineLow + spineHigh) * 0.5f;
            back -= up * Vector3.Dot(back, up);
            if (back.sqrMagnitude < 0.0009f) return false;
            back.Normalize();
            frame = Snap(new[] { Vector3.right, Vector3.up, Vector3.forward }, up, Vector3.Cross(back, up));
            return true;
        }

        public static PackFrame Snap(Vector3[] axes, Vector3 up, Vector3 right)
        {
            int u = Nearest(axes, up, -1), r = Nearest(axes, right, u);
            var frame = new PackFrame
            {
                Up = Vector3.Dot(axes[u], up) < 0 ? -axes[u] : axes[u],
                Right = Vector3.Dot(axes[r], right) < 0 ? -axes[r] : axes[r]
            };
            frame.Back = -Vector3.Cross(frame.Right, frame.Up);
            return frame;
        }

        private static int Nearest(Vector3[] axes, Vector3 direction, int skip)
        {
            int best = -1;
            for (int i = 0; i < axes.Length; i++)
                if (i != skip && (best < 0 || Math.Abs(Vector3.Dot(axes[i], direction)) > Math.Abs(Vector3.Dot(axes[best], direction))))
                    best = i;
            return best;
        }

        // Turns a sling bag's frame to lie along the bag; any other pack comes back unchanged.
        public static PackFrame AlongBag(PackFrame frame, Vector3[] meshPoints, float frontCut, out float lean)
        {
            lean = 0f;
            if (meshPoints == null || meshPoints.Length < 20) return frame;
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var p in meshPoints)
            {
                float z = Vector3.Dot(p, frame.Back);
                lo = Math.Min(lo, z);
                hi = Math.Max(hi, z);
            }
            float cut = lo + (hi - lo) * frontCut;

            double n = 0, mx = 0, my = 0;
            foreach (var p in meshPoints)
                if (Vector3.Dot(p, frame.Back) >= cut)
                {
                    n++;
                    mx += Vector3.Dot(p, frame.Right);
                    my += Vector3.Dot(p, frame.Up);
                }
            if (n < 20) return frame;
            mx /= n;
            my /= n;
            double sxx = 0, sxy = 0, syy = 0;
            foreach (var p in meshPoints)
            {
                if (Vector3.Dot(p, frame.Back) < cut) continue;
                double x = Vector3.Dot(p, frame.Right) - mx, y = Vector3.Dot(p, frame.Up) - my;
                sxx += x * x;
                sxy += x * y;
                syy += y * y;
            }
            double half = (sxx - syy) / 2, root = Math.Sqrt(half * half + sxy * sxy), mean = (sxx + syy) / 2;
            double major = mean + root, minor = mean - root;
            if (minor <= 1e-12 || Math.Sqrt(major / minor) < SlingElongation) return frame;

            double angle = 0.5 * Math.Atan2(2 * sxy, sxx - syy);
            float ux = (float)Math.Cos(angle), uy = (float)Math.Sin(angle);
            if (uy < 0) { ux = -ux; uy = -uy; }
            float degrees = (float)(Math.Acos(Math.Min(1f, uy)) * 180 / Math.PI);
            if (degrees < SlingLean) return frame;
            lean = degrees;
            return new PackFrame
            {
                Up = frame.Right * ux + frame.Up * uy,
                Right = frame.Right * uy - frame.Up * ux,
                Back = frame.Back
            };
        }

        // Bag body bounds: front depth share cut (chest straps), 2% trimmed per axis (stray buckles).
        public static Box Trimmed(Vector3[] points, float frontCut = 0.35f)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var p in points)
            {
                lo = Math.Min(lo, p.z);
                hi = Math.Max(hi, p.z);
            }
            float cut = lo + (hi - lo) * frontCut;
            var rear = Array.FindAll(points, p => p.z >= cut);
            if (rear.Length < 20) rear = points;
            var box = new Box();
            var values = new float[rear.Length];
            for (int axis = 0; axis < 3; axis++)
            {
                for (int i = 0; i < values.Length; i++) values[i] = rear[i][axis];
                Array.Sort(values);
                box.Min[axis] = values[(int)((values.Length - 1) * 0.02f)];
                box.Max[axis] = values[(int)Math.Ceiling((values.Length - 1) * 0.98f)];
            }
            return box;
        }
    }
}
