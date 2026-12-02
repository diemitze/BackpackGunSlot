using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace BackpackGunSlot.GunOnPack
{
    /// <summary>
    /// Decodes raw vertex buffer bytes, as the graphics card holds them, for meshes the game keeps no
    /// CPU copy of. Pure, so it can be checked against real modded pack buffers outside the game.
    /// </summary>
    public static class VertexDecode
    {
        public static int Size(VertexAttributeFormat f)
        {
            switch (f)
            {
                case VertexAttributeFormat.Float32:
                case VertexAttributeFormat.UInt32:
                case VertexAttributeFormat.SInt32: return 4;
                case VertexAttributeFormat.Float16:
                case VertexAttributeFormat.UNorm16:
                case VertexAttributeFormat.SNorm16:
                case VertexAttributeFormat.UInt16:
                case VertexAttributeFormat.SInt16: return 2;
                default: return 1;
            }
        }

        public static float Read(byte[] d, int at, VertexAttributeFormat f)
        {
            switch (f)
            {
                case VertexAttributeFormat.Float32: return BitConverter.ToSingle(d, at);
                case VertexAttributeFormat.Float16: return Half(BitConverter.ToUInt16(d, at));
                case VertexAttributeFormat.UNorm8: return d[at] / 255f;
                case VertexAttributeFormat.SNorm8: return Math.Max(-1f, (sbyte)d[at] / 127f);
                case VertexAttributeFormat.UNorm16: return BitConverter.ToUInt16(d, at) / 65535f;
                case VertexAttributeFormat.SNorm16: return Math.Max(-1f, BitConverter.ToInt16(d, at) / 32767f);
                case VertexAttributeFormat.UInt8: return d[at];
                case VertexAttributeFormat.SInt8: return (sbyte)d[at];
                case VertexAttributeFormat.UInt16: return BitConverter.ToUInt16(d, at);
                case VertexAttributeFormat.SInt16: return BitConverter.ToInt16(d, at);
                case VertexAttributeFormat.UInt32: return BitConverter.ToUInt32(d, at);
                case VertexAttributeFormat.SInt32: return BitConverter.ToInt32(d, at);
                default: throw new NotSupportedException("vertex format " + f);
            }
        }

        public static float Half(ushort h)
        {
            int sign = (h >> 15) & 1, exp = (h >> 10) & 0x1f, mant = h & 0x3ff;
            float v = exp == 0 ? mant * (1f / 16777216f)               // subnormal: mant * 2^-24
                : exp == 31 ? (mant == 0 ? float.PositiveInfinity : float.NaN)
                : (1f + mant / 1024f) * (float)Math.Pow(2, exp - 15);
            return sign == 1 ? -v : v;
        }

        public static Vector3[] Positions(byte[] d, int stride, int offset, VertexAttributeFormat f, int dim, int count)
        {
            if (dim < 3) throw new NotSupportedException("positions with " + dim + " components");
            int size = Size(f);
            if ((long)stride * (count - 1) + offset + 3 * size > d.Length) throw new ArgumentException("buffer too small");
            var v = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                int at = i * stride + offset;
                v[i] = new Vector3(Read(d, at, f), Read(d, at + size, f), Read(d, at + 2 * size, f));
            }
            return v;
        }

        /// <summary>Up to four influences per vertex, normalised. No weight channel means one bone per vertex.</summary>
        public static BoneWeight[] Weights(byte[] w, int wStride, int wOffset, VertexAttributeFormat wf, int wDim,
            byte[] ix, int iStride, int iOffset, VertexAttributeFormat iF, int iDim, int count, int boneCount)
        {
            int ws = w == null ? 0 : Size(wf), isz = Size(iF);
            int n = Math.Min(4, iDim);
            var result = new BoneWeight[count];
            var idx = new int[4];
            var wt = new float[4];
            for (int i = 0; i < count; i++)
            {
                float sum = 0f;
                for (int k = 0; k < 4; k++)
                {
                    idx[k] = 0;
                    wt[k] = 0f;
                    if (k >= n) continue;
                    idx[k] = (int)Read(ix, i * iStride + iOffset + k * isz, iF);
                    wt[k] = w == null ? (k == 0 ? 1f : 0f) : k < wDim ? Read(w, i * wStride + wOffset + k * ws, wf) : 0f;
                    if (wt[k] < 0f) wt[k] = 0f;
                    if (wt[k] > 0f && (idx[k] < 0 || idx[k] >= boneCount))
                        throw new InvalidOperationException($"vertex {i} uses bone {idx[k]} of {boneCount}");
                    sum += wt[k];
                }
                // A 3-weight layout leaves the fourth implied.
                if (w != null && wDim == n - 1 && sum < 1f) { wt[n - 1] = 1f - sum; sum = 1f; }
                if (sum <= 0f) throw new InvalidOperationException($"vertex {i} has no bone weight");
                result[i] = new BoneWeight
                {
                    boneIndex0 = idx[0], weight0 = wt[0] / sum,
                    boneIndex1 = idx[1], weight1 = wt[1] / sum,
                    boneIndex2 = idx[2], weight2 = wt[2] / sum,
                    boneIndex3 = idx[3], weight3 = wt[3] / sum
                };
            }
            return result;
        }
    }
}
