using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

[Serializable]
public class RoadMarkingSettings
{
    [Tooltip("Height of the paint above the road surface, so it never z-fights with it.")]
    [Range(0.002f, 0.1f)] public float lift = 0.02f;

    [Tooltip("Sample spacing for the centre line carried across bends. Along roads the markings follow the road's own cross-sections (the profile's Spacing).")]
    [Range(0.25f, 4f)] public float spacing = 1f;

    [Tooltip("Random darkening per vertex, 0 = fresh paint. Breaks up long lines a little.")]
    [Range(0f, 0.5f)] public float wear = 0.15f;

    [Header("Centre line")]
    public bool centreLine = true;
    [ColorUsage(false)] public Color yellow = new(0.95f, 0.72f, 0.12f);
    [Tooltip("Width of each of the two yellow lines.")]
    [Min(0.02f)] public float lineWidth = 0.12f;
    [Tooltip("Gap between the two yellow lines.")]
    [Min(0f)] public float lineGap = 0.12f;
    [Tooltip("Where the street only bends (two roads at an angle), carry the centre line across the bend. Only when the " +
             "bend has no crossings (Crossings At Bends off).")]
    public bool bridgeBends = true;
    [Tooltip("How far short of a plaza or a dead end the centre line stops.")]
    [Min(0f)] public float endGap = 1.5f;

    [Header("Lane dashes")]
    public bool laneDashes = true;
    [ColorUsage(false)] public Color white = new(0.9f, 0.9f, 0.88f);
    [Tooltip("Roads at least this wide get a white dashed line down the middle of each half.")]
    [Min(0f)] public float laneMinWidth = 13f;
    [Min(0.02f)] public float dashWidth = 0.12f;
    [Min(0.1f)] public float dashLength = 3f;
    [Min(0.1f)] public float dashGap = 6f;

    [Header("Crossings")]
    [Tooltip("Zebra crossings where a road meets an intersection of three or more roads (see below for bends and plazas).")]
    public bool crossings = true;
    [Tooltip("Crossings also where two roads meet at an angle (a junction that only bends the street). Straight-on " +
             "joins and dead ends never get them.")]
    public bool crossingsAtBends = true;
    [Tooltip("Crossings also on each road where it meets a plaza, just outside the plaza's edge. The plaza itself " +
             "stays unmarked.")]
    public bool crossingsAtPlazas = true;
    [Tooltip("From the road's mouth (where the corner kerb ends) to the start of the crossing.")]
    [Min(0f)] public float crossingInset = 0.6f;
    [Tooltip("Along the road: how deep the crossing is.")]
    [Min(0.5f)] public float crossingDepth = 3.5f;
    [Min(0.05f)] public float stripeWidth = 0.5f;
    [Min(0.05f)] public float stripeGap = 0.5f;
    [Tooltip("Kept clear between the outermost stripes and the kerbs.")]
    [Min(0f)] public float stripeMargin = 0.4f;
    [Tooltip("Between the crossing and where the centre line stops.")]
    [Min(0f)] public float centreLineBack = 1.5f;
}

/// <summary>
/// An add-on for a <see cref="RoadNetwork"/>: painted road markings as flat geometry a little above the carriageway,
/// coloured by vertex colour (one material, no textures): a double yellow centre line, white lane dashes on wide
/// roads and zebra crossings at intersections, bends and plaza entrances. Plaza surfaces get none, and a road with <see cref="RoadSegment.noMarkings"/>
/// is left bare. Lives on a child of the network and rebuilds whenever the network does; road pits are cut out of it.
///
/// <para>Like the roads, the mesh is generated and never saved: the scene stores only the settings.</para>
/// </summary>
[ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public class RoadMarkings : MonoBehaviour
{
    [SerializeField] private RoadNetwork m_Network;
    [SerializeField] private RoadMarkingSettings m_Settings = new();

    private Mesh m_Mesh;
    private RoadNetwork m_Subscribed;

    public RoadNetwork Network => m_Network;
    public RoadMarkingSettings Settings => m_Settings;

    /// <summary>From the last rebuild: triangles, and how many were cut away by road pits.</summary>
    public int Triangles { get; private set; }
    public int CutTriangles { get; private set; }

    private void OnEnable()
    {
        if (m_Network == null) m_Network = GetComponentInParent<RoadNetwork>();
        Subscribe();
        if (m_Network == null) return;
        // The network may not have built yet (its OnEnable can run after ours); building it calls us back.
        if (m_Network.Spans.Count == 0 && m_Network.Roads.Count > 0) m_Network.Rebuild();
        else Rebuild();
    }

    private void OnDisable()
    {
        if (m_Subscribed != null) m_Subscribed.Rebuilt -= Rebuild;
        m_Subscribed = null;
    }

    private void OnDestroy()
    {
        if (m_Mesh == null) return;
        if (Application.isPlaying) Destroy(m_Mesh);
        else DestroyImmediate(m_Mesh);
    }

#if UNITY_EDITOR
    private void Reset()
    {
        m_Network = GetComponentInParent<RoadNetwork>();
        var renderer = GetComponent<MeshRenderer>();
        renderer.sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/_My/Materials/Road Markings.mat");
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    private void OnValidate()
    {
        EditorApplication.delayCall += () =>
        {
            if (this != null && isActiveAndEnabled) Rebuild();
        };
    }
#endif

    private void Subscribe()
    {
        if (m_Subscribed == m_Network) return;
        if (m_Subscribed != null) m_Subscribed.Rebuilt -= Rebuild;
        m_Subscribed = m_Network;
        if (m_Subscribed != null) m_Subscribed.Rebuilt += Rebuild;
    }

    /// <summary>Regenerates the markings from the network's last build, then cuts the scene's road pits out of them.</summary>
    public void Rebuild()
    {
        if (this == null) return;
        Subscribe();
        if (m_Mesh == null) m_Mesh = new Mesh { name = "Road Markings", hideFlags = HideFlags.DontSave };
        if (m_Network != null)
        {
            Matrix4x4 toLocal = transform.worldToLocalMatrix * m_Network.transform.localToWorldMatrix;
            Triangles = RoadMarkingsBuilder.Build(m_Network, m_Settings, toLocal, m_Mesh);
            CutTriangles = Triangles > 0 ? RoadPit.CutInto(gameObject.scene, m_Mesh, transform.localToWorldMatrix) : 0;
        }
        else m_Mesh.Clear();
        GetComponent<MeshFilter>().sharedMesh = m_Mesh;
    }
}
