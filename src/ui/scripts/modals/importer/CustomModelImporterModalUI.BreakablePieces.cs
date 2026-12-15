using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Gizmo3DPlugin;
using DeadlockPlayground.Importer;
using DeadlockPlayground.Theming;

namespace DeadlockPlayground.UI
{
    public partial class CustomModelImporterModalUI
    {
        // =====================================================================
        // Breakable Pieces & Interactive Fracture Editor (Tab 4: Meshes)
        // =====================================================================

        private enum BreakableInteractiveTool
        {
            None = 0,
            MoveSeeds = 1,
            AssignIslands = 2
        }

        private enum BreakablePreviewShading
        {
            Textured = 0,
            ColorCoded = 1,
            SoloSelected = 2
        }

        private BreakableShatterConfig _breakableShatterConfig;
        private readonly Stack<BreakableShatterConfig> _breakableUndoStack = new();
        private readonly List<string> _activePropBreakPiecePaths = new();
        private readonly Dictionary<int, List<BreakableShatterEngine.InputSubmesh>> _cachedCustomPieceSubmeshes = new();

        // Cached preview computation results for instant Exploded View / Shading updates
        private List<BreakableShatterEngine.InputSubmesh> _cachedBreakInputSubmeshes = new();
        private Dictionary<string, int[]> _cachedBreakIslandMaps = new(StringComparer.OrdinalIgnoreCase);
        private List<BreakableShatterEngine.ShatteredPieceResult> _lastShatterResults = new();
        private Vector3 _lastBreakBoundsCenter = Vector3.Zero;
        private Vector3 _lastBreakBoundsSize = Vector3.One;

        // UI Controls
        private Control _boxBreakablePiecesSection;
        private Label _lblBreakPiecesSubtitle;
        private CheckBox _chkPreviewBreakables;
        private HSlider _sliderBreakExplode;
        private Label _lblBreakExplodePct;
        private OptionButton _optBreakShading;
        private OptionButton _optBreakPattern;
        private HSlider _sliderBreakJitter;
        private Label _lblBreakJitterVal;
        private Button _btnBreakRandomSeed;
        private CheckBox _chkBreakCleanCuts;
        private CheckBox _chkBreakCapFaces;
        private Button _btnBreakMoveSeedsTool;
        private Button _btnBreakIslandTool;
        private Label _lblBreakToolHint;
        private OptionButton _optBreakPieceTarget;
        private CheckBox _chkBreakHidePiece;
        private Button _btnBreakLoadPieceGlb;
        private Button _btnBreakClearPiece;
        private Button _btnBreakUndo;
        private Button _btnBreakResetAll;
        private Label _lblBreakStatsSummary;
        private FileDialog _dlgBreakPieceGlb;

        // 3D Preview Nodes inside _previewWorldRoot (Strictly Layer 1, never Layer 21)
        private Node3D _breakablePreviewRoot;
        private Node3D _breakableSeedsRoot;
        private readonly List<MeshInstance3D> _breakableShardNodes = new();
        private readonly List<MeshInstance3D> _breakableSeedNodes = new();
        private readonly List<StandardMaterial3D> _breakableColorMats = new();
        private Gizmo3D _breakableSeedGizmo;
        private Node3D _breakableSeedGizmoTarget;

        private bool _isBreakablePreviewActive = false;
        private bool _isSyncingBreakableUi = false;
        private bool _isDraggingBreakSeedGizmo = false;
        private int _selectedBreakPieceIdx = 0;
        private float _breakExplodeAmount = 0.35f;
        private BreakablePreviewShading _breakShadingMode = BreakablePreviewShading.ColorCoded;
        private BreakableInteractiveTool _breakActiveTool = BreakableInteractiveTool.None;
        private ulong _lastBreakSeedDragRebuildMsec = 0;

        private void BuildBreakablePiecesSection(VBoxContainer parentVBox)
        {
            var (card, body) = CreateInspectorCard(
                "Breakable Pieces & Fracture Editor",
                "Preview all shatter chunks at once, clean up sharp edges, move 3D fracture seeds, or lock whole parts.",
                collapsible: true,
                startExpanded: true);
            _boxBreakablePiecesSection = card;
            if (card is CollapsibleCard cc)
                _lblBreakPiecesSubtitle = cc.SubtitleLabel;
            parentVBox.AddChild(card);

            // 1. Live 3D Preview Toggle + Shading Mode
            var topPreviewRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            topPreviewRow.AddThemeConstantOverride("separation", 8);

            _chkPreviewBreakables = new CheckBox
            {
                Text = "Preview Breakable Pieces in 3D",
                ButtonPressed = false,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TooltipText = "Temporarily view all generated breakable pieces at once in the 3D viewport (Exploded View & Color-Coded shards)"
            };
            ImporterStyle.ApplyFontSize(_chkPreviewBreakables, ImporterStyle.FontBody);
            _chkPreviewBreakables.Toggled += OnPreviewBreakablesToggled;
            topPreviewRow.AddChild(_chkPreviewBreakables);

            _optBreakShading = new OptionButton
            {
                CustomMinimumSize = new Vector2(152, 30),
                TooltipText = "Choose how breakable pieces are shaded during 3D fracture preview"
            };
            ConfigureOptionButton(_optBreakShading, 140);
            _optBreakShading.AddItem("Color-Coded", (int)BreakablePreviewShading.ColorCoded);
            _optBreakShading.AddItem("Textured", (int)BreakablePreviewShading.Textured);
            _optBreakShading.AddItem("Solo Piece", (int)BreakablePreviewShading.SoloSelected);
            _optBreakShading.Select(0);
            _optBreakShading.ItemSelected += (idx) =>
            {
                if (_isSyncingBreakableUi) return;
                _breakShadingMode = (BreakablePreviewShading)_optBreakShading.GetItemId((int)idx);
                if (_isBreakablePreviewActive)
                    ApplyBreakableShardTransformsAndShading();
            };
            topPreviewRow.AddChild(_optBreakShading);
            body.AddChild(topPreviewRow);

            // 2. Exploded View Slider (0% -> 100%)
            var explodeRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            explodeRow.AddThemeConstantOverride("separation", 8);
            var lblExplode = new Label
            {
                Text = "Exploded View",
                CustomMinimumSize = new Vector2(104, 0)
            };
            ImporterStyle.ApplyHintStyle(lblExplode, wrap: false);
            explodeRow.AddChild(lblExplode);

            _sliderBreakExplode = new HSlider
            {
                MinValue = 0.0,
                MaxValue = 1.0,
                Step = 0.01,
                Value = _breakExplodeAmount,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                TooltipText = "Spread pieces outward from the prop center to inspect cut edges and interior caps"
            };
            _sliderBreakExplode.ValueChanged += (val) =>
            {
                _breakExplodeAmount = (float)val;
                if (_lblBreakExplodePct != null)
                    _lblBreakExplodePct.Text = $"{Mathf.RoundToInt(_breakExplodeAmount * 100f)}%";
                if (_isBreakablePreviewActive)
                    ApplyBreakableShardTransformsAndShading();
            };
            explodeRow.AddChild(_sliderBreakExplode);

            _lblBreakExplodePct = new Label
            {
                Text = "35%",
                HorizontalAlignment = HorizontalAlignment.Right,
                CustomMinimumSize = new Vector2(40, 0)
            };
            ImporterStyle.ApplyHintStyle(_lblBreakExplodePct, wrap: false);
            explodeRow.AddChild(_lblBreakExplodePct);
            body.AddChild(explodeRow);

            body.AddChild(new HSeparator());

            // 3. Fracture Pattern, Jitter, Seed, Clean Plane Cuts & Cap Cut Faces
            var patternRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            patternRow.AddThemeConstantOverride("separation", 8);
            var lblPat = new Label
            {
                Text = "Fracture Pattern",
                CustomMinimumSize = new Vector2(104, 0)
            };
            ImporterStyle.ApplyHintStyle(lblPat, wrap: false);
            patternRow.AddChild(lblPat);

            _optBreakPattern = new OptionButton
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(130, 30),
                TooltipText = "Automatic spatial fracture distribution across all breakable piece slots"
            };
            ConfigureOptionButton(_optBreakPattern, 120);
            _optBreakPattern.AddItem("Voronoi Shatter", (int)BreakableShatterPattern.Voronoi);
            _optBreakPattern.AddItem("Clean 3D Grid", (int)BreakableShatterPattern.CleanGrid);
            _optBreakPattern.AddItem("Horizontal Slices", (int)BreakableShatterPattern.HorizontalSlices);
            _optBreakPattern.AddItem("Vertical Slices", (int)BreakableShatterPattern.VerticalSlices);
            _optBreakPattern.Select(0);
            _optBreakPattern.ItemSelected += (idx) =>
            {
                if (_isSyncingBreakableUi) return;
                PushBreakableUndoSnapshot();
                var cfg = EnsureBreakableConfig();
                cfg.Pattern = (BreakableShatterPattern)_optBreakPattern.GetItemId((int)idx);
                cfg.CustomSeedPositions.Clear();
                SyncBreakableControlsFromConfig();
                RebuildBreakableShatterPreview(enablePreviewIfOff: true);
            };
            patternRow.AddChild(_optBreakPattern);

            _btnBreakRandomSeed = new Button
            {
                Text = "Re-Seed",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(78, 30),
                TooltipText = "Randomize Voronoi fracture seed positions"
            };
            ImporterStyle.ApplyFontSize(_btnBreakRandomSeed, ImporterStyle.FontHint);
            _btnBreakRandomSeed.Pressed += () =>
            {
                PushBreakableUndoSnapshot();
                var cfg = EnsureBreakableConfig();
                cfg.RandomSeed = (cfg.RandomSeed * 1664525 + 1013904223) & 0x7FFFFFFF;
                if (cfg.RandomSeed == 0) cfg.RandomSeed = 1337;
                cfg.CustomSeedPositions.Clear();
                RebuildBreakableShatterPreview(enablePreviewIfOff: true);
            };
            patternRow.AddChild(_btnBreakRandomSeed);
            body.AddChild(patternRow);

            var jitterRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            jitterRow.AddThemeConstantOverride("separation", 8);
            var lblJit = new Label
            {
                Text = "Cell Jitter",
                CustomMinimumSize = new Vector2(104, 0)
            };
            ImporterStyle.ApplyHintStyle(lblJit, wrap: false);
            jitterRow.AddChild(lblJit);

            _sliderBreakJitter = new HSlider
            {
                MinValue = 0.0,
                MaxValue = 1.0,
                Step = 0.05,
                Value = 0.35,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                TooltipText = "0.00 = uniform grid cuts; higher values create organic irregular Voronoi shards"
            };
            _sliderBreakJitter.ValueChanged += (val) =>
            {
                if (_lblBreakJitterVal != null)
                    _lblBreakJitterVal.Text = $"{val:F2}";
                if (_isSyncingBreakableUi) return;
                var cfg = EnsureBreakableConfig();
                cfg.Jitter = (float)val;
                cfg.CustomSeedPositions.Clear();
                RebuildBreakableShatterPreview(enablePreviewIfOff: true);
            };
            jitterRow.AddChild(_sliderBreakJitter);

            _lblBreakJitterVal = new Label
            {
                Text = "0.35",
                HorizontalAlignment = HorizontalAlignment.Right,
                CustomMinimumSize = new Vector2(40, 0)
            };
            ImporterStyle.ApplyHintStyle(_lblBreakJitterVal, wrap: false);
            jitterRow.AddChild(_lblBreakJitterVal);
            body.AddChild(jitterRow);

            var cutFlagsRow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            cutFlagsRow.AddThemeConstantOverride("h_separation", 14);
            cutFlagsRow.AddThemeConstantOverride("v_separation", 4);

            _chkBreakCleanCuts = new CheckBox
            {
                Text = "Clean Plane-Clipped Cuts (No Sharp Spikes)",
                ButtonPressed = true,
                TooltipText = "Clips large triangles cleanly across cell boundary planes with interpolated UVs & normals instead of leaving spiky diagonal mesh triangles"
            };
            ImporterStyle.ApplyFontSize(_chkBreakCleanCuts, ImporterStyle.FontHint);
            _chkBreakCleanCuts.Toggled += (on) =>
            {
                if (_isSyncingBreakableUi) return;
                PushBreakableUndoSnapshot();
                EnsureBreakableConfig().CleanPlaneClip = on;
                if (_chkBreakCapFaces != null) _chkBreakCapFaces.Disabled = !on;
                RebuildBreakableShatterPreview(enablePreviewIfOff: true);
            };
            cutFlagsRow.AddChild(_chkBreakCleanCuts);

            _chkBreakCapFaces = new CheckBox
            {
                Text = "Cap Interior Cut Faces",
                ButtonPressed = true,
                TooltipText = "Fills hollow planar cut cross-sections using the piece's primary material so broken chunks look solid"
            };
            ImporterStyle.ApplyFontSize(_chkBreakCapFaces, ImporterStyle.FontHint);
            _chkBreakCapFaces.Toggled += (on) =>
            {
                if (_isSyncingBreakableUi) return;
                PushBreakableUndoSnapshot();
                EnsureBreakableConfig().CapCutFaces = on;
                RebuildBreakableShatterPreview(enablePreviewIfOff: true);
            };
            cutFlagsRow.AddChild(_chkBreakCapFaces);
            body.AddChild(cutFlagsRow);

            body.AddChild(new HSeparator());

            // 4. Interactive 3D Viewport Editing Tools
            var toolsHeader = new Label { Text = "Interactive 3D Boundary & Part Tools" };
            ImporterStyle.ApplySectionTitleStyle(toolsHeader);
            body.AddChild(toolsHeader);

            var toolBtnRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            toolBtnRow.AddThemeConstantOverride("separation", 6);

            _btnBreakMoveSeedsTool = new Button
            {
                Text = "Move Seeds (3D Gizmo)",
                ToggleMode = true,
                ThemeTypeVariation = "ToolbarButton",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 32),
                TooltipText = "Show & drag 3D fracture seed points with a Move Gizmo to steer where cut planes slice the model"
            };
            SetButtonIcon(_btnBreakMoveSeedsTool, "res://assets/at-icons/move.svg", 15);
            ImporterStyle.ApplyFontSize(_btnBreakMoveSeedsTool, ImporterStyle.FontHint);
            _btnBreakMoveSeedsTool.Toggled += (on) =>
                SetBreakableInteractiveTool(on ? BreakableInteractiveTool.MoveSeeds : BreakableInteractiveTool.None);
            toolBtnRow.AddChild(_btnBreakMoveSeedsTool);

            _btnBreakIslandTool = new Button
            {
                Text = "Lock Part to Piece (Click)",
                ToggleMode = true,
                ThemeTypeVariation = "ToolbarButton",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 32),
                TooltipText = "Left-click any part of the 3D model (e.g. door, sign, bottle rack) to keep that whole mesh island intact on the selected piece. Right-click to unlock."
            };
            SetButtonIcon(_btnBreakIslandTool, "res://assets/at-icons/mesh_select.svg", 15);
            ImporterStyle.ApplyFontSize(_btnBreakIslandTool, ImporterStyle.FontHint);
            _btnBreakIslandTool.Toggled += (on) =>
                SetBreakableInteractiveTool(on ? BreakableInteractiveTool.AssignIslands : BreakableInteractiveTool.None);
            toolBtnRow.AddChild(_btnBreakIslandTool);
            body.AddChild(toolBtnRow);

            _lblBreakToolHint = new Label
            {
                Text = "Tip: Enable Preview Breakable Pieces to inspect all shards at once before exporting.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            ImporterStyle.ApplyHintStyle(_lblBreakToolHint, wrap: true);
            body.AddChild(_lblBreakToolHint);

            // 5. Target Piece Selector & Per-Piece Overrides
            var pieceSelRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            pieceSelRow.AddThemeConstantOverride("separation", 6);

            var btnPrevPiece = new Button
            {
                Text = "◀",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(30, 30),
                TooltipText = "Select previous breakable piece"
            };
            btnPrevPiece.Pressed += () => StepSelectedBreakPiece(-1);
            pieceSelRow.AddChild(btnPrevPiece);

            _optBreakPieceTarget = new OptionButton
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(160, 30),
                TooltipText = "Select an individual breakable piece slot to inspect, lock islands to, hide, or replace with a custom .glb/.fbx"
            };
            ConfigureOptionButton(_optBreakPieceTarget, 160);
            _optBreakPieceTarget.ItemSelected += (idx) =>
            {
                if (_isSyncingBreakableUi) return;
                SelectBreakablePieceIndex((int)idx, syncDropdown: false);
            };
            pieceSelRow.AddChild(_optBreakPieceTarget);

            var btnNextPiece = new Button
            {
                Text = "▶",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(30, 30),
                TooltipText = "Select next breakable piece"
            };
            btnNextPiece.Pressed += () => StepSelectedBreakPiece(1);
            pieceSelRow.AddChild(btnNextPiece);
            body.AddChild(pieceSelRow);

            var pieceActionsRow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            pieceActionsRow.AddThemeConstantOverride("h_separation", 6);
            pieceActionsRow.AddThemeConstantOverride("v_separation", 6);

            _chkBreakHidePiece = new CheckBox
            {
                Text = "Hide Piece",
                ThemeTypeVariation = "ToolbarButton",
                TooltipText = "Suppress/empty this breakable piece slot so it spawns no geometry"
            };
            ImporterStyle.ApplyFontSize(_chkBreakHidePiece, ImporterStyle.FontHint);
            _chkBreakHidePiece.Toggled += (hide) =>
            {
                if (_isSyncingBreakableUi) return;
                PushBreakableUndoSnapshot();
                var cfg = EnsureBreakableConfig();
                if (hide) cfg.HiddenPieceIndices.Add(_selectedBreakPieceIdx);
                else cfg.HiddenPieceIndices.Remove(_selectedBreakPieceIdx);
                RebuildBreakableShatterPreview(enablePreviewIfOff: true);
            };
            pieceActionsRow.AddChild(_chkBreakHidePiece);

            _btnBreakLoadPieceGlb = new Button
            {
                Text = "Custom Mesh (.glb)...",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(132, 28),
                TooltipText = "Override this breakable piece slot with an external .glb/.gltf/.fbx model"
            };
            ImporterStyle.ApplyFontSize(_btnBreakLoadPieceGlb, ImporterStyle.FontHint);
            _btnBreakLoadPieceGlb.Pressed += OnLoadCustomBreakPiecePressed;
            pieceActionsRow.AddChild(_btnBreakLoadPieceGlb);

            _btnBreakClearPiece = new Button
            {
                Text = "Clear Piece Edits",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(110, 28),
                TooltipText = "Clear custom mesh, custom seed position, hidden state, and locked islands on this piece"
            };
            ImporterStyle.ApplyFontSize(_btnBreakClearPiece, ImporterStyle.FontHint);
            _btnBreakClearPiece.Pressed += OnClearSelectedBreakPiecePressed;
            pieceActionsRow.AddChild(_btnBreakClearPiece);

            _btnBreakUndo = new Button
            {
                Text = "Undo",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(60, 28),
                Disabled = true,
                TooltipText = "Undo last fracture seed, island lock, or piece override edit (Ctrl+Z)"
            };
            ImporterStyle.ApplyFontSize(_btnBreakUndo, ImporterStyle.FontHint);
            _btnBreakUndo.Pressed += UndoBreakableEdit;
            pieceActionsRow.AddChild(_btnBreakUndo);

            _btnBreakResetAll = new Button
            {
                Text = "Reset All",
                ThemeTypeVariation = "ImporterSecondaryButton",
                CustomMinimumSize = new Vector2(78, 28),
                TooltipText = "Reset all fracture settings, seeds, island locks, and piece overrides back to clean defaults"
            };
            ImporterStyle.ApplyFontSize(_btnBreakResetAll, ImporterStyle.FontHint);
            _btnBreakResetAll.Pressed += OnResetAllBreakablesPressed;
            pieceActionsRow.AddChild(_btnBreakResetAll);
            body.AddChild(pieceActionsRow);

            _lblBreakStatsSummary = new Label
            {
                Text = "",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            ImporterStyle.ApplyHintStyle(_lblBreakStatsSummary, wrap: true);
            body.AddChild(_lblBreakStatsSummary);
        }

        // =====================================================================
        // Context Detection & State Initialization / Persistence
        // =====================================================================

        private List<string> ResolveActivePropBreakPieceNames()
        {
            var list = new List<string>();
            var vpk = GetVpkLoader() ?? VpkLoaderTest.ActiveInstance;
            if (vpk == null || !vpk.IsEnvironmentModelLoaded || vpk.CurrentPropBreakPieces == null || vpk.CurrentPropBreakPieces.Count == 0)
                return list;

            foreach (var entry in vpk.CurrentPropBreakPieces)
            {
                string path = entry?.VmdlRelativePath ?? entry?.FileName ?? "";
                if (!string.IsNullOrWhiteSpace(path))
                    list.Add(path);
            }
            list.Sort(BreakableShatterEngine.ComparePieceModelPaths);
            return list;
        }

        private BreakableShatterConfig EnsureBreakableConfig()
        {
            _breakableShatterConfig ??= new BreakableShatterConfig();
            return _breakableShatterConfig;
        }

        private BreakableShatterConfig GetBreakableShatterConfigForOptions()
        {
            if (_activePropBreakPiecePaths.Count == 0 && _breakableShatterConfig == null)
                return null;
            return _breakableShatterConfig?.Clone();
        }

        private void ResetBreakablePiecesStateForModalOpen(CustomModelAutoRigger.RiggingOptions initialOptions)
        {
            SetBreakablePreviewActive(false, updateCheckbox: true);
            SetBreakableInteractiveTool(BreakableInteractiveTool.None);
            _breakableUndoStack.Clear();
            _cachedCustomPieceSubmeshes.Clear();
            _cachedBreakInputSubmeshes.Clear();
            _cachedBreakIslandMaps.Clear();
            _lastShatterResults.Clear();
            _selectedBreakPieceIdx = 0;

            _activePropBreakPiecePaths.Clear();
            _activePropBreakPiecePaths.AddRange(ResolveActivePropBreakPieceNames());

            if (initialOptions?.BreakableShatter != null)
            {
                _breakableShatterConfig = initialOptions.BreakableShatter.Clone();
            }
            else if (_activePropBreakPiecePaths.Count > 0)
            {
                _breakableShatterConfig = new BreakableShatterConfig();
            }
            else
            {
                _breakableShatterConfig = null;
            }

            UpdateBreakableSectionVisibility();
            SyncBreakableControlsFromConfig();
            PopulateBreakPieceDropdown();
            UpdateBreakUndoButtonState();
        }

        private void UpdateBreakableSectionVisibility()
        {
            bool show = _workflowIntent != ImportWorkflowIntent.VanillaMeshEdit &&
                        _workflowIntent != ImportWorkflowIntent.AccessoryAddOrReplace &&
                        _activePropBreakPiecePaths.Count > 0;
            if (_boxBreakablePiecesSection != null && GodotObject.IsInstanceValid(_boxBreakablePiecesSection))
            {
                _boxBreakablePiecesSection.Visible = show;
            }
            if (_lblBreakPiecesSubtitle != null && show)
            {
                string propTitle = (GetVpkLoader() ?? VpkLoaderTest.ActiveInstance)?.LastLoadedDisplayName ?? "Prop";
                _lblBreakPiecesSubtitle.Text =
                    $"{propTitle}: {_activePropBreakPiecePaths.Count} breakable piece slots detected. Preview & customize how your custom model shatters.";
            }
            if (!show && _isBreakablePreviewActive)
            {
                SetBreakablePreviewActive(false, updateCheckbox: true);
            }
        }

        private void SyncBreakableControlsFromConfig()
        {
            var cfg = _breakableShatterConfig ?? new BreakableShatterConfig();
            _isSyncingBreakableUi = true;
            try
            {
                if (_optBreakPattern != null)
                {
                    for (int i = 0; i < _optBreakPattern.ItemCount; i++)
                    {
                        if (_optBreakPattern.GetItemId(i) == (int)cfg.Pattern)
                        {
                            _optBreakPattern.Select(i);
                            break;
                        }
                    }
                }
                if (_sliderBreakJitter != null)
                {
                    _sliderBreakJitter.SetValueNoSignal(cfg.Jitter);
                    _sliderBreakJitter.Editable = cfg.Pattern == BreakableShatterPattern.Voronoi;
                }
                if (_lblBreakJitterVal != null)
                    _lblBreakJitterVal.Text = $"{cfg.Jitter:F2}";
                if (_btnBreakRandomSeed != null)
                    _btnBreakRandomSeed.Disabled = cfg.Pattern != BreakableShatterPattern.Voronoi;
                if (_chkBreakCleanCuts != null)
                    _chkBreakCleanCuts.SetPressedNoSignal(cfg.CleanPlaneClip);
                if (_chkBreakCapFaces != null)
                {
                    _chkBreakCapFaces.SetPressedNoSignal(cfg.CapCutFaces);
                    _chkBreakCapFaces.Disabled = !cfg.CleanPlaneClip;
                }
                if (_chkBreakHidePiece != null)
                    _chkBreakHidePiece.SetPressedNoSignal(cfg.HiddenPieceIndices.Contains(_selectedBreakPieceIdx));
            }
            finally
            {
                _isSyncingBreakableUi = false;
            }
        }

        private void PushBreakableUndoSnapshot()
        {
            _breakableUndoStack.Push(EnsureBreakableConfig().Clone());
            UpdateBreakUndoButtonState();
        }

        private void UndoBreakableEdit()
        {
            if (_breakableUndoStack.Count == 0) return;
            _breakableShatterConfig = _breakableUndoStack.Pop();
            _cachedCustomPieceSubmeshes.Clear();
            UpdateBreakUndoButtonState();
            SyncBreakableControlsFromConfig();
            RebuildBreakableShatterPreview(enablePreviewIfOff: false);
            SetBottomStatus("Undid breakable fracture edit.", StatusTone.Info);
        }

        private void UpdateBreakUndoButtonState()
        {
            if (_btnBreakUndo != null && GodotObject.IsInstanceValid(_btnBreakUndo))
                _btnBreakUndo.Disabled = _breakableUndoStack.Count == 0;
        }

        // =====================================================================
        // 3D Preview Construction & Exploded View Rendering
        // =====================================================================

        private void EnsureBreakable3DNodes()
        {
            if (_previewWorldRoot == null || !GodotObject.IsInstanceValid(_previewWorldRoot))
                return;

            if (_breakablePreviewRoot == null || !GodotObject.IsInstanceValid(_breakablePreviewRoot))
            {
                _breakablePreviewRoot = new Node3D
                {
                    Name = "BreakableShatterPreviewRoot",
                    Visible = false
                };
                _previewWorldRoot.AddChild(_breakablePreviewRoot);
            }

            if (_breakableSeedsRoot == null || !GodotObject.IsInstanceValid(_breakableSeedsRoot))
            {
                _breakableSeedsRoot = new Node3D
                {
                    Name = "BreakableSeedsPreviewRoot",
                    Visible = false
                };
                _previewWorldRoot.AddChild(_breakableSeedsRoot);
            }

            if (_breakableSeedGizmoTarget == null || !GodotObject.IsInstanceValid(_breakableSeedGizmoTarget))
            {
                _breakableSeedGizmoTarget = new Node3D { Name = "BreakableSeedGizmoTarget" };
                _previewWorldRoot.AddChild(_breakableSeedGizmoTarget);
            }

            if (_breakableSeedGizmo == null || !GodotObject.IsInstanceValid(_breakableSeedGizmo))
            {
                _breakableSeedGizmo = new Gizmo3D
                {
                    Name = "BreakableSeedGizmo3D",
                    Visible = false,
                    ShowSelectionBox = false,
                    Layers = 1u,
                    Size = 68f,
                    Mode = Gizmo3D.ToolMode.Move
                };
                _breakableSeedGizmo.TransformBegin += (_) =>
                {
                    _isDraggingBreakSeedGizmo = true;
                    PushBreakableUndoSnapshot();
                };
                _breakableSeedGizmo.TransformChanged += (_, _) => OnBreakSeedGizmoTransformChanged(isFinal: false);
                _breakableSeedGizmo.TransformEnd += (_) =>
                {
                    _isDraggingBreakSeedGizmo = false;
                    OnBreakSeedGizmoTransformChanged(isFinal: true);
                };
                _previewWorldRoot.AddChild(_breakableSeedGizmo);
            }
        }

        private void OnPreviewBreakablesToggled(bool enabled)
        {
            if (_isSyncingBreakableUi) return;
            SetBreakablePreviewActive(enabled, updateCheckbox: false);
        }

        private void SetBreakablePreviewActive(bool active, bool updateCheckbox)
        {
            if (active && _activePropBreakPiecePaths.Count == 0)
                active = false;

            _isBreakablePreviewActive = active;
            if (updateCheckbox && _chkPreviewBreakables != null && GodotObject.IsInstanceValid(_chkPreviewBreakables))
            {
                _isSyncingBreakableUi = true;
                _chkPreviewBreakables.SetPressedNoSignal(active);
                _isSyncingBreakableUi = false;
            }

            if (!active)
            {
                SetBreakableInteractiveTool(BreakableInteractiveTool.None);
                if (_breakablePreviewRoot != null && GodotObject.IsInstanceValid(_breakablePreviewRoot))
                    _breakablePreviewRoot.Visible = false;
                if (_breakableSeedsRoot != null && GodotObject.IsInstanceValid(_breakableSeedsRoot))
                    _breakableSeedsRoot.Visible = false;
                DetachBreakSeedGizmo();
                RestoreNormalModelPreviewAfterBreakables();
                return;
            }

            // Hide standard rigged/ghost preview meshes while viewing the exploded fracture shards
            if (_previewRiggedContainer != null && GodotObject.IsInstanceValid(_previewRiggedContainer))
                _previewRiggedContainer.Visible = false;
            if (_previewModelRoot != null && GodotObject.IsInstanceValid(_previewModelRoot))
                _previewModelRoot.Visible = false;
            if (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                _previewHeroClone.Visible = false;

            RebuildBreakableShatterPreview(enablePreviewIfOff: false);
        }

        private void RestoreNormalModelPreviewAfterBreakables()
        {
            if (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                _previewHeroClone.Visible = true;
            if (_previewRiggedContainer != null && GodotObject.IsInstanceValid(_previewRiggedContainer))
            {
                _previewRiggedContainer.Visible = true;
                if (_previewModelRoot != null && GodotObject.IsInstanceValid(_previewModelRoot))
                    _previewModelRoot.Visible = false;
            }
            else if (_previewModelRoot != null && GodotObject.IsInstanceValid(_previewModelRoot))
            {
                _previewModelRoot.Visible = true;
            }
            UpdatePreviewHeroKeepAndGhostMaterials();
        }

        private List<BreakableShatterEngine.InputSubmesh> ExtractCurrentPropInputSubmeshes()
        {
            var list = new List<BreakableShatterEngine.InputSubmesh>();
            if (_previewRiggedContainer != null && GodotObject.IsInstanceValid(_previewRiggedContainer))
            {
                // Extract in _previewWorldRoot / prop local meter-space ( Temporarily treat root as visible )
                bool wasVis = _previewRiggedContainer.Visible;
                _previewRiggedContainer.Visible = true;
                try
                {
                    Transform3D baseXf = _previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone)
                        ? _previewHeroClone.GlobalTransform.AffineInverse() * _previewRiggedContainer.GlobalTransform
                        : _previewRiggedContainer.Transform;
                    BreakableShatterEngine.ExtractSubmeshesRecursive(_previewRiggedContainer, baseXf, list);
                }
                finally
                {
                    _previewRiggedContainer.Visible = wasVis;
                }
            }
            else if (_previewModelInstance != null && GodotObject.IsInstanceValid(_previewModelInstance))
            {
                bool wasRootVis = _previewModelRoot != null && _previewModelRoot.Visible;
                if (_previewModelRoot != null) _previewModelRoot.Visible = true;
                try
                {
                    Transform3D alignedXf = _previewModelRoot != null ? _previewModelRoot.Transform : BuildCurrentAlignedTransform();
                    BreakableShatterEngine.ExtractSubmeshesRecursive(_previewModelInstance, alignedXf, list);
                }
                finally
                {
                    if (_previewModelRoot != null) _previewModelRoot.Visible = wasRootVis;
                }
            }
            return list;
        }

        private Dictionary<int, List<BreakableShatterEngine.InputSubmesh>> ResolvePreviewCustomPieceSubmeshes(BreakableShatterConfig cfg)
        {
            var dict = new Dictionary<int, List<BreakableShatterEngine.InputSubmesh>>();
            if (cfg?.CustomPieceModelPaths == null || cfg.CustomPieceModelPaths.Count == 0)
                return dict;

            foreach (var (pieceIdx, path) in cfg.CustomPieceModelPaths)
            {
                if (pieceIdx < 0 || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    continue;
                if (!_cachedCustomPieceSubmeshes.TryGetValue(pieceIdx, out var subs) || subs == null)
                {
                    subs = BreakableShatterEngine.LoadExternalPieceSubmeshes(path);
                    _cachedCustomPieceSubmeshes[pieceIdx] = subs;
                }
                if (subs.Count > 0)
                    dict[pieceIdx] = subs;
            }
            return dict;
        }

        private void RebuildBreakableShatterPreview(bool enablePreviewIfOff)
        {
            if (_activePropBreakPiecePaths.Count == 0) return;

            if (enablePreviewIfOff && !_isBreakablePreviewActive)
            {
                SetBreakablePreviewActive(true, updateCheckbox: true);
                return;
            }

            _cachedBreakInputSubmeshes = ExtractCurrentPropInputSubmeshes();
            _cachedBreakIslandMaps.Clear();
            foreach (var sm in _cachedBreakInputSubmeshes)
            {
                if (sm?.Vertices == null || sm.Indices == null || string.IsNullOrEmpty(sm.SubmeshKey))
                    continue;
                _cachedBreakIslandMaps[sm.SubmeshKey] = BreakableShatterEngine.ComputeVertexIslandIds(sm, out _);
            }

            var bounds = BreakableShatterEngine.ComputeCombinedBounds(_cachedBreakInputSubmeshes);
            _lastBreakBoundsCenter = bounds.GetCenter();
            _lastBreakBoundsSize = bounds.Size;

            var cfg = EnsureBreakableConfig();
            var customSubs = ResolvePreviewCustomPieceSubmeshes(cfg);
            _lastShatterResults = BreakableShatterEngine.BuildShatteredPieces(
                _cachedBreakInputSubmeshes,
                _activePropBreakPiecePaths.Count,
                cfg,
                customSubs);

            PopulateBreakPieceDropdown();
            UpdateBreakStatsLabel();

            if (!_isBreakablePreviewActive)
                return;

            EnsureBreakable3DNodes();
            if (_breakablePreviewRoot == null) return;

            // Ensure shard MeshInstance3D pool matches piece count
            while (_breakableShardNodes.Count < _lastShatterResults.Count)
            {
                int idx = _breakableShardNodes.Count;
                var mi = new MeshInstance3D
                {
                    Name = $"BreakShard_{idx}",
                    Layers = 1u, // Strictly clear Visual Layer 21
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.On
                };
                _breakablePreviewRoot.AddChild(mi);
                _breakableShardNodes.Add(mi);
            }
            for (int i = 0; i < _breakableShardNodes.Count; i++)
            {
                var mi = _breakableShardNodes[i];
                if (i < _lastShatterResults.Count && !_lastShatterResults[i].IsHidden && _lastShatterResults[i].Triangles.Count > 0)
                {
                    mi.Mesh = BreakableShatterEngine.BuildPreviewArrayMesh(_lastShatterResults[i]);
                    mi.Visible = true;
                }
                else
                {
                    mi.Mesh = null;
                    mi.Visible = false;
                }
            }

            _breakablePreviewRoot.Visible = true;
            RebuildBreakableSeedMarkers();
            ApplyBreakableShardTransformsAndShading();
        }

        private StandardMaterial3D GetOrCreatePieceColorMaterial(int pieceIndex, bool selected)
        {
            while (_breakableColorMats.Count <= pieceIndex)
            {
                int k = _breakableColorMats.Count;
                // Golden-ratio hue stepping so adjacent piece indices always have high-contrast pastel colors
                float hue = (k * 0.61803398875f) % 1.0f;
                Color col = Color.FromHsv(hue, 0.62f, 0.94f);
                var mat = new StandardMaterial3D
                {
                    AlbedoColor = col,
                    Roughness = 0.45f,
                    Metallic = 0.08f,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled
                };
                _breakableColorMats.Add(mat);
            }

            var baseMat = _breakableColorMats[pieceIndex];
            float h = (pieceIndex * 0.61803398875f) % 1.0f;
            baseMat.AlbedoColor = selected
                ? Color.FromHsv(h, 0.78f, 1.0f)
                : Color.FromHsv(h, 0.58f, 0.88f);
            baseMat.EmissionEnabled = selected;
            if (selected)
            {
                baseMat.Emission = Color.FromHsv(h, 0.65f, 0.35f);
                baseMat.EmissionEnergyMultiplier = 0.85f;
            }
            return baseMat;
        }

        private void ApplyBreakableShardTransformsAndShading()
        {
            if (!_isBreakablePreviewActive || _breakablePreviewRoot == null || !GodotObject.IsInstanceValid(_breakablePreviewRoot))
                return;

            float maxTravel = Mathf.Clamp(_lastBreakBoundsSize.Length() * 0.42f, 0.35f, 1.65f);
            float explodeMeters = _breakExplodeAmount * maxTravel;

            for (int i = 0; i < _lastShatterResults.Count && i < _breakableShardNodes.Count; i++)
            {
                var res = _lastShatterResults[i];
                var mi = _breakableShardNodes[i];
                if (!GodotObject.IsInstanceValid(mi) || mi.Mesh == null || res.IsHidden || res.Triangles.Count == 0)
                {
                    if (GodotObject.IsInstanceValid(mi)) mi.Visible = false;
                    continue;
                }

                if (_breakShadingMode == BreakablePreviewShading.SoloSelected && i != _selectedBreakPieceIdx)
                {
                    mi.Visible = false;
                    continue;
                }

                mi.Visible = true;
                Vector3 dir = res.Centroid - _lastBreakBoundsCenter;
                if (dir.LengthSquared() < 1e-6f)
                    dir = res.SeedPosition - _lastBreakBoundsCenter;
                Vector3 radial = dir.LengthSquared() > 1e-6f ? dir.Normalized() : Vector3.Up;
                // Keep bottom shards from sinking below the studio floor plane
                Vector3 offset = radial * explodeMeters;
                if (res.Centroid.Y + offset.Y < 0.02f && explodeMeters > 0.001f)
                    offset.Y = MathF.Max(offset.Y, -res.Centroid.Y + 0.02f);
                mi.Position = offset;

                bool isSelected = i == _selectedBreakPieceIdx;
                if (_breakShadingMode == BreakablePreviewShading.ColorCoded)
                {
                    mi.MaterialOverride = GetOrCreatePieceColorMaterial(i, isSelected);
                }
                else
                {
                    mi.MaterialOverride = null;
                }
            }

            UpdateBreakSeedMarkerVisuals();
        }

        private void RebuildBreakableSeedMarkers()
        {
            if (_breakableSeedsRoot == null || !GodotObject.IsInstanceValid(_breakableSeedsRoot))
                return;

            while (_breakableSeedNodes.Count < _lastShatterResults.Count)
            {
                int idx = _breakableSeedNodes.Count;
                var sphere = new SphereMesh
                {
                    Radius = 0.038f,
                    Height = 0.076f,
                    RadialSegments = 16,
                    Rings = 8
                };
                float hue = (idx * 0.61803398875f) % 1.0f;
                var mat = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    NoDepthTest = true,
                    AlbedoColor = Color.FromHsv(hue, 0.75f, 1.0f)
                };
                var mi = new MeshInstance3D
                {
                    Name = $"BreakSeed_{idx}",
                    Mesh = sphere,
                    MaterialOverride = mat,
                    Layers = 1u
                };
                _breakableSeedsRoot.AddChild(mi);
                _breakableSeedNodes.Add(mi);
            }

            UpdateBreakSeedMarkerVisuals();
        }

        private void UpdateBreakSeedMarkerVisuals()
        {
            if (_breakableSeedsRoot == null || !GodotObject.IsInstanceValid(_breakableSeedsRoot))
                return;

            bool showSeeds = _isBreakablePreviewActive && _breakActiveTool == BreakableInteractiveTool.MoveSeeds;
            _breakableSeedsRoot.Visible = showSeeds;

            for (int i = 0; i < _breakableSeedNodes.Count; i++)
            {
                var marker = _breakableSeedNodes[i];
                if (!GodotObject.IsInstanceValid(marker)) continue;
                if (!showSeeds || i >= _lastShatterResults.Count)
                {
                    marker.Visible = false;
                    continue;
                }

                marker.Visible = true;
                if (!(_isDraggingBreakSeedGizmo && i == _selectedBreakPieceIdx))
                {
                    marker.Position = _lastShatterResults[i].SeedPosition;
                }

                bool sel = i == _selectedBreakPieceIdx;
                marker.Scale = sel ? new Vector3(1.38f, 1.38f, 1.38f) : Vector3.One;
                if (marker.MaterialOverride is StandardMaterial3D sm)
                {
                    float hue = (i * 0.61803398875f) % 1.0f;
                    sm.AlbedoColor = sel ? Colors.White : Color.FromHsv(hue, 0.78f, 0.96f);
                }
            }

            if (showSeeds && _selectedBreakPieceIdx >= 0 && _selectedBreakPieceIdx < _lastShatterResults.Count)
            {
                AttachBreakSeedGizmoToSelected();
            }
            else
            {
                DetachBreakSeedGizmo();
            }
        }

        private void AttachBreakSeedGizmoToSelected()
        {
            EnsureBreakable3DNodes();
            if (_breakableSeedGizmo == null || _breakableSeedGizmoTarget == null) return;
            if (_selectedBreakPieceIdx < 0 || _selectedBreakPieceIdx >= _lastShatterResults.Count) return;

            if (!_isDraggingBreakSeedGizmo)
            {
                _breakableSeedGizmoTarget.GlobalPosition = _lastShatterResults[_selectedBreakPieceIdx].SeedPosition;
            }
            _breakableSeedGizmo.ClearSelection();
            _breakableSeedGizmo.Visible = true;
            _breakableSeedGizmo.Select(_breakableSeedGizmoTarget);
        }

        private void DetachBreakSeedGizmo()
        {
            if (_breakableSeedGizmo != null && GodotObject.IsInstanceValid(_breakableSeedGizmo))
            {
                _breakableSeedGizmo.ClearSelection();
                _breakableSeedGizmo.Visible = false;
            }
        }

        private void OnBreakSeedGizmoTransformChanged(bool isFinal)
        {
            if (_breakableSeedGizmoTarget == null || !GodotObject.IsInstanceValid(_breakableSeedGizmoTarget))
                return;
            if (_selectedBreakPieceIdx < 0 || _selectedBreakPieceIdx >= _activePropBreakPiecePaths.Count)
                return;

            Vector3 newPos = _breakableSeedGizmoTarget.GlobalPosition;
            var cfg = EnsureBreakableConfig();
            if (cfg.CustomSeedPositions.Count != _activePropBreakPiecePaths.Count)
            {
                cfg.CustomSeedPositions.Clear();
                for (int i = 0; i < _activePropBreakPiecePaths.Count; i++)
                {
                    cfg.CustomSeedPositions.Add(i < _lastShatterResults.Count ? _lastShatterResults[i].SeedPosition : Vector3.Zero);
                }
            }
            cfg.CustomSeedPositions[_selectedBreakPieceIdx] = newPos;

            if (_selectedBreakPieceIdx < _breakableSeedNodes.Count && GodotObject.IsInstanceValid(_breakableSeedNodes[_selectedBreakPieceIdx]))
            {
                _breakableSeedNodes[_selectedBreakPieceIdx].Position = newPos;
            }

            ulong now = Time.GetTicksMsec();
            if (isFinal || now - _lastBreakSeedDragRebuildMsec >= 55)
            {
                _lastBreakSeedDragRebuildMsec = now;
                RebuildBreakableShatterPreview(enablePreviewIfOff: false);
            }
        }

        // =====================================================================
        // Interactive Tools, Viewport Raycasting & Piece Override Actions
        // =====================================================================

        private void SetBreakableInteractiveTool(BreakableInteractiveTool tool)
        {
            _breakActiveTool = tool;
            _isSyncingBreakableUi = true;
            try
            {
                if (_btnBreakMoveSeedsTool != null)
                {
                    bool moveOn = tool == BreakableInteractiveTool.MoveSeeds;
                    _btnBreakMoveSeedsTool.SetPressedNoSignal(moveOn);
                    _btnBreakMoveSeedsTool.ThemeTypeVariation = moveOn ? "ImporterPrimaryButton" : "ToolbarButton";
                }
                if (_btnBreakIslandTool != null)
                {
                    bool islOn = tool == BreakableInteractiveTool.AssignIslands;
                    _btnBreakIslandTool.SetPressedNoSignal(islOn);
                    _btnBreakIslandTool.ThemeTypeVariation = islOn ? "ImporterPrimaryButton" : "ToolbarButton";
                }
            }
            finally
            {
                _isSyncingBreakableUi = false;
            }

            if (tool != BreakableInteractiveTool.None && !_isBreakablePreviewActive)
            {
                SetBreakablePreviewActive(true, updateCheckbox: true);
            }

            if (_lblBreakToolHint != null)
            {
                _lblBreakToolHint.Text = tool switch
                {
                    BreakableInteractiveTool.MoveSeeds =>
                        "Move Seeds active: Left-click any colored seed sphere to select its piece, then drag the 3D Move Gizmo arrows to adjust the cut plane.",
                    BreakableInteractiveTool.AssignIslands =>
                        $"Lock Part active: Left-click a part on the 3D model to lock its entire connected mesh island onto #{_selectedBreakPieceIdx + 1} ({GetShortPieceStem(_selectedBreakPieceIdx)}). Right-click to unlock.",
                    _ => "Tip: Drag Exploded View to inspect interior cut caps, or click a shard in 3D to select it."
                };
            }

            UpdateBreakSeedMarkerVisuals();
        }

        private bool HandleBreakablePiecesInput(InputEvent @event)
        {
            if (!_isBreakablePreviewActive || _rightTabs == null || _rightTabs.CurrentTab != 3)
                return false;

            // Ctrl+Z undo shortcut while working in Breakable Pieces preview
            if (@event is InputEventKey keyEv && keyEv.Pressed && !keyEv.Echo &&
                keyEv.Keycode == Key.Z && keyEv.CtrlPressed && !keyEv.ShiftPressed &&
                _breakableUndoStack.Count > 0)
            {
                UndoBreakableEdit();
                GetViewport()?.SetInputAsHandled();
                return true;
            }

            // Let _breakableSeedGizmo consume mouse drags when hovered or actively dragging
            if (_breakableSeedGizmo != null && _breakableSeedGizmo.Visible &&
                (_breakableSeedGizmo.Editing || _breakableSeedGizmo.Hovering))
            {
                if (@event is InputEventMouseButton mbGizmo && mbGizmo.Pressed)
                {
                    _isOrbiting = false;
                    _isPanning = false;
                }
                return true;
            }

            if (@event is not InputEventMouseButton mb || !mb.Pressed || _previewCamera == null)
                return false;

            Vector3 rayOrigin = _previewCamera.ProjectRayOrigin(mb.Position);
            Vector3 rayDir = _previewCamera.ProjectRayNormal(mb.Position);

            // 1. Move Seeds tool: Left-click picks nearest seed sphere (or shard)
            if (_breakActiveTool == BreakableInteractiveTool.MoveSeeds && mb.ButtonIndex == MouseButton.Left)
            {
                int hitSeed = RaycastBreakSeedSpheres(rayOrigin, rayDir);
                if (hitSeed >= 0)
                {
                    SelectBreakablePieceIndex(hitSeed, syncDropdown: true);
                    _isOrbiting = false;
                    GetViewport()?.SetInputAsHandled();
                    return true;
                }
            }

            // 2. Lock Part / Island Assign tool: Left-click locks hit island to _selectedBreakPieceIdx, Right-click unlocks
            if (_breakActiveTool == BreakableInteractiveTool.AssignIslands &&
                (mb.ButtonIndex == MouseButton.Left || mb.ButtonIndex == MouseButton.Right))
            {
                if (TryRaycastBreakableIsland(rayOrigin, rayDir, out string islandKey, out int hitPieceIdx))
                {
                    var cfg = EnsureBreakableConfig();
                    if (mb.ButtonIndex == MouseButton.Left)
                    {
                        PushBreakableUndoSnapshot();
                        cfg.IslandPieceOverrides[islandKey] = _selectedBreakPieceIdx;
                        RebuildBreakableShatterPreview(enablePreviewIfOff: false);
                        SetBottomStatus(
                            $"Locked mesh island '{islandKey}' intact onto #{_selectedBreakPieceIdx + 1} ({GetShortPieceStem(_selectedBreakPieceIdx)}).",
                            StatusTone.Success);
                    }
                    else if (cfg.IslandPieceOverrides.ContainsKey(islandKey))
                    {
                        PushBreakableUndoSnapshot();
                        cfg.IslandPieceOverrides.Remove(islandKey);
                        RebuildBreakableShatterPreview(enablePreviewIfOff: false);
                        SetBottomStatus($"Unlocked mesh island '{islandKey}' back to automatic fracture.", StatusTone.Info);
                    }
                    _isOrbiting = false;
                    _isPanning = false;
                    GetViewport()?.SetInputAsHandled();
                    return true;
                }
            }

            // 3. Alt+Left-Click (or double-click) on any exploded shard selects that piece in the dropdown
            if (mb.ButtonIndex == MouseButton.Left && (mb.DoubleClick || mb.AltPressed))
            {
                int hitShard = RaycastDisplayedShards(rayOrigin, rayDir);
                if (hitShard >= 0)
                {
                    SelectBreakablePieceIndex(hitShard, syncDropdown: true);
                    _isOrbiting = false;
                    GetViewport()?.SetInputAsHandled();
                    return true;
                }
            }

            return false;
        }

        private int RaycastBreakSeedSpheres(Vector3 rayOrigin, Vector3 rayDir)
        {
            int bestIdx = -1;
            float bestT = float.MaxValue;
            const float pickRadius = 0.068f;
            float rSq = pickRadius * pickRadius;

            for (int i = 0; i < _lastShatterResults.Count; i++)
            {
                Vector3 center = _lastShatterResults[i].SeedPosition;
                Vector3 oc = center - rayOrigin;
                float proj = oc.Dot(rayDir);
                if (proj < 0f) continue;
                float perpSq = oc.LengthSquared() - proj * proj;
                if (perpSq <= rSq && proj < bestT)
                {
                    bestT = proj;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        private int RaycastDisplayedShards(Vector3 rayOrigin, Vector3 rayDir)
        {
            int bestPiece = -1;
            float bestT = float.MaxValue;

            for (int i = 0; i < _lastShatterResults.Count && i < _breakableShardNodes.Count; i++)
            {
                var mi = _breakableShardNodes[i];
                var res = _lastShatterResults[i];
                if (!GodotObject.IsInstanceValid(mi) || !mi.Visible || res.Triangles.Count == 0)
                    continue;

                Vector3 offset = mi.Position;
                for (int t = 0; t < res.Triangles.Count; t++)
                {
                    var tri = res.Triangles[t];
                    if (RayIntersectsTriangle(rayOrigin, rayDir, tri.V0 + offset, tri.V1 + offset, tri.V2 + offset, out float hitT) &&
                        hitT < bestT)
                    {
                        bestT = hitT;
                        bestPiece = i;
                    }
                }
            }
            return bestPiece;
        }

        private bool TryRaycastBreakableIsland(Vector3 rayOrigin, Vector3 rayDir, out string islandKey, out int currentPieceIdx)
        {
            islandKey = null;
            currentPieceIdx = -1;

            // First raycast against the currently displayed (possibly exploded!) shards so clicking directly on what
            // the user sees in Exploded View always hits the exact visual triangle under the cursor
            Vector3 bestLocalPoint = Vector3.Zero;
            float bestShardT = float.MaxValue;
            int hitShardIdx = -1;

            for (int i = 0; i < _lastShatterResults.Count && i < _breakableShardNodes.Count; i++)
            {
                var mi = _breakableShardNodes[i];
                var res = _lastShatterResults[i];
                if (!GodotObject.IsInstanceValid(mi) || !mi.Visible || res.IsCustomMeshOverride || res.Triangles.Count == 0)
                    continue;

                Vector3 offset = mi.Position;
                for (int t = 0; t < res.Triangles.Count; t++)
                {
                    var tri = res.Triangles[t];
                    if (tri.IsCapFace) continue;
                    if (RayIntersectsTriangle(rayOrigin, rayDir, tri.V0 + offset, tri.V1 + offset, tri.V2 + offset, out float hitT) &&
                        hitT < bestShardT)
                    {
                        bestShardT = hitT;
                        hitShardIdx = i;
                        bestLocalPoint = (rayOrigin + rayDir * hitT) - offset;
                    }
                }
            }

            if (hitShardIdx >= 0)
            {
                currentPieceIdx = hitShardIdx;
                // Map bestLocalPoint back to the closest source submesh triangle & its precomputed island ID
                float bestDistSq = float.MaxValue;
                foreach (var sm in _cachedBreakInputSubmeshes)
                {
                    if (sm?.Vertices == null || sm.Indices == null ||
                        !_cachedBreakIslandMaps.TryGetValue(sm.SubmeshKey, out var vIslands))
                        continue;

                    for (int t = 0; t + 2 < sm.Indices.Length; t += 3)
                    {
                        int i0 = sm.Indices[t], i1 = sm.Indices[t + 1], i2 = sm.Indices[t + 2];
                        if ((uint)i0 >= (uint)sm.Vertices.Length || (uint)i1 >= (uint)sm.Vertices.Length || (uint)i2 >= (uint)sm.Vertices.Length)
                            continue;

                        float dSq = PointToTriangleDistanceSq(bestLocalPoint, sm.Vertices[i0], sm.Vertices[i1], sm.Vertices[i2]);
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            islandKey = BreakableShatterEngine.FormatIslandOverrideKey(sm.SubmeshKey, vIslands[i0]);
                        }
                    }
                }

                if (!string.IsNullOrEmpty(islandKey))
                    return true;
            }

            // Fallback: raycast unexploded source submeshes directly
            float bestSrcT = float.MaxValue;
            foreach (var sm in _cachedBreakInputSubmeshes)
            {
                if (sm?.Vertices == null || sm.Indices == null ||
                    !_cachedBreakIslandMaps.TryGetValue(sm.SubmeshKey, out var vIslands))
                    continue;

                for (int t = 0; t + 2 < sm.Indices.Length; t += 3)
                {
                    int i0 = sm.Indices[t], i1 = sm.Indices[t + 1], i2 = sm.Indices[t + 2];
                    if ((uint)i0 >= (uint)sm.Vertices.Length || (uint)i1 >= (uint)sm.Vertices.Length || (uint)i2 >= (uint)sm.Vertices.Length)
                        continue;

                    if (RayIntersectsTriangle(rayOrigin, rayDir, sm.Vertices[i0], sm.Vertices[i1], sm.Vertices[i2], out float hitT) &&
                        hitT < bestSrcT)
                    {
                        bestSrcT = hitT;
                        islandKey = BreakableShatterEngine.FormatIslandOverrideKey(sm.SubmeshKey, vIslands[i0]);
                    }
                }
            }
            return !string.IsNullOrEmpty(islandKey);
        }

        private static bool RayIntersectsTriangle(
            Vector3 orig,
            Vector3 dir,
            Vector3 v0,
            Vector3 v1,
            Vector3 v2,
            out float t)
        {
            t = 0f;
            const float eps = 1e-7f;
            Vector3 e1 = v1 - v0;
            Vector3 e2 = v2 - v0;
            Vector3 h = dir.Cross(e2);
            float a = e1.Dot(h);
            if (MathF.Abs(a) < eps) return false;

            float f = 1.0f / a;
            Vector3 s = orig - v0;
            float u = f * s.Dot(h);
            if (u < 0.0f || u > 1.0f) return false;

            Vector3 q = s.Cross(e1);
            float v = f * dir.Dot(q);
            if (v < 0.0f || u + v > 1.0f) return false;

            float hitT = f * e2.Dot(q);
            if (hitT > 1e-4f)
            {
                t = hitT;
                return true;
            }
            return false;
        }

        private static float PointToTriangleDistanceSq(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a;
            Vector3 ac = c - a;
            Vector3 ap = p - a;
            float d1 = ab.Dot(ap);
            float d2 = ac.Dot(ap);
            if (d1 <= 0f && d2 <= 0f) return (p - a).LengthSquared();

            Vector3 bp = p - b;
            float d3 = ab.Dot(bp);
            float d4 = ac.Dot(bp);
            if (d3 >= 0f && d4 <= d3) return (p - b).LengthSquared();

            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f)
            {
                float v = d1 / (d1 - d3);
                return (p - (a + ab * v)).LengthSquared();
            }

            Vector3 cp = p - c;
            float d5 = ab.Dot(cp);
            float d6 = ac.Dot(cp);
            if (d6 >= 0f && d5 <= d6) return (p - c).LengthSquared();

            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f)
            {
                float w = d2 / (d2 - d6);
                return (p - (a + ac * w)).LengthSquared();
            }

            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
            {
                float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                return (p - (b + (c - b) * w)).LengthSquared();
            }

            float denom = 1f / (va + vb + vc);
            float v2 = vb * denom;
            float w2 = vc * denom;
            return (p - (a + ab * v2 + ac * w2)).LengthSquared();
        }

        // =====================================================================
        // Piece Dropdown, Custom .glb Override & Cleanup Helpers
        // =====================================================================

        private string GetShortPieceStem(int pieceIndex)
        {
            if (pieceIndex < 0 || pieceIndex >= _activePropBreakPiecePaths.Count)
                return $"piece{pieceIndex}";
            string raw = _activePropBreakPiecePaths[pieceIndex].Replace('\\', '/');
            if (raw.EndsWith("_c", StringComparison.OrdinalIgnoreCase))
                raw = raw[..^2];
            return Path.GetFileNameWithoutExtension(raw);
        }

        private void PopulateBreakPieceDropdown()
        {
            if (_optBreakPieceTarget == null || !GodotObject.IsInstanceValid(_optBreakPieceTarget))
                return;

            var cfg = _breakableShatterConfig;
            _isSyncingBreakableUi = true;
            try
            {
                _optBreakPieceTarget.Clear();
                for (int i = 0; i < _activePropBreakPiecePaths.Count; i++)
                {
                    string stem = GetShortPieceStem(i);
                    int tris = i < _lastShatterResults.Count ? _lastShatterResults[i].Triangles.Count : 0;

                    string tag = "AUTO";
                    if (cfg != null)
                    {
                        if (cfg.HiddenPieceIndices.Contains(i))
                            tag = "HIDDEN";
                        else if (cfg.CustomPieceModelPaths.TryGetValue(i, out string cp) && !string.IsNullOrWhiteSpace(cp))
                            tag = $"CUSTOM: {Path.GetFileName(cp)}";
                        else
                        {
                            int lockedCount = cfg.IslandPieceOverrides.Values.Count(v => v == i);
                            bool customSeed = cfg.CustomSeedPositions.Count == _activePropBreakPiecePaths.Count;
                            if (lockedCount > 0 && customSeed)
                                tag = $"LOCKED x{lockedCount} + SEED";
                            else if (lockedCount > 0)
                                tag = $"LOCKED x{lockedCount}";
                            else if (customSeed)
                                tag = "CUSTOM SEED";
                        }
                    }

                    string label = _lastShatterResults.Count > i
                        ? $"#{i + 1} {stem} — {tris:N0} tris [{tag}]"
                        : $"#{i + 1} {stem} [{tag}]";
                    _optBreakPieceTarget.AddItem(label, i);
                }

                if (_activePropBreakPiecePaths.Count > 0)
                {
                    _selectedBreakPieceIdx = Mathf.Clamp(_selectedBreakPieceIdx, 0, _activePropBreakPiecePaths.Count - 1);
                    _optBreakPieceTarget.Select(_selectedBreakPieceIdx);
                }
                if (_chkBreakHidePiece != null)
                    _chkBreakHidePiece.SetPressedNoSignal(cfg?.HiddenPieceIndices.Contains(_selectedBreakPieceIdx) ?? false);
            }
            finally
            {
                _isSyncingBreakableUi = false;
            }
        }

        private void UpdateBreakStatsLabel()
        {
            if (_lblBreakStatsSummary == null || !GodotObject.IsInstanceValid(_lblBreakStatsSummary))
                return;

            if (_lastShatterResults.Count == 0)
            {
                _lblBreakStatsSummary.Text = _activePropBreakPiecePaths.Count > 0
                    ? $"{_activePropBreakPiecePaths.Count} breakable piece slots ready (Clean Plane Cuts + Interior Caps enabled by default on export)."
                    : "";
                return;
            }

            int activePieces = 0;
            int totalTris = 0;
            int capTris = 0;
            foreach (var r in _lastShatterResults)
            {
                if (r.IsHidden || r.Triangles.Count == 0) continue;
                activePieces++;
                totalTris += r.Triangles.Count;
                for (int t = 0; t < r.Triangles.Count; t++)
                {
                    if (r.Triangles[t].IsCapFace) capTris++;
                }
            }
            int lockedIslands = _breakableShatterConfig?.IslandPieceOverrides.Count ?? 0;
            _lblBreakStatsSummary.Text =
                $"Active pieces: {activePieces}/{_lastShatterResults.Count} · {totalTris:N0} shatter tris ({capTris:N0} cap tris) · {lockedIslands} locked island(s)";
        }

        private void StepSelectedBreakPiece(int delta)
        {
            if (_activePropBreakPiecePaths.Count == 0) return;
            int count = _activePropBreakPiecePaths.Count;
            int next = ((_selectedBreakPieceIdx + delta) % count + count) % count;
            SelectBreakablePieceIndex(next, syncDropdown: true);
        }

        private void SelectBreakablePieceIndex(int index, bool syncDropdown)
        {
            if (_activePropBreakPiecePaths.Count == 0) return;
            _selectedBreakPieceIdx = Mathf.Clamp(index, 0, _activePropBreakPiecePaths.Count - 1);

            if (syncDropdown && _optBreakPieceTarget != null && GodotObject.IsInstanceValid(_optBreakPieceTarget) &&
                _selectedBreakPieceIdx < _optBreakPieceTarget.ItemCount)
            {
                _isSyncingBreakableUi = true;
                _optBreakPieceTarget.Select(_selectedBreakPieceIdx);
                _isSyncingBreakableUi = false;
            }

            _isSyncingBreakableUi = true;
            if (_chkBreakHidePiece != null)
                _chkBreakHidePiece.SetPressedNoSignal(_breakableShatterConfig?.HiddenPieceIndices.Contains(_selectedBreakPieceIdx) ?? false);
            _isSyncingBreakableUi = false;

            if (_breakActiveTool == BreakableInteractiveTool.AssignIslands && _lblBreakToolHint != null)
            {
                _lblBreakToolHint.Text =
                    $"Lock Part active: Left-click a part on the 3D model to lock its entire connected mesh island onto #{_selectedBreakPieceIdx + 1} ({GetShortPieceStem(_selectedBreakPieceIdx)}). Right-click to unlock.";
            }

            if (_isBreakablePreviewActive)
                ApplyBreakableShardTransformsAndShading();
        }

        private void OnLoadCustomBreakPiecePressed()
        {
            if (_activePropBreakPiecePaths.Count == 0) return;
            if (_dlgBreakPieceGlb == null || !GodotObject.IsInstanceValid(_dlgBreakPieceGlb))
            {
                _dlgBreakPieceGlb = new FileDialog
                {
                    FileMode = FileDialog.FileModeEnum.OpenFile,
                    Access = FileDialog.AccessEnum.Filesystem,
                    Title = "Select Custom Breakable Piece 3D Model (.glb / .gltf / .fbx)",
                    UseNativeDialog = true
                };
                _dlgBreakPieceGlb.AddFilter("*.glb, *.gltf, *.fbx ; 3D Models");
                _dlgBreakPieceGlb.FileSelected += (selectedPath) =>
                {
                    if (string.IsNullOrWhiteSpace(selectedPath) || !File.Exists(selectedPath))
                        return;
                    PushBreakableUndoSnapshot();
                    var cfg = EnsureBreakableConfig();
                    cfg.CustomPieceModelPaths[_selectedBreakPieceIdx] = selectedPath;
                    cfg.HiddenPieceIndices.Remove(_selectedBreakPieceIdx);
                    _cachedCustomPieceSubmeshes.Remove(_selectedBreakPieceIdx);
                    RebuildBreakableShatterPreview(enablePreviewIfOff: true);
                    SetBottomStatus(
                        $"Assigned '{Path.GetFileName(selectedPath)}' to #{_selectedBreakPieceIdx + 1} ({GetShortPieceStem(_selectedBreakPieceIdx)}).",
                        StatusTone.Success);
                };
                AddChild(_dlgBreakPieceGlb);
            }
            _dlgBreakPieceGlb.PopupCenteredRatio(0.65f);
        }

        private void OnClearSelectedBreakPiecePressed()
        {
            if (_breakableShatterConfig == null) return;
            PushBreakableUndoSnapshot();
            _breakableShatterConfig.CustomPieceModelPaths.Remove(_selectedBreakPieceIdx);
            if (_breakableShatterConfig.CustomSeedPositions.Count == _activePropBreakPiecePaths.Count &&
                _selectedBreakPieceIdx >= 0 && _selectedBreakPieceIdx < _breakableShatterConfig.CustomSeedPositions.Count)
            {
                var defaultSeeds = BreakableShatterEngine.ResolveSeeds(
                    BreakableShatterEngine.ComputeCombinedBounds(_cachedBreakInputSubmeshes),
                    _activePropBreakPiecePaths.Count,
                    new BreakableShatterConfig
                    {
                        Pattern = _breakableShatterConfig.Pattern,
                        RandomSeed = _breakableShatterConfig.RandomSeed,
                        Jitter = _breakableShatterConfig.Jitter
                    });
                if (_selectedBreakPieceIdx < defaultSeeds.Count)
                    _breakableShatterConfig.CustomSeedPositions[_selectedBreakPieceIdx] = defaultSeeds[_selectedBreakPieceIdx];
            }
            _breakableShatterConfig.HiddenPieceIndices.Remove(_selectedBreakPieceIdx);
            _cachedCustomPieceSubmeshes.Remove(_selectedBreakPieceIdx);

            var keysToRemove = _breakableShatterConfig.IslandPieceOverrides
                .Where(kv => kv.Value == _selectedBreakPieceIdx)
                .Select(kv => kv.Key)
                .ToList();
            foreach (string k in keysToRemove)
                _breakableShatterConfig.IslandPieceOverrides.Remove(k);

            SyncBreakableControlsFromConfig();
            RebuildBreakableShatterPreview(enablePreviewIfOff: false);
            SetBottomStatus($"Cleared overrides on #{_selectedBreakPieceIdx + 1} ({GetShortPieceStem(_selectedBreakPieceIdx)}).", StatusTone.Info);
        }

        private void OnResetAllBreakablesPressed()
        {
            PushBreakableUndoSnapshot();
            _breakableShatterConfig = new BreakableShatterConfig();
            _cachedCustomPieceSubmeshes.Clear();
            SyncBreakableControlsFromConfig();
            RebuildBreakableShatterPreview(enablePreviewIfOff: false);
            SetBottomStatus("Reset all breakable fracture settings to clean defaults.", StatusTone.Info);
        }

        private void OnBreakableTabChanged(long tabIdx)
        {
            if (tabIdx == 3)
            {
                UpdateBreakableSectionVisibility();
            }
            else if (_isBreakablePreviewActive)
            {
                // Suspend 3D fracture preview when leaving Tab 4 so Rig / Weight Paint / Bones tabs show the normal rigged model
                SetBreakablePreviewActive(false, updateCheckbox: true);
            }
        }

        private void NotifyBreakableLiveRigRebuilt()
        {
            if (_isBreakablePreviewActive && _rightTabs != null && _rightTabs.CurrentTab == 3)
            {
                if (_previewRiggedContainer != null && GodotObject.IsInstanceValid(_previewRiggedContainer))
                    _previewRiggedContainer.Visible = false;
                if (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                    _previewHeroClone.Visible = false;
                RebuildBreakableShatterPreview(enablePreviewIfOff: false);
            }
        }

        private void CleanupBreakablePreviewNodes()
        {
            _isBreakablePreviewActive = false;
            _isDraggingBreakSeedGizmo = false;
            _breakActiveTool = BreakableInteractiveTool.None;
            _cachedCustomPieceSubmeshes.Clear();
            _cachedBreakInputSubmeshes.Clear();
            _cachedBreakIslandMaps.Clear();
            _lastShatterResults.Clear();
            _breakableShardNodes.Clear();
            _breakableSeedNodes.Clear();

            if (_breakableSeedGizmo != null && GodotObject.IsInstanceValid(_breakableSeedGizmo))
            {
                _breakableSeedGizmo.ClearSelection();
                _breakableSeedGizmo.QueueFree();
                _breakableSeedGizmo = null;
            }
            if (_breakableSeedGizmoTarget != null && GodotObject.IsInstanceValid(_breakableSeedGizmoTarget))
            {
                _breakableSeedGizmoTarget.QueueFree();
                _breakableSeedGizmoTarget = null;
            }
            if (_breakablePreviewRoot != null && GodotObject.IsInstanceValid(_breakablePreviewRoot))
            {
                _breakablePreviewRoot.QueueFree();
                _breakablePreviewRoot = null;
            }
            if (_breakableSeedsRoot != null && GodotObject.IsInstanceValid(_breakableSeedsRoot))
            {
                _breakableSeedsRoot.QueueFree();
                _breakableSeedsRoot = null;
            }
        }
    }
}
