using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using DeadlockPlayground.Importer;
using DeadlockPlayground.Theming;

namespace DeadlockPlayground.UI
{
    public enum ImportedSculptBrushMode
    {
        Grab = 0,
        Inflate = 1,
        Shrink = 2,
        Smooth = 3,
        Erase = 4
    }

    public partial class CustomModelImporterModalUI
    {
        // =========================================================================
        // Per-Mesh Reshape, Non-Uniform Scale, 3D Sculpt Brush & Face Edit HUD
        // =========================================================================

        private bool _isImpSculptModeActive;
        private string _activeImpSculptTargetMesh; // null or empty = All Active Meshes
        private bool _impSculptIsolateTarget;
        private bool _impSculptShowShapeDrawer;
        private bool _impSculptShowExpandDrawer;

        private Control _importedSculptViewportHud;
        private Control _importedSculptLeftRailHud;
        private Control _importedSculptBottomPillHud;
        private Control _boxHudShapeScalePopover;
        private Button _btnHudSculptModeBrush;
        private Button _btnHudSculptModeFaces;
        private Button _btnHudSculptModeCut;
        private OptionButton _optHudSculptTarget;
        private Button _btnHudSculptIsolate;
        private Button _btnHudHeroVisCycle;

        private VBoxContainer _boxHudBrushTools;
        private VBoxContainer _boxHudFaceTools;
        private HBoxContainer _boxHudBrushSubRow;
        private HBoxContainer _boxHudFaceSubRow;
        private HBoxContainer _boxHudExtrudeActiveRow;
        private Label _lblHudExtrudeLiveStatus;
        private HBoxContainer _boxHudShapeScaleRow;
        private HBoxContainer _boxHudExpandRow;
        private Button _btnHudExpandDrawerToggle;
        private Label _lblExpandLoopStatus;
        private SpinBox _spinExpandLengthCm;
        private SpinBox _spinExpandSegments;
        private SpinBox _spinExpandTaper;
        private Button _btnExpandUndo;
        private Button _btnExpandClear;
        private readonly List<MeshExpansionOp> _importedMeshExpansionOps = new();
        private List<MeshBoundaryLoop> _detectedBoundaryLoops = new();
        private int _selectedBoundaryLoopIdx = -1;
        private int _hoveredBoundaryLoopIdx = -1;
        private MeshInstance3D _boundaryLoopOverlayMesh;

        private readonly Button[] _hudSculptModeBtns = new Button[5];
        private readonly Button[] _hudFaceSelectBtns = new Button[5];
        private readonly Button[] _hudFaceTransformBtns = new Button[4];
        private readonly Button[] _hudFaceAxisBtns = new Button[4];
        private readonly Button[] _hudSculptHeroVisBtns = new Button[3];

        private ImportedSculptBrushMode _activeImpSculptMode = ImportedSculptBrushMode.Grab;
        private HSlider _sliderImpSculptRadius;
        private Label _lblImpSculptRadiusVal;
        private HSlider _sliderImpSculptStrength;
        private Label _lblImpSculptStrengthVal;
        private Button _btnImpSculptMirror;
        private Button _btnHudShapeDrawerToggle;
        private Button _btnImpSculptUndo;
        private Button _btnImpSculptReset;

        // Face Edit sub-row controls
        private Button _btnFaceSelThrough;
        private Button _btnFacePropEdit;
        private HSlider _sliderFacePropRadius;
        private Label _lblFacePropRadiusVal;
        private Label _lblFaceSelCount;

        // Per-mesh Non-Uniform Scale & Parametric Fit controls inside Shape & Scale drawer
        private SpinBox _spinMeshScaleX;
        private SpinBox _spinMeshScaleY;
        private SpinBox _spinMeshScaleZ;
        private HSlider _sliderImpBottomFlare;
        private Label _lblImpBottomFlareVal;
        private HSlider _sliderImpTopFlare;
        private Label _lblImpTopFlareVal;
        private HSlider _sliderImpInflate;
        private Label _lblImpInflateVal;

        // Global fallback parametric values (backward compat with older .dpp) + Per-Mesh dictionaries
        private float _globalImpBottomFlare;
        private float _globalImpTopFlare;
        private float _globalImpInflateMeters;
        private readonly Dictionary<string, Vector3> _perMeshScaleXyz = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _perMeshBottomFlare = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _perMeshTopFlare = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _perMeshInflateMeters = new(StringComparer.OrdinalIgnoreCase);

        // Vanilla hero mesh non-destructive edit state (unified with Mesh Editor)
        private bool _isEditingVanillaTarget;
        private readonly List<MeshExpansionOp> _vanillaMeshExpansionOps = new();
        private readonly Dictionary<string, Vector3> _vanillaPerMeshScaleXyz = new(StringComparer.OrdinalIgnoreCase);

        // Saved animation state while Mesh Editor locks the skeleton to Rest Pose
        private int _impSculptSavedAnimIdx = -1;
        private double _impSculptSavedAnimPos = 0.0;
        private bool _impSculptSavedAnimWasPlaying = false;
        private bool _impSculptLockedAnimBar = false;
        private readonly Dictionary<string, float> _vanillaPerMeshBottomFlare = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _vanillaPerMeshTopFlare = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _vanillaPerMeshInflateMeters = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, Dictionary<int, Vector3>> _importedSculptDeltas = new(StringComparer.OrdinalIgnoreCase);
        private readonly MeshEditHistoryManager _meshEditHistory = new(maxSteps: 40);
        private MeshEditHistorySnapshot _pendingMeshEditSnapshot;
        private MeshEditHistorySnapshot _pendingScaleParamSnapshot;
        private bool _impSculptStrokeMutated;
        private Button _btnImpSculptRedo;
        private bool _isImpSculptBrushing;
        private bool _isSyncingImpSculptUi;
        private Action _impSculptOriginalMeshRestore;
        private readonly Dictionary<MeshInstance3D, Mesh> _impSculptPristineMeshes = new();

        private Dictionary<string, Dictionary<int, Vector3>> GetActiveSculptDeltaDict()
            => _isEditingVanillaTarget ? _deformSculptDeltas : _importedSculptDeltas;

        private List<MeshExpansionOp> GetActiveExpansionOpsList()
            => _isEditingVanillaTarget ? _vanillaMeshExpansionOps : _importedMeshExpansionOps;

        private MeshEditHistorySnapshot CaptureMeshEditHistorySnapshot(string label = "Mesh Edit")
        {
            return new MeshEditHistorySnapshot
            {
                ActionLabel = label,
                ImportedSculptDeltas = MeshEditHistorySnapshot.DeepCloneDeltas(_importedSculptDeltas),
                ImportedExpansionOps = MeshEditHistorySnapshot.DeepCloneOps(_importedMeshExpansionOps),
                ImportedCutMasks = MeshEditHistorySnapshot.DeepCloneMasks(_importedMeshCutMasks),
                PerMeshScaleXyz = new Dictionary<string, Vector3>(_perMeshScaleXyz, StringComparer.OrdinalIgnoreCase),
                PerMeshBottomFlare = new Dictionary<string, float>(_perMeshBottomFlare, StringComparer.OrdinalIgnoreCase),
                PerMeshTopFlare = new Dictionary<string, float>(_perMeshTopFlare, StringComparer.OrdinalIgnoreCase),
                PerMeshInflateMeters = new Dictionary<string, float>(_perMeshInflateMeters, StringComparer.OrdinalIgnoreCase),
                GlobalBottomFlare = _globalImpBottomFlare,
                GlobalTopFlare = _globalImpTopFlare,
                GlobalInflateMeters = _globalImpInflateMeters,
                VanillaSculptDeltas = MeshEditHistorySnapshot.DeepCloneDeltas(_deformSculptDeltas),
                VanillaExpansionOps = MeshEditHistorySnapshot.DeepCloneOps(_vanillaMeshExpansionOps),
                VanillaCutMasks = MeshEditHistorySnapshot.DeepCloneMasks(_originalMeshCutMasks),
                VanillaScaleXyz = new Dictionary<string, Vector3>(_vanillaPerMeshScaleXyz, StringComparer.OrdinalIgnoreCase),
                VanillaBottomFlare = new Dictionary<string, float>(_vanillaPerMeshBottomFlare, StringComparer.OrdinalIgnoreCase),
                VanillaTopFlare = new Dictionary<string, float>(_vanillaPerMeshTopFlare, StringComparer.OrdinalIgnoreCase),
                VanillaInflateMeters = new Dictionary<string, float>(_vanillaPerMeshInflateMeters, StringComparer.OrdinalIgnoreCase),
                SelectedFacesBySurfaceKey = MeshEditHistorySnapshot.DeepCloneFaceSelection(_faceEditSelectedTris),
                SelectedBoundaryLoopIdx = _selectedBoundaryLoopIdx
            };
        }

        private void RestoreMeshEditHistorySnapshot(MeshEditHistorySnapshot snap, bool rebuildPreview = true)
        {
            if (snap == null) return;

            _importedSculptDeltas.Clear();
            foreach (var (k, v) in snap.ImportedSculptDeltas)
                _importedSculptDeltas[k] = new Dictionary<int, Vector3>(v);

            _importedMeshExpansionOps.Clear();
            foreach (var op in snap.ImportedExpansionOps)
                _importedMeshExpansionOps.Add(op.Clone());

            _importedMeshCutMasks.Clear();
            foreach (var (k, v) in snap.ImportedCutMasks)
                _importedMeshCutMasks[k] = (int[])v.Clone();

            _perMeshScaleXyz.Clear();
            foreach (var (k, v) in snap.PerMeshScaleXyz) _perMeshScaleXyz[k] = v;
            _perMeshBottomFlare.Clear();
            foreach (var (k, v) in snap.PerMeshBottomFlare) _perMeshBottomFlare[k] = v;
            _perMeshTopFlare.Clear();
            foreach (var (k, v) in snap.PerMeshTopFlare) _perMeshTopFlare[k] = v;
            _perMeshInflateMeters.Clear();
            foreach (var (k, v) in snap.PerMeshInflateMeters) _perMeshInflateMeters[k] = v;
            _globalImpBottomFlare = snap.GlobalBottomFlare;
            _globalImpTopFlare = snap.GlobalTopFlare;
            _globalImpInflateMeters = snap.GlobalInflateMeters;

            _deformSculptDeltas.Clear();
            foreach (var (k, v) in snap.VanillaSculptDeltas)
                _deformSculptDeltas[k] = new Dictionary<int, Vector3>(v);

            _vanillaMeshExpansionOps.Clear();
            foreach (var op in snap.VanillaExpansionOps)
                _vanillaMeshExpansionOps.Add(op.Clone());

            _originalMeshCutMasks.Clear();
            foreach (var (k, v) in snap.VanillaCutMasks)
                _originalMeshCutMasks[k] = (int[])v.Clone();

            _vanillaPerMeshScaleXyz.Clear();
            foreach (var (k, v) in snap.VanillaScaleXyz) _vanillaPerMeshScaleXyz[k] = v;
            _vanillaPerMeshBottomFlare.Clear();
            foreach (var (k, v) in snap.VanillaBottomFlare) _vanillaPerMeshBottomFlare[k] = v;
            _vanillaPerMeshTopFlare.Clear();
            foreach (var (k, v) in snap.VanillaTopFlare) _vanillaPerMeshTopFlare[k] = v;
            _vanillaPerMeshInflateMeters.Clear();
            foreach (var (k, v) in snap.VanillaInflateMeters) _vanillaPerMeshInflateMeters[k] = v;

            _faceEditSelectedTris.Clear();
            foreach (var (sk, tris) in snap.SelectedFacesBySurfaceKey)
            {
                if (tris != null && tris.Length > 0)
                    _faceEditSelectedTris[sk] = new HashSet<int>(tris);
            }
            _selectedBoundaryLoopIdx = snap.SelectedBoundaryLoopIdx;

            SyncShapeScaleControlsFromTarget();
            UpdateImportedSculptStatusLabel();
            if (rebuildPreview)
            {
                if (IsImportedSculptActive())
                    RefreshImportedSculptPreviewFromCurrentSettings();
                else
                    ExecuteLiveRigUpdate();
            }
        }

        // Live grab-drag state
        private Vector3 _impGrabStartWorld;
        private Vector3 _impGrabPlaneNormal;
        private readonly List<(ImpSculptSurfaceCache Cache, int VertIdx, float Weight, bool IsMirrored)> _impGrabVerts = new();
        private readonly Dictionary<(ImpSculptSurfaceCache Cache, int VertIdx), Vector3> _impGrabInitialDeltas = new();

        private sealed class ImpSculptSurfaceCache
        {
            public MeshInstance3D SourceMi;
            public MeshInstance3D DisplayMi;
            public int SurfaceIndex;
            public string SurfaceKey;
            public Transform3D LocalToWorld;
            public Transform3D WorldToLocal;
            public Vector3[] BaseLocalVerts;
            public Vector3[] CurrentWorldVerts;
            public Vector3[] CurrentWorldNorms;
            public Vector3[] WeldedWorldNorms;
            public int[][] WeldSiblings;
            public int[] Indices;
            public int[][] Neighbors;
        }

        private readonly List<ImpSculptSurfaceCache> _impSculptCaches = new();

        private bool IsImportedSculptActive() => _isImpSculptModeActive;

        private static Dictionary<string, Dictionary<int, Vector3>> CloneImportedSculptDeltas(
            Dictionary<string, Dictionary<int, Vector3>> src)
        {
            if (src == null || src.Count == 0) return null;
            var copy = new Dictionary<string, Dictionary<int, Vector3>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (sk, vMap) in src)
            {
                if (!string.IsNullOrEmpty(sk) && vMap != null && vMap.Count > 0)
                    copy[sk] = new Dictionary<int, Vector3>(vMap);
            }
            return copy.Count > 0 ? copy : null;
        }

        private Button CreateHudIconButton(string iconRes, string tip, bool toggle = false, bool pressed = false, int size = 30, int iconPx = 16, string text = "", string variation = "ToolbarButton")
        {
            var btn = CreateViewportHudButton(text, string.IsNullOrEmpty(text) ? size : Math.Max(size, 52), 28, toggle: toggle, pressed: pressed, variation: variation, tip: tip);
            if (!string.IsNullOrEmpty(iconRes))
            {
                SetButtonIcon(btn, iconRes, iconPx);
                if (string.IsNullOrEmpty(text))
                    btn.IconAlignment = HorizontalAlignment.Center;
            }
            return btn;
        }

        private void SetMeshEditorHudVisible(bool visible)
        {
            if (_importedSculptViewportHud != null) _importedSculptViewportHud.Visible = visible;
            if (_importedSculptLeftRailHud != null) _importedSculptLeftRailHud.Visible = visible;
            if (_importedSculptBottomPillHud != null) _importedSculptBottomPillHud.Visible = visible;
            if (!visible && _boxHudShapeScalePopover != null) _boxHudShapeScalePopover.Visible = false;
        }

        private void SwitchFromSculptToMeshCutMode()
        {
            string targetMesh = _activeImpSculptTargetMesh;
            bool isVanilla = _isEditingVanillaTarget;
            ExitImportedSculptMode(bakeToRig: false);

            if (isVanilla)
            {
                string keepKey = targetMesh;
                if (string.IsNullOrEmpty(keepKey))
                {
                    var firstKept = _heroKeepCheckboxes.FirstOrDefault(c => GodotObject.IsInstanceValid(c) && c.ButtonPressed && c.HasMeta("SubmeshName"));
                    keepKey = firstKept != null ? firstKept.GetMeta("SubmeshName").AsString() : "";
                }
                if (!string.IsNullOrEmpty(keepKey))
                {
                    EnterMeshCutModeForOriginalHero(keepKey, keepKey);
                    return;
                }
            }

            string impMesh = targetMesh;
            if (string.IsNullOrEmpty(impMesh))
            {
                var firstImp = _importedSubmeshCheckboxes.FirstOrDefault(c => GodotObject.IsInstanceValid(c) && c.ButtonPressed && c.HasMeta("SubmeshName"));
                impMesh = firstImp != null ? firstImp.GetMeta("SubmeshName").AsString() : "";
            }
            if (!string.IsNullOrEmpty(impMesh))
            {
                EnterMeshCutModeForImportedMesh(impMesh, impMesh);
            }
            else
            {
                SetBottomStatus("Select a specific mesh in the target dropdown to enter Cut mode.", StatusTone.Warning);
                EnterImportedSculptModeForMesh(targetMesh, isVanilla);
            }
        }

        private void BuildImportedSculptViewportHud(Control viewportPanel)
        {
            if (viewportPanel == null) return;

            // =====================================================================
            // ZONE 1: SLIM SINGLE-ROW TOP HEADER BAR
            // [ Target Dropdown ] [Isolate] | [Sculpt] [Edit] [Cut] | [Mirror] [HeroVis] | [Undo][Redo] [Reset] [Done]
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
            _importedSculptViewportHud = topPanel;

            var topPad = new MarginContainer();
            topPad.AddThemeConstantOverride("margin_left", 8);
            topPad.AddThemeConstantOverride("margin_right", 8);
            topPad.AddThemeConstantOverride("margin_top", 5);
            topPad.AddThemeConstantOverride("margin_bottom", 5);
            topPanel.AddChild(topPad);

            var topRow = new HBoxContainer();
            topRow.AddThemeConstantOverride("separation", 5);
            topPad.AddChild(topRow);

            _optHudSculptTarget = new OptionButton
            {
                CustomMinimumSize = new Vector2(148, 28),
                FocusMode = Control.FocusModeEnum.None,
                TooltipText = "Target mesh (supports both Imported meshes and Vanilla Hero meshes)"
            };
            ConfigureOptionButton(_optHudSculptTarget, 148);
            _optHudSculptTarget.ItemSelected += (idx) =>
            {
                if (_isSyncingImpSculptUi) return;
                string meta = _optHudSculptTarget.GetItemMetadata((int)idx).AsString();
                if (meta.StartsWith("vanilla::", StringComparison.OrdinalIgnoreCase))
                {
                    _isEditingVanillaTarget = true;
                    string vKey = meta["vanilla::".Length..];
                    _activeImpSculptTargetMesh = string.IsNullOrEmpty(vKey) ? null : vKey;
                }
                else
                {
                    _isEditingVanillaTarget = false;
                    _activeImpSculptTargetMesh = string.IsNullOrEmpty(meta) ? null : meta;
                }
                ClearFaceEditSelection(refreshVisual: false);
                _selectedBoundaryLoopIdx = -1;
                _hoveredBoundaryLoopIdx = -1;
                ApplyImpSculptIsolationVisibility();
                RefreshImportedSculptPreviewFromCurrentSettings();
                SyncShapeScaleControlsFromTarget();
                SyncImportedSculptViewportHud();
            };
            topRow.AddChild(_optHudSculptTarget);

            _btnHudSculptIsolate = CreateHudIconButton("res://assets/at-icons/target.svg", "Isolate target mesh (temporarily hide other parts)", toggle: true, pressed: false);
            _btnHudSculptIsolate.Toggled += (on) =>
            {
                _impSculptIsolateTarget = on;
                ApplyImpSculptIsolationVisibility();
                ApplyHudSubtleToggleVisual(_btnHudSculptIsolate, on);
            };
            topRow.AddChild(_btnHudSculptIsolate);

            topRow.AddChild(CreateViewportHudSeparator());

            _btnHudSculptModeBrush = CreateHudIconButton("res://assets/at-icons/brush.svg", "Sculpt Mode — Freeform 3D brushes (Grab, Inflate, Shrink, Smooth, Erase)", toggle: true, pressed: true, size: 74, iconPx: 15, text: "Sculpt");
            _btnHudSculptModeBrush.Pressed += () => SetSculptSubMode(faceEdit: false);
            topRow.AddChild(_btnHudSculptModeBrush);

            _btnHudSculptModeFaces = CreateHudIconButton("res://assets/at-icons/face.svg", "Edit Mode — Select faces or open rims, then Move (G), Scale (S), Extrude (E), Fill (F), Graft, Flip, Cut (X), Keep Only, or Restore Cuts", toggle: true, pressed: false, size: 64, iconPx: 15, text: "Edit");
            _btnHudSculptModeFaces.Pressed += () => SetSculptSubMode(faceEdit: true);
            topRow.AddChild(_btnHudSculptModeFaces);

            topRow.AddChild(CreateViewportHudSeparator());

            _btnImpSculptMirror = CreateHudIconButton("res://assets/at-icons/mirror_horizontally.svg", "Mirror X symmetry for strokes, face selection & extrude", toggle: true, pressed: true);
            _btnImpSculptMirror.Toggled += (on) => ApplyHudSubtleToggleVisual(_btnImpSculptMirror, on);
            topRow.AddChild(_btnImpSculptMirror);

            _btnHudHeroVisCycle = CreateHudIconButton("res://assets/at-icons/ghost.svg", "Reference Hero Visibility: Ghost (click or press H to cycle Ghost / Show / Hide)");
            _btnHudHeroVisCycle.Pressed += () =>
            {
                if (_isEditingVanillaTarget || _workflowIntent == ImportWorkflowIntent.VanillaMeshEdit) return;
                if (_impSculptIsolateTarget)
                {
                    _impSculptIsolateTarget = false;
                    _btnHudSculptIsolate?.SetPressedNoSignal(false);
                    ApplyHudSubtleToggleVisual(_btnHudSculptIsolate, false);
                }
                SetPinEditHeroVisMode((_pinEditHeroVisMode + 1) % 3);
                ApplyImpSculptIsolationVisibility();
                SyncImportedSculptViewportHud();
            };
            topRow.AddChild(_btnHudHeroVisCycle);

            topRow.AddChild(CreateViewportHudSeparator());

            _btnImpSculptUndo = CreateHudIconButton("res://assets/at-icons/undo.svg", "Undo (Ctrl+Z)");
            _btnImpSculptUndo.Disabled = true;
            _btnImpSculptUndo.Pressed += OnImportedSculptUndoPressed;
            topRow.AddChild(_btnImpSculptUndo);

            _btnImpSculptRedo = CreateHudIconButton("res://assets/at-icons/redo.svg", "Redo (Ctrl+Y / Ctrl+Shift+Z)");
            _btnImpSculptRedo.Disabled = true;
            _btnImpSculptRedo.Pressed += OnImportedSculptRedoPressed;
            topRow.AddChild(_btnImpSculptRedo);

            _btnImpSculptReset = CreateHudIconButton("res://assets/at-icons/arrow_counterclockwise.svg", "Reset all mesh edits on current target (undoable)");
            _btnImpSculptReset.Disabled = true;
            _btnImpSculptReset.Pressed += OnImportedSculptResetPressed;
            topRow.AddChild(_btnImpSculptReset);

            var btnDone = CreateHudIconButton("res://assets/at-icons/checkmark.svg", "Finish editing and bake changes onto the hero rig (Esc)", size: 66, iconPx: 14, text: "Done", variation: "ImporterPrimaryButton");
            btnDone.Pressed += () => ExitImportedSculptMode(bakeToRig: true);
            topRow.AddChild(btnDone);

            // =====================================================================
            // ZONE 2: LEFT VERTICAL BLENDER-STYLE ICON TOOL RAIL + SCALE/FIT POPOVER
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

            var leftRow = new HBoxContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            leftRow.AddThemeConstantOverride("separation", 8);
            leftMargin.AddChild(leftRow);

            var railPanel = new PanelContainer
            {
                Visible = false,
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Stop
            };
            railPanel.AddThemeStyleboxOverride("panel", GetHudFloatingPanelStyle());
            leftRow.AddChild(railPanel);
            _importedSculptLeftRailHud = railPanel;

            var railPad = new MarginContainer();
            railPad.AddThemeConstantOverride("margin_left", 5);
            railPad.AddThemeConstantOverride("margin_right", 5);
            railPad.AddThemeConstantOverride("margin_top", 6);
            railPad.AddThemeConstantOverride("margin_bottom", 6);
            railPanel.AddChild(railPad);

            var railRoot = new VBoxContainer();
            railRoot.AddThemeConstantOverride("separation", 4);
            railPad.AddChild(railRoot);

            // Sculpt Brush Tool Rail
            _boxHudBrushTools = new VBoxContainer();
            _boxHudBrushTools.AddThemeConstantOverride("separation", 4);
            (string Icon, string Tip)[] brushDefs =
            {
                ("res://assets/at-icons/hand.svg", "Grab / Pull — drag vertices freely in 3D"),
                ("res://assets/at-icons/expand.svg", "Inflate — push vertices outward along normals"),
                ("res://assets/at-icons/arrow_double_diagonal_reverse.svg", "Shrink — tuck vertices inward along normals"),
                ("res://assets/at-icons/wave.svg", "Smooth — relax creases and jagged seams"),
                ("res://assets/at-icons/eraser.svg", "Erase — gradually restore original vertex positions")
            };
            for (int i = 0; i < 5; i++)
            {
                int cap = i;
                var mb = CreateHudIconButton(brushDefs[i].Icon, brushDefs[i].Tip, toggle: true, pressed: i == 0, size: 32, iconPx: 17);
                mb.Pressed += () => SetActiveImportedSculptMode((ImportedSculptBrushMode)cap);
                _hudSculptModeBtns[i] = mb;
                _boxHudBrushTools.AddChild(mb);
            }
            _boxHudBrushTools.AddChild(new HSeparator());
            _btnHudShapeDrawerToggle = CreateHudIconButton("res://assets/at-icons/sliders.svg", "Scale & Parametric Fit — Non-uniform SX/SY/SZ, Bottom Flare, Top Width, Inflate", toggle: true, pressed: false, size: 32, iconPx: 17);
            _btnHudShapeDrawerToggle.Toggled += (on) =>
            {
                _impSculptShowShapeDrawer = on;
                if (_boxHudShapeScalePopover != null) _boxHudShapeScalePopover.Visible = on;
                ApplyHudSubtleToggleVisual(_btnHudShapeDrawerToggle, on);
            };
            _boxHudBrushTools.AddChild(_btnHudShapeDrawerToggle);
            railRoot.AddChild(_boxHudBrushTools);

            // Edit Mode Tool Rail (Selection Group + Transform & Essential Topology Group)
            _boxHudFaceTools = new VBoxContainer { Visible = false };
            _boxHudFaceTools.AddThemeConstantOverride("separation", 4);
            (string Icon, string Tip)[] selDefs =
            {
                ("res://assets/at-icons/lasso.svg", "Lasso Select Faces (L) — Shift: +Add, Alt: -Remove"),
                ("res://assets/at-icons/selection_square.svg", "Box Select Faces (B) — Shift: +Add, Alt: -Remove"),
                ("res://assets/at-icons/selection_circle.svg", "Paint Select Faces (C) — [ / ] resizes brush, Alt: -Remove"),
                ("res://assets/at-icons/mesh_polygon.svg", "Island Select (I) — click any face to select its connected part"),
                ("res://assets/at-icons/ring.svg", "Open Rim Picker (R) — hover & click any open boundary rim directly in 3D")
            };
            for (int i = 0; i < 5; i++)
            {
                int cap = i;
                var fb = CreateHudIconButton(selDefs[i].Icon, selDefs[i].Tip, toggle: true, pressed: i == 0, size: 32, iconPx: 17);
                fb.Pressed += () =>
                {
                    _faceEditSelectTool = (FaceEditSelectTool)cap;
                    if (_faceEditSelectTool == FaceEditSelectTool.RimLoop)
                        RefreshDetectedBoundaryLoopsAndOverlay();
                    else
                        UpdateBoundaryLoopOverlayVisual();
                    SyncImportedSculptViewportHud();
                };
                _hudFaceSelectBtns[i] = fb;
                _boxHudFaceTools.AddChild(fb);
            }

            _boxHudFaceTools.AddChild(new HSeparator());

            (string Icon, string Tip, FaceEditTransformMode Mode)[] trDefs =
            {
                ("res://assets/at-icons/move.svg", "Move Selected Faces (G) — X/Y/Z axis lock, O Proportional", FaceEditTransformMode.Move),
                ("res://assets/at-icons/arrow_double_diagonal.svg", "Scale Selected Faces (S) — X/Y/Z axis lock", FaceEditTransformMode.Scale),
                ("res://assets/at-icons/sphere.svg", "Inflate / Shrink Selected Faces along Normals (Alt+S)", FaceEditTransformMode.Inflate),
                ("res://assets/at-icons/cube.svg", "Extrude Selected Faces or Rim (E) — Blender-style live drag, Scroll for rings, X/Y/Z lock", FaceEditTransformMode.Extrude)
            };
            for (int i = 0; i < 4; i++)
            {
                var capturedMode = trDefs[i].Mode;
                var tb = CreateHudIconButton(trDefs[i].Icon, trDefs[i].Tip, toggle: true, pressed: false, size: 32, iconPx: 17);
                tb.Pressed += () =>
                {
                    if (capturedMode == FaceEditTransformMode.Extrude)
                        BeginInteractiveExtrude();
                    else
                        BeginFaceEditTransform(capturedMode);
                };
                _hudFaceTransformBtns[i] = tb;
                _boxHudFaceTools.AddChild(tb);
            }

            var btnGraft = CreateHudIconButton("res://assets/at-icons/sewing_needle.svg", "Graft to Body — Extrude & shrinkwrap selected rim/faces onto the hero body collar", size: 32, iconPx: 17);
            btnGraft.Pressed += () => ExecuteContextualMeshAction(MeshExpansionOpKind.GraftLoopToHeroBody);
            _boxHudFaceTools.AddChild(btnGraft);

            var btnFill = CreateHudIconButton("res://assets/at-icons/bucket_fill.svg", "Fill Hole (F) — Cap the selected open rim or hole with clean triangles", size: 32, iconPx: 17);
            btnFill.Pressed += () => ExecuteContextualMeshAction(MeshExpansionOpKind.FillBoundaryHole);
            _boxHudFaceTools.AddChild(btnFill);

            var btnFlip = CreateHudIconButton("res://assets/at-icons/reverse.svg", "Flip Normals — Reverse winding on selected faces (or entire target if none selected)", size: 32, iconPx: 17);
            btnFlip.Pressed += () => ExecuteContextualMeshAction(MeshExpansionOpKind.FlipNormals);
            _boxHudFaceTools.AddChild(btnFlip);

            _boxHudFaceTools.AddChild(new HSeparator());

            var btnDelFaces = CreateHudIconButton("res://assets/at-icons/scissors.svg", "Cut Selected Faces (X / Del) — Non-destructively remove selected faces (undoable)", size: 32, iconPx: 17);
            btnDelFaces.Pressed += DeleteSelectedFacesInEditMode;
            _boxHudFaceTools.AddChild(btnDelFaces);

            var btnKeepOnlyFaces = CreateHudIconButton("res://assets/at-icons/target.svg", "Keep Only Selected (Crop) — Remove everything except the selected faces (undoable)", size: 32, iconPx: 17);
            btnKeepOnlyFaces.Pressed += KeepOnlySelectedFacesInEditMode;
            _boxHudFaceTools.AddChild(btnKeepOnlyFaces);

            var btnPartialRestoreCuts = CreateHudIconButton("res://assets/at-icons/plus_sign_in_square.svg", "Partial Restore Cut Faces (Ghost) — Show removed faces as a ghost and select only the portion you want to bring back", size: 32, iconPx: 17);
            btnPartialRestoreCuts.Pressed += OpenPartialCutRestoreGhostMode;
            _boxHudFaceTools.AddChild(btnPartialRestoreCuts);

            var btnRestoreCuts = CreateHudIconButton("res://assets/at-icons/arrow_counterclockwise.svg", "Restore All Cut Faces — Unhide all cut triangles on this target (undoable)", size: 32, iconPx: 17);
            btnRestoreCuts.Pressed += RestoreCutFacesInEditMode;
            _boxHudFaceTools.AddChild(btnRestoreCuts);

            railRoot.AddChild(_boxHudFaceTools);

            // Compact Floating Scale / Fit Popover (beside left rail when toggled)
            var scalePopover = new PanelContainer
            {
                Visible = false,
                CustomMinimumSize = new Vector2(236, 0),
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Stop
            };
            scalePopover.AddThemeStyleboxOverride("panel", GetHudFloatingPanelStyle());
            leftRow.AddChild(scalePopover);
            _boxHudShapeScalePopover = scalePopover;

            var popPad = new MarginContainer();
            popPad.AddThemeConstantOverride("margin_left", 10);
            popPad.AddThemeConstantOverride("margin_right", 10);
            popPad.AddThemeConstantOverride("margin_top", 8);
            popPad.AddThemeConstantOverride("margin_bottom", 8);
            scalePopover.AddChild(popPad);

            var popCol = new VBoxContainer();
            popCol.AddThemeConstantOverride("separation", 6);
            popPad.AddChild(popCol);

            var popHdr = new HBoxContainer();
            var lblPopTitle = new Label { Text = "Scale & Fit", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ImporterStyle.ApplyFontSize(lblPopTitle, ImporterStyle.FontBody);
            popHdr.AddChild(lblPopTitle);
            var btnScale11 = CreateViewportHudButton("1:1", 34, 22, tip: "Reset non-uniform scale on target to 1.0");
            btnScale11.Pressed += () =>
            {
                BeginScaleParamHistoryCapture();
                _isSyncingImpSculptUi = true;
                _spinMeshScaleX.SetValueNoSignal(1.0);
                _spinMeshScaleY.SetValueNoSignal(1.0);
                _spinMeshScaleZ.SetValueNoSignal(1.0);
                _isSyncingImpSculptUi = false;
                OnPerMeshScaleOrParamChanged();
                CommitScaleParamHistoryCapture();
            };
            popHdr.AddChild(btnScale11);
            popCol.AddChild(popHdr);

            SpinBox MakeMeshScaleSpin(string labelText)
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 6);
                var l = new Label { Text = labelText, CustomMinimumSize = new Vector2(54, 0), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
                ImporterStyle.ApplyHintStyle(l, wrap: false);
                var sb = new SpinBox
                {
                    MinValue = 0.05, MaxValue = 5.0, Step = 0.005, CustomArrowStep = 0.02, Value = 1.0,
                    CustomMinimumSize = new Vector2(146, 26),
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
                };
                ImporterStyle.ApplyFontSize(sb, ImporterStyle.FontHint);
                sb.ValueChanged += (_) => OnPerMeshScaleOrParamChanged(pushImmediateUndo: true);
                row.AddChild(l);
                row.AddChild(sb);
                popCol.AddChild(row);
                return sb;
            }

            _spinMeshScaleX = MakeMeshScaleSpin("Scale X");
            _spinMeshScaleY = MakeMeshScaleSpin("Scale Y");
            _spinMeshScaleZ = MakeMeshScaleSpin("Scale Z");
            popCol.AddChild(new HSeparator());

            (HSlider sld, Label val) AddCompactParam(string lbl, double min, double max, double step, bool pct)
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 6);
                var l = new Label { Text = lbl, CustomMinimumSize = new Vector2(54, 0), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
                ImporterStyle.ApplyHintStyle(l, wrap: false);
                var s = new HSlider { MinValue = min, MaxValue = max, Step = step, Value = 0.0, CustomMinimumSize = new Vector2(106, 20), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, FocusMode = Control.FocusModeEnum.None };
                var v = new Label { Text = pct ? "0%" : "0.0cm", CustomMinimumSize = new Vector2(44, 0), HorizontalAlignment = HorizontalAlignment.Right, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
                ImporterStyle.ApplyHintStyle(v, wrap: false);
                s.DragStarted += BeginScaleParamHistoryCapture;
                s.DragEnded += (_) => CommitScaleParamHistoryCapture();
                s.ValueChanged += (nv) =>
                {
                    v.Text = pct ? $"{(nv > 0 ? "+" : "")}{Mathf.RoundToInt((float)nv * 100)}%" : $"{(nv > 0 ? "+" : "")}{nv * 100.0:F1}cm";
                    OnPerMeshScaleOrParamChanged();
                };
                row.AddChild(l);
                row.AddChild(s);
                row.AddChild(v);
                popCol.AddChild(row);
                return (s, v);
            }

            (_sliderImpBottomFlare, _lblImpBottomFlareVal) = AddCompactParam("Bottom", -0.50, 0.80, 0.01, true);
            (_sliderImpTopFlare, _lblImpTopFlareVal) = AddCompactParam("Top", -0.50, 0.80, 0.01, true);
            (_sliderImpInflate, _lblImpInflateVal) = AddCompactParam("Inflate", -0.05, 0.10, 0.002, false);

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
            _importedSculptBottomPillHud = bottomPanel;

            var bottomPad = new MarginContainer();
            bottomPad.AddThemeConstantOverride("margin_left", 10);
            bottomPad.AddThemeConstantOverride("margin_right", 10);
            bottomPad.AddThemeConstantOverride("margin_top", 5);
            bottomPad.AddThemeConstantOverride("margin_bottom", 5);
            bottomPanel.AddChild(bottomPad);

            var bottomStack = new VBoxContainer();
            bottomStack.AddThemeConstantOverride("separation", 0);
            bottomPad.AddChild(bottomStack);

            // Contextual Row A: Sculpt Brush Size & Power
            _boxHudBrushSubRow = new HBoxContainer();
            _boxHudBrushSubRow.AddThemeConstantOverride("separation", 6);
            bottomStack.AddChild(_boxHudBrushSubRow);

            var lblSz = new Label { Text = "Size", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            ImporterStyle.ApplyHintStyle(lblSz, wrap: false);
            _boxHudBrushSubRow.AddChild(lblSz);
            _sliderImpSculptRadius = new HSlider
            {
                MinValue = 0.03, MaxValue = 0.35, Step = 0.005, Value = 0.12,
                CustomMinimumSize = new Vector2(115, 20),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                FocusMode = Control.FocusModeEnum.None,
                TooltipText = "Brush radius in meters (Shortcuts: [ and ])"
            };
            _lblImpSculptRadiusVal = new Label { Text = "0.12m", CustomMinimumSize = new Vector2(42, 0), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            ImporterStyle.ApplyHintStyle(_lblImpSculptRadiusVal, wrap: false);
            _sliderImpSculptRadius.ValueChanged += (v) => { if (_lblImpSculptRadiusVal != null) _lblImpSculptRadiusVal.Text = $"{v:F2}m"; };
            _boxHudBrushSubRow.AddChild(_sliderImpSculptRadius);
            _boxHudBrushSubRow.AddChild(_lblImpSculptRadiusVal);

            _boxHudBrushSubRow.AddChild(CreateViewportHudSeparator());

            var lblPw = new Label { Text = "Power", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            ImporterStyle.ApplyHintStyle(lblPw, wrap: false);
            _boxHudBrushSubRow.AddChild(lblPw);
            _sliderImpSculptStrength = new HSlider
            {
                MinValue = 0.05, MaxValue = 1.0, Step = 0.01, Value = 0.55,
                CustomMinimumSize = new Vector2(105, 20),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                FocusMode = Control.FocusModeEnum.None
            };
            _lblImpSculptStrengthVal = new Label { Text = "55%", CustomMinimumSize = new Vector2(36, 0), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            ImporterStyle.ApplyHintStyle(_lblImpSculptStrengthVal, wrap: false);
            _sliderImpSculptStrength.ValueChanged += (v) => { if (_lblImpSculptStrengthVal != null) _lblImpSculptStrengthVal.Text = $"{Mathf.RoundToInt((float)v * 100)}%"; };
            _boxHudBrushSubRow.AddChild(_sliderImpSculptStrength);
            _boxHudBrushSubRow.AddChild(_lblImpSculptStrengthVal);

            // Contextual Row B: Edit Mode Options (X-Ray, Grow/Shrink/Clear, Prop Edit, Axis, Count)
            _boxHudFaceSubRow = new HBoxContainer { Visible = false };
            _boxHudFaceSubRow.AddThemeConstantOverride("separation", 5);
            bottomStack.AddChild(_boxHudFaceSubRow);

            _btnFaceSelThrough = CreateHudIconButton("res://assets/at-icons/box_wireframe.svg", "Select Through / X-Ray (T) — select both front & back faces", toggle: true, pressed: true, size: 28, iconPx: 15);
            _btnFaceSelThrough.Toggled += (on) => { _faceEditSelectThrough = on; RefreshFaceEditOverlay3D(); ApplyHudSubtleToggleVisual(_btnFaceSelThrough, on); };
            _boxHudFaceSubRow.AddChild(_btnFaceSelThrough);

            var btnGrow = CreateHudIconButton("res://assets/at-icons/plus_sign_in_square.svg", "Grow selection (+)", size: 28, iconPx: 15);
            btnGrow.Pressed += () => GrowOrShrinkFaceSelection(true);
            var btnShrink = CreateHudIconButton("res://assets/at-icons/dash_in_square.svg", "Shrink selection (-)", size: 28, iconPx: 15);
            btnShrink.Pressed += () => GrowOrShrinkFaceSelection(false);
            var btnClearSel = CreateHudIconButton("res://assets/at-icons/cross.svg", "Clear selection (Ctrl+D)", size: 28, iconPx: 14);
            btnClearSel.Pressed += () => { ClearFaceEditSelection(); _selectedBoundaryLoopIdx = -1; UpdateBoundaryLoopOverlayVisual(); SyncImportedSculptViewportHud(); };
            _boxHudFaceSubRow.AddChild(btnGrow);
            _boxHudFaceSubRow.AddChild(btnShrink);
            _boxHudFaceSubRow.AddChild(btnClearSel);

            _boxHudFaceSubRow.AddChild(CreateViewportHudSeparator());

            _btnFacePropEdit = CreateHudIconButton("res://assets/at-icons/magnet.svg", "Proportional Editing (O) — smoothly pulls nearby vertices within radius", toggle: true, pressed: true, size: 28, iconPx: 15);
            _btnFacePropEdit.Toggled += (on) => { _faceEditProportional = on; ApplyHudSubtleToggleVisual(_btnFacePropEdit, on); };
            _boxHudFaceSubRow.AddChild(_btnFacePropEdit);

            _sliderFacePropRadius = new HSlider
            {
                MinValue = 0.02, MaxValue = 0.50, Step = 0.005, Value = _faceEditPropRadius,
                CustomMinimumSize = new Vector2(80, 20),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                FocusMode = Control.FocusModeEnum.None,
                TooltipText = "Proportional falloff radius in meters (scroll wheel while moving)"
            };
            _lblFacePropRadiusVal = new Label { Text = "0.14m", CustomMinimumSize = new Vector2(38, 0), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            ImporterStyle.ApplyHintStyle(_lblFacePropRadiusVal, wrap: false);
            _sliderFacePropRadius.ValueChanged += (v) => { _faceEditPropRadius = (float)v; if (_lblFacePropRadiusVal != null) _lblFacePropRadiusVal.Text = $"{v:F2}m"; };
            _boxHudFaceSubRow.AddChild(_sliderFacePropRadius);
            _boxHudFaceSubRow.AddChild(_lblFacePropRadiusVal);

            _boxHudFaceSubRow.AddChild(CreateViewportHudSeparator());

            string[] axisLabels = { "Free", "X", "Y", "Z" };
            for (int a = 0; a < 4; a++)
            {
                int cap = a;
                var ab = CreateViewportHudButton(axisLabels[a], a == 0 ? 36 : 24, 24, toggle: true, pressed: a == 0, tip: $"Axis lock: {axisLabels[a]}");
                ab.Pressed += () => { _faceEditAxisLock = cap; UpdateFaceEditAxisGuideVisual(); SyncImportedSculptViewportHud(); };
                _hudFaceAxisBtns[a] = ab;
                _boxHudFaceSubRow.AddChild(ab);
            }

            _boxHudFaceSubRow.AddChild(CreateViewportHudSeparator());

            _lblFaceSelCount = new Label { Text = "0 faces", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            ImporterStyle.ApplyHintStyle(_lblFaceSelCount, wrap: false);
            _boxHudFaceSubRow.AddChild(_lblFaceSelCount);

            // Contextual Row C: Active Interactive Extrude (E) Live Readout
            _boxHudExtrudeActiveRow = new HBoxContainer { Visible = false };
            _boxHudExtrudeActiveRow.AddThemeConstantOverride("separation", 8);
            bottomStack.AddChild(_boxHudExtrudeActiveRow);

            _lblHudExtrudeLiveStatus = new Label { Text = "Extrude: +0.0 cm  |  Rings: 1 (Scroll)  |  Axis: Normal (X/Y/Z)  |  LMB Confirm · RMB Cancel", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            ImporterStyle.ApplyFontSize(_lblHudExtrudeLiveStatus, ImporterStyle.FontHint);
            _boxHudExtrudeActiveRow.AddChild(_lblHudExtrudeLiveStatus);

            SyncImportedSculptViewportHud();
        }

        private void PopulateSculptTargetDropdown()
        {
            if (_optHudSculptTarget == null) return;
            bool prev = _isSyncingImpSculptUi;
            _isSyncingImpSculptUi = true;
            try
            {
                _optHudSculptTarget.Clear();
                int selIdx = -1;
                int id = 0;

                // Group 1: Imported Meshes (if any exist)
                var activeImp = _importedSubmeshCheckboxes
                    .Where(c => GodotObject.IsInstanceValid(c) && c.ButtonPressed && c.HasMeta("SubmeshName"))
                    .Select(c => c.GetMeta("SubmeshName").AsString())
                    .ToList();

                if (activeImp.Count > 0)
                {
                    _optHudSculptTarget.AddItem("All Imported Meshes", id);
                    _optHudSculptTarget.SetItemMetadata(id, "");
                    if (!_isEditingVanillaTarget && string.IsNullOrEmpty(_activeImpSculptTargetMesh))
                        selIdx = id;
                    id++;

                    foreach (string mName in activeImp)
                    {
                        _optHudSculptTarget.AddItem(mName, id);
                        _optHudSculptTarget.SetItemMetadata(id, mName);
                        if (!_isEditingVanillaTarget && !string.IsNullOrEmpty(_activeImpSculptTargetMesh) &&
                            string.Equals(_activeImpSculptTargetMesh, mName, StringComparison.OrdinalIgnoreCase))
                        {
                            selIdx = id;
                        }
                        id++;
                    }
                }

                // Group 2: Vanilla Hero Meshes
                var vanillaEntries = new List<(string Key, string Label)>();
                foreach (var chk in _heroKeepCheckboxes)
                {
                    if (!GodotObject.IsInstanceValid(chk) || !chk.HasMeta("SubmeshName")) continue;
                    string key = chk.GetMeta("SubmeshName").AsString();
                    string lbl = string.IsNullOrWhiteSpace(chk.Text) ? key : chk.Text;
                    vanillaEntries.Add((key, lbl));
                }

                if (vanillaEntries.Count > 0)
                {
                    if (id > 0)
                    {
                        _optHudSculptTarget.AddSeparator("Vanilla Hero Meshes");
                        id++;
                    }
                    _optHudSculptTarget.AddItem("All Vanilla Hero Meshes", id);
                    _optHudSculptTarget.SetItemMetadata(id, "vanilla::");
                    if (_isEditingVanillaTarget && string.IsNullOrEmpty(_activeImpSculptTargetMesh))
                        selIdx = id;
                    id++;

                    foreach (var (vKey, vLbl) in vanillaEntries)
                    {
                        _optHudSculptTarget.AddItem($"[Vanilla] {vLbl}", id);
                        _optHudSculptTarget.SetItemMetadata(id, "vanilla::" + vKey);
                        if (_isEditingVanillaTarget && !string.IsNullOrEmpty(_activeImpSculptTargetMesh) &&
                            string.Equals(_activeImpSculptTargetMesh, vKey, StringComparison.OrdinalIgnoreCase))
                        {
                            selIdx = id;
                        }
                        id++;
                    }
                }

                if (selIdx < 0 && _optHudSculptTarget.ItemCount > 0)
                {
                    selIdx = 0;
                    string fallbackMeta = _optHudSculptTarget.GetItemMetadata(0).AsString();
                    _isEditingVanillaTarget = fallbackMeta.StartsWith("vanilla::", StringComparison.OrdinalIgnoreCase);
                    _activeImpSculptTargetMesh = _isEditingVanillaTarget
                        ? fallbackMeta["vanilla::".Length..]
                        : (string.IsNullOrEmpty(fallbackMeta) ? null : fallbackMeta);
                    if (string.IsNullOrEmpty(_activeImpSculptTargetMesh)) _activeImpSculptTargetMesh = null;
                }

                if (selIdx >= 0 && selIdx < _optHudSculptTarget.ItemCount)
                    _optHudSculptTarget.Select(selIdx);
            }
            finally
            {
                _isSyncingImpSculptUi = prev;
            }
        }

        private void SyncShapeScaleControlsFromTarget()
        {
            bool prev = _isSyncingImpSculptUi;
            _isSyncingImpSculptUi = true;
            try
            {
                Vector3 sc = Vector3.One;
                float bot = _globalImpBottomFlare, top = _globalImpTopFlare, inf = _globalImpInflateMeters;
                if (!string.IsNullOrEmpty(_activeImpSculptTargetMesh))
                {
                    if (_perMeshScaleXyz.TryGetValue(_activeImpSculptTargetMesh, out var ps)) sc = ps;
                    bot = _perMeshBottomFlare.TryGetValue(_activeImpSculptTargetMesh, out var pb) ? pb : 0f;
                    top = _perMeshTopFlare.TryGetValue(_activeImpSculptTargetMesh, out var pt) ? pt : 0f;
                    inf = _perMeshInflateMeters.TryGetValue(_activeImpSculptTargetMesh, out var pi) ? pi : 0f;
                }
                _spinMeshScaleX?.SetValueNoSignal(sc.X);
                _spinMeshScaleY?.SetValueNoSignal(sc.Y);
                _spinMeshScaleZ?.SetValueNoSignal(sc.Z);
                _sliderImpBottomFlare?.SetValueNoSignal(bot);
                if (_lblImpBottomFlareVal != null) _lblImpBottomFlareVal.Text = $"{(bot > 0 ? "+" : "")}{Mathf.RoundToInt(bot * 100)}%";
                _sliderImpTopFlare?.SetValueNoSignal(top);
                if (_lblImpTopFlareVal != null) _lblImpTopFlareVal.Text = $"{(top > 0 ? "+" : "")}{Mathf.RoundToInt(top * 100)}%";
                _sliderImpInflate?.SetValueNoSignal(inf);
                if (_lblImpInflateVal != null) _lblImpInflateVal.Text = $"{(inf > 0 ? "+" : "")}{inf * 100f:F1}cm";
            }
            finally
            {
                _isSyncingImpSculptUi = prev;
            }
        }

        private void BeginScaleParamHistoryCapture()
        {
            _pendingScaleParamSnapshot ??= CaptureMeshEditHistorySnapshot("Scale / Fit");
        }

        private void CommitScaleParamHistoryCapture()
        {
            if (_pendingScaleParamSnapshot != null)
            {
                _meshEditHistory.PushBeforeMutation(_pendingScaleParamSnapshot, "Scale / Fit");
                _pendingScaleParamSnapshot = null;
                UpdateImportedSculptStatusLabel();
            }
        }

        private void OnPerMeshScaleOrParamChanged(bool pushImmediateUndo = false)
        {
            if (_isSyncingImpSculptUi) return;
            if (pushImmediateUndo && _pendingScaleParamSnapshot == null)
            {
                _meshEditHistory.PushBeforeMutation(CaptureMeshEditHistorySnapshot("Scale / Fit"), "Scale / Fit");
            }
            Vector3 sc = new Vector3(
                (float)(_spinMeshScaleX?.Value ?? 1.0),
                (float)(_spinMeshScaleY?.Value ?? 1.0),
                (float)(_spinMeshScaleZ?.Value ?? 1.0));
            float bot = (float)(_sliderImpBottomFlare?.Value ?? 0.0);
            float top = (float)(_sliderImpTopFlare?.Value ?? 0.0);
            float inf = (float)(_sliderImpInflate?.Value ?? 0.0);

            var scaleDict = _isEditingVanillaTarget ? _vanillaPerMeshScaleXyz : _perMeshScaleXyz;
            var botDict = _isEditingVanillaTarget ? _vanillaPerMeshBottomFlare : _perMeshBottomFlare;
            var topDict = _isEditingVanillaTarget ? _vanillaPerMeshTopFlare : _perMeshTopFlare;
            var infDict = _isEditingVanillaTarget ? _vanillaPerMeshInflateMeters : _perMeshInflateMeters;

            if (!string.IsNullOrEmpty(_activeImpSculptTargetMesh))
            {
                if (sc.IsEqualApprox(Vector3.One)) scaleDict.Remove(_activeImpSculptTargetMesh);
                else scaleDict[_activeImpSculptTargetMesh] = sc;

                if (MathF.Abs(bot) < 1e-4f) botDict.Remove(_activeImpSculptTargetMesh);
                else botDict[_activeImpSculptTargetMesh] = bot;

                if (MathF.Abs(top) < 1e-4f) topDict.Remove(_activeImpSculptTargetMesh);
                else topDict[_activeImpSculptTargetMesh] = top;

                if (MathF.Abs(inf) < 1e-5f) infDict.Remove(_activeImpSculptTargetMesh);
                else infDict[_activeImpSculptTargetMesh] = inf;
            }
            else if (!_isEditingVanillaTarget)
            {
                // Apply to all active meshes when "All Active Meshes" is selected
                _globalImpBottomFlare = bot;
                _globalImpTopFlare = top;
                _globalImpInflateMeters = inf;
                if (!sc.IsEqualApprox(Vector3.One))
                {
                    foreach (var chk in _importedSubmeshCheckboxes)
                        if (GodotObject.IsInstanceValid(chk) && chk.ButtonPressed && chk.HasMeta("SubmeshName"))
                            _perMeshScaleXyz[chk.GetMeta("SubmeshName").AsString()] = sc;
                }
            }

            UpdateImportedSculptStatusLabel();
            if (IsImportedSculptActive())
                RefreshImportedSculptPreviewFromCurrentSettings();
            else
                ScheduleDebouncedLiveRigUpdate();
        }

        private void SetSculptSubMode(bool faceEdit)
        {
            if (_isFaceEditSubMode == faceEdit) return;
            CancelFaceEditTransform(restore: true);
            _isFaceEditSubMode = faceEdit;
            if (faceEdit)
                UpdateBrushRingVisual(Vector3.Zero, Vector3.Up, 0.05f, false);
            else
                ClearFaceEditSelection(refreshVisual: false);
            RefreshFaceEditOverlay3D();
            SyncImportedSculptViewportHud();
            SetBottomStatus(faceEdit
                ? "Edit Faces — Select faces (Lasso/Box/Paint/Island), then press G (Move), S (Scale), or Alt+S (Inflate) with X/Y/Z axis lock & O Proportional Edit."
                : "Brush Sculpt — Left-drag to sculpt live (Grab/Inflate/Shrink/Smooth/Erase). [ / ] resizes brush.", StatusTone.Info);
        }

        private void SetActiveImportedSculptMode(ImportedSculptBrushMode mode)
        {
            _activeImpSculptMode = mode;
            SyncImportedSculptViewportHud();
        }

        private void SyncImportedSculptViewportHud()
        {
            ApplyHudSubtleToggleVisual(_btnHudSculptModeBrush, !_isFaceEditSubMode);
            ApplyHudSubtleToggleVisual(_btnHudSculptModeFaces, _isFaceEditSubMode);
            ApplyHudSubtleToggleVisual(_btnHudSculptModeCut, false);

            bool isExtruding = _isFaceEditSubMode && _faceEditTransformMode == FaceEditTransformMode.Extrude;
            if (_boxHudBrushTools != null) _boxHudBrushTools.Visible = !_isFaceEditSubMode;
            if (_boxHudFaceTools != null) _boxHudFaceTools.Visible = _isFaceEditSubMode;
            if (_boxHudBrushSubRow != null) _boxHudBrushSubRow.Visible = !_isFaceEditSubMode;
            if (_boxHudFaceSubRow != null) _boxHudFaceSubRow.Visible = _isFaceEditSubMode && !isExtruding;
            if (_boxHudExtrudeActiveRow != null) _boxHudExtrudeActiveRow.Visible = isExtruding;
            if (_boxHudShapeScalePopover != null) _boxHudShapeScalePopover.Visible = !_isFaceEditSubMode && _impSculptShowShapeDrawer && _isImpSculptModeActive;

            for (int i = 0; i < _hudSculptModeBtns.Length; i++)
                ApplyHudSubtleToggleVisual(_hudSculptModeBtns[i], i == (int)_activeImpSculptMode);
            for (int i = 0; i < _hudFaceSelectBtns.Length; i++)
                ApplyHudSubtleToggleVisual(_hudFaceSelectBtns[i], i == (int)_faceEditSelectTool);
            for (int i = 0; i < _hudFaceTransformBtns.Length; i++)
                ApplyHudSubtleToggleVisual(_hudFaceTransformBtns[i], (i + 1) == (int)_faceEditTransformMode);
            for (int a = 0; a < _hudFaceAxisBtns.Length; a++)
                ApplyHudSubtleToggleVisual(_hudFaceAxisBtns[a], a == _faceEditAxisLock);

            ApplyHudSubtleToggleVisual(_btnImpSculptMirror, _btnImpSculptMirror?.ButtonPressed ?? true);
            ApplyHudSubtleToggleVisual(_btnHudSculptIsolate, _impSculptIsolateTarget);
            ApplyHudSubtleToggleVisual(_btnHudShapeDrawerToggle, _impSculptShowShapeDrawer);
            ApplyHudSubtleToggleVisual(_btnFaceSelThrough, _faceEditSelectThrough);
            ApplyHudSubtleToggleVisual(_btnFacePropEdit, _faceEditProportional);
            if (_sliderFacePropRadius != null) _sliderFacePropRadius.SetValueNoSignal(_faceEditPropRadius);
            if (_lblFacePropRadiusVal != null) _lblFacePropRadiusVal.Text = $"{_faceEditPropRadius:F2}m";

            if (_lblFaceSelCount != null)
            {
                int faceCnt = GetFaceEditSelectedTriCount();
                if (faceCnt > 0)
                    _lblFaceSelCount.Text = $"{faceCnt:N0} faces";
                else if (_selectedBoundaryLoopIdx >= 0 && _selectedBoundaryLoopIdx < _detectedBoundaryLoops.Count)
                    _lblFaceSelCount.Text = $"Rim ({_detectedBoundaryLoops[_selectedBoundaryLoopIdx].Edges.Count} edges)";
                else
                    _lblFaceSelCount.Text = "0 sel";
            }

            if (_btnHudHeroVisCycle != null)
            {
                bool showHeroVisBtn = !_isEditingVanillaTarget && _workflowIntent != ImportWorkflowIntent.VanillaMeshEdit;
                _btnHudHeroVisCycle.Visible = showHeroVisBtn;
                if (showHeroVisBtn)
                {
                    string hvIcon = _pinEditHeroVisMode switch
                    {
                        0 => "res://assets/at-icons/eye.svg",
                        1 => "res://assets/at-icons/ghost.svg",
                        _ => "res://assets/at-icons/eye_closed.svg"
                    };
                    string hvName = _pinEditHeroVisMode switch { 0 => "Show", 1 => "Ghost", _ => "Hide" };
                    SetButtonIcon(_btnHudHeroVisCycle, hvIcon, 16);
                    _btnHudHeroVisCycle.TooltipText = $"Reference Hero Visibility: {hvName} (click or press H to cycle)";
                    ApplyHudSubtleToggleVisual(_btnHudHeroVisCycle, _pinEditHeroVisMode != 2);
                }
            }
        }

        private void ApplyImpSculptIsolationVisibility()
        {
            if (_isEditingVanillaTarget)
            {
                // When editing a vanilla hero mesh, ensure the preview hero is visible (solid, not hidden)
                if (_pinEditHeroVisMode == 2)
                {
                    SetPinEditHeroVisMode(0);
                }
                if (_previewModelInstance != null && GodotObject.IsInstanceValid(_previewModelInstance))
                {
                    foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewModelInstance))
                        mi.Visible = !_impSculptIsolateTarget;
                }
                if (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                {
                    HashSet<string> keptSet = null;
                    if (_heroKeepCheckboxes != null && _heroKeepCheckboxes.Count > 0)
                    {
                        keptSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var chk in _heroKeepCheckboxes)
                        {
                            if (GodotObject.IsInstanceValid(chk) && chk.ButtonPressed && chk.HasMeta("SubmeshName"))
                                keptSet.Add(chk.GetMeta("SubmeshName").AsString());
                        }
                    }

                    HashSet<string> targetSet = null;
                    if (!string.IsNullOrEmpty(_activeImpSculptTargetMesh))
                    {
                        targetSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _activeImpSculptTargetMesh };
                    }

                    var heroMeshes = _previewGhostMeshes.Count > 0
                        ? _previewGhostMeshes.Where(m => m != null && GodotObject.IsInstanceValid(m)).ToList()
                        : CustomModelAutoRigger.CollectMeshes(_previewHeroClone);

                    foreach (var mi in heroMeshes)
                    {
                        if (mi?.Mesh == null) continue;
                        string miName = mi.Name.ToString();
                        int surfCount = mi.Mesh.GetSurfaceCount();
                        if (surfCount <= 0) continue;

                        bool anyShown = false;
                        bool allShown = true;
                        bool[] showSurf = new bool[surfCount];
                        for (int s = 0; s < surfCount; s++)
                        {
                            string dk = CustomModelAutoRigger.MakeOriginalSurfaceDeformKey(mi, s);
                            bool isTargetSurf = targetSet != null &&
                                (CustomModelAutoRigger.IsOriginalSurfaceKept(targetSet, miName, s) ||
                                 string.Equals(dk, _activeImpSculptTargetMesh, StringComparison.OrdinalIgnoreCase));
                            bool isKeptSurf = keptSet == null ||
                                CustomModelAutoRigger.IsOriginalSurfaceKept(keptSet, miName, s) ||
                                keptSet.Contains(dk);

                            bool show = (_impSculptIsolateTarget && targetSet != null)
                                ? isTargetSurf
                                : (isKeptSurf || isTargetSurf);
                            showSurf[s] = show;
                            if (show) anyShown = true;
                            else allShown = false;
                        }

                        if (!anyShown)
                        {
                            mi.Visible = false;
                        }
                        else if (allShown)
                        {
                            if (_previewHeroOriginalMaterials.TryGetValue(mi, out var orig))
                            {
                                mi.MaterialOverride = orig.Override;
                                for (int s = 0; s < surfCount; s++)
                                {
                                    Material mat = (orig.SurfaceOverrides != null && s < orig.SurfaceOverrides.Length)
                                        ? orig.SurfaceOverrides[s]
                                        : null;
                                    mi.SetSurfaceOverrideMaterial(s, mat);
                                }
                            }
                            else
                            {
                                mi.MaterialOverride = null;
                                for (int s = 0; s < surfCount; s++) mi.SetSurfaceOverrideMaterial(s, null);
                            }
                            mi.Visible = true;
                        }
                        else
                        {
                            // Multi-surface vanilla mesh (e.g. Mina's body::0 / body::1): hide unchecked surfaces individually!
                            mi.MaterialOverride = null;
                            _previewHeroOriginalMaterials.TryGetValue(mi, out var orig);
                            _hiddenSurfaceMaterial ??= CustomModelAutoRigger.CreateHiddenSurfaceMaterial();
                            for (int s = 0; s < surfCount; s++)
                            {
                                if (showSurf[s])
                                {
                                    Material mat = (orig.SurfaceOverrides != null && s < orig.SurfaceOverrides.Length)
                                        ? orig.SurfaceOverrides[s]
                                        : null;
                                    mi.SetSurfaceOverrideMaterial(s, mat);
                                }
                                else
                                {
                                    mi.SetSurfaceOverrideMaterial(s, _hiddenSurfaceMaterial);
                                }
                            }
                            mi.Visible = true;
                        }
                    }
                }
                return;
            }

            // When isolating an accessory/imported mesh, also hide the reference hero body so the accessory is truly isolated!
            if (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
            {
                _previewHeroClone.Visible = !(_isImpSculptModeActive && _impSculptIsolateTarget) && _pinEditHeroVisMode != 2;
            }

            if (_previewModelInstance == null || !GodotObject.IsInstanceValid(_previewModelInstance)) return;
            var filter = GetActiveImportedSubmeshFilter();
            foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewModelInstance))
            {
                string mName = mi.Name.ToString();
                bool active = filter == null || filter.Contains(mName);
                if (!active) { mi.Visible = false; continue; }
                if (_isImpSculptModeActive && _impSculptIsolateTarget && !string.IsNullOrEmpty(_activeImpSculptTargetMesh))
                    mi.Visible = string.Equals(mName, _activeImpSculptTargetMesh, StringComparison.OrdinalIgnoreCase);
                else
                    mi.Visible = true;
            }
        }

        private void OpenPartialCutRestoreGhostMode()
        {
            if (!_isImpSculptModeActive) return;

            string targetKey = _activeImpSculptTargetMesh;
            bool isVanilla = _isEditingVanillaTarget;

            // If "All Meshes" is selected, pick the first mesh/surface that actually has cut triangles (or the first active cache)
            if (string.IsNullOrEmpty(targetKey))
            {
                var targetMaskDict = isVanilla ? _originalMeshCutMasks : _importedMeshCutMasks;
                if (targetMaskDict != null && targetMaskDict.Count > 0)
                {
                    foreach (var kv in targetMaskDict)
                    {
                        if (kv.Value != null && kv.Value.Length > 0)
                        {
                            targetKey = isVanilla ? kv.Key : kv.Key.Split(new[] { "::" }, StringSplitOptions.None)[0];
                            break;
                        }
                    }
                }
                if (string.IsNullOrEmpty(targetKey) && _impSculptCaches.Count > 0)
                {
                    string firstKey = _impSculptCaches[0].SurfaceKey ?? "";
                    targetKey = isVanilla ? firstKey : firstKey.Split(new[] { "::" }, StringSplitOptions.None)[0];
                }
            }

            if (string.IsNullOrEmpty(targetKey))
            {
                SetBottomStatus("Select a target mesh first to partially restore cut faces.", StatusTone.Warning);
                return;
            }

            ExitImportedSculptMode(bakeToRig: false);
            if (isVanilla)
                EnterMeshCutModeForOriginalHero(targetKey, targetKey);
            else
                EnterMeshCutModeForImportedMesh(targetKey, targetKey);

            SetMeshCutRestoreMode(true);
            SetBottomStatus($"Ghost Restore active on '{targetKey}' — paint/lasso the ghosted removed faces and click Restore Selected.", StatusTone.Info);
        }

        private void EnterImportedSculptModeForMesh(string meshName, bool isVanillaTarget = false, bool startInFaceEdit = false)
        {
            if (_isMeshCutModeActive) ExitMeshCutMode();
            if (IsWeaponSocketHudActive()) ExitWeaponSocketHud();
            if (_isGizmoEditingSyntheticChain) SetSyntheticChainGizmoActive(false);
            if (_btnWeightPaintMode != null && _btnWeightPaintMode.ButtonPressed)
                _btnWeightPaintMode.ButtonPressed = false;
            if (_btnDeformBrushToggle != null && _btnDeformBrushToggle.ButtonPressed)
                _btnDeformBrushToggle.ButtonPressed = false;
            if (_isEditReferenceBonesMode)
                _isEditReferenceBonesMode = false;
            if (_optGizmoTarget != null) SelectGizmoTargetById(0);

            _isEditingVanillaTarget = isVanillaTarget;
            _activeImpSculptTargetMesh = string.IsNullOrEmpty(meshName) ? null : meshName;
            _isImpSculptModeActive = true;
            _isFaceEditSubMode = startInFaceEdit;
            _selectedBoundaryLoopIdx = -1;
            _hoveredBoundaryLoopIdx = -1;
            ClearFaceEditSelection(refreshVisual: false);

            // Mesh editing (Sculpt / Edit Faces / Cut) operates in Rest/Bind Pose:
            // pause any running animation, reset the hero skeleton to Rest Pose, and lock the Animation Bar
            // so the reference hero and edited mesh never desync!
            SetMeshEditorAnimationLock(locked: true);

            PopulateSculptTargetDropdown();
            SyncShapeScaleControlsFromTarget();

            // Automatically switch preview into live Sculpt Pose (unposed _previewModelRoot visible, _previewRiggedContainer hidden)
            CapturePristineImportedSculptMeshes();
            ApplyLandmarkPreviewState();
            ApplyImpSculptIsolationVisibility();
            RefreshImportedSculptPreviewFromCurrentSettings();
            SetMeshEditorHudVisible(true);
            UpdateImportedSculptStatusLabel();
            SyncImportedSculptViewportHud();

            string scopeLbl = string.IsNullOrEmpty(_activeImpSculptTargetMesh)
                ? (_isEditingVanillaTarget ? "All Vanilla Hero Meshes" : "All Imported Meshes")
                : _activeImpSculptTargetMesh;
            SetBottomStatus($"Mesh Editor ({scopeLbl}) — Sculpt, Edit (G/S/E/F/X), or Cut. Ctrl+Z Undo · Ctrl+Y Redo · Esc Done.", StatusTone.Info);
        }

        private void CapturePristineImportedSculptMeshes()
        {
            if (_impSculptPristineMeshes.Count > 0) return;
            if (_previewModelInstance == null || !GodotObject.IsInstanceValid(_previewModelInstance)) return;
            foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewModelInstance))
            {
                if (mi?.Mesh != null && GodotObject.IsInstanceValid(mi))
                    _impSculptPristineMeshes[mi] = mi.Mesh;
            }
        }

        private void RestorePristineImportedSculptMeshes(bool clearAfter)
        {
            _impSculptOriginalMeshRestore?.Invoke();
            _impSculptOriginalMeshRestore = null;
            foreach (var (mi, origMesh) in _impSculptPristineMeshes)
            {
                if (mi != null && GodotObject.IsInstanceValid(mi) && origMesh != null)
                    mi.Mesh = origMesh;
            }
            if (clearAfter)
                _impSculptPristineMeshes.Clear();
        }

        private void ExitImportedSculptMode(bool bakeToRig = true)
        {
            if (!_isImpSculptModeActive) return;
            CancelFaceEditTransform(restore: true);
            ClearFaceEditSelection(refreshVisual: false);
            DestroyFaceEditOverlays3D();
            DestroyBoundaryLoopOverlay3D();
            _meshCutOverlay2D?.Cancel();

            _isImpSculptModeActive = false;
            _isImpSculptBrushing = false;
            _impSculptIsolateTarget = false;
            _impGrabVerts.Clear();
            _impGrabInitialDeltas.Clear();
            UpdateBrushRingVisual(Vector3.Zero, Vector3.Up, 0.05f, false);
            SetMeshEditorHudVisible(false);

            RestorePristineImportedSculptMeshes(clearAfter: true);
            _impSculptCaches.Clear();
            SyncPreviewModelMeshVisibility();

            // Unlock Animation Bar and restore prior animation selection/playback
            SetMeshEditorAnimationLock(locked: false);

            if (bakeToRig)
            {
                ExecuteLiveRigUpdate();
                ApplyLandmarkPreviewState();
                RefreshAllMeshSculptCardBadges();
                SetBottomStatus("Baked mesh edits onto hero rig.", StatusTone.Success);
            }
        }

        private void SetMeshEditorAnimationLock(bool locked)
        {
            if (locked)
            {
                if (!_impSculptLockedAnimBar)
                {
                    _impSculptSavedAnimIdx = _optTestAnim != null ? _optTestAnim.Selected : -1;
                    _impSculptSavedAnimPos = _previewAnimPlayer != null ? _previewAnimPlayer.CurrentAnimationPosition : 0.0;
                    _impSculptSavedAnimWasPlaying = _previewAnimPlayer != null && _previewAnimPlayer.IsPlaying();
                    _impSculptLockedAnimBar = true;
                }
                _previewAnimPlayer?.Stop();
                _previewHeroSkeleton?.ResetBonePoses();
                if (_optTestAnim != null)
                {
                    _optTestAnim.Disabled = true;
                    _optTestAnim.TooltipText = "Animation playback is paused in Rest Pose while Mesh Editor is active. Click Done to resume.";
                }
                if (_btnAnimPlayPause != null) _btnAnimPlayPause.Disabled = true;
                if (_sliderAnimTimeline != null) _sliderAnimTimeline.Editable = false;
                if (_optAnimSpeed != null) _optAnimSpeed.Disabled = true;
            }
            else if (_impSculptLockedAnimBar)
            {
                _impSculptLockedAnimBar = false;
                if (_optTestAnim != null)
                {
                    _optTestAnim.Disabled = false;
                    _optTestAnim.TooltipText = "Preview hero animation to test skinning and cloth deformation";
                }
                if (_btnAnimPlayPause != null) _btnAnimPlayPause.Disabled = false;
                if (_sliderAnimTimeline != null) _sliderAnimTimeline.Editable = true;
                if (_optAnimSpeed != null) _optAnimSpeed.Disabled = false;

                if (_impSculptSavedAnimIdx > 0 && _optTestAnim != null && _impSculptSavedAnimIdx < _optTestAnim.ItemCount &&
                    _previewAnimPlayer != null && GodotObject.IsInstanceValid(_previewAnimPlayer))
                {
                    string animName = _optTestAnim.GetItemText(_impSculptSavedAnimIdx);
                    if (!string.IsNullOrEmpty(animName) && _previewAnimPlayer.HasAnimation(animName))
                    {
                        _previewAnimPlayer.Play(animName);
                        _previewAnimPlayer.Seek(_impSculptSavedAnimPos, update: true);
                        if (!_impSculptSavedAnimWasPlaying) _previewAnimPlayer.Pause();
                    }
                }
                _impSculptSavedAnimIdx = -1;
            }
        }

        private void RefreshImportedSculptPreviewFromCurrentSettings()
        {
            if (_isEditingVanillaTarget)
            {
                ApplyPreviewHeroDeformation();
                ApplyImpSculptIsolationVisibility();
                RebuildImportedSculptCaches();
                RefreshDetectedBoundaryLoopsAndOverlay();
                RefreshFaceEditOverlay3D();
                return;
            }

            // Always restore true pristine meshes first so Undo back to 0 strokes cleanly reverts liveMesh edits!
            RestorePristineImportedSculptMeshes(clearAfter: false);
            if (_previewModelInstance == null || !GodotObject.IsInstanceValid(_previewModelInstance)) return;
            CapturePristineImportedSculptMeshes();

            var opts = GatherRiggingOptions();
            if (_importedMeshExpansionOps.Count > 0)
            {
                MeshExpansionCore.ApplyExpansionOpsToScene(
                    _previewModelInstance,
                    _importedMeshExpansionOps,
                    _previewHeroClone,
                    _previewHeroSkeleton,
                    BuildCurrentAlignedTransform(),
                    opts.KeptOriginalSubmeshNames,
                    _targetRigPrefix);
            }
            _impSculptOriginalMeshRestore = CustomModelAutoRigger.ApplyImportedMeshSculptToScene(_previewModelInstance, opts);
            var previewImpMeshes = CustomModelAutoRigger.CollectMeshes(_previewModelInstance);
            foreach (var pm in previewImpMeshes)
            {
                if (pm != null && GodotObject.IsInstanceValid(pm) && pm.HasMeta("OriginalPreCutMesh"))
                    pm.RemoveMeta("OriginalPreCutMesh");
            }
            if (_importedMeshCutMasks.Count > 0)
            {
                CustomModelAutoRigger.ApplyImportedMeshCutMasks(previewImpMeshes, _importedMeshCutMasks);
            }
            ApplyImpSculptIsolationVisibility();
            RebuildImportedSculptCaches();
            RefreshDetectedBoundaryLoopsAndOverlay();
            RefreshFaceEditOverlay3D();
        }

        private void RefreshAllMeshSculptCardBadges()
        {
            foreach (var (chk, card) in _importedSubmeshCards)
            {
                if (!GodotObject.IsInstanceValid(chk) || !GodotObject.IsInstanceValid(card) || !chk.HasMeta("SubmeshName"))
                    continue;
                string mName = chk.GetMeta("SubmeshName").AsString();
                bool hasScale = _perMeshScaleXyz.TryGetValue(mName, out var sc) && !sc.IsEqualApprox(Vector3.One);
                bool hasParam = (_perMeshBottomFlare.TryGetValue(mName, out var pb) && MathF.Abs(pb) > 1e-4f) ||
                                (_perMeshTopFlare.TryGetValue(mName, out var pt) && MathF.Abs(pt) > 1e-4f) ||
                                (_perMeshInflateMeters.TryGetValue(mName, out var pi) && MathF.Abs(pi) > 1e-5f);
                bool hasSculpt = _importedSculptDeltas.Keys.Any(k => k.StartsWith(mName + CustomModelAutoRigger.SurfaceKeepSeparator, StringComparison.OrdinalIgnoreCase));
                bool hasExpand = _importedMeshExpansionOps.Any(o => o != null &&
                    (string.Equals(o.TargetSurfaceKey, mName, StringComparison.OrdinalIgnoreCase) ||
                     o.TargetSurfaceKey.StartsWith(mName + CustomModelAutoRigger.SurfaceKeepSeparator, StringComparison.OrdinalIgnoreCase)));
                card.SetSculptBadge(hasScale || hasParam || hasSculpt || hasExpand);
            }
        }

        private void UpdateImportedSculptStatusLabel()
        {
            int vCnt = 0;
            foreach (var map in _importedSculptDeltas.Values) vCnt += map.Count;
            foreach (var map in _deformSculptDeltas.Values) vCnt += map.Count;
            bool hasParam = MathF.Abs(_globalImpBottomFlare) > 0.001f ||
                            MathF.Abs(_globalImpTopFlare) > 0.001f ||
                            MathF.Abs(_globalImpInflateMeters) > 0.0005f ||
                            _perMeshScaleXyz.Count > 0 || _perMeshBottomFlare.Count > 0 ||
                            _perMeshTopFlare.Count > 0 || _perMeshInflateMeters.Count > 0 ||
                            _vanillaPerMeshScaleXyz.Count > 0 || _vanillaPerMeshBottomFlare.Count > 0 ||
                            _vanillaPerMeshTopFlare.Count > 0 || _vanillaPerMeshInflateMeters.Count > 0;
            bool hasOps = _importedMeshExpansionOps.Count > 0 || _vanillaMeshExpansionOps.Count > 0;

            if (_btnImpSculptUndo != null)
            {
                _btnImpSculptUndo.Disabled = !_meshEditHistory.CanUndo;
                _btnImpSculptUndo.TooltipText = _meshEditHistory.CanUndo
                    ? $"Undo: {_meshEditHistory.NextUndoLabel} (Ctrl+Z)"
                    : "Undo (Ctrl+Z)";
            }
            if (_btnImpSculptRedo != null)
            {
                _btnImpSculptRedo.Disabled = !_meshEditHistory.CanRedo;
                _btnImpSculptRedo.TooltipText = _meshEditHistory.CanRedo
                    ? $"Redo: {_meshEditHistory.NextRedoLabel} (Ctrl+Y / Ctrl+Shift+Z)"
                    : "Redo (Ctrl+Y / Ctrl+Shift+Z)";
            }
            if (_btnImpSculptReset != null) _btnImpSculptReset.Disabled = vCnt == 0 && !hasParam && !hasOps;
            if (_btnExpandUndo != null) _btnExpandUndo.Disabled = !hasOps;
            if (_btnExpandClear != null) _btnExpandClear.Disabled = !hasOps;
            RefreshAllMeshSculptCardBadges();
        }

        private void OnImportedSculptUndoPressed()
        {
            // If user pressed Ctrl+Z mid-transform, cleanly cancel the active transform first!
            if (_faceEditTransformMode != FaceEditTransformMode.None)
            {
                CancelFaceEditTransform(restore: true);
                SetBottomStatus("Cancelled active transform.", StatusTone.Info);
                return;
            }
            if (!_meshEditHistory.CanUndo) return;
            var current = CaptureMeshEditHistorySnapshot();
            if (_meshEditHistory.TryUndo(current, out var restored, out string label))
            {
                RestoreMeshEditHistorySnapshot(restored, rebuildPreview: true);
                SyncImportedSculptViewportHud();
                SetBottomStatus($"Undid: {label}", StatusTone.Info);
            }
        }

        private void OnImportedSculptRedoPressed()
        {
            if (_faceEditTransformMode != FaceEditTransformMode.None)
                CancelFaceEditTransform(restore: true);
            if (!_meshEditHistory.CanRedo) return;
            var current = CaptureMeshEditHistorySnapshot();
            if (_meshEditHistory.TryRedo(current, out var restored, out string label))
            {
                RestoreMeshEditHistorySnapshot(restored, rebuildPreview: true);
                SyncImportedSculptViewportHud();
                SetBottomStatus($"Redid: {label}", StatusTone.Info);
            }
        }

        private void OnImportedSculptResetPressed()
        {
            var before = CaptureMeshEditHistorySnapshot("Reset Target");
            bool hadAnything = false;

            if (_isEditingVanillaTarget)
            {
                if (!string.IsNullOrEmpty(_activeImpSculptTargetMesh))
                {
                    hadAnything |= _vanillaPerMeshScaleXyz.Remove(_activeImpSculptTargetMesh);
                    hadAnything |= _vanillaPerMeshBottomFlare.Remove(_activeImpSculptTargetMesh);
                    hadAnything |= _vanillaPerMeshTopFlare.Remove(_activeImpSculptTargetMesh);
                    hadAnything |= _vanillaPerMeshInflateMeters.Remove(_activeImpSculptTargetMesh);
                    foreach (var k in _deformSculptDeltas.Keys.Where(k =>
                        string.Equals(k, _activeImpSculptTargetMesh, StringComparison.OrdinalIgnoreCase) ||
                        k.StartsWith(_activeImpSculptTargetMesh + CustomModelAutoRigger.SurfaceKeepSeparator, StringComparison.OrdinalIgnoreCase)).ToList())
                    {
                        hadAnything |= _deformSculptDeltas.Remove(k);
                    }
                    hadAnything |= _vanillaMeshExpansionOps.RemoveAll(op => op != null &&
                        (string.Equals(op.TargetSurfaceKey, _activeImpSculptTargetMesh, StringComparison.OrdinalIgnoreCase) ||
                         op.TargetSurfaceKey.StartsWith(_activeImpSculptTargetMesh + CustomModelAutoRigger.SurfaceKeepSeparator, StringComparison.OrdinalIgnoreCase))) > 0;
                }
                else
                {
                    hadAnything = _deformSculptDeltas.Count > 0 || _vanillaMeshExpansionOps.Count > 0 ||
                                  _vanillaPerMeshScaleXyz.Count > 0 || _vanillaPerMeshBottomFlare.Count > 0 ||
                                  _vanillaPerMeshTopFlare.Count > 0 || _vanillaPerMeshInflateMeters.Count > 0;
                    _deformSculptDeltas.Clear();
                    _vanillaMeshExpansionOps.Clear();
                    _vanillaPerMeshScaleXyz.Clear();
                    _vanillaPerMeshBottomFlare.Clear();
                    _vanillaPerMeshTopFlare.Clear();
                    _vanillaPerMeshInflateMeters.Clear();
                }
            }
            else if (!string.IsNullOrEmpty(_activeImpSculptTargetMesh))
            {
                hadAnything |= _perMeshScaleXyz.Remove(_activeImpSculptTargetMesh);
                hadAnything |= _perMeshBottomFlare.Remove(_activeImpSculptTargetMesh);
                hadAnything |= _perMeshTopFlare.Remove(_activeImpSculptTargetMesh);
                hadAnything |= _perMeshInflateMeters.Remove(_activeImpSculptTargetMesh);
                foreach (var k in _importedSculptDeltas.Keys.Where(k => k.StartsWith(_activeImpSculptTargetMesh + CustomModelAutoRigger.SurfaceKeepSeparator, StringComparison.OrdinalIgnoreCase)).ToList())
                    hadAnything |= _importedSculptDeltas.Remove(k);
                hadAnything |= _importedMeshExpansionOps.RemoveAll(op => op != null &&
                    (string.Equals(op.TargetSurfaceKey, _activeImpSculptTargetMesh, StringComparison.OrdinalIgnoreCase) ||
                     op.TargetSurfaceKey.StartsWith(_activeImpSculptTargetMesh + CustomModelAutoRigger.SurfaceKeepSeparator, StringComparison.OrdinalIgnoreCase))) > 0;
            }
            else
            {
                hadAnything = _importedSculptDeltas.Count > 0 || _importedMeshExpansionOps.Count > 0 ||
                              _perMeshScaleXyz.Count > 0 || _perMeshBottomFlare.Count > 0 ||
                              _perMeshTopFlare.Count > 0 || _perMeshInflateMeters.Count > 0 ||
                              MathF.Abs(_globalImpBottomFlare) > 1e-4f || MathF.Abs(_globalImpTopFlare) > 1e-4f || MathF.Abs(_globalImpInflateMeters) > 1e-5f;
                _importedSculptDeltas.Clear();
                _importedMeshExpansionOps.Clear();
                _perMeshScaleXyz.Clear();
                _perMeshBottomFlare.Clear();
                _perMeshTopFlare.Clear();
                _perMeshInflateMeters.Clear();
                _globalImpBottomFlare = 0f;
                _globalImpTopFlare = 0f;
                _globalImpInflateMeters = 0f;
            }

            if (hadAnything)
                _meshEditHistory.PushBeforeMutation(before, "Reset Target");

            SyncShapeScaleControlsFromTarget();
            UpdateImportedSculptStatusLabel();
            if (IsImportedSculptActive())
                RefreshImportedSculptPreviewFromCurrentSettings();
            else
                ExecuteLiveRigUpdate();
            if (hadAnything)
                SetBottomStatus("Reset mesh edits on target (Ctrl+Z to undo).", StatusTone.Info);
        }

        private void ResetImportedSculptStateForModalOpen()
        {
            RestorePristineImportedSculptMeshes(clearAfter: true);
            DestroyFaceEditOverlays3D();
            DestroyBoundaryLoopOverlay3D();
            _isImpSculptModeActive = false;
            _isEditingVanillaTarget = false;
            _activeImpSculptTargetMesh = null;
            _impSculptIsolateTarget = false;
            _impSculptShowExpandDrawer = false;
            if (_boxHudExpandRow != null) _boxHudExpandRow.Visible = false;
            _btnHudExpandDrawerToggle?.SetPressedNoSignal(false);
            _importedMeshExpansionOps.Clear();
            _vanillaMeshExpansionOps.Clear();
            _vanillaPerMeshScaleXyz.Clear();
            _vanillaPerMeshBottomFlare.Clear();
            _vanillaPerMeshTopFlare.Clear();
            _vanillaPerMeshInflateMeters.Clear();
            _detectedBoundaryLoops.Clear();
            _selectedBoundaryLoopIdx = 0;
            _isFaceEditSubMode = false;
            _faceEditSelectedTris.Clear();
            _faceEditTransformMode = FaceEditTransformMode.None;
            _globalImpBottomFlare = 0f;
            _globalImpTopFlare = 0f;
            _globalImpInflateMeters = 0f;
            _perMeshScaleXyz.Clear();
            _perMeshBottomFlare.Clear();
            _perMeshTopFlare.Clear();
            _perMeshInflateMeters.Clear();
            _importedSculptDeltas.Clear();
            _meshEditHistory.Clear();
            _impSculptCaches.Clear();
            _isImpSculptBrushing = false;
            _pendingMeshEditSnapshot = null;
            _pendingScaleParamSnapshot = null;
            _impSculptStrokeMutated = false;
            SetMeshEditorHudVisible(false);
            SyncShapeScaleControlsFromTarget();
            UpdateImportedSculptStatusLabel();
        }

        private void RestoreImportedSculptOptions(CustomModelAutoRigger.RiggingOptions options)
        {
            if (options == null) return;
            _globalImpBottomFlare = options.ImportedMeshBottomFlare;
            _globalImpTopFlare = options.ImportedMeshTopFlare;
            _globalImpInflateMeters = options.ImportedMeshInflateMeters;

            _perMeshScaleXyz.Clear();
            if (options.PerMeshScaleXYZ != null)
                foreach (var (k, v) in options.PerMeshScaleXYZ) _perMeshScaleXyz[k] = v;
            _perMeshBottomFlare.Clear();
            if (options.PerMeshBottomFlare != null)
                foreach (var (k, v) in options.PerMeshBottomFlare) _perMeshBottomFlare[k] = v;
            _perMeshTopFlare.Clear();
            if (options.PerMeshTopFlare != null)
                foreach (var (k, v) in options.PerMeshTopFlare) _perMeshTopFlare[k] = v;
            _perMeshInflateMeters.Clear();
            if (options.PerMeshInflateMeters != null)
                foreach (var (k, v) in options.PerMeshInflateMeters) _perMeshInflateMeters[k] = v;

            _importedSculptDeltas.Clear();
            if (options.ImportedMeshSculptDeltas != null)
            {
                foreach (var (sk, vMap) in options.ImportedMeshSculptDeltas)
                    if (!string.IsNullOrEmpty(sk) && vMap != null && vMap.Count > 0)
                        _importedSculptDeltas[sk] = new Dictionary<int, Vector3>(vMap);
            }
            _importedMeshExpansionOps.Clear();
            if (options.ImportedMeshExpansionOps != null)
            {
                foreach (var op in options.ImportedMeshExpansionOps)
                {
                    if (op != null && !string.IsNullOrWhiteSpace(op.TargetSurfaceKey))
                        _importedMeshExpansionOps.Add(op.Clone());
                }
            }
            _vanillaMeshExpansionOps.Clear();
            if (options.OriginalMeshExpansionOps != null)
            {
                foreach (var op in options.OriginalMeshExpansionOps)
                {
                    if (op != null && !string.IsNullOrWhiteSpace(op.TargetSurfaceKey))
                        _vanillaMeshExpansionOps.Add(op.Clone());
                }
            }
            SyncShapeScaleControlsFromTarget();
            UpdateImportedSculptStatusLabel();
        }

        // =====================================================================
        // Phase 3: Essential Mesh Expansion Helpers & 3D Open-Loop Overlay
        // =====================================================================

        private void DestroyBoundaryLoopOverlay3D()
        {
            if (_boundaryLoopOverlayMesh != null && GodotObject.IsInstanceValid(_boundaryLoopOverlayMesh))
            {
                _boundaryLoopOverlayMesh.QueueFree();
            }
            _boundaryLoopOverlayMesh = null;
        }

        private void CycleSelectedBoundaryLoop(int delta)
        {
            if (_detectedBoundaryLoops == null || _detectedBoundaryLoops.Count == 0)
            {
                RefreshDetectedBoundaryLoopsAndOverlay();
                return;
            }
            _selectedBoundaryLoopIdx = (_selectedBoundaryLoopIdx + delta + _detectedBoundaryLoops.Count) % _detectedBoundaryLoops.Count;
            UpdateBoundaryLoopOverlayVisual();
        }

        private void RefreshDetectedBoundaryLoopsAndOverlay()
        {
            _detectedBoundaryLoops.Clear();
            var rawLoops = new List<MeshBoundaryLoop>();
            foreach (var c in _impSculptCaches)
            {
                if (c?.DisplayMi?.Mesh == null) continue;
                int surfIdx = c.DisplayMi == c.SourceMi ? c.SurfaceIndex : 0;
                if (surfIdx < 0 || surfIdx >= c.DisplayMi.Mesh.GetSurfaceCount()) continue;
                var arr = c.DisplayMi.Mesh.SurfaceGetArrays(surfIdx);
                if (arr == null || arr.Count <= (int)Mesh.ArrayType.Vertex) continue;
                var verts = CustomModelAutoRigger.GetVector3Array(arr[(int)Mesh.ArrayType.Vertex]);
                var idx = arr.Count > (int)Mesh.ArrayType.Index ? CustomModelAutoRigger.GetInt32Array(arr[(int)Mesh.ArrayType.Index]) : null;
                if (verts == null || verts.Length < 3) continue;
                rawLoops.AddRange(MeshExpansionCore.FindOpenBoundaryLoops(verts, idx, c.SurfaceKey));
            }
            _detectedBoundaryLoops = MeshExpansionCore.FilterSignificantBoundaryLoops(rawLoops);

            if (_selectedBoundaryLoopIdx >= _detectedBoundaryLoops.Count)
                _selectedBoundaryLoopIdx = -1;
            if (_hoveredBoundaryLoopIdx >= _detectedBoundaryLoops.Count)
                _hoveredBoundaryLoopIdx = -1;

            UpdateBoundaryLoopOverlayVisual();
        }

        private void UpdateBoundaryLoopOverlayVisual()
        {
            bool showOverlay = IsFaceEditActive() &&
                               (_faceEditSelectTool == FaceEditSelectTool.RimLoop || _selectedBoundaryLoopIdx >= 0) &&
                               _detectedBoundaryLoops.Count > 0 &&
                               _previewWorldRoot != null && GodotObject.IsInstanceValid(_previewWorldRoot);

            if (!showOverlay)
            {
                if (_boundaryLoopOverlayMesh != null && GodotObject.IsInstanceValid(_boundaryLoopOverlayMesh))
                    _boundaryLoopOverlayMesh.Visible = false;
                return;
            }

            if (_boundaryLoopOverlayMesh == null || !GodotObject.IsInstanceValid(_boundaryLoopOverlayMesh))
            {
                _boundaryLoopOverlayMesh = new MeshInstance3D
                {
                    Name = "BoundaryLoopOverlay3D",
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    // Strictly clear Visual Layer 21 (bit 20) per AGENTS.md painting isolation rule
                    Layers = 1u
                };
                var mat = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    VertexColorUseAsAlbedo = true,
                    NoDepthTest = true,
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha
                };
                _boundaryLoopOverlayMesh.MaterialOverride = mat;
                _previewWorldRoot.AddChild(_boundaryLoopOverlayMesh);
            }

            var im = new ImmediateMesh();
            im.SurfaceBegin(Mesh.PrimitiveType.Lines);
            Transform3D worldInv = _previewWorldRoot.GlobalTransform.AffineInverse();
            int maxDraw = _faceEditSelectTool == FaceEditSelectTool.RimLoop ? Math.Min(_detectedBoundaryLoops.Count, 12) : _detectedBoundaryLoops.Count;

            for (int li = 0; li < _detectedBoundaryLoops.Count; li++)
            {
                bool selected = li == _selectedBoundaryLoopIdx;
                bool hovered = li == _hoveredBoundaryLoopIdx && _faceEditSelectTool == FaceEditSelectTool.RimLoop;
                if (!selected && !hovered && (_faceEditSelectTool != FaceEditSelectTool.RimLoop || li >= maxDraw))
                    continue;

                var lp = _detectedBoundaryLoops[li];
                if (lp.OrderedPositions == null || lp.OrderedPositions.Length < 2) continue;
                var c = FindSculptCacheBySurfaceKey(lp.SurfaceKey);
                if (c == null) continue;

                Color col = selected
                    ? new Color(1.0f, 0.85f, 0.15f, 1.0f)
                    : (hovered ? new Color(0.20f, 0.95f, 1.0f, 0.95f) : new Color(0.35f, 0.78f, 1.0f, 0.30f));

                int n = lp.OrderedPositions.Length;
                int segEnd = lp.IsClosed ? n : n - 1;
                for (int k = 0; k < segEnd; k++)
                {
                    Vector3 a = worldInv * (c.LocalToWorld * lp.OrderedPositions[k]);
                    Vector3 b = worldInv * (c.LocalToWorld * lp.OrderedPositions[(k + 1) % n]);
                    im.SurfaceSetColor(col);
                    im.SurfaceAddVertex(a);
                    im.SurfaceSetColor(col);
                    im.SurfaceAddVertex(b);
                }
            }

            im.SurfaceEnd();
            _boundaryLoopOverlayMesh.Mesh = im;
            _boundaryLoopOverlayMesh.Visible = true;
        }

        private void ExecuteMeshExpansionOp(MeshExpansionOpKind kind)
        {
            if (_previewModelInstance == null || !GodotObject.IsInstanceValid(_previewModelInstance)) return;

            string targetSurfaceKey = "";
            int loopIdx = 0;
            Vector3 seedLocal = Vector3.Zero;
            bool hasSeed = false;

            if (kind == MeshExpansionOpKind.FlipNormals)
            {
                if (!string.IsNullOrEmpty(_activeImpSculptTargetMesh))
                {
                    targetSurfaceKey = CustomModelAutoRigger.MakeSurfaceKeepKey(_activeImpSculptTargetMesh, 0);
                }
                else
                {
                    var firstMi = CustomModelAutoRigger.CollectMeshes(_previewModelInstance).FirstOrDefault(m => m?.Mesh != null);
                    if (firstMi == null) return;
                    targetSurfaceKey = CustomModelAutoRigger.MakeSurfaceKeepKey(firstMi.Name.ToString(), 0);
                }
            }
            else
            {
                if (_detectedBoundaryLoops.Count == 0)
                    RefreshDetectedBoundaryLoopsAndOverlay();

                if (_detectedBoundaryLoops.Count == 0)
                {
                    SetBottomStatus("No open boundary loops detected on the target mesh (mesh is already watertight).", StatusTone.Warning);
                    return;
                }

                var loop = _detectedBoundaryLoops[Math.Clamp(_selectedBoundaryLoopIdx, 0, _detectedBoundaryLoops.Count - 1)];
                targetSurfaceKey = loop.SurfaceKey;
                loopIdx = loop.Index;
                seedLocal = loop.Centroid;
                hasSeed = true;
            }

            var op = new MeshExpansionOp
            {
                Kind = kind,
                TargetSurfaceKey = targetSurfaceKey,
                LoopIndex = loopIdx,
                SeedCentroidLocal = seedLocal,
                HasSeedCentroid = hasSeed,
                LengthMeters = Math.Clamp((float)(_spinExpandLengthCm?.Value ?? 8.0) / 100.0f, 0.005f, 1.5f),
                Segments = Math.Clamp((int)(_spinExpandSegments?.Value ?? 2), 1, 6),
                TaperScale = Math.Clamp((float)(_spinExpandTaper?.Value ?? 1.0), 0.25f, 2.5f),
                GraftTuckMeters = 0.006f,
                CopyTargetBoneWeights = true
            };

            var beforeSnap = CaptureMeshEditHistorySnapshot($"Apply {kind}");
            GetActiveExpansionOpsList().Add(op);
            _meshEditHistory.PushBeforeMutation(beforeSnap, kind switch
            {
                MeshExpansionOpKind.ExtrudeBoundaryLoop => "Extrude Rim",
                MeshExpansionOpKind.GraftLoopToHeroBody => "Graft to Body",
                MeshExpansionOpKind.FillBoundaryHole => "Fill Hole",
                MeshExpansionOpKind.FlipNormals => "Flip Normals",
                _ => "Mesh Expansion"
            });
            UpdateImportedSculptStatusLabel();
            RefreshImportedSculptPreviewFromCurrentSettings();
            SetBottomStatus($"Applied {kind} on '{targetSurfaceKey}' (Ctrl+Z to undo, Ctrl+Y to redo).", StatusTone.Success);
        }

        private void OnUndoMeshExpansionOpPressed()
        {
            var ops = GetActiveExpansionOpsList();
            if (ops.Count == 0) return;
            var beforeSnap = CaptureMeshEditHistorySnapshot("Remove Expansion Op");
            ops.RemoveAt(ops.Count - 1);
            _meshEditHistory.PushBeforeMutation(beforeSnap, "Remove Expansion Op");
            UpdateImportedSculptStatusLabel();
            RefreshImportedSculptPreviewFromCurrentSettings();
            SetBottomStatus($"Removed last expansion op ({ops.Count} remaining).", StatusTone.Info);
        }

        private void OnClearMeshExpansionOpsPressed()
        {
            var ops = GetActiveExpansionOpsList();
            if (ops.Count == 0) return;
            var beforeSnap = CaptureMeshEditHistorySnapshot("Clear Expansion Ops");
            ops.Clear();
            _meshEditHistory.PushBeforeMutation(beforeSnap, "Clear Expansion Ops");
            UpdateImportedSculptStatusLabel();
            RefreshImportedSculptPreviewFromCurrentSettings();
            SetBottomStatus("Cleared mesh expansion operations (Ctrl+Z to undo).", StatusTone.Info);
        }

        private void RebuildImportedSculptCaches()
        {
            _impSculptCaches.Clear();

            if (_isEditingVanillaTarget)
            {
                RebuildVanillaSculptCaches();
                return;
            }

            if (_previewModelInstance == null || !GodotObject.IsInstanceValid(_previewModelInstance)) return;

            var alignedXf = BuildCurrentAlignedTransform();
            var worldRootXf = (_previewWorldRoot != null && GodotObject.IsInstanceValid(_previewWorldRoot))
                ? _previewWorldRoot.GlobalTransform
                : Transform3D.Identity;

            var activeFilter = GetActiveImportedSubmeshFilter();
            var srcMeshes = CustomModelAutoRigger.CollectMeshes(_previewModelInstance);
            foreach (var srcMi in srcMeshes)
            {
                if (srcMi?.Mesh == null) continue;
                string mName = srcMi.Name.ToString();
                if (activeFilter != null && activeFilter.Count > 0 && !activeFilter.Contains(mName)) continue;
                if (!string.IsNullOrEmpty(_activeImpSculptTargetMesh) &&
                    !string.Equals(mName, _activeImpSculptTargetMesh, StringComparison.OrdinalIgnoreCase))
                    continue;

                Transform3D localToHero = CustomModelAutoRigger.ComputeImportedMeshToHeroTransform(srcMi, _previewModelInstance, alignedXf);
                Transform3D localToWorld = worldRootXf * localToHero;
                Transform3D worldToLocal = localToWorld.AffineInverse();
                Basis normToWorld = MathF.Abs(localToWorld.Basis.Determinant()) > 1e-8f
                    ? localToWorld.Basis.Inverse().Transposed()
                    : localToWorld.Basis;

                for (int s = 0; s < srcMi.Mesh.GetSurfaceCount(); s++)
                {
                    var arrays = srcMi.Mesh.SurfaceGetArrays(s);
                    if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.Vertex) continue;
                    var verts = CustomModelAutoRigger.GetVector3Array(arrays[(int)Mesh.ArrayType.Vertex]);
                    if (verts == null || verts.Length == 0) continue;
                    var norms = arrays.Count > (int)Mesh.ArrayType.Normal ? CustomModelAutoRigger.GetVector3Array(arrays[(int)Mesh.ArrayType.Normal]) : null;
                    var idx = arrays.Count > (int)Mesh.ArrayType.Index ? CustomModelAutoRigger.GetInt32Array(arrays[(int)Mesh.ArrayType.Index]) : null;
                    if (idx == null || idx.Length < 3)
                    {
                        idx = new int[verts.Length - (verts.Length % 3)];
                        for (int i = 0; i < idx.Length; i++) idx[i] = i;
                    }

                    string surfKey = CustomModelAutoRigger.MakeSurfaceKeepKey(mName, s);
                    _importedSculptDeltas.TryGetValue(surfKey, out var existingMap);
                    var baseLocalVerts = new Vector3[verts.Length];
                    var wVerts = new Vector3[verts.Length];
                    var wNorms = new Vector3[verts.Length];
                    for (int v = 0; v < verts.Length; v++)
                    {
                        Vector3 d = (existingMap != null && existingMap.TryGetValue(v, out var exD)) ? exD : Vector3.Zero;
                        baseLocalVerts[v] = verts[v] - d;
                        wVerts[v] = localToWorld * verts[v];
                        Vector3 n = (norms != null && v < norms.Length) ? (normToWorld * norms[v]) : Vector3.Up;
                        wNorms[v] = n.LengthSquared() > 1e-8f ? n.Normalized() : Vector3.Up;
                    }

                    var adjSets = new HashSet<int>[verts.Length];
                    for (int t = 0; t + 2 < idx.Length; t += 3)
                    {
                        int a = idx[t], b = idx[t + 1], c = idx[t + 2];
                        if ((uint)a >= (uint)verts.Length || (uint)b >= (uint)verts.Length || (uint)c >= (uint)verts.Length) continue;
                        (adjSets[a] ??= new HashSet<int>()).Add(b); adjSets[a].Add(c);
                        (adjSets[b] ??= new HashSet<int>()).Add(a); adjSets[b].Add(c);
                        (adjSets[c] ??= new HashSet<int>()).Add(a); adjSets[c].Add(b);
                    }
                    var neighbors = new int[verts.Length][];
                    for (int v = 0; v < verts.Length; v++)
                        neighbors[v] = adjSets[v] != null ? adjSets[v].ToArray() : Array.Empty<int>();

                    // Weld coincident UV-seam / hard-edge duplicate vertices (0.5mm grid) so Inflate & Face Edit never tear seams into spikes!
                    var weldBuckets = new Dictionary<(int, int, int), List<int>>(verts.Length);
                    for (int v = 0; v < wVerts.Length; v++)
                    {
                        var p = wVerts[v];
                        var key = (Mathf.RoundToInt(p.X * 2000f), Mathf.RoundToInt(p.Y * 2000f), Mathf.RoundToInt(p.Z * 2000f));
                        if (!weldBuckets.TryGetValue(key, out var list))
                        {
                            list = new List<int>(2);
                            weldBuckets[key] = list;
                        }
                        list.Add(v);
                    }
                    var weldedNorms = new Vector3[wVerts.Length];
                    var weldSiblings = new int[wVerts.Length][];
                    foreach (var group in weldBuckets.Values)
                    {
                        if (group.Count == 1)
                        {
                            int vi = group[0];
                            weldedNorms[vi] = wNorms[vi];
                            weldSiblings[vi] = Array.Empty<int>();
                        }
                        else
                        {
                            Vector3 avgN = Vector3.Zero;
                            for (int i = 0; i < group.Count; i++) avgN += wNorms[group[i]];
                            avgN = avgN.LengthSquared() > 1e-8f ? avgN.Normalized() : wNorms[group[0]];
                            int[] grpArr = group.ToArray();
                            for (int i = 0; i < group.Count; i++)
                            {
                                int vi = group[i];
                                weldedNorms[vi] = avgN;
                                weldSiblings[vi] = grpArr;
                            }
                        }
                    }

                    _impSculptCaches.Add(new ImpSculptSurfaceCache
                    {
                        SourceMi = srcMi,
                        DisplayMi = srcMi,
                        SurfaceIndex = s,
                        SurfaceKey = surfKey,
                        LocalToWorld = localToWorld,
                        WorldToLocal = worldToLocal,
                        BaseLocalVerts = baseLocalVerts,
                        CurrentWorldVerts = wVerts,
                        CurrentWorldNorms = wNorms,
                        WeldedWorldNorms = weldedNorms,
                        WeldSiblings = weldSiblings,
                        Indices = idx,
                        Neighbors = neighbors
                    });
                }
            }
        }

        private void RebuildVanillaSculptCaches()
        {
            if (_previewHeroClone == null || !GodotObject.IsInstanceValid(_previewHeroClone)) return;

            var heroMeshes = _previewGhostMeshes.Count > 0
                ? _previewGhostMeshes.Where(m => m != null && GodotObject.IsInstanceValid(m)).ToList()
                : CustomModelAutoRigger.CollectMeshes(_previewHeroClone);

            foreach (var srcMi in heroMeshes)
            {
                if (srcMi?.Mesh == null || !srcMi.Visible) continue;
                string mName = srcMi.Name.ToString();
                Transform3D localToWorld = srcMi.GlobalTransform;
                Transform3D worldToLocal = MathF.Abs(localToWorld.Basis.Determinant()) > 1e-8f
                    ? localToWorld.AffineInverse()
                    : Transform3D.Identity;
                Basis normToWorld = MathF.Abs(localToWorld.Basis.Determinant()) > 1e-8f
                    ? localToWorld.Basis.Inverse().Transposed()
                    : localToWorld.Basis;

                for (int s = 0; s < srcMi.Mesh.GetSurfaceCount(); s++)
                {
                    // Skip hidden surfaces on multi-surface vanilla meshes (e.g. Mina)
                    if (_hiddenSurfaceMaterial != null && ReferenceEquals(srcMi.GetSurfaceOverrideMaterial(s), _hiddenSurfaceMaterial))
                        continue;

                    string surfKey = CustomModelAutoRigger.MakeOriginalSurfaceDeformKey(srcMi, s);
                    string keepKey = CustomModelAutoRigger.MakeSurfaceKeepKey(mName, s);
                    if (!string.IsNullOrEmpty(_activeImpSculptTargetMesh))
                    {
                        bool match = string.Equals(surfKey, _activeImpSculptTargetMesh, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(keepKey, _activeImpSculptTargetMesh, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(mName, _activeImpSculptTargetMesh, StringComparison.OrdinalIgnoreCase);
                        if (!match) continue;
                    }

                    var arrays = srcMi.Mesh.SurfaceGetArrays(s);
                    if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.Vertex) continue;
                    var verts = CustomModelAutoRigger.GetVector3Array(arrays[(int)Mesh.ArrayType.Vertex]);
                    if (verts == null || verts.Length == 0) continue;
                    var norms = arrays.Count > (int)Mesh.ArrayType.Normal ? CustomModelAutoRigger.GetVector3Array(arrays[(int)Mesh.ArrayType.Normal]) : null;
                    var idx = arrays.Count > (int)Mesh.ArrayType.Index ? CustomModelAutoRigger.GetInt32Array(arrays[(int)Mesh.ArrayType.Index]) : null;
                    if (idx == null || idx.Length < 3)
                    {
                        idx = new int[verts.Length - (verts.Length % 3)];
                        for (int i = 0; i < idx.Length; i++) idx[i] = i;
                    }

                    _deformSculptDeltas.TryGetValue(surfKey, out var existingMap);
                    Transform3D miToHero = CustomModelAutoRigger.ComputeTransformRelativeToRoot(srcMi, _previewHeroClone);
                    Transform3D heroToMi = MathF.Abs(miToHero.Basis.Determinant()) > 1e-8f ? miToHero.AffineInverse() : Transform3D.Identity;

                    var baseLocalVerts = new Vector3[verts.Length];
                    var wVerts = new Vector3[verts.Length];
                    var wNorms = new Vector3[verts.Length];
                    for (int v = 0; v < verts.Length; v++)
                    {
                        Vector3 dHero = (existingMap != null && existingMap.TryGetValue(v, out var exD)) ? exD : Vector3.Zero;
                        Vector3 dLocal = heroToMi.Basis * dHero;
                        baseLocalVerts[v] = verts[v] - dLocal;
                        wVerts[v] = localToWorld * verts[v];
                        Vector3 n = (norms != null && v < norms.Length) ? (normToWorld * norms[v]) : Vector3.Up;
                        wNorms[v] = n.LengthSquared() > 1e-8f ? n.Normalized() : Vector3.Up;
                    }

                    var adjSets = new HashSet<int>[verts.Length];
                    for (int t = 0; t + 2 < idx.Length; t += 3)
                    {
                        int a = idx[t], b = idx[t + 1], c = idx[t + 2];
                        if ((uint)a >= (uint)verts.Length || (uint)b >= (uint)verts.Length || (uint)c >= (uint)verts.Length) continue;
                        (adjSets[a] ??= new HashSet<int>()).Add(b); adjSets[a].Add(c);
                        (adjSets[b] ??= new HashSet<int>()).Add(a); adjSets[b].Add(c);
                        (adjSets[c] ??= new HashSet<int>()).Add(a); adjSets[c].Add(b);
                    }
                    var neighbors = new int[verts.Length][];
                    for (int v = 0; v < verts.Length; v++)
                        neighbors[v] = adjSets[v] != null ? adjSets[v].ToArray() : Array.Empty<int>();

                    var weldBuckets = new Dictionary<(int, int, int), List<int>>(verts.Length);
                    for (int v = 0; v < wVerts.Length; v++)
                    {
                        var p = wVerts[v];
                        var key = (Mathf.RoundToInt(p.X * 2000f), Mathf.RoundToInt(p.Y * 2000f), Mathf.RoundToInt(p.Z * 2000f));
                        if (!weldBuckets.TryGetValue(key, out var list)) { list = new List<int>(2); weldBuckets[key] = list; }
                        list.Add(v);
                    }
                    var weldedNorms = new Vector3[wVerts.Length];
                    var weldSiblings = new int[wVerts.Length][];
                    foreach (var group in weldBuckets.Values)
                    {
                        if (group.Count == 1)
                        {
                            int vi = group[0];
                            weldedNorms[vi] = wNorms[vi];
                            weldSiblings[vi] = Array.Empty<int>();
                        }
                        else
                        {
                            Vector3 avgN = Vector3.Zero;
                            for (int i = 0; i < group.Count; i++) avgN += wNorms[group[i]];
                            avgN = avgN.LengthSquared() > 1e-8f ? avgN.Normalized() : wNorms[group[0]];
                            int[] grpArr = group.ToArray();
                            for (int i = 0; i < group.Count; i++)
                            {
                                int vi = group[i];
                                weldedNorms[vi] = avgN;
                                weldSiblings[vi] = grpArr;
                            }
                        }
                    }

                    _impSculptCaches.Add(new ImpSculptSurfaceCache
                    {
                        SourceMi = srcMi,
                        DisplayMi = srcMi,
                        SurfaceIndex = s,
                        SurfaceKey = surfKey,
                        LocalToWorld = localToWorld,
                        WorldToLocal = worldToLocal,
                        BaseLocalVerts = baseLocalVerts,
                        CurrentWorldVerts = wVerts,
                        CurrentWorldNorms = wNorms,
                        WeldedWorldNorms = weldedNorms,
                        WeldSiblings = weldSiblings,
                        Indices = idx,
                        Neighbors = neighbors
                    });
                }
            }
        }

        private bool RaycastImportedSculpt(Vector2 mousePos, out ImpSculptSurfaceCache hitCache, out Vector3 hitWorld, out Vector3 hitNorm)
        {
            return RaycastImportedSculptTriangle(mousePos, out hitCache, out _, out hitWorld, out hitNorm);
        }

        private bool HandleImportedSculptInput(InputEvent @event)
        {
            if (!IsImportedSculptActive() || _previewCamera == null) return false;
            if (IsFaceEditActive()) return HandleFaceEditInput(@event);

            if (@event is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
            {
                if (mb.Pressed)
                {
                    if (_impSculptCaches.Count == 0) RebuildImportedSculptCaches();
                    if (RaycastImportedSculpt(mb.Position, out _, out var hitPt, out var hitNorm))
                    {
                        _isOrbiting = false;
                        _isPanning = false;
                        _isImpSculptBrushing = true;
                        _impSculptStrokeMutated = false;
                        _pendingMeshEditSnapshot = CaptureMeshEditHistorySnapshot($"{_activeImpSculptMode} Stroke");

                        if (_activeImpSculptMode == ImportedSculptBrushMode.Grab)
                            BeginImportedGrabStroke(hitPt);
                        else
                            ApplyImportedSculptDab(hitPt, hitNorm, _activeImpSculptMode);

                        UpdateBrushRingVisual(hitPt, hitNorm, (float)(_sliderImpSculptRadius?.Value ?? 0.12), true);
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                }
                else if (_isImpSculptBrushing)
                {
                    _isImpSculptBrushing = false;
                    _impGrabVerts.Clear();
                    _impGrabInitialDeltas.Clear();
                    if (_impSculptStrokeMutated && _pendingMeshEditSnapshot != null)
                    {
                        _meshEditHistory.PushBeforeMutation(_pendingMeshEditSnapshot, $"{_activeImpSculptMode} Stroke");
                    }
                    _pendingMeshEditSnapshot = null;
                    _impSculptStrokeMutated = false;
                    UpdateImportedSculptStatusLabel();
                    GetViewport().SetInputAsHandled();
                    return true;
                }
            }
            else if (@event is InputEventMouseMotion mm)
            {
                if (_isOrbiting || _isPanning) return false;
                float radius = (float)(_sliderImpSculptRadius?.Value ?? 0.12);

                if (_isImpSculptBrushing)
                {
                    if (_activeImpSculptMode == ImportedSculptBrushMode.Grab)
                        UpdateImportedGrabStroke(mm.Position);
                    else if (RaycastImportedSculpt(mm.Position, out _, out var hitPt, out var hitNorm))
                    {
                        ApplyImportedSculptDab(hitPt, hitNorm, _activeImpSculptMode);
                        UpdateBrushRingVisual(hitPt, hitNorm, radius, true);
                    }
                    GetViewport().SetInputAsHandled();
                    return true;
                }
                else if (RaycastImportedSculpt(mm.Position, out _, out var hoverPt, out var hoverNorm))
                {
                    UpdateBrushRingVisual(hoverPt, hoverNorm, radius, true);
                }
                else
                {
                    UpdateBrushRingVisual(Vector3.Zero, Vector3.Up, 0.05f, false);
                }
            }
            return false;
        }

        private void BeginImportedGrabStroke(Vector3 hitWorld)
        {
            _impGrabStartWorld = hitWorld;
            _impGrabPlaneNormal = (-_previewCamera.GlobalTransform.Basis.Z).Normalized();
            _impGrabVerts.Clear();
            _impGrabInitialDeltas.Clear();

            float radius = (float)(_sliderImpSculptRadius?.Value ?? 0.12);
            float strength = (float)(_sliderImpSculptStrength?.Value ?? 0.55);
            bool mirrorX = _btnImpSculptMirror?.ButtonPressed ?? true;
            float rSq = radius * radius;

            Transform3D heroGlobal = (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                ? _previewHeroClone.GlobalTransform
                : Transform3D.Identity;
            Transform3D heroInv = heroGlobal.AffineInverse();
            Vector3 hitHero = heroInv * hitWorld;
            Vector3 mirWorld = heroGlobal * new Vector3(-hitHero.X, hitHero.Y, hitHero.Z);

            var activeDeltas = GetActiveSculptDeltaDict();
            foreach (var c in _impSculptCaches)
            {
                activeDeltas.TryGetValue(c.SurfaceKey, out var existingMap);
                for (int v = 0; v < c.CurrentWorldVerts.Length; v++)
                {
                    Vector3 wp = c.CurrentWorldVerts[v];
                    float d1Sq = wp.DistanceSquaredTo(hitWorld);
                    float d2Sq = mirrorX ? wp.DistanceSquaredTo(mirWorld) : float.MaxValue;
                    bool isMir = mirrorX && d2Sq < d1Sq;
                    float bestSq = isMir ? d2Sq : d1Sq;
                    if (bestSq >= rSq) continue;

                    float t = 1f - MathF.Sqrt(bestSq) / radius;
                    float w = t * t * (3f - 2f * t) * Math.Clamp(strength * 1.4f, 0.1f, 1.0f);
                    _impGrabVerts.Add((c, v, w, isMir));
                    Vector3 initDelta = (existingMap != null && existingMap.TryGetValue(v, out var d)) ? d : Vector3.Zero;
                    _impGrabInitialDeltas[(c, v)] = initDelta;
                }
            }
        }

        private void UpdateImportedGrabStroke(Vector2 mousePos)
        {
            if (_impGrabVerts.Count == 0 || _previewCamera == null) return;
            Vector3 rayOrig = _previewCamera.ProjectRayOrigin(mousePos);
            Vector3 rayDir = _previewCamera.ProjectRayNormal(mousePos);
            float denom = rayDir.Dot(_impGrabPlaneNormal);
            if (MathF.Abs(denom) < 1e-5f) return;
            float tHit = (_impGrabStartWorld - rayOrig).Dot(_impGrabPlaneNormal) / denom;
            if (tHit < 0f) return;

            Vector3 curWorld = rayOrig + rayDir * tHit;
            Vector3 deltaWorld = curWorld - _impGrabStartWorld;

            Transform3D heroGlobal = (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                ? _previewHeroClone.GlobalTransform
                : Transform3D.Identity;
            Transform3D heroInv = heroGlobal.AffineInverse();
            Vector3 deltaHero = heroInv.Basis * deltaWorld;
            Vector3 mirDeltaWorld = heroGlobal.Basis * new Vector3(-deltaHero.X, deltaHero.Y, deltaHero.Z);

            var dirtyCaches = new HashSet<ImpSculptSurfaceCache>();
            var activeDeltas = GetActiveSculptDeltaDict();
            foreach (var (c, v, w, isMir) in _impGrabVerts)
            {
                if (!activeDeltas.TryGetValue(c.SurfaceKey, out var map))
                {
                    map = new Dictionary<int, Vector3>();
                    activeDeltas[c.SurfaceKey] = map;
                }
                Vector3 wShift = (isMir ? mirDeltaWorld : deltaWorld) * w;
                Vector3 localShift = c.WorldToLocal.Basis * wShift;
                if (localShift.LengthSquared() > 1e-10f) _impSculptStrokeMutated = true;
                Vector3 initD = _impGrabInitialDeltas[(c, v)];
                map[v] = initD + localShift;
                dirtyCaches.Add(c);
            }

            if (dirtyCaches.Count > 0)
            {
                ApplyLiveImportedSculptPreview(dirtyCaches);
                UpdateBrushRingVisual(curWorld, _impGrabPlaneNormal, (float)(_sliderImpSculptRadius?.Value ?? 0.12), true);
            }
        }

        private void ApplyImportedSculptDab(Vector3 hitWorld, Vector3 hitNorm, ImportedSculptBrushMode mode)
        {
            float radius = (float)(_sliderImpSculptRadius?.Value ?? 0.12);
            float strength = (float)(_sliderImpSculptStrength?.Value ?? 0.55);
            bool mirrorX = _btnImpSculptMirror?.ButtonPressed ?? true;
            float rSq = radius * radius;
            float stepMeters = MathF.Max(0.002f, radius * 0.12f) * strength;

            Transform3D heroGlobal = (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                ? _previewHeroClone.GlobalTransform
                : Transform3D.Identity;
            Transform3D heroInv = heroGlobal.AffineInverse();
            Vector3 hitHero = heroInv * hitWorld;
            Vector3 mirWorld = heroGlobal * new Vector3(-hitHero.X, hitHero.Y, hitHero.Z);

            var dirtyCaches = new HashSet<ImpSculptSurfaceCache>();
            var activeDeltas = GetActiveSculptDeltaDict();
            foreach (var c in _impSculptCaches)
            {
                Dictionary<int, Vector3> map = null;
                bool touched = false;
                for (int v = 0; v < c.CurrentWorldVerts.Length; v++)
                {
                    Vector3 wp = c.CurrentWorldVerts[v];
                    float d1Sq = wp.DistanceSquaredTo(hitWorld);
                    float d2Sq = mirrorX ? wp.DistanceSquaredTo(mirWorld) : float.MaxValue;
                    float bestSq = MathF.Min(d1Sq, d2Sq);
                    if (bestSq >= rSq) continue;

                    float t = 1f - MathF.Sqrt(bestSq) / radius;
                    float falloff = t * t * (3f - 2f * t);

                    if (map == null && !activeDeltas.TryGetValue(c.SurfaceKey, out map))
                    {
                        map = new Dictionary<int, Vector3>();
                        activeDeltas[c.SurfaceKey] = map;
                    }
                    Vector3 curDelta = map.TryGetValue(v, out var ex) ? ex : Vector3.Zero;

                    if (mode == ImportedSculptBrushMode.Erase)
                    {
                        if (curDelta.LengthSquared() < 1e-10f) continue;
                        Vector3 next = curDelta * Math.Clamp(1f - falloff * strength * 0.5f, 0f, 1f);
                        if (next.LengthSquared() < 1e-9f) map.Remove(v);
                        else map[v] = next;
                        touched = true;
                    }
                    else if (mode == ImportedSculptBrushMode.Smooth)
                    {
                        var nbs = c.Neighbors[v];
                        if (nbs.Length == 0) continue;
                        Vector3 avgWorld = Vector3.Zero;
                        for (int ni = 0; ni < nbs.Length; ni++) avgWorld += c.CurrentWorldVerts[nbs[ni]];
                        avgWorld /= nbs.Length;
                        Vector3 shiftLocal = c.WorldToLocal.Basis * ((avgWorld - wp) * (falloff * strength * 0.35f));
                        map[v] = curDelta + shiftLocal;
                        touched = true;
                    }
                    else
                    {
                        float sign = mode == ImportedSculptBrushMode.Shrink ? -1f : 1f;
                        Vector3 wn = (c.WeldedWorldNorms != null && v < c.WeldedWorldNorms.Length)
                            ? c.WeldedWorldNorms[v]
                            : c.CurrentWorldNorms[v];
                        Vector3 shiftWorld = wn * (sign * stepMeters * falloff);
                        map[v] = curDelta + (c.WorldToLocal.Basis * shiftWorld);
                        touched = true;
                    }
                }
                if (touched)
                {
                    _impSculptStrokeMutated = true;
                    dirtyCaches.Add(c);
                }
            }

            if (dirtyCaches.Count > 0)
            {
                ApplyLiveImportedSculptPreview(dirtyCaches);
            }
        }

        private void ApplyLiveImportedSculptPreview(HashSet<ImpSculptSurfaceCache> dirtyCaches)
        {
            var heroInv = (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                ? _previewHeroClone.GlobalTransform.AffineInverse()
                : Transform3D.Identity;

            var activeDeltas = GetActiveSculptDeltaDict();
            foreach (var c in dirtyCaches)
            {
                if (c.DisplayMi == null || !GodotObject.IsInstanceValid(c.DisplayMi) || c.DisplayMi.Mesh == null) continue;
                activeDeltas.TryGetValue(c.SurfaceKey, out var map);

                for (int v = 0; v < c.BaseLocalVerts.Length; v++)
                {
                    Vector3 d = (map != null && map.TryGetValue(v, out var dl)) ? dl : Vector3.Zero;
                    c.CurrentWorldVerts[v] = c.LocalToWorld * (c.BaseLocalVerts[v] + d);
                }

                int targetSurf = c.DisplayMi == c.SourceMi ? c.SurfaceIndex : 0;
                if (targetSurf < c.DisplayMi.Mesh.GetSurfaceCount())
                {
                    var arrays = c.DisplayMi.Mesh.SurfaceGetArrays(targetSurf);
                    var curVerts = arrays != null && arrays.Count > (int)Mesh.ArrayType.Vertex
                        ? CustomModelAutoRigger.GetVector3Array(arrays[(int)Mesh.ArrayType.Vertex])
                        : null;
                    if (curVerts != null && curVerts.Length == c.BaseLocalVerts.Length)
                    {
                        var dispInv = c.DisplayMi.IsInsideTree() ? c.DisplayMi.GlobalTransform.AffineInverse() : heroInv;
                        var nextVerts = new Vector3[curVerts.Length];
                        for (int v = 0; v < curVerts.Length; v++)
                            nextVerts[v] = dispInv * c.CurrentWorldVerts[v];
                        arrays[(int)Mesh.ArrayType.Vertex] = nextVerts;

                        // CRITICAL (Vanilla Hero Undo): Preserve the pristine pre-deform Mesh before overwriting DisplayMi.Mesh
                        // so RecomputeHeroDeformations() can ALWAYS restore back to 0 deltas on Undo!
                        if (_isEditingVanillaTarget && !c.DisplayMi.HasMeta("OriginalPreDeformMesh"))
                        {
                            c.DisplayMi.SetMeta("OriginalPreDeformMesh", c.DisplayMi.Mesh);
                        }

                        var liveMesh = new ArrayMesh();
                        int origSurfCount = c.DisplayMi.Mesh.GetSurfaceCount();
                        for (int s = 0; s < origSurfCount; s++)
                        {
                            var sArr = s == targetSurf ? arrays : c.DisplayMi.Mesh.SurfaceGetArrays(s);
                            var sMat = c.DisplayMi.Mesh.SurfaceGetMaterial(s);
                            Mesh.ArrayFormat sFmt = CustomModelAutoRigger.SanitizeSurfaceArraysForRebuild(sArr);
                            liveMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, sArr, null, null, sFmt);
                            if (sMat != null && liveMesh.GetSurfaceCount() > 0)
                                liveMesh.SurfaceSetMaterial(liveMesh.GetSurfaceCount() - 1, sMat);
                        }
                        if (liveMesh.GetSurfaceCount() == origSurfCount)
                            c.DisplayMi.Mesh = liveMesh;
                    }
                }
            }
        }
    }
}
