using System;
using System.Collections.Generic;

namespace Morgott.UI.Api
{
    // Pure point/spot light selection for Morgott/Web single-pass ForwardBase lighting (tested on net10 without Unity).
    internal static class WebLightMath
    {
        public const int MaxLights = 4;
        public const float MinIntensity = 0.01f;
        public const float MinRange = 0.25f;

        public readonly struct Candidate
        {
            public readonly int Id;
            public readonly float X, Y, Z, Range, R, G, B;
            public readonly float DirX, DirY, DirZ, CosOuter, InvCosSpan;

            public Candidate(int id, float x, float y, float z, float range, float r, float g, float b)
                : this(id, x, y, z, range, r, g, b, 0f, 0f, 0f, -2f, 0f)
            {
            }

            public Candidate(
                int id,
                float x,
                float y,
                float z,
                float range,
                float r,
                float g,
                float b,
                float dirX,
                float dirY,
                float dirZ,
                float cosOuter,
                float invCosSpan)
            {
                Id = id;
                X = x;
                Y = y;
                Z = z;
                Range = range;
                R = r;
                G = g;
                B = b;
                DirX = dirX;
                DirY = dirY;
                DirZ = dirZ;
                CosOuter = cosOuter;
                InvCosSpan = invCosSpan;
            }
        }

        public static float InvRangeSq(float range) => 1f / Math.Max(range * range, 1e-4f);

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        private static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;

        // Picks up to MaxLights strongest active point/spot lights whose range and cone reach the AABB [min, max].
        // Zero allocations: writes selected candidates in descending score order into dest[0..count-1].
        public static int SelectTop4ForBounds(
            IReadOnlyList<Candidate> candidates,
            float minX,
            float minY,
            float minZ,
            float maxX,
            float maxY,
            float maxZ,
            Candidate[] dest)
        {
            if (candidates == null || dest == null || dest.Length == 0) return 0;
            if (!IsFinite(minX) || !IsFinite(minY) || !IsFinite(minZ) ||
                !IsFinite(maxX) || !IsFinite(maxY) || !IsFinite(maxZ))
                return 0;

            float loX = Math.Min(minX, maxX), hiX = Math.Max(minX, maxX);
            float loY = Math.Min(minY, maxY), hiY = Math.Max(minY, maxY);
            float loZ = Math.Min(minZ, maxZ), hiZ = Math.Max(minZ, maxZ);
            float midX = (loX + hiX) * 0.5f;
            float midY = (loY + hiY) * 0.5f;
            float midZ = (loZ + hiZ) * 0.5f;
            float ex = (hiX - loX) * 0.5f;
            float ey = (hiY - loY) * 0.5f;
            float ez = (hiZ - loZ) * 0.5f;
            float rSq = ex * ex + ey * ey + ez * ez;
            float radius = (float)Math.Sqrt(rSq);

            int cap = Math.Min(MaxLights, dest.Length);
            float s0 = -1f, s1 = -1f, s2 = -1f, s3 = -1f;
            int count = 0;

            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (!IsFinite(c.X) || !IsFinite(c.Y) || !IsFinite(c.Z) ||
                    !IsFinite(c.Range) || !IsFinite(c.R) || !IsFinite(c.G) || !IsFinite(c.B) ||
                    !IsFinite(c.InvCosSpan))
                    continue;
                if (c.Range < MinRange) continue;

                float strength = Math.Max(c.R, Math.Max(c.G, c.B));
                if (strength <= MinIntensity) continue;

                float cx = Clamp(c.X, loX, hiX);
                float cy = Clamp(c.Y, loY, hiY);
                float cz = Clamp(c.Z, loZ, hiZ);
                float dx = cx - c.X, dy = cy - c.Y, dz = cz - c.Z;
                float d2 = dx * dx + dy * dy + dz * dz;
                float rangeSq = c.Range * c.Range;
                if (d2 >= rangeSq) continue;

                float spotWeight = 1f;
                if (c.InvCosSpan > 0f)
                {
                    if (!IsFinite(c.DirX) || !IsFinite(c.DirY) || !IsFinite(c.DirZ) || !IsFinite(c.CosOuter))
                        continue;

                    float dirLenSq = c.DirX * c.DirX + c.DirY * c.DirY + c.DirZ * c.DirZ;
                    if (dirLenSq <= 1e-8f) continue;
                    float invDirLen = 1f / (float)Math.Sqrt(dirLenSq);
                    float fx = c.DirX * invDirLen, fy = c.DirY * invDirLen, fz = c.DirZ * invDirLen;

                    // Exact cone-vs-bounding-sphere intersection (conservative for AABB: zero false negatives).
                    float vx = midX - c.X, vy = midY - c.Y, vz = midZ - c.Z;
                    float v2 = vx * vx + vy * vy + vz * vz;
                    float e = vx * fx + vy * fy + vz * fz;
                    float cosO = Clamp(c.CosOuter, -1f, 1f);

                    if (cosO > 0f && v2 > rSq)
                    {
                        float sinO = (float)Math.Sqrt(Math.Max(0f, 1f - cosO * cosO));
                        float vPerpSq = v2 - e * e;
                        float vPerp = vPerpSq > 0f ? (float)Math.Sqrt(vPerpSq) : 0f;
                        float alongGenerator = e * cosO + vPerp * sinO;
                        if (alongGenerator <= 0f) continue; // closest cone point is apex, and v2 > rSq
                        float distToCone = vPerp * cosO - e * sinO;
                        if (distToCone > radius) continue; // sphere strictly outside cone
                    }

                    float coneAlign = v2 > 1e-8f
                        ? Clamp((e / (float)Math.Sqrt(v2) - cosO) * c.InvCosSpan, 0f, 1f)
                        : 1f;
                    spotWeight = 0.25f + 0.75f * coneAlign;
                }

                if (c.Id != 0)
                {
                    bool dup = false;
                    for (int j = 0; j < count; j++)
                    {
                        if (dest[j].Id == c.Id)
                        {
                            dup = true;
                            break;
                        }
                    }
                    if (dup) continue;
                }

                float score = strength * spotWeight / (1f + 25f * d2 * InvRangeSq(c.Range));
                int insertAt = count;
                for (int j = 0; j < count; j++)
                {
                    float sj = j == 0 ? s0 : j == 1 ? s1 : j == 2 ? s2 : s3;
                    if (score > sj)
                    {
                        insertAt = j;
                        break;
                    }
                }
                if (insertAt >= cap) continue;

                int end = Math.Min(count, cap - 1);
                for (int j = end; j > insertAt; j--)
                {
                    dest[j] = dest[j - 1];
                    float prev = (j - 1) == 0 ? s0 : (j - 1) == 1 ? s1 : s2;
                    if (j == 1) s1 = prev;
                    else if (j == 2) s2 = prev;
                    else s3 = prev;
                }
                dest[insertAt] = c;
                if (insertAt == 0) s0 = score;
                else if (insertAt == 1) s1 = score;
                else if (insertAt == 2) s2 = score;
                else s3 = score;

                if (count < cap) count++;
            }

            return count;
        }
    }
}
