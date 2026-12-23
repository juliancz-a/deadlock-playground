using Godot;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using DeadlockPlayground.Painter;
using DeadlockPlayground.Materials;
using DeadlockPlayground.UI;
using DeadlockPlayground.Particles;
using DeadlockPlayground.Workspace;
using DeadlockPlayground.Catalog;

public partial class PaintTabUI : VBoxContainer
{
    [ExportCategory("Subsystem References")]
    [Export] private Camera3D _camera;
    [Export] private SubViewport _worldViewport;
    [Export] private SubViewportContainer _viewportContainer;
    [Export] private FloatingBrushPaletteUI _brushPalette;

    // Subsystems
    private SkinLayerManager _layerManager;
    private MeshPainter3D _painter;
    private DecalStamper _decalStamper;
    private TextProjector _textProjector;
    private HeroMeshHierarchy _meshHierarchy;
    private SkinExporter _exporter;
    private ParticleStage3D _particleStage;
    private VBoxContainer _particleTexturesGroupContainer;

    private Node3D _currentHero;
    private string _currentHeroId = "";
    private string _currentHeroDisplayName = "";
    private bool _currentHeroIsExtra = false;
    private bool _currentHeroIsEnvironment = false;
    private string _currentHeroVmdlPath = "";
    private StudioUIManager _studioUI;

    private struct CachedBoneTransform
    {
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Scale;
    }

    private readonly Dictionary<int, CachedBoneTransform> _cachedBonePoses = new();
    private string _cachedAnimationName = null;
    private double _cachedAnimationPosition = 0.0;
    private bool _cachedAnimationPlaying = false;
    private bool _hasCachedPose = false;

    private Dictionary<string, bool> _cachedPaintSubmeshVisibility = null;
    private Dictionary<string, bool> _cachedPaintPreSoloVisibility = null;
    private string _cachedPaintSoloedSubmesh = null;
    private bool _hasCachedPaintVisibility = false;
    public bool IsTabActive { get; private set; } = false;
    private bool _wasShowingParticle = false;

    private class SubmeshRowUI
    {
        public SubmeshNodeInfo Submesh;
        public HBoxContainer RowContainer;
        public CheckBox VisCheck;
        public Button SoloBtn;
        public Button SelectBtn;
    }

    private class MaterialGroupRowUI
    {
        public MaterialGroup Group;
        public VBoxContainer GroupContainer;
        public PanelContainer HeaderPanel;
        public VBoxContainer HeaderVBox;
        public HBoxContainer HeaderRow;
        public HBoxContainer MetaRow;
        public Button ToggleBtn;
        public Label TitleLabel;
        public Label BadgeLabel;
        public Button PaintBtn;
        public VBoxContainer ChildrenContainer;
        public List<SubmeshRowUI> SubmeshRows = new();
    }

    private readonly List<MaterialGroupRowUI> _materialGroupRows = new();
    private readonly List<SubmeshRowUI> _submeshRows = new();
    private StyleBoxFlat _groupHeaderStyle;

    private void EnsureGroupHeaderStyle()
    {
        if (_groupHeaderStyle != null) return;
        _groupHeaderStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.14f, 0.17f, 0.20f, 0.85f),
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            ContentMarginLeft = 6,
            ContentMarginRight = 6,
            ContentMarginTop = 3,
            ContentMarginBottom = 3
        };
    }

    public SkinLayerManager LayerManager => _layerManager;
    public HeroMeshHierarchy MeshHierarchy => _meshHierarchy;
    public MeshPainter3D Painter => _painter;
    public FloatingBrushPaletteUI BrushPalette => _brushPalette;
    public ParticleStage3D ParticleStage => _particleStage;

    // --- UI Controls ---
    // Header
    private Label _lblHeroName;
    private Label _lblActiveMesh;
    private OptionButton _optTargetMesh;
    private Label _lblCanvasResolution;
    private Button _btnPaintPoseToggle;
    private bool _useBindPoseInPaint = false;
    private Texture2D _iconPencil;

    // Project Save / Load (.dpp)
    private Button _btnSaveProject;
    private Button _btnLoadProject;
    private CheckBox _chkBundleExternalMod;
    private FileDialog _saveProjectDialog;
    private FileDialog _loadProjectDialog;
    private ConfirmationDialog _confirmHeroMismatchDialog;
    private string _pendingLoadProjectPath;

    // Submesh Hierarchy
    private VBoxContainer _submeshListContainer;
    private Button _btnShowAllMeshes;
    private Button _btnHideAccMeshes;

    private Button _btnAddLayer;
    private Button _btnDeleteLayer;
    private Button _btnMoveUp;
    private Button _btnMoveDown;
    private VBoxContainer _layersListContainer;
    private OptionButton _optLayerBlend;
    private HSlider _sliderLayerOpacity;
    private Label _lblLayerOpacity;
    private CheckBox _chkPreserveBaseAlpha;
    private FileDialog _importBaseTexDialog;
    private FileDialog _exportSingleBaseTexDialog;
    private ConfirmationDialog _renameLayerDialog;
    private LineEdit _renameLayerInput;
    public static bool IsRenameDialogOpen { get; private set; }
    private int _layerIndexToRename = -1;
    private string _activeParticleVtexPath = null;

    private StyleBoxFlat _renameBtnNormalStyle;
    private StyleBoxFlat _renameBtnHoverStyle;
    private StyleBoxFlat _renameBtnPressedStyle;
    private StyleBoxFlat _renameBtnDisabledStyle;

    private void EnsureRenameButtonStyles()
    {
        if (_renameBtnNormalStyle != null) return;
        _renameBtnNormalStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.18f, 0.22f, 0.26f, 0.6f),
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            ContentMarginLeft = 2,
            ContentMarginRight = 2,
            ContentMarginTop = 2,
            ContentMarginBottom = 2
        };
        _renameBtnHoverStyle = (StyleBoxFlat)_renameBtnNormalStyle.Duplicate();
        _renameBtnHoverStyle.BgColor = new Color(0.28f, 0.35f, 0.44f, 0.9f);
        _renameBtnPressedStyle = (StyleBoxFlat)_renameBtnNormalStyle.Duplicate();
        _renameBtnPressedStyle.BgColor = new Color(0.12f, 0.15f, 0.18f, 1.0f);
        _renameBtnDisabledStyle = (StyleBoxFlat)_renameBtnNormalStyle.Duplicate();
        _renameBtnDisabledStyle.BgColor = new Color(0.12f, 0.12f, 0.12f, 0.3f);
    }

    // Export
    private Button _btnExportPng;
    private Button _btnExportVmat;
    private Button _btnInstallCitadel;
    private Label _lblExportStatus;
    private FileDialog _exportFileDialog;

    public Node3D CurrentHero => _currentHero;

    public override void _Ready()
    {
        InitializeSubsystems();
        LinkUI();
        ConnectEvents();
        UpdateControlsState(false);
    }

    public override void _ExitTree()
    {
        ModWorkspaceSession.Instance.OnAssetDiscarded -= OnWorkspaceAssetDiscarded;
        ModWorkspaceSession.Instance.OnWorkspaceCleared -= OnWorkspaceCleared;
        base._ExitTree();
    }

    private void InitializeSubsystems()
    {
        // 1. Layer Manager
        _layerManager = new SkinLayerManager { Name = "SkinLayerManager" };
        AddChild(_layerManager);

        // 2. Mesh Painter 3D
        _painter = new MeshPainter3D { Name = "MeshPainter3D" };
        AddChild(_painter);

        // 3. Decal Stamper
        _decalStamper = new DecalStamper { Name = "DecalStamper" };
        AddChild(_decalStamper);

        // 4. Text Projector
        _textProjector = new TextProjector { Name = "TextProjector" };
        AddChild(_textProjector);

        // 5. Hero Mesh Hierarchy
        _meshHierarchy = new HeroMeshHierarchy { Name = "HeroMeshHierarchy" };
        AddChild(_meshHierarchy);

        // 6. Exporter
        _exporter = new SkinExporter(_layerManager);

        // Find Camera, WorldViewport, and SubViewportContainer if not assigned
        _camera ??= GetNodeOrNull<Camera3D>("/root/Main/UIRoot/MainHUD/VBoxContainer/MainSplit/ViewportArea/SubViewportContainer/WorldViewport/CameraPivot/Camera3D")
                 ?? GetTree().Root.FindChild("Camera3D", true, false) as Camera3D;

        _worldViewport ??= GetNodeOrNull<SubViewport>("/root/Main/UIRoot/MainHUD/VBoxContainer/MainSplit/ViewportArea/SubViewportContainer/WorldViewport")
                        ?? GetTree().Root.FindChild("WorldViewport", true, false) as SubViewport;

        _viewportContainer ??= GetNodeOrNull<SubViewportContainer>("/root/Main/UIRoot/MainHUD/VBoxContainer/MainSplit/ViewportArea/SubViewportContainer")
                            ?? _worldViewport?.GetParent() as SubViewportContainer
                            ?? GetTree().Root.FindChild("SubViewportContainer", true, false) as SubViewportContainer;

        _brushPalette ??= GetNodeOrNull<FloatingBrushPaletteUI>("/root/Main/UIRoot/MainHUD/VBoxContainer/MainSplit/ViewportArea/FloatingBrushPalette")
                       ?? GetTree().Root.FindChild("FloatingBrushPalette", true, false) as FloatingBrushPaletteUI;

        _studioUI = GetNodeOrNull<StudioUIManager>("/root/Main/UIRoot")
                 ?? GetTree().Root.FindChild("UIRoot", true, false) as StudioUIManager;

        _painter.Setup(_camera, _worldViewport, _layerManager, _viewportContainer);
        _painter.MeshHierarchy = _meshHierarchy;
        _layerManager.MeshHierarchy = _meshHierarchy;
        _painter.DecalStamper = _decalStamper;
        _painter.TextProjector = _textProjector;
        _painter.IsPaintingActive = false; // Off by default until Paint tab is activated

        _decalStamper.Setup(_worldViewport, _layerManager, _painter);
        _textProjector.Setup(_worldViewport, _layerManager, _painter);

        _painter.StrokeFinished += () =>
        {
            RegisterActiveStrokeMetadata();
            if (_layerManager != null)
            {
                _brushPalette?.UpdateUndoRedoState(_layerManager.CanUndo, _layerManager.CanRedo);
            }
        };
        _decalStamper.DecalBaked += () => RegisterActiveStrokeMetadata();
        _textProjector.TextBaked += () => RegisterActiveStrokeMetadata();

        if (_brushPalette != null)
        {
            _brushPalette.Setup(_painter, _decalStamper, _textProjector);
            _brushPalette.UndoRequested += () =>
            {
                if (_layerManager != null && _layerManager.CanUndo)
                {
                    _layerManager.Undo();
                    RegisterActiveStrokeMetadata();
                }
            };
            _brushPalette.RedoRequested += () =>
            {
                if (_layerManager != null && _layerManager.CanRedo)
                {
                    _layerManager.Redo();
                    RegisterActiveStrokeMetadata();
                }
            };
            _brushPalette.ClearRequested += () =>
            {
                _layerManager?.ClearCurrentLayer();
                RegisterActiveStrokeMetadata();
            };
            _brushPalette.BlendModeChanged += (mode) =>
            {
                _layerManager?.SetOverlayBlendMode(mode);
                _painter?.SyncCameraBrushProperties(force: true);
                RegisterActiveStrokeMetadata();
            };
            _brushPalette.FillRequested += (color) =>
            {
                _layerManager?.FillCurrentSubmesh(color, null, _painter?.MagicWandTool, _painter != null ? _painter.BucketFillTolerance : 0.5f);
                RegisterActiveStrokeMetadata();
                _painter?.EmitSignal(MeshPainter3D.SignalName.StrokeFinished);
            };
        }
    }

    private void LinkUI()
    {
        // Header
        _lblHeroName = GetNodeOrNull<Label>("HeaderCard/VBox/HBoxHeader/HeroNameLabel");
        _optTargetMesh = GetNodeOrNull<OptionButton>("HeaderCard/VBox/HBoxTarget/OptTargetMesh");
        if (_optTargetMesh != null)
        {
            _optTargetMesh.FitToLongestItem = false;
            _optTargetMesh.ClipText = true;
            _optTargetMesh.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        }
        _lblCanvasResolution = GetNodeOrNull<Label>("HeaderCard/VBox/HBoxRes/ResolutionLabel");
        _btnSaveProject = GetNodeOrNull<Button>("HeaderCard/VBox/HBoxProject/BtnSaveProject");
        _btnLoadProject = GetNodeOrNull<Button>("HeaderCard/VBox/HBoxProject/BtnLoadProject");
        _lblActiveMesh = GetNodeOrNull<Label>("HeaderCard/VBox/ActiveMeshLabel");

        var headerVBox = GetNodeOrNull<VBoxContainer>("HeaderCard/VBox");
        if (headerVBox != null && _chkBundleExternalMod == null)
        {
            _chkBundleExternalMod = new CheckBox
            {
                Name = "ChkBundleExternalMod",
                Text = "Bundle external mod (.vpk) in .dpp",
                ButtonPressed = false,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                TooltipText = "Embeds the loaded external mod .vpk inside the saved .dpp project so it loads identically on any PC (increases .dpp file size)."
            };
            headerVBox.AddChild(_chkBundleExternalMod);
            var hboxProject = headerVBox.GetNodeOrNull<Node>("HBoxProject");
            if (hboxProject != null)
            {
                headerVBox.MoveChild(_chkBundleExternalMod, hboxProject.GetIndex() + 1);
            }
        }
        if (headerVBox != null && _btnPaintPoseToggle == null)
        {
            var poseRow = new HBoxContainer { Name = "HBoxPaintPose", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            poseRow.AddThemeConstantOverride("separation", 6);
            var lblPose = new Label { Text = "Paint Pose:", CustomMinimumSize = new Vector2(80, 0) };
            poseRow.AddChild(lblPose);

            _btnPaintPoseToggle = new Button
            {
                Name = "BtnPaintPoseToggle",
                ToggleMode = true,
                ButtonPressed = _useBindPoseInPaint,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 28)
            };
            _btnPaintPoseToggle.Toggled += OnPaintPoseToggled;
            SyncPaintPoseToggleVisuals();
            poseRow.AddChild(_btnPaintPoseToggle);

            headerVBox.AddChild(poseRow);
            var activeMeshIdx = _lblActiveMesh != null ? _lblActiveMesh.GetIndex() : headerVBox.GetChildCount() - 1;
            headerVBox.MoveChild(poseRow, Math.Max(0, activeMeshIdx));
        }

        // Submesh Hierarchy
        _submeshListContainer = GetNodeOrNull<VBoxContainer>("SubmeshCard/VBox/ScrollContainer/SubmeshListContainer");
        _btnShowAllMeshes = GetNodeOrNull<Button>("SubmeshCard/VBox/HBoxActions/BtnShowAll");
        _btnHideAccMeshes = GetNodeOrNull<Button>("SubmeshCard/VBox/HBoxActions/BtnHideAcc");
        InitMaterialParamsPanel();

        // Layers
        _btnAddLayer = GetNodeOrNull<Button>("LayersCard/VBox/HBoxToolbar/BtnAddLayer");
        _btnDeleteLayer = GetNodeOrNull<Button>("LayersCard/VBox/HBoxToolbar/BtnDeleteLayer");
        _btnMoveUp = GetNodeOrNull<Button>("LayersCard/VBox/HBoxToolbar/BtnMoveUp");
        _btnMoveDown = GetNodeOrNull<Button>("LayersCard/VBox/HBoxToolbar/BtnMoveDown");
        _layersListContainer = GetNodeOrNull<VBoxContainer>("LayersCard/VBox/ScrollContainer/LayersListContainer");
        _optLayerBlend = GetNodeOrNull<OptionButton>("LayersCard/VBox/HBoxBlend/OptLayerBlend");
        _sliderLayerOpacity = GetNodeOrNull<HSlider>("LayersCard/VBox/HBoxOpacity/SliderLayerOpacity");
        _lblLayerOpacity = GetNodeOrNull<Label>("LayersCard/VBox/HBoxOpacity/LblLayerOpacity");

        _iconAlphaLock ??= GD.Load<Texture2D>("res://assets/at-icons/checkerboard.svg");
        _iconLock ??= GD.Load<Texture2D>("res://assets/at-icons/lock.svg");
        _iconUnlock ??= GD.Load<Texture2D>("res://assets/at-icons/unlock.svg");
        ConfigureLayerIconButton(_btnMoveUp, _btnMoveUp?.Icon, 20);
        ConfigureLayerIconButton(_btnMoveDown, _btnMoveDown?.Icon, 20);

        var layersCardVBox = GetNodeOrNull<VBoxContainer>("LayersCard/VBox");
        if (layersCardVBox != null)
        {
            _chkPreserveBaseAlpha = new CheckBox
            {
                Name = "ChkPreserveBaseAlpha",
                Text = "Clip Paint Layers to Base Alpha",
                ButtonPressed = _layerManager?.PreserveBaseAlpha ?? true,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                TooltipText = "When enabled (default), paint layers and bucket fills clip to the Base Texture's Alpha channel so transparent cutouts and packed masks are never filled with solid color."
            };
            _chkPreserveBaseAlpha.Toggled += (pressed) =>
            {
                _layerManager?.SetPreserveBaseAlpha(pressed);
                var uvCanvas = GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
                uvCanvas?.QueueCanvasRedraw();
                StudioUIManager.Instance?.ShowToast(pressed
                    ? "Clip to Base Alpha Enabled (Transparency Preserved)"
                    : "Clip to Base Alpha Disabled (Unconstrained Alpha)");
            };
            layersCardVBox.AddChild(_chkPreserveBaseAlpha);
        }

        // Export
        _btnExportPng = GetNodeOrNull<Button>("ExportCard/VBox/BtnExportPng");
        _btnExportVmat = GetNodeOrNull<Button>("ExportCard/VBox/BtnExportVmat");
        _btnInstallCitadel = GetNodeOrNull<Button>("ExportCard/VBox/BtnInstallCitadel");
        _lblExportStatus = GetNodeOrNull<Label>("ExportCard/VBox/LblExportStatus");
        _exportFileDialog = GetNodeOrNull<FileDialog>("ExportFileDialog");
        if (_exportFileDialog != null)
        {
            _exportFileDialog.Transient = true;
            _exportFileDialog.Exclusive = true;
        }

        // Populate Blend Modes
        if (_optLayerBlend != null)
        {
            _optLayerBlend.Clear();
            _optLayerBlend.AddItem("Normal", (int)LayerBlendMode.Normal);
            _optLayerBlend.AddItem("Multiply", (int)LayerBlendMode.Multiply);
            _optLayerBlend.AddItem("Screen", (int)LayerBlendMode.Screen);
            _optLayerBlend.AddItem("Overlay", (int)LayerBlendMode.Overlay);
            _optLayerBlend.AddItem("Darken", (int)LayerBlendMode.Darken);
            _optLayerBlend.AddItem("Lighten", (int)LayerBlendMode.Lighten);
            _optLayerBlend.AddItem("Color Dodge", (int)LayerBlendMode.ColorDodge);
            _optLayerBlend.AddItem("Color (HSL)", (int)LayerBlendMode.Color);
            _optLayerBlend.Select(0);
        }

        UpdateCanvasResolutionLabel();
    }

    public void UpdateCanvasResolutionLabel()
    {
        if (_lblCanvasResolution != null && _layerManager != null)
        {
            _lblCanvasResolution.Text = $"{_layerManager.CanvasSize.X} x {_layerManager.CanvasSize.Y}";
        }
    }

    private void OnSaveProjectPressed()
    {
        if (_saveProjectDialog == null)
        {
            _saveProjectDialog = new FileDialog
            {
                Title = "Save Deadlock Playground Project (.dpp)",
                FileMode = FileDialog.FileModeEnum.SaveFile,
                Access = FileDialog.AccessEnum.Filesystem,
                Filters = new string[] { "*.dpp ; Deadlock Playground Project (*.dpp)" },
                UseNativeDialog = true
            };
            _saveProjectDialog.FileSelected += (path) =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                if (!path.EndsWith(".dpp", StringComparison.OrdinalIgnoreCase))
                {
                    path += ".dpp";
                }

                FlushActiveChangesToWorkspace(true);
                bool bundleExternalMod = _chkBundleExternalMod?.ButtonPressed == true;
                if (bundleExternalMod)
                {
                    var vpkLoader = GetVpkLoader();
                    string activeAddon = vpkLoader?.ActiveAddonVpkPath;
                    string activeHero = !string.IsNullOrEmpty(_currentHeroId)
                        ? _currentHeroId
                        : ModWorkspaceSession.Instance.Manifest?.LastActiveHeroId;
                    if (!string.IsNullOrWhiteSpace(activeHero) && !string.IsNullOrWhiteSpace(activeAddon) && System.IO.File.Exists(activeAddon))
                    {
                        ModWorkspaceSession.Instance.RegisterHeroSourceAddonVpk(activeHero, activeHero, activeAddon);
                    }
                }
                bool ok = ModWorkspaceSession.Instance.PackageProject(path, bundleExternalMods: bundleExternalMod);
                if (ok)
                {
                    string suffix = bundleExternalMod ? " (bundled mod)" : "";
                    if (_lblExportStatus != null) _lblExportStatus.Text = $"Saved project{suffix}: {System.IO.Path.GetFileName(path)}";
                    _studioUI?.ShowToast($"Project Saved{suffix}: {System.IO.Path.GetFileName(path)}", path);
                }
                else
                {
                    if (_lblExportStatus != null) _lblExportStatus.Text = "Error saving project.";
                }
            };
            AddChild(_saveProjectDialog);
        }

        string defaultHeroName = !string.IsNullOrEmpty(_currentHeroId)
            ? _currentHeroId
            : (_currentHero != null ? _currentHero.Name.ToString().Replace("Hero_", "").ToLowerInvariant() : "workspace");
        _saveProjectDialog.CurrentFile = $"{defaultHeroName}_project.dpp";
        _saveProjectDialog.PopupCentered(new Vector2I(750, 500));
    }

    private void OnLoadProjectPressed()
    {
        if (_loadProjectDialog == null)
        {
            _loadProjectDialog = new FileDialog
            {
                Title = "Load Deadlock Playground Project (.dpp)",
                FileMode = FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem,
                Filters = new string[] { "*.dpp ; Deadlock Playground Project (*.dpp)" },
                UseNativeDialog = true
            };
            _loadProjectDialog.FileSelected += (path) =>
            {
                ExecuteLoadProject(path);
            };
            AddChild(_loadProjectDialog);
        }

        _loadProjectDialog.PopupCentered(new Vector2I(750, 500));
    }

    private void HandleProjectFileSelected(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path)) return;

        var manifest = ProjectFileManager.PeekManifest(path);
        if (manifest != null && !string.IsNullOrWhiteSpace(manifest.HeroId))
        {
            string currentHeroName = _currentHero != null ? _currentHero.Name.ToString().Replace("Hero_", "").Trim() : "";
            string projHeroName = manifest.HeroId.Replace("Hero_", "").Trim();

            if (!string.IsNullOrEmpty(currentHeroName) && !currentHeroName.Equals(projHeroName, StringComparison.OrdinalIgnoreCase))
            {
                _pendingLoadProjectPath = path;
                ShowHeroMismatchDialog(projHeroName, currentHeroName);
                return;
            }
        }

        ExecuteLoadProject(path);
    }

    private void ShowHeroMismatchDialog(string projHero, string currentHero)
    {
        if (_confirmHeroMismatchDialog == null)
        {
            _confirmHeroMismatchDialog = new ConfirmationDialog
            {
                Title = "Hero Mismatch Warning",
                OkButtonText = "Load Anyway",
                CancelButtonText = "Cancel",
                Transient = true,
                Exclusive = true
            };
            _confirmHeroMismatchDialog.Confirmed += () =>
            {
                if (!string.IsNullOrEmpty(_pendingLoadProjectPath))
                {
                    ExecuteLoadProject(_pendingLoadProjectPath);
                    _pendingLoadProjectPath = null;
                }
            };
            _confirmHeroMismatchDialog.Canceled += () =>
            {
                _pendingLoadProjectPath = null;
            };
            _confirmHeroMismatchDialog.CloseRequested += () =>
            {
                _pendingLoadProjectPath = null;
            };
            AddChild(_confirmHeroMismatchDialog);
        }

        _confirmHeroMismatchDialog.DialogText = $"This project was created for hero '{projHero.ToUpperInvariant()}', but the current hero is '{currentHero.ToUpperInvariant()}'.\n\nLoading it may cause UV and texture misalignments. Do you wish to continue?";
        _confirmHeroMismatchDialog.PopupCentered(new Vector2I(460, 180));
    }

    public void OpenSaveProjectDialog() => OnSaveProjectPressed();
    public void OpenLoadProjectDialog() => OnLoadProjectPressed();

    public bool IsAnyDialogOpen()
    {
        return (_saveProjectDialog != null && _saveProjectDialog.Visible)
            || (_loadProjectDialog != null && _loadProjectDialog.Visible)
            || (_confirmHeroMismatchDialog != null && _confirmHeroMismatchDialog.Visible)
            || (_exportFileDialog != null && _exportFileDialog.Visible)
            || (_exportActiveLayerDialog != null && _exportActiveLayerDialog.Visible)
            || (_importImageDialog != null && _importImageDialog.Visible)
            || (_importBaseTexDialog != null && _importBaseTexDialog.Visible)
            || (_exportSingleBaseTexDialog != null && _exportSingleBaseTexDialog.Visible)
            || (_confirmResetWorkspaceDialog != null && _confirmResetWorkspaceDialog.Visible)
            || (_renameLayerDialog != null && _renameLayerDialog.Visible)
            || (_modDialogInstance != null && _modDialogInstance.Visible)
            || (_progressDialogInstance != null && _progressDialogInstance.Visible)
            || ColorAdjustmentModalUI.IsOpen
            || GradientMapModalUI.IsOpen
            || FilterModalUI.IsOpen
            || ExportBaseTexturesModalUI.IsOpen
            || IsRenameDialogOpen;
    }

    public void OpenExportBakedPngDialog()
    {
        if (_exportFileDialog != null)
        {
            _exportFileDialog.FileMode = FileDialog.FileModeEnum.SaveFile;
            _exportFileDialog.Filters = new[] { "*.png ; PNG Image" };
            _exportFileDialog.PopupCentered(new Vector2I(700, 500));
        }
    }

    private FileDialog _exportActiveLayerDialog;
    public void OpenExportActiveLayerDialog()
    {
        var layer = _layerManager?.ActiveLayer;
        if (layer == null)
        {
            _studioUI?.ShowToast("No active paint layer selected.");
            return;
        }

        if (_exportActiveLayerDialog == null)
        {
            _exportActiveLayerDialog = new FileDialog
            {
                Title = "Export Active Layer Only (.png)",
                FileMode = FileDialog.FileModeEnum.SaveFile,
                Access = FileDialog.AccessEnum.Filesystem,
                Filters = new[] { "*.png ; PNG Image (*.png)" },
                UseNativeDialog = true
            };
            _exportActiveLayerDialog.FileSelected += (path) =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) path += ".png";

                var img = _layerManager?.BakeActiveLayerImage();
                if (img != null && !img.IsEmpty())
                {
                    var err = img.SavePng(path);
                    if (err == Error.Ok)
                    {
                        _studioUI?.ShowToast($"Layer Exported: {System.IO.Path.GetFileName(path)}", path);
                    }
                    else
                    {
                        _studioUI?.ShowToast($"Error exporting layer: {err}");
                    }
                }
                else
                {
                    _studioUI?.ShowToast("Failed to bake active layer image.");
                }
            };
            AddChild(_exportActiveLayerDialog);
        }

        string safeName = System.IO.Path.GetFileNameWithoutExtension(layer.Name);
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "layer";
        _exportActiveLayerDialog.CurrentFile = $"{safeName}.png";
        _exportActiveLayerDialog.PopupCentered(new Vector2I(750, 500));
    }

    private FileDialog _importImageDialog;
    public void OpenImportImageDialog()
    {
        if (_importImageDialog == null)
        {
            _importImageDialog = new FileDialog
            {
                Title = "Import Image as Layer",
                FileMode = FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem,
                Filters = new string[] { "*.png, *.jpg, *.jpeg, *.webp ; Image Files (*.png, *.jpg, *.jpeg, *.webp)" },
                UseNativeDialog = true
            };
            _importImageDialog.FileSelected += ImportImageAsLayer;
            AddChild(_importImageDialog);
        }
        _importImageDialog.PopupCentered(new Vector2I(750, 500));
    }

    public void ImportImageAsLayer(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path)) return;
        if (_layerManager == null)
        {
            _studioUI?.ShowToast("Layer manager is not initialized.");
            return;
        }

        var img = Image.LoadFromFile(path);
        if (img == null || img.IsEmpty())
        {
            _studioUI?.ShowToast("Failed to load image file.");
            return;
        }

        var tex = ImageTexture.CreateFromImage(img);
        string layerName = System.IO.Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(layerName)) layerName = "Imported Layer";

        _layerManager.RecordGpuUndoSnapshot();
        var newLayer = _layerManager.AddNewLayer(layerName);
        RefreshLayersListUI();

        int atlasW = _layerManager.CanvasSize.X > 0 ? _layerManager.CanvasSize.X : 2048;
        int atlasH = _layerManager.CanvasSize.Y > 0 ? _layerManager.CanvasSize.Y : 2048;
        Vector2 center = new Vector2(atlasW * 0.5f, atlasH * 0.5f);

        if (_painter != null)
        {
            if (_brushPalette != null)
            {
                _brushPalette.SelectTool(BrushToolMode.Decal, forceFlyoutOpen: true);
            }
            else
            {
                _painter.ToolMode = BrushToolMode.Decal;
            }

            if (_painter.DecalStamper != null)
            {
                _painter.DecalStamper.SetDecalTexture(tex);
                _painter.DecalStamper.DecalScale = 0.5f;
                _painter.DecalStamper.RotationDegrees = 0.0f;
            }

            _painter.ProjectionGizmo.IsImportedLayerPlacement = true;
            _painter.ProjectionGizmo.Activate(center, tex, 0.5f, 0.0f, isText: false, atlasW);
            _painter.ProjectionGizmo.Is3DProjection = false;
            _painter.ProjectionGizmo.Has3DPlacement = false;

            _brushPalette?.SyncProjectionControls();
            var uvCanvas = GetTree()?.Root?.FindChild("UVCanvas2D", true, false) as UVCanvas2DUI
                        ?? GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
            uvCanvas?.QueueCanvasRedraw();
        }

        _studioUI?.ShowToast($"Imported: {layerName}", "Transform with gizmo, press Enter to commit");
    }

    private ConfirmationDialog _confirmResetWorkspaceDialog;
    public void PromptResetWorkspace()
    {
        if (ModWorkspaceSession.Instance.HasUnsavedChanges)
        {
            if (_confirmResetWorkspaceDialog == null)
            {
                _confirmResetWorkspaceDialog = new ConfirmationDialog
                {
                    Title = "Reset Workspace",
                    DialogText = "You have unsaved changes in your workspace.\nAre you sure you want to clear the session and discard all edits?",
                    OkButtonText = "Reset Workspace",
                    CancelButtonText = "Cancel"
                };
                _confirmResetWorkspaceDialog.Confirmed += () =>
                {
                    ModWorkspaceSession.Instance.ClearSession();
                    _studioUI?.ShowToast("Workspace Reset", "Session cleared to default");
                };
                AddChild(_confirmResetWorkspaceDialog);
            }
            _confirmResetWorkspaceDialog.PopupCentered(new Vector2I(420, 150));
        }
        else
        {
            ModWorkspaceSession.Instance.ClearSession();
            _studioUI?.ShowToast("Workspace Reset", "Session cleared to default");
        }
    }

    public void OpenExportBaseTexturesModal()
    {
        var modal = GetTree()?.Root?.FindChild("ExportBaseTexturesModal", true, false) as ExportBaseTexturesModalUI;
        if (modal != null)
        {
            modal.Open(this);
        }
        else
        {
            GD.PrintErr("[PaintTabUI] ExportBaseTexturesModal node not found in scene tree.");
        }
    }

    public void OpenAdjustmentModal(AdjustmentType type)
    {
        var modal = GetTree()?.Root?.FindChild("ColorAdjustmentModal", true, false) as ColorAdjustmentModalUI;
        if (modal != null)
        {
            modal.Open(type, this);
        }
        else
        {
            GD.PrintErr("[PaintTabUI] ColorAdjustmentModal node not found in scene tree.");
        }
    }

    public void OpenGradientMapModal()
    {
        var modal = GetTree()?.Root?.FindChild("GradientMapModal", true, false) as GradientMapModalUI;
        if (modal != null)
        {
            modal.Open(this, _layerManager, _painter);
        }
        else
        {
            GD.PrintErr("[PaintTabUI] GradientMapModal node not found in scene tree.");
        }
    }

    public void OpenFilterModal(FilterType type)
    {
        var modal = GetTree()?.Root?.FindChild("FilterModal", true, false) as FilterModalUI;
        if (modal != null)
        {
            modal.Open(type, this, _layerManager, _painter);
        }
        else
        {
            GD.PrintErr("[PaintTabUI] FilterModal node not found in scene tree.");
        }
    }

    public void ApplyImmediateFilter(FilterType type)
    {
        if (_layerManager == null) return;
        var layer = _layerManager.ActiveLayer;
        if (layer == null)
        {
            StudioUIManager.Instance?.ShowToast("No active paint layer selected.");
            return;
        }
        if (!layer.IsVisible)
        {
            StudioUIManager.Instance?.ShowToast($"Cannot apply filter to '{layer.Name}' because it is hidden.");
            return;
        }
        if (layer.IsLocked)
        {
            StudioUIManager.Instance?.ShowToast(_layerManager.IsBaseTextureActive
                ? "Base Texture is locked. Click the lock icon on BASE TEXTURE to unlock it first."
                : $"Cannot apply filter to '{layer.Name}' because it is locked.");
            return;
        }

        _layerManager.EnsureCpuSynced();
        int w = _layerManager.CanvasSize.X > 0 ? _layerManager.CanvasSize.X : 2048;
        int h = _layerManager.CanvasSize.Y > 0 ? _layerManager.CanvasSize.Y : 2048;
        int bufLen = w * h * 8;
        if (layer.GpuData == null || layer.GpuData.Length != bufLen)
        {
            layer.DecompressGpuData(bufLen);
        }
        if (layer.GpuData == null || layer.GpuData.Length != bufLen) return;

        byte[] maskBuffer = null;
        int maskW = 0, maskH = 0;
        var sel = _painter?.SelectionMask ?? _painter?.MagicWandTool?.SelectionMask;
        if (sel != null && sel.HasSelection && sel.UseSelectionMask && sel.Buffer != null)
        {
            maskBuffer = sel.Buffer;
            maskW = sel.Width;
            maskH = sel.Height;
        }

        byte[] backup = new byte[bufLen];
        bool isSamplingUnderlying = false;
        if (!_layerManager.IsBaseTextureActive && _layerManager.IsLayerRegionEmpty(layer, maskBuffer, maskW, maskH))
        {
            isSamplingUnderlying = true;
            byte[] comp = _layerManager.SampleVisibleCompositeUnderneath(_layerManager.ActiveLayerIndex);
            Buffer.BlockCopy(comp, 0, backup, 0, bufLen);
        }
        else
        {
            Buffer.BlockCopy(layer.GpuData, 0, backup, 0, bufLen);
        }

        _layerManager.RecordGpuUndoSnapshot(is2DCpuStroke: true);

        var p = FilterParameters.Default(type);
        FilterModalUI.LastFilterParameters = p;
        FilterEngine.ApplyFilter(backup, layer.GpuData, w, h, p, maskBuffer, maskW, maskH, isSamplingUnderlying);

        _layerManager.SyncActiveLayerGpuTexture();
        _layerManager.RecompositeGpuLayers();
        _layerManager.UpdateStandaloneComposite();
        _layerManager.SyncGpuStrokeToComposite();
        _layerManager.SetActiveContextHasPaintStrokes(true);

        if (!string.IsNullOrEmpty(_layerManager.ActiveMaterialKey) && _meshHierarchy != null)
        {
            _meshHierarchy.MarkMaterialDirty(_layerManager.ActiveMaterialKey, _layerManager);
        }
        RegisterActiveStrokeMetadata();

        _layerManager.NotifyStackChanged();
        _brushPalette?.UpdateUndoRedoState(_layerManager.CanUndo, _layerManager.CanRedo);
        var uvCanvas = GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as DeadlockPlayground.UI.UVCanvas2DUI;
        uvCanvas?.QueueCanvasRedraw();

        StudioUIManager.Instance?.ShowToast($"{type} Filter Applied");
    }

    public void RepeatLastFilter()
    {
        if (FilterModalUI.LastFilterParameters == null)
        {
            StudioUIManager.Instance?.ShowToast("No filter to repeat.");
            return;
        }

        var p = FilterModalUI.LastFilterParameters.Value;
        if (_layerManager == null) return;
        var layer = _layerManager.ActiveLayer;
        if (layer == null)
        {
            StudioUIManager.Instance?.ShowToast("No active paint layer selected.");
            return;
        }
        if (!layer.IsVisible)
        {
            StudioUIManager.Instance?.ShowToast($"Cannot apply filter to '{layer.Name}' because it is hidden.");
            return;
        }
        if (layer.IsLocked)
        {
            StudioUIManager.Instance?.ShowToast(_layerManager.IsBaseTextureActive
                ? "Base Texture is locked. Click the lock icon on BASE TEXTURE to unlock it first."
                : $"Cannot apply filter to '{layer.Name}' because it is locked.");
            return;
        }

        _layerManager.EnsureCpuSynced();
        int w = _layerManager.CanvasSize.X > 0 ? _layerManager.CanvasSize.X : 2048;
        int h = _layerManager.CanvasSize.Y > 0 ? _layerManager.CanvasSize.Y : 2048;
        int bufLen = w * h * 8;
        if (layer.GpuData == null || layer.GpuData.Length != bufLen)
        {
            layer.DecompressGpuData(bufLen);
        }
        if (layer.GpuData == null || layer.GpuData.Length != bufLen) return;

        byte[] maskBuffer = null;
        int maskW = 0, maskH = 0;
        var sel = _painter?.SelectionMask ?? _painter?.MagicWandTool?.SelectionMask;
        if (sel != null && sel.HasSelection && sel.UseSelectionMask && sel.Buffer != null)
        {
            maskBuffer = sel.Buffer;
            maskW = sel.Width;
            maskH = sel.Height;
        }

        byte[] backup = new byte[bufLen];
        bool isSamplingUnderlying = false;
        if (!_layerManager.IsBaseTextureActive && _layerManager.IsLayerRegionEmpty(layer, maskBuffer, maskW, maskH))
        {
            isSamplingUnderlying = true;
            byte[] comp = _layerManager.SampleVisibleCompositeUnderneath(_layerManager.ActiveLayerIndex);
            Buffer.BlockCopy(comp, 0, backup, 0, bufLen);
        }
        else
        {
            Buffer.BlockCopy(layer.GpuData, 0, backup, 0, bufLen);
        }

        _layerManager.RecordGpuUndoSnapshot(is2DCpuStroke: true);

        FilterEngine.ApplyFilter(backup, layer.GpuData, w, h, p, maskBuffer, maskW, maskH, isSamplingUnderlying);

        _layerManager.SyncActiveLayerGpuTexture();
        _layerManager.RecompositeGpuLayers();
        _layerManager.UpdateStandaloneComposite();
        _layerManager.SyncGpuStrokeToComposite();
        _layerManager.SetActiveContextHasPaintStrokes(true);

        if (!string.IsNullOrEmpty(_layerManager.ActiveMaterialKey) && _meshHierarchy != null)
        {
            _meshHierarchy.MarkMaterialDirty(_layerManager.ActiveMaterialKey, _layerManager);
        }
        RegisterActiveStrokeMetadata();

        _layerManager.NotifyStackChanged();
        _brushPalette?.UpdateUndoRedoState(_layerManager.CanUndo, _layerManager.CanRedo);
        var uvCanvas = GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as DeadlockPlayground.UI.UVCanvas2DUI;
        uvCanvas?.QueueCanvasRedraw();

        StudioUIManager.Instance?.ShowToast($"Repeated {p.Type}");
    }

    public void ApplyImmediateAdjustment(AdjustmentType type)
    {
        if (_layerManager == null) return;
        var layer = _layerManager.ActiveLayer;
        if (layer == null)
        {
            StudioUIManager.Instance?.ShowToast("No active paint layer selected.");
            return;
        }
        if (!layer.IsVisible)
        {
            StudioUIManager.Instance?.ShowToast($"Cannot adjust layer '{layer.Name}' because it is hidden.");
            return;
        }
        if (layer.IsLocked)
        {
            StudioUIManager.Instance?.ShowToast(_layerManager.IsBaseTextureActive
                ? "Base Texture is locked. Click the lock icon on BASE TEXTURE to unlock it first."
                : $"Cannot adjust layer '{layer.Name}' because it is locked.");
            return;
        }

        _layerManager.EnsureCpuSynced();
        int w = _layerManager.CanvasSize.X > 0 ? _layerManager.CanvasSize.X : 2048;
        int h = _layerManager.CanvasSize.Y > 0 ? _layerManager.CanvasSize.Y : 2048;
        int bufLen = w * h * 8;
        if (layer.GpuData == null || layer.GpuData.Length != bufLen)
        {
            layer.DecompressGpuData(bufLen);
        }
        if (layer.GpuData == null || layer.GpuData.Length != bufLen) return;

        // Check active selection mask
        byte[] maskBuffer = null;
        int maskW = 0, maskH = 0;
        var sel = _painter?.SelectionMask ?? _painter?.MagicWandTool?.SelectionMask;
        if (sel != null && sel.HasSelection && sel.UseSelectionMask && sel.Buffer != null)
        {
            maskBuffer = sel.Buffer;
            maskW = sel.Width;
            maskH = sel.Height;
        }

        byte[] backup = new byte[bufLen];
        bool isSamplingUnderlying = false;
        if (!_layerManager.IsBaseTextureActive && _layerManager.IsLayerRegionEmpty(layer, maskBuffer, maskW, maskH))
        {
            isSamplingUnderlying = true;
            byte[] comp = _layerManager.SampleVisibleCompositeUnderneath(_layerManager.ActiveLayerIndex);
            Buffer.BlockCopy(comp, 0, backup, 0, bufLen);
        }
        else
        {
            Buffer.BlockCopy(layer.GpuData, 0, backup, 0, bufLen);
        }

        // 1. Record Undo snapshot BEFORE applying change
        _layerManager.RecordGpuUndoSnapshot(is2DCpuStroke: true);

        var p = ColorAdjustmentParams.Default(type);
        ColorAdjustmentEngine.ApplyAdjustment(backup, layer.GpuData, w, h, p, maskBuffer, maskW, maskH, isSamplingUnderlying);

        // 4. Synchronize GPU texture and composite
        _layerManager.SyncActiveLayerGpuTexture();
        _layerManager.RecompositeGpuLayers();
        _layerManager.UpdateStandaloneComposite();
        _layerManager.SyncGpuStrokeToComposite();
        _layerManager.SetActiveContextHasPaintStrokes(true);

        // 5. Mark material dirty & workspace registration
        if (!string.IsNullOrEmpty(_layerManager.ActiveMaterialKey) && _meshHierarchy != null)
        {
            _meshHierarchy.MarkMaterialDirty(_layerManager.ActiveMaterialKey, _layerManager);
        }
        RegisterActiveStrokeMetadata();

        // 6. Update Undo/Redo & 2D canvas redraw
        _layerManager.NotifyStackChanged();
        _brushPalette?.UpdateUndoRedoState(_layerManager.CanUndo, _layerManager.CanRedo);
        var uvCanvas = GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as DeadlockPlayground.UI.UVCanvas2DUI;
        uvCanvas?.QueueCanvasRedraw();

        StudioUIManager.Instance?.ShowToast(type == AdjustmentType.Invert ? "Layer Inverted" : "Layer Desaturated");
    }


    public async void ExecuteLoadProject(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path)) return;

        string fileName = System.IO.Path.GetFileName(path);
        _studioUI?.ShowLoading(true, $"Loading project {fileName}...");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        try
        {
            // 1. Purgar estado sucio, atlas GPU, caché de parámetros VMAT y cualquier addon VPK previo ANTES de cargar el .dpp
            _lastRegisteredDirtyMatKey = null;
            _flushedMaterialKeys.Clear();
            _vanillaVmatDefaultsCache.Clear();
            if (_meshHierarchy?.Submeshes != null)
            {
                foreach (var sm in _meshHierarchy.Submeshes)
                    sm.IsDirty = false;
            }
            _layerManager?.CleanupHeroAtlas();

            var prevLoader = GetVpkLoader();
            // Clear any previously mounted Mod Gallery addon VPK so loading a .dpp project
            // loads the authentic vanilla base hero (never mounting a stale replacement VPK as the ghost!).
            prevLoader?.SetActiveAddon(null, null);
            _layerManager?.ClearAllLayers();

            // 2. Descomprimir el proyecto limpio en el workspace
            if (!ModWorkspaceSession.Instance.UnpackProject(path))
            {
                if (_lblExportStatus != null) _lblExportStatus.Text = "Error: Failed to unpack .dpp project";
                return;
            }

            var manifest = ModWorkspaceSession.Instance.Manifest;
            string targetHero = manifest?.LastActiveHeroId;
            string targetPath = manifest?.LastActiveAssetPath;
            string targetType = manifest?.LastActiveAssetType;

            // Si no había LastActiveHeroId, tomar el primer héroe del manifiesto
            if (string.IsNullOrEmpty(targetHero) && manifest?.Heroes != null && manifest.Heroes.Count > 0)
            {
                var firstHero = manifest.Heroes.Values.First();
                targetHero = firstHero.HeroId;
                var firstAsset = firstHero.Assets.FirstOrDefault();
                if (firstAsset != null)
                {
                    targetPath = firstAsset.VpkPath;
                    targetType = firstAsset.Category;
                }
            }

            var vpkLoader = GetVpkLoader();
            if (vpkLoader != null && !string.IsNullOrEmpty(targetHero))
            {
                // Restore the project's own source addon VPK (preferring a VPK bundled inside the .dpp if present,
                // falling back to SourceAddonVpkPath if it exists on disk).
                if (manifest?.Heroes != null &&
                    manifest.Heroes.TryGetValue(targetHero, out var targetHeroMeta) &&
                    targetHeroMeta != null)
                {
                    string resolvedAddonVpk = ModWorkspaceSession.Instance.ResolveSourceAddonVpkPath(targetHeroMeta);
                    if (!string.IsNullOrWhiteSpace(resolvedAddonVpk))
                    {
                        vpkLoader.SetActiveAddon(resolvedAddonVpk);
                    }
                    else if (!string.IsNullOrWhiteSpace(targetHeroMeta.SourceAddonVpkPath))
                    {
                        GD.PushWarning($"[PaintTabUI] Project references missing external mod VPK '{targetHeroMeta.SourceAddonVpkPath}' (not bundled in .dpp). Falling back to vanilla hero.");
                        _studioUI?.ShowToast(
                            "External Mod VPK Missing",
                            $"Could not find '{System.IO.Path.GetFileName(targetHeroMeta.SourceAddonVpkPath)}' (re-save with 'Bundle external mod (.vpk) in .dpp' enabled). Loaded vanilla hero instead.");
                    }
                }

                var stage = GetOrCreateParticleStage();
                if (stage != null && stage.HasActiveParticle)
                {
                    stage.UnloadActiveParticle();
                }

                if (targetType == "EnvironmentModel" ||
                    DeadlockPlayground.Catalog.DeadlockEnvironmentCatalog.IsEnvironmentKey(targetHero) ||
                    (manifest?.Heroes != null && manifest.Heroes.TryGetValue(targetHero, out var envChk) &&
                     string.Equals(envChk?.TargetKind, "EnvironmentProp", StringComparison.OrdinalIgnoreCase)))
                {
                    bool targetPathIsVmdl = !string.IsNullOrEmpty(targetPath) &&
                        (targetPath.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase) || targetPath.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase));
                    string envVmdl = targetPathIsVmdl
                        ? targetPath
                        : (manifest?.Heroes != null && manifest.Heroes.TryGetValue(targetHero, out var eh) && !string.IsNullOrEmpty(eh?.TargetVmdlPath)
                            ? eh.TargetVmdlPath
                            : DeadlockPlayground.Catalog.DeadlockEnvironmentCatalog.ResolveVmdlPathFromStableKey(targetHero));
                    string envDisp = manifest?.Heroes != null && manifest.Heroes.TryGetValue(targetHero, out var eh2) && !string.IsNullOrEmpty(eh2?.DisplayName)
                        ? eh2.DisplayName
                        : null;
                    await vpkLoader.LoadEnvironmentModelAsync(envVmdl, envDisp, targetHero);

                    if (manifest?.Heroes != null &&
                        manifest.Heroes.TryGetValue(targetHero, out var restoredEnvEntry) &&
                        (restoredEnvEntry?.CustomModel != null || (restoredEnvEntry?.Accessories != null && restoredEnvEntry.Accessories.Count > 0)) &&
                        vpkLoader.CurrentHeroNode != null)
                    {
                        var charTab = GetTree()?.Root?.FindChild("CharacterTab", true, false) as CharacterTabUI;
                        bool restoredCustom = charTab != null
                            ? await charTab.RestoreCustomModelFromWorkspaceAsync(vpkLoader.CurrentHeroNode, targetHero)
                            : false;
                        if (restoredCustom)
                        {
                            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                            if (vpkLoader.CurrentHeroNode != null && GodotObject.IsInstanceValid(vpkLoader.CurrentHeroNode))
                            {
                                SetHero(vpkLoader.CurrentHeroNode);
                                _layerManager?.ApplyOverlayParametersToMeshes();
                                if (!IsTabActive)
                                {
                                    _meshHierarchy?.ApplyToonShading(true);
                                }
                            }
                        }
                    }
                }
                else if (targetType == "ExtraModel" && !string.IsNullOrEmpty(targetPath))
                {
                    await vpkLoader.LoadExtraModelAsync(targetPath, targetHero, System.IO.Path.GetFileNameWithoutExtension(targetPath));
                }
                else
                {
                    var catEntry = DeadlockPlayground.Catalog.DeadlockHeroCatalog.GetByCodename(targetHero)
                                ?? DeadlockPlayground.Catalog.DeadlockHeroCatalog.ResolveHero(targetHero);
                    if (catEntry != null)
                    {
                        await vpkLoader.LoadHeroModelAsync(catEntry);
                    }
                    else
                    {
                        await vpkLoader.LoadHeroAsync(targetHero, targetHero);
                    }

                    if (targetType == "ParticleVFX" && !string.IsNullOrEmpty(targetPath))
                    {
                        var charTab = GetTree()?.Root?.FindChild("CharacterTab", true, false) as CharacterTabUI;
                        charTab?.LoadParticleDirectly(targetPath, ownerHeroId: targetHero);
                    }
                    else if (manifest?.Heroes != null &&
                        manifest.Heroes.TryGetValue(targetHero, out var restoredHeroEntry) &&
                        (restoredHeroEntry?.CustomModel != null || (restoredHeroEntry?.Accessories != null && restoredHeroEntry.Accessories.Count > 0)) &&
                        vpkLoader.CurrentHeroNode != null)
                    {
                        var charTab = GetTree()?.Root?.FindChild("CharacterTab", true, false) as CharacterTabUI;
                        bool restoredCustom = charTab != null
                            ? await charTab.RestoreCustomModelFromWorkspaceAsync(vpkLoader.CurrentHeroNode, targetHero)
                            : false;

                        // Wait one frame so newly bound custom MeshInstance3D nodes and deferred HeroLoaded callbacks settle,
                        // then re-initialize the material hierarchy and hydrate any staged painted textures/layers
                        // so custom models (including FBX) always keep distinct submeshes & textures on .dpp reload.
                        if (restoredCustom)
                        {
                            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                            if (vpkLoader.CurrentHeroNode != null && GodotObject.IsInstanceValid(vpkLoader.CurrentHeroNode))
                            {
                                SetHero(vpkLoader.CurrentHeroNode);
                                _layerManager?.ApplyOverlayParametersToMeshes();
                                if (!IsTabActive)
                                {
                                    _meshHierarchy?.ApplyToonShading(true);
                                }
                            }
                        }
                    }
                }
            }

            ModWorkspaceSession.Instance.HasUnsavedChanges = false;
            if (_lblExportStatus != null) _lblExportStatus.Text = $"Loaded project: {fileName}";
            _studioUI?.ShowToast($"Project Loaded: {fileName}");
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PaintTabUI] Error loading project: {ex.Message}");
        }
        finally
        {
            _studioUI?.ShowLoading(false);
        }
    }

    private void ConnectEvents()
    {
        // Subsystem events
        if (_meshHierarchy != null)
        {
            _meshHierarchy.HierarchyChanged += RefreshSubmeshListUI;
            _meshHierarchy.TargetMeshChanged += OnTargetMeshChanged;
        }

        if (_layerManager != null)
        {
            _layerManager.StackChanged += () =>
            {
                RefreshLayersListUI();
                _brushPalette?.UpdateUndoRedoState(_layerManager.CanUndo, _layerManager.CanRedo);

                if (_layerManager.IsStandaloneTextureMode && !string.IsNullOrEmpty(_activeParticleVtexPath)
                    && _layerManager.HasPaintStrokes())
                {
                    var st = GetOrCreateParticleStage();
                    var baked = _layerManager.BakeCompositeImage();
                    if (st != null && baked != null)
                    {
                        st.UpdateParticleTexture(_activeParticleVtexPath, baked);
                    }
                    var uvCanvas = GetTree()?.Root?.FindChild("UVCanvas2D", true, false) as UVCanvas2DUI
                                ?? GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
                    uvCanvas?.QueueCanvasRedraw();
                }
            };
            _layerManager.LayerSelected += OnLayerSelected;
            _layerManager.ExternalChannelMapImported += (_) => RegisterActiveStrokeMetadata();
        }

        // Workspace session synchronization events
        ModWorkspaceSession.Instance.OnAssetDiscarded += OnWorkspaceAssetDiscarded;
        ModWorkspaceSession.Instance.OnWorkspaceCleared += OnWorkspaceCleared;

        // Header controls
        if (_optTargetMesh != null)
        {
            _optTargetMesh.ItemSelected += (idx) =>
            {
                var submeshes = _meshHierarchy?.Submeshes;
                if (submeshes != null && idx >= 0 && idx < submeshes.Count)
                {
                    _meshHierarchy.SelectTarget(submeshes[(int)idx], submeshes[(int)idx].SurfaceIndex);
                }
            };
        }



        if (_btnSaveProject != null)
        {
            _btnSaveProject.Pressed += OnSaveProjectPressed;
        }

        if (_btnLoadProject != null)
        {
            _btnLoadProject.Pressed += OnLoadProjectPressed;
        }

        // Submesh Actions
        if (_btnShowAllMeshes != null)
        {
            _btnShowAllMeshes.Pressed += () =>
            {
                var pStage = GetOrCreateParticleStage();
                if (pStage != null && pStage.HasActiveParticle)
                {
                    for (int i = 0; i < pStage.Renderers.Count; i++)
                    {
                        pStage.SetRendererVisibility(i, true);
                    }
                    UpdateParticleTexturesGroup();
                }
                else
                {
                    _meshHierarchy?.ShowAll();
                }
            };
        }
        if (_btnHideAccMeshes != null)
        {
            _btnHideAccMeshes.Pressed += () => _meshHierarchy?.HideAccessories();
        }

        // Layer Actions
        if (_btnAddLayer != null)
        {
            _btnAddLayer.Pressed += () => _layerManager?.AddNewLayer();
        }
        if (_btnDeleteLayer != null)
        {
            _btnDeleteLayer.TooltipText = "Delete active layer\nShift+Click: Delete across all materials\nRight-Click: Options";
            _btnDeleteLayer.Pressed += () =>
            {
                if (_layerManager == null) return;
                if (Input.IsKeyPressed(Key.Shift))
                {
                    _layerManager.DeleteActiveLayerAcrossAllMaterials();
                    ReconcileWorkspaceAfterDeleteAcrossAllMaterials();
                }
                else
                {
                    string matKey = _layerManager.ActiveMaterialKey;
                    _layerManager.DeleteActiveLayer();
                    CheckAndUnregisterIfMaterialClean(matKey);
                }
            };
            _btnDeleteLayer.GuiInput += (ev) =>
            {
                if (ev is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Right && mb.Pressed)
                {
                    if (_layerManager != null)
                    {
                        ShowLayerContextMenu(_layerManager.ActiveLayerIndex, mb.GlobalPosition);
                    }
                }
            };
        }
        if (_btnMoveUp != null)
        {
            _btnMoveUp.Pressed += () =>
            {
                if (_layerManager == null) return;
                int idx = _layerManager.ActiveLayerIndex;
                if (idx >= 0 && idx < _layerManager.Layers.Count - 1) _layerManager.MoveLayer(idx, idx + 1);
            };
        }
        if (_btnMoveDown != null)
        {
            _btnMoveDown.Pressed += () =>
            {
                if (_layerManager == null) return;
                int idx = _layerManager.ActiveLayerIndex;
                if (idx > 0) _layerManager.MoveLayer(idx, idx - 1);
            };
        }

     if (_optLayerBlend != null)
        {
            _optLayerBlend.ItemSelected += (idx) =>
            {
                if (_layerManager == null) return;
                if (_layerManager.ActiveLayer != null && _layerManager.ActiveLayer.BlendMode == (LayerBlendMode)idx) return;
                _layerManager.SetLayerBlendMode(_layerManager.ActiveLayerIndex, (LayerBlendMode)idx);
                _painter?.SyncCameraBrushProperties(force: true);
                RegisterActiveStrokeMetadata();
            };
        }

        if (_sliderLayerOpacity != null)
        {
            _sliderLayerOpacity.Scrollable = false;
            _sliderLayerOpacity.ValueChanged += (val) =>
            {
                if (_layerManager == null) return;
                if (_layerManager.ActiveLayer != null && Mathf.Abs(_layerManager.ActiveLayer.Opacity - (float)val) < 0.005f) return;
                _layerManager.SetLayerOpacity(_layerManager.ActiveLayerIndex, (float)val);
                if (_lblLayerOpacity != null) _lblLayerOpacity.Text = $"{Mathf.RoundToInt(val * 100)}%";
                _painter?.SyncCameraBrushProperties(force: true);
                RegisterActiveStrokeMetadata();
            };
        }

        // Export Actions
        if (_btnExportPng != null)
        {
            _btnExportPng.Pressed += () =>
            {
                if (_exportFileDialog != null)
                {
                    _exportFileDialog.FileMode = FileDialog.FileModeEnum.SaveFile;
                    _exportFileDialog.Filters = new[] { "*.png ; PNG Image" };
                    _exportFileDialog.PopupCentered(new Vector2I(700, 500));
                }
            };
        }

        if (_btnExportVmat != null)
        {
            _btnExportVmat.Pressed += () =>
            {
                if (_exportFileDialog != null)
                {
                    _exportFileDialog.FileMode = FileDialog.FileModeEnum.SaveFile;
                    _exportFileDialog.Filters = new[] { "*.vmat ; Valve Material" };
                    _exportFileDialog.PopupCentered(new Vector2I(700, 500));
                }
            };
        }

        if (_btnInstallCitadel != null)
        {
            _btnInstallCitadel.Pressed += () =>
            {
                OpenExportModDialog();
            };
        }

        if (_exportFileDialog != null)
        {
            _exportFileDialog.FileSelected += (path) =>
            {
                if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    var res = _exporter?.ExportFlattenedPng(path);
                    if (_lblExportStatus != null && res != null)
                    {
                        _lblExportStatus.Text = res.Success ? $"Saved PNG: {Path.GetFileName(path)}" : $"Error: {res.ErrorMessage}";
                    }
                }
                else if (path.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase))
                {
                    string heroName = _currentHero?.Name.ToString().Replace("Hero_", "") ?? "hero";
                    string meshName = _meshHierarchy?.ActiveTarget?.RawName ?? "body";
                    string relativeTexPath = $"materials/heroes/{heroName}/{heroName}_{meshName}_color.png";
                    var res = _exporter?.ExportVmat(path, relativeTexPath);
                    if (_lblExportStatus != null && res != null)
                    {
                        _lblExportStatus.Text = res.Success ? $"Saved VMAT: {Path.GetFileName(path)}" : $"Error: {res.ErrorMessage}";
                    }
                }
            };
        }
    }

    public void SetCurrentHero(Node3D hero)
    {
        SetHero(hero);
    }

    public void SetHero(Node3D heroNode)
    {
        if (_currentHero != null && _currentHero != heroNode)
        {
            FlushActiveChangesToWorkspace(true);
        }

        _currentHero = heroNode;
        _hasCachedPaintVisibility = false;
        _cachedPaintSubmeshVisibility = null;
        _cachedPaintPreSoloVisibility = null;
        _cachedPaintSoloedSubmesh = null;
        _lastRegisteredDirtyMatKey = null;
        _flushedMaterialKeys.Clear();

        if (heroNode == null)
        {
            ClearHero();
            return;
        }

        string heroName = heroNode.Name.ToString().Replace("Hero_", "");
        if (_lblHeroName != null) _lblHeroName.Text = $"HERO: {heroName.ToUpperInvariant()}";

        // 1. Scan submesh hierarchy (generates UV2 unwraps)
        _meshHierarchy?.ScanHero(heroNode);

        if (_particleStage != null && _particleStage.HasActiveParticle)
        {
            _meshHierarchy?.HideAll();
            HideAllMeshesRecursive(heroNode);
        }
        else if (_painter != null && _painter.IsPaintingActive)
        {
            CacheCharacterPose();
            if (_useBindPoseInPaint)
            {
                ResetCharacterPose();
            }
            if (_meshHierarchy != null)
            {
                _meshHierarchy.IsPaintingModeActive = true;
            }
            _meshHierarchy?.ApplyToonShading(false);
        }

        // 2. Setup GPU Texture Painter OverlayAtlasManager on the hero
        _painter?.ResetSession();
        _layerManager?.ClearHistory();
        var vpkLoaderPkg = GetVpkLoader();
        if (_layerManager != null && vpkLoaderPkg != null)
        {
            _layerManager.ActiveVpkPackage = vpkLoaderPkg.GetOrCreateBasePackage();
            _layerManager.ActiveAddonPackage = vpkLoaderPkg.AddonPackage;
        }
        _layerManager?.SetupForHero(heroNode);

        // 3. Register submeshes and apply overlay parameters to meshes
        if (_layerManager != null && _meshHierarchy != null)
        {
            _layerManager.ClearRegisteredSubmeshes();
            foreach (var submesh in _meshHierarchy.Submeshes)
            {
                if (submesh.Mesh != null)
                {
                    _layerManager.RegisterSubmesh(submesh.Mesh);
                }
            }
            _layerManager.ApplyOverlayParametersToMeshes();
            _layerManager.RebuildBaseAtlasBuffer();
        }

        // 4. Populate target dropdown and select default
        PopulateTargetDropdown();

        // 5. Update canvas resolution label
        UpdateCanvasResolutionLabel();

        // 6. Refresh submesh list UI
        RefreshSubmeshListUI();

        UpdateControlsState(true);
        NotifyUvCanvasChannelBar();

        if (_brushPalette != null)
        {
            _brushPalette.SyncFromPainter();
        }

        var vpkLoader = GetVpkLoader();
        _currentHeroId = vpkLoader?.LastLoadedHeroEntry?.InternalCodename 
                      ?? vpkLoader?.BaseHeroEntry?.InternalCodename 
                      ?? vpkLoader?.LastLoadedHeroKey 
                      ?? heroName.ToLowerInvariant();
        _currentHeroDisplayName = vpkLoader?.LastLoadedHeroEntry?.DisplayName 
                               ?? vpkLoader?.BaseHeroEntry?.DisplayName 
                               ?? vpkLoader?.LastLoadedDisplayName 
                               ?? _currentHeroId;
        _currentHeroIsExtra = vpkLoader?.IsExtraModelLoaded ?? false;
        _currentHeroIsEnvironment = vpkLoader?.IsEnvironmentModelLoaded ?? false;

        string catalogVmdl = vpkLoader?.LastLoadedVmdlPath
                          ?? vpkLoader?.LastLoadedHeroEntry?.VmdlRelativePath
                          ?? vpkLoader?.BaseHeroEntry?.VmdlRelativePath
                          ?? DeadlockPlayground.Catalog.DeadlockHeroCatalog.ResolveHero(_currentHeroId)?.VmdlRelativePath;

        if (string.IsNullOrEmpty(catalogVmdl))
        {
            string heroFolder = SkinExporter.ResolveHeroInternalFolder(_currentHeroId, _meshHierarchy?.Submeshes?.ToList());
            catalogVmdl = $"{heroFolder}/{_currentHeroId}.vmdl_c";
        }
        _currentHeroVmdlPath = catalogVmdl;

        RestoreStagedTexturesFromWorkspace(_currentHeroId);
    }


    private VpkLoaderTest _cachedVpkLoader;
    private VpkLoaderTest GetVpkLoader()
    {
        if (_cachedVpkLoader == null || !GodotObject.IsInstanceValid(_cachedVpkLoader))
        {
            _cachedVpkLoader = GetTree()?.Root?.FindChild("VpkLoaderTest", true, false) as VpkLoaderTest;
        }
        return _cachedVpkLoader;
    }
    private string _lastRegisteredDirtyMatKey = null;

    private static void ConfigureLayerIconButton(Button btn, Texture2D icon, int iconSize = 18)
    {
        if (btn == null) return;
        if (icon != null) btn.Icon = icon;
        btn.ExpandIcon = true;
        btn.IconAlignment = HorizontalAlignment.Center;
        btn.CustomMinimumSize = new Vector2(30, 30);
        btn.ThemeTypeVariation = "IconButton";
        btn.AddThemeConstantOverride("icon_max_width", iconSize);
    }

    private static readonly MaterialTextureChannel[] s_workspaceChannels =
    {
        MaterialTextureChannel.Color,
        MaterialTextureChannel.AmbientOcclusion,
        MaterialTextureChannel.Normal,
        MaterialTextureChannel.Roughness,
        MaterialTextureChannel.Shadow,
        MaterialTextureChannel.SelfIllum,
        MaterialTextureChannel.TintMask,
        MaterialTextureChannel.Metalness,
        MaterialTextureChannel.RimMask,
        MaterialTextureChannel.OutlineMask
    };

    private static string ResolveWorkspaceChannelVtexPath(SubmeshNodeInfo sm, MaterialTextureChannel channel)
    {
        if (sm == null) return "";
        if (channel == MaterialTextureChannel.Color)
        {
            return sm.OriginalColorVtexCPath ?? sm.OriginalVmatPath ?? sm.MaterialName ?? sm.DisplayName ?? "";
        }

        var chSet = sm.Channels;
        var entry = chSet?.GetChannel(channel);
        if (channel == MaterialTextureChannel.Normal || channel == MaterialTextureChannel.Roughness)
        {
            string packed = entry?.PackedSourceVtexPath;
            if (!string.IsNullOrEmpty(packed) && packed.Contains(".vtex", StringComparison.OrdinalIgnoreCase))
            {
                return $"{packed}::ch:{channel}";
            }
        }

        string candidate = entry?.SourcePath;
        if (!string.IsNullOrEmpty(candidate) && candidate.Contains(".vtex", StringComparison.OrdinalIgnoreCase))
        {
            return candidate;
        }

        string fallback = channel switch
        {
            MaterialTextureChannel.AmbientOcclusion => sm.OriginalAoVtex,
            MaterialTextureChannel.Normal => sm.OriginalNormalVtex,
            MaterialTextureChannel.OutlineMask => sm.OriginalNprOutlineVtex,
            MaterialTextureChannel.TintMask => sm.OriginalMaskVtex,
            _ => null
        };
        if (string.IsNullOrEmpty(fallback) && sm.OriginalTextureParams != null)
        {
            string[] keys = channel switch
            {
                MaterialTextureChannel.Roughness => new[] { "g_tRoughness" },
                MaterialTextureChannel.Shadow => new[] { "g_tNprTransmissiveColor", "TextureNprTramsissiveColor1", "TextureNprTransmissiveColor", "g_tShadowTint" },
                MaterialTextureChannel.SelfIllum => new[] { "g_tSelfIllumMask" },
                MaterialTextureChannel.Metalness => new[] { "g_tMetalness" },
                MaterialTextureChannel.RimMask => new[] { "g_tRimLightMask" },
                _ => Array.Empty<string>()
            };
            foreach (string k in keys)
            {
                if (sm.OriginalTextureParams.TryGetValue(k, out string val) && !string.IsNullOrEmpty(val))
                {
                    fallback = val;
                    break;
                }
            }
        }
        if (!string.IsNullOrEmpty(fallback) && fallback.Contains(".vtex", StringComparison.OrdinalIgnoreCase))
        {
            return fallback;
        }

        string anchor = !string.IsNullOrEmpty(sm.OriginalVmatPath)
            ? sm.OriginalVmatPath
            : (sm.OriginalColorVtexCPath ?? sm.MaterialName ?? sm.DisplayName ?? "material");
        return $"{anchor}::ch:{channel}";
    }

    private static string StripWorkspaceChannelTag(string vtexPath, out MaterialTextureChannel? explicitChannel)
    {
        explicitChannel = null;
        if (string.IsNullOrEmpty(vtexPath)) return vtexPath ?? "";
        int idx = vtexPath.IndexOf("::ch:", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            string chPart = vtexPath.Substring(idx + 5);
            if (Enum.TryParse<MaterialTextureChannel>(chPart, ignoreCase: true, out var parsed))
            {
                explicitChannel = parsed;
            }
            return vtexPath.Substring(0, idx);
        }
        return vtexPath;
    }

    private static MaterialTextureChannel ResolveChannelFromWorkspaceVtex(SubmeshNodeInfo sm, string vtexPath, WorkspaceMaterialEntry matEntry)
    {
        if (matEntry?.TextureChannels != null &&
            matEntry.TextureChannels.TryGetValue(vtexPath, out string chStr) &&
            Enum.TryParse<MaterialTextureChannel>(chStr, ignoreCase: true, out var recorded))
        {
            return recorded;
        }

        string cleanPath = StripWorkspaceChannelTag(vtexPath, out var explicitChannel);
        if (explicitChannel.HasValue) return explicitChannel.Value;

        if (sm != null)
        {
            if (string.Equals(cleanPath, sm.OriginalColorVtexCPath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleanPath, sm.OriginalVmatPath, StringComparison.OrdinalIgnoreCase))
            {
                return MaterialTextureChannel.Color;
            }
            if (sm.Channels != null)
            {
                foreach (var kv in sm.Channels.Channels)
                {
                    if (!string.IsNullOrEmpty(kv.Value?.SourcePath) &&
                        string.Equals(kv.Value.SourcePath, cleanPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return kv.Key;
                    }
                }
            }
            if (string.Equals(cleanPath, sm.OriginalAoVtex, StringComparison.OrdinalIgnoreCase)) return MaterialTextureChannel.AmbientOcclusion;
            if (string.Equals(cleanPath, sm.OriginalNormalVtex, StringComparison.OrdinalIgnoreCase)) return MaterialTextureChannel.Normal;
            if (string.Equals(cleanPath, sm.OriginalMaskVtex, StringComparison.OrdinalIgnoreCase)) return MaterialTextureChannel.TintMask;
            if (string.Equals(cleanPath, sm.OriginalNprOutlineVtex, StringComparison.OrdinalIgnoreCase)) return MaterialTextureChannel.OutlineMask;
        }
        return MaterialTextureChannel.Color;
    }

    private static void RecordWorkspaceChannelMapping(string heroId, string ownerAssetPath, string materialPath, string vtexPath, MaterialTextureChannel channel)
    {
        if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(vtexPath) || string.IsNullOrEmpty(materialPath)) return;
        var session = ModWorkspaceSession.Instance;
        if (!session.Manifest.Heroes.TryGetValue(heroId, out var hE)) return;
        string assetVpkPath = !string.IsNullOrEmpty(ownerAssetPath) ? ownerAssetPath : materialPath;
        var aE = hE.Assets.FirstOrDefault(a => string.Equals(a.VpkPath, assetVpkPath, StringComparison.OrdinalIgnoreCase));
        var mE = aE?.Materials.FirstOrDefault(m => string.Equals(m.MaterialPath, materialPath, StringComparison.OrdinalIgnoreCase));
        if (mE == null) return;
        mE.TextureChannels ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!mE.TextureChannels.TryGetValue(vtexPath, out string existing) ||
            !string.Equals(existing, channel.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            mE.TextureChannels[vtexPath] = channel.ToString();
            session.SaveManifest();
        }
    }

    public void RegisterActiveStrokeMetadata()
    {
        try
        {
            if (_layerManager == null) return;
            _layerManager.SetActiveContextHasPaintStrokes(true);

            string matKey = _layerManager.ActiveMaterialKey;
            string baseMatKey = SkinLayerManager.StripChannelSuffix(matKey);
            MaterialTextureChannel activeCh = _layerManager.ActiveTextureChannel;
            _flushedMaterialKeys.Remove(matKey ?? "");

            if (_meshHierarchy != null)
            {
                if (!string.IsNullOrEmpty(baseMatKey))
                {
                    _meshHierarchy.MarkMaterialDirty(baseMatKey, _layerManager);
                }
                else if (_layerManager.TargetMesh != null)
                {
                    _meshHierarchy.MarkSubmeshDirty(_layerManager.TargetMesh);
                }
            }

            UpdateSubmeshRowHighlights();

            if (_particleStage != null && _particleStage.HasActiveParticle && !string.IsNullOrEmpty(_activeParticleVtexPath))
            {
                string pHeroId = !string.IsNullOrEmpty(_particleStage.ActiveOwnerHeroId)
                    ? _particleStage.ActiveOwnerHeroId
                    : (!string.IsNullOrEmpty(_currentHeroId) ? _currentHeroId : "particles");
                string pHeroDisplay = !string.IsNullOrEmpty(_currentHeroDisplayName) ? _currentHeroDisplayName : pHeroId;

                ModWorkspaceSession.Instance.RegisterPendingModifiedTexture(
                    pHeroId,
                    pHeroDisplay,
                    "ParticleVFX",
                    _particleStage.ActiveVpcfPath,
                    _activeParticleVtexPath,
                    System.IO.Path.GetFileName(_activeParticleVtexPath),
                    _activeParticleVtexPath);
            }
            else if (_currentHero != null && _meshHierarchy != null)
            {
                string heroId = !string.IsNullOrEmpty(_currentHeroId) ? _currentHeroId : _currentHero.Name.ToString().Replace("Hero_", "").ToLowerInvariant();
                string heroDisplayName = !string.IsNullOrEmpty(_currentHeroDisplayName) ? _currentHeroDisplayName : heroId;
                bool isExtra = _currentHeroIsExtra;
                string category = _currentHeroIsEnvironment ? "EnvironmentModel" : (isExtra ? "ExtraModel" : "CharacterModel");
                string ownerPath = !string.IsNullOrEmpty(_currentHeroVmdlPath) ? _currentHeroVmdlPath : $"models/heroes_staging/{heroId}/{heroId}.vmdl_c";

                foreach (var sm in _meshHierarchy.Submeshes)
                {
                    if (sm.IsDirty && sm.Mesh != null)
                    {
                        string smMatKey = _layerManager.GetMaterialKey(sm.Mesh, sm.SurfaceIndex);
                        if (string.IsNullOrEmpty(baseMatKey) || string.Equals(smMatKey, baseMatKey, StringComparison.OrdinalIgnoreCase))
                        {
                            string vtexPath = ResolveWorkspaceChannelVtexPath(sm, activeCh);
                            ModWorkspaceSession.Instance.RegisterPendingModifiedTexture(
                                heroId,
                                heroDisplayName,
                                category,
                                ownerPath,
                                sm.OriginalVmatPath,
                                sm.DisplayName,
                                vtexPath);
                            RecordWorkspaceChannelMapping(heroId, ownerPath, sm.OriginalVmatPath, vtexPath, activeCh);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PaintTabUI] Error registering active stroke metadata: {ex.Message}");
        }
    }

    public void FlushActiveChangesToWorkspace(bool syncDisk = true)
    {
        try
        {
            if (syncDisk)
            {
                ExecuteWorkspaceFlush();
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PaintTabUI] Error triggering workspace flush: {ex.Message}");
        }
    }

    private readonly HashSet<string> _flushedMaterialKeys = new(StringComparer.OrdinalIgnoreCase);

    private void ExecuteWorkspaceFlush()
    {
        try
        {
            int flushedCount = 0;
            string toastSubtitle = "";

            // 1. Flush character model / extra model paint changes across all edited material channels
            if (_currentHero != null && _meshHierarchy != null && _layerManager != null)
            {
                _layerManager.SaveActiveContext();
                _meshHierarchy.ReconcileDirtyStates(_layerManager);
                var dirtySubmeshes = _meshHierarchy.Submeshes.Where(s => s.IsDirty).ToList();
                if (dirtySubmeshes.Count > 0)
                {
                    string heroId = !string.IsNullOrEmpty(_currentHeroId)
                        ? _currentHeroId
                        : _currentHero.Name.ToString().Replace("Hero_", "").ToLowerInvariant();
                    string heroDisplayName = !string.IsNullOrEmpty(_currentHeroDisplayName)
                        ? _currentHeroDisplayName
                        : heroId;
                    bool isExtra = _currentHeroIsExtra;
                    string category = _currentHeroIsEnvironment ? "EnvironmentModel" : (isExtra ? "ExtraModel" : "CharacterModel");
                    string ownerPath = !string.IsNullOrEmpty(_currentHeroVmdlPath)
                        ? _currentHeroVmdlPath
                        : $"models/heroes_staging/{heroId}/{heroId}.vmdl_c";
                    toastSubtitle = heroDisplayName;

                    var processedChannelKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var sm in dirtySubmeshes)
                    {
                        string baseMatKey = _layerManager.GetMaterialKey(sm.Mesh, sm.SurfaceIndex);

                        foreach (var ch in s_workspaceChannels)
                        {
                            if (!_layerManager.HasChannelEdits(sm, ch)) continue;

                            string chCtxKey = !string.IsNullOrEmpty(baseMatKey)
                                ? SkinLayerManager.GetChannelContextKey(baseMatKey, ch)
                                : "";
                            if (!string.IsNullOrEmpty(chCtxKey) && !processedChannelKeys.Add(chCtxKey))
                            {
                                continue; // Already baked this material channel!
                            }
                            // if (!string.IsNullOrEmpty(chCtxKey) && _flushedMaterialKeys.Contains(chCtxKey))
                            // {
                            //     continue; // Already flushed to disk and no new strokes since!
                            // }

                            var baked = _layerManager.BakeChannelImageForSubmesh(sm, ch);
                            if (baked != null && !baked.IsEmpty())
                            {
                                string vtexPath = ResolveWorkspaceChannelVtexPath(sm, ch);
                                ModWorkspaceSession.Instance.StageTexture(
                                    heroId,
                                    heroDisplayName,
                                    category,
                                    ownerPath,
                                    sm.OriginalVmatPath,
                                    sm.DisplayName,
                                    vtexPath,
                                    baked);

                                var stagedLayers = _layerManager.StageMaterialLayersToWorkspace(chCtxKey, vtexPath);
                                if (ModWorkspaceSession.Instance.Manifest.Heroes.TryGetValue(heroId, out var hE))
                                {
                                    var aE = hE.Assets.FirstOrDefault(a => string.Equals(a.VpkPath, ownerPath, StringComparison.OrdinalIgnoreCase));
                                    var mE = aE?.Materials.FirstOrDefault(m => string.Equals(m.MaterialPath, sm.OriginalVmatPath, StringComparison.OrdinalIgnoreCase));
                                    if (mE != null)
                                    {
                                        mE.TextureChannels ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                        mE.TextureChannels[vtexPath] = ch.ToString();

                                        int activeIdx = string.Equals(_layerManager.ActiveMaterialKey, chCtxKey, StringComparison.OrdinalIgnoreCase)
                                            ? _layerManager.ActiveLayerIndex
                                            : _layerManager.GetContextActiveLayerIndex(chCtxKey);

                                        if (ch == MaterialTextureChannel.Color)
                                        {
                                            if (stagedLayers.Count > 0) mE.Layers = stagedLayers;
                                            mE.ActiveLayerIndex = activeIdx;
                                            mE.Width = baked.GetWidth();
                                            mE.Height = baked.GetHeight();

                                            bool hasBaseEdits = _layerManager.HasEditedBaseTextureForMaterial(chCtxKey);
                                            bool hasAlphaEdits = _layerManager.HasEditedAlphaForMaterial(chCtxKey);
                                            mE.HasBaseTextureEdits = hasBaseEdits;
                                            mE.HasBaseAlphaEdits = hasAlphaEdits;
                                            mE.EnableAlphaTransparency = _layerManager.EnableAlphaTransparency &&
                                                string.Equals(_layerManager.ActiveMaterialKey, chCtxKey, StringComparison.OrdinalIgnoreCase);
                                            var curChSet = _layerManager.GetChannelSetForMesh(sm.Mesh, chCtxKey);
                                            mE.AlphaModeOverride = (curChSet != null && curChSet.AlphaModeOverride != MaterialAlphaMode.Auto)
                                                ? curChSet.AlphaModeOverride.ToString()
                                                : "";

                                            if (hasBaseEdits || hasAlphaEdits)
                                            {
                                                var baseImg = _layerManager.ExportBaseTextureToImage(chCtxKey);
                                                if (baseImg != null && !baseImg.IsEmpty())
                                                {
                                                    string baseKey = $"{vtexPath}__base";
                                                    string baseFileName = ModWorkspaceSession.Instance.SanitizePathToFileName(baseKey, ".png");
                                                    string baseRelPath = Path.Combine("textures", baseFileName).Replace('\\', '/');
                                                    ModWorkspaceSession.Instance.StageRawLayerImage(baseKey, baseFileName, baseImg);
                                                    mE.BaseTexturePngRelPath = baseRelPath;
                                                }
                                            }
                                            else
                                            {
                                                mE.BaseTexturePngRelPath = "";
                                            }
                                        }
                                        else if (stagedLayers.Count > 0)
                                        {
                                            mE.ChannelLayers ??= new Dictionary<string, List<WorkspaceLayerEntry>>(StringComparer.OrdinalIgnoreCase);
                                            mE.ChannelActiveLayerIndices ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                                            mE.ChannelLayers[ch.ToString()] = stagedLayers;
                                            mE.ChannelActiveLayerIndices[ch.ToString()] = activeIdx;
                                        }
                                        ModWorkspaceSession.Instance.SaveManifest();
                                    }
                                }

                                if (!string.IsNullOrEmpty(chCtxKey)) _flushedMaterialKeys.Add(chCtxKey);
                                flushedCount++;
                            }
                        }
                    }
                }
            }

            // 2. Flush particle VFX changes
            if (_particleStage != null && _particleStage.HasActiveParticle)
            {
                _particleStage.FlushOverridesToWorkspace();
            }

            if (flushedCount > 0)
            {
                _studioUI?.ShowToast($"Workspace Saved ({flushedCount} texture{(flushedCount > 1 ? "s" : "")})", toastSubtitle);
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PaintTabUI] Error executing workspace flush: {ex.Message}");
        }
    }

    private void RestoreStagedTexturesFromWorkspace(string heroId)
    {
        if (string.IsNullOrEmpty(heroId) || _layerManager == null || _meshHierarchy == null) return;
        try
        {
            var session = ModWorkspaceSession.Instance;
            if (!session.Manifest.Heroes.TryGetValue(heroId, out var heroEntry) || heroEntry == null) return;

            string loadedAddon = (_currentHero != null && _currentHero.HasMeta("SourceAddonVpkPath"))
                ? _currentHero.GetMeta("SourceAddonVpkPath").AsString()
                : "";
            string stagedAddon = heroEntry.SourceAddonVpkPath ?? "";
            if (!string.Equals(loadedAddon, stagedAddon, StringComparison.OrdinalIgnoreCase))
            {
                GD.Print($"[PaintTabUI] Skipping staged workspace textures for '{heroId}' (addon mismatch: loaded='{loadedAddon}', staged='{stagedAddon}').");
                return;
            }

            // Ensure all submeshes have their atlas managers allocated so GPU RIDs exist
            _layerManager.EnsureAllSubmeshAtlases(_meshHierarchy);

            bool anyRestored = false;
            foreach (var asset in heroEntry.Assets)
            {
                if (asset.Category == "ParticleVFX") continue;
                foreach (var (vtexPath, relPath) in asset.ModifiedTextures)
                {
                    var stagedImg = session.GetStagedTexture(vtexPath);
                    if (stagedImg == null || stagedImg.IsEmpty()) continue;

                    string cleanVtexPath = StripWorkspaceChannelTag(vtexPath, out _);
                    string normVtex = cleanVtexPath.Replace('\\', '/').Trim('/');
                    string vtexBase = Path.GetFileNameWithoutExtension(normVtex);
                    if (vtexBase.EndsWith("_c", StringComparison.OrdinalIgnoreCase))
                        vtexBase = Path.GetFileNameWithoutExtension(vtexBase);

                    // Pass 1: Strict exact-path match (prevents modded/custom-named materials from colliding)
                    var targetSubmesh = _meshHierarchy.Submeshes.FirstOrDefault(s =>
                    {
                        if (string.Equals(s.OriginalColorVtexCPath, cleanVtexPath, StringComparison.OrdinalIgnoreCase)) return true;
                        if (string.Equals(s.OriginalVmatPath, cleanVtexPath, StringComparison.OrdinalIgnoreCase)) return true;

                        if (s.Channels != null)
                        {
                            foreach (var kv in s.Channels.Channels)
                            {
                                if (string.Equals(kv.Value?.SourcePath, cleanVtexPath, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(kv.Value?.PackedSourceVtexPath, cleanVtexPath, StringComparison.OrdinalIgnoreCase))
                                {
                                    return true;
                                }
                            }
                        }

                        string sVmat = s.OriginalVmatPath?.Replace('\\', '/')?.Trim('/');
                        if (!string.IsNullOrEmpty(sVmat))
                        {
                            if (sVmat.Equals(normVtex, StringComparison.OrdinalIgnoreCase)) return true;
                            string vmatBase = Path.GetFileNameWithoutExtension(sVmat);
                            if (vmatBase.Equals(vtexBase, StringComparison.OrdinalIgnoreCase) ||
                                vtexBase.StartsWith(vmatBase + "_", StringComparison.OrdinalIgnoreCase) ||
                                vtexBase.StartsWith(vmatBase + ".", StringComparison.OrdinalIgnoreCase) ||
                                vmatBase.StartsWith(vtexBase + "_", StringComparison.OrdinalIgnoreCase) ||
                                vmatBase.StartsWith(vtexBase + ".", StringComparison.OrdinalIgnoreCase))
                                return true;
                        }

                        string sColor = s.OriginalColorVtexCPath?.Replace('\\', '/')?.Trim('/');
                        if (!string.IsNullOrEmpty(sColor))
                        {
                            if (sColor.Equals(normVtex, StringComparison.OrdinalIgnoreCase)) return true;
                            string colorBase = Path.GetFileNameWithoutExtension(sColor);
                            if (colorBase.Equals(vtexBase, StringComparison.OrdinalIgnoreCase)) return true;
                        }

                        return false;
                    });

                    // Pass 2: Boundary-aware filename/stem fallback (never raw StartsWith or DisplayName substring)
                    if (targetSubmesh == null)
                    {
                        targetSubmesh = _meshHierarchy.Submeshes.FirstOrDefault(s =>
                        {
                            string sColor = s.OriginalColorVtexCPath?.Replace('\\', '/')?.Trim('/');
                            if (!string.IsNullOrEmpty(sColor))
                            {
                                string colorBase = Path.GetFileNameWithoutExtension(sColor);
                                if (colorBase.EndsWith("_c", StringComparison.OrdinalIgnoreCase))
                                    colorBase = Path.GetFileNameWithoutExtension(colorBase);
                                if (colorBase.Equals(vtexBase, StringComparison.OrdinalIgnoreCase)) return true;
                            }

                            string sVmat = s.OriginalVmatPath?.Replace('\\', '/')?.Trim('/');
                            if (!string.IsNullOrEmpty(sVmat))
                            {
                                string vmatBase = Path.GetFileNameWithoutExtension(sVmat);
                                if (vmatBase.EndsWith("_c", StringComparison.OrdinalIgnoreCase))
                                    vmatBase = Path.GetFileNameWithoutExtension(vmatBase);
                                if (vmatBase.Equals(vtexBase, StringComparison.OrdinalIgnoreCase) ||
                                    vtexBase.StartsWith(vmatBase + "_", StringComparison.OrdinalIgnoreCase) ||
                                    vtexBase.StartsWith(vmatBase + ".", StringComparison.OrdinalIgnoreCase))
                                    return true;
                            }

                            return false;
                        });
                    }

                    if (targetSubmesh != null && targetSubmesh.Mesh != null)
                    {
                        string baseMatKey = _layerManager.GetMaterialKey(targetSubmesh.Mesh, targetSubmesh.SurfaceIndex);

                        var matEntry = asset.Materials.FirstOrDefault(m =>
                            string.Equals(m.MaterialPath, targetSubmesh.OriginalVmatPath, StringComparison.OrdinalIgnoreCase) ||
                            m.Textures.ContainsKey(vtexPath) ||
                            (m.TextureChannels != null && m.TextureChannels.ContainsKey(vtexPath)));

                        MaterialTextureChannel ch = ResolveChannelFromWorkspaceVtex(targetSubmesh, vtexPath, matEntry);
                        string chCtxKey = SkinLayerManager.GetChannelContextKey(baseMatKey, ch);

                        // Ensure all submeshes sharing this material have their atlas linked and are marked dirty
                        foreach (var sub in _meshHierarchy.Submeshes)
                        {
                            if (sub.Mesh != null && string.Equals(_layerManager.GetMaterialKey(sub.Mesh, sub.SurfaceIndex), baseMatKey, StringComparison.OrdinalIgnoreCase))
                            {
                                _layerManager.EnsureSubmeshAtlas(sub.Mesh);
                                sub.IsDirty = true;
                                if (ch != MaterialTextureChannel.Color && sub.Channels != null)
                                {
                                    var chEntry = sub.Channels.GetChannel(ch);
                                    if (chEntry == null)
                                    {
                                        chEntry = new ChannelMapEntry { Channel = ch, IsPresent = true, IsEnabled = true };
                                        sub.Channels.SetChannel(ch, chEntry);
                                    }
                                    chEntry.IsDirty = true;
                                    chEntry.IsPresent = true;
                                    chEntry.IsEnabled = true;
                                    chEntry.SourceImage = stagedImg;
                                    chEntry.Texture = ImageTexture.CreateFromImage(stagedImg);
                                }
                            }
                        }

                        int defaultW = _layerManager.CanvasSize.X > 0 ? _layerManager.CanvasSize.X : 2048;
                        int defaultH = _layerManager.CanvasSize.Y > 0 ? _layerManager.CanvasSize.Y : 2048;
                        int w = stagedImg.GetWidth() > 0 ? stagedImg.GetWidth() : ((matEntry != null && matEntry.Width > 0) ? matEntry.Width : defaultW);
                        int h = stagedImg.GetHeight() > 0 ? stagedImg.GetHeight() : ((matEntry != null && matEntry.Height > 0) ? matEntry.Height : defaultH);

                        List<WorkspaceLayerEntry> savedLayers = null;
                        int savedActiveIdx = 0;
                        if (ch == MaterialTextureChannel.Color)
                        {
                            savedLayers = matEntry?.Layers;
                            savedActiveIdx = matEntry?.ActiveLayerIndex ?? 0;
                        }
                        else if (matEntry?.ChannelLayers != null &&
                                 matEntry.ChannelLayers.TryGetValue(ch.ToString(), out var chLayers))
                        {
                            savedLayers = chLayers;
                            if (matEntry.ChannelActiveLayerIndices != null &&
                                matEntry.ChannelActiveLayerIndices.TryGetValue(ch.ToString(), out int chIdx))
                            {
                                savedActiveIdx = chIdx;
                            }
                        }

                        var restoredLayers = new List<SkinLayer>();
                        Vector2I resVec = new Vector2I(w, h);
                        if (savedLayers != null && savedLayers.Count > 0)
                        {
                            for (int lIdx = 0; lIdx < savedLayers.Count; lIdx++)
                            {
                                var le = savedLayers[lIdx];
                                string layerKey = $"{vtexPath}__layer_{lIdx}";
                                var lImg = session.GetStagedTexture(layerKey) ?? stagedImg;

                                var sl = new SkinLayer();
                                sl.Initialize(le.Name ?? $"Paint Layer {lIdx + 1}", resVec, le.Locked, null, null, null);
                                sl.SetOpacity(le.Opacity);
                                sl.SetVisibility(le.Visible);
                                sl.SetBlendMode((LayerBlendMode)le.BlendMode);
                                sl.IsLocked = le.Locked;
                                sl.GpuData = ProjectFileManager.ImageToLayerGpuData(lImg, w, h);
                                sl.IsCpuSynced = true;
                                restoredLayers.Add(sl);
                            }
                        }
                        else
                        {
                            var restoredLayer = new SkinLayer();
                            restoredLayer.Initialize("Paint Layer 1", resVec, false, null, null, null);
                            restoredLayer.GpuData = ProjectFileManager.ImageToLayerGpuData(stagedImg, w, h);
                            restoredLayer.IsCpuSynced = true;
                            restoredLayers.Add(restoredLayer);
                        }

                        Image editedBaseImg = null;
                        bool restoredHasBaseEdits = false;
                        bool restoredHasAlphaEdits = false;
                        bool restoredEnableAlphaTrans = false;

                        if (ch == MaterialTextureChannel.Color)
                        {
                            // 1. Explicit edited base texture saved by newer .dpp projects
                            if (matEntry != null && (matEntry.HasBaseTextureEdits || matEntry.HasBaseAlphaEdits || !string.IsNullOrEmpty(matEntry.BaseTexturePngRelPath)))
                            {
                                string baseKey = $"{vtexPath}__base";
                                editedBaseImg = session.GetStagedTexture(baseKey);
                                if ((editedBaseImg == null || editedBaseImg.IsEmpty()) && !string.IsNullOrEmpty(matEntry.BaseTexturePngRelPath))
                                {
                                    string fullBasePath = Path.Combine(session.SessionDir, matEntry.BaseTexturePngRelPath);
                                    if (File.Exists(fullBasePath))
                                    {
                                        editedBaseImg = Image.LoadFromFile(fullBasePath);
                                    }
                                }
                                if (editedBaseImg != null && !editedBaseImg.IsEmpty())
                                {
                                    // Self-heal projects re-saved on older builds where a corrupted overlay-only
                                    // transparent-black (0,0,0,0) composite was promoted into __base.png with
                                    // has_base_alpha_edits=false & enable_alpha_transparency=false.
                                    if (!matEntry.HasBaseAlphaEdits && !matEntry.EnableAlphaTransparency &&
                                        IsCorruptedOverlayOnlyBaseImage(editedBaseImg))
                                    {
                                        GD.PushWarning($"[PaintTabUI] Ignored corrupted overlay-only __base.png for '{targetSubmesh.DisplayName}' — recovering authentic base texture + paint layers.");
                                        editedBaseImg = null;
                                        restoredHasBaseEdits = false;
                                    }
                                    else
                                    {
                                        restoredHasBaseEdits = true;
                                        restoredHasAlphaEdits = matEntry.HasBaseAlphaEdits;
                                        restoredEnableAlphaTrans = matEntry.EnableAlphaTransparency;
                                    }
                                }
                            }

                            // 2. Backwards-compatible recovery for legacy .dpp projects (where imported PNG retextures
                            //    were baked into textures/<vtex>.png while __layer_0.png remained blank or sparse)
                            if (editedBaseImg == null && savedLayers != null && savedLayers.Count > 0 && stagedImg != null && !stagedImg.IsEmpty())
                            {
                                bool allLayersBlank = restoredLayers.All(l => l.IsBlank());
                                bool baseDiffersFromVanilla = false;
                                if (!allLayersBlank)
                                {
                                    var vanillaTex = targetSubmesh.Channels?.GetChannel(MaterialTextureChannel.Color)?.OriginalTexture
                                                  ?? targetSubmesh.Channels?.GetChannel(MaterialTextureChannel.Color)?.Texture;
                                    var vanillaImg = vanillaTex?.GetImage();
                                    baseDiffersFromVanilla = DoesStagedBaseDifferFromVanilla(stagedImg, vanillaImg, restoredLayers, w, h);
                                }

                                if (allLayersBlank || baseDiffersFromVanilla)
                                {
                                    editedBaseImg = (Image)stagedImg.Duplicate();
                                    restoredHasBaseEdits = true;
                                    GD.Print($"[PaintTabUI] Recovered imported base retexture for '{targetSubmesh.DisplayName}' from staged composite PNG (allLayersBlank={allLayersBlank}, baseDiffers={baseDiffersFromVanilla}).");
                                }
                            }

                            if (editedBaseImg != null && !editedBaseImg.IsEmpty())
                            {
                                var editedTex = ImageTexture.CreateFromImage(editedBaseImg);
                                foreach (var sub in _meshHierarchy.Submeshes)
                                {
                                    if (sub.Mesh != null && SkinLayerManager.AreMaterialKeysEquivalent(_layerManager.GetMaterialKey(sub.Mesh, sub.SurfaceIndex), baseMatKey))
                                    {
                                        if (sub.Channels != null)
                                        {
                                            var cEntry = sub.Channels.GetChannel(MaterialTextureChannel.Color);
                                            if (cEntry == null)
                                            {
                                                cEntry = new ChannelMapEntry { Channel = MaterialTextureChannel.Color, IsPresent = true, IsEnabled = true };
                                                sub.Channels.SetChannel(MaterialTextureChannel.Color, cEntry);
                                            }
                                            cEntry.Texture = editedTex;
                                            cEntry.OriginalTexture = editedTex;
                                            cEntry.SourceImage = editedBaseImg;
                                            cEntry.IsPresent = true;
                                            cEntry.IsDefaultFallback = false;
                                            cEntry.IsDirty = true;
                                        }
                                    }
                                }
                            }
                        }

                        bool isActiveTarget = string.Equals(_layerManager.ActiveMaterialKey, chCtxKey, StringComparison.OrdinalIgnoreCase);
                        int activeIdx = savedActiveIdx == SkinLayerManager.BaseTextureLayerIndex
                            ? SkinLayerManager.BaseTextureLayerIndex
                            : Math.Clamp(savedActiveIdx, 0, Math.Max(0, restoredLayers.Count - 1));
                        _layerManager.RestoreMaterialContext(
                            chCtxKey,
                            new Vector2I(w, h),
                            restoredLayers,
                            activeIdx,
                            isActiveTarget,
                            editedBaseImage: editedBaseImg,
                            hasBaseTextureEdits: restoredHasBaseEdits,
                            hasBaseAlphaEdits: restoredHasAlphaEdits,
                            enableAlphaTransparency: restoredEnableAlphaTrans);
                        _flushedMaterialKeys.Add(chCtxKey);

                        if (ch == MaterialTextureChannel.Color &&
                            matEntry != null &&
                            !string.IsNullOrEmpty(matEntry.AlphaModeOverride) &&
                            Enum.TryParse<MaterialAlphaMode>(matEntry.AlphaModeOverride, true, out var parsedAlphaMode) &&
                            parsedAlphaMode != MaterialAlphaMode.Auto)
                        {
                            _layerManager.SetAlphaModeOverride(parsedAlphaMode, chCtxKey);
                        }

                        anyRestored = true;
                    }
                }
            }

            if (anyRestored)
            {
                var syncedMatKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var sub in _meshHierarchy.Submeshes)
                {
                    if (sub.Mesh != null)
                    {
                        string mk = _layerManager.GetMaterialKey(sub.Mesh, sub.SurfaceIndex);
                        if (!string.IsNullOrEmpty(mk) && syncedMatKeys.Add(mk))
                        {
                            try
                            {
                                _layerManager.SyncChannelsToTargetMaterials(mk);
                            }
                            catch (Exception syncEx)
                            {
                                GD.PrintErr($"[PaintTabUI] Non-fatal channel sync skipped for '{mk}': {syncEx.Message}");
                            }
                        }
                    }
                }
                _layerManager.ApplyOverlayParametersToMeshes();
                _meshHierarchy.ReconcileDirtyStates(_layerManager);
                RefreshSubmeshListUI();
                UpdateSubmeshRowHighlights();
                RefreshLayersListUI();
                var uvCanvas = GetTree()?.Root?.FindChild("UVCanvas2D", true, false) as UVCanvas2DUI
                            ?? GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
                uvCanvas?.QueueCanvasRedraw();
                GD.Print($"[PaintTabUI] Restored staged textures and layers for '{heroId}' from workspace session.");
            }
            RestoreMaterialParamOverridesFromWorkspace(heroId);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PaintTabUI] Error restoring staged textures: {ex.Message}");
        }
    }

    private static bool IsCorruptedOverlayOnlyBaseImage(Image img)
    {
        if (img == null || img.IsEmpty()) return false;
        try
        {
            using var copy = (Image)img.Duplicate();
            if (copy.IsCompressed()) copy.Decompress();
            if (copy.HasMipmaps()) copy.ClearMipmaps();
            if (copy.GetFormat() != Image.Format.Rgba8) copy.Convert(Image.Format.Rgba8);

            int w = copy.GetWidth(), h = copy.GetHeight();
            if (w <= 0 || h <= 0) return false;

            const int grid = 48;
            int total = 0, zeroBlack = 0;
            for (int gy = 0; gy < grid; gy++)
            {
                int y = Math.Clamp((int)(((gy + 0.5f) / grid) * h), 0, h - 1);
                for (int gx = 0; gx < grid; gx++)
                {
                    int x = Math.Clamp((int)(((gx + 0.5f) / grid) * w), 0, w - 1);
                    Color c = copy.GetPixel(x, y);
                    total++;
                    if (c.A <= 0.02f && c.R <= 0.02f && c.G <= 0.02f && c.B <= 0.02f)
                        zeroBlack++;
                }
            }
            return total > 0 && zeroBlack >= total * 0.45f;
        }
        catch
        {
            return false;
        }
    }

    private static bool DoesStagedBaseDifferFromVanilla(Image stagedImg, Image vanillaImg, List<SkinLayer> layers, int w, int h)
    {
        if (stagedImg == null || stagedImg.IsEmpty() || vanillaImg == null || vanillaImg.IsEmpty()) return false;
        try
        {
            using var sCopy = (Image)stagedImg.Duplicate();
            if (sCopy.IsCompressed()) sCopy.Decompress();
            if (sCopy.HasMipmaps()) sCopy.ClearMipmaps();
            if (sCopy.GetFormat() != Image.Format.Rgba8) sCopy.Convert(Image.Format.Rgba8);

            using var vCopy = (Image)vanillaImg.Duplicate();
            if (vCopy.IsCompressed()) vCopy.Decompress();
            if (vCopy.HasMipmaps()) vCopy.ClearMipmaps();
            if (vCopy.GetFormat() != Image.Format.Rgba8) vCopy.Convert(Image.Format.Rgba8);

            int sw = sCopy.GetWidth(), sh = sCopy.GetHeight();
            int vw = vCopy.GetWidth(), vh = vCopy.GetHeight();
            if (sw <= 0 || sh <= 0 || vw <= 0 || vh <= 0) return false;

            const int grid = 48;
            int transparentChecked = 0;
            int differing = 0;
            int emptyZeroBlack = 0;

            for (int gy = 0; gy < grid; gy++)
            {
                float fy = (gy + 0.5f) / grid;
                int ly = Math.Clamp((int)(fy * h), 0, Math.Max(0, h - 1));
                int sy = Math.Clamp((int)(fy * sh), 0, sh - 1);
                int vy = Math.Clamp((int)(fy * vh), 0, vh - 1);

                for (int gx = 0; gx < grid; gx++)
                {
                    float fx = (gx + 0.5f) / grid;
                    int lx = Math.Clamp((int)(fx * w), 0, Math.Max(0, w - 1));

                    bool paintedByLayer = false;
                    if (layers != null && w > 0 && h > 0)
                    {
                        int byteOff = (ly * w + lx) * 8 + 6;
                        foreach (var l in layers)
                        {
                            if (l == null || !l.IsVisible || l.GpuData == null || byteOff + 1 >= l.GpuData.Length) continue;
                            Half aHalf = BitConverter.ToHalf(l.GpuData, byteOff);
                            if ((float)aHalf > 0.02f)
                            {
                                paintedByLayer = true;
                                break;
                            }
                        }
                    }
                    if (paintedByLayer) continue;

                    transparentChecked++;
                    int sx = Math.Clamp((int)(fx * sw), 0, sw - 1);
                    int vx = Math.Clamp((int)(fx * vw), 0, vw - 1);
                    Color sc = sCopy.GetPixel(sx, sy);
                    if (sc.A <= 0.02f && sc.R <= 0.02f && sc.G <= 0.02f && sc.B <= 0.02f)
                    {
                        emptyZeroBlack++;
                        continue;
                    }
                    Color vc = vCopy.GetPixel(vx, vy);
                    float diff = MathF.Abs(sc.R - vc.R) + MathF.Abs(sc.G - vc.G) + MathF.Abs(sc.B - vc.B);
                    if (diff > 0.15f) differing++;
                }
            }

            // Self-heal projects previously saved with an overlay-only (missing base texture) staged composite:
            // if the majority of unpainted pixels are transparent-black (0,0,0,0), do NOT adopt it as a custom base!
            if (transparentChecked >= 8 && emptyZeroBlack >= transparentChecked * 0.50f)
                return false;

            return transparentChecked >= 32 && differing > transparentChecked * 0.05f;
        }
        catch
        {
            return false;
        }
    }

    private void ResetSubmeshAllChannelContexts(SubmeshNodeInfo sub)
    {
        if (sub == null) return;
        string matKey = (_layerManager != null && sub.Mesh != null) ? _layerManager.GetMaterialKey(sub.Mesh, sub.SurfaceIndex) : "";
        foreach (var ch in s_workspaceChannels)
        {
            if (!string.IsNullOrEmpty(sub.OriginalVmatPath))
                _layerManager?.ResetMaterialContext(SkinLayerManager.GetChannelContextKey(sub.OriginalVmatPath, ch));
            if (!string.IsNullOrEmpty(matKey))
                _layerManager?.ResetMaterialContext(SkinLayerManager.GetChannelContextKey(matKey, ch));

            sub.Channels?.ResetChannelToOriginal(ch);
            var chEntry = sub.Channels?.GetChannel(ch);
            if (chEntry != null) chEntry.IsDirty = false;
        }
        if (!string.IsNullOrEmpty(sub.OriginalColorVtexCPath))
        {
            _layerManager?.ResetMaterialContext(sub.OriginalColorVtexCPath);
        }
    }

    private void OnWorkspaceAssetDiscarded(string heroId, string assetOrMatPath)
    {
        if (!GodotObject.IsInstanceValid(this)) return;

        _lastRegisteredDirtyMatKey = null;
        _layerManager?.ResetMaterialContext(assetOrMatPath);
        foreach (var ch in s_workspaceChannels)
        {
            string chKey = SkinLayerManager.GetChannelContextKey(assetOrMatPath, ch);
            _flushedMaterialKeys.Remove(chKey);
            _layerManager?.ResetMaterialContext(chKey);
        }

        string cleanTarget = StripWorkspaceChannelTag(assetOrMatPath, out _);
        bool matchesOwner = false;
        var vpkLoader = GetTree()?.Root?.FindChild("VpkLoaderTest", true, false) as VpkLoaderTest;
        if (string.Equals(vpkLoader?.LastLoadedVmdlPath, assetOrMatPath, StringComparison.OrdinalIgnoreCase))
        {
            matchesOwner = true;
            _flushedMaterialKeys.Clear();
        }

        if (_meshHierarchy != null)
        {
            var syncedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sub in _meshHierarchy.Submeshes)
            {
                bool subMatches = matchesOwner ||
                    string.Equals(sub.OriginalVmatPath, cleanTarget, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sub.OriginalColorVtexCPath, cleanTarget, StringComparison.OrdinalIgnoreCase);

                if (!subMatches && sub.Channels != null)
                {
                    foreach (var ch in s_workspaceChannels)
                    {
                        if (string.Equals(StripWorkspaceChannelTag(ResolveWorkspaceChannelVtexPath(sub, ch), out _), cleanTarget, StringComparison.OrdinalIgnoreCase))
                        {
                            subMatches = true;
                            break;
                        }
                    }
                }

                if (subMatches)
                {
                    ResetSubmeshAllChannelContexts(sub);
                    sub.IsDirty = false;
                    if (sub.Mesh != null && _layerManager != null)
                    {
                        string mk = _layerManager.GetMaterialKey(sub.Mesh, sub.SurfaceIndex);
                        foreach (var ch in s_workspaceChannels)
                        {
                            _flushedMaterialKeys.Remove(SkinLayerManager.GetChannelContextKey(mk, ch));
                        }
                        if (!string.IsNullOrEmpty(mk) && syncedKeys.Add(mk))
                        {
                            _layerManager.SyncChannelsToTargetMaterials(mk);
                        }
                    }
                }
            }
            _meshHierarchy.ReconcileDirtyStates(_layerManager);
        }

        var pStage = GetOrCreateParticleStage();
        if (pStage != null && pStage.HasActiveParticle)
        {
            pStage.RestoreAllVanillaOverrides();
        }

        RefreshSubmeshListUI();
        UpdateSubmeshRowHighlights();
        RefreshLayersListUI();
    }

    private void OnWorkspaceCleared()
    {
        _lastRegisteredDirtyMatKey = null;
        _flushedMaterialKeys.Clear();
        if (_meshHierarchy != null)
        {
            var syncedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sub in _meshHierarchy.Submeshes)
            {
                ResetSubmeshAllChannelContexts(sub);
                sub.IsDirty = false;
                if (sub.Mesh != null && _layerManager != null)
                {
                    string mk = _layerManager.GetMaterialKey(sub.Mesh, sub.SurfaceIndex);
                    if (!string.IsNullOrEmpty(mk) && syncedKeys.Add(mk))
                    {
                        _layerManager.SyncChannelsToTargetMaterials(mk);
                    }
                }
            }
        }

        var pStage = GetOrCreateParticleStage();
        if (pStage != null && pStage.HasActiveParticle)
        {
            pStage.RestoreAllVanillaOverrides();
        }

        RefreshSubmeshListUI();
        UpdateSubmeshRowHighlights();
        RefreshLayersListUI();
    }

    private void ReconcileWorkspaceAfterDeleteAcrossAllMaterials()
    {
        if (_layerManager == null || _meshHierarchy == null) return;

        string heroId = !string.IsNullOrEmpty(_currentHeroId)
            ? _currentHeroId
            : _currentHero?.Name.ToString().Replace("Hero_", "").ToLowerInvariant() ?? "";
        string ownerPath = !string.IsNullOrEmpty(_currentHeroVmdlPath)
            ? _currentHeroVmdlPath
            : $"models/heroes_staging/{heroId}/{heroId}.vmdl_c";

        _meshHierarchy.ReconcileDirtyStates(_layerManager);

        var removedMaterials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var syncedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sm in _meshHierarchy.Submeshes)
        {
            string smKey = sm.Mesh != null ? _layerManager.GetMaterialKey(sm.Mesh, sm.SurfaceIndex) : "";
            foreach (var ch in s_workspaceChannels)
            {
                if (!string.IsNullOrEmpty(smKey))
                    _flushedMaterialKeys.Remove(SkinLayerManager.GetChannelContextKey(smKey, ch));
            }

            bool anyChannelDirty = false;
            foreach (var ch in s_workspaceChannels)
            {
                if (_layerManager.HasChannelEdits(sm, ch))
                {
                    anyChannelDirty = true;
                    break;
                }
            }

            if (!anyChannelDirty)
            {
                sm.IsDirty = false;
                foreach (var ch in s_workspaceChannels)
                {
                    var chEntry = sm.Channels?.GetChannel(ch);
                    if (chEntry != null) chEntry.IsDirty = false;
                }
                if (!string.IsNullOrEmpty(smKey) && syncedKeys.Add(smKey))
                {
                    _layerManager.SyncChannelsToTargetMaterials(smKey);
                }
                if (!string.IsNullOrEmpty(sm.OriginalVmatPath) && removedMaterials.Add(sm.OriginalVmatPath))
                {
                    ModWorkspaceSession.Instance.RemoveMaterial(heroId, ownerPath, sm.OriginalVmatPath);
                }
            }
        }

        _lastRegisteredDirtyMatKey = null;
        UpdateSubmeshRowHighlights();
        RefreshLayersListUI();
    }

    private void CheckAndUnregisterIfMaterialClean(string matKey)
    {
        if (string.IsNullOrEmpty(matKey) || _layerManager == null) return;

        bool anyNonBlank = false;
        foreach (var l in _layerManager.Layers)
        {
            if (l != null && !l.IsBlank()) { anyNonBlank = true; break; }
        }

        if (!anyNonBlank && !_layerManager.HasEditedBaseTextureForMaterial(matKey) && !_layerManager.HasEditedAlphaForMaterial(matKey))
        {
            string baseMatKey = SkinLayerManager.StripChannelSuffix(matKey);
            StripWorkspaceChannelTag(matKey, out var parsedCh);
            MaterialTextureChannel ch = parsedCh ?? _layerManager.ActiveTextureChannel;

            if (string.Equals(_layerManager.ActiveMaterialKey, matKey, StringComparison.OrdinalIgnoreCase))
            {
                _layerManager.SetActiveContextHasPaintStrokes(false);
            }
            _lastRegisteredDirtyMatKey = null;
            _flushedMaterialKeys.Remove(matKey);

            string heroId = !string.IsNullOrEmpty(_currentHeroId)
                ? _currentHeroId
                : _currentHero?.Name.ToString().Replace("Hero_", "").ToLowerInvariant() ?? "";
            string ownerPath = !string.IsNullOrEmpty(_currentHeroVmdlPath)
                ? _currentHeroVmdlPath
                : $"models/heroes_staging/{heroId}/{heroId}.vmdl_c";

            if (_meshHierarchy != null)
            {
                var removedMats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var sm in _meshHierarchy.Submeshes)
                {
                    string smKey = _layerManager.GetMaterialKey(sm.Mesh, sm.SurfaceIndex);
                    if (string.Equals(smKey, baseMatKey, StringComparison.OrdinalIgnoreCase))
                    {
                        var chEntry = sm.Channels?.GetChannel(ch);
                        if (chEntry != null) chEntry.IsDirty = false;

                        bool anyChannelDirty = false;
                        foreach (var candidateCh in s_workspaceChannels)
                        {
                            if (_layerManager.HasChannelEdits(sm, candidateCh))
                            {
                                anyChannelDirty = true;
                                break;
                            }
                        }

                        if (!anyChannelDirty)
                        {
                            sm.IsDirty = false;
                            if (!string.IsNullOrEmpty(sm.OriginalVmatPath) && removedMats.Add(sm.OriginalVmatPath))
                            {
                                ModWorkspaceSession.Instance.RemoveMaterial(heroId, ownerPath, sm.OriginalVmatPath);
                            }
                        }
                    }
                }
                _meshHierarchy.ClearMaterialDirty(baseMatKey, _layerManager);
                _meshHierarchy.ReconcileDirtyStates(_layerManager);
                _layerManager.SyncChannelsToTargetMaterials(baseMatKey);
            }
            UpdateSubmeshRowHighlights();
        }
    }

    private void PopulateTargetDropdown()
    {
        if (_optTargetMesh == null || _meshHierarchy == null) return;
        _optTargetMesh.Clear();

        var submeshes = _meshHierarchy.Submeshes;
        for (int i = 0; i < submeshes.Count; i++)
        {
            _optTargetMesh.AddItem(submeshes[i].DisplayName, i);
        }

        if (submeshes.Count > 0 && _optTargetMesh.ItemCount > 0)
        {
            int defaultIdx = 0;
            for (int i = 0; i < submeshes.Count; i++)
            {
                string rLower = submeshes[i].RawName.ToLowerInvariant();
                if (rLower.Contains("body") || rLower.Contains("head"))
                {
                    defaultIdx = i;
                    break;
                }
            }
            if (defaultIdx >= 0 && defaultIdx < _optTargetMesh.ItemCount)
            {
                _optTargetMesh.Select(defaultIdx);
            }
            _meshHierarchy.SelectTarget(submeshes[defaultIdx], submeshes[defaultIdx].SurfaceIndex);
        }
    }

    public void ClearHero() => ClearHeroInternal(preserveMeshHierarchy: false);

    public void InvalidateHeroCache() => ClearHeroInternal(preserveMeshHierarchy: true);

    private void ClearHeroInternal(bool preserveMeshHierarchy)
    {
        FlushActiveChangesToWorkspace(true);
        if (!preserveMeshHierarchy && _currentHero != null && GodotObject.IsInstanceValid(_currentHero))
        {
            foreach (Node n in _currentHero.FindChildren("*", "MeshInstance3D", recursive: true, owned: false))
            {
                if (n is MeshInstance3D mi && GodotObject.IsInstanceValid(mi))
                {
                    mi.MaterialOverlay = null;
                }
            }
        }
        _currentHero = null;
        _hasCachedPose = false;
        _cachedBonePoses.Clear();
        _cachedAnimationName = null;
        _cachedAnimationPlaying = false;
        _hasCachedPaintVisibility = false;
        _cachedPaintSubmeshVisibility = null;
        _cachedPaintPreSoloVisibility = null;
        _cachedPaintSoloedSubmesh = null;
        _materialGroupRows.Clear();
        _submeshRows.Clear();
        _vanillaVmatDefaultsCache.Clear();
        _flushedMaterialKeys.Clear();
        _lastRegisteredDirtyMatKey = null;
        if (_submeshListContainer != null)
        {
            foreach (Node child in _submeshListContainer.GetChildren())
            {
                child.QueueFree();
            }
        }

        if (_lblHeroName != null) _lblHeroName.Text = "HERO: NONE";
        if (_lblActiveMesh != null) _lblActiveMesh.Text = "Target: None";
        if (_optTargetMesh != null) _optTargetMesh.Clear();

        _painter?.ResetSession();
        _painter?.SetTargetMesh(null);
        _layerManager?.ClearHistory();
        _layerManager?.CleanupHeroAtlas();
        if (!preserveMeshHierarchy)
        {
            _meshHierarchy?.ScanHero(null);
        }
        _decalStamper?.HidePreview();

        UpdateControlsState(false);
        _brushPalette?.UpdateUndoRedoState(false, false);
    }

    private void OnTargetMeshChanged(MeshInstance3D mesh, int surfaceIndex)
    {
        if (mesh == null)
        {
            if (_lblActiveMesh != null) _lblActiveMesh.Text = "Target: None";
            _painter?.SetTargetMesh(null);
            UpdateSubmeshRowHighlights();
            return;
        }

        string displayName = _meshHierarchy?.ActiveTarget?.DisplayName ?? mesh.Name.ToString();
        if (_lblActiveMesh != null) _lblActiveMesh.Text = $"Target: {displayName}";

        // Synchronize dropdown selection if not matching
        if (_optTargetMesh != null && _meshHierarchy != null && _optTargetMesh.ItemCount > 0)
        {
            var submeshes = _meshHierarchy.Submeshes;
            for (int i = 0; i < submeshes.Count; i++)
            {
                if (submeshes[i].Mesh == mesh && submeshes[i].SurfaceIndex == surfaceIndex)
                {
                    if (i >= 0 && i < _optTargetMesh.ItemCount && _optTargetMesh.Selected != i)
                    {
                        _optTargetMesh.Select(i);
                    }
                    break;
                }
            }
        }

        UpdateSubmeshRowHighlights();
        _painter?.SetTargetMesh(mesh, surfaceIndex);
        UpdateCanvasResolutionLabel();
        NotifyUvCanvasChannelBar();
        RefreshMaterialParamsForTarget(mesh, surfaceIndex);
    }

    private void NotifyUvCanvasChannelBar()
    {
        var uvCanvas = GetTree()?.Root?.FindChild("UVCanvas2D", true, false) as UVCanvas2DUI
                    ?? GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
        uvCanvas?.RefreshChannelBarFromLayerManager();
    }

    public void UpdateSubmeshRowHighlights()
    {
        if (_meshHierarchy == null) return;
        var active = _meshHierarchy.ActiveTarget;
        var stage = GetOrCreateParticleStage();
        bool hasParticleActive = stage != null && stage.HasActiveParticle;
        bool isPaintingParticle = hasParticleActive && !string.IsNullOrEmpty(_activeParticleVtexPath);

        if (isPaintingParticle && _lblActiveMesh != null)
        {
            _lblActiveMesh.Text = $"Target: Particle ({System.IO.Path.GetFileName(_activeParticleVtexPath)})";
        }
        else if (hasParticleActive && _lblActiveMesh != null)
        {
            _lblActiveMesh.Text = "Target: Active VFX";
        }

        foreach (var groupRow in _materialGroupRows)
        {
            bool isGroupActive = false;
            if (!hasParticleActive && !isPaintingParticle && groupRow.Group != null && active != null)
            {
                isGroupActive = groupRow.Group.Submeshes.Contains(active);
            }

            if (groupRow.PaintBtn != null && GodotObject.IsInstanceValid(groupRow.PaintBtn))
            {
                if (isGroupActive)
                {
                    var gold = new Color(1.0f, 0.85f, 0.4f, 1.0f);
                    groupRow.PaintBtn.Modulate = gold;
                    groupRow.PaintBtn.Text = "Painting";
                    groupRow.PaintBtn.Disabled = true;
                    groupRow.PaintBtn.AddThemeColorOverride("font_disabled_color", gold);
                }
                else
                {
                    groupRow.PaintBtn.Modulate = Colors.White;
                    groupRow.PaintBtn.Text = "Paint";
                    groupRow.PaintBtn.Disabled = false;
                }
            }

            foreach (var row in groupRow.SubmeshRows)
            {
                if (row.SelectBtn != null && GodotObject.IsInstanceValid(row.SelectBtn))
                {
                    bool isRowActive = !hasParticleActive && !isPaintingParticle && row.Submesh == active;
                    var gold = new Color(1.0f, 0.85f, 0.4f, 1.0f);
                    row.SelectBtn.Modulate = isRowActive ? gold : Colors.White;
                    row.SelectBtn.Disabled = isRowActive;
                    if (isRowActive)
                    {
                        row.SelectBtn.AddThemeColorOverride("font_disabled_color", gold);
                    }
                }
            }
        }
    }

    public void RefreshSubmeshListUI()
    {
        if (_submeshListContainer == null || _meshHierarchy == null) return;

        if (_layerManager != null && _layerManager.AtlasManager != null)
        {
            _layerManager.ClearRegisteredSubmeshes();
            foreach (var submesh in _meshHierarchy.Submeshes)
            {
                if (submesh.Mesh != null)
                {
                    _layerManager.RegisterSubmesh(submesh.Mesh);
                }
            }
            _layerManager.ApplyOverlayParametersToMeshes();
            if (!_layerManager.HasPopulatedBaseAtlasBuffer)
            {
                _layerManager.RebuildBaseAtlasBuffer();
            }
        }

        var groups = _meshHierarchy.MaterialGroups;
        if (groups.Count == 0 && _meshHierarchy.Submeshes.Count > 0)
        {
            _meshHierarchy.RebuildMaterialGroups();
            groups = _meshHierarchy.MaterialGroups;
        }

        var stage = GetOrCreateParticleStage();
        bool hasParticle = stage != null && stage.HasActiveParticle;

        // Check if existing rows can be updated in-place (must not be transitioning to/from particle mode)
        bool canUpdateInPlace = (_materialGroupRows.Count == groups.Count) && !hasParticle && !_wasShowingParticle;
        _wasShowingParticle = hasParticle;
        if (canUpdateInPlace)
        {
            for (int g = 0; g < groups.Count; g++)
            {
                var gRow = _materialGroupRows[g];
                var grp = groups[g];
                if (gRow.Group != grp || gRow.SubmeshRows.Count != grp.Submeshes.Count ||
                    !GodotObject.IsInstanceValid(gRow.GroupContainer) ||
                    !GodotObject.IsInstanceValid(gRow.ChildrenContainer))
                {
                    canUpdateInPlace = false;
                    break;
                }
                for (int s = 0; s < grp.Submeshes.Count; s++)
                {
                    if (gRow.SubmeshRows[s].Submesh != grp.Submeshes[s] ||
                        !GodotObject.IsInstanceValid(gRow.SubmeshRows[s].RowContainer))
                    {
                        canUpdateInPlace = false;
                        break;
                    }
                }
                if (!canUpdateInPlace) break;
            }
        }

        if (canUpdateInPlace)
        {
            for (int g = 0; g < groups.Count; g++)
            {
                var gRow = _materialGroupRows[g];
                var grp = groups[g];
                gRow.ToggleBtn.Text = grp.IsExpanded ? "▼" : "▶";
                gRow.ChildrenContainer.Visible = grp.IsExpanded;

                for (int s = 0; s < grp.Submeshes.Count; s++)
                {
                    var sRow = gRow.SubmeshRows[s];
                    var sub = grp.Submeshes[s];
                    bool isVis = sub.Mesh != null && GodotObject.IsInstanceValid(sub.Mesh) && sub.Mesh.Visible;
                    sRow.VisCheck.SetPressedNoSignal(isVis);
                    sRow.SoloBtn.SetPressedNoSignal(sub.IsSoloed);
                    sRow.SoloBtn.Text = sub.IsSoloed ? "[Solo]" : "Solo";
                }
            }
            if (_btnHideAccMeshes != null) _btnHideAccMeshes.Visible = !hasParticle;
            UpdateSubmeshRowHighlights();
            UpdateParticleTexturesGroup();
            return;
        }

        // Full rebuild needed
        _particleTexturesGroupContainer = null;
        foreach (Node child in _submeshListContainer.GetChildren())
        {
            child.QueueFree();
        }
        _materialGroupRows.Clear();
        _submeshRows.Clear();

        EnsureGroupHeaderStyle();

        if (_btnHideAccMeshes != null) _btnHideAccMeshes.Visible = !hasParticle;

        var colusFont = PlaygroundThemeHelper.GetFontColus();

        if (!hasParticle)
        {
            foreach (var group in groups)
            {
                var groupContainer = new VBoxContainer
                {
                    SizeFlagsHorizontal = SizeFlags.ExpandFill
                };
                groupContainer.AddThemeConstantOverride("separation", 2);

                var headerPanel = new PanelContainer
                {
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    ThemeTypeVariation = "InspectorSectionPanel"
                };

                var headerVBox = new VBoxContainer
                {
                    SizeFlagsHorizontal = SizeFlags.ExpandFill
                };
                headerVBox.AddThemeConstantOverride("separation", 3);

                var headerRow = new HBoxContainer
                {
                    SizeFlagsHorizontal = SizeFlags.ExpandFill
                };
                headerRow.AddThemeConstantOverride("separation", 6);

                var toggleBtn = new Button
                {
                    Text = group.IsExpanded ? "▼" : "▶",
                    Flat = true,
                    CustomMinimumSize = new Vector2(22, 24),
                    TooltipText = "Expand/Collapse material group",
                    SizeFlagsVertical = SizeFlags.ShrinkCenter,
                    ThemeTypeVariation = "ToolbarButton"
                };

                var titleLabel = new Label
                {
                    Text = group.DisplayName,
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    ClipText = true,
                    TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                    TooltipText = $"Material: {group.MaterialKey}\nSubmeshes: {string.Join(", ", group.Submeshes.Select(s => s.RawName))}",
                    ThemeTypeVariation = "SubheaderLabel"
                };

            var badgeLabel = new Label
            {
                Text = $"{group.Submeshes.Count} {(group.Submeshes.Count == 1 ? "mesh" : "meshes")}",
                ThemeTypeVariation = "MutedLabel",
                SizeFlagsVertical = SizeFlags.ShrinkCenter
            };
            badgeLabel.AddThemeFontSizeOverride("font_size", 11);

            var paintBtn = new Button
            {
                Text = "Paint",
                CustomMinimumSize = new Vector2(64, 26),
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                TooltipText = $"Paint material group '{group.DisplayName}' ({group.MaterialKey})",
                ThemeTypeVariation = "ToolbarButton"
            };

            var localGroup = group;
            paintBtn.Pressed += () =>
            {
                bool alreadyActiveGroup = string.IsNullOrEmpty(_activeParticleVtexPath) &&
                                          _meshHierarchy?.ActiveTarget != null &&
                                          localGroup.Submeshes.Contains(_meshHierarchy.ActiveTarget);
                if (alreadyActiveGroup) return;

                _activeParticleVtexPath = null;
                UpdateParticleTexturesGroup();
                SubmeshNodeInfo target = null;
                foreach (var s in localGroup.Submeshes)
                {
                    if (s.Mesh != null && GodotObject.IsInstanceValid(s.Mesh) && s.Mesh.Visible)
                    {
                        target = s;
                        break;
                    }
                }
                target ??= (localGroup.Submeshes.Count > 0 ? localGroup.Submeshes[0] : null);
                if (target != null)
                {
                    _meshHierarchy.SelectTarget(target, target.SurfaceIndex);
                    NotifyUvCanvasChannelBar();
                }
            };

            headerRow.AddChild(toggleBtn);
            headerRow.AddChild(titleLabel);
            headerRow.AddChild(paintBtn);
            headerVBox.AddChild(headerRow);

            // Row 2: Indented secondary metadata row (mesh count + mini channel badges C / N / R / AO / SH)
            var metaIndent = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            metaIndent.AddThemeConstantOverride("margin_left", 26);
            var metaRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            metaRow.AddThemeConstantOverride("separation", 6);
            metaRow.AddChild(badgeLabel);

            var chSet = group.Channels ?? (group.Submeshes.Count > 0 ? group.Submeshes[0].Channels : null);
            if (chSet != null)
            {
                var badgesContainer = new HBoxContainer();
                badgesContainer.AddThemeConstantOverride("separation", 4);
                foreach (var (ch, badge, isReal) in chSet.GetSummaryBadges())
                {
                    var bLbl = new Label
                    {
                        Text = badge,
                        TooltipText = $"{DeadlockPlayground.Materials.MaterialChannelSet.GetDisplayLabel(ch)}: {(isReal ? chSet.GetChannel(ch)?.SourcePath : "Default fallback")}",
                        Modulate = isReal
                            ? new Color(0.55f, 0.90f, 1.0f, 0.95f)
                            : new Color(0.55f, 0.58f, 0.65f, 0.45f)
                    };
                    bLbl.AddThemeFontSizeOverride("font_size", 10);
                    badgesContainer.AddChild(bLbl);
                }
                metaRow.AddChild(badgesContainer);
            }

            metaIndent.AddChild(metaRow);
            headerVBox.AddChild(metaIndent);
            headerPanel.AddChild(headerVBox);
            groupContainer.AddChild(headerPanel);

            var childrenContainer = new VBoxContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                Visible = group.IsExpanded
            };
            childrenContainer.AddThemeConstantOverride("separation", 2);

            var localChildren = childrenContainer;
            var localToggle = toggleBtn;
            toggleBtn.Pressed += () =>
            {
                localGroup.IsExpanded = !localGroup.IsExpanded;
                localChildren.Visible = localGroup.IsExpanded;
                localToggle.Text = localGroup.IsExpanded ? "▼" : "▶";
            };

            var groupSubmeshRows = new List<SubmeshRowUI>();

            for (int i = 0; i < group.Submeshes.Count; i++)
            {
                var submesh = group.Submeshes[i];
                bool isLast = (i == group.Submeshes.Count - 1);

                var row = new HBoxContainer
                {
                    SizeFlagsHorizontal = SizeFlags.ExpandFill
                };
                row.AddThemeConstantOverride("separation", 4);

                var branchLabel = new Label
                {
                    Text = isLast ? "  └─" : "  ├─",
                    ThemeTypeVariation = "MutedLabel",
                    SizeFlagsVertical = SizeFlags.ShrinkCenter
                };
                row.AddChild(branchLabel);

                bool isVis = submesh.Mesh != null && GodotObject.IsInstanceValid(submesh.Mesh) && submesh.Mesh.Visible;
                var visCheck = new CheckBox
                {
                    ButtonPressed = isVis,
                    TooltipText = "Toggle submesh visibility",
                    SizeFlagsVertical = SizeFlags.ShrinkCenter
                };
                var localSub = submesh;
                visCheck.Toggled += (vis) => _meshHierarchy.SetMeshVisibility(localSub, vis);
                row.AddChild(visCheck);

                var soloBtn = new Button
                {
                    Text = submesh.IsSoloed ? "[Solo]" : "Solo",
                    CustomMinimumSize = new Vector2(52, 26),
                    ToggleMode = true,
                    ButtonPressed = submesh.IsSoloed,
                    TooltipText = "Solo submesh (hide others)",
                    SizeFlagsVertical = SizeFlags.ShrinkCenter,
                    ThemeTypeVariation = "ToolbarButton"
                };
                soloBtn.Pressed += () => _meshHierarchy.ToggleSolo(localSub);
                row.AddChild(soloBtn);

                int charLen = submesh.DisplayName?.Length ?? 0;
                float minHeight = charLen > 40 ? 50f : (charLen > 22 ? 38f : 28f);

                var btnWrapper = new Control
                {
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    SizeFlagsVertical = SizeFlags.Fill,
                    CustomMinimumSize = new Vector2(0, minHeight),
                    ClipContents = true
                };

                var selectBtn = new Button
                {
                    Text = submesh.DisplayName,
                    Alignment = HorizontalAlignment.Left,
                    AutowrapMode = TextServer.AutowrapMode.WordSmart,
                    ClipText = true,
                    TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                    TooltipText = submesh.DisplayName,
                    ThemeTypeVariation = "ToolbarButton"
                };
                selectBtn.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                selectBtn.OffsetLeft = 0;
                selectBtn.OffsetTop = 0;
                selectBtn.OffsetRight = 0;
                selectBtn.OffsetBottom = 0;

                selectBtn.Pressed += () =>
                {
                    if (string.IsNullOrEmpty(_activeParticleVtexPath) && _meshHierarchy?.ActiveTarget == localSub) return;
                    _activeParticleVtexPath = null;
                    _meshHierarchy.SelectTarget(localSub, localSub.SurfaceIndex);
                };

                btnWrapper.AddChild(selectBtn);
                row.AddChild(btnWrapper);

                childrenContainer.AddChild(row);

                var rowUI = new SubmeshRowUI
                {
                    Submesh = submesh,
                    RowContainer = row,
                    VisCheck = visCheck,
                    SoloBtn = soloBtn,
                    SelectBtn = selectBtn
                };
                groupSubmeshRows.Add(rowUI);
                _submeshRows.Add(rowUI);
            }

            groupContainer.AddChild(childrenContainer);
            _submeshListContainer.AddChild(groupContainer);

            _materialGroupRows.Add(new MaterialGroupRowUI
            {
                Group = group,
                GroupContainer = groupContainer,
                HeaderPanel = headerPanel,
                HeaderVBox = headerVBox,
                HeaderRow = headerRow,
                MetaRow = metaRow,
                ToggleBtn = toggleBtn,
                TitleLabel = titleLabel,
                BadgeLabel = badgeLabel,
                PaintBtn = paintBtn,
                ChildrenContainer = childrenContainer,
                SubmeshRows = groupSubmeshRows
            });
        }
        }

        UpdateParticleTexturesGroup();
        UpdateSubmeshRowHighlights();
    }

    public void SetParticleStage(ParticleStage3D stage)
    {
        if (_particleStage != null)
        {
            _particleStage.ParticleLoaded -= OnParticleStageLoaded;
            _particleStage.ParticleUnloaded -= OnParticleStageUnloaded;
        }

        _particleStage = stage;
        if (_particleStage != null)
        {
            _particleStage.ParticleLoaded += OnParticleStageLoaded;
            _particleStage.ParticleUnloaded += OnParticleStageUnloaded;
        }

        RefreshSubmeshListUI();
        UpdateParticleTexturesGroup();
    }

    private ParticleStage3D GetOrCreateParticleStage()
    {
        if (_particleStage != null && GodotObject.IsInstanceValid(_particleStage)) return _particleStage;
        var worldViewport = GetTree()?.Root?.FindChild("WorldViewport", true, false) as SubViewport;
        var stage = worldViewport?.FindChild("ParticleStage3D", true, false) as ParticleStage3D;
        if (stage != null)
        {
            SetParticleStage(stage);
        }
        return stage;
    }

    private void OnParticleStageLoaded(string vpcfPath, string variantName, string abilityName)
    {
        _activeParticleVtexPath = null;
        var stage = GetOrCreateParticleStage();
        if (stage != null && stage.GetActiveTextures().Count > 0)
        {
            var firstPair = stage.GetActiveTextures().First();
            _activeParticleVtexPath = firstPair.Key;

            if (IsTabActive && IsVisibleInTree())
            {
                var uvCanvas = GetTree()?.Root?.FindChild("UVCanvas2D", true, false) as UVCanvas2DUI
                            ?? GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
                if (uvCanvas != null)
                {
                    uvCanvas.OpenParticleTexture(firstPair.Key, firstPair.Value, (updatedImage) =>
                    {
                        stage.UpdateParticleTexture(firstPair.Key, updatedImage);
                    });
                }
            }
        }
        if (_btnHideAccMeshes != null) _btnHideAccMeshes.Visible = false;
        RefreshSubmeshListUI();
        UpdateParticleTexturesGroup();
        UpdateSubmeshRowHighlights();
        UpdateCanvasResolutionLabel();
        if (_lblActiveMesh != null)
        {
            _lblActiveMesh.Text = $"Particle: {System.IO.Path.GetFileName(_activeParticleVtexPath ?? vpcfPath)}";
        }
    }

    private void OnParticleStageUnloaded()
    {
        _particleStage?.FlushOverridesToWorkspace();
        _activeParticleVtexPath = null;
        if (_btnHideAccMeshes != null) _btnHideAccMeshes.Visible = true;

        if (_currentHero != null && GodotObject.IsInstanceValid(_currentHero))
        {
            RestoreCharacterTabMeshVisibility(_currentHero);
        }
        _meshHierarchy?.SyncPreSoloFromVisibility();

        //Exit standalone particle texture mode and restore active character material in 2D Canvas & LayerManager
        var uvCanvas = GetTree()?.Root?.FindChild("UVCanvas2D", true, false) as UVCanvas2DUI
                    ?? GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
        uvCanvas?.CloseParticleTextureMode();

        var activeTarget = _meshHierarchy?.ActiveTarget ?? (_meshHierarchy?.Submeshes.Count > 0 ? _meshHierarchy.Submeshes[0] : null);
        if (activeTarget != null && activeTarget.Mesh != null)
        {
            _meshHierarchy.SelectTarget(activeTarget, activeTarget.SurfaceIndex);
            _layerManager?.SetPaintTargetMesh(activeTarget.Mesh);
            _painter?.SetTargetMesh(activeTarget.Mesh, activeTarget.SurfaceIndex);
        }

        UpdateParticleTexturesGroup();
        RefreshSubmeshListUI();
        UpdateSubmeshRowHighlights();
        RefreshLayersListUI();

        if (_lblActiveMesh != null)
        {
            string displayName = _meshHierarchy?.ActiveTarget?.DisplayName ?? "None";
            _lblActiveMesh.Text = $"Target: {displayName}";
        }
        UpdateCanvasResolutionLabel();
    }

    private static void ShowAllMeshesRecursive(Node node)
    {
        if (node == null) return;
        string nName = node.Name.ToString();
        if (nName == "SkeletonGizmoManager" || nName == "BoneLayerManager" || nName == "CharacterIKManager")
        {
            return;
        }
        if (node is MeshInstance3D mi && !mi.HasMeta("IsHiddenComposite") && HeroMeshHierarchy.IsAuthenticHeroMesh(mi))
        {
            bool userVis = mi.HasMeta("UserVisibility") ? mi.GetMeta("UserVisibility").AsBool() : true;
            mi.Visible = userVis;
        }
        foreach (Node child in node.GetChildren())
        {
            ShowAllMeshesRecursive(child);
        }
    }

    private static bool IsSharedParticleTexture(
        string vtexPath,
        string heroId = null,
        string abilityName = null,
        string activeVpcfPath = null,
        DeadlockHeroEntry heroEntry = null)
    {
        if (string.IsNullOrEmpty(vtexPath)) return true;
        string norm = vtexPath.Replace("\\", "/").ToLowerInvariant();

        // 1. Gather all hero aliases and identifying tokens for the current active hero
        var heroTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (heroEntry != null)
        {
            if (!string.IsNullOrWhiteSpace(heroEntry.InternalCodename)) heroTokens.Add(heroEntry.InternalCodename);
            if (!string.IsNullOrWhiteSpace(heroEntry.DisplayName)) heroTokens.Add(heroEntry.DisplayName);
            if (!string.IsNullOrWhiteSpace(heroEntry.WipAlias)) heroTokens.Add(heroEntry.WipAlias);
        }

        if (!string.IsNullOrWhiteSpace(heroId))
        {
            heroTokens.Add(heroId);
            var resolved = DeadlockHeroCatalog.ResolveHero(heroId);
            if (resolved != null)
            {
                heroTokens.Add(resolved.InternalCodename);
                heroTokens.Add(resolved.DisplayName);
                if (!string.IsNullOrWhiteSpace(resolved.WipAlias)) heroTokens.Add(resolved.WipAlias);
            }
            string display = HeroParticleService.ResolveDisplayName(heroId);
            if (!string.IsNullOrWhiteSpace(display)) heroTokens.Add(display);
        }

        if (!string.IsNullOrWhiteSpace(activeVpcfPath))
        {
            string cleanVpcf = activeVpcfPath.Replace("\\", "/").ToLowerInvariant();
            if (cleanVpcf.StartsWith("particles/abilities/"))
            {
                string rel = cleanVpcf.Substring("particles/abilities/".Length);
                string heroFolder = rel.Split('/')[0];
                if (!string.IsNullOrWhiteSpace(heroFolder))
                {
                    heroTokens.Add(heroFolder);
                    var resolved = DeadlockHeroCatalog.ResolveHero(heroFolder);
                    if (resolved != null)
                    {
                        heroTokens.Add(resolved.InternalCodename);
                        heroTokens.Add(resolved.DisplayName);
                        if (!string.IsNullOrWhiteSpace(resolved.WipAlias)) heroTokens.Add(resolved.WipAlias);
                    }
                    string display = HeroParticleService.ResolveDisplayName(heroFolder);
                    if (!string.IsNullOrWhiteSpace(display)) heroTokens.Add(display);
                }
            }
        }

        // Clean ability name
        if (!string.IsNullOrWhiteSpace(abilityName))
        {
            string cleanAbility = abilityName.ToLowerInvariant();
            if (cleanAbility.StartsWith("citadel_ability_")) cleanAbility = cleanAbility.Substring(16);
            else if (cleanAbility.StartsWith("ability_")) cleanAbility = cleanAbility.Substring(8);
            if (!string.IsNullOrWhiteSpace(cleanAbility))
            {
                heroTokens.Add(cleanAbility);
            }
        }

        // 2. Check if the texture belongs to this hero
        foreach (var token in heroTokens)
        {
            string t = token.Trim().ToLowerInvariant();
            if (t.Length < 3) continue;

            if (norm.Contains($"/{t}/") || norm.Contains($"/{t}_") || norm.Contains($"_{t}_") ||
                norm.Contains($"_{t}.") || norm.Contains($"/{t}."))
            {
                return false; // Property of this hero!
            }

            if (norm.Contains($"/abilities/{t}") || norm.Contains($"/heroes/{t}") ||
                norm.Contains($"/heroes_staging/{t}") || norm.Contains($"/heroes_wip/{t}"))
            {
                return false; // Property of this hero!
            }
        }

        // 3. Any texture that is NOT property of the hero is marked as shared or global
        return true;
    }

    private void UpdateParticleTexturesGroup()
    {
        if (_submeshListContainer == null) return;

        var stage = GetOrCreateParticleStage();
        if (stage == null || !stage.HasActiveParticle)
        {
            if (_particleTexturesGroupContainer != null && GodotObject.IsInstanceValid(_particleTexturesGroupContainer))
            {
                _particleTexturesGroupContainer.QueueFree();
                _particleTexturesGroupContainer = null;
            }
            return;
        }

        var textures = stage.GetActiveTextures();
        if (textures.Count == 0 && stage.Renderers.Count == 0)
        {
            if (_particleTexturesGroupContainer != null && GodotObject.IsInstanceValid(_particleTexturesGroupContainer))
            {
                _particleTexturesGroupContainer.QueueFree();
                _particleTexturesGroupContainer = null;
            }
            return;
        }

        EnsureGroupHeaderStyle();

        if (_particleTexturesGroupContainer == null || !GodotObject.IsInstanceValid(_particleTexturesGroupContainer) || _particleTexturesGroupContainer.GetParent() != _submeshListContainer)
        {
            _particleTexturesGroupContainer = new VBoxContainer
            {
                Name = "ParticleMaterialsGroup",
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            _particleTexturesGroupContainer.AddThemeConstantOverride("separation", 2);
            _submeshListContainer.AddChild(_particleTexturesGroupContainer);
        }

        foreach (Node child in _particleTexturesGroupContainer.GetChildren())
        {
            child.QueueFree();
        }

        // 1. Particle Materials / Textures Section
        var headerPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ThemeTypeVariation = "InspectorSectionPanel"
        };

        var headerRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        headerRow.AddThemeConstantOverride("separation", 6);

        var iconSparkles = new TextureRect
        {
            Texture = GD.Load<Texture2D>("res://assets/icons/sparkles.svg"),
            CustomMinimumSize = new Vector2(16, 16),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            Modulate = new Color(0.95f, 0.85f, 0.40f, 1.0f)
        };
        headerRow.AddChild(iconSparkles);

        var titleLabel = new Label
        {
            Text = "Particle Materials",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ThemeTypeVariation = "SubheaderLabel"
        };
        headerRow.AddChild(titleLabel);

        var badgeLabel = new Label
        {
            Text = $"[{textures.Count}]",
            ThemeTypeVariation = "MutedLabel",
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        headerRow.AddChild(badgeLabel);

        headerPanel.AddChild(headerRow);
        _particleTexturesGroupContainer.AddChild(headerPanel);

        var childrenContainer = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        childrenContainer.AddThemeConstantOverride("separation", 4);

        var vpkLoader = GetVpkLoader();

        foreach (var (vtexPath, imageTex) in textures)
        {
            bool isShared = IsSharedParticleTexture(
                vtexPath,
                stage.ActiveOwnerHeroId ?? vpkLoader?.HeroName,
                stage.ActiveAbilityName,
                stage.ActiveVpcfPath,
                vpkLoader?.LastLoadedHeroEntry);

            var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            row.AddThemeConstantOverride("separation", 6);

            var texLabel = new Label
            {
                Text = System.IO.Path.GetFileName(vtexPath),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                TooltipText = vtexPath,
                ThemeTypeVariation = "BodyLabel"
            };
            row.AddChild(texLabel);

            if (isShared)
            {
                var sharedContainer = new HBoxContainer
                {
                    SizeFlagsVertical = SizeFlags.ShrinkCenter
                };
                sharedContainer.AddThemeConstantOverride("separation", 4);

                var sharedBadge = new Label
                {
                    Text = "[SHARED]",
                    SizeFlagsVertical = SizeFlags.ShrinkCenter,
                    ThemeTypeVariation = "BadgeLabelDanger",
                    TooltipText = "[!] Shared Global Material\nThis texture is used globally across heroes and environment effects in Deadlock.\nModifying it will affect all heroes and abilities that use it in-game."
                };
                sharedContainer.AddChild(sharedBadge);

                var infoBtn = new Button
                {
                    Icon = GD.Load<Texture2D>("res://assets/at-icons/info.svg"),
                    CustomMinimumSize = new Vector2(18, 18),
                    Flat = true,
                    FocusMode = Control.FocusModeEnum.None,
                    SizeFlagsVertical = SizeFlags.ShrinkCenter,
                    Modulate = new Color(1.0f, 0.45f, 0.45f, 1.0f),
                    TooltipText = "[!] Shared Global Material\nThis texture is NOT exclusive to this hero.\nClick to learn what shared materials mean in Deadlock."
                };

                string capturedPath = vtexPath;
                infoBtn.Pressed += () =>
                {
                    var dialog = new AcceptDialog
                    {
                        Title = "Shared Texture Warning",
                        DialogText = $"[!] SHARED GLOBAL MATERIAL\n\nTexture:\n{capturedPath}\n\nThis texture is a global game effect asset shared across multiple heroes and environmental systems in Deadlock.\n\nModifying or repainting this texture will alter its visual appearance across ALL heroes and abilities that reference it in-game, not just the currently selected hero."
                    };
                    dialog.Confirmed += () => dialog.QueueFree();
                    dialog.Canceled += () => dialog.QueueFree();
                    AddChild(dialog);
                    dialog.PopupCentered();
                };
                sharedContainer.AddChild(infoBtn);

                row.AddChild(sharedContainer);
            }

            bool isThisParticlePainting = !string.IsNullOrEmpty(_activeParticleVtexPath) &&
                string.Equals(_activeParticleVtexPath, vtexPath, StringComparison.OrdinalIgnoreCase);

            var paintBtn = new Button
            {
                Text = isThisParticlePainting ? "Painting" : "Paint",
                CustomMinimumSize = new Vector2(68, 28),
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                Disabled = isThisParticlePainting,
                ThemeTypeVariation = isThisParticlePainting ? "PrimaryActionButton" : "ToolbarButton"
            };
            if (isThisParticlePainting)
            {
                paintBtn.AddThemeColorOverride("font_disabled_color", new Color(1.0f, 0.85f, 0.4f, 1.0f));
            }

            string localPath = vtexPath;
            var localTex = imageTex;
            paintBtn.Pressed += () =>
            {
                if (!string.IsNullOrEmpty(_activeParticleVtexPath) &&
                    string.Equals(_activeParticleVtexPath, localPath, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                _activeParticleVtexPath = localPath;
                UpdateSubmeshRowHighlights();
                UpdateParticleTexturesGroup();

                var uvCanvas = GetTree()?.Root?.FindChild("UVCanvas2D", true, false) as UVCanvas2DUI
                            ?? GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
                if (uvCanvas != null)
                {
                    uvCanvas.OpenParticleTexture(localPath, localTex, (updatedImage) =>
                    {
                        var st = GetOrCreateParticleStage();
                        st?.UpdateParticleTexture(localPath, updatedImage);
                    });
                }
            };
            row.AddChild(paintBtn);

            childrenContainer.AddChild(row);
        }

        _particleTexturesGroupContainer.AddChild(childrenContainer);

        // 2. Individual Particle Emitters Section
        _particleTexturesGroupContainer.AddChild(new HSeparator());

        var paramHeaderPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ThemeTypeVariation = "InspectorSectionPanel"
        };
        var paramHeaderRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        paramHeaderRow.AddThemeConstantOverride("separation", 6);

        var iconGear = new TextureRect
        {
            Texture = GD.Load<Texture2D>("res://assets/at-icons/cog.svg") ?? GD.Load<Texture2D>("res://assets/icons/sparkles.svg"),
            CustomMinimumSize = new Vector2(16, 16),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            Modulate = new Color(0.40f, 0.75f, 1.0f, 1.0f)
        };
        paramHeaderRow.AddChild(iconGear);

        var paramTitle = new Label
        {
            Text = "Particle Emitters",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ThemeTypeVariation = "SubheaderLabel"
        };
        paramHeaderRow.AddChild(paramTitle);

        var countBadge = new Label
        {
            Text = $"[{stage.Renderers.Count}]",
            ThemeTypeVariation = "MutedLabel",
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        paramHeaderRow.AddChild(countBadge);

        paramHeaderPanel.AddChild(paramHeaderRow);
        _particleTexturesGroupContainer.AddChild(paramHeaderPanel);

        var paramVBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        paramVBox.AddThemeConstantOverride("separation", 6);

        string rootBase = stage.ActiveRootDefinition?.VpcfPath?.GetFile()?.GetBaseName() ?? "";

        for (int i = 0; i < stage.Renderers.Count; i++)
        {
            int rIdx = i;
            var renderer = stage.Renderers[i];
            if (renderer == null || !GodotObject.IsInstanceValid(renderer)) continue;

            string baseName = renderer.Instance?.Definition?.VpcfPath?.GetFile()?.GetBaseName() ?? renderer.Name.ToString();
            string emitterName;
            if (!string.IsNullOrEmpty(rootBase) && baseName.StartsWith(rootBase, StringComparison.OrdinalIgnoreCase) && baseName.Length > rootBase.Length)
            {
                emitterName = baseName.Substring(rootBase.Length).TrimStart('_');
            }
            else
            {
                emitterName = baseName;
            }

            string rType = renderer.RendererDef?.ClassName?.Replace("C_OP_", "")?.Replace("Render", "") ?? "";
            if (!string.IsNullOrEmpty(rType))
            {
                emitterName += $" ({rType})";
            }
            if (string.IsNullOrWhiteSpace(emitterName))
            {
                emitterName = $"Emitter {i + 1}";
            }

            var card = new PanelContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                ThemeTypeVariation = "CardPanel"
            };

            var cardContent = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            cardContent.AddThemeConstantOverride("separation", 4);

            var headRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            headRow.AddThemeConstantOverride("separation", 6);

            var visCb = new CheckBox
            {
                ButtonPressed = renderer.VisibleAndEmitting,
                TooltipText = "Toggle emitter visibility",
                SizeFlagsVertical = SizeFlags.ShrinkCenter
            };
            var localRenderer = renderer;
            visCb.Toggled += (vis) =>
            {
                stage.SetRendererVisibility(rIdx, vis);
            };
            headRow.AddChild(visCb);

            var nameLbl = new Label
            {
                Text = emitterName,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                TooltipText = renderer.Name.ToString(),
                ThemeTypeVariation = "BodyLabel"
            };
            headRow.AddChild(nameLbl);

            var tintPicker = new ColorPickerButton
            {
                CustomMinimumSize = new Vector2(36, 22),
                Color = localRenderer.CustomTintColor,
                TooltipText = "Emitter Tint Color",
                SizeFlagsVertical = SizeFlags.ShrinkCenter
            };

            var toggleDetailsBtn = new Button
            {
                Text = "▼",
                Flat = true,
                CustomMinimumSize = new Vector2(24, 24),
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                TooltipText = "Show/Hide Emitter Controls",
                ThemeTypeVariation = "ToolbarButton"
            };
            headRow.AddChild(toggleDetailsBtn);

            cardContent.AddChild(headRow);

            var detailsBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            detailsBox.AddThemeConstantOverride("separation", 4);

            toggleDetailsBtn.Pressed += () =>
            {
                detailsBox.Visible = !detailsBox.Visible;
                toggleDetailsBtn.Text = detailsBox.Visible ? "▼" : "▶";
            };

            var def = localRenderer.Instance?.Definition;
            var randColInit = def?.Initializers.OfType<RandomColorInitializerDef>().FirstOrDefault();
            var colFadeOp = def?.Operators.OfType<ColorInterpolateOperatorDef>().FirstOrDefault();

            var colorsRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            colorsRow.AddThemeConstantOverride("separation", 8);

            if (randColInit != null)
            {
                // Este .vpcf usa C_INIT_RandomColor -> Mostrar Color Min y Color Max
                var lblMin = new Label { Text = "Min:", ThemeTypeVariation = "MutedLabel" };
                var pickerMin = new ColorPickerButton
                {
                    CustomMinimumSize = new Vector2(32, 22),
                    Color = randColInit.ColorMin,
                    EditAlpha = false,
                    TooltipText = "Random Color Min (C_INIT_RandomColor)"
                };

                var lblMax = new Label { Text = "Max:", ThemeTypeVariation = "MutedLabel" };
                var pickerMax = new ColorPickerButton
                {
                    CustomMinimumSize = new Vector2(32, 22),
                    Color = randColInit.ColorMax,
                    EditAlpha = false,
                    TooltipText = "Random Color Max (C_INIT_RandomColor)"
                };

                pickerMin.ColorChanged += (c) => stage.SetRendererRandomColor(rIdx, c, pickerMax.Color);
                pickerMax.ColorChanged += (c) => stage.SetRendererRandomColor(rIdx, pickerMin.Color, c);

                colorsRow.AddChild(lblMin);
                colorsRow.AddChild(pickerMin);
                colorsRow.AddChild(lblMax);
                colorsRow.AddChild(pickerMax);
            }
            else if (def != null)
            {
                // Este .vpcf NO usa C_INIT_RandomColor -> Mostrar Constant Color
                var lblConst = new Label { Text = "Color:", ThemeTypeVariation = "MutedLabel" };
                var pickerConst = new ColorPickerButton
                {
                    CustomMinimumSize = new Vector2(36, 22),
                    Color = def.ConstantColor,
                    EditAlpha = false,
                    TooltipText = "Constant Color (m_ConstantColor)"
                };
                pickerConst.ColorChanged += (c) => stage.SetRendererConstantColor(rIdx, c);

                colorsRow.AddChild(lblConst);
                colorsRow.AddChild(pickerConst);
            }

            if (colFadeOp != null)
            {
                // Este .vpcf tiene C_OP_ColorInterpolate -> Mostrar Fade Color
                var lblFade = new Label { Text = "Fade:", ThemeTypeVariation = "MutedLabel" };
                var pickerFade = new ColorPickerButton
                {
                    CustomMinimumSize = new Vector2(32, 22),
                    Color = colFadeOp.ColorFade,
                    EditAlpha = false,
                    TooltipText = "Interpolate Fade Color (C_OP_ColorInterpolate)"
                };
                pickerFade.ColorChanged += (c) => stage.SetRendererColorFade(rIdx, c);

                colorsRow.AddChild(lblFade);
                colorsRow.AddChild(pickerFade);
            }

            if (colorsRow.GetChildCount() > 0)
            {
                detailsBox.AddChild(colorsRow);
            }

            // Size Slider Row
            var sizeRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            sizeRow.AddThemeConstantOverride("separation", 6);
            var sizeLbl = new Label { Text = "Size:", CustomMinimumSize = new Vector2(46, 0), ThemeTypeVariation = "MutedLabel" };
            sizeRow.AddChild(sizeLbl);

            var sizeValLbl = new Label { Text = $"{localRenderer.CustomSizeScale:F1}x", CustomMinimumSize = new Vector2(40, 0), ThemeTypeVariation = "NumericLabel" };

            var sizeSlider = new HSlider
            {
                MinValue = 0.1,
                MaxValue = 5.0,
                Step = 0.05,
                Value = localRenderer.CustomSizeScale,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                Scrollable = false
            };
            sizeSlider.ValueChanged += (v) =>
            {
                float s = (float)v;
                sizeValLbl.Text = $"{s:F1}x";
                stage.SetRendererCustomSizeScale(rIdx, s);
            };
            sizeRow.AddChild(sizeSlider);
            sizeRow.AddChild(sizeValLbl);
            detailsBox.AddChild(sizeRow);

            // Opacity Slider Row
            var alphaRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            alphaRow.AddThemeConstantOverride("separation", 6);
            var alphaLbl = new Label { Text = "Alpha:", CustomMinimumSize = new Vector2(46, 0), ThemeTypeVariation = "MutedLabel" };
            alphaRow.AddChild(alphaLbl);

            var alphaValLbl = new Label { Text = $"{Mathf.RoundToInt(localRenderer.CustomAlphaScale * 100)}%", CustomMinimumSize = new Vector2(40, 0), ThemeTypeVariation = "NumericLabel" };

            var alphaSlider = new HSlider
            {
                MinValue = 0.0,
                MaxValue = 1.0,
                Step = 0.02,
                Value = localRenderer.CustomAlphaScale,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                Scrollable = false
            };
            alphaSlider.ValueChanged += (v) =>
            {
                float a = (float)v;
                alphaValLbl.Text = $"{Mathf.RoundToInt(a * 100)}%";
                stage.SetRendererCustomAlphaScale(rIdx, a);
            };
            alphaRow.AddChild(alphaSlider);
            alphaRow.AddChild(alphaValLbl);
            detailsBox.AddChild(alphaRow);

            tintPicker.ColorChanged += (newCol) =>
            {
                stage.SetRendererCustomTint(rIdx, newCol);
            };

            cardContent.AddChild(detailsBox);
            card.AddChild(cardContent);
            paramVBox.AddChild(card);
        }

        var resetAllBtn = new Button
        {
            Text = "Reset All Emitters",
            CustomMinimumSize = new Vector2(0, 28),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ThemeTypeVariation = "ToolbarButton"
        };
        resetAllBtn.Pressed += () =>
        {
            stage.ResetEmitterParametersOnly();
            UpdateParticleTexturesGroup();
        };
        paramVBox.AddChild(resetAllBtn);

        _particleTexturesGroupContainer.AddChild(paramVBox);
    }

    private void RefreshLayersListUI()
    {
        if (_layersListContainer == null || _layerManager == null) return;

        _chkPreserveBaseAlpha?.SetPressedNoSignal(_layerManager.PreserveBaseAlpha);

        foreach (Node child in _layersListContainer.GetChildren())
        {
            child.QueueFree();
        }

        var layers = _layerManager.Layers;
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            int layerIndex = i;
            var layer = layers[i];

            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);

            var visCheck = new CheckBox
            {
                ButtonPressed = layer.IsVisible,
                TooltipText = "Toggle layer visibility"
            };
            visCheck.Toggled += (vis) => _layerManager.SetLayerVisibility(layerIndex, vis);

            var btnWrapper = new Control
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.Fill,
                CustomMinimumSize = new Vector2(0, 30),
                ClipContents = true
            };

            _iconLock ??= GD.Load<Texture2D>("res://assets/at-icons/lock.svg");
            var selectBtn = new Button
            {
                Text = (layer.IsLocked ? " " : "") + layer.Name,
                Icon = layer.IsLocked ? _iconLock : null,
                ExpandIcon = true,
                Alignment = HorizontalAlignment.Left,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                TooltipText = layer.Name
            };
            selectBtn.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            selectBtn.OffsetLeft = 0;
            selectBtn.OffsetTop = 0;
            selectBtn.OffsetRight = 0;
            selectBtn.OffsetBottom = 0;

            if (_layerManager.ActiveLayerIndex == layerIndex)
            {
                selectBtn.Modulate = new Color(1.0f, 0.85f, 0.4f, 1.0f);
            }

            selectBtn.Pressed += () => _layerManager.SelectLayer(layerIndex);
            selectBtn.GuiInput += (ev) =>
            {
                if (ev is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Right && mb.Pressed)
                {
                    ShowLayerContextMenu(layerIndex, mb.GlobalPosition);
                }
            };
            btnWrapper.AddChild(selectBtn);

            EnsureRenameButtonStyles();
            _iconAlphaLock ??= GD.Load<Texture2D>("res://assets/at-icons/checkerboard.svg");
            bool isLayerAlphaConstrained = layer.ClipToBaseAlpha || layer.IsAlphaLocked;
            var alphaClipBtn = new Button
            {
                ToggleMode = true,
                ButtonPressed = isLayerAlphaConstrained,
                Modulate = isLayerAlphaConstrained ? new Color(0.45f, 0.85f, 1.0f, 1.0f) : new Color(0.75f, 0.78f, 0.85f, 0.75f),
                TooltipText = "Alpha Lock / Clip to Base Alpha\nClick: Toggle Clip to Base Alpha\nShift+Click: Toggle Layer Alpha Lock",
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                Disabled = layer.IsLocked
            };
            ConfigureLayerIconButton(alphaClipBtn, _iconAlphaLock, 18);

            int capturedIdx = layerIndex;
            alphaClipBtn.Pressed += () =>
            {
                if (Input.IsKeyPressed(Key.Shift))
                {
                    bool nextLock = !layer.IsAlphaLocked;
                    _layerManager.SetLayerAlphaLock(capturedIdx, nextLock);
                    StudioUIManager.Instance?.ShowToast(nextLock ? $"'{layer.Name}': Alpha Lock Enabled" : $"'{layer.Name}': Alpha Lock Disabled");
                }
                else
                {
                    bool nextClip = !layer.ClipToBaseAlpha;
                    _layerManager.SetLayerClipToBaseAlpha(capturedIdx, nextClip);
                    StudioUIManager.Instance?.ShowToast(nextClip ? $"'{layer.Name}': Clip to Base Alpha Enabled" : $"'{layer.Name}': Clip to Base Alpha Disabled");
                }
                RefreshLayersListUI();
                var uvCanvas = GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
                uvCanvas?.QueueCanvasRedraw();
            };

            _iconPencil ??= GD.Load<Texture2D>("res://assets/at-icons/pencil.svg");
            var renameBtn = new Button
            {
                TooltipText = "Rename layer",
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                Disabled = layer.IsLocked
            };
            ConfigureLayerIconButton(renameBtn, _iconPencil, 18);
            renameBtn.Pressed += () => ShowRenameLayerDialog(capturedIdx);

            row.AddChild(visCheck);
            row.AddChild(btnWrapper);
            row.AddChild(alphaClipBtn);
            row.AddChild(renameBtn);

            _layersListContainer.AddChild(row);
        }

        // Pinned bottom row: BASE TEXTURE (Interactive Lock/Unlock + Direct Editing + Import/Export/Reset)
        var baseRow = new HBoxContainer();
        baseRow.AddThemeConstantOverride("separation", 4);

        _iconLock ??= GD.Load<Texture2D>("res://assets/at-icons/lock.svg");
        _iconUnlock ??= GD.Load<Texture2D>("res://assets/at-icons/unlock.svg");
        bool isBaseLocked = _layerManager.IsBaseTextureLocked;
        var lockBaseBtn = new Button
        {
            ToggleMode = true,
            ButtonPressed = !isBaseLocked,
            Modulate = isBaseLocked ? new Color(0.75f, 0.78f, 0.85f, 0.85f) : new Color(1.0f, 0.82f, 0.35f, 1.0f),
            TooltipText = isBaseLocked
                ? "Base Texture is Locked (Click to Unlock for direct painting, adjustments, and alpha cutout erasing)"
                : "Base Texture is Unlocked for direct editing (Click to Lock)",
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        ConfigureLayerIconButton(lockBaseBtn, isBaseLocked ? _iconLock : _iconUnlock, 18);
        lockBaseBtn.Pressed += () =>
        {
            bool nowLocked = _layerManager.ToggleBaseTextureLock();
            if (!nowLocked)
            {
                _layerManager.SelectBaseTexture();
            }
            RefreshLayersListUI();
            StudioUIManager.Instance?.ShowToast(nowLocked
                ? "Base Texture Locked"
                : "Base Texture Unlocked (Direct Editing & Alpha Erase Enabled)");
        };

        var baseBtnWrapper = new Control
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.Fill,
            CustomMinimumSize = new Vector2(0, 30),
            ClipContents = true
        };

        var baseSelectBtn = new Button
        {
            Text = isBaseLocked ? " BASE TEXTURE" : " BASE (Unlocked)",
            Alignment = HorizontalAlignment.Left,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            TooltipText = "Base Texture (Vanilla .vtex_c). Unlock to paint directly, apply Adjustments/Filters, or use the Eraser to cut out transparency. Right-click for Import/Export/Reset."
        };
        baseSelectBtn.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        baseSelectBtn.OffsetLeft = 0;
        baseSelectBtn.OffsetTop = 0;
        baseSelectBtn.OffsetRight = 0;
        baseSelectBtn.OffsetBottom = 0;

        if (_layerManager.IsBaseTextureActive)
        {
            baseSelectBtn.Modulate = new Color(1.0f, 0.85f, 0.4f, 1.0f);
        }

        baseSelectBtn.Pressed += () => _layerManager.SelectBaseTexture();
        baseSelectBtn.GuiInput += (ev) =>
        {
            if (ev is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Right && mb.Pressed)
            {
                ShowBaseTextureContextMenu(mb.GlobalPosition);
            }
        };
        baseBtnWrapper.AddChild(baseSelectBtn);

        _iconImportBase ??= GD.Load<Texture2D>("res://assets/at-icons/folder_open.svg");
        var importBaseBtn = new Button
        {
            TooltipText = "Import / Replace Base Texture (.png / .tga)...",
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        ConfigureLayerIconButton(importBaseBtn, _iconImportBase, 18);
        importBaseBtn.Pressed += OpenImportBaseTextureDialog;

        _iconExportBase ??= GD.Load<Texture2D>("res://assets/at-icons/file_arrow_down.svg");
        var exportBaseBtn = new Button
        {
            TooltipText = "Export Base Texture (.png) with full RGBA & Alpha channel...",
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        ConfigureLayerIconButton(exportBaseBtn, _iconExportBase, 18);
        exportBaseBtn.Pressed += OpenExportSingleBaseTextureDialog;

        _iconRefresh ??= GD.Load<Texture2D>("res://assets/at-icons/arrow_counterclockwise.svg");
        var resetBaseBtn = new Button
        {
            TooltipText = "Reset Base Texture to pristine vanilla texture",
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            Disabled = !_layerManager.HasBaseTextureEdits && !_layerManager.HasBaseAlphaEdits
        };
        ConfigureLayerIconButton(resetBaseBtn, _iconRefresh, 18);
        resetBaseBtn.Pressed += () =>
        {
            _layerManager.ResetBaseTexture();
            RefreshLayersListUI();
            var uvCanvas = GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
            uvCanvas?.QueueCanvasRedraw();
            StudioUIManager.Instance?.ShowToast("Base Texture restored to vanilla");
        };

        baseRow.AddChild(lockBaseBtn);
        baseRow.AddChild(baseBtnWrapper);
        baseRow.AddChild(importBaseBtn);
        baseRow.AddChild(exportBaseBtn);
        baseRow.AddChild(resetBaseBtn);
        _layersListContainer.AddChild(baseRow);

        UpdateActiveLayerUI();
    }

    private void OnLayerSelected(int index)
    {
        RefreshLayersListUI();
    }

    private PopupMenu _layerContextMenu;
    private PopupMenu _baseContextMenu;
    private Texture2D _iconRefresh;
    private Texture2D _iconAlphaLock;
    private Texture2D _iconLock;
    private Texture2D _iconUnlock;
    private Texture2D _iconImportBase;
    private Texture2D _iconExportBase;

    public void OpenImportBaseTextureDialog()
    {
        if (_importBaseTexDialog == null)
        {
            _importBaseTexDialog = new FileDialog
            {
                Title = "Import / Replace Base Texture (.png / .tga)",
                FileMode = FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem,
                Filters = new[] { "*.png, *.tga, *.webp ; RGBA Texture Files (*.png, *.tga, *.webp)" },
                UseNativeDialog = true
            };
            _importBaseTexDialog.FileSelected += (path) =>
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || _layerManager == null) return;
                var img = Image.LoadFromFile(path);
                if (img == null || img.IsEmpty())
                {
                    _studioUI?.ShowToast("Failed to load Base Texture file.");
                    return;
                }
                if (_layerManager.ImportBaseTextureFromImage(img))
                {
                    RegisterActiveStrokeMetadata();
                    RefreshLayersListUI();
                    var uvCanvas = GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
                    uvCanvas?.QueueCanvasRedraw();
                    _studioUI?.ShowToast($"Base Texture Replaced: {Path.GetFileName(path)}");
                }
            };
            AddChild(_importBaseTexDialog);
        }
        _importBaseTexDialog.PopupCentered(new Vector2I(750, 500));
    }

    public void OpenExportSingleBaseTextureDialog()
    {
        if (_layerManager == null) return;
        if (_exportSingleBaseTexDialog == null)
        {
            _exportSingleBaseTexDialog = new FileDialog
            {
                Title = "Export Base Texture (.png)",
                FileMode = FileDialog.FileModeEnum.SaveFile,
                Access = FileDialog.AccessEnum.Filesystem,
                Filters = new[] { "*.png ; PNG Image (*.png)" },
                UseNativeDialog = true
            };
            _exportSingleBaseTexDialog.FileSelected += (path) =>
            {
                if (string.IsNullOrWhiteSpace(path) || _layerManager == null) return;
                if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) path += ".png";
                using var img = _layerManager.ExportBaseTextureToImage();
                if (img != null && !img.IsEmpty())
                {
                    var err = img.SavePng(path);
                    if (err == Error.Ok)
                    {
                        _studioUI?.ShowToast($"Base Texture Exported: {Path.GetFileName(path)}", path);
                    }
                    else
                    {
                        _studioUI?.ShowToast($"Failed to save Base Texture: {err}");
                    }
                }
                else
                {
                    _studioUI?.ShowToast("No Base Texture available to export.");
                }
            };
            AddChild(_exportSingleBaseTexDialog);
        }

        string heroName = !string.IsNullOrEmpty(_currentHeroId) ? _currentHeroId : "hero";
        string meshName = _meshHierarchy?.ActiveTarget?.RawName ?? "base";
        _exportSingleBaseTexDialog.CurrentFile = $"{heroName}_{meshName}_base_color.png";
        _exportSingleBaseTexDialog.PopupCentered(new Vector2I(750, 500));
    }

    private void ShowBaseTextureContextMenu(Vector2 screenPos)
    {
        if (_layerManager == null) return;

        if (_baseContextMenu == null)
        {
            _baseContextMenu = new PopupMenu();
            _baseContextMenu.Name = "BaseTextureContextMenu";
            AddChild(_baseContextMenu);
        }

        _baseContextMenu.Clear();
        _baseContextMenu.AddItem(_layerManager.IsBaseTextureLocked
            ? "Unlock Base Texture (Enable Direct Editing)"
            : "Lock Base Texture", 0);
        _baseContextMenu.AddSeparator();
        _baseContextMenu.AddItem("Import / Replace Base Texture (.png / .tga)...", 1);
        _baseContextMenu.AddItem("Export Base Texture (.png)...", 2);
        _baseContextMenu.AddSeparator();
        _baseContextMenu.AddItem("Reset Base Texture to Vanilla", 3);

        var connections = _baseContextMenu.GetSignalConnectionList("id_pressed");
        foreach (var conn in connections)
        {
            if (conn.TryGetValue("callable", out var cVal) && cVal.VariantType == Variant.Type.Callable)
            {
                _baseContextMenu.Disconnect("id_pressed", cVal.AsCallable());
            }
        }

        _baseContextMenu.IdPressed += (id) =>
        {
            if (id == 0)
            {
                bool nowLocked = _layerManager.ToggleBaseTextureLock();
                if (!nowLocked) _layerManager.SelectBaseTexture();
                RefreshLayersListUI();
                StudioUIManager.Instance?.ShowToast(nowLocked ? "Base Texture Locked" : "Base Texture Unlocked");
            }
            else if (id == 1)
            {
                OpenImportBaseTextureDialog();
            }
            else if (id == 2)
            {
                OpenExportSingleBaseTextureDialog();
            }
            else if (id == 3)
            {
                _layerManager.ResetBaseTexture();
                RefreshLayersListUI();
                var uvCanvas = GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
                uvCanvas?.QueueCanvasRedraw();
                StudioUIManager.Instance?.ShowToast("Base Texture restored to vanilla");
            }
        };

        _baseContextMenu.Position = (Vector2I)screenPos;
        _baseContextMenu.Popup();
    }

    private void ShowLayerContextMenu(int layerIdx, Vector2 screenPos)
    {
        if (_layerManager == null || layerIdx < 0 || layerIdx >= _layerManager.Layers.Count) return;

        int targetIdx = layerIdx;

        if (_layerContextMenu == null)
        {
            _layerContextMenu = new PopupMenu();
            _layerContextMenu.Name = "LayerContextMenu";
            AddChild(_layerContextMenu);
        }

        _layerContextMenu.Clear();
        _layerContextMenu.AddItem("Rename Layer", 0);
        _layerContextMenu.AddItem("Duplicate Layer", 1);
        _layerContextMenu.AddItem("Merge Down", 2);
        if (targetIdx <= 0)
        {
            _layerContextMenu.SetItemDisabled(_layerContextMenu.GetItemIndex(2), true);
        }
        _layerContextMenu.AddItem("Select Layer Alpha", 3);
        _layerContextMenu.AddSeparator();
        _layerContextMenu.AddItem("Delete Layer (This Material)", 4);
        _layerContextMenu.AddItem("Delete Layer (Across All Materials)", 5);

        // Clear previous signal connections
        var connections = _layerContextMenu.GetSignalConnectionList("id_pressed");
        foreach (var conn in connections)
        {
            if (conn.TryGetValue("callable", out var cVal) && cVal.VariantType == Variant.Type.Callable)
            {
                _layerContextMenu.Disconnect("id_pressed", cVal.AsCallable());
            }
        }

        _layerContextMenu.IdPressed += (id) =>
        {
            if (id == 0)
            {
                ShowRenameLayerDialog(targetIdx);
            }
            else if (id == 1)
            {
                _layerManager.SelectLayer(targetIdx);
                _layerManager.DuplicateActiveLayer();
                RefreshLayersListUI();
                StudioUIManager.Instance?.ShowToast("Layer Duplicated");
            }
            else if (id == 2)
            {
                _layerManager.SelectLayer(targetIdx);
                _layerManager.MergeDownActiveLayer();
                RefreshLayersListUI();
                StudioUIManager.Instance?.ShowToast("Layer Merged Down");
            }
            else if (id == 3)
            {
                _layerManager.SelectLayer(targetIdx);
                byte[] alphaMask = _layerManager.ExtractActiveLayerAlphaMask(out int mw, out int mh);
                if (alphaMask != null)
                {
                    var sel = _painter?.SelectionMask;
                    if (sel != null)
                    {
                        sel.SetBuffer(alphaMask, mw, mh);
                        if (_painter?.MagicWandTool != null)
                        {
                            _painter.MagicWandTool.UseSelectionMask = true;
                        }
                    }
                    var uvCanvas = GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as DeadlockPlayground.UI.UVCanvas2DUI;
                    uvCanvas?.QueueCanvasRedraw();
                    StudioUIManager.Instance?.ShowToast("Layer Alpha Selected");
                }
            }
            else if (id == 4)
            {
                string matKey = _layerManager.ActiveMaterialKey;
                _layerManager.DeleteLayer(targetIdx);
                CheckAndUnregisterIfMaterialClean(matKey);
            }
            else if (id == 5)
            {
                _layerManager.DeleteLayerAcrossAllMaterials(targetIdx);
                ReconcileWorkspaceAfterDeleteAcrossAllMaterials();
            }
        };

        _layerContextMenu.Position = (Vector2I)screenPos;
        _layerContextMenu.Popup();
    }

    private void EnsureRenameLayerDialog()
    {
        if (_renameLayerDialog != null) return;

        _renameLayerDialog = new ConfirmationDialog
        {
            Title = "Rename Layer",
            OkButtonText = "Rename",
            CancelButtonText = "Cancel",
            MinSize = new Vector2I(360, 120),
            Size = new Vector2I(360, 120),
            Transient = true,
            Exclusive = true
        };

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 8);

        var lbl = new Label { Text = "Enter new layer name:" };
        vbox.AddChild(lbl);

        _renameLayerInput = new LineEdit
        {
            PlaceholderText = "Layer name",
            CustomMinimumSize = new Vector2(0, 30),
            SelectAllOnFocus = true
        };
        _renameLayerInput.TextSubmitted += (newText) =>
        {
            ConfirmRenameLayer();
            _renameLayerDialog.Hide();
            IsRenameDialogOpen = false;
        };
        vbox.AddChild(_renameLayerInput);

        _renameLayerDialog.AddChild(vbox);
        _renameLayerDialog.Confirmed += () =>
        {
            ConfirmRenameLayer();
            IsRenameDialogOpen = false;
        };
        _renameLayerDialog.Canceled += () =>
        {
            IsRenameDialogOpen = false;
        };
        _renameLayerDialog.CloseRequested += () =>
        {
            IsRenameDialogOpen = false;
        };
        _renameLayerDialog.VisibilityChanged += () =>
        {
            if (_renameLayerDialog != null)
                IsRenameDialogOpen = _renameLayerDialog.Visible;
        };
        AddChild(_renameLayerDialog);
    }

    private void ShowRenameLayerDialog(int index)
    {
        EnsureRenameLayerDialog();
        if (_layerManager == null || index < 0 || index >= _layerManager.Layers.Count) return;

        _layerIndexToRename = index;
        var layer = _layerManager.Layers[index];
        if (_renameLayerInput != null)
        {
            _renameLayerInput.Text = layer.Name;
            _renameLayerInput.SelectAll();
        }
        IsRenameDialogOpen = true;
        _renameLayerDialog.PopupCentered(new Vector2I(360, 120));
        _renameLayerInput?.GrabFocus();
    }

    private void ConfirmRenameLayer()
    {
        if (_layerManager == null || _layerIndexToRename < 0) return;
        string newName = _renameLayerInput?.Text?.Trim();
        if (!string.IsNullOrEmpty(newName))
        {
            _layerManager.RenameLayer(_layerIndexToRename, newName);
        }
        _layerIndexToRename = -1;
    }

    private void UpdateActiveLayerUI()
    {
        if (_layerManager == null) return;
        bool isBase = _layerManager.IsBaseTextureActive;
        var activeLayer = _layerManager.ActiveLayer;
        if (activeLayer == null) return;

        if (_btnDeleteLayer != null) _btnDeleteLayer.Disabled = isBase;
        if (_btnMoveUp != null) _btnMoveUp.Disabled = isBase || (_layerManager.ActiveLayerIndex >= _layerManager.Layers.Count - 1);
        if (_btnMoveDown != null) _btnMoveDown.Disabled = isBase || (_layerManager.ActiveLayerIndex <= 0);

        if (_optLayerBlend != null)
        {
            _optLayerBlend.Select((int)activeLayer.BlendMode);
            _optLayerBlend.Disabled = isBase || activeLayer.IsLocked;
        }

        if (_sliderLayerOpacity != null)
        {
            _sliderLayerOpacity.SetValueNoSignal(isBase ? 1.0f : activeLayer.Opacity);
            _sliderLayerOpacity.Editable = !isBase && !activeLayer.IsLocked;
            if (_lblLayerOpacity != null)
            {
                _lblLayerOpacity.Text = $"{Mathf.RoundToInt((isBase ? 1.0f : activeLayer.Opacity) * 100)}%";
            }
        }

        _painter?.SyncCameraBrushProperties(force: true);
    }

    private void UpdateControlsState(bool hasHero)
    {
        if (_optTargetMesh != null) _optTargetMesh.Disabled = !hasHero;
        if (_btnShowAllMeshes != null) _btnShowAllMeshes.Disabled = !hasHero;
        if (_btnHideAccMeshes != null) _btnHideAccMeshes.Disabled = !hasHero;
        if (_btnAddLayer != null) _btnAddLayer.Disabled = !hasHero;
        if (_btnDeleteLayer != null) _btnDeleteLayer.Disabled = !hasHero;
        if (_btnMoveUp != null) _btnMoveUp.Disabled = !hasHero;
        if (_btnMoveDown != null) _btnMoveDown.Disabled = !hasHero;
        if (_btnExportPng != null) _btnExportPng.Disabled = !hasHero;
        if (_btnExportVmat != null) _btnExportVmat.Disabled = !hasHero;
        if (_btnInstallCitadel != null) _btnInstallCitadel.Disabled = !hasHero;
    }

    public void SetUseBindPoseInPaint(bool useBindPose)
    {
        if (_btnPaintPoseToggle != null)
        {
            _btnPaintPoseToggle.ButtonPressed = useBindPose;
        }
        else
        {
            OnPaintPoseToggled(useBindPose);
        }
    }

    private void SyncPaintPoseToggleVisuals()
    {
        if (_btnPaintPoseToggle == null) return;
        _btnPaintPoseToggle.Text = _useBindPoseInPaint ? "Bind A-Pose (Reset)" : "Keep Current Pose";
        _btnPaintPoseToggle.TooltipText = _useBindPoseInPaint
            ? "Resets skeleton to raw Bind A-Pose while painting (helpful when limbs overlap chest/armpits). Click to paint in your current pose instead."
            : "Keeps your character's current pose/idle while painting so shoulders and arms stay in natural posture. Click to switch to Bind A-Pose.";
    }

    private void OnPaintPoseToggled(bool useBindPose)
    {
        _useBindPoseInPaint = useBindPose;
        SyncPaintPoseToggleVisuals();
        if (!IsTabActive || _currentHero == null || !GodotObject.IsInstanceValid(_currentHero)) return;

        if (_useBindPoseInPaint)
        {
            if (!_hasCachedPose) CacheCharacterPose();
            ResetCharacterPose();
        }
        else
        {
            RestoreCharacterPose(clearCache: false);
        }
    }

    public void OnTabActivated()
    {
        IsTabActive = true;
        CacheCharacterPose();
        if (_btnPaintPoseToggle != null)
        {
            _btnPaintPoseToggle.SetPressedNoSignal(_useBindPoseInPaint);
            SyncPaintPoseToggleVisuals();
        }
        if (_useBindPoseInPaint)
        {
            ResetCharacterPose();
        }
        var pStage = GetOrCreateParticleStage();
        bool hasParticleActive = pStage != null && pStage.HasActiveParticle;

        if (_meshHierarchy != null)
        {
            _meshHierarchy.IsPaintingModeActive = true;
            _meshHierarchy.ApplyToonShading(false);

           if (hasParticleActive)
            {
                _meshHierarchy.HideAll();
                if (_currentHero != null)
                {
                    HideAllMeshesRecursive(_currentHero);
                }
                var activeTextures = pStage.GetActiveTextures();
                if (activeTextures.Count > 0)
                {
                    if (string.IsNullOrEmpty(_activeParticleVtexPath) || !activeTextures.ContainsKey(_activeParticleVtexPath))
                    {
                        _activeParticleVtexPath = activeTextures.Keys.First();
                    }
                    string targetVtex = _activeParticleVtexPath;
                    var targetTex = activeTextures[targetVtex];
                    var uvCanvas = GetTree()?.Root?.FindChild("UVCanvas2D", true, false) as UVCanvas2DUI
                                ?? GetTree()?.Root?.FindChild("UVCanvasPanel", true, false) as UVCanvas2DUI;
                    uvCanvas?.OpenParticleTexture(targetVtex, targetTex, (updatedImage) =>
                    {
                        pStage.UpdateParticleTexture(targetVtex, updatedImage);
                    });
                }
            }
        }
       if (_painter != null)
        {
            _painter.IsPaintingActive = !hasParticleActive;
            if (!hasParticleActive)
            {
                _layerManager?.UpdateActiveLayerBinding();
                _layerManager?.ApplyOverlayParametersToMeshes();
                if (_painter.CameraBrush != null && GodotObject.IsInstanceValid(_painter.CameraBrush))
                {
                    _painter.CameraBrush.Call("get_atlas_textures");
                }
            }
        }
        if (_brushPalette != null)
        {
            _brushPalette.Visible = true;
            _brushPalette.SyncFromPainter();
        }
        if (!hasParticleActive)
        {
            if (_currentHero != null && GodotObject.IsInstanceValid(_currentHero))
            {
                RestoreCharacterTabMeshVisibility(_currentHero);
            }
            _meshHierarchy?.SyncPreSoloFromVisibility();
            _layerManager?.RebuildBaseAtlasBuffer();
        }
        RefreshSubmeshListUI();
        UpdateParticleTexturesGroup();
        UpdateSubmeshRowHighlights();
        RefreshLayersListUI();
        UpdateCanvasResolutionLabel();
    }

    public void OnTabDeactivated()
    {
        IsTabActive = false;
        _layerManager?.SaveActiveContext();
        var stage = GetOrCreateParticleStage();
        bool hasActiveParticle = stage != null && stage.HasActiveParticle;

        if (_meshHierarchy != null)
        {
            _meshHierarchy.IsPaintingModeActive = false;
            if (UserSettings.ToonEnabled && !hasActiveParticle)
            {
                _meshHierarchy.ApplyToonShading(true);
            }

            // 1. Cache paint tab submesh visibility and solo state
            _meshHierarchy.CacheVisibilityState(out _cachedPaintSubmeshVisibility, out _cachedPaintPreSoloVisibility, out _cachedPaintSoloedSubmesh);
            _hasCachedPaintVisibility = true;
        }
        if (_painter != null)
        {
            _painter.OnTabDeactivated();
        }
        if (_brushPalette != null)
        {
            _brushPalette.Visible = false;
        }
        _decalStamper?.HidePreview();

        // 2. Restore character tab mesh visibility onto the character model ONLY if no active particle
        if (!hasActiveParticle)
        {
            if (_currentHero != null && GodotObject.IsInstanceValid(_currentHero))
            {
                RestoreCharacterTabMeshVisibility(_currentHero);
            }
            _meshHierarchy?.SyncPreSoloFromVisibility();

            RestoreCharacterPose(clearCache: true);
        }
    }

    private void RestoreCharacterTabMeshVisibility(Node node)
    {
        if (node == null) return;

        if (node is MeshInstance3D mi && mi.Mesh != null)
        {
            if (mi.HasMeta("ParentCompositeMesh"))
            {
                var parent = mi.GetMeta("ParentCompositeMesh").As<MeshInstance3D>();
                bool defaultVis = true;
                if (parent != null && GodotObject.IsInstanceValid(parent))
                {
                    defaultVis = parent.HasMeta("UserVisibility") ? parent.GetMeta("UserVisibility").AsBool() : parent.Visible;
                }
                bool hiddenByCustom = mi.HasMeta("UserHiddenByCustomModel") && mi.GetMeta("UserHiddenByCustomModel").AsBool();
                mi.Visible = !hiddenByCustom && (mi.HasMeta("UserVisibility") ? mi.GetMeta("UserVisibility").AsBool() : defaultVis);
            }
            else if (mi.HasMeta("IsHiddenComposite"))
            {
                // Composite original mesh MUST remain hidden to prevent duplicate rendering with split submeshes
                mi.Visible = false;
                bool compositeUserVis = mi.HasMeta("UserVisibility") ? mi.GetMeta("UserVisibility").AsBool() : true;

                if (mi.HasMeta("GeneratedSubmeshes"))
                {
                    var genList = mi.GetMeta("GeneratedSubmeshes").AsGodotArray<MeshInstance3D>();
                    foreach (var sub in genList)
                    {
                        if (sub != null && GodotObject.IsInstanceValid(sub))
                        {
                            bool subHiddenByCustom = sub.HasMeta("UserHiddenByCustomModel") && sub.GetMeta("UserHiddenByCustomModel").AsBool();
                            sub.Visible = !subHiddenByCustom && (sub.HasMeta("UserVisibility") ? sub.GetMeta("UserVisibility").AsBool() : compositeUserVis);
                        }
                    }
                }
            }
            else
            {
                bool hiddenByCustom = mi.HasMeta("UserHiddenByCustomModel") && mi.GetMeta("UserHiddenByCustomModel").AsBool();
                bool userVis = mi.HasMeta("UserVisibility") ? mi.GetMeta("UserVisibility").AsBool() : mi.Visible;
                mi.Visible = !hiddenByCustom && userVis;
            }
        }

        foreach (Node child in node.GetChildren())
        {
            RestoreCharacterTabMeshVisibility(child);
        }
    }

    private static void HideAllMeshesRecursive(Node node)
    {
        if (node == null) return;
        if (node is MeshInstance3D mi)
        {
            mi.Visible = false;
        }
        foreach (Node child in node.GetChildren())
        {
            HideAllMeshesRecursive(child);
        }
    }

    private void CacheCharacterPose()
    {
        if (_currentHero == null) return;

        _cachedBonePoses.Clear();
        _cachedAnimationName = null;
        _cachedAnimationPosition = 0.0;
        _cachedAnimationPlaying = false;
        _hasCachedPose = false;

        var animPlayer = SearchAnimationPlayer(_currentHero);
        if (animPlayer != null && animPlayer.IsPlaying())
        {
            _cachedAnimationName = animPlayer.CurrentAnimation;
            _cachedAnimationPosition = animPlayer.CurrentAnimationPosition;
            _cachedAnimationPlaying = true;
            animPlayer.Pause();
        }
        else if (animPlayer != null && !string.IsNullOrEmpty(animPlayer.AssignedAnimation))
        {
            _cachedAnimationName = animPlayer.AssignedAnimation;
            _cachedAnimationPosition = animPlayer.CurrentAnimationPosition;
            _cachedAnimationPlaying = false;
        }

        var skeleton = SearchSkeleton(_currentHero);
        if (skeleton != null)
        {
            int count = skeleton.GetBoneCount();
            for (int i = 0; i < count; i++)
            {
                _cachedBonePoses[i] = new CachedBoneTransform
                {
                    Position = skeleton.GetBonePosePosition(i),
                    Rotation = skeleton.GetBonePoseRotation(i),
                    Scale = skeleton.GetBonePoseScale(i)
                };
            }
            _hasCachedPose = true;
        }
    }

    private void RestoreCharacterPose(bool clearCache = true)
    {
        if (_currentHero == null || !_hasCachedPose) return;

        var animPlayer = SearchAnimationPlayer(_currentHero);
        if (animPlayer != null && !string.IsNullOrEmpty(_cachedAnimationName) && animPlayer.HasAnimation(_cachedAnimationName))
        {
            animPlayer.Play(_cachedAnimationName);
            animPlayer.Seek(_cachedAnimationPosition, update: true);
            if (!_cachedAnimationPlaying || IsTabActive)
            {
                animPlayer.Pause();
            }
        }

        var skeleton = SearchSkeleton(_currentHero);
        if (skeleton != null)
        {
            foreach (var kvp in _cachedBonePoses)
            {
                int boneIdx = kvp.Key;
                if (boneIdx < skeleton.GetBoneCount())
                {
                    skeleton.SetBonePosePosition(boneIdx, kvp.Value.Position);
                    skeleton.SetBonePoseRotation(boneIdx, kvp.Value.Rotation);
                    skeleton.SetBonePoseScale(boneIdx, kvp.Value.Scale);
                }
            }
            skeleton.ForceUpdateAllBoneTransforms();
            ProceduralClothSolver.Conform(skeleton);

            var constraintDriver = _currentHero.FindChildren("*", "Node", recursive: true, owned: false)
                .OfType<DeadlockPlayground.Animation.Source2BoneConstraintDriver>()
                .FirstOrDefault();
            constraintDriver?.EvaluateNow(0f);

            Node3D heroRoot = skeleton;
            while (heroRoot != null && !heroRoot.Name.ToString().StartsWith("Hero_") && heroRoot.GetParent() is Node3D parent3D)
            {
                heroRoot = parent3D;
            }
            if (!string.IsNullOrEmpty(_cachedAnimationName))
            {
                DeadlockMaterialResolver.OnPoseChanged(heroRoot, heroRoot?.Name.ToString() ?? "", _cachedAnimationName);
            }
        }

        if (clearCache)
        {
            _hasCachedPose = false;
            _cachedBonePoses.Clear();
        }
    }

    private void ResetCharacterPose()
    {
        if (_currentHero == null) return;
        var skeleton = SearchSkeleton(_currentHero);
        if (skeleton != null)
        {
            var ikManager = skeleton.GetNodeOrNull<CharacterIKManager>("CharacterIKManager");
            ikManager?.SetMasterIKEnabled(false);

            for (int i = 0; i < skeleton.GetBoneCount(); i++)
            {
                skeleton.ResetBonePose(i);
            }
            skeleton.ForceUpdateAllBoneTransforms();
            ProceduralClothSolver.Conform(skeleton);

            var constraintDriver = _currentHero.FindChildren("*", "Node", recursive: true, owned: false)
                .OfType<DeadlockPlayground.Animation.Source2BoneConstraintDriver>()
                .FirstOrDefault();
            constraintDriver?.EvaluateNow(0f);
        }
    }

    private Skeleton3D SearchSkeleton(Node node)
    {
        if (node is Skeleton3D sk) return sk;
        foreach (Node child in node.GetChildren())
        {
            var res = SearchSkeleton(child);
            if (res != null) return res;
        }
        return null;
    }

    private AnimationPlayer SearchAnimationPlayer(Node node)
    {
        if (node is AnimationPlayer ap) return ap;
        foreach (Node child in node.GetChildren())
        {
            var res = SearchAnimationPlayer(child);
            if (res != null) return res;
        }
        return null;
    }

    private ExportModDialog _modDialogInstance;
    private ExportProgressDialog _progressDialogInstance;

    public void OpenExportModDialog(string overrideHeroCodename = null, string overrideHeroDisplayName = null)
    {
        if (_layerManager == null) return;
        _flushedMaterialKeys.Clear();
        FlushActiveChangesToWorkspace(true);

        string activeHeroCodename = !string.IsNullOrEmpty(_currentHeroId)
            ? _currentHeroId
            : (_currentHero != null && _currentHero.HasMeta("HeroCodename")
                ? _currentHero.GetMeta("HeroCodename").AsString()
                : _currentHero?.Name.ToString().Replace("Hero_", "").ToLowerInvariant() ?? "hero");

        string activeHeroDisplay = !string.IsNullOrEmpty(_currentHeroDisplayName)
            ? _currentHeroDisplayName
            : (_currentHero != null && _currentHero.HasMeta("HeroDisplayName")
                ? _currentHero.GetMeta("HeroDisplayName").AsString()
                : char.ToUpperInvariant(activeHeroCodename[0]) + activeHeroCodename.Substring(1));

        string heroCodename = !string.IsNullOrEmpty(overrideHeroCodename) ? overrideHeroCodename : activeHeroCodename;
        string heroDisplayName = !string.IsNullOrEmpty(overrideHeroDisplayName) ? overrideHeroDisplayName : activeHeroDisplay;

        bool isExportingCurrentActiveHero = string.Equals(heroCodename, activeHeroCodename, StringComparison.OrdinalIgnoreCase);
        var preBaked = isExportingCurrentActiveHero ? _layerManager.BakeCompositeImage() : null;
        var submeshesToPass = isExportingCurrentActiveHero ? _meshHierarchy?.Submeshes : new List<SubmeshNodeInfo>();

        var pathManager = new GamePathManager();
        pathManager.LoadConfig();

        if (_modDialogInstance == null || !GodotObject.IsInstanceValid(_modDialogInstance))
        {
            var dialogScene = GD.Load<PackedScene>("res://ui/scenes/modals/ExportModDialog.tscn");
            if (dialogScene != null)
            {
                _modDialogInstance = dialogScene.Instantiate<ExportModDialog>();
                GetTree().Root.AddChild(_modDialogInstance);
                _modDialogInstance.ExportConfirmed += (config) =>
                {
                    ExecuteExportModPipeline(config);
                };
            }
        }

        if (_modDialogInstance != null)
        {
            _modDialogInstance.Setup(heroCodename, heroDisplayName, submeshesToPass, preBaked, pathManager);
            _modDialogInstance.Visible = true;
        }
    }

    private async void ExecuteExportModPipeline(ModExportConfig config)
    {
        if (config == null) return;

        if (_progressDialogInstance == null || !GodotObject.IsInstanceValid(_progressDialogInstance))
        {
            var progressScene = GD.Load<PackedScene>("res://ui/scenes/modals/ExportProgressDialog.tscn");
            if (progressScene != null)
            {
                _progressDialogInstance = progressScene.Instantiate<ExportProgressDialog>();
                GetTree().Root.AddChild(_progressDialogInstance);
            }
        }

        if (_progressDialogInstance == null) return;

        var cts = new System.Threading.CancellationTokenSource();
        string targetDir = config.InstallDirectlyToGame
            ? Path.Combine(config.DeadlockGamePath, "game", "citadel", "addons")
            : config.CustomExportFolder;

        _progressDialogInstance.StartExport(cts, targetDir);

        try
        {
            var vpkLoader = GetTree()?.Root?.FindChild("VpkLoaderTest", true, false) as global::VpkLoaderTest;
            vpkLoader?.ReleaseAddonFileLocks();

            _exporter ??= new SkinExporter(_layerManager);
            var res = await _exporter.ExportModAsync(config, _progressDialogInstance, cts.Token);
            _progressDialogInstance.OnExportFinished(res);

            if (_lblExportStatus != null && res != null)
            {
                _lblExportStatus.Text = res.Success
                    ? $"Exported: {Path.GetFileName(res.VpkPath)}"
                    : $"Export Failed: {res.ErrorMessage}";
            }
        }
        catch (OperationCanceledException)
        {
            _progressDialogInstance.OnExportFinished(new SkinExportResult
            {
                Success = false,
                ErrorMessage = "Operation was canceled by user."
            });
        }
        catch (Exception ex)
        {
            _progressDialogInstance.OnExportFinished(new SkinExportResult
            {
                Success = false,
                ErrorMessage = ex.Message
            });
        }
    }
}
