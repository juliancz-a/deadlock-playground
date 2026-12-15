using System;
using System.Collections.Generic;
using System.Linq;
using DeadlockPlayground.Catalog;
using DeadlockPlayground.Materials;
using DeadlockPlayground.Workspace;
using Godot;
using ValvePak;

namespace DeadlockPlayground.UI;

/// <summary>
/// Visual gallery modal for browsing, searching, previewing (via lazy 3D-rendered thumbnails),
/// and loading Deadlock environment, gameplay, hideout, NPC, and world prop models (<c>.vmdl_c</c>).
/// </summary>
public partial class EnvironmentModelPickerModalUI : PanelContainer
{
    [Signal] public delegate void EnvironmentModelSelectedEventHandler(string vmdlPath, string displayName, string stableKey);
    [Signal] public delegate void ModalClosedEventHandler();

    private enum FilterTab
    {
        AllGameplay,
        ObjectivesAndShops,
        CratesAndBreakables,
        PowerupsAndCollectibles,
        InteractiveAndHideout,
        NpcsAndStructures,
        AllWorldFolders
    }

    private TextureRect _titleIcon;
    private Label _lblTitle;
    private Label _lblCountBadge;
    private LineEdit _searchBar;
    private CheckBox _chkShowPieces;
    private OptionButton _optWorldFolder;
    private Button _btnClose;
    private Button _btnSelect;
    private Button _btnCancel;
    private Label _lblSelectedInfo;
    private ScrollContainer _scroll;
    private HFlowContainer _flowCards;

    private readonly Dictionary<FilterTab, Button> _tabButtons = new();
    private readonly List<EnvironmentModelCardUI> _spawnedCards = new();
    private readonly List<EnvironmentModelEntry> _allEntries = new();
    private EnvironmentThumbnailService _thumbService;
    private EnvironmentModelCardUI _selectedCard;
    private Package _package;
    private string _activeLoadedVmdl = "";
    private const float ModalWidth = 1120f;
    private const float ModalHeight = 700f;

    private FilterTab _activeTab = FilterTab.AllGameplay;
    private string _selectedWorldSubFolder = "";
    private double _visPollTimer;
    private int _layoutWarmupFrames;

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(ModalWidth, ModalHeight);
        Size = new Vector2(ModalWidth, ModalHeight);
        ClipContents = true;
        Theme = GD.Load<Theme>("res://assets/themes/PlaygroundTheme.tres");

        _thumbService = new EnvironmentThumbnailService { Name = "EnvironmentThumbnailService" };
        AddChild(_thumbService);

        BuildModalLayout();
        CenterModal();
        ConnectEvents();
    }

    public override void _Process(double delta)
    {
        if (!Visible || _spawnedCards.Count == 0) return;
        if (_layoutWarmupFrames > 0)
        {
            _layoutWarmupFrames--;
            if (_layoutWarmupFrames == 0)
            {
                QueueVisibleCardThumbnails();
            }
            return;
        }
        _visPollTimer += delta;
        if (_visPollTimer >= 0.12)
        {
            _visPollTimer = 0.0;
            QueueVisibleCardThumbnails();
        }
    }

    public void CenterModal()
    {
        SetAnchorsPreset(LayoutPreset.Center);
        AnchorLeft = 0.5f;
        AnchorTop = 0.5f;
        AnchorRight = 0.5f;
        AnchorBottom = 0.5f;
        GrowHorizontal = GrowDirection.Both;
        GrowVertical = GrowDirection.Both;
        float halfW = ModalWidth * 0.5f;
        float halfH = ModalHeight * 0.5f;
        OffsetLeft = -halfW;
        OffsetTop = -halfH;
        OffsetRight = halfW;
        OffsetBottom = halfH;
        Size = new Vector2(ModalWidth, ModalHeight);
    }

    private void BuildModalLayout()
    {
        ThemeTypeVariation = "ModalPanel";

        var rootVbox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.Fill,
            SizeFlagsVertical = SizeFlags.Fill
        };
        rootVbox.AddThemeConstantOverride("separation", 10);
        AddChild(rootVbox);

        // Header
        var header = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.Fill };
        header.AddThemeConstantOverride("separation", 10);
        rootVbox.AddChild(header);

        _titleIcon = new TextureRect
        {
            CustomMinimumSize = new Vector2(24, 24),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Modulate = new Color(0.95f, 0.88f, 0.72f, 1.0f)
        };
        header.AddChild(_titleIcon);

        _lblTitle = new Label
        {
            Text = "ENVIRONMENT & WORLD MODELS",
            ThemeTypeVariation = "ModalTitleLabel",
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin
        };
        header.AddChild(_lblTitle);

        _lblCountBadge = new Label
        {
            Text = "",
            ThemeTypeVariation = "MutedLabel",
            CustomMinimumSize = new Vector2(88, 0),
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        header.AddChild(_lblCountBadge);

        _searchBar = new LineEdit
        {
            PlaceholderText = "Search urn, shop, vault, basketball, crate, models/...",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(180, 32),
            ClearButtonEnabled = true
        };
        header.AddChild(_searchBar);

        _chkShowPieces = new CheckBox
        {
            Text = "Breakable Pieces",
            TooltipText = "Include individual shatter/debris piece models (piece_01.vmdl_c, etc.)"
        };
        header.AddChild(_chkShowPieces);

        _btnClose = new Button
        {
            Text = "✕",
            CustomMinimumSize = new Vector2(32, 32)
        };
        header.AddChild(_btnClose);

        // Category Filter Row
        var catRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.Fill };
        catRow.AddThemeConstantOverride("separation", 6);
        rootVbox.AddChild(catRow);

        (FilterTab tab, string label)[] tabs =
        {
            (FilterTab.AllGameplay, "Gameplay Props"),
            (FilterTab.ObjectivesAndShops, "Objectives & Shops"),
            (FilterTab.CratesAndBreakables, "Crates & Breakables"),
            (FilterTab.PowerupsAndCollectibles, "Powerups"),
            (FilterTab.InteractiveAndHideout, "Hideout & Fun"),
            (FilterTab.NpcsAndStructures, "NPCs & Structures"),
            (FilterTab.AllWorldFolders, "All World Folders")
        };

        foreach (var (tab, label) in tabs)
        {
            var btn = new Button
            {
                Text = label,
                ToggleMode = true,
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(0, 28)
            };
            FilterTab capTab = tab;
            btn.Pressed += () => SelectFilterTab(capTab);
            _tabButtons[tab] = btn;
            catRow.AddChild(btn);
        }

        catRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

        _optWorldFolder = new OptionButton
        {
            Visible = false,
            FitToLongestItem = false,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            CustomMinimumSize = new Vector2(175, 28),
            SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            TooltipText = "Filter by top-level world model folder"
        };
        catRow.AddChild(_optWorldFolder);

        rootVbox.AddChild(new HSeparator());

        // Cards Grid
        _scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        rootVbox.AddChild(_scroll);

        _flowCards = new HFlowContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _flowCards.AddThemeConstantOverride("h_separation", 12);
        _flowCards.AddThemeConstantOverride("v_separation", 12);
        _scroll.AddChild(_flowCards);

        rootVbox.AddChild(new HSeparator());

        // Footer
        var footer = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.Fill };
        footer.AddThemeConstantOverride("separation", 12);
        rootVbox.AddChild(footer);

        _lblSelectedInfo = new Label
        {
            Text = "Select an environment model to load for painting or 3D replacement...",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MaxLinesVisible = 2,
            ThemeTypeVariation = "BodyLabel"
        };
        footer.AddChild(_lblSelectedInfo);

        _btnCancel = new Button
        {
            Text = "Cancel",
            CustomMinimumSize = new Vector2(96, 34),
            ThemeTypeVariation = "SecondaryButton"
        };
        footer.AddChild(_btnCancel);

        _btnSelect = new Button
        {
            Text = "Load Model",
            CustomMinimumSize = new Vector2(140, 34),
            Disabled = true,
            ThemeTypeVariation = "PrimaryActionButton"
        };
        footer.AddChild(_btnSelect);
    }

    private void ConnectEvents()
    {
        _btnClose.Pressed += CloseModal;
        _btnCancel.Pressed += CloseModal;
        _btnSelect.Pressed += ConfirmSelection;
        _searchBar.TextChanged += _ => RebuildFilteredGrid();
        _chkShowPieces.Toggled += _ => RebuildFilteredGrid();
        _optWorldFolder.ItemSelected += idx =>
        {
            _selectedWorldSubFolder = idx <= 0 ? "" : _optWorldFolder.GetItemText((int)idx);
            RebuildFilteredGrid();
        };
    }

    public void Open(Package package, string currentLoadedVmdl = null)
    {
        _package = package;
        _activeLoadedVmdl = (currentLoadedVmdl ?? "").Replace('\\', '/').TrimStart('/');
        _thumbService?.SetPackage(package);
        _thumbService?.SetPaused(false);

        if (_titleIcon != null && _titleIcon.Texture == null && package != null)
        {
            _titleIcon.Texture = Source2VsvgLoader.LoadVsvgTexture(
                package,
                DeadlockEnvironmentCatalog.EnvironmentIconVsvgPath,
                scale: 4.0f,
                fallbackLocalIconResPath: "res://assets/at-icons/mesh_select.svg");
        }

        _allEntries.Clear();
        if (package != null)
        {
            _allEntries.AddRange(DeadlockEnvironmentCatalog.DiscoverFromPackage(package));
        }

        PopulateWorldFolderDropdown();
        SelectFilterTab(_activeTab);

        Visible = true;
        CenterModal();
        _searchBar?.GrabFocus();
    }

    private void PopulateWorldFolderDropdown()
    {
        if (_optWorldFolder == null) return;
        _optWorldFolder.Clear();
        _optWorldFolder.AddItem("All World Folders", 0);

        var folders = _allEntries
            .Where(e => e.Category == EnvironmentModelCategory.WorldProps)
            .GroupBy(e => e.TopFolder, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int id = 1;
        foreach (var grp in folders)
        {
            _optWorldFolder.AddItem($"{grp.Key} ({grp.Count()})", id++);
        }
        _optWorldFolder.Select(0);
        _selectedWorldSubFolder = "";
    }

    private void SelectFilterTab(FilterTab tab)
    {
        _activeTab = tab;
        foreach (var kv in _tabButtons)
        {
            bool active = kv.Key == tab;
            kv.Value.SetPressedNoSignal(active);
            kv.Value.ThemeTypeVariation = active ? "PrimaryActionButton" : "ToolbarButton";
        }
        if (_optWorldFolder != null)
            _optWorldFolder.Visible = (tab == FilterTab.AllWorldFolders);

        RebuildFilteredGrid();
    }

    private void RebuildFilteredGrid()
    {
        _thumbService?.ClearQueue();
        _spawnedCards.Clear();
        _selectedCard = null;
        if (_btnSelect != null) _btnSelect.Disabled = true;

        foreach (Node ch in _flowCards.GetChildren())
        {
            _flowCards.RemoveChild(ch);
            ch.QueueFree();
        }

        string q = _searchBar?.Text?.Trim().ToLowerInvariant() ?? "";
        bool showPieces = _chkShowPieces?.ButtonPressed ?? false;

        // Collect modified workspace keys so cards display a clear MODIFIED indicator
        var modifiedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var manifest = ModWorkspaceSession.Instance?.Manifest;
        if (manifest?.Heroes != null)
        {
            foreach (var kv in manifest.Heroes)
            {
                if (kv.Value == null) continue;
                bool hasEdits = kv.Value.CustomModel != null ||
                                (kv.Value.Accessories != null && kv.Value.Accessories.Count > 0) ||
                                (kv.Value.Assets != null && kv.Value.Assets.Any(a =>
                                    a != null && (a.ModifiedTextures.Count > 0 || (a.Materials?.Count ?? 0) > 0)));
                if (hasEdits) modifiedKeys.Add(kv.Key);
            }
        }

        string worldFolderPrefix = "";
        if (_activeTab == FilterTab.AllWorldFolders && !string.IsNullOrEmpty(_selectedWorldSubFolder))
        {
            int parenIdx = _selectedWorldSubFolder.IndexOf(" (", StringComparison.Ordinal);
            worldFolderPrefix = parenIdx > 0 ? _selectedWorldSubFolder[..parenIdx] : _selectedWorldSubFolder;
        }

        IEnumerable<EnvironmentModelEntry> filtered = _allEntries;
        if (!showPieces)
            filtered = filtered.Where(e => !e.IsBreakablePiece);

        // When user types a search query on default tab, search across Gameplay + NPCs + World seamlessly
        if (!string.IsNullOrEmpty(q))
        {
            filtered = filtered.Where(e =>
                e.DisplayName.ToLowerInvariant().Contains(q) ||
                e.VmdlRelativePath.ToLowerInvariant().Contains(q) ||
                e.FolderGroup.ToLowerInvariant().Contains(q));
        }
        else
        {
            filtered = _activeTab switch
            {
                FilterTab.AllGameplay => filtered.Where(e =>
                    e.Category == EnvironmentModelCategory.ObjectivesAndShops ||
                    e.Category == EnvironmentModelCategory.CratesAndBreakables ||
                    e.Category == EnvironmentModelCategory.PowerupsAndCollectibles ||
                    e.Category == EnvironmentModelCategory.InteractiveAndHideout),
                FilterTab.ObjectivesAndShops => filtered.Where(e => e.Category == EnvironmentModelCategory.ObjectivesAndShops),
                FilterTab.CratesAndBreakables => filtered.Where(e => e.Category == EnvironmentModelCategory.CratesAndBreakables),
                FilterTab.PowerupsAndCollectibles => filtered.Where(e => e.Category == EnvironmentModelCategory.PowerupsAndCollectibles),
                FilterTab.InteractiveAndHideout => filtered.Where(e => e.Category == EnvironmentModelCategory.InteractiveAndHideout),
                FilterTab.NpcsAndStructures => filtered.Where(e => e.Category == EnvironmentModelCategory.NpcsAndStructures),
                FilterTab.AllWorldFolders => string.IsNullOrEmpty(worldFolderPrefix)
                    ? filtered.Where(e => e.Category == EnvironmentModelCategory.WorldProps)
                    : filtered.Where(e => e.Category == EnvironmentModelCategory.WorldProps &&
                                          e.TopFolder.Equals(worldFolderPrefix, StringComparison.OrdinalIgnoreCase)),
                _ => filtered
            };
        }

        // Cap massive unfiltered world folder lists to keep Godot Control count snappy (prompting search/folder filter)
        var list = filtered.Take(250).ToList();
        if (_lblCountBadge != null)
        {
            int totalMatches = filtered.Count();
            if (totalMatches > list.Count)
            {
                _lblCountBadge.Text = $"({list.Count} / {totalMatches})";
                _lblCountBadge.TooltipText = $"Showing first {list.Count} of {totalMatches} models — refine search or folder";
            }
            else
            {
                _lblCountBadge.Text = $"({list.Count})";
                _lblCountBadge.TooltipText = $"{list.Count} matching models";
            }
        }

        foreach (var entry in list)
        {
            bool isActive = !string.IsNullOrEmpty(_activeLoadedVmdl) &&
                            entry.VmdlRelativePath.Equals(_activeLoadedVmdl, StringComparison.OrdinalIgnoreCase);
            bool isMod = modifiedKeys.Contains(entry.StableKey);

            var card = new EnvironmentModelCardUI();
            card.Setup(entry, isActiveModel: isActive, isModified: isMod);
            card.CardSelected += SelectCard;
            card.CardDoubleClicked += c =>
            {
                SelectCard(c);
                ConfirmSelection();
            };

            var cachedTex = _thumbService?.TryGetCachedThumbnail(entry);
            _flowCards.AddChild(card);
            if (cachedTex != null)
                card.SetThumbnail(cachedTex);
            _spawnedCards.Add(card);

            if (isActive) SelectCard(card);
        }

        if (_scroll != null) _scroll.ScrollVertical = 0;
        // Wait 2 process frames so HFlowContainer lays out final card Y positions before visibility culling.
        _layoutWarmupFrames = 2;
        _visPollTimer = 0.0;
        CenterModal();
    }

    private void QueueVisibleCardThumbnails()
    {
        if (!Visible || _thumbService == null || _scroll == null || _spawnedCards.Count == 0) return;

        float scrollTop = _scroll.ScrollVertical;
        float viewH = MathF.Max(400f, _scroll.Size.Y);
        float minY = scrollTop - 220f;
        float maxY = scrollTop + viewH + 260f;

        // Enqueue visible cards in reverse-add-first order so top-left visible cards render first
        var visiblePending = new List<EnvironmentModelCardUI>();
        foreach (var card in _spawnedCards)
        {
            if (card == null || !GodotObject.IsInstanceValid(card) || card.HasThumbnail || card.ThumbnailRequested)
                continue;
            float cy = card.Position.Y;
            if (cy >= minY && cy <= maxY)
                visiblePending.Add(card);
        }

        for (int i = visiblePending.Count - 1; i >= 0; i--)
        {
            var card = visiblePending[i];
            card.ThumbnailRequested = true;
            var captured = card;
            _thumbService.RequestThumbnail(card.Entry, tex =>
            {
                if (GodotObject.IsInstanceValid(captured))
                    captured.SetThumbnail(tex);
            }, highPriority: true);
        }
    }

    private void SelectCard(EnvironmentModelCardUI card)
    {
        if (_selectedCard != null && GodotObject.IsInstanceValid(_selectedCard))
            _selectedCard.IsSelected = false;

        _selectedCard = card;
        if (_selectedCard?.Entry != null)
        {
            _selectedCard.IsSelected = true;
            _btnSelect.Disabled = false;
            _lblSelectedInfo.Text = $"{_selectedCard.Entry.DisplayName}  [{DeadlockEnvironmentCatalog.GetCategoryLabel(_selectedCard.Entry.Category)}]\n{_selectedCard.Entry.VmdlRelativePath}";
        }
        else
        {
            _btnSelect.Disabled = true;
            _lblSelectedInfo.Text = "Select an environment model to load for painting or 3D replacement...";
        }
    }

    private void ConfirmSelection()
    {
        if (_selectedCard?.Entry == null) return;
        var entry = _selectedCard.Entry;
        CloseModal();
        EmitSignal(SignalName.EnvironmentModelSelected, entry.VmdlRelativePath, entry.DisplayName, entry.StableKey);
    }

    public void CloseModal()
    {
        _thumbService?.SetPaused(true);
        _thumbService?.ClearQueue();
        Visible = false;
        EmitSignal(SignalName.ModalClosed);
    }
}

