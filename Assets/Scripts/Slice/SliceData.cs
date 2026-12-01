using System;
using System.Collections.Generic;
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
    public class SliceRegion
    {
        public Vector2[] outer;                               // counter-clockwise
        public List<Vector2[]> holes = new List<Vector2[]>(); // clockwise
    }

    /// <summary>The cross-section of one 3D object.</summary>
    [Serializable]
    public class SliceShape
    {
        public int id;       // the same 3D object always has the same id
        public int revision; // goes up whenever the shape changes
        public Color color = Color.white;
        public List<SliceRegion> regions = new List<SliceRegion>();
    }
}
