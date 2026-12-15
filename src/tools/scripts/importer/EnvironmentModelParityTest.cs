using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DeadlockPlayground.Catalog;
using DeadlockPlayground.Importer;
using DeadlockPlayground.Materials;
using DeadlockPlayground.Painter;
using DeadlockPlayground.UI;
using DeadlockPlayground.Workspace;
using Godot;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockPlayground.Tests;

/// <summary>
/// Headless end-to-end verification suite for the Environment &amp; World Prop Modding System:
/// VSVG icon extraction, dynamic VPK catalog discovery, 3D thumbnail rendering &amp; disk caching,
/// HeroMeshHierarchy scanning, multi-prop workspace staging, and live CSDK13 compilation of
/// static (0-bone) and gameplay props.
/// </summary>
public partial class EnvironmentModelParityTest : SceneTree
{
    private int _passed;
    private int _failed;

    private void Check(bool cond, string label)
    {
        if (cond)
        {
            _passed++;
            GD.Print($"  [PASS] {label}");
        }
        else
        {
            _failed++;
            GD.PrintErr($"  [FAIL] {label}");
        }
    }

    public override void _Initialize()
    {
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        await ToSignal(this, SignalName.ProcessFrame);
        try
        {
            GD.Print("=== EnvironmentModelParityTest ===");

            string deadlockRoot = @"E:\SteamLibrary\steamapps\common\Deadlock";
            string vpkPath = Path.Combine(deadlockRoot, "game", "citadel", "pak01_dir.vpk");
            string csdkRc = @"D:\Reduced_CSDK_13\game\bin\win64\resourcecompiler.exe";

            if (!File.Exists(vpkPath))
            {
                GD.PrintErr($"Deadlock VPK not found at {vpkPath}");
                Quit(1);
                return;
            }

            using var pkg = new Package();
            using var fs = new FileStream(vpkPath, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            pkg.SetFileName(vpkPath);
            pkg.Read(fs);

            // 1. VSVG Icon Loader: panorama/images/main_menu/icons/menu_practice.vsvg_c
            byte[] svgBytes = Source2VsvgLoader.ExtractSvgBytes(pkg, DeadlockEnvironmentCatalog.EnvironmentIconVsvgPath);
            var svgTex = Source2VsvgLoader.LoadVsvgTexture(pkg, DeadlockEnvironmentCatalog.EnvironmentIconVsvgPath, scale: 4.0f);
            Check(svgBytes != null && svgBytes.Length > 200,
                $"Source2VsvgLoader extracted menu_practice.vsvg_c raw SVG payload ({svgBytes?.Length ?? 0} bytes)");
            Check(svgTex != null && svgTex.GetWidth() >= 128 && svgTex.GetHeight() >= 128,
                $"Source2VsvgLoader rasterized menu_practice.vsvg_c at 4x DPI ({svgTex?.GetWidth() ?? 0}x{svgTex?.GetHeight() ?? 0})");

            // 2. Dynamic Environment Catalog Discovery & StableKey Lossless Roundtrip
            var entries = DeadlockEnvironmentCatalog.DiscoverFromPackage(pkg);
            Check(entries.Count > 300, $"DeadlockEnvironmentCatalog discovered {entries.Count} world/gameplay models");

            string[] requiredTargets =
            {
                "models/props_gameplay/shop/shop_01.vmdl_c",
                "models/props_gameplay/sinners_sacrifice_vault/sinners_sacrifice.vmdl_c",
                "models/props_gameplay/soul_container/soul_container.vmdl_c",
                "models/props_gameplay/idol_urn/idol_urn.vmdl_c",
                "models/props_gameplay/basketball/basketball.vmdl_c",
                "models/props_gameplay/rejuv/rejuv.vmdl_c",
                "models/items/item_crate.vmdl_c"
            };
            foreach (string req in requiredTargets)
            {
                var found = DeadlockEnvironmentCatalog.ResolveEntry(pkg, req);
                bool keySafe = found != null && !found.StableKey.Contains(':') && !found.StableKey.Contains('/');
                string roundTrip = found != null ? DeadlockEnvironmentCatalog.ResolveVmdlPathFromStableKey(found.StableKey) : "";
                Check(found != null && !found.IsBreakablePiece && keySafe && roundTrip.Equals(req, StringComparison.OrdinalIgnoreCase),
                    $"Catalog resolved '{req}' -> '{found?.DisplayName}' [{found?.Category}] (key='{found?.StableKey}', roundTripOk={roundTrip.Equals(req, StringComparison.OrdinalIgnoreCase)})");
            }

            int gibCount = entries.Count(e => e.IsBreakablePiece);
            Check(gibCount > 100, $"Catalog separates breakable gib pieces cleanly for default hiding (pieces={gibCount})");

            // 3. 3D Textured Thumbnail Rendering + Disk Cache
            var thumbSvc = new EnvironmentThumbnailService { Name = "EnvThumbTestSvc" };
            Root.AddChild(thumbSvc);
            await ToSignal(this, SignalName.ProcessFrame);

            var urnEntry = DeadlockEnvironmentCatalog.ResolveEntry(pkg, "models/props_gameplay/idol_urn/idol_urn.vmdl_c");
            var bballEntry = DeadlockEnvironmentCatalog.ResolveEntry(pkg, "models/props_gameplay/basketball/basketball.vmdl_c");
            var urnTex = await thumbSvc.RenderSingleNowAsync(pkg, urnEntry);
            var bballTex = await thumbSvc.RenderSingleNowAsync(pkg, bballEntry);
            Check(urnTex != null && urnTex.GetWidth() == 192 && urnTex.GetHeight() == 144,
                $"EnvironmentThumbnailService rendered Soul Urn 3D thumbnail ({urnTex?.GetWidth() ?? 0}x{urnTex?.GetHeight() ?? 0})");
            Check(bballTex != null && bballTex.GetWidth() == 192 && bballTex.GetHeight() == 144,
                $"EnvironmentThumbnailService rendered Basketball 3D thumbnail ({bballTex?.GetWidth() ?? 0}x{bballTex?.GetHeight() ?? 0})");
            var cachedUrn = thumbSvc.TryGetCachedThumbnail(urnEntry);
            Check(cachedUrn != null,
                "EnvironmentThumbnailService disk/RAM cache returns Soul Urn thumbnail synchronously on re-request");

            var preReadyCard = new EnvironmentModelCardUI();
            preReadyCard.Setup(urnEntry);
            preReadyCard.SetThumbnail(cachedUrn ?? urnTex);
            Root.AddChild(preReadyCard);
            await ToSignal(this, SignalName.ProcessFrame);
            Check(preReadyCard.HasThumbnail && FindTextureRectWithTexture(preReadyCard),
                "EnvironmentModelCardUI preserves SetThumbnail called before _Ready (tab-return cached thumbnails)");
            preReadyCard.QueueFree();

            // 4. VpkLoaderTest.LoadEnvironmentModelAsync + HeroMeshHierarchy Painter Scan
            var loader = new VpkLoaderTest { Name = "VpkLoaderTest", VpkPath = vpkPath };
            Root.AddChild(loader);
            var hierarchy = new HeroMeshHierarchy { Name = "HeroMeshHierarchy" };
            Root.AddChild(hierarchy);

            Node3D urnNode = await loader.LoadEnvironmentModelAsync(urnEntry);
            Check(urnNode != null && loader.IsEnvironmentModelLoaded && loader.LastLoadedHeroKey == urnEntry.StableKey,
                $"VpkLoaderTest loaded Soul Urn as EnvironmentProp (key={loader.LastLoadedHeroKey})");
            hierarchy.ScanHero(urnNode);
            Check(hierarchy.IsEnvironmentProp && hierarchy.Submeshes.Count > 0 && hierarchy.Submeshes.Any(s => !string.IsNullOrEmpty(s.OriginalVmatPath)),
                $"HeroMeshHierarchy scanned Soul Urn cleanly (IsEnv={hierarchy.IsEnvironmentProp}, submeshes={hierarchy.Submeshes.Count}, vmat='{hierarchy.Submeshes.FirstOrDefault()?.OriginalVmatPath}')");

            Node3D bballNode = await loader.LoadEnvironmentModelAsync(bballEntry);
            hierarchy.ScanHero(bballNode);
            Check(bballNode != null && hierarchy.IsEnvironmentProp && hierarchy.Submeshes.Count > 0,
                $"VpkLoaderTest + HeroMeshHierarchy loaded & scanned 0-bone Basketball (submeshes={hierarchy.Submeshes.Count})");

            // 5. Multi-Prop ModWorkspaceSession Isolation Check (Urn + Shop simultaneously without collision)
            var shopEntry = DeadlockEnvironmentCatalog.ResolveEntry(pkg, "models/props_gameplay/shop/shop_01.vmdl_c");
            var ws = ModWorkspaceSession.Instance;
            ws.ClearSession();
            ws.RegisterPendingModifiedTexture(urnEntry.StableKey, urnEntry.DisplayName, "EnvironmentModel", urnEntry.VmdlRelativePath, "models/props_gameplay/idol_urn/materials/idol_urn.vmat", "Urn", "models/props_gameplay/idol_urn/materials/idol_urn_color.vtex_c");
            ws.RegisterPendingModifiedTexture(shopEntry.StableKey, shopEntry.DisplayName, "EnvironmentModel", shopEntry.VmdlRelativePath, "models/props_gameplay/shop/materials/shop_01.vmat", "Shop", "models/props_gameplay/shop/materials/shop_01_color.vtex_c");
            bool bothCoexist = ws.Manifest.Heroes.TryGetValue(urnEntry.StableKey, out var wsUrn) &&
                               ws.Manifest.Heroes.TryGetValue(shopEntry.StableKey, out var wsShop) &&
                               wsUrn.TargetKind == "EnvironmentProp" && wsShop.TargetKind == "EnvironmentProp" &&
                               wsUrn.TargetVmdlPath.Equals(urnEntry.VmdlRelativePath, StringComparison.OrdinalIgnoreCase) &&
                               wsShop.TargetVmdlPath.Equals(shopEntry.VmdlRelativePath, StringComparison.OrdinalIgnoreCase);
            Check(bothCoexist, "ModWorkspaceSession stores multiple EnvironmentProps simultaneously with TargetKind=EnvironmentProp and exact TargetVmdlPath");
            ws.ClearSession();

            // 6. Live CSDK13 Model Replacement Compilation (Static 0-Bone Basketball + Gameplay Soul Urn)
            if (File.Exists(csdkRc))
            {
                async Task<(bool Ok, int Tris, string Err)> CompileReplacementPropAsync(EnvironmentModelEntry targetProp, Node3D loadedTargetNode)
                {
                    var box = new BoxMesh { Size = new Vector3(0.28f, 0.28f, 0.28f) };
                    var arrMesh = new ArrayMesh();
                    arrMesh.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, box.GetMeshArrays());
                    var mat = new StandardMaterial3D { AlbedoColor = new Color(0.92f, 0.45f, 0.15f) };
                    arrMesh.SurfaceSetMaterial(0, mat);
                    var customMi = new MeshInstance3D { Name = $"{targetProp.FileName}_custom_surf0", Mesh = arrMesh };
                    customMi.SetMeta("IsCustomImportedMesh", true);
                    customMi.SetMeta("OriginalMaterial_0", mat);
                    Root.AddChild(customMi);

                    var skel = CustomModelAutoRigger.FindSkeleton(loadedTargetNode);
                    var bundle = CustomModelExporter.BuildExportBundle(
                        new List<MeshInstance3D> { customMi },
                        skel,
                        targetProp.StableKey,
                        heroModelVpkPath: targetProp.VmdlRelativePath,
                        compilerExe: csdkRc,
                        deadlockGamePath: deadlockRoot);

                    Check(bundle.IsEnvironmentProp, $"BuildExportBundle flags '{targetProp.DisplayName}' as IsEnvironmentProp=true (slug='{bundle.HeroCodename}')");
                    var res = await CustomModelExporter.ExportAndCompileCustomModelAsync(bundle);
                    int tris = 0;
                    if (res.Success && !string.IsNullOrEmpty(res.CompiledVmdlCPath) && File.Exists(res.CompiledVmdlCPath))
                    {
                        using var vRes = new ValveResourceFormat.Resource { FileName = res.CompiledVmdlCPath };
                        vRes.Read(res.CompiledVmdlCPath);
                        if (vRes.DataBlock is Model mdl)
                        {
                            foreach (var em in mdl.GetEmbeddedMeshes())
                            {
                                var vb = em.Mesh?.VBIB;
                                if (vb?.IndexBuffers != null)
                                    foreach (var ib in vb.IndexBuffers) tris += (int)(ib.ElementCount / 3);
                            }
                        }
                    }
                    customMi.QueueFree();
                    return (res.Success && res.AllowlistedVpkFiles.ContainsKey(targetProp.VmdlRelativePath), tris, res.ErrorMessage);
                }

                // 6a. Static 0-bone Basketball
                var (bOk, bTris, bErr) = await CompileReplacementPropAsync(bballEntry, bballNode);
                Check(bOk && bTris >= 12,
                    $"CSDK13 compiled 0-bone static Basketball replacement at '{bballEntry.VmdlRelativePath}' (ok={bOk}, tris={bTris}, err='{bErr}')");

                // 6b. Reload Soul Urn and compile replacement
                urnNode = await loader.LoadEnvironmentModelAsync(urnEntry);
                var (uOk, uTris, uErr) = await CompileReplacementPropAsync(urnEntry, urnNode);
                Check(uOk && uTris >= 12,
                    $"CSDK13 compiled Soul Urn replacement at '{urnEntry.VmdlRelativePath}' (ok={uOk}, tris={uTris}, err='{uErr}')");

                // 6c. Sinner's Sacrifice Vault: AnimGraph 2 + Hit Anims + 15 Breakable Pieces + Ambient VFX + Auto-Shatter CSDK13
                var vaultEntry = DeadlockEnvironmentCatalog.ResolveEntry(pkg, "models/props_gameplay/sinners_sacrifice_vault/sinners_sacrifice.vmdl_c");
                var vaultNode = await loader.LoadEnvironmentModelAsync(vaultEntry);
                bool hasHitAnims = loader.CurrentHeroAnimations != null &&
                    loader.CurrentHeroAnimations.Any(a => a.IsCompatible && a.CleanName.Contains("big_hit", StringComparison.OrdinalIgnoreCase));
                Check(hasHitAnims,
                    $"Sinner's Sacrifice Vault indexes compatible hit animations (total={loader.CurrentHeroAnimations?.Count ?? 0}, hasBigHit={hasHitAnims})");
                Check(loader.CurrentPropBreakPieces.Count >= 10,
                    $"Sinner's Sacrifice Vault discovers BreakPieceList pieces (count={loader.CurrentPropBreakPieces.Count})");
                Check(loader.CurrentPropAmbientParticles.Any(p => p.Contains("spirit_orb_vault_ambient", StringComparison.OrdinalIgnoreCase)),
                    $"Sinner's Sacrifice Vault discovers GameDataList ambient VFX (count={loader.CurrentPropAmbientParticles.Count})");

                // Compile custom Sinner's Sacrifice Vault with Auto-Shatter enabled and verify AnimGraph 2 + compiled pieces!
                var vaultBox = new BoxMesh { Size = new Vector3(1.2f, 2.2f, 1.2f), SubdivideWidth = 4, SubdivideHeight = 6, SubdivideDepth = 4 };
                var vaultArr = new ArrayMesh();
                vaultArr.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, vaultBox.GetMeshArrays());
                var vaultMat = new StandardMaterial3D { AlbedoColor = new Color(0.75f, 0.35f, 0.25f) };
                vaultArr.SurfaceSetMaterial(0, vaultMat);
                var vaultMi = new MeshInstance3D { Name = "vault_custom_surf0", Mesh = vaultArr };
                vaultMi.SetMeta("IsCustomImportedMesh", true);
                vaultMi.SetMeta("OriginalMaterial_0", vaultMat);
                Root.AddChild(vaultMi);

                var vaultSkel = CustomModelAutoRigger.FindSkeleton(vaultNode);
                Check(vaultSkel != null &&
                      vaultSkel.HasMeta("PrimaryVanillaMeshBone") &&
                      string.Equals(vaultSkel.GetMeta("PrimaryVanillaMeshBone").AsString(), "cog", StringComparison.OrdinalIgnoreCase),
                    $"VpkLoaderTest stamps PrimaryVanillaMeshBone='cog' on Sinner's Sacrifice Vault (got='{vaultSkel?.GetMeta("PrimaryVanillaMeshBone").AsString()}')");

                // Verify CustomModelAutoRigger.RigAndBind on an oversized 2.4m prop box (exceeding 0.20m KNN SearchRadius) assigns 0 vertices to 'root'
                var rigSceneRoot = new Node3D { Name = "OversizedVendingTest" };
                var rigMi = new MeshInstance3D { Name = "vending_mesh", Mesh = vaultArr };
                rigSceneRoot.AddChild(rigMi);
                var rigRes = CustomModelAutoRigger.RigAndBind(
                    rigSceneRoot,
                    vaultNode,
                    new CustomModelAutoRigger.RiggingOptions
                    {
                        Method = CustomModelAutoRigger.RiggingMethod.KnnSurfaceProjection,
                        IsPreviewOnly = true
                    });
                var riggedMeshes = rigRes.ContainerNode != null ? CustomModelAutoRigger.CollectMeshes(rigRes.ContainerNode) : new List<MeshInstance3D>();
                var vaultBundle = CustomModelExporter.BuildExportBundle(
                    riggedMeshes.Count > 0 ? riggedMeshes : new List<MeshInstance3D> { vaultMi },
                    vaultSkel,
                    vaultEntry.StableKey,
                    heroModelVpkPath: vaultEntry.VmdlRelativePath,
                    compilerExe: csdkRc,
                    deadlockGamePath: deadlockRoot);
                vaultBundle.AutoShatterBreakPieces = true;
                var vaultRes = await CustomModelExporter.ExportAndCompileCustomModelAsync(vaultBundle);
                bool vaultHasAg2 = false;
                bool rootMotionParentless = false;
                double compiledRootWeight = 0.0;
                double compiledCogWeight = 0.0;
                if (vaultRes.Success && File.Exists(vaultRes.CompiledVmdlCPath))
                {
                    using var vRes = new ValveResourceFormat.Resource { FileName = vaultRes.CompiledVmdlCPath };
                    vRes.Read(vaultRes.CompiledVmdlCPath);
                    vaultHasAg2 = vRes.ExternalReferences?.ResourceRefInfoList?
                        .Any(r => r.Name != null && (r.Name.Contains(".vnmgraph", StringComparison.OrdinalIgnoreCase) || r.Name.Contains(".vnmskel", StringComparison.OrdinalIgnoreCase))) == true;

                    if (vRes.DataBlock is ValveResourceFormat.ResourceTypes.Model cMdl)
                    {
                        var rmBone = cMdl.Skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, "root_motion", StringComparison.OrdinalIgnoreCase));
                        rootMotionParentless = rmBone != null && rmBone.Parent == null;

                        var remap = cMdl.Data.ContainsKey("m_remappingTable")
                            ? ValveResourceFormat.Serialization.KeyValues.KVObjectExtensions.GetIntegerArray(cMdl.Data, "m_remappingTable")
                            : Array.Empty<long>();
                        foreach (var em in cMdl.GetEmbeddedMeshes())
                        {
                            var vb = em.Mesh.VBIB.VertexBuffers[0];
                            var biField = vb.InputLayoutFields.FirstOrDefault(f => f.SemanticName == "BLENDINDICES");
                            var bwField = vb.InputLayoutFields.FirstOrDefault(f => f.SemanticName == "BLENDWEIGHT" || f.SemanticName == "BLENDWEIGHTS");
                            if (biField.SemanticName == null) continue;
                            for (int v = 0; v < vb.ElementCount; v++)
                            {
                                int baseOff = v * (int)vb.ElementSizeInBytes;
                                int offI = baseOff + (int)biField.Offset;
                                for (int k = 0; k < 4; k++)
                                {
                                    int drawIdx = biField.Format == ValveResourceFormat.DXGI_FORMAT.R16G16B16A16_UINT
                                        ? BitConverter.ToUInt16(vb.Data, offI + k * 2)
                                        : vb.Data[offI + k];
                                    float w = bwField.SemanticName != null
                                        ? vb.Data[baseOff + (int)bwField.Offset + k] / 255f
                                        : (k == 0 ? 1f : 0f);
                                    if (w <= 0.001f) continue;
                                    int skelIdx = (drawIdx >= 0 && drawIdx < remap.Length) ? (int)remap[drawIdx] : drawIdx;
                                    string bn = (skelIdx >= 0 && skelIdx < cMdl.Skeleton.Bones.Length) ? cMdl.Skeleton.Bones[skelIdx].Name : "";
                                    if (string.Equals(bn, "root", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(bn, "root_motion", StringComparison.OrdinalIgnoreCase))
                                        compiledRootWeight += w;
                                    else if (string.Equals(bn, "cog", StringComparison.OrdinalIgnoreCase))
                                        compiledCogWeight += w;
                                }
                            }
                        }
                    }
                }
                int compiledPieceCount = vaultRes.AllowlistedVpkFiles.Keys.Count(k => k.Contains("/piece", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase));
                Check(vaultRes.Success && vaultHasAg2 && compiledPieceCount >= 4,
                    $"CSDK13 compiled Sinner's Sacrifice Vault preserving AnimGraph 2 (ag2={vaultHasAg2}) + Auto-Shatter pieces (pieces={compiledPieceCount}, err='{vaultRes.ErrorMessage}')");
                Check(rootMotionParentless && compiledRootWeight == 0.0 && compiledCogWeight > 0.0,
                    $"Compiled Sinner's Sacrifice matches probe_nuka_cog_only parity (rootWeight={compiledRootWeight:F1}, cogWeight={compiledCogWeight:F1}, rootMotionParentless={rootMotionParentless})");
                rigRes.ContainerNode?.QueueFree();
                rigSceneRoot.QueueFree();
                vaultMi.QueueFree();

                // 6d. CsdkGameInfoHealthService validation check
                bool giValid = CsdkGameInfoHealthService.EnsureHealthyCsdkGameInfo(csdkRc, out string giDir, out _);
                Check(giValid && Directory.Exists(giDir),
                    $"CsdkGameInfoHealthService validated CSDK13 gameinfo.gi at '{giDir}'");
            }

            // 7. BreakableShatterEngine clean plane clipping, cut-face capping, island lock, and .dpp round-trip tests
            {
                // Low-poly 1.0 x 2.0 x 1.0 box (only 12 triangles with long 2.236m diagonals across faces, reproducing vending machine spikes)
                var lowPolyBox = new BoxMesh { Size = new Vector3(1.0f, 2.0f, 1.0f), SubdivideWidth = 0, SubdivideHeight = 0, SubdivideDepth = 0 };
                var boxArrays = lowPolyBox.GetMeshArrays();
                var boxVerts = boxArrays[(int)Godot.Mesh.ArrayType.Vertex].AsVector3Array();
                var boxNorms = boxArrays[(int)Godot.Mesh.ArrayType.Normal].AsVector3Array();
                var boxUvs = boxArrays[(int)Godot.Mesh.ArrayType.TexUV].AsVector2Array();
                var boxIdx = boxArrays[(int)Godot.Mesh.ArrayType.Index].AsInt32Array();

                // Append a disconnected 0.3 x 0.4m "door sign" quad island in front of the box (Z = +0.62m)
                var combVerts = new List<Vector3>(boxVerts);
                var combNorms = new List<Vector3>(boxNorms);
                var combUvs = new List<Vector2>(boxUvs);
                var combIdx = new List<int>(boxIdx);
                int doorBase = combVerts.Count;
                combVerts.Add(new Vector3(-0.25f, 1.1f, 0.62f));
                combVerts.Add(new Vector3( 0.25f, 1.1f, 0.62f));
                combVerts.Add(new Vector3( 0.25f, 1.6f, 0.62f));
                combVerts.Add(new Vector3(-0.25f, 1.6f, 0.62f));
                for (int k = 0; k < 4; k++) { combNorms.Add(Vector3.Back); combUvs.Add(new Vector2(0.5f, 0.5f)); }
                combIdx.AddRange(new[] { doorBase, doorBase + 1, doorBase + 2, doorBase, doorBase + 2, doorBase + 3 });

                var inputSm = new BreakableShatterEngine.InputSubmesh
                {
                    SubmeshKey = "vending_body",
                    MaterialName = "nuka_mat",
                    Vertices = combVerts.ToArray(),
                    Normals = combNorms.ToArray(),
                    UVs = combUvs.ToArray(),
                    Indices = combIdx.ToArray()
                };

                var vIslands = BreakableShatterEngine.ComputeVertexIslandIds(inputSm, out int islCount);
                int doorIslandId = vIslands[doorBase];
                Check(islCount == 2 && vIslands[0] != doorIslandId,
                    $"BreakableShatterEngine detects 2 welded 3D mesh islands (body + door sign, count={islCount})");

                string doorLockKey = BreakableShatterEngine.FormatIslandOverrideKey("vending_body", doorIslandId);
                var shatterCfg = new BreakableShatterConfig
                {
                    Pattern = BreakableShatterPattern.CleanGrid,
                    CleanPlaneClip = true,
                    CapCutFaces = true,
                    Jitter = 0.0f
                };
                shatterCfg.IslandPieceOverrides[doorLockKey] = 2;
                shatterCfg.HiddenPieceIndices.Add(7);

                var pieces = BreakableShatterEngine.BuildShatteredPieces(new[] { inputSm }, 8, shatterCfg);
                int nonHiddenActive = pieces.Count(p => !p.IsHidden && p.Triangles.Count > 0);
                int totalCaps = pieces.Sum(p => p.Triangles.Count(t => t.IsCapFace));

                // Without CleanPlaneClip, low-poly 2.0m tall triangles keep full 2.236m diagonal edges;
                // with CleanPlaneClip across 8 grid cells, every clipped shard's vertical span is bounded (~1.05m max)!
                float maxPieceYHeight = 0f;
                foreach (var p in pieces)
                {
                    if (p.IsHidden || p.Triangles.Count == 0 || p.PieceIndex == 2) continue;
                    float minY = p.Triangles.Min(t => MathF.Min(t.V0.Y, MathF.Min(t.V1.Y, t.V2.Y)));
                    float maxY = p.Triangles.Max(t => MathF.Max(t.V0.Y, MathF.Max(t.V1.Y, t.V2.Y)));
                    maxPieceYHeight = MathF.Max(maxPieceYHeight, maxY - minY);
                }

                Check(nonHiddenActive >= 6 && pieces[7].IsHidden && pieces[7].Triangles.Count == 0,
                    $"BreakableShatterEngine slices 8 pieces respecting HiddenPieceIndices (active={nonHiddenActive}, piece7Hidden={pieces[7].IsHidden})");
                Check(maxPieceYHeight < 1.15f,
                    $"CleanPlaneClip eliminates full-height 2.0m diagonal spikes on low-poly box (maxShardHeight={maxPieceYHeight:F3}m < 1.15m)");
                Check(totalCaps > 0,
                    $"CapCutFaces generates planar interior cross-section caps (capTris={totalCaps})");
                Check(pieces[2].HasLockedIslands,
                    "IslandPieceOverrides routes locked door island intact onto piece #2");

                // .dpp WorkspaceCustomModelEntry round-trip check
                var rigOpts = new CustomModelAutoRigger.RiggingOptions { BreakableShatter = shatterCfg.Clone() };
                var wsEntry = DeadlockPlayground.Workspace.WorkspaceCustomModelEntry.FromRiggingOptions("custom_models/vending.glb", "vending.glb", rigOpts);
                string wsJson = System.Text.Json.JsonSerializer.Serialize(wsEntry);
                var wsDeserialized = System.Text.Json.JsonSerializer.Deserialize<DeadlockPlayground.Workspace.WorkspaceCustomModelEntry>(wsJson);
                var restoredOpts = wsDeserialized.ToRiggingOptions();
                bool roundTripOk = restoredOpts?.BreakableShatter != null &&
                                   restoredOpts.BreakableShatter.Pattern == BreakableShatterPattern.CleanGrid &&
                                   restoredOpts.BreakableShatter.CleanPlaneClip &&
                                   restoredOpts.BreakableShatter.CapCutFaces &&
                                   restoredOpts.BreakableShatter.HiddenPieceIndices.Contains(7) &&
                                   restoredOpts.BreakableShatter.IslandPieceOverrides.TryGetValue(doorLockKey, out int rtPiece) &&
                                   rtPiece == 2;
                Check(roundTripOk, "WorkspaceCustomModelEntry (.dpp) round-trips BreakableShatterConfig cleanly");
            }

            thumbSvc.QueueFree();
            hierarchy.QueueFree();
            loader.QueueFree();
        }
        catch (Exception ex)
        {
            _failed++;
            GD.PrintErr($"[EXCEPTION] {ex}");
        }
        finally
        {
            GD.Print($"=== RESULT: {_passed} passed, {_failed} failed ===");
            Quit(_failed == 0 ? 0 : 1);
        }
    }

    private static bool FindTextureRectWithTexture(Node root)
    {
        if (root is TextureRect tr && tr.Texture != null) return true;
        foreach (Node ch in root.GetChildren())
            if (FindTextureRectWithTexture(ch)) return true;
        return false;
    }
}

