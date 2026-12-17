using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Turns a 1m x 1m x 10cm tile into a pitched roof tile that snaps to neighboring roof tiles
/// (side-by-side along the eave/ridge, up/down slope, and ridge-to-ridge to form a gable peak),
/// snaps onto the top edge of WallSnap walls, or rests cleanly on the floor/tiles.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(XRGrabInteractable))]
public class RoofSnapTile : MonoBehaviour
{
    private static readonly HashSet<RoofSnapTile> s_ActiveRoofTiles = new HashSet<RoofSnapTile>();
    public static IReadOnlyCollection<RoofSnapTile> ActiveRoofTiles => s_ActiveRoofTiles;

    [Header("Tile Dimensions & Pitch")]
    [Tooltip("Fallback physical dimensions of the roof tile in meters (1m x 0.10m x 1m).")]
    [SerializeField] private Vector3 tileSize = new Vector3(1f, 0.1f, 1f);

    [Tooltip("Roof slope pitch angle in degrees (tilting upward along local +Z).")]
    [SerializeField] private float pitchDegrees = 30f;

    [Tooltip("Eave overhang past the outer face of a supporting wall in meters.")]
    [SerializeField] private float eaveOverhang = 0.12f;

    [Header("Roof & Wall Snapping")]
    [Tooltip("Maximum distance in meters from a roof or wall-top snap slot to engage snapping.")]
    [SerializeField] private float roofSnapRange = 0.65f;

    [Tooltip("Weight given to yaw alignment when choosing among roof/wall snap candidates.")]
    [SerializeField] private float orientationWeight = 0.15f;

    [Header("Floor Fallback Snapping")]
    [Tooltip("Yaw snap increment in degrees when placing on the floor or tiles.")]
    [SerializeField] private float rotationSnapDegrees = 90f;

    [Tooltip("Layers considered as valid floor or support surfaces.")]
    [SerializeField] private LayerMask snapLayerMask = ~0;

    [Tooltip("Fallback floor Y height if no surface collider is hit beneath the roof tile.")]
    [SerializeField] private float fallbackFloorY = -0.03f;

    [Tooltip("How far above the tile's current Y to start the downward surface check.")]
    [SerializeField] private float raycastStartOffset = 0.5f;

    [Tooltip("Maximum downward distance to search for a floor or tile surface.")]
    [SerializeField] private float maxRaycastDistance = 20f;

    [Tooltip("Minimum surface normal Y required to count as a horizontal support surface.")]
    [SerializeField] private float minSurfaceNormalY = 0.7f;

    [Header("Behavior")]
    [Tooltip("Automatically snap when spawned.")]
    [SerializeField] private bool snapOnSpawn = true;

    [Tooltip("Automatically snap when released after grabbing.")]
    [SerializeField] private bool snapOnRelease = true;

    [Tooltip("Lock the Rigidbody as kinematic after snapping so placed roof tiles stay firm.")]
    [SerializeField] private bool lockKinematicOnSnap = true;

    [Header("Placement Preview")]
    [Tooltip("Show a translucent ghost preview while holding the roof tile.")]
    [SerializeField] private bool showGhostPreview = true;

    [Tooltip("Ghost preview tint when snapping to a wall top or another roof tile.")]
    [SerializeField] private Color roofSnapPreviewColor = new Color(0.25f, 1f, 0.45f, 0.35f);

    [Tooltip("Ghost preview tint when resting on the floor or a floor tile.")]
    [SerializeField] private Color floorSnapPreviewColor = new Color(0.15f, 0.85f, 1f, 0.35f);

    private XRGrabInteractable m_GrabInteractable;
    private Rigidbody m_Rigidbody;
    private BoxCollider m_BoxCollider;
    private GameObject m_PreviewGhost;
    private Material m_PreviewMaterial;
    private readonly RaycastHit[] m_HitBuffer = new RaycastHit[16];

    public bool IsBeingGrabbed => m_GrabInteractable != null && m_GrabInteractable.isSelected;
    public Vector3 TileSize => SnapPreviewHelper.GetWorldBoxSize(m_BoxCollider, tileSize);
    public float PitchDegrees => pitchDegrees;

    private void Awake()
    {
        m_GrabInteractable = GetComponent<XRGrabInteractable>();
        m_Rigidbody = GetComponent<Rigidbody>();
        m_BoxCollider = GetComponentInChildren<BoxCollider>();
    }

    private void OnEnable()
    {
        s_ActiveRoofTiles.Add(this);

        if (m_GrabInteractable != null)
        {
            m_GrabInteractable.selectEntered.AddListener(OnSelectEntered);
            m_GrabInteractable.selectExited.AddListener(OnSelectExited);
        }
    }

    private void OnDisable()
    {
        s_ActiveRoofTiles.Remove(this);

        if (m_GrabInteractable != null)
        {
            m_GrabInteractable.selectEntered.RemoveListener(OnSelectEntered);
            m_GrabInteractable.selectExited.RemoveListener(OnSelectExited);
        }

        SnapPreviewHelper.SetPreviewActive(m_PreviewGhost, false);
    }

    private void Start()
    {
        if (snapOnSpawn && !IsBeingGrabbed)
        {
            SnapToRoof();
        }
    }

    private void Update()
    {
        if (!showGhostPreview || !IsBeingGrabbed)
        {
            SnapPreviewHelper.SetPreviewActive(m_PreviewGhost, false);
            return;
        }

        UpdateGhostPreview();
    }

    private void OnDestroy()
    {
        s_ActiveRoofTiles.Remove(this);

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
        if (IsBeingGrabbed)
        {
            return;
        }

        SnapPreviewHelper.SetPreviewActive(m_PreviewGhost, false);

        if (snapOnRelease)
        {
            SnapToRoof();
        }
    }

    /// <summary>
    /// Computes the snapped roof pose (onto another roof tile, a wall top, or the floor)
    /// and moves this roof tile there.
    /// </summary>
    [ContextMenu("Snap To Roof")]
    public void SnapToRoof()
    {
        ComputeSnapPose(out Vector3 targetPosition, out Quaternion targetRotation, out _);
        SnapPreviewHelper.ApplyPose(transform, m_Rigidbody, targetPosition, targetRotation, lockKinematicOnSnap);
    }

    public void ComputeSnapPose(out Vector3 targetPosition, out Quaternion targetRotation, out bool snappedToStructure)
    {
        Vector3 size = TileSize;

        if (TryFindStructureSnapPose(size, out targetPosition, out targetRotation))
        {
            snappedToStructure = true;
            return;
        }

        snappedToStructure = false;
        ComputeFloorSnapPose(size, out targetPosition, out targetRotation);
    }

    private bool TryFindStructureSnapPose(Vector3 selfSize, out Vector3 bestPosition, out Quaternion bestRotation)
    {
        bestPosition = transform.position;
        bestRotation = transform.rotation;

        float bestScore = float.PositiveInfinity;
        bool found = false;

        Vector3 heldPos = transform.position;
        float heldYaw = transform.eulerAngles.y;

        float wT = selfSize.x;
        float tT = selfSize.y;
        float lT = selfSize.z;

        float pitchRad = pitchDegrees * Mathf.Deg2Rad;
        float cosP = Mathf.Cos(pitchRad);
        float sinP = Mathf.Sin(pitchRad);

        // 1. Snap to neighboring placed RoofSnapTiles (side-by-side, slope continuation, ridge-to-ridge peak)
        foreach (RoofSnapTile other in s_ActiveRoofTiles)
        {
            if (other == null || other == this || other.IsBeingGrabbed)
            {
                continue;
            }

            Vector3 otherPos = other.transform.position;
            Vector3 otherSize = other.TileSize;
            float maxReach = otherSize.x + selfSize.x + otherSize.z + selfSize.z + roofSnapRange;
            if ((heldPos - otherPos).sqrMagnitude > maxReach * maxReach)
            {
                continue;
            }

            float otherYaw = other.transform.eulerAngles.y;
            float otherPitchRad = other.PitchDegrees * Mathf.Deg2Rad;
            float oCosP = Mathf.Cos(otherPitchRad);
            float oSinP = Mathf.Sin(otherPitchRad);

            Quaternion otherRot = Quaternion.Euler(-other.PitchDegrees, otherYaw, 0f);
            Vector3 otherRight = otherRot * Vector3.right;
            Vector3 otherForward = otherRot * Vector3.forward;
            Vector3 otherHorizForward = Quaternion.Euler(0f, otherYaw, 0f) * Vector3.forward;

            // Side-by-side along the ridge/eave
            float sideOffset = (otherSize.x + wT) * 0.5f;
            for (int sx = -1; sx <= 1; sx += 2)
            {
                Vector3 candidatePos = otherPos + otherRight * (sx * sideOffset);
                EvaluateCandidate(candidatePos, otherYaw, heldPos, heldYaw, ref found, ref bestScore, ref bestPosition, ref bestRotation);
            }

            // Up-slope and down-slope continuation
            float slopeOffset = (otherSize.z + lT) * 0.5f;
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 candidatePos = otherPos + otherForward * (sz * slopeOffset);
                EvaluateCandidate(candidatePos, otherYaw, heldPos, heldYaw, ref found, ref bestScore, ref bestPosition, ref bestRotation);
            }

            // Ridge-to-ridge gable peak (/\) facing opposite directions
            Vector3 otherPeak = otherPos
                + otherHorizForward * ((otherSize.z * 0.5f) * oCosP - (otherSize.y * 0.5f) * oSinP)
                + Vector3.up * ((otherSize.z * 0.5f) * oSinP + (otherSize.y * 0.5f) * oCosP);

            Vector3 ridgeCandidatePos = otherPeak
                + otherHorizForward * ((lT * 0.5f) * cosP - (tT * 0.5f) * sinP)
                - Vector3.up * ((lT * 0.5f) * sinP + (tT * 0.5f) * cosP);

            EvaluateCandidate(ridgeCandidatePos, otherYaw + 180f, heldPos, heldYaw, ref found, ref bestScore, ref bestPosition, ref bestRotation);
        }

        // 2. Snap onto top edges of placed WallSnap walls
        float clampedOverhang = Mathf.Clamp(eaveOverhang, 0f, lT * 0.45f);
        float sContact = -lT * 0.5f + clampedOverhang;

        foreach (WallSnap wall in WallSnap.ActiveWalls)
        {
            if (wall == null || wall.IsBeingGrabbed)
            {
                continue;
            }

            Vector3 wallPos = wall.transform.position;
            Vector3 wallSize = wall.WallSize;
            float wallTopY = wallPos.y + wallSize.y * 0.5f;

            float maxReach = (wallSize.x + wT + lT) * 0.5f + roofSnapRange;
            if (Mathf.Abs(heldPos.y - wallTopY) > roofSnapRange + lT && (heldPos - wallPos).sqrMagnitude > maxReach * maxReach)
            {
                continue;
            }

            float wallYaw = wall.transform.eulerAngles.y;
            for (int dir = 0; dir < 2; dir++)
            {
                float candYaw = dir == 0 ? wallYaw : wallYaw + 180f;
                Vector3 horizDir = Quaternion.Euler(0f, candYaw, 0f) * Vector3.forward;

                // Outer top corner of the wall supports the bottom face at sContact with zero wall clipping.
                Vector3 wallSupportPoint = new Vector3(wallPos.x, wallTopY, wallPos.z) - horizDir * (wallSize.z * 0.5f);
                Vector3 candidatePos = wallSupportPoint
                    - horizDir * (sContact * cosP + (tT * 0.5f) * sinP)
                    + Vector3.up * ((tT * 0.5f) * cosP - sContact * sinP);

                EvaluateCandidate(candidatePos, candYaw, heldPos, heldYaw, ref found, ref bestScore, ref bestPosition, ref bestRotation);
            }
        }

        return found;
    }

    private void EvaluateCandidate(
        Vector3 candidatePos,
        float candidateYaw,
        Vector3 heldPos,
        float heldYaw,
        ref bool found,
        ref float bestScore,
        ref Vector3 bestPosition,
        ref Quaternion bestRotation)
    {
        float dist = Vector3.Distance(heldPos, candidatePos);
        if (dist > roofSnapRange)
        {
            return;
        }

        if (IsSlotOccupied(candidatePos))
        {
            return;
        }

        float yawDiff = Mathf.Abs(Mathf.DeltaAngle(heldYaw, candidateYaw));
        float score = dist + (yawDiff / 90f) * orientationWeight;
        if (score < bestScore)
        {
            bestScore = score;
            bestPosition = candidatePos;
            bestRotation = Quaternion.Euler(-pitchDegrees, candidateYaw, 0f);
            found = true;
        }
    }

    private bool IsSlotOccupied(Vector3 candidatePos)
    {
        const float minSeparationSq = 0.15f * 0.15f;
        foreach (RoofSnapTile existing in s_ActiveRoofTiles)
        {
            if (existing == null || existing == this || existing.IsBeingGrabbed)
            {
                continue;
            }

            if ((existing.transform.position - candidatePos).sqrMagnitude < minSeparationSq)
            {
                return true;
            }
        }

        return false;
    }

    private void ComputeFloorSnapPose(Vector3 size, out Vector3 targetPosition, out Quaternion targetRotation)
    {
        float snappedYaw = SnapPreviewHelper.SnapYaw(transform.eulerAngles.y, rotationSnapDegrees);
        targetRotation = Quaternion.Euler(-pitchDegrees, snappedYaw, 0f);

        float pitchRad = pitchDegrees * Mathf.Deg2Rad;
        float cosP = Mathf.Cos(pitchRad);
        float sinP = Mathf.Sin(pitchRad);

        Vector2 footprintXZ = new Vector2(size.x, Mathf.Max(0.1f, size.z * cosP + size.y * sinP));
        Quaternion yawRot = Quaternion.Euler(0f, snappedYaw, 0f);

        float startY = Mathf.Max(transform.position.y, fallbackFloorY) + raycastStartOffset;
        float surfaceY = SnapPreviewHelper.FindHighestFootprintSurfaceY(
            transform,
            transform.position,
            yawRot,
            footprintXZ,
            startY,
            maxRaycastDistance,
            fallbackFloorY,
            minSurfaceNormalY,
            snapLayerMask,
            m_HitBuffer);

        float lowestCenterOffset = (size.y * 0.5f) * cosP + (size.z * 0.5f) * sinP;
        targetPosition = new Vector3(transform.position.x, surfaceY + lowestCenterOffset, transform.position.z);
    }

    private void UpdateGhostPreview()
    {
        Vector3 size = TileSize;
        if (m_PreviewGhost == null)
        {
            m_PreviewGhost = SnapPreviewHelper.CreatePreviewGhost(
                $"{gameObject.name}_SnapPreview",
                size,
                floorSnapPreviewColor,
                out m_PreviewMaterial);
        }

        if (m_PreviewGhost == null)
        {
            return;
        }

        ComputeSnapPose(out Vector3 targetPosition, out Quaternion targetRotation, out bool snappedToStructure);
        m_PreviewGhost.transform.localScale = size;
        m_PreviewGhost.transform.SetPositionAndRotation(targetPosition, targetRotation);
        SnapPreviewHelper.SetPreviewColor(m_PreviewMaterial, snappedToStructure ? roofSnapPreviewColor : floorSnapPreviewColor);
        SnapPreviewHelper.SetPreviewActive(m_PreviewGhost, true);
    }
}
