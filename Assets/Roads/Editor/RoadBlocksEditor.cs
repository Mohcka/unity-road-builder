using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The Road Blocks Inspector: what the last generation made, Regenerate, then the settings. Styled like the Road
/// Network's Inspector, from whose building blocks it's made.
/// </summary>
[CustomEditor(typeof(RoadBlocks))]
internal sealed class RoadBlocksEditor : Editor
{
    private Label m_Blocks, m_Strips, m_Buildings, m_Time;
    private RoadBlocks m_Subscribed;

    private RoadBlocks Blocks => (RoadBlocks)target;

    private void OnEnable()
    {
        if (target is not RoadBlocks blocks) return;
        m_Subscribed = blocks;
        blocks.Generated += UpdateStats;
    }

    private void OnDisable()
    {
        if (m_Subscribed != null) m_Subscribed.Generated -= UpdateStats;
    }

    /// <summary>Adds the add-on to <paramref name="network"/> as a child named Road Blocks (one Undo step) and generates it.</summary>
    internal static RoadBlocks AddTo(RoadNetwork network)
    {
        var go = new GameObject("Road Blocks");
        Undo.RegisterCreatedObjectUndo(go, "Add Road Blocks");
        go.transform.SetParent(network.transform, false);
        var blocks = go.AddComponent<RoadBlocks>(); // Reset picks the network and the greybox materials
        blocks.Generate();
        return blocks;
    }

    public override VisualElement CreateInspectorGUI()
    {
        VisualElement root = RoadNetworkEditor.StyledRoot();

        VisualElement card = RoadNetworkEditor.Card();
        VisualElement title = RoadNetworkEditor.Row();
        title.Add(RoadNetworkEditor.Text("Road Blocks", "rn-title"));
        title.Add(RoadNetworkEditor.Spacer());
        Button network = RoadNetworkEditor.Btn("Roads", "Select the road network these blocks are built on.", () =>
        {
            if (Blocks.Network != null) Selection.activeGameObject = Blocks.Network.gameObject;
        }, "rn-btn--small");
        network.style.marginRight = 0;
        title.Add(network);
        card.Add(title);

        var stats = new VisualElement();
        stats.AddToClassList("rn-stats");
        stats.Add(RoadNetworkEditor.Stat("BLOCKS", out m_Blocks));
        stats.Add(RoadNetworkEditor.Stat("STRIPS", out m_Strips));
        stats.Add(RoadNetworkEditor.Stat("BUILDINGS", out m_Buildings));
        stats.Add(RoadNetworkEditor.Stat("BUILT IN", out m_Time));
        stats[stats.childCount - 1].AddToClassList("rn-stat--last");
        stats[0].tooltip = "Areas the roads close in all round.";
        stats[1].tooltip = "Runs along roads on the outside of the network (or that don't close a loop).";
        card.Add(stats);

        Button regenerate = RoadNetworkEditor.Btn("Regenerate", "Rebuild the buildings and ground now. They also rebuild " +
                                                  "on their own when the roads change (Auto Update).", () =>
        {
            Blocks.Generate();
            SceneView.RepaintAll();
        }, "rn-btn--primary", "rn-btn--grow");
        regenerate.style.marginRight = 0;
        card.Add(regenerate);
        card.Add(RoadNetworkEditor.Tip("Change the Seed for a different layout on the same roads. Lots that would " +
                                       "overlap other colliders (hand-placed buildings) are left empty."));
        root.Add(card);

        // The settings laid out flat (their headers group them), not folded away under one Settings foldout.
        VisualElement fields = RoadNetworkEditor.Card();
        fields.Add(Field(serializedObject.FindProperty("m_Network")));
        SerializedProperty settings = serializedObject.FindProperty("m_Settings");
        SerializedProperty end = settings.GetEndProperty();
        SerializedProperty child = settings.Copy();
        for (bool enter = true; child.NextVisible(enter) && !SerializedProperty.EqualContents(child, end); enter = false)
            fields.Add(Field(child));
        fields.Add(Field(serializedObject.FindProperty("m_BuildingMaterials")));
        fields.Add(Field(serializedObject.FindProperty("m_GroundMaterial")));
        fields.Add(Field(serializedObject.FindProperty("m_AutoUpdate")));
        root.Add(fields);

        UpdateStats();
        return root;
    }

    private PropertyField Field(SerializedProperty property)
    {
        var field = new PropertyField(property.Copy());
        field.Bind(serializedObject);
        return field;
    }

    private void UpdateStats()
    {
        if (m_Blocks == null || target == null) return;
        RoadBlocksBuilder.Result r = Blocks.LastResult;
        m_Blocks.text = r.blocks.ToString();
        m_Strips.text = r.strips.ToString();
        m_Buildings.text = r.buildings.ToString();
        m_Time.text = $"{r.milliseconds:0} ms";
        m_Time.parent.tooltip = string.IsNullOrEmpty(r.stages) ? "" : $"Time per stage (ms): {r.stages.TrimEnd(' ', ',')}";
    }
}
