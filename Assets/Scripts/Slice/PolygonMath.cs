using System.Collections.Generic;
using UnityEngine;

namespace SliceGame.Contract
{
    /// <summary>Small polygon helpers shared by both sides.</summary>
    public static class PolygonMath
    {
        /// <summary>Positive for counter-clockwise, negative for clockwise.</summary>
        public static float SignedArea(IList<Vector2> poly)
        {
            float a = 0f;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                a += poly[j].x * poly[i].y - poly[i].x * poly[j].y;
            return a * 0.5f;
        }

        public static bool PointInPolygon(Vector2 p, IList<Vector2> poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                Vector2 a = poly[i], b = poly[j];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>
        /// Turns a flat list of closed outlines into regions (outer outline + holes), using nesting depth:
        /// an outline inside an even number of others is an outer; inside an odd number, it's a hole of the
        /// smallest outline around it. A torus sliced through its middle gives one ring (outer + hole);
        /// sliced lengthwise it gives two separate outers.
        /// Output: outers counter-clockwise, holes clockwise.
        /// </summary>
        public static List<SliceRegion> BuildRegions(List<List<Vector2>> loops)
        {
            int n = loops.Count;
            var area = new float[n];
            var depth = new int[n];
            var parent = new int[n];

            for (int i = 0; i < n; i++) area[i] = Mathf.Abs(SignedArea(loops[i]));

            for (int i = 0; i < n; i++)
            {
                parent[i] = -1;
                Vector2 probe = loops[i][0];
                for (int j = 0; j < n; j++)
                {
                    if (i == j || area[j] <= area[i]) continue; // only bigger outlines can contain this one
                    if (!PointInPolygon(probe, loops[j])) continue;
                    depth[i]++;
                    if (parent[i] < 0 || area[j] < area[parent[i]]) parent[i] = j; // smallest container
                }
            }

            var regions = new List<SliceRegion>();
            var regionOf = new Dictionary<int, SliceRegion>();
            for (int i = 0; i < n; i++)
            {
                if ((depth[i] & 1) != 0) continue;
                var r = new SliceRegion { outer = Oriented(loops[i], counterClockwise: true) };
                regions.Add(r);
                regionOf[i] = r;
            }
            for (int i = 0; i < n; i++)
            {
                if ((depth[i] & 1) == 0) continue;
                if (parent[i] >= 0 && regionOf.TryGetValue(parent[i], out var r))
                    r.holes.Add(Oriented(loops[i], counterClockwise: false));
            }
            return regions;
        }

        public static Vector2[] Oriented(IList<Vector2> loop, bool counterClockwise)
        {
            var arr = new Vector2[loop.Count];
            for (int i = 0; i < arr.Length; i++) arr[i] = loop[i];
            if ((SignedArea(arr) > 0) != counterClockwise) System.Array.Reverse(arr);
            return arr;
        }
    }
}
