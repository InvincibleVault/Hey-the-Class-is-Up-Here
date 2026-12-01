using System.Collections.Generic;
using SliceGame.Contract;
using SliceGame.TwoD;
using UnityEngine;

/// <summary>
/// Goes on 2D_World in the 2D scene. Turns the cross-sections sent by SlicePanel into
/// platforms: a coloured mesh you can see and a collider the player can stand on.
/// Whenever the platforms change, it makes sure they never end up inside the player:
/// the player is pushed out, or moved to the nearest free spot if it was buried.
/// </summary>
public class SliceReceiver2D : MonoBehaviour
{
    [Tooltip("The camera whose view is shown on the VR panel (Screen_Camera).")]
    public Camera viewCamera;

    [Tooltip("Material for the platforms, using the Sprite-Unlit-Default shader. The colour comes from the 3D object.")]
    public Material sliceMaterial;

    [Tooltip("Layer the platforms go on. Use your Ground layer so the player can jump off them.")]
    public string sliceLayerName = "Ground";

    [Tooltip("Draw order of the platforms relative to other sprites.")]
    public int sortingOrder = 0;

    [Tooltip("The 2D player. Platforms are never allowed to overlap it.")]
    public Player player;

    [Tooltip("Pushes bigger than this (units) mean the player was buried; it's moved to the nearest free spot instead.")]
    public float maxPush = 1f;

    class Shape
    {
        public GameObject go;
        public Mesh mesh;
        public CustomCollider2D col;
        public int revision = -1;
    }

    readonly Dictionary<int, Shape> shapes = new Dictionary<int, Shape>();
    readonly HashSet<int> seen = new HashSet<int>();
    readonly List<int> remove = new List<int>();
    readonly List<Vector2> verts = new List<Vector2>();
    readonly List<int> tris = new List<int>();
    readonly List<Vector2> triangle = new List<Vector2>(3);
    readonly List<Collider2D> overlaps = new List<Collider2D>();
    readonly PhysicsShapeGroup2D group = new PhysicsShapeGroup2D();

    Transform container;
    int layer;
    Rigidbody2D playerBody;
    Collider2D playerCollider;
    Vector4 lastView;

    void Awake()
    {
        layer = LayerMask.NameToLayer(sliceLayerName);
        if (layer < 0)
        {
            Debug.LogWarning($"[SliceReceiver2D] No layer called '{sliceLayerName}'. Platforms will use Default.", this);
            layer = 0;
        }

        var go = new GameObject("Slices") { layer = layer };
        container = go.transform;
        container.SetParent(transform, false);
        var body = go.AddComponent<Rigidbody2D>();
        body.bodyType = RigidbodyType2D.Kinematic; // colliders that change often should belong to a kinematic body

        if (player != null)
        {
            playerBody = player.GetComponent<Rigidbody2D>();
            playerCollider = player.GetComponent<Collider2D>();
        }
    }

    public void ApplySlices(List<SliceShape> incoming)
    {
        if (viewCamera == null) return;

        // The area the panel shows, in the container's coordinates.
        Vector2 centre = container.InverseTransformPoint(viewCamera.transform.position);
        float viewH = viewCamera.orthographicSize * 2f;
        float viewW = viewH * viewCamera.aspect;
        var view = new Vector4(centre.x, centre.y, viewW, viewH);
        bool viewChanged = view != lastView;
        lastView = view;

        bool changed = false;
        seen.Clear();
        foreach (SliceShape s in incoming)
        {
            seen.Add(s.id);
            if (!shapes.TryGetValue(s.id, out Shape sh))
            {
                sh = CreateShape(s.id);
                shapes.Add(s.id, sh);
            }
            if (sh.revision != s.revision || viewChanged)
            {
                Build(sh, s, centre, viewW, viewH);
                changed = true;
            }
        }

        remove.Clear();
        foreach (int id in shapes.Keys) if (!seen.Contains(id)) remove.Add(id);
        foreach (int id in remove)
        {
            Destroy(shapes[id].mesh);
            Destroy(shapes[id].go);
            shapes.Remove(id);
        }

        if (changed) KeepPlayerOutside();
    }

    Shape CreateShape(int id)
    {
        var go = new GameObject("Slice " + id) { layer = layer };
        go.transform.SetParent(container, false);
        var mesh = new Mesh { name = "Slice " + id };
        mesh.MarkDynamic();
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = sliceMaterial;
        mr.sortingOrder = sortingOrder;
        var col = go.AddComponent<CustomCollider2D>();
        return new Shape { go = go, mesh = mesh, col = col };
    }

    void Build(Shape sh, SliceShape s, Vector2 centre, float viewW, float viewH)
    {
        sh.revision = s.revision;

        verts.Clear();
        tris.Clear();
        foreach (SliceRegion region in s.regions) Triangulator.Triangulate(region, verts, tris);
        for (int i = 0; i < verts.Count; i++)
            verts[i] = new Vector2(centre.x + verts[i].x * viewW, centre.y + verts[i].y * viewH);

        // Collision: one small convex polygon per triangle (skipping slivers, which 2D physics rejects).
        group.Clear();
        for (int i = 0; i < tris.Count; i += 3)
        {
            Vector2 a = verts[tris[i]], b = verts[tris[i + 1]], c = verts[tris[i + 2]];
            float area = 0.5f * ((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));
            if (area < 0.0005f) continue;
            if ((b - a).sqrMagnitude < 0.0001f || (c - b).sqrMagnitude < 0.0001f || (a - c).sqrMagnitude < 0.0001f) continue;
            triangle.Clear();
            triangle.Add(a); triangle.Add(b); triangle.Add(c);
            group.AddPolygon(triangle);
        }
        sh.col.SetCustomShapes(group);

        // Visible mesh, coloured like the 3D object.
        var v3 = new Vector3[verts.Count];
        var colors = new Color[verts.Count];
        for (int i = 0; i < verts.Count; i++)
        {
            v3[i] = verts[i];
            colors[i] = s.color;
        }
        var t = new int[tris.Count];
        for (int i = 0; i < tris.Count; i += 3) { t[i] = tris[i]; t[i + 1] = tris[i + 2]; t[i + 2] = tris[i + 1]; }
        sh.mesh.Clear();
        sh.mesh.vertices = v3;
        sh.mesh.colors = colors;
        sh.mesh.triangles = t;
        sh.mesh.RecalculateBounds();
    }

    // ---------- keeping the player out of the platforms ----------

    void KeepPlayerOutside()
    {
        if (playerBody == null || playerCollider == null) return;
        if (player != null && player.IsNetworkMirror) return;

        var filter = new ContactFilter2D { useTriggers = false };
        filter.SetLayerMask(Physics2D.GetLayerCollisionMask(player.gameObject.layer) | (1 << layer));

        Vector2 start = playerBody.position;
        float total = 0f;
        Vector2 lastPush = Vector2.zero;
        for (int iter = 0; iter < 4; iter++)
        {
            Vector2 push = Vector2.zero;
            int n = playerCollider.Overlap(filter, overlaps);
            for (int i = 0; i < n; i++)
            {
                if (overlaps[i] == playerCollider) continue;
                ColliderDistance2D d = playerCollider.Distance(overlaps[i]);
                if (d.isValid && d.isOverlapped) push += d.pointB - d.pointA;
            }
            if (push.sqrMagnitude < 1e-8f) break;
            MovePlayer(playerBody.position + push);
            total += push.magnitude;
            lastPush = push;
        }

        if (total > maxPush || IsOverlapping(filter))
        {
            if (TryFindFreeSpot(start, filter, out Vector2 free)) MovePlayer(free);
            else MovePlayer(start); // nowhere fits right now; try again next time the platforms change
            return;
        }

        // Pushed up by a rising platform: stop falling so the player rides it instead of bouncing.
        if (lastPush.y > 0f && playerBody.linearVelocity.y < 0f)
            playerBody.linearVelocity = new Vector2(playerBody.linearVelocity.x, 0f);
    }

    bool IsOverlapping(ContactFilter2D filter)
    {
        int n = playerCollider.Overlap(filter, overlaps);
        for (int i = 0; i < n; i++) if (overlaps[i] != playerCollider) return true;
        return false;
    }

    bool TryFindFreeSpot(Vector2 from, ContactFilter2D filter, out Vector2 spot)
    {
        const float step = 0.25f, maxRadius = 10f;
        const int directions = 16;
        for (float r = step; r <= maxRadius; r += step)
        {
            for (int i = 0; i < directions; i++)
            {
                // Straight up first, then alternating left and right of it.
                int k = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1);
                float angle = (90f + k * (360f / directions)) * Mathf.Deg2Rad;
                Vector2 p = from + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * r;
                MovePlayer(p);
                if (!IsOverlapping(filter)) { spot = p; return true; }
            }
        }
        spot = from;
        return false;
    }

    void MovePlayer(Vector2 p)
    {
        playerBody.position = p;
        Vector3 t = player.transform.position;
        player.transform.position = new Vector3(p.x, p.y, t.z);
    }
}
