using System.Collections.Generic;
using SliceGame.Contract;
using SliceGame.Networking;
using SliceGame.World3D;
using UnityEngine;

/// <summary>
/// Goes on the VR display (the grabbable object that holds the Panel and the bars).
/// Every physics step it finds the 3D colliders crossing the Panel, works out their
/// cross-sections, and hands them to the SliceReceiver2D in the 2D scene, which turns
/// them into platforms.
///
/// Supported colliders: Box, Sphere and Mesh (Mesh needs Read/Write enabled on the model
/// in builds). Capsule and character controllers are ignored.
/// </summary>
[DefaultExecutionOrder(-50)]
public class SlicePanel : MonoBehaviour
{
    [Tooltip("The quad that shows the 2D game. Its local X/Y are the 2D game's right/up.")]
    public Transform screen;

    [Tooltip("Layers of 3D objects that become platforms when the panel cuts through them.")]
    public LayerMask sliceLayers = ~0;

    [Tooltip("The receiver in the 2D scene. Found automatically if left empty.")]
    public SliceReceiver2D receiver;

    class Entry
    {
        public SliceShape shape;
        public int revision;
        public Matrix4x4 objectMatrix;
        public Matrix4x4 panelMatrix;
    }

    readonly Dictionary<Collider, Entry> entries = new Dictionary<Collider, Entry>();
    int nextId = 1;
    readonly Dictionary<Mesh, (Vector3[] verts, int[] tris)> meshCache = new Dictionary<Mesh, (Vector3[], int[])>();
    readonly HashSet<Mesh> warnedMeshes = new HashSet<Mesh>();
    readonly List<SliceShape> output = new List<SliceShape>();
    readonly List<List<Vector2>> loops = new List<List<Vector2>>();
    readonly HashSet<Collider> seen = new HashSet<Collider>();
    readonly List<Collider> stale = new List<Collider>();

    void FixedUpdate()
    {
        if (screen == null) return;
        if (receiver == null)
        {
            receiver = FindAnyObjectByType<SliceReceiver2D>();
            if (receiver == null && (SliceNetworkSession.Instance == null || !SliceNetworkSession.Instance.IsConnectedToRemote))
                return; // neither local 2D scene nor remote 2D peer is ready yet
        }

        Vector3 s = screen.lossyScale;
        float width = Mathf.Abs(s.x), height = Mathf.Abs(s.y);
        var plane = new PlaneFrame(screen.position, screen.right, screen.up, screen.forward);
        Matrix4x4 panelMatrix = screen.localToWorldMatrix;

        // Every collider touching the panel's rectangle (a very thin box).
        Collider[] hits = Physics.OverlapBox(screen.position, new Vector3(width * 0.5f, height * 0.5f, 0.001f),
                                             screen.rotation, sliceLayers, QueryTriggerInteraction.Ignore);
        int count = hits.Length;

        output.Clear();
        seen.Clear();
        for (int i = 0; i < count; i++)
        {
            Collider c = hits[i];
            if (c.transform.IsChildOf(transform)) continue; // the display's own bars and panel
            if (!TryGetShape(c, out Vector3[] verts, out int[] tris, out Matrix4x4 m)) continue;

            seen.Add(c);
            if (!entries.TryGetValue(c, out Entry e))
            {
                e = new Entry { shape = new SliceShape { id = nextId++ } };
                entries.Add(c, e);
            }

            // Only re-slice when the object or the panel moved.
            if (e.revision == 0 || e.objectMatrix != m || e.panelMatrix != panelMatrix)
            {
                MeshSlicer.Slice(verts, tris, m, plane, loops);
                NormaliseAndClip(loops, width, height);
                List<SliceRegion> regions = PolygonMath.BuildRegions(loops);

                e.shape.regions = regions;
                e.shape.color = GetColor(c);
                e.shape.revision = ++e.revision;
                e.objectMatrix = m;
                e.panelMatrix = panelMatrix;
            }

            if (e.shape.regions.Count > 0) output.Add(e.shape);
        }

        stale.Clear();
        foreach (Collider key in entries.Keys) if (key == null || !seen.Contains(key)) stale.Add(key);
        foreach (Collider key in stale) entries.Remove(key);

        if (receiver != null) receiver.ApplySlices(output);
        if (SliceNetworkSession.Instance != null) SliceNetworkSession.Instance.PublishSlices(output);
    }

    bool TryGetShape(Collider c, out Vector3[] verts, out int[] tris, out Matrix4x4 m)
    {
        verts = null;
        tris = null;
        m = Matrix4x4.identity;

        switch (c)
        {
            case BoxCollider box:
                verts = ColliderMeshes.CubeVerts;
                tris = ColliderMeshes.CubeTris;
                m = c.transform.localToWorldMatrix * Matrix4x4.TRS(box.center, Quaternion.identity, box.size);
                return true;

            case SphereCollider sphere:
                Vector3 ls = c.transform.lossyScale;
                float radius = sphere.radius * Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.y), Mathf.Abs(ls.z));
                verts = ColliderMeshes.SphereVerts;
                tris = ColliderMeshes.SphereTris;
                m = Matrix4x4.TRS(c.transform.TransformPoint(sphere.center), c.transform.rotation, Vector3.one * (radius * 2f));
                return true;

            case MeshCollider meshCollider:
                Mesh mesh = meshCollider.sharedMesh;
                if (mesh == null) return false;
                if (!meshCache.TryGetValue(mesh, out var data))
                {
                    if (!mesh.isReadable)
                    {
                        if (warnedMeshes.Add(mesh))
                            Debug.LogWarning($"[SlicePanel] Mesh '{mesh.name}' on '{c.name}' isn't readable, so it can't become a platform. " +
                                             "Select the model, tick Read/Write in its import settings, and click Apply.", c);
                        return false;
                    }
                    data = (mesh.vertices, mesh.triangles);
                    meshCache.Add(mesh, data);
                }
                verts = data.verts;
                tris = data.tris;
                m = c.transform.localToWorldMatrix;
                return true;
        }
        return false;
    }

    // Converts loops from metres to -0.5..0.5 panel coordinates and cuts away anything
    // outside the panel, so big objects (floors, walls) don't become giant platforms.
    static void NormaliseAndClip(List<List<Vector2>> loops, float width, float height)
    {
        for (int i = loops.Count - 1; i >= 0; i--)
        {
            List<Vector2> loop = loops[i];
            for (int k = 0; k < loop.Count; k++) loop[k] = new Vector2(loop[k].x / width, loop[k].y / height);

            loop = ClipEdge(loop, 0, 0.5f, true);   // right edge
            loop = ClipEdge(loop, 0, -0.5f, false); // left edge
            loop = ClipEdge(loop, 1, 0.5f, true);   // top edge
            loop = ClipEdge(loop, 1, -0.5f, false); // bottom edge

            if (loop.Count < 3 || Mathf.Abs(PolygonMath.SignedArea(loop)) < 1e-6f) loops.RemoveAt(i);
            else loops[i] = loop;
        }
    }

    // Keeps the part of a polygon on one side of a line (Sutherland-Hodgman clipping).
    static List<Vector2> ClipEdge(List<Vector2> input, int axis, float limit, bool keepBelow)
    {
        var output = new List<Vector2>(input.Count + 4);
        for (int i = 0; i < input.Count; i++)
        {
            Vector2 cur = input[i];
            Vector2 prev = input[(i - 1 + input.Count) % input.Count];
            bool curIn = keepBelow ? cur[axis] <= limit : cur[axis] >= limit;
            bool prevIn = keepBelow ? prev[axis] <= limit : prev[axis] >= limit;
            if (curIn != prevIn)
            {
                float t = (limit - prev[axis]) / (cur[axis] - prev[axis]);
                output.Add(prev + (cur - prev) * t);
            }
            if (curIn) output.Add(cur);
        }
        return output;
    }

    static Color GetColor(Collider c)
    {
        Transform root = c.attachedRigidbody != null ? c.attachedRigidbody.transform : c.transform;
        Renderer r = root.GetComponentInChildren<Renderer>();
        if (r != null && r.sharedMaterial != null)
        {
            Material mat = r.sharedMaterial;
            if (mat.HasProperty("_BaseColor")) return mat.GetColor("_BaseColor");
            if (mat.HasProperty("_Color")) return mat.GetColor("_Color");
        }
        return new Color(0.8f, 0.8f, 0.8f, 1f);
    }
}