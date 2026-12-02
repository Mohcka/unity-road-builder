using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// Road Props Inspector: counts, Regenerate and New Seed, then the settings. Styled like the road network's
/// (RoadNetworkEditor.uss).
/// </summary>
[CustomEditor(typeof(RoadProps))]
internal sealed class RoadPropsEditor : Editor
{
    private Label m_Lamps, m_Lit, m_Cars, m_Skipped;

    private RoadProps Props => (RoadProps)target;

    public override VisualElement CreateInspectorGUI()
    {
        VisualElement root = RoadNetworkEditor.StyledRoot();

        VisualElement card = RoadNetworkEditor.Card();
        VisualElement title = RoadNetworkEditor.Row();
        title.Add(RoadNetworkEditor.Text("Road Props", "rn-title"));
        title.Add(RoadNetworkEditor.Spacer());
        Button roads = RoadNetworkEditor.Btn("Roads", "Select the road network these props are placed on.", () =>
        {
            if (Props.Network != null) Selection.activeGameObject = Props.Network.gameObject;
        }, "rn-btn--small");
        roads.style.marginRight = 0;
        title.Add(roads);
        card.Add(title);

        var stats = new VisualElement();
        stats.AddToClassList("rn-stats");
        stats.Add(RoadNetworkEditor.Stat("LAMPS", out m_Lamps));
        stats.Add(RoadNetworkEditor.Stat("LIT", out m_Lit));
        stats.Add(RoadNetworkEditor.Stat("CARS", out m_Cars));
        stats.Add(RoadNetworkEditor.Stat("OVER PITS", out m_Skipped));
        stats[stats.childCount - 1].AddToClassList("rn-stat--last");
        card.Add(stats);

        VisualElement buttons = RoadNetworkEditor.Row();
        buttons.Add(RoadNetworkEditor.Btn("Regenerate", "Place everything again now. Replaces hand edits to the placed props.",
                                          Regenerate, "rn-btn--primary", "rn-btn--grow"));
        Button reseed = RoadNetworkEditor.Btn("New Seed", "Re-roll the whole network (the seed goes up by one). To redo one " +
                                              "road, select it in the road network and use Reseed Props.", () =>
        {
            Undo.RecordObject(Props, "New Road Props Seed");
            Props.Settings.seed++;
            Regenerate();
        }, "rn-btn--grow");
        reseed.style.marginRight = 0;
        buttons.Add(reseed);
        card.Add(buttons);
        card.Add(RoadNetworkEditor.Tip("Lamps and parked cars are regenerated whenever the roads, pits or these settings " +
                                       "change; hand edits to them don't survive. Rebake enemy navigation afterwards."));
        root.Add(card);

        var settings = new PropertyField(serializedObject.FindProperty("m_Settings")) { label = "Settings" };
        root.Add(settings);
        root.Add(new PropertyField(serializedObject.FindProperty("m_AutoUpdate"), "Auto Update"));
        root.Add(new PropertyField(serializedObject.FindProperty("m_Network"), "Network"));
        if (serializedObject.FindProperty("m_Settings") is { } p) p.isExpanded = true;

        UpdateStats();
        Props.Generated += UpdateStats;
        root.RegisterCallback<DetachFromPanelEvent>(_ =>
        {
            if (target != null) Props.Generated -= UpdateStats;
        });
        return root;
    }

    private void Regenerate()
    {
        Props.Generate();
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(Props.gameObject.scene);
    }

    private void UpdateStats()
    {
        if (m_Lamps == null || target == null) return;
        // Counts from the scene, so they're right before the first generation in this session too.
        Transform lamps = Props.transform.Find("Lamps"), cars = Props.transform.Find("Cars");
        int lit = 0;
        if (lamps != null)
            foreach (Light l in lamps.GetComponentsInChildren<Light>(true))
                if (l.enabled) lit++;
        m_Lamps.text = (lamps != null ? lamps.childCount : 0).ToString();
        m_Lit.text = lit.ToString();
        m_Cars.text = (cars != null ? cars.childCount : 0).ToString();
        m_Skipped.text = Props.SkippedForPits.ToString();
    }
}
