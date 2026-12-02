using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

[Serializable]
public class WeightedPrefab
{
    public GameObject prefab;
    [Min(0f)] public float weight = 1f;
}

[Serializable]
public class RoadPropSettings
{
    [Tooltip("Seed for the whole network. Each road also has its own (Reseed on a road) for redoing just that one.")]
    public int seed = 1;

    [Header("Street lights")]
    public bool lamps = true;
    public GameObject lampPrefab;
    [Tooltip("Distance between lamps along a road.")]
    [Min(4f)] public float lampSpacing = 22f;
    [Tooltip("On: lamps alternate sides of the road. Off: they stand in pairs, one each side.")]
    public bool staggered = true;
    [Tooltip("From the kerb into the sidewalk, to the pole.")]
    [Min(0f)] public float lampInset = 0.6f;
    [Tooltip("On: lamps on the left of a road (looking from its start to its end) take Left Colour, those on the right " +
             "Right Colour. Off: lamps take the Lamp Colours in turn.")]
    public bool colourBySide = true;
    [ColorUsage(false)] public Color leftColour = new(0.35f, 0.85f, 1f);
    [ColorUsage(false)] public Color rightColour = new(1f, 0.42f, 0.62f);
    [Tooltip("With Colour By Side off, lamps take these colours in turn (their light's colour).")]
    public Color[] lampColours = { new(1f, 0.42f, 0.62f), new(0.35f, 0.85f, 1f) };
    [Tooltip("Every Nth lamp keeps its real light; the others only glow. 1 = all lit. Realtime lights cost on phones.")]
    [Min(1)] public int lightEvery = 1;
    [Tooltip("Kept clear of a road's ends where it meets an intersection, bend, plaza or dead end.")]
    [Min(0f)] public float lampEndClearance = 2f;

    [Header("Parked cars")]
    public bool cars = true;
    public List<WeightedPrefab> carPrefabs = new();
    [Tooltip("Cars per 100 m of kerb, on each side. Roads can override it (Custom car density).")]
    [Min(0f)] public float carDensity = 4f;
    [Tooltip("Space between a parked car's side and the kerb.")]
    [Min(0f)] public float kerbGap = 0.35f;
    [Tooltip("Gap between parked cars, min to max.")]
    public Vector2 carGap = new(1f, 3f);
    [Tooltip("Roads narrower than this get no parked cars.")]
    [Min(0f)] public float minRoadWidth = 7f;
    [Tooltip("Kept clear of a road's ends where it meets an intersection, bend, plaza or dead end (crossings sit there).")]
    [Min(0f)] public float carEndClearance = 8f;

    [Header("Materials")]
    [Tooltip("On every placed prop, this material is replaced by the one below (e.g. the kit's palette by a brighter copy).")]
    public Material swapFrom;
    public Material swapTo;

    [Header("Pits")]
    [Tooltip("A prop is left out if any part of its footprint, grown by this much, is over a road pit.")]
    [Min(0f)] public float pitMargin = 0.3f;
}

/// <summary>
/// An add-on for a <see cref="RoadNetwork"/>: street lights along the sidewalks and parked cars along the kerbs of
/// every road (never on plazas), placed from a seed. Each road can set its own car density and its own seed
/// (<see cref="RoadSegment.customCarDensity"/>, <see cref="RoadSegment.propSeed"/>). Anything whose footprint is over a
/// road pit, or that finds no road under it, is left out.
///
/// <para>
/// Unlike the roads, the props are ordinary prefab instances saved in the scene (lights, colliders and nav baking
/// need them there), under "Lamps" and "Cars" children. They're regenerated in the editor when the roads, the pits,
/// the settings or a road's density or seed change, which replaces any hand edits made to them. Nothing runs in Play
/// mode or builds.
/// </para>
/// </summary>
[ExecuteAlways, DisallowMultipleComponent]
public class RoadProps : MonoBehaviour
{
    [SerializeField] private RoadNetwork m_Network;
    [SerializeField] private RoadPropSettings m_Settings = new();
    [Tooltip("Regenerate when the roads, pits or settings change. Off: only from the Regenerate button.")]
    [SerializeField] private bool m_AutoUpdate = true;
    [SerializeField, HideInInspector] private string m_Signature;

    public RoadNetwork Network => m_Network;
    public RoadPropSettings Settings => m_Settings;
    public bool AutoUpdate { get => m_AutoUpdate; set => m_AutoUpdate = value; }

    /// <summary>From the last generation.</summary>
    public int LampCount { get; private set; }
    public int LitLampCount { get; private set; }
    public int CarCount { get; private set; }
    public int SkippedForPits { get; private set; }

    /// <summary>Raised after every generation, so editor views can refresh.</summary>
    public event Action Generated;

#if UNITY_EDITOR
    private const double k_Debounce = 0.5;
    private RoadNetwork m_Subscribed;
    private double m_DirtySince = -1;

    private void OnEnable()
    {
        if (m_Network == null) m_Network = GetComponentInParent<RoadNetwork>();
        Subscribe();
        EditorApplication.update += EditorUpdate;
        RequestRegenerate();
    }

    private void OnDisable()
    {
        EditorApplication.update -= EditorUpdate;
        if (m_Subscribed != null) m_Subscribed.Rebuilt -= RequestRegenerate;
        m_Subscribed = null;
    }

    private void OnValidate() => RequestRegenerate();

    private void Reset()
    {
        m_Network = GetComponentInParent<RoadNetwork>();
        m_Settings.lampPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/SpookyFalls/Prefabs/SF_StreetLamp.prefab");
        m_Settings.carPrefabs = new List<WeightedPrefab>();
        foreach ((string name, float weight) in new[]
                 {
                     ("SM_Veh_Classic_01", 1f), ("SM_Veh_Retro_01", 1f), ("SM_Veh_Future_01", 1f),
                     ("SM_Veh_Future_Taxi_01", 0.8f), ("SM_Veh_Future_Cop_01", 0.25f), ("SM_Veh_Garbage_01", 0.1f),
                 })
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/PolygonSciFiCity/Prefabs/Vehicles/{name}.prefab");
            if (prefab != null) m_Settings.carPrefabs.Add(new WeightedPrefab { prefab = prefab, weight = weight });
        }
        m_Settings.swapTo = AssetDatabase.LoadAssetAtPath<Material>("Assets/_My/Materials/Street Props Lit.mat");
        if (m_Settings.carPrefabs.Count > 0)
            m_Settings.swapFrom = m_Settings.carPrefabs[0].prefab.GetComponentInChildren<Renderer>()?.sharedMaterial;
    }

    private void Subscribe()
    {
        if (m_Subscribed == m_Network) return;
        if (m_Subscribed != null) m_Subscribed.Rebuilt -= RequestRegenerate;
        m_Subscribed = m_Network;
        if (m_Subscribed != null) m_Subscribed.Rebuilt += RequestRegenerate;
    }

    /// <summary>Asks for a regeneration (debounced; skipped if nothing that feeds it changed).</summary>
    public void RequestRegenerate()
    {
        if (!m_AutoUpdate || Application.isPlaying) return;
        m_DirtySince = EditorApplication.timeSinceStartup;
    }

    private void EditorUpdate()
    {
        if (m_DirtySince < 0 || this == null) return;
        if (EditorApplication.timeSinceStartup - m_DirtySince < k_Debounce || GUIUtility.hotControl != 0) return;
        if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
        m_DirtySince = -1;
        if (m_Network == null || m_Network.Spans.Count == 0) return;
        if (Signature() == m_Signature) return;
        Generate();
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
    }
#endif

    // ------------------------------------------------------------------ generation

    /// <summary>Replaces the Lamps and Cars children with a fresh placement.</summary>
    public void Generate()
    {
        if (m_Network == null) m_Network = GetComponentInParent<RoadNetwork>();
        if (m_Network == null) return;
        if (m_Network.Spans.Count == 0 && m_Network.Roads.Count > 0) m_Network.Rebuild();

        Transform lamps = Group("Lamps"), cars = Group("Cars");
        Clear(lamps);
        Clear(cars);
        LampCount = LitLampCount = CarCount = SkippedForPits = 0;

        var placer = new Placer(this);
        RoadProfile profile = m_Network.Profile;
        int lampIndex = 0;
        foreach (RoadMeshBuilder.RoadSpan span in m_Network.Spans)
        {
            var rng = new System.Random(Hash(m_Settings.seed, span.road.id, span.road.propSeed));
            if (m_Settings.lamps && m_Settings.lampPrefab != null) PlaceLamps(span, profile, placer, lamps, rng, ref lampIndex);
            if (m_Settings.cars && m_Settings.carPrefabs.Count > 0) PlaceCars(span, placer, cars, rng);
        }
        m_Signature = Signature();
        Generated?.Invoke();
    }

    private void PlaceLamps(RoadMeshBuilder.RoadSpan span, RoadProfile profile, Placer placer, Transform parent,
                            System.Random rng, ref int lampIndex)
    {
        RoadPropSettings s = m_Settings;
        float a = span.from + Clearance(span.start, s.lampEndClearance), b = span.to - Clearance(span.end, s.lampEndClearance);
        if (b - a < 1f) return;
        float offset = span.half + Mathf.Min(s.lampInset, profile.sidewalkWidth * 0.5f);
        // Seeded phase, so neighbouring roads don't all start a lamp at the same place.
        float start = a + (float)rng.NextDouble() * Mathf.Min(s.lampSpacing, b - a);
        int side = rng.Next(2) == 0 ? -1 : 1;
        for (float d = start; d <= b; d += s.lampSpacing)
        {
            for (int pair = 0; pair < (s.staggered ? 1 : 2); pair++)
            {
                int thisSide = s.staggered ? side : (pair == 0 ? 1 : -1);
                Frame(span, d, out Vector3 centre, out Vector3 lateral);
                Vector3 local = centre + lateral * (offset * thisSide);
                Vector3 world = m_Network.transform.TransformPoint(local);
                Vector3 facing = m_Network.transform.TransformDirection(-lateral * thisSide); // arm (+Z) over the road
                // The pole stands on the sidewalk: its top is the kerb height above the road.
                float sidewalk = m_Network.transform.TransformPoint(centre + Vector3.up * profile.kerbHeight).y;
                if (!placer.Ground(world, Footprint(world, facing, 0.35f, 0.35f), sidewalk - 0.07f, out float y))
                {
                    SkippedForPits++;
                    continue;
                }
                GameObject lamp = placer.Spawn(s.lampPrefab, parent, new Vector3(world.x, y, world.z), Quaternion.LookRotation(facing, Vector3.up));
                int i = lampIndex++;
                bool lit = i % Mathf.Max(1, s.lightEvery) == 0;
                // The lit lamps take the colours in turn. Counting every lamp instead ties colour to the same parity
                // as Light Every, so with two colours and every second lamp lit, one colour never lit at all.
                int colour = lit ? LitLampCount : i;
                foreach (Light l in lamp.GetComponentsInChildren<Light>(true))
                {
                    if (s.colourBySide) l.color = thisSide < 0 ? s.leftColour : s.rightColour;
                    else if (s.lampColours.Length > 0) l.color = s.lampColours[colour % s.lampColours.Length];
                    l.enabled = lit;
                    Record(l);
                }
                if (lit) LitLampCount++;
                LampCount++;
            }
            if (s.staggered) side = -side;
        }
    }

    private void PlaceCars(RoadMeshBuilder.RoadSpan span, Placer placer, Transform parent, System.Random rng)
    {
        RoadPropSettings s = m_Settings;
        if (span.half * 2f < s.minRoadWidth) return;
        float density = span.road.customCarDensity ? span.road.carDensity : s.carDensity;
        if (density <= 0f) return;
        float a = span.from + Clearance(span.start, s.carEndClearance), b = span.to - Clearance(span.end, s.carEndClearance);
        float total = 0f;
        foreach (WeightedPrefab w in s.carPrefabs) if (w.prefab != null) total += w.weight;
        if (total <= 0f) return;

        foreach (int side in new[] { 1, -1 })
        {
            float d = a + (float)rng.NextDouble() * 4f;
            while (true)
            {
                GameObject prefab = Pick(rng, total);
                Vector3 size = placer.Size(prefab);
                float gap = Mathf.Lerp(s.carGap.x, s.carGap.y, (float)rng.NextDouble());
                float slot = size.z + gap;
                if (d + size.z > b) break;
                // Chance per slot that gives `density` cars per 100 m on average.
                if (rng.NextDouble() < Mathf.Clamp01(density / 100f * slot))
                {
                    float along = d + size.z * 0.5f;
                    Frame(span, along, out Vector3 centre, out Vector3 lateral);
                    float offset = span.half - s.kerbGap - size.x * 0.5f - (float)rng.NextDouble() * 0.15f;
                    Vector3 world = m_Network.transform.TransformPoint(centre + lateral * (offset * side));
                    // Right of the road's direction faces along it, left against it.
                    Vector3 forward = m_Network.transform.TransformDirection(Along(span, along) * side);
                    forward = Quaternion.AngleAxis((float)(rng.NextDouble() * 4.0 - 2.0), Vector3.up) * forward;
                    float road = m_Network.transform.TransformPoint(centre).y;
                    if (placer.Ground(world, Footprint(world, forward, size.x * 0.5f, size.z * 0.5f), road - 0.3f, out _,
                                      out Vector3[] corners))
                    {
                        // Sit on the plane through the four corners under the car: pitched up or down a ramp and
                        // rolled with any cross-fall. Footprint order: centre, front right, front left, back right,
                        // back left.
                        Vector3 front = (corners[1] + corners[2]) * 0.5f, back = (corners[3] + corners[4]) * 0.5f;
                        Vector3 rightSide = (corners[1] + corners[3]) * 0.5f, leftSide = (corners[2] + corners[4]) * 0.5f;
                        Vector3 length = front - back, across = rightSide - leftSide;
                        Vector3 up = Vector3.Cross(length, across).normalized;
                        if (up.y < 0.5f) up = Vector3.up; // a bad hit: stay level rather than tip over
                        Vector3 rest = (corners[1] + corners[2] + corners[3] + corners[4]) * 0.25f;
                        placer.Spawn(prefab, parent, rest, Quaternion.LookRotation(length, up));
                        CarCount++;
                    }
                    else SkippedForPits++;
                    d += slot;
                }
                else d += slot;
            }
        }
    }

    private GameObject Pick(System.Random rng, float total)
    {
        double r = rng.NextDouble() * total;
        foreach (WeightedPrefab w in m_Settings.carPrefabs)
        {
            if (w.prefab == null) continue;
            r -= w.weight;
            if (r <= 0) return w.prefab;
        }
        foreach (WeightedPrefab w in m_Settings.carPrefabs) if (w.prefab != null) return w.prefab;
        return null;
    }

    private static float Clearance(RoadMeshBuilder.RoadEnd end, float clearance) =>
        end == RoadMeshBuilder.RoadEnd.Through ? 0f : clearance;

    private static void Frame(RoadMeshBuilder.RoadSpan span, float d, out Vector3 centre, out Vector3 lateral)
    {
        float t = span.curve.TAt(d);
        centre = span.curve.Position(t);
        lateral = RoadMeshBuilder.Lateral(span.curve.Tangent(t), Vector3.right);
    }

    private static Vector3 Along(RoadMeshBuilder.RoadSpan span, float d)
    {
        Vector3 t = span.curve.Tangent(span.curve.TAt(d));
        t.y = 0f;
        return t.normalized;
    }

    /// <summary>The corners and centre of a footprint, half-sizes across and along <paramref name="forward"/>.</summary>
    private static Vector3[] Footprint(Vector3 centre, Vector3 forward, float halfWidth, float halfLength)
    {
        forward.y = 0f;
        forward.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        return new[]
        {
            centre,
            centre + forward * halfLength + right * halfWidth, centre + forward * halfLength - right * halfWidth,
            centre - forward * halfLength + right * halfWidth, centre - forward * halfLength - right * halfWidth,
        };
    }

    // ------------------------------------------------------------------ helpers

    private Transform Group(string groupName)
    {
        Transform t = transform.Find(groupName);
        if (t != null) return t;
        var go = new GameObject(groupName);
        go.transform.SetParent(transform, false);
        return go.transform;
    }

    private static void Clear(Transform group)
    {
        for (int i = group.childCount - 1; i >= 0; i--)
        {
            GameObject child = group.GetChild(i).gameObject;
            if (Application.isPlaying) Destroy(child);
            else DestroyImmediate(child);
        }
    }

    /// <summary>Keeps a script change to a prefab instance as an override, so it survives saving.</summary>
    private static void Record(UnityEngine.Object o)
    {
#if UNITY_EDITOR
        if (!Application.isPlaying) PrefabUtility.RecordPrefabInstancePropertyModifications(o);
#endif
    }

    private static int Hash(int a, int b, int c)
    {
        unchecked
        {
            int h = (int)2166136261;
            h = (h ^ a) * 16777619;
            h = (h ^ b) * 16777619;
            h = (h ^ c) * 16777619;
            return h;
        }
    }

    /// <summary>Everything the placement depends on, so regeneration can be skipped when none of it changed.</summary>
    public string Signature()
    {
        if (m_Network == null) return "";
        var sb = new StringBuilder(JsonUtility.ToJson(m_Settings));
        sb.Append(JsonUtility.ToJson(m_Network.Profile));
        sb.Append(m_Network.transform.localToWorldMatrix);
        foreach (RoadMeshBuilder.RoadSpan span in m_Network.Spans)
            sb.Append('|').Append(span.road.id).Append(',').Append(span.from.ToString("F3")).Append(',').Append(span.to.ToString("F3"))
              .Append(',').Append(span.half).Append(',').Append(span.start).Append(',').Append(span.end)
              .Append(',').Append(span.curve.Position(0f)).Append(span.curve.Position(0.5f)).Append(span.curve.Position(1f))
              .Append(',').Append(span.road.customCarDensity).Append(span.road.carDensity).Append(',').Append(span.road.propSeed);
        foreach (RoadPit pit in FindObjectsByType<RoadPit>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (pit.gameObject.scene != gameObject.scene || !pit.enabled || !pit.IsCuttable) continue;
            sb.Append("|pit");
            foreach (Vector3 p in pit.WorldPoints()) sb.Append(p.ToString("F2"));
        }
        // Short and stable: FNV-1a over the text.
        ulong h = 14695981039346656037UL;
        foreach (char ch in sb.ToString()) { h ^= ch; h *= 1099511628211UL; }
        return h.ToString("x16");
    }

    /// <summary>Ground and pit tests and spawning for one generation.</summary>
    private sealed class Placer
    {
        private readonly RoadProps m_Owner;
        private readonly List<Collider> m_Road = new();
        private readonly List<List<Vector2>> m_Pits = new();
        private readonly Dictionary<GameObject, Vector3> m_Sizes = new();

        public Placer(RoadProps owner)
        {
            m_Owner = owner;
            // The road surface: the city build's exported road chunks if there are any (they have the pits cut
            // out), else the network's own collider.
            foreach (CityGenerated root in FindObjectsByType<CityGenerated>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (root.gameObject.scene != owner.gameObject.scene) continue;
                foreach (Collider c in root.GetComponentsInChildren<Collider>())
                    if (!c.isTrigger && c.name.StartsWith("RD_")) m_Road.Add(c);
            }
            if (m_Road.Count == 0 && owner.m_Network.TryGetComponent(out MeshCollider own)) m_Road.Add(own);
            foreach (RoadPit pit in FindObjectsByType<RoadPit>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (pit.gameObject.scene != owner.gameObject.scene || !pit.enabled || !pit.IsCuttable) continue;
                var poly = new List<Vector2>();
                foreach (Vector3 p in pit.WorldPoints()) poly.Add(new Vector2(p.x, p.z));
                m_Pits.Add(poly);
            }
        }

        /// <summary>
        /// The road surface height under <paramref name="footprint"/>[0], if every footprint point is clear of the
        /// pits and over the road, and the surface there is at least <paramref name="minY"/> (a lamp needs sidewalk).
        /// </summary>
        public bool Ground(Vector3 centre, Vector3[] footprint, float minY, out float y) =>
            Ground(centre, footprint, minY, out y, out _);

        /// <summary>As above, also giving each footprint point with the surface height under it.</summary>
        public bool Ground(Vector3 centre, Vector3[] footprint, float minY, out float y, out Vector3[] onSurface)
        {
            y = 0f;
            onSurface = new Vector3[footprint.Length];
            float margin = m_Owner.m_Settings.pitMargin;
            for (int i = 0; i < footprint.Length; i++)
            {
                Vector3 p = footprint[i];
                if (InPit(new Vector2(p.x, p.z), margin)) return false;
                if (!Down(p, out float h)) return false;
                if (p == centre) y = h;
                onSurface[i] = new Vector3(p.x, h, p.z);
            }
            return y >= minY;
        }

        private bool Down(Vector3 p, out float y)
        {
            y = 0f;
            var ray = new Ray(new Vector3(p.x, p.y + 4f, p.z), Vector3.down);
            float best = float.MaxValue;
            foreach (Collider c in m_Road)
                if (c.Raycast(ray, out RaycastHit hit, 10f) && hit.distance < best)
                {
                    best = hit.distance;
                    y = hit.point.y;
                }
            return best < float.MaxValue;
        }

        /// <summary>Inside an odd number of pit outlines (a pit drawn inside another is an island), or within the margin of one.</summary>
        private bool InPit(Vector2 p, float margin)
        {
            int inside = 0;
            foreach (List<Vector2> poly in m_Pits)
                if (Contains(poly, p)) inside++;
            if (inside % 2 == 1) return true;
            if (margin <= 0f) return false;
            foreach (List<Vector2> poly in m_Pits)
                for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                    if (DistanceToSegment(p, poly[j], poly[i]) < margin) return true;
            return false;
        }

        private static bool Contains(List<Vector2> poly, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                if ((poly[i].y > p.y) != (poly[j].y > p.y) &&
                    p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x)
                    inside = !inside;
            return inside;
        }

        private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
            return Vector2.Distance(p, a + ab * t);
        }

        /// <summary>The prefab's local size (x across, z along), from its meshes.</summary>
        public Vector3 Size(GameObject prefab)
        {
            if (m_Sizes.TryGetValue(prefab, out Vector3 size)) return size;
            Bounds b = default;
            bool any = false;
            Matrix4x4 toRoot = prefab.transform.worldToLocalMatrix;
            foreach (MeshFilter mf in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                Bounds mb = mf.sharedMesh.bounds;
                Matrix4x4 m = toRoot * mf.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = m.MultiplyPoint3x4(corner);
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; }
                    else b.Encapsulate(p);
                }
            }
            size = any ? b.size : new Vector3(2f, 1.5f, 4.5f);
            m_Sizes[prefab] = size;
            return size;
        }

        public GameObject Spawn(GameObject prefab, Transform parent, Vector3 position, Quaternion rotation)
        {
            GameObject go;
#if UNITY_EDITOR
            if (!Application.isPlaying) go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            else
#endif
                go = Instantiate(prefab, parent);
            go.transform.SetPositionAndRotation(position, rotation);
            RoadPropSettings s = m_Owner.m_Settings;
            if (s.swapFrom != null && s.swapTo != null)
                foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                {
                    Material[] mats = r.sharedMaterials;
                    bool changed = false;
                    for (int i = 0; i < mats.Length; i++)
                        if (mats[i] == s.swapFrom) { mats[i] = s.swapTo; changed = true; }
                    if (!changed) continue;
                    r.sharedMaterials = mats;
                    Record(r);
                }
            return go;
        }
    }
}
