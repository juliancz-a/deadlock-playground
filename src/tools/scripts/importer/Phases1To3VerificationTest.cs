using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;
using DeadlockPlayground.Animation;
using DeadlockPlayground.Importer;
using DeadlockPlayground.Workspace;

namespace DeadlockPlayground.Tests
{
    /// <summary>
    /// Headless verification suite for Phases 1–3:
    /// - Phase 1: Anti-squash FitSpine registration + Vertex-Baked Manual Pre-Bind Posing (Move/Rotate + FK propagation + .dpp round-trip).
    /// - Phase 2: Generic Multi-Character Slots & Embedded Sub-Rig Targeting on Mo & Krill ("rider_") and Calico + Ava ("cat_").
    /// - Phase 3: Essential Mesh Expansion Tools (Weld-aware Open Loop Detection, Extrude Loop, Neck Graft to Hero Body + Weight Transfer,
    ///            Fill Hole, Flip Normals, 8-bone stride preservation, and .dpp round-trip).
    /// </summary>
    public partial class Phases1To3VerificationTest : SceneTree
    {
        private int _passed;
        private int _failed;

        private void Check(bool condition, string label)
        {
            if (condition)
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
            GD.Print("=== Phases 1–3 Headless Verification Suite ===");
            try
            {
                RunTest1_Phase1_FitSpineAndManualPose();
                RunTest2_Phase2_MoAndKrillDualCharacterSlot();
                RunTest3_Phase2_CalicoCatQuadrupedSubRig();
                RunTest4_Phase3_MeshExpansionAndNeckGraft();
                RunTest5_Regression_ToesFingerGuardAndOverrideAlignment();
            }
            catch (Exception ex)
            {
                _failed++;
                GD.PrintErr($"[EXCEPTION] {ex}");
            }

            GD.Print($"=== Phases 1–3 Verification Complete: {_passed} passed, {_failed} failed ===");
            Quit(_failed == 0 ? 0 : 1);
        }

        // =====================================================================
        // SYNTHETIC FIXTURE BUILDERS
        // =====================================================================

        private static int AddBone(Skeleton3D skel, string name, int parent, Vector3 localPos)
        {
            int idx = skel.GetBoneCount();
            skel.AddBone(name);
            if (parent >= 0) skel.SetBoneParent(idx, parent);
            skel.SetBoneRest(idx, new Transform3D(Basis.Identity, localPos));
            skel.SetBonePosePosition(idx, localPos);
            skel.SetBonePoseRotation(idx, Quaternion.Identity);
            skel.SetBonePoseScale(idx, Vector3.One);
            return idx;
        }

        private static void PopulateHumanoidChain(Skeleton3D skel, string prefix, Vector3 pelvisOrigin, float scale = 1.0f, int rootParent = -1)
        {
            string P(string n) => string.IsNullOrEmpty(prefix) ? n : prefix + n;
            int pelvis = AddBone(skel, P("pelvis"), rootParent, pelvisOrigin);
            int s0 = AddBone(skel, P("spine_0"), pelvis, new Vector3(0, 0.13f * scale, 0));
            int s1 = AddBone(skel, P("spine_1"), s0, new Vector3(0, 0.14f * scale, 0));
            int s2 = AddBone(skel, P("spine_2"), s1, new Vector3(0, 0.15f * scale, 0));
            int s3 = AddBone(skel, P("spine_3"), s2, new Vector3(0, 0.16f * scale, 0));
            int neck = AddBone(skel, P("neck_0"), s3, new Vector3(0, 0.12f * scale, 0));
            AddBone(skel, P("head"), neck, new Vector3(0, 0.12f * scale, 0));

            int clL = AddBone(skel, P("clavicle_L"), s3, new Vector3(0.10f * scale, 0.04f * scale, 0));
            int auL = AddBone(skel, P("arm_upper_L"), clL, new Vector3(0.10f * scale, -0.02f * scale, 0));
            int alL = AddBone(skel, P("arm_lower_L"), auL, new Vector3(0.24f * scale, -0.06f * scale, 0));
            AddBone(skel, P("hand_L"), alL, new Vector3(0.22f * scale, -0.04f * scale, 0));

            int clR = AddBone(skel, P("clavicle_R"), s3, new Vector3(-0.10f * scale, 0.04f * scale, 0));
            int auR = AddBone(skel, P("arm_upper_R"), clR, new Vector3(-0.10f * scale, -0.02f * scale, 0));
            int alR = AddBone(skel, P("arm_lower_R"), auR, new Vector3(-0.24f * scale, -0.06f * scale, 0));
            AddBone(skel, P("hand_R"), alR, new Vector3(-0.22f * scale, -0.04f * scale, 0));

            int luL = AddBone(skel, P("leg_upper_L"), pelvis, new Vector3(0.11f * scale, -0.08f * scale, 0));
            int llL = AddBone(skel, P("leg_lower_L"), luL, new Vector3(0, -0.40f * scale, 0));
            int anL = AddBone(skel, P("ankle_L"), llL, new Vector3(0, -0.38f * scale, 0));
            AddBone(skel, P("ball_L"), anL, new Vector3(0, -0.06f * scale, 0.10f * scale));

            int luR = AddBone(skel, P("leg_upper_R"), pelvis, new Vector3(-0.11f * scale, -0.08f * scale, 0));
            int llR = AddBone(skel, P("leg_lower_R"), luR, new Vector3(0, -0.40f * scale, 0));
            int anR = AddBone(skel, P("ankle_R"), llR, new Vector3(0, -0.38f * scale, 0));
            AddBone(skel, P("ball_R"), anR, new Vector3(0, -0.06f * scale, 0.10f * scale));
        }

        private static void PopulateQuadrupedCatChain(Skeleton3D skel, Vector3 pelvisOrigin, int rootParent = -1, string prefix = "cat_")
        {
            string P(string n) => string.IsNullOrEmpty(prefix) ? n : prefix + n;
            int pelvis = AddBone(skel, P("pelvis"), rootParent, pelvisOrigin);
            int s0 = AddBone(skel, P("spine_0"), pelvis, new Vector3(0, 0.02f, 0.08f));
            int s1 = AddBone(skel, P("spine_1"), s0, new Vector3(0, 0.02f, 0.08f));
            int s2 = AddBone(skel, P("spine_2"), s1, new Vector3(0, 0.02f, 0.08f));
            int s3 = AddBone(skel, P("spine_3"), s2, new Vector3(0, 0.02f, 0.08f));
            int n0 = AddBone(skel, P("neck_0"), s3, new Vector3(0, 0.07f, 0.06f));
            int n1 = AddBone(skel, P("neck_1"), n0, new Vector3(0, 0.06f, 0.05f));
            AddBone(skel, P("head"), n1, new Vector3(0, 0.04f, 0.06f));

            int scL = AddBone(skel, P("scap_0_L"), s3, new Vector3(0.07f, 0.02f, 0.02f));
            int flL = AddBone(skel, P("front_leg_upper_L"), scL, new Vector3(0.02f, -0.10f, 0));
            int fllL = AddBone(skel, P("front_leg_lower_L"), flL, new Vector3(0, -0.14f, 0));
            int faL = AddBone(skel, P("front_ankle_L"), fllL, new Vector3(0, -0.10f, 0.02f));
            int fbL = AddBone(skel, P("front_ball_L"), faL, new Vector3(0, -0.04f, 0.03f));
            AddBone(skel, P("front_hoof_L"), fbL, new Vector3(0, -0.02f, 0.03f));

            int scR = AddBone(skel, P("scap_0_R"), s3, new Vector3(-0.07f, 0.02f, 0.02f));
            int flR = AddBone(skel, P("front_leg_upper_R"), scR, new Vector3(-0.02f, -0.10f, 0));
            int fllR = AddBone(skel, P("front_leg_lower_R"), flR, new Vector3(0, -0.14f, 0));
            int faR = AddBone(skel, P("front_ankle_R"), fllR, new Vector3(0, -0.10f, 0.02f));
            int fbR = AddBone(skel, P("front_ball_R"), faR, new Vector3(0, -0.04f, 0.03f));
            AddBone(skel, P("front_hoof_R"), fbR, new Vector3(0, -0.02f, 0.03f));

            int blL = AddBone(skel, P("back_leg_upper_L"), pelvis, new Vector3(0.07f, -0.06f, -0.02f));
            int bllL = AddBone(skel, P("back_leg_lower_L"), blL, new Vector3(0, -0.14f, -0.03f));
            int baL = AddBone(skel, P("back_ankle_L"), bllL, new Vector3(0, -0.10f, 0.02f));
            int bbL = AddBone(skel, P("back_ball_L"), baL, new Vector3(0, -0.04f, 0.03f));
            AddBone(skel, P("back_hoof_L"), bbL, new Vector3(0, -0.02f, 0.03f));

            int blR = AddBone(skel, P("back_leg_upper_R"), pelvis, new Vector3(-0.07f, -0.06f, -0.02f));
            int bllR = AddBone(skel, P("back_leg_lower_R"), blR, new Vector3(0, -0.14f, -0.03f));
            int baR = AddBone(skel, P("back_ankle_R"), bllR, new Vector3(0, -0.10f, 0.02f));
            int bbR = AddBone(skel, P("back_ball_R"), baR, new Vector3(0, -0.04f, 0.03f));
            AddBone(skel, P("back_hoof_R"), bbR, new Vector3(0, -0.02f, 0.03f));

            int tPrev = pelvis;
            for (int ti = 0; ti < 8; ti++)
            {
                tPrev = AddBone(skel, P($"tail_{ti}"), tPrev, new Vector3(0, 0.02f, -0.05f));
            }
        }

        private static MeshInstance3D BuildSkinnedCylinderMesh(
            string name,
            Skeleton3D skel,
            string[] boneNamesByHeight,
            float yMin,
            float yMax,
            float radius,
            Vector3 offset,
            bool openBottom = false,
            bool openTop = false,
            bool addUvSeamSplit = false,
            bool use8BoneWeights = false)
        {
            int rings = Math.Max(4, boneNamesByHeight.Length + 2);
            int segs = 12;
            int ringVertCols = addUvSeamSplit ? segs + 1 : segs;
            int stride = use8BoneWeights ? 8 : 4;

            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var bones = new List<int>();
            var weights = new List<float>();
            var indices = new List<int>();

            var skin = new Skin();
            for (int b = 0; b < skel.GetBoneCount(); b++)
            {
                skin.AddNamedBind(skel.GetBoneName(b), skel.GetBoneGlobalRest(b).AffineInverse());
            }

            int[] boneIndices = boneNamesByHeight
                .Select(bn => Math.Max(0, skel.FindBone(bn)))
                .ToArray();

            for (int r = 0; r <= rings; r++)
            {
                float t = (float)r / rings;
                float y = Mathf.Lerp(yMin, yMax, t);
                int bSlot = Math.Clamp((int)MathF.Floor(t * boneIndices.Length), 0, boneIndices.Length - 1);
                int boneIdx = boneIndices[bSlot];

                for (int s = 0; s < ringVertCols; s++)
                {
                    float frac = (float)s / segs;
                    float ang = frac * Mathf.Tau;
                    Vector3 n = new Vector3(MathF.Cos(ang), 0f, MathF.Sin(ang));
                    verts.Add(offset + new Vector3(n.X * radius, y, n.Z * radius));
                    norms.Add(n);
                    uvs.Add(new Vector2(frac, t));
                    for (int k = 0; k < stride; k++)
                    {
                        bones.Add(k == 0 ? boneIdx : 0);
                        weights.Add(k == 0 ? 1.0f : 0.0f);
                    }
                }
            }

            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < segs; s++)
                {
                    int sNext = addUvSeamSplit ? (s + 1) : ((s + 1) % segs);
                    int i0 = r * ringVertCols + s;
                    int i1 = r * ringVertCols + sNext;
                    int i2 = (r + 1) * ringVertCols + sNext;
                    int i3 = (r + 1) * ringVertCols + s;

                    indices.Add(i0); indices.Add(i1); indices.Add(i2);
                    indices.Add(i0); indices.Add(i2); indices.Add(i3);
                }
            }

            if (!openBottom)
            {
                int cIdx = verts.Count;
                verts.Add(offset + new Vector3(0, yMin, 0));
                norms.Add(Vector3.Down);
                uvs.Add(new Vector2(0.5f, 0f));
                for (int k = 0; k < stride; k++) { bones.Add(k == 0 ? boneIndices[0] : 0); weights.Add(k == 0 ? 1f : 0f); }
                for (int s = 0; s < segs; s++)
                {
                    int sNext = addUvSeamSplit ? (s + 1) : ((s + 1) % segs);
                    indices.Add(sNext); indices.Add(s); indices.Add(cIdx);
                }
            }

            if (!openTop)
            {
                int cIdx = verts.Count;
                int topStart = rings * ringVertCols;
                verts.Add(offset + new Vector3(0, yMax, 0));
                norms.Add(Vector3.Up);
                uvs.Add(new Vector2(0.5f, 1f));
                for (int k = 0; k < stride; k++) { bones.Add(k == 0 ? boneIndices[^1] : 0); weights.Add(k == 0 ? 1f : 0f); }
                for (int s = 0; s < segs; s++)
                {
                    int sNext = addUvSeamSplit ? (s + 1) : ((s + 1) % segs);
                    indices.Add(topStart + s); indices.Add(topStart + sNext); indices.Add(cIdx);
                }
            }

            var arr = new Godot.Collections.Array();
            arr.Resize((int)Mesh.ArrayType.Max);
            arr[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
            arr[(int)Mesh.ArrayType.Normal] = norms.ToArray();
            arr[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
            arr[(int)Mesh.ArrayType.Bones] = bones.ToArray();
            arr[(int)Mesh.ArrayType.Weights] = weights.ToArray();
            arr[(int)Mesh.ArrayType.Index] = indices.ToArray();

            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr, null, null,
                use8BoneWeights ? Mesh.ArrayFormat.FlagUse8BoneWeights : 0);

            return new MeshInstance3D
            {
                Name = name,
                Mesh = mesh,
                Skin = skin,
                Skeleton = new NodePath("..")
            };
        }

        private static Node3D BuildCustomSourceCharacter(string name, float torsoScale = 1.0f, Vector3 pelvisOrigin = default, bool use8BoneWeights = false)
        {
            if (pelvisOrigin == default) pelvisOrigin = new Vector3(0, 0.92f, 0);
            var root = new Node3D { Name = name };
            var skel = new Skeleton3D { Name = "Skeleton3D" };
            root.AddChild(skel);
            PopulateHumanoidChain(skel, "", pelvisOrigin, scale: torsoScale);

            var bodyMi = BuildSkinnedCylinderMesh(
                "CustomBody",
                skel,
                new[] { "leg_lower_L", "leg_upper_L", "pelvis", "spine_0", "spine_1", "spine_2", "spine_3", "neck_0", "head" },
                0.05f,
                pelvisOrigin.Y + 0.82f * torsoScale,
                0.16f,
                Vector3.Zero,
                use8BoneWeights: use8BoneWeights);
            skel.AddChild(bodyMi);
            return root;
        }

        // =====================================================================
        // TEST 1: PHASE 1 — FITSPINE ANTI-SQUASH & MANUAL PRE-BIND POSING
        // =====================================================================

        private void RunTest1_Phase1_FitSpineAndManualPose()
        {
            GD.Print("\n--- Test 1: Phase 1 — FitSpine Anti-Squash & Manual Pre-Bind Pose ---");

            var hero = new Node3D { Name = "Hero_Infernus" };
            var heroSkel = new Skeleton3D { Name = "Skeleton3D" };
            hero.AddChild(heroSkel);
            PopulateHumanoidChain(heroSkel, "", new Vector3(0, 0.95f, 0), scale: 1.12f);
            var heroMesh = BuildSkinnedCylinderMesh("hero_body", heroSkel,
                new[] { "pelvis", "spine_0", "spine_1", "spine_2", "spine_3", "neck_0", "head" },
                0.05f, 1.88f, 0.18f, Vector3.Zero);
            heroSkel.AddChild(heroMesh);
            Root.AddChild(hero);

            // Snapshot vanilla hero rest poses to guarantee ZERO mutation
            var origRestOrigins = new Vector3[heroSkel.GetBoneCount()];
            for (int b = 0; b < origRestOrigins.Length; b++)
                origRestOrigins[b] = heroSkel.GetBoneGlobalRest(b).Origin;

            // Build shorter-torso source character whose chest sits lower than the hero's chest
            var srcChar = BuildCustomSourceCharacter("ShortTorsoModel", torsoScale: 0.85f, pelvisOrigin: new Vector3(0, 0.92f, 0));
            Root.AddChild(srcChar);
            var srcSkel = CustomModelAutoRigger.FindSkeleton(srcChar);

            // 1A. BuildSpineSegmentRegistration direct check
            var boneMap = HumanoidBoneMapper.AutoMap(srcSkel, heroSkel);
            var srcToTgt = new Dictionary<int, int>();
            foreach (var (tgtName, srcName) in boneMap)
            {
                int sIdx = srcSkel.FindBone(srcName);
                int tIdx = heroSkel.FindBone(tgtName);
                if (sIdx >= 0 && tIdx >= 0) srcToTgt[sIdx] = tIdx;
            }
            int srcNeckIdx = srcSkel.FindBone("neck_0");
            int tgtNeckIdx = heroSkel.FindBone("neck_0");
            var headSeg = new CustomModelAutoRigger.HeadSegmentRegistration
            {
                Ns = srcSkel.GetBoneGlobalRest(srcNeckIdx).Origin,
                Nt = heroSkel.GetBoneGlobalRest(tgtNeckIdx).Origin
            };
            Vector3 pelvisOff = heroSkel.GetBoneGlobalRest(heroSkel.FindBone("pelvis")).Origin -
                                srcSkel.GetBoneGlobalRest(srcSkel.FindBone("pelvis")).Origin;
            var spineRegOn = CustomModelAutoRigger.BuildSpineSegmentRegistration(
                srcSkel, heroSkel, srcToTgt, Transform3D.Identity, pelvisOff, headSeg, null, null, fitSpine: true);
            var spineRegOff = CustomModelAutoRigger.BuildSpineSegmentRegistration(
                srcSkel, heroSkel, srcToTgt, Transform3D.Identity, Vector3.Zero, headSeg, null, null, fitSpine: false);

            int spine3Idx = heroSkel.FindBone("spine_3");
            float sp3OnY = (spineRegOn != null && spineRegOn.TryGetOffset(spine3Idx, out var tmpOn)) ? tmpOn.Y : 0f;
            float sp3OffY = (spineRegOff != null && spineRegOff.TryGetOffset(spine3Idx, out var tmpOff)) ? tmpOff.Y : 0f;
            Check(spineRegOn != null && sp3OnY > 0.05f,
                $"FitSpine=ON lifts squashed chest bone spine_3 upward (dY={sp3OnY:F3}m)");
            Check(MathF.Abs(sp3OffY) < 1e-4f,
                $"FitSpine=OFF keeps spine_3 passive without squashing (dY={sp3OffY:F3}m)");

            // 1B. Manual Pre-Bind Pose FK propagation (ON vs OFF)
            int headIdx = heroSkel.FindBone("head");
            var manualPropOn = new Dictionary<string, CustomModelAutoRigger.ManualBonePoseOffset>(StringComparer.OrdinalIgnoreCase)
            {
                ["spine_3"] = new CustomModelAutoRigger.ManualBonePoseOffset
                {
                    PositionOffset = new Vector3(0f, 0.14f, 0f),
                    RotationDeg = new Vector3(12f, 0f, 0f),
                    PropagateToChildren = true
                }
            };
            bool okOn = CustomModelAutoRigger.TryComputeManualBonePoseMatrices(heroSkel, manualPropOn, out var finOn, out _);
            Check(okOn && finOn != null && finOn[spine3Idx].Origin.Y > 0.05f,
                "TryComputeManualBonePoseMatrices computes chest lift transform on spine_3");
            Vector3 headBefore = heroSkel.GetBoneGlobalRest(headIdx).Origin;
            Vector3 headAfterOn = finOn[headIdx] * headBefore;
            Check((headAfterOn.Y - headBefore.Y) > 0.10f,
                $"PropagateToChildren=ON carries chest lift/rotate upward to head (dY={(headAfterOn.Y - headBefore.Y):F3}m)");

            var manualPropOff = new Dictionary<string, CustomModelAutoRigger.ManualBonePoseOffset>(StringComparer.OrdinalIgnoreCase)
            {
                ["spine_3"] = new CustomModelAutoRigger.ManualBonePoseOffset
                {
                    PositionOffset = new Vector3(0f, 0.14f, 0f),
                    RotationDeg = Vector3.Zero,
                    PropagateToChildren = false
                }
            };
            bool okOff = CustomModelAutoRigger.TryComputeManualBonePoseMatrices(heroSkel, manualPropOff, out var finOff, out _);
            Vector3 headAfterOff = finOff[headIdx] * headBefore;
            Check(okOff && MathF.Abs(headAfterOff.Y - headBefore.Y) < 1e-4f,
                "PropagateToChildren=OFF isolates offset to spine_3 without moving child head");

            // 1C. Full RigAndBind with vs without ManualBonePoseOffsets
            var baseOpts = new CustomModelAutoRigger.RiggingOptions
            {
                Method = CustomModelAutoRigger.RiggingMethod.PreRiggedSkeletonRemap,
                AlignedTransform = Transform3D.Identity,
                FitSpine = true
            };
            var resBase = CustomModelAutoRigger.RigAndBind(srcChar, hero, baseOpts);
            float baseMaxY = resBase.Success && resBase.CustomSubmeshes.Count > 0
                ? resBase.CustomSubmeshes[0].Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Max(v => v.Y)
                : 0f;

            var liftedOpts = new CustomModelAutoRigger.RiggingOptions
            {
                Method = CustomModelAutoRigger.RiggingMethod.PreRiggedSkeletonRemap,
                AlignedTransform = Transform3D.Identity,
                FitSpine = true,
                ManualBonePoseOffsets = manualPropOn
            };
            var resLift = CustomModelAutoRigger.RigAndBind(srcChar, hero, liftedOpts);
            float liftMaxY = resLift.Success && resLift.CustomSubmeshes.Count > 0
                ? resLift.CustomSubmeshes[0].Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Max(v => v.Y)
                : 0f;

            Check(resBase.Success && resLift.Success && (liftMaxY - baseMaxY) > 0.08f,
                $"Manual Pre-Bind Pose bakes upward chest lift directly into bound mesh vertices (baseMaxY={baseMaxY:F3} -> liftMaxY={liftMaxY:F3})");

            // Guarantee hero skeleton rests remained 100% untouched (Source 2 animation-safe)
            float maxRestDrift = 0f;
            for (int b = 0; b < origRestOrigins.Length; b++)
                maxRestDrift = MathF.Max(maxRestDrift, origRestOrigins[b].DistanceTo(heroSkel.GetBoneGlobalRest(b).Origin));
            Check(maxRestDrift < 1e-5f,
                $"Hero skeleton bone rests remain 100% unmodified after vertex-baked manual pose (drift={maxRestDrift:F6})");

            // 1D. .dpp JSON round-trip persistence
            var wsEntry = WorkspaceCustomModelEntry.FromRiggingOptions("models/test.glb", "test.glb", liftedOpts);
            string json = JsonSerializer.Serialize(wsEntry);
            var restoredWs = JsonSerializer.Deserialize<WorkspaceCustomModelEntry>(json);
            var restoredOpts = restoredWs.ToRiggingOptions();
            Check(restoredOpts.ManualBonePoseOffsets != null &&
                  restoredOpts.ManualBonePoseOffsets.TryGetValue("spine_3", out var rOff) &&
                  MathF.Abs(rOff.PositionOffset.Y - 0.14f) < 1e-4f &&
                  MathF.Abs(rOff.RotationDeg.X - 12f) < 1e-3f &&
                  rOff.PropagateToChildren,
                "ModWorkspaceSession JSON round-trip preserves ManualBonePoseOffsets");

            srcChar.QueueFree();
            hero.QueueFree();
        }

        // =====================================================================
        // TEST 2: PHASE 2 — MO & KRILL DUAL-CHARACTER EMBEDDED SUB-RIG ("rider_")
        // =====================================================================

        private void RunTest2_Phase2_MoAndKrillDualCharacterSlot()
        {
            GD.Print("\n--- Test 2: Phase 2 — Mo & Krill Dual-Character Embedded Sub-Rig (rider_) ---");

            var hero = new Node3D { Name = "Hero_Digger" };
            var skel = new Skeleton3D { Name = "Skeleton3D" };
            hero.AddChild(skel);

            // Mo main skeleton on floor (pelvis Y=0.95)
            PopulateHumanoidChain(skel, "", new Vector3(0, 0.95f, 0), scale: 1.15f);
            int moSpine3 = skel.FindBone("spine_3");
            // Krill embedded humanoid skeleton perched on Mo's back (rider_pelvis ~ Y=1.95)
            PopulateHumanoidChain(skel, "rider_", new Vector3(0, 0.40f, -0.08f), scale: 0.65f, rootParent: moSpine3);

            var moMesh = BuildSkinnedCylinderMesh("mo_body", skel,
                new[] { "pelvis", "spine_0", "spine_2", "spine_3", "head" },
                0.05f, 1.85f, 0.30f, Vector3.Zero);
            var krillMesh = BuildSkinnedCylinderMesh("krill_body", skel,
                new[] { "rider_pelvis", "rider_spine_1", "rider_spine_3", "rider_neck_0", "rider_head" },
                1.80f, 2.55f, 0.15f, new Vector3(0, 0, -0.08f));
            skel.AddChild(moMesh);
            skel.AddChild(krillMesh);
            Root.AddChild(hero);

            // 2A. Auto-detection of embedded sub-rigs
            var subRigs = CustomModelAutoRigger.DetectHeroSubRigs(skel, "digger");
            Check(subRigs.Count == 2 &&
                  subRigs[0].Prefix == "" &&
                  subRigs[1].Prefix == "rider_" &&
                  subRigs[1].Kind == CustomModelAutoRigger.HeroSubRigKind.Humanoid,
                $"DetectHeroSubRigs detects Mo ('') + Krill ('rider_', Humanoid) on Hero_Digger (count={subRigs.Count})");

            // 2B. Sub-rig bounds & isolated hero mesh keys
            var (kMin, kMax, kOk) = CustomModelAutoRigger.ComputeSubRigHeroBounds(hero, skel, "rider_");
            Check(kOk && kMin.Y > 1.30f && kMax.Y > 2.20f,
                $"ComputeSubRigHeroBounds isolates Krill's elevated perch bounds (Y={kMin.Y:F2}..{kMax.Y:F2})");

            var krillKeys = CustomModelAutoRigger.CollectHeroMeshKeysForSubRig(hero, skel, "rider_");
            Check(krillKeys.Count == 1 && krillKeys[0] == "krill_body",
                $"CollectHeroMeshKeysForSubRig isolates ONLY 'krill_body' (got [{string.Join(", ", krillKeys)}])");

            // 2C. Prefix-aware HumanoidBoneMapper.AutoMap
            var customKrillSrc = BuildCustomSourceCharacter("CustomKrillModel", torsoScale: 0.65f, pelvisOrigin: new Vector3(0, 0.60f, 0));
            Root.AddChild(customKrillSrc);
            var krillSrcSkel = CustomModelAutoRigger.FindSkeleton(customKrillSrc);
            var krillMap = HumanoidBoneMapper.AutoMap(krillSrcSkel, skel, "rider_");
            Check(krillMap.Count >= 14 && krillMap.Keys.All(k => k.StartsWith("rider_", StringComparison.OrdinalIgnoreCase)),
                $"HumanoidBoneMapper.AutoMap('rider_') maps exclusively to rider_* bones ({krillMap.Count} bones)");

            // 2D. Bind Custom Mo (Primary Slot) + Custom Krill (Additional Character Slot) concurrently!
            var customMoSrc = BuildCustomSourceCharacter("CustomMoModel", torsoScale: 1.15f, pelvisOrigin: new Vector3(0, 0.95f, 0));
            Root.AddChild(customMoSrc);

            var moOpts = new CustomModelAutoRigger.RiggingOptions
            {
                SlotId = "",
                TargetRigPrefix = "",
                IsAdditionalCharacterSlot = false,
                Method = CustomModelAutoRigger.RiggingMethod.PreRiggedSkeletonRemap,
                AlignedTransform = Transform3D.Identity
            };
            var resMo = CustomModelAutoRigger.RigAndBind(customMoSrc, hero, moOpts);

            var krillOpts = new CustomModelAutoRigger.RiggingOptions
            {
                SlotId = "char_rider",
                AccessoryName = "Custom Krill",
                TargetRigPrefix = "rider_",
                IsAdditionalCharacterSlot = true,
                Intent = CustomModelAutoRigger.AccessoryIntent.ReplacePart,
                AccessoryBoneMode = AccessoryBoneMode.SkinToHero,
                ExplicitReplacedTargets = krillKeys,
                Method = CustomModelAutoRigger.RiggingMethod.PreRiggedSkeletonRemap,
                AlignedTransform = new Transform3D(Basis.Identity, new Vector3(0, 1.35f, -0.08f))
            };
            var resKrill = CustomModelAutoRigger.RigAndBind(customKrillSrc, hero, krillOpts);

            var containers = CustomModelAutoRigger.CollectCustomContainers(hero);
            Check(resMo.Success && resKrill.Success && containers.Count == 2,
                $"Dual-character Mo + Krill bind succeeds with BOTH slots coexisting (containers={containers.Count})");

            // Verify Krill's bound vertices are strictly weighted to rider_* bones (ZERO Mo bone leakage!)
            int nonRiderWeightVerts = 0;
            if (resKrill.Success && resKrill.CustomSubmeshes.Count > 0)
            {
                var kMi = resKrill.CustomSubmeshes[0];
                var arr = kMi.Mesh.SurfaceGetArrays(0);
                var bones = arr[(int)Mesh.ArrayType.Bones].AsInt32Array();
                var weights = arr[(int)Mesh.ArrayType.Weights].AsFloat32Array();
                var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                int stride = bones.Length >= verts.Length * 8 ? 8 : 4;
                for (int v = 0; v < verts.Length; v++)
                {
                    for (int k = 0; k < stride; k++)
                    {
                        if (weights[v * stride + k] <= 0.01f) continue;
                        int bi = bones[v * stride + k];
                        string bName = kMi.Skin != null && bi >= 0 && bi < kMi.Skin.GetBindCount()
                            ? kMi.Skin.GetBindName(bi)
                            : "";
                        if (!bName.StartsWith("rider_", StringComparison.OrdinalIgnoreCase))
                            nonRiderWeightVerts++;
                    }
                }
            }
            Check(nonRiderWeightVerts == 0,
                $"Krill replacement vertices are 100% bound to rider_* skeleton bones (nonRiderWeights={nonRiderWeightVerts})");

            // 2E. .dpp JSON round-trip for TargetRigPrefix & IsAdditionalCharacterSlot
            var wsKrill = WorkspaceCustomModelEntry.FromRiggingOptions("models/krill.glb", "krill.glb", krillOpts);
            var restoredKrill = JsonSerializer.Deserialize<WorkspaceCustomModelEntry>(JsonSerializer.Serialize(wsKrill)).ToRiggingOptions();
            Check(restoredKrill.TargetRigPrefix == "rider_" && restoredKrill.IsAdditionalCharacterSlot && restoredKrill.SlotId == "char_rider",
                "ModWorkspaceSession JSON round-trip preserves TargetRigPrefix='rider_' & IsAdditionalCharacterSlot=true");

            customMoSrc.QueueFree();
            customKrillSrc.QueueFree();
            hero.QueueFree();
        }

        // =====================================================================
        // TEST 3: PHASE 2 — CALICO + AVA QUADRUPED SUB-RIG ("cat_")
        // =====================================================================

        private void RunTest3_Phase2_CalicoCatQuadrupedSubRig()
        {
            GD.Print("\n--- Test 3: Phase 2 — Calico + Ava Quadruped Companion Sub-Rig (cat_) ---");

            var hero = new Node3D { Name = "Hero_Nano" };
            var skel = new Skeleton3D { Name = "Skeleton3D" };
            hero.AddChild(skel);

            PopulateHumanoidChain(skel, "", new Vector3(0, 0.92f, 0), scale: 1.0f);
            PopulateQuadrupedCatChain(skel, new Vector3(0.45f, 0.38f, 0.10f));

            var calicoMesh = BuildSkinnedCylinderMesh("calico_body", skel,
                new[] { "pelvis", "spine_1", "spine_3", "head" }, 0.05f, 1.72f, 0.16f, Vector3.Zero);
            var catMesh = BuildSkinnedCylinderMesh("ava_cat_mesh", skel,
                new[] { "cat_pelvis", "cat_spine_0", "cat_spine_1", "cat_neck_0", "cat_head" }, 0.10f, 0.60f, 0.10f, new Vector3(0.45f, 0f, 0.10f));
            skel.AddChild(calicoMesh);
            skel.AddChild(catMesh);
            Root.AddChild(hero);

            var subRigs = CustomModelAutoRigger.DetectHeroSubRigs(skel, "nano");
            Check(subRigs.Count == 2 &&
                  subRigs[1].Prefix == "cat_" &&
                  subRigs[1].Kind == CustomModelAutoRigger.HeroSubRigKind.Quadruped,
                $"DetectHeroSubRigs detects Calico ('') + Ava ('cat_', Quadruped) on Hero_Nano");

            // Verify GetDefinitionsForTargetRig exposes ALL 38 real Calico quadruped bones (including neck_1, front_ball/hoof, tail_0..7)
            var quadDefs = HumanoidBoneMapper.GetDefinitionsForTargetRig(skel, "cat_");
            var resolvedTargets = quadDefs
                .Select(d => HumanoidBoneMapper.ResolveTargetBone(skel, d, "cat_"))
                .Where(t => !string.IsNullOrEmpty(t))
                .ToList();
            Check(resolvedTargets.Count == 38 &&
                  resolvedTargets.Contains("cat_neck_1") &&
                  resolvedTargets.Contains("cat_front_ball_L") &&
                  resolvedTargets.Contains("cat_front_hoof_R") &&
                  resolvedTargets.Contains("cat_tail_0") &&
                  resolvedTargets.Contains("cat_tail_7"),
                $"Bones Tab quadruped definitions expose all 38 cat_* bones (resolved={resolvedTargets.Count})");

            // Build a true quadruped source cat model (unprefixed quadruped bone names: front_leg_*, back_leg_*, tail_0..7)
            var customCat = new Node3D { Name = "CustomQuadrupedCat" };
            var catSrcSkel = new Skeleton3D { Name = "Skeleton3D" };
            customCat.AddChild(catSrcSkel);
            PopulateQuadrupedCatChain(catSrcSkel, new Vector3(0, 0.38f, 0), rootParent: -1, prefix: "");
            var catSrcMesh = BuildSkinnedCylinderMesh("CatBody", catSrcSkel,
                new[] { "pelvis", "spine_0", "spine_2", "neck_0", "neck_1", "head", "front_leg_upper_L", "back_leg_upper_L", "tail_0", "tail_5" },
                0.08f, 0.58f, 0.10f, Vector3.Zero);
            catSrcSkel.AddChild(catSrcMesh);
            Root.AddChild(customCat);

            var catMap = HumanoidBoneMapper.AutoMap(catSrcSkel, skel, "cat_");
            int matchedCatCount = catMap.Count(kv => !string.IsNullOrEmpty(kv.Value));
            Check(matchedCatCount >= 36 &&
                  catMap["cat_front_leg_upper_L"] == "front_leg_upper_L" &&
                  catMap["cat_back_leg_upper_R"] == "back_leg_upper_R" &&
                  catMap["cat_tail_0"] == "tail_0" &&
                  catMap["cat_tail_7"] == "tail_7" &&
                  catMap.Keys.All(k => k.StartsWith("cat_", StringComparison.OrdinalIgnoreCase)),
                $"HumanoidBoneMapper.AutoMap('cat_') auto-maps native quadruped cat model (matched={matchedCatCount}/38)");

            // CRITICAL: Verify CustomBoneRemap (both unprefixed canonical keys AND explicit cat_* keys, matching Tab 3 UI)
            // NEVER leaks onto Calico's main human skeleton!
            var uiStyleRemap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["pelvis"] = "pelvis",
                ["head"] = "head",
                ["cat_front_leg_upper_L"] = "front_leg_upper_L",
                ["cat_back_leg_upper_L"] = "back_leg_upper_L",
                ["cat_tail_0"] = "tail_0",
                ["cat_tail_5"] = "tail_5"
            };
            var catOpts = new CustomModelAutoRigger.RiggingOptions
            {
                SlotId = "char_cat",
                AccessoryName = "Custom Ava",
                TargetRigPrefix = "cat_",
                IsAdditionalCharacterSlot = true,
                Intent = CustomModelAutoRigger.AccessoryIntent.ReplacePart,
                AccessoryBoneMode = AccessoryBoneMode.SkinToHero,
                ExplicitReplacedTargets = CustomModelAutoRigger.CollectHeroMeshKeysForSubRig(hero, skel, "cat_"),
                CustomBoneRemap = uiStyleRemap,
                Method = CustomModelAutoRigger.RiggingMethod.PreRiggedSkeletonRemap,
                AlignedTransform = new Transform3D(Basis.Identity, new Vector3(0.45f, 0f, 0.10f))
            };
            var resCat = CustomModelAutoRigger.RigAndBind(customCat, hero, catOpts);
            int nonCatWeightVerts = 0;
            bool hasTailBound = false;
            if (resCat.Success && resCat.CustomSubmeshes.Count > 0)
            {
                var cMi = resCat.CustomSubmeshes[0];
                var cArr = cMi.Mesh.SurfaceGetArrays(0);
                var cBones = cArr[(int)Mesh.ArrayType.Bones].AsInt32Array();
                var cWeights = cArr[(int)Mesh.ArrayType.Weights].AsFloat32Array();
                var cVerts = cArr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                int cStride = cBones.Length >= cVerts.Length * 8 ? 8 : 4;
                for (int v = 0; v < cVerts.Length; v++)
                {
                    for (int k = 0; k < cStride; k++)
                    {
                        if (cWeights[v * cStride + k] <= 0.01f) continue;
                        int bi = cBones[v * cStride + k];
                        string bn = cMi.Skin != null && bi >= 0 && bi < cMi.Skin.GetBindCount() ? cMi.Skin.GetBindName(bi) : "";
                        if (!bn.StartsWith("cat_", StringComparison.OrdinalIgnoreCase)) nonCatWeightVerts++;
                        if (bn.StartsWith("cat_tail_", StringComparison.OrdinalIgnoreCase)) hasTailBound = true;
                    }
                }
            }
            Check(resCat.Success && nonCatWeightVerts == 0 && hasTailBound,
                $"RigAndBind onto Calico 'cat_' with UI CustomBoneRemap binds 100% to cat_* bones incl. tail (nonCatWeights={nonCatWeightVerts}, hasTail={hasTailBound})");

            customCat.QueueFree();
            hero.QueueFree();
        }

        // =====================================================================
        // TEST 4: PHASE 3 — ESSENTIAL MESH EXPANSION & NECK GRAFT TOOLS
        // =====================================================================

        private void RunTest4_Phase3_MeshExpansionAndNeckGraft()
        {
            GD.Print("\n--- Test 4: Phase 3 — Essential Mesh Expansion & Neck Graft Tools ---");

            // Build hero torso/body for Neck Graft target
            var hero = new Node3D { Name = "Hero_Target" };
            var heroSkel = new Skeleton3D { Name = "Skeleton3D" };
            hero.AddChild(heroSkel);
            PopulateHumanoidChain(heroSkel, "", new Vector3(0, 0.95f, 0), scale: 1.0f);
            var heroBody = BuildSkinnedCylinderMesh("hero_torso", heroSkel,
                new[] { "pelvis", "spine_0", "spine_1", "spine_2", "spine_3", "neck_0" },
                0.85f, 1.56f, 0.15f, Vector3.Zero);
            heroSkel.AddChild(heroBody);
            Root.AddChild(hero);

            // Build an open-bottom Face+Neck bust mesh (Y=1.52..1.80) WITH a vertical UV seam split AND 8-bone skinning!
            var faceScene = new Node3D { Name = "FaceNeckBustScene" };
            var faceSkel = new Skeleton3D { Name = "Skeleton3D" };
            faceScene.AddChild(faceSkel);
            PopulateHumanoidChain(faceSkel, "", new Vector3(0, 0.95f, 0), scale: 1.0f);
            var faceMi = BuildSkinnedCylinderMesh("FaceBust", faceSkel,
                new[] { "head" },
                yMin: 1.54f, yMax: 1.80f, radius: 0.08f, offset: Vector3.Zero,
                openBottom: true, openTop: false, addUvSeamSplit: true, use8BoneWeights: true);
            faceSkel.AddChild(faceMi);
            Root.AddChild(faceScene);

            int origVertCount = faceMi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
            int origIdxCount = faceMi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Index].AsInt32Array().Length;
            string surfKey = CustomModelAutoRigger.MakeSurfaceKeepKey("FaceBust", 0);

            // 4A. Weld-aware Open Boundary Loop Detection (must ignore the vertical UV seam!)
            var loops = MeshExpansionCore.DetectSceneBoundaryLoops(faceScene);
            Check(loops.Count == 1 && loops[0].IsClosed && MathF.Abs(loops[0].MinY - 1.54f) < 0.01f,
                $"FindOpenBoundaryLoops ignores UV seam split and detects 1 closed neck rim at Y={loops.FirstOrDefault()?.MinY:F2}m (count={loops.Count})");

            // 4B. Extrude Boundary Loop (preserving 8-bone stride!)
            var extrudeOp = new MeshExpansionOp
            {
                Kind = MeshExpansionOpKind.ExtrudeBoundaryLoop,
                TargetSurfaceKey = surfKey,
                LoopIndex = 0,
                LengthMeters = 0.10f,
                Segments = 3,
                TaperScale = 1.20f
            };
            var restoreExtrude = MeshExpansionCore.ApplyExpansionOpsToScene(faceScene, new[] { extrudeOp });
            var extArr = faceMi.Mesh.SurfaceGetArrays(0);
            var extVerts = extArr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var extIdx = extArr[(int)Mesh.ArrayType.Index].AsInt32Array();
            var extBones = extArr[(int)Mesh.ArrayType.Bones].AsInt32Array();
            float extMinY = extVerts.Min(v => v.Y);
            Check(extVerts.Length > origVertCount && extIdx.Length > origIdxCount && extMinY < 1.46f,
                $"ExtrudeBoundaryLoop expands geometry downward (verts {origVertCount}->{extVerts.Length}, minY 1.54->{extMinY:F3})");
            Check(extBones.Length == extVerts.Length * 8,
                $"ExtrudeBoundaryLoop preserves 8-bone skinning stride ({extBones.Length} == {extVerts.Length * 8})");

            // Restore check
            restoreExtrude?.Invoke();
            int restoredVertCount = faceMi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
            Check(restoredVertCount == origVertCount,
                $"ApplyExpansionOpsToScene restore handle reverts mesh non-destructively ({restoredVertCount} == {origVertCount})");

            // 4C. Fill Boundary Hole -> Watertight (0 open loops)
            var fillOp = new MeshExpansionOp
            {
                Kind = MeshExpansionOpKind.FillBoundaryHole,
                TargetSurfaceKey = surfKey,
                LoopIndex = 0
            };
            var restoreFill = MeshExpansionCore.ApplyExpansionOpsToScene(faceScene, new[] { fillOp });
            var loopsAfterFill = MeshExpansionCore.DetectSceneBoundaryLoops(faceScene);
            Check(loopsAfterFill.Count == 0,
                $"FillBoundaryHole caps open neck loop to watertight mesh (openLoops={loopsAfterFill.Count})");
            restoreFill?.Invoke();

            // 4D. Flip Normals
            var origNorm0 = faceMi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Normal].AsVector3Array()[0];
            var origTri1 = faceMi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Index].AsInt32Array()[1];
            var origTri2 = faceMi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Index].AsInt32Array()[2];
            var flipOp = new MeshExpansionOp { Kind = MeshExpansionOpKind.FlipNormals, TargetSurfaceKey = surfKey };
            var restoreFlip = MeshExpansionCore.ApplyExpansionOpsToScene(faceScene, new[] { flipOp });
            var flippedNorm0 = faceMi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Normal].AsVector3Array()[0];
            var flippedTri1 = faceMi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Index].AsInt32Array()[1];
            var flippedTri2 = faceMi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Index].AsInt32Array()[2];
            Check(origNorm0.Dot(flippedNorm0) < -0.99f && flippedTri1 == origTri2 && flippedTri2 == origTri1,
                "FlipNormals negates vertex normals and reverses triangle winding cleanly");
            restoreFlip?.Invoke();

            // 4E. Neck Graft to Hero Body + Full RigAndBind with Post-Rig Torso Weight Blending!
            var graftOp = new MeshExpansionOp
            {
                Kind = MeshExpansionOpKind.GraftLoopToHeroBody,
                TargetSurfaceKey = surfKey,
                LoopIndex = 0,
                Segments = 3,
                GraftTuckMeters = 0.006f,
                CopyTargetBoneWeights = true
            };
            var graftOpts = new CustomModelAutoRigger.RiggingOptions
            {
                Method = CustomModelAutoRigger.RiggingMethod.PreRiggedSkeletonRemap,
                AlignedTransform = Transform3D.Identity,
                ImportedMeshExpansionOps = new List<MeshExpansionOp> { graftOp }
            };
            var resGraft = CustomModelAutoRigger.RigAndBind(faceScene, hero, graftOpts);
            bool hasTorsoBoneWeights = false;
            int graftedVertCount = 0;
            if (resGraft.Success && resGraft.CustomSubmeshes.Count > 0)
            {
                var gMi = resGraft.CustomSubmeshes[0];
                var gArr = gMi.Mesh.SurfaceGetArrays(0);
                var gVerts = gArr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var gBones = gArr[(int)Mesh.ArrayType.Bones].AsInt32Array();
                var gWeights = gArr[(int)Mesh.ArrayType.Weights].AsFloat32Array();
                graftedVertCount = gVerts.Length;
                int gStride = gBones.Length >= gVerts.Length * 8 ? 8 : 4;
                for (int v = origVertCount; v < gVerts.Length; v++)
                {
                    for (int k = 0; k < gStride; k++)
                    {
                        if (gWeights[v * gStride + k] <= 0.05f) continue;
                        int bi = gBones[v * gStride + k];
                        string bn = gMi.Skin != null && bi >= 0 && bi < gMi.Skin.GetBindCount() ? gMi.Skin.GetBindName(bi) : "";
                        if (bn == "neck_0" || bn == "spine_3" || bn == "spine_2")
                            hasTorsoBoneWeights = true;
                    }
                }
            }
            Check(resGraft.Success && graftedVertCount > origVertCount && hasTorsoBoneWeights,
                $"GraftLoopToHeroBody + RigAndBind extends face+neck onto torso and blends hero neck/spine weights (verts {origVertCount}->{graftedVertCount})");

            // 4F. .dpp JSON round-trip for ImportedMeshExpansionOps
            var wsGraft = WorkspaceCustomModelEntry.FromRiggingOptions("models/face.glb", "face.glb", graftOpts);
            var restoredGraft = JsonSerializer.Deserialize<WorkspaceCustomModelEntry>(JsonSerializer.Serialize(wsGraft)).ToRiggingOptions();
            Check(restoredGraft.ImportedMeshExpansionOps != null &&
                  restoredGraft.ImportedMeshExpansionOps.Count == 1 &&
                  restoredGraft.ImportedMeshExpansionOps[0].Kind == MeshExpansionOpKind.GraftLoopToHeroBody &&
                  restoredGraft.ImportedMeshExpansionOps[0].Segments == 3,
                "ModWorkspaceSession JSON round-trip preserves ImportedMeshExpansionOps");

            faceScene.QueueFree();
            hero.QueueFree();
        }

        // =====================================================================
        // TEST 5: REGRESSION — ARTICULATED TOES / CROSS-SIDE TWIST / ARP OVERRIDE ALIGNMENT
        // =====================================================================

        private void RunTest5_Regression_ToesFingerGuardAndOverrideAlignment()
        {
            GD.Print("\n--- Test 5: Regression — Articulated Toes, Cross-Side Twist & Override Alignment ---");

            var hero = new Node3D { Name = "Hero_Regression" };
            var heroSkel = new Skeleton3D { Name = "Skeleton3D" };
            hero.AddChild(heroSkel);
            PopulateHumanoidChain(heroSkel, "", new Vector3(0, 1.0f, 0), scale: 1.0f);
            // Add hero finger bones so TryResolveGroupedFingerFallback has finger targets to potentially hijack
            int handL = heroSkel.FindBone("hand_L");
            int handR = heroSkel.FindBone("hand_R");
            AddBone(heroSkel, "finger_index_0_L", handL, new Vector3(0.05f, 0, 0.02f));
            AddBone(heroSkel, "finger_middle_0_L", handL, new Vector3(0.06f, 0, 0f));
            AddBone(heroSkel, "finger_index_0_R", handR, new Vector3(-0.05f, 0, 0.02f));
            AddBone(heroSkel, "finger_middle_0_R", handR, new Vector3(-0.06f, 0, 0f));
            // Give hero A-pose lowered arms (different from source T-pose)
            int armL = heroSkel.FindBone("arm_upper_L");
            int armLowerL = heroSkel.FindBone("arm_lower_L");
            heroSkel.SetBoneRest(armL, new Transform3D(Basis.Identity, new Vector3(0.10f, -0.05f, 0)));
            heroSkel.SetBoneRest(armLowerL, new Transform3D(Basis.Identity, new Vector3(0.18f, -0.22f, 0)));
            heroSkel.SetBoneRest(handL, new Transform3D(Basis.Identity, new Vector3(0.15f, -0.20f, 0)));
            Root.AddChild(hero);

            // Build ARP-style source skeleton with articulated toes (c_toes_index1.l, c_toes_middle1.l, c_toes_ring1.l),
            // root-parented c_arm_stretch.l, and hand_rot_twist.l
            var srcRoot = new Node3D { Name = "ArpRegressionChar" };
            var srcSkel = new Skeleton3D { Name = "Skeleton3D" };
            srcRoot.AddChild(srcSkel);
            PopulateHumanoidChain(srcSkel, "", new Vector3(0, 1.0f, 0), scale: 1.0f);
            int srcAnkleL = srcSkel.FindBone("ankle_L");
            int srcPelvis = srcSkel.FindBone("pelvis");
            int srcHandL = srcSkel.FindBone("hand_L");
            AddBone(srcSkel, "c_toes_index1.l", srcAnkleL, new Vector3(0.02f, -0.04f, 0.08f));
            AddBone(srcSkel, "c_toes_middle1.l", srcAnkleL, new Vector3(0.00f, -0.04f, 0.08f));
            AddBone(srcSkel, "c_toes_ring1.l", srcAnkleL, new Vector3(-0.02f, -0.04f, 0.08f));
            AddBone(srcSkel, "c_Vag_Middle_Def_00.l.003", srcPelvis, new Vector3(0.02f, -0.05f, 0.02f));
            AddBone(srcSkel, "c_arm_stretch.l", srcSkel.FindBone("spine_3"), new Vector3(0.32f, 0.02f, 0f));
            AddBone(srcSkel, "hand_rot_twist.l", srcHandL, new Vector3(0.02f, 0, 0));

            // Build mesh with foot vertices weighted to c_toes_index1.l and arm vertices weighted to c_arm_stretch.l
            var footMi = BuildSkinnedCylinderMesh("ArpBody", srcSkel,
                new[] { "c_toes_index1.l", "c_toes_middle1.l", "c_toes_ring1.l", "c_Vag_Middle_Def_00.l.003" },
                0.02f, 0.14f, 0.06f, new Vector3(0.11f, 0, 0.06f));
            srcSkel.AddChild(footMi);
            Root.AddChild(srcRoot);

            var map = CustomModelAutoRigger.BuildHumanoidBoneMap(srcSkel, heroSkel);
            int twistLIdx = srcSkel.FindBone("hand_rot_twist.l");
            string twistLTgt = map.TryGetValue(twistLIdx, out int tti) ? heroSkel.GetBoneName(tti) : "";
            Check(twistLTgt != "hand_R", $"hand_rot_twist.l never collapses onto opposite hand_R (got '{twistLTgt}')");

            var opts = new CustomModelAutoRigger.RiggingOptions
            {
                Method = CustomModelAutoRigger.RiggingMethod.PreRiggedSkeletonRemap,
                AlignedTransform = Transform3D.Identity,
                AutoSnapArmsToHero = true,
                AutoSnapLegsToHero = false,
                AutoSnapHeadToHero = false,
                FitSpine = true
            };
            var res = CustomModelAutoRigger.RigAndBind(srcRoot, hero, opts);
            Check(res.Success && res.CustomSubmeshes.Count == 1, "ArpRegressionChar RigAndBind succeeds");

            var boundVerts = res.CustomSubmeshes[0].Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var boundBones = res.CustomSubmeshes[0].Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Bones].AsInt32Array();
            float maxFootY = boundVerts.Max(v => v.Y);
            int fingerHijacked = 0;
            for (int v = 0; v < boundVerts.Length; v++)
            {
                int bi = boundBones[v * 4];
                string bn = res.CustomSubmeshes[0].Skin.GetBindName(bi);
                if (bn.Contains("finger") || bn.Contains("hand")) fingerHijacked++;
            }
            Check(fingerHijacked == 0 && maxFootY < 0.25f,
                $"Articulated toes & pelvis 'middle' bones stay grounded (fingerHijacked={fingerHijacked}, maxFootY={maxFootY:F3}m)");

            srcRoot.QueueFree();
            hero.QueueFree();
        }
    }
}
