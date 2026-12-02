using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>Road Fence Inspector: stats, Bake, then the settings. Styled like the road network's.</summary>
[CustomEditor(typeof(RoadFence))]
internal sealed class RoadFenceEditor : Editor
{
    private Label m_Loops, m_Poles, m_Length, m_Wall;

    private RoadFence Fence => (RoadFence)target;

    /// <summary>Adds a "Road Fence" child to <paramref name="network"/> (an Undo step) and bakes it.</summary>
    internal static RoadFence AddTo(RoadNetwork network)
    {
        var go = new GameObject("Road Fence");
        Undo.RegisterCreatedObjectUndo(go, "Add Road Fence");
        go.transform.SetParent(network.transform, false);
        var fence = go.AddComponent<RoadFence>(); // Reset picks the network, materials and the Boundary layer
        fence.Bake();
        return fence;
    }

    public override VisualElement CreateInspectorGUI()
    {
        VisualElement root = RoadNetworkEditor.StyledRoot();
        VisualElement card = RoadNetworkEditor.Card();
        VisualElement title = RoadNetworkEditor.Row();
        title.Add(RoadNetworkEditor.Text("Road Fence", "rn-title"));
        title.Add(RoadNetworkEditor.Spacer());
        Button roads = RoadNetworkEditor.Btn("Roads", "Select the road network this fence encloses.", () =>
        {
            if (Fence.Network != null) Selection.activeGameObject = Fence.Network.gameObject;
        }, "rn-btn--small");
        roads.style.marginRight = 0;
        title.Add(roads);
        card.Add(title);

        var stats = new VisualElement();
        stats.AddToClassList("rn-stats");
        stats.Add(RoadNetworkEditor.Stat("LOOPS", out m_Loops));
        stats.Add(RoadNetworkEditor.Stat("POLES", out m_Poles));
        stats.Add(RoadNetworkEditor.Stat("LENGTH", out m_Length));
        stats.Add(RoadNetworkEditor.Stat("WALL TOP", out m_Wall));
        stats[stats.childCount - 1].AddToClassList("rn-stat--last");
        card.Add(stats);

        Button bake = RoadNetworkEditor.Btn("Bake", "Trace the path again from the roads, re-measure the tallest building " +
                                            "for the wall, and rebuild. It also bakes by itself when the roads change.", () =>
        {
            Undo.RecordObject(Fence, "Bake Road Fence");
            Fence.Bake();
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(Fence.gameObject.scene);
        }, "rn-btn--primary", "rn-btn--grow");
        bake.style.marginRight = 0;
        card.Add(bake);
        card.Add(RoadNetworkEditor.Tip("The fence is visual; the Wall child is the invisible collider, on the Wall Layer " +
                                       "(Boundary: the player collides with it, the camera doesn't)."));
        root.Add(card);

        root.Add(new PropertyField(serializedObject.FindProperty("m_Settings"), "Settings"));
        root.Add(new PropertyField(serializedObject.FindProperty("m_FenceMaterial"), "Fence Material"));
        root.Add(new PropertyField(serializedObject.FindProperty("m_PoleMaterial"), "Pole Material"));
        root.Add(new PropertyField(serializedObject.FindProperty("m_EmitterMaterial"), "Emitter Material"));
        root.Add(new PropertyField(serializedObject.FindProperty("m_AutoUpdate"), "Auto Update"));
        root.Add(new PropertyField(serializedObject.FindProperty("m_Network"), "Network"));
        serializedObject.FindProperty("m_Settings").isExpanded = true;

        Show();
        Fence.Built += Show;
        root.RegisterCallback<DetachFromPanelEvent>(_ =>
        {
            if (target != null) Fence.Built -= Show;
        });
        return root;
    }

    private void Show()
    {
        if (m_Loops == null || target == null) return;
        m_Loops.text = Fence.LoopCount.ToString();
        m_Poles.text = Fence.PoleCount.ToString();
        m_Length.text = $"{Fence.Length:0} m";
        m_Wall.text = $"{Fence.WallTop:0.#} m";
    }
}
