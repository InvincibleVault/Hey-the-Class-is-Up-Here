using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Enables walls to snap cleanly to each other (end-to-end, 90-degree L-corners, T-junctions,
/// and vertical stacks) with zero overlap, or upright onto the floor / FloorSnapTiles when
/// no neighboring wall is within snap range.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(XRGrabInteractable))]
public class WallSnap : MonoBehaviour
{
    private static readonly HashSet<WallSnap> s_ActiveWalls = new HashSet<WallSnap>();
    public static IReadOnlyCollection<WallSnap> ActiveWalls => s_ActiveWalls;

    [Header("Wall Dimensions (Meters)")]
    [Tooltip("Fallback physical dimensions (width, height, thickness) in meters if no BoxCollider is present.")]
    [SerializeField] private Vector3 defaultWallSize = new Vector3(0.8f, 0.6f, 0.1f);

    [Header("Wall-to-Wall Snapping")]
    [Tooltip("Maximum distance in meters from a wall snap slot to engage wall-to-wall snapping.")]
    [SerializeField] private float wallSnapRange = 0.55f;

    [Tooltip("Weight given to yaw alignment when choosing between end-to-end and corner snap slots.")]
    [SerializeField] private float orientationWeight = 0.14f;

    [Tooltip("Allow snapping end-to-end along the wall length.")]
    [SerializeField] private bool allowEndToEndSnap = true;

    [Tooltip("Allow snapping at 90-degree flush L-corners.")]
    [SerializeField] private bool allowCornerSnap = true;

    [Tooltip("Allow snapping perpendicularly against the center of another wall (T-junction).")]
    [SerializeField] private bool allowTJunctionSnap = true;

    [Tooltip("Allow stacking a wall vertically on top of another wall.")]
    [SerializeField] private bool allowVerticalStackSnap = true;

    [Header("Floor / Tile Fallback Snapping")]
    [Tooltip("Yaw snap increment in degrees when placing a wall on the floor or tiles.")]
    [SerializeField] private float rotationSnapDegrees = 90f;

    [Tooltip("Layers considered as valid floor or tile surfaces.")]
    [SerializeField] private LayerMask snapLayerMask = ~0;

    [Tooltip("Fallback floor Y height if no surface collider is hit beneath the wall.")]
    [SerializeField] private float fallbackFloorY = -0.03f;

    [Tooltip("How far above the wall's current Y to start the downward surface check.")]
    [SerializeField] private float raycastStartOffset = 0.5f;

    [Tooltip("Maximum downward distance to search for a floor or tile surface.")]
    [SerializeField] private float maxRaycastDistance = 20f;

    [Tooltip("Minimum surface normal Y required to count as a horizontal support surface.")]
    [SerializeField] private float minSurfaceNormalY = 0.7f;

    [Header("Behavior")]
    [Tooltip("Automatically snap upright onto the floor or nearby wall when spawned.")]
    [SerializeField] private bool snapOnSpawn = true;

    [Tooltip("Automatically snap when released after grabbing.")]
    [SerializeField] private bool snapOnRelease = true;

    [Tooltip("Lock the Rigidbody as kinematic after snapping so placed walls stay firm.")]
    [SerializeField] private bool lockKinematicOnSnap = true;

    [Header("Placement Preview")]
    [Tooltip("Show a translucent ghost preview while holding the wall.")]
    [SerializeField] private bool showGhostPreview = true;

    [Tooltip("Ghost preview tint when snapping to another wall.")]
    [SerializeField] private Color wallSnapPreviewColor = new Color(0.25f, 1f, 0.45f, 0.35f);

    [Tooltip("Ghost preview tint when snapping to the floor or a tile.")]
    [SerializeField] private Color floorSnapPreviewColor = new Color(0.15f, 0.85f, 1f, 0.35f);

    private XRGrabInteractable m_GrabInteractable;
    private Rigidbody m_Rigidbody;
    private BoxCollider m_BoxCollider;
    private GameObject m_PreviewGhost;
    private Material m_PreviewMaterial;
    private readonly RaycastHit[] m_HitBuffer = new RaycastHit[16];

    public bool IsBeingGrabbed => m_GrabInteractable != null && m_GrabInteractable.isSelected;
    public Vector3 WallSize => SnapPreviewHelper.GetWorldBoxSize(m_BoxCollider, defaultWallSize);

    private void Awake()
    {
        m_GrabInteractable = GetComponent<XRGrabInteractable>();
        m_Rigidbody = GetComponent<Rigidbody>();
        m_BoxCollider = GetComponentInChildren<BoxCollider>();
    }

    private void OnEnable()
    {
        s_ActiveWalls.Add(this);

        if (m_GrabInteractable != null)
        {
            m_GrabInteractable.selectEntered.AddListener(OnSelectEntered);
            m_GrabInteractable.selectExited.AddListener(OnSelectExited);
        }
    }

    private void OnDisable()
    {
        s_ActiveWalls.Remove(this);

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
            Snap();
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
        s_ActiveWalls.Remove(this);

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
            Snap();
        }
    }

    /// <summary>
    /// Computes the snapped pose (to a neighboring wall if in range, otherwise upright on the floor/tile)
    /// and moves this wall there.
    /// </summary>
    [ContextMenu("Snap Wall")]
    public void Snap()
    {
        ComputeSnapPose(out Vector3 targetPosition, out Quaternion targetRotation, out _);
        SnapPreviewHelper.ApplyPose(transform, m_Rigidbody, targetPosition, targetRotation, lockKinematicOnSnap);
    }

    public void ComputeSnapPose(out Vector3 targetPosition, out Quaternion targetRotation, out bool snappedToWall)
    {
        Vector3 size = WallSize;
        if (TryFindWallSnapPose(size, out targetPosition, out targetRotation))
        {
            snappedToWall = true;
            return;
        }

        snappedToWall = false;
        ComputeFloorSnapPose(size, out targetPosition, out targetRotation);
    }

    private bool TryFindWallSnapPose(Vector3 selfSize, out Vector3 bestPosition, out Quaternion bestRotation)
    {
        bestPosition = transform.position;
        bestRotation = transform.rotation;

        float bestScore = float.PositiveInfinity;
        bool found = false;

        Vector3 heldPos = transform.position;
        float heldYaw = transform.eulerAngles.y;

        float wT = selfSize.x;
        float hT = selfSize.y;
        float tT = selfSize.z;

        foreach (WallSnap other in s_ActiveWalls)
        {
            if (other == null || other == this || other.IsBeingGrabbed)
            {
                continue;
            }

            Vector3 otherSize = other.WallSize;
            float wO = otherSize.x;
            float hO = otherSize.y;
            float tO = otherSize.z;

            float maxReach = (wO + wT) * 0.5f + wallSnapRange + 0.25f;
            Vector3 otherPos = other.transform.position;
            if ((heldPos - otherPos).sqrMagnitude > maxReach * maxReach + (hO + hT) * (hO + hT))
            {
                continue;
            }

            float otherYaw = other.transform.eulerAngles.y;
            Quaternion otherRot = Quaternion.Euler(0f, otherYaw, 0f);
            Vector3 otherRight = otherRot * Vector3.right;
            Vector3 otherForward = otherRot * Vector3.forward;

            float parallelYaw = SnapPreviewHelper.PickClosestYaw(heldYaw, otherYaw, otherYaw + 180f);
            float perpYaw = SnapPreviewHelper.PickClosestYaw(heldYaw, otherYaw + 90f, otherYaw - 90f);
            float alignedY = otherPos.y + (hT - hO) * 0.5f;

            // 1. End-to-end collinear snapping (zero gap, zero overlap)
            if (allowEndToEndSnap)
            {
                float endOffset = (wO + wT) * 0.5f;
                for (int sx = -1; sx <= 1; sx += 2)
                {
                    Vector3 candidatePos = otherPos + otherRight * (sx * endOffset);
                    candidatePos.y = alignedY;
                    EvaluateCandidate(candidatePos, parallelYaw, heldPos, heldYaw, selfSize, other, ref found, ref bestScore, ref bestPosition, ref bestRotation);
                }
            }

            // 2. 90-degree L-corners (flush outer corners, zero overlap)
            if (allowCornerSnap)
            {
                // Inward-flush corners: side face of new wall aligns flush with end of target wall
                float inRight = (wO - tT) * 0.5f;
                float inForward = (tO + wT) * 0.5f;
                for (int sx = -1; sx <= 1; sx += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 candidatePos = otherPos + otherRight * (sx * inRight) + otherForward * (sz * inForward);
                        candidatePos.y = alignedY;
                        EvaluateCandidate(candidatePos, perpYaw, heldPos, heldYaw, selfSize, other, ref found, ref bestScore, ref bestPosition, ref bestRotation);
                    }
                }

                // Outward-flush corners: outer end of new wall aligns flush with front/back face of target wall
                float outRight = (wO + tT) * 0.5f;
                float outForward = (wT - tO) * 0.5f;
                for (int sx = -1; sx <= 1; sx += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 candidatePos = otherPos + otherRight * (sx * outRight) + otherForward * (sz * outForward);
                        candidatePos.y = alignedY;
                        EvaluateCandidate(candidatePos, perpYaw, heldPos, heldYaw, selfSize, other, ref found, ref bestScore, ref bestPosition, ref bestRotation);
                    }
                }
            }

            // 3. T-junctions perpendicular to target wall's midpoint
            if (allowTJunctionSnap)
            {
                float tForward = (tO + wT) * 0.5f;
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 candidatePos = otherPos + otherForward * (sz * tForward);
                    candidatePos.y = alignedY;
                    EvaluateCandidate(candidatePos, perpYaw, heldPos, heldYaw, selfSize, other, ref found, ref bestScore, ref bestPosition, ref bestRotation);
                }
            }

            // 4. Vertical stack on top of target wall
            if (allowVerticalStackSnap)
            {
                Vector3 candidatePos = otherPos + Vector3.up * ((hO + hT) * 0.5f);
                EvaluateCandidate(candidatePos, parallelYaw, heldPos, heldYaw, selfSize, other, ref found, ref bestScore, ref bestPosition, ref bestRotation);
            }
        }

        return found;
    }

    private void EvaluateCandidate(
        Vector3 candidatePos,
        float candidateYaw,
        Vector3 heldPos,
        float heldYaw,
        Vector3 selfSize,
        WallSnap referenceWall,
        ref bool found,
        ref float bestScore,
        ref Vector3 bestPosition,
        ref Quaternion bestRotation)
    {
        float dist = Vector3.Distance(heldPos, candidatePos);
        if (dist > wallSnapRange)
        {
            return;
        }

        if (OverlapsExistingWall(candidatePos, candidateYaw, selfSize, referenceWall))
        {
            return;
        }

        float yawDiff = Mathf.Abs(Mathf.DeltaAngle(heldYaw, candidateYaw));
        float score = dist + (yawDiff / 90f) * orientationWeight;
        if (score < bestScore)
        {
            bestScore = score;
            bestPosition = candidatePos;
            bestRotation = Quaternion.Euler(0f, candidateYaw, 0f);
            found = true;
        }
    }

    private bool OverlapsExistingWall(Vector3 candidatePos, float candidateYaw, Vector3 candidateSize, WallSnap referenceWall)
    {
        const float shrinkMargin = 0.015f;
        Quaternion candRot = Quaternion.Euler(0f, candidateYaw, 0f);
        Vector3 candRight = candRot * Vector3.right;
        Vector3 candForward = candRot * Vector3.forward;
        float candHalfW = Mathf.Max(0.005f, candidateSize.x * 0.5f - shrinkMargin);
        float candHalfH = Mathf.Max(0.005f, candidateSize.y * 0.5f - shrinkMargin);
        float candHalfT = Mathf.Max(0.005f, candidateSize.z * 0.5f - shrinkMargin);

        foreach (WallSnap existing in s_ActiveWalls)
        {
            if (existing == null || existing == this || existing == referenceWall || existing.IsBeingGrabbed)
            {
                continue;
            }

            Vector3 exSize = existing.WallSize;
            float exHalfH = Mathf.Max(0.005f, exSize.y * 0.5f - shrinkMargin);
            Vector3 exPos = existing.transform.position;

            if (Mathf.Abs(candidatePos.y - exPos.y) >= candHalfH + exHalfH)
            {
                continue;
            }

            Quaternion exRot = Quaternion.Euler(0f, existing.transform.eulerAngles.y, 0f);
            Vector3 exRight = exRot * Vector3.right;
            Vector3 exForward = exRot * Vector3.forward;
            float exHalfW = Mathf.Max(0.005f, exSize.x * 0.5f - shrinkMargin);
            float exHalfT = Mathf.Max(0.005f, exSize.z * 0.5f - shrinkMargin);

            Vector3 delta = exPos - candidatePos;
            delta.y = 0f;

            if (BoxesOverlapXZ(delta, candRight, candForward, candHalfW, candHalfT, exRight, exForward, exHalfW, exHalfT))
            {
                return true;
            }
        }

        return false;
    }

    private static bool BoxesOverlapXZ(
        Vector3 delta,
        Vector3 aRight, Vector3 aForward, float aHalfW, float aHalfT,
        Vector3 bRight, Vector3 bForward, float bHalfW, float bHalfT)
    {
        return SeparatedOnAxis(aRight, delta, aRight, aForward, aHalfW, aHalfT, bRight, bForward, bHalfW, bHalfT) == false &&
               SeparatedOnAxis(aForward, delta, aRight, aForward, aHalfW, aHalfT, bRight, bForward, bHalfW, bHalfT) == false &&
               SeparatedOnAxis(bRight, delta, aRight, aForward, aHalfW, aHalfT, bRight, bForward, bHalfW, bHalfT) == false &&
               SeparatedOnAxis(bForward, delta, aRight, aForward, aHalfW, aHalfT, bRight, bForward, bHalfW, bHalfT) == false;
    }

    private static bool SeparatedOnAxis(
        Vector3 axis,
        Vector3 delta,
        Vector3 aRight, Vector3 aForward, float aHalfW, float aHalfT,
        Vector3 bRight, Vector3 bForward, float bHalfW, float bHalfT)
    {
        float dist = Mathf.Abs(Vector3.Dot(delta, axis));
        float projA = Mathf.Abs(Vector3.Dot(aRight, axis)) * aHalfW + Mathf.Abs(Vector3.Dot(aForward, axis)) * aHalfT;
        float projB = Mathf.Abs(Vector3.Dot(bRight, axis)) * bHalfW + Mathf.Abs(Vector3.Dot(bForward, axis)) * bHalfT;
        return dist >= projA + projB;
    }

    private void ComputeFloorSnapPose(Vector3 size, out Vector3 targetPosition, out Quaternion targetRotation)
    {
        float snappedYaw = SnapPreviewHelper.SnapYaw(transform.eulerAngles.y, rotationSnapDegrees);
        targetRotation = Quaternion.Euler(0f, snappedYaw, 0f);

        float startY = Mathf.Max(transform.position.y, fallbackFloorY) + raycastStartOffset;
        float surfaceY = SnapPreviewHelper.FindHighestFootprintSurfaceY(
            transform,
            transform.position,
            targetRotation,
            new Vector2(size.x, size.z),
            startY,
            maxRaycastDistance,
            fallbackFloorY,
            minSurfaceNormalY,
            snapLayerMask,
            m_HitBuffer,
            footprintInset: 0.015f);

        targetPosition = new Vector3(transform.position.x, surfaceY + size.y * 0.5f, transform.position.z);
    }

    private void UpdateGhostPreview()
    {
        Vector3 size = WallSize;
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

        ComputeSnapPose(out Vector3 targetPosition, out Quaternion targetRotation, out bool snappedToWall);
        m_PreviewGhost.transform.localScale = size;
        m_PreviewGhost.transform.SetPositionAndRotation(targetPosition, targetRotation);
        SnapPreviewHelper.SetPreviewColor(m_PreviewMaterial, snappedToWall ? wallSnapPreviewColor : floorSnapPreviewColor);
        SnapPreviewHelper.SetPreviewActive(m_PreviewGhost, true);
    }
}
