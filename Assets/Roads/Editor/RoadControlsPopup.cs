using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The Road Network tool's controls, grouped by what they're for, in a floating window that stays open until closed.
/// Opened from the Controls button on <see cref="RoadNetworkOverlay"/>.
/// </summary>
internal sealed class RoadControlsPopup : EditorWindow
{
    private static readonly Color k_Chip = new(0.23f, 0.51f, 0.96f, 0.28f);
    private static readonly Color k_Heading = new(0.58f, 0.77f, 0.99f);
    private static readonly Vector2 k_Size = new(390f, 560f);

    private static readonly (string heading, (string keys, string action)[] rows)[] k_Sections =
    {
        ("Select", new[]
        {
            ("Click", "Select a point or road"),
            ("Drag on ground", "Box-select points"),
            ("Ctrl+Click", "Add / remove a point or road"),
            ("Double-click road", "Select its whole street"),
            ("Esc", "Step back / deselect"),
        }),
        ("Move", new[]
        {
            ("Drag a point", "Move it (and the rest of the selection)"),
            ("X / Z arrows", "Move along one axis"),
            ("Y arrow", "Raise / lower: roads ramp between heights"),
            ("Drag near a guide", "Snap along road / in line / X · Z"),
            ("Hold Ctrl dragging", "Snap to the grid"),
        }),
        ("Build", new[]
        {
            ("Shift+Click", "Add a point after the selected one"),
            ("Shift near a guide", "Snap straight on / 90°"),
            ("Shift+Click road", "Branch off it (or split it)"),
            ("Shift+Click point", "Join the selected point to it"),
            ("Drag onto a point", "Release on it (green) to connect"),
            ("Drag into a plaza", "Release to connect the road to it"),
            ("Del", "Delete the selection"),
        }),
        ("Plazas", new[]
        {
            ("Drag a wall point", "Slides where the road joins along the wall"),
            ("Drag a corner", "Lines up with other points on X / Z"),
            ("Shift+Click outline", "Add a corner"),
            ("Box / Ctrl+Click", "Select corners (plaza selected)"),
            ("Double-click corner", "Sharp ⇄ smooth"),
        }),
    };

    /// <summary>
    /// Opens the window just below <paramref name="activator"/> (screen space), or brings the open one forward. It's
    /// a floating utility window, so it stays up while you work in the Scene view.
    /// </summary>
    public static void Show(Rect activator)
    {
        if (HasOpenInstances<RoadControlsPopup>())
        {
            FocusWindowIfItsOpen<RoadControlsPopup>();
            return;
        }
        var window = CreateInstance<RoadControlsPopup>();
        window.titleContent = new GUIContent("Road Controls");
        window.minSize = new Vector2(320f, 240f);
        window.position = new Rect(activator.x, activator.yMax + 4f, k_Size.x, k_Size.y);
        window.ShowUtility();
    }

    private void CreateGUI()
    {
        VisualElement root = rootVisualElement;
        root.style.paddingLeft = root.style.paddingRight = 12;
        root.style.paddingTop = 10;
        root.style.paddingBottom = 8;

        var title = new Label("Road Network Controls");
        title.style.fontSize = 14;
        title.style.unityFontStyleAndWeight = FontStyle.Bold;
        title.style.marginBottom = 4;
        root.Add(title);

        var scroll = new ScrollView(ScrollViewMode.Vertical);
        scroll.style.flexGrow = 1;
        root.Add(scroll);

        foreach ((string heading, (string keys, string action)[] rows) in k_Sections)
        {
            var label = new Label(heading.ToUpperInvariant());
            label.style.color = k_Heading;
            label.style.fontSize = 10;
            label.style.unityFontStyleAndWeight = FontStyle.Bold;
            label.style.marginTop = 10;
            label.style.marginBottom = 4;
            label.style.letterSpacing = 1;
            scroll.Add(label);
            foreach ((string keys, string action) in rows) scroll.Add(Row(keys, action));
        }

        var close = new Button(Close) { text = "Close" };
        close.style.alignSelf = Align.FlexEnd;
        close.style.marginTop = 6;
        root.Add(close);

        root.RegisterCallback<KeyDownEvent>(e =>
        {
            if (e.keyCode == KeyCode.Escape) Close();
        });
    }

    private static VisualElement Row(string keys, string action)
    {
        var row = new VisualElement();
        row.style.flexDirection = FlexDirection.Row;
        row.style.alignItems = Align.Center;
        row.style.marginBottom = 4;

        var chip = new Label(keys);
        chip.style.backgroundColor = k_Chip;
        chip.style.borderTopLeftRadius = chip.style.borderTopRightRadius =
            chip.style.borderBottomLeftRadius = chip.style.borderBottomRightRadius = 4;
        chip.style.paddingLeft = chip.style.paddingRight = 6;
        chip.style.paddingTop = chip.style.paddingBottom = 2;
        chip.style.width = 140;
        chip.style.flexShrink = 0;
        chip.style.unityTextAlign = TextAnchor.MiddleCenter;
        chip.style.marginRight = 10;
        chip.style.fontSize = 11;
        row.Add(chip);

        var text = new Label(action);
        text.style.fontSize = 11;
        text.style.whiteSpace = WhiteSpace.Normal;
        text.style.flexShrink = 1;
        row.Add(text);
        return row;
    }
}
