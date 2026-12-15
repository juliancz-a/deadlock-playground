using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using DeadlockPlayground.Importer;
using DeadlockPlayground.Theming;

namespace DeadlockPlayground.UI
{
    /// <summary>
    /// Weight-driven skinning & bounding-box summary for a single vanilla hero mesh or surface.
    /// Plain C# class (does not inherit GodotObject) per Godot C# source generator rules.
    /// </summary>
    internal sealed class HeroPartSkinSummary
    {
        public string SubmeshKey { get; init; } = "";
        public string DisplayLabel { get; init; } = "";
        public string DominantBoneName { get; set; } = "";
        public float DominantBoneShare { get; set; } = 0f;
        public List<(string BoneName, float Weight)> TopBones { get; } = new();
        public Vector3 WorldBoundsMin { get; set; } = Vector3.Zero;
        public Vector3 WorldBoundsMax { get; set; } = Vector3.Zero;
        public bool HasBounds { get; set; } = false;
        public bool LooksLikeWeaponOrProp { get; set; } = false;
    }

    public partial class CustomModelImporterModalUI
    {
        // Phase 1: Weight-driven hero part & weapon bone analysis cache
        private readonly Dictionary<string, HeroPartSkinSummary> _heroPartSkinInfo = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> _heroBoneDrivenMeshes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _heroBoneTotalWeight = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string BoneName, string DrivenMeshLabel)> _heroVerifiedWeaponBones = new();

        // Phase 2: Searchable Categorized Bone Picker & Pick in 3D state
        private string _selectedAccBoneName = "head";
        private Button _btnAccBonePicker;
        private Button _btnAccPickIn3D;
        private Label _lblAccAutoBoneBadge;
        private bool _isAccPickIn3DActive = false;
        private bool _accPickSavedShowBones = false;
        private bool _accPickSavedBonesOnTop = true;
        private PopupPanel _accBonePickerPopup;
        private bool _accBonePickerShowUnweighted = false;

        // Phase 3: Zero-allocation 3D Anchor Pivot (static local mesh, O(1) GlobalTransform update)
        // + separate Replaced-Part Wireframe Guide (rebuilt only when replaced parts change).
        private MeshInstance3D _accAnchorGuideMesh;
        private MeshInstance3D _accReplacedBoundsMesh;
        private ImmediateMesh _accReplacedBoundsImmediate;
        private StandardMaterial3D _accAnchorGuideMat;
        private bool _accReplacedBoundsDirty = true;

        private static bool IsHelperOrIkBoneName(string boneName)
        {
            if (string.IsNullOrEmpty(boneName)) return true;
            string low = boneName.ToLowerInvariant();
            return low.Contains("iktarget") ||
                   low.Contains("_ik") ||
                   low.Contains("twist") ||
                   low.Contains("notwist") ||
                   low.Contains("offset") ||
                   low.Contains("attachworld") ||
                   low.StartsWith("$cloth") ||
                   low.EndsWith("_end") ||
                   low.EndsWith("_tip") ||
                   low.EndsWith("_null") ||
                   low == "root_motion" ||
                   low == "muzzle_fx" ||
                   low.Contains("muzzle_fx");
        }

        private static bool LooksLikeWeaponName(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string low = text.ToLowerInvariant();
            return low.Contains("weapon") ||
                   low.Contains("gun") ||
                   low.Contains("sword") ||
                   low.Contains("blade") ||
                   low.Contains("rifle") ||
                   low.Contains("pistol") ||
                   low.Contains("wand") ||
                   low.Contains("staff") ||
                   low.Contains("bow") ||
                   low.Contains("lance") ||
                   low.Contains("spear") ||
                   low.Contains("axe") ||
                   low.Contains("hammer") ||
                   low.Contains("dagger") ||
                   low.Contains("knife") ||
                   low.Contains("shield") ||
                   low.Contains("canon") ||
                   low.Contains("cannon") ||
                   low.Contains("blaster") ||
                   low.Contains("shotgun") ||
                   low.Contains("sniper") ||
                   low.Contains("revolver") ||
                   low.Contains("rapier") ||
                   low.Contains("scythe") ||
                   low.Contains("baton") ||
                   low.Contains("bell") ||
                   low.Contains("book") ||
                   low.Contains("tome") ||
                   low.Contains("whip");
        }

        private static string GetCanonicalBodyLabelForBone(string boneName)
        {
            if (string.IsNullOrWhiteSpace(boneName)) return "";
            return boneName.ToLowerInvariant() switch
            {
                "head" => "Head (Hats / Glasses)",
                "neck_0" or "neck" => "Neck / Collar",
                "spine_3" => "Chest / Back (Capes / Wings)",
                "spine_2" => "Mid Torso (Armor / Vest)",
                "spine_1" => "Lower Torso",
                "pelvis" => "Pelvis / Belt / Waist",
                "hand_r" => "Right Palm / Wrist",
                "hand_l" => "Left Palm / Wrist",
                "arm_lower_r" => "Right Forearm / Bracer",
                "arm_lower_l" => "Left Forearm / Bracer",
                "arm_upper_r" => "Right Upper Arm / Pauldron",
                "arm_upper_l" => "Left Upper Arm / Pauldron",
                "clavicle_l" => "Left Shoulder",
                "clavicle_r" => "Right Shoulder",
                "ankle_r" => "Right Foot / Ankle",
                "ankle_l" => "Left Foot / Ankle",
                "ball_r" => "Right Toe / Ball",
                "ball_l" => "Left Toe / Ball",
                "leg_lower_r" => "Right Knee / Shin",
                "leg_lower_l" => "Left Knee / Shin",
                _ => ""
            };
        }

        /// <summary>
        /// Phase 1: Inspects actual vertex skin weights and rest-pose bounds across every vanilla hero mesh/surface
        /// so we know which bone truly drives each weapon/prop/body part on THIS hero (e.g. 'weapon' on Apollo,
        /// 'weaponbone' on Vindicta, 'weapon_hand_R' on Haze) and which bones are unweighted helpers.
        /// </summary>
        private void AnalyzeHeroPartBonesAndWeights()
        {
            _heroPartSkinInfo.Clear();
            _heroBoneDrivenMeshes.Clear();
            _heroBoneTotalWeight.Clear();
            _heroVerifiedWeaponBones.Clear();

            if (_previewHeroClone == null || !GodotObject.IsInstanceValid(_previewHeroClone) ||
                _previewHeroSkeleton == null || !GodotObject.IsInstanceValid(_previewHeroSkeleton))
                return;

            int skelBoneCount = _previewHeroSkeleton.GetBoneCount();
            if (skelBoneCount <= 0) return;

            var origMeshes = CustomModelAutoRigger.CollectMeshes(_previewHeroClone)
                .Where(m => m != null && GodotObject.IsInstanceValid(m) &&
                            m.Mesh != null &&
                            !m.Name.ToString().Contains("Gizmo", StringComparison.OrdinalIgnoreCase) &&
                            !m.Name.ToString().Contains("Wireframe", StringComparison.OrdinalIgnoreCase) &&
                            !m.Name.ToString().Contains("Collider", StringComparison.OrdinalIgnoreCase) &&
                            !m.Name.ToString().Contains("AnchorGuide", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var skelInv = _previewHeroClone.GlobalTransform.AffineInverse();
            var weaponBoneCandidates = new Dictionary<string, (float Score, string MeshLabel)>(StringComparer.OrdinalIgnoreCase);

            foreach (var mi in origMeshes)
            {
                if (mi.Mesh is not ArrayMesh arrMesh) continue;
                int surfCount = arrMesh.GetSurfaceCount();
                if (surfCount <= 0) continue;

                // Map skin bind index -> skeleton bone index
                var bindToSkel = new Dictionary<int, int>();
                if (mi.Skin != null)
                {
                    int bc = mi.Skin.GetBindCount();
                    for (int b = 0; b < bc; b++)
                    {
                        int sIdx = mi.Skin.GetBindBone(b);
                        if (sIdx < 0)
                        {
                            string bn = mi.Skin.GetBindName(b).ToString();
                            if (!string.IsNullOrEmpty(bn)) sIdx = _previewHeroSkeleton.FindBone(bn);
                        }
                        if (sIdx >= 0 && sIdx < skelBoneCount) bindToSkel[b] = sIdx;
                    }
                }

                Transform3D meshToHero = skelInv * mi.GlobalTransform;
                string miName = mi.Name.ToString();

                for (int s = 0; s < surfCount; s++)
                {
                    var arrays = arrMesh.SurfaceGetArrays(s);
                    if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.Vertex) continue;
                    var verts = CustomModelAutoRigger.GetVector3Array(arrays[(int)Mesh.ArrayType.Vertex]);
                    if (verts == null || verts.Length == 0) continue;

                    var bones = arrays.Count > (int)Mesh.ArrayType.Bones
                        ? CustomModelAutoRigger.GetInt32Array(arrays[(int)Mesh.ArrayType.Bones])
                        : null;
                    var weights = arrays.Count > (int)Mesh.ArrayType.Weights
                        ? CustomModelAutoRigger.GetFloat32Array(arrays[(int)Mesh.ArrayType.Weights])
                        : null;

                    Vector3 bMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                    Vector3 bMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                    for (int v = 0; v < verts.Length; v++)
                    {
                        Vector3 wp = meshToHero * verts[v];
                        bMin = new Vector3(MathF.Min(bMin.X, wp.X), MathF.Min(bMin.Y, wp.Y), MathF.Min(bMin.Z, wp.Z));
                        bMax = new Vector3(MathF.Max(bMax.X, wp.X), MathF.Max(bMax.Y, wp.Y), MathF.Max(bMax.Z, wp.Z));
                    }

                    var surfBoneW = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
                    float totalW = 0f;
                    if (bones != null && weights != null && bones.Length == weights.Length && verts.Length > 0)
                    {
                        int stride = Math.Max(4, bones.Length / verts.Length);
                        int limit = Math.Min(bones.Length, verts.Length * stride);
                        for (int i = 0; i < limit; i++)
                        {
                            float w = weights[i];
                            if (w <= 1e-4f) continue;
                            int bi = bones[i];
                            int sIdx = bindToSkel.TryGetValue(bi, out int mapped) ? mapped : bi;
                            if (sIdx < 0 || sIdx >= skelBoneCount) continue;
                            string bName = _previewHeroSkeleton.GetBoneName(sIdx);
                            if (string.IsNullOrEmpty(bName)) continue;
                            surfBoneW[bName] = surfBoneW.GetValueOrDefault(bName) + w;
                            _heroBoneTotalWeight[bName] = _heroBoneTotalWeight.GetValueOrDefault(bName) + w;
                            totalW += w;
                        }
                    }

                    string surfMatName = arrMesh.SurfaceGetName(s);
                    string key = surfCount > 1 ? CustomModelAutoRigger.MakeSurfaceKeepKey(miName, s) : miName;
                    string cleanDisplay = string.IsNullOrWhiteSpace(surfMatName) || surfMatName.StartsWith("Surface", StringComparison.OrdinalIgnoreCase)
                        ? miName.TrimStart('_')
                        : $"{miName.TrimStart('_')} ({surfMatName})";

                    bool looksWeapon = LooksLikeWeaponName(miName) || LooksLikeWeaponName(surfMatName);
                    var topBones = surfBoneW
                        .OrderByDescending(kv => kv.Value)
                        .Take(6)
                        .Select(kv => (kv.Key, kv.Value))
                        .ToList();

                    string domBone = topBones.Count > 0 ? topBones[0].Key : "";
                    float domShare = (topBones.Count > 0 && totalW > 1e-5f) ? (topBones[0].Value / totalW) : 0f;

                    var summary = new HeroPartSkinSummary
                    {
                        SubmeshKey = key,
                        DisplayLabel = cleanDisplay,
                        DominantBoneName = domBone,
                        DominantBoneShare = domShare,
                        WorldBoundsMin = bMin,
                        WorldBoundsMax = bMax,
                        HasBounds = verts.Length > 0,
                        LooksLikeWeaponOrProp = looksWeapon
                    };
                    summary.TopBones.AddRange(topBones);

                    _heroPartSkinInfo[key] = summary;
                    if (surfCount == 1)
                        _heroPartSkinInfo[miName] = summary;
                    else if (!_heroPartSkinInfo.ContainsKey(miName) || looksWeapon)
                        _heroPartSkinInfo[miName] = summary;

                    // Record which meshes each bone actually drives
                    foreach (var (bn, bw) in topBones)
                    {
                        if (totalW > 1e-5f && (bw / totalW) >= 0.12f)
                        {
                            if (!_heroBoneDrivenMeshes.TryGetValue(bn, out var set))
                            {
                                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                _heroBoneDrivenMeshes[bn] = set;
                            }
                            set.Add(cleanDisplay);
                        }
                    }

                    // Detect verified active weapon bones on this hero!
                    if (!string.IsNullOrEmpty(domBone))
                    {
                        bool boneSoundsLikeWeapon = LooksLikeWeaponName(domBone);
                        if (looksWeapon || boneSoundsLikeWeapon)
                        {
                            float score = (looksWeapon ? 100f : 0f) + (boneSoundsLikeWeapon ? 80f : 0f) + domShare * 50f;
                            if (!weaponBoneCandidates.TryGetValue(domBone, out var prev) || score > prev.Score)
                            {
                                weaponBoneCandidates[domBone] = (score, cleanDisplay);
                            }
                        }
                    }
                }
            }

            // Secondary check: any weighted bone whose name explicitly mentions weapon/gun/sword/wand
            // (even if the mesh itself was merged into the hero's main composite body mesh!)
            foreach (var kv in _heroBoneTotalWeight)
            {
                if (kv.Value <= 0.5f || IsHelperOrIkBoneName(kv.Key)) continue;
                if (LooksLikeWeaponName(kv.Key) && !weaponBoneCandidates.ContainsKey(kv.Key))
                {
                    string driven = _heroBoneDrivenMeshes.TryGetValue(kv.Key, out var ds) && ds.Count > 0
                        ? ds.First()
                        : "hero weapon";
                    weaponBoneCandidates[kv.Key] = (60f + MathF.Min(kv.Value, 100f) * 0.1f, driven);
                }
            }

            foreach (var kv in weaponBoneCandidates.OrderByDescending(k => k.Value.Score))
            {
                _heroVerifiedWeaponBones.Add((kv.Key, kv.Value.MeshLabel));
            }
        }

        private HeroPartSkinSummary TryGetHeroPartSummary(string submeshKey)
        {
            if (string.IsNullOrWhiteSpace(submeshKey)) return null;
            if (_heroPartSkinInfo.TryGetValue(submeshKey, out var s)) return s;
            string clean = submeshKey.TrimStart('_');
            if (_heroPartSkinInfo.TryGetValue(clean, out s)) return s;
            return null;
        }

        private string TryResolveVerifiedWeaponBone()
        {
            if (_heroVerifiedWeaponBones.Count > 0)
                return _heroVerifiedWeaponBones[0].BoneName;

            if (_previewHeroSkeleton != null)
            {
                string[] fallbacks = { "weapon", "weaponbone", "weapon_hand_R", "weaponHand_R", "hand_R" };
                foreach (var fb in fallbacks)
                {
                    int idx = _previewHeroSkeleton.FindBone(fb);
                    if (idx >= 0) return _previewHeroSkeleton.GetBoneName(idx);
                }
            }
            return "head";
        }

        private bool TryGetReplacedPartsWorldBounds(out Vector3 minV, out Vector3 maxV)
        {
            minV = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            maxV = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            bool found = false;

            if (_accessoryIntent != CustomModelAutoRigger.AccessoryIntent.ReplacePart)
                return false;

            foreach (var chk in _accReplaceCheckboxes)
            {
                if (!GodotObject.IsInstanceValid(chk) || !chk.ButtonPressed || !chk.HasMeta("SubmeshName")) continue;
                string key = chk.GetMeta("SubmeshName").AsString();
                var summary = TryGetHeroPartSummary(key);
                if (summary == null || !summary.HasBounds) continue;
                minV = new Vector3(MathF.Min(minV.X, summary.WorldBoundsMin.X), MathF.Min(minV.Y, summary.WorldBoundsMin.Y), MathF.Min(minV.Z, summary.WorldBoundsMin.Z));
                maxV = new Vector3(MathF.Max(maxV.X, summary.WorldBoundsMax.X), MathF.Max(maxV.Y, summary.WorldBoundsMax.Y), MathF.Max(maxV.Z, summary.WorldBoundsMax.Z));
                found = true;
            }
            return found;
        }

        private string FormatAccBoneDisplayText(string boneName)
        {
            if (string.IsNullOrWhiteSpace(boneName)) return "Select bone...";
            var verifiedWep = _heroVerifiedWeaponBones.FirstOrDefault(w => w.BoneName.Equals(boneName, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(verifiedWep.BoneName))
            {
                return $"★ Weapon ({boneName}) — {verifiedWep.DrivenMeshLabel}";
            }
            string canonical = GetCanonicalBodyLabelForBone(boneName);
            if (!string.IsNullOrEmpty(canonical))
            {
                return $"★ {canonical} ({boneName})";
            }
            if (_heroBoneDrivenMeshes.TryGetValue(boneName, out var meshes) && meshes.Count > 0)
            {
                return $"{boneName} — {meshes.First()}";
            }
            return boneName;
        }

        private static bool IsSecondaryWeaponSubBone(string boneName)
        {
            if (string.IsNullOrEmpty(boneName)) return false;
            string low = boneName.ToLowerInvariant();
            return low.Contains("_chain") ||
                   low.Contains("_trigger") ||
                   low.Contains("_stake") ||
                   low.Contains("_scale") ||
                   low.Contains("_bolt") ||
                   low.Contains("_mag") ||
                   low.Contains("_ammo") ||
                   low.Contains("_sight") ||
                   low.Contains("_drum") ||
                   low.Contains("_barrel") ||
                   low.Contains("_carrier") ||
                   low.Contains("_slide") ||
                   low.Contains("_hammer") ||
                   low.Contains("_cocking") ||
                   low.Contains("_clip") ||
                   low.Contains("blade_");
        }

        private void UpdateAccBonePickerButtonUI()
        {
            if (_btnAccBonePicker != null)
            {
                _btnAccBonePicker.Text = FormatAccBoneDisplayText(_selectedAccBoneName) + "  ▾";
                _btnAccBonePicker.TooltipText = $"Attached to hero bone: {_selectedAccBoneName}\nClick to search & pick any bone on this hero.";
            }
            UpdateAccMirrorButtonState();
            _accReplacedBoundsDirty = true;
            RedrawAccAnchorVisualGuide();
        }

        private void UpdateAccMirrorButtonState()
        {
            if (_btnAccMirrorLr == null) return;
            string bone = GetSelectedAccBoneName();
            string swapped = SwapBoneLeftRightToken(bone);
            bool hasCounterpart = !string.IsNullOrEmpty(swapped) &&
                                  !string.Equals(swapped, bone, StringComparison.OrdinalIgnoreCase) &&
                                  _previewHeroSkeleton != null &&
                                  _previewHeroSkeleton.FindBone(swapped) >= 0;
            _btnAccMirrorLr.Disabled = false;
            _btnAccMirrorLr.TooltipText = hasCounterpart
                ? $"Flips accessory across X and swaps '{bone}' ↔ '{swapped}'."
                : $"Flips accessory geometry across X (center bone '{bone}' has no L/R counterpart).";
            _btnAccMirrorLr.Text = hasCounterpart ? "Mirror L ↔ R" : "Flip X";
        }

        private static string SwapBoneLeftRightToken(string boneName)
        {
            if (string.IsNullOrEmpty(boneName)) return boneName;
            if (boneName.EndsWith("_L", StringComparison.Ordinal)) return boneName[..^2] + "_R";
            if (boneName.EndsWith("_R", StringComparison.Ordinal)) return boneName[..^2] + "_L";
            if (boneName.EndsWith("_l", StringComparison.Ordinal)) return boneName[..^2] + "_r";
            if (boneName.EndsWith("_r", StringComparison.Ordinal)) return boneName[..^2] + "_l";
            if (boneName.Contains("_L_", StringComparison.Ordinal)) return boneName.Replace("_L_", "_R_");
            if (boneName.Contains("_R_", StringComparison.Ordinal)) return boneName.Replace("_R_", "_L_");
            return boneName;
        }

        private void SelectAccAnchorBone(string boneName, string autoDetectedFromPart = null, bool triggerUpdate = true)
        {
            if (string.IsNullOrWhiteSpace(boneName)) return;
            _selectedAccBoneName = boneName;
            SelectRigidBoneByName(boneName);
            UpdateAccBonePickerButtonUI();

            if (_lblAccAutoBoneBadge != null)
            {
                if (!string.IsNullOrWhiteSpace(autoDetectedFromPart))
                {
                    _lblAccAutoBoneBadge.Text = $"Auto-detected from '{autoDetectedFromPart}' → {boneName}";
                    _lblAccAutoBoneBadge.Visible = true;
                }
                else
                {
                    bool isWeighted = _heroBoneTotalWeight.TryGetValue(boneName, out float w) && w > 0.1f;
                    if (!isWeighted && IsHelperOrIkBoneName(boneName))
                    {
                        _lblAccAutoBoneBadge.Text = $"Note: '{boneName}' is an unweighted helper/IK bone on this hero.";
                        _lblAccAutoBoneBadge.Visible = true;
                    }
                    else
                    {
                        _lblAccAutoBoneBadge.Visible = false;
                    }
                }
            }

            if (triggerUpdate)
            {
                ApplyPreviewHeroDeformation();
                TriggerRealtimeRigUpdate();
            }
        }

        /// <summary>
        /// Phase 2: Searchable, categorized hero bone picker popup replacing the giant unsearchable OptionButton.
        /// Groups bones into Suggested for This Hero (verified weighted weapon bones + core body anchors),
        /// Hands & Arms, Head & Torso, Legs & Feet, Other Weighted Bones, and an opt-in toggle for unweighted/IK helpers.
        /// </summary>
        private void OpenAccBonePickerPopup()
        {
            if (_previewHeroSkeleton == null || _btnAccBonePicker == null) return;

            if (_accBonePickerPopup != null && GodotObject.IsInstanceValid(_accBonePickerPopup))
            {
                _accBonePickerPopup.QueueFree();
                _accBonePickerPopup = null;
            }

            var popup = new PopupPanel
            {
                TransparentBg = false,
                Size = new Vector2I(360, 440)
            };
            _accBonePickerPopup = popup;

            var margin = new MarginContainer();
            margin.AddThemeConstantOverride("margin_left", 8);
            margin.AddThemeConstantOverride("margin_right", 8);
            margin.AddThemeConstantOverride("margin_top", 8);
            margin.AddThemeConstantOverride("margin_bottom", 8);
            popup.AddChild(margin);

            var rootCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
            rootCol.AddThemeConstantOverride("separation", 6);
            margin.AddChild(rootCol);

            var searchBox = new LineEdit
            {
                PlaceholderText = "Search hero bones or meshes (e.g. weapon, head, hand)...",
                ClearButtonEnabled = true,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            rootCol.AddChild(searchBox);

            var scroll = new ScrollContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            var listBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            listBox.AddThemeConstantOverride("separation", 3);
            scroll.AddChild(listBox);
            rootCol.AddChild(scroll);

            int unweightedCount = 0;
            for (int b = 0; b < _previewHeroSkeleton.GetBoneCount(); b++)
            {
                string bn = _previewHeroSkeleton.GetBoneName(b);
                bool weighted = _heroBoneTotalWeight.TryGetValue(bn, out float w) && w > 0.05f;
                if (!weighted) unweightedCount++;
            }

            var chkUnweighted = new CheckBox
            {
                Text = $"Show unweighted / IK / helper bones ({unweightedCount})",
                ButtonPressed = _accBonePickerShowUnweighted,
                TooltipText = "Shows bones with 0 vertex weight on this hero (e.g. IK targets, twist helpers, unused weaponHand bones)."
            };
            ImporterStyle.ApplyFontSize(chkUnweighted, ImporterStyle.FontHint);
            rootCol.AddChild(chkUnweighted);

            void RebuildList(string query)
            {
                foreach (Node ch in listBox.GetChildren()) ch.QueueFree();
                string q = (query ?? "").Trim();
                bool hasQuery = !string.IsNullOrEmpty(q);
                bool showUnweighted = chkUnweighted.ButtonPressed || hasQuery;

                var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                void AddSectionHeader(string title)
                {
                    var lbl = new Label
                    {
                        Text = title,
                        SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
                    };
                    lbl.AddThemeFontSizeOverride("font_size", 11);
                    lbl.AddThemeColorOverride("font_color", ImporterStyle.HintColor);
                    listBox.AddChild(lbl);
                }

                void AddBoneRow(string boneName, string displayLabel, string badgeText, bool isSelected)
                {
                    if (!added.Add(boneName)) return;
                    var btn = new Button
                    {
                        Text = string.IsNullOrEmpty(badgeText) ? displayLabel : $"{displayLabel}   [{badgeText}]",
                        Alignment = HorizontalAlignment.Left,
                        ThemeTypeVariation = isSelected ? "PrimaryButton" : "ToolbarButton",
                        SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                        CustomMinimumSize = new Vector2(0, 28),
                        ClipText = true
                    };
                    ImporterStyle.ApplyFontSize(btn, ImporterStyle.FontHint);
                    btn.Pressed += () =>
                    {
                        popup.Hide();
                        SelectAccAnchorBone(boneName);
                    };
                    listBox.AddChild(btn);
                }

                bool MatchesQuery(string boneName, string label, string extra)
                {
                    if (!hasQuery) return true;
                    return boneName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                           (!string.IsNullOrEmpty(label) && label.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                           (!string.IsNullOrEmpty(extra) && extra.Contains(q, StringComparison.OrdinalIgnoreCase));
                }

                // 1. Suggested for This Hero (top primary weapon bones + core anchors)
                var suggestedRows = new List<(string Bone, string Label, string Badge)>();
                int weaponSuggestionsAdded = 0;
                var primaryWeapons = _heroVerifiedWeaponBones
                    .Where(w => !IsSecondaryWeaponSubBone(w.BoneName))
                    .ToList();
                var weaponPool = primaryWeapons.Count > 0 ? primaryWeapons : _heroVerifiedWeaponBones;
                foreach (var (wb, meshLbl) in weaponPool)
                {
                    if (_previewHeroSkeleton.FindBone(wb) < 0) continue;
                    if (!hasQuery && weaponSuggestionsAdded >= 3) break;
                    if (MatchesQuery(wb, $"Weapon ({wb})", meshLbl))
                    {
                        suggestedRows.Add((wb, $"★ Weapon ({wb})", $"drives {meshLbl}"));
                        weaponSuggestionsAdded++;
                    }
                }
                string[] coreBones = { "head", "neck_0", "spine_3", "spine_2", "pelvis", "hand_R", "hand_L" };
                foreach (var cb in coreBones)
                {
                    int idx = _previewHeroSkeleton.FindBone(cb);
                    if (idx < 0) continue;
                    string actual = _previewHeroSkeleton.GetBoneName(idx);
                    string lbl = GetCanonicalBodyLabelForBone(actual);
                    if (MatchesQuery(actual, lbl, ""))
                        suggestedRows.Add((actual, $"★ {lbl}", actual));
                }
                if (suggestedRows.Count > 0)
                {
                    AddSectionHeader("SUGGESTED FOR THIS HERO");
                    foreach (var r in suggestedRows)
                        AddBoneRow(r.Bone, r.Label, r.Badge, r.Bone.Equals(_selectedAccBoneName, StringComparison.OrdinalIgnoreCase));
                }

                // Partition remaining skeleton bones into Hands & Arms, Head & Torso, Legs & Feet, Other Weighted, Unweighted
                var handsArms = new List<(string Bone, string Label, string Badge)>();
                var headTorso = new List<(string Bone, string Label, string Badge)>();
                var legsFeet = new List<(string Bone, string Label, string Badge)>();
                var otherWeighted = new List<(string Bone, string Label, string Badge)>();
                var unweighted = new List<(string Bone, string Label, string Badge)>();

                for (int b = 0; b < _previewHeroSkeleton.GetBoneCount(); b++)
                {
                    string bn = _previewHeroSkeleton.GetBoneName(b);
                    if (added.Contains(bn)) continue;
                    bool isWeighted = _heroBoneTotalWeight.TryGetValue(bn, out float tw) && tw > 0.05f;
                    string driven = _heroBoneDrivenMeshes.TryGetValue(bn, out var ds) && ds.Count > 0 ? ds.First() : "";
                    string canonical = GetCanonicalBodyLabelForBone(bn);
                    string disp = !string.IsNullOrEmpty(canonical) ? $"{canonical} ({bn})" : bn;
                    if (!MatchesQuery(bn, disp, driven)) continue;

                    if (!isWeighted)
                    {
                        if (showUnweighted)
                            unweighted.Add((bn, bn, "unweighted"));
                        continue;
                    }

                    string low = bn.ToLowerInvariant();
                    if (low.Contains("hand") || low.Contains("arm") || low.Contains("clavicle") || low.Contains("finger") || low.Contains("thumb") || low.Contains("weapon"))
                        handsArms.Add((bn, disp, driven));
                    else if (low.Contains("head") || low.Contains("neck") || low.Contains("spine") || low.Contains("pelvis") || low.Contains("jaw") || low.Contains("eye"))
                        headTorso.Add((bn, disp, driven));
                    else if (low.Contains("leg") || low.Contains("ankle") || low.Contains("foot") || low.Contains("ball") || low.Contains("toe") || low.Contains("thigh") || low.Contains("knee"))
                        legsFeet.Add((bn, disp, driven));
                    else
                        otherWeighted.Add((bn, disp, driven));
                }

                void EmitGroup(string hdr, List<(string Bone, string Label, string Badge)> items)
                {
                    if (items.Count == 0) return;
                    AddSectionHeader(hdr);
                    foreach (var it in items)
                        AddBoneRow(it.Bone, it.Label, it.Badge, it.Bone.Equals(_selectedAccBoneName, StringComparison.OrdinalIgnoreCase));
                }

                EmitGroup("HANDS & ARMS", handsArms);
                EmitGroup("HEAD & TORSO", headTorso);
                EmitGroup("LEGS & FEET", legsFeet);
                EmitGroup("OTHER WEIGHTED BONES", otherWeighted);
                if (showUnweighted) EmitGroup("UNWEIGHTED / IK / HELPER BONES", unweighted);
            }

            searchBox.TextChanged += (txt) => RebuildList(txt);
            chkUnweighted.Toggled += (on) =>
            {
                _accBonePickerShowUnweighted = on;
                RebuildList(searchBox.Text);
            };
            RebuildList("");

            AddChild(popup);
            // Position popup directly below _btnAccBonePicker in true OS screen coordinates (canvas_items + DPI safe)
            var win = GetWindow();
            Rect2 btnRect = _btnAccBonePicker.GetGlobalRect();
            Transform2D screenXform = GetViewport().GetScreenTransform();
            Vector2 topLeftScreen = screenXform * btnRect.Position;
            Vector2 botLeftScreen = screenXform * new Vector2(btnRect.Position.X, btnRect.End.Y + 4);
            int popW = Math.Clamp((int)(btnRect.Size.X * screenXform.Scale.X), 360, 460);
            int popH = 440;
            int px = win.Position.X + (int)botLeftScreen.X;
            int py = win.Position.Y + (int)botLeftScreen.Y;
            int maxX = win.Position.X + win.Size.X - popW - 12;
            int maxY = win.Position.Y + win.Size.Y - popH - 12;
            px = Math.Clamp(px, win.Position.X + 12, Math.Max(win.Position.X + 12, maxX));
            if (py > maxY)
                py = Math.Max(win.Position.Y + 12, win.Position.Y + (int)topLeftScreen.Y - popH - 4);
            popup.Popup(new Rect2I(px, py, popW, popH));
            searchBox.GrabFocus();
        }

        private void SetAccPickIn3DActive(bool active)
        {
            if (_isAccPickIn3DActive == active) return;
            _isAccPickIn3DActive = active;
            _btnAccPickIn3D?.SetPressedNoSignal(active);

            if (active)
            {
                // Automatically reveal ALL skeleton bones + joint dots on top (X-ray) while Pick in 3D is active!
                _accPickSavedShowBones = _showBones;
                _accPickSavedBonesOnTop = _bonesOnTop;
                _showBones = true;
                _bonesOnTop = true;
                RedrawBoneWireframe();
                if (_bonesDebugMesh != null && GodotObject.IsInstanceValid(_bonesDebugMesh))
                    _bonesDebugMesh.Visible = true;
                if (_bonesJointPointsMesh != null && GodotObject.IsInstanceValid(_bonesJointPointsMesh))
                    _bonesJointPointsMesh.Visible = true;
                SetBottomStatus("Pick in 3D active — all hero bones shown. Click any bone in the 3D viewport to attach.", StatusTone.Info);
            }
            else
            {
                _showBones = _accPickSavedShowBones;
                _bonesOnTop = _accPickSavedBonesOnTop;
                if (_bonesDebugMesh != null && GodotObject.IsInstanceValid(_bonesDebugMesh))
                    _bonesDebugMesh.Visible = _showBones;
                if (_bonesJointPointsMesh != null && GodotObject.IsInstanceValid(_bonesJointPointsMesh))
                    _bonesJointPointsMesh.Visible = _showBones;
                if (_showBones) RedrawBoneWireframe();
            }
            UpdateAccAnchorPivotTransform();
        }

        /// <summary>
        /// Phase 2: Direct 3D viewport click-to-pick for Attachment / Anchor Bone.
        /// Allows clicking ANY visible hero bone (weighted or unweighted) when Pick in 3D is active.
        /// </summary>
        private bool TryHandleAccPickIn3DLeftClick(InputEvent @event)
        {
            if (!_isAccPickIn3DActive || _previewHeroSkeleton == null || _previewCamera == null || _subViewportContainer == null)
                return false;
            if (@event is not InputEventMouseButton mb || mb.ButtonIndex != MouseButton.Left || !mb.Pressed)
                return false;

            Vector2 clickPos = mb.Position;
            int bestBone = -1;
            float bestDist = 42f;
            int bc = _previewHeroSkeleton.GetBoneCount();

            for (int b = 0; b < bc; b++)
            {
                string bn = _previewHeroSkeleton.GetBoneName(b);
                if (bn.StartsWith("$cloth", StringComparison.OrdinalIgnoreCase)) continue;
                bool isWeighted = _heroBoneTotalWeight.TryGetValue(bn, out float tw) && tw > 0.05f;

                Vector3 wp = _previewHeroSkeleton.GlobalTransform * _previewHeroSkeleton.GetBoneGlobalPose(b).Origin;
                if (_previewCamera.IsPositionBehind(wp)) continue;
                Vector2 proj = _previewCamera.UnprojectPosition(wp);
                float d = proj.DistanceTo(clickPos);
                // Slight tie-breaker preference for weighted bones when two joints overlap exactly
                float effDist = isWeighted ? d : d + 4f;
                if (effDist < bestDist)
                {
                    bestDist = effDist;
                    bestBone = b;
                }
            }

            if (bestBone >= 0)
            {
                string pickedBone = _previewHeroSkeleton.GetBoneName(bestBone);
                SetAccPickIn3DActive(false);
                SelectAccAnchorBone(pickedBone);
                string driven = _heroBoneDrivenMeshes.TryGetValue(pickedBone, out var ds) && ds.Count > 0
                    ? $" (drives {ds.First()})"
                    : "";
                SetBottomStatus($"Picked anchor bone '{pickedBone}'{driven} from 3D viewport.", StatusTone.Success);
                return true;
            }

            SetBottomStatus("No hero bone near click — click closer to a joint on the hero.", StatusTone.Warning);
            return true;
        }

        private void EnsureAccAnchorGuideNodes()
        {
            if (_subViewport == null || !GodotObject.IsInstanceValid(_subViewport)) return;
            if (_accAnchorGuideMat == null)
            {
                _accAnchorGuideMat = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    VertexColorUseAsAlbedo = true,
                    NoDepthTest = true,
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha
                };
            }

            if (_accAnchorGuideMesh == null || !GodotObject.IsInstanceValid(_accAnchorGuideMesh))
            {
                // Build static local-space RGB triad + gold diamond ONCE (never rebuilt per frame!)
                var imm = new ImmediateMesh();
                imm.SurfaceBegin(Mesh.PrimitiveType.Lines);
                void L(Vector3 a, Vector3 b, Color c)
                {
                    imm.SurfaceSetColor(c); imm.SurfaceAddVertex(a);
                    imm.SurfaceSetColor(c); imm.SurfaceAddVertex(b);
                }
                float axisLen = 0.14f;
                L(Vector3.Zero, Vector3.Right * axisLen, new Color(1.0f, 0.30f, 0.30f, 0.95f));
                L(Vector3.Zero, Vector3.Up * axisLen, new Color(0.30f, 1.0f, 0.45f, 0.95f));
                L(Vector3.Zero, Vector3.Back * axisLen, new Color(0.35f, 0.65f, 1.0f, 0.95f));
                float r = 0.032f;
                Color gold = new Color(1.0f, 0.82f, 0.25f, 0.95f);
                Vector3 xp = Vector3.Right * r, xm = -Vector3.Right * r;
                Vector3 yp = Vector3.Up * r, ym = -Vector3.Up * r;
                Vector3 zp = Vector3.Back * r, zm = -Vector3.Back * r;
                L(xp, yp, gold); L(yp, xm, gold); L(xm, ym, gold); L(ym, xp, gold);
                L(zp, yp, gold); L(yp, zm, gold); L(zm, ym, gold); L(ym, zp, gold);
                L(xp, zp, gold); L(zp, xm, gold); L(xm, zm, gold); L(zm, xp, gold);
                imm.SurfaceEnd();

                _accAnchorGuideMesh = new MeshInstance3D
                {
                    Name = "AccAnchorGuideMesh",
                    Mesh = imm,
                    MaterialOverride = _accAnchorGuideMat,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
                };
                _accAnchorGuideMesh.Layers &= ~(1u << 20);
                _subViewport.AddChild(_accAnchorGuideMesh);
            }

            if (_accReplacedBoundsMesh == null || !GodotObject.IsInstanceValid(_accReplacedBoundsMesh))
            {
                _accReplacedBoundsImmediate = new ImmediateMesh();
                _accReplacedBoundsMesh = new MeshInstance3D
                {
                    Name = "AccReplacedBoundsMesh",
                    Mesh = _accReplacedBoundsImmediate,
                    MaterialOverride = _accAnchorGuideMat,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    Visible = false
                };
                _accReplacedBoundsMesh.Layers &= ~(1u << 20);
                _subViewport.AddChild(_accReplacedBoundsMesh);
            }
        }

        /// <summary>
        /// Zero-allocation O(1) transform update for the 3D anchor pivot triad (safe to call in _Process).
        /// </summary>
        private void UpdateAccAnchorPivotTransform()
        {
            bool shouldShow = _boxAccessorySetupCard != null &&
                              _boxAccessorySetupCard.Visible &&
                              _previewHeroSkeleton != null &&
                              GodotObject.IsInstanceValid(_previewHeroSkeleton) &&
                              _subViewport != null &&
                              GodotObject.IsInstanceValid(_subViewport);

            if (!shouldShow)
            {
                if (_accAnchorGuideMesh != null && GodotObject.IsInstanceValid(_accAnchorGuideMesh))
                    _accAnchorGuideMesh.Visible = false;
                if (_accReplacedBoundsMesh != null && GodotObject.IsInstanceValid(_accReplacedBoundsMesh))
                    _accReplacedBoundsMesh.Visible = false;
                return;
            }

            EnsureAccAnchorGuideNodes();
            string boneName = GetSelectedAccBoneName();
            int bIdx = _previewHeroSkeleton.FindBone(boneName);
            if (bIdx >= 0 && _accAnchorGuideMesh != null)
            {
                Transform3D boneGlobal = _previewHeroSkeleton.GlobalTransform * _previewHeroSkeleton.GetBoneGlobalPose(bIdx);
                _accAnchorGuideMesh.GlobalTransform = new Transform3D(boneGlobal.Basis.Orthonormalized(), boneGlobal.Origin);
                _accAnchorGuideMesh.Visible = true;
            }
            else if (_accAnchorGuideMesh != null)
            {
                _accAnchorGuideMesh.Visible = false;
            }
        }

        /// <summary>
        /// Updates the 3D anchor pivot transform and rebuilds the replaced-part wireframe box ONLY when changed.
        /// </summary>
        private void RedrawAccAnchorVisualGuide()
        {
            UpdateAccAnchorPivotTransform();
            if (_accReplacedBoundsMesh == null || !GodotObject.IsInstanceValid(_accReplacedBoundsMesh) ||
                _accReplacedBoundsImmediate == null)
                return;

            bool shouldShow = _boxAccessorySetupCard != null && _boxAccessorySetupCard.Visible;
            if (!shouldShow || !TryGetReplacedPartsWorldBounds(out Vector3 repMin, out Vector3 repMax) ||
                _previewHeroClone == null || !GodotObject.IsInstanceValid(_previewHeroClone))
            {
                _accReplacedBoundsMesh.Visible = false;
                _accReplacedBoundsDirty = false;
                return;
            }

            _accReplacedBoundsImmediate.ClearSurfaces();
            _accReplacedBoundsImmediate.SurfaceBegin(Mesh.PrimitiveType.Lines);
            Transform3D heroXform = _previewHeroClone.GlobalTransform;
            Color boxCol = new Color(1.0f, 0.78f, 0.28f, 0.48f);
            Vector3[] c =
            {
                heroXform * new Vector3(repMin.X, repMin.Y, repMin.Z),
                heroXform * new Vector3(repMax.X, repMin.Y, repMin.Z),
                heroXform * new Vector3(repMax.X, repMax.Y, repMin.Z),
                heroXform * new Vector3(repMin.X, repMax.Y, repMin.Z),
                heroXform * new Vector3(repMin.X, repMin.Y, repMax.Z),
                heroXform * new Vector3(repMax.X, repMin.Y, repMax.Z),
                heroXform * new Vector3(repMax.X, repMax.Y, repMax.Z),
                heroXform * new Vector3(repMin.X, repMax.Y, repMax.Z),
            };
            int[,] edges = { {0,1},{1,2},{2,3},{3,0},{4,5},{5,6},{6,7},{7,4},{0,4},{1,5},{2,6},{3,7} };
            for (int e = 0; e < 12; e++)
            {
                _accReplacedBoundsImmediate.SurfaceSetColor(boxCol);
                _accReplacedBoundsImmediate.SurfaceAddVertex(c[edges[e, 0]]);
                _accReplacedBoundsImmediate.SurfaceSetColor(boxCol);
                _accReplacedBoundsImmediate.SurfaceAddVertex(c[edges[e, 1]]);
            }
            _accReplacedBoundsImmediate.SurfaceEnd();
            _accReplacedBoundsMesh.Visible = true;
            _accReplacedBoundsDirty = false;
        }
    }
}

