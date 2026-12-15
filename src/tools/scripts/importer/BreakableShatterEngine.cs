using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace DeadlockPlayground.Importer
{
    public enum BreakableShatterPattern
    {
        Voronoi = 0,
        CleanGrid = 1,
        HorizontalSlices = 2,
        VerticalSlices = 3
    }

    /// <summary>
    /// Serializable fracture configuration shared 1:1 between the Custom Model Importer's
    /// Meshes Tab 3D preview, .dpp workspace files, and <see cref="CustomModelExporter"/>.
    /// All 3D coordinates are stored in prop/hero Godot meter-space.
    /// </summary>
    public sealed class BreakableShatterConfig
    {
        public bool Enabled { get; set; } = true;
        public BreakableShatterPattern Pattern { get; set; } = BreakableShatterPattern.Voronoi;
        public int RandomSeed { get; set; } = 1337;
        public float Jitter { get; set; } = 0.35f;
        public bool CleanPlaneClip { get; set; } = true;
        public bool CapCutFaces { get; set; } = true;

        /// <summary>
        /// Optional explicit 3D fracture seed positions in Godot meter-space.
        /// When non-empty and matching the target piece count, overrides procedural seed placement.
        /// </summary>
        public List<Vector3> CustomSeedPositions { get; set; } = new();

        /// <summary>
        /// Connected mesh island overrides mapping <c>"{submeshKey}#{islandId}"</c> -> <c>pieceIndex</c>.
        /// Locked islands bypass plane clipping so whole parts (e.g. doors, handles, signs) stay intact.
        /// </summary>
        public Dictionary<string, int> IslandPieceOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Optional per-piece external <c>.glb</c>/<c>.fbx</c> override paths keyed by <c>pieceIndex</c>.
        /// </summary>
        public Dictionary<int, string> CustomPieceModelPaths { get; set; } = new();

        /// <summary>
        /// Piece indices explicitly hidden/disabled by the user.
        /// </summary>
        public HashSet<int> HiddenPieceIndices { get; set; } = new();

        public BreakableShatterConfig Clone()
        {
            return new BreakableShatterConfig
            {
                Enabled = Enabled,
                Pattern = Pattern,
                RandomSeed = RandomSeed,
                Jitter = Jitter,
                CleanPlaneClip = CleanPlaneClip,
                CapCutFaces = CapCutFaces,
                CustomSeedPositions = CustomSeedPositions != null ? new List<Vector3>(CustomSeedPositions) : new List<Vector3>(),
                IslandPieceOverrides = IslandPieceOverrides != null
                    ? new Dictionary<string, int>(IslandPieceOverrides, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                CustomPieceModelPaths = CustomPieceModelPaths != null
                    ? new Dictionary<int, string>(CustomPieceModelPaths)
                    : new Dictionary<int, string>(),
                HiddenPieceIndices = HiddenPieceIndices != null
                    ? new HashSet<int>(HiddenPieceIndices)
                    : new HashSet<int>()
            };
        }
    }

    /// <summary>
    /// Pure C# fracture &amp; Sutherland-Hodgman plane-clipping engine used identically by the
    /// interactive 3D preview in the Custom Model Importer and CSDK13 breakable piece export.
    /// </summary>
    public static class BreakableShatterEngine
    {
        public sealed class InputSubmesh
        {
            public string SubmeshKey { get; init; } = "";
            public string MaterialName { get; init; } = "custom_mat";
            public Material PreviewMaterial { get; init; }
            public Vector3[] Vertices { get; init; } = Array.Empty<Vector3>();
            public Vector3[] Normals { get; init; } = Array.Empty<Vector3>();
            public Vector2[] UVs { get; init; } = Array.Empty<Vector2>();
            public int[] Indices { get; init; } = Array.Empty<int>();
        }

        public readonly struct ShatterTriangle
        {
            public readonly string MaterialName;
            public readonly Material PreviewMaterial;
            public readonly Vector3 V0, N0;
            public readonly Vector2 Uv0;
            public readonly Vector3 V1, N1;
            public readonly Vector2 Uv1;
            public readonly Vector3 V2, N2;
            public readonly Vector2 Uv2;
            public readonly bool IsCapFace;

            public ShatterTriangle(
                string matName, Material previewMat,
                Vector3 v0, Vector3 n0, Vector2 uv0,
                Vector3 v1, Vector3 n1, Vector2 uv1,
                Vector3 v2, Vector3 n2, Vector2 uv2,
                bool isCapFace = false)
            {
                MaterialName = matName;
                PreviewMaterial = previewMat;
                V0 = v0; N0 = n0; Uv0 = uv0;
                V1 = v1; N1 = n1; Uv1 = uv1;
                V2 = v2; N2 = n2; Uv2 = uv2;
                IsCapFace = isCapFace;
            }
        }

        public sealed class ShatteredPieceResult
        {
            public int PieceIndex { get; init; }
            public Vector3 SeedPosition { get; set; }
            public Vector3 Centroid { get; set; }
            public bool IsHidden { get; set; }
            public bool HasLockedIslands { get; set; }
            public bool IsCustomMeshOverride { get; set; }
            public List<ShatterTriangle> Triangles { get; } = new();
        }

        private readonly struct ClipVertex
        {
            public readonly Vector3 Pos;
            public readonly Vector3 Normal;
            public readonly Vector2 Uv;

            public ClipVertex(Vector3 pos, Vector3 normal, Vector2 uv)
            {
                Pos = pos;
                Normal = normal;
                Uv = uv;
            }

            public static ClipVertex Lerp(in ClipVertex a, in ClipVertex b, float t)
            {
                Vector3 n = a.Normal.Lerp(b.Normal, t);
                float nLenSq = n.LengthSquared();
                n = nLenSq > 1e-10f ? n / MathF.Sqrt(nLenSq) : Vector3.Up;
                return new ClipVertex(
                    a.Pos.Lerp(b.Pos, t),
                    n,
                    a.Uv.Lerp(b.Uv, t));
            }
        }

        public static Aabb ComputeCombinedBounds(IReadOnlyList<InputSubmesh> submeshes)
        {
            Vector3 min = new(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 max = new(float.MinValue, float.MinValue, float.MinValue);
            bool any = false;

            if (submeshes != null)
            {
                foreach (var sm in submeshes)
                {
                    if (sm?.Vertices == null) continue;
                    for (int i = 0; i < sm.Vertices.Length; i++)
                    {
                        Vector3 v = sm.Vertices[i];
                        min = new Vector3(MathF.Min(min.X, v.X), MathF.Min(min.Y, v.Y), MathF.Min(min.Z, v.Z));
                        max = new Vector3(MathF.Max(max.X, v.X), MathF.Max(max.Y, v.Y), MathF.Max(max.Z, v.Z));
                        any = true;
                    }
                }
            }

            if (!any)
                return new Aabb(new Vector3(-0.5f, 0f, -0.5f), new Vector3(1f, 2f, 1f));

            Vector3 size = max - min;
            size = new Vector3(MathF.Max(size.X, 0.02f), MathF.Max(size.Y, 0.02f), MathF.Max(size.Z, 0.02f));
            return new Aabb(min, size);
        }

        /// <summary>
        /// Generates <paramref name="pieceCount"/> 3D fracture seed positions in Godot meter-space.
        /// Respects <see cref="BreakableShatterConfig.CustomSeedPositions"/> when count matches.
        /// </summary>
        public static List<Vector3> ResolveSeeds(
            Aabb bounds,
            int pieceCount,
            BreakableShatterConfig config)
        {
            int n = Math.Max(1, pieceCount);
            config ??= new BreakableShatterConfig();

            if (config.CustomSeedPositions != null && config.CustomSeedPositions.Count == n)
                return new List<Vector3>(config.CustomSeedPositions);

            var seeds = new List<Vector3>(n);
            Vector3 min = bounds.Position;
            Vector3 size = bounds.Size;
            Vector3 max = min + size;
            var rng = new Random(config.RandomSeed);

            if (n == 1)
            {
                seeds.Add(min + size * 0.5f);
                return seeds;
            }

            switch (config.Pattern)
            {
                case BreakableShatterPattern.HorizontalSlices:
                {
                    // Primarily Y-stacked horizontal slabs; split wider tiers into 2 X columns when n >= 6
                    int colsX = n >= 6 ? 2 : 1;
                    int rowsY = (int)MathF.Ceiling((float)n / colsX);
                    for (int i = 0; i < n; i++)
                    {
                        int col = i % colsX;
                        int row = i / colsX;
                        float fx = colsX == 1 ? 0.5f : (col + 0.5f) / colsX;
                        float fy = (row + 0.5f) / rowsY;
                        float fz = 0.5f;
                        Vector3 basePt = new(
                            Mathf.Lerp(min.X, max.X, fx),
                            Mathf.Lerp(min.Y, max.Y, fy),
                            Mathf.Lerp(min.Z, max.Z, fz));
                        seeds.Add(ApplyJitter(basePt, min, max, size / new Vector3(colsX, rowsY, 2f), config.Jitter * 0.35f, rng));
                    }
                    break;
                }

                case BreakableShatterPattern.VerticalSlices:
                {
                    // Vertical columns distributed in X and Z
                    int colsX = Math.Max(2, (int)MathF.Ceiling(MathF.Sqrt(n)));
                    int colsZ = (int)MathF.Ceiling((float)n / colsX);
                    for (int i = 0; i < n; i++)
                    {
                        int cx = i % colsX;
                        int cz = i / colsX;
                        float fx = (cx + 0.5f) / colsX;
                        float fz = (cz + 0.5f) / colsZ;
                        Vector3 basePt = new(
                            Mathf.Lerp(min.X, max.X, fx),
                            min.Y + size.Y * 0.5f,
                            Mathf.Lerp(min.Z, max.Z, fz));
                        seeds.Add(ApplyJitter(basePt, min, max, size / new Vector3(colsX, 2f, colsZ), config.Jitter * 0.35f, rng));
                    }
                    break;
                }

                case BreakableShatterPattern.CleanGrid:
                case BreakableShatterPattern.Voronoi:
                default:
                {
                    // Aspect-aware 3D grid subdivision so tall props (like vending machines / vaults) get more Y divisions
                    ComputeAspectGridDimensions(n, size, out int nx, out int ny, out int nz);
                    float effJitter = config.Pattern == BreakableShatterPattern.CleanGrid ? 0f : config.Jitter;
                    Vector3 cellSize = new(size.X / nx, size.Y / ny, size.Z / nz);

                    for (int i = 0; i < n; i++)
                    {
                        int ix = i % nx;
                        int iz = (i / nx) % nz;
                        int iy = i / (nx * nz);
                        // Clamp iy into [0, ny-1] while keeping remainder spread cleanly
                        float fx = (ix + 0.5f) / nx;
                        float fy = Math.Clamp((iy + 0.5f) / ny, 0.08f, 0.92f);
                        float fz = (iz + 0.5f) / nz;
                        Vector3 basePt = new(
                            Mathf.Lerp(min.X, max.X, fx),
                            Mathf.Lerp(min.Y, max.Y, fy),
                            Mathf.Lerp(min.Z, max.Z, fz));
                        seeds.Add(ApplyJitter(basePt, min, max, cellSize, effJitter, rng));
                    }
                    break;
                }
            }

            // Guarantee no two seeds are near-coincident (prevents zero-normal bisector planes)
            for (int i = 1; i < seeds.Count; i++)
            {
                for (int j = 0; j < i; j++)
                {
                    if (seeds[i].DistanceSquaredTo(seeds[j]) < 1e-5f)
                    {
                        seeds[i] += new Vector3(0.013f * ((i % 3) + 1), 0.017f * (((i / 3) % 3) + 1), 0.011f);
                    }
                }
            }

            return seeds;
        }

        private static void ComputeAspectGridDimensions(int n, Vector3 size, out int nx, out int ny, out int nz)
        {
            float sx = MathF.Max(size.X, 0.05f);
            float sy = MathF.Max(size.Y, 0.05f);
            float sz = MathF.Max(size.Z, 0.05f);
            float vol = sx * sy * sz;
            float unit = MathF.Pow(vol / Math.Max(1, n), 1f / 3f);

            nx = Math.Clamp((int)MathF.Round(sx / unit), 1, n);
            nz = Math.Clamp((int)MathF.Round(sz / unit), 1, Math.Max(1, n / nx));
            ny = Math.Max(1, (int)MathF.Ceiling((float)n / (nx * nz)));

            while (nx * ny * nz < n)
            {
                if (sy / ny >= sx / nx && sy / ny >= sz / nz) ny++;
                else if (sx / nx >= sz / nz) nx++;
                else nz++;
            }
        }

        private static Vector3 ApplyJitter(Vector3 pt, Vector3 min, Vector3 max, Vector3 cellSize, float jitter, Random rng)
        {
            if (jitter <= 1e-4f) return pt;
            float j = Mathf.Clamp(jitter, 0f, 1f) * 0.44f;
            Vector3 delta = new(
                ((float)rng.NextDouble() * 2f - 1f) * cellSize.X * j,
                ((float)rng.NextDouble() * 2f - 1f) * cellSize.Y * j,
                ((float)rng.NextDouble() * 2f - 1f) * cellSize.Z * j);
            Vector3 margin = (max - min) * 0.04f;
            Vector3 lo = min + margin;
            Vector3 hi = max - margin;
            Vector3 res = pt + delta;
            return new Vector3(
                Mathf.Clamp(res.X, MathF.Min(lo.X, hi.X), MathF.Max(lo.X, hi.X)),
                Mathf.Clamp(res.Y, MathF.Min(lo.Y, hi.Y), MathF.Max(lo.Y, hi.Y)),
                Mathf.Clamp(res.Z, MathF.Min(lo.Z, hi.Z), MathF.Max(lo.Z, hi.Z)));
        }

        /// <summary>
        /// Computes connected triangle islands on a submesh using welded 3D positions (<c>1e-4m</c>)
        /// so parts like doors, handles, signs, and cables inside a single mesh can be locked intact.
        /// Returns an array of <c>islandId</c> per vertex (<c>length == sm.Vertices.Length</c>).
        /// </summary>
        public static int[] ComputeVertexIslandIds(InputSubmesh sm, out int islandCount)
        {
            islandCount = 0;
            if (sm?.Vertices == null || sm.Vertices.Length == 0)
                return Array.Empty<int>();

            int vc = sm.Vertices.Length;
            int[] parent = new int[vc];
            for (int i = 0; i < vc; i++) parent[i] = i;

            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }
                return x;
            }

            void Union(int a, int b)
            {
                int ra = Find(a), rb = Find(b);
                if (ra != rb) parent[rb] = ra;
            }

            // 1. Weld coincident 3D vertices (across UV seams)
            var posBuckets = new Dictionary<(int, int, int), int>(vc);
            const float invSnap = 10000f; // 0.1 mm
            for (int i = 0; i < vc; i++)
            {
                Vector3 p = sm.Vertices[i];
                var key = ((int)MathF.Round(p.X * invSnap), (int)MathF.Round(p.Y * invSnap), (int)MathF.Round(p.Z * invSnap));
                if (posBuckets.TryGetValue(key, out int first))
                    Union(first, i);
                else
                    posBuckets[key] = i;
            }

            // 2. Connect triangle edges
            if (sm.Indices != null)
            {
                for (int t = 0; t + 2 < sm.Indices.Length; t += 3)
                {
                    int i0 = sm.Indices[t], i1 = sm.Indices[t + 1], i2 = sm.Indices[t + 2];
                    if (i0 < 0 || i1 < 0 || i2 < 0 || i0 >= vc || i1 >= vc || i2 >= vc) continue;
                    Union(i0, i1);
                    Union(i1, i2);
                }
            }

            // 3. Assign compact island IDs 0..K-1
            int[] islandIds = new int[vc];
            var rootToId = new Dictionary<int, int>();
            for (int i = 0; i < vc; i++)
            {
                int r = Find(i);
                if (!rootToId.TryGetValue(r, out int id))
                {
                    id = rootToId.Count;
                    rootToId[r] = id;
                }
                islandIds[i] = id;
            }

            islandCount = rootToId.Count;
            return islandIds;
        }

        public static string FormatIslandOverrideKey(string submeshKey, int islandId)
            => $"{(string.IsNullOrWhiteSpace(submeshKey) ? "mesh0" : submeshKey)}#{islandId}";

        /// <summary>
        /// Slices <paramref name="sourceSubmeshes"/> into <paramref name="pieceCount"/> breakable pieces
        /// using Sutherland-Hodgman half-space clipping, island-lock overrides, cut-face capping,
        /// and optional per-piece custom mesh replacements.
        /// </summary>
        public static List<ShatteredPieceResult> BuildShatteredPieces(
            IReadOnlyList<InputSubmesh> sourceSubmeshes,
            int pieceCount,
            BreakableShatterConfig config,
            IReadOnlyDictionary<int, List<InputSubmesh>> customPieceOverrides = null)
        {
            int n = Math.Max(1, pieceCount);
            config ??= new BreakableShatterConfig();
            Aabb bounds = ComputeCombinedBounds(sourceSubmeshes);
            List<Vector3> seeds = ResolveSeeds(bounds, n, config);

            var results = new List<ShatteredPieceResult>(n);
            for (int i = 0; i < n; i++)
            {
                results.Add(new ShatteredPieceResult
                {
                    PieceIndex = i,
                    SeedPosition = seeds[i],
                    Centroid = seeds[i],
                    IsHidden = config.HiddenPieceIndices != null && config.HiddenPieceIndices.Contains(i)
                });
            }

            if (sourceSubmeshes == null || sourceSubmeshes.Count == 0)
                return results;

            // Pre-extract unlocked triangles and route island-locked triangles directly to their target piece
            var unlockedTriangles = new List<ShatterTriangle>(4096);
            for (int sIdx = 0; sIdx < sourceSubmeshes.Count; sIdx++)
            {
                var sm = sourceSubmeshes[sIdx];
                if (sm?.Vertices == null || sm.Indices == null || sm.Indices.Length < 3) continue;

                string smKey = string.IsNullOrWhiteSpace(sm.SubmeshKey) ? $"mesh{sIdx}" : sm.SubmeshKey;
                string matName = string.IsNullOrWhiteSpace(sm.MaterialName) ? "custom_mat" : sm.MaterialName;
                bool hasNormals = sm.Normals != null && sm.Normals.Length == sm.Vertices.Length;
                bool hasUvs = sm.UVs != null && sm.UVs.Length == sm.Vertices.Length;

                int[] islandIds = (config.IslandPieceOverrides != null && config.IslandPieceOverrides.Count > 0)
                    ? ComputeVertexIslandIds(sm, out _)
                    : null;

                for (int t = 0; t + 2 < sm.Indices.Length; t += 3)
                {
                    int i0 = sm.Indices[t], i1 = sm.Indices[t + 1], i2 = sm.Indices[t + 2];
                    if (i0 < 0 || i1 < 0 || i2 < 0 || i0 >= sm.Vertices.Length || i1 >= sm.Vertices.Length || i2 >= sm.Vertices.Length)
                        continue;

                    Vector3 p0 = sm.Vertices[i0], p1 = sm.Vertices[i1], p2 = sm.Vertices[i2];
                    Vector3 faceNorm = (p1 - p0).Cross(p2 - p0);
                    float fnLenSq = faceNorm.LengthSquared();
                    if (fnLenSq < 1e-12f) continue; // skip zero-area degenerate triangles
                    faceNorm /= MathF.Sqrt(fnLenSq);

                    Vector3 n0 = hasNormals && sm.Normals[i0].LengthSquared() > 1e-8f ? sm.Normals[i0] : faceNorm;
                    Vector3 n1 = hasNormals && sm.Normals[i1].LengthSquared() > 1e-8f ? sm.Normals[i1] : faceNorm;
                    Vector3 n2 = hasNormals && sm.Normals[i2].LengthSquared() > 1e-8f ? sm.Normals[i2] : faceNorm;
                    Vector2 uv0 = hasUvs ? sm.UVs[i0] : Vector2.Zero;
                    Vector2 uv1 = hasUvs ? sm.UVs[i1] : Vector2.Zero;
                    Vector2 uv2 = hasUvs ? sm.UVs[i2] : Vector2.Zero;

                    var tri = new ShatterTriangle(matName, sm.PreviewMaterial, p0, n0, uv0, p1, n1, uv1, p2, n2, uv2);

                    if (islandIds != null)
                    {
                        string ovKey = FormatIslandOverrideKey(smKey, islandIds[i0]);
                        if (config.IslandPieceOverrides.TryGetValue(ovKey, out int targetPiece) &&
                            targetPiece >= 0 && targetPiece < n)
                        {
                            if (!results[targetPiece].IsHidden)
                            {
                                results[targetPiece].Triangles.Add(tri);
                                results[targetPiece].HasLockedIslands = true;
                            }
                            continue;
                        }
                    }

                    unlockedTriangles.Add(tri);
                }
            }

            // Apply custom external .glb/.fbx piece overrides first (those piece indices don't receive Voronoi triangles
            // unless no custom mesh was loaded for them)
            var overriddenPieceIndices = new HashSet<int>();
            if (customPieceOverrides != null)
            {
                foreach (var kv in customPieceOverrides)
                {
                    int pIdx = kv.Key;
                    if (pIdx < 0 || pIdx >= n || kv.Value == null || kv.Value.Count == 0) continue;
                    var pieceRes = results[pIdx];
                    pieceRes.Triangles.Clear();
                    pieceRes.IsCustomMeshOverride = true;
                    overriddenPieceIndices.Add(pIdx);
                    if (pieceRes.IsHidden) continue;

                    foreach (var csm in kv.Value)
                    {
                        if (csm?.Vertices == null || csm.Indices == null) continue;
                        string mn = string.IsNullOrWhiteSpace(csm.MaterialName) ? "custom_mat" : csm.MaterialName;
                        bool hn = csm.Normals != null && csm.Normals.Length == csm.Vertices.Length;
                        bool hu = csm.UVs != null && csm.UVs.Length == csm.Vertices.Length;
                        for (int t = 0; t + 2 < csm.Indices.Length; t += 3)
                        {
                            int i0 = csm.Indices[t], i1 = csm.Indices[t + 1], i2 = csm.Indices[t + 2];
                            if (i0 < 0 || i1 < 0 || i2 < 0 || i0 >= csm.Vertices.Length || i1 >= csm.Vertices.Length || i2 >= csm.Vertices.Length)
                                continue;
                            Vector3 p0 = csm.Vertices[i0], p1 = csm.Vertices[i1], p2 = csm.Vertices[i2];
                            Vector3 fn = (p1 - p0).Cross(p2 - p0).Normalized();
                            pieceRes.Triangles.Add(new ShatterTriangle(
                                mn, csm.PreviewMaterial,
                                p0, hn ? csm.Normals[i0] : fn, hu ? csm.UVs[i0] : Vector2.Zero,
                                p1, hn ? csm.Normals[i1] : fn, hu ? csm.UVs[i1] : Vector2.Zero,
                                p2, hn ? csm.Normals[i2] : fn, hu ? csm.UVs[i2] : Vector2.Zero));
                        }
                    }
                }
            }

            // Partition unlocked triangles across active Voronoi cells
            if (unlockedTriangles.Count > 0)
            {
                if (!config.CleanPlaneClip || n == 1)
                {
                    foreach (var tri in unlockedTriangles)
                    {
                        Vector3 center = (tri.V0 + tri.V1 + tri.V2) * (1f / 3f);
                        int best = 0;
                        float bestDist = float.MaxValue;
                        for (int i = 0; i < n; i++)
                        {
                            if (overriddenPieceIndices.Contains(i)) continue;
                            float d = center.DistanceSquaredTo(seeds[i]);
                            if (d < bestDist) { bestDist = d; best = i; }
                        }
                        if (!results[best].IsHidden && !overriddenPieceIndices.Contains(best))
                            results[best].Triangles.Add(tri);
                    }
                }
                else
                {
                    ClipTrianglesIntoVoronoiCells(unlockedTriangles, seeds, results, overriddenPieceIndices, config.CapCutFaces);
                }
            }

            // Recompute piece centroids from actual output triangles
            for (int i = 0; i < n; i++)
            {
                var pr = results[i];
                if (pr.Triangles.Count == 0)
                {
                    pr.Centroid = pr.SeedPosition;
                    continue;
                }
                Vector3 sum = Vector3.Zero;
                float areaSum = 0f;
                foreach (var tri in pr.Triangles)
                {
                    float area = 0.5f * (tri.V1 - tri.V0).Cross(tri.V2 - tri.V0).Length();
                    Vector3 c = (tri.V0 + tri.V1 + tri.V2) * (1f / 3f);
                    sum += c * MathF.Max(area, 1e-7f);
                    areaSum += MathF.Max(area, 1e-7f);
                }
                pr.Centroid = areaSum > 1e-9f ? sum / areaSum : pr.SeedPosition;
            }

            return results;
        }

        private static void ClipTrianglesIntoVoronoiCells(
            List<ShatterTriangle> unlockedTriangles,
            List<Vector3> seeds,
            List<ShatteredPieceResult> results,
            HashSet<int> overriddenPieceIndices,
            bool capCutFaces)
        {
            int n = seeds.Count;
            var polyA = new List<ClipVertex>(16);
            var polyB = new List<ClipVertex>(16);

            // Precompute sorted bisector planes per cell i
            var cellPlanes = new List<(int OtherIdx, Vector3 Mid, Vector3 Normal, float DistSq)>[n];
            for (int i = 0; i < n; i++)
            {
                var planes = new List<(int OtherIdx, Vector3 Mid, Vector3 Normal, float DistSq)>(n - 1);
                Vector3 si = seeds[i];
                for (int j = 0; j < n; j++)
                {
                    if (j == i || overriddenPieceIndices.Contains(j)) continue;
                    Vector3 diff = seeds[j] - si;
                    float dSq = diff.LengthSquared();
                    if (dSq < 1e-10f) continue;
                    planes.Add((j, (si + seeds[j]) * 0.5f, diff / MathF.Sqrt(dSq), dSq));
                }
                planes.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
                cellPlanes[i] = planes;
            }

            for (int i = 0; i < n; i++)
            {
                var pieceRes = results[i];
                if (pieceRes.IsHidden || overriddenPieceIndices.Contains(i))
                    continue;

                var planes = cellPlanes[i];
                // Per-plane cut boundary segments (P0, P1, SurfaceNormal) for optional planar capping
                Dictionary<int, List<(Vector3 A, Vector3 B, Vector3 SurfNorm)>> cutSegmentsByPlane =
                    capCutFaces ? new Dictionary<int, List<(Vector3 A, Vector3 B, Vector3 SurfNorm)>>() : null;

                string primaryMatName = null;
                Material primaryPreviewMat = null;

                for (int tIdx = 0; tIdx < unlockedTriangles.Count; tIdx++)
                {
                    var tri = unlockedTriangles[tIdx];

                    // Fast pre-reject across sorted bisector planes before copying into polyA
                    bool rejected = false;
                    bool needsAnyClip = false;
                    for (int p = 0; p < planes.Count; p++)
                    {
                        var pl = planes[p];
                        float d0 = (tri.V0 - pl.Mid).Dot(pl.Normal);
                        float d1 = (tri.V1 - pl.Mid).Dot(pl.Normal);
                        float d2 = (tri.V2 - pl.Mid).Dot(pl.Normal);
                        if (d0 > 1e-6f && d1 > 1e-6f && d2 > 1e-6f)
                        {
                            rejected = true;
                            break;
                        }
                        if (d0 > 1e-6f || d1 > 1e-6f || d2 > 1e-6f)
                        {
                            needsAnyClip = true;
                        }
                    }

                    if (rejected) continue;

                    primaryMatName ??= tri.MaterialName;
                    primaryPreviewMat ??= tri.PreviewMaterial;

                    if (!needsAnyClip)
                    {
                        pieceRes.Triangles.Add(tri);
                        continue;
                    }

                    polyA.Clear();
                    polyA.Add(new ClipVertex(tri.V0, tri.N0, tri.Uv0));
                    polyA.Add(new ClipVertex(tri.V1, tri.N1, tri.Uv1));
                    polyA.Add(new ClipVertex(tri.V2, tri.N2, tri.Uv2));

                    Vector3 triSurfNorm = (tri.N0 + tri.N1 + tri.N2).Normalized();

                    for (int p = 0; p < planes.Count && polyA.Count >= 3; p++)
                    {
                        var pl = planes[p];
                        float minD = float.MaxValue, maxD = float.MinValue;
                        for (int k = 0; k < polyA.Count; k++)
                        {
                            float dk = (polyA[k].Pos - pl.Mid).Dot(pl.Normal);
                            if (dk < minD) minD = dk;
                            if (dk > maxD) maxD = dk;
                        }

                        if (minD > 1e-6f)
                        {
                            polyA.Clear();
                            break;
                        }
                        if (maxD <= 1e-6f)
                        {
                            continue; // wholly inside half-space
                        }

                        // Straddles plane p: clip polygon against (pos - pl.Mid).Dot(pl.Normal) <= 0
                        polyB.Clear();
                        Vector3 enterPt = Vector3.Zero, exitPt = Vector3.Zero;
                        bool hasEnter = false, hasExit = false;

                        ClipVertex prev = polyA[polyA.Count - 1];
                        float prevD = (prev.Pos - pl.Mid).Dot(pl.Normal);
                        bool prevIn = prevD <= 0f;

                        for (int k = 0; k < polyA.Count; k++)
                        {
                            ClipVertex curr = polyA[k];
                            float currD = (curr.Pos - pl.Mid).Dot(pl.Normal);
                            bool currIn = currD <= 0f;

                            if (currIn)
                            {
                                if (!prevIn)
                                {
                                    float denom = currD - prevD;
                                    float t = MathF.Abs(denom) > 1e-10f ? Mathf.Clamp(-prevD / denom, 0f, 1f) : 0.5f;
                                    ClipVertex inter = ClipVertex.Lerp(in prev, in curr, t);
                                    polyB.Add(inter);
                                    enterPt = inter.Pos;
                                    hasEnter = true;
                                }
                                polyB.Add(curr);
                            }
                            else if (prevIn)
                            {
                                float denom = currD - prevD;
                                float t = MathF.Abs(denom) > 1e-10f ? Mathf.Clamp(-prevD / denom, 0f, 1f) : 0.5f;
                                ClipVertex inter = ClipVertex.Lerp(in prev, in curr, t);
                                polyB.Add(inter);
                                exitPt = inter.Pos;
                                hasExit = true;
                            }

                            prev = curr;
                            prevD = currD;
                            prevIn = currIn;
                        }

                        if (capCutFaces && hasEnter && hasExit && enterPt.DistanceSquaredTo(exitPt) > 1e-9f)
                        {
                            if (!cutSegmentsByPlane.TryGetValue(p, out var segList))
                            {
                                segList = new List<(Vector3 A, Vector3 B, Vector3 SurfNorm)>();
                                cutSegmentsByPlane[p] = segList;
                            }
                            segList.Add((exitPt, enterPt, triSurfNorm));
                        }

                        (polyA, polyB) = (polyB, polyA);
                    }

                    if (polyA.Count >= 3)
                    {
                        ClipVertex v0 = polyA[0];
                        for (int k = 1; k + 1 < polyA.Count; k++)
                        {
                            ClipVertex v1 = polyA[k];
                            ClipVertex v2 = polyA[k + 1];
                            if ((v1.Pos - v0.Pos).Cross(v2.Pos - v0.Pos).LengthSquared() < 1e-12f)
                                continue;
                            pieceRes.Triangles.Add(new ShatterTriangle(
                                tri.MaterialName, tri.PreviewMaterial,
                                v0.Pos, v0.Normal, v0.Uv,
                                v1.Pos, v1.Normal, v1.Uv,
                                v2.Pos, v2.Normal, v2.Uv));
                        }
                    }
                }

                // Option A: Cap planar cut cross-sections using the piece's primary material + compact planar UVs
                if (capCutFaces && cutSegmentsByPlane != null && cutSegmentsByPlane.Count > 0 && primaryMatName != null)
                {
                    BuildPlanarCutCaps(planes, cutSegmentsByPlane, primaryMatName, primaryPreviewMat, pieceRes.Triangles);
                }
            }
        }

        private static void BuildPlanarCutCaps(
            List<(int OtherIdx, Vector3 Mid, Vector3 Normal, float DistSq)> planes,
            Dictionary<int, List<(Vector3 A, Vector3 B, Vector3 SurfNorm)>> cutSegmentsByPlane,
            string matName,
            Material previewMat,
            List<ShatterTriangle> outTriangles)
        {
            foreach (var kv in cutSegmentsByPlane)
            {
                int planeIdx = kv.Key;
                var rawSegs = kv.Value;
                if (rawSegs == null || rawSegs.Count == 0) continue;

                Vector3 planeMid = planes[planeIdx].Mid;
                Vector3 planeNorm = planes[planeIdx].Normal; // outward normal for cell i

                // Clip each recorded cut segment against all OTHER bisector planes of cell i so segments
                // recorded before subsequent plane clips don't protrude outside cell i's convex boundary!
                var clippedSegs = new List<(Vector3 A, Vector3 B, Vector3 SurfNorm)>(rawSegs.Count);
                for (int s = 0; s < rawSegs.Count; s++)
                {
                    Vector3 a = rawSegs[s].A;
                    Vector3 b = rawSegs[s].B;
                    bool alive = true;

                    for (int p = 0; p < planes.Count; p++)
                    {
                        if (p == planeIdx) continue;
                        var pl = planes[p];
                        float da = (a - pl.Mid).Dot(pl.Normal);
                        float db = (b - pl.Mid).Dot(pl.Normal);
                        if (da > 1e-5f && db > 1e-5f) { alive = false; break; }
                        if (da > 1e-5f)
                        {
                            float t = da / (da - db);
                            a = a.Lerp(b, Mathf.Clamp(t, 0f, 1f));
                        }
                        else if (db > 1e-5f)
                        {
                            float t = da / (da - db);
                            b = a.Lerp(b, Mathf.Clamp(t, 0f, 1f));
                        }
                    }

                    if (alive && a.DistanceSquaredTo(b) > 1e-8f)
                        clippedSegs.Add((a, b, rawSegs[s].SurfNorm));
                }

                if (clippedSegs.Count == 0) continue;

                // Build orthonormal 2D basis on the cut plane
                Vector3 refUp = MathF.Abs(planeNorm.Y) < 0.9f ? Vector3.Up : Vector3.Right;
                Vector3 tangentU = refUp.Cross(planeNorm).Normalized();
                Vector3 tangentV = planeNorm.Cross(tangentU).Normalized();

                Vector2 ToUv(Vector3 pt)
                {
                    Vector3 rel = pt - planeMid;
                    // Compact subtle UV region [0.04..0.22] so interior caps sample clean non-stretched surface tone
                    float u = 0.04f + Mathf.PosMod(rel.Dot(tangentU) * 0.25f, 0.18f);
                    float v = 0.04f + Mathf.PosMod(rel.Dot(tangentV) * 0.25f, 0.18f);
                    return new Vector2(u, v);
                }

                // Chain segments into loops where possible; if the cross-section has >= 3 segments, form a planar cap
                var loops = ChainSegmentsIntoLoops(clippedSegs, closeThreshold: 0.045f);
                foreach (var loop in loops)
                {
                    if (loop.Count >= 3)
                    {
                        // Project to 2D and orient counter-clockwise wrt planeNorm so front face points along planeNorm
                        var poly2D = new List<Vector2>(loop.Count);
                        for (int k = 0; k < loop.Count; k++)
                        {
                            Vector3 rel = loop[k] - planeMid;
                            poly2D.Add(new Vector2(rel.Dot(tangentU), rel.Dot(tangentV)));
                        }

                        float signedArea = ComputeSignedArea2D(poly2D);
                        if (MathF.Abs(signedArea) < 1e-7f) continue;
                        if (signedArea < 0f)
                        {
                            loop.Reverse();
                            poly2D.Reverse();
                        }

                        var triIndices = TriangulateEarClip2D(poly2D);
                        for (int t = 0; t + 2 < triIndices.Count; t += 3)
                        {
                            Vector3 p0 = loop[triIndices[t]];
                            Vector3 p1 = loop[triIndices[t + 1]];
                            Vector3 p2 = loop[triIndices[t + 2]];
                            // Ensure winding matches planeNorm
                            if ((p1 - p0).Cross(p2 - p0).Dot(planeNorm) < 0f)
                                (p1, p2) = (p2, p1);

                            outTriangles.Add(new ShatterTriangle(
                                matName, previewMat,
                                p0, planeNorm, ToUv(p0),
                                p1, planeNorm, ToUv(p1),
                                p2, planeNorm, ToUv(p2),
                                isCapFace: true));
                        }
                    }
                }
            }
        }

        private static List<List<Vector3>> ChainSegmentsIntoLoops(
            List<(Vector3 A, Vector3 B, Vector3 SurfNorm)> segs,
            float closeThreshold)
        {
            var loops = new List<List<Vector3>>();
            int count = segs.Count;
            var used = new bool[count];
            const float weldSq = 1.5e-5f; // ~3.8 mm
            float closeSq = closeThreshold * closeThreshold;

            for (int start = 0; start < count; start++)
            {
                if (used[start]) continue;
                used[start] = true;

                var chain = new List<Vector3> { segs[start].A, segs[start].B };
                bool extended = true;
                while (extended)
                {
                    extended = false;
                    Vector3 tail = chain[chain.Count - 1];
                    int bestIdx = -1;
                    bool flipBest = false;
                    float bestD = weldSq;

                    for (int j = 0; j < count; j++)
                    {
                        if (used[j]) continue;
                        float dA = tail.DistanceSquaredTo(segs[j].A);
                        if (dA <= bestD) { bestD = dA; bestIdx = j; flipBest = false; }
                        float dB = tail.DistanceSquaredTo(segs[j].B);
                        if (dB <= bestD) { bestD = dB; bestIdx = j; flipBest = true; }
                    }

                    if (bestIdx >= 0)
                    {
                        used[bestIdx] = true;
                        Vector3 nextPt = flipBest ? segs[bestIdx].A : segs[bestIdx].B;
                        if (nextPt.DistanceSquaredTo(chain[0]) <= weldSq)
                        {
                            break; // closed cleanly!
                        }
                        chain.Add(nextPt);
                        extended = true;
                    }
                }

                // Remove duplicate closing vertex if within closeThreshold
                if (chain.Count >= 3 && chain[chain.Count - 1].DistanceSquaredTo(chain[0]) <= closeSq)
                {
                    if (chain[chain.Count - 1].DistanceSquaredTo(chain[0]) <= weldSq)
                        chain.RemoveAt(chain.Count - 1);
                    if (chain.Count >= 3)
                        loops.Add(chain);
                }
                else if (chain.Count >= 4)
                {
                    // Nearly closed cross-section on non-watertight Sketchfab mesh: bridge open chord when reasonable
                    loops.Add(chain);
                }
            }

            return loops;
        }

        private static float ComputeSignedArea2D(List<Vector2> poly)
        {
            float area = 0f;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                area += (poly[j].X * poly[i].Y) - (poly[i].X * poly[j].Y);
            return 0.5f * area;
        }

        private static List<int> TriangulateEarClip2D(List<Vector2> poly)
        {
            var indices = new List<int>((poly.Count - 2) * 3);
            int n = poly.Count;
            if (n < 3) return indices;
            if (n == 3)
            {
                indices.Add(0); indices.Add(1); indices.Add(2);
                return indices;
            }

            var V = new List<int>(n);
            for (int i = 0; i < n; i++) V.Add(i);

            int guard = n * n * 2 + 16;
            int idx = 0;
            while (V.Count > 3 && guard-- > 0)
            {
                int prev = V[(idx + V.Count - 1) % V.Count];
                int curr = V[idx % V.Count];
                int next = V[(idx + 1) % V.Count];

                Vector2 a = poly[prev], b = poly[curr], c = poly[next];
                float cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                if (cross > 1e-7f)
                {
                    bool earValid = true;
                    for (int k = 0; k < V.Count; k++)
                    {
                        int vi = V[k];
                        if (vi == prev || vi == curr || vi == next) continue;
                        if (PointInTriangle2D(poly[vi], a, b, c))
                        {
                            earValid = false;
                            break;
                        }
                    }

                    if (earValid)
                    {
                        indices.Add(prev);
                        indices.Add(curr);
                        indices.Add(next);
                        V.RemoveAt(idx % V.Count);
                        idx = 0;
                        continue;
                    }
                }
                idx++;
            }

            if (V.Count == 3)
            {
                indices.Add(V[0]);
                indices.Add(V[1]);
                indices.Add(V[2]);
            }

            return indices;
        }

        private static bool PointInTriangle2D(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = (p.X - b.X) * (a.Y - b.Y) - (a.X - b.X) * (p.Y - b.Y);
            float d2 = (p.X - c.X) * (b.Y - c.Y) - (b.X - c.X) * (p.Y - c.Y);
            float d3 = (p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y);
            bool hasNeg = (d1 < -1e-6f) || (d2 < -1e-6f) || (d3 < -1e-6f);
            bool hasPos = (d1 > 1e-6f) || (d2 > 1e-6f) || (d3 > 1e-6f);
            return !(hasNeg && hasPos);
        }

        /// <summary>
        /// Builds a Godot <see cref="ArrayMesh"/> for a fractured piece (grouped by material surface)
        /// for real-time 3D viewport preview in the Meshes tab.
        /// </summary>
        public static ArrayMesh BuildPreviewArrayMesh(
            ShatteredPieceResult piece,
            Material overrideTintMaterial = null)
        {
            if (piece == null || piece.Triangles.Count == 0)
                return null;

            var mesh = new ArrayMesh();
            var byMat = piece.Triangles.GroupBy(t => t.MaterialName ?? "default", StringComparer.OrdinalIgnoreCase);

            foreach (var grp in byMat)
            {
                var tris = grp.ToList();
                int vc = tris.Count * 3;
                var verts = new Vector3[vc];
                var norms = new Vector3[vc];
                var uvs = new Vector2[vc];
                Material surfMat = overrideTintMaterial ?? tris[0].PreviewMaterial;

                for (int i = 0; i < tris.Count; i++)
                {
                    var t = tris[i];
                    int b = i * 3;
                    verts[b] = t.V0; norms[b] = t.N0; uvs[b] = t.Uv0;
                    verts[b + 1] = t.V1; norms[b + 1] = t.N1; uvs[b + 1] = t.Uv1;
                    verts[b + 2] = t.V2; norms[b + 2] = t.N2; uvs[b + 2] = t.Uv2;
                }

                var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = verts;
                arrays[(int)Mesh.ArrayType.Normal] = norms;
                arrays[(int)Mesh.ArrayType.TexUV] = uvs;

                int sIdx = mesh.GetSurfaceCount();
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                mesh.SurfaceSetName(sIdx, grp.Key);
                if (surfMat != null)
                    mesh.SurfaceSetMaterial(sIdx, surfMat);
            }

            return mesh;
        }

        /// <summary>
        /// Loads an external <c>.glb</c>/<c>.gltf</c>/<c>.fbx</c> file and extracts all mesh surfaces
        /// in Godot meter-space for per-piece custom mesh overrides (shared by 3D preview and export).
        /// </summary>
        public static List<InputSubmesh> LoadExternalPieceSubmeshes(
            string modelPath,
            Transform3D? rootTransform = null)
        {
            var list = new List<InputSubmesh>();
            if (string.IsNullOrWhiteSpace(modelPath) || !System.IO.File.Exists(modelPath))
                return list;

            Node3D scene = null;
            try
            {
                scene = CustomModelAutoRigger.LoadAndSanitize3DModelScene(modelPath);
                if (scene == null) return list;

                Transform3D baseXf = rootTransform ?? Transform3D.Identity;
                ExtractSubmeshesRecursive(scene, baseXf, list);
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[BreakableShatterEngine] Failed loading custom piece '{modelPath}': {ex.Message}");
            }
            finally
            {
                scene?.Free();
            }

            return list;
        }

        public static void ExtractSubmeshesRecursive(Node node, Transform3D parentXf, List<InputSubmesh> outList)
        {
            if (node == null) return;
            Transform3D curXf = parentXf;
            if (node is Node3D n3d)
            {
                if (!n3d.Visible) return;
                curXf = parentXf * n3d.Transform;
            }

            if (node is MeshInstance3D mi && mi.Mesh != null)
            {
                Basis normBasis = curXf.Basis.Inverse().Transposed();
                int surfCount = mi.Mesh.GetSurfaceCount();
                for (int s = 0; s < surfCount; s++)
                {
                    if (mi.Mesh is ArrayMesh amPrim && amPrim.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles)
                        continue;

                    var arrays = mi.Mesh.SurfaceGetArrays(s);
                    if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.Vertex)
                        continue;

                    Vector3[] rawVerts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    if (rawVerts == null || rawVerts.Length < 3) continue;

                    Vector3[] rawNorms = arrays[(int)Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil
                        ? arrays[(int)Mesh.ArrayType.Normal].AsVector3Array()
                        : null;
                    Vector2[] rawUvs = arrays[(int)Mesh.ArrayType.TexUV].VariantType != Variant.Type.Nil
                        ? arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array()
                        : null;
                    int[] rawIndices = arrays[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil
                        ? arrays[(int)Mesh.ArrayType.Index].AsInt32Array()
                        : null;

                    var verts = new Vector3[rawVerts.Length];
                    var norms = rawNorms != null && rawNorms.Length == rawVerts.Length ? new Vector3[rawVerts.Length] : null;
                    for (int i = 0; i < rawVerts.Length; i++)
                    {
                        verts[i] = curXf * rawVerts[i];
                        if (norms != null)
                        {
                            Vector3 tn = normBasis * rawNorms[i];
                            norms[i] = tn.LengthSquared() > 1e-10f ? tn.Normalized() : Vector3.Up;
                        }
                    }

                    if (rawIndices == null || rawIndices.Length == 0)
                    {
                        rawIndices = new int[verts.Length];
                        for (int i = 0; i < verts.Length; i++) rawIndices[i] = i;
                    }

                    Material mat = mi.GetSurfaceOverrideMaterial(s) ?? mi.Mesh.SurfaceGetMaterial(s);
                    string matName = !string.IsNullOrWhiteSpace(mat?.ResourceName)
                        ? mat.ResourceName
                        : (mi.Mesh is ArrayMesh am && !string.IsNullOrWhiteSpace(am.SurfaceGetName(s))
                            ? am.SurfaceGetName(s)
                            : $"{mi.Name}_mat{s}");

                    outList.Add(new InputSubmesh
                    {
                        SubmeshKey = surfCount > 1 ? $"{mi.Name}_s{s}" : mi.Name.ToString(),
                        MaterialName = matName,
                        PreviewMaterial = mat,
                        Vertices = verts,
                        Normals = norms ?? Array.Empty<Vector3>(),
                        UVs = rawUvs != null && rawUvs.Length == verts.Length ? rawUvs : Array.Empty<Vector2>(),
                        Indices = rawIndices
                    });
                }
            }

            int childCount = node.GetChildCount();
            for (int c = 0; c < childCount; c++)
            {
                ExtractSubmeshesRecursive(node.GetChild(c), curXf, outList);
            }
        }

        /// <summary>
        /// Canonical natural-numeric comparator for breakable piece model paths (e.g.
        /// <c>piece.vmdl</c>, <c>piece1.vmdl</c>, <c>piece2.vmdl</c>, ..., <c>piece10.vmdl</c>)
        /// shared by <c>VpkLoaderTest</c>, the Importer's Breakable Pieces Editor UI, and
        /// <c>CustomModelExporter</c> so piece indices <c>0..N-1</c> match 1:1 everywhere.
        /// </summary>
        public static int ComparePieceModelPaths(string pathA, string pathB)
        {
            string stemA = System.IO.Path.GetFileNameWithoutExtension(StripCompiledSuffix(pathA ?? ""));
            string stemB = System.IO.Path.GetFileNameWithoutExtension(StripCompiledSuffix(pathB ?? ""));

            SplitTrailingDigits(stemA, out string prefixA, out int numA, out bool hasNumA);
            SplitTrailingDigits(stemB, out string prefixB, out int numB, out bool hasNumB);

            int cmpPrefix = string.Compare(prefixA, prefixB, StringComparison.OrdinalIgnoreCase);
            if (cmpPrefix != 0) return cmpPrefix;

            if (hasNumA != hasNumB)
                return hasNumA ? 1 : -1; // e.g. "piece" before "piece1"
            if (hasNumA && numA != numB)
                return numA.CompareTo(numB);

            return string.Compare(pathA, pathB, StringComparison.OrdinalIgnoreCase);
        }

        private static string StripCompiledSuffix(string path)
        {
            string norm = path.Replace('\\', '/');
            return norm.EndsWith("_c", StringComparison.OrdinalIgnoreCase) ? norm[..^2] : norm;
        }

        private static void SplitTrailingDigits(string s, out string prefix, out int number, out bool hasNumber)
        {
            if (string.IsNullOrEmpty(s))
            {
                prefix = "";
                number = 0;
                hasNumber = false;
                return;
            }
            int i = s.Length;
            while (i > 0 && char.IsDigit(s[i - 1])) i--;
            if (i < s.Length && int.TryParse(s.AsSpan(i), out int parsed))
            {
                prefix = s[..i];
                number = parsed;
                hasNumber = true;
            }
            else
            {
                prefix = s;
                number = 0;
                hasNumber = false;
            }
        }
    }
}
