using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Turns a <see cref="RoadNetwork"/> into a mesh, in the network's local space with +Y up.
///
/// <para>
/// Each road is a strip of cross-sections: carriageway, then on both sides a kerb face, the sidewalk top and an outer
/// face that drops below the road (the skirt). Roads stop short of the nodes they share with other roads (the
/// setback), and the node fills the gap with a hub: a fan of carriageway from the node's centre out to the road
/// mouths and, between each pair of neighbouring mouths, a run of sidewalk.
/// </para>
///
/// <list type="bullet">
/// <item>At an intersection the setback is where the neighbours' outer sidewalk edges cross, plus the corner radius,
/// and each run is a quadratic curve whose control point is where the two kerb lines cross.</item>
/// <item>A plaza sets each road back to its outline, and the runs follow the outline between the mouths.</item>
/// <item>Two roads meeting in a straight line need no hub; a road end with no neighbours gets a flat cap.</item>
/// </list>
///
/// <para>
/// Alongside the mesh it lists the frontage: the outer edge of every sidewalk, and a line across each dead end, at
/// road level with the paved side on the left. Chained up, these make the outline of the paved area that
/// <see cref="RoadBlocks"/> builds on.
/// </para>
/// </summary>
public static class RoadMeshBuilder
{
    private const int k_RoadSubmesh = 0;
    private const int k_SidewalkSubmesh = 1;
    private const int k_CornerSteps = 10;
    private const int k_OutlineSubdivisions = 6;

    // ------------------------------------------------------------------ shared maths (also used by the editor tool)

    public static Vector3 Bezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float u = 1f - t;
        return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
    }

    private static Vector3 BezierDerivative(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float u = 1f - t;
        return 3f * u * u * (p1 - p0) + 6f * u * t * (p2 - p1) + 3f * t * t * (p3 - p2);
    }

    /// <summary>
    /// The plaza's outline in local space at the node's height, counter-clockwise seen from above. It rounds through
    /// smooth corners and comes to a point at sharp ones (<see cref="RoadNode.IsSharp"/>). Empty if it has fewer than
    /// three corners.
    /// </summary>
    public static List<Vector3> PlazaOutline(RoadNode node)
    {
        var corners = new List<Vector3>();
        var sharp = new List<bool>();
        for (int i = 0; i < node.outline.Count; i++)
        {
            Vector3 p = node.outline[i];
            corners.Add(new Vector3(node.position.x + p.x, node.position.y, node.position.z + p.z));
            sharp.Add(node.IsSharp(i));
        }
        if (corners.Count < 3) return new List<Vector3>();
        if (SignedArea(corners) < 0f)
        {
            corners.Reverse();
            sharp.Reverse();
        }
        if (!sharp.Contains(false)) return corners;

        // Closed cubic Hermite through the corners: Catmull-Rom tangents at smooth corners, and at a sharp corner the
        // tangent along the edge itself, which keeps the edges either side of it straight into the point.
        var result = new List<Vector3>(corners.Count * k_OutlineSubdivisions);
        int n = corners.Count;
        for (int i = 0; i < n; i++)
        {
            Vector3 a = corners[(i - 1 + n) % n], b = corners[i], c = corners[(i + 1) % n], d = corners[(i + 2) % n];
            bool sharpB = sharp[i], sharpC = sharp[(i + 1) % n];
            if (sharpB && sharpC)
            {
                result.Add(b);
                continue;
            }
            Vector3 mb = sharpB ? c - b : 0.5f * (c - a);
            Vector3 mc = sharpC ? c - b : 0.5f * (d - b);
            for (int s = 0; s < k_OutlineSubdivisions; s++)
            {
                float t = s / (float)k_OutlineSubdivisions, t2 = t * t, t3 = t2 * t;
                result.Add((2f * t3 - 3f * t2 + 1f) * b + (t3 - 2f * t2 + t) * mb + (-2f * t3 + 3f * t2) * c + (t3 - t2) * mc);
            }
        }
        return result;
    }

    /// <summary>
    /// The point <paramref name="t"/> of the way round a closed counter-clockwise <paramref name="outline"/> (by
    /// length, from its first point), with the horizontal outward normal there.
    /// </summary>
    public static Vector3 OutlinePoint(List<Vector3> outline, float t, out Vector3 outward)
    {
        outward = Vector3.zero;
        int n = outline.Count;
        if (n == 0) return Vector3.zero;
        float total = 0f;
        for (int i = 0; i < n; i++) total += Vector3.Distance(outline[i], outline[(i + 1) % n]);
        float target = Mathf.Repeat(t, 1f) * total;
        for (int i = 0; i < n; i++)
        {
            Vector3 a = outline[i], b = outline[(i + 1) % n];
            float length = Vector3.Distance(a, b);
            if (target <= length || i == n - 1)
            {
                outward = Outward(a, b);
                return Vector3.Lerp(a, b, length > 1e-6f ? Mathf.Clamp01(target / length) : 0f);
            }
            target -= length;
        }
        return outline[0];
    }

    /// <summary>How far round <paramref name="outline"/> (0..1, as <see cref="OutlinePoint"/>) its point nearest <paramref name="p"/> is.</summary>
    public static float OutlineParam(List<Vector3> outline, Vector3 p)
    {
        int n = outline.Count;
        if (n == 0) return 0f;
        float total = 0f, best = float.MaxValue, bestAt = 0f;
        for (int i = 0; i < n; i++)
        {
            Vector3 a = Flat3(outline[i]), b = Flat3(outline[(i + 1) % n]);
            float length = Vector3.Distance(a, b);
            float f = length > 1e-6f ? Mathf.Clamp01(Vector3.Dot(Flat3(p) - a, b - a) / (length * length)) : 0f;
            float d = (Flat3(p) - Vector3.Lerp(a, b, f)).sqrMagnitude;
            if (d < best)
            {
                best = d;
                bestAt = total + f * length;
            }
            total += length;
        }
        return total > 1e-6f ? bestAt / total : 0f;
    }

    /// <summary>Where the line from <paramref name="centre"/> along <paramref name="direction"/> first crosses <paramref name="outline"/>.</summary>
    public static Vector3? OutlineCrossing(List<Vector3> outline, Vector3 centre, Vector3 direction)
    {
        Vector2 d = Flat(direction);
        if (d.sqrMagnitude < 1e-8f) return null;
        d.Normalize();
        float t = RayToOutline(Flat(centre), d, outline);
        if (t <= 0f) return null;
        Vector2 p = Flat(centre) + d * t;
        return new Vector3(p.x, centre.y, p.y);
    }

    // ------------------------------------------------------------------ build

    private struct End
    {
        public RoadSegment road;
        public Curve curve;
        public bool atStart;
        public Vector2 direction; // leaving the node, flattened
        public float angle;
        public float half;
        public bool wall;         // a plaza's road that starts at a wall point rather than its centre
    }

    private struct Mouth
    {
        public Vector3 left, right;         // carriageway edges, facing out of the node
        public Vector3 leftSide, rightSide; // unit, horizontal
        public Vector2 direction;           // along the road, out of the node
    }

    /// <summary>What a road's end meets, as the mesh was built.</summary>
    public enum RoadEnd
    {
        /// <summary>Another road carrying straight on, with no hub between them.</summary>
        Through,
        /// <summary>One other road at an angle: a hub that only bends the street.</summary>
        Bend,
        /// <summary>Three or more roads.</summary>
        Intersection,
        /// <summary>A plaza, from its centre or a wall point.</summary>
        Plaza,
        /// <summary>A capped dead end.</summary>
        DeadEnd,
    }

    /// <summary>
    /// A road as built: its curve, the carriageway from <see cref="from"/> to <see cref="to"/> (metres along it, the
    /// setbacks taken off), half its width, and what each end meets. <see cref="RoadMarkings"/> paints on these.
    /// </summary>
    public readonly struct RoadSpan
    {
        public readonly RoadSegment road;
        public readonly Curve curve;
        public readonly float from, to, half;
        public readonly RoadEnd start, end;
        public RoadSpan(RoadSegment road, Curve curve, float from, float to, float half, RoadEnd start, RoadEnd end)
        {
            this.road = road; this.curve = curve; this.from = from; this.to = to; this.half = half;
            this.start = start; this.end = end;
        }
    }

    /// <summary>
    /// One sidewalk piece at road level: <see cref="inner"/> is the kerb edge, <see cref="outer"/> the building-side
    /// edge, point for point (same count, each pair one cross-section). The city pipeline cuts its blocks from these.
    /// </summary>
    public readonly struct SidewalkEdges
    {
        public readonly List<Vector3> inner, outer;
        public SidewalkEdges(List<Vector3> inner, List<Vector3> outer)
        {
            this.inner = inner;
            this.outer = outer;
        }
    }

    /// <summary>
    /// Builds the mesh; <paramref name="frontage"/>, if given, is refilled (see the class summary), and
    /// <paramref name="frontageCaps"/> with one flag per line, true for a line across a dead end, and
    /// <paramref name="sidewalks"/> with every sidewalk piece's kerb and outer edge.
    /// </summary>
    public static void Build(RoadNetwork network, Mesh mesh, List<List<Vector3>> frontage = null,
                             List<bool> frontageCaps = null, List<SidewalkEdges> sidewalks = null, List<RoadSpan> spans = null)
    {
        spans?.Clear();
        RoadProfile profile = network.Profile;
        var geo = new Geometry();

        var curves = new Dictionary<int, Curve>();
        foreach (RoadSegment road in network.Roads)
        {
            if (network.FindNode(road.startNode) == null || network.FindNode(road.endNode) == null) continue;
            network.GetBezier(road, out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);
            curves[road.id] = new Curve(p0, p1, p2, p3);
        }

        // Setbacks first: a road's length is shared between the hubs at its two ends.
        var ends = new Dictionary<int, List<End>>();
        var hubs = new HashSet<int>();
        var setback = new Dictionary<(int, bool), float>();
        // Where a road's sidewalk on one side starts, if later than the road itself: (road, at its start, road's left side).
        var sideSetback = new Dictionary<(int, bool, bool), float>();
        foreach (RoadNode node in network.Nodes)
        {
            List<End> list = EndsAt(network, node, curves);
            ends[node.id] = list;
            if (ComputeSetbacks(node, list, profile, setback, sideSetback)) hubs.Add(node.id);
        }

        foreach (RoadSegment road in network.Roads)
        {
            if (!curves.TryGetValue(road.id, out Curve curve) || curve.Length < 0.01f) continue;
            float start = setback.GetValueOrDefault((road.id, true));
            float end = setback.GetValueOrDefault((road.id, false));
            // Two hubs that want more than the road has share what's there.
            float limit = curve.Length * 0.95f;
            if (start + end > limit)
            {
                float scale = limit / (start + end);
                start *= scale;
                end *= scale;
                setback[(road.id, true)] = start;
                setback[(road.id, false)] = end;
            }
            // A dead end gets capped; a wall point isn't one, the plaza carries on from it.
            bool capStart = ends[road.startNode].Count == 1 && !hubs.Contains(road.startNode)
                            && network.WallOf(network.FindNode(road.startNode)) == null;
            bool capEnd = ends[road.endNode].Count == 1 && !hubs.Contains(road.endNode)
                          && network.WallOf(network.FindNode(road.endNode)) == null;
            float to = curve.Length - end;
            float Side(bool atStart, bool left, float fallback)
            {
                if (!sideSetback.TryGetValue((road.id, atStart, left), out float s)) return fallback;
                return atStart ? Mathf.Clamp(s, start, to) : Mathf.Clamp(curve.Length - s, start, to);
            }
            if (spans != null)
            {
                RoadEnd Kind(int nodeId, bool cap)
                {
                    RoadNode node = network.FindNode(nodeId);
                    if (node.kind == RoadNodeKind.Plaza || network.WallOf(node) != null) return RoadEnd.Plaza;
                    if (cap) return RoadEnd.DeadEnd;
                    if (!hubs.Contains(nodeId)) return RoadEnd.Through;
                    return ends[nodeId].Count == 2 ? RoadEnd.Bend : RoadEnd.Intersection;
                }
                spans.Add(new RoadSpan(road, curve, start, to, network.RoadWidth(road) * 0.5f,
                                       Kind(road.startNode, capStart), Kind(road.endNode, capEnd)));
            }
            BuildRoad(geo, curve, start, to, network.RoadWidth(road) * 0.5f, profile, capStart, capEnd,
                      Side(true, true, start), Side(false, true, to), Side(true, false, start), Side(false, false, to));
        }

        foreach (RoadNode node in network.Nodes)
            if (hubs.Contains(node.id))
                BuildHub(geo, node, ends[node.id], setback, profile);

        geo.WriteTo(mesh);
        if (frontage != null)
        {
            frontage.Clear();
            frontage.AddRange(geo.Frontage);
        }
        if (frontageCaps != null)
        {
            frontageCaps.Clear();
            frontageCaps.AddRange(geo.FrontageCaps);
        }
        if (sidewalks != null)
        {
            sidewalks.Clear();
            sidewalks.AddRange(geo.Sidewalks);
        }
    }

    private static List<End> EndsAt(RoadNetwork network, RoadNode node, Dictionary<int, Curve> curves)
    {
        var list = new List<End>();
        foreach (RoadSegment road in network.RoadsAt(node.id))
        {
            if (!curves.TryGetValue(road.id, out Curve curve) || curve.Length < 0.01f) continue;
            // A road from a node back to itself is skipped; Connect never makes one.
            if (road.startNode == road.endNode) continue;
            bool atStart = road.startNode == node.id;
            Vector3 tangent = curve.Tangent(atStart ? 0f : 1f);
            Vector2 direction = Flat(atStart ? tangent : -tangent).normalized;
            list.Add(new End
            {
                road = road, curve = curve, atStart = atStart, direction = direction,
                angle = Mathf.Atan2(direction.y, direction.x), half = network.RoadWidth(road) * 0.5f,
            });
        }

        // A plaza also owns the roads leaving its wall points, ordered by where they sit round it.
        if (node.kind == RoadNodeKind.Plaza)
            foreach (RoadNode wall in network.Nodes)
            {
                if (network.WallOf(wall) != node) continue;
                List<RoadSegment> roads = network.RoadsAt(wall.id);
                if (roads.Count != 1 || !curves.TryGetValue(roads[0].id, out Curve curve) || curve.Length < 0.01f) continue;
                bool atStart = roads[0].startNode == wall.id;
                Vector3 tangent = curve.Tangent(atStart ? 0f : 1f);
                Vector2 around = Flat(wall.position - node.position);
                list.Add(new End
                {
                    road = roads[0], curve = curve, atStart = atStart, direction = Flat(atStart ? tangent : -tangent).normalized,
                    angle = Mathf.Atan2(around.y, around.x), half = network.RoadWidth(roads[0]) * 0.5f, wall = true,
                });
            }
        // Counter-clockwise seen from above, so each end's left side faces the next one.
        list.Sort((a, b) => a.angle.CompareTo(b.angle));
        return list;
    }

    /// <summary>Fills in the setbacks for the roads at <paramref name="node"/>; true if it needs a hub.</summary>
    private static bool ComputeSetbacks(RoadNode node, List<End> ends, RoadProfile profile, Dictionary<(int, bool), float> setback,
                                        Dictionary<(int, bool, bool), float> sideSetback)
    {
        int n = ends.Count;
        Vector2 centre = Flat(node.position);

        if (node.kind == RoadNodeKind.Plaza)
        {
            List<Vector3> outline = PlazaOutline(node);
            if (outline.Count < 3) return false;
            foreach (End end in ends)
            {
                if (end.wall)
                {
                    // A road from a wall point starts on the outline, but if it leaves at an angle one edge starts
                    // inside the plaza: it runs on until both edges are out, and the plaza fills in behind it. Its
                    // sidewalks likewise start where their outer edges are out. Followed along the curve itself, as
                    // a road bending away from the wall clears it later than its end direction says.
                    float wallReach = Mathf.Max(OutOfOutline(end, -end.half, outline), OutOfOutline(end, end.half, outline));
                    if (wallReach > 0.01f) setback[(end.road.id, end.atStart)] = wallReach;
                    float kerb = end.half + profile.sidewalkWidth;
                    float kerbLeft = OutOfOutline(end, -kerb, outline), kerbRight = OutOfOutline(end, kerb, outline);
                    if (kerbLeft > wallReach) sideSetback[(end.road.id, end.atStart, true)] = kerbLeft;
                    if (kerbRight > wallReach) sideSetback[(end.road.id, end.atStart, false)] = kerbRight;
                    continue;
                }
                // The road runs until both its edges have reached the outline, so its end never cuts into the plaza.
                EdgeHits(centre, end, outline, 0f, out float left, out float right, out _, out _);
                float reach = Mathf.Max(left, right);
                setback[(end.road.id, end.atStart)] = reach;

                // A road meeting the outline at an angle: its sidewalk on each side starts where the sidewalk's outer
                // edge clears the outline, so it doesn't poke into the plaza. The plaza's own sidewalk fills in.
                // Out of the node, its left is the road's left only when the road starts here.
                Vector2 side = Left(end.direction) * (end.half + profile.sidewalkWidth);
                float outerLeft = RayToOutline(centre + side, end.direction, outline);
                float outerRight = RayToOutline(centre - side, end.direction, outline);
                if (outerLeft > reach) sideSetback[(end.road.id, end.atStart, end.atStart)] = outerLeft;
                if (outerRight > reach) sideSetback[(end.road.id, end.atStart, !end.atStart)] = outerRight;
            }
            return true;
        }

        if (n < 2) return false;
        if (n == 2 && Mathf.Abs(Gap(ends[0], ends[1]) - 180f) < 2f && Mathf.Approximately(ends[0].half, ends[1].half)) return false;

        float[] s = new float[n];
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            if (Gap(ends[i], ends[j]) >= 175f) continue;
            Vector2 a = centre + Left(ends[i].direction) * (ends[i].half + profile.sidewalkWidth);
            Vector2 b = centre - Left(ends[j].direction) * (ends[j].half + profile.sidewalkWidth);
            if (!Intersect(a, ends[i].direction, b, ends[j].direction, out float ta, out float tb)) continue;
            s[i] = Mathf.Max(s[i], ta + profile.cornerRadius);
            s[j] = Mathf.Max(s[j], tb + profile.cornerRadius);
        }
        for (int i = 0; i < n; i++) setback[(ends[i].road.id, ends[i].atStart)] = s[i];
        return true;
    }

    // ------------------------------------------------------------------ roads

    /// <summary>
    /// The carriageway from <paramref name="from"/> to <paramref name="to"/> (metres along the curve), and each
    /// sidewalk over its own span, which can start later or end sooner where the road meets a plaza at an angle.
    /// </summary>
    private static void BuildRoad(Geometry geo, Curve curve, float from, float to, float half, RoadProfile profile, bool capStart, bool capEnd,
                                  float leftFrom, float leftTo, float rightFrom, float rightTo)
    {
        if (to - from < 0.01f) return;
        Sample(curve, from, to, profile.spacing, -half, -half, out List<Vector3> left, out _, out List<float> distances);
        Sample(curve, from, to, profile.spacing, half, half, out List<Vector3> right, out _, out _);
        var uvLeft = new List<Vector2>(left.Count);
        var uvRight = new List<Vector2>(left.Count);
        foreach (float d in distances)
        {
            uvLeft.Add(new Vector2(0f, d));
            uvRight.Add(new Vector2(half * 2f, d));
        }
        geo.Strip(k_RoadSubmesh, left, right, Repeat(Vector3.up, left.Count), uvLeft, uvRight);

        float side = half + profile.sidewalkWidth;
        if (leftTo - leftFrom > 0.01f)
        {
            Sample(curve, leftFrom, leftTo, profile.spacing, -half, -side, out List<Vector3> inner, out List<Vector3> outer, out _);
            Sidewalk(geo, inner, outer, profile, frontageReversed: true);
        }
        if (rightTo - rightFrom > 0.01f)
        {
            Sample(curve, rightFrom, rightTo, profile.spacing, half, side, out List<Vector3> inner, out List<Vector3> outer, out _);
            Sidewalk(geo, inner, outer, profile);
        }

        // Caps only happen at dead ends, where the sidewalks span the whole road.
        if (capStart)
        {
            Vector3 back = -curve.Tangent(curve.TAt(from));
            Vector3 lateral = Lateral(-back, Vector3.right), p = curve.Position(curve.TAt(from));
            Cap(geo, p - lateral * half, p - lateral * side, back, profile);
            Cap(geo, p + lateral * half, p + lateral * side, back, profile);
            geo.AddFrontage(new List<Vector3> { p - lateral * side, p + lateral * side }, Flat(-back));
        }
        if (capEnd)
        {
            Vector3 forward = curve.Tangent(curve.TAt(to));
            Vector3 lateral = Lateral(forward, Vector3.right), p = curve.Position(curve.TAt(to));
            Cap(geo, p - lateral * half, p - lateral * side, forward, profile);
            Cap(geo, p + lateral * half, p + lateral * side, forward, profile);
            geo.AddFrontage(new List<Vector3> { p - lateral * side, p + lateral * side }, Flat(-forward));
        }
    }

    /// <summary>
    /// Cross-section points from <paramref name="from"/> to <paramref name="to"/> along the curve, at
    /// <paramref name="offsetA"/> and <paramref name="offsetB"/> metres to the right of it (negative is left).
    /// </summary>
    private static void Sample(Curve curve, float from, float to, float spacing, float offsetA, float offsetB,
                               out List<Vector3> a, out List<Vector3> b, out List<float> distances)
    {
        int steps = Mathf.Max(1, Mathf.CeilToInt((to - from) / spacing));
        a = new List<Vector3>(steps + 1);
        b = new List<Vector3>(steps + 1);
        distances = new List<float>(steps + 1);
        Vector3 lateral = Vector3.right;
        for (int i = 0; i <= steps; i++)
        {
            float distance = from + (to - from) * i / steps;
            float t = curve.TAt(distance);
            Vector3 p = curve.Position(t);
            lateral = Lateral(curve.Tangent(t), lateral);
            a.Add(p + lateral * offsetA);
            b.Add(p + lateral * offsetB);
            distances.Add(distance);
        }
    }

    /// <summary>
    /// Kerb face, sidewalk top and outer face between <paramref name="inner"/> (the carriageway edge) and
    /// <paramref name="outer"/>, both at road level and matched point for point. The outer edge goes into the
    /// frontage as it runs, which has the paved side on its left, or reversed (a road's left sidewalk). Hub and plaza
    /// runs go counter-clockwise round their node, so they're the right way round as they are.
    /// </summary>
    private static void Sidewalk(Geometry geo, List<Vector3> inner, List<Vector3> outer, RoadProfile profile,
                                 bool frontageReversed = false)
    {
        int n = inner.Count;
        Vector3 kerb = Vector3.up * profile.kerbHeight, skirt = Vector3.down * profile.skirtDepth;
        var innerTop = new List<Vector3>(n);
        var outerTop = new List<Vector3>(n);
        var outerBottom = new List<Vector3>(n);
        var inward = new List<Vector3>(n);
        var outward = new List<Vector3>(n);
        for (int i = 0; i < n; i++)
        {
            innerTop.Add(inner[i] + kerb);
            outerTop.Add(outer[i] + kerb);
            outerBottom.Add(outer[i] + skirt);
            Vector3 towardsRoad = Vector3.ProjectOnPlane(inner[i] - outer[i], Vector3.up).normalized;
            inward.Add(towardsRoad);
            outward.Add(-towardsRoad);
        }

        Along(inner, innerTop, out List<Vector2> uvA, out List<Vector2> uvB);
        geo.Strip(k_SidewalkSubmesh, inner, innerTop, inward, uvA, uvB);
        geo.Strip(k_SidewalkSubmesh, innerTop, outerTop, Repeat(Vector3.up, n), Planar(innerTop), Planar(outerTop));
        Along(outerTop, outerBottom, out uvA, out uvB);
        geo.Strip(k_SidewalkSubmesh, outerTop, outerBottom, outward, uvA, uvB);
        var frontage = new List<Vector3>(outer);
        if (frontageReversed) frontage.Reverse();
        geo.Frontage.Add(frontage);
        geo.FrontageCaps.Add(false);
        geo.Sidewalks.Add(new SidewalkEdges(new List<Vector3>(inner), new List<Vector3>(outer)));
    }

    /// <summary>Closes the end of a sidewalk at a dead end; <paramref name="facing"/> points out of the road.</summary>
    private static void Cap(Geometry geo, Vector3 inner, Vector3 outer, Vector3 facing, RoadProfile profile)
    {
        Vector3 kerb = Vector3.up * profile.kerbHeight, skirt = Vector3.down * profile.skirtDepth;
        Vector3[] points = { inner, inner + kerb, outer + kerb, outer + skirt, inner + skirt };
        int first = -1;
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 p = points[i];
            int index = geo.Add(p, new Vector2(Vector3.Distance(Flat3(p), Flat3(inner)), p.y - inner.y));
            if (first < 0) first = index;
        }
        for (int i = 1; i < points.Length - 1; i++) geo.Triangle(k_SidewalkSubmesh, first, first + i, first + i + 1, facing);
    }

    // ------------------------------------------------------------------ hubs

    private static void BuildHub(Geometry geo, RoadNode node, List<End> ends, Dictionary<(int, bool), float> setback, RoadProfile profile)
    {
        int n = ends.Count;
        Vector3 centre = node.position;
        bool plaza = node.kind == RoadNodeKind.Plaza;
        List<Vector3> outline = plaza ? PlazaOutline(node) : null;

        if (n == 0)
        {
            if (!plaza) return;
            // A plaza nothing leads into: one closed run.
            var closed = new List<Vector3>(outline) { outline[0] };
            Sidewalk(geo, closed, OffsetRun(closed, profile.sidewalkWidth, null, null, true), profile);
            Fan(geo, centre, outline);
            return;
        }

        var mouths = new Mouth[n];
        for (int i = 0; i < n; i++)
        {
            End end = ends[i];
            float s = setback.GetValueOrDefault((end.road.id, end.atStart));
            float t = end.curve.TAt(end.atStart ? s : end.curve.Length - s);
            Vector3 p = end.curve.Position(t);
            Vector3 tangent = end.curve.Tangent(t);
            Vector3 rightSide = Lateral(end.atStart ? tangent : -tangent, Vector3.right);
            mouths[i] = new Mouth
            {
                left = p - rightSide * end.half, right = p + rightSide * end.half, leftSide = -rightSide, rightSide = rightSide,
                direction = Flat(end.atStart ? tangent : -tangent).normalized,
            };
        }

        var boundary = new List<Vector3>();
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            Mouth a = mouths[i], b = mouths[j];
            boundary.Add(a.right);
            boundary.Add(a.left);

            List<Vector3> inner, outer;
            if (plaza)
            {
                // A wall point's road opens where its edges, followed back from its mouth, meet the wall; a centre
                // road where its edges, run out from the centre, cross the outline.
                Vector3 leftHit = ends[i].wall ? BackToWall(a.left, a.direction, outline) : default;
                Vector3 rightHit = ends[j].wall ? BackToWall(b.right, b.direction, outline) : default;
                if (!ends[i].wall) EdgeHits(Flat(centre), ends[i], outline, centre.y, out _, out _, out leftHit, out _);
                if (!ends[j].wall) EdgeHits(Flat(centre), ends[j], outline, centre.y, out _, out _, out _, out rightHit);
                float roadsGap = n == 1 ? Mathf.PI * 2f : Gap(ends[i], ends[j]) * Mathf.Deg2Rad;
                inner = PlazaRun(centre, a.left, leftHit, rightHit, b.right, outline, roadsGap,
                                 out bool alongLeft, out bool alongRight);
                // Where the run starts back along a road edge, the sidewalk keeps the road's sideways direction so it
                // meets the road's own; where it starts straight onto the outline, it goes out square to the edge
                // (forcing the road's direction there pinches it into a wedge). Overlaps are the same flat top.
                outer = OffsetRun(inner, profile.sidewalkWidth, alongLeft ? a.leftSide : null,
                                  alongRight ? b.rightSide : null, false);
                // Where the run starts right at the road (no stretch along its edge), its sidewalk's first corner
                // goes along the road's edge instead of square to the outline, which would put it on the carriageway.
                int last = inner.Count - 1;
                if (!alongLeft && last >= 1)
                    outer[0] = KerbCorner(inner[0], Outward(inner[0], inner[1]), inner[1] - inner[0], ends[i].direction, profile.sidewalkWidth);
                if (!alongRight && last >= 1)
                    outer[last] = KerbCorner(inner[last], Outward(inner[last - 1], inner[last]), inner[last - 1] - inner[last], ends[j].direction, profile.sidewalkWidth);
            }
            else
            {
                CornerRun(centre, a, b, n == 1 ? 360f : Gap(ends[i], ends[j]), profile.sidewalkWidth, out inner, out outer);
            }
            for (int k = 1; k < inner.Count - 1; k++) boundary.Add(inner[k]);
            Sidewalk(geo, inner, outer, profile);
        }
        Fan(geo, centre, boundary);
    }

    /// <summary>
    /// The kerb (and sidewalk edge) from one mouth's left edge round to the next mouth's right edge. Under 175° the
    /// curve bends in towards the node; a straight-on pair is a straight edge; past 185° it arcs round the node.
    /// </summary>
    private static void CornerRun(Vector3 centre, Mouth a, Mouth b, float gap, float sidewalk, out List<Vector3> inner, out List<Vector3> outer)
    {
        Vector3 innerA = a.left, innerB = b.right;
        Vector3 outerA = a.left + a.leftSide * sidewalk, outerB = b.right + b.rightSide * sidewalk;
        inner = new List<Vector3>(k_CornerSteps + 1);
        outer = new List<Vector3>(k_CornerSteps + 1);

        if (gap < 175f && Control(innerA, a.leftSide, innerB, b.rightSide, out Vector3 innerControl)
                       && Control(outerA, a.leftSide, outerB, b.rightSide, out Vector3 outerControl))
        {
            for (int k = 0; k <= k_CornerSteps; k++)
            {
                float t = k / (float)k_CornerSteps;
                inner.Add(Quadratic(innerA, innerControl, innerB, t));
                outer.Add(Quadratic(outerA, outerControl, outerB, t));
            }
            return;
        }

        bool arc = gap > 185f;
        for (int k = 0; k <= k_CornerSteps; k++)
        {
            float t = k / (float)k_CornerSteps;
            inner.Add(arc ? Polar(centre, innerA, innerB, t) : Vector3.Lerp(innerA, innerB, t));
            outer.Add(arc ? Polar(centre, outerA, outerB, t) : Vector3.Lerp(outerA, outerB, t));
        }
    }

    /// <summary>
    /// Where the kerb lines through <paramref name="a"/> and <paramref name="b"/> cross, if that's back towards the
    /// node from both. Each line runs along its road, i.e. perpendicular to its side direction.
    /// </summary>
    private static bool Control(Vector3 a, Vector3 sideA, Vector3 b, Vector3 sideB, out Vector3 control)
    {
        control = default;
        // Along each road, out of the node: the side direction turned back a quarter.
        Vector2 da = -Left(Flat(sideA)), db = Left(Flat(sideB));
        if (!Intersect(Flat(a), da, Flat(b), db, out float ta, out float tb) || ta > 0.01f || tb > 0.01f) return false;
        Vector2 p = Flat(a) + da * ta;
        control = new Vector3(p.x, (a.y + b.y) * 0.5f, p.y);
        return true;
    }

    /// <summary>
    /// Where a road's two carriageway edges, run straight out from the plaza's centre, first cross the outline:
    /// distances along the road (<paramref name="left"/>, <paramref name="right"/>) and the points. An edge that
    /// misses (a road wider than the plaza) falls back to the centre line's crossing.
    /// </summary>
    private static void EdgeHits(Vector2 centre, End end, List<Vector3> outline, float y,
                                 out float left, out float right, out Vector3 leftHit, out Vector3 rightHit)
    {
        Vector2 side = Left(end.direction) * end.half;
        float middle = RayToOutline(centre, end.direction, outline);
        left = RayToOutline(centre + side, end.direction, outline);
        right = RayToOutline(centre - side, end.direction, outline);
        if (left <= 0f) left = middle;
        if (right <= 0f) right = middle;
        Vector2 l = centre + side + end.direction * left, r = centre - side + end.direction * right;
        leftHit = new Vector3(l.x, y, l.y);
        rightHit = new Vector3(r.x, y, r.y);
    }

    /// <summary>Where a road edge at <paramref name="mouth"/>, followed straight back into the node, meets the outline.</summary>
    private static Vector3 BackToWall(Vector3 mouth, Vector2 direction, List<Vector3> outline)
    {
        Vector2 p = Flat(mouth) + direction * LineToOutline(Flat(mouth), direction, outline);
        return new Vector3(p.x, mouth.y, p.y);
    }

    /// <summary>
    /// The plaza's edge from one road to the next, counter-clockwise: back along the first road's left edge to where
    /// it meets the outline, the outline itself (its corners untouched), then out along the next road's right edge
    /// to its mouth. If the two roads' openings overlap (the outline between them would run the wrong way round,
    /// more than <paramref name="roadsGap"/> plus a margin), it's a straight edge from mouth to mouth instead.
    /// <paramref name="alongLeft"/>/<paramref name="alongRight"/> say whether the run's ends follow a road edge.
    /// </summary>
    private static List<Vector3> PlazaRun(Vector3 centre, Vector3 mouthLeft, Vector3 leftHit, Vector3 rightHit, Vector3 mouthRight,
                                          List<Vector3> outline, float roadsGap, out bool alongLeft, out bool alongRight)
    {
        float start = Angle(centre, leftHit);
        float span = Mathf.Repeat(Angle(centre, rightHit) - start, Mathf.PI * 2f);
        if (span < 1e-3f) span = Mathf.PI * 2f; // a plaza with one road goes all the way round

        var run = new List<Vector3> { mouthLeft };
        alongLeft = alongRight = false;
        if (span > roadsGap + 0.5f)
        {
            run.Add(mouthRight);
            return run;
        }

        var between = new List<(float, Vector3)>();
        foreach (Vector3 p in outline)
        {
            float relative = Mathf.Repeat(Angle(centre, p) - start, Mathf.PI * 2f);
            if (relative > 1e-3f && relative < span - 1e-3f) between.Add((relative, p));
        }
        between.Sort((x, y) => x.Item1.CompareTo(y.Item1));

        alongLeft = AddDistinct(run, leftHit);
        foreach ((float _, Vector3 p) in between) AddDistinct(run, p);
        alongRight = AddDistinct(run, rightHit);
        if (!AddDistinct(run, mouthRight)) alongRight = false;
        return run;
    }

    /// <summary>
    /// The outer corner of a plaza sidewalk that starts where a road meets the outline at <paramref name="p"/>: where
    /// the outline pushed out by <paramref name="width"/> (along <paramref name="normal"/>; the edge runs along
    /// <paramref name="along"/>) crosses the road's edge, which leaves the plaza along <paramref name="road"/>. Falls
    /// back to straight out from the edge when they don't meet nearby (a road almost parallel to the outline).
    /// </summary>
    private static Vector3 KerbCorner(Vector3 p, Vector3 normal, Vector3 along, Vector2 road, float width)
    {
        Vector3 square = p + normal * width;
        Vector2 edge = Flat(along);
        if (edge.sqrMagnitude < 1e-8f || !Intersect(Flat(square), edge.normalized, Flat(p), road, out _, out float u)
            || u < 0f || u > width * 4f)
            return square;
        Vector2 q = Flat(p) + road * u;
        return new Vector3(q.x, p.y, q.y);
    }

    /// <summary>Appends <paramref name="p"/> unless it repeats the last point; true if it was added.</summary>
    private static bool AddDistinct(List<Vector3> run, Vector3 p)
    {
        if (run.Count > 0 && (run[^1] - p).sqrMagnitude < 1e-4f) return false;
        run.Add(p);
        return true;
    }

    /// <summary>
    /// <paramref name="run"/> pushed out by <paramref name="distance"/> on its outer (right-hand, for a
    /// counter-clockwise run) side, mitred at the corners. The ends use the given directions so the sidewalk lines
    /// up with the road's.
    /// </summary>
    private static List<Vector3> OffsetRun(List<Vector3> run, float distance, Vector3? startSide, Vector3? endSide, bool closed)
    {
        int n = run.Count;
        var result = new List<Vector3>(n);
        for (int i = 0; i < n; i++)
        {
            Vector3 normal;
            if (i == 0 && startSide.HasValue) normal = startSide.Value * distance;
            else if (i == n - 1 && endSide.HasValue) normal = endSide.Value * distance;
            else
            {
                // On a closed run the last point repeats the first.
                int previous = i > 0 ? i - 1 : closed ? n - 2 : 0;
                int next = i < n - 1 ? i + 1 : closed ? 1 : n - 1;
                Vector3 inNormal = Outward(run[previous], run[i]);
                Vector3 outNormal = Outward(run[i], run[next]);
                if (i == 0 && !closed) inNormal = outNormal;
                if (i == n - 1 && !closed) outNormal = inNormal;
                Vector3 mitre = (inNormal + outNormal).normalized;
                if (mitre == Vector3.zero) mitre = outNormal;
                normal = mitre * (distance / Mathf.Max(0.3f, Vector3.Dot(mitre, outNormal)));
            }
            result.Add(run[i] + normal);
        }
        return result;
    }

    private static Vector3 Outward(Vector3 from, Vector3 to)
    {
        Vector3 d = Vector3.ProjectOnPlane(to - from, Vector3.up);
        if (d.sqrMagnitude < 1e-8f) return Vector3.zero;
        d.Normalize();
        return new Vector3(d.z, 0f, -d.x);
    }

    /// <summary>Carriageway from <paramref name="centre"/> out to a closed counter-clockwise boundary.</summary>
    private static void Fan(Geometry geo, Vector3 centre, List<Vector3> boundary)
    {
        int c = geo.Add(centre, Flat(centre));
        int first = geo.Count;
        foreach (Vector3 p in boundary) geo.Add(p, Flat(p));
        for (int i = 0; i < boundary.Count; i++)
            geo.Triangle(k_RoadSubmesh, c, first + i, first + (i + 1) % boundary.Count, Vector3.up);
    }

    // ------------------------------------------------------------------ helpers

    private static Vector2 Flat(Vector3 v) => new(v.x, v.z);
    private static Vector3 Flat3(Vector3 v) => new(v.x, 0f, v.z);
    private static Vector2 Left(Vector2 d) => new(-d.y, d.x);

    /// <summary>Horizontal unit vector to the right of <paramref name="tangent"/>; <paramref name="fallback"/> if it's vertical.</summary>
    /// <summary>Horizontal unit vector to the right of <paramref name="tangent"/> (or <paramref name="fallback"/> if it is vertical).</summary>
    public static Vector3 Lateral(Vector3 tangent, Vector3 fallback)
    {
        Vector3 r = Vector3.Cross(Vector3.up, tangent);
        r.y = 0f;
        return r.sqrMagnitude > 1e-8f ? r.normalized : fallback;
    }

    /// <summary>Degrees counter-clockwise from <paramref name="a"/> round to <paramref name="b"/>, in (0, 360].</summary>
    private static float Gap(End a, End b)
    {
        float gap = Mathf.Repeat(b.angle - a.angle, Mathf.PI * 2f) * Mathf.Rad2Deg;
        return gap < 1e-3f ? 360f : gap;
    }

    private static float Angle(Vector3 centre, Vector3 p) => Mathf.Atan2(p.z - centre.z, p.x - centre.x);

    private static bool Intersect(Vector2 p, Vector2 d, Vector2 q, Vector2 e, out float t, out float u)
    {
        float denominator = d.x * e.y - d.y * e.x;
        t = u = 0f;
        if (Mathf.Abs(denominator) < 1e-5f) return false;
        Vector2 w = q - p;
        t = (w.x * e.y - w.y * e.x) / denominator;
        u = (w.x * d.y - w.y * d.x) / denominator;
        return true;
    }

    /// <summary>Distance from <paramref name="origin"/> along <paramref name="direction"/> to the outline (nearest hit).</summary>
    private static float RayToOutline(Vector2 origin, Vector2 direction, List<Vector3> outline)
    {
        float best = float.MaxValue;
        for (int i = 0; i < outline.Count; i++)
        {
            Vector2 a = Flat(outline[i]), b = Flat(outline[(i + 1) % outline.Count]);
            if (!Intersect(origin, direction, a, b - a, out float t, out float u)) continue;
            if (t > 0f && u >= 0f && u <= 1f) best = Mathf.Min(best, t);
        }
        return best == float.MaxValue ? 0f : best;
    }

    /// <summary>
    /// Signed distance along <paramref name="direction"/> from <paramref name="origin"/> to the nearest place its
    /// line crosses the outline, either way; 0 if it never does.
    /// </summary>
    private static float LineToOutline(Vector2 origin, Vector2 direction, List<Vector3> outline)
    {
        float best = float.MaxValue;
        for (int i = 0; i < outline.Count; i++)
        {
            Vector2 a = Flat(outline[i]), b = Flat(outline[(i + 1) % outline.Count]);
            if (!Intersect(origin, direction, a, b - a, out float t, out float u)) continue;
            if (u >= 0f && u <= 1f && Mathf.Abs(t) < Mathf.Abs(best)) best = t;
        }
        return best == float.MaxValue ? 0f : best;
    }

    /// <summary>
    /// How far along the road from <paramref name="end"/> the point <paramref name="offset"/> metres to the road's
    /// right (negative is left) first lies outside the outline; 0 if it already does.
    /// </summary>
    private static float OutOfOutline(End end, float offset, List<Vector3> outline)
    {
        Curve curve = end.curve;
        bool Outside(float distance)
        {
            float t = curve.TAt(end.atStart ? distance : curve.Length - distance);
            Vector3 p = curve.Position(t) + Lateral(curve.Tangent(t), Vector3.right) * offset;
            return !Inside(Flat(p), outline);
        }

        if (Outside(0f)) return 0f;
        const float step = 0.5f;
        float limit = curve.Length * 0.5f, inside = 0f;
        for (float d = step; d <= limit; d += step)
        {
            if (!Outside(d))
            {
                inside = d;
                continue;
            }
            float outside = d;
            for (int k = 0; k < 8; k++)
            {
                float mid = (inside + outside) * 0.5f;
                if (Outside(mid)) outside = mid;
                else inside = mid;
            }
            return outside;
        }
        return 0f;
    }

    private static bool Inside(Vector2 p, List<Vector3> outline)
    {
        bool inside = false;
        for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
        {
            Vector2 a = Flat(outline[i]), b = Flat(outline[j]);
            if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
        }
        return inside;
    }

    private static Vector3 Quadratic(Vector3 a, Vector3 b, Vector3 c, float t)
    {
        float u = 1f - t;
        return u * u * a + 2f * u * t * b + t * t * c;
    }

    /// <summary>Counter-clockwise round <paramref name="centre"/> from <paramref name="a"/> to <paramref name="b"/>.</summary>
    private static Vector3 Polar(Vector3 centre, Vector3 a, Vector3 b, float t)
    {
        float from = Angle(centre, a);
        float angle = from + Mathf.Repeat(Angle(centre, b) - from, Mathf.PI * 2f) * t;
        float radius = Mathf.Lerp(Vector2.Distance(Flat(a), Flat(centre)), Vector2.Distance(Flat(b), Flat(centre)), t);
        return new Vector3(centre.x + Mathf.Cos(angle) * radius, Mathf.Lerp(a.y, b.y, t), centre.z + Mathf.Sin(angle) * radius);
    }

    private static float SignedArea(List<Vector3> points)
    {
        float area = 0f;
        for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
            area += points[j].x * points[i].z - points[i].x * points[j].z;
        return area * 0.5f;
    }

    private static List<Vector3> Repeat(Vector3 v, int count)
    {
        var list = new List<Vector3>(count);
        for (int i = 0; i < count; i++) list.Add(v);
        return list;
    }

    /// <summary>Top-down UVs in metres.</summary>
    private static List<Vector2> Planar(List<Vector3> points)
    {
        var uvs = new List<Vector2>(points.Count);
        foreach (Vector3 p in points) uvs.Add(Flat(p));
        return uvs;
    }

    /// <summary>UVs for a vertical face: u is the distance along <paramref name="a"/>, v the height to <paramref name="b"/>.</summary>
    private static void Along(List<Vector3> a, List<Vector3> b, out List<Vector2> uvA, out List<Vector2> uvB)
    {
        uvA = new List<Vector2>(a.Count);
        uvB = new List<Vector2>(a.Count);
        float distance = 0f;
        for (int i = 0; i < a.Count; i++)
        {
            if (i > 0) distance += Vector3.Distance(a[i - 1], a[i]);
            uvA.Add(new Vector2(distance, 0f));
            uvB.Add(new Vector2(distance, b[i].y - a[i].y));
        }
    }

    // ------------------------------------------------------------------ types

    /// <summary>A cubic Bézier with an arc-length table.</summary>
    /// <summary>A road's arc-length-parametrised Bézier, in the network's local space.</summary>
    public sealed class Curve
    {
        private const int k_Samples = 64;
        private readonly Vector3 m_P0, m_P1, m_P2, m_P3;
        private readonly float[] m_Lengths = new float[k_Samples + 1];

        public float Length => m_Lengths[k_Samples];

        public Curve(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
        {
            (m_P0, m_P1, m_P2, m_P3) = (p0, p1, p2, p3);
            Vector3 previous = p0;
            for (int i = 1; i <= k_Samples; i++)
            {
                Vector3 p = Position(i / (float)k_Samples);
                m_Lengths[i] = m_Lengths[i - 1] + Vector3.Distance(previous, p);
                previous = p;
            }
        }

        public Vector3 Position(float t) => Bezier(m_P0, m_P1, m_P2, m_P3, t);

        public Vector3 Tangent(float t)
        {
            Vector3 d = BezierDerivative(m_P0, m_P1, m_P2, m_P3, t);
            return d.sqrMagnitude > 1e-8f ? d.normalized : (m_P3 - m_P0).normalized;
        }

        /// <summary>The curve parameter <paramref name="distance"/> metres from the start.</summary>
        public float TAt(float distance)
        {
            if (distance <= 0f) return 0f;
            if (distance >= Length) return 1f;
            int lo = 0, hi = k_Samples;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (m_Lengths[mid] < distance) lo = mid;
                else hi = mid;
            }
            float span = m_Lengths[hi] - m_Lengths[lo];
            float f = span > 1e-6f ? (distance - m_Lengths[lo]) / span : 0f;
            return (lo + f) / k_Samples;
        }
    }

    /// <summary>Vertex and index lists for the two submeshes.</summary>
    private sealed class Geometry
    {
        private readonly List<Vector3> m_Vertices = new();
        private readonly List<Vector2> m_UVs = new();
        private readonly List<int>[] m_Triangles = { new(), new() };

        public int Count => m_Vertices.Count;

        /// <summary>Outer sidewalk edges and dead-end lines, each with the paved side on its left.</summary>
        public readonly List<List<Vector3>> Frontage = new();

        /// <summary>One per <see cref="Frontage"/> line: true for a dead-end line.</summary>
        public readonly List<bool> FrontageCaps = new();

        /// <summary>Every sidewalk piece's kerb and outer edge, as <see cref="Sidewalk"/> was given them.</summary>
        public readonly List<SidewalkEdges> Sidewalks = new();

        /// <summary>Adds a frontage line, turned round if <paramref name="paved"/> (towards the road) is on its right.</summary>
        public void AddFrontage(List<Vector3> line, Vector2 paved)
        {
            if (line.Count < 2) return;
            int mid = Mathf.Min(line.Count / 2, line.Count - 2);
            Vector2 along = Flat(line[mid + 1] - line[mid]);
            if (along.sqrMagnitude < 1e-8f) along = Flat(line[^1] - line[0]);
            if (Vector2.Dot(Left(along), paved) < 0f) line.Reverse();
            Frontage.Add(line);
            FrontageCaps.Add(true);
        }

        public int Add(Vector3 position, Vector2 uv)
        {
            m_Vertices.Add(position);
            m_UVs.Add(uv);
            return m_Vertices.Count - 1;
        }

        /// <summary>Adds a triangle wound so its face points along <paramref name="facing"/>.</summary>
        public void Triangle(int submesh, int a, int b, int c, Vector3 facing)
        {
            Vector3 normal = Vector3.Cross(m_Vertices[b] - m_Vertices[a], m_Vertices[c] - m_Vertices[a]);
            if (normal.sqrMagnitude < 1e-12f) return;
            if (Vector3.Dot(normal, facing) < 0f) (b, c) = (c, b);
            List<int> list = m_Triangles[submesh];
            list.Add(a);
            list.Add(b);
            list.Add(c);
        }

        /// <summary>Quads between two matched polylines, each facing along the average of its rows' <paramref name="facing"/>.</summary>
        public void Strip(int submesh, List<Vector3> a, List<Vector3> b, List<Vector3> facing, List<Vector2> uvA, List<Vector2> uvB)
        {
            int n = a.Count, first = m_Vertices.Count;
            for (int i = 0; i < n; i++)
            {
                Add(a[i], uvA[i]);
                Add(b[i], uvB[i]);
            }
            for (int i = 0; i < n - 1; i++)
            {
                int a0 = first + i * 2, b0 = a0 + 1, a1 = a0 + 2, b1 = a0 + 3;
                Vector3 f = facing[i] + facing[i + 1];
                Triangle(submesh, a0, b0, b1, f);
                Triangle(submesh, a0, b1, a1, f);
            }
        }

        public void WriteTo(Mesh mesh)
        {
            mesh.Clear();
            mesh.SetVertices(m_Vertices);
            mesh.SetUVs(0, m_UVs);
            mesh.subMeshCount = 2;
            mesh.SetTriangles(m_Triangles[0], 0);
            mesh.SetTriangles(m_Triangles[1], 1);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
        }
    }
}
