using System;
using DeadlockPlayground.Catalog;
using Godot;

namespace DeadlockPlayground.UI;

/// <summary>
/// Visual gallery card representing a Deadlock environment or gameplay prop model (<c>.vmdl_c</c>)
/// with a 3D-rendered preview thumbnail, category badge, workspace modified indicator, and folder subtitle.
/// </summary>
public partial class EnvironmentModelCardUI : PanelContainer
{
    [Signal] public delegate void CardSelectedEventHandler(EnvironmentModelCardUI card);
    [Signal] public delegate void CardDoubleClickedEventHandler(EnvironmentModelCardUI card);

    public EnvironmentModelEntry Entry { get; private set; }
    public bool ThumbnailRequested { get; set; }
    public bool HasThumbnail { get; private set; }

    private TextureRect _thumbRect;
    private Label _lblThumbPlaceholder;
    private Label _lblTitle;
    private Label _lblFolder;
    private PanelContainer _badgePanel;
    private Label _lblBadge;
    private PanelContainer _modifiedPanel;

    private bool _isSelected;
    private bool _isHovered;
    private bool _isActiveModel;
    private bool _isModified;
    private Texture2D _pendingThumbnail;
    private bool _thumbUnavailable;

    private StyleBoxFlat _styleNormal;
    private StyleBoxFlat _styleHover;
    private StyleBoxFlat _styleSelected;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            _isSelected = value;
            UpdateCardStyle();
        }
    }

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(204, 212);
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;

        InitStyles();
        BuildUI();
        UpdateCardStyle();
    }

    public void Setup(EnvironmentModelEntry entry, bool isActiveModel = false, bool isModified = false)
    {
        Entry = entry;
        _isActiveModel = isActiveModel;
        _isModified = isModified;

        if (_lblTitle == null || entry == null) return;

        _lblTitle.Text = entry.DisplayName;
        _lblFolder.Text = entry.FolderGroup;
        TooltipText = $"{entry.DisplayName}\n{entry.VmdlRelativePath}";

        string badgeText = isActiveModel
            ? "ACTIVE"
            : (entry.IsBreakablePiece ? "Piece" : GetShortCategoryTag(entry.Category));
        Color badgeColor = isActiveModel
            ? new Color(0.35f, 0.95f, 0.55f, 1.0f)
            : GetCategoryColor(entry.Category);
        _lblBadge.Text = badgeText;
        PlaygroundThemeHelper.ApplyCardBadgeStyle(_badgePanel, _lblBadge, badgeColor);

        if (_modifiedPanel != null)
            _modifiedPanel.Visible = isModified;
    }

    public void SetThumbnail(Texture2D tex)
    {
        if (!GodotObject.IsInstanceValid(this)) return;
        if (tex == null)
        {
            SetThumbnailUnavailable();
            return;
        }
        HasThumbnail = true;
        _thumbUnavailable = false;
        _pendingThumbnail = tex;
        if (_thumbRect != null) _thumbRect.Texture = tex;
        if (_lblThumbPlaceholder != null) _lblThumbPlaceholder.Visible = false;
    }

    public void SetThumbnailUnavailable()
    {
        if (!GodotObject.IsInstanceValid(this)) return;
        HasThumbnail = true;
        _thumbUnavailable = true;
        _pendingThumbnail = null;
        if (_thumbRect != null) _thumbRect.Texture = null;
        if (_lblThumbPlaceholder != null)
        {
            _lblThumbPlaceholder.Text = "No 3D Preview";
            _lblThumbPlaceholder.Visible = true;
        }
    }

    private void InitStyles()
    {
        (_styleNormal, _styleHover, _styleSelected) = PlaygroundThemeHelper.CreateCardStateStyles(cornerRadius: 8, padding: 8);
    }

    private void BuildUI()
    {
        var vbox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.Fill,
            SizeFlagsVertical = SizeFlags.Fill,
            MouseFilter = MouseFilterEnum.Ignore
        };
        vbox.AddThemeConstantOverride("separation", 6);
        AddChild(vbox);

        // 3D Preview Thumbnail Frame
        var thumbFrame = new PanelContainer
        {
            CustomMinimumSize = new Vector2(186, 132),
            SizeFlagsHorizontal = SizeFlags.Fill,
            MouseFilter = MouseFilterEnum.Ignore
        };
        thumbFrame.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.07f, 0.09f, 0.11f, 0.96f),
            BorderColor = new Color(0.22f, 0.26f, 0.25f, 0.65f),
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6, CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6
        });

        _thumbRect = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsHorizontal = SizeFlags.Fill,
            SizeFlagsVertical = SizeFlags.Fill,
            MouseFilter = MouseFilterEnum.Ignore
        };
        thumbFrame.AddChild(_thumbRect);

        _lblThumbPlaceholder = new Label
        {
            Text = "Rendering 3D...",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = SizeFlags.Fill,
            SizeFlagsVertical = SizeFlags.Fill,
            ThemeTypeVariation = "MutedLabel",
            MouseFilter = MouseFilterEnum.Ignore
        };
        thumbFrame.AddChild(_lblThumbPlaceholder);

        // Top-right category badge overlay
        var badgeRow = new MarginContainer
        {
            SizeFlagsHorizontal = SizeFlags.Fill,
            SizeFlagsVertical = SizeFlags.ShrinkBegin,
            MouseFilter = MouseFilterEnum.Ignore
        };
        badgeRow.AddThemeConstantOverride("margin_left", 5);
        badgeRow.AddThemeConstantOverride("margin_top", 5);
        badgeRow.AddThemeConstantOverride("margin_right", 5);

        var badgeHBox = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.Fill,
            MouseFilter = MouseFilterEnum.Ignore
        };

        _modifiedPanel = new PanelContainer
        {
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            MouseFilter = MouseFilterEnum.Ignore
        };
        var lblMod = new Label { Text = "MODIFIED", MouseFilter = MouseFilterEnum.Ignore, ThemeTypeVariation = "BadgeLabelInfo" };
        PlaygroundThemeHelper.ApplyCardBadgeStyle(_modifiedPanel, lblMod, new Color(0.95f, 0.72f, 0.25f, 1.0f));
        _modifiedPanel.AddChild(lblMod);
        badgeHBox.AddChild(_modifiedPanel);

        badgeHBox.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });

        _badgePanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _lblBadge = new Label { Text = "Prop", MouseFilter = MouseFilterEnum.Ignore, ThemeTypeVariation = "BadgeLabelInfo" };
        _badgePanel.AddChild(_lblBadge);
        badgeHBox.AddChild(_badgePanel);

        badgeRow.AddChild(badgeHBox);
        thumbFrame.AddChild(badgeRow);
        vbox.AddChild(thumbFrame);

        _lblTitle = new Label
        {
            Text = "Environment Model",
            SizeFlagsHorizontal = SizeFlags.Fill,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            ThemeTypeVariation = "SubheaderLabel",
            MouseFilter = MouseFilterEnum.Ignore
        };
        vbox.AddChild(_lblTitle);

        _lblFolder = new Label
        {
            Text = "props_gameplay",
            SizeFlagsHorizontal = SizeFlags.Fill,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            ThemeTypeVariation = "MutedLabel",
            MouseFilter = MouseFilterEnum.Ignore
        };
        vbox.AddChild(_lblFolder);

        if (Entry != null)
            Setup(Entry, _isActiveModel, _isModified);
        if (_pendingThumbnail != null)
            SetThumbnail(_pendingThumbnail);
        else if (_thumbUnavailable)
            SetThumbnailUnavailable();
    }

    private void UpdateCardStyle()
    {
        if (_isSelected)
            AddThemeStyleboxOverride("panel", _styleSelected);
        else if (_isHovered)
            AddThemeStyleboxOverride("panel", _styleHover);
        else
            AddThemeStyleboxOverride("panel", _styleNormal);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationMouseEnter)
        {
            _isHovered = true;
            UpdateCardStyle();
        }
        else if (what == NotificationMouseExit)
        {
            _isHovered = false;
            UpdateCardStyle();
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.DoubleClick)
                EmitSignal(SignalName.CardDoubleClicked, this);
            else
                EmitSignal(SignalName.CardSelected, this);
            AcceptEvent();
        }
    }

    private static string GetShortCategoryTag(EnvironmentModelCategory cat) => cat switch
    {
        EnvironmentModelCategory.ObjectivesAndShops => "Objective",
        EnvironmentModelCategory.CratesAndBreakables => "Breakable",
        EnvironmentModelCategory.PowerupsAndCollectibles => "Powerup",
        EnvironmentModelCategory.InteractiveAndHideout => "Hideout",
        EnvironmentModelCategory.NpcsAndStructures => "NPC / Struct",
        _ => "World"
    };

    private static Color GetCategoryColor(EnvironmentModelCategory cat) => cat switch
    {
        EnvironmentModelCategory.ObjectivesAndShops => new Color(0.95f, 0.78f, 0.32f, 1.0f),
        EnvironmentModelCategory.CratesAndBreakables => new Color(0.85f, 0.56f, 0.34f, 1.0f),
        EnvironmentModelCategory.PowerupsAndCollectibles => new Color(0.45f, 0.88f, 0.95f, 1.0f),
        EnvironmentModelCategory.InteractiveAndHideout => new Color(0.62f, 0.85f, 0.52f, 1.0f),
        EnvironmentModelCategory.NpcsAndStructures => new Color(0.84f, 0.52f, 0.88f, 1.0f),
        _ => new Color(0.62f, 0.72f, 0.82f, 1.0f)
    };
}

