using UnityEngine;

/// <summary>
/// Shared utilities for grid/surface snapping, collider sizing, and translucent ghost previews
/// used by FloorSnapTile, WallSnap, and RoofSnapTile.
/// </summary>
internal static class SnapPreviewHelper
{
    public static float SnapAxis(float value, float offset, float step)
    {
        if (step <= 0.0001f)
        {
            return value;
        }

        return Mathf.Round((value - offset) / step) * step + offset;
    }

    public static float SnapYaw(float currentYaw, float snapDegrees)
    {
        if (snapDegrees <= 0.001f)
        {
            return currentYaw;
        }

        return Mathf.Round(currentYaw / snapDegrees) * snapDegrees;
    }

    public static float PickClosestYaw(float currentYaw, float yawA, float yawB)
    {
        float diffA = Mathf.Abs(Mathf.DeltaAngle(currentYaw, yawA));
        float diffB = Mathf.Abs(Mathf.DeltaAngle(currentYaw, yawB));
        return diffA <= diffB ? yawA : yawB;
    }

    public static Vector3 GetWorldBoxSize(BoxCollider boxCollider, Vector3 fallbackSize)
    {
        if (boxCollider == null)
        {
            return fallbackSize;
        }

        Vector3 lossy = boxCollider.transform.lossyScale;
        Vector3 worldSize = new Vector3(
            Mathf.Abs(boxCollider.size.x * lossy.x),
            Mathf.Abs(boxCollider.size.y * lossy.y),
            Mathf.Abs(boxCollider.size.z * lossy.z));

        if (worldSize.x < 0.001f || worldSize.y < 0.001f || worldSize.z < 0.001f)
        {
            return fallbackSize;
        }

        return worldSize;
    }

    public static bool IsValidSurfaceHit(RaycastHit hit, Transform selfTransform, float minSurfaceNormalY)
    {
        Collider col = hit.collider;
        if (col == null || col.transform.IsChildOf(selfTransform))
        {
            return false;
        }

        if (hit.normal.y < minSurfaceNormalY)
        {
            return false;
        }

        if (col.CompareTag("Player"))
        {
            return false;
        }

        // Allow static surfaces (floor/walls) and snap building pieces,
        // while ignoring loose dynamic props like spheres or cubes.
        Rigidbody hitBody = hit.rigidbody;
        if (hitBody != null && !hitBody.isKinematic &&
            col.GetComponentInParent<FloorSnapTile>() == null &&
            col.GetComponentInParent<WallSnap>() == null &&
            col.GetComponentInParent<RoofSnapTile>() == null)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Casts a thin box downward across the object's XZ footprint to find the highest valid surface
    /// below startY (so tiles/roofs can span across narrow walls without falling through gaps).
    /// </summary>
    public static float FindHighestFootprintSurfaceY(
        Transform selfTransform,
        Vector3 centerXZ,
        Quaternion yawRotation,
        Vector2 footprintXZ,
        float startY,
        float maxDistance,
        float fallbackFloorY,
        float minSurfaceNormalY,
        LayerMask snapLayerMask,
        RaycastHit[] hitBuffer,
        float footprintInset = 0.03f)
    {
        const float boxHalfThicknessY = 0.01f;
        float halfX = Mathf.Max(0.01f, footprintXZ.x * 0.5f - footprintInset);
        float halfZ = Mathf.Max(0.01f, footprintXZ.y * 0.5f - footprintInset);

        Vector3 castOrigin = new Vector3(centerXZ.x, startY + boxHalfThicknessY, centerXZ.z);
        Vector3 halfExtents = new Vector3(halfX, boxHalfThicknessY, halfZ);

        int hitCount = Physics.BoxCastNonAlloc(
            castOrigin,
            halfExtents,
            Vector3.down,
            hitBuffer,
            yawRotation,
            maxDistance,
            snapLayerMask,
            QueryTriggerInteraction.Ignore);

        float bestDistance = float.PositiveInfinity;
        float bestY = fallbackFloorY;
        bool foundValidHit = false;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = hitBuffer[i];
            if (hit.distance <= 0.0001f)
            {
                // Ignore colliders already overlapping the start box above the target surface.
                continue;
            }

            if (!IsValidSurfaceHit(hit, selfTransform, minSurfaceNormalY))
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

        if (foundValidHit)
        {
            return bestY;
        }

        // Fallback single-center raycast in case the footprint start box was intersecting an adjacent wall.
        int rayHits = Physics.RaycastNonAlloc(
            new Vector3(centerXZ.x, startY, centerXZ.z),
            Vector3.down,
            hitBuffer,
            maxDistance,
            snapLayerMask,
            QueryTriggerInteraction.Ignore);

        for (int i = 0; i < rayHits; i++)
        {
            RaycastHit hit = hitBuffer[i];
            if (!IsValidSurfaceHit(hit, selfTransform, minSurfaceNormalY))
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

    public static void ApplyPose(
        Transform targetTransform,
        Rigidbody targetRigidbody,
        Vector3 targetPosition,
        Quaternion targetRotation,
        bool lockKinematic)
    {
        if (targetRigidbody != null)
        {
            if (!targetRigidbody.isKinematic)
            {
                targetRigidbody.linearVelocity = Vector3.zero;
                targetRigidbody.angularVelocity = Vector3.zero;
            }

            targetTransform.SetPositionAndRotation(targetPosition, targetRotation);
            targetRigidbody.position = targetPosition;
            targetRigidbody.rotation = targetRotation;

            if (lockKinematic)
            {
                targetRigidbody.isKinematic = true;
            }
        }
        else
        {
            targetTransform.SetPositionAndRotation(targetPosition, targetRotation);
        }
    }

    public static GameObject CreatePreviewGhost(string ghostName, Vector3 scale, Color color, out Material material)
    {
        GameObject ghost = GameObject.CreatePrimitive(PrimitiveType.Cube);
        ghost.name = ghostName;
        ghost.transform.localScale = scale;

        Collider ghostCollider = ghost.GetComponent<Collider>();
        if (ghostCollider != null)
        {
            Object.Destroy(ghostCollider);
        }

        material = CreatePreviewMaterial(color);
        Renderer ghostRenderer = ghost.GetComponent<Renderer>();
        if (ghostRenderer != null)
        {
            if (material != null)
            {
                ghostRenderer.sharedMaterial = material;
            }

            ghostRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            ghostRenderer.receiveShadows = false;
        }

        ghost.SetActive(false);
        return ghost;
    }

    public static Material CreatePreviewMaterial(Color color)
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
        SetPreviewColor(mat, color);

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

    public static void SetPreviewColor(Material mat, Color color)
    {
        if (mat == null)
        {
            return;
        }

        mat.color = color;
        if (mat.HasProperty("_BaseColor"))
        {
            mat.SetColor("_BaseColor", color);
        }
    }

    public static void SetPreviewActive(GameObject ghost, bool active)
    {
        if (ghost != null && ghost.activeSelf != active)
        {
            ghost.SetActive(active);
        }
    }
}
