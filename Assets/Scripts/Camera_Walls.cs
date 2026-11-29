using UnityEngine;

public class CameraWalls : MonoBehaviour
{
    public bool top = true;
    public bool bottom = false;

    public int wallLayer = 0;

    public PhysicsMaterial2D wallMaterial;

    Camera cam;
    EdgeCollider2D leftEdge, rightEdge, topEdge, bottomEdge;
    float lastSize, lastAspect;

    void Start()
    {
        cam = GetComponent<Camera>();

        var walls = new GameObject("Camera Walls");
        walls.layer = wallLayer;
        walls.transform.SetParent(transform, false);
        var rb = walls.AddComponent<Rigidbody2D>();
        rb.bodyType = RigidbodyType2D.Kinematic;

        leftEdge = walls.AddComponent<EdgeCollider2D>();
        rightEdge = walls.AddComponent<EdgeCollider2D>();
        topEdge = walls.AddComponent<EdgeCollider2D>();
        bottomEdge = walls.AddComponent<EdgeCollider2D>();

        leftEdge.sharedMaterial = wallMaterial;
        rightEdge.sharedMaterial = wallMaterial;
        topEdge.sharedMaterial = wallMaterial;
        bottomEdge.sharedMaterial = wallMaterial;
    }

    void Update()
    {
        if (cam.orthographicSize == lastSize && cam.aspect == lastAspect) return;
        lastSize = cam.orthographicSize;
        lastAspect = cam.aspect;

        float h = cam.orthographicSize;
        float w = h * cam.aspect;
        Vector2 bl = new Vector2(-w, -h), tl = new Vector2(-w, h),
                tr = new Vector2(w, h), br = new Vector2(w, -h);

        leftEdge.points = new[] { bl, tl };
        rightEdge.points = new[] { br, tr };
        topEdge.points = new[] { tl, tr };
        bottomEdge.points = new[] { bl, br };
        topEdge.enabled = top;
        bottomEdge.enabled = bottom;
    }
}
