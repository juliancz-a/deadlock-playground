using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Gizmo3DPlugin;
using DeadlockPlayground.Importer;
using DeadlockPlayground.Animation;
using DeadlockPlayground.Tools;
using DeadlockPlayground.Theming;

namespace DeadlockPlayground.UI
{
    public partial class CustomModelImporterModalUI
    {
        #region Alignment, Scaling & Math (Exact World Vertex Bounding Box)

        /// <summary>
        /// Computes exact World-Space Vertex Bounding Box for hero and model using pristine unscaled bounds,
        /// scales to match height, centers X and Z, and plants feet on the exact floor plane (Y = 0).
        /// </summary>
        private void ComputeAccLocalBoundsCenter()
        {
            _accLocalBoundsCenter = Vector3.Zero;
            if (_liveImportedScene == null) return;
            var (minV, maxV, ok) = CustomModelAutoRigger.ComputePristineModelBounds(
                _liveImportedScene, GetActiveImportedSubmeshFilter());
            if (ok)
            {
                _accLocalBoundsCenter = (minV + maxV) * 0.5f;
            }
        }

        private HashSet<string> GetActiveImportedSubmeshFilter()
        {
            if (_importedSubmeshCheckboxes.Count == 0) return null;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var chk in _importedSubmeshCheckboxes)
            {
                if (!GodotObject.IsInstanceValid(chk) || !chk.ButtonPressed) continue;
                string name = chk.HasMeta("SubmeshName") ? chk.GetMeta("SubmeshName").AsString() : chk.Text;
                if (!string.IsNullOrEmpty(name)) set.Add(name);
            }
            return set;
        }

        private List<MeshInstance3D> FilterActiveImportedMeshes(IEnumerable<MeshInstance3D> meshes)
        {
            var filter = GetActiveImportedSubmeshFilter();
            if (filter == null) return meshes.ToList();
            return meshes.Where(m => filter.Contains(m.Name.ToString())).ToList();
        }

        private void SyncPreviewModelMeshVisibility()
        {
            if (_previewModelInstance == null || !GodotObject.IsInstanceValid(_previewModelInstance)) return;
            var filter = GetActiveImportedSubmeshFilter();
            foreach (var mi in CustomModelAutoRigger.CollectMeshes(_previewModelInstance))
            {
                mi.Visible = filter == null || filter.Contains(mi.Name.ToString());
            }
        }

        private void OnImportedSubmeshesChanged()
        {
            SyncPreviewModelMeshVisibility();
            ComputeAccLocalBoundsCenter();

            var filter = GetActiveImportedSubmeshFilter();
            bool hasAnyActive = filter == null || filter.Count > 0;
            bool hasExistingPins = _referenceRig != null && _referenceRig.Joints.Count >= CustomLandmarkWeightSolver.PinNames.Length;
            if (hasAnyActive && _liveImportedScene != null && GodotObject.IsInstanceValid(_liveImportedScene))
            {
                // NEVER wipe existing or user-edited reference bones when toggling accessory/imported submeshes!
                if (!hasExistingPins && !_userMovedLandmarkPins)
                {
                    EnsureLandmarkPins(force: false);
                }
                UpdateActivePinBadge();
                RefreshPinVisuals();
            }

            if (hasAnyActive && _workflowIntent == ImportWorkflowIntent.FullCharacter && !_userModifiedTransform)
            {
                AutoFitToHero();
                return;
            }

            // Only auto-calibrate pose sliders for legacy KNN unrigged flow when no pins have been set yet
            var method = GetCurrentRiggingMethod();
            if (hasAnyActive && GetValidSourceSkeleton() == null &&
                !hasExistingPins && !_userMovedLandmarkPins &&
                method == CustomModelAutoRigger.RiggingMethod.KnnSurfaceProjection)
            {
                AutoCalibratePoseFromMesh(triggerRigUpdate: false);
            }

            TriggerRealtimeRigUpdate();
        }

        private string GetSelectedAccBoneName()
        {
            if (!string.IsNullOrWhiteSpace(_selectedAccBoneName))
            {
                return _selectedAccBoneName;
            }
            if (_optRigidBone != null && _optRigidBone.Selected >= 0)
            {
                return _optRigidBone.GetItemText(_optRigidBone.Selected).Replace("★ ", "");
            }
            return "head";
        }

        private void SelectRigidBoneByName(string boneName)
        {
            if (string.IsNullOrEmpty(boneName)) return;
            _selectedAccBoneName = boneName;
            if (_optRigidBone == null) return;
            for (int i = 0; i < _optRigidBone.ItemCount; i++)
            {
                if (_optRigidBone.GetItemText(i).Replace("★ ", "").Equals(boneName, StringComparison.OrdinalIgnoreCase))
                {
                    _optRigidBone.Select(i);
                    return;
                }
            }
        }

        private void SyncAccBoneSelectionFromRigidBone()
        {
            if (_optRigidBone == null || _optRigidBone.Selected < 0) return;
            string boneName = _optRigidBone.GetItemText(_optRigidBone.Selected).Replace("★ ", "");
            _selectedAccBoneName = boneName;
            UpdateAccBonePickerButtonUI();
        }

        private void PopulateAccQuickBonePicker()
        {
            if (_previewHeroSkeleton == null) return;
            if (string.IsNullOrWhiteSpace(_selectedAccBoneName) || _previewHeroSkeleton.FindBone(_selectedAccBoneName) < 0)
            {
                _selectedAccBoneName = _optRigidBone?.Selected >= 0
                    ? _optRigidBone.GetItemText(_optRigidBone.Selected).Replace("★ ", "")
                    : "head";
            }
            UpdateAccBonePickerButtonUI();
        }

        private void OnAccQuickBoneSelected(long index)
        {
            if (_isSyncingAccUi || _optAccQuickBone == null) return;
            string boneName = _optAccQuickBone.GetItemMetadata((int)index).AsString();
            if (string.IsNullOrEmpty(boneName)) return;
            SelectRigidBoneByName(boneName);
            ApplyPreviewHeroDeformation();
            TriggerRealtimeRigUpdate();
        }

        private void PopulateAccDeformTargetList()
        {
            if (_optDeformTarget == null) return;
            string prevMeta = _optDeformTarget.Selected >= 0 ? _optDeformTarget.GetItemMetadata(_optDeformTarget.Selected).AsString() : "";
            _optDeformTarget.Clear();

            void AddOpt(string label, string filterKey)
            {
                int idx = _optDeformTarget.ItemCount;
                _optDeformTarget.AddItem(label, idx);
                _optDeformTarget.SetItemMetadata(idx, filterKey);
            }

            AddOpt("Hair / Top of Head (Auto)", "hair");
            AddOpt("Entire Head / Face Region", "head");
            AddOpt("All Original Meshes Within Radius", "all");

            foreach (var chk in _heroKeepCheckboxes)
            {
                if (!GodotObject.IsInstanceValid(chk) || !chk.HasMeta("SubmeshName")) continue;
                string key = chk.GetMeta("SubmeshName").AsString();
                if (!string.IsNullOrWhiteSpace(key))
                {
                    AddOpt($"Surface: {chk.Text}", key);
                }
            }

            if (!string.IsNullOrEmpty(prevMeta))
            {
                for (int i = 0; i < _optDeformTarget.ItemCount; i++)
                {
                    if (string.Equals(_optDeformTarget.GetItemMetadata(i).AsString(), prevMeta, StringComparison.OrdinalIgnoreCase))
                    {
                        _optDeformTarget.Select(i);
                        return;
                    }
                }
            }

            if (_optDeformTarget.ItemCount > 0)
            {
                string smartDefault = HasHeroDeformSurfaceMatch("hair")
                    ? "hair"
                    : (HasHeroDeformSurfaceMatch("head") ? "head" : "all");
                for (int i = 0; i < _optDeformTarget.ItemCount; i++)
                {
                    if (string.Equals(_optDeformTarget.GetItemMetadata(i).AsString(), smartDefault, StringComparison.OrdinalIgnoreCase))
                    {
                        _optDeformTarget.Select(i);
                        return;
                    }
                }
                _optDeformTarget.Select(0);
            }
        }

        private bool HasHeroDeformSurfaceMatch(string filter)
        {
            if (_previewHeroClone == null || !GodotObject.IsInstanceValid(_previewHeroClone)) return false;
            var stack = new Stack<Node>();
            stack.Push(_previewHeroClone);
            while (stack.Count > 0)
            {
                var n = stack.Pop();
                if (n is MeshInstance3D mi && mi.Mesh != null)
                {
                    if (_previewGhostMeshes.Count > 0 && !_previewGhostMeshes.Contains(mi)) continue;
                    int sc = mi.Mesh.GetSurfaceCount();
                    for (int s = 0; s < sc; s++)
                    {
                        if (CustomModelAutoRigger.DoesHeroSurfaceMatchDeformFilter(mi, s, filter)) return true;
                    }
                }
                foreach (Node ch in n.GetChildren()) stack.Push(ch);
            }
            return false;
        }

        private void ApplyPreviewHeroDeformation()
        {
            if (_previewHeroClone == null || !GodotObject.IsInstanceValid(_previewHeroClone)) return;
            var opts = GatherRiggingOptions();
            CustomModelAutoRigger.RecomputeHeroDeformations(_previewHeroClone, opts);
            ApplyGhostMaterialToClone(_previewHeroClone);
            if (_deformSurfaceCaches.Count > 0)
            {
                RefreshHeroDeformSurfaceCacheVertices();
            }
        }

        private void SetAccessoryIntent(CustomModelAutoRigger.AccessoryIntent intent, bool triggerUpdate = true)
        {
            if (intent != CustomModelAutoRigger.AccessoryIntent.AddAccessory &&
                intent != CustomModelAutoRigger.AccessoryIntent.ReplacePart)
            {
                intent = CustomModelAutoRigger.AccessoryIntent.AddAccessory;
            }
            _accessoryIntent = intent;
            bool isReplace = intent == CustomModelAutoRigger.AccessoryIntent.ReplacePart;

            if (_btnAccIntentAdd != null) _btnAccIntentAdd.SetPressedNoSignal(!isReplace);
            if (_btnAccIntentReplace != null) _btnAccIntentReplace.SetPressedNoSignal(isReplace);
            if (_boxAccReplacePanel != null) _boxAccReplacePanel.Visible = isReplace;

            _isSyncingAccUi = true;
            try
            {
                if (!isReplace)
                {
                    foreach (var chk in _heroKeepCheckboxes)
                    {
                        if (GodotObject.IsInstanceValid(chk))
                        {
                            chk.SetPressedNoSignal(true);
                            if (triggerUpdate && chk.HasMeta("SubmeshName"))
                                _userRestoredHeroTargets.Add(chk.GetMeta("SubmeshName").AsString());
                        }
                    }
                    foreach (var repChk in _accReplaceCheckboxes)
                    {
                        if (GodotObject.IsInstanceValid(repChk)) repChk.SetPressedNoSignal(false);
                    }
                }
                else
                {
                    var repSet = new HashSet<string>(
                        _accReplaceCheckboxes.Where(c => GodotObject.IsInstanceValid(c) && c.ButtonPressed && c.HasMeta("SubmeshName"))
                                             .Select(c => c.GetMeta("SubmeshName").AsString()),
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var keepChk in _heroKeepCheckboxes)
                    {
                        if (GodotObject.IsInstanceValid(keepChk) && keepChk.HasMeta("SubmeshName"))
                        {
                            string sName = keepChk.GetMeta("SubmeshName").AsString();
                            keepChk.SetPressedNoSignal(!repSet.Contains(sName));
                        }
                    }
                }
            }
            finally
            {
                _isSyncingAccUi = false;
            }

            UpdatePreviewHeroKeepAndGhostMaterials();
            if (triggerUpdate) TriggerRealtimeRigUpdate();
        }

        private void PopulateAccessoryReplaceList()
        {
            if (_boxAccReplaceList == null) return;
            foreach (var c in _accReplaceCheckboxes) c.QueueFree();
            _accReplaceCheckboxes.Clear();
            foreach (Node child in _boxAccReplaceList.GetChildren()) child.QueueFree();

            foreach (var keepChk in _heroKeepCheckboxes)
            {
                if (!GodotObject.IsInstanceValid(keepChk) || !keepChk.HasMeta("SubmeshName")) continue;
                string key = keepChk.GetMeta("SubmeshName").AsString();
                var summary = TryGetHeroPartSummary(key);
                string boneHint = (summary != null && !string.IsNullOrEmpty(summary.DominantBoneName))
                    ? $"  [bone: {summary.DominantBoneName}]"
                    : "";
                var repChk = new CheckBox
                {
                    Text = keepChk.Text + boneHint,
                    ButtonPressed = !keepChk.ButtonPressed,
                    AutowrapMode = TextServer.AutowrapMode.WordSmart,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    TooltipText = (summary != null && !string.IsNullOrEmpty(summary.DominantBoneName))
                        ? $"Checking this hides '{keepChk.Text}' and automatically anchors your accessory to its real driving bone '{summary.DominantBoneName}'."
                        : $"Checking this hides '{keepChk.Text}' on the hero."
                };
                repChk.SetMeta("SubmeshName", key);
                repChk.Toggled += (replacePressed) =>
                {
                    if (_isSyncingAccUi) return;
                    _isSyncingAccUi = true;
                    try
                    {
                        if (GodotObject.IsInstanceValid(keepChk))
                        {
                            keepChk.SetPressedNoSignal(!replacePressed);
                        }
                    }
                    finally { _isSyncingAccUi = false; }
                    UpdatePreviewHeroKeepAndGhostMaterials();

                    // Phase 1: Auto-detect and bind the true dominant bone of the replaced hero part!
                    if (replacePressed && summary != null && !string.IsNullOrEmpty(summary.DominantBoneName) &&
                        _previewHeroSkeleton != null && _previewHeroSkeleton.FindBone(summary.DominantBoneName) >= 0)
                    {
                        SelectAccAnchorBone(summary.DominantBoneName, autoDetectedFromPart: keepChk.Text, triggerUpdate: true);
                        SetBottomStatus($"Replacing '{keepChk.Text}' → auto-anchored to '{summary.DominantBoneName}'. Click Auto-Fit to match its position & size.", StatusTone.Success);
                    }
                    else
                    {
                        RedrawAccAnchorVisualGuide();
                    }
                };
                _accReplaceCheckboxes.Add(repChk);
                _boxAccReplaceList.AddChild(repChk);
            }

            // When a complete custom character replacement is active, _heroKeepCheckboxes only lists the custom
            // replacement's own submeshes. Also expose the hero's vanilla BodyGroup / ability meshes (e.g. Rem's
            // ult 'balloon' [bone: balloon_top], Venator's 'stake_only') so users can still replace ability-toggled
            // BodyGroup props on top of a custom hero model without them staying permanently visible in-game!
            if (_hasActiveCompleteReplacement && _liveHeroNode != null && GodotObject.IsInstanceValid(_liveHeroNode))
            {
                var existingKeys = new HashSet<string>(
                    _accReplaceCheckboxes
                        .Where(c => GodotObject.IsInstanceValid(c) && c.HasMeta("SubmeshName"))
                        .Select(c => c.GetMeta("SubmeshName").AsString()),
                    StringComparer.OrdinalIgnoreCase);

                var vanillaHeroMeshes = CustomModelAutoRigger.CollectOriginalHeroMeshes(_liveHeroNode);
                var vanillaEntries = new List<(string RawName, string DisplayName, HeroPartSkinSummary Summary)>();
                foreach (var vMi in vanillaHeroMeshes)
                {
                    if (vMi?.Mesh == null) continue;
                    string rawName = vMi.Name.ToString();
                    if (string.IsNullOrWhiteSpace(rawName) || existingKeys.Contains(rawName)) continue;
                    existingKeys.Add(rawName);
                    string display = rawName.TrimStart('_');
                    var summary = TryGetHeroPartSummary(rawName);
                    vanillaEntries.Add((rawName, display, summary));
                }

                if (vanillaEntries.Count > 0)
                {
                    var hdr = new Label
                    {
                        Text = "Hero BodyGroup / Ability Slots (ult props, weapons):",
                        AutowrapMode = TextServer.AutowrapMode.WordSmart,
                        SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
                    };
                    hdr.AddThemeColorOverride("font_color", new Color(0.68f, 0.78f, 0.92f));
                    hdr.AddThemeFontSizeOverride("font_size", 11);
                    _boxAccReplaceList.AddChild(hdr);

                    foreach (var (rawName, displayName, summary) in vanillaEntries)
                    {
                        string boneHint = (summary != null && !string.IsNullOrEmpty(summary.DominantBoneName))
                            ? $"  [bone: {summary.DominantBoneName}]"
                            : "";
                        var repChk = new CheckBox
                        {
                            Text = displayName + boneHint,
                            ButtonPressed = false,
                            AutowrapMode = TextServer.AutowrapMode.WordSmart,
                            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                            TooltipText = (summary != null && !string.IsNullOrEmpty(summary.DominantBoneName))
                                ? $"Binds this accessory to vanilla BodyGroup slot '{rawName}' so Deadlock toggles its visibility in-game (e.g. ult/ability props) and auto-anchors to '{summary.DominantBoneName}'."
                                : $"Binds this accessory to vanilla BodyGroup slot '{rawName}' so Deadlock toggles its visibility in-game."
                        };
                        repChk.SetMeta("SubmeshName", rawName);
                        repChk.SetMeta("IsVanillaBodyGroupSlot", true);
                        repChk.Toggled += (replacePressed) =>
                        {
                            if (_isSyncingAccUi) return;
                            UpdatePreviewHeroKeepAndGhostMaterials();

                            if (replacePressed && summary != null && !string.IsNullOrEmpty(summary.DominantBoneName) &&
                                _previewHeroSkeleton != null && _previewHeroSkeleton.FindBone(summary.DominantBoneName) >= 0)
                            {
                                SelectAccAnchorBone(summary.DominantBoneName, autoDetectedFromPart: displayName, triggerUpdate: true);
                                SetBottomStatus($"Replacing BodyGroup '{displayName}' → auto-anchored to '{summary.DominantBoneName}'. Click Auto-Fit to match its position & size.", StatusTone.Success);
                            }
                            else
                            {
                                RedrawAccAnchorVisualGuide();
                            }
                        };
                        _accReplaceCheckboxes.Add(repChk);
                        _boxAccReplaceList.AddChild(repChk);
                    }
                }
            }
        }

        private void SnapAccessoryToSelectedBone() => SnapAccessoryToSelectedBone(preserveCurrentScale: false);

        private void SnapAccessoryToSelectedBone(bool preserveCurrentScale)
        {
            if (_liveImportedScene == null || _previewHeroSkeleton == null || _previewModelRoot == null) return;
            _previewHeroSkeleton.ResetBonePoses();
            string boneName = GetSelectedAccBoneName();
            Transform3D fit = CustomModelAutoRigger.ComputeAutoFitTransformToBone(
                _previewModelInstance ?? _liveImportedScene, _previewHeroSkeleton, boneName, GetActiveImportedSubmeshFilter());

            float fitScale = MathF.Max(0.0005f, fit.Basis.Scale.X);
            float scale = preserveCurrentScale ? MathF.Max(0.0005f, (float)_spinScale.Value) : fitScale;
            Vector3 eulerRad = fit.Basis.Orthonormalized().GetEuler();

            int bIdx = _previewHeroSkeleton.FindBone(boneName);
            if (bIdx < 0) bIdx = _previewHeroSkeleton.FindBone("head");
            Vector3 boneOrigin = bIdx >= 0
                ? _previewHeroSkeleton.Transform * _previewHeroSkeleton.GetBoneGlobalRest(bIdx).Origin
                : Vector3.Zero;

            Vector3 targetOrigin = fit.Origin;
            bool matchedReplacedPart = false;
            if (TryGetReplacedPartsWorldBounds(out Vector3 repMin, out Vector3 repMax))
            {
                // Phase 1: When replacing a specific hero part (e.g. Apollo's sword, Vindicta's rifle),
                // match the replaced part's exact bounding-box center & max dimension!
                Vector3 repCenter = (repMin + repMax) * 0.5f;
                Vector3 repSize = repMax - repMin;
                float repMaxDim = MathF.Max(0.05f, MathF.Max(repSize.X, MathF.Max(repSize.Y, repSize.Z)));
                var (mMin, mMax, mOk) = CustomModelAutoRigger.ComputePristineModelBounds(
                    _previewModelInstance ?? _liveImportedScene, GetActiveImportedSubmeshFilter());
                if (mOk)
                {
                    Vector3 mSize = mMax - mMin;
                    float mMaxDim = MathF.Max(0.001f, MathF.Max(mSize.X, MathF.Max(mSize.Y, mSize.Z)));
                    if (!preserveCurrentScale)
                        scale = Math.Clamp(repMaxDim / mMaxDim, 0.0005f, 50f);
                    Vector3 mCenter = (mMin + mMax) * 0.5f;
                    targetOrigin = repCenter - (fit.Basis.Orthonormalized() * (mCenter * scale));
                    matchedReplacedPart = true;
                }
            }
            else if (preserveCurrentScale && bIdx >= 0 && fitScale > 1e-5f)
            {
                // Preserve user's chosen Uniform Scale while still centering the accessory cleanly on the selected bone
                targetOrigin = boneOrigin + (fit.Origin - boneOrigin) * (scale / fitScale);
            }

            if (!preserveCurrentScale)
            {
                _spinScale.SetValueNoSignal(Math.Round(scale, 4));
                _sliderScale.SetValueNoSignal(Math.Round(scale, 4));
            }
            _spinPosX.SetValueNoSignal(Math.Round(targetOrigin.X, 3));
            _spinPosY.SetValueNoSignal(Math.Round(targetOrigin.Y, 3));
            _spinPosZ.SetValueNoSignal(Math.Round(targetOrigin.Z, 3));
            _spinRotPitch.SetValueNoSignal(Math.Round(Mathf.RadToDeg(eulerRad.X), 1));
            _spinRotYaw.SetValueNoSignal(Math.Round(Mathf.RadToDeg(eulerRad.Y), 1));
            _spinRotRoll.SetValueNoSignal(Math.Round(Mathf.RadToDeg(eulerRad.Z), 1));

            ApplyTransformToPreviewModel(immediate: true);

            if (bIdx >= 0)
            {
                _orbitTarget = boneOrigin;
                bool closeZoom = boneName.Contains("head", StringComparison.OrdinalIgnoreCase) ||
                                 boneName.Contains("ankle", StringComparison.OrdinalIgnoreCase) ||
                                 boneName.Contains("foot", StringComparison.OrdinalIgnoreCase) ||
                                 boneName.Contains("ball", StringComparison.OrdinalIgnoreCase) ||
                                 boneName.Contains("hand", StringComparison.OrdinalIgnoreCase);
                _orbitDist = closeZoom ? 1.05f : 1.75f;
                _orbitPitch = 0.14f;
                _orbitYaw = 0.0f;
                UpdateCamera();
            }

            SetBottomStatus(matchedReplacedPart
                ? $"Fitted accessory onto replaced hero part on bone '{boneName}' (Scale={scale:F3}x)."
                : (preserveCurrentScale
                    ? $"Snapped accessory to bone '{boneName}' (kept Scale={scale:F3}x)."
                    : $"Auto-fitted accessory to bone '{boneName}' (Scale={scale:F3}x)."), StatusTone.Success);
            RedrawAccAnchorVisualGuide();
        }

        private bool IsEnvironmentPropTarget()
        {
            if (_liveHeroNode != null && GodotObject.IsInstanceValid(_liveHeroNode) &&
                _liveHeroNode.HasMeta("ModelKind") &&
                string.Equals(_liveHeroNode.GetMeta("ModelKind").AsString(), "EnvironmentProp", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return DeadlockPlayground.Catalog.DeadlockEnvironmentCatalog.IsEnvironmentKey(_heroCodename);
        }

        private bool IsNonHumanoidExtraModelTarget()
        {
            if (IsEnvironmentPropTarget()) return true;
            if (!string.IsNullOrEmpty(_targetRigPrefix)) return false;
            return !CustomModelAutoRigger.IsHumanoidSkeleton(_previewHeroSkeleton);
        }

        private bool IsSmallOrNonHumanoidTarget(Vector3 heroMin, Vector3 heroMax, bool heroOk)
        {
            if (IsEnvironmentPropTarget()) return true;
            if (!string.IsNullOrEmpty(_targetRigPrefix)) return false;
            if (_previewHeroSkeleton == null || _previewHeroSkeleton.GetBoneCount() == 0) return true;
            if (CustomModelAutoRigger.IsHumanoidSkeleton(_previewHeroSkeleton)) return false;
            return !heroOk || (heroMax.Y - heroMin.Y) < 1.35f;
        }

        public void AutoFitToHero()
        {
            if (_previewHeroClone == null || _previewModelRoot == null || _previewModelInstance == null) return;

            // Ensure reference hero clone is in bind pose
            _previewHeroSkeleton?.ResetBonePoses();

            var activeFilter = GetActiveImportedSubmeshFilter();
            bool targetingSubRig = !string.IsNullOrEmpty(_targetRigPrefix);
            bool isStaticTarget = _previewHeroSkeleton == null || _previewHeroSkeleton.GetBoneCount() == 0;
            var (heroMin, heroMax, heroOk) = targetingSubRig
                ? CustomModelAutoRigger.ComputeSubRigHeroBounds(_previewHeroClone, _previewHeroSkeleton, _targetRigPrefix)
                : CustomModelAutoRigger.ComputeAuthenticHeroBounds(_previewHeroClone);
            var (modelMin, modelMax, modelOk) = CustomModelAutoRigger.ComputePristineModelBounds(_previewModelInstance, activeFilter);

            bool isSmallOrPropTarget = IsSmallOrNonHumanoidTarget(heroMin, heroMax, heroOk);
            bool preserveTargetBoundsOrigin = targetingSubRig || isStaticTarget || isSmallOrPropTarget;

            Vector3 heroSize = heroOk ? (heroMax - heroMin) : new Vector3(0.8f, preserveTargetBoundsOrigin ? 1.0f : 2.45f, 0.8f);
            Vector3 modelSize = modelOk ? (modelMax - modelMin) : Vector3.One;

            float heroHeight = heroOk
                ? (preserveTargetBoundsOrigin ? MathF.Max(0.05f, heroSize.Y) : (heroMax.Y - Math.Max(0.0f, heroMin.Y)))
                : (preserveTargetBoundsOrigin ? 1.0f : 2.45f);
            float modelHeight = modelOk ? modelSize.Y : 1.0f;
            float heroMaxDim = MathF.Max(0.05f, MathF.Max(heroSize.X, MathF.Max(heroSize.Y, heroSize.Z)));
            float modelMaxDim = MathF.Max(modelSize.X, MathF.Max(modelSize.Y, modelSize.Z));

            if ((!isSmallOrPropTarget && modelHeight < 0.0001f) || (isSmallOrPropTarget && modelMaxDim < 0.0001f))
            {
                _spinScale.SetValueNoSignal(1.0);
                _sliderScale.SetValueNoSignal(1.0);
                _spinPosX.SetValueNoSignal(0.0);
                _spinPosY.SetValueNoSignal(0.0);
                _spinPosZ.SetValueNoSignal(0.0);
                ApplyTransformToPreviewModel(immediate: true);
                return;
            }

            // 1. Calculate Uniform Scale:
            //    For small/non-humanoid props (e.g. Venator's snaptrap, orbs, weapons), match overall 3D footprint
            //    (max extent) rather than pure Y height so flat props aren't over-scaled by 3-5x.
            float scale = isSmallOrPropTarget
                ? (heroMaxDim / modelMaxDim)
                : (heroHeight / modelHeight);
            double roundedScale = Math.Round(scale, 4);
            _spinScale.SetValueNoSignal(roundedScale);
            _sliderScale.SetValueNoSignal(roundedScale);

            // 2. Orientation: auto-detect forward facing yaw for quadruped sub-rigs (e.g. +X cat_rigged.glb -> +Z Calico Ava),
            //    while keeping Yaw = 0° for normal humanoid models.
            double autoYawDeg = 0.0;
            bool isQuadTarget = HumanoidBoneMapper.IsQuadrupedTargetRig(_previewHeroSkeleton, _targetRigPrefix);
            var srcSkelFit = GetValidSourceSkeleton();
            if (isQuadTarget && srcSkelFit != null && _previewHeroSkeleton != null)
            {
                var qMap = HumanoidBoneMapper.AutoMap(srcSkelFit, _previewHeroSkeleton, _targetRigPrefix);
                string pPelvis = _targetRigPrefix + "pelvis";
                string pHead = _targetRigPrefix + "head";
                int tPelvis = _previewHeroSkeleton.FindBone(pPelvis);
                int tHead = _previewHeroSkeleton.FindBone(pHead);
                if (tPelvis >= 0 && tHead >= 0 &&
                    qMap.TryGetValue(pPelvis, out string sPelvisName) && !string.IsNullOrEmpty(sPelvisName) &&
                    qMap.TryGetValue(pHead, out string sHeadName) && !string.IsNullOrEmpty(sHeadName))
                {
                    int sPelvis = srcSkelFit.FindBone(sPelvisName);
                    int sHead = srcSkelFit.FindBone(sHeadName);
                    if (sPelvis >= 0 && sHead >= 0)
                    {
                        Transform3D sToRoot = CustomModelAutoRigger.ComputeTransformRelativeToRoot(srcSkelFit, _previewModelInstance);
                        Vector3 srcFwd = (sToRoot * srcSkelFit.GetBoneGlobalRest(sHead).Origin) - (sToRoot * srcSkelFit.GetBoneGlobalRest(sPelvis).Origin);
                        Vector3 tgtFwd = _previewHeroSkeleton.GetBoneGlobalRest(tHead).Origin - _previewHeroSkeleton.GetBoneGlobalRest(tPelvis).Origin;
                        srcFwd.Y = 0f; tgtFwd.Y = 0f;
                        if (srcFwd.LengthSquared() > 1e-6f && tgtFwd.LengthSquared() > 1e-6f)
                        {
                            float srcAng = MathF.Atan2(srcFwd.X, srcFwd.Z);
                            float tgtAng = MathF.Atan2(tgtFwd.X, tgtFwd.Z);
                            float deltaDeg = Mathf.RadToDeg(Mathf.Wrap(tgtAng - srcAng, -Mathf.Pi, Mathf.Pi));
                            // Snap clean cardinal angles (0 / ±90 / 180) when within 22°
                            float snapped90 = MathF.Round(deltaDeg / 90f) * 90f;
                            autoYawDeg = MathF.Abs(deltaDeg - snapped90) <= 22f ? snapped90 : Math.Round(deltaDeg, 1);
                        }
                    }
                }
            }

            _spinRotPitch.SetValueNoSignal(0.0);
            _spinRotYaw.SetValueNoSignal(autoYawDeg);
            _spinRotRoll.SetValueNoSignal(0.0);

            // 3. Calculate Center X and Z (accounting for autoYawDeg so rotated quadrupeds center cleanly on target!)
            Vector3 heroCenter = (heroMin + heroMax) * 0.5f;
            Vector3 modelCenter = (modelMin + modelMax) * 0.5f;
            Vector3 rotatedScaledCenter = new Basis(Vector3.Up, Mathf.DegToRad((float)autoYawDeg)) * (modelCenter * scale);

            float posX = heroCenter.X - rotatedScaledCenter.X;
            float posZ = heroCenter.Z - rotatedScaledCenter.Z;

            // 4. Plant feet on ground floor (Y = 0) for main hero, or align to target's bounds min-Y for sub-rigs / static props (e.g. viscous_sphere)
            float baseFloorY = (preserveTargetBoundsOrigin && heroOk) ? heroMin.Y : 0.0f;
            float posY = baseFloorY - (modelMin.Y * scale);

            _spinPosX.SetValueNoSignal(Math.Round(posX, 3));
            _spinPosY.SetValueNoSignal(Math.Round(posY, 3));
            _spinPosZ.SetValueNoSignal(Math.Round(posZ, 3));

            ApplyTransformToPreviewModel(immediate: true);

            // 5. Frame Camera on the Hero (or targeted Sub-Rig / small prop) and Model
            _orbitTarget = new Vector3(heroCenter.X, (heroMin.Y + heroMax.Y) * 0.5f, heroCenter.Z);
            _orbitDist = isSmallOrPropTarget
                ? Mathf.Max(heroMaxDim * 2.0f, 0.55f)
                : Mathf.Max(heroHeight * 1.65f, targetingSubRig ? 1.6f : 2.4f);
            _orbitPitch = isSmallOrPropTarget ? 0.35f : 0.12f;
            _orbitYaw = 0.0f;
            UpdateCamera();

            string targetTag = targetingSubRig ? $" [Sub-Rig '{_targetRigPrefix}']" : "";
            SetBottomStatus($"Auto-Fit applied{targetTag}: Scale={scale:F3}x | Pos=({posX:F2}, {posY:F2}, {posZ:F2}) | Yaw=0°", StatusTone.Success);
            if (GetValidSourceSkeleton() == null)
            {
                AutoCalibratePoseFromMesh(triggerRigUpdate: false);
            }
        }

        private void SnapFeetToFloor()
        {
            if (_previewModelInstance == null || _previewHeroClone == null) return;
            var (heroMin, _, _) = CustomModelAutoRigger.ComputeAuthenticHeroBounds(_previewHeroClone);
            var (modelMin, _, _) = CustomModelAutoRigger.ComputePristineModelBounds(_previewModelInstance, GetActiveImportedSubmeshFilter());

            float scale = (float)_spinScale.Value;
            float posY = 0.0f - (modelMin.Y * scale);
            _spinPosY.SetValueNoSignal(Math.Round(posY, 3));
            ApplyTransformToPreviewModel(immediate: true);
        }

        private Vector3 GetScaleXyzVector()
        {
            return new Vector3(
                MathF.Max(0.01f, (float)(_spinScaleX?.Value ?? 1.0)),
                MathF.Max(0.01f, (float)(_spinScaleY?.Value ?? 1.0)),
                MathF.Max(0.01f, (float)(_spinScaleZ?.Value ?? 1.0)));
        }

        private void ResetTransform()
        {
            _spinScale.SetValueNoSignal(1.0);
            _sliderScale.SetValueNoSignal(1.0);
            _spinScaleX?.SetValueNoSignal(1.0);
            _spinScaleY?.SetValueNoSignal(1.0);
            _spinScaleZ?.SetValueNoSignal(1.0);
            _btnFlipX?.SetPressedNoSignal(false);
            _btnFlipY?.SetPressedNoSignal(false);
            _btnFlipZ?.SetPressedNoSignal(false);
            ApplyPreviewGeometryFlip();
            _spinPosX.SetValueNoSignal(0.0);
            _spinPosY.SetValueNoSignal(0.0);
            _spinPosZ.SetValueNoSignal(0.0);
            _spinRotPitch.SetValueNoSignal(0.0);
            _spinRotYaw.SetValueNoSignal(0.0);
            _spinRotRoll.SetValueNoSignal(0.0);
            ApplyTransformToPreviewModel(immediate: true);
        }

        private void OnGeometryFlipButtonToggled()
        {
            _userModifiedTransform = true;
            ApplyPreviewGeometryFlip();
            ApplyTransformToPreviewModel(immediate: true);
        }

        private void ApplyPreviewGeometryFlip()
        {
            _previewFlipRestore?.Invoke();
            _previewFlipRestore = null;

            if (_previewModelInstance == null || !GodotObject.IsInstanceValid(_previewModelInstance))
                return;

            bool fx = _btnFlipX?.ButtonPressed ?? false;
            bool fy = _btnFlipY?.ButtonPressed ?? false;
            bool fz = _btnFlipZ?.ButtonPressed ?? false;
            if (!fx && !fy && !fz) return;

            _previewFlipRestore = CustomModelAutoRigger.ApplyGeometryFlipToScene(
                _previewModelInstance,
                fx,
                fy,
                fz,
                GetActiveImportedSubmeshFilter(),
                flattenSkinnedToRest: true);
        }

        private void MirrorAccessoryLeftRight()
        {
            _userModifiedTransform = true;

            // 1. Toggle X geometry flip so L sneaker <-> R sneaker
            bool nextFlipX = !(_btnFlipX?.ButtonPressed ?? false);
            _btnFlipX?.SetPressedNoSignal(nextFlipX);
            ApplyPreviewGeometryFlip();

            // 2. Swap selected attachment bone L <-> R if symmetrical
            string curBone = GetSelectedAccBoneName();
            string mirroredBone = CustomModelAutoRigger.MirrorBoneNameLtoR(curBone);
            int curBoneIdx = (!string.IsNullOrEmpty(curBone) && _previewHeroSkeleton != null)
                ? _previewHeroSkeleton.FindBone(curBone)
                : -1;
            int mirBoneIdx = (!string.IsNullOrEmpty(mirroredBone) && _previewHeroSkeleton != null)
                ? _previewHeroSkeleton.FindBone(mirroredBone)
                : -1;
            bool boneSwapped = false;
            if (mirBoneIdx >= 0)
            {
                SelectRigidBoneByName(mirroredBone);
                SyncAccBoneSelectionFromRigidBone();
                boneSwapped = true;
            }

            // 3. Mirror position & rotation around the symmetric bone pair (handles asymmetric hero leg stances!),
            //    falling back to hero X = 0 when there is no L <-> R bone pair.
            Transform3D curXf = BuildCurrentAlignedTransform();
            Vector3 worldCenter = curXf * _accLocalBoundsCenter;
            Vector3 mirroredWorldCenter;
            if (curBoneIdx >= 0 && mirBoneIdx >= 0 && curBoneIdx != mirBoneIdx && _previewHeroSkeleton != null)
            {
                Transform3D heroSkelToWorld = (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                    ? _previewHeroClone.GlobalTransform
                    : Transform3D.Identity;
                Vector3 restCur = heroSkelToWorld * _previewHeroSkeleton.GetBoneGlobalRest(curBoneIdx).Origin;
                Vector3 restMir = heroSkelToWorld * _previewHeroSkeleton.GetBoneGlobalRest(mirBoneIdx).Origin;
                Vector3 deltaFromCur = worldCenter - restCur;
                mirroredWorldCenter = restMir + new Vector3(-deltaFromCur.X, deltaFromCur.Y, deltaFromCur.Z);
            }
            else
            {
                mirroredWorldCenter = new Vector3(-worldCenter.X, worldCenter.Y, worldCenter.Z);
            }

            float pitch = (float)(_spinRotPitch?.Value ?? 0.0);
            float yaw = (float)(_spinRotYaw?.Value ?? 0.0);
            float roll = (float)(_spinRotRoll?.Value ?? 0.0);
            _spinRotPitch?.SetValueNoSignal(pitch);
            _spinRotYaw?.SetValueNoSignal(-yaw);
            _spinRotRoll?.SetValueNoSignal(-roll);

            // Recompute Basis after negated Yaw/Roll so even non-origin local centers land cleanly at (-Wx, Wy, Wz)
            Transform3D newRotScale = BuildCurrentAlignedTransform();
            Vector3 newOrigin = mirroredWorldCenter - (newRotScale.Basis * _accLocalBoundsCenter);
            _spinPosX?.SetValueNoSignal(Math.Round(newOrigin.X, 4));
            _spinPosY?.SetValueNoSignal(Math.Round(newOrigin.Y, 4));
            _spinPosZ?.SetValueNoSignal(Math.Round(newOrigin.Z, 4));

            ApplyPreviewHeroDeformation();
            ApplyTransformToPreviewModel(immediate: true);

            string boneNote = boneSwapped ? $"bone '{curBone}' -> '{mirroredBone}'" : $"bone '{curBone}' kept";
            SetBottomStatus($"Mirrored L <-> R: FlipX={(nextFlipX ? "ON" : "OFF")}, {boneNote}, X mirrored.", StatusTone.Success);
        }


        private void ApplyScaleChangeKeepingCenter(bool immediate = false)
        {
            // Center-pivot compensation is strictly for floating Accessories (hats/props).
            // For Full Character imports, keep the Y-axis offset locked to the floor so rescaling never floats or sinks the character!
            if (_workflowIntent == ImportWorkflowIntent.AccessoryAddOrReplace &&
                !_suppressScalePivotCompensation && _previewModelRoot != null && _accLocalBoundsCenter != Vector3.Zero)
            {
                Vector3 oldWorldCenter = _previewModelRoot.Transform * _accLocalBoundsCenter;
                Transform3D newBasisOnly = BuildCurrentAlignedTransform();
                Vector3 compensatedOrigin = oldWorldCenter - (newBasisOnly.Basis * _accLocalBoundsCenter);
                _spinPosX?.SetValueNoSignal(compensatedOrigin.X);
                _spinPosY?.SetValueNoSignal(compensatedOrigin.Y);
                _spinPosZ?.SetValueNoSignal(compensatedOrigin.Z);
            }
            ApplyTransformToPreviewModel(immediate);
        }

        private void ApplyTransformToPreviewModel(bool immediate = false)
        {
            if (_previewModelRoot == null) return;

            Transform3D t = BuildCurrentAlignedTransform();

            _previewModelRoot.Transform = t;
            int gTarget = _optGizmoTarget?.Selected >= 0 ? _optGizmoTarget.GetItemId(_optGizmoTarget.Selected) : 0;
            if (gTarget == 3 && !_isGizmoUpdatingFromUI && !_isGizmoDragging && !(_previewGizmo?.Editing ?? false))
            {
                if (!_isGizmoDragging && !(_previewGizmo?.Editing ?? false))
                {
                    UpdateGizmoTargetTransform();
                }
            }
            if (immediate)
            {
                TriggerRealtimeRigUpdate();
                return;
            }

            if (_previewRiggedContainer != null && GodotObject.IsInstanceValid(_previewRiggedContainer) && _hasBakedPreviewTransform &&
                Mathf.Abs(_bakedPreviewTransform.Basis.Determinant()) > 1e-8f)
            {
                // Move/scale the rigged preview node on GPU immediately while debouncing full KNN/weight re-bake
                _previewRiggedContainer.Transform = t * _bakedPreviewTransform.AffineInverse();
            }
            ScheduleDebouncedLiveRigUpdate();
        }

        private void AutoCalibratePoseFromMesh(bool triggerRigUpdate = true)
        {
            if (_previewHeroSkeleton == null || _previewModelInstance == null) return;

            var cal = CustomModelAutoRigger.AutoEstimateUnriggedPoseCalibration(
                _liveImportedScene ?? _previewModelInstance,
                _previewHeroSkeleton,
                BuildCurrentAlignedTransform(),
                GetSelectedImportedSubmeshNames());

            _isUpdatingPoseSliders = true;
            try
            {
                if (_sliderArmAngle != null) { _sliderArmAngle.Value = cal.ArmAngleDeg; if (_lblArmAngleVal != null) _lblArmAngleVal.Text = $"{cal.ArmAngleDeg:0}°"; }
                if (_sliderArmForward != null) { _sliderArmForward.Value = cal.ArmForwardDeg; if (_lblArmForwardVal != null) _lblArmForwardVal.Text = $"{cal.ArmForwardDeg:0}°"; }
                if (_sliderElbowStraight != null) { _sliderElbowStraight.Value = cal.ElbowStraightenPct; if (_lblElbowStraightVal != null) _lblElbowStraightVal.Text = $"{cal.ElbowStraightenPct:0}%"; }
                if (_sliderLegSpread != null) { _sliderLegSpread.Value = cal.LegSpreadDeg; if (_lblLegSpreadVal != null) _lblLegSpreadVal.Text = $"{cal.LegSpreadDeg:0}°"; }

                bool nonTrivial = MathF.Abs(cal.ArmAngleDeg) > 4f || MathF.Abs(cal.ArmForwardDeg) > 4f ||
                                  cal.ElbowStraightenPct > 15f || MathF.Abs(cal.LegSpreadDeg) > 4f;
                if (nonTrivial && _optPosePreset != null)
                {
                    SelectPosePresetById((int)CustomModelAutoRigger.PosePreset.APoseCustomAngle);
                    if (_boxCustomArmAngle != null) _boxCustomArmAngle.Visible = true;
                }
            }
            finally
            {
                _isUpdatingPoseSliders = false;
            }

            ApplyCalibrationPoseToGhostSkeleton();
            SetBottomStatus($"Pose Auto-Fit: Arm={cal.ArmAngleDeg:0}°, Fwd={cal.ArmForwardDeg:0}°, Elbow={cal.ElbowStraightenPct:0}%, Leg={cal.LegSpreadDeg:0}°", StatusTone.Success);
            if (triggerRigUpdate) TriggerRealtimeRigUpdate();
        }

        private void ResetPoseCalibration()
        {
            _isUpdatingPoseSliders = true;
            try
            {
                if (_sliderArmAngle != null) { _sliderArmAngle.Value = 0; if (_lblArmAngleVal != null) _lblArmAngleVal.Text = "0°"; }
                if (_sliderArmForward != null) { _sliderArmForward.Value = 0; if (_lblArmForwardVal != null) _lblArmForwardVal.Text = "0°"; }
                if (_sliderElbowStraight != null) { _sliderElbowStraight.Value = 0; if (_lblElbowStraightVal != null) _lblElbowStraightVal.Text = "0%"; }
                if (_sliderLegSpread != null) { _sliderLegSpread.Value = 0; if (_lblLegSpreadVal != null) _lblLegSpreadVal.Text = "0°"; }
                SelectPosePresetById((int)CustomModelAutoRigger.PosePreset.MatchHeroBindPose);
                if (_boxCustomArmAngle != null) _boxCustomArmAngle.Visible = false;
            }
            finally
            {
                _isUpdatingPoseSliders = false;
            }

            ApplyCalibrationPoseToGhostSkeleton();
            SetBottomStatus("Reference hero pose reset to bind pose.", StatusTone.Info);
            TriggerRealtimeRigUpdate();
        }

        private void SelectPosePresetById(int presetId)
        {
            if (_optPosePreset == null) return;
            for (int i = 0; i < _optPosePreset.ItemCount; i++)
            {
                if (_optPosePreset.GetItemId(i) == presetId)
                {
                    _optPosePreset.Select(i);
                    break;
                }
            }
        }

        private void OnCalibrationSliderChanged()
        {
            if (!IsKnnMethod()) return;
            // During active slider dragging in Bind Pose, show the static unskinned imported model
            // and hide the previously rigged mesh so only the Deadlock cyan ghost moves around it.
            bool inBindPose = _optTestAnim == null || _optTestAnim.Selected <= 0;
            if (inBindPose && _previewModelRoot != null && GodotObject.IsInstanceValid(_previewModelRoot))
            {
                if (_previewRiggedContainer != null && GodotObject.IsInstanceValid(_previewRiggedContainer))
                {
                    _previewRiggedContainer.Visible = false;
                }
                _previewModelRoot.Transform = BuildCurrentAlignedTransform();
                SyncPreviewModelMeshVisibility();
                _previewModelRoot.Visible = true;
            }

            ApplyCalibrationPoseToGhostSkeleton();
            ScheduleDebouncedLiveRigUpdate();
        }

        private void ApplyCalibrationPoseToGhostSkeleton()
        {
            if (_previewHeroSkeleton == null || !GodotObject.IsInstanceValid(_previewHeroSkeleton)) return;
            if (_optTestAnim != null && _optTestAnim.Selected > 0) return;

            _previewAnimPlayer?.Stop();
            _previewHeroSkeleton.ResetBonePoses();
            var opt = BuildCurrentCalibrationPreviewOptions();
            CustomModelAutoRigger.PoseHeroSkeletonForOptions(_previewHeroSkeleton, opt);
            if (_bonesDebugMesh != null && _bonesDebugMesh.Visible) RedrawBoneWireframe();
            _collidersDirty = true;
            if (_showColliders) RedrawColliderWireframe();
        }

        private Transform3D BuildCurrentAlignedTransform()
        {
            float scale = _spinScale != null ? (float)_spinScale.Value : 1f;
            Vector3 scaleXyz = GetScaleXyzVector();
            Vector3 pos = new Vector3(
                _spinPosX != null ? (float)_spinPosX.Value : 0f,
                _spinPosY != null ? (float)_spinPosY.Value : 0f,
                _spinPosZ != null ? (float)_spinPosZ.Value : 0f);
            Vector3 rot = new Vector3(
                _spinRotPitch != null ? (float)_spinRotPitch.Value : 0f,
                _spinRotYaw != null ? (float)_spinRotYaw.Value : 0f,
                _spinRotRoll != null ? (float)_spinRotRoll.Value : 0f);

            Basis rotBasis = Basis.FromEuler(
                new Vector3(Mathf.DegToRad(rot.X), Mathf.DegToRad(rot.Y), Mathf.DegToRad(rot.Z)),
                EulerOrder.Yxz);
            Basis scaleBasis = Basis.FromScale(scaleXyz * scale);
            return new Transform3D(rotBasis * scaleBasis, pos);
        }

        private List<string> GetSelectedImportedSubmeshNames()
        {
            return _importedSubmeshCheckboxes
                .Where(c => c.ButtonPressed)
                .Select(c => c.HasMeta("SubmeshName") ? c.GetMeta("SubmeshName").AsString() : c.Text)
                .ToList();
        }

        private CustomModelAutoRigger.RiggingOptions BuildCurrentCalibrationPreviewOptions()
        {
            var preset = _optPosePreset != null && _optPosePreset.Selected >= 0
                ? (CustomModelAutoRigger.PosePreset)_optPosePreset.GetItemId(_optPosePreset.Selected)
                : CustomModelAutoRigger.PosePreset.MatchHeroBindPose;
            float armDeg = _sliderArmAngle != null ? (float)_sliderArmAngle.Value : 0f;
            float fwdDeg = _sliderArmForward != null ? (float)_sliderArmForward.Value : 0f;
            float elbowPct = _sliderElbowStraight != null ? (float)_sliderElbowStraight.Value : 0f;
            float legDeg = _sliderLegSpread != null ? (float)_sliderLegSpread.Value : 0f;
            if (IsPartialHeroTransferActive() && preset == CustomModelAutoRigger.PosePreset.MatchHeroBindPose &&
                (MathF.Abs(armDeg) > 0.1f || MathF.Abs(fwdDeg) > 0.1f || MathF.Abs(elbowPct) > 0.1f || MathF.Abs(legDeg) > 0.1f))
            {
                preset = CustomModelAutoRigger.PosePreset.APoseCustomAngle;
            }
            return new CustomModelAutoRigger.RiggingOptions
            {
                Preset = preset,
                CustomArmAngleDeg = armDeg,
                CustomArmForwardDeg = fwdDeg,
                CustomElbowStraightenPct = elbowPct,
                CustomLegSpreadDeg = legDeg
            };
        }

        private void OnPosePresetChanged(long index)
        {
            if (!IsKnnMethod()) return;
            var preset = _optPosePreset.Selected >= 0 ? (CustomModelAutoRigger.PosePreset)_optPosePreset.GetItemId(_optPosePreset.Selected) : CustomModelAutoRigger.PosePreset.TPose;
            _boxCustomArmAngle.Visible = preset == CustomModelAutoRigger.PosePreset.APoseCustomAngle;
            ApplyCalibrationPoseToGhostSkeleton();
            TriggerRealtimeRigUpdate();
        }

        #endregion
    }
}
