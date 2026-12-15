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
        // Phase 2 & 5 Tab 3: Decluttered Segmented Sub-Views (Remap | Physics & Chains | Disable & Prune)
        private Label _lblRemapSyncBadge;
        private Label _lblRemapDiffSummary;
        private CheckBox _chkKeepUnweightedBones;
        private CheckBox _chkPreserveClothingChains;
        private CheckBox _chkPhysicsMasterTab3;
        private Button _btnFilterUnmappedOnly;
        private Button _btnFilterWeightedOnly;
        private Button _btnFilterShowControls;

        // Sub-view navigation (0 = Remap, 1 = Weights, 2 = Physics, 3 = Colliders, 4 = Prune)
        private Button _btnSubTabRemap;
        private Button _btnSubTabWeights;
        private Button _btnSubTabPhysics;
        private Button _btnSubTabColliders;
        private Button _btnSubTabDisable;
        private Control _boxSubViewRemap;
        private Control _boxSubViewWeights;
        private Control _boxSubViewPhysics;
        private Control _boxSubViewColliders;
        private Control _boxSubViewDisable;
        private bool _wasInCollidersSubView;

        // Visual Preset Picker & Macro Controls (Physics Chain Inspector)
        private Button _btnSelectPresetCard;
        private TextureRect _texSelectedPresetIcon;
        private Label _lblSelectedPresetName;
        private Label _lblSelectedPresetTag;
        private PopupPanel _presetPickerPopup;
        private GridContainer _presetPickerGrid;
        private List<BoneChainDef> _presetPickerTargets;
        private HSlider _sliderMacroLooseness;
        private Label _lblValMacroLooseness;
        private HSlider _sliderMacroGravity;
        private Label _lblValMacroGravity;
        private HSlider _sliderMacroDamping;
        private Label _lblValMacroDamping;
        private HSlider _sliderMacroColMargin;
        private Label _lblValMacroColMargin;
        private HSlider _sliderSelTaperPower;
        private Label _lblValTaperPower;

        // Compact Master-Detail Physics Chains Controls
        private VBoxContainer _boxClothingChainsList;
        private Label _lblClothingChainSummary;
        private LineEdit _txtChainSearch;
        private OptionButton _optChainCategoryFilter;
        private BoneChainDef _selectedChain;
        private PanelContainer _boxChainInspector;
        private Label _lblSelectedChainTitle;
        private OptionButton _optSelChainPolicy;
        private OptionButton _optSelChainAnchor;
        private OptionButton _optSelChainSim;
        private readonly Button[] _chainSimSegButtons = new Button[3];
        private Label _lblSelChainSimHint;
        private PanelContainer _boxChainWeightOverrideWarning;
        private Label _lblChainWeightOverrideWarning;
        private Control _boxTab3WeightPaintHost;
        private HFlowContainer _boxTab3WeightBoneChips;
        private Button _btnChainWeightPaintToggle;
        private PanelContainer _boxClothSubdivCard;
        private readonly Button[] _clothSubdivButtons = new Button[3];
        private Label _lblClothSubdivBadge;
        private HSlider _sliderSelStiffRoot;
        private HSlider _sliderSelStiffTip;
        private HSlider _sliderSelColRadius;
        private HSlider _sliderSelStrayRadius;
        private CheckBox _chkSelStrayUnlimited;
        private CheckBox _chkSelPlanarizeBack;
        private CheckBox _chkSelFloorCollision;
        private CheckBox _chkSelOpenSheet;
        private CheckBox _chkSelAnchorFreeRotate;
        private HSlider _sliderSelFriction;
        private Label _lblValFriction;
        private HSlider _sliderSelTwistRelax;
        private Label _lblValTwistRelax;
        private HSlider _sliderSelAngleLimit;
        private Label _lblValAngleLimit;
        private VBoxContainer _boxClothExtrudeSection;
        private CheckBox _chkSelEnableRibbonExtrude;
        private HSlider _sliderSelExtrudeRadius;
        private Label _lblValExtrudeRadius;
        private OptionButton _optSelExtrudeAxis;
        private HSlider _sliderSelExtrudeTwist;
        private Label _lblValExtrudeTwist;
        private Label _lblValStiffRoot;
        private Label _lblValStiffTip;
        private Label _lblValColRadius;
        private Label _lblValStrayRadius;
        private bool _isUpdatingChainInspector;
        private readonly HashSet<string> _collapsedPhysicsGroups = new(StringComparer.OrdinalIgnoreCase);

        // Per-Child Bone Override Editor (inside Chain Inspector)
        private VBoxContainer _boxChainJointList;
        private PanelContainer _boxJointOverrideEditor;
        private Label _lblSelectedJointTitle;
        private CheckBox _chkJointSimulate;
        private HSlider _sliderJointGoal;
        private HSlider _sliderJointDamp;
        private HSlider _sliderJointColRad;
        private CheckBox _chkJointStrayUnlimited;
        private HSlider _sliderJointStray;
        private Label _lblValJointGoal;
        private Label _lblValJointDamp;
        private Label _lblValJointColRad;
        private Label _lblValJointStray;
        private int _selectedChainJointIndex = -1;
        private bool _isUpdatingJointEditor;

        // Physics Stress Test (Look Up / Crouch / Walk Backwards / Deadlock Air Vent)
        private enum VentStressMode { None = 0, MidMap1000 = 1, Endgame1200 = 2 }
        private const float DeadlockPlayerGravityMetersPerSecSq = 800.0f * 0.0254f; // 20.32 m/s² (sv_gravity = 800 in/s²)

        private float _stressHeadPitchDeg = 0f;
        private float _stressCrouchLeanDeg = 0f;
        private float _stressTorsoTwistDeg = 0f;
        private float _stressCurHeadPitchDeg = 0f;
        private float _stressCurCrouchLeanDeg = 0f;
        private float _stressCurTorsoTwistDeg = 0f;
        private bool _stressTorsoTwistLoop = false;
        private float _stressTorsoTwistPhase = 0f;
        private bool _stressBodySpin = false;
        private float _stressBodySpinPhase = 0f;
        private Basis _stressSavedHeroBasis = Basis.Identity;
        private bool _stressHasSavedHeroRot = false;
        private Node3D _stressTrackedHeroClone = null;
        private readonly Dictionary<int, (Quaternion BaseRot, Quaternion WrittenRot)> _stressLastBonePose = new();
        private readonly Dictionary<int, (Vector3 SavedPos, Quaternion SavedRot, bool TouchedPos, bool TouchedRot)> _stressSavedBonePoses = new();
        private OptionButton _optStressMotionMode;
        private VBoxContainer _boxStressVentOptions;
        private bool _stressWalkBackShake = false;
        private bool _stressDeepCrouch = false;
        private bool _stressSideSlide = false;
        private float _stressCurDeepCrouchBlend = 0f;
        private float _stressSideSlideTimer = 0f;
        private float _stressShakePhase = 0f;
        private bool _stressPoseWasActive = false;
        private Vector3 _stressSavedHeroPos = Vector3.Zero;
        private bool _stressHasSavedHeroPos = false;
        private VentStressMode _stressVentMode = VentStressMode.None;
        private int _stressVentDirIndex = 0; // 0=Back+Up (worst case), 1=Fwd+Up, 2=Side+Up, 3=Vertical Burst
        private bool _stressStrictValve1Pass = true;
        private float _stressVentTimer = 0f;
        private HSlider _sliderStressHeadPitch;
        private Label _lblValStressHeadPitch;
        private HSlider _sliderStressCrouchLean;
        private Label _lblValStressCrouchLean;
        private HSlider _sliderStressTorsoTwist;
        private Label _lblValStressTorsoTwist;
        private Button _btnStressTorsoTwistLoop;
        private Button _btnStressBodySpin;
        private Button _btnStressWalkShake;
        private Button _btnStressDeepCrouch;
        private Button _btnStressSideSlide;
        private Button _btnStressVentMid;
        private Button _btnStressVentEndgame;
        private OptionButton _optStressVentDir;
        private CheckBox _chkStressStrictValve;
        private Label _lblStressVentTelemetry;

        // Mesh-Fitted Body Colliders (anti-clipping capsules)
        private readonly List<BodyCollisionCapsuleDef> _bodyCollisionCapsules = new();
        private BodyCollisionCapsuleDef _selectedCollider;
        private VBoxContainer _boxBodyCollidersList;
        private Label _lblBodyCollidersSummary;
        private Button _btnShowCollidersInCard;
        private PanelContainer _boxColliderInspector;
        private Label _lblSelectedColliderTitle;
        private Label _lblSelectedColliderBoneHint;
        private HSlider _sliderColRadiusScale;
        private HSlider _sliderColOffsetX;
        private HSlider _sliderColOffsetY;
        private HSlider _sliderColOffsetZ;
        private HSlider _sliderColRadius0;
        private HSlider _sliderColRadius1;
        private Label _lblValColRadiusScale;
        private Label _lblValColOffsetX;
        private Label _lblValColOffsetY;
        private Label _lblValColOffsetZ;
        private Label _lblValColRadius0;
        private Label _lblValColRadius1;
        private VBoxContainer _boxColCapsuleControls;
        private VBoxContainer _boxColBoxControls;
        private HBoxContainer _rowColParentBone;
        private OptionButton _optColParentBone;
        private HSlider _sliderColBoxW;
        private HSlider _sliderColBoxH;
        private HSlider _sliderColBoxD;
        private Label _lblValColBoxW;
        private Label _lblValColBoxH;
        private Label _lblValColBoxD;
        private HSlider _sliderColRotX;
        private HSlider _sliderColRotY;
        private HSlider _sliderColRotZ;
        private Label _lblValColRotX;
        private Label _lblValColRotY;
        private Label _lblValColRotZ;
        private CheckBox _chkColPlanarizeBack;
        private Button _btnDeleteCustomCol;
        private bool _isUpdatingColliderInspector;

        // Collapsible Add-Clothing-Chain Tool controls + Synthetic Chain Transform Inspector
        private Button _btnToggleAddSynthetic;
        private VBoxContainer _boxAddSyntheticBody;
        private LineEdit _txtNewChainName;
        private OptionButton _optNewChainMesh;
        private OptionButton _optNewChainAnchor;
        private SpinBox _spinNewChainSegs;
        private SpinBox _spinNewChainLen;
        private SpinBox _spinNewChainRadius;
        private HSlider _sliderNewChainStiffRoot;
        private HSlider _sliderNewChainStiffTip;
        private HSlider _sliderNewChainDamping;

        // Synthetic Chain Transform & Placement Inspector + 3D Viewport Floating HUD (reuses Auto-Rig HUD helpers)
        private PanelContainer _syntheticChainViewportHud;
        private Label _lblSynHudTitle;
        private HBoxContainer _boxSynHudJointChips;
        private Button _btnSynHudGizmo;
        private Button _btnSynHudWeightRadius;
        private Button _btnSynHudApplyBind;

        private PanelContainer _boxSynTransformCard;
        private VBoxContainer _boxSynPropsBody;
        private Button _btnSynToggleProps;
        private Button _btnSynEnterEdit3D;
        private Button _btnSynSidebarBind;
        private LineEdit _txtSynChainName;
        private OptionButton _optSynAnchorBone;
        private SpinBox _spinSynPosX;
        private SpinBox _spinSynPosY;
        private SpinBox _spinSynPosZ;
        private SpinBox _spinSynPitch;
        private SpinBox _spinSynYaw;
        private SpinBox _spinSynSegs;
        private SpinBox _spinSynLen;
        private SpinBox _spinSynRadius;
        private OptionButton _optSynTargetMesh;
        private CheckBox _chkSynProtectLimbs;

        // Disable / Prune Skeleton Picker controls
        private LineEdit _txtDisableBoneSearch;
        private OptionButton _optDisableBoneFilter;
        private VBoxContainer _boxSourceBoneDisableList;
        private VBoxContainer _boxDisabledBonesList;
        private Label _lblDisabledBonesEmpty;

        private readonly HashSet<string> _disabledSourceBones = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<BoneChainDef> _boneChains = new();
        private RigAnalysis _lastRigAnalysis;
        private HashSet<int> _lastWeightedSrcBones = new();

        private Control BuildTab3Bones()
        {
            var root = new VBoxContainer
            {
                Name = "3. Bones",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill
            };
            root.AddThemeConstantOverride("separation", 0);

            // Sticky Fixed Secondary Top-Bar (always visible while scrolling sub-views)
            var stickyMargin = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            stickyMargin.AddThemeConstantOverride("margin_left", 10);
            stickyMargin.AddThemeConstantOverride("margin_top", 8);
            stickyMargin.AddThemeConstantOverride("margin_right", 10);
            stickyMargin.AddThemeConstantOverride("margin_bottom", 8);
            root.AddChild(stickyMargin);

            // Flat 5-View Segmented Switcher (Remap | Weights | Physics | Colliders | Prune)
            var segRow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            segRow.AddThemeConstantOverride("h_separation", 6);
            segRow.AddThemeConstantOverride("v_separation", 6);

            Button MakeSubTabBtn(string text, string iconPath, string tip, int viewIdx, bool pressed = false)
            {
                var b = new Button
                {
                    Text = text,
                    ThemeTypeVariation = "ToolbarButton",
                    ToggleMode = true,
                    ButtonPressed = pressed,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    CustomMinimumSize = new Vector2(76, 38),
                    TooltipText = tip
                };
                ImporterStyle.ApplyFontSize(b, ImporterStyle.FontBody);
                SetButtonIcon(b, iconPath, 17);
                b.Pressed += () => SetBonesSubView(viewIdx);
                segRow.AddChild(b);
                return b;
            }

            _btnSubTabRemap = MakeSubTabBtn("Remap", "res://assets/at-icons/bone.svg", "Map imported skeleton bones to Deadlock core skeleton joints.", 0, pressed: true);
            _btnSubTabWeights = MakeSubTabBtn("Weights", "res://assets/at-icons/brush.svg", "Paint and inspect 3D vertex skin weights with heatmap visualization.", 1);
            _btnSubTabPhysics = MakeSubTabBtn("Physics (0)", "res://assets/at-icons/signal_wave.svg", "Choose Valve-backed cloth/hair presets and tune secondary bone chains.", 2);
            _btnSubTabColliders = MakeSubTabBtn("Colliders", "res://assets/at-icons/circle.svg", "Adjust mesh-fitted body collision capsules and custom prop boxes.", 3);
            _btnSubTabDisable = MakeSubTabBtn("Prune (0)", "res://assets/at-icons/scissors.svg", "Search and disable specific source bones or prune unweighted helpers.", 4);
            stickyMargin.AddChild(segRow);
            root.AddChild(new HSeparator());

            var scroll = new ScrollContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            root.AddChild(scroll);

            var margin = new MarginContainer();
            margin.AddThemeConstantOverride("margin_left", 10);
            margin.AddThemeConstantOverride("margin_top", 10);
            margin.AddThemeConstantOverride("margin_right", 10);
            margin.AddThemeConstantOverride("margin_bottom", 12);
            margin.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            scroll.AddChild(margin);

            var vBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            vBox.AddThemeConstantOverride("separation", 10);
            margin.AddChild(vBox);

            // =========================================================
            // SUB-VIEW 0: HUMANOID BONE REMAP
            // =========================================================
            var remapSubBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            remapSubBox.AddThemeConstantOverride("separation", 8);
            _boxSubViewRemap = remapSubBox;
            vBox.AddChild(remapSubBox);

            var (remapCard, remapBody) = CreateInspectorCard("Bone Remapping", "Manual remaps override auto-detection across Pre-Rigged, Landmark, and KNN modes.");
            remapSubBox.AddChild(remapCard);

            var statusRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            statusRow.AddThemeConstantOverride("separation", 8);
            _lblMappingSummary = new Label
            {
                Text = "Mapped: 0 / 0 slots",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            _secondaryLabels.Add(_lblMappingSummary);
            statusRow.AddChild(_lblMappingSummary);

            _lblRemapSyncBadge = new Label
            {
                Text = "Applied",
                HorizontalAlignment = HorizontalAlignment.Right,
                TooltipText = "Indicates whether current bone remap & chain edits match the 3D preview."
            };
            _lblRemapSyncBadge.AddThemeColorOverride("font_color", ThemeManager.GetColor(nameof(ThemePaletteData.SemanticSuccess)));
            statusRow.AddChild(_lblRemapSyncBadge);
            remapBody.AddChild(statusRow);

            _lblRemapDiffSummary = new Label
            {
                Text = "Diff: 0 user overrides | 0 unmapped core",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            ImporterStyle.ApplyHintStyle(_lblRemapDiffSummary);
            _secondaryLabels.Add(_lblRemapDiffSummary);
            remapBody.AddChild(_lblRemapDiffSummary);

            var actionsFlow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            actionsFlow.AddThemeConstantOverride("h_separation", 6);
            actionsFlow.AddThemeConstantOverride("v_separation", 6);

            _btnAutoMapBones = new Button
            {
                Text = "Auto-Map Bones",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(124, 30),
                TooltipText = "Re-runs HumanoidBoneMapper + RigBoneClassifier across all core slots."
            };
            SetButtonIcon(_btnAutoMapBones, "res://assets/at-icons/sparkles.svg", 16);
            _btnAutoMapBones.Pressed += OnAutoMapBonesPressed;
            actionsFlow.AddChild(_btnAutoMapBones);

            _btnMirrorBones = new Button
            {
                Text = "Mirror L <-> R",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(114, 30),
                TooltipText = "Mirrors mapped Left limb/finger assignments to Right source bones (or vice versa)."
            };
            SetButtonIcon(_btnMirrorBones, "res://assets/at-icons/mirror_horizontally.svg", 16);
            _btnMirrorBones.Pressed += OnMirrorBonesPressed;
            actionsFlow.AddChild(_btnMirrorBones);

            var btnRemapMarkPhysics = new Button
            {
                Text = "+ Mark Bone as Physics",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(150, 30),
                TooltipText = "Search and mark any existing source bone (and its child chain) as a live physics/jiggle chain."
            };
            SetButtonIcon(btnRemapMarkPhysics, "res://assets/at-icons/bone.svg", 15);
            btnRemapMarkPhysics.Pressed += () =>
            {
                OpenSourceBonePickerPopup(
                    "Mark Existing Bone (+ Children) as Physics",
                    _selectedViewportBoneName ?? "",
                    (pickedBone) => PromoteExistingSourceBoneToPhysicsChain(pickedBone),
                    allowClear: false);
            };
            actionsFlow.AddChild(btnRemapMarkPhysics);

            _btnClearUnmatchedBones = new Button
            {
                Text = "Clear Unmatched",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(122, 30),
                TooltipText = "Clears duplicate conflicts and restores auto-detected assignments."
            };
            SetButtonIcon(_btnClearUnmatchedBones, "res://assets/at-icons/eraser.svg", 16);
            _btnClearUnmatchedBones.Pressed += OnClearUnmatchedBonesPressed;
            actionsFlow.AddChild(_btnClearUnmatchedBones);
            remapBody.AddChild(actionsFlow);

            var searchHBox = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            searchHBox.AddThemeConstantOverride("separation", 6);
            _txtBoneSearch = new LineEdit
            {
                PlaceholderText = "Search target or source bone...",
                ClearButtonEnabled = true,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TooltipText = "Filter bone mapping slots by target slot name, canonical name, or mapped source bone."
            };
            _txtBoneSearch.TextChanged += (_) => ApplyBoneMappingFilter();
            searchHBox.AddChild(_txtBoneSearch);

            _btnFilterIssuesOnly = new Button
            {
                Text = "Only mismatches",
                ThemeTypeVariation = "ToolbarButton",
                ToggleMode = true,
                ButtonPressed = false,
                CustomMinimumSize = new Vector2(130, 34),
                TooltipText = "Show only duplicate conflicts, mismatches, or missing core bones."
            };
            SetButtonIcon(_btnFilterIssuesOnly, "res://assets/at-icons/filter.svg", 16);
            _btnFilterIssuesOnly.Toggled += (_) => ApplyBoneMappingFilter();
            searchHBox.AddChild(_btnFilterIssuesOnly);
            remapBody.AddChild(searchHBox);

            var filterRow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            filterRow.AddThemeConstantOverride("h_separation", 6);
            filterRow.AddThemeConstantOverride("v_separation", 4);
            _btnFilterUnmappedOnly = new Button { Text = "Unmapped Only", ThemeTypeVariation = "ToolbarButton", ToggleMode = true, CustomMinimumSize = new Vector2(104, 26) };
            _btnFilterWeightedOnly = new Button { Text = "Has Weights Only", ThemeTypeVariation = "ToolbarButton", ToggleMode = true, CustomMinimumSize = new Vector2(114, 26) };
            _btnFilterShowControls = new Button { Text = "Show Controls", ThemeTypeVariation = "ToolbarButton", ToggleMode = true, CustomMinimumSize = new Vector2(102, 26) };
            _btnFilterUnmappedOnly.Toggled += (_) => ApplyBoneMappingFilter();
            _btnFilterWeightedOnly.Toggled += (_) => ApplyBoneMappingFilter();
            _btnFilterShowControls.Toggled += (_) => AnalyzeModelRigStatus();
            filterRow.AddChild(_btnFilterUnmappedOnly);
            filterRow.AddChild(_btnFilterWeightedOnly);
            filterRow.AddChild(_btnFilterShowControls);
            remapBody.AddChild(filterRow);

            _boxPreRiggedMapping = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = true };
            _boxPreRiggedMapping.AddThemeConstantOverride("separation", 8);
            _boxBoneMappingContainer = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _boxBoneMappingContainer.AddThemeConstantOverride("separation", 8);
            _boxPreRiggedMapping.AddChild(_boxBoneMappingContainer);
            remapSubBox.AddChild(_boxPreRiggedMapping);

            // =========================================================
            // SUB-VIEW 1: DEDICATED WEIGHT PAINT WORKSPACE
            // =========================================================
            var weightsSubBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            weightsSubBox.AddThemeConstantOverride("separation", 8);
            _boxSubViewWeights = weightsSubBox;
            vBox.AddChild(weightsSubBox);

            var (weightCard, weightBody) = CreateInspectorCard("3D Weight Paint & Heatmap", "Pick any core or chain bone below to inspect and paint skin weights cleanly.");
            weightsSubBox.AddChild(weightCard);

            var tab3WeightHost = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = true };
            tab3WeightHost.AddThemeConstantOverride("separation", 8);
            _boxTab3WeightPaintHost = tab3WeightHost;
            var quickLinksLbl = new Label { Text = "Quick-Pick Chain / Anchor Bones:", AutowrapMode = TextServer.AutowrapMode.WordSmart };
            ImporterStyle.ApplyHintStyle(quickLinksLbl);
            _secondaryLabels.Add(quickLinksLbl);
            tab3WeightHost.AddChild(quickLinksLbl);
            _boxTab3WeightBoneChips = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _boxTab3WeightBoneChips.AddThemeConstantOverride("h_separation", 6);
            _boxTab3WeightBoneChips.AddThemeConstantOverride("v_separation", 4);
            tab3WeightHost.AddChild(_boxTab3WeightBoneChips);
            weightBody.AddChild(tab3WeightHost);

            // =========================================================
            // SUB-VIEW 2: PHYSICS & VALVE PRESETS
            // =========================================================
            var physSubBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            physSubBox.AddThemeConstantOverride("separation", 10);
            _boxSubViewPhysics = physSubBox;
            vBox.AddChild(physSubBox);

            var chainsPane = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = true };
            chainsPane.AddThemeConstantOverride("separation", 8);
            physSubBox.AddChild(chainsPane);

            var (chainCard, chainBody) = CreateInspectorCard("Physics & Valve Presets", "Pick a chain or group preset below. Use Stress Test in the 3D viewport toolbar to preview extreme poses.");
            chainsPane.AddChild(chainCard);

            _chkPhysicsMasterTab3 = new CheckBox
            {
                Text = "Enable Custom Physics Simulation (All Chains)",
                ButtonPressed = true,
                TooltipText = "Master switch for all custom hair/cloth physics simulation in viewport & export."
            };
            _chkPhysicsMasterTab3.Toggled += (on) =>
            {
                if (_chkEnableCustomPhysics != null && _chkEnableCustomPhysics.ButtonPressed != on)
                    _chkEnableCustomPhysics.SetPressedNoSignal(on);
                UpdateRigPhysicsLinkText();
                MarkRemapStaleAndRefresh();
                RefreshClothingChainsPanel();
            };
            chainBody.AddChild(_chkPhysicsMasterTab3);

            _chkPreserveClothingChains = new CheckBox
            {
                Text = "Auto-preserve multi-bone cloth & hair chains on load",
                ButtonPressed = true,
                TooltipText = "When checked, multi-bone hair/skirt/cape chains default to Jiggle Physics (1-bone bangs stay locked to head)."
            };
            _chkPreserveClothingChains.Toggled += (_) => MarkRemapStaleAndRefresh();
            chainBody.AddChild(_chkPreserveClothingChains);

            _lblClothingChainSummary = new Label { Text = "No extra clothing/accessory chains detected.", AutowrapMode = TextServer.AutowrapMode.WordSmart };
            ImporterStyle.ApplyHintStyle(_lblClothingChainSummary);
            _secondaryLabels.Add(_lblClothingChainSummary);
            chainBody.AddChild(_lblClothingChainSummary);

            // Filter & Bulk Action Bar
            var chainFilterRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            chainFilterRow.AddThemeConstantOverride("separation", 6);
            _txtChainSearch = new LineEdit { PlaceholderText = "Search chains (hair, skirt, ribbon)...", ClearButtonEnabled = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _txtChainSearch.TextChanged += (_) => RefreshClothingChainsPanel();
            chainFilterRow.AddChild(_txtChainSearch);

            _optChainCategoryFilter = new OptionButton { CustomMinimumSize = new Vector2(115, 28) };
            ConfigureOptionButton(_optChainCategoryFilter, 115);
            _optChainCategoryFilter.AddItem("All Categories", 0);
            _optChainCategoryFilter.AddItem("Hair", 1);
            _optChainCategoryFilter.AddItem("Cloth & Skirt", 2);
            _optChainCategoryFilter.AddItem("Accessories", 3);
            _optChainCategoryFilter.ItemSelected += (_) => RefreshClothingChainsPanel();
            chainFilterRow.AddChild(_optChainCategoryFilter);
            chainBody.AddChild(chainFilterRow);

            var bulkPhysRow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            bulkPhysRow.AddThemeConstantOverride("h_separation", 6);
            bulkPhysRow.AddThemeConstantOverride("v_separation", 4);

            void AddBulkChainBtn(string txt, string tip, Action action)
            {
                var b = new Button { Text = txt, ThemeTypeVariation = "ToolbarButton", CustomMinimumSize = new Vector2(82, 26), TooltipText = tip };
                b.Pressed += () => { action(); MarkRemapStaleAndRefresh(); RefreshClothingChainsPanel(); };
                bulkPhysRow.AddChild(b);
            }
            AddBulkChainBtn("Auto-Detect Presets", "Automatically assign Valve-backed physics presets (Silver, Yamato, Geist, Wraith, Venator, Celeste, etc.) to each chain", () =>
            {
                RigBoneClassifier.ApplyRecommendedPhysicsModes(_boneChains, _chkPhysicsMasterTab3?.ButtonPressed ?? true, resetTuningValues: true);
            });
            AddBulkChainBtn("Physics All", "Enable physics simulation on all visible chains", () => ApplyPolicyToFilteredChains(ChainPolicy.PreservePhysicsChain));
            AddBulkChainBtn("Static All", "Merge all visible chains statically onto their anchor bones", () => ApplyPolicyToFilteredChains(ChainPolicy.CollapseToNearestCore));
            AddBulkChainBtn("Freeze Hair", "Lock all hair chains static to head while keeping cloth physics", () =>
            {
                foreach (var c in _boneChains)
                    if (c.Name.Contains("hair", StringComparison.OrdinalIgnoreCase) || c.RootSourceBone.Contains("hair", StringComparison.OrdinalIgnoreCase))
                        c.Policy = ChainPolicy.CollapseToNearestCore;
            });

            // Integrated "+ Add Cloth Chain ▾" menu button directly in the Physics toolbar
            var btnAddClothMenu = new MenuButton
            {
                Text = "+ Add Cloth Chain ▾",
                ThemeTypeVariation = "ImporterPrimaryButton",
                Flat = false,
                CustomMinimumSize = new Vector2(146, 26),
                TooltipText = "Add a new synthetic cloth or hair bone chain directly to this hero and edit its joints freely in 3D."
            };
            ImporterStyle.ApplyFontSize(btnAddClothMenu, ImporterStyle.FontHint);
            var addClothPopup = btnAddClothMenu.GetPopup();
            addClothPopup.AddItem("Front Bangs (Head)", 0);
            addClothPopup.AddItem("Back Hair / Ponytail (Head)", 1);
            addClothPopup.AddItem("Side Hair L (Head)", 2);
            addClothPopup.AddItem("Ears / Stiff Appendage (Head)", 7);
            addClothPopup.AddItem("Cape / Cloak (Chest)", 3);
            addClothPopup.AddItem("Skirt Flap (Pelvis)", 4);
            addClothPopup.AddSeparator();
            addClothPopup.AddItem("Custom Chain (Any Bone)...", 5);
            addClothPopup.AddItem("Mark Existing Model Bone as Physics...", 6);
            addClothPopup.IdPressed += (id) =>
            {
                switch (id)
                {
                    case 0: SpawnSyntheticChainTemplate("hair_front", "head", new Vector3(0f, 0.06f, 0.14f), new Vector3(0f, -0.94f, 0.34f), 0.24f, 0.10f, 3, PhysicsPresetCatalog.ShortHairBangsId); break;
                    case 1: SpawnSyntheticChainTemplate("hair_back", "head", new Vector3(0f, 0.04f, -0.15f), new Vector3(0f, -0.92f, -0.38f), 0.42f, 0.13f, 4, PhysicsPresetCatalog.MediumHairId); break;
                    case 2: SpawnSyntheticChainTemplate("hair_side_L", "head", new Vector3(0.14f, 0.04f, 0.02f), new Vector3(0.24f, -0.97f, 0.0f), 0.32f, 0.11f, 3, PhysicsPresetCatalog.MediumHairId); break;
                    case 7: SpawnSyntheticChainTemplate("ear_L", "head", new Vector3(0.08f, 0.14f, 0.01f), new Vector3(0.25f, 0.96f, -0.10f), 0.28f, 0.10f, 4, PhysicsPresetCatalog.EarsStiffAppendageId); break;
                    case 3: SpawnSyntheticChainTemplate("cape_center", "spine_3", new Vector3(0f, 0.08f, -0.18f), new Vector3(0f, -0.94f, -0.34f), 0.72f, 0.18f, 5, PhysicsPresetCatalog.CapeCloakId); break;
                    case 4: SpawnSyntheticChainTemplate("skirt_back", "pelvis", new Vector3(0f, -0.02f, -0.16f), new Vector3(0f, -0.95f, -0.30f), 0.48f, 0.15f, 4, PhysicsPresetCatalog.HeavySkirtDressId); break;
                    case 6:
                        OpenSourceBonePickerPopup(
                            "Mark Existing Bone (+ Children) as Physics",
                            _selectedViewportBoneName ?? "",
                            (pickedBone) => PromoteExistingSourceBoneToPhysicsChain(pickedBone),
                            allowClear: false);
                        break;
                    default:
                    {
                        string anchor = (!string.IsNullOrEmpty(_selectedViewportBoneName) && _previewHeroSkeleton != null && _previewHeroSkeleton.FindBone(_selectedViewportBoneName) >= 0)
                            ? _selectedViewportBoneName
                            : "spine_3";
                        SpawnSyntheticChainTemplate("cloth_chain", anchor, new Vector3(0f, 0.04f, -0.14f), new Vector3(0f, -1f, 0f), 0.45f, 0.14f, 4, PhysicsPresetCatalog.CapeCloakId);
                        break;
                    }
                }
            };
            bulkPhysRow.AddChild(btnAddClothMenu);

            var btnMarkExistingPhys = new Button
            {
                Text = "+ Mark Bone as Physics",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(148, 26),
                TooltipText = "Pick any existing bone from your imported model (and its child chain) to turn it into a live physics/jiggle chain."
            };
            ImporterStyle.ApplyFontSize(btnMarkExistingPhys, ImporterStyle.FontHint);
            btnMarkExistingPhys.Pressed += () =>
            {
                OpenSourceBonePickerPopup(
                    "Mark Existing Bone (+ Children) as Physics",
                    _selectedViewportBoneName ?? "",
                    (pickedBone) => PromoteExistingSourceBoneToPhysicsChain(pickedBone),
                    allowClear: false);
            };
            bulkPhysRow.AddChild(btnMarkExistingPhys);
            chainBody.AddChild(bulkPhysRow);

            // Compact Scrollable Chain List (bounded height so inspector stays visible!)
            var chainListScroll = new ScrollContainer
            {
                CustomMinimumSize = new Vector2(0, 210),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            _boxClothingChainsList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _boxClothingChainsList.AddThemeConstantOverride("separation", 4);
            chainListScroll.AddChild(_boxClothingChainsList);
            chainBody.AddChild(chainListScroll);

            // Single Shared Chain Inspector Drawer (Clean Preset-First + 4 Macro Sliders + Collapsed Advanced)
            _boxChainInspector = new PanelContainer { ThemeTypeVariation = "CardPanel", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            var inspBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            inspBox.AddThemeConstantOverride("separation", 8);
            _boxChainInspector.AddChild(inspBox);

            _lblSelectedChainTitle = new Label { Text = "Selected Chain: --" };
            ImporterStyle.ApplyFontSize(_lblSelectedChainTitle, ImporterStyle.FontBody);
            _accentLabels.Add(_lblSelectedChainTitle);
            inspBox.AddChild(_lblSelectedChainTitle);

            // Dedicated Bone Chain Transform & Placement Inspector (shown when a Synthetic chain is selected)
            _boxSynTransformCard = BuildSyntheticChainTransformInspector();
            _boxSynTransformCard.Visible = false;
            inspBox.AddChild(_boxSynTransformCard);

            // Clean section header above the primary Physics Preset selector button
            var lblPresetSection = new Label
            {
                Text = "PHYSICS PRESET",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            ImporterStyle.ApplyFontSize(lblPresetSection, ImporterStyle.FontHint);
            lblPresetSection.AddThemeColorOverride("font_color", PlaygroundThemeHelper.Parchment);
            _accentLabels.Add(lblPresetSection);
            inspBox.AddChild(lblPresetSection);

            // Prominent Hero Physics Preset Selector Card (centered icon, title, tag & action pill)
            _btnSelectPresetCard = new Button
            {
                ThemeTypeVariation = "ImporterPrimaryButton",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 162),
                ClipContents = true,
                TooltipText = "Click to open the Valve-backed Deadlock physics preset gallery (choose Single Chain or Active Group)."
            };
            var presetCardNormal = new StyleBoxFlat
            {
                BgColor = new Color(0.11f, 0.16f, 0.14f, 0.96f),
                BorderColor = new Color(0.76f, 0.67f, 0.46f, 0.78f),
                BorderWidthLeft = 2,
                BorderWidthRight = 2,
                BorderWidthTop = 2,
                BorderWidthBottom = 2,
                CornerRadiusTopLeft = 10,
                CornerRadiusTopRight = 10,
                CornerRadiusBottomLeft = 10,
                CornerRadiusBottomRight = 10,
                ShadowColor = new Color(0f, 0f, 0f, 0.32f),
                ShadowSize = 6
            };
            var presetCardHover = (StyleBoxFlat)presetCardNormal.Duplicate();
            presetCardHover.BgColor = new Color(0.15f, 0.22f, 0.19f, 0.98f);
            presetCardHover.BorderColor = PlaygroundThemeHelper.Parchment;
            var presetCardPressed = (StyleBoxFlat)presetCardNormal.Duplicate();
            presetCardPressed.BgColor = new Color(0.09f, 0.13f, 0.12f, 0.98f);
            _btnSelectPresetCard.AddThemeStyleboxOverride("normal", presetCardNormal);
            _btnSelectPresetCard.AddThemeStyleboxOverride("hover", presetCardHover);
            _btnSelectPresetCard.AddThemeStyleboxOverride("pressed", presetCardPressed);
            _btnSelectPresetCard.AddThemeStyleboxOverride("focus", presetCardHover);

            var presetBtnPad = new MarginContainer
            {
                LayoutMode = 1,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            presetBtnPad.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            presetBtnPad.AddThemeConstantOverride("margin_left", 14);
            presetBtnPad.AddThemeConstantOverride("margin_right", 14);
            presetBtnPad.AddThemeConstantOverride("margin_top", 12);
            presetBtnPad.AddThemeConstantOverride("margin_bottom", 12);
            _btnSelectPresetCard.AddChild(presetBtnPad);

            var presetBtnCol = new VBoxContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                Alignment = BoxContainer.AlignmentMode.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            presetBtnCol.AddThemeConstantOverride("separation", 4);
            presetBtnPad.AddChild(presetBtnCol);

            var thumbFrameStyle = new StyleBoxFlat
            {
                BgColor = new Color(0.07f, 0.09f, 0.08f, 0.94f),
                BorderColor = new Color(0.76f, 0.67f, 0.46f, 0.45f),
                BorderWidthLeft = 1,
                BorderWidthRight = 1,
                BorderWidthTop = 1,
                BorderWidthBottom = 1,
                CornerRadiusTopLeft = 8,
                CornerRadiusTopRight = 8,
                CornerRadiusBottomLeft = 8,
                CornerRadiusBottomRight = 8
            };
            var presetThumbFrame = new PanelContainer
            {
                CustomMinimumSize = new Vector2(52, 52),
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            presetThumbFrame.AddThemeStyleboxOverride("panel", thumbFrameStyle);
            _texSelectedPresetIcon = new TextureRect
            {
                CustomMinimumSize = new Vector2(42, 42),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps,
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            presetThumbFrame.AddChild(_texSelectedPresetIcon);
            presetBtnCol.AddChild(presetThumbFrame);

            _lblSelectedPresetName = new Label
            {
                Text = "Custom (Manual Tuning)",
                HorizontalAlignment = HorizontalAlignment.Center,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            ImporterStyle.ApplyFontSize(_lblSelectedPresetName, 15);
            _lblSelectedPresetName.AddThemeColorOverride("font_color", PlaygroundThemeHelper.Parchment);
            _accentLabels.Add(_lblSelectedPresetName);
            presetBtnCol.AddChild(_lblSelectedPresetName);

            _lblSelectedPresetTag = new Label
            {
                Text = "Select a Valve-calibrated Deadlock preset",
                HorizontalAlignment = HorizontalAlignment.Center,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                AutowrapMode = TextServer.AutowrapMode.Off,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            ImporterStyle.ApplyHintStyle(_lblSelectedPresetTag, wrap: false);
            _secondaryLabels.Add(_lblSelectedPresetTag);
            presetBtnCol.AddChild(_lblSelectedPresetTag);

            var chevPillStyle = new StyleBoxFlat
            {
                BgColor = new Color(0.76f, 0.67f, 0.46f, 0.14f),
                BorderColor = new Color(0.76f, 0.67f, 0.46f, 0.42f),
                BorderWidthLeft = 1,
                BorderWidthRight = 1,
                BorderWidthTop = 1,
                BorderWidthBottom = 1,
                CornerRadiusTopLeft = 10,
                CornerRadiusTopRight = 10,
                CornerRadiusBottomLeft = 10,
                CornerRadiusBottomRight = 10,
                ContentMarginLeft = 12,
                ContentMarginRight = 12,
                ContentMarginTop = 2,
                ContentMarginBottom = 2
            };
            var chevPillMargin = new MarginContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            chevPillMargin.AddThemeConstantOverride("margin_top", 4);
            var chevPill = new PanelContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            chevPill.AddThemeStyleboxOverride("panel", chevPillStyle);
            var lblPresetChev = new Label
            {
                Text = "Click to Change Preset ▾",
                HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            ImporterStyle.ApplyFontSize(lblPresetChev, ImporterStyle.FontHint);
            lblPresetChev.AddThemeColorOverride("font_color", PlaygroundThemeHelper.Parchment);
            chevPill.AddChild(lblPresetChev);
            chevPillMargin.AddChild(chevPill);
            presetBtnCol.AddChild(chevPillMargin);

            _btnSelectPresetCard.Pressed += () =>
            {
                if (_selectedChain != null)
                {
                    var groupTargets = GetSiblingGroupChains(_selectedChain);
                    OpenPhysicsPresetPicker(groupTargets, _btnSelectPresetCard, primarySingleTarget: _selectedChain);
                }
            };
            inspBox.AddChild(_btnSelectPresetCard);

            // Prominent Cloth Mesh Subdivision Card (Yamato / Geist / Cloak dense grid mode — always visible for ProxyCloth)
            _boxClothSubdivCard = new PanelContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                Visible = false
            };
            var subCardStyle = new StyleBoxFlat
            {
                BgColor = new Color(0.11f, 0.14f, 0.17f, 0.94f),
                BorderColor = new Color(0.76f, 0.67f, 0.46f, 0.65f),
                BorderWidthLeft = 2,
                BorderWidthRight = 2,
                BorderWidthTop = 2,
                BorderWidthBottom = 2,
                CornerRadiusTopLeft = 8,
                CornerRadiusTopRight = 8,
                CornerRadiusBottomLeft = 8,
                CornerRadiusBottomRight = 8,
                ContentMarginLeft = 10,
                ContentMarginRight = 10,
                ContentMarginTop = 8,
                ContentMarginBottom = 8
            };
            _boxClothSubdivCard.AddThemeStyleboxOverride("panel", subCardStyle);
            var subCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            subCol.AddThemeConstantOverride("separation", 6);
            _boxClothSubdivCard.AddChild(subCol);

            var subHdrRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            subHdrRow.AddThemeConstantOverride("separation", 6);
            var lblSubHdr = new Label
            {
                Text = "CLOTH MESH SUBDIVISION",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            ImporterStyle.ApplyFontSize(lblSubHdr, ImporterStyle.FontHint);
            lblSubHdr.AddThemeColorOverride("font_color", PlaygroundThemeHelper.Parchment);
            _accentLabels.Add(lblSubHdr);
            subHdrRow.AddChild(lblSubHdr);

            _lblClothSubdivBadge = new Label
            {
                Text = "1× Original",
                HorizontalAlignment = HorizontalAlignment.Right
            };
            ImporterStyle.ApplyFontSize(_lblClothSubdivBadge, ImporterStyle.FontHint);
            _lblClothSubdivBadge.AddThemeColorOverride("font_color", ThemeManager.GetColor(nameof(ThemePaletteData.SemanticSuccess)));
            subHdrRow.AddChild(_lblClothSubdivBadge);
            subCol.AddChild(subHdrRow);

            var subBtnRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            subBtnRow.AddThemeConstantOverride("separation", 6);
            (string lbl, int lvl, string tip)[] subOpts =
            {
                ("1× Original", 1, "Use the model's original sparse cloth bones without subdivision."),
                ("2× Medium", 2, "Subdivide this cloth group 2× around & down, snapped to the cloth mesh surface (recommended for skirts, dresses, capes & cloaks)."),
                ("3× High (Yamato)", 3, "High-density cloth grid (up to 24×9) matching Valve's Yamato / Lady Geist smoothness. Eliminates chord-clipping across knees & torso.")
            };
            for (int si = 0; si < subOpts.Length; si++)
            {
                var (sLbl, sLvl, sTip) = subOpts[si];
                var bSub = new Button
                {
                    Text = sLbl,
                    ToggleMode = true,
                    ThemeTypeVariation = "ToolbarButton",
                    CustomMinimumSize = new Vector2(0, 32),
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    TooltipText = sTip
                };
                ImporterStyle.ApplyFontSize(bSub, ImporterStyle.FontHint);
                bSub.Pressed += () => OnClothSubdivisionLevelSelected(sLvl);
                _clothSubdivButtons[si] = bSub;
                subBtnRow.AddChild(bSub);
            }
            subCol.AddChild(subBtnRow);

            var lblSubHint = new Label
            {
                Text = "Auto-subdivides skirts, dresses, capes & cloaks onto a dense surface grid. Works on single-mesh models using existing chain weights (body & leg vertices are untouched).",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            ImporterStyle.ApplyHintStyle(lblSubHint);
            _secondaryLabels.Add(lblSubHint);
            subCol.AddChild(lblSubHint);

            inspBox.AddChild(_boxClothSubdivCard);

            // Contextual warning when an original (non-synthetic) chain is enabled for physics while
            // saved Weight Paint overrides exist with 0% weight for its bones (so the chain looks static).
            _boxChainWeightOverrideWarning = new PanelContainer
            {
                ThemeTypeVariation = "InspectorSectionPanel",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                Visible = false
            };
            var warnPad = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            warnPad.AddThemeConstantOverride("margin_left", 8);
            warnPad.AddThemeConstantOverride("margin_right", 8);
            warnPad.AddThemeConstantOverride("margin_top", 6);
            warnPad.AddThemeConstantOverride("margin_bottom", 6);
            var warnCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            warnCol.AddThemeConstantOverride("separation", 6);
            _lblChainWeightOverrideWarning = new Label
            {
                Text = "⚠ Saved Weight Paint overrides contain 0% weight for this original bone chain, so it will appear static. Paint weights onto its bones or reset Weight Paint overrides to restore the original model's weights.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            ImporterStyle.ApplyFontSize(_lblChainWeightOverrideWarning, ImporterStyle.FontHint);
            _lblChainWeightOverrideWarning.AddThemeColorOverride("font_color", new Color(1.0f, 0.78f, 0.32f));
            warnCol.AddChild(_lblChainWeightOverrideWarning);

            var warnBtnRow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            warnBtnRow.AddThemeConstantOverride("h_separation", 6);
            warnBtnRow.AddThemeConstantOverride("v_separation", 4);
            var btnWarnPaint = new Button
            {
                Text = "Paint Chain Weights",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(128, 26)
            };
            btnWarnPaint.Pressed += () =>
            {
                if (_btnChainWeightPaintToggle != null)
                    _btnChainWeightPaintToggle.ButtonPressed = true;
            };
            var btnWarnReset = new Button
            {
                Text = "Reset Weight Overrides",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(148, 26),
                TooltipText = "Clears saved Weight Paint overrides across all surfaces and restores the model's original .glb bone weights."
            };
            btnWarnReset.Pressed += () =>
            {
                _customSkinOverrides.Clear();
                _baselineSkinOverrides.Clear();
                UpdatePaintOverrideLabel();
                UpdateChainWeightOverrideWarningUI();
                MarkRemapStaleAndRefresh();
                if (ImporterMemoryGuard.LightMode) TriggerRealtimeRigUpdate();
                SetBottomStatus("Cleared saved Weight Paint overrides — original model bone weights restored.", StatusTone.Success);
            };
            warnBtnRow.AddChild(btnWarnPaint);
            warnBtnRow.AddChild(btnWarnReset);
            warnCol.AddChild(warnBtnRow);
            warnPad.AddChild(warnCol);
            _boxChainWeightOverrideWarning.AddChild(warnPad);
            inspBox.AddChild(_boxChainWeightOverrideWarning);

            // Quick Action Row: Apply to Siblings | Paint Weights -> | Pin Root Rigid
            var topQuickRow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            topQuickRow.AddThemeConstantOverride("h_separation", 6);
            topQuickRow.AddThemeConstantOverride("v_separation", 6);

            var btnApplySiblings = new Button
            {
                Text = "Apply to Siblings",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(120, 32),
                TooltipText = "Copy this preset & tuning to all sibling chains in the same garment group (e.g. all Back Hair or all Skirt strands)."
            };
            SetButtonIcon(btnApplySiblings, "res://assets/at-icons/duplicate.svg", 15);
            btnApplySiblings.Pressed += ApplySelectedChainToSiblingGroup;
            topQuickRow.AddChild(btnApplySiblings);

            _btnChainWeightPaintToggle = new Button
            {
                Text = "Paint Weights →",
                CustomMinimumSize = new Vector2(128, 32),
                ThemeTypeVariation = "ToolbarButton",
                TooltipText = "Jump directly to the dedicated Weights tab with this chain's bone selected."
            };
            SetButtonIcon(_btnChainWeightPaintToggle, "res://assets/at-icons/brush.svg", 15);
            _btnChainWeightPaintToggle.Pressed += () =>
            {
                if (_selectedChain == null) return;
                string boneToInspect = _selectedChain.AppendedHeroBoneNames?.FirstOrDefault() ?? _selectedChain.RootSourceBone;
                InspectWeightsForBone(boneToInspect);
            };
            topQuickRow.AddChild(_btnChainWeightPaintToggle);

            var btnPinCollar = new Button
            {
                Text = "Pin Root Rigid",
                CustomMinimumSize = new Vector2(108, 32),
                ThemeTypeVariation = "ToolbarButton",
                TooltipText = "Pins the root/collar bone rigidly (Simulate = false) across sibling chains so capes/skirts don't crease at the seam."
            };
            btnPinCollar.Pressed += OnPinCollarRootRigidPressed;
            topQuickRow.AddChild(btnPinCollar);
            inspBox.AddChild(topQuickRow);

            // 4 Intuitive Macro Sliders (Always Visible)
            var macroStack = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            macroStack.AddThemeConstantOverride("separation", 6);

            (_sliderMacroLooseness, _lblValMacroLooseness) = AddExplainedSlider(
                macroStack,
                "Looseness / Flow",
                "0% = firmer hold to animated pose, 50% = exact Valve preset, 100% = looser / freer drape.",
                0.0, 1.0, 0.02, "F2",
                (v) =>
                {
                    if (_lblValMacroLooseness != null) _lblValMacroLooseness.Text = $"{v * 100.0:F0}%";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        if (string.Equals(_selectedChain.PresetId, PhysicsPresetCatalog.CustomId, StringComparison.OrdinalIgnoreCase))
                        {
                            // For Custom chains, gently scale stiffness inversely with looseness delta
                            float oldL = _selectedChain.MacroLooseness;
                            float delta = (float)v - oldL;
                            _selectedChain.MacroLooseness = (float)v;
                            _selectedChain.StiffnessRoot = Mathf.Clamp(_selectedChain.StiffnessRoot - delta * 0.6f, 0.02f, 0.98f);
                            _selectedChain.StiffnessTip = Mathf.Clamp(_selectedChain.StiffnessTip - delta * 0.4f, 0.0f, _selectedChain.StiffnessRoot);
                        }
                        else
                        {
                            PhysicsPresetCatalog.ApplyMacrosToChain(_selectedChain, (float)v, _selectedChain.Gravity, _selectedChain.Damping, _selectedChain.MacroCollisionScale);
                        }
                        SyncAdvancedSlidersFromSelectedChain();
                        ApplyChainParamsLiveToDriver();
                    }
                });

            (_sliderMacroGravity, _lblValMacroGravity) = AddExplainedSlider(
                macroStack,
                "Weight / Gravity",
                "Downward pull (1.0× = standard 360 in/s², 3.0× = heavy Yamato kimono/skirt).",
                0.0, 3.5, 0.05, "F2",
                (v) =>
                {
                    if (_lblValMacroGravity != null) _lblValMacroGravity.Text = $"{v:F2}×";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        _selectedChain.Gravity = (float)v;
                        SyncAdvancedSlidersFromSelectedChain();
                        ApplyChainParamsLiveToDriver();
                    }
                });

            (_sliderMacroDamping, _lblValMacroDamping) = AddExplainedSlider(
                macroStack,
                "Damping / Calmness",
                "0% = lively Valve default (0 air drag), higher values calm whipping & oscillation.",
                0.0, 1.0, 0.02, "F2",
                (v) =>
                {
                    if (_lblValMacroDamping != null) _lblValMacroDamping.Text = $"{v * 100.0:F0}%";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        _selectedChain.Damping = (float)v;
                        SyncAdvancedSlidersFromSelectedChain();
                        ApplyChainParamsLiveToDriver();
                    }
                });

            (_sliderMacroColMargin, _lblValMacroColMargin) = AddExplainedSlider(
                macroStack,
                "Collision Margin",
                "Scales the chain's Source 2 cloth_collision_radius$0 sphere radius (1.0× = exact Valve preset, up to 8.0 in).",
                0.25, 2.50, 0.05, "F2",
                (v) =>
                {
                    if (_lblValMacroColMargin != null) _lblValMacroColMargin.Text = $"{v:F2}×";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        if (string.Equals(_selectedChain.PresetId, PhysicsPresetCatalog.CustomId, StringComparison.OrdinalIgnoreCase))
                        {
                            float ratio = _selectedChain.MacroCollisionScale > 0.05f ? (float)v / _selectedChain.MacroCollisionScale : 1f;
                            _selectedChain.MacroCollisionScale = (float)v;
                            _selectedChain.CollisionRadiusTipInches = Mathf.Clamp(_selectedChain.CollisionRadiusTipInches * ratio, 0.1f, 8.0f);
                        }
                        else
                        {
                            PhysicsPresetCatalog.ApplyMacrosToChain(_selectedChain, _selectedChain.MacroLooseness, _selectedChain.Gravity, _selectedChain.Damping, (float)v);
                        }
                        SyncAdvancedSlidersFromSelectedChain();
                        ApplyChainParamsLiveToDriver();
                        if (_showColliders) RedrawColliderWireframe();
                    }
                });
            inspBox.AddChild(macroStack);

            // Collapsed Advanced Tuning Foldout (all low-level CSDK13 & Per-Joint controls tucked cleanly away)
            var (advCard, advBody) = CreateInspectorCard(
                "Advanced Tuning (CSDK13 & Per-Joint)",
                "Low-level solver mode, root/tip curves, taper power, stray leash, and per-bone overrides.",
                collapsible: true,
                startExpanded: false);
            inspBox.AddChild(advCard);

            var polRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            polRow.AddThemeConstantOverride("separation", 6);
            polRow.AddChild(new Label { Text = "Policy:", CustomMinimumSize = new Vector2(54, 0) });
            _optSelChainPolicy = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ConfigureOptionButton(_optSelChainPolicy);
            _optSelChainPolicy.AddItem("Simulate Physics", (int)ChainPolicy.PreservePhysicsChain);
            _optSelChainPolicy.AddItem("Static (Merge to Parent)", (int)ChainPolicy.CollapseToNearestCore);
            _optSelChainPolicy.ItemSelected += (idx) =>
            {
                if (_isUpdatingChainInspector || _selectedChain == null) return;
                _selectedChain.Policy = (ChainPolicy)_optSelChainPolicy.GetItemId((int)idx);
                MarkRemapStaleAndRefresh();
                RefreshClothingChainsPanel();
                UpdateChainWeightOverrideWarningUI();
                if (IsOriginalChainMaskedByWeightOverrides(_selectedChain))
                {
                    SetBottomStatus($"⚠ '{_selectedChain.Name}' has 0% weight in saved Weight Paint overrides — paint weights or reset Weight Overrides to animate it.", StatusTone.Warning);
                }
            };
            polRow.AddChild(_optSelChainPolicy);
            advBody.AddChild(polRow);

            // Hidden compatibility OptionButton backed by the prominent 3-way segmented Physics Type bar below
            _optSelChainSim = new OptionButton { Visible = false };
            _optSelChainSim.AddItem("Cloth Chain", (int)SimulationKind.Cloth);
            _optSelChainSim.AddItem("Proxy Sheet", (int)SimulationKind.ProxyCloth);
            _optSelChainSim.AddItem("Jiggle Bounce", (int)SimulationKind.Jiggle);
            _optSelChainSim.ItemSelected += (idx) =>
            {
                if (_isUpdatingChainInspector || _selectedChain == null) return;
                SetSelectedChainSimulationKind((SimulationKind)_optSelChainSim.GetItemId((int)idx));
            };
            advBody.AddChild(_optSelChainSim);

            var simHeaderRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            var lblSimHdr = new Label { Text = "Physics Type:", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ImporterStyle.ApplyFontSize(lblSimHdr, ImporterStyle.FontBody);
            _accentLabels.Add(lblSimHdr);
            simHeaderRow.AddChild(lblSimHdr);
            advBody.AddChild(simHeaderRow);

            var simSegRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            simSegRow.AddThemeConstantOverride("separation", 6);
            (string label, SimulationKind kind, string tip)[] simOpts =
            {
                ("Proxy Sheet", SimulationKind.ProxyCloth, "Stitches adjacent hair/skirt strands into a continuous Source 2 cloth sheet with cross-strand stabilization."),
                ("Cloth Chain", SimulationKind.Cloth, "Independent hanging chain (ponytails, ribbons, ropes) with Source 2 ClothChain collision."),
                ("Jiggle Bounce", SimulationKind.Jiggle, "Compact rigid rotational bounce (breasts, glutes, ears, pouches) with zero hair/capsule collision.")
            };
            for (int si = 0; si < simOpts.Length; si++)
            {
                var (sLbl, sKind, sTip) = simOpts[si];
                var btnSim = new Button
                {
                    Text = sLbl,
                    ToggleMode = true,
                    ThemeTypeVariation = "ToolbarButton",
                    CustomMinimumSize = new Vector2(0, 34),
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    TooltipText = sTip
                };
                ImporterStyle.ApplyFontSize(btnSim, ImporterStyle.FontHint);
                btnSim.Pressed += () =>
                {
                    if (_isUpdatingChainInspector || _selectedChain == null) return;
                    MarkSelectedChainCustomPreset();
                    SetSelectedChainSimulationKind(sKind);
                };
                _chainSimSegButtons[si] = btnSim;
                simSegRow.AddChild(btnSim);
            }
            advBody.AddChild(simSegRow);

            _lblSelChainSimHint = new Label
            {
                Text = "Select a Physics Type to choose how this chain simulates in-game.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            ImporterStyle.ApplyHintStyle(_lblSelChainSimHint);
            _secondaryLabels.Add(_lblSelChainSimHint);
            advBody.AddChild(_lblSelChainSimHint);

            var ancRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ancRow.AddThemeConstantOverride("separation", 6);
            ancRow.AddChild(new Label { Text = "Anchor:", CustomMinimumSize = new Vector2(54, 0) });
            _optSelChainAnchor = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ConfigureOptionButton(_optSelChainAnchor);
            _optSelChainAnchor.ItemSelected += (idx) =>
            {
                if (_isUpdatingChainInspector || _selectedChain == null) return;
                _selectedChain.AnchorHeroBone = _optSelChainAnchor.GetItemText((int)idx);
                MarkRemapStaleAndRefresh();
            };
            ancRow.AddChild(_optSelChainAnchor);
            advBody.AddChild(ancRow);

            var sliderStack = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            sliderStack.AddThemeConstantOverride("separation", 8);

            (_sliderSelStiffRoot, _lblValStiffRoot) = AddExplainedSlider(
                sliderStack,
                "Root Stiffness",
                "Root pull toward animated pose (0.00 = free hinge, 1.00 = 0.90 goalF).",
                0.00, 1.00, 0.02, "F2",
                (v) =>
                {
                    float gf = PhysicsParamResolver.ResolveRootGoalForce((float)v);
                    if (_lblValStiffRoot != null) _lblValStiffRoot.Text = $"{v:F2} (gF {gf:F2})";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        MarkSelectedChainCustomPreset();
                        _selectedChain.StiffnessRoot = (float)v;
                        if (_lblValStiffTip != null)
                        {
                            float tf = PhysicsParamResolver.ResolveTipGoalForce(_selectedChain.StiffnessTip, gf);
                            _lblValStiffTip.Text = $"{_selectedChain.StiffnessTip:F2} (gF {tf:F3})";
                        }
                        ApplyChainParamsLiveToDriver();
                    }
                });

            (_sliderSelStiffTip, _lblValStiffTip) = AddExplainedSlider(
                sliderStack,
                "Tip Stiffness",
                "Hem/tip pull toward animated pose (0.00 = free hanging under gravity).",
                0.00, 1.00, 0.02, "F2",
                (v) =>
                {
                    float rf = PhysicsParamResolver.ResolveRootGoalForce(_selectedChain?.StiffnessRoot ?? 0.55f);
                    float tf = PhysicsParamResolver.ResolveTipGoalForce((float)v, rf);
                    if (_lblValStiffTip != null) _lblValStiffTip.Text = $"{v:F2} (gF {tf:F3})";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        MarkSelectedChainCustomPreset();
                        _selectedChain.StiffnessTip = (float)v;
                        ApplyChainParamsLiveToDriver();
                    }
                });

            (_sliderSelTaperPower, _lblValTaperPower) = AddExplainedSlider(
                sliderStack,
                "Curve Taper Exponent",
                "0.6 = holds mid-length shape (Lady Geist dress), 1.85 = standard, 2.6 = drops fast (Yamato kimono).",
                0.35, 3.80, 0.05, "F2",
                (v) =>
                {
                    if (_lblValTaperPower != null) _lblValTaperPower.Text = $"{v:F2}";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        MarkSelectedChainCustomPreset();
                        _selectedChain.GoalTaperPower = (float)v;
                        ApplyChainParamsLiveToDriver();
                    }
                });

            (_sliderSelColRadius, _lblValColRadius) = AddExplainedSlider(
                sliderStack,
                "Tip Collision Radius (in)",
                "Source 2 cloth_collision_radius$0 at chain tip (inches, resolved via PhysicsParamResolver).",
                0.0, 8.0, 0.1, "F1",
                (v) =>
                {
                    if (_lblValColRadius != null) _lblValColRadius.Text = $"{v:F1} in";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        MarkSelectedChainCustomPreset();
                        _selectedChain.CollisionRadiusTipInches = (float)v;
                        ApplyChainParamsLiveToDriver();
                        if (_showColliders) RedrawColliderWireframe();
                    }
                });
            _sliderSelColRadius.DragEnded += (changed) =>
            {
                if (changed && !_isUpdatingChainInspector)
                    RefreshUneditedCollidersClearanceLive();
            };

            _chkSelStrayUnlimited = new CheckBox
            {
                Text = "Unlimited / Disabled Stray Leash (-1) — Recommended for Hair & Capes",
                ButtonPressed = true,
                TooltipText = "Matches Valve's Yamato/Wraith: disables AnimStrayRadius so looking upward never overrides body collision capsules."
            };
            ImporterStyle.ApplyFontSize(_chkSelStrayUnlimited, ImporterStyle.FontHint);
            _chkSelStrayUnlimited.Toggled += (on) =>
            {
                if (_sliderSelStrayRadius != null) _sliderSelStrayRadius.Editable = !on;
                if (_lblValStrayRadius != null)
                    _lblValStrayRadius.Text = on ? "Unlimited (-1)" : $"{(_sliderSelStrayRadius?.Value ?? 40.0):F1} in";
                if (!_isUpdatingChainInspector && _selectedChain != null)
                {
                    _selectedChain.StrayRadiusInches = on ? -1.0f : (float)(_sliderSelStrayRadius?.Value ?? 40.0);
                    ApplyChainParamsLiveToDriver();
                }
            };
            sliderStack.AddChild(_chkSelStrayUnlimited);

            (_sliderSelStrayRadius, _lblValStrayRadius) = AddExplainedSlider(
                sliderStack,
                "Max Swing / Stray Leash (in)",
                "Optional max distance from animated pose (20–220 in for long hair like Vindicta, or disable above so look-up never clips).",
                1.5, 220.0, 1.0, "F1",
                (v) =>
                {
                    bool unlim = _chkSelStrayUnlimited?.ButtonPressed ?? false;
                    if (_lblValStrayRadius != null) _lblValStrayRadius.Text = unlim ? "Unlimited (-1)" : $"{v:F1} in";
                    if (!_isUpdatingChainInspector && _selectedChain != null && !unlim)
                    {
                        _selectedChain.StrayRadiusInches = (float)v;
                        ApplyChainParamsLiveToDriver();
                    }
                });

            _chkSelPlanarizeBack = new CheckBox
            {
                Text = "One-Sided Back Barrier (CollisionPlanes) — Stops Hair/Capes Clipping Chest",
                ButtonPressed = false,
                TooltipText = "Emits a CSDK13 ClothVertexMap + planarized spine_2/spine_3 barrier (matching Valve's Unicorn ponytail) so long hair & capes cannot flip into the chest."
            };
            ImporterStyle.ApplyFontSize(_chkSelPlanarizeBack, ImporterStyle.FontHint);
            _chkSelPlanarizeBack.Toggled += (on) =>
            {
                if (!_isUpdatingChainInspector && _selectedChain != null)
                {
                    _selectedChain.PlanarizeBackBarrier = on;
                    ApplyChainParamsLiveToDriver();
                }
            };
            sliderStack.AddChild(_chkSelPlanarizeBack);

            _chkSelFloorCollision = new CheckBox
            {
                Text = "Floor / World Ground Collision — Stops Long Capes & Hair Clipping Floor",
                ButtonPressed = false,
                TooltipText = "Enables Source 2's native cloth_ground_collision$0 / world_collision (used on Valve's Abrams, Pocket, McGinnis, Mirage) so floor-length capes, skirts, and hair rest on the ground instead of clipping through it."
            };
            ImporterStyle.ApplyFontSize(_chkSelFloorCollision, ImporterStyle.FontHint);
            _chkSelFloorCollision.Toggled += (on) =>
            {
                if (!_isUpdatingChainInspector && _selectedChain != null)
                {
                    _selectedChain.FloorCollision = on;
                    ApplyChainParamsLiveToDriver();
                }
            };
            sliderStack.AddChild(_chkSelFloorCollision);

            _chkSelOpenSheet = new CheckBox
            {
                Text = "Open Sheet (Cape / Curtain — uncheck for 360° Skirt)",
                ButtonPressed = true,
                TooltipText = "When checked, ProxyCloth stays an open sheet (cape/back hair). Uncheck for closed 360° wrap-around skirts/dresses."
            };
            ImporterStyle.ApplyFontSize(_chkSelOpenSheet, ImporterStyle.FontHint);
            _chkSelOpenSheet.Toggled += (on) =>
            {
                if (!_isUpdatingChainInspector && _selectedChain != null)
                {
                    _selectedChain.OpenSheet = on;
                    ApplyChainParamsLiveToDriver();
                }
            };
            sliderStack.AddChild(_chkSelOpenSheet);

            _chkSelAnchorFreeRotate = new CheckBox
            {
                Text = "Free Collar / Nape Hinge (cloth_anchor_free_rotate)",
                ButtonPressed = false,
                TooltipText = "Lets hair/cape roots hinge freely at the collar/nape instead of being levered rigidly by head or spine pitch."
            };
            ImporterStyle.ApplyFontSize(_chkSelAnchorFreeRotate, ImporterStyle.FontHint);
            _chkSelAnchorFreeRotate.Toggled += (on) =>
            {
                if (!_isUpdatingChainInspector && _selectedChain != null)
                {
                    _selectedChain.AnchorFreeRotate = on;
                    ApplyChainParamsLiveToDriver();
                }
            };
            sliderStack.AddChild(_chkSelAnchorFreeRotate);

            (_sliderSelFriction, _lblValFriction) = AddExplainedSlider(
                sliderStack,
                "Surface Friction",
                "Tangential sliding resistance against body/prop colliders (0.0 = slippery silk, 0.15 = Valve default, 0.6 = heavy wool).",
                0.0, 1.0, 0.02, "F2",
                (v) =>
                {
                    if (_lblValFriction != null) _lblValFriction.Text = $"{v:F2}";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        _selectedChain.Friction = (float)v;
                        ApplyChainParamsLiveToDriver();
                    }
                });

            (_sliderSelAngleLimit, _lblValAngleLimit) = AddExplainedSlider(
                sliderStack,
                "Angle / Hinge Limit (°)",
                "Jiggle Bounce: max cone deflection (6–60°). Cloth Chain Ribbon: stiff_hinge_angle limit (10–120°). Not used by 1D ClothChain ropes or Proxy Sheets.",
                6.0, 120.0, 1.0, "F0",
                (v) =>
                {
                    if (_lblValAngleLimit != null) _lblValAngleLimit.Text = $"{v:F0}°";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        _selectedChain.AngleLimitDeg = (float)v;
                        ApplyChainParamsLiveToDriver();
                    }
                });

            (_sliderSelTwistRelax, _lblValTwistRelax) = AddExplainedSlider(
                sliderStack,
                "Twist Relaxation (ClothChain)",
                "Torsion spring resisting axial twisting along ClothChain strands (0.05–2.0, default 1.0; minimum 0.05 so Source 2 always compiles FeTwistConstraints).",
                PhysicsParamResolver.ClothChainMinTwistRelax, 2.0, 0.05, "F2",
                (v) =>
                {
                    if (_lblValTwistRelax != null) _lblValTwistRelax.Text = $"{v:F2}";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        _selectedChain.TwistRelax = (float)v;
                        ApplyChainParamsLiveToDriver();
                    }
                });

            // ClothChain-only Extrude / Hinge Plane settings (opt-in; default off = pure Valve 1D Rope matching Paige/Lash/Silver)
            _boxClothExtrudeSection = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            _boxClothExtrudeSection.AddThemeConstantOverride("separation", 6);
            var lblExtHdr = new Label { Text = "ClothChain Ribbon Extrude & Hinge Plane (Optional):" };
            ImporterStyle.ApplyFontSize(lblExtHdr, ImporterStyle.FontHint);
            _accentLabels.Add(lblExtHdr);
            _boxClothExtrudeSection.AddChild(lblExtHdr);

            _chkSelEnableRibbonExtrude = new CheckBox
            {
                Text = "Enable Ribbon Extrude & Hinge (Off = Valve 1D Rope)",
                TooltipText = "Off (Recommended): exports a clean Valve 1D Rope (Paige/Lash/Silver) with pinned scalp root and zero sideways kinking. On: extrudes a 2-sided flat ribbon with stiff hinge clamping."
            };
            _chkSelEnableRibbonExtrude.Toggled += on =>
            {
                if (!_isUpdatingChainInspector && _selectedChain != null)
                {
                    _selectedChain.EnableRibbonExtrude = on;
                    SyncModeAwareInspectorVisibility();
                    ApplyChainParamsLiveToDriver();
                }
            };
            _boxClothExtrudeSection.AddChild(_chkSelEnableRibbonExtrude);

            var extAxisRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            extAxisRow.AddThemeConstantOverride("separation", 6);
            extAxisRow.AddChild(new Label { Text = "Extrude Axis:", CustomMinimumSize = new Vector2(96, 0) });
            _optSelExtrudeAxis = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ConfigureOptionButton(_optSelExtrudeAxis);
            _optSelExtrudeAxis.AddItem("X (Default)", 0);
            _optSelExtrudeAxis.AddItem("Y", 1);
            _optSelExtrudeAxis.AddItem("Z", 2);
            _optSelExtrudeAxis.ItemSelected += idx =>
            {
                if (!_isUpdatingChainInspector && _selectedChain != null)
                {
                    _selectedChain.ExtrudeForwardAxis = (int)idx;
                    ApplyChainParamsLiveToDriver();
                }
            };
            extAxisRow.AddChild(_optSelExtrudeAxis);
            _boxClothExtrudeSection.AddChild(extAxisRow);

            (_sliderSelExtrudeTwist, _lblValExtrudeTwist) = AddExplainedSlider(
                _boxClothExtrudeSection,
                "Extrude Twist (°)",
                "Rotates the ClothChain ribbon & hinge plane around the bone axis (e.g. 90° like Blender extrude twist).",
                -180.0, 180.0, 5.0, "F0",
                (v) =>
                {
                    if (_lblValExtrudeTwist != null) _lblValExtrudeTwist.Text = $"{v:F0}°";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        _selectedChain.ExtrudeTwistDeg = (float)v;
                        ApplyChainParamsLiveToDriver();
                    }
                });

            (_sliderSelExtrudeRadius, _lblValExtrudeRadius) = AddExplainedSlider(
                _boxClothExtrudeSection,
                "Ribbon Extrude Radius (in)",
                "Half-width of the Source 2 ClothChain extruded ribbon in inches (default 1.0 in; widen to 2–4 in for ribbons/sashes).",
                0.2, 6.0, 0.1, "F1",
                (v) =>
                {
                    if (_lblValExtrudeRadius != null) _lblValExtrudeRadius.Text = $"{v:F1} in";
                    if (!_isUpdatingChainInspector && _selectedChain != null)
                    {
                        _selectedChain.ExtrudeRadiusInches = (float)v;
                        ApplyChainParamsLiveToDriver();
                    }
                });

            sliderStack.AddChild(_boxClothExtrudeSection);

            advBody.AddChild(sliderStack);

            // Per-Child Bone Overrides Section (inside Advanced Tuning foldout)
            var jointSectionHeader = new Label
            {
                Text = "Chain Bones — Per-Child Overrides (click any child bone to tune):",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            ImporterStyle.ApplyFontSize(jointSectionHeader, ImporterStyle.FontHint);
            _accentLabels.Add(jointSectionHeader);
            advBody.AddChild(jointSectionHeader);

            var jointScroll = new ScrollContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 96),
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            _boxChainJointList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _boxChainJointList.AddThemeConstantOverride("separation", 3);
            jointScroll.AddChild(_boxChainJointList);
            advBody.AddChild(jointScroll);

            _boxJointOverrideEditor = new PanelContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                ThemeTypeVariation = "SubPanelContainer",
                Visible = false
            };
            var jointEdBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            jointEdBox.AddThemeConstantOverride("separation", 6);
            _boxJointOverrideEditor.AddChild(jointEdBox);

            var jointHdrRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            jointHdrRow.AddThemeConstantOverride("separation", 6);
            _lblSelectedJointTitle = new Label { Text = "Joint:", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ImporterStyle.ApplyFontSize(_lblSelectedJointTitle, ImporterStyle.FontHint);
            _accentLabels.Add(_lblSelectedJointTitle);
            var btnResetJoint = new Button
            {
                Text = "Reset Bone",
                CustomMinimumSize = new Vector2(88, 28),
                ThemeTypeVariation = "ToolbarButton",
                TooltipText = "Clear custom overrides on this bone so it inherits the chain's Source 2 root-to-tip curve."
            };
            btnResetJoint.Pressed += ResetSelectedChainJointOverride;
            var btnResetAllJoints = new Button
            {
                Text = "Reset All",
                CustomMinimumSize = new Vector2(82, 28),
                ThemeTypeVariation = "ToolbarButton",
                TooltipText = "Clear ALL per-bone overrides across this entire chain."
            };
            btnResetAllJoints.Pressed += ResetAllSelectedChainJointOverrides;
            jointHdrRow.AddChild(_lblSelectedJointTitle);
            jointHdrRow.AddChild(btnResetJoint);
            jointHdrRow.AddChild(btnResetAllJoints);
            jointEdBox.AddChild(jointHdrRow);

            _chkJointSimulate = new CheckBox
            {
                Text = "Simulate this bone (uncheck to pin/freeze rigid)",
                ButtonPressed = true
            };
            ImporterStyle.ApplyFontSize(_chkJointSimulate, ImporterStyle.FontHint);
            _chkJointSimulate.Toggled += (on) =>
            {
                if (_isUpdatingJointEditor) return;
                var jov = GetOrCreateSelectedJointOverride();
                if (jov == null) return;
                jov.Simulate = on;
                ApplyChainParamsLiveToDriver();
                RefreshChainJointListUI();
            };
            jointEdBox.AddChild(_chkJointSimulate);

            (_sliderJointGoal, _lblValJointGoal) = AddExplainedSlider(
                jointEdBox,
                "Bone Goal Strength",
                "0.0 = free hanging cloth/hair, 0.95 = tightly follows animation.",
                0.0, 0.99, 0.01, "F2",
                (v) =>
                {
                    if (_lblValJointGoal != null) _lblValJointGoal.Text = $"{v:F2}";
                    if (_isUpdatingJointEditor) return;
                    var jov = GetOrCreateSelectedJointOverride();
                    if (jov == null) return;
                    jov.GoalStrength = (float)v;
                    ApplyChainParamsLiveToDriver();
                    RefreshChainJointListUI();
                });

            (_sliderJointDamp, _lblValJointDamp) = AddExplainedSlider(
                jointEdBox,
                "Bone Goal Damping",
                "Keep near 0.00 on lower hair tips so tips don't pull into the torso during look-up/dash.",
                0.0, 0.50, 0.01, "F2",
                (v) =>
                {
                    if (_lblValJointDamp != null) _lblValJointDamp.Text = $"{v:F2}";
                    if (_isUpdatingJointEditor) return;
                    var jov = GetOrCreateSelectedJointOverride();
                    if (jov == null) return;
                    jov.GoalDamping = (float)v;
                    ApplyChainParamsLiveToDriver();
                    RefreshChainJointListUI();
                });

            (_sliderJointColRad, _lblValJointColRad) = AddExplainedSlider(
                jointEdBox,
                "Bone Collision Radius (in)",
                "Per-bone collision sphere radius against body capsules.",
                0.0, 8.0, 0.1, "F1",
                (v) =>
                {
                    if (_lblValJointColRad != null) _lblValJointColRad.Text = $"{v:F1} in";
                    if (_isUpdatingJointEditor) return;
                    var jov = GetOrCreateSelectedJointOverride();
                    if (jov == null) return;
                    jov.CollisionRadiusInches = (float)v;
                    ApplyChainParamsLiveToDriver();
                    RefreshChainJointListUI();
                    if (_showColliders) RedrawColliderWireframe();
                });

            _chkJointStrayUnlimited = new CheckBox
            {
                Text = "Unlimited Stray on this bone (-1)",
                ButtonPressed = true
            };
            ImporterStyle.ApplyFontSize(_chkJointStrayUnlimited, ImporterStyle.FontHint);
            _chkJointStrayUnlimited.Toggled += (on) =>
            {
                if (_sliderJointStray != null) _sliderJointStray.Editable = !on;
                if (_lblValJointStray != null)
                    _lblValJointStray.Text = on ? "Unlimited (-1)" : $"{(_sliderJointStray?.Value ?? 40.0):F1} in";
                if (_isUpdatingJointEditor) return;
                var jov = GetOrCreateSelectedJointOverride();
                if (jov == null) return;
                jov.StrayRadiusInches = on ? -1.0f : (float)(_sliderJointStray?.Value ?? 40.0);
                ApplyChainParamsLiveToDriver();
                RefreshChainJointListUI();
            };
            jointEdBox.AddChild(_chkJointStrayUnlimited);

            (_sliderJointStray, _lblValJointStray) = AddExplainedSlider(
                jointEdBox,
                "Bone Stray Radius (in)",
                "Per-bone max drift from animated pose (disabled when Unlimited is checked).",
                1.5, 220.0, 1.0, "F1",
                (v) =>
                {
                    bool unlim = _chkJointStrayUnlimited?.ButtonPressed ?? false;
                    if (_lblValJointStray != null) _lblValJointStray.Text = unlim ? "Unlimited (-1)" : $"{v:F1} in";
                    if (_isUpdatingJointEditor || unlim) return;
                    var jov = GetOrCreateSelectedJointOverride();
                    if (jov == null) return;
                    jov.StrayRadiusInches = (float)v;
                    ApplyChainParamsLiveToDriver();
                    RefreshChainJointListUI();
                });

            advBody.AddChild(_boxJointOverrideEditor);

            var twinRow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            twinRow.AddThemeConstantOverride("h_separation", 6);
            twinRow.AddThemeConstantOverride("v_separation", 6);
            var btnCopyTwin = new Button { Text = "Copy to L/R Twin", CustomMinimumSize = new Vector2(124, 30), ThemeTypeVariation = "ToolbarButton" };
            btnCopyTwin.Pressed += CopySelectedChainToMirrorTwin;
            var btnApplyCat = new Button { Text = "Apply to Same Category", CustomMinimumSize = new Vector2(154, 30), ThemeTypeVariation = "ToolbarButton" };
            btnApplyCat.Pressed += ApplySelectedChainToCategory;
            twinRow.AddChild(btnCopyTwin);
            twinRow.AddChild(btnApplyCat);
            advBody.AddChild(twinRow);

            chainBody.AddChild(_boxChainInspector);

            // Legacy Add-Synthetic-Chain Card kept hidden (creation is now integrated into the Physics toolbar "+ Add Cloth Chain ▾" menu;
            // keeping _optNewChainMesh alive preserves submesh list synchronization).
            var (synCard, synBody) = CreateInspectorCard("Custom / Synthetic Physics Chain");
            synCard.Visible = false;
            chainsPane.AddChild(synCard);

            _btnToggleAddSynthetic = new Button
            {
                Text = "▸ Add Synthetic Clothing Chain Tool",
                ThemeTypeVariation = "ToolbarButton",
                ToggleMode = true,
                ButtonPressed = false,
                Alignment = HorizontalAlignment.Left
            };
            synBody.AddChild(_btnToggleAddSynthetic);

            _boxAddSyntheticBody = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            _boxAddSyntheticBody.AddThemeConstantOverride("separation", 6);
            synBody.AddChild(_boxAddSyntheticBody);

            _btnToggleAddSynthetic.Toggled += (open) =>
            {
                _boxAddSyntheticBody.Visible = open;
                _btnToggleAddSynthetic.Text = open ? "▾ Hide Synthetic Clothing Chain Tool" : "▸ Add Synthetic Clothing Chain Tool";
            };

            var addRow1 = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            addRow1.AddThemeConstantOverride("separation", 6);
            _txtNewChainName = new LineEdit { PlaceholderText = "Chain name (e.g. cape_center)", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _optNewChainAnchor = new OptionButton { CustomMinimumSize = new Vector2(120, 0) };
            ConfigureOptionButton(_optNewChainAnchor, 120);
            foreach (string anchor in new[] { "spine_3", "pelvis", "head", "neck_0", "hand_L", "hand_R" })
                _optNewChainAnchor.AddItem(anchor);
            addRow1.AddChild(_txtNewChainName);
            addRow1.AddChild(_optNewChainAnchor);
            _boxAddSyntheticBody.AddChild(addRow1);

            var addRow2 = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            addRow2.AddThemeConstantOverride("separation", 6);
            addRow2.AddChild(new Label { Text = "Mesh:", CustomMinimumSize = new Vector2(42, 0) });
            _optNewChainMesh = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ConfigureOptionButton(_optNewChainMesh);
            _optNewChainMesh.AddItem("All Active Submeshes", 0);
            addRow2.AddChild(_optNewChainMesh);
            _boxAddSyntheticBody.AddChild(addRow2);

            var addGrid = new GridContainer { Columns = 3, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            addGrid.AddThemeConstantOverride("h_separation", 6);
            _spinNewChainSegs = CreateCoordSpinBox(2, 10, 1, "Seg"); _spinNewChainSegs.Value = 4;
            _spinNewChainLen = CreateCoordSpinBox(0.1, 2.0, 0.05, "Len"); _spinNewChainLen.Value = 0.55;
            _spinNewChainRadius = CreateCoordSpinBox(0.05, 1.0, 0.02, "Rad"); _spinNewChainRadius.Value = 0.25;
            addGrid.AddChild(_spinNewChainSegs); addGrid.AddChild(_spinNewChainLen); addGrid.AddChild(_spinNewChainRadius);
            _boxAddSyntheticBody.AddChild(addGrid);

            var physGrid = new GridContainer { Columns = 3, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            physGrid.AddThemeConstantOverride("h_separation", 6);
            _sliderNewChainStiffRoot = new HSlider { MinValue = 0.05, MaxValue = 0.98, Step = 0.05, Value = 0.85, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _sliderNewChainStiffTip = new HSlider { MinValue = 0.05, MaxValue = 0.98, Step = 0.05, Value = 0.25, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _sliderNewChainDamping = new HSlider { MinValue = 0.05, MaxValue = 0.95, Step = 0.05, Value = 0.35, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            physGrid.AddChild(new Label { Text = "Root Stiff" }); physGrid.AddChild(new Label { Text = "Tip Stiff" }); physGrid.AddChild(new Label { Text = "Damping" });
            physGrid.AddChild(_sliderNewChainStiffRoot); physGrid.AddChild(_sliderNewChainStiffTip); physGrid.AddChild(_sliderNewChainDamping);
            _boxAddSyntheticBody.AddChild(physGrid);

            var btnAddChain = new Button
            {
                Text = "+ Add Clothing Chain to Rig",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(0, 32)
            };
            SetButtonIcon(btnAddChain, "res://assets/at-icons/sparkles.svg", 16, StatusTone.Success);
            btnAddChain.Pressed += OnAddSyntheticClothingChainPressed;
            _boxAddSyntheticBody.AddChild(btnAddChain);

            // =========================================================
            // SUB-VIEW 3: BODY COLLIDERS (DEDICATED WORKSPACE)
            // =========================================================
            var colPane = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            colPane.AddThemeConstantOverride("separation", 8);
            _boxSubViewColliders = colPane;
            vBox.AddChild(colPane);

            var (colCard, colBody) = CreateInspectorCard(
                "Body Collision Capsules",
                "Mesh-fitted capsules keep hair, skirts, and coats from clipping through the body when crouching or running — active in both live preview and Source 2 exports.");
            colPane.AddChild(colCard);

            _lblBodyCollidersSummary = new Label
            {
                Text = "Capsules auto-fit from your rigged mesh after the first rig pass.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            ImporterStyle.ApplyHintStyle(_lblBodyCollidersSummary);
            _secondaryLabels.Add(_lblBodyCollidersSummary);
            colBody.AddChild(_lblBodyCollidersSummary);

            var colActionRow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            colActionRow.AddThemeConstantOverride("h_separation", 6);
            colActionRow.AddThemeConstantOverride("v_separation", 6);

            var btnAutoFitCols = new Button
            {
                Text = "Auto-Fit from Mesh",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(142, 32),
                TooltipText = "Recompute every capsule radius & position cleanly from the rigged mesh silhouette (clears manual edits)."
            };
            SetButtonIcon(btnAutoFitCols, "res://assets/at-icons/sparkles.svg", 16, StatusTone.Success);
            btnAutoFitCols.Pressed += OnAutoFitCollidersPressed;
            colActionRow.AddChild(btnAutoFitCols);

            _btnShowCollidersInCard = new Button
            {
                Text = "Show in 3D Viewport",
                ThemeTypeVariation = "ToolbarButton",
                ToggleMode = true,
                ButtonPressed = _showColliders,
                CustomMinimumSize = new Vector2(148, 32),
                TooltipText = "Toggle 3D capsule wireframes on/off (synced with the top Colliders toolbar button)."
            };
            SetButtonIcon(_btnShowCollidersInCard, "res://assets/at-icons/eye.svg", 16);
            _btnShowCollidersInCard.Toggled += (on) =>
            {
                if (_btnToggleColliders != null && _btnToggleColliders.ButtonPressed != on)
                    _btnToggleColliders.ButtonPressed = on;
                else
                {
                    _showColliders = on;
                    if (_collidersDebugMesh != null) _collidersDebugMesh.Visible = on;
                    if (on) { _collidersDirty = true; RedrawColliderWireframe(); }
                }
            };
            colActionRow.AddChild(_btnShowCollidersInCard);

            var btnAddPropBox = new Button
            {
                Text = "+ Add Prop Box",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(126, 32),
                TooltipText = "Add an independent 3-axis ClothShapeBox collider (ideal for backpacks, shields, quivers, or large back props that a cape must drape over)."
            };
            SetButtonIcon(btnAddPropBox, "res://assets/at-icons/plus.svg", 15, StatusTone.Info);
            btnAddPropBox.Pressed += () => OnAddCustomColliderPressed(ColliderShapeKind.Box);
            colActionRow.AddChild(btnAddPropBox);

            var btnAddCustomCap = new Button
            {
                Text = "+ Add Capsule",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(118, 32),
                TooltipText = "Add an extra custom ClothShapeCapsule collider attached to any hero bone."
            };
            SetButtonIcon(btnAddCustomCap, "res://assets/at-icons/plus.svg", 15);
            btnAddCustomCap.Pressed += () => OnAddCustomColliderPressed(ColliderShapeKind.Capsule);
            colActionRow.AddChild(btnAddCustomCap);
            colBody.AddChild(colActionRow);

            var colListScroll = new ScrollContainer
            {
                CustomMinimumSize = new Vector2(0, 200),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            _boxBodyCollidersList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _boxBodyCollidersList.AddThemeConstantOverride("separation", 4);
            colListScroll.AddChild(_boxBodyCollidersList);
            colBody.AddChild(colListScroll);

            // Selected Collider Inspector Drawer
            _boxColliderInspector = new PanelContainer { ThemeTypeVariation = "CardPanel", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            var colInspBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            colInspBox.AddThemeConstantOverride("separation", 8);
            _boxColliderInspector.AddChild(colInspBox);

            _lblSelectedColliderTitle = new Label { Text = "Selected Capsule: --" };
            ImporterStyle.ApplyFontSize(_lblSelectedColliderTitle, ImporterStyle.FontBody);
            _accentLabels.Add(_lblSelectedColliderTitle);
            colInspBox.AddChild(_lblSelectedColliderTitle);

            _lblSelectedColliderBoneHint = new Label { Text = "Bone: --", AutowrapMode = TextServer.AutowrapMode.WordSmart };
            ImporterStyle.ApplyHintStyle(_lblSelectedColliderBoneHint);
            _secondaryLabels.Add(_lblSelectedColliderBoneHint);
            colInspBox.AddChild(_lblSelectedColliderBoneHint);

            // Parent bone picker (for user-added custom prop boxes & capsules)
            _rowColParentBone = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            _rowColParentBone.AddThemeConstantOverride("separation", 6);
            _rowColParentBone.AddChild(new Label { Text = "Attach Bone:", CustomMinimumSize = new Vector2(88, 0) });
            _optColParentBone = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ConfigureOptionButton(_optColParentBone);
            _optColParentBone.ItemSelected += idx =>
            {
                if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                string bn = _optColParentBone.GetItemText((int)idx);
                if (!string.IsNullOrWhiteSpace(bn))
                {
                    _selectedCollider.BoneName = bn;
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                    RefreshBodyCollidersPanel();
                }
            };
            _rowColParentBone.AddChild(_optColParentBone);
            colInspBox.AddChild(_rowColParentBone);

            (_sliderColRadiusScale, _lblValColRadiusScale) = AddExplainedSlider(
                colInspBox,
                "Uniform Scale",
                "Uniformly scales this collider's radius or box dimensions.",
                0.50, 2.00, 0.02, "F2",
                (v) =>
                {
                    if (_lblValColRadiusScale != null) _lblValColRadiusScale.Text = $"{v:F2}x";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    _selectedCollider.RadiusScale = (float)v;
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            (_sliderColOffsetX, _lblValColOffsetX) = AddExplainedSlider(
                colInspBox,
                "Offset X (Left / Right, m)",
                "Shifts the collider left (-) or right (+) in parent bone space.",
                -0.50, 0.50, 0.005, "F3",
                (v) =>
                {
                    if (_lblValColOffsetX != null) _lblValColOffsetX.Text = $"{v:+0.000;-0.000;0.000} m";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    var off = _selectedCollider.LocalOffsetMeters;
                    _selectedCollider.LocalOffsetMeters = new Vector3((float)v, off.Y, off.Z);
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            (_sliderColOffsetY, _lblValColOffsetY) = AddExplainedSlider(
                colInspBox,
                "Offset Y (Up / Down, m)",
                "Shifts the collider up (+) or down (-) in parent bone space.",
                -0.50, 0.50, 0.005, "F3",
                (v) =>
                {
                    if (_lblValColOffsetY != null) _lblValColOffsetY.Text = $"{v:+0.000;-0.000;0.000} m";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    var off = _selectedCollider.LocalOffsetMeters;
                    _selectedCollider.LocalOffsetMeters = new Vector3(off.X, (float)v, off.Z);
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            (_sliderColOffsetZ, _lblValColOffsetZ) = AddExplainedSlider(
                colInspBox,
                "Offset Z (Back / Forward, m)",
                "Shifts the collider backward (-) or forward (+) to hug backpacks, hoods, or back props.",
                -0.50, 0.50, 0.005, "F3",
                (v) =>
                {
                    if (_lblValColOffsetZ != null) _lblValColOffsetZ.Text = $"{v:+0.000;-0.000;0.000} m";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    var off = _selectedCollider.LocalOffsetMeters;
                    _selectedCollider.LocalOffsetMeters = new Vector3(off.X, off.Y, (float)v);
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            // Capsule-only radius sliders
            _boxColCapsuleControls = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _boxColCapsuleControls.AddThemeConstantOverride("separation", 6);
            colInspBox.AddChild(_boxColCapsuleControls);

            (_sliderColRadius0, _lblValColRadius0) = AddExplainedSlider(
                _boxColCapsuleControls,
                "Base Radius 0 (m)",
                "Width of the lower/start end of the tapered capsule before Uniform Scale.",
                0.03, 0.35, 0.002, "F3",
                (v) =>
                {
                    if (_lblValColRadius0 != null) _lblValColRadius0.Text = $"{v:F3} m";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    _selectedCollider.Radius0Meters = (float)v;
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            (_sliderColRadius1, _lblValColRadius1) = AddExplainedSlider(
                _boxColCapsuleControls,
                "Top Radius 1 (m)",
                "Width of the upper/tip end of the tapered capsule before Uniform Scale.",
                0.03, 0.35, 0.002, "F3",
                (v) =>
                {
                    if (_lblValColRadius1 != null) _lblValColRadius1.Text = $"{v:F3} m";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    _selectedCollider.Radius1Meters = (float)v;
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            // Box-only 3-axis dimensions + rotation + planarize back barrier
            _boxColBoxControls = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            _boxColBoxControls.AddThemeConstantOverride("separation", 6);
            colInspBox.AddChild(_boxColBoxControls);

            (_sliderColBoxW, _lblValColBoxW) = AddExplainedSlider(
                _boxColBoxControls,
                "Box Width X (m)",
                "Full left-to-right width of the ClothShapeBox collider.",
                0.04, 0.90, 0.01, "F2",
                (v) =>
                {
                    if (_lblValColBoxW != null) _lblValColBoxW.Text = $"{v:F2} m";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    var h = _selectedCollider.BoxHalfExtentsMeters;
                    _selectedCollider.BoxHalfExtentsMeters = new Vector3((float)v * 0.5f, h.Y, h.Z);
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            (_sliderColBoxH, _lblValColBoxH) = AddExplainedSlider(
                _boxColBoxControls,
                "Box Height Y (m)",
                "Full bottom-to-top height of the ClothShapeBox collider.",
                0.04, 0.90, 0.01, "F2",
                (v) =>
                {
                    if (_lblValColBoxH != null) _lblValColBoxH.Text = $"{v:F2} m";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    var h = _selectedCollider.BoxHalfExtentsMeters;
                    _selectedCollider.BoxHalfExtentsMeters = new Vector3(h.X, (float)v * 0.5f, h.Z);
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            (_sliderColBoxD, _lblValColBoxD) = AddExplainedSlider(
                _boxColBoxControls,
                "Box Depth Z (m)",
                "Full front-to-back thickness of the ClothShapeBox collider.",
                0.04, 0.90, 0.01, "F2",
                (v) =>
                {
                    if (_lblValColBoxD != null) _lblValColBoxD.Text = $"{v:F2} m";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    var h = _selectedCollider.BoxHalfExtentsMeters;
                    _selectedCollider.BoxHalfExtentsMeters = new Vector3(h.X, h.Y, (float)v * 0.5f);
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            (_sliderColRotX, _lblValColRotX) = AddExplainedSlider(
                _boxColBoxControls,
                "Tilt Pitch X (°)",
                "Tilts the box forward/backward to match a sloped backpack, shield, or quiver.",
                -90, 90, 1, "F0",
                (v) =>
                {
                    if (_lblValColRotX != null) _lblValColRotX.Text = $"{v:F0}°";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    var r = _selectedCollider.LocalRotationDeg;
                    _selectedCollider.LocalRotationDeg = new Vector3((float)v, r.Y, r.Z);
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            (_sliderColRotY, _lblValColRotY) = AddExplainedSlider(
                _boxColBoxControls,
                "Turn Yaw Y (°)",
                "Rotates the box left/right around the vertical axis.",
                -90, 90, 1, "F0",
                (v) =>
                {
                    if (_lblValColRotY != null) _lblValColRotY.Text = $"{v:F0}°";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    var r = _selectedCollider.LocalRotationDeg;
                    _selectedCollider.LocalRotationDeg = new Vector3(r.X, (float)v, r.Z);
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            (_sliderColRotZ, _lblValColRotZ) = AddExplainedSlider(
                _boxColBoxControls,
                "Roll Z (°)",
                "Rolls the box sideways (great for diagonal swords, staves, or quivers on the back).",
                -90, 90, 1, "F0",
                (v) =>
                {
                    if (_lblValColRotZ != null) _lblValColRotZ.Text = $"{v:F0}°";
                    if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                    var r = _selectedCollider.LocalRotationDeg;
                    _selectedCollider.LocalRotationDeg = new Vector3(r.X, r.Y, (float)v);
                    _selectedCollider.IsUserEdited = true;
                    ApplyBodyCollidersLiveToDriver();
                });

            _chkColPlanarizeBack = new CheckBox
            {
                Text = "One-Sided Back Ramp (planarize = true)",
                TooltipText = "Pushes back-draping capes strictly behind this prop box so they slide smoothly over it instead of snapping forward into the chest."
            };
            _chkColPlanarizeBack.Toggled += on =>
            {
                if (_isUpdatingColliderInspector || _selectedCollider == null) return;
                _selectedCollider.PlanarizeBackOnly = on;
                _selectedCollider.IsUserEdited = true;
                ApplyBodyCollidersLiveToDriver();
            };
            _boxColBoxControls.AddChild(_chkColPlanarizeBack);

            var colBtnRow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            colBtnRow.AddThemeConstantOverride("h_separation", 6);
            colBtnRow.AddThemeConstantOverride("v_separation", 6);

            var btnMirrorCol = new Button
            {
                Text = "Mirror L <-> R",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(124, 30),
                TooltipText = "Copy size & offset symmetrically to the opposite left/right bone capsule."
            };
            btnMirrorCol.Pressed += OnMirrorSelectedColliderPressed;
            colBtnRow.AddChild(btnMirrorCol);

            var btnResetCol = new Button
            {
                Text = "Reset Capsule",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(124, 30),
                TooltipText = "Reset this capsule back to the auto-fitted mesh dimensions."
            };
            btnResetCol.Pressed += OnResetSelectedColliderPressed;
            colBtnRow.AddChild(btnResetCol);

            _btnDeleteCustomCol = new Button
            {
                Text = "Delete Collider",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(124, 30),
                Visible = false,
                TooltipText = "Remove this user-added custom prop collider."
            };
            _btnDeleteCustomCol.Pressed += OnDeleteSelectedCustomColliderPressed;
            colBtnRow.AddChild(_btnDeleteCustomCol);

            colInspBox.AddChild(colBtnRow);
            colBody.AddChild(_boxColliderInspector);

            // =========================================================
            // SUB-VIEW 2: DISABLE / PRUNE SPECIFIC BONES IN UI
            // =========================================================
            var disSubBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            disSubBox.AddThemeConstantOverride("separation", 8);
            _boxSubViewDisable = disSubBox;
            vBox.AddChild(disSubBox);

            var (pruneCard, pruneBody) = CreateInspectorCard("Pruning & Export Filter");
            disSubBox.AddChild(pruneCard);

            _chkKeepUnweightedBones = new CheckBox
            {
                Text = "Keep unweighted control/helper bones",
                ButtonPressed = false,
                TooltipText = "By default, only bones that carry skin weights (or have weighted descendants) are exported."
            };
            _chkKeepUnweightedBones.Toggled += (_) => MarkRemapStaleAndRefresh();
            pruneBody.AddChild(_chkKeepUnweightedBones);

            var (disCard, disBody) = CreateInspectorCard("Disable Specific Bones", "Search and disable any source bone here (collapses weights cleanly onto its parent). Also synced with 3D viewport right-click.");
            disSubBox.AddChild(disCard);

            _lblDisabledBonesEmpty = new Label { Text = "No bones disabled.", AutowrapMode = TextServer.AutowrapMode.WordSmart };
            ImporterStyle.ApplyHintStyle(_lblDisabledBonesEmpty);
            _secondaryLabels.Add(_lblDisabledBonesEmpty);
            disBody.AddChild(_lblDisabledBonesEmpty);

            _boxDisabledBonesList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _boxDisabledBonesList.AddThemeConstantOverride("separation", 4);
            disBody.AddChild(_boxDisabledBonesList);

            disBody.AddChild(new HSeparator());

            var disSearchRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            disSearchRow.AddThemeConstantOverride("separation", 6);
            _txtDisableBoneSearch = new LineEdit { PlaceholderText = "Search source bones (e.g. hair, skirt, ribbon)...", ClearButtonEnabled = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _txtDisableBoneSearch.TextChanged += (_) => RefreshSourceBoneDisableBrowser();
            disSearchRow.AddChild(_txtDisableBoneSearch);

            _optDisableBoneFilter = new OptionButton { CustomMinimumSize = new Vector2(115, 28) };
            ConfigureOptionButton(_optDisableBoneFilter, 115);
            _optDisableBoneFilter.AddItem("Weighted Only", 0);
            _optDisableBoneFilter.AddItem("Hair & Cloth", 1);
            _optDisableBoneFilter.AddItem("Disabled Only", 2);
            _optDisableBoneFilter.AddItem("All Bones", 3);
            _optDisableBoneFilter.Select(0);
            _optDisableBoneFilter.ItemSelected += (_) => RefreshSourceBoneDisableBrowser();
            disSearchRow.AddChild(_optDisableBoneFilter);
            disBody.AddChild(disSearchRow);

            var disScroll = new ScrollContainer
            {
                CustomMinimumSize = new Vector2(0, 260),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            _boxSourceBoneDisableList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _boxSourceBoneDisableList.AddThemeConstantOverride("separation", 3);
            disScroll.AddChild(_boxSourceBoneDisableList);
            disBody.AddChild(disScroll);

            return root;
        }

        private void SetBonesSubView(int viewIdx)
        {
            if (_btnSubTabRemap != null) _btnSubTabRemap.SetPressedNoSignal(viewIdx == 0);
            if (_btnSubTabWeights != null) _btnSubTabWeights.SetPressedNoSignal(viewIdx == 1);
            if (_btnSubTabPhysics != null) _btnSubTabPhysics.SetPressedNoSignal(viewIdx == 2);
            if (_btnSubTabColliders != null) _btnSubTabColliders.SetPressedNoSignal(viewIdx == 3);
            if (_btnSubTabDisable != null) _btnSubTabDisable.SetPressedNoSignal(viewIdx == 4);

            if (_boxSubViewRemap != null) _boxSubViewRemap.Visible = viewIdx == 0;
            if (_boxSubViewWeights != null) _boxSubViewWeights.Visible = viewIdx == 1;
            if (_boxSubViewPhysics != null) _boxSubViewPhysics.Visible = viewIdx == 2;
            if (_boxSubViewColliders != null) _boxSubViewColliders.Visible = viewIdx == 3;
            if (_boxSubViewDisable != null) _boxSubViewDisable.Visible = viewIdx == 4;

            if (_wasInCollidersSubView && viewIdx != 3)
            {
                _wasInCollidersSubView = false;
                if (_showColliders)
                {
                    if (_btnToggleColliders != null) _btnToggleColliders.ButtonPressed = false;
                    else
                    {
                        _showColliders = false;
                        if (_collidersDebugMesh != null) _collidersDebugMesh.Visible = false;
                    }
                    if (_btnShowCollidersInCard != null) _btnShowCollidersInCard.SetPressedNoSignal(false);
                }
            }

            if (viewIdx == 1)
            {
                HostWeightPaintSectionIn(_boxTab3WeightPaintHost);
                RefreshChainPaintQuickBones();
                PopulatePaintBoneDropdown();
            }
            else
            {
                if (_btnWeightPaintMode != null && _btnWeightPaintMode.ButtonPressed && _rightTabs != null && _rightTabs.CurrentTab == 2)
                    _btnWeightPaintMode.ButtonPressed = false;
            }

            if (viewIdx == 2)
            {
                RefreshClothingChainsPanel();
                UpdateSyntheticChainViewportHud();
            }
            else
            {
                SetSyntheticPropsExpanded(false);
                if (_isGizmoEditingSyntheticChain) SetSyntheticChainGizmoActive(false);
                else ClearSyntheticChainPreview();
                UpdateSyntheticChainViewportHud();
            }
            if (viewIdx == 3)
            {
                _wasInCollidersSubView = true;
                if (_btnShowCollidersInCard != null) _btnShowCollidersInCard.SetPressedNoSignal(_showColliders);
                if (!_showColliders && _bodyCollisionCapsules.Count > 0 && _btnToggleColliders != null)
                {
                    _btnToggleColliders.ButtonPressed = true;
                }
                RefreshBodyCollidersPanel();
            }
            else if (viewIdx == 4)
            {
                RefreshSourceBoneDisableBrowser();
            }
        }

        private void MarkRemapStaleAndRefresh()
        {
            if (_lblRemapSyncBadge != null)
            {
                _lblRemapSyncBadge.Text = ImporterMemoryGuard.LightMode ? "Stale (Click Update)" : "Updating...";
                _lblRemapSyncBadge.AddThemeColorOverride("font_color", ThemeManager.GetColor(nameof(ThemePaletteData.SemanticWarning)));
            }
            UpdateBoneMappingValidationBadges();
            RefreshBoneTabDiffSummary();
            if (!ImporterMemoryGuard.LightMode) TriggerRealtimeRigUpdate();
        }

        private void MarkRemapAppliedBadge()
        {
            if (_lblRemapSyncBadge != null)
            {
                _lblRemapSyncBadge.Text = "Applied";
                _lblRemapSyncBadge.AddThemeColorOverride("font_color", ThemeManager.GetColor(nameof(ThemePaletteData.SemanticSuccess)));
            }
            RefreshBoneTabDiffSummary();
        }

        private void RefreshBoneTabDiffSummary()
        {
            if (_lblRemapDiffSummary == null) return;
            int overridden = 0;
            int unmappedCore = 0;
            foreach (var row in _boneRowsByCanonical.Values)
            {
                _userBoneRemap.TryGetValue(row.CanonicalName, out string cur);
                _autoMappedSnapshot.TryGetValue(row.CanonicalName, out string auto);
                if (!string.IsNullOrEmpty(cur) && !string.Equals(cur, auto ?? "", StringComparison.OrdinalIgnoreCase))
                    overridden++;
                if (string.IsNullOrEmpty(cur) && row.IsRequiredCore)
                    unmappedCore++;
            }
            _lblRemapDiffSummary.Text = $"Diff: {overridden} override(s) | {unmappedCore} unmapped core | {_disabledSourceBones.Count} disabled";
            if (_btnSubTabPhysics != null)
            {
                int physActive = _boneChains.Count(c => c.Policy == ChainPolicy.PreservePhysicsChain);
                _btnSubTabPhysics.Text = $"Physics ({physActive}/{_boneChains.Count})";
            }
            if (_btnSubTabDisable != null)
            {
                _btnSubTabDisable.Text = $"Prune ({_disabledSourceBones.Count})";
            }
        }

        private IEnumerable<BoneChainDef> EnumerateFilteredChains()
        {
            string q = _txtChainSearch?.Text?.Trim() ?? "";
            int cat = _optChainCategoryFilter?.Selected ?? 0;
            foreach (var ch in _boneChains)
            {
                if (ch == null) continue;
                string hay = (ch.Name + " " + ch.RootSourceBone + " " + ch.Category).ToLowerInvariant();
                if (!string.IsNullOrEmpty(q) && !hay.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                bool isHair = hay.Contains("hair") || hay.Contains("bang") || hay.Contains("tail");
                bool isCloth = ch.Category == "Clothing & Hair" && !isHair;
                bool isAcc = ch.Category == "Accessory" || (!isHair && !isCloth);
                if (cat == 1 && !isHair) continue;
                if (cat == 2 && !isCloth) continue;
                if (cat == 3 && !isAcc) continue;
                yield return ch;
            }
        }

        private void ApplyPolicyToFilteredChains(ChainPolicy policy)
        {
            foreach (var ch in EnumerateFilteredChains())
                ch.Policy = policy;
        }

        private void RefreshClothingChainsPanel()
        {
            if (_boxClothingChainsList == null) return;
            foreach (Node ch in _boxClothingChainsList.GetChildren()) ch.QueueFree();

            if (_optNewChainMesh != null)
            {
                _optNewChainMesh.Clear();
                _optNewChainMesh.AddItem("All Active Submeshes", 0);
                foreach (var chk in _importedSubmeshCheckboxes)
                {
                    if (chk.HasMeta("SubmeshName"))
                        _optNewChainMesh.AddItem(chk.GetMeta("SubmeshName").AsString());
                }
            }

            if (_btnSubTabPhysics != null)
            {
                int physCount = _boneChains.Count(c => c.Policy == ChainPolicy.PreservePhysicsChain);
                _btnSubTabPhysics.Text = $"Physics ({physCount}/{_boneChains.Count})";
            }

            if (_boneChains.Count == 0)
            {
                if (_lblClothingChainSummary != null)
                    _lblClothingChainSummary.Text = "No extra clothing, hair, or accessory chains detected.";
                if (_boxChainInspector != null) _boxChainInspector.Visible = false;
                return;
            }

            bool masterOn = _chkPhysicsMasterTab3?.ButtonPressed ?? true;
            int preservedCount = _boneChains.Count(c => c.Policy == ChainPolicy.PreservePhysicsChain);
            if (_lblClothingChainSummary != null)
            {
                _lblClothingChainSummary.Text = masterOn
                    ? $"{_boneChains.Count} chain(s) detected ({preservedCount} with physics active)."
                    : $"Global physics OFF — all {_boneChains.Count} chains locked rigid.";
            }

            var filtered = EnumerateFilteredChains().ToList();
            if (_selectedChain != null && !_boneChains.Contains(_selectedChain)) _selectedChain = null;
            if (_selectedChain == null && filtered.Count > 0) _selectedChain = filtered[0];

            // Build 2-level collapsible groups sorted sensibly (Head/Hair, Chest/Upper, Pelvis/Cloth, Other)
            static (string Key, string Label, int SortOrder) ClassifyPhysicsTreeGroup(BoneChainDef ch)
            {
                string anchor = (ch?.AnchorHeroBone ?? "").ToLowerInvariant();
                string nameLow = (ch?.Name ?? ch?.RootSourceBone ?? "").ToLowerInvariant();
                bool isHair = nameLow.Contains("hair") || nameLow.Contains("bang") || nameLow.Contains("braid") || nameLow.Contains("ponytail") || nameLow.Contains("strand");
                if (anchor.Contains("head") || anchor.Contains("neck") || isHair || nameLow.Contains("ear") || nameLow.Contains("hat") || nameLow.Contains("face"))
                {
                    return isHair
                        ? ("head::hair", "Head → Hair Chains", 0)
                        : ("head::acc", "Head → Ears, Face & Headgear", 1);
                }
                if (anchor.Contains("spine_2") || anchor.Contains("spine_3") || anchor.Contains("chest") ||
                    nameLow.Contains("breast") || nameLow.Contains("boob") || nameLow.Contains("hoodie") ||
                    nameLow.Contains("ribbon") || nameLow.Contains("scarf") || nameLow.Contains("cape") || nameLow.Contains("cloak"))
                {
                    return ("chest::cloth", "Chest → Hoodie, Cape, Breast & Ribbons", 2);
                }
                if (anchor.Contains("pelvis") || anchor.Contains("spine_0") || anchor.Contains("spine_1") ||
                    nameLow.Contains("skirt") || nameLow.Contains("coat") || nameLow.Contains("butt") || nameLow.Contains("tail"))
                {
                    return ("pelvis::cloth", "Pelvis → Skirt, Coat & Tails", 3);
                }
                if (anchor.Contains("arm") || anchor.Contains("hand") || anchor.Contains("clavicle"))
                {
                    return ("limbs::upper", "Arms → Sleeves & Bracers", 4);
                }
                if (anchor.Contains("leg") || anchor.Contains("ankle") || anchor.Contains("thigh"))
                {
                    return ("limbs::lower", "Legs → Holsters & Straps", 5);
                }
                string cleanAnchor = string.IsNullOrEmpty(ch?.AnchorHeroBone) ? "Root" : ch.AnchorHeroBone.ToUpperInvariant();
                return ($"other::{cleanAnchor}", $"{cleanAnchor} → Accessories", 6);
            }

            var grouped = filtered
                .Select(c => (Chain: c, Group: ClassifyPhysicsTreeGroup(c)))
                .GroupBy(x => x.Group.Key, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.First().Group.SortOrder)
                .ThenBy(g => g.First().Group.Label, StringComparer.OrdinalIgnoreCase);

            foreach (var grp in grouped)
            {
                string grpKey = grp.Key;
                string grpLabel = grp.First().Group.Label;
                var grpChains = grp.Select(x => x.Chain)
                    .OrderByDescending(c => IsRigidHubChain(c))
                    .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var toggleableChains = grpChains.Where(c => !IsRigidHubChain(c)).ToList();
                if (toggleableChains.Count == 0) toggleableChains = grpChains;
                int grpPhysCount = toggleableChains.Count(c => c.Policy == ChainPolicy.PreservePhysicsChain);
                bool grpAllOn = toggleableChains.Count > 0 && grpPhysCount == toggleableChains.Count;
                bool isCollapsed = _collapsedPhysicsGroups.Contains(grpKey);

                var grpPanel = new PanelContainer
                {
                    ThemeTypeVariation = "SubPanelContainer",
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
                };
                var grpVBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                grpVBox.AddThemeConstantOverride("separation", 3);
                grpPanel.AddChild(grpVBox);

                var hdrRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                hdrRow.AddThemeConstantOverride("separation", 6);

                var btnChevron = new Button
                {
                    Text = isCollapsed ? "▸" : "▾",
                    ThemeTypeVariation = "ToolbarButton",
                    CustomMinimumSize = new Vector2(24, 26),
                    TooltipText = isCollapsed ? "Expand chain group" : "Collapse chain group"
                };
                string capturedKey = grpKey;
                btnChevron.Pressed += () =>
                {
                    if (_collapsedPhysicsGroups.Contains(capturedKey))
                        _collapsedPhysicsGroups.Remove(capturedKey);
                    else
                        _collapsedPhysicsGroups.Add(capturedKey);
                    RefreshClothingChainsPanel();
                };
                hdrRow.AddChild(btnChevron);

                var chkGroupPhys = new CheckBox
                {
                    ButtonPressed = grpAllOn,
                    TooltipText = $"Toggle Jiggle Physics for all chains in '{grpLabel}'"
                };
                chkGroupPhys.Toggled += (on) =>
                {
                    var targetPolicy = on ? ChainPolicy.PreservePhysicsChain : ChainPolicy.CollapseToNearestCore;
                    foreach (var c in toggleableChains)
                        c.Policy = targetPolicy;
                    MarkRemapStaleAndRefresh();
                    RefreshClothingChainsPanel();
                };
                hdrRow.AddChild(chkGroupPhys);

                var btnGroupHdr = new Button
                {
                    Text = $"{grpLabel}   ({grpPhysCount}/{toggleableChains.Count})",
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    ClipText = true,
                    Alignment = HorizontalAlignment.Left,
                    TooltipText = "Click to expand or collapse this group."
                };
                btnGroupHdr.AddThemeColorOverride("font_color", ThemeManager.GetColor(nameof(ThemePaletteData.AccentPrimary)));
                btnGroupHdr.Pressed += () =>
                {
                    if (_collapsedPhysicsGroups.Contains(capturedKey))
                        _collapsedPhysicsGroups.Remove(capturedKey);
                    else
                        _collapsedPhysicsGroups.Add(capturedKey);
                    RefreshClothingChainsPanel();
                };
                hdrRow.AddChild(btnGroupHdr);

                var btnGroupPreset = new Button
                {
                    Text = "Preset ▾",
                    ThemeTypeVariation = "ToolbarButton",
                    CustomMinimumSize = new Vector2(72, 26),
                    TooltipText = $"Pick a Valve-backed preset for all active chain(s) in '{grpLabel}' (disabled bones stay disabled)."
                };
                ImporterStyle.ApplyFontSize(btnGroupPreset, ImporterStyle.FontHint);
                var capturedGroupChains = toggleableChains;
                btnGroupPreset.Pressed += () => OpenPhysicsPresetPicker(capturedGroupChains, btnGroupPreset);
                hdrRow.AddChild(btnGroupPreset);
                grpVBox.AddChild(hdrRow);

                if (!isCollapsed)
                {
                    var childrenIndent = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                    childrenIndent.AddThemeConstantOverride("margin_left", 20);
                    childrenIndent.AddThemeConstantOverride("margin_top", 2);
                    childrenIndent.AddThemeConstantOverride("margin_bottom", 4);
                    var childrenVBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                    childrenVBox.AddThemeConstantOverride("separation", 3);
                    childrenIndent.AddChild(childrenVBox);
                    grpVBox.AddChild(childrenIndent);

                    foreach (var chain in grpChains)
                    {
                        var rowBtn = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                        rowBtn.AddThemeConstantOverride("separation", 6);

                        bool isHub = IsRigidHubChain(chain);
                        bool isPhys = chain.Policy == ChainPolicy.PreservePhysicsChain;
                        var chkPhys = new CheckBox
                        {
                            ButtonPressed = isPhys,
                            Disabled = isHub,
                            TooltipText = isHub
                                ? "Weighted hub bone — remains rigid so branching child tails pivot cleanly."
                                : "Enable jiggle physics for this chain (uncheck to lock rigid to anchor)."
                        };
                        chkPhys.Toggled += (on) =>
                        {
                            chain.Policy = on ? ChainPolicy.PreservePhysicsChain : ChainPolicy.CollapseToNearestCore;
                            _selectedChain = chain;
                            _selectedViewportBoneName = chain.RootSourceBone;
                            MarkRemapStaleAndRefresh();
                            RefreshClothingChainsPanel();
                            UpdateSelectedBoneBadge();
                            if (_showBones) RedrawBoneWireframe();
                        };
                        rowBtn.AddChild(chkPhys);

                        var effSimBadge = PhysicsParamResolver.ResolveEffectiveSimulationKind(chain);
                        string simTag = effSimBadge switch
                        {
                            SimulationKind.ProxyCloth => "Proxy",
                            SimulationKind.Cloth => "Cloth",
                            _ => "Jiggle"
                        };
                        string badge = isHub
                            ? "Rigid Hub"
                            : chain.Policy switch
                            {
                                ChainPolicy.PreservePhysicsChain => masterOn ? simTag : "Paused",
                                _ => "Static"
                            };
                        int bCount = chain.IsSynthetic
                            ? Math.Max(chain.SyntheticSegmentCount, chain.AppendedHeroBoneNames?.Count ?? 0)
                            : (chain.SourceBoneNames?.Count ?? 0);
                        string prefix = chain.IsSynthetic ? "✦ " : (isHub ? "◈ " : "└ ");

                        if (chain.IsSynthetic)
                        {
                            var customBadgePanel = new PanelContainer
                            {
                                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                                TooltipText = "User-created custom cloth/hair bone chain (editable in 3D viewport)"
                            };
                            var badgeStyle = new StyleBoxFlat
                            {
                                BgColor = new Color(0.11f, 0.34f, 0.33f, 0.92f),
                                BorderColor = new Color(0.28f, 0.85f, 0.78f, 0.90f),
                                BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
                                CornerRadiusTopLeft = 4, CornerRadiusTopRight = 4, CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4,
                                ContentMarginLeft = 5, ContentMarginRight = 5, ContentMarginTop = 1, ContentMarginBottom = 1
                            };
                            customBadgePanel.AddThemeStyleboxOverride("panel", badgeStyle);
                            var lblBadge = new Label { Text = "CUSTOM" };
                            ImporterStyle.ApplyFontSize(lblBadge, 10);
                            lblBadge.AddThemeColorOverride("font_color", new Color(0.68f, 0.98f, 0.93f));
                            customBadgePanel.AddChild(lblBadge);
                            rowBtn.AddChild(customBadgePanel);
                        }

                        var btnSelect = new Button
                        {
                            Text = $"{prefix}{chain.Name}  [{badge} · {bCount}b]",
                            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                            ClipText = true,
                            Alignment = HorizontalAlignment.Left,
                            ToggleMode = true,
                            ButtonPressed = ReferenceEquals(chain, _selectedChain),
                            TooltipText = $"Root: {chain.RootSourceBone} | Anchor: {chain.AnchorHeroBone} | Bones: {bCount} | Type: {(chain.IsSynthetic ? "Custom Synthetic" : "Native Rig")}\nClick to inspect settings and edit in 3D viewport."
                        };
                        if (chain.IsSynthetic)
                        {
                            btnSelect.AddThemeColorOverride("font_color", new Color(0.75f, 0.96f, 0.92f));
                            btnSelect.AddThemeColorOverride("font_pressed_color", new Color(0.95f, 1.0f, 0.98f));
                        }
                        btnSelect.Pressed += () =>
                        {
                            _selectedChain = chain;
                            string firstBone = chain.AppendedHeroBoneNames?.FirstOrDefault() ?? chain.RootSourceBone;
                            _selectedViewportBoneName = firstBone;
                            if (chain.IsSynthetic)
                                _selectedSyntheticJointIndex = 0;
                            RefreshClothingChainsPanel();
                            UpdateSelectedBoneBadge();
                            if (_showBones) RedrawBoneWireframe();
                            SyncActiveWeightPaintToBone(firstBone);
                        };
                        rowBtn.AddChild(btnSelect);
                        childrenVBox.AddChild(rowBtn);
                    }
                }

                _boxClothingChainsList.AddChild(grpPanel);
            }

            SyncSharedChainInspector();
        }

        private void SyncSharedChainInspector()
        {
            if (_boxChainInspector == null) return;
            if (_selectedChain == null)
            {
                _boxChainInspector.Visible = false;
                if (_isGizmoEditingSyntheticChain) SetSyntheticChainGizmoActive(false);
                else ClearSyntheticChainPreview();
                UpdateSyntheticChainViewportHud();
                return;
            }
            _boxChainInspector.Visible = true;
            _isUpdatingChainInspector = true;
            try
            {
                int displayBoneCount = _selectedChain.IsSynthetic
                    ? Math.Max(_selectedChain.SyntheticSegmentCount, _selectedChain.AppendedHeroBoneNames.Count)
                    : _selectedChain.SourceBoneNames.Count;
                string synTag = _selectedChain.IsSynthetic ? "  ✦ CUSTOM" : "";
                _lblSelectedChainTitle.Text = $"Selected: {_selectedChain.Name}{synTag} ({displayBoneCount} bones)";
                if (_boxSynTransformCard != null)
                {
                    _boxSynTransformCard.Visible = _selectedChain.IsSynthetic;
                    if (_selectedChain.IsSynthetic)
                    {
                        SyncSyntheticTransformControlsFromSelected(repopulateMeshes: true);
                        RedrawSyntheticChainPreview();
                    }
                    else
                    {
                        SetSyntheticPropsExpanded(false);
                        if (_isGizmoEditingSyntheticChain) SetSyntheticChainGizmoActive(false);
                        else ClearSyntheticChainPreview();
                    }
                }
                UpdateSyntheticChainViewportHud();
                SyncSelectedPresetCardUI();
                _sliderMacroLooseness?.SetValueNoSignal(_selectedChain.MacroLooseness);
                if (_lblValMacroLooseness != null) _lblValMacroLooseness.Text = $"{_selectedChain.MacroLooseness * 100.0f:F0}%";
                _sliderMacroGravity?.SetValueNoSignal(_selectedChain.Gravity);
                if (_lblValMacroGravity != null) _lblValMacroGravity.Text = $"{_selectedChain.Gravity:F2}×";
                _sliderMacroDamping?.SetValueNoSignal(_selectedChain.Damping);
                if (_lblValMacroDamping != null) _lblValMacroDamping.Text = $"{_selectedChain.Damping * 100.0f:F0}%";
                _sliderMacroColMargin?.SetValueNoSignal(_selectedChain.MacroCollisionScale);
                if (_lblValMacroColMargin != null) _lblValMacroColMargin.Text = $"{_selectedChain.MacroCollisionScale:F2}×";

                int polTargetId = _selectedChain.Policy == ChainPolicy.PreservePhysicsChain
                    ? (int)ChainPolicy.PreservePhysicsChain
                    : (int)ChainPolicy.CollapseToNearestCore;
                for (int i = 0; i < _optSelChainPolicy.ItemCount; i++)
                {
                    if (_optSelChainPolicy.GetItemId(i) == polTargetId)
                    {
                        _optSelChainPolicy.Select(i);
                        break;
                    }
                }
                var effSim = PhysicsParamResolver.ResolveEffectiveSimulationKind(_selectedChain);
                if (_selectedChain.Simulation != effSim)
                    _selectedChain.Simulation = effSim;
                for (int i = 0; i < _optSelChainSim.ItemCount; i++)
                {
                    if (_optSelChainSim.GetItemId(i) == (int)effSim)
                    {
                        _optSelChainSim.Select(i);
                        break;
                    }
                }
                SyncPhysicsTypeSegmentedUI(effSim);
                RefreshChainPaintQuickBones();
                _optSelChainAnchor.Clear();
                var anchors = GetHeroSocketBoneNames();
                int selA = 0;
                for (int a = 0; a < anchors.Count; a++)
                {
                    _optSelChainAnchor.AddItem(anchors[a], a);
                    if (string.Equals(anchors[a], _selectedChain.AnchorHeroBone, StringComparison.OrdinalIgnoreCase)) selA = a;
                }
                _optSelChainAnchor.Select(selA);

                _sliderSelStiffRoot.SetValueNoSignal(_selectedChain.StiffnessRoot);
                _sliderSelStiffTip.SetValueNoSignal(_selectedChain.StiffnessTip);
                _sliderSelTaperPower?.SetValueNoSignal(_selectedChain.GoalTaperPower);
                if (_lblValTaperPower != null) _lblValTaperPower.Text = $"{_selectedChain.GoalTaperPower:F2}";
                _sliderSelColRadius.SetValueNoSignal(_selectedChain.CollisionRadiusTipInches);
                bool strayUnlim = _selectedChain.StrayRadiusInches < 0f;
                _chkSelStrayUnlimited?.SetPressedNoSignal(strayUnlim);
                if (_sliderSelStrayRadius != null)
                {
                    _sliderSelStrayRadius.Editable = !strayUnlim;
                    _sliderSelStrayRadius.SetValueNoSignal(strayUnlim ? 40.0 : _selectedChain.StrayRadiusInches);
                }
                float rfDisp = PhysicsParamResolver.ResolveRootGoalForce(_selectedChain.StiffnessRoot);
                float tfDisp = PhysicsParamResolver.ResolveTipGoalForce(_selectedChain.StiffnessTip, rfDisp);
                if (_lblValStiffRoot != null) _lblValStiffRoot.Text = $"{_selectedChain.StiffnessRoot:F2} (gF {rfDisp:F2})";
                if (_lblValStiffTip != null) _lblValStiffTip.Text = $"{_selectedChain.StiffnessTip:F2} (gF {tfDisp:F3})";
                if (_lblValColRadius != null) _lblValColRadius.Text = $"{_selectedChain.CollisionRadiusTipInches:F1} in";
                SyncClothSubdivisionCardUI();
                if (_lblValStrayRadius != null) _lblValStrayRadius.Text = strayUnlim ? "Unlimited (-1)" : $"{_selectedChain.StrayRadiusInches:F1} in";
                _chkSelPlanarizeBack?.SetPressedNoSignal(_selectedChain.PlanarizeBackBarrier);
                _chkSelFloorCollision?.SetPressedNoSignal(_selectedChain.FloorCollision);
                _chkSelOpenSheet?.SetPressedNoSignal(_selectedChain.OpenSheet);
                _chkSelAnchorFreeRotate?.SetPressedNoSignal(_selectedChain.AnchorFreeRotate);
                _sliderSelFriction?.SetValueNoSignal(_selectedChain.Friction);
                if (_lblValFriction != null) _lblValFriction.Text = $"{_selectedChain.Friction:F2}";
                _sliderSelAngleLimit?.SetValueNoSignal(_selectedChain.AngleLimitDeg);
                if (_lblValAngleLimit != null) _lblValAngleLimit.Text = $"{_selectedChain.AngleLimitDeg:F0}°";
                float displayTwist = MathF.Max(_selectedChain.TwistRelax, PhysicsParamResolver.ClothChainMinTwistRelax);
                _sliderSelTwistRelax?.SetValueNoSignal(displayTwist);
                if (_lblValTwistRelax != null) _lblValTwistRelax.Text = $"{displayTwist:F2}";

                _chkSelEnableRibbonExtrude?.SetPressedNoSignal(_selectedChain.EnableRibbonExtrude);
                _optSelExtrudeAxis?.Select(Math.Clamp(_selectedChain.ExtrudeForwardAxis, 0, 5) % 3);
                _sliderSelExtrudeTwist?.SetValueNoSignal(_selectedChain.ExtrudeTwistDeg);
                if (_lblValExtrudeTwist != null) _lblValExtrudeTwist.Text = $"{_selectedChain.ExtrudeTwistDeg:F0}°";
                _sliderSelExtrudeRadius?.SetValueNoSignal(_selectedChain.ExtrudeRadiusInches);
                if (_lblValExtrudeRadius != null) _lblValExtrudeRadius.Text = $"{_selectedChain.ExtrudeRadiusInches:F1} in";
                SyncModeAwareInspectorVisibility();

                _selectedChainJointIndex = -1;
                RefreshChainJointListUI();
                UpdateChainWeightOverrideWarningUI();
            }
            finally
            {
                _isUpdatingChainInspector = false;
            }
        }

        private bool IsOriginalChainMaskedByWeightOverrides(BoneChainDef ch)
        {
            if (ch == null || ch.IsSynthetic || ch.Policy != ChainPolicy.PreservePhysicsChain)
                return false;
            if (_customSkinOverrides == null || _customSkinOverrides.Count == 0)
                return false;

            var chainBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (ch.AppendedHeroBoneNames != null)
            {
                foreach (string bn in ch.AppendedHeroBoneNames)
                    if (!string.IsNullOrWhiteSpace(bn)) chainBones.Add(bn);
            }
            if (ch.SourceBoneNames != null)
            {
                foreach (string bn in ch.SourceBoneNames)
                {
                    if (string.IsNullOrWhiteSpace(bn)) continue;
                    chainBones.Add(bn);
                    chainBones.Add(AddClothingChainTool.SanitizeBoneBasePublic(bn));
                }
            }
            if (chainBones.Count == 0) return false;

            foreach (var ov in _customSkinOverrides.Values)
            {
                if (ov?.BonePalette == null || ov.PaletteIndices == null || ov.Weights == null) continue;
                var matchingPaletteIndices = new HashSet<int>();
                for (int p = 0; p < ov.BonePalette.Length; p++)
                {
                    string pName = ov.BonePalette[p];
                    if (!string.IsNullOrEmpty(pName) && chainBones.Contains(pName))
                        matchingPaletteIndices.Add(p);
                }
                if (matchingPaletteIndices.Count == 0) continue;

                int n = Math.Min(ov.PaletteIndices.Length, ov.Weights.Length);
                for (int i = 0; i < n; i++)
                {
                    if (ov.Weights[i] > 1e-4f && matchingPaletteIndices.Contains(ov.PaletteIndices[i]))
                        return false;
                }
            }
            return true;
        }

        private void UpdateChainWeightOverrideWarningUI()
        {
            if (_boxChainWeightOverrideWarning == null) return;
            bool masked = IsOriginalChainMaskedByWeightOverrides(_selectedChain);
            _boxChainWeightOverrideWarning.Visible = masked;
            if (masked && _lblChainWeightOverrideWarning != null && _selectedChain != null)
            {
                _lblChainWeightOverrideWarning.Text =
                    $"⚠ Saved Weight Paint overrides contain 0% weight for '{_selectedChain.Name}', so it will appear static. Paint weights onto its bones or reset Weight Paint overrides to restore the original model's weights.";
            }
        }

        private List<string> GetActiveChainBoneNames(BoneChainDef ch)
        {
            if (ch == null) return new List<string>();
            if (ch.SourceBoneNames != null && ch.SourceBoneNames.Count > 0) return ch.SourceBoneNames;
            return ch.AppendedHeroBoneNames ?? new List<string>();
        }

        private BoneJointOverride GetOrCreateSelectedJointOverride()
        {
            if (_selectedChain == null) return null;
            var bones = GetActiveChainBoneNames(_selectedChain);
            if (_selectedChainJointIndex < 0 || _selectedChainJointIndex >= bones.Count) return null;
            return _selectedChain.GetOrCreateJointOverride(bones[_selectedChainJointIndex]);
        }

        private void RefreshChainJointListUI()
        {
            if (_boxChainJointList == null) return;
            foreach (Node ch in _boxChainJointList.GetChildren()) ch.QueueFree();

            if (_selectedChain == null)
            {
                if (_boxJointOverrideEditor != null) _boxJointOverrideEditor.Visible = false;
                return;
            }

            var bones = GetActiveChainBoneNames(_selectedChain);
            if (bones.Count == 0)
            {
                if (_boxJointOverrideEditor != null) _boxJointOverrideEditor.Visible = false;
                return;
            }

            if (_selectedChainJointIndex >= bones.Count) _selectedChainJointIndex = -1;

            for (int i = 0; i < bones.Count; i++)
            {
                int idx = i;
                string bName = bones[i];
                string appName = (_selectedChain.AppendedHeroBoneNames != null && i < _selectedChain.AppendedHeroBoneNames.Count)
                    ? _selectedChain.AppendedHeroBoneNames[i]
                    : bName;
                var ov = _selectedChain.FindJointOverride(bName, appName);
                bool hasOv = ov != null && ov.HasAnyOverride;
                bool isPinned = ov?.Simulate.HasValue == true && !ov.Simulate.Value;
                string roleTag = i == 0 ? "Root" : $"Child {i}";
                string statusTag = isPinned ? " [Pinned]" : (hasOv ? " ★ Custom" : "");
                string indent = i == 0 ? "" : "└ ";

                var btn = new Button
                {
                    Text = $"{indent}{bName}  ({roleTag}){statusTag}",
                    Alignment = HorizontalAlignment.Left,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    CustomMinimumSize = new Vector2(0, 28),
                    ThemeTypeVariation = (idx == _selectedChainJointIndex) ? "PrimaryActionButton" : "ToolbarButton"
                };
                ImporterStyle.ApplyFontSize(btn, ImporterStyle.FontHint);
                btn.Pressed += () => SelectChainJoint(idx);
                _boxChainJointList.AddChild(btn);
            }

            UpdateSelectedJointEditorUI();
        }

        private void SelectChainJoint(int jointIdx)
        {
            if (_selectedChain == null) return;
            var bones = GetActiveChainBoneNames(_selectedChain);
            if (jointIdx < 0 || jointIdx >= bones.Count) return;

            _selectedChainJointIndex = jointIdx;
            string highlightBone = (_selectedChain.AppendedHeroBoneNames != null && jointIdx < _selectedChain.AppendedHeroBoneNames.Count)
                ? _selectedChain.AppendedHeroBoneNames[jointIdx]
                : bones[jointIdx];
            _selectedViewportBoneName = highlightBone;
            UpdateSelectedBoneBadge();
            RedrawBoneWireframeColorCoded();
            RefreshChainJointListUI();
            SyncActiveWeightPaintToBone(highlightBone);
        }

        private void SyncActiveWeightPaintToBone(string boneName)
        {
            if (!IsWeightPaintActive() || string.IsNullOrWhiteSpace(boneName) || _optPaintBone == null) return;
            PopulatePaintBoneDropdown();
            for (int i = 0; i < _optPaintBone.ItemCount; i++)
            {
                if (_optPaintBone.GetItemText(i).Equals(boneName, StringComparison.OrdinalIgnoreCase))
                {
                    _optPaintBone.Select(i);
                    RefreshWeightPaintHeatmap();
                    return;
                }
            }
        }

        private void UpdateSelectedJointEditorUI()
        {
            if (_boxJointOverrideEditor == null) return;
            if (_selectedChain == null)
            {
                _boxJointOverrideEditor.Visible = false;
                return;
            }

            var bones = GetActiveChainBoneNames(_selectedChain);
            if (_selectedChainJointIndex < 0 || _selectedChainJointIndex >= bones.Count)
            {
                _boxJointOverrideEditor.Visible = false;
                return;
            }

            _boxJointOverrideEditor.Visible = true;
            _isUpdatingJointEditor = true;
            try
            {
                int k = _selectedChainJointIndex;
                string bName = bones[k];
                string appName = (_selectedChain.AppendedHeroBoneNames != null && k < _selectedChain.AppendedHeroBoneNames.Count)
                    ? _selectedChain.AppendedHeroBoneNames[k]
                    : bName;
                var ov = _selectedChain.FindJointOverride(bName, appName);

                // Exact Source 2 / CustomJiggleBoneDriver / CustomModelExporter t-curve:
                // pinned/non-simulating joints sit at t = 0.0; simulating joints span (simCursor + 1) / simTotal.
                int simTotal = 0;
                int simRankForK = 0;
                for (int bi = 0; bi < bones.Count; bi++)
                {
                    string bnI = bones[bi];
                    string appI = (_selectedChain.AppendedHeroBoneNames != null && bi < _selectedChain.AppendedHeroBoneNames.Count)
                        ? _selectedChain.AppendedHeroBoneNames[bi]
                        : bnI;
                    bool simI = _selectedChain.FindJointOverride(bnI, appI)?.Simulate ?? true;
                    if (simI)
                    {
                        simTotal++;
                        if (bi == k) simRankForK = simTotal;
                    }
                }
                bool sim = ov?.Simulate ?? true;
                float t = (!sim || simTotal <= 0) ? 0f : simRankForK / (float)simTotal;
                var defResolved = PhysicsParamResolver.ResolveClothNode(_selectedChain, t, !sim, null);
                float goal = ov?.GoalStrength ?? defResolved.GoalStrengthInput;
                float damp = ov?.GoalDamping ?? defResolved.GoalDamping;
                float col = ov?.CollisionRadiusInches ?? defResolved.CollisionRadiusInches;
                float stray = ov?.StrayRadiusInches ?? defResolved.StrayRadiusInches;
                bool strayUnlim = stray < 0f;

                if (_lblSelectedJointTitle != null)
                    _lblSelectedJointTitle.Text = $"Bone: {bName} ({(k == 0 ? "Root" : $"Child {k}")})";
                _chkJointSimulate?.SetPressedNoSignal(sim);
                _sliderJointGoal?.SetValueNoSignal(goal);
                if (_lblValJointGoal != null) _lblValJointGoal.Text = $"{goal:F2}";
                _sliderJointDamp?.SetValueNoSignal(damp);
                if (_lblValJointDamp != null) _lblValJointDamp.Text = $"{damp:F2}";
                _sliderJointColRad?.SetValueNoSignal(col);
                if (_lblValJointColRad != null) _lblValJointColRad.Text = $"{col:F1} in";
                _chkJointStrayUnlimited?.SetPressedNoSignal(strayUnlim);
                if (_sliderJointStray != null)
                {
                    _sliderJointStray.Editable = !strayUnlim;
                    _sliderJointStray.SetValueNoSignal(strayUnlim ? 40.0 : stray);
                }
                if (_lblValJointStray != null) _lblValJointStray.Text = strayUnlim ? "Unlimited (-1)" : $"{stray:F1} in";
            }
            finally
            {
                _isUpdatingJointEditor = false;
            }
        }

        private void ResetSelectedChainJointOverride()
        {
            if (_selectedChain == null || _selectedChain.JointOverrides == null) return;
            var bones = GetActiveChainBoneNames(_selectedChain);
            if (_selectedChainJointIndex < 0 || _selectedChainJointIndex >= bones.Count) return;
            string bName = bones[_selectedChainJointIndex];
            _selectedChain.JointOverrides.RemoveAll(j => j != null && string.Equals(j.BoneName, bName, StringComparison.OrdinalIgnoreCase));
            ApplyChainParamsLiveToDriver();
            RefreshChainJointListUI();
            if (_showColliders) RedrawColliderWireframe();
        }

        private void ResetAllSelectedChainJointOverrides()
        {
            if (_selectedChain == null) return;
            int count = _selectedChain.JointOverrides?.Count ?? 0;
            _selectedChain.JointOverrides?.Clear();
            ApplyChainParamsLiveToDriver();
            RefreshChainJointListUI();
            UpdateSelectedJointEditorUI();
            if (_showColliders) RedrawColliderWireframe();
            SetBottomStatus(count > 0
                ? $"Cleared {count} per-bone override(s) on '{_selectedChain.RootSourceBone}'."
                : $"No per-bone overrides to clear on '{_selectedChain.RootSourceBone}'.", StatusTone.Info);
        }

        private void SyncClothSubdivisionCardUI()
        {
            if (_boxClothSubdivCard == null) return;
            var effSim = _selectedChain != null
                ? PhysicsParamResolver.ResolveEffectiveSimulationKind(_selectedChain)
                : SimulationKind.Cloth;
            if (_selectedChain == null || _selectedChain.IsSynthetic || effSim != SimulationKind.ProxyCloth)
            {
                _boxClothSubdivCard.Visible = false;
                return;
            }
            _boxClothSubdivCard.Visible = true;
            int lvl = Math.Clamp(_selectedChain.ClothSubdivisionLevel, 1, 3);
            for (int i = 0; i < _clothSubdivButtons.Length; i++)
                _clothSubdivButtons[i]?.SetPressedNoSignal((i + 1) == lvl);

            if (_lblClothSubdivBadge != null)
            {
                var sibs = GetSiblingGroupChains(_selectedChain);
                int origCols = Math.Max(1, sibs.Count);
                int origRows = Math.Max(2, GetActiveChainBoneNames(_selectedChain).Count);
                int origBones = origCols * origRows;
                if (lvl <= 1)
                {
                    _lblClothSubdivBadge.Text = $"1× Original ({origBones} bones)";
                }
                else
                {
                    int colSub = origCols == 1 ? 1 : lvl;
                    while (colSub > 1 && origCols * colSub > 24) colSub--;
                    int estCols = origCols == 1 ? 1 : (_selectedChain.OpenSheet ? (origCols - 1) * colSub + 1 : origCols * colSub);
                    int estRows = Math.Clamp(origRows * lvl, origRows, 9);
                    _lblClothSubdivBadge.Text = $"{lvl}× ({origBones} → ~{estCols * estRows} bones)";
                }
            }
        }

        private void OnClothSubdivisionLevelSelected(int level)
        {
            if (_isUpdatingChainInspector || _selectedChain == null) return;
            int clamped = Math.Clamp(level, 1, 3);
            var group = GetSiblingGroupChains(_selectedChain);
            if (!group.Contains(_selectedChain)) group.Add(_selectedChain);

            int updated = 0;
            foreach (var ch in group)
            {
                if (ch == null) continue;
                if (ch.ClothSubdivisionLevel != clamped)
                {
                    ch.ClothSubdivisionLevel = clamped;
                    updated++;
                }
            }
            SyncClothSubdivisionCardUI();
            if (updated > 0)
            {
                _baselineSkinOverrides.Clear();
                MarkRemapStaleAndRefresh();
                RefreshClothingChainsPanel();
                string label = clamped == 1 ? "1× Original" : (clamped == 2 ? "2× Medium" : "3× High (Yamato / Geist)");
                SetBottomStatus($"Set Cloth Mesh Subdivision to {label} across {group.Count} chain(s) — live preview rebuilt.", StatusTone.Success);
            }
        }

        private void SetPhysicsStressTestPose(float headPitchDeg, float crouchLeanDeg, bool walkShake, bool stopVent = false)
        {
            _stressHeadPitchDeg = headPitchDeg;
            _stressCrouchLeanDeg = crouchLeanDeg;
            _stressWalkBackShake = walkShake;
            _sliderStressHeadPitch?.SetValueNoSignal(headPitchDeg);
            if (_lblValStressHeadPitch != null) _lblValStressHeadPitch.Text = $"{headPitchDeg:+0;-0;0}°";
            _sliderStressCrouchLean?.SetValueNoSignal(crouchLeanDeg);
            if (_lblValStressCrouchLean != null) _lblValStressCrouchLean.Text = $"{crouchLeanDeg:F0}°";
            _btnStressWalkShake?.SetPressedNoSignal(walkShake);
            if (stopVent)
            {
                _stressTorsoTwistDeg = 0f;
                _stressTorsoTwistLoop = false;
                _stressTorsoTwistPhase = 0f;
                _stressBodySpin = false;
                _stressBodySpinPhase = 0f;
                _sliderStressTorsoTwist?.SetValueNoSignal(0.0);
                if (_lblValStressTorsoTwist != null) _lblValStressTorsoTwist.Text = "0°";
                _btnStressTorsoTwistLoop?.SetPressedNoSignal(false);
                _btnStressBodySpin?.SetPressedNoSignal(false);
                _optStressMotionMode?.Select(0);
                if (_boxStressVentOptions != null) _boxStressVentOptions.Visible = false;
                if (_stressHasSavedHeroRot && _previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                {
                    _previewHeroClone.Basis = _stressSavedHeroBasis;
                    _stressHasSavedHeroRot = false;
                }
                _stressDeepCrouch = false;
                _stressSideSlide = false;
                _stressSideSlideTimer = 0f;
                _btnStressDeepCrouch?.SetPressedNoSignal(false);
                _btnStressSideSlide?.SetPressedNoSignal(false);
                SetVentStressMode(VentStressMode.None);
                _stressLastBonePose.Clear();
                if (!(_previewAnimPlayer?.IsPlaying() ?? false))
                    ResetStressTestBonesToRest();
            }
            if (!walkShake && _stressHasSavedHeroPos && _previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
            {
                _previewHeroClone.Position = _stressSavedHeroPos;
                _stressHasSavedHeroPos = false;
            }
        }

        private void SetVentStressMode(VentStressMode mode)
        {
            _stressVentMode = mode;
            _stressVentTimer = 0f;
            _btnStressVentMid?.SetPressedNoSignal(mode == VentStressMode.MidMap1000);
            _btnStressVentEndgame?.SetPressedNoSignal(mode == VentStressMode.Endgame1200);
            if (mode == VentStressMode.None)
            {
                var drv = DeadlockPlayground.Animation.CustomJiggleBoneDriver.FindOn(_previewHeroClone);
                if (drv != null)
                {
                    drv.SetVirtualHeroVelocity(Vector3.Zero, active: false);
                    drv.StrictValveSingleIterationMode = false;
                }
                if (_lblStressVentTelemetry != null)
                {
                    _lblStressVentTelemetry.Text = "Idle — Launch a Deadlock air vent (35–42 m/s) to test high-speed tunneling.";
                    _lblStressVentTelemetry.AddThemeColorOverride("font_color", ImporterStyle.HintColor);
                }
            }
        }

        /// <summary>
        /// Applies procedural Look Up / Crouch Forward Lean / Backward-Walk oscillation / Deadlock Air Vent
        /// ballistic launch impulses in _Process so artists can stress-test hair/cloth physics and body capsules
        /// live without launching Deadlock. Returns true if any stress-test pose or motion is currently active.
        /// </summary>
        private void ApplyStressMotionModeSelection(int modeId)
        {
            // Reset all motion modes cleanly before activating the selected one
            _stressTorsoTwistLoop = false;
            _stressTorsoTwistPhase = 0f;
            _stressBodySpin = false;
            _stressBodySpinPhase = 0f;
            _stressWalkBackShake = false;
            _stressDeepCrouch = false;
            _stressSideSlide = false;
            _stressSideSlideTimer = 0f;
            if (_stressHasSavedHeroPos && _previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
            {
                _previewHeroClone.Position = _stressSavedHeroPos;
                _stressHasSavedHeroPos = false;
            }
            if (_stressHasSavedHeroRot && _previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
            {
                _previewHeroClone.Basis = _stressSavedHeroBasis;
                _stressHasSavedHeroRot = false;
            }
            SetVentStressMode(VentStressMode.None);

            switch (modeId)
            {
                case 1: _stressTorsoTwistLoop = true; break;
                case 2: _stressBodySpin = true; break;
                case 3: _stressWalkBackShake = true; break;
                case 4: _stressDeepCrouch = true; break;
                case 5: _stressSideSlide = true; break;
                case 6: SetVentStressMode(VentStressMode.MidMap1000); break;
                case 7: SetVentStressMode(VentStressMode.Endgame1200); break;
            }
            if (_boxStressVentOptions != null)
                _boxStressVentOptions.Visible = (modeId == 6 || modeId == 7 || modeId == 5);
        }

        private bool ApplyPhysicsStressTestInProcess(double delta)
        {
            if (_previewHeroSkeleton == null || !GodotObject.IsInstanceValid(_previewHeroSkeleton)) return false;

            // If _previewHeroClone was rebuilt during a live re-rig, clear stale saved transforms/bone poses!
            if (!ReferenceEquals(_stressTrackedHeroClone, _previewHeroClone))
            {
                _stressTrackedHeroClone = _previewHeroClone;
                _stressHasSavedHeroPos = false;
                _stressHasSavedHeroRot = false;
                _stressLastBonePose.Clear();
                _stressSavedBonePoses.Clear();
            }

            // Smoothly sweep current stress pose toward target (~240 deg/s) so preset clicks behave
            // like real mouse look / crouch transitions instead of teleporting hair/skirt through the body.
            float stepDeg = MathF.Max(1f, (float)delta * 240f);
            _stressCurHeadPitchDeg = Mathf.MoveToward(_stressCurHeadPitchDeg, _stressHeadPitchDeg, stepDeg);
            _stressCurCrouchLeanDeg = Mathf.MoveToward(_stressCurCrouchLeanDeg, _stressCrouchLeanDeg, stepDeg);
            float targetTorsoTwist = _stressTorsoTwistDeg;
            if (_stressTorsoTwistLoop)
            {
                _stressTorsoTwistPhase += (float)delta * 2.4f;
                targetTorsoTwist = MathF.Sin(_stressTorsoTwistPhase) * 55.0f;
            }
            _stressCurTorsoTwistDeg = Mathf.MoveToward(_stressCurTorsoTwistDeg, targetTorsoTwist, stepDeg);
            float targetDeepCrouch = (_stressDeepCrouch || (_stressSideSlide && _stressSideSlideTimer >= 1.4f)) ? 1.0f : 0.0f;
            _stressCurDeepCrouchBlend = Mathf.MoveToward(_stressCurDeepCrouchBlend, targetDeepCrouch, (float)delta * 4.5f);

            bool anyActive = MathF.Abs(_stressHeadPitchDeg) > 0.25f ||
                             MathF.Abs(_stressCrouchLeanDeg) > 0.25f ||
                             MathF.Abs(_stressTorsoTwistDeg) > 0.25f ||
                             MathF.Abs(_stressCurHeadPitchDeg) > 0.25f ||
                             MathF.Abs(_stressCurCrouchLeanDeg) > 0.25f ||
                             MathF.Abs(_stressCurTorsoTwistDeg) > 0.25f ||
                             _stressTorsoTwistLoop ||
                             _stressBodySpin ||
                             _stressDeepCrouch ||
                             _stressCurDeepCrouchBlend > 0.005f ||
                             _stressSideSlide ||
                             _stressWalkBackShake ||
                             _stressVentMode != VentStressMode.None;

            if (!anyActive)
            {
                if (_stressPoseWasActive)
                {
                    _stressPoseWasActive = false;
                    var drv = DeadlockPlayground.Animation.CustomJiggleBoneDriver.FindOn(_previewHeroClone);
                    if (drv != null)
                    {
                        drv.SetVirtualHeroVelocity(Vector3.Zero, active: false);
                        drv.StrictValveSingleIterationMode = false;
                    }
                    if (_stressHasSavedHeroPos && _previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                    {
                        _previewHeroClone.Position = _stressSavedHeroPos;
                        _stressHasSavedHeroPos = false;
                    }
                    if (_stressHasSavedHeroRot && _previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                    {
                        _previewHeroClone.Basis = _stressSavedHeroBasis;
                        _stressHasSavedHeroRot = false;
                    }
                    _stressLastBonePose.Clear();
                    if (!(_previewAnimPlayer?.IsPlaying() ?? false))
                    {
                        ResetStressTestBonesToRest();
                        if (_showColliders) RedrawColliderWireframe();
                        if (_showBones) RedrawBoneWireframeColorCoded();
                    }
                }
                return false;
            }

            _stressPoseWasActive = true;
            bool animPlaying = _previewAnimPlayer?.IsPlaying() ?? false;

            // 1. Optional backward-walk / dash oscillation along hero Z axis
            if (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
            {
                if (_stressWalkBackShake)
                {
                    if (!_stressHasSavedHeroPos)
                    {
                        _stressSavedHeroPos = _previewHeroClone.Position;
                        _stressHasSavedHeroPos = true;
                    }
                    _stressShakePhase += (float)delta * 3.8f;
                    // Smooth back-and-forth surge (~0.45 m) to induce backward-walk inertial swing
                    float zOff = MathF.Sin(_stressShakePhase) * 0.45f;
                    _previewHeroClone.Position = _stressSavedHeroPos + new Vector3(0f, 0f, zOff);
                }

                if (_stressBodySpin)
                {
                    if (!_stressHasSavedHeroRot)
                    {
                        _stressSavedHeroBasis = _previewHeroClone.Basis.Orthonormalized();
                        _stressHasSavedHeroRot = true;
                    }
                    // Apply pure world-Up yaw via Basis composition (never Euler += Y, which tilts tilted rigs horizontal!)
                    _stressBodySpinPhase = (_stressBodySpinPhase + (float)delta * 2.6f) % Mathf.Tau;
                    _previewHeroClone.Basis = (new Basis(Vector3.Up, _stressBodySpinPhase) * _stressSavedHeroBasis).Orthonormalized();
                }
                else if (_stressHasSavedHeroRot)
                {
                    _previewHeroClone.Basis = _stressSavedHeroBasis;
                    _stressHasSavedHeroRot = false;
                }

                // 1b. Deadlock Air Vent (trigger_catapult) ballistic simulation via exact inertial frame injection
                var jiggleDrv = DeadlockPlayground.Animation.CustomJiggleBoneDriver.FindOn(_previewHeroClone);
                if (jiggleDrv != null)
                {
                    if (_stressVentMode != VentStressMode.None)
                    {
                        // Exact dl_midtown.vpk trigger_catapult profiles under sv_gravity = 800 in/s² (20.32 m/s²):
                        //   MidMap1000:  vh = 1000 in/s (25.40 m/s), vz = 929 in/s (23.60 m/s) -> |v0| = 34.7 m/s (1365 in/s)
                        //   Endgame1200: vh = 1200 in/s (30.48 m/s), vz = 1142 in/s (29.00 m/s) -> |v0| = 42.1 m/s (1657 in/s)
                        bool isEndgame = _stressVentMode == VentStressMode.Endgame1200;
                        float vHoriz = isEndgame ? 30.48f : 25.40f;
                        float vUp = _stressVentDirIndex == 3
                            ? (isEndgame ? 38.00f : 31.50f)
                            : (isEndgame ? 29.00f : 23.60f);
                        float flightDuration = (2.0f * vUp) / DeadlockPlayerGravityMetersPerSecSq;
                        const float settleDuration = 0.75f;

                        Vector3 localHorizDir = _stressVentDirIndex switch
                        {
                            1 => new Vector3(0f, 0f, 1f),   // Forward + Up (+Z, +Y)
                            2 => new Vector3(1f, 0f, 0f),   // Side + Up (+X, +Y)
                            3 => Vector3.Zero,              // Pure Vertical Burst (+Y)
                            _ => new Vector3(0f, 0f, -1f)   // Backward + Up (-Z, +Y) — worst case for back hair!
                        };

                        Basis heroBasis = _previewHeroClone.GlobalTransform.Basis.Orthonormalized();
                        jiggleDrv.StrictValveSingleIterationMode = _stressStrictValve1Pass;

                        if (_stressVentTimer < flightDuration)
                        {
                            float vy = vUp - DeadlockPlayerGravityMetersPerSecSq * _stressVentTimer;
                            Vector3 localVel = localHorizDir * vHoriz + new Vector3(0f, vy, 0f);
                            Vector3 worldVel = heroBasis * localVel;
                            jiggleDrv.SetVirtualHeroVelocity(worldVel, active: true);

                            if (_lblStressVentTelemetry != null)
                            {
                                float speedMs = localVel.Length();
                                float speedInS = speedMs / 0.0254f;
                                string phase = _stressVentTimer < 0.08f ? "LAUNCH IMPULSE!" : "BALLISTIC FLIGHT";
                                _lblStressVentTelemetry.Text = $"{phase}  |  {speedMs:F1} m/s ({speedInS:F0} in/s)  |  vy: {vy:+0.0;-0.0} m/s  |  t: {_stressVentTimer:F2}/{flightDuration:F2}s";
                                _lblStressVentTelemetry.AddThemeColorOverride("font_color",
                                    _stressVentTimer < 0.08f ? new Color(1.0f, 0.58f, 0.24f) : new Color(0.45f, 0.88f, 0.98f));
                            }
                        }
                        else if (_stressVentTimer < flightDuration + settleDuration)
                        {
                            // Keep active=true with Zero velocity so the first landing substep delivers the exact
                            // 1-tick landing impact deceleration impulse (+v_land * dt), then settles cleanly.
                            jiggleDrv.SetVirtualHeroVelocity(Vector3.Zero, active: true);
                            if (_lblStressVentTelemetry != null)
                            {
                                bool isImpact = (_stressVentTimer - flightDuration) < 0.10f;
                                _lblStressVentTelemetry.Text = isImpact
                                    ? "LANDING IMPACT!  |  0.0 m/s  |  Checking post-impact clipping..."
                                    : "SETTLING  |  0.0 m/s  |  Looping next launch...";
                                _lblStressVentTelemetry.AddThemeColorOverride("font_color",
                                    isImpact ? new Color(1.0f, 0.42f, 0.42f) : ImporterStyle.HintColor);
                            }
                        }

                        _stressVentTimer += (float)delta;
                        if (_stressVentTimer >= flightDuration + settleDuration)
                        {
                            _stressVentTimer = 0f;
                        }
                    }
                    else if (_stressSideSlide)
                    {
                        // Deadlock lateral strafe (+-8.5 m/s) + crouch-slide burst (14.5 m/s diagonal deceleration)
                        // so skirt/coat lateral tension and slide stretching are exposed honestly 1:1 in Godot!
                        const float cycleDur = 3.2f;
                        _stressSideSlideTimer = (_stressSideSlideTimer + (float)delta) % cycleDur;
                        Vector3 localVel;
                        string phaseLabel;
                        if (_stressSideSlideTimer < 0.70f)
                        {
                            localVel = new Vector3(8.5f, 0f, 0f);
                            phaseLabel = "STRAFE LEFT  |  8.5 m/s (335 in/s)";
                        }
                        else if (_stressSideSlideTimer < 1.40f)
                        {
                            localVel = new Vector3(-8.5f, 0f, 0f);
                            phaseLabel = "STRAFE RIGHT  |  8.5 m/s (335 in/s)";
                        }
                        else if (_stressSideSlideTimer < 2.60f)
                        {
                            float slideU = (_stressSideSlideTimer - 1.40f) / 1.20f;
                            float speed = Mathf.Lerp(14.5f, 1.5f, slideU);
                            localVel = new Vector3(0.65f, 0f, 0.76f) * speed;
                            phaseLabel = $"CROUCH SLIDE  |  {speed:F1} m/s ({speed / 0.0254f:F0} in/s)";
                        }
                        else
                        {
                            localVel = Vector3.Zero;
                            phaseLabel = "SLIDE STOP  |  0.0 m/s  |  Settling...";
                        }
                        Basis heroBasis = _previewHeroClone.GlobalTransform.Basis.Orthonormalized();
                        jiggleDrv.SetVirtualHeroVelocity(heroBasis * localVel, active: true);
                        jiggleDrv.StrictValveSingleIterationMode = false;
                        if (_lblStressVentTelemetry != null)
                        {
                            _lblStressVentTelemetry.Text = phaseLabel;
                            _lblStressVentTelemetry.AddThemeColorOverride("font_color", new Color(0.45f, 0.88f, 0.98f));
                        }
                    }
                    else
                    {
                        jiggleDrv.SetVirtualHeroVelocity(Vector3.Zero, active: false);
                        jiggleDrv.StrictValveSingleIterationMode = false;
                    }
                }
            }

            // 2. Apply procedural forward crouch lean (spine_1..3) and head/neck pitch (positive = look up)
            Godot.Animation activeAnim = null;
            if (animPlaying && _previewAnimPlayer != null && !string.IsNullOrEmpty(_previewAnimPlayer.CurrentAnimation) &&
                _previewAnimPlayer.HasAnimation(_previewAnimPlayer.CurrentAnimation))
            {
                activeAnim = _previewAnimPlayer.GetAnimation(_previewAnimPlayer.CurrentAnimation);
            }

            bool AnimHasRotationTrack(string boneName)
            {
                if (activeAnim == null) return false;
                int tc = activeAnim.GetTrackCount();
                string suffix = ":" + boneName;
                for (int t = 0; t < tc; t++)
                {
                    if (activeAnim.TrackGetType(t) != Godot.Animation.TrackType.Rotation3D) continue;
                    string path = activeAnim.TrackGetPath(t).ToString();
                    if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }

            int FindBoneCI(params string[] names)
            {
                foreach (string nm in names)
                {
                    int exact = _previewHeroSkeleton.FindBone(nm);
                    if (exact >= 0) return exact;
                }
                int bc = _previewHeroSkeleton.GetBoneCount();
                for (int i = 0; i < bc; i++)
                {
                    string bn = _previewHeroSkeleton.GetBoneName(i);
                    foreach (string nm in names)
                    {
                        if (bn.Equals(nm, StringComparison.OrdinalIgnoreCase)) return i;
                    }
                }
                return -1;
            }

            void ApplyHeroPitchYawToBone(float degAroundHeroRight, float degAroundHeroUp, params string[] boneNames)
            {
                int bIdx = FindBoneCI(boneNames);
                if (bIdx < 0) return;

                string resolvedName = _previewHeroSkeleton.GetBoneName(bIdx);
                int pIdx = _previewHeroSkeleton.GetBoneParent(bIdx);
                Basis parentGlobalBasis = (pIdx >= 0)
                    ? _previewHeroSkeleton.GetBoneGlobalPose(pIdx).Basis.Orthonormalized()
                    : Basis.Identity;

                bool keyedByAnim = animPlaying && AnimHasRotationTrack(resolvedName);
                Quaternion curPoseRot = _previewHeroSkeleton.GetBonePoseRotation(bIdx);
                Quaternion baseRot;
                if (keyedByAnim)
                {
                    // Guard against compounding deltaQ on top of our own previous frame when AnimationPlayer
                    // is paused (SpeedScale == 0), held at the end of a non-looping clip, or didn't advance this frame!
                    if (_stressLastBonePose.TryGetValue(bIdx, out var prev) &&
                        MathF.Abs(curPoseRot.Dot(prev.WrittenRot)) > 0.99995f)
                    {
                        baseRot = prev.BaseRot;
                    }
                    else
                    {
                        baseRot = curPoseRot;
                    }
                }
                else
                {
                    baseRot = _previewHeroSkeleton.GetBoneRest(bIdx).Basis.Orthonormalized().GetRotationQuaternion();
                }

                bool hasPitch = MathF.Abs(degAroundHeroRight) >= 0.05f;
                bool hasYaw = MathF.Abs(degAroundHeroUp) >= 0.05f;
                if (!hasPitch && !hasYaw)
                {
                    _stressLastBonePose.Remove(bIdx);
                    if (!keyedByAnim && _stressSavedBonePoses.TryGetValue(bIdx, out var savedBone) && savedBone.TouchedRot)
                    {
                        _previewHeroSkeleton.SetBonePoseRotation(bIdx, savedBone.SavedRot);
                        if (!savedBone.TouchedPos) _stressSavedBonePoses.Remove(bIdx);
                        else _stressSavedBonePoses[bIdx] = (savedBone.SavedPos, savedBone.SavedRot, savedBone.TouchedPos, false);
                    }
                    return;
                }

                if (!keyedByAnim)
                {
                    if (!_stressSavedBonePoses.TryGetValue(bIdx, out var saved))
                    {
                        _stressSavedBonePoses[bIdx] = (_previewHeroSkeleton.GetBonePosePosition(bIdx), curPoseRot, false, true);
                        baseRot = curPoseRot;
                    }
                    else
                    {
                        if (!saved.TouchedRot)
                            _stressSavedBonePoses[bIdx] = (saved.SavedPos, curPoseRot, saved.TouchedPos, true);
                        baseRot = saved.TouchedRot ? saved.SavedRot : curPoseRot;
                    }
                }

                Basis parentInv = parentGlobalBasis.Inverse();
                Quaternion deltaQ = Quaternion.Identity;
                if (hasYaw)
                {
                    Vector3 localUp = (parentInv * Vector3.Up).Normalized();
                    if (localUp.LengthSquared() >= 0.5f)
                        deltaQ = new Quaternion(localUp, Mathf.DegToRad(degAroundHeroUp)) * deltaQ;
                }
                if (hasPitch)
                {
                    // In Godot hero space (+Z forward, +Y up, +X hero left), rotating around +X by +angle pitches DOWN (forward lean),
                    // and rotating by -angle pitches UP (looking upward).
                    Vector3 localRight = (parentInv * Vector3.Right).Normalized();
                    if (localRight.LengthSquared() >= 0.5f)
                        deltaQ = new Quaternion(localRight, Mathf.DegToRad(degAroundHeroRight)) * deltaQ;
                }
                Quaternion finalRot = (deltaQ * baseRot).Normalized();
                _previewHeroSkeleton.SetBonePoseRotation(bIdx, finalRot);
                _stressLastBonePose[bIdx] = (baseRot, finalRot);
            }

            float totalCrouchLean = _stressCurCrouchLeanDeg + (_stressCurDeepCrouchBlend * 22.0f);
            ApplyHeroPitchYawToBone(totalCrouchLean * 0.30f, _stressCurTorsoTwistDeg * 0.20f, "spine_1");
            ApplyHeroPitchYawToBone(totalCrouchLean * 0.35f, _stressCurTorsoTwistDeg * 0.35f, "spine_2");
            ApplyHeroPitchYawToBone(totalCrouchLean * 0.35f, _stressCurTorsoTwistDeg * 0.45f, "spine_3");
            // Positive _stressCurHeadPitchDeg = Look Up => negative rotation around +X
            ApplyHeroPitchYawToBone(-_stressCurHeadPitchDeg * 0.30f, 0f, "neck_0", "neck");
            ApplyHeroPitchYawToBone(-_stressCurHeadPitchDeg * 0.70f, 0f, "head");

            // Procedural Deep Crouch (90° thigh forward lift + knee bend + pelvis drop) for live skirt-clipping testing
            if (_stressCurDeepCrouchBlend > 0.005f)
            {
                int pelIdx = FindBoneCI("pelvis");
                if (pelIdx >= 0)
                {
                    int pelParent = _previewHeroSkeleton.GetBoneParent(pelIdx);
                    Basis pelParentBasis = pelParent >= 0
                        ? _previewHeroSkeleton.GetBoneGlobalPose(pelParent).Basis.Orthonormalized()
                        : Basis.Identity;
                    Vector3 curPelPos = _previewHeroSkeleton.GetBonePosePosition(pelIdx);
                    Vector3 basePelPos;
                    if (animPlaying)
                    {
                        basePelPos = curPelPos;
                    }
                    else
                    {
                        if (!_stressSavedBonePoses.TryGetValue(pelIdx, out var savedPel))
                        {
                            _stressSavedBonePoses[pelIdx] = (curPelPos, _previewHeroSkeleton.GetBonePoseRotation(pelIdx), true, false);
                            basePelPos = curPelPos;
                        }
                        else
                        {
                            if (!savedPel.TouchedPos)
                                _stressSavedBonePoses[pelIdx] = (curPelPos, savedPel.SavedRot, true, savedPel.TouchedRot);
                            basePelPos = savedPel.TouchedPos ? savedPel.SavedPos : curPelPos;
                        }
                    }
                    Vector3 dropLocal = pelParentBasis.Inverse() * new Vector3(0f, -0.34f * _stressCurDeepCrouchBlend, 0f);
                    _previewHeroSkeleton.SetBonePosePosition(pelIdx, basePelPos + dropLocal);
                }
                // Rotate thighs forward (-80° around +X) and knees back (+95° around +X)
                ApplyHeroPitchYawToBone(-80.0f * _stressCurDeepCrouchBlend, 0f, "leg_upper_L");
                ApplyHeroPitchYawToBone(-80.0f * _stressCurDeepCrouchBlend, 0f, "leg_upper_R");
                ApplyHeroPitchYawToBone(95.0f * _stressCurDeepCrouchBlend, 0f, "leg_lower_L");
                ApplyHeroPitchYawToBone(95.0f * _stressCurDeepCrouchBlend, 0f, "leg_lower_R");
            }
            else
            {
                int pelIdx = FindBoneCI("pelvis");
                if (!animPlaying && pelIdx >= 0 && _stressSavedBonePoses.TryGetValue(pelIdx, out var savedPel) && savedPel.TouchedPos)
                {
                    _previewHeroSkeleton.SetBonePosePosition(pelIdx, savedPel.SavedPos);
                    if (!savedPel.TouchedRot) _stressSavedBonePoses.Remove(pelIdx);
                    else _stressSavedBonePoses[pelIdx] = (savedPel.SavedPos, savedPel.SavedRot, false, savedPel.TouchedRot);
                }
            }
            return true;
        }

        private void ResetStressTestBonesToRest()
        {
            if (_previewHeroSkeleton == null || !GodotObject.IsInstanceValid(_previewHeroSkeleton)) return;
            // Restore ONLY bones actually modified by Stress Test back to their saved pre-stress poses!
            // Never blindly overwrite pelvis with GetBoneRest(pelvis), which is raw Z-up (-90° horizontal) on Source 2 skeletons.
            foreach (var kv in _stressSavedBonePoses)
            {
                int bIdx = kv.Key;
                if (bIdx < 0 || bIdx >= _previewHeroSkeleton.GetBoneCount()) continue;
                if (kv.Value.TouchedPos)
                    _previewHeroSkeleton.SetBonePosePosition(bIdx, kv.Value.SavedPos);
                if (kv.Value.TouchedRot)
                    _previewHeroSkeleton.SetBonePoseRotation(bIdx, kv.Value.SavedRot);
            }
            _stressSavedBonePoses.Clear();
            _stressLastBonePose.Clear();
        }

        private void ApplyChainParamsLiveToDriver()
        {
            if (_previewHeroClone == null || !GodotObject.IsInstanceValid(_previewHeroClone)) return;
            // Tuning any physics preset, simulation mode (Cloth/ProxyCloth/Jiggle), or slider while
            // 3D joint edit mode is still active automatically exits Edit 3D so live physics unpauses!
            if (_isGizmoEditingSyntheticChain && !IsWeightPaintActive())
                SetSyntheticChainGizmoActive(false);
            var driver = DeadlockPlayground.Animation.CustomJiggleBoneDriver.FindOn(_previewHeroClone);
            driver?.UpdateChainParametersInPlace(_boneChains);
        }

        private (HSlider Slider, Label ValueLabel) AddExplainedSlider(
            Control parent,
            string title,
            string explanation,
            double min,
            double max,
            double step,
            string format,
            Action<double> onChanged)
        {
            var block = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            block.AddThemeConstantOverride("separation", 2);

            var hdr = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            hdr.AddThemeConstantOverride("separation", 6);
            var lblTitle = new Label
            {
                Text = title,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            ImporterStyle.ApplyFontSize(lblTitle, ImporterStyle.FontHint);
            hdr.AddChild(lblTitle);

            var lblVal = new Label
            {
                Text = min.ToString(format),
                HorizontalAlignment = HorizontalAlignment.Right,
                CustomMinimumSize = new Vector2(68, 0)
            };
            ImporterStyle.ApplyFontSize(lblVal, ImporterStyle.FontHint);
            _accentLabels.Add(lblVal);
            hdr.AddChild(lblVal);
            block.AddChild(hdr);

            var slider = new HSlider
            {
                MinValue = min,
                MaxValue = max,
                Step = step,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 22)
            };
            slider.ValueChanged += (v) => onChanged?.Invoke(v);
            block.AddChild(slider);

            var lblHint = new Label { Text = explanation };
            ImporterStyle.ApplyHintStyle(lblHint, wrap: true);
            _secondaryLabels.Add(lblHint);
            block.AddChild(lblHint);

            parent.AddChild(block);
            return (slider, lblVal);
        }

        private void RefreshUneditedCollidersClearanceLive()
        {
            if (_previewHeroSkeleton == null || !GodotObject.IsInstanceValid(_previewHeroSkeleton) ||
                _bodyCollisionCapsules == null || _bodyCollisionCapsules.Count == 0 ||
                _boneChains == null || _boneChains.Count == 0)
                return;
            BodyColliderAutoFitter.ApplyClothBindPoseClearance(_previewHeroSkeleton, _bodyCollisionCapsules, _boneChains);
            ApplyBodyCollidersLiveToDriver();
        }

        private void SetSelectedChainSimulationKind(SimulationKind kind)
        {
            if (_selectedChain == null) return;
            _selectedChain.Simulation = kind;
            var effKind = PhysicsParamResolver.ResolveEffectiveSimulationKind(_selectedChain);
            _selectedChain.Simulation = effKind;
            for (int i = 0; i < _optSelChainSim.ItemCount; i++)
            {
                if (_optSelChainSim.GetItemId(i) == (int)effKind)
                {
                    _optSelChainSim.Select(i);
                    break;
                }
            }
            SyncPhysicsTypeSegmentedUI(effKind);
            SyncClothSubdivisionCardUI();
            SyncModeAwareInspectorVisibility();
            ApplyChainParamsLiveToDriver();
            RefreshClothingChainsPanel();
        }

        private void SyncPhysicsTypeSegmentedUI(SimulationKind kind)
        {
            var effKind = _selectedChain != null
                ? PhysicsParamResolver.ResolveEffectiveSimulationKind(_selectedChain)
                : kind;
            bool isSynthetic = _selectedChain?.IsSynthetic == true;
            SimulationKind[] order = { SimulationKind.ProxyCloth, SimulationKind.Cloth, SimulationKind.Jiggle };
            for (int i = 0; i < _chainSimSegButtons.Length && i < order.Length; i++)
            {
                var b = _chainSimSegButtons[i];
                if (b == null) continue;
                bool active = order[i] == effKind;
                b.SetPressedNoSignal(active);
                b.ThemeTypeVariation = active ? "ImporterPrimaryButton" : "ToolbarButton";
                if (order[i] == SimulationKind.ProxyCloth)
                {
                    b.Disabled = isSynthetic;
                    b.TooltipText = isSynthetic
                        ? "Proxy Sheet is unavailable for standalone custom synthetic chains — use Cloth Chain or Jiggle Bounce for 1:1 in-game parity."
                        : "Stitches adjacent hair/skirt strands into a continuous Source 2 cloth sheet with cross-strand stabilization.";
                }
            }
            if (_lblSelChainSimHint != null)
            {
                _lblSelChainSimHint.Text = effKind switch
                {
                    SimulationKind.ProxyCloth => "Proxy Sheet: stitches neighbor strands into one smooth fabric sheet (best for multi-strand back hair, skirts, capes).",
                    SimulationKind.Cloth => isSynthetic
                        ? "Cloth Chain (1D Rope): independent bone strand with body-capsule collision and exact sculpted tip (matches Source 2 ClothChain 1:1; use Jiggle Bounce for a strict cone angle limit)."
                        : "Cloth Chain: independent flexible bone strand with body-capsule deflection (best for ponytails, tails, ribbons).",
                    _ => "Jiggle Bounce: spring-damper rotational bounce with strict cone Angle Limit and zero body-capsule collision (best for ears, horns, bust, pouches)."
                };
            }
            SyncModeAwareInspectorVisibility();
        }

        private void SyncModeAwareInspectorVisibility()
        {
            if (_selectedChain == null) return;
            var effSim = PhysicsParamResolver.ResolveEffectiveSimulationKind(_selectedChain);
            bool isSynthetic = _selectedChain.IsSynthetic;
            bool isJiggle = effSim == SimulationKind.Jiggle;
            bool isCloth = effSim == SimulationKind.Cloth;
            bool isProxy = effSim == SimulationKind.ProxyCloth;
            bool showAngleLimit = isJiggle || (isCloth && _selectedChain.EnableRibbonExtrude);

            static void SetSliderBlockVisible(HSlider slider, bool visible)
            {
                if (slider?.GetParent() is Control block)
                    block.Visible = visible;
            }

            SetSliderBlockVisible(_sliderSelColRadius, !isJiggle);
            if (_chkSelStrayUnlimited != null) _chkSelStrayUnlimited.Visible = !isJiggle;
            SetSliderBlockVisible(_sliderSelStrayRadius, !isJiggle);
            if (_chkSelPlanarizeBack != null) _chkSelPlanarizeBack.Visible = !isJiggle;
            if (_chkSelFloorCollision != null) _chkSelFloorCollision.Visible = !isJiggle;
            if (_chkSelOpenSheet != null) _chkSelOpenSheet.Visible = isProxy && !isSynthetic;
            if (_chkSelAnchorFreeRotate != null) _chkSelAnchorFreeRotate.Visible = isProxy && !isSynthetic;
            SetSliderBlockVisible(_sliderSelFriction, !isJiggle);
            SetSliderBlockVisible(_sliderSelAngleLimit, showAngleLimit);
            if (showAngleLimit && _sliderSelAngleLimit != null)
            {
                _sliderSelAngleLimit.MinValue = isJiggle ? 6.0 : PhysicsParamResolver.ClothChainMinHingeAngleDeg;
                _sliderSelAngleLimit.MaxValue = isJiggle ? 60.0 : PhysicsParamResolver.ClothChainMaxHingeAngleDeg;
                if (_sliderSelAngleLimit.GetParent() is Control angleBlock &&
                    angleBlock.GetChildCount() > 0 &&
                    angleBlock.GetChild(0) is Control hdr &&
                    hdr.GetChildCount() > 0 &&
                    hdr.GetChild(0) is Label lblAngleTitle)
                {
                    lblAngleTitle.Text = isJiggle ? "Max Cone Angle (°)" : "Ribbon Hinge Limit (°)";
                }
            }
            SetSliderBlockVisible(_sliderSelTwistRelax, isCloth);
            if (_boxClothExtrudeSection != null) _boxClothExtrudeSection.Visible = isCloth;
        }

        private void ToggleChainWeightPaintInPhysics(bool open)
        {
            if (open)
            {
                if (_selectedChain == null)
                {
                    _btnChainWeightPaintToggle?.SetPressedNoSignal(false);
                    return;
                }
                string boneToInspect = _selectedChain.AppendedHeroBoneNames?.FirstOrDefault() ?? _selectedChain.RootSourceBone;
                InspectWeightsForBone(boneToInspect);
            }
            else
            {
                if (_btnWeightPaintMode != null && _btnWeightPaintMode.ButtonPressed)
                    _btnWeightPaintMode.ButtonPressed = false;
            }
        }

        private void RefreshChainPaintQuickBones()
        {
            if (_boxTab3WeightBoneChips == null) return;
            foreach (Node child in _boxTab3WeightBoneChips.GetChildren()) child.QueueFree();
            if (_selectedChain == null) return;

            var names = new List<string>();
            if (!string.IsNullOrWhiteSpace(_selectedChain.AnchorHeroBone))
                names.Add(_selectedChain.AnchorHeroBone);
            var chainBones = _selectedChain.AppendedHeroBoneNames != null && _selectedChain.AppendedHeroBoneNames.Count > 0
                ? _selectedChain.AppendedHeroBoneNames
                : _selectedChain.SourceBoneNames;
            foreach (string bn in chainBones)
            {
                if (!string.IsNullOrWhiteSpace(bn) && !names.Contains(bn, StringComparer.OrdinalIgnoreCase))
                    names.Add(bn);
            }

            foreach (string bn in names)
            {
                var btn = new Button
                {
                    Text = bn,
                    ThemeTypeVariation = "ToolbarButton",
                    CustomMinimumSize = new Vector2(0, 28)
                };
                ImporterStyle.ApplyFontSize(btn, ImporterStyle.FontHint);
                string capName = bn;
                btn.Pressed += () =>
                {
                    PopulatePaintBoneDropdown();
                    if (_btnWeightPaintMode != null && !_btnWeightPaintMode.ButtonPressed)
                        _btnWeightPaintMode.ButtonPressed = true;
                    SelectPaintBoneByName(capName);
                };
                _boxTab3WeightBoneChips.AddChild(btn);
            }
        }

        private void SyncSelectedPresetCardUI()
        {
            if (_selectedChain == null) return;
            var preset = PhysicsPresetCatalog.Find(_selectedChain.PresetId);
            if (_lblSelectedPresetName != null)
            {
                _lblSelectedPresetName.Text = preset != null
                    ? $"{preset.DisplayName} ({preset.HeroReference})"
                    : "Custom (Manual Tuning)";
            }
            if (_lblSelectedPresetTag != null)
            {
                _lblSelectedPresetTag.Text = preset != null
                    ? preset.ShortTag
                    : $"{_selectedChain.Simulation} · Root {_selectedChain.StiffnessRoot:F2} · Tip {_selectedChain.StiffnessTip:F2} · Grav {_selectedChain.Gravity:F2}×";
            }
            if (_texSelectedPresetIcon != null)
            {
                _texSelectedPresetIcon.Texture = PhysicsPresetCatalog.LoadPresetTexture(preset);
            }
        }

        private void MarkSelectedChainCustomPreset()
        {
            if (_selectedChain == null) return;
            if (!string.Equals(_selectedChain.PresetId, PhysicsPresetCatalog.CustomId, StringComparison.OrdinalIgnoreCase))
            {
                _selectedChain.PresetId = PhysicsPresetCatalog.CustomId;
                SyncSelectedPresetCardUI();
            }
        }

        private void SyncAdvancedSlidersFromSelectedChain()
        {
            if (_selectedChain == null) return;
            bool prev = _isUpdatingChainInspector;
            _isUpdatingChainInspector = true;
            try
            {
                _sliderSelStiffRoot?.SetValueNoSignal(_selectedChain.StiffnessRoot);
                _sliderSelStiffTip?.SetValueNoSignal(_selectedChain.StiffnessTip);
                _sliderSelTaperPower?.SetValueNoSignal(_selectedChain.GoalTaperPower);
                _sliderSelColRadius?.SetValueNoSignal(_selectedChain.CollisionRadiusTipInches);
                float rfDisp = PhysicsParamResolver.ResolveRootGoalForce(_selectedChain.StiffnessRoot);
                float tfDisp = PhysicsParamResolver.ResolveTipGoalForce(_selectedChain.StiffnessTip, rfDisp);
                if (_lblValStiffRoot != null) _lblValStiffRoot.Text = $"{_selectedChain.StiffnessRoot:F2} (gF {rfDisp:F2})";
                if (_lblValStiffTip != null) _lblValStiffTip.Text = $"{_selectedChain.StiffnessTip:F2} (gF {tfDisp:F3})";
                if (_lblValTaperPower != null) _lblValTaperPower.Text = $"{_selectedChain.GoalTaperPower:F2}";
                if (_lblValColRadius != null) _lblValColRadius.Text = $"{_selectedChain.CollisionRadiusTipInches:F1} in";
                SyncSelectedPresetCardUI();
                SyncClothSubdivisionCardUI();
            }
            finally
            {
                _isUpdatingChainInspector = prev;
            }
        }

        private void EnsurePhysicsPresetPickerPopup()
        {
            if (_presetPickerPopup != null && GodotObject.IsInstanceValid(_presetPickerPopup)) return;

            _presetPickerPopup = new PopupPanel
            {
                Title = "Select Valve-Backed Physics Preset",
                Size = new Vector2I(940, 680),
                MinSize = new Vector2I(860, 620),
                MaxSize = new Vector2I(1040, 760)
            };
            AddChild(_presetPickerPopup);

            var margin = new MarginContainer
            {
                LayoutMode = 1,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill
            };
            margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            margin.AddThemeConstantOverride("margin_left", 18);
            margin.AddThemeConstantOverride("margin_right", 18);
            margin.AddThemeConstantOverride("margin_top", 14);
            margin.AddThemeConstantOverride("margin_bottom", 16);
            _presetPickerPopup.AddChild(margin);

            var rootVBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
            rootVBox.AddThemeConstantOverride("separation", 10);
            margin.AddChild(rootVBox);

            var lblHdr = new Label
            {
                Text = "Select Physics Preset",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            ImporterStyle.ApplyFontSize(lblHdr, 16);
            lblHdr.AddThemeColorOverride("font_color", PlaygroundThemeHelper.Parchment);
            _accentLabels.Add(lblHdr);
            rootVBox.AddChild(lblHdr);

            var lblSub = new Label
            {
                Text = "Calibrated from compiled Deadlock hero FeModels. Hover any card for physics details.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            lblSub.Text = "Calibrated from compiled Deadlock hero FeModels. Select a preset to inspect its description, then click Apply.";
            ImporterStyle.ApplyHintStyle(lblSub);
            _secondaryLabels.Add(lblSub);
            rootVBox.AddChild(lblSub);

            var scroll = new ScrollContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 440),
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            rootVBox.AddChild(scroll);

            _presetPickerGrid = new GridContainer
            {
                Columns = 4,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            _presetPickerGrid.AddThemeConstantOverride("h_separation", 10);
            _presetPickerGrid.AddThemeConstantOverride("v_separation", 10);
            scroll.AddChild(_presetPickerGrid);

            var cardThumbFrameStyle = new StyleBoxFlat
            {
                BgColor = new Color(0.08f, 0.10f, 0.09f, 0.92f),
                BorderColor = new Color(0.22f, 0.28f, 0.25f, 0.65f),
                BorderWidthLeft = 1,
                BorderWidthRight = 1,
                BorderWidthTop = 1,
                BorderWidthBottom = 1,
                CornerRadiusTopLeft = 8,
                CornerRadiusTopRight = 8,
                CornerRadiusBottomLeft = 8,
                CornerRadiusBottomRight = 8
            };

            _presetPickerCardButtons.Clear();
            foreach (var preset in PhysicsPresetCatalog.Presets)
            {
                var capturedPreset = preset;
                var cardBtn = new Button
                {
                    ThemeTypeVariation = "ToolbarButton",
                    ToggleMode = true,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    CustomMinimumSize = new Vector2(200, 158)
                };

                var pad = new MarginContainer
                {
                    LayoutMode = 1,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                };
                pad.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
                pad.AddThemeConstantOverride("margin_left", 8);
                pad.AddThemeConstantOverride("margin_right", 8);
                pad.AddThemeConstantOverride("margin_top", 8);
                pad.AddThemeConstantOverride("margin_bottom", 8);
                cardBtn.AddChild(pad);

                var col = new VBoxContainer
                {
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                    Alignment = BoxContainer.AlignmentMode.Center,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                };
                col.AddThemeConstantOverride("separation", 6);
                pad.AddChild(col);

                var thumbFrame = new PanelContainer
                {
                    CustomMinimumSize = new Vector2(92, 92),
                    SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
                    SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                };
                thumbFrame.AddThemeStyleboxOverride("panel", cardThumbFrameStyle);

                var thumbPad = new MarginContainer
                {
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                };
                thumbPad.AddThemeConstantOverride("margin_left", 5);
                thumbPad.AddThemeConstantOverride("margin_right", 5);
                thumbPad.AddThemeConstantOverride("margin_top", 5);
                thumbPad.AddThemeConstantOverride("margin_bottom", 5);
                thumbFrame.AddChild(thumbPad);

                var texRect = new TextureRect
                {
                    Texture = PhysicsPresetCatalog.LoadPresetTexture(preset),
                    CustomMinimumSize = new Vector2(82, 82),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                };
                thumbPad.AddChild(texRect);
                col.AddChild(thumbFrame);

                var textBox = new VBoxContainer
                {
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                };
                textBox.AddThemeConstantOverride("separation", 2);

                var lblName = new Label
                {
                    Text = preset.DisplayName,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    AutowrapMode = TextServer.AutowrapMode.Off,
                    ClipText = true,
                    TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                };
                ImporterStyle.ApplyFontSize(lblName, ImporterStyle.FontBody);
                lblName.AddThemeColorOverride("font_color", PlaygroundThemeHelper.Parchment);
                _accentLabels.Add(lblName);

                var lblHero = new Label
                {
                    Text = preset.HeroReference,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    AutowrapMode = TextServer.AutowrapMode.Off,
                    ClipText = true,
                    TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                };
                ImporterStyle.ApplyHintStyle(lblHero, wrap: false);
                _secondaryLabels.Add(lblHero);

                textBox.AddChild(lblName);
                textBox.AddChild(lblHero);
                col.AddChild(textBox);

                cardBtn.Pressed += () => SelectPresetInPickerModal(capturedPreset.Id);
                cardBtn.GuiInput += (ev) =>
                {
                    if (ev is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left && mb.DoubleClick)
                    {
                        SelectPresetInPickerModal(capturedPreset.Id);
                        ApplySelectedPresetFromPickerModal();
                    }
                };
                _presetPickerCardButtons[preset.Id] = cardBtn;
                _presetPickerGrid.AddChild(cardBtn);
            }

            // Selected Preset Details Preview Panel
            var detailPanel = new PanelContainer
            {
                ThemeTypeVariation = "CardPanel",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            var detailMargin = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            detailMargin.AddThemeConstantOverride("margin_left", 12);
            detailMargin.AddThemeConstantOverride("margin_right", 12);
            detailMargin.AddThemeConstantOverride("margin_top", 10);
            detailMargin.AddThemeConstantOverride("margin_bottom", 10);
            detailPanel.AddChild(detailMargin);

            var detailRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            detailRow.AddThemeConstantOverride("separation", 12);
            detailMargin.AddChild(detailRow);

            var detailThumbFrame = new PanelContainer
            {
                CustomMinimumSize = new Vector2(64, 64),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
            };
            detailThumbFrame.AddThemeStyleboxOverride("panel", cardThumbFrameStyle);
            _texPresetPickerPreview = new TextureRect
            {
                CustomMinimumSize = new Vector2(56, 56),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
            };
            detailThumbFrame.AddChild(_texPresetPickerPreview);
            detailRow.AddChild(detailThumbFrame);

            var detailTextCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            detailTextCol.AddThemeConstantOverride("separation", 3);
            _lblPresetPickerDetailTitle = new Label { Text = "Select a preset above" };
            ImporterStyle.ApplyFontSize(_lblPresetPickerDetailTitle, ImporterStyle.FontBody);
            _lblPresetPickerDetailTitle.AddThemeColorOverride("font_color", PlaygroundThemeHelper.Parchment);
            _lblPresetPickerDetailMeta = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.Off };
            ImporterStyle.ApplyHintStyle(_lblPresetPickerDetailMeta, wrap: false);
            _lblPresetPickerDetailDesc = new Label
            {
                Text = "Click any preset card to preview its physics behavior and calibration notes.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            ImporterStyle.ApplyHintStyle(_lblPresetPickerDetailDesc);
            detailTextCol.AddChild(_lblPresetPickerDetailTitle);
            detailTextCol.AddChild(_lblPresetPickerDetailMeta);
            detailTextCol.AddChild(_lblPresetPickerDetailDesc);
            detailRow.AddChild(detailTextCol);
            rootVBox.AddChild(detailPanel);

            // Footer: Cancel | Apply to This Bone Only (when group > 1) | Apply Preset / Apply to Active Group
            var footerRow = new HBoxContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                Alignment = BoxContainer.AlignmentMode.End
            };
            footerRow.AddThemeConstantOverride("separation", 8);
            var btnCancel = new Button
            {
                Text = "Cancel",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(104, 36)
            };
            btnCancel.Pressed += () => _presetPickerPopup.Hide();
            _btnPresetPickerApplySingle = new Button
            {
                Text = "Apply to This Bone Only",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(180, 36),
                Visible = false,
                TooltipText = "Apply this preset exclusively to the currently selected bone/chain without modifying sibling chains."
            };
            _btnPresetPickerApplySingle.Pressed += () => ApplySelectedPresetFromPickerModal(singleChainOnly: true);
            _btnPresetPickerApply = new Button
            {
                Text = "Apply Preset",
                ThemeTypeVariation = "ImporterPrimaryButton",
                CustomMinimumSize = new Vector2(150, 36),
                TooltipText = "Apply this preset to active physics chains in this group (disabled/static bones stay disabled)."
            };
            _btnPresetPickerApply.Pressed += () => ApplySelectedPresetFromPickerModal(singleChainOnly: false);
            footerRow.AddChild(btnCancel);
            footerRow.AddChild(_btnPresetPickerApplySingle);
            footerRow.AddChild(_btnPresetPickerApply);
            rootVBox.AddChild(footerRow);
        }

        private readonly Dictionary<string, Button> _presetPickerCardButtons = new(StringComparer.OrdinalIgnoreCase);
        private string _presetPickerSelectedId = "";
        private BoneChainDef _presetPickerSingleTarget;
        private TextureRect _texPresetPickerPreview;
        private Label _lblPresetPickerDetailTitle;
        private Label _lblPresetPickerDetailMeta;
        private Label _lblPresetPickerDetailDesc;
        private Button _btnPresetPickerApplySingle;
        private Button _btnPresetPickerApply;

        private void SelectPresetInPickerModal(string presetId)
        {
            var preset = PhysicsPresetCatalog.Find(presetId) ?? PhysicsPresetCatalog.Presets.FirstOrDefault();
            if (preset == null) return;
            _presetPickerSelectedId = preset.Id;
            foreach (var (id, btn) in _presetPickerCardButtons)
            {
                if (!GodotObject.IsInstanceValid(btn)) continue;
                bool active = string.Equals(id, preset.Id, StringComparison.OrdinalIgnoreCase);
                btn.SetPressedNoSignal(active);
                btn.ThemeTypeVariation = active ? "ImporterPrimaryButton" : "ToolbarButton";
            }
            if (_texPresetPickerPreview != null) _texPresetPickerPreview.Texture = PhysicsPresetCatalog.LoadPresetTexture(preset);
            if (_lblPresetPickerDetailTitle != null) _lblPresetPickerDetailTitle.Text = $"{preset.DisplayName}  ({preset.HeroReference})";
            if (_lblPresetPickerDetailMeta != null) _lblPresetPickerDetailMeta.Text = preset.ShortTag;
            if (_lblPresetPickerDetailDesc != null) _lblPresetPickerDetailDesc.Text = preset.Description;
            if (_btnPresetPickerApply != null) _btnPresetPickerApply.Disabled = false;
            if (_btnPresetPickerApplySingle != null) _btnPresetPickerApplySingle.Disabled = false;
        }

        private void ApplySelectedPresetFromPickerModal(bool singleChainOnly = false)
        {
            var preset = PhysicsPresetCatalog.Find(_presetPickerSelectedId);
            List<BoneChainDef> effectiveTargets;
            if (singleChainOnly && _presetPickerSingleTarget != null)
            {
                effectiveTargets = new List<BoneChainDef> { _presetPickerSingleTarget };
            }
            else
            {
                effectiveTargets = _presetPickerTargets ?? new List<BoneChainDef>();
            }

            if (preset != null && effectiveTargets.Count > 0)
            {
                bool anyPolicyChanged = false;
                int appliedCount = 0;
                foreach (var ch in effectiveTargets)
                {
                    if (ch == null) continue;
                    // Never auto-activate already disabled/static sibling chains when applying a group preset.
                    // Only activate the explicitly targeted single chain if the user picked a preset directly on it.
                    bool isPrimarySingle = ReferenceEquals(ch, _presetPickerSingleTarget);
                    if (ch.Policy != ChainPolicy.PreservePhysicsChain)
                    {
                        if (isPrimarySingle && (singleChainOnly || effectiveTargets.Count == 1))
                        {
                            ch.Policy = ChainPolicy.PreservePhysicsChain;
                            anyPolicyChanged = true;
                        }
                        else
                        {
                            continue;
                        }
                    }
                    PhysicsPresetCatalog.ApplyPresetToChain(ch, preset.Id, resetMacros: true);
                    appliedCount++;
                }
                if (appliedCount > 0)
                {
                    if (_isGizmoEditingSyntheticChain && !IsWeightPaintActive())
                    {
                        SetSyntheticChainGizmoActive(false);
                    }
                    if (anyPolicyChanged) MarkRemapStaleAndRefresh();
                    else
                    {
                        ApplyChainParamsLiveToDriver();
                        RefreshUneditedCollidersClearanceForCurrentChains();
                    }
                    RefreshClothingChainsPanel();
                    SetBottomStatus($"Applied preset '{preset.DisplayName} ({preset.HeroReference})' to {appliedCount} chain(s).", StatusTone.Success);
                }
                else
                {
                    SetBottomStatus("No active physics chains in this group to update (disabled bones were kept disabled).", StatusTone.Info);
                }
            }
            _presetPickerPopup?.Hide();
        }

        private List<BoneChainDef> GetSiblingGroupChains(BoneChainDef selected)
        {
            var targets = new List<BoneChainDef>();
            if (selected == null) return targets;
            targets.Add(selected);
            string selAnchor = selected.AnchorHeroBone ?? "";
            string selCat = selected.Category ?? "";
            foreach (var ch in _boneChains)
            {
                if (ch == null || ReferenceEquals(ch, selected) || IsRigidHubChain(ch)) continue;
                // Never include already disabled/static sibling chains so changing a preset never re-activates them
                if (ch.Policy != ChainPolicy.PreservePhysicsChain) continue;
                bool sameAnchor = string.Equals(ch.AnchorHeroBone ?? "", selAnchor, StringComparison.OrdinalIgnoreCase);
                bool sameCat = string.Equals(ch.Category ?? "", selCat, StringComparison.OrdinalIgnoreCase);
                if (sameAnchor && sameCat)
                    targets.Add(ch);
            }
            return targets;
        }

        private void OpenPhysicsPresetPicker(List<BoneChainDef> targets, Control anchorControl, BoneChainDef primarySingleTarget = null)
        {
            if (targets == null || targets.Count == 0) return;
            EnsurePhysicsPresetPickerPopup();

            // Filter out disabled sibling chains while always keeping an explicit single selected chain
            var activeTargets = new List<BoneChainDef>();
            foreach (var ch in targets)
            {
                if (ch == null) continue;
                if (ReferenceEquals(ch, primarySingleTarget) || ch.Policy == ChainPolicy.PreservePhysicsChain)
                    activeTargets.Add(ch);
            }
            if (activeTargets.Count == 0)
            {
                SetBottomStatus("All chains in this group are currently disabled. Enable a chain first or select one to apply a preset.", StatusTone.Info);
                return;
            }

            _presetPickerTargets = activeTargets;
            _presetPickerSingleTarget = primarySingleTarget ?? (activeTargets.Count == 1 ? activeTargets[0] : null);

            bool hasGroupChoice = _presetPickerSingleTarget != null && activeTargets.Count > 1;
            if (_btnPresetPickerApplySingle != null)
            {
                _btnPresetPickerApplySingle.Visible = hasGroupChoice;
                if (hasGroupChoice)
                    _btnPresetPickerApplySingle.Text = $"Apply to '{_presetPickerSingleTarget.Name}' Only";
            }
            if (_btnPresetPickerApply != null)
            {
                _btnPresetPickerApply.Text = activeTargets.Count > 1
                    ? $"Apply to Active Group ({activeTargets.Count})"
                    : "Apply Preset";
            }

            _presetPickerPopup.Title = activeTargets.Count > 1
                ? $"Select Physics Preset ({activeTargets.Count} active chains in group)"
                : $"Select Physics Preset ({activeTargets[0].Name})";
            string initialId = (_presetPickerSingleTarget ?? activeTargets[0])?.PresetId;
            if (string.IsNullOrEmpty(initialId) || PhysicsPresetCatalog.Find(initialId) == null)
                initialId = PhysicsPresetCatalog.Presets[0].Id;
            SelectPresetInPickerModal(initialId);
            _presetPickerPopup.PopupCentered(new Vector2I(940, 740));
        }

        private void ApplySelectedChainToSiblingGroup()
        {
            if (_selectedChain == null) return;
            int count = 0;
            string selAnchor = _selectedChain.AnchorHeroBone ?? "";
            foreach (var ch in _boneChains)
            {
                if (ch == null || ch == _selectedChain || IsRigidHubChain(ch)) continue;
                // Do not re-activate already disabled/static sibling chains
                if (ch.Policy != ChainPolicy.PreservePhysicsChain) continue;
                bool sameAnchor = string.Equals(ch.AnchorHeroBone ?? "", selAnchor, StringComparison.OrdinalIgnoreCase);
                bool sameCat = string.Equals(ch.Category ?? "", _selectedChain.Category ?? "", StringComparison.OrdinalIgnoreCase);
                if (!sameAnchor || !sameCat) continue;

                ch.Simulation = _selectedChain.Simulation;
                ch.PresetId = _selectedChain.PresetId;
                ch.MacroLooseness = _selectedChain.MacroLooseness;
                ch.MacroCollisionScale = _selectedChain.MacroCollisionScale;
                ch.GoalTaperPower = _selectedChain.GoalTaperPower;
                ch.StiffnessRoot = _selectedChain.StiffnessRoot;
                ch.StiffnessTip = _selectedChain.StiffnessTip;
                ch.Damping = _selectedChain.Damping;
                ch.Gravity = _selectedChain.Gravity;
                ch.CollisionRadiusTipInches = _selectedChain.CollisionRadiusTipInches;
                ch.StrayRadiusInches = _selectedChain.StrayRadiusInches;
                ch.TwistRelax = _selectedChain.TwistRelax;
                ch.AngleLimitDeg = _selectedChain.AngleLimitDeg;
                ch.PlanarizeBackBarrier = _selectedChain.PlanarizeBackBarrier;
                ch.FloorCollision = _selectedChain.FloorCollision;
                ch.AnchorFreeRotate = _selectedChain.AnchorFreeRotate;
                ch.OpenSheet = _selectedChain.OpenSheet;
                ch.ClothSubdivisionLevel = _selectedChain.ClothSubdivisionLevel;
                ch.Friction = _selectedChain.Friction;
                ch.EnableRibbonExtrude = _selectedChain.EnableRibbonExtrude;
                ch.ExtrudeRadiusInches = _selectedChain.ExtrudeRadiusInches;
                ch.ExtrudeForwardAxis = _selectedChain.ExtrudeForwardAxis;
                ch.ExtrudeTwistDeg = _selectedChain.ExtrudeTwistDeg;
                count++;
            }
            ApplyChainParamsLiveToDriver();
            RefreshUneditedCollidersClearanceForCurrentChains();
            RefreshClothingChainsPanel();
            SetBottomStatus($"Applied '{PhysicsPresetCatalog.GetDisplayLabel(_selectedChain.PresetId)}' to {count} active sibling chain(s).", StatusTone.Success);
        }

        /// <summary>
        /// Re-applies bind-pose clearance to non-user-edited body capsules whenever a chain preset changes
        /// (e.g. Short Hair 0.5 in -> Long Hair 2.4 in or Heavy Skirt 2.0 in) so live preview matches export 1:1.
        /// </summary>
        private void RefreshUneditedCollidersClearanceForCurrentChains()
        {
            if (_previewHeroSkeleton == null || !GodotObject.IsInstanceValid(_previewHeroSkeleton)) return;
            if (_bodyCollisionCapsules.Count == 0) return;
            var meshes = new List<MeshInstance3D>();
            CollectSkinnedSubmeshes(_previewRiggedContainer ?? _previewHeroClone, meshes);
            if (meshes.Count == 0) return;
            var fitted = BodyColliderAutoFitter.FitFromRiggedMeshes(
                _previewHeroSkeleton, meshes, _bodyCollisionCapsules, forceResetEdits: false, physicsChains: _boneChains);
            if (fitted == null || fitted.Count == 0) return;
            string prevSel = _selectedCollider?.BoneName;
            _bodyCollisionCapsules.Clear();
            _bodyCollisionCapsules.AddRange(fitted);
            _selectedCollider = !string.IsNullOrEmpty(prevSel)
                ? _bodyCollisionCapsules.FirstOrDefault(c => c.BoneName.Equals(prevSel, StringComparison.OrdinalIgnoreCase))
                : _bodyCollisionCapsules.FirstOrDefault();
            ApplyBodyCollidersLiveToDriver();
        }

        private void SetPhysicsSubView(int index)
        {
            SetBonesSubView(index == 1 ? 3 : 2);
        }

        private void SyncBodyCollidersFromRigResult(List<BodyCollisionCapsuleDef> fitted)
        {
            if (fitted == null || fitted.Count == 0) return;
            string prevSel = _selectedCollider?.BoneName;
            _bodyCollisionCapsules.Clear();
            foreach (var cap in fitted)
            {
                if (cap != null) _bodyCollisionCapsules.Add(cap.Clone());
            }
            _selectedCollider = !string.IsNullOrEmpty(prevSel)
                ? _bodyCollisionCapsules.FirstOrDefault(c => c.BoneName.Equals(prevSel, StringComparison.OrdinalIgnoreCase))
                : _bodyCollisionCapsules.FirstOrDefault();
            if (_selectedCollider == null && _bodyCollisionCapsules.Count > 0)
                _selectedCollider = _bodyCollisionCapsules[0];
        }

        private void RefreshBodyCollidersPanel()
        {
            if (_boxBodyCollidersList == null) return;
            foreach (Node ch in _boxBodyCollidersList.GetChildren()) ch.QueueFree();

            if (_btnShowCollidersInCard != null) _btnShowCollidersInCard.SetPressedNoSignal(_showColliders);

            if (_bodyCollisionCapsules.Count == 0)
            {
                if (_lblBodyCollidersSummary != null)
                    _lblBodyCollidersSummary.Text = "No body capsules fitted yet. Click 'Auto-Fit from Mesh' after rigging.";
                if (_boxColliderInspector != null) _boxColliderInspector.Visible = false;
                return;
            }

            int activeCount = _bodyCollisionCapsules.Count(c => c.Enabled);
            if (_lblBodyCollidersSummary != null)
                _lblBodyCollidersSummary.Text = $"{activeCount} / {_bodyCollisionCapsules.Count} capsules active in preview & Source 2 export.";

            if (_selectedCollider != null && !_bodyCollisionCapsules.Contains(_selectedCollider))
                _selectedCollider = null;
            if (_selectedCollider == null)
                _selectedCollider = _bodyCollisionCapsules[0];

            foreach (var cap in _bodyCollisionCapsules)
            {
                var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                row.AddThemeConstantOverride("separation", 6);

                var chk = new CheckBox
                {
                    ButtonPressed = cap.Enabled,
                    TooltipText = $"Enable / disable collider on {cap.BoneName}"
                };
                chk.Toggled += (on) =>
                {
                    cap.Enabled = on;
                    cap.IsUserEdited = true;
                    _selectedCollider = cap;
                    ApplyBodyCollidersLiveToDriver();
                    RefreshBodyCollidersPanel();
                };
                row.AddChild(chk);

                string shapeTag = cap.Shape == ColliderShapeKind.Box ? "[Box] " : "";
                string tag = cap.IsCustomCollider ? " · Custom" : (cap.IsUserEdited ? " · Edited" : "");
                var btn = new Button
                {
                    Text = $"{shapeTag}{cap.DisplayName}  ({cap.BoneName}{tag})",
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    ClipText = true,
                    Alignment = HorizontalAlignment.Left,
                    ToggleMode = true,
                    ButtonPressed = ReferenceEquals(cap, _selectedCollider),
                    CustomMinimumSize = new Vector2(0, 30),
                    TooltipText = $"Click to inspect & resize '{cap.DisplayName}' ({cap.BoneName})."
                };
                btn.Pressed += () =>
                {
                    _selectedCollider = cap;
                    RefreshBodyCollidersPanel();
                    _collidersDirty = true;
                    if (_showColliders) RedrawColliderWireframe();
                };
                row.AddChild(btn);
                _boxBodyCollidersList.AddChild(row);
            }

            SyncColliderInspector();
        }

        private void SyncColliderInspector()
        {
            if (_boxColliderInspector == null) return;
            if (_selectedCollider == null)
            {
                _boxColliderInspector.Visible = false;
                return;
            }
            _boxColliderInspector.Visible = true;
            _isUpdatingColliderInspector = true;
            try
            {
                bool isBox = _selectedCollider.Shape == ColliderShapeKind.Box;
                _lblSelectedColliderTitle.Text = isBox
                    ? $"Prop Box: {_selectedCollider.DisplayName}"
                    : $"Capsule: {_selectedCollider.DisplayName}";

                if (isBox)
                {
                    Vector3 full = _selectedCollider.EffectiveBoxHalfExtents * 2.0f;
                    _lblSelectedColliderBoneHint.Text = $"Bone: {_selectedCollider.BoneName} • Size {full.X:F2} × {full.Y:F2} × {full.Z:F2} m";
                }
                else
                {
                    _lblSelectedColliderBoneHint.Text = $"Bone: {_selectedCollider.BoneName} • Effective R0={_selectedCollider.EffectiveRadius0:F3}m, R1={_selectedCollider.EffectiveRadius1:F3}m";
                }

                if (_boxColCapsuleControls != null) _boxColCapsuleControls.Visible = !isBox;
                if (_boxColBoxControls != null) _boxColBoxControls.Visible = isBox;
                if (_btnDeleteCustomCol != null) _btnDeleteCustomCol.Visible = _selectedCollider.IsCustomCollider;

                if (_rowColParentBone != null && _optColParentBone != null)
                {
                    _rowColParentBone.Visible = _selectedCollider.IsCustomCollider;
                    if (_selectedCollider.IsCustomCollider)
                    {
                        _optColParentBone.Clear();
                        var candidates = new List<string> { "spine_2", "spine_3", "spine_1", "pelvis", "neck_0", "head", "arm_upper_L", "arm_upper_R", "leg_upper_L", "leg_upper_R" };
                        if (_previewHeroSkeleton != null && GodotObject.IsInstanceValid(_previewHeroSkeleton))
                        {
                            int bc = _previewHeroSkeleton.GetBoneCount();
                            for (int bi = 0; bi < bc; bi++)
                            {
                                string bn = _previewHeroSkeleton.GetBoneName(bi);
                                if (!string.IsNullOrWhiteSpace(bn) && !candidates.Contains(bn, StringComparer.OrdinalIgnoreCase))
                                    candidates.Add(bn);
                            }
                        }
                        int selIdx = 0;
                        for (int i = 0; i < candidates.Count; i++)
                        {
                            _optColParentBone.AddItem(candidates[i]);
                            if (candidates[i].Equals(_selectedCollider.BoneName, StringComparison.OrdinalIgnoreCase))
                                selIdx = i;
                        }
                        if (_optColParentBone.ItemCount > 0) _optColParentBone.Select(selIdx);
                    }
                }

                _sliderColRadiusScale.SetValueNoSignal(_selectedCollider.RadiusScale);
                _sliderColOffsetX?.SetValueNoSignal(_selectedCollider.LocalOffsetMeters.X);
                _sliderColOffsetY?.SetValueNoSignal(_selectedCollider.LocalOffsetMeters.Y);
                _sliderColOffsetZ.SetValueNoSignal(_selectedCollider.LocalOffsetMeters.Z);
                _sliderColRadius0.SetValueNoSignal(_selectedCollider.Radius0Meters);
                _sliderColRadius1.SetValueNoSignal(_selectedCollider.Radius1Meters);

                if (_lblValColRadiusScale != null) _lblValColRadiusScale.Text = $"{_selectedCollider.RadiusScale:F2}x";
                if (_lblValColOffsetX != null) _lblValColOffsetX.Text = $"{_selectedCollider.LocalOffsetMeters.X:+0.000;-0.000;0.000} m";
                if (_lblValColOffsetY != null) _lblValColOffsetY.Text = $"{_selectedCollider.LocalOffsetMeters.Y:+0.000;-0.000;0.000} m";
                if (_lblValColOffsetZ != null) _lblValColOffsetZ.Text = $"{_selectedCollider.LocalOffsetMeters.Z:+0.000;-0.000;0.000} m";
                if (_lblValColRadius0 != null) _lblValColRadius0.Text = $"{_selectedCollider.Radius0Meters:F3} m";
                if (_lblValColRadius1 != null) _lblValColRadius1.Text = $"{_selectedCollider.Radius1Meters:F3} m";

                if (isBox)
                {
                    Vector3 full = _selectedCollider.BoxHalfExtentsMeters * 2.0f;
                    _sliderColBoxW?.SetValueNoSignal(full.X);
                    _sliderColBoxH?.SetValueNoSignal(full.Y);
                    _sliderColBoxD?.SetValueNoSignal(full.Z);
                    if (_lblValColBoxW != null) _lblValColBoxW.Text = $"{full.X:F2} m";
                    if (_lblValColBoxH != null) _lblValColBoxH.Text = $"{full.Y:F2} m";
                    if (_lblValColBoxD != null) _lblValColBoxD.Text = $"{full.Z:F2} m";

                    _sliderColRotX?.SetValueNoSignal(_selectedCollider.LocalRotationDeg.X);
                    _sliderColRotY?.SetValueNoSignal(_selectedCollider.LocalRotationDeg.Y);
                    _sliderColRotZ?.SetValueNoSignal(_selectedCollider.LocalRotationDeg.Z);
                    if (_lblValColRotX != null) _lblValColRotX.Text = $"{_selectedCollider.LocalRotationDeg.X:F0}°";
                    if (_lblValColRotY != null) _lblValColRotY.Text = $"{_selectedCollider.LocalRotationDeg.Y:F0}°";
                    if (_lblValColRotZ != null) _lblValColRotZ.Text = $"{_selectedCollider.LocalRotationDeg.Z:F0}°";

                    _chkColPlanarizeBack?.SetPressedNoSignal(_selectedCollider.PlanarizeBackOnly);
                }
            }
            finally
            {
                _isUpdatingColliderInspector = false;
            }
        }

        private void OnAddCustomColliderPressed(ColliderShapeKind shape)
        {
            string defaultBone = "spine_2";
            if (_previewHeroSkeleton != null && GodotObject.IsInstanceValid(_previewHeroSkeleton))
            {
                if (_previewHeroSkeleton.FindBone(defaultBone) < 0)
                {
                    if (_previewHeroSkeleton.FindBone("spine_3") >= 0) defaultBone = "spine_3";
                    else if (_previewHeroSkeleton.FindBone("pelvis") >= 0) defaultBone = "pelvis";
                    else if (_previewHeroSkeleton.GetBoneCount() > 0) defaultBone = _previewHeroSkeleton.GetBoneName(0);
                }
            }

            int customNum = _bodyCollisionCapsules.Count(c => c.IsCustomCollider) + 1;
            var newCol = shape == ColliderShapeKind.Box
                ? new BodyCollisionCapsuleDef
                {
                    ColliderId = $"box_{Guid.NewGuid().ToString("N")[..6]}",
                    Shape = ColliderShapeKind.Box,
                    IsCustomCollider = true,
                    BoneName = defaultBone,
                    DisplayName = $"Back Prop Box {customNum}",
                    LocalOffsetMeters = new Vector3(0f, 0f, -0.18f),
                    BoxHalfExtentsMeters = new Vector3(0.14f, 0.16f, 0.09f),
                    LocalRotationDeg = Vector3.Zero,
                    PlanarizeBackOnly = true,
                    Enabled = true,
                    IsUserEdited = true
                }
                : new BodyCollisionCapsuleDef
                {
                    ColliderId = $"cap_{Guid.NewGuid().ToString("N")[..6]}",
                    Shape = ColliderShapeKind.Capsule,
                    IsCustomCollider = true,
                    BoneName = defaultBone,
                    DisplayName = $"Custom Capsule {customNum}",
                    Point0Local = new Vector3(0f, -0.10f, 0f),
                    Point1Local = new Vector3(0f, 0.10f, 0f),
                    Radius0Meters = 0.10f,
                    Radius1Meters = 0.10f,
                    LocalOffsetMeters = new Vector3(0f, 0f, -0.16f),
                    Enabled = true,
                    IsUserEdited = true
                };

            _bodyCollisionCapsules.Add(newCol);
            _selectedCollider = newCol;
            if (!_showColliders && _btnToggleColliders != null) _btnToggleColliders.ButtonPressed = true;
            ApplyBodyCollidersLiveToDriver();
            RefreshBodyCollidersPanel();
            SetBottomStatus($"Added '{newCol.DisplayName}' on '{newCol.BoneName}'. Adjust Width/Height/Depth & Offset to wrap the prop.", StatusTone.Success);
        }

        private void OnDeleteSelectedCustomColliderPressed()
        {
            if (_selectedCollider == null || !_selectedCollider.IsCustomCollider) return;
            string removedName = _selectedCollider.DisplayName;
            _bodyCollisionCapsules.Remove(_selectedCollider);
            _selectedCollider = _bodyCollisionCapsules.FirstOrDefault();
            ApplyBodyCollidersLiveToDriver();
            RefreshBodyCollidersPanel();
            SetBottomStatus($"Deleted custom collider '{removedName}'.", StatusTone.Info);
        }

        private void ApplyBodyCollidersLiveToDriver()
        {
            if (_previewHeroSkeleton != null && GodotObject.IsInstanceValid(_previewHeroSkeleton))
            {
                _previewHeroSkeleton.SetMeta(BodyColliderAutoFitter.SkeletonMetaKey,
                    BodyColliderAutoFitter.SerializeToJson(_bodyCollisionCapsules));
            }
            if (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
            {
                var driver = DeadlockPlayground.Animation.CustomJiggleBoneDriver.FindOn(_previewHeroClone);
                driver?.RegisterCollisionCapsules(_bodyCollisionCapsules);
            }
            if (_selectedCollider != null && _lblSelectedColliderBoneHint != null)
            {
                if (_selectedCollider.Shape == ColliderShapeKind.Box)
                {
                    Vector3 full = _selectedCollider.EffectiveBoxHalfExtents * 2.0f;
                    _lblSelectedColliderBoneHint.Text = $"Bone: {_selectedCollider.BoneName} • Size {full.X:F2} × {full.Y:F2} × {full.Z:F2} m";
                }
                else
                {
                    _lblSelectedColliderBoneHint.Text = $"Bone: {_selectedCollider.BoneName} • Effective R0={_selectedCollider.EffectiveRadius0:F3}m, R1={_selectedCollider.EffectiveRadius1:F3}m";
                }
            }
            _collidersDirty = true;
            if (_showColliders) RedrawColliderWireframe();
        }

        private void OnAutoFitCollidersPressed()
        {
            if (_previewHeroSkeleton == null || !GodotObject.IsInstanceValid(_previewHeroSkeleton))
            {
                ExecuteLiveRigUpdate();
                return;
            }
            var meshes = new List<MeshInstance3D>();
            CollectSkinnedSubmeshes(_previewRiggedContainer ?? _previewHeroClone, meshes);
            if (meshes.Count == 0)
            {
                ExecuteLiveRigUpdate();
                return;
            }
            string prevSel = _selectedCollider?.BoneName;
            var fitted = BodyColliderAutoFitter.FitFromRiggedMeshes(
                _previewHeroSkeleton, meshes, null, forceResetEdits: true, physicsChains: _boneChains);
            _bodyCollisionCapsules.Clear();
            _bodyCollisionCapsules.AddRange(fitted);
            _selectedCollider = !string.IsNullOrEmpty(prevSel)
                ? _bodyCollisionCapsules.FirstOrDefault(c => c.BoneName.Equals(prevSel, StringComparison.OrdinalIgnoreCase))
                : _bodyCollisionCapsules.FirstOrDefault();
            ApplyBodyCollidersLiveToDriver();
            RefreshBodyCollidersPanel();
            SetBottomStatus($"Auto-fitted {_bodyCollisionCapsules.Count} body collision capsules from mesh silhouette.", StatusTone.Success);
        }

        private void OnResetSelectedColliderPressed()
        {
            if (_selectedCollider == null || _previewHeroSkeleton == null) return;
            var meshes = new List<MeshInstance3D>();
            CollectSkinnedSubmeshes(_previewRiggedContainer ?? _previewHeroClone, meshes);
            var fresh = BodyColliderAutoFitter.FitFromRiggedMeshes(
                _previewHeroSkeleton, meshes, null, forceResetEdits: true, physicsChains: _boneChains);
            var match = fresh.FirstOrDefault(c => c.BoneName.Equals(_selectedCollider.BoneName, StringComparison.OrdinalIgnoreCase));
            if (match == null) return;
            _selectedCollider.Point0Local = match.Point0Local;
            _selectedCollider.Point1Local = match.Point1Local;
            _selectedCollider.Radius0Meters = match.Radius0Meters;
            _selectedCollider.Radius1Meters = match.Radius1Meters;
            _selectedCollider.RadiusScale = 1.0f;
            _selectedCollider.LocalOffsetMeters = Vector3.Zero;
            _selectedCollider.Enabled = true;
            _selectedCollider.IsUserEdited = false;
            ApplyBodyCollidersLiveToDriver();
            RefreshBodyCollidersPanel();
            SetBottomStatus($"Reset collider '{_selectedCollider.DisplayName}' to auto-fitted size.", StatusTone.Info);
        }

        private void OnMirrorSelectedColliderPressed()
        {
            if (_selectedCollider == null) return;
            if (!BodyColliderAutoFitter.TryMirrorSideCapsule(_bodyCollisionCapsules, _selectedCollider, _previewHeroSkeleton, out var twin) || twin == null)
            {
                SetBottomStatus("Mirror L <-> R applies to symmetric left/right capsules (clavicles & upper arms).", StatusTone.Info);
                return;
            }
            ApplyBodyCollidersLiveToDriver();
            RefreshBodyCollidersPanel();
            SetBottomStatus($"Mirrored '{_selectedCollider.BoneName}' -> '{twin.BoneName}'.", StatusTone.Success);
        }

        private static void CollectSkinnedSubmeshes(Node root, List<MeshInstance3D> output)
        {
            if (root == null || !GodotObject.IsInstanceValid(root)) return;
            if (root is MeshInstance3D mi && mi.Mesh != null && mi.Skin != null)
                output.Add(mi);
            foreach (Node ch in root.GetChildren())
                CollectSkinnedSubmeshes(ch, output);
        }

        private void CopySelectedChainToMirrorTwin()
        {
            if (_selectedChain == null) return;
            string n = _selectedChain.RootSourceBone;
            string twin = null;
            if (n.Contains("left", StringComparison.OrdinalIgnoreCase))
                twin = n.Replace("left", "right", StringComparison.OrdinalIgnoreCase);
            else if (n.Contains("right", StringComparison.OrdinalIgnoreCase))
                twin = n.Replace("right", "left", StringComparison.OrdinalIgnoreCase);
            else if (n.EndsWith("_L", StringComparison.OrdinalIgnoreCase))
                twin = n[..^2] + "_R";
            else if (n.EndsWith("_R", StringComparison.OrdinalIgnoreCase))
                twin = n[..^2] + "_L";
            else if (n.EndsWith(".l", StringComparison.OrdinalIgnoreCase))
                twin = n[..^2] + (n.EndsWith(".L") ? ".R" : ".r");
            else if (n.EndsWith(".r", StringComparison.OrdinalIgnoreCase))
                twin = n[..^2] + (n.EndsWith(".R") ? ".L" : ".l");

            if (string.IsNullOrEmpty(twin)) return;
            var target = _boneChains.FirstOrDefault(c => string.Equals(c.RootSourceBone, twin, StringComparison.OrdinalIgnoreCase));
            if (target == null) return;

            bool policyChanged = target.Policy != _selectedChain.Policy;
            target.Policy = _selectedChain.Policy;
            target.Simulation = _selectedChain.Simulation;
            target.PresetId = _selectedChain.PresetId;
            target.MacroLooseness = _selectedChain.MacroLooseness;
            target.MacroCollisionScale = _selectedChain.MacroCollisionScale;
            target.GoalTaperPower = _selectedChain.GoalTaperPower;
            target.StiffnessRoot = _selectedChain.StiffnessRoot;
            target.StiffnessTip = _selectedChain.StiffnessTip;
            target.Damping = _selectedChain.Damping;
            target.Gravity = _selectedChain.Gravity;
            target.CollisionRadiusTipInches = _selectedChain.CollisionRadiusTipInches;
            target.StrayRadiusInches = _selectedChain.StrayRadiusInches;
            target.TwistRelax = _selectedChain.TwistRelax;
            target.AngleLimitDeg = _selectedChain.AngleLimitDeg;
            if (policyChanged) MarkRemapStaleAndRefresh();
            else ApplyChainParamsLiveToDriver();
            RefreshClothingChainsPanel();
            SetBottomStatus($"Copied settings from '{_selectedChain.RootSourceBone}' to '{target.RootSourceBone}'.", StatusTone.Success);
        }

        private void OnPinCollarRootRigidPressed()
        {
            if (_selectedChain == null) return;
            int updated = 0;
            // Determine target toggle state from selected chain's root bone
            var selBones = GetActiveChainBoneNames(_selectedChain);
            if (selBones.Count == 0) return;
            var selRootOv = _selectedChain.FindJointOverride(selBones[0]);
            bool pinRigid = !(selRootOv?.Simulate.HasValue == true && !selRootOv.Simulate.Value);

            foreach (var ch in _boneChains)
            {
                if (ch == null || ch.Policy != ChainPolicy.PreservePhysicsChain) continue;
                if (ch.Simulation != _selectedChain.Simulation) continue;
                if (!string.Equals(ch.Category, _selectedChain.Category, StringComparison.OrdinalIgnoreCase)) continue;
                var bones = GetActiveChainBoneNames(ch);
                if (bones.Count < 2) continue;
                var ov = ch.GetOrCreateJointOverride(bones[0]);
                ov.Simulate = !pinRigid;
                updated++;
            }
            ApplyChainParamsLiveToDriver();
            RefreshChainJointListUI();
            SetBottomStatus(pinRigid
                ? $"Pinned root/collar bone rigid on {updated} chain(s) so attachment seam won't bend."
                : $"Unpinned root/collar bone on {updated} chain(s).", StatusTone.Success);
        }

        private void ApplySelectedChainToCategory()
        {
            if (_selectedChain == null) return;
            int count = 0;
            bool anyPolicyChanged = false;
            foreach (var ch in _boneChains)
            {
                if (ch == _selectedChain) continue;
                if (!string.Equals(ch.Category, _selectedChain.Category, StringComparison.OrdinalIgnoreCase)) continue;
                // Protect Jiggle chains (bust/buttocks/props) from being accidentally converted to ProxyCloth
                // when applying hair/skirt settings across the shared 'Clothing & Hair' category.
                if (ch.Simulation != _selectedChain.Simulation) continue;
                if (ch.Policy != _selectedChain.Policy) anyPolicyChanged = true;
                ch.Policy = _selectedChain.Policy;
                ch.PresetId = _selectedChain.PresetId;
                ch.MacroLooseness = _selectedChain.MacroLooseness;
                ch.MacroCollisionScale = _selectedChain.MacroCollisionScale;
                ch.GoalTaperPower = _selectedChain.GoalTaperPower;
                ch.StiffnessRoot = _selectedChain.StiffnessRoot;
                ch.StiffnessTip = _selectedChain.StiffnessTip;
                ch.Damping = _selectedChain.Damping;
                ch.Gravity = _selectedChain.Gravity;
                ch.CollisionRadiusTipInches = _selectedChain.CollisionRadiusTipInches;
                ch.StrayRadiusInches = _selectedChain.StrayRadiusInches;
                ch.TwistRelax = _selectedChain.TwistRelax;
                ch.AngleLimitDeg = _selectedChain.AngleLimitDeg;
                ch.PlanarizeBackBarrier = _selectedChain.PlanarizeBackBarrier;
                ch.FloorCollision = _selectedChain.FloorCollision;
                ch.AnchorFreeRotate = _selectedChain.AnchorFreeRotate;
                ch.OpenSheet = _selectedChain.OpenSheet;
                ch.ClothSubdivisionLevel = _selectedChain.ClothSubdivisionLevel;
                ch.Friction = _selectedChain.Friction;
                ch.EnableRibbonExtrude = _selectedChain.EnableRibbonExtrude;
                ch.ExtrudeRadiusInches = _selectedChain.ExtrudeRadiusInches;
                ch.ExtrudeForwardAxis = _selectedChain.ExtrudeForwardAxis;
                ch.ExtrudeTwistDeg = _selectedChain.ExtrudeTwistDeg;
                count++;
            }
            if (anyPolicyChanged) MarkRemapStaleAndRefresh();
            else ApplyChainParamsLiveToDriver();
            RefreshClothingChainsPanel();
            SetBottomStatus($"Applied physics settings to {count} '{_selectedChain.Category}' chain(s).", StatusTone.Success);
        }

        /// <summary>
        /// Strips all bones belonging to <paramref name="chain"/> from <c>_customSkinOverrides</c> and
        /// <c>_baselineSkinOverrides</c>, transferring their weights cleanly back onto the chain's anchor
        /// bone (e.g. <c>head</c>) so deleting or re-binding a synthetic chain never leaves stale bones
        /// or root_motion (bone 0) artifacts in painted surfaces.
        /// </summary>
        private void PurgeSyntheticChainFromSkinOverrides(BoneChainDef chain)
        {
            if (chain == null || !chain.IsSynthetic) return;
            var removedBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (chain.AppendedHeroBoneNames != null)
            {
                foreach (string bn in chain.AppendedHeroBoneNames)
                    if (!string.IsNullOrWhiteSpace(bn)) removedBones.Add(bn);
            }
            string safeBase = AddClothingChainTool.SanitizeBoneBasePublic(string.IsNullOrWhiteSpace(chain.Name) ? "cloth_chain" : chain.Name);
            int maxSegs = Math.Max(12, Math.Max(chain.SyntheticSegmentCount, chain.AppendedHeroBoneNames?.Count ?? 0));
            for (int i = 0; i < maxSegs; i++)
            {
                removedBones.Add($"{safeBase}_{i}");
            }
            if (removedBones.Count == 0) return;

            string fallbackAnchor = string.IsNullOrWhiteSpace(chain.AnchorHeroBone) ? "head" : chain.AnchorHeroBone;
            PurgeBoneNamesFromOverrideDict(_customSkinOverrides, removedBones, fallbackAnchor);
            PurgeBoneNamesFromOverrideDict(_baselineSkinOverrides, removedBones, fallbackAnchor);
            UpdatePaintOverrideLabel();
        }

        private static void PurgeBoneNamesFromOverrideDict(
            Dictionary<string, CustomModelAutoRigger.SkinWeightOverride> dict,
            HashSet<string> removedBones,
            string fallbackAnchorBone)
        {
            if (dict == null || dict.Count == 0 || removedBones == null || removedBones.Count == 0) return;

            var keys = dict.Keys.ToList();
            foreach (string key in keys)
            {
                var ov = dict[key];
                if (ov?.BonePalette == null || ov.PaletteIndices == null || ov.Weights == null || ov.VertexCount <= 0)
                    continue;

                bool hasAnyRemoved = false;
                for (int p = 0; p < ov.BonePalette.Length; p++)
                {
                    if (removedBones.Contains(ov.BonePalette[p] ?? ""))
                    {
                        hasAnyRemoved = true;
                        break;
                    }
                }
                if (!hasAnyRemoved) continue;

                // Rebuild palette excluding removed synthetic bones, ensuring fallbackAnchorBone is present if needed
                var newPaletteList = new List<string>(ov.BonePalette.Length + 1);
                var oldToNew = new int[ov.BonePalette.Length];
                int anchorNewIdx = -1;
                for (int p = 0; p < ov.BonePalette.Length; p++)
                {
                    string bn = ov.BonePalette[p] ?? "";
                    if (removedBones.Contains(bn))
                    {
                        oldToNew[p] = -1;
                    }
                    else
                    {
                        int ni = newPaletteList.Count;
                        newPaletteList.Add(bn);
                        oldToNew[p] = ni;
                        if (anchorNewIdx < 0 && bn.Equals(fallbackAnchorBone, StringComparison.OrdinalIgnoreCase))
                            anchorNewIdx = ni;
                    }
                }
                if (anchorNewIdx < 0)
                {
                    anchorNewIdx = newPaletteList.Count;
                    newPaletteList.Add(fallbackAnchorBone);
                }

                int vCount = ov.VertexCount;
                var newIndices = new int[vCount * 4];
                var newWeights = new float[vCount * 4];
                var accum = new Dictionary<int, float>(4);

                for (int v = 0; v < vCount; v++)
                {
                    accum.Clear();
                    int baseOff = v * 4;
                    float removedW = 0f;
                    float keptW = 0f;
                    for (int k = 0; k < 4; k++)
                    {
                        float w = Math.Max(0f, ov.Weights[baseOff + k]);
                        if (w <= 1e-5f) continue;
                        int oldP = ov.PaletteIndices[baseOff + k];
                        int newP = (oldP >= 0 && oldP < oldToNew.Length) ? oldToNew[oldP] : -1;
                        if (newP >= 0)
                        {
                            accum[newP] = accum.GetValueOrDefault(newP) + w;
                            keptW += w;
                        }
                        else
                        {
                            removedW += w;
                        }
                    }

                    if (removedW > 1e-5f)
                    {
                        // Transfer deleted synthetic bone weight cleanly back onto anchor bone (e.g. head)
                        // if this surface doesn't already have another dominant kept bone, or blend onto anchor.
                        if (keptW <= 1e-5f)
                        {
                            accum[anchorNewIdx] = 1.0f;
                        }
                        else
                        {
                            accum[anchorNewIdx] = accum.GetValueOrDefault(anchorNewIdx) + removedW;
                        }
                    }

                    var top = accum.OrderByDescending(kv => kv.Value).Take(4).ToList();
                    float sum = top.Sum(kv => kv.Value);
                    for (int k = 0; k < 4; k++)
                    {
                        if (k < top.Count && sum > 1e-6f)
                        {
                            newIndices[baseOff + k] = top[k].Key;
                            newWeights[baseOff + k] = top[k].Value / sum;
                        }
                        else
                        {
                            newIndices[baseOff + k] = 0;
                            newWeights[baseOff + k] = 0f;
                        }
                    }
                }

                dict[key] = new CustomModelAutoRigger.SkinWeightOverride
                {
                    VertexCount = vCount,
                    BonePalette = newPaletteList.ToArray(),
                    PaletteIndices = newIndices,
                    Weights = newWeights
                };
            }
        }

        private void ApplyBindSyntheticChain()
        {
            if (_selectedChain == null || !_selectedChain.IsSynthetic) return;
            // Purge ONLY chains whose geometry/name/anchor was actually modified since the last bind!
            // Never purge an unmodified chain just because it happens to be selected.
            if (_dirtySyntheticChainIds.Count > 0)
            {
                foreach (var ch in _boneChains)
                {
                    if (ch != null && ch.IsSynthetic && IsSyntheticChainDirty(ch))
                    {
                        PurgeSyntheticChainFromSkinOverrides(ch);
                    }
                }
            }
            UpdateSyntheticApplyButtonVisual();
            // Exit 3D joint edit mode on Bind so the preview animation & CustomJiggleBoneDriver immediately
            // resume and demonstrate the newly bound hair/cloth chain moving live.
            if (_isGizmoEditingSyntheticChain && !IsWeightPaintActive())
            {
                SetSyntheticChainGizmoActive(false);
            }
            MarkRemapStaleAndRefresh();
            if (ImporterMemoryGuard.LightMode) TriggerRealtimeRigUpdate();
            // Do NOT clear _dirtySyntheticChainIds here — TriggerRealtimeRigUpdate() is debounced, so
            // clearing it before ExecuteRealtimeRigUpdate() runs leaves SyntheticChainsToRebind empty
            // after PurgeSyntheticChainFromSkinOverrides() already wiped the chain's painted weights!
            // ExecuteRealtimeRigUpdate() clears the consumed IDs once RigAndBind finishes.
            UpdateSyntheticApplyButtonVisual();
            RedrawSyntheticChainPreview();
            SetBottomStatus($"Bound '{_selectedChain.Name}' — live physics active (click 'Edit 3D' to adjust joints again).", StatusTone.Success);
        }

        private void BuildSyntheticChainViewportHud(Control viewportPanel)
        {
            if (viewportPanel == null) return;

            _syntheticChainViewportHud = CreateViewportFloatingTopHud(viewportPanel, out var row);

            // Left: Active custom chain & joint indicator + uniform joint chips (J0..Tip)
            _lblSynHudTitle = new Label
            {
                Text = "✦ Chain · Root",
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                AutowrapMode = TextServer.AutowrapMode.Off
            };
            ImporterStyle.ApplyFontSize(_lblSynHudTitle, ImporterStyle.FontHint);
            _lblSynHudTitle.AddThemeColorOverride("font_color", PlaygroundThemeHelper.Parchment);
            row.AddChild(_lblSynHudTitle);

            _boxSynHudJointChips = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            _boxSynHudJointChips.AddThemeConstantOverride("separation", 3);
            row.AddChild(_boxSynHudJointChips);

            row.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

            // Middle: Uniform 26px toolbar toggles & actions (matching Auto-Rig HUD proportions & quiet palette)
            _btnSynHudGizmo = CreateViewportHudButton("Gizmo", 62, 26, toggle: true, pressed: false, tip: "Toggle 3D Move/Rotate gizmo on the selected joint.");
            _btnSynHudGizmo.Toggled += (on) =>
            {
                if (_isUpdatingChainInspector) return;
                SetSyntheticChainGizmoActive(on);
            };
            row.AddChild(_btnSynHudGizmo);

            _btnSynHudWeightRadius = CreateViewportHudButton("Radius", 62, 26, toggle: true, pressed: _showSyntheticWeightRadius, tip: "Show/hide vertex weight influence radius rings around the chain.");
            _btnSynHudWeightRadius.Toggled += (on) =>
            {
                _showSyntheticWeightRadius = on;
                UpdateSyntheticWeightRadiusButtonVisual();
                RedrawSyntheticChainPreview();
            };
            row.AddChild(_btnSynHudWeightRadius);
            UpdateSyntheticWeightRadiusButtonVisual();

            row.AddChild(CreateViewportHudSeparator());

            var btnHudSnap = CreateViewportHudButton("Snap", 52, 26, tip: "Snap chain root back to its assigned anchor hero bone.");
            btnHudSnap.Pressed += () =>
            {
                if (_selectedChain == null || !_selectedChain.IsSynthetic || _previewHeroSkeleton == null) return;
                int aIdx = _previewHeroSkeleton.FindBone(_selectedChain.AnchorHeroBone ?? "spine_3");
                if (aIdx >= 0)
                {
                    _selectedChain.SyntheticOriginHeroSpace = _previewHeroSkeleton.GetBoneGlobalRest(aIdx).Origin;
                    _selectedChain.SyntheticJointPositionsHeroSpace?.Clear();
                    EnsureSyntheticJointPositions(_selectedChain);
                    _selectedSyntheticJointIndex = 0;
                    MarkSyntheticChainDirty(_selectedChain);
                    UpdateSyntheticApplyButtonVisual();
                    SyncSyntheticTransformControlsFromSelected();
                    UpdateGizmoTargetTransform();
                    RedrawSyntheticChainPreview();
                }
            };
            row.AddChild(btnHudSnap);

            var btnHudStraight = CreateViewportHudButton("Straighten", 72, 26, tip: "Reset bent joint positions back into a straight line along Pitch/Yaw.");
            btnHudStraight.Pressed += () =>
            {
                if (_selectedChain == null || !_selectedChain.IsSynthetic) return;
                _selectedChain.SyntheticJointPositionsHeroSpace?.Clear();
                EnsureSyntheticJointPositions(_selectedChain);
                MarkSyntheticChainDirty(_selectedChain);
                UpdateSyntheticApplyButtonVisual();
                SyncSyntheticTransformControlsFromSelected();
                UpdateGizmoTargetTransform();
                RedrawSyntheticChainPreview();
            };
            row.AddChild(btnHudStraight);

            var btnHudMirror = CreateViewportHudButton("Mirror", 56, 26, tip: "Duplicate this custom chain mirrored across X = 0.");
            btnHudMirror.Pressed += OnMirrorSelectedSyntheticChainPressed;
            row.AddChild(btnHudMirror);

            row.AddChild(CreateViewportHudSeparator());

            _btnSynHudApplyBind = CreateViewportHudButton("Bind", 64, 26, variation: "ImporterPrimaryButton", tip: "Bind vertex weights to the updated synthetic joint positions.");
            _btnSynHudApplyBind.Pressed += ApplyBindSyntheticChain;
            row.AddChild(_btnSynHudApplyBind);

            var btnHudDone = CreateViewportHudButton("✕", 28, 26, tip: "Exit 3D joint editing and hide this toolbar & gizmo.");
            btnHudDone.Pressed += () => SetSyntheticChainGizmoActive(false);
            row.AddChild(btnHudDone);
        }

        private void UpdateSyntheticWeightRadiusButtonVisual()
        {
            if (_btnSynHudWeightRadius == null || !GodotObject.IsInstanceValid(_btnSynHudWeightRadius)) return;
            _btnSynHudWeightRadius.SetPressedNoSignal(_showSyntheticWeightRadius);
        }

        private void UpdateSyntheticChainViewportHud()
        {
            if (_btnSynEnterEdit3D != null && GodotObject.IsInstanceValid(_btnSynEnterEdit3D))
            {
                _btnSynEnterEdit3D.SetPressedNoSignal(_isGizmoEditingSyntheticChain);
                _btnSynEnterEdit3D.Text = _isGizmoEditingSyntheticChain ? "Done 3D" : "Edit 3D";
            }

            if (_syntheticChainViewportHud == null || !GodotObject.IsInstanceValid(_syntheticChainViewportHud)) return;
            bool onBonesTab = _rightTabs == null || _rightTabs.CurrentTab == 2;
            bool inPhysicsSubView = _boxSubViewPhysics != null && _boxSubViewPhysics.Visible;
            bool show = _isGizmoEditingSyntheticChain && _selectedChain != null && _selectedChain.IsSynthetic
                && onBonesTab && inPhysicsSubView
                && !IsWeightPaintActive() && !IsMeshCutActive() && !IsImportedSculptActive()
                && !IsWeaponSocketHudActive() && !IsPinEditActive();
            _syntheticChainViewportHud.Visible = show;
            if (!show) return;

            var pts = EnsureSyntheticJointPositions(_selectedChain);
            int ptCount = pts?.Count ?? 0;
            _selectedSyntheticJointIndex = Math.Clamp(_selectedSyntheticJointIndex, 0, Math.Max(0, ptCount - 1));
            string role = _selectedSyntheticJointIndex == 0
                ? "Root"
                : (_selectedSyntheticJointIndex == ptCount - 1 ? "Tip" : $"J{_selectedSyntheticJointIndex}");
            if (_lblSynHudTitle != null)
                _lblSynHudTitle.Text = $"{_selectedChain.Name} · {role}";

            if (_boxSynHudJointChips != null)
            {
                foreach (Node c in _boxSynHudJointChips.GetChildren()) c.QueueFree();
                for (int i = 0; i < ptCount; i++)
                {
                    int capturedIdx = i;
                    string chipTxt = i == 0 ? "J0" : (i == ptCount - 1 ? "Tip" : $"J{i}");
                    var chip = CreateViewportHudButton(
                        chipTxt, 30, 26,
                        toggle: true,
                        pressed: i == _selectedSyntheticJointIndex,
                        variation: "ToolbarButton",
                        tip: i == 0 ? "Root joint (Move & Rotate whole chain)" : $"Joint {i} (Move freely in 3D)");
                    chip.Pressed += () => SelectSyntheticJointIndex(capturedIdx);
                    _boxSynHudJointChips.AddChild(chip);
                }
            }

            _btnSynHudGizmo?.SetPressedNoSignal(_isGizmoEditingSyntheticChain);
            UpdateSyntheticWeightRadiusButtonVisual();
            UpdateSyntheticApplyButtonVisual();
        }

        private void PopulateSyntheticAnchorDropdown(string selectedAnchor)
        {
            if (_optSynAnchorBone == null || !GodotObject.IsInstanceValid(_optSynAnchorBone)) return;
            _optSynAnchorBone.Clear();

            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var priorityBones = new[]
            {
                "head", "neck_0", "spine_3", "spine_2", "spine_1", "spine_0", "pelvis",
                "clavicle_L", "clavicle_R", "arm_upper_L", "arm_upper_R",
                "arm_lower_L", "arm_lower_R", "hand_L", "hand_R",
                "leg_upper_L", "leg_upper_R", "leg_lower_L", "leg_lower_R",
                "ankle_L", "ankle_R"
            };

            if (_previewHeroSkeleton != null && GodotObject.IsInstanceValid(_previewHeroSkeleton))
            {
                int bCount = _previewHeroSkeleton.GetBoneCount();
                var allHeroBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < bCount; i++)
                {
                    string bn = _previewHeroSkeleton.GetBoneName(i);
                    if (!string.IsNullOrEmpty(bn) && !bn.StartsWith("syn_", StringComparison.OrdinalIgnoreCase))
                        allHeroBones.Add(bn);
                }

                foreach (string pb in priorityBones)
                {
                    if (allHeroBones.Contains(pb) && added.Add(pb))
                        _optSynAnchorBone.AddItem(pb);
                }

                var extras = allHeroBones.Where(b => !added.Contains(b)).OrderBy(b => b, StringComparer.OrdinalIgnoreCase).ToList();
                if (extras.Count > 0)
                {
                    _optSynAnchorBone.AddSeparator("Other Hero Bones");
                    foreach (string eb in extras)
                    {
                        if (added.Add(eb))
                            _optSynAnchorBone.AddItem(eb);
                    }
                }
            }
            else
            {
                foreach (string pb in priorityBones)
                    if (added.Add(pb)) _optSynAnchorBone.AddItem(pb);
            }

            string target = string.IsNullOrEmpty(selectedAnchor) ? "spine_3" : selectedAnchor;
            if (!added.Contains(target))
                _optSynAnchorBone.AddItem(target);

            for (int i = 0; i < _optSynAnchorBone.ItemCount; i++)
            {
                if (_optSynAnchorBone.IsItemSeparator(i)) continue;
                if (string.Equals(_optSynAnchorBone.GetItemText(i), target, StringComparison.OrdinalIgnoreCase))
                {
                    _optSynAnchorBone.Select(i);
                    break;
                }
            }
        }

        private PanelContainer BuildSyntheticChainTransformInspector()
        {
            var card = new PanelContainer { ThemeTypeVariation = "SubPanelContainer", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            var pad = new MarginContainer();
            pad.AddThemeConstantOverride("margin_left", 10);
            pad.AddThemeConstantOverride("margin_right", 10);
            pad.AddThemeConstantOverride("margin_top", 8);
            pad.AddThemeConstantOverride("margin_bottom", 8);
            card.AddChild(pad);

            var box = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            box.AddThemeConstantOverride("separation", 7);
            pad.AddChild(box);

            var hdrRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            hdrRow.AddThemeConstantOverride("separation", 6);
            var hdr = new Label { Text = "CUSTOM CHAIN PROPERTIES", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ImporterStyle.ApplyFontSize(hdr, ImporterStyle.FontHint);
            hdr.AddThemeColorOverride("font_color", new Color(0.68f, 0.98f, 0.93f));
            hdrRow.AddChild(hdr);

            _btnSynEnterEdit3D = new Button
            {
                Text = "Edit 3D",
                ThemeTypeVariation = "ToolbarButton",
                ToggleMode = true,
                CustomMinimumSize = new Vector2(72, 26),
                TooltipText = "Open/close the 3D Viewport joint editing toolbar & gizmo for this custom chain."
            };
            ImporterStyle.ApplyFontSize(_btnSynEnterEdit3D, ImporterStyle.FontHint);
            _btnSynEnterEdit3D.Toggled += (on) =>
            {
                if (_isUpdatingChainInspector) return;
                SetSyntheticChainGizmoActive(on);
            };
            hdrRow.AddChild(_btnSynEnterEdit3D);

            _btnSynSidebarBind = new Button
            {
                Text = "Bind",
                ThemeTypeVariation = "ImporterPrimaryButton",
                CustomMinimumSize = new Vector2(58, 26),
                TooltipText = "Bind vertex weights to the updated custom chain properties & joint positions."
            };
            ImporterStyle.ApplyFontSize(_btnSynSidebarBind, ImporterStyle.FontHint);
            _btnSynSidebarBind.Pressed += ApplyBindSyntheticChain;
            hdrRow.AddChild(_btnSynSidebarBind);

            _btnSynToggleProps = new Button
            {
                Text = "Edit ▾",
                ThemeTypeVariation = "ToolbarButton",
                ToggleMode = true,
                ButtonPressed = false,
                CustomMinimumSize = new Vector2(68, 26),
                TooltipText = "Expand or collapse custom chain properties (Name, Anchor, Position, Aim, Segments, Radius)."
            };
            ImporterStyle.ApplyFontSize(_btnSynToggleProps, ImporterStyle.FontHint);
            _btnSynToggleProps.Toggled += (open) => SetSyntheticPropsExpanded(open);
            hdrRow.AddChild(_btnSynToggleProps);
            box.AddChild(hdrRow);

            _boxSynPropsBody = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            _boxSynPropsBody.AddThemeConstantOverride("separation", 7);
            box.AddChild(_boxSynPropsBody);

            // Name (editable!)
            var nameRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            nameRow.AddThemeConstantOverride("separation", 6);
            nameRow.AddChild(new Label { Text = "Name:", CustomMinimumSize = new Vector2(52, 0) });
            _txtSynChainName = new LineEdit
            {
                PlaceholderText = "e.g. hair_front_L",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TooltipText = "Rename this custom cloth/hair bone chain (exported bone names use this prefix)."
            };
            void CommitSyntheticRename(string raw)
            {
                if (_isUpdatingChainInspector || _selectedChain == null || !_selectedChain.IsSynthetic) return;
                string cleaned = new string((raw ?? "").Trim().Replace(' ', '_').Where(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-').ToArray());
                if (string.IsNullOrEmpty(cleaned) || string.Equals(cleaned, _selectedChain.Name, StringComparison.Ordinal)) return;
                string unique = cleaned;
                int suffix = 2;
                while (_boneChains.Any(c => c != null && !ReferenceEquals(c, _selectedChain) && string.Equals(c.Name, unique, StringComparison.OrdinalIgnoreCase)))
                    unique = $"{cleaned}_{suffix++}";
                _selectedChain.Name = unique;
                _selectedChain.RootSourceBone = unique;
                MarkSyntheticChainDirty(_selectedChain);
                if (_lblSelectedChainTitle != null)
                {
                    int bCount = Math.Max(_selectedChain.SyntheticSegmentCount, _selectedChain.AppendedHeroBoneNames.Count);
                    _lblSelectedChainTitle.Text = $"Selected: {_selectedChain.Name}  ✦ CUSTOM ({bCount} bones)";
                }
                UpdateSyntheticChainViewportHud();
                RefreshClothingChainsPanel();
            }
            _txtSynChainName.TextSubmitted += CommitSyntheticRename;
            _txtSynChainName.FocusExited += () => CommitSyntheticRename(_txtSynChainName.Text);
            nameRow.AddChild(_txtSynChainName);
            _boxSynPropsBody.AddChild(nameRow);

            // Anchor Bone (ANY hero skeleton bone!)
            var anchorRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            anchorRow.AddThemeConstantOverride("separation", 6);
            anchorRow.AddChild(new Label { Text = "Anchor:", CustomMinimumSize = new Vector2(52, 0) });
            _optSynAnchorBone = new OptionButton
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TooltipText = "Attach this custom cloth/hair chain to any hero bone (head, spine, pelvis, arms, legs, or any extra bone)."
            };
            ConfigureOptionButton(_optSynAnchorBone);
            _optSynAnchorBone.ItemSelected += (idx) =>
            {
                if (_isUpdatingChainInspector || _selectedChain == null || !_selectedChain.IsSynthetic) return;
                if (_optSynAnchorBone.IsItemSeparator((int)idx)) return;
                string newAnchor = _optSynAnchorBone.GetItemText((int)idx);
                if (string.IsNullOrEmpty(newAnchor) || string.Equals(newAnchor, _selectedChain.AnchorHeroBone, StringComparison.OrdinalIgnoreCase))
                    return;
                _selectedChain.AnchorHeroBone = newAnchor;
                // Re-parenting a synthetic chain's anchor bone does NOT change its bone names or world-space
                // joint positions, so reparent live without marking it dirty or purging hand-painted weights!
                if (_isGizmoEditingSyntheticChain && !IsWeightPaintActive())
                    SetSyntheticChainGizmoActive(false);
                RefreshClothingChainsPanel();
                MarkRemapStaleAndRefresh();
                if (ImporterMemoryGuard.LightMode) TriggerRealtimeRigUpdate();
                SetBottomStatus($"Re-anchored '{_selectedChain.Name}' to '{newAnchor}' (hand-painted weights preserved).", StatusTone.Success);
            };
            anchorRow.AddChild(_optSynAnchorBone);
            _boxSynPropsBody.AddChild(anchorRow);

            // Active Joint Position X / Y / Z (zero-lag preview edit)
            var posGrid = new GridContainer { Columns = 3, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            posGrid.AddThemeConstantOverride("h_separation", 6);
            _spinSynPosX = CreateCoordSpinBox(-2.0, 2.0, 0.01, "X");
            _spinSynPosY = CreateCoordSpinBox(-0.5, 3.0, 0.01, "Y");
            _spinSynPosZ = CreateCoordSpinBox(-2.0, 2.0, 0.01, "Z");
            void OnSynPosChanged(double _)
            {
                if (_isUpdatingChainInspector || _selectedChain == null || !_selectedChain.IsSynthetic) return;
                var pts = EnsureSyntheticJointPositions(_selectedChain);
                int jIdx = Math.Clamp(_selectedSyntheticJointIndex, 0, pts.Count - 1);
                Vector3 newPos = new Vector3((float)_spinSynPosX.Value, (float)_spinSynPosY.Value, (float)_spinSynPosZ.Value);
                if (jIdx == 0)
                {
                    Vector3 delta = newPos - pts[0];
                    for (int i = 0; i < pts.Count; i++) pts[i] += delta;
                    _selectedChain.SyntheticOriginHeroSpace = pts[0];
                }
                else
                {
                    pts[jIdx] = newPos;
                    if (pts.Count >= 2 && (pts[1] - pts[0]).LengthSquared() > 1e-6f)
                        _selectedChain.SyntheticDirectionHeroSpace = (pts[1] - pts[0]).Normalized();
                }
                MarkSyntheticChainDirty(_selectedChain);
                UpdateSyntheticApplyButtonVisual();
                UpdateGizmoTargetTransform();
                RedrawSyntheticChainPreview();
            }
            _spinSynPosX.ValueChanged += OnSynPosChanged;
            _spinSynPosY.ValueChanged += OnSynPosChanged;
            _spinSynPosZ.ValueChanged += OnSynPosChanged;
            posGrid.AddChild(_spinSynPosX); posGrid.AddChild(_spinSynPosY); posGrid.AddChild(_spinSynPosZ);
            _boxSynPropsBody.AddChild(posGrid);

            // Direction Pitch / Yaw + Quick Aim Chips (straightens chain along aim; zero-lag until Apply/Bind)
            var aimGrid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            aimGrid.AddThemeConstantOverride("h_separation", 6);
            _spinSynPitch = CreateCoordSpinBox(-89.0, 89.0, 2.0, "Pitch°");
            _spinSynYaw = CreateCoordSpinBox(-180.0, 180.0, 5.0, "Yaw°");
            void OnSynAimChanged(double _)
            {
                if (_isUpdatingChainInspector || _selectedChain == null || !_selectedChain.IsSynthetic) return;
                _selectedChain.SyntheticDirectionHeroSpace = DirectionFromPitchYawDeg((float)_spinSynPitch.Value, (float)_spinSynYaw.Value);
                _selectedChain.SyntheticJointPositionsHeroSpace?.Clear();
                EnsureSyntheticJointPositions(_selectedChain);
                MarkSyntheticChainDirty(_selectedChain);
                UpdateSyntheticApplyButtonVisual();
                UpdateGizmoTargetTransform();
                RedrawSyntheticChainPreview();
            }
            _spinSynPitch.ValueChanged += OnSynAimChanged;
            _spinSynYaw.ValueChanged += OnSynAimChanged;
            aimGrid.AddChild(_spinSynPitch); aimGrid.AddChild(_spinSynYaw);
            _boxSynPropsBody.AddChild(aimGrid);

            var aimChips = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            aimChips.AddThemeConstantOverride("h_separation", 4);
            aimChips.AddThemeConstantOverride("v_separation", 4);
            void AddAimChip(string txt, Vector3 dir)
            {
                var c = new Button { Text = txt, ThemeTypeVariation = "ToolbarButton", CustomMinimumSize = new Vector2(62, 24) };
                ImporterStyle.ApplyFontSize(c, ImporterStyle.FontHint);
                c.Pressed += () =>
                {
                    if (_selectedChain == null || !_selectedChain.IsSynthetic) return;
                    _selectedChain.SyntheticDirectionHeroSpace = dir.Normalized();
                    _selectedChain.SyntheticJointPositionsHeroSpace?.Clear();
                    EnsureSyntheticJointPositions(_selectedChain);
                    MarkSyntheticChainDirty(_selectedChain);
                    UpdateSyntheticApplyButtonVisual();
                    SyncSyntheticTransformControlsFromSelected();
                    UpdateGizmoTargetTransform();
                    RedrawSyntheticChainPreview();
                };
                aimChips.AddChild(c);
            }
            AddAimChip("↓ Down", new Vector3(0f, -1f, 0f));
            AddAimChip("↙ Back", new Vector3(0f, -0.92f, -0.38f));
            AddAimChip("↘ Front", new Vector3(0f, -0.92f, 0.38f));
            AddAimChip("← Left", new Vector3(0.32f, -0.95f, 0f));
            AddAimChip("→ Right", new Vector3(-0.32f, -0.95f, 0f));
            _boxSynPropsBody.AddChild(aimChips);

            // Geometry: Segments / Length / Weight Influence Radius
            var geoGrid = new GridContainer { Columns = 3, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            geoGrid.AddThemeConstantOverride("h_separation", 6);
            _spinSynSegs = CreateCoordSpinBox(2, 12, 1, "Seg");
            _spinSynLen = CreateCoordSpinBox(0.08, 2.0, 0.02, "Len");
            _spinSynRadius = CreateCoordSpinBox(0.04, 1.0, 0.01, "Rad");
            void OnSynGeoChanged(double _)
            {
                if (_isUpdatingChainInspector || _selectedChain == null || !_selectedChain.IsSynthetic) return;
                bool rebuildPts = _selectedChain.SyntheticSegmentCount != (int)_spinSynSegs.Value ||
                                  MathF.Abs(_selectedChain.SyntheticLengthMeters - (float)_spinSynLen.Value) > 1e-4f;
                _selectedChain.SyntheticSegmentCount = (int)_spinSynSegs.Value;
                _selectedChain.SyntheticLengthMeters = (float)_spinSynLen.Value;
                _selectedChain.SyntheticInfluenceRadius = (float)_spinSynRadius.Value;
                if (rebuildPts)
                {
                    _selectedChain.SyntheticJointPositionsHeroSpace?.Clear();
                    EnsureSyntheticJointPositions(_selectedChain);
                    _selectedSyntheticJointIndex = Math.Clamp(_selectedSyntheticJointIndex, 0, _selectedChain.SyntheticSegmentCount);
                    SyncSyntheticTransformControlsFromSelected();
                    UpdateGizmoTargetTransform();
                }
                MarkSyntheticChainDirty(_selectedChain);
                UpdateSyntheticApplyButtonVisual();
                RedrawSyntheticChainPreview();
            }
            _spinSynSegs.ValueChanged += OnSynGeoChanged;
            _spinSynLen.ValueChanged += OnSynGeoChanged;
            _spinSynRadius.ValueChanged += OnSynGeoChanged;
            geoGrid.AddChild(_spinSynSegs); geoGrid.AddChild(_spinSynLen); geoGrid.AddChild(_spinSynRadius);
            _boxSynPropsBody.AddChild(geoGrid);

            // Target Submesh + Core Limb Protection
            var meshRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            meshRow.AddThemeConstantOverride("separation", 6);
            meshRow.AddChild(new Label { Text = "Mesh:", CustomMinimumSize = new Vector2(52, 0) });
            _optSynTargetMesh = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ConfigureOptionButton(_optSynTargetMesh);
            _optSynTargetMesh.ItemSelected += (idx) =>
            {
                if (_isUpdatingChainInspector || _selectedChain == null || !_selectedChain.IsSynthetic) return;
                _selectedChain.TargetMeshName = idx > 0 ? _optSynTargetMesh.GetItemText((int)idx) : "";
                MarkSyntheticChainDirty(_selectedChain);
                UpdateSyntheticApplyButtonVisual();
            };
            meshRow.AddChild(_optSynTargetMesh);
            _boxSynPropsBody.AddChild(meshRow);

            _chkSynProtectLimbs = new CheckBox
            {
                Text = "Protect unrelated core limbs/face from weight theft",
                ButtonPressed = true,
                TooltipText = "When targeting All Active Submeshes, prevents a head/hair chain from stealing arm, leg, or pelvis weights."
            };
            ImporterStyle.ApplyFontSize(_chkSynProtectLimbs, ImporterStyle.FontHint);
            _chkSynProtectLimbs.Toggled += (on) =>
            {
                if (_isUpdatingChainInspector || _selectedChain == null || !_selectedChain.IsSynthetic) return;
                _selectedChain.SyntheticProtectCoreLimbs = on;
                MarkSyntheticChainDirty(_selectedChain);
                UpdateSyntheticApplyButtonVisual();
            };
            _boxSynPropsBody.AddChild(_chkSynProtectLimbs);

            // Delete button inside right-side Custom Chain Properties (keeps 3D viewport toolbar clean!)
            var delRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            delRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            var btnSynDelete = new Button
            {
                Text = "Delete Chain",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(102, 26),
                TooltipText = "Delete this custom cloth/hair bone chain and restore clean mesh weights."
            };
            ImporterStyle.ApplyFontSize(btnSynDelete, ImporterStyle.FontHint);
            btnSynDelete.AddThemeColorOverride("font_color", new Color(0.90f, 0.54f, 0.54f));
            btnSynDelete.Pressed += OnDeleteSelectedSyntheticChainPressed;
            delRow.AddChild(btnSynDelete);
            _boxSynPropsBody.AddChild(delRow);

            return card;
        }

        private void SetSyntheticPropsExpanded(bool expanded)
        {
            if (_boxSynPropsBody != null && GodotObject.IsInstanceValid(_boxSynPropsBody))
                _boxSynPropsBody.Visible = expanded;
            if (_btnSynToggleProps != null && GodotObject.IsInstanceValid(_btnSynToggleProps))
            {
                _btnSynToggleProps.SetPressedNoSignal(expanded);
                _btnSynToggleProps.Text = expanded ? "Close ▴" : "Edit ▾";
            }
        }

        private void UpdateSyntheticApplyButtonVisual()
        {
            bool anyDirty = _dirtySyntheticChainIds.Count > 0;
            string label = anyDirty ? "• Bind" : "Bind";
            Color tint = anyDirty ? new Color(1.0f, 0.94f, 0.72f) : Colors.White;
            if (_btnSynHudApplyBind != null && GodotObject.IsInstanceValid(_btnSynHudApplyBind))
            {
                _btnSynHudApplyBind.Text = label;
                _btnSynHudApplyBind.Modulate = tint;
            }
            if (_btnSynSidebarBind != null && GodotObject.IsInstanceValid(_btnSynSidebarBind))
            {
                _btnSynSidebarBind.Text = label;
                _btnSynSidebarBind.Modulate = tint;
            }
        }

        private static Vector3 DirectionFromPitchYawDeg(float pitchDeg, float yawDeg)
        {
            // Pitch 0° = straight down (0,-1,0); positive pitch tilts outward from vertical, Yaw rotates around Y
            float p = Mathf.DegToRad(Mathf.Clamp(pitchDeg, -89f, 89f));
            float y = Mathf.DegToRad(yawDeg);
            float horiz = MathF.Sin(p);
            float down = -MathF.Cos(p);
            return new Vector3(horiz * MathF.Sin(y), down, horiz * MathF.Cos(y)).Normalized();
        }

        private static (float PitchDeg, float YawDeg) PitchYawDegFromDirection(Vector3 dir)
        {
            Vector3 d = dir.LengthSquared() > 1e-6f ? dir.Normalized() : Vector3.Down;
            float horiz = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
            float pitch = Mathf.RadToDeg(MathF.Atan2(horiz, MathF.Max(1e-4f, -d.Y)));
            float yaw = horiz > 1e-4f ? Mathf.RadToDeg(MathF.Atan2(d.X, d.Z)) : 0f;
            return (pitch, yaw);
        }

        private void SyncSyntheticTransformControlsFromSelected(bool repopulateMeshes = false)
        {
            if (_selectedChain == null || !_selectedChain.IsSynthetic || _boxSynTransformCard == null)
            {
                UpdateSyntheticChainViewportHud();
                return;
            }
            bool prev = _isUpdatingChainInspector;
            _isUpdatingChainInspector = true;
            try
            {
                var pts = EnsureSyntheticJointPositions(_selectedChain);
                _selectedSyntheticJointIndex = Math.Clamp(_selectedSyntheticJointIndex, 0, pts.Count - 1);
                Vector3 activePt = pts[_selectedSyntheticJointIndex];

                if (_txtSynChainName != null && !_txtSynChainName.HasFocus())
                    _txtSynChainName.Text = _selectedChain.Name ?? "";

                if (repopulateMeshes || (_optSynAnchorBone != null && _optSynAnchorBone.ItemCount == 0))
                    PopulateSyntheticAnchorDropdown(_selectedChain.AnchorHeroBone);
                else if (_optSynAnchorBone != null)
                {
                    for (int i = 0; i < _optSynAnchorBone.ItemCount; i++)
                    {
                        if (!_optSynAnchorBone.IsItemSeparator(i) &&
                            string.Equals(_optSynAnchorBone.GetItemText(i), _selectedChain.AnchorHeroBone ?? "spine_3", StringComparison.OrdinalIgnoreCase))
                        {
                            _optSynAnchorBone.Select(i);
                            break;
                        }
                    }
                }

                _spinSynPosX?.SetValueNoSignal(activePt.X);
                _spinSynPosY?.SetValueNoSignal(activePt.Y);
                _spinSynPosZ?.SetValueNoSignal(activePt.Z);
                var (pitch, yaw) = PitchYawDegFromDirection(_selectedChain.SyntheticDirectionHeroSpace);
                _spinSynPitch?.SetValueNoSignal(pitch);
                _spinSynYaw?.SetValueNoSignal(yaw);
                _spinSynSegs?.SetValueNoSignal(_selectedChain.SyntheticSegmentCount);
                _spinSynLen?.SetValueNoSignal(_selectedChain.SyntheticLengthMeters);
                _spinSynRadius?.SetValueNoSignal(_selectedChain.SyntheticInfluenceRadius);
                _chkSynProtectLimbs?.SetPressedNoSignal(_selectedChain.SyntheticProtectCoreLimbs);

                if (repopulateMeshes && _optSynTargetMesh != null)
                {
                    _optSynTargetMesh.Clear();
                    _optSynTargetMesh.AddItem("All Active Submeshes", 0);
                    int selIdx = 0;
                    if (_optNewChainMesh != null)
                    {
                        for (int i = 1; i < _optNewChainMesh.ItemCount; i++)
                        {
                            string txt = _optNewChainMesh.GetItemText(i);
                            _optSynTargetMesh.AddItem(txt, i);
                            if (!string.IsNullOrEmpty(_selectedChain.TargetMeshName) &&
                                txt.Equals(_selectedChain.TargetMeshName, StringComparison.OrdinalIgnoreCase))
                            {
                                selIdx = i;
                            }
                        }
                    }
                    _optSynTargetMesh.Select(selIdx);
                }

                UpdateSyntheticChainViewportHud();
            }
            finally
            {
                _isUpdatingChainInspector = prev;
            }
        }

        private void PromoteExistingSourceBoneToPhysicsChain(string rootSourceBoneName)
        {
            if (string.IsNullOrWhiteSpace(rootSourceBoneName)) return;
            var srcSkel = GetValidSourceSkeleton();
            if (srcSkel == null)
            {
                SetBottomStatus("No source skeleton found on imported model.", StatusTone.Warning);
                return;
            }

            int rootIdx = srcSkel.FindBone(rootSourceBoneName);
            if (rootIdx < 0)
            {
                SetBottomStatus($"Source bone '{rootSourceBoneName}' was not found in the model skeleton.", StatusTone.Warning);
                return;
            }

            string exactRootName = srcSkel.GetBoneName(rootIdx);

            // 1. If this bone already belongs to an existing chain, promote that chain to Simulate Physics directly
            var existingChain = _boneChains.FirstOrDefault(c =>
                c != null && !c.IsSynthetic &&
                (string.Equals(c.RootSourceBone, exactRootName, StringComparison.OrdinalIgnoreCase) ||
                 (c.SourceBoneNames != null && c.SourceBoneNames.Any(b => string.Equals(b, exactRootName, StringComparison.OrdinalIgnoreCase)))));
            if (existingChain != null)
            {
                existingChain.Policy = ChainPolicy.PreservePhysicsChain;
                foreach (var bn in existingChain.SourceBoneNames) _disabledSourceBones.Remove(bn);
                if (_chkEnableCustomPhysics != null && !_chkEnableCustomPhysics.ButtonPressed)
                    _chkEnableCustomPhysics.SetPressedNoSignal(true);
                if (_chkPhysicsMasterTab3 != null && !_chkPhysicsMasterTab3.ButtonPressed)
                    _chkPhysicsMasterTab3.SetPressedNoSignal(true);
                _selectedChain = existingChain;
                SetBonesSubView(2);
                RefreshClothingChainsPanel();
                MarkRemapStaleAndRefresh();
                TriggerRealtimeRigUpdate();
                SetBottomStatus($"Marked existing chain '{existingChain.Name}' ({existingChain.SourceBoneNames.Count} bone(s)) as Physics.", StatusTone.Success);
                return;
            }

            // 2. If the selected root bone was mapped to a core hero slot, unmap it so it can simulate freely
            var mappedToRoot = _userBoneRemap
                .Where(kv => string.Equals(kv.Value, exactRootName, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var k in mappedToRoot) _userBoneRemap.Remove(k);

            // Build lookup of currently mapped source bones so we don't accidentally swallow unrelated core limbs
            var mappedSourceToHero = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (heroKey, srcName) in _userBoneRemap)
            {
                if (!string.IsNullOrWhiteSpace(srcName) && !mappedSourceToHero.ContainsKey(srcName))
                    mappedSourceToHero[srcName] = heroKey;
            }

            // 3. Walk up from rootIdx to find the nearest mapped ancestor hero bone as anchor
            string anchorHero = "spine_3";
            int anc = srcSkel.GetBoneParent(rootIdx);
            int guard = 0;
            while (anc >= 0 && guard++ < 64)
            {
                string ancName = srcSkel.GetBoneName(anc);
                if (mappedSourceToHero.TryGetValue(ancName, out var hBone) && !string.IsNullOrWhiteSpace(hBone))
                {
                    anchorHero = hBone;
                    break;
                }
                anc = srcSkel.GetBoneParent(anc);
            }

            // 4. Collect rootIdx + all unmapped descendants in topological BFS order
            var collected = new List<string> { exactRootName };
            var queue = new Queue<int>();
            queue.Enqueue(rootIdx);
            int bCount = srcSkel.GetBoneCount();
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                for (int b = 0; b < bCount; b++)
                {
                    if (srcSkel.GetBoneParent(b) != cur) continue;
                    string childName = srcSkel.GetBoneName(b);
                    if (mappedSourceToHero.ContainsKey(childName)) continue;
                    collected.Add(childName);
                    queue.Enqueue(b);
                }
            }

            foreach (var bn in collected) _disabledSourceBones.Remove(bn);

            string lowerRoot = exactRootName.ToLowerInvariant();
            string lowerAnchor = anchorHero.ToLowerInvariant();
            string presetId = (lowerAnchor.Contains("head") || lowerAnchor.Contains("neck") || lowerRoot.Contains("hair") || lowerRoot.Contains("ear"))
                ? PhysicsPresetCatalog.MediumHairId
                : (lowerAnchor.Contains("pelvis") || lowerRoot.Contains("skirt") || lowerRoot.Contains("dress"))
                    ? PhysicsPresetCatalog.HeavySkirtDressId
                    : PhysicsPresetCatalog.CapeCloakId;

            string chainId = $"custom_phys_{exactRootName}_{Guid.NewGuid().ToString("N")[..6]}";
            var newChain = new BoneChainDef
            {
                ChainId = chainId,
                Name = exactRootName,
                RootSourceBone = exactRootName,
                AnchorHeroBone = anchorHero,
                Policy = ChainPolicy.PreservePhysicsChain,
                IsSynthetic = false,
                PresetId = presetId,
                SourceBoneNames = collected
            };
            PhysicsPresetCatalog.ApplyPresetToChain(newChain, presetId);
            _boneChains.Add(newChain);

            if (_chkEnableCustomPhysics != null && !_chkEnableCustomPhysics.ButtonPressed)
                _chkEnableCustomPhysics.SetPressedNoSignal(true);
            if (_chkPhysicsMasterTab3 != null && !_chkPhysicsMasterTab3.ButtonPressed)
                _chkPhysicsMasterTab3.SetPressedNoSignal(true);

            _selectedChain = newChain;
            SetBonesSubView(2);
            RefreshClothingChainsPanel();
            UpdateBoneMappingValidationBadges();
            RefreshBoneTabDiffSummary();
            MarkRemapStaleAndRefresh();
            TriggerRealtimeRigUpdate();
            SetBottomStatus($"Marked '{exactRootName}' ({collected.Count} bone(s), anchored to '{anchorHero}') as Physics.", StatusTone.Success);
        }

        private void SpawnSyntheticChainTemplate(
            string baseName,
            string anchor,
            Vector3 anchorOffsetHero,
            Vector3 dirHero,
            float lenMeters,
            float radMeters,
            int segs,
            string presetId)
        {
            string uniqueName = baseName;
            int idx = 1;
            while (_boneChains.Any(c => c != null && string.Equals(c.Name, uniqueName, StringComparison.OrdinalIgnoreCase)))
                uniqueName = $"{baseName}_{idx++}";

            Vector3 originHero = anchorOffsetHero;
            if (_previewHeroSkeleton != null)
            {
                int bIdx = _previewHeroSkeleton.FindBone(anchor);
                if (bIdx >= 0) originHero = _previewHeroSkeleton.GetBoneGlobalRest(bIdx).Origin + anchorOffsetHero;
            }

            var chain = new BoneChainDef
            {
                ChainId = $"syn_{Guid.NewGuid().ToString("N")[..6]}",
                Name = uniqueName,
                Category = "Clothing & Hair",
                RootSourceBone = uniqueName,
                AnchorHeroBone = anchor,
                Policy = ChainPolicy.PreservePhysicsChain,
                Simulation = SimulationKind.Jiggle,
                IsSynthetic = true,
                SlotId = _accessorySlotId ?? "",
                TargetMeshName = "",
                SyntheticOriginHeroSpace = originHero,
                SyntheticDirectionHeroSpace = dirHero.Normalized(),
                SyntheticLengthMeters = lenMeters,
                SyntheticInfluenceRadius = radMeters,
                SyntheticSegmentCount = segs,
                SyntheticProtectCoreLimbs = true
            };
            if (!string.IsNullOrEmpty(presetId))
                PhysicsPresetCatalog.ApplyPresetToChain(chain, presetId, resetMacros: true);

            EnsureSyntheticJointPositions(chain);
            _boneChains.Add(chain);
            _selectedChain = chain;
            _selectedSyntheticJointIndex = 0;
            MarkSyntheticChainDirty(chain);
            if (_chkEnableCustomPhysics != null && !_chkEnableCustomPhysics.ButtonPressed)
                _chkEnableCustomPhysics.ButtonPressed = true;
            SetSyntheticChainGizmoActive(true);
            SetSyntheticPropsExpanded(true);
            RefreshClothingChainsPanel();
            UpdateSyntheticApplyButtonVisual();
            SetBottomStatus($"Added '{uniqueName}' — click any yellow diamond joint in 3D to drag freely, then click 'Apply / Bind Chain'.", StatusTone.Success);
        }

        private void OnMirrorSelectedSyntheticChainPressed()
        {
            if (_selectedChain == null || !_selectedChain.IsSynthetic) return;
            var mirror = _selectedChain.Clone();
            mirror.ChainId = $"syn_{Guid.NewGuid().ToString("N")[..6]}";
            mirror.AppendedHeroBoneNames.Clear();

            string nm = mirror.Name;
            if (nm.EndsWith("_L", StringComparison.OrdinalIgnoreCase)) nm = nm[..^2] + "_R";
            else if (nm.EndsWith("_R", StringComparison.OrdinalIgnoreCase)) nm = nm[..^2] + "_L";
            else nm += "_mirror";
            int n = 2;
            string cand = nm;
            while (_boneChains.Any(c => c != null && string.Equals(c.Name, cand, StringComparison.OrdinalIgnoreCase)))
                cand = $"{nm}_{n++}";
            mirror.Name = cand;
            mirror.RootSourceBone = cand;
            if (!string.IsNullOrEmpty(mirror.AnchorHeroBone))
            {
                if (mirror.AnchorHeroBone.EndsWith("_L", StringComparison.OrdinalIgnoreCase))
                    mirror.AnchorHeroBone = mirror.AnchorHeroBone[..^2] + "_R";
                else if (mirror.AnchorHeroBone.EndsWith("_R", StringComparison.OrdinalIgnoreCase))
                    mirror.AnchorHeroBone = mirror.AnchorHeroBone[..^2] + "_L";
            }
            mirror.SyntheticOriginHeroSpace = new Vector3(-mirror.SyntheticOriginHeroSpace.X, mirror.SyntheticOriginHeroSpace.Y, mirror.SyntheticOriginHeroSpace.Z);
            mirror.SyntheticDirectionHeroSpace = new Vector3(-mirror.SyntheticDirectionHeroSpace.X, mirror.SyntheticDirectionHeroSpace.Y, mirror.SyntheticDirectionHeroSpace.Z);
            if (mirror.SyntheticJointPositionsHeroSpace != null && mirror.SyntheticJointPositionsHeroSpace.Count > 0)
            {
                for (int i = 0; i < mirror.SyntheticJointPositionsHeroSpace.Count; i++)
                {
                    var p = mirror.SyntheticJointPositionsHeroSpace[i];
                    mirror.SyntheticJointPositionsHeroSpace[i] = new Vector3(-p.X, p.Y, p.Z);
                }
                mirror.SyntheticOriginHeroSpace = mirror.SyntheticJointPositionsHeroSpace[0];
                if (mirror.SyntheticJointPositionsHeroSpace.Count >= 2 &&
                    (mirror.SyntheticJointPositionsHeroSpace[1] - mirror.SyntheticJointPositionsHeroSpace[0]).LengthSquared() > 1e-6f)
                {
                    mirror.SyntheticDirectionHeroSpace = (mirror.SyntheticJointPositionsHeroSpace[1] - mirror.SyntheticJointPositionsHeroSpace[0]).Normalized();
                }
            }

            _boneChains.Add(mirror);
            _selectedChain = mirror;
            _selectedSyntheticJointIndex = 0;
            MarkSyntheticChainDirty(mirror);
            UpdateSyntheticApplyButtonVisual();
            RefreshClothingChainsPanel();
            UpdateGizmoTargetTransform();
            RedrawSyntheticChainPreview();
            SetBottomStatus($"Mirrored '{_selectedChain.Name}' (both chains visible in 3D) — click 'Bind' when ready.", StatusTone.Success);
        }

        private void OnDeleteSelectedSyntheticChainPressed()
        {
            if (_selectedChain == null || !_selectedChain.IsSynthetic) return;
            var deletedChain = _selectedChain;
            string delName = deletedChain.Name;
            _boneChains.Remove(deletedChain);
            _selectedChain = null;
            UnmarkSyntheticChainDirty(deletedChain);
            PurgeSyntheticChainFromSkinOverrides(deletedChain);
            SetSyntheticPropsExpanded(false);
            SetSyntheticChainGizmoActive(false);
            RefreshClothingChainsPanel();
            MarkRemapStaleAndRefresh();
            if (ImporterMemoryGuard.LightMode) TriggerRealtimeRigUpdate();
            SetBottomStatus($"Deleted synthetic chain '{delName}' and restored clean mesh weights.", StatusTone.Info);
        }

        private void OnAddSyntheticClothingChainPressed()
        {
            string name = string.IsNullOrWhiteSpace(_txtNewChainName?.Text) ? $"cloth_chain_{_boneChains.Count + 1}" : _txtNewChainName.Text.Trim();
            string anchor = _optNewChainAnchor != null && _optNewChainAnchor.Selected >= 0 ? _optNewChainAnchor.GetItemText(_optNewChainAnchor.Selected) : "spine_3";
            string meshFilter = (_optNewChainMesh != null && _optNewChainMesh.Selected > 0) ? _optNewChainMesh.GetItemText(_optNewChainMesh.Selected) : "";

            Vector3 originHero = Vector3.Zero;
            if (_previewHeroSkeleton != null)
            {
                int bIdx = _previewHeroSkeleton.FindBone(anchor);
                if (bIdx >= 0) originHero = _previewHeroSkeleton.GetBoneGlobalRest(bIdx).Origin;
            }

            var chain = new BoneChainDef
            {
                ChainId = $"syn_{Guid.NewGuid().ToString("N")[..6]}",
                Name = name,
                Category = "Clothing & Hair",
                RootSourceBone = name,
                AnchorHeroBone = anchor,
                Policy = ChainPolicy.PreservePhysicsChain,
                Simulation = SimulationKind.Jiggle,
                StiffnessRoot = (float)(_sliderNewChainStiffRoot?.Value ?? 0.85),
                StiffnessTip = (float)(_sliderNewChainStiffTip?.Value ?? 0.25),
                Damping = (float)(_sliderNewChainDamping?.Value ?? 0.35),
                IsSynthetic = true,
                SlotId = _accessorySlotId ?? "",
                TargetMeshName = meshFilter,
                SyntheticOriginHeroSpace = originHero,
                SyntheticDirectionHeroSpace = new Vector3(0f, -1f, 0f),
                SyntheticLengthMeters = (float)(_spinNewChainLen?.Value ?? 0.55),
                SyntheticInfluenceRadius = (float)(_spinNewChainRadius?.Value ?? 0.25),
                SyntheticSegmentCount = (int)(_spinNewChainSegs?.Value ?? 4)
            };
            _boneChains.Add(chain);
            _selectedChain = chain;
            RefreshClothingChainsPanel();
            MarkRemapStaleAndRefresh();
            SetBottomStatus($"Added synthetic clothing chain '{name}' anchored to '{anchor}'.", StatusTone.Success);
        }

        public void ToggleBoneDisabled(string boneName)
        {
            if (string.IsNullOrWhiteSpace(boneName)) return;
            if (_disabledSourceBones.Contains(boneName))
                _disabledSourceBones.Remove(boneName);
            else
                _disabledSourceBones.Add(boneName);

            RefreshDisabledBonesList();
            RefreshSourceBoneDisableBrowser();
            MarkRemapStaleAndRefresh();
            if (_showBones) RedrawBoneWireframe();
        }

        private void RefreshDisabledBonesList()
        {
            if (_btnSubTabDisable != null)
                _btnSubTabDisable.Text = $"Prune ({_disabledSourceBones.Count})";

            if (_boxDisabledBonesList == null) return;
            foreach (Node ch in _boxDisabledBonesList.GetChildren()) ch.QueueFree();

            bool empty = _disabledSourceBones.Count == 0;
            if (_lblDisabledBonesEmpty != null) _lblDisabledBonesEmpty.Visible = empty;
            if (empty) return;

            foreach (string bName in _disabledSourceBones.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList())
            {
                var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                row.AddChild(new Label { Text = bName, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true });
                var btnEnable = new Button { Text = "Re-Enable", CustomMinimumSize = new Vector2(88, 26) };
                string captured = bName;
                btnEnable.Pressed += () => ToggleBoneDisabled(captured);
                row.AddChild(btnEnable);
                _boxDisabledBonesList.AddChild(row);
            }
        }

        private void RefreshSourceBoneDisableBrowser()
        {
            if (_boxSourceBoneDisableList == null) return;
            foreach (Node ch in _boxSourceBoneDisableList.GetChildren()) ch.QueueFree();

            var srcSkel = GetValidSourceSkeleton();
            if (srcSkel == null) return;

            string q = _txtDisableBoneSearch?.Text?.Trim() ?? "";
            int mode = _optDisableBoneFilter?.Selected ?? 0; // 0=Weighted, 1=Hair&Cloth, 2=Disabled, 3=All
            int total = srcSkel.GetBoneCount();
            int shown = 0;
            const int maxRows = 120;

            for (int b = 0; b < total && shown < maxRows; b++)
            {
                string bName = srcSkel.GetBoneName(b);
                bool weighted = _lastWeightedSrcBones.Contains(b);
                bool disabled = _disabledSourceBones.Contains(bName);
                string low = bName.ToLowerInvariant();
                bool isHairCloth = low.Contains("hair") || low.Contains("skirt") || low.Contains("cape") ||
                                   low.Contains("ribbon") || low.Contains("hood") || low.Contains("coat") || low.Contains("tail");

                if (mode == 0 && !weighted) continue;
                if (mode == 1 && !isHairCloth) continue;
                if (mode == 2 && !disabled) continue;
                if (!string.IsNullOrEmpty(q) && !bName.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;

                var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                row.AddThemeConstantOverride("separation", 6);
                var lbl = new Label
                {
                    Text = bName + (weighted ? "" : " [empty]"),
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    ClipText = true,
                    TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
                };
                if (disabled) lbl.AddThemeColorOverride("font_color", ThemeManager.GetColor(nameof(ThemePaletteData.SemanticDanger)));
                row.AddChild(lbl);

                var btn = new Button
                {
                    Text = disabled ? "Re-Enable" : "Disable",
                    CustomMinimumSize = new Vector2(82, 24),
                    TooltipText = "Collapses weights from this bone onto its parent bone."
                };
                string captured = bName;
                btn.Pressed += () => ToggleBoneDisabled(captured);
                row.AddChild(btn);
                _boxSourceBoneDisableList.AddChild(row);
                shown++;
            }
        }
    }
}
