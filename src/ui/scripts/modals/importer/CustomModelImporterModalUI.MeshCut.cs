using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using DeadlockPlayground.Importer;
using DeadlockPlayground.Theming;

namespace DeadlockPlayground.UI
{
    public partial class CustomModelImporterModalUI
    {
        // =========================================================================
        // Inline 3D Mesh Cut / Trim Mode State & UI
        // =========================================================================

        private readonly Dictionary<string, int[]> _originalMeshCutMasks = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int[]> _importedMeshCutMasks = new(StringComparer.OrdinalIgnoreCase);
        private readonly MeshCutEditorCore.MeshCutHistory _meshCutHistory = new();

        private bool _isMeshCutModeActive;
        private MeshCutEditorCore.SurfaceCutSessionData _activeCutSession;
        private MeshCutTool _activeCutTool = MeshCutTool.Lasso;
        private MeshCutReferenceMode _activeCutRefMode = MeshCutReferenceMode.IsolateTarget;
        private bool _cutRestoreMode;
        private bool _cutThroughEnabled = true;
        private bool _cutXRayEnabled = false;
        private bool _cutMirrorX;
        private bool _cutShowGhost = true;
        private bool _cutBoneIncludeChildren = true;
        private float _cutBrushRadius = 0.06f;

        private bool _isCutDraggingLasso;
        private bool _isCutDraggingBox;
        private bool _isCutDraggingBrush;
        private bool _cutBrushMutatedSelection;
        private MeshCutSelectOp _cutDragOp = MeshCutSelectOp.Replace;
        private Vector3 _lastCutBrushWorld;
        private bool _hasLastCutBrushDab;

        // 2D & 3D Overlays
        private MeshCutOverlay2D _meshCutOverlay2D;
        private MeshInstance3D _meshCutSelectedOverlay3D;
        private MeshInstance3D _meshCutGhostOverlay3D;
        private StandardMaterial3D _meshCutSelectMat;
        private StandardMaterial3D _meshCutGhostMat;
        private StandardMaterial3D _meshCutXRayTargetMat;

        // Floating Viewport Cut HUD controls (unified 3-zone Blender-clean layout matching Sculpt & Edit)
        private PanelContainer _meshCutViewportHud;
        private PanelContainer _meshCutLeftRailHud;
        private PanelContainer _meshCutBottomPillHud;
        private Label _lblCutTargetTitle;
        private Label _lblCutStats;
        private readonly Button[] _cutToolButtons = new Button[5];
        private Button _btnCutModeCut;
        private Button _btnCutModeRestore;
        private Button _chkCutThrough;
        private Button _chkCutXRay;
        private Button _chkCutMirrorX;
        private Button _chkCutShowGhost;
        private Button _btnCutShowOthers;
        private Button _btnCutGhostOthers;
        private HBoxContainer _boxCutBrushRow;
        private HSlider _sliderCutBrushRadius;
        private Label _lblCutBrushRadiusVal;
        private HBoxContainer _boxCutBoneRow;
        private OptionButton _optCutBonePicker;
        private CheckBox _chkCutBoneChildren;
        private Button _btnCutSelectBoneApply;
        private Button _btnCutSelected;
        private Button _btnCutKeepOnly;
        private Button _btnCutRestoreSelected;
        private Button _btnCutUndo;
        private Button _btnCutRedo;
        private Button _btnCutResetMesh;
        private Button _btnCutGrow;
        private Button _btnCutShrink;
        private Button _btnCutInvert;
        private Button _btnCutClearSel;
        private int _savedGizmoTargetBeforeCut;

        private bool IsMeshCutActive() => _isMeshCutModeActive && _activeCutSession != null;

        private void SwitchFromMeshCutToSculptOrEdit(bool faceEdit)
        {
            if (!IsMeshCutActive()) return;
            bool isVanilla = _activeCutSession.IsOriginalHeroMesh;
            string targetKey = _activeCutSession.SurfaceKey ?? "";
            if (!isVanilla)
            {
                int sep = targetKey.IndexOf(CustomModelAutoRigger.SurfaceKeepSeparator, StringComparison.Ordinal);
                if (sep > 0) targetKey = targetKey[..sep];
            }
            ExitMeshCutMode();
            EnterImportedSculptModeForMesh(targetKey, isVanillaTarget: isVanilla, startInFaceEdit: faceEdit);
        }

        private static Dictionary<string, int[]> CloneCutMasks(Dictionary<string, int[]> src)
        {
            if (src == null || src.Count == 0) return null;
            var copy = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in src)
            {
                if (!string.IsNullOrWhiteSpace(k) && v != null && v.Length >= 2)
                    copy[k] = (int[])v.Clone();
            }
            return copy.Count > 0 ? copy : null;
        }

        private void SetMeshCutHudVisible(bool visible)
        {
            if (_meshCutViewportHud != null) _meshCutViewportHud.Visible = visible;
            if (_meshCutLeftRailHud != null) _meshCutLeftRailHud.Visible = visible;
            if (_meshCutBottomPillHud != null) _meshCutBottomPillHud.Visible = visible;
        }

        private void BuildMeshCutViewportHud(Control viewportPanel)
        {
            if (viewportPanel == null) return;

            // Mount top-level 2D Lasso/Box overlay directly inside viewportPanel above SubViewportContainer
            _meshCutOverlay2D = new MeshCutOverlay2D { Name = "MeshCutOverlay2D" };
            viewportPanel.AddChild(_meshCutOverlay2D);

            // =====================================================================
            // ZONE 1: SLIM SINGLE-ROW TOP HEADER BAR (matches Sculpt & Edit pixel-for-pixel)
            // [ Target ] | [Sculpt] [Edit] [Cut] | [Mirror] [Others] [Ghost] | [Undo][Redo] [Reset] [Done]
            // =====================================================================
            var topMargin = new MarginContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            topMargin.AddThemeConstantOverride("margin_left", 10);
            topMargin.AddThemeConstantOverride("margin_right", 10);
            topMargin.AddThemeConstantOverride("margin_top", 10);
            viewportPanel.AddChild(topMargin);

            var topPanel = new PanelContainer
            {
                Visible = false,
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
                SizeFlagsVertical = Control.SizeFlags.ShrinkBegin,
                MouseFilter = Control.MouseFilterEnum.Stop
            };
            topPanel.AddThemeStyleboxOverride("panel", GetHudFloatingPanelStyle());
            topMargin.AddChild(topPanel);
            _meshCutViewportHud = topPanel;

            var topPad = new MarginContainer();
            topPad.AddThemeConstantOverride("margin_left", 8);
            topPad.AddThemeConstantOverride("margin_right", 8);
            topPad.AddThemeConstantOverride("margin_top", 5);
            topPad.AddThemeConstantOverride("margin_bottom", 5);
            topPanel.AddChild(topPad);

            var topRow = new HBoxContainer();
            topRow.AddThemeConstantOverride("separation", 5);
            topPad.AddChild(topRow);

            _lblCutTargetTitle = new Label
            {
                Text = "Cut Mesh",
                CustomMinimumSize = new Vector2(110, 0),
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
            };
            ImporterStyle.ApplyFontSize(_lblCutTargetTitle, ImporterStyle.FontHint);
            _accentLabels.Add(_lblCutTargetTitle);
            topRow.AddChild(_lblCutTargetTitle);

            topRow.AddChild(CreateViewportHudSeparator());

            var btnCutToSculpt = CreateHudIconButton("res://assets/at-icons/brush.svg", "Switch to Sculpt Mode on this mesh", toggle: true, pressed: false, size: 68, iconPx: 14, text: "Sculpt");
            btnCutToSculpt.Pressed += () => SwitchFromMeshCutToSculptOrEdit(faceEdit: false);
            topRow.AddChild(btnCutToSculpt);

            var btnCutToEdit = CreateHudIconButton("res://assets/at-icons/face.svg", "Switch to Edit Mode (Faces, Extrude, Fill, Flip) on this mesh", toggle: true, pressed: false, size: 58, iconPx: 14, text: "Edit");
            btnCutToEdit.Pressed += () => SwitchFromMeshCutToSculptOrEdit(faceEdit: true);
            topRow.AddChild(btnCutToEdit);

            var btnCutActiveTab = CreateHudIconButton("res://assets/at-icons/scissors.svg", "Active: Cut Mode", toggle: true, pressed: true, size: 56, iconPx: 14, text: "Cut");
            ApplyHudSubtleToggleVisual(btnCutActiveTab, true);
            topRow.AddChild(btnCutActiveTab);

            topRow.AddChild(CreateViewportHudSeparator());

            _chkCutMirrorX = CreateHudIconButton("res://assets/at-icons/mirror_horizontally.svg", "Mirror X (M) — symmetrically mirror selections across left/right", toggle: true, pressed: _cutMirrorX);
            _chkCutMirrorX.Toggled += (on) => { _cutMirrorX = on; ApplyHudSubtleToggleVisual(_chkCutMirrorX, on); };
            topRow.AddChild(_chkCutMirrorX);

            _btnCutShowOthers = CreateHudIconButton("res://assets/at-icons/eye.svg", "Show/hide other hero & accessory meshes (hidden by default for unobstructed cutting)", toggle: true, pressed: false);
            _btnCutShowOthers.Toggled += (showOthers) =>
            {
                if (!showOthers)
                {
                    _activeCutRefMode = MeshCutReferenceMode.IsolateTarget;
                    _btnCutGhostOthers?.SetPressedNoSignal(false);
                    ApplyHudSubtleToggleVisual(_btnCutGhostOthers, false);
                }
                else
                {
                    _activeCutRefMode = (_btnCutGhostOthers?.ButtonPressed ?? false)
                        ? MeshCutReferenceMode.GhostOthers
                        : MeshCutReferenceMode.FitCheck;
                }
                if (_btnCutGhostOthers != null) _btnCutGhostOthers.Disabled = !showOthers;
                ApplyHudSubtleToggleVisual(_btnCutShowOthers, showOthers);
                ApplyMeshCutReferenceContext();
            };
            topRow.AddChild(_btnCutShowOthers);

            _btnCutGhostOthers = CreateHudIconButton("res://assets/at-icons/ghost.svg", "Ghost other meshes semi-transparent (requires Show Other Meshes)", toggle: true, pressed: false);
            _btnCutGhostOthers.Disabled = true;
            _btnCutGhostOthers.Toggled += (ghost) =>
            {
                if (!(_btnCutShowOthers?.ButtonPressed ?? false)) return;
                _activeCutRefMode = ghost ? MeshCutReferenceMode.GhostOthers : MeshCutReferenceMode.FitCheck;
                ApplyHudSubtleToggleVisual(_btnCutGhostOthers, ghost);
                ApplyMeshCutReferenceContext();
            };
            topRow.AddChild(_btnCutGhostOthers);

            topRow.AddChild(CreateViewportHudSeparator());

            _btnCutUndo = CreateHudIconButton("res://assets/at-icons/undo.svg", "Undo last cut or selection change (Ctrl+Z)");
            _btnCutUndo.Disabled = true;
            _btnCutUndo.Pressed += OnMeshCutUndoPressed;
            topRow.AddChild(_btnCutUndo);

            _btnCutRedo = CreateHudIconButton("res://assets/at-icons/redo.svg", "Redo last undone action (Ctrl+Y / Ctrl+Shift+Z)");
            _btnCutRedo.Disabled = true;
            _btnCutRedo.Pressed += OnMeshCutRedoPressed;
            topRow.AddChild(_btnCutRedo);

            _btnCutResetMesh = CreateHudIconButton("res://assets/at-icons/arrow_counterclockwise.svg", "Restore all cut triangles on this mesh back to original (undoable)");
            _btnCutResetMesh.Disabled = true;
            _btnCutResetMesh.Pressed += OnMeshCutResetPressed;
            topRow.AddChild(_btnCutResetMesh);

            var btnDone = CreateHudIconButton("res://assets/at-icons/checkmark.svg", "Exit Mesh Cut Mode and keep your changes (Esc)", size: 66, iconPx: 14, text: "Done", variation: "ImporterPrimaryButton");
            btnDone.Pressed += ExitMeshCutMode;
            topRow.AddChild(btnDone);

            // =====================================================================
            // ZONE 2: LEFT VERTICAL BLENDER-STYLE ICON TOOL RAIL
            // =====================================================================
            var leftMargin = new MarginContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            leftMargin.AddThemeConstantOverride("margin_left", 10);
            leftMargin.AddThemeConstantOverride("margin_top", 52);
            leftMargin.AddThemeConstantOverride("margin_bottom", 56);
            viewportPanel.AddChild(leftMargin);

            var railPanel = new PanelContainer
            {
                Visible = false,
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Stop
            };
            railPanel.AddThemeStyleboxOverride("panel", GetHudFloatingPanelStyle());
            leftMargin.AddChild(railPanel);
            _meshCutLeftRailHud = railPanel;

            var railPad = new MarginContainer();
            railPad.AddThemeConstantOverride("margin_left", 5);
            railPad.AddThemeConstantOverride("margin_right", 5);
            railPad.AddThemeConstantOverride("margin_top", 6);
            railPad.AddThemeConstantOverride("margin_bottom", 6);
            railPanel.AddChild(railPad);

            var railRoot = new VBoxContainer();
            railRoot.AddThemeConstantOverride("separation", 4);
            railPad.AddChild(railRoot);

            (string Tip, string Icon, MeshCutTool Tool)[] toolDefs =
            {
                ("Lasso Select (L) — freehand 2D polygon (Shift: +Add, Alt: -Sub)", "res://assets/at-icons/lasso.svg", MeshCutTool.Lasso),
                ("Box Select (B) — drag 2D marquee box (Shift: +Add, Alt: -Sub)", "res://assets/at-icons/selection_square.svg", MeshCutTool.Box),
                ("Brush Select (P) — paint-select triangles in 3D ([ / ] resizes, Alt: -Sub)", "res://assets/at-icons/selection_circle.svg", MeshCutTool.Brush),
                ("Island Select (I) — click any triangle to select its connected island", "res://assets/at-icons/mesh_polygon.svg", MeshCutTool.Island),
                ("Bone Region Select (K) — select triangles weighted to a skeleton bone", "res://assets/at-icons/bone.svg", MeshCutTool.BoneRegion)
            };

            for (int i = 0; i < toolDefs.Length; i++)
            {
                var def = toolDefs[i];
                var tb = CreateHudIconButton(def.Icon, def.Tip, toggle: true, pressed: def.Tool == _activeCutTool, size: 32, iconPx: 17);
                MeshCutTool capturedTool = def.Tool;
                tb.Pressed += () => SetActiveMeshCutTool(capturedTool);
                _cutToolButtons[i] = tb;
                railRoot.AddChild(tb);
            }

            railRoot.AddChild(new HSeparator());

            _btnCutModeCut = CreateHudIconButton("res://assets/at-icons/scissors.svg", "Cut Mode — select visible triangles to cut away or isolate", toggle: true, pressed: true, size: 32, iconPx: 17);
            _btnCutModeCut.Pressed += () => SetMeshCutRestoreMode(false);
            railRoot.AddChild(_btnCutModeCut);

            _btnCutModeRestore = CreateHudIconButton("res://assets/at-icons/arrow_counterclockwise.svg", "Restore Mode — select previously cut (red ghost) triangles to bring them back", toggle: true, pressed: false, size: 32, iconPx: 17);
            _btnCutModeRestore.Pressed += () => SetMeshCutRestoreMode(true);
            railRoot.AddChild(_btnCutModeRestore);

            railRoot.AddChild(new HSeparator());

            _btnCutSelected = CreateHudIconButton("res://assets/at-icons/trash_can.svg", "Cut Selected Triangles (Del / X) — non-destructive, undoable", size: 32, iconPx: 17);
            _btnCutSelected.Disabled = true;
            _btnCutSelected.AddThemeColorOverride("icon_normal_color", new Color(1.0f, 0.48f, 0.46f));
            _btnCutSelected.Pressed += OnMeshCutDeleteSelectedPressed;
            railRoot.AddChild(_btnCutSelected);

            _btnCutKeepOnly = CreateHudIconButton("res://assets/at-icons/checkmark.svg", "Keep Only Selected (Shift+X) — cut everything else away", size: 32, iconPx: 17);
            _btnCutKeepOnly.Disabled = true;
            _btnCutKeepOnly.AddThemeColorOverride("icon_normal_color", new Color(0.42f, 0.92f, 0.60f));
            _btnCutKeepOnly.Pressed += OnMeshCutKeepOnlySelectedPressed;
            railRoot.AddChild(_btnCutKeepOnly);

            _btnCutRestoreSelected = CreateHudIconButton("res://assets/at-icons/plus_sign_in_square.svg", "Restore Selected Cut Triangles (Del / Enter)", size: 32, iconPx: 17);
            _btnCutRestoreSelected.Visible = false;
            _btnCutRestoreSelected.Disabled = true;
            _btnCutRestoreSelected.AddThemeColorOverride("icon_normal_color", new Color(0.32f, 0.90f, 0.98f));
            _btnCutRestoreSelected.Pressed += OnMeshCutRestoreSelectedPressed;
            railRoot.AddChild(_btnCutRestoreSelected);

            // =====================================================================
            // ZONE 3: SINGLE-LINE CONTEXTUAL BOTTOM OPTIONS PILL
            // =====================================================================
            var bottomMargin = new MarginContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            bottomMargin.AddThemeConstantOverride("margin_left", 10);
            bottomMargin.AddThemeConstantOverride("margin_right", 10);
            bottomMargin.AddThemeConstantOverride("margin_bottom", 12);
            viewportPanel.AddChild(bottomMargin);

            var bottomPanel = new PanelContainer
            {
                Visible = false,
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
                SizeFlagsVertical = Control.SizeFlags.ShrinkEnd,
                MouseFilter = Control.MouseFilterEnum.Stop
            };
            bottomPanel.AddThemeStyleboxOverride("panel", GetHudFloatingPanelStyle());
            bottomMargin.AddChild(bottomPanel);
            _meshCutBottomPillHud = bottomPanel;

            var bottomPad = new MarginContainer();
            bottomPad.AddThemeConstantOverride("margin_left", 10);
            bottomPad.AddThemeConstantOverride("margin_right", 10);
            bottomPad.AddThemeConstantOverride("margin_top", 5);
            bottomPad.AddThemeConstantOverride("margin_bottom", 5);
            bottomPanel.AddChild(bottomPad);

            var bottomStack = new VBoxContainer();
            bottomStack.AddThemeConstantOverride("separation", 5);
            bottomPad.AddChild(bottomStack);

            // Tool-specific conditional Brush / Bone rows (appear above main pill only when Brush or Bone is active)
            _boxCutBrushRow = new HBoxContainer { Visible = false };
            _boxCutBrushRow.AddThemeConstantOverride("separation", 6);
            var lblBR = new Label { Text = "Brush Size", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            ImporterStyle.ApplyHintStyle(lblBR, wrap: false);
            _boxCutBrushRow.AddChild(lblBR);
            _sliderCutBrushRadius = new HSlider
            {
                MinValue = 0.01, MaxValue = 0.25, Step = 0.005, Value = _cutBrushRadius,
                CustomMinimumSize = new Vector2(130, 20),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                FocusMode = Control.FocusModeEnum.None
            };
            _lblCutBrushRadiusVal = new Label { Text = $"{_cutBrushRadius:F2}m", CustomMinimumSize = new Vector2(44, 0), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            ImporterStyle.ApplyHintStyle(_lblCutBrushRadiusVal, wrap: false);
            _sliderCutBrushRadius.ValueChanged += (v) =>
            {
                _cutBrushRadius = (float)v;
                if (_lblCutBrushRadiusVal != null) _lblCutBrushRadiusVal.Text = $"{v:F2}m";
            };
            _boxCutBrushRow.AddChild(_sliderCutBrushRadius);
            _boxCutBrushRow.AddChild(_lblCutBrushRadiusVal);
            bottomStack.AddChild(_boxCutBrushRow);

            _boxCutBoneRow = new HBoxContainer { Visible = false };
            _boxCutBoneRow.AddThemeConstantOverride("separation", 6);
            var lblBone = new Label { Text = "Bone", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            ImporterStyle.ApplyHintStyle(lblBone, wrap: false);
            _boxCutBoneRow.AddChild(lblBone);
            _optCutBonePicker = new OptionButton
            {
                CustomMinimumSize = new Vector2(150, 26),
                FocusMode = Control.FocusModeEnum.None,
                TooltipText = "Pick a bone to select all triangles influenced by it (or click directly on the mesh in 3D)"
            };
            ConfigureOptionButton(_optCutBonePicker, 150);
            _boxCutBoneRow.AddChild(_optCutBonePicker);

            _chkCutBoneChildren = new CheckBox
            {
                Text = "+Children",
                ButtonPressed = _cutBoneIncludeChildren,
                FocusMode = Control.FocusModeEnum.None,
                TooltipText = "Also include all descendant bones (e.g. picking hand_L selects all 5 fingers too)"
            };
            ImporterStyle.ApplyFontSize(_chkCutBoneChildren, ImporterStyle.FontHint);
            _chkCutBoneChildren.Toggled += (on) => _cutBoneIncludeChildren = on;
            _boxCutBoneRow.AddChild(_chkCutBoneChildren);

            _btnCutSelectBoneApply = CreateViewportHudButton("Select", 56, 24, tip: "Select all triangles weighted to the chosen bone");
            _btnCutSelectBoneApply.Pressed += OnMeshCutSelectChosenBonePressed;
            _boxCutBoneRow.AddChild(_btnCutSelectBoneApply);
            bottomStack.AddChild(_boxCutBoneRow);

            // Main single-line bottom pill: modifiers + selection helpers + live tri stats
            var mainPillRow = new HBoxContainer();
            mainPillRow.AddThemeConstantOverride("separation", 5);
            bottomStack.AddChild(mainPillRow);

            _chkCutThrough = CreateHudIconButton("res://assets/at-icons/box_wireframe.svg", "Cut Through (T) — select front & back faces simultaneously", toggle: true, pressed: _cutThroughEnabled, size: 28, iconPx: 15);
            _chkCutThrough.Toggled += (on) => { _cutThroughEnabled = on; ApplyHudSubtleToggleVisual(_chkCutThrough, on); RefreshMeshCutOverlays3D(); };
            mainPillRow.AddChild(_chkCutThrough);

            _chkCutXRay = CreateHudIconButton("res://assets/at-icons/eye.svg", "X-Ray View (Z) — semi-transparent mesh with see-through highlights", toggle: true, pressed: _cutXRayEnabled, size: 28, iconPx: 15);
            _chkCutXRay.Toggled += (on) => { _cutXRayEnabled = on; ApplyHudSubtleToggleVisual(_chkCutXRay, on); ApplyMeshCutReferenceContext(); RefreshMeshCutOverlays3D(); };
            mainPillRow.AddChild(_chkCutXRay);

            _chkCutShowGhost = CreateHudIconButton("res://assets/at-icons/ghost.svg", "Show Cut Ghost — display already-cut triangles as a faint red ghost", toggle: true, pressed: _cutShowGhost, size: 28, iconPx: 15);
            _chkCutShowGhost.Toggled += (on) => { _cutShowGhost = on; ApplyHudSubtleToggleVisual(_chkCutShowGhost, on); RefreshMeshCutOverlays3D(); };
            mainPillRow.AddChild(_chkCutShowGhost);

            mainPillRow.AddChild(CreateViewportHudSeparator());

            _btnCutGrow = CreateHudIconButton("res://assets/at-icons/plus_sign_in_square.svg", "Grow selection (+)", size: 28, iconPx: 15);
            _btnCutGrow.Pressed += OnMeshCutGrowPressed;
            mainPillRow.AddChild(_btnCutGrow);

            _btnCutShrink = CreateHudIconButton("res://assets/at-icons/dash_in_square.svg", "Shrink selection (-)", size: 28, iconPx: 15);
            _btnCutShrink.Pressed += OnMeshCutShrinkPressed;
            mainPillRow.AddChild(_btnCutShrink);

            _btnCutInvert = CreateHudIconButton("res://assets/at-icons/reverse.svg", "Invert selection (Ctrl+I)", size: 28, iconPx: 15);
            _btnCutInvert.Pressed += OnMeshCutInvertPressed;
            mainPillRow.AddChild(_btnCutInvert);

            _btnCutClearSel = CreateHudIconButton("res://assets/at-icons/cross.svg", "Clear selection (Ctrl+D)", size: 28, iconPx: 14);
            _btnCutClearSel.Pressed += OnMeshCutClearSelectionPressed;
            mainPillRow.AddChild(_btnCutClearSel);

            mainPillRow.AddChild(CreateViewportHudSeparator());

            _lblCutStats = new Label { Text = "0 / 0 tris", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            ImporterStyle.ApplyHintStyle(_lblCutStats, wrap: false);
            _secondaryLabels.Add(_lblCutStats);
            mainPillRow.AddChild(_lblCutStats);
        }

        // =========================================================================
        // Enter / Exit Inline Mesh Cut Mode
        // =========================================================================

        private void EnterMeshCutModeForOriginalHero(string keepKey, string displayName)
        {
            if (_previewHeroClone == null || !GodotObject.IsInstanceValid(_previewHeroClone) || string.IsNullOrWhiteSpace(keepKey))
                return;

            // Ensure Partial mode & this hero part is kept visible so the user can see and cut it cleanly
            if (_workflowIntent != ImportWorkflowIntent.AccessoryAddOrReplace && _optReplaceMode != null && _optReplaceMode.Selected != 1)
            {
                _optReplaceMode.Select(1);
                SyncReplaceModeUI(1);
            }
            foreach (var chk in _heroKeepCheckboxes)
            {
                if (GodotObject.IsInstanceValid(chk) && chk.HasMeta("SubmeshName") &&
                    string.Equals(chk.GetMeta("SubmeshName").AsString(), keepKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (!chk.ButtonPressed) chk.ButtonPressed = true;
                    break;
                }
            }

            if (!TryResolvePreviewHeroSurface(keepKey, out var targetMi, out int surfIdx))
            {
                SetBottomStatus($"Could not locate hero surface '{displayName}' in 3D preview.", StatusTone.Warning);
                return;
            }

            string canonicalKey = CustomModelAutoRigger.MakeOriginalSurfaceDeformKey(targetMi, surfIdx);
            int[] existingRle = null;
            if (!_originalMeshCutMasks.TryGetValue(canonicalKey, out existingRle))
                _originalMeshCutMasks.TryGetValue(keepKey, out existingRle);

            BeginMeshCutSession(
                targetMi,
                surfIdx,
                canonicalKey,
                displayName,
                isOriginalHeroMesh: true,
                existingRle);
        }

        private void EnterMeshCutModeForImportedMesh(string rawMeshName, string displayName)
        {
            if (string.IsNullOrWhiteSpace(rawMeshName)) return;

            // Ensure the imported part is enabled
            foreach (var chk in _importedSubmeshCheckboxes)
            {
                if (GodotObject.IsInstanceValid(chk) && chk.HasMeta("SubmeshName") &&
                    string.Equals(chk.GetMeta("SubmeshName").AsString(), rawMeshName, StringComparison.OrdinalIgnoreCase))
                {
                    if (!chk.ButtonPressed) chk.ButtonPressed = true;
                    break;
                }
            }

            MeshInstance3D targetMi = null;
            int surfIdx = 0;

            // Prefer rigged preview mesh so Bone-Region select and live animations work seamlessly!
            if (_previewRiggedContainer != null && GodotObject.IsInstanceValid(_previewRiggedContainer))
            {
                foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewRiggedContainer))
                {
                    if (mi?.Mesh == null) continue;
                    string srcName = mi.HasMeta("SourceMeshName") ? mi.GetMeta("SourceMeshName").AsString() : mi.Name.ToString();
                    if (string.Equals(srcName, rawMeshName, StringComparison.OrdinalIgnoreCase))
                    {
                        targetMi = mi;
                        surfIdx = 0; // Rigged container splits per surface into 1-surface MeshInstance3D
                        break;
                    }
                }
            }

            if (targetMi == null && _previewModelInstance != null && GodotObject.IsInstanceValid(_previewModelInstance))
            {
                foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewModelInstance))
                {
                    if (mi?.Mesh == null) continue;
                    if (string.Equals(mi.Name.ToString(), rawMeshName, StringComparison.OrdinalIgnoreCase))
                    {
                        targetMi = mi;
                        surfIdx = 0;
                        break;
                    }
                }
            }

            if (targetMi == null)
            {
                SetBottomStatus($"Could not locate imported mesh '{displayName}' in 3D preview.", StatusTone.Warning);
                return;
            }

            int srcSurf = targetMi.HasMeta("SourceSurfaceIndex") ? targetMi.GetMeta("SourceSurfaceIndex").AsInt32() : surfIdx;
            string cutKey = CustomModelAutoRigger.MakeSurfaceKeepKey(rawMeshName, srcSurf);
            int[] existingRle = null;
            if (!_importedMeshCutMasks.TryGetValue(cutKey, out existingRle))
                _importedMeshCutMasks.TryGetValue(rawMeshName, out existingRle);

            BeginMeshCutSession(
                targetMi,
                surfIdx,
                cutKey,
                displayName,
                isOriginalHeroMesh: false,
                existingRle);
        }

        private bool TryResolvePreviewHeroSurface(string keepKey, out MeshInstance3D targetMi, out int surfIdx)
        {
            targetMi = null;
            surfIdx = 0;
            if (_previewHeroClone == null || !GodotObject.IsInstanceValid(_previewHeroClone)) return false;

            string expectedMesh = keepKey;
            int expectedSurf = -1;
            const string marker = "::surf::";
            int sep = keepKey.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (sep >= 0)
            {
                expectedMesh = keepKey[..sep];
                int.TryParse(keepKey[(sep + marker.Length)..], out expectedSurf);
            }

            foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewHeroClone))
            {
                if (mi?.Mesh == null || IsUnderActivePreviewAccessoryContainer(mi)) continue;
                string nm = mi.Name.ToString();
                if (!string.Equals(nm, expectedMesh, StringComparison.OrdinalIgnoreCase)) continue;
                int s = expectedSurf >= 0 ? expectedSurf : 0;
                if (s < mi.Mesh.GetSurfaceCount())
                {
                    targetMi = mi;
                    surfIdx = s;
                    return true;
                }
            }
            return false;
        }

        private void BeginMeshCutSession(
            MeshInstance3D targetMi,
            int surfIdx,
            string surfaceKey,
            string displayName,
            bool isOriginalHeroMesh,
            int[] existingCutRle)
        {
            // Exit any conflicting viewport edit modes cleanly
            if (_isMeshCutModeActive) ExitMeshCutMode();
            if (IsImportedSculptActive()) ExitImportedSculptMode();
            if (IsWeaponSocketHudActive()) ExitWeaponSocketHud();
            if (_isGizmoEditingSyntheticChain) SetSyntheticChainGizmoActive(false);
            if (_isEditReferenceBonesMode)
            {
                _isEditReferenceBonesMode = false;
                ApplyLandmarkPreviewState();
            }
            if (_btnWeightPaintMode != null && _btnWeightPaintMode.ButtonPressed)
                _btnWeightPaintMode.ButtonPressed = false;
            if (_btnDeformBrushToggle != null && _btnDeformBrushToggle.ButtonPressed)
                _btnDeformBrushToggle.ButtonPressed = false;

            _savedGizmoTargetBeforeCut = _optGizmoTarget?.Selected >= 0 ? _optGizmoTarget.GetItemId(_optGizmoTarget.Selected) : 0;
            if (_savedGizmoTargetBeforeCut != 0) SelectGizmoTargetById(0);

            var session = MeshCutEditorCore.CaptureSurface(
                targetMi,
                surfIdx,
                surfaceKey,
                displayName,
                isOriginalHeroMesh,
                _previewHeroClone,
                _previewHeroSkeleton,
                existingCutRle);

            if (session == null || session.TriCount == 0)
            {
                SetBottomStatus($"Cannot cut '{displayName}' (surface has no triangles).", StatusTone.Warning);
                return;
            }

            _activeCutSession = session;
            _isMeshCutModeActive = true;
            _meshCutHistory.Clear();
            _cutRestoreMode = false;
            // Default to Isolated so all other meshes are hidden for unobstructed cutting!
            _activeCutRefMode = MeshCutReferenceMode.IsolateTarget;
            _btnCutShowOthers?.SetPressedNoSignal(false);
            _btnCutGhostOthers?.SetPressedNoSignal(false);
            if (_btnCutGhostOthers != null) _btnCutGhostOthers.Disabled = true;

            PopulateMeshCutBonePicker();
            EnsureMeshCutOverlays3D();
            SyncMeshCutHudUi();
            ApplyMeshCutReferenceContext();
            RefreshMeshCutOverlays3D();

            SetMeshCutHudVisible(true);
            SetBottomStatus($"Mesh Cut Mode: '{displayName}' ({session.TriCount:N0} tris). Drag to select, Delete to cut, or use Bone + Keep Only.", StatusTone.Info);
        }

        private void ExitMeshCutMode()
        {
            if (!_isMeshCutModeActive) return;

            _isMeshCutModeActive = false;
            _isCutDraggingLasso = false;
            _isCutDraggingBox = false;
            _isCutDraggingBrush = false;
            _meshCutOverlay2D?.Cancel();
            UpdateBrushRingVisual(Vector3.Zero, Vector3.Up, 0.05f, false);

            DestroyMeshCutOverlays3D();
            SetMeshCutHudVisible(false);

            _activeCutSession = null;
            _meshCutHistory.Clear();

            // Restore preview visibilities & materials cleanly
            RestoreMeshCutReferenceContext();
            RefreshAllMeshCutCardBadges();

            if (_savedGizmoTargetBeforeCut != 0)
            {
                SelectGizmoTargetById(_savedGizmoTargetBeforeCut);
                _savedGizmoTargetBeforeCut = 0;
            }
            SetBottomStatus("Exited Mesh Cut Mode.", StatusTone.Info);
        }

        private void EnsureMeshCutOverlays3D()
        {
            DestroyMeshCutOverlays3D();
            if (_activeCutSession?.TargetMeshInstance == null || !GodotObject.IsInstanceValid(_activeCutSession.TargetMeshInstance))
                return;

            var parent = _activeCutSession.TargetMeshInstance.GetParent();
            if (parent == null) return;

            _meshCutSelectMat = MeshCutEditorCore.CreateSelectionOverlayMaterial(_cutRestoreMode);
            _meshCutGhostMat = MeshCutEditorCore.CreateCutGhostOverlayMaterial();

            _meshCutSelectedOverlay3D = new MeshInstance3D
            {
                Name = "MeshCutSelectedOverlay3D",
                Transform = _activeCutSession.TargetMeshInstance.Transform,
                Skin = _activeCutSession.Skin,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            _meshCutSelectedOverlay3D.SetMeta("IsMeshCutOverlay", true);
            _meshCutSelectedOverlay3D.Layers &= ~(uint)(1 << 20); // Clear Visual Layer 21
            parent.AddChild(_meshCutSelectedOverlay3D);
            if (_activeCutSession.Skeleton != null && GodotObject.IsInstanceValid(_activeCutSession.Skeleton))
                _meshCutSelectedOverlay3D.Skeleton = _meshCutSelectedOverlay3D.GetPathTo(_activeCutSession.Skeleton);

            _meshCutGhostOverlay3D = new MeshInstance3D
            {
                Name = "MeshCutGhostOverlay3D",
                Transform = _activeCutSession.TargetMeshInstance.Transform,
                Skin = _activeCutSession.Skin,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            _meshCutGhostOverlay3D.SetMeta("IsMeshCutOverlay", true);
            _meshCutGhostOverlay3D.Layers &= ~(uint)(1 << 20); // Clear Visual Layer 21
            parent.AddChild(_meshCutGhostOverlay3D);
            if (_activeCutSession.Skeleton != null && GodotObject.IsInstanceValid(_activeCutSession.Skeleton))
                _meshCutGhostOverlay3D.Skeleton = _meshCutGhostOverlay3D.GetPathTo(_activeCutSession.Skeleton);
        }

        private void DestroyMeshCutOverlays3D()
        {
            if (_meshCutSelectedOverlay3D != null && GodotObject.IsInstanceValid(_meshCutSelectedOverlay3D))
            {
                _meshCutSelectedOverlay3D.GetParent()?.RemoveChild(_meshCutSelectedOverlay3D);
                _meshCutSelectedOverlay3D.QueueFree();
            }
            _meshCutSelectedOverlay3D = null;

            if (_meshCutGhostOverlay3D != null && GodotObject.IsInstanceValid(_meshCutGhostOverlay3D))
            {
                _meshCutGhostOverlay3D.GetParent()?.RemoveChild(_meshCutGhostOverlay3D);
                _meshCutGhostOverlay3D.QueueFree();
            }
            _meshCutGhostOverlay3D = null;
        }

        private void RefreshMeshCutOverlays3D()
        {
            if (!IsMeshCutActive()) return;

            bool seeThroughHighlight = _cutXRayEnabled || _cutThroughEnabled;
            _meshCutSelectMat = MeshCutEditorCore.CreateSelectionOverlayMaterial(_cutRestoreMode, seeThroughHighlight);
            if (_meshCutSelectedOverlay3D != null && GodotObject.IsInstanceValid(_meshCutSelectedOverlay3D))
            {
                _meshCutSelectedOverlay3D.Visible = true;
                _meshCutSelectedOverlay3D.MaterialOverride = null;
                _meshCutSelectedOverlay3D.Transform = _activeCutSession.TargetMeshInstance.Transform;
                _meshCutSelectedOverlay3D.Mesh = MeshCutEditorCore.BuildTriangleSubsetOverlayMesh(
                    _activeCutSession,
                    _activeCutSession.SelectedTriangles,
                    _meshCutSelectMat);
            }

            if (_meshCutGhostOverlay3D != null && GodotObject.IsInstanceValid(_meshCutGhostOverlay3D))
            {
                bool showGhost = (_cutShowGhost || _cutRestoreMode) && _activeCutSession.CutTriangles.Count > 0;
                _meshCutGhostOverlay3D.Visible = showGhost;
                _meshCutGhostOverlay3D.MaterialOverride = null;
                _meshCutGhostOverlay3D.Transform = _activeCutSession.TargetMeshInstance.Transform;
                _meshCutGhostOverlay3D.Mesh = showGhost
                    ? MeshCutEditorCore.BuildTriangleSubsetOverlayMesh(_activeCutSession, _activeCutSession.CutTriangles, _meshCutGhostMat)
                    : null;
            }
        }

        private bool IsMeshCutOverlayNode(MeshInstance3D mi) =>
            mi != null && (ReferenceEquals(mi, _meshCutSelectedOverlay3D) ||
                           ReferenceEquals(mi, _meshCutGhostOverlay3D) ||
                           (mi.HasMeta("IsMeshCutOverlay") && mi.GetMeta("IsMeshCutOverlay").AsBool()));

        private void ApplyMeshCutReferenceContext()
        {
            if (!IsMeshCutActive()) return;
            var targetMi = _activeCutSession.TargetMeshInstance;

            // First restore normal hero keep/ghost state as baseline
            UpdatePreviewHeroKeepAndGhostMaterials();

            if (_previewRiggedContainer != null && GodotObject.IsInstanceValid(_previewRiggedContainer))
            {
                foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewRiggedContainer))
                {
                    if (mi == null || !GodotObject.IsInstanceValid(mi) || IsMeshCutOverlayNode(mi)) continue;
                    if (ReferenceEquals(mi, targetMi))
                    {
                        mi.Visible = true;
                        mi.MaterialOverride = _cutXRayEnabled
                            ? (_meshCutXRayTargetMat ??= MeshCutEditorCore.CreateXRayTargetMaterial())
                            : null;
                        continue;
                    }
                    if (_activeCutRefMode == MeshCutReferenceMode.IsolateTarget)
                    {
                        mi.Visible = false;
                    }
                    else if (_activeCutRefMode == MeshCutReferenceMode.GhostOthers)
                    {
                        mi.Visible = true;
                        mi.MaterialOverride = _ghostMaterial;
                    }
                    else
                    {
                        mi.Visible = true;
                        mi.MaterialOverride = null;
                    }
                }
            }

            // Also hide unrigged preview model meshes when isolated so they never obstruct cutting!
            if (_previewModelInstance != null && GodotObject.IsInstanceValid(_previewModelInstance))
            {
                foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewModelInstance))
                {
                    if (mi == null || !GodotObject.IsInstanceValid(mi) || IsMeshCutOverlayNode(mi)) continue;
                    if (ReferenceEquals(mi, targetMi))
                    {
                        mi.Visible = true;
                        mi.MaterialOverride = _cutXRayEnabled
                            ? (_meshCutXRayTargetMat ??= MeshCutEditorCore.CreateXRayTargetMaterial())
                            : null;
                        continue;
                    }
                    if (_activeCutRefMode == MeshCutReferenceMode.IsolateTarget)
                    {
                        mi.Visible = false;
                    }
                }
            }

            foreach (var mi in _previewGhostMeshes)
            {
                if (mi == null || !GodotObject.IsInstanceValid(mi) || IsMeshCutOverlayNode(mi)) continue;
                if (ReferenceEquals(mi, targetMi))
                {
                    mi.Visible = true;
                    if (_cutXRayEnabled)
                    {
                        _meshCutXRayTargetMat ??= MeshCutEditorCore.CreateXRayTargetMaterial();
                        mi.MaterialOverride = null;
                        int sc = mi.Mesh?.GetSurfaceCount() ?? 1;
                        for (int s = 0; s < sc; s++)
                        {
                            mi.SetSurfaceOverrideMaterial(s, s == _activeCutSession.SurfaceIndex
                                ? _meshCutXRayTargetMat
                                : (_hiddenSurfaceMaterial ??= CustomModelAutoRigger.CreateHiddenSurfaceMaterial()));
                        }
                    }
                    else if (mi.Mesh != null && mi.Mesh.GetSurfaceCount() > 1 && _activeCutRefMode == MeshCutReferenceMode.IsolateTarget)
                    {
                        // Hide non-target surfaces on the same multi-surface hero mesh when isolated!
                        int sc = mi.Mesh.GetSurfaceCount();
                        _hiddenSurfaceMaterial ??= CustomModelAutoRigger.CreateHiddenSurfaceMaterial();
                        for (int s = 0; s < sc; s++)
                        {
                            if (s != _activeCutSession.SurfaceIndex)
                                mi.SetSurfaceOverrideMaterial(s, _hiddenSurfaceMaterial);
                        }
                    }
                    continue;
                }
                if (_activeCutRefMode == MeshCutReferenceMode.IsolateTarget)
                {
                    mi.Visible = false;
                }
                else if (_activeCutRefMode == MeshCutReferenceMode.GhostOthers)
                {
                    mi.Visible = true;
                    mi.MaterialOverride = _ghostMaterial;
                }
            }
        }

        private void RestoreMeshCutReferenceContext()
        {
            if (_previewRiggedContainer != null && GodotObject.IsInstanceValid(_previewRiggedContainer))
            {
                foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewRiggedContainer))
                {
                    if (mi == null || !GodotObject.IsInstanceValid(mi)) continue;
                    mi.Visible = true;
                    mi.MaterialOverride = null;
                }
            }
            if (_previewModelInstance != null && GodotObject.IsInstanceValid(_previewModelInstance))
            {
                foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewModelInstance))
                {
                    if (mi == null || !GodotObject.IsInstanceValid(mi)) continue;
                    mi.MaterialOverride = null;
                }
                // Only restore preview mesh visibility — NEVER call OnImportedSubmeshesChanged() here,
                // which would re-rig or reset Reference Bones after cutting a vanilla hero or accessory mesh!
                SyncPreviewModelMeshVisibility();
            }
            UpdatePreviewHeroKeepAndGhostMaterials();
        }

        // =========================================================================
        // Tool & Action Handlers
        // =========================================================================

        private void SetActiveMeshCutTool(MeshCutTool tool)
        {
            _activeCutTool = tool;
            // Respect the user's X-Ray toggle instead of silently overriding it on tool switches!
            if (tool != MeshCutTool.Brush)
                UpdateBrushRingVisual(Vector3.Zero, Vector3.Up, 0.05f, false);

            SyncMeshCutHudUi();
        }

        private void SetMeshCutRestoreMode(bool restore)
        {
            if (_cutRestoreMode == restore)
            {
                SyncMeshCutHudUi();
                return;
            }
            _cutRestoreMode = restore;
            _activeCutSession?.SelectedTriangles.Clear();
            SyncMeshCutHudUi();
            RefreshMeshCutOverlays3D();
        }

        private void PopulateMeshCutBonePicker()
        {
            if (_optCutBonePicker == null || !IsMeshCutActive()) return;
            _optCutBonePicker.Clear();
            var weightedBones = MeshCutEditorCore.GetWeightedBonesForSurface(_activeCutSession);
            for (int i = 0; i < weightedBones.Count; i++)
            {
                var (bIdx, bName, tCnt) = weightedBones[i];
                _optCutBonePicker.AddItem($"{bName} ({tCnt:N0} tris)", bIdx);
            }
            if (_optCutBonePicker.ItemCount > 0)
            {
                _optCutBonePicker.Select(0);
                if (_btnCutSelectBoneApply != null) _btnCutSelectBoneApply.Disabled = false;
            }
            else
            {
                _optCutBonePicker.AddItem("(Unweighted / static mesh)", -1);
                _optCutBonePicker.Select(0);
                if (_btnCutSelectBoneApply != null) _btnCutSelectBoneApply.Disabled = true;
            }
        }

        private void SyncMeshCutHudUi()
        {
            if (!IsMeshCutActive()) return;
            var s = _activeCutSession;
            int kept = Math.Max(0, s.TriCount - s.CutTriangles.Count);

            if (_lblCutTargetTitle != null)
            {
                string kind = s.IsOriginalHeroMesh ? "Hero Mesh" : "Custom Mesh";
                _lblCutTargetTitle.Text = $"Cut {kind}: {s.DisplayName}";
            }
            if (_lblCutStats != null)
                _lblCutStats.Text = $"{kept:N0} / {s.TriCount:N0} kept · {s.CutTriangles.Count:N0} cut · {s.SelectedTriangles.Count:N0} sel";

            for (int i = 0; i < _cutToolButtons.Length; i++)
            {
                bool active = i == (int)_activeCutTool;
                _cutToolButtons[i]?.SetPressedNoSignal(active);
                ApplyHudSubtleToggleVisual(_cutToolButtons[i], active);
            }

            _btnCutModeCut?.SetPressedNoSignal(!_cutRestoreMode);
            ApplyHudSubtleToggleVisual(_btnCutModeCut, !_cutRestoreMode);
            _btnCutModeRestore?.SetPressedNoSignal(_cutRestoreMode);
            ApplyHudSubtleToggleVisual(_btnCutModeRestore, _cutRestoreMode);
            _chkCutThrough?.SetPressedNoSignal(_cutThroughEnabled);
            ApplyHudSubtleToggleVisual(_chkCutThrough, _cutThroughEnabled);
            _chkCutXRay?.SetPressedNoSignal(_cutXRayEnabled);
            ApplyHudSubtleToggleVisual(_chkCutXRay, _cutXRayEnabled);
            _chkCutMirrorX?.SetPressedNoSignal(_cutMirrorX);
            ApplyHudSubtleToggleVisual(_chkCutMirrorX, _cutMirrorX);
            _chkCutShowGhost?.SetPressedNoSignal(_cutShowGhost);
            ApplyHudSubtleToggleVisual(_chkCutShowGhost, _cutShowGhost);

            if (_boxCutBrushRow != null) _boxCutBrushRow.Visible = _activeCutTool == MeshCutTool.Brush;
            if (_boxCutBoneRow != null) _boxCutBoneRow.Visible = _activeCutTool == MeshCutTool.BoneRegion;

            bool hasSel = s.SelectedTriangles.Count > 0;
            bool hasCut = s.CutTriangles.Count > 0;
            if (_btnCutSelected != null)
            {
                _btnCutSelected.Visible = !_cutRestoreMode;
                _btnCutSelected.Disabled = !hasSel;
            }
            if (_btnCutKeepOnly != null)
            {
                _btnCutKeepOnly.Visible = !_cutRestoreMode;
                _btnCutKeepOnly.Disabled = !hasSel;
            }
            if (_btnCutRestoreSelected != null)
            {
                _btnCutRestoreSelected.Visible = _cutRestoreMode;
                _btnCutRestoreSelected.Disabled = !hasSel;
            }
            if (_btnCutGrow != null) _btnCutGrow.Disabled = !hasSel;
            if (_btnCutShrink != null) _btnCutShrink.Disabled = !hasSel;
            if (_btnCutClearSel != null) _btnCutClearSel.Disabled = !hasSel;
            if (_btnCutResetMesh != null) _btnCutResetMesh.Disabled = !hasCut;

            if (_btnCutUndo != null)
            {
                _btnCutUndo.Disabled = !_meshCutHistory.CanUndo;
                _btnCutUndo.TooltipText = _meshCutHistory.CanUndo
                    ? $"Undo: {_meshCutHistory.NextUndoLabel} (Ctrl+Z)"
                    : "Nothing to undo";
            }
            if (_btnCutRedo != null)
            {
                _btnCutRedo.Disabled = !_meshCutHistory.CanRedo;
                _btnCutRedo.TooltipText = _meshCutHistory.CanRedo
                    ? $"Redo: {_meshCutHistory.NextRedoLabel} (Ctrl+Y)"
                    : "Nothing to redo";
            }
        }

        private void CommitActiveCutMaskToPreview()
        {
            if (!IsMeshCutActive()) return;
            var s = _activeCutSession;
            var targetDict = s.IsOriginalHeroMesh ? _originalMeshCutMasks : _importedMeshCutMasks;

            if (s.CutTriangles.Count > 0)
                targetDict[s.SurfaceKey] = MeshCutEditorCore.EncodeCutMask(s.CutTriangles);
            else
                targetDict.Remove(s.SurfaceKey);

            if (s.IsOriginalHeroMesh)
            {
                ApplyPreviewHeroDeformation();
            }
            else
            {
                if (_previewRiggedContainer != null && GodotObject.IsInstanceValid(_previewRiggedContainer))
                    CustomModelAutoRigger.ApplyImportedMeshCutMasks(CustomModelAutoRigger.CollectMeshes(_previewRiggedContainer), _importedMeshCutMasks);
                if (_previewModelInstance != null && GodotObject.IsInstanceValid(_previewModelInstance))
                    CustomModelAutoRigger.ApplyImportedMeshCutMasks(CustomModelAutoRigger.CollectMeshes(_previewModelInstance), _importedMeshCutMasks);
            }

            ApplyMeshCutReferenceContext();
            RefreshMeshCutOverlays3D();
            SyncMeshCutHudUi();
            RefreshAllMeshCutCardBadges();
        }

        private void OnMeshCutSelectChosenBonePressed()
        {
            if (!IsMeshCutActive() || _optCutBonePicker == null || _optCutBonePicker.Selected < 0) return;
            int boneIdx = _optCutBonePicker.GetItemId(_optCutBonePicker.Selected);
            if (boneIdx < 0) return;

            var op = Input.IsKeyPressed(Key.Alt)
                ? MeshCutSelectOp.Subtract
                : (Input.IsKeyPressed(Key.Shift) ? MeshCutSelectOp.Add : MeshCutSelectOp.Replace);

            _meshCutHistory.RecordBeforeMutation("Bone Select", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
            if (MeshCutEditorCore.SelectByBoneRegion(_activeCutSession, boneIdx, _cutBoneIncludeChildren, _cutMirrorX, op, _cutRestoreMode))
            {
                RefreshMeshCutOverlays3D();
                SyncMeshCutHudUi();
            }
        }

        private void OnMeshCutGrowPressed()
        {
            if (!IsMeshCutActive() || _activeCutSession.SelectedTriangles.Count == 0) return;
            _meshCutHistory.RecordBeforeMutation("Grow Selection", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
            if (MeshCutEditorCore.GrowSelection(_activeCutSession, _cutRestoreMode))
            {
                RefreshMeshCutOverlays3D();
                SyncMeshCutHudUi();
            }
        }

        private void OnMeshCutShrinkPressed()
        {
            if (!IsMeshCutActive() || _activeCutSession.SelectedTriangles.Count == 0) return;
            _meshCutHistory.RecordBeforeMutation("Shrink Selection", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
            if (MeshCutEditorCore.ShrinkSelection(_activeCutSession, _cutRestoreMode))
            {
                RefreshMeshCutOverlays3D();
                SyncMeshCutHudUi();
            }
        }

        private void OnMeshCutInvertPressed()
        {
            if (!IsMeshCutActive()) return;
            _meshCutHistory.RecordBeforeMutation("Invert Selection", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
            if (MeshCutEditorCore.InvertSelection(_activeCutSession, _cutRestoreMode))
            {
                RefreshMeshCutOverlays3D();
                SyncMeshCutHudUi();
            }
        }

        private void OnMeshCutClearSelectionPressed()
        {
            if (!IsMeshCutActive() || _activeCutSession.SelectedTriangles.Count == 0) return;
            _meshCutHistory.RecordBeforeMutation("Clear Selection", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
            _activeCutSession.SelectedTriangles.Clear();
            RefreshMeshCutOverlays3D();
            SyncMeshCutHudUi();
        }

        private void OnMeshCutDeleteSelectedPressed()
        {
            if (!IsMeshCutActive() || _activeCutSession.SelectedTriangles.Count == 0) return;
            int cnt = _activeCutSession.SelectedTriangles.Count;
            _meshCutHistory.RecordBeforeMutation($"Cut {cnt:N0} tris", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
            int removed = MeshCutEditorCore.CutSelected(_activeCutSession);
            if (removed > 0)
            {
                CommitActiveCutMaskToPreview();
                SetBottomStatus($"Cut {removed:N0} triangle(s) from '{_activeCutSession.DisplayName}'.", StatusTone.Info);
            }
        }

        private void OnMeshCutKeepOnlySelectedPressed()
        {
            if (!IsMeshCutActive() || _activeCutSession.SelectedTriangles.Count == 0) return;
            int keepCnt = _activeCutSession.SelectedTriangles.Count;
            _meshCutHistory.RecordBeforeMutation($"Keep Only {keepCnt:N0} tris", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
            int cut = MeshCutEditorCore.KeepOnlySelected(_activeCutSession);
            CommitActiveCutMaskToPreview();
            SetBottomStatus($"Isolated {keepCnt:N0} triangle(s) on '{_activeCutSession.DisplayName}' (cut {cut:N0}).", StatusTone.Success);
        }

        private void OnMeshCutRestoreSelectedPressed()
        {
            if (!IsMeshCutActive() || _activeCutSession.SelectedTriangles.Count == 0) return;
            int cnt = _activeCutSession.SelectedTriangles.Count;
            _meshCutHistory.RecordBeforeMutation($"Restore {cnt:N0} tris", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
            int restored = MeshCutEditorCore.RestoreSelected(_activeCutSession);
            if (restored > 0)
            {
                CommitActiveCutMaskToPreview();
                SetBottomStatus($"Restored {restored:N0} triangle(s) on '{_activeCutSession.DisplayName}'.", StatusTone.Info);
            }
        }

        private void OnMeshCutResetPressed()
        {
            if (!IsMeshCutActive() || _activeCutSession.CutTriangles.Count == 0) return;
            _meshCutHistory.RecordBeforeMutation("Reset Mesh", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
            int restored = MeshCutEditorCore.RestoreAll(_activeCutSession);
            if (restored > 0)
            {
                CommitActiveCutMaskToPreview();
                SetBottomStatus($"Restored all {restored:N0} cut triangle(s) on '{_activeCutSession.DisplayName}'.", StatusTone.Info);
            }
        }

        private void OnMeshCutUndoPressed()
        {
            if (!IsMeshCutActive()) return;
            if (_meshCutHistory.TryUndo(_activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles, _activeCutSession.TriCount, out string label))
            {
                CommitActiveCutMaskToPreview();
                SetBottomStatus($"Undid '{label}'.", StatusTone.Info);
            }
        }

        private void OnMeshCutRedoPressed()
        {
            if (!IsMeshCutActive()) return;
            if (_meshCutHistory.TryRedo(_activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles, _activeCutSession.TriCount, out string label))
            {
                CommitActiveCutMaskToPreview();
                SetBottomStatus($"Redid '{label}'.", StatusTone.Info);
            }
        }

        // =========================================================================
        // 3D Viewport Mouse & Keyboard Routing
        // =========================================================================

        private static MeshCutSelectOp ResolveSelectOpFromModifiers(InputEventWithModifiers mod, bool defaultAdd)
        {
            if (mod.AltPressed) return MeshCutSelectOp.Subtract;
            if (mod.ShiftPressed) return MeshCutSelectOp.Add;
            return defaultAdd ? MeshCutSelectOp.Add : MeshCutSelectOp.Replace;
        }

        private bool HandleMeshCutInput(InputEvent @event)
        {
            if (!IsMeshCutActive() || _previewCamera == null) return false;

            // Allow Right/Middle drag to orbit/pan and Wheel to zoom seamlessly while in Cut Mode!
            if (@event is InputEventMouseButton mbOrbit)
            {
                if (mbOrbit.ButtonIndex == MouseButton.Right)
                {
                    if (mbOrbit.Pressed)
                    {
                        if (mbOrbit.ShiftPressed) _isPanning = true;
                        else _isOrbiting = true;
                        _lastMousePos = mbOrbit.Position;
                    }
                    else
                    {
                        _isOrbiting = false;
                        _isPanning = false;
                    }
                    GetViewport().SetInputAsHandled();
                    return true;
                }
                if (mbOrbit.ButtonIndex == MouseButton.Middle ||
                    mbOrbit.ButtonIndex == MouseButton.WheelUp ||
                    mbOrbit.ButtonIndex == MouseButton.WheelDown)
                {
                    return false; // Let standard viewport camera zoom/orbit handle MMB & wheel
                }
            }

            if (@event is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
            {
                if (mb.Pressed)
                {
                    _isOrbiting = false;
                    _isPanning = false;
                    MeshCutEditorCore.UpdatePosedGeometry(_activeCutSession);
                    _cutDragOp = ResolveSelectOpFromModifiers(mb, defaultAdd: _activeCutTool == MeshCutTool.Brush);

                    switch (_activeCutTool)
                    {
                        case MeshCutTool.Lasso:
                            _isCutDraggingLasso = true;
                            _meshCutOverlay2D?.BeginLasso(mb.Position, _cutDragOp, _cutRestoreMode);
                            GetViewport().SetInputAsHandled();
                            return true;

                        case MeshCutTool.Box:
                            _isCutDraggingBox = true;
                            _meshCutOverlay2D?.BeginBox(mb.Position, _cutDragOp, _cutRestoreMode);
                            GetViewport().SetInputAsHandled();
                            return true;

                        case MeshCutTool.Brush:
                        {
                            Vector3 orig = _previewCamera.ProjectRayOrigin(mb.Position);
                            Vector3 dir = _previewCamera.ProjectRayNormal(mb.Position);
                            if (MeshCutEditorCore.RaycastTriangle(_activeCutSession, orig, dir, _cutRestoreMode, out _, out var hitPt, out var hitNorm))
                            {
                                _meshCutHistory.RecordBeforeMutation("Brush Select", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
                                _isCutDraggingBrush = true;
                                _hasLastCutBrushDab = true;
                                _lastCutBrushWorld = hitPt;
                                _cutBrushMutatedSelection = MeshCutEditorCore.SelectByBrush(
                                    _activeCutSession, _previewCamera, hitPt, orig, dir, _cutBrushRadius,
                                    _cutDragOp, _cutThroughEnabled, _cutMirrorX, _cutRestoreMode);
                                UpdateBrushRingVisual(hitPt, hitNorm, _cutBrushRadius, true);
                                if (_cutBrushMutatedSelection)
                                {
                                    RefreshMeshCutOverlays3D();
                                    SyncMeshCutHudUi();
                                }
                            }
                            GetViewport().SetInputAsHandled();
                            return true;
                        }

                        case MeshCutTool.Island:
                        {
                            Vector3 orig = _previewCamera.ProjectRayOrigin(mb.Position);
                            Vector3 dir = _previewCamera.ProjectRayNormal(mb.Position);
                            if (MeshCutEditorCore.RaycastTriangle(_activeCutSession, orig, dir, _cutRestoreMode, out int hitTri, out _, out _))
                            {
                                _meshCutHistory.RecordBeforeMutation("Island Select", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
                                if (MeshCutEditorCore.SelectByIsland(_activeCutSession, hitTri, _cutDragOp, _cutMirrorX, _cutRestoreMode))
                                {
                                    RefreshMeshCutOverlays3D();
                                    SyncMeshCutHudUi();
                                }
                            }
                            GetViewport().SetInputAsHandled();
                            return true;
                        }

                        case MeshCutTool.BoneRegion:
                        {
                            Vector3 orig = _previewCamera.ProjectRayOrigin(mb.Position);
                            Vector3 dir = _previewCamera.ProjectRayNormal(mb.Position);
                            if (MeshCutEditorCore.RaycastTriangle(_activeCutSession, orig, dir, _cutRestoreMode, out int hitTri, out _, out _))
                            {
                                int boneIdx = _activeCutSession.TriDominantBone[hitTri];
                                if (boneIdx >= 0)
                                {
                                    // Sync bone picker dropdown to clicked bone
                                    if (_optCutBonePicker != null)
                                    {
                                        for (int i = 0; i < _optCutBonePicker.ItemCount; i++)
                                        {
                                            if (_optCutBonePicker.GetItemId(i) == boneIdx)
                                            {
                                                _optCutBonePicker.Select(i);
                                                break;
                                            }
                                        }
                                    }
                                    string bName = _activeCutSession.Skeleton?.GetBoneName(boneIdx) ?? $"Bone {boneIdx}";
                                    _meshCutHistory.RecordBeforeMutation($"Bone Select ({bName})", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
                                    if (MeshCutEditorCore.SelectByBoneRegion(_activeCutSession, boneIdx, _cutBoneIncludeChildren, _cutMirrorX, _cutDragOp, _cutRestoreMode))
                                    {
                                        RefreshMeshCutOverlays3D();
                                        SyncMeshCutHudUi();
                                        SetBottomStatus($"Selected bone region '{bName}'{(_cutBoneIncludeChildren ? " + children" : "")}{(_cutMirrorX ? " (mirrored)" : "")}.", StatusTone.Info);
                                    }
                                }
                            }
                            GetViewport().SetInputAsHandled();
                            return true;
                        }
                    }
                }
                else
                {
                    if (_isCutDraggingLasso)
                    {
                        _isCutDraggingLasso = false;
                        var poly = _meshCutOverlay2D?.EndLasso();
                        if (poly != null && poly.Length >= 3)
                        {
                            _meshCutHistory.RecordBeforeMutation("Lasso Select", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
                            if (MeshCutEditorCore.SelectByLasso(_activeCutSession, _previewCamera, poly, _cutDragOp, _cutThroughEnabled, _cutMirrorX, _cutRestoreMode))
                            {
                                RefreshMeshCutOverlays3D();
                                SyncMeshCutHudUi();
                            }
                        }
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                    if (_isCutDraggingBox)
                    {
                        _isCutDraggingBox = false;
                        Rect2 rect = _meshCutOverlay2D?.EndBox() ?? new Rect2();
                        if (rect.Size.X >= 3f || rect.Size.Y >= 3f)
                        {
                            _meshCutHistory.RecordBeforeMutation("Box Select", _activeCutSession.CutTriangles, _activeCutSession.SelectedTriangles);
                            if (MeshCutEditorCore.SelectByBox(_activeCutSession, _previewCamera, rect, _cutDragOp, _cutThroughEnabled, _cutMirrorX, _cutRestoreMode))
                            {
                                RefreshMeshCutOverlays3D();
                                SyncMeshCutHudUi();
                            }
                        }
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                    if (_isCutDraggingBrush)
                    {
                        _isCutDraggingBrush = false;
                        _hasLastCutBrushDab = false;
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                }
            }
            else if (@event is InputEventMouseMotion mm)
            {
                if (_isOrbiting || _isPanning) return false;

                if (_isCutDraggingLasso)
                {
                    _meshCutOverlay2D?.AppendLassoPoint(mm.Position);
                    GetViewport().SetInputAsHandled();
                    return true;
                }
                if (_isCutDraggingBox)
                {
                    _meshCutOverlay2D?.UpdateBox(mm.Position);
                    GetViewport().SetInputAsHandled();
                    return true;
                }
                if (_activeCutTool == MeshCutTool.Brush)
                {
                    MeshCutEditorCore.UpdatePosedGeometry(_activeCutSession);
                    Vector3 orig = _previewCamera.ProjectRayOrigin(mm.Position);
                    Vector3 dir = _previewCamera.ProjectRayNormal(mm.Position);
                    if (MeshCutEditorCore.RaycastTriangle(_activeCutSession, orig, dir, _cutRestoreMode, out _, out var hitPt, out var hitNorm))
                    {
                        UpdateBrushRingVisual(hitPt, hitNorm, _cutBrushRadius, true);
                        if (_isCutDraggingBrush)
                        {
                            float step = MathF.Max(0.004f, _cutBrushRadius * 0.18f);
                            if (!_hasLastCutBrushDab || hitPt.DistanceSquaredTo(_lastCutBrushWorld) >= step * step)
                            {
                                _lastCutBrushWorld = hitPt;
                                _hasLastCutBrushDab = true;
                                if (MeshCutEditorCore.SelectByBrush(
                                    _activeCutSession, _previewCamera, hitPt, orig, dir, _cutBrushRadius,
                                    _cutDragOp, _cutThroughEnabled, _cutMirrorX, _cutRestoreMode))
                                {
                                    RefreshMeshCutOverlays3D();
                                    SyncMeshCutHudUi();
                                }
                            }
                            GetViewport().SetInputAsHandled();
                            return true;
                        }
                    }
                    else
                    {
                        UpdateBrushRingVisual(Vector3.Zero, Vector3.Up, 0.05f, false);
                    }
                }
            }

            return false;
        }

        private bool HandleMeshCutKeyShortcut(InputEventKey key)
        {
            if (!IsMeshCutActive()) return false;

            if (key.CtrlPressed && key.Keycode == Key.Z)
            {
                if (key.ShiftPressed) OnMeshCutRedoPressed();
                else OnMeshCutUndoPressed();
                return true;
            }
            if (key.CtrlPressed && key.Keycode == Key.Y)
            {
                OnMeshCutRedoPressed();
                return true;
            }
            if (key.CtrlPressed && key.Keycode == Key.I)
            {
                OnMeshCutInvertPressed();
                return true;
            }
            if (key.CtrlPressed && key.Keycode == Key.D)
            {
                OnMeshCutClearSelectionPressed();
                return true;
            }
            if (key.Keycode == Key.Delete || (!key.CtrlPressed && !key.ShiftPressed && key.Keycode == Key.X))
            {
                if (_cutRestoreMode) OnMeshCutRestoreSelectedPressed();
                else OnMeshCutDeleteSelectedPressed();
                return true;
            }
            if (!key.CtrlPressed && key.ShiftPressed && key.Keycode == Key.X && !_cutRestoreMode)
            {
                OnMeshCutKeepOnlySelectedPressed();
                return true;
            }
            if (key.Keycode == Key.Escape)
            {
                if (_isCutDraggingLasso || _isCutDraggingBox)
                {
                    _isCutDraggingLasso = false;
                    _isCutDraggingBox = false;
                    _meshCutOverlay2D?.Cancel();
                }
                else if (_activeCutSession.SelectedTriangles.Count > 0)
                {
                    OnMeshCutClearSelectionPressed();
                }
                else
                {
                    ExitMeshCutMode();
                }
                return true;
            }
            if (!key.CtrlPressed && !key.AltPressed)
            {
                switch (key.Keycode)
                {
                    case Key.L: SetActiveMeshCutTool(MeshCutTool.Lasso); return true;
                    case Key.B: SetActiveMeshCutTool(MeshCutTool.Box); return true;
                    case Key.P: SetActiveMeshCutTool(MeshCutTool.Brush); return true;
                    case Key.I: SetActiveMeshCutTool(MeshCutTool.Island); return true;
                    case Key.K: SetActiveMeshCutTool(MeshCutTool.BoneRegion); return true;
                    case Key.M:
                        _cutMirrorX = !_cutMirrorX;
                        SyncMeshCutHudUi();
                        return true;
                    case Key.T:
                        _cutThroughEnabled = !_cutThroughEnabled;
                        RefreshMeshCutOverlays3D();
                        SyncMeshCutHudUi();
                        return true;
                    case Key.Z:
                        _cutXRayEnabled = !_cutXRayEnabled;
                        ApplyMeshCutReferenceContext();
                        RefreshMeshCutOverlays3D();
                        SyncMeshCutHudUi();
                        return true;
                    case Key.Equal:
                    case Key.KpAdd:
                        OnMeshCutGrowPressed();
                        return true;
                    case Key.Minus:
                    case Key.KpSubtract:
                        OnMeshCutShrinkPressed();
                        return true;
                    case Key.Bracketleft:
                        if (_sliderCutBrushRadius != null)
                            _sliderCutBrushRadius.Value = Math.Max(_sliderCutBrushRadius.MinValue, _sliderCutBrushRadius.Value - 0.005);
                        return true;
                    case Key.Bracketright:
                        if (_sliderCutBrushRadius != null)
                            _sliderCutBrushRadius.Value = Math.Min(_sliderCutBrushRadius.MaxValue, _sliderCutBrushRadius.Value + 0.005);
                        return true;
                }
            }
            return false;
        }

        // =========================================================================
        // Card Badge Synchronization
        // =========================================================================

        private void RefreshAllMeshCutCardBadges()
        {
            // Original hero keep cards
            foreach (var (chk, card) in _heroKeepCards)
            {
                if (!GodotObject.IsInstanceValid(chk) || !GodotObject.IsInstanceValid(card) || !chk.HasMeta("SubmeshName"))
                    continue;
                string keepKey = chk.GetMeta("SubmeshName").AsString();
                int cutCount = 0;
                int totalTris = 0;
                if (TryResolvePreviewHeroSurface(keepKey, out var mi, out int surfIdx))
                {
                    Mesh pristine = mi.HasMeta("OriginalPreDeformMesh")
                        ? (mi.GetMeta("OriginalPreDeformMesh").As<Mesh>() ?? mi.Mesh)
                        : mi.Mesh;
                    totalTris = GetSurfaceTriangleCount(pristine, surfIdx);
                    string canonicalKey = CustomModelAutoRigger.MakeOriginalSurfaceDeformKey(mi, surfIdx);
                    if (_originalMeshCutMasks.TryGetValue(canonicalKey, out var rle) ||
                        _originalMeshCutMasks.TryGetValue(keepKey, out rle))
                    {
                        cutCount = MeshCutEditorCore.CountCutTriangles(rle);
                    }
                }
                card.SetCutBadge(cutCount, totalTris);
            }

            // Imported / donor mesh cards
            foreach (var (chk, card) in _importedSubmeshCards)
            {
                if (!GodotObject.IsInstanceValid(chk) || !GodotObject.IsInstanceValid(card) || !chk.HasMeta("SubmeshName"))
                    continue;
                string rawName = chk.GetMeta("SubmeshName").AsString();
                string surfKey = CustomModelAutoRigger.MakeSurfaceKeepKey(rawName, 0);
                int cutCount = 0;
                if (_importedMeshCutMasks.TryGetValue(surfKey, out var rle) ||
                    _importedMeshCutMasks.TryGetValue(rawName, out rle))
                {
                    cutCount = MeshCutEditorCore.CountCutTriangles(rle);
                }
                int totalTris = 0;
                if (cutCount > 0 && _previewModelInstance != null && GodotObject.IsInstanceValid(_previewModelInstance))
                {
                    foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewModelInstance))
                    {
                        if (mi?.Mesh != null && string.Equals(mi.Name.ToString(), rawName, StringComparison.OrdinalIgnoreCase))
                        {
                            Mesh pristine = mi.HasMeta("OriginalPreCutMesh")
                                ? (mi.GetMeta("OriginalPreCutMesh").As<Mesh>() ?? mi.Mesh)
                                : mi.Mesh;
                            totalTris = GetSurfaceTriangleCount(pristine, 0);
                            break;
                        }
                    }
                }
                card.SetCutBadge(cutCount, Math.Max(totalTris, cutCount));
            }
        }

        private static int GetSurfaceTriangleCount(Mesh mesh, int surfIdx)
        {
            if (mesh == null || surfIdx < 0 || surfIdx >= mesh.GetSurfaceCount()) return 0;
            var arrays = mesh.SurfaceGetArrays(surfIdx);
            if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.Vertex) return 0;
            if (arrays.Count > (int)Mesh.ArrayType.Index && arrays[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil)
            {
                var idxs = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                if (idxs != null && idxs.Length >= 3) return idxs.Length / 3;
            }
            var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            return verts != null ? verts.Length / 3 : 0;
        }
    }
}

