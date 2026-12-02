using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

/// <summary>
/// Scene-view editing for a <see cref="RoadNetwork"/>. Roads draw as blue lines with a blue dot per node; plazas add
/// their outline. The selection is static so the Inspector and overlay can show it.
///
/// <list type="bullet">
/// <item>Click a dot or road to select it, drag a dot to move it (Ctrl while dragging, or grid snapping, snaps).</item>
/// <item>Drag a box on empty ground to select several nodes, Ctrl+Click to add or remove one. Dragging any of them,
/// or the X/Z arrows, moves them all.</item>
/// <item>Shift+Click empty ground adds a node, joined to the selected one: click on to lay a road down.</item>
/// <item>Shift+Click a road splits it there (joining the selected node to the split makes a branch); Shift+Click a
/// node joins the selected node to it.</item>
/// <item>With a plaza selected, Shift+Click its outline adds a corner, and a box or Ctrl+Click selects its corners,
/// which then move, switch sharp/smooth and delete together.</item>
/// <item>Delete removes the selection, Escape clears it.</item>
/// </list>
/// </summary>
[EditorTool("Road Network", typeof(RoadNetwork))]
internal sealed class RoadNetworkTool : EditorTool
{
    // ------------------------------------------------------------------ look

    private static readonly Color k_Blue = new(0.23f, 0.51f, 0.96f);
    private static readonly Color k_BlueHover = new(0.45f, 0.67f, 1f);
    private static readonly Color k_BlueSoft = new(0.58f, 0.77f, 0.99f, 0.9f);
    private static readonly Color k_Shadow = new(0.02f, 0.04f, 0.1f, 0.55f);
    private static readonly Color k_Selected = Color.white;

    private const float k_LineWidth = 4f;
    private const float k_ShadowWidth = 8f;
    private const float k_DotSize = 0.07f;
    private const float k_PickDot = 12f;
    private const float k_PickLine = 8f;
    private const int k_LineSamples = 32;

    // ------------------------------------------------------------------ selection

    private static readonly HashSet<int> s_Nodes = new();

    /// <summary>The node clicked last, which Shift+Click extends from; -1 if no node is selected.</summary>
    public static int SelectedNode { get; private set; } = -1;
    /// <summary>Every selected node, <see cref="SelectedNode"/> included.</summary>
    public static IReadOnlyCollection<int> SelectedNodes => s_Nodes;
    /// <summary>The road clicked last, or -1.</summary>
    public static int SelectedRoad { get; private set; } = -1;
    private static readonly HashSet<int> s_Roads = new();
    /// <summary>Every selected road, <see cref="SelectedRoad"/> included.</summary>
    public static IReadOnlyCollection<int> SelectedRoads => s_Roads;

    private static readonly HashSet<int> s_Corners = new();

    /// <summary>The selected plaza's corner clicked last (it carries the arrows), or -1.</summary>
    public static int SelectedCorner { get; private set; } = -1;
    /// <summary>Every selected corner of the selected plaza, <see cref="SelectedCorner"/> included.</summary>
    public static IReadOnlyCollection<int> SelectedCorners => s_Corners;

    public static event Action SelectionChanged;

    public static bool HasSelection => s_Nodes.Count > 0 || s_Roads.Count > 0;

    public static void SelectNode(int id, int corner = -1)
    {
        s_Nodes.Clear();
        s_Nodes.Add(id);
        s_Corners.Clear();
        if (corner >= 0) s_Corners.Add(corner);
        SelectedNode = id;
        SelectedCorner = corner;
        SelectedRoad = -1;
        s_Roads.Clear();
        SelectionChanged?.Invoke();
    }

    /// <summary>Selects corners of plaza <paramref name="plaza"/>, or adds them when <paramref name="additive"/>.</summary>
    public static void SelectCorners(int plaza, IEnumerable<int> corners, bool additive)
    {
        if (SelectedNode != plaza || s_Nodes.Count != 1) SelectNode(plaza);
        if (!additive) s_Corners.Clear();
        foreach (int corner in corners)
        {
            s_Corners.Add(corner);
            SelectedCorner = corner;
        }
        if (s_Corners.Count == 0) SelectedCorner = -1;
        SelectionChanged?.Invoke();
    }

    /// <summary>Ctrl+Click on a corner: adds it to the corner selection, or takes it out.</summary>
    public static void ToggleCorner(int plaza, int corner)
    {
        if (SelectedNode != plaza || s_Nodes.Count != 1) SelectNode(plaza);
        if (s_Corners.Add(corner)) SelectedCorner = corner;
        else
        {
            s_Corners.Remove(corner);
            if (SelectedCorner == corner)
            {
                SelectedCorner = -1;
                foreach (int other in s_Corners) SelectedCorner = other;
            }
        }
        SelectionChanged?.Invoke();
    }

    /// <summary>Selects <paramref name="ids"/>, or adds them to the node selection when <paramref name="additive"/>.</summary>
    public static void SelectNodes(IEnumerable<int> ids, bool additive)
    {
        if (!additive) s_Nodes.Clear();
        foreach (int id in ids)
        {
            s_Nodes.Add(id);
            SelectedNode = id;
        }
        if (s_Nodes.Count == 0) SelectedNode = -1;
        s_Corners.Clear();
        SelectedCorner = SelectedRoad = -1;
        s_Roads.Clear();
        SelectionChanged?.Invoke();
    }

    /// <summary>Ctrl+Click: adds the node to the selection, or takes it out.</summary>
    public static void ToggleNode(int id)
    {
        if (!s_Nodes.Remove(id))
        {
            s_Nodes.Add(id);
            SelectedNode = id;
        }
        else if (SelectedNode == id)
        {
            SelectedNode = -1;
            foreach (int other in s_Nodes) SelectedNode = other;
        }
        s_Corners.Clear();
        SelectedCorner = SelectedRoad = -1;
        s_Roads.Clear();
        SelectionChanged?.Invoke();
    }

    public static void SelectRoad(int id) => SelectRoads(new[] { id }, false);

    /// <summary>Selects roads (the last becomes <see cref="SelectedRoad"/>), or adds them when <paramref name="additive"/>.</summary>
    public static void SelectRoads(IEnumerable<int> ids, bool additive)
    {
        s_Nodes.Clear();
        s_Corners.Clear();
        SelectedNode = SelectedCorner = -1;
        if (!additive) s_Roads.Clear();
        foreach (int id in ids)
        {
            s_Roads.Add(id);
            SelectedRoad = id;
        }
        if (s_Roads.Count == 0) SelectedRoad = -1;
        SelectionChanged?.Invoke();
    }

    /// <summary>Ctrl+Click on a road: adds it to the road selection, or takes it out.</summary>
    public static void ToggleRoad(int id)
    {
        if (s_Roads.Contains(id))
        {
            s_Roads.Remove(id);
            if (SelectedRoad == id)
            {
                SelectedRoad = -1;
                foreach (int other in s_Roads) SelectedRoad = other;
            }
            SelectionChanged?.Invoke();
        }
        else SelectRoads(new[] { id }, true);
    }

    public static void ClearSelection()
    {
        s_Nodes.Clear();
        s_Corners.Clear();
        s_Roads.Clear();
        SelectedNode = SelectedRoad = SelectedCorner = -1;
        SelectionChanged?.Invoke();
    }

    /// <summary>The selected road when it's the only one; its bend handles show then.</summary>
    private static int SingleRoad => s_Roads.Count == 1 ? SelectedRoad : -1;

    /// <summary>One line for the overlay.</summary>
    public static string StatusText { get; private set; } = "Nothing selected";

    // ------------------------------------------------------------------ picking

    private enum HitKind { None, Node, Corner, Tangent, Edge, Road }

    private struct Hit
    {
        public HitKind kind;
        public int id;      // node or road
        public int index;   // corner or edge index; 0/1 for a tangent's start/end
        public float t;     // where on a road
    }

    private Hit m_Hover;
    private Hit m_Drag;
    private Plane m_DragPlane;
    private Vector3 m_DragOffset;
    private bool m_DragRecorded;
    /// <summary>Where each selected node started, while dragging several (local space).</summary>
    private readonly Dictionary<int, Vector3> m_DragStarts = new();
    private Vector3 m_DragAnchor;
    /// <summary>The guide the dragged node is on, if any, for drawing.</summary>
    private Guide m_DragGuide;
    /// <summary>The node a dragged node will join on release, or -1.</summary>
    private int m_DropTarget = -1;
    private int m_DragUndoGroup;
    // A press only becomes a move once the mouse has gone this far (points), so a click doesn't nudge what it selects.
    private Vector2 m_DragPress;
    private bool m_DragLive;
    private const float k_DragThreshold = 6f;
    private static readonly Color k_Drop = new(0.2f, 0.83f, 0.6f);

    /// <summary>The points a dragged plaza corner is lined up with on X and on Z, if any (local space).</summary>
    private Vector3? m_AlignX, m_AlignZ;
    private const float k_AlignSnap = 8f;

    // Box selection: a press on empty ground that moves becomes a marquee.
    private bool m_Marquee;
    private bool m_MarqueeAdditive;
    private Vector2 m_MarqueeStart, m_MarqueeEnd;
    private const float k_MarqueeThreshold = 4f;
    private static Texture2D s_Icon;
    private static GUIStyle s_Pill;

    public override GUIContent toolbarIcon => new(Icon(), "Road Network\nEdit roads, junctions and plazas");

    public override void OnActivated()
    {
        EditorApplication.modifierKeysChanged += SceneView.RepaintAll;
        Undo.undoRedoPerformed += OnUndoRedo;
    }

    public override void OnWillBeDeactivated()
    {
        EditorApplication.modifierKeysChanged -= SceneView.RepaintAll;
        Undo.undoRedoPerformed -= OnUndoRedo;
    }

    private void OnUndoRedo()
    {
        if (target is RoadNetwork network) network.Rebuild();
        SceneView.RepaintAll();
    }

    public override void OnToolGUI(EditorWindow window)
    {
        if (window is not SceneView view || target is not RoadNetwork network) return;
        ValidateSelection(network);

        Event e = Event.current;
        int control = GUIUtility.GetControlID(FocusType.Passive);
        bool dragging = GUIUtility.hotControl == control;

        // The axis gizmo goes first so a press on an arrow is its, not a click on the ground.
        if (!dragging) MoveGizmo(network);

        switch (e.GetTypeForControl(control))
        {
            case EventType.Layout:
                HandleUtility.AddDefaultControl(control);
                break;

            case EventType.MouseMove:
                m_Hover = Pick(network, e.mousePosition);
                view.Repaint();
                break;

            case EventType.MouseDown when e.button == 0 && !e.alt:
                MouseDown(network, e, control);
                break;

            case EventType.MouseDrag when dragging:
                if (m_Marquee) m_MarqueeEnd = e.mousePosition;
                else Drag(network, e);
                e.Use();
                break;

            case EventType.MouseUp when dragging && e.button == 0:
                GUIUtility.hotControl = 0;
                if (m_Marquee) EndMarquee(network);
                if (m_Drag.kind == HitKind.Node && m_DropTarget >= 0) Drop(network);
                m_DropTarget = -1;
                m_Drag = default;
                m_DragGuide = default;
                m_AlignX = m_AlignZ = null;
                m_DragStarts.Clear();
                e.Use();
                break;

            case EventType.ValidateCommand when IsDelete(e.commandName) && HasSelection:
                e.Use();
                break;

            case EventType.ExecuteCommand when IsDelete(e.commandName) && HasSelection:
                DeleteSelection(network);
                e.Use();
                break;

            case EventType.KeyDown when e.keyCode == KeyCode.Escape && HasSelection:
                // Out of the corners back to the plaza first, then out of the selection.
                if (s_Corners.Count > 0) SelectNode(SelectedNode);
                else ClearSelection();
                e.Use();
                break;

            case EventType.Repaint:
                if (!dragging) m_Hover = Pick(network, e.mousePosition);
                Draw(network, view, e, dragging);
                break;
        }
        StatusText = Status(network);
    }

    private static bool IsDelete(string command) => command is "Delete" or "SoftDelete";

    // ------------------------------------------------------------------ input

    private void MouseDown(RoadNetwork network, Event e, int control)
    {
        Hit hit = Pick(network, e.mousePosition);
        if (e.shift)
        {
            Extend(network, hit, e.mousePosition);
            e.Use();
            return;
        }

        switch (hit.kind)
        {
            case HitKind.Node when e.control || e.command:
                ToggleNode(hit.id);
                break;
            case HitKind.Node:
                // Pressing a node that's already in a group keeps the group, so it all moves together.
                if (!s_Nodes.Contains(hit.id) || SelectedCorner >= 0) SelectNode(hit.id);
                else SelectedNode = hit.id;
                BeginDrag(network, hit, network.FindNode(hit.id).position, e, control);
                break;
            case HitKind.Corner when e.control || e.command:
                ToggleCorner(hit.id, hit.index);
                break;
            case HitKind.Corner:
                // As with nodes: pressing a corner that's in a group keeps the group, so it all moves together.
                if (!s_Corners.Contains(hit.index)) SelectNode(hit.id, hit.index);
                else SelectedCorner = hit.index;
                RoadNode plaza = network.FindNode(hit.id);
                if (e.clickCount == 2)
                {
                    ToggleSharp(network, plaza, hit.index);
                    break;
                }
                BeginDrag(network, hit, plaza.position + plaza.outline[hit.index], e, control);
                break;
            case HitKind.Tangent:
                network.GetBezier(network.FindRoad(hit.id), out _, out Vector3 p1, out Vector3 p2, out _);
                BeginDrag(network, hit, hit.index == 0 ? p1 : p2, e, control);
                break;
            case HitKind.Road when e.control || e.command:
                ToggleRoad(hit.id);
                break;
            case HitKind.Road when e.clickCount == 2:
                // The whole street: on through every two-way junction, up to intersections, ends and plazas.
                SelectRoads(network.StreetOf(network.FindRoad(hit.id)).ConvertAll(r => r.id), false);
                SelectedRoad = hit.id;
                break;
            case HitKind.Road:
                SelectRoad(hit.id);
                break;
            default:
                // Empty ground: a box select if the mouse moves, otherwise a click that clears (Ctrl keeps).
                m_Marquee = true;
                m_MarqueeAdditive = e.control || e.command;
                m_MarqueeStart = m_MarqueeEnd = e.mousePosition;
                GUIUtility.hotControl = control;
                break;
        }
        e.Use();
    }

    private void EndMarquee(RoadNetwork network)
    {
        m_Marquee = false;
        Rect rect = MarqueeRect();
        if (rect.width < k_MarqueeThreshold && rect.height < k_MarqueeThreshold)
        {
            if (!m_MarqueeAdditive) ClearSelection();
            return;
        }
        bool Inside(Vector3 local) => rect.Contains(HandleUtility.WorldToGUIPoint(network.transform.TransformPoint(local)));

        // With a plaza selected, the box picks its corners. A box with none of them in it falls through to nodes,
        // so it's still possible to box-select away from the plaza.
        if (SelectedPlaza(network) is { } plaza)
        {
            var corners = new List<int>();
            for (int i = 0; i < plaza.outline.Count; i++)
                if (Inside(plaza.position + plaza.outline[i])) corners.Add(i);
            if (corners.Count > 0)
            {
                SelectCorners(plaza.id, corners, m_MarqueeAdditive);
                return;
            }
        }

        var inside = new List<int>();
        foreach (RoadNode node in network.Nodes)
            if (Inside(node.position)) inside.Add(node.id);
        SelectNodes(inside, m_MarqueeAdditive);
    }

    private Rect MarqueeRect() => Rect.MinMaxRect(Mathf.Min(m_MarqueeStart.x, m_MarqueeEnd.x), Mathf.Min(m_MarqueeStart.y, m_MarqueeEnd.y),
                                                  Mathf.Max(m_MarqueeStart.x, m_MarqueeEnd.x), Mathf.Max(m_MarqueeStart.y, m_MarqueeEnd.y));

    // ------------------------------------------------------------------ axis gizmo

    /// <summary>
    /// X, Y and Z arrows plus an XZ square at the selection: the selected plaza corner, else the node clicked last.
    /// Each drags along the network's own axes and moves every selected node; Ctrl snaps, as with Unity's Move tool.
    /// Y raises or lowers points, so roads between different heights ramp; corners and wall points have no Y arrow,
    /// as they sit at their plaza's height.
    /// </summary>
    private void MoveGizmo(RoadNetwork network)
    {
        if (!GizmoPivot(network, out Vector3 pivot)) return;
        Transform t = network.transform;
        float size = HandleUtility.GetHandleSize(pivot) * 1.1f;
        Vector3 snap = EditorSnapSettings.move;
        RoadNode active = SelectedCorner < 0 ? network.FindNode(SelectedNode) : null;
        bool vertical = active != null && network.WallOf(active) == null;

        EditorGUI.BeginChangeCheck();
        Handles.color = Handles.xAxisColor;
        Vector3 moved = Handles.Slider(GUIUtility.GetControlID(FocusType.Passive), pivot, t.right, size, ArrowCap, snap.x);
        Handles.color = Handles.zAxisColor;
        moved = Handles.Slider(GUIUtility.GetControlID(FocusType.Passive), moved, t.forward, size, ArrowCap, snap.z);
        int yId = GUIUtility.GetControlID(FocusType.Passive);
        if (vertical)
        {
            Handles.color = Handles.yAxisColor;
            moved = Handles.Slider(yId, moved, t.up, size, ArrowCap, snap.y);
        }
        Handles.color = Handles.yAxisColor;
        Vector3 offset = (t.right + t.forward) * (size * 0.3f);
        moved = Handles.Slider2D(GUIUtility.GetControlID(FocusType.Passive), moved, offset, t.up, t.right, t.forward,
                                 size * 0.08f, PlaneCap, new Vector2(snap.x, snap.z), false);
        if (EditorGUI.EndChangeCheck()) MoveSelection(network, moved - pivot);

        if (Event.current.type != EventType.Repaint) return;
        Handles.BeginGUI();
        Label(pivot + t.right * size * 1.18f, "X", Handles.xAxisColor);
        Label(pivot + t.forward * size * 1.18f, "Z", Handles.zAxisColor);
        if (vertical) Label(pivot + t.up * size * 1.18f, "Y", Handles.yAxisColor);
        Handles.EndGUI();
        // While raising a point: its height and the steepest grade among the roads it changes.
        if (vertical && GUIUtility.hotControl == yId) Pill(pivot, HeightText(network, active));
    }

    private static string HeightText(RoadNetwork network, RoadNode node)
    {
        string text = $"Height {node.position.y:0.##} m";
        List<RoadSegment> roads = network.RoadsAt(node.id);
        if (roads.Count == 0) return text;
        float steepest = 0f;
        foreach (RoadSegment road in roads) steepest = Mathf.Max(steepest, Mathf.Abs(Grade(network, road)));
        return text + $" · grade {steepest * 100f:0.#}%";
    }

    /// <summary>A road's average grade: rise over its horizontal run, start to end (signed, 0.05 is 5%).</summary>
    public static float Grade(RoadNetwork network, RoadSegment road)
    {
        network.GetBezier(road, out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);
        float run = 0f;
        Vector3 previous = p0;
        for (int i = 1; i <= 16; i++)
        {
            Vector3 p = RoadMeshBuilder.Bezier(p0, p1, p2, p3, i / 16f);
            run += Flat(p - previous).magnitude;
            previous = p;
        }
        return run > 1e-3f ? (p3.y - p0.y) / run : 0f;
    }

    private static bool GizmoPivot(RoadNetwork network, out Vector3 pivot)
    {
        pivot = default;
        RoadNode plaza = SelectedPlaza(network);
        if (plaza != null && SelectedCorner >= 0)
        {
            pivot = network.transform.TransformPoint(plaza.position + plaza.outline[SelectedCorner]);
            return true;
        }
        // On the point clicked last (the ringed one), as Unity's Pivot mode does: a group's centre floats in empty
        // space and reads as misplaced. Dragging still moves the whole group.
        if (!s_Nodes.Contains(SelectedNode) || network.FindNode(SelectedNode) is not { } active) return false;
        pivot = network.transform.TransformPoint(active.position);
        return true;
    }

    /// <summary>Moves the selected corners, or else every selected node, by <paramref name="worldDelta"/>.</summary>
    private static void MoveSelection(RoadNetwork network, Vector3 worldDelta)
    {
        Vector3 delta = network.transform.InverseTransformVector(worldDelta);
        Undo.RecordObject(network, "Move Road Points");
        RoadNode plaza = SelectedPlaza(network);
        if (plaza != null && s_Corners.Count > 0)
            foreach (int corner in s_Corners) plaza.outline[corner] += new Vector3(delta.x, 0f, delta.z);
        else
            foreach (int id in s_Nodes)
            {
                if (network.FindNode(id) is not { } node) continue;
                node.position += delta;
                if (network.WallOf(node) != null) network.PlaceWallPoint(node, node.position);
            }
        network.Rebuild();
        SelectionChanged?.Invoke();
    }

    /// <summary>
    /// An arrow in the tool's style: a shadowed shaft from the point's selection ring out to a cone, brighter when
    /// hovered. The shaft starts at the ring, not the centre, so a press on the dot itself still grabs the dot.
    /// </summary>
    private static void ArrowCap(int id, Vector3 position, Quaternion rotation, float size, EventType eventType)
    {
        Vector3 direction = rotation * Vector3.forward;
        // The ring is k_DotSize × 1.55 of a handle size; the gizmo is 1.1 handle sizes long.
        Vector3 start = position + direction * size * (k_DotSize * 1.55f / 1.1f);
        Vector3 tip = position + direction * size * 0.88f;
        switch (eventType)
        {
            case EventType.Layout:
            case EventType.MouseMove:
                HandleUtility.AddControl(id, Mathf.Min(HandleUtility.DistanceToLine(start, tip),
                                                       HandleUtility.DistanceToCircle(tip, size * 0.1f)));
                break;
            case EventType.Repaint:
                Color color = AxisColor(id, Handles.color);
                Handles.color = k_Shadow;
                Handles.DrawAAPolyLine(7f, start, tip);
                Handles.color = color;
                Handles.DrawAAPolyLine(3.5f, start, tip);
                Handles.ConeHandleCap(id, tip, rotation, size * 0.16f, EventType.Repaint);
                break;
        }
    }

    /// <summary>A small filled square for dragging on both axes at once.</summary>
    private static void PlaneCap(int id, Vector3 position, Quaternion rotation, float size, EventType eventType)
    {
        switch (eventType)
        {
            case EventType.Layout:
            case EventType.MouseMove:
                HandleUtility.AddControl(id, HandleUtility.DistanceToRectangle(position, rotation, size));
                break;
            case EventType.Repaint:
                Vector3 a = rotation * Vector3.right * size, b = rotation * Vector3.up * size;
                var corners = new[] { position - a - b, position + a - b, position + a + b, position - a + b };
                Color color = AxisColor(id, Handles.color);
                Handles.DrawSolidRectangleWithOutline(corners, new Color(color.r, color.g, color.b, 0.35f), color);
                break;
        }
    }

    /// <summary>Hovered and dragged handles light up, as Unity's own do.</summary>
    private static Color AxisColor(int id, Color color)
    {
        if (GUIUtility.hotControl == id) return Handles.selectedColor;
        if (GUIUtility.hotControl == 0 && HandleUtility.nearestControl == id) return Color.Lerp(color, Color.white, 0.4f);
        return color;
    }

    private static void Label(Vector3 world, string text, Color color)
    {
        Vector2 gui = HandleUtility.WorldToGUIPoint(world);
        var style = new GUIStyle(EditorStyles.boldLabel) { normal = { textColor = color }, alignment = TextAnchor.MiddleCenter };
        GUI.Label(new Rect(gui.x - 10f, gui.y - 10f, 20f, 20f), text, style);
    }

    /// <summary>
    /// Switches a plaza corner between sharp and smooth; if it's one of several selected corners, they all follow it.
    /// Turning one smooth also turns the outline's smoothing on.
    /// </summary>
    public static void ToggleSharp(RoadNetwork network, RoadNode plaza, int corner)
    {
        Undo.RecordObject(network, "Toggle Plaza Corner");
        bool sharp = !plaza.IsSharp(corner);
        if (!sharp && !plaza.smoothOutline)
        {
            // Smoothing was off, so every corner read as sharp: keep the others that way.
            for (int i = 0; i < plaza.outline.Count; i++) plaza.SetSharp(i, true);
            plaza.smoothOutline = true;
        }
        if (SelectedNode == plaza.id && s_Corners.Contains(corner))
            foreach (int selected in s_Corners) plaza.SetSharp(selected, sharp);
        else
            plaza.SetSharp(corner, sharp);
        network.Rebuild();
        SelectionChanged?.Invoke();
        SceneView.RepaintAll();
    }

    private void BeginDrag(RoadNetwork network, Hit hit, Vector3 local, Event e, int control)
    {
        Vector3 world = network.transform.TransformPoint(local);
        m_DragPlane = new Plane(network.transform.up, world);
        m_DragOffset = RayOnPlane(m_DragPlane, e.mousePosition, out Vector3 onPlane) ? world - onPlane : Vector3.zero;
        m_Drag = hit;
        m_DragRecorded = false;
        m_DragPress = e.mousePosition;
        m_DragLive = false;
        m_DragAnchor = local;
        m_DragStarts.Clear();
        if (hit.kind == HitKind.Node)
            foreach (int id in s_Nodes)
                if (network.FindNode(id) is { } node) m_DragStarts[id] = node.position;
        if (hit.kind == HitKind.Corner && network.FindNode(hit.id) is { } plaza)
            foreach (int corner in s_Corners)
                m_DragStarts[corner] = plaza.outline[corner];
        GUIUtility.hotControl = control;
    }

    private void Drag(RoadNetwork network, Event e)
    {
        if (!m_DragLive)
        {
            if ((e.mousePosition - m_DragPress).magnitude < k_DragThreshold) return;
            m_DragLive = true;
        }
        if (!RayOnPlane(m_DragPlane, e.mousePosition, out Vector3 world)) return;
        world += m_DragOffset;
        if (e.control || EditorSnapSettings.gridSnapActive) world = Snapping.Snap(world, EditorSnapSettings.move);
        Vector3 local = network.transform.InverseTransformPoint(world);

        if (!m_DragRecorded)
        {
            Undo.RecordObject(network, "Edit Road Network");
            m_DragUndoGroup = Undo.GetCurrentGroup();
            m_DragRecorded = true;
        }

        switch (m_Drag.kind)
        {
            case HitKind.Node:
                // The grabbed node follows the mouse, pulled onto a guide line when near one; the rest of the group
                // keeps its offsets.
                RoadNode grabbed = network.FindNode(m_Drag.id);
                m_DropTarget = -1;
                m_DragGuide = default;
                if (grabbed != null && network.WallOf(grabbed) != null)
                {
                    // A wall point slides along its plaza's wall (the guides and joining don't apply).
                    network.PlaceWallPoint(grabbed, local);
                    local = grabbed.position;
                }
                else
                {
                    // Over another node (or inside a plaza): snap onto it, ready to join on release. Else the guides.
                    m_DropTarget = DropTarget(network, e.mousePosition, local);
                    if (m_DropTarget >= 0) local = network.FindNode(m_DropTarget).position;
                    else if (grabbed != null)
                        SnapToGuides(network, DragGuides(network, grabbed, m_DragAnchor), false, ref local, out m_DragGuide);
                }
                Vector3 delta = local - m_DragAnchor;
                foreach (KeyValuePair<int, Vector3> start in m_DragStarts)
                {
                    if (network.FindNode(start.Key) is not { } node) continue;
                    node.position = start.Value + delta;
                    // Wall points in the group stay on their walls.
                    if (network.WallOf(node) != null) network.PlaceWallPoint(node, node.position);
                }
                break;
            case HitKind.Corner:
                // Same for corners (keyed by outline index): the grabbed one follows the mouse, the rest keep up.
                RoadNode plaza = network.FindNode(m_Drag.id);
                // Illustrator-style alignment, unless Ctrl asked for the grid instead.
                if (!e.control) AlignCorner(network, plaza, ref local);
                Vector3 shift = local - m_DragAnchor;
                foreach (KeyValuePair<int, Vector3> start in m_DragStarts)
                    if (start.Key < plaza.outline.Count) plaza.outline[start.Key] = start.Value + new Vector3(shift.x, 0f, shift.z);
                break;
            case HitKind.Tangent:
                RoadSegment road = network.FindRoad(m_Drag.id);
                if (m_Drag.index == 0)
                {
                    road.customStartTangent = true;
                    road.startTangent = local - network.FindNode(road.startNode).position;
                }
                else
                {
                    road.customEndTangent = true;
                    road.endTangent = local - network.FindNode(road.endNode).position;
                }
                break;
        }
        network.Rebuild();
        SelectionChanged?.Invoke();
    }

    /// <summary>Shift+Click: extend from the selected node, branch into a road, or add a plaza corner.</summary>
    private void Extend(RoadNetwork network, Hit hit, Vector2 mouse)
    {
        Undo.RecordObject(network, "Add Road");
        RoadNode from = SelectedNode >= 0 ? network.FindNode(SelectedNode) : null;

        if (hit.kind == HitKind.Edge)
        {
            RoadNode plaza = network.FindNode(hit.id);
            if (Ground(network, mouse, out Vector3 point))
            {
                plaza.InsertCorner(hit.index + 1, new Vector3(point.x - plaza.position.x, 0f, point.z - plaza.position.z));
                SelectNode(plaza.id, hit.index + 1);
                network.Rebuild();
            }
            return;
        }

        RoadNode to;
        switch (hit.kind)
        {
            case HitKind.Corner:
            case HitKind.Tangent:
                return;
            case HitKind.Node:
                to = network.FindNode(hit.id);
                break;
            case HitKind.Road:
                to = network.SplitRoad(network.FindRoad(hit.id), hit.t);
                break;
            default:
                if (!GuidedGround(network, mouse, out Vector3 point, out _)) return;
                to = network.AddNode(point);
                break;
        }
        if (from != null && from != to) network.Connect(from.id, to.id);
        SelectNode(to.id);
        network.Rebuild();
    }

    private static void DeleteSelection(RoadNetwork network)
    {
        Undo.RecordObject(network, "Delete Road Network Selection");
        RoadNode node = SelectedNode >= 0 ? network.FindNode(SelectedNode) : null;
        if (node != null && s_Corners.Count > 0)
        {
            // Highest index first so the rest keep their places. A plaza needs three corners, so it stops there.
            var corners = new List<int>(s_Corners);
            corners.Sort((a, b) => b.CompareTo(a));
            foreach (int corner in corners)
                if (node.outline.Count > 3) node.RemoveCorner(corner);
            SelectNode(node.id);
        }
        else if (s_Nodes.Count > 0)
        {
            foreach (int id in s_Nodes) network.RemoveNode(id);
            ClearSelection();
        }
        else if (s_Roads.Count > 0)
        {
            foreach (int id in s_Roads) network.RemoveRoad(id);
            ClearSelection();
        }
        network.Rebuild();
    }

    private static void ValidateSelection(RoadNetwork network)
    {
        // Nodes can vanish under the selection through Undo, the Inspector or the CLI.
        if (s_Nodes.RemoveWhere(id => network.FindNode(id) == null) > 0)
        {
            if (!s_Nodes.Contains(SelectedNode))
            {
                SelectedNode = -1;
                foreach (int id in s_Nodes) SelectedNode = id;
                SelectedCorner = -1;
            }
            SelectionChanged?.Invoke();
        }
        RoadNode node = SelectedNode >= 0 ? network.FindNode(SelectedNode) : null;
        if (node != null && s_Corners.RemoveWhere(c => c >= node.outline.Count || node.kind != RoadNodeKind.Plaza) > 0)
        {
            if (!s_Corners.Contains(SelectedCorner))
            {
                SelectedCorner = -1;
                foreach (int c in s_Corners) SelectedCorner = c;
            }
            SelectionChanged?.Invoke();
        }
        if (s_Roads.RemoveWhere(id => network.FindRoad(id) == null) > 0)
        {
            if (!s_Roads.Contains(SelectedRoad))
            {
                SelectedRoad = -1;
                foreach (int id in s_Roads) SelectedRoad = id;
            }
            SelectionChanged?.Invoke();
        }
    }

    /// <summary>The point under the mouse on the horizontal plane through the selected node (or the network), in local space.</summary>
    /// <summary>A line the next point snaps onto: straight on from the selected node, or square off it.</summary>
    private struct Guide
    {
        public string name;       // null when nothing snapped
        public Vector3 origin;    // local space
        public Vector3 direction; // local, horizontal, unit
        public float distance;    // along it, metres
    }

    private const float k_GuideSnap = 14f;
    private static readonly Color k_GuideColor = new(1f, 0.85f, 0.35f, 0.9f);

    /// <summary>
    /// <see cref="Ground"/>, pulled onto a guide from the selected node when the mouse is within
    /// <see cref="k_GuideSnap"/> pixels of one. A node at the end of one road guides straight on along that road and
    /// square off it to both sides; a lone node guides along the network's X and Z. With Ctrl (or grid snapping)
    /// the distance along the guide snaps to the grid step, so the point stays on the line.
    /// </summary>
    private static bool GuidedGround(RoadNetwork network, Vector2 mouse, out Vector3 local, out Guide guide)
    {
        guide = default;
        if (!Ground(network, mouse, out local)) return false;
        RoadNode from = s_Nodes.Count == 1 && SelectedNode >= 0 ? network.FindNode(SelectedNode) : null;
        if (from == null || from.kind == RoadNodeKind.Plaza) return true;

        var guides = new List<(string, Vector3)>();
        List<RoadSegment> roads = network.RoadsAt(from.id);
        if (roads.Count == 1)
        {
            // Straight on: out of the node the way the road arrives into it.
            network.GetBezier(roads[0], out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);
            Vector3 on = roads[0].startNode == from.id ? p0 - p1 : p3 - p2;
            if (Flat(on).sqrMagnitude < 1e-6f) on = roads[0].startNode == from.id ? p0 - p3 : p3 - p0;
            on = Flat(on).normalized;
            Vector3 side = new(-on.z, 0f, on.x);
            guides.Add(("Straight", on));
            guides.Add(("90°", side));
            guides.Add(("90°", -side));
        }
        else if (roads.Count == 0)
        {
            guides.Add(("X", Vector3.right));
            guides.Add(("X", Vector3.left));
            guides.Add(("Z", Vector3.forward));
            guides.Add(("Z", Vector3.back));
        }
        else return true; // a junction already has its own directions; extending from it is free

        var lines = new List<(string, Vector3, Vector3)>();
        foreach ((string name, Vector3 direction) in guides) lines.Add((name, from.position, direction));
        SnapToGuides(network, lines, true, ref local, out guide);
        return true;
    }

    /// <summary>
    /// Pulls <paramref name="local"/> onto the nearest of <paramref name="lines"/> (name, origin, unit horizontal
    /// direction) within <see cref="k_GuideSnap"/> pixels. <paramref name="rays"/> uses only the side ahead of each
    /// origin. With Ctrl (or grid snapping) the distance from the origin snaps to the grid step. Height is kept.
    /// </summary>
    private static bool SnapToGuides(RoadNetwork network, List<(string, Vector3, Vector3)> lines, bool rays,
                                     ref Vector3 local, out Guide guide)
    {
        guide = default;
        Transform t = network.transform;
        Vector2 mouse = HandleUtility.WorldToGUIPoint(t.TransformPoint(local));
        float best = k_GuideSnap;
        foreach ((string name, Vector3 origin, Vector3 direction) in lines)
        {
            float along = Vector3.Dot(Flat(local - origin), direction);
            if (rays && along <= 0.1f) continue;
            Vector3 onLine = origin + direction * along;
            onLine.y = local.y;
            float pixels = Vector2.Distance(HandleUtility.WorldToGUIPoint(t.TransformPoint(onLine)), mouse);
            if (pixels >= best) continue;
            best = pixels;
            guide = new Guide { name = name, origin = origin, direction = direction, distance = along };
        }
        if (guide.name == null) return false;

        if (Event.current.control || EditorSnapSettings.gridSnapActive)
        {
            float step = Mathf.Max(0.01f, EditorSnapSettings.move.x);
            float snapped = Mathf.Round(guide.distance / step) * step;
            guide.distance = rays ? Mathf.Max(step, snapped) : snapped;
        }
        float y = local.y;
        local = guide.origin + guide.direction * guide.distance;
        local.y = y;
        return true;
    }

    /// <summary>
    /// Lines a dragged node can snap to: along each of its roads from the neighbour (lengthen or shorten without
    /// turning), in line with a neighbour's other road, and X/Z through where the drag began. Neighbours that are
    /// moving with the drag don't count.
    /// </summary>
    private List<(string, Vector3, Vector3)> DragGuides(RoadNetwork network, RoadNode node, Vector3 start)
    {
        var lines = new List<(string, Vector3, Vector3)>
        {
            ("X", start, Vector3.right),
            ("Z", start, Vector3.forward),
        };
        foreach (RoadSegment road in network.RoadsAt(node.id))
        {
            int neighbourId = road.startNode == node.id ? road.endNode : road.startNode;
            if (m_DragStarts.ContainsKey(neighbourId) || network.FindNode(neighbourId) is not { } neighbour) continue;

            // Off a plaza's wall the line runs square out of the wall, so the road leaves it straight.
            if (network.WallOf(neighbour) is { } plaza)
            {
                RoadMeshBuilder.OutlinePoint(RoadMeshBuilder.PlazaOutline(plaza), neighbour.wallT, out Vector3 outward);
                outward = Flat(outward);
                if (outward.sqrMagnitude > 1e-6f) lines.Add(("Square to wall", neighbour.position, outward.normalized));
                continue;
            }

            Vector3 along = Flat(start - neighbour.position);
            if (along.sqrMagnitude > 1e-4f) lines.Add(("Along road", neighbour.position, along.normalized));

            // In line with the neighbour's other road, when it has exactly one.
            List<RoadSegment> beyond = network.RoadsAt(neighbourId);
            if (neighbour.kind != RoadNodeKind.Junction || beyond.Count != 2) continue;
            RoadSegment other = beyond[0] == road ? beyond[1] : beyond[0];
            int farId = other.startNode == neighbourId ? other.endNode : other.startNode;
            if (network.FindNode(farId) is not { } far) continue;
            Vector3 straight = Flat(neighbour.position - far.position);
            if (straight.sqrMagnitude > 1e-4f) lines.Add(("In line", neighbour.position, straight.normalized));
        }
        return lines;
    }

    private static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);

    private static bool Ground(RoadNetwork network, Vector2 mouse, out Vector3 local)
    {
        RoadNode reference = SelectedNode >= 0 ? network.FindNode(SelectedNode) : null;
        Vector3 origin = network.transform.TransformPoint(reference?.position ?? Vector3.zero);
        local = default;
        if (!RayOnPlane(new Plane(network.transform.up, origin), mouse, out Vector3 world)) return false;
        if (Event.current.control || EditorSnapSettings.gridSnapActive) world = Snapping.Snap(world, EditorSnapSettings.move);
        local = network.transform.InverseTransformPoint(world);
        return true;
    }

    private static bool RayOnPlane(Plane plane, Vector2 mouse, out Vector3 point)
    {
        Ray ray = HandleUtility.GUIPointToWorldRay(mouse);
        point = default;
        if (!plane.Raycast(ray, out float enter)) return false;
        point = ray.GetPoint(enter);
        return true;
    }

    /// <summary>What's under the mouse. Handles of the selection win over dots, dots over lines.</summary>
    private static Hit Pick(RoadNetwork network, Vector2 mouse)
    {
        Transform t = network.transform;
        var best = new Hit();
        float bestDistance = k_PickDot;

        void Consider(HitKind kind, int id, int index, Vector3 local)
        {
            float d = Vector2.Distance(HandleUtility.WorldToGUIPoint(t.TransformPoint(local)), mouse);
            if (d >= bestDistance) return;
            bestDistance = d;
            best = new Hit { kind = kind, id = id, index = index };
        }

        RoadSegment selectedRoad = SingleRoad >= 0 ? network.FindRoad(SingleRoad) : null;
        if (selectedRoad != null)
        {
            network.GetBezier(selectedRoad, out _, out Vector3 p1, out Vector3 p2, out _);
            Consider(HitKind.Tangent, selectedRoad.id, 0, p1);
            Consider(HitKind.Tangent, selectedRoad.id, 1, p2);
        }
        RoadNode plaza = SelectedPlaza(network);
        if (plaza != null)
            for (int i = 0; i < plaza.outline.Count; i++)
                Consider(HitKind.Corner, plaza.id, i, plaza.position + plaza.outline[i]);
        if (best.kind != HitKind.None) return best;

        foreach (RoadNode node in network.Nodes) Consider(HitKind.Node, node.id, 0, node.position);
        if (best.kind != HitKind.None) return best;

        bestDistance = k_PickLine;
        if (plaza != null)
        {
            int n = plaza.outline.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = HandleUtility.WorldToGUIPoint(t.TransformPoint(plaza.position + plaza.outline[i]));
                Vector2 b = HandleUtility.WorldToGUIPoint(t.TransformPoint(plaza.position + plaza.outline[(i + 1) % n]));
                float d = HandleUtility.DistancePointToLineSegment(mouse, a, b);
                if (d >= bestDistance) continue;
                bestDistance = d;
                best = new Hit { kind = HitKind.Edge, id = plaza.id, index = i };
            }
            if (best.kind != HitKind.None) return best;
        }

        foreach (RoadSegment road in network.Roads)
        {
            network.GetBezier(road, out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);
            Vector2 previous = HandleUtility.WorldToGUIPoint(t.TransformPoint(p0));
            for (int i = 1; i <= k_LineSamples; i++)
            {
                float u = i / (float)k_LineSamples;
                Vector2 current = HandleUtility.WorldToGUIPoint(t.TransformPoint(RoadMeshBuilder.Bezier(p0, p1, p2, p3, u)));
                float d = HandleUtility.DistancePointToLineSegment(mouse, previous, current);
                if (d < bestDistance)
                {
                    // Where along this sample span the mouse sits, for splitting.
                    Vector2 span = current - previous;
                    float f = span.sqrMagnitude > 1e-4f ? Mathf.Clamp01(Vector2.Dot(mouse - previous, span) / span.sqrMagnitude) : 0f;
                    bestDistance = d;
                    best = new Hit { kind = HitKind.Road, id = road.id, t = (i - 1 + f) / k_LineSamples };
                }
                previous = current;
            }
        }
        return best;
    }

    /// <summary>The selected plaza, when it's the only thing selected (its outline is editable then).</summary>
    private static RoadNode SelectedPlaza(RoadNetwork network)
    {
        RoadNode node = SelectedNode >= 0 && s_Nodes.Count == 1 ? network.FindNode(SelectedNode) : null;
        return node is { kind: RoadNodeKind.Plaza } ? node : null;
    }

    // ------------------------------------------------------------------ drawing

    private void Draw(RoadNetwork network, SceneView view, Event e, bool dragging)
    {
        Transform t = network.transform;
        Vector3 facing = view.camera.transform.forward;

        // Plaza outlines under everything else.
        foreach (RoadNode node in network.Nodes)
        {
            if (node.kind != RoadNodeKind.Plaza) continue;
            List<Vector3> outline = RoadMeshBuilder.PlazaOutline(node);
            if (outline.Count < 3) continue;
            var loop = new Vector3[outline.Count + 1];
            for (int i = 0; i <= outline.Count; i++) loop[i] = t.TransformPoint(outline[i % outline.Count]);
            Line(loop, 3f, k_BlueSoft);
        }

        foreach (RoadSegment road in network.Roads)
        {
            bool selected = s_Roads.Contains(road.id);
            bool hovered = m_Hover.kind == HitKind.Road && m_Hover.id == road.id;
            Line(RoadPoints(network, road), selected ? k_LineWidth + 1.5f : k_LineWidth,
                 selected ? k_Selected : hovered ? k_BlueHover : k_Blue);
        }

        RoadNode plaza = SelectedPlaza(network);
        if (plaza != null)
        {
            // The corners the user drags, joined by a dashed control polygon.
            int n = plaza.outline.Count;
            for (int i = 0; i < n; i++)
            {
                Vector3 a = t.TransformPoint(plaza.position + plaza.outline[i]);
                Vector3 b = t.TransformPoint(plaza.position + plaza.outline[(i + 1) % n]);
                bool edgeHovered = m_Hover.kind == HitKind.Edge && m_Hover.index == i && e.shift;
                Dashed(a, b, edgeHovered ? k_Selected : k_BlueSoft);
            }
            for (int i = 0; i < n; i++)
            {
                bool hovered = m_Hover.kind == HitKind.Corner && m_Hover.index == i;
                Vector3 p = t.TransformPoint(plaza.position + plaza.outline[i]);
                bool selected = s_Corners.Contains(i);
                if (plaza.IsSharp(i)) Square(p, view.camera.transform, 0.65f, k_BlueSoft, selected, hovered);
                else Dot(p, facing, 0.65f, k_BlueSoft, selected, hovered);
            }
        }

        RoadSegment selectedRoad = SingleRoad >= 0 ? network.FindRoad(SingleRoad) : null;
        if (selectedRoad != null)
        {
            network.GetBezier(selectedRoad, out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);
            Tangent(t.TransformPoint(p0), t.TransformPoint(p1), facing, selectedRoad.customStartTangent,
                    m_Hover.kind == HitKind.Tangent && m_Hover.index == 0);
            Tangent(t.TransformPoint(p3), t.TransformPoint(p2), facing, selectedRoad.customEndTangent,
                    m_Hover.kind == HitKind.Tangent && m_Hover.index == 1);
        }

        foreach (RoadNode node in network.Nodes)
        {
            bool hovered = m_Hover.kind == HitKind.Node && m_Hover.id == node.id;
            bool selected = s_Nodes.Contains(node.id) && s_Corners.Count == 0;
            bool dropTarget = dragging && node.id == m_DropTarget;
            Vector3 p = t.TransformPoint(node.position);
            if (dropTarget)
            {
                // The node the drag will join: green, enlarged, with a ring and what releasing will do.
                Dot(p, facing, 1.6f, k_Drop, false, false);
                Handles.color = k_Drop;
                Handles.DrawWireDisc(p, facing, HandleUtility.GetHandleSize(p) * k_DotSize * 2.6f, 3f);
                Pill(p, node.kind == RoadNodeKind.Plaza ? "Release to connect to plaza" : "Release to connect");
                continue;
            }
            if (dragging && node.id == m_Drag.id && m_DropTarget >= 0) continue; // sitting on the target; drawn as it
            Dot(p, facing, node.kind == RoadNodeKind.Plaza ? 1.25f : 1f, k_Blue, selected, hovered);
            if (!selected && network.WallOf(node) != null)
            {
                // A wall point: a thin light ring, so it reads as pinned to the plaza's wall.
                Handles.color = k_BlueSoft;
                Handles.DrawWireDisc(p, facing, HandleUtility.GetHandleSize(p) * k_DotSize * 1.35f, 1.5f);
            }
            if (node.kind == RoadNodeKind.Plaza)
            {
                // A plaza's dot has a hole, so it reads apart from a junction's.
                Handles.color = Color.white;
                Handles.DrawSolidDisc(p, facing, HandleUtility.GetHandleSize(p) * k_DotSize * 0.4f);
            }
        }

        if (e.shift && !dragging && EditorWindow.mouseOverWindow == view) Preview(network, e.mousePosition, facing);
        if (m_Marquee && dragging) DrawMarquee();
        if (dragging && m_Drag.kind == HitKind.Node && m_DragGuide.name != null) DrawDragGuide(network);
        if (dragging && m_Drag.kind == HitKind.Corner) DrawAlignment(network);
    }

    /// <summary>
    /// The node a lone dragged node would join if released now: the dot under the mouse, else the plaza whose outline
    /// <paramref name="local"/> is inside. Never the dragged node or one it's already joined to (that would only
    /// collapse their road). -1 for none, or when a group is being dragged.
    /// </summary>
    private int DropTarget(RoadNetwork network, Vector2 mouse, Vector3 local)
    {
        if (m_DragStarts.Count != 1) return -1;
        int dragged = m_Drag.id;
        var neighbours = new HashSet<int> { dragged };
        foreach (RoadSegment road in network.RoadsAt(dragged))
            neighbours.Add(road.startNode == dragged ? road.endNode : road.startNode);

        Transform t = network.transform;
        int best = -1;
        float bestDistance = k_PickDot * 1.3f;
        foreach (RoadNode node in network.Nodes)
        {
            if (neighbours.Contains(node.id)) continue;
            float d = Vector2.Distance(HandleUtility.WorldToGUIPoint(t.TransformPoint(node.position)), mouse);
            if (d >= bestDistance) continue;
            bestDistance = d;
            best = node.id;
        }
        if (best >= 0) return best;

        foreach (RoadNode node in network.Nodes)
        {
            if (node.kind != RoadNodeKind.Plaza || neighbours.Contains(node.id)) continue;
            if (InsideOutline(RoadMeshBuilder.PlazaOutline(node), local)) return node.id;
        }
        return -1;
    }

    private static bool InsideOutline(List<Vector3> outline, Vector3 p)
    {
        bool inside = false;
        for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
        {
            Vector3 a = outline[i], b = outline[j];
            if ((a.z > p.z) != (b.z > p.z) && p.x < (b.x - a.x) * (p.z - a.z) / (b.z - a.z) + a.x)
                inside = !inside;
        }
        return inside;
    }

    /// <summary>Releases the dragged node onto <see cref="m_DropTarget"/>: welds it in and selects the target.</summary>
    private void Drop(RoadNetwork network)
    {
        // Folded into the drag's Undo step, so one Ctrl+Z puts the node back where it started, unjoined.
        Undo.RecordObject(network, "Connect Road Nodes");
        network.MergeNode(m_Drag.id, m_DropTarget);
        if (m_DragRecorded) Undo.CollapseUndoOperations(m_DragUndoGroup);
        SelectNode(m_DropTarget);
        network.Rebuild();
    }

    /// <summary>
    /// Snaps the dragged corner (<paramref name="local"/>, network space) so its X and, separately, its Z match a
    /// nearby point's: the plaza's other corners (not the ones moving with it), its centre, and the road nodes. Each
    /// axis takes the closest match within <see cref="k_AlignSnap"/> pixels, measured on screen.
    /// </summary>
    private void AlignCorner(RoadNetwork network, RoadNode plaza, ref Vector3 local)
    {
        m_AlignX = m_AlignZ = null;
        Transform t = network.transform;
        Vector3 raw = local;
        Vector2 here = HandleUtility.WorldToGUIPoint(t.TransformPoint(raw));
        float bestX = k_AlignSnap, bestZ = k_AlignSnap;

        void Consider(Vector3 p)
        {
            // How far the corner would travel on screen to take this point's X (or Z).
            float dx = Vector2.Distance(HandleUtility.WorldToGUIPoint(t.TransformPoint(new Vector3(p.x, raw.y, raw.z))), here);
            if (dx < bestX)
            {
                bestX = dx;
                m_AlignX = p;
            }
            float dz = Vector2.Distance(HandleUtility.WorldToGUIPoint(t.TransformPoint(new Vector3(raw.x, raw.y, p.z))), here);
            if (dz < bestZ)
            {
                bestZ = dz;
                m_AlignZ = p;
            }
        }

        for (int i = 0; i < plaza.outline.Count; i++)
            if (!m_DragStarts.ContainsKey(i)) Consider(plaza.position + plaza.outline[i]);
        foreach (RoadNode node in network.Nodes) Consider(node.position);

        if (m_AlignX is { } x) local.x = x.x;
        if (m_AlignZ is { } z) local.z = z.z;
    }

    /// <summary>Dashed lines from the dragged corner to whatever it's lined up with, with a cross at each end.</summary>
    private void DrawAlignment(RoadNetwork network)
    {
        if (network.FindNode(m_Drag.id) is not { } plaza || m_Drag.index >= plaza.outline.Count) return;
        Transform t = network.transform;
        Vector3 corner = plaza.position + plaza.outline[m_Drag.index];
        foreach (Vector3? target in new[] { m_AlignX, m_AlignZ })
        {
            if (target is not { } p) continue;
            Vector3 a = t.TransformPoint(new Vector3(p.x, corner.y, p.z)), b = t.TransformPoint(corner);
            Dashed(a, b, k_GuideColor, 1.5f);
            Cross(a);
            Cross(b);
        }
    }

    private static void Cross(Vector3 world)
    {
        Vector2 c = HandleUtility.WorldToGUIPoint(world);
        Handles.BeginGUI();
        Handles.color = k_GuideColor;
        Handles.DrawAAPolyLine(2f, new Vector3(c.x - 4f, c.y - 4f), new Vector3(c.x + 4f, c.y + 4f));
        Handles.DrawAAPolyLine(2f, new Vector3(c.x - 4f, c.y + 4f), new Vector3(c.x + 4f, c.y - 4f));
        Handles.EndGUI();
    }

    /// <summary>The line a dragged node is snapped to, run out well past both sides, with its name.</summary>
    private void DrawDragGuide(RoadNetwork network)
    {
        Transform t = network.transform;
        Guide g = m_DragGuide;
        Vector3 at = g.origin + g.direction * g.distance;
        float reach = Mathf.Max(20f, Mathf.Abs(g.distance) + 15f);
        Dashed(t.TransformPoint(g.origin - g.direction * (g.name is "X" or "Z" ? reach : 0f)),
               t.TransformPoint(g.origin + g.direction * (g.distance >= 0f ? reach : -reach)), k_GuideColor, 1.5f);
        if (network.FindNode(m_Drag.id) is { } node) at.y = node.position.y;
        Pill(t.TransformPoint(at), g.name is "X" or "Z" ? g.name : $"{g.name} · {Mathf.Abs(g.distance):0.0} m");
    }

    private void DrawMarquee()
    {
        Rect rect = MarqueeRect();
        if (rect.width < k_MarqueeThreshold && rect.height < k_MarqueeThreshold) return;
        Handles.BeginGUI();
        EditorGUI.DrawRect(rect, new Color(k_Blue.r, k_Blue.g, k_Blue.b, 0.12f));
        Color edge = new(k_BlueHover.r, k_BlueHover.g, k_BlueHover.b, 0.9f);
        EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1.5f), edge);
        EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1.5f, rect.width, 1.5f), edge);
        EditorGUI.DrawRect(new Rect(rect.x, rect.y, 1.5f, rect.height), edge);
        EditorGUI.DrawRect(new Rect(rect.xMax - 1.5f, rect.y, 1.5f, rect.height), edge);
        Handles.EndGUI();
    }

    /// <summary>What Shift+Click would do: a ghost road from the selected node to a ghost dot, with its length.</summary>
    private void Preview(RoadNetwork network, Vector2 mouse, Vector3 facing)
    {
        Transform t = network.transform;
        Vector3 target;
        string label;
        switch (m_Hover.kind)
        {
            case HitKind.Node:
                target = t.TransformPoint(network.FindNode(m_Hover.id).position);
                label = "Connect";
                break;
            case HitKind.Road:
                network.GetBezier(network.FindRoad(m_Hover.id), out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);
                target = t.TransformPoint(RoadMeshBuilder.Bezier(p0, p1, p2, p3, m_Hover.t));
                label = SelectedNode >= 0 ? "Branch" : "Split";
                break;
            case HitKind.Corner:
            case HitKind.Tangent:
                return;
            case HitKind.Edge:
                if (!Ground(network, mouse, out Vector3 corner)) return;
                Dot(t.TransformPoint(corner), facing, 0.65f, WithAlpha(k_BlueSoft, 0.7f), false, false);
                Pill(t.TransformPoint(corner), "Add corner");
                return;
            default:
                if (!GuidedGround(network, mouse, out Vector3 local, out Guide guide)) return;
                target = t.TransformPoint(local);
                label = null;
                if (guide.name != null)
                {
                    // The guide runs on past the cursor, so it reads as a line to follow rather than the road itself.
                    Vector3 origin = t.TransformPoint(guide.origin);
                    Vector3 far = t.TransformPoint(guide.origin + guide.direction * (guide.distance + 15f));
                    Dashed(origin, far, k_GuideColor, 1.5f);
                    label = $"{guide.name} · {guide.distance:0.0} m";
                }
                break;
        }

        RoadNode from = SelectedNode >= 0 ? network.FindNode(SelectedNode) : null;
        if (from != null)
        {
            Vector3 start = t.TransformPoint(from.position);
            Dashed(start, target, k_BlueHover, 3f);
            label ??= $"{Vector3.Distance(start, target):0.0} m";
        }
        Dot(target, facing, 1f, WithAlpha(k_Blue, 0.6f), false, true);
        if (label != null) Pill(target, label);
    }

    private static Vector3[] RoadPoints(RoadNetwork network, RoadSegment road)
    {
        network.GetBezier(road, out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);
        var points = new Vector3[k_LineSamples + 1];
        for (int i = 0; i <= k_LineSamples; i++)
            points[i] = network.transform.TransformPoint(RoadMeshBuilder.Bezier(p0, p1, p2, p3, i / (float)k_LineSamples));
        return points;
    }

    /// <summary>An anti-aliased line over a darker, wider one, so it reads on light and dark ground alike.</summary>
    private static void Line(Vector3[] points, float width, Color color)
    {
        Handles.color = k_Shadow;
        Handles.DrawAAPolyLine(width + k_ShadowWidth - k_LineWidth, points);
        Handles.color = color;
        Handles.DrawAAPolyLine(width, points);
    }

    private static void Dashed(Vector3 a, Vector3 b, Color color, float width = 2f)
    {
        float length = Vector2.Distance(HandleUtility.WorldToGUIPoint(a), HandleUtility.WorldToGUIPoint(b));
        int dashes = Mathf.Clamp(Mathf.RoundToInt(length / 10f), 1, 200);
        Handles.color = color;
        for (int i = 0; i < dashes; i++)
        {
            Vector3 from = Vector3.Lerp(a, b, i / (float)dashes);
            Vector3 to = Vector3.Lerp(a, b, (i + 0.55f) / dashes);
            Handles.DrawAAPolyLine(width, from, to);
        }
    }

    /// <summary>A camera-facing dot of constant screen size, with a soft shadow; a white ring when selected.</summary>
    private static void Dot(Vector3 p, Vector3 facing, float scale, Color color, bool selected, bool hovered)
    {
        float r = HandleUtility.GetHandleSize(p) * k_DotSize * scale * (hovered ? 1.25f : 1f);
        Handles.color = k_Shadow;
        Handles.DrawSolidDisc(p, facing, r * 1.35f);
        Handles.color = hovered && !selected ? Color.Lerp(color, Color.white, 0.25f) : color;
        Handles.DrawSolidDisc(p, facing, r);
        if (!selected) return;
        Handles.color = k_Selected;
        Handles.DrawWireDisc(p, facing, r * 1.55f, 2.5f);
    }

    /// <summary>A sharp plaza corner: like <see cref="Dot"/> but a screen-aligned square.</summary>
    private static void Square(Vector3 p, Transform camera, float scale, Color color, bool selected, bool hovered)
    {
        float r = HandleUtility.GetHandleSize(p) * k_DotSize * scale * (hovered ? 1.25f : 1f);
        Vector3 right = camera.right, up = camera.up;
        Vector3[] Corners(float h) => new[] { p + (-right - up) * h, p + (right - up) * h, p + (right + up) * h, p + (-right + up) * h };

        Handles.color = k_Shadow;
        Handles.DrawAAConvexPolygon(Corners(r * 1.25f));
        Handles.color = hovered && !selected ? Color.Lerp(color, Color.white, 0.25f) : color;
        Handles.DrawAAConvexPolygon(Corners(r * 0.9f));
        if (!selected) return;
        Vector3[] ring = Corners(r * 1.45f);
        Handles.color = k_Selected;
        Handles.DrawAAPolyLine(2.5f, ring[0], ring[1], ring[2], ring[3], ring[0]);
    }

    /// <summary>A tangent handle: a thin line out from the node to a ring, filled once the tangent is custom.</summary>
    private static void Tangent(Vector3 node, Vector3 handle, Vector3 facing, bool custom, bool hovered)
    {
        Handles.color = k_Shadow;
        Handles.DrawAAPolyLine(4f, node, handle);
        Handles.color = k_BlueSoft;
        Handles.DrawAAPolyLine(2f, node, handle);
        float r = HandleUtility.GetHandleSize(handle) * k_DotSize * 0.7f * (hovered ? 1.25f : 1f);
        Handles.color = k_Shadow;
        Handles.DrawSolidDisc(handle, facing, r * 1.3f);
        Handles.color = custom ? k_BlueSoft : new Color(0.1f, 0.13f, 0.2f);
        Handles.DrawSolidDisc(handle, facing, r);
        Handles.color = hovered ? Color.white : k_BlueSoft;
        Handles.DrawWireDisc(handle, facing, r, 2f);
    }

    private static void Pill(Vector3 world, string text)
    {
        if (s_Pill == null)
        {
            var background = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            background.SetPixel(0, 0, new Color(0.07f, 0.09f, 0.14f, 0.92f));
            background.Apply();
            s_Pill = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 11, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(7, 7, 3, 3),
                normal = { textColor = Color.white, background = background },
            };
        }
        Handles.BeginGUI();
        Vector2 gui = HandleUtility.WorldToGUIPoint(world);
        var content = new GUIContent(text);
        Vector2 size = s_Pill.CalcSize(content);
        GUI.Label(new Rect(gui.x + 14f, gui.y - size.y - 6f, size.x, size.y), content, s_Pill);
        Handles.EndGUI();
    }

    private static Color WithAlpha(Color c, float a) => new(c.r, c.g, c.b, a);

    private static string Status(RoadNetwork network)
    {
        if (s_Nodes.Count > 1) return $"{s_Nodes.Count} points selected";
        if (SelectedNode >= 0 && network.FindNode(SelectedNode) is { } node)
        {
            if (s_Corners.Count > 1) return $"Plaza #{node.id} · {s_Corners.Count} of {node.outline.Count} corners";
            if (SelectedCorner >= 0)
                return $"Plaza #{node.id} · corner {SelectedCorner + 1} of {node.outline.Count} · {(node.IsSharp(SelectedCorner) ? "sharp" : "smooth")}";
            int roads = network.RoadsAt(node.id).Count;
            string kind = node.kind == RoadNodeKind.Plaza ? "Plaza" : roads >= 3 ? "Intersection" : roads == 2 ? "Junction" : "End";
            return $"{kind} #{node.id} · {roads} road{(roads == 1 ? "" : "s")}";
        }
        if (s_Roads.Count > 1) return $"{s_Roads.Count} roads selected";
        if (SelectedRoad >= 0 && network.FindRoad(SelectedRoad) is { } road)
            return $"Road #{road.id} · {network.RoadWidth(road):0.#} m wide";
        return $"{network.Nodes.Count} nodes · {network.Roads.Count} roads";
    }

    /// <summary>Two blue dots joined by a curve, drawn once.</summary>
    private static Texture2D Icon()
    {
        if (s_Icon != null) return s_Icon;
        const int size = 32;
        s_Icon = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        var pixels = new Color[size * size];
        Vector2 a = new(6f, 7f), b = new(26f, 25f), c = new(26f, 4f);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var p = new Vector2(x + 0.5f, y + 0.5f);
            float line = float.MaxValue;
            for (int i = 0; i < 24; i++)
            {
                float s = i / 23f;
                Vector2 q = (1 - s) * (1 - s) * a + 2 * (1 - s) * s * c + s * s * b;
                line = Mathf.Min(line, Vector2.Distance(p, q));
            }
            float dot = Mathf.Min(Vector2.Distance(p, a), Vector2.Distance(p, b));
            float alpha = Mathf.Max(Mathf.Clamp01(2.2f - line), Mathf.Clamp01(5f - dot));
            pixels[y * size + x] = new Color(k_Blue.r, k_Blue.g, k_Blue.b, alpha);
        }
        s_Icon.SetPixels(pixels);
        s_Icon.Apply();
        return s_Icon;
    }
}
