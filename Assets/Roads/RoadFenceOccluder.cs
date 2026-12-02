using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// Keeps a <see cref="RoadFence"/> out of a box (seen from above), such as a building the player goes into: the
/// fence routes round it, <see cref="margin"/> outside its walls, so the box ends up inside the play area. Rotate,
/// move and scale the box with the transform; the fence re-bakes when it changes.
/// </summary>
[ExecuteAlways]
public class RoadFenceOccluder : MonoBehaviour
{
    [Tooltip("Box centre, local.")]
    public Vector3 center;
    [Tooltip("Box size, local. Only X and Z matter: the fence goes round it top-down.")]
    public Vector3 size = new(10f, 6f, 10f);
    [Tooltip("How far outside the box the fence runs.")]
    [Min(0f)] public float margin = 0.5f;

    /// <summary>
    /// Signed distance on world XZ from <paramref name="p"/> to the box's outline (negative inside), approximately
    /// for a scaled or rotated box.
    /// </summary>
    public float SignedDistance(Vector2 p)
    {
        Vector3 local = transform.InverseTransformPoint(new Vector3(p.x, transform.position.y, p.y)) - center;
        Vector3 scale = transform.lossyScale;
        var q = new Vector2(Mathf.Abs(local.x) * Mathf.Abs(scale.x), Mathf.Abs(local.z) * Mathf.Abs(scale.z));
        var half = new Vector2(size.x * 0.5f * Mathf.Abs(scale.x), size.z * 0.5f * Mathf.Abs(scale.z));
        Vector2 d = q - half;
        return Vector2.Max(d, Vector2.zero).magnitude + Mathf.Min(Mathf.Max(d.x, d.y), 0f);
    }

    /// <summary>A short text that changes when the box does (for the fence's change check).</summary>
    public string Signature() =>
        $"{transform.localToWorldMatrix}{center}{size}{margin}{isActiveAndEnabled}";

#if UNITY_EDITOR
    private void OnValidate() => Notify();
    private void OnEnable() => Notify();
    private void OnDisable() => Notify();

    private void Update()
    {
        if (Application.isPlaying || !transform.hasChanged) return;
        transform.hasChanged = false;
        Notify();
    }

    private void Notify()
    {
        foreach (RoadFence fence in FindObjectsByType<RoadFence>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (fence.gameObject.scene == gameObject.scene) fence.RequestBake();
    }

    private void OnDrawGizmos()
    {
        Gizmos.matrix = transform.localToWorldMatrix;
        Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.8f);
        Gizmos.DrawWireCube(center, size);
    }

    [MenuItem("GameObject/SF E-Seed/Road Fence Occluder", false, 12)]
    private static void Create(MenuCommand command)
    {
        var go = new GameObject("Fence Occluder");
        GameObjectUtility.SetParentAndAlign(go, command.context as GameObject);
        go.AddComponent<RoadFenceOccluder>();
        Undo.RegisterCreatedObjectUndo(go, "Create Road Fence Occluder");
        Selection.activeGameObject = go;
    }
#endif
}
