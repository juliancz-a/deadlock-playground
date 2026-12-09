using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using DeadlockPlayground.Importer;
using DeadlockPlayground.Theming;

namespace DeadlockPlayground.UI
{
    public partial class CustomModelImporterModalUI
    {
        // Phase 5 Tab 1 controls: Mode Picker First + Progressive Disclosure
        private OptionButton _optWorkflowMode;
        private Button _btnTab1AdvancedToggle;
        private VBoxContainer _boxTab1Advanced;
        private OptionButton _optAccBoneMode;
        private Button _btnPreviewOriginalPose;
        private bool _showOriginalPoseInTab1 = false;
        private bool _openedAsAccessorySlot = false;
        private string _targetRigPrefix = "";
        private bool _isAdditionalCharacterSlot = false;
        private VBoxContainer _boxTargetSubRigRow;
        private OptionButton _optTargetSubRig;
        private Label _lblTargetSubRigHint;
        private List<CustomModelAutoRigger.HeroSubRigProfile> _detectedSubRigs = new();

        private Control BuildTab1ImportAndPlace()
        {
            var scroll = new ScrollContainer
            {
                Name = "1. Import & Place",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };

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

            // Card 0: Import Mode Picker First (Full Character / Accessory / Weapon)
            var (modeCard, modeBody) = CreateInspectorCard("Import Mode", "Choose what this 3D asset is; only relevant options will be shown.");
            vBox.AddChild(modeCard);

            _optWorkflowMode = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ConfigureOptionButton(_optWorkflowMode);
            _optWorkflowMode.AddItem("Full Character Replacement", 0);
            _optWorkflowMode.AddItem("Accessory / Outfit Part (Hat, Cape, Shoes)", 1);
            _optWorkflowMode.AddItem("Weapon / Handheld Prop (Rigid Socket)", 2);
            _optWorkflowMode.AddItem("Additional Character / Dual-Model Slot", 3);
            _optWorkflowMode.Select(_workflowIntent == ImportWorkflowIntent.AccessoryAddOrReplace ? 1 : 0);
            _optWorkflowMode.ItemSelected += OnWorkflowModeChanged;
            modeBody.AddChild(_optWorkflowMode);

            // Multi-character / embedded sub-rig target selector (auto-shown for Mo & Krill, Calico, etc.)
            _boxTargetSubRigRow = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            _boxTargetSubRigRow.AddThemeConstantOverride("separation", 4);
            _boxTargetSubRigRow.AddChild(new Label { Text = "Target Hero Character / Sub-Rig:" });
            _optTargetSubRig = new OptionButton
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TooltipText = "Select which embedded character rig inside this hero to target (e.g., Mo vs. Krill, or Calico vs. Ava)."
            };
            ConfigureOptionButton(_optTargetSubRig);
            _optTargetSubRig.ItemSelected += OnTargetSubRigChanged;
            _boxTargetSubRigRow.AddChild(_optTargetSubRig);
            _lblTargetSubRigHint = new Label
            {
                Text = "Detected multiple character rigs on this hero. Picking a companion rig automatically creates a separate character slot and isolates its meshes.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            ImporterStyle.ApplyHintStyle(_lblTargetSubRigHint);
            _secondaryLabels.Add(_lblTargetSubRigHint);
            _boxTargetSubRigRow.AddChild(_lblTargetSubRigHint);
            modeBody.AddChild(_boxTargetSubRigRow);

            // Accessory Setup Card (shown in Accessory or Weapon mode) — clean 3-step visual flow
            var (accCard, accBody) = CreateInspectorCard("Accessory & Weapon Setup", "Step 1: Choose Add or Replace. Step 2: Pick bone & fit.");
            accCard.Visible = false;
            _boxAccessorySetupCard = accCard;

            // STEP 1 — Intent (Add on Top vs Replace Hero Part) + Inline Replace List immediately below
            var intentRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            intentRow.AddThemeConstantOverride("separation", 6);
            _btnAccIntentAdd = new Button
            {
                Text = "Add on Top",
                ThemeTypeVariation = "ToolbarButton",
                ToggleMode = true,
                ButtonPressed = true,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 32),
                TooltipText = "Keep all original hero parts visible and attach this accessory on top."
            };
            SetButtonIcon(_btnAccIntentAdd, "res://assets/at-icons/eye.svg", 16, StatusTone.Success);
            _btnAccIntentReplace = new Button
            {
                Text = "Replace Hero Part",
                ThemeTypeVariation = "ToolbarButton",
                ToggleMode = true,
                ButtonPressed = false,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 32),
                TooltipText = "Pick a vanilla hero part (weapon, hat, prop) to hide — its real driving bone is auto-detected."
            };
            SetButtonIcon(_btnAccIntentReplace, "res://assets/at-icons/layers.svg", 16);
            _btnAccIntentAdd.Pressed += () =>
            {
                SetAccessoryIntent(CustomModelAutoRigger.AccessoryIntent.AddAccessory);
                RedrawAccAnchorVisualGuide();
            };
            _btnAccIntentReplace.Pressed += () =>
            {
                SetAccessoryIntent(CustomModelAutoRigger.AccessoryIntent.ReplacePart);
                RedrawAccAnchorVisualGuide();
            };
            intentRow.AddChild(_btnAccIntentAdd);
            intentRow.AddChild(_btnAccIntentReplace);
            accBody.AddChild(intentRow);

            var replacePanel = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            replacePanel.AddThemeConstantOverride("separation", 5);
            _boxAccReplacePanel = replacePanel;
            var lblRep = new Label
            {
                Text = "Select hero part(s) to hide & replace (auto-detects bone):",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            ImporterStyle.ApplyHintStyle(lblRep);
            _secondaryLabels.Add(lblRep);
            replacePanel.AddChild(lblRep);

            var repScroll = new ScrollContainer
            {
                CustomMinimumSize = new Vector2(0, 125),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            _boxAccReplaceList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            repScroll.AddChild(_boxAccReplaceList);
            replacePanel.AddChild(repScroll);
            accBody.AddChild(replacePanel);

            accBody.AddChild(new HSeparator());

            // STEP 2 — Attachment & Rigging (Searchable Categorized Bone Picker + Pick in 3D + Rigging Mode + Action Bar)
            var lblAttach = new Label { Text = "Attach To (Hero Bone):", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ImporterStyle.ApplyFontSize(lblAttach, ImporterStyle.FontHint);
            _secondaryLabels.Add(lblAttach);
            accBody.AddChild(lblAttach);

            var bonePickRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            bonePickRow.AddThemeConstantOverride("separation", 6);
            _btnAccBonePicker = new Button
            {
                Text = "★ Head (head)  ▾",
                Alignment = HorizontalAlignment.Left,
                ClipText = true,
                ThemeTypeVariation = "ToolbarButton",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 32),
                TooltipText = "Click to search & pick any bone on this hero (grouped by verified weapon & weighted bones)."
            };
            _btnAccBonePicker.Pressed += OpenAccBonePickerPopup;
            bonePickRow.AddChild(_btnAccBonePicker);

            _btnAccPickIn3D = new Button
            {
                Text = "Pick in 3D",
                ToggleMode = true,
                ButtonPressed = false,
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(96, 32),
                TooltipText = "Click any joint or weapon directly on the hero in the 3D viewport to attach."
            };
            SetButtonIcon(_btnAccPickIn3D, "res://assets/at-icons/crosshair.svg", 15);
            _btnAccPickIn3D.Toggled += (on) => SetAccPickIn3DActive(on);
            bonePickRow.AddChild(_btnAccPickIn3D);
            accBody.AddChild(bonePickRow);

            _lblAccAutoBoneBadge = new Label
            {
                Text = "",
                Visible = false,
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            ImporterStyle.ApplyFontSize(_lblAccAutoBoneBadge, ImporterStyle.FontHint);
            _lblAccAutoBoneBadge.AddThemeColorOverride("font_color", new Color(0.55f, 0.90f, 0.68f));
            accBody.AddChild(_lblAccAutoBoneBadge);

            var accBoneModeRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            accBoneModeRow.AddThemeConstantOverride("separation", 6);
            var lblRigMode = new Label { Text = "Rigging:", CustomMinimumSize = new Vector2(62, 0) };
            ImporterStyle.ApplyFontSize(lblRigMode, ImporterStyle.FontHint);
            _secondaryLabels.Add(lblRigMode);
            accBoneModeRow.AddChild(lblRigMode);
            _optAccBoneMode = new OptionButton
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TooltipText = "Rigid: attaches whole mesh to 1 hero bone.\nKeep Own Bones: preserves accessory skeleton chains (e.g. cape/tail physics) under the chosen hero bone.\nSkin to Hero: binds accessory vertices to the hero skeleton."
            };
            ConfigureOptionButton(_optAccBoneMode);
            _optAccBoneMode.AddItem("Rigid to One Bone (Weapons / Props)", (int)AccessoryBoneMode.RigidToOneBone);
            _optAccBoneMode.AddItem("Keep Own Bones (Physics / Cape / Tail)", (int)AccessoryBoneMode.KeepOwnBones);
            _optAccBoneMode.AddItem("Skin to Hero Skeleton (Clothing / Armor)", (int)AccessoryBoneMode.SkinToHero);
            _optAccBoneMode.Select(0);
            _optAccBoneMode.ItemSelected += (_) =>
            {
                var accMode = _optAccBoneMode.Selected >= 0
                    ? (AccessoryBoneMode)_optAccBoneMode.GetItemId(_optAccBoneMode.Selected)
                    : AccessoryBoneMode.RigidToOneBone;
                var srcSkel = GetValidSourceSkeleton();
                bool hasSrcRig = srcSkel != null && srcSkel.GetBoneCount() > 0;
                if (accMode == AccessoryBoneMode.SkinToHero && !hasSrcRig &&
                    GetCurrentRiggingMethod() == CustomModelAutoRigger.RiggingMethod.RigidSingleBone)
                {
                    SelectRiggingMethodById((int)CustomModelAutoRigger.RiggingMethod.PartialBodyAutoRig);
                }
                else if (accMode == AccessoryBoneMode.RigidToOneBone &&
                         GetCurrentRiggingMethod() != CustomModelAutoRigger.RiggingMethod.RigidSingleBone)
                {
                    SelectRiggingMethodById((int)CustomModelAutoRigger.RiggingMethod.RigidSingleBone);
                }
                UpdateAccessoryRigVisibility();
                TriggerRealtimeRigUpdate();
            };
            accBoneModeRow.AddChild(_optAccBoneMode);
            accBody.AddChild(accBoneModeRow);

            // Compact 1-row quick action bar: Auto-Fit | 3D Gizmo | Mirror L <-> R
            var accToolsRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            accToolsRow.AddThemeConstantOverride("separation", 6);
            _btnAccSnapBone = new Button
            {
                Text = "Auto-Fit",
                ThemeTypeVariation = "ToolbarButton",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 32),
                TooltipText = "Snaps and fits the accessory onto the replaced hero part (or selected bone origin)."
            };
            SetButtonIcon(_btnAccSnapBone, "res://assets/at-icons/magnet.svg", 16, StatusTone.Warning);
            _btnAccSnapBone.Pressed += () => SnapAccessoryToSelectedBone(preserveCurrentScale: true);
            accToolsRow.AddChild(_btnAccSnapBone);

            _btnAccGizmoToggle = new Button
            {
                Text = "3D Gizmo",
                ThemeTypeVariation = "ToolbarButton",
                ToggleMode = true,
                ButtonPressed = true,
                CustomMinimumSize = new Vector2(92, 32),
                TooltipText = "Show/hide interactive 3D move & rotate gizmo right on this accessory."
            };
            SetButtonIcon(_btnAccGizmoToggle, "res://assets/at-icons/move.svg", 16);
            _btnAccGizmoToggle.Toggled += (on) =>
            {
                if (_optGizmoTarget != null) SelectGizmoTargetById(on ? 3 : 0);
            };
            accToolsRow.AddChild(_btnAccGizmoToggle);

            _btnAccMirrorLr = new Button
            {
                Text = "Mirror L ↔ R",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(102, 32),
                TooltipText = "Flips accessory geometry across X and swaps _L <-> _R bone if applicable."
            };
            SetButtonIcon(_btnAccMirrorLr, "res://assets/at-icons/mirror_horizontally.svg", 16);
            _btnAccMirrorLr.Pressed += MirrorAccessoryLeftRight;
            accToolsRow.AddChild(_btnAccMirrorLr);
            accBody.AddChild(accToolsRow);

            // STEP 3 — Optional / Advanced (Slot Name & Hero Mesh Fit-Deform tucked cleanly in a collapsible foldout)
            var (accAdvCard, accAdvBody) = CreateInspectorCard(
                "Optional: Slot Name & Hero Fit-Deform",
                "Rename accessory slot or flatten hero hair/mesh under hats.",
                collapsible: true,
                startExpanded: false);

            var accNameRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            accNameRow.AddThemeConstantOverride("separation", 6);
            accNameRow.AddChild(new Label { Text = "Slot Name:", CustomMinimumSize = new Vector2(78, 0) });
            _txtAccName = new LineEdit
            {
                PlaceholderText = "Accessory display name...",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TooltipText = "Display name shown in Active Accessories list and Mod Export changes"
            };
            accNameRow.AddChild(_txtAccName);
            accAdvBody.AddChild(accNameRow);

            _chkDeformEnabled = new CheckBox
            {
                Text = "Deform Original Hero Mesh (e.g. Flatten Hair for Hat)",
                ButtonPressed = false,
                TooltipText = "Gently squashes or shrinks targeted vanilla hero geometry (like hair) around the attachment bone so accessories fit cleanly without clipping."
            };
            _chkDeformEnabled.Toggled += (on) =>
            {
                if (_boxDeformControls != null) _boxDeformControls.Visible = on;
                if (!on && _btnDeformBrushToggle != null && _btnDeformBrushToggle.ButtonPressed)
                    _btnDeformBrushToggle.ButtonPressed = false;
                ApplyPreviewHeroDeformation();
            };
            accAdvBody.AddChild(_chkDeformEnabled);

            var deformControls = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            deformControls.AddThemeConstantOverride("separation", 5);
            _boxDeformControls = deformControls;

            var defTargetRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            defTargetRow.AddChild(new Label { Text = "Target Part:", CustomMinimumSize = new Vector2(90, 0) });
            _optDeformTarget = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ConfigureOptionButton(_optDeformTarget);
            _optDeformTarget.ItemSelected += (_) => ApplyPreviewHeroDeformation();
            defTargetRow.AddChild(_optDeformTarget);
            deformControls.AddChild(defTargetRow);

            var defModeRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            defModeRow.AddChild(new Label { Text = "Deform Mode:", CustomMinimumSize = new Vector2(90, 0) });
            _optDeformMode = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ConfigureOptionButton(_optDeformMode);
            _optDeformMode.AddItem("Flatten Top-Down (Hat Fit)", (int)CustomModelAutoRigger.HeroDeformMode.FlattenTopDown);
            _optDeformMode.AddItem("Radial Shrink (Inward)", (int)CustomModelAutoRigger.HeroDeformMode.RadialShrink);
            _optDeformMode.ItemSelected += (_) => ApplyPreviewHeroDeformation();
            defModeRow.AddChild(_optDeformMode);
            deformControls.AddChild(defModeRow);

            var strRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            strRow.AddChild(new Label { Text = "Strength:", CustomMinimumSize = new Vector2(90, 0) });
            _sliderDeformStrength = new HSlider { MinValue = 0.0, MaxValue = 1.0, Step = 0.01, Value = 0.55, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            _lblDeformStrengthVal = new Label { Text = "55%", CustomMinimumSize = new Vector2(44, 0), HorizontalAlignment = HorizontalAlignment.Right };
            _sliderDeformStrength.ValueChanged += (v) =>
            {
                if (_lblDeformStrengthVal != null) _lblDeformStrengthVal.Text = $"{Mathf.RoundToInt((float)v * 100)}%";
                ApplyPreviewHeroDeformation();
            };
            strRow.AddChild(_sliderDeformStrength);
            strRow.AddChild(_lblDeformStrengthVal);
            deformControls.AddChild(strRow);

            var radRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            radRow.AddChild(new Label { Text = "Radius:", CustomMinimumSize = new Vector2(90, 0) });
            _sliderDeformRadius = new HSlider { MinValue = 0.08, MaxValue = 0.55, Step = 0.01, Value = 0.24, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            _lblDeformRadiusVal = new Label { Text = "0.24m", CustomMinimumSize = new Vector2(44, 0), HorizontalAlignment = HorizontalAlignment.Right };
            _sliderDeformRadius.ValueChanged += (v) =>
            {
                if (_lblDeformRadiusVal != null) _lblDeformRadiusVal.Text = $"{v:F2}m";
                ApplyPreviewHeroDeformation();
            };
            radRow.AddChild(_sliderDeformRadius);
            radRow.AddChild(_lblDeformRadiusVal);
            deformControls.AddChild(radRow);

            var hRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            hRow.AddChild(new Label { Text = "Height Off.:", CustomMinimumSize = new Vector2(90, 0) });
            _sliderDeformHeight = new HSlider { MinValue = -0.25, MaxValue = 0.25, Step = 0.005, Value = 0.06, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            _lblDeformHeightVal = new Label { Text = "+0.06m", CustomMinimumSize = new Vector2(44, 0), HorizontalAlignment = HorizontalAlignment.Right };
            _sliderDeformHeight.ValueChanged += (v) =>
            {
                if (_lblDeformHeightVal != null) _lblDeformHeightVal.Text = $"{(v >= 0 ? "+" : "")}{v:F2}m";
                ApplyPreviewHeroDeformation();
            };
            hRow.AddChild(_sliderDeformHeight);
            hRow.AddChild(_lblDeformHeightVal);
            deformControls.AddChild(hRow);

            deformControls.AddChild(new HSeparator());
            // Launch Unified 3D Mesh Editor directly on the Vanilla Hero meshes (replaces duplicate legacy brush UI)
            var btnOpenVanillaMeshEditor = new Button
            {
                Text = "Open 3D Mesh Editor (Vanilla Hero)...",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(0, 32),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TooltipText = "Sculpt, Edit Faces, Extrude, Fill Hole, Flip Normals, or Cut any vanilla hero mesh in the unified 3D Mesh Editor."
            };
            SetButtonIcon(btnOpenVanillaMeshEditor, "res://assets/at-icons/brush.svg", 15);
            ImporterStyle.ApplyFontSize(btnOpenVanillaMeshEditor, ImporterStyle.FontHint);
            btnOpenVanillaMeshEditor.Pressed += () => EnterImportedSculptModeForMesh(null, isVanillaTarget: true);
            deformControls.AddChild(btnOpenVanillaMeshEditor);

            _lblDeformBrushStatus = new Label { Text = "No sculpted vanilla vertices yet.", AutowrapMode = TextServer.AutowrapMode.WordSmart };
            ImporterStyle.ApplyHintStyle(_lblDeformBrushStatus);
            _secondaryLabels.Add(_lblDeformBrushStatus);
            deformControls.AddChild(_lblDeformBrushStatus);
            accAdvBody.AddChild(deformControls);
            accBody.AddChild(accAdvCard);
            vBox.AddChild(accCard);

            // Card A: Placement & Scale (Common Controls)
            var (transformCard, tBody) = CreateInspectorCard("Placement & Scale");
            vBox.AddChild(transformCard);

            _lblGeometryStats = new Label { Text = "Geometry: 0 vertices | 0 triangles", AutowrapMode = TextServer.AutowrapMode.WordSmart };
            _secondaryLabels.Add(_lblGeometryStats);
            tBody.AddChild(_lblGeometryStats);

            var fitHBox = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            fitHBox.AddThemeConstantOverride("h_separation", 8);
            fitHBox.AddThemeConstantOverride("v_separation", 6);

            _btnAutoFit = new Button { Text = "Auto-Fit Height & Center", ThemeTypeVariation = "ToolbarButton", CustomMinimumSize = new Vector2(165, 34) };
            SetButtonIcon(_btnAutoFit, "res://assets/at-icons/sparkles.svg", 22, StatusTone.Warning);
            _btnAutoFit.Pressed += AutoFitToHero;
            fitHBox.AddChild(_btnAutoFit);

            _btnFlipYaw = new Button
            {
                Text = "Flip 180°",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(96, 34),
                TooltipText = "Rotates model 180° around Y axis (Yaw) to match hero facing direction"
            };
            SetButtonIcon(_btnFlipYaw, "res://assets/at-icons/rotate.svg", 22);
            _btnFlipYaw.Pressed += () =>
            {
                _userModifiedTransform = true;
                double cur = _spinRotYaw.Value;
                double next = (cur + 180.0) % 360.0;
                if (next > 180.0) next -= 360.0;
                if (next < -180.0) next += 360.0;
                _spinRotYaw.SetValueNoSignal(next);
                ApplyTransformToPreviewModel(immediate: true);
            };
            fitHBox.AddChild(_btnFlipYaw);

            _btnSnapFeet = new Button { Text = "Snap Feet (Y=0)", ThemeTypeVariation = "ToolbarButton", CustomMinimumSize = new Vector2(130, 34) };
            SetButtonIcon(_btnSnapFeet, "res://assets/at-icons/arrow_down.svg", 22);
            _btnSnapFeet.Pressed += () => { _userModifiedTransform = true; SnapFeetToFloor(); };
            fitHBox.AddChild(_btnSnapFeet);

            _btnResetTransform = new Button { Text = "Reset", ThemeTypeVariation = "ToolbarButton", CustomMinimumSize = new Vector2(82, 34) };
            SetButtonIcon(_btnResetTransform, "res://assets/at-icons/arrow_counterclockwise.svg", 22);
            _btnResetTransform.Pressed += () => { _userModifiedTransform = true; ResetTransform(); };
            fitHBox.AddChild(_btnResetTransform);

            _btnPreviewOriginalPose = new Button
            {
                Text = "Original Pose",
                ToggleMode = true,
                ButtonPressed = false,
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(124, 34),
                TooltipText = "Toggle between the unposed original imported mesh (A-Pose / T-Pose) and the rigged hero preview to gauge height & proportions accurately."
            };
            SetButtonIcon(_btnPreviewOriginalPose, "res://assets/at-icons/eye.svg", 18);
            _btnPreviewOriginalPose.Toggled += (on) =>
            {
                _showOriginalPoseInTab1 = on;
                _btnPreviewOriginalPose.ThemeTypeVariation = on ? "ImporterPrimaryButton" : "ToolbarButton";
                ApplyLandmarkPreviewState();
            };
            fitHBox.AddChild(_btnPreviewOriginalPose);
            tBody.AddChild(fitHBox);

            tBody.AddChild(new Label { Text = "Uniform Scale Factor:" });
            var scaleHBox = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _spinScale = new SpinBox
            {
                MinValue = 0.0001, MaxValue = 500.0, Step = 0.0001, CustomArrowStep = 0.005, Value = 1.0,
                CustomMinimumSize = new Vector2(104, 0),
                TooltipText = "Uniform scale multiplier (4-decimal precision; arrows nudge by 0.005)."
            };
            _spinScale.ValueChanged += (v) =>
            {
                _userModifiedTransform = true;
                if (!Mathf.IsEqualApprox((float)_sliderScale.Value, (float)v)) _sliderScale.SetValueNoSignal(v);
                ApplyScaleChangeKeepingCenter();
            };
            scaleHBox.AddChild(_spinScale);

            _sliderScale = new HSlider
            {
                MinValue = 0.001, MaxValue = 10.0, Step = 0.0005, Value = 1.0, ExpEdit = true,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
            };
            _sliderScale.ValueChanged += (v) =>
            {
                _userModifiedTransform = true;
                if (!Mathf.IsEqualApprox((float)_spinScale.Value, (float)v)) _spinScale.SetValueNoSignal(v);
                ApplyScaleChangeKeepingCenter();
            };
            scaleHBox.AddChild(_sliderScale);
            tBody.AddChild(scaleHBox);

            tBody.AddChild(new Label { Text = "Position Offset (X, Y, Z meters):" });
            var posHBox = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _spinPosX = CreateCoordSpinBox(-50.0, 50.0, 0.0001, "X");
            _spinPosY = CreateCoordSpinBox(-50.0, 50.0, 0.0001, "Y");
            _spinPosZ = CreateCoordSpinBox(-50.0, 50.0, 0.0001, "Z");
            _spinPosX.CustomArrowStep = 0.01; _spinPosY.CustomArrowStep = 0.01; _spinPosZ.CustomArrowStep = 0.01;
            posHBox.AddChild(_spinPosX); posHBox.AddChild(_spinPosY); posHBox.AddChild(_spinPosZ);
            tBody.AddChild(posHBox);
            _spinPosX.ValueChanged += (_) => { _userModifiedTransform = true; ApplyTransformToPreviewModel(); };
            _spinPosY.ValueChanged += (_) => { _userModifiedTransform = true; ApplyTransformToPreviewModel(); };
            _spinPosZ.ValueChanged += (_) => { _userModifiedTransform = true; ApplyTransformToPreviewModel(); };

            tBody.AddChild(new Label { Text = "Rotation (Pitch, Yaw, Roll degrees):" });
            var rotHBox = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _spinRotPitch = CreateCoordSpinBox(-180.0, 180.0, 0.01, "Pitch");
            _spinRotYaw = CreateCoordSpinBox(-180.0, 180.0, 0.01, "Yaw");
            _spinRotRoll = CreateCoordSpinBox(-180.0, 180.0, 0.01, "Roll");
            _spinRotPitch.CustomArrowStep = 1.0; _spinRotYaw.CustomArrowStep = 1.0; _spinRotRoll.CustomArrowStep = 1.0;
            rotHBox.AddChild(_spinRotPitch); rotHBox.AddChild(_spinRotYaw); rotHBox.AddChild(_spinRotRoll);
            tBody.AddChild(rotHBox);
            _spinRotPitch.ValueChanged += (_) => { _userModifiedTransform = true; ApplyTransformToPreviewModel(); };
            _spinRotYaw.ValueChanged += (_) => { _userModifiedTransform = true; ApplyTransformToPreviewModel(); };
            _spinRotRoll.ValueChanged += (_) => { _userModifiedTransform = true; ApplyTransformToPreviewModel(); };

            // Sculpt card moved to per-mesh [Sculpt] button in 4. Meshes (floating 3D Sculpt HUD);
            // keep global Non-Uniform Deform Scale inside Advanced Placement below!

            // Progressive Disclosure Toggle for Advanced Placement & Pose Calibration
            _btnTab1AdvancedToggle = new Button
            {
                Text = "▶ Advanced Placement, Flip & KNN Pose Calibration",
                ToggleMode = true,
                ButtonPressed = false,
                Alignment = HorizontalAlignment.Left,
                ThemeTypeVariation = "ToolbarButton",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TooltipText = "Expand non-uniform XYZ scaling, geometry mirroring, and legacy KNN reference pose sliders."
            };
            _boxTab1Advanced = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
            _boxTab1Advanced.AddThemeConstantOverride("separation", 10);
            _btnTab1AdvancedToggle.Toggled += (open) =>
            {
                _boxTab1Advanced.Visible = open;
                _btnTab1AdvancedToggle.Text = (open ? "▼ " : "▶ ") + "Advanced Placement, Flip & KNN Pose Calibration";
            };
            vBox.AddChild(_btnTab1AdvancedToggle);
            vBox.AddChild(_boxTab1Advanced);

            // Advanced Card: Non-Uniform Scale & Flip
            var (advScaleCard, advScaleBody) = CreateInspectorCard("Non-Uniform Deform Scale & Mirror");
            _boxTab1Advanced.AddChild(advScaleCard);
            advScaleBody.AddChild(new Label { Text = "Deform Scale (X, Y, Z multiplier):" });
            var scaleXyzHBox = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            scaleXyzHBox.AddThemeConstantOverride("separation", 4);
            _spinScaleX = CreateCoordSpinBox(0.05, 10.0, 0.001, "SX");
            _spinScaleY = CreateCoordSpinBox(0.05, 10.0, 0.001, "SY");
            _spinScaleZ = CreateCoordSpinBox(0.05, 10.0, 0.001, "SZ");
            _spinScaleX.CustomArrowStep = 0.01; _spinScaleY.CustomArrowStep = 0.01; _spinScaleZ.CustomArrowStep = 0.01;
            _spinScaleX.SetValueNoSignal(1.0); _spinScaleY.SetValueNoSignal(1.0); _spinScaleZ.SetValueNoSignal(1.0);
            _spinScaleX.ValueChanged += (_) => { _userModifiedTransform = true; ApplyScaleChangeKeepingCenter(); };
            _spinScaleY.ValueChanged += (_) => { _userModifiedTransform = true; ApplyScaleChangeKeepingCenter(); };
            _spinScaleZ.ValueChanged += (_) => { _userModifiedTransform = true; ApplyScaleChangeKeepingCenter(); };
            var btnResetXyz = new Button { Text = "1:1", ThemeTypeVariation = "ToolbarButton", CustomMinimumSize = new Vector2(36, 0) };
            btnResetXyz.Pressed += () =>
            {
                _userModifiedTransform = true;
                _spinScaleX.SetValueNoSignal(1.0); _spinScaleY.SetValueNoSignal(1.0); _spinScaleZ.SetValueNoSignal(1.0);
                ApplyScaleChangeKeepingCenter(immediate: true);
            };
            scaleXyzHBox.AddChild(_spinScaleX); scaleXyzHBox.AddChild(_spinScaleY); scaleXyzHBox.AddChild(_spinScaleZ); scaleXyzHBox.AddChild(btnResetXyz);
            advScaleBody.AddChild(scaleXyzHBox);

            var flipGeomRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            flipGeomRow.AddThemeConstantOverride("separation", 6);
            _btnFlipX = new Button { Text = "Flip X (L↔R)", ThemeTypeVariation = "ToolbarButton", ToggleMode = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 30) };
            SetButtonIcon(_btnFlipX, "res://assets/at-icons/mirror_horizontally.svg", 16);
            _btnFlipX.Toggled += (_) => OnGeometryFlipButtonToggled();
            _btnFlipY = new Button { Text = "Flip Y", ThemeTypeVariation = "ToolbarButton", ToggleMode = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 30) };
            SetButtonIcon(_btnFlipY, "res://assets/at-icons/mirror.svg", 16);
            _btnFlipY.Toggled += (_) => OnGeometryFlipButtonToggled();
            _btnFlipZ = new Button { Text = "Flip Z", ThemeTypeVariation = "ToolbarButton", ToggleMode = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 30) };
            SetButtonIcon(_btnFlipZ, "res://assets/at-icons/mirror.svg", 16);
            _btnFlipZ.Toggled += (_) => OnGeometryFlipButtonToggled();
            flipGeomRow.AddChild(_btnFlipX); flipGeomRow.AddChild(_btnFlipY); flipGeomRow.AddChild(_btnFlipZ);
            advScaleBody.AddChild(flipGeomRow);

            // Advanced Card: Legacy KNN Reference Pose Calibration
            var (poseCard, poseBody) = CreateInspectorCard("Reference Pose Calibration (KNN Fallback)");
            poseCard.Visible = false;
            _boxPoseCalibration = poseCard;
            _boxTab1Advanced.AddChild(poseCard);

            _optPosePreset = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ConfigureOptionButton(_optPosePreset);
            _optPosePreset.AddItem("Match Hero Bind Pose (A-Pose)", (int)CustomModelAutoRigger.PosePreset.MatchHeroBindPose);
            _optPosePreset.AddItem("T-Pose (Horizontal Arms)", (int)CustomModelAutoRigger.PosePreset.TPose);
            _optPosePreset.AddItem("A-Pose (Custom Limb Sliders)", (int)CustomModelAutoRigger.PosePreset.APoseCustomAngle);
            _optPosePreset.Select(0);
            _optPosePreset.ItemSelected += OnPosePresetChanged;
            poseBody.AddChild(_optPosePreset);

            var calBtnHBox = new HBoxContainer();
            calBtnHBox.AddThemeConstantOverride("separation", 6);
            _btnAutoCalibratePose = new Button { Text = "Auto-Fit Reference Pose", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            SetButtonIcon(_btnAutoCalibratePose, "res://assets/at-icons/sparkles.svg", 20, StatusTone.Success);
            _btnAutoCalibratePose.Pressed += () => AutoCalibratePoseFromMesh(triggerRigUpdate: true);
            calBtnHBox.AddChild(_btnAutoCalibratePose);
            _btnResetPoseCal = new Button { Text = "Reset Pose" };
            _btnResetPoseCal.Pressed += ResetPoseCalibration;
            calBtnHBox.AddChild(_btnResetPoseCal);
            poseBody.AddChild(calBtnHBox);

            _lblPoseCalHint = new Label { Text = "Adjust reference sliders so the cyan ghost matches your unrigged mesh.", AutowrapMode = TextServer.AutowrapMode.WordSmart };
            ImporterStyle.ApplyHintStyle(_lblPoseCalHint);
            _secondaryLabels.Add(_lblPoseCalHint);
            poseBody.AddChild(_lblPoseCalHint);

            _boxCustomArmAngle = new VBoxContainer { Visible = false };
            _boxCustomArmAngle.AddThemeConstantOverride("separation", 4);

            (HSlider slider, Label valLabel) AddCalSlider(string labelText, double min, double max, double step, string suffix, string tip)
            {
                var row = new HBoxContainer();
                row.AddChild(new Label { Text = labelText, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, TooltipText = tip });
                var valLbl = new Label { Text = $"0{suffix}" };
                row.AddChild(valLbl);
                _boxCustomArmAngle.AddChild(row);
                var sld = new HSlider { MinValue = min, MaxValue = max, Step = step, Value = 0.0, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, TooltipText = tip };
                sld.ValueChanged += (v) =>
                {
                    valLbl.Text = $"{v:0}{suffix}";
                    if (!_isUpdatingPoseSliders) OnCalibrationSliderChanged();
                };
                _boxCustomArmAngle.AddChild(sld);
                return (sld, valLbl);
            }

            (_sliderArmForward, _lblArmForwardVal) = AddCalSlider("Arm Forward / Back:", -45.0, 45.0, 1.0, "°", "Swings upper arms forward/back.");
            (_sliderElbowStraight, _lblElbowStraightVal) = AddCalSlider("Elbow Straighten:", 0.0, 100.0, 5.0, "%", "Unbends hero elbows toward T/A-pose.");
            (_sliderLegSpread, _lblLegSpreadVal) = AddCalSlider("Leg Stance Spread:", -25.0, 35.0, 1.0, "°", "Narrows or widens thigh stance.");

            var armHBox = new HBoxContainer();
            armHBox.AddChild(new Label { Text = "Arm Drop / Raise:", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            _lblArmAngleVal = new Label { Text = "0°" };
            armHBox.AddChild(_lblArmAngleVal);
            _boxCustomArmAngle.AddChild(armHBox);
            _sliderArmAngle = new HSlider { MinValue = -60.0, MaxValue = 75.0, Step = 1.0, Value = 0.0 };
            _sliderArmAngle.ValueChanged += (v) =>
            {
                _lblArmAngleVal.Text = $"{v:0}°";
                if (!_isUpdatingPoseSliders) OnCalibrationSliderChanged();
            };
            _boxCustomArmAngle.AddChild(_sliderArmAngle);
            poseBody.AddChild(_boxCustomArmAngle);

            return scroll;
        }

        private void RefreshTargetSubRigOptions()
        {
            _detectedSubRigs = CustomModelAutoRigger.DetectHeroSubRigs(_previewHeroSkeleton, _heroCodename);
            if (_optTargetSubRig == null || _boxTargetSubRigRow == null) return;

            _optTargetSubRig.Clear();
            int selectIdx = 0;
            for (int i = 0; i < _detectedSubRigs.Count; i++)
            {
                var p = _detectedSubRigs[i];
                string kindTag = p.Kind == CustomModelAutoRigger.HeroSubRigKind.Quadruped
                    ? "Quadruped"
                    : (string.IsNullOrEmpty(p.Prefix) ? "Main" : "Rider / Secondary");
                _optTargetSubRig.AddItem($"{p.DisplayName}  [{kindTag} · {p.BoneCount} bones]", i);
                _optTargetSubRig.SetItemMetadata(i, p.Prefix ?? "");
                if (string.Equals(p.Prefix ?? "", _targetRigPrefix ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    selectIdx = i;
                }
            }

            if (_optTargetSubRig.ItemCount > 0)
            {
                _optTargetSubRig.Select(selectIdx);
            }

            bool hasMultiRigs = _detectedSubRigs.Count > 1;
            _boxTargetSubRigRow.Visible = hasMultiRigs;
            if (_lblTargetSubRigHint != null && hasMultiRigs)
            {
                string names = string.Join(" + ", _detectedSubRigs.Select(r => r.DisplayName));
                _lblTargetSubRigHint.Text = $"Detected embedded character rigs: {names}. Select a companion rig to rig & swap it in its own slot without replacing the main hero.";
            }
        }

        private void SelectWorkflowModeById(int modeId)
        {
            if (_optWorkflowMode == null) return;
            for (int i = 0; i < _optWorkflowMode.ItemCount; i++)
            {
                if (_optWorkflowMode.GetItemId(i) == modeId)
                {
                    _optWorkflowMode.Select(i);
                    return;
                }
            }
        }

        private void SelectAccessoryBoneModeByEnum(AccessoryBoneMode mode)
        {
            if (_optAccBoneMode == null) return;
            for (int i = 0; i < _optAccBoneMode.ItemCount; i++)
            {
                if (_optAccBoneMode.GetItemId(i) == (int)mode)
                {
                    _optAccBoneMode.Select(i);
                    return;
                }
            }
        }

        private void OnTargetSubRigChanged(long idx)
        {
            if (_optTargetSubRig == null || idx < 0 || idx >= _optTargetSubRig.ItemCount) return;
            string prefix = _optTargetSubRig.GetItemMetadata((int)idx).AsString() ?? "";
            _targetRigPrefix = prefix;

            var profile = _detectedSubRigs.FirstOrDefault(p =>
                string.Equals(p.Prefix ?? "", prefix, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(prefix))
            {
                _isAdditionalCharacterSlot = true;
                _workflowIntent = ImportWorkflowIntent.AccessoryAddOrReplace;
                if (string.IsNullOrWhiteSpace(_accessorySlotId) || !_openedAsAccessorySlot)
                {
                    string cleanSlug = prefix.TrimEnd('_').ToLowerInvariant();
                    _accessorySlotId = $"char_{cleanSlug}";
                }
                SelectWorkflowModeById(3);
                SelectAccessoryBoneModeByEnum(AccessoryBoneMode.SkinToHero);
                if (_boxAccessorySetupCard != null) _boxAccessorySetupCard.Visible = true;
                if (_lblTitle != null)
                    _lblTitle.Text = $"MULTI-CHARACTER SLOT — {(profile?.DisplayName ?? prefix).ToUpperInvariant()}";

                if (_txtAccName != null && (string.IsNullOrWhiteSpace(_txtAccName.Text) || _txtAccName.Text == Path.GetFileNameWithoutExtension(_filePath)))
                {
                    string baseName = !string.IsNullOrEmpty(_filePath) ? Path.GetFileNameWithoutExtension(_filePath) : "Custom";
                    string rigTag = profile != null ? profile.DisplayName.Split(' ')[0] : prefix.TrimEnd('_');
                    _txtAccName.Text = $"{baseName} ({rigTag})";
                }

                // Switch away from RigidSingleBone so the companion character gets full skeletal skinning
                var srcSkel = GetValidSourceSkeleton();
                bool hasSrcRig = srcSkel != null && srcSkel.GetBoneCount() > 0;
                if (GetCurrentRiggingMethod() == CustomModelAutoRigger.RiggingMethod.RigidSingleBone)
                {
                    SelectRiggingMethodById((int)(hasSrcRig
                        ? CustomModelAutoRigger.RiggingMethod.PreRiggedSkeletonRemap
                        : CustomModelAutoRigger.RiggingMethod.LandmarkAutoRig));
                }

                // For quadruped companions (e.g. Calico's Ava cat_*), enable quadruped Auto-Snap (Front Legs, Back Legs, Spine/Head, Tail)
                if (profile?.Kind == CustomModelAutoRigger.HeroSubRigKind.Quadruped)
                {
                    _chkAutoAlignArms?.SetPressedNoSignal(true);
                    _chkAutoAlignLegs?.SetPressedNoSignal(true);
                    _chkAutoAlignHead?.SetPressedNoSignal(true);
                    _chkAutoAlignTail?.SetPressedNoSignal(true);
                }
                UpdateTab2SectionVisibility();

                // Sync Tab 4 Replace Mode to PartialAccessory so the main hero is never wiped out
                if (_optReplaceMode != null)
                {
                    for (int i = 0; i < _optReplaceMode.ItemCount; i++)
                    {
                        if (_optReplaceMode.GetItemId(i) == (int)CustomModelAutoRigger.ReplaceMode.PartialAccessory)
                        {
                            _optReplaceMode.Select(i);
                            SyncReplaceModeUI(i);
                            break;
                        }
                    }
                }

                // Auto-select ONLY the meshes driven by this companion sub-rig for Hide / Replace
                var subRigMeshKeys = CustomModelAutoRigger.CollectHeroMeshKeysForSubRig(
                    _previewHeroClone, _previewHeroSkeleton, prefix);
                var replaceSet = new HashSet<string>(subRigMeshKeys, StringComparer.OrdinalIgnoreCase);

                // Fallback to name-stem match (e.g. "cat_" -> "_cat_v2") if skin-weight scan returned 0 keys
                if (replaceSet.Count == 0)
                {
                    string prefixStem = prefix.TrimEnd('_').ToLowerInvariant();
                    if (!string.IsNullOrEmpty(prefixStem))
                    {
                        foreach (var keepChk in _heroKeepCheckboxes)
                        {
                            if (!GodotObject.IsInstanceValid(keepChk) || !keepChk.HasMeta("SubmeshName")) continue;
                            string key = keepChk.GetMeta("SubmeshName").AsString();
                            if (key.Contains(prefixStem, StringComparison.OrdinalIgnoreCase))
                                replaceSet.Add(key);
                        }
                    }
                }

                // ALWAYS keep all non-sub-rig hero meshes (e.g. Calico herself) visible and only replace sub-rig meshes!
                _isSyncingAccUi = true;
                try
                {
                    foreach (var repChk in _accReplaceCheckboxes)
                    {
                        if (GodotObject.IsInstanceValid(repChk) && repChk.HasMeta("SubmeshName"))
                        {
                            string key = repChk.GetMeta("SubmeshName").AsString();
                            repChk.SetPressedNoSignal(replaceSet.Contains(key));
                        }
                    }
                    foreach (var keepChk in _heroKeepCheckboxes)
                    {
                        if (GodotObject.IsInstanceValid(keepChk) && keepChk.HasMeta("SubmeshName"))
                        {
                            string key = keepChk.GetMeta("SubmeshName").AsString();
                            bool keep = !replaceSet.Contains(key);
                            keepChk.SetPressedNoSignal(keep);
                            if (_heroKeepCards.TryGetValue(keepChk, out var card) && GodotObject.IsInstanceValid(card))
                                card.SetActive(keep);
                        }
                    }
                }
                finally { _isSyncingAccUi = false; }

                SetAccessoryIntent(
                    replaceSet.Count > 0
                        ? CustomModelAutoRigger.AccessoryIntent.ReplacePart
                        : CustomModelAutoRigger.AccessoryIntent.AddAccessory,
                    triggerUpdate: false);
                UpdatePreviewHeroKeepAndGhostMaterials();

                SetBottomStatus(
                    $"Targeting embedded rig '{profile?.DisplayName ?? prefix}' (slot '{_accessorySlotId}', {replaceSet.Count} sub-rig mesh(es) replaced, main hero kept).",
                    StatusTone.Success);
            }
            else
            {
                if (!_openedAsAccessorySlot)
                {
                    _isAdditionalCharacterSlot = false;
                    _workflowIntent = ImportWorkflowIntent.FullCharacter;
                    _accessorySlotId = "";
                    SelectWorkflowModeById(0);
                    if (_boxAccessorySetupCard != null) _boxAccessorySetupCard.Visible = false;
                    if (_lblTitle != null) _lblTitle.Text = "CUSTOM 3D MODEL IMPORTER & AUTO-RIGGER";
                }
                SetBottomStatus("Targeting main hero skeleton.", StatusTone.Info);
            }

            UpdateToolbarForWorkflowIntent();
            AnalyzeModelRigStatus();
            RefreshManualPoseBoneOptions(_targetRigPrefix);
            AutoFitToHero();
            TriggerRealtimeRigUpdate();
        }

        private void OnWorkflowModeChanged(long idx)
        {
            if (_optWorkflowMode == null) return;
            int mode = _optWorkflowMode.GetItemId((int)idx);

            if (mode == 3) // Additional Character / Dual-Model Slot
            {
                _workflowIntent = ImportWorkflowIntent.AccessoryAddOrReplace;
                _isAdditionalCharacterSlot = true;
                if (string.IsNullOrWhiteSpace(_accessorySlotId))
                {
                    string slug = !string.IsNullOrEmpty(_targetRigPrefix)
                        ? _targetRigPrefix.TrimEnd('_').ToLowerInvariant()
                        : Guid.NewGuid().ToString("N")[..6];
                    _accessorySlotId = $"char_{slug}";
                }
                if (_boxAccessorySetupCard != null) _boxAccessorySetupCard.Visible = true;
                if (_lblTitle != null) _lblTitle.Text = "ADDITIONAL CHARACTER / DUAL-MODEL SLOT";
                SelectAccessoryBoneModeByEnum(AccessoryBoneMode.SkinToHero);

                var srcSkel = GetValidSourceSkeleton();
                bool hasSrcRig = srcSkel != null && srcSkel.GetBoneCount() > 0;
                if (GetCurrentRiggingMethod() == CustomModelAutoRigger.RiggingMethod.RigidSingleBone)
                {
                    SelectRiggingMethodById((int)(hasSrcRig
                        ? CustomModelAutoRigger.RiggingMethod.PreRiggedSkeletonRemap
                        : CustomModelAutoRigger.RiggingMethod.LandmarkAutoRig));
                }

                // If all hero keep checkboxes were unchecked from FullCharacter mode, restore them so the main hero stays visible!
                bool anyHeroKept = _heroKeepCheckboxes.Any(c => GodotObject.IsInstanceValid(c) && c.ButtonPressed);
                if (!anyHeroKept && _heroKeepCheckboxes.Count > 0)
                {
                    SetAccessoryIntent(CustomModelAutoRigger.AccessoryIntent.AddAccessory, triggerUpdate: false);
                    foreach (var keepChk in _heroKeepCheckboxes)
                    {
                        if (GodotObject.IsInstanceValid(keepChk) && _heroKeepCards.TryGetValue(keepChk, out var card) && GodotObject.IsInstanceValid(card))
                            card.SetActive(keepChk.ButtonPressed);
                    }
                }
                if (_optReplaceMode != null)
                {
                    for (int i = 0; i < _optReplaceMode.ItemCount; i++)
                    {
                        if (_optReplaceMode.GetItemId(i) == (int)CustomModelAutoRigger.ReplaceMode.PartialAccessory)
                        {
                            _optReplaceMode.Select(i);
                            SyncReplaceModeUI(i);
                            break;
                        }
                    }
                }

                UpdateToolbarForWorkflowIntent();
                AutoFitToHero();
                TriggerRealtimeRigUpdate();
                SetBottomStatus($"Multi-character slot '{_accessorySlotId}' active — keeps your main character slot intact.", StatusTone.Success);
                return;
            }

            _isAdditionalCharacterSlot = false;
            if (!string.IsNullOrEmpty(_targetRigPrefix))
            {
                _targetRigPrefix = "";
                if (_optTargetSubRig != null && _optTargetSubRig.ItemCount > 0)
                    _optTargetSubRig.Select(0);
                AnalyzeModelRigStatus();
                RefreshManualPoseBoneOptions("");
            }

            _workflowIntent = mode == 0 ? ImportWorkflowIntent.FullCharacter : ImportWorkflowIntent.AccessoryAddOrReplace;
            if (mode == 0)
            {
                if (!_openedAsAccessorySlot && (_accessorySlotId?.StartsWith("char_", StringComparison.OrdinalIgnoreCase) == true ||
                                                _accessorySlotId?.StartsWith("acc_", StringComparison.OrdinalIgnoreCase) == true))
                {
                    _accessorySlotId = "";
                }
                if (_lblTitle != null) _lblTitle.Text = "CUSTOM 3D MODEL IMPORTER & AUTO-RIGGER";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(_accessorySlotId))
                {
                    _accessorySlotId = $"acc_{Guid.NewGuid().ToString("N")[..6]}";
                }
                if (_lblTitle != null) _lblTitle.Text = "ACCESSORY & OUTFIT IMPORTER";
            }

            if (_boxAccessorySetupCard != null)
                _boxAccessorySetupCard.Visible = mode != 0;

            // When switching from FullCharacter (all hero meshes unchecked) to Accessory/Weapon mode,
            // restore all hero keep checkboxes so the original hero is kept visible by default!
            if (mode != 0)
            {
                bool anyHeroKept = _heroKeepCheckboxes.Any(c => GodotObject.IsInstanceValid(c) && c.ButtonPressed);
                if (!anyHeroKept && _heroKeepCheckboxes.Count > 0)
                {
                    SetAccessoryIntent(CustomModelAutoRigger.AccessoryIntent.AddAccessory, triggerUpdate: false);
                    foreach (var keepChk in _heroKeepCheckboxes)
                    {
                        if (GodotObject.IsInstanceValid(keepChk) && _heroKeepCards.TryGetValue(keepChk, out var card) && GodotObject.IsInstanceValid(card))
                            card.SetActive(keepChk.ButtonPressed);
                    }
                }
            }

            if (mode == 2) // Weapon / Handheld Prop
            {
                if (_optAccBoneMode != null) _optAccBoneMode.Select(0);
                SelectRigidBoneByName("weapon_hand_R");
                SyncAccBoneSelectionFromRigidBone();
            }
            UpdateToolbarForWorkflowIntent();
            TriggerRealtimeRigUpdate();
        }
    }
}

