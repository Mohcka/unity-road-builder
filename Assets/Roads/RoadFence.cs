using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

[Serializable]
public class RoadFenceSettings
{
    [Tooltip("How far outside the paved area (sidewalk outer edges, plazas, dead ends) the fence runs.")]
    [Min(0.5f)] public float offset = 4f;
    [Tooltip("Visible fence height.")]
    [Min(0.5f)] public float height = 4f;
    [Tooltip("How far the fence reaches below the road level, so it meets uneven ground.")]
    [Min(0f)] public float sink = 0.3f;

    [Header("Wall (invisible collider)")]
    [Tooltip("Above the tallest building in the scene (measured when the path is baked).")]
    [Min(0f)] public float wallAboveBuildings = 4f;
    [Tooltip("Layer for the invisible wall. Pick one the camera's obstruction mask ignores so the camera isn't pushed.")]
    public int wallLayer;

    [Header("Poles")]
    public bool poles = true;
    [Tooltip("Turns sharper than this (degrees) get a pole.")]
    [Range(5f, 120f)] public float cornerAngle = 30f;
    [Min(0.02f)] public float poleRadius = 0.16f;
    [Tooltip("How far the poles stand above the fence.")]
    [Min(0f)] public float poleExtra = 0.4f;

    [Header("Path")]
    [Tooltip("Raster cell size for tracing the path. Smaller is more exact and slower to bake.")]
    [Range(0.25f, 2f)] public float cell = 0.5f;
    [Tooltip("How far the fence may stray from the traced line when it's simplified.")]
    [Range(0f, 0.5f)] public float simplify = 0.08f;
}

/// <summary>
/// An add-on for a <see cref="RoadNetwork"/>: a force field fence a set distance outside everything paved, closing
/// the play area. It runs straight through buildings; the Force Field shader lights up wherever geometry crosses it.
/// A pole stands at every corner, and an invisible wall well above the tallest building stops the player.
///
/// <para>
/// The path (traced by <see cref="RoadFenceBuilder"/>), the corners and the wall height are baked in the editor
/// whenever the roads change and saved with the scene; loading only builds the meshes from them (never saved).
/// </para>
/// </summary>
[ExecuteAlways, DisallowMultipleComponent]
public class RoadFence : MonoBehaviour
{
    [Serializable]
    private class Loop
    {
        public List<Vector3> points = new();
    }

    [SerializeField] private RoadNetwork m_Network;
    [SerializeField] private RoadFenceSettings m_Settings = new();
    [SerializeField] private Material m_FenceMaterial;
    [SerializeField] private Material m_PoleMaterial;
    [SerializeField] private Material m_EmitterMaterial;
    [Tooltip("Re-bake the path when the roads change. Off: only from the Bake button.")]
    [SerializeField] private bool m_AutoUpdate = true;

    // Baked (in network space).
    [SerializeField, HideInInspector] private List<Loop> m_Loops = new();
    [SerializeField, HideInInspector] private List<Vector3> m_Corners = new();
    [SerializeField, HideInInspector] private float m_WallTop;
    [SerializeField, HideInInspector] private string m_Signature;

    private Mesh m_FenceMesh, m_PoleMesh, m_WallMesh;

    public RoadNetwork Network => m_Network;
    public RoadFenceSettings Settings => m_Settings;
    public int LoopCount => m_Loops.Count;
    public int PoleCount => m_Corners.Count;
    public float WallTop => m_WallTop;
    public float Length { get; private set; }

    public event Action Built;

    private void OnEnable()
    {
        if (m_Network == null) m_Network = GetComponentInParent<RoadNetwork>();
        BuildMeshes();
#if UNITY_EDITOR
        if (m_Network != null) m_Network.Rebuilt += RequestBake;
        EditorApplication.update += EditorUpdate;
#endif
    }

    private void OnDisable()
    {
#if UNITY_EDITOR
        if (m_Network != null) m_Network.Rebuilt -= RequestBake;
        EditorApplication.update -= EditorUpdate;
#endif
    }

    private void OnDestroy()
    {
        foreach (Mesh m in new[] { m_FenceMesh, m_PoleMesh, m_WallMesh })
        {
            if (m == null) continue;
            if (Application.isPlaying) Destroy(m);
            else DestroyImmediate(m);
        }
    }

#if UNITY_EDITOR
    private double m_DirtySince = -1;

    private void Reset()
    {
        m_Network = GetComponentInParent<RoadNetwork>();
        m_FenceMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/_My/Materials/Force Field.mat");
        m_PoleMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/_My/Materials/Force Field Pole.mat");
        m_EmitterMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/_My/Materials/Force Field Emitter.mat");
        int boundary = LayerMask.NameToLayer("Boundary");
        m_Settings.wallLayer = boundary >= 0 ? boundary : 0;
    }

    private void OnValidate()
    {
        EditorApplication.delayCall += () =>
        {
            if (this == null) return;
            RequestBake();
            BuildMeshes();
        };
    }

    public void RequestBake()
    {
        if (!m_AutoUpdate || Application.isPlaying) return;
        m_DirtySince = EditorApplication.timeSinceStartup;
    }

    private void EditorUpdate()
    {
        if (m_DirtySince < 0 || this == null) return;
        if (EditorApplication.timeSinceStartup - m_DirtySince < 0.4 || GUIUtility.hotControl != 0) return;
        if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
        m_DirtySince = -1;
        if (m_Network == null || m_Network.Frontage.Count == 0 || Signature() == m_Signature) return;
        Bake();
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
    }
#endif

    /// <summary>Traces the path again from the network, measures the tallest building, and rebuilds the meshes.</summary>
    public void Bake()
    {
        if (m_Network == null) m_Network = GetComponentInParent<RoadNetwork>();
        if (m_Network == null) return;
        if (m_Network.Frontage.Count == 0) m_Network.Rebuild();
        RoadFenceSettings s = m_Settings;
        RoadFenceBuilder.Path path = RoadFenceBuilder.Build(m_Network, s.offset, s.cell, s.cornerAngle, s.simplify, Occluders());
        m_Loops.Clear();
        foreach (List<Vector3> loop in path.loops) m_Loops.Add(new Loop { points = loop });
        m_Corners = path.corners;
        m_WallTop = TallestBuilding() + s.wallAboveBuildings;
        m_Signature = Signature();
        BuildMeshes();
    }

    /// <summary>The highest point of any building in the scene (city build chunks and Road Blocks), world Y.</summary>
    private float TallestBuilding()
    {
        float top = m_Network.transform.position.y + 20f;
        foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (r.gameObject.scene != gameObject.scene) continue;
            bool building = r.name.Contains("BLD_") || (r.GetComponentInParent<RoadBlocks>() != null && r.name == "Buildings");
            if (building) top = Mathf.Max(top, r.bounds.max.y);
        }
        return top;
    }

    /// <summary>The enabled fence occluders in this scene.</summary>
    private List<RoadFenceOccluder> Occluders()
    {
        var list = new List<RoadFenceOccluder>();
        foreach (RoadFenceOccluder o in FindObjectsByType<RoadFenceOccluder>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (o.gameObject.scene == gameObject.scene && o.isActiveAndEnabled) list.Add(o);
        return list;
    }

    private string Signature()
    {
        var sb = new System.Text.StringBuilder(JsonUtility.ToJson(m_Settings));
        foreach (RoadFenceOccluder o in Occluders()) sb.Append(o.Signature());
        sb.Append(m_Network.transform.localToWorldMatrix);
        foreach (List<Vector3> line in m_Network.Frontage)
        {
            sb.Append('|').Append(line.Count);
            if (line.Count > 0) sb.Append(line[0].ToString("F2")).Append(line[^1].ToString("F2")).Append(line[line.Count / 2].ToString("F2"));
        }
        ulong h = 14695981039346656037UL;
        foreach (char ch in sb.ToString()) { h ^= ch; h *= 1099511628211UL; }
        return h.ToString("x16");
    }

    // ------------------------------------------------------------------ meshes

    /// <summary>Builds the fence, pole and wall meshes from the baked path (cheap; runs on load).</summary>
    public void BuildMeshes()
    {
        if (m_Network == null) return;
        RoadFenceSettings s = m_Settings;
        Matrix4x4 toLocal = transform.worldToLocalMatrix * m_Network.transform.localToWorldMatrix;
        float wallTopLocal = transform.InverseTransformPoint(new Vector3(0f, m_WallTop, 0f)).y;

        // Fence: a vertical strip per loop; uv.x metres along, uv.y 0..1 up (the shader's hexagon lattice).
        var fv = new List<Vector3>();
        var fn = new List<Vector3>();
        var fu = new List<Vector2>();
        var ft = new List<int>();
        // Wall: the same path, bottom well below the road to above the buildings, both windings (casts from either side).
        var wv = new List<Vector3>();
        var wt = new List<int>();
        float length = 0f;
        foreach (Loop loop in m_Loops)
        {
            List<Vector3> pts = loop.points;
            int n = pts.Count;
            if (n < 2) continue;
            float along = 0f;
            int fFirst = fv.Count, wFirst = wv.Count;
            for (int i = 0; i <= n; i++)
            {
                Vector3 p = toLocal.MultiplyPoint3x4(pts[i % n]);
                if (i > 0) along += Vector3.Distance(new Vector3(p.x, 0f, p.z), Flat3(toLocal.MultiplyPoint3x4(pts[i - 1])));
                Vector3 prev = toLocal.MultiplyPoint3x4(pts[(i + n - 1) % n]), next = toLocal.MultiplyPoint3x4(pts[(i + 1) % n]);
                Vector3 dir = next - prev;
                dir.y = 0f;
                Vector3 normal = dir.sqrMagnitude > 1e-8f ? Vector3.Cross(Vector3.up, dir.normalized) : Vector3.right;
                Vector3 bottom = p - Vector3.up * s.sink;
                fv.Add(bottom);
                fv.Add(bottom + Vector3.up * (s.height + s.sink));
                fn.Add(normal);
                fn.Add(normal);
                fu.Add(new Vector2(along, -s.sink / s.height));
                fu.Add(new Vector2(along, 1f));
                wv.Add(p - Vector3.up * 3f);
                wv.Add(new Vector3(p.x, Mathf.Max(wallTopLocal, p.y + s.height), p.z));
            }
            length += along;
            for (int i = 0; i < n; i++)
            {
                int a = fFirst + i * 2;
                ft.Add(a); ft.Add(a + 1); ft.Add(a + 2);
                ft.Add(a + 2); ft.Add(a + 1); ft.Add(a + 3);
                int b = wFirst + i * 2;
                wt.Add(b); wt.Add(b + 1); wt.Add(b + 2);
                wt.Add(b + 2); wt.Add(b + 1); wt.Add(b + 3);
                wt.Add(b); wt.Add(b + 2); wt.Add(b + 1);
                wt.Add(b + 2); wt.Add(b + 3); wt.Add(b + 1);
            }
        }
        Length = length;

        MeshFilter fence = Part("Fence", ref m_FenceMesh, "Road Fence");
        m_FenceMesh.Clear();
        m_FenceMesh.indexFormat = fv.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        m_FenceMesh.SetVertices(fv);
        m_FenceMesh.SetNormals(fn);
        m_FenceMesh.SetUVs(0, fu);
        m_FenceMesh.SetTriangles(ft, 0);
        m_FenceMesh.RecalculateBounds();
        var fenceRenderer = fence.GetComponent<MeshRenderer>();
        fenceRenderer.sharedMaterial = m_FenceMaterial;
        fenceRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        fenceRenderer.receiveShadows = false;
        if (m_FenceMaterial != null && m_FenceMaterial.HasProperty("_Height")) m_FenceMaterial.SetFloat("_Height", s.height);

        // Poles: an octagonal post per corner, dark metal with a glowing emitter strip up the side facing out.
        MeshFilter poles = Part("Poles", ref m_PoleMesh, "Road Fence Poles");
        BuildPoles(toLocal);
        var poleRenderer = poles.GetComponent<MeshRenderer>();
        poleRenderer.sharedMaterials = new[] { m_PoleMaterial, m_EmitterMaterial };
        poles.gameObject.SetActive(s.poles);

        MeshFilter wall = Part("Wall", ref m_WallMesh, "Road Fence Wall", collider: true);
        m_WallMesh.Clear();
        m_WallMesh.indexFormat = wv.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        m_WallMesh.SetVertices(wv);
        m_WallMesh.SetTriangles(wt, 0);
        m_WallMesh.RecalculateBounds();
        wall.gameObject.layer = s.wallLayer;
        var wallCollider = wall.GetComponent<MeshCollider>();
        wallCollider.sharedMesh = null;
        wallCollider.sharedMesh = m_WallMesh;

        Built?.Invoke();
    }

    private void BuildPoles(Matrix4x4 toLocal)
    {
        RoadFenceSettings s = m_Settings;
        const int sides = 8;
        var v = new List<Vector3>();
        var n = new List<Vector3>();
        var body = new List<int>();
        var glow = new List<int>();
        foreach (Vector3 corner in m_Corners)
        {
            Vector3 c = toLocal.MultiplyPoint3x4(corner);
            float bottom = c.y - s.sink, top = c.y + s.height + s.poleExtra;
            float r = s.poleRadius;
            // Body: sides from bottom to top, plus a cap.
            for (int i = 0; i < sides; i++)
            {
                float a0 = i * Mathf.PI * 2f / sides, a1 = (i + 1) * Mathf.PI * 2f / sides;
                Vector3 d0 = new(Mathf.Cos(a0), 0f, Mathf.Sin(a0)), d1 = new(Mathf.Cos(a1), 0f, Mathf.Sin(a1));
                Vector3 normal = ((d0 + d1) * 0.5f).normalized;
                int k = v.Count;
                v.Add(c + d0 * r + Vector3.up * (bottom - c.y)); v.Add(c + d1 * r + Vector3.up * (bottom - c.y));
                v.Add(c + d0 * r + Vector3.up * (top - c.y)); v.Add(c + d1 * r + Vector3.up * (top - c.y));
                n.Add(normal); n.Add(normal); n.Add(normal); n.Add(normal);
                body.Add(k); body.Add(k + 2); body.Add(k + 1);
                body.Add(k + 1); body.Add(k + 2); body.Add(k + 3);

                // Emitter strips just proud of every other side, from just above the ground to near the top.
                if (i % 2 != 0) continue;
                float lo = bottom + s.sink + 0.15f, hi = top - 0.15f;
                Vector3 out0 = c + d0 * (r + 0.012f), out1 = c + d1 * (r + 0.012f);
                Vector3 mid0 = Vector3.Lerp(out0, out1, 0.3f), mid1 = Vector3.Lerp(out0, out1, 0.7f);
                int g = v.Count;
                v.Add(new Vector3(mid0.x, lo, mid0.z)); v.Add(new Vector3(mid1.x, lo, mid1.z));
                v.Add(new Vector3(mid0.x, hi, mid0.z)); v.Add(new Vector3(mid1.x, hi, mid1.z));
                n.Add(normal); n.Add(normal); n.Add(normal); n.Add(normal);
                glow.Add(g); glow.Add(g + 2); glow.Add(g + 1);
                glow.Add(g + 1); glow.Add(g + 2); glow.Add(g + 3);
            }
            // Cap: glowing.
            int centre = v.Count;
            v.Add(new Vector3(c.x, top, c.z));
            n.Add(Vector3.up);
            for (int i = 0; i < sides; i++)
            {
                float a = i * Mathf.PI * 2f / sides;
                v.Add(new Vector3(c.x + Mathf.Cos(a) * r, top, c.z + Mathf.Sin(a) * r));
                n.Add(Vector3.up);
            }
            for (int i = 0; i < sides; i++)
            {
                glow.Add(centre); glow.Add(centre + 1 + (i + 1) % sides); glow.Add(centre + 1 + i);
            }
        }
        m_PoleMesh.Clear();
        m_PoleMesh.indexFormat = v.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        m_PoleMesh.SetVertices(v);
        m_PoleMesh.SetNormals(n);
        m_PoleMesh.subMeshCount = 2;
        m_PoleMesh.SetTriangles(body, 0);
        m_PoleMesh.SetTriangles(glow, 1);
        m_PoleMesh.RecalculateBounds();
    }

    private static Vector3 Flat3(Vector3 v) => new(v.x, 0f, v.z);

    /// <summary>The named child with a mesh and renderer (or a collider instead), created if missing.</summary>
    private MeshFilter Part(string partName, ref Mesh mesh, string meshName, bool collider = false)
    {
        Transform child = transform.Find(partName);
        if (child == null)
        {
            child = new GameObject(partName).transform;
            child.SetParent(transform, false);
        }
        if (mesh == null) mesh = new Mesh { name = meshName, hideFlags = HideFlags.DontSave };
        if (!child.TryGetComponent(out MeshFilter mf)) mf = child.gameObject.AddComponent<MeshFilter>();
        mf.sharedMesh = mesh;
        if (collider)
        {
            if (!child.TryGetComponent(out MeshCollider _)) child.gameObject.AddComponent<MeshCollider>();
        }
        else if (!child.TryGetComponent(out MeshRenderer _)) child.gameObject.AddComponent<MeshRenderer>();
        return mf;
    }
}
