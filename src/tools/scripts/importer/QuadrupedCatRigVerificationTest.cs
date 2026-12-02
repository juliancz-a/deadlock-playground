using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using DeadlockPlayground.Animation;
using DeadlockPlayground.Catalog;
using DeadlockPlayground.Importer;

namespace DeadlockPlayground.Tools
{
    /// <summary>
    /// Live end-to-end headless verification rigging scratch_out\cat_rigged.glb
    /// onto Calico's Ava quadruped sub-rig (cat_*) with Quadruped Auto-Map + Auto-Fit + Auto-Snap.
    /// </summary>
    public partial class QuadrupedCatRigVerificationTest : SceneTree
    {
        private int _passed;
        private int _failed;

        private void Check(bool cond, string label)
        {
            if (cond) { _passed++; GD.Print($"  [PASS] {label}"); }
            else { _failed++; GD.PrintErr($"  [FAIL] {label}"); }
        }

        public override void _Initialize()
        {
            RunAsync();
        }

        private async void RunAsync()
        {
            try
            {
                string catPath = @"d:\GameDev\deadlock-playground\scratch_out\cat_rigged.glb";
                if (!System.IO.File.Exists(catPath))
                {
                    GD.PrintErr($"[QuadrupedCatTest] Missing {catPath}");
                    Quit(1);
                    return;
                }

                var vpkLoader = new VpkLoaderTest { Name = "VpkLoaderTest" };
                Root.AddChild(vpkLoader);
                await ToSignal(this, SceneTree.SignalName.ProcessFrame);

                var calicoEntry = DeadlockHeroCatalog.ResolveHero("nano") ?? DeadlockHeroCatalog.ResolveHero("calico");
                Node3D calicoNode = await vpkLoader.LoadHeroModelAsync(calicoEntry);
                Skeleton3D heroSkel = CustomModelAutoRigger.FindSkeleton(calicoNode);

                // Simulate studio HeroMeshHierarchy.ScanHero before importing (creates GeneratedSubmeshes on multi-surface meshes!)
                var hierarchy = new DeadlockPlayground.Painter.HeroMeshHierarchy { Name = "HeroMeshHierarchy" };
                Root.AddChild(hierarchy);
                hierarchy.ScanHero(calicoNode);

                var origMeshes = CustomModelAutoRigger.CollectOriginalHeroMeshes(calicoNode);
                GD.Print($"[Calico Diag] CollectOriginalHeroMeshes count={origMeshes.Count}:");
                foreach (var m in origMeshes)
                {
                    int sc = m.Mesh?.GetSurfaceCount() ?? 0;
                    bool hasGen = m.HasMeta("GeneratedSubmeshes");
                    GD.Print($"  - '{m.Name}' visible={m.Visible} surfs={sc} hasGen={hasGen}");
                }
                var subRigKeys = CustomModelAutoRigger.CollectHeroMeshKeysForSubRig(calicoNode, heroSkel, "cat_");
                GD.Print($"[Calico Diag] CollectHeroMeshKeysForSubRig('cat_') count={subRigKeys.Count}: [{string.Join(", ", subRigKeys)}]");
                Check(subRigKeys.Count == 1 && subRigKeys[0].Contains("cat", StringComparison.OrdinalIgnoreCase),
                    $"CollectHeroMeshKeysForSubRig('cat_') isolates ONLY Ava mesh (got [{string.Join(", ", subRigKeys)}])");

                // Also verify CollectHeroMeshKeysForSubRig works when the hero clone is parented inside an unnamed @SubViewport (importer modal preview!)
                var unnamedUiWrap = new VBoxContainer(); // Godot auto-names "@VBoxContainer@..."
                var unnamedSubVp = new SubViewport();    // Godot auto-names "@SubViewport@..."
                Root.AddChild(unnamedUiWrap);
                unnamedUiWrap.AddChild(unnamedSubVp);
                var previewClone = calicoNode.Duplicate() as Node3D;
                unnamedSubVp.AddChild(previewClone);
                var previewSkel = CustomModelAutoRigger.FindSkeleton(previewClone);
                var previewSubRigKeys = CustomModelAutoRigger.CollectHeroMeshKeysForSubRig(previewClone, previewSkel, "cat_");
                Check(previewSubRigKeys.Count == 1 && previewSubRigKeys[0].Contains("cat", StringComparison.OrdinalIgnoreCase),
                    $"CollectHeroMeshKeysForSubRig works inside unnamed modal @SubViewport (got [{string.Join(", ", previewSubRigKeys)}])");
                unnamedUiWrap.QueueFree();

                Node3D catScene = CustomModelAutoRigger.LoadAndSanitize3DModelScene(catPath);
                Skeleton3D srcSkel = CustomModelAutoRigger.FindSkeleton(catScene);

                // 1. Verify Quadruped Auto-Map on Sketchfab cat_rigged.glb
                var autoMap = HumanoidBoneMapper.AutoMap(srcSkel, heroSkel, "cat_");
                var mappedNonEmpty = autoMap.Where(kv => !string.IsNullOrEmpty(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
                GD.Print($"[AutoMap -> cat_] Mapped {mappedNonEmpty.Count} / {autoMap.Count} bones:");
                foreach (var kv in mappedNonEmpty.OrderBy(k => k.Key))
                    GD.Print($"    {kv.Key,-24} <- {kv.Value}");

                Check(mappedNonEmpty.Count >= 26, $"Mapped >= 26 quadruped bones on cat_rigged.glb (got {mappedNonEmpty.Count})");
                Check(mappedNonEmpty.ContainsKey("cat_pelvis") && mappedNonEmpty.ContainsKey("cat_head") && mappedNonEmpty.ContainsKey("cat_neck_0"),
                    "Mapped core pelvis, neck_0, head");
                Check(mappedNonEmpty.ContainsKey("cat_spine_0") && mappedNonEmpty.ContainsKey("cat_spine_2"),
                    "Mapped Sketchfab body_1/body_2 -> cat_spine_0/cat_spine_2");
                Check(mappedNonEmpty.ContainsKey("cat_ear_0_L") && mappedNonEmpty.ContainsKey("cat_ear_0_R"),
                    "Mapped ear_left/ear_right -> cat_ear_0_L/R");
                Check(mappedNonEmpty.ContainsKey("cat_front_leg_upper_L") && mappedNonEmpty.ContainsKey("cat_front_leg_lower_L") &&
                      mappedNonEmpty.ContainsKey("cat_front_ankle_L") && mappedNonEmpty.ContainsKey("cat_front_ball_L"),
                    "Mapped full Front Left leg chain (4 segments)");
                Check(mappedNonEmpty.ContainsKey("cat_front_leg_upper_R") && mappedNonEmpty.ContainsKey("cat_front_leg_lower_R") &&
                      mappedNonEmpty.ContainsKey("cat_front_ankle_R") && mappedNonEmpty.ContainsKey("cat_front_ball_R"),
                    "Mapped full Front Right leg chain (4 segments)");
                Check(mappedNonEmpty.ContainsKey("cat_back_leg_upper_L") && mappedNonEmpty.ContainsKey("cat_back_leg_lower_L") &&
                      mappedNonEmpty.ContainsKey("cat_back_ankle_L") && mappedNonEmpty.ContainsKey("cat_back_ball_L"),
                    "Mapped full Back Left leg chain (4 segments)");
                Check(mappedNonEmpty.ContainsKey("cat_back_leg_upper_R") && mappedNonEmpty.ContainsKey("cat_back_leg_lower_R") &&
                      mappedNonEmpty.ContainsKey("cat_back_ankle_R") && mappedNonEmpty.ContainsKey("cat_back_ball_R"),
                    "Mapped full Back Right leg chain (4 segments)");
                Check(mappedNonEmpty.ContainsKey("cat_tail_0") && mappedNonEmpty.ContainsKey("cat_tail_1") &&
                      mappedNonEmpty.ContainsKey("cat_tail_2") && mappedNonEmpty.ContainsKey("cat_tail_3"),
                    "Mapped contiguous 4-segment tail chain (cat_tail_0..3)");
                Check(mappedNonEmpty.Keys.All(k => k.StartsWith("cat_", StringComparison.OrdinalIgnoreCase)),
                    "Zero unprefixed human Calico bones in map");

                // 2. Compute Quadruped Auto-Fit Transform (Yaw = -90° to align +X cat to +Z Ava)
                var (heroMin, heroMax, heroOk) = CustomModelAutoRigger.ComputeSubRigHeroBounds(calicoNode, heroSkel, "cat_");
                var (modelMin, modelMax, modelOk) = CustomModelAutoRigger.ComputePristineModelBounds(catScene);
                float scale = (heroMax.Y - heroMin.Y) / MathF.Max(0.001f, modelMax.Y - modelMin.Y);
                float yawRad = Mathf.DegToRad(-90f);
                Vector3 heroCenter = (heroMin + heroMax) * 0.5f;
                Vector3 modelCenter = (modelMin + modelMax) * 0.5f;
                Vector3 rotCenter = new Basis(Vector3.Up, yawRad) * (modelCenter * scale);
                Vector3 pos = new Vector3(heroCenter.X - rotCenter.X, heroMin.Y - modelMin.Y * scale, heroCenter.Z - rotCenter.Z);
                Transform3D alignedXf = new Transform3D(new Basis(Vector3.Up, yawRad).Scaled(new Vector3(scale, scale, scale)), pos);

                // 3. Rig & Bind onto Calico's cat_* sub-rig with Quadruped Auto-Snap ON
                var opts = new CustomModelAutoRigger.RiggingOptions
                {
                    Method = CustomModelAutoRigger.RiggingMethod.PreRiggedSkeletonRemap,
                    Mode = CustomModelAutoRigger.ReplaceMode.PartialAccessory,
                    Intent = CustomModelAutoRigger.AccessoryIntent.ReplacePart,
                    SlotId = "char_cat",
                    TargetRigPrefix = "cat_",
                    IsAdditionalCharacterSlot = true,
                    AlignedTransform = alignedXf,
                    ConformToSkeleton = true,
                    AutoSnapArmsToHero = true,  // Front Legs
                    AutoSnapLegsToHero = true,  // Back Legs
                    AutoSnapHeadToHero = true,  // Spine/Neck/Head
                    AutoSnapTailToHero = true,  // Tail
                    ExplicitReplacedTargets = subRigKeys,
                    IsPreviewOnly = false
                };

                var rigResult = CustomModelAutoRigger.RigAndBind(catScene, calicoNode, opts);
                Check(rigResult != null && rigResult.Success && rigResult.CustomSubmeshes.Count > 0,
                    $"RigAndBind(cat_rigged.glb -> Calico cat_*) succeeded ({rigResult?.CustomSubmeshes?.Count ?? 0} mesh(es), err='{rigResult?.ErrorMessage}')");

                hierarchy.ScanHero(calicoNode);
                int visibleCalicoSurfs = 0;
                int hiddenCatSurfs = 0;
                foreach (var m in CustomModelAutoRigger.CollectOriginalHeroMeshes(calicoNode))
                {
                    if (m.HasMeta("GeneratedSubmeshes"))
                    {
                        foreach (var gv in m.GetMeta("GeneratedSubmeshes").AsGodotArray())
                        {
                            if (gv.AsGodotObject() is MeshInstance3D subMi && GodotObject.IsInstanceValid(subMi))
                            {
                                GD.Print($"  [Post-Confirm Sub] '{subMi.Name}' visible={subMi.Visible} hiddenMeta={subMi.HasMeta("UserHiddenByCustomModel")}");
                                if (subMi.Visible) visibleCalicoSurfs++;
                                else hiddenCatSurfs++;
                            }
                        }
                    }
                    else
                    {
                        GD.Print($"  [Post-Confirm Mesh] '{m.Name}' visible={m.Visible} hiddenMeta={m.HasMeta("UserHiddenByCustomModel")}");
                        if (m.Visible) visibleCalicoSurfs++;
                        else hiddenCatSurfs++;
                    }
                }
                Check(visibleCalicoSurfs > 0, $"Original Calico surfaces remain visible after cat confirm (visible={visibleCalicoSurfs}, hidden={hiddenCatSurfs})");

                if (rigResult != null && rigResult.Success && rigResult.CustomSubmeshes.Count > 0)
                {
                    var genMi = rigResult.CustomSubmeshes[0];
                    var arr = genMi.Mesh.SurfaceGetArrays(0);
                    var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var bones = arr[(int)Mesh.ArrayType.Bones].AsInt32Array();
                    var weights = arr[(int)Mesh.ArrayType.Weights].AsFloat32Array();
                    var skin = genMi.Skin;

                    bool anyNaN = verts.Any(v => float.IsNaN(v.X) || float.IsNaN(v.Y) || float.IsNaN(v.Z));
                    Check(!anyNaN, "Rigged cat vertices contain zero NaNs");

                    Vector3 rMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                    Vector3 rMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                    foreach (var v in verts) { rMin = rMin.Min(v); rMax = rMax.Max(v); }
                    GD.Print($"[Rigged Cat Bounds] min=({rMin.X:F3},{rMin.Y:F3},{rMin.Z:F3}) max=({rMax.X:F3},{rMax.Y:F3},{rMax.Z:F3})");
                    GD.Print($"[Calico Ava Bounds] min=({heroMin.X:F3},{heroMin.Y:F3},{heroMin.Z:F3}) max=({heroMax.X:F3},{heroMax.Y:F3},{heroMax.Z:F3})");

                    Check(rMin.Y >= heroMin.Y - 0.15f && rMax.Y <= heroMax.Y + 0.20f,
                        $"Rigged cat sits cleanly on Ava's vertical perch (Y=[{rMin.Y:F2}, {rMax.Y:F2}] vs Ava [{heroMin.Y:F2}, {heroMax.Y:F2}])");

                    // Verify every bound skin bone is a cat_* bone (zero human Calico leakage!)
                    int humanLeakCount = 0;
                    for (int i = 0; i < bones.Length; i++)
                    {
                        if (weights[i] <= 0.01f) continue;
                        int bi = bones[i];
                        string bName = (skin != null && bi >= 0 && bi < skin.GetBindCount()) ? skin.GetBindName(bi) : "";
                        if (!string.IsNullOrEmpty(bName) && !bName.StartsWith("cat_", StringComparison.OrdinalIgnoreCase))
                            humanLeakCount++;
                    }
                    Check(humanLeakCount == 0, $"Zero vertex weights leaked onto Calico's human skeleton (leaks={humanLeakCount})");
                }

                GD.Print($"=== QuadrupedCatRigVerificationTest: {_passed} PASS / {_failed} FAIL ===");
                Quit(_failed == 0 ? 0 : 1);
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[QuadrupedCatTest] Exception: {ex}");
                Quit(1);
            }
        }
    }
}
