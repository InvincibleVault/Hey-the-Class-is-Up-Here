using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace SliceGame.Contract
{
    // The data passed from the 3D side (SlicePanel) to the 2D side (SliceReceiver2D).
    // Plain data only, so it could later be sent over a network unchanged.
    //
    // Positions are NORMALISED panel coordinates: (0,0) is the centre of the panel,
    // x and y run from -0.5 to 0.5 across its width and height. The 2D side maps them
    // onto whatever area its camera shows.

    /// <summary>One filled area of a cross-section: an outer outline plus any holes inside it.</summary>
    [Serializable]
    public class SliceRegion : INetworkSerializable
    {
        public Vector2[] outer;                               // counter-clockwise
        public List<Vector2[]> holes = new List<Vector2[]>(); // clockwise

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            Vector2[] safeOuter = outer ?? Array.Empty<Vector2>();
            serializer.SerializeValue(ref safeOuter);
            if (serializer.IsReader) outer = safeOuter;

            int holeCount = holes != null ? holes.Count : 0;
            serializer.SerializeValue(ref holeCount);

            if (serializer.IsReader)
            {
                holes ??= new List<Vector2[]>(holeCount);
                holes.Clear();
                for (int i = 0; i < holeCount; i++)
                {
                    Vector2[] hole = Array.Empty<Vector2>();
                    serializer.SerializeValue(ref hole);
                    holes.Add(hole);
                }
            }
            else
            {
                for (int i = 0; i < holeCount; i++)
                {
                    Vector2[] hole = holes[i] ?? Array.Empty<Vector2>();
                    serializer.SerializeValue(ref hole);
                }
            }
        }
    }

    /// <summary>The cross-section of one 3D object.</summary>
    [Serializable]
    public class SliceShape : INetworkSerializable
    {
        public int id;       // the same 3D object always has the same id
        public int revision; // goes up whenever the shape changes
        public Color color = Color.white;
        public List<SliceRegion> regions = new List<SliceRegion>();

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref id);
            serializer.SerializeValue(ref revision);
            serializer.SerializeValue(ref color);

            int regionCount = regions != null ? regions.Count : 0;
            serializer.SerializeValue(ref regionCount);

            if (serializer.IsReader)
            {
                regions ??= new List<SliceRegion>(regionCount);
                regions.Clear();
                for (int i = 0; i < regionCount; i++)
                {
                    var region = new SliceRegion();
                    region.NetworkSerialize(serializer);
                    regions.Add(region);
                }
            }
            else
            {
                for (int i = 0; i < regionCount; i++)
                {
                    SliceRegion region = regions[i] ?? new SliceRegion();
                    region.NetworkSerialize(serializer);
                }
            }
        }
    }

    /// <summary>
    /// Delta packet sent from the 3D VR peer to the 2D peer: lists all currently
    /// active shape IDs plus only the shapes whose revision changed.
    /// </summary>
    public struct SliceSyncPacket : INetworkSerializable
    {
        public int[] activeIds;
        public SliceShape[] changedShapes;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            int[] ids = activeIds ?? Array.Empty<int>();
            serializer.SerializeValue(ref ids);
            if (serializer.IsReader) activeIds = ids;

            int changedCount = changedShapes != null ? changedShapes.Length : 0;
            serializer.SerializeValue(ref changedCount);

            if (serializer.IsReader)
            {
                changedShapes = new SliceShape[changedCount];
                for (int i = 0; i < changedCount; i++)
                {
                    var shape = new SliceShape();
                    shape.NetworkSerialize(serializer);
                    changedShapes[i] = shape;
                }
            }
            else
            {
                for (int i = 0; i < changedCount; i++)
                {
                    SliceShape shape = changedShapes[i] ?? new SliceShape();
                    shape.NetworkSerialize(serializer);
                }
            }
        }
    }

    /// <summary>Compact state of the 2D player sent to the 3D VR peer to mirror on its panel.</summary>
    public struct Player2DSyncState : INetworkSerializable
    {
        public Vector2 position;
        public bool flipX;
        public byte animState; // 0 = Idle, 1 = Run, 2 = Jump, 3 = Fall

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref position);
            serializer.SerializeValue(ref flipX);
            serializer.SerializeValue(ref animState);
        }
    }
}
