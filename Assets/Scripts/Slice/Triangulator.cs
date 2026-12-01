using System.Collections.Generic;
using SliceGame.Contract;
using UnityEngine;

namespace SliceGame.TwoD
{
    /// <summary>
    /// Turns a SliceRegion (outer outline + holes) into triangles.
    ///   1. Each hole is joined to the outer outline by a zero-width "bridge", leaving one outline with no holes.
    ///      (Holes are processed right-most first, so a bridge never crosses a hole that hasn't been joined yet.)
    ///   2. Ear clipping: repeatedly cut off a convex corner whose triangle contains no other outline points.
    /// The triangles are used both for the visible mesh and for the collision shapes, so they always match.
    /// </summary>
    public static class Triangulator
    {
        const float Eps = 1e-9f;

        /// <summary>Appends the region's triangles. Indices refer to positions in <paramref name="verts"/>.</summary>
        public static void Triangulate(SliceRegion region, List<Vector2> verts, List<int> tris)
        {
            if (region.outer == null || region.outer.Length < 3) return;

            var poly = new List<Vector2>(PolygonMath.Oriented(region.outer, counterClockwise: true));

            var holes = new List<Vector2[]>();
            foreach (var h in region.holes)
                if (h != null && h.Length >= 3) holes.Add(PolygonMath.Oriented(h, counterClockwise: false));
            holes.Sort((a, b) => MaxX(b).CompareTo(MaxX(a)));
            foreach (var h in holes) Bridge(poly, h);

            EarClip(poly, verts, tris);
        }

        static float MaxX(Vector2[] pts)
        {
            float m = float.MinValue;
            foreach (var p in pts) if (p.x > m) m = p.x;
            return m;
        }

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        static void Bridge(List<Vector2> poly, Vector2[] hole)
        {
            // M = right-most hole vertex.
            int mi = 0;
            for (int i = 1; i < hole.Length; i++)
                if (hole[i].x > hole[mi].x || (hole[i].x == hole[mi].x && hole[i].y < hole[mi].y)) mi = i;
            Vector2 m = hole[mi];

            // Shoot a ray from M towards +x and find the closest outline edge it hits.
            int n = poly.Count, edge = -1;
            float bestX = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = poly[i], b = poly[(i + 1) % n];
                if ((a.y - m.y) * (b.y - m.y) > 0f) continue; // edge is entirely above or below the ray
                if (a.y == b.y) continue; // horizontal edge: its endpoints are found through the neighbouring edges
                float x = a.x + (m.y - a.y) * (b.x - a.x) / (b.y - a.y);
                if (x >= m.x && x < bestX)
                {
                    bestX = x;
                    edge = i;
                }
            }

            int pIdx;
            if (edge < 0)
            {
                // Shouldn't happen for a hole that is really inside; fall back to the nearest vertex.
                pIdx = 0;
                for (int i = 1; i < n; i++)
                    if ((poly[i] - m).sqrMagnitude < (poly[pIdx] - m).sqrMagnitude) pIdx = i;
            }
            else
            {
                int ia = edge, ib = (edge + 1) % n;
                Vector2 hit = new Vector2(bestX, m.y);
                pIdx = poly[ia].x > poly[ib].x ? ia : ib;

                if ((poly[ia] - hit).sqrMagnitude < 1e-12f) pIdx = ia;
                else if ((poly[ib] - hit).sqrMagnitude < 1e-12f) pIdx = ib;
                else
                {
                    // A reflex vertex inside triangle (M, hit, P) could block the view of P from M.
                    // If there is one, bridge to the one with the smallest angle from the ray instead.
                    Vector2 p = poly[pIdx];
                    float bestAngle = float.MaxValue, bestDist = float.MaxValue;
                    int chosen = pIdx;
                    for (int i = 0; i < n; i++)
                    {
                        if (i == pIdx) continue;
                        Vector2 v = poly[i];
                        if (!IsReflex(poly, i)) continue;
                        if (!InTriangle(v, m, hit, p) && !InTriangle(v, m, p, hit)) continue;
                        Vector2 d = v - m;
                        float angle = Mathf.Atan2(Mathf.Abs(d.y), d.x);
                        float dist = d.sqrMagnitude;
                        if (angle < bestAngle - 1e-6f || (Mathf.Abs(angle - bestAngle) <= 1e-6f && dist < bestDist))
                        {
                            bestAngle = angle;
                            bestDist = dist;
                            chosen = i;
                        }
                    }
                    pIdx = chosen;
                }
            }

            pIdx = PickInstanceFacing(poly, pIdx, m);

            // poly[..P] + hole starting and ending at M + P again + poly[P+1..]
            var merged = new List<Vector2>(n + hole.Length + 2);
            for (int i = 0; i <= pIdx; i++) merged.Add(poly[i]);
            for (int k = 0; k <= hole.Length; k++) merged.Add(hole[(mi + k) % hole.Length]);
            merged.Add(poly[pIdx]);
            for (int i = pIdx + 1; i < n; i++) merged.Add(poly[i]);
            poly.Clear();
            poly.AddRange(merged);
        }

        /// <summary>
        /// After earlier bridges, the same point can appear more than once in the outline. Bridging from the
        /// wrong copy makes the outline cross itself, so pick the copy whose corner opens towards M.
        /// </summary>
        static int PickInstanceFacing(List<Vector2> poly, int pIdx, Vector2 m)
        {
            Vector2 p = poly[pIdx];
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                if ((poly[i] - p).sqrMagnitude > 1e-12f) continue;
                if (CornerFaces(poly, i, m)) return i;
            }
            return pIdx;
        }

        /// <summary>Is direction (target - poly[i]) inside the polygon's interior angle at corner i?</summary>
        static bool CornerFaces(List<Vector2> poly, int i, Vector2 target)
        {
            int n = poly.Count;
            Vector2 a = poly[(i - 1 + n) % n], v = poly[i], c = poly[(i + 1) % n];
            Vector2 d = target - v, toNext = c - v, toPrev = a - v;
            bool convex = Cross(v - a, c - v) > 0f;
            bool afterNext = Cross(toNext, d) >= 0f;  // counter-clockwise from the outgoing edge
            bool beforePrev = Cross(d, toPrev) >= 0f; // clockwise from the incoming edge
            return convex ? afterNext && beforePrev : afterNext || beforePrev;
        }

        static bool IsReflex(List<Vector2> poly, int i)
        {
            int n = poly.Count;
            Vector2 a = poly[(i - 1 + n) % n], b = poly[i], c = poly[(i + 1) % n];
            return Cross(b - a, c - b) < 0f;
        }

        // Inclusive point-in-triangle for a counter-clockwise triangle.
        static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            return Cross(b - a, p - a) >= -Eps && Cross(c - b, p - b) >= -Eps && Cross(a - c, p - c) >= -Eps;
        }

        static void EarClip(List<Vector2> poly, List<Vector2> verts, List<int> tris)
        {
            int baseIndex = verts.Count;
            verts.AddRange(poly);

            var idx = new List<int>(poly.Count);
            for (int i = 0; i < poly.Count; i++) idx.Add(i);

            int cursor = 0, sinceLastClip = 0;
            while (idx.Count > 3)
            {
                int count = idx.Count;
                if (sinceLastClip > count)
                {
                    // Stuck (numerical edge case): drop a degenerate corner, or force-clip a convex one.
                    if (!ForceProgress(poly, idx, tris, baseIndex)) break;
                    sinceLastClip = 0;
                    continue;
                }

                cursor %= count;
                int ip = idx[(cursor - 1 + count) % count], ic = idx[cursor], inx = idx[(cursor + 1) % count];
                if (IsEar(poly, idx, ip, ic, inx))
                {
                    AddTri(tris, baseIndex, ip, ic, inx);
                    idx.RemoveAt(cursor);
                    cursor = (cursor - 1 + idx.Count) % idx.Count; // the previous corner may now be an ear
                    sinceLastClip = 0;
                }
                else
                {
                    cursor++;
                    sinceLastClip++;
                }
            }

            if (idx.Count == 3 && Cross(poly[idx[1]] - poly[idx[0]], poly[idx[2]] - poly[idx[1]]) > Eps)
                AddTri(tris, baseIndex, idx[0], idx[1], idx[2]);
        }

        static bool IsEar(List<Vector2> poly, List<int> idx, int ip, int ic, int inx)
        {
            Vector2 a = poly[ip], b = poly[ic], c = poly[inx];
            if (Cross(b - a, c - b) <= Eps) return false; // reflex or flat corner

            foreach (int j in idx)
            {
                if (j == ip || j == ic || j == inx) continue;
                Vector2 p = poly[j];
                if (p == a || p == b || p == c) continue; // duplicate point from a bridge
                if (InTriangle(p, a, b, c)) return false;
            }
            return true;
        }

        static bool ForceProgress(List<Vector2> poly, List<int> idx, List<int> tris, int baseIndex)
        {
            int count = idx.Count;
            for (int i = 0; i < count; i++)
            {
                Vector2 a = poly[idx[(i - 1 + count) % count]], b = poly[idx[i]], c = poly[idx[(i + 1) % count]];
                if (Mathf.Abs(Cross(b - a, c - b)) <= Eps) { idx.RemoveAt(i); return true; }
            }
            for (int i = 0; i < count; i++)
            {
                int ip = idx[(i - 1 + count) % count], ic = idx[i], inx = idx[(i + 1) % count];
                if (Cross(poly[ic] - poly[ip], poly[inx] - poly[ic]) > Eps)
                {
                    AddTri(tris, baseIndex, ip, ic, inx);
                    idx.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        static void AddTri(List<int> tris, int baseIndex, int a, int b, int c)
        {
            tris.Add(baseIndex + a);
            tris.Add(baseIndex + b);
            tris.Add(baseIndex + c);
        }
    }
}
