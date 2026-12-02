using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

public enum RoadNodeKind
{
    /// <summary>A point roads meet at. Two roads pass through it; three or more make an intersection.</summary>
    Junction,
    /// <summary>An open paved area with its own outline. Roads end at its edge.</summary>
    Plaza,
}

/// <summary>A point in a <see cref="RoadNetwork"/>, in the network's local space.</summary>
[Serializable]
public class RoadNode
{
    public int id;
    public Vector3 position;
    public RoadNodeKind kind;

    [Tooltip("Plaza only: the outline's corners, relative to the node (y is ignored).")]
    public List<Vector3> outline = new();

    [Tooltip("Plaza only: round the outline through its corners instead of joining them with straight edges.")]
    public bool smoothOutline = true;

    [Tooltip("Plaza only: per corner, true for a sharp corner on an otherwise smooth outline. Missing entries are smooth.")]
    public List<bool> sharp = new();

    [Tooltip("Wall point only: the id of the plaza whose wall this node sits on (0 or less: not on a wall).")]
    public int plaza;

    [Tooltip("Wall point only: where on the plaza's wall, as a fraction of the way round its outline (0..1).")]
    public float wallT;

    /// <summary>A node pinned to a plaza's wall, where a road joins that plaza.</summary>
    public bool IsWallPoint => plaza > 0;

    /// <summary>Whether outline corner <paramref name="index"/> is a hard corner.</summary>
    public bool IsSharp(int index) => !smoothOutline || (index < sharp.Count && sharp[index]);

    public void SetSharp(int index, bool value)
    {
        while (sharp.Count < outline.Count) sharp.Add(false);
        sharp[index] = value;
    }

    /// <summary>Inserts an outline corner, keeping <see cref="sharp"/> in step.</summary>
    public void InsertCorner(int index, Vector3 offset, bool isSharp = false)
    {
        while (sharp.Count < outline.Count) sharp.Add(false);
        outline.Insert(index, offset);
        sharp.Insert(index, isSharp);
    }

    public void RemoveCorner(int index)
    {
        outline.RemoveAt(index);
        if (index < sharp.Count) sharp.RemoveAt(index);
    }

    /// <summary>Replaces the outline; every corner gets <paramref name="isSharp"/>.</summary>
    public void SetOutline(IEnumerable<Vector3> offsets, bool isSharp)
    {
        outline = new List<Vector3>(offsets);
        sharp = new List<bool>();
        for (int i = 0; i < outline.Count; i++) sharp.Add(isSharp);
    }
}

/// <summary>
/// A road between two nodes: a cubic Bézier from <see cref="startNode"/> to <see cref="endNode"/>. A tangent the user
/// hasn't dragged is worked out from the neighbours (see <see cref="RoadNetwork.GetBezier"/>).
/// </summary>
[Serializable]
public class RoadSegment
{
    public int id;
    public int startNode;
    public int endNode;

    public bool customStartTangent;
    public bool customEndTangent;

    [Tooltip("Second control point, relative to the start node.")]
    public Vector3 startTangent;

    [Tooltip("Third control point, relative to the end node.")]
    public Vector3 endTangent;

    [Tooltip("Carriageway width in metres. 0 uses the network's.")]
    [Min(0f)] public float widthOverride;

    [Tooltip("Leave this road without painted markings (centre line, lane dashes, crossings). See RoadMarkings.")]
    public bool noMarkings;

    [Tooltip("Off: parked cars at the Road Props add-on's density. On: at Car Density below.")]
    public bool customCarDensity;

    [Tooltip("Parked cars per 100 m of kerb, each side, when Custom Car Density is on.")]
    [Min(0f)] public float carDensity = 4f;

    [Tooltip("This road's own seed for the Road Props add-on: change it to re-roll just this road.")]
    public int propSeed;
}

[Serializable]
public class RoadProfile
{
    [Tooltip("Carriageway width, kerb to kerb, in metres.")]
    [Min(0.5f)] public float roadWidth = 7f;

    [Tooltip("Sidewalk width on each side, in metres.")]
    [Min(0f)] public float sidewalkWidth = 2.5f;

    [Tooltip("Height of the sidewalk above the road.")]
    [Min(0f)] public float kerbHeight = 0.15f;

    [Tooltip("How far the sidewalk's outer face reaches below the road, to hide gaps against uneven ground.")]
    [Min(0f)] public float skirtDepth = 0.3f;

    [Tooltip("Radius of the sidewalk's outer corner at intersections.")]
    [Min(0.25f)] public float cornerRadius = 2f;

    [Tooltip("Distance between cross-sections along a road. Smaller is smoother on curves.")]
    [Range(0.25f, 10f)] public float spacing = 1f;
}

/// <summary>
/// A graph of roads with sidewalks, built into one mesh: submesh 0 is the carriageway, 1 the sidewalks and kerbs.
/// Edit it in the Scene view with the Road Network tool.
///
/// <para>
/// The mesh is generated whenever the network loads or changes and is never saved, so the scene stores only the
/// graph. A <see cref="MeshCollider"/> on the same GameObject gets the mesh too.
/// </para>
/// </summary>
[ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public class RoadNetwork : MonoBehaviour
{
    [SerializeField] private RoadProfile m_Profile = new();
    [SerializeField, HideInInspector] private List<RoadNode> m_Nodes = new();
    [SerializeField, HideInInspector] private List<RoadSegment> m_Roads = new();
    [SerializeField, HideInInspector] private int m_NextId = 1;

    private Mesh m_Mesh;
    private readonly List<List<Vector3>> m_Frontage = new();
    private readonly List<bool> m_FrontageCaps = new();
    private readonly List<RoadMeshBuilder.SidewalkEdges> m_Sidewalks = new();
    private readonly List<RoadMeshBuilder.RoadSpan> m_Spans = new();

    public RoadProfile Profile => m_Profile;

    /// <summary>
    /// From the last rebuild, in local space: the outer edge of every sidewalk and a line across each dead end, at road
    /// level with the paved side on the left. See <see cref="RoadBlocks"/>.
    /// </summary>
    public IReadOnlyList<List<Vector3>> Frontage => m_Frontage;

    /// <summary>One per <see cref="Frontage"/> line: true for a line across a dead end, false for a sidewalk edge.</summary>
    public IReadOnlyList<bool> FrontageCaps => m_FrontageCaps;

    /// <summary>From the last rebuild, in local space: each sidewalk piece's kerb and outer edge at road level.</summary>
    public IReadOnlyList<RoadMeshBuilder.SidewalkEdges> Sidewalks => m_Sidewalks;

    /// <summary>From the last rebuild: each road's built stretch (between its setbacks) and what its ends meet.</summary>
    public IReadOnlyList<RoadMeshBuilder.RoadSpan> Spans => m_Spans;
    public IReadOnlyList<RoadNode> Nodes => m_Nodes;
    public IReadOnlyList<RoadSegment> Roads => m_Roads;

    /// <summary>Raised after every rebuild, so editor views can redraw.</summary>
    public event Action Rebuilt;

    // ------------------------------------------------------------------ lifecycle

    private void OnEnable() => Rebuild();

    private void OnDestroy()
    {
        if (m_Mesh == null) return;
        if (Application.isPlaying) Destroy(m_Mesh);
        else DestroyImmediate(m_Mesh);
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        // Undo and Inspector edits land here; meshes can't be touched inside OnValidate itself.
        EditorApplication.delayCall += () =>
        {
            if (this != null) Rebuild();
        };
    }

    private void Reset()
    {
        m_Nodes.Clear();
        m_Roads.Clear();
        m_NextId = 1;
        RoadNode a = AddNode(new Vector3(0f, 0f, -10f));
        RoadNode b = AddNode(new Vector3(0f, 0f, 10f));
        Connect(a.id, b.id);

        var street = AssetDatabase.LoadAssetAtPath<Material>("Assets/SpookyFalls/Materials/SF_Road.mat");
        var pavement = AssetDatabase.LoadAssetAtPath<Material>("Assets/SpookyFalls/Materials/SF_Sidewalk.mat");
        if (street != null && pavement != null)
            GetComponent<MeshRenderer>().sharedMaterials = new[] { street, pavement };
        if (!TryGetComponent(out MeshCollider _)) gameObject.AddComponent<MeshCollider>();
        Rebuild();
    }
#endif

    /// <summary>Regenerates the mesh from the graph.</summary>
    public void Rebuild()
    {
        if (m_Mesh == null)
        {
            m_Mesh = new Mesh { name = "Road Network", hideFlags = HideFlags.DontSave };
            m_Mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        }
        ResolveWallPoints();
        RoadMeshBuilder.Build(this, m_Mesh, m_Frontage, m_FrontageCaps, m_Sidewalks, m_Spans);
        GetComponent<MeshFilter>().sharedMesh = m_Mesh;
        if (TryGetComponent(out MeshCollider meshCollider))
        {
            // Reassigning is what makes the collider re-cook a mesh that changed in place.
            meshCollider.sharedMesh = null;
            meshCollider.sharedMesh = m_Mesh;
        }
        Rebuilt?.Invoke();
    }

    // ------------------------------------------------------------------ queries

    public RoadNode FindNode(int id) => m_Nodes.Find(n => n.id == id);
    public RoadSegment FindRoad(int id) => m_Roads.Find(r => r.id == id);

    /// <summary>Roads that start or end at node <paramref name="nodeId"/>.</summary>
    public List<RoadSegment> RoadsAt(int nodeId) => m_Roads.FindAll(r => r.startNode == nodeId || r.endNode == nodeId);

    /// <summary>
    /// The street <paramref name="road"/> belongs to: it and every road it continues into through junctions with
    /// exactly two roads. Intersections, dead ends and plazas end a street.
    /// </summary>
    public List<RoadSegment> StreetOf(RoadSegment road)
    {
        var street = new List<RoadSegment> { road };
        var seen = new HashSet<int> { road.id };
        for (int i = 0; i < street.Count; i++)
        {
            RoadSegment current = street[i];
            foreach (int nodeId in new[] { current.startNode, current.endNode })
            {
                RoadNode node = FindNode(nodeId);
                if (node == null || node.kind != RoadNodeKind.Junction) continue;
                List<RoadSegment> at = RoadsAt(nodeId);
                if (at.Count != 2) continue;
                foreach (RoadSegment next in at)
                    if (seen.Add(next.id)) street.Add(next);
            }
        }
        return street;
    }

    public float RoadWidth(RoadSegment road) => road.widthOverride > 0f ? road.widthOverride : m_Profile.roadWidth;

    /// <summary>The road's control points in local space: start node, two tangent points, end node.</summary>
    public void GetBezier(RoadSegment road, out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3)
    {
        RoadNode a = FindNode(road.startNode), b = FindNode(road.endNode);
        p0 = a.position;
        p3 = b.position;
        p1 = p0 + Tangent(road, a, b, road.customStartTangent, road.startTangent);
        p2 = p3 + Tangent(road, b, a, road.customEndTangent, road.endTangent);
    }

    /// <summary>
    /// The tangent at <paramref name="node"/> towards <paramref name="other"/>. A junction with exactly two roads
    /// gets a smooth (Catmull-Rom) tangent so a chain of roads reads as one curve; every other end points straight
    /// at the far node, which makes a road with two such ends straight.
    /// </summary>
    private Vector3 Tangent(RoadSegment road, RoadNode node, RoadNode other, bool custom, Vector3 stored)
    {
        if (custom) return stored;
        Vector3 chord = other.position - node.position;
        Vector3 direction = chord;
        if (WallOf(node) is { } plaza)
        {
            // Off a plaza's wall the road leaves square to it, then bends towards wherever it's going.
            RoadMeshBuilder.OutlinePoint(RoadMeshBuilder.PlazaOutline(plaza), node.wallT, out Vector3 outward);
            if (outward.sqrMagnitude > 1e-6f) direction = outward;
        }
        else if (node.kind == RoadNodeKind.Junction)
        {
            List<RoadSegment> roads = RoadsAt(node.id);
            if (roads.Count == 2)
            {
                RoadSegment previous = roads[0] == road ? roads[1] : roads[0];
                RoadNode far = FindNode(previous.startNode == node.id ? previous.endNode : previous.startNode);
                Vector3 smooth = other.position - far.position;
                if (smooth.sqrMagnitude > 1e-4f) direction = smooth;
            }
        }
        return direction.normalized * (chord.magnitude / 3f);
    }

    // ------------------------------------------------------------------ edits (callers record Undo and Rebuild)

    public RoadNode AddNode(Vector3 localPosition)
    {
        var node = new RoadNode { id = m_NextId++, position = localPosition };
        m_Nodes.Add(node);
        return node;
    }

    /// <summary>Adds a road from <paramref name="a"/> to <paramref name="b"/>; null if they're the same or already joined.</summary>
    public RoadSegment Connect(int a, int b)
    {
        if (a == b || FindNode(a) == null || FindNode(b) == null) return null;
        // A wall point carries one road; another road from it really comes off the plaza, at a wall point of its own.
        a = PlazaInsteadOfBusyWallPoint(a);
        b = PlazaInsteadOfBusyWallPoint(b);
        if (a == b) return null;
        if (m_Roads.Exists(r => (r.startNode == a && r.endNode == b) || (r.startNode == b && r.endNode == a))) return null;
        var road = new RoadSegment { id = m_NextId++, startNode = a, endNode = b };
        m_Roads.Add(road);
        AttachToWalls(road);
        return road;
    }

    /// <summary>Removes the node and every road attached to it. Wall points of a removed plaza come loose.</summary>
    public void RemoveNode(int id)
    {
        m_Roads.RemoveAll(r => r.startNode == id || r.endNode == id);
        m_Nodes.RemoveAll(n => n.id == id);
        foreach (RoadNode node in m_Nodes)
            if (node.plaza == id) node.plaza = 0;
    }

    // ------------------------------------------------------------------ plaza walls

    private int PlazaInsteadOfBusyWallPoint(int nodeId)
    {
        RoadNode node = FindNode(nodeId);
        return node != null && WallOf(node) is { } plaza && RoadsAt(nodeId).Count > 0 ? plaza.id : nodeId;
    }

    /// <summary>The plaza whose wall <paramref name="node"/> sits on, or null.</summary>
    public RoadNode WallOf(RoadNode node)
    {
        if (!node.IsWallPoint) return null;
        RoadNode plaza = FindNode(node.plaza);
        return plaza is { kind: RoadNodeKind.Plaza } && plaza.outline.Count >= 3 ? plaza : null;
    }

    /// <summary>Puts every wall point back on its plaza's outline (they follow the plaza as it moves or changes shape).</summary>
    public void ResolveWallPoints()
    {
        foreach (RoadNode node in m_Nodes)
        {
            if (!node.IsWallPoint) continue;
            if (WallOf(node) is not { } plaza)
            {
                node.plaza = 0;
                continue;
            }
            node.position = RoadMeshBuilder.OutlinePoint(RoadMeshBuilder.PlazaOutline(plaza), node.wallT, out _);
        }
    }

    /// <summary>Moves a wall point to the spot on its wall nearest <paramref name="local"/>.</summary>
    public void PlaceWallPoint(RoadNode node, Vector3 local)
    {
        if (WallOf(node) is not { } plaza) return;
        List<Vector3> outline = RoadMeshBuilder.PlazaOutline(plaza);
        node.wallT = RoadMeshBuilder.OutlineParam(outline, local);
        node.position = RoadMeshBuilder.OutlinePoint(outline, node.wallT, out _);
    }

    /// <summary>
    /// Re-attaches any end of <paramref name="road"/> that's on a plaza's centre to a new wall point, where the line
    /// from the centre towards the road's other end crosses the outline. Roads always join plazas at the wall.
    /// </summary>
    public void AttachToWalls(RoadSegment road)
    {
        for (int end = 0; end < 2; end++)
        {
            int nodeId = end == 0 ? road.startNode : road.endNode;
            RoadNode plaza = FindNode(nodeId);
            if (plaza is not { kind: RoadNodeKind.Plaza } || plaza.outline.Count < 3) continue;
            RoadNode other = FindNode(end == 0 ? road.endNode : road.startNode);
            if (other == null) continue;

            List<Vector3> outline = RoadMeshBuilder.PlazaOutline(plaza);
            Vector3 towards = other.position - plaza.position;
            float t = RoadMeshBuilder.OutlineParam(outline,
                RoadMeshBuilder.OutlineCrossing(outline, plaza.position, towards) ?? plaza.position + towards);
            RoadNode wall = AddNode(RoadMeshBuilder.OutlinePoint(outline, t, out _));
            wall.plaza = plaza.id;
            wall.wallT = t;
            if (end == 0)
            {
                road.startNode = wall.id;
                road.customStartTangent = false;
            }
            else
            {
                road.endNode = wall.id;
                road.customEndTangent = false;
            }
        }
    }

    /// <summary>Moves every road on <paramref name="plaza"/>'s centre onto its wall (see <see cref="AttachToWalls(RoadSegment)"/>).</summary>
    public void AttachToWalls(RoadNode plaza)
    {
        foreach (RoadSegment road in RoadsAt(plaza.id)) AttachToWalls(road);
    }

    public void RemoveRoad(int id) => m_Roads.RemoveAll(r => r.id == id);

    /// <summary>
    /// Welds node <paramref name="fromId"/> into <paramref name="intoId"/>: its roads now end at
    /// <paramref name="intoId"/> and it's removed. A road that would join <paramref name="intoId"/> to itself, or
    /// duplicate one it already has, is dropped. <paramref name="intoId"/> keeps its kind and position.
    /// </summary>
    public void MergeNode(int fromId, int intoId)
    {
        if (fromId == intoId || FindNode(fromId) == null || FindNode(intoId) == null) return;
        foreach (RoadSegment road in RoadsAt(fromId))
        {
            int other = road.startNode == fromId ? road.endNode : road.startNode;
            bool redundant = other == intoId || m_Roads.Exists(r => r != road &&
                ((r.startNode == other && r.endNode == intoId) || (r.startNode == intoId && r.endNode == other)));
            if (redundant)
            {
                m_Roads.Remove(road);
                continue;
            }
            if (road.startNode == fromId) road.startNode = intoId;
            else road.endNode = intoId;
        }
        m_Nodes.RemoveAll(n => n.id == fromId);
        // Merged into a plaza: the roads join at its wall, not its centre.
        if (FindNode(intoId) is { kind: RoadNodeKind.Plaza } plaza) AttachToWalls(plaza);
    }

    /// <summary>
    /// Splits <paramref name="road"/> at curve parameter <paramref name="t"/> with a new node. A road with a dragged
    /// tangent keeps its exact shape (de Casteljau); a fully automatic one stays automatic.
    /// </summary>
    public RoadNode SplitRoad(RoadSegment road, float t)
    {
        GetBezier(road, out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);
        Vector3 a = Vector3.Lerp(p0, p1, t), b = Vector3.Lerp(p1, p2, t), c = Vector3.Lerp(p2, p3, t);
        Vector3 d = Vector3.Lerp(a, b, t), e = Vector3.Lerp(b, c, t), f = Vector3.Lerp(d, e, t);

        RoadNode node = AddNode(f);
        var second = new RoadSegment
        {
            id = m_NextId++, startNode = node.id, endNode = road.endNode, widthOverride = road.widthOverride,
        };
        m_Roads.Add(second);
        road.endNode = node.id;

        if (road.customStartTangent || road.customEndTangent)
        {
            road.customStartTangent = road.customEndTangent = second.customStartTangent = second.customEndTangent = true;
            road.startTangent = a - p0;
            road.endTangent = d - f;
            second.startTangent = e - f;
            second.endTangent = c - p3;
        }
        return node;
    }

    /// <summary>Makes <paramref name="node"/> a plaza, giving it an octagonal outline if it has none.</summary>
    public void MakePlaza(RoadNode node)
    {
        node.kind = RoadNodeKind.Plaza;
        node.plaza = 0;
        if (node.outline.Count < 3) node.SetOutline(RegularPolygon(Mathf.Max(8f, m_Profile.roadWidth * 1.5f), 8), false);
        AttachToWalls(node);
    }

    /// <summary>Corners of a regular polygon around the origin, flat on XZ, with no corner straight ahead.</summary>
    public static List<Vector3> RegularPolygon(float radius, int sides)
    {
        var corners = new List<Vector3>(sides);
        for (int i = 0; i < sides; i++)
        {
            float angle = (i + 0.5f) * Mathf.PI * 2f / sides;
            corners.Add(new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius);
        }
        return corners;
    }
}
