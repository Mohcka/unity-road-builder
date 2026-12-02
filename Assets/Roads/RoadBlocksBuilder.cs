using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

/// <summary>
/// Builds <see cref="RoadBlocks"/>: ground and greybox buildings around a <see cref="RoadNetwork"/>. Works in world
/// space with +Y up, from the network's frontage (the outer sidewalk edges, paved side on the left).
///
/// <list type="number">
/// <item>The frontage lines are chained end to end into loops. With the paved side on the left, a loop running
/// clockwise seen from above goes round a block; one running counter-clockwise goes round the outside of the network,
/// and that side of it (like any chain that doesn't close) gets strips.</item>
/// <item>A height grid: points by the road edges take the road's height there; the rest are relaxed towards the
/// average of their neighbours (a harmonic fill), so the ground eases from a raised road down to a level one. Each grid
/// point also knows whether it's in a block, on the paved area or outside.</item>
/// <item>The ground mesh is the grid's points in blocks, in strips and in a band under the sidewalks, so its edge is
/// always tucked under the kerb.</item>
/// <item>Buildings: lots walked along each loop on its unpaved side, each facing its road, then (optionally) a grid of
/// lots through the middle of big blocks. A lot is kept if it crosses no frontage, overlaps no other lot or foreign
/// collider and isn't on a slope steeper than allowed. Buildings stand upright, from below the lowest ground under them
/// to their height above the highest.</item>
/// </list>
/// </summary>
public static class RoadBlocksBuilder
{
    public struct Result
    {
        public int blocks, strips, buildings, groundTriangles;
        public float milliseconds;
        /// <summary>Milliseconds per stage, for finding what's slow.</summary>
        public string stages;
        /// <summary>The buildings placed, in world space; empty if buildings are off.</summary>
        public IReadOnlyList<Lot> lots;
    }

    private sealed class Loop
    {
        public readonly List<Vector3> points = new();
        public bool closed;
        public float area; // signed, on XZ: positive is counter-clockwise seen from above
        public bool IsBlock => closed && area < 0f;
    }

    /// <summary>
    /// A building's footprint on world XZ. <see cref="into"/> = (along.y, -along.x) points back from the road, so the
    /// front faces -into. <see cref="ground"/> is the highest ground under it; it stands from <see cref="bottom"/>
    /// (lowest ground less the foundation) to <see cref="top"/> (ground plus its storeys).
    /// </summary>
    public struct Lot
    {
        public Vector2 centre, along, into; // unit axes: along the road, back from it
        public float halfWidth, halfDepth, bottom, top, ground;
        public int material;
    }

    public static Result Build(RoadNetwork network, RoadBlockSettings s, int materials, Transform groundSpace, Mesh groundMesh,
                               Transform buildingSpace, Mesh buildingMesh, Func<Vector3, Vector3, Quaternion, bool> blocked)
    {
        var watch = Stopwatch.StartNew();
        RoadProfile profile = network.Profile;

        var lines = new List<List<Vector3>>();
        foreach (List<Vector3> line in network.Frontage)
        {
            var world = new List<Vector3>(line.Count);
            foreach (Vector3 p in line) world.Add(network.transform.TransformPoint(p));
            lines.Add(world);
        }
        List<Loop> loops = Chain(lines, Mathf.Max(1f, profile.sidewalkWidth * 2f));
        var stages = new System.Text.StringBuilder();
        double mark = 0;
        void Stage(string name)
        {
            stages.Append($"{name} {watch.Elapsed.TotalMilliseconds - mark:0}, ");
            mark = watch.Elapsed.TotalMilliseconds;
        }
        Stage("chain");

        var result = new Result { lots = Array.Empty<Lot>() };
        foreach (Loop loop in loops)
            if (loop.IsBlock) result.blocks++;
            else result.strips++;

        if (loops.Count == 0)
        {
            groundMesh.Clear();
            buildingMesh.Clear();
            return result;
        }

        var segments = new Segments(loops);
        Grid grid = HeightGrid(loops, segments, s, profile, Stage);
        result.groundTriangles = s.ground ? WriteGround(grid, groundSpace, groundMesh) : 0;
        if (!s.ground) groundMesh.Clear();
        Stage("ground mesh");

        var lots = new List<Lot>();
        if (s.buildings)
        {
            var placer = new Placer(s, grid, segments, materials, blocked);
            foreach (Loop loop in loops)
                if (loop.IsBlock || s.strips)
                    placer.AlongRoad(loop);
            if (s.fillInteriors)
                foreach (Loop loop in loops)
                    if (loop.IsBlock)
                        placer.Interior(loop);
            lots = placer.lots;
        }
        Stage("lots");
        WriteBuildings(lots, materials, buildingSpace, buildingMesh);
        Stage("building mesh");
        result.stages = stages.ToString();
        result.buildings = lots.Count;
        result.lots = lots;
        result.milliseconds = (float)watch.Elapsed.TotalMilliseconds;
        return result;
    }

    // ------------------------------------------------------------------ chaining

    /// <summary>
    /// Joins frontage lines end to start into loops. Each step takes the unused line whose start is nearest the chain's
    /// end, within <paramref name="tolerance"/> (pieces meet exactly at most joins, but where a road meets a plaza at an
    /// angle their sidewalks overlap a little).
    /// </summary>
    private static List<Loop> Chain(List<List<Vector3>> lines, float tolerance)
    {
        var loops = new List<Loop>();
        var used = new bool[lines.Count];
        float tolerance2 = tolerance * tolerance;
        for (int first = 0; first < lines.Count; first++)
        {
            if (used[first]) continue;
            used[first] = true;
            var loop = new Loop();
            loop.points.AddRange(lines[first]);
            int pieces = 1;

            // Forwards until the chain comes back to its start or runs out.
            while (true)
            {
                Vector2 end = Flat(loop.points[^1]);
                int next = Nearest(lines, used, end, true, tolerance2, out float best);
                float back = (Flat(loop.points[0]) - end).sqrMagnitude;
                if (pieces > 1 && back <= tolerance2 && back <= best)
                {
                    loop.closed = true;
                    break;
                }
                if (next < 0) break;
                used[next] = true;
                pieces++;
                Append(loop.points, lines[next]);
            }

            // An open chain may have started part way along: extend it backwards too.
            while (!loop.closed)
            {
                int previous = Nearest(lines, used, Flat(loop.points[0]), false, tolerance2, out _);
                if (previous < 0) break;
                used[previous] = true;
                var joined = new List<Vector3>(lines[previous]);
                Append(joined, loop.points);
                loop.points.Clear();
                loop.points.AddRange(joined);
            }

            if (loop.closed && (Flat(loop.points[^1]) - Flat(loop.points[0])).sqrMagnitude < 1e-4f)
                loop.points.RemoveAt(loop.points.Count - 1);
            if (loop.points.Count < 2) continue;
            loop.area = loop.closed ? SignedArea(loop.points) : 0f;
            // A sliver (a loop that only goes out and back) has no inside to build in.
            if (loop.closed && Mathf.Abs(loop.area) < 1f) continue;
            loops.Add(loop);
        }
        return loops;
    }

    private static int Nearest(List<List<Vector3>> lines, bool[] used, Vector2 p, bool byStart, float tolerance2, out float best)
    {
        int found = -1;
        best = float.MaxValue;
        for (int i = 0; i < lines.Count; i++)
        {
            if (used[i]) continue;
            List<Vector3> line = lines[i];
            float d = (Flat(byStart ? line[0] : line[^1]) - p).sqrMagnitude;
            if (d > tolerance2 || d >= best) continue;
            best = d;
            found = i;
        }
        return found;
    }

    private static void Append(List<Vector3> to, List<Vector3> line)
    {
        int from = (Flat(line[0]) - Flat(to[^1])).sqrMagnitude < 1e-4f ? 1 : 0;
        for (int i = from; i < line.Count; i++) to.Add(line[i]);
    }

    private static float SignedArea(List<Vector3> points)
    {
        float area = 0f;
        for (int i = 0, n = points.Count; i < n; i++)
        {
            Vector3 a = points[i], b = points[(i + 1) % n];
            area += a.x * b.z - b.x * a.z;
        }
        return area * 0.5f;
    }

    // ------------------------------------------------------------------ frontage segments, bucketed

    private sealed class Segments
    {
        private const float k_Cell = 8f;
        public readonly List<Vector3> a = new(), b = new();
        private readonly Dictionary<long, List<int>> m_Buckets = new();
        private readonly List<int> m_Found = new();
        private int[] m_Stamp;
        private int m_Query;

        public Segments(List<Loop> loops)
        {
            foreach (Loop loop in loops)
            {
                int n = loop.points.Count, count = loop.closed ? n : n - 1;
                for (int i = 0; i < count; i++) Add(loop.points[i], loop.points[(i + 1) % n]);
            }
            m_Stamp = new int[a.Count];
        }

        private void Add(Vector3 p, Vector3 q)
        {
            int index = a.Count;
            a.Add(p);
            b.Add(q);
            Cells(Vector2.Min(Flat(p), Flat(q)), Vector2.Max(Flat(p), Flat(q)), out int x0, out int z0, out int x1, out int z1);
            for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                long key = Key(x, z);
                if (!m_Buckets.TryGetValue(key, out List<int> list)) m_Buckets[key] = list = new List<int>();
                list.Add(index);
            }
        }

        /// <summary>Indices of the segments whose buckets touch the box (each once).</summary>
        public List<int> Near(Vector2 min, Vector2 max)
        {
            m_Found.Clear();
            m_Query++;
            Cells(min, max, out int x0, out int z0, out int x1, out int z1);
            for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                if (!m_Buckets.TryGetValue(Key(x, z), out List<int> list)) continue;
                foreach (int i in list)
                {
                    if (m_Stamp[i] == m_Query) continue;
                    m_Stamp[i] = m_Query;
                    m_Found.Add(i);
                }
            }
            return m_Found;
        }

        private static void Cells(Vector2 min, Vector2 max, out int x0, out int z0, out int x1, out int z1)
        {
            x0 = Mathf.FloorToInt(min.x / k_Cell);
            z0 = Mathf.FloorToInt(min.y / k_Cell);
            x1 = Mathf.FloorToInt(max.x / k_Cell);
            z1 = Mathf.FloorToInt(max.y / k_Cell);
        }

        private static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;
    }

    // ------------------------------------------------------------------ height grid

    private sealed class Grid
    {
        public float x0, z0, h;
        public int nx, nz;
        public float[] distance, edgeHeight, height;
        public bool[] included, pinned;
        public bool[] inBlock, inside; // inside: within the outline of the network as a whole

        public int Index(int i, int j) => j * nx + i;

        private int NearestIndex(Vector2 p)
        {
            int i = Mathf.Clamp(Mathf.RoundToInt((p.x - x0) / h), 0, nx - 1);
            int j = Mathf.Clamp(Mathf.RoundToInt((p.y - z0) / h), 0, nz - 1);
            return Index(i, j);
        }

        public bool InBlock(Vector2 p) => inBlock[NearestIndex(p)];

        /// <summary>Not paved and not in a block: the outside of the network, where strips go.</summary>
        public bool Outside(Vector2 p)
        {
            int k = NearestIndex(p);
            return !inside[k] && !inBlock[k];
        }

        /// <summary>The ground's height at <paramref name="p"/>, from the grid points round it that have one.</summary>
        public bool Sample(Vector2 p, out float y)
        {
            float fx = (p.x - x0) / h, fz = (p.y - z0) / h;
            int i = Mathf.FloorToInt(fx), j = Mathf.FloorToInt(fz);
            float tx = fx - i, tz = fz - j, sum = 0f, weights = 0f;
            for (int dj = 0; dj <= 1; dj++)
            for (int di = 0; di <= 1; di++)
            {
                int ii = i + di, jj = j + dj;
                if (ii < 0 || jj < 0 || ii >= nx || jj >= nz) continue;
                int k = Index(ii, jj);
                if (!included[k]) continue;
                float w = (di == 0 ? 1f - tx : tx) * (dj == 0 ? 1f - tz : tz) + 1e-4f;
                sum += height[k] * w;
                weights += w;
            }
            y = weights > 0f ? sum / weights : 0f;
            return weights > 0f;
        }
    }

    private static Grid HeightGrid(List<Loop> loops, Segments segments, RoadBlockSettings s, RoadProfile profile, Action<string> stage)
    {
        // Points this close to the frontage are pinned to it; on the paved side that's under the sidewalk. The
        // spacing is capped so a grid cell with a corner in a block always has its other corners in that band.
        float band = profile.sidewalkWidth > 0.2f ? profile.sidewalkWidth * 0.95f : s.groundResolution;
        float h = Mathf.Max(0.5f, Mathf.Min(s.groundResolution, band / 1.45f));
        float reach = Mathf.Max(band, s.stripGround, s.strips ? s.stripDepth : 0f) + h;

        Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity;
        foreach (Loop loop in loops)
        foreach (Vector3 p in loop.points)
        {
            min = Vector2.Min(min, Flat(p));
            max = Vector2.Max(max, Flat(p));
        }
        min -= Vector2.one * reach;
        max += Vector2.one * reach;
        // Keep the grid to a sensible size on huge networks.
        while ((max.x - min.x) / h * ((max.y - min.y) / h) > 3_000_000f) h *= 1.5f;

        var g = new Grid
        {
            x0 = min.x, z0 = min.y, h = h,
            nx = Mathf.CeilToInt((max.x - min.x) / h) + 1, nz = Mathf.CeilToInt((max.y - min.y) / h) + 1,
        };
        int count = g.nx * g.nz;
        g.distance = new float[count];
        g.edgeHeight = new float[count];
        g.height = new float[count];
        g.included = new bool[count];
        g.pinned = new bool[count];
        g.inBlock = new bool[count];
        g.inside = new bool[count];
        Array.Fill(g.distance, float.MaxValue);

        // Exact distance to the frontage, and its height there, close to it (where points get pinned)...
        float near = band + h * 1.5f;
        for (int k = 0; k < segments.a.Count; k++)
        {
            Vector3 a = segments.a[k], b = segments.b[k];
            float ax = a.x, az = a.z, abx = b.x - a.x, abz = b.z - a.z;
            float length2 = Mathf.Max(abx * abx + abz * abz, 1e-8f);
            int i0 = Math.Max(0, (int)Math.Floor((Math.Min(a.x, b.x) - near - g.x0) / h));
            int i1 = Math.Min(g.nx - 1, (int)Math.Ceiling((Math.Max(a.x, b.x) + near - g.x0) / h));
            int j0 = Math.Max(0, (int)Math.Floor((Math.Min(a.z, b.z) - near - g.z0) / h));
            int j1 = Math.Min(g.nz - 1, (int)Math.Ceiling((Math.Max(a.z, b.z) + near - g.z0) / h));
            for (int j = j0; j <= j1; j++)
            {
                float pz = g.z0 + j * h;
                for (int i = i0; i <= i1; i++)
                {
                    float px = g.x0 + i * h;
                    float t = ((px - ax) * abx + (pz - az) * abz) / length2;
                    t = t < 0f ? 0f : t > 1f ? 1f : t;
                    float dx = px - (ax + abx * t), dz = pz - (az + abz * t);
                    float d = (float)Math.Sqrt(dx * dx + dz * dz);
                    int index = j * g.nx + i;
                    if (d >= g.distance[index]) continue;
                    g.distance[index] = d;
                    g.edgeHeight[index] = a.y + (b.y - a.y) * t;
                }
            }
        }
        // ...and further out, near enough (it only decides how far the strips' ground reaches): a two-pass chamfer.
        float diagonal = h * 1.41421356f;
        for (int pass = 0; pass < 2; pass++)
        {
            bool forward = pass == 0;
            for (int jj = 0; jj < g.nz; jj++)
            {
                int j = forward ? jj : g.nz - 1 - jj, back = forward ? -1 : 1;
                int jb = j + back;
                for (int ii = 0; ii < g.nx; ii++)
                {
                    int i = forward ? ii : g.nx - 1 - ii, ib = i + back;
                    int k = j * g.nx + i;
                    float d = g.distance[k];
                    if (ib >= 0 && ib < g.nx) d = Math.Min(d, g.distance[k + back] + h);
                    if (jb >= 0 && jb < g.nz)
                    {
                        int kb = jb * g.nx + i;
                        d = Math.Min(d, g.distance[kb] + h);
                        if (i > 0) d = Math.Min(d, g.distance[kb - 1] + diagonal);
                        if (i < g.nx - 1) d = Math.Min(d, g.distance[kb + 1] + diagonal);
                    }
                    g.distance[k] = d;
                }
            }
        }

        stage("distance");
        // In a block, or inside the network's outline, by scanlines.
        var crossings = new List<float>();
        foreach (Loop loop in loops)
        {
            if (!loop.closed) continue;
            bool[] mark = loop.IsBlock ? g.inBlock : g.inside;
            int n = loop.points.Count;
            for (int j = 0; j < g.nz; j++)
            {
                float z = g.z0 + j * h;
                crossings.Clear();
                for (int k = 0; k < n; k++)
                {
                    Vector3 a = loop.points[k], b = loop.points[(k + 1) % n];
                    if ((a.z <= z && z < b.z) || (b.z <= z && z < a.z))
                        crossings.Add(a.x + (z - a.z) * (b.x - a.x) / (b.z - a.z));
                }
                crossings.Sort();
                for (int k = 0; k + 1 < crossings.Count; k += 2)
                {
                    int i0 = Mathf.Max(0, Mathf.CeilToInt((crossings[k] - g.x0) / h));
                    int i1 = Mathf.Min(g.nx - 1, Mathf.FloorToInt((crossings[k + 1] - g.x0) / h));
                    for (int i = i0; i <= i1; i++) mark[g.Index(i, j)] = true;
                }
            }
        }

        stage("regions");
        // Which points carry ground, and which are pinned to the road edge.
        float stripReach = s.stripGround > 0f ? Mathf.Max(s.stripGround, s.strips ? s.stripDepth : 0f) : 0f;
        var queue = new Queue<int>();
        var known = new bool[count];
        for (int k = 0; k < count; k++)
        {
            bool paved = g.inside[k] && !g.inBlock[k];
            bool nearEdge = g.distance[k] <= band;
            g.included[k] = nearEdge || g.inBlock[k] || (!paved && g.distance[k] <= stripReach);
            if (!g.included[k]) continue;
            if (nearEdge)
            {
                g.pinned[k] = true;
                g.height[k] = g.edgeHeight[k] + s.groundOffset;
                known[k] = true;
                queue.Enqueue(k);
            }
        }

        // The outer edge of the strip ground is pinned to the lowest road level, so a hill on the outside of the
        // network slopes back down to the plain instead of ending in mid-air.
        float plain = float.MaxValue;
        foreach (Vector3 p in segments.a) plain = Mathf.Min(plain, p.y);
        plain += s.groundOffset;
        for (int j = 0; j < g.nz; j++)
        for (int i = 0; i < g.nx; i++)
        {
            int k = g.Index(i, j);
            if (!g.included[k] || g.pinned[k] || g.inBlock[k]) continue;
            bool edge = i == 0 || j == 0 || i == g.nx - 1 || j == g.nz - 1
                        || !g.included[k - 1] || !g.included[k + 1] || !g.included[k - g.nx] || !g.included[k + g.nx];
            if (!edge) continue;
            g.pinned[k] = true;
            g.height[k] = plain;
            known[k] = true;
            queue.Enqueue(k);
        }

        // Start every free point at its nearest pinned height (breadth first), then relax.
        while (queue.Count > 0)
        {
            int k = queue.Dequeue();
            int i = k % g.nx, j = k / g.nx;
            for (int d = 0; d < 4; d++)
            {
                int ii = i + (d == 0 ? 1 : d == 1 ? -1 : 0), jj = j + (d == 2 ? 1 : d == 3 ? -1 : 0);
                if (ii < 0 || jj < 0 || ii >= g.nx || jj >= g.nz) continue;
                int n = g.Index(ii, jj);
                if (!g.included[n] || known[n]) continue;
                known[n] = true;
                g.height[n] = g.height[k];
                queue.Enqueue(n);
            }
        }

        stage("pin + init");
        // Relax only the free points, each with its ground-carrying neighbours worked out once.
        var free = new List<int>();
        var neighbourList = new List<int>();
        for (int j = 0; j < g.nz; j++)
        for (int i = 0; i < g.nx; i++)
        {
            int k = g.Index(i, j);
            if (!g.included[k] || g.pinned[k]) continue;
            free.Add(k);
            neighbourList.Add(i + 1 < g.nx && g.included[k + 1] ? k + 1 : -1);
            neighbourList.Add(i > 0 && g.included[k - 1] ? k - 1 : -1);
            neighbourList.Add(j + 1 < g.nz && g.included[k + g.nx] ? k + g.nx : -1);
            neighbourList.Add(j > 0 && g.included[k - g.nx] ? k - g.nx : -1);
        }
        int[] freePoints = free.ToArray(), neighbours = neighbourList.ToArray();
        float[] heights = g.height;
        const float overRelax = 1.8f;
        for (int iteration = 0; iteration < s.smoothing; iteration++)
        for (int f = 0; f < freePoints.Length; f++)
        {
            float sum = 0f;
            int found = 0;
            for (int n = f * 4, end = n + 4; n < end; n++)
            {
                int other = neighbours[n];
                if (other < 0) continue;
                sum += heights[other];
                found++;
            }
            int k = freePoints[f];
            if (found > 0) heights[k] += overRelax * (sum / found - heights[k]);
        }
        stage("smoothing");
        return g;
    }

    private static int WriteGround(Grid g, Transform space, Mesh mesh)
    {
        var vertices = new List<Vector3>();
        var uvs = new List<Vector2>();
        var triangles = new List<int>();
        var map = new int[g.nx * g.nz];
        Array.Fill(map, -1);
        for (int j = 0; j < g.nz; j++)
        for (int i = 0; i < g.nx; i++)
        {
            int k = g.Index(i, j);
            if (!g.included[k]) continue;
            var world = new Vector3(g.x0 + i * g.h, g.height[k], g.z0 + j * g.h);
            map[k] = vertices.Count;
            vertices.Add(space.InverseTransformPoint(world));
            uvs.Add(new Vector2(world.x, world.z)); // one texture tile per metre, on the world grid
        }

        var corner = new int[4];
        for (int j = 0; j + 1 < g.nz; j++)
        for (int i = 0; i + 1 < g.nx; i++)
        {
            // Round the cell: (i, j), (i, j+1), (i+1, j+1), (i+1, j) is clockwise seen from above, i.e. facing up.
            int a = map[g.Index(i, j)], b = map[g.Index(i, j + 1)], c = map[g.Index(i + 1, j + 1)], d = map[g.Index(i + 1, j)];
            int have = 0;
            foreach (int v in new[] { a, b, c, d })
                if (v >= 0) corner[have++] = v;
            if (have == 4)
            {
                triangles.AddRange(new[] { a, b, c, a, c, d });
            }
            else if (have == 3)
            {
                // Same order round the cell, so still facing up.
                triangles.AddRange(new[] { corner[0], corner[1], corner[2] });
            }
        }

        mesh.Clear();
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        return triangles.Count / 3;
    }

    // ------------------------------------------------------------------ lots

    private sealed class Placer
    {
        private const float k_LotCell = 16f;
        public readonly List<Lot> lots = new();
        private readonly RoadBlockSettings m_S;
        private readonly Grid m_Grid;
        private readonly Segments m_Segments;
        private readonly int m_Materials;
        private readonly Func<Vector3, Vector3, Quaternion, bool> m_Blocked;
        private readonly System.Random m_Random;
        private readonly Dictionary<long, List<int>> m_Buckets = new();
        private readonly Vector2[] m_Corners = new Vector2[4];

        public Placer(RoadBlockSettings s, Grid grid, Segments segments, int materials, Func<Vector3, Vector3, Quaternion, bool> blocked)
        {
            m_S = s;
            m_Grid = grid;
            m_Segments = segments;
            m_Materials = materials;
            m_Blocked = blocked;
            m_Random = new System.Random(s.seed);
        }

        private float Range(Vector2 range) => Mathf.Lerp(Mathf.Min(range.x, range.y), Mathf.Max(range.x, range.y), (float)m_Random.NextDouble());

        private float Height()
        {
            int lo = Mathf.Max(1, Mathf.Min(m_S.storeys.x, m_S.storeys.y)), hi = Mathf.Max(lo, Mathf.Max(m_S.storeys.x, m_S.storeys.y));
            return m_Random.Next(lo, hi + 1) * m_S.storeyHeight;
        }

        /// <summary>Lots one after another along the loop, on its right (the unpaved side), each facing the road.</summary>
        public void AlongRoad(Loop loop)
        {
            bool block = loop.IsBlock;
            var path = new Path(loop);
            float minWidth = Mathf.Max(2f, Mathf.Min(m_S.lotWidth.x, m_S.lotWidth.y));
            float minDepth = Mathf.Max(2f, Mathf.Min(m_S.lotDepth.x, m_S.lotDepth.y));
            float at = Range(new Vector2(0f, 2f));
            for (int guard = 0; at < path.length - minWidth && guard < 100000; guard++)
            {
                float width = Range(m_S.lotWidth), depth = Range(m_S.lotDepth), height = Height();
                if (!block) depth = Mathf.Min(depth, m_S.stripDepth - m_S.frontSetback);
                bool placed = false;
                float used = 0f;
                for (int attempt = 0; attempt < 4 && depth >= minDepth * 0.5f && width >= minWidth * 0.5f; attempt++)
                {
                    Vector3 a = path.At(at), b = path.At(at + width);
                    Vector2 chord = Flat(b - a);
                    float length = chord.magnitude;
                    if (length < width * 0.7f)
                    {
                        // Round a tight bend: a narrower lot.
                        width *= 0.7f;
                        continue;
                    }
                    Vector2 along = chord / length, into = new(along.y, -along.x);
                    var lot = new Lot
                    {
                        centre = (Flat(a) + Flat(b)) * 0.5f + into * (m_S.frontSetback + depth * 0.5f),
                        along = along, into = into, halfWidth = length * 0.5f, halfDepth = depth * 0.5f,
                    };
                    if (TryAdd(ref lot, height, block ? Region.Block : Region.Outside, Mathf.Lerp(a.y, b.y, 0.5f)))
                    {
                        placed = true;
                        used = length;
                        break;
                    }
                    depth *= 0.7f;
                }
                at += placed ? used + Range(m_S.gap) : 1.5f;
            }
        }

        /// <summary>A grid of lots through a block, lined up with its main direction, wherever they fit.</summary>
        public void Interior(Loop loop)
        {
            // The block's main direction: segment angles folded to 90° (weighted by length).
            Vector2 sum = Vector2.zero;
            int n = loop.points.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 d = Flat(loop.points[(i + 1) % n] - loop.points[i]);
                float angle = Mathf.Atan2(d.y, d.x) * 4f;
                sum += new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * d.magnitude;
            }
            float main = Mathf.Atan2(sum.y, sum.x) / 4f;
            var along = new Vector2(Mathf.Cos(main), Mathf.Sin(main));
            var into = new Vector2(along.y, -along.x);

            Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity;
            foreach (Vector3 p in loop.points)
            {
                var q = new Vector2(Vector2.Dot(Flat(p), along), Vector2.Dot(Flat(p), into));
                min = Vector2.Min(min, q);
                max = Vector2.Max(max, q);
            }
            float stepU = Mathf.Max(m_S.lotWidth.x, m_S.lotWidth.y) + Mathf.Max(m_S.gap.x, m_S.gap.y);
            float stepR = Mathf.Max(m_S.lotDepth.x, m_S.lotDepth.y) + Mathf.Max(m_S.gap.x, m_S.gap.y);
            for (float r = min.y + stepR * 0.5f; r < max.y; r += stepR)
            for (float u = min.x + stepU * 0.5f; u < max.x; u += stepU)
            {
                float width = Range(m_S.lotWidth), depth = Range(m_S.lotDepth), height = Height();
                var lot = new Lot
                {
                    centre = along * u + into * r, along = along, into = into, halfWidth = width * 0.5f, halfDepth = depth * 0.5f,
                };
                if (!m_Grid.InBlock(lot.centre)) continue;
                m_Grid.Sample(lot.centre, out float y);
                TryAdd(ref lot, height, Region.Block, y);
            }
        }

        private enum Region { Block, Outside }

        private bool TryAdd(ref Lot lot, float height, Region region, float fallbackY)
        {
            // The centre says which side of the frontage the lot is on (the grid is too coarse for the corners, which
            // sit a setback from it); not crossing the frontage keeps the rest on that side.
            if (region == Region.Block ? !m_Grid.InBlock(lot.centre) : !m_Grid.Outside(lot.centre)) return false;
            if (CrossesFrontage(lot) || OverlapsLot(lot)) return false;
            Corners(lot, m_Corners);

            // Upright on whatever the ground does under it: from below its lowest point to its height above the highest.
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Sample(m_Corners[i], fallbackY, ref lo, ref hi);
                Sample((m_Corners[i] + m_Corners[(i + 1) % 4]) * 0.5f, fallbackY, ref lo, ref hi);
            }
            Sample(lot.centre, fallbackY, ref lo, ref hi);
            if (hi - lo > m_S.maxGroundDrop) return false;
            lot.bottom = lo - m_S.foundation;
            lot.top = hi + height;
            lot.ground = hi;

            if (m_Blocked != null)
            {
                var centre = new Vector3(lot.centre.x, (lot.bottom + lot.top) * 0.5f, lot.centre.y);
                var half = new Vector3(lot.halfWidth - 0.05f, (lot.top - lot.bottom) * 0.5f, lot.halfDepth - 0.05f);
                var rotation = Quaternion.LookRotation(new Vector3(lot.into.x, 0f, lot.into.y), Vector3.up);
                if (m_Blocked(centre, half, rotation)) return false;
            }

            lot.material = m_Random.Next(0, m_Materials);
            Index(lots.Count, lot);
            lots.Add(lot);
            return true;
        }

        private void Sample(Vector2 p, float fallback, ref float lo, ref float hi)
        {
            float y = m_Grid.Sample(p, out float sampled) ? sampled : fallback;
            lo = Mathf.Min(lo, y);
            hi = Mathf.Max(hi, y);
        }

        private bool CrossesFrontage(Lot lot)
        {
            Bounds2(lot, out Vector2 min, out Vector2 max);
            foreach (int k in m_Segments.Near(min, max))
                if (SegmentHitsLot(Flat(m_Segments.a[k]), Flat(m_Segments.b[k]), lot))
                    return true;
            return false;
        }

        private bool OverlapsLot(Lot lot)
        {
            Bounds2(lot, out Vector2 min, out Vector2 max);
            for (int z = Mathf.FloorToInt(min.y / k_LotCell); z <= Mathf.FloorToInt(max.y / k_LotCell); z++)
            for (int x = Mathf.FloorToInt(min.x / k_LotCell); x <= Mathf.FloorToInt(max.x / k_LotCell); x++)
            {
                if (!m_Buckets.TryGetValue(((long)x << 32) ^ (uint)z, out List<int> list)) continue;
                foreach (int i in list)
                    if (Overlap(lot, lots[i]))
                        return true;
            }
            return false;
        }

        private void Index(int index, Lot lot)
        {
            Bounds2(lot, out Vector2 min, out Vector2 max);
            for (int z = Mathf.FloorToInt(min.y / k_LotCell); z <= Mathf.FloorToInt(max.y / k_LotCell); z++)
            for (int x = Mathf.FloorToInt(min.x / k_LotCell); x <= Mathf.FloorToInt(max.x / k_LotCell); x++)
            {
                long key = ((long)x << 32) ^ (uint)z;
                if (!m_Buckets.TryGetValue(key, out List<int> list)) m_Buckets[key] = list = new List<int>();
                list.Add(index);
            }
        }
    }

    /// <summary>A loop as a path with arc length; past the end a closed loop wraps round.</summary>
    private sealed class Path
    {
        private readonly List<Vector3> m_Points;
        private readonly List<float> m_Distances = new();
        private readonly bool m_Closed;
        public readonly float length;

        public Path(Loop loop)
        {
            m_Points = new List<Vector3>(loop.points);
            m_Closed = loop.closed;
            if (m_Closed) m_Points.Add(m_Points[0]);
            m_Distances.Add(0f);
            for (int i = 1; i < m_Points.Count; i++)
                m_Distances.Add(m_Distances[i - 1] + Flat(m_Points[i] - m_Points[i - 1]).magnitude);
            length = m_Distances[^1];
        }

        public Vector3 At(float distance)
        {
            distance = m_Closed ? Mathf.Repeat(distance, Mathf.Max(length, 1e-3f)) : Mathf.Clamp(distance, 0f, length);
            int index = m_Distances.BinarySearch(distance);
            if (index >= 0) return m_Points[index];
            index = Mathf.Clamp(~index, 1, m_Points.Count - 1);
            float span = m_Distances[index] - m_Distances[index - 1];
            float t = span > 1e-6f ? (distance - m_Distances[index - 1]) / span : 0f;
            return Vector3.Lerp(m_Points[index - 1], m_Points[index], t);
        }
    }

    // ------------------------------------------------------------------ lot geometry

    private static void Corners(Lot lot, Vector2[] corners)
    {
        Vector2 u = lot.along * lot.halfWidth, r = lot.into * lot.halfDepth;
        corners[0] = lot.centre - u - r;
        corners[1] = lot.centre + u - r;
        corners[2] = lot.centre + u + r;
        corners[3] = lot.centre - u + r;
    }

    private static void Bounds2(Lot lot, out Vector2 min, out Vector2 max)
    {
        Vector2 extent = new(Mathf.Abs(lot.along.x) * lot.halfWidth + Mathf.Abs(lot.into.x) * lot.halfDepth,
                             Mathf.Abs(lot.along.y) * lot.halfWidth + Mathf.Abs(lot.into.y) * lot.halfDepth);
        min = lot.centre - extent;
        max = lot.centre + extent;
    }

    /// <summary>Whether segment <paramref name="a"/>–<paramref name="b"/> touches the lot's rectangle (clipped in its frame).</summary>
    private static bool SegmentHitsLot(Vector2 a, Vector2 b, Lot lot)
    {
        Vector2 pa = a - lot.centre, pb = b - lot.centre;
        var p = new Vector2(Vector2.Dot(pa, lot.along), Vector2.Dot(pa, lot.into));
        var q = new Vector2(Vector2.Dot(pb, lot.along), Vector2.Dot(pb, lot.into));
        Vector2 d = q - p;
        float t0 = 0f, t1 = 1f;
        return Clip(-d.x, p.x + lot.halfWidth, ref t0, ref t1) && Clip(d.x, lot.halfWidth - p.x, ref t0, ref t1)
            && Clip(-d.y, p.y + lot.halfDepth, ref t0, ref t1) && Clip(d.y, lot.halfDepth - p.y, ref t0, ref t1);
    }

    // Liang–Barsky: one slab of the clip.
    private static bool Clip(float denominator, float numerator, ref float t0, ref float t1)
    {
        if (Mathf.Abs(denominator) < 1e-9f) return numerator >= 0f;
        float t = numerator / denominator;
        if (denominator < 0f)
        {
            if (t > t1) return false;
            if (t > t0) t0 = t;
        }
        else
        {
            if (t < t0) return false;
            if (t < t1) t1 = t;
        }
        return true;
    }

    /// <summary>Separating axis test between two lots' rectangles, with a hair of clearance.</summary>
    private static bool Overlap(Lot a, Lot b)
    {
        Vector2 offset = b.centre - a.centre;
        foreach (Vector2 axis in new[] { a.along, a.into, b.along, b.into })
        {
            float ra = a.halfWidth * Mathf.Abs(Vector2.Dot(a.along, axis)) + a.halfDepth * Mathf.Abs(Vector2.Dot(a.into, axis));
            float rb = b.halfWidth * Mathf.Abs(Vector2.Dot(b.along, axis)) + b.halfDepth * Mathf.Abs(Vector2.Dot(b.into, axis));
            if (Mathf.Abs(Vector2.Dot(offset, axis)) >= ra + rb + 0.05f) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ building mesh

    private static void WriteBuildings(List<Lot> lots, int materials, Transform space, Mesh mesh)
    {
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var triangles = new List<int>[materials];
        for (int i = 0; i < materials; i++) triangles[i] = new List<int>();
        var corners = new Vector2[4];

        foreach (Lot lot in lots)
        {
            Corners(lot, corners);
            // Counter-clockwise seen from above, so each side's outside is on its right.
            float area = 0f;
            for (int i = 0; i < 4; i++) area += corners[i].x * corners[(i + 1) % 4].y - corners[(i + 1) % 4].x * corners[i].y;
            if (area < 0f) Array.Reverse(corners);
            List<int> tris = triangles[Mathf.Clamp(lot.material, 0, materials - 1)];

            for (int i = 0; i < 4; i++)
            {
                Vector2 p = corners[i], q = corners[(i + 1) % 4];
                Vector2 along = (q - p).normalized;
                var outward = new Vector3(along.y, 0f, -along.x);
                // World-space UVs: one tile per metre, horizontal along the wall and vertical with the world.
                float u0 = Vector2.Dot(p, along), u1 = u0 + (q - p).magnitude;
                int first = vertices.Count;
                Add(new Vector3(p.x, lot.bottom, p.y), new Vector2(u0, lot.bottom));
                Add(new Vector3(p.x, lot.top, p.y), new Vector2(u0, lot.top));
                Add(new Vector3(q.x, lot.top, q.y), new Vector2(u1, lot.top));
                Add(new Vector3(q.x, lot.bottom, q.y), new Vector2(u1, lot.bottom));
                for (int k = 0; k < 4; k++) normals.Add(space.InverseTransformDirection(outward));
                tris.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
            }

            int roof = vertices.Count;
            foreach (Vector2 c in corners)
            {
                Add(new Vector3(c.x, lot.top, c.y), c);
                normals.Add(space.InverseTransformDirection(Vector3.up));
            }
            // Counter-clockwise corners face down as listed; reversed they face up.
            tris.AddRange(new[] { roof, roof + 2, roof + 1, roof, roof + 3, roof + 2 });
        }

        mesh.Clear();
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.subMeshCount = materials;
        for (int i = 0; i < materials; i++) mesh.SetTriangles(triangles[i], i);
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();

        void Add(Vector3 world, Vector2 uv)
        {
            vertices.Add(space.InverseTransformPoint(world));
            uvs.Add(uv);
        }
    }

    private static Vector2 Flat(Vector3 v) => new(v.x, v.z);
}
