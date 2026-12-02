using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Shows a road network's own live mesh (the prototype, at the current profile) in place of the city pipeline's
/// exported road, so a profile change such as Spacing can be judged before running a city build.
///
/// <para>
/// Nothing it does is saved: the exported road chunks' renderers get <see cref="Renderer.forceRenderingOff"/> (not
/// serialized; Scene and Game view), and the prototype is drawn by a temporary HideAndDontSave object carrying a copy of the network's mesh with the
/// scene's road pits cut into it. It turns itself off before a domain reload, entering Play mode and closing the scene.
/// </para>
/// </summary>
[InitializeOnLoad]
internal static class RoadPrototypePreview
{
    private static RoadNetwork s_Network;
    private static GameObject s_Preview;
    private static Mesh s_Mesh;
    private static readonly List<Renderer> s_Hidden = new();

    public static bool IsOn => s_Network != null && s_Preview != null;
    public static bool IsOnFor(RoadNetwork network) => IsOn && s_Network == network;

    /// <summary>Raised when the preview turns on or off.</summary>
    public static event System.Action Changed;

    static RoadPrototypePreview()
    {
        AssemblyReloadEvents.beforeAssemblyReload += Stop;
        EditorApplication.playModeStateChanged += state =>
        {
            if (state == PlayModeStateChange.ExitingEditMode) Stop();
        };
        EditorSceneManager.sceneClosing += (scene, _) =>
        {
            if (s_Network != null && s_Network.gameObject.scene == scene) Stop();
        };
    }

    /// <summary>The scene's exported road chunks: top-level "RD_" objects under a <see cref="CityGenerated"/> root.</summary>
    public static List<GameObject> GeneratedRoads(RoadNetwork network)
    {
        var list = new List<GameObject>();
        foreach (CityGenerated root in Object.FindObjectsByType<CityGenerated>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (root.gameObject.scene != network.gameObject.scene) continue;
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
                if (child.name.StartsWith("RD_") && (child.parent == null || !child.parent.name.StartsWith("RD_")))
                    list.Add(child.gameObject);
        }
        return list;
    }

    public static void Toggle(RoadNetwork network)
    {
        if (IsOnFor(network)) Stop();
        else Start(network);
    }

    public static void Start(RoadNetwork network)
    {
        Stop();
        s_Network = network;
        // forceRenderingOff is never serialized, so this can't end up in the scene or as a prefab override.
        foreach (GameObject go in GeneratedRoads(network))
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                if (!r.forceRenderingOff)
                {
                    r.forceRenderingOff = true;
                    s_Hidden.Add(r);
                }

        s_Preview = new GameObject("Road Prototype Preview") { hideFlags = HideFlags.HideAndDontSave };
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(s_Preview, network.gameObject.scene);
        s_Preview.AddComponent<MeshFilter>();
        var renderer = s_Preview.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = network.GetComponent<MeshRenderer>().sharedMaterials;
        network.Rebuilt += Refresh;
        Refresh();
        SceneView.RepaintAll();
        Changed?.Invoke();
    }

    public static void Stop()
    {
        if (s_Network != null) s_Network.Rebuilt -= Refresh;
        foreach (Renderer r in s_Hidden)
            if (r != null) r.forceRenderingOff = false;
        s_Hidden.Clear();
        if (s_Preview != null) Object.DestroyImmediate(s_Preview);
        if (s_Mesh != null) Object.DestroyImmediate(s_Mesh);
        bool was = s_Network != null;
        s_Network = null;
        s_Preview = null;
        s_Mesh = null;
        if (!was) return;
        SceneView.RepaintAll();
        Changed?.Invoke();
    }

    /// <summary>Copies the network's current mesh into the preview and cuts the pits out of it.</summary>
    private static void Refresh()
    {
        if (s_Network == null || s_Preview == null) { Stop(); return; }
        Mesh source = s_Network.GetComponent<MeshFilter>().sharedMesh;
        if (source == null) return;
        if (s_Mesh != null) Object.DestroyImmediate(s_Mesh);
        s_Mesh = Object.Instantiate(source);
        s_Mesh.name = "Road Prototype Preview";
        s_Mesh.hideFlags = HideFlags.HideAndDontSave;
        Transform t = s_Network.transform;
        s_Preview.transform.SetPositionAndRotation(t.position, t.rotation);
        s_Preview.transform.localScale = t.lossyScale;
        RoadPit.CutInto(s_Network.gameObject.scene, s_Mesh, t.localToWorldMatrix);
        s_Preview.GetComponent<MeshFilter>().sharedMesh = s_Mesh;
    }
}
