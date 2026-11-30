using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Turns a 1m x 1m x 10cm rectangular prism into a snap-to-floor tile.
/// Snaps X/Z to a 1-meter grid, snaps yaw to 90-degree increments, and snaps Y
/// flush onto the floor or stacked on top of existing FloorSnapTiles.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(XRGrabInteractable))]
public class FloorSnapTile : MonoBehaviour
{
    [Header("Tile Dimensions (Meters)")]
    [Tooltip("Exact physical dimensions of the rectangular prism tile in meters (1m x 0.10m x 1m).")]
    [SerializeField] private Vector3 tileSize = new Vector3(1f, 0.1f, 1f);

    [Header("Grid & Floor Snapping")]
    [Tooltip("Horizontal snap spacing in meters (1.0 matches a 1m x 1m tile).")]
    [SerializeField] private float gridSizeXZ = 1f;

    [Tooltip("Horizontal grid origin offset in meters. (0.5, 0.5) aligns tile edges to integer meter lines.")]
    [SerializeField] private Vector2 gridOffsetXZ = new Vector2(0.5f, 0.5f);

    [Tooltip("Yaw snap increment in degrees when placing tiles.")]
    [SerializeField] private float rotationSnapDegrees = 90f;

    [Tooltip("Layers considered as valid floor or stack surfaces.")]
    [SerializeField] private LayerMask snapLayerMask = ~0;

    [Tooltip("Fallback floor Y height if no surface collider is hit beneath the tile.")]
    [SerializeField] private float fallbackFloorY = -0.03f;

    [Tooltip("How far above the tile's current Y to start the downward surface raycast.")]
    [SerializeField] private float raycastStartOffset = 0.35f;

    [Tooltip("Maximum downward distance to search for a floor or tile surface.")]
    [SerializeField] private float maxRaycastDistance = 20f;

    [Tooltip("Minimum surface normal Y required to count as a horizontal floor surface.")]
    [SerializeField] private float minSurfaceNormalY = 0.7f;

    [Header("Behavior")]
    [Tooltip("Automatically snap to the floor grid cell immediately when spawned.")]
    [SerializeField] private bool snapOnSpawn = true;

    [Tooltip("Automatically snap to the floor grid cell when released after grabbing.")]
    [SerializeField] private bool snapOnRelease = true;

    [Tooltip("Lock the Rigidbody as kinematic after snapping so placed floor tiles stay firm.")]
    [SerializeField] private bool lockKinematicOnSnap = true;

    [Header("Placement Preview")]
    [Tooltip("Show a translucent ghost preview on the floor while holding the tile.")]
    [SerializeField] private bool showGhostPreview = true;

    [Tooltip("Color and transparency of the placement ghost preview.")]
    [SerializeField] private Color previewColor = new Color(0.15f, 0.85f, 1f, 0.35f);

    private XRGrabInteractable m_GrabInteractable;
    private Rigidbody m_Rigidbody;
    private GameObject m_PreviewGhost;
    private Material m_PreviewMaterial;
    private readonly RaycastHit[] m_HitBuffer = new RaycastHit[16];

    public Vector3 TileSize => tileSize;

    private void Awake()
    {
        m_GrabInteractable = GetComponent<XRGrabInteractable>();
        m_Rigidbody = GetComponent<Rigidbody>();
    }

    private void OnEnable()
    {
        if (m_GrabInteractable != null)
        {
            m_GrabInteractable.selectEntered.AddListener(OnSelectEntered);
            m_GrabInteractable.selectExited.AddListener(OnSelectExited);
        }
    }

    private void OnDisable()
    {
        if (m_GrabInteractable != null)
        {
            m_GrabInteractable.selectEntered.RemoveListener(OnSelectEntered);
            m_GrabInteractable.selectExited.RemoveListener(OnSelectExited);
        }

        SetPreviewActive(false);
    }

    private void Start()
    {
        if (snapOnSpawn && (m_GrabInteractable == null || !m_GrabInteractable.isSelected))
        {
            SnapToFloor();
        }
    }

    private void Update()
    {
        if (!showGhostPreview || m_GrabInteractable == null || !m_GrabInteractable.isSelected)
        {
            SetPreviewActive(false);
            return;
        }

        UpdateGhostPreview();
    }

    private void OnDestroy()
    {
        if (m_PreviewGhost != null)
        {
            Destroy(m_PreviewGhost);
        }

        if (m_PreviewMaterial != null)
        {
            Destroy(m_PreviewMaterial);
        }
    }

    private void OnSelectEntered(SelectEnterEventArgs args)
    {
        if (m_Rigidbody != null && m_GrabInteractable != null &&
            m_GrabInteractable.movementType == XRBaseInteractable.MovementType.VelocityTracking)
        {
            m_Rigidbody.isKinematic = false;
        }
    }

    private void OnSelectExited(SelectExitEventArgs args)
    {
        if (m_GrabInteractable != null && m_GrabInteractable.isSelected)
        {
            return;
        }

        SetPreviewActive(false);

        if (snapOnRelease)
        {
            SnapToFloor();
        }
    }

    /// <summary>
    /// Computes the snapped grid pose above the floor (or stacked tile) and moves this tile there.
    /// </summary>
    [ContextMenu("Snap To Floor")]
    public void SnapToFloor()
    {
        ComputeSnapPose(out Vector3 targetPosition, out Quaternion targetRotation);

        if (m_Rigidbody != null)
        {
            if (!m_Rigidbody.isKinematic)
            {
                m_Rigidbody.linearVelocity = Vector3.zero;
                m_Rigidbody.angularVelocity = Vector3.zero;
            }

            transform.SetPositionAndRotation(targetPosition, targetRotation);
            m_Rigidbody.position = targetPosition;
            m_Rigidbody.rotation = targetRotation;

            if (lockKinematicOnSnap)
            {
                m_Rigidbody.isKinematic = true;
            }
        }
        else
        {
            transform.SetPositionAndRotation(targetPosition, targetRotation);
        }
    }

    /// <summary>
    /// Calculates the target grid-snapped position and 90-degree yaw rotation for this tile.
    /// </summary>
    public void ComputeSnapPose(out Vector3 targetPosition, out Quaternion targetRotation)
    {
        float snappedX = SnapAxis(transform.position.x, gridOffsetXZ.x, gridSizeXZ);
        float snappedZ = SnapAxis(transform.position.z, gridOffsetXZ.y, gridSizeXZ);

        float snappedYaw = rotationSnapDegrees > 0.001f
            ? Mathf.Round(transform.eulerAngles.y / rotationSnapDegrees) * rotationSnapDegrees
            : transform.eulerAngles.y;
        targetRotation = Quaternion.Euler(0f, snappedYaw, 0f);

        float surfaceY = FindSurfaceY(snappedX, snappedZ);
        float halfHeight = tileSize.y * 0.5f;
        targetPosition = new Vector3(snappedX, surfaceY + halfHeight, snappedZ);
    }

    private static float SnapAxis(float value, float offset, float step)
    {
        if (step <= 0.0001f)
        {
            return value;
        }

        return Mathf.Round((value - offset) / step) * step + offset;
    }

    private float FindSurfaceY(float x, float z)
    {
        float startY = Mathf.Max(transform.position.y, fallbackFloorY) + raycastStartOffset;
        Vector3 rayOrigin = new Vector3(x, startY, z);

        int hitCount = Physics.RaycastNonAlloc(
            rayOrigin,
            Vector3.down,
            m_HitBuffer,
            maxRaycastDistance,
            snapLayerMask,
            QueryTriggerInteraction.Ignore);

        float bestDistance = float.PositiveInfinity;
        float bestY = fallbackFloorY;
        bool foundValidHit = false;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = m_HitBuffer[i];
            if (!IsValidSnapSurface(hit))
            {
                continue;
            }

            if (hit.distance < bestDistance)
            {
                bestDistance = hit.distance;
                bestY = hit.point.y;
                foundValidHit = true;
            }
        }

        return foundValidHit ? bestY : fallbackFloorY;
    }

    private bool IsValidSnapSurface(RaycastHit hit)
    {
        Collider col = hit.collider;
        if (col == null || col.transform.IsChildOf(transform))
        {
            return false;
        }

        if (hit.normal.y < minSurfaceNormalY)
        {
            return false;
        }

        // Ignore player/hand colliders.
        if (col.CompareTag("Player"))
        {
            return false;
        }

        // Allow static surfaces (floor/walls) and other FloorSnapTiles (for multi-tier stacking),
        // while ignoring loose dynamic props like spheres or cubes.
        Rigidbody hitBody = hit.rigidbody;
        if (hitBody != null && !hitBody.isKinematic && col.GetComponentInParent<FloorSnapTile>() == null)
        {
            return false;
        }

        return true;
    }

    private void UpdateGhostPreview()
    {
        EnsurePreviewGhost();
        if (m_PreviewGhost == null)
        {
            return;
        }

        ComputeSnapPose(out Vector3 targetPosition, out Quaternion targetRotation);
        m_PreviewGhost.transform.SetPositionAndRotation(targetPosition, targetRotation);
        SetPreviewActive(true);
    }

    private void EnsurePreviewGhost()
    {
        if (m_PreviewGhost != null)
        {
            return;
        }

        m_PreviewGhost = GameObject.CreatePrimitive(PrimitiveType.Cube);
        m_PreviewGhost.name = $"{gameObject.name}_SnapPreview";
        m_PreviewGhost.transform.localScale = tileSize;

        Collider ghostCollider = m_PreviewGhost.GetComponent<Collider>();
        if (ghostCollider != null)
        {
            Destroy(ghostCollider);
        }

        Renderer ghostRenderer = m_PreviewGhost.GetComponent<Renderer>();
        if (ghostRenderer != null)
        {
            m_PreviewMaterial = CreatePreviewMaterial();
            if (m_PreviewMaterial != null)
            {
                ghostRenderer.sharedMaterial = m_PreviewMaterial;
            }

            ghostRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            ghostRenderer.receiveShadows = false;
        }

        m_PreviewGhost.SetActive(false);
    }

    private Material CreatePreviewMaterial()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
        {
            shader = Shader.Find("Sprites/Default");
        }
        if (shader == null)
        {
            shader = Shader.Find("Standard");
        }
        if (shader == null)
        {
            return null;
        }

        Material mat = new Material(shader);
        mat.color = previewColor;
        if (mat.HasProperty("_BaseColor"))
        {
            mat.SetColor("_BaseColor", previewColor);
        }

        // Configure transparent blending for URP Unlit / Standard.
        if (mat.HasProperty("_Surface"))
        {
            mat.SetFloat("_Surface", 1f);
        }
        if (mat.HasProperty("_Blend"))
        {
            mat.SetFloat("_Blend", 0f);
        }
        if (mat.HasProperty("_SrcBlend"))
        {
            mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        }
        if (mat.HasProperty("_DstBlend"))
        {
            mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        }
        if (mat.HasProperty("_ZWrite"))
        {
            mat.SetInt("_ZWrite", 0);
        }

        mat.SetOverrideTag("RenderType", "Transparent");
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        return mat;
    }

    private void SetPreviewActive(bool active)
    {
        if (m_PreviewGhost != null && m_PreviewGhost.activeSelf != active)
        {
            m_PreviewGhost.SetActive(active);
        }
    }
}
