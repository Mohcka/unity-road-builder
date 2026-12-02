using System.Collections.Generic;
using UnityEngine;
using Curve = RoadMeshBuilder.Curve;
using RoadEnd = RoadMeshBuilder.RoadEnd;
using RoadSpan = RoadMeshBuilder.RoadSpan;

/// <summary>
/// Builds <see cref="RoadMarkings"/>: every mark is a flat band following a road's curve at a sideways offset, lifted a
/// little off the surface, its colour in the vertices (linear). Works from <see cref="RoadNetwork.Spans"/>, so it
/// stops where the built carriageway stops: hubs and plazas are left clear, except that a bend's centre line can be
/// carried across.
/// </summary>
public static class RoadMarkingsBuilder
{
    private sealed class Paint
    {
        public readonly List<Vector3> pos = new();
        public readonly List<Color32> col = new();
        public readonly List<int> tris = new();
        public Matrix4x4 toLocal;
        public float lift, spacing, wear;
        public uint seed = 2463534242u;

        public float Noise()
        {
            // xorshift: the same markings every rebuild.
            seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5;
            return (seed & 0xFFFFFF) / (float)0xFFFFFF;
        }

        /// <summary>A band along a curve (used across bend hubs, which have no road sections to follow).</summary>
        public void Band(Curve curve, float d0, float d1, float offset, float width, Color colour)
        {
            if (d1 - d0 < 0.02f) return;
            int steps = Mathf.Max(1, Mathf.CeilToInt((d1 - d0) / spacing));
            Vector3 lateral = Vector3.right;
            var centres = new List<Vector3>(steps + 1);
            var laterals = new List<Vector3>(steps + 1);
            for (int i = 0; i <= steps; i++)
            {
                float t = curve.TAt(Mathf.Lerp(d0, d1, i / (float)steps));
                lateral = RoadMeshBuilder.Lateral(curve.Tangent(t), lateral);
                centres.Add(curve.Position(t));
                laterals.Add(lateral);
            }
            Band(centres, laterals, offset, width, colour);
        }

        /// <summary>
        /// A band from <paramref name="d0"/> to <paramref name="d1"/> metres along a road, centred
        /// <paramref name="offset"/> metres to the right of its centre (negative: left), lying on the road's own
        /// surface: it bends exactly where the carriageway's cross-sections are, so it neither sinks into nor floats
        /// over the road however coarse the profile's spacing.
        /// </summary>
        public void Band(Surface road, float d0, float d1, float offset, float width, Color colour)
        {
            d0 = Mathf.Max(d0, road.from);
            d1 = Mathf.Min(d1, road.to);
            if (d1 - d0 < 0.02f) return;
            var centres = new List<Vector3>();
            var laterals = new List<Vector3>();
            void Add(float d)
            {
                road.At(d, out Vector3 c, out Vector3 l);
                centres.Add(c);
                laterals.Add(l);
            }
            Add(d0);
            for (int i = 1; i < road.steps; i++)
            {
                float d = road.Section(i);
                if (d > d0 + 0.01f && d < d1 - 0.01f) Add(d);
            }
            Add(d1);
            Band(centres, laterals, offset, width, colour);
        }

        /// <summary>
        /// Quads between consecutive cross-sections: <paramref name="centres"/>[i] + <paramref name="laterals"/>[i] ×
        /// (offset ± width / 2), lifted.
        /// </summary>
        private void Band(List<Vector3> centres, List<Vector3> laterals, float offset, float width, Color colour)
        {
            int first = pos.Count;
            for (int i = 0; i < centres.Count; i++)
            {
                Vector3 p = centres[i] + Vector3.up * lift;
                pos.Add(toLocal.MultiplyPoint3x4(p + laterals[i] * (offset - width * 0.5f)));
                pos.Add(toLocal.MultiplyPoint3x4(p + laterals[i] * (offset + width * 0.5f)));
                col.Add(Worn(colour));
                col.Add(Worn(colour));
            }
            for (int i = 0; i < centres.Count - 1; i++)
            {
                int a = first + i * 2; // left, right; next section a+2, a+3. Clockwise from above.
                tris.Add(a); tris.Add(a + 2); tris.Add(a + 1);
                tris.Add(a + 1); tris.Add(a + 2); tris.Add(a + 3);
            }
        }

        /// <summary>Quads between matching points of two edges (network space, left then right), lifted.</summary>
        public void Strip(List<Vector3> left, List<Vector3> right, Color colour)
        {
            int first = pos.Count;
            for (int i = 0; i < left.Count; i++)
            {
                pos.Add(toLocal.MultiplyPoint3x4(left[i] + Vector3.up * lift));
                pos.Add(toLocal.MultiplyPoint3x4(right[i] + Vector3.up * lift));
                col.Add(Worn(colour));
                col.Add(Worn(colour));
            }
            for (int i = 0; i < left.Count - 1; i++)
            {
                int k = first + i * 2;
                tris.Add(k); tris.Add(k + 2); tris.Add(k + 1);
                tris.Add(k + 1); tris.Add(k + 2); tris.Add(k + 3);
            }
        }

        private Color32 Worn(Color c)
        {
            float k = 1f - wear * Noise();
            return new Color(c.r * k, c.g * k, c.b * k, 1f);
        }
    }

    /// <summary>
    /// A road's carriageway as <see cref="RoadMeshBuilder"/> built it: cross-sections evenly spaced from the span's
    /// start to its end at the profile's spacing, flat quads between them. <see cref="At"/> is the centre and the
    /// (unnormalised) sideways vector at any distance, interpolated the way the road's own vertices are.
    /// </summary>
    private sealed class Surface
    {
        public readonly float from, to;
        public readonly int steps;
        private readonly Vector3[] m_Centres, m_Laterals;

        public Surface(RoadSpan span, float spacing)
        {
            m_Span = span;
            from = span.from;
            to = span.to;
            // Same sections as RoadMeshBuilder.Sample.
            steps = Mathf.Max(1, Mathf.CeilToInt((to - from) / spacing));
            m_Centres = new Vector3[steps + 1];
            m_Laterals = new Vector3[steps + 1];
            Vector3 lateral = Vector3.right;
            for (int i = 0; i <= steps; i++)
            {
                float t = span.curve.TAt(Section(i));
                lateral = RoadMeshBuilder.Lateral(span.curve.Tangent(t), lateral);
                m_Centres[i] = span.curve.Position(t);
                m_Laterals[i] = lateral;
            }
        }

        private readonly RoadSpan m_Span;

        public float Section(int i) => from + (to - from) * i / steps;

        /// <summary>
        /// The point <paramref name="offset"/> metres right of the centre at <paramref name="d"/>; before the span's
        /// start or past its end it carries straight on along the road's end direction (over the hub or plaza fill).
        /// </summary>
        public Vector3 Point(float d, float offset)
        {
            float clamped = Mathf.Clamp(d, from, to);
            At(clamped, out Vector3 c, out Vector3 l);
            if (!Mathf.Approximately(clamped, d)) c += Along(clamped) * (d - clamped);
            return c + l * offset;
        }

        /// <summary>Horizontal unit direction of the road at <paramref name="d"/>, start to end.</summary>
        public Vector3 Along(float d)
        {
            Vector3 t = m_Span.curve.Tangent(m_Span.curve.TAt(d));
            t.y = 0f;
            return t.sqrMagnitude > 1e-8f ? t.normalized : Vector3.forward;
        }

        public void At(float d, out Vector3 centre, out Vector3 lateral)
        {
            float u = to > from ? Mathf.Clamp01((d - from) / (to - from)) * steps : 0f;
            int i = Mathf.Min((int)u, steps - 1);
            float f = u - i;
            centre = Vector3.Lerp(m_Centres[i], m_Centres[i + 1], f);
            lateral = Vector3.Lerp(m_Laterals[i], m_Laterals[i + 1], f);
        }
    }

    /// <summary>Fills <paramref name="mesh"/>; <paramref name="toLocal"/> maps network space to the mesh's. Returns triangles.</summary>
    public static int Build(RoadNetwork network, RoadMarkingSettings s, Matrix4x4 toLocal, Mesh mesh)
    {
        var paint = new Paint { toLocal = toLocal, lift = s.lift, spacing = s.spacing, wear = s.wear };
        Color yellow = s.yellow.linear, white = s.white.linear;
        float yellowOffset = (s.lineGap + s.lineWidth) * 0.5f;

        foreach (RoadSpan span in network.Spans)
        {
            if (span.road.noMarkings || span.to - span.from < 0.5f) continue;
            var road = new Surface(span, network.Profile.spacing);
            float crossing = s.crossingInset + s.crossingDepth;
            bool Crosses(RoadEnd end) => s.crossings && (end == RoadEnd.Intersection ||
                                                         (end == RoadEnd.Bend && s.crossingsAtBends) ||
                                                         (end == RoadEnd.Plaza && s.crossingsAtPlazas));

            // At a plaza the crossing lies along the plaza's wall, so on a road that meets it at an angle it is
            // slanted to match: WallAt gives, per sideways offset, how far along the road the wall is.
            List<Vector3> startWall = Crosses(span.start) && span.start == RoadEnd.Plaza ? PlazaOutline(network, span.road.startNode) : null;
            List<Vector3> endWall = Crosses(span.end) && span.end == RoadEnd.Plaza ? PlazaOutline(network, span.road.endNode) : null;

            float Trim(RoadEnd end, List<Vector3> wall, bool atStart)
            {
                if (wall == null) return TrimOf(end);
                float w = MouthAt(road, wall, atStart, span.half, 0f);
                return (atStart ? w - span.from : span.to - w) + crossing + s.centreLineBack;
            }
            float TrimOf(RoadEnd end) => end switch
            {
                _ when Crosses(end) => crossing + s.centreLineBack,
                RoadEnd.Intersection => s.centreLineBack,
                RoadEnd.Plaza or RoadEnd.DeadEnd => s.endGap,
                _ => 0f,
            };
            float a = span.from + Trim(span.start, startWall, true), b = span.to - Trim(span.end, endWall, false);

            if (s.centreLine && b > a)
            {
                paint.Band(road, a, b, -yellowOffset, s.lineWidth, yellow);
                paint.Band(road, a, b, yellowOffset, s.lineWidth, yellow);
            }

            if (s.laneDashes && span.half * 2f >= s.laneMinWidth && b > a)
            {
                float lane = span.half * 0.5f, period = s.dashLength + s.dashGap;
                // Dashes centred on the stretch, so both ends look the same.
                int count = Mathf.FloorToInt((b - a + s.dashGap) / period);
                float start = a + ((b - a) - (count * period - s.dashGap)) * 0.5f;
                for (int i = 0; i < count; i++)
                {
                    float d = start + i * period;
                    paint.Band(road, d, d + s.dashLength, -lane, s.dashWidth, white);
                    paint.Band(road, d, d + s.dashLength, lane, s.dashWidth, white);
                }
            }

            if (startWall != null) WallCrossing(paint, span, road, startWall, true, s, white);
            else if (Crosses(span.start)) Crossing(paint, span, road, span.from + s.crossingInset, s, white);
            if (endWall != null) WallCrossing(paint, span, road, endWall, false, s, white);
            else if (Crosses(span.end)) Crossing(paint, span, road, span.to - crossing, s, white);
        }

        // A bend with crossings stops its centre lines short of them, like an intersection.
        if (s.centreLine && s.bridgeBends && !(s.crossings && s.crossingsAtBends)) Bridges(network, paint, s, yellow, yellowOffset);

        mesh.Clear();
        mesh.indexFormat = paint.pos.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        mesh.SetVertices(paint.pos);
        mesh.SetColors(paint.col);
        var normals = new Vector3[paint.pos.Count];
        Vector3 up = toLocal.MultiplyVector(Vector3.up).normalized;
        for (int i = 0; i < normals.Length; i++) normals[i] = up;
        mesh.SetNormals(normals);
        mesh.SetTriangles(paint.tris, 0);
        mesh.RecalculateBounds();
        return paint.tris.Count / 3;
    }

    /// <summary>Zebra stripes (running along the road) from <paramref name="d"/> for the crossing's depth.</summary>
    private static void Crossing(Paint paint, RoadSpan span, Surface road, float d, RoadMarkingSettings s, Color colour)
    {
        if (d < span.from - 0.01f || d + s.crossingDepth > span.to + 0.01f) return; // road too short for one
        float usable = span.half * 2f - s.stripeMargin * 2f;
        float period = s.stripeWidth + s.stripeGap;
        int count = Mathf.FloorToInt((usable + s.stripeGap) / period);
        if (count < 1) return;
        float first = -(count * period - s.stripeGap) * 0.5f + s.stripeWidth * 0.5f;
        for (int i = 0; i < count; i++)
            paint.Band(road, d, d + s.crossingDepth, first + i * period, s.stripeWidth, colour);
    }

    /// <summary>The outline of the plaza a road end at <paramref name="nodeId"/> meets (its centre or a wall point).</summary>
    private static List<Vector3> PlazaOutline(RoadNetwork network, int nodeId)
    {
        RoadNode node = network.FindNode(nodeId);
        RoadNode plaza = node.kind == RoadNodeKind.Plaza ? node : network.WallOf(node);
        if (plaza == null) return null;
        List<Vector3> outline = RoadMeshBuilder.PlazaOutline(plaza);
        return outline.Count >= 3 ? outline : null;
    }

    /// <summary>
    /// How far along the road the plaza's wall is at <paramref name="offset"/> metres right of the centre: from the
    /// road's end (its start if <paramref name="atStart"/>), back along the end direction to the outline. The road's
    /// built end is where both its edges are clear of the plaza, so one side's wall is usually behind it.
    /// </summary>
    private static float WallAt(Surface road, List<Vector3> outline, bool atStart, float offset)
    {
        float d = atStart ? road.from : road.to;
        Vector3 into = road.Along(d) * (atStart ? -1f : 1f);
        // Cast from well outside the plaza back in: from the road's end itself, which can sit right on the outline
        // (a wall point), the first crossing found may be the far wall.
        float reach = Mathf.Abs(offset) * 2f + 20f;
        Vector3 p = road.Point(d, offset) - into * reach;
        Vector3? hit = RoadMeshBuilder.OutlineCrossing(outline, p, into);
        if (hit == null) return d;
        float back = new Vector2(hit.Value.x - p.x, hit.Value.z - p.z).magnitude - reach;
        return atStart ? d - back : d + back;
    }

    /// <summary>
    /// The plaza's mouth for this road: the straight line between where its two edges meet the wall, as a distance
    /// along the road at <paramref name="offset"/>. Straight even where the outline rounds across the opening, so the
    /// crossing doesn't bow.
    /// </summary>
    private static float MouthAt(Surface road, List<Vector3> outline, bool atStart, float half, float offset)
    {
        float left = WallAt(road, outline, atStart, -half), right = WallAt(road, outline, atStart, half);
        return Mathf.Lerp(left, right, Mathf.InverseLerp(-half, half, offset));
    }

    /// <summary>
    /// Zebra stripes along the road, as <see cref="Crossing"/>, but each stripe starts at the plaza's mouth (plus
    /// the inset) on its own two sides, so the crossing runs parallel to the wall.
    /// </summary>
    private static void WallCrossing(Paint paint, RoadSpan span, Surface road, List<Vector3> outline, bool atStart,
                                     RoadMarkingSettings s, Color colour)
    {
        float usable = span.half * 2f - s.stripeMargin * 2f;
        float period = s.stripeWidth + s.stripeGap;
        int count = Mathf.FloorToInt((usable + s.stripeGap) / period);
        if (count < 1) return;
        float first = -(count * period - s.stripeGap) * 0.5f + s.stripeWidth * 0.5f;
        const int k_Steps = 4;
        var left = new List<Vector3>(k_Steps + 1);
        var right = new List<Vector3>(k_Steps + 1);
        for (int i = 0; i < count; i++)
        {
            float o = first + i * period, oL = o - s.stripeWidth * 0.5f, oR = o + s.stripeWidth * 0.5f;
            // Each side's near end (towards the road's start), in road order so the quads face up.
            float nearL = atStart ? MouthAt(road, outline, true, span.half, oL) + s.crossingInset
                                  : MouthAt(road, outline, false, span.half, oL) - s.crossingInset - s.crossingDepth;
            float nearR = atStart ? MouthAt(road, outline, true, span.half, oR) + s.crossingInset
                                  : MouthAt(road, outline, false, span.half, oR) - s.crossingInset - s.crossingDepth;
            if (atStart ? Mathf.Max(nearL, nearR) + s.crossingDepth > road.to : Mathf.Min(nearL, nearR) < road.from)
                return; // road too short for one
            left.Clear();
            right.Clear();
            for (int k = 0; k <= k_Steps; k++)
            {
                float f = s.crossingDepth * k / k_Steps;
                left.Add(road.Point(nearL + f, oL));
                right.Add(road.Point(nearR + f, oR));
            }
            paint.Strip(left, right, colour);
        }
    }

    /// <summary>
    /// Where a street bends (a hub with two roads), joins their centre lines across the hub with a curve that leaves
    /// each road along its own direction.
    /// </summary>
    private static void Bridges(RoadNetwork network, Paint paint, RoadMarkingSettings s, Color colour, float offset)
    {
        var atNode = new Dictionary<int, List<(RoadSpan span, bool atStart)>>();
        foreach (RoadSpan span in network.Spans)
        {
            if (span.road.noMarkings) continue;
            if (span.start == RoadEnd.Bend) Add(span.road.startNode, (span, true));
            if (span.end == RoadEnd.Bend) Add(span.road.endNode, (span, false));
        }
        void Add(int node, (RoadSpan, bool) end)
        {
            if (!atNode.TryGetValue(node, out var list)) atNode[node] = list = new();
            list.Add(end);
        }

        foreach (var pair in atNode.Values)
        {
            if (pair.Count != 2) continue;
            End(pair[0], out Vector3 p0, out Vector3 in0);
            End(pair[1], out Vector3 p3, out Vector3 in1);
            float reach = Vector3.Distance(p0, p3) * 0.4f;
            if (reach < 0.05f) continue;
            var bridge = new Curve(p0, p0 + in0 * reach, p3 + in1 * reach, p3);
            paint.Band(bridge, 0f, bridge.Length, -offset, s.lineWidth, colour);
            paint.Band(bridge, 0f, bridge.Length, offset, s.lineWidth, colour);
        }

        // The road's end at the hub and its direction into the hub.
        static void End((RoadSpan span, bool atStart) e, out Vector3 p, out Vector3 into)
        {
            float d = e.atStart ? e.span.from : e.span.to;
            float t = e.span.curve.TAt(d);
            p = e.span.curve.Position(t);
            into = e.span.curve.Tangent(t) * (e.atStart ? -1f : 1f);
        }
    }
}
