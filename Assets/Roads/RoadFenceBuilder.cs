using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Works out where <see cref="RoadFence"/> runs: the line a fixed distance outside everything paved (roads,
/// sidewalks, plazas, dead ends), as closed loops, plus the corners along them for the poles.
///
/// <para>
/// Offsetting the sidewalk edges directly tangles at tight corners, so instead: the network's paved surface is
/// rasterised top-down, every cell outside it gets its distance to the nearest sidewalk edge (and that edge's height),
/// and marching squares traces the iso-line at the offset. The loops come out closed and oriented with the paved side
/// on their left.
/// </para>
/// </summary>
public static class RoadFenceBuilder
{
    public sealed class Path
    {
        public readonly List<List<Vector3>> loops = new();
        public readonly List<Vector3> corners = new();
    }

    /// <param name="offset">Distance outside the paved area, metres.</param>
    /// <param name="cell">Raster cell size, metres.</param>
    /// <param name="cornerAngle">Turns sharper than this (degrees) over a short stretch get a pole.</param>
    /// <param name="occluders">Boxes the fence routes round (their margin outside them), keeping them inside.</param>
    public static Path Build(RoadNetwork network, float offset, float cell, float cornerAngle, float simplify,
                             IList<RoadFenceOccluder> occluders = null)
    {
        occluders ??= new List<RoadFenceOccluder>();
        var path = new Path();
        Mesh mesh = network.GetComponent<MeshFilter>().sharedMesh;
        if (mesh == null || network.Frontage.Count == 0) return path;

        // Sidewalk edges and dead-end lines: what "distance from the paved area" is measured to.
        var segments = new List<(Vector2 a, Vector2 b, float ya, float yb)>();
        foreach (List<Vector3> line in network.Frontage)
            for (int i = 0; i + 1 < line.Count; i++)
                segments.Add((Flat(line[i]), Flat(line[i + 1]), line[i].y, line[i + 1].y));

        Bounds bounds = mesh.bounds;
        Matrix4x4 toWorld = network.transform.localToWorldMatrix, toLocal = network.transform.worldToLocalMatrix;
        foreach (RoadFenceOccluder o in occluders)
        {
            // The box's corners, in network space, so the raster covers it.
            for (int c = 0; c < 4; c++)
            {
                var corner = new Vector3((c & 1) == 0 ? -0.5f : 0.5f, 0f, (c & 2) == 0 ? -0.5f : 0.5f);
                Vector3 world = o.transform.TransformPoint(o.center + Vector3.Scale(corner, o.size));
                bounds.Encapsulate(toLocal.MultiplyPoint3x4(world) + new Vector3(Mathf.Sign(corner.x), 0f, Mathf.Sign(corner.z)) * o.margin);
            }
        }
        float pad = offset * 2f + cell * 2f;
        Vector2 min = new(bounds.min.x - pad, bounds.min.z - pad);
        int w = Mathf.CeilToInt((bounds.size.x + pad * 2f) / cell) + 1;
        int h = Mathf.CeilToInt((bounds.size.z + pad * 2f) / cell) + 1;

        // Paved cells: every upward-facing triangle of the network mesh, scan-filled.
        var paved = new bool[w * h];
        Vector3[] verts = mesh.vertices;
        int[] tris = mesh.triangles;
        for (int t = 0; t < tris.Length; t += 3)
        {
            Vector3 a = verts[tris[t]], b = verts[tris[t + 1]], c = verts[tris[t + 2]];
            if (Vector3.Cross(b - a, c - a).normalized.y > -0.5f && Vector3.Cross(b - a, c - a).normalized.y < 0.5f) continue;
            Fill(paved, w, h, min, cell, Flat(a), Flat(b), Flat(c));
        }

        // Bucket the segments so each cell only checks those nearby.
        float reach = offset * 2f;
        float bucket = Mathf.Max(reach, 4f);
        int bw = Mathf.CeilToInt(w * cell / bucket) + 1, bh = Mathf.CeilToInt(h * cell / bucket) + 1;
        var buckets = new List<int>[bw * bh];
        for (int s = 0; s < segments.Count; s++)
        {
            (Vector2 a, Vector2 b, _, _) = segments[s];
            int x0 = Mathf.Clamp((int)((Mathf.Min(a.x, b.x) - min.x) / bucket), 0, bw - 1);
            int x1 = Mathf.Clamp((int)((Mathf.Max(a.x, b.x) - min.x) / bucket), 0, bw - 1);
            int y0 = Mathf.Clamp((int)((Mathf.Min(a.y, b.y) - min.y) / bucket), 0, bh - 1);
            int y1 = Mathf.Clamp((int)((Mathf.Max(a.y, b.y) - min.y) / bucket), 0, bh - 1);
            for (int by = y0; by <= y1; by++)
                for (int bx = x0; bx <= x1; bx++)
                    (buckets[by * bw + bx] ??= new List<int>()).Add(s);
        }

        // Signed value per grid point: distance outside the paved area minus the offset (negative inside the fence).
        var value = new float[w * h];
        var height = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                Vector2 p = min + new Vector2(x, y) * cell;
                float best = float.MaxValue, by2 = 0f;
                int bx = (int)((p.x - min.x) / bucket), byy = (int)((p.y - min.y) / bucket);
                for (int oy = -1; oy <= 1; oy++)
                    for (int ox = -1; ox <= 1; ox++)
                    {
                        int cx = bx + ox, cy = byy + oy;
                        if (cx < 0 || cy < 0 || cx >= bw || cy >= bh) continue;
                        List<int> list = buckets[cy * bw + cx];
                        if (list == null) continue;
                        foreach (int s in list)
                        {
                            (Vector2 a, Vector2 b, float ya, float yb) = segments[s];
                            Vector2 ab = b - a;
                            float t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                            float d = (p - (a + ab * t)).sqrMagnitude;
                            if (d < best) { best = d; by2 = Mathf.Lerp(ya, yb, t); }
                        }
                    }
                float distance = best < float.MaxValue ? Mathf.Sqrt(best) : reach * 4f;
                value[i] = paved[i] ? -offset : distance - offset;
                height[i] = by2;
                if (occluders.Count == 0) continue;
                Vector3 world = toWorld.MultiplyPoint3x4(new Vector3(p.x, 0f, p.y));
                foreach (RoadFenceOccluder o in occluders)
                    value[i] = Mathf.Min(value[i], o.SignedDistance(new Vector2(world.x, world.z)) - o.margin);
            }

        Trace(value, height, w, h, min, cell, path.loops);

        foreach (List<Vector3> loop in path.loops)
        {
            List<Vector3> simple = Simplify(loop, simplify);
            loop.Clear();
            loop.AddRange(simple);
            Corners(loop, cornerAngle, path.corners);
        }
        return path;
    }

    // ------------------------------------------------------------------ raster

    private static void Fill(bool[] grid, int w, int h, Vector2 min, float cell, Vector2 a, Vector2 b, Vector2 c)
    {
        float x0 = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), x1 = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
        float y0 = Mathf.Min(a.y, Mathf.Min(b.y, c.y)), y1 = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
        int ix0 = Mathf.Max(0, Mathf.CeilToInt((x0 - min.x) / cell)), ix1 = Mathf.Min(w - 1, Mathf.FloorToInt((x1 - min.x) / cell));
        int iy0 = Mathf.Max(0, Mathf.CeilToInt((y0 - min.y) / cell)), iy1 = Mathf.Min(h - 1, Mathf.FloorToInt((y1 - min.y) / cell));
        float area = Cross(b - a, c - a);
        if (Mathf.Abs(area) < 1e-8f) return;
        for (int y = iy0; y <= iy1; y++)
            for (int x = ix0; x <= ix1; x++)
            {
                Vector2 p = min + new Vector2(x, y) * cell;
                float u = Cross(b - p, c - p) / area, v = Cross(c - p, a - p) / area;
                if (u >= -1e-4f && v >= -1e-4f && u + v <= 1f + 1e-4f) grid[y * w + x] = true;
            }
    }

    private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
    private static Vector2 Flat(Vector3 v) => new(v.x, v.z);

    // ------------------------------------------------------------------ marching squares

    /// <summary>
    /// The zero line of <paramref name="value"/> as closed loops, the negative side on their left. Crossing points are
    /// keyed by the grid edge they lie on, so segments from neighbouring cells join exactly.
    /// </summary>
    private static void Trace(float[] value, float[] height, int w, int h, Vector2 min, float cell, List<List<Vector3>> loops)
    {
        var next = new Dictionary<long, long>();
        var point = new Dictionary<long, Vector3>();

        long EdgeKey(int x, int y, bool vertical) => ((long)y * w + x) * 2 + (vertical ? 1 : 0);
        Vector3 Cross(int xa, int ya, int xb, int yb)
        {
            int ia = ya * w + xa, ib = yb * w + xb;
            float t = value[ia] / (value[ia] - value[ib]);
            Vector2 p = min + Vector2.Lerp(new Vector2(xa, ya), new Vector2(xb, yb), t) * cell;
            return new Vector3(p.x, Mathf.Lerp(height[ia], height[ib], t), p.y);
        }

        var corner = new (int x, int y)[4];
        var crossings = new List<(long key, bool exit)>(4);
        for (int y = 0; y + 1 < h; y++)
            for (int x = 0; x + 1 < w; x++)
            {
                // Corners counter-clockwise from bottom left; edges between them in the same order.
                corner[0] = (x, y); corner[1] = (x + 1, y); corner[2] = (x + 1, y + 1); corner[3] = (x, y + 1);
                crossings.Clear();
                for (int e = 0; e < 4; e++)
                {
                    (int ax, int ay) = corner[e];
                    (int bx, int by) = corner[(e + 1) % 4];
                    bool aIn = value[ay * w + ax] < 0f, bIn = value[by * w + bx] < 0f;
                    if (aIn == bIn) continue;
                    long key = e switch
                    {
                        0 => EdgeKey(x, y, false),
                        1 => EdgeKey(x + 1, y, true),
                        2 => EdgeKey(x, y + 1, false),
                        _ => EdgeKey(x, y, true),
                    };
                    if (!point.ContainsKey(key)) point[key] = Cross(ax, ay, bx, by);
                    crossings.Add((key, aIn)); // leaving the inside going round the cell: an exit
                }
                if (crossings.Count == 2)
                {
                    (long k0, bool exit0) = crossings[0];
                    (long k1, _) = crossings[1];
                    // Going round the cell, the inside arc runs from the entry to the exit; the segment closes it
                    // from the exit back to the entry, which puts the inside on its left.
                    if (exit0) next[k0] = k1;
                    else next[k1] = k0;
                }
                else if (crossings.Count == 4)
                {
                    float centre = (value[y * w + x] + value[y * w + x + 1] + value[(y + 1) * w + x + 1] + value[(y + 1) * w + x]) * 0.25f;
                    // Crossings alternate entry/exit. Pair each exit with the entry before it (inside corners apart)
                    // or after it (inside joined through the middle).
                    for (int c = 0; c < 4; c++)
                    {
                        if (!crossings[c].exit) continue;
                        int pairWith = centre < 0f ? (c + 1) % 4 : (c + 3) % 4;
                        next[crossings[c].key] = crossings[pairWith].key;
                    }
                }
            }

        var done = new HashSet<long>();
        foreach (long start in next.Keys)
        {
            if (done.Contains(start)) continue;
            var loop = new List<Vector3>();
            long k = start;
            while (done.Add(k))
            {
                loop.Add(point[k]);
                if (!next.TryGetValue(k, out k)) break;
            }
            if (loop.Count >= 4) loops.Add(loop);
        }
    }

    // ------------------------------------------------------------------ simplify and corners

    /// <summary>Douglas–Peucker on a closed loop (XZ), keeping points that stray more than <paramref name="tolerance"/>.</summary>
    public static List<Vector3> Simplify(List<Vector3> loop, float tolerance)
    {
        if (loop.Count < 4 || tolerance <= 0f) return new List<Vector3>(loop);
        // Split the loop at its two farthest-apart points (roughly) so both halves simplify as open lines.
        int far = 0;
        float best = 0f;
        for (int i = 1; i < loop.Count; i++)
        {
            float d = (Flat(loop[i]) - Flat(loop[0])).sqrMagnitude;
            if (d > best) { best = d; far = i; }
        }
        var keep = new bool[loop.Count];
        keep[0] = keep[far] = true;
        Mark(loop, 0, far, tolerance, keep);
        var second = new List<Vector3>(loop.GetRange(far, loop.Count - far)) { loop[0] };
        var keep2 = new bool[second.Count];
        keep2[0] = keep2[^1] = true;
        Mark(second, 0, second.Count - 1, tolerance, keep2);
        for (int i = 0; i < second.Count - 1; i++) keep[far + i] |= keep2[i];
        var result = new List<Vector3>();
        for (int i = 0; i < loop.Count; i++) if (keep[i]) result.Add(loop[i]);
        return result;
    }

    private static void Mark(List<Vector3> line, int a, int b, float tolerance, bool[] keep)
    {
        if (b - a < 2) return;
        Vector2 pa = Flat(line[a]), pb = Flat(line[b]), ab = pb - pa;
        float best = -1f;
        int index = -1;
        for (int i = a + 1; i < b; i++)
        {
            Vector2 p = Flat(line[i]);
            float t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector2.Dot(p - pa, ab) / ab.sqrMagnitude) : 0f;
            // Height matters too, so ramps keep their shape.
            float d = Vector2.Distance(p, pa + ab * t) + Mathf.Abs(line[i].y - Mathf.Lerp(line[a].y, line[b].y, t)) * 0.5f;
            if (d > best) { best = d; index = i; }
        }
        if (best <= tolerance) return;
        keep[index] = true;
        Mark(line, a, index, tolerance, keep);
        Mark(line, index, b, tolerance, keep);
    }

    /// <summary>
    /// Corners: on a coarse version of the loop (so a rounded corner counts once), the points where it turns by more
    /// than <paramref name="angle"/> degrees.
    /// </summary>
    private static void Corners(List<Vector3> loop, float angle, List<Vector3> corners)
    {
        List<Vector3> coarse = Simplify(loop, 0.75f);
        int n = coarse.Count;
        if (n < 3) return;
        for (int i = 0; i < n; i++)
        {
            Vector2 a = Flat(coarse[(i + n - 1) % n]), b = Flat(coarse[i]), c = Flat(coarse[(i + 1) % n]);
            Vector2 d0 = b - a, d1 = c - b;
            if (d0.sqrMagnitude < 1e-6f || d1.sqrMagnitude < 1e-6f) continue;
            if (Vector2.Angle(d0, d1) >= angle) corners.Add(coarse[i]);
        }
    }
}
