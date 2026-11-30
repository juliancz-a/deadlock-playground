using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using DeadlockPlayground.Importer;

namespace DeadlockPlayground.Tools
{
    /// <summary>
    /// Headless verification suite for the 3D Mesh Tools Overhaul:
    /// - Unified MeshEditHistoryManager (40-step Undo/Redo, deep-clone isolation, branch clear, SurfaceKey face selection)
    /// - Blender-style ExtrudeFaceRegion (quad side-walls, UV & 8-bone skinning preservation) & localized FlipNormals
    /// - Significant boundary loop filtering (eliminating hair-card micro-loop clutter)
    /// - Vanilla Hero Mesh editing via RecomputeHeroDeformations (OriginalMeshExpansionOps + decoupled OriginalMeshDeformSculpts + pristine restore)
    /// </summary>
    public partial class MeshToolsOverhaulVerificationTest : SceneTree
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

        private static ArrayMesh BuildUnitQuadGridMesh(bool use8BoneWeights)
        {
            // 3x3 vertices = 4 quads = 8 triangles on XZ plane (Y = 0), facing +Y
            var verts = new Vector3[9];
            var norms = new Vector3[9];
            var uvs = new Vector2[9];
            int stride = use8BoneWeights ? 8 : 4;
            var bones = new int[9 * stride];
            var weights = new float[9 * stride];

            for (int z = 0; z < 3; z++)
            {
                for (int x = 0; x < 3; x++)
                {
                    int idx = z * 3 + x;
                    verts[idx] = new Vector3((x - 1) * 0.25f, 0f, (z - 1) * 0.25f);
                    norms[idx] = Vector3.Up;
                    uvs[idx] = new Vector2(x * 0.5f, z * 0.5f);
                    bones[idx * stride] = 1;
                    weights[idx * stride] = 1.0f;
                }
            }

            var indices = new List<int>();
            for (int z = 0; z < 2; z++)
            {
                for (int x = 0; x < 2; x++)
                {
                    int v00 = z * 3 + x;
                    int v10 = v00 + 1;
                    int v01 = v00 + 3;
                    int v11 = v01 + 1;
                    // CCW facing +Y
                    indices.Add(v00); indices.Add(v10); indices.Add(v11);
                    indices.Add(v00); indices.Add(v11); indices.Add(v01);
                }
            }

            var arr = new Godot.Collections.Array();
            arr.Resize((int)Mesh.ArrayType.Max);
            arr[(int)Mesh.ArrayType.Vertex] = verts;
            arr[(int)Mesh.ArrayType.Normal] = norms;
            arr[(int)Mesh.ArrayType.TexUV] = uvs;
            arr[(int)Mesh.ArrayType.Bones] = bones;
            arr[(int)Mesh.ArrayType.Weights] = weights;
            arr[(int)Mesh.ArrayType.Index] = indices.ToArray();

            var am = new ArrayMesh();
            am.AddSurfaceFromArrays(
                Mesh.PrimitiveType.Triangles,
                arr,
                null,
                null,
                use8BoneWeights ? Mesh.ArrayFormat.FlagUse8BoneWeights : default);
            return am;
        }

        public override void _Initialize()
        {
            GD.Print("=== MeshToolsOverhaulVerificationTest ===");

            // 1. Unified MeshEditHistoryManager (Undo + Redo + Deep-Clone Isolation)
            {
                var hist = new MeshEditHistoryManager(maxSteps: 40);
                var s0 = new MeshEditHistorySnapshot
                {
                    SelectedFacesBySurfaceKey = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase) { ["BODY::s0"] = new[] { 0, 1 } }
                };
                var s1 = s0.Clone();
                s1.ImportedExpansionOps.Add(new MeshExpansionOp { Kind = MeshExpansionOpKind.ExtrudeFaceRegion, TargetSurfaceKey = "BODY::s0", SelectedFaceIndices = new[] { 0, 1 }, LengthMeters = 0.12f });
                hist.PushBeforeMutation(s0, "Extrude Faces");

                var s2 = s1.Clone();
                s2.ImportedSculptDeltas["BODY::s0"] = new Dictionary<int, Vector3> { [0] = new Vector3(0.05f, 0f, 0f) };
                s2.PerMeshScaleXyz["BODY"] = new Vector3(1.1f, 1.0f, 1.0f);
                hist.PushBeforeMutation(s1, "Grab Stroke");

                var s3 = s2.Clone();
                s3.VanillaExpansionOps.Add(new MeshExpansionOp { Kind = MeshExpansionOpKind.FillBoundaryHole, TargetSurfaceKey = "head::s0" });
                hist.PushBeforeMutation(s2, "Fill Vanilla Hole");

                Check(hist.UndoCount == 3 && hist.CanUndo && !hist.CanRedo, "History pushed 3 steps with Redo empty");
                Check(hist.NextUndoLabel == "Fill Vanilla Hole", "NextUndoLabel reflects top action");

                // Mutate live s3 after push — must not alias stored snapshots
                s3.ImportedSculptDeltas["BODY::s0"][0] = new Vector3(99f, 99f, 99f);

                bool u1 = hist.TryUndo(s3.Clone(), out var r2, out string lbl1);
                Check(u1 && lbl1 == "Fill Vanilla Hole" && r2.VanillaExpansionOps.Count == 0 && r2.ImportedSculptDeltas["BODY::s0"][0].X < 1f, "Undo #1 restored state cleanly without mutation aliasing");
                Check(hist.CanRedo && hist.NextRedoLabel == "Fill Vanilla Hole", "Redo stack populated after Undo #1");

                bool u2 = hist.TryUndo(r2.Clone(), out var r1, out string lbl2);
                Check(u2 && lbl2 == "Grab Stroke" && r1.ImportedSculptDeltas.Count == 0 && r1.ImportedExpansionOps.Count == 1, "Undo #2 restored pre-Grab state while keeping Extrude op");

                bool u3 = hist.TryUndo(r1.Clone(), out var r0, out string lbl3);
                Check(u3 && lbl3 == "Extrude Faces" && r0.ImportedExpansionOps.Count == 0 && r0.SelectedFacesBySurfaceKey["BODY::s0"].Length == 2, "Undo #3 restored pristine state and preserved SurfaceKey face selection");

                bool rd1 = hist.TryRedo(r0.Clone(), out var f1, out string rlbl1);
                Check(rd1 && rlbl1 == "Extrude Faces" && f1.ImportedExpansionOps.Count == 1, "Redo #1 re-applied Extrude Faces");

                // Pushing a new mutation clears Redo branch
                hist.PushBeforeMutation(f1.Clone(), "New Sculpt");
                Check(!hist.CanRedo && hist.RedoCount == 0, "New mutation clears Redo branch cleanly");
            }

            // 2. ExtrudeFaceRegion (8-bone skinning + quad side-walls + UVs) & Localized FlipNormals
            {
                var root = new Node3D { Name = "MockImported" };
                var mi = new MeshInstance3D { Name = "BODY", Mesh = BuildUnitQuadGridMesh(use8BoneWeights: true) };
                root.AddChild(mi);

                string bodyKey = CustomModelAutoRigger.MakeSurfaceKeepKey("BODY", 0);
                var op = new MeshExpansionOp
                {
                    Kind = MeshExpansionOpKind.ExtrudeFaceRegion,
                    TargetSurfaceKey = bodyKey,
                    SelectedFaceIndices = new[] { 0, 1 }, // One quad (2 tris, 4 boundary edges)
                    Direction = Vector3.Up,
                    LengthMeters = 0.15f,
                    Segments = 2,
                    TaperScale = 1.0f
                };

                var restore = MeshExpansionCore.ApplyExpansionOpsToScene(root, new[] { op });
                var arr = mi.Mesh.SurfaceGetArrays(0);
                var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var norms = arr[(int)Mesh.ArrayType.Normal].AsVector3Array();
                var uvs = arr[(int)Mesh.ArrayType.TexUV].AsVector2Array();
                var bones = arr[(int)Mesh.ArrayType.Bones].AsInt32Array();
                var idx = arr[(int)Mesh.ArrayType.Index].AsInt32Array();

                // Original: 8 tris (24 indices). 4 boundary edges * 2 segments * 2 tris = 16 side-wall tris -> 24 total tris (72 indices)
                Check(idx.Length == 72, $"ExtrudeFaceRegion built exact 24 tris (72 indices, got {idx.Length})");
                Check(bones.Length == verts.Length * 8, $"ExtrudeFaceRegion preserved 8-bone skinning stride ({bones.Length} == {verts.Length}*8)");
                Check(uvs.Length == verts.Length, "ExtrudeFaceRegion preserved UV array length");
                float maxY = verts.Max(v => v.Y);
                Check(MathF.Abs(maxY - 0.15f) < 0.001f, $"ExtrudeFaceRegion cap reached exact +0.15m (got {maxY:F4}m)");
                bool anyNaN = norms.Any(n => float.IsNaN(n.X) || float.IsNaN(n.Y) || float.IsNaN(n.Z));
                Check(!anyNaN, "ExtrudeFaceRegion normals contain zero NaNs");

                restore?.Invoke();
                var restoredIdx = mi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Index].AsInt32Array();
                Check(restoredIdx.Length == 24, "Restore action reverted mesh back to pristine 8 tris");

                // Localized FlipNormals on triangles 0..1 only
                var flipOp = new MeshExpansionOp
                {
                    Kind = MeshExpansionOpKind.FlipNormals,
                    TargetSurfaceKey = bodyKey,
                    SelectedFaceIndices = new[] { 0, 1 }
                };
                int origT0B = restoredIdx[1], origT0C = restoredIdx[2];
                int origT2B = restoredIdx[7], origT2C = restoredIdx[8];
                MeshExpansionCore.ApplyExpansionOpsToScene(root, new[] { flipOp });
                var flippedIdx = mi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Index].AsInt32Array();
                Check(flippedIdx[1] == origT0C && flippedIdx[2] == origT0B, "Localized FlipNormals reversed selected triangle 0 winding");
                Check(flippedIdx[7] == origT2B && flippedIdx[8] == origT2C, "Localized FlipNormals left unselected triangle 2 untouched");
                root.Free();
            }

            // 3. FilterSignificantBoundaryLoops filters micro hair-card slivers
            {
                var loops = new List<MeshBoundaryLoop>
                {
                    new() { Index = 0, SurfaceKey = "HAIR::s0", IsClosed = false, Perimeter = 0.015f, Edges = new List<MeshBoundaryEdge> { new(), new() } },
                    new() { Index = 1, SurfaceKey = "BODY::s0", IsClosed = true, Perimeter = 0.42f, Edges = Enumerable.Range(0, 16).Select(_ => new MeshBoundaryEdge()).ToList() },
                    new() { Index = 2, SurfaceKey = "HAIR::s0", IsClosed = false, Perimeter = 0.02f, Edges = new List<MeshBoundaryEdge> { new(), new(), new() } }
                };
                var filtered = MeshExpansionCore.FilterSignificantBoundaryLoops(loops);
                Check(filtered.Count == 1 && filtered[0].SurfaceKey == "BODY::s0", "FilterSignificantBoundaryLoops filtered micro hair slivers and kept real rim");
            }

            // 4. Vanilla Hero Mesh Editing via RecomputeHeroDeformations + Export Meta + Pristine Restore
            {
                var hero = new Node3D { Name = "MockVanillaHero" };
                var skel = new Skeleton3D { Name = "Skeleton3D" };
                skel.AddBone("root");
                skel.AddBone("spine_2");
                skel.SetBoneParent(1, 0);
                hero.AddChild(skel);

                var vanillaMi = new MeshInstance3D { Name = "hero_torso", Mesh = BuildUnitQuadGridMesh(use8BoneWeights: true) };
                skel.AddChild(vanillaMi);

                string torsoKey = CustomModelAutoRigger.MakeSurfaceKeepKey("hero_torso", 0);
                var opts = new CustomModelAutoRigger.RiggingOptions
                {
                    OriginalMeshDeformEnabled = false, // Verify decoupled from Tab 1 Hair-Flatten checkbox!
                    OriginalMeshExpansionOps = new List<MeshExpansionOp>
                    {
                        new()
                        {
                            Kind = MeshExpansionOpKind.ExtrudeFaceRegion,
                            TargetSurfaceKey = torsoKey,
                            SelectedFaceIndices = new[] { 0, 1 },
                            Direction = Vector3.Up,
                            LengthMeters = 0.10f,
                            Segments = 1
                        }
                    },
                    OriginalMeshDeformSculpts = new Dictionary<string, Dictionary<int, Vector3>>(StringComparer.OrdinalIgnoreCase)
                    {
                        [torsoKey] = new Dictionary<int, Vector3> { [0] = new Vector3(0f, 0.04f, 0f) }
                    }
                };

                CustomModelAutoRigger.RecomputeHeroDeformations(hero, opts);
                bool markedDeformed = vanillaMi.HasMeta("IsDeformedOriginalMesh") && vanillaMi.GetMeta("IsDeformedOriginalMesh").AsBool();
                bool hasPristine = vanillaMi.HasMeta("OriginalPreDeformMesh");
                var vArr = vanillaMi.Mesh.SurfaceGetArrays(0);
                var vIdx = vArr[(int)Mesh.ArrayType.Index].AsInt32Array();
                var vBones = vArr[(int)Mesh.ArrayType.Bones].AsInt32Array();
                var vVerts = vArr[(int)Mesh.ArrayType.Vertex].AsVector3Array();

                Check(markedDeformed && hasPristine, "RecomputeHeroDeformations stamped IsDeformedOriginalMesh=true & preserved OriginalPreDeformMesh");
                Check(vIdx.Length == 48, $"Vanilla hero ExtrudeFaceRegion added 8 side-wall tris (48 indices, got {vIdx.Length})");
                Check(vBones.Length == vVerts.Length * 8, "Vanilla hero mesh preserved 8-bone skinning weights");
                Check(MathF.Abs(vVerts[0].Y - 0.04f) < 0.001f, $"Vanilla hero sculpt delta applied with OriginalMeshDeformEnabled=false (Y={vVerts[0].Y:F4}m)");

                // Clearing edits must restore pristine vanilla mesh
                CustomModelAutoRigger.RecomputeHeroDeformations(hero, new CustomModelAutoRigger.RiggingOptions());
                var restoredVIdx = vanillaMi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Index].AsInt32Array();
                Check(restoredVIdx.Length == 24 && !vanillaMi.HasMeta("IsDeformedOriginalMesh"), "RecomputeHeroDeformations cleanly restored pristine vanilla mesh on reset");
                hero.Free();
            }

            GD.Print($"=== MeshToolsOverhaulVerificationTest: {_passed} PASS / {_failed} FAIL ===");
            Quit(_failed == 0 ? 0 : 1);
        }
    }
}
