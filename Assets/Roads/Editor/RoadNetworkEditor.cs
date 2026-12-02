using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The network's Inspector: a summary with the Edit Roads button, a card for whatever the Road Network tool has
/// selected, and the street profile with a to-scale cross-section. Selecting a network switches to the tool.
///
/// <para>
/// UI Toolkit, styled by RoadNetworkEditor.uss next to this script. The selection card is rebuilt when the selection
/// changes; between those, every rebuild of the network (drags, Undo) only refreshes the values it shows, so a field
/// being typed into keeps its focus.
/// </para>
/// </summary>
[CustomEditor(typeof(RoadNetwork))]
internal sealed class RoadNetworkEditor : Editor
{
    private const string k_ProfileOpenKey = "RoadNetworkEditor.ProfileOpen";

    private VisualElement m_Root;
    private VisualElement m_SelectionCard;
    private Button m_EditButton;
    private Label m_StatPoints, m_StatRoads, m_StatPlazas, m_StatLength;
    private VisualElement m_WalkLeft, m_Carriageway, m_WalkRight;
    private Label m_WalkLeftText, m_CarriagewayText, m_WalkRightText, m_SectionCaption;
    private RoadNetwork m_Subscribed;

    // Filled by the selection card on show: each puts current values into a field without rebuilding the card.
    private readonly List<Action> m_Refresh = new();
    // Whether what the card shows still exists; an Undo can take it away, and then the card is rebuilt.
    private Func<bool> m_CardValid = () => true;

    private RoadNetwork Network => (RoadNetwork)target;

    private void OnEnable()
    {
        RoadNetworkTool.SelectionChanged += ShowSelection;
        ToolManager.activeToolChanged += UpdateEditButton;
        if (target is RoadNetwork network)
        {
            m_Subscribed = network;
            network.Rebuilt += OnRebuilt;
        }
        EditorApplication.delayCall += () =>
        {
            if (this != null && target != null) ToolManager.SetActiveTool<RoadNetworkTool>();
        };
    }

    private void OnDisable()
    {
        RoadNetworkTool.SelectionChanged -= ShowSelection;
        ToolManager.activeToolChanged -= UpdateEditButton;
        if (m_Subscribed != null) m_Subscribed.Rebuilt -= OnRebuilt;
    }

    private void OnRebuilt()
    {
        if (m_Root == null) return;
        UpdateStats();
        UpdateCrossSection();
        if (!m_CardValid()) ShowSelection();
        else
            foreach (Action refresh in m_Refresh)
                refresh();
    }

    public override VisualElement CreateInspectorGUI()
    {
        m_Root = StyledRoot();

        m_Root.Add(Summary());
        m_SelectionCard = Card();
        m_Root.Add(m_SelectionCard);
        m_Root.Add(ProfileCard());

        ShowSelection();
        UpdateStats();
        UpdateCrossSection();
        UpdateEditButton();
        return m_Root;
    }

    /// <summary>A root element with this Inspector's stylesheet; other road Inspectors build on it too.</summary>
    internal static VisualElement StyledRoot()
    {
        var root = new VisualElement();
        root.AddToClassList("rn-root");
        root.EnableInClassList("rn-light", !EditorGUIUtility.isProSkin);
        var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(AssetDatabase.GUIDToAssetPath(
            AssetDatabase.FindAssets("RoadNetworkEditor t:StyleSheet") is { Length: > 0 } found ? found[0] : ""));
        if (sheet != null) root.styleSheets.Add(sheet);
        return root;
    }

    // ------------------------------------------------------------------ summary

    private VisualElement Summary()
    {
        VisualElement card = Card();

        VisualElement title = Row();
        title.Add(Text("Road Network", "rn-title"));
        title.Add(Spacer());
        Button controls = null;
        controls = Btn("Controls", "Mouse and keyboard controls for the Road Network tool", () =>
        {
            // worldBound is relative to the Inspector's panel; the popup wants screen space.
            Rect bound = controls.worldBound;
            Vector2 window = EditorWindow.focusedWindow != null ? EditorWindow.focusedWindow.position.position : Vector2.zero;
            RoadControlsPopup.Show(new Rect(window + bound.position, bound.size));
        }, "rn-btn--small");
        title.Add(controls);
        RoadBlocks blocks = Network.GetComponentInChildren<RoadBlocks>(true);
        title.Add(Btn(blocks != null ? "Blocks" : "Add Blocks", blocks != null
            ? "Select the Road Blocks add-on: the buildings and ground between and along the roads."
            : "Add the Road Blocks add-on: greybox buildings in the blocks the roads close in and along the roads " +
              "outside them, and the ground under them.", () =>
        {
            Selection.activeGameObject = (Network.GetComponentInChildren<RoadBlocks>(true) ?? RoadBlocksEditor.AddTo(Network)).gameObject;
        }, "rn-btn--small"));
        RoadMarkings markings = Network.GetComponentInChildren<RoadMarkings>(true);
        title.Add(Btn(markings != null ? "Markings" : "Add Markings", markings != null
            ? "Select the Road Markings add-on: centre lines, lane dashes and crossings."
            : "Add the Road Markings add-on: a yellow centre line, lane dashes on wide roads and zebra crossings at " +
              "intersections, as geometry coloured by vertex colour (no textures).", () =>
        {
            Selection.activeGameObject = (Network.GetComponentInChildren<RoadMarkings>(true) ?? AddMarkings(Network)).gameObject;
        }, "rn-btn--small"));
        RoadProps props = Network.GetComponentInChildren<RoadProps>(true);
        title.Add(Btn(props != null ? "Props" : "Add Props", props != null
            ? "Select the Road Props add-on: street lights and parked cars along the roads."
            : "Add the Road Props add-on: street lights along the sidewalks and parked cars along the kerbs of every " +
              "road (not plazas), from a seed; per-road car density.", () =>
        {
            Selection.activeGameObject = (Network.GetComponentInChildren<RoadProps>(true) ?? AddProps(Network)).gameObject;
        }, "rn-btn--small"));
        RoadFence fence = Network.GetComponentInChildren<RoadFence>(true);
        title.Add(Btn(fence != null ? "Fence" : "Add Fence", fence != null
            ? "Select the Road Fence add-on: the force field fence round the play area."
            : "Add the Road Fence add-on: a force field fence a set distance outside everything paved, with poles at " +
              "the corners and an invisible wall above the tallest building.", () =>
        {
            Selection.activeGameObject = (Network.GetComponentInChildren<RoadFence>(true) ?? RoadFenceEditor.AddTo(Network)).gameObject;
        }, "rn-btn--small"));
        title.Add(Btn("Rebuild", "Regenerate the network's own (prototype) mesh. It rebuilds on every edit anyway; this is " +
                                 "for after changing materials or the collider by hand. Where a city build's exported road " +
                                 "is in the scene, the prototype is hidden: use Show Prototype Road to see it, or Build City " +
                                 "to export a new road.", () => Network.Rebuild(), "rn-btn--small"));
        card.Add(title);

        var stats = new VisualElement();
        stats.AddToClassList("rn-stats");
        stats.Add(Stat("POINTS", out m_StatPoints));
        stats.Add(Stat("ROADS", out m_StatRoads));
        stats.Add(Stat("PLAZAS", out m_StatPlazas));
        stats.Add(Stat("LENGTH", out m_StatLength));
        stats[stats.childCount - 1].AddToClassList("rn-stat--last");
        card.Add(stats);

        m_EditButton = Btn("", "", () =>
        {
            if (ToolManager.activeToolType == typeof(RoadNetworkTool)) ToolManager.RestorePreviousPersistentTool();
            else ToolManager.SetActiveTool<RoadNetworkTool>();
        }, "rn-btn--primary", "rn-btn--grow");
        m_EditButton.style.marginRight = 0;
        card.Add(m_EditButton);

        // Only worth offering where the city pipeline's exported road stands in for the network's own mesh.
        if (RoadPrototypePreview.GeneratedRoads(Network).Count > 0)
        {
            RoadNetwork network = Network;
            Button preview = Btn("", "", () => RoadPrototypePreview.Toggle(network), "rn-btn--grow");
            preview.style.marginRight = 0;
            preview.style.marginTop = 4;
            void Show()
            {
                bool on = RoadPrototypePreview.IsOnFor(network);
                preview.text = on ? "Showing prototype road  —  click for built road" : "Show Prototype Road";
                preview.tooltip = on
                    ? "The Scene view shows this network's live mesh (current profile, pits cut) instead of the road " +
                      "exported by the last city build. Nothing is saved. Click to show the built road again."
                    : "Swap the exported road (last city build) for this network's live mesh in the Scene view, to " +
                      "judge profile changes such as Spacing before building. Tip: Shaded Wireframe draw mode shows " +
                      "the cross-sections.";
                preview.EnableInClassList("rn-btn--live", on);
            }
            Show();
            RoadPrototypePreview.Changed += Show;
            preview.RegisterCallback<DetachFromPanelEvent>(_ => RoadPrototypePreview.Changed -= Show);
            card.Add(preview);

            Button build = Btn("Build City", "Run the city pipeline for the active scene (Tools > SF E-Seed > City " +
                               "Pipeline > Build City): re-exports the road and sidewalks at the current profile through " +
                               "Blender, regenerates the buildings and re-cuts the pits. Takes about a minute; overwrites " +
                               "the generated FBX files. Rebake enemy navigation afterwards.", () =>
            {
                RoadPrototypePreview.Stop();
                // Deferred so the Inspector click finishes before the long, blocking build starts.
                EditorApplication.delayCall += () =>
                    EditorApplication.ExecuteMenuItem("Tools/SF E-Seed/City Pipeline/Build City (Active Scene)");
            }, "rn-btn--grow");
            build.style.marginRight = 0;
            build.style.marginTop = 4;
            card.Add(build);
        }
        return card;
    }

    private void UpdateEditButton()
    {
        if (m_EditButton == null) return;
        bool editing = ToolManager.activeToolType == typeof(RoadNetworkTool);
        m_EditButton.text = editing ? "Editing roads  —  click to finish" : "Edit Roads";
        m_EditButton.tooltip = editing
            ? "The Road Network tool is active in the Scene view. Click to go back to the previous tool."
            : "Edit points, roads and plazas in the Scene view.";
        m_EditButton.EnableInClassList("rn-btn--live", editing);
    }

    private void UpdateStats()
    {
        if (m_StatPoints == null || target == null) return;
        RoadNetwork network = Network;
        int points = 0, plazas = 0;
        foreach (RoadNode node in network.Nodes)
        {
            if (node.kind == RoadNodeKind.Plaza) plazas++;
            else if (!node.IsWallPoint) points++;
        }
        float length = 0f;
        foreach (RoadSegment road in network.Roads) length += Length(network, road);
        m_StatPoints.text = points.ToString();
        m_StatRoads.text = network.Roads.Count.ToString();
        m_StatPlazas.text = plazas.ToString();
        m_StatLength.text = Metres(length);
    }

    // ------------------------------------------------------------------ selection

    private void ShowSelection()
    {
        if (m_SelectionCard == null || target == null) return;
        m_SelectionCard.Clear();
        m_Refresh.Clear();
        m_CardValid = () => true;

        RoadNetwork network = Network;
        RoadNode node = RoadNetworkTool.SelectedNode >= 0 ? network.FindNode(RoadNetworkTool.SelectedNode) : null;
        RoadSegment road = RoadNetworkTool.SelectedRoad >= 0 ? network.FindRoad(RoadNetworkTool.SelectedRoad) : null;

        if (RoadNetworkTool.SelectedNodes.Count > 1) PointsCard(network);
        else if (RoadNetworkTool.SelectedRoads.Count > 1) RoadsCard(network);
        else if (node != null) NodeCard(network, node);
        else if (road != null) RoadCard(network, road);
        else EmptyCard();
    }

    private void EmptyCard()
    {
        m_SelectionCard.Add(SectionTitle("SELECTION"));
        var empty = new VisualElement();
        empty.AddToClassList("rn-empty");
        empty.Add(Text("Nothing selected", "rn-empty__title"));
        empty.Add(Hint("Click", "Select a point or road"));
        empty.Add(Hint("Drag on ground", "Box-select points"));
        empty.Add(Hint("Shift+Click", "Add a point after the selected one"));
        empty.Add(Hint("Double-click road", "Select its whole street"));
        m_SelectionCard.Add(empty);
    }

    /// <summary>One point, wall point or plaza.</summary>
    private void NodeCard(RoadNetwork network, RoadNode node)
    {
        VisualElement card = m_SelectionCard;
        RoadNode wallOf = network.WallOf(node);
        bool plaza = node.kind == RoadNodeKind.Plaza;
        m_CardValid = () => network.FindNode(node.id) == node && (node.kind == RoadNodeKind.Plaza) == plaza;

        Header(plaza ? "plaza" : wallOf != null ? "wall" : "point", plaza ? "PLAZA" : wallOf != null ? "WALL POINT" : "POINT",
               $"{(plaza ? "Plaza" : "Point")} {node.id}", () => Role(network, node));

        var position = Aligned(new Vector3Field("Position"));
        position.SetValueWithoutNotify(node.position);
        position.RegisterValueChangedCallback(e => Change("Move Road Point", () => node.position = e.newValue));
        m_Refresh.Add(() =>
        {
            if (!HasFocus(position)) position.SetValueWithoutNotify(node.position);
        });
        card.Add(position);

        if (wallOf != null)
        {
            position.SetEnabled(false);
            position.tooltip = "A wall point stays on its plaza's wall: drag it in the Scene view to slide it along.";
            VisualElement on = InfoRow("On the wall of");
            on.Add(Chip($"Plaza {wallOf.id}", "Select the plaza", () => RoadNetworkTool.SelectNode(wallOf.id)));
            card.Add(on);
        }
        else
        {
            card.Add(Segmented("Kind", "A point roads meet at, or a plaza: an open paved area with its own outline " +
                               "that roads join at its wall.", new[] { "Point", "Plaza" }, plaza ? 1 : 0, option =>
            {
                Change(option == 1 ? "Make Plaza" : "Make Junction", () =>
                {
                    if (option == 1) network.MakePlaza(node);
                    else node.kind = RoadNodeKind.Junction;
                });
                ShowSelection();
            }));
        }

        if (plaza) PlazaOutline(network, node);

        card.Add(Divider());
        card.Add(SectionTitle("ROADS"));
        List<RoadSegment> roads = RoadsOf(network, node);
        if (roads.Count == 0)
            card.Add(Text("No roads yet. Shift+Click in the Scene view to start one from here.", "rn-muted"));
        else
        {
            var chips = new VisualElement();
            chips.AddToClassList("rn-wrap");
            foreach (RoadSegment road in roads)
            {
                int id = road.id;
                chips.Add(Chip($"Road {id}", $"Select road {id} ({Metres(Length(network, road))})",
                               () => RoadNetworkTool.SelectRoad(id)));
            }
            card.Add(chips);
        }

        VisualElement actions = Actions();
        if (plaza)
            actions.Add(Btn("Reset Outline", "Back to a regular octagon sized from the profile's road width.", () =>
            {
                Change("Reset Plaza Outline", () =>
                {
                    node.outline.Clear();
                    network.MakePlaza(node);
                });
            }));
        actions.Add(Spacer());
        actions.Add(Btn(plaza ? "Delete Plaza" : "Delete Point", "Remove it and every road attached to it (Del).", () =>
        {
            Change("Delete Road Node", () => network.RemoveNode(node.id));
            RoadNetworkTool.ClearSelection();
        }, "rn-btn--danger"));
        card.Add(actions);

        card.Add(Tip(plaza
            ? "Drag the small markers to shape the plaza: squares are sharp corners, dots smooth. Shift+Click the dashed " +
              "outline adds a corner; double-click one switches it; Del removes the selected corners."
            : wallOf != null
                ? "Drag along the wall to move where the road joins the plaza."
                : "Drag to move, or use the arrows: Y raises and lowers it so the roads ramp. Shift+Click adds a point after it."));
    }

    private void PlazaOutline(RoadNetwork network, RoadNode plaza)
    {
        VisualElement card = m_SelectionCard;
        card.Add(Divider());
        card.Add(SectionTitle("OUTLINE"));

        var smooth = Aligned(new Toggle("Smooth outline") { tooltip = "Round the outline through its corners." });
        smooth.SetValueWithoutNotify(plaza.smoothOutline);
        smooth.RegisterValueChangedCallback(e => Change("Smooth Plaza Outline", () => plaza.smoothOutline = e.newValue));
        m_Refresh.Add(() => smooth.SetValueWithoutNotify(plaza.smoothOutline));
        card.Add(smooth);

        int corner = RoadNetworkTool.SelectedCorner;
        if (corner >= 0 && corner < plaza.outline.Count)
        {
            // With several corners selected the toggle sets them all; it reads mixed until it's clicked.
            int count = RoadNetworkTool.SelectedCorners.Count;
            var sharp = Aligned(new Toggle(count > 1 ? $"{count} corners sharp" : $"Corner {corner + 1} sharp")
            {
                tooltip = "A sharp corner comes to a point; a smooth one rounds through. Double-click a corner to switch it.",
            });
            void Show()
            {
                bool mixed = false;
                foreach (int c in RoadNetworkTool.SelectedCorners)
                    if (c < plaza.outline.Count && plaza.IsSharp(c) != plaza.IsSharp(corner)) mixed = true;
                sharp.showMixedValue = mixed;
                sharp.SetValueWithoutNotify(plaza.IsSharp(corner));
            }
            Show();
            // ToggleSharp flips the primary corner and sets the rest of the selection to match.
            sharp.RegisterValueChangedCallback(e =>
            {
                if (e.newValue != plaza.IsSharp(corner)) RoadNetworkTool.ToggleSharp(network, plaza, corner);
            });
            m_Refresh.Add(Show);
            card.Add(sharp);
        }

        VisualElement all = FieldRow("All corners", $"Set every one of the {plaza.outline.Count} corners at once.");
        var both = Row();
        both.style.flexGrow = 1;
        both.Add(Btn("Sharp", "Every corner comes to a point.", () => SetAllSharp(network, plaza, true), "rn-btn--grow", "rn-btn--small"));
        both.Add(Btn("Smooth", "Every corner rounds through.", () => SetAllSharp(network, plaza, false), "rn-btn--grow", "rn-btn--small"));
        both[1].style.marginRight = 0;
        all.Add(both);
        card.Add(all);
    }

    private void SetAllSharp(RoadNetwork network, RoadNode plaza, bool sharp)
    {
        Change(sharp ? "Sharpen Plaza Corners" : "Smooth Plaza Corners", () =>
        {
            plaza.smoothOutline = true;
            for (int i = 0; i < plaza.outline.Count; i++) plaza.SetSharp(i, sharp);
        });
        ShowSelection();
    }

    /// <summary>Several points: a shared height and delete.</summary>
    private void PointsCard(RoadNetwork network)
    {
        VisualElement card = m_SelectionCard;
        var nodes = new List<RoadNode>();
        foreach (int id in RoadNetworkTool.SelectedNodes)
            if (network.FindNode(id) is { } n) nodes.Add(n);
        m_CardValid = () => nodes.TrueForAll(n => network.FindNode(n.id) == n);

        Header("many", "POINTS", $"{nodes.Count} points", () => "Drag any one, or the arrows, to move them together");

        var height = Aligned(new FloatField("Height (Y)") { isDelayed = true, tooltip = "Local height for every selected point." });
        void Show()
        {
            if (HasFocus(height) || nodes.Count == 0) return;
            height.showMixedValue = !nodes.TrueForAll(n => Mathf.Approximately(n.position.y, nodes[0].position.y));
            height.SetValueWithoutNotify(nodes[0].position.y);
        }
        Show();
        height.RegisterValueChangedCallback(e => Change("Set Road Point Height", () =>
        {
            foreach (RoadNode n in nodes) n.position = new Vector3(n.position.x, e.newValue, n.position.z);
        }));
        m_Refresh.Add(Show);
        card.Add(height);

        VisualElement actions = Actions();
        actions.Add(Spacer());
        actions.Add(Btn($"Delete {nodes.Count} Points", "Remove them and every road attached to them (Del).", () =>
        {
            Change("Delete Road Points", () =>
            {
                foreach (RoadNode n in nodes) network.RemoveNode(n.id);
            });
            RoadNetworkTool.ClearSelection();
        }, "rn-btn--danger"));
        card.Add(actions);
        card.Add(Tip("Ctrl+Click adds or removes a point; drag on empty ground to box-select."));
    }

    private void RoadCard(RoadNetwork network, RoadSegment road)
    {
        VisualElement card = m_SelectionCard;
        m_CardValid = () => network.FindRoad(road.id) == road;

        Header("road", "ROAD", $"Road {road.id}", () => $"{NodeName(network, road.startNode)}  →  {NodeName(network, road.endNode)}");

        var ends = InfoRow("Ends");
        foreach (int id in new[] { road.startNode, road.endNode })
        {
            RoadNode end = network.FindNode(id);
            int select = end != null && network.WallOf(end) is { } plaza ? plaza.id : id;
            ends.Add(Chip(NodeName(network, id), "Select it", () => RoadNetworkTool.SelectNode(select)));
        }
        card.Add(ends);

        Label length = InfoValue(card, "Length");
        Label grade = InfoValue(card, "Grade");
        grade.parent.tooltip = "Average slope from the road's start to its end: rise over horizontal run. Raise or lower " +
                               "its points (Y arrow) to ramp it.";

        card.Add(Divider());
        card.Add(SectionTitle("WIDTH"));
        WidthFields(network, new List<RoadSegment> { road });
        MarkingsField(network, new List<RoadSegment> { road });
        PropsFields(network, new List<RoadSegment> { road });

        card.Add(Divider());
        card.Add(SectionTitle("SHAPE"));
        VisualElement bend = InfoRow("Bend");
        var bendText = Text("", "rn-info__value");
        bend.Add(bendText);
        Button auto = Btn("Make Automatic", "Forget the dragged handles: the road curves smoothly into its neighbours.", () =>
        {
            Change("Auto Road Tangents", () => road.customStartTangent = road.customEndTangent = false);
        }, "rn-btn--small");
        auto.style.marginRight = 0;
        bend.Add(auto);
        card.Add(bend);

        void Show()
        {
            length.text = Metres(Length(network, road));
            float g = RoadNetworkTool.Grade(network, road);
            grade.text = Mathf.Abs(g) < 1e-4f ? "Level" : $"{g * 100f:+0.#;-0.#}%  {(g > 0f ? "uphill" : "downhill")}";
            bool custom = road.customStartTangent || road.customEndTangent;
            bendText.text = custom ? "Shaped by hand" : "Automatic";
            auto.style.display = custom ? DisplayStyle.Flex : DisplayStyle.None;
        }
        Show();
        m_Refresh.Add(Show);

        List<RoadSegment> street = network.StreetOf(road);
        VisualElement actions = Actions();
        if (street.Count > 1)
            actions.Add(Btn($"Select Street ({street.Count})", "Select every road this one runs on into through simple " +
                            "junctions (double-click a road does the same).",
                            () => RoadNetworkTool.SelectRoads(network.StreetOf(road).ConvertAll(r => r.id), false)));
        actions.Add(Spacer());
        actions.Add(Btn("Delete Road", "Remove the road; its points stay (Del).", () =>
        {
            Change("Delete Road", () => network.RemoveRoad(road.id));
            RoadNetworkTool.ClearSelection();
        }, "rn-btn--danger"));
        card.Add(actions);
        card.Add(Tip("Drag the hollow handles to bend the road. Shift+Click it to split it or branch off."));
    }

    /// <summary>Several roads (a street, say): one width for all of them, and delete.</summary>
    private void RoadsCard(RoadNetwork network)
    {
        VisualElement card = m_SelectionCard;
        var roads = new List<RoadSegment>();
        foreach (int id in RoadNetworkTool.SelectedRoads)
            if (network.FindRoad(id) is { } r) roads.Add(r);
        m_CardValid = () => roads.TrueForAll(r => network.FindRoad(r.id) == r);
        if (roads.Count == 0) return;

        Header("many", "ROADS", $"{roads.Count} roads", () =>
        {
            float total = 0f;
            foreach (RoadSegment r in roads) total += Length(network, r);
            return $"{Metres(total)} in all";
        });

        card.Add(SectionTitle("WIDTH"));
        WidthFields(network, roads);
        MarkingsField(network, roads);
        PropsFields(network, roads);

        VisualElement actions = Actions();
        actions.Add(Spacer());
        actions.Add(Btn($"Delete {roads.Count} Roads", "Remove the roads; their points stay (Del).", () =>
        {
            Change("Delete Roads", () =>
            {
                foreach (RoadSegment r in roads) network.RemoveRoad(r.id);
            });
            RoadNetworkTool.ClearSelection();
        }, "rn-btn--danger"));
        card.Add(actions);
        card.Add(Tip("Ctrl+Click a road to add or remove it; double-click one to select its whole street."));
    }

    /// <summary>
    /// "Custom width" and the width itself, for one road or several. Off, the roads follow the profile's width; the
    /// stored override is 0 then, which is what the mesh builder reads as "use the profile".
    /// </summary>
    private void WidthFields(RoadNetwork network, List<RoadSegment> roads)
    {
        var custom = Aligned(new Toggle("Custom width") { tooltip = "Off: the road follows the profile's width." });
        var width = Aligned(new FloatField("Width (m)") { isDelayed = true, tooltip = "Carriageway width, kerb to kerb." });
        void Show()
        {
            bool anyCustom = roads.Exists(r => r.widthOverride > 0f);
            custom.showMixedValue = anyCustom && !roads.TrueForAll(r => r.widthOverride > 0f);
            custom.SetValueWithoutNotify(anyCustom);
            width.SetEnabled(anyCustom);
            if (HasFocus(width)) return;
            float first = network.RoadWidth(roads[0]);
            width.showMixedValue = !roads.TrueForAll(r => Mathf.Approximately(network.RoadWidth(r), first));
            width.SetValueWithoutNotify(first);
        }
        Show();
        custom.RegisterValueChangedCallback(e => Change("Edit Road Width", () =>
        {
            foreach (RoadSegment r in roads) r.widthOverride = e.newValue ? network.RoadWidth(r) : 0f;
        }));
        width.RegisterValueChangedCallback(e => Change("Edit Road Width", () =>
        {
            foreach (RoadSegment r in roads) r.widthOverride = Mathf.Max(0.5f, e.newValue);
        }));
        m_Refresh.Add(Show);
        m_SelectionCard.Add(custom);
        m_SelectionCard.Add(width);
    }

    /// <summary>The "Markings" toggle for one road or several (on unless <see cref="RoadSegment.noMarkings"/>).</summary>
    private void MarkingsField(RoadNetwork network, List<RoadSegment> roads)
    {
        var toggle = Aligned(new Toggle("Markings")
        {
            tooltip = "Painted markings on this road: centre line, lane dashes, crossings. Needs the Road Markings add-on.",
        });
        void Show()
        {
            bool anyOn = roads.Exists(r => !r.noMarkings);
            toggle.showMixedValue = anyOn && roads.Exists(r => r.noMarkings);
            toggle.SetValueWithoutNotify(anyOn);
        }
        Show();
        toggle.RegisterValueChangedCallback(e => Change("Edit Road Markings", () =>
        {
            foreach (RoadSegment r in roads) r.noMarkings = !e.newValue;
        }));
        m_Refresh.Add(Show);
        m_SelectionCard.Add(toggle);
    }

    /// <summary>
    /// Parked-car density (custom or the Road Props default) and a Reseed button, for one road or several. Shown only
    /// when the network has the Road Props add-on.
    /// </summary>
    private void PropsFields(RoadNetwork network, List<RoadSegment> roads)
    {
        RoadProps props = network.GetComponentInChildren<RoadProps>(true);
        if (props == null) return;
        var custom = Aligned(new Toggle("Custom car density")
        {
            tooltip = $"Off: parked cars at the Road Props density ({props.Settings.carDensity:0.#} per 100 m each side).",
        });
        var density = Aligned(new FloatField("Cars / 100 m") { isDelayed = true, tooltip = "Parked cars per 100 m of kerb, each side. 0: none." });
        void Show()
        {
            bool anyCustom = roads.Exists(r => r.customCarDensity);
            custom.showMixedValue = anyCustom && roads.Exists(r => !r.customCarDensity);
            custom.SetValueWithoutNotify(anyCustom);
            density.SetEnabled(anyCustom);
            if (HasFocus(density)) return;
            float Of(RoadSegment r) => r.customCarDensity ? r.carDensity : props.Settings.carDensity;
            float first = Of(roads[0]);
            density.showMixedValue = !roads.TrueForAll(r => Mathf.Approximately(Of(r), first));
            density.SetValueWithoutNotify(first);
        }
        Show();
        custom.RegisterValueChangedCallback(e => Change("Edit Car Density", () =>
        {
            foreach (RoadSegment r in roads)
            {
                if (e.newValue && !r.customCarDensity) r.carDensity = props.Settings.carDensity;
                r.customCarDensity = e.newValue;
            }
        }));
        density.RegisterValueChangedCallback(e => Change("Edit Car Density", () =>
        {
            foreach (RoadSegment r in roads)
            {
                r.customCarDensity = true;
                r.carDensity = Mathf.Max(0f, e.newValue);
            }
        }));
        m_Refresh.Add(Show);
        m_SelectionCard.Add(custom);
        m_SelectionCard.Add(density);

        VisualElement row = Actions();
        row.Add(Spacer());
        row.Add(Btn(roads.Count == 1 ? "Reseed Props" : $"Reseed Props ({roads.Count} roads)",
                    "Re-roll the street lights and parked cars on just these roads (their own seed goes up by one).", () =>
        {
            Change("Reseed Road Props", () =>
            {
                foreach (RoadSegment r in roads) r.propSeed++;
            });
        }));
        m_SelectionCard.Add(row);
    }

    /// <summary>Adds a "Road Props" child to <paramref name="network"/> (an Undo step) and generates it.</summary>
    internal static RoadProps AddProps(RoadNetwork network)
    {
        var go = new GameObject("Road Props");
        Undo.RegisterCreatedObjectUndo(go, "Add Road Props");
        go.transform.SetParent(network.transform, false);
        var props = go.AddComponent<RoadProps>(); // Reset picks the network, the lamp and the cars
        props.Generate();
        return props;
    }

    /// <summary>Adds a "Road Markings" child to <paramref name="network"/> (an Undo step) and builds it.</summary>
    internal static RoadMarkings AddMarkings(RoadNetwork network)
    {
        var go = new GameObject("Road Markings");
        Undo.RegisterCreatedObjectUndo(go, "Add Road Markings");
        go.transform.SetParent(network.transform, false);
        var markings = go.AddComponent<RoadMarkings>(); // Reset picks the network and the material
        markings.Rebuild();
        return markings;
    }

    /// <summary>The card's title row: kind badge, title and a live subtitle, then Frame and deselect.</summary>
    private void Header(string kind, string badge, string title, Func<string> subtitle)
    {
        var header = new VisualElement();
        header.AddToClassList("rn-sel-header");
        Label pill = Text(badge, "rn-badge");
        pill.AddToClassList($"rn-badge--{kind}");
        header.Add(pill);

        var titles = new VisualElement();
        titles.style.flexGrow = 1;
        titles.style.flexShrink = 1;
        titles.Add(Text(title, "rn-sel-title"));
        Label sub = Text(subtitle(), "rn-sel-subtitle");
        titles.Add(sub);
        m_Refresh.Add(() => sub.text = subtitle());
        header.Add(titles);

        header.Add(Btn("Frame", "Frame the selection in the Scene view (F).", () =>
        {
            if (SceneView.lastActiveSceneView != null) SceneView.lastActiveSceneView.Frame(OnGetFrameBounds(), false);
        }, "rn-btn--small"));
        Button clear = Btn("×", "Deselect (Esc).", RoadNetworkTool.ClearSelection, "rn-btn--small");
        clear.style.marginRight = 0;
        header.Add(clear);
        m_SelectionCard.Add(header);
    }

    // ------------------------------------------------------------------ profile

    private VisualElement ProfileCard()
    {
        VisualElement card = Card();
        var foldout = new Foldout { text = "STREET PROFILE", value = SessionState.GetBool(k_ProfileOpenKey, true) };
        foldout.AddToClassList("rn-foldout");
        foldout.RegisterValueChangedCallback(e =>
        {
            // Value changes of the fields inside bubble up here too.
            if (e.target == foldout) SessionState.SetBool(k_ProfileOpenKey, e.newValue);
        });
        card.Add(foldout);

        // To scale across, with the kerb exaggerated so it reads.
        var diagram = new VisualElement();
        diagram.AddToClassList("rn-section-diagram");
        diagram.tooltip = "The street across, to scale: sidewalk, carriageway, sidewalk. The kerb height is exaggerated.";
        m_WalkLeft = CrossPart("rn-xs-walk", out m_WalkLeftText);
        m_Carriageway = CrossPart("rn-xs-road", out m_CarriagewayText);
        m_WalkRight = CrossPart("rn-xs-walk", out m_WalkRightText);
        diagram.Add(m_WalkLeft);
        diagram.Add(m_Carriageway);
        diagram.Add(m_WalkRight);
        foldout.Add(diagram);
        m_SectionCaption = Text("", "rn-xs-caption");
        foldout.Add(m_SectionCaption);

        SerializedProperty profile = serializedObject.FindProperty("m_Profile");
        foldout.Add(Text("Cross-section", "rn-group-title"));
        foreach (string name in new[] { "roadWidth", "sidewalkWidth", "kerbHeight" }) foldout.Add(ProfileField(profile, name));
        foldout.Add(Text("Detail", "rn-group-title"));
        foreach (string name in new[] { "cornerRadius", "spacing", "skirtDepth" }) foldout.Add(ProfileField(profile, name));
        foldout.Add(Tip("Roads with a custom width keep it; the rest follow the profile."));
        return card;
    }

    private PropertyField ProfileField(SerializedProperty profile, string name)
    {
        var field = new PropertyField(profile.FindPropertyRelative(name));
        field.Bind(serializedObject);
        return field;
    }

    private static VisualElement CrossPart(string className, out Label text)
    {
        var part = new VisualElement();
        part.AddToClassList(className);
        text = Text("", "rn-xs-text");
        part.Add(text);
        return part;
    }

    private void UpdateCrossSection()
    {
        if (m_Carriageway == null || target == null) return;
        RoadProfile p = Network.Profile;
        foreach (VisualElement walk in new[] { m_WalkLeft, m_WalkRight })
        {
            walk.style.flexGrow = p.sidewalkWidth;
            walk.style.display = p.sidewalkWidth > 0f ? DisplayStyle.Flex : DisplayStyle.None;
            walk.style.height = 22f + Mathf.Clamp(p.kerbHeight * 60f, 3f, 20f);
        }
        m_Carriageway.style.flexGrow = p.roadWidth;
        m_WalkLeftText.text = m_WalkRightText.text = $"{p.sidewalkWidth:0.##}";
        m_CarriagewayText.text = $"{p.roadWidth:0.##} m road";
        m_SectionCaption.text = $"{p.roadWidth + p.sidewalkWidth * 2f:0.##} m across  ·  sidewalks {p.sidewalkWidth:0.##} m  ·  " +
                                $"kerb {p.kerbHeight * 100f:0} cm";
    }

    // ------------------------------------------------------------------ edits and queries

    /// <summary>Records Undo, applies the change and rebuilds. The rebuild refreshes this Inspector.</summary>
    private void Change(string undoName, Action change)
    {
        RoadNetwork network = Network;
        Undo.RecordObject(network, undoName);
        change();
        network.Rebuild();
        SceneView.RepaintAll();
    }

    /// <summary>The roads at a node; for a plaza, the roads at its wall points.</summary>
    private static List<RoadSegment> RoadsOf(RoadNetwork network, RoadNode node)
    {
        if (node.kind != RoadNodeKind.Plaza) return network.RoadsAt(node.id);
        var roads = new List<RoadSegment>(network.RoadsAt(node.id));
        foreach (RoadNode wall in network.Nodes)
            if (wall.plaza == node.id)
                roads.AddRange(network.RoadsAt(wall.id));
        return roads;
    }

    private static string Role(RoadNetwork network, RoadNode node)
    {
        int roads = RoadsOf(network, node).Count;
        string role = node.kind == RoadNodeKind.Plaza
            ? roads == 0 ? "No roads join it yet" : roads == 1 ? "1 road joins it" : $"{roads} roads join it"
            : network.WallOf(node) is { } plaza ? $"Where a road meets plaza {plaza.id}"
            : roads switch { 0 => "Not connected", 1 => "Dead end", 2 => "Through point", _ => $"Intersection of {roads} roads" };
        return Mathf.Abs(node.position.y) > 0.005f ? $"{role}  ·  {node.position.y:0.##} m up" : role;
    }

    private static string NodeName(RoadNetwork network, int id)
    {
        RoadNode node = network.FindNode(id);
        if (node == null) return $"Point {id}";
        if (node.kind == RoadNodeKind.Plaza) return $"Plaza {id}";
        return network.WallOf(node) is { } plaza ? $"Plaza {plaza.id}" : $"Point {id}";
    }

    /// <summary>A road's length along its curve, in world metres.</summary>
    private static float Length(RoadNetwork network, RoadSegment road)
    {
        network.GetBezier(road, out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);
        Transform t = network.transform;
        float length = 0f;
        Vector3 previous = t.TransformPoint(p0);
        for (int i = 1; i <= 24; i++)
        {
            Vector3 p = t.TransformPoint(RoadMeshBuilder.Bezier(p0, p1, p2, p3, i / 24f));
            length += Vector3.Distance(previous, p);
            previous = p;
        }
        return length;
    }

    private static string Metres(float metres) => metres >= 1000f ? $"{metres / 1000f:0.00} km" : $"{metres:0} m";

    private static bool HasFocus(VisualElement field) =>
        field.focusController?.focusedElement is VisualElement focused && (focused == field || field.Contains(focused));

    // ------------------------------------------------------------------ building blocks

    internal static VisualElement Card()
    {
        var card = new VisualElement();
        card.AddToClassList("rn-card");
        return card;
    }

    internal static VisualElement Row()
    {
        var row = new VisualElement();
        row.AddToClassList("rn-row");
        return row;
    }

    internal static VisualElement Spacer()
    {
        var spacer = new VisualElement();
        spacer.AddToClassList("rn-spacer");
        return spacer;
    }

    private static VisualElement Divider()
    {
        var divider = new VisualElement();
        divider.AddToClassList("rn-divider");
        return divider;
    }

    internal static VisualElement Actions()
    {
        var actions = new VisualElement();
        actions.AddToClassList("rn-actions");
        return actions;
    }

    internal static Label Text(string text, string className)
    {
        var label = new Label(text);
        label.AddToClassList(className);
        return label;
    }

    private static Label SectionTitle(string text) => Text(text, "rn-section-title");

    internal static Label Tip(string text) => Text(text, "rn-tip");

    internal static Button Btn(string text, string tooltip, Action click, params string[] classes)
    {
        var button = new Button(click) { text = text, tooltip = tooltip };
        button.AddToClassList("rn-btn");
        foreach (string c in classes) button.AddToClassList(c);
        return button;
    }

    private static Button Chip(string text, string tooltip, Action click)
    {
        var chip = new Button(() =>
        {
            click();
            SceneView.RepaintAll();
        })
        {
            text = text,
            tooltip = tooltip,
        };
        chip.AddToClassList("rn-chip");
        return chip;
    }

    internal static VisualElement Stat(string label, out Label value)
    {
        var stat = new VisualElement();
        stat.AddToClassList("rn-stat");
        value = Text("–", "rn-stat__value");
        stat.Add(value);
        stat.Add(Text(label, "rn-stat__label"));
        return stat;
    }

    private static VisualElement InfoRow(string label)
    {
        var row = new VisualElement();
        row.AddToClassList("rn-info");
        row.Add(Text(label, "rn-info__label"));
        return row;
    }

    /// <summary>An info row added to <paramref name="parent"/>; returns its value label.</summary>
    private static Label InfoValue(VisualElement parent, string label)
    {
        VisualElement row = InfoRow(label);
        Label value = Text("", "rn-info__value");
        row.Add(value);
        parent.Add(row);
        return value;
    }

    private static VisualElement FieldRow(string label, string tooltip)
    {
        var row = new VisualElement { tooltip = tooltip };
        row.AddToClassList("rn-field-row");
        row.Add(Text(label, "rn-field-label"));
        return row;
    }

    private static VisualElement Hint(string keys, string action)
    {
        var hint = new VisualElement();
        hint.AddToClassList("rn-hint");
        hint.Add(Text(keys, "rn-key"));
        hint.Add(Text(action, "rn-hint__text"));
        return hint;
    }

    /// <summary>A row of mutually exclusive buttons; <paramref name="changed"/> gets the option picked.</summary>
    private static VisualElement Segmented(string label, string tooltip, string[] options, int selected, Action<int> changed)
    {
        VisualElement row = FieldRow(label, tooltip);
        var group = new VisualElement();
        group.AddToClassList("rn-segmented");
        for (int i = 0; i < options.Length; i++)
        {
            int option = i;
            var segment = new Button(() =>
            {
                if (option != selected) changed(option);
            })
            {
                text = options[i],
            };
            segment.AddToClassList("rn-segment");
            segment.EnableInClassList("rn-segment--on", i == selected);
            group.Add(segment);
        }
        row.Add(group);
        return row;
    }

    /// <summary>Lines the field's label up with the rest of the Inspector's.</summary>
    private static T Aligned<T>(T field) where T : VisualElement
    {
        field.AddToClassList(BaseField<bool>.alignedFieldUssClassName);
        return field;
    }

    // ------------------------------------------------------------------ framing (F)

    private bool HasFrameBounds() => RoadNetworkTool.HasSelection;

    private Bounds OnGetFrameBounds()
    {
        RoadNetwork network = Network;
        float size = network.Profile.roadWidth * 3f;
        if (RoadNetworkTool.SelectedNodes.Count > 0)
        {
            Bounds? bounds = null;
            foreach (int id in RoadNetworkTool.SelectedNodes)
            {
                if (network.FindNode(id) is not { } n) continue;
                var b = new Bounds(network.transform.TransformPoint(n.position), Vector3.one * size);
                if (bounds is { } current)
                {
                    current.Encapsulate(b);
                    bounds = current;
                }
                else bounds = b;
            }
            if (bounds.HasValue) return bounds.Value;
        }
        if (network.FindRoad(RoadNetworkTool.SelectedRoad) is { } road)
        {
            network.GetBezier(road, out Vector3 p0, out _, out _, out Vector3 p3);
            var bounds = new Bounds(network.transform.TransformPoint(p0), Vector3.one * size);
            bounds.Encapsulate(network.transform.TransformPoint(p3));
            return bounds;
        }
        return new Bounds(network.transform.position, Vector3.one * size);
    }

    // ------------------------------------------------------------------ create menu

    [MenuItem("GameObject/SF E-Seed/Road Network", false, 10)]
    private static void Create(MenuCommand command)
    {
        var go = new GameObject("Road Network");
        GameObjectUtility.SetParentAndAlign(go, command.context as GameObject);
        if (command.context == null && SceneView.lastActiveSceneView != null)
            go.transform.position = Snapping.Snap(SceneView.lastActiveSceneView.pivot, Vector3.one);
        go.AddComponent<RoadNetwork>();
        Undo.RegisterCreatedObjectUndo(go, "Create Road Network");
        Selection.activeGameObject = go;
    }
}

/// <summary>
/// The selection line and a Controls button (the full shortcut list opens in <see cref="RoadControlsPopup"/>), shown
/// while the Road Network tool is active. Kept small so it doesn't cover the Scene view.
/// </summary>
[Overlay(typeof(SceneView), "sf-road-network", "Road Network", true)]
internal sealed class RoadNetworkOverlay : Overlay, ITransientOverlay
{
    public bool visible => ToolManager.activeToolType == typeof(RoadNetworkTool);

    public override VisualElement CreatePanelContent()
    {
        var root = new VisualElement();
        root.style.flexDirection = FlexDirection.Row;
        root.style.alignItems = Align.Center;
        root.style.paddingLeft = root.style.paddingRight = 4;
        root.style.paddingTop = root.style.paddingBottom = 2;

        var status = new Label();
        status.style.unityFontStyleAndWeight = FontStyle.Bold;
        status.style.marginRight = 8;
        root.Add(status);
        root.schedule.Execute(() => status.text = RoadNetworkTool.StatusText).Every(150);

        Button controls = null;
        controls = new Button(() =>
        {
            // worldBound is relative to the Scene view's panel; the popup wants screen space.
            Rect bound = controls.worldBound;
            var screen = new Rect(containerWindow.position.position + bound.position, bound.size);
            RoadControlsPopup.Show(screen);
        })
        {
            text = "Controls",
            tooltip = "Mouse and keyboard controls for the Road Network tool",
        };
        root.Add(controls);
        return root;
    }
}
