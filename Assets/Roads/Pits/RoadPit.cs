using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A hole in the road: an outline of points on the road or sidewalk surface, extruded down along the surface normal by
/// <see cref="Depth"/>. Drawn and edited with the Road Pit tool (like ProBuilder's Poly Shape); the editor
/// (<c>RoadPitBuilder</c>) cuts the opening out of the generated road mesh and its collider and gives this object the
/// pit's walls and floor (mesh + MeshCollider, "_My/Pit Glow" gradient). Nothing is computed at runtime.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public sealed class RoadPit : MonoBehaviour
{
    [SerializeField, Tooltip("Outline points on the surface, in this object's local space, in drawing order.")]
    private List<Vector3> points = new List<Vector3>();

    [SerializeField, Tooltip("Whether the outline has been closed (the tool's draw step is done).")]
    private bool closed;

    [SerializeField, Min(0.1f), Tooltip("How far the floor sits below the outline's lowest point, along the surface normal.")]
    private float depth = 3f;

    [SerializeField, Min(0f), Tooltip("How far below the surface the player has to fall before respawning (the top of " +
                                       "the pit's kill trigger). Small enough that a misstep onto the rim isn't fatal.")]
    private float killDepth = 1f;

    [SerializeField, HideInInspector, Tooltip("The surface normal the pit extrudes along (world), averaged over the points.")]
    private Vector3 normal = Vector3.up;

    public List<Vector3> Points => points;
    public bool Closed { get => closed; set => closed = value; }
    public float Depth { get => depth; set => depth = Mathf.Max(0.1f, value); }
    public float KillDepth { get => killDepth; set => killDepth = Mathf.Max(0f, value); }
    public Vector3 Normal { get => normal; set => normal = value.sqrMagnitude > 1e-8f ? value.normalized : Vector3.up; }

    public Vector3 WorldPoint(int i) => transform.TransformPoint(points[i]);

    public List<Vector3> WorldPoints()
    {
        var list = new List<Vector3>(points.Count);
        for (int i = 0; i < points.Count; i++) list.Add(transform.TransformPoint(points[i]));
        return list;
    }

    /// <summary>A closed outline with enough points to be cut.</summary>
    public bool IsCuttable => closed && points.Count >= 3;

    /// <summary>How far above the outline's highest point the cut still reaches (a crossed sidewalk stands higher).</summary>
    public const float Rise = 0.6f;

    public PitGeometry.Outline MakeOutline(out string error) =>
        PitGeometry.MakeOutline(WorldPoints(), normal, depth, Rise, out error);

    /// <summary>
    /// Cuts every enabled pit of <paramref name="scene"/> out of <paramref name="mesh"/> in place (it must be readable).
    /// For surfaces that are generated at runtime, like the road blocks' ground; returns the triangles cut.
    /// </summary>
    public static int CutInto(UnityEngine.SceneManagement.Scene scene, Mesh mesh, Matrix4x4 toWorld)
    {
        if (mesh == null) return 0;
        List<PitGeometry.Outline> outlines = Outlines(scene);
        return outlines.Count == 0 ? 0 : PitGeometry.Cut(mesh, toWorld, outlines, mesh);
    }

    /// <summary>
    /// Writes <paramref name="uncut"/> minus every enabled pit of <paramref name="scene"/> into <paramref name="into"/>
    /// (with no pits, an uncut copy). Keeping the uncut snapshot makes re-cutting cheap while a pit is edited.
    /// </summary>
    public static int CutInto(UnityEngine.SceneManagement.Scene scene, PitGeometry.CutSource uncut, Mesh into) =>
        PitGeometry.Cut(uncut, Outlines(scene), into);

    /// <summary>The prisms of every enabled, closed pit in <paramref name="scene"/>, nested: a pit drawn wholly inside
    /// another is an island in it (<see cref="PitGeometry.Nest"/>).</summary>
    public static List<PitGeometry.Outline> Outlines(UnityEngine.SceneManagement.Scene scene)
    {
        var outlines = new List<PitGeometry.Outline>();
        foreach (RoadPit pit in FindObjectsByType<RoadPit>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (pit.gameObject.scene != scene || !pit.enabled || !pit.IsCuttable) continue;
            PitGeometry.Outline o = pit.MakeOutline(out _);
            if (o != null) outlines.Add(o);
        }
        PitGeometry.Nest(outlines);
        return outlines;
    }
}
