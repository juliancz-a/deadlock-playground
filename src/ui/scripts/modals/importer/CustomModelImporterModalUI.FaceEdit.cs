using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using DeadlockPlayground.Importer;

namespace DeadlockPlayground.UI
{
    public enum FaceEditSelectTool
    {
        Lasso = 0,
        Box = 1,
        Paint = 2,
        Island = 3,
        RimLoop = 4
    }

    public enum FaceEditTransformMode
    {
        None = 0,
        Move = 1,
        Scale = 2,
        Inflate = 3,
        Extrude = 4
    }

    public partial class CustomModelImporterModalUI
    {
        // =========================================================================
        // Blender-Style Face Selection & Proportional Drag inside Floating Sculpt HUD
        // =========================================================================

        private bool _isFaceEditSubMode; // false = Brush Sculpt, true = Edit Faces
        private FaceEditSelectTool _faceEditSelectTool = FaceEditSelectTool.Lasso;
        private FaceEditTransformMode _faceEditTransformMode = FaceEditTransformMode.None;
        private int _faceEditAxisLock; // 0 = Free, 1 = X, 2 = Y, 3 = Z
        private bool _faceEditProportional = true;
        private float _faceEditPropRadius = 0.14f;
        private bool _faceEditSelectThrough = true;

        // Per-surface selected triangle indices keyed by stable SurfaceKey (never transient cache references!)
        private readonly Dictionary<string, HashSet<int>> _faceEditSelectedTris = new(StringComparer.OrdinalIgnoreCase);
        private bool _faceEditDraggingLasso;
        private bool _faceEditDraggingBox;
        private bool _faceEditDraggingPaint;
        private MeshCutSelectOp _faceEditDragOp = MeshCutSelectOp.Replace;

        // Active modal transform state (Move / Scale / Inflate)
        private Vector2 _faceEditTransformStartMouse;
        private Vector3 _faceEditTransformPivotWorld;
        private Vector3 _faceEditTransformStartHitWorld;
        private Vector3 _faceEditTransformPlaneNormal;
        private bool _faceEditTransformNeedsAnchor;
        private bool _faceEditTransformMutated;
        private bool _faceEditMirrorMoveSymmetric;
        private float _faceEditMirrorDragSign = 1f;
        private MeshEditHistorySnapshot _faceEditPreTransformSnapshot;
        private readonly List<MeshExpansionOp> _activeExtrudePreviewOps = new();
        private readonly List<(MeshExpansionOp Op, ImpSculptSurfaceCache Cache, Vector3 DefaultLocalDir, Vector3 DefaultWorldDir)> _activeExtrudeOpMeta = new();
        private Vector3 _extrudeWorldAxis = Vector3.Up;
        private int _extrudeSegments = 2;
        private float _extrudeCurrentDistMeters = 0f;
        private readonly List<(ImpSculptSurfaceCache Cache, int VertIdx, float Weight, Vector3 InitialDelta, Vector3 StartWorldPos, Vector3 StartWorldNorm, float HeroX)> _faceEditAffectedVerts = new();

        private ImpSculptSurfaceCache FindSculptCacheBySurfaceKey(string surfKey)
        {
            if (string.IsNullOrEmpty(surfKey)) return null;
            for (int i = 0; i < _impSculptCaches.Count; i++)
            {
                if (string.Equals(_impSculptCaches[i].SurfaceKey, surfKey, StringComparison.OrdinalIgnoreCase))
                    return _impSculptCaches[i];
            }
            return null;
        }

        private MeshInstance3D _faceEditOverlay3D;
        private MeshInstance3D _faceEditAxisLine3D;

        private bool IsFaceEditActive() => IsImportedSculptActive() && _isFaceEditSubMode;

        private void ClearFaceEditSelection(bool refreshVisual = true)
        {
            CancelFaceEditTransform(restore: false);
            _faceEditSelectedTris.Clear();
            if (refreshVisual)
            {
                RefreshFaceEditOverlay3D();
                SyncImportedSculptViewportHud();
            }
        }

        private int GetFaceEditSelectedTriCount()
        {
            int total = 0;
            foreach (var set in _faceEditSelectedTris.Values) total += set.Count;
            return total;
        }

        private void DestroyFaceEditOverlays3D()
        {
            if (_faceEditOverlay3D != null && GodotObject.IsInstanceValid(_faceEditOverlay3D))
            {
                _faceEditOverlay3D.GetParent()?.RemoveChild(_faceEditOverlay3D);
                _faceEditOverlay3D.QueueFree();
            }
            _faceEditOverlay3D = null;

            if (_faceEditAxisLine3D != null && GodotObject.IsInstanceValid(_faceEditAxisLine3D))
            {
                _faceEditAxisLine3D.GetParent()?.RemoveChild(_faceEditAxisLine3D);
                _faceEditAxisLine3D.QueueFree();
            }
            _faceEditAxisLine3D = null;
        }

        private void RefreshFaceEditOverlay3D()
        {
            if (!IsFaceEditActive() || _previewWorldRoot == null || !GodotObject.IsInstanceValid(_previewWorldRoot))
            {
                if (_faceEditOverlay3D != null && GodotObject.IsInstanceValid(_faceEditOverlay3D))
                    _faceEditOverlay3D.Visible = false;
                return;
            }

            if (_faceEditOverlay3D == null || !GodotObject.IsInstanceValid(_faceEditOverlay3D))
            {
                _faceEditOverlay3D = new MeshInstance3D
                {
                    Name = "FaceEditSelectionOverlay3D",
                    Layers = 1u, // Clear Visual Layer 21
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
                };
                _faceEditOverlay3D.SetMeta("IsMeshCutOverlay", true);
                _previewWorldRoot.AddChild(_faceEditOverlay3D);
            }

            var verts = new List<Vector3>();
            Transform3D worldInv = _previewWorldRoot.GlobalTransform.AffineInverse();
            foreach (var (surfKey, triSet) in _faceEditSelectedTris)
            {
                if (triSet.Count == 0) continue;
                var c = FindSculptCacheBySurfaceKey(surfKey);
                if (c?.Indices == null) continue;
                foreach (int t in triSet)
                {
                    int o = t * 3;
                    if (o + 2 >= c.Indices.Length) continue;
                    int a = c.Indices[o], b = c.Indices[o + 1], d = c.Indices[o + 2];
                    if ((uint)a >= (uint)c.CurrentWorldVerts.Length ||
                        (uint)b >= (uint)c.CurrentWorldVerts.Length ||
                        (uint)d >= (uint)c.CurrentWorldVerts.Length) continue;

                    Vector3 va = worldInv * (c.CurrentWorldVerts[a] + c.CurrentWorldNorms[a] * 0.0012f);
                    Vector3 vb = worldInv * (c.CurrentWorldVerts[b] + c.CurrentWorldNorms[b] * 0.0012f);
                    Vector3 vd = worldInv * (c.CurrentWorldVerts[d] + c.CurrentWorldNorms[d] * 0.0012f);
                    verts.Add(va); verts.Add(vb); verts.Add(vd);
                }
            }

            if (verts.Count < 3)
            {
                _faceEditOverlay3D.Visible = false;
                _faceEditOverlay3D.Mesh = null;
                return;
            }

            var arr = new Godot.Collections.Array();
            arr.Resize((int)Mesh.ArrayType.Max);
            arr[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
            var am = new ArrayMesh();
            am.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr);
            var mat = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                AlbedoColor = _faceEditTransformMode != FaceEditTransformMode.None
                    ? new Color(0.28f, 0.92f, 1.0f, 0.45f)
                    : new Color(1.0f, 0.62f, 0.14f, 0.48f),
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                NoDepthTest = _faceEditSelectThrough,
                RenderPriority = 55
            };
            am.SurfaceSetMaterial(0, mat);
            _faceEditOverlay3D.Mesh = am;
            _faceEditOverlay3D.Visible = true;
        }

        private void UpdateFaceEditAxisGuideVisual()
        {
            if (_faceEditTransformMode == FaceEditTransformMode.None || _faceEditAxisLock == 0 ||
                _previewWorldRoot == null || !GodotObject.IsInstanceValid(_previewWorldRoot))
            {
                if (_faceEditAxisLine3D != null && GodotObject.IsInstanceValid(_faceEditAxisLine3D))
                    _faceEditAxisLine3D.Visible = false;
                return;
            }

            if (_faceEditAxisLine3D == null || !GodotObject.IsInstanceValid(_faceEditAxisLine3D))
            {
                _faceEditAxisLine3D = new MeshInstance3D
                {
                    Name = "FaceEditAxisGuide3D",
                    Mesh = new ImmediateMesh(),
                    Layers = 1u,
                    MaterialOverride = new StandardMaterial3D
                    {
                        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                        VertexColorUseAsAlbedo = true,
                        NoDepthTest = true,
                        RenderPriority = 95
                    }
                };
                _faceEditAxisLine3D.SetMeta("IsMeshCutOverlay", true);
                _previewWorldRoot.AddChild(_faceEditAxisLine3D);
            }

            Vector3 axis = _faceEditAxisLock switch
            {
                1 => Vector3.Right,
                2 => Vector3.Up,
                _ => Vector3.Back
            };
            Color col = _faceEditAxisLock switch
            {
                1 => new Color(1.0f, 0.25f, 0.25f),
                2 => new Color(0.30f, 0.95f, 0.35f),
                _ => new Color(0.30f, 0.62f, 1.0f)
            };
            Transform3D worldInv = _previewWorldRoot.GlobalTransform.AffineInverse();
            Vector3 p0 = worldInv * (_faceEditTransformPivotWorld - axis * 1.5f);
            Vector3 p1 = worldInv * (_faceEditTransformPivotWorld + axis * 1.5f);
            var im = (ImmediateMesh)_faceEditAxisLine3D.Mesh;
            im.ClearSurfaces();
            im.SurfaceBegin(Mesh.PrimitiveType.Lines);
            im.SurfaceSetColor(col); im.SurfaceAddVertex(p0);
            im.SurfaceSetColor(col); im.SurfaceAddVertex(p1);
            im.SurfaceEnd();
            _faceEditAxisLine3D.Visible = true;
        }

        private void BeginFaceEditTransform(FaceEditTransformMode mode, Vector2? startMouseOverride = null)
        {
            if (!IsFaceEditActive() || _previewCamera == null) return;
            if (GetFaceEditSelectedTriCount() == 0)
            {
                SetBottomStatus("Select one or more faces first (Lasso / Box / Paint / Island), then press G (Move), S (Scale), or Alt+S (Inflate).", StatusTone.Warning);
                return;
            }

            if (_faceEditTransformMode != FaceEditTransformMode.None)
                CancelFaceEditTransform(restore: true);

            _faceEditTransformMode = mode;
            _faceEditAxisLock = 0;
            _faceEditTransformMutated = false;
            _faceEditPreTransformSnapshot = CaptureMeshEditHistorySnapshot($"{mode} Faces");
            _faceEditAffectedVerts.Clear();

            bool mirrorX = _btnImpSculptMirror?.ButtonPressed ?? true;
            Transform3D heroGlobal = (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                ? _previewHeroClone.GlobalTransform
                : Transform3D.Identity;
            Transform3D heroInv = heroGlobal.AffineInverse();

            // Gather selected vertices (including coincident UV-seam twins so seams NEVER tear!) & compute centroid
            var selectedVertsByCache = new Dictionary<ImpSculptSurfaceCache, HashSet<int>>();
            var selWorldPts = new List<Vector3>();
            Vector3 pivotSum = Vector3.Zero;
            int pivotCnt = 0;
            bool hasPosHeroX = false, hasNegHeroX = false;

            foreach (var (surfKey, triSet) in _faceEditSelectedTris)
            {
                if (triSet.Count == 0) continue;
                var c = FindSculptCacheBySurfaceKey(surfKey);
                if (c?.Indices == null) continue;
                var vSet = new HashSet<int>();
                foreach (int t in triSet)
                {
                    int o = t * 3;
                    if (o + 2 >= c.Indices.Length) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        int vi = c.Indices[o + k];
                        if (vSet.Add(vi) && c.WeldSiblings != null && (uint)vi < (uint)c.WeldSiblings.Length)
                        {
                            var sibs = c.WeldSiblings[vi];
                            for (int si = 0; si < sibs.Length; si++) vSet.Add(sibs[si]);
                        }
                    }
                }
                selectedVertsByCache[c] = vSet;
                foreach (int v in vSet)
                {
                    if ((uint)v < (uint)c.CurrentWorldVerts.Length)
                    {
                        Vector3 wp = c.CurrentWorldVerts[v];
                        pivotSum += wp;
                        pivotCnt++;
                        selWorldPts.Add(wp);
                        float hx = (heroInv * wp).X;
                        if (hx > 0.015f) hasPosHeroX = true;
                        else if (hx < -0.015f) hasNegHeroX = true;
                    }
                }
            }
            if (pivotCnt == 0)
            {
                _faceEditTransformMode = FaceEditTransformMode.None;
                _faceEditPreTransformSnapshot = null;
                return;
            }
            _faceEditTransformPivotWorld = pivotSum / pivotCnt;
            _faceEditMirrorMoveSymmetric = mirrorX && hasPosHeroX && hasNegHeroX;

            // Compute proportional falloff weights (1.0 on selected verts & their seam twins, smoothstep within _faceEditPropRadius if Proportional Editing is ON)
            float propR = MathF.Max(0.01f, _faceEditPropRadius);
            float propRSq = propR * propR;
            var activeDeltas = GetActiveSculptDeltaDict();
            foreach (var c in _impSculptCaches)
            {
                selectedVertsByCache.TryGetValue(c, out var vSet);
                activeDeltas.TryGetValue(c.SurfaceKey, out var existingMap);

                for (int v = 0; v < c.CurrentWorldVerts.Length; v++)
                {
                    float w = 0f;
                    if (vSet != null && vSet.Contains(v))
                    {
                        w = 1f;
                    }
                    else if (_faceEditProportional && selWorldPts.Count > 0)
                    {
                        Vector3 wp = c.CurrentWorldVerts[v];
                        float minDSq = propRSq;
                        for (int si = 0; si < selWorldPts.Count; si++)
                        {
                            float dSq = wp.DistanceSquaredTo(selWorldPts[si]);
                            if (dSq < minDSq) minDSq = dSq;
                        }
                        if (minDSq < propRSq)
                        {
                            float t = 1f - MathF.Sqrt(minDSq) / propR;
                            w = t * t * (3f - 2f * t);
                        }
                    }

                    if (w > 1e-4f)
                    {
                        Vector3 initD = (existingMap != null && existingMap.TryGetValue(v, out var d)) ? d : Vector3.Zero;
                        Vector3 wn = (c.WeldedWorldNorms != null && v < c.WeldedWorldNorms.Length)
                            ? c.WeldedWorldNorms[v]
                            : c.CurrentWorldNorms[v];
                        float hx = (heroInv * c.CurrentWorldVerts[v]).X;
                        _faceEditAffectedVerts.Add((c, v, w, initD, c.CurrentWorldVerts[v], wn, hx));
                    }
                }
            }

            _faceEditTransformPlaneNormal = (-_previewCamera.GlobalTransform.Basis.Z).Normalized();
            if (startMouseOverride.HasValue)
            {
                _faceEditTransformNeedsAnchor = false;
                AnchorFaceEditTransformMouse(startMouseOverride.Value);
            }
            else
            {
                // Anchor on first viewport mouse motion so clicking the top HUD Move/Scale/Inflate button never causes an instant jump!
                _faceEditTransformNeedsAnchor = true;
                _faceEditTransformStartMouse = Vector2.Zero;
                _faceEditTransformStartHitWorld = _faceEditTransformPivotWorld;
            }

            RefreshFaceEditOverlay3D();
            UpdateFaceEditAxisGuideVisual();
            SyncImportedSculptViewportHud();
            SetBottomStatus($"{mode} Faces — Drag mouse, press X/Y/Z for axis lock, O for Proportional, Left-click to apply, Right-click/Esc to cancel.", StatusTone.Info);
        }

        private void AnchorFaceEditTransformMouse(Vector2 mousePos)
        {
            _faceEditTransformStartMouse = mousePos;
            Vector3 rOrig = _previewCamera.ProjectRayOrigin(mousePos);
            Vector3 rDir = _previewCamera.ProjectRayNormal(mousePos);
            float denom = rDir.Dot(_faceEditTransformPlaneNormal);
            _faceEditTransformStartHitWorld = MathF.Abs(denom) > 1e-5f
                ? rOrig + rDir * ((_faceEditTransformPivotWorld - rOrig).Dot(_faceEditTransformPlaneNormal) / denom)
                : _faceEditTransformPivotWorld;

            Transform3D heroInv = (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                ? _previewHeroClone.GlobalTransform.AffineInverse()
                : Transform3D.Identity;
            float startHeroX = (heroInv * _faceEditTransformStartHitWorld).X;
            _faceEditMirrorDragSign = startHeroX < 0f ? -1f : 1f;
        }

        private void UpdateFaceEditTransform(Vector2 mousePos)
        {
            if (_faceEditTransformMode == FaceEditTransformMode.None || _previewCamera == null || _faceEditAffectedVerts.Count == 0)
                return;

            if (_faceEditTransformNeedsAnchor)
            {
                _faceEditTransformNeedsAnchor = false;
                AnchorFaceEditTransformMouse(mousePos);
                return;
            }

            Vector3 rOrig = _previewCamera.ProjectRayOrigin(mousePos);
            Vector3 rDir = _previewCamera.ProjectRayNormal(mousePos);
            float denom = rDir.Dot(_faceEditTransformPlaneNormal);
            Vector3 curHit = MathF.Abs(denom) > 1e-5f
                ? rOrig + rDir * ((_faceEditTransformPivotWorld - rOrig).Dot(_faceEditTransformPlaneNormal) / denom)
                : _faceEditTransformStartHitWorld;

            Vector3 deltaWorld = curHit - _faceEditTransformStartHitWorld;
            if (_faceEditAxisLock == 1) deltaWorld = new Vector3(deltaWorld.X, 0f, 0f);
            else if (_faceEditAxisLock == 2) deltaWorld = new Vector3(0f, deltaWorld.Y, 0f);
            else if (_faceEditAxisLock == 3) deltaWorld = new Vector3(0f, 0f, deltaWorld.Z);

            Transform3D heroGlobal = (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                ? _previewHeroClone.GlobalTransform
                : Transform3D.Identity;
            Transform3D heroInv = heroGlobal.AffineInverse();
            Vector3 deltaHero = heroInv.Basis * deltaWorld;
            Vector3 mirDeltaWorld = heroGlobal.Basis * new Vector3(-deltaHero.X, deltaHero.Y, deltaHero.Z);

            float mouseDx = (mousePos.X - _faceEditTransformStartMouse.X) * 0.0045f;
            float scaleFactor = Math.Clamp(1f + mouseDx, 0.15f, 3.0f);
            float inflateDist = mouseDx * 0.18f;

            var dirtyCaches = new HashSet<ImpSculptSurfaceCache>();
            var activeDeltas = GetActiveSculptDeltaDict();
            foreach (var item in _faceEditAffectedVerts)
            {
                if (!activeDeltas.TryGetValue(item.Cache.SurfaceKey, out var map))
                {
                    map = new Dictionary<int, Vector3>();
                    activeDeltas[item.Cache.SurfaceKey] = map;
                }

                Vector3 shiftWorld = Vector3.Zero;
                if (_faceEditTransformMode == FaceEditTransformMode.Move)
                {
                    bool useMirrored = _faceEditMirrorMoveSymmetric && (item.HeroX * _faceEditMirrorDragSign < 0f);
                    shiftWorld = (useMirrored ? mirDeltaWorld : deltaWorld) * item.Weight;
                }
                else if (_faceEditTransformMode == FaceEditTransformMode.Scale)
                {
                    Vector3 rel = item.StartWorldPos - _faceEditTransformPivotWorld;
                    Vector3 scaledRel = rel;
                    if (_faceEditAxisLock == 0) scaledRel = rel * scaleFactor;
                    else if (_faceEditAxisLock == 1) scaledRel.X *= scaleFactor;
                    else if (_faceEditAxisLock == 2) scaledRel.Y *= scaleFactor;
                    else if (_faceEditAxisLock == 3) scaledRel.Z *= scaleFactor;
                    shiftWorld = (scaledRel - rel) * item.Weight;
                }
                else if (_faceEditTransformMode == FaceEditTransformMode.Inflate)
                {
                    shiftWorld = item.StartWorldNorm * (inflateDist * item.Weight);
                }

                Vector3 localShift = item.Cache.WorldToLocal.Basis * shiftWorld;
                if (localShift.LengthSquared() > 1e-10f) _faceEditTransformMutated = true;
                map[item.VertIdx] = item.InitialDelta + localShift;
                dirtyCaches.Add(item.Cache);
            }

            if (dirtyCaches.Count > 0)
            {
                ApplyLiveImportedSculptPreview(dirtyCaches);
                RefreshFaceEditOverlay3D();
            }
        }

        private void BeginInteractiveExtrude()
        {
            if (!IsFaceEditActive() || _previewCamera == null) return;
            if (_faceEditTransformMode != FaceEditTransformMode.None)
                CancelFaceEditTransform(restore: true);

            _activeExtrudePreviewOps.Clear();
            _activeExtrudeOpMeta.Clear();

            int selCount = GetFaceEditSelectedTriCount();
            if (selCount > 0)
            {
                _faceEditPreTransformSnapshot = CaptureMeshEditHistorySnapshot("Extrude Faces");
                Vector3 totalWorldNorm = Vector3.Zero;
                Vector3 totalWorldCentroid = Vector3.Zero;
                int totalTris = 0;

                foreach (var (surfKey, triSet) in _faceEditSelectedTris)
                {
                    if (triSet.Count == 0) continue;
                    var c = FindSculptCacheBySurfaceKey(surfKey);
                    if (c?.Indices == null) continue;

                    Vector3 sNormW = Vector3.Zero;
                    Vector3 sCentW = Vector3.Zero;
                    int sCnt = 0;
                    foreach (int t in triSet)
                    {
                        int o = t * 3;
                        if (o + 2 >= c.Indices.Length) continue;
                        int a = c.Indices[o], b = c.Indices[o + 1], d = c.Indices[o + 2];
                        Vector3 pa = c.CurrentWorldVerts[a], pb = c.CurrentWorldVerts[b], pd = c.CurrentWorldVerts[d];
                        sCentW += (pa + pb + pd) / 3f;
                        Vector3 fn = (pb - pa).Cross(pd - pa);
                        if (fn.LengthSquared() > 1e-12f) sNormW += fn;
                        sCnt++;
                    }
                    if (sCnt == 0) continue;

                    totalWorldNorm += sNormW;
                    totalWorldCentroid += sCentW;
                    totalTris += sCnt;

                    Vector3 worldDir = sNormW.LengthSquared() > 1e-10f ? sNormW.Normalized() : Vector3.Up;
                    Vector3 localDir = (c.WorldToLocal.Basis * worldDir);
                    localDir = localDir.LengthSquared() > 1e-8f ? localDir.Normalized() : Vector3.Up;

                    var op = new MeshExpansionOp
                    {
                        Kind = MeshExpansionOpKind.ExtrudeFaceRegion,
                        TargetSurfaceKey = surfKey,
                        SelectedFaceIndices = triSet.ToArray(),
                        Direction = localDir,
                        LengthMeters = 0.002f,
                        Segments = _extrudeSegments,
                        TaperScale = 1.0f
                    };
                    _activeExtrudePreviewOps.Add(op);
                    _activeExtrudeOpMeta.Add((op, c, localDir, worldDir));
                }

                if (_activeExtrudePreviewOps.Count == 0)
                {
                    _faceEditPreTransformSnapshot = null;
                    return;
                }

                _faceEditTransformPivotWorld = totalWorldCentroid / Math.Max(1, totalTris);
                _extrudeWorldAxis = totalWorldNorm.LengthSquared() > 1e-10f ? totalWorldNorm.Normalized() : Vector3.Up;
            }
            else if (_selectedBoundaryLoopIdx >= 0 && _selectedBoundaryLoopIdx < _detectedBoundaryLoops.Count)
            {
                var lp = _detectedBoundaryLoops[_selectedBoundaryLoopIdx];
                var c = FindSculptCacheBySurfaceKey(lp.SurfaceKey);
                if (c == null) return;

                _faceEditPreTransformSnapshot = CaptureMeshEditHistorySnapshot("Extrude Rim");
                Vector3 localDir = lp.SuggestedExtrudeDirection.LengthSquared() > 1e-6f ? lp.SuggestedExtrudeDirection.Normalized() : Vector3.Down;
                Vector3 worldDir = (c.LocalToWorld.Basis * localDir);
                worldDir = worldDir.LengthSquared() > 1e-8f ? worldDir.Normalized() : Vector3.Down;

                var op = new MeshExpansionOp
                {
                    Kind = MeshExpansionOpKind.ExtrudeBoundaryLoop,
                    TargetSurfaceKey = lp.SurfaceKey,
                    LoopIndex = lp.Index,
                    SeedCentroidLocal = lp.Centroid,
                    HasSeedCentroid = true,
                    Direction = localDir,
                    LengthMeters = 0.002f,
                    Segments = _extrudeSegments,
                    TaperScale = 1.0f
                };
                _activeExtrudePreviewOps.Add(op);
                _activeExtrudeOpMeta.Add((op, c, localDir, worldDir));
                _faceEditTransformPivotWorld = c.LocalToWorld * lp.Centroid;
                _extrudeWorldAxis = worldDir;
            }
            else
            {
                SetBottomStatus("Select faces (Lasso/Box/Paint/Island) or pick an open rim (R) first, then press E to extrude.", StatusTone.Warning);
                return;
            }

            var opsList = GetActiveExpansionOpsList();
            opsList.AddRange(_activeExtrudePreviewOps);

            _faceEditTransformMode = FaceEditTransformMode.Extrude;
            _faceEditAxisLock = 0;
            _faceEditTransformMutated = true;
            _extrudeCurrentDistMeters = 0.002f;
            _faceEditTransformPlaneNormal = (-_previewCamera.GlobalTransform.Basis.Z).Normalized();
            _faceEditTransformNeedsAnchor = true;
            _faceEditTransformStartMouse = Vector2.Zero;
            _faceEditTransformStartHitWorld = _faceEditTransformPivotWorld;

            RefreshImportedSculptPreviewFromCurrentSettings();
            UpdateExtrudeLiveStatusLabel();
            UpdateFaceEditAxisGuideVisual();
            SyncImportedSculptViewportHud();
            SetBottomStatus("Extrude (E) — Move mouse to pull out/in, Scroll for rings (1-4), X/Y/Z axis lock, Left-click confirm, Right-click/Esc cancel.", StatusTone.Info);
        }

        private void UpdateExtrudeLiveStatusLabel()
        {
            if (_lblHudExtrudeLiveStatus == null) return;
            string axisName = _faceEditAxisLock switch { 1 => "X", 2 => "Y", 3 => "Z", _ => "Normal" };
            float cm = _extrudeCurrentDistMeters * 100f;
            _lblHudExtrudeLiveStatus.Text = $"Extrude: {(cm >= 0 ? "+" : "")}{cm:F1} cm   |   Rings: {_extrudeSegments} (Scroll)   |   Axis: {axisName} (X/Y/Z)   |   LMB Confirm · RMB Cancel";
        }

        private void UpdateInteractiveExtrude(Vector2 mousePos)
        {
            if (_faceEditTransformMode != FaceEditTransformMode.Extrude || _previewCamera == null || _activeExtrudeOpMeta.Count == 0)
                return;

            if (_faceEditTransformNeedsAnchor)
            {
                _faceEditTransformNeedsAnchor = false;
                AnchorFaceEditTransformMouse(mousePos);
                return;
            }

            Vector3 rOrig = _previewCamera.ProjectRayOrigin(mousePos);
            Vector3 rDir = _previewCamera.ProjectRayNormal(mousePos);
            float denom = rDir.Dot(_faceEditTransformPlaneNormal);
            Vector3 curHit = MathF.Abs(denom) > 1e-5f
                ? rOrig + rDir * ((_faceEditTransformPivotWorld - rOrig).Dot(_faceEditTransformPlaneNormal) / denom)
                : _faceEditTransformStartHitWorld;

            Vector3 deltaWorld = curHit - _faceEditTransformStartHitWorld;
            Vector3 activeAxisWorld = _faceEditAxisLock switch
            {
                1 => Vector3.Right,
                2 => Vector3.Up,
                3 => Vector3.Back,
                _ => _extrudeWorldAxis
            };

            float dist = Math.Clamp(deltaWorld.Dot(activeAxisWorld), -0.60f, 0.60f);
            if (MathF.Abs(dist) < 0.001f) dist = 0.001f;
            _extrudeCurrentDistMeters = dist;

            foreach (var (op, cache, defLocalDir, _) in _activeExtrudeOpMeta)
            {
                if (_faceEditAxisLock == 0)
                {
                    op.Direction = defLocalDir;
                }
                else
                {
                    Vector3 ld = cache.WorldToLocal.Basis * activeAxisWorld;
                    op.Direction = ld.LengthSquared() > 1e-8f ? ld.Normalized() : defLocalDir;
                }
                op.LengthMeters = dist;
                op.Segments = _extrudeSegments;
            }

            RefreshImportedSculptPreviewFromCurrentSettings();
            UpdateExtrudeLiveStatusLabel();
        }

        private void ExecuteContextualMeshAction(MeshExpansionOpKind kind)
        {
            if (!IsFaceEditActive()) return;
            if (_faceEditTransformMode != FaceEditTransformMode.None)
                CancelFaceEditTransform(restore: true);

            if (kind == MeshExpansionOpKind.FlipNormals)
            {
                var before = CaptureMeshEditHistorySnapshot("Flip Normals");
                var opsList = GetActiveExpansionOpsList();
                int selCount = GetFaceEditSelectedTriCount();
                if (selCount > 0)
                {
                    foreach (var (surfKey, triSet) in _faceEditSelectedTris)
                    {
                        if (triSet.Count == 0) continue;
                        opsList.Add(new MeshExpansionOp
                        {
                            Kind = MeshExpansionOpKind.FlipNormals,
                            TargetSurfaceKey = surfKey,
                            SelectedFaceIndices = triSet.ToArray()
                        });
                    }
                    _meshEditHistory.PushBeforeMutation(before, "Flip Selected Normals");
                    RefreshImportedSculptPreviewFromCurrentSettings();
                    UpdateImportedSculptStatusLabel();
                    SetBottomStatus($"Flipped normals on {selCount:N0} selected face(s) (Ctrl+Z to undo).", StatusTone.Success);
                    return;
                }
                else if (_impSculptCaches.Count > 0)
                {
                    opsList.Add(new MeshExpansionOp
                    {
                        Kind = MeshExpansionOpKind.FlipNormals,
                        TargetSurfaceKey = _impSculptCaches[0].SurfaceKey
                    });
                    _meshEditHistory.PushBeforeMutation(before, "Flip Surface Normals");
                    RefreshImportedSculptPreviewFromCurrentSettings();
                    UpdateImportedSculptStatusLabel();
                    SetBottomStatus($"Flipped normals on '{_impSculptCaches[0].SurfaceKey}' (Ctrl+Z to undo).", StatusTone.Success);
                    return;
                }
                return;
            }

            // FillBoundaryHole or GraftLoopToHeroBody: use clicked rim loop if set, otherwise find open loop nearest to selected faces!
            if (_detectedBoundaryLoops.Count == 0)
                RefreshDetectedBoundaryLoopsAndOverlay();

            MeshBoundaryLoop chosenLoop = null;
            if (_selectedBoundaryLoopIdx >= 0 && _selectedBoundaryLoopIdx < _detectedBoundaryLoops.Count)
            {
                chosenLoop = _detectedBoundaryLoops[_selectedBoundaryLoopIdx];
            }
            else if (GetFaceEditSelectedTriCount() > 0 && _detectedBoundaryLoops.Count > 0)
            {
                // Match loop closest to the centroid of currently selected faces
                Vector3 selCenterW = Vector3.Zero;
                int selVerts = 0;
                foreach (var (surfKey, triSet) in _faceEditSelectedTris)
                {
                    var c = FindSculptCacheBySurfaceKey(surfKey);
                    if (c?.Indices == null) continue;
                    foreach (int t in triSet)
                    {
                        int o = t * 3;
                        if (o + 2 >= c.Indices.Length) continue;
                        selCenterW += (c.CurrentWorldVerts[c.Indices[o]] + c.CurrentWorldVerts[c.Indices[o + 1]] + c.CurrentWorldVerts[c.Indices[o + 2]]) / 3f;
                        selVerts++;
                    }
                }
                if (selVerts > 0)
                {
                    selCenterW /= selVerts;
                    float bestDSq = float.MaxValue;
                    foreach (var lp in _detectedBoundaryLoops)
                    {
                        var c = FindSculptCacheBySurfaceKey(lp.SurfaceKey);
                        if (c == null) continue;
                        float dSq = (c.LocalToWorld * lp.Centroid).DistanceSquaredTo(selCenterW);
                        if (dSq < bestDSq) { bestDSq = dSq; chosenLoop = lp; }
                    }
                }
            }

            if (chosenLoop == null)
            {
                SetBottomStatus("Click an open boundary rim with the Rim Picker (R) or select faces around a hole first.", StatusTone.Warning);
                return;
            }

            var beforeSnap = CaptureMeshEditHistorySnapshot(kind == MeshExpansionOpKind.GraftLoopToHeroBody ? "Graft to Body" : "Fill Hole");
            GetActiveExpansionOpsList().Add(new MeshExpansionOp
            {
                Kind = kind,
                TargetSurfaceKey = chosenLoop.SurfaceKey,
                LoopIndex = chosenLoop.Index,
                SeedCentroidLocal = chosenLoop.Centroid,
                HasSeedCentroid = true,
                LengthMeters = 0.08f,
                Segments = 2,
                TaperScale = 1.0f,
                GraftTuckMeters = 0.006f,
                CopyTargetBoneWeights = true
            });
            _meshEditHistory.PushBeforeMutation(beforeSnap, kind == MeshExpansionOpKind.GraftLoopToHeroBody ? "Graft to Body" : "Fill Hole");
            _selectedBoundaryLoopIdx = -1;
            RefreshImportedSculptPreviewFromCurrentSettings();
            UpdateImportedSculptStatusLabel();
            SyncImportedSculptViewportHud();
            SetBottomStatus($"Applied {(kind == MeshExpansionOpKind.GraftLoopToHeroBody ? "Graft to Body" : "Fill Hole")} (Ctrl+Z to undo).", StatusTone.Success);
        }

        private void DeleteSelectedFacesInEditMode()
        {
            if (!IsFaceEditActive()) return;
            int selCount = GetFaceEditSelectedTriCount();
            if (selCount == 0)
            {
                SetBottomStatus("Select faces first, then press X or Delete to cut them away.", StatusTone.Warning);
                return;
            }

            var before = CaptureMeshEditHistorySnapshot("Cut Selected Faces");
            var targetMaskDict = _isEditingVanillaTarget ? _originalMeshCutMasks : _importedMeshCutMasks;

            foreach (var (surfKey, triSet) in _faceEditSelectedTris)
            {
                if (triSet.Count == 0) continue;
                var merged = targetMaskDict.TryGetValue(surfKey, out var existingRle)
                    ? MeshCutEditorCore.DecodeCutMask(existingRle)
                    : new HashSet<int>();
                merged.UnionWith(triSet);
                targetMaskDict[surfKey] = MeshCutEditorCore.EncodeCutMask(merged);
            }

            _faceEditSelectedTris.Clear();
            _meshEditHistory.PushBeforeMutation(before, "Cut Selected Faces");
            RefreshImportedSculptPreviewFromCurrentSettings();
            UpdateImportedSculptStatusLabel();
            SyncImportedSculptViewportHud();
            SetBottomStatus($"Cut {selCount:N0} face(s) (Ctrl+Z to undo, Ctrl+Y to redo).", StatusTone.Success);
        }

        private int PickBoundaryLoopAtScreenPos(Vector2 mousePos, float maxDistPx = 18f)
        {
            if (_previewCamera == null || _detectedBoundaryLoops == null || _detectedBoundaryLoops.Count == 0)
                return -1;

            int bestIdx = -1;
            float bestDistSq = maxDistPx * maxDistPx;
            int maxCheck = Math.Min(_detectedBoundaryLoops.Count, 24);
            for (int li = 0; li < maxCheck; li++)
            {
                var lp = _detectedBoundaryLoops[li];
                if (lp.OrderedPositions == null || lp.OrderedPositions.Length < 2) continue;
                var c = FindSculptCacheBySurfaceKey(lp.SurfaceKey);
                if (c == null) continue;

                int n = lp.OrderedPositions.Length;
                int segEnd = lp.IsClosed ? n : n - 1;
                for (int k = 0; k < segEnd; k++)
                {
                    Vector3 wa = c.LocalToWorld * lp.OrderedPositions[k];
                    Vector3 wb = c.LocalToWorld * lp.OrderedPositions[(k + 1) % n];
                    if (_previewCamera.IsPositionBehind(wa) || _previewCamera.IsPositionBehind(wb)) continue;
                    Vector2 sa = _previewCamera.UnprojectPosition(wa);
                    Vector2 sb = _previewCamera.UnprojectPosition(wb);
                    Vector2 ab = sb - sa;
                    float lenSq = ab.LengthSquared();
                    float t = lenSq > 1e-4f ? Math.Clamp((mousePos - sa).Dot(ab) / lenSq, 0f, 1f) : 0f;
                    float dSq = mousePos.DistanceSquaredTo(sa + ab * t);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestIdx = li;
                    }
                }
            }
            return bestIdx;
        }

        private void CommitFaceEditTransform()
        {
            if (_faceEditTransformMode == FaceEditTransformMode.None) return;
            var mode = _faceEditTransformMode;
            string actionName = mode == FaceEditTransformMode.Extrude
                ? (_activeExtrudePreviewOps.Count > 0 && _activeExtrudePreviewOps[0].Kind == MeshExpansionOpKind.ExtrudeBoundaryLoop ? "Extrude Rim" : "Extrude Faces")
                : $"{mode} Faces";

            if (_faceEditTransformMutated && _faceEditPreTransformSnapshot != null)
            {
                _meshEditHistory.PushBeforeMutation(_faceEditPreTransformSnapshot, actionName);
            }
            _activeExtrudePreviewOps.Clear();
            _activeExtrudeOpMeta.Clear();
            _faceEditPreTransformSnapshot = null;
            _faceEditTransformMutated = false;
            _faceEditTransformMode = FaceEditTransformMode.None;
            _faceEditAxisLock = 0;
            _faceEditAffectedVerts.Clear();
            UpdateFaceEditAxisGuideVisual();
            RefreshFaceEditOverlay3D();
            UpdateImportedSculptStatusLabel();
            SyncImportedSculptViewportHud();
            SetBottomStatus($"Applied {actionName} (Ctrl+Z to undo, Ctrl+Y to redo).", StatusTone.Success);
        }

        private void CancelFaceEditTransform(bool restore)
        {
            if (_faceEditTransformMode == FaceEditTransformMode.None) return;
            bool wasExtrude = _faceEditTransformMode == FaceEditTransformMode.Extrude;
            _activeExtrudePreviewOps.Clear();
            _activeExtrudeOpMeta.Clear();

            if (restore && _faceEditPreTransformSnapshot != null)
            {
                RestoreMeshEditHistorySnapshot(_faceEditPreTransformSnapshot, rebuildPreview: wasExtrude);
                if (!wasExtrude)
                {
                    var all = new HashSet<ImpSculptSurfaceCache>(_impSculptCaches);
                    ApplyLiveImportedSculptPreview(all);
                }
            }
            _faceEditPreTransformSnapshot = null;
            _faceEditTransformMutated = false;
            _faceEditTransformMode = FaceEditTransformMode.None;
            _faceEditAxisLock = 0;
            _faceEditAffectedVerts.Clear();
            UpdateFaceEditAxisGuideVisual();
            RefreshFaceEditOverlay3D();
            SyncImportedSculptViewportHud();
        }

        private void ApplyFaceEditSelectionOps(ImpSculptSurfaceCache cache, IEnumerable<int> tris, MeshCutSelectOp op)
        {
            if (op == MeshCutSelectOp.Replace)
                _faceEditSelectedTris.Clear();

            if (!_faceEditSelectedTris.TryGetValue(cache.SurfaceKey, out var set))
            {
                set = new HashSet<int>();
                _faceEditSelectedTris[cache.SurfaceKey] = set;
            }

            bool mirrorX = _btnImpSculptMirror?.ButtonPressed ?? true;
            var toApply = new HashSet<int>(tris);
            if (mirrorX && toApply.Count > 0)
            {
                Transform3D heroGlobal = (_previewHeroClone != null && GodotObject.IsInstanceValid(_previewHeroClone))
                    ? _previewHeroClone.GlobalTransform
                    : Transform3D.Identity;
                Transform3D heroInv = heroGlobal.AffineInverse();
                int triCnt = cache.Indices.Length / 3;
                var triCentersHero = new Vector3[triCnt];
                for (int t = 0; t < triCnt; t++)
                {
                    int o = t * 3;
                    Vector3 cW = (cache.CurrentWorldVerts[cache.Indices[o]] +
                                  cache.CurrentWorldVerts[cache.Indices[o + 1]] +
                                  cache.CurrentWorldVerts[cache.Indices[o + 2]]) / 3f;
                    triCentersHero[t] = heroInv * cW;
                }
                var mirrored = new List<int>();
                foreach (int t in toApply)
                {
                    if ((uint)t >= (uint)triCnt) continue;
                    Vector3 target = new Vector3(-triCentersHero[t].X, triCentersHero[t].Y, triCentersHero[t].Z);
                    int bestT = -1;
                    float bestDSq = 0.035f * 0.035f;
                    for (int cand = 0; cand < triCnt; cand++)
                    {
                        float dSq = triCentersHero[cand].DistanceSquaredTo(target);
                        if (dSq < bestDSq) { bestDSq = dSq; bestT = cand; }
                    }
                    if (bestT >= 0) mirrored.Add(bestT);
                }
                foreach (int m in mirrored) toApply.Add(m);
            }

            foreach (int t in toApply)
            {
                if (op == MeshCutSelectOp.Subtract) set.Remove(t);
                else set.Add(t);
            }
        }

        private void GrowOrShrinkFaceSelection(bool grow)
        {
            if (!IsFaceEditActive() || GetFaceEditSelectedTriCount() == 0) return;
            foreach (var (surfKey, set) in _faceEditSelectedTris.ToList())
            {
                if (set.Count == 0) continue;
                var c = FindSculptCacheBySurfaceKey(surfKey);
                if (c?.Indices == null) continue;
                int triCnt = c.Indices.Length / 3;
                var selVerts = new HashSet<int>();
                foreach (int t in set)
                {
                    int o = t * 3;
                    if (o + 2 >= c.Indices.Length) continue;
                    selVerts.Add(c.Indices[o]); selVerts.Add(c.Indices[o + 1]); selVerts.Add(c.Indices[o + 2]);
                }
                if (grow)
                {
                    for (int t = 0; t < triCnt; t++)
                    {
                        if (set.Contains(t)) continue;
                        int o = t * 3;
                        if (selVerts.Contains(c.Indices[o]) || selVerts.Contains(c.Indices[o + 1]) || selVerts.Contains(c.Indices[o + 2]))
                            set.Add(t);
                    }
                }
                else
                {
                    var borderVerts = new HashSet<int>();
                    for (int t = 0; t < triCnt; t++)
                    {
                        if (set.Contains(t)) continue;
                        int o = t * 3;
                        borderVerts.Add(c.Indices[o]); borderVerts.Add(c.Indices[o + 1]); borderVerts.Add(c.Indices[o + 2]);
                    }
                    set.RemoveWhere(t =>
                    {
                        int o = t * 3;
                        return borderVerts.Contains(c.Indices[o]) || borderVerts.Contains(c.Indices[o + 1]) || borderVerts.Contains(c.Indices[o + 2]);
                    });
                }
            }
            RefreshFaceEditOverlay3D();
            SyncImportedSculptViewportHud();
        }

        private bool HandleFaceEditInput(InputEvent @event)
        {
            if (!IsFaceEditActive() || _previewCamera == null) return false;

            // Active modal transform (Move / Scale / Inflate / Extrude)
            if (_faceEditTransformMode != FaceEditTransformMode.None)
            {
                if (@event is InputEventMouseMotion mmTr)
                {
                    if (_faceEditTransformMode == FaceEditTransformMode.Extrude)
                        UpdateInteractiveExtrude(mmTr.Position);
                    else
                        UpdateFaceEditTransform(mmTr.Position);
                    GetViewport().SetInputAsHandled();
                    return true;
                }
                if (@event is InputEventMouseButton mbTr && mbTr.Pressed)
                {
                    if (mbTr.ButtonIndex == MouseButton.Left)
                    {
                        CommitFaceEditTransform();
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                    if (mbTr.ButtonIndex == MouseButton.Right)
                    {
                        CancelFaceEditTransform(restore: true);
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                    if (_faceEditTransformMode == FaceEditTransformMode.Extrude &&
                        (mbTr.ButtonIndex == MouseButton.WheelUp || mbTr.ButtonIndex == MouseButton.WheelDown))
                    {
                        _extrudeSegments = Math.Clamp(_extrudeSegments + (mbTr.ButtonIndex == MouseButton.WheelUp ? 1 : -1), 1, 4);
                        foreach (var op in _activeExtrudePreviewOps) op.Segments = _extrudeSegments;
                        RefreshImportedSculptPreviewFromCurrentSettings();
                        UpdateExtrudeLiveStatusLabel();
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                    if (_faceEditProportional && (mbTr.ButtonIndex == MouseButton.WheelUp || mbTr.ButtonIndex == MouseButton.WheelDown))
                    {
                        _faceEditPropRadius = Math.Clamp(_faceEditPropRadius + (mbTr.ButtonIndex == MouseButton.WheelUp ? 0.015f : -0.015f), 0.02f, 0.50f);
                        SyncImportedSculptViewportHud();
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                }
                return false;
            }

            if (@event is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
            {
                if (mb.Pressed)
                {
                    if (_impSculptCaches.Count == 0) RebuildImportedSculptCaches();

                    // Direct 3D Open-Rim Picker (RimLoop tool or Alt+Click when no modifier drag)
                    if (_faceEditSelectTool == FaceEditSelectTool.RimLoop)
                    {
                        if (_detectedBoundaryLoops.Count == 0) RefreshDetectedBoundaryLoopsAndOverlay();
                        int picked = PickBoundaryLoopAtScreenPos(mb.Position);
                        if (picked >= 0)
                        {
                            _selectedBoundaryLoopIdx = picked;
                            ClearFaceEditSelection(refreshVisual: false);
                            UpdateBoundaryLoopOverlayVisual();
                            SyncImportedSculptViewportHud();
                            var lp = _detectedBoundaryLoops[picked];
                            SetBottomStatus($"Selected open rim ({lp.Edges.Count} edges) — press E to Extrude, F to Fill Hole, or click Graft to Body.", StatusTone.Info);
                            _isOrbiting = false; _isPanning = false;
                            GetViewport().SetInputAsHandled();
                            return true;
                        }
                        return false;
                    }

                    _faceEditDragOp = ResolveSelectOpFromModifiers(mb, defaultAdd: _faceEditSelectTool == FaceEditSelectTool.Paint);

                    if (_faceEditSelectTool == FaceEditSelectTool.Lasso)
                    {
                        _isOrbiting = false; _isPanning = false;
                        _faceEditDraggingLasso = true;
                        _meshCutOverlay2D?.BeginLasso(mb.Position, _faceEditDragOp, restoreMode: false);
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                    if (_faceEditSelectTool == FaceEditSelectTool.Box)
                    {
                        _isOrbiting = false; _isPanning = false;
                        _faceEditDraggingBox = true;
                        _meshCutOverlay2D?.BeginBox(mb.Position, _faceEditDragOp, restoreMode: false);
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                    if (_faceEditSelectTool == FaceEditSelectTool.Island)
                    {
                        if (RaycastImportedSculptTriangle(mb.Position, out var hitCache, out int hitTri, out _, out _))
                        {
                            var island = CollectConnectedSculptTriangles(hitCache, hitTri);
                            ApplyFaceEditSelectionOps(hitCache, island, _faceEditDragOp);
                            RefreshFaceEditOverlay3D();
                            SyncImportedSculptViewportHud();
                            _isOrbiting = false; _isPanning = false;
                            GetViewport().SetInputAsHandled();
                            return true;
                        }
                    }
                    if (_faceEditSelectTool == FaceEditSelectTool.Paint)
                    {
                        if (RaycastImportedSculptTriangle(mb.Position, out var hitCache, out _, out var hitPt, out var hitNorm))
                        {
                            _isOrbiting = false; _isPanning = false;
                            _faceEditDraggingPaint = true;
                            SelectFacesInBrush(hitCache, hitPt, _faceEditDragOp);
                            UpdateBrushRingVisual(hitPt, hitNorm, (float)(_sliderImpSculptRadius?.Value ?? 0.10), true);
                            GetViewport().SetInputAsHandled();
                            return true;
                        }
                    }
                }
                else
                {
                    if (_faceEditDraggingLasso)
                    {
                        _faceEditDraggingLasso = false;
                        var poly = _meshCutOverlay2D?.EndLasso();
                        if (poly != null && poly.Length >= 3)
                            SelectFacesInLassoOrBox(poly, null, _faceEditDragOp);
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                    if (_faceEditDraggingBox)
                    {
                        _faceEditDraggingBox = false;
                        var rect = _meshCutOverlay2D?.EndBox() ?? new Rect2();
                        if (rect.Size.X >= 3f && rect.Size.Y >= 3f)
                            SelectFacesInLassoOrBox(null, rect, _faceEditDragOp);
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                    if (_faceEditDraggingPaint)
                    {
                        _faceEditDraggingPaint = false;
                        UpdateBrushRingVisual(Vector3.Zero, Vector3.Up, 0.05f, false);
                        GetViewport().SetInputAsHandled();
                        return true;
                    }
                }
            }
            else if (@event is InputEventMouseMotion mm)
            {
                if (_faceEditDraggingLasso)
                {
                    _meshCutOverlay2D?.AppendLassoPoint(mm.Position);
                    GetViewport().SetInputAsHandled();
                    return true;
                }
                if (_faceEditDraggingBox)
                {
                    _meshCutOverlay2D?.UpdateBox(mm.Position);
                    GetViewport().SetInputAsHandled();
                    return true;
                }
                if (_faceEditDraggingPaint && RaycastImportedSculptTriangle(mm.Position, out var hitCache, out _, out var hitPt, out var hitNorm))
                {
                    SelectFacesInBrush(hitCache, hitPt, _faceEditDragOp);
                    UpdateBrushRingVisual(hitPt, hitNorm, (float)(_sliderImpSculptRadius?.Value ?? 0.10), true);
                    GetViewport().SetInputAsHandled();
                    return true;
                }
                if (_faceEditSelectTool == FaceEditSelectTool.RimLoop && !_isOrbiting && !_isPanning)
                {
                    int hov = PickBoundaryLoopAtScreenPos(mm.Position);
                    if (hov != _hoveredBoundaryLoopIdx)
                    {
                        _hoveredBoundaryLoopIdx = hov;
                        UpdateBoundaryLoopOverlayVisual();
                    }
                }
            }

            return false;
        }

        private bool HandleFaceEditKeyShortcut(InputEventKey key)
        {
            if (!IsFaceEditActive()) return false;

            if (_faceEditTransformMode != FaceEditTransformMode.None)
            {
                if (key.Keycode == Key.Escape)
                {
                    CancelFaceEditTransform(restore: true);
                    return true;
                }
                if (key.Keycode == Key.Enter || key.Keycode == Key.KpEnter)
                {
                    CommitFaceEditTransform();
                    return true;
                }
                if (!key.CtrlPressed && !key.AltPressed)
                {
                    if (key.Keycode == Key.X) { _faceEditAxisLock = _faceEditAxisLock == 1 ? 0 : 1; UpdateFaceEditAxisGuideVisual(); if (_faceEditTransformMode == FaceEditTransformMode.Extrude) UpdateExtrudeLiveStatusLabel(); SyncImportedSculptViewportHud(); return true; }
                    if (key.Keycode == Key.Y) { _faceEditAxisLock = _faceEditAxisLock == 2 ? 0 : 2; UpdateFaceEditAxisGuideVisual(); if (_faceEditTransformMode == FaceEditTransformMode.Extrude) UpdateExtrudeLiveStatusLabel(); SyncImportedSculptViewportHud(); return true; }
                    if (key.Keycode == Key.Z) { _faceEditAxisLock = _faceEditAxisLock == 3 ? 0 : 3; UpdateFaceEditAxisGuideVisual(); if (_faceEditTransformMode == FaceEditTransformMode.Extrude) UpdateExtrudeLiveStatusLabel(); SyncImportedSculptViewportHud(); return true; }
                }
                return false;
            }

            if (key.CtrlPressed && key.Keycode == Key.D) { ClearFaceEditSelection(); _selectedBoundaryLoopIdx = -1; UpdateBoundaryLoopOverlayVisual(); SyncImportedSculptViewportHud(); return true; }
            if (key.AltPressed && !key.CtrlPressed && key.Keycode == Key.S) { BeginFaceEditTransform(FaceEditTransformMode.Inflate); return true; }

            if (!key.CtrlPressed && !key.AltPressed)
            {
                switch (key.Keycode)
                {
                    case Key.G: BeginFaceEditTransform(FaceEditTransformMode.Move); return true;
                    case Key.S: BeginFaceEditTransform(FaceEditTransformMode.Scale); return true;
                    case Key.E: BeginInteractiveExtrude(); return true;
                    case Key.F: ExecuteContextualMeshAction(MeshExpansionOpKind.FillBoundaryHole); return true;
                    case Key.X:
                    case Key.Delete: DeleteSelectedFacesInEditMode(); return true;
                    case Key.L: _faceEditSelectTool = FaceEditSelectTool.Lasso; UpdateBoundaryLoopOverlayVisual(); SyncImportedSculptViewportHud(); return true;
                    case Key.B: _faceEditSelectTool = FaceEditSelectTool.Box; UpdateBoundaryLoopOverlayVisual(); SyncImportedSculptViewportHud(); return true;
                    case Key.C: _faceEditSelectTool = FaceEditSelectTool.Paint; UpdateBoundaryLoopOverlayVisual(); SyncImportedSculptViewportHud(); return true;
                    case Key.I: _faceEditSelectTool = FaceEditSelectTool.Island; UpdateBoundaryLoopOverlayVisual(); SyncImportedSculptViewportHud(); return true;
                    case Key.R: _faceEditSelectTool = FaceEditSelectTool.RimLoop; RefreshDetectedBoundaryLoopsAndOverlay(); SyncImportedSculptViewportHud(); return true;
                    case Key.O: _faceEditProportional = !_faceEditProportional; SyncImportedSculptViewportHud(); return true;
                    case Key.T: _faceEditSelectThrough = !_faceEditSelectThrough; RefreshFaceEditOverlay3D(); SyncImportedSculptViewportHud(); return true;
                    case Key.Equal:
                    case Key.KpAdd: GrowOrShrinkFaceSelection(true); return true;
                    case Key.Minus:
                    case Key.KpSubtract: GrowOrShrinkFaceSelection(false); return true;
                }
            }
            return false;
        }

        private bool RaycastImportedSculptTriangle(Vector2 mousePos, out ImpSculptSurfaceCache hitCache, out int hitTri, out Vector3 hitWorld, out Vector3 hitNorm)
        {
            hitCache = null; hitTri = -1; hitWorld = Vector3.Zero; hitNorm = Vector3.Up;
            if (_previewCamera == null || _impSculptCaches.Count == 0) return false;
            Vector3 rayOrig = _previewCamera.ProjectRayOrigin(mousePos);
            Vector3 rayDir = _previewCamera.ProjectRayNormal(mousePos);
            float bestT = float.MaxValue;
            foreach (var c in _impSculptCaches)
            {
                int triCnt = c.Indices.Length / 3;
                for (int t = 0; t < triCnt; t++)
                {
                    int a = c.Indices[t * 3], b = c.Indices[t * 3 + 1], d = c.Indices[t * 3 + 2];
                    if (CustomWeightPaintEditor.RayTriangle(rayOrig, rayDir, c.CurrentWorldVerts[a], c.CurrentWorldVerts[b], c.CurrentWorldVerts[d], out float hitT) && hitT < bestT)
                    {
                        bestT = hitT;
                        hitCache = c;
                        hitTri = t;
                        hitWorld = rayOrig + rayDir * hitT;
                        Vector3 n = c.CurrentWorldNorms[a] + c.CurrentWorldNorms[b] + c.CurrentWorldNorms[d];
                        hitNorm = n.LengthSquared() > 1e-8f ? n.Normalized() : Vector3.Up;
                    }
                }
            }
            return hitCache != null;
        }

        private static List<int> CollectConnectedSculptTriangles(ImpSculptSurfaceCache c, int seedTri)
        {
            int triCnt = c.Indices.Length / 3;
            var vertToTris = new Dictionary<int, List<int>>();
            for (int t = 0; t < triCnt; t++)
            {
                for (int k = 0; k < 3; k++)
                {
                    int v = c.Indices[t * 3 + k];
                    if (!vertToTris.TryGetValue(v, out var list)) { list = new List<int>(); vertToTris[v] = list; }
                    list.Add(t);
                }
            }
            var visited = new HashSet<int> { seedTri };
            var queue = new Queue<int>();
            queue.Enqueue(seedTri);
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                for (int k = 0; k < 3; k++)
                {
                    if (!vertToTris.TryGetValue(c.Indices[cur * 3 + k], out var nbs)) continue;
                    foreach (int nt in nbs)
                        if (visited.Add(nt)) queue.Enqueue(nt);
                }
            }
            return visited.ToList();
        }

        private void SelectFacesInBrush(ImpSculptSurfaceCache cache, Vector3 hitPt, MeshCutSelectOp op)
        {
            float r = (float)(_sliderImpSculptRadius?.Value ?? 0.10);
            float rSq = r * r;
            var tris = new List<int>();
            int triCnt = cache.Indices.Length / 3;
            Vector3 camPos = _previewCamera.GlobalPosition;
            for (int t = 0; t < triCnt; t++)
            {
                int a = cache.Indices[t * 3], b = cache.Indices[t * 3 + 1], d = cache.Indices[t * 3 + 2];
                Vector3 cW = (cache.CurrentWorldVerts[a] + cache.CurrentWorldVerts[b] + cache.CurrentWorldVerts[d]) / 3f;
                if (cW.DistanceSquaredTo(hitPt) > rSq) continue;
                if (!_faceEditSelectThrough)
                {
                    Vector3 n = (cache.CurrentWorldNorms[a] + cache.CurrentWorldNorms[b] + cache.CurrentWorldNorms[d]).Normalized();
                    if (n.Dot(camPos - cW) <= 0f) continue;
                }
                tris.Add(t);
            }
            if (tris.Count > 0)
            {
                ApplyFaceEditSelectionOps(cache, tris, op);
                RefreshFaceEditOverlay3D();
                SyncImportedSculptViewportHud();
            }
        }

        private void SelectFacesInLassoOrBox(IReadOnlyList<Vector2> poly, Rect2? box, MeshCutSelectOp op)
        {
            if (op == MeshCutSelectOp.Replace) _faceEditSelectedTris.Clear();
            Vector3 camPos = _previewCamera.GlobalPosition;
            foreach (var c in _impSculptCaches)
            {
                var tris = new List<int>();
                int triCnt = c.Indices.Length / 3;
                for (int t = 0; t < triCnt; t++)
                {
                    int a = c.Indices[t * 3], b = c.Indices[t * 3 + 1], d = c.Indices[t * 3 + 2];
                    Vector3 cW = (c.CurrentWorldVerts[a] + c.CurrentWorldVerts[b] + c.CurrentWorldVerts[d]) / 3f;
                    if (_previewCamera.IsPositionBehind(cW)) continue;
                    if (!_faceEditSelectThrough)
                    {
                        Vector3 n = (c.CurrentWorldNorms[a] + c.CurrentWorldNorms[b] + c.CurrentWorldNorms[d]).Normalized();
                        if (n.Dot(camPos - cW) <= 0f) continue;
                    }
                    Vector2 sp = _previewCamera.UnprojectPosition(cW);
                    bool inside = box.HasValue
                        ? box.Value.HasPoint(sp)
                        : PointInPolygon2D(sp, poly);
                    if (inside) tris.Add(t);
                }
                if (tris.Count > 0)
                    ApplyFaceEditSelectionOps(c, tris, op == MeshCutSelectOp.Replace ? MeshCutSelectOp.Add : op);
            }
            RefreshFaceEditOverlay3D();
            SyncImportedSculptViewportHud();
        }

        private static bool PointInPolygon2D(Vector2 p, IReadOnlyList<Vector2> poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                Vector2 pi = poly[i], pj = poly[j];
                if (((pi.Y > p.Y) != (pj.Y > p.Y)) &&
                    (p.X < (pj.X - pi.X) * (p.Y - pi.Y) / (pj.Y - pi.Y + 1e-9f) + pi.X))
                    inside = !inside;
            }
            return inside;
        }
    }
}
