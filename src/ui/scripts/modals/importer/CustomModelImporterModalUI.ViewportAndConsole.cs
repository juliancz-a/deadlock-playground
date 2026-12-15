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
        // Phase 1, 5, 6: Memory Footer, Light Mode Manual Rig Update, Console, Camera Presets, Bone Legend & Viewport Right-Click Disable
        private Label _lblMemoryStatus;
        private Button _btnManualRigUpdate;
        private Button _btnToggleConsole;
        private PanelContainer _consolePanel;
        private TextEdit _txtLogConsole;
        private HFlowContainer _boneLegendRow;
        private double _memPollTimer;
        private Vector2 _rightClickStartPos;
        private Vector2 _leftClickStartPos;
        private string _selectedViewportBoneName = "";
        private PanelContainer _boxSelectedBoneBadge;
        private Label _lblSelectedBoneName;
        private Label _lblSelectedBoneRole;
        private Button _btnSelBonePhysics;
        private Button _btnSelBoneDisable;
        private Button _btnSelBonePaint;
        private Button _btnSelBoneRemap;
        private Button _btnToggleBonesOnTop;
        private bool _bonesOnTop = true;
        private MultiMeshInstance3D _bonesJointPointsMesh;
        private CheckBox _chkBoneFilterCore;
        private CheckBox _chkBoneFilterFingers;
        private CheckBox _chkBoneFilterPhysics;
        private CheckBox _chkBoneFilterSubdivided;

        private VBoxContainer _viewportBottomRightStack;
        private PanelContainer _viewportCameraPill;

        // Manual Bone Pose 3D Viewport HUD & Visual Highlight Indicator
        private Control _manualPoseViewportHud;
        private OptionButton _optHudManualPoseBone;
        private Button _btnHudManualPosePropagate;
        private Button _btnHudManualPoseMirror;
        private Label _lblHudManualPoseDelta;
        private MeshInstance3D _manualPoseIndicatorMesh;
        private bool _isSyncingManualPoseHud;

        private bool IsManualPoseGizmoActive()
        {
            if (IsPinEditActive() || IsWeightPaintActive() || IsMeshCutActive() || IsImportedSculptActive() || IsWeaponSocketHudActive())
                return false;
            return _optGizmoTarget != null && _optGizmoTarget.Selected >= 0 &&
                   _optGizmoTarget.GetItemId(_optGizmoTarget.Selected) == 6;
        }

        private void ToggleDirectManualPoseMode(bool on)
        {
            if (on)
            {
                // Exit any conflicting viewport overlay mode cleanly
                if (IsMeshCutActive()) ExitMeshCutMode();
                if (IsImportedSculptActive()) ExitImportedSculptMode();
                if (IsWeaponSocketHudActive()) ExitWeaponSocketHud();
                if (_isGizmoEditingSyntheticChain) SetSyntheticChainGizmoActive(false);
                if (_btnWeightPaintMode != null && _btnWeightPaintMode.ButtonPressed)
                    _btnWeightPaintMode.ButtonPressed = false;
                if (_isEditReferenceBonesMode)
                    _isEditReferenceBonesMode = false;

                // Automatically turn on bone visibility so the user can see & click any bone directly in 3D
                if (!_showBones)
                {
                    _showBones = true;
                    _btnToggleBones?.SetPressedNoSignal(true);
                    if (_boneLegendRow != null) _boneLegendRow.Visible = true;
                }

                // Ensure a valid bone is selected
                if (string.IsNullOrEmpty(GetSelectedManualPoseBoneName()))
                    RefreshManualPoseBoneOptions(_targetRigPrefix);

                SelectGizmoTargetById(6);
                RedrawBoneWireframe();
                RedrawManualPoseIndicator();
                SyncManualPoseViewportHud();
                SetBottomStatus("Manual Pose Bone mode — click any bone in 3D or pick from the top bar, then drag the gizmo to lift/rotate.", StatusTone.Info);
            }
            else
            {
                if (IsManualPoseGizmoActive())
                    SelectGizmoTargetById(0);
                SyncManualPoseViewportHud();
                RedrawManualPoseIndicator();
                if (_showBones) RedrawBoneWireframe();
            }
        }

        private void BuildManualPoseViewportHud(Control viewportPanel)
        {
            if (viewportPanel == null) return;

            var topMargin = new MarginContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Visible = false
            };
            topMargin.AddThemeConstantOverride("margin_left", 10);
            topMargin.AddThemeConstantOverride("margin_right", 10);
            topMargin.AddThemeConstantOverride("margin_top", 10);
            viewportPanel.AddChild(topMargin);
            _manualPoseViewportHud = topMargin;

            var pill = new PanelContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
                SizeFlagsVertical = Control.SizeFlags.ShrinkBegin,
                MouseFilter = Control.MouseFilterEnum.Stop
            };
            pill.AddThemeStyleboxOverride("panel", GetHudFloatingPanelStyle());
            topMargin.AddChild(pill);

            var pad = new MarginContainer();
            pad.AddThemeConstantOverride("margin_left", 8);
            pad.AddThemeConstantOverride("margin_right", 8);
            pad.AddThemeConstantOverride("margin_top", 4);
            pad.AddThemeConstantOverride("margin_bottom", 4);
            pill.AddChild(pad);

            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 6);
            pad.AddChild(row);

            var lblTitle = new Label
            {
                Text = "Pose Bone:",
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                ThemeTypeVariation = "BadgeLabelInfo"
            };
            row.AddChild(lblTitle);

            _optHudManualPoseBone = new OptionButton
            {
                CustomMinimumSize = new Vector2(150, 26),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                TooltipText = "Select the bone to move/rotate (or click any bone directly in the 3D viewport)"
            };
            ConfigureOptionButton(_optHudManualPoseBone, 150);
            _optHudManualPoseBone.ItemSelected += (idx) =>
            {
                if (_isSyncingManualPoseHud || _optHudManualPoseBone == null) return;
                string bn = _optHudManualPoseBone.GetItemMetadata((int)idx).AsString();
                if (!string.IsNullOrEmpty(bn))
                {
                    _selectedViewportBoneName = bn;
                    TrySelectManualPoseBone(bn);
                    if (_showBones) RedrawBoneWireframe();
                    RedrawManualPoseIndicator();
                    SyncManualPoseViewportHud();
                }
            };
            row.AddChild(_optHudManualPoseBone);

            _lblHudManualPoseDelta = new Label
            {
                Text = "0.0cm",
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                ThemeTypeVariation = "MutedLabel",
                TooltipText = "Current position / rotation offset on this bone"
            };
            row.AddChild(_lblHudManualPoseDelta);

            row.AddChild(CreateViewportHudSeparator());

            _btnHudManualPosePropagate = CreateViewportHudButton("Chain", 52, 26, toggle: true, pressed: true,
                tip: "Propagate movement & rotation to child bones (e.g. lifting chest carries shoulders, arms & head)");
            _btnHudManualPosePropagate.Toggled += (on) =>
            {
                if (_isSyncingManualPoseHud) return;
                _chkManualPosePropagate?.SetPressedNoSignal(on);
                OnManualPoseSpinboxChanged();
                ApplyHudSubtleToggleVisual(_btnHudManualPosePropagate, on);
            };
            row.AddChild(_btnHudManualPosePropagate);

            _btnHudManualPoseMirror = CreateViewportHudButton("Mirror", 54, 26, toggle: true, pressed: false,
                tip: "Mirror edits symmetrically to the opposite L/R bone");
            _btnHudManualPoseMirror.Toggled += (on) =>
            {
                if (_isSyncingManualPoseHud) return;
                _chkManualPoseMirror?.SetPressedNoSignal(on);
                ApplyHudSubtleToggleVisual(_btnHudManualPoseMirror, on);
            };
            row.AddChild(_btnHudManualPoseMirror);

            row.AddChild(CreateViewportHudSeparator());

            var btnResetBone = CreateViewportHudButton("Reset Bone", 76, 26, tip: "Reset manual offset on the selected bone");
            btnResetBone.Pressed += () =>
            {
                string bn = GetSelectedManualPoseBoneName();
                if (string.IsNullOrEmpty(bn)) return;
                _manualBonePoseOffsets.Remove(bn);
                if (_chkManualPoseMirror?.ButtonPressed ?? false)
                {
                    string mirrored = CustomWeightPaintEditor.MirrorBoneName(bn);
                    if (!string.IsNullOrEmpty(mirrored)) _manualBonePoseOffsets.Remove(mirrored);
                }
                SyncManualPoseSpinboxesFromSelected();
                UpdateManualPoseSummaryLabel();
                UpdateGizmoTargetTransform();
                if (_showBones) RedrawBoneWireframe();
                RedrawManualPoseIndicator();
                SyncManualPoseViewportHud();
                TriggerRealtimeRigUpdate();
            };
            row.AddChild(btnResetBone);

            var btnDone = CreateViewportHudButton("Done ✓", 62, 26, tip: "Exit Manual Bone Pose mode (keeps your baked pose offsets)");
            btnDone.ThemeTypeVariation = "PrimaryActionButton";
            btnDone.Pressed += () => ToggleDirectManualPoseMode(false);
            row.AddChild(btnDone);
        }

        private void SyncManualPoseViewportHud()
        {
            bool active = IsManualPoseGizmoActive();
            if (_btnViewportManualPose != null && GodotObject.IsInstanceValid(_btnViewportManualPose))
            {
                _btnViewportManualPose.SetPressedNoSignal(active);
                ApplyHudSubtleToggleVisual(_btnViewportManualPose, active);
            }
            if (_manualPoseViewportHud == null || !GodotObject.IsInstanceValid(_manualPoseViewportHud))
                return;

            _manualPoseViewportHud.Visible = active;
            if (!active) return;

            _isSyncingManualPoseHud = true;
            try
            {
                if (_optHudManualPoseBone != null && _optManualPoseBone != null)
                {
                    _optHudManualPoseBone.Clear();
                    for (int i = 0; i < _optManualPoseBone.ItemCount; i++)
                    {
                        _optHudManualPoseBone.AddItem(_optManualPoseBone.GetItemText(i), i);
                        _optHudManualPoseBone.SetItemMetadata(i, _optManualPoseBone.GetItemMetadata(i));
                    }
                    if (_optManualPoseBone.Selected >= 0 && _optManualPoseBone.Selected < _optHudManualPoseBone.ItemCount)
                        _optHudManualPoseBone.Select(_optManualPoseBone.Selected);
                }

                bool prop = _chkManualPosePropagate?.ButtonPressed ?? true;
                bool mir = _chkManualPoseMirror?.ButtonPressed ?? false;
                if (_btnHudManualPosePropagate != null)
                {
                    _btnHudManualPosePropagate.SetPressedNoSignal(prop);
                    ApplyHudSubtleToggleVisual(_btnHudManualPosePropagate, prop);
                }
                if (_btnHudManualPoseMirror != null)
                {
                    _btnHudManualPoseMirror.SetPressedNoSignal(mir);
                    ApplyHudSubtleToggleVisual(_btnHudManualPoseMirror, mir);
                }

                if (_lblHudManualPoseDelta != null)
                {
                    string bn = GetSelectedManualPoseBoneName();
                    if (!string.IsNullOrEmpty(bn) && _manualBonePoseOffsets.TryGetValue(bn, out var off) && off != null && !off.IsIdentity)
                    {
                        float distCm = off.PositionOffset.Length() * 100f;
                        float rotMax = MathF.Max(MathF.Abs(off.RotationDeg.X), MathF.Max(MathF.Abs(off.RotationDeg.Y), MathF.Abs(off.RotationDeg.Z)));
                        _lblHudManualPoseDelta.Text = rotMax > 0.5f
                            ? $"Δ {distCm:F1}cm · {rotMax:F0}°"
                            : $"Δ {distCm:F1}cm";
                    }
                    else
                    {
                        _lblHudManualPoseDelta.Text = "0.0cm";
                    }
                }
            }
            finally
            {
                _isSyncingManualPoseHud = false;
            }
        }

        private Transform3D[] ComputeActiveManualPoseVertDeltasOrNull()
        {
            if (_previewHeroSkeleton == null || _manualBonePoseOffsets.Count == 0)
                return null;
            return CustomModelAutoRigger.TryComputeManualBonePoseMatrices(_previewHeroSkeleton, _manualBonePoseOffsets, out var vertDeltas, out _)
                ? vertDeltas
                : null;
        }

        private Vector3 GetDisplayedBoneOriginInSkelSpace(int boneIdx, Transform3D[] manualVertDeltas)
        {
            if (_previewHeroSkeleton == null || boneIdx < 0 || boneIdx >= _previewHeroSkeleton.GetBoneCount())
                return Vector3.Zero;

            Vector3 poseOrigin = _previewHeroSkeleton.GetBoneGlobalPose(boneIdx).Origin;
            if (manualVertDeltas == null || boneIdx >= manualVertDeltas.Length)
                return poseOrigin;

            Transform3D rest = _previewHeroSkeleton.GetBoneGlobalRest(boneIdx);
            Vector3 posedRestOrigin = manualVertDeltas[boneIdx] * rest.Origin;
            // Apply current animation pose delta relative to rest so wireframe tracks BOTH manual pose AND playback
            Transform3D animDelta = _previewHeroSkeleton.GetBoneGlobalPose(boneIdx) * rest.AffineInverse();
            return animDelta * posedRestOrigin;
        }

        private void RedrawManualPoseIndicator()
        {
            if (_previewHeroSkeleton == null || !GodotObject.IsInstanceValid(_previewHeroSkeleton))
            {
                if (_manualPoseIndicatorMesh != null && GodotObject.IsInstanceValid(_manualPoseIndicatorMesh))
                    _manualPoseIndicatorMesh.Visible = false;
                return;
            }

            bool active = IsManualPoseGizmoActive();
            if (!active)
            {
                if (_manualPoseIndicatorMesh != null && GodotObject.IsInstanceValid(_manualPoseIndicatorMesh))
                    _manualPoseIndicatorMesh.Visible = false;
                return;
            }

            string boneName = GetSelectedManualPoseBoneName();
            int bIdx = !string.IsNullOrEmpty(boneName) ? _previewHeroSkeleton.FindBone(boneName) : -1;
            if (bIdx < 0)
            {
                if (_manualPoseIndicatorMesh != null && GodotObject.IsInstanceValid(_manualPoseIndicatorMesh))
                    _manualPoseIndicatorMesh.Visible = false;
                return;
            }

            var boneStickShader = GetBoneStickShader();
            if (_manualPoseIndicatorMesh == null || !GodotObject.IsInstanceValid(_manualPoseIndicatorMesh) || _manualPoseIndicatorMesh.GetParent() != _previewHeroSkeleton)
            {
                if (_manualPoseIndicatorMesh != null && GodotObject.IsInstanceValid(_manualPoseIndicatorMesh))
                    _manualPoseIndicatorMesh.QueueFree();
                Material indMat = boneStickShader != null
                    ? new ShaderMaterial { Shader = boneStickShader, RenderPriority = 99 }
                    : new StandardMaterial3D
                    {
                        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                        VertexColorUseAsAlbedo = true,
                        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                        NoDepthTest = true,
                        RenderPriority = 99
                    };
                _manualPoseIndicatorMesh = new MeshInstance3D
                {
                    Name = "ManualPoseBoneIndicator",
                    Layers = 1u,
                    MaterialOverride = indMat
                };
                _previewHeroSkeleton.AddChild(_manualPoseIndicatorMesh);
            }

            var manualVertDeltas = ComputeActiveManualPoseVertDeltasOrNull();
            Vector3 restOrigin = _previewHeroSkeleton.GetBoneGlobalPose(bIdx).Origin;
            Vector3 posedOrigin = GetDisplayedBoneOriginInSkelSpace(bIdx, manualVertDeltas);
            Vector3 camLocal = (_previewCamera != null && _previewHeroSkeleton.IsInsideTree())
                ? _previewHeroSkeleton.GlobalTransform.AffineInverse() * _previewCamera.GlobalPosition
                : new Vector3(0f, 1.2f, 3.0f);

            bool useRibbons = boneStickShader != null;
            var im = new ImmediateMesh();
            im.SurfaceBegin(useRibbons ? Mesh.PrimitiveType.Triangles : Mesh.PrimitiveType.Lines);

            void EmitSeg(Vector3 a, Vector3 b, Color c, float hw)
            {
                if (useRibbons) AddOutlinedBoneQuad(im, a, b, camLocal, hw, c);
                else { im.SurfaceSetColor(c); im.SurfaceAddVertex(a); im.SurfaceAddVertex(b); }
            }

            // 1. Highlighted bone segment from parent -> active bone (bright cyan)
            int parentIdx = _previewHeroSkeleton.GetBoneParent(bIdx);
            Color activeCol = new Color(0.20f, 0.98f, 1.0f, 1.0f);
            if (parentIdx >= 0)
            {
                Vector3 pOrigin = GetDisplayedBoneOriginInSkelSpace(parentIdx, manualVertDeltas);
                EmitSeg(pOrigin, posedOrigin, activeCol, 0.0055f);
            }

            // 2. Highlight immediate children (or entire propagated chain if Propagate is ON)
            bool prop = _chkManualPosePropagate?.ButtonPressed ?? true;
            int bCount = _previewHeroSkeleton.GetBoneCount();
            var chainSet = new HashSet<int> { bIdx };
            if (prop)
            {
                bool added = true;
                while (added)
                {
                    added = false;
                    for (int i = 0; i < bCount; i++)
                    {
                        if (!chainSet.Contains(i) && chainSet.Contains(_previewHeroSkeleton.GetBoneParent(i)))
                        {
                            chainSet.Add(i);
                            added = true;
                        }
                    }
                }
            }
            Color chainCol = new Color(1.0f, 0.85f, 0.25f, 0.95f);
            for (int i = 0; i < bCount; i++)
            {
                int p = _previewHeroSkeleton.GetBoneParent(i);
                if (p < 0) continue;
                bool drawChild = (p == bIdx) || (prop && chainSet.Contains(i) && chainSet.Contains(p));
                if (!drawChild) continue;
                EmitSeg(GetDisplayedBoneOriginInSkelSpace(p, manualVertDeltas),
                        GetDisplayedBoneOriginInSkelSpace(i, manualVertDeltas),
                        p == bIdx ? activeCol : chainCol,
                        p == bIdx ? 0.0050f : 0.0038f);
            }

            // 3. Bright orange-gold displacement tether line from original rest origin -> moved origin + 3D cross at rest origin
            float disp = restOrigin.DistanceTo(posedOrigin);
            if (disp > 0.002f)
            {
                Color tetherCol = new Color(1.0f, 0.55f, 0.12f, 1.0f);
                EmitSeg(restOrigin, posedOrigin, tetherCol, 0.0052f);

                float cs = 0.022f;
                Color crossCol = new Color(1.0f, 0.55f, 0.12f, 0.92f);
                EmitSeg(restOrigin - new Vector3(cs, 0, 0), restOrigin + new Vector3(cs, 0, 0), crossCol, 0.0032f);
                EmitSeg(restOrigin - new Vector3(0, cs, 0), restOrigin + new Vector3(0, cs, 0), crossCol, 0.0032f);
                EmitSeg(restOrigin - new Vector3(0, 0, cs), restOrigin + new Vector3(0, 0, cs), crossCol, 0.0032f);
            }

            // 4. Crisp 3D diamond halo around the active bone's current pivot
            float r = 0.032f;
            Vector3 up = posedOrigin + new Vector3(0, r, 0), dn = posedOrigin - new Vector3(0, r, 0);
            Vector3 lt = posedOrigin - new Vector3(r, 0, 0), rt = posedOrigin + new Vector3(r, 0, 0);
            Vector3 fw = posedOrigin + new Vector3(0, 0, r), bk = posedOrigin - new Vector3(0, 0, r);
            EmitSeg(up, rt, Colors.White, 0.0038f); EmitSeg(rt, dn, Colors.White, 0.0038f);
            EmitSeg(dn, lt, Colors.White, 0.0038f); EmitSeg(lt, up, Colors.White, 0.0038f);
            EmitSeg(up, fw, Colors.White, 0.0038f); EmitSeg(fw, dn, Colors.White, 0.0038f);
            EmitSeg(dn, bk, Colors.White, 0.0038f); EmitSeg(bk, up, Colors.White, 0.0038f);

            im.SurfaceEnd();
            _manualPoseIndicatorMesh.Mesh = im;
            _manualPoseIndicatorMesh.Visible = true;
        }

        private VBoxContainer EnsureViewportBottomRightStack(Control viewportPanel)
        {
            if (_viewportBottomRightStack != null && GodotObject.IsInstanceValid(_viewportBottomRightStack))
                return _viewportBottomRightStack;

            var margin = new MarginContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            margin.AddThemeConstantOverride("margin_left", 10);
            margin.AddThemeConstantOverride("margin_right", 10);
            margin.AddThemeConstantOverride("margin_top", 10);
            margin.AddThemeConstantOverride("margin_bottom", 10);
            viewportPanel.AddChild(margin);

            _viewportBottomRightStack = new VBoxContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd,
                SizeFlagsVertical = Control.SizeFlags.ShrinkEnd,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            _viewportBottomRightStack.AddThemeConstantOverride("separation", 8);
            margin.AddChild(_viewportBottomRightStack);
            return _viewportBottomRightStack;
        }

        private void BuildViewportCameraPill(Control viewportPanel)
        {
            if (viewportPanel == null) return;
            var stack = EnsureViewportBottomRightStack(viewportPanel);

            var pill = new PanelContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd,
                SizeFlagsVertical = Control.SizeFlags.ShrinkEnd,
                MouseFilter = Control.MouseFilterEnum.Stop
            };
            pill.AddThemeStyleboxOverride("panel", GetHudFloatingPanelStyle());
            stack.AddChild(pill);
            _viewportCameraPill = pill;

            var pad = new MarginContainer();
            pad.AddThemeConstantOverride("margin_left", 6);
            pad.AddThemeConstantOverride("margin_right", 6);
            pad.AddThemeConstantOverride("margin_top", 4);
            pad.AddThemeConstantOverride("margin_bottom", 4);
            pill.AddChild(pad);

            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);
            pad.AddChild(row);

            foreach (string camPreset in new[] { "Front", "Side", "3/4", "Frame" })
            {
                var btnCam = CreateViewportHudButton(camPreset, 42, 24, tip: $"Snap preview camera to {camPreset} view");
                string capturedCam = camPreset;
                btnCam.Pressed += () => SetCameraPreset(capturedCam);
                row.AddChild(btnCam);
            }
        }
        private CheckBox _chkBoneFilterAccessory;
        private CheckBox _chkBoneFilterDisabled;
        private CheckBox _chkBoneFilterVanilla;
        private int _boneSourceFilterMode = 0; // 0 = Modded Only (default), 1 = Vanilla Hero, 2 = Both
        private readonly Button[] _boneSourceFilterBtns = new Button[3];
        private Shader _jointRingShaderCache;
        private Shader _boneStickShaderCache;
        private readonly HashSet<string> _activeCustomWeightedBoneNames = new(StringComparer.OrdinalIgnoreCase);

        private Shader GetJointRingShader()
        {
            if (_jointRingShaderCache == null)
            {
                _jointRingShaderCache = GD.Load<Shader>("res://assets/shaders/importer_joint_ring.gdshader");
            }
            return _jointRingShaderCache;
        }

        private Shader GetBoneStickShader()
        {
            if (_boneStickShaderCache == null)
            {
                _boneStickShaderCache = GD.Load<Shader>("res://assets/shaders/importer_bone_stick.gdshader");
            }
            return _boneStickShaderCache;
        }

        private static void AddOutlinedBoneQuad(ImmediateMesh im, Vector3 a, Vector3 b, Vector3 camLocalPos, float halfWidth, Color col)
        {
            Vector3 seg = b - a;
            if (seg.LengthSquared() < 1e-8f) return;
            Vector3 mid = (a + b) * 0.5f;
            Vector3 viewDir = camLocalPos - mid;
            Vector3 side = seg.Cross(viewDir);
            if (side.LengthSquared() < 1e-8f)
            {
                side = seg.Cross(Vector3.Up);
                if (side.LengthSquared() < 1e-8f) side = seg.Cross(Vector3.Right);
            }
            side = side.Normalized() * halfWidth;

            Vector3 a0 = a - side;
            Vector3 a1 = a + side;
            Vector3 b0 = b - side;
            Vector3 b1 = b + side;

            im.SurfaceSetColor(col);
            im.SurfaceSetUV(new Vector2(0f, 0f)); im.SurfaceAddVertex(a0);
            im.SurfaceSetUV(new Vector2(1f, 0f)); im.SurfaceAddVertex(b0);
            im.SurfaceSetUV(new Vector2(1f, 1f)); im.SurfaceAddVertex(b1);

            im.SurfaceSetUV(new Vector2(0f, 0f)); im.SurfaceAddVertex(a0);
            im.SurfaceSetUV(new Vector2(1f, 1f)); im.SurfaceAddVertex(b1);
            im.SurfaceSetUV(new Vector2(0f, 1f)); im.SurfaceAddVertex(a1);
        }

        private void RebuildActiveCustomWeightedBoneSet()
        {
            _activeCustomWeightedBoneNames.Clear();
            if (_previewRiggedContainer == null || !GodotObject.IsInstanceValid(_previewRiggedContainer) || _previewHeroSkeleton == null)
                return;
            int bCount = _previewHeroSkeleton.GetBoneCount();
            foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewRiggedContainer))
            {
                if (mi?.Mesh == null) continue;
                var skin = mi.Skin;
                for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                {
                    var arrays = mi.Mesh.SurfaceGetArrays(s);
                    if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.Weights) continue;
                    var bones = CustomModelAutoRigger.GetInt32Array(arrays[(int)Mesh.ArrayType.Bones]);
                    var weights = CustomModelAutoRigger.GetFloat32Array(arrays[(int)Mesh.ArrayType.Weights]);
                    if (bones == null || weights == null) continue;
                    int n = Math.Min(bones.Length, weights.Length);
                    for (int i = 0; i < n; i++)
                    {
                        if (weights[i] <= 0.01f) continue;
                        int bindIdx = bones[i];
                        int skelIdx = bindIdx;
                        if (skin != null && bindIdx >= 0 && bindIdx < skin.GetBindCount())
                        {
                            string bn = skin.GetBindName(bindIdx);
                            if (!string.IsNullOrEmpty(bn))
                                skelIdx = _previewHeroSkeleton.FindBone(bn);
                            else
                                skelIdx = skin.GetBindBone(bindIdx);
                        }
                        if (skelIdx >= 0 && skelIdx < bCount)
                        {
                            _activeCustomWeightedBoneNames.Add(_previewHeroSkeleton.GetBoneName(skelIdx));
                        }
                    }
                }
            }
        }

        private void FocusCameraOnReferenceHand(bool left)
        {
            if (_previewCamera == null) return;
            EnsureReferenceRigInitialized(false);
            string side = left ? "L" : "R";
            if (_referenceRig == null || !_referenceRig.Joints.TryGetValue("Wrist" + side, out var wristLocal))
                return;
            Transform3D xf = BuildCurrentAlignedTransform();
            Vector3 targetWorld = xf * wristLocal;
            if (_referenceRig.Joints.TryGetValue("Elbow" + side, out var elbowLocal))
            {
                Vector3 dir = (targetWorld - (xf * elbowLocal));
                if (dir.LengthSquared() > 1e-6f) targetWorld += dir.Normalized() * 0.06f;
            }
            _orbitTarget = targetWorld;
            _orbitDist = 0.40f;
            _orbitPitch = 0.35f;
            _orbitYaw = left ? 0.35f : -0.35f;
            UpdateCamera();
        }

        private void SetCameraPreset(string preset)
        {
            var (heroMin, heroMax, heroOk) = _previewHeroClone != null
                ? CustomModelAutoRigger.ComputeAuthenticHeroBounds(_previewHeroClone)
                : (Vector3.Zero, new Vector3(0, 2.0f, 0), false);
            bool isSmallProp = IsSmallOrNonHumanoidTarget(heroMin, heroMax, heroOk);
            Vector3 heroSize = heroOk ? (heroMax - heroMin) : new Vector3(0.8f, 2.0f, 0.8f);
            float heroMaxDim = MathF.Max(0.15f, MathF.Max(heroSize.X, MathF.Max(heroSize.Y, heroSize.Z)));
            float h = heroOk ? MathF.Max(1.0f, heroMax.Y - MathF.Min(0f, heroMin.Y)) : 2.2f;
            _orbitTarget = heroOk
                ? new Vector3((heroMin.X + heroMax.X) * 0.5f, (heroMin.Y + heroMax.Y) * 0.5f, (heroMin.Z + heroMax.Z) * 0.5f)
                : new Vector3(0f, 1.0f, 0f);
            _orbitDist = isSmallProp
                ? Mathf.Max(heroMaxDim * 1.9f, 0.55f)
                : Mathf.Max(h * 1.55f, 2.2f);

            switch (preset)
            {
                case "Front":
                    _orbitYaw = 0f;
                    _orbitPitch = 0.08f;
                    break;
                case "Side":
                    _orbitYaw = Mathf.Pi * 0.5f;
                    _orbitPitch = 0.08f;
                    break;
                case "3/4":
                    _orbitYaw = Mathf.DegToRad(35f);
                    _orbitPitch = Mathf.DegToRad(14f);
                    break;
                case "Frame":
                    _orbitPitch = 0.12f;
                    break;
            }
            UpdateCamera();
        }

        private void UpdateFooterMemoryIndicator()
        {
            if (_lblMemoryStatus != null && GodotObject.IsInstanceValid(_lblMemoryStatus))
            {
                _lblMemoryStatus.Text = ImporterMemoryGuard.FormatFooterMemoryText();
            }
        }

        private void AppendConsoleMessage(string text)
        {
            if (_txtLogConsole == null || !GodotObject.IsInstanceValid(_txtLogConsole) || string.IsNullOrWhiteSpace(text))
                return;
            string ts = DateTime.Now.ToString("HH:mm:ss");
            _txtLogConsole.Text = string.IsNullOrEmpty(_txtLogConsole.Text)
                ? $"[{ts}] {text}"
                : $"{_txtLogConsole.Text}\n[{ts}] {text}";
            _txtLogConsole.ScrollVertical = _txtLogConsole.GetLineCount();
        }

        private void BuildSelectedBoneBadgeOverlay(Control viewportPanel)
        {
            if (viewportPanel == null) return;
            var overlayMargin = new MarginContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            overlayMargin.AddThemeConstantOverride("margin_left", 10);
            overlayMargin.AddThemeConstantOverride("margin_right", 10);
            overlayMargin.AddThemeConstantOverride("margin_top", 10);
            overlayMargin.AddThemeConstantOverride("margin_bottom", 10);
            viewportPanel.AddChild(overlayMargin);

            _boxSelectedBoneBadge = new PanelContainer
            {
                ThemeTypeVariation = "InspectorSectionPanel",
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
                SizeFlagsVertical = Control.SizeFlags.ShrinkEnd,
                CustomMinimumSize = new Vector2(280, 0),
                Visible = false,
                MouseFilter = Control.MouseFilterEnum.Stop
            };
            overlayMargin.AddChild(_boxSelectedBoneBadge);

            var vBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            vBox.AddThemeConstantOverride("separation", 5);
            _boxSelectedBoneBadge.AddChild(vBox);

            var hdr = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            hdr.AddThemeConstantOverride("separation", 6);
            _lblSelectedBoneName = new Label
            {
                Text = "Bone",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                ClipText = true
            };
            ImporterStyle.ApplyFontSize(_lblSelectedBoneName, ImporterStyle.FontBody);
            _lblSelectedBoneName.AddThemeColorOverride("font_color", Colors.White);
            hdr.AddChild(_lblSelectedBoneName);

            var btnClose = new Button
            {
                Text = "×",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(24, 24),
                TooltipText = "Clear bone selection"
            };
            btnClose.Pressed += () =>
            {
                _selectedViewportBoneName = "";
                UpdateSelectedBoneBadge();
                if (_showBones) RedrawBoneWireframe();
            };
            hdr.AddChild(btnClose);
            vBox.AddChild(hdr);

            _lblSelectedBoneRole = new Label
            {
                Text = "Role",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            ImporterStyle.ApplyHintStyle(_lblSelectedBoneRole);
            _secondaryLabels.Add(_lblSelectedBoneRole);
            vBox.AddChild(_lblSelectedBoneRole);

            var actionRow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            actionRow.AddThemeConstantOverride("h_separation", 6);
            actionRow.AddThemeConstantOverride("v_separation", 4);

            _btnSelBonePhysics = new Button
            {
                Text = "Physics",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(68, 26),
                TooltipText = "Toggle Jiggle / Rigid and open in Physics tree"
            };
            _btnSelBonePhysics.Pressed += OnSelBonePhysicsPressed;
            actionRow.AddChild(_btnSelBonePhysics);

            _btnSelBoneDisable = new Button
            {
                Text = "Disable",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(68, 26),
                TooltipText = "Disable or Re-Enable this bone (collapses weights to parent)"
            };
            _btnSelBoneDisable.Pressed += OnSelBoneDisablePressed;
            actionRow.AddChild(_btnSelBoneDisable);

            _btnSelBonePaint = new Button
            {
                Text = "Paint Weights",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(92, 26),
                TooltipText = "Switch to Bone Weight Editor with this bone selected"
            };
            _btnSelBonePaint.Pressed += OnSelBonePaintPressed;
            actionRow.AddChild(_btnSelBonePaint);

            _btnSelBoneRemap = new Button
            {
                Text = "Remap",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(60, 26),
                TooltipText = "Jump to Bones -> Remap tab"
            };
            _btnSelBoneRemap.Pressed += OnSelBoneRemapPressed;
            actionRow.AddChild(_btnSelBoneRemap);

            vBox.AddChild(actionRow);
        }

        private BoneChainDef FindChainForViewportBone(string bName)
        {
            if (string.IsNullOrEmpty(bName) || _boneChains == null) return null;
            return _boneChains.FirstOrDefault(c =>
                c.RootSourceBone.Equals(bName, StringComparison.OrdinalIgnoreCase) ||
                c.AppendedHeroBoneNames.Any(a => a.Equals(bName, StringComparison.OrdinalIgnoreCase)) ||
                c.SourceBoneNames.Any(s => s.Equals(bName, StringComparison.OrdinalIgnoreCase)));
        }

        private static bool IsRigidHubChain(BoneChainDef ch) =>
            ch != null && (ch.Name.Contains("[Rigid]", StringComparison.OrdinalIgnoreCase) ||
                           ch.Category.Contains("Hub", StringComparison.OrdinalIgnoreCase));

        private void UpdateSelectedBoneBadge()
        {
            if (_boxSelectedBoneBadge == null) return;
            if (IsPinEditActive() || string.IsNullOrEmpty(_selectedViewportBoneName) || _previewHeroSkeleton == null ||
                _previewHeroSkeleton.FindBone(_selectedViewportBoneName) < 0)
            {
                _boxSelectedBoneBadge.Visible = false;
                return;
            }

            string bName = _selectedViewportBoneName;
            bool isDisabled = _disabledSourceBones.Contains(bName);
            var chain = FindChainForViewportBone(bName);
            bool isHub = IsRigidHubChain(chain);
            bool isFinger = bName.Contains("finger_", StringComparison.OrdinalIgnoreCase) ||
                            bName.Contains("thumb", StringComparison.OrdinalIgnoreCase) ||
                            bName.Contains("index", StringComparison.OrdinalIgnoreCase) ||
                            bName.Contains("middle", StringComparison.OrdinalIgnoreCase) ||
                            bName.Contains("ring", StringComparison.OrdinalIgnoreCase) ||
                            bName.Contains("pinky", StringComparison.OrdinalIgnoreCase);

            _lblSelectedBoneName.Text = $"Bone: {bName}";
            if (isDisabled)
                _lblSelectedBoneRole.Text = "Disabled (weights collapsed onto parent)";
            else if (chain != null)
                _lblSelectedBoneRole.Text = isHub
                    ? $"Rigid Hub: {chain.Name} • Anchor: {chain.AnchorHeroBone}"
                    : $"Chain: {chain.Name} • {(chain.Policy == ChainPolicy.PreservePhysicsChain ? "Jiggle Physics" : "Rigid")}";
            else if (isFinger)
                _lblSelectedBoneRole.Text = "Finger Bone";
            else
                _lblSelectedBoneRole.Text = "Core / Skeleton Bone";

            if (_btnSelBoneDisable != null)
                _btnSelBoneDisable.Text = isDisabled ? "Re-Enable" : "Disable";

            if (_btnSelBonePhysics != null)
            {
                _btnSelBonePhysics.Visible = chain != null;
                if (chain != null)
                {
                    bool isJiggle = chain.Policy == ChainPolicy.PreservePhysicsChain;
                    _btnSelBonePhysics.Text = isHub ? "View Chain" : (isJiggle ? "Set Rigid" : "Set Jiggle");
                }
            }

            _boxSelectedBoneBadge.Visible = true;
        }

        private void OnSelBonePhysicsPressed()
        {
            var chain = FindChainForViewportBone(_selectedViewportBoneName);
            if (chain == null) return;
            if (!IsRigidHubChain(chain))
            {
                chain.Policy = chain.Policy == ChainPolicy.PreservePhysicsChain
                    ? ChainPolicy.CollapseToNearestCore
                    : ChainPolicy.PreservePhysicsChain;
            }
            _selectedChain = chain;
            if (_rightTabs != null && _rightTabs.GetTabCount() > 2)
                _rightTabs.CurrentTab = 2; // 3_ Bones
            SetBonesSubView(2); // Physics
            MarkRemapStaleAndRefresh();
            RefreshClothingChainsPanel();
            UpdateSelectedBoneBadge();
            if (_showBones) RedrawBoneWireframe();
        }

        private void OnSelBoneDisablePressed()
        {
            if (string.IsNullOrEmpty(_selectedViewportBoneName)) return;
            ToggleBoneDisabled(_selectedViewportBoneName);
            UpdateSelectedBoneBadge();
        }

        private void OnSelBonePaintPressed()
        {
            InspectWeightsForBone(_selectedViewportBoneName);
        }

        private void InspectWeightsForBone(string boneName)
        {
            if (string.IsNullOrEmpty(boneName)) return;
            // Always jump directly to Tab 3 (3. Bones) -> Weights sub-view so the Weight Paint panel is visible!
            if (_rightTabs != null && _rightTabs.GetTabCount() > 2)
                _rightTabs.CurrentTab = 2; // 3. Bones
            SetBonesSubView(1); // Dedicated Weights workspace
            HostWeightPaintSectionIn(_boxTab3WeightPaintHost);
            PopulatePaintBoneDropdown();
            if (_btnWeightPaintMode != null && !_btnWeightPaintMode.ButtonPressed)
                _btnWeightPaintMode.ButtonPressed = true;
            SelectPaintBoneByName(boneName);
            RefreshChainPaintQuickBones();
        }

        private Button _btnStressTestPopover;
        private PanelContainer _boxStressTestPopover;

        private void BuildStressTestViewportPopover(Control viewportPanel)
        {
            if (viewportPanel == null) return;

            var stack = EnsureViewportBottomRightStack(viewportPanel);

            _boxStressTestPopover = new PanelContainer
            {
                ThemeTypeVariation = "InspectorSectionPanel",
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd,
                SizeFlagsVertical = Control.SizeFlags.ShrinkEnd,
                CustomMinimumSize = new Vector2(310, 0),
                Visible = false,
                MouseFilter = Control.MouseFilterEnum.Stop
            };
            stack.AddChild(_boxStressTestPopover);
            // Always keep Stress Test popover stacked above the Camera Pill
            stack.MoveChild(_boxStressTestPopover, 0);

            var pad = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            pad.AddThemeConstantOverride("margin_left", 10);
            pad.AddThemeConstantOverride("margin_right", 10);
            pad.AddThemeConstantOverride("margin_top", 8);
            pad.AddThemeConstantOverride("margin_bottom", 10);
            _boxStressTestPopover.AddChild(pad);

            var stressBody = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            stressBody.AddThemeConstantOverride("separation", 6);
            pad.AddChild(stressBody);

            var hdr = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            hdr.AddThemeConstantOverride("separation", 6);
            var lblTitle = new Label
            {
                Text = "Physics Stress Test",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            ImporterStyle.ApplyFontSize(lblTitle, ImporterStyle.FontBody);
            _accentLabels.Add(lblTitle);
            hdr.AddChild(lblTitle);

            var btnStressReset = new Button
            {
                Text = "Reset",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(54, 24),
                TooltipText = "Reset all stress test motions and pose sliders back to normal."
            };
            ImporterStyle.ApplyFontSize(btnStressReset, ImporterStyle.FontHint);
            btnStressReset.Pressed += () => SetPhysicsStressTestPose(0f, 0f, false, stopVent: true);
            hdr.AddChild(btnStressReset);

            var btnClose = new Button
            {
                Text = "×",
                ThemeTypeVariation = "ToolbarButton",
                CustomMinimumSize = new Vector2(24, 24),
                TooltipText = "Close stress test popover"
            };
            btnClose.Pressed += () =>
            {
                if (_btnStressTestPopover != null) _btnStressTestPopover.ButtonPressed = false;
                else if (_boxStressTestPopover != null) _boxStressTestPopover.Visible = false;
            };
            hdr.AddChild(btnClose);
            stressBody.AddChild(hdr);

            // 1. Unified Motion Mode selector (replaces 8+ separate motion buttons with one clean dropdown)
            var motionRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            motionRow.AddThemeConstantOverride("separation", 8);
            var lblMotion = new Label
            {
                Text = "Motion",
                CustomMinimumSize = new Vector2(54, 0)
            };
            ImporterStyle.ApplyFontSize(lblMotion, ImporterStyle.FontHint);
            _secondaryLabels.Add(lblMotion);
            motionRow.AddChild(lblMotion);

            _optStressMotionMode = new OptionButton
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(180, 28),
                TooltipText = "Choose an automated motion or Deadlock physics test. Sliders below can also be adjusted anytime."
            };
            ConfigureOptionButton(_optStressMotionMode);
            _optStressMotionMode.AddItem("None (Manual Sliders)", 0);
            _optStressMotionMode.AddItem("Torso Twist Loop (±55°)", 1);
            _optStressMotionMode.AddItem("Body Spin (360°)", 2);
            _optStressMotionMode.AddItem("Walk Back / Shake", 3);
            _optStressMotionMode.AddItem("Deep Crouch (90°)", 4);
            _optStressMotionMode.AddItem("Side Strafe & Slide", 5);
            _optStressMotionMode.AddItem("Air Vent — Mid (35 m/s)", 6);
            _optStressMotionMode.AddItem("Air Vent — Endgame (42 m/s)", 7);
            _optStressMotionMode.Selected = 0;
            _optStressMotionMode.ItemSelected += (idx) =>
                ApplyStressMotionModeSelection(_optStressMotionMode.GetItemId((int)idx));
            motionRow.AddChild(_optStressMotionMode);
            stressBody.AddChild(motionRow);

            // Contextual Air Vent / Strafe telemetry & options (shown ONLY when a Vent or Strafe mode is active)
            _boxStressVentOptions = new VBoxContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                Visible = false
            };
            _boxStressVentOptions.AddThemeConstantOverride("separation", 5);

            var ventDirRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            ventDirRow.AddThemeConstantOverride("separation", 8);
            var lblDir = new Label { Text = "Launch", CustomMinimumSize = new Vector2(54, 0) };
            ImporterStyle.ApplyFontSize(lblDir, ImporterStyle.FontHint);
            _secondaryLabels.Add(lblDir);
            ventDirRow.AddChild(lblDir);

            _optStressVentDir = new OptionButton
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(150, 26),
                TooltipText = "Launch direction relative to hero facing. Backward+Up is the worst case for back hair clipping."
            };
            ConfigureOptionButton(_optStressVentDir);
            _optStressVentDir.AddItem("Back + Up (Worst Case)", 0);
            _optStressVentDir.AddItem("Forward + Up", 1);
            _optStressVentDir.AddItem("Side + Up", 2);
            _optStressVentDir.AddItem("Vertical Burst", 3);
            _optStressVentDir.Selected = 0;
            _optStressVentDir.ItemSelected += (idx) =>
            {
                _stressVentDirIndex = (int)idx;
                _stressVentTimer = 0f;
            };
            ventDirRow.AddChild(_optStressVentDir);
            _boxStressVentOptions.AddChild(ventDirRow);

            _chkStressStrictValve = new CheckBox
            {
                Text = "Strict 1-Pass Valve Solver",
                ButtonPressed = _stressStrictValve1Pass,
                TooltipText = "Matches Deadlock's compiled 1-pass Rubikon cloth solver during vent launches."
            };
            _chkStressStrictValve.AddThemeFontSizeOverride("font_size", 11);
            _chkStressStrictValve.Toggled += (on) => _stressStrictValve1Pass = on;
            _boxStressVentOptions.AddChild(_chkStressStrictValve);

            _lblStressVentTelemetry = new Label
            {
                Text = "Idle",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            _lblStressVentTelemetry.AddThemeFontSizeOverride("font_size", 11);
            _lblStressVentTelemetry.AddThemeColorOverride("font_color", ImporterStyle.HintColor);
            _boxStressVentOptions.AddChild(_lblStressVentTelemetry);
            stressBody.AddChild(_boxStressVentOptions);

            stressBody.AddChild(new HSeparator());

            // 2. Clean single-row pose sliders (tooltips explain details instead of multi-line paragraphs)
            (HSlider Slider, Label Val) AddCompactStressSlider(
                string labelText, string tip, double min, double max, Action<double> onChanged)
            {
                var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                row.AddThemeConstantOverride("separation", 8);
                var lbl = new Label
                {
                    Text = labelText,
                    CustomMinimumSize = new Vector2(78, 0),
                    TooltipText = tip
                };
                ImporterStyle.ApplyFontSize(lbl, ImporterStyle.FontHint);
                _secondaryLabels.Add(lbl);
                var sld = new HSlider
                {
                    MinValue = min,
                    MaxValue = max,
                    Step = 1.0,
                    Value = 0.0,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                    TooltipText = tip
                };
                var val = new Label
                {
                    Text = "0°",
                    CustomMinimumSize = new Vector2(36, 0),
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                ImporterStyle.ApplyFontSize(val, ImporterStyle.FontHint);
                _primaryLabels.Add(val);
                sld.ValueChanged += (v) => onChanged(v);
                row.AddChild(lbl);
                row.AddChild(sld);
                row.AddChild(val);
                stressBody.AddChild(row);
                return (sld, val);
            }

            (_sliderStressTorsoTwist, _lblValStressTorsoTwist) = AddCompactStressSlider(
                "Torso Twist",
                "Twists spine_1 (20%) + spine_2 (35%) + spine_3 (45%) around Y to expose chest/spine shear and anchor-bone mismatches.",
                -75.0, 75.0,
                (v) =>
                {
                    _stressTorsoTwistDeg = (float)v;
                    if (_lblValStressTorsoTwist != null) _lblValStressTorsoTwist.Text = $"{v:+0;-0;0}°";
                });

            (_sliderStressHeadPitch, _lblValStressHeadPitch) = AddCompactStressSlider(
                "Head Pitch",
                "Pitches head (70%) + neck_0 (30%) down or up.",
                -60.0, 75.0,
                (v) =>
                {
                    _stressHeadPitchDeg = (float)v;
                    if (_lblValStressHeadPitch != null) _lblValStressHeadPitch.Text = $"{v:+0;-0;0}°";
                });

            (_sliderStressCrouchLean, _lblValStressCrouchLean) = AddCompactStressSlider(
                "Crouch Lean",
                "Leans spine_1..3 forward to test crouch + look-up folds.",
                0.0, 50.0,
                (v) =>
                {
                    _stressCrouchLeanDeg = (float)v;
                    if (_lblValStressCrouchLean != null) _lblValStressCrouchLean.Text = $"{v:F0}°";
                });

            // 3. One compact row of 3 quick pose chips
            var quickRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            quickRow.AddThemeConstantOverride("separation", 6);
            Button MakeQuickChip(string text, Action onPress)
            {
                var b = new Button
                {
                    Text = text,
                    ThemeTypeVariation = "ToolbarButton",
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    CustomMinimumSize = new Vector2(0, 26)
                };
                ImporterStyle.ApplyFontSize(b, ImporterStyle.FontHint);
                b.Pressed += onPress;
                return b;
            }
            quickRow.AddChild(MakeQuickChip("Look Up", () => SetPhysicsStressTestPose(65f, 0f, _stressWalkBackShake)));
            quickRow.AddChild(MakeQuickChip("Look Down", () => SetPhysicsStressTestPose(-45f, 0f, _stressWalkBackShake)));
            quickRow.AddChild(MakeQuickChip("Crouch + Up", () => SetPhysicsStressTestPose(65f, 38f, _stressWalkBackShake)));
            stressBody.AddChild(quickRow);
        }

        private void SelectPaintBoneByName(string boneName)
        {
            if (_optPaintBone == null || string.IsNullOrEmpty(boneName)) return;
            // Clear search filter if it would hide the target bone in the visible list
            if (_txtPaintBoneSearch != null && !string.IsNullOrEmpty(_txtPaintBoneSearch.Text) &&
                !boneName.Contains(_txtPaintBoneSearch.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                _txtPaintBoneSearch.Text = "";
            }

            int foundIdx = -1;
            for (int i = 0; i < _optPaintBone.ItemCount; i++)
            {
                if (_optPaintBone.GetItemText(i).Equals(boneName, StringComparison.OrdinalIgnoreCase))
                {
                    foundIdx = i;
                    break;
                }
            }
            if (foundIdx < 0 && _previewHeroSkeleton != null)
            {
                int skelIdx = _previewHeroSkeleton.FindBone(boneName);
                if (skelIdx >= 0)
                {
                    _optPaintBone.AddItem(_previewHeroSkeleton.GetBoneName(skelIdx), skelIdx);
                    foundIdx = _optPaintBone.ItemCount - 1;
                }
            }
            if (foundIdx >= 0)
            {
                _optPaintBone.Select(foundIdx);
                // If current filter mode hides this bone in the visible list, switch to 'All' so it is always visible & highlighted!
                bool inCatalog = _paintBoneCatalog.Any(e => e.Name.Equals(boneName, StringComparison.OrdinalIgnoreCase));
                if (!inCatalog && _paintBoneFilterMode != 2)
                {
                    _paintBoneFilterMode = 2;
                    for (int k = 0; k < 3; k++) _paintBoneFilterBtns[k]?.SetPressedNoSignal(k == 2);
                }
                UpdateResetBoneButtonLabel();
                RebuildPaintBoneListUI();
                SyncWeightPaintHudFromControls();
                RefreshWeightPaintHeatmap();
            }
        }

        private void OnSelBoneRemapPressed()
        {
            if (_rightTabs != null && _rightTabs.GetTabCount() > 2)
                _rightTabs.CurrentTab = 2; // 3_ Bones
            SetBonesSubView(0); // Remap
            if (!string.IsNullOrEmpty(_selectedViewportBoneName) &&
                _boneRowsByCanonical.TryGetValue(_selectedViewportBoneName, out var entry))
            {
                entry.BoneDropdown?.GrabFocus();
            }
        }

        private int PickNearestViewportBone(Vector2 clickPos, float maxPixelDist = 24.0f)
        {
            if (_previewCamera == null || _previewHeroSkeleton == null) return -1;
            int bestBone = -1;
            float bestScore = maxPixelDist;
            Transform3D skelGlobal = _previewHeroSkeleton.IsInsideTree() ? _previewHeroSkeleton.GlobalTransform : Transform3D.Identity;
            int bCount = _previewHeroSkeleton.GetBoneCount();
            int origCount = _previewHeroSkeleton.HasMeta("OriginalHeroBoneCount")
                ? _previewHeroSkeleton.GetMeta("OriginalHeroBoneCount").AsInt32()
                : bCount;
            var appendedKinds = BuildAppendedBoneColorMap();
            var manualVertDeltas = ComputeActiveManualPoseVertDeltasOrNull();

            for (int b = 0; b < bCount; b++)
            {
                string bName = _previewHeroSkeleton.GetBoneName(b);
                if (!ClassifyBoneOverlay(bName, b, origCount, appendedKinds).Visible)
                    continue;

                Vector3 wp = skelGlobal * GetDisplayedBoneOriginInSkelSpace(b, manualVertDeltas);
                if (!_previewCamera.IsPositionBehind(wp))
                {
                    Vector2 sp = _previewCamera.UnprojectPosition(wp);
                    float dJoint = sp.DistanceTo(clickPos);
                    // Prioritize clicking directly on joint rings (0.72x score bonus) over nearby bone sticks
                    if (dJoint < maxPixelDist && dJoint * 0.72f < bestScore)
                    {
                        bestScore = dJoint * 0.72f;
                        bestBone = b;
                    }
                }

                int p = _previewHeroSkeleton.GetBoneParent(b);
                if (p >= 0 && b > 0)
                {
                    Vector3 wpParent = skelGlobal * _previewHeroSkeleton.GetBoneGlobalPose(p).Origin;
                    if (!_previewCamera.IsPositionBehind(wp) && !_previewCamera.IsPositionBehind(wpParent))
                    {
                        Vector2 spChild = _previewCamera.UnprojectPosition(wp);
                        Vector2 spParent = _previewCamera.UnprojectPosition(wpParent);
                        Vector2 closestSeg = Geometry2D.GetClosestPointToSegment(clickPos, spParent, spChild);
                        float dSeg = closestSeg.DistanceTo(clickPos);
                        if (dSeg < maxPixelDist * 0.75f && dSeg < bestScore)
                        {
                            bestScore = dSeg;
                            bestBone = b;
                        }
                    }
                }
            }
            return bestBone;
        }

        private bool TryHandleViewportBoneLeftClick(InputEvent @event)
        {
            if ((!_showBones && !_showColliders) || _previewCamera == null || _previewHeroSkeleton == null) return false;
            if (IsMeshCutActive() || IsWeightPaintActive() || IsDeformBrushActive() || IsImportedSculptActive() || IsPinEditActive()) return false;
            if (@event is not InputEventMouseButton mb || mb.ButtonIndex != MouseButton.Left) return false;

            if (mb.Pressed)
            {
                _leftClickStartPos = mb.Position;
                return false;
            }

            if (mb.Position.DistanceTo(_leftClickStartPos) > 8.0f) return false;

            if (_showBones)
            {
                int bestBone = PickNearestViewportBone(mb.Position, 24.0f);
                if (bestBone >= 0)
                {
                    string bName = _previewHeroSkeleton.GetBoneName(bestBone);
                    _selectedViewportBoneName = bName;
                    var ch = FindChainForViewportBone(bName);
                    if (ch != null)
                    {
                        _selectedChain = ch;
                        RefreshClothingChainsPanel();
                    }
                    UpdateSelectedBoneBadge();
                    RedrawBoneWireframe();
                    int activeGizmo = _optGizmoTarget?.Selected >= 0 ? _optGizmoTarget.GetItemId(_optGizmoTarget.Selected) : 0;
                    if (activeGizmo == 6)
                    {
                        TrySelectManualPoseBone(bName);
                    }
                    SetBottomStatus($"Selected bone '{bName}'.", StatusTone.Info);
                    return true;
                }
            }

            if (_showColliders)
            {
                var pickedCol = PickNearestViewportCollider(mb.Position, 20.0f);
                if (pickedCol != null)
                {
                    _selectedCollider = pickedCol;
                    SetPhysicsSubView(1);
                    RefreshBodyCollidersPanel();
                    RedrawColliderWireframe();
                    SetBottomStatus($"Selected collider '{pickedCol.DisplayName}' ({pickedCol.BoneName}).", StatusTone.Info);
                    return true;
                }
            }
            return false;
        }

        private StandardMaterial3D _collidersWireMat;

        private BodyCollisionCapsuleDef PickNearestViewportCollider(Vector2 clickPos, float maxPixelDist = 20.0f)
        {
            if (_previewCamera == null || _previewHeroSkeleton == null || _bodyCollisionCapsules == null || _bodyCollisionCapsules.Count == 0)
                return null;

            Transform3D skelGlobal = _previewHeroSkeleton.IsInsideTree() ? _previewHeroSkeleton.GlobalTransform : Transform3D.Identity;
            BodyCollisionCapsuleDef best = null;
            float bestDist = maxPixelDist;

            foreach (var cap in _bodyCollisionCapsules)
            {
                if (cap == null || !cap.Enabled) continue;
                int bIdx = _previewHeroSkeleton.FindBone(cap.BoneName);
                if (bIdx < 0) continue;

                Transform3D boneWorld = skelGlobal * _previewHeroSkeleton.GetBoneGlobalPose(bIdx);
                Vector3 wp0 = boneWorld * cap.EffectivePoint0;
                Vector3 wp1 = boneWorld * cap.EffectivePoint1;
                if (_previewCamera.IsPositionBehind(wp0) && _previewCamera.IsPositionBehind(wp1)) continue;

                Vector2 sp0 = _previewCamera.UnprojectPosition(wp0);
                Vector2 sp1 = _previewCamera.UnprojectPosition(wp1);
                float d = DistancePointToSegment2D(clickPos, sp0, sp1);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = cap;
                }
            }
            return best;
        }

        private static float DistancePointToSegment2D(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.LengthSquared();
            if (lenSq < 1e-5f) return p.DistanceTo(a);
            float t = Mathf.Clamp((p - a).Dot(ab) / lenSq, 0.0f, 1.0f);
            return p.DistanceTo(a + ab * t);
        }

        private void RedrawColliderWireframe()
        {
            _collidersDirty = false;
            if (_collidersDebugMesh == null || !GodotObject.IsInstanceValid(_collidersDebugMesh)) return;
            if (!_showColliders || _previewHeroSkeleton == null || _bodyCollisionCapsules == null || _bodyCollisionCapsules.Count == 0)
            {
                _collidersDebugMesh.Mesh = null;
                return;
            }

            if (_collidersWireMat == null)
            {
                _collidersWireMat = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    VertexColorUseAsAlbedo = true,
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                    NoDepthTest = true,
                    RenderPriority = 90
                };
            }

            Transform3D skelGlobal = _previewHeroSkeleton.IsInsideTree() ? _previewHeroSkeleton.GlobalTransform : Transform3D.Identity;
            var im = new ImmediateMesh();
            bool hasSurface = false;

            const int RingSegs = 16;
            const int ArcSegs = 8;

            foreach (var cap in _bodyCollisionCapsules)
            {
                if (cap == null) continue;
                int bIdx = _previewHeroSkeleton.FindBone(cap.BoneName);
                if (bIdx < 0) continue;

                if (!hasSurface)
                {
                    im.SurfaceBegin(Mesh.PrimitiveType.Lines);
                    hasSurface = true;
                }

                bool isSel = ReferenceEquals(cap, _selectedCollider);
                Color col = !cap.Enabled
                    ? new Color(0.48f, 0.52f, 0.58f, 0.25f)
                    : (isSel
                        ? new Color(1.0f, 0.85f, 0.22f, 0.96f)
                        : (cap.Shape == ColliderShapeKind.Box
                            ? new Color(0.98f, 0.58f, 0.20f, 0.78f)
                            : new Color(0.20f, 0.90f, 0.96f, 0.65f)));

                Transform3D boneWorld = skelGlobal * _previewHeroSkeleton.GetBoneGlobalPose(bIdx);

                void EmitLine(Vector3 a, Vector3 b)
                {
                    im.SurfaceSetColor(col);
                    im.SurfaceAddVertex(a);
                    im.SurfaceSetColor(col);
                    im.SurfaceAddVertex(b);
                }

                if (cap.Shape == ColliderShapeKind.Box)
                {
                    Basis rotLocal = Basis.FromEuler(new Vector3(
                        Mathf.DegToRad(cap.LocalRotationDeg.X),
                        Mathf.DegToRad(cap.LocalRotationDeg.Y),
                        Mathf.DegToRad(cap.LocalRotationDeg.Z)));
                    Basis boxBasis = (boneWorld.Basis.Orthonormalized() * rotLocal).Orthonormalized();
                    Vector3 boxCenter = boneWorld * cap.LocalOffsetMeters;
                    float worldScale = (boneWorld.Basis.X.Length() + boneWorld.Basis.Y.Length() + boneWorld.Basis.Z.Length()) / 3f;
                    if (worldScale < 0.01f) worldScale = 1.0f;
                    Vector3 h = cap.EffectiveBoxHalfExtents * worldScale;

                    Vector3 hx = boxBasis.X * h.X;
                    Vector3 hy = boxBasis.Y * h.Y;
                    Vector3 hz = boxBasis.Z * h.Z;

                    Vector3 c000 = boxCenter - hx - hy - hz;
                    Vector3 c100 = boxCenter + hx - hy - hz;
                    Vector3 c010 = boxCenter - hx + hy - hz;
                    Vector3 c110 = boxCenter + hx + hy - hz;
                    Vector3 c001 = boxCenter - hx - hy + hz;
                    Vector3 c101 = boxCenter + hx - hy + hz;
                    Vector3 c011 = boxCenter - hx + hy + hz;
                    Vector3 c111 = boxCenter + hx + hy + hz;

                    // 12 edges of oriented box
                    EmitLine(c000, c100); EmitLine(c010, c110); EmitLine(c001, c101); EmitLine(c011, c111);
                    EmitLine(c000, c010); EmitLine(c100, c110); EmitLine(c001, c011); EmitLine(c101, c111);
                    EmitLine(c000, c001); EmitLine(c100, c101); EmitLine(c010, c011); EmitLine(c110, c111);
                    // Diagonal X on back face (-Z) when PlanarizeBackOnly is enabled
                    if (cap.PlanarizeBackOnly)
                    {
                        EmitLine(c000, c110);
                        EmitLine(c100, c010);
                    }
                    continue;
                }

                Vector3 wp0 = boneWorld * cap.EffectivePoint0;
                Vector3 wp1 = boneWorld * cap.EffectivePoint1;
                float r0 = cap.EffectiveRadius0;
                float r1 = cap.EffectiveRadius1;

                Vector3 delta = wp1 - wp0;
                float axisLen = delta.Length();
                Vector3 axis = axisLen > 1e-4f ? delta / axisLen : Vector3.Up;
                Vector3 refVec = Mathf.Abs(axis.Dot(Vector3.Up)) < 0.92f ? Vector3.Up : Vector3.Right;
                Vector3 tangent = axis.Cross(refVec).Normalized();
                Vector3 binormal = axis.Cross(tangent).Normalized();

                void EmitRing(Vector3 center, float radius)
                {
                    for (int i = 0; i < RingSegs; i++)
                    {
                        float a0 = (i / (float)RingSegs) * Mathf.Tau;
                        float a1 = ((i + 1) / (float)RingSegs) * Mathf.Tau;
                        Vector3 pA = center + (tangent * Mathf.Cos(a0) + binormal * Mathf.Sin(a0)) * radius;
                        Vector3 pB = center + (tangent * Mathf.Cos(a1) + binormal * Mathf.Sin(a1)) * radius;
                        EmitLine(pA, pB);
                    }
                }

                // End rings & midpoint ring
                EmitRing(wp0, r0);
                if (axisLen > 1e-4f)
                {
                    EmitRing((wp0 + wp1) * 0.5f, (r0 + r1) * 0.5f);
                    EmitRing(wp1, r1);
                }

                // 6 longitudinal ribs
                for (int r = 0; r < 6; r++)
                {
                    float ang = (r / 6.0f) * Mathf.Tau;
                    Vector3 radial = tangent * Mathf.Cos(ang) + binormal * Mathf.Sin(ang);
                    EmitLine(wp0 + radial * r0, wp1 + radial * r1);
                }

                // 2 orthogonal dome meridian arcs per end cap (shows spherical rounded ends cleanly)
                for (int m = 0; m < 2; m++)
                {
                    Vector3 dir = m == 0 ? tangent : binormal;
                    for (int s = 0; s < ArcSegs; s++)
                    {
                        float t0 = (s / (float)ArcSegs) * Mathf.Pi;
                        float t1 = ((s + 1) / (float)ArcSegs) * Mathf.Pi;
                        // Cap 0 dome faces -axis
                        Vector3 c0A = wp0 + (dir * Mathf.Cos(t0) - axis * Mathf.Sin(t0)) * r0;
                        Vector3 c0B = wp0 + (dir * Mathf.Cos(t1) - axis * Mathf.Sin(t1)) * r0;
                        EmitLine(c0A, c0B);
                        // Cap 1 dome faces +axis
                        Vector3 c1A = wp1 + (dir * Mathf.Cos(t0) + axis * Mathf.Sin(t0)) * r1;
                        Vector3 c1B = wp1 + (dir * Mathf.Cos(t1) + axis * Mathf.Sin(t1)) * r1;
                        EmitLine(c1A, c1B);
                    }
                }
            }

            // Phase 2: Draw live Source 2 cloth_collision_radius$0 spheres on the selected chain's joints
            // using PhysicsParamResolver (zero hardcoded radii), highlighting capsule penetrations in red.
            if (_showClothSpheres && _selectedChain != null && _selectedChain.Policy == ChainPolicy.PreservePhysicsChain)
            {
                var chainBones = GetActiveChainBoneNames(_selectedChain);
                int boneCount = chainBones.Count;
                for (int k = 0; k < boneCount; k++)
                {
                    string srcName = chainBones[k];
                    string appName = (_selectedChain.AppendedHeroBoneNames != null && k < _selectedChain.AppendedHeroBoneNames.Count)
                        ? _selectedChain.AppendedHeroBoneNames[k]
                        : srcName;
                    int bIdx = _previewHeroSkeleton.FindBone(appName);
                    if (bIdx < 0) bIdx = _previewHeroSkeleton.FindBone(srcName);
                    if (bIdx < 0) continue;

                    float t = boneCount > 1 ? k / (float)(boneCount - 1) : 0f;
                    var ov = _selectedChain.FindJointOverride(srcName, appName);
                    var resolved = PhysicsParamResolver.ResolveClothNode(_selectedChain, t, k == 0, ov);
                    float radiusM = resolved.CollisionRadiusInches * 0.0254f;
                    if (radiusM < 0.002f) continue;

                    Vector3 center = (skelGlobal * _previewHeroSkeleton.GetBoneGlobalPose(bIdx)).Origin;

                    // Test live penetration against enabled body capsules
                    bool penetrating = false;
                    foreach (var cap in _bodyCollisionCapsules)
                    {
                        if (cap == null || !cap.Enabled || cap.Shape != ColliderShapeKind.Capsule) continue;
                        int cbIdx = _previewHeroSkeleton.FindBone(cap.BoneName);
                        if (cbIdx < 0) continue;
                        Transform3D cbWorld = skelGlobal * _previewHeroSkeleton.GetBoneGlobalPose(cbIdx);
                        Vector3 cp0 = cbWorld * cap.EffectivePoint0;
                        Vector3 cp1 = cbWorld * cap.EffectivePoint1;
                        Vector3 ab = cp1 - cp0;
                        float abLenSq = ab.LengthSquared();
                        float u = abLenSq > 1e-8f ? Mathf.Clamp((center - cp0).Dot(ab) / abLenSq, 0f, 1f) : 0f;
                        Vector3 closest = cp0 + ab * u;
                        float capR = Mathf.Lerp(cap.EffectiveRadius0, cap.EffectiveRadius1, u);
                        if (center.DistanceTo(closest) < capR + radiusM * 0.85f)
                        {
                            penetrating = true;
                            break;
                        }
                    }

                    bool isSelJoint = (k == _selectedChainJointIndex);
                    Color scol = penetrating
                        ? new Color(1.0f, 0.24f, 0.24f, 0.96f)
                        : (isSelJoint
                            ? new Color(1.0f, 0.86f, 0.22f, 0.96f)
                            : new Color(1.0f, 0.56f, 0.26f, 0.65f));

                    if (!hasSurface)
                    {
                        im.SurfaceBegin(Mesh.PrimitiveType.Lines);
                        hasSurface = true;
                    }

                    void EmitSphereRing(Vector3 uAxis, Vector3 vAxis)
                    {
                        for (int i = 0; i < RingSegs; i++)
                        {
                            float a0 = (i / (float)RingSegs) * Mathf.Tau;
                            float a1 = ((i + 1) / (float)RingSegs) * Mathf.Tau;
                            Vector3 pA = center + (uAxis * Mathf.Cos(a0) + vAxis * Mathf.Sin(a0)) * radiusM;
                            Vector3 pB = center + (uAxis * Mathf.Cos(a1) + vAxis * Mathf.Sin(a1)) * radiusM;
                            im.SurfaceSetColor(scol); im.SurfaceAddVertex(pA);
                            im.SurfaceSetColor(scol); im.SurfaceAddVertex(pB);
                        }
                    }

                    EmitSphereRing(Vector3.Right, Vector3.Up);
                    EmitSphereRing(Vector3.Right, Vector3.Forward);
                    EmitSphereRing(Vector3.Up, Vector3.Forward);
                }
            }

            if (hasSurface)
            {
                im.SurfaceEnd();
                _collidersDebugMesh.Mesh = im;
                _collidersDebugMesh.Layers = 1u;
                _collidersDebugMesh.MaterialOverride = _collidersWireMat;
                _collidersDebugMesh.Visible = _showColliders;
            }
            else
            {
                _collidersDebugMesh.Mesh = null;
            }
        }

        private bool TryHandleViewportClothSphereLeftClick(InputEvent @event)
        {
            if (!_showColliders || !_showClothSpheres || _selectedChain == null || _previewCamera == null || _previewHeroSkeleton == null)
                return false;
            if (@event is not InputEventMouseButton mb || mb.ButtonIndex != MouseButton.Left)
                return false;

            if (mb.Pressed)
            {
                _clothSphereClickStartPos = mb.Position;
                return false;
            }
            if (mb.Position.DistanceTo(_clothSphereClickStartPos) > 5.0f)
                return false;

            var chainBones = GetActiveChainBoneNames(_selectedChain);
            if (chainBones.Count == 0) return false;

            Transform3D skelGlobal = _previewHeroSkeleton.IsInsideTree() ? _previewHeroSkeleton.GlobalTransform : Transform3D.Identity;
            int bestIdx = -1;
            float bestDistPx = 22.0f;

            for (int k = 0; k < chainBones.Count; k++)
            {
                string srcName = chainBones[k];
                string appName = (_selectedChain.AppendedHeroBoneNames != null && k < _selectedChain.AppendedHeroBoneNames.Count)
                    ? _selectedChain.AppendedHeroBoneNames[k]
                    : srcName;
                int bIdx = _previewHeroSkeleton.FindBone(appName);
                if (bIdx < 0) bIdx = _previewHeroSkeleton.FindBone(srcName);
                if (bIdx < 0) continue;

                Vector3 worldPos = (skelGlobal * _previewHeroSkeleton.GetBoneGlobalPose(bIdx)).Origin;
                if (_previewCamera.IsPositionBehind(worldPos)) continue;
                Vector2 screenPos = _previewCamera.UnprojectPosition(worldPos);
                float d = screenPos.DistanceTo(mb.Position);
                if (d < bestDistPx)
                {
                    bestDistPx = d;
                    bestIdx = k;
                }
            }

            if (bestIdx >= 0)
            {
                _selectedChainJointIndex = bestIdx;
                RefreshChainJointListUI();
                UpdateSelectedJointEditorUI();
                RedrawColliderWireframe();
                SetBottomStatus($"Selected cloth joint '{chainBones[bestIdx]}' in 3D (edit Bone Collision Radius / Goal Strength in Per-Joint inspector).", StatusTone.Info);
                return true;
            }
            return false;
        }

        private bool TryHandleViewportBoneRightClick(InputEvent @event)
        {
            if (!_showBones || _previewCamera == null || _previewHeroSkeleton == null) return false;
            if (@event is not InputEventMouseButton mb || mb.ButtonIndex != MouseButton.Right) return false;

            if (mb.Pressed)
            {
                _rightClickStartPos = mb.Position;
                return false;
            }

            // Only treat as bone click if mouse barely moved (not a pan drag)
            if (mb.Position.DistanceTo(_rightClickStartPos) > 5.0f) return false;

            int bestBone = PickNearestViewportBone(mb.Position, 14.0f);
            if (bestBone >= 0)
            {
                string bName = _previewHeroSkeleton.GetBoneName(bestBone);
                ToggleBoneDisabled(bName);
                UpdateSelectedBoneBadge();
                SetBottomStatus($"Toggled disabled state for bone '{bName}' (right-click).", StatusTone.Info);
                AppendConsoleMessage($"Viewport right-click toggled bone '{bName}' -> disabled={_disabledSourceBones.Contains(bName)}");
                return true;
            }
            return false;
        }

        private Dictionary<string, Color> BuildAppendedBoneColorMap()
        {
            var appendedByKind = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
            foreach (var ch in _boneChains)
            {
                if (ch == null) continue;
                bool isAcc = ch.Category == "Accessory" || !string.IsNullOrEmpty(ch.SlotId);
                Color c = isAcc
                    ? new Color(0.95f, 0.35f, 0.90f, 0.95f) // Magenta: Accessory chain
                    : new Color(1.0f, 0.82f, 0.18f, 0.95f); // Gold: Clothing / Jiggle chain
                foreach (string bn in ch.AppendedHeroBoneNames)
                    appendedByKind[bn] = c;
                if (!string.IsNullOrEmpty(ch.RootSourceBone) && !appendedByKind.ContainsKey(ch.RootSourceBone))
                    appendedByKind[ch.RootSourceBone] = c;
            }
            return appendedByKind;
        }

        private HashSet<string> BuildSubdividedClothBoneSet()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (_previewHeroSkeleton != null && GodotObject.IsInstanceValid(_previewHeroSkeleton) &&
                _previewHeroSkeleton.HasMeta(ClothMeshSubdivider.SubdividedBoneNamesMetaKey))
            {
                var arr = _previewHeroSkeleton.GetMeta(ClothMeshSubdivider.SubdividedBoneNamesMetaKey).AsStringArray();
                if (arr != null)
                {
                    foreach (string s in arr)
                        if (!string.IsNullOrEmpty(s)) set.Add(s);
                }
            }
            return set;
        }

        private (Color Color, float Scale, bool Visible) ClassifyBoneOverlay(
            string bName, int boneIdx, int origCount, Dictionary<string, Color> appendedByKind, HashSet<string> subdividedClothBones = null)
        {
            string lower = (bName ?? "").ToLowerInvariant();
            string activeManualBone = IsManualPoseGizmoActive() ? GetSelectedManualPoseBoneName() : "";
            bool isManualSelected = !string.IsNullOrEmpty(activeManualBone) &&
                                    bName.Equals(activeManualBone, StringComparison.OrdinalIgnoreCase);
            bool isSelected = isManualSelected || (!string.IsNullOrEmpty(_selectedViewportBoneName) &&
                              bName.Equals(_selectedViewportBoneName, StringComparison.OrdinalIgnoreCase));
            bool hasManualOffset = _manualBonePoseOffsets.TryGetValue(bName, out var mOff) && mOff != null && !mOff.IsIdentity;

            if (isManualSelected)
                return (new Color(0.25f, 0.98f, 1.0f, 1.0f), 2.05f, true);
            if (hasManualOffset)
                return (new Color(1.0f, 0.72f, 0.18f, 1.0f), isSelected ? 1.95f : 1.48f, true);

            // When Accessory "Pick in 3D" is active, bypass Modded-Only / category filters and reveal
            // ALL vanilla hero bones (weighted bones bright cyan, unweighted sockets/helpers muted slate,
            // current anchor gold) so the user can visually locate and click any bone on the hero.
            if (_isAccPickIn3DActive)
            {
                if (boneIdx >= origCount || lower.StartsWith("$cloth", StringComparison.Ordinal))
                    return (Colors.Transparent, 1f, false);
                bool isAnchor = !string.IsNullOrEmpty(_selectedAccBoneName) &&
                                bName.Equals(_selectedAccBoneName, StringComparison.OrdinalIgnoreCase);
                if (isAnchor)
                    return (new Color(1.0f, 0.88f, 0.28f, 1.0f), 1.95f, true);
                bool isWeightedHeroBone = _heroBoneTotalWeight.TryGetValue(bName, out float hw) && hw > 0.05f;
                if (isWeightedHeroBone)
                    return (new Color(0.28f, 0.90f, 1.0f, 0.96f), 1.05f, true);
                return (new Color(0.68f, 0.74f, 0.86f, 0.62f), 0.76f, true);
            }

            if (_disabledSourceBones.Contains(bName))
                return (new Color(0.95f, 0.25f, 0.25f, 0.98f), isSelected ? 1.85f : 1.35f, _chkBoneFilterDisabled?.ButtonPressed ?? true);

            bool isSubdivided = (subdividedClothBones != null && subdividedClothBones.Contains(bName)) ||
                                (boneIdx >= origCount && ClothMeshSubdivider.IsSubdividedClothBoneName(bName));
            if (isSubdivided)
            {
                if (_boneSourceFilterMode == 1) return (Colors.Transparent, 1f, false);
                bool showSub = (_chkBoneFilterSubdivided?.ButtonPressed ?? true) || isSelected;
                return (isSelected ? Colors.White : new Color(0.22f, 0.95f, 0.52f, 0.94f), isSelected ? 1.65f : 0.90f, showSub);
            }

            bool isAppended = boneIdx >= origCount || appendedByKind.ContainsKey(bName);
            bool isUsedByCustom = isAppended || _activeCustomWeightedBoneNames.Contains(bName);

            // Strict separation between Modded Model bones and Vanilla Hero bones:
            // Mode 0 = Modded Only (default), Mode 1 = Vanilla Hero Only, Mode 2 = Both (Vanilla dimmed)
            if (_boneSourceFilterMode == 1)
            {
                if (boneIdx >= origCount) return (Colors.Transparent, 1f, false);
                return (isSelected ? Colors.White : new Color(0.50f, 0.72f, 0.85f, 0.75f), isSelected ? 1.65f : 0.95f, true);
            }
            if (!isUsedByCustom)
            {
                bool showVanilla = _boneSourceFilterMode == 2 || (_chkBoneFilterVanilla?.ButtonPressed ?? false);
                return (isSelected ? Colors.White : new Color(0.55f, 0.68f, 0.72f, 0.28f), isSelected ? 1.50f : 0.70f, showVanilla || isSelected);
            }

            if (appendedByKind.TryGetValue(bName, out Color chCol))
            {
                bool isAccessory = chCol.R > 0.9f && chCol.B > 0.8f;
                bool vis = isAccessory ? (_chkBoneFilterAccessory?.ButtonPressed ?? true) : (_chkBoneFilterPhysics?.ButtonPressed ?? true);
                return (isSelected ? Colors.White : chCol, isSelected ? 1.85f : 1.30f, vis || isSelected);
            }

            if (boneIdx >= origCount)
                return (isSelected ? Colors.White : new Color(1.0f, 0.82f, 0.18f, 0.98f), isSelected ? 1.85f : 1.25f, (_chkBoneFilterPhysics?.ButtonPressed ?? true) || isSelected);

            if (lower.Contains("finger_") || lower.Contains("thumb") || lower.Contains("index") || lower.Contains("middle") || lower.Contains("ring") || lower.Contains("pinky"))
                return (isSelected ? Colors.White : new Color(1.0f, 0.80f, 0.25f, 0.96f), isSelected ? 1.85f : 0.80f, (_chkBoneFilterFingers?.ButtonPressed ?? true) || isSelected);

            return (isSelected ? Colors.White : new Color(0.25f, 0.88f, 0.98f, 0.96f), isSelected ? 1.85f : 1.08f, (_chkBoneFilterCore?.ButtonPressed ?? true) || isSelected);
        }

        private void RedrawBoneWireframeColorCoded()
        {
            if (_previewHeroSkeleton == null || _bonesDebugMesh == null) return;

            // Never draw the bound Deadlock hero skeleton wireframe on top of Reference Bone Edit mode!
            if (IsPinEditActive())
            {
                _bonesDebugMesh.Visible = false;
                if (_bonesJointPointsMesh != null && GodotObject.IsInstanceValid(_bonesJointPointsMesh))
                    _bonesJointPointsMesh.Visible = false;
                return;
            }
            _bonesDebugMesh.Visible = _showBones;

            var boneStickShader = _bonesOnTop ? GetBoneStickShader() : null;
            bool useRibbons = boneStickShader != null;
            Vector3 camLocal = (_previewCamera != null && _previewHeroSkeleton.IsInsideTree())
                ? _previewHeroSkeleton.GlobalTransform.AffineInverse() * _previewCamera.GlobalPosition
                : new Vector3(0f, 1.2f, 3.0f);

            var im = new ImmediateMesh();
            im.SurfaceBegin(useRibbons ? Mesh.PrimitiveType.Triangles : Mesh.PrimitiveType.Lines);

            int origCount = _previewHeroSkeleton.HasMeta("OriginalHeroBoneCount")
                ? _previewHeroSkeleton.GetMeta("OriginalHeroBoneCount").AsInt32()
                : _previewHeroSkeleton.GetBoneCount();

            var appendedByKind = BuildAppendedBoneColorMap();
            var subdividedClothBones = BuildSubdividedClothBoneSet();
            var manualVertDeltas = ComputeActiveManualPoseVertDeltasOrNull();

            int bCount = _previewHeroSkeleton.GetBoneCount();
            for (int b = 1; b < bCount; b++)
            {
                int p = _previewHeroSkeleton.GetBoneParent(b);
                if (p < 0) continue;

                string bName = _previewHeroSkeleton.GetBoneName(b);
                var (col, _, vis) = ClassifyBoneOverlay(bName, b, origCount, appendedByKind, subdividedClothBones);
                if (!vis) continue;

                Vector3 p0 = GetDisplayedBoneOriginInSkelSpace(b, manualVertDeltas);
                Vector3 p1 = GetDisplayedBoneOriginInSkelSpace(p, manualVertDeltas);
                if (useRibbons)
                {
                    AddOutlinedBoneQuad(im, p0, p1, camLocal, 0.0036f, col);
                }
                else
                {
                    im.SurfaceSetColor(col);
                    im.SurfaceAddVertex(p0);
                    im.SurfaceAddVertex(p1);
                }
            }

            im.SurfaceEnd();
            if (useRibbons)
            {
                if (_bonesDebugMesh.MaterialOverride is not ShaderMaterial smStick || smStick.Shader != boneStickShader)
                {
                    _bonesDebugMesh.MaterialOverride = new ShaderMaterial
                    {
                        Shader = boneStickShader,
                        RenderPriority = 95
                    };
                }
            }
            else if (_bonesDebugMesh.MaterialOverride is StandardMaterial3D existingMat)
            {
                existingMat.NoDepthTest = _bonesOnTop;
                existingMat.RenderPriority = _bonesOnTop ? 95 : 10;
            }
            else
            {
                _bonesDebugMesh.MaterialOverride = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    VertexColorUseAsAlbedo = true,
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                    NoDepthTest = _bonesOnTop,
                    RenderPriority = _bonesOnTop ? 95 : 10
                };
            }
            _bonesDebugMesh.Mesh = im;

            // Render crisp billboarded hollow-circle rings at every visible bone origin
            if (_bonesJointPointsMesh == null || !GodotObject.IsInstanceValid(_bonesJointPointsMesh))
            {
                Material ringMat;
                var ringShader = GetJointRingShader();
                if (ringShader != null)
                {
                    var sm = new ShaderMaterial { Shader = ringShader, RenderPriority = 96 };
                    sm.SetShaderParameter("ring_color", Colors.White);
                    sm.SetShaderParameter("is_selected", 0.0f);
                    ringMat = sm;
                }
                else
                {
                    ringMat = new StandardMaterial3D
                    {
                        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                        VertexColorUseAsAlbedo = true,
                        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                        NoDepthTest = _bonesOnTop,
                        RenderPriority = _bonesOnTop ? 96 : 11
                    };
                }
                var quad = new QuadMesh
                {
                    Size = new Vector2(0.038f, 0.038f),
                    Material = ringMat
                };
                _bonesJointPointsMesh = new MultiMeshInstance3D
                {
                    Name = "BoneJointPointsOverlay",
                    Layers = 1u,
                    Multimesh = new MultiMesh
                    {
                        TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                        UseColors = true,
                        Mesh = quad
                    }
                };
                _previewHeroSkeleton.AddChild(_bonesJointPointsMesh);
            }
            else if (_bonesJointPointsMesh.Multimesh?.Mesh is SphereMesh sm && sm.Material is StandardMaterial3D smMat)
            {
                smMat.NoDepthTest = _bonesOnTop;
                smMat.RenderPriority = _bonesOnTop ? 96 : 11;
            }

            if (_bonesJointPointsMesh?.Multimesh != null)
            {
                var mm = _bonesJointPointsMesh.Multimesh;
                int visCount = 0;
                for (int b = 0; b < bCount; b++)
                {
                    string bName = _previewHeroSkeleton.GetBoneName(b);
                    var (col, scale, vis) = ClassifyBoneOverlay(bName, b, origCount, appendedByKind, subdividedClothBones);
                    if (!vis) continue;
                    visCount++;
                }
                mm.InstanceCount = Math.Max(visCount, 1);
                mm.VisibleInstanceCount = visCount;
                int writeIdx = 0;
                for (int b = 0; b < bCount; b++)
                {
                    string bName = _previewHeroSkeleton.GetBoneName(b);
                    var (col, scale, vis) = ClassifyBoneOverlay(bName, b, origCount, appendedByKind, subdividedClothBones);
                    if (!vis) continue;
                    Vector3 origin = GetDisplayedBoneOriginInSkelSpace(b, manualVertDeltas);
                    Transform3D xf = new Transform3D(Basis.Identity.Scaled(new Vector3(scale, scale, scale)), origin);
                    mm.SetInstanceTransform(writeIdx, xf);
                    mm.SetInstanceColor(writeIdx, col);
                    writeIdx++;
                }
                _bonesJointPointsMesh.Visible = _showBones;
            }
            RedrawManualPoseIndicator();
        }

        private void CleanupPreviewResources()
        {
            CleanupBreakablePreviewNodes();
            _liveRigDebounceTimer?.Stop();
            _paintSurfaces.Clear();
            _baselineSkinOverrides.Clear();
            _deformSurfaceCaches.Clear();
            _selectedViewportBoneName = "";
            UpdateSelectedBoneBadge();

            if (_previewRiggedContainer != null && GodotObject.IsInstanceValid(_previewRiggedContainer))
            {
                _previewRiggedContainer.QueueFree();
                _previewRiggedContainer = null;
            }
            if (_bonesJointPointsMesh != null && GodotObject.IsInstanceValid(_bonesJointPointsMesh))
            {
                _bonesJointPointsMesh.QueueFree();
                _bonesJointPointsMesh = null;
            }
            if (_collidersDebugMesh != null && GodotObject.IsInstanceValid(_collidersDebugMesh))
            {
                _collidersDebugMesh.Mesh = null;
            }
            if (_previewModelInstance != null && GodotObject.IsInstanceValid(_previewModelInstance))
            {
                _previewModelInstance.QueueFree();
                _previewModelInstance = null;
            }
            if (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
            {
                _previewHeroClone.QueueFree();
                _previewHeroClone = null;
            }
            CleanupDonorVanillaHeroCache();
            _previewHeroSkeleton = null;
            _previewConstraintDriver = null;
            _previewAnimPlayer = null;
            _ghostMaterial = null;
            _cachedSourceSkeleton = null;

            GC.Collect();
        }
    }
}

