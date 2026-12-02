using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Unity.Pipeline.Commands;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// The road network as Unity CLI tools (<c>unity command road &lt;name&gt;</c>), so an agent can read and edit roads
/// without the Scene view: <c>road list</c>, <c>road get</c>, then <c>road add_path</c>, <c>road branch</c>,
/// <c>road set_node</c> and the rest.
///
/// <list type="bullet">
/// <item>A network is addressed with <c>--network</c> (name, hierarchy path or instance id); it can be left out
/// when only one is loaded.</item>
/// <item>Positions are <c>"x,y,z"</c> (or <c>"x,z"</c> at the network's height) in world space unless
/// <c>--space local</c>. Plaza outline corners are always offsets from the plaza's node, as <c>"x,z;x,z;..."</c>.</item>
/// <item>Every edit is one Undo step and rebuilds the mesh. The scene is marked dirty but not saved: use
/// <c>scene save</c>.</item>
/// </list>
/// </summary>
internal static class RoadNetworkCliCommands
{
    private const string k_Group = "road";
    private const string k_Tag = "roads";

    private const string k_NetworkHelp = "Network name, hierarchy path or instance id. Optional when only one is loaded.";
    private const string k_SpaceHelp = "'world' (default) or 'local' to the network's transform.";

    // ------------------------------------------------------------------ read

    [CliCommand(k_Group, "list", "List the road networks in the loaded scenes: name, path, instance id, node and road counts.", Tags = new[] { k_Tag })]
    private static object List()
    {
        return new
        {
            networks = Networks().Select(n => (object)new
            {
                name = n.name, path = Path(n.transform), instanceId = Id(n), scene = n.gameObject.scene.path,
                nodes = n.Nodes.Count, roads = n.Roads.Count,
            }).ToList(),
        };
    }

    [CliCommand(k_Group, "get",
        "Everything about one network: profile, nodes (id, world/local position, kind, how many roads, plaza outline) " +
        "and roads (id, nodes, width, length, midpoint, control points). Read this before editing.",
        Tags = new[] { k_Tag })]
    private static object Get([CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        return Describe(net);
    }

    // ------------------------------------------------------------------ create

    [CliCommand(k_Group, "create_network",
        "Create an empty road network GameObject (road + pavement greybox materials, MeshCollider) in the active scene.",
        Tags = new[] { k_Tag })]
    private static object CreateNetwork(
        [CliArg("name", "GameObject name.")] string name = "Road Network",
        [CliArg("position", "World position 'x,y,z'.")] string position = "0,0,0",
        [CliArg("parent", "Hierarchy path or instance id of the parent. Optional.")] string parent = null)
    {
        BeginUndo("Create Road Network");
        var go = new GameObject(name);
        Undo.RegisterCreatedObjectUndo(go, "Create Road Network");
        if (!string.IsNullOrEmpty(parent))
        {
            GameObject p = FindGameObject(parent) ?? throw new ArgumentException($"Parent '{parent}' not found.");
            Undo.SetTransformParent(go.transform, p.transform, "Create Road Network");
        }
        go.transform.position = ParseVector(position, 0f);
        RoadNetwork net = go.AddComponent<RoadNetwork>();
        // AddComponent runs Reset, which lays a starter road; an agent wants a blank network.
        foreach (RoadNode node in net.Nodes.ToList()) net.RemoveNode(node.id);
        net.Rebuild();
        MarkDirty(net);
        Undo.IncrementCurrentGroup();
        return Describe(net);
    }

    [CliCommand(k_Group, "add_node",
        "Add a node at a position, optionally joined by a new road to an existing node. Returns the new node id.",
        Tags = new[] { k_Tag })]
    private static object AddNode(
        [CliArg("position", "'x,y,z', or 'x,z' at the network's height.", Required = true)] string position,
        [CliArg("connect_to", "Id of a node to join it to with a road. Optional.")] int connect_to = -1,
        [CliArg("kind", "'junction' (default) or 'plaza'.")] string kind = "junction",
        [CliArg("space", k_SpaceHelp)] string space = "world",
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        Record(net, "Add Road Node");
        RoadNode node = net.AddNode(ToLocal(net, position, space));
        if (ParseKind(kind) == RoadNodeKind.Plaza) net.MakePlaza(node);
        int road = -1;
        if (connect_to >= 0) road = RequireConnect(net, RequireNode(net, connect_to).id, node.id).id;
        return Commit(net, new { node = node.id, road });
    }

    [CliCommand(k_Group, "add_path",
        "Lay a chain of roads through a list of points in one step: a node per point, a road between each pair. " +
        "Optionally start from and/or end on existing nodes. Returns the new node and road ids in order.",
        Tags = new[] { k_Tag })]
    private static object AddPath(
        [CliArg("points", "Points separated by ';', each 'x,y,z' or 'x,z', e.g. '0,0;0,30;20,50'.", Required = true)] string points,
        [CliArg("from_node", "Existing node the path starts from. Optional.")] int from_node = -1,
        [CliArg("to_node", "Existing node the path ends on. Optional.")] int to_node = -1,
        [CliArg("space", k_SpaceHelp)] string space = "world",
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        string[] parts = points.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 && (from_node < 0 || to_node < 0)) throw new ArgumentException("No points given.");
        if (from_node >= 0) RequireNode(net, from_node);
        if (to_node >= 0) RequireNode(net, to_node);

        Record(net, "Add Road Path");
        var nodes = new List<int>();
        var roads = new List<int>();
        int previous = from_node;
        foreach (string part in parts)
        {
            RoadNode node = net.AddNode(ToLocal(net, part, space));
            nodes.Add(node.id);
            if (previous >= 0) roads.Add(RequireConnect(net, previous, node.id).id);
            previous = node.id;
        }
        if (to_node >= 0 && previous >= 0) roads.Add(RequireConnect(net, previous, to_node).id);
        return Commit(net, new { nodes, roads });
    }

    [CliCommand(k_Group, "extend",
        "Continue a road from its end node: a new node --distance metres on, straight ahead along the road's " +
        "direction at that end, or turned by --angle degrees (positive = left/counter-clockwise from above). " +
        "Returns the new node and road ids.",
        Tags = new[] { k_Tag })]
    private static object Extend(
        [CliArg("node", "End node to extend from (one road attached).", Required = true)] int node,
        [CliArg("distance", "Length of the new road in metres.", Required = true)] float distance,
        [CliArg("angle", "Turn from straight on, degrees; 90 = square left, -90 = square right.")] float angle = 0f,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        RoadNode from = RequireNode(net, node);
        List<RoadSegment> roads = net.RoadsAt(from.id);
        if (roads.Count != 1) throw new ArgumentException($"Node {node} has {roads.Count} roads; extend needs an end node with exactly one.");
        if (distance <= 0f) throw new ArgumentException("--distance must be positive.");

        net.GetBezier(roads[0], out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);
        Vector3 on = roads[0].startNode == from.id ? p0 - p1 : p3 - p2;
        on.y = 0f;
        if (on.sqrMagnitude < 1e-6f) on = roads[0].startNode == from.id ? p0 - p3 : p3 - p0;
        on.y = 0f;
        Vector3 direction = Quaternion.AngleAxis(-angle, Vector3.up) * on.normalized;

        Record(net, "Extend Road");
        RoadNode added = net.AddNode(from.position + direction * distance);
        RoadSegment road = RequireConnect(net, from.id, added.id);
        return Commit(net, new { node = added.id, road = road.id });
    }

    [CliCommand(k_Group, "merge",
        "Weld one node into another, as dropping it on it in the Scene view does: its roads re-attach to --into and it " +
        "is removed (a road that would join --into to itself, or duplicate one, is dropped). E.g. merge a road's end " +
        "node into a plaza to connect the road to it.",
        Tags = new[] { k_Tag })]
    private static object Merge(
        [CliArg("node", "Node to weld away.", Required = true)] int node,
        [CliArg("into", "Node that stays.", Required = true)] int into,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        RequireNode(net, node);
        RequireNode(net, into);
        if (node == into) throw new ArgumentException("--node and --into are the same node.");
        Record(net, "Merge Road Nodes");
        net.MergeNode(node, into);
        return Commit(net, new { node = into, roads = net.RoadsAt(into).Select(r => r.id).ToList() });
    }

    [CliCommand(k_Group, "attach_walls",
        "Move roads that join a plaza at its centre onto its wall: each gets a wall point (a node pinned to the " +
        "plaza's outline, slid along it with move_node) where its line crosses the outline. New connections do this " +
        "on their own; this converts older ones. Without --node, every plaza in the network.",
        Tags = new[] { k_Tag })]
    private static object AttachWalls(
        [CliArg("node", "Plaza node id. Optional: all plazas when left out.")] int node = -1,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        List<RoadNode> plazas = node >= 0
            ? new List<RoadNode> { RequireNode(net, node) }
            : net.Nodes.Where(n => n.kind == RoadNodeKind.Plaza).ToList();
        Record(net, "Attach Roads To Plaza Walls");
        int before = net.Nodes.Count;
        foreach (RoadNode plaza in plazas)
            if (plaza.kind == RoadNodeKind.Plaza) net.AttachToWalls(plaza);
        return Commit(net, new
        {
            wallPoints = net.Nodes.Skip(before).Select(n => new { id = n.id, plaza = n.plaza, world = Format(net.transform.TransformPoint(n.position)) }).ToList(),
        });
    }

    [CliCommand(k_Group, "connect", "Join two existing nodes with a road. Returns the road id.", Tags = new[] { k_Tag })]
    private static object Connect(
        [CliArg("a", "First node id.", Required = true)] int a,
        [CliArg("b", "Second node id.", Required = true)] int b,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        RequireNode(net, a);
        RequireNode(net, b);
        Record(net, "Connect Road Nodes");
        return Commit(net, new { road = RequireConnect(net, a, b).id });
    }

    [CliCommand(k_Group, "split",
        "Split a road with a new node at curve parameter t (0 = start node, 1 = end node). Returns the new node id " +
        "and the id of the second half (the first half keeps the road's id).",
        Tags = new[] { k_Tag })]
    private static object Split(
        [CliArg("road", "Road id.", Required = true)] int road,
        [CliArg("t", "Where along the road, 0..1.")] float t = 0.5f,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        RoadSegment segment = RequireRoad(net, road);
        Record(net, "Split Road");
        RoadNode node = net.SplitRoad(segment, Mathf.Clamp(t, 0.01f, 0.99f));
        int second = net.RoadsAt(node.id).First(r => r.id != segment.id).id;
        return Commit(net, new { node = node.id, firstRoad = segment.id, secondRoad = second });
    }

    [CliCommand(k_Group, "branch",
        "Branch a new road off an existing one: split it at t and run a road from the split to a new node at " +
        "'position' (or to an existing node with --to_node). Makes a T-junction. Returns the new ids.",
        Tags = new[] { k_Tag })]
    private static object Branch(
        [CliArg("road", "Road id to branch off.", Required = true)] int road,
        [CliArg("t", "Where along it, 0..1.")] float t = 0.5f,
        [CliArg("position", "Far end of the branch, 'x,y,z' or 'x,z'. Ignored with --to_node.")] string position = null,
        [CliArg("to_node", "Existing node to run the branch to instead. Optional.")] int to_node = -1,
        [CliArg("space", k_SpaceHelp)] string space = "world",
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        RoadSegment segment = RequireRoad(net, road);
        if (to_node < 0 && string.IsNullOrEmpty(position)) throw new ArgumentException("Give --position or --to_node.");
        if (to_node >= 0) RequireNode(net, to_node);

        Record(net, "Branch Road");
        RoadNode junction = net.SplitRoad(segment, Mathf.Clamp(t, 0.01f, 0.99f));
        int end = to_node >= 0 ? to_node : net.AddNode(ToLocal(net, position, space)).id;
        RoadSegment branch = RequireConnect(net, junction.id, end);
        return Commit(net, new { junction = junction.id, end, branch = branch.id });
    }

    // ------------------------------------------------------------------ change

    [CliCommand(k_Group, "move_node", "Move a node. Plaza outlines move with their node.", Tags = new[] { k_Tag })]
    private static object MoveNode(
        [CliArg("node", "Node id.", Required = true)] int node,
        [CliArg("position", "'x,y,z', or 'x,z' at the network's height.", Required = true)] string position,
        [CliArg("space", k_SpaceHelp)] string space = "world",
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        RoadNode n = RequireNode(net, node);
        Record(net, "Move Road Node");
        // A wall point goes to the nearest spot on its plaza's wall.
        if (net.WallOf(n) != null) net.PlaceWallPoint(n, ToLocal(net, position, space));
        else n.position = ToLocal(net, position, space);
        return Commit(net, new { node = n.id });
    }

    [CliCommand(k_Group, "move_nodes",
        "Move several nodes by the same offset (one Undo step). Plaza outlines move with their nodes.", Tags = new[] { k_Tag })]
    private static object MoveNodes(
        [CliArg("nodes", "Node ids, comma separated: '4,5,6'.", Required = true)] string nodes,
        [CliArg("offset", "World-space offset 'x,y,z', or 'x,z' for a flat move.", Required = true)] string offset,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        List<RoadNode> targets = nodes.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s.Trim(), out int id) ? RequireNode(net, id) : throw new ArgumentException($"'{s}' isn't a node id."))
            .Distinct().ToList();
        Vector3 delta = net.transform.InverseTransformVector(ParseVector(offset, 0f));
        Record(net, "Move Road Nodes");
        foreach (RoadNode n in targets) n.position += delta;
        return Commit(net, new { moved = targets.Select(n => n.id).ToList() });
    }

    [CliCommand(k_Group, "set_node",
        "Change a node: its kind (junction/plaza; a new plaza gets an octagonal outline), plaza outline corners " +
        "(offsets from the node, 'x,z;x,z;...', at least 3; a new outline starts all smooth), which corners are " +
        "sharp, outline smoothing. Unset arguments are left alone.",
        Tags = new[] { k_Tag })]
    private static object SetNode(
        [CliArg("node", "Node id.", Required = true)] int node,
        [CliArg("kind", "'junction' or 'plaza'.")] string kind = null,
        [CliArg("outline", "Plaza corners as offsets from the node: 'x,z;x,z;...' (at least 3).")] string outline = null,
        [CliArg("radius", "Plaza only: replace the outline with a regular polygon of this radius (metres).")] float radius = 0f,
        [CliArg("sides", "Corner count for --radius.")] int sides = 8,
        [CliArg("sharp", "Plaza corners that come to a point: 'all', 'none', or 0-based indices '0,2,3' (the rest smooth).")] string sharp = null,
        [CliArg("smooth_outline", "'true' or 'false' (false makes every corner sharp).")] string smooth_outline = null,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        RoadNode n = RequireNode(net, node);
        Record(net, "Edit Road Node");
        if (kind != null)
        {
            if (ParseKind(kind) == RoadNodeKind.Plaza) net.MakePlaza(n);
            else n.kind = RoadNodeKind.Junction;
        }
        if (radius > 0f)
        {
            if (sides < 3) throw new ArgumentException("--sides must be at least 3.");
            n.SetOutline(RoadNetwork.RegularPolygon(radius, sides), false);
        }
        if (outline != null)
        {
            List<Vector3> corners = outline.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                                           .Select(p => ParseVector(p, 0f)).Select(v => new Vector3(v.x, 0f, v.z)).ToList();
            if (corners.Count < 3) throw new ArgumentException("A plaza outline needs at least 3 corners.");
            n.SetOutline(corners, false);
        }
        if (sharp != null)
        {
            string s = sharp.Trim().ToLowerInvariant();
            var indices = new HashSet<int>();
            if (s == "all") indices.UnionWith(Enumerable.Range(0, n.outline.Count));
            else if (s != "none")
                foreach (string part in s.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!int.TryParse(part.Trim(), out int i) || i < 0 || i >= n.outline.Count)
                        throw new ArgumentException($"--sharp: '{part}' isn't a corner index (0..{n.outline.Count - 1}).");
                    indices.Add(i);
                }
            for (int i = 0; i < n.outline.Count; i++) n.SetSharp(i, indices.Contains(i));
            n.smoothOutline = true;
        }
        if (smooth_outline != null) n.smoothOutline = ParseBool(smooth_outline);
        return Commit(net, new
        {
            node = n.id, kind = n.kind.ToString().ToLowerInvariant(), corners = n.outline.Count,
            sharp = Enumerable.Range(0, n.outline.Count).Where(n.IsSharp).ToList(),
        });
    }

    [CliCommand(k_Group, "set_road",
        "Change a road: width override (0 = profile width), and either end's tangent: a control point 'x,y,z' " +
        "(relative to that end's node, in the network's local space) or 'auto'. With --street true the width goes to " +
        "the road's whole street (every road it runs into through two-way junctions). Unset arguments are left alone.",
        Tags = new[] { k_Tag })]
    private static object SetRoad(
        [CliArg("road", "Road id.", Required = true)] int road,
        [CliArg("width", "Carriageway width in metres; 0 uses the profile's; negative leaves it.")] float width = -1f,
        [CliArg("street", "true to apply --width and --markings to the road's whole street.")] bool street = false,
        [CliArg("markings", "true/false: paint markings on the road (needs the Road Markings add-on). Unset leaves it.")] string markings = null,
        [CliArg("car_density", "Parked cars per 100 m of kerb, each side, for this road (Road Props). Negative: back to the add-on default. Unset leaves it.")] string car_density = null,
        [CliArg("reseed", "true: re-roll this road's props (its seed goes up by one).")] bool reseed = false,
        [CliArg("start_tangent", "'auto' or 'x,y,z' relative to the start node.")] string start_tangent = null,
        [CliArg("end_tangent", "'auto' or 'x,y,z' relative to the end node.")] string end_tangent = null,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        RoadSegment r = RequireRoad(net, road);
        Record(net, "Edit Road");
        List<RoadSegment> widened = street ? net.StreetOf(r) : new List<RoadSegment> { r };
        if (width >= 0f)
            foreach (RoadSegment s in widened) s.widthOverride = width;
        if (car_density != null)
        {
            float value = float.Parse(car_density, System.Globalization.CultureInfo.InvariantCulture);
            foreach (RoadSegment s in widened)
            {
                s.customCarDensity = value >= 0f;
                if (value >= 0f) s.carDensity = value;
            }
        }
        if (reseed)
            foreach (RoadSegment s in widened) s.propSeed++;
        if (markings != null)
        {
            bool on = !string.Equals(markings.Trim(), "false", System.StringComparison.OrdinalIgnoreCase) && markings.Trim() != "0";
            foreach (RoadSegment s in widened) s.noMarkings = !on;
        }
        if (start_tangent != null)
        {
            r.customStartTangent = !IsAuto(start_tangent);
            if (r.customStartTangent) r.startTangent = ParseVector(start_tangent, 0f);
        }
        if (end_tangent != null)
        {
            r.customEndTangent = !IsAuto(end_tangent);
            if (r.customEndTangent) r.endTangent = ParseVector(end_tangent, 0f);
        }
        return Commit(net, new { road = r.id, roads = widened.Select(s => s.id).ToList() });
    }

    [CliCommand(k_Group, "set_profile",
        "Change the network's cross-section (metres). Unset (negative) arguments are left alone.", Tags = new[] { k_Tag })]
    private static object SetProfile(
        [CliArg("road_width", "Carriageway width, kerb to kerb.")] float road_width = -1f,
        [CliArg("sidewalk_width", "Sidewalk width each side.")] float sidewalk_width = -1f,
        [CliArg("kerb_height", "Sidewalk height above the road.")] float kerb_height = -1f,
        [CliArg("skirt_depth", "How far the sidewalk's outer face reaches below the road.")] float skirt_depth = -1f,
        [CliArg("corner_radius", "Sidewalk outer corner radius at intersections.")] float corner_radius = -1f,
        [CliArg("spacing", "Distance between cross-sections along a road (0.25..10).")] float spacing = -1f,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        Record(net, "Edit Road Profile");
        RoadProfile p = net.Profile;
        if (road_width >= 0f) p.roadWidth = Mathf.Max(0.5f, road_width);
        if (sidewalk_width >= 0f) p.sidewalkWidth = sidewalk_width;
        if (kerb_height >= 0f) p.kerbHeight = kerb_height;
        if (skirt_depth >= 0f) p.skirtDepth = skirt_depth;
        if (corner_radius >= 0f) p.cornerRadius = Mathf.Max(0.25f, corner_radius);
        if (spacing >= 0f) p.spacing = Mathf.Clamp(spacing, 0.25f, 10f);
        return Commit(net, ProfileOf(net));
    }

    // ------------------------------------------------------------------ delete

    [CliCommand(k_Group, "delete_node", "Delete a node and every road attached to it.", Tags = new[] { k_Tag })]
    private static object DeleteNode(
        [CliArg("node", "Node id.", Required = true)] int node,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        RequireNode(net, node);
        int roads = net.RoadsAt(node).Count;
        Record(net, "Delete Road Node");
        net.RemoveNode(node);
        return Commit(net, new { deletedNode = node, deletedRoads = roads });
    }

    [CliCommand(k_Group, "delete_road", "Delete a road; its nodes stay.", Tags = new[] { k_Tag })]
    private static object DeleteRoad(
        [CliArg("road", "Road id.", Required = true)] int road,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        RequireRoad(net, road);
        Record(net, "Delete Road");
        net.RemoveRoad(road);
        return Commit(net, new { deletedRoad = road });
    }

    // ------------------------------------------------------------------ blocks add-on

    [CliCommand(k_Group, "blocks",
        "Generate the Road Blocks add-on: greybox buildings in the blocks the roads close in and along roads on the " +
        "network's outside, plus the ground under them, sloped to meet the roads. Adds it (a 'Road Blocks' child) if " +
        "the network has none. Tune it with the component tools on RoadBlocks.m_Settings. Returns counts.",
        Tags = new[] { k_Tag })]
    private static object Blocks([CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        BeginUndo("Road Blocks");
        RoadBlocks blocks = net.GetComponentInChildren<RoadBlocks>(true) ?? RoadBlocksEditor.AddTo(net);
        net.Rebuild();
        blocks.Generate();
        MarkDirty(net);
        Undo.IncrementCurrentGroup();
        SceneView.RepaintAll();
        RoadBlocksBuilder.Result r = blocks.LastResult;
        return new
        {
            blocksObject = Path(blocks.transform), r.blocks, r.strips, r.buildings, r.groundTriangles,
            milliseconds = Mathf.Round(r.milliseconds),
        };
    }

    [CliCommand(k_Group, "fence",
        "Bake the Road Fence add-on (a 'Road Fence' child, added if missing): a force field fence a set distance outside " +
        "everything paved, poles at its corners and an invisible wall above the tallest building. Returns counts.",
        Tags = new[] { k_Tag })]
    private static object Fence(
        [CliArg("offset", "Metres outside the paved area; negative leaves it.")] float offset = -1f,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        BeginUndo("Road Fence");
        RoadFence fence = net.GetComponentInChildren<RoadFence>(true) ?? RoadFenceEditor.AddTo(net);
        Undo.RecordObject(fence, "Road Fence");
        if (offset >= 0f) fence.Settings.offset = offset;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        fence.Bake();
        MarkDirty(net);
        Undo.IncrementCurrentGroup();
        SceneView.RepaintAll();
        return new
        {
            fenceObject = Path(fence.transform), loops = fence.LoopCount, poles = fence.PoleCount,
            length = Mathf.Round(fence.Length), wallTop = Mathf.Round(fence.WallTop * 10f) / 10f,
            milliseconds = watch.ElapsedMilliseconds,
        };
    }

    [CliCommand(k_Group, "props",
        "Generate the Road Props add-on (a 'Road Props' child, added if missing): street lights along the sidewalks " +
        "and parked cars along the kerbs of every road, not plazas, from a seed; props over pits are left out. " +
        "Per road: set_road --car_density / --reseed. Returns counts. Rebake nav afterwards (nav bake).",
        Tags = new[] { k_Tag })]
    private static object Props(
        [CliArg("seed", "Network seed; unset leaves it.")] int seed = int.MinValue,
        [CliArg("density", "Default cars per 100 m of kerb, each side; negative leaves it.")] float density = -1f,
        [CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        BeginUndo("Road Props");
        RoadProps props = net.GetComponentInChildren<RoadProps>(true) ?? RoadNetworkEditor.AddProps(net);
        Undo.RecordObject(props, "Road Props");
        if (seed != int.MinValue) props.Settings.seed = seed;
        if (density >= 0f) props.Settings.carDensity = density;
        props.Generate();
        MarkDirty(net);
        Undo.IncrementCurrentGroup();
        SceneView.RepaintAll();
        return new
        {
            propsObject = Path(props.transform), props.Settings.seed, lamps = props.LampCount, litLamps = props.LitLampCount,
            cars = props.CarCount, skippedForPits = props.SkippedForPits,
        };
    }

    [CliCommand(k_Group, "markings",
        "Build the Road Markings add-on (a 'Road Markings' child, added if missing): double yellow centre lines, white " +
        "lane dashes on wide roads, zebra crossings at intersections; none on plazas or roads with markings off " +
        "(set_road --markings false). Geometry with vertex colours, no textures. Returns counts.",
        Tags = new[] { k_Tag })]
    private static object Markings([CliArg("network", k_NetworkHelp)] string network = null)
    {
        RoadNetwork net = Resolve(network);
        BeginUndo("Road Markings");
        RoadMarkings markings = net.GetComponentInChildren<RoadMarkings>(true) ?? RoadNetworkEditor.AddMarkings(net);
        net.Rebuild(); // rebuilds the markings too
        MarkDirty(net);
        Undo.IncrementCurrentGroup();
        SceneView.RepaintAll();
        return new
        {
            markingsObject = Path(markings.transform), triangles = markings.Triangles, cutByPits = markings.CutTriangles,
            roadsWithout = net.Roads.Where(r => r.noMarkings).Select(r => r.id).ToList(),
        };
    }

    // ------------------------------------------------------------------ helpers

    private static IEnumerable<RoadNetwork> Networks() =>
        Object.FindObjectsByType<RoadNetwork>(FindObjectsInactive.Include, FindObjectsSortMode.None)
              .Where(n => !EditorUtility.IsPersistent(n));

    private static RoadNetwork Resolve(string network)
    {
        List<RoadNetwork> all = Networks().ToList();
        if (string.IsNullOrEmpty(network))
        {
            if (all.Count == 1) return all[0];
            throw new ArgumentException(all.Count == 0
                ? "No road network is loaded. Create one with 'road create_network'."
                : $"{all.Count} road networks are loaded; pass --network (one of: {string.Join(", ", all.Select(n => Path(n.transform)))}).");
        }
        RoadNetwork match = all.Find(n => Id(n) == network || Id(n.gameObject) == network)
                            ?? all.Find(n => Path(n.transform) == network.TrimStart('/'))
                            ?? all.Find(n => n.name == network);
        return match ?? throw new ArgumentException($"No road network '{network}'. Use 'road list'.");
    }

    private static GameObject FindGameObject(string pathOrId)
    {
        string path = pathOrId.TrimStart('/');
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (Id(t.gameObject) == pathOrId || Path(t) == path) return t.gameObject;
        return null;
    }

    /// <summary>The id the CLI's GameObject tools report as instanceId.</summary>
    private static string Id(Object o) => o.GetInstanceID().ToString();

    private static string Path(Transform t) => t.parent == null ? t.name : $"{Path(t.parent)}/{t.name}";

    private static RoadNode RequireNode(RoadNetwork net, int id) =>
        net.FindNode(id) ?? throw new ArgumentException($"No node {id}. Use 'road get' for ids.");

    private static RoadSegment RequireRoad(RoadNetwork net, int id) =>
        net.FindRoad(id) ?? throw new ArgumentException($"No road {id}. Use 'road get' for ids.");

    private static RoadSegment RequireConnect(RoadNetwork net, int a, int b) =>
        net.Connect(a, b) ?? throw new ArgumentException($"Nodes {a} and {b} are the same or already joined.");

    /// <summary>
    /// Opens a fresh Undo group for this command. CLI calls arrive with no editor events between them, so without
    /// this Unity would fold them, and whatever the user did last, into one step.
    /// </summary>
    private static void BeginUndo(string label)
    {
        Undo.IncrementCurrentGroup();
        Undo.SetCurrentGroupName(label);
    }

    private static void Record(RoadNetwork net, string label)
    {
        BeginUndo(label);
        Undo.RecordObject(net, label);
    }

    /// <summary>Rebuilds, dirties the scene, refreshes the Scene view and returns the result plus mesh stats.</summary>
    private static object Commit(RoadNetwork net, object result)
    {
        net.Rebuild();
        MarkDirty(net);
        // Close the group so the next edit, from the CLI or the Scene view, starts its own.
        Undo.IncrementCurrentGroup();
        SceneView.RepaintAll();
        Mesh mesh = net.GetComponent<MeshFilter>().sharedMesh;
        return new
        {
            result,
            network = Path(net.transform),
            nodes = net.Nodes.Count,
            roads = net.Roads.Count,
            vertices = mesh != null ? mesh.vertexCount : 0,
        };
    }

    private static void MarkDirty(RoadNetwork net)
    {
        EditorUtility.SetDirty(net);
        EditorSceneManager.MarkSceneDirty(net.gameObject.scene);
    }

    private static object Describe(RoadNetwork net)
    {
        Transform t = net.transform;
        return new
        {
            network = Path(t),
            instanceId = Id(net),
            transform = new { position = Format(t.position), rotation = Format(t.eulerAngles), scale = Format(t.lossyScale) },
            profile = ProfileOf(net),
            nodes = net.Nodes.Select(n => (object)new
            {
                id = n.id,
                world = Format(t.TransformPoint(n.position)),
                local = Format(n.position),
                kind = n.kind.ToString().ToLowerInvariant(),
                roads = net.RoadsAt(n.id).Select(r => r.id).ToList(),
                outline = n.kind == RoadNodeKind.Plaza ? n.outline.Select(p => $"{R(p.x)},{R(p.z)}").ToList() : null,
                smoothOutline = n.kind == RoadNodeKind.Plaza ? n.smoothOutline : (bool?)null,
                sharpCorners = n.kind == RoadNodeKind.Plaza ? Enumerable.Range(0, n.outline.Count).Where(n.IsSharp).ToList() : null,
                wallOf = net.WallOf(n)?.id,
                wallT = net.WallOf(n) != null ? R(n.wallT) : (float?)null,
            }).ToList(),
            roads = net.Roads.Select(r =>
            {
                net.GetBezier(r, out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);
                return (object)new
                {
                    id = r.id,
                    start = r.startNode,
                    end = r.endNode,
                    width = net.RoadWidth(r),
                    widthOverride = r.widthOverride,
                    markings = !r.noMarkings,
                    carDensity = r.customCarDensity ? r.carDensity : (float?)null,
                    propSeed = r.propSeed,
                    length = R(Length(p0, p1, p2, p3)),
                    grade = R(RoadNetworkTool.Grade(net, r)),
                    midpointWorld = Format(t.TransformPoint(RoadMeshBuilder.Bezier(p0, p1, p2, p3, 0.5f))),
                    startTangent = r.customStartTangent ? Format(r.startTangent) : "auto",
                    endTangent = r.customEndTangent ? Format(r.endTangent) : "auto",
                    controlPointsLocal = new[] { Format(p0), Format(p1), Format(p2), Format(p3) },
                };
            }).ToList(),
        };
    }

    private static object ProfileOf(RoadNetwork net)
    {
        RoadProfile p = net.Profile;
        return new
        {
            roadWidth = p.roadWidth, sidewalkWidth = p.sidewalkWidth, kerbHeight = p.kerbHeight,
            skirtDepth = p.skirtDepth, cornerRadius = p.cornerRadius, spacing = p.spacing,
        };
    }

    private static float Length(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
    {
        float length = 0f;
        Vector3 previous = p0;
        for (int i = 1; i <= 32; i++)
        {
            Vector3 p = RoadMeshBuilder.Bezier(p0, p1, p2, p3, i / 32f);
            length += Vector3.Distance(previous, p);
            previous = p;
        }
        return length;
    }

    private static Vector3 ToLocal(RoadNetwork net, string text, string space)
    {
        bool local = string.Equals(space, "local", StringComparison.OrdinalIgnoreCase);
        if (!local && !string.Equals(space, "world", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"--space must be 'world' or 'local', not '{space}'.");
        Vector3 v = ParseVector(text, local ? 0f : net.transform.position.y);
        return local ? v : net.transform.InverseTransformPoint(v);
    }

    /// <summary>"x,y,z", or "x,z" with <paramref name="defaultY"/>.</summary>
    private static Vector3 ParseVector(string text, float defaultY)
    {
        string[] parts = text.Split(',');
        var values = new float[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
                throw new ArgumentException($"'{text}' isn't a vector: use 'x,y,z' or 'x,z'.");
        return values.Length switch
        {
            3 => new Vector3(values[0], values[1], values[2]),
            2 => new Vector3(values[0], defaultY, values[1]),
            _ => throw new ArgumentException($"'{text}' isn't a vector: use 'x,y,z' or 'x,z'."),
        };
    }

    private static RoadNodeKind ParseKind(string kind) => kind.Trim().ToLowerInvariant() switch
    {
        "junction" => RoadNodeKind.Junction,
        "plaza" => RoadNodeKind.Plaza,
        _ => throw new ArgumentException($"--kind must be 'junction' or 'plaza', not '{kind}'."),
    };

    private static bool ParseBool(string text) => text.Trim().ToLowerInvariant() switch
    {
        "true" or "1" or "yes" => true,
        "false" or "0" or "no" => false,
        _ => throw new ArgumentException($"'{text}' isn't true or false."),
    };

    private static bool IsAuto(string text) => string.Equals(text.Trim(), "auto", StringComparison.OrdinalIgnoreCase);

    private static float R(float v) => (float)Math.Round(v, 3);

    private static string Format(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "{0},{1},{2}", R(v.x), R(v.y), R(v.z));
}
