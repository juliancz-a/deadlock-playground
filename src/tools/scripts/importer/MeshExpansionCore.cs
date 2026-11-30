using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace DeadlockPlayground.Importer
{
    public enum MeshExpansionOpKind
    {
        ExtrudeBoundaryLoop = 0,
        GraftLoopToHeroBody = 1,
        FillBoundaryHole = 2,
        FlipNormals = 3,
        ExtrudeFaceRegion = 4
    }

    /// <summary>
    /// Non-destructive, serializable mesh expansion / repair operation applied to an imported or vanilla mesh surface
    /// before rigging and export (Boundary Edge-Loop Extrude, Selected Face-Region Extrude, Neck Graft to Hero Body, Fill Hole, Flip Normals).
    /// </summary>
    public sealed class MeshExpansionOp
    {
        public MeshExpansionOpKind Kind { get; set; } = MeshExpansionOpKind.ExtrudeBoundaryLoop;
        /// <summary>Surface key formatted as "MeshName::s{surfaceIndex}" (or plain "MeshName" matching surface 0).</summary>
        public string TargetSurfaceKey { get; set; } = "";
        public int LoopIndex { get; set; } = 0;
        /// <summary>Optional local-space centroid hint used to re-identify the intended boundary loop across topology edits.</summary>
        public Vector3 SeedCentroidLocal { get; set; } = Vector3.Zero;
        public bool HasSeedCentroid { get; set; } = false;
        /// <summary>Optional triangle indices targeted by ExtrudeFaceRegion or localized FlipNormals.</summary>
        public int[] SelectedFaceIndices { get; set; }
        /// <summary>Extrusion direction in mesh-local space; Vector3.Zero means auto-detect outward rim/selection normal.</summary>
        public Vector3 Direction { get; set; } = Vector3.Zero;
        public float LengthMeters { get; set; } = 0.08f;
        public int Segments { get; set; } = 2;
        public float TaperScale { get; set; } = 1.0f;
        public float GraftTuckMeters { get; set; } = 0.006f;
        public bool CopyTargetBoneWeights { get; set; } = true;

        public MeshExpansionOp Clone() => new()
        {
            Kind = Kind,
            TargetSurfaceKey = TargetSurfaceKey ?? "",
            LoopIndex = LoopIndex,
            SeedCentroidLocal = SeedCentroidLocal,
            HasSeedCentroid = HasSeedCentroid,
            SelectedFaceIndices = SelectedFaceIndices != null ? (int[])SelectedFaceIndices.Clone() : null,
            Direction = Direction,
            LengthMeters = LengthMeters,
            Segments = Segments,
            TaperScale = TaperScale,
            GraftTuckMeters = GraftTuckMeters,
            CopyTargetBoneWeights = CopyTargetBoneWeights
        };
    }

    public sealed class MeshBoundaryEdge
    {
        public int RawA;
        public int RawB;
        public int OppositeRawC;
        public int WeldA;
        public int WeldB;
    }

    public sealed class MeshBoundaryLoop
    {
        public int Index;
        public string SurfaceKey = "";
        public List<MeshBoundaryEdge> Edges = new();
        public Vector3[] OrderedPositions = Array.Empty<Vector3>();
        public Vector3 Centroid;
        public float Perimeter;
        public float MinY;
        public float MaxY;
        public bool IsClosed;
        public Vector3 SuggestedExtrudeDirection = Vector3.Down;
    }

    public sealed class GraftVertexWeightHint
    {
        public int[] HeroBones = new int[4];
        public float[] HeroWeights = new float[4];
        public float BlendAlpha;
    }

    /// <summary>
    /// Essential non-destructive mesh expansion and repair operations for partial / face+neck-only imported models:
    /// weld-aware open boundary loop detection, edge-loop extrusion, shrinkwrap neck graft onto hero torso,
    /// hole capping, and normal flipping. Preserves 4-bone and 8-bone skinning strides and UV islands cleanly.
    /// </summary>
    public static class MeshExpansionCore
    {
        private readonly struct QuantKey : IEquatable<QuantKey>
        {
            public readonly int X, Y, Z;
            public QuantKey(int x, int y, int z) { X = x; Y = y; Z = z; }
            public bool Equals(QuantKey other) => X == other.X && Y == other.Y && Z == other.Z;
            public override bool Equals(object obj) => obj is QuantKey o && Equals(o);
            public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        }

        private readonly struct UndirectedEdgeKey : IEquatable<UndirectedEdgeKey>
        {
            public readonly int A, B;
            public UndirectedEdgeKey(int u, int v)
            {
                if (u <= v) { A = u; B = v; }
                else { A = v; B = u; }
            }
            public bool Equals(UndirectedEdgeKey other) => A == other.A && B == other.B;
            public override bool Equals(object obj) => obj is UndirectedEdgeKey o && Equals(o);
            public override int GetHashCode() => HashCode.Combine(A, B);
        }

        private sealed class SurfaceData
        {
            public Vector3[] Verts;
            public Vector3[] Normals;
            public float[] Tangents;
            public Vector2[] UVs;
            public Vector2[] UV2s;
            public Color[] Colors;
            public int[] Bones;
            public float[] Weights;
            public int BoneStride;
            public int[] Indices;
            public Mesh.PrimitiveType PrimitiveType = Mesh.PrimitiveType.Triangles;
            public Material Material;
        }

        private sealed class HeroGraftPoint
        {
            public Vector3 PosHero;
            public Vector3 NormHero;
            public int[] Bones;
            public float[] Weights;
        }

        // =====================================================================
        // 1. WELD-AWARE OPEN BOUNDARY LOOP DETECTION
        // =====================================================================

        public static List<MeshBoundaryLoop> FindOpenBoundaryLoops(
            Vector3[] verts,
            int[] indices,
            string surfaceKey = "",
            float weldEps = 0.001f)
        {
            var loops = new List<MeshBoundaryLoop>();
            if (verts == null || verts.Length < 3) return loops;

            int vCount = verts.Length;
            int[] tris = indices;
            if (tris == null || tris.Length < 3)
            {
                int triLen = vCount - (vCount % 3);
                if (triLen < 3) return loops;
                tris = new int[triLen];
                for (int i = 0; i < triLen; i++) tris[i] = i;
            }

            // Weld spatially coincident vertices so UV seams are NEVER mistaken for open mesh holes
            float invEps = 1f / MathF.Max(1e-5f, weldEps);
            var quantToWeld = new Dictionary<QuantKey, int>(vCount);
            int[] weldOf = new int[vCount];
            var weldSum = new List<Vector3>(vCount);
            var weldCnt = new List<int>(vCount);

            for (int i = 0; i < vCount; i++)
            {
                Vector3 p = verts[i];
                var qk = new QuantKey(
                    Mathf.RoundToInt(p.X * invEps),
                    Mathf.RoundToInt(p.Y * invEps),
                    Mathf.RoundToInt(p.Z * invEps));
                if (!quantToWeld.TryGetValue(qk, out int wid))
                {
                    wid = weldSum.Count;
                    quantToWeld[qk] = wid;
                    weldSum.Add(p);
                    weldCnt.Add(1);
                }
                else
                {
                    weldSum[wid] += p;
                    weldCnt[wid]++;
                }
                weldOf[i] = wid;
            }

            // Count undirected welded edges across all valid triangles
            var edgeCounts = new Dictionary<UndirectedEdgeKey, int>(tris.Length);
            var edgeFirstInfo = new Dictionary<UndirectedEdgeKey, (int RawA, int RawB, int OppC, int WA, int WB)>(tris.Length);

            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                if ((uint)i0 >= (uint)vCount || (uint)i1 >= (uint)vCount || (uint)i2 >= (uint)vCount) continue;
                int w0 = weldOf[i0], w1 = weldOf[i1], w2 = weldOf[i2];
                if (w0 == w1 || w1 == w2 || w2 == w0) continue;

                void AddEdge(int ra, int rb, int rc, int wa, int wb)
                {
                    var key = new UndirectedEdgeKey(wa, wb);
                    if (edgeCounts.TryGetValue(key, out int c))
                    {
                        edgeCounts[key] = c + 1;
                    }
                    else
                    {
                        edgeCounts[key] = 1;
                        edgeFirstInfo[key] = (ra, rb, rc, wa, wb);
                    }
                }

                AddEdge(i0, i1, i2, w0, w1);
                AddEdge(i1, i2, i0, w1, w2);
                AddEdge(i2, i0, i1, w2, w0);
            }

            // Gather open boundary edges (useCount == 1) and adjacency by start welded vertex
            var boundaryEdges = new List<MeshBoundaryEdge>();
            var outgoingByWeld = new Dictionary<int, List<int>>();
            foreach (var (key, count) in edgeCounts)
            {
                if (count != 1) continue;
                var info = edgeFirstInfo[key];
                int eIdx = boundaryEdges.Count;
                boundaryEdges.Add(new MeshBoundaryEdge
                {
                    RawA = info.RawA,
                    RawB = info.RawB,
                    OppositeRawC = info.OppC,
                    WeldA = info.WA,
                    WeldB = info.WB
                });
                if (!outgoingByWeld.TryGetValue(info.WA, out var list))
                {
                    list = new List<int>(2);
                    outgoingByWeld[info.WA] = list;
                }
                list.Add(eIdx);
            }

            if (boundaryEdges.Count == 0) return loops;

            bool[] visited = new bool[boundaryEdges.Count];
            for (int startIdx = 0; startIdx < boundaryEdges.Count; startIdx++)
            {
                if (visited[startIdx]) continue;

                var chain = new List<MeshBoundaryEdge>();
                int curIdx = startIdx;
                int startWeld = boundaryEdges[startIdx].WeldA;
                bool closed = false;

                while (curIdx >= 0 && !visited[curIdx])
                {
                    visited[curIdx] = true;
                    var e = boundaryEdges[curIdx];
                    chain.Add(e);

                    if (e.WeldB == startWeld && chain.Count >= 3)
                    {
                        closed = true;
                        break;
                    }

                    int nextIdx = -1;
                    if (outgoingByWeld.TryGetValue(e.WeldB, out var candidates))
                    {
                        Vector3 prevDir = (verts[e.RawB] - verts[e.RawA]);
                        prevDir = prevDir.LengthSquared() > 1e-10f ? prevDir.Normalized() : Vector3.Right;
                        float bestDot = -2f;
                        foreach (int cand in candidates)
                        {
                            if (visited[cand]) continue;
                            var ce = boundaryEdges[cand];
                            Vector3 cd = verts[ce.RawB] - verts[ce.RawA];
                            cd = cd.LengthSquared() > 1e-10f ? cd.Normalized() : Vector3.Right;
                            float d = prevDir.Dot(cd);
                            if (d > bestDot)
                            {
                                bestDot = d;
                                nextIdx = cand;
                            }
                        }
                    }
                    curIdx = nextIdx;
                }

                if (chain.Count < 3) continue;

                Vector3 centroid = Vector3.Zero;
                float perimeter = 0f;
                float minY = float.MaxValue;
                float maxY = float.MinValue;
                Vector3 outwardAccum = Vector3.Zero;
                var positions = new Vector3[chain.Count];

                for (int k = 0; k < chain.Count; k++)
                {
                    var e = chain[k];
                    Vector3 pa = verts[e.RawA];
                    Vector3 pb = verts[e.RawB];
                    Vector3 pc = verts[e.OppositeRawC];
                    positions[k] = pa;
                    centroid += pa;
                    perimeter += pa.DistanceTo(pb);
                    if (pa.Y < minY) minY = pa.Y;
                    if (pa.Y > maxY) maxY = pa.Y;

                    // Outward direction along the adjacent triangle away from interior vertex C
                    Vector3 edgeMid = (pa + pb) * 0.5f;
                    Vector3 edgeVec = pb - pa;
                    Vector3 fromInterior = edgeMid - pc;
                    if (edgeVec.LengthSquared() > 1e-10f)
                    {
                        Vector3 edgeDir = edgeVec.Normalized();
                        Vector3 perpOut = fromInterior - edgeDir * fromInterior.Dot(edgeDir);
                        if (perpOut.LengthSquared() > 1e-10f)
                            outwardAccum += perpOut.Normalized() * edgeVec.Length();
                    }
                }

                centroid /= chain.Count;
                Vector3 suggestedDir = outwardAccum.LengthSquared() > 1e-8f
                    ? outwardAccum.Normalized()
                    : Vector3.Down;

                loops.Add(new MeshBoundaryLoop
                {
                    SurfaceKey = surfaceKey ?? "",
                    Edges = chain,
                    OrderedPositions = positions,
                    Centroid = centroid,
                    Perimeter = perimeter,
                    MinY = minY,
                    MaxY = maxY,
                    IsClosed = closed,
                    SuggestedExtrudeDirection = suggestedDir
                });
            }

            // Sort so the lowest significant closed rim (typically an open neck base) is Loop #0
            loops.Sort((a, b) =>
            {
                int closedCmp = b.IsClosed.CompareTo(a.IsClosed);
                if (closedCmp != 0) return closedCmp;
                // Prefer loops with meaningful perimeter (>= 2cm) over tiny pinhole artifacts
                bool aBig = a.Perimeter >= 0.02f;
                bool bBig = b.Perimeter >= 0.02f;
                int bigCmp = bBig.CompareTo(aBig);
                if (bigCmp != 0) return bigCmp;
                int yCmp = a.MinY.CompareTo(b.MinY);
                if (yCmp != 0) return yCmp;
                return b.Perimeter.CompareTo(a.Perimeter);
            });

            for (int i = 0; i < loops.Count; i++) loops[i].Index = i;
            return loops;
        }

        public static List<MeshBoundaryLoop> DetectSceneBoundaryLoops(
            Node3D scene,
            string filterMeshName = null,
            float weldEps = 0.001f)
        {
            var result = new List<MeshBoundaryLoop>();
            if (scene == null || !GodotObject.IsInstanceValid(scene)) return result;

            foreach (var mi in CustomModelAutoRigger.CollectMeshes(scene))
            {
                if (mi?.Mesh == null) continue;
                string mName = mi.Name.ToString();
                if (!string.IsNullOrEmpty(filterMeshName) &&
                    !string.Equals(mName, filterMeshName, StringComparison.OrdinalIgnoreCase))
                    continue;

                for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                {
                    var arr = mi.Mesh.SurfaceGetArrays(s);
                    if (arr == null || arr.Count <= (int)Mesh.ArrayType.Vertex) continue;
                    var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var indices = arr.Count > (int)Mesh.ArrayType.Index && arr[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.PackedInt32Array
                        ? arr[(int)Mesh.ArrayType.Index].AsInt32Array()
                        : null;
                    string sKey = CustomModelAutoRigger.MakeSurfaceKeepKey(mName, s);
                    var surfLoops = FindOpenBoundaryLoops(verts, indices, sKey, weldEps);
                    result.AddRange(surfLoops);
                }
            }
            return result;
        }

        // =====================================================================
        // 2. CORE SURFACE OPERATIONS
        // =====================================================================

        private static SurfaceData ExtractSurfaceData(Mesh mesh, int surfaceIdx)
        {
            var arr = mesh.SurfaceGetArrays(surfaceIdx);
            if (arr == null || arr.Count <= (int)Mesh.ArrayType.Vertex) return null;

            var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (verts == null || verts.Length == 0) return null;

            int vCount = verts.Length;
            var sd = new SurfaceData
            {
                Verts = (Vector3[])verts.Clone(),
                Normals = arr.Count > (int)Mesh.ArrayType.Normal && arr[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.PackedVector3Array
                    ? (Vector3[])arr[(int)Mesh.ArrayType.Normal].AsVector3Array().Clone()
                    : null,
                Tangents = arr.Count > (int)Mesh.ArrayType.Tangent && arr[(int)Mesh.ArrayType.Tangent].VariantType == Variant.Type.PackedFloat32Array
                    ? (float[])arr[(int)Mesh.ArrayType.Tangent].AsFloat32Array().Clone()
                    : null,
                UVs = arr.Count > (int)Mesh.ArrayType.TexUV && arr[(int)Mesh.ArrayType.TexUV].VariantType == Variant.Type.PackedVector2Array
                    ? (Vector2[])arr[(int)Mesh.ArrayType.TexUV].AsVector2Array().Clone()
                    : null,
                UV2s = arr.Count > (int)Mesh.ArrayType.TexUV2 && arr[(int)Mesh.ArrayType.TexUV2].VariantType == Variant.Type.PackedVector2Array
                    ? (Vector2[])arr[(int)Mesh.ArrayType.TexUV2].AsVector2Array().Clone()
                    : null,
                Colors = arr.Count > (int)Mesh.ArrayType.Color && arr[(int)Mesh.ArrayType.Color].VariantType == Variant.Type.PackedColorArray
                    ? (Color[])arr[(int)Mesh.ArrayType.Color].AsColorArray().Clone()
                    : null,
                Bones = arr.Count > (int)Mesh.ArrayType.Bones && arr[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.PackedInt32Array
                    ? (int[])arr[(int)Mesh.ArrayType.Bones].AsInt32Array().Clone()
                    : null,
                Weights = arr.Count > (int)Mesh.ArrayType.Weights && arr[(int)Mesh.ArrayType.Weights].VariantType == Variant.Type.PackedFloat32Array
                    ? (float[])arr[(int)Mesh.ArrayType.Weights].AsFloat32Array().Clone()
                    : null,
                Indices = arr.Count > (int)Mesh.ArrayType.Index && arr[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.PackedInt32Array
                    ? (int[])arr[(int)Mesh.ArrayType.Index].AsInt32Array().Clone()
                    : null,
                PrimitiveType = (mesh as ArrayMesh)?.SurfaceGetPrimitiveType(surfaceIdx) ?? Mesh.PrimitiveType.Triangles,
                Material = mesh.SurfaceGetMaterial(surfaceIdx)
            };

            if (sd.Bones != null && sd.Weights != null && vCount > 0)
            {
                sd.BoneStride = (sd.Bones.Length >= vCount * 8 && sd.Weights.Length >= vCount * 8) ? 8 : 4;
            }
            if (sd.Indices == null || sd.Indices.Length == 0)
            {
                int triLen = vCount - (vCount % 3);
                sd.Indices = new int[triLen];
                for (int i = 0; i < triLen; i++) sd.Indices[i] = i;
            }
            return sd;
        }

        private static void AddSurfaceDataToMesh(ArrayMesh targetMesh, SurfaceData sd)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = sd.Verts;
            if (sd.Normals != null && sd.Normals.Length == sd.Verts.Length)
                arrays[(int)Mesh.ArrayType.Normal] = sd.Normals;
            if (sd.Tangents != null && sd.Tangents.Length == sd.Verts.Length * 4)
                arrays[(int)Mesh.ArrayType.Tangent] = sd.Tangents;
            if (sd.UVs != null && sd.UVs.Length == sd.Verts.Length)
                arrays[(int)Mesh.ArrayType.TexUV] = sd.UVs;
            if (sd.UV2s != null && sd.UV2s.Length == sd.Verts.Length)
                arrays[(int)Mesh.ArrayType.TexUV2] = sd.UV2s;
            if (sd.Colors != null && sd.Colors.Length == sd.Verts.Length)
                arrays[(int)Mesh.ArrayType.Color] = sd.Colors;
            if (sd.Indices != null && sd.Indices.Length > 0)
                arrays[(int)Mesh.ArrayType.Index] = sd.Indices;

            Mesh.ArrayFormat flags = 0;
            if (sd.Bones != null && sd.Weights != null && sd.BoneStride > 0 &&
                sd.Bones.Length == sd.Verts.Length * sd.BoneStride &&
                sd.Weights.Length == sd.Verts.Length * sd.BoneStride)
            {
                arrays[(int)Mesh.ArrayType.Bones] = sd.Bones;
                arrays[(int)Mesh.ArrayType.Weights] = sd.Weights;
                if (sd.BoneStride == 8)
                    flags |= Mesh.ArrayFormat.FlagUse8BoneWeights;
            }

            targetMesh.AddSurfaceFromArrays(sd.PrimitiveType, arrays, null, null, flags);
            if (sd.Material != null)
                targetMesh.SurfaceSetMaterial(targetMesh.GetSurfaceCount() - 1, sd.Material);
        }

        private static MeshBoundaryLoop ResolveLoopForOp(SurfaceData sd, MeshExpansionOp op, string surfaceKey)
        {
            var loops = FindOpenBoundaryLoops(sd.Verts, sd.Indices, surfaceKey);
            if (loops.Count == 0) return null;

            if (op.HasSeedCentroid)
            {
                MeshBoundaryLoop closest = null;
                float bestDistSq = float.MaxValue;
                foreach (var lp in loops)
                {
                    float dSq = lp.Centroid.DistanceSquaredTo(op.SeedCentroidLocal);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        closest = lp;
                    }
                }
                if (closest != null && bestDistSq < 0.05f * 0.05f)
                    return closest;
            }

            int idx = Math.Clamp(op.LoopIndex, 0, loops.Count - 1);
            return loops[idx];
        }

        private static void AppendCopiedAttributes(
            SurfaceData sd,
            int origCount,
            List<Vector3> outVerts,
            List<Vector3> outNorms,
            List<float> outTangents,
            List<Vector2> outUvs,
            List<Vector2> outUv2s,
            List<Color> outColors,
            List<int> outBones,
            List<float> outWeights,
            int srcVertIdx,
            Vector3 newPos,
            Vector3 newNorm)
        {
            outVerts.Add(newPos);
            if (outNorms != null) outNorms.Add(newNorm.LengthSquared() > 1e-8f ? newNorm.Normalized() : Vector3.Up);
            if (outTangents != null)
            {
                int ti = srcVertIdx * 4;
                outTangents.Add(sd.Tangents[ti]);
                outTangents.Add(sd.Tangents[ti + 1]);
                outTangents.Add(sd.Tangents[ti + 2]);
                outTangents.Add(sd.Tangents[ti + 3]);
            }
            if (outUvs != null) outUvs.Add(sd.UVs[srcVertIdx]);
            if (outUv2s != null) outUv2s.Add(sd.UV2s[srcVertIdx]);
            if (outColors != null) outColors.Add(sd.Colors[srcVertIdx]);
            if (outBones != null && outWeights != null && sd.BoneStride > 0)
            {
                int bi = srcVertIdx * sd.BoneStride;
                for (int k = 0; k < sd.BoneStride; k++)
                {
                    outBones.Add(sd.Bones[bi + k]);
                    outWeights.Add(sd.Weights[bi + k]);
                }
            }
        }

        private static void RecomputeNormalsForNewRange(
            List<Vector3> verts,
            List<Vector3> norms,
            List<int> indices,
            int firstNewVert,
            int firstNewTriIndex,
            Vector3[] origNormals,
            Dictionary<int, int> newToOrigRimVert)
        {
            if (norms == null) return;
            int totalVerts = verts.Count;
            var accum = new Vector3[totalVerts - firstNewVert];

            for (int t = firstNewTriIndex; t + 2 < indices.Count; t += 3)
            {
                int i0 = indices[t], i1 = indices[t + 1], i2 = indices[t + 2];
                Vector3 fn = (verts[i1] - verts[i0]).Cross(verts[i2] - verts[i0]);
                if (fn.LengthSquared() < 1e-14f) continue;

                // Orient face normal to agree with the original rim normal (works identically for CW and CCW meshes)
                int refOrig = -1;
                if (i0 < firstNewVert) refOrig = i0;
                else if (i1 < firstNewVert) refOrig = i1;
                else if (i2 < firstNewVert) refOrig = i2;
                else if (newToOrigRimVert.TryGetValue(i0, out int ro)) refOrig = ro;

                if (refOrig >= 0 && origNormals != null && refOrig < origNormals.Length)
                {
                    if (fn.Dot(origNormals[refOrig]) < 0f) fn = -fn;
                }

                if (i0 >= firstNewVert) accum[i0 - firstNewVert] += fn;
                if (i1 >= firstNewVert) accum[i1 - firstNewVert] += fn;
                if (i2 >= firstNewVert) accum[i2 - firstNewVert] += fn;
            }

            for (int v = firstNewVert; v < totalVerts; v++)
            {
                Vector3 n = accum[v - firstNewVert];
                if (n.LengthSquared() > 1e-10f)
                    norms[v] = n.Normalized();
            }
        }

        private static bool ApplyExtrudeRingsInternal(
            SurfaceData sd,
            MeshBoundaryLoop loop,
            int segments,
            Func<int, int, Vector3> computeRingPos,
            Dictionary<int, GraftVertexWeightHint> graftHints = null,
            Func<int, int, GraftVertexWeightHint> computeGraftHint = null)
        {
            if (sd == null || loop == null || loop.Edges.Count < 3) return false;
            segments = Math.Clamp(segments, 1, 6);

            int origCount = sd.Verts.Length;
            int origIdxCount = sd.Indices.Length;

            var outVerts = new List<Vector3>(sd.Verts);
            var outNorms = sd.Normals != null ? new List<Vector3>(sd.Normals) : null;
            var outTangents = sd.Tangents != null ? new List<float>(sd.Tangents) : null;
            var outUvs = sd.UVs != null ? new List<Vector2>(sd.UVs) : null;
            var outUv2s = sd.UV2s != null ? new List<Vector2>(sd.UV2s) : null;
            var outColors = sd.Colors != null ? new List<Color>(sd.Colors) : null;
            var outBones = sd.Bones != null ? new List<int>(sd.Bones) : null;
            var outWeights = sd.Weights != null ? new List<float>(sd.Weights) : null;
            var outIndices = new List<int>(sd.Indices);

            int edgeCount = loop.Edges.Count;
            // Collect unique raw vertex indices referenced along the boundary loop (preserves UV seam splits cleanly!)
            var rimRawVerts = new List<int>(edgeCount + 4);
            var rimRawToSlot = new Dictionary<int, int>(edgeCount + 4);
            for (int k = 0; k < edgeCount; k++)
            {
                int ra = loop.Edges[k].RawA;
                int rb = loop.Edges[k].RawB;
                if (!rimRawToSlot.ContainsKey(ra))
                {
                    rimRawToSlot[ra] = rimRawVerts.Count;
                    rimRawVerts.Add(ra);
                }
                if (!rimRawToSlot.ContainsKey(rb))
                {
                    rimRawToSlot[rb] = rimRawVerts.Count;
                    rimRawVerts.Add(rb);
                }
            }

            // Build ring vertex indices: ringIdx[0][slot] = original rim raw vertex; ringIdx[r][slot] = newly extruded vertex
            int slotCount = rimRawVerts.Count;
            int[][] ringIdx = new int[segments + 1][];
            ringIdx[0] = new int[slotCount];
            for (int s = 0; s < slotCount; s++) ringIdx[0][s] = rimRawVerts[s];

            var newToOrig = new Dictionary<int, int>(slotCount * segments);
            for (int r = 1; r <= segments; r++)
            {
                ringIdx[r] = new int[slotCount];
                for (int s = 0; s < slotCount; s++)
                {
                    int origRaw = rimRawVerts[s];
                    Vector3 newPos = computeRingPos(origRaw, r);
                    Vector3 initNorm = (sd.Normals != null && origRaw < sd.Normals.Length) ? sd.Normals[origRaw] : Vector3.Up;
                    int newV = outVerts.Count;
                    AppendCopiedAttributes(sd, origCount, outVerts, outNorms, outTangents, outUvs, outUv2s, outColors, outBones, outWeights, origRaw, newPos, initNorm);
                    ringIdx[r][s] = newV;
                    newToOrig[newV] = origRaw;

                    if (graftHints != null && computeGraftHint != null)
                    {
                        var hint = computeGraftHint(origRaw, r);
                        if (hint != null) graftHints[newV] = hint;
                    }
                }
            }

            // Emit quads for each ring segment with exact manifold-consistent winding opposite to (RawA -> RawB)
            for (int r = 1; r <= segments; r++)
            {
                for (int k = 0; k < edgeCount; k++)
                {
                    int slotA = rimRawToSlot[loop.Edges[k].RawA];
                    int slotB = rimRawToSlot[loop.Edges[k].RawB];
                    int aPrev = ringIdx[r - 1][slotA];
                    int bPrev = ringIdx[r - 1][slotB];
                    int aCurr = ringIdx[r][slotA];
                    int bCurr = ringIdx[r][slotB];

                    outIndices.Add(bPrev);
                    outIndices.Add(aPrev);
                    outIndices.Add(aCurr);

                    outIndices.Add(bPrev);
                    outIndices.Add(aCurr);
                    outIndices.Add(bCurr);
                }
            }

            RecomputeNormalsForNewRange(outVerts, outNorms, outIndices, origCount, origIdxCount, sd.Normals, newToOrig);

            sd.Verts = outVerts.ToArray();
            if (outNorms != null) sd.Normals = outNorms.ToArray();
            if (outTangents != null) sd.Tangents = outTangents.ToArray();
            if (outUvs != null) sd.UVs = outUvs.ToArray();
            if (outUv2s != null) sd.UV2s = outUv2s.ToArray();
            if (outColors != null) sd.Colors = outColors.ToArray();
            if (outBones != null) sd.Bones = outBones.ToArray();
            if (outWeights != null) sd.Weights = outWeights.ToArray();
            sd.Indices = outIndices.ToArray();
            return true;
        }

        private static bool ApplyExtrudeBoundaryLoop(SurfaceData sd, MeshBoundaryLoop loop, MeshExpansionOp op)
        {
            if (sd == null || loop == null) return false;
            float len = Math.Clamp(op.LengthMeters, 0.005f, 1.5f);
            int segs = Math.Clamp(op.Segments, 1, 6);
            float taper = Math.Clamp(op.TaperScale, 0.2f, 2.5f);
            Vector3 dir = op.Direction.LengthSquared() > 1e-6f
                ? op.Direction.Normalized()
                : (loop.SuggestedExtrudeDirection.LengthSquared() > 1e-6f ? loop.SuggestedExtrudeDirection.Normalized() : Vector3.Down);
            Vector3 center = loop.Centroid;

            return ApplyExtrudeRingsInternal(sd, loop, segs, (origRaw, ring) =>
            {
                float t = (float)ring / segs;
                float scaleR = Mathf.Lerp(1.0f, taper, t);
                Vector3 p0 = sd.Verts[origRaw];
                return center + (p0 - center) * scaleR + dir * (len * t);
            });
        }

        private static bool ApplyGraftLoopToHeroBody(
            SurfaceData sd,
            MeshBoundaryLoop loop,
            MeshExpansionOp op,
            List<HeroGraftPoint> heroPoints,
            Transform3D meshLocalToHero,
            Transform3D heroToMeshLocal,
            Dictionary<int, GraftVertexWeightHint> graftHints)
        {
            if (sd == null || loop == null) return false;
            int segs = Math.Clamp(op.Segments, 1, 6);
            float tuck = Math.Clamp(op.GraftTuckMeters, -0.02f, 0.05f);

            // Fallback cleanly to downward extrude if no hero body points were available
            if (heroPoints == null || heroPoints.Count == 0)
            {
                return ApplyExtrudeBoundaryLoop(sd, loop, new MeshExpansionOp
                {
                    LengthMeters = MathF.Max(0.05f, op.LengthMeters),
                    Segments = segs,
                    TaperScale = op.TaperScale,
                    Direction = op.Direction
                });
            }

            // Compute grafted destination in local space for each unique welded vertex on the loop
            var targetLocalByRaw = new Dictionary<int, (Vector3 DestLocal, HeroGraftPoint BestPt)>();
            var weldToDest = new Dictionary<int, (Vector3 DestLocal, HeroGraftPoint BestPt)>();

            for (int k = 0; k < loop.Edges.Count; k++)
            {
                void ResolveEndpoint(int rawIdx, int weldIdx)
                {
                    if (targetLocalByRaw.ContainsKey(rawIdx)) return;
                    if (weldToDest.TryGetValue(weldIdx, out var cached))
                    {
                        targetLocalByRaw[rawIdx] = cached;
                        return;
                    }

                    Vector3 pHero = meshLocalToHero * sd.Verts[rawIdx];
                    HeroGraftPoint bestWindow = null;
                    float bestWindowScore = float.MaxValue;
                    HeroGraftPoint bestAny = null;
                    float bestAnyDistSq = float.MaxValue;

                    for (int h = 0; h < heroPoints.Count; h++)
                    {
                        var hp = heroPoints[h];
                        Vector3 d = hp.PosHero - pHero;
                        float dSq = d.LengthSquared();
                        if (dSq < bestAnyDistSq)
                        {
                            bestAnyDistSq = dSq;
                            bestAny = hp;
                        }

                        // Prefer hero collar/torso surface slightly below or level with the open neck rim
                        if (hp.PosHero.Y <= pHero.Y + 0.05f && hp.PosHero.Y >= pHero.Y - 0.35f)
                        {
                            // Weight XZ proximity strongly and mild downward preference so neck stays vertical
                            float horizSq = d.X * d.X + d.Z * d.Z;
                            float dy = MathF.Max(0f, pHero.Y - hp.PosHero.Y);
                            float score = horizSq * 2.2f + dy * dy * 0.45f;
                            if (score < bestWindowScore)
                            {
                                bestWindowScore = score;
                                bestWindow = hp;
                            }
                        }
                    }

                    var chosen = bestWindow ?? bestAny;
                    Vector3 destHero = chosen.PosHero - chosen.NormHero * tuck;
                    Vector3 destLocal = heroToMeshLocal * destHero;
                    var entry = (destLocal, chosen);
                    weldToDest[weldIdx] = entry;
                    targetLocalByRaw[rawIdx] = entry;
                }

                ResolveEndpoint(loop.Edges[k].RawA, loop.Edges[k].WeldA);
                ResolveEndpoint(loop.Edges[k].RawB, loop.Edges[k].WeldB);
            }

            // One gentle pass of ring-tangential smoothing on distal targets to eliminate jagged collar steps
            if (loop.Edges.Count >= 4)
            {
                var smoothedByWeld = new Dictionary<int, Vector3>(weldToDest.Count);
                int n = loop.Edges.Count;
                for (int k = 0; k < n; k++)
                {
                    int wPrev = loop.Edges[(k - 1 + n) % n].WeldA;
                    int wCurr = loop.Edges[k].WeldA;
                    int wNext = loop.Edges[(k + 1) % n].WeldA;
                    if (weldToDest.TryGetValue(wCurr, out var vc) &&
                        weldToDest.TryGetValue(wPrev, out var vp) &&
                        weldToDest.TryGetValue(wNext, out var vn))
                    {
                        smoothedByWeld[wCurr] = vc.DestLocal * 0.6f + (vp.DestLocal + vn.DestLocal) * 0.2f;
                    }
                }
                for (int k = 0; k < n; k++)
                {
                    int ra = loop.Edges[k].RawA;
                    int wa = loop.Edges[k].WeldA;
                    if (smoothedByWeld.TryGetValue(wa, out var sm) && targetLocalByRaw.TryGetValue(ra, out var orig))
                        targetLocalByRaw[ra] = (sm, orig.BestPt);
                    int rb = loop.Edges[k].RawB;
                    int wb = loop.Edges[k].WeldB;
                    if (smoothedByWeld.TryGetValue(wb, out var smb) && targetLocalByRaw.TryGetValue(rb, out var origB))
                        targetLocalByRaw[rb] = (smb, origB.BestPt);
                }
            }

            return ApplyExtrudeRingsInternal(
                sd,
                loop,
                segs,
                (origRaw, ring) =>
                {
                    float t = (float)ring / segs;
                    float smoothT = t * t * (3f - 2f * t);
                    Vector3 p0 = sd.Verts[origRaw];
                    Vector3 p1 = targetLocalByRaw.TryGetValue(origRaw, out var tgt) ? tgt.DestLocal : p0;
                    return p0.Lerp(p1, smoothT);
                },
                op.CopyTargetBoneWeights ? graftHints : null,
                (origRaw, ring) =>
                {
                    if (!op.CopyTargetBoneWeights || !targetLocalByRaw.TryGetValue(origRaw, out var tgt) ||
                        tgt.BestPt?.Bones == null || tgt.BestPt.Weights == null)
                        return null;
                    float t = (float)ring / segs;
                    float alpha = Mathf.Clamp(t * t * (3f - 2f * t) * 0.92f, 0f, 0.95f);
                    return new GraftVertexWeightHint
                    {
                        HeroBones = (int[])tgt.BestPt.Bones.Clone(),
                        HeroWeights = (float[])tgt.BestPt.Weights.Clone(),
                        BlendAlpha = alpha
                    };
                });
        }

        private static bool ApplyFillBoundaryHole(SurfaceData sd, MeshBoundaryLoop loop)
        {
            if (sd == null || loop == null || loop.Edges.Count < 3) return false;

            int origCount = sd.Verts.Length;
            int origIdxCount = sd.Indices.Length;
            int n = loop.Edges.Count;

            var outVerts = new List<Vector3>(sd.Verts);
            var outNorms = sd.Normals != null ? new List<Vector3>(sd.Normals) : null;
            var outTangents = sd.Tangents != null ? new List<float>(sd.Tangents) : null;
            var outUvs = sd.UVs != null ? new List<Vector2>(sd.UVs) : null;
            var outUv2s = sd.UV2s != null ? new List<Vector2>(sd.UV2s) : null;
            var outColors = sd.Colors != null ? new List<Color>(sd.Colors) : null;
            var outBones = sd.Bones != null ? new List<int>(sd.Bones) : null;
            var outWeights = sd.Weights != null ? new List<float>(sd.Weights) : null;
            var outIndices = new List<int>(sd.Indices);

            Vector3 avgPos = Vector3.Zero;
            Vector3 avgNorm = Vector3.Zero;
            Vector2 avgUv = Vector2.Zero;
            Vector2 avgUv2 = Vector2.Zero;
            Color avgCol = new Color(0, 0, 0, 0);
            var boneWeightAccum = new Dictionary<int, float>();

            for (int k = 0; k < n; k++)
            {
                int ra = loop.Edges[k].RawA;
                avgPos += sd.Verts[ra];
                if (sd.Normals != null) avgNorm += sd.Normals[ra];
                if (sd.UVs != null) avgUv += sd.UVs[ra];
                if (sd.UV2s != null) avgUv2 += sd.UV2s[ra];
                if (sd.Colors != null) avgCol += sd.Colors[ra];
                if (sd.Bones != null && sd.Weights != null && sd.BoneStride > 0)
                {
                    int bi = ra * sd.BoneStride;
                    for (int s = 0; s < sd.BoneStride; s++)
                    {
                        float w = sd.Weights[bi + s];
                        if (w <= 1e-5f) continue;
                        int b = sd.Bones[bi + s];
                        boneWeightAccum[b] = boneWeightAccum.TryGetValue(b, out float prev) ? prev + w : w;
                    }
                }
            }

            avgPos /= n;
            avgNorm = avgNorm.LengthSquared() > 1e-8f ? avgNorm.Normalized() : Vector3.Down;
            avgUv /= n;
            avgUv2 /= n;
            avgCol = new Color(avgCol.R / n, avgCol.G / n, avgCol.B / n, avgCol.A / n);

            int centerIdx = outVerts.Count;
            outVerts.Add(avgPos);
            if (outNorms != null) outNorms.Add(avgNorm);
            if (outTangents != null)
            {
                int ti = loop.Edges[0].RawA * 4;
                outTangents.Add(sd.Tangents[ti]);
                outTangents.Add(sd.Tangents[ti + 1]);
                outTangents.Add(sd.Tangents[ti + 2]);
                outTangents.Add(sd.Tangents[ti + 3]);
            }
            if (outUvs != null) outUvs.Add(avgUv);
            if (outUv2s != null) outUv2s.Add(avgUv2);
            if (outColors != null) outColors.Add(avgCol);
            if (outBones != null && outWeights != null && sd.BoneStride > 0)
            {
                var topBones = boneWeightAccum.OrderByDescending(kv => kv.Value).Take(sd.BoneStride).ToList();
                float sumW = topBones.Sum(kv => kv.Value);
                if (sumW <= 1e-6f) sumW = 1f;
                for (int s = 0; s < sd.BoneStride; s++)
                {
                    if (s < topBones.Count)
                    {
                        outBones.Add(topBones[s].Key);
                        outWeights.Add(topBones[s].Value / sumW);
                    }
                    else
                    {
                        outBones.Add(0);
                        outWeights.Add(0f);
                    }
                }
            }

            // Manifold-consistent cap fan: reverse shared edge (RawB -> RawA -> center)
            for (int k = 0; k < n; k++)
            {
                outIndices.Add(loop.Edges[k].RawB);
                outIndices.Add(loop.Edges[k].RawA);
                outIndices.Add(centerIdx);
            }

            var newToOrig = new Dictionary<int, int> { [centerIdx] = loop.Edges[0].RawA };
            RecomputeNormalsForNewRange(outVerts, outNorms, outIndices, origCount, origIdxCount, sd.Normals, newToOrig);

            sd.Verts = outVerts.ToArray();
            if (outNorms != null) sd.Normals = outNorms.ToArray();
            if (outTangents != null) sd.Tangents = outTangents.ToArray();
            if (outUvs != null) sd.UVs = outUvs.ToArray();
            if (outUv2s != null) sd.UV2s = outUv2s.ToArray();
            if (outColors != null) sd.Colors = outColors.ToArray();
            if (outBones != null) sd.Bones = outBones.ToArray();
            if (outWeights != null) sd.Weights = outWeights.ToArray();
            sd.Indices = outIndices.ToArray();
            return true;
        }

        /// <summary>
        /// Filters out microscopic hair-card / eyelash sliver loops so 3D rim picking stays clean and readable.
        /// Falls back to all loops if every loop on a tiny prop is below threshold.
        /// </summary>
        public static List<MeshBoundaryLoop> FilterSignificantBoundaryLoops(List<MeshBoundaryLoop> allLoops, float minPerimeter = 0.04f, int minEdges = 4)
        {
            if (allLoops == null || allLoops.Count == 0) return new List<MeshBoundaryLoop>();
            var filtered = allLoops
                .Where(l => l != null && l.Edges != null && l.Edges.Count >= minEdges && l.Perimeter >= minPerimeter)
                .OrderByDescending(l => l.IsClosed)
                .ThenByDescending(l => l.Perimeter)
                .ToList();
            if (filtered.Count == 0)
            {
                filtered = allLoops
                    .Where(l => l != null && l.Edges != null && l.Edges.Count >= 2)
                    .OrderByDescending(l => l.Perimeter)
                    .Take(16)
                    .ToList();
            }
            for (int i = 0; i < filtered.Count; i++) filtered[i].Index = i;
            return filtered;
        }

        private static bool ApplyExtrudeFaceRegion(SurfaceData sd, MeshExpansionOp op)
        {
            if (sd == null || sd.Verts == null || sd.Verts.Length < 3 || sd.Indices == null || sd.Indices.Length < 3)
                return false;
            if (op?.SelectedFaceIndices == null || op.SelectedFaceIndices.Length == 0)
                return false;

            int vCount = sd.Verts.Length;
            int triCount = sd.Indices.Length / 3;
            var selTris = new HashSet<int>();
            foreach (int t in op.SelectedFaceIndices)
            {
                if (t >= 0 && t < triCount) selTris.Add(t);
            }
            if (selTris.Count == 0) return false;

            // Weld spatially coincident vertices (0.5mm grid) so UV seams inside the selected region stay cohesive
            const float invEps = 2000f;
            var quantToWeld = new Dictionary<QuantKey, int>(vCount);
            int[] weldOf = new int[vCount];
            int nextWeld = 0;
            for (int i = 0; i < vCount; i++)
            {
                Vector3 p = sd.Verts[i];
                var qk = new QuantKey(Mathf.RoundToInt(p.X * invEps), Mathf.RoundToInt(p.Y * invEps), Mathf.RoundToInt(p.Z * invEps));
                if (!quantToWeld.TryGetValue(qk, out int wid))
                {
                    wid = nextWeld++;
                    quantToWeld[qk] = wid;
                }
                weldOf[i] = wid;
            }

            // Count undirected welded edges ONLY among selected triangles:
            // edges with count == 1 form the exact outer boundary rim of the selected face region!
            var edgeCounts = new Dictionary<UndirectedEdgeKey, int>(selTris.Count * 3);
            var edgeInfo = new Dictionary<UndirectedEdgeKey, (int RawA, int RawB)>(selTris.Count * 3);
            var selectedRawVerts = new HashSet<int>();
            Vector3 avgNormal = Vector3.Zero;
            Vector3 centroid = Vector3.Zero;

            foreach (int t in selTris)
            {
                int o = t * 3;
                int i0 = sd.Indices[o], i1 = sd.Indices[o + 1], i2 = sd.Indices[o + 2];
                if ((uint)i0 >= (uint)vCount || (uint)i1 >= (uint)vCount || (uint)i2 >= (uint)vCount) continue;

                selectedRawVerts.Add(i0);
                selectedRawVerts.Add(i1);
                selectedRawVerts.Add(i2);

                Vector3 a = sd.Verts[i0], b = sd.Verts[i1], c = sd.Verts[i2];
                centroid += (a + b + c) / 3f;
                Vector3 fn = (b - a).Cross(c - a);
                if (fn.LengthSquared() > 1e-12f) avgNormal += fn;

                int w0 = weldOf[i0], w1 = weldOf[i1], w2 = weldOf[i2];
                void AddSelEdge(int ra, int rb, int wa, int wb)
                {
                    if (wa == wb) return;
                    var key = new UndirectedEdgeKey(wa, wb);
                    if (edgeCounts.TryGetValue(key, out int cnt)) edgeCounts[key] = cnt + 1;
                    else { edgeCounts[key] = 1; edgeInfo[key] = (ra, rb); }
                }
                AddSelEdge(i0, i1, w0, w1);
                AddSelEdge(i1, i2, w1, w2);
                AddSelEdge(i2, i0, w2, w0);
            }

            if (selectedRawVerts.Count == 0) return false;
            centroid /= selTris.Count;

            Vector3 dir = op.Direction.LengthSquared() > 1e-6f
                ? op.Direction.Normalized()
                : (avgNormal.LengthSquared() > 1e-10f ? avgNormal.Normalized() : Vector3.Up);
            float dist = op.LengthMeters;
            int segs = Math.Clamp(op.Segments, 1, 6);
            float taper = Math.Clamp(op.TaperScale, 0.2f, 3.0f);

            var boundaryEdges = new List<(int RawA, int RawB)>();
            foreach (var (key, cnt) in edgeCounts)
            {
                if (cnt == 1) boundaryEdges.Add(edgeInfo[key]);
            }

            int origVertCount = sd.Verts.Length;
            int origIdxCount = sd.Indices.Length;

            var outVerts = new List<Vector3>(sd.Verts);
            var outNorms = sd.Normals != null ? new List<Vector3>(sd.Normals) : null;
            var outTangents = sd.Tangents != null ? new List<float>(sd.Tangents) : null;
            var outUvs = sd.UVs != null ? new List<Vector2>(sd.UVs) : null;
            var outUv2s = sd.UV2s != null ? new List<Vector2>(sd.UV2s) : null;
            var outColors = sd.Colors != null ? new List<Color>(sd.Colors) : null;
            var outBones = sd.Bones != null ? new List<int>(sd.Bones) : null;
            var outWeights = sd.Weights != null ? new List<float>(sd.Weights) : null;
            var outIndices = new List<int>(sd.Indices);
            var newToOrig = new Dictionary<int, int>();

            int CloneVertexAtStep(int origIdx, float tFrac)
            {
                Vector3 p0 = sd.Verts[origIdx];
                Vector3 rel = p0 - centroid;
                float s = Mathf.Lerp(1f, taper, tFrac);
                Vector3 pos = centroid + rel * s + dir * (dist * tFrac);

                int newIdx = outVerts.Count;
                outVerts.Add(pos);
                newToOrig[newIdx] = origIdx;

                if (outNorms != null) outNorms.Add(sd.Normals[origIdx]);
                if (outTangents != null)
                {
                    int ti = origIdx * 4;
                    outTangents.Add(sd.Tangents[ti]);
                    outTangents.Add(sd.Tangents[ti + 1]);
                    outTangents.Add(sd.Tangents[ti + 2]);
                    outTangents.Add(sd.Tangents[ti + 3]);
                }
                if (outUvs != null) outUvs.Add(sd.UVs[origIdx] + new Vector2(0f, tFrac * MathF.Abs(dist) * 0.5f));
                if (outUv2s != null) outUv2s.Add(sd.UV2s[origIdx]);
                if (outColors != null) outColors.Add(sd.Colors[origIdx]);
                if (outBones != null && outWeights != null && sd.BoneStride > 0)
                {
                    int bi = origIdx * sd.BoneStride;
                    for (int k = 0; k < sd.BoneStride; k++)
                    {
                        outBones.Add(sd.Bones[bi + k]);
                        outWeights.Add(sd.Weights[bi + k]);
                    }
                }
                return newIdx;
            }

            // Build ring[1..segs] vertex mappings for boundary vertices, and cap vertices (t=1.0) for all selected vertices
            var ringVertMaps = new Dictionary<int, int>[segs + 1];
            ringVertMaps[0] = new Dictionary<int, int>();
            foreach (var (ra, rb) in boundaryEdges)
            {
                ringVertMaps[0][ra] = ra;
                ringVertMaps[0][rb] = rb;
            }

            for (int r = 1; r <= segs; r++)
            {
                float tFrac = (float)r / segs;
                ringVertMaps[r] = new Dictionary<int, int>();
                if (r < segs)
                {
                    foreach (var (ra, rb) in boundaryEdges)
                    {
                        if (!ringVertMaps[r].ContainsKey(ra)) ringVertMaps[r][ra] = CloneVertexAtStep(ra, tFrac);
                        if (!ringVertMaps[r].ContainsKey(rb)) ringVertMaps[r][rb] = CloneVertexAtStep(rb, tFrac);
                    }
                }
                else
                {
                    // Final ring = extruded cap for ALL selected vertices
                    foreach (int rv in selectedRawVerts)
                    {
                        ringVertMaps[r][rv] = CloneVertexAtStep(rv, 1.0f);
                    }
                }
            }

            // Re-point selected triangles to the newly extruded cap vertices (so selection stays on the cap!)
            var capMap = ringVertMaps[segs];
            foreach (int t in selTris)
            {
                int o = t * 3;
                outIndices[o] = capMap[outIndices[o]];
                outIndices[o + 1] = capMap[outIndices[o + 1]];
                outIndices[o + 2] = capMap[outIndices[o + 2]];
            }

            // Bridge boundary edges across rings 0..segs with clean outward-facing quads
            for (int r = 0; r < segs; r++)
            {
                var prevMap = ringVertMaps[r];
                var nextMap = ringVertMaps[r + 1];
                foreach (var (ra, rb) in boundaryEdges)
                {
                    int pA = prevMap[ra];
                    int pB = prevMap[rb];
                    int nA = nextMap[ra];
                    int nB = nextMap[rb];

                    // Winding matches outward side-wall normal for a CCW front-facing selected triangle (ra -> rb)
                    if (dist >= 0f)
                    {
                        outIndices.Add(pA); outIndices.Add(pB); outIndices.Add(nB);
                        outIndices.Add(pA); outIndices.Add(nB); outIndices.Add(nA);
                    }
                    else
                    {
                        outIndices.Add(pA); outIndices.Add(nB); outIndices.Add(pB);
                        outIndices.Add(pA); outIndices.Add(nA); outIndices.Add(nB);
                    }
                }
            }

            RecomputeNormalsForNewRange(outVerts, outNorms, outIndices, origVertCount, origIdxCount, sd.Normals, newToOrig);

            sd.Verts = outVerts.ToArray();
            if (outNorms != null) sd.Normals = outNorms.ToArray();
            if (outTangents != null) sd.Tangents = outTangents.ToArray();
            if (outUvs != null) sd.UVs = outUvs.ToArray();
            if (outUv2s != null) sd.UV2s = outUv2s.ToArray();
            if (outColors != null) sd.Colors = outColors.ToArray();
            if (outBones != null) sd.Bones = outBones.ToArray();
            if (outWeights != null) sd.Weights = outWeights.ToArray();
            sd.Indices = outIndices.ToArray();
            return true;
        }

        private static bool ApplyFlipNormals(SurfaceData sd, int[] selectedFaceIndices = null)
        {
            if (sd == null || sd.Verts == null || sd.Verts.Length == 0) return false;
            if (selectedFaceIndices != null && selectedFaceIndices.Length > 0 && sd.Indices != null && sd.Indices.Length >= 3)
            {
                int triCount = sd.Indices.Length / 3;
                var flippedVerts = new HashSet<int>();
                var seenTris = new HashSet<int>();
                foreach (int t in selectedFaceIndices)
                {
                    if (t < 0 || t >= triCount || !seenTris.Add(t)) continue;
                    int o = t * 3;
                    (sd.Indices[o + 1], sd.Indices[o + 2]) = (sd.Indices[o + 2], sd.Indices[o + 1]);
                    flippedVerts.Add(sd.Indices[o]);
                    flippedVerts.Add(sd.Indices[o + 1]);
                    flippedVerts.Add(sd.Indices[o + 2]);
                }
                if (sd.Normals != null)
                {
                    foreach (int vi in flippedVerts)
                        if ((uint)vi < (uint)sd.Normals.Length) sd.Normals[vi] = -sd.Normals[vi];
                }
                if (sd.Tangents != null)
                {
                    foreach (int vi in flippedVerts)
                        if (vi * 4 + 3 < sd.Tangents.Length) sd.Tangents[vi * 4 + 3] = -sd.Tangents[vi * 4 + 3];
                }
                return seenTris.Count > 0;
            }

            if (sd.Indices != null && sd.Indices.Length >= 3)
            {
                for (int t = 0; t + 2 < sd.Indices.Length; t += 3)
                {
                    (sd.Indices[t + 1], sd.Indices[t + 2]) = (sd.Indices[t + 2], sd.Indices[t + 1]);
                }
            }
            if (sd.Normals != null)
            {
                for (int i = 0; i < sd.Normals.Length; i++)
                    sd.Normals[i] = -sd.Normals[i];
            }
            if (sd.Tangents != null)
            {
                for (int i = 3; i < sd.Tangents.Length; i += 4)
                    sd.Tangents[i] = -sd.Tangents[i];
            }
            return true;
        }

        /// <summary>
        /// Applies a list of non-destructive MeshExpansionOps directly to a single surface of an existing Mesh
        /// (used for vanilla hero meshes inside RecomputeHeroDeformations). Returns a rebuilt ArrayMesh if modified, else null.
        /// </summary>
        public static ArrayMesh ApplyExpansionOpsToSingleMesh(
            Mesh sourceMesh,
            string meshName,
            IReadOnlyList<MeshExpansionOp> ops,
            Func<int, string> surfaceKeyResolver = null)
        {
            if (sourceMesh == null || ops == null || ops.Count == 0) return null;
            int surfCount = sourceMesh.GetSurfaceCount();
            if (surfCount == 0) return null;

            SurfaceData[] surfArray = null;
            bool anyChanged = false;

            for (int s = 0; s < surfCount; s++)
            {
                string surfKey = surfaceKeyResolver != null
                    ? surfaceKeyResolver(s)
                    : CustomModelAutoRigger.MakeSurfaceKeepKey(meshName, s);

                foreach (var op in ops)
                {
                    if (op == null || string.IsNullOrWhiteSpace(op.TargetSurfaceKey)) continue;
                    bool match = string.Equals(op.TargetSurfaceKey, surfKey, StringComparison.OrdinalIgnoreCase) ||
                                 (s == 0 && string.Equals(op.TargetSurfaceKey, meshName, StringComparison.OrdinalIgnoreCase));
                    if (!match) continue;

                    if (surfArray == null)
                    {
                        surfArray = new SurfaceData[surfCount];
                        for (int k = 0; k < surfCount; k++) surfArray[k] = ExtractSurfaceData(sourceMesh, k);
                    }
                    var sd = surfArray[s];
                    if (sd == null) continue;

                    switch (op.Kind)
                    {
                        case MeshExpansionOpKind.ExtrudeFaceRegion:
                            anyChanged |= ApplyExtrudeFaceRegion(sd, op);
                            break;
                        case MeshExpansionOpKind.ExtrudeBoundaryLoop:
                        {
                            var lp = ResolveLoopForOp(sd, op, surfKey);
                            if (lp != null) anyChanged |= ApplyExtrudeBoundaryLoop(sd, lp, op);
                            break;
                        }
                        case MeshExpansionOpKind.FillBoundaryHole:
                        {
                            var lp = ResolveLoopForOp(sd, op, surfKey);
                            if (lp != null) anyChanged |= ApplyFillBoundaryHole(sd, lp);
                            break;
                        }
                        case MeshExpansionOpKind.FlipNormals:
                            anyChanged |= ApplyFlipNormals(sd, op.SelectedFaceIndices);
                            break;
                    }
                }
            }

            if (!anyChanged || surfArray == null) return null;
            var rebuilt = new ArrayMesh();
            for (int s = 0; s < surfArray.Length; s++)
            {
                if (surfArray[s] != null) AddSurfaceDataToMesh(rebuilt, surfArray[s]);
            }
            return rebuilt;
        }

        // =====================================================================
        // 3. SCENE-LEVEL NON-DESTRUCTIVE APPLICATION & POST-RIG WEIGHT BLEND
        // =====================================================================

        private static List<HeroGraftPoint> CollectHeroGraftPoints(
            Node3D heroNode,
            Skeleton3D heroSkeleton,
            List<string> keptSubmeshNames,
            string targetRigPrefix)
        {
            var pts = new List<HeroGraftPoint>();
            if (heroNode == null || !GodotObject.IsInstanceValid(heroNode)) return pts;

            Skin fallbackSkin = CustomModelAutoRigger.FindSkin(heroNode);
            var keptSet = (keptSubmeshNames != null && keptSubmeshNames.Count > 0)
                ? new HashSet<string>(keptSubmeshNames, StringComparer.OrdinalIgnoreCase)
                : null;

            foreach (var mi in CustomModelAutoRigger.CollectOriginalHeroMeshes(heroNode))
            {
                if (mi?.Mesh == null) continue;
                string mName = mi.Name.ToString();
                Transform3D toHero = CustomModelAutoRigger.ComputeTransformRelativeToRoot(mi, heroNode);
                Basis normToHero = toHero.Basis.Inverse().Transposed();
                Skin sk = mi.Skin ?? fallbackSkin;

                for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                {
                    if (keptSet != null && !CustomModelAutoRigger.IsOriginalSurfaceKept(keptSubmeshNames, mName, s))
                    {
                        // Still allow if no kept surfaces matched at all (handled below)
                        if (pts.Count > 0) continue;
                    }

                    var arr = mi.Mesh.SurfaceGetArrays(s);
                    if (arr == null || arr.Count <= (int)Mesh.ArrayType.Vertex) continue;
                    var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    if (verts == null || verts.Length == 0) continue;
                    var norms = arr.Count > (int)Mesh.ArrayType.Normal && arr[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.PackedVector3Array
                        ? arr[(int)Mesh.ArrayType.Normal].AsVector3Array()
                        : null;
                    var bones = arr.Count > (int)Mesh.ArrayType.Bones && arr[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.PackedInt32Array
                        ? arr[(int)Mesh.ArrayType.Bones].AsInt32Array()
                        : null;
                    var weights = arr.Count > (int)Mesh.ArrayType.Weights && arr[(int)Mesh.ArrayType.Weights].VariantType == Variant.Type.PackedFloat32Array
                        ? arr[(int)Mesh.ArrayType.Weights].AsFloat32Array()
                        : null;
                    int stride = (bones != null && weights != null && bones.Length >= verts.Length * 8 && weights.Length >= verts.Length * 8) ? 8 : 4;

                    int step = Math.Max(1, verts.Length / 2500);
                    for (int v = 0; v < verts.Length; v += step)
                    {
                        int[] b4 = new int[4];
                        float[] w4 = new float[4];
                        bool hasW = false;
                        if (bones != null && weights != null && bones.Length >= (v + 1) * stride)
                        {
                            float sum = 0f;
                            for (int k = 0; k < 4 && k < stride; k++)
                            {
                                float w = weights[v * stride + k];
                                if (w <= 1e-4f) continue;
                                int bi = bones[v * stride + k];
                                int skIdx = (sk != null && heroSkeleton != null)
                                    ? ResolveHeroSkinBindIndex(sk, bi, heroSkeleton)
                                    : bi;
                                if (skIdx >= 0)
                                {
                                    b4[k] = skIdx;
                                    w4[k] = w;
                                    sum += w;
                                }
                            }
                            if (sum > 1e-5f)
                            {
                                for (int k = 0; k < 4; k++) w4[k] /= sum;
                                hasW = true;
                            }
                        }

                        if (!string.IsNullOrEmpty(targetRigPrefix) && hasW && heroSkeleton != null)
                        {
                            string domName = b4[0] >= 0 && b4[0] < heroSkeleton.GetBoneCount()
                                ? heroSkeleton.GetBoneName(b4[0])
                                : "";
                            if (!domName.StartsWith(targetRigPrefix, StringComparison.OrdinalIgnoreCase))
                                continue;
                        }

                        Vector3 n = (norms != null && v < norms.Length) ? (normToHero * norms[v]) : Vector3.Forward;
                        n = n.LengthSquared() > 1e-8f ? n.Normalized() : Vector3.Forward;
                        pts.Add(new HeroGraftPoint
                        {
                            PosHero = toHero * verts[v],
                            NormHero = n,
                            Bones = hasW ? b4 : null,
                            Weights = hasW ? w4 : null
                        });
                    }
                }
            }
            return pts;
        }

        private static int ResolveHeroSkinBindIndex(Skin skin, int bindIdx, Skeleton3D skel)
        {
            if (skin == null || skel == null || bindIdx < 0 || bindIdx >= skin.GetBindCount()) return -1;
            string bName = skin.GetBindName(bindIdx);
            if (!string.IsNullOrEmpty(bName))
            {
                int found = skel.FindBone(bName);
                if (found >= 0) return found;
            }
            int boneIdx = skin.GetBindBone(bindIdx);
            return (boneIdx >= 0 && boneIdx < skel.GetBoneCount()) ? boneIdx : -1;
        }

        public static Action ApplyExpansionOpsToScene(
            Node3D importedScene,
            IReadOnlyList<MeshExpansionOp> ops,
            Node3D heroNode = null,
            Skeleton3D heroSkeleton = null,
            Transform3D alignedTransform = default,
            List<string> keptOriginalSubmeshes = null,
            string targetRigPrefix = "",
            Dictionary<string, Dictionary<int, GraftVertexWeightHint>> outGraftWeightsBySurfaceKey = null)
        {
            if (importedScene == null || !GodotObject.IsInstanceValid(importedScene) || ops == null || ops.Count == 0)
                return null;

            bool needsHeroPoints = ops.Any(o => o != null && o.Kind == MeshExpansionOpKind.GraftLoopToHeroBody);
            List<HeroGraftPoint> heroPoints = needsHeroPoints
                ? CollectHeroGraftPoints(heroNode, heroSkeleton, keptOriginalSubmeshes, targetRigPrefix)
                : null;

            if (alignedTransform == default)
                alignedTransform = Transform3D.Identity;

            var meshesByName = new Dictionary<string, MeshInstance3D>(StringComparer.OrdinalIgnoreCase);
            foreach (var mi in CustomModelAutoRigger.CollectMeshes(importedScene))
            {
                if (mi?.Mesh == null) continue;
                meshesByName[mi.Name.ToString()] = mi;
            }

            // Group ops by target mesh name while preserving exact execution order per surface
            var origBackups = new Dictionary<MeshInstance3D, Mesh>();
            var workingSurfaces = new Dictionary<MeshInstance3D, SurfaceData[]>();

            foreach (var op in ops)
            {
                if (op == null || string.IsNullOrWhiteSpace(op.TargetSurfaceKey)) continue;

                string meshName = op.TargetSurfaceKey;
                int surfIdx = 0;
                int sep = op.TargetSurfaceKey.IndexOf(CustomModelAutoRigger.SurfaceKeepSeparator, StringComparison.Ordinal);
                if (sep >= 0)
                {
                    meshName = op.TargetSurfaceKey[..sep];
                    if (!int.TryParse(op.TargetSurfaceKey[(sep + CustomModelAutoRigger.SurfaceKeepSeparator.Length)..], out surfIdx))
                        surfIdx = 0;
                }

                if (!meshesByName.TryGetValue(meshName, out var mi) || mi?.Mesh == null) continue;
                if (surfIdx < 0 || surfIdx >= mi.Mesh.GetSurfaceCount()) continue;

                if (!workingSurfaces.TryGetValue(mi, out var surfArray))
                {
                    origBackups[mi] = mi.Mesh;
                    surfArray = new SurfaceData[mi.Mesh.GetSurfaceCount()];
                    for (int s = 0; s < surfArray.Length; s++)
                        surfArray[s] = ExtractSurfaceData(mi.Mesh, s);
                    workingSurfaces[mi] = surfArray;
                }

                var sd = surfArray[surfIdx];
                if (sd == null) continue;

                string canonicalKey = CustomModelAutoRigger.MakeSurfaceKeepKey(meshName, surfIdx);
                switch (op.Kind)
                {
                    case MeshExpansionOpKind.ExtrudeBoundaryLoop:
                    {
                        var loop = ResolveLoopForOp(sd, op, canonicalKey);
                        if (loop != null) ApplyExtrudeBoundaryLoop(sd, loop, op);
                        break;
                    }
                    case MeshExpansionOpKind.GraftLoopToHeroBody:
                    {
                        var loop = ResolveLoopForOp(sd, op, canonicalKey);
                        if (loop != null)
                        {
                            Transform3D miToScene = CustomModelAutoRigger.ComputeTransformRelativeToRoot(mi, importedScene);
                            Transform3D localToHero = alignedTransform * miToScene;
                            Transform3D heroToLocal = MathF.Abs(localToHero.Basis.Determinant()) > 1e-8f
                                ? localToHero.AffineInverse()
                                : Transform3D.Identity;

                            Dictionary<int, GraftVertexWeightHint> surfHints = null;
                            if (outGraftWeightsBySurfaceKey != null && op.CopyTargetBoneWeights)
                            {
                                if (!outGraftWeightsBySurfaceKey.TryGetValue(canonicalKey, out surfHints))
                                {
                                    surfHints = new Dictionary<int, GraftVertexWeightHint>();
                                    outGraftWeightsBySurfaceKey[canonicalKey] = surfHints;
                                }
                            }
                            ApplyGraftLoopToHeroBody(sd, loop, op, heroPoints, localToHero, heroToLocal, surfHints);
                        }
                        break;
                    }
                    case MeshExpansionOpKind.FillBoundaryHole:
                    {
                        var loop = ResolveLoopForOp(sd, op, canonicalKey);
                        if (loop != null) ApplyFillBoundaryHole(sd, loop);
                        break;
                    }
                    case MeshExpansionOpKind.FlipNormals:
                    {
                        ApplyFlipNormals(sd, op.SelectedFaceIndices);
                        break;
                    }
                    case MeshExpansionOpKind.ExtrudeFaceRegion:
                    {
                        ApplyExtrudeFaceRegion(sd, op);
                        break;
                    }
                }
            }

            if (workingSurfaces.Count == 0) return null;

            foreach (var (mi, surfArray) in workingSurfaces)
            {
                var rebuilt = new ArrayMesh();
                for (int s = 0; s < surfArray.Length; s++)
                {
                    if (surfArray[s] != null)
                        AddSurfaceDataToMesh(rebuilt, surfArray[s]);
                }
                mi.Mesh = rebuilt;
            }

            return () =>
            {
                foreach (var (mi, origMesh) in origBackups)
                {
                    if (GodotObject.IsInstanceValid(mi))
                        mi.Mesh = origMesh;
                }
            };
        }

        /// <summary>
        /// Post-rig pass that smoothly blends grafted collar vertices toward the nearest hero body surface's
        /// bone weights so grafted face+neck models bend cleanly with the hero's neck/chest bones without tearing.
        /// </summary>
        public static void ApplyGraftHeroWeightBlends(
            List<MeshInstance3D> riggedMeshes,
            Skeleton3D heroSkeleton,
            Dictionary<string, Dictionary<int, GraftVertexWeightHint>> graftWeightsBySurfaceKey)
        {
            if (riggedMeshes == null || heroSkeleton == null || graftWeightsBySurfaceKey == null || graftWeightsBySurfaceKey.Count == 0)
                return;

            foreach (var mi in riggedMeshes)
            {
                if (mi?.Mesh == null || mi.Skin == null) continue;
                string mName = mi.Name.ToString();
                bool anySurfaceChanged = false;
                var rebuilt = new ArrayMesh();

                // Resolve canonical original mesh name & surface index from rigged submesh naming ("MeshName_surfN" / "MeshName_prop_surfN")
                string parsedBaseName = mName;
                int parsedOrigSurf = -1;
                int surfTagIdx = mName.LastIndexOf("_prop_surf", StringComparison.OrdinalIgnoreCase);
                int surfTagLen = 10;
                if (surfTagIdx < 0)
                {
                    surfTagIdx = mName.LastIndexOf("_surf", StringComparison.OrdinalIgnoreCase);
                    surfTagLen = 5;
                }
                if (surfTagIdx > 0 && int.TryParse(mName[(surfTagIdx + surfTagLen)..], out int parsedS))
                {
                    parsedBaseName = mName[..surfTagIdx];
                    parsedOrigSurf = parsedS;
                }

                // Map hero skeleton bone index -> skin bind index on this mesh (cloning Skin if we need to append neck/chest binds)
                Skin workingSkin = mi.Skin;
                bool skinCloned = false;
                var skelToBind = new Dictionary<int, int>();
                for (int bi = 0; bi < workingSkin.GetBindCount(); bi++)
                {
                    int skIdx = ResolveHeroSkinBindIndex(workingSkin, bi, heroSkeleton);
                    if (skIdx >= 0 && !skelToBind.ContainsKey(skIdx))
                        skelToBind[skIdx] = bi;
                }

                for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                {
                    var sd = ExtractSurfaceData(mi.Mesh, s);
                    if (sd == null) continue;

                    Dictionary<int, GraftVertexWeightHint> vertHints = null;
                    if (parsedOrigSurf >= 0 && s == 0)
                    {
                        graftWeightsBySurfaceKey.TryGetValue(
                            CustomModelAutoRigger.MakeSurfaceKeepKey(parsedBaseName, parsedOrigSurf),
                            out vertHints);
                    }
                    if (vertHints == null)
                    {
                        graftWeightsBySurfaceKey.TryGetValue(
                            CustomModelAutoRigger.MakeSurfaceKeepKey(mName, s),
                            out vertHints);
                    }

                    if (vertHints != null && vertHints.Count > 0 &&
                        sd.Bones != null && sd.Weights != null && sd.BoneStride > 0)
                    {
                        var accum = new Dictionary<int, float>(8);
                        foreach (var (vIdx, hint) in vertHints)
                        {
                            if (vIdx < 0 || vIdx >= sd.Verts.Length || hint == null || hint.BlendAlpha <= 1e-4f)
                                continue;

                            accum.Clear();
                            float keepAlpha = 1f - hint.BlendAlpha;
                            int baseIdx = vIdx * sd.BoneStride;
                            for (int k = 0; k < sd.BoneStride; k++)
                            {
                                float w = sd.Weights[baseIdx + k] * keepAlpha;
                                if (w <= 1e-5f) continue;
                                int b = sd.Bones[baseIdx + k];
                                accum[b] = accum.TryGetValue(b, out float prev) ? prev + w : w;
                            }

                            for (int k = 0; k < 4 && k < hint.HeroBones.Length; k++)
                            {
                                float hw = hint.HeroWeights[k] * hint.BlendAlpha;
                                if (hw <= 1e-5f) continue;
                                int hbIdx = hint.HeroBones[k];
                                if (hbIdx < 0 || hbIdx >= heroSkeleton.GetBoneCount()) continue;
                                if (!skelToBind.TryGetValue(hbIdx, out int bindIdx))
                                {
                                    if (!skinCloned)
                                    {
                                        workingSkin = (Skin)workingSkin.Duplicate();
                                        skinCloned = true;
                                    }
                                    bindIdx = workingSkin.GetBindCount();
                                    workingSkin.AddNamedBind(
                                        heroSkeleton.GetBoneName(hbIdx),
                                        heroSkeleton.GetBoneGlobalRest(hbIdx).AffineInverse());
                                    skelToBind[hbIdx] = bindIdx;
                                }
                                accum[bindIdx] = accum.TryGetValue(bindIdx, out float prev) ? prev + hw : hw;
                            }

                            if (accum.Count > 0)
                            {
                                var top = accum.OrderByDescending(kv => kv.Value).Take(sd.BoneStride).ToList();
                                float sum = top.Sum(kv => kv.Value);
                                if (sum > 1e-6f)
                                {
                                    for (int k = 0; k < sd.BoneStride; k++)
                                    {
                                        if (k < top.Count)
                                        {
                                            sd.Bones[baseIdx + k] = top[k].Key;
                                            sd.Weights[baseIdx + k] = top[k].Value / sum;
                                        }
                                        else
                                        {
                                            sd.Bones[baseIdx + k] = 0;
                                            sd.Weights[baseIdx + k] = 0f;
                                        }
                                    }
                                    anySurfaceChanged = true;
                                }
                            }
                        }
                    }
                    AddSurfaceDataToMesh(rebuilt, sd);
                }

                if (anySurfaceChanged)
                {
                    if (skinCloned) mi.Skin = workingSkin;
                    mi.Mesh = rebuilt;
                }
            }
        }
    }
}

