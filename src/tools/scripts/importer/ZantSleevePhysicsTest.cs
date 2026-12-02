using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using DeadlockPlayground.Importer;

namespace DeadlockPlayground.Importer
{
    public partial class ZantSleevePhysicsTest : SceneTree
    {
        private int _passed = 0, _failed = 0;

        private void Check(bool cond, string msg)
        {
            if (cond) { _passed++; GD.Print($"  [PASS] {msg}"); }
            else { _failed++; GD.PrintErr($"  [FAIL] {msg}"); }
        }

        public override void _Initialize()
        {
            CallDeferred(MethodName.RunTest);
        }

        private void RunTest()
        {
            try
            {
                GD.Print("=== ZantSleevePhysicsTest (scratch_out\\cloth_system\\Zant.fbx) ===");
                string fbxPath = @"d:\GameDev\deadlock-playground\scratch_out\cloth_system\Zant.fbx";
                var zantScene = CustomModelAutoRigger.LoadAndSanitize3DModelScene(fbxPath);
                Check(zantScene != null, "Loaded Zant.fbx cleanly");
                if (zantScene == null) { Quit(1); return; }
                Root.AddChild(zantScene);

                // Build an A-pose Deadlock humanoid skeleton (arms angled ~48 deg downward from horizontal)
                var heroRoot = new Node3D { Name = "MockAPoseHero" };
                var heroSkel = new Skeleton3D { Name = "GeneralSkeleton" };
                heroRoot.AddChild(heroSkel);
                Root.AddChild(heroRoot);

                int AddB(string name, int parent, Vector3 worldPos)
                {
                    int idx = heroSkel.AddBone(name);
                    if (parent >= 0) heroSkel.SetBoneParent(idx, parent);
                    Transform3D pRest = parent >= 0 ? heroSkel.GetBoneGlobalRest(parent) : Transform3D.Identity;
                    heroSkel.SetBoneRest(idx, new Transform3D(Basis.Identity, pRest.AffineInverse() * worldPos));
                    return idx;
                }

                int pelvis = AddB("pelvis", -1, new Vector3(0f, 0.96f, 0f));
                int s0 = AddB("spine_0", pelvis, new Vector3(0f, 1.06f, 0f));
                int s1 = AddB("spine_1", s0, new Vector3(0f, 1.18f, 0f));
                int s2 = AddB("spine_2", s1, new Vector3(0f, 1.30f, 0f));
                int s3 = AddB("spine_3", s2, new Vector3(0f, 1.44f, 0f));
                int neck = AddB("neck_0", s3, new Vector3(0f, 1.56f, 0f));
                AddB("head", neck, new Vector3(0f, 1.66f, 0f));

                int clL = AddB("clavicle_L", s3, new Vector3(0.08f, 1.48f, 0f));
                int uaL = AddB("arm_upper_L", clL, new Vector3(0.18f, 1.46f, 0f));
                int laL = AddB("arm_lower_L", uaL, new Vector3(0.36f, 1.24f, 0f));
                int haL = AddB("hand_L", laL, new Vector3(0.52f, 1.02f, 0f));

                int clR = AddB("clavicle_R", s3, new Vector3(-0.08f, 1.48f, 0f));
                int uaR = AddB("arm_upper_R", clR, new Vector3(-0.18f, 1.46f, 0f));
                int laR = AddB("arm_lower_R", uaR, new Vector3(-0.36f, 1.24f, 0f));
                int haR = AddB("hand_R", laR, new Vector3(-0.52f, 1.02f, 0f));

                int luL = AddB("leg_upper_L", pelvis, new Vector3(0.10f, 0.90f, 0f));
                int llL = AddB("leg_lower_L", luL, new Vector3(0.11f, 0.48f, 0f));
                int anL = AddB("ankle_L", llL, new Vector3(0.11f, 0.08f, 0f));
                AddB("ball_L", anL, new Vector3(0.11f, 0.02f, 0.10f));

                int luR = AddB("leg_upper_R", pelvis, new Vector3(-0.10f, 0.90f, 0f));
                int llR = AddB("leg_lower_R", luR, new Vector3(-0.11f, 0.48f, 0f));
                int anR = AddB("ankle_R", llR, new Vector3(-0.11f, 0.08f, 0f));
                AddB("ball_R", anR, new Vector3(-0.11f, 0.02f, 0.10f));
                heroSkel.ResetBonePoses();

                // Auto-fit Zant to ~1.78m height
                var (mMin, mMax, ok) = CustomModelAutoRigger.ComputePristineModelBounds(zantScene);
                float scale = ok && (mMax.Y - mMin.Y) > 1e-4f ? 1.78f / (mMax.Y - mMin.Y) : 1.0f;
                Vector3 center = (mMin + mMax) * 0.5f;
                Transform3D alignedXf = new Transform3D(Basis.Identity.Scaled(new Vector3(scale, scale, scale)),
                    new Vector3(-center.X * scale, -mMin.Y * scale, -center.Z * scale));

                var opts = new CustomModelAutoRigger.RiggingOptions
                {
                    Method = CustomModelAutoRigger.RiggingMethod.PreRiggedSkeletonRemap,
                    AlignedTransform = alignedXf,
                    ConformToSkeleton = true,
                    AutoSnapArmsToHero = true,
                    AutoSnapLegsToHero = true,
                    AutoSnapHeadToHero = true,
                    EnableCustomPhysics = true,
                    PreserveSourceClothingChains = true,
                    IsPreviewOnly = true
                };

                var res = CustomModelAutoRigger.RigAndBind(zantScene, heroRoot, opts);
                Check(res != null && res.Success && res.CustomSubmeshes.Count > 0,
                    $"RigAndBind(Zant.fbx) succeeded ({res?.CustomSubmeshes?.Count ?? 0} submeshes, err='{res?.ErrorMessage}')");

                if (res != null && res.Success)
                {
                    Vector3 handLPos = heroSkel.GetBoneGlobalRest(haL).Origin;
                    Vector3 handRPos = heroSkel.GetBoneGlobalRest(haR).Origin;
                    int tasselBoneCount = 0;
                    float maxDistToCuff = 0f;

                    for (int b = 0; b < heroSkel.GetBoneCount(); b++)
                    {
                        string bn = heroSkel.GetBoneName(b);
                        if (!bn.Contains("Sleeve", StringComparison.OrdinalIgnoreCase)) continue;
                        tasselBoneCount++;
                        Vector3 bPos = heroSkel.GetBoneGlobalRest(b).Origin;
                        Vector3 refHand = bn.Contains("Left", StringComparison.OrdinalIgnoreCase) ? handLPos : handRPos;
                        float d = bPos.DistanceTo(refHand);
                        if (d > maxDistToCuff) maxDistToCuff = d;
                    }

                    GD.Print($"  [Diag] Sleeve tassel bones={tasselBoneCount}, maxDistToAPoseHand={maxDistToCuff:F3}m (handL={handLPos}, handR={handRPos})");
                    Check(tasselBoneCount >= 16, $"Appended Zant sleeve tassel cloth bones ({tasselBoneCount} >= 16)");
                    Check(maxDistToCuff < 0.38f, $"All sleeve tassel bones snapped cleanly to A-pose cuffs (maxDist={maxDistToCuff:F3}m < 0.38m)");

                    // Check sleeve tassel submesh vertices sit near the A-pose cuff too (no >30cm spikes!)
                    var tasselMi = res.CustomSubmeshes.FirstOrDefault(m => m.Name.ToString().Contains("Sleeve", StringComparison.OrdinalIgnoreCase));
                    if (tasselMi?.Mesh != null)
                    {
                        var arr = tasselMi.Mesh.SurfaceGetArrays(0);
                        var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                        float maxVertDist = 0f;
                        foreach (var v in verts)
                        {
                            float d = MathF.Min(v.DistanceTo(handLPos), v.DistanceTo(handRPos));
                            if (d > maxVertDist) maxVertDist = d;
                        }
                        GD.Print($"  [Diag] Sleeve Tassles mesh verts={verts.Length}, maxVertDistToHand={maxVertDist:F3}m");
                        Check(maxVertDist < 0.42f, $"Sleeve Tassles mesh vertices stay cleanly at A-pose cuffs without spiking (maxDist={maxVertDist:F3}m < 0.42m)");
                    }
                }

                GD.Print($"=== ZantSleevePhysicsTest: {_passed} PASS / {_failed} FAIL ===");
                Quit(_failed == 0 ? 0 : 1);
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[ZantSleevePhysicsTest] Exception: {ex}");
                Quit(1);
            }
        }
    }
}

