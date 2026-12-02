using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

[Serializable]
public class RoadBlockSettings
{
    [Tooltip("Seed for lot sizes, gaps and heights. Change it for a different town on the same roads.")]
    public int seed = 1;

    [Header("Buildings")]
    public bool buildings = true;

    [Tooltip("Also line roads on the outside of the network (strips), not just the blocks that roads close in.")]
    public bool strips = true;

    [Tooltip("Fill the middle of large blocks too, not just along their roads.")]
    public bool fillInteriors = true;

    [Tooltip("Lot frontage along the road, min to max, in metres.")]
    public Vector2 lotWidth = new(8f, 16f);

    [Tooltip("Lot depth back from the road, min to max, in metres.")]
    public Vector2 lotDepth = new(10f, 18f);

    [Tooltip("Gap between neighbouring buildings, min to max, in metres.")]
    public Vector2 gap = new(0f, 3f);

    [Tooltip("From the sidewalk's outer edge to the building's front.")]
    [Min(0f)] public float frontSetback = 1f;

    [Tooltip("How far strip buildings may reach back from the road.")]
    [Min(1f)] public float stripDepth = 24f;

    [Tooltip("Storeys per building, min to max.")]
    public Vector2Int storeys = new(2, 7);

    [Min(1f)] public float storeyHeight = 3.2f;

    [Tooltip("How far a building's base goes below the lowest ground under it, so it never floats on a slope.")]
    [Min(0f)] public float foundation = 1.5f;

    [Tooltip("Leave a lot empty if the ground rises more than this across it (steep hillsides).")]
    [Min(0f)] public float maxGroundDrop = 6f;

    [Tooltip("Leave a lot empty if it would overlap colliders on these layers (other than the roads' and the blocks' own), " +
             "such as hand-placed buildings.")]
    public LayerMask avoid = ~0;

    [Header("Ground")]
    public bool ground = true;

    [Tooltip("Grid spacing in metres. Capped so the ground always reaches under the sidewalks.")]
    [Range(0.5f, 4f)] public float groundResolution = 1.5f;

    [Tooltip("How far the ground reaches out from roads on the outside of the network. 0: inside blocks only.")]
    [Min(0f)] public float stripGround = 30f;

    [Tooltip("Ground height at the road's edge, relative to the road. A little below, so it tucks under the sidewalk " +
             "and never shows through the road.")]
    public float groundOffset = -0.05f;

    [Tooltip("Smoothing passes from the road edges into the middle of blocks. More is smoother on big blocks, slower to build.")]
    [Range(10, 1000)] public int smoothing = 150;
}

/// <summary>
/// An add-on for a <see cref="RoadNetwork"/>: greybox buildings in the blocks its roads close in and in strips along
/// roads on its outside, and optionally the ground under them, sloped to meet every road edge at its height. Lives on
/// a child of the network and regenerates (debounced) whenever the network rebuilds. See <see cref="RoadBlocksBuilder"/>.
///
/// <para>
/// Like the roads, the meshes are generated and never saved: the scene stores only the settings. The Ground and
/// Buildings children each get a MeshCollider.
/// </para>
/// </summary>
[ExecuteAlways, DisallowMultipleComponent]
public class RoadBlocks : MonoBehaviour
{
    private const double k_Debounce = 0.3;

    [SerializeField] private RoadNetwork m_Network;
    [SerializeField] private RoadBlockSettings m_Settings = new();
    [Tooltip("Buildings pick from these at random.")]
    [SerializeField] private Material[] m_BuildingMaterials = Array.Empty<Material>();
    [SerializeField] private Material m_GroundMaterial;
    [Tooltip("Regenerate when the roads change. Off: only from the Regenerate button.")]
    [SerializeField] private bool m_AutoUpdate = true;

    private Mesh m_GroundMesh, m_BuildingMesh;
    private PitGeometry.CutSource m_GroundUncut;

    /// <summary>The ground as generated, before the pits cut it (null until generated with ground on).</summary>
    public PitGeometry.CutSource GroundUncut => m_GroundUncut;

    /// <summary>The ground as last generated, before road pits were cut into it (null until generated).</summary>
    public PitGeometry.CutSource UncutGround => m_Settings.ground ? m_GroundUncut : null;
    private RoadNetwork m_Subscribed;
    private double m_DirtySince = -1;
    private readonly Collider[] m_Overlaps = new Collider[16];

    public RoadNetwork Network => m_Network;
    public RoadBlockSettings Settings => m_Settings;
    public RoadBlocksBuilder.Result LastResult { get; private set; }

    /// <summary>Raised after every generation, so editor views can refresh.</summary>
    public event Action Generated;

    // ------------------------------------------------------------------ lifecycle

    private void OnEnable()
    {
        if (m_Network == null) m_Network = GetComponentInParent<RoadNetwork>();
        Subscribe();
#if UNITY_EDITOR
        EditorApplication.update += EditorUpdate;
        if (!Application.isPlaying)
        {
            // Creating the children while the scene loads isn't allowed.
            m_DirtySince = 0;
            return;
        }
#endif
        if (m_Network != null && m_Network.Frontage.Count > 0) Generate();
    }

    private void OnDisable()
    {
        if (m_Subscribed != null) m_Subscribed.Rebuilt -= OnNetworkRebuilt;
        m_Subscribed = null;
#if UNITY_EDITOR
        EditorApplication.update -= EditorUpdate;
#endif
    }

    private void OnDestroy()
    {
        foreach (Mesh mesh in new[] { m_GroundMesh, m_BuildingMesh })
        {
            if (mesh == null) continue;
            if (Application.isPlaying) Destroy(mesh);
            else DestroyImmediate(mesh);
        }
    }

    private void Subscribe()
    {
        if (m_Subscribed == m_Network) return;
        if (m_Subscribed != null) m_Subscribed.Rebuilt -= OnNetworkRebuilt;
        m_Subscribed = m_Network;
        if (m_Subscribed != null) m_Subscribed.Rebuilt += OnNetworkRebuilt;
    }

    private void OnNetworkRebuilt()
    {
        if (Application.isPlaying) Generate();
        else if (m_AutoUpdate) MarkDirty();
    }

    /// <summary>Regenerates shortly, once changes stop coming (a drag rebuilds the roads every frame).</summary>
    public void MarkDirty()
    {
#if UNITY_EDITOR
        m_DirtySince = EditorApplication.timeSinceStartup;
#endif
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        if (!Application.isPlaying && isActiveAndEnabled) MarkDirty();
    }

    private void Reset()
    {
        m_Network = GetComponentInParent<RoadNetwork>();
        var building = AssetDatabase.LoadAssetAtPath<Material>("Assets/_My/Materials/Greybox/Greybox Building.mat");
        var buildingAlt = AssetDatabase.LoadAssetAtPath<Material>("Assets/_My/Materials/Greybox/Greybox Building Alt.mat");
        m_BuildingMaterials = Array.FindAll(new[] { building, buildingAlt }, m => m != null);
        m_GroundMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/_My/Materials/Greybox/Greybox Terrace.mat");
    }

    private void EditorUpdate()
    {
        if (m_DirtySince < 0 || EditorApplication.timeSinceStartup - m_DirtySince < k_Debounce) return;
        m_DirtySince = -1;
        if (this != null && isActiveAndEnabled) Generate();
    }
#endif

    // ------------------------------------------------------------------ generation

    /// <summary>Rebuilds the ground and buildings from the network's last rebuild.</summary>
    public void Generate()
    {
        Subscribe();
        if (m_Network == null) return;

        MeshFilter ground = Part("Ground", ref m_GroundMesh, "Road Blocks Ground");
        MeshFilter buildings = Part("Buildings", ref m_BuildingMesh, "Road Blocks Buildings");
        int materials = Mathf.Max(1, m_BuildingMaterials.Length);
        Physics.SyncTransforms();
        LastResult = RoadBlocksBuilder.Build(m_Network, m_Settings, materials, ground.transform, m_GroundMesh,
                                            buildings.transform, m_BuildingMesh, Blocked);

        // The ground runs on under the sidewalks: road pits cut through it too (here, since it's rebuilt at runtime).
        // The uncut ground is kept so editing a pit can re-cut it without regenerating the blocks (RecutPits).
        m_GroundUncut = null;
        if (m_Settings.ground)
        {
            m_GroundUncut = new PitGeometry.CutSource(m_GroundMesh, ground.transform.localToWorldMatrix);
            RoadPit.CutInto(gameObject.scene, m_GroundUncut, m_GroundMesh);
        }

        ground.GetComponent<MeshRenderer>().sharedMaterial = m_GroundMaterial;
        buildings.GetComponent<MeshRenderer>().sharedMaterials =
            m_BuildingMaterials.Length > 0 ? m_BuildingMaterials : new Material[] { null };
        ground.gameObject.SetActive(m_Settings.ground);
        buildings.gameObject.SetActive(m_Settings.buildings);
        foreach (MeshFilter part in new[] { ground, buildings })
        {
            // Reassigning is what makes the collider re-cook a mesh that changed in place.
            var meshCollider = part.GetComponent<MeshCollider>();
            meshCollider.sharedMesh = null;
            meshCollider.sharedMesh = part.sharedMesh;
        }
        Generated?.Invoke();
    }

    /// <summary>
    /// Re-cuts the road pits into the ground from the uncut ground of the last <see cref="Generate"/> (much cheaper
    /// than generating again). <paramref name="recookCollider"/> false leaves the ground's collider as it was (live
    /// preview while a pit is dragged). <paramref name="outlines"/>: the scene's nested pit outlines when the caller has
    /// them already (the pit builder), else they're made here. Falls back to <see cref="Generate"/> when there is no uncut ground to start from.
    /// </summary>
    public void RecutPits(bool recookCollider, List<PitGeometry.Outline> outlines = null)
    {
        Transform ground = transform.Find("Ground");
        if (!m_Settings.ground) return;
        if (m_GroundUncut == null || m_GroundMesh == null || ground == null ||
            m_GroundUncut.toWorld != ground.localToWorldMatrix || m_GroundUncut.mesh != m_GroundMesh)
        {
            if (recookCollider) Generate();
            return;
        }
        if (outlines != null) PitGeometry.Cut(m_GroundUncut, outlines, m_GroundMesh, incremental: !recookCollider);
        else RoadPit.CutInto(gameObject.scene, m_GroundUncut, m_GroundMesh);
        if (!recookCollider) return;
        var meshCollider = ground.GetComponent<MeshCollider>();
        meshCollider.sharedMesh = null;
        meshCollider.sharedMesh = m_GroundMesh;
    }

    /// <summary>The named child with its mesh, renderer and collider, created if missing.</summary>
    private MeshFilter Part(string partName, ref Mesh mesh, string meshName)
    {
        Transform child = transform.Find(partName);
        if (child == null)
        {
            child = new GameObject(partName, typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshCollider)).transform;
            child.SetParent(transform, false);
        }
        child.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        child.localScale = Vector3.one;
        if (mesh == null)
            mesh = new Mesh { name = meshName, hideFlags = HideFlags.DontSave, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        var filter = child.GetComponent<MeshFilter>();
        filter.sharedMesh = mesh;
        return filter;
    }

    /// <summary>Whether a building box would overlap a collider that isn't the roads' or this add-on's own.</summary>
    private bool Blocked(Vector3 centre, Vector3 halfExtents, Quaternion rotation)
    {
        int count = Physics.OverlapBoxNonAlloc(centre, halfExtents, m_Overlaps, rotation, m_Settings.avoid,
                                               QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Transform t = m_Overlaps[i].transform;
            if (t.IsChildOf(transform) || (m_Network != null && t.IsChildOf(m_Network.transform))) continue;
            // The city pipeline's buildings stand on these very lots.
            if (t.GetComponentInParent<CityGenerated>(true) != null) continue;
            // Pits are holes in the street, not something a lot has to keep clear of.
            if (t.GetComponent<RoadPit>() != null) continue;
            return true;
        }
        return false;
    }
}
