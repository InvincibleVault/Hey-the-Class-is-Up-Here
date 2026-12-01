using System.Collections.Generic;
using UnityEngine;

namespace SliceGame.World3D
{
    /// <summary>
    /// Closed triangle meshes matching Unity's primitive colliders, used for slicing:
    /// a unit cube (BoxCollider) and a sphere of radius 0.5 (SphereCollider).
    /// </summary>
    public static class ColliderMeshes
    {
        public static readonly Vector3[] CubeVerts =
        {
            new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(0.5f, -0.5f, -0.5f),
            new Vector3(0.5f, 0.5f, -0.5f),   new Vector3(-0.5f, 0.5f, -0.5f),
            new Vector3(-0.5f, -0.5f, 0.5f),  new Vector3(0.5f, -0.5f, 0.5f),
            new Vector3(0.5f, 0.5f, 0.5f),    new Vector3(-0.5f, 0.5f, 0.5f),
        };

        public static readonly int[] CubeTris =
        {
            0, 2, 1, 0, 3, 2, // -Z
            4, 5, 6, 4, 6, 7, // +Z
            0, 1, 5, 0, 5, 4, // -Y
            3, 7, 6, 3, 6, 2, // +Y
            0, 4, 7, 0, 7, 3, // -X
            1, 2, 6, 1, 6, 5, // +X
        };

        public static readonly Vector3[] SphereVerts;
        public static readonly int[] SphereTris;

        static ColliderMeshes()
        {
            const int segments = 32, rings = 16;
            var v = new List<Vector3>();
            var t = new List<int>();
            for (int r = 0; r <= rings; r++)
            {
                float phi = Mathf.PI * r / rings; // 0 at the top, PI at the bottom
                for (int s = 0; s <= segments; s++)
                {
                    float theta = 2f * Mathf.PI * s / segments;
                    v.Add(0.5f * new Vector3(Mathf.Sin(phi) * Mathf.Cos(theta), Mathf.Cos(phi), Mathf.Sin(phi) * Mathf.Sin(theta)));
                }
            }
            int row = segments + 1;
            for (int r = 0; r < rings; r++)
                for (int s = 0; s < segments; s++)
                {
                    int a = r * row + s, b = a + row, c = b + 1, d = a + 1;
                    t.AddRange(new[] { a, b, c, a, c, d });
                }
            SphereVerts = v.ToArray();
            SphereTris = t.ToArray();
        }
    }
}
