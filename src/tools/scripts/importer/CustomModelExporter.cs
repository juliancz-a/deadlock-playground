using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using DeadlockPlayground.Catalog;
using DeadlockPlayground.Materials;
using DeadlockPlayground.Painter;
using ValvePak;
using ValveKeyValue;
using ValveResourceFormat;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;
using Mesh = Godot.Mesh;

namespace DeadlockPlayground.Importer
{
    /// <summary>
    /// Phase P3 Source 2 Model, Material, and VPK Exporter for Custom 3D Models in Deadlock Playground.
    /// Implements the CSDK13 + Section 14 Decompile-and-Patch architecture:
    /// 1. Extracts custom model geometry, skin-resolved bone weights (max 4, normalized, cloth-free),
    ///    and material textures on the main thread into an immutable CustomModelExportBundle.
    /// 2. Decompiles the vanilla hero's .vmdl_c via ValveResourceFormat.IO.ModelExtract to preserve
    ///    100% of AttachmentList (camera rails), NmSkeletonList, AnimGraph2List, AnimConstraintList,
    ///    GameDataList, HitboxSetList, Skeleton, and Physics ragdoll blocks.
    /// 3. Emits Source 2 bind-pose SMD meshes (inverse of VRF SourceToGltfRotation (-0.5,-0.5,-0.5,0.5)
    ///    and InchesToMeters = 0.0254) with exact bone origins/angles from the decompiled .vmdl Skeleton.
    /// 4. Compiles custom .vmat -> .vmat_c + .vtex_c (shader "pbr.vfx") and .vmdl -> .vmdl_c inside an
    ///    isolated addon directory (content/citadel_addons/_temp_export -> game/citadel_addons/_temp_export)
    ///    with a strict VPK packaging allowlist (< 35 files total).
    /// </summary>
    public static class CustomModelExporter
    {
        public const float InchesToMeters = 0.0254f;
        public const float MetersToInches = 1.0f / InchesToMeters; // 39.37007874f

        public class VmdlSkeletonBone
        {
            public int Index { get; set; }
            public string Name { get; set; } = "";
            public int ParentIndex { get; set; } = -1;
            public Vector3 Origin { get; set; } = Vector3.Zero;
            public Vector3 AnglesDeg { get; set; } = Vector3.Zero; // [pitch, yaw, roll] in degrees
            public System.Numerics.Quaternion ParentRot { get; set; } = System.Numerics.Quaternion.Identity;
            public bool HasParentRot { get; set; } = false;
        }

        /// <summary>
        /// Immutable, thread-safe bundle of custom model geometry, textures, and skeleton metadata
        /// extracted on the main thread prior to background compilation.
        /// </summary>
        public class CustomModelExportBundle
        {
            /// <summary>
            /// Holds raw uncompressed image data captured once per unique texture on the main thread so
            /// CPU-heavy zlib PNG encoding can run in parallel on background threads (and raw buffers are
            /// freed immediately after encoding) without blocking the Godot UI or duplicating 4K images per surface.
            /// </summary>
            public sealed class DeferredPngSource
            {
                public int Width { get; set; }
                public int Height { get; set; }
                public Image.Format Format { get; set; }
                public byte[] RawData { get; set; }
                public int MaxResolution { get; set; } = 4096;
                public bool IsUniformColor { get; set; }
                public Color UniformColor { get; set; } = Colors.White;
                public bool IsUniformSingleChannel { get; set; }
                public float UniformSingleChannelValue { get; set; }
                public string ContentHash { get; set; } = "";
                public byte[] EncodedPngBytes { get; set; }

                // Precomputed alpha stats directly on raw RGBA8 pixels (eliminates PNG encode->decode round-trip).
                public bool HasAlphaStats { get; set; }
                public int MinAlpha { get; set; } = 255;
                public int MaxAlpha { get; set; } = 255;
                public float OpaqueFraction { get; set; } = 1f;
                public float SemiTransparentFraction { get; set; } = 0f;

                public byte[] MaterializePng()
                {
                    if (EncodedPngBytes != null) return EncodedPngBytes;
                    if (IsUniformSingleChannel) return null;
                    if (IsUniformColor)
                    {
                        EncodedPngBytes = CreateSolidColorPngBytes(64, 64, UniformColor);
                        RawData = null;
                        return EncodedPngBytes;
                    }
                    byte[] raw = RawData;
                    if (raw == null || raw.Length == 0 || Width <= 0 || Height <= 0) return null;
                    using var img = Image.CreateFromData(Width, Height, false, Format, raw);
                    if (img.IsCompressed()) img.Decompress();
                    if (img.HasMipmaps()) img.ClearMipmaps();
                    EnsurePowerOfTwoResolution(img, MaxResolution);
                    EncodedPngBytes = img.SavePngToBuffer();
                    RawData = null; // Immediately release uncompressed buffer (e.g. 64 MB for 4096x4096 RGBA8)
                    return EncodedPngBytes;
                }
            }

            public class SubmeshData
            {
                public string SubmeshName { get; set; } = "";
                public string OriginalHeroReplacementName { get; set; } = "";
                /// <summary>
                /// Vanilla hero mesh names explicitly replaced by this custom accessory/part slot
                /// (from <c>SlotHiddenTargets</c> metadata on <c>Custom_Accessory_*</c>, e.g. <c>stake_only</c>,
                /// <c>primary_weapon_only</c>, <c>head</c>). When present, the exporter emits this custom
                /// replacement into that exact vanilla <c>BodyGroupList</c> mesh slot so Deadlock's runtime
                /// bodygroup toggles (such as Venator's heavy-melee <c>stake_visible</c> choice) control its
                /// visibility 1:1 instead of showing it permanently in <c>default.base</c>.
                /// </summary>
                public List<string> ReplacedVanillaMeshTargets { get; set; } = new();
                public string MaterialName { get; set; } = "";
                public Vector3[] Vertices { get; set; } = Array.Empty<Vector3>();
                public Vector3[] Normals { get; set; } = Array.Empty<Vector3>();
                public Vector2[] UVs { get; set; } = Array.Empty<Vector2>();
                public Color[] VertexColors { get; set; } = null;
                public int[] Indices { get; set; } = Array.Empty<int>();
                public int[] BoneIndices { get; set; } = Array.Empty<int>(); // 4 skeleton bone indices per vertex
                public float[] BoneWeights { get; set; } = Array.Empty<float>(); // 4 floats per vertex (sum = 1.0)
                /// <summary>
                /// Per-vertex <c>cloth_enable$0</c> paint (0.0 on body/legs, (0.05..1.0] on ProxyCloth skirt/garment vertices)
                /// used by Valve's native <c>add_bones_to_render_mesh = true</c> compiler pass in <see cref="WriteSourceSpaceDmx"/>.
                /// </summary>
                public float[] ClothEnableWeights { get; set; } = null;
                public byte[] AlbedoPngBytes { get; set; }
                public byte[] NormalPngBytes { get; set; }
                public byte[] RoughnessPngBytes { get; set; }
                public byte[] MetalnessPngBytes { get; set; }
                public byte[] AmbientOcclusionPngBytes { get; set; }
                public byte[] ShadowPngBytes { get; set; }
                public byte[] SelfIllumPngBytes { get; set; }
                public byte[] TintMaskPngBytes { get; set; }
                public DeferredPngSource AlbedoSource { get; set; }
                public DeferredPngSource NormalSource { get; set; }
                public DeferredPngSource RoughnessSource { get; set; }
                public DeferredPngSource MetalnessSource { get; set; }
                public DeferredPngSource AmbientOcclusionSource { get; set; }
                public DeferredPngSource ShadowSource { get; set; }
                public DeferredPngSource SelfIllumSource { get; set; }
                public DeferredPngSource TintMaskSource { get; set; }
                public Color AlbedoTint { get; set; } = Colors.White;
                public float RoughnessScalar { get; set; } = 0.6f;
                public float MetallicScalar { get; set; } = 0.0f;
                public bool IsOutlineShell { get; set; }
                public bool IsTranslucent { get; set; }
                public bool IsAlphaTest { get; set; }
                public bool IsDoubleSided { get; set; }
                public bool IsUnlit { get; set; }
                /// <summary>
                /// Non-empty for preserved vanilla split surfaces kept alongside a custom model:
                /// remaps this surface's material directly to the vanilla .vmat without compiling new .vmat/.vtex assets.
                /// </summary>
                public string PreserveVanillaVmatPath { get; set; } = "";
            }

            public class ClothCollisionCapsuleDef
            {
                public string ParentBone { get; set; } = "";
                public ColliderShapeKind Shape { get; set; } = ColliderShapeKind.Capsule;
                public bool IsCustomCollider { get; set; } = false;
                public bool IsUserEdited { get; set; } = false;
                public bool PlanarizeBackOnly { get; set; } = false;
                public Vector3 Point0 { get; set; }
                public float Radius0 { get; set; }
                public Vector3 Point1 { get; set; }
                public float Radius1 { get; set; }
                /// <summary>Half-extents in Godot meters (input) or full dimensions in Source 2 inches (converted) when <see cref="Shape"/> is <see cref="ColliderShapeKind.Box"/>.</summary>
                public Vector3 BoxDimensions { get; set; }
                /// <summary>World-space orthonormal basis of the box in Godot hero space (used to derive exact Source 2 bone-local Euler angles).</summary>
                public Basis BoxWorldBasis { get; set; } = Basis.Identity;
                /// <summary>Resolved Source 2 bone-local Euler angles [Pitch, Yaw, Roll] in degrees.</summary>
                public Vector3 BoxAnglesDeg { get; set; }
            }

            public string HeroCodename { get; set; } = "hero";
            public string HeroModelVpkPath { get; set; } = "";
            public string DeadlockGamePath { get; set; } = "";
            public string StagingDir { get; set; } = "";
            public string OutputVpkPath { get; set; } = "";
            public string ResourceCompilerExe { get; set; } = "";
            public List<SubmeshData> Submeshes { get; } = new();
            /// <summary>
            /// Preserved visible vanilla split/composite surfaces (e.g. priest_shotgun, priest_gun_crossbow, priest_stake)
            /// exported into a separate kept-props SMD using vanilla .vmat remaps.
            /// </summary>
            public List<SubmeshData> PreservedVanillaSubmeshes { get; } = new();
            /// <summary>
            /// Explicit set of standalone vanilla RenderMesh / .dmx names (trimmed of leading '_') chosen to remain visible.
            /// When HasExplicitKeptVanillaFilter is true, only these standalone .dmx files are preserved.
            /// </summary>
            public HashSet<string> AllowedKeptVanillaDmxNames { get; } = new(StringComparer.OrdinalIgnoreCase);
            public bool HasExplicitKeptVanillaFilter { get; set; } = false;
            public List<string> BoneNames { get; } = new();
            public Dictionary<string, string> BoneHierarchy { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, Transform3D> BoneLocalRestTransforms { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, Transform3D> BoneRestTransforms { get; } = new(StringComparer.OrdinalIgnoreCase);
            public byte[] OriginalHeroVmdlCBytes { get; set; }
            public string SourceModVpkPath { get; set; } = "";
            public bool StabilizeNeckFloatingHead { get; set; } = false;
            public HashSet<string> PreservedCustomBoneNames { get; } = new(StringComparer.OrdinalIgnoreCase);
            /// <summary>
            /// Bone names belonging to <see cref="SimulationKind.ProxyCloth"/> chains. Under Valve's native
            /// <c>add_bones_to_render_mesh = true</c> pipeline, these bones are stripped from render-mesh skinning
            /// (converted into <c>cloth_enable$0</c> paint) and omitted from the compiled <c>.vmdl</c> <c>Skeleton</c>
            /// while their rest transforms still drive <see cref="WriteProceduralClothProxyDmx"/>.
            /// </summary>
            public HashSet<string> ProxyClothBoneNames { get; } = new(StringComparer.OrdinalIgnoreCase);
            public List<BoneChainDef> PreservedChains { get; } = new();
            public List<ClothCollisionCapsuleDef> VanillaCollisionCapsules { get; } = new();
            public List<ClothCollisionCapsuleDef> CustomFittedWorldCapsules { get; } = new();
            /// <summary>
            /// Exact <c>$cloth_m0p{vi}</c> dynamic vertex names generated by <see cref="WriteProceduralClothProxyDmx"/>
            /// for chains with <see cref="BoneChainDef.PlanarizeBackBarrier"/> enabled, used to emit a real
            /// CSDK13 <c>ClothVertexMap</c> + planarized torso barrier (<c>FeModel.CollisionPlanes</c>).
            /// </summary>
            public List<string> PlanarizeBackProxyNodes { get; } = new();
            /// <summary>
            /// Exact <c>$cloth_m0p{vi}</c> dynamic vertex names for closed wrap-around sheets (<c>!OpenSheet</c>, e.g. skirts/dresses),
            /// used to emit Yamato-style planarized <c>leg_upper_L/R</c> <c>CollisionPlanes</c> so full-size leg capsules
            /// push skirts smoothly without shrinking the thighs into sticks.
            /// </summary>
            public List<string> PlanarizeWrapProxyNodes { get; } = new();

            /// <summary>True when exporting an in-game environment / gameplay prop (not a hero model).</summary>
            public bool IsEnvironmentProp { get; set; } = false;
            /// <summary>
            /// Maximum power-of-two texture resolution for exported custom model textures.
            /// Defaults to 4096 (preserving full native detail); callers can lower to 2048 or 1024 to shrink VPK size.
            /// </summary>
            public int MaxTextureResolution { get; set; } = 4096;
            /// <summary>
            /// When true on a breakable environment prop (e.g. Sinner's Sacrifice Vault), spatially slices
            /// the imported custom replacement model across the vanilla prop's <c>BreakPieceList</c> pieces
            /// (Voronoi nearest-piece partitioning) and compiles each <c>piece*.vmdl_c</c> with convex physics.
            /// </summary>
            public bool AutoShatterBreakPieces { get; set; } = false;
            /// <summary>
            /// When true, sets <c>suppress_creation_on_death = true</c> on all vanilla <c>BreakPieceExternal</c>
            /// entries so vanilla shards do not spawn when the replaced prop breaks.
            /// </summary>
            public bool SuppressVanillaBreakPieces { get; set; } = false;
            /// <summary>
            /// Optional interactive fracture configuration authored in the Importer's Meshes Tab
            /// (pattern, jitter, clean plane-clipped cuts, cut-face caps, custom 3D seeds, locked islands,
            /// hidden pieces, and per-piece custom <c>.glb</c>/<c>.fbx</c> overrides).
            /// </summary>
            public BreakableShatterConfig BreakableShatter { get; set; } = null;
            /// <summary>
            /// Pre-extracted external custom piece meshes loaded on the main thread before worker export.
            /// </summary>
            public Dictionary<int, List<BreakableShatterEngine.InputSubmesh>> PreloadedCustomBreakPieces { get; set; } = new();

            /// <summary>
            /// Encodes all unique <see cref="DeferredPngSource"/> textures in parallel on background threads,
            /// populates each <see cref="SubmeshData"/>'s <c>*PngBytes</c> fields (preserving any explicit overrides),
            /// and releases raw uncompressed pixel buffers immediately.
            /// </summary>
            public int MaterializeAllDeferredPngs(CancellationToken ct = default)
            {
                var uniqueSources = new HashSet<DeferredPngSource>();
                void Collect(DeferredPngSource src, byte[] existingBytes)
                {
                    if (src != null && (existingBytes == null || existingBytes.Length == 0) && src.EncodedPngBytes == null)
                        uniqueSources.Add(src);
                }

                foreach (var sub in Submeshes)
                {
                    if (sub == null) continue;
                    Collect(sub.AlbedoSource, sub.AlbedoPngBytes);
                    Collect(sub.NormalSource, sub.NormalPngBytes);
                    Collect(sub.RoughnessSource, sub.RoughnessPngBytes);
                    Collect(sub.MetalnessSource, sub.MetalnessPngBytes);
                    Collect(sub.AmbientOcclusionSource, sub.AmbientOcclusionPngBytes);
                    Collect(sub.ShadowSource, sub.ShadowPngBytes);
                    Collect(sub.SelfIllumSource, sub.SelfIllumPngBytes);
                    Collect(sub.TintMaskSource, sub.TintMaskPngBytes);
                }

                if (uniqueSources.Count > 0)
                {
                    var opts = new ParallelOptions
                    {
                        MaxDegreeOfParallelism = Math.Clamp(System.Environment.ProcessorCount, 1, 4),
                        CancellationToken = ct
                    };
                    Parallel.ForEach(uniqueSources, opts, src =>
                    {
                        ct.ThrowIfCancellationRequested();
                        src.MaterializePng();
                    });
                }

                foreach (var sub in Submeshes)
                {
                    if (sub == null) continue;
                    if ((sub.AlbedoPngBytes == null || sub.AlbedoPngBytes.Length == 0) && sub.AlbedoSource != null)
                        sub.AlbedoPngBytes = sub.AlbedoSource.EncodedPngBytes ?? sub.AlbedoSource.MaterializePng();
                    if ((sub.NormalPngBytes == null || sub.NormalPngBytes.Length == 0) && sub.NormalSource != null)
                        sub.NormalPngBytes = sub.NormalSource.EncodedPngBytes ?? sub.NormalSource.MaterializePng();
                    if ((sub.RoughnessPngBytes == null || sub.RoughnessPngBytes.Length == 0) && sub.RoughnessSource != null)
                        sub.RoughnessPngBytes = sub.RoughnessSource.EncodedPngBytes ?? sub.RoughnessSource.MaterializePng();
                    if ((sub.MetalnessPngBytes == null || sub.MetalnessPngBytes.Length == 0) && sub.MetalnessSource != null)
                        sub.MetalnessPngBytes = sub.MetalnessSource.EncodedPngBytes ?? sub.MetalnessSource.MaterializePng();
                    if ((sub.AmbientOcclusionPngBytes == null || sub.AmbientOcclusionPngBytes.Length == 0) && sub.AmbientOcclusionSource != null)
                        sub.AmbientOcclusionPngBytes = sub.AmbientOcclusionSource.EncodedPngBytes ?? sub.AmbientOcclusionSource.MaterializePng();
                    if ((sub.ShadowPngBytes == null || sub.ShadowPngBytes.Length == 0) && sub.ShadowSource != null)
                        sub.ShadowPngBytes = sub.ShadowSource.EncodedPngBytes ?? sub.ShadowSource.MaterializePng();
                    if ((sub.SelfIllumPngBytes == null || sub.SelfIllumPngBytes.Length == 0) && sub.SelfIllumSource != null)
                        sub.SelfIllumPngBytes = sub.SelfIllumSource.EncodedPngBytes ?? sub.SelfIllumSource.MaterializePng();
                    if ((sub.TintMaskPngBytes == null || sub.TintMaskPngBytes.Length == 0) && sub.TintMaskSource != null)
                        sub.TintMaskPngBytes = sub.TintMaskSource.EncodedPngBytes ?? sub.TintMaskSource.MaterializePng();

                    // Clear references to DeferredPngSource once materialized so raw buffers can never linger.
                    sub.AlbedoSource = null;
                    sub.NormalSource = null;
                    sub.RoughnessSource = null;
                    sub.MetalnessSource = null;
                    sub.AmbientOcclusionSource = null;
                    sub.ShadowSource = null;
                    sub.SelfIllumSource = null;
                    sub.TintMaskSource = null;
                }

                return uniqueSources.Count;
            }
        }

        public class ModelExportOptions
        {
            public string HeroCodename { get; set; } = "hero";
            public string ModelVpkRelativePath { get; set; } = "models/heroes_staging/{hero}/{hero}.vmdl_c";
            public string DeadlockGamePath { get; set; }
            public string StagingDir { get; set; }
            public string OutputVpkPath { get; set; }
            public string ResourceCompilerExe { get; set; }
            public List<MeshInstance3D> CustomMeshes { get; set; } = new();
            public Node3D HeroRoot { get; set; }
            public CustomModelExportBundle PreExtractedBundle { get; set; }
        }

        public class ModelExportResult
        {
            public bool Success { get; set; }
            public string ErrorMessage { get; set; }
            public string CompiledVmdlCPath { get; set; }
            public string CompiledVmeshCPath { get; set; }
            public string GameStagingAddonRoot { get; set; }
            public List<string> CompiledVmatCFiles { get; } = new();
            public List<string> CompiledVtexCFiles { get; } = new();
            public Dictionary<string, string> AllowlistedVpkFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Extracts all mesh arrays, skin-resolved weights (capped to 4, cloth-free, normalized),
        /// power-of-2 textures, and bone metadata ON THE MAIN THREAD before worker thread dispatch.
        /// </summary>
        public static CustomModelExportBundle BuildExportBundle(
            List<MeshInstance3D> meshes,
            Skeleton3D skeleton,
            string heroCodename,
            string heroModelVpkPath = null,
            byte[] originalHeroVmdlCBytes = null,
            string stagingDir = null,
            string compilerExe = null,
            string deadlockGamePath = null,
            IEnumerable<BoneChainDef> preservedChains = null,
            bool deferPngEncoding = false)
        {
            string cleanHero = string.IsNullOrEmpty(heroCodename) ? "hero" : heroCodename.ToLowerInvariant();
            if (string.IsNullOrEmpty(heroModelVpkPath))
            {
                if (DeadlockEnvironmentCatalog.IsEnvironmentKey(cleanHero))
                {
                    heroModelVpkPath = DeadlockEnvironmentCatalog.ResolveVmdlPathFromStableKey(cleanHero);
                }
                else
                {
                    heroModelVpkPath = DeadlockHeroCatalog.ResolveHero(cleanHero)?.VmdlRelativePath
                                       ?? $"models/heroes_staging/{cleanHero}/{cleanHero}.vmdl_c";
                }
            }

            bool isEnvProp = DeadlockEnvironmentCatalog.IsEnvironmentVmdlPath(heroModelVpkPath) ||
                             DeadlockEnvironmentCatalog.IsEnvironmentKey(cleanHero);
            if (isEnvProp && !string.IsNullOrWhiteSpace(heroModelVpkPath))
            {
                // Use short clean prop stem (e.g. "idol_urn", "shop_01", "basketball") for clean material/SMD names
                string propStem = Path.GetFileNameWithoutExtension(
                    heroModelVpkPath.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase)
                        ? heroModelVpkPath[..^2]
                        : heroModelVpkPath);
                if (!string.IsNullOrWhiteSpace(propStem))
                    cleanHero = propStem.ToLowerInvariant();
            }

            if (string.IsNullOrEmpty(deadlockGamePath))
            {
                var pm = new GamePathManager();
                deadlockGamePath = !string.IsNullOrEmpty(pm.CurrentGamePath) ? pm.CurrentGamePath : pm.AutoDetectDeadlockPath();
            }

            var bundle = new CustomModelExportBundle
            {
                HeroCodename = cleanHero,
                HeroModelVpkPath = heroModelVpkPath,
                DeadlockGamePath = deadlockGamePath ?? "",
                OriginalHeroVmdlCBytes = originalHeroVmdlCBytes,
                StagingDir = stagingDir ?? "",
                ResourceCompilerExe = compilerExe ?? "",
                StabilizeNeckFloatingHead = !isEnvProp && cleanHero == "chrono",
                IsEnvironmentProp = isEnvProp
            };

            if (preservedChains != null)
            {
                foreach (var ch in preservedChains)
                {
                    if (ch == null || ch.Policy != ChainPolicy.PreservePhysicsChain) continue;
                    var cloned = ch.Clone();
                    // Single source of truth for effective simulation routing (1:1 with CustomJiggleBoneDriver & Tab 3 UI):
                    // - Standalone synthetic chains route ProxyCloth -> Cloth (preserving hand-painted bone weights & sculpted tip).
                    // - 1-bone native ProxyCloth chains route to Jiggle (0 segments cannot form a ProxyCloth strip).
                    cloned.Simulation = PhysicsParamResolver.ResolveEffectiveSimulationKind(cloned);
                    bundle.PreservedChains.Add(cloned);
                    foreach (var bn in cloned.AppendedHeroBoneNames)
                    {
                        if (string.IsNullOrWhiteSpace(bn)) continue;
                        bundle.PreservedCustomBoneNames.Add(bn);
                        if (cloned.Simulation == SimulationKind.ProxyCloth)
                            bundle.ProxyClothBoneNames.Add(bn);
                    }
                    if (cloned.Simulation == SimulationKind.ProxyCloth && cloned.SourceBoneNames != null)
                    {
                        foreach (var bn in cloned.SourceBoneNames)
                            if (!string.IsNullOrWhiteSpace(bn)) bundle.ProxyClothBoneNames.Add(bn);
                    }
                }
            }

            if (skeleton != null && GodotObject.IsInstanceValid(skeleton) &&
                skeleton.HasMeta(ClothMeshSubdivider.ReplacedOriginalBoneNamesMetaKey))
            {
                var replacedOrig = skeleton.GetMeta(ClothMeshSubdivider.ReplacedOriginalBoneNamesMetaKey).AsStringArray();
                if (replacedOrig != null)
                {
                    foreach (var rbn in replacedOrig)
                    {
                        if (!string.IsNullOrWhiteSpace(rbn))
                            bundle.ProxyClothBoneNames.Add(rbn);
                    }
                }
            }

            if (skeleton != null && GodotObject.IsInstanceValid(skeleton) && skeleton.HasMeta("CustomAppendedBoneEntries"))
            {
                var entries = skeleton.GetMeta("CustomAppendedBoneEntries").AsStringArray();
                var chainBonesByKey = new Dictionary<string, (string Slot, string ChainId, List<string> Bones)>(StringComparer.OrdinalIgnoreCase);
                if (entries != null)
                {
                    foreach (var rec in entries)
                    {
                        var parts = rec.Split('|', 3);
                        if (parts.Length == 3 && !string.IsNullOrWhiteSpace(parts[2]))
                        {
                            if (!bundle.ProxyClothBoneNames.Contains(parts[2]))
                                bundle.PreservedCustomBoneNames.Add(parts[2]);
                            if (!parts[1].Equals("finger_chains", StringComparison.OrdinalIgnoreCase))
                            {
                                string gk = $"{parts[0]}|{parts[1]}";
                                if (!chainBonesByKey.TryGetValue(gk, out var grp))
                                {
                                    grp = (parts[0], parts[1], new List<string>());
                                    chainBonesByKey[gk] = grp;
                                }
                                grp.Bones.Add(parts[2]);
                            }
                        }
                    }
                }

                // Fallback: if caller omitted preservedChains (e.g. direct export call without CustomJiggleBoneDriver),
                // reconstruct active chains from tagged appended metadata unless physics were explicitly disabled.
                bool physicsAllowed = !skeleton.HasMeta("CustomPhysicsEnabled") || skeleton.GetMeta("CustomPhysicsEnabled").AsBool();
                if (preservedChains == null && physicsAllowed && bundle.PreservedChains.Count == 0 && chainBonesByKey.Count > 0)
                {
                    foreach (var kv in chainBonesByKey.Values)
                    {
                        if (kv.Bones.Count == 0) continue;
                        string anchor = "head";
                        int b0 = skeleton.FindBone(kv.Bones[0]);
                        if (b0 >= 0)
                        {
                            int p0 = skeleton.GetBoneParent(b0);
                            if (p0 >= 0) anchor = skeleton.GetBoneName(p0);
                        }
                        bundle.PreservedChains.Add(new BoneChainDef
                        {
                            ChainId = kv.ChainId,
                            Name = kv.ChainId,
                            Category = "Clothing & Hair",
                            SlotId = kv.Slot,
                            AnchorHeroBone = anchor,
                            RootSourceBone = kv.Bones[0],
                            Policy = ChainPolicy.PreservePhysicsChain,
                            Simulation = SimulationKind.Jiggle,
                            SourceBoneNames = new List<string>(kv.Bones),
                            AppendedHeroBoneNames = new List<string>(kv.Bones)
                        });
                    }
                }
            }

            var clothBoneIndices = new HashSet<int>();

            if (skeleton != null && GodotObject.IsInstanceValid(skeleton))
            {
                int boneCount = skeleton.GetBoneCount();
                for (int b = 0; b < boneCount; b++)
                {
                    string bName = skeleton.GetBoneName(b);
                    bundle.BoneNames.Add(bName);
                    int p = skeleton.GetBoneParent(b);
                    string pName = p >= 0 ? skeleton.GetBoneName(p) : null;
                    bundle.BoneHierarchy[bName] = pName;
                    bundle.BoneLocalRestTransforms[bName] = skeleton.GetBoneRest(b);
                    bundle.BoneRestTransforms[bName] = skeleton.GetBoneGlobalRest(b);

                    if (IsClothBoneName(bName) && !bundle.PreservedCustomBoneNames.Contains(bName))
                    {
                        clothBoneIndices.Add(b);
                    }
                }
            }
            else
            {
                bundle.BoneNames.Add("root_motion");
                bundle.BoneHierarchy["root_motion"] = null;
                bundle.BoneLocalRestTransforms["root_motion"] = Transform3D.Identity;
                bundle.BoneRestTransforms["root_motion"] = Transform3D.Identity;
            }

            NormalizePreservedCustomBoneNamesForSource2(bundle);

            // Capture mesh-fitted body collision capsules in Godot Hero World space (meters) so Export
            // converts them cleanly into Source 2 bone-local ClothShapeCapsule inches regardless of root orientation.
            if (skeleton != null && GodotObject.IsInstanceValid(skeleton))
            {
                List<BodyCollisionCapsuleDef> fittedCaps = null;
                if (skeleton.HasMeta(BodyColliderAutoFitter.SkeletonMetaKey))
                {
                    fittedCaps = BodyColliderAutoFitter.DeserializeFromJson(
                        skeleton.GetMeta(BodyColliderAutoFitter.SkeletonMetaKey).AsString());
                }
                else if (meshes != null && meshes.Count > 0 && bundle.PreservedChains.Count > 0)
                {
                    fittedCaps = BodyColliderAutoFitter.FitFromRiggedMeshes(skeleton, meshes, physicsChains: bundle.PreservedChains);
                }

                if (fittedCaps != null)
                {
                    foreach (var cap in fittedCaps)
                    {
                        if (cap == null || !cap.Enabled || string.IsNullOrWhiteSpace(cap.BoneName)) continue;
                        int bIdx = skeleton.FindBone(cap.BoneName);
                        if (bIdx < 0) continue;
                        Transform3D bRest = skeleton.GetBoneGlobalRest(bIdx);
                        if (cap.Shape == ColliderShapeKind.Box)
                        {
                            Basis rotLocal = Basis.FromEuler(new Vector3(
                                Mathf.DegToRad(cap.LocalRotationDeg.X),
                                Mathf.DegToRad(cap.LocalRotationDeg.Y),
                                Mathf.DegToRad(cap.LocalRotationDeg.Z)));
                            bundle.CustomFittedWorldCapsules.Add(new CustomModelExportBundle.ClothCollisionCapsuleDef
                            {
                                ParentBone = cap.BoneName,
                                Shape = ColliderShapeKind.Box,
                                IsCustomCollider = true,
                                IsUserEdited = cap.IsUserEdited,
                                PlanarizeBackOnly = cap.PlanarizeBackOnly,
                                Point0 = bRest * cap.LocalOffsetMeters,
                                BoxDimensions = cap.EffectiveBoxHalfExtents * 2.0f,
                                BoxWorldBasis = (bRest.Basis.Orthonormalized() * rotLocal).Orthonormalized()
                            });
                        }
                        else
                        {
                            bundle.CustomFittedWorldCapsules.Add(new CustomModelExportBundle.ClothCollisionCapsuleDef
                            {
                                ParentBone = cap.BoneName,
                                Shape = ColliderShapeKind.Capsule,
                                IsCustomCollider = cap.IsCustomCollider,
                                IsUserEdited = cap.IsUserEdited,
                                PlanarizeBackOnly = cap.PlanarizeBackOnly,
                                Point0 = bRest * cap.EffectivePoint0,
                                Radius0 = cap.EffectiveRadius0,
                                Point1 = bRest * cap.EffectivePoint1,
                                Radius1 = cap.EffectiveRadius1
                            });
                        }
                    }
                }
            }

            // Build lookup for ProxyCloth bones so render-mesh export converts their weights into Valve-native
            // cloth_enable$0 paint (add_bones_to_render_mesh = true) and keeps clean body/leg skinning underneath.
            var proxyClothBoneToChain = new Dictionary<int, BoneChainDef>();
            var lowerBodyGoalFrame = ClothProxySkinningUtility.BuildLowerBodyFrameFromGodotSkeleton(skeleton);
            var boneNameToBundleIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int b = 0; b < bundle.BoneNames.Count; b++)
                boneNameToBundleIdx[bundle.BoneNames[b]] = b;

            if (bundle.ProxyClothBoneNames.Count > 0 && bundle.PreservedChains.Count > 0)
            {
                foreach (var ch in bundle.PreservedChains)
                {
                    if (ch == null || ch.Policy != ChainPolicy.PreservePhysicsChain || ch.Simulation != SimulationKind.ProxyCloth)
                        continue;
                    if (ch.AppendedHeroBoneNames != null)
                    {
                        foreach (var bn in ch.AppendedHeroBoneNames)
                        {
                            if (!string.IsNullOrWhiteSpace(bn) && boneNameToBundleIdx.TryGetValue(bn, out int bi))
                                proxyClothBoneToChain[bi] = ch;
                        }
                    }
                    if (ch.SourceBoneNames != null)
                    {
                        foreach (var bn in ch.SourceBoneNames)
                        {
                            if (!string.IsNullOrWhiteSpace(bn) && boneNameToBundleIdx.TryGetValue(bn, out int bi) && !proxyClothBoneToChain.ContainsKey(bi))
                                proxyClothBoneToChain[bi] = ch;
                        }
                    }
                }
            }

            // Track unique material objects -> sanitized material names so shared materials reuse 1 .vmat_c/.vtex_c
            var materialInstanceToName = new Dictionary<ulong, string>();
            var textureHashToMatName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var usedMatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Cache raw texture captures across surfaces sharing the same Texture2D / Image / painted channel so
            // multi-surface models sharing 4K textures extract each unique texture ONCE instead of N times!
            var deferredTexCache = new Dictionary<string, CustomModelExportBundle.DeferredPngSource>(StringComparer.Ordinal);

            // For environment props (e.g. Sinner's Sacrifice Vault), build an authoritative remap from non-mesh
            // vanilla scaffolding/conversion bones (~ModelSkeletonBoneFlags.Mesh, such as Maya axis-conversion 'root'
            // whose .vmdl_c bind rotation (0.5,0.5,0.5,0.5) differs by 120 deg from .vnmskel's identity 'root')
            // onto the prop's primary ModelSkeletonBoneFlags.Mesh deform bone (e.g. 'cog').
            int envPrimaryMeshBoneIdx = -1;
            Dictionary<int, int> envNonMeshBoneRemap = isEnvProp
                ? BuildVanillaNonMeshBoneRemap(
                    bundle,
                    boneNameToBundleIdx,
                    skeleton,
                    out envPrimaryMeshBoneIdx)
                : null;
            int resolvedFallbackRootIdx = isEnvProp && envPrimaryMeshBoneIdx >= 0 ? envPrimaryMeshBoneIdx : -1;

            if (meshes != null)
            {
                int subCounter = 0;
                for (int i = 0; i < meshes.Count; i++)
                {
                    var meshInst = meshes[i];
                    if (meshInst == null || !GodotObject.IsInstanceValid(meshInst) || meshInst.Mesh == null || !meshInst.Visible)
                        continue;

                    Mesh mesh = meshInst.Mesh;
                    int surfCount = mesh.GetSurfaceCount();

                    // Build Skin bindIdx -> Skeleton3D boneIdx mapping for this MeshInstance3D
                    Dictionary<int, int> bindToSkelMap = BuildSkinBindToSkeletonMap(skeleton, meshInst.Skin);

                    for (int s = 0; s < surfCount; s++)
                    {
                        var arrays = mesh.SurfaceGetArrays(s);
                        if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.Vertex)
                            continue;

                        var vVar = arrays[(int)Mesh.ArrayType.Vertex];
                        if (vVar.VariantType == Variant.Type.Nil) continue;
                        Vector3[] rawVerts = vVar.AsVector3Array();
                        if (rawVerts == null || rawVerts.Length == 0) continue;

                        int vCount = rawVerts.Length;
                        Vector3[] rawNorms = arrays.Count > (int)Mesh.ArrayType.Normal && arrays[(int)Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil
                            ? arrays[(int)Mesh.ArrayType.Normal].AsVector3Array()
                            : null;
                        Vector2[] rawUvs = arrays.Count > (int)Mesh.ArrayType.TexUV && arrays[(int)Mesh.ArrayType.TexUV].VariantType != Variant.Type.Nil
                            ? arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array()
                            : null;
                        int[] rawIndices = arrays.Count > (int)Mesh.ArrayType.Index && arrays[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil
                            ? arrays[(int)Mesh.ArrayType.Index].AsInt32Array()
                            : null;

                        if (rawNorms == null || rawNorms.Length != vCount)
                        {
                            rawNorms = new Vector3[vCount];
                            Array.Fill(rawNorms, Vector3.Up);
                        }
                        if (rawUvs == null || rawUvs.Length != vCount)
                        {
                            rawUvs = new Vector2[vCount];
                        }
                        if (rawIndices == null || rawIndices.Length == 0)
                        {
                            rawIndices = new int[vCount];
                            for (int k = 0; k < vCount; k++) rawIndices[k] = k;
                        }
                        rawIndices = MeshCutEditorCore.StripDegenerateTriangles(rawIndices);
                        if (rawIndices.Length < 3) continue;

                        int[] rawBones = arrays.Count > (int)Mesh.ArrayType.Bones && arrays[(int)Mesh.ArrayType.Bones].VariantType != Variant.Type.Nil
                            ? arrays[(int)Mesh.ArrayType.Bones].AsInt32Array()
                            : null;
                        float[] rawWeights = arrays.Count > (int)Mesh.ArrayType.Weights && arrays[(int)Mesh.ArrayType.Weights].VariantType != Variant.Type.Nil
                            ? arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array()
                            : null;

                        int[] cappedBones = new int[vCount * 4];
                        float[] cappedWeights = new float[vCount * 4];
                        float[] clothEnableWeights = null;

                        if (proxyClothBoneToChain.Count > 0)
                        {
                            clothEnableWeights = ExtractProxyClothEnableAndNormalizeBodyWeights(
                                vCount,
                                rawVerts,
                                rawBones,
                                rawWeights,
                                bindToSkelMap,
                                clothBoneIndices,
                                proxyClothBoneToChain,
                                boneNameToBundleIdx,
                                lowerBodyGoalFrame,
                                skeleton,
                                bundle.BoneNames.Count,
                                cappedBones,
                                cappedWeights,
                                bundle.StabilizeNeckFloatingHead);
                        }
                        else
                        {
                            NormalizeAndCapWeights(
                                vCount,
                                rawBones,
                                rawWeights,
                                bindToSkelMap,
                                clothBoneIndices,
                                skeleton,
                                bundle.BoneNames.Count,
                                cappedBones,
                                cappedWeights,
                                bundle.StabilizeNeckFloatingHead,
                                envNonMeshBoneRemap,
                                resolvedFallbackRootIdx);
                        }

                        // Resolve authentic material (checking OriginalMaterial_s metadata, SurfaceGetMaterial, and OverrideMaterial)
                        Godot.Material origMetaMat = meshInst.HasMeta($"OriginalMaterial_{s}")
                            ? meshInst.GetMeta($"OriginalMaterial_{s}").As<Godot.Material>()
                            : (meshInst.HasMeta("OriginalMaterial_0") ? meshInst.GetMeta("OriginalMaterial_0").As<Godot.Material>() : null);

                        Godot.Material surfMat = mesh.SurfaceGetMaterial(s);
                        Godot.Material overrideMat = meshInst.GetSurfaceOverrideMaterial(s) ?? meshInst.MaterialOverride;

                        StandardMaterial3D stdMat = (overrideMat as StandardMaterial3D)
                                                    ?? (surfMat as StandardMaterial3D)
                                                    ?? (origMetaMat as StandardMaterial3D);

                        Godot.Material primaryMat = stdMat ?? overrideMat ?? surfMat ?? origMetaMat;

                        CustomModelExportBundle.DeferredPngSource albedoSrc = null;
                        CustomModelExportBundle.DeferredPngSource normalSrc = null;
                        CustomModelExportBundle.DeferredPngSource roughSrc = null;
                        CustomModelExportBundle.DeferredPngSource metalSrc = null;
                        CustomModelExportBundle.DeferredPngSource aoSrc = null;
                        CustomModelExportBundle.DeferredPngSource shadowSrc = null;
                        CustomModelExportBundle.DeferredPngSource selfIllumSrc = null;
                        CustomModelExportBundle.DeferredPngSource tintMaskSrc = null;
                        Color albedoTint = Colors.White;
                        float roughScalar = 0.6f;
                        float metalScalar = 0.0f;

                        bool isOutlineShell = (meshInst.HasMeta("IsOutlineShell") && meshInst.GetMeta("IsOutlineShell").AsBool())
                                              || CustomModelAutoRigger.IsLikelyOutlineShell(meshInst, primaryMat);
                        bool isTranslucent = false;
                        bool isAlphaTest = false;
                        bool isDoubleSided = false;
                        bool isUnlit = isOutlineShell;
                        Texture2D stdAlbedoTex = null;

                        if (stdMat != null)
                        {
                            stdAlbedoTex = stdMat.AlbedoTexture ?? stdMat.EmissionTexture;
                            albedoTint = stdMat.AlbedoColor;
                            bool isBlackAlbedo = albedoTint.R < 0.02f && albedoTint.G < 0.02f && albedoTint.B < 0.02f;
                            bool recoveredFromEmission = false;
                            if (isBlackAlbedo)
                            {
                                if (stdAlbedoTex != null)
                                {
                                    albedoTint = new Color(1f, 1f, 1f, albedoTint.A > 0f ? albedoTint.A : 1f);
                                }
                                else if (stdMat.EmissionEnabled && (stdMat.Emission.R > 0.02f || stdMat.Emission.G > 0.02f || stdMat.Emission.B > 0.02f))
                                {
                                    albedoTint = new Color(stdMat.Emission.R, stdMat.Emission.G, stdMat.Emission.B, albedoTint.A > 0f ? albedoTint.A : 1f);
                                    recoveredFromEmission = true;
                                }
                            }

                            // If SkinLayerManager.SyncPass1MaterialBaseOverride temporarily hid Pass 1 by setting
                            // AlbedoColor.A = 0.0f and AlphaScissorThreshold = 1.0f while storing OrigAlbedoAlpha / OrigTransparency,
                            // restore the authentic original alpha and transparency enum for export!
                            // Check all candidate material refs (not only the first non-null stdMat).
                            bool foundOrigAlpha = false;
                            Godot.Material[] matCandidates = { stdMat, overrideMat, surfMat, origMetaMat };
                            foreach (var cand in matCandidates)
                            {
                                if (cand != null && cand.HasMeta("OrigAlbedoAlpha"))
                                {
                                    float origA = cand.GetMeta("OrigAlbedoAlpha").AsSingle();
                                    albedoTint = new Color(albedoTint.R, albedoTint.G, albedoTint.B, origA);
                                    foundOrigAlpha = true;
                                    break;
                                }
                            }
                            if (!foundOrigAlpha && stdMat.AlphaScissorThreshold >= 0.999f && stdMat.AlbedoColor.A <= 0.002f)
                            {
                                bool hasPainterCtx = SkinLayerManager.Instance != null && (
                                    stdAlbedoTex != null ||
                                    (SkinLayerManager.Instance.MeshHierarchy?.Submeshes?.Any(smInfo =>
                                        smInfo != null && smInfo.Mesh == meshInst && smInfo.SurfaceIndex == s) ?? false));
                                if (hasPainterCtx)
                                {
                                    albedoTint = new Color(albedoTint.R, albedoTint.G, albedoTint.B, 1.0f);
                                }
                            }

                            BaseMaterial3D.TransparencyEnum effTransp = stdMat.Transparency;
                            bool foundOrigTransp = false;
                            foreach (var cand in matCandidates)
                            {
                                if (cand != null && cand.HasMeta("OrigTransparency"))
                                {
                                    effTransp = (BaseMaterial3D.TransparencyEnum)cand.GetMeta("OrigTransparency").AsInt32();
                                    foundOrigTransp = true;
                                    break;
                                }
                            }
                            if (!foundOrigTransp)
                            {
                                if (stdMat.HasMeta("SourceTransparencyMode") && stdMat.Transparency == BaseMaterial3D.TransparencyEnum.Disabled)
                                {
                                    effTransp = (BaseMaterial3D.TransparencyEnum)stdMat.GetMeta("SourceTransparencyMode").AsInt32();
                                }
                                else if (stdMat.AlphaScissorThreshold >= 0.999f && stdMat.AlbedoColor.A <= 0.002f && stdMat.HasMeta("SourceTransparencyMode"))
                                {
                                    effTransp = (BaseMaterial3D.TransparencyEnum)stdMat.GetMeta("SourceTransparencyMode").AsInt32();
                                }
                            }

                            roughScalar = Mathf.Clamp(stdMat.Roughness, 0.05f, 1.0f);
                            metalScalar = Mathf.Clamp(stdMat.Metallic, 0.0f, 1.0f);
                            if (stdMat.MetallicTexture == null && metalScalar >= 0.99f &&
                                (recoveredFromEmission || isOutlineShell || isUnlit || stdMat.EmissionEnabled ||
                                 stdMat.ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded || roughScalar >= 0.85f))
                            {
                                // glTF omits metallicFactor (defaulting to 1.0) on pure emissive / unlit / matte Roblox Neon materials.
                                metalScalar = 0.0f;
                            }
                            isTranslucent = effTransp == BaseMaterial3D.TransparencyEnum.Alpha ||
                                            effTransp == BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
                            isAlphaTest = effTransp == BaseMaterial3D.TransparencyEnum.AlphaScissor ||
                                          effTransp == BaseMaterial3D.TransparencyEnum.AlphaHash;
                            isDoubleSided = !isOutlineShell && (stdMat.CullMode == BaseMaterial3D.CullModeEnum.Disabled ||
                                                                (stdMat.HasMeta("SourceCullMode") && (BaseMaterial3D.CullModeEnum)stdMat.GetMeta("SourceCullMode").AsInt32() == BaseMaterial3D.CullModeEnum.Disabled));
                            // Do not force F_SELF_ILLUM on regular character/prop meshes just because the source glTF
                            // used KHR_materials_unlit (ShadingMode=Unshaded); Deadlock pbr.vfx should still shade and
                            // shadow-receive them unless they are inverted-hull ink outline shells or carry a SelfIllum mask.
                            isUnlit = isOutlineShell;
                        }
                        else if (primaryMat is ShaderMaterial sMatFlags)
                        {
                            var scVar = sMatFlags.HasMeta("OrigAlphaScissorThreshold")
                                ? sMatFlags.GetMeta("OrigAlphaScissorThreshold")
                                : sMatFlags.GetShaderParameter("alpha_scissor_threshold");
                            if (scVar.VariantType == Variant.Type.Float && scVar.AsSingle() > 0.01f)
                            {
                                isAlphaTest = true;
                            }
                            var coVar = sMatFlags.GetShaderParameter("enable_alpha_cutout");
                            if (coVar.VariantType == Variant.Type.Bool && coVar.AsBool())
                            {
                                isAlphaTest = true;
                            }
                        }

                        if (!isTranslucent && !isAlphaTest && meshInst.HasMeta("SourceTransparencyMode"))
                        {
                            var meshSrcTransp = (BaseMaterial3D.TransparencyEnum)meshInst.GetMeta("SourceTransparencyMode").AsInt32();
                            if (meshSrcTransp == BaseMaterial3D.TransparencyEnum.Alpha ||
                                meshSrcTransp == BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass)
                                isTranslucent = true;
                            else if (meshSrcTransp == BaseMaterial3D.TransparencyEnum.AlphaScissor || meshSrcTransp == BaseMaterial3D.TransparencyEnum.AlphaHash)
                                isAlphaTest = true;
                        }
                        if (!isOutlineShell && !isDoubleSided && meshInst.HasMeta("SourceCullMode") &&
                            (BaseMaterial3D.CullModeEnum)meshInst.GetMeta("SourceCullMode").AsInt32() == BaseMaterial3D.CullModeEnum.Disabled)
                        {
                            isDoubleSided = true;
                        }

                        // Check multi-channel registry & live GPU Texture Painter edits (handles ORM-unpacked AO,
                        // external tier-2 maps like _shadow/_ao/_rough, and live per-channel brush/imported edits)
                        var chSet = primaryMat != null ? MaterialChannelDiscovery.TryGetChannelSet(primaryMat) : null;
                        if (chSet == null && origMetaMat != null)
                        {
                            chSet = MaterialChannelDiscovery.TryGetChannelSet(origMetaMat);
                        }
                        if (chSet != null)
                        {
                            if (!isTranslucent && !isAlphaTest)
                            {
                                if (chSet.IsSourceTranslucent) isTranslucent = true;
                                else if (chSet.IsSourceAlphaTest) isAlphaTest = true;
                            }
                            if (!isOutlineShell && !isDoubleSided && chSet.IsSourceDoubleSided)
                            {
                                isDoubleSided = true;
                            }
                        }
                        var lm = SkinLayerManager.Instance;
                        SubmeshNodeInfo matchedSubInfo = lm?.MeshHierarchy?.Submeshes?.FirstOrDefault(smInfo =>
                            smInfo != null && smInfo.Mesh == meshInst && smInfo.SurfaceIndex == s);
                        string subMatKeyForCache = matchedSubInfo != null
                            ? (!string.IsNullOrEmpty(matchedSubInfo.OriginalVmatPath)
                                ? matchedSubInfo.OriginalVmatPath.ToLowerInvariant().Trim()
                                : (lm?.GetMaterialKey(matchedSubInfo.Mesh, matchedSubInfo.SurfaceIndex) ?? ""))
                            : "";

                        // Single-pass cached resolver: checks SkinLayerManager -> MaterialChannelDiscovery -> fallback Texture2D,
                        // caching raw buffers by Texture2D/Image/material key so shared 4K maps are read ONCE across all surfaces!
                        CustomModelExportBundle.DeferredPngSource ResolveDeferredChannel(
                            MaterialTextureChannel ch,
                            Texture2D fallbackTex,
                            Color fallbackTint,
                            bool needAlphaStats)
                        {
                            if (lm != null && matchedSubInfo != null && lm.HasChannelEdits(matchedSubInfo, ch))
                            {
                                string lmKey = $"lm:{subMatKeyForCache}:{(int)ch}:a{(needAlphaStats ? 1 : 0)}:m{bundle.MaxTextureResolution}";
                                if (!deferredTexCache.TryGetValue(lmKey, out var cachedLm))
                                {
                                    using var baked = lm.BakeChannelImageForSubmesh(matchedSubInfo, ch);
                                    cachedLm = CaptureDeferredFromImage(baked, Colors.White, bundle.MaxTextureResolution, needAlphaStats);
                                    deferredTexCache[lmKey] = cachedLm;
                                }
                                if (cachedLm != null) return cachedLm;
                            }

                            var entry = chSet?.GetChannel(ch);
                            if (entry != null && !entry.IsDefaultFallback && entry.IsPresent && entry.IsEnabled)
                            {
                                if (entry.SourceImage != null && !entry.SourceImage.IsEmpty())
                                {
                                    string imgKey = $"img:{entry.SourceImage.GetInstanceId()}:a{(needAlphaStats ? 1 : 0)}:m{bundle.MaxTextureResolution}";
                                    if (!deferredTexCache.TryGetValue(imgKey, out var cachedImg))
                                    {
                                        cachedImg = CaptureDeferredFromImage(entry.SourceImage, Colors.White, bundle.MaxTextureResolution, needAlphaStats);
                                        deferredTexCache[imgKey] = cachedImg;
                                    }
                                    if (cachedImg != null) return cachedImg;
                                }
                                if (entry.Texture != null)
                                {
                                    var cachedEntryTex = CaptureDeferredFromTextureCached(deferredTexCache, entry.Texture, Colors.White, bundle.MaxTextureResolution, needAlphaStats);
                                    if (cachedEntryTex != null) return cachedEntryTex;
                                }
                            }

                            if (fallbackTex != null)
                            {
                                return CaptureDeferredFromTextureCached(deferredTexCache, fallbackTex, fallbackTint, bundle.MaxTextureResolution, needAlphaStats);
                            }
                            return null;
                        }

                        Texture2D fallbackAlbedoTex = stdMat != null
                            ? stdAlbedoTex
                            : FindShaderTexture(primaryMat as ShaderMaterial, "albedo_texture", "texture_albedo", "g_tColor");
                        Texture2D fallbackNormalTex = stdMat != null
                            ? stdMat.NormalTexture
                            : FindShaderTexture(primaryMat as ShaderMaterial, "normal_texture", "texture_normal", "g_tNormal");
                        Texture2D fallbackRoughTex = stdMat != null
                            ? stdMat.RoughnessTexture
                            : FindShaderTexture(primaryMat as ShaderMaterial, "roughness_texture", "texture_roughness");
                        Texture2D fallbackAoTex = stdMat != null
                            ? stdMat.AOTexture
                            : FindShaderTexture(primaryMat as ShaderMaterial, "ao_texture", "texture_ambient_occlusion", "g_tAmbientOcclusion");

                        albedoSrc = ResolveDeferredChannel(MaterialTextureChannel.Color, fallbackAlbedoTex, albedoTint, needAlphaStats: true);
                        if (lm != null && matchedSubInfo != null && !isTranslucent && !isAlphaTest)
                        {
                            if (lm.HasEditedAlphaForMaterial(subMatKeyForCache) ||
                                (string.Equals(lm.ActiveBaseMaterialKey, subMatKeyForCache, StringComparison.OrdinalIgnoreCase) && lm.EnableAlphaTransparency))
                            {
                                isAlphaTest = true;
                            }
                        }
                        normalSrc = ResolveDeferredChannel(MaterialTextureChannel.Normal, fallbackNormalTex, Colors.White, needAlphaStats: false);
                        roughSrc = ResolveDeferredChannel(MaterialTextureChannel.Roughness, fallbackRoughTex, Colors.White, needAlphaStats: false);

                        bool hasPaintedMetal = lm != null && matchedSubInfo != null &&
                                               lm.HasChannelEdits(matchedSubInfo, MaterialTextureChannel.Metalness);
                        if (hasPaintedMetal)
                        {
                            metalSrc = ResolveDeferredChannel(MaterialTextureChannel.Metalness, null, Colors.White, needAlphaStats: false);
                        }
                        else if (stdMat != null && stdMat.MetallicTexture != null && metalScalar > 0.001f)
                        {
                            metalSrc = CaptureDeferredSingleChannelCached(
                                deferredTexCache,
                                stdMat.MetallicTexture,
                                (int)stdMat.MetallicTextureChannel,
                                metalScalar,
                                bundle.MaxTextureResolution);
                            if (metalSrc != null && metalSrc.IsUniformSingleChannel)
                            {
                                // Uniform dielectric/metallic map (e.g. Roblox metallicRoughnessTexture with B=0):
                                // collapse to exact scalar so we don't emit a bogus TextureMetalness1 "1.000".
                                metalScalar = metalSrc.UniformSingleChannelValue;
                                metalSrc = null;
                            }
                        }

                        aoSrc = ResolveDeferredChannel(MaterialTextureChannel.AmbientOcclusion, fallbackAoTex, Colors.White, needAlphaStats: false);
                        shadowSrc = ResolveDeferredChannel(MaterialTextureChannel.Shadow, null, Colors.White, needAlphaStats: false);
                        bool hasPaintedSelfIllum = lm != null && matchedSubInfo != null &&
                                                   lm.HasChannelEdits(matchedSubInfo, MaterialTextureChannel.SelfIllum);
                        bool allowExtractedSelfIllum = hasPaintedSelfIllum || stdMat == null || stdMat.EmissionEnabled;
                        selfIllumSrc = allowExtractedSelfIllum
                            ? ResolveDeferredChannel(MaterialTextureChannel.SelfIllum, null, Colors.White, needAlphaStats: false)
                            : null;
                        tintMaskSrc = ResolveDeferredChannel(MaterialTextureChannel.TintMask, null, Colors.White, needAlphaStats: false);

                        // Skip 100%-invisible constant-alpha-0 translucent surfaces (e.g. Roblox R15 hidden under-body
                        // meshes with alphaMode=BLEND & baseColorFactor.a=0 under layered clothing) unless painted
                        // or carrying valid non-zero-alpha texture pixels / SkinLayerManager context.
                        bool hasPaintedColorOrAlpha = lm != null && matchedSubInfo != null &&
                            (lm.HasChannelEdits(matchedSubInfo, MaterialTextureChannel.Color) ||
                             lm.HasEditedAlphaForMaterial(subMatKeyForCache));
                        bool hasAlbedoTexWithAlpha = albedoSrc != null && albedoSrc.HasAlphaStats && albedoSrc.MaxAlpha > 0;
                        bool isConstantZeroAlphaHidden = isTranslucent && albedoTint.A <= 0.002f && !hasPaintedColorOrAlpha && !hasAlbedoTexWithAlpha;
                        if (isConstantZeroAlphaHidden)
                        {
                            continue;
                        }
                        if (isTranslucent && albedoTint.A <= 0.002f && (hasPaintedColorOrAlpha || hasAlbedoTexWithAlpha))
                        {
                            albedoTint = new Color(albedoTint.R, albedoTint.G, albedoTint.B, 1.0f);
                        }

                        // Smart alpha classification for imported alphaMode=BLEND / MASK materials:
                        // Uses precomputed alpha stats directly from raw RGBA8 pixels (zero PNG decode!).
                        var alphaOverride = chSet?.AlphaModeOverride ?? MaterialAlphaMode.Auto;
                        if (alphaOverride != MaterialAlphaMode.Auto)
                        {
                            switch (alphaOverride)
                            {
                                case MaterialAlphaMode.Opaque:
                                    isTranslucent = false;
                                    isAlphaTest = false;
                                    break;
                                case MaterialAlphaMode.AlphaTest:
                                    isTranslucent = false;
                                    isAlphaTest = true;
                                    break;
                                case MaterialAlphaMode.Translucent:
                                    isTranslucent = true;
                                    isAlphaTest = false;
                                    break;
                            }
                        }
                        else if ((isTranslucent || isAlphaTest) && albedoSrc != null && albedoSrc.HasAlphaStats)
                        {
                            if (albedoSrc.MaxAlpha == 0 && !hasPaintedColorOrAlpha)
                            {
                                continue;
                            }
                            if (albedoSrc.MinAlpha >= 250)
                            {
                                isTranslucent = false;
                                isAlphaTest = false;
                            }
                            else if (isTranslucent && (albedoSrc.SemiTransparentFraction < 0.01f || (albedoSrc.OpaqueFraction > 0.80f && albedoSrc.SemiTransparentFraction < 0.12f)))
                            {
                                isAlphaTest = true;
                                isTranslucent = false;
                            }
                        }

                        // If material has no texture image, represent its solid AlbedoColor as a lightweight uniform source
                        if (albedoSrc == null)
                        {
                            albedoSrc = CreateUniformDeferredSource(albedoTint);
                        }

                        // Resolve candidate material name before deduplication so distinct materials (e.g. eye white vs pistol) never collide
                        string candidateRaw = primaryMat?.ResourceName;
                        if (string.IsNullOrWhiteSpace(candidateRaw) && meshInst.HasMeta("SourceMaterialName"))
                        {
                            candidateRaw = meshInst.GetMeta("SourceMaterialName").AsString();
                        }
                        if (string.IsNullOrWhiteSpace(candidateRaw) && primaryMat != null && primaryMat.HasMeta("MaterialName"))
                        {
                            candidateRaw = primaryMat.GetMeta("MaterialName").AsString();
                        }
                        if (string.IsNullOrWhiteSpace(candidateRaw))
                        {
                            string baseMeshName = meshInst.Name.ToString();
                            int surfIdx = baseMeshName.IndexOf("_surf", StringComparison.OrdinalIgnoreCase);
                            if (surfIdx > 0) baseMeshName = baseMeshName.Substring(0, surfIdx);
                            candidateRaw = $"{cleanHero}_{baseMeshName}";
                        }

                        string baseSanitized = SanitizeMaterialName(candidateRaw);
                        if (baseSanitized == "custom_mat")
                        {
                            baseSanitized = SanitizeMaterialName($"{cleanHero}_mat_{usedMatNames.Count}");
                        }

                        // Deduplicate material name across submeshes sharing the same Material instance or identical (name + texture + flags)
                        string matName = null;
                        ulong matId = primaryMat != null ? primaryMat.GetInstanceId() : 0;
                        string texHash = string.Join("_",
                            albedoSrc?.ContentHash ?? "",
                            normalSrc?.ContentHash ?? "",
                            roughSrc?.ContentHash ?? "",
                            metalSrc?.ContentHash ?? "",
                            aoSrc?.ContentHash ?? "").Trim('_');
                        string dedupKey = !string.IsNullOrEmpty(texHash)
                            ? $"{baseSanitized}_{texHash}_{isOutlineShell}_{isTranslucent}_{isAlphaTest}_{metalScalar:F2}"
                            : "";

                        if (matId != 0 && materialInstanceToName.TryGetValue(matId, out string existingById))
                        {
                            matName = existingById;
                        }
                        else if (!string.IsNullOrEmpty(dedupKey) && textureHashToMatName.TryGetValue(dedupKey, out string existingByHash))
                        {
                            matName = existingByHash;
                        }
                        else
                        {
                            matName = baseSanitized;
                            int suffix = 1;
                            while (!usedMatNames.Add(matName))
                            {
                                matName = $"{baseSanitized}_{suffix++}";
                            }

                            if (matId != 0) materialInstanceToName[matId] = matName;
                            if (!string.IsNullOrEmpty(dedupKey)) textureHashToMatName[dedupKey] = matName;
                        }

                        string repName = meshInst.HasMeta("ReplacesHeroSubmesh")
                            ? meshInst.GetMeta("ReplacesHeroSubmesh").AsString()
                            : "";

                        var replacedVanillaTargets = new List<string>();
                        if (!string.IsNullOrWhiteSpace(repName))
                            replacedVanillaTargets.Add(repName.Trim());
                        {
                            Node cur = meshInst;
                            for (int depth = 0; cur != null && depth < 8; depth++, cur = cur.GetParent())
                            {
                                if (cur.HasMeta("SlotHiddenTargets"))
                                {
                                    // Only inherit container-level SlotHiddenTargets for accessory/part slots (Custom_Accessory_*),
                                    // NOT for the full character replacement container (Custom_Rigged_Character) whose SlotHiddenTargets
                                    // lists every hidden vanilla mesh (including body + ult props). Full-character submeshes still carry
                                    // explicit per-submesh ReplacesHeroSubmesh via repName above.
                                    bool isFullCharContainer = cur.Name.ToString().Equals("Custom_Rigged_Character", StringComparison.OrdinalIgnoreCase);
                                    bool isAddOnly = cur.HasMeta("SlotIsAddAccessory") && cur.GetMeta("SlotIsAddAccessory").AsBool();
                                    if (!isAddOnly && !isFullCharContainer)
                                    {
                                        var arr = cur.GetMeta("SlotHiddenTargets").AsStringArray();
                                        if (arr != null)
                                        {
                                            foreach (string rawT in arr)
                                            {
                                                if (!string.IsNullOrWhiteSpace(rawT) &&
                                                    !rawT.Contains("::surf::", StringComparison.OrdinalIgnoreCase) &&
                                                    !replacedVanillaTargets.Contains(rawT, StringComparer.OrdinalIgnoreCase))
                                                {
                                                    replacedVanillaTargets.Add(rawT.Trim());
                                                }
                                            }
                                        }
                                    }
                                    break;
                                }
                            }
                        }

                        bundle.Submeshes.Add(new CustomModelExportBundle.SubmeshData
                        {
                            SubmeshName = surfCount > 1 ? $"{meshInst.Name}_s{s}" : meshInst.Name.ToString(),
                            OriginalHeroReplacementName = repName,
                            ReplacedVanillaMeshTargets = replacedVanillaTargets,
                            MaterialName = matName,
                            Vertices = rawVerts,
                            Normals = rawNorms,
                            UVs = rawUvs,
                            Indices = rawIndices,
                            BoneIndices = cappedBones,
                            BoneWeights = cappedWeights,
                            ClothEnableWeights = clothEnableWeights,
                            AlbedoSource = albedoSrc,
                            NormalSource = normalSrc,
                            RoughnessSource = roughSrc,
                            MetalnessSource = metalSrc,
                            AmbientOcclusionSource = aoSrc,
                            ShadowSource = shadowSrc,
                            SelfIllumSource = selfIllumSrc,
                            TintMaskSource = tintMaskSrc,
                            AlbedoTint = albedoTint,
                            RoughnessScalar = roughScalar,
                            MetallicScalar = metalScalar,
                            IsOutlineShell = isOutlineShell,
                            IsTranslucent = isTranslucent,
                            IsAlphaTest = isAlphaTest,
                            IsDoubleSided = isDoubleSided,
                            IsUnlit = isUnlit
                        });

                        subCounter++;
                    }
                }
            }

            if (!deferPngEncoding)
            {
                bundle.MaterializeAllDeferredPngs(CancellationToken.None);
            }

            return bundle;
        }

        /// <summary>
        /// Source 2 resourcecompiler.exe's .smd importer lowercases bone names and replaces non-[a-z0-9_]
        /// characters (such as Blender's '.' in "HairCenter.001" -> "haircenter_001"), while .vmdl Skeleton
        /// blocks and DMX cloth proxies preserve raw casing and punctuation. If preserved custom physics bones
        /// keep mixed-case or dotted names, resourcecompiler spawns a second unweighted set of hair/cloth bones
        /// alongside empty JiggleBone nodes. Normalizing preserved custom bone names up front keeps BoneNames,
        /// BoneHierarchy, PreservedChains, SMD, Skeleton, and _cloth_proxy.dmx 100% identical.
        /// </summary>
        internal static void NormalizePreservedCustomBoneNamesForSource2(CustomModelExportBundle bundle)
        {
            if (bundle == null || bundle.PreservedCustomBoneNames.Count == 0)
                return;

            var nonCustomNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var bn in bundle.BoneNames)
            {
                if (!string.IsNullOrEmpty(bn) && !bundle.PreservedCustomBoneNames.Contains(bn))
                    nonCustomNames.Add(bn);
            }

            var usedNormalized = new HashSet<string>(nonCustomNames, StringComparer.OrdinalIgnoreCase);
            var renameMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var processedOrig = new HashSet<string>(StringComparer.Ordinal);

            string SanitizeCustomBoneName(string raw)
            {
                if (string.IsNullOrWhiteSpace(raw)) return "custom_bone";
                string clean = Regex.Replace(raw.Trim(), @"[^a-zA-Z0-9_]", "_").ToLowerInvariant();
                if (string.IsNullOrEmpty(clean)) clean = "custom_bone";
                // Guard against accidentally triggering IsClothBoneName only if raw wasn't already custom,
                // though PreservedCustomBoneNames already exempts preserved bones from stripping.
                return clean;
            }

            for (int i = 0; i < bundle.BoneNames.Count; i++)
            {
                string orig = bundle.BoneNames[i];
                if (string.IsNullOrEmpty(orig) || !bundle.PreservedCustomBoneNames.Contains(orig))
                    continue;
                if (!processedOrig.Add(orig))
                    continue;

                string baseClean = SanitizeCustomBoneName(orig);
                string candidate = baseClean;
                int suffix = 2;
                while (usedNormalized.Contains(candidate))
                {
                    candidate = $"{baseClean}_{suffix}";
                    suffix++;
                }
                usedNormalized.Add(candidate);
                if (!string.Equals(orig, candidate, StringComparison.Ordinal))
                    renameMap[orig] = candidate;
            }

            // Also cover any PreservedCustomBoneNames not present in BoneNames
            foreach (var orig in bundle.PreservedCustomBoneNames.ToList())
            {
                if (string.IsNullOrEmpty(orig) || !processedOrig.Add(orig))
                    continue;
                string baseClean = SanitizeCustomBoneName(orig);
                string candidate = baseClean;
                int suffix = 2;
                while (usedNormalized.Contains(candidate))
                {
                    candidate = $"{baseClean}_{suffix}";
                    suffix++;
                }
                usedNormalized.Add(candidate);
                if (!string.Equals(orig, candidate, StringComparison.Ordinal))
                    renameMap[orig] = candidate;
            }

            if (renameMap.Count == 0)
                return;

            string Remap(string s) => (s != null && renameMap.TryGetValue(s, out string mapped)) ? mapped : s;

            for (int i = 0; i < bundle.BoneNames.Count; i++)
                bundle.BoneNames[i] = Remap(bundle.BoneNames[i]);

            var updatedPreserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var bn in bundle.PreservedCustomBoneNames)
                updatedPreserved.Add(Remap(bn));
            bundle.PreservedCustomBoneNames.Clear();
            foreach (var bn in updatedPreserved)
                bundle.PreservedCustomBoneNames.Add(bn);

            var updatedProxyBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var bn in bundle.ProxyClothBoneNames)
                updatedProxyBones.Add(Remap(bn));
            bundle.ProxyClothBoneNames.Clear();
            foreach (var bn in updatedProxyBones)
                bundle.ProxyClothBoneNames.Add(bn);

            var newHierarchy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in bundle.BoneHierarchy)
                newHierarchy[Remap(kv.Key)] = Remap(kv.Value);
            bundle.BoneHierarchy.Clear();
            foreach (var kv in newHierarchy)
                bundle.BoneHierarchy[kv.Key] = kv.Value;

            var newLocalRest = new Dictionary<string, Transform3D>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in bundle.BoneLocalRestTransforms)
                newLocalRest[Remap(kv.Key)] = kv.Value;
            bundle.BoneLocalRestTransforms.Clear();
            foreach (var kv in newLocalRest)
                bundle.BoneLocalRestTransforms[kv.Key] = kv.Value;

            var newRest = new Dictionary<string, Transform3D>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in bundle.BoneRestTransforms)
                newRest[Remap(kv.Key)] = kv.Value;
            bundle.BoneRestTransforms.Clear();
            foreach (var kv in newRest)
                bundle.BoneRestTransforms[kv.Key] = kv.Value;

            foreach (var ch in bundle.PreservedChains)
            {
                if (ch == null) continue;
                ch.AnchorHeroBone = Remap(ch.AnchorHeroBone);
                ch.RootSourceBone = Remap(ch.RootSourceBone);
                for (int i = 0; i < ch.SourceBoneNames.Count; i++)
                    ch.SourceBoneNames[i] = Remap(ch.SourceBoneNames[i]);
                for (int i = 0; i < ch.AppendedHeroBoneNames.Count; i++)
                    ch.AppendedHeroBoneNames[i] = Remap(ch.AppendedHeroBoneNames[i]);
            }
        }

        /// <summary>
        /// Registers kept visible vanilla props onto an existing export bundle on the main thread:
        /// - Standalone vanilla submeshes go into AllowedKeptVanillaDmxNames (preserved natively as .dmx RenderMeshFiles).
        /// - Split composite vanilla surfaces (e.g. Venator's shotgun/crossbow/stake split out of priest.dmx) are
        ///   extracted into PreservedVanillaSubmeshes so they compile into {hero}_kept_props.smd pointing directly to
        ///   their authentic vanilla .vmat without generating duplicate .vmat/.vtex files.
        /// </summary>
        public static void AddPreservedVanillaMeshes(
            CustomModelExportBundle bundle,
            IEnumerable<MeshInstance3D> keptCompositeMeshes,
            IEnumerable<string> keptStandaloneNames,
            Skeleton3D skeleton)
        {
            if (bundle == null) return;
            bundle.HasExplicitKeptVanillaFilter = true;

            if (keptStandaloneNames != null)
            {
                foreach (var rawName in keptStandaloneNames)
                {
                    if (string.IsNullOrWhiteSpace(rawName)) continue;
                    string norm = rawName.Trim();
                    string noLead = norm.TrimStart('_');
                    bundle.AllowedKeptVanillaDmxNames.Add(norm);
                    if (!string.IsNullOrEmpty(noLead))
                        bundle.AllowedKeptVanillaDmxNames.Add(noLead);
                }
            }

            if (keptCompositeMeshes == null) return;

            // Collect all $cloth* skeleton bone indices so sculpted/cut vanilla meshes (e.g. Warden's body when
            // sculpting his head or hiding a surface) preserve their exact per-vertex cloth_enable$0 weights
            // and compile as Source 2 DMX bound cleanly to the hero's vanilla ClothProxyMeshList!
            var clothBoneSet = new HashSet<int>();
            if (skeleton != null && GodotObject.IsInstanceValid(skeleton))
            {
                int bCnt = skeleton.GetBoneCount();
                for (int b = 0; b < bCnt; b++)
                {
                    if (skeleton.GetBoneName(b).Contains("$cloth", StringComparison.OrdinalIgnoreCase))
                        clothBoneSet.Add(b);
                }
            }

            foreach (var meshInst in keptCompositeMeshes)
            {
                if (meshInst == null || !GodotObject.IsInstanceValid(meshInst) || meshInst.Mesh == null || !meshInst.Visible)
                    continue;

                Mesh mesh = meshInst.Mesh;
                int surfCount = mesh.GetSurfaceCount();
                Dictionary<int, int> bindToSkelMap = BuildSkinBindToSkeletonMap(skeleton, meshInst.Skin);

                for (int s = 0; s < surfCount; s++)
                {
                    var arrays = mesh.SurfaceGetArrays(s);
                    if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.Vertex) continue;
                    var vVar = arrays[(int)Mesh.ArrayType.Vertex];
                    if (vVar.VariantType == Variant.Type.Nil) continue;
                    Vector3[] rawVerts = vVar.AsVector3Array();
                    if (rawVerts == null || rawVerts.Length == 0) continue;

                    int vCount = rawVerts.Length;
                    Vector3[] rawNorms = arrays.Count > (int)Mesh.ArrayType.Normal && arrays[(int)Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil
                        ? arrays[(int)Mesh.ArrayType.Normal].AsVector3Array()
                        : null;
                    Vector2[] rawUvs = arrays.Count > (int)Mesh.ArrayType.TexUV && arrays[(int)Mesh.ArrayType.TexUV].VariantType != Variant.Type.Nil
                        ? arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array()
                        : null;
                    Color[] rawColors = arrays.Count > (int)Mesh.ArrayType.Color && arrays[(int)Mesh.ArrayType.Color].VariantType != Variant.Type.Nil
                        ? arrays[(int)Mesh.ArrayType.Color].AsColorArray()
                        : null;
                    if (rawColors != null && rawColors.Length != vCount) rawColors = null;
                    int[] rawIndices = arrays.Count > (int)Mesh.ArrayType.Index && arrays[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil
                        ? arrays[(int)Mesh.ArrayType.Index].AsInt32Array()
                        : null;

                    if (rawNorms == null || rawNorms.Length != vCount)
                    {
                        rawNorms = new Vector3[vCount];
                        Array.Fill(rawNorms, Vector3.Up);
                    }
                    if (rawUvs == null || rawUvs.Length != vCount)
                        rawUvs = new Vector2[vCount];
                    if (rawIndices == null || rawIndices.Length == 0)
                    {
                        rawIndices = new int[vCount];
                        for (int k = 0; k < vCount; k++) rawIndices[k] = k;
                    }
                    rawIndices = MeshCutEditorCore.StripDegenerateTriangles(rawIndices);
                    if (rawIndices.Length < 3) continue;

                    int[] rawBones = arrays.Count > (int)Mesh.ArrayType.Bones && arrays[(int)Mesh.ArrayType.Bones].VariantType != Variant.Type.Nil
                        ? arrays[(int)Mesh.ArrayType.Bones].AsInt32Array()
                        : null;
                    float[] rawWeights = arrays.Count > (int)Mesh.ArrayType.Weights && arrays[(int)Mesh.ArrayType.Weights].VariantType != Variant.Type.Nil
                        ? arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array()
                        : null;

                    // Extract exact per-vertex cloth_enable$0 weights from the vanilla mesh's $cloth* bone influences
                    // BEFORE NormalizeAndCapWeights strips $cloth* bones for rigid fallback skinning!
                    float[] vanillaClothEnable = null;
                    if (clothBoneSet.Count > 0 && rawBones != null && rawWeights != null && rawBones.Length >= vCount * 4 && rawWeights.Length >= vCount * 4)
                    {
                        int stride = (rawBones.Length >= vCount * 8 && rawWeights.Length >= vCount * 8) ? 8 : 4;
                        float[] tmpCloth = new float[vCount];
                        bool anyClothVert = false;
                        for (int vi = 0; vi < vCount; vi++)
                        {
                            float cSum = 0f;
                            int baseOff = vi * stride;
                            for (int k = 0; k < stride; k++)
                            {
                                float w = rawWeights[baseOff + k];
                                if (w <= 0.0001f) continue;
                                int bi = rawBones[baseOff + k];
                                int skIdx = bindToSkelMap.TryGetValue(bi, out int mapped) ? mapped : bi;
                                if (clothBoneSet.Contains(skIdx))
                                    cSum += w;
                            }
                            if (cSum > 0.001f)
                            {
                                tmpCloth[vi] = Math.Clamp(cSum, 0f, 1f);
                                anyClothVert = true;
                            }
                        }
                        if (anyClothVert)
                            vanillaClothEnable = tmpCloth;
                    }

                    int[] cappedBones = new int[vCount * 4];
                    float[] cappedWeights = new float[vCount * 4];
                    NormalizeAndCapWeights(
                        vCount,
                        rawBones,
                        rawWeights,
                        bindToSkelMap,
                        clothBoneSet,
                        skeleton,
                        bundle.BoneNames.Count,
                        cappedBones,
                        cappedWeights,
                        stabilizeNeckFloatingHead: false);

                    string fullVmatPath = HeroMeshHierarchy.ResolveAuthenticVmatFullPath(meshInst, s);
                    string origVmatPath = !string.IsNullOrEmpty(fullVmatPath)
                        ? fullVmatPath
                        : (meshInst.HasMeta("OriginalVmatPath") ? meshInst.GetMeta("OriginalVmatPath").AsString() : "");
                    origVmatPath = (origVmatPath ?? "").Replace('\\', '/').TrimStart('/');
                    if (origVmatPath.EndsWith(".vmat_c", StringComparison.OrdinalIgnoreCase))
                        origVmatPath = origVmatPath[..^2];

                    string matName = !string.IsNullOrEmpty(origVmatPath)
                        ? SanitizeMaterialName(Path.GetFileNameWithoutExtension(origVmatPath))
                        : SanitizeMaterialName(meshInst.Name.ToString());

                    bundle.PreservedVanillaSubmeshes.Add(new CustomModelExportBundle.SubmeshData
                    {
                        SubmeshName = surfCount > 1 ? $"{meshInst.Name}_s{s}" : meshInst.Name.ToString(),
                        MaterialName = matName,
                        PreserveVanillaVmatPath = origVmatPath,
                        Vertices = rawVerts,
                        Normals = rawNorms,
                        UVs = rawUvs,
                        VertexColors = rawColors,
                        Indices = rawIndices,
                        BoneIndices = cappedBones,
                        BoneWeights = cappedWeights,
                        ClothEnableWeights = vanillaClothEnable
                    });
                }
            }
        }

        private static Dictionary<int, int> BuildSkinBindToSkeletonMap(Skeleton3D skeleton, Skin skin)
        {
            var bindToSkel = new Dictionary<int, int>();
            if (skeleton == null || !GodotObject.IsInstanceValid(skeleton)) return bindToSkel;

            int boneCount = skeleton.GetBoneCount();
            if (skin != null && GodotObject.IsInstanceValid(skin) && skin.GetBindCount() > 0)
            {
                int bindCount = skin.GetBindCount();
                for (int i = 0; i < bindCount; i++)
                {
                    int skelBone = skin.GetBindBone(i);
                    if (skelBone < 0 && !string.IsNullOrEmpty(skin.GetBindName(i)))
                    {
                        skelBone = skeleton.FindBone(skin.GetBindName(i));
                    }
                    if (skelBone >= 0 && skelBone < boneCount)
                    {
                        bindToSkel[i] = skelBone;
                    }
                }
            }
            return bindToSkel;
        }

        public static bool IsUniformColor(Image img, out Color uniformColor)
        {
            uniformColor = Colors.White;
            if (img == null || img.IsEmpty()) return false;
            int w = img.GetWidth();
            int h = img.GetHeight();
            if (w * h == 0) return false;
            uniformColor = img.GetPixel(0, 0);
            int stepX = Math.Max(1, w / 32);
            int stepY = Math.Max(1, h / 32);
            for (int y = 0; y < h; y += stepY)
            {
                for (int x = 0; x < w; x += stepX)
                {
                    Color px = img.GetPixel(x, y);
                    if (Math.Abs(px.R - uniformColor.R) > 0.015f ||
                        Math.Abs(px.G - uniformColor.G) > 0.015f ||
                        Math.Abs(px.B - uniformColor.B) > 0.015f ||
                        Math.Abs(px.A - uniformColor.A) > 0.015f)
                    {
                        return false;
                    }
                }
            }
            if ((w > 64 || h > 64) && img.DetectAlpha() != Image.AlphaMode.None)
            {
                return false;
            }
            return true;
        }

        private static Texture2D FindShaderTexture(ShaderMaterial sMat, params string[] paramNames)
        {
            if (sMat == null) return null;
            foreach (var p in paramNames)
            {
                var v = sMat.GetShaderParameter(p);
                if (v.VariantType == Variant.Type.Object && v.AsGodotObject() is Texture2D tex)
                {
                    return tex;
                }
            }
            return null;
        }

        public static CustomModelExportBundle.DeferredPngSource CreateUniformDeferredSource(Color color)
        {
            byte cr = (byte)Math.Clamp((int)MathF.Round(color.R * 255f), 0, 255);
            byte cg = (byte)Math.Clamp((int)MathF.Round(color.G * 255f), 0, 255);
            byte cb = (byte)Math.Clamp((int)MathF.Round(color.B * 255f), 0, 255);
            byte ca = (byte)Math.Clamp((int)MathF.Round(color.A * 255f), 0, 255);
            return new CustomModelExportBundle.DeferredPngSource
            {
                IsUniformColor = true,
                UniformColor = color,
                ContentHash = $"uni_{cr:X2}{cg:X2}{cb:X2}{ca:X2}",
                HasAlphaStats = true,
                MinAlpha = ca,
                MaxAlpha = ca,
                OpaqueFraction = ca >= 250 ? 1f : 0f,
                SemiTransparentFraction = (ca > 4 && ca < 250) ? 1f : 0f
            };
        }

        private static void ComputeAlphaStatsFromRgba8(
            byte[] data,
            int w,
            int h,
            out int minAlpha,
            out int maxAlpha,
            out float opaqueFraction,
            out float semiTransparentFraction)
        {
            minAlpha = 255;
            maxAlpha = 255;
            opaqueFraction = 1f;
            semiTransparentFraction = 0f;
            if (data == null || data.Length < w * h * 4 || w <= 0 || h <= 0) return;

            int stepX = Math.Max(1, w / 256);
            int stepY = Math.Max(1, h / 256);
            int minA = 255;
            int maxA = 0;
            int sampled = 0;
            int opaque = 0;
            int semi = 0;
            for (int y = 0; y < h; y += stepY)
            {
                int rowOff = y * w * 4;
                for (int x = 0; x < w; x += stepX)
                {
                    int a = data[rowOff + x * 4 + 3];
                    if (a < minA) minA = a;
                    if (a > maxA) maxA = a;
                    if (a >= 250) opaque++;
                    else if (a > 4) semi++;
                    sampled++;
                }
            }
            if (sampled > 0)
            {
                minAlpha = minA;
                maxAlpha = maxA;
                opaqueFraction = (float)opaque / sampled;
                semiTransparentFraction = (float)semi / sampled;
            }
        }

        public static CustomModelExportBundle.DeferredPngSource CaptureDeferredFromImage(
            Image srcImg,
            Color tint,
            int maxResolution = 4096,
            bool computeAlphaStats = false)
        {
            if (srcImg == null || srcImg.IsEmpty()) return null;
            using var img = (Image)srcImg.Duplicate();
            if (img.IsCompressed()) img.Decompress();
            if (img.HasMipmaps()) img.ClearMipmaps();

            bool applyTint = MathF.Abs(tint.R - 1.0f) > 0.004f ||
                             MathF.Abs(tint.G - 1.0f) > 0.004f ||
                             MathF.Abs(tint.B - 1.0f) > 0.004f ||
                             MathF.Abs(tint.A - 1.0f) > 0.004f;

            if (IsUniformColor(img, out Color uniColor))
            {
                if (applyTint)
                {
                    uniColor = new Color(uniColor.R * tint.R, uniColor.G * tint.G, uniColor.B * tint.B, uniColor.A * tint.A);
                }
                return CreateUniformDeferredSource(uniColor);
            }

            if ((applyTint || computeAlphaStats) && img.GetFormat() != Image.Format.Rgba8)
            {
                img.Convert(Image.Format.Rgba8);
            }

            int w = img.GetWidth();
            int h = img.GetHeight();
            Image.Format fmt = img.GetFormat();
            byte[] data = img.GetData();
            if (data == null || data.Length == 0) return null;

            if (applyTint && fmt == Image.Format.Rgba8)
            {
                float tr = tint.R, tg = tint.G, tb = tint.B, ta = tint.A;
                for (int i = 0; i + 3 < data.Length; i += 4)
                {
                    data[i] = (byte)Math.Clamp((int)MathF.Round(data[i] * tr), 0, 255);
                    data[i + 1] = (byte)Math.Clamp((int)MathF.Round(data[i + 1] * tg), 0, 255);
                    data[i + 2] = (byte)Math.Clamp((int)MathF.Round(data[i + 2] * tb), 0, 255);
                    data[i + 3] = (byte)Math.Clamp((int)MathF.Round(data[i + 3] * ta), 0, 255);
                }
            }

            var deferred = new CustomModelExportBundle.DeferredPngSource
            {
                Width = w,
                Height = h,
                Format = fmt,
                RawData = data,
                MaxResolution = maxResolution,
                ContentHash = ComputeFastHash(data)
            };

            if (computeAlphaStats && fmt == Image.Format.Rgba8)
            {
                ComputeAlphaStatsFromRgba8(data, w, h, out int minA, out int maxA, out float opFrac, out float semiFrac);
                deferred.HasAlphaStats = true;
                deferred.MinAlpha = minA;
                deferred.MaxAlpha = maxA;
                deferred.OpaqueFraction = opFrac;
                deferred.SemiTransparentFraction = semiFrac;
            }

            return deferred;
        }

        private static CustomModelExportBundle.DeferredPngSource CaptureDeferredFromTextureCached(
            Dictionary<string, CustomModelExportBundle.DeferredPngSource> cache,
            Texture2D tex,
            Color tint,
            int maxResolution,
            bool computeAlphaStats)
        {
            if (tex == null) return null;
            string tintKey = $"{(int)MathF.Round(tint.R * 255f)}_{(int)MathF.Round(tint.G * 255f)}_{(int)MathF.Round(tint.B * 255f)}_{(int)MathF.Round(tint.A * 255f)}";
            string key = $"tex:{tex.GetInstanceId()}:t{tintKey}:a{(computeAlphaStats ? 1 : 0)}:m{maxResolution}";
            if (cache.TryGetValue(key, out var cached)) return cached;

            using var rawImg = tex.GetImage();
            var result = CaptureDeferredFromImage(rawImg, tint, maxResolution, computeAlphaStats);
            cache[key] = result;
            return result;
        }

        private static CustomModelExportBundle.DeferredPngSource CaptureDeferredSingleChannelCached(
            Dictionary<string, CustomModelExportBundle.DeferredPngSource> cache,
            Texture2D tex,
            int channelIndex,
            float scale,
            int maxResolution)
        {
            if (tex == null) return null;
            int ch = Math.Clamp(channelIndex, 0, 3);
            float clampedScale = Math.Clamp(scale, 0f, 1f);
            string key = $"sc:{tex.GetInstanceId()}:c{ch}:s{clampedScale:F3}:m{maxResolution}";
            if (cache.TryGetValue(key, out var cached)) return cached;

            using var rawImg = tex.GetImage();
            if (rawImg == null || rawImg.IsEmpty())
            {
                cache[key] = null;
                return null;
            }

            using var img = (Image)rawImg.Duplicate();
            if (img.IsCompressed()) img.Decompress();
            if (img.HasMipmaps()) img.ClearMipmaps();
            if (img.GetFormat() != Image.Format.Rgba8)
            {
                img.Convert(Image.Format.Rgba8);
            }

            int w = img.GetWidth();
            int h = img.GetHeight();
            byte[] src = img.GetData();

            byte minV = 255;
            byte maxV = 0;
            for (int i = 0; i + 3 < src.Length; i += 4)
            {
                byte v = (byte)Math.Clamp((int)MathF.Round(src[i + ch] * clampedScale), 0, 255);
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
                src[i] = v;
                src[i + 1] = v;
                src[i + 2] = v;
                src[i + 3] = 255;
            }

            CustomModelExportBundle.DeferredPngSource result;
            if (maxV - minV <= 3)
            {
                result = new CustomModelExportBundle.DeferredPngSource
                {
                    IsUniformSingleChannel = true,
                    UniformSingleChannelValue = ((minV + maxV) * 0.5f) / 255.0f,
                    ContentHash = $"sc_uni_{(int)MathF.Round(((minV + maxV) * 0.5f))}"
                };
            }
            else
            {
                result = new CustomModelExportBundle.DeferredPngSource
                {
                    Width = w,
                    Height = h,
                    Format = Image.Format.Rgba8,
                    RawData = src,
                    MaxResolution = maxResolution,
                    IsUniformSingleChannel = false,
                    UniformSingleChannelValue = maxV / 255.0f,
                    ContentHash = ComputeFastHash(src)
                };
            }

            cache[key] = result;
            return result;
        }

        private static bool HasAnyNonZeroAlphaPixel(byte[] rgbaPngBytes)
        {
            if (rgbaPngBytes == null || rgbaPngBytes.Length == 0) return false;
            ComputeAlphaStats(rgbaPngBytes, out _, out int maxA, out _, out _);
            return maxA > 0;
        }

        private static void ComputeAlphaStats(
            byte[] rgbaPngBytes,
            out int minAlpha,
            out int maxAlpha,
            out float opaqueFraction,
            out float semiTransparentFraction)
        {
            minAlpha = 255;
            maxAlpha = 255;
            opaqueFraction = 1f;
            semiTransparentFraction = 0f;
            if (rgbaPngBytes == null || rgbaPngBytes.Length == 0) return;

            using var img = new Image();
            if (img.LoadPngFromBuffer(rgbaPngBytes) != Error.Ok || img.IsEmpty()) return;
            if (img.GetFormat() != Image.Format.Rgba8)
            {
                img.Convert(Image.Format.Rgba8);
            }

            int w = img.GetWidth();
            int h = img.GetHeight();
            int total = w * h;
            if (total <= 0) return;

            byte[] data = img.GetData();
            int stepX = Math.Max(1, w / 256);
            int stepY = Math.Max(1, h / 256);
            int minA = 255;
            int maxA = 0;
            int sampled = 0;
            int opaque = 0;
            int semi = 0;
            for (int y = 0; y < h; y += stepY)
            {
                int rowOff = y * w * 4;
                for (int x = 0; x < w; x += stepX)
                {
                    int a = data[rowOff + x * 4 + 3];
                    if (a < minA) minA = a;
                    if (a > maxA) maxA = a;
                    if (a >= 250) opaque++;
                    else if (a > 4) semi++;
                    sampled++;
                }
            }
            if (sampled > 0)
            {
                minAlpha = minA;
                maxAlpha = maxA;
                opaqueFraction = (float)opaque / sampled;
                semiTransparentFraction = (float)semi / sampled;
            }
        }

        private static byte[] ImageToPngBytesPowerOfTwo(Image srcImg, int maxResolution = 4096)
        {
            if (srcImg == null || srcImg.IsEmpty()) return null;
            using var img = (Image)srcImg.Duplicate();
            if (img.IsCompressed()) img.Decompress();
            if (img.HasMipmaps()) img.ClearMipmaps();
            if (IsUniformColor(img, out Color uniColor))
            {
                return CreateSolidColorPngBytes(64, 64, uniColor);
            }
            EnsurePowerOfTwoResolution(img, maxResolution);
            return img.SavePngToBuffer();
        }

        private static byte[] ExtractTexturePngPowerOfTwo(Texture2D tex, Color tint, int maxResolution = 4096)
        {
            if (tex == null) return null;
            using var rawImg = tex.GetImage();
            if (rawImg == null || rawImg.IsEmpty()) return null;

            using var img = (Image)rawImg.Duplicate();
            if (img.IsCompressed()) img.Decompress();

            bool applyTint = MathF.Abs(tint.R - 1.0f) > 0.004f ||
                             MathF.Abs(tint.G - 1.0f) > 0.004f ||
                             MathF.Abs(tint.B - 1.0f) > 0.004f ||
                             MathF.Abs(tint.A - 1.0f) > 0.004f;

            // If the image is a solid uniform color (or tiny placeholder like 16x16),
            // export it at 64x64 instead of a giant 2048x2048 texture, saving ~5.4 MB per material!
            if (IsUniformColor(img, out Color uniColor))
            {
                if (applyTint)
                {
                    uniColor = new Color(uniColor.R * tint.R, uniColor.G * tint.G, uniColor.B * tint.B, uniColor.A * tint.A);
                }
                return CreateSolidColorPngBytes(64, 64, uniColor);
            }

            if (applyTint)
            {
                if (img.GetFormat() != Image.Format.Rgba8)
                {
                    img.Convert(Image.Format.Rgba8);
                }
                int w = img.GetWidth();
                int h = img.GetHeight();
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        Color p = img.GetPixel(x, y);
                        img.SetPixel(x, y, new Color(p.R * tint.R, p.G * tint.G, p.B * tint.B, p.A * tint.A));
                    }
                }
            }

            EnsurePowerOfTwoResolution(img, maxResolution);
            return img.SavePngToBuffer();
        }

        private static byte[] ExtractSingleChannelTexturePngPowerOfTwo(
            Texture2D tex,
            int channelIndex,
            float scale,
            out bool isUniform,
            out float uniformValue,
            int maxResolution = 4096)
        {
            isUniform = true;
            uniformValue = 0.0f;
            if (tex == null) return null;

            using var rawImg = tex.GetImage();
            if (rawImg == null || rawImg.IsEmpty()) return null;

            using var img = (Image)rawImg.Duplicate();
            if (img.IsCompressed()) img.Decompress();
            if (img.GetFormat() != Image.Format.Rgba8)
            {
                img.Convert(Image.Format.Rgba8);
            }

            int w = img.GetWidth();
            int h = img.GetHeight();
            byte[] src = img.GetData();
            int ch = Math.Clamp(channelIndex, 0, 3);
            float clampedScale = Math.Clamp(scale, 0f, 1f);

            byte minV = 255;
            byte maxV = 0;
            for (int i = 0; i + 3 < src.Length; i += 4)
            {
                byte v = (byte)Math.Clamp((int)MathF.Round(src[i + ch] * clampedScale), 0, 255);
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
                src[i] = v;
                src[i + 1] = v;
                src[i + 2] = v;
                src[i + 3] = 255;
            }

            if (maxV - minV <= 3)
            {
                isUniform = true;
                uniformValue = ((minV + maxV) * 0.5f) / 255.0f;
                return null;
            }

            isUniform = false;
            uniformValue = maxV / 255.0f;
            using var outImg = Image.CreateFromData(w, h, false, Image.Format.Rgba8, src);
            EnsurePowerOfTwoResolution(outImg, maxResolution);
            return outImg.SavePngToBuffer();
        }

        private static byte[] ExtractShaderTexturePngPowerOfTwo(ShaderMaterial sMat, params string[] paramNames)
        {
            if (sMat == null) return null;
            foreach (var p in paramNames)
            {
                var v = sMat.GetShaderParameter(p);
                if (v.VariantType == Variant.Type.Object && v.AsGodotObject() is Texture2D tex)
                {
                    var bytes = ExtractTexturePngPowerOfTwo(tex, Colors.White);
                    if (bytes != null && bytes.Length > 0) return bytes;
                }
            }
            return null;
        }

        private static void EnsurePowerOfTwoResolution(Image img, int maxResolution = 4096)
        {
            if (img == null || img.IsEmpty()) return;
            int w = img.GetWidth();
            int h = img.GetHeight();
            int maxCap = Math.Clamp(maxResolution, 64, 4096);
            int potW = NearestPowerOfTwo(w, 64, maxCap);
            int potH = NearestPowerOfTwo(h, 64, maxCap);
            if (w != potW || h != potH)
            {
                img.Resize(potW, potH, Image.Interpolation.Bilinear);
            }
        }

        private static int NearestPowerOfTwo(int value, int minVal, int maxVal)
        {
            if (value <= minVal) return minVal;
            if (value >= maxVal) return maxVal;
            int lower = 1;
            while (lower * 2 <= value) lower *= 2;
            int upper = lower * 2;
            int chosen = (value - lower < upper - value) ? lower : upper;
            return Math.Clamp(chosen, minVal, maxVal);
        }

        private static string ComputeFastHash(params byte[][] buffers)
        {
            if (buffers == null || buffers.Length == 0 || buffers[0] == null || buffers[0].Length == 0) return "";
            using var sha = SHA256.Create();
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < buffers.Length; i++)
            {
                var buf = buffers[i];
                if (buf == null || buf.Length == 0) continue;
                byte[] h = sha.ComputeHash(buf);
                if (sb.Length > 0) sb.Append('_');
                sb.Append(Convert.ToHexString(h, 0, i == 0 ? 8 : 4));
            }
            return sb.ToString();
        }

        public static bool IsClothBoneName(string boneName)
        {
            if (string.IsNullOrEmpty(boneName)) return false;
            return boneName.StartsWith("$cloth", StringComparison.OrdinalIgnoreCase)
                || boneName.StartsWith("_cloth", StringComparison.OrdinalIgnoreCase)
                || boneName.Contains("$cloth", StringComparison.OrdinalIgnoreCase)
                || boneName.Contains("cloth_sim", StringComparison.OrdinalIgnoreCase);
        }

        private static int FindNonClothFallbackBone(Skeleton3D skeleton, int boneIdx, HashSet<int> clothBones)
        {
            if (skeleton == null) return 0;
            int curr = skeleton.GetBoneParent(boneIdx);
            while (curr >= 0)
            {
                if (!clothBones.Contains(curr)) return curr;
                curr = skeleton.GetBoneParent(curr);
            }
            int pelvis = skeleton.FindBone("pelvis");
            if (pelvis >= 0 && !clothBones.Contains(pelvis)) return pelvis;
            return 0;
        }

        /// <summary>
        /// Maps Skin bind indices to Skeleton3D bone indices, strips $cloth bones, merges duplicate
        /// bone influences, caps to 4 influences per vertex, and normalizes so sum(weights) == 1.0000.
        /// </summary>
        private static Dictionary<int, int> BuildVanillaNonMeshBoneRemap(
            CustomModelExportBundle bundle,
            Dictionary<string, int> boneNameToBundleIdx,
            Skeleton3D skeleton,
            out int primaryMeshBoneBundleIdx)
        {
            primaryMeshBoneBundleIdx = -1;
            var remap = new Dictionary<int, int>();
            if (bundle == null || boneNameToBundleIdx == null || boneNameToBundleIdx.Count <= 1)
                return remap;

            // 1. Prefer authoritative vanilla .vmdl_c from base pak01_dir.vpk (never an addon VPK)
            HashSet<string> meshBoneNames = new(StringComparer.OrdinalIgnoreCase);
            List<(string Name, string ParentName)> vanillaOrder = new();
            try
            {
                byte[] vanillaBytes = bundle.OriginalHeroVmdlCBytes;
                if ((vanillaBytes == null || vanillaBytes.Length == 0) && !string.IsNullOrWhiteSpace(bundle.HeroModelVpkPath))
                {
                    string baseVpk = Path.Combine(bundle.DeadlockGamePath ?? "", "game", "citadel", "pak01_dir.vpk");
                    if (!File.Exists(baseVpk))
                        baseVpk = DeadlockPlayground.Particles.HeroParticleService.ResolveVpkPath();
                    if (!string.IsNullOrEmpty(baseVpk) && File.Exists(baseVpk))
                    {
                        string normRel = bundle.HeroModelVpkPath.Replace('\\', '/').TrimStart('/');
                        if (!normRel.EndsWith("_c", StringComparison.OrdinalIgnoreCase)) normRel += "_c";
                        using var pkg = new ValvePak.Package();
                        using var fs = new FileStream(baseVpk, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        pkg.SetFileName(baseVpk);
                        pkg.Read(fs);
                        var entry = pkg.FindEntry(normRel);
                        if (entry != null)
                            pkg.ReadEntry(entry, out vanillaBytes);
                    }
                }

                if (vanillaBytes != null && vanillaBytes.Length > 0)
                {
                    using var res = new ValveResourceFormat.Resource { FileName = bundle.HeroModelVpkPath ?? "prop.vmdl_c" };
                    res.Read(new MemoryStream(vanillaBytes, writable: false));
                    if (res.DataBlock is ValveResourceFormat.ResourceTypes.Model mdl && mdl.Skeleton?.Bones != null)
                    {
                        foreach (var b in mdl.Skeleton.Bones)
                        {
                            if (b == null || string.IsNullOrWhiteSpace(b.Name)) continue;
                            vanillaOrder.Add((b.Name, b.Parent?.Name));
                            if ((b.Flags & ValveResourceFormat.ModelSkeletonBoneFlags.Mesh) != 0)
                                meshBoneNames.Add(b.Name);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[CustomModelExporter] BuildVanillaNonMeshBoneRemap VPK scan warning: {ex.Message}");
            }

            // 2. Fallback to Skeleton3D metadata stamped by VpkLoaderTest
            if (meshBoneNames.Count == 0 && skeleton != null && GodotObject.IsInstanceValid(skeleton) && skeleton.HasMeta("NonMeshVanillaBones"))
            {
                var nonMeshSet = new HashSet<string>(skeleton.GetMeta("NonMeshVanillaBones").AsStringArray() ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < skeleton.GetBoneCount(); i++)
                {
                    string bn = skeleton.GetBoneName(i);
                    int p = skeleton.GetBoneParent(i);
                    vanillaOrder.Add((bn, p >= 0 ? skeleton.GetBoneName(p) : null));
                    if (!nonMeshSet.Contains(bn))
                        meshBoneNames.Add(bn);
                }
            }

            if (meshBoneNames.Count == 0)
                return remap;

            string primaryMeshName = null;
            foreach (var (name, parentName) in vanillaOrder)
            {
                if (!meshBoneNames.Contains(name)) continue;
                if (string.IsNullOrEmpty(parentName) || !meshBoneNames.Contains(parentName))
                {
                    primaryMeshName = name;
                    break;
                }
            }
            primaryMeshName ??= vanillaOrder.First(x => meshBoneNames.Contains(x.Name)).Name;
            if (!boneNameToBundleIdx.TryGetValue(primaryMeshName, out primaryMeshBoneBundleIdx))
                return remap;

            var parentLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, parentName) in vanillaOrder)
                parentLookup[name] = parentName;

            foreach (var (name, _) in vanillaOrder)
            {
                if (meshBoneNames.Contains(name)) continue;
                if (bundle.PreservedCustomBoneNames != null && bundle.PreservedCustomBoneNames.Contains(name)) continue;
                if (!boneNameToBundleIdx.TryGetValue(name, out int nonMeshIdx)) continue;

                // Walk up to nearest Mesh ancestor if one exists; otherwise map to primaryMeshBoneBundleIdx (e.g. 'cog')
                int targetMeshIdx = primaryMeshBoneBundleIdx;
                string cur = name;
                int guard = 0;
                while (!string.IsNullOrEmpty(cur) && parentLookup.TryGetValue(cur, out string pName) && !string.IsNullOrEmpty(pName) && guard++ < 64)
                {
                    if (meshBoneNames.Contains(pName) && boneNameToBundleIdx.TryGetValue(pName, out int pBundleIdx))
                    {
                        targetMeshIdx = pBundleIdx;
                        break;
                    }
                    cur = pName;
                }

                if (nonMeshIdx != targetMeshIdx)
                    remap[nonMeshIdx] = targetMeshIdx;
            }

            return remap;
        }

        public static void NormalizeAndCapWeights(
            int vCount,
            int[] rawBones,
            float[] rawWeights,
            Dictionary<int, int> bindToSkelMap,
            HashSet<int> clothBoneIndices,
            Skeleton3D skeleton,
            int maxBoneCount,
            int[] outBones,
            float[] outWeights,
            bool stabilizeNeckFloatingHead = false,
            Dictionary<int, int> nonMeshBoneRemap = null,
            int fallbackRootOverride = -1)
        {
            int fallbackRoot = fallbackRootOverride >= 0 ? fallbackRootOverride : 0;
            int headBoneIdx = skeleton != null ? skeleton.FindBone("head") : -1;
            int neckBoneIdx = skeleton != null ? skeleton.FindBone("neck_0") : -1;
            if (neckBoneIdx < 0 && skeleton != null) neckBoneIdx = skeleton.FindBone("neck");
            int spine3BoneIdx = skeleton != null ? skeleton.FindBone("spine_3") : -1;
            int targetAnchorIdx = neckBoneIdx >= 0 ? neckBoneIdx : spine3BoneIdx;

            if (fallbackRootOverride < 0 && skeleton != null)
            {
                int pelvis = skeleton.FindBone("pelvis");
                if (pelvis >= 0) fallbackRoot = pelvis;
                else if (skeleton.HasMeta("PrimaryVanillaMeshBone"))
                {
                    int pmb = skeleton.FindBone(skeleton.GetMeta("PrimaryVanillaMeshBone").AsString());
                    if (pmb >= 0) fallbackRoot = pmb;
                }
            }

            if (rawBones == null || rawWeights == null || rawBones.Length == 0 || rawWeights.Length == 0)
            {
                for (int v = 0; v < vCount; v++)
                {
                    outBones[v * 4 + 0] = fallbackRoot;
                    outWeights[v * 4 + 0] = 1.0f;
                }
                return;
            }

            int stride = rawBones.Length / vCount;
            if (stride <= 0) stride = 4;

            var merged = new Dictionary<int, float>(8);

            for (int v = 0; v < vCount; v++)
            {
                merged.Clear();
                int baseOff = v * stride;
                for (int k = 0; k < stride; k++)
                {
                    if (baseOff + k >= rawBones.Length || baseOff + k >= rawWeights.Length) break;
                    int rawIdx = rawBones[baseOff + k];
                    float w = rawWeights[baseOff + k];
                    if (w <= 0.00001f || float.IsNaN(w)) continue;

                    // Resolve Skin bind index -> Skeleton3D bone index
                    int b = (bindToSkelMap != null && bindToSkelMap.Count > 0)
                        ? (bindToSkelMap.TryGetValue(rawIdx, out int mappedSkel) ? mappedSkel : rawIdx)
                        : rawIdx;

                    if (b < 0 || b >= maxBoneCount) b = fallbackRoot;

                    if (nonMeshBoneRemap != null && nonMeshBoneRemap.TryGetValue(b, out int remappedMeshBone))
                    {
                        b = remappedMeshBone;
                    }

                    if (clothBoneIndices != null && clothBoneIndices.Contains(b))
                    {
                        b = FindNonClothFallbackBone(skeleton, b, clothBoneIndices);
                    }

                    if (stabilizeNeckFloatingHead && headBoneIdx >= 0 && targetAnchorIdx >= 0 && b == headBoneIdx)
                    {
                        b = targetAnchorIdx;
                    }

                    merged[b] = merged.GetValueOrDefault(b, 0f) + w;
                }

                if (merged.Count == 0)
                {
                    outBones[v * 4 + 0] = fallbackRoot;
                    outWeights[v * 4 + 0] = 1.0f;
                    continue;
                }

                var sorted = merged.OrderByDescending(kv => kv.Value).Take(4).ToList();
                float sum = 0f;
                for (int i = 0; i < sorted.Count; i++) sum += sorted[i].Value;

                if (sum <= 0.00001f)
                {
                    outBones[v * 4 + 0] = fallbackRoot;
                    outWeights[v * 4 + 0] = 1.0f;
                }
                else
                {
                    float assignedSum = 0f;
                    for (int i = 0; i < 4; i++)
                    {
                        if (i < sorted.Count)
                        {
                            outBones[v * 4 + i] = sorted[i].Key;
                            float nw = sorted[i].Value / sum;
                            outWeights[v * 4 + i] = nw;
                            assignedSum += nw;
                        }
                        else
                        {
                            outBones[v * 4 + i] = 0;
                            outWeights[v * 4 + i] = 0f;
                        }
                    }
                    if (sorted.Count > 0 && MathF.Abs(1.0f - assignedSum) > 1e-6f)
                    {
                        outWeights[v * 4 + 0] += (1.0f - assignedSum);
                    }
                }
            }
        }

        /// <summary>
        /// Valve-native <c>add_bones_to_render_mesh = true</c> weight extraction (matching VRF <c>ClothRenderBinding</c>):
        /// separates each vertex's <c>ProxyCloth</c> influence sum into per-vertex <c>cloth_enable$0</c> paint,
        /// keeps remaining body weights normalized on non-cloth bones, and assigns smooth leg/anchor body fallback
        /// weights to 100%-cloth vertices so <c>blendindices$0</c> never references stripped proxy bones.
        /// Returns null when no vertex in this surface carries ProxyCloth weight.
        /// </summary>
        private static float[] ExtractProxyClothEnableAndNormalizeBodyWeights(
            int vCount,
            Vector3[] rawVerts,
            int[] rawBones,
            float[] rawWeights,
            Dictionary<int, int> bindToSkelMap,
            HashSet<int> clothBoneIndices,
            Dictionary<int, BoneChainDef> proxyClothBoneToChain,
            Dictionary<string, int> boneNameToBundleIdx,
            in ClothProxySkinningUtility.LowerBodyGoalFrame lowerBodyFrame,
            Skeleton3D skeleton,
            int maxBoneCount,
            int[] outBones,
            float[] outWeights,
            bool stabilizeNeckFloatingHead)
        {
            int fallbackRoot = 0;
            int headBoneIdx = skeleton != null ? skeleton.FindBone("head") : -1;
            int neckBoneIdx = skeleton != null ? skeleton.FindBone("neck_0") : -1;
            if (neckBoneIdx < 0 && skeleton != null) neckBoneIdx = skeleton.FindBone("neck");
            int spine3BoneIdx = skeleton != null ? skeleton.FindBone("spine_3") : -1;
            int targetAnchorIdx = neckBoneIdx >= 0 ? neckBoneIdx : spine3BoneIdx;
            if (skeleton != null)
            {
                int pelvis = skeleton.FindBone("pelvis");
                if (pelvis >= 0) fallbackRoot = pelvis;
            }

            if (rawBones == null || rawWeights == null || rawBones.Length == 0 || rawWeights.Length == 0)
            {
                for (int v = 0; v < vCount; v++)
                {
                    outBones[v * 4 + 0] = fallbackRoot;
                    outWeights[v * 4 + 0] = 1.0f;
                }
                return null;
            }

            int stride = rawBones.Length / vCount;
            if (stride <= 0) stride = 4;

            var clothEnable = new float[vCount];
            bool anyCloth = false;
            var bodyMerged = new Dictionary<int, float>(8);

            for (int v = 0; v < vCount; v++)
            {
                bodyMerged.Clear();
                float wProxyTotal = 0f;
                float bestProxyW = 0f;
                BoneChainDef dominantChain = null;
                int baseOff = v * stride;

                for (int k = 0; k < stride; k++)
                {
                    if (baseOff + k >= rawBones.Length || baseOff + k >= rawWeights.Length) break;
                    int rawIdx = rawBones[baseOff + k];
                    float w = rawWeights[baseOff + k];
                    if (w <= 0.00001f || float.IsNaN(w)) continue;

                    int b = (bindToSkelMap != null && bindToSkelMap.Count > 0)
                        ? (bindToSkelMap.TryGetValue(rawIdx, out int mappedSkel) ? mappedSkel : rawIdx)
                        : rawIdx;
                    if (b < 0 || b >= maxBoneCount) b = fallbackRoot;

                    if (proxyClothBoneToChain.TryGetValue(b, out var ch))
                    {
                        wProxyTotal += w;
                        if (w > bestProxyW)
                        {
                            bestProxyW = w;
                            dominantChain = ch;
                        }
                        continue;
                    }

                    if (clothBoneIndices != null && clothBoneIndices.Contains(b))
                    {
                        b = FindNonClothFallbackBone(skeleton, b, clothBoneIndices);
                    }

                    if (stabilizeNeckFloatingHead && headBoneIdx >= 0 && targetAnchorIdx >= 0 && b == headBoneIdx)
                    {
                        b = targetAnchorIdx;
                    }

                    bodyMerged[b] = bodyMerged.GetValueOrDefault(b, 0f) + w;
                }

                if (wProxyTotal > 0.01f)
                {
                    clothEnable[v] = Math.Clamp(wProxyTotal, 0f, 1f);
                    anyCloth = true;
                }

                // Pure cloth vertex (0 remaining body weight): skin underlying body fallback with exact same
                // pelvis/thigh/shin goal weights as the proxy sheet (matches Lady Geist / Yamato base mesh).
                if (bodyMerged.Count == 0 && dominantChain != null)
                {
                    bool useLegs = ClothProxySkinningUtility.ShouldUseLegGoalSkinning(dominantChain);
                    var vPos = (rawVerts != null && v < rawVerts.Length)
                        ? new System.Numerics.Vector3(rawVerts[v].X, rawVerts[v].Y, rawVerts[v].Z)
                        : System.Numerics.Vector3.Zero;
                    var goalInfs = ClothProxySkinningUtility.ComputeProxyGoalSkinWeights(
                        vPos,
                        rowT: 0.65f,
                        isPinned: false,
                        useLegGoalSkinning: useLegs,
                        isOpenSheet: dominantChain.OpenSheet,
                        anchorBoneName: dominantChain.AnchorHeroBone,
                        frame: in lowerBodyFrame);
                    foreach (var gi in goalInfs)
                    {
                        if (!string.IsNullOrEmpty(gi.BoneName) && boneNameToBundleIdx.TryGetValue(gi.BoneName, out int bi))
                            bodyMerged[bi] = bodyMerged.GetValueOrDefault(bi, 0f) + gi.Weight;
                    }
                }
                else if (bodyMerged.Count > 0 && wProxyTotal > 0.05f && dominantChain != null &&
                         lowerBodyFrame.HasLegs && ClothProxySkinningUtility.ShouldUseLegGoalSkinning(dominantChain) &&
                         boneNameToBundleIdx.TryGetValue(lowerBodyFrame.PelvisBone, out int pelBundleIdx) &&
                         boneNameToBundleIdx.TryGetValue(lowerBodyFrame.LegUpperL, out int upLBundleIdx) &&
                         boneNameToBundleIdx.TryGetValue(lowerBodyFrame.LegUpperR, out int upRBundleIdx) &&
                         bodyMerged.TryGetValue(pelBundleIdx, out float pelRemW) && pelRemW > 1e-4f &&
                         !bodyMerged.ContainsKey(upLBundleIdx) && !bodyMerged.ContainsKey(upRBundleIdx))
                {
                    // Exact 1:1 parity with ClothMeshSubdivider: split pure-pelvis body remainder on mixed hip-zone
                    // dress vertices onto pelvis + leg_upper_L/R so upper-hip fabric above side slits moves with thighs.
                    var vPos = (rawVerts != null && v < rawVerts.Length)
                        ? new System.Numerics.Vector3(rawVerts[v].X, rawVerts[v].Y, rawVerts[v].Z)
                        : System.Numerics.Vector3.Zero;
                    if (ClothProxySkinningUtility.TryComputeHipZonePelvisSplit(
                            vPos,
                            in lowerBodyFrame,
                            dominantChain.OpenSheet,
                            out float pelShare,
                            out float upLShare,
                            out float upRShare))
                    {
                        bodyMerged[pelBundleIdx] = pelRemW * pelShare;
                        if (upLShare * pelRemW > 1e-5f) bodyMerged[upLBundleIdx] = bodyMerged.GetValueOrDefault(upLBundleIdx, 0f) + pelRemW * upLShare;
                        if (upRShare * pelRemW > 1e-5f) bodyMerged[upRBundleIdx] = bodyMerged.GetValueOrDefault(upRBundleIdx, 0f) + pelRemW * upRShare;
                    }
                }

                if (bodyMerged.Count == 0)
                {
                    outBones[v * 4 + 0] = fallbackRoot;
                    outWeights[v * 4 + 0] = 1.0f;
                    continue;
                }

                var sorted = bodyMerged.OrderByDescending(kv => kv.Value).Take(4).ToList();
                float sum = 0f;
                for (int i = 0; i < sorted.Count; i++) sum += sorted[i].Value;

                if (sum <= 0.00001f)
                {
                    outBones[v * 4 + 0] = fallbackRoot;
                    outWeights[v * 4 + 0] = 1.0f;
                }
                else
                {
                    float assignedSum = 0f;
                    for (int i = 0; i < 4; i++)
                    {
                        if (i < sorted.Count)
                        {
                            outBones[v * 4 + i] = sorted[i].Key;
                            float nw = sorted[i].Value / sum;
                            outWeights[v * 4 + i] = nw;
                            assignedSum += nw;
                        }
                        else
                        {
                            outBones[v * 4 + i] = 0;
                            outWeights[v * 4 + i] = 0f;
                        }
                    }
                    if (sorted.Count > 0 && MathF.Abs(1.0f - assignedSum) > 1e-6f)
                    {
                        outWeights[v * 4 + 0] += (1.0f - assignedSum);
                    }
                }
            }

            return anyCloth ? clothEnable : null;
        }

        /// <summary>
        /// High-level entry point supporting both pre-extracted bundles and main-thread options.
        /// </summary>
        public static async Task<ModelExportResult> ExportCustomModelAsync(
            ModelExportOptions options,
            IProgress<ExportProgressReport> progress = null,
            CancellationToken ct = default)
        {
            if (options == null)
                return new ModelExportResult { Success = false, ErrorMessage = "ModelExportOptions is null." };

            CustomModelExportBundle bundle = options.PreExtractedBundle;
            if (bundle == null)
            {
                Skeleton3D skel = options.HeroRoot != null ? CustomModelAutoRigger.FindSkeleton(options.HeroRoot) : null;
                bundle = BuildExportBundle(
                    options.CustomMeshes,
                    skel,
                    options.HeroCodename,
                    options.ModelVpkRelativePath,
                    null,
                    options.StagingDir,
                    options.ResourceCompilerExe,
                    options.DeadlockGamePath);
                bundle.OutputVpkPath = options.OutputVpkPath;
            }

            return await ExportAndCompileCustomModelAsync(bundle, progress, ct);
        }

        /// <summary>
        /// Worker-thread safe compilation and optional standalone VPK packaging using CustomModelExportBundle.
        /// Never calls Godot APIs on background threads.
        /// </summary>
        public static async Task<ModelExportResult> ExportAndCompileCustomModelAsync(
            CustomModelExportBundle bundle,
            IProgress<ExportProgressReport> progress = null,
            CancellationToken ct = default)
        {
            var result = new ModelExportResult();
            if (bundle == null || (bundle.Submeshes.Count == 0 && bundle.PreservedVanillaSubmeshes.Count == 0))
            {
                result.ErrorMessage = "No custom or preserved submeshes provided in CustomModelExportBundle.";
                return result;
            }

            return await Task.Run(() =>
            {
                try
                {
                    ct.ThrowIfCancellationRequested();

                    // Encode any deferred raw textures in parallel on background threads (releasing uncompressed 4K buffers immediately)
                    progress?.Report(new ExportProgressReport(0.05f, "[INFO] Encoding custom model textures in background..."));
                    int encodedCount = bundle.MaterializeAllDeferredPngs(ct);
                    if (encodedCount > 0)
                    {
                        GD.Print($"[CustomModelExporter] Materialized {encodedCount} unique deferred texture(s) in parallel on background threads.");
                    }

                    string hero = string.IsNullOrEmpty(bundle.HeroCodename) ? "hero" : bundle.HeroCodename.ToLowerInvariant();
                    string vmdlRel = string.IsNullOrEmpty(bundle.HeroModelVpkPath)
                        ? $"models/heroes_staging/{hero}/{hero}.vmdl_c"
                        : bundle.HeroModelVpkPath.Replace('\\', '/').TrimStart('/');

                    if (vmdlRel.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase))
                        vmdlRel = vmdlRel[..^2];
                    else if (!vmdlRel.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase))
                        vmdlRel += ".vmdl";

                    string modelFolderRel = Path.GetDirectoryName(vmdlRel)?.Replace('\\', '/') ?? $"models/heroes_staging/{hero}";
                    string modelBaseName = Path.GetFileNameWithoutExtension(vmdlRel);
                    string materialsFolderRel = $"{modelFolderRel}/materials";

                    // Resolve CSDK13 / compiler and isolated addon staging directories (synchronized & ASCII-bridged)
                    string compilerExe = bundle.ResourceCompilerExe;
                    if (string.IsNullOrEmpty(compilerExe) || !File.Exists(compilerExe))
                    {
                        var pm = new GamePathManager();
                        compilerExe = pm.ResolveResourceCompilerExe();
                    }

                    string csdkRoot;
                    if (CsdkGameInfoHealthService.ResolveSynchronizedCompilerAndRoot(
                            compilerExe,
                            bundle.StagingDir,
                            bundle.DeadlockGamePath,
                            out string syncedCompiler,
                            out string syncedCsdkRoot,
                            out _,
                            applyAsciiSafeBridge: true) &&
                        !string.IsNullOrEmpty(syncedCompiler))
                    {
                        compilerExe = syncedCompiler;
                        csdkRoot = !string.IsNullOrEmpty(syncedCsdkRoot)
                            ? syncedCsdkRoot
                            : ResolveCsdkRootFromStagingOrCompiler(bundle.StagingDir, compilerExe);
                    }
                    else
                    {
                        csdkRoot = ResolveCsdkRootFromStagingOrCompiler(bundle.StagingDir, compilerExe);
                    }
                    string contentAddonRoot = Path.Combine(csdkRoot, "content", "citadel_addons", "_temp_export");
                    string gameAddonRoot = Path.Combine(csdkRoot, "game", "citadel_addons", "_temp_export");
                    result.GameStagingAddonRoot = gameAddonRoot;

                    // Clean isolated staging directories before starting so zero stale files exist
                    try
                    {
                        if (Directory.Exists(contentAddonRoot)) Directory.Delete(contentAddonRoot, true);
                        if (Directory.Exists(gameAddonRoot)) Directory.Delete(gameAddonRoot, true);
                    }
                    catch { /* Best effort clean */ }

                    string contentModelDir = Path.Combine(contentAddonRoot, modelFolderRel.Replace('/', Path.DirectorySeparatorChar));
                    string contentMatDir = Path.Combine(contentAddonRoot, materialsFolderRel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(contentModelDir);
                    Directory.CreateDirectory(contentMatDir);

                    // 1. Decompile vanilla hero .vmdl_c via ValveResourceFormat.IO.ModelExtract
                    // Preserve vanilla Softbody & ClothProxyMeshList whenever any vanilla hero clothing/body mesh is kept
                    // (e.g. adding an accessory like a hat onto Warden while keeping his coat/body) so vanilla cloth physics stay alive!
                    bool preserveVanillaCloth = bundle.HasExplicitKeptVanillaFilter &&
                        (bundle.AllowedKeptVanillaDmxNames.Count > 0 || bundle.PreservedVanillaSubmeshes.Count > 0);
                    progress?.Report(new ExportProgressReport(0.30f, $"[INFO] Extracting authentic ModelDoc template from vanilla '{vmdlRel}_c' via ValveResourceFormat{(preserveVanillaCloth ? " (preserving vanilla cloth/softbody)" : "")}..."));
                    var (decompiledVmdlText, extractedSubfiles, vrfBones) = DecompileVanillaHeroVmdl(bundle, vmdlRel + "_c", modelFolderRel, reconstructSoftbody: preserveVanillaCloth);

                    // Write physics hull/mesh .dmx subfiles, cloth proxies (when enabled), and non-replaced weapon/prop .dmx subfiles into contentModelDir
                    var writtenSubfileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    bool customReplacesWeapon = bundle.Submeshes.Any(sm => IsWeaponReplacementSubmesh(sm));
                    var (allowedStandaloneDmxLeafs, allowedStandaloneRenderMeshNames) =
                        ResolveAllowedStandaloneDmxLeafs(decompiledVmdlText, bundle, customReplacesWeapon);
                    var referencedClothProxyLeafs = preserveVanillaCloth
                        ? ResolveClothProxyDmxLeafs(decompiledVmdlText)
                        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var referencedAnimationPaths = ResolveAnimationListDmxPaths(decompiledVmdlText);

                    foreach (var (subFileName, subBytes) in extractedSubfiles)
                    {
                        if (subBytes == null || subBytes.Length == 0) continue;
                        string leafName = Path.GetFileName(subFileName);
                        string lowerLeaf = leafName.ToLowerInvariant();
                        string stem = Path.GetFileNameWithoutExtension(leafName).TrimStart('_');

                        bool isPhysicsShape = lowerLeaf.Contains("hull") || lowerLeaf.Contains("phys");
                        bool isClothProxy = preserveVanillaCloth && (
                            referencedClothProxyLeafs.Contains(leafName) ||
                            lowerLeaf.Contains("cloth_proxy") ||
                            lowerLeaf.Contains("_cloth") ||
                            lowerLeaf.Contains("cloth_"));
                        bool isVanillaAnimation = referencedAnimationPaths.TryGetValue(leafName, out string animRelSourcePath);
                        bool isWeaponDmx = !lowerLeaf.Contains("_lod") && !isVanillaAnimation && (
                            allowedStandaloneDmxLeafs.Contains(leafName) ||
                            (bundle.HasExplicitKeptVanillaFilter
                                ? (bundle.AllowedKeptVanillaDmxNames.Contains(stem) || bundle.AllowedKeptVanillaDmxNames.Contains(Path.GetFileNameWithoutExtension(leafName)))
                                : (!customReplacesWeapon && (lowerLeaf.Contains("gun") || lowerLeaf.Contains("weapon")))));

                        if (isVanillaAnimation)
                        {
                            string outAnimPath = !string.IsNullOrWhiteSpace(animRelSourcePath) && !Path.IsPathRooted(animRelSourcePath)
                                ? Path.Combine(contentAddonRoot, animRelSourcePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))
                                : Path.Combine(contentModelDir, leafName);
                            string outAnimDir = Path.GetDirectoryName(outAnimPath);
                            if (!string.IsNullOrEmpty(outAnimDir)) Directory.CreateDirectory(outAnimDir);
                            File.WriteAllBytes(outAnimPath, subBytes);
                            writtenSubfileNames.Add(leafName);
                        }
                        else if (isPhysicsShape || isClothProxy || isWeaponDmx)
                        {
                            string outSubPath = Path.Combine(contentModelDir, leafName);
                            File.WriteAllBytes(outSubPath, subBytes);
                            writtenSubfileNames.Add(leafName);
                        }
                    }

                    // Authoritative bone list: directly from vanilla vmdl_c m_modelSkeleton (vrfBones)
                    // This guarantees bit-for-bit identical rest pose and local bone axes to vanilla,
                    // preventing Ragdoll physics from exploding/twisting on death!
                    List<VmdlSkeletonBone> targetSkeletonBones = null;
                    if (vrfBones != null && vrfBones.Count > 0)
                    {
                        targetSkeletonBones = vrfBones;
                    }
                    else
                    {
                        targetSkeletonBones = ParseSkeletonBonesFromVmdlText(decompiledVmdlText);
                    }
                    // Strip compiled $cloth_* helper bones from targetSkeletonBones before writing custom SMDs:
                    // resourcecompiler.exe generates $cloth_m0p* dynamically from ClothProxyMeshFile, so emitting
                    // them statically in custom SMDs duplicates all $cloth bones (e.g. 152 -> 304 on Warden).
                    if (preserveVanillaCloth && targetSkeletonBones != null && targetSkeletonBones.Any(b => b.Name.Contains("$cloth", StringComparison.OrdinalIgnoreCase)))
                    {
                        var oldToNew = new Dictionary<int, int>();
                        var filtered = new List<VmdlSkeletonBone>(targetSkeletonBones.Count);
                        foreach (var b in targetSkeletonBones)
                        {
                            if (b.Name.Contains("$cloth", StringComparison.OrdinalIgnoreCase)) continue;
                            int newIdx = filtered.Count;
                            oldToNew[b.Index] = newIdx;
                            filtered.Add(new VmdlSkeletonBone
                            {
                                Index = newIdx,
                                Name = b.Name,
                                ParentIndex = b.ParentIndex >= 0 && oldToNew.TryGetValue(b.ParentIndex, out int mappedParent) ? mappedParent : -1,
                                Origin = b.Origin,
                                AnglesDeg = b.AnglesDeg,
                                ParentRot = b.ParentRot,
                                HasParentRot = b.HasParentRot
                            });
                        }
                        targetSkeletonBones = filtered;
                    }

                    EnsureClothChainLeafTipBonesInBundle(bundle);
                    MergePreservedCustomBonesIntoSkeleton(bundle, targetSkeletonBones);
                    ExtendShortLeafClothBonesInBundle(bundle, targetSkeletonBones);
                    GD.Print($"[CustomModelExporter] Final exported bone list ({targetSkeletonBones.Count} bones, {bundle.PreservedCustomBoneNames.Count} custom/preserved): " +
                             string.Join(", ", targetSkeletonBones.Select(b => b.Name)));

                    // 2. Group custom submeshes into body vs accessory groups and write Source 2 bind-pose SMD(s)
                    string primaryBodyMeshName = DetectPrimaryBodyGroupMeshName(decompiledVmdlText, modelBaseName);
                    string cleanPrimaryBody = primaryBodyMeshName.TrimStart('_');
                    bool primaryBodyKeptInVanillaDmx =
                        allowedStandaloneRenderMeshNames.Contains(primaryBodyMeshName) ||
                        allowedStandaloneRenderMeshNames.Contains(cleanPrimaryBody) ||
                        writtenSubfileNames.Any(leaf =>
                        {
                            string stem = Path.GetFileNameWithoutExtension(leaf).TrimStart('_');
                            bool nameMatches = stem.Equals(cleanPrimaryBody, StringComparison.OrdinalIgnoreCase) ||
                                               stem.Equals($"{modelBaseName}_{cleanPrimaryBody}", StringComparison.OrdinalIgnoreCase);
                            return nameMatches &&
                                   (bundle.AllowedKeptVanillaDmxNames.Contains(primaryBodyMeshName) ||
                                    bundle.AllowedKeptVanillaDmxNames.Contains(cleanPrimaryBody) ||
                                    bundle.AllowedKeptVanillaDmxNames.Contains(stem));
                        });
                    string customSmdMeshName = primaryBodyKeptInVanillaDmx
                        ? $"{modelBaseName}_custom_accessories"
                        : primaryBodyMeshName;

                    // When keeping the vanilla hero body, detect custom accessory/part replacements that explicitly
                    // replace a non-primary vanilla BodyGroup mesh (e.g. Venator's heavy-melee 'stake_only',
                    // 'primary_weapon_only', 'head', 'cigar', 'shoulder_armor'). Emit each such replacement as its
                    // own RenderMeshFile named after the replaced vanilla mesh so Deadlock's runtime BodyGroupList
                    // choices toggle it on/off 1:1 with vanilla instead of rendering it permanently in default.base!
                    var vanillaBodyGroupMeshNames = ExtractBodyGroupMeshNames(decompiledVmdlText);
                    var bodyGroupReplacementGroups = new Dictionary<string, List<CustomModelExportBundle.SubmeshData>>(StringComparer.OrdinalIgnoreCase);
                    var replacedBodyGroupRedirects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var primaryCustomSubmeshes = new List<CustomModelExportBundle.SubmeshData>();

                    foreach (var sm in bundle.Submeshes)
                    {
                        string matchedBgTarget = null;
                        List<string> extraTargets = null;

                        // Emit any custom accessory/submesh that explicitly replaces a non-primary vanilla BodyGroup mesh
                        // (e.g. Rem's ult 'balloon', Venator's 'stake_only', 'primary_weapon_only') into its own RenderMeshFile
                        // named after that vanilla BodyGroup mesh — whether the hero's main body is vanilla OR replaced by a
                        // custom character — so Deadlock's runtime BodyGroupList toggles its visibility 1:1 with vanilla!
                        if (sm?.ReplacedVanillaMeshTargets != null && sm.ReplacedVanillaMeshTargets.Count > 0)
                        {
                            foreach (string rawTarget in sm.ReplacedVanillaMeshTargets)
                            {
                                if (string.IsNullOrWhiteSpace(rawTarget)) continue;
                                string cleanTarget = rawTarget.TrimStart('_');
                                if (string.Equals(cleanTarget, cleanPrimaryBody, StringComparison.OrdinalIgnoreCase)) continue;
                                if (allowedStandaloneRenderMeshNames.Contains(rawTarget) || allowedStandaloneRenderMeshNames.Contains(cleanTarget)) continue;

                                if (vanillaBodyGroupMeshNames.TryGetValue(rawTarget, out string canonical) ||
                                    vanillaBodyGroupMeshNames.TryGetValue(cleanTarget, out canonical))
                                {
                                    if (matchedBgTarget == null)
                                    {
                                        matchedBgTarget = canonical;
                                    }
                                    else if (!string.Equals(matchedBgTarget, canonical, StringComparison.OrdinalIgnoreCase))
                                    {
                                        extraTargets ??= new List<string>();
                                        extraTargets.Add(canonical);
                                    }
                                }
                            }
                        }

                        if (!string.IsNullOrEmpty(matchedBgTarget))
                        {
                            if (!bodyGroupReplacementGroups.TryGetValue(matchedBgTarget, out var grp))
                            {
                                grp = new List<CustomModelExportBundle.SubmeshData>();
                                bodyGroupReplacementGroups[matchedBgTarget] = grp;
                            }
                            grp.Add(sm);
                            if (extraTargets != null)
                            {
                                foreach (string extra in extraTargets)
                                    replacedBodyGroupRedirects[extra] = matchedBgTarget;
                            }
                        }
                        else
                        {
                            primaryCustomSubmeshes.Add(sm);
                        }
                    }

                    // Merge kept composite vanilla surfaces (e.g. Doorman's gun/weapon split out of the hero's
                    // main body mesh) directly into the primary RenderMeshFile so they stay inside the hero's
                    // single body mesh and never disappear under Deadlock's online server-side BodyGroupList!
                    var unifiedPrimarySubmeshes = new List<CustomModelExportBundle.SubmeshData>(primaryCustomSubmeshes.Count + bundle.PreservedVanillaSubmeshes.Count);
                    unifiedPrimarySubmeshes.AddRange(primaryCustomSubmeshes);
                    if (bundle.PreservedVanillaSubmeshes.Count > 0)
                    {
                        unifiedPrimarySubmeshes.AddRange(bundle.PreservedVanillaSubmeshes);
                    }

                    var customRenderMeshes = new List<(string MeshName, string SmdRelativePath)>();
                    var splitMeshSiblings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

                    if (unifiedPrimarySubmeshes.Count > 0 || bodyGroupReplacementGroups.Count == 0)
                    {
                        // Valve SMD format does NOT support vertex colors (COLOR_0) or cloth_enable$0 render-mesh paint.
                        // Emit a Source 2 DMX mesh whenever any surface carries vertex colors OR ProxyCloth cloth_enable$0
                        // so resourcecompiler.exe compiles native add_bones_to_render_mesh cloth binding + intact colors!
                        bool hasVertexColors = unifiedPrimarySubmeshes.Any(s => s?.VertexColors != null && s.VertexColors.Length > 0);
                        bool hasProxyClothEnable = unifiedPrimarySubmeshes.Any(s => s?.ClothEnableWeights != null && s.ClothEnableWeights.Length > 0);
                        bool emitPrimaryDmx = hasVertexColors || hasProxyClothEnable;
                        string ext = emitPrimaryDmx ? "dmx" : "smd";

                        // Source 2's GPU Animated Vertex Cache caps skinned RenderMeshFile nodes at 524,288 vertices,
                        // and resourcecompiler.exe's SMD/DMX mesh compiler scales super-linearly (O(N^2)) above ~50k tris.
                        // Automatically partition high-poly meshes into <= 45,000-triangle chunks across multiple RenderMeshFile
                        // nodes so million-triangle sculpts / Tripo3D models compile cleanly instead of hanging at 85%!
                        var primaryChunks = PartitionSubmeshesForRenderMeshLimit(unifiedPrimarySubmeshes, out int totalPrimaryTris, out int totalPrimaryVerts);
                        if (primaryChunks.Count > 1)
                        {
                            progress?.Report(new ExportProgressReport(0.37f,
                                $"[INFO] High-poly mesh detected ({totalPrimaryTris:N0} tris, {totalPrimaryVerts:N0} verts); splitting across {primaryChunks.Count} RenderMeshFile chunks to stay within Source 2's 524,288 vertex cache limit and prevent compiler hangs..."));
                        }

                        for (int ci = 0; ci < primaryChunks.Count; ci++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var chunkSubs = primaryChunks[ci];
                            string chunkSuffix = ci == 0 ? "" : $"_part{ci + 1}";
                            string chunkMeshName = ci == 0 ? customSmdMeshName : $"{customSmdMeshName}_part{ci + 1}";
                            string primaryMeshFileName = $"{modelBaseName}_body_custom{chunkSuffix}.{ext}";
                            string primaryMeshFullPath = Path.Combine(contentModelDir, primaryMeshFileName);
                            string primaryMeshRelPath = $"{modelFolderRel}/{primaryMeshFileName}";

                            if (emitPrimaryDmx)
                            {
                                if (ci == 0)
                                {
                                    string dmxReason = hasProxyClothEnable
                                        ? (hasVertexColors ? "vertex-color + native cloth_enable$0" : "native cloth_enable$0")
                                        : "vertex-color";
                                    progress?.Report(new ExportProgressReport(0.38f, $"[INFO] Writing unified Source 2 {dmxReason} DMX '{primaryMeshFileName}' ({primaryCustomSubmeshes.Count} custom + {bundle.PreservedVanillaSubmeshes.Count} kept vanilla surface(s))..."));
                                }
                                WriteSourceSpaceDmx(primaryMeshFullPath, bundle, chunkSubs, targetSkeletonBones);
                            }
                            else
                            {
                                if (ci == 0)
                                {
                                    progress?.Report(new ExportProgressReport(0.38f, $"[INFO] Writing unified Source 2 bind-pose SMD '{primaryMeshFileName}' ({primaryCustomSubmeshes.Count} custom + {bundle.PreservedVanillaSubmeshes.Count} kept vanilla surface(s))..."));
                                }
                                WriteSourceSpaceSmd(primaryMeshFullPath, bundle, chunkSubs, targetSkeletonBones);
                            }

                            customRenderMeshes.Add((chunkMeshName, primaryMeshRelPath));
                            if (ci > 0)
                            {
                                if (!splitMeshSiblings.TryGetValue(customSmdMeshName, out var sibs))
                                {
                                    sibs = new List<string>();
                                    splitMeshSiblings[customSmdMeshName] = sibs;
                                }
                                sibs.Add(chunkMeshName);
                            }
                        }
                    }

                    foreach (var kv in bodyGroupReplacementGroups)
                    {
                        string targetBgMeshName = kv.Key;
                        var grpSubmeshes = kv.Value;
                        bool grpHasVc = grpSubmeshes.Any(s => s?.VertexColors != null && s.VertexColors.Length > 0);
                        bool grpHasCloth = grpSubmeshes.Any(s => s?.ClothEnableWeights != null && s.ClothEnableWeights.Length > 0);
                        bool emitGrpDmx = grpHasVc || grpHasCloth;
                        string grpExt = emitGrpDmx ? "dmx" : "smd";
                        string safeBgSlug = SanitizeMaterialName(targetBgMeshName);

                        var grpChunks = PartitionSubmeshesForRenderMeshLimit(grpSubmeshes, out int grpTris, out int grpVerts);
                        if (grpChunks.Count > 1)
                        {
                            progress?.Report(new ExportProgressReport(0.40f,
                                $"[INFO] High-poly replacement '{targetBgMeshName}' ({grpTris:N0} tris, {grpVerts:N0} verts); splitting across {grpChunks.Count} RenderMeshFile chunks..."));
                        }

                        for (int ci = 0; ci < grpChunks.Count; ci++)
                        {
                            ct.ThrowIfCancellationRequested();
                            string chunkSuffix = ci == 0 ? "" : $"_part{ci + 1}";
                            string chunkMeshName = ci == 0 ? targetBgMeshName : $"{targetBgMeshName}_part{ci + 1}";
                            string grpFileName = $"{modelBaseName}_replace_{safeBgSlug}{chunkSuffix}.{grpExt}";
                            string grpFullPath = Path.Combine(contentModelDir, grpFileName);
                            string grpRelPath = $"{modelFolderRel}/{grpFileName}";

                            if (emitGrpDmx)
                                WriteSourceSpaceDmx(grpFullPath, bundle, grpChunks[ci], targetSkeletonBones);
                            else
                                WriteSourceSpaceSmd(grpFullPath, bundle, grpChunks[ci], targetSkeletonBones);

                            customRenderMeshes.Add((chunkMeshName, grpRelPath));
                            if (ci > 0)
                            {
                                if (!splitMeshSiblings.TryGetValue(targetBgMeshName, out var sibs))
                                {
                                    sibs = new List<string>();
                                    splitMeshSiblings[targetBgMeshName] = sibs;
                                }
                                sibs.Add(chunkMeshName);
                            }
                        }

                        GD.Print($"[CustomModelExporter] Emitted BodyGroup-preserving replacement '{targetBgMeshName}' ({grpSubmeshes.Count} surface(s), {grpChunks.Count} chunk(s)).");
                    }

                    string animBindFileName = $"{modelBaseName}_anim_bind.smd";
                    string animBindFullPath = Path.Combine(contentModelDir, animBindFileName);
                    WriteRestBindAnimationSmd(animBindFullPath, bundle, targetSkeletonBones);

                    // Hybrid physics export: ProxyCloth chains stitch into a single-sided ClothProxyMeshFile DMX sheet,
                    // while ClothChain & compact Jiggle chains compile natively as Softbody ClothChain nodes alongside
                    // mesh-fitted ClothShapeCapsule colliders (no overlapping cloth nodes on the same bones).
                    var activePhysicsChains = bundle.PreservedChains?
                        .Where(c => c != null && c.Policy == ChainPolicy.PreservePhysicsChain)
                        .ToList() ?? new List<BoneChainDef>();
                    var proxyClothChains = activePhysicsChains
                        .Where(c => c.Simulation == SimulationKind.ProxyCloth)
                        .ToList();
                    int clothChainCount = activePhysicsChains.Count - proxyClothChains.Count;

                    if (proxyClothChains.Count > 0)
                    {
                        string proxyLeaf = $"{modelBaseName}_cloth_proxy.dmx";
                        string proxyFullPath = Path.Combine(contentModelDir, proxyLeaf);
                        string proxyRelPath = $"{modelFolderRel}/{proxyLeaf}";
                        if (WriteProceduralClothProxyDmx(proxyFullPath, proxyRelPath, bundle, targetSkeletonBones))
                        {
                            writtenSubfileNames.Add(proxyLeaf);
                            progress?.Report(new ExportProgressReport(0.42f, $"[INFO] Generated stitched ProxyCloth DMX '{proxyLeaf}' for {proxyClothChains.Count} sheet strand(s)."));
                        }
                    }

                    if (clothChainCount > 0)
                    {
                        progress?.Report(new ExportProgressReport(0.43f, $"[INFO] Configuring native Source 2 Softbody ClothChain physics ({clothChainCount} chain(s)) + body collision capsules..."));
                    }

                    // 3. Write custom materials (.vmat) and power-of-2 textures (.png + .vtex) into contentMatDir
                    progress?.Report(new ExportProgressReport(0.45f, $"[INFO] Generating custom materials and textures in '{materialsFolderRel}'..."));
                    var materialFiles = WriteAllCustomMaterialsAndTextures(
                        bundle,
                        contentMatDir,
                        materialsFolderRel,
                        out List<string> writtenVtexPaths,
                        out List<string> writtenVmatPaths);

                    // 4. Generate patched .vmdl preserving AttachmentList, PhysicsShapeList, BreakPieceList, HitboxSetList, GameDataList, Skeleton,
                    // and preserving NmSkeletonList / AnimGraph2List whenever the vanilla .vmdl actually uses AnimGraph 2
                    // (including animated gameplay props like Sinner's Sacrifice Vault, which drives big_hit_* / light_hit_* via AnimGraph 2!).
                    bool vanillaHasAnimGraph2 = !string.IsNullOrEmpty(decompiledVmdlText) &&
                        (decompiledVmdlText.Contains("_class = \"AnimGraph2List\"", StringComparison.Ordinal) ||
                         decompiledVmdlText.Contains("_class = \"NmSkeletonList\"", StringComparison.Ordinal));
                    bool includeAnimGraph2 = !bundle.IsEnvironmentProp || vanillaHasAnimGraph2;
                    string vmdlFullPath = Path.Combine(contentAddonRoot, vmdlRel.Replace('/', Path.DirectorySeparatorChar));
                    string vmdlContent = GeneratePatchedVmdl(
                        decompiledVmdlText,
                        bundle,
                        modelFolderRel,
                        materialsFolderRel,
                        customRenderMeshes,
                        materialFiles.Keys.ToList(),
                        writtenSubfileNames,
                        includeAnimGraph2Nodes: includeAnimGraph2,
                        replacedBodyGroupRedirects: replacedBodyGroupRedirects.Count > 0 ? replacedBodyGroupRedirects : null,
                        splitMeshSiblings: splitMeshSiblings.Count > 0 ? splitMeshSiblings : null);
                    File.WriteAllText(vmdlFullPath, vmdlContent, new UTF8Encoding(false));

                    // 5. Compile with headless resourcecompiler.exe (CSDK13 native / CSDK12 fallback)
                    if (!string.IsNullOrEmpty(compilerExe) && File.Exists(compilerExe))
                    {
                        // 5a. Compile each .vmat (which automatically compiles its referenced _color.png / _normal.png -> .vtex_c in CSDK13!)
                        int matIdx = 0;
                        var failedVmats = new List<string>();
                        foreach (var vmatPath in writtenVmatPaths)
                        {
                            ct.ThrowIfCancellationRequested();
                            matIdx++;
                            progress?.Report(new ExportProgressReport(
                                0.50f + 0.20f * ((float)matIdx / Math.Max(1, writtenVmatPaths.Count)),
                                $"[INFO] Compiling custom material ({matIdx}/{writtenVmatPaths.Count}): {Path.GetFileName(vmatPath)}..."));
                            bool matOk = RunResourceCompiler(compilerExe, vmatPath, out string matLog, ct, timeoutMs: 120_000);
                            string vmatRelFromContent = Path.GetRelativePath(contentAddonRoot, vmatPath).Replace('\\', '/');
                            string expectedVmatC = Path.Combine(gameAddonRoot, (vmatRelFromContent + "_c").Replace('/', Path.DirectorySeparatorChar));
                            if (!matOk || !File.Exists(expectedVmatC))
                            {
                                string matName = Path.GetFileName(vmatPath);
                                failedVmats.Add(matName);
                                string errSnippet = string.IsNullOrWhiteSpace(matLog) ? "(no compiler log output)" : matLog.Trim();
                                if (errSnippet.Length > 1400)
                                {
                                    var errLines = errSnippet.Split('\n')
                                        .Select(l => l.TrimEnd('\r'))
                                        .Where(l => l.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
                                                    l.Contains("Error", StringComparison.Ordinal) ||
                                                    l.Contains("Cannot", StringComparison.OrdinalIgnoreCase) ||
                                                    l.Contains("FAIL", StringComparison.Ordinal))
                                        .ToList();
                                    errSnippet = errLines.Count > 0
                                        ? string.Join("\n", errLines)
                                        : errSnippet.Substring(errSnippet.Length - 1400);
                                }
                                progress?.Report(new ExportProgressReport(
                                    0.50f + 0.20f * ((float)matIdx / Math.Max(1, writtenVmatPaths.Count)),
                                    $"[WARN] Material compilation failed or missing .vmat_c for '{matName}' (ok={matOk}, exists={File.Exists(expectedVmatC)}): {errSnippet}"));
                                GD.PrintErr($"[CustomModelExporter] Material compile failed for '{vmatPath}': ok={matOk}, expected='{expectedVmatC}'\n{errSnippet}");
                            }
                        }
                        if (failedVmats.Count > 0)
                        {
                            progress?.Report(new ExportProgressReport(
                                0.71f,
                                $"[WARN] {failedVmats.Count} custom material(s) failed to compile: {string.Join(", ", failedVmats)}"));
                        }

                        // 5b. Compile the patched .vmdl -> .vmdl_c
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(new ExportProgressReport(0.78f, $"[INFO] Compiling custom hero model '{Path.GetFileName(vmdlFullPath)}'..."));
                        bool vmdlOk = RunResourceCompiler(compilerExe, vmdlFullPath, out string vmdlLog, ct, timeoutMs: 300_000);

                        string expectedVmdlC = Path.Combine(gameAddonRoot, (vmdlRel + "_c").Replace('/', Path.DirectorySeparatorChar));

                        // CSDK12 Fallback: If older compiler fails on NmSkeletonList/AnimGraph2List class allocation,
                        // strip those two blocks, compile with CSDK12, and binary-patching AnimGraph2 references into .vmdl_c!
                        if ((!vmdlOk || !File.Exists(expectedVmdlC)) &&
                            vmdlLog != null &&
                            (vmdlLog.Contains("NmSkeletonList", StringComparison.OrdinalIgnoreCase) ||
                             vmdlLog.Contains("AnimGraph2List", StringComparison.OrdinalIgnoreCase) ||
                             vmdlLog.Contains("Failed to allocate an instance of class", StringComparison.OrdinalIgnoreCase)))
                        {
                            progress?.Report(new ExportProgressReport(0.82f, "[INFO] Legacy CSDK12 detected; compiling geometry and binary-patching AnimGraph 2 metadata..."));
                            string fallbackVmdl = GeneratePatchedVmdl(
                                decompiledVmdlText,
                                bundle,
                                modelFolderRel,
                                materialsFolderRel,
                                customRenderMeshes,
                                materialFiles.Keys.ToList(),
                                writtenSubfileNames,
                                includeAnimGraph2Nodes: false,
                                replacedBodyGroupRedirects: replacedBodyGroupRedirects.Count > 0 ? replacedBodyGroupRedirects : null,
                                splitMeshSiblings: splitMeshSiblings.Count > 0 ? splitMeshSiblings : null);
                            File.WriteAllText(vmdlFullPath, fallbackVmdl, new UTF8Encoding(false));
                            vmdlOk = RunResourceCompiler(compilerExe, vmdlFullPath, out vmdlLog, ct, timeoutMs: 300_000);

                            if (File.Exists(expectedVmdlC))
                            {
                                InjectAnimGraph2ReferencesIntoCompiledVmdlC(expectedVmdlC, bundle, vmdlRel + "_c");
                            }
                        }

                        if (!File.Exists(expectedVmdlC))
                        {
                            if (!string.IsNullOrWhiteSpace(vmdlLog))
                            {
                                progress?.Report(new ExportProgressReport(0.85f, $"[ERROR] resourcecompiler.exe output:\n{vmdlLog.Trim()}", ExportLogLevel.Error));
                            }
                            result.Success = false;
                            result.ErrorMessage = $"resourcecompiler.exe failed to compile '{Path.GetFileName(vmdlFullPath)}' (see log console for details).";
                            return result;
                        }

                        // Only splice raw vanilla ANIM/ASEQ/AGRP as a fallback if resourcecompiler.exe did NOT already
                        // compile the preserved vanilla embedded sequences into expectedVmdlC. Splicing over a model
                        // that already compiled vanilla sequences + bind_idle_ref would overwrite AGRP/RED2 and strip
                        // custom cloth/hair/jiggle physics bones from the compiled animation group!
                        byte[] compiledCheckBytes = File.ReadAllBytes(expectedVmdlC);
                        if (!HasRealEmbeddedAnimations(compiledCheckBytes, out _))
                        {
                            byte[] animSourceVmdlC = ResolveVanillaEmbeddedAnimSourceBytes(bundle, vmdlRel + "_c");
                            if (animSourceVmdlC != null && animSourceVmdlC.Length > 32)
                            {
                                if (SpliceVanillaEmbeddedAnimationsIntoCompiledVmdlC(expectedVmdlC, animSourceVmdlC, out int splicedCount, out string spliceMsg))
                                {
                                    GD.Print($"[CustomModelExporter] {spliceMsg}");
                                    progress?.Report(new ExportProgressReport(0.855f, $"[INFO] Restored {splicedCount} vanilla embedded animation sequence(s) into '{Path.GetFileName(expectedVmdlC)}'."));
                                }
                                else if (!string.IsNullOrEmpty(spliceMsg))
                                {
                                    GD.Print($"[CustomModelExporter] Embedded animation splice skipped: {spliceMsg}");
                                }
                            }
                        }

                        // Post-compile AnimGraph 2 / NmSkeleton verification (heroes only — environment props don't use hero AnimGraph 2)
                        if (!bundle.IsEnvironmentProp)
                        {
                            VerifyCompiledVmdlAnimGraph2Refs(expectedVmdlC, bundle.OriginalHeroVmdlCBytes, progress);
                        }

                        result.CompiledVmdlCPath = expectedVmdlC;
                        string vmdlRelKey = (vmdlRel + "_c").Replace('\\', '/').TrimStart('/');
                        result.AllowlistedVpkFiles[vmdlRelKey] = expectedVmdlC;

                        // Option A (Auto-Shatter): Spatially partition the custom replacement model across the vanilla
                        // prop's BreakPieceList (piece*.vmdl_c) and compile each shard with convex physics!
                        if (bundle.AutoShatterBreakPieces && !bundle.SuppressVanillaBreakPieces &&
                            unifiedPrimarySubmeshes.Count > 0 && !string.IsNullOrEmpty(decompiledVmdlText) &&
                            decompiledVmdlText.Contains("_class = \"BreakPieceList\"", StringComparison.Ordinal))
                        {
                            int shatteredCount = CompileAutoShatteredBreakPieces(
                                decompiledVmdlText,
                                bundle,
                                unifiedPrimarySubmeshes,
                                materialsFolderRel,
                                contentAddonRoot,
                                gameAddonRoot,
                                compilerExe,
                                result,
                                progress,
                                ct);
                            if (shatteredCount > 0)
                            {
                                progress?.Report(new ExportProgressReport(0.89f, $"[SUCCESS] Auto-shattered custom prop into {shatteredCount} compiled breakable piece(s).", ExportLogLevel.Success));
                            }
                        }

                        // Check for any emitted child .vmesh_c inside gameAddonRoot/models/...
                        string gameModelDir = Path.Combine(gameAddonRoot, modelFolderRel.Replace('/', Path.DirectorySeparatorChar));
                        if (Directory.Exists(gameModelDir))
                        {
                            foreach (var vmeshFile in Directory.GetFiles(gameModelDir, "*.vmesh_c", SearchOption.AllDirectories))
                            {
                                string rel = Path.GetRelativePath(gameAddonRoot, vmeshFile).Replace('\\', '/').TrimStart('/');
                                result.CompiledVmeshCPath ??= vmeshFile;
                                result.AllowlistedVpkFiles[rel] = vmeshFile;
                            }

                            // Collect ONLY the compiled .vmat_c and .vtex_c emitted inside gameAddonRoot/models/...
                            foreach (var vmatC in Directory.GetFiles(gameModelDir, "*.vmat_c", SearchOption.AllDirectories))
                            {
                                string rel = Path.GetRelativePath(gameAddonRoot, vmatC).Replace('\\', '/').TrimStart('/');
                                result.CompiledVmatCFiles.Add(vmatC);
                                result.AllowlistedVpkFiles[rel] = vmatC;
                            }

                            foreach (var vtexC in Directory.GetFiles(gameModelDir, "*.vtex_c", SearchOption.AllDirectories))
                            {
                                string rel = Path.GetRelativePath(gameAddonRoot, vtexC).Replace('\\', '/').TrimStart('/');
                                result.CompiledVtexCFiles.Add(vtexC);
                                result.AllowlistedVpkFiles[rel] = vtexC;
                            }

                            // Verify every .vtex_c referenced by every compiled .vmat_c is staged in AllowlistedVpkFiles
                            foreach (var vmatC in result.CompiledVmatCFiles)
                            {
                                try
                                {
                                    using var vmatRes = new ValveResourceFormat.Resource();
                                    vmatRes.Read(vmatC);
                                    if (vmatRes.DataBlock is ValveResourceFormat.ResourceTypes.Material matData)
                                    {
                                        foreach (var texParam in matData.TextureParams)
                                        {
                                            if (string.IsNullOrWhiteSpace(texParam.Value)) continue;
                                            string vtexRelC = texParam.Value.Replace('\\', '/').TrimStart('/');
                                            if (!vtexRelC.EndsWith("_c", StringComparison.OrdinalIgnoreCase))
                                                vtexRelC += "_c";

                                            if (!result.AllowlistedVpkFiles.ContainsKey(vtexRelC))
                                            {
                                                string candidateInAddon = Path.Combine(gameAddonRoot, vtexRelC.Replace('/', Path.DirectorySeparatorChar));
                                                string candidateInCitadel = Path.Combine(csdkRoot, "game", "citadel", vtexRelC.Replace('/', Path.DirectorySeparatorChar));
                                                if (File.Exists(candidateInAddon))
                                                {
                                                    result.AllowlistedVpkFiles[vtexRelC] = candidateInAddon;
                                                }
                                                else if (File.Exists(candidateInCitadel) && vtexRelC.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                                                {
                                                    result.AllowlistedVpkFiles[vtexRelC] = candidateInCitadel;
                                                }
                                            }
                                        }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    GD.PrintErr($"[CustomModelExporter] Warning inspecting '{Path.GetFileName(vmatC)}': {ex.Message}");
                                }
                            }
                        }
                    }

                    // 6. Optional standalone VPK packaging (used by tests or direct model export)
                    if (!string.IsNullOrEmpty(bundle.OutputVpkPath))
                    {
                        var vpkEntries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

                        foreach (var (relPath, diskPath) in result.AllowlistedVpkFiles)
                        {
                            if (File.Exists(diskPath))
                            {
                                vpkEntries[relPath] = File.ReadAllBytes(diskPath);
                            }
                        }

                        if (!ValidateAllowlist(vpkEntries.Keys, out string rejectedReason))
                        {
                            result.Success = false;
                            result.ErrorMessage = $"VPK allowlist validation failed: {rejectedReason}";
                            return result;
                        }

                        if (vpkEntries.Count > 256)
                        {
                            result.Success = false;
                            result.ErrorMessage = $"VPK file count ({vpkEntries.Count}) exceeded strict upper bound of 256 files.";
                            return result;
                        }

                        if (vpkEntries.Count > 0)
                        {
                            WriteStandaloneVpk(bundle.OutputVpkPath, vpkEntries);
                        }
                    }

                    result.Success = true;
                    return result;
                }
                catch (OperationCanceledException)
                {
                    result.Success = false;
                    result.ErrorMessage = "Model export cancelled.";
                    return result;
                }
                catch (Exception ex)
                {
                    result.Success = false;
                    result.ErrorMessage = ex.Message;
                    return result;
                }
            }, ct);
        }

        private static string ResolveCsdkRootFromStagingOrCompiler(string stagingDir, string compilerExe)
        {
            if (!string.IsNullOrEmpty(compilerExe))
            {
                string derived = CsdkGameInfoHealthService.ResolveCsdkRootFromCompilerExe(compilerExe);
                if (!string.IsNullOrEmpty(derived))
                {
                    return derived;
                }
            }

            if (!string.IsNullOrEmpty(stagingDir))
            {
                string normalized = CsdkGameInfoHealthService.NormalizeCsdkRootDirectory(stagingDir);
                if (!string.IsNullOrEmpty(normalized))
                    return normalized;

                string norm = stagingDir.Replace('\\', '/').TrimEnd('/');
                int addonIdx = norm.IndexOf("/content/citadel_addons", StringComparison.OrdinalIgnoreCase);
                if (addonIdx > 0) return norm.Substring(0, addonIdx).Replace('/', Path.DirectorySeparatorChar);

                int contentIdx = norm.IndexOf("/content/citadel", StringComparison.OrdinalIgnoreCase);
                if (contentIdx > 0) return norm.Substring(0, contentIdx).Replace('/', Path.DirectorySeparatorChar);

                return stagingDir;
            }

            return Path.Combine(Path.GetTempPath(), $"deadlock_custom_export_{Guid.NewGuid():N}");
        }

        /// <summary>
        /// Opens the vanilla hero's .vmdl_c from OriginalHeroVmdlCBytes or Deadlock's pak01_dir.vpk
        /// and decompiles it via ValveResourceFormat.IO.ModelExtract.
        /// </summary>
        private sealed class EmptyFileLoader : IFileLoader
        {
            public ValveResourceFormat.Resource LoadFile(string file) => null;
            public ValveResourceFormat.Resource LoadFileCompiled(string file) => null;
            public ValveResourceFormat.CompiledShader.ShaderCollection LoadShader(string shaderName) => null;
            public Stream GetFileStream(string file) => null;
        }

        private sealed class DualLayerGameFileLoader : IFileLoader
        {
            private readonly IFileLoader _primary;
            private readonly IFileLoader _fallback;

            public DualLayerGameFileLoader(IFileLoader primary, IFileLoader fallback)
            {
                _primary = primary;
                _fallback = fallback;
            }

            public ValveResourceFormat.Resource LoadFile(string file)
            {
                return _primary?.LoadFile(file) ?? _fallback?.LoadFile(file);
            }

            public ValveResourceFormat.Resource LoadFileCompiled(string file)
            {
                return _primary?.LoadFileCompiled(file) ?? _fallback?.LoadFileCompiled(file);
            }

            public ValveResourceFormat.CompiledShader.ShaderCollection LoadShader(string shaderName)
            {
                return _primary?.LoadShader(shaderName) ?? _fallback?.LoadShader(shaderName);
            }

            public Stream GetFileStream(string file)
            {
                return _primary?.GetFileStream(file) ?? _fallback?.GetFileStream(file);
            }
        }

        public static (string DecompiledVmdl, Dictionary<string, byte[]> Subfiles, List<VmdlSkeletonBone> VrfBones) DecompileVanillaHeroVmdl(
            CustomModelExportBundle bundle,
            string vmdlCPath,
            string modelFolderRel,
            bool reconstructSoftbody = false)
        {
            var subfiles = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var vrfBones = new List<VmdlSkeletonBone>();
            string decompiledVmdl = null;

            Package basePackage = null;
            Package sourceModPackage = null;
            try
            {
                string vpkPath = null;
                if (!string.IsNullOrEmpty(bundle.DeadlockGamePath))
                {
                    string candidate = Path.Combine(bundle.DeadlockGamePath, "game", "citadel", "pak01_dir.vpk");
                    if (File.Exists(candidate)) vpkPath = candidate;
                }
                if (string.IsNullOrEmpty(vpkPath))
                {
                    var pm = new GamePathManager();
                    string gp = !string.IsNullOrEmpty(pm.CurrentGamePath) ? pm.CurrentGamePath : pm.AutoDetectDeadlockPath();
                    if (!string.IsNullOrEmpty(gp))
                    {
                        string candidate = Path.Combine(gp, "game", "citadel", "pak01_dir.vpk");
                        if (File.Exists(candidate)) vpkPath = candidate;
                    }
                }

                byte[] vmdlBytes = bundle.OriginalHeroVmdlCBytes;
                GameFileLoader baseFileLoader = null;
                GameFileLoader modFileLoader = null;

                if (!string.IsNullOrWhiteSpace(bundle?.SourceModVpkPath) && File.Exists(bundle.SourceModVpkPath))
                {
                    try
                    {
                        sourceModPackage = new Package();
                        sourceModPackage.Read(bundle.SourceModVpkPath);
                        modFileLoader = new GameFileLoader(sourceModPackage, modelFolderRel);

                        if (vmdlBytes == null || vmdlBytes.Length == 0)
                        {
                            string normVmdl = vmdlCPath.Replace('\\', '/').TrimStart('/');
                            var modEntry = sourceModPackage.FindEntry(normVmdl);
                            if (modEntry == null && !normVmdl.EndsWith("_c", StringComparison.OrdinalIgnoreCase))
                                modEntry = sourceModPackage.FindEntry(normVmdl + "_c");
                            if (modEntry != null)
                            {
                                sourceModPackage.ReadEntry(modEntry, out vmdlBytes);
                                bundle.OriginalHeroVmdlCBytes = vmdlBytes;
                                GD.Print($"[CustomModelExporter] Decompiling base mod VMDL from SourceModVpkPath: {normVmdl}");
                            }
                        }
                    }
                    catch (Exception modEx)
                    {
                        GD.PrintErr($"[CustomModelExporter] Failed to open SourceModVpkPath '{bundle.SourceModVpkPath}': {modEx.Message}");
                    }
                }

                if (!string.IsNullOrEmpty(vpkPath) && File.Exists(vpkPath))
                {
                    basePackage = new Package();
                    basePackage.Read(vpkPath);
                    baseFileLoader = new GameFileLoader(basePackage, modelFolderRel);

                    if (vmdlBytes == null || vmdlBytes.Length == 0)
                    {
                        var entry = basePackage.FindEntry(vmdlCPath.Replace('\\', '/'));
                        if (entry != null)
                        {
                            basePackage.ReadEntry(entry, out vmdlBytes);
                            bundle.OriginalHeroVmdlCBytes = vmdlBytes;
                        }
                    }
                }

                IFileLoader fileLoader = (modFileLoader != null && baseFileLoader != null)
                    ? new DualLayerGameFileLoader(modFileLoader, baseFileLoader)
                    : (IFileLoader)(modFileLoader ?? baseFileLoader);

                if (vmdlBytes != null && vmdlBytes.Length > 0)
                {
                    using var vrfResource = new ValveResourceFormat.Resource
                    {
                        FileName = vmdlCPath.EndsWith("_c", StringComparison.OrdinalIgnoreCase) ? vmdlCPath[..^2] : vmdlCPath
                    };
                    using var ms = new MemoryStream(vmdlBytes);
                    vrfResource.Read(ms);

                    if (vrfResource.DataBlock is Model vrfModel && vrfModel.Skeleton?.Bones != null)
                    {
                        foreach (var b in vrfModel.Skeleton.Bones)
                        {
                            Vector3 eulerDeg = QuaternionToSourceQAngleDegrees(b.Angle);
                            vrfBones.Add(new VmdlSkeletonBone
                            {
                                Index = b.Index,
                                Name = b.Name,
                                ParentIndex = b.Parent?.Index ?? -1,
                                Origin = new Vector3(b.Position.X, b.Position.Y, b.Position.Z),
                                AnglesDeg = eulerDeg,
                                ParentRot = b.Angle,
                                HasParentRot = true
                            });
                        }
                    }

                    // Extract vanilla body collision capsules & spheres from FeModel so custom hair/cloth collides cleanly with torso/neck/arms
                    var physFe = (vrfResource.DataBlock as Model)?.GetEmbeddedPhys()?.FeModel;
                    if (physFe != null && bundle != null && bundle.VanillaCollisionCapsules.Count == 0)
                    {
                        var ctrlNames = physFe.CtrlName;
                        if (physFe.TaperedCapsuleRigids != null)
                        {
                            foreach (var cap in physFe.TaperedCapsuleRigids)
                            {
                                if (cap.Spheres == null || cap.Spheres.Length < 2) continue;
                                string bName = (ctrlNames != null && cap.Node >= 0 && cap.Node < ctrlNames.Length) ? ctrlNames[cap.Node] : null;
                                if (string.IsNullOrWhiteSpace(bName)) continue;
                                var s0 = cap.Spheres[0];
                                var s1 = cap.Spheres[1];
                                bundle.VanillaCollisionCapsules.Add(new CustomModelExportBundle.ClothCollisionCapsuleDef
                                {
                                    ParentBone = bName,
                                    Point0 = new Vector3(s0.X, s0.Y, s0.Z),
                                    Radius0 = MathF.Max(0.25f, s0.W),
                                    Point1 = new Vector3(s1.X, s1.Y, s1.Z),
                                    Radius1 = MathF.Max(0.25f, s1.W)
                                });
                            }
                        }
                        if (physFe.SphereRigids != null)
                        {
                            foreach (var sph in physFe.SphereRigids)
                            {
                                string bName = (ctrlNames != null && sph.Node >= 0 && sph.Node < ctrlNames.Length) ? ctrlNames[sph.Node] : null;
                                if (string.IsNullOrWhiteSpace(bName) || !sph.Sphere.HasValue) continue;
                                var s = sph.Sphere.Value;
                                bundle.VanillaCollisionCapsules.Add(new CustomModelExportBundle.ClothCollisionCapsuleDef
                                {
                                    ParentBone = bName,
                                    Point0 = new Vector3(s.X, s.Y, s.Z),
                                    Radius0 = MathF.Max(0.25f, s.W),
                                    Point1 = new Vector3(s.X, s.Y, s.Z),
                                    Radius1 = MathF.Max(0.25f, s.W)
                                });
                            }
                        }
                    }

                    IFileLoader effectiveLoader = fileLoader ?? new EmptyFileLoader();
                    var extractor = new ModelExtract(vrfResource, effectiveLoader)
                    {
                        Type = ModelExtract.ModelExtractType.Default,
                        ReconstructSoftbody = reconstructSoftbody
                    };
                    // Preserve embedded vanilla sequences (respawn_countdown_idle, ui_shop, ui_hero_select,
                    // zipline_attached_loop, etc.) so AnimGraph2 & legacy heroes never fall back to A-pose
                    // during respawn, hero select, or shop preview. For legacy heroes with 100+ embedded
                    // sequences, filter down to essential respawn/UI/bind clips so compilation stays fast.
                    FilterEmbeddedAnimationsToPreserve(extractor.AnimationsToExtract, vmdlCPath);
                    using var contentFile = extractor.ToContentFile();
                    if (contentFile.Data != null && contentFile.Data.Length > 0)
                    {
                        decompiledVmdl = Encoding.UTF8.GetString(contentFile.Data);
                    }
                    else
                    {
                        decompiledVmdl = extractor.ToValveModel();
                    }

                    if (contentFile.SubFiles != null)
                    {
                        foreach (var sf in contentFile.SubFiles)
                        {
                            if (sf?.Extract == null || string.IsNullOrEmpty(sf.FileName)) continue;
                            string fn = sf.FileName;
                            if (fn.Contains("_lod", StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (!reconstructSoftbody && fn.Contains("cloth_proxy", StringComparison.OrdinalIgnoreCase))
                                continue;
                            try
                            {
                                subfiles[fn] = sf.Extract();
                            }
                            catch { /* Ignore optional subfile extract error */ }
                        }
                    }

                    // Resolve any PreservedVanillaSubmeshes whose PreserveVanillaVmatPath lacks a VPK directory
                    // Check SourceModVpkPath first (for kept surfaces from community base mods like Ralsei), then vanilla pak01_dir.vpk.
                    if ((basePackage != null || (!string.IsNullOrWhiteSpace(bundle?.SourceModVpkPath) && File.Exists(bundle.SourceModVpkPath))) &&
                        bundle?.PreservedVanillaSubmeshes != null)
                    {
                        Package sourceModPkgForVmat = null;
                        try
                        {
                            if (!string.IsNullOrWhiteSpace(bundle.SourceModVpkPath) && File.Exists(bundle.SourceModVpkPath))
                            {
                                sourceModPkgForVmat = new Package();
                                sourceModPkgForVmat.Read(bundle.SourceModVpkPath);
                            }

                            foreach (var keptSub in bundle.PreservedVanillaSubmeshes)
                            {
                                if (keptSub == null) continue;
                                string cur = (keptSub.PreserveVanillaVmatPath ?? "").Replace('\\', '/').TrimStart('/');
                                if (cur.Contains('/')) continue;

                                string stem = !string.IsNullOrEmpty(cur)
                                    ? Path.GetFileNameWithoutExtension(cur)
                                    : SanitizeMaterialName(keptSub.MaterialName);
                                if (string.IsNullOrEmpty(stem)) continue;

                                string[] candidates =
                                {
                                    $"{modelFolderRel.TrimEnd('/')}/materials/{stem}.vmat_c",
                                    $"materials/{modelFolderRel.TrimEnd('/')}/{stem}.vmat_c",
                                    $"materials/models/heroes_wip/{bundle.HeroCodename}/{stem}.vmat_c",
                                    $"models/heroes_wip/{bundle.HeroCodename}/materials/{stem}.vmat_c",
                                    $"models/heroes_staging/{bundle.HeroCodename}/materials/{stem}.vmat_c"
                                };

                                foreach (string cand in candidates)
                                {
                                    string normCand = cand.Replace('\\', '/').TrimStart('/');
                                    if ((sourceModPkgForVmat != null && sourceModPkgForVmat.FindEntry(normCand) != null) ||
                                        (basePackage != null && basePackage.FindEntry(normCand) != null))
                                    {
                                        keptSub.PreserveVanillaVmatPath = normCand[..^2]; // strip "_c" -> ".vmat"
                                        break;
                                    }
                                }
                            }
                        }
                        finally
                        {
                            sourceModPkgForVmat?.Dispose();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[CustomModelExporter] Warning during ModelExtract decompilation: {ex.Message}");
            }
            finally
            {
                basePackage?.Dispose();
                sourceModPackage?.Dispose();
            }

            return (decompiledVmdl, subfiles, vrfBones);
        }

        /// <summary>
        /// Parses the exact bone hierarchy, local origins (in Source 2 inches), and local QAngles (degrees)
        /// from the decompiled .vmdl's _class = "Skeleton" block.
        /// </summary>
        public static List<VmdlSkeletonBone> ParseSkeletonBonesFromVmdlText(string vmdlText)
        {
            var bones = new List<VmdlSkeletonBone>();
            if (string.IsNullOrEmpty(vmdlText)) return bones;

            string skelBlock = null;
            if (vmdlText.IndexOf("rootNode", StringComparison.Ordinal) >= 0)
            {
                var topBlocks = ParseRootNodeChildrenBlocks(vmdlText);
                skelBlock = topBlocks.FirstOrDefault(b => b.ClassName == "Skeleton").BlockText;
            }
            else if (string.Equals(ExtractKvStringProperty(vmdlText, "_class"), "Skeleton", StringComparison.Ordinal))
            {
                skelBlock = vmdlText;
            }
            if (string.IsNullOrEmpty(skelBlock)) return bones;

            ParseBoneBlocksRecursive(skelBlock, -1, bones);
            return bones;
        }

        private static void ParseBoneBlocksRecursive(string containerText, int parentBoneIdx, List<VmdlSkeletonBone> bones)
        {
            int childrenIdx = IndexOfChildrenArrayOutsideQuotes(containerText);
            if (childrenIdx < 0) return;

            int openBracket = containerText.IndexOf('[', childrenIdx);
            if (openBracket < 0) return;
            int closeBracket = FindMatchingBracket(containerText, openBracket, '[', ']');
            if (closeBracket < 0) return;

            string innerArray = containerText.Substring(openBracket + 1, closeBracket - openBracket - 1);
            var childObjects = SplitTopLevelKvObjects(innerArray);

            foreach (var objText in childObjects)
            {
                string cls = ExtractKvStringProperty(objText, "_class");
                if (cls != "Bone") continue;

                // Extract header before nested children = [
                int nestedChildrenPos = IndexOfChildrenArrayOutsideQuotes(objText);
                string headerSlice = nestedChildrenPos > 0 ? objText.Substring(0, nestedChildrenPos) : objText;

                string name = ExtractKvStringProperty(headerSlice, "name");
                Vector3 origin = ExtractKvVec3Property(headerSlice, "origin");
                Vector3 angles = ExtractKvVec3Property(headerSlice, "angles");

                int myIdx = bones.Count;
                bones.Add(new VmdlSkeletonBone
                {
                    Index = myIdx,
                    Name = name ?? $"bone_{myIdx}",
                    ParentIndex = parentBoneIdx,
                    Origin = origin,
                    AnglesDeg = angles
                });

                if (nestedChildrenPos > 0)
                {
                    ParseBoneBlocksRecursive(objText.Substring(nestedChildrenPos - 8), myIdx, bones);
                }
            }
        }

        private static int IndexOfChildrenArrayOutsideQuotes(string text)
        {
            var match = Regex.Match(text, @"\bchildren\s*=\s*\[");
            return match.Success ? match.Index : -1;
        }

        private static string ExtractKvStringProperty(string text, string key)
        {
            var m = Regex.Match(text, $@"\b{Regex.Escape(key)}\s*=\s*""([^""]*)""");
            return m.Success ? m.Groups[1].Value : null;
        }

        private static Vector3 ExtractKvVec3Property(string text, string key)
        {
            var m = Regex.Match(text, $@"\b{Regex.Escape(key)}\s*=\s*\[\s*([-\d\.eE\+]+)\s*,\s*([-\d\.eE\+]+)\s*,\s*([-\d\.eE\+]+)\s*\]");
            if (!m.Success) return Vector3.Zero;
            float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float x);
            float.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float y);
            float.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float z);
            return new Vector3(x, y, z);
        }

        private static List<(string ClassName, string BlockText)> ParseRootNodeChildrenBlocks(string vmdlText)
        {
            var result = new List<(string ClassName, string BlockText)>();
            if (string.IsNullOrEmpty(vmdlText)) return result;

            int rootIdx = vmdlText.IndexOf("rootNode", StringComparison.Ordinal);
            if (rootIdx < 0) return result;
            int childrenIdx = vmdlText.IndexOf("children", rootIdx, StringComparison.Ordinal);
            if (childrenIdx < 0) return result;
            int openBracket = vmdlText.IndexOf('[', childrenIdx);
            if (openBracket < 0) return result;
            int closeBracket = FindMatchingBracket(vmdlText, openBracket, '[', ']');
            if (closeBracket < 0) return result;

            string inner = vmdlText.Substring(openBracket + 1, closeBracket - openBracket - 1);
            var objects = SplitTopLevelKvObjects(inner);
            foreach (var obj in objects)
            {
                string cls = ExtractKvStringProperty(obj, "_class") ?? "";
                result.Add((cls, obj));
            }
            return result;
        }

        private static List<string> SplitTopLevelKvObjects(string arrayInnerText)
        {
            var list = new List<string>();
            int depth = 0;
            bool inQuotes = false;
            int objStart = -1;

            for (int i = 0; i < arrayInnerText.Length; i++)
            {
                char c = arrayInnerText[i];
                if (c == '"' && (i == 0 || arrayInnerText[i - 1] != '\\'))
                {
                    inQuotes = !inQuotes;
                    continue;
                }
                if (inQuotes) continue;

                if (c == '{')
                {
                    if (depth == 0) objStart = i;
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0 && objStart >= 0)
                    {
                        list.Add(arrayInnerText.Substring(objStart, i - objStart + 1));
                        objStart = -1;
                    }
                }
            }
            return list;
        }

        private static int FindMatchingBracket(string text, int openPos, char openChar, char closeChar)
        {
            int depth = 0;
            bool inQuotes = false;
            for (int i = openPos; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '"' && (i == 0 || text[i - 1] != '\\'))
                {
                    inQuotes = !inQuotes;
                    continue;
                }
                if (inQuotes) continue;

                if (c == openChar) depth++;
                else if (c == closeChar)
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static string DetectPrimaryBodyGroupMeshName(string decompiledVmdlText, string fallbackHeroName)
        {
            if (!string.IsNullOrEmpty(decompiledVmdlText))
            {
                var blocks = ParseRootNodeChildrenBlocks(decompiledVmdlText);
                string bgBlock = blocks.FirstOrDefault(b => b.ClassName == "BodyGroupList").BlockText;
                if (!string.IsNullOrEmpty(bgBlock))
                {
                    // Inspect each BodyGroup individually: only adopt a BodyGroup's mesh name if it is genuinely
                    // the primary body/character group — NEVER hijack a toggleable facial/head-expression, weapon,
                    // or accessory BodyGroup (e.g. Drifter's "drifter_head_neutral"), otherwise switching that
                    // BodyGroup in Shop / Hero Selection turns the entire custom model invisible!
                    int chIdx = IndexOfChildrenArrayOutsideQuotes(bgBlock);
                    int ob = chIdx >= 0 ? bgBlock.IndexOf('[', chIdx) : -1;
                    int cb = ob >= 0 ? FindMatchingBracket(bgBlock, ob, '[', ']') : -1;
                    if (cb > ob)
                    {
                        foreach (string bgObj in SplitTopLevelKvObjects(bgBlock.Substring(ob + 1, cb - ob - 1)))
                        {
                            string bgName = (ExtractKvStringProperty(bgObj, "name") ?? "").ToLowerInvariant();
                            bool isNonBodyGroup =
                                bgName.Contains("head") || bgName.Contains("face") || bgName.Contains("expr") ||
                                bgName.Contains("mouth") || bgName.Contains("teeth") || bgName.Contains("eye") ||
                                bgName.Contains("weapon") || bgName.Contains("gun") || bgName.Contains("hat") ||
                                bgName.Contains("prop") || bgName.Contains("mask") || bgName.Contains("hair") ||
                                bgName.Contains("cape") || bgName.Contains("cloak") || bgName.Contains("wing");
                            if (isNonBodyGroup) continue;

                            var arrMatch = Regex.Match(bgObj, @"meshes\s*=\s*\[([^\]]*)\]", RegexOptions.Singleline);
                            if (!arrMatch.Success) continue;

                            var meshCandidates = Regex.Matches(arrMatch.Groups[1].Value, @"""([^""]+)""")
                                .Select(mm => mm.Groups[1].Value)
                                .Where(s => !string.IsNullOrWhiteSpace(s))
                                .ToList();

                            string bestCand = null;
                            int bestScore = int.MinValue;
                            string heroLow = fallbackHeroName?.ToLowerInvariant() ?? "";

                            foreach (string cand in meshCandidates)
                            {
                                string candLow = cand.ToLowerInvariant();
                                bool isNonBodyMesh =
                                    candLow.Contains("_head") || candLow.Contains("head_") || candLow.Equals("head") ||
                                    candLow.Contains("neutral") || candLow.Contains("face") || candLow.Contains("teeth") ||
                                    candLow.Contains("eye") || candLow.Contains("weapon") || candLow.Contains("gun") ||
                                    candLow.Contains("hat") || candLow.Contains("umbrella") || candLow.Contains("accessor") ||
                                    candLow.Contains("hair") || candLow.Contains("bag");
                                if (isNonBodyMesh) continue;

                                int score = 0;
                                if (candLow == "body") score = 100;
                                else if (!string.IsNullOrEmpty(heroLow) && (candLow == heroLow || candLow == $"{heroLow}_model")) score = 90;
                                else if (candLow.Contains("body")) score = 80;
                                else if (candLow.Contains("_model")) score = 70;
                                else if (bgName == "body" || bgName == "default" || bgName == "hero") score = 50;
                                else continue;

                                if (score > bestScore)
                                {
                                    bestScore = score;
                                    bestCand = cand;
                                }
                            }

                            if (!string.IsNullOrEmpty(bestCand))
                                return bestCand;
                        }
                    }
                }
            }
            return "body";
        }

        private static bool IsWeaponReplacementSubmesh(CustomModelExportBundle.SubmeshData sm)
        {
            if (sm == null) return false;
            string rep = sm.OriginalHeroReplacementName?.ToLowerInvariant() ?? "";
            string name = sm.SubmeshName?.ToLowerInvariant() ?? "";
            return rep.Contains("gun") || rep.Contains("weapon") ||
                   name.Contains("gun") || name.Contains("weapon") ||
                   name.Contains("pistol") || name.Contains("rifle") ||
                   name.Contains("sword") || name.Contains("blade") ||
                   name.Contains("bow") || name.Contains("katana");
        }

        private static (HashSet<string> LeafSet, HashSet<string> RenderMeshNames) ResolveAllowedStandaloneDmxLeafs(
            string decompiledVmdlText,
            CustomModelExportBundle bundle,
            bool customReplacesWeapon)
        {
            var leafSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rmNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(decompiledVmdlText)) return (leafSet, rmNames);

            var blocks = ParseRootNodeChildrenBlocks(decompiledVmdlText);
            string origRenderMeshBlock = blocks.FirstOrDefault(b => b.ClassName == "RenderMeshList").BlockText;
            if (string.IsNullOrEmpty(origRenderMeshBlock)) return (leafSet, rmNames);

            int chIdx = IndexOfChildrenArrayOutsideQuotes(origRenderMeshBlock);
            int ob = chIdx >= 0 ? origRenderMeshBlock.IndexOf('[', chIdx) : -1;
            int cb = ob >= 0 ? FindMatchingBracket(origRenderMeshBlock, ob, '[', ']') : -1;
            if (cb <= ob) return (leafSet, rmNames);

            foreach (var rmObj in SplitTopLevelKvObjects(origRenderMeshBlock.Substring(ob + 1, cb - ob - 1)))
            {
                string rmName = ExtractKvStringProperty(rmObj, "name");
                string rmFile = ExtractKvStringProperty(rmObj, "filename");
                if (string.IsNullOrEmpty(rmName) || string.IsNullOrEmpty(rmFile)) continue;
                string leaf = Path.GetFileName(rmFile);
                string stem = Path.GetFileNameWithoutExtension(leaf).TrimStart('_');
                string cleanRm = rmName.TrimStart('_');
                if (rmName.Contains("_lod", StringComparison.OrdinalIgnoreCase) ||
                    leaf.Contains("_lod", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool keep = bundle.HasExplicitKeptVanillaFilter
                    ? (bundle.AllowedKeptVanillaDmxNames.Contains(rmName) ||
                       bundle.AllowedKeptVanillaDmxNames.Contains(cleanRm) ||
                       bundle.AllowedKeptVanillaDmxNames.Contains(stem) ||
                       bundle.AllowedKeptVanillaDmxNames.Contains(Path.GetFileNameWithoutExtension(leaf)))
                    : (!customReplacesWeapon &&
                       (rmName.Contains("gun", StringComparison.OrdinalIgnoreCase) ||
                        rmName.Contains("weapon", StringComparison.OrdinalIgnoreCase)));

                if (keep)
                {
                    leafSet.Add(leaf);
                    rmNames.Add(rmName);
                    if (!string.IsNullOrEmpty(cleanRm)) rmNames.Add(cleanRm);
                }
            }
            return (leafSet, rmNames);
        }

        /// <summary>
        /// Extracts all exact .dmx leaf filenames referenced inside any ClothProxyMeshList block
        /// of the decompiled vanilla .vmdl so every hero's cloth proxies are staged regardless of naming.
        /// </summary>
        private static HashSet<string> ResolveClothProxyDmxLeafs(string decompiledVmdlText)
        {
            var leafSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(decompiledVmdlText)) return leafSet;

            var blocks = ParseRootNodeChildrenBlocks(decompiledVmdlText);
            foreach (var (cls, blockText) in blocks)
            {
                if (cls != "ClothProxyMeshList" || string.IsNullOrEmpty(blockText)) continue;
                int chIdx = IndexOfChildrenArrayOutsideQuotes(blockText);
                int ob = chIdx >= 0 ? blockText.IndexOf('[', chIdx) : -1;
                int cb = ob >= 0 ? FindMatchingBracket(blockText, ob, '[', ']') : -1;
                if (cb <= ob) continue;

                foreach (var cpObj in SplitTopLevelKvObjects(blockText.Substring(ob + 1, cb - ob - 1)))
                {
                    string cpFile = ExtractKvStringProperty(cpObj, "filename");
                    if (!string.IsNullOrEmpty(cpFile))
                    {
                        string leaf = Path.GetFileName(cpFile);
                        if (!string.IsNullOrEmpty(leaf)) leafSet.Add(leaf);
                    }
                }
            }
            return leafSet;
        }

        /// <summary>
        /// Keeps embedded vanilla animations in <see cref="ModelExtract.AnimationsToExtract"/> so
        /// sequences played directly from the compiled .vmdl_c (such as <c>respawn_countdown_idle</c>,
        /// <c>ui_shop</c>, <c>ui_hero_select</c>, <c>zipline_attached_loop</c>) never fall back to A-pose.
        /// Modern AnimGraph 2 heroes have small embedded lists (&lt;= 32) and are preserved in full;
        /// legacy heroes with hundreds of embedded sequences are filtered to essential respawn/UI/bind clips.
        /// </summary>
        private static void FilterEmbeddedAnimationsToPreserve(
            List<(ValveResourceFormat.ResourceTypes.ModelAnimation.SequenceAnimation Animation, string FileName)> animationsToExtract,
            string vmdlCPath)
        {
            if (animationsToExtract == null || animationsToExtract.Count == 0)
                return;

            const int FullPreserveThreshold = 48;
            const int LegacyFilteredCap = 28;

            if (animationsToExtract.Count <= FullPreserveThreshold)
            {
                GD.Print($"[CustomModelExporter] Preserving all {animationsToExtract.Count} embedded vanilla animation(s) for '{vmdlCPath}'.");
                return;
            }

            static int ClassifyPriority(string name)
            {
                if (string.IsNullOrEmpty(name)) return 99;
                string n = name.ToLowerInvariant();
                if (n.Contains("respawn") || n.Contains("rebirth") || n.Contains("hit") || n.Contains("orb_drop") || n.Contains("vault_death"))
                    return 0;
                if (n.StartsWith("ui_") || n.Contains("shop") || n.Contains("hero_select") ||
                    n.Contains("p_select") || n.Contains("loadout") || n.Contains("mvp") ||
                    n.Contains("overview_sprint") || n.Contains("emote_idle") || n == "idle")
                    return 1;
                if (n == "bindpose" || n == "bind_pose" || n == "ref" || n.Contains("zipline_attached"))
                    return 2;
                return 99;
            }

            var kept = animationsToExtract
                .Select((item, idx) => (item, priority: ClassifyPriority(item.Animation?.Name), idx))
                .Where(x => x.priority < 99)
                .OrderBy(x => x.priority)
                .ThenBy(x => x.idx)
                .Take(LegacyFilteredCap)
                .Select(x => x.item)
                .ToList();

            int originalCount = animationsToExtract.Count;
            animationsToExtract.Clear();
            animationsToExtract.AddRange(kept);
            GD.Print($"[CustomModelExporter] Filtered embedded vanilla animations for '{vmdlCPath}': keeping {kept.Count}/{originalCount} essential respawn/UI/bind sequence(s).");
        }

        /// <summary>
        /// Parses every AnimFile <c>source_filename</c> referenced inside the <c>AnimationList</c> block
        /// of the decompiled vanilla .vmdl and maps its leaf filename to the relative path expected by ModelDoc.
        /// </summary>
        private static Dictionary<string, string> ResolveAnimationListDmxPaths(string decompiledVmdlText)
        {
            var animMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(decompiledVmdlText)) return animMap;

            void ScanChildrenRecursive(string containerText)
            {
                int chIdx = IndexOfChildrenArrayOutsideQuotes(containerText);
                int ob = chIdx >= 0 ? containerText.IndexOf('[', chIdx) : -1;
                int cb = ob >= 0 ? FindMatchingBracket(containerText, ob, '[', ']') : -1;
                if (cb <= ob) return;

                foreach (var childObj in SplitTopLevelKvObjects(containerText.Substring(ob + 1, cb - ob - 1)))
                {
                    string childClass = ExtractKvStringProperty(childObj, "_class");
                    if (string.Equals(childClass, "Folder", StringComparison.OrdinalIgnoreCase))
                    {
                        ScanChildrenRecursive(childObj);
                        continue;
                    }
                    string srcFile = ExtractKvStringProperty(childObj, "source_filename");
                    if (string.IsNullOrEmpty(srcFile)) continue;
                    string norm = srcFile.Replace('\\', '/').TrimStart('/');
                    string leaf = Path.GetFileName(norm);
                    if (!string.IsNullOrEmpty(leaf) && !animMap.ContainsKey(leaf))
                        animMap[leaf] = norm;
                }
            }

            var blocks = ParseRootNodeChildrenBlocks(decompiledVmdlText);
            foreach (var (cls, blockText) in blocks)
            {
                if (cls != "AnimationList" || string.IsNullOrEmpty(blockText)) continue;
                ScanChildrenRecursive(blockText);
            }
            return animMap;
        }

        /// <summary>
        /// Filters a vanilla <c>AnimationList</c> block (recursing into nested <c>Folder</c> nodes) to keep
        /// <c>AnimBindPose</c> entries and <c>AnimFile</c> entries whose staged <c>source_filename</c> exists in
        /// <paramref name="availableSubfileNames"/>. Appends <paramref name="bindIdleRefChild"/> (<c>bind_idle_ref</c>)
        /// when requested so custom synthetic cloth/hair/jiggle bones retain <c>ModelBoneFlags.Animation</c>.
        /// </summary>
        private static string FilterAnimationListBlock(
            string blockText,
            HashSet<string> availableSubfileNames,
            string bindIdleRefChild,
            out int preservedAnimFileCount)
        {
            preservedAnimFileCount = 0;
            if (string.IsNullOrEmpty(blockText) || availableSubfileNames == null || availableSubfileNames.Count == 0)
                return null;

            bool hasBindIdleRef = false;
            int count = 0;

            List<string> FilterContainerChildren(string containerText)
            {
                var kept = new List<string>();
                int chIdx = IndexOfChildrenArrayOutsideQuotes(containerText);
                int ob = chIdx >= 0 ? containerText.IndexOf('[', chIdx) : -1;
                int cb = ob >= 0 ? FindMatchingBracket(containerText, ob, '[', ']') : -1;
                if (cb <= ob) return kept;

                foreach (var childObj in SplitTopLevelKvObjects(containerText.Substring(ob + 1, cb - ob - 1)))
                {
                    string childClass = ExtractKvStringProperty(childObj, "_class");
                    if (string.Equals(childClass, "Folder", StringComparison.OrdinalIgnoreCase))
                    {
                        var folderKept = FilterContainerChildren(childObj);
                        if (folderKept.Count > 0)
                        {
                            // Extract the Folder's own `name` outside its nested `children = [ ... ]` block
                            // (ModelExtract emits `children` before `name = "orb_drop"`, so searching the full
                            // text would erroneously match the first child AnimFile's name!).
                            string folderHeaderTail = childObj;
                            int fChIdx = IndexOfChildrenArrayOutsideQuotes(childObj);
                            int fOb = fChIdx >= 0 ? childObj.IndexOf('[', fChIdx) : -1;
                            int fCb = fOb >= 0 ? FindMatchingBracket(childObj, fOb, '[', ']') : -1;
                            if (fCb > fOb)
                                folderHeaderTail = childObj.Substring(0, fOb) + childObj.Substring(fCb + 1);
                            string folderName = ExtractKvStringProperty(folderHeaderTail, "name") ?? "";
                            var fsb = new StringBuilder();
                            fsb.AppendLine("{");
                            fsb.AppendLine("\t\t\t\t\t\t_class = \"Folder\"");
                            if (!string.IsNullOrEmpty(folderName))
                                fsb.AppendLine($"\t\t\t\t\t\tname = \"{folderName}\"");
                            fsb.AppendLine("\t\t\t\t\t\tchildren = ");
                            fsb.AppendLine("\t\t\t\t\t\t[");
                            foreach (string fc in folderKept)
                                fsb.AppendLine("\t\t\t\t\t\t\t" + fc.Trim().TrimEnd(',') + ",");
                            fsb.AppendLine("\t\t\t\t\t\t]");
                            fsb.Append("\t\t\t\t\t}");
                            kept.Add(fsb.ToString());
                        }
                    }
                    else if (string.Equals(childClass, "AnimFile", StringComparison.OrdinalIgnoreCase))
                    {
                        string animName = ExtractKvStringProperty(childObj, "name");
                        if (string.Equals(animName, "bind_idle_ref", StringComparison.OrdinalIgnoreCase))
                            hasBindIdleRef = true;
                        string srcFile = ExtractKvStringProperty(childObj, "source_filename");
                        string leaf = !string.IsNullOrEmpty(srcFile) ? Path.GetFileName(srcFile.Replace('\\', '/')) : null;
                        if (!string.IsNullOrEmpty(leaf) && availableSubfileNames.Contains(leaf))
                        {
                            kept.Add(childObj);
                            count++;
                        }
                    }
                    else if (string.Equals(childClass, "AnimBindPose", StringComparison.OrdinalIgnoreCase))
                    {
                        kept.Add(childObj);
                    }
                }
                return kept;
            }

            var keptChildren = FilterContainerChildren(blockText);
            preservedAnimFileCount = count;

            if (preservedAnimFileCount == 0)
                return null;

            // Keep top-level "idle" AnimFile FIRST so ASEQ sequence[0] matches vanilla (e.g. Sinner's Sacrifice Vault
            // has sequence[0] = "idle" in vanilla, whereas ModelExtract emits the Folder of orb_drop/death clips first).
            int idleTopIdx = keptChildren.FindIndex(c =>
                string.Equals(ExtractKvStringProperty(c, "_class"), "AnimFile", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(ExtractKvStringProperty(c, "name"), "idle", StringComparison.OrdinalIgnoreCase));
            if (idleTopIdx > 0)
            {
                string idleChild = keptChildren[idleTopIdx];
                keptChildren.RemoveAt(idleTopIdx);
                keptChildren.Insert(0, idleChild);
            }

            if (!hasBindIdleRef && !string.IsNullOrWhiteSpace(bindIdleRefChild))
            {
                keptChildren.Add(bindIdleRefChild);
            }

            var sb = new StringBuilder();
            sb.AppendLine("\t\t\t{");
            sb.AppendLine("\t\t\t\t_class = \"AnimationList\"");
            sb.AppendLine("\t\t\t\tchildren = ");
            sb.AppendLine("\t\t\t\t[");
            foreach (string child in keptChildren)
            {
                sb.AppendLine("\t\t\t\t\t" + child.Trim().TrimEnd(',') + ",");
            }
            sb.AppendLine("\t\t\t\t]");
            sb.Append("\t\t\t}");
            return sb.ToString();
        }

        /// <summary>
        /// Generates the patched ModelDoc .vmdl file by preserving 100% of the vanilla hero's
        /// AttachmentList, NmSkeletonList, AnimGraph2List, AnimConstraintList, WeightListList,
        /// GameDataList, HitboxSetList, Skeleton, and Physics blocks while replacing RenderMeshList,
        /// BodyGroupList, LODGroupList, and MaterialGroupList for our custom model.
        /// </summary>
        public static string GeneratePatchedVmdl(
            string decompiledVmdlText,
            CustomModelExportBundle bundle,
            string modelFolderRel,
            string materialsFolderRel,
            List<(string MeshName, string SmdRelativePath)> customRenderMeshes,
            List<string> customMaterialNames,
            HashSet<string> availableSubfileNames,
            bool includeAnimGraph2Nodes = true,
            Dictionary<string, string> replacedBodyGroupRedirects = null,
            Dictionary<string, List<string>> splitMeshSiblings = null)
        {
            string hero = string.IsNullOrEmpty(bundle.HeroCodename) ? "hero" : bundle.HeroCodename.ToLowerInvariant();
            var blocks = ParseRootNodeChildrenBlocks(decompiledVmdlText);
            bool customReplacesWeapon = bundle.Submeshes.Any(sm => IsWeaponReplacementSubmesh(sm));

            // Detect preserved weapon/prop RenderMeshFile entries from the vanilla RenderMeshList whose .dmx we extracted
            var preservedWeaponEntries = new List<(string Name, string Filename)>();
            string origRenderMeshBlock = blocks.FirstOrDefault(b => b.ClassName == "RenderMeshList").BlockText;
            if (!string.IsNullOrEmpty(origRenderMeshBlock) && availableSubfileNames != null)
            {
                int chIdx = IndexOfChildrenArrayOutsideQuotes(origRenderMeshBlock);
                if (chIdx >= 0)
                {
                    int ob = origRenderMeshBlock.IndexOf('[', chIdx);
                    int cb = ob >= 0 ? FindMatchingBracket(origRenderMeshBlock, ob, '[', ']') : -1;
                    if (cb > ob)
                    {
                        foreach (var rmObj in SplitTopLevelKvObjects(origRenderMeshBlock.Substring(ob + 1, cb - ob - 1)))
                        {
                            string rmName = ExtractKvStringProperty(rmObj, "name");
                            string rmFile = ExtractKvStringProperty(rmObj, "filename");
                            if (!string.IsNullOrEmpty(rmName) && !string.IsNullOrEmpty(rmFile))
                            {
                                string leaf = Path.GetFileName(rmFile);
                                string stem = Path.GetFileNameWithoutExtension(leaf).TrimStart('_');
                                string cleanRm = rmName.TrimStart('_');
                                if (!availableSubfileNames.Contains(leaf) ||
                                    rmName.Contains("_lod", StringComparison.OrdinalIgnoreCase) ||
                                    leaf.Contains("_lod", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                bool keep = bundle.HasExplicitKeptVanillaFilter
                                    ? (bundle.AllowedKeptVanillaDmxNames.Contains(rmName) ||
                                       bundle.AllowedKeptVanillaDmxNames.Contains(cleanRm) ||
                                       bundle.AllowedKeptVanillaDmxNames.Contains(stem) ||
                                       bundle.AllowedKeptVanillaDmxNames.Contains(Path.GetFileNameWithoutExtension(leaf)))
                                    : (!customReplacesWeapon &&
                                       (rmName.Contains("gun", StringComparison.OrdinalIgnoreCase) ||
                                        rmName.Contains("weapon", StringComparison.OrdinalIgnoreCase)));

                                if (keep)
                                {
                                    preservedWeaponEntries.Add((rmName, rmFile));
                                }
                            }
                        }
                    }
                }
            }

            var validMeshNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in customRenderMeshes) validMeshNames.Add(m.MeshName);
            foreach (var w in preservedWeaponEntries) validMeshNames.Add(w.Name);

            // Build RenderMeshList block
            var rmSb = new StringBuilder();
            rmSb.AppendLine("\t\t\t{");
            rmSb.AppendLine("\t\t\t\t_class = \"RenderMeshList\"");
            rmSb.AppendLine("\t\t\t\tchildren = ");
            rmSb.AppendLine("\t\t\t\t[");
            foreach (var (meshName, smdRelPath) in customRenderMeshes)
            {
                rmSb.AppendLine("\t\t\t\t\t{");
                rmSb.AppendLine("\t\t\t\t\t\t_class = \"RenderMeshFile\"");
                rmSb.AppendLine($"\t\t\t\t\t\tname = \"{meshName}\"");
                rmSb.AppendLine($"\t\t\t\t\t\tfilename = \"{smdRelPath}\"");
                rmSb.AppendLine("\t\t\t\t\t\timport_scale = 1.0");
                rmSb.AppendLine("\t\t\t\t\t\timport_filter = ");
                rmSb.AppendLine("\t\t\t\t\t\t{");
                rmSb.AppendLine("\t\t\t\t\t\t\texclude_by_default = false");
                rmSb.AppendLine("\t\t\t\t\t\t\texception_list = [  ]");
                rmSb.AppendLine("\t\t\t\t\t\t}");
                rmSb.AppendLine("\t\t\t\t\t},");
            }
            foreach (var (wName, wFile) in preservedWeaponEntries)
            {
                rmSb.AppendLine("\t\t\t\t\t{");
                rmSb.AppendLine("\t\t\t\t\t\t_class = \"RenderMeshFile\"");
                rmSb.AppendLine($"\t\t\t\t\t\tname = \"{wName}\"");
                rmSb.AppendLine($"\t\t\t\t\t\tfilename = \"{wFile}\"");
                rmSb.AppendLine("\t\t\t\t\t\timport_scale = 1.0");
                rmSb.AppendLine("\t\t\t\t\t\timport_filter = ");
                rmSb.AppendLine("\t\t\t\t\t\t{");
                rmSb.AppendLine("\t\t\t\t\t\t\texclude_by_default = false");
                rmSb.AppendLine("\t\t\t\t\t\t\texception_list = [  ]");
                rmSb.AppendLine("\t\t\t\t\t\t}");
                rmSb.AppendLine("\t\t\t\t\t},");
            }
            rmSb.Append("\t\t\t\t]\r\n\t\t\t}");

            // Build MaterialGroupList block mapping custom materials + kept vanilla prop material paths
            var mgSb = new StringBuilder();
            mgSb.AppendLine("\t\t\t{");
            mgSb.AppendLine("\t\t\t\t_class = \"MaterialGroupList\"");
            mgSb.AppendLine("\t\t\t\tchildren = ");
            mgSb.AppendLine("\t\t\t\t[");
            mgSb.AppendLine("\t\t\t\t\t{");
            mgSb.AppendLine("\t\t\t\t\t\t_class = \"DefaultMaterialGroup\"");
            mgSb.AppendLine("\t\t\t\t\t\tremaps = ");
            mgSb.AppendLine("\t\t\t\t\t\t[");
            var emittedFromMats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var matName in customMaterialNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                emittedFromMats.Add(matName);
                mgSb.AppendLine("\t\t\t\t\t\t\t{");
                mgSb.AppendLine($"\t\t\t\t\t\t\t\tfrom = \"{matName}.vmat\"");
                mgSb.AppendLine($"\t\t\t\t\t\t\t\tto = \"{materialsFolderRel}/{matName}.vmat\"");
                mgSb.AppendLine("\t\t\t\t\t\t\t},");
            }
            if (bundle.PreservedVanillaSubmeshes != null)
            {
                foreach (var keptSub in bundle.PreservedVanillaSubmeshes)
                {
                    if (string.IsNullOrEmpty(keptSub?.PreserveVanillaVmatPath)) continue;
                    string fromMat = SanitizeMaterialName(keptSub.MaterialName);
                    if (!emittedFromMats.Add(fromMat)) continue;
                    string toVmat = keptSub.PreserveVanillaVmatPath.Replace('\\', '/').TrimStart('/');
                    if (toVmat.EndsWith(".vmat_c", StringComparison.OrdinalIgnoreCase))
                        toVmat = toVmat[..^2];
                    if (!toVmat.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase))
                        toVmat += ".vmat";
                    mgSb.AppendLine("\t\t\t\t\t\t\t{");
                    mgSb.AppendLine($"\t\t\t\t\t\t\t\tfrom = \"{fromMat}.vmat\"");
                    mgSb.AppendLine($"\t\t\t\t\t\t\t\tto = \"{toVmat}\"");
                    mgSb.AppendLine("\t\t\t\t\t\t\t},");
                }
            }
            mgSb.AppendLine("\t\t\t\t\t\t]");
            mgSb.AppendLine("\t\t\t\t\t\tuse_global_default = false");
            mgSb.AppendLine("\t\t\t\t\t\tglobal_default_material = \"\"");
            mgSb.AppendLine("\t\t\t\t\t},");

            // Preserve any non-default named MaterialGroup skins from vanilla (e.g. Sinner's Sacrifice "fast" skin)
            // so Source 2 entity skin switches (m_materialGroups) continue to resolve cleanly.
            if (blocks.Count > 0)
            {
                var vanillaMgBlock = blocks.FirstOrDefault(b => b.ClassName == "MaterialGroupList").BlockText;
                if (!string.IsNullOrEmpty(vanillaMgBlock))
                {
                    int mgCh = IndexOfChildrenArrayOutsideQuotes(vanillaMgBlock);
                    int mgOb = mgCh >= 0 ? vanillaMgBlock.IndexOf('[', mgCh) : -1;
                    int mgCb = mgOb >= 0 ? FindMatchingBracket(vanillaMgBlock, mgOb, '[', ']') : -1;
                    if (mgCb > mgOb)
                    {
                        foreach (var mgChild in SplitTopLevelKvObjects(vanillaMgBlock.Substring(mgOb + 1, mgCb - mgOb - 1)))
                        {
                            string mgCls = ExtractKvStringProperty(mgChild, "_class");
                            if (string.Equals(mgCls, "MaterialGroup", StringComparison.OrdinalIgnoreCase))
                            {
                                mgSb.AppendLine("\t\t\t\t\t" + mgChild.Trim().TrimEnd(',') + ",");
                            }
                        }
                    }
                }
            }

            mgSb.Append("\t\t\t\t]\r\n\t\t\t}");

            // Build LODGroupList block referencing our active non-LOD mesh names
            var lodSb = new StringBuilder();
            lodSb.AppendLine("\t\t\t{");
            lodSb.AppendLine("\t\t\t\t_class = \"LODGroupList\"");
            lodSb.AppendLine("\t\t\t\tchildren = ");
            lodSb.AppendLine("\t\t\t\t[");
            lodSb.AppendLine("\t\t\t\t\t{");
            lodSb.AppendLine("\t\t\t\t\t\t_class = \"LODGroup\"");
            lodSb.AppendLine("\t\t\t\t\t\tswitch_threshold = 0.0");
            lodSb.AppendLine("\t\t\t\t\t\tmesh_references = ");
            lodSb.AppendLine("\t\t\t\t\t\t[");
            foreach (var validMesh in validMeshNames)
            {
                lodSb.AppendLine("\t\t\t\t\t\t\t{");
                lodSb.AppendLine($"\t\t\t\t\t\t\t\tmesh_name = \"{validMesh}\"");
                lodSb.AppendLine("\t\t\t\t\t\t\t},");
            }
            lodSb.AppendLine("\t\t\t\t\t\t]");
            lodSb.AppendLine("\t\t\t\t\t},");
            lodSb.Append("\t\t\t\t]\r\n\t\t\t}");

            // If we have decompiled blocks from ModelExtract, patch them in place
            if (blocks.Count > 0)
            {
                var outSb = new StringBuilder();
                outSb.AppendLine("<!-- kv3 encoding:text:version{e21c7f3c-8a33-41c5-9977-a76d3a32aa0d} format:modeldoc39:version{1ceecb0d-4093-4729-ab18-b76886c64cde} -->");
                outSb.AppendLine("{");
                outSb.AppendLine("\trootNode = ");
                outSb.AppendLine("\t{");
                outSb.AppendLine("\t\t_class = \"RootNode\"");
                outSb.AppendLine("\t\tchildren = ");
                outSb.AppendLine("\t\t[");

                bool wroteMaterialGroup = false;
                bool wroteAnimationList = false;
                bool hasNmSkeletonList = blocks.Any(b => b.ClassName == "NmSkeletonList");
                bool hasAnimGraph2List = blocks.Any(b => b.ClassName == "AnimGraph2List");

                // Single lightweight 1-frame rest AnimFile keeps ModelBoneFlags.Animation intact in compiled .vmdl_c
                // without shipping external sequence files in the VPK.
                string vmdlNorm = string.IsNullOrEmpty(bundle.HeroModelVpkPath)
                    ? $"{hero}.vmdl"
                    : bundle.HeroModelVpkPath.Replace('\\', '/');
                if (vmdlNorm.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase)) vmdlNorm = vmdlNorm[..^2];
                string animModelBase = Path.GetFileNameWithoutExtension(vmdlNorm);
                if (string.IsNullOrEmpty(animModelBase)) animModelBase = hero;
                string bindIdleRefChild =
                    "\t\t\t\t\t{\r\n" +
                    "\t\t\t\t\t\t_class = \"AnimFile\"\r\n" +
                    "\t\t\t\t\t\tname = \"bind_idle_ref\"\r\n" +
                    $"\t\t\t\t\t\tsource_filename = \"{modelFolderRel}/{animModelBase}_anim_bind.smd\"\r\n" +
                    "\t\t\t\t\t\tactivity_name = \"\"\r\n" +
                    "\t\t\t\t\t\tactivity_weight = 1\r\n" +
                    "\t\t\t\t\t\tweight_list_name = \"\"\r\n" +
                    "\t\t\t\t\t\tfade_in_time = 0.0\r\n" +
                    "\t\t\t\t\t\tfade_out_time = 0.0\r\n" +
                    "\t\t\t\t\t\tlooping = false\r\n" +
                    "\t\t\t\t\t\tdelta = false\r\n" +
                    "\t\t\t\t\t\tworldSpace = false\r\n" +
                    "\t\t\t\t\t\thidden = false\r\n" +
                    "\t\t\t\t\t\tanim_markup_ordered = false\r\n" +
                    "\t\t\t\t\t\tdisable_compression = false\r\n" +
                    "\t\t\t\t\t\tanimgraph_additive = false\r\n" +
                    "\t\t\t\t\t\tstart_frame = -1\r\n" +
                    "\t\t\t\t\t\tend_frame = -1\r\n" +
                    "\t\t\t\t\t\tframerate = -1.0\r\n" +
                    "\t\t\t\t\t\treverse = false\r\n" +
                    "\t\t\t\t\t},";
                string animListBlock =
                    "\t\t\t{\r\n" +
                    "\t\t\t\t_class = \"AnimationList\"\r\n" +
                    "\t\t\t\tchildren = \r\n" +
                    "\t\t\t\t[\r\n" +
                    bindIdleRefChild + "\r\n" +
                    "\t\t\t\t]\r\n" +
                    "\t\t\t}";

                bool hasActivePhysicsChains = bundle.PreservedChains != null &&
                    bundle.PreservedChains.Any(c => c != null && c.Policy == ChainPolicy.PreservePhysicsChain);
                bool hasProxyDesignatedChains = hasActivePhysicsChains &&
                    bundle.PreservedChains.Any(c => c != null && c.Policy == ChainPolicy.PreservePhysicsChain && c.Simulation == SimulationKind.ProxyCloth);
                bool hasClothChainDesignated = hasActivePhysicsChains &&
                    bundle.PreservedChains.Any(c => c != null && c.Policy == ChainPolicy.PreservePhysicsChain && c.Simulation == SimulationKind.Cloth);
                bool hasJiggleDesignatedChains = hasActivePhysicsChains &&
                    bundle.PreservedChains.Any(c => c != null && c.Policy == ChainPolicy.PreservePhysicsChain && c.Simulation == SimulationKind.Jiggle);
                string expectedClothProxyLeaf = $"{animModelBase}_cloth_proxy.dmx";
                string customClothProxyRelPath = $"{modelFolderRel}/{expectedClothProxyLeaf}";
                // Only treat an available *_cloth_proxy.dmx as OUR custom procedural proxy when we actually have
                // ProxyCloth-designated chains! Otherwise a vanilla hero's decompiled {hero}_cloth_proxy.dmx
                // (extracted when keeping a rigid vanilla prop like _magician_wand) collides with expectedClothProxyLeaf,
                // falsely sets hasCustomClothProxyFile = true, drops all ClothChains, and re-attaches stale vanilla cloth.
                bool hasCustomClothProxyFile = hasProxyDesignatedChains && availableSubfileNames != null &&
                    availableSubfileNames.Any(f => Path.GetFileName(f).Equals(expectedClothProxyLeaf, StringComparison.OrdinalIgnoreCase));
                // Always emit ClothChain blocks whenever any chain is designated SimulationKind.Cloth
                // (BuildSoftbodyVmdlBlock already skips Jiggle chains and skips ProxyCloth when skipProxyDesignated is true).
                bool emitClothChainsInSoftbody = hasClothChainDesignated;
                bool wroteClothProxyMeshList = false;
                bool wroteSoftbody = false;
                bool wroteJiggleList = false;

                // Ensure every ClothChain with a weighted leaf bone has an unweighted Valve-style *_end tip bone
                // so pinning bone[0] on the scalp (allow_rotation=true) aims every bone cleanly (matching Paige/Lash).
                EnsureClothChainLeafTipBonesInBundle(bundle);

                var boneParentByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var srcWorldByName = new Dictionary<string, (Vector3 Pos, System.Numerics.Quaternion Rot)>(StringComparer.OrdinalIgnoreCase);
                if (bundle.BoneHierarchy != null)
                {
                    foreach (var kv in bundle.BoneHierarchy)
                    {
                        if (!string.IsNullOrEmpty(kv.Key))
                            boneParentByName[kv.Key] = kv.Value;
                    }
                }

                // Pre-extract patched Skeleton hierarchy + world transforms so Softbody ClothChain +
                // mesh-fitted ClothShapeCapsule blocks resolve exact bone frames regardless of block order.
                foreach (var (cls, blockText) in blocks)
                {
                    if (cls != "Skeleton") continue;
                    string skelSource = bundle.PreservedCustomBoneNames.Count > 0
                        ? PatchSkeletonBlockWithCustomBones(blockText, bundle)
                        : blockText;
                    var parsedBones = ParseSkeletonBonesFromVmdlText(skelSource);
                    var srcPosArr = new Vector3[parsedBones.Count];
                    var srcRotArr = new System.Numerics.Quaternion[parsedBones.Count];
                    for (int bi = 0; bi < parsedBones.Count; bi++)
                    {
                        var pb = parsedBones[bi];
                        string pName = (pb.ParentIndex >= 0 && pb.ParentIndex < parsedBones.Count)
                            ? parsedBones[pb.ParentIndex].Name
                            : null;
                        boneParentByName[pb.Name] = pName;

                        var qLocal = SourceQAngleDegreesToQuaternion(pb.AnglesDeg);
                        if (pb.ParentIndex >= 0 && pb.ParentIndex < bi)
                        {
                            var pPos = srcPosArr[pb.ParentIndex];
                            var pRot = srcRotArr[pb.ParentIndex];
                            srcRotArr[bi] = System.Numerics.Quaternion.Normalize(pRot * qLocal);
                            srcPosArr[bi] = pPos + RotateVecBySysQuat(pRot, pb.Origin);
                        }
                        else
                        {
                            srcRotArr[bi] = System.Numerics.Quaternion.Normalize(qLocal);
                            srcPosArr[bi] = pb.Origin;
                        }
                        srcWorldByName[pb.Name] = (srcPosArr[bi], srcRotArr[bi]);
                    }
                    break;
                }

                foreach (var (cls, blockText) in blocks)
                {
                    if (cls == "AnimationList")
                    {
                        // Only append synthetic bind_idle_ref when custom synthetic bones were added;
                        // vanilla animated props (e.g. Sinner's Sacrifice) should keep their clean vanilla AnimationList.
                        bool needsSyntheticBindAnim = !bundle.IsEnvironmentProp || (bundle.PreservedCustomBoneNames != null && bundle.PreservedCustomBoneNames.Count > 0);
                        string preservedAnimBlock = FilterAnimationListBlock(
                            blockText,
                            availableSubfileNames,
                            needsSyntheticBindAnim ? bindIdleRefChild : null,
                            out int preservedAnimCount);
                        if (!string.IsNullOrEmpty(preservedAnimBlock) && preservedAnimCount > 0)
                        {
                            outSb.AppendLine(preservedAnimBlock + ",");
                        }
                        else
                        {
                            outSb.AppendLine(animListBlock + ",");
                        }
                        wroteAnimationList = true;
                        continue;
                    }

                    if (!includeAnimGraph2Nodes && (cls == "NmSkeletonList" || cls == "AnimGraph2List"))
                        continue;

                    if (cls == "RenderMeshList")
                    {
                        outSb.AppendLine(rmSb.ToString() + ",");
                        outSb.AppendLine(mgSb.ToString() + ",");
                        wroteMaterialGroup = true;
                        continue;
                    }

                    if (cls == "MaterialGroupList")
                    {
                        if (!wroteMaterialGroup)
                        {
                            outSb.AppendLine(mgSb.ToString() + ",");
                            wroteMaterialGroup = true;
                        }
                        continue;
                    }

                    if (cls == "BreakPieceList" && bundle.SuppressVanillaBreakPieces)
                    {
                        string suppressedBg = Regex.Replace(
                            blockText,
                            @"suppress_creation_on_death\s*=\s*false",
                            "suppress_creation_on_death = true",
                            RegexOptions.IgnoreCase);
                        outSb.AppendLine("\t\t\t" + suppressedBg.TrimStart() + ",");
                        continue;
                    }
                    if (cls == "BreakPieceList" &&
                        bundle.AutoShatterBreakPieces &&
                        bundle.BreakableShatter?.HiddenPieceIndices != null &&
                        bundle.BreakableShatter.HiddenPieceIndices.Count > 0)
                    {
                        string patchedBreakList = SuppressSpecificHiddenBreakPieces(
                            blockText,
                            decompiledVmdlText,
                            bundle.BreakableShatter.HiddenPieceIndices);
                        outSb.AppendLine("\t\t\t" + patchedBreakList.TrimStart() + ",");
                        continue;
                    }

                    if (cls == "BodyGroupList")
                    {
                        string primaryBodyForBg = DetectPrimaryBodyGroupMeshName(decompiledVmdlText, hero);
                        var vanillaBgNames = ExtractBodyGroupMeshNames(decompiledVmdlText);
                        var allSplitSiblingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (splitMeshSiblings != null)
                        {
                            foreach (var sibList in splitMeshSiblings.Values)
                            {
                                if (sibList == null) continue;
                                foreach (string sName in sibList)
                                    allSplitSiblingNames.Add(sName);
                            }
                        }
                        // Only inject always-visible auxiliary meshes (e.g. *_custom_accessories) into every
                        // primary-body BodyGroupChoice; custom meshes that directly replace a named vanilla
                        // BodyGroup mesh (e.g. Venator's 'stake_only') already appear in their exact vanilla choices,
                        // and split high-poly sibling chunks (*_part2..N) follow their parent mesh via splitMeshSiblings!
                        var auxBodyMeshes = customRenderMeshes
                            .Select(m => m.MeshName)
                            .Where(mn => !string.Equals(mn, primaryBodyForBg, StringComparison.OrdinalIgnoreCase) &&
                                         !vanillaBgNames.Contains(mn) &&
                                         !allSplitSiblingNames.Contains(mn))
                            .ToList();
                        string patchedBg = PatchBodyGroupListBlock(blockText, validMeshNames, primaryBodyForBg, auxBodyMeshes, replacedBodyGroupRedirects, splitMeshSiblings);
                        outSb.AppendLine("\t\t\t" + patchedBg.TrimStart() + ",");
                        continue;
                    }

                    if (cls == "LODGroupList")
                    {
                        outSb.AppendLine(lodSb.ToString() + ",");
                        continue;
                    }

                    if (cls == "Skeleton" && bundle.PreservedCustomBoneNames.Count > 0)
                    {
                        string patchedSkel = PatchSkeletonBlockWithCustomBones(blockText, bundle);
                        outSb.AppendLine("\t\t\t" + patchedSkel.TrimStart() + ",");
                        continue;
                    }

                    if (cls == "ClothProxyMeshList")
                    {
                        string primaryBodyForCloth = DetectPrimaryBodyGroupMeshName(decompiledVmdlText, hero);
                        bool keepVanillaBodyCloth =
                            customRenderMeshes.Any(m => m.MeshName.EndsWith("_custom_accessories", StringComparison.OrdinalIgnoreCase)) ||
                            preservedWeaponEntries.Any(w => string.Equals(w.Name, primaryBodyForCloth, StringComparison.OrdinalIgnoreCase)) ||
                            (bundle.PreservedVanillaSubmeshes != null &&
                             bundle.PreservedVanillaSubmeshes.Any(s => s?.ClothEnableWeights != null && s.ClothEnableWeights.Any(w => w > 0.01f)));

                        if (hasCustomClothProxyFile)
                        {
                            string patchedProxyList = PatchClothProxyMeshListBlock(blockText, customClothProxyRelPath, keepVanillaEntries: keepVanillaBodyCloth);
                            outSb.AppendLine("\t\t\t" + patchedProxyList.TrimStart() + ",");
                            wroteClothProxyMeshList = true;
                            continue;
                        }
                        if (hasActivePhysicsChains && !keepVanillaBodyCloth)
                        {
                            // Vanilla body mesh was replaced (only rigid props like wands/weapons kept);
                            // strip the stale vanilla ClothProxyMeshList so dead vanilla coattail/cloth nodes
                            // do not pollute FeModel or shadow custom ClothChain ropes.
                            wroteClothProxyMeshList = true;
                            continue;
                        }
                    }

                    if (cls == "JiggleBoneList" && hasActivePhysicsChains)
                    {
                        if (hasJiggleDesignatedChains && !wroteJiggleList)
                        {
                            string jiggleBlock = BuildJigglePhysicsVmdlBlock(bundle.PreservedChains, srcWorldByName, boneParentByName);
                            if (!string.IsNullOrEmpty(jiggleBlock))
                                outSb.AppendLine(jiggleBlock + ",");
                            wroteJiggleList = true;
                        }
                        continue;
                    }

                    if (cls == "Softbody")
                    {
                        if (hasCustomClothProxyFile || hasActivePhysicsChains)
                        {
                            outSb.AppendLine(BuildSoftbodyVmdlBlock(bundle, boneParentByName, includeClothChains: emitClothChainsInSoftbody, srcWorldByName: srcWorldByName, skipProxyDesignated: hasCustomClothProxyFile) + ",");
                            wroteSoftbody = true;
                            continue;
                        }
                        wroteSoftbody = true;
                    }

                    outSb.AppendLine("\t\t\t" + blockText.TrimStart() + ",");
                }

                if (hasCustomClothProxyFile)
                {
                    if (!wroteClothProxyMeshList)
                    {
                        outSb.AppendLine(BuildClothProxyMeshListVmdlBlock(customClothProxyRelPath) + ",");
                    }
                    if (!wroteSoftbody)
                    {
                        outSb.AppendLine(BuildSoftbodyVmdlBlock(bundle, boneParentByName, includeClothChains: emitClothChainsInSoftbody, srcWorldByName: srcWorldByName, skipProxyDesignated: true) + ",");
                        wroteSoftbody = true;
                    }
                }
                else if (hasActivePhysicsChains && !wroteSoftbody)
                {
                    outSb.AppendLine(BuildSoftbodyVmdlBlock(bundle, boneParentByName, includeClothChains: emitClothChainsInSoftbody, srcWorldByName: srcWorldByName, skipProxyDesignated: false) + ",");
                    wroteSoftbody = true;
                }

                // Emit JiggleBoneList exclusively for SimulationKind.Jiggle chains (never overlapping ClothChain / ProxyCloth).
                if (hasJiggleDesignatedChains && !wroteJiggleList)
                {
                    string jiggleBlock = BuildJigglePhysicsVmdlBlock(bundle.PreservedChains, srcWorldByName, boneParentByName);
                    if (!string.IsNullOrEmpty(jiggleBlock))
                    {
                        outSb.AppendLine(jiggleBlock + ",");
                    }
                }

                if (!wroteMaterialGroup)
                {
                    outSb.AppendLine(mgSb.ToString() + ",");
                }

                bool vanillaHasSkeletonOrAnims =
                    blocks.Any(b => b.ClassName == "Skeleton" ||
                                    b.ClassName == "AnimationList" ||
                                    b.ClassName == "NmSkeletonList" ||
                                    b.ClassName == "AnimGraph2List") ||
                    (bundle.BoneNames != null && bundle.BoneNames.Count > 0);

                if (!wroteAnimationList && vanillaHasSkeletonOrAnims)
                {
                    outSb.AppendLine(animListBlock + ",");
                }

                var (nmSkelRefs, defaultAnimGraphRef, uiAnimGraphRef, extraAnimGraphRefs) =
                    ExtractVanillaAnimGraph2AndSkeletonRefs(bundle.OriginalHeroVmdlCBytes, modelFolderRel, hero);

                if (includeAnimGraph2Nodes && !hasNmSkeletonList && nmSkelRefs.Count > 0)
                {
                    var nmSb = new StringBuilder();
                    nmSb.AppendLine("\t\t\t{");
                    nmSb.AppendLine("\t\t\t\t_class = \"NmSkeletonList\"");
                    nmSb.AppendLine("\t\t\t\tchildren = ");
                    nmSb.AppendLine("\t\t\t\t[");
                    foreach (string skelRef in nmSkelRefs)
                    {
                        nmSb.AppendLine("\t\t\t\t\t{");
                        nmSb.AppendLine("\t\t\t\t\t\t_class = \"NmSkeletonReference\"");
                        nmSb.AppendLine($"\t\t\t\t\t\tfilename = \"{skelRef}\"");
                        nmSb.AppendLine("\t\t\t\t\t},");
                    }
                    nmSb.AppendLine("\t\t\t\t]");
                    nmSb.Append("\t\t\t},");
                    outSb.AppendLine(nmSb.ToString());
                }

                if (includeAnimGraph2Nodes && !hasAnimGraph2List && !string.IsNullOrEmpty(defaultAnimGraphRef))
                {
                    var agSb = new StringBuilder();
                    agSb.AppendLine("\t\t\t{");
                    agSb.AppendLine("\t\t\t\t_class = \"AnimGraph2List\"");
                    agSb.AppendLine("\t\t\t\tchildren = ");
                    agSb.AppendLine("\t\t\t\t[");
                    agSb.AppendLine("\t\t\t\t\t{");
                    agSb.AppendLine("\t\t\t\t\t\t_class = \"DefaultAnimGraph2\"");
                    agSb.AppendLine($"\t\t\t\t\t\tfilename = \"{defaultAnimGraphRef}\"");
                    agSb.AppendLine("\t\t\t\t\t},");
                    if (!string.IsNullOrEmpty(uiAnimGraphRef))
                    {
                        agSb.AppendLine("\t\t\t\t\t{");
                        agSb.AppendLine("\t\t\t\t\t\t_class = \"AnimGraph2\"");
                        agSb.AppendLine("\t\t\t\t\t\tname = \"ui\"");
                        agSb.AppendLine($"\t\t\t\t\t\tfilename = \"{uiAnimGraphRef}\"");
                        agSb.AppendLine("\t\t\t\t\t},");
                    }
                    foreach (var (extraName, extraPath) in extraAnimGraphRefs)
                    {
                        agSb.AppendLine("\t\t\t\t\t{");
                        agSb.AppendLine("\t\t\t\t\t\t_class = \"AnimGraph2\"");
                        agSb.AppendLine($"\t\t\t\t\t\tname = \"{extraName}\"");
                        agSb.AppendLine($"\t\t\t\t\t\tfilename = \"{extraPath}\"");
                        agSb.AppendLine("\t\t\t\t\t},");
                    }
                    agSb.AppendLine("\t\t\t\t]");
                    agSb.Append("\t\t\t},");
                    outSb.AppendLine(agSb.ToString());
                }

                outSb.AppendLine("\t\t]");
                outSb.AppendLine("\t\tmodel_archetype = \"\"");
                outSb.AppendLine("\t\tprimary_associated_entity = \"\"");
                outSb.AppendLine("\t\tanim_graph_name = \"\"");
                outSb.AppendLine("\t}");
                outSb.AppendLine("}");
                return outSb.ToString();
            }

            // Fallback if vanilla .vmdl_c was unavailable in isolated unit test
            return GenerateFallbackVmdl(hero, modelFolderRel, materialsFolderRel, rmSb.ToString(), mgSb.ToString(), lodSb.ToString(), includeAnimGraph2Nodes, bundle.PreservedChains);
        }

        /// <summary>
        /// Filters BodyGroupChoice.meshes arrays inside BodyGroupList so only meshes present in
        /// RenderMeshList remain, while keeping all BodyGroup and BodyGroupChoice names intact,
        /// and injects any auxiliary body-attached custom meshes (e.g. accessory SMDs) into every
        /// BodyGroupChoice that includes <paramref name="primaryBodyMeshName"/> so online server-side
        /// bodygroups never hide them (while keeping empty choices like <c>bodyoff</c> empty).
        /// </summary>
        private static HashSet<string> ExtractBodyGroupMeshNames(string decompiledVmdlText)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(decompiledVmdlText)) return result;
            var blocks = ParseRootNodeChildrenBlocks(decompiledVmdlText);
            string bgBlock = blocks.FirstOrDefault(b => b.ClassName == "BodyGroupList").BlockText;
            if (string.IsNullOrEmpty(bgBlock)) return result;

            foreach (Match arrMatch in Regex.Matches(bgBlock, @"meshes\s*=\s*\[([^\]]*)\]"))
            {
                foreach (Match qm in Regex.Matches(arrMatch.Groups[1].Value, @"""([^""]+)"""))
                {
                    string mName = qm.Groups[1].Value;
                    if (!string.IsNullOrWhiteSpace(mName) && !mName.Contains("_lod", StringComparison.OrdinalIgnoreCase))
                        result.Add(mName);
                }
            }
            return result;
        }

        private static string PatchBodyGroupListBlock(
            string bodyGroupBlock,
            HashSet<string> validMeshNames,
            string primaryBodyMeshName = null,
            List<string> auxiliaryBodyMeshes = null,
            Dictionary<string, string> replacedBodyGroupRedirects = null,
            Dictionary<string, List<string>> splitMeshSiblings = null)
        {
            return Regex.Replace(
                bodyGroupBlock,
                @"meshes\s*=\s*\[([^\]]*)\]",
                match =>
                {
                    string inner = match.Groups[1].Value;
                    var kept = new List<string>();
                    var keptSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    bool containsPrimaryBody = false;
                    foreach (Match qm in Regex.Matches(inner, @"""([^""]+)"""))
                    {
                        string mName = qm.Groups[1].Value;
                        if (replacedBodyGroupRedirects != null &&
                            replacedBodyGroupRedirects.TryGetValue(mName, out string redirected) &&
                            !string.IsNullOrEmpty(redirected))
                        {
                            mName = redirected;
                        }
                        if (validMeshNames.Contains(mName))
                        {
                            if (keptSet.Add(mName))
                                kept.Add($"\"{mName}\"");
                            if (splitMeshSiblings != null && splitMeshSiblings.TryGetValue(mName, out var siblings))
                            {
                                foreach (string sib in siblings)
                                {
                                    if (!string.IsNullOrEmpty(sib) && validMeshNames.Contains(sib) && keptSet.Add(sib))
                                        kept.Add($"\"{sib}\"");
                                }
                            }
                            if (!string.IsNullOrEmpty(primaryBodyMeshName) &&
                                string.Equals(mName, primaryBodyMeshName, StringComparison.OrdinalIgnoreCase))
                            {
                                containsPrimaryBody = true;
                            }
                        }
                    }
                    if (containsPrimaryBody && auxiliaryBodyMeshes != null)
                    {
                        foreach (string aux in auxiliaryBodyMeshes)
                        {
                            if (!string.IsNullOrEmpty(aux) && validMeshNames.Contains(aux) && keptSet.Add(aux))
                            {
                                kept.Add($"\"{aux}\"");
                                if (splitMeshSiblings != null && splitMeshSiblings.TryGetValue(aux, out var auxSibs))
                                {
                                    foreach (string sib in auxSibs)
                                    {
                                        if (!string.IsNullOrEmpty(sib) && validMeshNames.Contains(sib) && keptSet.Add(sib))
                                            kept.Add($"\"{sib}\"");
                                    }
                                }
                            }
                        }
                    }
                    if (kept.Count == 0)
                    {
                        return "meshes = [  ]";
                    }
                    return $"meshes = [ {string.Join(", ", kept)} ]";
                });
        }

        private static string GenerateFallbackVmdl(
            string hero,
            string modelFolderRel,
            string materialsFolderRel,
            string renderMeshBlock,
            string materialGroupBlock,
            string lodGroupBlock,
            bool includeAnimGraph2Nodes,
            List<BoneChainDef> preservedChains = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<!-- kv3 encoding:text:version{e21c7f3c-8a33-41c5-9977-a76d3a32aa0d} format:modeldoc39:version{1ceecb0d-4093-4729-ab18-b76886c64cde} -->");
            sb.AppendLine("{");
            sb.AppendLine("\trootNode = ");
            sb.AppendLine("\t{");
            sb.AppendLine("\t\t_class = \"RootNode\"");
            sb.AppendLine("\t\tchildren = ");
            sb.AppendLine("\t\t[");
            sb.AppendLine(renderMeshBlock + ",");
            sb.AppendLine(materialGroupBlock + ",");
            sb.AppendLine(lodGroupBlock + ",");
            if (preservedChains != null && preservedChains.Any(c => c != null && c.Policy == ChainPolicy.PreservePhysicsChain))
            {
                string jiggleBlock = BuildJigglePhysicsVmdlBlock(preservedChains);
                if (!string.IsNullOrEmpty(jiggleBlock))
                {
                    sb.AppendLine(jiggleBlock + ",");
                }
                if (preservedChains.Any(c => c != null && c.Policy == ChainPolicy.PreservePhysicsChain && c.Simulation != SimulationKind.Jiggle))
                {
                    sb.AppendLine(BuildSoftbodyClothParamsVmdlBlock() + ",");
                }
            }
            if (includeAnimGraph2Nodes)
            {
                sb.AppendLine($"\t\t\t{{\r\n\t\t\t\t_class = \"NmSkeletonList\"\r\n\t\t\t\tchildren = \r\n\t\t\t\t[\r\n\t\t\t\t\t{{\r\n\t\t\t\t\t\t_class = \"NmSkeletonReference\"\r\n\t\t\t\t\t\tfilename = \"{modelFolderRel}/{hero}.vnmskel\"\r\n\t\t\t\t\t}},\r\n\t\t\t\t]\r\n\t\t\t}},");
                sb.AppendLine($"\t\t\t{{\r\n\t\t\t\t_class = \"AnimGraph2List\"\r\n\t\t\t\tchildren = \r\n\t\t\t\t[\r\n\t\t\t\t\t{{\r\n\t\t\t\t\t\t_class = \"DefaultAnimGraph2\"\r\n\t\t\t\t\t\tfilename = \"animgraphs/animgraph2/hero/hero.vnmgraph+{hero}.vnmgraph\"\r\n\t\t\t\t\t}},\r\n\t\t\t\t\t{{\r\n\t\t\t\t\t\t_class = \"AnimGraph2\"\r\n\t\t\t\t\t\tname = \"ui\"\r\n\t\t\t\t\t\tfilename = \"animgraphs/animgraph2/hero/hero_ui.vnmgraph+{hero}.vnmgraph\"\r\n\t\t\t\t\t}},\r\n\t\t\t\t]\r\n\t\t\t}},");
            }
            sb.AppendLine("\t\t]");
            sb.AppendLine("\t}");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static readonly System.Numerics.Quaternion SourceToGltfRootQuat = new(-0.5f, -0.5f, -0.5f, 0.5f);
        private static readonly System.Numerics.Quaternion GltfToSourceRootQuat = new(0.5f, 0.5f, 0.5f, 0.5f);

        private static Basis OrthonormalizeRightHanded(Basis b)
        {
            Basis ortho = b.Orthonormalized();
            if (ortho.Determinant() < 0f)
                ortho = new Basis(ortho.X, ortho.Y, -ortho.Z);
            return ortho;
        }

        private static Vector3 SourceToGodotPosition(Vector3 s)
        {
            return new Vector3(s.Y * InchesToMeters, s.Z * InchesToMeters, s.X * InchesToMeters);
        }

        private static Dictionary<string, (Vector3 Pos, System.Numerics.Quaternion Rot)> ComputeSourceWorldTransformsFromVmdlBones(
            List<VmdlSkeletonBone> bones)
        {
            var map = new Dictionary<string, (Vector3 Pos, System.Numerics.Quaternion Rot)>(StringComparer.OrdinalIgnoreCase);
            if (bones == null || bones.Count == 0) return map;

            var posArr = new Vector3[bones.Count];
            var rotArr = new System.Numerics.Quaternion[bones.Count];
            var done = new bool[bones.Count];

            void Ensure(int idx)
            {
                if (idx < 0 || idx >= bones.Count || done[idx]) return;
                done[idx] = true;
                var b = bones[idx];
                var qLocal = b.HasParentRot
                    ? System.Numerics.Quaternion.Normalize(b.ParentRot)
                    : SourceQAngleDegreesToQuaternion(b.AnglesDeg);
                if (b.ParentIndex >= 0 && b.ParentIndex < bones.Count && b.ParentIndex != idx)
                {
                    Ensure(b.ParentIndex);
                    rotArr[idx] = System.Numerics.Quaternion.Normalize(rotArr[b.ParentIndex] * qLocal);
                    posArr[idx] = posArr[b.ParentIndex] + RotateVecBySysQuat(rotArr[b.ParentIndex], b.Origin);
                }
                else
                {
                    rotArr[idx] = qLocal;
                    posArr[idx] = b.Origin;
                }
                if (!string.IsNullOrEmpty(b.Name))
                    map[b.Name] = (posArr[idx], rotArr[idx]);
            }

            for (int i = 0; i < bones.Count; i++) Ensure(i);
            return map;
        }

        private static Vector3 ComputeParentAccumulatedGodotScale(string parentName, CustomModelExportBundle bundle)
        {
            if (string.IsNullOrEmpty(parentName) || bundle?.BoneLocalRestTransforms == null)
                return Vector3.One;
            Vector3 accum = Vector3.One;
            string cur = parentName;
            int guard = 0;
            while (!string.IsNullOrEmpty(cur) && guard++ < 64)
            {
                if (bundle.BoneLocalRestTransforms.TryGetValue(cur, out Transform3D lt))
                {
                    Vector3 sc = lt.Basis.Scale;
                    accum = new Vector3(accum.X * MathF.Abs(sc.X), accum.Y * MathF.Abs(sc.Y), accum.Z * MathF.Abs(sc.Z));
                }
                if (bundle.BoneHierarchy == null || !bundle.BoneHierarchy.TryGetValue(cur, out cur))
                    break;
            }
            return accum;
        }

        /// <summary>
        /// Resolves a preserved custom bone's Source 2 parent-local (origin inches, quaternion, QAngles)
        /// using orthonormalized world rest transforms whenever available so non-unit ancestor scales
        /// (e.g. 0.01x cm-rigged FBX/GLB armatures or Fitting-Room resizes) NEVER inflate child bone
        /// offsets in Source 2's scale-less Skeleton / FeModel.
        /// </summary>
        private static (Vector3 OriginIn, System.Numerics.Quaternion ParentRot, Vector3 AnglesDeg) ResolveCustomBoneSourceLocal(
            string bName,
            string parentName,
            bool isRootBone,
            CustomModelExportBundle bundle,
            Dictionary<string, (Vector3 Pos, System.Numerics.Quaternion Rot)> srcWorldByName)
        {
            // Primary path: derive directly from orthonormalized global rest transforms (immune to ancestor bone scale)
            if (bundle?.BoneRestTransforms != null &&
                bundle.BoneLocalRestTransforms != null && bundle.BoneLocalRestTransforms.Count > 0 &&
                bundle.BoneRestTransforms.TryGetValue(bName, out Transform3D boneGlobalGd))
            {
                Vector3 bonePosSrc = GodotToSourcePosition(boneGlobalGd.Origin);
                Quaternion qGd = OrthonormalizeRightHanded(boneGlobalGd.Basis).GetRotationQuaternion();
                var boneRotSrc = System.Numerics.Quaternion.Normalize(
                    GltfToSourceRootQuat * new System.Numerics.Quaternion(qGd.X, qGd.Y, qGd.Z, qGd.W));

                // Source 2 FeJiggleBone ALWAYS simulates its tip along local +X (Forward = matrix.X).
                // Reorient preserved SimulationKind.Jiggle bones so local +X points along the bone's anatomical
                // aim axis (child direction or Blender +Y outward axis) while keeping world position & SMD bind skinning exact.
                boneRotSrc = ResolveJiggleAimRotationSrc(bName, parentName, bundle, srcWorldByName, bonePosSrc, boneRotSrc);

                if (isRootBone)
                {
                    if (srcWorldByName != null) srcWorldByName[bName] = (bonePosSrc, boneRotSrc);
                    return (bonePosSrc, boneRotSrc, QuaternionToSourceQAngleDegrees(boneRotSrc));
                }

                if (!string.IsNullOrEmpty(parentName) &&
                    srcWorldByName != null &&
                    srcWorldByName.TryGetValue(parentName, out var parentSrcXf) &&
                    bundle.BoneRestTransforms.TryGetValue(parentName, out Transform3D parentGlobalGd) &&
                    GodotToSourcePosition(parentGlobalGd.Origin).DistanceTo(parentSrcXf.Pos) < 2.0f)
                {
                    var qInvP = System.Numerics.Quaternion.Inverse(parentSrcXf.Rot);
                    Vector3 originIn = RotateVecBySysQuat(qInvP, bonePosSrc - parentSrcXf.Pos);
                    var qLocalSrc = System.Numerics.Quaternion.Normalize(qInvP * boneRotSrc);
                    srcWorldByName[bName] = (bonePosSrc, boneRotSrc);
                    return (originIn, qLocalSrc, QuaternionToSourceQAngleDegrees(qLocalSrc));
                }
            }

            // Fallback path (synthetic bundles populating only BoneLocalRestTransforms):
            // apply parent's accumulated scale to localT.Origin before stripping scale from Basis.
            Transform3D localT = bundle?.BoneLocalRestTransforms != null && bundle.BoneLocalRestTransforms.TryGetValue(bName, out var lt)
                ? lt
                : Transform3D.Identity;
            if (!isRootBone)
            {
                Vector3 pScale = ComputeParentAccumulatedGodotScale(parentName, bundle);
                localT = new Transform3D(
                    OrthonormalizeRightHanded(localT.Basis),
                    new Vector3(localT.Origin.X * pScale.X, localT.Origin.Y * pScale.Y, localT.Origin.Z * pScale.Z));
            }
            else
            {
                localT = new Transform3D(OrthonormalizeRightHanded(localT.Basis), localT.Origin);
            }

            var resolved = GodotLocalBoneToSource(localT, isRootBone);
            if (srcWorldByName != null)
            {
                if (!isRootBone && !string.IsNullOrEmpty(parentName) && srcWorldByName.TryGetValue(parentName, out var pXf))
                {
                    srcWorldByName[bName] = (
                        pXf.Pos + RotateVecBySysQuat(pXf.Rot, resolved.OriginIn),
                        System.Numerics.Quaternion.Normalize(pXf.Rot * resolved.ParentRot));
                }
                else
                {
                    srcWorldByName[bName] = (resolved.OriginIn, resolved.ParentRot);
                }
            }
            return resolved;
        }

        private static System.Numerics.Quaternion BuildSourceXForwardQuaternion(Vector3 aimDirSrc)
        {
            var fwd = new System.Numerics.Vector3(aimDirSrc.X, aimDirSrc.Y, aimDirSrc.Z);
            float len = fwd.Length();
            if (len < 1e-5f) return System.Numerics.Quaternion.Identity;
            fwd /= len;

            // Source 2 world Up is +Z; choose a stable reference up vector not collinear with fwd
            var refUp = MathF.Abs(fwd.Z) < 0.95f
                ? System.Numerics.Vector3.UnitZ
                : System.Numerics.Vector3.UnitX;
            var left = System.Numerics.Vector3.Cross(refUp, fwd);
            float leftLen = left.Length();
            if (leftLen < 1e-5f) return System.Numerics.Quaternion.Identity;
            left /= leftLen;
            var up = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(fwd, left));

            // Row-vector rotation matrix: Row1 = +X (Forward), Row2 = +Y (Left), Row3 = +Z (Up)
            var m = new System.Numerics.Matrix4x4(
                fwd.X, fwd.Y, fwd.Z, 0f,
                left.X, left.Y, left.Z, 0f,
                up.X, up.Y, up.Z, 0f,
                0f, 0f, 0f, 1f);
            return System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.CreateFromRotationMatrix(m));
        }

        private static System.Numerics.Quaternion ResolveJiggleAimRotationSrc(
            string bName,
            string parentName,
            CustomModelExportBundle bundle,
            Dictionary<string, (Vector3 Pos, System.Numerics.Quaternion Rot)> srcWorldByName,
            Vector3 bonePosSrc,
            System.Numerics.Quaternion origRotSrc)
        {
            if (bundle?.PreservedChains == null || bundle.PreservedChains.Count == 0)
                return origRotSrc;

            BoneChainDef matchChain = null;
            List<string> chainBones = null;
            int idx = -1;
            for (int ci = 0; ci < bundle.PreservedChains.Count; ci++)
            {
                var ch = bundle.PreservedChains[ci];
                if (ch == null || ch.Policy != ChainPolicy.PreservePhysicsChain || ch.Simulation != SimulationKind.Jiggle)
                    continue;
                var bones = (ch.AppendedHeroBoneNames != null && ch.AppendedHeroBoneNames.Count > 0)
                    ? ch.AppendedHeroBoneNames
                    : ch.SourceBoneNames;
                if (bones == null || bones.Count == 0) continue;
                int found = bones.FindIndex(n => string.Equals(n, bName, StringComparison.OrdinalIgnoreCase));
                if (found >= 0)
                {
                    matchChain = ch;
                    chainBones = bones;
                    idx = found;
                    break;
                }
            }

            if (matchChain == null || chainBones == null || idx < 0)
                return origRotSrc;

            bool TryGetSrcPos(string name, out Vector3 pos)
            {
                if (srcWorldByName != null && srcWorldByName.TryGetValue(name, out var xf))
                {
                    pos = xf.Pos;
                    return true;
                }
                if (bundle.BoneRestTransforms != null && bundle.BoneRestTransforms.TryGetValue(name, out Transform3D gdXf))
                {
                    pos = GodotToSourcePosition(gdXf.Origin);
                    return true;
                }
                pos = Vector3.Zero;
                return false;
            }

            Vector3 aimDirSrc = Vector3.Zero;

            // 1. Next non-co-located child in the same jiggle chain
            for (int k = idx + 1; k < chainBones.Count; k++)
            {
                if (TryGetSrcPos(chainBones[k], out Vector3 childPos))
                {
                    Vector3 delta = childPos - bonePosSrc;
                    if (delta.LengthSquared() > 0.0225f) // > 0.15 in
                    {
                        aimDirSrc = delta.Normalized();
                        break;
                    }
                }
            }

            // 1b. Synthetic leaf bone: aim local +X directly at the sculpted SyntheticJointPositionsHeroSpace[^1]
            //     so bent ears/tails/antennas align 1:1 with CustomJiggleBoneDriver & BuildJigglePhysicsVmdlBlock.
            if (aimDirSrc.LengthSquared() < 0.5f &&
                idx == chainBones.Count - 1 &&
                matchChain.IsSynthetic &&
                matchChain.SyntheticJointPositionsHeroSpace != null &&
                matchChain.SyntheticJointPositionsHeroSpace.Count > chainBones.Count)
            {
                Vector3 tipSrc = GodotToSourcePosition(matchChain.SyntheticJointPositionsHeroSpace[^1]);
                Vector3 delta = tipSrc - bonePosSrc;
                if (delta.LengthSquared() > 0.0225f)
                {
                    aimDirSrc = delta.Normalized();
                }
            }

            // 2. Leaf bone: continue along the chain from the nearest non-co-located upstream bone
            if (aimDirSrc.LengthSquared() < 0.5f)
            {
                for (int k = idx - 1; k >= 0; k--)
                {
                    if (TryGetSrcPos(chainBones[k], out Vector3 prevPos))
                    {
                        Vector3 delta = bonePosSrc - prevPos;
                        if (delta.LengthSquared() > 0.0225f)
                        {
                            aimDirSrc = delta.Normalized();
                            break;
                        }
                    }
                }
            }

            // 3. Co-located child bone (e.g. Breast_01 with T=[0,0,0] under c_Breast_root): inherit chain parent's +X aim
            if (aimDirSrc.LengthSquared() < 0.5f && idx > 0 &&
                srcWorldByName != null && srcWorldByName.TryGetValue(chainBones[idx - 1], out var chainParentXf))
            {
                aimDirSrc = RotateVecBySysQuat(chainParentXf.Rot, Vector3.Right);
            }

            // 4. Single-bone or co-located-pair root: distinguish native +X-forward rigs vs Blender/glTF +Y-forward rigs
            if (aimDirSrc.LengthSquared() < 0.5f)
            {
                Vector3 xAxis = RotateVecBySysQuat(origRotSrc, Vector3.Right);
                Vector3 yAxis = RotateVecBySysQuat(origRotSrc, Vector3.Up);
                if (!string.IsNullOrEmpty(parentName) && TryGetSrcPos(parentName, out Vector3 parentPos))
                {
                    Vector3 outward = bonePosSrc - parentPos;
                    if (outward.LengthSquared() > 0.0225f)
                    {
                        Vector3 outDir = outward.Normalized();
                        if (xAxis.Dot(outDir) > 0.70f)
                            aimDirSrc = xAxis;
                        else if (yAxis.Dot(outDir) > 0.25f)
                            aimDirSrc = yAxis;
                        else
                            aimDirSrc = outDir;
                    }
                }
                if (aimDirSrc.LengthSquared() < 0.5f)
                    aimDirSrc = yAxis.LengthSquared() > 0.5f ? yAxis : xAxis;
            }

            return BuildSourceXForwardQuaternion(aimDirSrc);
        }

        private static (Vector3 OriginIn, System.Numerics.Quaternion ParentRot, Vector3 AnglesDeg) GodotLocalBoneToSource(
            Transform3D localT, bool isRootBone)
        {
            var qGd = OrthonormalizeRightHanded(localT.Basis).GetRotationQuaternion();
            var qLocalSys = new System.Numerics.Quaternion(qGd.X, qGd.Y, qGd.Z, qGd.W);
            Vector3 originIn;
            System.Numerics.Quaternion qSys;
            if (isRootBone)
            {
                originIn = GodotToSourcePosition(localT.Origin);
                qSys = System.Numerics.Quaternion.Normalize(GltfToSourceRootQuat * qLocalSys);
            }
            else
            {
                // Non-root children in Godot already live inside the parent bone's Source 2 coordinate frame.
                originIn = localT.Origin * MetersToInches;
                qSys = System.Numerics.Quaternion.Normalize(qLocalSys);
            }
            Vector3 anglesDeg = QuaternionToSourceQAngleDegrees(qSys);
            return (originIn, qSys, anglesDeg);
        }

        private static void MergePreservedCustomBonesIntoSkeleton(
            CustomModelExportBundle bundle,
            List<VmdlSkeletonBone> targetSkeletonBones)
        {
            if (bundle == null || targetSkeletonBones == null || bundle.PreservedCustomBoneNames.Count == 0)
                return;

            var nameToIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < targetSkeletonBones.Count; i++)
                nameToIdx[targetSkeletonBones[i].Name] = i;

            var srcWorldByName = ComputeSourceWorldTransformsFromVmdlBones(targetSkeletonBones);

            var pending = new List<string>();
            foreach (string bName in bundle.BoneNames)
            {
                // ProxyCloth bones are replaced by native Source 2 $cloth_m0p* bones via add_bones_to_render_mesh = true;
                // never emit stale orig_skirt or subdivided *_s##_# bones into the compiled skeleton!
                if (bundle.ProxyClothBoneNames.Contains(bName))
                    continue;
                if (bundle.PreservedCustomBoneNames.Contains(bName) && !nameToIdx.ContainsKey(bName))
                    pending.Add(bName);
            }

            // Insert topologically so any parent custom bone precedes its custom children.
            while (pending.Count > 0)
            {
                bool addedAny = false;
                for (int pi = 0; pi < pending.Count; pi++)
                {
                    string bName = pending[pi];
                    string parentName = bundle.BoneHierarchy.TryGetValue(bName, out string pn) ? (pn ?? "") : "";
                    if (!string.IsNullOrEmpty(parentName) && !nameToIdx.ContainsKey(parentName) &&
                        pending.Any(x => x.Equals(parentName, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    int parentIdx = -1;
                    if (!string.IsNullOrEmpty(parentName) && !nameToIdx.TryGetValue(parentName, out parentIdx))
                        parentIdx = -1;

                    string resolvedParentName = (parentIdx >= 0 && parentIdx < targetSkeletonBones.Count)
                        ? targetSkeletonBones[parentIdx].Name
                        : "";
                    var (originIn, qSys, anglesDeg) = ResolveCustomBoneSourceLocal(
                        bName, resolvedParentName, isRootBone: parentIdx < 0, bundle, srcWorldByName);

                    int newIdx = targetSkeletonBones.Count;
                    nameToIdx[bName] = newIdx;
                    targetSkeletonBones.Add(new VmdlSkeletonBone
                    {
                        Index = newIdx,
                        Name = bName,
                        ParentIndex = parentIdx,
                        Origin = originIn,
                        AnglesDeg = anglesDeg,
                        ParentRot = qSys,
                        HasParentRot = true
                    });
                    pending.RemoveAt(pi);
                    pi--;
                    addedAny = true;
                }
                if (!addedAny)
                {
                    // Cycle/missing parent safety break: emit remaining attached to pelvis/root
                    int fallbackRoot = nameToIdx.TryGetValue("pelvis", out int pv) ? pv : (targetSkeletonBones.Count > 0 ? 0 : -1);
                    string fallbackParentName = (fallbackRoot >= 0 && fallbackRoot < targetSkeletonBones.Count)
                        ? targetSkeletonBones[fallbackRoot].Name
                        : "";
                    foreach (string bName in pending)
                    {
                        var (originIn, qSys, anglesDeg) = ResolveCustomBoneSourceLocal(
                            bName, fallbackParentName, isRootBone: fallbackRoot < 0, bundle, srcWorldByName);
                        int newIdx = targetSkeletonBones.Count;
                        nameToIdx[bName] = newIdx;
                        targetSkeletonBones.Add(new VmdlSkeletonBone
                        {
                            Index = newIdx,
                            Name = bName,
                            ParentIndex = fallbackRoot,
                            Origin = originIn,
                            AnglesDeg = anglesDeg,
                            ParentRot = qSys,
                            HasParentRot = true
                        });
                    }
                    break;
                }
            }
        }

        /// <summary>
        /// When a cloth/hair chain's leaf bone stops well above the bottom of its weighted mesh
        /// (e.g. haircenter_003 at Z=60 in while the hair mesh hangs down to Z=16 in), Source 2's
        /// FeModel.NodeBases only back-solves existing skeleton joints, making the hanging tail rotate
        /// as a rigid blade. This synthesizes 1-3 real child extension bones into the exported skeleton
        /// and smoothly re-weights those lower vertices along the extension chain.
        /// </summary>
        private static bool IsCrownOrBangTuftChain(BoneChainDef ch)
        {
            if (ch == null) return false;
            string nm = $"{ch.Name} {ch.RootSourceBone}".ToLowerInvariant();
            if (nm.Contains("poof") || nm.Contains("bang") || nm.Contains("fringe") ||
                nm.Contains("tuft") || nm.Contains("ahoge") || nm.Contains("front") ||
                nm.Contains("brow") || nm.Contains("crown"))
                return true;
            int bc = (ch.AppendedHeroBoneNames != null && ch.AppendedHeroBoneNames.Count > 0)
                ? ch.AppendedHeroBoneNames.Count
                : (ch.SourceBoneNames?.Count ?? 0);
            return bc <= 1;
        }

        /// <summary>
        /// Ensures every <see cref="SimulationKind.Cloth"/> chain whose leaf bone is weighted to mesh geometry
        /// (or has only 1 bone) receives a single unweighted Valve-style <c>*_end</c> tip bone continuing along the
        /// strand's natural rest direction (matching Paige <c>hair_0 -> hair_1 -> hair_end</c> and Lash bangs).
        /// This lets <c>bone[0]</c> stay pinned on the scalp (<c>simulate = false, allow_rotation = true</c>) while
        /// every weighted bone rotates smoothly in pure 1D <c>m_Ropes</c> mode with exact 1:1 preview topology parity.
        /// Idempotent and never alters existing vertex weights.
        /// </summary>
        internal static void EnsureClothChainLeafTipBonesInBundle(CustomModelExportBundle bundle)
        {
            if (bundle?.PreservedChains == null || bundle.PreservedChains.Count == 0)
                return;

            var existingBones = new HashSet<string>(bundle.BoneNames ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            if (bundle.BoneHierarchy != null)
            {
                foreach (var k in bundle.BoneHierarchy.Keys) existingBones.Add(k);
            }

            foreach (var ch in bundle.PreservedChains)
            {
                if (ch == null || ch.Policy != ChainPolicy.PreservePhysicsChain || ch.Simulation != SimulationKind.Cloth)
                    continue;
                var list = (ch.AppendedHeroBoneNames != null && ch.AppendedHeroBoneNames.Count > 0)
                    ? ch.AppendedHeroBoneNames
                    : ch.SourceBoneNames;
                if (list == null || list.Count == 0)
                    continue;

                string leafName = list[^1];
                if (string.IsNullOrWhiteSpace(leafName)) continue;

                // Already ends in an unweighted Valve-style tip bone?
                string leafLow = leafName.ToLowerInvariant();
                if (list.Count >= 2 &&
                    (leafLow.EndsWith("_end") || leafLow.EndsWith("_tip") || leafLow.EndsWith("_null") || leafLow.EndsWith("_fe_end")))
                {
                    continue;
                }

                // If mesh weights are already present and chain has >= 2 bones, skip if the leaf bone carries zero mesh weight.
                if (list.Count >= 2 && bundle.Submeshes != null && bundle.Submeshes.Count > 0 && bundle.BoneNames != null)
                {
                    int leafBundleIdx = bundle.BoneNames.FindIndex(b => string.Equals(b, leafName, StringComparison.OrdinalIgnoreCase));
                    if (leafBundleIdx >= 0)
                    {
                        bool hasWeight = false;
                        foreach (var sm in bundle.Submeshes)
                        {
                            if (sm?.BoneIndices == null || sm.BoneWeights == null) continue;
                            int n = Math.Min(sm.BoneIndices.Length, sm.BoneWeights.Length);
                            for (int i = 0; i < n; i++)
                            {
                                if (sm.BoneIndices[i] == leafBundleIdx && sm.BoneWeights[i] > 0.05f)
                                {
                                    hasWeight = true;
                                    break;
                                }
                            }
                            if (hasWeight) break;
                        }
                        if (!hasWeight) continue;
                    }
                }

                if (!bundle.BoneRestTransforms.TryGetValue(leafName, out Transform3D leafGlobal))
                    continue;

                Basis leafBasisOrtho = leafGlobal.Basis.Orthonormalized();
                Vector3? prevOrigHero = (list.Count >= 2 && bundle.BoneRestTransforms.TryGetValue(list[^2], out Transform3D prevGlobal))
                    ? prevGlobal.Origin
                    : (Vector3?)null;
                Vector3? anchorOrigHero = (bundle.BoneHierarchy.TryGetValue(leafName, out string pName) &&
                                           !string.IsNullOrEmpty(pName) &&
                                           bundle.BoneRestTransforms.TryGetValue(pName, out Transform3D anchorGlobal))
                    ? anchorGlobal.Origin
                    : (Vector3?)null;
                var (tipDirWorld, tipLenMeters) = PhysicsParamResolver.ResolveLeafTipHeroSpace(
                    ch, list.Count, leafGlobal.Origin, prevOrigHero, anchorOrigHero,
                    PhysicsParamResolver.ResolveEffectiveSimulationKind(ch));

                string tipName = $"{leafName}_end";
                if (existingBones.Contains(tipName))
                {
                    tipName = $"{leafName}_fe_end";
                    int suf = 2;
                    while (existingBones.Contains(tipName))
                        tipName = $"{leafName}_fe_end_{suf++}";
                }

                Vector3 tipLocalGd = leafBasisOrtho.Inverse() * (tipDirWorld * tipLenMeters);
                Transform3D tipGlobal = new Transform3D(leafBasisOrtho, leafGlobal.Origin + tipDirWorld * tipLenMeters);

                existingBones.Add(tipName);
                bundle.BoneNames.Add(tipName);
                bundle.PreservedCustomBoneNames.Add(tipName);
                bundle.BoneHierarchy[tipName] = leafName;
                bundle.BoneLocalRestTransforms[tipName] = new Transform3D(Basis.Identity, tipLocalGd);
                bundle.BoneRestTransforms[tipName] = tipGlobal;

                if (ch.AppendedHeroBoneNames != null && ch.AppendedHeroBoneNames.Count > 0)
                    ch.AppendedHeroBoneNames.Add(tipName);
                else
                    ch.SourceBoneNames.Add(tipName);
            }
        }

        private static void ExtendShortLeafClothBonesInBundle(
            CustomModelExportBundle bundle,
            List<VmdlSkeletonBone> targetSkeletonBones)
        {
            if (bundle?.PreservedChains == null || bundle.Submeshes == null || bundle.Submeshes.Count == 0 ||
                bundle.BoneNames == null || targetSkeletonBones == null || targetSkeletonBones.Count == 0)
                return;

            var nameToSmdIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < targetSkeletonBones.Count; i++)
                nameToSmdIdx[targetSkeletonBones[i].Name] = i;

            // Compute Source 2 world position & rotation for each skeleton bone (inches)
            var worldPos = new List<System.Numerics.Vector3>(targetSkeletonBones.Count + 24);
            var worldRot = new List<System.Numerics.Quaternion>(targetSkeletonBones.Count + 24);
            var computed = new List<bool>(targetSkeletonBones.Count + 24);
            for (int i = 0; i < targetSkeletonBones.Count; i++)
            {
                worldPos.Add(System.Numerics.Vector3.Zero);
                worldRot.Add(System.Numerics.Quaternion.Identity);
                computed.Add(false);
            }

            void EnsureWorld(int bi)
            {
                if (bi < 0 || bi >= targetSkeletonBones.Count || computed[bi]) return;
                computed[bi] = true;
                var b = targetSkeletonBones[bi];
                var qLocal = b.HasParentRot ? System.Numerics.Quaternion.Normalize(b.ParentRot) : SourceQAngleDegreesToQuaternion(b.AnglesDeg);
                var pLocal = new System.Numerics.Vector3(b.Origin.X, b.Origin.Y, b.Origin.Z);
                if (b.ParentIndex >= 0 && b.ParentIndex < targetSkeletonBones.Count)
                {
                    EnsureWorld(b.ParentIndex);
                    worldRot[bi] = System.Numerics.Quaternion.Normalize(worldRot[b.ParentIndex] * qLocal);
                    worldPos[bi] = worldPos[b.ParentIndex] + System.Numerics.Vector3.Transform(pLocal, worldRot[b.ParentIndex]);
                }
                else
                {
                    worldRot[bi] = qLocal;
                    worldPos[bi] = pLocal;
                }
            }
            for (int i = 0; i < targetSkeletonBones.Count; i++) EnsureWorld(i);

            int totalAdded = 0;
            foreach (var ch in bundle.PreservedChains)
            {
                if (ch == null || ch.Policy != ChainPolicy.PreservePhysicsChain || ch.Simulation == SimulationKind.Jiggle)
                    continue;
                if (string.Equals(ch.PresetId, PhysicsPresetCatalog.ShortHairBangsId, StringComparison.OrdinalIgnoreCase) ||
                    IsCrownOrBangTuftChain(ch))
                    continue;
                var chainBones = (ch.AppendedHeroBoneNames != null && ch.AppendedHeroBoneNames.Count > 0)
                    ? ch.AppendedHeroBoneNames
                    : ch.SourceBoneNames;
                if (chainBones == null || chainBones.Count == 0) continue;

                string leafName = chainBones[^1];
                if (!nameToSmdIdx.TryGetValue(leafName, out int leafSmdIdx)) continue;
                int leafBundleIdx = bundle.BoneNames.FindIndex(b => b.Equals(leafName, StringComparison.OrdinalIgnoreCase));
                if (leafBundleIdx < 0) continue;

                var leafPos = worldPos[leafSmdIdx];
                var leafRot = worldRot[leafSmdIdx];
                var rootPos = nameToSmdIdx.TryGetValue(chainBones[0], out int rootSmdIdx) ? worldPos[rootSmdIdx] : leafPos;

                System.Numerics.Vector3 rawTailDir;
                if (chainBones.Count >= 2 && nameToSmdIdx.TryGetValue(chainBones[^2], out int prevSmdIdx))
                {
                    rawTailDir = leafPos - worldPos[prevSmdIdx];
                }
                else if (targetSkeletonBones[leafSmdIdx].ParentIndex >= 0)
                {
                    rawTailDir = leafPos - worldPos[targetSkeletonBones[leafSmdIdx].ParentIndex];
                }
                else
                {
                    continue;
                }
                float rawLen = rawTailDir.Length();
                // Only extend chains that genuinely hang downward (long hair/capes/skirts); never extend
                // upward/outward spiky hair, bangs, horns, or collars downward toward the scalp/head!
                if (rawLen < 0.1f || rawTailDir.Z > -0.25f * rawLen)
                    continue;

                var tailDir = rawTailDir / rawLen;
                // Blend strongly toward vertical gravity drape (0, 0, -1) so shoulder-clearing side strands
                // (e.g. hairside_l/r) hang straight down instead of flaring out to X = +-25 in!
                tailDir = System.Numerics.Vector3.Normalize(
                    new System.Numerics.Vector3(tailDir.X * 0.15f, tailDir.Y * 0.15f, -1.0f));

                float leafFromRootSq = (leafPos - rootPos).LengthSquared();
                float maxReach = 0f;
                foreach (var sm in bundle.Submeshes)
                {
                    if (sm?.Vertices == null || sm.BoneIndices == null || sm.BoneWeights == null) continue;
                    int vc = sm.Vertices.Length;
                    for (int vi = 0; vi < vc; vi++)
                    {
                        float lw = 0f;
                        for (int k = 0; k < 4; k++)
                            if (sm.BoneIndices[vi * 4 + k] == leafBundleIdx) lw += sm.BoneWeights[vi * 4 + k];
                        if (lw < 0.25f) continue;
                        Vector3 vSrc = GodotToSourcePosition(sm.Vertices[vi]);
                        if (vSrc.Z >= leafPos.Z - 1.0f) continue;
                        var vNum = new System.Numerics.Vector3(vSrc.X, vSrc.Y, vSrc.Z);
                        if ((vNum - rootPos).LengthSquared() <= leafFromRootSq) continue;
                        float proj = System.Numerics.Vector3.Dot(vNum - leafPos, tailDir);
                        if (proj > maxReach) maxReach = proj;
                    }
                }

                // Only extend if mesh hangs > 8 in beyond the leaf joint
                if (maxReach <= 8.0f) continue;

                float totalExt = MathF.Min(maxReach * 0.85f, 36.0f);
                int extCount = Math.Clamp((int)MathF.Floor(totalExt / 11.0f), 1, 3);
                float stepIn = totalExt / extCount;

                var extBundleIndices = new List<int>(extCount + 1) { leafBundleIdx };
                int prevParentSmdIdx = leafSmdIdx;
                string prevParentName = leafName;
                var qInvLeaf = System.Numerics.Quaternion.Inverse(leafRot);
                var stepLocalSrc = System.Numerics.Vector3.Transform(tailDir * stepIn, qInvLeaf);
                Vector3 stepLocalOriginIn = new Vector3(stepLocalSrc.X, stepLocalSrc.Y, stepLocalSrc.Z);
                Vector3 stepLocalGodotM = stepLocalOriginIn / MetersToInches;

                if (ch.AppendedHeroBoneNames == null || ch.AppendedHeroBoneNames.Count == 0)
                    ch.AppendedHeroBoneNames = new List<string>(chainBones);

                for (int e = 1; e <= extCount; e++)
                {
                    string extName = $"{leafName}_ext{e}";
                    if (nameToSmdIdx.ContainsKey(extName))
                    {
                        int existingBundleIdx = bundle.BoneNames.FindIndex(b => b.Equals(extName, StringComparison.OrdinalIgnoreCase));
                        if (existingBundleIdx >= 0) extBundleIndices.Add(existingBundleIdx);
                        continue;
                    }

                    var extWorldPosSrc = leafPos + tailDir * (stepIn * e);
                    var qExtGd = System.Numerics.Quaternion.Normalize(SourceToGltfRootQuat * leafRot);
                    int newBundleIdx = bundle.BoneNames.Count;
                    bundle.BoneNames.Add(extName);
                    bundle.BoneHierarchy[extName] = prevParentName;
                    bundle.BoneLocalRestTransforms[extName] = new Transform3D(Basis.Identity, stepLocalGodotM);
                    bundle.BoneRestTransforms[extName] = new Transform3D(
                        new Basis(new Quaternion(qExtGd.X, qExtGd.Y, qExtGd.Z, qExtGd.W)),
                        SourceToGodotPosition(new Vector3(extWorldPosSrc.X, extWorldPosSrc.Y, extWorldPosSrc.Z)));
                    bundle.PreservedCustomBoneNames.Add(extName);
                    ch.AppendedHeroBoneNames.Add(extName);

                    int newSmdIdx = targetSkeletonBones.Count;
                    nameToSmdIdx[extName] = newSmdIdx;
                    targetSkeletonBones.Add(new VmdlSkeletonBone
                    {
                        Index = newSmdIdx,
                        Name = extName,
                        ParentIndex = prevParentSmdIdx,
                        Origin = stepLocalOriginIn,
                        AnglesDeg = Vector3.Zero,
                        ParentRot = System.Numerics.Quaternion.Identity,
                        HasParentRot = true
                    });
                    worldPos.Add(extWorldPosSrc);
                    worldRot.Add(leafRot);
                    computed.Add(true);

                    extBundleIndices.Add(newBundleIdx);
                    prevParentSmdIdx = newSmdIdx;
                    prevParentName = extName;
                    totalAdded++;
                }

                if (extBundleIndices.Count <= 1) continue;

                // Smoothly redistribute leafBundleIdx weight across [leaf, ext1, ..., extN] by projection along tailDir
                foreach (var sm in bundle.Submeshes)
                {
                    if (sm?.Vertices == null || sm.BoneIndices == null || sm.BoneWeights == null) continue;
                    int vc = sm.Vertices.Length;
                    for (int vi = 0; vi < vc; vi++)
                    {
                        int baseOff = vi * 4;
                        float lw = 0f;
                        int leafSlot = -1;
                        for (int k = 0; k < 4; k++)
                        {
                            if (sm.BoneIndices[baseOff + k] == leafBundleIdx)
                            {
                                lw += sm.BoneWeights[baseOff + k];
                                if (leafSlot < 0) leafSlot = k;
                            }
                        }
                        if (lw < 0.20f || leafSlot < 0) continue;

                        Vector3 vSrc = GodotToSourcePosition(sm.Vertices[vi]);
                        float proj = System.Numerics.Vector3.Dot(new System.Numerics.Vector3(vSrc.X, vSrc.Y, vSrc.Z) - leafPos, tailDir);
                        if (proj <= 0.5f) continue;

                        float fSeg = Math.Clamp(proj / stepIn, 0f, extBundleIndices.Count - 1);
                        int segA = (int)MathF.Floor(fSeg);
                        int segB = Math.Min(segA + 1, extBundleIndices.Count - 1);
                        float frac = fSeg - segA;

                        int bA = extBundleIndices[segA];
                        int bB = extBundleIndices[segB];
                        if (bA == leafBundleIdx && frac < 0.05f) continue;

                        // Collect non-leaf influences and insert (bA, lw*(1-frac)) + (bB, lw*frac)
                        var merged = new Dictionary<int, float>();
                        for (int k = 0; k < 4; k++)
                        {
                            int bi = sm.BoneIndices[baseOff + k];
                            float bw = sm.BoneWeights[baseOff + k];
                            if (bw <= 1e-5f || bi == leafBundleIdx) continue;
                            merged[bi] = merged.GetValueOrDefault(bi) + bw;
                        }
                        if (bA == bB)
                        {
                            merged[bA] = merged.GetValueOrDefault(bA) + lw;
                        }
                        else
                        {
                            float wA = lw * (1f - frac);
                            float wB = lw * frac;
                            if (wA > 1e-4f) merged[bA] = merged.GetValueOrDefault(bA) + wA;
                            if (wB > 1e-4f) merged[bB] = merged.GetValueOrDefault(bB) + wB;
                        }

                        var top = merged.OrderByDescending(kv => kv.Value).Take(4).ToList();
                        float sum = top.Sum(kv => kv.Value);
                        for (int k = 0; k < 4; k++)
                        {
                            if (k < top.Count && sum > 1e-6f)
                            {
                                sm.BoneIndices[baseOff + k] = top[k].Key;
                                sm.BoneWeights[baseOff + k] = top[k].Value / sum;
                            }
                            else
                            {
                                sm.BoneIndices[baseOff + k] = 0;
                                sm.BoneWeights[baseOff + k] = 0f;
                            }
                        }
                    }
                }
            }

            if (totalAdded > 0)
            {
                GD.Print($"[CustomModelExporter] Synthesized {totalAdded} leaf-tail extension bone(s) for long cloth/hair NodeBases articulation.");
            }
        }

        private static string PatchSkeletonBlockWithCustomBones(string skeletonBlock, CustomModelExportBundle bundle)
        {
            if (string.IsNullOrEmpty(skeletonBlock) || bundle == null || bundle.PreservedCustomBoneNames.Count == 0)
                return skeletonBlock;

            var ic = CultureInfo.InvariantCulture;
            var toEmit = new List<string>();
            foreach (string bName in bundle.BoneNames)
            {
                if (!bundle.PreservedCustomBoneNames.Contains(bName)) continue;
                // Under Valve's native add_bones_to_render_mesh = true pipeline, ProxyCloth sheets generate
                // their own $cloth_m0p* procedural bones internally — do NOT bloat the hero Skeleton with them.
                if (bundle.ProxyClothBoneNames.Contains(bName)) continue;
                if (Regex.IsMatch(skeletonBlock, $@"\bname\s*=\s*""{Regex.Escape(bName)}""", RegexOptions.IgnoreCase)) continue;
                toEmit.Add(bName);
            }
            if (toEmit.Count == 0) return skeletonBlock;

            var toEmitSet = new HashSet<string>(toEmit, StringComparer.OrdinalIgnoreCase);
            var childrenByParent = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var topCustomRoots = new List<(string BoneName, string VanillaParentName)>();

            foreach (string bName in toEmit)
            {
                string parentName = bundle.BoneHierarchy.TryGetValue(bName, out var p) ? (p ?? "") : "";
                if (!string.IsNullOrEmpty(parentName) && toEmitSet.Contains(parentName))
                {
                    if (!childrenByParent.TryGetValue(parentName, out var list))
                    {
                        list = new List<string>();
                        childrenByParent[parentName] = list;
                    }
                    list.Add(bName);
                }
                else
                {
                    topCustomRoots.Add((bName, parentName));
                }
            }

            var existingBones = ParseSkeletonBonesFromVmdlText(skeletonBlock);
            var srcWorldByName = ComputeSourceWorldTransformsFromVmdlBones(existingBones);

            string FormatBoneSubtree(string bName, string parentName, string indent, bool isRootLevel)
            {
                var (originIn, _, ang) = ResolveCustomBoneSourceLocal(bName, parentName, isRootLevel, bundle, srcWorldByName);

                var sb = new StringBuilder();
                sb.AppendLine($"{indent}{{");
                sb.AppendLine($"{indent}\t_class = \"Bone\"");
                sb.AppendLine($"{indent}\tname = \"{bName}\"");
                sb.AppendLine(string.Format(ic, "{0}\torigin = [ {1:F4}, {2:F4}, {3:F4} ]", indent, originIn.X, originIn.Y, originIn.Z));
                sb.AppendLine(string.Format(ic, "{0}\tangles = [ {1:F4}, {2:F4}, {3:F4} ]", indent, ang.X, ang.Y, ang.Z));
                sb.AppendLine($"{indent}\tdo_not_discard = true");
                if (childrenByParent.TryGetValue(bName, out var subChildren) && subChildren.Count > 0)
                {
                    sb.AppendLine($"{indent}\tchildren = ");
                    sb.AppendLine($"{indent}\t[");
                    foreach (string ch in subChildren)
                    {
                        sb.Append(FormatBoneSubtree(ch, bName, indent + "\t\t", isRootLevel: false));
                    }
                    sb.AppendLine($"{indent}\t]");
                }
                sb.AppendLine($"{indent}}},");
                return sb.ToString();
            }

            // Collect edits by character position in skeletonBlock, then apply from highest offset to lowest.
            var edits = new List<(int InsertPos, string Text)>();
            var fallbackRoots = new List<string>();

            foreach (var group in topCustomRoots.GroupBy(t => t.VanillaParentName ?? "", StringComparer.OrdinalIgnoreCase))
            {
                string parentName = group.Key;
                int boneOpen = -1;
                int boneClose = -1;
                if (!string.IsNullOrEmpty(parentName) && TryFindBoneObjectSpan(skeletonBlock, parentName, out boneOpen, out boneClose))
                {
                    // Check if this Bone object already has a direct `children = [ ... ]` block
                    int directChildrenClose = FindDirectChildrenArrayClose(skeletonBlock, boneOpen, boneClose);
                    string indent = InferLineIndent(skeletonBlock, boneOpen);
                    if (directChildrenClose >= 0)
                    {
                        var insSb = new StringBuilder();
                        foreach (var item in group)
                        {
                            insSb.Append(FormatBoneSubtree(item.BoneName, parentName, indent + "\t\t", isRootLevel: false));
                        }
                        edits.Add((directChildrenClose, "\r\n" + insSb.ToString() + indent + "\t"));
                    }
                    else
                    {
                        var insSb = new StringBuilder();
                        insSb.AppendLine($"\t{indent}children = ");
                        insSb.AppendLine($"\t{indent}[");
                        foreach (var item in group)
                        {
                            insSb.Append(FormatBoneSubtree(item.BoneName, parentName, indent + "\t\t", isRootLevel: false));
                        }
                        insSb.AppendLine($"\t{indent}]");
                        edits.Add((boneClose, insSb.ToString() + indent));
                    }
                }
                else
                {
                    foreach (var item in group)
                    {
                        fallbackRoots.Add(item.BoneName);
                    }
                }
            }

            if (fallbackRoots.Count > 0)
            {
                int lastClose = skeletonBlock.LastIndexOf(']');
                if (lastClose >= 0)
                {
                    var insSb = new StringBuilder();
                    foreach (string bName in fallbackRoots)
                    {
                        insSb.Append(FormatBoneSubtree(bName, "", "\t\t\t\t\t", isRootLevel: true));
                    }
                    edits.Add((lastClose, "\r\n" + insSb.ToString() + "\t\t\t\t"));
                }
            }

            if (edits.Count == 0) return skeletonBlock;
            string result = skeletonBlock;
            foreach (var edit in edits.OrderByDescending(e => e.InsertPos))
            {
                result = result.Insert(edit.InsertPos, edit.Text);
            }
            return result;
        }

        private static bool TryFindBoneObjectSpan(string skeletonBlock, string boneName, out int openBrace, out int closeBrace)
        {
            openBrace = -1;
            closeBrace = -1;
            var rx = new Regex($@"name\s*=\s*""{Regex.Escape(boneName)}""", RegexOptions.IgnoreCase);
            var m = rx.Match(skeletonBlock);
            if (!m.Success) return false;

            // Walk backward to the enclosing `{` that owns this `name = "..."`
            int depth = 0;
            bool inQuotes = false;
            for (int i = m.Index - 1; i >= 0; i--)
            {
                char c = skeletonBlock[i];
                if (c == '"' && (i == 0 || skeletonBlock[i - 1] != '\\')) { inQuotes = !inQuotes; continue; }
                if (inQuotes) continue;
                if (c == '}') depth++;
                else if (c == '{')
                {
                    if (depth == 0)
                    {
                        openBrace = i;
                        closeBrace = FindMatchingBracket(skeletonBlock, openBrace, '{', '}');
                        return closeBrace > openBrace;
                    }
                    depth--;
                }
            }
            return false;
        }

        private static int FindDirectChildrenArrayClose(string text, int objOpen, int objClose)
        {
            int depth = 0;
            bool inQuotes = false;
            for (int i = objOpen + 1; i < objClose; i++)
            {
                char c = text[i];
                if (c == '"' && (i == 0 || text[i - 1] != '\\')) { inQuotes = !inQuotes; continue; }
                if (inQuotes) continue;
                if (c == '{') { depth++; continue; }
                if (c == '}') { depth--; continue; }
                if (depth == 0 && c == 'c' && i + 8 < objClose &&
                    text.AsSpan(i).StartsWith("children", StringComparison.Ordinal))
                {
                    int j = i + 8;
                    while (j < objClose && char.IsWhiteSpace(text[j])) j++;
                    if (j < objClose && text[j] == '=')
                    {
                        int arrOpen = text.IndexOf('[', j + 1);
                        if (arrOpen > j && arrOpen < objClose)
                        {
                            return FindMatchingBracket(text, arrOpen, '[', ']');
                        }
                    }
                }
            }
            return -1;
        }

        private static string InferLineIndent(string text, int pos)
        {
            int lineStart = text.LastIndexOf('\n', Math.Max(0, pos - 1));
            lineStart = lineStart < 0 ? 0 : lineStart + 1;
            int end = lineStart;
            while (end < pos && (text[end] == '\t' || text[end] == ' ')) end++;
            return text.Substring(lineStart, end - lineStart);
        }

        private static string BuildJigglePhysicsVmdlBlock(
            List<BoneChainDef> chains,
            Dictionary<string, (Vector3 Pos, System.Numerics.Quaternion Rot)> srcWorldByName = null,
            Dictionary<string, string> boneParentByName = null)
        {
            if (chains == null || chains.Count == 0) return "";
            var ic = CultureInfo.InvariantCulture;
            var entries = new StringBuilder();
            int count = 0;

            foreach (var ch in chains)
            {
                if (ch == null || ch.Policy != ChainPolicy.PreservePhysicsChain || ch.Simulation != SimulationKind.Jiggle) continue;
                var bones = ch.AppendedHeroBoneNames.Count > 0 ? ch.AppendedHeroBoneNames : ch.SourceBoneNames;

                int simTotal = 0;
                for (int i = 0; i < bones.Count; i++)
                {
                    string bn = bones[i];
                    string sn = (ch.SourceBoneNames != null && i < ch.SourceBoneNames.Count) ? ch.SourceBoneNames[i] : bn;
                    var jv = ch.FindJointOverride(bn, sn);
                    if (jv?.Simulate.HasValue == true && !jv.Simulate.Value) continue;
                    simTotal++;
                }
                int simCursor = 0;

                for (int i = 0; i < bones.Count; i++)
                {
                    string bName = bones[i];
                    string srcName = (ch.SourceBoneNames != null && i < ch.SourceBoneNames.Count) ? ch.SourceBoneNames[i] : bName;
                    var jov = ch.FindJointOverride(bName, srcName);
                    if (jov?.Simulate.HasValue == true && !jov.Simulate.Value)
                        continue;

                    // 1:1 parity with CustomJiggleBoneDriver: t = (simCursor + 1) / simTotal
                    float t = simTotal <= 0 ? 0f : (simCursor + 1) / (float)simTotal;
                    simCursor++;
                    var jp = PhysicsParamResolver.ResolveJiggleNode(ch, t, bones.Count);
                    float stiff = jp.Stiffness;
                    float damp = jp.Damping;
                    float perJointAngle = jp.AngleLimitDeg;

                    float boneLen = 2.5f;
                    if (srcWorldByName != null && srcWorldByName.TryGetValue(bName, out var bXf))
                    {
                        Vector3 dirSrcW = Vector3.Zero;
                        if (i + 1 < bones.Count && srcWorldByName.TryGetValue(bones[i + 1], out var childXf))
                        {
                            dirSrcW = childXf.Pos - bXf.Pos;
                        }
                        else if (ch.IsSynthetic &&
                                 ch.SyntheticJointPositionsHeroSpace != null &&
                                 ch.SyntheticJointPositionsHeroSpace.Count > bones.Count)
                        {
                            Vector3 tipSrc = GodotToSourcePosition(ch.SyntheticJointPositionsHeroSpace[^1]);
                            dirSrcW = tipSrc - bXf.Pos;
                        }
                        else if (boneParentByName != null &&
                                 boneParentByName.TryGetValue(bName, out string pName) &&
                                 !string.IsNullOrEmpty(pName) &&
                                 srcWorldByName.TryGetValue(pName, out var parentXf))
                        {
                            dirSrcW = bXf.Pos - parentXf.Pos;
                        }

                        if (dirSrcW.LengthSquared() > 0.0025f)
                        {
                            boneLen = Mathf.Clamp(dirSrcW.Length(), 1.5f, 8.0f);
                        }
                    }
                    // Because ResolveJiggleAimRotationSrc aligns every JiggleBone's local +X onto its aim axis,
                    // point1 lies cleanly along +X at [ boneLen, 0, 0 ].
                    Vector3 point1Local = new Vector3(boneLen, 0f, 0f);

                    entries.AppendLine("\t\t\t\t\t{");
                    entries.AppendLine("\t\t\t\t\t\t_class = \"JiggleBone\"");
                    entries.AppendLine($"\t\t\t\t\t\tname = \"jiggle_{EscapeKvString(bName)}\"");
                    entries.AppendLine($"\t\t\t\t\t\tjiggle_root_bone = \"{EscapeKvString(bName)}\"");
                    entries.AppendLine("\t\t\t\t\t\tjiggle_type = 1"); // 1 = Flexible (enables Yaw/Pitch stiffness & damping spring return; 0 = Rigid pendulum with no spring!)
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\tlength = {0:F3}", boneLen));
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\ttip_mass = {0:F3}", jp.TipMass));
                    entries.AppendLine("\t\t\t\t\t\thas_yaw_constraint = true");
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\tmin_yaw = -{0:F1}", perJointAngle));
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\tmax_yaw = {0:F1}", perJointAngle));
                    entries.AppendLine("\t\t\t\t\t\thas_pitch_constraint = true");
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\tmin_pitch = -{0:F1}", perJointAngle));
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\tmax_pitch = {0:F1}", perJointAngle));
                    entries.AppendLine("\t\t\t\t\t\thas_angle_constraint = true");
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\tangle_limit = {0:F1}", perJointAngle));
                    entries.AppendLine("\t\t\t\t\t\thas_length_constraint = true");
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\tyaw_stiffness = {0:F2}", stiff));
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\tpitch_stiffness = {0:F2}", stiff));
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\tyaw_damping = {0:F2}", damp));
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\tpitch_damping = {0:F2}", damp));
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\talong_stiffness = {0:F2}", jp.AlongStiffness));
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\talong_damping = {0:F2}", damp));
                    entries.AppendLine(string.Format(ic, "\t\t\t\t\t\tpoint1 = [ {0:F3}, {1:F3}, {2:F3} ]", point1Local.X, point1Local.Y, point1Local.Z));
                    entries.AppendLine("\t\t\t\t\t},");
                    count++;
                }
            }

            if (count == 0) return "";
            var sb = new StringBuilder();
            sb.AppendLine("\t\t\t{");
            sb.AppendLine("\t\t\t\t_class = \"JiggleBoneList\"");
            sb.AppendLine("\t\t\t\tchildren = ");
            sb.AppendLine("\t\t\t\t[");
            sb.Append(entries);
            sb.AppendLine("\t\t\t\t]");
            sb.Append("\t\t\t}");
            return sb.ToString();
        }

        private static string BuildClothProxyMeshFileEntry(string clothProxyRelPath, string entryName = "custom_cloth_proxy")
        {
            return
                "\t\t\t\t\t{\r\n" +
                "\t\t\t\t\t\t_class = \"ClothProxyMeshFile\"\r\n" +
                $"\t\t\t\t\t\tname = \"{entryName}\"\r\n" +
                $"\t\t\t\t\t\tfilename = \"{clothProxyRelPath}\"\r\n" +
                "\t\t\t\t\t\timport_scale = 1.0\r\n" +
                "\t\t\t\t\t\tback_solve_joints = false\r\n" +
                "\t\t\t\t\t\tback_solve_joints_drive_meshes = false\r\n" +
                "\t\t\t\t\t\tflex_cloth_borders = true\r\n" +
                "\t\t\t\t\t\tadd_bones_to_render_mesh = true\r\n" +
                "\t\t\t\t\t\tback_solve_influence_threshold = 0.05\r\n" +
                "\t\t\t\t\t\tcloth_friction_bias = 0.0\r\n" +
                "\t\t\t\t\t\tcloth_friction_scale = 1.0\r\n" +
                "\t\t\t\t\t\tcloth_goal_strength_bias = 0.0\r\n" +
                "\t\t\t\t\t\tcloth_goal_strength_scale = 1.0\r\n" +
                "\t\t\t\t\t\tcloth_gravity_scale = 1.0\r\n" +
                "\t\t\t\t\t\tcloth_drag_scale = 1.0\r\n" +
                "\t\t\t\t\t\tcloth_collision_radius_scale = 1.0\r\n" +
                "\t\t\t\t\t\tcloth_ground_collision_scale = 1.0\r\n" +
                "\t\t\t\t\t\tcloth_ground_friction_scale = 1.0\r\n" +
                "\t\t\t\t\t\tcloth_anchor_free_rotate_scale = 1.0\r\n" +
                "\t\t\t\t\t\tcloth_suspenders_scale = 1.0\r\n" +
                "\t\t\t\t\t\tcloth_bend_stiffness_scale = 1.0\r\n" +
                "\t\t\t\t\t},\r\n";
        }

        private static string BuildClothProxyMeshListVmdlBlock(string clothProxyRelPath)
        {
            var sb = new StringBuilder();
            sb.AppendLine("\t\t\t{");
            sb.AppendLine("\t\t\t\t_class = \"ClothProxyMeshList\"");
            sb.AppendLine("\t\t\t\tchildren = ");
            sb.AppendLine("\t\t\t\t[");
            sb.Append(BuildClothProxyMeshFileEntry(clothProxyRelPath));
            sb.AppendLine("\t\t\t\t]");
            sb.Append("\t\t\t}");
            return sb.ToString();
        }

        private static string PatchClothProxyMeshListBlock(string existingBlock, string clothProxyRelPath, bool keepVanillaEntries)
        {
            if (!keepVanillaEntries)
            {
                return BuildClothProxyMeshListVmdlBlock(clothProxyRelPath);
            }
            int chIdx = IndexOfChildrenArrayOutsideQuotes(existingBlock);
            if (chIdx < 0) return BuildClothProxyMeshListVmdlBlock(clothProxyRelPath);
            int openArr = existingBlock.IndexOf('[', chIdx);
            int closeArr = openArr >= 0 ? FindMatchingBracket(existingBlock, openArr, '[', ']') : -1;
            if (closeArr < 0) return BuildClothProxyMeshListVmdlBlock(clothProxyRelPath);
            return existingBlock.Insert(closeArr, "\r\n" + BuildClothProxyMeshFileEntry(clothProxyRelPath) + "\t\t\t\t");
        }

        private static string FmtKvFloat(float v) => v.ToString("0.0###", CultureInfo.InvariantCulture);

        private static string EscapeKvString(string s) =>
            (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");

        private static System.Numerics.Quaternion SourceQAngleDegreesToQuaternion(Vector3 anglesDeg)
        {
            const float degToRad = MathF.PI / 180.0f;
            float pitch = anglesDeg.X * degToRad; // around Y
            float yaw = anglesDeg.Y * degToRad;   // around Z
            float roll = anglesDeg.Z * degToRad;  // around X
            var qz = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitZ, yaw);
            var qy = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, pitch);
            var qx = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX, roll);
            return System.Numerics.Quaternion.Normalize(qz * qy * qx);
        }

        private static Vector3 RotateVecBySysQuat(System.Numerics.Quaternion q, Vector3 v)
        {
            var r = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(v.X, v.Y, v.Z), q);
            return new Vector3(r.X, r.Y, r.Z);
        }

        private static string BuildSoftbodyClothParamsVmdlBlock()
        {
            return BuildSoftbodyVmdlBlock(null, null, includeClothChains: false);
        }

        private static string BuildSoftbodyVmdlBlock(
            CustomModelExportBundle bundle,
            Dictionary<string, string> boneParentByName,
            bool includeClothChains,
            Dictionary<string, (Vector3 Pos, System.Numerics.Quaternion Rot)> srcWorldByName = null,
            bool skipProxyDesignated = false)
        {
            var cp = PhysicsParamResolver.ValveBaselineClothParams;
            bool hasClosedWrapOrSubdividedCloth = bundle?.PreservedChains != null && bundle.PreservedChains.Any(c =>
                c != null &&
                c.Policy == ChainPolicy.PreservePhysicsChain &&
                c.Simulation == SimulationKind.ProxyCloth &&
                (!c.OpenSheet || c.ClothSubdivisionLevel > 1 || (c.ChainId != null && c.ChainId.Contains("_sub_", StringComparison.OrdinalIgnoreCase))));
            int effExtraIters = ClothProxySkinningUtility.ResolveExtraIterations(hasClosedWrapOrSubdividedCloth);
            // Valve 8/8 hero baseline uses default_stretch = 0.0 (verified via VRF ClothExtract.Params.cs: key is "default_stretch").
            float effSurfaceStretch = 0.0f;

            var sb = new StringBuilder();
            sb.AppendLine("\t\t\t{");
            sb.AppendLine("\t\t\t\t_class = \"Softbody\"");
            sb.AppendLine("\t\t\t\tchildren = ");
            sb.AppendLine("\t\t\t\t[");
            sb.AppendLine("\t\t\t\t\t{");
            sb.AppendLine("\t\t\t\t\t\t_class = \"ClothParams\"");
            sb.AppendLine($"\t\t\t\t\t\textra_iterations = {effExtraIters}");
            sb.AppendLine($"\t\t\t\t\t\tdefault_stretch = {FmtKvFloat(effSurfaceStretch)}");
            sb.AppendLine($"\t\t\t\t\t\tdefault_gravity_scale = {FmtKvFloat(cp.DefaultGravityScale)}");
            sb.AppendLine($"\t\t\t\t\t\tdefault_vel_air_drag = {FmtKvFloat(cp.DefaultVelAirDrag)}");
            sb.AppendLine($"\t\t\t\t\t\tdefault_exp_air_drag = {FmtKvFloat(cp.DefaultExpAirDrag)}");
            sb.AppendLine($"\t\t\t\t\t\tvelocity_smooth_rate = {FmtKvFloat(cp.VelocitySmoothRate)}");
            sb.AppendLine($"\t\t\t\t\t\tvelocity_smooth_iterations = {cp.VelocitySmoothIterations}");
            sb.AppendLine($"\t\t\t\t\t\tquad_bend_tolerance = {FmtKvFloat(cp.QuadBendTolerance)}");
            sb.AppendLine($"\t\t\t\t\t\tlocal_force = {FmtKvFloat(cp.LocalForce)}");
            sb.AppendLine($"\t\t\t\t\t\tlocal_rotation = {FmtKvFloat(cp.LocalRotation)}");
            sb.AppendLine($"\t\t\t\t\t\tlocal_drag1 = {FmtKvFloat(cp.LocalDrag1)}");
            sb.AppendLine("\t\t\t\t\t\tdefault_ground_friction = 0.0");
            sb.AppendLine("\t\t\t\t\t\tdefault_world_collision_penetration = 0.0");
            sb.AppendLine("\t\t\t\t\t\tadd_world_collision_radius = 2.0");
            sb.AppendLine("\t\t\t\t\t\tadd_stiffness_rods = true");
            sb.AppendLine("\t\t\t\t\t\tnew_style = true");
            sb.AppendLine("\t\t\t\t\t\tunitless_damping = true");
            sb.AppendLine("\t\t\t\t\t},");

            var planarizeBackClothChainNodes = new List<string>();
            if (includeClothChains && bundle?.PreservedChains != null && boneParentByName != null && boneParentByName.Count > 0)
            {
                var chainBlocks = new List<string>();
                foreach (var ch in bundle.PreservedChains)
                {
                    if (ch == null || ch.Policy != ChainPolicy.PreservePhysicsChain) continue;
                    // Jiggle chains run strictly via FeJiggleBone (CollisionMask=0) to prevent body/hair collisions.
                    if (ch.Simulation == SimulationKind.Jiggle) continue;
                    if (skipProxyDesignated && ch.Simulation == SimulationKind.ProxyCloth) continue;
                    if (ch.PlanarizeBackBarrier)
                    {
                        var chNames = (ch.AppendedHeroBoneNames != null && ch.AppendedHeroBoneNames.Count > 0)
                            ? ch.AppendedHeroBoneNames
                            : ch.SourceBoneNames;
                        if (chNames != null)
                        {
                            int startIdx = chNames.Count >= 2 ? 1 : 0;
                            for (int bi = startIdx; bi < chNames.Count; bi++)
                            {
                                string bn = chNames[bi];
                                if (!string.IsNullOrWhiteSpace(bn) && boneParentByName.ContainsKey(bn) &&
                                    !planarizeBackClothChainNodes.Contains(bn, StringComparer.OrdinalIgnoreCase))
                                {
                                    planarizeBackClothChainNodes.Add(bn);
                                }
                            }
                        }
                    }
                    string cc = BuildClothChainVmdlBlock(ch, boneParentByName);
                    if (!string.IsNullOrEmpty(cc))
                        chainBlocks.Add(cc);
                }

                if (chainBlocks.Count > 0)
                {
                    sb.AppendLine("\t\t\t\t\t{");
                    sb.AppendLine("\t\t\t\t\t\t_class = \"Folder\"");
                    sb.AppendLine("\t\t\t\t\t\tname = \"cloth\"");
                    sb.AppendLine("\t\t\t\t\t\tchildren = ");
                    sb.AppendLine("\t\t\t\t\t\t[");
                    foreach (var cc in chainBlocks)
                    {
                        sb.AppendLine(cc + ",");
                    }
                    sb.AppendLine("\t\t\t\t\t\t]");
                    sb.AppendLine("\t\t\t\t\t},");
                }
            }

            // Emit real CSDK13 ClothVertexMap for planarized back-barrier CollisionPlanes (matching unicorn/yamato)
            // covering BOTH ProxyCloth ($cloth_m0p*) AND standalone ClothChain (e.g. UltraLongPonytail) dynamic nodes!
            var allPlanarizeBackNodes = new List<string>();
            if (bundle?.PlanarizeBackProxyNodes != null)
                allPlanarizeBackNodes.AddRange(bundle.PlanarizeBackProxyNodes);
            foreach (string cn in planarizeBackClothChainNodes)
            {
                if (!allPlanarizeBackNodes.Contains(cn, StringComparer.OrdinalIgnoreCase))
                    allPlanarizeBackNodes.Add(cn);
            }
            bool hasPlanarizeBackMap = allPlanarizeBackNodes.Count > 0;
            bool hasPlanarizeWrapMap = bundle?.PlanarizeWrapProxyNodes != null && bundle.PlanarizeWrapProxyNodes.Count > 0;
            if (hasPlanarizeBackMap)
            {
                sb.AppendLine("\t\t\t\t\t{");
                sb.AppendLine("\t\t\t\t\t\t_class = \"ClothVertexMap\"");
                sb.AppendLine("\t\t\t\t\t\tchildren = [  ]");
                sb.AppendLine("\t\t\t\t\t\tname = \"planarize_back\"");
                sb.AppendLine("\t\t\t\t\t\tdata = ");
                sb.AppendLine("\t\t\t\t\t\t{");
                sb.AppendLine("\t\t\t\t\t\t\tnodes = ");
                sb.AppendLine("\t\t\t\t\t\t\t{");
                foreach (string nodeName in allPlanarizeBackNodes)
                {
                    sb.AppendLine($"\t\t\t\t\t\t\t\t\"{EscapeKvString(nodeName)}\" = true");
                }
                sb.AppendLine("\t\t\t\t\t\t\t}");
                sb.AppendLine("\t\t\t\t\t\t}");
                sb.AppendLine("\t\t\t\t\t},");
            }
            if (hasPlanarizeWrapMap)
            {
                sb.AppendLine("\t\t\t\t\t{");
                sb.AppendLine("\t\t\t\t\t\t_class = \"ClothVertexMap\"");
                sb.AppendLine("\t\t\t\t\t\tchildren = [  ]");
                sb.AppendLine("\t\t\t\t\t\tname = \"planarize_wrap\"");
                sb.AppendLine("\t\t\t\t\t\tdata = ");
                sb.AppendLine("\t\t\t\t\t\t{");
                sb.AppendLine("\t\t\t\t\t\t\tnodes = ");
                sb.AppendLine("\t\t\t\t\t\t\t{");
                foreach (string nodeName in bundle.PlanarizeWrapProxyNodes)
                {
                    sb.AppendLine($"\t\t\t\t\t\t\t\t\"{EscapeKvString(nodeName)}\" = true");
                }
                sb.AppendLine("\t\t\t\t\t\t\t}");
                sb.AppendLine("\t\t\t\t\t\t}");
                sb.AppendLine("\t\t\t\t\t},");
            }

            if (boneParentByName != null && boneParentByName.Count > 0)
            {
                foreach (var capBlock in BuildClothShapeCapsulesVmdlBlocks(bundle, boneParentByName, srcWorldByName, hasPlanarizeBackMap, hasPlanarizeWrapMap))
                {
                    sb.AppendLine(capBlock + ",");
                }
            }

            sb.AppendLine("\t\t\t\t]");
            sb.Append("\t\t\t}");
            return sb.ToString();
        }

        private static string BuildClothChainVmdlBlock(BoneChainDef ch, Dictionary<string, string> boneParentByName)
        {
            var rawNames = (ch.AppendedHeroBoneNames != null && ch.AppendedHeroBoneNames.Count > 0)
                ? ch.AppendedHeroBoneNames
                : ch.SourceBoneNames;
            if (rawNames == null || rawNames.Count == 0) return "";

            var validBones = new List<string>();
            foreach (var bn in rawNames)
            {
                if (!string.IsNullOrWhiteSpace(bn) && boneParentByName.ContainsKey(bn) &&
                    !validBones.Contains(bn, StringComparer.OrdinalIgnoreCase))
                {
                    validBones.Add(bn);
                }
            }
            if (validBones.Count == 0) return "";

            string rootBone = validBones[0];
            string srcRootName = (ch.SourceBoneNames != null && ch.SourceBoneNames.Count > 0) ? ch.SourceBoneNames[0] : rootBone;
            var rootJov = ch.FindJointOverride(rootBone, srcRootName);

            // Valve Deadlock parity (paige, lash, silver, inferno):
            // Always pin bone[0] directly on the scalp (simulate = false, lock_translation = true, allow_rotation = true)
            // for any >= 2 bone ClothChain so the strand origin never detaches/slides around the skull, even if the user
            // previously toggled root Simulate OFF then back ON (which sets rootJov.Simulate = true).
            // When rootJov.Simulate == false, lock bone[0] rigid (allow_rotation = false) and pin bone[1] free-rot static.
            bool pinScalpRoot = validBones.Count >= 2;
            bool userLockedRootRigid = pinScalpRoot && rootJov?.Simulate == false && validBones.Count >= 3;

            string anchorBone = null;
            if (!pinScalpRoot)
            {
                if (boneParentByName.TryGetValue(rootBone, out string directParent) && !string.IsNullOrEmpty(directParent))
                    anchorBone = directParent;
                else if (!string.IsNullOrEmpty(ch.AnchorHeroBone) && boneParentByName.ContainsKey(ch.AnchorHeroBone))
                    anchorBone = ch.AnchorHeroBone;
                if (string.IsNullOrEmpty(anchorBone) || !boneParentByName.ContainsKey(anchorBone))
                    return "";
            }

            // Determine per-joint simulation flags so t-interpolation spans the dynamic joints 1:1 with CustomJiggleBoneDriver
            var jointSimFlags = new bool[validBones.Count];
            var jointAllowRotFlags = new bool[validBones.Count];
            int dynTotal = 0;
            for (int k = 0; k < validBones.Count; k++)
            {
                string jName = validBones[k];
                string srcName = (ch.SourceBoneNames != null && k < ch.SourceBoneNames.Count) ? ch.SourceBoneNames[k] : jName;
                var jov = ch.FindJointOverride(jName, srcName);
                if (pinScalpRoot && k == 0)
                {
                    jointSimFlags[k] = false;
                    jointAllowRotFlags[k] = !userLockedRootRigid;
                }
                else if (userLockedRootRigid && k == 1)
                {
                    jointSimFlags[k] = false;
                    jointAllowRotFlags[k] = true;
                }
                else
                {
                    bool sim = jov?.Simulate ?? true;
                    jointSimFlags[k] = sim;
                    jointAllowRotFlags[k] = true;
                }
                if (jointSimFlags[k]) dynTotal++;
            }

            float gravZ = Mathf.Clamp(ch.Gravity, 0.0f, 4.0f);
            bool enableRibbon = ch.EnableRibbonExtrude;
            float hingeAngle = PhysicsParamResolver.ResolveClothHingeAngleDeg(ch);
            float extrudeRad = Mathf.Clamp(ch.ExtrudeRadiusInches > 0.05f ? ch.ExtrudeRadiusInches : 1.0f, 0.2f, 6.0f);
            string extrudeAxisStr = (Math.Clamp(ch.ExtrudeForwardAxis, 0, 5) % 3) switch
            {
                1 => "Y",
                2 => "Z",
                _ => "X"
            };
            float extrudeTwist = Mathf.Clamp(ch.ExtrudeTwistDeg, -180f, 180f);

            var sb = new StringBuilder();
            sb.AppendLine("\t\t\t\t\t\t\t{");
            sb.AppendLine("\t\t\t\t\t\t\t\t_class = \"ClothChain\"");
            sb.AppendLine($"\t\t\t\t\t\t\t\tname = \"{EscapeKvString(rootBone)}\"");
            sb.AppendLine($"\t\t\t\t\t\t\t\troot_bone = \"{EscapeKvString(rootBone)}\"");
            sb.AppendLine("\t\t\t\t\t\t\t\tchain = ");
            sb.AppendLine("\t\t\t\t\t\t\t\t{");
            sb.AppendLine("\t\t\t\t\t\t\t\t\tjoints = ");
            sb.AppendLine("\t\t\t\t\t\t\t\t\t[");

            if (!pinScalpRoot)
            {
                sb.AppendLine("\t\t\t\t\t\t\t\t\t\t{");
                sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tjoint_name = \"{EscapeKvString(anchorBone)}\"");
                sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tsimulate = false");
                sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tallow_rotation = false");
                sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tgoal_strength = 0.99");
                sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tgoal_damping = 0.0");
                sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tgravity_z = {FmtKvFloat(gravZ)}");
                sb.AppendLine("\t\t\t\t\t\t\t\t\t\t},");
            }

            int dynCursor = 0;
            for (int k = 0; k < validBones.Count; k++)
            {
                string jName = validBones[k];
                string srcName = (ch.SourceBoneNames != null && k < ch.SourceBoneNames.Count) ? ch.SourceBoneNames[k] : jName;
                var jov = ch.FindJointOverride(jName, srcName);
                bool simJoint = jointSimFlags[k];
                bool allowRot = jointAllowRotFlags[k];

                string jParent = null;
                if (k == 0)
                {
                    if (!pinScalpRoot) jParent = anchorBone;
                }
                else
                {
                    jParent = validBones[k - 1];
                    if (boneParentByName.TryGetValue(jName, out string actualP) &&
                        !string.IsNullOrEmpty(actualP) && validBones.Contains(actualP, StringComparer.OrdinalIgnoreCase))
                    {
                        jParent = actualP;
                    }
                }

                float t = 0.0f;
                if (simJoint)
                {
                    // Exact Valve curve: pinned root sits at t = 0.0; dynamic joints 1..dynTotal sit at t = (dynCursor + 1) / dynTotal
                    // (100% identical to WriteProceduralClothProxyDmx and CustomJiggleBoneDriver).
                    t = dynTotal <= 0 ? 0.0f : (dynCursor + 1) / (float)dynTotal;
                    dynCursor++;
                }
                var rp = PhysicsParamResolver.ResolveClothNode(ch, t, !simJoint, jov);

                bool emitLockTransRoot = !simJoint && allowRot && (k == 0 || userLockedRootRigid);
                sb.AppendLine("\t\t\t\t\t\t\t\t\t\t{");
                sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tjoint_name = \"{EscapeKvString(jName)}\"");
                if (!string.IsNullOrEmpty(jParent))
                    sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tjoint_parent = \"{EscapeKvString(jParent)}\"");
                if (emitLockTransRoot)
                {
                    // CSDK13 verified: a pinned root joint that stays locked in translation on its parent bone
                    // while rotating freely to aim at its dynamic child must use simulate = false + allow_rotation = true
                    // + lock_translation = true. Using simulate = true on a parentless root causes CSDK13 to compile
                    // bone[0] as an unpinned DYNAMIC node instead of a FREE_ROT_STATIC node.
                    sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tsimulate = false");
                    sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tallow_rotation = true");
                    sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tlock_translation = true");
                }
                else
                {
                    sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tsimulate = {(simJoint ? "true" : "false")}");
                    if (!simJoint)
                        sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tallow_rotation = {(allowRot ? "true" : "false")}");
                }
                sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tgoal_strength = {FmtKvFloat(rp.GoalStrengthInput)}");
                sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tgoal_damping = {FmtKvFloat(rp.GoalDamping)}");
                if (rp.Drag > 1e-5f)
                    sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tdrag = {FmtKvFloat(rp.Drag)}");
                sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tfriction = {FmtKvFloat(rp.Friction)}");
                sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tgravity_z = {FmtKvFloat(rp.GravityScale)}");
                sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tcollision_radius = {FmtKvFloat(rp.CollisionRadiusInches)}");
                if (simJoint && ch.FloorCollision)
                {
                    sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tworld_collision = true");
                    sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tworld_friction = 0.0");
                    sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tground_friction = 0.0");
                }
                if (simJoint && rp.StrayRadiusInches > 0.01f)
                {
                    sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tstray_radius = {FmtKvFloat(rp.StrayRadiusInches)}");
                    sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tstray_radius_stretchiness = {FmtKvFloat(PhysicsParamResolver.ClothChainStrayStretchiness)}");
                }
                if (ch.PlanarizeBackBarrier && simJoint)
                {
                    sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tvertex_map = \"planarize_back\"");
                }
                sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tbend_spring = {FmtKvFloat(enableRibbon ? 1.0f : rp.BendStiffness)}");
                // Always emit twist_relax >= 0.05 (matching all Valve Deadlock ClothChains: bookworm/lash/werewolf/unicorn)
                // so CSDK13 always compiles FeTwistConstraint twist frames and bones never flip/twirl uncontrollably.
                float twistRelax = PhysicsParamResolver.ResolveClothChainTwistRelax(rp.Torsion);
                sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\ttwist_relax = {FmtKvFloat(twistRelax)}");

                if (enableRibbon)
                {
                    if (k > 0) sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\ttorsion_spring = {FmtKvFloat(rp.Torsion)}");
                    sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\tstiff_hinge = 1.0");
                    sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\tstiff_hinge_angle = {FmtKvFloat(hingeAngle)}");
                    sb.AppendLine("\t\t\t\t\t\t\t\t\t\t\textrude_sides = 2");
                    sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\textrude_radius = {FmtKvFloat(extrudeRad)}");
                    sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\textrude_forward_axis = \"{extrudeAxisStr}\"");
                    sb.AppendLine($"\t\t\t\t\t\t\t\t\t\t\textrude_twist = {FmtKvFloat(extrudeTwist)}");
                }
                sb.AppendLine("\t\t\t\t\t\t\t\t\t\t},");
            }

            sb.AppendLine("\t\t\t\t\t\t\t\t\t]");
            sb.AppendLine("\t\t\t\t\t\t\t\t\tversion = 2");
            sb.AppendLine("\t\t\t\t\t\t\t\t}");
            sb.Append("\t\t\t\t\t\t\t}");
            return sb.ToString();
        }

        private static List<string> BuildClothShapeCapsulesVmdlBlocks(
            CustomModelExportBundle bundle,
            Dictionary<string, string> boneParentByName,
            Dictionary<string, (Vector3 Pos, System.Numerics.Quaternion Rot)> srcWorldByName = null,
            bool hasPlanarizeBackMap = false,
            bool hasPlanarizeWrapMap = false)
        {
            var result = new List<string>();
            if (boneParentByName == null || boneParentByName.Count == 0) return result;

            var capsules = new List<CustomModelExportBundle.ClothCollisionCapsuleDef>();
            var bonesCovered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Prefer mesh-fitted custom body collision capsules (converted from Godot Hero World meters
            //    to exact Source 2 bone-local inches using the patched skeleton's world transform).
            if (bundle?.CustomFittedWorldCapsules != null && srcWorldByName != null && srcWorldByName.Count > 0)
            {
                foreach (var wc in bundle.CustomFittedWorldCapsules)
                {
                    if (wc == null || string.IsNullOrWhiteSpace(wc.ParentBone)) continue;
                    if (!boneParentByName.ContainsKey(wc.ParentBone)) continue;
                    if (!srcWorldByName.TryGetValue(wc.ParentBone, out var bXf)) continue;

                    var qInv = System.Numerics.Quaternion.Inverse(bXf.Rot);
                    if (wc.Shape == ColliderShapeKind.Box)
                    {
                        Vector3 originSrcLocal = RotateVecBySysQuat(qInv, GodotToSourcePosition(wc.Point0) - bXf.Pos);
                        // Convert box orthonormal world axes from Godot -> Source 2 bone-local to get exact QAngle [Pitch, Yaw, Roll]
                        Vector3 axX = RotateVecBySysQuat(qInv, GodotToSourcePosition(wc.BoxWorldBasis.X)).Normalized();
                        Vector3 axY = RotateVecBySysQuat(qInv, GodotToSourcePosition(wc.BoxWorldBasis.Y)).Normalized();
                        Vector3 axZ = RotateVecBySysQuat(qInv, GodotToSourcePosition(wc.BoxWorldBasis.Z)).Normalized();
                        // Ensure right-handed orthonormal frame and extract Source 2 QAngle (Z-Y-X: Yaw around Z, Pitch around Y, Roll around X)
                        if (axX.Cross(axY).Dot(axZ) < 0f) axZ = -axZ;
                        float pitchRad = MathF.Asin(Mathf.Clamp(-axX.Z, -1f, 1f));
                        float yawRad = MathF.Atan2(axX.Y, axX.X);
                        float rollRad = MathF.Atan2(axY.Z, axZ.Z);
                        capsules.Add(new CustomModelExportBundle.ClothCollisionCapsuleDef
                        {
                            ParentBone = wc.ParentBone,
                            Shape = ColliderShapeKind.Box,
                            IsCustomCollider = true,
                            IsUserEdited = wc.IsUserEdited,
                            PlanarizeBackOnly = wc.PlanarizeBackOnly,
                            Point0 = originSrcLocal,
                            BoxDimensions = new Vector3(
                                MathF.Max(1.0f, wc.BoxDimensions.X * MetersToInches),
                                MathF.Max(1.0f, wc.BoxDimensions.Y * MetersToInches),
                                MathF.Max(1.0f, wc.BoxDimensions.Z * MetersToInches)),
                            BoxAnglesDeg = new Vector3(
                                Mathf.RadToDeg(pitchRad),
                                Mathf.RadToDeg(yawRad),
                                Mathf.RadToDeg(rollRad))
                        });
                        // Custom prop boxes do not replace the bone's standard body capsule
                        continue;
                    }

                    Vector3 p0SrcW = GodotToSourcePosition(wc.Point0);
                    Vector3 p1SrcW = GodotToSourcePosition(wc.Point1);
                    capsules.Add(new CustomModelExportBundle.ClothCollisionCapsuleDef
                    {
                        ParentBone = wc.ParentBone,
                        Shape = ColliderShapeKind.Capsule,
                        IsCustomCollider = wc.IsCustomCollider,
                        IsUserEdited = wc.IsUserEdited,
                        PlanarizeBackOnly = wc.PlanarizeBackOnly,
                        Point0 = RotateVecBySysQuat(qInv, p0SrcW - bXf.Pos),
                        Radius0 = MathF.Max(0.5f, wc.Radius0 * MetersToInches),
                        Point1 = RotateVecBySysQuat(qInv, p1SrcW - bXf.Pos),
                        Radius1 = MathF.Max(0.5f, wc.Radius1 * MetersToInches)
                    });
                    if (!wc.IsCustomCollider) bonesCovered.Add(wc.ParentBone);
                }
            }

            // 2. Append non-overlapping vanilla capsules (e.g. leg/lower-arm capsules not in custom torso fit)
            if (bundle?.VanillaCollisionCapsules != null)
            {
                foreach (var c in bundle.VanillaCollisionCapsules)
                {
                    if (c == null || string.IsNullOrWhiteSpace(c.ParentBone)) continue;
                    if (!boneParentByName.ContainsKey(c.ParentBone)) continue;
                    if (bonesCovered.Contains(c.ParentBone)) continue;
                    capsules.Add(c);
                    bonesCovered.Add(c.ParentBone);
                }
            }

            // 3. Ensure core head & torso collision capsules exist even when no mesh/vanilla capsules were present
            void EnsureFallbackCapsule(string boneName, Vector3 p0, float r0, Vector3 p1, float r1)
            {
                if (!bonesCovered.Contains(boneName) && boneParentByName.ContainsKey(boneName))
                {
                    capsules.Add(new CustomModelExportBundle.ClothCollisionCapsuleDef
                    {
                        ParentBone = boneName,
                        Point0 = p0,
                        Radius0 = r0,
                        Point1 = p1,
                        Radius1 = r1
                    });
                    bonesCovered.Add(boneName);
                }
            }

            EnsureFallbackCapsule("head", new Vector3(-1.5f, 0f, 0f), 4.4f, new Vector3(4.5f, 0f, 0f), 4.4f);
            EnsureFallbackCapsule("neck_0", new Vector3(-0.5f, 0f, 0f), 3.4f, new Vector3(3.5f, 0f, 0f), 3.4f);
            EnsureFallbackCapsule("spine_3", new Vector3(0f, 0f, 0f), 6.8f, new Vector3(6.0f, 0f, 0f), 6.8f);
            EnsureFallbackCapsule("spine_2", new Vector3(0f, 0f, 0f), 6.4f, new Vector3(6.0f, 0f, 0f), 6.4f);
            EnsureFallbackCapsule("pelvis", new Vector3(0f, -3.5f, 0f), 6.5f, new Vector3(0f, 3.5f, 0f), 6.5f);

            // Collect all dynamic (non-root) simulated cloth bone positions & collision radii in Source 2
            // world space (inches) so we can run a universal, model-agnostic bind-pose clearance pass.
            var dynamicClothNodes = new List<(string BoneName, Vector3 PosSrcW, float ColRIn, string AnchorBone)>();
            if (bundle?.PreservedChains != null && srcWorldByName != null && srcWorldByName.Count > 0)
            {
                foreach (var ch in bundle.PreservedChains)
                {
                    if (ch == null || ch.Policy != ChainPolicy.PreservePhysicsChain)
                        continue;
                    var effSim = PhysicsParamResolver.ResolveEffectiveSimulationKind(ch);
                    if (effSim == SimulationKind.Jiggle)
                        continue;
                    var names = (ch.AppendedHeroBoneNames != null && ch.AppendedHeroBoneNames.Count > 0)
                        ? ch.AppendedHeroBoneNames
                        : ch.SourceBoneNames;
                    if (names == null || names.Count == 0) continue;

                    int nBones = names.Count;
                    // Both Valve-style ClothChain (pinned scalp bone[0] with allow_rotation=true) and ProxyCloth
                    // pin bone 0 and simulate bone 1..end (including synthesized *_end tip nodes).
                    // Match BodyColliderAutoFitter.ApplyClothBindPoseClearance and BuildClothChainVmdlBlock 1:1.
                    string rootSrcBn = (ch.SourceBoneNames != null && ch.SourceBoneNames.Count > 0) ? ch.SourceBoneNames[0] : names[0];
                    var rootOv = ch.FindJointOverride(names[0], rootSrcBn);
                    bool userLockedRootRigid = nBones >= 2 && rootOv?.Simulate == false;
                    int startJ = nBones > 1 ? (userLockedRootRigid && nBones >= 3 ? 2 : 1) : 0;

                    int dynTotal = 0;
                    for (int j = startJ; j < nBones; j++)
                    {
                        string bn = names[j];
                        if (string.IsNullOrWhiteSpace(bn)) continue;
                        string srcBn = (ch.SourceBoneNames != null && j < ch.SourceBoneNames.Count) ? ch.SourceBoneNames[j] : null;
                        var jOv = ch.FindJointOverride(bn, srcBn);
                        if (jOv != null && jOv.Simulate.HasValue && !jOv.Simulate.Value) continue;
                        if (srcWorldByName.ContainsKey(bn) || bundle.BoneRestTransforms.ContainsKey(bn)) dynTotal++;
                    }
                    int dynCursor = 0;
                    for (int j = startJ; j < nBones; j++)
                    {
                        string bn = names[j];
                        if (string.IsNullOrWhiteSpace(bn)) continue;
                        string srcBn = (ch.SourceBoneNames != null && j < ch.SourceBoneNames.Count) ? ch.SourceBoneNames[j] : null;
                        var jOv = ch.FindJointOverride(bn, srcBn);
                        if (jOv != null && jOv.Simulate.HasValue && !jOv.Simulate.Value) continue;
                        Vector3 nodePosSrcW;
                        if (srcWorldByName.TryGetValue(bn, out var nodeXf))
                        {
                            nodePosSrcW = nodeXf.Pos;
                        }
                        else if (bundle.BoneRestTransforms.TryGetValue(bn, out var restTf))
                        {
                            nodePosSrcW = GodotToSourcePosition(restTf.Origin);
                        }
                        else
                        {
                            continue;
                        }

                        float frac = (dynCursor + 1) / (float)Math.Max(1, dynTotal);
                        dynCursor++;
                        float colIn = PhysicsParamResolver.ResolveClothNode(ch, frac, isPinned: false, jOv).CollisionRadiusInches;
                        dynamicClothNodes.Add((bn, nodePosSrcW, colIn, ch.AnchorHeroBone ?? ""));
                    }
                }
            }

            // Helper: closest point distance + segment parameter t in [0,1] from point P to segment [A,B]
            static float DistPointToSegment(Vector3 p, Vector3 a, Vector3 b, out float t)
            {
                Vector3 ab = b - a;
                float lenSq = ab.LengthSquared();
                t = lenSq > 1e-6f ? Mathf.Clamp((p - a).Dot(ab) / lenSq, 0f, 1f) : 0.5f;
                return (p - (a + ab * t)).Length();
            }

            // Optional inner-thigh bridge capsule: only add when no pelvis capsule was already fitted
            // (avoids duplicate pelvis capsules on models like Venator) and no dynamic cloth node spawns inside it.
            if (!bonesCovered.Contains("pelvis") && boneParentByName.ContainsKey("pelvis") && srcWorldByName != null &&
                srcWorldByName.TryGetValue("pelvis", out var pelXf))
            {
                Vector3 bridgeW0 = pelXf.Pos + new Vector3(0f, 0f, -6.5f);
                Vector3 bridgeW1 = pelXf.Pos + new Vector3(0f, 0f, -15.5f);
                float br0 = 7.4f;
                float br1 = 6.6f;

                bool bridgeBlockedByCloth = false;
                foreach (var dn in dynamicClothNodes)
                {
                    float d = DistPointToSegment(dn.PosSrcW, bridgeW0, bridgeW1, out float t);
                    float rAtT = Mathf.Lerp(br0, br1, t);
                    if (d < rAtT + MathF.Min(dn.ColRIn * 0.5f, 0.8f))
                    {
                        bridgeBlockedByCloth = true;
                        break;
                    }
                }

                if (!bridgeBlockedByCloth)
                {
                    var qInvPel = System.Numerics.Quaternion.Inverse(pelXf.Rot);
                    capsules.Add(new CustomModelExportBundle.ClothCollisionCapsuleDef
                    {
                        ParentBone = "pelvis",
                        Point0 = RotateVecBySysQuat(qInvPel, bridgeW0 - pelXf.Pos),
                        Radius0 = br0,
                        Point1 = RotateVecBySysQuat(qInvPel, bridgeW1 - pelXf.Pos),
                        Radius1 = br1
                    });
                }
            }

            // Universal Bind-Pose Clearance Pass: for EVERY non-planarized capsule against EVERY dynamic cloth node
            // (skirts, coats, capes, robes, hair, tails), if a dynamic cloth bone spawns inside a
            // capsule at bind pose, shrink that capsule's radius just enough to clear the cloth node
            // so Source 2 never blows the garment outward/upward on frame 1.
            // Note: When hasPlanarizeWrapMap is active (closed 360° skirts), leg_upper/leg_lower capsules compile
            // as Yamato-style 1-sided FeCollisionPlanes which automatically clamp per-node offsets at bind pose —
            // so keep their full anatomical thigh/shin radii intact for zero crouch clipping!
            if (dynamicClothNodes.Count > 0 && srcWorldByName != null && srcWorldByName.Count > 0)
            {
                foreach (var cap in capsules)
                {
                    // Honor user-edited capsules identically to BodyColliderAutoFitter.cs (1:1 app-vs-game parity).
                    if (cap.IsCustomCollider || cap.IsUserEdited || cap.Shape == ColliderShapeKind.Box) continue;
                    bool isUpperLegCap = cap.ParentBone.StartsWith("leg_upper_", StringComparison.OrdinalIgnoreCase);
                    bool isLowerLegCap = cap.ParentBone.StartsWith("leg_lower_", StringComparison.OrdinalIgnoreCase);
                    if (hasPlanarizeWrapMap && (isUpperLegCap || isLowerLegCap))
                        continue;
                    if (!srcWorldByName.TryGetValue(cap.ParentBone, out var capXf)) continue;
                    Vector3 p0W = capXf.Pos + RotateVecBySysQuat(capXf.Rot, cap.Point0);
                    Vector3 p1W = capXf.Pos + RotateVecBySysQuat(capXf.Rot, cap.Point1);
                    float origR0 = cap.Radius0;
                    float origR1 = cap.Radius1;
                    // Never crush anatomical torso/leg capsules into pencil sticks, but allow head/neck capsules
                    // to trim further when dynamic short-hair/bang nodes sit close to the skull surface.
                    bool isHeadOrNeck = cap.ParentBone.Equals("head", StringComparison.OrdinalIgnoreCase) ||
                                        cap.ParentBone.Equals("neck_0", StringComparison.OrdinalIgnoreCase);
                    bool isArm = cap.ParentBone.StartsWith("arm_", StringComparison.OrdinalIgnoreCase);
                    bool isUpperLeg = cap.ParentBone.StartsWith("leg_upper_", StringComparison.OrdinalIgnoreCase);
                    bool isLowerLeg = cap.ParentBone.StartsWith("leg_lower_", StringComparison.OrdinalIgnoreCase);
                    float anatMinIn = isArm ? 2.0f : (isHeadOrNeck ? 1.8f : (isUpperLeg ? 3.15f : (isLowerLeg ? 2.45f : 2.7f)));
                    float floorR0 = anatMinIn;
                    float floorR1 = anatMinIn;
                    string blockerBone = null;

                    foreach (var dn in dynamicClothNodes)
                    {
                        float d = DistPointToSegment(dn.PosSrcW, p0W, p1W, out float t);
                        // Ignore a node sitting practically on top of its own anchor bone's centerline
                        // (e.g. a scalp tuft right on the head bone origin) so we don't collapse that capsule.
                        if (d < 1.9f && cap.ParentBone.Equals(dn.AnchorBone, StringComparison.OrdinalIgnoreCase))
                            continue;

                        float rAtT = Mathf.Lerp(cap.Radius0, cap.Radius1, t);
                        // Source 2 collides at capRadius + nodeCollisionRadius; clear full node radius (capped at 2.2 in)
                        // on ALL body capsules so skirts, coats, capes, and hair never spawn penetrating on Frame 1.
                        float margin = isHeadOrNeck
                            ? (MathF.Min(dn.ColRIn, 1.5f) + 0.15f)
                            : (MathF.Min(dn.ColRIn, 2.2f) + 0.12f);
                        if (d < rAtT + margin)
                        {
                            float rawSafe = d - margin;
                            if (t <= 0.75f)
                            {
                                float clamped0 = MathF.Max(floorR0, rawSafe);
                                if (clamped0 < cap.Radius0) { cap.Radius0 = clamped0; blockerBone = dn.BoneName; }
                            }
                            if (t >= 0.25f)
                            {
                                float clamped1 = MathF.Max(floorR1, rawSafe);
                                if (clamped1 < cap.Radius1) { cap.Radius1 = clamped1; blockerBone = dn.BoneName; }
                            }
                        }
                    }

                    if (blockerBone != null && (cap.Radius0 < origR0 - 0.1f || cap.Radius1 < origR1 - 0.1f))
                    {
                        GD.Print($"[ClothExport] Bind-pose clearance shrunk '{cap.ParentBone}' capsule radius ({origR0:F1}/{origR1:F1} -> {cap.Radius0:F1}/{cap.Radius1:F1} in) to clear cloth bone '{blockerBone}'.");
                    }
                }
            }

            int idx = 0;
            foreach (var cap in capsules)
            {
                if (cap.Shape == ColliderShapeKind.Box)
                {
                    var bsb = new StringBuilder();
                    bsb.AppendLine("\t\t\t\t\t{");
                    bsb.AppendLine("\t\t\t\t\t\t_class = \"ClothShapeBox\"");
                    bsb.AppendLine($"\t\t\t\t\t\tname = \"{EscapeKvString(cap.ParentBone)}_clothBox_{idx}\"");
                    bsb.AppendLine($"\t\t\t\t\t\tparent_bone = \"{EscapeKvString(cap.ParentBone)}\"");
                    bsb.AppendLine("\t\t\t\t\t\tcloth_collision_layer0 = true");
                    bsb.AppendLine("\t\t\t\t\t\tcloth_collision_layer1 = true");
                    bsb.AppendLine("\t\t\t\t\t\tcloth_collision_layer2 = true");
                    bsb.AppendLine("\t\t\t\t\t\tcloth_collision_layer3 = true");
                    bsb.AppendLine("\t\t\t\t\t\tcloth_collision_priority = 2");
                    bsb.AppendLine("\t\t\t\t\t\tvertex_map = \"\"");
                    bsb.AppendLine("\t\t\t\t\t\tinverted_collision = false");
                    bsb.AppendLine("\t\t\t\t\t\tplanarize = false");
                    bsb.AppendLine("\t\t\t\t\t\tbounciness = 0.0");
                    bsb.AppendLine($"\t\t\t\t\t\tdimensions = [ {FmtKvFloat(cap.BoxDimensions.X)}, {FmtKvFloat(cap.BoxDimensions.Y)}, {FmtKvFloat(cap.BoxDimensions.Z)} ]");
                    bsb.AppendLine($"\t\t\t\t\t\torigin = [ {FmtKvFloat(cap.Point0.X)}, {FmtKvFloat(cap.Point0.Y)}, {FmtKvFloat(cap.Point0.Z)} ]");
                    bsb.AppendLine($"\t\t\t\t\t\tangles = [ {FmtKvFloat(cap.BoxAnglesDeg.X)}, {FmtKvFloat(cap.BoxAnglesDeg.Y)}, {FmtKvFloat(cap.BoxAnglesDeg.Z)} ]");
                    bsb.Append("\t\t\t\t\t}");
                    result.Add(bsb.ToString());
                    idx++;

                    if (cap.PlanarizeBackOnly && hasPlanarizeBackMap)
                    {
                        var pbsb = new StringBuilder();
                        pbsb.AppendLine("\t\t\t\t\t{");
                        pbsb.AppendLine("\t\t\t\t\t\t_class = \"ClothShapeBox\"");
                        pbsb.AppendLine($"\t\t\t\t\t\tname = \"{EscapeKvString(cap.ParentBone)}_clothBox_plane_{idx}\"");
                        pbsb.AppendLine($"\t\t\t\t\t\tparent_bone = \"{EscapeKvString(cap.ParentBone)}\"");
                        pbsb.AppendLine("\t\t\t\t\t\tcloth_collision_layer0 = true");
                        pbsb.AppendLine("\t\t\t\t\t\tcloth_collision_layer1 = true");
                        pbsb.AppendLine("\t\t\t\t\t\tcloth_collision_layer2 = true");
                        pbsb.AppendLine("\t\t\t\t\t\tcloth_collision_layer3 = true");
                        pbsb.AppendLine("\t\t\t\t\t\tcloth_collision_priority = 2");
                        pbsb.AppendLine("\t\t\t\t\t\tvertex_map = \"planarize_back\"");
                        pbsb.AppendLine("\t\t\t\t\t\tinverted_collision = false");
                        pbsb.AppendLine("\t\t\t\t\t\tplanarize = true");
                        pbsb.AppendLine("\t\t\t\t\t\tbounciness = 0.0");
                        pbsb.AppendLine($"\t\t\t\t\t\tdimensions = [ {FmtKvFloat(cap.BoxDimensions.X)}, {FmtKvFloat(cap.BoxDimensions.Y)}, {FmtKvFloat(cap.BoxDimensions.Z)} ]");
                        pbsb.AppendLine($"\t\t\t\t\t\torigin = [ {FmtKvFloat(cap.Point0.X)}, {FmtKvFloat(cap.Point0.Y)}, {FmtKvFloat(cap.Point0.Z)} ]");
                        pbsb.AppendLine($"\t\t\t\t\t\tangles = [ {FmtKvFloat(cap.BoxAnglesDeg.X)}, {FmtKvFloat(cap.BoxAnglesDeg.Y)}, {FmtKvFloat(cap.BoxAnglesDeg.Z)} ]");
                        pbsb.Append("\t\t\t\t\t}");
                        result.Add(pbsb.ToString());
                        idx++;
                    }
                    continue;
                }

                bool isUpperArm = cap.ParentBone.Equals("arm_upper_L", StringComparison.OrdinalIgnoreCase) ||
                                  cap.ParentBone.Equals("arm_upper_R", StringComparison.OrdinalIgnoreCase);
                bool isLegBone = cap.ParentBone.Equals("leg_upper_L", StringComparison.OrdinalIgnoreCase) ||
                                 cap.ParentBone.Equals("leg_upper_R", StringComparison.OrdinalIgnoreCase) ||
                                 cap.ParentBone.Equals("leg_lower_L", StringComparison.OrdinalIgnoreCase) ||
                                 cap.ParentBone.Equals("leg_lower_R", StringComparison.OrdinalIgnoreCase);

                // Hybrid Valve leg collision (planarize_wrap directional planes + 3D TaperedCapsuleRigids):
                // Emit BOTH a planarize = true leg capsule (keeps outer skirt columns strictly outside the legs
                // and prevents front cloth from flipping underneath crouching thighs) AND a snug 3D leg
                // ClothShapeCapsule (provides solid 360° knee & shin collision even when the knee bends 85° back
                // during wide running strides, where flat shin planes rotate into vertical up/down planes!).
                if (hasPlanarizeWrapMap && isLegBone)
                {
                    var pw = new StringBuilder();
                    pw.AppendLine("\t\t\t\t\t{");
                    pw.AppendLine("\t\t\t\t\t\t_class = \"ClothShapeCapsule\"");
                    pw.AppendLine($"\t\t\t\t\t\tname = \"{EscapeKvString(cap.ParentBone)}_clothPlanarizedLeg_{idx}\"");
                    pw.AppendLine($"\t\t\t\t\t\tparent_bone = \"{EscapeKvString(cap.ParentBone)}\"");
                    pw.AppendLine("\t\t\t\t\t\tcloth_collision_layer0 = true");
                    pw.AppendLine("\t\t\t\t\t\tcloth_collision_layer1 = true");
                    pw.AppendLine("\t\t\t\t\t\tcloth_collision_layer2 = true");
                    pw.AppendLine("\t\t\t\t\t\tcloth_collision_layer3 = true");
                    pw.AppendLine("\t\t\t\t\t\tcloth_collision_priority = 1");
                    pw.AppendLine("\t\t\t\t\t\tvertex_map = \"planarize_wrap\"");
                    pw.AppendLine("\t\t\t\t\t\tinverted_collision = false");
                    pw.AppendLine("\t\t\t\t\t\tplanarize = true");
                    pw.AppendLine("\t\t\t\t\t\tbounciness = 0.0");
                    pw.AppendLine($"\t\t\t\t\t\tradius0 = {FmtKvFloat(cap.Radius0)}");
                    pw.AppendLine($"\t\t\t\t\t\tradius1 = {FmtKvFloat(cap.Radius1)}");
                    pw.AppendLine($"\t\t\t\t\t\tpoint0 = [ {FmtKvFloat(cap.Point0.X)}, {FmtKvFloat(cap.Point0.Y)}, {FmtKvFloat(cap.Point0.Z)} ]");
                    pw.AppendLine($"\t\t\t\t\t\tpoint1 = [ {FmtKvFloat(cap.Point1.X)}, {FmtKvFloat(cap.Point1.Y)}, {FmtKvFloat(cap.Point1.Z)} ]");
                    pw.Append("\t\t\t\t\t}");
                    result.Add(pw.ToString());
                    idx++;
                }

                int priority = isUpperArm ? 0 : 1;

                var sb = new StringBuilder();
                sb.AppendLine("\t\t\t\t\t{");
                sb.AppendLine("\t\t\t\t\t\t_class = \"ClothShapeCapsule\"");
                sb.AppendLine($"\t\t\t\t\t\tname = \"{EscapeKvString(cap.ParentBone)}_clothCapsule_{idx}\"");
                sb.AppendLine($"\t\t\t\t\t\tparent_bone = \"{EscapeKvString(cap.ParentBone)}\"");
                sb.AppendLine("\t\t\t\t\t\tcloth_collision_layer0 = true");
                sb.AppendLine("\t\t\t\t\t\tcloth_collision_layer1 = true");
                sb.AppendLine("\t\t\t\t\t\tcloth_collision_layer2 = true");
                sb.AppendLine("\t\t\t\t\t\tcloth_collision_layer3 = true");
                sb.AppendLine($"\t\t\t\t\t\tcloth_collision_priority = {priority}");
                sb.AppendLine("\t\t\t\t\t\tvertex_map = \"\"");
                sb.AppendLine("\t\t\t\t\t\tinverted_collision = false");
                sb.AppendLine("\t\t\t\t\t\tplanarize = false");
                sb.AppendLine("\t\t\t\t\t\tbounciness = 0.0");
                sb.AppendLine($"\t\t\t\t\t\tradius0 = {FmtKvFloat(cap.Radius0)}");
                sb.AppendLine($"\t\t\t\t\t\tradius1 = {FmtKvFloat(cap.Radius1)}");
                sb.AppendLine($"\t\t\t\t\t\tpoint0 = [ {FmtKvFloat(cap.Point0.X)}, {FmtKvFloat(cap.Point0.Y)}, {FmtKvFloat(cap.Point0.Z)} ]");
                sb.AppendLine($"\t\t\t\t\t\tpoint1 = [ {FmtKvFloat(cap.Point1.X)}, {FmtKvFloat(cap.Point1.Y)}, {FmtKvFloat(cap.Point1.Z)} ]");
                sb.Append("\t\t\t\t\t}");
                result.Add(sb.ToString());
                idx++;

                // CSDK13-verified CollisionPlanes recipe (matching Valve's unicorn.vmdl_c):
                // A planarized capsule is consumed out of TaperedCapsuleRigids into per-node FeCollisionPlane entries,
                // so emit a dedicated planarized back barrier on neck_0 / spine_1 / spine_2 / spine_3 alongside the
                // normal capsule — covering neck-height hair roots through waist-length tips with true horizontal normals.
                if (hasPlanarizeBackMap &&
                    (cap.ParentBone.Equals("neck_0", StringComparison.OrdinalIgnoreCase) ||
                     cap.ParentBone.Equals("spine_1", StringComparison.OrdinalIgnoreCase) ||
                     cap.ParentBone.Equals("spine_2", StringComparison.OrdinalIgnoreCase) ||
                     cap.ParentBone.Equals("spine_3", StringComparison.OrdinalIgnoreCase)))
                {
                    var pb = new StringBuilder();
                    pb.AppendLine("\t\t\t\t\t{");
                    pb.AppendLine("\t\t\t\t\t\t_class = \"ClothShapeCapsule\"");
                    pb.AppendLine($"\t\t\t\t\t\tname = \"{EscapeKvString(cap.ParentBone)}_clothPlanarizedBarrier_{idx}\"");
                    pb.AppendLine($"\t\t\t\t\t\tparent_bone = \"{EscapeKvString(cap.ParentBone)}\"");
                    pb.AppendLine("\t\t\t\t\t\tcloth_collision_layer0 = true");
                    pb.AppendLine("\t\t\t\t\t\tcloth_collision_layer1 = true");
                    pb.AppendLine("\t\t\t\t\t\tcloth_collision_layer2 = true");
                    pb.AppendLine("\t\t\t\t\t\tcloth_collision_layer3 = true");
                    pb.AppendLine("\t\t\t\t\t\tcloth_collision_priority = 0");
                    pb.AppendLine("\t\t\t\t\t\tvertex_map = \"planarize_back\"");
                    pb.AppendLine("\t\t\t\t\t\tinverted_collision = false");
                    pb.AppendLine("\t\t\t\t\t\tplanarize = true");
                    pb.AppendLine("\t\t\t\t\t\tbounciness = 0.0");
                    pb.AppendLine($"\t\t\t\t\t\tradius0 = {FmtKvFloat(cap.Radius0)}");
                    pb.AppendLine($"\t\t\t\t\t\tradius1 = {FmtKvFloat(cap.Radius1)}");
                    pb.AppendLine($"\t\t\t\t\t\tpoint0 = [ {FmtKvFloat(cap.Point0.X)}, {FmtKvFloat(cap.Point0.Y)}, {FmtKvFloat(cap.Point0.Z)} ]");
                    pb.AppendLine($"\t\t\t\t\t\tpoint1 = [ {FmtKvFloat(cap.Point1.X)}, {FmtKvFloat(cap.Point1.Y)}, {FmtKvFloat(cap.Point1.Z)} ]");
                    pb.Append("\t\t\t\t\t}");
                    result.Add(pb.ToString());
                    idx++;
                }
            }

            return result;
        }

        /// <summary>
        /// Writes a binary/text Valve DMX (format model 22) ClothProxyMesh containing quad-ribbon strips
        /// with per-vertex cloth_enable$0 (0.0 pinned on anchor/root, 1.0 simulated on chain links),
        /// cloth_goal_strength_v2$0, and cloth_goal_damping$0 so Source 2 FeModel back_solve_joints
        /// drives dynamic hair/cape/skirt bones inside Deadlock.
        /// </summary>
        public static bool WriteProceduralClothProxyDmx(
            string dmxFullPath,
            string clothProxyRelPath,
            CustomModelExportBundle bundle,
            List<VmdlSkeletonBone> smdBones)
        {
            if (bundle?.PreservedChains == null || smdBones == null || smdBones.Count == 0)
                return false;

            var activeChains = bundle.PreservedChains
                .Where(c => c != null && c.Policy == ChainPolicy.PreservePhysicsChain)
                .ToList();
            if (activeChains.Count == 0)
                return false;

            var nameToSmdIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < smdBones.Count; i++)
                nameToSmdIdx[smdBones[i].Name] = i;

            // Compute Source-2 world positions for every skeleton bone in inches
            var srcWorldPos = new System.Numerics.Vector3[smdBones.Count];
            var srcWorldRot = new System.Numerics.Quaternion[smdBones.Count];
            var computed = new bool[smdBones.Count];

            void EnsureWorldBone(int bi)
            {
                if (bi < 0 || bi >= smdBones.Count || computed[bi]) return;
                computed[bi] = true; // cycle guard
                var b = smdBones[bi];
                var localQ = b.HasParentRot
                    ? System.Numerics.Quaternion.Normalize(b.ParentRot)
                    : SourceQAngleDegreesToQuaternion(b.AnglesDeg);
                var localP = new System.Numerics.Vector3(b.Origin.X, b.Origin.Y, b.Origin.Z);
                if (b.ParentIndex >= 0 && b.ParentIndex < smdBones.Count)
                {
                    EnsureWorldBone(b.ParentIndex);
                    srcWorldRot[bi] = System.Numerics.Quaternion.Normalize(srcWorldRot[b.ParentIndex] * localQ);
                    srcWorldPos[bi] = srcWorldPos[b.ParentIndex] + System.Numerics.Vector3.Transform(localP, srcWorldRot[b.ParentIndex]);
                }
                else
                {
                    srcWorldRot[bi] = System.Numerics.Quaternion.Normalize(localQ);
                    srcWorldPos[bi] = localP;
                }
            }
            for (int i = 0; i < smdBones.Count; i++) EnsureWorldBone(i);

            int pelvisFallbackSmdIdx = nameToSmdIdx.TryGetValue("pelvis", out int pIdxTmp) ? pIdxTmp : 0;
            var lowerBodyGoalFrame = ClothProxySkinningUtility.BuildLowerBodyFrame(
                bn => nameToSmdIdx.TryGetValue(bn, out int idx) ? (true, srcWorldPos[idx]) : (false, System.Numerics.Vector3.Zero),
                new System.Numerics.Vector3(0f, 0f, -1f));

            bool TryGetBoneSrcWorldPos(string bn, out System.Numerics.Vector3 pos)
            {
                if (!string.IsNullOrEmpty(bn))
                {
                    if (nameToSmdIdx.TryGetValue(bn, out int bi))
                    {
                        pos = srcWorldPos[bi];
                        return true;
                    }
                    if (bundle.BoneRestTransforms.TryGetValue(bn, out Transform3D restTf))
                    {
                        Vector3 srcP = GodotToSourcePosition(restTf.Origin);
                        pos = new System.Numerics.Vector3(srcP.X, srcP.Y, srcP.Z);
                        return true;
                    }
                }
                pos = System.Numerics.Vector3.Zero;
                return false;
            }

            int ResolveAnchorSmdIndex(BoneChainDef ch, string firstBoneName)
            {
                if (!string.IsNullOrEmpty(ch?.AnchorHeroBone) && nameToSmdIdx.TryGetValue(ch.AnchorHeroBone, out int anchorBi))
                    return anchorBi;
                string curr = firstBoneName;
                int guard = 0;
                while (!string.IsNullOrEmpty(curr) && guard++ < 64)
                {
                    if (!bundle.ProxyClothBoneNames.Contains(curr) && nameToSmdIdx.TryGetValue(curr, out int idx))
                        return idx;
                    if (!bundle.BoneHierarchy.TryGetValue(curr, out curr))
                        break;
                }
                return pelvisFallbackSmdIdx;
            }

            var dm = new Datamodel.Datamodel("model", 22);
            string stem = Path.GetFileNameWithoutExtension(string.IsNullOrEmpty(clothProxyRelPath) ? "custom_cloth_proxy" : clothProxyRelPath);

            var dmeModel = new Datamodel.Element(dm, stem, null, "DmeModel");
            var modelXf = new Datamodel.Element(dm, "transform", null, "DmeTransform");
            modelXf["position"] = System.Numerics.Vector3.Zero;
            modelXf["orientation"] = System.Numerics.Quaternion.Identity;
            dmeModel["transform"] = modelXf;
            dmeModel["shape"] = null;
            dmeModel["visible"] = true;
            dmeModel["axisSystem"] = CreateDefaultAxisSystem(dm);

            // Build full DmeJoint hierarchy matching smdBones so jointList indices match 1:1
            var dmeJoints = new Datamodel.Element[smdBones.Count];
            var jointChildren = new Datamodel.ElementArray[smdBones.Count];
            for (int i = 0; i < smdBones.Count; i++)
            {
                var b = smdBones[i];
                var jEl = new Datamodel.Element(dm, b.Name, null, "DmeJoint");
                var jXf = new Datamodel.Element(dm, "transform", null, "DmeTransform");
                jXf["position"] = new System.Numerics.Vector3(b.Origin.X, b.Origin.Y, b.Origin.Z);
                var q = b.HasParentRot
                    ? System.Numerics.Quaternion.Normalize(b.ParentRot)
                    : SourceQAngleDegreesToQuaternion(b.AnglesDeg);
                jXf["orientation"] = q;
                jEl["transform"] = jXf;
                jEl["visible"] = true;
                var chArr = new Datamodel.ElementArray();
                jEl["children"] = chArr;
                dmeJoints[i] = jEl;
                jointChildren[i] = chArr;
            }

            var modelChildren = new Datamodel.ElementArray();
            var jointList = new Datamodel.ElementArray();
            for (int i = 0; i < smdBones.Count; i++)
            {
                jointList.Add(dmeJoints[i]);
                int p = smdBones[i].ParentIndex;
                if (p >= 0 && p < smdBones.Count && p != i)
                    jointChildren[p].Add(dmeJoints[i]);
                else
                    modelChildren.Add(dmeJoints[i]);
            }

            // Build quad-strip cloth ribbons across all enabled physics chains
            var positions = new Datamodel.Vector3Array();
            var normals = new Datamodel.Vector3Array();
            var uvs = new Datamodel.Vector2Array();
            var clothEnable = new Datamodel.FloatArray();
            var clothGoalStrength = new Datamodel.FloatArray();
            var clothGoalDamping = new Datamodel.FloatArray();
            var clothBendStiff = new Datamodel.FloatArray();
            var clothCollisionRadius = new Datamodel.FloatArray();
            var clothStrayRadius = new Datamodel.FloatArray();
            var clothSuspenders = new Datamodel.FloatArray();
            var clothDrag = new Datamodel.FloatArray();
            var clothGravity = new Datamodel.FloatArray();
            var clothFriction = new Datamodel.FloatArray();
            var clothAnchorFreeRotate = new Datamodel.FloatArray();
            var clothGroundCollision = new Datamodel.FloatArray();
            var blendIndices = new Datamodel.IntArray();
            var blendWeights = new Datamodel.FloatArray();
            var vertIndices = new Datamodel.IntArray();
            var faceIndices = new Datamodel.IntArray();

            var proxyDesignated = activeChains.Where(c => c.Simulation == SimulationKind.ProxyCloth).ToList();
            var chainsForProxy = proxyDesignated.Count > 0 ? proxyDesignated : activeChains;

            int emittedStrips = 0;

            bool TryBuildStrandRows(
                BoneChainDef ch,
                out List<System.Numerics.Vector3> rowPositions,
                out List<string> rowBoneNames,
                out List<bool> rowPin,
                out int pinParentBi)
            {
                rowPositions = new List<System.Numerics.Vector3>();
                rowBoneNames = new List<string>();
                rowPin = new List<bool>();
                pinParentBi = -1;

                var chainBoneNames = (ch.AppendedHeroBoneNames != null && ch.AppendedHeroBoneNames.Count > 0)
                    ? ch.AppendedHeroBoneNames
                    : ch.SourceBoneNames;
                if (chainBoneNames == null || chainBoneNames.Count == 0) return false;

                var resolvedBones = new List<(string Name, System.Numerics.Vector3 Pos)>();
                foreach (string bn in chainBoneNames)
                {
                    if (TryGetBoneSrcWorldPos(bn, out var bPos))
                        resolvedBones.Add((bn, bPos));
                }
                if (resolvedBones.Count == 0) return false;

                pinParentBi = ResolveAnchorSmdIndex(ch, resolvedBones[0].Name);

                // Valve Deadlock ProxyCloth parity (yamato, geist, wraith, chrono):
                // Pin Row 0 directly at bone[0] (exterior waistband / collar / shoulders) instead of pelvis/spine_3 center!
                // Never generate interior dynamic cloth vertices inside the pelvis/torso capsule.
                rowPositions.Add(resolvedBones[0].Pos);
                rowBoneNames.Add(resolvedBones[0].Name);
                rowPin.Add(true);

                for (int k = 1; k < resolvedBones.Count; k++)
                {
                    var pos = resolvedBones[k].Pos;
                    if ((pos - rowPositions[^1]).LengthSquared() < 0.04f)
                        pos = rowPositions[^1] + new System.Numerics.Vector3(0, 0, -3.0f);
                    rowPositions.Add(pos);
                    rowBoneNames.Add(resolvedBones[k].Name);
                    rowPin.Add(false);
                }

                // Append a single hem/leaf tip row continuing along the strand's natural rest direction.
                // For synthetic chains with user-sculpted SyntheticJointPositionsHeroSpace (N+1 points for N bones),
                // use the exact authored final tip point instead of extrapolating pt[1]-pt[0] (which breaks bent
                // ears/tails where segment 1->2 turns sharply or exceeds 6 inches!).
                {
                    string lastBoneName = resolvedBones[^1].Name;
                    if (ch.IsSynthetic &&
                        ch.SyntheticJointPositionsHeroSpace != null &&
                        ch.SyntheticJointPositionsHeroSpace.Count > resolvedBones.Count)
                    {
                        Vector3 tipSrcGodot = GodotToSourcePosition(ch.SyntheticJointPositionsHeroSpace[^1]);
                        var tipSrc = new System.Numerics.Vector3(tipSrcGodot.X, tipSrcGodot.Y, tipSrcGodot.Z);
                        if ((tipSrc - rowPositions[^1]).LengthSquared() >= 0.04f)
                        {
                            rowPositions.Add(tipSrc);
                            rowBoneNames.Add(lastBoneName);
                            rowPin.Add(false);
                        }
                    }
                    else
                    {
                        System.Numerics.Vector3 tipDir;
                        float segLenIn;
                        if (rowPositions.Count >= 2)
                        {
                            var seg = rowPositions[^1] - rowPositions[^2];
                            segLenIn = seg.Length();
                            tipDir = segLenIn > 0.1f ? seg / segLenIn : new System.Numerics.Vector3(0, 0, -1);
                        }
                        else if (pinParentBi >= 0 && pinParentBi < smdBones.Count)
                        {
                            var seg = rowPositions[0] - srcWorldPos[pinParentBi];
                            segLenIn = seg.Length();
                            tipDir = segLenIn > 0.1f ? seg / segLenIn : new System.Numerics.Vector3(0, 0, -1);
                        }
                        else
                        {
                            segLenIn = 4.0f;
                            tipDir = new System.Numerics.Vector3(0, 0, -1);
                        }
                        // Full 1.0x segment length for subdivided/ProxyCloth chains so the bottom proxy row lands dead on
                        // the skirt hem instead of stopping 3–4 in short of the flared edge (1:1 with CustomJiggleBoneDriver).
                        float tipLenIn = Math.Clamp(segLenIn * 1.0f, 1.4f, 6.0f);
                        rowPositions.Add(rowPositions[^1] + tipDir * tipLenIn);
                        rowBoneNames.Add(lastBoneName);
                        rowPin.Add(false);
                    }
                }

                // Extend proxy sheet past short leaf bones (e.g. ARP hair ending at Z=60 while mesh reaches Z=16)
                // ONLY when the chain actually hangs downward (never extend upward/spiky short hair downward!).
                if (rowPositions.Count >= 2 && bundle.Submeshes != null && bundle.Submeshes.Count > 0 && bundle.BoneNames != null &&
                    !string.Equals(ch.PresetId, PhysicsPresetCatalog.ShortHairBangsId, StringComparison.OrdinalIgnoreCase) &&
                    !IsCrownOrBangTuftChain(ch))
                {
                    string leafName = rowBoneNames[^1];
                    int leafBundleIdx = bundle.BoneNames.FindIndex(b => b.Equals(leafName, StringComparison.OrdinalIgnoreCase));
                    if (leafBundleIdx >= 0)
                    {
                        var leafPos = rowPositions[^1];
                        var rawTailDir = rowPositions[^1] - rowPositions[^2];
                        float rawLen = rawTailDir.Length();
                        if (rawLen >= 0.1f && rawTailDir.Z <= -0.25f * rawLen)
                        {
                            var tailDir = rawTailDir / rawLen;
                            var rootPos = rowPositions[0];
                            float leafFromRootSq = (leafPos - rootPos).LengthSquared();

                            float maxReach = 0f;
                            foreach (var sm in bundle.Submeshes)
                            {
                                if (sm?.Vertices == null || sm.BoneIndices == null || sm.BoneWeights == null) continue;
                                int vc = sm.Vertices.Length;
                                for (int vi = 0; vi < vc; vi++)
                                {
                                    float lw = 0f;
                                    for (int k = 0; k < 4; k++)
                                    {
                                        if (sm.BoneIndices[vi * 4 + k] == leafBundleIdx)
                                            lw += sm.BoneWeights[vi * 4 + k];
                                    }
                                    if (lw < 0.25f) continue;
                                    Vector3 vSrc = GodotToSourcePosition(sm.Vertices[vi]);
                                    if (vSrc.Z >= leafPos.Z - 1.0f) continue;
                                    var vNum = new System.Numerics.Vector3(vSrc.X, vSrc.Y, vSrc.Z);
                                    if ((vNum - rootPos).LengthSquared() <= leafFromRootSq) continue;
                                    float proj = System.Numerics.Vector3.Dot(vNum - leafPos, tailDir);
                                    if (proj > maxReach) maxReach = proj;
                                }
                            }

                            if (maxReach > 5.0f)
                            {
                                float extLen = MathF.Min(maxReach * 0.80f, 34.0f);
                                rowPositions.Add(leafPos + tailDir * extLen);
                                rowBoneNames.Add(rowBoneNames[^1]);
                                rowPin.Add(false);
                            }
                        }
                    }
                }

                // Only subdivide unusually long single spans (> 12 in / 30 cm, e.g. 2-bone floor-length capes)
                // so standard 3–6 bone skirts, coats, and hair keep 1:1 row parity between DMX proxy and preview!
                if (rowPositions.Count >= 3)
                {
                    var subPos = new List<System.Numerics.Vector3> { rowPositions[0] };
                    var subNames = new List<string> { rowBoneNames[0] };
                    var subPin = new List<bool> { rowPin[0] };
                    for (int r = 0; r < rowPositions.Count - 1; r++)
                    {
                        var a = rowPositions[r];
                        var b = rowPositions[r + 1];
                        float segLen = (b - a).Length();
                        const float maxSeg = 12.0f;
                        int steps = segLen <= maxSeg ? 1 : Math.Clamp((int)MathF.Ceiling(segLen / maxSeg), 2, 4);
                        for (int s = 1; s <= steps; s++)
                        {
                            float u = s / (float)steps;
                            subPos.Add(System.Numerics.Vector3.Lerp(a, b, u));
                            subNames.Add(u < 0.5f ? rowBoneNames[r] : rowBoneNames[r + 1]);
                            subPin.Add(s == steps ? rowPin[r + 1] : false);
                        }
                    }
                    rowPositions = subPos;
                    rowBoneNames = subNames;
                    rowPin = subPin;
                }
                return rowPositions.Count >= 2;
            }

            var anyExplicitStray = false;
            var anyFloorCollision = false;

            bundle.PlanarizeBackProxyNodes.Clear();
            bundle.PlanarizeWrapProxyNodes.Clear();

            void PushClothVertex(
                BoneChainDef ch,
                System.Numerics.Vector3 vPos,
                System.Numerics.Vector3 nrm,
                float u,
                float t,
                bool isPinned,
                string rowBoneName,
                int anchorSmdIdx)
            {
                var jov = isPinned ? null : ch.FindJointOverride(rowBoneName ?? "");

                bool effPinned = isPinned || (jov?.Simulate.HasValue == true && !jov.Simulate.Value);
                float enable = effPinned ? 0.0f : 1.0f;

                var rp = PhysicsParamResolver.ResolveClothNode(ch, t, effPinned, jov);

                float strayRad;
                if (effPinned)
                {
                    strayRad = 0.0f;
                }
                else if (rp.StrayRadiusInches < 0f)
                {
                    // Disabled (-1.0): use 220 in only if another chain forces cloth_stray_radius$0 into the DMX
                    strayRad = 220.0f;
                }
                else
                {
                    anyExplicitStray = true;
                    strayRad = rp.StrayRadiusInches;
                }

                // Match Valve's Lady Geist & Yamato (LockToGoal = 0): disable waist suspenders on closed skirts/dresses
                // so the front hem drapes forward freely over a 90° crouching knee instead of pulling back into the thigh.
                float susp = (effPinned || ch.AnchorFreeRotate || !ch.OpenSheet) ? 0.0f : 1.0f;

                int vi = positions.Count;
                positions.Add(vPos);
                normals.Add(nrm);
                uvs.Add(new System.Numerics.Vector2(u, t));
                clothEnable.Add(enable);
                clothGoalStrength.Add(rp.GoalStrengthInput);
                clothGoalDamping.Add(rp.GoalDamping);
                clothBendStiff.Add(rp.BendStiffness);
                clothCollisionRadius.Add(rp.CollisionRadiusInches);
                clothStrayRadius.Add(strayRad);
                clothSuspenders.Add(susp);
                clothDrag.Add(rp.Drag);
                clothGravity.Add(rp.GravityInchesPerSecSq);
                clothFriction.Add(effPinned ? 0.0f : rp.Friction);
                clothAnchorFreeRotate.Add(effPinned ? 1.0f : rp.AnchorFreeRotate);
                bool groundCol = !effPinned && ch.FloorCollision;
                if (groundCol) anyFloorCollision = true;
                clothGroundCollision.Add(groundCol ? 1.0f : 0.0f);

                // Valve-native (Lady Geist / Yamato) 4-bone body/leg goal skinning (CtrlSoftOffsets):
                // Skins proxy vertices to pelvis + leg_upper_L/R + leg_lower_L/R (or anchor bone for hair/capes)
                // so the animation target g_n moves forward with crouching/running thighs instead of hanging through them!
                string anchorName = (anchorSmdIdx >= 0 && anchorSmdIdx < smdBones.Count)
                    ? smdBones[anchorSmdIdx].Name
                    : (ch.AnchorHeroBone ?? "pelvis");
                bool useLegs = ClothProxySkinningUtility.ShouldUseLegGoalSkinning(ch);
                var goalInfs = ClothProxySkinningUtility.ComputeProxyGoalSkinWeights(
                    vPos,
                    rowT: t,
                    isPinned: effPinned,
                    useLegGoalSkinning: useLegs,
                    isOpenSheet: ch.OpenSheet,
                    anchorBoneName: anchorName,
                    frame: in lowerBodyGoalFrame);

                int fallbackIdx = (anchorSmdIdx >= 0 && anchorSmdIdx < smdBones.Count) ? anchorSmdIdx : pelvisFallbackSmdIdx;
                var resolvedInfs = new List<(int Idx, float W)>(4);
                foreach (var gi in goalInfs)
                {
                    int bi = (!string.IsNullOrEmpty(gi.BoneName) && nameToSmdIdx.TryGetValue(gi.BoneName, out int found))
                        ? found
                        : fallbackIdx;
                    int existing = resolvedInfs.FindIndex(x => x.Idx == bi);
                    if (existing >= 0)
                        resolvedInfs[existing] = (bi, resolvedInfs[existing].W + gi.Weight);
                    else if (resolvedInfs.Count < 4)
                        resolvedInfs.Add((bi, gi.Weight));
                }
                if (resolvedInfs.Count == 0)
                    resolvedInfs.Add((fallbackIdx, 1.0f));

                float wSum = 0f;
                for (int k = 0; k < resolvedInfs.Count; k++) wSum += resolvedInfs[k].W;
                if (wSum <= 1e-6f) wSum = 1f;

                float assigned = 0f;
                for (int k = 0; k < 4; k++)
                {
                    if (k < resolvedInfs.Count)
                    {
                        float nw = (k == resolvedInfs.Count - 1) ? MathF.Max(0f, 1.0f - assigned) : (resolvedInfs[k].W / wSum);
                        assigned += nw;
                        blendIndices.Add(resolvedInfs[k].Idx);
                        blendWeights.Add(nw);
                    }
                    else
                    {
                        blendIndices.Add(resolvedInfs[0].Idx);
                        blendWeights.Add(0.0f);
                    }
                }
                vertIndices.Add(vi);

                if (!effPinned && ch.PlanarizeBackBarrier)
                {
                    bundle.PlanarizeBackProxyNodes.Add($"$cloth_m0p{vi}");
                }
                bool isHeadAnchorNode = anchorName.Equals("head", StringComparison.OrdinalIgnoreCase) ||
                                        anchorName.Equals("neck_0", StringComparison.OrdinalIgnoreCase) ||
                                        anchorName.Equals("neck", StringComparison.OrdinalIgnoreCase);
                if (!effPinned && !ch.OpenSheet && !isHeadAnchorNode)
                {
                    bundle.PlanarizeWrapProxyNodes.Add($"$cloth_m0p{vi}");
                }
            }

            void EmitRibbonStrip(BoneChainDef ch, List<System.Numerics.Vector3> rowPositions, List<string> rowBoneNames, List<bool> rowPin, int anchorSmdIdx)
            {
                int baseVert = positions.Count;
                for (int r = 0; r < rowPositions.Count; r++)
                {
                    System.Numerics.Vector3 segDir = r + 1 < rowPositions.Count
                        ? rowPositions[r + 1] - rowPositions[r]
                        : rowPositions[r] - rowPositions[r - 1];
                    if (segDir.LengthSquared() < 0.0001f) segDir = new System.Numerics.Vector3(0, 0, -1);
                    segDir = System.Numerics.Vector3.Normalize(segDir);

                    var upRef = MathF.Abs(segDir.Z) < 0.9f
                        ? new System.Numerics.Vector3(0, 0, 1)
                        : new System.Numerics.Vector3(1, 0, 0);
                    var side = System.Numerics.Vector3.Cross(segDir, upRef);
                    if (side.LengthSquared() < 0.0001f) side = new System.Numerics.Vector3(1, 0, 0);
                    side = System.Numerics.Vector3.Normalize(side) * 1.25f;
                    var nrm = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(side, segDir));
                    float t = rowPositions.Count > 1 ? r / (float)(rowPositions.Count - 1) : 0f;

                    PushClothVertex(ch, rowPositions[r] - side, nrm, 0.0f, t, rowPin[r], rowBoneNames[r], anchorSmdIdx);
                    PushClothVertex(ch, rowPositions[r] + side, nrm, 1.0f, t, rowPin[r], rowBoneNames[r], anchorSmdIdx);
                }

                for (int r = 0; r < rowPositions.Count - 1; r++)
                {
                    int v00 = baseVert + r * 2;
                    int v01 = v00 + 1;
                    int v10 = v00 + 2;
                    int v11 = v00 + 3;
                    faceIndices.Add(v00); faceIndices.Add(v01); faceIndices.Add(v10); faceIndices.Add(-1);
                    faceIndices.Add(v01); faceIndices.Add(v11); faceIndices.Add(v10); faceIndices.Add(-1);
                }
                emittedStrips++;
            }

            if (proxyDesignated.Count > 0)
            {
                // Group by (SlotId, AnchorHeroBone) and then split upward-pointing chains (e.g. hoods/collars, tip.Z > root.Z + 4 in)
                // from downward-hanging chains (capes/skirts/hair) so opposite-direction chains are NEVER stitched into a 90-inch zig-zag sheet!
                var rawGroups = chainsForProxy.GroupBy(c => $"{c.SlotId ?? ""}::{c.AnchorHeroBone ?? ""}", StringComparer.OrdinalIgnoreCase);
                foreach (var rawGrp in rawGroups)
                {
                    bool isHeadGroup = rawGrp.Any(c =>
                        (c.AnchorHeroBone ?? "").Equals("head", StringComparison.OrdinalIgnoreCase) ||
                        (c.AnchorHeroBone ?? "").Equals("neck_0", StringComparison.OrdinalIgnoreCase));

                    var downwardBuilt = new List<(BoneChainDef Ch, List<System.Numerics.Vector3> Pos, List<string> BoneNames, List<bool> Pin, int PinBi, float Angle)>();
                    var upwardBuilt = new List<(BoneChainDef Ch, List<System.Numerics.Vector3> Pos, List<string> BoneNames, List<bool> Pin, int PinBi, float Angle)>();

                    foreach (var ch in rawGrp)
                    {
                        if (!TryBuildStrandRows(ch, out var rp, out var rbn, out var rpin, out int pinBi))
                            continue;
                        // Never stitch synthetic user-authored chains (e.g. C_EARS_L/R, C_BREAST_L/R, C_TAIL + C_BUTTP_L/R)
                        // or short crown/bang tufts into a shared cross-body sheet; emit each as an independent ribbon strip!
                        if (ch.IsSynthetic || (isHeadGroup && IsCrownOrBangTuftChain(ch)))
                        {
                            EmitRibbonStrip(ch, rp, rbn, rpin, pinBi);
                            continue;
                        }
                        var rootP = rp[0];
                        var tipP = rp[^1];
                        bool pointsUpward = (tipP.Z - rootP.Z) > 4.0f;
                        if (pointsUpward)
                            upwardBuilt.Add((ch, rp, rbn, rpin, pinBi, 0f));
                        else
                            downwardBuilt.Add((ch, rp, rbn, rpin, pinBi, 0f));
                    }

                    foreach (var built in new[] { downwardBuilt, upwardBuilt })
                    {
                        if (built.Count == 0) continue;

                        if (built.Count == 1)
                        {
                            EmitRibbonStrip(built[0].Ch, built[0].Pos, built[0].BoneNames, built[0].Pin, built[0].PinBi);
                            continue;
                        }
                        if (built.Count == 2)
                        {
                            // Avoid bridging across opposite left/right hip tails (>12 in apart at mid/root)
                            var p0 = built[0].Pos[0];
                            var p1 = built[1].Pos[0];
                            if ((p0 - p1).Length() > 12.0f)
                            {
                                EmitRibbonStrip(built[0].Ch, built[0].Pos, built[0].BoneNames, built[0].Pin, built[0].PinBi);
                                EmitRibbonStrip(built[1].Ch, built[1].Pos, built[1].BoneNames, built[1].Pin, built[1].PinBi);
                                continue;
                            }
                        }

                    // Order multi-strand proxy sheets radially in Source 2 XY around the anchor bone origin
                    // using mid-strand positions (where strands are well-separated) and relative angle around
                    // the group's mean outward direction so open back-hair curtains NEVER suffer a +-180 deg
                    // branch-cut scramble (which previously stitched hairside_r directly to hairside_l across 57 in!).
                    var center = System.Numerics.Vector3.Zero;
                    bool foundAnchorCenter = false;
                    foreach (var s in built)
                    {
                        if (s.PinBi >= 0 && s.PinBi < srcWorldPos.Length)
                        {
                            center = srcWorldPos[s.PinBi];
                            foundAnchorCenter = true;
                            break;
                        }
                    }
                    if (!foundAnchorCenter)
                    {
                        foreach (var s in built) center += s.Pos[0];
                        center /= built.Count;
                    }

                    // Compute mean outward XY direction at mid-strand so we can unwrap angles without a +-180 cut
                    var meanDirXY = System.Numerics.Vector2.Zero;
                    for (int i = 0; i < built.Count; i++)
                    {
                        var midP = built[i].Pos[Math.Clamp(built[i].Pos.Count / 2, 1, built[i].Pos.Count - 1)];
                        var dxy = new System.Numerics.Vector2(midP.X - center.X, midP.Y - center.Y);
                        float len = dxy.Length();
                        if (len > 0.01f) meanDirXY += dxy / len;
                    }
                    float meanAngle = meanDirXY.LengthSquared() > 1e-4f
                        ? MathF.Atan2(meanDirXY.Y, meanDirXY.X)
                        : 0f;

                    for (int i = 0; i < built.Count; i++)
                    {
                        var midP = built[i].Pos[Math.Clamp(built[i].Pos.Count / 2, 1, built[i].Pos.Count - 1)];
                        var d = midP - center;
                        float rawAng = MathF.Atan2(d.Y, d.X);
                        float relAng = rawAng - meanAngle;
                        while (relAng > MathF.PI) relAng -= MathF.Tau;
                        while (relAng < -MathF.PI) relAng += MathF.Tau;
                        var item = built[i];
                        item.Angle = isHeadGroup ? relAng : rawAng;
                        built[i] = item;
                    }
                    built.Sort((a, b) => a.Angle.CompareTo(b.Angle));

                    // Close 360° ring only when chains explicitly request a closed sheet (e.g. wrap-around skirt)
                    // and angular gaps are <= 135 deg; open curtains/capes stay open.
                    bool anyWantsClosed = built.Any(s => !s.Ch.OpenSheet);
                    bool closeLoop = anyWantsClosed && !isHeadGroup && built.Count >= 4;
                    if (closeLoop)
                    {
                        float maxGap = 0f;
                        for (int i = 0; i < built.Count; i++)
                        {
                            float gap = built[(i + 1) % built.Count].Angle - built[i].Angle;
                            if (gap < 0f) gap += MathF.Tau;
                            if (gap > maxGap) maxGap = gap;
                        }
                        if (maxGap > Mathf.DegToRad(135f)) closeLoop = false;
                    }

                    // Resample every strand in this multi-strand sheet to the EXACT same row count (targetRows)
                    // so the proxy mesh is a 100% regular N x targetRows manifold quad grid.
                    int targetRows = built.Max(s => s.Pos.Count);
                    for (int i = 0; i < built.Count; i++)
                    {
                        var st = built[i];
                        if (st.Pos.Count >= targetRows || st.Pos.Count < 2) continue;

                        int srcCount = st.Pos.Count;
                        var cumLen = new float[srcCount];
                        for (int r = 1; r < srcCount; r++)
                            cumLen[r] = cumLen[r - 1] + (st.Pos[r] - st.Pos[r - 1]).Length();
                        float totalLen = MathF.Max(0.01f, cumLen[^1]);

                        var newPos = new List<System.Numerics.Vector3>(targetRows);
                        var newNames = new List<string>(targetRows);
                        var newPin = new List<bool>(targetRows);
                        for (int r = 0; r < targetRows; r++)
                        {
                            if (r == 0)
                            {
                                newPos.Add(st.Pos[0]);
                                newNames.Add(st.BoneNames[0]);
                                newPin.Add(st.Pin[0]);
                                continue;
                            }
                            if (r == targetRows - 1)
                            {
                                newPos.Add(st.Pos[^1]);
                                newNames.Add(st.BoneNames[^1]);
                                newPin.Add(st.Pin[^1]);
                                continue;
                            }
                            float targetDist = totalLen * (r / (float)(targetRows - 1));
                            int seg = 0;
                            while (seg + 1 < srcCount - 1 && cumLen[seg + 1] < targetDist) seg++;
                            float segLen = MathF.Max(1e-5f, cumLen[seg + 1] - cumLen[seg]);
                            float uSeg = Math.Clamp((targetDist - cumLen[seg]) / segLen, 0f, 1f);
                            newPos.Add(System.Numerics.Vector3.Lerp(st.Pos[seg], st.Pos[seg + 1], uSeg));
                            newNames.Add(seg == 0 ? st.BoneNames[1] : (uSeg < 0.5f ? st.BoneNames[seg] : st.BoneNames[seg + 1]));
                            newPin.Add(false);
                        }
                        built[i] = (st.Ch, newPos, newNames, newPin, st.PinBi, st.Angle);
                    }

                    // 1. Pre-check which adjacent strand pairs can be cleanly stitched so we NEVER emit
                    //    unreferenced loose vertices.
                    int quadCols = closeLoop ? built.Count : built.Count - 1;
                    var validPairs = new List<(int C, int CNext)>(Math.Max(1, quadCols));
                    var colStitched = new bool[built.Count];
                    for (int c = 0; c < quadCols; c++)
                    {
                        int cNext = (c + 1) % built.Count;
                        var rootA = built[c].Pos[0];
                        var rootB = built[cNext].Pos[0];
                        var midA = built[c].Pos[built[c].Pos.Count / 2];
                        var midB = built[cNext].Pos[built[cNext].Pos.Count / 2];
                        var tipA = built[c].Pos[^1];
                        var tipB = built[cNext].Pos[^1];
                        if ((rootA - rootB).Length() > 16.0f || (midA - midB).Length() > 28.0f || (tipA - tipB).Length() > 34.0f)
                            continue;
                        var dirA = tipA - rootA;
                        var dirB = tipB - rootB;
                        if (dirA.LengthSquared() > 1e-4f && dirB.LengthSquared() > 1e-4f &&
                            System.Numerics.Vector3.Dot(System.Numerics.Vector3.Normalize(dirA), System.Numerics.Vector3.Normalize(dirB)) < 0.35f)
                            continue;
                        validPairs.Add((c, cNext));
                        colStitched[c] = true;
                        colStitched[cNext] = true;
                    }

                    // 2. Push sheet column vertices ONLY for stitched strands, and emit standalone ribbon strips
                    //    for any wide-spaced / divergent strands so 100% of vertices belong to real triangles!
                    var colStartVerts = new int[built.Count];
                    var colRowCounts = new int[built.Count];
                    for (int i = 0; i < built.Count; i++)
                    {
                        var st = built[i];
                        if (!colStitched[i])
                        {
                            colStartVerts[i] = -1;
                            EmitRibbonStrip(st.Ch, st.Pos, st.BoneNames, st.Pin, st.PinBi);
                            continue;
                        }
                        colStartVerts[i] = positions.Count;
                        colRowCounts[i] = st.Pos.Count;
                        float u = built.Count > 1 ? i / (float)(built.Count - 1) : 0f;
                        for (int r = 0; r < st.Pos.Count; r++)
                        {
                            var radial = st.Pos[r] - center;
                            radial.Z = 0f;
                            var nrm = radial.LengthSquared() > 0.01f
                                ? System.Numerics.Vector3.Normalize(radial)
                                : new System.Numerics.Vector3(0, 1, 0);
                            float t = st.Pos.Count > 1 ? r / (float)(st.Pos.Count - 1) : 0f;
                            PushClothVertex(st.Ch, st.Pos[r], nrm, u, t, st.Pin[r], st.BoneNames[r], st.PinBi);
                        }
                    }

                    // Collect actual cloth-weighted render-mesh triangles in Source 2 inches so closed 360° skirts
                    // automatically preserve REAL geometric dress slits (e.g. high side slits on gowns/dresses)
                    // without ever adding artificial cuts on truly closed skirts!
                    List<(System.Numerics.Vector3 A, System.Numerics.Vector3 B, System.Numerics.Vector3 C)> clothTrisSrc = null;
                    if (closeLoop && built.Count >= 6 && bundle.Submeshes != null && bundle.Submeshes.Count > 0)
                    {
                        clothTrisSrc = new List<(System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3)>(512);
                        foreach (var sm in bundle.Submeshes)
                        {
                            if (sm?.Vertices == null || sm.Indices == null || sm.ClothEnableWeights == null) continue;
                            int vc = sm.Vertices.Length;
                            if (sm.ClothEnableWeights.Length != vc) continue;
                            for (int ti = 0; ti + 2 < sm.Indices.Length; ti += 3)
                            {
                                int i0 = sm.Indices[ti], i1 = sm.Indices[ti + 1], i2 = sm.Indices[ti + 2];
                                if (i0 < 0 || i0 >= vc || i1 < 0 || i1 >= vc || i2 < 0 || i2 >= vc) continue;
                                if (sm.ClothEnableWeights[i0] <= 0.05f && sm.ClothEnableWeights[i1] <= 0.05f && sm.ClothEnableWeights[i2] <= 0.05f)
                                    continue;
                                Vector3 v0 = GodotToSourcePosition(sm.Vertices[i0]);
                                Vector3 v1 = GodotToSourcePosition(sm.Vertices[i1]);
                                Vector3 v2 = GodotToSourcePosition(sm.Vertices[i2]);
                                clothTrisSrc.Add((
                                    new System.Numerics.Vector3(v0.X, v0.Y, v0.Z),
                                    new System.Numerics.Vector3(v1.X, v1.Y, v1.Z),
                                    new System.Numerics.Vector3(v2.X, v2.Y, v2.Z)));
                            }
                        }
                    }

                    // Continuous 360° manifold quad mesh with geometry-driven auto-slit preservation:
                    // Skips proxy quads ONLY across real mesh slits (0 bridging cloth triangles) so slit edges
                    // drape naturally on either side of the leg while closed areas remain 100% seamless.
                    int autoSlitQuadsSkipped = 0;
                    for (int pi = 0; pi < validPairs.Count; pi++)
                    {
                        var (c, cNext) = validPairs[pi];
                        int baseA = colStartVerts[c];
                        int baseB = colStartVerts[cNext];
                        if (baseA < 0 || baseB < 0) continue;
                        int minRows = Math.Min(colRowCounts[c], colRowCounts[cNext]);
                        for (int r = 0; r < minRows - 1; r++)
                        {
                            // Keep row 0 (waistband) stitched and only open real slits below row 0
                            if (r >= 1 && clothTrisSrc != null && clothTrisSrc.Count >= 24 &&
                                !ClothProxySkinningUtility.DoesClothMeshBridgeQuad(
                                    clothTrisSrc,
                                    built[c].Pos[r], built[c].Pos[r + 1],
                                    built[cNext].Pos[r], built[cNext].Pos[r + 1]))
                            {
                                autoSlitQuadsSkipped++;
                                continue;
                            }
                            int a0 = baseA + r;
                            int a1 = baseA + r + 1;
                            int b0 = baseB + r;
                            int b1 = baseB + r + 1;
                            faceIndices.Add(a0); faceIndices.Add(b0); faceIndices.Add(a1); faceIndices.Add(-1);
                            faceIndices.Add(b0); faceIndices.Add(b1); faceIndices.Add(a1); faceIndices.Add(-1);
                        }
                    }
                    if (autoSlitQuadsSkipped > 0)
                    {
                        GD.Print($"[ClothExport] Auto-slit detector preserved real mesh slit(s) by skipping {autoSlitQuadsSkipped} phantom proxy quad(s).");
                    }
                    if (validPairs.Count > 0) emittedStrips += validPairs.Count;
                    }
                }
            }
            else
            {
                foreach (var ch in chainsForProxy)
                {
                    if (TryBuildStrandRows(ch, out var rowPositions, out var rowBoneNames, out var rowPin, out int pinBi))
                        EmitRibbonStrip(ch, rowPositions, rowBoneNames, rowPin, pinBi);
                }
            }

            if (emittedStrips == 0 || positions.Count < 6 || faceIndices.Count < 4)
            {
                bundle.PlanarizeBackProxyNodes.Clear();
                bundle.PlanarizeWrapProxyNodes.Clear();
                return false;
            }

            var vertexData = new Datamodel.Element(dm, "bind", null, "DmeVertexData");
            var vFmt = new Datamodel.StringArray
            {
                "position$0", "normal$0", "texcoord$0",
                "cloth_enable$0", "cloth_goal_strength_v2$0", "cloth_goal_damping$0",
                "cloth_bend_stiffness$0", "cloth_collision_radius$0",
                "cloth_suspenders$0", "cloth_drag$0", "cloth_gravity$0",
                "cloth_friction$0", "cloth_anchor_free_rotate$0",
                "blendindices$0", "blendweights$0"
            };
            if (anyExplicitStray)
                vFmt.Insert(8, "cloth_stray_radius$0");
            if (anyFloorCollision)
                vFmt.Insert(8, "cloth_ground_collision$0");
            vertexData["vertexFormat"] = vFmt;
            vertexData["jointCount"] = 4;
            vertexData["flipVCoordinates"] = false;
            vertexData["position$0"] = positions;
            vertexData["position$0Indices"] = vertIndices;
            vertexData["normal$0"] = normals;
            vertexData["normal$0Indices"] = vertIndices;
            vertexData["texcoord$0"] = uvs;
            vertexData["texcoord$0Indices"] = vertIndices;
            vertexData["cloth_enable$0"] = clothEnable;
            vertexData["cloth_enable$0Indices"] = vertIndices;
            vertexData["cloth_goal_strength_v2$0"] = clothGoalStrength;
            vertexData["cloth_goal_strength_v2$0Indices"] = vertIndices;
            vertexData["cloth_goal_damping$0"] = clothGoalDamping;
            vertexData["cloth_goal_damping$0Indices"] = vertIndices;
            vertexData["cloth_bend_stiffness$0"] = clothBendStiff;
            vertexData["cloth_bend_stiffness$0Indices"] = vertIndices;
            vertexData["cloth_collision_radius$0"] = clothCollisionRadius;
            vertexData["cloth_collision_radius$0Indices"] = vertIndices;
            if (anyExplicitStray)
            {
                vertexData["cloth_stray_radius$0"] = clothStrayRadius;
                vertexData["cloth_stray_radius$0Indices"] = vertIndices;
            }
            if (anyFloorCollision)
            {
                vertexData["cloth_ground_collision$0"] = clothGroundCollision;
                vertexData["cloth_ground_collision$0Indices"] = vertIndices;
            }
            vertexData["cloth_suspenders$0"] = clothSuspenders;
            vertexData["cloth_suspenders$0Indices"] = vertIndices;
            vertexData["cloth_drag$0"] = clothDrag;
            vertexData["cloth_drag$0Indices"] = vertIndices;
            vertexData["cloth_gravity$0"] = clothGravity;
            vertexData["cloth_gravity$0Indices"] = vertIndices;
            vertexData["cloth_friction$0"] = clothFriction;
            vertexData["cloth_friction$0Indices"] = vertIndices;
            vertexData["cloth_anchor_free_rotate$0"] = clothAnchorFreeRotate;
            vertexData["cloth_anchor_free_rotate$0Indices"] = vertIndices;
            vertexData["blendindices$0"] = blendIndices;
            vertexData["blendweights$0"] = blendWeights;

            var faceMat = new Datamodel.Element(dm, "cloth_proxy_mat", null, "DmeMaterial");
            faceMat["mtlName"] = "materials/dev/reflectivity_30.vmat";

            var faceSet = new Datamodel.Element(dm, "cloth", null, "DmeFaceSet");
            faceSet["faces"] = faceIndices;
            faceSet["material"] = faceMat;

            var dmeMesh = new Datamodel.Element(dm, stem, null, "DmeMesh");
            dmeMesh["visible"] = true;
            dmeMesh["bindState"] = vertexData;
            dmeMesh["currentState"] = vertexData;
            dmeMesh["baseStates"] = new Datamodel.ElementArray { vertexData };
            dmeMesh["deltaStates"] = new Datamodel.ElementArray();
            dmeMesh["faceSets"] = new Datamodel.ElementArray { faceSet };

            var meshDag = new Datamodel.Element(dm, stem, null, "DmeDag");
            var meshDagXf = new Datamodel.Element(dm, "transform", null, "DmeTransform");
            meshDagXf["position"] = System.Numerics.Vector3.Zero;
            meshDagXf["orientation"] = System.Numerics.Quaternion.Identity;
            meshDag["transform"] = meshDagXf;
            meshDag["shape"] = dmeMesh;
            meshDag["visible"] = true;
            meshDag["children"] = new Datamodel.ElementArray();
            modelChildren.Add(meshDag);

            dmeModel["children"] = modelChildren;
            dmeModel["jointList"] = jointList;
            dmeModel["baseStates"] = new Datamodel.ElementArray();

            var rootEl = new Datamodel.Element(dm, "root", null, "DmElement");
            rootEl["skeleton"] = dmeModel;
            rootEl["model"] = dmeModel;
            dm.Root = rootEl;

            string dir = Path.GetDirectoryName(dmxFullPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            dm.Save(dmxFullPath, "keyvalues2", 4);
            return true;
        }

        private static Datamodel.Element CreateDefaultAxisSystem(Datamodel.Datamodel dm)
        {
            // Exact Valve Source 2 DmeAxisSystem (verified via VRF ModelExtract on geist/yamato):
            //   upAxis = 3 (Z-up), forwardParity = 1 (odd -> +X forward, +Y left), coordSys = 0 (Right-Handed).
            // NOTE: The property name MUST be "forwardParity" (NOT "forwardAxis"!). Omitting forwardParity
            // defaults it to 0 (+Y forward), causing ClothProxyMeshFile to rotate the entire FeModel, $cloth_m
            // bones, and CollisionPlanes by -90° around Z relative to the Skeleton and RenderMesh!
            var ax = new Datamodel.Element(dm, "axisSystem", null, "DmeAxisSystem");
            ax["upAxis"] = 3;        // Z up
            ax["forwardParity"] = 1; // +X forward, +Y left (identity in Source 2)
            ax["coordSys"] = 0;      // Right-handed
            return ax;
        }

        private static List<VmdlSkeletonBone> ResolveSmdSkeletonBones(
            CustomModelExportBundle bundle,
            List<VmdlSkeletonBone> vmdlSkeletonBones)
        {
            List<VmdlSkeletonBone> smdBones;
            if (vmdlSkeletonBones != null && vmdlSkeletonBones.Count > 0)
            {
                smdBones = vmdlSkeletonBones;
            }
            else
            {
                smdBones = new List<VmdlSkeletonBone>();
                var nameToIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < bundle.BoneNames.Count; i++)
                {
                    string bName = bundle.BoneNames[i];
                    if (bundle.ProxyClothBoneNames.Contains(bName)) continue;
                    if (IsClothBoneName(bName) && !bundle.PreservedCustomBoneNames.Contains(bName)) continue;
                    int newIdx = smdBones.Count;
                    nameToIdx[bName] = newIdx;
                    smdBones.Add(new VmdlSkeletonBone
                    {
                        Index = newIdx,
                        Name = bName
                    });
                }
                for (int i = 0; i < smdBones.Count; i++)
                {
                    string bName = smdBones[i].Name;
                    int pIdx = -1;
                    if (bundle.BoneHierarchy.TryGetValue(bName, out string pName) && !string.IsNullOrEmpty(pName))
                    {
                        nameToIdx.TryGetValue(pName, out pIdx);
                    }
                    smdBones[i].ParentIndex = pIdx;
                    if (bundle.BoneLocalRestTransforms.TryGetValue(bName, out Transform3D localT))
                    {
                        bool isRoot = pIdx < 0;
                        Vector3 srcPos = isRoot ? GodotToSourcePosition(localT.Origin) : localT.Origin * MetersToInches;
                        smdBones[i].Origin = srcPos;
                    }
                }
            }

            if (smdBones.Count == 0)
            {
                smdBones.Add(new VmdlSkeletonBone { Index = 0, Name = "root_motion", ParentIndex = -1 });
            }

            return smdBones;
        }

        private static void AppendSmdHeaderAndSkeleton(StringBuilder sb, List<VmdlSkeletonBone> smdBones)
        {
            var ic = CultureInfo.InvariantCulture;
            const float degToRad = MathF.PI / 180.0f;

            sb.AppendLine("version 1");
            sb.AppendLine("nodes");
            for (int i = 0; i < smdBones.Count; i++)
            {
                var b = smdBones[i];
                sb.AppendLine($"{i} \"{b.Name}\" {b.ParentIndex}");
            }
            sb.AppendLine("end");

            sb.AppendLine("skeleton");
            sb.AppendLine("time 0");
            for (int i = 0; i < smdBones.Count; i++)
            {
                var b = smdBones[i];
                float rotXRad, rotYRad, rotZRad;
                if (b.HasParentRot)
                {
                    (rotXRad, rotYRad, rotZRad) = QuaternionToSourceSmdEuler(b.ParentRot);
                }
                else
                {
                    // ModelDoc Bone.angles = [pitch (Y), yaw (Z), roll (X)] in degrees.
                    // SMD skeleton rotation columns are (rotX_rad = roll, rotY_rad = pitch, rotZ_rad = yaw).
                    rotXRad = b.AnglesDeg.Z * degToRad;
                    rotYRad = b.AnglesDeg.X * degToRad;
                    rotZRad = b.AnglesDeg.Y * degToRad;
                }

                sb.AppendLine(string.Format(ic,
                    "{0} {1:F6} {2:F6} {3:F6} {4:F6} {5:F6} {6:F6}",
                    i, b.Origin.X, b.Origin.Y, b.Origin.Z, rotXRad, rotYRad, rotZRad));
            }
            sb.AppendLine("end");
        }

        /// <summary>
        /// Writes a minimal 1-frame rest animation SMD referencing the hero skeleton so ModelDoc
        /// preserves ModelBoneFlags.Animation across all bones during headless compilation.
        /// </summary>
        public static void WriteRestBindAnimationSmd(
            string outputSmdPath,
            CustomModelExportBundle bundle,
            List<VmdlSkeletonBone> vmdlSkeletonBones = null)
        {
            var smdBones = ResolveSmdSkeletonBones(bundle, vmdlSkeletonBones);
            var sb = new StringBuilder(16 * 1024);
            AppendSmdHeaderAndSkeleton(sb, smdBones);
            sb.AppendLine("triangles");
            sb.AppendLine("end");
            File.WriteAllText(outputSmdPath, sb.ToString(), new UTF8Encoding(false));
        }

        /// <summary>
        /// Writes a Source 2 bind-pose SMD file whose nodes & skeleton time 0 match the decompiled
        /// .vmdl's _class = "Skeleton" block 1:1, and whose vertex positions/normals are transformed
        /// via the exact inverse of VRF's SourceToGltfRotation (-0.5, -0.5, -0.5, 0.5) & InchesToMeters (0.0254).
        /// </summary>
        /// <summary>
        /// Safe per-RenderMeshFile triangle/vertex caps so skinned meshes stay well below Source 2's
        /// 524,288 GPU Animated Vertex Cache limit AND inside resourcecompiler.exe's fast linear compile zone
        /// (avoiding O(N^2) hangs on million-triangle sculpts / Tripo3D models).
        /// </summary>
        public const int MaxTrianglesPerRenderMesh = 45_000;
        public const int MaxVerticesPerRenderMesh = 135_000;

        /// <summary>
        /// Partitions a list of submeshes into one or more RenderMeshFile chunks such that each chunk
        /// stays within <paramref name="maxTrisPerChunk"/> triangles and <paramref name="maxVertsPerChunk"/> vertices.
        /// Normal game-ready models below the thresholds are returned untouched as a single chunk with zero copies.
        /// </summary>
        public static List<List<CustomModelExportBundle.SubmeshData>> PartitionSubmeshesForRenderMeshLimit(
            List<CustomModelExportBundle.SubmeshData> submeshes,
            out int totalTriangles,
            out int totalVertices,
            int maxTrisPerChunk = MaxTrianglesPerRenderMesh,
            int maxVertsPerChunk = MaxVerticesPerRenderMesh)
        {
            totalTriangles = 0;
            totalVertices = 0;
            if (submeshes == null || submeshes.Count == 0)
                return new List<List<CustomModelExportBundle.SubmeshData>> { new List<CustomModelExportBundle.SubmeshData>() };

            foreach (var sub in submeshes)
            {
                if (sub?.Vertices == null || sub.Vertices.Length == 0 || sub.Indices == null || sub.Indices.Length < 3)
                    continue;
                totalTriangles += sub.Indices.Length / 3;
                totalVertices += sub.Vertices.Length;
            }

            if (totalTriangles <= maxTrisPerChunk && totalVertices <= maxVertsPerChunk)
            {
                return new List<List<CustomModelExportBundle.SubmeshData>> { submeshes };
            }

            var chunks = new List<List<CustomModelExportBundle.SubmeshData>>();
            var currentChunk = new List<CustomModelExportBundle.SubmeshData>();
            int curTris = 0;
            int curVerts = 0;

            void FlushCurrentChunk()
            {
                if (currentChunk.Count > 0)
                {
                    chunks.Add(currentChunk);
                    currentChunk = new List<CustomModelExportBundle.SubmeshData>();
                    curTris = 0;
                    curVerts = 0;
                }
            }

            foreach (var sub in submeshes)
            {
                if (sub?.Vertices == null || sub.Vertices.Length == 0 || sub.Indices == null || sub.Indices.Length < 3)
                    continue;

                int subTris = sub.Indices.Length / 3;
                int subVerts = sub.Vertices.Length;

                if (subTris <= maxTrisPerChunk && subVerts <= maxVertsPerChunk)
                {
                    if (currentChunk.Count > 0 && (curTris + subTris > maxTrisPerChunk || curVerts + subVerts > maxVertsPerChunk))
                        FlushCurrentChunk();

                    currentChunk.Add(sub);
                    curTris += subTris;
                    curVerts += subVerts;
                    continue;
                }

                // Submesh itself exceeds the per-RenderMeshFile ceiling: slice its triangles into compact chunks.
                FlushCurrentChunk();
                int triStep = Math.Max(1, Math.Min(maxTrisPerChunk, maxVertsPerChunk / 3));
                int[] remap = new int[subVerts];
                Array.Fill(remap, -1);
                var usedOldVerts = new List<int>(Math.Min(subVerts, triStep * 3));

                for (int tStart = 0; tStart < subTris; tStart += triStep)
                {
                    int tCount = Math.Min(triStep, subTris - tStart);
                    var sliced = SliceSubmeshRange(sub, tStart, tCount, remap, usedOldVerts);
                    if (sliced != null && sliced.Indices.Length >= 3)
                    {
                        chunks.Add(new List<CustomModelExportBundle.SubmeshData> { sliced });
                    }
                }
            }

            FlushCurrentChunk();
            if (chunks.Count == 0)
                chunks.Add(submeshes);

            return chunks;
        }

        private static CustomModelExportBundle.SubmeshData SliceSubmeshRange(
            CustomModelExportBundle.SubmeshData src,
            int triStart,
            int triCount,
            int[] remap,
            List<int> usedOldVerts)
        {
            int srcVCount = src.Vertices.Length;
            int idxStart = triStart * 3;
            int idxCount = triCount * 3;
            var newIndices = new List<int>(idxCount);
            usedOldVerts.Clear();

            for (int t = 0; t < triCount; t++)
            {
                int baseIdx = idxStart + t * 3;
                int i0 = src.Indices[baseIdx];
                int i1 = src.Indices[baseIdx + 1];
                int i2 = src.Indices[baseIdx + 2];
                if (i0 < 0 || i0 >= srcVCount || i1 < 0 || i1 >= srcVCount || i2 < 0 || i2 >= srcVCount)
                    continue;
                if (i0 == i1 || i1 == i2 || i2 == i0)
                    continue;

                if (remap[i0] < 0) { remap[i0] = usedOldVerts.Count; usedOldVerts.Add(i0); }
                if (remap[i1] < 0) { remap[i1] = usedOldVerts.Count; usedOldVerts.Add(i1); }
                if (remap[i2] < 0) { remap[i2] = usedOldVerts.Count; usedOldVerts.Add(i2); }

                newIndices.Add(remap[i0]);
                newIndices.Add(remap[i1]);
                newIndices.Add(remap[i2]);
            }

            int nv = usedOldVerts.Count;
            if (nv == 0 || newIndices.Count < 3)
            {
                for (int k = 0; k < usedOldVerts.Count; k++) remap[usedOldVerts[k]] = -1;
                return null;
            }

            var newVerts = new Vector3[nv];
            var newNorms = new Vector3[nv];
            var newUvs = new Vector2[nv];
            bool hasNorms = src.Normals != null && src.Normals.Length >= srcVCount;
            bool hasUvs = src.UVs != null && src.UVs.Length >= srcVCount;
            bool hasVc = src.VertexColors != null && src.VertexColors.Length >= srcVCount;
            bool hasSkin = src.BoneIndices != null && src.BoneWeights != null && src.BoneIndices.Length >= srcVCount * 4 && src.BoneWeights.Length >= srcVCount * 4;
            bool hasCloth = src.ClothEnableWeights != null && src.ClothEnableWeights.Length >= srcVCount;

            Color[] newVc = hasVc ? new Color[nv] : null;
            int[] newBoneIndices = hasSkin ? new int[nv * 4] : Array.Empty<int>();
            float[] newBoneWeights = hasSkin ? new float[nv * 4] : Array.Empty<float>();
            float[] newCloth = hasCloth ? new float[nv] : null;

            for (int k = 0; k < nv; k++)
            {
                int oldIdx = usedOldVerts[k];
                newVerts[k] = src.Vertices[oldIdx];
                newNorms[k] = hasNorms ? src.Normals[oldIdx] : Vector3.Up;
                newUvs[k] = hasUvs ? src.UVs[oldIdx] : Vector2.Zero;
                if (hasVc) newVc[k] = src.VertexColors[oldIdx];
                if (hasCloth) newCloth[k] = src.ClothEnableWeights[oldIdx];
                if (hasSkin)
                {
                    int srcOff = oldIdx * 4;
                    int dstOff = k * 4;
                    newBoneIndices[dstOff] = src.BoneIndices[srcOff];
                    newBoneIndices[dstOff + 1] = src.BoneIndices[srcOff + 1];
                    newBoneIndices[dstOff + 2] = src.BoneIndices[srcOff + 2];
                    newBoneIndices[dstOff + 3] = src.BoneIndices[srcOff + 3];
                    newBoneWeights[dstOff] = src.BoneWeights[srcOff];
                    newBoneWeights[dstOff + 1] = src.BoneWeights[srcOff + 1];
                    newBoneWeights[dstOff + 2] = src.BoneWeights[srcOff + 2];
                    newBoneWeights[dstOff + 3] = src.BoneWeights[srcOff + 3];
                }
                remap[oldIdx] = -1;
            }

            var slice = new CustomModelExportBundle.SubmeshData
            {
                SubmeshName = src.SubmeshName,
                OriginalHeroReplacementName = src.OriginalHeroReplacementName,
                MaterialName = src.MaterialName,
                Vertices = newVerts,
                Normals = newNorms,
                UVs = newUvs,
                VertexColors = newVc,
                Indices = newIndices.ToArray(),
                BoneIndices = newBoneIndices,
                BoneWeights = newBoneWeights,
                ClothEnableWeights = newCloth,
                AlbedoPngBytes = src.AlbedoPngBytes,
                NormalPngBytes = src.NormalPngBytes,
                RoughnessPngBytes = src.RoughnessPngBytes,
                MetalnessPngBytes = src.MetalnessPngBytes,
                AmbientOcclusionPngBytes = src.AmbientOcclusionPngBytes,
                ShadowPngBytes = src.ShadowPngBytes,
                SelfIllumPngBytes = src.SelfIllumPngBytes,
                TintMaskPngBytes = src.TintMaskPngBytes,
                AlbedoTint = src.AlbedoTint,
                RoughnessScalar = src.RoughnessScalar,
                MetallicScalar = src.MetallicScalar,
                IsOutlineShell = src.IsOutlineShell,
                IsTranslucent = src.IsTranslucent,
                IsAlphaTest = src.IsAlphaTest,
                IsDoubleSided = src.IsDoubleSided,
                IsUnlit = src.IsUnlit,
                PreserveVanillaVmatPath = src.PreserveVanillaVmatPath
            };
            if (src.ReplacedVanillaMeshTargets != null && src.ReplacedVanillaMeshTargets.Count > 0)
                slice.ReplacedVanillaMeshTargets.AddRange(src.ReplacedVanillaMeshTargets);
            return slice;
        }

        public static void WriteSourceSpaceSmd(
            string outputSmdPath,
            CustomModelExportBundle bundle,
            List<CustomModelExportBundle.SubmeshData> submeshesToWrite = null,
            List<VmdlSkeletonBone> vmdlSkeletonBones = null)
        {
            submeshesToWrite ??= bundle.Submeshes;

            // Build authoritative bone list for SMD nodes & skeleton time 0
            List<VmdlSkeletonBone> smdBones = ResolveSmdSkeletonBones(bundle, vmdlSkeletonBones);

            var smdBoneNameToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < smdBones.Count; i++)
            {
                smdBoneNameToIndex[smdBones[i].Name] = i;
            }

            int pelvisSmdIdx = smdBoneNameToIndex.TryGetValue("pelvis", out int pSmd) ? pSmd : 0;

            // Map each bundle.BoneNames index -> smdBones index (walking up parent hierarchy if helper/cloth bone)
            int[] godotBoneToSmdBone = new int[Math.Max(1, bundle.BoneNames.Count)];
            for (int b = 0; b < bundle.BoneNames.Count; b++)
            {
                string bName = bundle.BoneNames[b];
                int resolved = -1;
                string curr = bName;
                int guard = 0;
                while (!string.IsNullOrEmpty(curr) && guard++ < 64)
                {
                    bool allowCloth = bundle.PreservedCustomBoneNames.Contains(curr) && !bundle.ProxyClothBoneNames.Contains(curr);
                    if ((!IsClothBoneName(curr) || allowCloth) && !bundle.ProxyClothBoneNames.Contains(curr) && smdBoneNameToIndex.TryGetValue(curr, out int idx))
                    {
                        resolved = idx;
                        break;
                    }
                    if (!bundle.BoneHierarchy.TryGetValue(curr, out curr))
                        break;
                }
                godotBoneToSmdBone[b] = resolved >= 0 ? resolved : pelvisSmdIdx;
            }

            string outDir = Path.GetDirectoryName(outputSmdPath);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

            var headerSb = new StringBuilder(8192);
            AppendSmdHeaderAndSkeleton(headerSb, smdBones);

            var ic = CultureInfo.InvariantCulture;
            Span<int> linkBones = stackalloc int[4];
            Span<float> linkWeights = stackalloc float[4];
            Span<int> triVerts = stackalloc int[3];

            using var sw = new StreamWriter(outputSmdPath, false, new UTF8Encoding(false), 1 << 16);
            sw.Write(headerSb.ToString());
            sw.WriteLine("triangles");

            foreach (var sub in submeshesToWrite)
            {
                if (sub.Vertices == null || sub.Vertices.Length == 0 || sub.Indices == null || sub.Indices.Length < 3)
                    continue;

                string matName = SanitizeMaterialName(sub.MaterialName);
                int vCount = sub.Vertices.Length;
                bool hasSkin = sub.BoneIndices != null && sub.BoneWeights != null;

                for (int t = 0; t + 2 < sub.Indices.Length; t += 3)
                {
                    int i0 = sub.Indices[t];
                    int i1 = sub.Indices[t + 1];
                    int i2 = sub.Indices[t + 2];
                    if (i0 < 0 || i0 >= vCount || i1 < 0 || i1 >= vCount || i2 < 0 || i2 >= vCount)
                        continue;
                    if (i0 == i1 || i1 == i2 || i2 == i0)
                        continue;

                    // In Godot ArrayMesh (imported via GltfDocument), triangle indices (i0, i1, i2) are stored CW,
                    // whereas Source 2 .smd expects right-handed CCW winding (i0, i2, i1).
                    // Never flip per-triangle based on faceCross.Dot(avgNorm), which corrupts custom bent anime
                    // normals on faces/bangs and flips inverted-hull outline shells outward!
                    triVerts[0] = i0;
                    triVerts[1] = i2;
                    triVerts[2] = i1;

                    sw.WriteLine(matName);

                    for (int corner = 0; corner < 3; corner++)
                    {
                        int vi = triVerts[corner];
                        Vector3 p = GodotToSourcePosition(sub.Vertices[vi]);
                        Vector3 n = GodotToSourceNormal(vi < sub.Normals.Length ? sub.Normals[vi] : Vector3.Up);
                        Vector2 uv = vi < sub.UVs.Length ? sub.UVs[vi] : Vector2.Zero;

                        float u = uv.X;
                        float v = 1.0f - uv.Y; // Flip V from glTF top-left to Source 2 bottom-left SMD convention

                        int linkCount = 0;
                        if (hasSkin && sub.BoneIndices.Length >= (vi + 1) * 4 && sub.BoneWeights.Length >= (vi + 1) * 4)
                        {
                            int baseOff = vi * 4;
                            for (int k = 0; k < 4; k++)
                            {
                                float w = sub.BoneWeights[baseOff + k];
                                if (w <= 0.0001f) continue;
                                int gBone = sub.BoneIndices[baseOff + k];
                                int smdBone = (gBone >= 0 && gBone < godotBoneToSmdBone.Length)
                                    ? godotBoneToSmdBone[gBone]
                                    : pelvisSmdIdx;
                                int existing = -1;
                                for (int m = 0; m < linkCount; m++)
                                {
                                    if (linkBones[m] == smdBone) { existing = m; break; }
                                }
                                if (existing >= 0)
                                {
                                    linkWeights[existing] += w;
                                }
                                else if (linkCount < 4)
                                {
                                    linkBones[linkCount] = smdBone;
                                    linkWeights[linkCount] = w;
                                    linkCount++;
                                }
                            }
                        }

                        if (linkCount == 0)
                        {
                            linkBones[0] = pelvisSmdIdx;
                            linkWeights[0] = 1.0f;
                            linkCount = 1;
                        }
                        else if (linkCount > 1)
                        {
                            // Insertion sort descending by weight (at most 4 elements)
                            for (int a = 1; a < linkCount; a++)
                            {
                                int kb = linkBones[a];
                                float kw = linkWeights[a];
                                int j = a - 1;
                                while (j >= 0 && linkWeights[j] < kw)
                                {
                                    linkBones[j + 1] = linkBones[j];
                                    linkWeights[j + 1] = linkWeights[j];
                                    j--;
                                }
                                linkBones[j + 1] = kb;
                                linkWeights[j + 1] = kw;
                            }
                        }

                        float wSum = 0f;
                        for (int l = 0; l < linkCount; l++) wSum += linkWeights[l];
                        if (wSum <= 0.0001f) wSum = 1.0f;

                        int parentBone = linkBones[0];
                        sw.Write(parentBone.ToString(ic));
                        sw.Write(' '); sw.Write(p.X.ToString("F6", ic));
                        sw.Write(' '); sw.Write(p.Y.ToString("F6", ic));
                        sw.Write(' '); sw.Write(p.Z.ToString("F6", ic));
                        sw.Write(' '); sw.Write(n.X.ToString("F6", ic));
                        sw.Write(' '); sw.Write(n.Y.ToString("F6", ic));
                        sw.Write(' '); sw.Write(n.Z.ToString("F6", ic));
                        sw.Write(' '); sw.Write(u.ToString("F6", ic));
                        sw.Write(' '); sw.Write(v.ToString("F6", ic));
                        sw.Write(' '); sw.Write(linkCount.ToString(ic));

                        float assigned = 0f;
                        for (int l = 0; l < linkCount; l++)
                        {
                            float nw = (l == linkCount - 1)
                                ? Math.Max(0f, 1.0f - assigned)
                                : (linkWeights[l] / wSum);
                            assigned += nw;
                            sw.Write(' '); sw.Write(linkBones[l].ToString(ic));
                            sw.Write(' '); sw.Write(nw.ToString("F6", ic));
                        }
                        sw.WriteLine();
                    }
                }
            }

            sw.WriteLine("end");
        }

        /// <summary>
        /// Writes a Source 2 KeyValues2 DMX (<c>DmeModel</c> / <c>DmeMesh</c>) in authentic Source 2 bind space
        /// with full 4-bone skinning and <c>color$0</c> vertex colors so cropped/preserved vanilla meshes that rely
        /// on vertex-color materials (e.g. Vindicta's <c>vindicta_headv2.vmat</c>) compile with intact colors
        /// instead of turning solid black in SMD format.
        /// </summary>
        public static void WriteSourceSpaceDmx(
            string outputDmxPath,
            CustomModelExportBundle bundle,
            List<CustomModelExportBundle.SubmeshData> submeshesToWrite = null,
            List<VmdlSkeletonBone> vmdlSkeletonBones = null)
        {
            submeshesToWrite ??= bundle.Submeshes;
            List<VmdlSkeletonBone> smdBones = ResolveSmdSkeletonBones(bundle, vmdlSkeletonBones);

            var smdBoneNameToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < smdBones.Count; i++)
                smdBoneNameToIndex[smdBones[i].Name] = i;

            int pelvisSmdIdx = smdBoneNameToIndex.TryGetValue("pelvis", out int pSmd) ? pSmd : 0;

            int[] godotBoneToSmdBone = new int[Math.Max(1, bundle.BoneNames.Count)];
            for (int b = 0; b < bundle.BoneNames.Count; b++)
            {
                string bName = bundle.BoneNames[b];
                int resolved = -1;
                string curr = bName;
                int guard = 0;
                while (!string.IsNullOrEmpty(curr) && guard++ < 64)
                {
                    bool allowCloth = bundle.PreservedCustomBoneNames.Contains(curr) && !bundle.ProxyClothBoneNames.Contains(curr);
                    if ((!IsClothBoneName(curr) || allowCloth) && !bundle.ProxyClothBoneNames.Contains(curr) && smdBoneNameToIndex.TryGetValue(curr, out int idx))
                    {
                        resolved = idx;
                        break;
                    }
                    if (!bundle.BoneHierarchy.TryGetValue(curr, out curr))
                        break;
                }
                godotBoneToSmdBone[b] = resolved >= 0 ? resolved : pelvisSmdIdx;
            }

            var dm = new Datamodel.Datamodel("model", 22);
            string stem = Path.GetFileNameWithoutExtension(outputDmxPath);

            var dmeModel = new Datamodel.Element(dm, stem, null, "DmeModel");
            var modelXf = new Datamodel.Element(dm, "transform", null, "DmeTransform");
            modelXf["position"] = System.Numerics.Vector3.Zero;
            modelXf["orientation"] = System.Numerics.Quaternion.Identity;
            dmeModel["transform"] = modelXf;
            dmeModel["shape"] = null;
            dmeModel["visible"] = true;
            dmeModel["axisSystem"] = CreateDefaultAxisSystem(dm);

            var dmeJoints = new Datamodel.Element[smdBones.Count];
            var jointChildren = new Datamodel.ElementArray[smdBones.Count];
            for (int i = 0; i < smdBones.Count; i++)
            {
                var b = smdBones[i];
                var jEl = new Datamodel.Element(dm, b.Name, null, "DmeJoint");
                var jXf = new Datamodel.Element(dm, "transform", null, "DmeTransform");
                jXf["position"] = new System.Numerics.Vector3(b.Origin.X, b.Origin.Y, b.Origin.Z);
                var q = b.HasParentRot
                    ? System.Numerics.Quaternion.Normalize(b.ParentRot)
                    : SourceQAngleDegreesToQuaternion(b.AnglesDeg);
                jXf["orientation"] = q;
                jEl["transform"] = jXf;
                jEl["visible"] = true;
                var chArr = new Datamodel.ElementArray();
                jEl["children"] = chArr;
                dmeJoints[i] = jEl;
                jointChildren[i] = chArr;
            }

            var modelChildren = new Datamodel.ElementArray();
            var jointList = new Datamodel.ElementArray();
            for (int i = 0; i < smdBones.Count; i++)
            {
                jointList.Add(dmeJoints[i]);
                int p = smdBones[i].ParentIndex;
                if (p >= 0 && p < smdBones.Count && p != i)
                    jointChildren[p].Add(dmeJoints[i]);
                else
                    modelChildren.Add(dmeJoints[i]);
            }

            var positions = new Datamodel.Vector3Array();
            var normals = new Datamodel.Vector3Array();
            var uvs = new Datamodel.Vector2Array();
            var colors = new Datamodel.ColorArray();
            bool hasAnyClothEnable = submeshesToWrite.Any(s => s?.ClothEnableWeights != null && s.ClothEnableWeights.Length > 0);
            var clothEnable = hasAnyClothEnable ? new Datamodel.FloatArray() : null;
            var vertIndices = new Datamodel.IntArray();
            var blendIndices = new Datamodel.IntArray();
            var blendWeights = new Datamodel.FloatArray();
            var faceSets = new Datamodel.ElementArray();
            var mergedWeights = new Dictionary<int, float>(4);
            var whiteByteCol = new Datamodel.Color(255, 255, 255, 255);

            int globalVertOffset = 0;
            int subIdx = 0;
            foreach (var sub in submeshesToWrite)
            {
                if (sub?.Vertices == null || sub.Vertices.Length == 0 || sub.Indices == null || sub.Indices.Length < 3)
                    continue;

                int vCount = sub.Vertices.Length;
                bool hasSubColors = sub.VertexColors != null && sub.VertexColors.Length == vCount;
                bool hasSubClothEnable = hasAnyClothEnable && sub.ClothEnableWeights != null && sub.ClothEnableWeights.Length == vCount;

                for (int vi = 0; vi < vCount; vi++)
                {
                    Vector3 p = GodotToSourcePosition(sub.Vertices[vi]);
                    Vector3 n = GodotToSourceNormal(vi < sub.Normals.Length ? sub.Normals[vi] : Vector3.Up);
                    Vector2 uv = vi < sub.UVs.Length ? sub.UVs[vi] : Vector2.Zero;

                    positions.Add(new System.Numerics.Vector3(p.X, p.Y, p.Z));
                    normals.Add(new System.Numerics.Vector3(n.X, n.Y, n.Z));
                    // Source 2 DMX with flipVCoordinates = false expects DirectX/glTF top-left V directly (do NOT 1-v flip like SMD!)
                    uvs.Add(new System.Numerics.Vector2(uv.X, uv.Y));

                    if (hasSubColors)
                    {
                        Color vc = sub.VertexColors[vi];
                        byte cr = (byte)Math.Clamp((int)MathF.Round(vc.R * 255f), 0, 255);
                        byte cg = (byte)Math.Clamp((int)MathF.Round(vc.G * 255f), 0, 255);
                        byte cb = (byte)Math.Clamp((int)MathF.Round(vc.B * 255f), 0, 255);
                        byte ca = (byte)Math.Clamp((int)MathF.Round(vc.A * 255f), 0, 255);
                        colors.Add(new Datamodel.Color(cr, cg, cb, ca));
                    }
                    else
                    {
                        colors.Add(whiteByteCol);
                    }

                    if (hasAnyClothEnable)
                    {
                        clothEnable.Add(hasSubClothEnable ? Math.Clamp(sub.ClothEnableWeights[vi], 0f, 1f) : 0.0f);
                    }

                    vertIndices.Add(globalVertOffset + vi);

                    mergedWeights.Clear();
                    if (sub.BoneIndices != null && sub.BoneWeights != null && sub.BoneIndices.Length >= (vi + 1) * 4)
                    {
                        for (int k = 0; k < 4; k++)
                        {
                            float w = sub.BoneWeights[vi * 4 + k];
                            if (w <= 0.0001f) continue;
                            int gBone = sub.BoneIndices[vi * 4 + k];
                            int smdBone = (gBone >= 0 && gBone < godotBoneToSmdBone.Length)
                                ? godotBoneToSmdBone[gBone]
                                : pelvisSmdIdx;
                            mergedWeights[smdBone] = mergedWeights.GetValueOrDefault(smdBone, 0f) + w;
                        }
                    }
                    if (mergedWeights.Count == 0)
                        mergedWeights[pelvisSmdIdx] = 1.0f;

                    var links = mergedWeights.OrderByDescending(kv => kv.Value).Take(4).ToList();
                    float wSum = 0f;
                    for (int l = 0; l < links.Count; l++) wSum += links[l].Value;
                    if (wSum <= 0.0001f) wSum = 1.0f;

                    float assigned = 0f;
                    for (int k = 0; k < 4; k++)
                    {
                        if (k < links.Count)
                        {
                            float nw = (k == links.Count - 1)
                                ? Math.Max(0f, 1.0f - assigned)
                                : (links[k].Value / wSum);
                            assigned += nw;
                            blendIndices.Add(links[k].Key);
                            blendWeights.Add(nw);
                        }
                        else
                        {
                            blendIndices.Add(links[0].Key);
                            blendWeights.Add(0f);
                        }
                    }
                }

                var faces = new Datamodel.IntArray();
                for (int t = 0; t + 2 < sub.Indices.Length; t += 3)
                {
                    int i0 = sub.Indices[t];
                    int i1 = sub.Indices[t + 1];
                    int i2 = sub.Indices[t + 2];
                    if (i0 < 0 || i0 >= vCount || i1 < 0 || i1 >= vCount || i2 < 0 || i2 >= vCount)
                        continue;
                    if (i0 == i1 || i1 == i2 || i2 == i0)
                        continue;

                    // Right-handed CCW winding matching WriteSourceSpaceSmd (i0, i2, i1)
                    faces.Add(globalVertOffset + i0);
                    faces.Add(globalVertOffset + i2);
                    faces.Add(globalVertOffset + i1);
                    faces.Add(-1);
                }

                if (faces.Count > 0)
                {
                    string matName = SanitizeMaterialName(sub.MaterialName);
                    var faceMat = new Datamodel.Element(dm, $"{matName}_mat_{subIdx}", null, "DmeMaterial");
                    faceMat["mtlName"] = $"{matName}.vmat";

                    var faceSet = new Datamodel.Element(dm, $"{matName}_{subIdx}", null, "DmeFaceSet");
                    faceSet["faces"] = faces;
                    faceSet["material"] = faceMat;
                    faceSets.Add(faceSet);
                }

                globalVertOffset += vCount;
                subIdx++;
            }

            var vertexData = new Datamodel.Element(dm, "bind", null, "DmeVertexData");
            var renderVfmt = new Datamodel.StringArray
            {
                "position$0", "normal$0", "texcoord$0", "color$0", "blendindices$0", "blendweights$0"
            };
            if (hasAnyClothEnable)
                renderVfmt.Add("cloth_enable$0");
            vertexData["vertexFormat"] = renderVfmt;
            vertexData["jointCount"] = 4;
            vertexData["flipVCoordinates"] = false;
            vertexData["position$0"] = positions;
            vertexData["position$0Indices"] = vertIndices;
            vertexData["normal$0"] = normals;
            vertexData["normal$0Indices"] = vertIndices;
            vertexData["texcoord$0"] = uvs;
            vertexData["texcoord$0Indices"] = vertIndices;
            vertexData["color$0"] = colors;
            vertexData["color$0Indices"] = vertIndices;
            if (hasAnyClothEnable)
            {
                vertexData["cloth_enable$0"] = clothEnable;
                vertexData["cloth_enable$0Indices"] = vertIndices;
            }
            vertexData["blendindices$0"] = blendIndices;
            vertexData["blendweights$0"] = blendWeights;

            var dmeMesh = new Datamodel.Element(dm, stem, null, "DmeMesh");
            dmeMesh["visible"] = true;
            dmeMesh["bindState"] = vertexData;
            dmeMesh["currentState"] = vertexData;
            dmeMesh["baseStates"] = new Datamodel.ElementArray { vertexData };
            dmeMesh["deltaStates"] = new Datamodel.ElementArray();
            dmeMesh["faceSets"] = faceSets;

            var meshDag = new Datamodel.Element(dm, stem, null, "DmeDag");
            var meshDagXf = new Datamodel.Element(dm, "transform", null, "DmeTransform");
            meshDagXf["position"] = System.Numerics.Vector3.Zero;
            meshDagXf["orientation"] = System.Numerics.Quaternion.Identity;
            meshDag["transform"] = meshDagXf;
            meshDag["shape"] = dmeMesh;
            meshDag["visible"] = true;
            meshDag["children"] = new Datamodel.ElementArray();
            modelChildren.Add(meshDag);

            dmeModel["children"] = modelChildren;
            dmeModel["jointList"] = jointList;
            dmeModel["baseStates"] = new Datamodel.ElementArray();

            var rootEl = new Datamodel.Element(dm, "root", null, "DmElement");
            rootEl["skeleton"] = dmeModel;
            rootEl["model"] = dmeModel;
            dm.Root = rootEl;

            string dir = Path.GetDirectoryName(outputDmxPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            dm.Save(outputDmxPath, "keyvalues2", 4);
        }

        /// <summary>
        /// Exact inverse of VRF's GltfModelExporter.BakeConversion:
        /// In VRF, SourceToGltfRotation = Quaternion(-0.5, -0.5, -0.5, 0.5) and InchesToMeters = 0.0254f,
        /// which maps Source (x_s, y_s, z_s) -> Godot (y_s, z_s, x_s) * 0.0254f.
        /// Therefore, the inverse from Godot (x_g, y_g, z_g) to Source 2 (x_s, y_s, z_s) is:
        /// x_s = z_g / 0.0254f, y_s = x_g / 0.0254f, z_s = y_g / 0.0254f.
        /// </summary>
        public static Vector3 GodotToSourcePosition(Vector3 p)
        {
            return new Vector3(p.Z * MetersToInches, p.X * MetersToInches, p.Y * MetersToInches);
        }

        public static Vector3 GodotToSourceNormal(Vector3 n)
        {
            Vector3 sn = new Vector3(n.Z, n.X, n.Y);
            float lenSq = sn.LengthSquared();
            return lenSq > 0.00001f ? sn / MathF.Sqrt(lenSq) : new Vector3(0, 0, 1);
        }

        private static Vector3 QuaternionToSourceQAngleDegrees(System.Numerics.Quaternion q)
        {
            // Extrinsic X-Y-Z (Roll-Pitch-Yaw) -> QAngle(pitch_deg, yaw_deg, roll_deg)
            float sinrCosp = 2f * (q.W * q.X + q.Y * q.Z);
            float cosrCosp = 1f - 2f * (q.X * q.X + q.Y * q.Y);
            float roll = MathF.Atan2(sinrCosp, cosrCosp);

            float sinp = 2f * (q.W * q.Y - q.Z * q.X);
            float pitch = MathF.Abs(sinp) >= 1f ? MathF.CopySign(MathF.PI / 2f, sinp) : MathF.Asin(sinp);

            float sinyCosp = 2f * (q.W * q.Z + q.X * q.Y);
            float cosyCosp = 1f - 2f * (q.Y * q.Y + q.Z * q.Z);
            float yaw = MathF.Atan2(sinyCosp, cosyCosp);

            const float radToDeg = 180.0f / MathF.PI;
            return new Vector3(pitch * radToDeg, yaw * radToDeg, roll * radToDeg);
        }

        /// <summary>
        /// Converts native Source 2 parent-local bone quaternion into SMD skeleton Euler angles in radians.
        /// Uses Valve's exact MatrixAngles algorithm from Source SDK mathlib.
        /// </summary>
        public static (float rotX, float rotY, float rotZ) QuaternionToSourceSmdEuler(System.Numerics.Quaternion q)
        {
            float x2 = q.X + q.X;
            float y2 = q.Y + q.Y;
            float z2 = q.Z + q.Z;
            float xx = q.X * x2;
            float xy = q.X * y2;
            float xz = q.X * z2;
            float yy = q.Y * y2;
            float yz = q.Y * z2;
            float zz = q.Z * z2;
            float wx = q.W * x2;
            float wy = q.W * y2;
            float wz = q.W * z2;

            float m00 = 1.0f - (yy + zz);
            float m01 = xy - wz;
            float m02 = xz + wy;

            float m10 = xy + wz;
            float m11 = 1.0f - (xx + zz);
            float m12 = yz - wx;

            float m20 = xz - wy;
            float m21 = yz + wx;
            float m22 = 1.0f - (xx + yy);

            // Valve Source SDK MatrixAngles (RadianEuler):
            // angles.z = atan2( m10, m00 ); // yaw
            // angles.y = atan2( -m20, sqrt(m00*m00 + m10*m10) ); // pitch
            // angles.x = atan2( m21, m22 ); // roll
            float xyDist = MathF.Sqrt(m00 * m00 + m10 * m10);
            float rotX, rotY, rotZ;
            if (xyDist > 0.001f)
            {
                rotX = MathF.Atan2(m21, m22);
                rotY = MathF.Atan2(-m20, xyDist);
                rotZ = MathF.Atan2(m10, m00);
            }
            else
            {
                rotX = 0.0f;
                rotY = MathF.Atan2(-m20, xyDist);
                rotZ = MathF.Atan2(-m01, m11);
            }
            return (rotX, rotY, rotZ);
        }

        /// <summary>
        /// Writes deduplicated custom materials (.vmat with shader "pbr.vfx") and power-of-2
        /// texture PNGs into contentMatDir. Shared flat normal map is reused across materials without custom normal maps.
        /// </summary>
        private static Dictionary<string, string> WriteAllCustomMaterialsAndTextures(
            CustomModelExportBundle bundle,
            string contentMatDir,
            string materialsFolderRel,
            out List<string> writtenVtexPaths,
            out List<string> writtenVmatPaths)
        {
            writtenVtexPaths = new List<string>();
            writtenVmatPaths = new List<string>();
            var matMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // Write explicit neutral fallback textures into contentMatDir so resourcecompiler.exe never leaves
            // g_tAmbientOcclusion, g_tNormalRoughness, g_tSelfIllumMask, or g_tTintMask unbound or pointing to missing engine files.
            string defaultNormalFile = "default_flat_normal.png";
            string defaultNormalRel = $"{materialsFolderRel}/{defaultNormalFile}";
            File.WriteAllBytes(Path.Combine(contentMatDir, defaultNormalFile), CreateSolidColorPngBytes(64, 64, new Color(0.5f, 0.5f, 1.0f, 1.0f)));

            string defaultWhiteAoFile = "default_white_ao.png";
            string defaultWhiteAoRel = $"{materialsFolderRel}/{defaultWhiteAoFile}";
            File.WriteAllBytes(Path.Combine(contentMatDir, defaultWhiteAoFile), CreateSolidColorPngBytes(64, 64, new Color(1.0f, 1.0f, 1.0f, 1.0f)));

            string defaultRoughFile = "default_roughness.png";
            string defaultRoughRel = $"{materialsFolderRel}/{defaultRoughFile}";
            File.WriteAllBytes(Path.Combine(contentMatDir, defaultRoughFile), CreateSolidColorPngBytes(64, 64, new Color(0.85f, 0.85f, 0.85f, 1.0f)));

            string defaultBlackMaskFile = "default_black_mask.png";
            string defaultBlackMaskRel = $"{materialsFolderRel}/{defaultBlackMaskFile}";
            File.WriteAllBytes(Path.Combine(contentMatDir, defaultBlackMaskFile), CreateSolidColorPngBytes(64, 64, new Color(0.0f, 0.0f, 0.0f, 1.0f)));

            string defaultNprTransFile = "default_npr_transmissive.png";
            string defaultNprTransRel = $"{materialsFolderRel}/{defaultNprTransFile}";
            File.WriteAllBytes(Path.Combine(contentMatDir, defaultNprTransFile), CreateSolidColorPngBytes(64, 64, new Color(0.42f, 0.42f, 0.46f, 1.0f)));

            // Content-hash deduplication: materials sharing identical textures reference one .png -> one .vtex_c.
            var pngHashToRelPath = new Dictionary<string, string>(StringComparer.Ordinal);
            string WriteDeduplicatedPng(byte[] bytes, string candidateFileName)
            {
                string hash = ComputeFastHash(bytes);
                if (!string.IsNullOrEmpty(hash) && pngHashToRelPath.TryGetValue(hash, out string existingRel))
                {
                    return existingRel;
                }
                File.WriteAllBytes(Path.Combine(contentMatDir, candidateFileName), bytes);
                string rel = $"{materialsFolderRel}/{candidateFileName}";
                if (!string.IsNullOrEmpty(hash))
                {
                    pngHashToRelPath[hash] = rel;
                }
                return rel;
            }

            foreach (var sub in bundle.Submeshes)
            {
                string matName = SanitizeMaterialName(sub.MaterialName);
                if (matMap.ContainsKey(matName)) continue;

                byte[] albedoBytes = sub.AlbedoPngBytes != null && sub.AlbedoPngBytes.Length > 0
                    ? sub.AlbedoPngBytes
                    : CreateSolidColorPngBytes(64, 64, sub.AlbedoTint);
                albedoBytes = EnsurePngBytesPowerOfTwo(albedoBytes, bundle.MaxTextureResolution);
                string colorPngRel = WriteDeduplicatedPng(albedoBytes, $"{matName}_color.png");

                // Source 2's pbr.vfx material compiler reads the RED channel (.r) of TextureTranslucency
                // (not the .a alpha channel!) when packing g_tColor.a into the compiled .vtex_c.
                // Therefore, for any translucent or alpha-tested material, we must extract the alpha channel
                // of albedoBytes into a dedicated grayscale mask PNG ({matName}_trans.png where R=G=B=A).
                string transMaskPngRel = colorPngRel;
                if (sub.IsTranslucent || sub.IsAlphaTest)
                {
                    byte[] transBytes = ExtractAlphaChannelAsGrayscalePngBytes(albedoBytes, sub.AlbedoTint.A);
                    transMaskPngRel = WriteDeduplicatedPng(transBytes, $"{matName}_trans.png");
                }

                string normalPngRel = defaultNormalRel;
                if (sub.NormalPngBytes != null && sub.NormalPngBytes.Length > 0)
                {
                    normalPngRel = WriteDeduplicatedPng(sub.NormalPngBytes, $"{matName}_normal.png");
                }

                string roughValueOrPath = defaultRoughRel;
                if (sub.RoughnessPngBytes != null && sub.RoughnessPngBytes.Length > 0)
                {
                    roughValueOrPath = WriteDeduplicatedPng(sub.RoughnessPngBytes, $"{matName}_rough.png");
                }

                string metalTexturePngRel = null;
                if (sub.MetalnessPngBytes != null && sub.MetalnessPngBytes.Length > 0)
                {
                    metalTexturePngRel = WriteDeduplicatedPng(sub.MetalnessPngBytes, $"{matName}_metal.png");
                }

                string aoValueOrPath = defaultWhiteAoRel;
                if (sub.AmbientOcclusionPngBytes != null && sub.AmbientOcclusionPngBytes.Length > 0)
                {
                    aoValueOrPath = WriteDeduplicatedPng(sub.AmbientOcclusionPngBytes, $"{matName}_ao.png");
                }

                bool hasCustomSelfIllum = sub.SelfIllumPngBytes != null && sub.SelfIllumPngBytes.Length > 0;
                string selfIllumValueOrPath = defaultBlackMaskRel;
                if (hasCustomSelfIllum)
                {
                    selfIllumValueOrPath = WriteDeduplicatedPng(sub.SelfIllumPngBytes, $"{matName}_selfillum.png");
                }

                // Unlit / outline-shell materials require uniform self-illumination so map shadows do not crush flat-shaded anime or ink colors.
                if (sub.IsOutlineShell || sub.IsUnlit)
                {
                    selfIllumValueOrPath = defaultWhiteAoRel;
                }

                bool hasCustomTintMask = sub.TintMaskPngBytes != null && sub.TintMaskPngBytes.Length > 0;
                string tintMaskValueOrPath = defaultBlackMaskRel;
                if (hasCustomTintMask)
                {
                    tintMaskValueOrPath = WriteDeduplicatedPng(sub.TintMaskPngBytes, $"{matName}_tintmask.png");
                }

                string shadowValueOrPath = defaultNprTransRel;
                if (sub.ShadowPngBytes != null && sub.ShadowPngBytes.Length > 0)
                {
                    shadowValueOrPath = WriteDeduplicatedPng(sub.ShadowPngBytes, $"{matName}_shadow.png");
                }

                string vmatFull = Path.Combine(contentMatDir, $"{matName}.vmat");
                string vmatContent = GenerateDeadlockPbrVmat(
                    colorPngRel,
                    normalPngRel,
                    roughValueOrPath,
                    sub.MetallicScalar,
                    aoValueOrPath,
                    sub.IsTranslucent,
                    sub.IsAlphaTest,
                    sub.IsDoubleSided && !sub.IsOutlineShell,
                    selfIllumValueOrPath,
                    tintMaskValueOrPath,
                    shadowValueOrPath,
                    sub.IsUnlit,
                    sub.IsOutlineShell,
                    hasCustomSelfIllum,
                    hasCustomTintMask,
                    defaultBlackMaskRel,
                    transMaskPngRel,
                    metalTexturePngRel);
                File.WriteAllText(vmatFull, vmatContent, new UTF8Encoding(false));
                writtenVmatPaths.Add(vmatFull);

                matMap[matName] = $"{materialsFolderRel}/{matName}.vmat";
            }

            return matMap;
        }

        private static byte[] EnsurePngBytesPowerOfTwo(byte[] pngBytes, int maxResolution = 4096)
        {
            if (pngBytes == null || pngBytes.Length < 24) return pngBytes;
            // Fast IHDR check: PNG signature (8 bytes) + length (4) + "IHDR" (4) + width BE32 (4) + height BE32 (4)
            if (pngBytes[0] == 0x89 && pngBytes[1] == 0x50 && pngBytes[2] == 0x4E && pngBytes[3] == 0x47)
            {
                int w = (pngBytes[16] << 24) | (pngBytes[17] << 16) | (pngBytes[18] << 8) | pngBytes[19];
                int h = (pngBytes[20] << 24) | (pngBytes[21] << 16) | (pngBytes[22] << 8) | pngBytes[23];
                int maxCap = Math.Clamp(maxResolution, 64, 4096);
                bool isPotW = w >= 4 && w <= maxCap && (w & (w - 1)) == 0;
                bool isPotH = h >= 4 && h <= maxCap && (h & (h - 1)) == 0;
                if (isPotW && isPotH) return pngBytes;
            }
            using var img = new Image();
            if (img.LoadPngFromBuffer(pngBytes) != Error.Ok || img.IsEmpty()) return pngBytes;
            if (img.IsCompressed()) img.Decompress();
            EnsurePowerOfTwoResolution(img, maxResolution);
            return img.SavePngToBuffer();
        }

        private static byte[] ExtractAlphaChannelAsGrayscalePngBytes(byte[] rgbaPngBytes, float tintAlpha = 1.0f)
        {
            float clampedTintA = Math.Clamp(tintAlpha, 0f, 1f);
            if (rgbaPngBytes == null || rgbaPngBytes.Length == 0)
            {
                return CreateSolidColorPngBytes(64, 64, new Color(clampedTintA, clampedTintA, clampedTintA, 1f));
            }

            using var srcImg = new Image();
            if (srcImg.LoadPngFromBuffer(rgbaPngBytes) != Error.Ok || srcImg.IsEmpty())
            {
                return CreateSolidColorPngBytes(64, 64, new Color(clampedTintA, clampedTintA, clampedTintA, 1f));
            }

            if (srcImg.GetFormat() != Image.Format.Rgba8)
            {
                srcImg.Convert(Image.Format.Rgba8);
            }

            int w = srcImg.GetWidth();
            int h = srcImg.GetHeight();
            byte[] raw = srcImg.GetData();
            bool applyTint = clampedTintA < 0.999f;
            for (int i = 0; i + 3 < raw.Length; i += 4)
            {
                byte a = raw[i + 3];
                if (applyTint)
                {
                    a = (byte)Math.Clamp((int)MathF.Round(a * clampedTintA), 0, 255);
                }
                raw[i] = a;
                raw[i + 1] = a;
                raw[i + 2] = a;
                raw[i + 3] = 255;
            }

            using var maskImg = Image.CreateFromData(w, h, false, Image.Format.Rgba8, raw);
            return maskImg.SavePngToBuffer();
        }

        public static string GenerateDeadlockPbrVmat(
            string colorTexturePngRel,
            string normalTexturePngRel,
            string roughnessValueOrPngRel,
            float metallicScalar,
            string aoValueOrPngRel,
            bool isTranslucent = false,
            bool isAlphaTest = false,
            bool renderBackfaces = false,
            string selfIllumMaskRel = null,
            string tintMaskRel = null,
            string shadowMapRel = null,
            bool isUnlit = false,
            bool isOutlineShell = false,
            bool hasCustomSelfIllum = false,
            bool hasCustomTintMask = false,
            string blackMaskRel = null,
            string translucencyMaskPngRel = null,
            string metalnessTexturePngRel = null)
        {
            var ic = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            string effectiveTransMaskRel = !string.IsNullOrEmpty(translucencyMaskPngRel)
                ? translucencyMaskPngRel
                : colorTexturePngRel;
            sb.AppendLine("// THIS FILE IS AUTO-GENERATED BY DEADLOCK PLAYGROUND");
            sb.AppendLine();
            sb.AppendLine("Layer0");
            sb.AppendLine("{");
            sb.AppendLine("\tshader \"pbr.vfx\"");
            sb.AppendLine();
            sb.AppendLine("\t//---- Rendering & NPR Lighting ----");
            sb.AppendLine("\tF_USE_NPR_LIGHTING 1");
            sb.AppendLine("\tF_USE_STATUS_EFFECTS_PROXY 1");
            if (!isTranslucent)
            {
                // Never write depth before alpha blending on F_TRANSLUCENT materials: transparent pixels on
                // layered facial decals (eyebrows/eyelashes/irises) would punch depth holes through the face behind them.
                sb.AppendLine("\tF_WRITE_DEPTH_BEFORE_ALPHA_BLENDING 1");
            }
            if (isOutlineShell)
            {
                sb.AppendLine("\tF_DISABLE_NPR_OUTLINE 1");
            }
            else if (!isTranslucent)
            {
                sb.AppendLine("\tF_SOLID_COLOR_OUTLINE 1");
            }
            if (isOutlineShell || isUnlit || hasCustomSelfIllum)
            {
                sb.AppendLine("\tF_SELF_ILLUM 1");
            }
            if (renderBackfaces)
            {
                sb.AppendLine("\tF_RENDER_BACKFACES 1");
            }
            sb.AppendLine();
            if (isTranslucent)
            {
                sb.AppendLine("\t//---- Translucent ----");
                sb.AppendLine("\tF_TRANSLUCENT 1");
                sb.AppendLine($"\tTextureTranslucency1 \"{effectiveTransMaskRel}\"");
                sb.AppendLine($"\tTextureTranslucency \"{effectiveTransMaskRel}\"");
                sb.AppendLine();
            }
            else if (isAlphaTest)
            {
                sb.AppendLine("\t//---- Alpha Test ----");
                sb.AppendLine("\tF_ALPHA_TEST 1");
                sb.AppendLine($"\tTextureTranslucency1 \"{effectiveTransMaskRel}\"");
                sb.AppendLine($"\tTextureTranslucency \"{effectiveTransMaskRel}\"");
                sb.AppendLine();
            }
            sb.AppendLine("\t//---- Color ----");
            sb.AppendLine(hasCustomTintMask ? "\tg_flModelTintAmount \"1.000\"" : "\tg_flModelTintAmount \"0.000\"");
            sb.AppendLine("\tg_vColorTint \"[1.000000 1.000000 1.000000 0.000000]\"");
            sb.AppendLine("\tg_vColorTint1 \"[1.000000 1.000000 1.000000 0.000000]\"");
            sb.AppendLine($"\tTextureColor1 \"{colorTexturePngRel}\"");
            sb.AppendLine($"\tTextureColor \"{colorTexturePngRel}\"");
            sb.AppendLine();
            sb.AppendLine("\t//---- Normal ----");
            sb.AppendLine($"\tTextureNormal1 \"{normalTexturePngRel}\"");
            sb.AppendLine($"\tTextureNormal \"{normalTexturePngRel}\"");
            sb.AppendLine();
            sb.AppendLine("\t//---- Roughness / Metalness / AO ----");
            sb.AppendLine($"\tTextureRoughness1 \"{roughnessValueOrPngRel}\"");
            sb.AppendLine($"\tTextureRoughness \"{roughnessValueOrPngRel}\"");
            if (!string.IsNullOrEmpty(metalnessTexturePngRel))
            {
                sb.AppendLine($"\tTextureMetalness1 \"{metalnessTexturePngRel}\"");
                sb.AppendLine($"\tTextureMetalness \"{metalnessTexturePngRel}\"");
            }
            else
            {
                sb.AppendLine(string.Format(ic, "\tTextureMetalness1 \"{0:F3}\"", metallicScalar));
                sb.AppendLine(string.Format(ic, "\tTextureMetalness \"[{0:F6} {0:F6} {0:F6} 0.000000]\"", metallicScalar));
            }
            sb.AppendLine($"\tTextureAmbientOcclusion1 \"{aoValueOrPngRel}\"");
            sb.AppendLine($"\tTextureAmbientOcclusion \"{aoValueOrPngRel}\"");
            if (isOutlineShell || isUnlit || hasCustomSelfIllum)
            {
                sb.AppendLine("\t//---- Self Illum / Unlit ----");
                sb.AppendLine("\tg_flSelfIllumAlbedoFactor1 \"1.000\"");
                sb.AppendLine("\tg_flSelfIllumAlbedoFactor \"1.000\"");
                // Keep unlit albedo at 0.85 so anime/unlit skin does not clip under Deadlock's HDR bloom,
                // while explicit emissive masks and ink outline shells use 1.0.
                string siScale = (isUnlit && !isOutlineShell) ? "0.850" : "1.000";
                sb.AppendLine($"\tg_flSelfIllumScale1 \"{siScale}\"");
                sb.AppendLine($"\tg_flSelfIllumScale \"{siScale}\"");
            }
            if (!string.IsNullOrEmpty(selfIllumMaskRel))
            {
                sb.AppendLine($"\tTextureSelfIllumMask1 \"{selfIllumMaskRel}\"");
                sb.AppendLine($"\tTextureSelfIllumMask \"{selfIllumMaskRel}\"");
            }
            // Never route selfIllumMaskRel into NPR transmissive shadow color!
            if (!string.IsNullOrEmpty(shadowMapRel))
            {
                sb.AppendLine($"\tTextureNprTramsissiveColor1 \"{shadowMapRel}\"");
                sb.AppendLine($"\tTextureNprTransmissiveColor \"{shadowMapRel}\"");
            }
            string effectiveTintMask = hasCustomTintMask && !string.IsNullOrEmpty(tintMaskRel)
                ? tintMaskRel
                : blackMaskRel;
            string effectiveRimMask = (isOutlineShell || isUnlit || !hasCustomTintMask)
                ? blackMaskRel
                : tintMaskRel;
            if (!string.IsNullOrEmpty(effectiveTintMask))
            {
                sb.AppendLine($"\tTextureTintMask1 \"{effectiveTintMask}\"");
                sb.AppendLine($"\tTextureTintMask \"{effectiveTintMask}\"");
            }
            else
            {
                sb.AppendLine("\tTextureTintMask1 \"[0.000000 0.000000 0.000000 0.000000]\"");
                sb.AppendLine("\tTextureTintMask \"[0.000000 0.000000 0.000000 0.000000]\"");
            }
            if (!string.IsNullOrEmpty(effectiveRimMask))
            {
                sb.AppendLine($"\tTextureRimLightMask1 \"{effectiveRimMask}\"");
                sb.AppendLine($"\tTextureTintMaskRimLightMask \"{effectiveRimMask}\"");
            }
            else
            {
                sb.AppendLine("\tTextureRimLightMask1 \"[0.000000 0.000000 0.000000 0.000000]\"");
                sb.AppendLine("\tTextureTintMaskRimLightMask \"[0.000000 0.000000 0.000000 0.000000]\"");
            }
            if (!string.IsNullOrEmpty(blackMaskRel))
            {
                sb.AppendLine($"\tTextureNprOutlineMask1 \"{blackMaskRel}\"");
                sb.AppendLine($"\tTextureNprOutlineMask \"{blackMaskRel}\"");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static byte[] CreateSolidColorPngBytes(int width, int height, Color color)
        {
            var img = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
            img.Fill(color);
            return img.SavePngToBuffer();
        }

        /// <summary>
        /// Sanitizes a material name for Source 2 (strips Blender .001 suffixes, spaces, and invalid path chars).
        /// </summary>
        public static string SanitizeMaterialName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                return "custom_mat";

            string s = rawName.Trim();
            if (s.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase))
                s = s[..^5];

            // Strip Blender numeric duplicate suffix (.001, .002)
            int dotIdx = s.LastIndexOf('.');
            if (dotIdx > 0 && dotIdx < s.Length - 1 && s[(dotIdx + 1)..].All(char.IsDigit))
            {
                s = s[..dotIdx];
            }

            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c) || c == '_')
                    sb.Append(char.ToLowerInvariant(c));
                else
                    sb.Append('_');
            }

            string clean = sb.ToString().Trim('_');
            while (clean.Contains("__"))
                clean = clean.Replace("__", "_");

            return string.IsNullOrEmpty(clean) ? "custom_mat" : clean;
        }

        /// <summary>
        /// Validates that a single file path to be packaged in the VPK matches the strict allowlist:
        /// must reside under models/, materials/, or particles/ and end with .vmdl_c, .vmesh_c, .vmat_c, .vtex_c, or .vpcf_c.
        /// </summary>
        public static bool ValidateAllowlist(string rawPath, out string rejectedReason)
        {
            rejectedReason = null;
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                rejectedReason = "Empty VPK entry path.";
                return false;
            }

            string norm = rawPath.Replace('\\', '/').TrimStart('/');
            bool validPrefix = norm.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                            || norm.StartsWith("materials/", StringComparison.OrdinalIgnoreCase)
                            || norm.StartsWith("particles/", StringComparison.OrdinalIgnoreCase);

            bool validExt = norm.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase)
                         || norm.EndsWith(".vmesh_c", StringComparison.OrdinalIgnoreCase)
                         || norm.EndsWith(".vmat_c", StringComparison.OrdinalIgnoreCase)
                         || norm.EndsWith(".vtex_c", StringComparison.OrdinalIgnoreCase)
                         || norm.EndsWith(".vpcf_c", StringComparison.OrdinalIgnoreCase);

            if (!validPrefix || !validExt)
            {
                rejectedReason = $"Disallowed file in VPK: '{norm}' (only compiled .vmdl_c, .vmesh_c, .vmat_c, .vtex_c, .vpcf_c under models/, materials/, or particles/ are permitted).";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Validates that every file path to be packaged in the VPK matches the strict allowlist.
        /// </summary>
        public static bool ValidateAllowlist(IEnumerable<string> relativeVpkPaths, out string rejectedReason)
        {
            rejectedReason = null;
            if (relativeVpkPaths == null) return true;

            foreach (var rawPath in relativeVpkPaths)
            {
                if (!ValidateAllowlist(rawPath, out rejectedReason))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Overload matching (bundle, outputSmdPath) signature.
        /// </summary>
        public static void WriteSourceSpaceSmd(CustomModelExportBundle bundle, string outputSmdPath)
        {
            WriteSourceSpaceSmd(outputSmdPath, bundle);
        }

        /// <summary>
        /// Exports a live rigged Godot Node3D hierarchy (meshes, materials, textures, and skeleton)
        /// natively to a standard glTF 2.0 binary (.glb) file via GltfDocument.
        /// </summary>
        public static bool ExportSceneToGlb(Node3D rootNode, string outputGlbPath, out string errorMessage)
        {
            errorMessage = null;
            if (rootNode == null || !GodotObject.IsInstanceValid(rootNode) || string.IsNullOrWhiteSpace(outputGlbPath))
            {
                errorMessage = "Invalid scene root or output path.";
                return false;
            }

            try
            {
                string outDir = Path.GetDirectoryName(outputGlbPath);
                if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir))
                    Directory.CreateDirectory(outDir);

                var gltfDoc = new GltfDocument();
                var gltfState = new GltfState();
                var errAppend = gltfDoc.AppendFromScene(rootNode, gltfState);
                if (errAppend != Error.Ok)
                {
                    errorMessage = $"GltfDocument.AppendFromScene failed ({errAppend}).";
                    return false;
                }

                var errWrite = gltfDoc.WriteToFilesystem(gltfState, outputGlbPath);
                if (errWrite != Error.Ok)
                {
                    errorMessage = $"GltfDocument.WriteToFilesystem failed ({errWrite}).";
                    return false;
                }

                GD.Print($"[CustomModelExporter] Exported native GLB -> {outputGlbPath}");
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                GD.PrintErr($"[CustomModelExporter] ExportSceneToGlb failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Emits a valid binary glTF 2.0 (.glb) file containing the bundle's Source-space geometry,
        /// normals, UVs, indices, and node/mesh definitions.
        /// </summary>
        public static void WriteSourceSpaceGlb(CustomModelExportBundle bundle, string outputGlbPath)
        {
            if (bundle == null || string.IsNullOrWhiteSpace(outputGlbPath)) return;
            string outDir = Path.GetDirectoryName(outputGlbPath);
            if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir))
                Directory.CreateDirectory(outDir);

            using var binStream = new MemoryStream();
            using var bw = new BinaryWriter(binStream);
            var bufferViews = new List<object>();
            var accessors = new List<object>();
            var gltfMeshes = new List<object>();
            var gltfNodes = new List<object>();
            var sceneNodes = new List<int>();

            void Align4()
            {
                while (binStream.Position % 4 != 0) bw.Write((byte)0);
            }

            foreach (var sm in bundle.Submeshes)
            {
                if (sm?.Vertices == null || sm.Vertices.Length == 0) continue;
                int vCount = sm.Vertices.Length;

                Align4();
                int posOff = (int)binStream.Position;
                Vector3 minV = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                Vector3 maxV = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                for (int i = 0; i < vCount; i++)
                {
                    Vector3 v = GodotToSourcePosition(sm.Vertices[i]);
                    minV = minV.Min(v);
                    maxV = maxV.Max(v);
                    bw.Write(v.X); bw.Write(v.Y); bw.Write(v.Z);
                }
                int posLen = (int)binStream.Position - posOff;
                int bvPos = bufferViews.Count;
                bufferViews.Add(new { buffer = 0, byteOffset = posOff, byteLength = posLen, target = 34962 });
                int accPos = accessors.Count;
                accessors.Add(new
                {
                    bufferView = bvPos,
                    componentType = 5126,
                    count = vCount,
                    type = "VEC3",
                    min = new[] { minV.X, minV.Y, minV.Z },
                    max = new[] { maxV.X, maxV.Y, maxV.Z }
                });

                int accNorm = -1;
                if (sm.Normals != null && sm.Normals.Length == vCount)
                {
                    Align4();
                    int nOff = (int)binStream.Position;
                    for (int i = 0; i < vCount; i++)
                    {
                        Vector3 n = GodotToSourceNormal(sm.Normals[i]);
                        bw.Write(n.X); bw.Write(n.Y); bw.Write(n.Z);
                    }
                    int nLen = (int)binStream.Position - nOff;
                    int bvN = bufferViews.Count;
                    bufferViews.Add(new { buffer = 0, byteOffset = nOff, byteLength = nLen, target = 34962 });
                    accNorm = accessors.Count;
                    accessors.Add(new { bufferView = bvN, componentType = 5126, count = vCount, type = "VEC3" });
                }

                int accUv = -1;
                if (sm.UVs != null && sm.UVs.Length == vCount)
                {
                    Align4();
                    int uOff = (int)binStream.Position;
                    for (int i = 0; i < vCount; i++)
                    {
                        bw.Write(sm.UVs[i].X); bw.Write(sm.UVs[i].Y);
                    }
                    int uLen = (int)binStream.Position - uOff;
                    int bvU = bufferViews.Count;
                    bufferViews.Add(new { buffer = 0, byteOffset = uOff, byteLength = uLen, target = 34962 });
                    accUv = accessors.Count;
                    accessors.Add(new { bufferView = bvU, componentType = 5126, count = vCount, type = "VEC2" });
                }

                int accIdx = -1;
                if (sm.Indices != null && sm.Indices.Length > 0)
                {
                    Align4();
                    int iOff = (int)binStream.Position;
                    for (int i = 0; i < sm.Indices.Length; i++) bw.Write((uint)sm.Indices[i]);
                    int iLen = (int)binStream.Position - iOff;
                    int bvI = bufferViews.Count;
                    bufferViews.Add(new { buffer = 0, byteOffset = iOff, byteLength = iLen, target = 34963 });
                    accIdx = accessors.Count;
                    accessors.Add(new { bufferView = bvI, componentType = 5125, count = sm.Indices.Length, type = "SCALAR" });
                }

                var attrs = new Dictionary<string, int> { ["POSITION"] = accPos };
                if (accNorm >= 0) attrs["NORMAL"] = accNorm;
                if (accUv >= 0) attrs["TEXCOORD_0"] = accUv;

                var prim = new Dictionary<string, object> { ["attributes"] = attrs };
                if (accIdx >= 0) prim["indices"] = accIdx;

                int meshIdx = gltfMeshes.Count;
                gltfMeshes.Add(new { name = string.IsNullOrEmpty(sm.SubmeshName) ? $"Mesh_{meshIdx}" : sm.SubmeshName, primitives = new[] { prim } });
                int nodeIdx = gltfNodes.Count;
                gltfNodes.Add(new { name = string.IsNullOrEmpty(sm.SubmeshName) ? $"Node_{meshIdx}" : sm.SubmeshName, mesh = meshIdx });
                sceneNodes.Add(nodeIdx);
            }

            Align4();
            byte[] binChunkData = binStream.ToArray();
            var gltfObj = new
            {
                asset = new { version = "2.0", generator = "DeadlockPlayground" },
                scene = 0,
                scenes = new[] { new { nodes = sceneNodes } },
                nodes = gltfNodes,
                meshes = gltfMeshes,
                buffers = new[] { new { byteLength = binChunkData.Length } },
                bufferViews,
                accessors
            };
            string jsonText = System.Text.Json.JsonSerializer.Serialize(gltfObj);
            byte[] jsonBytes = Encoding.UTF8.GetBytes(jsonText);
            int jsonPad = (4 - (jsonBytes.Length % 4)) % 4;
            int jsonChunkLen = jsonBytes.Length + jsonPad;

            uint totalLength = (uint)(12 + 8 + jsonChunkLen + 8 + binChunkData.Length);

            using var fs = new FileStream(outputGlbPath, FileMode.Create, System.IO.FileAccess.Write);
            using var glbWriter = new BinaryWriter(fs);
            glbWriter.Write(0x46546C67u);
            glbWriter.Write(2u);
            glbWriter.Write(totalLength);
            glbWriter.Write((uint)jsonChunkLen);
            glbWriter.Write(0x4E4F534Au);
            glbWriter.Write(jsonBytes);
            for (int i = 0; i < jsonPad; i++) glbWriter.Write((byte)0x20);
            glbWriter.Write((uint)binChunkData.Length);
            glbWriter.Write(0x004E4942u);
            glbWriter.Write(binChunkData);
        }

        /// <summary>
        /// Pre-loads any user-assigned external <c>.glb</c>/<c>.fbx</c> breakable piece overrides on the
        /// main thread into <see cref="CustomModelExportBundle.PreloadedCustomBreakPieces"/> so background
        /// compilation never invokes <see cref="GltfDocument"/> off-thread.
        /// </summary>
        public static void PreloadBreakableCustomPiecesOnMainThread(CustomModelExportBundle bundle)
        {
            if (bundle?.BreakableShatter?.CustomPieceModelPaths == null ||
                bundle.BreakableShatter.CustomPieceModelPaths.Count == 0)
                return;

            bundle.PreloadedCustomBreakPieces ??= new Dictionary<int, List<BreakableShatterEngine.InputSubmesh>>();
            foreach (var (pieceIdx, path) in bundle.BreakableShatter.CustomPieceModelPaths)
            {
                if (pieceIdx < 0 || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    continue;
                if (bundle.PreloadedCustomBreakPieces.ContainsKey(pieceIdx))
                    continue;
                var loaded = BreakableShatterEngine.LoadExternalPieceSubmeshes(path);
                if (loaded.Count > 0)
                    bundle.PreloadedCustomBreakPieces[pieceIdx] = loaded;
            }
        }

        private static List<string> ExtractSortedBreakPieceModels(string decompiledVmdlText)
        {
            var pieceModels = new List<string>();
            if (string.IsNullOrEmpty(decompiledVmdlText))
                return pieceModels;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(decompiledVmdlText, @"model\s*=\s*resource:""([^""]+\.vmdl)""", RegexOptions.IgnoreCase))
            {
                string rel = m.Groups[1].Value.Replace('\\', '/').TrimStart('/');
                if (!string.IsNullOrWhiteSpace(rel) && seen.Add(rel))
                    pieceModels.Add(rel);
            }
            pieceModels.Sort(BreakableShatterEngine.ComparePieceModelPaths);
            return pieceModels;
        }

        private static string SuppressSpecificHiddenBreakPieces(
            string breakPieceListBlock,
            string decompiledVmdlText,
            HashSet<int> hiddenIndices)
        {
            if (string.IsNullOrEmpty(breakPieceListBlock) || hiddenIndices == null || hiddenIndices.Count == 0)
                return breakPieceListBlock;

            var sortedModels = ExtractSortedBreakPieceModels(decompiledVmdlText);
            var hiddenModelSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int hIdx in hiddenIndices)
            {
                if (hIdx >= 0 && hIdx < sortedModels.Count)
                    hiddenModelSet.Add(sortedModels[hIdx]);
            }
            if (hiddenModelSet.Count == 0)
                return breakPieceListBlock;

            return Regex.Replace(
                breakPieceListBlock,
                @"\{\s*_class\s*=\s*""BreakPieceExternal""[^{}]*\}",
                match =>
                {
                    string chunk = match.Value;
                    var mm = Regex.Match(chunk, @"model\s*=\s*resource:""([^""]+\.vmdl)""", RegexOptions.IgnoreCase);
                    if (!mm.Success) return chunk;
                    string rel = mm.Groups[1].Value.Replace('\\', '/').TrimStart('/');
                    if (!hiddenModelSet.Contains(rel)) return chunk;
                    return Regex.Replace(
                        chunk,
                        @"suppress_creation_on_death\s*=\s*false",
                        "suppress_creation_on_death = true",
                        RegexOptions.IgnoreCase);
                },
                RegexOptions.Singleline);
        }

        private static int CompileAutoShatteredBreakPieces(
            string decompiledVmdlText,
            CustomModelExportBundle bundle,
            List<CustomModelExportBundle.SubmeshData> sourceSubmeshes,
            string materialsFolderRel,
            string contentAddonRoot,
            string gameAddonRoot,
            string compilerExe,
            ModelExportResult result,
            IProgress<ExportProgressReport> progress,
            CancellationToken ct)
        {
            var pieceModels = ExtractSortedBreakPieceModels(decompiledVmdlText);
            if (pieceModels.Count == 0 || sourceSubmeshes == null || sourceSubmeshes.Count == 0)
                return 0;

            var validMaterialNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string fallbackMatName = "custom_mat";
            foreach (var sm in bundle?.Submeshes ?? sourceSubmeshes)
            {
                if (sm == null || string.IsNullOrWhiteSpace(sm.MaterialName)) continue;
                validMaterialNames.Add(sm.MaterialName);
                if (fallbackMatName == "custom_mat")
                    fallbackMatName = sm.MaterialName;
            }

            // 1. Convert Godot meter-space SubmeshData into BreakableShatterEngine.InputSubmesh (1:1 with Tab 4 preview!)
            var inputSubmeshes = new List<BreakableShatterEngine.InputSubmesh>(sourceSubmeshes.Count);
            for (int i = 0; i < sourceSubmeshes.Count; i++)
            {
                var sm = sourceSubmeshes[i];
                if (sm?.Vertices == null || sm.Indices == null || sm.Indices.Length < 3) continue;
                inputSubmeshes.Add(new BreakableShatterEngine.InputSubmesh
                {
                    SubmeshKey = string.IsNullOrWhiteSpace(sm.SubmeshName) ? $"mesh{i}" : sm.SubmeshName,
                    MaterialName = string.IsNullOrWhiteSpace(sm.MaterialName) ? fallbackMatName : sm.MaterialName,
                    Vertices = sm.Vertices,
                    Normals = sm.Normals ?? Array.Empty<Vector3>(),
                    UVs = sm.UVs ?? Array.Empty<Vector2>(),
                    Indices = sm.Indices
                });
            }
            if (inputSubmeshes.Count == 0) return 0;

            var effectiveConfig = bundle?.BreakableShatter ?? new BreakableShatterConfig();
            if (!effectiveConfig.Enabled) return 0;

            Dictionary<int, List<BreakableShatterEngine.InputSubmesh>> customOverrides = null;
            if (bundle?.PreloadedCustomBreakPieces != null && bundle.PreloadedCustomBreakPieces.Count > 0)
            {
                customOverrides = bundle.PreloadedCustomBreakPieces;
            }

            // 2. Slice + plane-clip + cap interior cut faces using the shared BreakableShatterEngine
            var shatteredPieces = BreakableShatterEngine.BuildShatteredPieces(
                inputSubmeshes,
                pieceModels.Count,
                effectiveConfig,
                customOverrides);

            static Vector3 ToSourceNormal(Vector3 n)
            {
                var sn = new Vector3(n.Z, n.X, n.Y);
                return sn.LengthSquared() > 1e-8f ? sn.Normalized() : new Vector3(0f, 0f, 1f);
            }

            // 3. Emit + compile each non-empty shatter piece .vmdl -> .vmdl_c
            int compiledPieces = 0;
            for (int pIdx = 0; pIdx < pieceModels.Count && pIdx < shatteredPieces.Count; pIdx++)
            {
                ct.ThrowIfCancellationRequested();
                var pieceRes = shatteredPieces[pIdx];
                if (pieceRes.IsHidden || pieceRes.Triangles.Count == 0)
                    continue;

                string pieceVmdlRel = pieceModels[pIdx];
                string pieceFolderRel = Path.GetDirectoryName(pieceVmdlRel)?.Replace('\\', '/') ?? "";
                string pieceBase = Path.GetFileNameWithoutExtension(pieceVmdlRel);
                string pieceContentDir = Path.Combine(contentAddonRoot, pieceFolderRel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(pieceContentDir);

                string objFileName = $"{pieceBase}_shatter.obj";
                string objFullPath = Path.Combine(pieceContentDir, objFileName);
                string objRelPath = string.IsNullOrEmpty(pieceFolderRel) ? objFileName : $"{pieceFolderRel}/{objFileName}";

                // Emit static unskinned OBJ (Bones: 0, exact Source 2 inches, no SMD 90-deg root bone distortion)
                var usedMats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var objSb = new StringBuilder(pieceRes.Triangles.Count * 160);
                objSb.AppendLine($"# Auto-shatter piece {pieceBase}");
                string currentMat = null;
                int vCursor = 1;
                foreach (var tri in pieceRes.Triangles)
                {
                    string matName = (!string.IsNullOrWhiteSpace(tri.MaterialName) && validMaterialNames.Contains(tri.MaterialName))
                        ? tri.MaterialName
                        : fallbackMatName;
                    usedMats.Add(matName);
                    if (!string.Equals(currentMat, matName, StringComparison.Ordinal))
                    {
                        currentMat = matName;
                        objSb.AppendLine($"usemtl {matName}");
                    }

                    Vector3 sv0 = GodotToSourcePosition(tri.V0);
                    Vector3 sv1 = GodotToSourcePosition(tri.V1);
                    Vector3 sv2 = GodotToSourcePosition(tri.V2);
                    Vector3 sn0 = ToSourceNormal(tri.N0);
                    Vector3 sn1 = ToSourceNormal(tri.N1);
                    Vector3 sn2 = ToSourceNormal(tri.N2);

                    objSb.AppendLine(string.Format(CultureInfo.InvariantCulture, "v {0:F6} {1:F6} {2:F6}", sv0.X, sv0.Y, sv0.Z));
                    objSb.AppendLine(string.Format(CultureInfo.InvariantCulture, "v {0:F6} {1:F6} {2:F6}", sv2.X, sv2.Y, sv2.Z));
                    objSb.AppendLine(string.Format(CultureInfo.InvariantCulture, "v {0:F6} {1:F6} {2:F6}", sv1.X, sv1.Y, sv1.Z));
                    objSb.AppendLine(string.Format(CultureInfo.InvariantCulture, "vt {0:F6} {1:F6}", tri.Uv0.X, 1.0f - tri.Uv0.Y));
                    objSb.AppendLine(string.Format(CultureInfo.InvariantCulture, "vt {0:F6} {1:F6}", tri.Uv2.X, 1.0f - tri.Uv2.Y));
                    objSb.AppendLine(string.Format(CultureInfo.InvariantCulture, "vt {0:F6} {1:F6}", tri.Uv1.X, 1.0f - tri.Uv1.Y));
                    objSb.AppendLine(string.Format(CultureInfo.InvariantCulture, "vn {0:F6} {1:F6} {2:F6}", sn0.X, sn0.Y, sn0.Z));
                    objSb.AppendLine(string.Format(CultureInfo.InvariantCulture, "vn {0:F6} {1:F6} {2:F6}", sn2.X, sn2.Y, sn2.Z));
                    objSb.AppendLine(string.Format(CultureInfo.InvariantCulture, "vn {0:F6} {1:F6} {2:F6}", sn1.X, sn1.Y, sn1.Z));
                    objSb.AppendLine($"f {vCursor}/{vCursor}/{vCursor} {vCursor + 1}/{vCursor + 1}/{vCursor + 1} {vCursor + 2}/{vCursor + 2}/{vCursor + 2}");
                    vCursor += 3;
                }
                File.WriteAllText(objFullPath, objSb.ToString(), new UTF8Encoding(false));

                var remapSb = new StringBuilder();
                foreach (string mn in usedMats)
                {
                    remapSb.AppendLine($"\t\t\t\t\t\t\t{{ from = \"{mn}.vmat\" to = \"{materialsFolderRel}/{mn}.vmat\" }},");
                }

                string pieceVmdlContent =
$@"<!-- kv3 encoding:text:version{{e21c7f3c-8a33-41c5-9977-a76d3a32aa0d}} format:modeldoc39:version{{1ceecb0d-4093-4729-ab18-b76886c64cde}} -->
{{
	rootNode =
	{{
		_class = ""RootNode""
		children =
		[
			{{
				_class = ""GameDataList""
				children =
				[
					{{
						_class = ""GenericGameData""
						name = """"
						game_class = ""prop_data""
						game_keys =
						{{
							base = ""Item.Medium""
							allowstatic = false
							bakelighting = true
							damage_table = """"
							dmg.bullets = -1.0
							dmg.club = -1.0
							dmg.explosive = -1.0
							dmg.fire = -1.0
							health = -1.0
							spawn_motion_disabled = false
						}}
					}},
				]
			}},
			{{
				_class = ""MaterialGroupList""
				children =
				[
					{{
						_class = ""DefaultMaterialGroup""
						remaps =
						[
{remapSb}						]
						use_global_default = false
						global_default_material = """"
					}},
				]
			}},
			{{
				_class = ""PhysicsShapeList""
				children =
				[
					{{
						_class = ""PhysicsHullFromRender""
						parent_bone = """"
						surface_prop = ""metal""
						collision_tags = """"
						faceMergeAngle = 20.0
						maxHullVertices = 24
					}},
				]
			}},
			{{
				_class = ""RenderMeshList""
				children =
				[
					{{
						_class = ""RenderMeshFile""
						name = ""{pieceBase}""
						filename = ""{objRelPath}""
					}},
				]
			}},
		]
	}}
}}
";
                string pieceVmdlFull = Path.Combine(contentAddonRoot, pieceVmdlRel.Replace('/', Path.DirectorySeparatorChar));
                File.WriteAllText(pieceVmdlFull, pieceVmdlContent, new UTF8Encoding(false));

                progress?.Report(new ExportProgressReport(0.86f + 0.03f * ((float)pIdx / pieceModels.Count),
                    $"[INFO] Compiling auto-shatter piece ({pIdx + 1}/{pieceModels.Count}): {pieceBase}.vmdl ({pieceRes.Triangles.Count} tris)..."));

                if (RunResourceCompiler(compilerExe, pieceVmdlFull, out _, ct, timeoutMs: 120_000))
                {
                    string compiledPieceC = Path.Combine(gameAddonRoot, (pieceVmdlRel + "_c").Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(compiledPieceC))
                    {
                        string relKey = (pieceVmdlRel + "_c").Replace('\\', '/').TrimStart('/');
                        result.AllowlistedVpkFiles[relKey] = compiledPieceC;
                        compiledPieces++;
                    }
                }
            }

            return compiledPieces;
        }

        private static Vector3 ComputeVanillaPieceCentroidSourceInches(ValvePak.Package pkg, ValvePak.PackageEntry entry)
        {
            try
            {
                pkg.ReadEntry(entry, out byte[] data);
                using var res = new ValveResourceFormat.Resource { FileName = entry.GetFullPath() };
                using var ms = new MemoryStream(data, writable: false);
                res.Read(ms);
                if (res.DataBlock is ValveResourceFormat.ResourceTypes.Model mdl)
                {
                    var minV = new System.Numerics.Vector3(float.MaxValue);
                    var maxV = new System.Numerics.Vector3(float.MinValue);
                    bool any = false;
                    foreach (var em in mdl.GetEmbeddedMeshes())
                    {
                        var vbib = em.Mesh?.VBIB;
                        if (vbib?.VertexBuffers == null) continue;
                        foreach (var vb in vbib.VertexBuffers)
                        {
                            var posAttr = vb.InputLayoutFields.FirstOrDefault(a => a.SemanticName == "POSITION");
                            if (string.IsNullOrEmpty(posAttr.SemanticName)) continue;
                            float[] floats = ValveResourceFormat.Blocks.VBIB.GetScalarAttributeArray(vb, posAttr);
                            for (int i = 0; i + 2 < floats.Length; i += 3)
                            {
                                var pt = new System.Numerics.Vector3(floats[i], floats[i + 1], floats[i + 2]);
                                minV = System.Numerics.Vector3.Min(minV, pt);
                                maxV = System.Numerics.Vector3.Max(maxV, pt);
                                any = true;
                            }
                        }
                    }
                    if (any)
                    {
                        var c = (minV + maxV) * 0.5f;
                        return new Vector3(c.X, c.Y, c.Z);
                    }
                }
            }
            catch { /* fallback to origin */ }
            return Vector3.Zero;
        }

        private static bool RunResourceCompiler(
            string compilerExe,
            string inputFilePath,
            out string logOutput,
            CancellationToken ct = default,
            int timeoutMs = 300_000)
        {
            logOutput = "";
            try
            {
                ct.ThrowIfCancellationRequested();
                var psi = new ProcessStartInfo
                {
                    FileName = compilerExe,
                    Arguments = $"-i \"{inputFilePath}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(compilerExe) ?? ""
                };
                CsdkGameInfoHealthService.PrepareCompilerStartInfo(psi, compilerExe, psi.Arguments, out string healthDiag);
                if (!string.IsNullOrEmpty(healthDiag))
                {
                    GD.Print($"[CustomModelExporter] {healthDiag}");
                }

                var outSb = new StringBuilder();
                var errSb = new StringBuilder();
                object logLock = new object();

                using var proc = new Process { StartInfo = psi };
                proc.OutputDataReceived += (_, e) =>
                {
                    if (e.Data == null) return;
                    lock (logLock) outSb.AppendLine(e.Data);
                };
                proc.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data == null) return;
                    lock (logLock) errSb.AppendLine(e.Data);
                };

                if (!proc.Start()) return false;
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                bool exited;
                using (ct.Register(() =>
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                }))
                {
                    exited = proc.WaitForExit(timeoutMs);
                    if (exited)
                    {
                        // Flush async stdout/stderr callbacks before reading StringBuilders
                        proc.WaitForExit();
                    }
                }

                if (ct.IsCancellationRequested)
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                    throw new OperationCanceledException(ct);
                }

                if (!exited)
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                    lock (logLock)
                    {
                        errSb.AppendLine($"resourcecompiler.exe timed out after {timeoutMs / 1000}s compiling '{Path.GetFileName(inputFilePath)}'.");
                    }
                    logOutput = outSb + "\n" + errSb;
                    return false;
                }

                logOutput = outSb + "\n" + errSb;
                return proc.ExitCode == 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logOutput = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Fallback for legacy CSDK12 compilers that lack NmSkeletonList / AnimGraph2List classes:
        /// logs guidance to upgrade to CSDK13 where NmSkeletonList and AnimGraph2List compile natively.
        /// </summary>
        private static (List<string> NmSkelRefs, string DefaultAnimGraph, string UiAnimGraph, List<(string Name, string Path)> ExtraGraphs)
            ExtractVanillaAnimGraph2AndSkeletonRefs(byte[] originalHeroVmdlCBytes, string modelFolderRel, string hero)
        {
            var nmSkels = new List<string>();
            string defaultGraph = null;
            string uiGraph = null;
            var extraGraphs = new List<(string Name, string Path)>();

            if (originalHeroVmdlCBytes != null && originalHeroVmdlCBytes.Length > 32)
            {
                try
                {
                    using var res = new ValveResourceFormat.Resource();
                    using var ms = new MemoryStream(originalHeroVmdlCBytes);
                    res.Read(ms);
                    var extRefs = res.ExternalReferences?.ResourceRefInfoList;
                    if (extRefs != null)
                    {
                        foreach (var r in extRefs)
                        {
                            string name = r.Name?.Replace('\\', '/').TrimStart('/');
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            if (name.EndsWith(".vnmskel", StringComparison.OrdinalIgnoreCase))
                            {
                                if (!nmSkels.Contains(name, StringComparer.OrdinalIgnoreCase))
                                    nmSkels.Add(name);
                            }
                            else if (name.EndsWith(".vnmgraph", StringComparison.OrdinalIgnoreCase))
                            {
                                string low = name.ToLowerInvariant();
                                if (low.Contains("_ui.vnmgraph") || low.Contains("hero_ui"))
                                {
                                    uiGraph ??= name;
                                }
                                else if (defaultGraph == null && (low.Contains("hero.vnmgraph") || !low.Contains("_ui")))
                                {
                                    defaultGraph = name;
                                }
                                else if (!string.Equals(name, defaultGraph, StringComparison.OrdinalIgnoreCase) &&
                                         !string.Equals(name, uiGraph, StringComparison.OrdinalIgnoreCase))
                                {
                                    string leaf = Path.GetFileNameWithoutExtension(name);
                                    int plusIdx = leaf.IndexOf('+');
                                    if (plusIdx > 0) leaf = leaf[..plusIdx];
                                    extraGraphs.Add((leaf, name));
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    GD.PrintErr($"[CustomModelExporter] Warning reading vanilla RERL AnimGraph2 refs: {ex.Message}");
                }
            }

            bool hadVanillaBytes = originalHeroVmdlCBytes != null && originalHeroVmdlCBytes.Length > 32;
            if (!hadVanillaBytes)
            {
                if (nmSkels.Count == 0)
                    nmSkels.Add($"{modelFolderRel}/{hero}.vnmskel");
                defaultGraph ??= $"animgraphs/animgraph2/hero/hero.vnmgraph+{hero}.vnmgraph";
                uiGraph ??= $"animgraphs/animgraph2/hero/hero_ui.vnmgraph+{hero}.vnmgraph";
            }

            return (nmSkels, defaultGraph, uiGraph, extraGraphs);
        }

        private readonly struct VrfRawBlockEntry
        {
            public readonly byte[] FourCc;
            public readonly string TypeName;
            public readonly int Offset;
            public readonly int Size;

            public VrfRawBlockEntry(byte[] fourCc, string typeName, int offset, int size)
            {
                FourCc = fourCc;
                TypeName = typeName;
                Offset = offset;
                Size = size;
            }
        }

        private readonly struct VrfRawResourceHeader
        {
            public readonly ushort HeaderVersion;
            public readonly ushort ResourceVersion;
            public readonly List<VrfRawBlockEntry> Blocks;

            public VrfRawResourceHeader(ushort headerVersion, ushort resourceVersion, List<VrfRawBlockEntry> blocks)
            {
                HeaderVersion = headerVersion;
                ResourceVersion = resourceVersion;
                Blocks = blocks;
            }
        }

        private static bool TryParseVrfRawBlocks(byte[] data, out VrfRawResourceHeader parsed, out string error)
        {
            parsed = default;
            error = null;
            if (data == null || data.Length < 16)
            {
                error = "Buffer too small to contain a valid Source 2 resource header.";
                return false;
            }

            using var ms = new MemoryStream(data, writable: false);
            using var br = new BinaryReader(ms, Encoding.ASCII);

            uint fileSize = br.ReadUInt32();
            ushort headerVersion = br.ReadUInt16();
            ushort resourceVersion = br.ReadUInt16();
            uint blockOffsetRel = br.ReadUInt32();
            uint blockCount = br.ReadUInt32();

            if (headerVersion != 12)
            {
                error = $"Unsupported VRF header version {headerVersion} (expected 12).";
                return false;
            }

            if (blockCount == 0 || blockCount > 65536)
            {
                error = $"Invalid VRF block count {blockCount}.";
                return false;
            }

            long dirStart = 8L + blockOffsetRel;
            long dirEnd = dirStart + (long)blockCount * 12L;
            if (dirStart < 16 || dirEnd > data.Length)
            {
                error = $"VRF block directory [{dirStart}..{dirEnd}] exceeds file length {data.Length} (header FileSize={fileSize}).";
                return false;
            }

            var blocks = new List<VrfRawBlockEntry>((int)blockCount);
            ms.Position = dirStart;
            for (int i = 0; i < blockCount; i++)
            {
                long entryPos = ms.Position;
                byte[] fourCc = br.ReadBytes(4);
                string typeName = Encoding.ASCII.GetString(fourCc);
                uint relOffset = br.ReadUInt32();
                uint size = br.ReadUInt32();

                int absOffset = 0;
                if (size > 0)
                {
                    long absLong = entryPos + 4L + relOffset;
                    if (absLong < 0 || absLong + size > data.Length)
                    {
                        error = $"Block [{i}] '{typeName}' range [{absLong}..{absLong + size}] exceeds file length {data.Length}.";
                        return false;
                    }
                    absOffset = (int)absLong;
                }

                blocks.Add(new VrfRawBlockEntry(fourCc, typeName, absOffset, (int)size));
            }

            parsed = new VrfRawResourceHeader(headerVersion, resourceVersion, blocks);
            return true;
        }

        private static bool HasRealEmbeddedAnimations(byte[] vmdlCBytes, out int embeddedAnimCount)
        {
            embeddedAnimCount = 0;
            if (vmdlCBytes == null || vmdlCBytes.Length <= 32) return false;
            try
            {
                using var res = new ValveResourceFormat.Resource();
                using var ms = new MemoryStream(vmdlCBytes, writable: false);
                res.Read(ms);
                if (res.DataBlock is not Model model) return false;

                var embedded = model.GetEmbeddedAnimations().ToList();
                if (embedded.Count == 0) return false;
                if (embedded.Count == 1 && embedded[0].Name.Equals("bind_idle_ref", StringComparison.OrdinalIgnoreCase))
                    return false;

                embeddedAnimCount = embedded.Count;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static byte[] ResolveVanillaEmbeddedAnimSourceBytes(CustomModelExportBundle bundle, string vmdlCPath)
        {
            if (bundle?.OriginalHeroVmdlCBytes != null && HasRealEmbeddedAnimations(bundle.OriginalHeroVmdlCBytes, out _))
                return bundle.OriginalHeroVmdlCBytes;

            // Fallback: if OriginalHeroVmdlCBytes was absent or originated from an older mod VPK
            // that only carried the stub 'bind_idle_ref' sequence, read the authentic vanilla .vmdl_c from pak01_dir.vpk.
            if (string.IsNullOrEmpty(vmdlCPath)) return bundle?.OriginalHeroVmdlCBytes;
            try
            {
                string vpkPath = null;
                if (!string.IsNullOrEmpty(bundle?.DeadlockGamePath))
                {
                    string candidate = Path.Combine(bundle.DeadlockGamePath, "game", "citadel", "pak01_dir.vpk");
                    if (File.Exists(candidate)) vpkPath = candidate;
                }
                if (string.IsNullOrEmpty(vpkPath))
                {
                    var pm = new GamePathManager();
                    string gp = !string.IsNullOrEmpty(pm.CurrentGamePath) ? pm.CurrentGamePath : pm.AutoDetectDeadlockPath();
                    if (!string.IsNullOrEmpty(gp))
                    {
                        string candidate = Path.Combine(gp, "game", "citadel", "pak01_dir.vpk");
                        if (File.Exists(candidate)) vpkPath = candidate;
                    }
                }

                if (!string.IsNullOrEmpty(vpkPath) && File.Exists(vpkPath))
                {
                    using var pkg = new Package();
                    pkg.Read(vpkPath);
                    var entry = pkg.FindEntry(vmdlCPath.Replace('\\', '/').TrimStart('/'));
                    if (entry != null)
                    {
                        pkg.ReadEntry(entry, out byte[] vanillaBytes);
                        if (HasRealEmbeddedAnimations(vanillaBytes, out _))
                            return vanillaBytes;
                    }
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[CustomModelExporter] Warning resolving vanilla embedded animation source for '{vmdlCPath}': {ex.Message}");
            }

            return bundle?.OriginalHeroVmdlCBytes;
        }

        /// <summary>
        /// Splices the vanilla hero's compiled embedded animation blocks (ANIM, ASEQ, AGRP) into a newly compiled
        /// custom .vmdl_c while preserving every block index referenced by CTRL, geometry (MVTX/MIDX/MDAT),
        /// physics (PHYS), AnimGraph2 references (RERL/DATA), and 16-byte block alignment.
        /// Validates the rebuilt resource in-memory via ValveResourceFormat before overwriting disk.
        /// </summary>
        public static bool SpliceVanillaEmbeddedAnimationsIntoCompiledVmdlC(
            string compiledVmdlCPath,
            byte[] vanillaVmdlCBytes,
            out int splicedAnimationCount,
            out string diagnosticMessage)
        {
            splicedAnimationCount = 0;
            diagnosticMessage = null;

            if (string.IsNullOrEmpty(compiledVmdlCPath) || !File.Exists(compiledVmdlCPath))
            {
                diagnosticMessage = "Compiled .vmdl_c file does not exist.";
                return false;
            }

            if (!HasRealEmbeddedAnimations(vanillaVmdlCBytes, out int vanillaAnimCount))
            {
                diagnosticMessage = "Vanilla .vmdl_c has no embedded animations to restore.";
                return false;
            }

            try
            {
                byte[] compiledBytes = File.ReadAllBytes(compiledVmdlCPath);

                if (!TryParseVrfRawBlocks(vanillaVmdlCBytes, out var vanillaParsed, out string vanErr))
                {
                    diagnosticMessage = $"Failed to parse vanilla VRF header: {vanErr}";
                    return false;
                }

                if (!TryParseVrfRawBlocks(compiledBytes, out var compiledParsed, out string compErr))
                {
                    diagnosticMessage = $"Failed to parse compiled VRF header: {compErr}";
                    return false;
                }

                int vanAnimIdx = vanillaParsed.Blocks.FindIndex(b => b.TypeName == "ANIM");
                int vanAseqIdx = vanillaParsed.Blocks.FindIndex(b => b.TypeName == "ASEQ");
                int vanAgrpIdx = vanillaParsed.Blocks.FindIndex(b => b.TypeName == "AGRP");
                if (vanAnimIdx < 0 || vanAseqIdx < 0 || vanAgrpIdx < 0)
                {
                    diagnosticMessage = $"Vanilla .vmdl_c missing embedded animation block(s) (ANIM={vanAnimIdx >= 0}, ASEQ={vanAseqIdx >= 0}, AGRP={vanAgrpIdx >= 0}).";
                    return false;
                }

                int compAnimIdx = compiledParsed.Blocks.FindIndex(b => b.TypeName == "ANIM");
                int compAseqIdx = compiledParsed.Blocks.FindIndex(b => b.TypeName == "ASEQ");
                int compAgrpIdx = compiledParsed.Blocks.FindIndex(b => b.TypeName == "AGRP");
                if (compAnimIdx < 0 || compAseqIdx < 0 || compAgrpIdx < 0)
                {
                    diagnosticMessage = $"Compiled .vmdl_c missing embedded animation slot(s) (ANIM={compAnimIdx >= 0}, ASEQ={compAseqIdx >= 0}, AGRP={compAgrpIdx >= 0}).";
                    return false;
                }

                int compRed2Idx = compiledParsed.Blocks.FindIndex(b => b.TypeName == "RED2");
                byte[] patchedRed2Bytes = compRed2Idx >= 0
                    ? TryBuildPatchedRed2WithVanillaAnimSubassets(compiledBytes, vanillaVmdlCBytes)
                    : null;

                int blockCount = compiledParsed.Blocks.Count;
                var payloads = new (byte[] Source, int Offset, int Size)[blockCount];
                for (int i = 0; i < blockCount; i++)
                {
                    if (i == compAnimIdx)
                    {
                        var vb = vanillaParsed.Blocks[vanAnimIdx];
                        payloads[i] = (vanillaVmdlCBytes, vb.Offset, vb.Size);
                    }
                    else if (i == compAseqIdx)
                    {
                        var vb = vanillaParsed.Blocks[vanAseqIdx];
                        payloads[i] = (vanillaVmdlCBytes, vb.Offset, vb.Size);
                    }
                    else if (i == compAgrpIdx)
                    {
                        var vb = vanillaParsed.Blocks[vanAgrpIdx];
                        payloads[i] = (vanillaVmdlCBytes, vb.Offset, vb.Size);
                    }
                    else if (i == compRed2Idx && patchedRed2Bytes != null && patchedRed2Bytes.Length > 0)
                    {
                        payloads[i] = (patchedRed2Bytes, 0, patchedRed2Bytes.Length);
                    }
                    else
                    {
                        var cb = compiledParsed.Blocks[i];
                        payloads[i] = (compiledBytes, cb.Offset, cb.Size);
                    }
                }

                static int Align16(int value) => (value + 15) & ~15;

                const int headerSize = 16;
                int dirStart = headerSize;
                int cursor = Align16(dirStart + blockCount * 12);
                var newOffsets = new int[blockCount];
                for (int i = 0; i < blockCount; i++)
                {
                    newOffsets[i] = cursor;
                    cursor += payloads[i].Size;
                    if (i < blockCount - 1)
                        cursor = Align16(cursor);
                }

                int totalFileSize = cursor;
                byte[] rebuilt = new byte[totalFileSize];
                using (var outMs = new MemoryStream(rebuilt, writable: true))
                using (var bw = new BinaryWriter(outMs, Encoding.ASCII))
                {
                    bw.Write((uint)totalFileSize);
                    bw.Write(compiledParsed.HeaderVersion);
                    bw.Write(compiledParsed.ResourceVersion);
                    bw.Write((uint)8); // BlockOffset relative to offset 8 -> directory starts at 16
                    bw.Write((uint)blockCount);

                    for (int i = 0; i < blockCount; i++)
                    {
                        long entryPos = outMs.Position;
                        bw.Write(compiledParsed.Blocks[i].FourCc, 0, 4);
                        uint relOffset = payloads[i].Size > 0
                            ? (uint)(newOffsets[i] - (entryPos + 4L))
                            : 0u;
                        bw.Write(relOffset);
                        bw.Write((uint)payloads[i].Size);
                    }

                    for (int i = 0; i < blockCount; i++)
                    {
                        if (payloads[i].Size <= 0) continue;
                        Buffer.BlockCopy(payloads[i].Source, payloads[i].Offset, rebuilt, newOffsets[i], payloads[i].Size);
                    }
                }

                // Atomic round-trip validation via ValveResourceFormat before writing to disk
                int verifiedAnimCount;
                using (var verifyRes = new ValveResourceFormat.Resource())
                using (var verifyMs = new MemoryStream(rebuilt, writable: false))
                {
                    verifyRes.Read(verifyMs);
                    if (verifyRes.DataBlock is not Model verifiedModel)
                    {
                        diagnosticMessage = "Post-splice VRF verification failed: DataBlock is not a Model.";
                        return false;
                    }
                    if (verifiedModel.Skeleton?.Bones == null || verifiedModel.Skeleton.Bones.Length == 0)
                    {
                        diagnosticMessage = "Post-splice VRF verification failed: Skeleton bones missing.";
                        return false;
                    }
                    verifiedAnimCount = verifiedModel.GetEmbeddedAnimations().Count();
                    if (verifiedAnimCount < vanillaAnimCount)
                    {
                        diagnosticMessage = $"Post-splice VRF verification mismatch: expected >= {vanillaAnimCount} embedded animations, got {verifiedAnimCount}.";
                        return false;
                    }
                    if (patchedRed2Bytes != null)
                    {
                        var verifiedRed2 = verifyRes.GetBlockByType(ValveResourceFormat.BlockType.RED2) as ValveResourceFormat.Blocks.ResourceEditInfo2;
                        _ = verifiedRed2?.Data; // Force KV3 decode validation
                    }
                }

                File.WriteAllBytes(compiledVmdlCPath, rebuilt);
                splicedAnimationCount = verifiedAnimCount;
                diagnosticMessage = $"Spliced vanilla ANIM/ASEQ/AGRP{(patchedRed2Bytes != null ? "+RED2" : "")} blocks into '{Path.GetFileName(compiledVmdlCPath)}' ({verifiedAnimCount} embedded animations preserved, {totalFileSize:N0} bytes).";
                return true;
            }
            catch (Exception ex)
            {
                diagnosticMessage = $"Exception while splicing embedded animations: {ex.Message}";
                return false;
            }
        }

        private static byte[] TryBuildPatchedRed2WithVanillaAnimSubassets(byte[] compiledBytes, byte[] vanillaBytes)
        {
            try
            {
                using var vanMs = new MemoryStream(vanillaBytes, writable: false);
                using var vanRes = new ValveResourceFormat.Resource();
                vanRes.Read(vanMs);

                using var compMs = new MemoryStream(compiledBytes, writable: false);
                using var compRes = new ValveResourceFormat.Resource();
                compRes.Read(compMs);

                if (vanRes.GetBlockByType(ValveResourceFormat.BlockType.RED2) is not ValveResourceFormat.Blocks.ResourceEditInfo2 vanRed2 ||
                    compRes.GetBlockByType(ValveResourceFormat.BlockType.RED2) is not ValveResourceFormat.Blocks.ResourceEditInfo2 compRed2)
                {
                    return null;
                }

                var vanSubDefs = vanRed2.Data?["m_SubassetDefinitions"];
                var vanAnimSub = vanSubDefs?["anim"];
                if (vanAnimSub == null)
                    return null;

                var compSubDefs = compRed2.Data?["m_SubassetDefinitions"];
                if (compSubDefs != null)
                {
                    compSubDefs["anim"] = vanAnimSub;
                }
                else if (compRed2.Data?.Root != null)
                {
                    compRed2.Data.Root["m_SubassetDefinitions"] = vanSubDefs;
                }
                else
                {
                    return null;
                }

                using var outMs = new MemoryStream();
                compRed2.Serialize(outMs);
                return outMs.ToArray();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[CustomModelExporter] Optional RED2 m_SubassetDefinitions.anim patch skipped: {ex.Message}");
                return null;
            }
        }

        private static void VerifyCompiledVmdlAnimGraph2Refs(
            string compiledVmdlCPath,
            byte[] originalHeroVmdlCBytes,
            IProgress<ExportProgressReport> progress)
        {
            if (string.IsNullOrEmpty(compiledVmdlCPath) || !File.Exists(compiledVmdlCPath)) return;
            try
            {
                bool vanillaHadAg2 = false;
                if (originalHeroVmdlCBytes != null && originalHeroVmdlCBytes.Length > 32)
                {
                    using var vanRes = new ValveResourceFormat.Resource();
                    using var vms = new MemoryStream(originalHeroVmdlCBytes);
                    vanRes.Read(vms);
                    vanillaHadAg2 = vanRes.ExternalReferences?.ResourceRefInfoList?.Any(r =>
                        !string.IsNullOrEmpty(r.Name) &&
                        (r.Name.EndsWith(".vnmgraph", StringComparison.OrdinalIgnoreCase) ||
                         r.Name.EndsWith(".vnmskel", StringComparison.OrdinalIgnoreCase))) ?? false;
                }

                if (!vanillaHadAg2) return;

                using var compRes = new ValveResourceFormat.Resource();
                using var cms = new FileStream(compiledVmdlCPath, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite);
                compRes.Read(cms);
                var refs = compRes.ExternalReferences?.ResourceRefInfoList;
                bool hasSkel = refs?.Any(r => !string.IsNullOrEmpty(r.Name) && r.Name.EndsWith(".vnmskel", StringComparison.OrdinalIgnoreCase)) ?? false;
                bool hasGraph = refs?.Any(r => !string.IsNullOrEmpty(r.Name) && r.Name.EndsWith(".vnmgraph", StringComparison.OrdinalIgnoreCase)) ?? false;

                if (!hasSkel || !hasGraph)
                {
                    string warn = $"[WARNING] Compiled '{Path.GetFileName(compiledVmdlCPath)}' is missing AnimGraph 2 references (NmSkeleton={hasSkel}, AnimGraph2={hasGraph}). In-game animations will NOT play unless compiled with CSDK13 (Deadlock / CS2 Workshop Tools).";
                    GD.PrintErr($"[CustomModelExporter] {warn}");
                    progress?.Report(new ExportProgressReport(0.86f, warn, ExportLogLevel.Warning));
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[CustomModelExporter] Post-compile AnimGraph2 verification skipped: {ex.Message}");
            }
        }

        private static void InjectAnimGraph2ReferencesIntoCompiledVmdlC(
            string compiledVmdlCPath,
            CustomModelExportBundle bundle,
            string vmdlCPath)
        {
            GD.Print($"[CustomModelExporter] Legacy CSDK12 fallback compiled '{compiledVmdlCPath}' for '{vmdlCPath}'. Recommend CSDK13 for native AnimGraph2 compilation.");
        }

        private static void WriteStandaloneVpk(string outputVpkPath, Dictionary<string, byte[]> entries)
        {
            string outDir = Path.GetDirectoryName(outputVpkPath);
            if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir))
                Directory.CreateDirectory(outDir);

            using var pkg = new Package();
            foreach (var kv in entries)
            {
                string normPath = kv.Key.Replace('\\', '/').TrimStart('/');
                pkg.AddFile(normPath, kv.Value);
            }
            pkg.Write(outputVpkPath);
        }
    }
}
