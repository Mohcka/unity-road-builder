using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The maths behind <see cref="RoadPit"/>: an outline of points on a surface is extruded down along the surface's normal
/// into a prism; <see cref="Cut"/> removes everything inside the prism from a surface mesh (road, sidewalk and kerb alike,
/// clipped in 3D, so vertical kerb faces cut as cleanly as flat ones) and <see cref="BuildPit"/> makes the hole's inner
/// walls and floor. The walls' top edge is the surface's own cross-section along each outline edge, so it meets the cut
/// exactly, even where the outline crosses a kerb. All work is in world space.
/// </summary>
public static class PitGeometry
{
    private const float k_Eps = 1e-5f;
    private const float k_AreaEps = 1e-7f;

    // ------------------------------------------------------------------ outline

    /// <summary>A pit's prism: the outline (counter-clockwise seen from above the surface) on the plane across
    /// <see cref="normal"/>, split into convex pieces, between the floor height and a little above the highest point.</summary>
    public sealed class Outline
    {
        public Vector3 normal, u, v;
        public Vector2[] poly;
        public Vector3[] points;   // the outline points, world, in poly's order
        public int[] tris;         // the area triangulated (index triples into flat): the convex pieces
        public Vector2[] flat;     // poly, then every hole's points: what tris index
        public float floor, top;
        public Vector2 min, max;   // poly's bounds

        /// <summary>Islands inside this pit (other pits drawn wholly inside it), clockwise in this frame, with their
        /// world points in the same order. The ground inside them is kept and the pit gets walls around them.</summary>
        public readonly List<Vector2[]> holes = new List<Vector2[]>();
        public readonly List<Vector3[]> holePoints = new List<Vector3[]>();

        /// <summary>Drawn wholly inside another pit (an odd number of pits deep): it cuts nothing itself, it's a hole
        /// in <see cref="parent"/>.</summary>
        public bool island;
        public Outline parent;

        public Vector2 To2(Vector3 p) => new Vector2(Vector3.Dot(p, u), Vector3.Dot(p, v));
        public float H(Vector3 p) => Vector3.Dot(p, normal);
        public Vector3 To3(Vector2 q, float h) => u * q.x + v * q.y + normal * h;
    }

    /// <summary>Builds the prism for <paramref name="points"/> (world, on the surface). <paramref name="rise"/> is how
    /// far above the highest point the cut still reaches (a sidewalk the outline crosses can stand above every point).
    /// Returns null with a reason when the outline can't make a pit.</summary>
    public static Outline MakeOutline(IList<Vector3> points, Vector3 normal, float depth, float rise, out string error)
    {
        error = null;
        if (points == null || points.Count < 3) { error = "A pit needs at least 3 points."; return null; }
        var o = new Outline { normal = normal.sqrMagnitude > 1e-8f ? normal.normalized : Vector3.up };
        Vector3 helper = Mathf.Abs(o.normal.z) < 0.9f ? Vector3.forward : Vector3.right;
        // u x v = n with Unity's left-handed cross: u = v x n.
        o.v = Vector3.Cross(o.normal, Vector3.Cross(helper, o.normal)).normalized;
        o.u = Vector3.Cross(o.v, o.normal).normalized;
        if (Vector3.Dot(Vector3.Cross(o.u, o.v), o.normal) < 0) o.u = -o.u;

        var pts = new List<Vector3>(points);
        // Drop repeated points (a double click, or the closing click on the first point).
        for (int i = pts.Count - 1; i >= 0 && pts.Count > 0; i--)
        {
            Vector2 a = o.To2(pts[i]), b = o.To2(pts[(i + 1) % pts.Count]);
            if ((a - b).sqrMagnitude < 1e-6f && pts.Count > 1) pts.RemoveAt(i);
        }
        if (pts.Count < 3) { error = "A pit needs at least 3 separate points."; return null; }

        var poly = new Vector2[pts.Count];
        for (int i = 0; i < pts.Count; i++) poly[i] = o.To2(pts[i]);
        float area = SignedArea(poly);
        if (Mathf.Abs(area) < 1e-4f) { error = "The outline has no area."; return null; }
        if (area < 0) { System.Array.Reverse(poly); pts.Reverse(); }
        if (SelfIntersects(poly)) error = "The outline crosses itself; the pit may come out wrong.";

        o.poly = poly;
        o.points = pts.ToArray();
        o.flat = poly;
        o.tris = Triangulate(poly);
        float lo = float.MaxValue, hi = float.MinValue;
        o.min = new Vector2(float.MaxValue, float.MaxValue);
        o.max = new Vector2(float.MinValue, float.MinValue);
        for (int i = 0; i < pts.Count; i++)
        {
            float h = o.H(pts[i]);
            lo = Mathf.Min(lo, h); hi = Mathf.Max(hi, h);
            o.min = Vector2.Min(o.min, poly[i]); o.max = Vector2.Max(o.max, poly[i]);
        }
        o.floor = lo - Mathf.Max(depth, 0.05f);
        o.top = hi + rise;
        return o;
    }

    // ------------------------------------------------------------------ islands

    /// <summary>
    /// Works out which outlines lie wholly inside others. An outline inside an odd number of others is an island: it
    /// becomes a hole in the pit directly around it (the ground inside it comes back) and cuts nothing itself. One inside
    /// an even number (a pit inside an island inside a pit) is a pit again. Outlines that only partly overlap still
    /// just add up, as before. Re-triangulates every pit that gained holes.
    /// </summary>
    public static void Nest(IList<Outline> outlines)
    {
        int n = outlines.Count;
        if (n < 2) return;
        var inside = new bool[n, n]; // [a, b]: b lies inside a
        var level = new int[n];
        for (int a = 0; a < n; a++)
        for (int b = 0; b < n; b++)
        {
            if (a == b || outlines[a] == null || outlines[b] == null) continue;
            if (Contains(outlines[a], outlines[b])) { inside[a, b] = true; level[b]++; }
        }

        for (int b = 0; b < n; b++)
        {
            Outline ob = outlines[b];
            if (ob == null || level[b] % 2 == 0) continue;
            // The pit directly around it: the container one level up.
            int parent = -1;
            for (int a = 0; a < n; a++)
                if (inside[a, b] && level[a] == level[b] - 1) { parent = a; break; }
            if (parent < 0) continue;
            Outline op = outlines[parent];
            ob.island = true;
            ob.parent = op;
            ob.tris = new int[0];

            var ring = new Vector2[ob.points.Length];
            var ringPts = (Vector3[])ob.points.Clone();
            for (int i = 0; i < ring.Length; i++) ring[i] = op.To2(ringPts[i]);
            if (SignedArea(ring) > 0) { System.Array.Reverse(ring); System.Array.Reverse(ringPts); } // holes run clockwise
            op.holes.Add(ring);
            op.holePoints.Add(ringPts);
        }

        foreach (Outline o in outlines)
            if (o != null && !o.island && o.holes.Count > 0) o.tris = TriangulateWithHoles(o.poly, o.holes, out o.flat);
    }

    /// <summary>Whether <paramref name="inner"/> lies wholly inside <paramref name="outer"/> (seen along outer's
    /// normal): every point inside and no edges crossing.</summary>
    private static bool Contains(Outline outer, Outline inner)
    {
        var q = new Vector2[inner.points.Length];
        for (int i = 0; i < q.Length; i++)
        {
            q[i] = outer.To2(inner.points[i]);
            if (!InPolygon(q[i], outer.poly)) return false;
        }
        Vector2[] p = outer.poly;
        for (int i = 0; i < q.Length; i++)
        for (int j = 0; j < p.Length; j++)
            if (SegmentsCross(q[i], q[(i + 1) % q.Length], p[j], p[(j + 1) % p.Length])) return false;
        return true;
    }

    private static bool InPolygon(Vector2 q, IList<Vector2> p)
    {
        bool c = false;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
            if ((p[i].y > q.y) != (p[j].y > q.y) && q.x < (p[j].x - p[i].x) * (q.y - p[i].y) / (p[j].y - p[i].y) + p[i].x)
                c = !c;
        return c;
    }

    /// <summary>
    /// Ear clipping of a counter-clockwise outline with clockwise holes. Each hole is joined to the outline by a bridge
    /// (two coincident edges) from its rightmost point to the nearest point it can see, which turns it into one simple
    /// polygon. <paramref name="flat"/> is the outline's points then every hole's; the triangles index it.
    /// </summary>
    public static int[] TriangulateWithHoles(Vector2[] outer, List<Vector2[]> holes, out Vector2[] flat)
    {
        var all = new List<Vector2>(outer);
        var starts = new List<int>();
        foreach (Vector2[] h in holes) { starts.Add(all.Count); all.AddRange(h); }
        flat = all.ToArray();
        Vector2[] f = flat;

        var ring = new List<int>(all.Count + holes.Count * 2);
        for (int i = 0; i < outer.Length; i++) ring.Add(i);

        // Rightmost holes first, so a later hole can bridge onto one already joined.
        var order = new List<int>();
        for (int h = 0; h < holes.Count; h++) order.Add(h);
        order.Sort((a, b) => MaxX(holes[b]).CompareTo(MaxX(holes[a])));
        var pending = new HashSet<int>(order);

        foreach (int h in order)
        {
            pending.Remove(h);
            Vector2[] hole = holes[h];
            int m = 0;
            for (int i = 1; i < hole.Length; i++) if (hole[i].x > hole[m].x) m = i;
            Vector2 mp = hole[m];

            // Nearest ring vertex the bridge can reach without crossing an edge of the ring or of any hole.
            int bestPos = -1; float bestD = float.MaxValue;
            for (int k = 0; k < ring.Count; k++)
            {
                Vector2 v = f[ring[k]];
                float d = (v - mp).sqrMagnitude;
                if (d >= bestD) continue;
                // A point joined by an earlier bridge is on the ring more than once; the bridge has to go in at the
                // occurrence whose corner it leaves into the polygon, or the ring folds over itself.
                if (!InCorner(f[ring[(k + ring.Count - 1) % ring.Count]], v, f[ring[(k + 1) % ring.Count]], mp - v)) continue;
                if (BridgeBlocked(mp, v, f, ring, holes, h, pending)) continue;
                bestD = d; bestPos = k;
            }
            if (bestPos < 0) continue; // can't join it: leave that hole out rather than make bad triangles

            var splice = new List<int>(hole.Length + 2);
            for (int i = 0; i <= hole.Length; i++) splice.Add(starts[h] + (m + i) % hole.Length);
            splice.Add(ring[bestPos]);
            ring.InsertRange(bestPos + 1, splice);
        }
        return EarClip(f, ring);
    }

    /// <summary>Whether direction <paramref name="d"/> from ring vertex <paramref name="v"/> (between
    /// <paramref name="prev"/> and <paramref name="next"/>, counter-clockwise) points into the polygon.</summary>
    private static bool InCorner(Vector2 prev, Vector2 v, Vector2 next, Vector2 d)
    {
        Vector2 toNext = next - v, toPrev = prev - v;
        // The inside runs counter-clockwise from toNext round to toPrev.
        if (Cross(toNext, toPrev) > 0) return Cross(toNext, d) > 0 && Cross(d, toPrev) > 0; // convex corner
        return !(Cross(toPrev, d) >= 0 && Cross(d, toNext) >= 0);                          // reflex corner
    }

    private static float MaxX(Vector2[] p)
    {
        float x = float.MinValue;
        foreach (Vector2 q in p) x = Mathf.Max(x, q.x);
        return x;
    }

    private static bool BridgeBlocked(Vector2 a, Vector2 b, Vector2[] f, List<int> ring, List<Vector2[]> holes, int self,
        HashSet<int> pending)
    {
        for (int k = 0; k < ring.Count; k++)
        {
            Vector2 p = f[ring[k]], q = f[ring[(k + 1) % ring.Count]];
            if (p == b || q == b) continue;
            if (SegmentsCross(a, b, p, q)) return true;
        }
        foreach (int h in pending) if (RingCrosses(a, b, holes[h])) return true;
        return RingCrosses(a, b, holes[self]);
    }

    private static bool RingCrosses(Vector2 a, Vector2 b, Vector2[] r)
    {
        for (int i = 0; i < r.Length; i++)
        {
            Vector2 p = r[i], q = r[(i + 1) % r.Length];
            if (p == a || q == a) continue;
            if (SegmentsCross(a, b, p, q)) return true;
        }
        return false;
    }

    /// <summary>Ear clipping over <paramref name="ring"/> (indices into <paramref name="p"/>, counter-clockwise, points
    /// may repeat where bridges join holes).</summary>
    private static int[] EarClip(Vector2[] p, List<int> ring)
    {
        var idx = new List<int>(ring);
        var tris = new List<int>((idx.Count - 2) * 3);
        int guard = idx.Count * idx.Count + 10;
        while (idx.Count > 3 && guard-- > 0)
        {
            bool clipped = false;
            for (int k = 0; k < idx.Count; k++)
            {
                int a = idx[(k + idx.Count - 1) % idx.Count], b = idx[k], c = idx[(k + 1) % idx.Count];
                Vector2 pa = p[a], pb = p[b], pc = p[c];
                if (Cross(pb - pa, pc - pb) <= 1e-7f) continue;
                bool empty = true;
                for (int m = 0; m < idx.Count && empty; m++)
                {
                    Vector2 q = p[idx[m]];
                    if (q == pa || q == pb || q == pc) continue;
                    if (InTriangle(q, pa, pb, pc)) empty = false;
                }
                if (!empty) continue;
                tris.Add(a); tris.Add(b); tris.Add(c);
                idx.RemoveAt(k);
                clipped = true;
                break;
            }
            if (clipped) continue;
            int s = -1;
            for (int k = 0; k < idx.Count && s < 0; k++)
            {
                int a = idx[(k + idx.Count - 1) % idx.Count], b = idx[k], c = idx[(k + 1) % idx.Count];
                if (Mathf.Abs(Cross(p[b] - p[a], p[c] - p[b])) <= 1e-7f) s = k;
            }
            if (s >= 0) { idx.RemoveAt(s); continue; }
            int a0 = idx[idx.Count - 1], b0 = idx[0], c0 = idx[1];
            tris.Add(a0); tris.Add(b0); tris.Add(c0);
            idx.RemoveAt(0);
        }
        if (idx.Count == 3) { tris.Add(idx[0]); tris.Add(idx[1]); tris.Add(idx[2]); }
        return tris.ToArray();
    }

    public static float SignedArea(IList<Vector2> p)
    {
        float a = 0;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) a += p[j].x * p[i].y - p[i].x * p[j].y;
        return a * 0.5f;
    }

    public static bool SelfIntersects(IList<Vector2> p)
    {
        int n = p.Count;
        for (int i = 0; i < n; i++)
        for (int j = i + 1; j < n; j++)
        {
            if (j == i + 1 || (i == 0 && j == n - 1)) continue;
            if (SegmentsCross(p[i], p[(i + 1) % n], p[j], p[(j + 1) % n])) return true;
        }
        return false;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

    private static bool SegmentsCross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        float d1 = Cross(b - a, c - a), d2 = Cross(b - a, d - a), d3 = Cross(d - c, a - c), d4 = Cross(d - c, b - c);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    /// <summary>Ear clipping of a counter-clockwise simple polygon; triangles are index triples into it, CCW.</summary>
    public static int[] Triangulate(IList<Vector2> p)
    {
        var idx = new List<int>(p.Count);
        for (int i = 0; i < p.Count; i++) idx.Add(i);
        var tris = new List<int>((p.Count - 2) * 3);
        int guard = p.Count * p.Count + 10;
        while (idx.Count > 3 && guard-- > 0)
        {
            bool clipped = false;
            for (int k = 0; k < idx.Count; k++)
            {
                int a = idx[(k + idx.Count - 1) % idx.Count], b = idx[k], c = idx[(k + 1) % idx.Count];
                if (Cross(p[b] - p[a], p[c] - p[b]) <= 1e-7f) continue; // reflex or straight
                bool empty = true;
                for (int m = 0; m < idx.Count && empty; m++)
                {
                    int q = idx[m];
                    if (q == a || q == b || q == c) continue;
                    if (InTriangle(p[q], p[a], p[b], p[c])) empty = false;
                }
                if (!empty) continue;
                tris.Add(a); tris.Add(b); tris.Add(c);
                idx.RemoveAt(k);
                clipped = true;
                break;
            }
            if (clipped) continue;
            // No ear (straight runs or a crossing outline): drop a straight vertex, else force one.
            int s = -1;
            for (int k = 0; k < idx.Count && s < 0; k++)
            {
                int a = idx[(k + idx.Count - 1) % idx.Count], b = idx[k], c = idx[(k + 1) % idx.Count];
                if (Mathf.Abs(Cross(p[b] - p[a], p[c] - p[b])) <= 1e-7f) s = k;
            }
            if (s >= 0) { idx.RemoveAt(s); continue; }
            int a0 = idx[idx.Count - 1], b0 = idx[0], c0 = idx[1];
            tris.Add(a0); tris.Add(b0); tris.Add(c0);
            idx.RemoveAt(0);
        }
        if (idx.Count == 3) { tris.Add(idx[0]); tris.Add(idx[1]); tris.Add(idx[2]); }
        return tris.ToArray();
    }

    private static bool InTriangle(Vector2 q, Vector2 a, Vector2 b, Vector2 c) =>
        Cross(b - a, q - a) >= -1e-7f && Cross(c - b, q - b) >= -1e-7f && Cross(a - c, q - c) >= -1e-7f;

    // ------------------------------------------------------------------ cutting

    internal struct V
    {
        public Vector3 p;  // world
        public Vector3 w;  // barycentric weights over the source triangle
    }

    private struct Plane2
    {
        public Outline o;
        public Vector2 n; public float c; // inside: dot(n, q) - c >= 0
        public int kind;                  // 0 side, 1 above floor, 2 below top (c)
        public float D(Vector3 p)
        {
            switch (kind)
            {
                case 1: return o.H(p) - o.floor;
                case 2: return c - o.H(p);
                default: return Vector2.Dot(n, o.To2(p)) - c;
            }
        }
    }

    private sealed class Piece
    {
        public Plane2[] planes;
        public Vector2 min, max;
        public Vector3 wmin, wmax; // world bounds of the piece's prism, top to floor
        public Outline o;
    }

    /// <summary>How far past a piece's world X/Z bounds a triangle can still touch it (float slack).</summary>
    private const float k_Reach = 0.05f;

    /// <summary>
    /// The pieces over a grid in world X/Z (a <see cref="TriGrid"/> of each piece's top triangle, widened to its prism's
    /// bounds), so each surface triangle only tests the few pieces near it instead of every piece of every pit.
    /// </summary>
    private sealed class PieceIndex
    {
        private List<Piece> m_Pieces;
        private TriGrid m_Grid;
        private readonly List<int> m_Hits = new List<int>();

        public static PieceIndex Of(List<Piece> pieces)
        {
            // Each piece as a flat triangle spanning its prism's X/Z bounds (a degenerate triangle still fills the
            // grid cells of its bounds, which is all the index needs).
            var tris = new Vector3[pieces.Count * 3];
            for (int i = 0; i < pieces.Count; i++)
            {
                Piece pc = pieces[i];
                tris[i * 3] = new Vector3(pc.wmin.x, 0, pc.wmin.z);
                tris[i * 3 + 1] = new Vector3(pc.wmax.x, 0, pc.wmin.z);
                tris[i * 3 + 2] = new Vector3(pc.wmax.x, 0, pc.wmax.z);
            }
            return new PieceIndex { m_Pieces = pieces, m_Grid = new TriGrid(tris) };
        }

        public void Near(float minX, float minZ, float maxX, float maxZ, List<Piece> result)
        {
            m_Hits.Clear();
            m_Grid.Query(minX - k_Reach, minZ - k_Reach, maxX + k_Reach, maxZ + k_Reach, m_Hits);
            m_Hits.Sort();
            foreach (int i in m_Hits) result.Add(m_Pieces[i]);
        }
    }

    private static List<Piece> Pieces(IList<Outline> pits)
    {
        var pieces = new List<Piece>();
        foreach (Outline o in pits)
        {
            if (o == null) continue;
            for (int t = 0; t < o.tris.Length; t += 3)
            {
                var pc = new Piece { o = o, planes = new Plane2[5] };
                Vector2 a = o.flat[o.tris[t]], b = o.flat[o.tris[t + 1]], c = o.flat[o.tris[t + 2]];
                Vector2[] corners = { a, b, c };
                for (int e = 0; e < 3; e++)
                {
                    Vector2 p0 = corners[e], p1 = corners[(e + 1) % 3];
                    Vector2 dir = (p1 - p0).normalized;
                    var inward = new Vector2(-dir.y, dir.x); // CCW: interior on the left
                    pc.planes[e] = new Plane2 { o = o, n = inward, c = Vector2.Dot(inward, p0), kind = 0 };
                }
                pc.planes[3] = new Plane2 { o = o, kind = 1 };
                pc.planes[4] = new Plane2 { o = o, kind = 2, c = o.top };
                pc.min = Vector2.Min(a, Vector2.Min(b, c));
                pc.max = Vector2.Max(a, Vector2.Max(b, c));
                pc.wmin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                pc.wmax = -pc.wmin;
                foreach (Vector2 q in corners)
                {
                    Vector3 lo = o.To3(q, o.floor), hi = o.To3(q, o.top);
                    pc.wmin = Vector3.Min(pc.wmin, Vector3.Min(lo, hi));
                    pc.wmax = Vector3.Max(pc.wmax, Vector3.Max(lo, hi));
                }
                pieces.Add(pc);
            }
        }
        return pieces;
    }

    /// <summary>
    /// A surface mesh read once for cutting: its vertex data, its triangles in world space and a <see cref="TriGrid"/>
    /// over them, so a cut only clips the triangles near a pit instead of every triangle of the road. It is a snapshot:
    /// cutting into the same mesh it was read from is fine, and re-cutting always starts from the uncut data.
    /// </summary>
    public sealed class CutSource
    {
        public readonly Mesh mesh;
        public readonly Matrix4x4 toWorld;
        public readonly int vertexCount;
        internal readonly Vector3[] pos, world, nrm;
        internal readonly Vector4[] tan;
        internal readonly Vector2[] uv0, uv1;
        internal readonly Color[] col;
        internal readonly int[][] subTris;
        internal readonly int[] subStart; // first global triangle of each submesh
        internal readonly bool hasN, hasT, hasUV0, hasUV1, hasC;
        public readonly TriGrid grid;
        internal readonly bool[] candidate;
        // Reused output buffers (a cut runs every frame while a point is dragged).
        internal readonly List<Vector3> outPos = new List<Vector3>(), outN = new List<Vector3>();
        internal readonly List<Vector4> outT = new List<Vector4>();
        internal readonly List<Vector2> outUV0 = new List<Vector2>(), outUV1 = new List<Vector2>();
        internal readonly List<Color> outC = new List<Color>();
        internal readonly List<int> query = new List<int>();
        // The last cut, for incremental re-cuts: per source triangle its fragments (null = kept whole, empty = removed),
        // and the pit rings it was cut with, by key, with their world X/Z bounds.
        internal List<List<V>>[] cache;
        internal Dictionary<long, Rect> rings;

        public CutSource(Mesh source, Matrix4x4 toWorld)
        {
            mesh = source;
            this.toWorld = toWorld;
            pos = source.vertices;
            vertexCount = pos.Length;
            nrm = source.normals;
            tan = source.tangents;
            var l = new List<Vector2>();
            source.GetUVs(0, l); uv0 = l.ToArray();
            source.GetUVs(1, l); uv1 = l.ToArray();
            col = source.colors;
            hasN = nrm.Length == pos.Length; hasT = tan.Length == pos.Length; hasUV0 = uv0.Length == pos.Length;
            hasUV1 = uv1.Length == pos.Length; hasC = col.Length == pos.Length;

            world = new Vector3[pos.Length];
            for (int i = 0; i < pos.Length; i++) world[i] = toWorld.MultiplyPoint3x4(pos[i]);

            subTris = new int[source.subMeshCount][];
            subStart = new int[source.subMeshCount];
            int total = 0;
            for (int s = 0; s < subTris.Length; s++)
            {
                subTris[s] = source.GetTriangles(s);
                subStart[s] = total;
                total += subTris[s].Length / 3;
            }
            var flat = new Vector3[total * 3];
            int k = 0;
            foreach (int[] tri in subTris)
                foreach (int i in tri) flat[k++] = world[i];
            grid = new TriGrid(flat);
            candidate = new bool[total];
        }

        /// <summary>Still describes <paramref name="m"/> placed at <paramref name="w"/>?</summary>
        public bool Matches(Mesh m, Matrix4x4 w) => m == mesh && m != null && m.vertexCount == vertexCount && w == toWorld;
    }

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="into"/> minus everything inside the pits' prisms.
    /// <paramref name="toWorld"/> is the mesh's renderer transform. Normals, tangents, UVs and colours are interpolated
    /// over each cut triangle; untouched triangles keep their vertices. Returns how many source triangles were cut.
    /// </summary>
    public static int Cut(Mesh source, Matrix4x4 toWorld, IList<Outline> pits, Mesh into) =>
        Cut(new CutSource(source, toWorld), pits, into);

    /// <inheritdoc cref="Cut(Mesh, Matrix4x4, IList{Outline}, Mesh)"/>
    /// <remarks><paramref name="incremental"/>: re-cut only the triangles near rings (pit outlines and island holes)
    /// that changed since this source's last cut and reuse the rest, for live previews while a pit is dragged. The
    /// result covers the same area but can be split into different fragments than a fresh cut, so full builds (the
    /// saved assets) cut fresh.</remarks>
    public static int Cut(CutSource src, IList<Outline> pits, Mesh into, bool incremental = false) =>
        Process(src, pits, into, null, incremental);

    /// <summary>
    /// Copies <paramref name="src"/> into <paramref name="into"/> with whatever lies inside a pit's prism and below the
    /// surface around it moved to one extra, last submesh (for the pit material), with UV0.x running 0 at the surface to
    /// 1 at the pit's floor like the pit's own walls. For things standing on the ground the pit runs under (building
    /// foundations): they stay whole, the buried part just takes the pit's look. <paramref name="surfaceAt"/> gives the
    /// surface height (along the pit normal) under a world point, NaN where there is none. Returns triangles covered.
    /// </summary>
    public static int Cover(CutSource src, IList<Outline> pits, System.Func<Vector3, float> surfaceAt, Mesh into) =>
        Process(src, pits, into, surfaceAt, false);

    /// <summary>A key and world X/Z bounds for each ring that shapes the cut: every cutting pit's outline and its
    /// islands' holes, keyed by their prism's corners, so any change to a ring's points, depth or rise changes its key.</summary>
    private static Dictionary<long, Rect> Rings(IList<Outline> pits)
    {
        var rings = new Dictionary<long, Rect>();
        void Add(Outline o, Vector2[] ring, long salt)
        {
            unchecked
            {
                long h = salt * 1000003L + 17;
                Vector2 mn = new Vector2(float.MaxValue, float.MaxValue), mx = -mn;
                foreach (Vector2 q in ring)
                {
                    for (int e = 0; e < 2; e++)
                    {
                        Vector3 w = o.To3(q, e == 0 ? o.floor : o.top);
                        h = h * 31 + Mathf.RoundToInt(w.x * 1e4f);
                        h = h * 31 + Mathf.RoundToInt(w.y * 1e4f);
                        h = h * 31 + Mathf.RoundToInt(w.z * 1e4f);
                        mn = Vector2.Min(mn, new Vector2(w.x, w.z));
                        mx = Vector2.Max(mx, new Vector2(w.x, w.z));
                    }
                }
                rings[h] = Rect.MinMaxRect(mn.x - k_Reach, mn.y - k_Reach, mx.x + k_Reach, mx.y + k_Reach);
            }
        }
        foreach (Outline o in pits)
        {
            if (o == null || o.island || o.tris == null || o.tris.Length == 0) continue;
            Add(o, o.poly, 1);
            foreach (Vector2[] hole in o.holes) Add(o, hole, 2);
            // Reusing a triangle's last cut assumes the pit removes the same region away from the rings that changed.
            // That holds while the triangulation exactly fills outline minus islands; when it doesn't (islands that
            // overlap each other, so their holes overlap), any of it can change, so the whole pit counts as changed,
            // this cut and the next.
            double tri = 0, want = Mathf.Abs(SignedArea(o.poly));
            foreach (Vector2[] hole in o.holes) want -= Mathf.Abs(SignedArea(hole));
            for (int t = 0; t < o.tris.Length; t += 3)
            {
                Vector2 a = o.flat[o.tris[t]], b = o.flat[o.tris[t + 1]], c = o.flat[o.tris[t + 2]];
                tri += Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x)) * 0.5;
            }
            if (System.Math.Abs(tri - want) > 1e-3 * System.Math.Max(1.0, want))
            {
                long salt = 3;
                unchecked
                {
                    foreach (int i in o.tris)
                        salt = salt * 31 + Mathf.RoundToInt(o.flat[i].x * 1e4f) * 7919L + Mathf.RoundToInt(o.flat[i].y * 1e4f);
                }
                Add(o, o.poly, salt);
            }
        }
        return rings;
    }

    private static int Process(CutSource src, IList<Outline> pits, Mesh into, System.Func<Vector3, float> surfaceAt,
                               bool incremental)
    {
        bool cover = surfaceAt != null;
        Vector3[] world = src.world, nrm = src.nrm;
        Vector4[] tan = src.tan;
        Vector2[] uv0 = src.uv0, uv1 = src.uv1;
        Color[] col = src.col;
        bool hasN = src.hasN, hasT = src.hasT, hasUV0 = src.hasUV0, hasUV1 = src.hasUV1, hasC = src.hasC;
        Matrix4x4 toLocal = src.toWorld.inverse;

        List<Vector3> outPos = src.outPos, outN = src.outN;
        List<Vector4> outT = src.outT;
        List<Vector2> outUV0 = src.outUV0, outUV1 = src.outUV1;
        List<Color> outC = src.outC;
        outPos.Clear(); outPos.AddRange(src.pos);
        outN.Clear(); if (hasN) outN.AddRange(nrm);
        outT.Clear(); if (hasT) outT.AddRange(tan);
        outUV0.Clear();
        if (hasUV0) outUV0.AddRange(uv0);
        else if (cover) { hasUV0 = true; for (int i = 0; i < src.pos.Length; i++) outUV0.Add(Vector2.zero); }
        outUV1.Clear(); if (hasUV1) outUV1.AddRange(uv1);
        outC.Clear(); if (hasC) outC.AddRange(col);

        // Only triangles near one of the pits' convex pieces can be cut; the rest are copied as they are. Going by the
        // pieces, not each pit's whole bounds, matters for long diagonal pits and pits with islands, whose bounds hold
        // far more surface than the pit does.
        List<Piece> pieces = Pieces(pits);
        PieceIndex index = PieceIndex.Of(pieces);
        bool[] candidate = src.candidate;
        System.Array.Clear(candidate, 0, candidate.Length);
        foreach (Piece pc in pieces)
        {
            src.query.Clear();
            src.grid.Query(pc.wmin.x - k_Reach, pc.wmin.z - k_Reach, pc.wmax.x + k_Reach, pc.wmax.z + k_Reach, src.query);
            foreach (int g in src.query) candidate[g] = true;
        }
        var near = new List<Piece>();
        int cutCount = 0;

        // Incremental: only triangles touching a ring that was added, removed or changed since the last cut are cut
        // again; the region a pit removes elsewhere is the same, so those triangles reuse their last fragments.
        Dictionary<long, Rect> rings = cover ? null : Rings(pits);
        List<List<V>>[] cache = null;
        List<Rect> dirty = null;
        if (!cover)
        {
            if (src.cache == null || src.cache.Length != candidate.Length)
            {
                src.cache = new List<List<V>>[candidate.Length];
                src.rings = null;
            }
            cache = src.cache;
            if (incremental && src.rings != null)
            {
                dirty = new List<Rect>();
                foreach (var kv in rings) if (!src.rings.ContainsKey(kv.Key)) dirty.Add(kv.Value);
                foreach (var kv in src.rings) if (!rings.ContainsKey(kv.Key)) dirty.Add(kv.Value);
            }
        }
        var subs = new List<int>[src.subTris.Length + (cover ? 1 : 0)];
        List<int> covered = cover ? subs[subs.Length - 1] = new List<int>() : null;
        var frags = new List<List<V>>();
        var next = new List<List<V>>();
        var taken = cover ? new List<(List<V> f, Outline o, float top)>() : null;
        var takenNow = new List<List<V>>();

        // One kept fragment of source triangle (i0, i1, i2): corners it shares with the triangle reuse its vertices.
        void Emit(List<V> f, int i0, int i1, int i2, List<int> outTri)
        {
            var ids = new int[f.Count];
            for (int k = 0; k < f.Count; k++)
            {
                Vector3 w = f[k].w;
                if (w.x > 1 - k_Eps) { ids[k] = i0; continue; }
                if (w.y > 1 - k_Eps) { ids[k] = i1; continue; }
                if (w.z > 1 - k_Eps) { ids[k] = i2; continue; }
                ids[k] = outPos.Count;
                outPos.Add(toLocal.MultiplyPoint3x4(f[k].p));
                if (hasN) outN.Add((nrm[i0] * w.x + nrm[i1] * w.y + nrm[i2] * w.z).normalized);
                if (hasT)
                {
                    Vector4 tv = tan[i0] * w.x + tan[i1] * w.y + tan[i2] * w.z;
                    Vector3 t3 = new Vector3(tv.x, tv.y, tv.z).normalized;
                    outT.Add(new Vector4(t3.x, t3.y, t3.z, tan[i0].w));
                }
                if (hasUV0) outUV0.Add(src.hasUV0 ? uv0[i0] * w.x + uv0[i1] * w.y + uv0[i2] * w.z : Vector2.zero);
                if (hasUV1) outUV1.Add(uv1[i0] * w.x + uv1[i1] * w.y + uv1[i2] * w.z);
                if (hasC) outC.Add(col[i0] * w.x + col[i1] * w.y + col[i2] * w.z);
            }
            // Fragments keep the source triangle's winding, so a fan keeps its facing.
            for (int k = 1; k + 1 < ids.Length; k++)
            {
                outTri.Add(ids[0]); outTri.Add(ids[k]); outTri.Add(ids[k + 1]);
            }
        }

        for (int s = 0; s < src.subTris.Length; s++)
        {
            int[] tri = src.subTris[s];
            var outTri = new List<int>(tri.Length + 64);
            subs[s] = outTri;
            int g0 = src.subStart[s];
            for (int t = 0; t < tri.Length; t += 3)
            {
                int i0 = tri[t], i1 = tri[t + 1], i2 = tri[t + 2];
                int gi = g0 + t / 3;
                Vector3 a = world[i0], b = world[i1], c = world[i2];
                if (dirty != null && !Touches(dirty, a, b, c))
                {
                    List<List<V>> was = cache[gi];
                    if (was == null) { outTri.Add(i0); outTri.Add(i1); outTri.Add(i2); continue; }
                    cutCount++;
                    foreach (List<V> f in was) Emit(f, i0, i1, i2, outTri);
                    continue;
                }
                if (cache != null) cache[gi] = null;
                if (!candidate[gi]) { outTri.Add(i0); outTri.Add(i1); outTri.Add(i2); continue; }
                // The pieces this triangle overlaps, in piece order (the order the cut subtracts them in).
                near.Clear();
                index.Near(Mathf.Min(a.x, Mathf.Min(b.x, c.x)), Mathf.Min(a.z, Mathf.Min(b.z, c.z)),
                           Mathf.Max(a.x, Mathf.Max(b.x, c.x)), Mathf.Max(a.z, Mathf.Max(b.z, c.z)), near);
                for (int k = near.Count - 1; k >= 0; k--)
                    if (!Overlaps(near[k], a, b, c)) near.RemoveAt(k);
                if (near.Count == 0) { outTri.Add(i0); outTri.Add(i1); outTri.Add(i2); continue; }

                float top = float.NaN;
                if (cover)
                {
                    top = surfaceAt((a + b + c) / 3f);
                    if (float.IsNaN(top)) { outTri.Add(i0); outTri.Add(i1); outTri.Add(i2); continue; }
                    taken.Clear();
                }
                frags.Clear();
                frags.Add(new List<V>
                {
                    new V { p = a, w = new Vector3(1, 0, 0) },
                    new V { p = b, w = new Vector3(0, 1, 0) },
                    new V { p = c, w = new Vector3(0, 0, 1) },
                });
                bool changed = false;
                foreach (Piece pc in near)
                {
                    if (cover) pc.planes[4].c = Mathf.Min(top, pc.o.top);
                    next.Clear();
                    takenNow.Clear();
                    foreach (List<V> f in frags)
                    {
                        if (Subtract(f, pc, next, cover ? takenNow : null)) changed = true;
                    }
                    if (cover) foreach (List<V> f in takenNow) taken.Add((f, pc.o, pc.planes[4].c));
                    if (cover) pc.planes[4].c = pc.o.top;
                    (frags, next) = (next, frags);
                    if (frags.Count == 0) break;
                }
                if (!changed) { outTri.Add(i0); outTri.Add(i1); outTri.Add(i2); continue; }
                cutCount++;
                if (cache != null) cache[gi] = new List<List<V>>(frags);
                foreach (List<V> f in frags) Emit(f, i0, i1, i2, outTri);
                if (!cover) continue;
                // The buried part: always new vertices, since its UVs are the pit's.
                foreach ((List<V> f, Outline o, float h) in taken)
                {
                    int first = outPos.Count;
                    float span = Mathf.Max(h - o.floor, 1e-3f);
                    foreach (V v in f)
                    {
                        Vector3 w = v.w;
                        outPos.Add(toLocal.MultiplyPoint3x4(v.p));
                        if (hasN) outN.Add((nrm[i0] * w.x + nrm[i1] * w.y + nrm[i2] * w.z).normalized);
                        if (hasT) outT.Add(tan[i0]);
                        outUV0.Add(new Vector2(Mathf.Clamp01((h - o.H(v.p)) / span), 0f));
                        if (hasUV1) outUV1.Add(uv1[i0] * w.x + uv1[i1] * w.y + uv1[i2] * w.z);
                        if (hasC) outC.Add(col[i0] * w.x + col[i1] * w.y + col[i2] * w.z);
                    }
                    for (int k = 1; k + 1 < f.Count; k++)
                    {
                        covered.Add(first); covered.Add(first + k); covered.Add(first + k + 1);
                    }
                }
            }
        }

        if (!cover) src.rings = rings;

        into.Clear();
        into.indexFormat = outPos.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        into.SetVertices(outPos);
        if (hasN) into.SetNormals(outN);
        if (hasT) into.SetTangents(outT);
        if (hasUV0) into.SetUVs(0, outUV0);
        if (hasUV1) into.SetUVs(1, outUV1);
        if (hasC) into.SetColors(outC);
        into.subMeshCount = subs.Length;
        for (int s = 0; s < subs.Length; s++) into.SetTriangles(subs[s], s, false);
        into.RecalculateBounds();
        return cutCount;
    }

    private static bool Touches(List<Rect> rects, Vector3 a, Vector3 b, Vector3 c)
    {
        float x0 = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), x1 = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
        float z0 = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), z1 = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
        foreach (Rect r in rects)
            if (x1 >= r.xMin && x0 <= r.xMax && z1 >= r.yMin && z0 <= r.yMax) return true;
        return false;
    }

    private static bool Overlaps(Piece pc, Vector3 a, Vector3 b, Vector3 c)
    {
        Outline o = pc.o;
        float ha = o.H(a), hb = o.H(b), hc = o.H(c);
        if (Mathf.Max(ha, Mathf.Max(hb, hc)) < o.floor || Mathf.Min(ha, Mathf.Min(hb, hc)) > o.top) return false;
        Vector2 qa = o.To2(a), qb = o.To2(b), qc = o.To2(c);
        Vector2 mn = Vector2.Min(qa, Vector2.Min(qb, qc)), mx = Vector2.Max(qa, Vector2.Max(qb, qc));
        return mx.x >= pc.min.x - k_Eps && mn.x <= pc.max.x + k_Eps && mx.y >= pc.min.y - k_Eps && mn.y <= pc.max.y + k_Eps;
    }

    /// <summary>Adds <paramref name="f"/> minus the convex piece to <paramref name="output"/>; returns whether it
    /// actually lost anything (a fragment that only grazes the piece is passed through whole).</summary>
    private static bool Subtract(List<V> f, Piece pc, List<List<V>> output, List<List<V>> taken = null)
    {
        var outs = new List<List<V>>();
        List<V> rest = f;
        foreach (Plane2 pl in pc.planes)
        {
            Split(rest, pl, out List<V> inside, out List<V> outside);
            if (outside.Count >= 3 && Area(outside) > k_AreaEps) outs.Add(outside);
            rest = inside;
            if (rest.Count < 3) break;
        }
        if (rest.Count < 3 || Area(rest) <= k_AreaEps)
        {
            output.Add(f);
            return false;
        }
        output.AddRange(outs);
        taken?.Add(rest);
        return true;
    }

    private static void Split(List<V> poly, Plane2 pl, out List<V> inside, out List<V> outside)
    {
        inside = new List<V>(poly.Count + 2);
        outside = new List<V>(poly.Count + 2);
        int n = poly.Count;
        var d = new float[n];
        for (int i = 0; i < n; i++) d[i] = pl.D(poly[i].p);
        for (int i = 0; i < n; i++)
        {
            V a = poly[i], b = poly[(i + 1) % n];
            float da = d[i], db = d[(i + 1) % n];
            if (da >= 0) inside.Add(a);
            if (da <= 0) outside.Add(a);
            if ((da > 0 && db < 0) || (da < 0 && db > 0))
            {
                float t = da / (da - db);
                var m = new V { p = Vector3.Lerp(a.p, b.p, t), w = Vector3.Lerp(a.w, b.w, t) };
                inside.Add(m);
                outside.Add(m);
            }
        }
    }

    private static float Area(List<V> poly)
    {
        Vector3 sum = Vector3.zero;
        for (int k = 1; k + 1 < poly.Count; k++) sum += Vector3.Cross(poly[k].p - poly[0].p, poly[k + 1].p - poly[0].p);
        return sum.magnitude * 0.5f;
    }

    // ------------------------------------------------------------------ walls and floor

    /// <summary>
    /// The pit's inside: a wall down from the surface's cross-section along each outline edge (the highest surface
    /// where several overlap) to the floor, and the floor itself, all facing into the hole. UV0 = (0 at the surface …
    /// 1 at the floor, metres below the surface) for the gradient. <paramref name="surfaceTris"/> are world triangles of
    /// the uncut surfaces; the mesh is written in <paramref name="toLocal"/>'s space.
    /// </summary>
    public static void BuildPit(Outline o, TriGrid surface, Matrix4x4 toLocal, Mesh into)
    {
        var vs = new List<Vector3>();
        var ns = new List<Vector3>();
        var uvs = new List<Vector2>();
        var tris = new List<int>();
        Vector3 nL = toLocal.MultiplyVector(o.normal).normalized;
        var segs = new List<Vector4>(); // (s0, h0, s1, h1)
        var near = new List<int>();
        float depth = 0;
        foreach (Vector3 p in o.points) depth = Mathf.Max(depth, o.H(p) - o.floor);
        foreach (Vector3[] hp in o.holePoints) foreach (Vector3 p in hp) depth = Mathf.Max(depth, o.H(p) - o.floor);

        // The outline runs counter-clockwise and holes clockwise, so "left of the edge" faces into the pit for both.
        Walls(o, o.poly, surface, toLocal, nL, segs, near, vs, ns, uvs, tris);
        foreach (Vector2[] hole in o.holes) Walls(o, hole, surface, toLocal, nL, segs, near, vs, ns, uvs, tris);

        // Floor, facing up into the hole.
        int f0 = vs.Count;
        for (int i = 0; i < o.flat.Length; i++)
        {
            vs.Add(toLocal.MultiplyPoint3x4(o.To3(o.flat[i], o.floor)));
            ns.Add(nL);
            uvs.Add(new Vector2(1, depth));
        }
        for (int t = 0; t < o.tris.Length; t += 3)
            AddTri(vs, tris, f0 + o.tris[t], f0 + o.tris[t + 1], f0 + o.tris[t + 2], nL);

        into.Clear();
        into.indexFormat = vs.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        into.SetVertices(vs);
        into.SetNormals(ns);
        into.SetUVs(0, uvs);
        into.SetTriangles(tris, 0, true);
    }

    /// <summary>A wall down from the surface's cross-section along each edge of <paramref name="ring"/> to the floor.</summary>
    private static void Walls(Outline o, Vector2[] ring, TriGrid surface, Matrix4x4 toLocal, Vector3 nL, List<Vector4> segs,
        List<int> near, List<Vector3> vs, List<Vector3> ns, List<Vector2> uvs, List<int> tris)
    {
        int count = ring.Length;
        Vector3[] surfaceTris = surface.tris;
        for (int e = 0; e < count; e++)
        {
            Vector2 a2 = ring[e], b2 = ring[(e + 1) % count];
            float len = (b2 - a2).magnitude;
            if (len < 1e-4f) continue;
            Vector2 dir = (b2 - a2) / len;
            var inward = new Vector2(-dir.y, dir.x);
            Vector3 inward3 = toLocal.MultiplyVector(o.u * inward.x + o.v * inward.y).normalized;

            segs.Clear();
            Vector2 emin = Vector2.Min(a2, b2), emax = Vector2.Max(a2, b2);
            // Only the surface triangles in the grid cells around this edge's wall can cross it.
            Vector3 c0 = o.To3(a2, o.floor), c1 = o.To3(a2, o.top), c2 = o.To3(b2, o.floor), c3 = o.To3(b2, o.top);
            Vector3 wmin = Vector3.Min(Vector3.Min(c0, c1), Vector3.Min(c2, c3));
            Vector3 wmax = Vector3.Max(Vector3.Max(c0, c1), Vector3.Max(c2, c3));
            near.Clear();
            surface.Query(wmin.x - 1e-3f, wmin.z - 1e-3f, wmax.x + 1e-3f, wmax.z + 1e-3f, near);
            foreach (int ti in near)
            {
                int t = ti * 3;
                Vector3 p0 = surfaceTris[t], p1 = surfaceTris[t + 1], p2 = surfaceTris[t + 2];
                Vector2 q0 = o.To2(p0), q1 = o.To2(p1), q2 = o.To2(p2);
                Vector2 mn = Vector2.Min(q0, Vector2.Min(q1, q2)), mx = Vector2.Max(q0, Vector2.Max(q1, q2));
                if (mx.x < emin.x - 1e-3f || mn.x > emax.x + 1e-3f || mx.y < emin.y - 1e-3f || mn.y > emax.y + 1e-3f) continue;
                if (!Section(o, a2, dir, inward, p0, p1, p2, out Vector2 sa, out Vector2 sb)) continue;
                // sa/sb are (s along the edge, h); clip to the edge and to the prism's height range.
                if (sa.x > sb.x) (sa, sb) = (sb, sa);
                if (sb.x - sa.x < 1e-4f) continue; // vertical (a kerb face): no span along the edge
                if (sb.x < 0 || sa.x > len) continue;
                if (sa.x < 0) sa = Vector2.Lerp(sa, sb, (0 - sa.x) / (sb.x - sa.x));
                if (sb.x > len) sb = Vector2.Lerp(sa, sb, (len - sa.x) / (sb.x - sa.x));
                if (Mathf.Max(sa.y, sb.y) < o.floor || Mathf.Min(sa.y, sb.y) > o.top) continue;
                segs.Add(new Vector4(sa.x, sa.y, sb.x, sb.y));
            }
            if (segs.Count == 0) continue;

            // Upper envelope over s: the topmost surface wins where several overlap.
            var cuts = new List<float> { 0, len };
            foreach (Vector4 sg in segs) { cuts.Add(sg.x); cuts.Add(sg.z); }
            cuts.Sort();
            int runSeg = -1; float runS0 = 0, runS1 = 0;
            for (int k = 0; k + 1 < cuts.Count; k++)
            {
                float x0 = cuts[k], x1 = cuts[k + 1];
                if (x1 - x0 < 1e-4f) continue;
                float m = (x0 + x1) * 0.5f;
                int best = -1; float bestH = float.MinValue;
                for (int g = 0; g < segs.Count; g++)
                {
                    Vector4 sg = segs[g];
                    if (m < sg.x || m > sg.z) continue;
                    float h = Mathf.Lerp(sg.y, sg.w, (m - sg.x) / (sg.z - sg.x));
                    if (h > bestH) { bestH = h; best = g; }
                }
                if (best != runSeg)
                {
                    if (runSeg >= 0) WallQuad(o, a2, dir, segs[runSeg], runS0, runS1, inward3, toLocal, nL, vs, ns, uvs, tris);
                    runSeg = best; runS0 = x0;
                }
                runS1 = x1;
            }
            if (runSeg >= 0) WallQuad(o, a2, dir, segs[runSeg], runS0, runS1, inward3, toLocal, nL, vs, ns, uvs, tris);
        }
    }

    private static void WallQuad(Outline o, Vector2 a2, Vector2 dir, Vector4 sg, float s0, float s1, Vector3 inward,
        Matrix4x4 toLocal, Vector3 nL, List<Vector3> vs, List<Vector3> ns, List<Vector2> uvs, List<int> tris)
    {
        if (s1 - s0 < 1e-4f) return;
        float h0 = Mathf.Min(Mathf.Lerp(sg.y, sg.w, (s0 - sg.x) / (sg.z - sg.x)), o.top);
        float h1 = Mathf.Min(Mathf.Lerp(sg.y, sg.w, (s1 - sg.x) / (sg.z - sg.x)), o.top);
        Vector2 q0 = a2 + dir * s0, q1 = a2 + dir * s1;
        int b = vs.Count;
        vs.Add(toLocal.MultiplyPoint3x4(o.To3(q0, h0)));
        vs.Add(toLocal.MultiplyPoint3x4(o.To3(q1, h1)));
        vs.Add(toLocal.MultiplyPoint3x4(o.To3(q1, o.floor)));
        vs.Add(toLocal.MultiplyPoint3x4(o.To3(q0, o.floor)));
        for (int k = 0; k < 4; k++) ns.Add(inward);
        uvs.Add(new Vector2(0, 0));
        uvs.Add(new Vector2(0, 0));
        uvs.Add(new Vector2(1, h1 - o.floor));
        uvs.Add(new Vector2(1, h0 - o.floor));
        AddTri(vs, tris, b, b + 1, b + 2, inward);
        AddTri(vs, tris, b, b + 2, b + 3, inward);
    }

    private static void AddTri(List<Vector3> vs, List<int> tris, int a, int b, int c, Vector3 facing)
    {
        Vector3 n = Vector3.Cross(vs[b] - vs[a], vs[c] - vs[a]);
        if (Vector3.Dot(n, facing) < 0) (b, c) = (c, b);
        tris.Add(a); tris.Add(b); tris.Add(c);
    }

    /// <summary>Where triangle p0 p1 p2 crosses the edge's vertical plane, as two (s, h) points.</summary>
    private static bool Section(Outline o, Vector2 a2, Vector2 dir, Vector2 inward, Vector3 p0, Vector3 p1, Vector3 p2,
        out Vector2 sa, out Vector2 sb)
    {
        sa = sb = default;
        Vector3[] p = { p0, p1, p2 };
        var d = new float[3];
        for (int i = 0; i < 3; i++) d[i] = Vector2.Dot(inward, o.To2(p[i]) - a2);
        var hits = new List<Vector3>(3);
        for (int i = 0; i < 3; i++)
        {
            int j = (i + 1) % 3;
            if (Mathf.Abs(d[i]) < 1e-6f) { hits.Add(p[i]); continue; }
            if (Mathf.Abs(d[j]) >= 1e-6f && d[i] * d[j] < 0)
                hits.Add(Vector3.Lerp(p[i], p[j], d[i] / (d[i] - d[j])));
        }
        if (hits.Count < 2) return false;
        // With a vertex on the plane there can be a repeat; take the two that are furthest apart.
        Vector3 h0 = hits[0], h1 = hits[1];
        float best = (h1 - h0).sqrMagnitude;
        for (int i = 0; i < hits.Count; i++)
        for (int j = i + 1; j < hits.Count; j++)
        {
            float l = (hits[j] - hits[i]).sqrMagnitude;
            if (l > best) { best = l; h0 = hits[i]; h1 = hits[j]; }
        }
        sa = new Vector2(Vector2.Dot(dir, o.To2(h0) - a2), o.H(h0));
        sb = new Vector2(Vector2.Dot(dir, o.To2(h1) - a2), o.H(h1));
        return true;
    }

    // ------------------------------------------------------------------ kill trigger

    /// <summary>
    /// One closed prism per convex piece of the outline, from just under the floor up to <paramref name="killTop"/>
    /// (a height along the normal): convex MeshColliders can be triggers, and together they fill the hole exactly, even
    /// a concave one. Meshes are written in <paramref name="toLocal"/>'s space and reused from <paramref name="meshes"/>.
    /// </summary>
    public static void BuildKillPrisms(Outline o, float killTop, Matrix4x4 toLocal, List<Mesh> meshes)
    {
        int count = o.tris.Length / 3;
        float bottom = o.floor - 0.5f;
        killTop = Mathf.Max(killTop, o.floor + 0.2f);
        while (meshes.Count < count) meshes.Add(new Mesh { name = "Road Pit Kill" });
        while (meshes.Count > count) meshes.RemoveAt(meshes.Count - 1);
        int[] tris =
        {
            0, 2, 1, 3, 4, 5,            // bottom, top
            0, 1, 4, 0, 4, 3, 1, 2, 5, 1, 5, 4, 2, 0, 3, 2, 3, 5,
        };
        for (int t = 0; t < count; t++)
        {
            var v = new Vector3[6];
            for (int k = 0; k < 3; k++)
            {
                Vector2 q = o.flat[o.tris[t * 3 + k]];
                v[k] = toLocal.MultiplyPoint3x4(o.To3(q, bottom));
                v[k + 3] = toLocal.MultiplyPoint3x4(o.To3(q, killTop));
            }
            Mesh m = meshes[t];
            m.Clear();
            m.vertices = v;
            m.triangles = tris;
            m.RecalculateBounds();
        }
    }

    // ------------------------------------------------------------------ picking

    /// <summary>
    /// World triangles (3 points each) bucketed in a grid over X/Z, so picking, wall sections and cuts look at the few
    /// triangles near a point instead of the whole road network. Build once per surface and reuse.
    /// </summary>
    public sealed class TriGrid
    {
        public readonly Vector3[] tris;
        public int Count => tris.Length / 3;
        private readonly float m_MinX, m_MinZ, m_Cell;
        private readonly int m_NX, m_NZ;
        private readonly int[] m_Start, m_Items;
        private readonly int[] m_Stamp;
        private int m_StampId;

        public TriGrid(Vector3[] tris)
        {
            this.tris = tris;
            int count = tris.Length / 3;
            m_Stamp = new int[count];
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            for (int i = 0; i < count * 3; i++)
            {
                Vector3 p = tris[i];
                if (p.x < minX) minX = p.x; if (p.x > maxX) maxX = p.x;
                if (p.z < minZ) minZ = p.z; if (p.z > maxZ) maxZ = p.z;
            }
            if (count == 0) { minX = minZ = 0; maxX = maxZ = 1; }
            float w = Mathf.Max(maxX - minX, 1e-3f), d = Mathf.Max(maxZ - minZ, 1e-3f);
            // About two triangles per cell, cells no smaller than 0.5 m, at most 512 a side.
            float cell = Mathf.Max(0.5f, Mathf.Sqrt(w * d / Mathf.Max(1, count / 2)));
            int nx = Mathf.Clamp(Mathf.CeilToInt(w / cell), 1, 512), nz = Mathf.Clamp(Mathf.CeilToInt(d / cell), 1, 512);
            cell = Mathf.Max(cell, Mathf.Max(w / nx, d / nz)) * 1.0001f;
            m_MinX = minX; m_MinZ = minZ; m_Cell = cell; m_NX = nx; m_NZ = nz;

            m_Start = new int[nx * nz + 1];
            for (int pass = 0; pass < 2; pass++)
            {
                int[] cursor = pass == 1 ? (int[])m_Start.Clone() : null;
                for (int t = 0; t < count; t++)
                {
                    Vector3 a = tris[t * 3], b = tris[t * 3 + 1], c = tris[t * 3 + 2];
                    int x0 = CX(Mathf.Min(a.x, Mathf.Min(b.x, c.x))), x1 = CX(Mathf.Max(a.x, Mathf.Max(b.x, c.x)));
                    int z0 = CZ(Mathf.Min(a.z, Mathf.Min(b.z, c.z))), z1 = CZ(Mathf.Max(a.z, Mathf.Max(b.z, c.z)));
                    for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++)
                    {
                        if (pass == 0) m_Start[z * nx + x + 1]++;
                        else m_Items[cursor[z * nx + x]++] = t;
                    }
                }
                if (pass == 0)
                {
                    for (int i = 1; i < m_Start.Length; i++) m_Start[i] += m_Start[i - 1];
                    m_Items = new int[m_Start[m_Start.Length - 1]];
                }
            }
        }

        private int CX(float x) => Mathf.Clamp((int)((x - m_MinX) / m_Cell), 0, m_NX - 1);
        private int CZ(float z) => Mathf.Clamp((int)((z - m_MinZ) / m_Cell), 0, m_NZ - 1);

        /// <summary>Adds (once each) the triangles whose cells overlap the X/Z box to <paramref name="result"/>.</summary>
        public void Query(float minX, float minZ, float maxX, float maxZ, List<int> result)
        {
            if (Count == 0 || maxX < m_MinX || maxZ < m_MinZ || minX > m_MinX + m_NX * m_Cell || minZ > m_MinZ + m_NZ * m_Cell)
                return;
            int stamp = NextStamp();
            int x0 = CX(minX), x1 = CX(maxX), z0 = CZ(minZ), z1 = CZ(maxZ);
            for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                int c = z * m_NX + x;
                for (int k = m_Start[c]; k < m_Start[c + 1]; k++)
                {
                    int t = m_Items[k];
                    if (m_Stamp[t] == stamp) continue;
                    m_Stamp[t] = stamp;
                    result.Add(t);
                }
            }
        }

        private int NextStamp()
        {
            if (++m_StampId == int.MaxValue) { System.Array.Clear(m_Stamp, 0, m_Stamp.Length); m_StampId = 1; }
            return m_StampId;
        }

        /// <summary>Nearest hit of <paramref name="ray"/>, both faces; the normal faces up. Walks the cells the ray
        /// crosses (over X/Z) in order and stops once a hit is nearer than the next cell.</summary>
        public bool Raycast(Ray ray, float maxDistance, out Vector3 point, out Vector3 normal)
        {
            point = normal = default;
            if (Count == 0) return false;
            Vector3 o = ray.origin, d = ray.direction;
            float maxX = m_MinX + m_NX * m_Cell, maxZ = m_MinZ + m_NZ * m_Cell;
            float t0 = 0, t1 = maxDistance;
            if (!Slab(o.x, d.x, m_MinX, maxX, ref t0, ref t1) || !Slab(o.z, d.z, m_MinZ, maxZ, ref t0, ref t1)) return false;

            int stamp = NextStamp();
            float best = maxDistance;
            int bestT = -1;
            Vector3 start = o + d * t0;
            int ix = CX(start.x), iz = CZ(start.z);
            bool flat = Mathf.Abs(d.x) < 1e-7f && Mathf.Abs(d.z) < 1e-7f;
            int sx = d.x > 0 ? 1 : -1, sz = d.z > 0 ? 1 : -1;
            float tMaxX = Mathf.Abs(d.x) < 1e-7f ? float.PositiveInfinity
                : ((m_MinX + (ix + (d.x > 0 ? 1 : 0)) * m_Cell) - o.x) / d.x;
            float tMaxZ = Mathf.Abs(d.z) < 1e-7f ? float.PositiveInfinity
                : ((m_MinZ + (iz + (d.z > 0 ? 1 : 0)) * m_Cell) - o.z) / d.z;
            float dX = Mathf.Abs(d.x) < 1e-7f ? float.PositiveInfinity : m_Cell / Mathf.Abs(d.x);
            float dZ = Mathf.Abs(d.z) < 1e-7f ? float.PositiveInfinity : m_Cell / Mathf.Abs(d.z);

            for (int guard = 0; guard < m_NX + m_NZ + 2; guard++)
            {
                int c = iz * m_NX + ix;
                for (int k = m_Start[c]; k < m_Start[c + 1]; k++)
                {
                    int t = m_Items[k];
                    if (m_Stamp[t] == stamp) continue;
                    m_Stamp[t] = stamp;
                    if (RayTri(o, d, tris[t * 3], tris[t * 3 + 1], tris[t * 3 + 2], out float dist) && dist < best)
                    {
                        best = dist;
                        bestT = t;
                    }
                }
                float exit = Mathf.Min(tMaxX, tMaxZ);
                if (flat || best <= exit || exit > t1) break;
                if (tMaxX < tMaxZ) { ix += sx; tMaxX += dX; }
                else { iz += sz; tMaxZ += dZ; }
                if (ix < 0 || iz < 0 || ix >= m_NX || iz >= m_NZ) break;
            }
            if (bestT < 0) return false;
            point = o + d * best;
            normal = Vector3.Cross(tris[bestT * 3 + 1] - tris[bestT * 3], tris[bestT * 3 + 2] - tris[bestT * 3]).normalized;
            if (Vector3.Dot(normal, Vector3.up) < 0) normal = -normal;
            return true;
        }

        private static bool Slab(float o, float d, float min, float max, ref float t0, ref float t1)
        {
            if (Mathf.Abs(d) < 1e-7f) return o >= min && o <= max;
            float a = (min - o) / d, b = (max - o) / d;
            if (a > b) (a, b) = (b, a);
            t0 = Mathf.Max(t0, a);
            t1 = Mathf.Min(t1, b);
            return t0 <= t1;
        }
    }

    private static bool RayTri(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float dist)
    {
        dist = 0;
        Vector3 e1 = b - a, e2 = c - a;
        Vector3 pv = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, pv);
        if (Mathf.Abs(det) < 1e-9f) return false;
        float inv = 1f / det;
        Vector3 tv = o - a;
        float bu = Vector3.Dot(tv, pv) * inv;
        if (bu < 0 || bu > 1) return false;
        Vector3 qv = Vector3.Cross(tv, e1);
        float bv = Vector3.Dot(d, qv) * inv;
        if (bv < 0 || bu + bv > 1) return false;
        dist = Vector3.Dot(e2, qv) * inv;
        return dist >= 0;
    }

    /// <summary>Nearest hit of <paramref name="ray"/> on world triangles (3 per triangle), both faces.</summary>
    public static bool Raycast(Ray ray, List<Vector3> tris, float maxDistance, out Vector3 point, out Vector3 normal)
    {
        point = normal = default;
        float best = maxDistance;
        bool hit = false;
        Vector3 o = ray.origin, d = ray.direction;
        for (int t = 0; t + 2 < tris.Count; t += 3)
        {
            Vector3 a = tris[t], e1 = tris[t + 1] - a, e2 = tris[t + 2] - a;
            Vector3 pv = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, pv);
            if (Mathf.Abs(det) < 1e-9f) continue;
            float inv = 1f / det;
            Vector3 tv = o - a;
            float bu = Vector3.Dot(tv, pv) * inv;
            if (bu < 0 || bu > 1) continue;
            Vector3 qv = Vector3.Cross(tv, e1);
            float bv = Vector3.Dot(d, qv) * inv;
            if (bv < 0 || bu + bv > 1) continue;
            float dist = Vector3.Dot(e2, qv) * inv;
            if (dist < 0 || dist >= best) continue;
            best = dist;
            hit = true;
            point = o + d * dist;
            normal = Vector3.Cross(e1, e2).normalized;
        }
        if (hit && Vector3.Dot(normal, Vector3.up) < 0) normal = -normal;
        return hit;
    }
}
