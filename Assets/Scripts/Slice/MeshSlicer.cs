using System.Collections.Generic;
using SliceGame.Contract;
using UnityEngine;

namespace SliceGame.World3D
{
    /// <summary>
    /// Cuts a triangle mesh with the slice plane and returns the cross-section outlines in plane metres.
    ///   1. Every vertex gets a signed distance to the plane.
    ///   2. Each triangle with vertices on both sides contributes one line segment.
    ///   3. Segments sharing endpoints are stitched into closed loops. Leftover open chains mean the mesh isn't watertight.
    /// </summary>
    public static class MeshSlicer
    {
        static readonly List<float> dist = new List<float>();
        static readonly List<Vector2> points = new List<Vector2>();
        static readonly Dictionary<long, int> pointIndex = new Dictionary<long, int>();
        static readonly List<(int a, int b)> segments = new List<(int, int)>();
        static readonly List<List<int>> nodeSegments = new List<List<int>>();
        static readonly List<bool> used = new List<bool>();

        /// <param name="verts">Cached mesh.vertices (local space).</param>
        /// <param name="tris">Cached mesh.triangles.</param>
        /// <param name="localToWorld">The object's transform.localToWorldMatrix.</param>
        /// <returns>Number of open chains found (0 for a watertight mesh).</returns>
        public static int Slice(Vector3[] verts, int[] tris, Matrix4x4 localToWorld, PlaneFrame plane,
                                List<List<Vector2>> closedLoops, float weld = 1e-4f, float minLoopArea = 1e-5f)
        {
            closedLoops.Clear();
            points.Clear();
            pointIndex.Clear();
            segments.Clear();

            // Signed distance in world metres from LOCAL vertices: d(v) = (Mᵀn)·v + n·(t − o)
            Vector3 n = plane.normal;
            Vector3 nLocal = localToWorld.transpose.MultiplyVector(n);
            Vector3 t = localToWorld.GetColumn(3);
            float c = Vector3.Dot(n, t - plane.origin);

            dist.Clear();
            const float onPlaneBias = 1e-6f;
            for (int i = 0; i < verts.Length; i++)
            {
                float d = Vector3.Dot(nLocal, verts[i]) + c;
                if (d > -onPlaneBias && d < onPlaneBias) d = onPlaneBias; // removes the "vertex exactly on plane" cases
                dist.Add(d);
            }

            float invWeld = 1f / weld;
            for (int i = 0; i < tris.Length; i += 3)
            {
                int a = tris[i], b = tris[i + 1], cc = tris[i + 2];
                bool pa = dist[a] > 0, pb = dist[b] > 0, pc = dist[cc] > 0;
                if (pa == pb && pb == pc) continue;

                int p0 = -1, p1 = -1;
                if (pa != pb) Assign(ref p0, ref p1, EdgePoint(a, b, verts, localToWorld, plane, invWeld));
                if (pb != pc) Assign(ref p0, ref p1, EdgePoint(b, cc, verts, localToWorld, plane, invWeld));
                if (pc != pa) Assign(ref p0, ref p1, EdgePoint(cc, a, verts, localToWorld, plane, invWeld));
                if (p0 >= 0 && p1 >= 0 && p0 != p1) segments.Add((p0, p1));
            }

            if (segments.Count == 0) return 0;
            return BuildLoops(closedLoops, weld, minLoopArea);
        }

        static void Assign(ref int p0, ref int p1, int idx)
        {
            if (p0 < 0) p0 = idx; else p1 = idx;
        }

        static int EdgePoint(int i, int j, Vector3[] verts, Matrix4x4 m, PlaneFrame plane, float invWeld)
        {
            // Always interpolate negative -> positive so both triangles sharing an edge get bit-identical points.
            if (dist[i] > 0) { int tmp = i; i = j; j = tmp; }
            float di = dist[i], dj = dist[j];
            Vector3 local = verts[i] + (verts[j] - verts[i]) * (di / (di - dj));
            Vector2 p = plane.WorldToPlane(m.MultiplyPoint3x4(local));

            long key = ((long)Mathf.RoundToInt(p.x * invWeld) << 32) ^ (uint)Mathf.RoundToInt(p.y * invWeld);
            if (!pointIndex.TryGetValue(key, out int idx))
            {
                idx = points.Count;
                points.Add(p);
                pointIndex.Add(key, idx);
            }
            return idx;
        }

        static int BuildLoops(List<List<Vector2>> closedLoops, float weld, float minLoopArea)
        {
            while (nodeSegments.Count < points.Count) nodeSegments.Add(new List<int>(2));
            for (int i = 0; i < points.Count; i++) nodeSegments[i].Clear();
            used.Clear();
            for (int s = 0; s < segments.Count; s++)
            {
                nodeSegments[segments[s].a].Add(s);
                nodeSegments[segments[s].b].Add(s);
                used.Add(false);
            }

            int openChains = 0;

            // Dead ends (odd number of segments) only happen on non-watertight meshes. Consume those chains first.
            for (int node = 0; node < points.Count; node++)
            {
                if ((nodeSegments[node].Count & 1) == 0) continue;
                while (HasUnused(node)) { Walk(node, out _); openChains++; }
            }

            for (int s = 0; s < segments.Count; s++)
            {
                if (used[s]) continue;
                var loop = Walk(segments[s].a, out bool closed);
                if (!closed) { openChains++; continue; }
                Simplify(loop, weld);
                if (loop.Count >= 3 && Mathf.Abs(PolygonMath.SignedArea(loop)) >= minLoopArea) closedLoops.Add(loop);
            }
            return openChains;
        }

        static bool HasUnused(int node)
        {
            foreach (int s in nodeSegments[node]) if (!used[s]) return true;
            return false;
        }

        static List<Vector2> Walk(int start, out bool closed)
        {
            var result = new List<Vector2> { points[start] };
            int node = start;
            closed = false;
            while (true)
            {
                int next = -1;
                foreach (int s in nodeSegments[node])
                {
                    if (used[s]) continue;
                    used[s] = true;
                    next = segments[s].a == node ? segments[s].b : segments[s].a;
                    break;
                }
                if (next < 0) break;
                if (next == start) { closed = true; break; }
                result.Add(points[next]);
                node = next;
            }
            return result;
        }

        /// <summary>Removes duplicate and collinear points (flat faces made of many triangles produce lots of them).</summary>
        static void Simplify(List<Vector2> loop, float tolerance)
        {
            bool removed = true;
            while (removed && loop.Count > 3)
            {
                removed = false;
                for (int i = 0; i < loop.Count && loop.Count > 3; i++)
                {
                    Vector2 prev = loop[(i - 1 + loop.Count) % loop.Count];
                    Vector2 cur = loop[i];
                    Vector2 next = loop[(i + 1) % loop.Count];
                    Vector2 e = next - prev;
                    float len = e.magnitude;
                    float offLine = len > 1e-9f ? Mathf.Abs(e.x * (cur.y - prev.y) - e.y * (cur.x - prev.x)) / len : 0f;
                    if (offLine < tolerance || (cur - prev).sqrMagnitude < tolerance * tolerance)
                    {
                        loop.RemoveAt(i);
                        i--;
                        removed = true;
                    }
                }
            }
        }
    }
}
