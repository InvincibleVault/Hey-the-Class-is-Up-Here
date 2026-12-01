using UnityEngine;

namespace SliceGame.World3D
{
    /// <summary>Plain-math snapshot of the plane: position plus its right/up/normal axes.</summary>
    public struct PlaneFrame
    {
        public Vector3 origin, right, up, normal;

        public PlaneFrame(Vector3 origin, Vector3 right, Vector3 up, Vector3 normal)
        {
            this.origin = origin; this.right = right; this.up = up; this.normal = normal;
        }

        public Vector2 WorldToPlane(Vector3 world)
        {
            Vector3 d = world - origin;
            return new Vector2(Vector3.Dot(d, right), Vector3.Dot(d, up));
        }

        public Vector3 PlaneToWorld(Vector2 p) => origin + right * p.x + up * p.y;
        public float SignedDistance(Vector3 world) => Vector3.Dot(world - origin, normal);
    }
}
