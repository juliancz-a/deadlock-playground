using Godot;
using System;
using System.Collections.Generic;
using DeadlockPlayground.Painter;

namespace DeadlockPlayground.UI
{
    public partial class UVCanvas2DUI : PanelContainer
    {
        [Signal] public delegate void VisibilityToggledEventHandler(bool isVisible);

        public enum WireframeDisplayMode
        {
            Outlines = 0,
            FullMesh = 1,
            Off = 2
        }

        // UI Controls
        private Button _btnClose;
        private Label _lblTitle;
        private Label _lblResolution;
        private Button _btnResetZoom;
        private OptionButton _optBlendMode;
        private Button _btnBaseTex;
        private Button _btnAlphaPreview;
        private Button _btnMesh;
        private Button _btnOutline;
        private Button _btnWireOpacity;
        private SubViewportContainer _viewportContainer;
        private SubViewport _subViewport;
        private Control _canvasDrawArea;
        private bool _showAlphaMask = false;
        private ImageTexture _checkerboardTexture;

        // Subsystems
        private SkinLayerManager _layerManager;
        private MeshPainter3D _painter;
        private HeroMeshHierarchy _meshHierarchy;
        private FloatingBrushPaletteUI _brushPalette;

        // Canvas Navigation State
        private Vector2 _pan = Vector2.Zero;
        private float _zoom = 1.0f;
        private bool _isPanning = false;
        private bool _isPainting = false;
        private Vector2 _lastAtlasPx = Vector2.Zero;
        private Vector2 _hoverMousePos = new Vector2(-9999, -9999);
        private Rect2I _totalStrokeDirtyRect = default;
        private Vector2 _cloneDragStartTargetPx = Vector2.Zero;
        private Vector2 _cloneDragStartSourcePx = Vector2.Zero;

        // Advanced Selection State (Rectangular, Lasso, Polygonal)
        private bool _isSelecting = false;
        private Vector2 _selectionStartAtlasPx = Vector2.Zero;
        private Vector2 _selectionCurrentAtlasPx = Vector2.Zero;
        private readonly List<Vector2> _lassoPoints = new();
        private readonly List<Vector2> _polyPoints = new();
        private Vector2 _polyCurrentAtlasPx = Vector2.Zero;
        private bool _isBuildingPoly = false;

        // UV Wireframe Cache & Mode (Default: Outlines to preserve performance)
        private WireframeDisplayMode _wireframeMode = WireframeDisplayMode.Outlines;
        private float _wireframeOpacity = 0.5f;
        private bool _showBaseTexture = true;
        private Vector2[] _cachedBoundaryPoints = null;
        private Vector2[] _cachedAllWirePoints = null;
        private Rect2 _cachedSubmeshAtlasRect = default;
        private bool _hasSubmeshRect = false;

        private readonly record struct EdgeKey(int X1, int Y1, int X2, int Y2);

        [Export] public float MinPanelWidth { get; set; } = 180f;
        [Export] public float MaxPanelWidth { get; set; } = 850f;
        [Export] public float DefaultPanelWidth { get; set; } = 500f;

        private float _currentPanelWidth = 500f;
        private bool _isResizingWidth = false;
        private float _dragStartMouseX = 0f;
        private float _dragStartWidth = 0f;
        private Control _resizeGrip = null;
        private bool _isGripHovered = false;

        public bool IsResizingWidth => _isResizingWidth;

        private TextureRect _baseTextureRect = null;
        private Button _btnResetParticle = null;
        private ShaderMaterial _baseTextureMat = null;
        private TextureRect _paintOverlayRect = null;
        private ShaderMaterial _paintOverlayMat = null;
        private ColorRect _selectionOverlayRect = null;
        private ShaderMaterial _selectionOverlayMat = null;
        private Control _wireframeOverlay = null;
        private Control _cursorOverlay = null;
        private ulong _lastCanvasRedrawMs = 0;
        private ulong _lastStrokeRecompositeMs = 0;
        private ulong _lastShapePreviewMs = 0;

        private bool _hasInitialFit = false;
        private Vector2 _lastDrawAreaSize = Vector2.Zero;

        public override void _Ready()
        {
            _currentPanelWidth = Mathf.Clamp(DefaultPanelWidth, MinPanelWidth, MaxPanelWidth);
            CustomMinimumSize = new Vector2(_currentPanelWidth, 0);
            SizeFlagsHorizontal = SizeFlags.Fill;
            LinkControls();
            ConnectEvents();
            SetupResizeGrip();
            CallDeferred(nameof(EnforcePanelWidthLimits));
        }

        private void SetupResizeGrip()
        {
            _resizeGrip = new Control
            {
                Name = "UVCanvasResizeGrip",
                MouseFilter = Control.MouseFilterEnum.Stop,
                MouseDefaultCursorShape = Control.CursorShape.Hsize,
                ZIndex = 25,
                TopLevel = true,
                Visible = Visible
            };

            _resizeGrip.MouseEntered += () =>
            {
                _isGripHovered = true;
                _resizeGrip?.QueueRedraw();
            };

            _resizeGrip.MouseExited += () =>
            {
                _isGripHovered = false;
                _resizeGrip?.QueueRedraw();
            };

            _resizeGrip.GuiInput += (ev) =>
            {
                if (ev is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left && mb.Pressed)
                {
                    StartResizing(mb.GlobalPosition.X);
                    _resizeGrip?.QueueRedraw();
                    _resizeGrip?.AcceptEvent();
                }
            };

            _resizeGrip.Draw += () =>
            {
                if (!Visible || _resizeGrip == null) return;
                bool active = _isResizingWidth || _isGripHovered;
                if (active)
                {
                    float x = _resizeGrip.Size.X * 0.5f;
                    Color barColor = _isResizingWidth
                        ? new Color(0.9f, 0.7f, 0.25f, 0.95f)
                        : new Color(0.45f, 0.68f, 0.98f, 0.85f);
                    _resizeGrip.DrawLine(new Vector2(x, 0), new Vector2(x, _resizeGrip.Size.Y), barColor, 2f);
                }
            };

            AddChild(_resizeGrip);
        }

        public void StartResizing(float globalMouseX)
        {
            _isResizingWidth = true;
            _dragStartMouseX = globalMouseX;
            _dragStartWidth = Size.X > 0 ? Size.X : _currentPanelWidth;
        }

        public override void _Input(InputEvent @event)
        {
            if (_isResizingWidth)
            {
                if (@event is InputEventMouseMotion mm)
                {
                    float delta = mm.GlobalPosition.X - _dragStartMouseX;
                    float newWidth = Mathf.Clamp(_dragStartWidth + delta, MinPanelWidth, MaxPanelWidth);
                    SetPanelWidth(newWidth);
                    GetViewport().SetInputAsHandled();
                }
                else if (@event is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left && !mb.Pressed)
                {
                    _isResizingWidth = false;
                    _resizeGrip?.QueueRedraw();
                    GetViewport().SetInputAsHandled();
                }
            }
        }

        public override void _Process(double delta)
        {
            base._Process(delta);
            if (_resizeGrip != null && Visible)
            {
                UpdateGripTransform();
            }
        }

        private void UpdateGripTransform()
        {
            if (_resizeGrip == null || !IsInsideTree()) return;
            if (!Visible)
            {
                if (_resizeGrip.Visible) _resizeGrip.Visible = false;
                return;
            }

            if (!_resizeGrip.Visible) _resizeGrip.Visible = true;

            Vector2 globalPos = GlobalPosition;
            Vector2 size = Size;
            _resizeGrip.GlobalPosition = new Vector2(globalPos.X + size.X - 5, globalPos.Y);
            _resizeGrip.Size = new Vector2(10, size.Y);
        }

        public void SetPanelWidth(float width)
        {
            _currentPanelWidth = Mathf.Clamp(width, MinPanelWidth, MaxPanelWidth);
            CustomMinimumSize = new Vector2(_currentPanelWidth, 0);

            if (GetParent() is SplitContainer splitParent)
            {
                int[] offsets = splitParent.SplitOffsets;
                if (offsets != null && offsets.Length >= 2)
                {
                    offsets[1] = (int)Mathf.Max(0, _currentPanelWidth - MinPanelWidth);
                    splitParent.SplitOffsets = offsets;
                }
            }

            UpdateGripTransform();
        }

        public void EnforcePanelWidthLimits()
        {
            _currentPanelWidth = Mathf.Clamp(_currentPanelWidth, MinPanelWidth, MaxPanelWidth);
            CustomMinimumSize = new Vector2(_currentPanelWidth, 0);
            SizeFlagsHorizontal = SizeFlags.Fill;

            if (GetParent() is SplitContainer splitParent)
            {
                int[] offsets = splitParent.SplitOffsets;
                if (offsets != null && offsets.Length >= 2)
                {
                    offsets[1] = (int)Mathf.Max(0, _currentPanelWidth - MinPanelWidth);
                    splitParent.SplitOffsets = offsets;
                }
            }

            UpdateGripTransform();
        }

        private void LinkControls()
        {
            _btnClose = GetNodeOrNull<Button>("VBoxContainer/Header/Margin/HeaderVBox/HBox/BtnClose")
                     ?? FindChild("BtnClose", true, false) as Button;

            _lblTitle = GetNodeOrNull<Label>("VBoxContainer/Header/Margin/HeaderVBox/HBox/TitleLabel")
                     ?? FindChild("TitleLabel", true, false) as Label;

            _lblResolution = GetNodeOrNull<Label>("VBoxContainer/Header/Margin/HeaderVBox/HBox/ResolutionBadge")
                          ?? FindChild("ResolutionBadge", true, false) as Label;

            _btnResetZoom = GetNodeOrNull<Button>("VBoxContainer/Header/Margin/HeaderVBox/HBox/BtnResetZoom")
                         ?? FindChild("BtnResetZoom", true, false) as Button;

            _optBlendMode = GetNodeOrNull<OptionButton>("VBoxContainer/Header/Margin/HeaderVBox/ToolbarRow/OptBlendMode")
                         ?? FindChild("OptBlendMode", true, false) as OptionButton;
            if (_optBlendMode != null)
            {
                _optBlendMode.Clear();
                _optBlendMode.AddItem("Normal", 0);
                _optBlendMode.AddItem("Multiply", 1);
                _optBlendMode.AddItem("Screen", 2);
                _optBlendMode.AddItem("Overlay", 3);
                _optBlendMode.AddItem("Darken", 4);
                _optBlendMode.AddItem("Lighten", 5);
                _optBlendMode.AddItem("Color Dodge", 6);
                _optBlendMode.AddItem("Color (HSL)", 7);
                _optBlendMode.Select(0);

                _optBlendMode.ItemSelected += (idx) =>
                {
                    int mode = _optBlendMode.GetItemId((int)idx);
                    if (_painter != null) _painter.BlendMode = mode;
                    _layerManager?.SetOverlayBlendMode(mode);
                };
            }

            _btnBaseTex = GetNodeOrNull<Button>("VBoxContainer/Header/Margin/HeaderVBox/ToolbarRow/BtnBaseTex")
                       ?? FindChild("BtnBaseTex", true, false) as Button;

            var toolbarRow = _btnBaseTex?.GetParent() as HBoxContainer
                          ?? GetNodeOrNull<HBoxContainer>("VBoxContainer/Header/Margin/HeaderVBox/ToolbarRow")
                          ?? FindChild("ToolbarRow", true, false) as HBoxContainer;
            if (toolbarRow != null)
            {
                _btnAlphaPreview = toolbarRow.GetNodeOrNull<Button>("BtnAlphaPreview");
                if (_btnAlphaPreview == null)
                {
                    _btnAlphaPreview = new Button
                    {
                        Name = "BtnAlphaPreview",
                        Text = "Alpha",
                        ToggleMode = true,
                        ButtonPressed = _showAlphaMask,
                        TooltipText = "Alpha Preview / Show Alpha Mask (Black = Transparent A=0, White = Opaque A=1)",
                        CustomMinimumSize = new Vector2(54, 24),
                        ThemeTypeVariation = "ToolbarButton"
                    };
                    var alphaIcon = GD.Load<Texture2D>("res://assets/at-icons/checkerboard.svg");
                    if (alphaIcon != null)
                    {
                        _btnAlphaPreview.Icon = alphaIcon;
                        _btnAlphaPreview.ExpandIcon = true;
                        _btnAlphaPreview.AddThemeConstantOverride("icon_max_width", 14);
                    }
                    toolbarRow.AddChild(_btnAlphaPreview);
                    if (_btnBaseTex != null)
                    {
                        toolbarRow.MoveChild(_btnAlphaPreview, _btnBaseTex.GetIndex() + 1);
                    }
                }
            }

            _btnMesh = GetNodeOrNull<Button>("VBoxContainer/Header/Margin/HeaderVBox/ToolbarRow/BtnMesh")
                    ?? FindChild("BtnMesh", true, false) as Button;

            _btnOutline = GetNodeOrNull<Button>("VBoxContainer/Header/Margin/HeaderVBox/ToolbarRow/BtnOutline")
                       ?? FindChild("BtnOutline", true, false) as Button;

            _btnWireOpacity = GetNodeOrNull<Button>("VBoxContainer/Header/Margin/HeaderVBox/ToolbarRow/BtnWireOpacity")
                           ?? FindChild("BtnWireOpacity", true, false) as Button;

            var hBox = GetNodeOrNull<HBoxContainer>("VBoxContainer/Header/Margin/HeaderVBox/HBox")
                    ?? FindChild("HBox", true, false) as HBoxContainer;
            if (hBox != null)
            {
                _btnResetParticle = new Button
                {
                    Name = "BtnResetParticle",
                    Text = "Reset to Original",
                    TooltipText = "Reset particle texture to the original clean VPK texture",
                    Visible = false,
                    CustomMinimumSize = new Vector2(110, 24)
                };
                _btnResetParticle.Pressed += OnResetParticlePressed;
                hBox.AddChild(_btnResetParticle);
                if (_btnClose != null)
                {
                    hBox.MoveChild(_btnResetParticle, _btnClose.GetIndex());
                }
            }

            SetupBottomChannelBar();

            _viewportContainer = GetNodeOrNull<SubViewportContainer>("VBoxContainer/ViewportContainer")
                              ?? FindChild("ViewportContainer", true, false) as SubViewportContainer;
            if (_viewportContainer != null)
            {
                _viewportContainer.TextureFilter = TextureFilterEnum.Nearest;
            }

            _subViewport = GetNodeOrNull<SubViewport>("VBoxContainer/ViewportContainer/UVCanvasViewport")
                        ?? FindChild("UVCanvasViewport", true, false) as SubViewport;

            _canvasDrawArea = GetNodeOrNull<Control>("VBoxContainer/ViewportContainer/UVCanvasViewport/UVCanvasControl")
                           ?? FindChild("UVCanvasControl", true, false) as Control;
            if (_canvasDrawArea != null)
            {
                _canvasDrawArea.TextureFilter = TextureFilterEnum.Nearest;
            }

            if (_canvasDrawArea != null)
            {
                _baseTextureRect = _canvasDrawArea.GetNodeOrNull<TextureRect>("BaseTextureRect");
                if (_baseTextureRect == null)
                {
                    var oldBaseNode = _canvasDrawArea.GetNodeOrNull<Node>("BaseTextureRect");
                    if (oldBaseNode != null)
                    {
                        _canvasDrawArea.RemoveChild(oldBaseNode);
                        oldBaseNode.QueueFree();
                    }

                    _baseTextureRect = new TextureRect
                    {
                        Name = "BaseTextureRect",
                        MouseFilter = Control.MouseFilterEnum.Ignore,
                        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                        StretchMode = TextureRect.StretchModeEnum.Scale,
                        TextureFilter = TextureFilterEnum.Nearest,
                        Visible = false
                    };
                    _canvasDrawArea.AddChild(_baseTextureRect);
                    _canvasDrawArea.MoveChild(_baseTextureRect, 0);
                }
                _baseTextureRect.TextureFilter = TextureFilterEnum.Nearest;

                var baseShader = GD.Load<Shader>("res://assets/shaders/painter/uv_canvas_base.gdshader");
                if (baseShader != null)
                {
                    _baseTextureMat = new ShaderMaterial { Shader = baseShader };
                    _baseTextureRect.Material = _baseTextureMat;
                }

                _paintOverlayRect = _canvasDrawArea.GetNodeOrNull<TextureRect>("PaintOverlayRect");
                if (_paintOverlayRect == null)
                {
                    _paintOverlayRect = new TextureRect
                    {
                        Name = "PaintOverlayRect",
                        MouseFilter = Control.MouseFilterEnum.Ignore,
                        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                        StretchMode = TextureRect.StretchModeEnum.Scale,
                        TextureFilter = TextureFilterEnum.Nearest,
                        Visible = false
                    };
                    _canvasDrawArea.AddChild(_paintOverlayRect);
                }
                _paintOverlayRect.TextureFilter = TextureFilterEnum.Nearest;

                var paintShader = GD.Load<Shader>("res://assets/shaders/painter/uv_canvas_paint.gdshader");
                if (paintShader != null)
                {
                    _paintOverlayMat = new ShaderMaterial { Shader = paintShader };
                    _paintOverlayRect.Material = _paintOverlayMat;
                }

                _selectionOverlayRect = _canvasDrawArea.GetNodeOrNull<ColorRect>("SelectionOverlayRect");
                if (_selectionOverlayRect == null)
                {
                    _selectionOverlayRect = new ColorRect
                    {
                        Name = "SelectionOverlayRect",
                        MouseFilter = Control.MouseFilterEnum.Ignore,
                        Visible = false
                    };
                    _canvasDrawArea.AddChild(_selectionOverlayRect);
                }

                var shader = GD.Load<Shader>("res://assets/shaders/painter/uv_canvas_selection.gdshader");
                if (shader != null)
                {
                    _selectionOverlayMat = new ShaderMaterial { Shader = shader };
                    _selectionOverlayRect.Material = _selectionOverlayMat;
                }

                _wireframeOverlay = _canvasDrawArea.GetNodeOrNull<Control>("WireframeOverlay");
                if (_wireframeOverlay == null)
                {
                    _wireframeOverlay = new Control
                    {
                        Name = "WireframeOverlay",
                        MouseFilter = Control.MouseFilterEnum.Ignore,
                        LayoutMode = 1,
                        AnchorsPreset = (int)Control.LayoutPreset.FullRect
                    };
                    _wireframeOverlay.Draw += () => OnDrawWireframeOverlay(_wireframeOverlay);
                    _canvasDrawArea.AddChild(_wireframeOverlay);
                }

                _cursorOverlay = _canvasDrawArea.GetNodeOrNull<Control>("CursorOverlay");
                if (_cursorOverlay == null)
                {
                    _cursorOverlay = new Control
                    {
                        Name = "CursorOverlay",
                        MouseFilter = Control.MouseFilterEnum.Ignore,
                        LayoutMode = 1,
                        AnchorsPreset = (int)Control.LayoutPreset.FullRect
                    };
                    _cursorOverlay.Draw += () => OnDrawCursorOverlay(_cursorOverlay);
                    _canvasDrawArea.AddChild(_cursorOverlay);
                }
            }

            UpdateWireButtons();
            UpdateBaseTexButton();
        }

        private void ConnectEvents()
        {
            if (GetParent() is SplitContainer splitParent)
            {
                splitParent.Dragged += (offset) =>
                {
                    int[] offsets = splitParent.SplitOffsets;
                    if (offsets != null && offsets.Length >= 2)
                    {
                        float targetWidth = Mathf.Clamp(MinPanelWidth + offsets[1], MinPanelWidth, MaxPanelWidth);
                        _currentPanelWidth = targetWidth;
                        CustomMinimumSize = new Vector2(targetWidth, 0);
                        UpdateGripTransform();
                    }
                };
            }

            Resized += () =>
            {
                UpdateGripTransform();
            };

            if (_btnClose != null)
            {
                _btnClose.Pressed += () => SetVisibleState(false);
            }

            if (_btnResetZoom != null)
            {
                _btnResetZoom.Pressed += FitToView;
            }

            if (_btnBaseTex != null)
            {
                _btnBaseTex.Pressed += OnBaseTexButtonPressed;
            }

            if (_btnAlphaPreview != null)
            {
                _btnAlphaPreview.Pressed += OnAlphaPreviewButtonPressed;
                UpdateAlphaPreviewButton();
            }

            if (_btnMesh != null)
            {
                _btnMesh.Pressed += OnMeshButtonPressed;
            }

            if (_btnOutline != null)
            {
                _btnOutline.Pressed += OnOutlineButtonPressed;
            }

            if (_btnWireOpacity != null)
            {
                _btnWireOpacity.Pressed += CycleWireOpacity;
            }

            if (_canvasDrawArea != null)
            {
                _canvasDrawArea.Draw += () => OnDrawCanvas(_canvasDrawArea);
                _canvasDrawArea.GuiInput += (ev) => OnCanvasGuiInput(ev, _canvasDrawArea);
                _canvasDrawArea.MouseExited += () =>
                {
                    _hoverMousePos = new Vector2(-9999, -9999);
                    _wireframeOverlay?.QueueRedraw();
                    _canvasDrawArea.QueueRedraw();
                };
                _canvasDrawArea.Resized += () =>
                {
                    if (!_hasInitialFit)
                    {
                        FitToView();
                    }
                    else
                    {
                        Vector2 newSize = _canvasDrawArea.Size;
                        if (_lastDrawAreaSize.X > 0 && _lastDrawAreaSize.Y > 0 && newSize.X > 0 && newSize.Y > 0)
                        {
                            Vector2 delta = (newSize - _lastDrawAreaSize) * 0.5f;
                            _pan += delta;
                        }
                        _lastDrawAreaSize = newSize;
                        _wireframeOverlay?.QueueRedraw();
                        _canvasDrawArea.QueueRedraw();
                    }
                };
            }
        }

        public void Setup(SkinLayerManager layerManager, MeshPainter3D painter, HeroMeshHierarchy hierarchy, FloatingBrushPaletteUI palette)
        {
            // Unsubscribe previous
            if (_painter != null && _painter.ShapeTool != null)
            {
                _painter.ShapeTool.ShapeChanged -= QueueCanvasRedraw;
            }

            if (_layerManager != null)
            {
                _layerManager.StackChanged -= OnStackChanged;
                _layerManager.LayerSelected -= OnLayerSelected;
            }
            if (_meshHierarchy != null)
            {
                _meshHierarchy.TargetMeshChanged -= OnTargetMeshChanged;
                _meshHierarchy.HierarchyChanged -= OnHierarchyChanged;
            }
            if (_painter != null && _painter.MagicWandTool != null)
            {
                _painter.MagicWandTool.MaskUpdated -= OnMagicWandMaskUpdated;
            }
            if (_brushPalette != null)
            {
                _brushPalette.BlendModeChanged -= OnBrushPaletteBlendModeChanged;
            }

            _layerManager = layerManager;
            _painter = painter;
            _meshHierarchy = hierarchy;
            _brushPalette = palette;

            if (_brushPalette != null)
            {
                _brushPalette.BlendModeChanged += OnBrushPaletteBlendModeChanged;
            }

            if (_painter != null && _painter.MagicWandTool != null)
            {
                _painter.MagicWandTool.MaskUpdated += OnMagicWandMaskUpdated;
            }
            
            if (_painter != null && _painter.ShapeTool != null)
            {
                _painter.ShapeTool.ShapeChanged += QueueCanvasRedraw;
            }
            
            if (_painter != null)
            {
                _painter.StrokeStarted -= OnPainterStrokeStarted;
                _painter.StrokeStarted += OnPainterStrokeStarted;
                _painter.StrokeFinished -= OnPainterStrokeFinished;
                _painter.StrokeFinished += OnPainterStrokeFinished;
                if (_painter.ProjectionGizmo != null)
                {
                    _painter.ProjectionGizmo.GizmoChanged -= QueueCanvasRedraw;
                    _painter.ProjectionGizmo.GizmoChanged += QueueCanvasRedraw;
                }
            }

            if (_layerManager != null)
            {
                _layerManager.StackChanged += OnStackChanged;
                _layerManager.LayerSelected += OnLayerSelected;
                UpdateResolutionLabel();
            }

            if (_meshHierarchy != null)
            {
                _meshHierarchy.TargetMeshChanged += OnTargetMeshChanged;
                _meshHierarchy.HierarchyChanged += OnHierarchyChanged;
            }

            RebuildWireframe();
            CallDeferred(nameof(EnforcePanelWidthLimits));
            CallDeferred(nameof(FitToView));
        }

        private string _activeParticleTexturePath = null;
        public string ActiveParticleTexturePath => _activeParticleTexturePath;
        private Action<Image> _onParticleTextureUpdated = null;

        public void OpenParticleTexture(string vtexPath, ImageTexture texture, Action<Image> onTextureUpdated)
        {
            _activeParticleTexturePath = vtexPath;
            _onParticleTextureUpdated = onTextureUpdated;
            _layerManager ??= SkinLayerManager.Instance;

            if (_baseTextureRect != null)
            {
                _baseTextureRect.Visible = false;
                _baseTextureRect.Texture = texture;
                _baseTextureRect.Material = null;
            }

            if (_btnResetParticle != null)
            {
                _btnResetParticle.Visible = true;
            }
            if (_bottomChannelBar != null)
            {
                _bottomChannelBar.Visible = false;
            }

            if (_paintOverlayRect != null)
            {
                _paintOverlayRect.Material = null;
            }

            _layerManager?.SetupForStandaloneTexture("particle:" + vtexPath, texture);

            int pW = texture?.GetWidth() ?? 512;
            int pH = texture?.GetHeight() ?? 512;
            _painter?.MagicWandTool?.SelectionMask?.EnsureBuffer(pW, pH);

            SetVisibleState(true);
            UpdateResolutionLabel();
            RebuildWireframe();
            FitToView();
        }

        public void CloseParticleTextureMode()
        {
            _activeParticleTexturePath = null;
            _onParticleTextureUpdated = null;
            if (_btnResetParticle != null)
            {
                _btnResetParticle.Visible = false;
            }
            RefreshChannelBarFromLayerManager();
            if (_baseTextureRect != null && _baseTextureMat != null)
            {
                _baseTextureRect.Material = _baseTextureMat;
            }
            if (_paintOverlayRect != null && _paintOverlayMat != null)
            {
                _paintOverlayRect.Material = _paintOverlayMat;
            }
            UpdateResolutionLabel();
            RebuildWireframe();
            FitToView();
            QueueCanvasRedraw();
        }

        private void OnResetParticlePressed()
        {
            if (string.IsNullOrEmpty(_activeParticleTexturePath)) return;
            _layerManager?.ResetStandaloneToOriginalVpkTexture();
            var baked = _layerManager?.BakeCompositeImage();
            if (baked != null && _onParticleTextureUpdated != null)
            {
                _onParticleTextureUpdated.Invoke(baked);
            }
            QueueCanvasRedraw();
            _cursorOverlay?.QueueRedraw();
        }

        private void OnPainterStrokeStarted()
        {
            QueueCanvasRedraw();
        }

        private void OnPainterStrokeFinished()
        {
            QueueCanvasRedraw();
            if (_onParticleTextureUpdated != null && _layerManager != null)
            {
                var baked = _layerManager.BakeCompositeImage();
                if (baked != null)
                {
                    _onParticleTextureUpdated.Invoke(baked);
                }
            }
        }

        private void OnMagicWandMaskUpdated(bool hasActiveMask)
        {
            if (_selectionOverlayRect != null)
            {
                bool hasSelection = _painter?.MagicWandTool != null && _painter.MagicWandTool.HasSelection;
                bool showPattern = _painter?.MagicWandTool != null && _painter.MagicWandTool.UseSelectionMask;
                _selectionOverlayRect.Visible = hasSelection;
                if (_selectionOverlayMat != null)
                {
                    _selectionOverlayMat.SetShaderParameter("show_stencil_pattern", showPattern);
                }
            }
            _canvasDrawArea?.QueueRedraw();
        }

        public void SetPaintActive(bool active)
        {
            SetVisibleState(active);
        }

        public void SetVisibleState(bool isVisible)
        {
            if (isVisible)
            {
                var studioUI = GetTree()?.Root?.FindChild("UIRoot", true, false) as StudioUIManager
                            ?? GetTree()?.Root?.FindChild("StudioUIManager", true, false) as StudioUIManager;
                if (studioUI != null && studioUI.CurrentTabIndex != 8)
                {
                    // 2D UV canvas dock strictly lives inside the Painter tab (tab 8)
                    Visible = false;
                    if (_resizeGrip != null) _resizeGrip.Visible = false;
                    EmitSignal(SignalName.VisibilityToggled, false);
                    return;
                }
            }

            Visible = isVisible;
            if (_resizeGrip != null)
            {
                _resizeGrip.Visible = isVisible;
                if (isVisible) UpdateGripTransform();
            }
          if (isVisible)
            {
                if (_layerManager != null && !_layerManager.IsStandaloneTextureMode)
                {
                    _layerManager.EnsureCpuSynced();
                    _layerManager.RecompositeGpuLayers();
                    if (!_layerManager.HasPopulatedBaseAtlasBuffer)
                    {
                        _layerManager.RebuildBaseAtlasBuffer();
                    }
                }
                else
                {
                    _layerManager?.UpdateStandaloneComposite();
                }
                EnforcePanelWidthLimits();
                CallDeferred(nameof(EnforcePanelWidthLimits));
                RebuildWireframe();
                UpdateResolutionLabel();
                if (!_hasInitialFit)
                {
                    CallDeferred(nameof(FitToView));
                }
                _canvasDrawArea?.QueueRedraw();
            }

            EmitSignal(SignalName.VisibilityToggled, isVisible);
        }

        public void ToggleVisibility()
        {
            SetVisibleState(!Visible);
        }

        private void OnMeshButtonPressed()
        {
            if (_wireframeMode == WireframeDisplayMode.FullMesh)
            {
                // Clicking active mesh button toggles it off
                _wireframeMode = WireframeDisplayMode.Off;
            }
            else
            {
                _wireframeMode = WireframeDisplayMode.FullMesh;
            }
            UpdateWireButtons();
            _canvasDrawArea?.QueueRedraw();
        }

        private void OnOutlineButtonPressed()
        {
            if (_wireframeMode == WireframeDisplayMode.Outlines)
            {
                // Clicking active outline button toggles it off
                _wireframeMode = WireframeDisplayMode.Off;
            }
            else
            {
                _wireframeMode = WireframeDisplayMode.Outlines;
            }
            UpdateWireButtons();
            _canvasDrawArea?.QueueRedraw();
        }

        private void CycleWireOpacity()
        {
            if (_wireframeOpacity <= 0.35f) _wireframeOpacity = 0.6f;
            else if (_wireframeOpacity <= 0.65f) _wireframeOpacity = 1.0f;
            else _wireframeOpacity = 0.3f;

            UpdateWireButtons();
            _canvasDrawArea?.QueueRedraw();
        }

        private void OnBaseTexButtonPressed()
        {
            _showBaseTexture = _btnBaseTex?.ButtonPressed ?? true;
            UpdateBaseTexButton();
            if (_showBaseTexture && _layerManager != null && !_layerManager.HasPopulatedBaseAtlasBuffer)
            {
                _layerManager.RebuildBaseAtlasBuffer();
            }
            _canvasDrawArea?.QueueRedraw();
        }

        private void UpdateBaseTexButton()
        {
            if (_btnBaseTex != null)
            {
                _btnBaseTex.ButtonPressed = _showBaseTexture;
                _btnBaseTex.Modulate = _showBaseTexture ? new Color(1.0f, 0.88f, 0.45f, 1.0f) : new Color(0.75f, 0.78f, 0.85f, 0.8f);
            }
        }

        private void OnAlphaPreviewButtonPressed()
        {
            _showAlphaMask = _btnAlphaPreview?.ButtonPressed ?? false;
            UpdateAlphaPreviewButton();
            _baseTextureMat?.SetShaderParameter("show_alpha_mask", _showAlphaMask);
            _paintOverlayMat?.SetShaderParameter("show_alpha_mask", _showAlphaMask);
            _canvasDrawArea?.QueueRedraw();
        }

        private void UpdateAlphaPreviewButton()
        {
            if (_btnAlphaPreview != null)
            {
                _btnAlphaPreview.ButtonPressed = _showAlphaMask;
                _btnAlphaPreview.Modulate = _showAlphaMask ? new Color(1.0f, 0.88f, 0.45f, 1.0f) : new Color(0.75f, 0.78f, 0.85f, 0.8f);
            }
        }

        private ImageTexture EnsureCheckerboardTexture()
        {
            if (_checkerboardTexture != null && GodotObject.IsInstanceValid(_checkerboardTexture))
                return _checkerboardTexture;

            const int tileSize = 12;
            const int texSize = tileSize * 2;
            var img = Image.CreateEmpty(texSize, texSize, false, Image.Format.Rgba8);
            Color dark = new Color(0.11f, 0.13f, 0.16f, 1.0f);
            Color light = new Color(0.16f, 0.19f, 0.23f, 1.0f);
            for (int y = 0; y < texSize; y++)
            {
                bool yOdd = (y / tileSize) % 2 == 1;
                for (int x = 0; x < texSize; x++)
                {
                    bool xOdd = (x / tileSize) % 2 == 1;
                    img.SetPixel(x, y, (xOdd ^ yOdd) ? light : dark);
                }
            }
            _checkerboardTexture = ImageTexture.CreateFromImage(img);
            return _checkerboardTexture;
        }

        private void UpdateWireButtons()
        {
            if (_btnMesh != null)
            {
                bool isMesh = (_wireframeMode == WireframeDisplayMode.FullMesh);
                _btnMesh.ButtonPressed = isMesh;
                _btnMesh.Modulate = isMesh ? new Color(1.0f, 0.88f, 0.45f, 1.0f) : new Color(0.75f, 0.78f, 0.85f, 0.8f);
            }

            if (_btnOutline != null)
            {
                bool isOutline = (_wireframeMode == WireframeDisplayMode.Outlines);
                _btnOutline.ButtonPressed = isOutline;
                _btnOutline.Modulate = isOutline ? new Color(1.0f, 0.88f, 0.45f, 1.0f) : new Color(0.75f, 0.78f, 0.85f, 0.8f);
            }

            if (_btnWireOpacity != null)
            {
                int pct = Mathf.RoundToInt(_wireframeOpacity * 100);
                _btnWireOpacity.Text = $"{pct}%";
                _btnWireOpacity.Visible = (_wireframeMode != WireframeDisplayMode.Off);
            }
        }

        private void OnLayerSelected(int _index)
        {
            SyncBlendModeDropdownFromLayerManager();
            _brushPalette?.UpdateUndoRedoState(_layerManager?.CanUndo ?? false, _layerManager?.CanRedo ?? false);
            QueueCanvasRedraw();
        }

        private void SyncBlendModeDropdownFromLayerManager()
        {
            if (_optBlendMode != null && _layerManager?.ActiveLayer != null)
            {
                int bMode = (int)_layerManager.ActiveLayer.BlendMode;
                if (bMode >= 0 && bMode < _optBlendMode.ItemCount)
                {
                    _optBlendMode.Select(bMode);
                }
            }
        }

        private void OnStackChanged()
        {
            UpdateResolutionLabel();
            SyncBlendModeDropdownFromLayerManager();
            if (_onParticleTextureUpdated != null && _layerManager != null &&
                !string.IsNullOrEmpty(_activeParticleTexturePath) && _layerManager.HasPaintStrokes())
            {
                var baked = _layerManager.BakeCompositeImage();
                if (baked != null)
                {
                    _onParticleTextureUpdated.Invoke(baked);
             }
         }
            _brushPalette?.UpdateUndoRedoState(_layerManager?.CanUndo ?? false, _layerManager?.CanRedo ?? false);
            _canvasDrawArea?.QueueRedraw();
        }

        private void OnBrushPaletteBlendModeChanged(int mode)
        {
            if (_optBlendMode != null && mode >= 0 && mode < _optBlendMode.ItemCount)
            {
                _optBlendMode.Select(mode);
            }
        }

        private void OnTargetMeshChanged(MeshInstance3D mesh, int surfaceIndex)
        {
            _activeParticleTexturePath = null;
            _onParticleTextureUpdated = null;
            if (_btnResetParticle != null)
            {
                _btnResetParticle.Visible = false;
            }
            RefreshChannelBarFromLayerManager();
            UpdateResolutionLabel();
            RebuildWireframe();
            FitToView();
            _canvasDrawArea?.QueueRedraw();
        }

        private void OnHierarchyChanged()
        {
            RebuildWireframe();
            _canvasDrawArea?.QueueRedraw();
        }

        public void UpdateResolutionLabel()
        {
            if (_lblResolution != null && _layerManager != null)
            {
                _lblResolution.Text = $"{_layerManager.CanvasSize.X}x{_layerManager.CanvasSize.Y}";
            }
        }

        public void RebuildWireframe()
        {
            _cachedBoundaryPoints = null;
            _cachedAllWirePoints = null;
            _hasSubmeshRect = false;

            if (!string.IsNullOrEmpty(_activeParticleTexturePath)) return;

            if (_meshHierarchy == null) return;
            var active = _meshHierarchy.ActiveTarget;
            if (active == null || active.Mesh == null || !GodotObject.IsInstanceValid(active.Mesh)) return;

            var mesh = active.Mesh.Mesh;
            if (mesh == null) return;

            int surfaceIdx = active.SurfaceIndex;
            if (surfaceIdx < 0 || surfaceIdx >= mesh.GetSurfaceCount()) surfaceIdx = 0;

            // Retrieve atlas layout transform (1:1 dedicated submesh atlas)
            int atlasW = _layerManager?.CanvasSize.X ?? 2048;
            int atlasH = _layerManager?.CanvasSize.Y ?? 2048;
            _cachedSubmeshAtlasRect = new Rect2(0, 0, atlasW, atlasH);
            _hasSubmeshRect = true;

            var arrays = mesh.SurfaceGetArrays(surfaceIdx);
            if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.TexUV) return;

            var uvs = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            if (uvs == null || uvs.Length == 0) return;

            var verts = arrays.Count > (int)Mesh.ArrayType.Vertex
                ? arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array()
                : null;
            var indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();

            bool hasVerts = verts != null && verts.Length == uvs.Length;
            int triCount = (indices != null && indices.Length >= 3) ? indices.Length / 3 : uvs.Length / 3;

            // Pass 1: Collect candidate triangles and measure median UV-per-3D-meter density so we can
            // reject whole seam-bridging / degenerate cross-island triangles cleanly (instead of dropping
            // individual edges > 0.35 and leaving orphaned chords between separate UV islands).
            var candidateTris = new List<(Vector2 Uv0, Vector2 Uv1, Vector2 Uv2, float D3d01, float D3d12, float D3d20)>(triCount);
            var edgeDensities = hasVerts ? new List<float>(Math.Min(triCount * 3, 4096)) : null;
            int densitySampleStride = Math.Max(1, triCount / 1200);

            for (int t = 0; t < triCount; t++)
            {
                int i0 = (indices != null && indices.Length >= 3) ? indices[t * 3] : t * 3;
                int i1 = (indices != null && indices.Length >= 3) ? indices[t * 3 + 1] : t * 3 + 1;
                int i2 = (indices != null && indices.Length >= 3) ? indices[t * 3 + 2] : t * 3 + 2;
                if (i0 < 0 || i1 < 0 || i2 < 0 || i0 >= uvs.Length || i1 >= uvs.Length || i2 >= uvs.Length) continue;

                Vector2 uv0 = uvs[i0];
                Vector2 uv1 = uvs[i1];
                Vector2 uv2 = uvs[i2];
                MeshRaycaster.WrapTriangleUvsToUnitSquare(ref uv0, ref uv1, ref uv2);

                // Reject the ENTIRE triangle if any edge jumps across the atlas (> 0.35 UV units)
                if (Mathf.Abs(uv0.X - uv1.X) > 0.35f || Mathf.Abs(uv0.Y - uv1.Y) > 0.35f ||
                    Mathf.Abs(uv1.X - uv2.X) > 0.35f || Mathf.Abs(uv1.Y - uv2.Y) > 0.35f ||
                    Mathf.Abs(uv2.X - uv0.X) > 0.35f || Mathf.Abs(uv2.Y - uv0.Y) > 0.35f)
                {
                    continue;
                }

                float d3d01 = hasVerts ? verts[i0].DistanceTo(verts[i1]) : -1f;
                float d3d12 = hasVerts ? verts[i1].DistanceTo(verts[i2]) : -1f;
                float d3d20 = hasVerts ? verts[i2].DistanceTo(verts[i0]) : -1f;

                if (hasVerts && (t % densitySampleStride == 0))
                {
                    float duv01 = uv0.DistanceTo(uv1);
                    float duv12 = uv1.DistanceTo(uv2);
                    float duv20 = uv2.DistanceTo(uv0);
                    if (d3d01 > 1e-4f && duv01 > 1e-5f) edgeDensities.Add(duv01 / d3d01);
                    if (d3d12 > 1e-4f && duv12 > 1e-5f) edgeDensities.Add(duv12 / d3d12);
                    if (d3d20 > 1e-4f && duv20 > 1e-5f) edgeDensities.Add(duv20 / d3d20);
                }

                candidateTris.Add((uv0, uv1, uv2, d3d01, d3d12, d3d20));
            }

            float medianUvDensity = 0f;
            if (edgeDensities != null && edgeDensities.Count >= 8)
            {
                edgeDensities.Sort();
                medianUvDensity = edgeDensities[edgeDensities.Count / 2];
            }

            bool IsSeamBridgingEdge(float dUv, float d3d)
            {
                if (!hasVerts || d3d < 0f) return false;
                // Coincident 3D vertices separated in UV space = UV seam weld artifact
                if (d3d < 1e-4f && dUv > 0.02f) return true;
                // Extreme UV-to-3D stretch (> 8x mesh median density and > 4% atlas width) = cross-island chord
                if (medianUvDensity > 1e-4f && d3d > 1e-5f && dUv > 0.04f && (dUv / d3d) > medianUvDensity * 8.0f)
                    return true;
                return false;
            }

            var edgeCounts = new Dictionary<EdgeKey, int>();
            var edgeCoords = new Dictionary<EdgeKey, (Vector2 p1, Vector2 p2)>();

            void AddCleanEdge(Vector2 uv1, Vector2 uv2)
            {
                // Quantize UV coordinates (1/8192) to match shared triangle edges
                int qx1 = Mathf.RoundToInt(uv1.X * 8192.0f);
                int qy1 = Mathf.RoundToInt(uv1.Y * 8192.0f);
                int qx2 = Mathf.RoundToInt(uv2.X * 8192.0f);
                int qy2 = Mathf.RoundToInt(uv2.Y * 8192.0f);

                if (qx1 == qx2 && qy1 == qy2) return;

                if (qx1 > qx2 || (qx1 == qx2 && qy1 > qy2))
                {
                    int tx = qx1; int ty = qy1;
                    qx1 = qx2; qy1 = qy2;
                    qx2 = tx; qy2 = ty;
                }

                var key = new EdgeKey(qx1, qy1, qx2, qy2);
                if (edgeCounts.TryGetValue(key, out int count))
                {
                    edgeCounts[key] = count + 1;
                }
                else
                {
                    edgeCounts[key] = 1;
                    Vector2 p1 = new Vector2(uv1.X * atlasW, uv1.Y * atlasH);
                    Vector2 p2 = new Vector2(uv2.X * atlasW, uv2.Y * atlasH);
                    edgeCoords[key] = (p1, p2);
                }
            }

            // Pass 2: Emit all 3 edges only for triangles free of UV-seam bridging artifacts
            foreach (var tri in candidateTris)
            {
                float duv01 = tri.Uv0.DistanceTo(tri.Uv1);
                float duv12 = tri.Uv1.DistanceTo(tri.Uv2);
                float duv20 = tri.Uv2.DistanceTo(tri.Uv0);
                if (IsSeamBridgingEdge(duv01, tri.D3d01) ||
                    IsSeamBridgingEdge(duv12, tri.D3d12) ||
                    IsSeamBridgingEdge(duv20, tri.D3d20))
                {
                    continue;
                }
                AddCleanEdge(tri.Uv0, tri.Uv1);
                AddCleanEdge(tri.Uv1, tri.Uv2);
                AddCleanEdge(tri.Uv2, tri.Uv0);
            }

            var allPoints = new List<Vector2>(edgeCoords.Count * 2);
            var boundaryPoints = new List<Vector2>();

            foreach (var kvp in edgeCoords)
            {
                var key = kvp.Key;
                var (p1, p2) = kvp.Value;
                allPoints.Add(p1);
                allPoints.Add(p2);

                if (edgeCounts[key] == 1)
                {
                    // Boundary edge of a UV island
                    boundaryPoints.Add(p1);
                    boundaryPoints.Add(p2);
                }
            }

            _cachedAllWirePoints = allPoints.Count >= 2 ? allPoints.ToArray() : null;
            _cachedBoundaryPoints = boundaryPoints.Count >= 2 ? boundaryPoints.ToArray() : null;
        }

        private static ArrayMesh BuildLineMesh(List<Vector2> points)
        {
            if (points == null || points.Count < 2) return null;

            var meshArrays = new Godot.Collections.Array();
            meshArrays.Resize((int)Mesh.ArrayType.Max);

            Vector3[] verts = new Vector3[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                verts[i] = new Vector3(points[i].X, points[i].Y, 0.0f);
            }
            meshArrays[(int)Mesh.ArrayType.Vertex] = verts;

            var arrayMesh = new ArrayMesh();
            arrayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Lines, meshArrays);
            return arrayMesh;
        }

        private void OnDrawCanvas(Control canvas)
        {
            var canvasSize = _layerManager?.CanvasSize ?? new Vector2I(2048, 2048);
            int atlasW = canvasSize.X > 0 ? canvasSize.X : 2048;
            int atlasH = canvasSize.Y > 0 ? canvasSize.Y : 2048;

            // 1. Background fill
            canvas.DrawRect(new Rect2(Vector2.Zero, canvas.Size), new Color(0.06f, 0.07f, 0.09f, 1.0f));

            // 2. Atlas bounds backdrop (subtle transparency checkerboard when BASE is visible)
            Rect2 atlasScreenRect = new Rect2(_pan, new Vector2(atlasW * _zoom, atlasH * _zoom));
            if (_showBaseTexture)
            {
                var checkerTex = EnsureCheckerboardTexture();
                if (checkerTex != null)
                {
                    canvas.DrawTextureRect(checkerTex, atlasScreenRect, tile: true);
                }
                else
                {
                    canvas.DrawRect(atlasScreenRect, new Color(0.12f, 0.14f, 0.18f, 1.0f));
                }
            }
            else
            {
                canvas.DrawRect(atlasScreenRect, new Color(0.12f, 0.14f, 0.18f, 1.0f));
            }

            // 3. Update base diffuse texture shader (supports transparency checkerboard & alpha mask preview)
            var baseTex = _layerManager?.GetBaseTextureResource();
            if (_baseTextureRect != null)
            {
                bool isStandalone = !string.IsNullOrEmpty(_activeParticleTexturePath);
                bool showBase = !isStandalone && _showBaseTexture && baseTex != null && GodotObject.IsInstanceValid(baseTex);
                _baseTextureRect.Visible = showBase;
                if (showBase)
                {
                    _baseTextureRect.Position = _pan;
                    _baseTextureRect.Scale = new Vector2(_zoom, _zoom);
                    _baseTextureRect.Size = new Vector2(atlasW, atlasH);
                    _baseTextureRect.TextureFilter = TextureFilterEnum.Nearest;
                    _baseTextureRect.Texture = baseTex;
                    if (!isStandalone)
                    {
                        if (_baseTextureRect.Material != _baseTextureMat && _baseTextureMat != null)
                        {
                            _baseTextureRect.Material = _baseTextureMat;
                        }
                        // In Source 2 Deadlock, g_tColor.a often stores Metalness (0 on non-metallic cloth/plastics)
                        // rather than transparency. Only preview base alpha transparency in the 2D canvas when
                        // alpha transparency / base-alpha erasing is explicitly active; otherwise render opaque RGB.
                        bool previewAlpha = _layerManager != null && (_layerManager.EnableAlphaTransparency || _layerManager.HasBaseAlphaEdits);
                        _baseTextureMat?.SetShaderParameter("texture_base", baseTex);
                        _baseTextureMat?.SetShaderParameter("show_alpha_mask", _showAlphaMask);
                        _baseTextureMat?.SetShaderParameter("preview_transparency", previewAlpha);
                    }
                    else
                    {
                        _baseTextureRect.Material = null;
                    }
                }
            }

            // 4. Update GPU composited atlas texture (paint overlay) — bind live active/below/above Texture2DRDs so 3D strokes stream in real time
            if (_paintOverlayRect != null)
            {
                bool isStandalone = !string.IsNullOrEmpty(_activeParticleTexturePath);
                if (!isStandalone && _layerManager != null && _layerManager.TryGetLiveCanvasTextures(
                        out var belowTex, out var activeTex, out var aboveTex, out var liveBaseTex, out var fallbackAtlasTex))
                {
                    var displayTex = activeTex ?? belowTex ?? aboveTex ?? fallbackAtlasTex ?? liveBaseTex;
                    bool showAtlas = displayTex != null && GodotObject.IsInstanceValid(displayTex);
                    _paintOverlayRect.Visible = showAtlas;
                    if (showAtlas)
                    {
                        _paintOverlayRect.Position = _pan;
                        _paintOverlayRect.Scale = new Vector2(_zoom, _zoom);
                        _paintOverlayRect.Size = new Vector2(atlasW, atlasH);
                        _paintOverlayRect.TextureFilter = TextureFilterEnum.Nearest;
                        _paintOverlayRect.Texture = displayTex;

                        if (_paintOverlayRect.Material != _paintOverlayMat && _paintOverlayMat != null)
                        {
                            _paintOverlayRect.Material = _paintOverlayMat;
                        }
                        if (_paintOverlayMat != null)
                        {
                            var activeLayer = _layerManager.ActiveLayer;
                            bool activeVisible = !_layerManager.IsBaseTextureActive && (activeLayer?.IsVisible ?? true);
                            bool baseHasExplicitAlpha = _layerManager.EnableAlphaTransparency || _layerManager.HasBaseAlphaEdits;
                            bool clipActive = ((_layerManager.PreserveBaseAlpha && baseHasExplicitAlpha) || (!_layerManager.IsBaseTextureActive && (activeLayer?.ClipToBaseAlpha ?? false))) && liveBaseTex != null;
                            _paintOverlayMat.SetShaderParameter("show_alpha_mask", _showAlphaMask);
                            _paintOverlayMat.SetShaderParameter("use_live_layers", true);
                            _paintOverlayMat.SetShaderParameter("below_texture", belowTex);
                            _paintOverlayMat.SetShaderParameter("active_layer_texture", activeTex);
                            _paintOverlayMat.SetShaderParameter("above_texture", aboveTex);
                            _paintOverlayMat.SetShaderParameter("base_atlas_texture", liveBaseTex);
                            _paintOverlayMat.SetShaderParameter("has_base_atlas_texture", liveBaseTex != null);
                            _paintOverlayMat.SetShaderParameter("active_layer_visible", activeVisible);
                            _paintOverlayMat.SetShaderParameter("active_layer_opacity", activeLayer?.Opacity ?? 1.0f);
                            _paintOverlayMat.SetShaderParameter("blend_mode", (int)(activeLayer?.BlendMode ?? LayerBlendMode.Normal));
                            _paintOverlayMat.SetShaderParameter("clip_active_to_base_alpha", clipActive);
                        }
                    }
                }
                else
                {
                    var atlasTex = _layerManager?.GetAtlasTextureResource();
                    bool showAtlas = atlasTex != null && GodotObject.IsInstanceValid(atlasTex);
                    _paintOverlayRect.Visible = showAtlas;
                    if (showAtlas)
                    {
                        _paintOverlayRect.Position = _pan;
                        _paintOverlayRect.Scale = new Vector2(_zoom, _zoom);
                        _paintOverlayRect.Size = new Vector2(atlasW, atlasH);
                        _paintOverlayRect.TextureFilter = TextureFilterEnum.Nearest;
                        _paintOverlayRect.Texture = atlasTex;
                        if (!isStandalone)
                        {
                            if (_paintOverlayRect.Material != _paintOverlayMat && _paintOverlayMat != null)
                            {
                                _paintOverlayRect.Material = _paintOverlayMat;
                            }
                            if (_paintOverlayMat != null)
                            {
                                _paintOverlayMat.SetShaderParameter("use_live_layers", false);
                                _paintOverlayMat.SetShaderParameter("show_alpha_mask", _showAlphaMask);
                            }
                        }
                        else
                        {
                            _paintOverlayRect.Material = null;
                        }
                    }
                }
            }

            // 4b. Update and position Magic Wand selection overlay (marching ants + protective stencil)
            if (_selectionOverlayRect != null)
            {
                bool hasSelection = _painter?.MagicWandTool != null && _painter.MagicWandTool.HasSelection;
                bool showPattern = _painter?.MagicWandTool != null && _painter.MagicWandTool.UseSelectionMask;
                _selectionOverlayRect.Visible = hasSelection;
                if (hasSelection)
                {
                    _selectionOverlayRect.Position = _pan;
                    _selectionOverlayRect.Scale = new Vector2(_zoom, _zoom);
                    _selectionOverlayRect.Size = new Vector2(atlasW, atlasH);

                    if (_selectionOverlayMat != null)
                    {
                        var maskTex = _painter.MagicWandTool.MaskTextureResource;
                        _selectionOverlayMat.SetShaderParameter("selection_mask", maskTex);
                        _selectionOverlayMat.SetShaderParameter("atlas_size", new Vector2(atlasW, atlasH));
                        _selectionOverlayMat.SetShaderParameter("has_submesh_rect", _hasSubmeshRect);
                        _selectionOverlayMat.SetShaderParameter("show_stencil_pattern", showPattern);
                        if (_hasSubmeshRect)
                        {
                            Vector2 submeshNormPos = new Vector2(_cachedSubmeshAtlasRect.Position.X / atlasW, _cachedSubmeshAtlasRect.Position.Y / atlasH);
                            Vector2 submeshNormSize = new Vector2(_cachedSubmeshAtlasRect.Size.X / atlasW, _cachedSubmeshAtlasRect.Size.Y / atlasH);
                            _selectionOverlayMat.SetShaderParameter("submesh_pos", submeshNormPos);
                            _selectionOverlayMat.SetShaderParameter("submesh_size", submeshNormSize);
                        }
                    }
                }
            }

            // 5. Update overlay sizes
            if (_wireframeOverlay != null && _wireframeOverlay.Size != canvas.Size)
            {
                _wireframeOverlay.Size = canvas.Size;
                _wireframeOverlay.QueueRedraw();
            }
            if (_cursorOverlay != null && _cursorOverlay.Size != canvas.Size)
            {
                _cursorOverlay.Size = canvas.Size;
                _cursorOverlay.QueueRedraw();
            }
        }

        private void OnDrawWireframeOverlay(Control overlay)
        {
            int atlasW = _layerManager?.CanvasSize.X ?? 2048;
            int atlasH = _layerManager?.CanvasSize.Y ?? 2048;
            if (atlasW <= 0) atlasW = 2048;
            if (atlasH <= 0) atlasH = 2048;

            // Set 2D transform to local atlas pixel coordinates
            overlay.DrawSetTransform(_pan, 0.0f, new Vector2(_zoom, _zoom));

            // Atlas bounds border
            overlay.DrawRect(new Rect2(Vector2.Zero, new Vector2(atlasW, atlasH)), new Color(0.35f, 0.40f, 0.50f, 0.85f), filled: false, width: 2.0f / _zoom);

            // Active submesh highlight border
            if (_hasSubmeshRect)
            {
                overlay.DrawRect(_cachedSubmeshAtlasRect, new Color(0.96f, 0.77f, 0.26f, 0.95f), filled: false, width: 2.0f / _zoom);
            }

            if (_wireframeMode != WireframeDisplayMode.Off)
            {
                var pts = (_wireframeMode == WireframeDisplayMode.Outlines) ? _cachedBoundaryPoints : _cachedAllWirePoints;
                if (pts != null && pts.Length >= 2)
                {
                    float baseAlpha = (_wireframeMode == WireframeDisplayMode.Outlines) ? 0.85f : 0.40f;
                    Color wireColor = new Color(0.85f, 0.88f, 0.95f, baseAlpha * _wireframeOpacity);
                    overlay.DrawMultiline(pts, wireColor);
                }
            }

            // Active selection preview (Rectangular, Lasso, Polygonal)
            var currentSelType = _painter?.SelectionMask?.CurrentToolType ?? _brushPalette?.CurrentSelectionType ?? SelectionToolType.Rectangular;
            if (_painter != null && _painter.ToolMode == BrushToolMode.Selection)
            {
                Color marqueeColor = new Color(0.96f, 0.82f, 0.35f, 0.95f);
                Color marqueeFill = new Color(0.96f, 0.82f, 0.35f, 0.15f);

                if (_isSelecting && currentSelType == SelectionToolType.Rectangular)
                {
                    Vector2 pMin = new Vector2(Mathf.Min(_selectionStartAtlasPx.X, _selectionCurrentAtlasPx.X), Mathf.Min(_selectionStartAtlasPx.Y, _selectionCurrentAtlasPx.Y));
                    Vector2 pMax = new Vector2(Mathf.Max(_selectionStartAtlasPx.X, _selectionCurrentAtlasPx.X), Mathf.Max(_selectionStartAtlasPx.Y, _selectionCurrentAtlasPx.Y));
                    Rect2 selRect = new Rect2(pMin, pMax - pMin);
                    overlay.DrawRect(selRect, marqueeFill, filled: true);
                    overlay.DrawRect(selRect, marqueeColor, filled: false, width: 1.5f / _zoom);
                }
                else if (_isSelecting && currentSelType == SelectionToolType.Lasso && _lassoPoints.Count >= 2)
                {
                    for (int i = 0; i < _lassoPoints.Count - 1; i++)
                    {
                        overlay.DrawLine(_lassoPoints[i], _lassoPoints[i + 1], marqueeColor, 1.5f / _zoom, antialiased: true);
                    }
                    overlay.DrawLine(_lassoPoints[^1], _lassoPoints[0], new Color(0.96f, 0.82f, 0.35f, 0.45f), 1.0f / _zoom, antialiased: true);
                }
                else if (_isBuildingPoly && _polyPoints.Count > 0)
                {
                    for (int i = 0; i < _polyPoints.Count - 1; i++)
                    {
                        overlay.DrawLine(_polyPoints[i], _polyPoints[i + 1], marqueeColor, 1.5f / _zoom, antialiased: true);
                    }

                    // Rubber band line to current cursor
                    overlay.DrawLine(_polyPoints[^1], _polyCurrentAtlasPx, marqueeColor, 1.2f / _zoom, antialiased: true);
                    // Closing loop guide
                    overlay.DrawLine(_polyCurrentAtlasPx, _polyPoints[0], new Color(0.96f, 0.82f, 0.35f, 0.35f), 1.0f / _zoom, antialiased: true);

                    // Draw vertices
                    float handleRadius = 3.5f / _zoom;
                    for (int i = 0; i < _polyPoints.Count; i++)
                    {
                        overlay.DrawCircle(_polyPoints[i], handleRadius, Colors.White, filled: true);
                        overlay.DrawCircle(_polyPoints[i], handleRadius, new Color(0.12f, 0.14f, 0.18f, 1.0f), filled: false, width: 1.0f / _zoom);
                    }

                    // Highlight start vertex if within 8px snap distance
                    if ((_polyCurrentAtlasPx - _polyPoints[0]).Length() * _zoom <= 8.0f)
                    {
                        overlay.DrawCircle(_polyPoints[0], 8.0f / _zoom, new Color(0.3f, 1.0f, 0.5f, 0.95f), filled: false, width: 2.0f / _zoom);
                    }
                }
            }

            // Active shape tool overlay (Square, Circle, Line with Gizmo Handles)
            if (_painter != null && _painter.ToolMode == BrushToolMode.Shape && _painter.ShapeTool != null && _painter.ShapeTool.HasActiveShape)
            {
                _painter.ShapeTool.DrawOverlay(overlay, _pan, _zoom, _painter.BrushColor);
            }

            // Active decal and text projection transform gizmo overlay
            if (_painter != null && (_painter.ToolMode == BrushToolMode.Decal || _painter.ToolMode == BrushToolMode.Text) && _painter.ProjectionGizmo != null && _painter.ProjectionGizmo.IsActive)
            {
                _painter.ProjectionGizmo.DrawOverlay(overlay, _pan, _zoom);
            }
        }

        private void OnDrawCursorOverlay(Control overlay)
        {
            // Dynamic brush cursor preview (Paint & Erase) in screen space
            if (_hoverMousePos.X > -1000 && _painter != null)
            {
                if (_painter.ToolMode == BrushToolMode.Paint || _painter.ToolMode == BrushToolMode.Erase)
                {
                    BrushShapeType activeShape = (_painter.ToolMode == BrushToolMode.Erase) ? _painter.EraserShape : _painter.BrushShape;
                    float brushRadius = _painter.BrushSize * 0.5f * _zoom;
                    float brushDiameter = _painter.BrushSize * _zoom;
                    Color cursorCol = (_painter.ToolMode == BrushToolMode.Erase)
                        ? new Color(1.0f, 0.35f, 0.35f, 0.90f)
                        : new Color(1.0f, 1.0f, 1.0f, 0.90f);
                    Color faintCol = new Color(cursorCol.R, cursorCol.G, cursorCol.B, 0.35f);

                    if (activeShape == BrushShapeType.Square)
                    {
                        Rect2 rect = new Rect2(_hoverMousePos - new Vector2(brushRadius, brushRadius), new Vector2(brushDiameter, brushDiameter));
                        overlay.DrawRect(rect, cursorCol, filled: false, width: 1.5f);
                        // Center crosshairs
                        overlay.DrawLine(_hoverMousePos - new Vector2(4, 0), _hoverMousePos + new Vector2(4, 0), faintCol, 1.0f);
                        overlay.DrawLine(_hoverMousePos - new Vector2(0, 4), _hoverMousePos + new Vector2(0, 4), faintCol, 1.0f);
                    }
                    else if (activeShape == BrushShapeType.Splatter || activeShape == BrushShapeType.Grunge)
                    {
                        // Outer boundary wireframe + faint alpha stamp of texture mask
                        var tex = _painter.GetBrushTexture(activeShape);
                        if (tex != null)
                        {
                            Rect2 rect = new Rect2(_hoverMousePos - new Vector2(brushRadius, brushRadius), new Vector2(brushDiameter, brushDiameter));
                            Color stampCol = (_painter.ToolMode == BrushToolMode.Erase)
                                ? new Color(1.0f, 0.35f, 0.35f, 0.25f)
                                : new Color(1.0f, 1.0f, 1.0f, 0.28f);
                            overlay.DrawTextureRect(tex, rect, false, stampCol);
                        }
                        // Organic boundary ring
                        overlay.DrawCircle(_hoverMousePos, brushRadius, cursorCol, filled: false, width: 1.5f, antialiased: true);
                        overlay.DrawLine(_hoverMousePos - new Vector2(3, 0), _hoverMousePos + new Vector2(3, 0), faintCol, 1.0f);
                        overlay.DrawLine(_hoverMousePos - new Vector2(0, 3), _hoverMousePos + new Vector2(0, 3), faintCol, 1.0f);
                    }
                    else // SoftCircle or HardCircle
                    {
                        // Outer ring (brush radius)
                        overlay.DrawCircle(_hoverMousePos, brushRadius, cursorCol, filled: false, width: 1.5f, antialiased: true);

                        // Inner ring (hardness falloff boundary) if soft circle and hardness < 0.98
                        if (activeShape == BrushShapeType.SoftCircle && _painter.BrushHardness > 0.05f && _painter.BrushHardness < 0.98f)
                        {
                            float innerRadius = brushRadius * _painter.BrushHardness;
                            Color innerCol = new Color(cursorCol.R, cursorCol.G, cursorCol.B, 0.45f);
                            overlay.DrawCircle(_hoverMousePos, innerRadius, innerCol, filled: false, width: 1.0f, antialiased: true);
                        }

                        // Center dot
                        overlay.DrawCircle(_hoverMousePos, 1.5f, cursorCol, filled: true);
                    }
                }
                else if (_painter.ToolMode == BrushToolMode.Clone)
                {
                    float brushRadius = _painter.BrushSize * 0.5f * _zoom;
                    float brushDiameter = _painter.BrushSize * _zoom;
                    Color targetCol = new Color(0.35f, 0.85f, 1.0f, 0.90f); // Cyan
                    Color faintTargetCol = new Color(targetCol.R, targetCol.G, targetCol.B, 0.40f);
                    Color sourceCol = new Color(1.0f, 0.75f, 0.25f, 0.90f); // Amber / Gold

                    bool isAltDown = Input.IsKeyPressed(Key.Alt);

                    if (isAltDown)
                    {
                        // Setting source crosshair preview under cursor
                        overlay.DrawCircle(_hoverMousePos, 6.0f, sourceCol, filled: false, width: 2.0f, antialiased: true);
                        overlay.DrawLine(_hoverMousePos - new Vector2(10, 0), _hoverMousePos + new Vector2(10, 0), sourceCol, 1.5f);
                        overlay.DrawLine(_hoverMousePos - new Vector2(0, 10), _hoverMousePos + new Vector2(0, 10), sourceCol, 1.5f);
                        overlay.DrawCircle(_hoverMousePos, 1.5f, sourceCol, filled: true);
                    }
                    else
                    {
                        // Target brush ring
                        overlay.DrawCircle(_hoverMousePos, brushRadius, targetCol, filled: false, width: 1.5f, antialiased: true);
                        if (_painter.BrushHardness > 0.05f && _painter.BrushHardness < 0.98f)
                        {
                            float innerRadius = brushRadius * _painter.BrushHardness;
                            overlay.DrawCircle(_hoverMousePos, innerRadius, faintTargetCol, filled: false, width: 1.0f, antialiased: true);
                        }
                        overlay.DrawLine(_hoverMousePos - new Vector2(4, 0), _hoverMousePos + new Vector2(4, 0), faintTargetCol, 1.0f);
                        overlay.DrawLine(_hoverMousePos - new Vector2(0, 4), _hoverMousePos + new Vector2(0, 4), faintTargetCol, 1.0f);
                        overlay.DrawCircle(_hoverMousePos, 1.5f, targetCol, filled: true);
                    }

                    // Source crosshair & connection line if source exists
                    if (_painter.HasCloneSource)
                    {
                        Vector2 curSourceAtlas;
                        if (_isPainting)
                        {
                            Vector2 curTargetAtlas = ScreenToAtlasPx(_hoverMousePos);
                            curSourceAtlas = _cloneDragStartSourcePx + (curTargetAtlas - _cloneDragStartTargetPx);
                        }
                        else
                        {
                            curSourceAtlas = (Vector2)_painter.CloneSourceAtlasPx;
                        }

                        Vector2 sourceScreenPos = AtlasPxToScreen(curSourceAtlas);

                        // Connecting guide line while stamping
                        if (_isPainting)
                        {
                            overlay.DrawLine(sourceScreenPos, _hoverMousePos, new Color(1.0f, 0.8f, 0.3f, 0.35f), 1.0f);
                            overlay.DrawCircle(sourceScreenPos, brushRadius, new Color(sourceCol.R, sourceCol.G, sourceCol.B, 0.45f), filled: false, width: 1.0f, antialiased: true);
                        }

                        // Source crosshair
                        overlay.DrawCircle(sourceScreenPos, 5.0f, sourceCol, filled: false, width: 1.5f, antialiased: true);
                        overlay.DrawLine(sourceScreenPos - new Vector2(8, 0), sourceScreenPos + new Vector2(8, 0), sourceCol, 1.5f);
                        overlay.DrawLine(sourceScreenPos - new Vector2(0, 8), sourceScreenPos + new Vector2(0, 8), sourceCol, 1.5f);
                        overlay.DrawCircle(sourceScreenPos, 1.5f, sourceCol, filled: true);
                    }
                }
                else if (_painter.ToolMode == BrushToolMode.Decal)
                {
                    if (_painter.ProjectionGizmo != null && _painter.ProjectionGizmo.IsActive) return;
                    var decalTex = _painter.DecalStamper?.DecalTexture;
                    if (decalTex != null)
                    {
                        float scale = _painter.DecalStamper?.DecalScale ?? 0.15f;
                        float rotDeg = _painter.DecalStamper?.RotationDegrees ?? 0.0f;
                        int atlasSize = _layerManager?.CanvasSize.X ?? 2048;
                        float dW = decalTex.GetWidth();
                        float dH = decalTex.GetHeight();
                        float aspect = dW / dH;
                        float spanU = (aspect >= 1.0f) ? scale * aspect : scale;
                        float spanV = (aspect < 1.0f) ? scale / aspect : scale;
                        float w = spanU * atlasSize * _zoom;
                        float h = spanV * atlasSize * _zoom;

                        overlay.DrawSetTransform(_hoverMousePos, Mathf.DegToRad(rotDeg), Vector2.One);
                        Rect2 rect = new Rect2(-w * 0.5f, -h * 0.5f, w, h);
                        overlay.DrawTextureRect(decalTex, rect, false, new Color(1, 1, 1, 0.75f));
                        overlay.DrawRect(rect, new Color(0.96f, 0.77f, 0.26f, 0.9f), filled: false, width: 1.5f);
                        overlay.DrawSetTransform(Vector2.Zero, 0.0f, Vector2.One);
                    }
                }
                else if (_painter.ToolMode == BrushToolMode.Text)
                {
                    if (_painter.ProjectionGizmo != null && _painter.ProjectionGizmo.IsActive) return;
                    var textTex = _painter.TextProjector?.CurrentTexture;
                    if (textTex != null)
                    {
                        float scale = _painter.TextProjector?.TextScale ?? 0.25f;
                        float rotDeg = _painter.TextProjector?.RotationDegrees ?? 0.0f;
                        int atlasSize = _layerManager?.CanvasSize.X ?? 2048;
                        float dW = textTex.GetWidth();
                        float dH = textTex.GetHeight();
                        float aspect = dW / dH;
                        float spanU = (aspect >= 1.0f) ? scale * aspect : scale;
                        float spanV = (aspect < 1.0f) ? scale / aspect : scale;
                        float w = spanU * atlasSize * _zoom;
                        float h = spanV * atlasSize * _zoom;

                        overlay.DrawSetTransform(_hoverMousePos, Mathf.DegToRad(rotDeg), Vector2.One);
                        Rect2 rect = new Rect2(-w * 0.5f, -h * 0.5f, w, h);
                        overlay.DrawTextureRect(textTex, rect, false, new Color(1, 1, 1, 0.75f));
                        overlay.DrawRect(rect, new Color(0.4f, 0.8f, 1.0f, 0.9f), filled: false, width: 1.5f);
                        overlay.DrawSetTransform(Vector2.Zero, 0.0f, Vector2.One);
                    }
                }
            }
        }

        private void OnCanvasGuiInput(InputEvent @event, Control canvas)
        {
            int atlasSize = _layerManager?.CanvasSize.X ?? 2048;

            if (@event is InputEventMouseButton mb)
            {
                if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed)
                {
                    ZoomAtPoint(mb.Position, 1.15f);
                    canvas.QueueRedraw();
                    canvas.AcceptEvent();
                    GetViewport()?.SetInputAsHandled();
                    return;
                }
                else if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
                {
                    ZoomAtPoint(mb.Position, 1.0f / 1.15f);
                    canvas.QueueRedraw();
                    canvas.AcceptEvent();
                    GetViewport()?.SetInputAsHandled();
                    return;
                }
                else if (mb.ButtonIndex == MouseButton.Middle)
                {
                    _isPanning = mb.Pressed;
                    if (_isPanning) _hasInitialFit = true;
                    canvas.AcceptEvent();
                    GetViewport()?.SetInputAsHandled();
                    return;
                }
                else if (mb.ButtonIndex == MouseButton.Right && mb.Pressed)
                {
                    if (_isBuildingPoly || _isSelecting)
                    {
                        CancelSelection();
                        canvas.AcceptEvent();
                        return;
                    }
                    if (_painter != null && _painter.ToolMode == BrushToolMode.Shape && _painter.ShapeTool != null && _painter.ShapeTool.HasActiveShape)
                    {
                       _painter.ShapeTool.CancelShape();
                        _painter.LayerManager?.CancelShapePreview();
                        if (_painter.FindChild("PainterLiveShapeDecalPreview", true, false) is Decal d) d.Visible = false;
                        _wireframeOverlay?.QueueRedraw();
                        canvas.QueueRedraw();
                        canvas.AcceptEvent();
                        return;
                    }
                    if (_painter != null && (_painter.ToolMode == BrushToolMode.Decal || _painter.ToolMode == BrushToolMode.Text) && _painter.ProjectionGizmo != null && _painter.ProjectionGizmo.IsActive)
                    {
                        _painter.ProjectionGizmo.Deactivate();
                        _painter.DecalStamper?.HidePreview();
                        _wireframeOverlay?.QueueRedraw();
                        _cursorOverlay?.QueueRedraw();
                        canvas.AcceptEvent();
                        return;
                    }
                }
                else if (mb.ButtonIndex == MouseButton.Left)
                {
                    if (Input.IsKeyPressed(Key.Space))
                    {
                        _isPanning = mb.Pressed;
                        if (_isPanning) _hasInitialFit = true;
                        return;
                    }

                    Vector2 atlasPx = ScreenToAtlasPx(mb.Position);

                    if (mb.Pressed)
                    {
                        if (_painter != null && _painter.ToolMode == BrushToolMode.Selection)
                        {
                            HandleSelectionLeftPress(atlasPx, mb);
                            canvas.AcceptEvent();
                            return;
                        }

                        if (_painter != null && _painter.ToolMode == BrushToolMode.Clone)
                        {
                            if (mb.AltPressed || Input.IsKeyPressed(Key.Alt))
                            {
                                int canvasW = _layerManager?.CanvasSize.X ?? 2048;
                                int canvasH = _layerManager?.CanvasSize.Y ?? 2048;
                                int clX = Mathf.Clamp((int)Mathf.Round(atlasPx.X), 0, canvasW - 1);
                                int clY = Mathf.Clamp((int)Mathf.Round(atlasPx.Y), 0, canvasH - 1);
                                _painter.CloneSourceAtlasPx = new Vector2I(clX, clY);
                                _painter.CloneSourceUV = new Vector2(clX / (float)canvasW, clY / (float)canvasH);
                                _painter.HasCloneSource = true;
                                StudioUIManager.Instance?.ShowToast($"Clone Source Set: ({clX}, {clY})");
                                _brushPalette?.UpdateCloneUI();
                                _cursorOverlay?.QueueRedraw();
                                canvas.AcceptEvent();
                                return;
                            }
                            else if (!_painter.HasCloneSource)
                            {
                                StudioUIManager.Instance?.ShowToast("Alt+Click in canvas to set clone source point first");
                                canvas.AcceptEvent();
                                return;
                            }
                        }

                        if (_painter != null && _painter.ToolMode == BrushToolMode.Shape && _painter.ShapeTool != null)
                        {
                            if (_painter.ShapeTool.HasActiveShape)
                            {
                                var handle = _painter.ShapeTool.HitTest(atlasPx, _zoom);
                                if (handle != ShapeHandleType.None)
                                {
                                    _painter.ShapeTool.StartHandleDrag(handle, atlasPx);
                                    _painter.LayerManager?.CancelShapePreview();
                                    canvas.QueueRedraw();
                                    canvas.AcceptEvent();
                                    return;
                                }
                            }

                            // Start defining new shape
                            _painter.ShapeTool.BeginNewShape(atlasPx);
                            _painter.IsShapeOriginatedIn3D = false;
                            _brushPalette?.SyncShapeControls();
                            _wireframeOverlay?.QueueRedraw();
                            canvas.AcceptEvent();
                            return;
                        }

                        if (_painter != null && (_painter.ToolMode == BrushToolMode.Decal || _painter.ToolMode == BrushToolMode.Text) && _painter.ProjectionGizmo != null)
                        {
                            bool isCurrentText = _painter.ToolMode == BrushToolMode.Text;
                            if (_painter.ProjectionGizmo.IsActive)
                            {
                                if (_painter.ProjectionGizmo.IsText == isCurrentText)
                                {
                                    var handle = _painter.ProjectionGizmo.HitTest(atlasPx, _zoom);
                                    if (handle != ProjectionGizmoHandle.None)
                                    {
                                        _painter.ProjectionGizmo.Is3DProjection = false;
                                        _painter.ProjectionGizmo.StartHandleDrag(handle, atlasPx);
                                        canvas.AcceptEvent();
                                        return;
                                    }
                                }
                                else
                                {
                                    _painter.CancelActiveProjectionGizmo();
                                }
                            }

                            // Place new projection
                            if (_painter.ToolMode == BrushToolMode.Decal)
                            {
                                var decalTex = _painter.DecalStamper?.DecalTexture;
                                if (decalTex != null)
                                {
                                    float rot = _painter.DecalStamper?.RotationDegrees ?? 0.0f;
                                    float scale = _painter.DecalStamper?.DecalScale ?? 0.25f;
                                    _painter.ProjectionGizmo.Activate(atlasPx, decalTex, scale, rot, isText: false, atlasSize);
                                    _painter.ProjectionGizmo.Is3DProjection = false;
                                    _painter.ProjectionGizmo.StartHandleDrag(ProjectionGizmoHandle.Body, atlasPx);
                                    _brushPalette?.SyncProjectionControls();
                                    _wireframeOverlay?.QueueRedraw();
                                    _cursorOverlay?.QueueRedraw();
                                    canvas.AcceptEvent();
                                    return;
                                }
                            }
                            else if (_painter.ToolMode == BrushToolMode.Text)
                            {
                                var textTex = _painter.TextProjector?.CurrentTexture;
                                if (textTex != null)
                                {
                                    float rot = _painter.TextProjector?.RotationDegrees ?? 0.0f;
                                    float scale = _painter.TextProjector?.TextScale ?? 0.25f;
                                    _painter.ProjectionGizmo.Activate(atlasPx, textTex, scale, rot, isText: true, atlasSize);
                                    _painter.ProjectionGizmo.Is3DProjection = false;
                                    _painter.ProjectionGizmo.StartHandleDrag(ProjectionGizmoHandle.Body, atlasPx);
                                    _brushPalette?.SyncProjectionControls();
                                    _wireframeOverlay?.QueueRedraw();
                                    _cursorOverlay?.QueueRedraw();
                                    canvas.AcceptEvent();
                                    return;
                                }
                            }
                        }

                        int atlasW = _layerManager?.CanvasSize.X ?? 2048;
                        int atlasH = _layerManager?.CanvasSize.Y ?? 2048;
                        if (IsAtlasPxInBounds(atlasPx, atlasW, atlasH))
                        {
                            HandleToolClick(atlasPx);
                        }
                    }
                    else
                    {
                        if (_painter != null && _painter.ToolMode == BrushToolMode.Selection)
                        {
                            HandleSelectionLeftRelease(atlasPx, mb);
                            canvas.AcceptEvent();
                            return;
                        }

                        if (_painter != null && _painter.ToolMode == BrushToolMode.Shape && _painter.ShapeTool != null)
                        {
                            if (_painter.ShapeTool.IsDragging)
                            {
                               _painter.ShapeTool.EndHandleDrag();
                                _painter.SyncShapeFrom2DCanvas(); // Sincroniza al soltar
                                _brushPalette?.SyncShapeControls();
                                _wireframeOverlay?.QueueRedraw();
                                canvas.AcceptEvent();
                                return;
                            }
                        }

                        if (_painter != null && (_painter.ToolMode == BrushToolMode.Decal || _painter.ToolMode == BrushToolMode.Text) && _painter.ProjectionGizmo != null)
                        {
                            if (_painter.ProjectionGizmo.IsDragging)
                            {
                                _painter.ProjectionGizmo.EndHandleDrag();
                                _brushPalette?.SyncProjectionControls();
                                _wireframeOverlay?.QueueRedraw();
                                canvas.AcceptEvent();
                                return;
                            }
                        }

                        if (_painter != null && _painter.ToolMode == BrushToolMode.Clone && _isPainting)
                        {
                            Vector2 finalSource = _cloneDragStartSourcePx + (_lastAtlasPx - _cloneDragStartTargetPx);
                            int atlasW = _layerManager?.CanvasSize.X ?? 2048;
                            int atlasH = _layerManager?.CanvasSize.Y ?? 2048;
                            int clX = Mathf.Clamp((int)Mathf.Round(finalSource.X), 0, atlasW - 1);
                            int clY = Mathf.Clamp((int)Mathf.Round(finalSource.Y), 0, atlasH - 1);
                            _painter.CloneSourceAtlasPx = new Vector2I(clX, clY);
                            _painter.CloneSourceUV = new Vector2(clX / (float)atlasW, clY / (float)atlasH);
                            _brushPalette?.UpdateCloneUI();
                        }

                        if (_isPainting)
                        {
                            _isPainting = false;
                            if (_accumulated2DDirtyRect.Size.X > 0)
                            {
                                if (!string.IsNullOrEmpty(_activeParticleTexturePath) || _layerManager?.ActiveAtlasManager == null)
                                {
                                    _layerManager?.UpdateStandaloneComposite(_accumulated2DDirtyRect);
                                }
                                else
                                {
                                    _layerManager?.UpdateActiveLayerGpuTextureThrottled(_accumulated2DDirtyRect);
                                }
                                _accumulated2DDirtyRect = default;
                            }
                            _layerManager?.Finish2DStroke(_totalStrokeDirtyRect);
                            _brushPalette?.UpdateUndoRedoState(_layerManager?.CanUndo ?? false, _layerManager?.CanRedo ?? false);
                            _totalStrokeDirtyRect = default;
                            canvas.QueueRedraw();
                            _cursorOverlay?.QueueRedraw();

                            if (_onParticleTextureUpdated != null && _layerManager != null)
                            {
                                var baked = _layerManager.BakeCompositeImage();
                                if (baked != null)
                                {
                                    _onParticleTextureUpdated.Invoke(baked);
                                }
                            }
                            else
                            {
                                if (_meshHierarchy != null && _layerManager != null)
                                {
                                    _meshHierarchy.MarkMaterialDirty(_layerManager.ActiveMaterialKey, _layerManager);
                                }
                                else if (_layerManager?.TargetMesh != null && _meshHierarchy != null)
                                {
                                    _meshHierarchy.MarkSubmeshDirty(_layerManager.TargetMesh);
                                }
                                var paintTab = (GetTree()?.Root?.FindChild("PaintTab", true, false) 
                                             ?? GetTree()?.Root?.FindChild("PaintTabUI", true, false)) as global::PaintTabUI;
                                paintTab?.RegisterActiveStrokeMetadata();
                            }
                        }
                    }
                }
            }
            else if (@event is InputEventMouseMotion mm)
            {
                _hoverMousePos = mm.Position;
                _cursorOverlay?.QueueRedraw();

                if (_isPanning)
                {
                    _pan += mm.Relative;
                    _wireframeOverlay?.QueueRedraw();
                    canvas.QueueRedraw();
                    return;
                }

                if (_painter != null && _painter.ToolMode == BrushToolMode.Shape && _painter.ShapeTool != null && _painter.ShapeTool.IsDragging)
                {
                    Vector2 currentAtlasPx = ScreenToAtlasPx(mm.Position);
                    _painter.ShapeTool.UpdateDrag(currentAtlasPx, Input.IsKeyPressed(Key.Shift));

                    // Sincronizar el Decal 3D con la posición del canvas 2D
                    _painter.SyncShapeFrom2DCanvas();

                    _brushPalette?.SyncShapeControls();
                    _wireframeOverlay?.QueueRedraw();
                    canvas.AcceptEvent();
                    return;
                }

                if (_painter != null && (_painter.ToolMode == BrushToolMode.Decal || _painter.ToolMode == BrushToolMode.Text) && _painter.ProjectionGizmo != null && _painter.ProjectionGizmo.IsDragging)
                {
                    Vector2 currentAtlasPx = ScreenToAtlasPx(mm.Position);
                    _painter.ProjectionGizmo.UpdateHandleDrag(currentAtlasPx, Input.IsKeyPressed(Key.Shift));

                    _brushPalette?.SyncProjectionControls();
                    _wireframeOverlay?.QueueRedraw();
                    canvas.AcceptEvent();
                    return;
                }

                if (_painter != null && _painter.ToolMode == BrushToolMode.Selection)
                {
                    Vector2 currentAtlasPx = ScreenToAtlasPx(mm.Position);
                    HandleSelectionMouseMotion(currentAtlasPx);
                    return;
                }

                if (_isPainting)
                {
                    Vector2 currentAtlasPx = ScreenToAtlasPx(mm.Position);
                    ExecuteToolDrag(_lastAtlasPx, currentAtlasPx);
                    _lastAtlasPx = currentAtlasPx;

                    ulong nowMs = Time.GetTicksMsec();
                    if (nowMs - _lastCanvasRedrawMs >= 33)
                    {
                        _lastCanvasRedrawMs = nowMs;
                        canvas.QueueRedraw();
                        _cursorOverlay?.QueueRedraw();
                    }
                    return;
                }
            }
        }

        private void HandleSelectionLeftPress(Vector2 atlasPx, InputEventMouseButton mb)
        {
            var selType = _painter?.SelectionMask?.CurrentToolType ?? _brushPalette?.CurrentSelectionType ?? SelectionToolType.Rectangular;
            var combineMode = GetSelectionCombineMode();

            switch (selType)
            {
                case SelectionToolType.Rectangular:
                    _isSelecting = true;
                    _selectionStartAtlasPx = atlasPx;
                    _selectionCurrentAtlasPx = atlasPx;
                    _wireframeOverlay?.QueueRedraw();
                    break;

                case SelectionToolType.Lasso:
                    _isSelecting = true;
                    _lassoPoints.Clear();
                    _lassoPoints.Add(atlasPx);
                    _wireframeOverlay?.QueueRedraw();
                    break;

                case SelectionToolType.Polygonal:
                    // Check if closing existing polygon (near start point <= 8px screen distance or double-click)
                    if (_polyPoints.Count >= 3 && (mb.DoubleClick || (_polyPoints[0] - atlasPx).Length() * _zoom <= 8.0f))
                    {
                        CloseAndApplyPolygonSelection(combineMode);
                    }
                    else
                    {
                        _polyPoints.Add(atlasPx);
                        _isBuildingPoly = true;
                        _polyCurrentAtlasPx = atlasPx;
                        _wireframeOverlay?.QueueRedraw();
                    }
                    break;
            }
        }

        private void HandleSelectionLeftRelease(Vector2 atlasPx, InputEventMouseButton mb)
        {
            var selType = _painter?.SelectionMask?.CurrentToolType ?? _brushPalette?.CurrentSelectionType ?? SelectionToolType.Rectangular;
            var combineMode = GetSelectionCombineMode();

            if (selType == SelectionToolType.Rectangular && _isSelecting)
            {
                _isSelecting = false;
                _selectionCurrentAtlasPx = atlasPx;
                Vector2 p1 = _selectionStartAtlasPx;
                Vector2 p2 = _selectionCurrentAtlasPx;
                float diffX = MathF.Abs(p2.X - p1.X);
                float diffY = MathF.Abs(p2.Y - p1.Y);
                if (diffX >= 1.0f || diffY >= 1.0f)
                {
                    int atlasW = _layerManager?.CanvasSize.X ?? 2048;
                    int atlasH = _layerManager?.CanvasSize.Y ?? 2048;
                    _painter?.SelectionMask?.EnsureSize(atlasW, atlasH);
                    _painter?.SelectionMask?.RasterizeRect(p1, p2, combineMode);
                    _painter?.SyncSelectionMaskState();
                    _brushPalette?.UpdateWandUI();
                }
                _wireframeOverlay?.QueueRedraw();
                _canvasDrawArea?.QueueRedraw();
            }
            else if (selType == SelectionToolType.Lasso && _isSelecting)
            {
                _isSelecting = false;
                _lassoPoints.Add(atlasPx);
                if (_lassoPoints.Count >= 3)
                {
                    int atlasW = _layerManager?.CanvasSize.X ?? 2048;
                    int atlasH = _layerManager?.CanvasSize.Y ?? 2048;
                    _painter?.SelectionMask?.EnsureSize(atlasW, atlasH);
                    _painter?.SelectionMask?.RasterizePolygon(_lassoPoints, combineMode);
                    _painter?.SyncSelectionMaskState();
                    _brushPalette?.UpdateWandUI();
                }
                _lassoPoints.Clear();
                _wireframeOverlay?.QueueRedraw();
                _canvasDrawArea?.QueueRedraw();
            }
        }

        private void HandleSelectionMouseMotion(Vector2 atlasPx)
        {
            var selType = _painter?.SelectionMask?.CurrentToolType ?? _brushPalette?.CurrentSelectionType ?? SelectionToolType.Rectangular;
            if (selType == SelectionToolType.Rectangular && _isSelecting)
            {
                _selectionCurrentAtlasPx = atlasPx;
                _wireframeOverlay?.QueueRedraw();
            }
            else if (selType == SelectionToolType.Lasso && _isSelecting)
            {
                if (_lassoPoints.Count == 0 || (_lassoPoints[^1] - atlasPx).Length() >= 2.0f)
                {
                    _lassoPoints.Add(atlasPx);
                    _wireframeOverlay?.QueueRedraw();
                }
            }
            else if (selType == SelectionToolType.Polygonal && _isBuildingPoly)
            {
                _polyCurrentAtlasPx = atlasPx;
                _wireframeOverlay?.QueueRedraw();
            }
        }

        private void CloseAndApplyPolygonSelection(SelectionCombineMode combineMode)
        {
            if (_polyPoints.Count >= 3)
            {
                int atlasW = _layerManager?.CanvasSize.X ?? 2048;
                int atlasH = _layerManager?.CanvasSize.Y ?? 2048;
                _painter?.SelectionMask?.EnsureSize(atlasW, atlasH);
                _painter?.SelectionMask?.RasterizePolygon(_polyPoints, combineMode);
                _painter?.SyncSelectionMaskState();
                _brushPalette?.UpdateWandUI();
            }
            _polyPoints.Clear();
            _isBuildingPoly = false;
            _wireframeOverlay?.QueueRedraw();
            _canvasDrawArea?.QueueRedraw();
        }

        private SelectionCombineMode GetSelectionCombineMode()
        {
            if (Input.IsKeyPressed(Key.Shift)) return SelectionCombineMode.Add;
            if (Input.IsKeyPressed(Key.Alt)) return SelectionCombineMode.Subtract;
            return SelectionCombineMode.Replace;
        }

        public void CancelSelection()
        {
            _isSelecting = false;
            _lassoPoints.Clear();
            _polyPoints.Clear();
            _isBuildingPoly = false;
            _wireframeOverlay?.QueueRedraw();
        }

        public void QueueCanvasRedraw()
        {
            _wireframeOverlay?.QueueRedraw();
            _canvasDrawArea?.QueueRedraw();
        }

        public override void _UnhandledKeyInput(InputEvent @event)
        {
            if (!Visible || @event is not InputEventKey key || !key.Pressed) return;

            if (key.Keycode == Key.Escape)
            {
                if (_painter != null && _painter.ProjectionGizmo != null && _painter.ProjectionGizmo.IsActive)
                {
                    _painter.ProjectionGizmo.Deactivate();
                    _painter.DecalStamper?.HidePreview();
                    _wireframeOverlay?.QueueRedraw();
                    GetViewport()?.SetInputAsHandled();
                    return;
                }
                if (_isBuildingPoly || _isSelecting)
                {
                    CancelSelection();
                    GetViewport()?.SetInputAsHandled();
                    return;
                }
                if (_painter != null && _painter.ToolMode == BrushToolMode.Shape && _painter.ShapeTool != null && _painter.ShapeTool.HasActiveShape)
                {
                    _painter.ShapeTool.CancelShape();
                    _painter.LayerManager?.CancelShapePreview();
                    _wireframeOverlay?.QueueRedraw();
                    _canvasDrawArea?.QueueRedraw();
                    GetViewport()?.SetInputAsHandled();
                    return;
                }
            }

            if (key.Keycode == Key.Enter || key.Keycode == Key.KpEnter)
            {
                if (_painter != null && _painter.ProjectionGizmo != null && _painter.ProjectionGizmo.IsActive)
                {
                    _painter.CommitProjectionGizmo();
                    var paintTab = (GetTree()?.Root?.FindChild("PaintTab", true, false) 
                    ?? GetTree()?.Root?.FindChild("PaintTabUI", true, false)) as global::PaintTabUI;
                    paintTab?.RegisterActiveStrokeMetadata();
                    _wireframeOverlay?.QueueRedraw();
                    _canvasDrawArea?.QueueRedraw();
                    GetViewport()?.SetInputAsHandled();
                    return;
                }
                if (_painter != null && _painter.ToolMode == BrushToolMode.Shape && _painter.ShapeTool != null && _painter.ShapeTool.HasActiveShape)
                {
                    _painter.ShapeTool.CommitShape(_layerManager, _painter.BrushColor, (LayerBlendMode)_painter.BlendMode, _painter.MagicWandTool);
                    var paintTab = (GetTree()?.Root?.FindChild("PaintTab", true, false) 
                    ?? GetTree()?.Root?.FindChild("PaintTabUI", true, false)) as global::PaintTabUI;
                    paintTab?.RegisterActiveStrokeMetadata();
                    _wireframeOverlay?.QueueRedraw();
                    GetViewport()?.SetInputAsHandled();
                    return;
                }
            }
        }

        private void HandleToolClick(Vector2 atlasPx)
        {
            if (_painter == null || _layerManager == null) return;
            int currentSubmeshWidth = _layerManager.CanvasSize.X > 0 ? _layerManager.CanvasSize.X : 2048;
            int currentSubmeshHeight = _layerManager.CanvasSize.Y > 0 ? _layerManager.CanvasSize.Y : 2048;

            var mode = _painter.ToolMode;
            if (mode == BrushToolMode.Paint || mode == BrushToolMode.Erase)
            {
                _isPainting = true;
                _lastAtlasPx = atlasPx;
                _accumulated2DDirtyRect = default;
                _layerManager.EnsureCpuSynced();
                _layerManager.RecordGpuUndoSnapshot(is2DCpuStroke: true);

                var shape = (mode == BrushToolMode.Erase) ? _painter.EraserShape : _painter.BrushShape;
                var brushTex = _painter.GetBrushTexture(shape);
                var dirtyRect = _layerManager.PaintDab2D(atlasPx, _painter.BrushColor, _painter.BrushSize, _painter.BrushHardness, _painter.BrushFlow, mode == BrushToolMode.Erase, _painter.MagicWandTool, shape, brushTex);
                _totalStrokeDirtyRect = dirtyRect;
                if (!string.IsNullOrEmpty(_activeParticleTexturePath) || _layerManager?.ActiveAtlasManager == null)
                {
                    _layerManager?.UpdateStandaloneComposite(dirtyRect);
                }
                else
                {
                    _layerManager?.UpdateActiveLayerGpuTextureThrottled(dirtyRect);
                }
                _canvasDrawArea?.QueueRedraw();
                _cursorOverlay?.QueueRedraw();
            }
            else if (mode == BrushToolMode.Clone)
            {
                if (!_painter.HasCloneSource)
                {
                    StudioUIManager.Instance?.ShowToast("Alt+Click in canvas to set clone source point first");
                    return;
                }

                _isPainting = true;
                _lastAtlasPx = atlasPx;
                _cloneDragStartTargetPx = atlasPx;
                _cloneDragStartSourcePx = (Vector2)_painter.CloneSourceAtlasPx;
                _accumulated2DDirtyRect = default;
                _layerManager.EnsureCpuSynced();
                _layerManager.RecordGpuUndoSnapshot(is2DCpuStroke: true);

                byte[] sampleBuffer;
                if (_painter.CloneSampleAllLayers)
                {
                    _layerManager.EnsureCpuCompositeBufferSynced();
                    sampleBuffer = _layerManager.CompositeBuffer;
                }
                else
                {
                    sampleBuffer = _layerManager.ActiveLayer?.GpuData ?? _layerManager.BaseAtlasBuffer;
                }

                if (sampleBuffer != null)
                {
                    var shape = _painter.BrushShape;
                    var brushTex = _painter.GetBrushTexture(shape);
                    var dirtyRect = _layerManager.PaintCloneDab2D(
                        atlasPx,
                        _cloneDragStartSourcePx,
                        sampleBuffer,
                        _painter.BrushSize,
                        _painter.BrushHardness,
                        _painter.BrushFlow,
                        _painter.MagicWandTool,
                        shape,
                        brushTex
                    );
                    _totalStrokeDirtyRect = dirtyRect;
                    if (!string.IsNullOrEmpty(_activeParticleTexturePath) || _layerManager?.ActiveAtlasManager == null)
                    {
                        _layerManager?.UpdateStandaloneComposite(dirtyRect);
                    }
                    else
                    {
                        _layerManager?.UpdateActiveLayerGpuTextureThrottled(dirtyRect);
                    }
                    _canvasDrawArea?.QueueRedraw();
                    _cursorOverlay?.QueueRedraw();
                }
            }
            else if (mode == BrushToolMode.BucketFill)
            {
                if (!string.IsNullOrEmpty(_activeParticleTexturePath) || _layerManager?.ActiveAtlasManager == null)
                {
                    _layerManager?.FillActiveLayer2D(_painter.BrushColor, _painter.MagicWandTool);
                    _canvasDrawArea?.QueueRedraw();
                    if (_onParticleTextureUpdated != null && _layerManager != null)
                    {
                        var baked = _layerManager.BakeCompositeImage();
                        if (baked != null)
                        {
                            _onParticleTextureUpdated.Invoke(baked);
                        }
                    }
                    var paintTab = (GetTree()?.Root?.FindChild("PaintTab", true, false) 
                                 ?? GetTree()?.Root?.FindChild("PaintTabUI", true, false)) as global::PaintTabUI;
                    paintTab?.RegisterActiveStrokeMetadata();
                    _brushPalette?.UpdateUndoRedoState(_layerManager?.CanUndo ?? false, _layerManager?.CanRedo ?? false);
                }
                else
                {
                    Vector2 uv = new Vector2(
                        Mathf.Clamp(atlasPx.X / currentSubmeshWidth, 0.0f, 1.0f),
                        Mathf.Clamp(atlasPx.Y / currentSubmeshHeight, 0.0f, 1.0f)
                    );
                    var active = _meshHierarchy?.ActiveTarget;
                    if (active != null && active.Mesh != null)
                    {
                        _layerManager.FillSubmesh(active.Mesh, _painter.BrushColor, uv, _painter.MagicWandTool, _painter.BucketFillTolerance);
                        _canvasDrawArea?.QueueRedraw();

                        if (_meshHierarchy != null && _layerManager != null)
                        {
                            _meshHierarchy.MarkMaterialDirty(_layerManager.ActiveMaterialKey, _layerManager);
                        }
                        else if (_layerManager?.TargetMesh != null && _meshHierarchy != null)
                        {
                            _meshHierarchy.MarkSubmeshDirty(_layerManager.TargetMesh);
                        }

                        var paintTab = (GetTree()?.Root?.FindChild("PaintTab", true, false) 
                                     ?? GetTree()?.Root?.FindChild("PaintTabUI", true, false)) as global::PaintTabUI;
                        paintTab?.RegisterActiveStrokeMetadata();
                        _brushPalette?.UpdateUndoRedoState(_layerManager?.CanUndo ?? false, _layerManager?.CanRedo ?? false);
                    }
                }
            }
            else if (mode == BrushToolMode.Eyedropper)
            {
                _layerManager.EnsureCpuCompositeBufferSynced();
                int pxX = Mathf.Clamp((int)atlasPx.X, 0, currentSubmeshWidth - 1);
                int pxY = Mathf.Clamp((int)atlasPx.Y, 0, currentSubmeshHeight - 1);
                Color sampled = _layerManager.GetVisibleColorAtAtlasPx(pxX, pxY);
                _painter.BrushColor = sampled;
                _brushPalette?.SetUniversalColor(sampled);
                _painter.EmitSignal(MeshPainter3D.SignalName.ColorSampled, sampled);
                _canvasDrawArea?.QueueRedraw();
            }
            else if (mode == BrushToolMode.MagicWand)
            {
                MagicWandCombineMode combineMode = MagicWandCombineMode.Replace;
                if (Input.IsKeyPressed(Key.Shift)) combineMode = MagicWandCombineMode.Add;
                else if (Input.IsKeyPressed(Key.Alt)) combineMode = MagicWandCombineMode.Subtract;

                _painter?.ExecuteMagicWandSelectionAtlasPx(atlasPx, combineMode);
                _canvasDrawArea?.QueueRedraw();
                _wireframeOverlay?.QueueRedraw();
            }
            else if (mode == BrushToolMode.Decal)
            {
                var decalTex = _painter.DecalStamper?.DecalTexture;
                if (decalTex != null)
                {
                    float rot = _painter.DecalStamper?.RotationDegrees ?? 0.0f;
                    float scale = _painter.DecalStamper?.DecalScale ?? 0.15f;
                    _painter.ProjectionGizmo?.Activate(atlasPx, decalTex, scale, rot, isText: false, currentSubmeshWidth);
                    _wireframeOverlay?.QueueRedraw();
                }
            }
            else if (mode == BrushToolMode.Text)
            {
                var textTex = _painter.TextProjector?.CurrentTexture;
                if (textTex != null)
                {
                    float rot = _painter.TextProjector?.RotationDegrees ?? 0.0f;
                    float scale = _painter.TextProjector?.TextScale ?? 0.25f;
                    _painter.ProjectionGizmo?.Activate(atlasPx, textTex, scale, rot, isText: true, currentSubmeshWidth);
                    _wireframeOverlay?.QueueRedraw();
                }
            }
        }

        private Rect2I _accumulated2DDirtyRect = default;

        private void ExecuteToolDrag(Vector2 fromAtlasPx, Vector2 toAtlasPx)
        {
            if (_painter == null || _layerManager == null) return;
            var mode = _painter.ToolMode;
            if (mode == BrushToolMode.Paint || mode == BrushToolMode.Erase)
            {
                if (fromAtlasPx.DistanceSquaredTo(toAtlasPx) < 0.01f) return;

                var shape = (mode == BrushToolMode.Erase) ? _painter.EraserShape : _painter.BrushShape;
                var brushTex = _painter.GetBrushTexture(shape);
                var dirtyRect = _layerManager.PaintStroke2D(fromAtlasPx, toAtlasPx, _painter.BrushColor, _painter.BrushSize, _painter.BrushHardness, _painter.BrushFlow, mode == BrushToolMode.Erase, _painter.MagicWandTool, shape, brushTex);
                _totalStrokeDirtyRect = (_totalStrokeDirtyRect.Size.X == 0) ? dirtyRect : _totalStrokeDirtyRect.Merge(dirtyRect);

                // If adding this segment would make dirty rect exceed 512px, flush previously accumulated rect immediately
                if (_accumulated2DDirtyRect.Size.X > 0)
                {
                    var merged = _accumulated2DDirtyRect.Merge(dirtyRect);
                    if (merged.Size.X > 512 || merged.Size.Y > 512)
                    {
                        if (!string.IsNullOrEmpty(_activeParticleTexturePath) || _layerManager?.ActiveAtlasManager == null)
                        {
                            _layerManager?.UpdateStandaloneComposite(_accumulated2DDirtyRect);
                        }
                        else
                        {
                            _layerManager.UpdateActiveLayerGpuTextureThrottled(_accumulated2DDirtyRect);
                        }
                        _accumulated2DDirtyRect = dirtyRect;
                        _lastStrokeRecompositeMs = Time.GetTicksMsec();
                    }
                    else
                    {
                        _accumulated2DDirtyRect = merged;
                    }
                }
                else
                {
                    _accumulated2DDirtyRect = dirtyRect;
                }

                ulong nowMs = Time.GetTicksMsec();
                if (nowMs - _lastStrokeRecompositeMs >= 25)
                {
                    _lastStrokeRecompositeMs = nowMs;
                    if (!string.IsNullOrEmpty(_activeParticleTexturePath) || _layerManager?.ActiveAtlasManager == null)
                    {
                        _layerManager?.UpdateStandaloneComposite(_accumulated2DDirtyRect);
                    }
                    else
                    {
                        _layerManager.UpdateActiveLayerGpuTextureThrottled(_accumulated2DDirtyRect);
                    }
                    _accumulated2DDirtyRect = default;
                }
            }
            else if (mode == BrushToolMode.Clone)
            {
                if (fromAtlasPx.DistanceSquaredTo(toAtlasPx) < 0.01f) return;
                if (!_painter.HasCloneSource) return;

                byte[] sampleBuffer;
                if (_painter.CloneSampleAllLayers)
                {
                    _layerManager.EnsureCpuCompositeBufferSynced();
                    sampleBuffer = _layerManager.CompositeBuffer;
                }
                else
                {
                    sampleBuffer = _layerManager.ActiveLayer?.GpuData ?? _layerManager.BaseAtlasBuffer;
                }
                if (sampleBuffer == null) return;

                Vector2 fromSourcePx = _cloneDragStartSourcePx + (fromAtlasPx - _cloneDragStartTargetPx);
                Vector2 toSourcePx = _cloneDragStartSourcePx + (toAtlasPx - _cloneDragStartTargetPx);

                var shape = _painter.BrushShape;
                var brushTex = _painter.GetBrushTexture(shape);
                var dirtyRect = _layerManager.PaintCloneStroke2D(
                    fromAtlasPx,
                    toAtlasPx,
                    fromSourcePx,
                    toSourcePx,
                    sampleBuffer,
                    _painter.BrushSize,
                    _painter.BrushHardness,
                    _painter.BrushFlow,
                    _painter.MagicWandTool,
                    shape,
                    brushTex
                );
                _totalStrokeDirtyRect = (_totalStrokeDirtyRect.Size.X == 0) ? dirtyRect : _totalStrokeDirtyRect.Merge(dirtyRect);

                if (_accumulated2DDirtyRect.Size.X > 0)
                {
                    var merged = _accumulated2DDirtyRect.Merge(dirtyRect);
                    if (merged.Size.X > 512 || merged.Size.Y > 512)
                    {
                        if (!string.IsNullOrEmpty(_activeParticleTexturePath) || _layerManager?.ActiveAtlasManager == null)
                        {
                            _layerManager?.UpdateStandaloneComposite(_accumulated2DDirtyRect);
                        }
                        else
                        {
                            _layerManager.UpdateActiveLayerGpuTextureThrottled(_accumulated2DDirtyRect);
                        }
                        _accumulated2DDirtyRect = dirtyRect;
                        _lastStrokeRecompositeMs = Time.GetTicksMsec();
                    }
                    else
                    {
                        _accumulated2DDirtyRect = merged;
                    }
                }
                else
                {
                    _accumulated2DDirtyRect = dirtyRect;
                }

                ulong nowMs = Time.GetTicksMsec();
                if (nowMs - _lastStrokeRecompositeMs >= 25)
                {
                    _lastStrokeRecompositeMs = nowMs;
                    if (!string.IsNullOrEmpty(_activeParticleTexturePath) || _layerManager?.ActiveAtlasManager == null)
                    {
                        _layerManager?.UpdateStandaloneComposite(_accumulated2DDirtyRect);
                    }
                    else
                    {
                        _layerManager.UpdateActiveLayerGpuTextureThrottled(_accumulated2DDirtyRect);
                    }
                }
            }
        }

        public Vector2 AtlasPxToScreen(Vector2 atlasPx)
        {
            return atlasPx * _zoom + _pan;
        }

        private Vector2 ScreenToAtlasPx(Vector2 screenPos)
        {
            return (screenPos - _pan) / _zoom;
        }

        private bool IsAtlasPxInBounds(Vector2 atlasPx, int atlasW, int atlasH)
        {
            return atlasPx.X >= 0 && atlasPx.Y >= 0 && atlasPx.X < atlasW && atlasPx.Y < atlasH;
        }

        private void ZoomAtPoint(Vector2 mousePos, float factor)
        {
            _hasInitialFit = true;
            Vector2 atlasPosBefore = (mousePos - _pan) / _zoom;
            _zoom = Mathf.Clamp(_zoom * factor, 0.05f, 40.0f);
            _pan = mousePos - atlasPosBefore * _zoom;
            _wireframeOverlay?.QueueRedraw();
            _cursorOverlay?.QueueRedraw();
        }

        private bool _isFitDeferredPending = false;
        private int _fitDeferredRetries = 0;

        public void FitToView()
        {
            if (_canvasDrawArea == null || !IsInsideTree()) return;
            if (!IsVisibleInTree() || !Visible)
            {
                _isFitDeferredPending = false;
                _fitDeferredRetries = 0;
                return;
            }

            Vector2 viewSize = _canvasDrawArea.Size;
            if (viewSize.X <= 10 || viewSize.Y <= 10)
            {
                if (!_isFitDeferredPending && _fitDeferredRetries < 2)
                {
                    _isFitDeferredPending = true;
                    _fitDeferredRetries++;
                    CallDeferred(nameof(DeferredFitToView));
                }
                return;
            }

            _isFitDeferredPending = false;
            _fitDeferredRetries = 0;

            int atlasW = _layerManager?.CanvasSize.X ?? 2048;
            int atlasH = _layerManager?.CanvasSize.Y ?? 2048;
            if (atlasW <= 0) atlasW = 2048;
            if (atlasH <= 0) atlasH = 2048;

            float margin = 20.0f;
            float availW = Mathf.Max(viewSize.X - margin * 2.0f, 10.0f);
            float availH = Mathf.Max(viewSize.Y - margin * 2.0f, 10.0f);

            _zoom = Mathf.Clamp(Mathf.Min(availW / atlasW, availH / atlasH), 0.05f, 40.0f);
            Vector2 scaledSize = new Vector2(atlasW, atlasH) * _zoom;
            _pan = (viewSize - scaledSize) * 0.5f;
            _lastDrawAreaSize = viewSize;
            _hasInitialFit = true;
            _wireframeOverlay?.QueueRedraw();
            _cursorOverlay?.QueueRedraw();
            _canvasDrawArea.QueueRedraw();
        }

        private void DeferredFitToView()
        {
            _isFitDeferredPending = false;
            FitToView();
        }
    }
}
