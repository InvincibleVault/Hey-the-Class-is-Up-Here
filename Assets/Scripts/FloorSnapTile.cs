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
    private BoxCollider m_BoxCollider;
    private GameObject m_PreviewGhost;
    private Material m_PreviewMaterial;
    private readonly RaycastHit[] m_HitBuffer = new RaycastHit[16];

    public Vector3 TileSize => SnapPreviewHelper.GetWorldBoxSize(m_BoxCollider, tileSize);

    private void Awake()
    {
        m_GrabInteractable = GetComponent<XRGrabInteractable>();
        m_Rigidbody = GetComponent<Rigidbody>();
        m_BoxCollider = GetComponentInChildren<BoxCollider>();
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
        SnapPreviewHelper.ApplyPose(transform, m_Rigidbody, targetPosition, targetRotation, lockKinematicOnSnap);
    }

    /// <summary>
    /// Calculates the target grid-snapped position and 90-degree yaw rotation for this tile.
    /// Probes the full tile footprint so tiles also rest cleanly atop walls as flat roofs.
    /// </summary>
    public void ComputeSnapPose(out Vector3 targetPosition, out Quaternion targetRotation)
    {
        Vector3 size = TileSize;
        float snappedX = SnapPreviewHelper.SnapAxis(transform.position.x, gridOffsetXZ.x, gridSizeXZ);
        float snappedZ = SnapPreviewHelper.SnapAxis(transform.position.z, gridOffsetXZ.y, gridSizeXZ);

        float snappedYaw = SnapPreviewHelper.SnapYaw(transform.eulerAngles.y, rotationSnapDegrees);
        targetRotation = Quaternion.Euler(0f, snappedYaw, 0f);

        float startY = Mathf.Max(transform.position.y, fallbackFloorY) + raycastStartOffset;
        float surfaceY = SnapPreviewHelper.FindHighestFootprintSurfaceY(
            transform,
            new Vector3(snappedX, 0f, snappedZ),
            targetRotation,
            new Vector2(size.x, size.z),
            startY,
            maxRaycastDistance,
            fallbackFloorY,
            minSurfaceNormalY,
            snapLayerMask,
            m_HitBuffer);

        float halfHeight = size.y * 0.5f;
        targetPosition = new Vector3(snappedX, surfaceY + halfHeight, snappedZ);
    }

    private void UpdateGhostPreview()
    {
        Vector3 size = TileSize;
        if (m_PreviewGhost == null)
        {
            m_PreviewGhost = SnapPreviewHelper.CreatePreviewGhost(
                $"{gameObject.name}_SnapPreview",
                size,
                previewColor,
                out m_PreviewMaterial);
        }

        if (m_PreviewGhost == null)
        {
            return;
        }

        ComputeSnapPose(out Vector3 targetPosition, out Quaternion targetRotation);
        m_PreviewGhost.transform.localScale = size;
        m_PreviewGhost.transform.SetPositionAndRotation(targetPosition, targetRotation);
        SetPreviewActive(true);
    }

    private void SetPreviewActive(bool active)
    {
        SnapPreviewHelper.SetPreviewActive(m_PreviewGhost, active);
    }
}
