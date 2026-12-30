using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace DeadlockPlayground.Workspace
{
    public class WorkspaceManifest
    {
        [JsonPropertyName("version")]
        public int Version { get; set; } = 1;

        [JsonPropertyName("last_active_hero_id")]
        public string LastActiveHeroId { get; set; } = "";

        [JsonPropertyName("last_active_asset_type")]
        public string LastActiveAssetType { get; set; } = "CharacterModel";

        [JsonPropertyName("last_active_asset_path")]
        public string LastActiveAssetPath { get; set; } = "";

        [JsonPropertyName("heroes")]
        public Dictionary<string, WorkspaceHeroEntry> Heroes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class WorkspaceHeroEntry
    {
        [JsonPropertyName("hero_id")]
        public string HeroId { get; set; } = "";

        [JsonPropertyName("display_name")]
        public string DisplayName { get; set; } = "";

        /// <summary>"Hero" (default) or "EnvironmentProp" for world/gameplay prop targets.</summary>
        [JsonPropertyName("target_kind")]
        public string TargetKind { get; set; } = "Hero";

        /// <summary>Authoritative VPK .vmdl_c path when TargetKind == "EnvironmentProp" (optional for Heroes).</summary>
        [JsonPropertyName("target_vmdl_path")]
        public string TargetVmdlPath { get; set; } = "";

        [JsonPropertyName("source_addon_vpk_path")]
        public string SourceAddonVpkPath { get; set; } = "";

        [JsonPropertyName("bundled_addon_vpk_rel_path")]
        public string BundledAddonVpkRelPath { get; set; } = "";

        [JsonPropertyName("assets")]
        public List<WorkspaceAssetEntry> Assets { get; set; } = new();

        [JsonPropertyName("custom_model")]
        public WorkspaceCustomModelEntry CustomModel { get; set; } = null;

        [JsonPropertyName("accessories")]
        public List<WorkspaceAccessoryEntry> Accessories { get; set; } = new();
    }

    public class WorkspaceAccessoryEntry
    {
        [JsonPropertyName("slot_id")]
        public string SlotId { get; set; } = "";

        [JsonPropertyName("display_name")]
        public string DisplayName { get; set; } = "";

        [JsonPropertyName("intent")]
        public int Intent { get; set; }

        [JsonPropertyName("visible")]
        public bool Visible { get; set; } = true;

        [JsonPropertyName("model_config")]
        public WorkspaceCustomModelEntry ModelConfig { get; set; }
    }

    public class WorkspaceSkinWeightOverrideEntry
    {
        [JsonPropertyName("vertex_count")]
        public int VertexCount { get; set; }

        [JsonPropertyName("bone_palette")]
        public string[] BonePalette { get; set; } = Array.Empty<string>();

        [JsonPropertyName("palette_indices")]
        public int[] PaletteIndices { get; set; } = Array.Empty<int>();

        [JsonPropertyName("weights")]
        public float[] Weights { get; set; } = Array.Empty<float>();
    }

    public class WorkspaceHeroSculptEntry
    {
        [JsonPropertyName("vertex_indices")]
        public int[] VertexIndices { get; set; } = Array.Empty<int>();

        [JsonPropertyName("deltas_xyz")]
        public float[] DeltasXyz { get; set; } = Array.Empty<float>();
    }

    public class WorkspaceKeptPartTransformEntry
    {
        [JsonPropertyName("pos")]
        public float[] Pos { get; set; } = new[] { 0f, 0f, 0f };

        [JsonPropertyName("rot")]
        public float[] Rot { get; set; } = new[] { 0f, 0f, 0f };

        [JsonPropertyName("scale")]
        public float Scale { get; set; } = 1.0f;
    }

    public class WorkspaceManualBonePoseEntry
    {
        [JsonPropertyName("pos")]
        public float[] Pos { get; set; } = new[] { 0f, 0f, 0f };

        [JsonPropertyName("rot")]
        public float[] Rot { get; set; } = new[] { 0f, 0f, 0f };

        [JsonPropertyName("propagate")]
        public bool Propagate { get; set; } = true;
    }

    public class WorkspaceMeshExpansionOpEntry
    {
        [JsonPropertyName("kind")]
        public int Kind { get; set; } = 0;

        [JsonPropertyName("surface_key")]
        public string SurfaceKey { get; set; } = "";

        [JsonPropertyName("loop_index")]
        public int LoopIndex { get; set; } = 0;

        [JsonPropertyName("seed")]
        public float[] Seed { get; set; }

        [JsonPropertyName("dir")]
        public float[] Dir { get; set; }

        [JsonPropertyName("length")]
        public float Length { get; set; } = 0.08f;

        [JsonPropertyName("segments")]
        public int Segments { get; set; } = 2;

        [JsonPropertyName("taper")]
        public float Taper { get; set; } = 1.0f;

        [JsonPropertyName("graft_tuck")]
        public float GraftTuck { get; set; } = 0.006f;

        [JsonPropertyName("copy_weights")]
        public bool CopyWeights { get; set; } = true;
    }

    public class WorkspaceCustomModelEntry
    {
        [JsonPropertyName("relative_model_path")]
        public string RelativeModelPath { get; set; } = "";

        [JsonPropertyName("original_file_name")]
        public string OriginalFileName { get; set; } = "";

        [JsonPropertyName("slot_id")]
        public string SlotId { get; set; } = "";

        [JsonPropertyName("accessory_name")]
        public string AccessoryName { get; set; } = "";

        [JsonPropertyName("intent")]
        public int Intent { get; set; }

        [JsonPropertyName("explicit_replaced_targets")]
        public List<string> ExplicitReplacedTargets { get; set; } = new();

        [JsonPropertyName("method")]
        public int Method { get; set; }

        [JsonPropertyName("preset")]
        public int Preset { get; set; }

        [JsonPropertyName("mode")]
        public int Mode { get; set; }

        [JsonPropertyName("rigid_bone_name")]
        public string RigidBoneName { get; set; } = "head";

        [JsonPropertyName("custom_arm_angle_deg")]
        public float CustomArmAngleDeg { get; set; }

        [JsonPropertyName("custom_arm_forward_deg")]
        public float CustomArmForwardDeg { get; set; }

        [JsonPropertyName("custom_elbow_straighten_pct")]
        public float CustomElbowStraightenPct { get; set; }

        [JsonPropertyName("custom_leg_spread_deg")]
        public float CustomLegSpreadDeg { get; set; }

        [JsonPropertyName("auto_snap_arms")]
        public bool AutoSnapArmsToHero { get; set; } = true;

        [JsonPropertyName("auto_snap_legs")]
        public bool AutoSnapLegsToHero { get; set; } = true;

        [JsonPropertyName("auto_snap_head")]
        public bool AutoSnapHeadToHero { get; set; } = true;

        [JsonPropertyName("smoothing_iterations")]
        public int SmoothingIterations { get; set; } = 1;

        [JsonPropertyName("search_radius")]
        public float SearchRadius { get; set; } = 0.20f;

        [JsonPropertyName("k_nearest")]
        public int KNearest { get; set; } = 4;

        [JsonPropertyName("exclude_cloth_hair_bones")]
        public bool ExcludeClothHairBones { get; set; } = true;

        [JsonPropertyName("keep_fingers_rigid")]
        public bool KeepFingersRigidOnHand { get; set; } = false;

        [JsonPropertyName("clamp_limb_stretching")]
        public bool ClampLimbStretching { get; set; } = true;

        [JsonPropertyName("stabilize_neck_floating_head")]
        public bool StabilizeNeckFloatingHead { get; set; } = true;

        [JsonPropertyName("auto_counter_twist_weights")]
        public bool AutoCounterTwistWeights { get; set; } = true;

        [JsonPropertyName("include_baked_outline_shells")]
        public bool IncludeBakedOutlineShells { get; set; } = true;

        [JsonPropertyName("root_position")]
        public float[] RootPosition { get; set; } = new float[] { 0f, 0f, 0f };

        [JsonPropertyName("root_rotation_deg")]
        public float[] RootRotationDeg { get; set; } = new float[] { 0f, 0f, 0f };

        [JsonPropertyName("root_scale")]
        public float RootScale { get; set; } = 1.0f;

        [JsonPropertyName("root_scale_xyz")]
        public float[] RootScaleXyz { get; set; } = new float[] { 1f, 1f, 1f };

        [JsonPropertyName("flip_x")]
        public bool FlipX { get; set; } = false;

        [JsonPropertyName("flip_y")]
        public bool FlipY { get; set; } = false;

        [JsonPropertyName("flip_z")]
        public bool FlipZ { get; set; } = false;

        [JsonPropertyName("orig_deform_enabled")]
        public bool OriginalMeshDeformEnabled { get; set; } = false;

        [JsonPropertyName("orig_deform_target")]
        public string OriginalMeshDeformTargetFilter { get; set; } = "hair";

        [JsonPropertyName("orig_deform_bone")]
        public string OriginalMeshDeformBoneName { get; set; } = "head";

        [JsonPropertyName("orig_deform_mode")]
        public int OriginalMeshDeformMode { get; set; } = 0;

        [JsonPropertyName("orig_deform_strength")]
        public float OriginalMeshDeformStrength { get; set; } = 0.55f;

        [JsonPropertyName("orig_deform_radius")]
        public float OriginalMeshDeformRadius { get; set; } = 0.24f;

        [JsonPropertyName("orig_deform_height_offset")]
        public float OriginalMeshDeformHeightOffset { get; set; } = 0.06f;

        [JsonPropertyName("orig_deform_sculpts")]
        public Dictionary<string, WorkspaceHeroSculptEntry> OriginalMeshDeformSculpts { get; set; } = new();

        [JsonPropertyName("aligned_transform")]
        public float[] AlignedTransformFloats { get; set; }

        [JsonPropertyName("included_imported_submeshes")]
        public List<string> IncludedImportedSubmeshNames { get; set; } = new();

        [JsonPropertyName("kept_original_submeshes")]
        public List<string> KeptOriginalSubmeshNames { get; set; } = new();

        [JsonPropertyName("submesh_attachment_sockets")]
        public Dictionary<string, string> SubmeshAttachmentSockets { get; set; } = new();

        [JsonPropertyName("submesh_replacement_map")]
        public Dictionary<string, string> SubmeshReplacementMap { get; set; } = new();

        [JsonPropertyName("submesh_snap_to_socket")]
        public Dictionary<string, bool> SubmeshSnapToSocket { get; set; } = new();

        [JsonPropertyName("submesh_socket_offset_pos")]
        public Dictionary<string, float[]> SubmeshSocketOffsetPos { get; set; } = new();

        [JsonPropertyName("submesh_socket_offset_rot")]
        public Dictionary<string, float[]> SubmeshSocketOffsetRot { get; set; } = new();

        [JsonPropertyName("submesh_socket_scale")]
        public Dictionary<string, float> SubmeshSocketScale { get; set; } = new();

        [JsonPropertyName("submesh_is_outline_shell")]
        public Dictionary<string, bool> SubmeshIsOutlineShell { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonPropertyName("custom_bone_remap")]
        public Dictionary<string, string> CustomBoneRemap { get; set; } = new();

        [JsonPropertyName("landmark_pins")]
        public Dictionary<string, float[]> LandmarkPins { get; set; }

        [JsonPropertyName("reference_rig")]
        public WorkspaceReferenceRigEntry ReferenceRig { get; set; }

        [JsonPropertyName("skin_weight_overrides")]
        public Dictionary<string, WorkspaceSkinWeightOverrideEntry> CustomSkinWeightOverrides { get; set; }

        [JsonPropertyName("auto_align_hand_orientation")]
        public bool AutoAlignHandOrientation { get; set; } = true;

        [JsonPropertyName("left_hand_snap_offset_deg")]
        public float[] LeftHandSnapOffsetDeg { get; set; }

        [JsonPropertyName("right_hand_snap_offset_deg")]
        public float[] RightHandSnapOffsetDeg { get; set; }

        [JsonPropertyName("left_hand_snap_scale")]
        public float LeftHandSnapScale { get; set; } = 1.0f;

        [JsonPropertyName("right_hand_snap_scale")]
        public float RightHandSnapScale { get; set; } = 1.0f;

        [JsonPropertyName("kept_part_transforms")]
        public Dictionary<string, WorkspaceKeptPartTransformEntry> KeptOriginalPartTransforms { get; set; }

        [JsonPropertyName("original_mesh_cut_masks")]
        public Dictionary<string, int[]> OriginalMeshCutMasks { get; set; }

        [JsonPropertyName("imported_mesh_cut_masks")]
        public Dictionary<string, int[]> ImportedMeshCutMasks { get; set; }

        [JsonPropertyName("rig_family_override")]
        public int? RigFamilyOverride { get; set; }

        [JsonPropertyName("keep_unweighted_bones")]
        public bool KeepUnweightedBones { get; set; } = false;

        [JsonPropertyName("enable_custom_physics")]
        public bool EnableCustomPhysics { get; set; } = true;

        [JsonPropertyName("preserve_source_clothing_chains")]
        public bool PreserveSourceClothingChains { get; set; } = true;

        [JsonPropertyName("disabled_source_bones")]
        public List<string> DisabledSourceBones { get; set; }

        [JsonPropertyName("bone_chains")]
        public List<WorkspaceBoneChainEntry> BoneChains { get; set; }

        [JsonPropertyName("body_collision_capsules")]
        public List<WorkspaceBodyColliderEntry> BodyCollisionCapsules { get; set; }

        [JsonPropertyName("accessory_bone_mode")]
        public int AccessoryBoneMode { get; set; } = 0;

        [JsonPropertyName("finger_rig_mode")]
        public int FingerMode { get; set; } = 1;

        [JsonPropertyName("finger_landmarks")]
        public Dictionary<string, float[]> FingerLandmarks { get; set; }

        [JsonPropertyName("generate_finger_metacarpals")]
        public bool GenerateFingerMetacarpals { get; set; } = false;

        [JsonPropertyName("generate_wrist_twist")]
        public bool GenerateWristTwist { get; set; } = false;

        [JsonPropertyName("bind_symmetry")]
        public bool BindSymmetry { get; set; } = true;

        [JsonPropertyName("fit_spine")]
        public bool FitSpine { get; set; } = true;

        [JsonPropertyName("conform_to_skeleton")]
        public bool ConformToSkeleton { get; set; } = true;

        [JsonPropertyName("loose_meshes_rigid")]
        public bool LooseMeshesRigid { get; set; } = false;

        [JsonPropertyName("extra_twist_bones")]
        public bool ExtraTwistBones { get; set; } = false;

        [JsonPropertyName("partial_body_region")]
        public int PartialBodyRegion { get; set; } = 0;

        [JsonPropertyName("partial_body_engine")]
        public int PartialBodyEngine { get; set; } = 0;

        [JsonPropertyName("partial_include_spine")]
        public bool PartialIncludeSpine { get; set; } = true;

        [JsonPropertyName("partial_include_arms")]
        public bool PartialIncludeArms { get; set; } = true;

        [JsonPropertyName("partial_include_hands")]
        public bool PartialIncludeHands { get; set; } = false;

        [JsonPropertyName("partial_include_legs")]
        public bool PartialIncludeLegs { get; set; } = false;

        [JsonPropertyName("partial_include_feet")]
        public bool PartialIncludeFeet { get; set; } = false;

        [JsonPropertyName("partial_include_neck")]
        public bool PartialIncludeNeck { get; set; } = false;

        [JsonPropertyName("partial_include_head")]
        public bool PartialIncludeHead { get; set; } = false;

        [JsonPropertyName("imported_mesh_bottom_flare")]
        public float ImportedMeshBottomFlare { get; set; } = 0f;

        [JsonPropertyName("imported_mesh_top_flare")]
        public float ImportedMeshTopFlare { get; set; } = 0f;

        [JsonPropertyName("imported_mesh_inflate_meters")]
        public float ImportedMeshInflateMeters { get; set; } = 0f;

        [JsonPropertyName("per_mesh_scale_xyz")]
        public Dictionary<string, float[]> PerMeshScaleXYZ { get; set; } = new();

        [JsonPropertyName("per_mesh_bottom_flare")]
        public Dictionary<string, float> PerMeshBottomFlare { get; set; } = new();

        [JsonPropertyName("per_mesh_top_flare")]
        public Dictionary<string, float> PerMeshTopFlare { get; set; } = new();

        [JsonPropertyName("per_mesh_inflate_meters")]
        public Dictionary<string, float> PerMeshInflateMeters { get; set; } = new();

        [JsonPropertyName("imported_mesh_sculpt_deltas")]
        public Dictionary<string, WorkspaceHeroSculptEntry> ImportedMeshSculptDeltas { get; set; } = new();

        [JsonPropertyName("custom_material_albedo_overrides")]
        public Dictionary<string, string> CustomMaterialAlbedoOverrides { get; set; } = new();

        [JsonPropertyName("extra_texture_search_dirs")]
        public List<string> ExtraTextureSearchDirs { get; set; } = new();

        [JsonPropertyName("manual_bone_pose_offsets")]
        public Dictionary<string, WorkspaceManualBonePoseEntry> ManualBonePoseOffsets { get; set; } = new();

        [JsonPropertyName("target_rig_prefix")]
        public string TargetRigPrefix { get; set; } = "";

        [JsonPropertyName("is_additional_character_slot")]
        public bool IsAdditionalCharacterSlot { get; set; } = false;

        [JsonPropertyName("imported_mesh_expansion_ops")]
        public List<WorkspaceMeshExpansionOpEntry> ImportedMeshExpansionOps { get; set; } = new();

        [JsonPropertyName("custom_reference_pose_rotations")]
        public Dictionary<string, float[]> CustomReferencePoseRotations { get; set; } = new();

        [JsonPropertyName("custom_reference_pose_positions")]
        public Dictionary<string, float[]> CustomReferencePosePositions { get; set; } = new();

        [JsonPropertyName("breakable_shatter")]
        public WorkspaceBreakableShatterEntry BreakableShatter { get; set; } = null;

        public static WorkspaceCustomModelEntry FromRiggingOptions(
            string relativeModelPath,
            string originalFileName,
            DeadlockPlayground.Importer.CustomModelAutoRigger.RiggingOptions o)
        {
            o ??= new DeadlockPlayground.Importer.CustomModelAutoRigger.RiggingOptions();
            var t = o.AlignedTransform;
            var entry = new WorkspaceCustomModelEntry
            {
                RelativeModelPath = relativeModelPath ?? "",
                OriginalFileName = originalFileName ?? "",
                SlotId = o.SlotId ?? "",
                AccessoryName = o.AccessoryName ?? "",
                Intent = (int)o.Intent,
                ExplicitReplacedTargets = o.ExplicitReplacedTargets != null ? new List<string>(o.ExplicitReplacedTargets) : new(),
                Method = (int)o.Method,
                Preset = (int)o.Preset,
                Mode = (int)o.Mode,
                RigidBoneName = o.RigidBoneName ?? "head",
                CustomArmAngleDeg = o.CustomArmAngleDeg,
                CustomArmForwardDeg = o.CustomArmForwardDeg,
                CustomElbowStraightenPct = o.CustomElbowStraightenPct,
                CustomLegSpreadDeg = o.CustomLegSpreadDeg,
                CustomReferencePoseRotations = o.CustomReferencePoseRotations != null && o.CustomReferencePoseRotations.Count > 0
                    ? o.CustomReferencePoseRotations.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.X, kv.Value.Y, kv.Value.Z, kv.Value.W })
                    : new Dictionary<string, float[]>(),
                CustomReferencePosePositions = o.CustomReferencePosePositions != null && o.CustomReferencePosePositions.Count > 0
                    ? o.CustomReferencePosePositions.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.X, kv.Value.Y, kv.Value.Z })
                    : new Dictionary<string, float[]>(),
                AutoSnapArmsToHero = o.AutoSnapArmsToHero,
                AutoSnapLegsToHero = o.AutoSnapLegsToHero,
                AutoSnapHeadToHero = o.AutoSnapHeadToHero,
                SmoothingIterations = o.SmoothingIterations,
                SearchRadius = o.SearchRadius,
                KNearest = o.KNearest,
                ExcludeClothHairBones = o.ExcludeClothHairBones,
                KeepFingersRigidOnHand = o.KeepFingersRigidOnHand,
                ClampLimbStretching = o.ClampLimbStretching,
                StabilizeNeckFloatingHead = o.StabilizeNeckFloatingHead,
                AutoCounterTwistWeights = o.AutoCounterTwistWeights,
                IncludeBakedOutlineShells = o.IncludeBakedOutlineShells,
                RootPosition = new[] { o.RootPosition.X, o.RootPosition.Y, o.RootPosition.Z },
                RootRotationDeg = new[] { o.RootRotationDeg.X, o.RootRotationDeg.Y, o.RootRotationDeg.Z },
                RootScale = o.RootScale,
                RootScaleXyz = new[] { o.RootScaleXYZ.X, o.RootScaleXYZ.Y, o.RootScaleXYZ.Z },
                FlipX = o.FlipX,
                FlipY = o.FlipY,
                FlipZ = o.FlipZ,
                OriginalMeshDeformEnabled = o.OriginalMeshDeformEnabled,
                OriginalMeshDeformTargetFilter = o.OriginalMeshDeformTargetFilter ?? "hair",
                OriginalMeshDeformBoneName = o.OriginalMeshDeformBoneName ?? "head",
                OriginalMeshDeformMode = (int)o.OriginalMeshDeformMode,
                OriginalMeshDeformStrength = o.OriginalMeshDeformStrength,
                OriginalMeshDeformRadius = o.OriginalMeshDeformRadius,
                OriginalMeshDeformHeightOffset = o.OriginalMeshDeformHeightOffset,
                AlignedTransformFloats = new[]
                {
                    t.Basis.X.X, t.Basis.X.Y, t.Basis.X.Z,
                    t.Basis.Y.X, t.Basis.Y.Y, t.Basis.Y.Z,
                    t.Basis.Z.X, t.Basis.Z.Y, t.Basis.Z.Z,
                    t.Origin.X, t.Origin.Y, t.Origin.Z
                },
                IncludedImportedSubmeshNames = o.IncludedImportedSubmeshNames != null ? new List<string>(o.IncludedImportedSubmeshNames) : new(),
                KeptOriginalSubmeshNames = o.KeptOriginalSubmeshNames != null ? new List<string>(o.KeptOriginalSubmeshNames) : new(),
                SubmeshAttachmentSockets = o.SubmeshAttachmentSockets != null ? new Dictionary<string, string>(o.SubmeshAttachmentSockets) : new(),
                SubmeshReplacementMap = o.SubmeshReplacementMap != null ? new Dictionary<string, string>(o.SubmeshReplacementMap) : new(),
                SubmeshSnapToSocket = o.SubmeshSnapToSocket != null ? new Dictionary<string, bool>(o.SubmeshSnapToSocket) : new(),
                SubmeshSocketScale = o.SubmeshSocketScale != null ? new Dictionary<string, float>(o.SubmeshSocketScale) : new(),
                SubmeshIsOutlineShell = o.SubmeshIsOutlineShell != null ? new Dictionary<string, bool>(o.SubmeshIsOutlineShell, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase),
                CustomBoneRemap = o.CustomBoneRemap != null ? new Dictionary<string, string>(o.CustomBoneRemap) : new(),
                AutoAlignHandOrientation = o.AutoAlignHandOrientation,
                LeftHandSnapOffsetDeg = new[] { o.LeftHandSnapOffsetDeg.X, o.LeftHandSnapOffsetDeg.Y, o.LeftHandSnapOffsetDeg.Z },
                RightHandSnapOffsetDeg = new[] { o.RightHandSnapOffsetDeg.X, o.RightHandSnapOffsetDeg.Y, o.RightHandSnapOffsetDeg.Z },
                LeftHandSnapScale = o.LeftHandSnapScale > 0.001f ? o.LeftHandSnapScale : 1.0f,
                RightHandSnapScale = o.RightHandSnapScale > 0.001f ? o.RightHandSnapScale : 1.0f,
                RigFamilyOverride = o.RigFamilyOverride.HasValue ? (int)o.RigFamilyOverride.Value : null,
                KeepUnweightedBones = o.KeepUnweightedBones,
                EnableCustomPhysics = o.EnableCustomPhysics,
                PreserveSourceClothingChains = o.PreserveSourceClothingChains,
                DisabledSourceBones = o.DisabledSourceBones != null && o.DisabledSourceBones.Count > 0 ? new List<string>(o.DisabledSourceBones) : null,
                AccessoryBoneMode = (int)o.AccessoryBoneMode,
                FingerMode = (int)o.FingerMode,
                GenerateFingerMetacarpals = o.GenerateFingerMetacarpals,
                GenerateWristTwist = o.GenerateWristTwist,
                BindSymmetry = o.BindSymmetry,
                FitSpine = o.FitSpine,
                ConformToSkeleton = o.ConformToSkeleton,
                LooseMeshesRigid = o.LooseMeshesRigid,
                ExtraTwistBones = o.ExtraTwistBones,
                PartialBodyRegion = (int)o.PartialRegion,
                PartialBodyEngine = (int)o.PartialEngine,
                PartialIncludeSpine = o.PartialIncludeSpine,
                PartialIncludeArms = o.PartialIncludeArms,
                PartialIncludeHands = o.PartialIncludeHands,
                PartialIncludeLegs = o.PartialIncludeLegs,
                PartialIncludeFeet = o.PartialIncludeFeet,
                PartialIncludeNeck = o.PartialIncludeNeck,
                PartialIncludeHead = o.PartialIncludeHead,
                ImportedMeshBottomFlare = o.ImportedMeshBottomFlare,
                ImportedMeshTopFlare = o.ImportedMeshTopFlare,
                ImportedMeshInflateMeters = o.ImportedMeshInflateMeters,
                PerMeshScaleXYZ = o.PerMeshScaleXYZ != null
                    ? o.PerMeshScaleXYZ.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.X, kv.Value.Y, kv.Value.Z })
                    : new(),
                PerMeshBottomFlare = o.PerMeshBottomFlare != null ? new Dictionary<string, float>(o.PerMeshBottomFlare) : new(),
                PerMeshTopFlare = o.PerMeshTopFlare != null ? new Dictionary<string, float>(o.PerMeshTopFlare) : new(),
                PerMeshInflateMeters = o.PerMeshInflateMeters != null ? new Dictionary<string, float>(o.PerMeshInflateMeters) : new(),
                CustomMaterialAlbedoOverrides = o.CustomMaterialAlbedoOverrides != null ? new Dictionary<string, string>(o.CustomMaterialAlbedoOverrides, StringComparer.OrdinalIgnoreCase) : new(),
                ExtraTextureSearchDirs = o.ExtraTextureSearchDirs != null ? new List<string>(o.ExtraTextureSearchDirs) : new(),
                TargetRigPrefix = o.TargetRigPrefix ?? "",
                IsAdditionalCharacterSlot = o.IsAdditionalCharacterSlot,
                ImportedMeshExpansionOps = o.ImportedMeshExpansionOps != null
                    ? o.ImportedMeshExpansionOps
                        .Where(op => op != null && !string.IsNullOrWhiteSpace(op.TargetSurfaceKey))
                        .Select(op => new WorkspaceMeshExpansionOpEntry
                        {
                            Kind = (int)op.Kind,
                            SurfaceKey = op.TargetSurfaceKey,
                            LoopIndex = op.LoopIndex,
                            Seed = op.HasSeedCentroid ? new[] { op.SeedCentroidLocal.X, op.SeedCentroidLocal.Y, op.SeedCentroidLocal.Z } : null,
                            Dir = op.Direction.LengthSquared() > 1e-8f ? new[] { op.Direction.X, op.Direction.Y, op.Direction.Z } : null,
                            Length = op.LengthMeters,
                            Segments = op.Segments,
                            Taper = op.TaperScale,
                            GraftTuck = op.GraftTuckMeters,
                            CopyWeights = op.CopyTargetBoneWeights
                        })
                        .ToList()
                    : new(),
                ManualBonePoseOffsets = o.ManualBonePoseOffsets != null
                    ? o.ManualBonePoseOffsets
                        .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null && !kv.Value.IsIdentity)
                        .ToDictionary(
                            kv => kv.Key,
                            kv => new WorkspaceManualBonePoseEntry
                            {
                                Pos = new[] { kv.Value.PositionOffset.X, kv.Value.PositionOffset.Y, kv.Value.PositionOffset.Z },
                                Rot = new[] { kv.Value.RotationDeg.X, kv.Value.RotationDeg.Y, kv.Value.RotationDeg.Z },
                                Propagate = kv.Value.PropagateToChildren
                            },
                            StringComparer.OrdinalIgnoreCase)
                    : new()
            };

            if (o.ImportedMeshSculptDeltas != null && o.ImportedMeshSculptDeltas.Count > 0)
            {
                foreach (var kv in o.ImportedMeshSculptDeltas)
                {
                    if (kv.Value == null || kv.Value.Count == 0) continue;
                    var idxArr = new int[kv.Value.Count];
                    var deltaArr = new float[kv.Value.Count * 3];
                    int k = 0;
                    foreach (var vkv in kv.Value)
                    {
                        idxArr[k] = vkv.Key;
                        deltaArr[k * 3 + 0] = vkv.Value.X;
                        deltaArr[k * 3 + 1] = vkv.Value.Y;
                        deltaArr[k * 3 + 2] = vkv.Value.Z;
                        k++;
                    }
                    entry.ImportedMeshSculptDeltas[kv.Key] = new WorkspaceHeroSculptEntry
                    {
                        VertexIndices = idxArr,
                        DeltasXyz = deltaArr
                    };
                }
            }

            if (o.BoneChains != null && o.BoneChains.Count > 0)
            {
                entry.BoneChains = new List<WorkspaceBoneChainEntry>();
                foreach (var c in o.BoneChains)
                {
                    if (c == null) continue;
                    entry.BoneChains.Add(new WorkspaceBoneChainEntry
                    {
                        ChainId = c.ChainId,
                        Name = c.Name,
                        Category = c.Category,
                        RootSourceBone = c.RootSourceBone,
                        SourceBoneNames = c.SourceBoneNames != null ? new List<string>(c.SourceBoneNames) : new(),
                        AnchorHeroBone = c.AnchorHeroBone,
                        Policy = (int)c.Policy,
                        Simulation = (int)c.Simulation,
                        PresetId = c.PresetId,
                        MacroLooseness = c.MacroLooseness,
                        MacroCollisionScale = c.MacroCollisionScale,
                        GoalTaperPower = c.GoalTaperPower,
                        StiffnessRoot = c.StiffnessRoot,
                        StiffnessTip = c.StiffnessTip,
                        Damping = c.Damping,
                        Gravity = c.Gravity,
                        CollisionRadiusTipInches = c.CollisionRadiusTipInches,
                        StrayRadiusInches = c.StrayRadiusInches,
                        TwistRelax = c.TwistRelax,
                        AngleLimitDeg = c.AngleLimitDeg,
                        PlanarizeBackBarrier = c.PlanarizeBackBarrier,
                        FloorCollision = c.FloorCollision,
                        AnchorFreeRotate = c.AnchorFreeRotate,
                        OpenSheet = c.OpenSheet,
                        ClothSubdivisionLevel = c.ClothSubdivisionLevel > 1 ? c.ClothSubdivisionLevel : null,
                        Friction = c.Friction,
                        EnableRibbonExtrude = c.EnableRibbonExtrude,
                        ExtrudeRadiusInches = c.ExtrudeRadiusInches,
                        ExtrudeForwardAxis = c.ExtrudeForwardAxis,
                        ExtrudeTwistDeg = c.ExtrudeTwistDeg,
                        IsSynthetic = c.IsSynthetic,
                        SlotId = c.SlotId,
                        TargetMeshName = c.TargetMeshName,
                        SyntheticOrigin = new[] { c.SyntheticOriginHeroSpace.X, c.SyntheticOriginHeroSpace.Y, c.SyntheticOriginHeroSpace.Z },
                        SyntheticDirection = new[] { c.SyntheticDirectionHeroSpace.X, c.SyntheticDirectionHeroSpace.Y, c.SyntheticDirectionHeroSpace.Z },
                        SyntheticLength = c.SyntheticLengthMeters,
                        SyntheticRadius = c.SyntheticInfluenceRadius,
                        SyntheticSegments = c.SyntheticSegmentCount,
                        SyntheticProtectCoreLimbs = c.SyntheticProtectCoreLimbs,
                        SyntheticJointPositions = c.SyntheticJointPositionsHeroSpace != null && c.SyntheticJointPositionsHeroSpace.Count > 0
                            ? c.SyntheticJointPositionsHeroSpace.Select(v => new[] { v.X, v.Y, v.Z }).ToList()
                            : null,
                        JointOverrides = (c.JointOverrides != null && c.JointOverrides.Count > 0)
                            ? c.JointOverrides.FindAll(j => j != null && j.HasAnyOverride).ConvertAll(j => new WorkspaceBoneJointOverrideEntry
                            {
                                BoneName = j.BoneName,
                                Simulate = j.Simulate,
                                GoalStrength = j.GoalStrength,
                                GoalDamping = j.GoalDamping,
                                CollisionRadiusInches = j.CollisionRadiusInches,
                                StrayRadiusInches = j.StrayRadiusInches
                            })
                            : null
                    });
                }
            }

            if (o.BodyCollisionCapsules != null && o.BodyCollisionCapsules.Count > 0)
            {
                entry.BodyCollisionCapsules = new List<WorkspaceBodyColliderEntry>();
                foreach (var cap in o.BodyCollisionCapsules)
                {
                    if (cap == null || string.IsNullOrWhiteSpace(cap.BoneName)) continue;
                    entry.BodyCollisionCapsules.Add(new WorkspaceBodyColliderEntry
                    {
                        BoneName = cap.BoneName,
                        DisplayName = cap.DisplayName,
                        P0 = new[] { cap.Point0Local.X, cap.Point0Local.Y, cap.Point0Local.Z },
                        R0 = cap.Radius0Meters,
                        P1 = new[] { cap.Point1Local.X, cap.Point1Local.Y, cap.Point1Local.Z },
                        R1 = cap.Radius1Meters,
                        RadiusScale = cap.RadiusScale,
                        Off = new[] { cap.LocalOffsetMeters.X, cap.LocalOffsetMeters.Y, cap.LocalOffsetMeters.Z },
                        Enabled = cap.Enabled,
                        IsUserEdited = cap.IsUserEdited
                    });
                }
            }

            if (o.FingerLandmarks != null && o.FingerLandmarks.Count > 0)
            {
                entry.FingerLandmarks = new Dictionary<string, float[]>();
                foreach (var kv in o.FingerLandmarks)
                    entry.FingerLandmarks[kv.Key] = new[] { kv.Value.X, kv.Value.Y, kv.Value.Z };
            }

            if (o.KeptOriginalPartTransforms != null && o.KeptOriginalPartTransforms.Count > 0)
            {
                entry.KeptOriginalPartTransforms = new Dictionary<string, WorkspaceKeptPartTransformEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in o.KeptOriginalPartTransforms)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null || kv.Value.IsIdentity) continue;
                    entry.KeptOriginalPartTransforms[kv.Key] = new WorkspaceKeptPartTransformEntry
                    {
                        Pos = new[] { kv.Value.PositionOffset.X, kv.Value.PositionOffset.Y, kv.Value.PositionOffset.Z },
                        Rot = new[] { kv.Value.RotationDeg.X, kv.Value.RotationDeg.Y, kv.Value.RotationDeg.Z },
                        Scale = kv.Value.Scale > 0.001f ? kv.Value.Scale : 1.0f
                    };
                }
            }
            if (o.OriginalMeshCutMasks != null && o.OriginalMeshCutMasks.Count > 0)
            {
                entry.OriginalMeshCutMasks = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in o.OriginalMeshCutMasks)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null && kv.Value.Length >= 2)
                        entry.OriginalMeshCutMasks[kv.Key] = (int[])kv.Value.Clone();
                }
            }
            if (o.ImportedMeshCutMasks != null && o.ImportedMeshCutMasks.Count > 0)
            {
                entry.ImportedMeshCutMasks = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in o.ImportedMeshCutMasks)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null && kv.Value.Length >= 2)
                        entry.ImportedMeshCutMasks[kv.Key] = (int[])kv.Value.Clone();
                }
            }

            if (o.SubmeshSocketOffsetPos != null)
            {
                foreach (var kv in o.SubmeshSocketOffsetPos)
                    entry.SubmeshSocketOffsetPos[kv.Key] = new[] { kv.Value.X, kv.Value.Y, kv.Value.Z };
            }
            if (o.SubmeshSocketOffsetRot != null)
            {
                foreach (var kv in o.SubmeshSocketOffsetRot)
                    entry.SubmeshSocketOffsetRot[kv.Key] = new[] { kv.Value.X, kv.Value.Y, kv.Value.Z };
            }
            if (o.LandmarkPins != null)
            {
                entry.LandmarkPins = new Dictionary<string, float[]>();
                foreach (var kv in o.LandmarkPins)
                    entry.LandmarkPins[kv.Key] = new[] { kv.Value.X, kv.Value.Y, kv.Value.Z };
            }
            if (o.ReferenceRig != null)
            {
                var rr = o.ReferenceRig;
                var rrEntry = new WorkspaceReferenceRigEntry
                {
                    SpineCount = rr.SpineCount,
                    HasNeck = rr.HasNeck,
                    HasClavicles = rr.HasClavicles,
                    HasToes = rr.HasToes,
                    FingerMode = (int)rr.FingerMode,
                    EnableThumb = rr.EnableThumb,
                    EnableIndex = rr.EnableIndex,
                    EnableMiddle = rr.EnableMiddle,
                    EnableRing = rr.EnableRing,
                    EnablePinky = rr.EnablePinky,
                    PhalanxCount = rr.PhalanxCount,
                    Joints = new Dictionary<string, float[]>(),
                    ClothChains = new List<WorkspaceReferenceClothChainEntry>()
                };
                if (rr.Joints != null)
                    foreach (var kv in rr.Joints)
                        rrEntry.Joints[kv.Key] = new[] { kv.Value.X, kv.Value.Y, kv.Value.Z };
                if (rr.ClothChains != null)
                    foreach (var cc in rr.ClothChains)
                        if (cc != null)
                            rrEntry.ClothChains.Add(new WorkspaceReferenceClothChainEntry
                            {
                                ChainId = cc.ChainId,
                                Name = cc.Name,
                                ParentBoneName = cc.ParentBoneName,
                                MirrorPairId = cc.MirrorPairId,
                                InfluenceRadius = cc.InfluenceRadius,
                                TargetMeshName = cc.TargetMeshName ?? "",
                                JointPositions = cc.JointPositions?.ConvertAll(p => new[] { p.X, p.Y, p.Z })
                            });
                entry.ReferenceRig = rrEntry;
            }
            if (o.CustomSkinWeightOverrides != null)
            {
                entry.CustomSkinWeightOverrides = new Dictionary<string, WorkspaceSkinWeightOverrideEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in o.CustomSkinWeightOverrides)
                {
                    if (kv.Value == null) continue;
                    entry.CustomSkinWeightOverrides[kv.Key] = new WorkspaceSkinWeightOverrideEntry
                    {
                        VertexCount = kv.Value.VertexCount,
                        BonePalette = kv.Value.BonePalette != null ? (string[])kv.Value.BonePalette.Clone() : Array.Empty<string>(),
                        PaletteIndices = kv.Value.PaletteIndices != null ? (int[])kv.Value.PaletteIndices.Clone() : Array.Empty<int>(),
                        Weights = kv.Value.Weights != null ? (float[])kv.Value.Weights.Clone() : Array.Empty<float>()
                    };
                }
            }
            if (o.OriginalMeshDeformSculpts != null && o.OriginalMeshDeformSculpts.Count > 0)
            {
                foreach (var kv in o.OriginalMeshDeformSculpts)
                {
                    if (kv.Value == null || kv.Value.Count == 0) continue;
                    var idxArr = new int[kv.Value.Count];
                    var deltaArr = new float[kv.Value.Count * 3];
                    int k = 0;
                    foreach (var vkv in kv.Value)
                    {
                        idxArr[k] = vkv.Key;
                        deltaArr[k * 3 + 0] = vkv.Value.X;
                        deltaArr[k * 3 + 1] = vkv.Value.Y;
                        deltaArr[k * 3 + 2] = vkv.Value.Z;
                        k++;
                    }
                    entry.OriginalMeshDeformSculpts[kv.Key] = new WorkspaceHeroSculptEntry
                    {
                        VertexIndices = idxArr,
                        DeltasXyz = deltaArr
                    };
                }
            }
            if (o.BreakableShatter != null)
            {
                entry.BreakableShatter = WorkspaceBreakableShatterEntry.FromConfig(o.BreakableShatter);
            }
            return entry;
        }

        public DeadlockPlayground.Importer.CustomModelAutoRigger.RiggingOptions ToRiggingOptions()
        {
            var o = new DeadlockPlayground.Importer.CustomModelAutoRigger.RiggingOptions
            {
                SlotId = SlotId ?? "",
                AccessoryName = AccessoryName ?? "",
                Intent = (DeadlockPlayground.Importer.CustomModelAutoRigger.AccessoryIntent)Intent,
                ExplicitReplacedTargets = ExplicitReplacedTargets != null ? new List<string>(ExplicitReplacedTargets) : new(),
                Method = (DeadlockPlayground.Importer.CustomModelAutoRigger.RiggingMethod)Method,
                Preset = (DeadlockPlayground.Importer.CustomModelAutoRigger.PosePreset)Preset,
                Mode = (DeadlockPlayground.Importer.CustomModelAutoRigger.ReplaceMode)Mode,
                RigidBoneName = RigidBoneName ?? "head",
                CustomArmAngleDeg = CustomArmAngleDeg,
                CustomArmForwardDeg = CustomArmForwardDeg,
                CustomElbowStraightenPct = CustomElbowStraightenPct,
                CustomLegSpreadDeg = CustomLegSpreadDeg,
                CustomReferencePoseRotations = CustomReferencePoseRotations != null && CustomReferencePoseRotations.Count > 0
                    ? CustomReferencePoseRotations
                        .Where(kv => kv.Value != null && kv.Value.Length >= 4)
                        .ToDictionary(kv => kv.Key, kv => new Quaternion(kv.Value[0], kv.Value[1], kv.Value[2], kv.Value[3]), StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, Quaternion>(StringComparer.OrdinalIgnoreCase),
                CustomReferencePosePositions = CustomReferencePosePositions != null && CustomReferencePosePositions.Count > 0
                    ? CustomReferencePosePositions
                        .Where(kv => kv.Value != null && kv.Value.Length >= 3)
                        .ToDictionary(kv => kv.Key, kv => new Vector3(kv.Value[0], kv.Value[1], kv.Value[2]), StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase),
                AutoSnapArmsToHero = AutoSnapArmsToHero,
                AutoSnapLegsToHero = AutoSnapLegsToHero,
                AutoSnapHeadToHero = AutoSnapHeadToHero,
                SmoothingIterations = SmoothingIterations,
                SearchRadius = SearchRadius,
                KNearest = KNearest,
                ExcludeClothHairBones = ExcludeClothHairBones,
                KeepFingersRigidOnHand = KeepFingersRigidOnHand,
                ClampLimbStretching = ClampLimbStretching,
                StabilizeNeckFloatingHead = StabilizeNeckFloatingHead,
                AutoCounterTwistWeights = AutoCounterTwistWeights,
                IncludeBakedOutlineShells = IncludeBakedOutlineShells,
                RootScale = RootScale > 0f ? RootScale : 1.0f,
                RootScaleXYZ = (RootScaleXyz != null && RootScaleXyz.Length == 3)
                    ? new Vector3(
                        RootScaleXyz[0] > 0.0001f ? RootScaleXyz[0] : 1f,
                        RootScaleXyz[1] > 0.0001f ? RootScaleXyz[1] : 1f,
                        RootScaleXyz[2] > 0.0001f ? RootScaleXyz[2] : 1f)
                    : Vector3.One,
                FlipX = FlipX,
                FlipY = FlipY,
                FlipZ = FlipZ,
                OriginalMeshDeformEnabled = OriginalMeshDeformEnabled,
                OriginalMeshDeformTargetFilter = string.IsNullOrWhiteSpace(OriginalMeshDeformTargetFilter) ? "hair" : OriginalMeshDeformTargetFilter,
                OriginalMeshDeformBoneName = string.IsNullOrWhiteSpace(OriginalMeshDeformBoneName) ? "head" : OriginalMeshDeformBoneName,
                OriginalMeshDeformMode = (DeadlockPlayground.Importer.CustomModelAutoRigger.HeroDeformMode)OriginalMeshDeformMode,
                OriginalMeshDeformStrength = OriginalMeshDeformStrength,
                OriginalMeshDeformRadius = OriginalMeshDeformRadius > 0.01f ? OriginalMeshDeformRadius : 0.24f,
                OriginalMeshDeformHeightOffset = OriginalMeshDeformHeightOffset,
                IncludedImportedSubmeshNames = IncludedImportedSubmeshNames != null ? new List<string>(IncludedImportedSubmeshNames) : new(),
                KeptOriginalSubmeshNames = KeptOriginalSubmeshNames != null ? new List<string>(KeptOriginalSubmeshNames) : new(),
                SubmeshAttachmentSockets = SubmeshAttachmentSockets != null ? new Dictionary<string, string>(SubmeshAttachmentSockets) : new(),
                SubmeshReplacementMap = SubmeshReplacementMap != null ? new Dictionary<string, string>(SubmeshReplacementMap) : new(),
                SubmeshSnapToSocket = SubmeshSnapToSocket != null ? new Dictionary<string, bool>(SubmeshSnapToSocket) : new(),
                SubmeshSocketScale = SubmeshSocketScale != null ? new Dictionary<string, float>(SubmeshSocketScale) : new(),
                SubmeshIsOutlineShell = SubmeshIsOutlineShell != null ? new Dictionary<string, bool>(SubmeshIsOutlineShell, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase),
                CustomBoneRemap = CustomBoneRemap != null ? new Dictionary<string, string>(CustomBoneRemap) : new(),
                AutoAlignHandOrientation = AutoAlignHandOrientation,
                LeftHandSnapScale = LeftHandSnapScale > 0.001f ? LeftHandSnapScale : 1.0f,
                RightHandSnapScale = RightHandSnapScale > 0.001f ? RightHandSnapScale : 1.0f
            };

            if (LeftHandSnapOffsetDeg != null && LeftHandSnapOffsetDeg.Length == 3)
                o.LeftHandSnapOffsetDeg = new Vector3(LeftHandSnapOffsetDeg[0], LeftHandSnapOffsetDeg[1], LeftHandSnapOffsetDeg[2]);
            if (RightHandSnapOffsetDeg != null && RightHandSnapOffsetDeg.Length == 3)
                o.RightHandSnapOffsetDeg = new Vector3(RightHandSnapOffsetDeg[0], RightHandSnapOffsetDeg[1], RightHandSnapOffsetDeg[2]);
            if (KeptOriginalPartTransforms != null && KeptOriginalPartTransforms.Count > 0)
            {
                o.KeptOriginalPartTransforms = new Dictionary<string, DeadlockPlayground.Importer.CustomModelAutoRigger.KeptHeroPartTransform>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in KeptOriginalPartTransforms)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
                    var xf = new DeadlockPlayground.Importer.CustomModelAutoRigger.KeptHeroPartTransform
                    {
                        PositionOffset = (kv.Value.Pos != null && kv.Value.Pos.Length == 3) ? new Vector3(kv.Value.Pos[0], kv.Value.Pos[1], kv.Value.Pos[2]) : Vector3.Zero,
                        RotationDeg = (kv.Value.Rot != null && kv.Value.Rot.Length == 3) ? new Vector3(kv.Value.Rot[0], kv.Value.Rot[1], kv.Value.Rot[2]) : Vector3.Zero,
                        Scale = kv.Value.Scale > 0.001f ? kv.Value.Scale : 1.0f
                    };
                    if (!xf.IsIdentity) o.KeptOriginalPartTransforms[kv.Key] = xf;
                }
            }
            if (OriginalMeshCutMasks != null && OriginalMeshCutMasks.Count > 0)
            {
                o.OriginalMeshCutMasks = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in OriginalMeshCutMasks)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null && kv.Value.Length >= 2)
                        o.OriginalMeshCutMasks[kv.Key] = (int[])kv.Value.Clone();
                }
            }
            if (ImportedMeshCutMasks != null && ImportedMeshCutMasks.Count > 0)
            {
                o.ImportedMeshCutMasks = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in ImportedMeshCutMasks)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null && kv.Value.Length >= 2)
                        o.ImportedMeshCutMasks[kv.Key] = (int[])kv.Value.Clone();
                }
            }

            if (RootPosition != null && RootPosition.Length == 3)
                o.RootPosition = new Vector3(RootPosition[0], RootPosition[1], RootPosition[2]);
            if (RootRotationDeg != null && RootRotationDeg.Length == 3)
                o.RootRotationDeg = new Vector3(RootRotationDeg[0], RootRotationDeg[1], RootRotationDeg[2]);
            if (AlignedTransformFloats != null && AlignedTransformFloats.Length == 12)
            {
                var basis = new Basis(
                    new Vector3(AlignedTransformFloats[0], AlignedTransformFloats[1], AlignedTransformFloats[2]),
                    new Vector3(AlignedTransformFloats[3], AlignedTransformFloats[4], AlignedTransformFloats[5]),
                    new Vector3(AlignedTransformFloats[6], AlignedTransformFloats[7], AlignedTransformFloats[8]));
                var orig = new Vector3(AlignedTransformFloats[9], AlignedTransformFloats[10], AlignedTransformFloats[11]);
                o.AlignedTransform = new Transform3D(basis, orig);
            }
            else if (o.RootPosition != Vector3.Zero || o.RootRotationDeg != Vector3.Zero || MathF.Abs(o.RootScale - 1f) > 1e-4f || o.RootScaleXYZ != Vector3.One)
            {
                Basis rb = Basis.FromEuler(
                    new Vector3(Mathf.DegToRad(o.RootRotationDeg.X), Mathf.DegToRad(o.RootRotationDeg.Y), Mathf.DegToRad(o.RootRotationDeg.Z)),
                    EulerOrder.Yxz);
                Basis sb = Basis.FromScale(o.RootScaleXYZ * o.RootScale);
                o.AlignedTransform = new Transform3D(rb * sb, o.RootPosition);
            }
            if (SubmeshSocketOffsetPos != null)
            {
                foreach (var kv in SubmeshSocketOffsetPos)
                    if (kv.Value != null && kv.Value.Length == 3)
                        o.SubmeshSocketOffsetPos[kv.Key] = new Vector3(kv.Value[0], kv.Value[1], kv.Value[2]);
            }
            if (SubmeshSocketOffsetRot != null)
            {
                foreach (var kv in SubmeshSocketOffsetRot)
                    if (kv.Value != null && kv.Value.Length == 3)
                        o.SubmeshSocketOffsetRot[kv.Key] = new Vector3(kv.Value[0], kv.Value[1], kv.Value[2]);
            }
            if (LandmarkPins != null)
            {
                o.LandmarkPins = new Dictionary<string, Vector3>();
                foreach (var kv in LandmarkPins)
                    if (kv.Value != null && kv.Value.Length == 3)
                        o.LandmarkPins[kv.Key] = new Vector3(kv.Value[0], kv.Value[1], kv.Value[2]);
            }
            if (ReferenceRig != null)
            {
                var rr = new DeadlockPlayground.Importer.ReferenceRigDef
                {
                    SpineCount = Math.Clamp(ReferenceRig.SpineCount, 1, 4),
                    HasNeck = ReferenceRig.HasNeck,
                    HasClavicles = ReferenceRig.HasClavicles,
                    HasToes = ReferenceRig.HasToes,
                    FingerMode = (DeadlockPlayground.Importer.ReferenceFingerRigMode)ReferenceRig.FingerMode,
                    EnableThumb = ReferenceRig.EnableThumb,
                    EnableIndex = ReferenceRig.EnableIndex,
                    EnableMiddle = ReferenceRig.EnableMiddle,
                    EnableRing = ReferenceRig.EnableRing,
                    EnablePinky = ReferenceRig.EnablePinky,
                    PhalanxCount = Math.Clamp(ReferenceRig.PhalanxCount, 2, 3)
                };
                if (ReferenceRig.Joints != null)
                    foreach (var kv in ReferenceRig.Joints)
                        if (kv.Value != null && kv.Value.Length == 3)
                            rr.Joints[kv.Key] = new Vector3(kv.Value[0], kv.Value[1], kv.Value[2]);
                if (ReferenceRig.ClothChains != null)
                {
                    foreach (var cc in ReferenceRig.ClothChains)
                    {
                        if (cc == null) continue;
                        var pts = new List<Vector3>();
                        if (cc.JointPositions != null)
                            foreach (var arr in cc.JointPositions)
                                if (arr != null && arr.Length == 3) pts.Add(new Vector3(arr[0], arr[1], arr[2]));
                        rr.ClothChains.Add(new DeadlockPlayground.Importer.ReferenceClothChainDef
                        {
                            ChainId = cc.ChainId ?? "",
                            Name = cc.Name ?? "cloth_chain",
                            ParentBoneName = cc.ParentBoneName ?? "spine_3",
                            MirrorPairId = cc.MirrorPairId ?? "",
                            InfluenceRadius = cc.InfluenceRadius > 0.005f ? cc.InfluenceRadius : 0.08f,
                            TargetMeshName = cc.TargetMeshName ?? "",
                            JointPositions = pts
                        });
                    }
                }
                o.ReferenceRig = rr;
            }
            if (CustomSkinWeightOverrides != null)
            {
                o.CustomSkinWeightOverrides = new Dictionary<string, DeadlockPlayground.Importer.CustomModelAutoRigger.SkinWeightOverride>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in CustomSkinWeightOverrides)
                {
                    if (kv.Value == null) continue;
                    o.CustomSkinWeightOverrides[kv.Key] = new DeadlockPlayground.Importer.CustomModelAutoRigger.SkinWeightOverride
                    {
                        VertexCount = kv.Value.VertexCount,
                        BonePalette = kv.Value.BonePalette != null ? (string[])kv.Value.BonePalette.Clone() : Array.Empty<string>(),
                        PaletteIndices = kv.Value.PaletteIndices != null ? (int[])kv.Value.PaletteIndices.Clone() : Array.Empty<int>(),
                        Weights = kv.Value.Weights != null ? (float[])kv.Value.Weights.Clone() : Array.Empty<float>()
                    };
                }
            }
            if (OriginalMeshDeformSculpts != null && OriginalMeshDeformSculpts.Count > 0)
            {
                o.OriginalMeshDeformSculpts ??= new Dictionary<string, Dictionary<int, Vector3>>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in OriginalMeshDeformSculpts)
                {
                    if (kv.Value?.VertexIndices == null || kv.Value.DeltasXyz == null) continue;
                    int count = Math.Min(kv.Value.VertexIndices.Length, kv.Value.DeltasXyz.Length / 3);
                    if (count <= 0) continue;
                    var map = new Dictionary<int, Vector3>(count);
                    for (int k = 0; k < count; k++)
                    {
                        map[kv.Value.VertexIndices[k]] = new Vector3(
                            kv.Value.DeltasXyz[k * 3 + 0],
                            kv.Value.DeltasXyz[k * 3 + 1],
                            kv.Value.DeltasXyz[k * 3 + 2]);
                    }
                    o.OriginalMeshDeformSculpts[kv.Key] = map;
                }
            }
            if (RigFamilyOverride.HasValue)
                o.RigFamilyOverride = (DeadlockPlayground.Importer.RigFamily)RigFamilyOverride.Value;
            o.KeepUnweightedBones = KeepUnweightedBones;
            o.EnableCustomPhysics = EnableCustomPhysics;
            o.PreserveSourceClothingChains = PreserveSourceClothingChains;
            if (DisabledSourceBones != null)
            {
                foreach (var b in DisabledSourceBones)
                    if (!string.IsNullOrWhiteSpace(b)) o.DisabledSourceBones.Add(b);
            }
            if (BoneChains != null)
            {
                foreach (var ce in BoneChains)
                {
                    if (ce == null) continue;
                    o.BoneChains.Add(new DeadlockPlayground.Importer.BoneChainDef
                    {
                        ChainId = ce.ChainId ?? "",
                        Name = ce.Name ?? "",
                        Category = ce.Category ?? "Clothing & Hair",
                        RootSourceBone = ce.RootSourceBone ?? "",
                        SourceBoneNames = ce.SourceBoneNames != null ? new List<string>(ce.SourceBoneNames) : new(),
                        AnchorHeroBone = ce.AnchorHeroBone ?? "spine_3",
                        Policy = (DeadlockPlayground.Importer.ChainPolicy)ce.Policy,
                        Simulation = (DeadlockPlayground.Importer.SimulationKind)ce.Simulation,
                        PresetId = string.IsNullOrWhiteSpace(ce.PresetId) ? DeadlockPlayground.Importer.PhysicsPresetCatalog.CustomId : ce.PresetId,
                        MacroLooseness = ce.MacroLooseness ?? 0.50f,
                        MacroCollisionScale = ce.MacroCollisionScale ?? 1.0f,
                        GoalTaperPower = ce.GoalTaperPower ?? 1.85f,
                        StiffnessRoot = ce.StiffnessRoot,
                        StiffnessTip = ce.StiffnessTip,
                        Damping = ce.Damping,
                        Gravity = ce.Gravity,
                        CollisionRadiusTipInches = ce.CollisionRadiusTipInches > 0.1f ? ce.CollisionRadiusTipInches : 2.4f,
                        StrayRadiusInches = (ce.StrayRadiusInches < 0f) ? -1.0f : (ce.StrayRadiusInches > 0.2f ? ce.StrayRadiusInches : -1.0f),
                        TwistRelax = ce.TwistRelax >= 0f ? ce.TwistRelax : 1.0f,
                        AngleLimitDeg = ce.AngleLimitDeg > 1f ? ce.AngleLimitDeg : 35.0f,
                        PlanarizeBackBarrier = ce.PlanarizeBackBarrier ?? false,
                        FloorCollision = ce.FloorCollision ?? false,
                        AnchorFreeRotate = ce.AnchorFreeRotate ?? false,
                        OpenSheet = ce.OpenSheet ?? true,
                        ClothSubdivisionLevel = Math.Clamp(ce.ClothSubdivisionLevel ?? 1, 1, 3),
                        Friction = ce.Friction ?? 0.15f,
                        EnableRibbonExtrude = ce.EnableRibbonExtrude ?? false,
                        ExtrudeRadiusInches = ce.ExtrudeRadiusInches ?? 1.0f,
                        ExtrudeForwardAxis = ce.ExtrudeForwardAxis ?? 0,
                        ExtrudeTwistDeg = ce.ExtrudeTwistDeg ?? 0.0f,
                        IsSynthetic = ce.IsSynthetic,
                        SlotId = ce.SlotId ?? "",
                        TargetMeshName = ce.TargetMeshName ?? "",
                        SyntheticOriginHeroSpace = (ce.SyntheticOrigin != null && ce.SyntheticOrigin.Length == 3)
                            ? new Vector3(ce.SyntheticOrigin[0], ce.SyntheticOrigin[1], ce.SyntheticOrigin[2])
                            : Vector3.Zero,
                        SyntheticDirectionHeroSpace = (ce.SyntheticDirection != null && ce.SyntheticDirection.Length == 3)
                            ? new Vector3(ce.SyntheticDirection[0], ce.SyntheticDirection[1], ce.SyntheticDirection[2])
                            : new Vector3(0, -1, 0),
                        SyntheticLengthMeters = ce.SyntheticLength > 0.01f ? ce.SyntheticLength : 0.45f,
                        SyntheticInfluenceRadius = ce.SyntheticRadius > 0.01f ? ce.SyntheticRadius : 0.14f,
                        SyntheticSegmentCount = ce.SyntheticSegments > 0 ? ce.SyntheticSegments : 4,
                        SyntheticProtectCoreLimbs = ce.SyntheticProtectCoreLimbs,
                        SyntheticJointPositionsHeroSpace = ce.SyntheticJointPositions != null
                            ? ce.SyntheticJointPositions.Where(a => a != null && a.Length == 3).Select(a => new Vector3(a[0], a[1], a[2])).ToList()
                            : new List<Vector3>(),
                        JointOverrides = (ce.JointOverrides != null && ce.JointOverrides.Count > 0)
                            ? ce.JointOverrides.FindAll(j => j != null).ConvertAll(j => new DeadlockPlayground.Importer.BoneJointOverride
                            {
                                BoneName = j.BoneName ?? "",
                                Simulate = j.Simulate,
                                GoalStrength = j.GoalStrength,
                                GoalDamping = j.GoalDamping,
                                CollisionRadiusInches = j.CollisionRadiusInches,
                                StrayRadiusInches = j.StrayRadiusInches
                            })
                            : new List<DeadlockPlayground.Importer.BoneJointOverride>()
                    });
                }
            }
            o.AccessoryBoneMode = (DeadlockPlayground.Importer.AccessoryBoneMode)AccessoryBoneMode;
            o.FingerMode = (DeadlockPlayground.Importer.FingerRigMode)FingerMode;
            o.GenerateFingerMetacarpals = GenerateFingerMetacarpals;
            o.GenerateWristTwist = GenerateWristTwist;
            o.BindSymmetry = BindSymmetry;
            o.FitSpine = FitSpine;
            o.ConformToSkeleton = ConformToSkeleton;
            o.LooseMeshesRigid = LooseMeshesRigid;
            o.ExtraTwistBones = ExtraTwistBones;
            o.PartialRegion = (DeadlockPlayground.Importer.CustomModelAutoRigger.PartialBodyRegion)PartialBodyRegion;
            o.PartialEngine = (DeadlockPlayground.Importer.CustomModelAutoRigger.PartialBodyEngine)PartialBodyEngine;
            o.PartialIncludeSpine = PartialIncludeSpine;
            o.PartialIncludeArms = PartialIncludeArms;
            o.PartialIncludeHands = PartialIncludeHands;
            o.PartialIncludeLegs = PartialIncludeLegs;
            o.PartialIncludeFeet = PartialIncludeFeet;
            o.PartialIncludeNeck = PartialIncludeNeck;
            o.PartialIncludeHead = PartialIncludeHead;
            o.ImportedMeshBottomFlare = ImportedMeshBottomFlare;
            o.ImportedMeshTopFlare = ImportedMeshTopFlare;
            o.ImportedMeshInflateMeters = ImportedMeshInflateMeters;
            if (PerMeshScaleXYZ != null && PerMeshScaleXYZ.Count > 0)
            {
                o.PerMeshScaleXYZ = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
                foreach (var (k, arr) in PerMeshScaleXYZ)
                    if (arr != null && arr.Length >= 3)
                        o.PerMeshScaleXYZ[k] = new Vector3(arr[0], arr[1], arr[2]);
            }
            if (PerMeshBottomFlare != null && PerMeshBottomFlare.Count > 0)
                o.PerMeshBottomFlare = new Dictionary<string, float>(PerMeshBottomFlare, StringComparer.OrdinalIgnoreCase);
            if (PerMeshTopFlare != null && PerMeshTopFlare.Count > 0)
                o.PerMeshTopFlare = new Dictionary<string, float>(PerMeshTopFlare, StringComparer.OrdinalIgnoreCase);
            if (PerMeshInflateMeters != null && PerMeshInflateMeters.Count > 0)
                o.PerMeshInflateMeters = new Dictionary<string, float>(PerMeshInflateMeters, StringComparer.OrdinalIgnoreCase);
            if (ImportedMeshSculptDeltas != null && ImportedMeshSculptDeltas.Count > 0)
            {
                o.ImportedMeshSculptDeltas = new Dictionary<string, Dictionary<int, Vector3>>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in ImportedMeshSculptDeltas)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value?.VertexIndices == null || kv.Value.DeltasXyz == null) continue;
                    int count = Math.Min(kv.Value.VertexIndices.Length, kv.Value.DeltasXyz.Length / 3);
                    if (count <= 0) continue;
                    var map = new Dictionary<int, Vector3>(count);
                    for (int k = 0; k < count; k++)
                    {
                        map[kv.Value.VertexIndices[k]] = new Vector3(
                            kv.Value.DeltasXyz[k * 3 + 0],
                            kv.Value.DeltasXyz[k * 3 + 1],
                            kv.Value.DeltasXyz[k * 3 + 2]);
                    }
                    o.ImportedMeshSculptDeltas[kv.Key] = map;
                }
            }
            if (CustomMaterialAlbedoOverrides != null && CustomMaterialAlbedoOverrides.Count > 0)
            {
                o.CustomMaterialAlbedoOverrides = new Dictionary<string, string>(CustomMaterialAlbedoOverrides, StringComparer.OrdinalIgnoreCase);
            }
            if (ExtraTextureSearchDirs != null && ExtraTextureSearchDirs.Count > 0)
            {
                o.ExtraTextureSearchDirs = new List<string>(ExtraTextureSearchDirs);
            }
            o.TargetRigPrefix = TargetRigPrefix ?? "";
            o.IsAdditionalCharacterSlot = IsAdditionalCharacterSlot;
            if (ImportedMeshExpansionOps != null && ImportedMeshExpansionOps.Count > 0)
            {
                o.ImportedMeshExpansionOps = new List<DeadlockPlayground.Importer.MeshExpansionOp>();
                foreach (var entryOp in ImportedMeshExpansionOps)
                {
                    if (entryOp == null || string.IsNullOrWhiteSpace(entryOp.SurfaceKey)) continue;
                    o.ImportedMeshExpansionOps.Add(new DeadlockPlayground.Importer.MeshExpansionOp
                    {
                        Kind = (DeadlockPlayground.Importer.MeshExpansionOpKind)entryOp.Kind,
                        TargetSurfaceKey = entryOp.SurfaceKey,
                        LoopIndex = entryOp.LoopIndex,
                        HasSeedCentroid = entryOp.Seed is { Length: >= 3 },
                        SeedCentroidLocal = entryOp.Seed is { Length: >= 3 }
                            ? new Vector3(entryOp.Seed[0], entryOp.Seed[1], entryOp.Seed[2])
                            : Vector3.Zero,
                        Direction = entryOp.Dir is { Length: >= 3 }
                            ? new Vector3(entryOp.Dir[0], entryOp.Dir[1], entryOp.Dir[2])
                            : Vector3.Zero,
                        LengthMeters = entryOp.Length > 0.001f ? entryOp.Length : 0.08f,
                        Segments = Math.Clamp(entryOp.Segments, 1, 6),
                        TaperScale = entryOp.Taper > 0.05f ? entryOp.Taper : 1.0f,
                        GraftTuckMeters = entryOp.GraftTuck,
                        CopyTargetBoneWeights = entryOp.CopyWeights
                    });
                }
            }
            if (ManualBonePoseOffsets != null && ManualBonePoseOffsets.Count > 0)
            {
                o.ManualBonePoseOffsets = new Dictionary<string, DeadlockPlayground.Importer.CustomModelAutoRigger.ManualBonePoseOffset>(StringComparer.OrdinalIgnoreCase);
                foreach (var (bk, bv) in ManualBonePoseOffsets)
                {
                    if (string.IsNullOrWhiteSpace(bk) || bv == null) continue;
                    var off = new DeadlockPlayground.Importer.CustomModelAutoRigger.ManualBonePoseOffset
                    {
                        PositionOffset = bv.Pos is { Length: >= 3 } ? new Vector3(bv.Pos[0], bv.Pos[1], bv.Pos[2]) : Vector3.Zero,
                        RotationDeg = bv.Rot is { Length: >= 3 } ? new Vector3(bv.Rot[0], bv.Rot[1], bv.Rot[2]) : Vector3.Zero,
                        PropagateToChildren = bv.Propagate
                    };
                    if (!off.IsIdentity) o.ManualBonePoseOffsets[bk] = off;
                }
            }
            if (BodyCollisionCapsules != null)
            {
                foreach (var cap in BodyCollisionCapsules)
                {
                    if (cap == null || string.IsNullOrWhiteSpace(cap.BoneName)) continue;
                    o.BodyCollisionCapsules.Add(new DeadlockPlayground.Importer.BodyCollisionCapsuleDef
                    {
                        BoneName = cap.BoneName,
                        DisplayName = cap.DisplayName ?? cap.BoneName,
                        Point0Local = cap.P0 is { Length: >= 3 } ? new Vector3(cap.P0[0], cap.P0[1], cap.P0[2]) : Vector3.Zero,
                        Radius0Meters = cap.R0 > 0.005f ? cap.R0 : 0.10f,
                        Point1Local = cap.P1 is { Length: >= 3 } ? new Vector3(cap.P1[0], cap.P1[1], cap.P1[2]) : Vector3.Zero,
                        Radius1Meters = cap.R1 > 0.005f ? cap.R1 : 0.10f,
                        RadiusScale = cap.RadiusScale > 0.01f ? cap.RadiusScale : 1.0f,
                        LocalOffsetMeters = cap.Off is { Length: >= 3 } ? new Vector3(cap.Off[0], cap.Off[1], cap.Off[2]) : Vector3.Zero,
                        Enabled = cap.Enabled,
                        IsUserEdited = cap.IsUserEdited
                    });
                }
            }
            if (FingerLandmarks != null)
            {
                o.FingerLandmarks = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in FingerLandmarks)
                    if (kv.Value != null && kv.Value.Length == 3)
                        o.FingerLandmarks[kv.Key] = new Vector3(kv.Value[0], kv.Value[1], kv.Value[2]);
            }
            if (BreakableShatter != null)
            {
                o.BreakableShatter = BreakableShatter.ToConfig();
            }
            return o;
        }
    }

    public class WorkspaceBreakableShatterEntry
    {
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
        [JsonPropertyName("pattern")] public int Pattern { get; set; } = 0;
        [JsonPropertyName("random_seed")] public int RandomSeed { get; set; } = 1337;
        [JsonPropertyName("jitter")] public float Jitter { get; set; } = 0.35f;
        [JsonPropertyName("clean_plane_clip")] public bool CleanPlaneClip { get; set; } = true;
        [JsonPropertyName("cap_cut_faces")] public bool CapCutFaces { get; set; } = true;
        [JsonPropertyName("custom_seed_positions")] public List<float[]> CustomSeedPositions { get; set; } = new();
        [JsonPropertyName("island_piece_overrides")] public Dictionary<string, int> IslandPieceOverrides { get; set; } = new();
        [JsonPropertyName("custom_piece_model_paths")] public Dictionary<int, string> CustomPieceModelPaths { get; set; } = new();
        [JsonPropertyName("hidden_piece_indices")] public List<int> HiddenPieceIndices { get; set; } = new();

        public static WorkspaceBreakableShatterEntry FromConfig(DeadlockPlayground.Importer.BreakableShatterConfig cfg)
        {
            if (cfg == null) return null;
            return new WorkspaceBreakableShatterEntry
            {
                Enabled = cfg.Enabled,
                Pattern = (int)cfg.Pattern,
                RandomSeed = cfg.RandomSeed,
                Jitter = cfg.Jitter,
                CleanPlaneClip = cfg.CleanPlaneClip,
                CapCutFaces = cfg.CapCutFaces,
                CustomSeedPositions = cfg.CustomSeedPositions != null
                    ? cfg.CustomSeedPositions.Select(v => new[] { v.X, v.Y, v.Z }).ToList()
                    : new List<float[]>(),
                IslandPieceOverrides = cfg.IslandPieceOverrides != null
                    ? new Dictionary<string, int>(cfg.IslandPieceOverrides, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                CustomPieceModelPaths = cfg.CustomPieceModelPaths != null
                    ? new Dictionary<int, string>(cfg.CustomPieceModelPaths)
                    : new Dictionary<int, string>(),
                HiddenPieceIndices = cfg.HiddenPieceIndices != null
                    ? cfg.HiddenPieceIndices.OrderBy(x => x).ToList()
                    : new List<int>()
            };
        }

        public DeadlockPlayground.Importer.BreakableShatterConfig ToConfig()
        {
            var cfg = new DeadlockPlayground.Importer.BreakableShatterConfig
            {
                Enabled = Enabled,
                Pattern = Enum.IsDefined(typeof(DeadlockPlayground.Importer.BreakableShatterPattern), Pattern)
                    ? (DeadlockPlayground.Importer.BreakableShatterPattern)Pattern
                    : DeadlockPlayground.Importer.BreakableShatterPattern.Voronoi,
                RandomSeed = RandomSeed,
                Jitter = Mathf.Clamp(Jitter, 0f, 1f),
                CleanPlaneClip = CleanPlaneClip,
                CapCutFaces = CapCutFaces
            };
            if (CustomSeedPositions != null)
            {
                foreach (var arr in CustomSeedPositions)
                    if (arr is { Length: >= 3 })
                        cfg.CustomSeedPositions.Add(new Vector3(arr[0], arr[1], arr[2]));
            }
            if (IslandPieceOverrides != null)
            {
                foreach (var kv in IslandPieceOverrides)
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                        cfg.IslandPieceOverrides[kv.Key] = kv.Value;
            }
            if (CustomPieceModelPaths != null)
            {
                string sessDir = ModWorkspaceSession.Instance?.SessionDir;
                foreach (var kv in CustomPieceModelPaths)
                {
                    if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                    string resolved = kv.Value;
                    if (!Path.IsPathRooted(resolved) && !string.IsNullOrEmpty(sessDir))
                    {
                        string candidate = Path.Combine(sessDir, resolved.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(candidate))
                            resolved = candidate;
                    }
                    cfg.CustomPieceModelPaths[kv.Key] = resolved;
                }
            }
            if (HiddenPieceIndices != null)
            {
                foreach (int idx in HiddenPieceIndices)
                    cfg.HiddenPieceIndices.Add(idx);
            }
            return cfg;
        }
    }

    public class WorkspaceBoneChainEntry
    {
        [JsonPropertyName("chain_id")] public string ChainId { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("category")] public string Category { get; set; } = "Clothing & Hair";
        [JsonPropertyName("root_source_bone")] public string RootSourceBone { get; set; } = "";
        [JsonPropertyName("source_bones")] public List<string> SourceBoneNames { get; set; } = new();
        [JsonPropertyName("anchor_hero_bone")] public string AnchorHeroBone { get; set; } = "spine_3";
        [JsonPropertyName("policy")] public int Policy { get; set; } = 0;
        [JsonPropertyName("simulation")] public int Simulation { get; set; } = 0;
        [JsonPropertyName("preset_id")] public string PresetId { get; set; }
        [JsonPropertyName("macro_looseness")] public float? MacroLooseness { get; set; }
        [JsonPropertyName("macro_collision_scale")] public float? MacroCollisionScale { get; set; }
        [JsonPropertyName("goal_taper_power")] public float? GoalTaperPower { get; set; }
        [JsonPropertyName("stiffness_root")] public float StiffnessRoot { get; set; } = 0.80f;
        [JsonPropertyName("stiffness_tip")] public float StiffnessTip { get; set; } = 0.25f;
        [JsonPropertyName("damping")] public float Damping { get; set; } = 0.35f;
        [JsonPropertyName("gravity")] public float Gravity { get; set; } = 1.0f;
        [JsonPropertyName("col_radius_tip")] public float CollisionRadiusTipInches { get; set; } = 2.4f;
        [JsonPropertyName("stray_radius")] public float StrayRadiusInches { get; set; } = 12.0f;
        [JsonPropertyName("twist_relax")] public float TwistRelax { get; set; } = 1.0f;
        [JsonPropertyName("angle_limit_deg")] public float AngleLimitDeg { get; set; } = 35.0f;
        [JsonPropertyName("planarize_back")] public bool? PlanarizeBackBarrier { get; set; }
        [JsonPropertyName("floor_collision")] public bool? FloorCollision { get; set; }
        [JsonPropertyName("anchor_free_rotate")] public bool? AnchorFreeRotate { get; set; }
        [JsonPropertyName("open_sheet")] public bool? OpenSheet { get; set; }
        [JsonPropertyName("cloth_subdivision")] public int? ClothSubdivisionLevel { get; set; }
        [JsonPropertyName("friction")] public float? Friction { get; set; }
        [JsonPropertyName("enable_ribbon_extrude")] public bool? EnableRibbonExtrude { get; set; }
        [JsonPropertyName("extrude_radius")] public float? ExtrudeRadiusInches { get; set; }
        [JsonPropertyName("extrude_axis")] public int? ExtrudeForwardAxis { get; set; }
        [JsonPropertyName("extrude_twist")] public float? ExtrudeTwistDeg { get; set; }
        [JsonPropertyName("is_synthetic")] public bool IsSynthetic { get; set; } = false;
        [JsonPropertyName("slot_id")] public string SlotId { get; set; } = "";
        [JsonPropertyName("target_mesh")] public string TargetMeshName { get; set; } = "";
        [JsonPropertyName("synthetic_origin")] public float[] SyntheticOrigin { get; set; }
        [JsonPropertyName("synthetic_direction")] public float[] SyntheticDirection { get; set; }
        [JsonPropertyName("synthetic_length")] public float SyntheticLength { get; set; } = 0.45f;
        [JsonPropertyName("synthetic_radius")] public float SyntheticRadius { get; set; } = 0.14f;
        [JsonPropertyName("synthetic_segments")] public int SyntheticSegments { get; set; } = 4;
        [JsonPropertyName("synthetic_protect_core_limbs")] public bool SyntheticProtectCoreLimbs { get; set; } = true;
        [JsonPropertyName("synthetic_joint_positions")] public List<float[]> SyntheticJointPositions { get; set; }
        [JsonPropertyName("joint_overrides")] public List<WorkspaceBoneJointOverrideEntry> JointOverrides { get; set; }
    }

    public sealed class WorkspaceReferenceClothChainEntry
    {
        [JsonPropertyName("chain_id")] public string ChainId { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("parent_bone")] public string ParentBoneName { get; set; }
        [JsonPropertyName("mirror_pair_id")] public string MirrorPairId { get; set; }
        [JsonPropertyName("influence_radius")] public float InfluenceRadius { get; set; } = 0.08f;
        [JsonPropertyName("target_mesh")] public string TargetMeshName { get; set; } = "";
        [JsonPropertyName("joints")] public List<float[]> JointPositions { get; set; }
    }

    public sealed class WorkspaceReferenceRigEntry
    {
        [JsonPropertyName("spine_count")] public int SpineCount { get; set; } = 4;
        [JsonPropertyName("has_neck")] public bool HasNeck { get; set; } = true;
        [JsonPropertyName("has_clavicles")] public bool HasClavicles { get; set; } = true;
        [JsonPropertyName("has_toes")] public bool HasToes { get; set; } = false;
        [JsonPropertyName("finger_mode")] public int FingerMode { get; set; } = 0;
        [JsonPropertyName("enable_thumb")] public bool EnableThumb { get; set; } = true;
        [JsonPropertyName("enable_index")] public bool EnableIndex { get; set; } = true;
        [JsonPropertyName("enable_middle")] public bool EnableMiddle { get; set; } = true;
        [JsonPropertyName("enable_ring")] public bool EnableRing { get; set; } = true;
        [JsonPropertyName("enable_pinky")] public bool EnablePinky { get; set; } = true;
        [JsonPropertyName("phalanx_count")] public int PhalanxCount { get; set; } = 3;
        [JsonPropertyName("joints")] public Dictionary<string, float[]> Joints { get; set; }
        [JsonPropertyName("cloth_chains")] public List<WorkspaceReferenceClothChainEntry> ClothChains { get; set; }
    }

    public class WorkspaceBoneJointOverrideEntry
    {
        [JsonPropertyName("bone_name")] public string BoneName { get; set; } = "";
        [JsonPropertyName("simulate")] public bool? Simulate { get; set; }
        [JsonPropertyName("goal_strength")] public float? GoalStrength { get; set; }
        [JsonPropertyName("goal_damping")] public float? GoalDamping { get; set; }
        [JsonPropertyName("col_radius")] public float? CollisionRadiusInches { get; set; }
        [JsonPropertyName("stray_radius")] public float? StrayRadiusInches { get; set; }
    }

    public class WorkspaceBodyColliderEntry
    {
        [JsonPropertyName("bone")] public string BoneName { get; set; } = "";
        [JsonPropertyName("label")] public string DisplayName { get; set; } = "";
        [JsonPropertyName("p0")] public float[] P0 { get; set; }
        [JsonPropertyName("r0")] public float R0 { get; set; } = 0.10f;
        [JsonPropertyName("p1")] public float[] P1 { get; set; }
        [JsonPropertyName("r1")] public float R1 { get; set; } = 0.10f;
        [JsonPropertyName("scale")] public float RadiusScale { get; set; } = 1.0f;
        [JsonPropertyName("off")] public float[] Off { get; set; }
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
        [JsonPropertyName("edited")] public bool IsUserEdited { get; set; }
    }

    public class WorkspaceAssetEntry
    {
        [JsonPropertyName("vpk_path")]
        public string VpkPath { get; set; } = "";

        [JsonPropertyName("category")]
        public string Category { get; set; } = "CharacterModel"; // CharacterModel, ExtraModel, ParticleVFX

        [JsonPropertyName("display_name")]
        public string DisplayName { get; set; } = "";

        [JsonPropertyName("owner_asset_path")]
        public string OwnerAssetPath { get; set; } = "";

        [JsonPropertyName("materials")]
        public List<WorkspaceMaterialEntry> Materials { get; set; } = new();

        [JsonPropertyName("particle_overrides_file")]
        public string ParticleOverridesFile { get; set; } = "";

        [JsonPropertyName("modified_textures")]
        public Dictionary<string, string> ModifiedTextures { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonPropertyName("animations")]
        public List<WorkspaceAnimationEntry> Animations { get; set; } = new();
    }

    public class WorkspaceAnimationEntry
    {
        [JsonPropertyName("anim_name")]
        public string AnimName { get; set; } = "";

        [JsonPropertyName("clean_name")]
        public string CleanName { get; set; } = "";

        [JsonPropertyName("relative_json_path")]
        public string RelativeJsonPath { get; set; } = "";

        [JsonPropertyName("relative_vnmclip_path")]
        public string RelativeVnmclipPath { get; set; } = "";

        [JsonPropertyName("target_vpk_path")]
        public string TargetVpkPath { get; set; } = "";

        [JsonPropertyName("fps")]
        public float Fps { get; set; } = 30f;

        [JsonPropertyName("duration")]
        public float Duration { get; set; } = 1f;

        [JsonPropertyName("is_looping")]
        public bool IsLooping { get; set; } = true;

        [JsonPropertyName("is_additive")]
        public bool IsAdditive { get; set; } = false;

        [JsonPropertyName("clip_patcher_version")]
        public int ClipPatcherVersion { get; set; } = 0;
    }

    public class WorkspaceAnimationTrackData
    {
        [JsonPropertyName("path")]
        public string Path { get; set; } = "";

        [JsonPropertyName("type")]
        public string Type { get; set; } = "";

        [JsonPropertyName("times")]
        public List<double> Times { get; set; } = new();

        [JsonPropertyName("values")]
        public List<float[]> Values { get; set; } = new();
    }

    public class WorkspaceAnimationFileModel
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("fps")]
        public float Fps { get; set; } = 30f;

        [JsonPropertyName("length")]
        public double Length { get; set; } = 1.0;

        [JsonPropertyName("loop_mode")]
        public string LoopMode { get; set; } = "Linear";

        [JsonPropertyName("is_additive")]
        public bool IsAdditive { get; set; } = false;

        [JsonPropertyName("tracks")]
        public List<WorkspaceAnimationTrackData> Tracks { get; set; } = new();
    }

   public class WorkspaceMaterialEntry
    {
        [JsonPropertyName("material_path")]
        public string MaterialPath { get; set; } = "";

        [JsonPropertyName("display_name")]
        public string DisplayName { get; set; } = "";

        [JsonPropertyName("textures")]
        public Dictionary<string, string> Textures { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonPropertyName("texture_channels")]
        public Dictionary<string, string> TextureChannels { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonPropertyName("active_layer_index")]
        public int ActiveLayerIndex { get; set; } = 0;

        [JsonPropertyName("width")]
        public int Width { get; set; } = 2048;

        [JsonPropertyName("height")]
        public int Height { get; set; } = 2048;

        [JsonPropertyName("layers")]
        public List<WorkspaceLayerEntry> Layers { get; set; } = new();

        [JsonPropertyName("channel_layers")]
        public Dictionary<string, List<WorkspaceLayerEntry>> ChannelLayers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonPropertyName("channel_active_layer_indices")]
        public Dictionary<string, int> ChannelActiveLayerIndices { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonPropertyName("base_texture_png_rel_path")]
        public string BaseTexturePngRelPath { get; set; } = "";

        [JsonPropertyName("has_base_texture_edits")]
        public bool HasBaseTextureEdits { get; set; } = false;

        [JsonPropertyName("has_base_alpha_edits")]
        public bool HasBaseAlphaEdits { get; set; } = false;

        [JsonPropertyName("enable_alpha_transparency")]
        public bool EnableAlphaTransparency { get; set; } = false;

        [JsonPropertyName("alpha_mode_override")]
        public string AlphaModeOverride { get; set; } = "";

        [JsonPropertyName("param_overrides")]
        public WorkspaceMaterialParamOverrides ParamOverrides { get; set; } = null;
    }

    public class WorkspaceMaterialParamOverrides
    {
        [JsonPropertyName("color_tint_rgb")]
        public float[] ColorTintRgb { get; set; } = null;

        [JsonPropertyName("vertex_color_strength")]
        public float? VertexColorStrength { get; set; } = null;

        [JsonPropertyName("self_illum_tint_rgb")]
        public float[] SelfIllumTintRgb { get; set; } = null;

        [JsonPropertyName("self_illum_scale")]
        public float? SelfIllumScale { get; set; } = null;

        [JsonPropertyName("self_illum_albedo_factor")]
        public float? SelfIllumAlbedoFactor { get; set; } = null;

        [JsonPropertyName("albedo_contrast")]
        public float? AlbedoContrast { get; set; } = null;

        [JsonPropertyName("albedo_saturation")]
        public float? AlbedoSaturation { get; set; } = null;

        [JsonPropertyName("albedo_brightness")]
        public float? AlbedoBrightness { get; set; } = null;

        public bool HasAnyOverride()
        {
            return (ColorTintRgb != null && ColorTintRgb.Length >= 3) ||
                   VertexColorStrength.HasValue ||
                   (SelfIllumTintRgb != null && SelfIllumTintRgb.Length >= 3) ||
                   SelfIllumScale.HasValue ||
                   SelfIllumAlbedoFactor.HasValue ||
                   AlbedoContrast.HasValue ||
                   AlbedoSaturation.HasValue ||
                   AlbedoBrightness.HasValue;
        }
    }

    public class WorkspaceLayerEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "Paint Layer 1";

        [JsonPropertyName("opacity")]
        public float Opacity { get; set; } = 1.0f;

        [JsonPropertyName("visible")]
        public bool Visible { get; set; } = true;

        [JsonPropertyName("blend_mode")]
        public int BlendMode { get; set; } = 0;

        [JsonPropertyName("locked")]
        public bool Locked { get; set; } = false;

        [JsonPropertyName("layer_png_rel_path")]
        public string LayerPngRelPath { get; set; } = "";
    }

    public class WorkspaceParticleOverrides
    {
        [JsonPropertyName("vpcf_path")]
        public string VpcfPath { get; set; } = "";

        [JsonPropertyName("constant_color_rgba")]
        public float[] ConstantColorRgba { get; set; } = new float[] { 1f, 1f, 1f, 1f };

        [JsonPropertyName("radius_scale")]
        public float RadiusScale { get; set; } = 1.0f;

        [JsonPropertyName("alpha_scale")]
        public float AlphaScale { get; set; } = 1.0f;

        [JsonPropertyName("emitters")]
        public Dictionary<string, EmitterOverrideData> Emitters { get; set; } = new();
    }

    public class EmitterOverrideData
    {
        [JsonPropertyName("child_vpcf_path")]
        public string ChildVpcfPath { get; set; } = "";

        [JsonPropertyName("visible")]
        public bool Visible { get; set; } = true;

        [JsonPropertyName("tint_color_rgba")]
        public float[] TintColorRgba { get; set; } = new float[] { 1f, 1f, 1f, 1f };

        [JsonPropertyName("has_random_color")]
        public bool HasRandomColor { get; set; } = false;

        [JsonPropertyName("color_min_rgb")]
        public float[] ColorMinRgb { get; set; } = null;

        [JsonPropertyName("color_max_rgb")]
        public float[] ColorMaxRgb { get; set; } = null;

        [JsonPropertyName("has_color_fade")]
        public bool HasColorFade { get; set; } = false;

        [JsonPropertyName("color_fade_rgb")]
        public float[] ColorFadeRgb { get; set; } = null;

        [JsonPropertyName("size_scale")]
        public float SizeScale { get; set; } = 1.0f;

        [JsonPropertyName("alpha_scale")]
        public float AlphaScale { get; set; } = 1.0f;
    }

    /// <summary>
    /// Centralized singleton service that manages disk-backed staging (user://workspace_session/)
    /// across multiple heroes, models, and particle systems.
    /// Keeps heavy texture buffers out of RAM when switching assets.
    /// </summary>
    public class ModWorkspaceSession
    {
        private static ModWorkspaceSession _instance;
        public static ModWorkspaceSession Instance => _instance ??= new ModWorkspaceSession();

        public string SessionDir { get; private set; }
        public string TexturesDir { get; private set; }
        public string ParticlesDir { get; private set; }
        public string AnimationsDir { get; private set; }
        public string CustomModelsDir { get; private set; }
        public string ManifestPath { get; private set; }

        public WorkspaceManifest Manifest { get; private set; } = new();
        public bool HasUnsavedChanges { get; set; } = false;

        private readonly Dictionary<string, Image> _stagedImagesInMemory = new(StringComparer.OrdinalIgnoreCase);

        public event Action OnWorkspaceChanged;
        public event Action<string, string> OnAssetDiscarded; // (heroId, vpkPath)
        public event Action<string, string> OnAnimationDiscarded; // (heroId, cleanName)
        public event Action OnWorkspaceCleared;

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private ModWorkspaceSession()
        {
            Initialize();
        }

        public void Initialize()
        {
            try
            {
                SessionDir = ProjectSettings.GlobalizePath("user://workspace_session");
                TexturesDir = Path.Combine(SessionDir, "textures");
                ParticlesDir = Path.Combine(SessionDir, "particles");
                AnimationsDir = Path.Combine(SessionDir, "animations");
                CustomModelsDir = Path.Combine(SessionDir, "custom_models");
                ManifestPath = Path.Combine(SessionDir, "session_manifest.json");

                Directory.CreateDirectory(SessionDir);
                Directory.CreateDirectory(TexturesDir);
                Directory.CreateDirectory(ParticlesDir);
                Directory.CreateDirectory(AnimationsDir);
                Directory.CreateDirectory(CustomModelsDir);

                if (File.Exists(ManifestPath))
                {
                    string json = File.ReadAllText(ManifestPath);
                    Manifest = JsonSerializer.Deserialize<WorkspaceManifest>(json, JsonOpts) ?? new WorkspaceManifest();
                    PruneGhostEntries();
                }
                else
                {
                    Manifest = new WorkspaceManifest();
                    SaveManifest();
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Initialization error: {ex.Message}");
                Manifest = new WorkspaceManifest();
            }
        }

        public void PruneGhostEntries()
        {
            if (Manifest?.Heroes == null) return;

            bool changed = false;
            var emptyHeroes = new List<string>();

            foreach (var (heroId, heroEntry) in Manifest.Heroes)
            {
                var emptyAssets = new List<WorkspaceAssetEntry>();
                foreach (var asset in heroEntry.Assets)
                {
                    if (asset.Animations != null && asset.Animations.Count > 0)
                    {
                        var ghostAnims = asset.Animations.Where(a =>
                        {
                            bool hasJson = !string.IsNullOrEmpty(a.RelativeJsonPath) && File.Exists(Path.Combine(SessionDir, a.RelativeJsonPath));
                            bool hasClip = !string.IsNullOrEmpty(a.RelativeVnmclipPath) && File.Exists(Path.Combine(SessionDir, a.RelativeVnmclipPath));
                            return !hasJson && !hasClip;
                        }).ToList();

                        foreach (var ga in ghostAnims)
                        {
                            asset.Animations.Remove(ga);
                            changed = true;
                        }
                    }

                    if (asset.Materials.Count == 0 &&
                        asset.ModifiedTextures.Count == 0 &&
                        (asset.Animations == null || asset.Animations.Count == 0) &&
                        string.IsNullOrEmpty(asset.ParticleOverridesFile))
                    {
                        emptyAssets.Add(asset);
                        changed = true;
                    }
                }

                foreach (var ea in emptyAssets)
                {
                    heroEntry.Assets.Remove(ea);
                }

                if (heroEntry.CustomModel != null)
                {
                    bool hasModelFile = !string.IsNullOrEmpty(heroEntry.CustomModel.RelativeModelPath) &&
                                        File.Exists(Path.Combine(SessionDir, heroEntry.CustomModel.RelativeModelPath));
                    if (!hasModelFile)
                    {
                        heroEntry.CustomModel = null;
                        changed = true;
                    }
                }

                if (heroEntry.Accessories != null && heroEntry.Accessories.Count > 0)
                {
                    int removedAcc = heroEntry.Accessories.RemoveAll(acc =>
                        acc?.ModelConfig == null ||
                        string.IsNullOrEmpty(acc.ModelConfig.RelativeModelPath) ||
                        !File.Exists(Path.Combine(SessionDir, acc.ModelConfig.RelativeModelPath)));
                    if (removedAcc > 0)
                        changed = true;
                }

                bool hasAccessories = heroEntry.Accessories != null && heroEntry.Accessories.Count > 0;
                if (heroEntry.Assets.Count == 0 && heroEntry.CustomModel == null && !hasAccessories)
                {
                    emptyHeroes.Add(heroId);
                    changed = true;
                }
            }

            foreach (var eh in emptyHeroes)
            {
                Manifest.Heroes.Remove(eh);
            }

            if (changed)
            {
                SaveManifest();
            }
        }

        public void SaveManifest()
        {
            try
            {
                Directory.CreateDirectory(SessionDir);
                string json = JsonSerializer.Serialize(Manifest, JsonOpts);
                string tmpPath = ManifestPath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, ManifestPath, overwrite: true);
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Failed to save manifest: {ex.Message}");
            }
        }

        public void CleanupTempSession()
        {
            try
            {
                Manifest = new WorkspaceManifest();
                _stagedImagesInMemory.Clear();
                HasUnsavedChanges = false;

                if (Directory.Exists(SessionDir))
                {
                    try
                    {
                        Directory.Delete(SessionDir, true);
                    }
                    catch (Exception delEx)
                    {
                        GD.PrintErr($"[ModWorkspaceSession] Non-fatal directory delete lock during cleanup: {delEx.Message}");
                        try
                        {
                            if (Directory.Exists(TexturesDir))
                            {
                                foreach (var f in Directory.GetFiles(TexturesDir))
                                {
                                    try { File.Delete(f); } catch { }
                                }
                            }
                        }
                        catch { }
                    }
                }

                Initialize();
                SaveManifest();
                OnWorkspaceChanged?.Invoke();
                OnWorkspaceCleared?.Invoke();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Error cleaning session: {ex.Message}");
            }
        }

        public void ClearSession() => CleanupTempSession();

        public string BundledModsDir => Path.Combine(SessionDir, "bundled_mods");

        /// <summary>
        /// Resolves the best available external mod VPK path for a workspace hero.
        /// Prefers a VPK bundled inside the .dpp session (portable across machines and immune to pakXX slot collisions),
        /// falling back to the original local SourceAddonVpkPath if present on disk.
        /// </summary>
        public string ResolveSourceAddonVpkPath(WorkspaceHeroEntry heroEntry)
        {
            if (heroEntry == null) return "";
            if (!string.IsNullOrWhiteSpace(heroEntry.BundledAddonVpkRelPath))
            {
                string bundledFull = Path.Combine(
                    SessionDir,
                    heroEntry.BundledAddonVpkRelPath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(bundledFull))
                    return bundledFull;
            }
            if (!string.IsNullOrWhiteSpace(heroEntry.SourceAddonVpkPath) && File.Exists(heroEntry.SourceAddonVpkPath))
            {
                return heroEntry.SourceAddonVpkPath;
            }
            return "";
        }

        public string ResolveSourceAddonVpkPath(string heroId)
        {
            if (string.IsNullOrWhiteSpace(heroId) || Manifest?.Heroes == null) return "";
            return Manifest.Heroes.TryGetValue(heroId, out var heroEntry)
                ? ResolveSourceAddonVpkPath(heroEntry)
                : "";
        }

        public List<(string HeroId, string DisplayName, string VpkPath, long SizeBytes)> GetExternalModsAvailableToBundle(
            string fallbackActiveHeroId = null,
            string fallbackActiveHeroDisplayName = null,
            string fallbackActiveAddonVpkPath = null)
        {
            var results = new List<(string HeroId, string DisplayName, string VpkPath, long SizeBytes)>();
            var seenHeroes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (Manifest?.Heroes != null)
            {
                foreach (var hero in Manifest.Heroes.Values)
                {
                    if (hero == null || string.IsNullOrWhiteSpace(hero.HeroId)) continue;
                    string resolved = ResolveSourceAddonVpkPath(hero);
                    if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
                    {
                        long size = ComputeVpkSetSizeBytes(resolved);
                        results.Add((hero.HeroId, string.IsNullOrWhiteSpace(hero.DisplayName) ? hero.HeroId : hero.DisplayName, resolved, size));
                        seenHeroes.Add(hero.HeroId);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(fallbackActiveHeroId) &&
                !seenHeroes.Contains(fallbackActiveHeroId) &&
                !string.IsNullOrWhiteSpace(fallbackActiveAddonVpkPath) &&
                File.Exists(fallbackActiveAddonVpkPath))
            {
                long size = ComputeVpkSetSizeBytes(fallbackActiveAddonVpkPath);
                results.Add((fallbackActiveHeroId,
                    string.IsNullOrWhiteSpace(fallbackActiveHeroDisplayName) ? fallbackActiveHeroId : fallbackActiveHeroDisplayName,
                    fallbackActiveAddonVpkPath,
                    size));
            }

            return results;
        }

        private static long ComputeVpkSetSizeBytes(string vpkPath)
        {
            long total = 0;
            try
            {
                if (File.Exists(vpkPath)) total += new FileInfo(vpkPath).Length;
                foreach (string companion in EnumerateCompanionVpkArchives(vpkPath))
                {
                    if (File.Exists(companion)) total += new FileInfo(companion).Length;
                }
            }
            catch { }
            return total;
        }

        private static IEnumerable<string> EnumerateCompanionVpkArchives(string dirVpkPath)
        {
            if (string.IsNullOrWhiteSpace(dirVpkPath) || !dirVpkPath.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase))
                yield break;
            string dir = Path.GetDirectoryName(dirVpkPath);
            string fileName = Path.GetFileName(dirVpkPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) yield break;
            string prefix = fileName[..^"_dir.vpk".Length];
            for (int i = 0; i < 999; i++)
            {
                string partPath = Path.Combine(dir, $"{prefix}_{i:D3}.vpk");
                if (!File.Exists(partPath)) break;
                yield return partPath;
            }
        }

        public void RegisterHeroSourceAddonVpk(string heroId, string heroDisplayName, string addonVpkPath)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(addonVpkPath)) return;
            if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry))
            {
                heroEntry = new WorkspaceHeroEntry
                {
                    HeroId = heroId,
                    DisplayName = !string.IsNullOrEmpty(heroDisplayName) ? heroDisplayName : heroId,
                    SourceAddonVpkPath = addonVpkPath
                };
                Manifest.Heroes[heroId] = heroEntry;
            }
            else
            {
                heroEntry.SourceAddonVpkPath = addonVpkPath;
            }
            SaveManifest();
        }

        /// <summary>
        /// Clears staged material/texture edits and source-addon tracking for a hero so a newly selected
        /// Addon VPK always loads cleanly without inheriting previous vanilla or mod textures.
        /// </summary>
        public void ClearHeroMaterialEdits(string heroId)
        {
            if (string.IsNullOrWhiteSpace(heroId)) return;
            if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry) || heroEntry == null) return;

            bool changed = false;
            if (!string.IsNullOrEmpty(heroEntry.SourceAddonVpkPath) || !string.IsNullOrEmpty(heroEntry.BundledAddonVpkRelPath))
            {
                heroEntry.SourceAddonVpkPath = "";
                heroEntry.BundledAddonVpkRelPath = "";
                changed = true;
            }

            for (int i = heroEntry.Assets.Count - 1; i >= 0; i--)
            {
                var asset = heroEntry.Assets[i];
                if (asset == null || string.Equals(asset.Category, "ParticleVFX", StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var kv in asset.ModifiedTextures)
                {
                    string key = kv.Key ?? "";
                    _stagedImagesInMemory.Remove(key.Replace('\\', '/').Trim().ToLowerInvariant());
                    string fileName = Path.GetFileNameWithoutExtension(kv.Value ?? "");
                    if (!string.IsNullOrEmpty(fileName))
                        _stagedImagesInMemory.Remove((fileName + ".png").ToLowerInvariant());

                    if (!string.IsNullOrEmpty(kv.Value))
                    {
                        string diskPath = Path.Combine(SessionDir, kv.Value.Replace('/', Path.DirectorySeparatorChar));
                        try { if (File.Exists(diskPath)) File.Delete(diskPath); } catch { }
                    }
                }

                foreach (var mat in asset.Materials)
                {
                    if (mat == null) continue;
                    if (!string.IsNullOrEmpty(mat.BaseTexturePngRelPath))
                    {
                        string diskPath = Path.Combine(SessionDir, mat.BaseTexturePngRelPath.Replace('/', Path.DirectorySeparatorChar));
                        try { if (File.Exists(diskPath)) File.Delete(diskPath); } catch { }
                    }
                    foreach (var le in mat.Layers)
                    {
                        if (le == null || string.IsNullOrEmpty(le.LayerPngRelPath)) continue;
                        string diskPath = Path.Combine(SessionDir, le.LayerPngRelPath.Replace('/', Path.DirectorySeparatorChar));
                        try { if (File.Exists(diskPath)) File.Delete(diskPath); } catch { }
                    }
                    if (mat.ChannelLayers != null)
                    {
                        foreach (var chList in mat.ChannelLayers.Values)
                        {
                            foreach (var le in chList)
                            {
                                if (le == null || string.IsNullOrEmpty(le.LayerPngRelPath)) continue;
                                string diskPath = Path.Combine(SessionDir, le.LayerPngRelPath.Replace('/', Path.DirectorySeparatorChar));
                                try { if (File.Exists(diskPath)) File.Delete(diskPath); } catch { }
                            }
                        }
                    }
                }

                heroEntry.Assets.RemoveAt(i);
                changed = true;
            }

            if (changed)
            {
                SaveManifest();
                GD.Print($"[ModWorkspaceSession] Cleared staged material edits for '{heroId}' for clean mod loading.");
            }
        }

        public WorkspaceParticleOverrides GetParticleOverrides(string vpcfPath) => GetStagedParticleOverrides(vpcfPath);

        public string SanitizePathToFileName(string vpkPath, string extension = ".png")
        {
            if (string.IsNullOrWhiteSpace(vpkPath)) return "texture" + extension;
            string clean = vpkPath.Replace('\\', '_').Replace('/', '_').Replace(':', '_').Replace('.', '_');
            return clean + extension;
        }

        public void StageTexture(
            string heroId,
            string heroDisplayName,
            string assetCategory,
            string ownerAssetPath,
            string materialPath,
            string materialDisplayName,
            string vtexPath,
            Image image)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(vtexPath) || image == null || image.IsEmpty()) return;

            try
            {
                if (assetCategory == "ParticleVFX" && !string.IsNullOrEmpty(ownerAssetPath))
                {
                    string existingHero = GetParticleOwnerHeroId(ownerAssetPath);
                    if (!string.IsNullOrEmpty(existingHero))
                    {
                        heroId = existingHero;
                        if (Manifest.Heroes.TryGetValue(existingHero, out var eh))
                        {
                            heroDisplayName = eh.DisplayName;
                        }
                    }
                }

                Directory.CreateDirectory(TexturesDir);

                string fileName = SanitizePathToFileName(vtexPath, ".png");
                string diskPath = Path.Combine(TexturesDir, fileName);
                string relPath = Path.Combine("textures", fileName).Replace('\\', '/');

                var imageCopy = (Image)image.Duplicate();

                // Synchronously cache in memory on main thread to prevent race conditions on fast hero switches
                string normKey = vtexPath.Replace('\\', '/').Trim().ToLowerInvariant();
                _stagedImagesInMemory[normKey] = (Image)imageCopy.Duplicate();
                _stagedImagesInMemory[fileName.ToLowerInvariant()] = (Image)imageCopy.Duplicate();

                Task.Run(() =>
                {
                    try
                    {
                        var err = imageCopy.SavePng(diskPath);
                        if (err != Error.Ok)
                        {
                            GD.PrintErr($"[ModWorkspaceSession] Failed to save PNG to {diskPath}: {err}");
                        }
                    }
                    catch (Exception ex)
                    {
                        GD.PrintErr($"[ModWorkspaceSession] Background PNG save error: {ex.Message}");
                    }
                });

                // Ensure hero entry
                if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry))
                {
                    heroEntry = new WorkspaceHeroEntry
                    {
                        HeroId = heroId,
                        DisplayName = !string.IsNullOrEmpty(heroDisplayName) ? heroDisplayName : heroId
                    };
                    Manifest.Heroes[heroId] = heroEntry;
                }
                PopulateEnvironmentTargetMetadata(heroEntry, ownerAssetPath);

                // Ensure asset entry
                string assetVpkPath = !string.IsNullOrEmpty(ownerAssetPath) ? ownerAssetPath : materialPath;
                var assetEntry = heroEntry.Assets.FirstOrDefault(a => string.Equals(a.VpkPath, assetVpkPath, StringComparison.OrdinalIgnoreCase));
                if (assetEntry == null)
                {
                    assetEntry = new WorkspaceAssetEntry
                    {
                        VpkPath = assetVpkPath,
                        Category = assetCategory,
                        DisplayName = !string.IsNullOrEmpty(ownerAssetPath) ? Path.GetFileNameWithoutExtension(ownerAssetPath) : materialDisplayName,
                        OwnerAssetPath = ownerAssetPath
                    };
                    heroEntry.Assets.Add(assetEntry);
                }

                assetEntry.ModifiedTextures[vtexPath] = relPath;

                // Ensure material entry
                if (!string.IsNullOrEmpty(materialPath))
                {
                    var matEntry = assetEntry.Materials.FirstOrDefault(m => string.Equals(m.MaterialPath, materialPath, StringComparison.OrdinalIgnoreCase));
                    if (matEntry == null)
                    {
                        matEntry = new WorkspaceMaterialEntry
                        {
                            MaterialPath = materialPath,
                            DisplayName = !string.IsNullOrEmpty(materialDisplayName) ? materialDisplayName : Path.GetFileName(materialPath)
                        };
                        assetEntry.Materials.Add(matEntry);
                    }
                    matEntry.Textures[vtexPath] = relPath;
                }

                Manifest.LastActiveHeroId = heroId;
                Manifest.LastActiveAssetType = assetCategory;
                Manifest.LastActiveAssetPath = assetVpkPath;

                SaveManifest();
                HasUnsavedChanges = true;
                OnWorkspaceChanged?.Invoke();

                GD.Print($"[ModWorkspaceSession] Staged texture '{vtexPath}' for hero '{heroId}' to disk ({relPath})");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Error staging texture: {ex.Message}");
            }
        }

        public void RegisterPendingModifiedTexture(
            string heroId,
            string heroDisplayName,
            string assetCategory,
            string ownerAssetPath,
            string materialPath,
            string materialDisplayName,
            string vtexPath)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(vtexPath)) return;

            try
            {
                string fileName = SanitizePathToFileName(vtexPath, ".png");
                string relPath = Path.Combine("textures", fileName).Replace('\\', '/');

                // Ensure hero entry
                if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry))
                {
                    heroEntry = new WorkspaceHeroEntry
                    {
                        HeroId = heroId,
                        DisplayName = !string.IsNullOrEmpty(heroDisplayName) ? heroDisplayName : heroId
                    };
                    Manifest.Heroes[heroId] = heroEntry;
                }
                PopulateEnvironmentTargetMetadata(heroEntry, ownerAssetPath);

                // Ensure asset entry
                string assetVpkPath = !string.IsNullOrEmpty(ownerAssetPath) ? ownerAssetPath : materialPath;
                var assetEntry = heroEntry.Assets.FirstOrDefault(a => string.Equals(a.VpkPath, assetVpkPath, StringComparison.OrdinalIgnoreCase));
                if (assetEntry == null)
                {
                    assetEntry = new WorkspaceAssetEntry
                    {
                        VpkPath = assetVpkPath,
                        Category = assetCategory,
                        DisplayName = !string.IsNullOrEmpty(ownerAssetPath) ? Path.GetFileNameWithoutExtension(ownerAssetPath) : materialDisplayName,
                        OwnerAssetPath = ownerAssetPath
                    };
                    heroEntry.Assets.Add(assetEntry);
                }

                bool isNew = !assetEntry.ModifiedTextures.ContainsKey(vtexPath);
                assetEntry.ModifiedTextures[vtexPath] = relPath;

                // Ensure material entry
                if (!string.IsNullOrEmpty(materialPath))
                {
                    var matEntry = assetEntry.Materials.FirstOrDefault(m => string.Equals(m.MaterialPath, materialPath, StringComparison.OrdinalIgnoreCase));
                    if (matEntry == null)
                    {
                        matEntry = new WorkspaceMaterialEntry
                        {
                            MaterialPath = materialPath,
                            DisplayName = !string.IsNullOrEmpty(materialDisplayName) ? materialDisplayName : Path.GetFileName(materialPath)
                        };
                        assetEntry.Materials.Add(matEntry);
                        isNew = true;
                    }
                    if (!matEntry.Textures.ContainsKey(vtexPath))
                    {
                        matEntry.Textures[vtexPath] = relPath;
                        isNew = true;
                    }
                }

                Manifest.LastActiveHeroId = heroId;
                Manifest.LastActiveAssetType = assetCategory;
                Manifest.LastActiveAssetPath = assetVpkPath;
                HasUnsavedChanges = true;

               if (isNew)
                {
                    HasUnsavedChanges = true;
                    SaveManifest();
                    OnWorkspaceChanged?.Invoke();
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Error registering pending texture: {ex.Message}");
            }
        }

        public void StageParticleOverrides(
            string heroId,
            string heroDisplayName,
            string vpcfPath,
            string vpcfDisplayName,
            WorkspaceParticleOverrides overrides,
            Dictionary<string, Image> modifiedTextures = null)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(vpcfPath) || overrides == null) return;

            try
            {
                // Preserve original particle owner if this particle is already tracked under an existing hero
                string existingHeroId = GetParticleOwnerHeroId(vpcfPath);
                if (!string.IsNullOrEmpty(existingHeroId))
                {
                    heroId = existingHeroId;
                    if (Manifest.Heroes.TryGetValue(existingHeroId, out var existingHero))
                    {
                        heroDisplayName = existingHero.DisplayName;
                    }
                }

                Directory.CreateDirectory(ParticlesDir);

                string fileName = SanitizePathToFileName(vpcfPath, "_overrides.json");
                string diskPath = Path.Combine(ParticlesDir, fileName);
                string relPath = Path.Combine("particles", fileName).Replace('\\', '/');

                string json = JsonSerializer.Serialize(overrides, JsonOpts);
                File.WriteAllText(diskPath, json);

                if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry))
                {
                    heroEntry = new WorkspaceHeroEntry
                    {
                        HeroId = heroId,
                        DisplayName = !string.IsNullOrEmpty(heroDisplayName) ? heroDisplayName : heroId
                    };
                    Manifest.Heroes[heroId] = heroEntry;
                }

                var assetEntry = heroEntry.Assets.FirstOrDefault(a => string.Equals(a.VpkPath, vpcfPath, StringComparison.OrdinalIgnoreCase));
                if (assetEntry == null)
                {
                    assetEntry = new WorkspaceAssetEntry
                    {
                        VpkPath = vpcfPath,
                        Category = "ParticleVFX",
                        DisplayName = !string.IsNullOrEmpty(vpcfDisplayName) ? vpcfDisplayName : Path.GetFileName(vpcfPath),
                        OwnerAssetPath = vpcfPath
                    };
                    heroEntry.Assets.Add(assetEntry);
                }

                assetEntry.ParticleOverridesFile = relPath;

                if (modifiedTextures != null)
                {
                    foreach (var (texPath, img) in modifiedTextures)
                    {
                        if (img != null && !img.IsEmpty())
                        {
                            string texFile = SanitizePathToFileName(texPath, ".png");
                            string texDisk = Path.Combine(TexturesDir, texFile);
                            string texRel = Path.Combine("textures", texFile).Replace('\\', '/');
                            var imgCopy = (Image)img.Duplicate();

                            string normTex = texPath.Replace('\\', '/').Trim().ToLowerInvariant();
                            _stagedImagesInMemory[normTex] = (Image)imgCopy.Duplicate();
                            _stagedImagesInMemory[texFile.ToLowerInvariant()] = (Image)imgCopy.Duplicate();

                            Task.Run(() =>
                            {
                                try
                                {
                                    imgCopy.SavePng(texDisk);
                                }
                                catch (Exception ex)
                                {
                                    GD.PrintErr($"[ModWorkspaceSession] Background particle PNG save error: {ex.Message}");
                                }
                            });
                            assetEntry.ModifiedTextures[texPath] = texRel;
                        }
                    }
                }

                Manifest.LastActiveHeroId = heroId;
                Manifest.LastActiveAssetType = "ParticleVFX";
                Manifest.LastActiveAssetPath = vpcfPath;

                SaveManifest();
                HasUnsavedChanges = true;
                OnWorkspaceChanged?.Invoke();

                GD.Print($"[ModWorkspaceSession] Staged particle overrides for '{vpcfPath}' ({heroId})");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Error staging particle overrides: {ex.Message}");
            }
        }

        public void StageAnimation(
            string heroId,
            string heroDisplayName,
            string modelVpkPath,
            string animName,
            string cleanName,
            Godot.Animation godotAnim,
            float fps,
            Skeleton3D skeleton,
            string targetVpkPath = null)
        {
            if (string.IsNullOrEmpty(heroId) || godotAnim == null || string.IsNullOrEmpty(cleanName)) return;

            try
            {
                if (string.IsNullOrEmpty(AnimationsDir) || !Directory.Exists(AnimationsDir))
                {
                    Directory.CreateDirectory(AnimationsDir);
                }

                // Isolate animation files per hero to prevent cross-hero retarget bone deformation collisions!
                string heroAnimDir = Path.Combine(AnimationsDir, heroId);
                if (!Directory.Exists(heroAnimDir))
                {
                    Directory.CreateDirectory(heroAnimDir);
                }

                string safeName = SanitizePathToFileName(cleanName, "");
                string jsonFileName = $"{safeName}.json";
                string fullJsonPath = Path.Combine(heroAnimDir, jsonFileName);
                string relJsonPath = Path.Combine("animations", heroId, jsonFileName).Replace('\\', '/');

                string clipFileName = $"{safeName}.vnmclip_c";
                string fullClipPath = Path.Combine(heroAnimDir, clipFileName);
                string relClipPath = Path.Combine("animations", heroId, clipFileName).Replace('\\', '/');

                if (string.IsNullOrEmpty(targetVpkPath))
                {
                    targetVpkPath = DeadlockPlayground.Tools.DeadlockAnimLoader.ResolveHeroClipVpkPath(heroId, modelVpkPath, cleanName);
                }

                // 1. Build and save JSON representation
                var fileModel = new WorkspaceAnimationFileModel
                {
                    Name = cleanName,
                    Fps = fps > 0 ? fps : 30f,
                    Length = godotAnim.Length,
                    LoopMode = godotAnim.LoopMode.ToString(),
                    IsAdditive = godotAnim.HasMeta("is_additive") && godotAnim.GetMeta("is_additive").AsBool()
                };

                for (int t = 0; t < godotAnim.GetTrackCount(); t++)
                {
                    var trackType = godotAnim.TrackGetType(t);
                    var tData = new WorkspaceAnimationTrackData
                    {
                        Path = godotAnim.TrackGetPath(t).ToString(),
                        Type = trackType.ToString()
                    };

                    int keyCount = godotAnim.TrackGetKeyCount(t);
                    for (int k = 0; k < keyCount; k++)
                    {
                        double tTime = godotAnim.TrackGetKeyTime(t, k);
                        tData.Times.Add(tTime);
                        var val = godotAnim.TrackGetKeyValue(t, k);

                        if (trackType == Godot.Animation.TrackType.Position3D || trackType == Godot.Animation.TrackType.Scale3D)
                        {
                            Vector3 v = val.AsVector3();
                            tData.Values.Add(new float[] { v.X, v.Y, v.Z });
                        }
                        else if (trackType == Godot.Animation.TrackType.Rotation3D)
                        {
                            Quaternion q = val.AsQuaternion();
                            tData.Values.Add(new float[] { q.X, q.Y, q.Z, q.W });
                        }
                    }

                    fileModel.Tracks.Add(tData);
                }

                string json = JsonSerializer.Serialize(fileModel, JsonOpts);
                File.WriteAllText(fullJsonPath, json);

                // 2. Build and save binary Source 2 .vnmclip_c using Source2ClipPatcher
                try
                {
                    byte[] clipBytes = DeadlockPlayground.Animation.Source2ClipPatcher.CreateOrPatchClip(
                        existingResourceBytes: null,
                        godotAnim: godotAnim,
                        skeleton: skeleton,
                        animName: cleanName,
                        fps: fps > 0 ? fps : 30f,
                        targetVpkPath: targetVpkPath,
                        heroId: heroId
                    );

                    if (clipBytes != null && clipBytes.Length > 0)
                    {
                        File.WriteAllBytes(fullClipPath, clipBytes);
                        GD.Print($"[ModWorkspaceSession] Successfully compiled binary clip '{clipFileName}' ({clipBytes.Length} bytes) -> Target VPK Path: {targetVpkPath}");
                    }
                    else
                    {
                        GD.PrintErr($"[ModWorkspaceSession] Failed to compile binary clip '{clipFileName}' - CreateOrPatchClip returned null.");
                    }
                }
                catch (Exception clipEx)
                {
                    GD.PrintErr($"[ModWorkspaceSession] Failed to compile binary clip '{clipFileName}': {clipEx.Message}");
                }

                // 3. Ensure hero entry
                if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry))
                {
                    heroEntry = new WorkspaceHeroEntry
                    {
                        HeroId = heroId,
                        DisplayName = !string.IsNullOrEmpty(heroDisplayName) ? heroDisplayName : heroId
                    };
                    Manifest.Heroes[heroId] = heroEntry;
                }

                // 4. Ensure asset entry
                string assetVpkPath = !string.IsNullOrEmpty(modelVpkPath) ? modelVpkPath : $"models/heroes/{heroId}/{heroId}.vmdl_c";
                var assetEntry = heroEntry.Assets.FirstOrDefault(a => string.Equals(a.VpkPath, assetVpkPath, StringComparison.OrdinalIgnoreCase));
                if (assetEntry == null)
                {
                    assetEntry = new WorkspaceAssetEntry
                    {
                        VpkPath = assetVpkPath,
                        Category = "CharacterModel",
                        DisplayName = !string.IsNullOrEmpty(modelVpkPath) ? Path.GetFileNameWithoutExtension(modelVpkPath) : heroDisplayName,
                        OwnerAssetPath = assetVpkPath
                    };
                    heroEntry.Assets.Add(assetEntry);
                }

                // 5. Update or add WorkspaceAnimationEntry
                var animEntry = assetEntry.Animations.FirstOrDefault(a => string.Equals(a.CleanName, cleanName, StringComparison.OrdinalIgnoreCase));
                if (animEntry == null)
                {
                    animEntry = new WorkspaceAnimationEntry
                    {
                        AnimName = animName,
                        CleanName = cleanName
                    };
                    assetEntry.Animations.Add(animEntry);
                }

                animEntry.RelativeJsonPath = relJsonPath;
                animEntry.RelativeVnmclipPath = File.Exists(fullClipPath) ? relClipPath : "";
                animEntry.TargetVpkPath = !string.IsNullOrEmpty(targetVpkPath)
                    ? targetVpkPath
                    : DeadlockPlayground.Tools.DeadlockAnimLoader.ResolveHeroClipVpkPath(heroId, modelVpkPath, cleanName);
                animEntry.Fps = fps > 0 ? fps : 30f;
                animEntry.Duration = (float)godotAnim.Length;
                animEntry.IsLooping = godotAnim.LoopMode != Godot.Animation.LoopModeEnum.None;
                animEntry.IsAdditive = fileModel.IsAdditive;
                animEntry.ClipPatcherVersion = DeadlockPlayground.Animation.Source2ClipPatcher.CurrentClipPatcherVersion;

                Manifest.LastActiveHeroId = heroId;
                Manifest.LastActiveAssetType = "CharacterModel";
                Manifest.LastActiveAssetPath = assetVpkPath;

                SaveManifest();
                HasUnsavedChanges = true;
                OnWorkspaceChanged?.Invoke();

                GD.Print($"[ModWorkspaceSession] Staged animation '{cleanName}' for hero '{heroId}' ({relJsonPath})");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Error staging animation: {ex.Message}");
            }
        }

        /// <summary>
        /// Automatically re-patches any staged .vnmclip_c files for <paramref name="heroId"/> whose
        /// <see cref="WorkspaceAnimationEntry.ClipPatcherVersion"/> is older than
        /// <see cref="DeadlockPlayground.Animation.Source2ClipPatcher.CurrentClipPatcherVersion"/>
        /// directly from their lossless .json track data (so legacy .dpp projects get fixed clips
        /// automatically on export without manual re-saving).
        /// </summary>
        public int UpgradeOutdatedStagedAnimationsForHero(string heroId, Skeleton3D skeleton)
        {
            if (string.IsNullOrWhiteSpace(heroId) || skeleton == null || !GodotObject.IsInstanceValid(skeleton))
                return 0;
            if (Manifest?.Heroes == null || !Manifest.Heroes.TryGetValue(heroId, out var heroEntry) || heroEntry?.Assets == null)
                return 0;

            int upgradedCount = 0;
            foreach (var asset in heroEntry.Assets)
            {
                if (asset?.Animations == null || asset.Animations.Count == 0) continue;
                foreach (var animEntry in asset.Animations)
                {
                    if (animEntry == null) continue;
                    if (animEntry.ClipPatcherVersion >= DeadlockPlayground.Animation.Source2ClipPatcher.CurrentClipPatcherVersion)
                        continue;
                    if (string.IsNullOrWhiteSpace(animEntry.RelativeJsonPath))
                        continue;

                    string fullJsonPath = Path.Combine(SessionDir, animEntry.RelativeJsonPath);
                    if (!File.Exists(fullJsonPath))
                        continue;

                    try
                    {
                        var godotAnim = LoadStagedAnimationToGodot(animEntry, skeleton);
                        if (godotAnim == null) continue;

                        string targetVpkPath = !string.IsNullOrWhiteSpace(animEntry.TargetVpkPath)
                            ? animEntry.TargetVpkPath
                            : DeadlockPlayground.Tools.DeadlockAnimLoader.ResolveHeroClipVpkPath(heroId, asset.VpkPath, animEntry.CleanName);

                        byte[] patchedBytes = DeadlockPlayground.Animation.Source2ClipPatcher.CreateOrPatchClip(
                            null,
                            godotAnim,
                            skeleton,
                            animEntry.CleanName,
                            animEntry.Fps > 0 ? animEntry.Fps : 30f,
                            targetVpkPath,
                            heroId);

                        if (patchedBytes != null && patchedBytes.Length > 0)
                        {
                            string relClipPath = !string.IsNullOrWhiteSpace(animEntry.RelativeVnmclipPath)
                                ? animEntry.RelativeVnmclipPath
                                : Path.ChangeExtension(animEntry.RelativeJsonPath, ".vnmclip_c").Replace('\\', '/');
                            string fullClipPath = Path.Combine(SessionDir, relClipPath);
                            string clipDir = Path.GetDirectoryName(fullClipPath);
                            if (!string.IsNullOrEmpty(clipDir)) Directory.CreateDirectory(clipDir);

                            File.WriteAllBytes(fullClipPath, patchedBytes);
                            animEntry.RelativeVnmclipPath = relClipPath;
                            animEntry.ClipPatcherVersion = DeadlockPlayground.Animation.Source2ClipPatcher.CurrentClipPatcherVersion;
                            upgradedCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        GD.PrintErr($"[ModWorkspaceSession] Failed auto-upgrading animation '{animEntry.CleanName}': {ex.Message}");
                    }
                }
            }

            if (upgradedCount > 0)
            {
                SaveManifest();
                GD.Print($"[ModWorkspaceSession] Auto-upgraded {upgradedCount} staged animation clip(s) for '{heroId}' to Source2ClipPatcher v{DeadlockPlayground.Animation.Source2ClipPatcher.CurrentClipPatcherVersion}.");
            }
            return upgradedCount;
        }

        public void DiscardAnimation(string heroId, string cleanName)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(cleanName)) return;

            if (Manifest.Heroes.TryGetValue(heroId, out var heroEntry))
            {
                var assetsToRemove = new List<WorkspaceAssetEntry>();
                foreach (var asset in heroEntry.Assets)
                {
                    var anim = asset.Animations?.FirstOrDefault(a => 
                        string.Equals(a.CleanName, cleanName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a.AnimName, cleanName, StringComparison.OrdinalIgnoreCase));

                    if (anim != null)
                    {
                        asset.Animations.Remove(anim);
                        if (!string.IsNullOrEmpty(anim.RelativeJsonPath))
                        {
                            string full = Path.Combine(SessionDir, anim.RelativeJsonPath);
                            if (File.Exists(full)) { try { File.Delete(full); } catch { } }
                        }
                        if (!string.IsNullOrEmpty(anim.RelativeVnmclipPath))
                        {
                            string full = Path.Combine(SessionDir, anim.RelativeVnmclipPath);
                            if (File.Exists(full)) { try { File.Delete(full); } catch { } }
                        }

                        // Check if asset is now completely empty
                        if (asset.Materials.Count == 0 &&
                            asset.ModifiedTextures.Count == 0 &&
                            (asset.Animations == null || asset.Animations.Count == 0) &&
                            string.IsNullOrEmpty(asset.ParticleOverridesFile))
                        {
                            assetsToRemove.Add(asset);
                        }
                    }
                }

                foreach (var a in assetsToRemove)
                {
                    heroEntry.Assets.Remove(a);
                }

                if (heroEntry.Assets.Count == 0)
                {
                    Manifest.Heroes.Remove(heroId);
                }

                SaveManifest();
                HasUnsavedChanges = true;
                OnWorkspaceChanged?.Invoke();
                OnAnimationDiscarded?.Invoke(heroId, cleanName);
            }
        }

public Godot.Animation LoadStagedAnimationToGodot(WorkspaceAnimationEntry entry, Skeleton3D skeleton = null)
        {
            if (entry == null || string.IsNullOrEmpty(entry.RelativeJsonPath)) return null;

            try
            {
                string fullJsonPath = Path.Combine(SessionDir, entry.RelativeJsonPath);
                if (!File.Exists(fullJsonPath))
                {
                    string legacyPath = Path.Combine(SessionDir, "animations", Path.GetFileName(entry.RelativeJsonPath));
                    if (File.Exists(legacyPath))
                    {
                        fullJsonPath = legacyPath;
                    }
                    else
                    {
                        GD.PrintErr($"[ModWorkspaceSession] Cannot load staged animation: file not found '{fullJsonPath}'");
                        return null;
                    }
                }

                string json = File.ReadAllText(fullJsonPath);
                var fileModel = JsonSerializer.Deserialize<WorkspaceAnimationFileModel>(json, JsonOpts);
                if (fileModel == null) return null;

                var anim = new Godot.Animation();
                anim.Length = fileModel.Length > 0 ? fileModel.Length : (entry.Duration > 0 ? entry.Duration : 1.0);
                anim.LoopMode = Enum.TryParse<Godot.Animation.LoopModeEnum>(fileModel.LoopMode, true, out var loopMode)
                    ? loopMode
                    : (entry.IsLooping ? Godot.Animation.LoopModeEnum.Linear : Godot.Animation.LoopModeEnum.None);

                anim.SetMeta("is_additive", fileModel.IsAdditive || entry.IsAdditive);
                anim.SetMeta("is_retargeted", true);
                anim.SetMeta("decoded_by_anim_loader", true);
                anim.SetMeta("anim_loader_version", 5);

                // Resolve the EXACT relative node path from the AnimationPlayer's RootNode to the Skeleton3D (NEVER use '%' unless UniqueNameInOwner is true!)
                string skelPathPrefix = "";
                bool hasValidSkeleton = skeleton != null && GodotObject.IsInstanceValid(skeleton) && !skeleton.IsQueuedForDeletion();
                if (hasValidSkeleton)
                {
                    Node animRoot = null;
                    var parent = skeleton.GetParent();
                    while (parent != null)
                    {
                        var ap = parent.FindChild("AnimationPlayer", true, false) as AnimationPlayer;
                        if (ap != null)
                        {
                            animRoot = ap.GetNodeOrNull(ap.RootNode) ?? ap.GetParent();
                            break;
                        }
                        if (parent.Name.ToString().StartsWith("Hero_", StringComparison.OrdinalIgnoreCase))
                        {
                            break;
                        }
                        parent = parent.GetParent();
                    }

                    if (animRoot != null && animRoot.IsInsideTree() && skeleton.IsInsideTree())
                    {
                        skelPathPrefix = animRoot.GetPathTo(skeleton).ToString();
                    }
                    else if (skeleton.UniqueNameInOwner)
                    {
                        skelPathPrefix = "%" + skeleton.Name;
                    }
                    else
                    {
                        skelPathPrefix = skeleton.Name.ToString();
                    }
                }

                foreach (var trackData in fileModel.Tracks)
                {
                    if (string.IsNullOrEmpty(trackData.Path)) continue;

                    string trackPath = trackData.Path;
                    int colonIdx = trackPath.IndexOf(':');
                    if (colonIdx >= 0)
                    {
                        string boneName = trackPath.Substring(colonIdx + 1);

                        // Skip bones that do not exist on this hero's Skeleton3D (e.g. spine_3 on a 3-spine hero) so Godot never logs track resolution warnings!
                        if (hasValidSkeleton && skeleton.FindBone(boneName) < 0)
                        {
                            int matchedBoneIdx = -1;
                            for (int b = 0; b < skeleton.GetBoneCount(); b++)
                            {
                                if (string.Equals(skeleton.GetBoneName(b), boneName, StringComparison.OrdinalIgnoreCase))
                                {
                                    matchedBoneIdx = b;
                                    boneName = skeleton.GetBoneName(b);
                                    break;
                                }
                            }
                            if (matchedBoneIdx < 0)
                            {
                                continue;
                            }
                        }

                        if (!string.IsNullOrEmpty(skelPathPrefix))
                        {
                            trackPath = $"{skelPathPrefix}:{boneName}";
                        }
                        else if (trackPath.StartsWith("%"))
                        {
                            trackPath = trackPath.Substring(1);
                        }
                    }

                    Godot.Animation.TrackType tType;
                    if (Enum.TryParse<Godot.Animation.TrackType>(trackData.Type, true, out var parsedType))
                    {
                        tType = parsedType;
                    }
                    else if (trackData.Type.Contains("Rotation", StringComparison.OrdinalIgnoreCase))
                    {
                        tType = Godot.Animation.TrackType.Rotation3D;
                    }
                    else if (trackData.Type.Contains("Position", StringComparison.OrdinalIgnoreCase))
                    {
                        tType = Godot.Animation.TrackType.Position3D;
                    }
                    else if (trackData.Type.Contains("Scale", StringComparison.OrdinalIgnoreCase))
                    {
                        tType = Godot.Animation.TrackType.Scale3D;
                    }
                    else
                    {
                        continue;
                    }

                    int trackIdx = anim.AddTrack(tType);
                    anim.TrackSetPath(trackIdx, trackPath);

                    int count = Math.Min(trackData.Times.Count, trackData.Values.Count);
                    for (int k = 0; k < count; k++)
                    {
                        double time = trackData.Times[k];
                        var rawVal = trackData.Values[k];
                        if (rawVal == null) continue;

                        if (tType == Godot.Animation.TrackType.Rotation3D && rawVal.Length >= 4)
                        {
                            var q = new Quaternion(rawVal[0], rawVal[1], rawVal[2], rawVal[3]);
                            anim.TrackInsertKey(trackIdx, time, q);
                        }
                        else if ((tType == Godot.Animation.TrackType.Position3D || tType == Godot.Animation.TrackType.Scale3D) && rawVal.Length >= 3)
                        {
                            var v = new Vector3(rawVal[0], rawVal[1], rawVal[2]);
                            anim.TrackInsertKey(trackIdx, time, v);
                        }
                    }
                }

                return anim;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Failed to reconstruct animation from JSON for '{entry.CleanName}': {ex.Message}");
                return null;
            }
        }

        public string GetParticleOwnerHeroId(string vpcfPath)
        {
            if (string.IsNullOrEmpty(vpcfPath)) return null;
            string norm = vpcfPath.Replace('\\', '/').Trim();
            foreach (var hero in Manifest.Heroes.Values)
            {
                if (hero.Assets.Any(a => string.Equals(a.VpkPath?.Replace('\\', '/')?.Trim(), norm, StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(a.OwnerAssetPath?.Replace('\\', '/')?.Trim(), norm, StringComparison.OrdinalIgnoreCase)))
                {
                    return hero.HeroId;
                }
            }
            return null;
        }

        public WorkspaceMaterialEntry FindMaterialEntryForTexture(string vtexPath)
        {
            if (string.IsNullOrEmpty(vtexPath)) return null;
            string norm = vtexPath.Replace('\\', '/').Trim();
            foreach (var hero in Manifest.Heroes.Values)
            {
                foreach (var asset in hero.Assets)
                {
                    foreach (var mat in asset.Materials)
                    {
                        if (string.Equals(mat.MaterialPath?.Replace('\\', '/')?.Trim(), norm, StringComparison.OrdinalIgnoreCase) ||
                            mat.Textures.ContainsKey(vtexPath) ||
                            mat.Textures.ContainsKey(norm))
                        {
                            return mat;
                        }
                    }
                }
            }
            return null;
        }

        public Image GetStagedTexture(string vtexPath)
        {
            if (string.IsNullOrEmpty(vtexPath)) return null;

            // 1. Check in-memory cache first (0ms, zero disk latency, immune to async Task.Run race conditions)
            string normKey = vtexPath.Replace('\\', '/').Trim().ToLowerInvariant();
            if (_stagedImagesInMemory.TryGetValue(normKey, out var memImg) && memImg != null && !memImg.IsEmpty())
            {
                return (Image)memImg.Duplicate();
            }

            string directName = SanitizePathToFileName(vtexPath, ".png").ToLowerInvariant();
            if (_stagedImagesInMemory.TryGetValue(directName, out var memSan) && memSan != null && !memSan.IsEmpty())
            {
                return (Image)memSan.Duplicate();
            }

            // Only allow bare-filename lookup when the caller passed a path without directories;
            // otherwise modded textures with identical filenames in different folders (e.g. head/color.vtex_c
            // vs dress/color.vtex_c) would collide and return the wrong material's texture.
            bool hasDir = normKey.Contains('/');
            if (!hasDir)
            {
                string vtexBase = Path.GetFileName(normKey);
                foreach (var kvp in _stagedImagesInMemory)
                {
                    if (string.Equals(Path.GetFileName(kvp.Key), vtexBase, StringComparison.OrdinalIgnoreCase) && kvp.Value != null && !kvp.Value.IsEmpty())
                    {
                        return (Image)kvp.Value.Duplicate();
                    }
                }
            }

            // 2. Fallback to manifest relative paths on disk
            foreach (var hero in Manifest.Heroes.Values)
            {
                foreach (var asset in hero.Assets)
                {
                    if (asset.ModifiedTextures.TryGetValue(vtexPath, out var relPath))
                    {
                        string fullPath = Path.Combine(SessionDir, relPath);
                        if (File.Exists(fullPath))
                        {
                            var img = Image.LoadFromFile(fullPath);
                            if (img != null && !img.IsEmpty())
                            {
                                _stagedImagesInMemory[normKey] = (Image)img.Duplicate();
                                return img;
                            }
                        }
                    }
                }
            }

            // 3. Fallback direct file check
            string directFile = SanitizePathToFileName(vtexPath, ".png");
            string directPath = Path.Combine(TexturesDir, directFile);
            if (File.Exists(directPath))
            {
                var img = Image.LoadFromFile(directPath);
                if (img != null && !img.IsEmpty())
                {
                    _stagedImagesInMemory[normKey] = (Image)img.Duplicate();
                    return img;
                }
            }

            return null;
        }

        public WorkspaceParticleOverrides GetStagedParticleOverrides(string vpcfPath)
        {
            if (string.IsNullOrEmpty(vpcfPath)) return null;

            foreach (var hero in Manifest.Heroes.Values)
            {
                var asset = hero.Assets.FirstOrDefault(a => string.Equals(a.VpkPath, vpcfPath, StringComparison.OrdinalIgnoreCase));
                if (asset != null && !string.IsNullOrEmpty(asset.ParticleOverridesFile))
                {
                    string fullPath = Path.Combine(SessionDir, asset.ParticleOverridesFile);
                    if (File.Exists(fullPath))
                    {
                        string json = File.ReadAllText(fullPath);
                        return JsonSerializer.Deserialize<WorkspaceParticleOverrides>(json, JsonOpts);
                    }
                }
            }

            string directName = SanitizePathToFileName(vpcfPath, "_overrides.json");
            string directPath = Path.Combine(ParticlesDir, directName);
            if (File.Exists(directPath))
            {
                string json = File.ReadAllText(directPath);
                return JsonSerializer.Deserialize<WorkspaceParticleOverrides>(json, JsonOpts);
            }

            return null;
        }

        public bool HasStagedModifications(string vpkPath)
        {
            if (string.IsNullOrEmpty(vpkPath)) return false;
            foreach (var hero in Manifest.Heroes.Values)
            {
                if (hero.Assets.Any(a => string.Equals(a.VpkPath, vpkPath, StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(a.OwnerAssetPath, vpkPath, StringComparison.OrdinalIgnoreCase) ||
                                        a.ModifiedTextures.ContainsKey(vpkPath)))
                {
                    return true;
                }
            }
            return false;
        }

        public void RemoveMaterial(string heroId, string ownerAssetPath, string materialPath)
        {
            if (string.IsNullOrEmpty(heroId) || !Manifest.Heroes.TryGetValue(heroId, out var hero)) return;

            var asset = !string.IsNullOrEmpty(ownerAssetPath)
                ? hero.Assets.FirstOrDefault(a => string.Equals(a.VpkPath, ownerAssetPath, StringComparison.OrdinalIgnoreCase) ||
                                                  string.Equals(a.OwnerAssetPath, ownerAssetPath, StringComparison.OrdinalIgnoreCase))
                : null;
            asset ??= hero.Assets.FirstOrDefault(a => a.Materials.Any(m => string.Equals(m.MaterialPath, materialPath, StringComparison.OrdinalIgnoreCase)));
            if (asset != null)
            {
                var mat = asset.Materials.FirstOrDefault(m => string.Equals(m.MaterialPath, materialPath, StringComparison.OrdinalIgnoreCase));
                if (mat != null)
                {
                    foreach (var (vtex, rel) in mat.Textures)
                    {
                        string fullPath = Path.Combine(SessionDir, rel);
                        if (File.Exists(fullPath))
                        {
                            try { File.Delete(fullPath); } catch { }
                        }
                        asset.ModifiedTextures.Remove(vtex);
                        string normVtex = vtex.Replace('\\', '/').Trim().ToLowerInvariant();
                        _stagedImagesInMemory.Remove(normVtex);
                        _stagedImagesInMemory.Remove(SanitizePathToFileName(vtex, ".png").ToLowerInvariant());
                    }
                    asset.Materials.Remove(mat);
                }

                if (asset.Materials.Count == 0 && asset.ModifiedTextures.Count == 0 && string.IsNullOrEmpty(asset.ParticleOverridesFile))
                {
                    hero.Assets.Remove(asset);
                }
            }

            if (hero.Assets.Count == 0 && hero.CustomModel == null && (hero.Accessories == null || hero.Accessories.Count == 0))
            {
                Manifest.Heroes.Remove(heroId);
            }

            SaveManifest();
            HasUnsavedChanges = true;
            OnWorkspaceChanged?.Invoke();
            OnAssetDiscarded?.Invoke(heroId, materialPath);
        }

        public void RemoveAsset(string heroId, string vpkPath)
        {
            if (string.IsNullOrEmpty(heroId) || !Manifest.Heroes.TryGetValue(heroId, out var hero)) return;

            var asset = hero.Assets.FirstOrDefault(a => string.Equals(a.VpkPath, vpkPath, StringComparison.OrdinalIgnoreCase) ||
                                                       string.Equals(a.OwnerAssetPath, vpkPath, StringComparison.OrdinalIgnoreCase));
            if (asset != null)
            {
                foreach (var vtex in asset.ModifiedTextures.Keys)
                {
                    string normVtex = vtex.Replace('\\', '/').Trim().ToLowerInvariant();
                    _stagedImagesInMemory.Remove(normVtex);
                    _stagedImagesInMemory.Remove(SanitizePathToFileName(vtex, ".png").ToLowerInvariant());
                }
                foreach (var rel in asset.ModifiedTextures.Values)
                {
                    string fullPath = Path.Combine(SessionDir, rel);
                    if (File.Exists(fullPath))
                    {
                        try { File.Delete(fullPath); } catch { }
                    }
                }
                if (!string.IsNullOrEmpty(asset.ParticleOverridesFile))
                {
                    string fullPath = Path.Combine(SessionDir, asset.ParticleOverridesFile);
                    if (File.Exists(fullPath))
                    {
                        try { File.Delete(fullPath); } catch { }
                    }
                }
                List<string> discardedAnims = null;
                if (asset.Animations != null && asset.Animations.Count > 0)
                {
                    discardedAnims = new List<string>(asset.Animations.Count);
                    foreach (var anim in asset.Animations)
                    {
                        if (!string.IsNullOrEmpty(anim.RelativeJsonPath))
                        {
                            string full = Path.Combine(SessionDir, anim.RelativeJsonPath);
                            if (File.Exists(full)) { try { File.Delete(full); } catch { } }
                        }
                        if (!string.IsNullOrEmpty(anim.RelativeVnmclipPath))
                        {
                            string full = Path.Combine(SessionDir, anim.RelativeVnmclipPath);
                            if (File.Exists(full)) { try { File.Delete(full); } catch { } }
                        }
                        if (!string.IsNullOrEmpty(anim.CleanName))
                            discardedAnims.Add(anim.CleanName);
                    }
                    asset.Animations.Clear();
                }
                hero.Assets.Remove(asset);

                if (hero.Assets.Count == 0 && hero.CustomModel == null && (hero.Accessories == null || hero.Accessories.Count == 0))
                {
                    Manifest.Heroes.Remove(heroId);
                }

                SaveManifest();
                HasUnsavedChanges = true;
                try { OnWorkspaceChanged?.Invoke(); } catch (Exception ex) { GD.PrintErr($"[ModWorkspaceSession] OnWorkspaceChanged error: {ex.Message}"); }
                if (discardedAnims != null)
                {
                    foreach (var animClean in discardedAnims)
                    {
                        try { OnAnimationDiscarded?.Invoke(heroId, animClean); } catch (Exception ex) { GD.PrintErr($"[ModWorkspaceSession] OnAnimationDiscarded error: {ex.Message}"); }
                    }
                }
                try { OnAssetDiscarded?.Invoke(heroId, vpkPath); } catch (Exception ex) { GD.PrintErr($"[ModWorkspaceSession] OnAssetDiscarded error: {ex.Message}"); }
                return;
            }

            if (hero.Assets.Count == 0 && hero.CustomModel == null && (hero.Accessories == null || hero.Accessories.Count == 0))
            {
                Manifest.Heroes.Remove(heroId);
            }

            SaveManifest();
            HasUnsavedChanges = true;
            try { OnWorkspaceChanged?.Invoke(); } catch (Exception ex) { GD.PrintErr($"[ModWorkspaceSession] OnWorkspaceChanged error: {ex.Message}"); }
            try { OnAssetDiscarded?.Invoke(heroId, vpkPath); } catch (Exception ex) { GD.PrintErr($"[ModWorkspaceSession] OnAssetDiscarded error: {ex.Message}"); }
        }

        /// <summary>
        /// Copies a custom 3D model file into <paramref name="destDir"/>. For multi-file <c>.gltf</c> scenes,
        /// also copies all external <c>buffers[*].uri</c> (e.g. <c>scene.bin</c>) and <c>images[*].uri</c>
        /// (e.g. <c>textures/*.png</c>) preserving relative paths so packaged <c>.dpp</c> projects are 100% self-contained.
        /// </summary>
        private static bool IsBinaryGlbFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;
            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length < 12) return false;
                Span<byte> hdr = stackalloc byte[4];
                if (fs.Read(hdr) != 4) return false;
                return hdr[0] == (byte)'g' && hdr[1] == (byte)'l' && hdr[2] == (byte)'T' && hdr[3] == (byte)'F';
            }
            catch { return false; }
        }

        public static Dictionary<string, string> StageModelFileWithDependencies(
            string sourceModelFilePath,
            string destDir,
            string stagedFileName,
            DeadlockPlayground.Importer.CustomModelAutoRigger.RiggingOptions options = null)
        {
            Directory.CreateDirectory(destDir);
            string destDiskPath = Path.Combine(destDir, stagedFileName);
            var stagedAlbedoOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (!string.Equals(Path.GetFullPath(sourceModelFilePath), Path.GetFullPath(destDiskPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(sourceModelFilePath, destDiskPath, overwrite: true);
            }

            // Stage user-assigned per-material albedo overrides into destDir/assigned_textures/ for portable .dpp archives
            if (options?.CustomMaterialAlbedoOverrides != null && options.CustomMaterialAlbedoOverrides.Count > 0)
            {
                string srcBase = Path.GetDirectoryName(sourceModelFilePath) ?? "";
                string assignedDir = Path.Combine(destDir, "assigned_textures");
                int idx = 0;
                foreach (var (matKey, rawPath) in options.CustomMaterialAlbedoOverrides)
                {
                    if (string.IsNullOrWhiteSpace(matKey) || string.IsNullOrWhiteSpace(rawPath)) continue;
                    string resolved = rawPath;
                    if (!File.Exists(resolved) && !Path.IsPathRooted(resolved) && !string.IsNullOrEmpty(srcBase))
                        resolved = Path.Combine(srcBase, resolved.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(resolved))
                    {
                        stagedAlbedoOverrides[matKey] = rawPath;
                        continue;
                    }
                    try
                    {
                        Directory.CreateDirectory(assignedDir);
                        string safeKey = new string(matKey.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
                        if (safeKey.Length > 32) safeKey = safeKey[..32];
                        string outName = $"{idx++}_{safeKey}_{Path.GetFileName(resolved)}";
                        string target = Path.Combine(assignedDir, outName);
                        if (!string.Equals(Path.GetFullPath(resolved), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                            File.Copy(resolved, target, overwrite: true);
                        stagedAlbedoOverrides[matKey] = $"assigned_textures/{outName}";
                    }
                    catch
                    {
                        stagedAlbedoOverrides[matKey] = rawPath;
                    }
                }
            }

            bool isGltf = sourceModelFilePath.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase) && !IsBinaryGlbFile(sourceModelFilePath);
            bool isFbx = sourceModelFilePath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
            if (!isGltf && !isFbx)
                return stagedAlbedoOverrides;

            string srcDir = Path.GetDirectoryName(sourceModelFilePath);
            if (string.IsNullOrEmpty(srcDir) || !Directory.Exists(srcDir))
                return stagedAlbedoOverrides;

            if (isFbx)
            {
                // Bundle external FBX texture sidecars recursively (<model>.fbm, any *.fbm, textures/tex/maps/materials/images,
                // parent ../textures, sibling image files, and user-picked ExtraTextureSearchDirs) so saved .dpp projects
                // remain 100% self-contained and never turn white on reload.
                try
                {
                    var imgExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                        { ".png", ".tga", ".jpg", ".jpeg", ".webp", ".bmp", ".dds", ".ktx", ".exr" };

                    void CopyImageTree(string srcSubDir, string destSubDir, int maxDepth, ref int budget)
                    {
                        if (budget <= 0 || !Directory.Exists(srcSubDir)) return;
                        try
                        {
                            foreach (string file in Directory.EnumerateFiles(srcSubDir))
                            {
                                if (budget <= 0) return;
                                if (!imgExts.Contains(Path.GetExtension(file))) continue;
                                Directory.CreateDirectory(destSubDir);
                                string target = Path.Combine(destSubDir, Path.GetFileName(file));
                                if (!string.Equals(Path.GetFullPath(file), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                                    File.Copy(file, target, overwrite: true);
                                budget--;
                            }
                            if (maxDepth > 0 && budget > 0)
                            {
                                foreach (string sub in Directory.EnumerateDirectories(srcSubDir))
                                {
                                    if (budget <= 0) return;
                                    CopyImageTree(sub, Path.Combine(destSubDir, Path.GetFileName(sub)), maxDepth - 1, ref budget);
                                }
                            }
                        }
                        catch { }
                    }

                    string srcStem = Path.GetFileNameWithoutExtension(sourceModelFilePath);
                    string stagedStem = Path.GetFileNameWithoutExtension(stagedFileName);
                    string stagedFbmDir = Path.Combine(destDir, stagedStem + ".fbm");
                    string stagedTexDir = Path.Combine(destDir, "textures");

                    int fbmBudget = 96;
                    CopyImageTree(Path.Combine(srcDir, srcStem + ".fbm"), stagedFbmDir, maxDepth: 3, ref fbmBudget);
                    foreach (string sub in Directory.EnumerateDirectories(srcDir))
                    {
                        string subName = Path.GetFileName(sub);
                        if (subName.EndsWith(".fbm", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(subName, srcStem + ".fbm", StringComparison.OrdinalIgnoreCase))
                        {
                            CopyImageTree(sub, stagedFbmDir, maxDepth: 3, ref fbmBudget);
                        }
                    }

                    int texBudget = 128;
                    string[] commonSubNames = { "textures", "tex", "maps", "materials", "images", "img", "skin", "skins", "texture" };
                    foreach (string sub in Directory.EnumerateDirectories(srcDir))
                    {
                        if (commonSubNames.Contains(Path.GetFileName(sub).ToLowerInvariant()))
                            CopyImageTree(sub, stagedTexDir, maxDepth: 3, ref texBudget);
                    }

                    string parentDir = Path.GetDirectoryName(srcDir);
                    if (!string.IsNullOrEmpty(parentDir) && Directory.Exists(parentDir))
                    {
                        string[] parentSubNames = { "textures", "tex", "maps", "materials", "images" };
                        foreach (string sub in Directory.EnumerateDirectories(parentDir))
                        {
                            if (parentSubNames.Contains(Path.GetFileName(sub).ToLowerInvariant()))
                                CopyImageTree(sub, stagedTexDir, maxDepth: 2, ref texBudget);
                        }
                    }

                    if (options?.ExtraTextureSearchDirs != null)
                    {
                        int extraIdx = 0;
                        foreach (string extraDir in options.ExtraTextureSearchDirs)
                        {
                            if (!string.IsNullOrWhiteSpace(extraDir) && Directory.Exists(extraDir))
                                CopyImageTree(extraDir, Path.Combine(stagedTexDir, $"extra_{extraIdx++}"), maxDepth: 3, ref texBudget);
                        }
                    }

                    int flatBudget = 48;
                    CopyImageTree(srcDir, destDir, maxDepth: 0, ref flatBudget);
                }
                catch (Exception ex)
                {
                    GD.PrintErr($"[ModWorkspaceSession] Warning copying external .fbx textures for '{sourceModelFilePath}': {ex.Message}");
                }
                return stagedAlbedoOverrides;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(sourceModelFilePath));
                var root = doc.RootElement;

                void CopyUriArray(string propName)
                {
                    if (!root.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
                        return;

                    foreach (var item in arr.EnumerateArray())
                    {
                        if (!item.TryGetProperty("uri", out var uriProp) || uriProp.ValueKind != JsonValueKind.String)
                            continue;
                        string rawUri = uriProp.GetString();
                        if (string.IsNullOrWhiteSpace(rawUri) ||
                            rawUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                            rawUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                            rawUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string unescaped = Uri.UnescapeDataString(rawUri).Replace('/', Path.DirectorySeparatorChar);
                        string srcDep = Path.GetFullPath(Path.Combine(srcDir, unescaped));
                        if (!File.Exists(srcDep)) continue;

                        string safeRel = unescaped.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        if (safeRel.Contains("..")) continue;

                        string destDep = Path.GetFullPath(Path.Combine(destDir, safeRel));
                        if (string.Equals(srcDep, destDep, StringComparison.OrdinalIgnoreCase)) continue;

                        string destDepParent = Path.GetDirectoryName(destDep);
                        if (!string.IsNullOrEmpty(destDepParent))
                            Directory.CreateDirectory(destDepParent);
                        File.Copy(srcDep, destDep, overwrite: true);
                    }
                }

                CopyUriArray("buffers");
                CopyUriArray("images");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Warning copying external .gltf dependencies for '{sourceModelFilePath}': {ex.Message}");
            }
            return stagedAlbedoOverrides;
        }

        /// <summary>
        /// Validates that any external <c>buffers[*].uri</c> referenced by a <c>.gltf</c> file exists on disk.
        /// Returns false with a user-readable message when a legacy <c>.dpp</c> archive is missing <c>scene.bin</c>.
        /// </summary>
        public static bool ValidateModelExternalDependencies(string modelDiskPath, out string errorMessage)
        {
            errorMessage = null;
            if (string.IsNullOrEmpty(modelDiskPath) || !File.Exists(modelDiskPath))
            {
                errorMessage = "Model file is missing from the project archive.";
                return false;
            }
            if (!modelDiskPath.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase))
                return true;

            // Binary GLB files misnamed with a .gltf extension (magic bytes "glTF") are self-contained and not UTF-8 JSON.
            if (IsBinaryGlbFile(modelDiskPath))
                return true;

            try
            {
                string dir = Path.GetDirectoryName(modelDiskPath) ?? "";
                using var doc = JsonDocument.Parse(File.ReadAllText(modelDiskPath));
                if (doc.RootElement.TryGetProperty("buffers", out var buffers) && buffers.ValueKind == JsonValueKind.Array)
                {
                    foreach (var buf in buffers.EnumerateArray())
                    {
                        if (!buf.TryGetProperty("uri", out var uriProp) || uriProp.ValueKind != JsonValueKind.String)
                            continue;
                        string rawUri = uriProp.GetString();
                        if (string.IsNullOrWhiteSpace(rawUri) || rawUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                            continue;
                        string unescaped = Uri.UnescapeDataString(rawUri).Replace('/', Path.DirectorySeparatorChar);
                        string depPath = Path.Combine(dir, unescaped);
                        if (!File.Exists(depPath))
                        {
                            errorMessage = $"'{Path.GetFileName(modelDiskPath)}' is missing external buffer '{rawUri}' (saved by an older version before .gltf bundling). Re-import the original .gltf/.glb and re-save the .dpp.";
                            return false;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                errorMessage = $"Failed to inspect '{Path.GetFileName(modelDiskPath)}': {ex.Message}";
                return false;
            }
            return true;
        }

        public static void PopulateEnvironmentTargetMetadata(WorkspaceHeroEntry entry, string explicitVmdlPath = null)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.HeroId)) return;
            if (DeadlockPlayground.Catalog.DeadlockEnvironmentCatalog.IsEnvironmentKey(entry.HeroId) ||
                (!string.IsNullOrWhiteSpace(explicitVmdlPath) && DeadlockPlayground.Catalog.DeadlockEnvironmentCatalog.IsEnvironmentVmdlPath(explicitVmdlPath)))
            {
                entry.TargetKind = "EnvironmentProp";
                if (string.IsNullOrWhiteSpace(entry.TargetVmdlPath))
                {
                    entry.TargetVmdlPath = !string.IsNullOrWhiteSpace(explicitVmdlPath)
                        ? DeadlockPlayground.Catalog.DeadlockEnvironmentCatalog.NormalizeVmdlPath(explicitVmdlPath)
                        : DeadlockPlayground.Catalog.DeadlockEnvironmentCatalog.ResolveVmdlPathFromStableKey(entry.HeroId);
                }
            }
        }

        public void StageCustomModel(
            string heroId,
            string heroDisplayName,
            string sourceModelFilePath,
            DeadlockPlayground.Importer.CustomModelAutoRigger.RiggingOptions options)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(sourceModelFilePath) || !File.Exists(sourceModelFilePath))
                return;

            try
            {
                if (string.IsNullOrEmpty(CustomModelsDir))
                    CustomModelsDir = Path.Combine(SessionDir, "custom_models");
                Directory.CreateDirectory(CustomModelsDir);

                string safeHero = heroId.Replace('/', '_').Replace('\\', '_').Trim('_');
                string origFileName = Path.GetFileName(sourceModelFilePath);
                string cleanLeaf = origFileName;
                while (cleanLeaf.StartsWith(safeHero + "_", StringComparison.OrdinalIgnoreCase))
                    cleanLeaf = cleanLeaf[(safeHero.Length + 1)..];
                string stagedFileName = $"{safeHero}_{cleanLeaf}";

                // Multi-file .gltf, .fbx, or models with user-assigned texture overrides get a dedicated per-hero subfolder so external files never collide.
                bool hasAssignedOverrides = options?.CustomMaterialAlbedoOverrides != null && options.CustomMaterialAlbedoOverrides.Count > 0;
                bool needsSubfolder = sourceModelFilePath.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase) ||
                                      sourceModelFilePath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) ||
                                      hasAssignedOverrides;
                string destDir = needsSubfolder ? Path.Combine(CustomModelsDir, $"{safeHero}_model") : CustomModelsDir;
                string relPath = needsSubfolder
                    ? Path.Combine("custom_models", $"{safeHero}_model", stagedFileName).Replace('\\', '/')
                    : Path.Combine("custom_models", stagedFileName).Replace('\\', '/');

                var stagedOverrides = StageModelFileWithDependencies(sourceModelFilePath, destDir, stagedFileName, options);

                if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry) || heroEntry == null)
                {
                    heroEntry = new WorkspaceHeroEntry
                    {
                        HeroId = heroId,
                        DisplayName = !string.IsNullOrEmpty(heroDisplayName) ? heroDisplayName : heroId
                    };
                    PopulateEnvironmentTargetMetadata(heroEntry);
                    Manifest.Heroes[heroId] = heroEntry;
                }
                else
                {
                    PopulateEnvironmentTargetMetadata(heroEntry);
                }

                heroEntry.CustomModel = WorkspaceCustomModelEntry.FromRiggingOptions(relPath, cleanLeaf, options);
                if (heroEntry.CustomModel.BreakableShatter?.CustomPieceModelPaths != null &&
                    heroEntry.CustomModel.BreakableShatter.CustomPieceModelPaths.Count > 0)
                {
                    var stagedPieces = new Dictionary<int, string>();
                    foreach (var (pIdx, srcPiecePath) in heroEntry.CustomModel.BreakableShatter.CustomPieceModelPaths)
                    {
                        if (string.IsNullOrWhiteSpace(srcPiecePath)) continue;
                        if (!Path.IsPathRooted(srcPiecePath))
                        {
                            stagedPieces[pIdx] = srcPiecePath.Replace('\\', '/');
                            continue;
                        }
                        if (File.Exists(srcPiecePath))
                        {
                            string pieceLeaf = $"{safeHero}_breakpiece_{pIdx}_{Path.GetFileName(srcPiecePath)}";
                            string pieceDest = Path.Combine(CustomModelsDir, pieceLeaf);
                            if (!string.Equals(Path.GetFullPath(srcPiecePath), Path.GetFullPath(pieceDest), StringComparison.OrdinalIgnoreCase))
                            {
                                File.Copy(srcPiecePath, pieceDest, overwrite: true);
                            }
                            stagedPieces[pIdx] = Path.Combine("custom_models", pieceLeaf).Replace('\\', '/');
                        }
                        else
                        {
                            stagedPieces[pIdx] = srcPiecePath;
                        }
                    }
                    heroEntry.CustomModel.BreakableShatter.CustomPieceModelPaths = stagedPieces;
                }
                if (stagedOverrides != null && stagedOverrides.Count > 0)
                    heroEntry.CustomModel.CustomMaterialAlbedoOverrides = stagedOverrides;
                heroEntry.CustomModel.SlotId = "";
                Manifest.LastActiveHeroId = heroId;
                Manifest.LastActiveAssetType = "CustomModel";
                Manifest.LastActiveAssetPath = relPath;

                SaveManifest();
                HasUnsavedChanges = true;
                OnWorkspaceChanged?.Invoke();
                GD.Print($"[ModWorkspaceSession] Staged custom 3D model replacement for '{heroId}': {relPath}");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Failed to stage custom model: {ex.Message}");
            }
        }

        public void StageAccessory(
            string heroId,
            string heroDisplayName,
            string slotId,
            string accessoryDisplayName,
            string sourceModelFilePath,
            DeadlockPlayground.Importer.CustomModelAutoRigger.RiggingOptions options)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(slotId) ||
                string.IsNullOrEmpty(sourceModelFilePath) || !File.Exists(sourceModelFilePath))
                return;

            try
            {
                if (string.IsNullOrEmpty(CustomModelsDir))
                    CustomModelsDir = Path.Combine(SessionDir, "custom_models");
                string accDir = Path.Combine(CustomModelsDir, "accessories", slotId);
                Directory.CreateDirectory(accDir);

                string safeHero = heroId.Replace('/', '_').Replace('\\', '_').Trim('_');
                string origFileName = Path.GetFileName(sourceModelFilePath);
                string cleanLeaf = origFileName;
                while (cleanLeaf.StartsWith(safeHero + "_", StringComparison.OrdinalIgnoreCase))
                    cleanLeaf = cleanLeaf[(safeHero.Length + 1)..];
                string stagedFileName = $"{safeHero}_{cleanLeaf}";
                string relPath = Path.Combine("custom_models", "accessories", slotId, stagedFileName).Replace('\\', '/');

                // Prune any older duplicated-prefix model siblings in the same accessory slot folder
                try
                {
                    foreach (var oldFile in Directory.GetFiles(accDir))
                    {
                        string oldName = Path.GetFileName(oldFile);
                        if (!string.Equals(oldName, stagedFileName, StringComparison.OrdinalIgnoreCase) &&
                            oldName.StartsWith(safeHero + "_", StringComparison.OrdinalIgnoreCase) &&
                            oldName.EndsWith(cleanLeaf, StringComparison.OrdinalIgnoreCase))
                        {
                            File.Delete(oldFile);
                        }
                    }
                }
                catch { }

                var stagedAccOverrides = StageModelFileWithDependencies(sourceModelFilePath, accDir, stagedFileName, options);

                if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry) || heroEntry == null)
                {
                    heroEntry = new WorkspaceHeroEntry
                    {
                        HeroId = heroId,
                        DisplayName = !string.IsNullOrEmpty(heroDisplayName) ? heroDisplayName : heroId
                    };
                    PopulateEnvironmentTargetMetadata(heroEntry);
                    Manifest.Heroes[heroId] = heroEntry;
                }
                else
                {
                    PopulateEnvironmentTargetMetadata(heroEntry);
                }

                heroEntry.Accessories ??= new List<WorkspaceAccessoryEntry>();
                var modelCfg = WorkspaceCustomModelEntry.FromRiggingOptions(relPath, origFileName, options);
                if (stagedAccOverrides != null && stagedAccOverrides.Count > 0)
                    modelCfg.CustomMaterialAlbedoOverrides = stagedAccOverrides;
                modelCfg.SlotId = slotId;
                modelCfg.AccessoryName = accessoryDisplayName ?? Path.GetFileNameWithoutExtension(origFileName);

                var existing = heroEntry.Accessories.FirstOrDefault(a => string.Equals(a.SlotId, slotId, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.DisplayName = modelCfg.AccessoryName;
                    existing.Intent = (int)(options?.Intent ?? DeadlockPlayground.Importer.CustomModelAutoRigger.AccessoryIntent.AddAccessory);
                    existing.ModelConfig = modelCfg;
                }
                else
                {
                    heroEntry.Accessories.Add(new WorkspaceAccessoryEntry
                    {
                        SlotId = slotId,
                        DisplayName = modelCfg.AccessoryName,
                        Intent = (int)(options?.Intent ?? DeadlockPlayground.Importer.CustomModelAutoRigger.AccessoryIntent.AddAccessory),
                        Visible = true,
                        ModelConfig = modelCfg
                    });
                }

                Manifest.LastActiveHeroId = heroId;
                Manifest.LastActiveAssetType = "Accessory";
                Manifest.LastActiveAssetPath = relPath;

                SaveManifest();
                HasUnsavedChanges = true;
                OnWorkspaceChanged?.Invoke();
                GD.Print($"[ModWorkspaceSession] Staged accessory '{slotId}' ({modelCfg.AccessoryName}) for '{heroId}': {relPath}");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Failed to stage accessory '{slotId}': {ex.Message}");
            }
        }

        public void DiscardAccessory(string heroId, string slotId)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(slotId)) return;
            if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry) || heroEntry?.Accessories == null)
                return;

            try
            {
                var target = heroEntry.Accessories.FirstOrDefault(a => string.Equals(a.SlotId, slotId, StringComparison.OrdinalIgnoreCase));
                if (target != null)
                {
                    string diskPath = ResolveCustomModelDiskPath(target.ModelConfig);
                    heroEntry.Accessories.Remove(target);

                    if (!string.IsNullOrEmpty(diskPath) && File.Exists(diskPath))
                    {
                        try { File.Delete(diskPath); } catch { }
                    }
                    string accSlotDir = Path.GetDirectoryName(diskPath);
                    if (!string.IsNullOrEmpty(accSlotDir) && Directory.Exists(accSlotDir) && Directory.GetFiles(accSlotDir).Length == 0)
                    {
                        try { Directory.Delete(accSlotDir, false); } catch { }
                    }
                }

                if (heroEntry.Assets.Count == 0 && heroEntry.CustomModel == null && heroEntry.Accessories.Count == 0)
                {
                    Manifest.Heroes.Remove(heroId);
                }

                SaveManifest();
                HasUnsavedChanges = true;
                OnWorkspaceChanged?.Invoke();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Failed to discard accessory '{slotId}': {ex.Message}");
            }
        }

        public void RenameAccessorySlot(string heroId, string slotId, string newName)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(slotId) || string.IsNullOrWhiteSpace(newName))
                return;
            if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry) || heroEntry?.Accessories == null)
                return;

            var acc = heroEntry.Accessories.FirstOrDefault(a => string.Equals(a.SlotId, slotId, StringComparison.OrdinalIgnoreCase));
            if (acc == null) return;

            string trimmed = newName.Trim();
            acc.DisplayName = trimmed;
            if (acc.ModelConfig != null)
            {
                acc.ModelConfig.AccessoryName = trimmed;
            }
            SaveManifest();
            HasUnsavedChanges = true;
            OnWorkspaceChanged?.Invoke();
        }

        public void SetAccessoryVisibility(string heroId, string slotId, bool visible)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(slotId)) return;
            if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry) || heroEntry?.Accessories == null) return;
            var target = heroEntry.Accessories.FirstOrDefault(a => string.Equals(a.SlotId, slotId, StringComparison.OrdinalIgnoreCase));
            if (target == null || target.Visible == visible) return;
            target.Visible = visible;
            SaveManifest();
            HasUnsavedChanges = true;
            OnWorkspaceChanged?.Invoke();
        }

        public void DiscardCustomModel(string heroId, bool includeAccessories = true)
        {
            if (string.IsNullOrEmpty(heroId)) return;
            if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry) || heroEntry == null)
                return;

            try
            {
                if (heroEntry.CustomModel != null)
                {
                    string diskPath = ResolveCustomModelDiskPath(heroEntry.CustomModel);
                    heroEntry.CustomModel = null;

                    if (!string.IsNullOrEmpty(diskPath) && File.Exists(diskPath))
                    {
                        try { File.Delete(diskPath); } catch { }
                    }
                }

                if (includeAccessories && heroEntry.Accessories != null && heroEntry.Accessories.Count > 0)
                {
                    foreach (var acc in heroEntry.Accessories.ToList())
                    {
                        string accDisk = ResolveCustomModelDiskPath(acc?.ModelConfig);
                        if (!string.IsNullOrEmpty(accDisk) && File.Exists(accDisk))
                        {
                            try { File.Delete(accDisk); } catch { }
                        }
                    }
                    heroEntry.Accessories.Clear();
                }

                if (heroEntry.Assets.Count == 0 && heroEntry.CustomModel == null && (heroEntry.Accessories == null || heroEntry.Accessories.Count == 0))
                {
                    Manifest.Heroes.Remove(heroId);
                }

                SaveManifest();
                HasUnsavedChanges = true;
                OnWorkspaceChanged?.Invoke();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Failed to discard custom model: {ex.Message}");
            }
        }

        public string ResolveCustomModelDiskPath(WorkspaceCustomModelEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.RelativeModelPath) || string.IsNullOrEmpty(SessionDir))
                return null;
            return Path.Combine(SessionDir, entry.RelativeModelPath.Replace('/', Path.DirectorySeparatorChar));
        }

        public int GetTotalModifiedCount()
        {
            int count = 0;
            foreach (var hero in Manifest.Heroes.Values)
            {
                if (hero.CustomModel != null)
                {
                    count++;
                }

                if (hero.Accessories != null)
                {
                    count += hero.Accessories.Count;
                }

                foreach (var asset in hero.Assets)
                {
                    if (asset.Category == "ParticleVFX")
                    {
                        count++;
                    }
                    else
                    {
                        count += Math.Max(1, asset.Materials.Count);
                    }

                    if (asset.Animations != null)
                    {
                        count += asset.Animations.Count;
                    }
                }
            }
            return count;
        }

        public List<WorkspaceAssetEntry> GetAllModifiedAssets()
        {
            var list = new List<WorkspaceAssetEntry>();
            foreach (var hero in Manifest.Heroes.Values)
            {
                list.AddRange(hero.Assets);
            }
            return list;
        }

        public void StageMaterialParamOverrides(
            string heroId,
            string heroDisplayName,
            string assetCategory,
            string ownerAssetPath,
            string materialPath,
            string materialDisplayName,
            WorkspaceMaterialParamOverrides overrides)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(materialPath)) return;

            try
            {
                bool hasAny = overrides != null && overrides.HasAnyOverride();
                if (!hasAny)
                {
                    if (Manifest.Heroes.TryGetValue(heroId, out var hDel))
                    {
                        foreach (var a in hDel.Assets)
                        {
                            var m = a.Materials.FirstOrDefault(x => string.Equals(x.MaterialPath, materialPath, StringComparison.OrdinalIgnoreCase));
                            if (m != null)
                            {
                                m.ParamOverrides = null;
                                if (m.Textures.Count == 0 && m.Layers.Count == 0 && (m.ChannelLayers == null || m.ChannelLayers.Count == 0))
                                    a.Materials.Remove(m);
                            }
                        }
                        SaveManifest();
                        HasUnsavedChanges = true;
                        OnWorkspaceChanged?.Invoke();
                    }
                    return;
                }

                if (!Manifest.Heroes.TryGetValue(heroId, out var heroEntry))
                {
                    heroEntry = new WorkspaceHeroEntry
                    {
                        HeroId = heroId,
                        DisplayName = !string.IsNullOrEmpty(heroDisplayName) ? heroDisplayName : heroId
                    };
                    Manifest.Heroes[heroId] = heroEntry;
                }

                string assetVpkPath = !string.IsNullOrEmpty(ownerAssetPath) ? ownerAssetPath : materialPath;
                var assetEntry = heroEntry.Assets.FirstOrDefault(a => string.Equals(a.VpkPath, assetVpkPath, StringComparison.OrdinalIgnoreCase));
                if (assetEntry == null)
                {
                    assetEntry = new WorkspaceAssetEntry
                    {
                        VpkPath = assetVpkPath,
                        Category = assetCategory,
                        DisplayName = !string.IsNullOrEmpty(ownerAssetPath) ? Path.GetFileNameWithoutExtension(ownerAssetPath) : materialDisplayName,
                        OwnerAssetPath = ownerAssetPath
                    };
                    heroEntry.Assets.Add(assetEntry);
                }

                var matEntry = assetEntry.Materials.FirstOrDefault(m => string.Equals(m.MaterialPath, materialPath, StringComparison.OrdinalIgnoreCase));
                if (matEntry == null)
                {
                    matEntry = new WorkspaceMaterialEntry
                    {
                        MaterialPath = materialPath,
                        DisplayName = !string.IsNullOrEmpty(materialDisplayName) ? materialDisplayName : Path.GetFileName(materialPath)
                    };
                    assetEntry.Materials.Add(matEntry);
                }

                matEntry.ParamOverrides = overrides;
                Manifest.LastActiveHeroId = heroId;
                Manifest.LastActiveAssetType = assetCategory;
                Manifest.LastActiveAssetPath = assetVpkPath;
                SaveManifest();
                HasUnsavedChanges = true;
                OnWorkspaceChanged?.Invoke();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Error staging material param overrides: {ex.Message}");
            }
        }

        public WorkspaceMaterialParamOverrides GetMaterialParamOverrides(string heroId, string materialPath)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(materialPath)) return null;
            if (!Manifest.Heroes.TryGetValue(heroId, out var hero) || hero?.Assets == null) return null;
            foreach (var asset in hero.Assets)
            {
                var m = asset.Materials?.FirstOrDefault(x => string.Equals(x.MaterialPath, materialPath, StringComparison.OrdinalIgnoreCase));
                if (m?.ParamOverrides != null && m.ParamOverrides.HasAnyOverride())
                    return m.ParamOverrides;
            }
            return null;
        }

        public void StageRawLayerImage(string layerKey, string fileName, Image layerImg)
        {
            if (layerImg == null || layerImg.IsEmpty()) return;
            Directory.CreateDirectory(TexturesDir);
            var copy = (Image)layerImg.Duplicate();
            if (copy.HasMipmaps()) copy.ClearMipmaps();
            string normKey = layerKey.Replace('\\', '/').Trim().ToLowerInvariant();
            _stagedImagesInMemory[normKey] = (Image)copy.Duplicate();
            _stagedImagesInMemory[fileName.ToLowerInvariant()] = (Image)copy.Duplicate();
            string diskPath = Path.Combine(TexturesDir, fileName);
            copy.SavePng(diskPath);
        }

        public bool PackageProject(string targetZipOrDirPath, bool bundleExternalMods = false)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(targetZipOrDirPath)) return false;

                // Forzar extensión .dpp si no tiene extensión válida
                if (!targetZipOrDirPath.EndsWith(".dpp", StringComparison.OrdinalIgnoreCase) &&
                    !targetZipOrDirPath.EndsWith(".dlproj", StringComparison.OrdinalIgnoreCase) &&
                    !targetZipOrDirPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    targetZipOrDirPath += ".dpp";
                }

                Directory.CreateDirectory(TexturesDir);

                // Handle optional bundling of external base mod VPKs inside the .dpp archive
                if (bundleExternalMods)
                {
                    Directory.CreateDirectory(BundledModsDir);
                    foreach (var hero in Manifest.Heroes.Values)
                    {
                        if (hero == null || string.IsNullOrWhiteSpace(hero.HeroId)) continue;
                        string srcVpk = ResolveSourceAddonVpkPath(hero);
                        if (string.IsNullOrWhiteSpace(srcVpk) || !File.Exists(srcVpk)) continue;

                        string rawFileName = Path.GetFileName(srcVpk);
                        string heroPrefix = $"{hero.HeroId}_";
                        string destFileName = rawFileName.StartsWith(heroPrefix, StringComparison.OrdinalIgnoreCase)
                            ? rawFileName
                            : $"{heroPrefix}{rawFileName}";
                        string destFullPath = Path.Combine(BundledModsDir, destFileName);

                        if (!string.Equals(Path.GetFullPath(srcVpk), Path.GetFullPath(destFullPath), StringComparison.OrdinalIgnoreCase))
                        {
                            File.Copy(srcVpk, destFullPath, overwrite: true);
                        }

                        // Copy companion multi-part VPK archives (e.g. pak11_000.vpk) if present
                        if (srcVpk.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase))
                        {
                            string destPrefix = destFileName[..^"_dir.vpk".Length];
                            int partIdx = 0;
                            foreach (string partSrc in EnumerateCompanionVpkArchives(srcVpk))
                            {
                                string partDest = Path.Combine(BundledModsDir, $"{destPrefix}_{partIdx:D3}.vpk");
                                if (!string.Equals(Path.GetFullPath(partSrc), Path.GetFullPath(partDest), StringComparison.OrdinalIgnoreCase))
                                {
                                    File.Copy(partSrc, partDest, overwrite: true);
                                }
                                partIdx++;
                            }
                        }

                        hero.BundledAddonVpkRelPath = $"bundled_mods/{destFileName}";
                    }
                }
                else
                {
                    foreach (var hero in Manifest.Heroes.Values)
                    {
                        if (hero != null) hero.BundledAddonVpkRelPath = "";
                    }
                    if (Directory.Exists(BundledModsDir))
                    {
                        try { Directory.Delete(BundledModsDir, true); } catch { }
                    }
                }

                // Asegurar que TODAS las imágenes en memoria (_stagedImagesInMemory) estén escritas en disco antes de zipear!
                foreach (var hero in Manifest.Heroes.Values)
                {
                    foreach (var asset in hero.Assets)
                    {
                        foreach (var (vtexPath, relPath) in asset.ModifiedTextures)
                        {
                            string fullDiskPath = Path.Combine(SessionDir, relPath);
                            if (!File.Exists(fullDiskPath))
                            {
                                var memImg = GetStagedTexture(vtexPath);
                                if (memImg != null && !memImg.IsEmpty())
                                {
                                    if (memImg.HasMipmaps()) memImg.ClearMipmaps();
                                    Directory.CreateDirectory(Path.GetDirectoryName(fullDiskPath));
                                    memImg.SavePng(fullDiskPath);
                                }
                            }
                        }

                        foreach (var mat in asset.Materials)
                        {
                            if (!string.IsNullOrEmpty(mat.BaseTexturePngRelPath))
                            {
                                string fullBaseDisk = Path.Combine(SessionDir, mat.BaseTexturePngRelPath);
                                if (!File.Exists(fullBaseDisk))
                                {
                                    string fn = Path.GetFileName(mat.BaseTexturePngRelPath).ToLowerInvariant();
                                    if (_stagedImagesInMemory.TryGetValue(fn, out var bMem) && bMem != null && !bMem.IsEmpty())
                                    {
                                        Directory.CreateDirectory(Path.GetDirectoryName(fullBaseDisk));
                                        bMem.SavePng(fullBaseDisk);
                                    }
                                }
                            }

                            if (mat.Layers == null) continue;
                            foreach (var le in mat.Layers)
                            {
                                if (string.IsNullOrEmpty(le.LayerPngRelPath)) continue;
                                string fullLayerDisk = Path.Combine(SessionDir, le.LayerPngRelPath);
                                if (!File.Exists(fullLayerDisk))
                                {
                                    string fn = Path.GetFileName(le.LayerPngRelPath).ToLowerInvariant();
                                    if (_stagedImagesInMemory.TryGetValue(fn, out var lMem) && lMem != null && !lMem.IsEmpty())
                                    {
                                        Directory.CreateDirectory(Path.GetDirectoryName(fullLayerDisk));
                                        lMem.SavePng(fullLayerDisk);
                                    }
                                }
                            }
                        }
                    }
                }

                SaveManifest();

                if (File.Exists(targetZipOrDirPath))
                {
                    File.Delete(targetZipOrDirPath);
                }

                // Store .vpk files uncompressed (NoCompression) for fast packaging of large base mods; compress everything else normally.
                using (var archive = ZipFile.Open(targetZipOrDirPath, ZipArchiveMode.Create))
                {
                    string sessionRootFull = Path.GetFullPath(SessionDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    foreach (string filePath in Directory.EnumerateFiles(sessionRootFull, "*", SearchOption.AllDirectories))
                    {
                        string leafName = Path.GetFileName(filePath);
                        if (string.Equals(leafName, "session.lock", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(leafName, "session.lock.tmp", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        string relPath = Path.GetRelativePath(sessionRootFull, filePath).Replace('\\', '/');
                        var level = filePath.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase)
                            ? CompressionLevel.NoCompression
                            : CompressionLevel.Optimal;
                        archive.CreateEntryFromFile(filePath, relPath, level);
                    }
                }

                HasUnsavedChanges = false;
                GD.Print($"[ModWorkspaceSession] Successfully packaged project to '{targetZipOrDirPath}'");
                return true;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Failed to package project: {ex.Message}");
                return false;
            }
        }

        public bool UnpackProject(string sourceZipOrDirPath)
        {
            try
            {
                if (!File.Exists(sourceZipOrDirPath) && !Directory.Exists(sourceZipOrDirPath))
                {
                    GD.PrintErr($"[ModWorkspaceSession] Source project path does not exist: {sourceZipOrDirPath}");
                    return false;
                }

                // Limpiar caché en RAM y carpeta de sesión actual sin fallar por session.lock
                _stagedImagesInMemory.Clear();
                if (Directory.Exists(SessionDir))
                {
                    foreach (string subDir in Directory.EnumerateDirectories(SessionDir))
                    {
                        Directory.Delete(subDir, true);
                    }
                    foreach (string f in Directory.EnumerateFiles(SessionDir))
                    {
                        string leaf = Path.GetFileName(f);
                        if (string.Equals(leaf, "session.lock", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(leaf, "session.lock.tmp", StringComparison.OrdinalIgnoreCase))
                            continue;
                        try { File.Delete(f); } catch { /* retry via overwrite */ }
                    }
                }
                Directory.CreateDirectory(SessionDir);

                if (File.Exists(sourceZipOrDirPath))
                {
                    using var archive = ZipFile.OpenRead(sourceZipOrDirPath);
                    string sessionRootFull = Path.GetFullPath(SessionDir);
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
                        if (string.Equals(entry.Name, "session.lock", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(entry.Name, "session.lock.tmp", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string destPath = Path.GetFullPath(Path.Combine(sessionRootFull, entry.FullName));
                        if (!destPath.StartsWith(sessionRootFull, StringComparison.OrdinalIgnoreCase))
                            continue; // zip-slip guard

                        string destParent = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrEmpty(destParent))
                            Directory.CreateDirectory(destParent);
                        entry.ExtractToFile(destPath, overwrite: true);
                    }
                }
                else if (Directory.Exists(sourceZipOrDirPath))
                {
                    CopyDirectory(sourceZipOrDirPath, SessionDir);
                }

                Initialize();
                HasUnsavedChanges = false;
                OnWorkspaceChanged?.Invoke();

                GD.Print($"[ModWorkspaceSession] Successfully unpacked project from '{sourceZipOrDirPath}' ({Manifest.Heroes.Count} heroes)");
                return true;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ModWorkspaceSession] Failed to unpack project: {ex.Message}");
                return false;
            }
        }

        private static void CopyDirectory(string sourceDir, string destinationDir)
        {
            var dir = new DirectoryInfo(sourceDir);
            DirectoryInfo[] dirs = dir.GetDirectories();
            Directory.CreateDirectory(destinationDir);

            foreach (FileInfo file in dir.GetFiles())
            {
                string targetFilePath = Path.Combine(destinationDir, file.Name);
                file.CopyTo(targetFilePath, true);
            }

            foreach (DirectoryInfo subDir in dirs)
            {
                string newDestinationDir = Path.Combine(destinationDir, subDir.Name);
                CopyDirectory(subDir.FullName, newDestinationDir);
            }
        }
    }
}
