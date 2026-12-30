using Godot;
using System;
using System.Collections.Generic;
using DeadlockPlayground.Materials;
using DeadlockPlayground.Workspace;

namespace DeadlockPlayground.Painter
{
    public partial class SkinLayerManager : Node
    {
        [Signal] public delegate void LayerAddedEventHandler(int index, string name);
        [Signal] public delegate void LayerRemovedEventHandler(int index);
        [Signal] public delegate void LayerSelectedEventHandler(int index);
        [Signal] public delegate void LayersReorderedEventHandler();
        [Signal] public delegate void StackChangedEventHandler();

        public Vector2I CanvasSize { get; private set; } = new Vector2I(2048, 2048);

        public const int BaseTextureLayerIndex = -1;
        private readonly List<SkinLayer> _layers = new();
        private int _activeLayerIndex = 0;
        private int _activeSurfaceIndex = 0;
        private SkinLayer _baseLayer;
        private byte[] _pristineBaseAtlasBuffer;

        public bool IsBaseTextureActive => _activeLayerIndex == BaseTextureLayerIndex;
        public SkinLayer BaseLayer => _baseLayer;
        public bool IsBaseTextureLocked => _baseLayer == null || _baseLayer.IsLocked;
        public bool PreserveBaseAlpha { get; set; } = true;
        public bool EraseBaseAlphaMode { get; set; } = false;
        public bool EnableAlphaTransparency { get; set; } = false;
        public float AlphaCutoutThreshold { get; set; } = 0.5f;
        public bool HasBaseTextureEdits { get; set; } = false;
        public bool HasBaseAlphaEdits { get; set; } = false;
        public byte[] PristineBaseAtlasBuffer => _pristineBaseAtlasBuffer;

        public int ActiveSurfaceIndex => _activeSurfaceIndex;
        public int TargetSurfaceIndex => _activeSurfaceIndex;

        public IReadOnlyList<SkinLayer> Layers => _layers;
        public int ActiveLayerIndex => _activeLayerIndex;
        public SkinLayer ActiveLayer => (_activeLayerIndex == BaseTextureLayerIndex)
            ? _baseLayer
            : ((_activeLayerIndex >= 0 && _activeLayerIndex < _layers.Count) ? _layers[_activeLayerIndex] : null);

        public SubViewport CompositeViewport => ActiveLayer?.CompositeViewport;
        public Control CompositeLayerContainer => ActiveLayer?.DisplayRect;

        private Shader _compositeShader;
        private Shader _dabShader;
        private Shader _heroPainterShader;

        private MeshInstance3D _targetMesh;
        public MeshInstance3D TargetMesh => _targetMesh;
        public HeroMeshHierarchy MeshHierarchy { get; set; }

        public static SkinLayerManager Instance { get; private set; }

        public override void _Ready()
        {
            Instance = this;
            EnsureShadersLoaded();
        }

        private void EnsureShadersLoaded()
        {
            _compositeShader ??= GD.Load<Shader>("res://assets/shaders/painter/layer_composite.gdshader");
            _dabShader ??= GD.Load<Shader>("res://assets/shaders/painter/brush_dab.gdshader");
            _heroPainterShader ??= GD.Load<Shader>("res://assets/shaders/painter/hero_painter_pbr.gdshader");
        }

        public void EnsureBaseLayer()
        {
            EnsureShadersLoaded();
            if (_baseLayer == null)
            {
                _baseLayer = new SkinLayer();
                _baseLayer.Initialize("BASE TEXTURE", CanvasSize, true, _compositeShader, _dabShader, null);
                _baseLayer.SetOpacity(1.0f);
                _baseLayer.SetVisibility(true);
                _baseLayer.SetBlendMode(LayerBlendMode.Normal);
                _baseLayer.IsLocked = true;
            }
            int bufferLen = CanvasSize.X * CanvasSize.Y * 8;
            if (_baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen)
            {
                _baseLayer.GpuData = _baseAtlasBuffer;
                _baseLayer.IsCpuSynced = true;
            }
            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                var baseRidVal = _activeAtlasManager.Get("base_texture_rid");
                if (baseRidVal.VariantType == Variant.Type.Rid)
                {
                    _baseLayer.LayerRid = baseRidVal.AsRid();
                }
            }
        }

        public void SetBaseTextureLocked(bool locked)
        {
            EnsureBaseLayer();
            if (_baseLayer.IsLocked == locked) return;
            _baseLayer.IsLocked = locked;
            if (_currentContext != null) _currentContext.IsBaseTextureLocked = locked;
            NotifyStackChanged();
        }

        public bool ToggleBaseTextureLock()
        {
            EnsureBaseLayer();
            _baseLayer.IsLocked = !_baseLayer.IsLocked;
            if (_currentContext != null) _currentContext.IsBaseTextureLocked = _baseLayer.IsLocked;
            NotifyStackChanged();
            return _baseLayer.IsLocked;
        }

        public void SetPreserveBaseAlpha(bool preserve)
        {
            if (PreserveBaseAlpha == preserve) return;
            PreserveBaseAlpha = preserve;
            if (_currentContext != null) _currentContext.PreserveBaseAlpha = preserve;
            InvalidateOtherLayers();
            UpdateActiveLayerBinding();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            ApplyOverlayParametersToMeshes();
            NotifyStackChanged();
        }

        public void SetLayerAlphaLock(int index, bool locked)
        {
            if (index == BaseTextureLayerIndex)
            {
                EnsureBaseLayer();
                _baseLayer.IsAlphaLocked = locked;
                UpdateActiveLayerBinding();
                NotifyStackChanged();
                return;
            }
            if (index < 0 || index >= _layers.Count) return;
            _layers[index].IsAlphaLocked = locked;
            UpdateActiveLayerBinding();
            NotifyStackChanged();
        }

        public void SetLayerClipToBaseAlpha(int index, bool clip)
        {
            if (index < 0 || index >= _layers.Count) return;
            _layers[index].ClipToBaseAlpha = clip;
            InvalidateOtherLayers();
            UpdateActiveLayerBinding();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            ApplyOverlayParametersToMeshes();
            NotifyStackChanged();
        }

        public void SetEnableAlphaTransparency(bool enable)
        {
            EnableAlphaTransparency = enable;
            if (_currentContext != null) _currentContext.EnableAlphaTransparency = enable;
            Update3DMaterialTransparency(enable);
            ApplyOverlayParametersToMeshes();
            NotifyStackChanged();
        }

        public void Update3DMaterialTransparency(bool enableAlpha)
        {
            void UpdateMeshMat(MeshInstance3D m)
            {
                if (m == null || !GodotObject.IsInstanceValid(m)) return;
                int sCount = m.Mesh != null ? m.Mesh.GetSurfaceCount() : 1;
                for (int s = 0; s < sCount; s++)
                {
                    var mat = m.GetSurfaceOverrideMaterial(s) ?? (m.Mesh != null ? m.Mesh.SurfaceGetMaterial(s) : null) ?? m.MaterialOverride;
                    if (mat is StandardMaterial3D stdMat)
                    {
                        if (enableAlpha && stdMat.Transparency == BaseMaterial3D.TransparencyEnum.Disabled)
                        {
                            stdMat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                            stdMat.AlphaScissorThreshold = AlphaCutoutThreshold;
                        }
                    }
                    else if (mat is ShaderMaterial shMat)
                    {
                        shMat.SetShaderParameter("enable_alpha_cutout", enableAlpha);
                        shMat.SetShaderParameter("alpha_cutout_threshold", AlphaCutoutThreshold);
                    }
                }
                if (m.MaterialOverlay is ShaderMaterial overMat)
                {
                    overMat.SetShaderParameter("enable_alpha_cutout", enableAlpha);
                    overMat.SetShaderParameter("alpha_cutout_threshold", AlphaCutoutThreshold);
                }
            }

            if (_targetMesh != null) UpdateMeshMat(_targetMesh);
            string activeBaseKey = StripChannelSuffix(_activeMaterialKey);
            foreach (var reg in _registeredSubmeshes)
            {
                if (reg != null && GodotObject.IsInstanceValid(reg) &&
                    string.Equals(StripChannelSuffix(GetMaterialKey(reg)), activeBaseKey, StringComparison.OrdinalIgnoreCase))
                {
                    UpdateMeshMat(reg);
                }
            }
        }

        public unsafe bool ImportBaseTextureFromImage(Image importedImg)
        {
            if (importedImg == null || importedImg.IsEmpty()) return false;
            EnsureCpuSynced();
            RecordInitialSnapshot();
            RecordGpuUndoSnapshot(is2DCpuStroke: true);

            Image workImg = (Image)importedImg.Duplicate();
            if (workImg.IsCompressed()) workImg.Decompress();
            if (workImg.HasMipmaps()) workImg.ClearMipmaps();
            if (workImg.GetFormat() != Image.Format.Rgba8) workImg.Convert(Image.Format.Rgba8);

            int w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            if (workImg.GetWidth() != w || workImg.GetHeight() != h)
            {
                workImg.Resize(w, h, Image.Interpolation.Bilinear);
            }

            int bufferLen = w * h * 8;
            if (_baseAtlasBuffer == null || _baseAtlasBuffer.Length != bufferLen)
            {
                _baseAtlasBuffer = new byte[bufferLen];
            }
            if (_pristineBaseAtlasBuffer == null || _pristineBaseAtlasBuffer.Length != bufferLen)
            {
                _pristineBaseAtlasBuffer = new byte[bufferLen];
                Buffer.BlockCopy(_baseAtlasBuffer, 0, _pristineBaseAtlasBuffer, 0, bufferLen);
            }

            byte[] raw = workImg.GetData();
            bool linearize = ActiveTextureChannel is MaterialTextureChannel.Color
                or MaterialTextureChannel.Shadow
                or MaterialTextureChannel.SelfIllum;
            bool detectedTransparency = false;

            fixed (byte* pDst = _baseAtlasBuffer, pSrc = raw)
            {
                Half* hDst = (Half*)pDst;
                for (int i = 0; i < w * h; i++)
                {
                    int off = i * 4;
                    byte bR = pSrc[off];
                    byte bG = pSrc[off + 1];
                    byte bB = pSrc[off + 2];
                    byte bA = pSrc[off + 3];
                    if (bA < 254) detectedTransparency = true;

                    if (linearize)
                    {
                        hDst[off] = (Half)s_srgb8ToLinear[bR];
                        hDst[off + 1] = (Half)s_srgb8ToLinear[bG];
                        hDst[off + 2] = (Half)s_srgb8ToLinear[bB];
                    }
                    else
                    {
                        hDst[off] = (Half)(bR / 255.0f);
                        hDst[off + 1] = (Half)(bG / 255.0f);
                        hDst[off + 2] = (Half)(bB / 255.0f);
                    }
                    hDst[off + 3] = (Half)(bA / 255.0f);
                }
            }

            _hasPopulatedBaseAtlasBuffer = true;
            HasBaseTextureEdits = true;
            HasBaseAlphaEdits = true;
            if (detectedTransparency)
            {
                EnableAlphaTransparency = true;
                Update3DMaterialTransparency(true);
            }

            EnsureBaseLayer();
            if (_baseLayer != null)
            {
                _baseLayer.GpuData = _baseAtlasBuffer;
                _baseLayer.IsCpuSynced = true;
            }
            if (_currentContext != null)
            {
                _currentContext.BaseAtlasBuffer = _baseAtlasBuffer;
                _currentContext.PristineBaseAtlasBuffer = _pristineBaseAtlasBuffer;
                _currentContext.HasBaseTextureEdits = true;
                _currentContext.HasBaseAlphaEdits = true;
                _currentContext.EnableAlphaTransparency = EnableAlphaTransparency;
                _currentContext.HasPaintStrokes = true;
            }

            SyncBaseTextureToGpu();
            InvalidateOtherLayers();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            ApplyOverlayParametersToMeshes();
            RecordUndoSnapshot(BaseTextureLayerIndex);

            if (!string.IsNullOrEmpty(_activeMaterialKey) && MeshHierarchy != null)
            {
                MeshHierarchy.MarkMaterialDirty(_activeMaterialKey, this);
            }
            NotifyStackChanged();
            return true;
        }

       private bool TryFindMaterialContext(string matKey, out MaterialPaintingContext foundCtx)
        {
            foundCtx = null;
            if (string.IsNullOrEmpty(matKey)) return false;
            if (_materialContexts.TryGetValue(matKey, out foundCtx) && foundCtx != null)
                return true;

            string reqSuffix = ExtractChannelSuffix(matKey);
            foreach (var kvp in _materialContexts)
            {
                if (kvp.Value == null) continue;
                if (!AreMaterialKeysEquivalent(kvp.Key, matKey)) continue;
                string ctxSuffix = ExtractChannelSuffix(kvp.Key);
                if (!string.Equals(reqSuffix, ctxSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                foundCtx = kvp.Value;
                return true;
            }
            return false;
        }

        public unsafe Image ExportBaseTextureToImage(string matKey = null)
        {
            EnsureCpuSynced();
            int w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            byte[] srcBuffer = _baseAtlasBuffer;

            bool isCurrentActive = string.IsNullOrEmpty(matKey) ||
                string.Equals(matKey, _activeMaterialKey, StringComparison.OrdinalIgnoreCase) ||
                (ActiveTextureChannel == MaterialTextureChannel.Color && AreMaterialKeysEquivalent(matKey, _activeMaterialKey));

            if (!isCurrentActive && TryFindMaterialContext(matKey, out var ctx) && ctx?.BaseAtlasBuffer != null)
            {
                srcBuffer = ctx.BaseAtlasBuffer;
                if (ctx.CanvasSize.X > 0) w = ctx.CanvasSize.X;
                if (ctx.CanvasSize.Y > 0) h = ctx.CanvasSize.Y;
            }

            if (srcBuffer == null || srcBuffer.Length != w * h * 8)
            {
                RebuildBaseAtlasBuffer(MaterialTextureChannel.Color);
                srcBuffer = _baseAtlasBuffer;
            }
            if (srcBuffer == null || srcBuffer.Length != w * h * 8) return null;

            byte[] outBytes = new byte[w * h * 4];
            bool convSrgb = ActiveTextureChannel is MaterialTextureChannel.Color
                or MaterialTextureChannel.Shadow
                or MaterialTextureChannel.SelfIllum;

            fixed (byte* pSrc = srcBuffer, pDst = outBytes)
            {
                Half* hSrc = (Half*)pSrc;
                for (int i = 0; i < w * h; i++)
                {
                    int off = i * 4;
                    float lr = (float)hSrc[off];
                    float lg = (float)hSrc[off + 1];
                    float lb = (float)hSrc[off + 2];
                    float la = Mathf.Clamp((float)hSrc[off + 3], 0.0f, 1.0f);

                    if (convSrgb)
                    {
                        Color srgb = new Color(lr, lg, lb, la).LinearToSrgb();
                        pDst[off] = (byte)Mathf.Clamp(Mathf.RoundToInt(srgb.R * 255.0f), 0, 255);
                        pDst[off + 1] = (byte)Mathf.Clamp(Mathf.RoundToInt(srgb.G * 255.0f), 0, 255);
                        pDst[off + 2] = (byte)Mathf.Clamp(Mathf.RoundToInt(srgb.B * 255.0f), 0, 255);
                    }
                    else
                    {
                        pDst[off] = (byte)Mathf.Clamp(Mathf.RoundToInt(lr * 255.0f), 0, 255);
                        pDst[off + 1] = (byte)Mathf.Clamp(Mathf.RoundToInt(lg * 255.0f), 0, 255);
                        pDst[off + 2] = (byte)Mathf.Clamp(Mathf.RoundToInt(lb * 255.0f), 0, 255);
                    }
                    pDst[off + 3] = (byte)Mathf.Clamp(Mathf.RoundToInt(la * 255.0f), 0, 255);
                }
            }

            return Image.CreateFromData(w, h, false, Image.Format.Rgba8, outBytes);
        }
        public bool HasEditedAlphaForMaterial(string matKey = null)
        {
            if (string.IsNullOrEmpty(matKey)) matKey = _activeMaterialKey;
            if (!string.IsNullOrEmpty(matKey) && string.Equals(matKey, _activeMaterialKey, StringComparison.OrdinalIgnoreCase))
            {
                if (HasBaseAlphaEdits || EnableAlphaTransparency || !PreserveBaseAlpha) return true;
            }
            if (!string.IsNullOrEmpty(matKey) && _materialContexts.TryGetValue(matKey, out var ctx) && ctx != null)
            {
                if (ctx.HasBaseAlphaEdits || ctx.EnableAlphaTransparency || !ctx.PreserveBaseAlpha) return true;
            }
            foreach (var kvp in _materialContexts)
            {
                if (kvp.Value != null && AreMaterialKeysEquivalent(kvp.Key, matKey))
                {
                    if (kvp.Value.HasBaseAlphaEdits || kvp.Value.EnableAlphaTransparency || !kvp.Value.PreserveBaseAlpha) return true;
                }
            }
            return false;
        }

        public bool HasEditedBaseTextureForMaterial(string matKey = null)
        {
            if (string.IsNullOrEmpty(matKey)) matKey = _activeMaterialKey;
            if (!string.IsNullOrEmpty(matKey) && string.Equals(matKey, _activeMaterialKey, StringComparison.OrdinalIgnoreCase))
            {
                if (HasBaseTextureEdits || HasBaseAlphaEdits) return true;
            }
            if (!string.IsNullOrEmpty(matKey) && _materialContexts.TryGetValue(matKey, out var ctx) && ctx != null)
            {
                if (ctx.HasBaseTextureEdits || ctx.HasBaseAlphaEdits) return true;
            }
            foreach (var kvp in _materialContexts)
            {
                if (kvp.Value != null && AreMaterialKeysEquivalent(kvp.Key, matKey))
                {
                    if (kvp.Value.HasBaseTextureEdits || kvp.Value.HasBaseAlphaEdits) return true;
                }
            }
            return false;
        }

        public void SyncBaseTextureToGpu()
        {
            if (_baseAtlasBuffer == null) return;
            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null) return;

            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                var baseRidVal = _activeAtlasManager.Get("base_texture_rid");
                if (baseRidVal.VariantType == Variant.Type.Rid)
                {
                    Rid baseRid = baseRidVal.AsRid();
                    if (baseRid.IsValid && rd.TextureIsValid(baseRid))
                    {
                        rd.TextureUpdate(baseRid, 0, _baseAtlasBuffer);
                    }
                }
            }
            else if (_standaloneBaseTexture != null && _standaloneCompositeTexture != null)
            {
                UpdateStandaloneComposite();
            }
        }

        public void SelectBaseTexture()
        {
            EnsureCpuSynced();

            _activeLayerIndex = BaseTextureLayerIndex;
            EnsureBaseLayer();
            InvalidateOtherLayers();
            UpdateActiveLayerBinding();
            RecompositeGpuLayers();
            ApplyOverlayParametersToMeshes();
            NotifyLayerSelected(BaseTextureLayerIndex);
        }

        public Texture2D GetActivePristineVanillaTexture()
        {
            if (_standaloneBaseTexture != null)
            {
                if (!string.IsNullOrEmpty(_activeMaterialKey) && _activeMaterialKey.StartsWith("particle:", StringComparison.OrdinalIgnoreCase))
                {
                    string rawPath = _activeMaterialKey.Substring("particle:".Length);
                    var pStage = GetTree()?.Root?.FindChild("ParticleStage3D", true, false) as DeadlockPlayground.Particles.ParticleStage3D;
                    var origTex = pStage?.GetVanillaTexture(rawPath);
                    if (origTex != null) return origTex;
                }
                return _standaloneBaseTexture;
            }

            if (ActiveTextureChannel != MaterialTextureChannel.Color)
            {
                var chEntry = GetActiveChannelSet()?.GetChannel(ActiveTextureChannel);
                if (chEntry?.Texture != null && GodotObject.IsInstanceValid(chEntry.Texture))
                {
                    return chEntry.Texture;
                }
            }

            if (_targetMesh != null && GodotObject.IsInstanceValid(_targetMesh))
            {
                int sCount = _targetMesh.Mesh != null ? _targetMesh.Mesh.GetSurfaceCount() : 1;
                for (int s = 0; s < sCount; s++)
                {
                    var origMat = HeroMeshHierarchy.GetAuthenticMaterial(_targetMesh, s)
                               ?? _targetMesh.GetSurfaceOverrideMaterial(s)
                               ?? (_targetMesh.Mesh != null ? _targetMesh.Mesh.SurfaceGetMaterial(s) : null)
                               ?? _targetMesh.MaterialOverride;
                    if (origMat != null)
                    {
                        var tex = ExtractBaseTexture(origMat);
                        if (tex != null) return tex;
                    }
                }

                var smMat = _targetMesh.MaterialOverlay as ShaderMaterial;
                if (smMat != null)
                {
                    var gColor = smMat.GetShaderParameter("g_tColor");
                    if (gColor.VariantType == Variant.Type.Object && gColor.AsGodotObject() is Texture2D gt)
                        return gt;
                }
            }

            return null;
        }

        public void ResetBaseTexture()
        {
            EnsureCpuSynced();
            RecordInitialSnapshot();
            RecordGpuUndoSnapshot(is2DCpuStroke: true);

            int w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            int bufferLen = w * h * 8;

            if (_pristineBaseAtlasBuffer != null && _pristineBaseAtlasBuffer.Length == bufferLen)
            {
                _baseAtlasBuffer = (byte[])_pristineBaseAtlasBuffer.Clone();
            }
            else
            {
                Texture2D vanillaTex = GetActivePristineVanillaTexture();
                if (vanillaTex != null)
                {
                    bool linearize = ActiveTextureChannel is MaterialTextureChannel.Color
                        or MaterialTextureChannel.Shadow
                        or MaterialTextureChannel.SelfIllum;
                    _baseAtlasBuffer = ExtractTextureToLinearHalfBuffer(vanillaTex, w, h, linearize);
                    _pristineBaseAtlasBuffer = (byte[])_baseAtlasBuffer.Clone();
                }
                else
                {
                    _baseAtlasBuffer = new byte[bufferLen];
                    unsafe
                    {
                        fixed (byte* p = _baseAtlasBuffer)
                        {
                            Half* hBase = (Half*)p;
                            Half one = (Half)1.0f;
                            for (int i = 0; i < bufferLen / 2; i++) hBase[i] = one;
                        }
                    }
                    _pristineBaseAtlasBuffer = (byte[])_baseAtlasBuffer.Clone();
                }
            }

            _hasPopulatedBaseAtlasBuffer = true;
            HasBaseTextureEdits = false;
            HasBaseAlphaEdits = false;
            EnableAlphaTransparency = false;
            if (_currentContext != null)
            {
                _currentContext.BaseAtlasBuffer = _baseAtlasBuffer;
                _currentContext.PristineBaseAtlasBuffer = _pristineBaseAtlasBuffer;
                _currentContext.HasBaseTextureEdits = false;
                _currentContext.HasBaseAlphaEdits = false;
                _currentContext.EnableAlphaTransparency = false;
            }
            EnsureBaseLayer();
            if (_baseLayer != null)
            {
                _baseLayer.GpuData = _baseAtlasBuffer;
                _baseLayer.IsCpuSynced = true;
            }

            SyncBaseTextureToGpu();
            InvalidateOtherLayers();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            ApplyOverlayParametersToMeshes();

            if (!string.IsNullOrEmpty(_activeMaterialKey) && MeshHierarchy != null)
            {
                MeshHierarchy.MarkMaterialDirty(_activeMaterialKey, this);
            }

            NotifyStackChanged();
            NotifyLayerSelected(_activeLayerIndex);
            GD.Print("[SkinLayerManager] Reset Base Texture to pristine vanilla texture.");
        }

        public bool IsLayerRegionEmpty(SkinLayer layer, byte[] selectionMask, int maskW, int maskH)
        {
            if (layer == null || layer.GpuData == null || layer.GpuData.Length == 0) return true;
            int w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            bool hasSelection = selectionMask != null && maskW > 0 && maskH > 0;

            unsafe
            {
                fixed (byte* pLayer = layer.GpuData)
                {
                    Half* hLayer = (Half*)pLayer;
                    for (int y = 0; y < h; y++)
                    {
                        for (int x = 0; x < w; x++)
                        {
                            int pixelIdx = y * w + x;
                            if (hasSelection)
                            {
                                int mx = (int)((long)x * maskW / w);
                                int my = (int)((long)y * maskH / h);
                                int mIdx = my * maskW + mx;
                                if (mIdx < 0 || mIdx >= selectionMask.Length || selectionMask[mIdx] < 128)
                                    continue;
                            }
                            float a = (float)hLayer[pixelIdx * 4 + 3];
                            if (a > 0.005f)
                            {
                                return false;
                            }
                        }
                    }
                }
            }
            return true;
        }

        public byte[] SampleVisibleCompositeUnderneath(int targetLayerIndex)
        {
            int w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            int bufferLen = w * h * 8;

            if (_baseAtlasBuffer == null || _baseAtlasBuffer.Length != bufferLen)
            {
                RebuildBaseAtlasBuffer();
            }

            byte[] composite = new byte[bufferLen];
            if (_baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen)
            {
                Buffer.BlockCopy(_baseAtlasBuffer, 0, composite, 0, bufferLen);
            }
            else
            {
                unsafe
                {
                    fixed (byte* p = composite)
                    {
                        Half* hComp = (Half*)p;
                        Half one = (Half)1.0f;
                        for (int i = 0; i < bufferLen / 2; i++) hComp[i] = one;
                    }
                }
            }

            int maxIdx = targetLayerIndex >= 0 ? Math.Min(targetLayerIndex, _layers.Count) : 0;
            for (int i = 0; i < maxIdx; i++)
            {
                var l = _layers[i];
                if (l != null && l.IsVisible && l.GpuData != null && l.GpuData.Length == bufferLen)
                {
                    BlendLayerBuffer(composite, l.GpuData, l.Opacity, l.BlendMode, _baseAtlasBuffer, PreserveBaseAlpha || l.ClipToBaseAlpha);
                }
            }

            return composite;
        }

        public byte[] SampleVisibleComposite(bool includeUpperLayers = true)
        {
            EnsureCpuSynced();
            int maxIdx = includeUpperLayers ? _layers.Count : (_activeLayerIndex >= 0 ? _activeLayerIndex : 0);
            return SampleVisibleCompositeUnderneath(maxIdx);
        }

        // Per-material atlas managers: meshes sharing identical materials share a single full-resolution OverlayAtlasManager.
        private readonly Dictionary<string, Node> _perMaterialAtlasManagers = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<MeshInstance3D, string> _meshToMaterialKey = new();
        private readonly List<string> _atlasLruKeys = new();
        private const int MaxActiveAtlasManagers = 6;
        private readonly Dictionary<string, (bool[] Mask, Rect2I Bounds)> _submeshUvMaskCache = new();

        private static readonly float[] s_srgb8ToLinear = new float[256];

        static SkinLayerManager()
        {
            for (int i = 0; i < 256; i++)
            {
                float s = i / 255.0f;
                s_srgb8ToLinear[i] = (s <= 0.04045f) ? (s / 12.92f) : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
            }
        }

        private class MaterialPaintingContext
        {
            public string MaterialKey;
            public Vector2I CanvasSize;
            public List<SkinLayer> Layers = new();
            public int ActiveLayerIndex = 0;
            public List<LayerPaintSnapshot> UndoStack = new();
            public List<LayerPaintSnapshot> RedoStack = new();
            public byte[] BaseAtlasBuffer;
            public byte[] PristineBaseAtlasBuffer;
            public bool HasBaseTextureEdits = false;
            public bool HasBaseAlphaEdits = false;
            public bool PreserveBaseAlpha = true;
            public bool EnableAlphaTransparency = false;
            public bool IsBaseTextureLocked = true;
            public ImageTexture BakedEditedBaseTexture;
            public ImageTexture BakedColorOverrideTexture;
            public Texture2D BakedCompositeTexture;
            public bool HasPaintStrokes = false;

            public bool HasAnyPaint()
            {
                if (HasPaintStrokes || HasBaseTextureEdits || HasBaseAlphaEdits) return true;
                if (Layers == null || Layers.Count == 0) return false;
                foreach (var l in Layers)
                {
                    if (l != null && !l.IsBlank()) return true;
                }
                return false;
            }
        }

        private readonly Dictionary<string, MaterialPaintingContext> _materialContexts = new(StringComparer.OrdinalIgnoreCase);
        private MaterialPaintingContext _currentContext;

        private string _activeMaterialKey;
        public string ActiveMaterialKey => _activeMaterialKey;

        // The atlas manager for the currently active paint target (null if no target selected).
        private Node _activeAtlasManager;
        private bool _isStandaloneTextureMode = false;
        private Texture2D _standaloneBaseTexture;
        private ImageTexture _standaloneCompositeTexture;
        /// <summary>Returns the OverlayAtlasManager for the currently selected paint target submesh.</summary>
        public Node AtlasManager => _activeAtlasManager;
        public Node ActiveAtlasManager => _activeAtlasManager;
        public bool IsStandaloneTextureMode => _isStandaloneTextureMode;

        private Node3D _currentHero;
        public Node3D CurrentHero => _currentHero;
        private byte[] _compositeBuffer;
        private byte[] _otherLayersBuffer;
        private byte[] _aboveLayersBuffer;
        private bool _otherLayersDirty = true;

        public void InvalidateOtherLayers() => _otherLayersDirty = true;

        public void SetActiveContextHasPaintStrokes(bool hasPaint = true)
        {
            if (_currentContext != null)
            {
                _currentContext.HasPaintStrokes = hasPaint;
            }
            if (!string.IsNullOrEmpty(_activeMaterialKey) && _materialContexts.TryGetValue(_activeMaterialKey, out var ctx))
            {
                ctx.HasPaintStrokes = hasPaint;
            }
            if (hasPaint && ActiveTextureChannel != MaterialTextureChannel.Color)
            {
                OnMultiChannelPaintCommitted();
            }
        }

        internal static string ExtractMaterialStem(string key)
        {
            string baseKey = StripChannelSuffix(key);
            if (string.IsNullOrEmpty(baseKey)) return string.Empty;
            string norm = baseKey.Replace('\\', '/').Trim().ToLowerInvariant();
            if (norm.StartsWith("particle:", StringComparison.Ordinal))
            {
                norm = norm.Substring("particle:".Length);
            }
            int slash = norm.LastIndexOf('/');
            string file = slash >= 0 ? norm.Substring(slash + 1) : norm;
            if (file.EndsWith(".vmat_c", StringComparison.Ordinal)) file = file[..^7];
            else if (file.EndsWith(".vmat", StringComparison.Ordinal)) file = file[..^5];
            return file;
        }

        internal static bool AreMaterialKeysEquivalent(string keyA, string keyB)
        {
            string a = StripChannelSuffix(keyA)?.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
            string b = StripChannelSuffix(keyB)?.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            if (string.Equals(a, b, StringComparison.Ordinal)) return true;

            static string StripVmatExt(string s)
            {
                if (s.EndsWith(".vmat_c", StringComparison.Ordinal)) return s[..^7];
                if (s.EndsWith(".vmat", StringComparison.Ordinal)) return s[..^5];
                return s;
            }

            string aNoExt = StripVmatExt(a);
            string bNoExt = StripVmatExt(b);
            if (string.Equals(aNoExt, bNoExt, StringComparison.Ordinal)) return true;

            // If BOTH keys carry explicit directory paths (common on modded heroes with custom folders
            // like materials/mod/head/diffuse.vmat_c vs materials/mod/body/diffuse.vmat_c), never merge by bare stem.
            if (aNoExt.Contains('/') && bNoExt.Contains('/')) return false;

            string stemA = ExtractMaterialStem(aNoExt);
            string stemB = ExtractMaterialStem(bNoExt);
            return !string.IsNullOrEmpty(stemA) && string.Equals(stemA, stemB, StringComparison.Ordinal);
        }

        public bool HasPaintStrokes(string matKey = null)
        {
            if (string.IsNullOrEmpty(matKey)) matKey = _activeMaterialKey;
            if (!string.IsNullOrEmpty(matKey) && _materialContexts.TryGetValue(matKey, out var ctx) && ctx != null)
            {
                return ctx.HasPaintStrokes;
            }
            if (_currentContext != null && !string.IsNullOrEmpty(_activeMaterialKey) && string.Equals(matKey, _activeMaterialKey, StringComparison.OrdinalIgnoreCase))
            {
                return _currentContext.HasPaintStrokes;
            }
            string reqSuffix = ExtractChannelSuffix(matKey);
            if (_currentContext != null && string.IsNullOrEmpty(reqSuffix) && string.IsNullOrEmpty(ExtractChannelSuffix(_activeMaterialKey))
                && AreMaterialKeysEquivalent(_activeMaterialKey, matKey))
            {
                if (_currentContext.HasPaintStrokes) return true;
            }
            foreach (var kvp in _materialContexts)
            {
                if (kvp.Value == null) continue;
                if (!AreMaterialKeysEquivalent(kvp.Key, matKey)) continue;
                string ctxSuffix = ExtractChannelSuffix(kvp.Key);
                if (!string.IsNullOrEmpty(reqSuffix) && !string.Equals(reqSuffix, ctxSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrEmpty(reqSuffix) && !string.IsNullOrEmpty(ctxSuffix)) continue;
                if (kvp.Value.HasPaintStrokes) return true;
            }
            return false;
        }

        public bool HasAnyPaint(string matKey = null)
        {
            if (string.IsNullOrEmpty(matKey)) matKey = _activeMaterialKey;

            if (!string.IsNullOrEmpty(matKey) && _materialContexts.TryGetValue(matKey, out var ctx) && ctx != null)
            {
                return ctx.HasPaintStrokes;
            }

            if (_currentContext != null && !string.IsNullOrEmpty(_activeMaterialKey) &&
                string.Equals(matKey, _activeMaterialKey, StringComparison.OrdinalIgnoreCase))
            {
                return _currentContext.HasPaintStrokes;
            }

            return false;
        }

       private struct FastUndoStep
        {
            public int LayerIndex;
            public Rid GpuRid;       // Usado en 3D (VRAM-to-VRAM 0.01ms)
            public byte[] CpuBytes;  // Usado en 2D / Partículas
            public int Width;
            public int Height;
        }

        private readonly List<FastUndoStep> _fastUndoStack = new();
        private readonly List<FastUndoStep> _fastRedoStack = new();
        private const int MaxFastUndoSteps = 8;

        private void ClearFastUndoRedo()
        {
            var rd = RenderingServer.GetRenderingDevice();
            if (rd != null)
            {
                foreach (var s in _fastUndoStack)
                    if (s.GpuRid.IsValid && rd.TextureIsValid(s.GpuRid)) rd.FreeRid(s.GpuRid);
                foreach (var s in _fastRedoStack)
                    if (s.GpuRid.IsValid && rd.TextureIsValid(s.GpuRid)) rd.FreeRid(s.GpuRid);
            }
            _fastUndoStack.Clear();
            _fastRedoStack.Clear();
        }

        public void RecordGpuUndoSnapshot(bool is2DCpuStroke = false)
        {
            var rd = RenderingServer.GetRenderingDevice();
            var layer = ActiveLayer;
            if (layer == null) return;

            // Clear redo stack on new action
            if (rd != null)
            {
                foreach (var r in _fastRedoStack)
                    if (r.GpuRid.IsValid && rd.TextureIsValid(r.GpuRid)) rd.FreeRid(r.GpuRid);
            }
            _fastRedoStack.Clear();

            int atlasW = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int atlasH = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                var amW = _activeAtlasManager.Get("atlas_width");
                var amH = _activeAtlasManager.Get("atlas_height");
                if (amW.VariantType == Variant.Type.Int && amW.AsInt32() > 0) atlasW = amW.AsInt32();
                if (amH.VariantType == Variant.Type.Int && amH.AsInt32() > 0) atlasH = amH.AsInt32();
            }

            if (_fastUndoStack.Count >= MaxFastUndoSteps)
            {
                var oldest = _fastUndoStack[0];
                _fastUndoStack.RemoveAt(0);
                if (rd != null && oldest.GpuRid.IsValid && rd.TextureIsValid(oldest.GpuRid))
                    rd.FreeRid(oldest.GpuRid);
            }

            // En modo Partícula (Standalone) o trazo 2D donde GpuData ya está en CPU: guardamos copia rápida del buffer CPU
            if (IsStandaloneTextureMode || is2DCpuStroke)
            {
                int bufLen = atlasW * atlasH * 8;
                if (layer.GpuData != null && layer.GpuData.Length == bufLen)
                {
                    byte[] copy = new byte[bufLen];
                    Buffer.BlockCopy(layer.GpuData, 0, copy, 0, bufLen);
                    _fastUndoStack.Add(new FastUndoStep
                    {
                        LayerIndex = _activeLayerIndex,
                        CpuBytes = copy,
                        Width = atlasW,
                        Height = atlasH
                    });
                    return;
                }
            }

            // En modo 3D: copia pura GPU-a-GPU en 0.01ms sin descargar nada a CPU
            if (rd != null && layer.LayerRid.IsValid && rd.TextureIsValid(layer.LayerRid))
            {
                Rid snapRid = CreateLayerGpuTexture(atlasW, atlasH, null);
                if (snapRid.IsValid && rd.TextureIsValid(snapRid))
                {
                    rd.TextureCopy(layer.LayerRid, snapRid, Vector3.Zero, Vector3.Zero, new Vector3(atlasW, atlasH, 1), 0, 0, 0, 0);
                    _fastUndoStack.Add(new FastUndoStep
                    {
                        LayerIndex = _activeLayerIndex,
                        GpuRid = snapRid,
                        Width = atlasW,
                        Height = atlasH
                    });
                }
            }
        }

        public bool TryGpuUndo()
        {
            if (_fastUndoStack.Count == 0) return false;
            var rd = RenderingServer.GetRenderingDevice();
            var step = _fastUndoStack[^1];
            if (step.LayerIndex != BaseTextureLayerIndex && (step.LayerIndex < 0 || step.LayerIndex >= _layers.Count)) return false;

            _fastUndoStack.RemoveAt(_fastUndoStack.Count - 1);
            var layer = (step.LayerIndex == BaseTextureLayerIndex) ? _baseLayer : _layers[step.LayerIndex];
            if (layer == null) return false;
            int bufLen = step.Width * step.Height * 8;

            // Guardar el estado actual en _fastRedoStack antes de restaurar
            if (step.CpuBytes != null)
            {
                if (layer.GpuData != null && layer.GpuData.Length == bufLen)
                {
                    byte[] redoCopy = new byte[bufLen];
                    Buffer.BlockCopy(layer.GpuData, 0, redoCopy, 0, bufLen);
                    _fastRedoStack.Add(new FastUndoStep
                    {
                        LayerIndex = step.LayerIndex,
                        CpuBytes = redoCopy,
                        Width = step.Width,
                        Height = step.Height
                    });
                }

                layer.GpuData = step.CpuBytes;
                layer.IsCpuSynced = true;
                if (step.LayerIndex == BaseTextureLayerIndex)
                {
                    _baseAtlasBuffer = step.CpuBytes;
                    _hasPopulatedBaseAtlasBuffer = true;
                    SyncBaseTextureToGpu();
                }
                else if (rd != null && layer.LayerRid.IsValid && rd.TextureIsValid(layer.LayerRid))
                {
                    rd.TextureUpdate(layer.LayerRid, 0, layer.GpuData);
                }
            }
            else if (rd != null && step.GpuRid.IsValid && rd.TextureIsValid(step.GpuRid) && layer.LayerRid.IsValid && rd.TextureIsValid(layer.LayerRid))
            {
                Rid redoRid = CreateLayerGpuTexture(step.Width, step.Height, null);
                if (redoRid.IsValid && rd.TextureIsValid(redoRid))
                {
                    rd.TextureCopy(layer.LayerRid, redoRid, Vector3.Zero, Vector3.Zero, new Vector3(step.Width, step.Height, 1), 0, 0, 0, 0);
                    _fastRedoStack.Add(new FastUndoStep
                    {
                        LayerIndex = step.LayerIndex,
                        GpuRid = redoRid,
                        Width = step.Width,
                        Height = step.Height
                    });
                }

                rd.TextureCopy(step.GpuRid, layer.LayerRid, Vector3.Zero, Vector3.Zero, new Vector3(step.Width, step.Height, 1), 0, 0, 0, 0);
                rd.FreeRid(step.GpuRid);
                layer.IsCpuSynced = false;
                if (IsStandaloneTextureMode || (_layers.Count > 1))
                {
                    layer.GpuData = rd.TextureGetData(layer.LayerRid, 0);
                    layer.IsCpuSynced = true;
                }
            }

            _activeLayerIndex = step.LayerIndex;
            InvalidateOtherLayers();
            UpdateActiveLayerBinding();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            ApplyOverlayParametersToMeshes();
            NotifyLayerSelected(_activeLayerIndex);
            return true;
        }

        public bool TryGpuRedo()
        {
            if (_fastRedoStack.Count == 0) return false;
            var rd = RenderingServer.GetRenderingDevice();
            var step = _fastRedoStack[^1];
            if (step.LayerIndex != BaseTextureLayerIndex && (step.LayerIndex < 0 || step.LayerIndex >= _layers.Count)) return false;

            _fastRedoStack.RemoveAt(_fastRedoStack.Count - 1);
            var layer = (step.LayerIndex == BaseTextureLayerIndex) ? _baseLayer : _layers[step.LayerIndex];
            if (layer == null) return false;
            int bufLen = step.Width * step.Height * 8;

            if (step.CpuBytes != null)
            {
                if (layer.GpuData != null && layer.GpuData.Length == bufLen)
                {
                    byte[] undoCopy = new byte[bufLen];
                    Buffer.BlockCopy(layer.GpuData, 0, undoCopy, 0, bufLen);
                    _fastUndoStack.Add(new FastUndoStep
                    {
                        LayerIndex = step.LayerIndex,
                        CpuBytes = undoCopy,
                        Width = step.Width,
                        Height = step.Height
                    });
                }

                layer.GpuData = step.CpuBytes;
                layer.IsCpuSynced = true;
                if (step.LayerIndex == BaseTextureLayerIndex)
                {
                    _baseAtlasBuffer = step.CpuBytes;
                    _hasPopulatedBaseAtlasBuffer = true;
                    SyncBaseTextureToGpu();
                }
                else if (rd != null && layer.LayerRid.IsValid && rd.TextureIsValid(layer.LayerRid))
                {
                    rd.TextureUpdate(layer.LayerRid, 0, layer.GpuData);
                }
            }
            else if (rd != null && step.GpuRid.IsValid && rd.TextureIsValid(step.GpuRid) && layer.LayerRid.IsValid && rd.TextureIsValid(layer.LayerRid))
            {
                Rid undoRid = CreateLayerGpuTexture(step.Width, step.Height, null);
                if (undoRid.IsValid && rd.TextureIsValid(undoRid))
                {
                    rd.TextureCopy(layer.LayerRid, undoRid, Vector3.Zero, Vector3.Zero, new Vector3(step.Width, step.Height, 1), 0, 0, 0, 0);
                    _fastUndoStack.Add(new FastUndoStep
                    {
                        LayerIndex = step.LayerIndex,
                        GpuRid = undoRid,
                        Width = step.Width,
                        Height = step.Height
                    });
                }

                rd.TextureCopy(step.GpuRid, layer.LayerRid, Vector3.Zero, Vector3.Zero, new Vector3(step.Width, step.Height, 1), 0, 0, 0, 0);
                rd.FreeRid(step.GpuRid);
                layer.IsCpuSynced = false;
                if (IsStandaloneTextureMode || (_layers.Count > 1))
                {
                    layer.GpuData = rd.TextureGetData(layer.LayerRid, 0);
                    layer.IsCpuSynced = true;
                }
            }

            _activeLayerIndex = step.LayerIndex;
            InvalidateOtherLayers();
            UpdateActiveLayerBinding();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            ApplyOverlayParametersToMeshes();
            NotifyLayerSelected(_activeLayerIndex);
            return true;
        }

        public void EnsureCpuSynced()
        {
            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null) return;
            if (_baseLayer != null && !_baseLayer.IsCpuSynced)
            {
                Rid baseRid = _baseLayer.LayerRid;
                if ((!baseRid.IsValid || !rd.TextureIsValid(baseRid)) && _activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
                {
                    var baseRidVal = _activeAtlasManager.Get("base_texture_rid");
                    if (baseRidVal.VariantType == Variant.Type.Rid)
                    {
                        baseRid = baseRidVal.AsRid();
                        _baseLayer.LayerRid = baseRid;
                    }
                }
                if (baseRid.IsValid && rd.TextureIsValid(baseRid))
                {
                    byte[] baseData = rd.TextureGetData(baseRid, 0);
                    if (baseData != null && baseData.Length > 0)
                    {
                        _baseLayer.GpuData = baseData;
                        _baseAtlasBuffer = baseData;
                        _hasPopulatedBaseAtlasBuffer = true;
                        HasBaseTextureEdits = true;
                        if (_currentContext != null)
                        {
                            _currentContext.BaseAtlasBuffer = _baseAtlasBuffer;
                            _currentContext.HasBaseTextureEdits = true;
                        }
                    }
                }
                _baseLayer.IsCpuSynced = true;
            }
            foreach (var layer in _layers)
            {
                if (!layer.IsCpuSynced && layer.LayerRid.IsValid && rd.TextureIsValid(layer.LayerRid))
                {
                    layer.GpuData = rd.TextureGetData(layer.LayerRid, 0);
                    layer.IsCpuSynced = true;
                }
            }
        }

        public Rid CreateLayerGpuTexture(int width, int height, byte[] initialData = null)
        {
            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null) return new Rid();

            var fmt = new RDTextureFormat
            {
                Format = RenderingDevice.DataFormat.R16G16B16A16Sfloat,
                Width = (uint)width,
                Height = (uint)height,
                UsageBits = RenderingDevice.TextureUsageBits.StorageBit |
                            RenderingDevice.TextureUsageBits.SamplingBit |
                            RenderingDevice.TextureUsageBits.CanUpdateBit |
                            RenderingDevice.TextureUsageBits.CanCopyFromBit |
                            RenderingDevice.TextureUsageBits.CanCopyToBit
            };
            var view = new RDTextureView();
            if (initialData != null && initialData.Length == width * height * 8)
            {
                return rd.TextureCreate(fmt, view, new Godot.Collections.Array<byte[]> { initialData });
            }

            var rid = rd.TextureCreate(fmt, view);
            if (rid.IsValid)
            {
                rd.TextureClear(rid, new Color(0, 0, 0, 0), 0, 1, 0, 1);
            }
            return rid;
        }

        private void TestTextureCopy(Rid a, Rid b)
        {
            var rd = RenderingServer.GetRenderingDevice();
            rd?.TextureCopy(a, b, Vector3.Zero, Vector3.Zero, new Vector3(100, 100, 1), 0, 0, 0, 0);
        }

        /// <summary>
        /// Resolves a unique material identifier for <paramref name="mesh"/> so all submeshes
        /// sharing the same material (e.g. ammo clips, bullets, weapon props) reuse a single atlas.
        /// </summary>
        public static string ResolveMaterialKey(MeshInstance3D mesh, int surfaceIndex = 0, HeroMeshHierarchy hierarchy = null)
        {
            if (mesh == null || !GodotObject.IsInstanceValid(mesh) || !HeroMeshHierarchy.IsAuthenticHeroMesh(mesh)) return string.Empty;

            // 1. Check if HeroMeshHierarchy already tagged OriginalVmatPath metadata
            if (mesh.HasMeta("OriginalVmatPath"))
            {
                string vmat = mesh.GetMeta("OriginalVmatPath").AsString();
                if (!string.IsNullOrWhiteSpace(vmat)) return vmat.ToLowerInvariant().Trim();
            }

            // 2. Check HeroMeshHierarchy submesh metadata
            if (hierarchy != null && hierarchy.Submeshes != null)
            {
                SubmeshNodeInfo match = null;
                for (int s = 0; s < hierarchy.Submeshes.Count; s++)
                {
                    var sub = hierarchy.Submeshes[s];
                    if (sub.Mesh == mesh && sub.SurfaceIndex == surfaceIndex)
                    {
                        match = sub;
                        break;
                    }
                    if (sub.Mesh == mesh && match == null)
                    {
                        match = sub;
                    }
                }
                if (match != null)
                {
                    if (!string.IsNullOrWhiteSpace(match.OriginalVmatPath)) return match.OriginalVmatPath.ToLowerInvariant().Trim();
                    if (!string.IsNullOrWhiteSpace(match.OriginalColorVtexCPath)) return match.OriginalColorVtexCPath.ToLowerInvariant().Trim();
                    if (!string.IsNullOrWhiteSpace(match.MaterialName)) return match.MaterialName.ToLowerInvariant().Trim();
                }
            }

            // 3. Inspect authentic material / surface override material
            var mat = HeroMeshHierarchy.GetAuthenticMaterial(mesh, surfaceIndex)
                   ?? mesh.GetSurfaceOverrideMaterial(surfaceIndex)
                   ?? (mesh.Mesh != null && surfaceIndex < mesh.Mesh.GetSurfaceCount() ? mesh.Mesh.SurfaceGetMaterial(surfaceIndex) : null)
                   ?? mesh.MaterialOverride;

            if (mat != null)
            {
                if (!string.IsNullOrWhiteSpace(mat.ResourcePath)) return mat.ResourcePath.ToLowerInvariant().Trim();
                if (!string.IsNullOrWhiteSpace(mat.ResourceName)) return mat.ResourceName.ToLowerInvariant().Trim();

                var baseTex = ExtractBaseTexture(mat);
                if (baseTex != null)
                {
                    if (!string.IsNullOrWhiteSpace(baseTex.ResourcePath)) return baseTex.ResourcePath.ToLowerInvariant().Trim();
                    if (!string.IsNullOrWhiteSpace(baseTex.ResourceName)) return baseTex.ResourceName.ToLowerInvariant().Trim();
                    return $"tex_rid_{baseTex.GetRid().Id}";
                }
                return $"mat_rid_{mat.GetRid().Id}";
            }

            return $"mesh_{mesh.Name}_{surfaceIndex}".ToLowerInvariant();
        }

        public string GetMaterialKey(MeshInstance3D mesh, int surfaceIndex = 0)
        {
            return ResolveMaterialKey(mesh, surfaceIndex, MeshHierarchy);
        }

        public void SetupForHero(Node3D heroNode)
        {
            if (_currentHero == heroNode && _perMaterialAtlasManagers.Count > 0)
            {
                return;
            }

            _currentHero = heroNode;
            if (_currentHero == null)
            {
                ClearAllAtlasManagers();
                ClearAllLayers();
                return;
            }

            RunHeroMaterialAudit(_currentHero, MeshHierarchy);

            ClearAllAtlasManagers();
            _materialContexts.Clear();
            _currentContext = null;
            _activeMaterialKey = null;
            // Individual atlases are created lazily when SetPaintTargetMesh() is first called.

            ClearAllLayers();
            ClearHistory();
            AddNewLayer("Paint Layer 1");
            RecompositeGpuLayers();
            RecordInitialSnapshot();
            NotifyStackChanged();
            NotifyLayerSelected(0);
        }

        /// <summary>
        /// Lazily creates (or retrieves) a dedicated full-resolution OverlayAtlasManager for
        /// the material used by <paramref name="mesh"/>. If another submesh shares the same material
        /// (e.g. ammo clips, bullets sharing weapon textures), it reuses the existing manager.
        /// </summary>
        public Node EnsureSubmeshAtlas(MeshInstance3D mesh)
        {
            if (mesh == null || !GodotObject.IsInstanceValid(mesh) || !HeroMeshHierarchy.IsAuthenticHeroMesh(mesh)) return null;

            string mLower = mesh.Name.ToString().ToLowerInvariant();
            if (mLower.Contains("sparkle") || mLower.Contains("ghost_glow") || mLower.Contains("outline")) return null;

            string materialKey = GetMaterialKey(mesh);

            if (_perMaterialAtlasManagers.TryGetValue(materialKey, out var existing))
            {
                if (existing != null && GodotObject.IsInstanceValid(existing))
                {
                    _meshToMaterialKey[mesh] = materialKey;
                    _atlasLruKeys.Remove(materialKey);
                    _atlasLruKeys.Add(materialKey);
                    // Apply existing overlay texture/shader to this mesh without creating a new atlas
                    try
                    {
                        existing.Call("apply_to_mesh", mesh);
                        GD.Print($"[SkinLayerManager] Reused atlas for shared material '{materialKey}' on '{mesh.Name}'");
                    }
                    catch (Exception ex)
                    {
                        GD.PrintErr($"[SkinLayerManager] apply_to_mesh failed for '{mesh.Name}': {ex.Message}");
                    }
                    _atlasLruKeys.Remove(materialKey);
                    _atlasLruKeys.Add(materialKey);
                    return existing;
                }
                _perMaterialAtlasManagers.Remove(materialKey);
                _atlasLruKeys.Remove(materialKey);
            }

            if (_currentHero == null || !GodotObject.IsInstanceValid(_currentHero))
            {
                return null;
            }

            // LRU eviction: keep at most MaxActiveAtlasManagers in VRAM
            while (_perMaterialAtlasManagers.Count >= MaxActiveAtlasManagers && _atlasLruKeys.Count > 0)
            {
                string oldestKey = _atlasLruKeys[0];
                _atlasLruKeys.RemoveAt(0);

                MaterialPaintingContext evictedCtx = null;
                _materialContexts.TryGetValue(oldestKey, out evictedCtx);

                if (_perMaterialAtlasManagers.TryGetValue(oldestKey, out var evictedMgr))
                {
                    if (evictedMgr != null && GodotObject.IsInstanceValid(evictedMgr))
                    {
                        if (evictedCtx != null)
                        {
                            // Never retain a Texture2Drd referencing RD textures we are about to free
                            if (evictedCtx.BakedCompositeTexture is Texture2Drd)
                            {
                                evictedCtx.BakedCompositeTexture = null;
                            }
                            if (evictedCtx.HasAnyPaint())
                            {
                                var baked = BakeCompositeImageTexture(evictedMgr);
                                if (baked != null)
                                {
                                    evictedCtx.BakedCompositeTexture = baked;
                                }
                            }
                        }

                        // Update or clear overlay material for all meshes sharing evicted material
                        foreach (var (m, key) in _meshToMaterialKey)
                        {
                            if (key == oldestKey && m != null && GodotObject.IsInstanceValid(m))
                            {
                                if (evictedCtx != null && evictedCtx.HasAnyPaint() && evictedCtx.BakedCompositeTexture != null && IsTextureRenderReady(evictedCtx.BakedCompositeTexture))
                                {
                                    if (m.MaterialOverlay is ShaderMaterial sm)
                                    {
                                        sm.SetShaderParameter("overlay_texture", evictedCtx.BakedCompositeTexture);
                                        sm.SetShaderParameter("active_layer_texture", (Texture2D)null);
                                        sm.SetShaderParameter("overlay_above_texture", (Texture2D)null);
                                        sm.SetShaderParameter("base_atlas_texture", (Texture2D)null);
                                        sm.SetShaderParameter("active_layer_visible", false);
                                    }
                                }
                                else
                                {
                                    m.MaterialOverlay = null;
                                }
                            }
                        }

                        if (evictedMgr.IsInGroup("overlay_atlas_managers"))
                        {
                            evictedMgr.RemoveFromGroup("overlay_atlas_managers");
                        }
                        evictedMgr.Set("is_active_target", false);
                        evictedMgr.Set("atlas_texture_rid", new Rid());
                        evictedMgr.Set("base_texture_rid", new Rid());
                        evictedMgr.Set("composite_texture_rid", new Rid());
                        evictedMgr.Set("full_composite_rid", new Rid());
                        if (evictedMgr.HasMethod("_cleanup_texture"))
                        {
                            evictedMgr.Call("_cleanup_texture");
                        }
                        evictedMgr.GetParent()?.RemoveChild(evictedMgr);
                        evictedMgr.QueueFree();
                    }
                    _perMaterialAtlasManagers.Remove(oldestKey);

                    var meshesToRemove = new List<MeshInstance3D>();
                    foreach (var (m, key) in _meshToMaterialKey)
                    {
                        if (key == oldestKey) meshesToRemove.Add(m);
                    }
                    foreach (var m in meshesToRemove) _meshToMaterialKey.Remove(m);
                    GD.Print($"[SkinLayerManager] LRU evicted GPU atlas for material '{oldestKey}' to enforce {MaxActiveAtlasManagers}-slot VRAM limit");
                }

 // Drop unedited blank layer buffers and compress non-blank layers for evicted context
                if (evictedCtx != null)
                {
                    var rd = RenderingServer.GetRenderingDevice();
                    int evW = evictedCtx.CanvasSize.X > 0 ? evictedCtx.CanvasSize.X : 2048;
                    int evH = evictedCtx.CanvasSize.Y > 0 ? evictedCtx.CanvasSize.Y : 2048;
                    int evBufLen = evW * evH * 8;
                    foreach (var layer in evictedCtx.Layers)
                    {
                        if (!layer.IsCpuSynced && layer.LayerRid.IsValid && rd != null && rd.TextureIsValid(layer.LayerRid))
                        {
                            layer.GpuData = rd.TextureGetData(layer.LayerRid, 0);
                            layer.IsCpuSynced = true;
                        }
                        if (layer.IsBlank())
                        {
                            if (layer.LayerRid.IsValid && rd != null && rd.TextureIsValid(layer.LayerRid))
                            {
                                rd.FreeRid(layer.LayerRid);
                                layer.LayerRid = new Rid();
                            }
                            layer.GpuData = null;
                            layer.CompressedGpuData = null;
                        }
                        else
                        {
                            layer.CompressGpuData();
                        }
                    }
                    evictedCtx.BaseAtlasBuffer = null;
                    evictedCtx.UndoStack.Clear();
                    evictedCtx.RedoStack.Clear();
                }

                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                    }
                    catch { }
                });
            }

            var atlasScript = GD.Load<GDScript>("res://addons/gpu_texture_painter/manager/overlay_atlas_manager.gd");
            if (atlasScript == null)
            {
                GD.PrintErr("[SkinLayerManager] Failed to load overlay_atlas_manager.gd");
                return null;
            }

            var shader = GD.Load<Shader>("res://assets/shaders/painter/hero_painter_overlay.gdshader");
            if (shader == null)
            {
                GD.PrintErr("[SkinLayerManager] hero_painter_overlay.gdshader not found!");
            }

            var manager = (Node)atlasScript.New();
            if (manager == null)
            {
                GD.PrintErr("[SkinLayerManager] Failed to instantiate OverlayAtlasManager.");
                return null;
            }

            string cleanMatName = System.IO.Path.GetFileNameWithoutExtension(materialKey).Replace(" ", "_");
            if (string.IsNullOrEmpty(cleanMatName)) cleanMatName = mesh.Name;
            manager.Name = $"AtlasManager_{cleanMatName}";
            if (shader != null)
            {
                manager.Set("overlay_shader", shader);
            }

            // Attach to hero so it lives in the scene tree and gets _ready() called
            _currentHero.AddChild(manager);

            // Determine native texture dimensions for this submesh
            var origMat = HeroMeshHierarchy.GetAuthenticMaterial(mesh, 0)
                       ?? mesh.GetSurfaceOverrideMaterial(0)
                       ?? (mesh.Mesh != null && mesh.Mesh.GetSurfaceCount() > 0 ? mesh.Mesh.SurfaceGetMaterial(0) : null)
                       ?? mesh.MaterialOverride;
            var baseTex = ExtractBaseTexture(origMat);

            int nativeW = baseTex?.GetWidth() ?? 2048;
            int nativeH = baseTex?.GetHeight() ?? 2048;

            try
            {
                manager.Call("apply_single_mesh", mesh, nativeW, nativeH);
                GD.Print($"[SkinLayerManager] Created material atlas for '{materialKey}' on mesh '{mesh.Name}' ({nativeW}x{nativeH})");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[SkinLayerManager] apply_single_mesh failed for '{mesh.Name}': {ex.Message}");
            }

            if (mesh.MaterialOverlay is ShaderMaterial createdSm)
            {
                ApplyBasePbrToOverlay(createdSm, origMat);
            }

            _perMaterialAtlasManagers[materialKey] = manager;
            _meshToMaterialKey[mesh] = materialKey;
            _atlasLruKeys.Remove(materialKey);
            _atlasLruKeys.Add(materialKey);
            return manager;
        }

        /// <summary>Legacy shim — kept so callers that checked AtlasManager != null still compile.</summary>
        public void InitializeOverlayAtlas()
        {
            if (_targetMesh != null)
                EnsureSubmeshAtlas(_targetMesh);
        }

        public void ClearAllAtlasManagers()
        {
            foreach (var mesh in _meshToMaterialKey.Keys)
            {
                if (mesh != null && GodotObject.IsInstanceValid(mesh))
                {
                    SyncPass1MaterialBaseOverride(mesh, false, null, false, out _);
                    mesh.MaterialOverlay = null;
                }
            }
            foreach (var reg in _registeredSubmeshes)
            {
                if (reg != null && GodotObject.IsInstanceValid(reg))
                {
                    SyncPass1MaterialBaseOverride(reg, false, null, false, out _);
                    reg.MaterialOverlay = null;
                }
            }
            foreach (var kvp in _perMaterialAtlasManagers)
            {
                var mgr = kvp.Value;
                if (mgr != null && GodotObject.IsInstanceValid(mgr))
                {
                    if (mgr.IsInGroup("overlay_atlas_managers"))
                    {
                        mgr.RemoveFromGroup("overlay_atlas_managers");
                    }
                    mgr.Set("is_active_target", false);
                    mgr.Set("atlas_texture_rid", new Rid());
                    mgr.Set("composite_texture_rid", new Rid());
                    mgr.Set("full_composite_rid", new Rid());
                    mgr.Set("base_texture_rid", new Rid());
                    if (mgr.HasMethod("_cleanup_texture"))
                    {
                        mgr.Call("_cleanup_texture");
                    }
                    var parent = mgr.GetParent();
                    parent?.RemoveChild(mgr);
                    mgr.QueueFree();
                }
            }
            _perMaterialAtlasManagers.Clear();
            _meshToMaterialKey.Clear();
            _atlasLruKeys.Clear();
            _submeshUvMaskCache.Clear();
            _activeAtlasManager = null;
            _activeMaterialKey = null;

            if (_scratchTextureRid.IsValid)
            {
                var rd = RenderingServer.GetRenderingDevice();
                if (rd != null && rd.TextureIsValid(_scratchTextureRid))
                {
                    rd.FreeRid(_scratchTextureRid);
                }
                _scratchTextureRid = new Rid();
            }
            _scratchBuffer = null;
        }

        /// <summary>Backward-compat alias for ClearAllAtlasManagers.</summary>
        public void ClearAtlasManager() => ClearAllAtlasManagers();

        public void SetCanvasResolution(Vector2I newSize)
        {
            if (newSize.X < 512 || newSize.Y < 512) newSize = new Vector2I(Math.Max(512, newSize.X), Math.Max(512, newSize.Y));
            if (newSize == CanvasSize) return;
            CanvasSize = newSize;

            ResizeLayerBuffers();

            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                _activeAtlasManager.Set("atlas_size", (int)CanvasSize.X);
                if (_activeAtlasManager.HasMethod("resize_atlas"))
                {
                    _activeAtlasManager.Call("resize_atlas", (int)CanvasSize.X);
                }
                else
                {
                    _activeAtlasManager.Call("apply");
                }
                ApplyOverlayParametersToMeshes();
                RebuildBaseAtlasBuffer();
            }

            RecompositeGpuLayers();
            RecordInitialSnapshot();
            NotifyStackChanged();
        }

        /// <summary>
        /// Resizes all layer GpuData buffers and invalidates CPU caches to match the current CanvasSize.
        /// Called automatically when switching submeshes or changing resolution.
        /// </summary>
        private void ResizeLayerBuffers()
        {
            int newBufferLen = CanvasSize.X * CanvasSize.Y * 8;
            var rd = RenderingServer.GetRenderingDevice();
            foreach (var layer in _layers)
            {
                if (layer.LayerRid.IsValid && rd != null && rd.TextureIsValid(layer.LayerRid))
                {
                    rd.FreeRid(layer.LayerRid);
                }
                layer.GpuData = new byte[newBufferLen];
                layer.LayerRid = CreateLayerGpuTexture(CanvasSize.X, CanvasSize.Y, null);
                if (rd != null && layer.LayerRid.IsValid)
                {
                    rd.TextureClear(layer.LayerRid, new Color(0, 0, 0, 0), 0, 1, 0, 1);
                }
            }
            _undoStack.Clear();
            _redoStack.Clear();
            _compositeBuffer = null;
            _otherLayersBuffer = null;
            _baseAtlasBuffer = null;
            _hasPopulatedBaseAtlasBuffer = false;
            UpdateActiveLayerBinding();
        }

        public void SetupForMesh(MeshInstance3D meshInstance, int defaultSurfaceIndex = 0)
        {
            if (meshInstance == null || meshInstance.Mesh == null) return;

            EnsureShadersLoaded();
            _activeSurfaceIndex = defaultSurfaceIndex;

            if (_currentHero == null || !GodotObject.IsInstanceValid(_currentHero))
            {
                Node current = meshInstance.GetParent();
                while (current != null && !(current is SubViewport) && current != GetTree()?.Root)
                {
                    if (current is Node3D n3d && (n3d.Name.ToString().StartsWith("Hero") || current.GetParent() is SubViewport))
                    {
                        _currentHero = n3d;
                        break;
                    }
                    current = current.GetParent();
                }
            }

            SetPaintTargetMesh(meshInstance);
        }

        public void EnsureMaterialBinding(MeshInstance3D activeTargetMesh, int surfaceIndex = 0)
        {
            if (activeTargetMesh == null || !GodotObject.IsInstanceValid(activeTargetMesh)) return;
            EnsureSubmeshAtlas(activeTargetMesh);
        }

        private static void ConfigurePbrParameters(ShaderMaterial paintMat, Material origMat)
        {
            if (paintMat == null || origMat == null) return;

            if (origMat is StandardMaterial3D stdMat)
            {
                if (stdMat.NormalTexture != null)
                {
                    paintMat.SetShaderParameter("g_tNormalRoughness", stdMat.NormalTexture);
                }
                if (stdMat.AOTexture != null)
                {
                    paintMat.SetShaderParameter("g_tAmbientOcclusion", stdMat.AOTexture);
                }
                paintMat.SetShaderParameter("roughness", stdMat.Roughness);
                paintMat.SetShaderParameter("metallic", stdMat.Metallic);
                paintMat.SetShaderParameter("specular", stdMat.MetallicSpecular);
            }
            else if (origMat is ShaderMaterial origShaderMat)
            {
                var norm = origShaderMat.GetShaderParameter("g_tNormalRoughness");
                if (norm.VariantType == Variant.Type.Object && norm.AsGodotObject() is Texture2D nTex)
                {
                    paintMat.SetShaderParameter("g_tNormalRoughness", nTex);
                }
                var ao = origShaderMat.GetShaderParameter("g_tAmbientOcclusion");
                if (ao.VariantType == Variant.Type.Object && ao.AsGodotObject() is Texture2D aoTex)
                {
                    paintMat.SetShaderParameter("g_tAmbientOcclusion", aoTex);
                }
                var rough = origShaderMat.GetShaderParameter("roughness");
                if (rough.VariantType == Variant.Type.Float)
                {
                    paintMat.SetShaderParameter("roughness", rough);
                }
                var met = origShaderMat.GetShaderParameter("metallic");
                if (met.VariantType == Variant.Type.Float)
                {
                    paintMat.SetShaderParameter("metallic", met);
                }
            }
        }

        public static Texture2D ExtractBaseTexture(Material mat)
        {
            if (mat == null) return null;

            if (mat is BaseMaterial3D baseMat)
            {
                return baseMat.AlbedoTexture;
            }
            if (mat is ShaderMaterial sm)
            {
                string[] candidateParams = { 
                    "g_tColor", "g_tColor1", "g_tColorA", "g_tColor0", "g_tColor2", "g_tColorB", 
                    "g_tAltColor_Reveal", "g_tAltColor",
                    "u_texture_color", "texture_albedo", "albedo_texture", "color_map", "g_tNprTransmissiveColor" 
                };
                foreach (var param in candidateParams)
                {
                    var paramTex = sm.GetShaderParameter(param);
                    if (paramTex.VariantType == Variant.Type.Object && paramTex.AsGodotObject() is Texture2D t2d)
                    {
                        return t2d;
                    }
                }
            }
            return null;
        }

        public void SetActiveSurface(int surfaceIndex)
        {
            if (_activeSurfaceIndex == surfaceIndex) return;
            _activeSurfaceIndex = surfaceIndex;
            NotifyStackChanged();
            NotifyLayerSelected(ActiveLayerIndex);
        }

        public void PaintDab(int surfaceIndex, Vector2 uvCoordinate, Color brushColor, float brushSize, Texture2D brushMask, float hardness, float flow, Vector2 aspectScale = default)
        {
            var activeLayer = ActiveLayer;
            if (activeLayer == null || activeLayer.IsLocked || !activeLayer.IsVisible) return;

            activeLayer.PaintDab(uvCoordinate, brushColor, brushSize, brushMask, hardness, flow, aspectScale);
        }

        public void PaintDab(Vector2 uvCoordinate, Color brushColor, float brushSize, Texture2D brushMask, float hardness, float flow, Vector2 aspectScale = default)
        {
            PaintDab(_activeSurfaceIndex, uvCoordinate, brushColor, brushSize, brushMask, hardness, flow, aspectScale);
        }

        public void RequestCompositeRender(int surfaceIndex = -1)
        {
        }

        public SkinLayer AddNewLayer(string name = null, byte[] initialData = null)
        {
            RecordUndoSnapshot();
            EnsureShadersLoaded();
            string layerName = name ?? $"Paint Layer {_layers.Count + 1}";
            var newLayer = new SkinLayer();
            newLayer.Initialize(layerName, CanvasSize, isLocked: false, _compositeShader, _dabShader, null);
            byte[] layerBytes = (initialData != null && initialData.Length == CanvasSize.X * CanvasSize.Y * 8)
                ? (byte[])initialData.Clone()
                : new byte[CanvasSize.X * CanvasSize.Y * 8];
            newLayer.GpuData = layerBytes;
            newLayer.LayerRid = CreateLayerGpuTexture(CanvasSize.X, CanvasSize.Y, initialData != null ? layerBytes : null);
            var rd = RenderingServer.GetRenderingDevice();
            if (rd != null && newLayer.LayerRid.IsValid && initialData == null)
            {
                rd.TextureClear(newLayer.LayerRid, new Color(0, 0, 0, 0), 0, 1, 0, 1);
            }

            if (!IsStandaloneTextureMode)
            {
                EnsureCpuSynced();
            }

            _layers.Add(newLayer);
            _activeLayerIndex = _layers.Count - 1;
            InvalidateOtherLayers();
            UpdateActiveLayerBinding();
            ApplyOverlayParametersToMeshes();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            NotifyLayerAdded(_activeLayerIndex, layerName);
            NotifyLayerSelected(_activeLayerIndex);
            NotifyStackChanged();

            RecordUndoSnapshot();
            return newLayer;
        }

        public void DeleteActiveLayer()
        {
            DeleteLayer(_activeLayerIndex);
        }

        public void DeleteActiveLayerAcrossAllMaterials()
        {
            DeleteLayerAcrossAllMaterials(_activeLayerIndex);
        }

        public void DeleteLayerAcrossAllMaterials(int index)
        {
            if (index < 0)
            {
                GD.PrintErr("[SkinLayerManager] Invalid layer index to delete across materials.");
                return;
            }

            var rd = RenderingServer.GetRenderingDevice();

            // 1. Delete matching layer slot across all inactive persisted material contexts
            foreach (var ctx in _materialContexts.Values)
            {
                if (ctx.MaterialKey == _activeMaterialKey) continue;
                if (index >= 0 && index < ctx.Layers.Count)
                {
                    var l = ctx.Layers[index];
                    ctx.Layers.RemoveAt(index);

                    // Safely detach from inactive atlas manager before freeing RID to prevent
                    // "Attempted to free invalid ID" in Texture2DRD
                    Node atlasMgr = null;
                    if (_perMaterialAtlasManagers.TryGetValue(ctx.MaterialKey, out atlasMgr) && atlasMgr != null && GodotObject.IsInstanceValid(atlasMgr))
                    {
                        var curActiveRid = atlasMgr.Get("atlas_texture_rid");
                        if (curActiveRid.VariantType == Variant.Type.Rid && curActiveRid.AsRid() == l.LayerRid)
                        {
                            atlasMgr.Set("atlas_texture_rid", new Rid());
                            var resObj = atlasMgr.Get("active_layer_resource");
                            if (resObj.VariantType == Variant.Type.Object && resObj.AsGodotObject() is Texture2Drd texRd)
                            {
                                texRd.TextureRdRid = new Rid();
                            }
                        }
                    }

                    l.CleanUp();

                    if (ctx.Layers.Count == 0)
                    {
                        int cDimZero = ctx.CanvasSize.X > 0 ? ctx.CanvasSize.X : 2048;
                        int bLenZero = cDimZero * cDimZero * 8;
                        var cleanLayer = new SkinLayer
                        {
                            Name = "Paint Layer 1",
                            GpuData = new byte[bLenZero]
                        };
                        cleanLayer.CompressGpuData();
                        ctx.Layers.Add(cleanLayer);
                        ctx.ActiveLayerIndex = 0;
                    }
                    else if (ctx.ActiveLayerIndex >= ctx.Layers.Count)
                    {
                        ctx.ActiveLayerIndex = ctx.Layers.Count - 1;
                    }

                    bool ctxAnyNonBlank = false;
                    foreach (var remLayer in ctx.Layers)
                    {
                        if (remLayer != null && !remLayer.IsBlank())
                        {
                            ctxAnyNonBlank = true;
                            break;
                        }
                    }
                    ctx.HasPaintStrokes = ctxAnyNonBlank;

                    ctx.UndoStack.Clear();
                    ctx.RedoStack.Clear();

                    // Recomposite inactive context so 3D viewport immediately reflects the deletion
                    int cDim = ctx.CanvasSize.X > 0 ? ctx.CanvasSize.X : 2048;
                    int bLen = cDim * cDim * 8;
                    byte[] inactiveComp = new byte[bLen];
                    if (ctxAnyNonBlank)
                    {
                        foreach (var remLayer in ctx.Layers)
                        {
                            if (remLayer.IsVisible && remLayer.GpuData != null && remLayer.GpuData.Length == bLen)
                            {
                                BlendLayerBuffer(inactiveComp, remLayer.GpuData, remLayer.Opacity, remLayer.BlendMode, ctx.BaseAtlasBuffer);
                            }
                        }
                    }
                    else
                    {
                        ctx.BakedCompositeTexture = null;
                        MeshHierarchy?.ClearMaterialDirty(ctx.MaterialKey, this);
                    }

                    if (atlasMgr != null && GodotObject.IsInstanceValid(atlasMgr) && rd != null)
                    {
                        var fRid = atlasMgr.Get("full_composite_rid");
                        if (fRid.VariantType == Variant.Type.Rid && fRid.AsRid().IsValid && rd.TextureIsValid(fRid.AsRid()))
                        {
                            if (ctxAnyNonBlank)
                                rd.TextureUpdate(fRid.AsRid(), 0, inactiveComp);
                            else
                                rd.TextureClear(fRid.AsRid(), new Color(0, 0, 0, 0), 0, 1, 0, 1);
                        }
                        var cRid = atlasMgr.Get("composite_texture_rid");
                        if (cRid.VariantType == Variant.Type.Rid && cRid.AsRid().IsValid && rd.TextureIsValid(cRid.AsRid()))
                        {
                            rd.TextureClear(cRid.AsRid(), new Color(0, 0, 0, 0), 0, 1, 0, 1);
                        }
                        var aRid = atlasMgr.Get("composite_above_rid");
                        if (aRid.VariantType == Variant.Type.Rid && aRid.AsRid().IsValid && rd.TextureIsValid(aRid.AsRid()))
                        {
                            rd.TextureClear(aRid.AsRid(), new Color(0, 0, 0, 0), 0, 1, 0, 1);
                        }
                        if (ctxAnyNonBlank)
                        {
                            var fullRes = atlasMgr.Get("full_composite_resource");
                            if (fullRes.VariantType == Variant.Type.Object && fullRes.AsGodotObject() is Texture2D fTex)
                            {
                                ctx.BakedCompositeTexture = fTex;
                            }
                        }
                    }
                }
            }

            // 2. Delete for the currently active material context (when present at that index)
            if (index < _layers.Count)
            {
                DeleteLayer(index);
            }

            // 3. Reconcile dirty states & refresh overlays across all character meshes in 3D viewport
            if (MeshHierarchy != null)
            {
                MeshHierarchy.ReconcileDirtyStates(this);
            }
            ApplyOverlayParametersToMeshes();
        }

        public void DeleteLayer(int index)
        {
            if (index < 0 || index >= _layers.Count)
            {
                GD.PrintErr("[SkinLayerManager] Invalid layer index to delete.");
                return;
            }

            RecordUndoSnapshot();

            var layer = _layers[index];
            _layers.RemoveAt(index);

            // Safely detach from active atlas manager before freeing RID to prevent
            // "Attempted to free invalid ID" in Texture2DRD
            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                var curActiveRid = _activeAtlasManager.Get("atlas_texture_rid");
                if (curActiveRid.VariantType == Variant.Type.Rid && curActiveRid.AsRid() == layer.LayerRid)
                {
                    _activeAtlasManager.Set("atlas_texture_rid", new Rid());
                    var resObj = _activeAtlasManager.Get("active_layer_resource");
                    if (resObj.VariantType == Variant.Type.Object && resObj.AsGodotObject() is Texture2Drd texRd)
                    {
                        texRd.TextureRdRid = new Rid();
                    }
                }
            }

            layer.CleanUp();
            layer.GpuData = null;

            InvalidateOtherLayers();
            if (_layers.Count == 0)
            {
                if (IsStandaloneTextureMode && _standaloneBaseTexture != null)
                {
                    ResetStandaloneToOriginalVpkTexture();
                    return;
                }
                _activeLayerIndex = BaseTextureLayerIndex;
                EnsureBaseLayer();
                UpdateActiveLayerBinding();
                ApplyOverlayParametersToMeshes();
                RecompositeGpuLayers();
                UpdateStandaloneComposite();
            }
            else
            {
                if (_activeLayerIndex >= _layers.Count)
                {
                    _activeLayerIndex = _layers.Count - 1;
                }
                UpdateActiveLayerBinding();
                ApplyOverlayParametersToMeshes();
                RecompositeGpuLayers();
                UpdateStandaloneComposite();
            }

            bool anyNonBlankLive = false;
            foreach (var rem in _layers)
            {
                if (rem != null && !rem.IsBlank())
                {
                    anyNonBlankLive = true;
                    break;
                }
            }
            if (_currentContext != null)
            {
                _currentContext.Layers = new List<SkinLayer>(_layers);
                _currentContext.ActiveLayerIndex = _activeLayerIndex;
                _currentContext.HasPaintStrokes = anyNonBlankLive;
            }
            if (!anyNonBlankLive)
            {
                SetActiveContextHasPaintStrokes(false);
                var chEntry = GetActiveChannelSet()?.GetChannel(ActiveTextureChannel);
                if (chEntry != null) chEntry.IsDirty = false;
            }

            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                if (_activeAtlasManager.HasMethod("_notify_brushes"))
                {
                    _activeAtlasManager.Call("_notify_brushes");
                }
            }

            if (_targetMesh != null && MeshHierarchy != null)
            {
                MeshHierarchy.ReconcileDirtyStates(this);
            }

            NotifyLayerRemoved(index);
            NotifyLayerSelected(_activeLayerIndex);
            NotifyStackChanged();

            RecordUndoSnapshot();
        }

        public void MoveLayer(int fromIndex, int toIndex)
        {
            if (fromIndex < 0 || toIndex < 0 || fromIndex >= _layers.Count || toIndex >= _layers.Count || fromIndex == toIndex)
            {
                return;
            }

            EnsureInitialUndoSnapshot();

            var layer = _layers[fromIndex];
            _layers.RemoveAt(fromIndex);
            _layers.Insert(toIndex, layer);

            _activeLayerIndex = toIndex;
            InvalidateOtherLayers();
            UpdateActiveLayerBinding();
            ApplyOverlayParametersToMeshes();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            NotifyLayersReordered();
            NotifyLayerSelected(_activeLayerIndex);
            NotifyStackChanged();

            RecordUndoSnapshot();
        }

        public void RenameLayer(int index, string newName)
        {
            if (index < 0 || index >= _layers.Count) return;
            if (string.IsNullOrWhiteSpace(newName)) return;
            _layers[index].Name = newName.Trim();
            NotifyStackChanged();
        }

        public void DuplicateActiveLayer()
        {
            if (_activeLayerIndex < 0 || _activeLayerIndex >= _layers.Count) return;
            EnsureInitialUndoSnapshot();
            EnsureCpuSynced();

            var src = _layers[_activeLayerIndex];
            int w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            int bufLen = w * h * 8;

            var copy = new SkinLayer();
            copy.Initialize($"{src.Name} (Copy)", CanvasSize, false, _compositeShader, _dabShader, null);
            copy.SetOpacity(src.Opacity);
            copy.SetVisibility(src.IsVisible);
            copy.SetBlendMode(src.BlendMode);
            copy.IsLocked = src.IsLocked;
            copy.IsAlphaLocked = src.IsAlphaLocked;
            copy.GpuData = new byte[bufLen];
            if (src.GpuData != null && src.GpuData.Length == bufLen)
            {
                Buffer.BlockCopy(src.GpuData, 0, copy.GpuData, 0, bufLen);
            }
            copy.IsCpuSynced = true;
            copy.LayerRid = CreateLayerGpuTexture(w, h, copy.GpuData);

            int newIdx = _activeLayerIndex + 1;
            _layers.Insert(newIdx, copy);
            _activeLayerIndex = newIdx;

            InvalidateOtherLayers();
            UpdateActiveLayerBinding();
            ApplyOverlayParametersToMeshes();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            NotifyLayerAdded(newIdx, copy.Name);
            NotifyLayerSelected(_activeLayerIndex);
            NotifyStackChanged();

            RecordUndoSnapshot();
        }

        public void MergeDownActiveLayer()
        {
            if (_activeLayerIndex <= 0 || _activeLayerIndex >= _layers.Count) return;
            EnsureInitialUndoSnapshot();
            EnsureCpuSynced();

            int targetIdx = _activeLayerIndex - 1;
            var srcLayer = _layers[_activeLayerIndex];
            var dstLayer = _layers[targetIdx];

            int w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            int bufLen = w * h * 8;

            if (dstLayer.GpuData == null || dstLayer.GpuData.Length != bufLen)
            {
                dstLayer.GpuData = new byte[bufLen];
            }

            if (srcLayer.GpuData != null && srcLayer.GpuData.Length == bufLen && srcLayer.IsVisible)
            {
                BlendLayerBuffer(dstLayer.GpuData, srcLayer.GpuData, srcLayer.Opacity, srcLayer.BlendMode, _baseAtlasBuffer, PreserveBaseAlpha || srcLayer.ClipToBaseAlpha);
                dstLayer.IsCpuSynced = true;
                var rd = RenderingServer.GetRenderingDevice();
                if (rd != null && dstLayer.LayerRid.IsValid && rd.TextureIsValid(dstLayer.LayerRid))
                {
                    rd.TextureUpdate(dstLayer.LayerRid, 0, dstLayer.GpuData);
                }
            }

            int removeIdx = _activeLayerIndex;
            _layers.RemoveAt(removeIdx);

            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                var curActiveRid = _activeAtlasManager.Get("atlas_texture_rid");
                if (curActiveRid.VariantType == Variant.Type.Rid && curActiveRid.AsRid() == srcLayer.LayerRid)
                {
                    _activeAtlasManager.Set("atlas_texture_rid", new Rid());
                }
            }
            srcLayer.CleanUp();
            srcLayer.GpuData = null;

            _activeLayerIndex = targetIdx;
            InvalidateOtherLayers();
            UpdateActiveLayerBinding();
            ApplyOverlayParametersToMeshes();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            NotifyLayerRemoved(removeIdx);
            NotifyLayerSelected(_activeLayerIndex);
            NotifyStackChanged();

            RecordUndoSnapshot();
        }

        public byte[] ExtractActiveLayerAlphaMask(out int w, out int h)
        {
            w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            var layer = ActiveLayer;
            if (layer == null) return null;
            EnsureCpuSynced();

            int bufLen = w * h * 8;
            if (layer.GpuData == null || layer.GpuData.Length != bufLen) return null;

            byte[] maskBuf = new byte[w * h];
            int pixelCount = w * h;
            unsafe
            {
                fixed (byte* pLayer = layer.GpuData, pMask = maskBuf)
                {
                    Half* hLayer = (Half*)pLayer;
                    byte* bMask = pMask;
                    for (int i = 0; i < pixelCount; i++)
                    {
                        float a = (float)hLayer[i * 4 + 3];
                        bMask[i] = (a > (10f / 255f)) ? (byte)255 : (byte)0;
                    }
                }
            }
            return maskBuf;
        }

        public bool ExtractActiveLayerAlphaMask(MagicWandTool wandTool = null)
        {
            var maskBuf = ExtractActiveLayerAlphaMask(out int w, out int h);
            if (maskBuf == null || wandTool?.SelectionMask == null) return false;

            wandTool.SelectionMask.SetBuffer(maskBuf, w, h);
            wandTool.UseSelectionMask = true;
            return true;
        }

        public void UpdateActiveLayerBinding()
        {
            if (_activeAtlasManager == null || !GodotObject.IsInstanceValid(_activeAtlasManager)) return;

            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null) return;

            int w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;

            if (_activeLayerIndex == BaseTextureLayerIndex)
            {
                EnsureBaseLayer();
                var baseRidVal = _activeAtlasManager.Get("base_texture_rid");
                if (baseRidVal.VariantType == Variant.Type.Rid && baseRidVal.AsRid().IsValid)
                {
                    _activeAtlasManager.Set("owns_atlas_texture_rid", false);
                    _activeAtlasManager.Set("atlas_texture_rid", baseRidVal.AsRid());
                    _activeAtlasManager.Set("atlas_index", 0);
                    _activeAtlasManager.Set("is_active_target", true);
                }
                foreach (var kvp in _perMaterialAtlasManagers)
                {
                    if (kvp.Value != _activeAtlasManager && GodotObject.IsInstanceValid(kvp.Value))
                    {
                        kvp.Value.Set("is_active_target", false);
                    }
                }
                if (_activeAtlasManager.HasMethod("_apply_texture_to_texture_resource"))
                {
                    _activeAtlasManager.Call("_apply_texture_to_texture_resource");
                }
                if (_activeAtlasManager.HasMethod("_notify_brushes"))
                {
                    _activeAtlasManager.Call("_notify_brushes");
                }
                SyncCameraBrushAlphaFlags();
                return;
            }

            var layer = ActiveLayer;
            if (layer == null) return;

            if (!layer.LayerRid.IsValid || !rd.TextureIsValid(layer.LayerRid))
            {
                layer.LayerRid = CreateLayerGpuTexture(w, h, null);
                if (rd.TextureIsValid(layer.LayerRid))
                {
                    rd.TextureClear(layer.LayerRid, new Color(0, 0, 0, 0), 0, 1, 0, 1);
                }
            }

            // Designate active atlas manager to dynamic slot 0 for brush compute
            _activeAtlasManager.Set("owns_atlas_texture_rid", false);
            _activeAtlasManager.Set("atlas_texture_rid", layer.LayerRid);
            _activeAtlasManager.Set("atlas_index", 0);
            _activeAtlasManager.Set("is_active_target", true);

            foreach (var kvp in _perMaterialAtlasManagers)
            {
                if (kvp.Value != _activeAtlasManager && GodotObject.IsInstanceValid(kvp.Value))
                {
                    kvp.Value.Set("is_active_target", false);
                }
            }

            if (_activeAtlasManager.HasMethod("_apply_texture_to_texture_resource"))
            {
                _activeAtlasManager.Call("_apply_texture_to_texture_resource");
            }
            if (_activeAtlasManager.HasMethod("_notify_brushes"))
            {
                _activeAtlasManager.Call("_notify_brushes");
            }
            SyncCameraBrushAlphaFlags();
        }

        public void SyncCameraBrushAlphaFlags()
        {
            var tree = GetTree();
            if (tree == null) return;
            var active = ActiveLayer;
            int alphaFlags = 0;
            if (active != null && active.IsAlphaLocked)
                alphaFlags |= 1;
            if (!IsBaseTextureActive && (PreserveBaseAlpha || (active != null && active.ClipToBaseAlpha)))
                alphaFlags |= 2;

            var brushes = tree.GetNodesInGroup("camera_brushes");
            foreach (var b in brushes)
            {
                if (b != null && GodotObject.IsInstanceValid(b))
                {
                    b.Set("alpha_flags", alphaFlags);
                }
            }
        }

        public void SyncActiveLayerGpuTexture()
        {
            if (_activeLayerIndex == BaseTextureLayerIndex)
            {
                if (_baseLayer != null && _baseLayer.GpuData != null)
                {
                    _baseAtlasBuffer = _baseLayer.GpuData;
                    if (_currentContext != null) _currentContext.BaseAtlasBuffer = _baseAtlasBuffer;
                }
                HasBaseTextureEdits = true;
                if (_currentContext != null) _currentContext.HasBaseTextureEdits = true;
                SyncBaseTextureToGpu();
                ApplyOverlayParametersToMeshes();
                return;
            }
            var layer = ActiveLayer;
            if (layer == null) return;
            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null || !layer.LayerRid.IsValid || !rd.TextureIsValid(layer.LayerRid)) return;
            int bufferLen = CanvasSize.X * CanvasSize.Y * 8;
            if (layer.GpuData != null && layer.GpuData.Length == bufferLen)
            {
                rd.TextureUpdate(layer.LayerRid, 0, layer.GpuData);
            }
        }

        private const int ScratchTextureSize = 1024;
        private Rid _scratchTextureRid = new();
        private byte[] _scratchBuffer;

        private void EnsureScratchTexture(RenderingDevice rd)
        {
            if (_scratchTextureRid.IsValid && rd.TextureIsValid(_scratchTextureRid))
                return;

            if (_scratchTextureRid.IsValid)
            {
                rd.FreeRid(_scratchTextureRid);
                _scratchTextureRid = new Rid();
            }

            _scratchBuffer = new byte[ScratchTextureSize * ScratchTextureSize * 8];

            var fmt = new RDTextureFormat
            {
                Format = RenderingDevice.DataFormat.R16G16B16A16Sfloat,
                Width = ScratchTextureSize,
                Height = ScratchTextureSize,
                UsageBits = RenderingDevice.TextureUsageBits.StorageBit |
                            RenderingDevice.TextureUsageBits.SamplingBit |
                            RenderingDevice.TextureUsageBits.CanUpdateBit |
                            RenderingDevice.TextureUsageBits.CanCopyFromBit |
                            RenderingDevice.TextureUsageBits.CanCopyToBit
            };
            var view = new RDTextureView();
            _scratchTextureRid = rd.TextureCreate(fmt, view, new Godot.Collections.Array<byte[]> { _scratchBuffer });
        }

      public void UpdateActiveLayerGpuTextureThrottled(Rect2I dirtyRect)
        {
            var layer = ActiveLayer;
            if (layer == null) return;
            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null || !layer.LayerRid.IsValid || !rd.TextureIsValid(layer.LayerRid)) return;

            int atlasW = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int atlasH = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                var amW = _activeAtlasManager.Get("atlas_width");
                var amH = _activeAtlasManager.Get("atlas_height");
                if (amW.VariantType == Variant.Type.Int && amW.AsInt32() > 0) atlasW = amW.AsInt32();
                if (amH.VariantType == Variant.Type.Int && amH.AsInt32() > 0) atlasH = amH.AsInt32();
            }

            int bufferLen = atlasW * atlasH * 8;
            if (layer.GpuData == null || layer.GpuData.Length != bufferLen) return;

            var validBounds = new Rect2I(0, 0, atlasW, atlasH);
            var clampedRect = dirtyRect.Intersection(validBounds);
            if (clampedRect.Size.X <= 0 || clampedRect.Size.Y <= 0) return;

            // Upload ONLY the small quantized dirty rectangle (e.g. 64x64 = 32KB instead of 1024x1024 = 8MB!)
            UploadBufferRectChunked(rd, layer.LayerRid, layer.GpuData, atlasW, atlasH, clampedRect);

            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                var fullRidVal = _activeAtlasManager.Get("full_composite_rid");
                if (fullRidVal.VariantType == Variant.Type.Rid && fullRidVal.AsRid().IsValid && rd.TextureIsValid(fullRidVal.AsRid()))
                {
                    if (_activeLayerIndex != BaseTextureLayerIndex && _layers.Count <= 1 && !PreserveBaseAlpha && !layer.ClipToBaseAlpha && !HasBaseTextureEdits && !HasBaseAlphaEdits && layer.BlendMode == LayerBlendMode.Normal && layer.Opacity >= 0.999f)
                    {
                        // Copy only the dirty rectangle on GPU
                        rd.TextureCopy(
                            layer.LayerRid,
                            fullRidVal.AsRid(),
                            new Vector3(clampedRect.Position.X, clampedRect.Position.Y, 0),
                            new Vector3(clampedRect.Position.X, clampedRect.Position.Y, 0),
                            new Vector3(clampedRect.Size.X, clampedRect.Size.Y, 1),
                            0, 0, 0, 0);
                    }
                    else
                    {
                        RecompositeGpuLayers(clampedRect);
                    }
                }
            }
            else if (_standaloneCompositeTexture != null)
            {
                UpdateStandaloneComposite(clampedRect);
            }
        }

        private Rid _scratchUploadRid = new();
        private int _scratchUploadW = 0;
        private int _scratchUploadH = 0;
        private byte[] _scratchUploadBuffer;

        private void EnsureAdaptiveScratchTexture(RenderingDevice rd, int w, int h)
        {
            if (_scratchUploadRid.IsValid && rd.TextureIsValid(_scratchUploadRid) && _scratchUploadW == w && _scratchUploadH == h)
                return;

            if (_scratchUploadRid.IsValid && rd.TextureIsValid(_scratchUploadRid))
            {
                rd.FreeRid(_scratchUploadRid);
                _scratchUploadRid = new Rid();
            }

            _scratchUploadW = w;
            _scratchUploadH = h;
            _scratchUploadBuffer = new byte[w * h * 8];

            var fmt = new RDTextureFormat
            {
                Format = RenderingDevice.DataFormat.R16G16B16A16Sfloat,
                Width = (uint)w,
                Height = (uint)h,
                UsageBits = RenderingDevice.TextureUsageBits.StorageBit |
                            RenderingDevice.TextureUsageBits.SamplingBit |
                            RenderingDevice.TextureUsageBits.CanUpdateBit |
                            RenderingDevice.TextureUsageBits.CanCopyFromBit |
                            RenderingDevice.TextureUsageBits.CanCopyToBit
            };
            var view = new RDTextureView();
            _scratchUploadRid = rd.TextureCreate(fmt, view, new Godot.Collections.Array<byte[]> { _scratchUploadBuffer });
        }

        private void UploadBufferRectChunked(RenderingDevice rd, Rid destRid, byte[] buffer, int atlasW, int atlasH, Rect2I rect)
        {
            if (rd == null || !destRid.IsValid || !rd.TextureIsValid(destRid) || buffer == null || atlasW <= 0 || atlasH <= 0) return;

            int minX = Math.Clamp(rect.Position.X, 0, atlasW - 1);
            int minY = Math.Clamp(rect.Position.Y, 0, atlasH - 1);
            int maxX = Math.Clamp(rect.End.X, 0, atlasW);
            int maxY = Math.Clamp(rect.End.Y, 0, atlasH);
            int w = maxX - minX;
            int h = maxY - minY;
            if (w <= 0 || h <= 0) return;

            // Direct update if dirty rect covers >= 50% of the entire atlas
            if ((long)w * h >= (long)atlasW * atlasH / 2)
            {
                rd.TextureUpdate(destRid, 0, buffer);
                return;
            }

            // Quantize upload dimensions to multiples of 64 to avoid RID reallocation during mouse motion jitter
            int scratchW = Math.Min(atlasW, (w + 63) & ~63);
            int scratchH = Math.Min(atlasH, (h + 63) & ~63);

            EnsureAdaptiveScratchTexture(rd, scratchW, scratchH);
            if (!_scratchUploadRid.IsValid || !rd.TextureIsValid(_scratchUploadRid))
            {
                rd.TextureUpdate(destRid, 0, buffer);
                return;
            }

            int rowBytes = w * 8;
            for (int y = 0; y < h; y++)
            {
                int srcOffset = ((minY + y) * atlasW + minX) * 8;
                int dstOffset = (y * scratchW) * 8;
                if (srcOffset + rowBytes <= buffer.Length && dstOffset + rowBytes <= _scratchUploadBuffer.Length)
                {
                    Buffer.BlockCopy(buffer, srcOffset, _scratchUploadBuffer, dstOffset, rowBytes);
                }
            }

            rd.TextureUpdate(_scratchUploadRid, 0, _scratchUploadBuffer);
            rd.TextureCopy(_scratchUploadRid, destRid, Vector3.Zero, new Vector3(minX, minY, 0), new Vector3(w, h, 1), 0, 0, 0, 0);
        }

        private static Rid _fallbackDummyTextureRid = new();

        public static Rid GetFallbackDummyTextureRid()
        {
            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null) return new Rid();
            if (_fallbackDummyTextureRid.IsValid && rd.TextureIsValid(_fallbackDummyTextureRid))
            {
                return _fallbackDummyTextureRid;
            }
            var fmt = new RDTextureFormat
            {
                Format = RenderingDevice.DataFormat.R16G16B16A16Sfloat,
                Width = 1,
                Height = 1,
                UsageBits = RenderingDevice.TextureUsageBits.StorageBit |
                            RenderingDevice.TextureUsageBits.SamplingBit |
                            RenderingDevice.TextureUsageBits.CanUpdateBit |
                            RenderingDevice.TextureUsageBits.CanCopyFromBit |
                            RenderingDevice.TextureUsageBits.CanCopyToBit
            };
            var view = new RDTextureView();
            byte[] zero = new byte[8];
            _fallbackDummyTextureRid = rd.TextureCreate(fmt, view, new Godot.Collections.Array<byte[]> { zero });
            return _fallbackDummyTextureRid;
        }

        public void SyncGpuStrokeToComposite()
        {
            var layer = ActiveLayer;
            if (layer == null || _activeAtlasManager == null || !GodotObject.IsInstanceValid(_activeAtlasManager)) return;

            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null) return;

            int atlasW = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int atlasH = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            var amSize = _activeAtlasManager.Get("atlas_size");
            if (amSize.VariantType == Variant.Type.Int && amSize.AsInt32() > 0)
            {
                atlasW = amSize.AsInt32();
                atlasH = amSize.AsInt32();
            }
            var amW = _activeAtlasManager.Get("atlas_width");
            var amH = _activeAtlasManager.Get("atlas_height");
            if (amW.VariantType == Variant.Type.Int && amW.AsInt32() > 0) atlasW = amW.AsInt32();
            if (amH.VariantType == Variant.Type.Int && amH.AsInt32() > 0) atlasH = amH.AsInt32();

            var fullRidVal = _activeAtlasManager.Get("full_composite_rid");
            var compRidVal = _activeAtlasManager.Get("composite_texture_rid");

            if (_activeLayerIndex == BaseTextureLayerIndex)
            {
                layer.IsCpuSynced = false;
                HasBaseTextureEdits = true;
                var tree = GetTree();
                if (tree != null)
                {
                    foreach (var b in tree.GetNodesInGroup("camera_brushes"))
                    {
                        if (b != null && GodotObject.IsInstanceValid(b))
                        {
                            var isEr = b.Get("is_erase");
                            if (isEr.VariantType == Variant.Type.Bool && isEr.AsBool())
                            {
                                HasBaseAlphaEdits = true;
                                EnableAlphaTransparency = true;
                                Update3DMaterialTransparency(true);
                            }
                        }
                    }
                }
                if (_currentContext != null)
                {
                    _currentContext.HasBaseTextureEdits = true;
                    _currentContext.HasBaseAlphaEdits = HasBaseAlphaEdits;
                    _currentContext.EnableAlphaTransparency = EnableAlphaTransparency;
                }
                ApplyOverlayParametersToMeshes();
            }
            else if (_layers.Count <= 1 && !PreserveBaseAlpha && !layer.ClipToBaseAlpha && !HasBaseTextureEdits && !HasBaseAlphaEdits)
            {
                // Single layer fast path: direct GPU-to-GPU TextureCopy in 0.01ms with zero CPU readback fence
                if (layer.LayerRid.IsValid && rd.TextureIsValid(layer.LayerRid))
                {
                    if (fullRidVal.VariantType == Variant.Type.Rid && fullRidVal.AsRid().IsValid && rd.TextureIsValid(fullRidVal.AsRid()))
                    {
                        if (layer.BlendMode == LayerBlendMode.Normal && layer.Opacity >= 0.999f)
                        {
                            rd.TextureCopy(layer.LayerRid, fullRidVal.AsRid(), Vector3.Zero, Vector3.Zero, new Vector3(atlasW, atlasH, 1), 0, 0, 0, 0);
                        }
                    }
                    // For single layer, composite_texture_rid (_otherLayersBuffer) MUST remain clear/empty!
                    // Do NOT copy layer.LayerRid into compRidVal!
                    if (compRidVal.VariantType == Variant.Type.Rid && compRidVal.AsRid().IsValid && rd.TextureIsValid(compRidVal.AsRid()))
                    {
                        rd.TextureClear(compRidVal.AsRid(), new Color(0, 0, 0, 0), 0, 1, 0, 1);
                    }
                }
                layer.IsCpuSynced = false;
            }
            else
            {
                // Multi-layer path: 3D spatial shader renders active_layer_texture + overlay_texture directly on GPU.
                // In 3D viewport painting, NEVER sync CPU buffer or run full software composite on stroke release!
                // Mark CPU as dirty so 2D canvas can sync lazily if the user clicks to paint in 2D.
                layer.IsCpuSynced = false;
            }

            SetActiveContextHasPaintStrokes(true);
            if (!string.IsNullOrEmpty(_activeMaterialKey) && MeshHierarchy != null)
            {
                MeshHierarchy.MarkMaterialDirty(_activeMaterialKey, this);
            }
        }

        public void SelectLayer(int index)
        {
            if (index == BaseTextureLayerIndex)
            {
                SelectBaseTexture();
                return;
            }
            if (index < 0 || index >= _layers.Count) return;

            if (ActiveLayer != null && !ActiveLayer.IsCpuSynced && _activeLayerIndex != BaseTextureLayerIndex)
            {
                var rd = RenderingServer.GetRenderingDevice();
                if (rd != null && ActiveLayer.LayerRid.IsValid && rd.TextureIsValid(ActiveLayer.LayerRid))
                {
                    ActiveLayer.GpuData = rd.TextureGetData(ActiveLayer.LayerRid, 0);
                    ActiveLayer.IsCpuSynced = true;
                }
            }

            _activeLayerIndex = index;
            InvalidateOtherLayers();
            UpdateActiveLayerBinding();
            RecompositeGpuLayers();
            ApplyOverlayParametersToMeshes();
            NotifyLayerSelected(index);
        }

        public void SetActiveLayer(int index)
        {
            SelectLayer(index);
        }

        public void ClearCurrentLayer()
        {
            RecordInitialSnapshot();
            var layer = ActiveLayer;
            if (layer != null)
            {
                layer.GpuData = new byte[CanvasSize.X * CanvasSize.Y * 8];
                layer.Clear();
                var rd = RenderingServer.GetRenderingDevice();
                if (rd != null && layer.LayerRid.IsValid && rd.TextureIsValid(layer.LayerRid))
                {
                    rd.TextureClear(layer.LayerRid, new Color(0, 0, 0, 0), 0, 1, 0, 1);
                }
            }
            InvalidateOtherLayers();
            RecompositeGpuLayers();
            ApplyOverlayParametersToMeshes();
            RecordUndoSnapshot();
            NotifyStackChanged();
            GD.Print("[SkinLayerManager] Cleared active layer paint.");
        }

        public void ClearActiveLayer()
        {
            ClearCurrentLayer();
        }

        // --- Undo / Redo Pipeline ---
        public class LayerSnapshotInfo
        {
            public string Name;
            public float Opacity = 1.0f;
            public bool IsVisible = true;
            public LayerBlendMode BlendMode = LayerBlendMode.Normal;
            public bool IsLocked = false;
            public bool IsAlphaLocked = false;
            public byte[] CompressedData;
            public byte[] PendingRawData;
        }

        public class LayerPaintSnapshot
        {
            public int ActiveLayerIndex;
            public int UncompressedLength;
            public List<LayerSnapshotInfo> LayerInfos = new();
            public Dictionary<int, byte[]> CompressedLayerData = new();
            public Dictionary<int, byte[]> PendingRawLayerData = new();
            public byte[] CompressedBaseAtlasData;
            public byte[] PendingRawBaseAtlasData;
        }

        private static byte[] CompressBuffer(byte[] raw, int length)
        {
            if (raw == null || length <= 0) return Array.Empty<byte>();
            using var ms = new System.IO.MemoryStream(Math.Max(65536, length / 8));
            using (var ds = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            {
                ds.Write(raw, 0, length);
            }
            return ms.ToArray();
        }

        private static byte[] CompressBuffer(byte[] raw)
        {
            return CompressBuffer(raw, raw != null ? raw.Length : 0);
        }

        private static byte[] DecompressBuffer(byte[] compressed, int uncompressedLength)
        {
            if (compressed == null || compressed.Length == 0) return new byte[uncompressedLength];
            byte[] decompressed = new byte[uncompressedLength];
            using var ms = new System.IO.MemoryStream(compressed);
            using var ds = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionMode.Decompress);
            int totalRead = 0;
            while (totalRead < uncompressedLength)
            {
                int bytesRead = ds.Read(decompressed, totalRead, uncompressedLength - totalRead);
                if (bytesRead == 0) break;
                totalRead += bytesRead;
            }
            return decompressed;
        }

        private readonly List<LayerPaintSnapshot> _undoStack = new();
        private readonly List<LayerPaintSnapshot> _redoStack = new();
        private const int MaxUndoSnapshots = 10;

        public bool CanUndo => _fastUndoStack.Count > 0 || _undoStack.Count > 1;
        public bool CanRedo => _fastRedoStack.Count > 0 || _redoStack.Count > 0;

        /// <summary>
        /// Clears all undo and redo history snapshots and invalidates cached atlas buffers.
        /// Invoked when unloading or switching heroes to prevent strokes from leaking across characters.
        /// </summary>
        public void ClearHistory()
        {
            _undoStack.Clear();
            _redoStack.Clear();
            ClearFastUndoRedo();
            _compositeBuffer = null;
            _baseAtlasBuffer = null;
            _hasPopulatedBaseAtlasBuffer = false;
            NotifyStackChanged();
        }

        public void EnsureInitialUndoSnapshot()
        {
            RecordInitialSnapshot();
        }

        public void RecordInitialSnapshot()
        {
            if (_undoStack.Count == 0)
            {
                RecordUndoSnapshot();
            }
        }

        public void RecordUndoSnapshot(int? targetLayerOnly = null)
        {
            if (_layers.Count == 0 && _baseAtlasBuffer == null) return;

            EnsureCpuSynced();

            int atlasW = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int atlasH = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            int bufferLen = atlasW * atlasH * 8;

            var snap = new LayerPaintSnapshot
            {
                ActiveLayerIndex = _activeLayerIndex,
                UncompressedLength = bufferLen
            };

            int maxDim = Math.Max(CanvasSize.X, CanvasSize.Y);
            int maxSnapshots = maxDim >= 4096 ? 3 : (maxDim >= 2048 ? 6 : MaxUndoSnapshots);

            LayerPaintSnapshot prevSnap = _undoStack.Count > 0 ? _undoStack[^1] : null;

            for (int i = 0; i < _layers.Count; i++)
            {
                var layer = _layers[i];
                var info = new LayerSnapshotInfo
                {
                    Name = layer.Name,
                    Opacity = layer.Opacity,
                    IsVisible = layer.IsVisible,
                    BlendMode = layer.BlendMode,
                    IsLocked = layer.IsLocked,
                    IsAlphaLocked = layer.IsAlphaLocked
                };

                if (layer.GpuData == null || layer.GpuData.Length == 0 || layer.IsBlank())
                {
                    info.CompressedData = Array.Empty<byte>();
                    snap.CompressedLayerData[i] = Array.Empty<byte>();
                    snap.LayerInfos.Add(info);
                    continue;
                }

                if (targetLayerOnly.HasValue && targetLayerOnly.Value != i && prevSnap != null && i < prevSnap.LayerInfos.Count)
                {
                    var prevInfo = prevSnap.LayerInfos[i];
                    lock (prevSnap)
                    {
                        if (prevInfo.PendingRawData != null)
                        {
                            byte[] rawCopy = new byte[bufferLen];
                            Buffer.BlockCopy(prevInfo.PendingRawData, 0, rawCopy, 0, Math.Min(bufferLen, prevInfo.PendingRawData.Length));
                            info.PendingRawData = rawCopy;
                            snap.PendingRawLayerData[i] = rawCopy;
                        }
                        else if (prevInfo.CompressedData != null)
                        {
                            info.CompressedData = prevInfo.CompressedData;
                            snap.CompressedLayerData[i] = prevInfo.CompressedData;
                        }
                    }
                }
                else
                {
                    int layerIdx = i;
                    int dataLen = layer.GpuData.Length;
                    byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(dataLen);
                    Buffer.BlockCopy(layer.GpuData, 0, rented, 0, dataLen);
                    info.PendingRawData = rented;
                    snap.PendingRawLayerData[layerIdx] = rented;

                    System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            var compressed = CompressBuffer(rented, dataLen);
                            lock (snap)
                            {
                                info.CompressedData = compressed;
                                info.PendingRawData = null;
                                snap.CompressedLayerData[layerIdx] = compressed;
                                snap.PendingRawLayerData.Remove(layerIdx);
                            }
                        }
                        finally
                        {
                            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
                        }
                    });
                }

                snap.LayerInfos.Add(info);
            }

            bool editingBaseLayer = (targetLayerOnly == BaseTextureLayerIndex) || (!targetLayerOnly.HasValue && _activeLayerIndex == BaseTextureLayerIndex);
            if (editingBaseLayer && _baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen)
            {
                byte[] baseCopy = new byte[bufferLen];
                Buffer.BlockCopy(_baseAtlasBuffer, 0, baseCopy, 0, bufferLen);
                snap.PendingRawBaseAtlasData = baseCopy;

                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    lock (snap)
                    {
                        if (snap.PendingRawBaseAtlasData != null)
                        {
                            snap.CompressedBaseAtlasData = CompressBuffer(snap.PendingRawBaseAtlasData, snap.UncompressedLength);
                            snap.PendingRawBaseAtlasData = null;
                        }
                    }
                });
            }

            _undoStack.Add(snap);
            if (_undoStack.Count > maxSnapshots + 1)
            {
                var removed = _undoStack[0];
                _undoStack.RemoveAt(0);
                removed.PendingRawLayerData.Clear();
                removed.CompressedLayerData.Clear();
                if (removed.LayerInfos != null)
                {
                    foreach (var inf in removed.LayerInfos)
                    {
                        inf.PendingRawData = null;
                        inf.CompressedData = null;
                    }
                    removed.LayerInfos.Clear();
                }
            }
            _redoStack.Clear();
            ClearFastUndoRedo();
        }

        public byte[] GetAtlasDataSnapshot()
        {
            EnsureCpuSynced();
            var layer = ActiveLayer;
            if (layer != null && layer.GpuData != null)
            {
                return layer.GpuData;
            }

            if (_activeAtlasManager == null || !GodotObject.IsInstanceValid(_activeAtlasManager)) return null;
            var ridVal = _activeAtlasManager.Get("atlas_texture_rid");
            if (ridVal.VariantType != Variant.Type.Rid) return null;
            Rid rid = ridVal.AsRid();
            var rd = RenderingServer.GetRenderingDevice();
            if (!rid.IsValid || rd == null) return null;
            return rd.TextureGetData(rid, 0);
        }

        private byte[] _preStrokeShadowBuffer;

        public byte[] GetPreStrokeSnapshot()
        {
            EnsureCpuSynced();
            var layer = ActiveLayer;
            if (layer == null || layer.GpuData == null || layer.GpuData.Length == 0)
            {
                return null;
            }

            int len = layer.GpuData.Length;
            if (_preStrokeShadowBuffer == null || _preStrokeShadowBuffer.Length != len)
            {
                _preStrokeShadowBuffer = new byte[len];
            }

            Buffer.BlockCopy(layer.GpuData, 0, _preStrokeShadowBuffer, 0, len);
            return _preStrokeShadowBuffer;
        }

        public void Undo()
        {
            if (TryGpuUndo())
            {
                RecompositeGpuLayers();
                NotifyStackChanged();
                NotifyLayerSelected(_activeLayerIndex);
                GD.Print("[SkinLayerManager] Instant GPU VRAM Undo performed (0.05ms).");
                return;
            }

            if (_undoStack.Count <= 1)
            {
                GD.Print("[SkinLayerManager] No undo states available.");
                return;
            }

            var current = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            _redoStack.Add(current);

            var previous = _undoStack[^1];
            RestoreSnapshot(previous);
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            NotifyStackChanged();
            NotifyLayerSelected(_activeLayerIndex);
            GD.Print($"[SkinLayerManager] Undo performed. Remaining undo steps: {_undoStack.Count - 1}");
        }

        public void Redo()
        {
            if (TryGpuRedo())
            {
                NotifyStackChanged();
                NotifyLayerSelected(_activeLayerIndex);
                GD.Print("[SkinLayerManager] Fast Redo performed.");
                return;
            }
            if (_redoStack.Count == 0)
            {
                GD.Print("[SkinLayerManager] No redo states available.");
                return;
            }

            var next = _redoStack[^1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            _undoStack.Add(next);

            RestoreSnapshot(next);
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            NotifyStackChanged();
            NotifyLayerSelected(_activeLayerIndex);
            GD.Print($"[SkinLayerManager] Redo performed. Remaining redo steps: {_redoStack.Count}");
        }

        private void RestoreSnapshot(LayerPaintSnapshot snapshot)
        {
            if (snapshot == null) return;

            int preservedActiveLayer = _activeLayerIndex;

            var rd = RenderingServer.GetRenderingDevice();
            int uncompressedLen = snapshot.UncompressedLength > 0 
                ? snapshot.UncompressedLength 
                : (CanvasSize.X * CanvasSize.Y * 8);

            if (snapshot.LayerInfos != null)
            {
                // Synchronize layer list count to match the snapshot
                while (_layers.Count < snapshot.LayerInfos.Count)
                {
                    var newL = new SkinLayer();
                    newL.Initialize($"Paint Layer {_layers.Count + 1}", CanvasSize, false, _compositeShader, _dabShader, null);
                    newL.GpuData = new byte[CanvasSize.X * CanvasSize.Y * 8];
                    newL.LayerRid = CreateLayerGpuTexture(CanvasSize.X, CanvasSize.Y, null);
                    _layers.Add(newL);
                }

                while (_layers.Count > snapshot.LayerInfos.Count)
                {
                    int lastIdx = _layers.Count - 1;
                    _layers[lastIdx].CleanUp();
                    _layers.RemoveAt(lastIdx);
                }

                for (int i = 0; i < snapshot.LayerInfos.Count; i++)
                {
                    var info = snapshot.LayerInfos[i];
                    var l = _layers[i];

                    l.Name = info.Name;
                    l.SetOpacity(info.Opacity);
                    l.SetVisibility(info.IsVisible);
                    l.SetBlendMode(info.BlendMode);
                    l.IsLocked = info.IsLocked;
                    l.IsAlphaLocked = info.IsAlphaLocked;

                    byte[] rawData = null;
                    lock (snapshot)
                    {
                        if (info.PendingRawData != null)
                        {
                            rawData = new byte[uncompressedLen];
                            Buffer.BlockCopy(info.PendingRawData, 0, rawData, 0, Math.Min(uncompressedLen, info.PendingRawData.Length));
                        }
                        else if (info.CompressedData != null)
                        {
                            rawData = DecompressBuffer(info.CompressedData, uncompressedLen);
                        }
                    }

                    if (rawData != null && rawData.Length == uncompressedLen)
                    {
                        l.GpuData = rawData;
                        l.IsCpuSynced = true;
                        if (rd != null && l.LayerRid.IsValid && rd.TextureIsValid(l.LayerRid))
                        {
                            rd.TextureUpdate(l.LayerRid, 0, l.GpuData);
                        }
                    }
                    else if (l.GpuData != null)
                    {
                        Array.Clear(l.GpuData, 0, l.GpuData.Length);
                        l.IsCpuSynced = true;
                        if (rd != null && l.LayerRid.IsValid && rd.TextureIsValid(l.LayerRid))
                        {
                            rd.TextureClear(l.LayerRid, new Color(0, 0, 0, 0), 0, 1, 0, 1);
                        }
                    }
                }
            }
            else
            {
                // Fallback for legacy snapshots
                for (int i = 0; i < _layers.Count; i++)
                {
                    var l = _layers[i];
                    byte[] rawData = null;
                    lock (snapshot)
                    {
                        if (snapshot.PendingRawLayerData.TryGetValue(i, out var pending))
                        {
                            rawData = new byte[uncompressedLen];
                            Buffer.BlockCopy(pending, 0, rawData, 0, Math.Min(uncompressedLen, pending.Length));
                        }
                        else if (snapshot.CompressedLayerData.TryGetValue(i, out var compressedData))
                        {
                            rawData = DecompressBuffer(compressedData, uncompressedLen);
                        }
                    }

                    if (rawData != null)
                    {
                        l.GpuData = rawData;
                        l.IsCpuSynced = true;
                        if (rd != null && l.LayerRid.IsValid && rd.TextureIsValid(l.LayerRid))
                        {
                            rd.TextureUpdate(l.LayerRid, 0, l.GpuData);
                        }
                    }
                    else if (l.GpuData != null)
                    {
                        Array.Clear(l.GpuData, 0, l.GpuData.Length);
                        l.IsCpuSynced = true;
                        if (rd != null && l.LayerRid.IsValid && rd.TextureIsValid(l.LayerRid))
                        {
                            rd.TextureClear(l.LayerRid, new Color(0, 0, 0, 0), 0, 1, 0, 1);
                        }
                    }
                }
            }

            lock (snapshot)
            {
                if (snapshot.PendingRawBaseAtlasData != null)
                {
                    _baseAtlasBuffer = new byte[uncompressedLen];
                    Buffer.BlockCopy(snapshot.PendingRawBaseAtlasData, 0, _baseAtlasBuffer, 0, Math.Min(uncompressedLen, snapshot.PendingRawBaseAtlasData.Length));
                    _hasPopulatedBaseAtlasBuffer = true;
                    if (_baseLayer != null) _baseLayer.GpuData = _baseAtlasBuffer;
                    SyncBaseTextureToGpu();
                }
                else if (snapshot.CompressedBaseAtlasData != null && snapshot.CompressedBaseAtlasData.Length > 0)
                {
                    _baseAtlasBuffer = DecompressBuffer(snapshot.CompressedBaseAtlasData, uncompressedLen);
                    _hasPopulatedBaseAtlasBuffer = true;
                    if (_baseLayer != null) _baseLayer.GpuData = _baseAtlasBuffer;
                    SyncBaseTextureToGpu();
                }
            }

            if (snapshot.ActiveLayerIndex == BaseTextureLayerIndex || _layers.Count == 0)
            {
                _activeLayerIndex = BaseTextureLayerIndex;
            }
            else if (_layers.Count > 0)
            {
                _activeLayerIndex = Math.Clamp(snapshot.ActiveLayerIndex, 0, _layers.Count - 1);
            }

            InvalidateOtherLayers();
            UpdateActiveLayerBinding();
            ApplyOverlayParametersToMeshes();
            NotifyLayersReordered();
            NotifyStackChanged();
            NotifyLayerSelected(_activeLayerIndex);
        }

        // --- Overlay Shading & Blend Modes ---
        private readonly List<MeshInstance3D> _registeredSubmeshes = new();
        public IReadOnlyList<MeshInstance3D> RegisteredSubmeshes => _registeredSubmeshes;

        public void RegisterSubmesh(MeshInstance3D mesh)
        {
            if (mesh != null && !_registeredSubmeshes.Contains(mesh))
            {
                _registeredSubmeshes.Add(mesh);
            }
        }

        public void ClearRegisteredSubmeshes()
        {
            _registeredSubmeshes.Clear();
        }

        private int _currentOverlayBlendMode = 0;
        private float _currentOverlayOpacity = 1.0f;

        public int OverlayBlendMode => _currentOverlayBlendMode;
        public float OverlayOpacity => _currentOverlayOpacity;

        public void SetOverlayBlendMode(int blendMode)
        {
            _currentOverlayBlendMode = blendMode;
            if (ActiveLayer != null)
            {
                ActiveLayer.SetBlendMode((LayerBlendMode)blendMode);
            }
            ApplyOverlayParametersToMeshes();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            NotifyStackChanged();
        }

        public void SetOverlayOpacity(float opacity)
        {
            _currentOverlayOpacity = Mathf.Clamp(opacity, 0.0f, 1.0f);
            if (ActiveLayer != null)
            {
                ActiveLayer.SetOpacity(opacity);
            }
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            NotifyStackChanged();
        }

        private Texture2D _selectionMaskTexture;
        private bool _showSelectionMask = false;
        private bool _showStencilPattern = true;

        public void SetSelectionMaskOverlay(Texture2D maskTexture, bool show, bool showPattern = true)
        {
            _selectionMaskTexture = maskTexture;
            _showSelectionMask = show;
            _showStencilPattern = showPattern;
            ApplyOverlayParametersToMeshes();
        }

        /// <summary>
        /// Copies the surface response of the authentic base material (normal map, AO, roughness, metallic, specular,
        /// UV1 transform) into the lit overlay shader so painted pixels are shaded exactly like the unpainted base.
        /// StandardMaterial3D bases are mirrored 1:1; Source 2 ShaderMaterial bases (source2_pbr family) use the
        /// hemi-octahedron normal / blue-channel roughness path.
        /// </summary>
        public static bool IsTextureRenderReady(Texture2D tex)
        {
            if (tex == null || !GodotObject.IsInstanceValid(tex)) return false;
            if (tex is Texture2Drd trd)
            {
                var rd = RenderingServer.GetRenderingDevice();
                return trd.TextureRdRid.IsValid && rd != null && rd.TextureIsValid(trd.TextureRdRid);
            }
            return true;
        }

        private static void ApplyBasePbrToOverlay(ShaderMaterial overlayMat, Material baseMat)
        {
            if (overlayMat == null) return;

            if (baseMat is StandardMaterial3D std)
            {
                bool hasNormal = std.NormalEnabled && std.NormalTexture != null;
                overlayMat.SetShaderParameter("use_normal_map", hasNormal);
                overlayMat.SetShaderParameter("normal_is_source2", false);
                overlayMat.SetShaderParameter("normal_texture", hasNormal ? std.NormalTexture : null);
                overlayMat.SetShaderParameter("normal_scale", std.NormalScale);

                bool hasAo = std.AOEnabled && std.AOTexture != null;
                overlayMat.SetShaderParameter("use_ao_texture", hasAo);
                overlayMat.SetShaderParameter("ao_texture", hasAo ? std.AOTexture : null);
                overlayMat.SetShaderParameter("ao_light_affect", std.AOLightAffect);

                overlayMat.SetShaderParameter("roughness", std.Roughness);
                overlayMat.SetShaderParameter("metallic", std.Metallic);
                overlayMat.SetShaderParameter("specular", std.MetallicSpecular);
                overlayMat.SetShaderParameter("uv1_scale", std.Uv1Scale);
                overlayMat.SetShaderParameter("uv1_offset", std.Uv1Offset);
                overlayMat.SetShaderParameter("use_vertex_color", std.VertexColorUseAsAlbedo);
            }
            else if (baseMat is ShaderMaterial sm)
            {
                var norm = sm.GetShaderParameter("g_tNormalRoughness");
                bool hasNormal = norm.VariantType == Variant.Type.Object && norm.AsGodotObject() is Texture2D;
                overlayMat.SetShaderParameter("use_normal_map", hasNormal);
                overlayMat.SetShaderParameter("normal_is_source2", hasNormal);
                overlayMat.SetShaderParameter("normal_texture", hasNormal ? (Texture2D)norm.AsGodotObject() : null);
                var nmd = sm.GetShaderParameter("normal_map_depth");
                overlayMat.SetShaderParameter("normal_scale", nmd.VariantType == Variant.Type.Float ? nmd.AsSingle() : 1.0f);

                var ao = sm.GetShaderParameter("g_tAmbientOcclusion");
                bool hasAo = ao.VariantType == Variant.Type.Object && ao.AsGodotObject() is Texture2D;
                overlayMat.SetShaderParameter("use_ao_texture", hasAo);
                overlayMat.SetShaderParameter("ao_texture", hasAo ? (Texture2D)ao.AsGodotObject() : null);
                overlayMat.SetShaderParameter("ao_light_affect", 0.0f);

                var rough = sm.GetShaderParameter("roughness");
                overlayMat.SetShaderParameter("roughness", rough.VariantType == Variant.Type.Float ? rough.AsSingle() : 1.0f);
                var met = sm.GetShaderParameter("metallic");
                overlayMat.SetShaderParameter("metallic", met.VariantType == Variant.Type.Float ? met.AsSingle() : 0.0f);
                overlayMat.SetShaderParameter("specular", 0.5f);
                overlayMat.SetShaderParameter("uv1_scale", Vector3.One);
                overlayMat.SetShaderParameter("uv1_offset", Vector3.Zero);
                overlayMat.SetShaderParameter("use_vertex_color", false);
            }
        }

        private static Texture2D ExtractMeshBaseTexture(MeshInstance3D mesh)
        {
            if (mesh == null) return null;
            int sCount = mesh.Mesh != null ? mesh.Mesh.GetSurfaceCount() : 1;
            for (int s = 0; s < sCount; s++)
            {
                var origMat = mesh.GetSurfaceOverrideMaterial(s)
                           ?? (mesh.Mesh != null ? mesh.Mesh.SurfaceGetMaterial(s) : null)
                           ?? mesh.MaterialOverride;
                if (origMat != null)
                {
                    var baseTex = ExtractBaseTexture(origMat);
                    if (baseTex != null) return baseTex;
                }
            }
            return null;
        }

        private void SyncPass1MaterialBaseOverride(MeshInstance3D mesh, bool hasEditedBase, Texture2D baseResTex, bool enableAlphaCutout, out bool overlayShouldRenderBase)
        {
            overlayShouldRenderBase = true;
            if (mesh == null || !GodotObject.IsInstanceValid(mesh)) return;

            bool validOverride = hasEditedBase && baseResTex != null && IsTextureRenderReady(baseResTex);

            void ApplyToMaterial(Material mat)
            {
                if (mat == null || !GodotObject.IsInstanceValid(mat)) return;
                if (mat is StandardMaterial3D stdMat)
                {
                    if (validOverride)
                    {
                        if (!stdMat.HasMeta("OrigTransparency"))
                        {
                            // Guard against double-hiding clobbering the authentic original alpha with 0.0f
                            // when the material is already in the Pass-1-hidden state (scissor=1.0, alpha=0.0).
                            bool alreadyHidden = stdMat.AlphaScissorThreshold >= 0.999f && stdMat.AlbedoColor.A <= 0.002f;
                            var origTransp = alreadyHidden && stdMat.HasMeta("SourceTransparencyMode")
                                ? (BaseMaterial3D.TransparencyEnum)stdMat.GetMeta("SourceTransparencyMode").AsInt32()
                                : stdMat.Transparency;
                            float origScissor = alreadyHidden ? 0.5f : stdMat.AlphaScissorThreshold;
                            float origAlpha = alreadyHidden ? 1.0f : stdMat.AlbedoColor.A;
                            stdMat.SetMeta("OrigTransparency", (int)origTransp);
                            stdMat.SetMeta("OrigAlphaScissorThreshold", origScissor);
                            stdMat.SetMeta("OrigAlbedoAlpha", origAlpha);
                        }
                        stdMat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                        stdMat.AlphaScissorThreshold = 1.0f;
                        var c = stdMat.AlbedoColor;
                        stdMat.AlbedoColor = new Color(c.R, c.G, c.B, 0.0f);
                    }
                    else if (stdMat.HasMeta("OrigTransparency"))
                    {
                        stdMat.Transparency = (BaseMaterial3D.TransparencyEnum)stdMat.GetMeta("OrigTransparency").AsInt32();
                        stdMat.AlphaScissorThreshold = stdMat.GetMeta("OrigAlphaScissorThreshold").AsSingle();
                        var c = stdMat.AlbedoColor;
                        float origA = stdMat.GetMeta("OrigAlbedoAlpha").AsSingle();
                        stdMat.AlbedoColor = new Color(c.R, c.G, c.B, origA);
                        stdMat.RemoveMeta("OrigTransparency");
                        stdMat.RemoveMeta("OrigAlphaScissorThreshold");
                        stdMat.RemoveMeta("OrigAlbedoAlpha");
                    }
                    else if (stdMat.AlphaScissorThreshold >= 0.999f && stdMat.AlbedoColor.A <= 0.002f)
                    {
                        // Defensive recovery: Pass 1 was left hidden without OrigTransparency metadata.
                        stdMat.Transparency = stdMat.HasMeta("SourceTransparencyMode")
                            ? (BaseMaterial3D.TransparencyEnum)stdMat.GetMeta("SourceTransparencyMode").AsInt32()
                            : BaseMaterial3D.TransparencyEnum.Alpha;
                        stdMat.AlphaScissorThreshold = 0.5f;
                        var c = stdMat.AlbedoColor;
                        stdMat.AlbedoColor = new Color(c.R, c.G, c.B, 1.0f);
                    }
                }
                else if (mat is ShaderMaterial shMat)
                {
                    if (validOverride)
                    {
                        if (!shMat.HasMeta("OrigAlphaScissorThreshold"))
                        {
                            var prev = shMat.GetShaderParameter("alpha_scissor_threshold");
                            shMat.SetMeta("OrigAlphaScissorThreshold", prev.VariantType == Variant.Type.Float ? prev.AsSingle() : 0.0f);
                        }
                        shMat.SetShaderParameter("has_painter_base_override", true);
                        shMat.SetShaderParameter("painter_base_texture", baseResTex);
                        if (enableAlphaCutout)
                        {
                            shMat.SetShaderParameter("alpha_scissor_threshold", AlphaCutoutThreshold);
                        }
                        else
                        {
                            float origT = shMat.GetMeta("OrigAlphaScissorThreshold").AsSingle();
                            shMat.SetShaderParameter("alpha_scissor_threshold", origT);
                        }
                    }
                    else
                    {
                        shMat.SetShaderParameter("has_painter_base_override", false);
                        shMat.SetShaderParameter("painter_base_texture", (Texture2D)null);
                        if (shMat.HasMeta("OrigAlphaScissorThreshold"))
                        {
                            float origT = shMat.GetMeta("OrigAlphaScissorThreshold").AsSingle();
                            shMat.SetShaderParameter("alpha_scissor_threshold", origT);
                            shMat.RemoveMeta("OrigAlphaScissorThreshold");
                        }
                    }

                    if (shMat.NextPass is ShaderMaterial nextSh)
                    {
                        nextSh.SetShaderParameter("has_painter_base_override", validOverride);
                        nextSh.SetShaderParameter("painter_base_texture", validOverride ? baseResTex : (Texture2D)null);
                        nextSh.SetShaderParameter("alpha_scissor_threshold", (validOverride && enableAlphaCutout) ? AlphaCutoutThreshold : 0.0f);
                    }
                }
            }

            int sCount = mesh.Mesh != null ? mesh.Mesh.GetSurfaceCount() : 1;
            for (int s = 0; s < sCount; s++)
            {
                var surfMat = mesh.GetSurfaceOverrideMaterial(s)
                           ?? (mesh.Mesh != null ? mesh.Mesh.SurfaceGetMaterial(s) : null)
                           ?? mesh.MaterialOverride;
                ApplyToMaterial(surfMat);
                if (s == 0 && surfMat is ShaderMaterial surfSh)
                {
                    string shPath = surfSh.Shader?.ResourcePath ?? "";
                    if (shPath.Contains("toon_shader", StringComparison.OrdinalIgnoreCase))
                    {
                        overlayShouldRenderBase = false;
                    }
                }
            }

            if (MeshHierarchy?.Submeshes != null)
            {
                foreach (var sub in MeshHierarchy.Submeshes)
                {
                    if (sub?.Mesh == mesh)
                    {
                        ApplyToMaterial(sub.OriginalMaterial);
                        ApplyToMaterial(sub.ToonMaterial);
                        if (sub.OutlineMaterial != null)
                        {
                            sub.OutlineMaterial.SetShaderParameter("has_painter_base_override", validOverride);
                            sub.OutlineMaterial.SetShaderParameter("painter_base_texture", validOverride ? baseResTex : (Texture2D)null);
                            sub.OutlineMaterial.SetShaderParameter("alpha_scissor_threshold", (validOverride && enableAlphaCutout) ? AlphaCutoutThreshold : 0.0f);
                        }
                    }
                }
            }
        }

        public void ApplyOverlayParametersToMeshes()
        {
            void ConfigureMeshOverlay(MeshInstance3D mesh)
            {
                if (mesh == null || !GodotObject.IsInstanceValid(mesh) || !HeroMeshHierarchy.IsAuthenticHeroMesh(mesh)) return;
                if (mesh.Mesh == null || mesh.Mesh.GetSurfaceCount() == 0)
                {
                    mesh.Layers &= ~(uint)(1 << 20);
                    if (mesh.MaterialOverlay != null)
                    {
                        mesh.MaterialOverlay = null;
                    }
                    return;
                }
                if (mesh.HasMeta("IsHiddenComposite") || !mesh.Visible)
                {
                    mesh.Layers &= ~(uint)(1 << 20);
                    return;
                }

                string mLower = mesh.Name.ToString().ToLowerInvariant();
                string matKey = GetMaterialKey(mesh);
                var checkMat = HeroMeshHierarchy.GetAuthenticMaterial(mesh, 0)
                           ?? mesh.GetSurfaceOverrideMaterial(0)
                           ?? (mesh.Mesh != null && mesh.Mesh.GetSurfaceCount() > 0 ? mesh.Mesh.SurfaceGetMaterial(0) : null)
                           ?? mesh.MaterialOverride;

                if (DeadlockPlayground.Materials.DeadlockMaterialResolver.ShouldPreserveOriginalMaterial(mesh.Name, matKey, checkMat) ||
                    mLower.Contains("sparkle") || mLower.Contains("ghost_glow") || mLower.Contains("outline"))
                {
                    mesh.Layers &= ~(uint)(1 << 20);
                    if (mesh.MaterialOverlay != null)
                    {
                        mesh.MaterialOverlay = null;
                    }
                    return;
                }

                string targetMatKey = GetMaterialKey(_targetMesh);
                string meshMatKey = GetMaterialKey(mesh);
                bool isTarget = (mesh == _targetMesh) || (!string.IsNullOrEmpty(targetMatKey) && targetMatKey == meshMatKey);

                if (isTarget)
                {
                    var mat = mesh.MaterialOverlay as ShaderMaterial;
                    if (mat == null && _activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
                    {
                        try
                        {
                            _activeAtlasManager.Call("apply_to_mesh", mesh);
                            mat = mesh.MaterialOverlay as ShaderMaterial;
                        }
                        catch { }
                    }

                    if (mat != null)
                    {
                        if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
                        {
                            var activeRes = _activeAtlasManager.Get("active_layer_resource");
                            var actTex = (activeRes.VariantType == Variant.Type.Object && activeRes.AsGodotObject() is Texture2D at && IsTextureRenderReady(at))
                                ? at
                                : null;
                            mat.SetShaderParameter("active_layer_texture", actTex);

                            var atlasRes = _activeAtlasManager.Get("atlas_texture_resource");
                            var atlTex = (atlasRes.VariantType == Variant.Type.Object && atlasRes.AsGodotObject() is Texture2D al && IsTextureRenderReady(al))
                                ? al
                                : null;
                            mat.SetShaderParameter("overlay_texture", atlTex);

                            var aboveRes = _activeAtlasManager.Get("composite_above_resource");
                            var abvTex = (aboveRes.VariantType == Variant.Type.Object && aboveRes.AsGodotObject() is Texture2D ab && IsTextureRenderReady(ab))
                                ? ab
                                : null;
                            mat.SetShaderParameter("overlay_above_texture", abvTex);
                        }

                        mat.SetShaderParameter("layer_opacity", ActiveLayer?.Opacity ?? 1.0f);
                        mat.SetShaderParameter("active_layer_visible", !IsBaseTextureActive && (ActiveLayer?.IsVisible ?? true));
                        mat.SetShaderParameter("active_layer_opacity", ActiveLayer?.Opacity ?? 1.0f);
                        mat.SetShaderParameter("blend_mode", (int)(ActiveLayer?.BlendMode ?? LayerBlendMode.Normal));
                        mat.SetShaderParameter("is_paint_target", mesh == _targetMesh);
                        mat.SetShaderParameter("atlas_index", 0);
                        bool effPreserve = PreserveBaseAlpha || (!IsBaseTextureActive && ActiveLayer != null && ActiveLayer.ClipToBaseAlpha);
                        mat.SetShaderParameter("preserve_base_alpha", effPreserve);

                        bool isNonColorChannel = ActiveTextureChannel != MaterialTextureChannel.Color;
                        MaterialPaintingContext colorCtx = null;
                        if (isNonColorChannel)
                        {
                            _materialContexts.TryGetValue(StripChannelSuffix(meshMatKey), out colorCtx);
                        }

                        bool hasEdBase = isNonColorChannel
                            ? (colorCtx != null && (colorCtx.HasBaseTextureEdits || colorCtx.HasBaseAlphaEdits))
                            : (HasBaseTextureEdits || HasBaseAlphaEdits || IsBaseTextureActive);
                        Texture2D baseResTex = isNonColorChannel
                            ? (hasEdBase ? (colorCtx.BakedColorOverrideTexture ?? colorCtx.BakedEditedBaseTexture) : null)
                            : (hasEdBase ? GetBaseTextureResource() : null);
                        bool baseResReady = IsTextureRenderReady(baseResTex);
                        bool baseHasSourceAlpha = (checkMat is StandardMaterial3D checkStd &&
                            (checkStd.Transparency != BaseMaterial3D.TransparencyEnum.Disabled ||
                             (checkStd.HasMeta("OrigTransparency") && checkStd.GetMeta("OrigTransparency").AsInt32() != (int)BaseMaterial3D.TransparencyEnum.Disabled) ||
                             (checkStd.HasMeta("SourceTransparencyMode") && checkStd.GetMeta("SourceTransparencyMode").AsInt32() != (int)BaseMaterial3D.TransparencyEnum.Disabled)));
                        bool enableCutout = baseHasSourceAlpha || (isNonColorChannel
                            ? (colorCtx != null && (colorCtx.EnableAlphaTransparency || colorCtx.HasBaseAlphaEdits))
                            : (EnableAlphaTransparency || HasBaseAlphaEdits));
                        SyncPass1MaterialBaseOverride(mesh, hasEdBase && baseResReady, baseResTex, enableCutout, out bool overlayRendersBase);
                        mat.SetShaderParameter("has_edited_base_texture", hasEdBase && baseResReady);
                        mat.SetShaderParameter("overlay_renders_base_texture", overlayRendersBase);
                        mat.SetShaderParameter("base_atlas_texture", (!isNonColorChannel && baseResReady) ? baseResTex : (Texture2D)null);
                        mat.SetShaderParameter("enable_alpha_cutout", enableCutout);
                        mat.SetShaderParameter("alpha_cutout_threshold", AlphaCutoutThreshold);

                        if (_showSelectionMask && _selectionMaskTexture != null)
                        {
                            mat.SetShaderParameter("selection_mask", _selectionMaskTexture);
                            mat.SetShaderParameter("show_selection_mask", true);
                            mat.SetShaderParameter("show_stencil_pattern", _showStencilPattern);
                        }
                        else
                        {
                            mat.SetShaderParameter("show_selection_mask", false);
                            mat.SetShaderParameter("show_stencil_pattern", false);
                            mat.SetShaderParameter("selection_mask", (Texture2D)null);
                        }

                        Texture2D baseTex = ExtractMeshBaseTexture(mesh);
                        if (baseTex != null)
                        {
                            mat.SetShaderParameter("g_tColor", baseTex);
                        }
                        ApplyBasePbrToOverlay(mat, checkMat);
                        ApplyMultiChannelOverlayUniforms(mat, mesh, checkMat, meshMatKey);

                        mesh.Layers |= (uint)(1 << 20);
                    }
                    else
                    {
                        mesh.Layers |= (uint)(1 << 20);
                    }
                }
                else
                {
                    // Inactive material: keep showing its painted artwork in 3D viewport!
                    Texture2D inactiveCompositeTex = null;
                    Node inactiveAtlas = null;
                    bool hasActiveAtlas = _perMaterialAtlasManagers.TryGetValue(meshMatKey, out inactiveAtlas) && inactiveAtlas != null && GodotObject.IsInstanceValid(inactiveAtlas);

                    bool hasPaint = false;
                    MaterialPaintingContext inactiveCtx = null;
                    if (_materialContexts.TryGetValue(meshMatKey, out inactiveCtx))
                    {
                        hasPaint = inactiveCtx.HasAnyPaint();
                    }

                    if (hasPaint)
                    {
                        if (hasActiveAtlas)
                        {
                            var fullRes = inactiveAtlas.Get("full_composite_resource");
                            if (fullRes.VariantType == Variant.Type.Object && fullRes.AsGodotObject() is Texture2D fTex)
                            {
                                if (fTex is Texture2Drd texRd)
                                {
                                    var rd = RenderingServer.GetRenderingDevice();
                                    if (texRd.TextureRdRid.IsValid && rd != null && rd.TextureIsValid(texRd.TextureRdRid))
                                    {
                                        inactiveCompositeTex = fTex;
                                    }
                                }
                                else
                                {
                                    inactiveCompositeTex = fTex;
                                }
                            }
                            if (inactiveCompositeTex == null)
                            {
                                var texRes = inactiveAtlas.Get("atlas_texture_resource");
                                if (texRes.VariantType == Variant.Type.Object && texRes.AsGodotObject() is Texture2D aTex)
                                {
                                    if (aTex is Texture2Drd aTexRd)
                                    {
                                        var rd = RenderingServer.GetRenderingDevice();
                                        if (aTexRd.TextureRdRid.IsValid && rd != null && rd.TextureIsValid(aTexRd.TextureRdRid))
                                        {
                                            inactiveCompositeTex = aTex;
                                        }
                                    }
                                    else
                                    {
                                        inactiveCompositeTex = aTex;
                                    }
                                }
                            }
                        }

                        if (inactiveCompositeTex == null && inactiveCtx != null)
                        {
                            if (inactiveCtx.BakedCompositeTexture != null)
                            {
                                if (inactiveCtx.BakedCompositeTexture is Texture2Drd bTexRd)
                                {
                                    var rd = RenderingServer.GetRenderingDevice();
                                    if (bTexRd.TextureRdRid.IsValid && rd != null && rd.TextureIsValid(bTexRd.TextureRdRid))
                                    {
                                        inactiveCompositeTex = inactiveCtx.BakedCompositeTexture;
                                    }
                                }
                                else
                                {
                                    inactiveCompositeTex = inactiveCtx.BakedCompositeTexture;
                                }
                            }
                        }
                    }

                    if (hasPaint && inactiveCompositeTex != null)
                    {
                        var mat = mesh.MaterialOverlay as ShaderMaterial;
                        if (mat == null)
                        {
                            var overlayShader = GD.Load<Shader>("res://assets/shaders/painter/hero_painter_overlay.gdshader");
                            if (overlayShader != null)
                            {
                                mat = new ShaderMaterial { Shader = overlayShader };
                                mat.SetShaderParameter("position_in_atlas", Vector2.Zero);
                                mat.SetShaderParameter("size_in_atlas", Vector2.One);
                                mesh.MaterialOverlay = mat;
                            }
                        }

                        if (mat != null)
                        {
                            bool compReady = IsTextureRenderReady(inactiveCompositeTex);
                            bool inactHasEdBase = inactiveCtx != null && (inactiveCtx.HasBaseTextureEdits || inactiveCtx.HasBaseAlphaEdits);
                            Texture2D inactBaseTex = inactHasEdBase
                                ? ((hasActiveAtlas ? GetBaseTextureResourceForAtlas(inactiveAtlas) : null)
                                    ?? inactiveCtx.BakedEditedBaseTexture
                                    ?? inactiveCtx.BakedColorOverrideTexture)
                                : null;
                            bool inactBaseReady = IsTextureRenderReady(inactBaseTex);
                            bool inactBaseHasSourceAlpha = (checkMat is StandardMaterial3D inactStd &&
                                (inactStd.Transparency != BaseMaterial3D.TransparencyEnum.Disabled ||
                                 (inactStd.HasMeta("OrigTransparency") && inactStd.GetMeta("OrigTransparency").AsInt32() != (int)BaseMaterial3D.TransparencyEnum.Disabled) ||
                                 (inactStd.HasMeta("SourceTransparencyMode") && inactStd.GetMeta("SourceTransparencyMode").AsInt32() != (int)BaseMaterial3D.TransparencyEnum.Disabled)));
                            bool inactCutout = inactBaseHasSourceAlpha || (inactiveCtx != null && (inactiveCtx.EnableAlphaTransparency || inactiveCtx.HasBaseAlphaEdits));
                            SyncPass1MaterialBaseOverride(mesh, inactHasEdBase && inactBaseReady, inactBaseTex, inactCutout, out bool inactOverlayRendersBase);

                            mat.SetShaderParameter("overlay_texture", compReady ? inactiveCompositeTex : (Texture2D)null);
                            mat.SetShaderParameter("active_layer_texture", (Texture2D)null);
                            mat.SetShaderParameter("overlay_above_texture", (Texture2D)null);
                            mat.SetShaderParameter("base_atlas_texture", inactBaseReady ? inactBaseTex : (Texture2D)null);
                            mat.SetShaderParameter("has_edited_base_texture", inactHasEdBase && inactBaseReady);
                            mat.SetShaderParameter("overlay_renders_base_texture", inactOverlayRendersBase);
                            mat.SetShaderParameter("preserve_base_alpha", inactiveCtx != null ? inactiveCtx.PreserveBaseAlpha : PreserveBaseAlpha);
                            mat.SetShaderParameter("enable_alpha_cutout", inactCutout);
                            mat.SetShaderParameter("alpha_cutout_threshold", AlphaCutoutThreshold);
                            mat.SetShaderParameter("channel_color_override_texture", (Texture2D)null);
                            mat.SetShaderParameter("mask_preview_texture", (Texture2D)null);
                            mat.SetShaderParameter("active_layer_visible", false);
                            mat.SetShaderParameter("active_layer_opacity", 0.0f);
                            mat.SetShaderParameter("layer_opacity", 1.0f);
                            mat.SetShaderParameter("blend_mode", 0);
                            mat.SetShaderParameter("is_paint_target", false);
                            mat.SetShaderParameter("active_paint_channel", 0);
                            mat.SetShaderParameter("use_channel_color_override", false);
                            mat.SetShaderParameter("show_selection_mask", false);
                            mat.SetShaderParameter("show_stencil_pattern", false);

                            Texture2D baseTex = ExtractMeshBaseTexture(mesh);
                            if (baseTex != null && IsTextureRenderReady(baseTex))
                            {
                                mat.SetShaderParameter("g_tColor", baseTex);
                            }
                            ApplyBasePbrToOverlay(mat, checkMat);

                            mesh.Layers &= ~(uint)(1 << 20);
                        }
                    }
                    else
                    {
                        SyncPass1MaterialBaseOverride(mesh, false, null, false, out _);
                        // Inactive material has no paint or no valid composite texture: clear overlay!
                        mesh.Layers &= ~(uint)(1 << 20);
                        if (mesh.MaterialOverlay != null)
                        {
                            mesh.MaterialOverlay = null;
                        }
                    }
                }
            }

            foreach (var mesh in _registeredSubmeshes)
            {
                ConfigureMeshOverlay(mesh);
            }

            if (_currentHero != null && GodotObject.IsInstanceValid(_currentHero))
            {
                void ApplyToNode(Node node)
                {
                    if (node is MeshInstance3D mi)
                    {
                        RegisterSubmesh(mi);
                        ConfigureMeshOverlay(mi);
                    }
                    foreach (var child in node.GetChildren())
                    {
                        ApplyToNode(child);
                    }
                }

                ApplyToNode(_currentHero);
            }
        }

        public void SaveActiveContext()
        {
            if (string.IsNullOrEmpty(_activeMaterialKey)) return;

            if (ActiveTextureChannel != MaterialTextureChannel.Color && HasPaintStrokes())
            {
                SyncActiveChannelCompositeToSet();
                SyncChannelsToTargetMaterials(ActiveBaseMaterialKey);
            }

            if (!IsStandaloneTextureMode)
            {
                EnsureCpuSynced();
                RecompositeGpuLayers();
            }
            else
            {
                UpdateStandaloneComposite();
            }

            if (!_materialContexts.TryGetValue(_activeMaterialKey, out var ctx))
            {
                ctx = new MaterialPaintingContext { MaterialKey = _activeMaterialKey };
                _materialContexts[_activeMaterialKey] = ctx;
            }

            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                var fullRes = _activeAtlasManager.Get("full_composite_resource");
                if (fullRes.VariantType == Variant.Type.Object && fullRes.AsGodotObject() is Texture2D fullTex)
                {
                    ctx.BakedCompositeTexture = fullTex;
                }
                else
                {
                    var texRes = _activeAtlasManager.Get("atlas_texture_resource");
                    if (texRes.VariantType == Variant.Type.Object && texRes.AsGodotObject() is Texture2D t2d)
                    {
                        ctx.BakedCompositeTexture = t2d;
                    }
                }
            }

            ctx.CanvasSize = CanvasSize;
            ctx.Layers.Clear();
            ctx.Layers.AddRange(_layers);
            ctx.ActiveLayerIndex = _activeLayerIndex;
            ctx.HasBaseTextureEdits = HasBaseTextureEdits;
            ctx.HasBaseAlphaEdits = HasBaseAlphaEdits;
            ctx.PreserveBaseAlpha = PreserveBaseAlpha;
            ctx.EnableAlphaTransparency = EnableAlphaTransparency;
            ctx.IsBaseTextureLocked = IsBaseTextureLocked;
            ctx.PristineBaseAtlasBuffer = (HasBaseTextureEdits || HasBaseAlphaEdits) ? _pristineBaseAtlasBuffer : null;
            ctx.UndoStack.Clear();
            ctx.UndoStack.AddRange(_undoStack);
            // Prune undo history for inactive contexts to keep RAM low: keep at most 1 state
            while (ctx.UndoStack.Count > 1)
            {
                ctx.UndoStack.RemoveAt(0);
            }
            ctx.RedoStack.Clear();
            // Retain edited base atlas buffer if modified; otherwise drop to save RAM and rebuild on demand.
            ctx.BaseAtlasBuffer = (HasBaseTextureEdits || HasBaseAlphaEdits) ? _baseAtlasBuffer : null;
            UpdateContextBakedTextures(ctx, ActiveTextureChannel);
        }

        private void UpdateContextBakedTextures(MaterialPaintingContext ctx, MaterialTextureChannel channel)
        {
            if (ctx == null) return;
            if (ctx.HasBaseTextureEdits || ctx.HasBaseAlphaEdits)
            {
                var baseImg = ExportBaseTextureToImage();
                ctx.BakedEditedBaseTexture = (baseImg != null && !baseImg.IsEmpty())
                    ? ImageTexture.CreateFromImage(baseImg)
                    : ctx.BakedEditedBaseTexture;
            }
            else
            {
                ctx.BakedEditedBaseTexture = null;
            }

            if (channel == MaterialTextureChannel.Color)
            {
                if (ctx.HasPaintStrokes || ctx.HasBaseTextureEdits || ctx.HasBaseAlphaEdits)
                {
                    if (ctx.HasPaintStrokes && _layers.Count > 0)
                    {
                        int cw = CanvasSize.X > 0 ? CanvasSize.X : 2048;
                        int ch = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
                        var compImg = BakeCompositeImageFromLayers(_layers, cw, ch, applyLinearToSrgb: true);
                        ctx.BakedColorOverrideTexture = (compImg != null && !compImg.IsEmpty())
                            ? ImageTexture.CreateFromImage(compImg)
                            : ctx.BakedEditedBaseTexture;
                    }
                    else
                    {
                        ctx.BakedColorOverrideTexture = ctx.BakedEditedBaseTexture;
                    }
                }
                else
                {
                    ctx.BakedColorOverrideTexture = null;
                }
            }
        }

        public struct MaterialContextData
        {
            public string MaterialKey;
            public string SlotName;
            public Vector2I CanvasSize;
            public int ActiveLayerIndex;
            public List<SkinLayer> Layers;
            public bool IsActive;
        }

        public List<MaterialContextData> GetAllMaterialContextsForExport(string activeSlotName = "body")
        {
            SaveActiveContext();

            var result = new List<MaterialContextData>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var kvp in _materialContexts)
            {
                var ctx = kvp.Value;
                if (ctx == null || string.IsNullOrEmpty(ctx.MaterialKey)) continue;

                seenKeys.Add(ctx.MaterialKey);
                bool isActive = string.Equals(ctx.MaterialKey, _activeMaterialKey, StringComparison.OrdinalIgnoreCase);

                string slot = GetSlotNameForMaterialKey(ctx.MaterialKey) ?? (isActive ? activeSlotName : "submesh");

                result.Add(new MaterialContextData
                {
                    MaterialKey = ctx.MaterialKey,
                    SlotName = slot,
                    CanvasSize = ctx.CanvasSize.X > 0 ? ctx.CanvasSize : CanvasSize,
                    ActiveLayerIndex = ctx.ActiveLayerIndex,
                    Layers = isActive ? _layers : ctx.Layers,
                    IsActive = isActive
                });
            }

            if (!seenKeys.Contains(_activeMaterialKey ?? "") && _layers.Count > 0)
            {
                result.Add(new MaterialContextData
                {
                    MaterialKey = _activeMaterialKey ?? "body",
                    SlotName = activeSlotName,
                    CanvasSize = CanvasSize,
                    ActiveLayerIndex = _activeLayerIndex,
                    Layers = _layers,
                    IsActive = true
                });
            }

            return result;
        }

        public string GetSlotNameForMaterialKey(string materialKey)
        {
            if (string.IsNullOrEmpty(materialKey)) return null;
            foreach (var kvp in _meshToMaterialKey)
            {
                if (string.Equals(kvp.Value, materialKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (kvp.Key != null && GodotObject.IsInstanceValid(kvp.Key))
                    {
                        return kvp.Key.Name.ToString();
                    }
                }
            }
            return null;
        }

        public void RestoreMaterialContext(
            string materialKey,
            Vector2I canvasSize,
            List<SkinLayer> layers,
            int activeLayerIndex,
            bool isActiveTarget,
            Image editedBaseImage = null,
            bool hasBaseTextureEdits = false,
            bool hasBaseAlphaEdits = false,
            bool enableAlphaTransparency = false)
        {
            if (string.IsNullOrEmpty(materialKey)) materialKey = "body";
            string normKey = materialKey.ToLowerInvariant().Trim();

            Node atlasMgr = null;
            _perMaterialAtlasManagers.TryGetValue(normKey, out atlasMgr);
            if (atlasMgr == null)
            {
                string baseKeyOnly = StripChannelSuffix(normKey);
                _perMaterialAtlasManagers.TryGetValue(baseKeyOnly, out atlasMgr);
            }

            int w = canvasSize.X > 0 ? canvasSize.X : 2048;
            int h = canvasSize.Y > 0 ? canvasSize.Y : 2048;
            if (atlasMgr != null && GodotObject.IsInstanceValid(atlasMgr))
            {
                var amW = atlasMgr.Get("atlas_width");
                var amH = atlasMgr.Get("atlas_height");
                if (amW.VariantType == Variant.Type.Int && amW.AsInt32() > 0) w = amW.AsInt32();
                if (amH.VariantType == Variant.Type.Int && amH.AsInt32() > 0) h = amH.AsInt32();
            }

            int bufferLen = w * h * 8;
            var rd = RenderingServer.GetRenderingDevice();

            foreach (var l in layers)
            {
                if (l.GpuData == null || l.GpuData.Length != bufferLen)
                {
                    l.GpuData = new byte[bufferLen];
                }
                l.IsCpuSynced = true;
                if (rd != null)
                {
                    if (!l.LayerRid.IsValid || !rd.TextureIsValid(l.LayerRid))
                    {
                        l.LayerRid = CreateLayerGpuTexture(w, h, l.GpuData);
                    }
                    else
                    {
                        rd.TextureUpdate(l.LayerRid, 0, l.GpuData);
                    }
                }
            }

            if (!_materialContexts.TryGetValue(normKey, out var ctx) || ctx == null)
            {
                ctx = new MaterialPaintingContext { MaterialKey = normKey };
                _materialContexts[normKey] = ctx;
            }

            ctx.MaterialKey = normKey;
            ctx.CanvasSize = new Vector2I(w, h);
            ctx.Layers.Clear();
            ctx.Layers.AddRange(layers);
            ctx.ActiveLayerIndex = (activeLayerIndex == BaseTextureLayerIndex)
                ? BaseTextureLayerIndex
                : Math.Clamp(activeLayerIndex, 0, Math.Max(0, layers.Count - 1));
            ctx.UndoStack.Clear();
            ctx.RedoStack.Clear();
            ctx.HasPaintStrokes = true;
            ctx.HasBaseTextureEdits = hasBaseTextureEdits || (editedBaseImage != null && !editedBaseImage.IsEmpty());
            ctx.HasBaseAlphaEdits = hasBaseAlphaEdits;
            ctx.EnableAlphaTransparency = enableAlphaTransparency;

            byte[] restoredBaseBuffer = null;
            if (editedBaseImage != null && !editedBaseImage.IsEmpty())
            {
                restoredBaseBuffer = ProjectFileManager.ImageToLayerGpuData(editedBaseImage, w, h);
                ctx.BaseAtlasBuffer = restoredBaseBuffer;
                ctx.BakedEditedBaseTexture = ImageTexture.CreateFromImage(editedBaseImage);

                // Upload restored edited base texture to this material's GPU base_texture_rid
                if (rd != null && atlasMgr != null && GodotObject.IsInstanceValid(atlasMgr))
                {
                    var baseRidVal = atlasMgr.Get("base_texture_rid");
                    if (baseRidVal.VariantType == Variant.Type.Rid && baseRidVal.AsRid().IsValid && rd.TextureIsValid(baseRidVal.AsRid()))
                    {
                        rd.TextureUpdate(baseRidVal.AsRid(), 0, restoredBaseBuffer);
                    }
                }
            }

            bool matchesActive = isActiveTarget || (!string.IsNullOrEmpty(_activeMaterialKey) && string.Equals(normKey, _activeMaterialKey, StringComparison.OrdinalIgnoreCase));

            if (matchesActive)
            {
                _currentContext = ctx;
                CanvasSize = ctx.CanvasSize;
                _layers.Clear();
                _layers.AddRange(ctx.Layers);
                _activeLayerIndex = ctx.ActiveLayerIndex;
                _activeMaterialKey = normKey;
                HasBaseTextureEdits = ctx.HasBaseTextureEdits;
                HasBaseAlphaEdits = ctx.HasBaseAlphaEdits;
                EnableAlphaTransparency = ctx.EnableAlphaTransparency;
                if (atlasMgr != null) _activeAtlasManager = atlasMgr;
                _otherLayersDirty = true;
                if (restoredBaseBuffer != null && restoredBaseBuffer.Length == bufferLen)
                {
                    _baseAtlasBuffer = restoredBaseBuffer;
                    _hasPopulatedBaseAtlasBuffer = true;
                    EnsureBaseLayer();
                    if (_baseLayer != null)
                    {
                        _baseLayer.GpuData = _baseAtlasBuffer;
                        if (ctx.BakedEditedBaseTexture != null) _baseLayer.Texture = ctx.BakedEditedBaseTexture;
                    }
                }
                else
                {
                    _hasPopulatedBaseAtlasBuffer = false;
                    RebuildBaseAtlasBuffer(MaterialTextureChannel.Color);
                    ctx.BaseAtlasBuffer = _hasPopulatedBaseAtlasBuffer ? _baseAtlasBuffer : null;
                }
                if (ctx.EnableAlphaTransparency)
                {
                    Update3DMaterialTransparency(true);
                }
                UpdateActiveLayerBinding();
                RecompositeGpuLayers();
            }
            else
            {
                if (ctx.BaseAtlasBuffer == null || ctx.BaseAtlasBuffer.Length != bufferLen)
                {
                    // Poblar BaseAtlasBuffer para este material inactivo así los BlendModes (Multiply, Color, Overlay) se ven bien!
                    MeshInstance3D matMesh = null;
                    string baseNorm = StripChannelSuffix(normKey);
                    foreach (var kv in _meshToMaterialKey)
                    {
                        if (AreMaterialKeysEquivalent(kv.Value, baseNorm) && kv.Key != null && GodotObject.IsInstanceValid(kv.Key))
                        {
                            matMesh = kv.Key;
                            break;
                        }
                    }
                    if (matMesh != null)
                    {
                        var prevTarget = _targetMesh;
                        var prevAtlas = _activeAtlasManager;
                        var prevBase = _baseAtlasBuffer;
                        var prevPop = _hasPopulatedBaseAtlasBuffer;
                        var prevMatKey = _activeMaterialKey;

                        _targetMesh = matMesh;
                        _activeAtlasManager = atlasMgr;
                        _activeMaterialKey = normKey;
                        _baseAtlasBuffer = null;
                        RebuildBaseAtlasBuffer(MaterialTextureChannel.Color, matMesh);
                        ctx.BaseAtlasBuffer = _hasPopulatedBaseAtlasBuffer ? _baseAtlasBuffer : null;

                        _targetMesh = prevTarget;
                        _activeAtlasManager = prevAtlas;
                        _activeMaterialKey = prevMatKey;
                        _baseAtlasBuffer = prevBase;
                        _hasPopulatedBaseAtlasBuffer = prevPop;
                    }
                }
                RecompositeInactiveContext(ctx);
                if (!ctx.HasBaseTextureEdits && !ctx.HasBaseAlphaEdits)
                {
                    // Drop temporary base atlas buffer for inactive/unpainted material contexts to save RAM.
                    ctx.BaseAtlasBuffer = null;
                    ctx.PristineBaseAtlasBuffer = null;
                }
            }
        }

        private void RecompositeInactiveContext(MaterialPaintingContext ctx)
        {
            if (ctx == null || ctx.Layers == null || ctx.Layers.Count == 0) return;
            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null) return;

            int cW = ctx.CanvasSize.X > 0 ? ctx.CanvasSize.X : 2048;
            int cH = ctx.CanvasSize.Y > 0 ? ctx.CanvasSize.Y : 2048;
            int bLen = cW * cH * 8;
            byte[] inactiveComp = new byte[bLen];
            foreach (var remLayer in ctx.Layers)
            {
                if (remLayer.IsVisible && remLayer.GpuData != null && remLayer.GpuData.Length == bLen)
                {
                    BlendLayerBuffer(inactiveComp, remLayer.GpuData, remLayer.Opacity, remLayer.BlendMode, ctx.BaseAtlasBuffer);
                }
            }

            if (_perMaterialAtlasManagers.TryGetValue(ctx.MaterialKey, out var atlasMgr) && atlasMgr != null && GodotObject.IsInstanceValid(atlasMgr))
            {
                var fRid = atlasMgr.Get("full_composite_rid");
                if (fRid.VariantType == Variant.Type.Rid && fRid.AsRid().IsValid && rd.TextureIsValid(fRid.AsRid()))
                {
                    rd.TextureUpdate(fRid.AsRid(), 0, inactiveComp);
                }
                var aRid = atlasMgr.Get("atlas_texture_rid");
                if (aRid.VariantType == Variant.Type.Rid && aRid.AsRid().IsValid && rd.TextureIsValid(aRid.AsRid()))
                {
                    rd.TextureUpdate(aRid.AsRid(), 0, inactiveComp);
                }
                if (atlasMgr.HasMethod("_apply_texture_to_texture_resource"))
                {
                    atlasMgr.Call("_apply_texture_to_texture_resource");
                }
                var fullRes = atlasMgr.Get("full_composite_resource");
                if (fullRes.VariantType == Variant.Type.Object && fullRes.AsGodotObject() is Texture2D fTex)
                {
                    ctx.BakedCompositeTexture = fTex;
                }
            }
        }

        public void EnsureAllSubmeshAtlases(HeroMeshHierarchy meshHierarchy)
        {
            if (meshHierarchy == null || meshHierarchy.Submeshes == null) return;
            foreach (var sub in meshHierarchy.Submeshes)
            {
                if (sub?.Mesh != null && GodotObject.IsInstanceValid(sub.Mesh))
                {
                    EnsureSubmeshAtlas(sub.Mesh);
                }
            }
        }

        private void SwitchToContext(string targetMaterialKey, MeshInstance3D targetMesh)
        {
            if (string.IsNullOrEmpty(targetMaterialKey)) return;

            if (_materialContexts.TryGetValue(targetMaterialKey, out var ctx))
            {
                _currentContext = ctx;
                CanvasSize = ctx.CanvasSize;
                int bufferLen = CanvasSize.X * CanvasSize.Y * 8;
                var rd = RenderingServer.GetRenderingDevice();
                foreach (var layer in ctx.Layers)
                {
                    if (layer.GpuData == null || layer.GpuData.Length != bufferLen)
                    {
                        layer.DecompressGpuData(bufferLen);
                    }
                    if (rd != null && layer.GpuData != null && layer.GpuData.Length == bufferLen)
                    {
                        if (!layer.LayerRid.IsValid || !rd.TextureIsValid(layer.LayerRid))
                        {
                            layer.LayerRid = CreateLayerGpuTexture(CanvasSize.X, CanvasSize.Y, layer.GpuData);
                        }
                    }
                }
                _layers.Clear();
                _layers.AddRange(ctx.Layers);
                _activeLayerIndex = (ctx.ActiveLayerIndex == BaseTextureLayerIndex)
                    ? BaseTextureLayerIndex
                    : Math.Clamp(ctx.ActiveLayerIndex, 0, Math.Max(0, _layers.Count - 1));
                HasBaseTextureEdits = ctx.HasBaseTextureEdits;
                HasBaseAlphaEdits = ctx.HasBaseAlphaEdits;
                PreserveBaseAlpha = ctx.PreserveBaseAlpha;
                EnableAlphaTransparency = ctx.EnableAlphaTransparency;
                _pristineBaseAtlasBuffer = ctx.PristineBaseAtlasBuffer;
                _undoStack.Clear();
                _undoStack.AddRange(ctx.UndoStack);
                _redoStack.Clear();
                ClearFastUndoRedo();
                _otherLayersDirty = true;
                if (ctx.BaseAtlasBuffer != null && ctx.BaseAtlasBuffer.Length == bufferLen)
                {
                    _baseAtlasBuffer = ctx.BaseAtlasBuffer;
                    _hasPopulatedBaseAtlasBuffer = true;
                }
                else
                {
                    _baseAtlasBuffer = null;
                    _hasPopulatedBaseAtlasBuffer = false;
                }
                EnsureBaseLayer();
                if (_baseLayer != null) _baseLayer.IsLocked = ctx.IsBaseTextureLocked;
                GD.Print($"[SkinLayerManager] Restored persisted paint context for '{targetMaterialKey}' ({_layers.Count} layer(s), {CanvasSize.X}x{CanvasSize.Y})");
            }
            else
            {
                var mgr = EnsureSubmeshAtlas(targetMesh);
                int nativeW = 2048;
                int nativeH = 2048;
                if (mgr != null && GodotObject.IsInstanceValid(mgr))
                {
                    if (mgr.HasMethod("get_native_atlas_width") && mgr.HasMethod("get_native_atlas_height"))
                    {
                        nativeW = (int)mgr.Call("get_native_atlas_width");
                        nativeH = (int)mgr.Call("get_native_atlas_height");
                    }
                    else if (mgr.HasMethod("get_native_atlas_size"))
                    {
                        int dim = (int)mgr.Call("get_native_atlas_size");
                        nativeW = dim;
                        nativeH = dim;
                    }
                }
                if (nativeW < 256) nativeW = 2048;
                if (nativeH < 256) nativeH = 2048;
                CanvasSize = new Vector2I(nativeW, nativeH);
                _layers.Clear();
                _undoStack.Clear();
                _redoStack.Clear();
                ClearFastUndoRedo();
                _otherLayersDirty = true;
                _hasPopulatedBaseAtlasBuffer = false;
                _activeLayerIndex = 0;

                HasBaseTextureEdits = false;
                HasBaseAlphaEdits = false;
                EnableAlphaTransparency = false;
                _pristineBaseAtlasBuffer = null;
                EnsureBaseLayer();
                AddNewLayer("Paint Layer 1");

                ctx = new MaterialPaintingContext
                {
                    MaterialKey = targetMaterialKey,
                    CanvasSize = CanvasSize,
                    Layers = new List<SkinLayer>(_layers),
                    ActiveLayerIndex = 0,
                    EnableAlphaTransparency = false,
                    UndoStack = new List<LayerPaintSnapshot>(_undoStack),
                    RedoStack = new List<LayerPaintSnapshot>(_redoStack)
                };
                _materialContexts[targetMaterialKey] = ctx;
                _currentContext = ctx;
                GD.Print($"[SkinLayerManager] Created new paint context for '{targetMaterialKey}' ({CanvasSize.X}x{CanvasSize.Y})");
            }
        }

        public void SetupForStandaloneTexture(string identifier, Texture2D texture)
        {
            if (string.IsNullOrWhiteSpace(identifier)) return;

            // Si ya estamos en este mismo identificador standalone y tiene capas cargadas, solo refrescar composite!
            if (_isStandaloneTextureMode &&
                string.Equals(_activeMaterialKey, identifier, StringComparison.OrdinalIgnoreCase) &&
                _standaloneBaseTexture != null && _layers.Count > 0)
            {
                _standaloneBaseTexture = texture ?? _standaloneBaseTexture;
                if (_standaloneCompositeTexture == null)
                {
                    var emptyImg = Image.CreateEmpty(CanvasSize.X, CanvasSize.Y, false, Image.Format.Rgba8);
                    _standaloneCompositeTexture = ImageTexture.CreateFromImage(emptyImg);
                }
                UpdateStandaloneComposite();
                NotifyStackChanged();
                NotifyLayerSelected(_activeLayerIndex);
                return;
            }

            SaveActiveContext();
            _isStandaloneTextureMode = true;
            _targetMesh = null;
            _activeAtlasManager = null;
            _activeMaterialKey = identifier;

            string rawVtexPath = identifier.StartsWith("particle:", StringComparison.OrdinalIgnoreCase)
                ? identifier.Substring("particle:".Length)
                : identifier;

            // Obtener la textura vanilla original (sin pintar) desde ParticleStage3D si existe, para que _baseAtlasBuffer tenga el sprite limpio
            Texture2D vanillaTex = texture;
            var pStage = GetTree()?.Root?.FindChild("ParticleStage3D", true, false) as DeadlockPlayground.Particles.ParticleStage3D;
            if (pStage != null)
            {
                var origTex = pStage.GetVanillaTexture(rawVtexPath);
                if (origTex != null) vanillaTex = origTex;
            }

            int w = vanillaTex?.GetWidth() ?? texture?.GetWidth() ?? 512;
            int h = vanillaTex?.GetHeight() ?? texture?.GetHeight() ?? 512;
            if (w < 64) w = 512;
            if (h < 64) h = 512;
            CanvasSize = new Vector2I(w, h);
            int bufferLen = w * h * 8;

            // Construir el buffer de referencia vanilla (para BlendModes en Capa 0 y Reset)
            byte[] vanillaSpriteData = ExtractTextureToLinearHalfBuffer(vanillaTex ?? texture, w, h);

            if (_materialContexts.TryGetValue(identifier, out var ctx) && ctx != null && ctx.Layers.Count > 0)
            {
                _currentContext = ctx;
                if (ctx.CanvasSize.X > 0 && ctx.CanvasSize.Y > 0)
                {
                    CanvasSize = ctx.CanvasSize;
                    w = CanvasSize.X;
                    h = CanvasSize.Y;
                    bufferLen = w * h * 8;
                }
                foreach (var l in ctx.Layers)
                {
                    if (l.GpuData == null || l.GpuData.Length != bufferLen)
                    {
                        l.DecompressGpuData(bufferLen);
                    }
                    l.IsCpuSynced = true;
                }
                _layers.Clear();
                _layers.AddRange(ctx.Layers);
                _activeLayerIndex = Math.Clamp(ctx.ActiveLayerIndex, 0, Math.Max(0, _layers.Count - 1));
                _undoStack.Clear();
                _undoStack.AddRange(ctx.UndoStack);
                _redoStack.Clear();
                _baseAtlasBuffer = (ctx.BaseAtlasBuffer != null && ctx.BaseAtlasBuffer.Length == bufferLen)
                    ? ctx.BaseAtlasBuffer
                    : vanillaSpriteData;
                ctx.BaseAtlasBuffer = _baseAtlasBuffer;
                _hasPopulatedBaseAtlasBuffer = true;
            }
            else
            {
                _layers.Clear();
                _undoStack.Clear();
                _redoStack.Clear();
                ClearFastUndoRedo();
                _activeLayerIndex = 0;

                _baseAtlasBuffer = (byte[])vanillaSpriteData.Clone();
                _hasPopulatedBaseAtlasBuffer = true;

                // Verificar si ModWorkspaceSession tiene capas guardadas para esta textura de partícula
                var session = ModWorkspaceSession.Instance;
                WorkspaceMaterialEntry savedMatEntry = session.FindMaterialEntryForTexture(rawVtexPath);

                if (savedMatEntry != null && savedMatEntry.Layers != null && savedMatEntry.Layers.Count > 0)
                {
                    if (savedMatEntry.Width > 0 && savedMatEntry.Height > 0)
                    {
                        w = savedMatEntry.Width;
                        h = savedMatEntry.Height;
                        CanvasSize = new Vector2I(w, h);
                        bufferLen = w * h * 8;
                        _baseAtlasBuffer = ExtractTextureToLinearHalfBuffer(vanillaTex ?? texture, w, h);
                    }

                    EnsureShadersLoaded();
                    for (int lIdx = 0; lIdx < savedMatEntry.Layers.Count; lIdx++)
                    {
                        var le = savedMatEntry.Layers[lIdx];
                        string layerKey = $"{rawVtexPath}__layer_{lIdx}";
                        var lImg = session.GetStagedTexture(layerKey);
                        byte[] lBytes = lImg != null ? ProjectFileManager.ImageToLayerGpuData(lImg, w, h) : new byte[bufferLen];

                        var sl = new SkinLayer();
                        sl.Initialize(le.Name ?? $"Layer {lIdx + 1}", CanvasSize, le.Locked, _compositeShader, _dabShader, null);
                        sl.SetOpacity(le.Opacity);
                        sl.SetVisibility(le.Visible);
                        sl.SetBlendMode((LayerBlendMode)le.BlendMode);
                        sl.IsLocked = le.Locked;
                        sl.GpuData = lBytes;
                        sl.LayerRid = CreateLayerGpuTexture(w, h, lBytes);
                        sl.IsCpuSynced = true;
                        _layers.Add(sl);
                    }
                    _activeLayerIndex = Math.Clamp(savedMatEntry.ActiveLayerIndex, 0, Math.Max(0, _layers.Count - 1));
                }
                else
                {
                    var stagedImg = session.GetStagedTexture(rawVtexPath);
                    byte[] initialSpriteData = (stagedImg != null && !stagedImg.IsEmpty())
                        ? ProjectFileManager.ImageToLayerGpuData(stagedImg, w, h)
                        : (byte[])vanillaSpriteData.Clone();

                    AddNewLayer("Particle Base", initialData: initialSpriteData);
                }

                bool hadStaged = session.GetStagedTexture(rawVtexPath) != null || (savedMatEntry?.Layers?.Count > 0);
                ctx = new MaterialPaintingContext
                {
                    MaterialKey = identifier,
                    CanvasSize = CanvasSize,
                    Layers = new List<SkinLayer>(_layers),
                    ActiveLayerIndex = _activeLayerIndex,
                    BaseAtlasBuffer = _baseAtlasBuffer,
                    UndoStack = new List<LayerPaintSnapshot>(_undoStack),
                    RedoStack = new List<LayerPaintSnapshot>(_redoStack),
                    HasPaintStrokes = hadStaged
                };
                _materialContexts[identifier] = ctx;
                _currentContext = ctx;
            }

            _standaloneBaseTexture = vanillaTex ?? texture;
            if (_standaloneCompositeTexture == null)
            {
                var emptyImg = Image.CreateEmpty(w, h, false, Image.Format.Rgba8);
                _standaloneCompositeTexture = ImageTexture.CreateFromImage(emptyImg);
            }

            _otherLayersDirty = true;
            UpdateStandaloneComposite();
            RecordInitialSnapshot();
            NotifyStackChanged();
            NotifyLayerSelected(_activeLayerIndex);
            GD.Print($"[SkinLayerManager] SetupForStandaloneTexture: '{identifier}' ({w}x{h}, {_layers.Count} layers)");
        }

        private static byte[] ExtractTextureToLinearHalfBuffer(Texture2D tex, int w, int h, bool linearizeSrgb = true)
        {
            byte[] data = new byte[w * h * 8];
            if (tex == null) return data;
            var baseImg = tex.GetImage();
            if (baseImg == null || baseImg.IsEmpty()) return data;

            var sourceImg = (Image)baseImg.Duplicate();
            if (sourceImg.IsCompressed()) sourceImg.Decompress();
            if (sourceImg.HasMipmaps()) sourceImg.ClearMipmaps();
            if (sourceImg.GetWidth() != w || sourceImg.GetHeight() != h)
            {
                sourceImg.Resize(w, h);
            }
            sourceImg.Convert(Image.Format.Rgba8);
            byte[] raw = sourceImg.GetData();
            if (raw != null && raw.Length >= w * h * 4)
            {
                unsafe
                {
                    fixed (byte* pDst = data, pSrc = raw)
                    {
                        Half* hDst = (Half*)pDst;
                        for (int i = 0; i < w * h; i++)
                        {
                            int srcOff = i * 4;
                            int dstOff = i * 4;
                            if (linearizeSrgb)
                            {
                                hDst[dstOff] = (Half)s_srgb8ToLinear[pSrc[srcOff]];
                                hDst[dstOff + 1] = (Half)s_srgb8ToLinear[pSrc[srcOff + 1]];
                                hDst[dstOff + 2] = (Half)s_srgb8ToLinear[pSrc[srcOff + 2]];
                            }
                            else
                            {
                                hDst[dstOff] = (Half)(pSrc[srcOff] / 255.0f);
                                hDst[dstOff + 1] = (Half)(pSrc[srcOff + 1] / 255.0f);
                                hDst[dstOff + 2] = (Half)(pSrc[srcOff + 2] / 255.0f);
                            }
                            hDst[dstOff + 3] = (Half)(pSrc[srcOff + 3] / 255.0f);
                        }
                    }
                }
            }
            return data;
        }

        public void SetPaintTargetMesh(MeshInstance3D targetMesh)
        {
            _isStandaloneTextureMode = false;
            _standaloneBaseTexture = null;
            _standaloneCompositeTexture = null;

            if (targetMesh == null || !GodotObject.IsInstanceValid(targetMesh))
            {
                _targetMesh = null;
                _activeAtlasManager = null;
                _activeMaterialKey = null;
                ActiveTextureChannel = MaterialTextureChannel.Color;
                ApplyOverlayParametersToMeshes();
                return;
            }

            string targetMeshMaterialKey = GetMaterialKey(targetMesh);
            string currentBaseKey = StripChannelSuffix(_activeMaterialKey);
            if (!string.IsNullOrEmpty(currentBaseKey) && currentBaseKey == targetMeshMaterialKey && _activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                // Material is already active and loaded; update active submesh reference only
                _targetMesh = targetMesh;
                ApplyOverlayParametersToMeshes();
                return;
            }

            bool savedChannelAndClearedActive = false;
            if (ActiveTextureChannel != MaterialTextureChannel.Color)
            {
                SyncActiveChannelCompositeToSet();
                SyncChannelsToTargetMaterials(currentBaseKey);
                SaveCurrentContextSnapshot(GetChannelContextKey(currentBaseKey, ActiveTextureChannel));
                ActiveTextureChannel = MaterialTextureChannel.Color;
                _activeMaterialKey = null;
                savedChannelAndClearedActive = true;
                ActiveChannelChanged?.Invoke(MaterialTextureChannel.Color);
            }

            if (!savedChannelAndClearedActive)
            {
                try
                {
                    SaveActiveContext();
                }
                catch (Exception ex)
                {
                    GD.PrintErr($"[SkinLayerManager] Error in SaveActiveContext: {ex.Message}");
                }
            }

            _targetMesh = targetMesh;
            _activeMaterialKey = targetMeshMaterialKey;

            // Lazily create or retrieve the per-submesh atlas
            var mgr = EnsureSubmeshAtlas(_targetMesh);
            _activeAtlasManager = mgr;

            SwitchToContext(targetMeshMaterialKey, _targetMesh);

            if (!HasBaseTextureEdits && !HasBaseAlphaEdits)
            {
                InvalidateBaseAtlasBuffer();
            }
            else
            {
                SyncBaseTextureToGpu();
            }
            UpdateActiveLayerBinding();
            RecompositeGpuLayers();
            ApplyOverlayParametersToMeshes();
            NotifyStackChanged();
            NotifyLayerSelected(_activeLayerIndex);
        }

        // --- Submesh Bucket Fill ---
        public void FillCurrentSubmesh(Color color, Vector2? hitUv = null, MagicWandTool wandTool = null, float tolerance = 0.5f)
        {
            FillSubmesh(_targetMesh, color, hitUv, wandTool, tolerance);
        }

        private struct SubmeshTriData
        {
            public Vector2 P0;
            public Vector2 P1;
            public Vector2 P2;
            public Vector2 V0;
            public Vector2 V1;
            public float InvDenom;
            public int MinX;
            public int MaxX;
            public int MinY;
            public int MaxY;
        }

        private bool[] BuildSubmeshUvMask(MeshInstance3D mesh, int width, int height, Vector2 pos, Vector2 size, out Rect2I boundingBox)
        {
            if (mesh == null)
            {
                boundingBox = new Rect2I(0, 0, width, height);
                return new bool[width * height];
            }

            string targetMatKey = GetMaterialKey(mesh) ?? mesh.Name;
            string cacheKey = $"{targetMatKey}_{width}_{height}";

            lock (_submeshUvMaskCache)
            {
                if (_submeshUvMaskCache.TryGetValue(cacheKey, out var cached))
                {
                    boundingBox = cached.Bounds;
                    return cached.Mask;
                }
            }

            var meshesToRasterize = new List<MeshInstance3D> { mesh };
            if (!string.IsNullOrEmpty(targetMatKey))
            {
                foreach (var regMesh in _registeredSubmeshes)
                {
                    if (regMesh != null && regMesh != mesh && GodotObject.IsInstanceValid(regMesh) && GetMaterialKey(regMesh) == targetMatKey)
                    {
                        meshesToRasterize.Add(regMesh);
                    }
                }
            }

            var triList = new List<SubmeshTriData>(4096);
            int overallMinX = width, overallMaxX = 0, overallMinY = height, overallMaxY = 0;
            bool anyVertex = false;

            foreach (var m in meshesToRasterize)
            {
                if (m == null || m.Mesh == null) continue;
                int surfaceCount = m.Mesh.GetSurfaceCount();
                for (int s = 0; s < surfaceCount; s++)
                {
                    var arrays = m.Mesh.SurfaceGetArrays(s);
                    if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.TexUV) continue;

                    var uvsVariant = arrays[(int)Mesh.ArrayType.TexUV];
                    if (uvsVariant.VariantType != Variant.Type.PackedVector2Array) continue;
                    Vector2[] uvs = uvsVariant.AsVector2Array();
                    if (uvs == null || uvs.Length == 0) continue;

                    var indicesVariant = arrays[(int)Mesh.ArrayType.Index];
                    int[] indices = (indicesVariant.VariantType == Variant.Type.PackedInt32Array)
                        ? indicesVariant.AsInt32Array()
                        : null;

                    int triCount = indices != null ? indices.Length / 3 : uvs.Length / 3;

                    for (int t = 0; t < triCount; t++)
                    {
                        int i0 = indices != null ? indices[t * 3] : t * 3;
                        int i1 = indices != null ? indices[t * 3 + 1] : t * 3 + 1;
                        int i2 = indices != null ? indices[t * 3 + 2] : t * 3 + 2;

                        if (i0 < 0 || i1 < 0 || i2 < 0 || i0 >= uvs.Length || i1 >= uvs.Length || i2 >= uvs.Length) continue;

                        Vector2 uv0 = uvs[i0];
                        Vector2 uv1 = uvs[i1];
                        Vector2 uv2 = uvs[i2];
                        MeshRaycaster.WrapTriangleUvsToUnitSquare(ref uv0, ref uv1, ref uv2);

                        // Skip wrap chords crossing UV seams
                        if (MathF.Abs(uv0.X - uv1.X) > 0.4f || MathF.Abs(uv1.X - uv2.X) > 0.4f || MathF.Abs(uv2.X - uv0.X) > 0.4f ||
                            MathF.Abs(uv0.Y - uv1.Y) > 0.4f || MathF.Abs(uv1.Y - uv2.Y) > 0.4f || MathF.Abs(uv2.Y - uv0.Y) > 0.4f)
                        {
                            continue;
                        }

                        Vector2 p0 = new Vector2(uv0.X * width, uv0.Y * height);
                        Vector2 p1 = new Vector2(uv1.X * width, uv1.Y * height);
                        Vector2 p2 = new Vector2(uv2.X * width, uv2.Y * height);

                        int tMinX = Math.Clamp((int)MathF.Floor(MathF.Min(p0.X, MathF.Min(p1.X, p2.X))), 0, width - 1);
                        int tMaxX = Math.Clamp((int)MathF.Ceiling(MathF.Max(p0.X, MathF.Max(p1.X, p2.X))), 0, width - 1);
                        int tMinY = Math.Clamp((int)MathF.Floor(MathF.Min(p0.Y, MathF.Min(p1.Y, p2.Y))), 0, height - 1);
                        int tMaxY = Math.Clamp((int)MathF.Ceiling(MathF.Max(p0.Y, MathF.Max(p1.Y, p2.Y))), 0, height - 1);

                        Vector2 v0 = p1 - p0;
                        Vector2 v1 = p2 - p0;
                        float denom = v0.X * v1.Y - v1.X * v0.Y;
                        if (MathF.Abs(denom) < 1e-7f) continue;
                        float invDenom = 1.0f / denom;

                        triList.Add(new SubmeshTriData
                        {
                            P0 = p0, P1 = p1, P2 = p2,
                            V0 = v0, V1 = v1,
                            InvDenom = invDenom,
                            MinX = tMinX, MaxX = tMaxX,
                            MinY = tMinY, MaxY = tMaxY
                        });

                        anyVertex = true;
                        if (tMinX < overallMinX) overallMinX = tMinX;
                        if (tMaxX > overallMaxX) overallMaxX = tMaxX;
                        if (tMinY < overallMinY) overallMinY = tMinY;
                        if (tMaxY > overallMaxY) overallMaxY = tMaxY;
                    }
                }
            }

            var mask = new bool[width * height];

            if (!anyVertex || overallMinX > overallMaxX || overallMinY > overallMaxY)
            {
                boundingBox = new Rect2I(0, 0, width, height);
                return mask;
            }

            // Parallel rasterization across triangles directly into mask
            System.Threading.Tasks.Parallel.For(0, triList.Count, tIdx =>
            {
                var tri = triList[tIdx];
                for (int y = tri.MinY; y <= tri.MaxY; y++)
                {
                    float py = y + 0.5f;
                    int row = y * width;
                    for (int x = tri.MinX; x <= tri.MaxX; x++)
                    {
                        float px = x + 0.5f;
                        Vector2 v2 = new Vector2(px - tri.P0.X, py - tri.P0.Y);
                        float u = (v2.X * tri.V1.Y - tri.V1.X * v2.Y) * tri.InvDenom;
                        float v = (tri.V0.X * v2.Y - tri.V0.Y * v2.X) * tri.InvDenom;

                        if (u >= -0.02f && v >= -0.02f && (u + v) <= 1.02f)
                        {
                            mask[row + x] = true;
                        }
                    }
                }
            });

            // 1-pixel conservative dilation to avoid unpainted perimeter texels along mesh seams
            // Bounded strictly to [overallMinY, overallMaxY] x [overallMinX, overallMaxX]
            int dMinX = Math.Max(0, overallMinX - 1);
            int dMaxX = Math.Min(width - 1, overallMaxX + 1);
            int dMinY = Math.Max(0, overallMinY - 1);
            int dMaxY = Math.Min(height - 1, overallMaxY + 1);

            bool[] dilated = (bool[])mask.Clone();
            for (int y = overallMinY; y <= overallMaxY; y++)
            {
                int row = y * width;
                for (int x = overallMinX; x <= overallMaxX; x++)
                {
                    if (mask[row + x])
                    {
                        if (x > 0) dilated[row + (x - 1)] = true;
                        if (x < width - 1) dilated[row + (x + 1)] = true;
                        if (y > 0) dilated[(y - 1) * width + x] = true;
                        if (y < height - 1) dilated[(y + 1) * width + x] = true;
                    }
                }
            }

            boundingBox = new Rect2I(dMinX, dMinY, dMaxX - dMinX + 1, dMaxY - dMinY + 1);

            lock (_submeshUvMaskCache)
            {
                _submeshUvMaskCache[cacheKey] = (dilated, boundingBox);
            }

            return dilated;
        }

        public void FillActiveLayer2D(Color color, MagicWandTool wandTool = null)
        {
            var layer = ActiveLayer;
            if (layer == null || layer.IsLocked || !layer.IsVisible) return;

            int w = CanvasSize.X;
            int h = CanvasSize.Y;
            int bufferLen = w * h * 8;

            EnsureCpuSynced();
            if (!IsStandaloneTextureMode && (_baseAtlasBuffer == null || !_hasPopulatedBaseAtlasBuffer || _baseAtlasBuffer.Length != bufferLen))
            {
                RebuildBaseAtlasBuffer();
            }
            if (IsBaseTextureActive && _baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen)
            {
                layer.GpuData = _baseAtlasBuffer;
            }

            RecordGpuUndoSnapshot(is2DCpuStroke: true);
            SetActiveContextHasPaintStrokes(true);
            if (IsBaseTextureActive)
            {
                HasBaseTextureEdits = true;
                if (_currentContext != null) _currentContext.HasBaseTextureEdits = true;
            }

            if (layer.GpuData == null || layer.GpuData.Length != bufferLen)
            {
                layer.DecompressGpuData(bufferLen);
            }
            if (layer.GpuData == null || layer.GpuData.Length != bufferLen)
            {
                layer.GpuData = new byte[bufferLen];
            }

            Color linear = color.SrgbToLinear();
            Half r = (Half)linear.R;
            Half g = (Half)linear.G;
            Half b = (Half)linear.B;
            Half a = (Half)linear.A;

            bool hasSelection = wandTool != null && wandTool.HasActiveSelection;
            byte[] maskBuf = hasSelection ? wandTool.ActiveAtlasMask : null;
            bool clipBase = !IsBaseTextureActive && (PreserveBaseAlpha || layer.ClipToBaseAlpha) && _baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen;
            bool alphaLocked = layer.IsAlphaLocked;

            unsafe
            {
                fixed (byte* pBuf = layer.GpuData, pBase = _baseAtlasBuffer)
                {
                    Half* hBuf = (Half*)pBuf;
                    Half* hBase = (pBase != null && _baseAtlasBuffer.Length == bufferLen) ? (Half*)pBase : null;
                    for (int i = 0; i < w * h; i++)
                    {
                        if (hasSelection && maskBuf != null && i < maskBuf.Length)
                        {
                            byte mVal = maskBuf[i];
                            if (mVal < 128) continue;
                        }

                        int off = i * 4;
                        if (alphaLocked)
                        {
                            float curA = (float)hBuf[off + 3];
                            if (curA <= 0.001f) continue;
                            hBuf[off] = r;
                            hBuf[off + 1] = g;
                            hBuf[off + 2] = b;
                        }
                        else if (clipBase && hBase != null)
                        {
                            float baseA = Mathf.Clamp((float)hBase[off + 3], 0f, 1f);
                            if (baseA <= 0.0001f)
                            {
                                hBuf[off] = (Half)0f;
                                hBuf[off + 1] = (Half)0f;
                                hBuf[off + 2] = (Half)0f;
                                hBuf[off + 3] = (Half)0f;
                            }
                            else
                            {
                                hBuf[off] = r;
                                hBuf[off + 1] = g;
                                hBuf[off + 2] = b;
                                hBuf[off + 3] = (Half)Mathf.Min(linear.A, baseA);
                            }
                        }
                        else
                        {
                            hBuf[off] = r;
                            hBuf[off + 1] = g;
                            hBuf[off + 2] = b;
                            hBuf[off + 3] = a;
                        }
                    }
                }
            }

            layer.IsCpuSynced = true;
            layer.CompressedGpuData = null;
            if (IsBaseTextureActive)
            {
                _baseAtlasBuffer = layer.GpuData;
                if (_currentContext != null) _currentContext.BaseAtlasBuffer = _baseAtlasBuffer;
                SyncBaseTextureToGpu();
                ApplyOverlayParametersToMeshes();
            }
            _otherLayersDirty = true;
            UpdateActiveLayerGpuTextureThrottled(new Rect2I(0, 0, w, h));
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            NotifyStackChanged();
        }

        public void FillSubmesh(MeshInstance3D mesh, Color color, Vector2? hitUv = null, MagicWandTool wandTool = null, float tolerance = 0.5f)
        {
            if (_targetMesh != null && mesh != _targetMesh && GetMaterialKey(mesh) != GetMaterialKey(_targetMesh))
            {
                GD.Print("[SkinLayerManager] Ignoring fill: mesh is not the currently selected target mesh or material.");
                return;
            }

            var fillAtlasMgr = _activeAtlasManager;
            if (mesh == null || !GodotObject.IsInstanceValid(mesh) || fillAtlasMgr == null || !GodotObject.IsInstanceValid(fillAtlasMgr))
            {
                GD.PrintErr("[SkinLayerManager] Cannot fill submesh: invalid mesh or atlas manager.");
                return;
            }

            if (mesh.MaterialOverlay is not ShaderMaterial sm)
            {
                GD.PrintErr("[SkinLayerManager] Submesh has no MaterialOverlay assigned.");
                return;
            }

            var posVar = sm.GetShaderParameter("position_in_atlas");
            var sizeVar = sm.GetShaderParameter("size_in_atlas");
            if (posVar.VariantType != Variant.Type.Vector2 || sizeVar.VariantType != Variant.Type.Vector2)
            {
                GD.PrintErr("[SkinLayerManager] Submesh MaterialOverlay missing atlas coordinates.");
                return;
            }

            Vector2 pos = posVar.AsVector2();
            Vector2 size = sizeVar.AsVector2();

            var rd = RenderingServer.GetRenderingDevice();
            var ridVal = fillAtlasMgr.Get("atlas_texture_rid");
            if (ridVal.VariantType != Variant.Type.Rid) return;
            Rid rid = ridVal.AsRid();
            if (!rid.IsValid || rd == null) return;

            int atlasW = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int atlasH = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            var amW = fillAtlasMgr.Get("atlas_width");
            var amH = fillAtlasMgr.Get("atlas_height");
            if (amW.VariantType == Variant.Type.Int && amW.AsInt32() > 0) atlasW = amW.AsInt32();
            if (amH.VariantType == Variant.Type.Int && amH.AsInt32() > 0) atlasH = amH.AsInt32();

            RecordGpuUndoSnapshot(is2DCpuStroke: true);
            SetActiveContextHasPaintStrokes(true);

            int startX = Mathf.Clamp((int)(pos.X * atlasW), 0, atlasW - 1);
            int startY = Mathf.Clamp((int)(pos.Y * atlasH), 0, atlasH - 1);
            int width = Mathf.Clamp((int)(size.X * atlasW), 1, atlasW - startX);
            int height = Mathf.Clamp((int)(size.Y * atlasH), 1, atlasH - startY);

            Color linearCol = color.SrgbToLinear();
            Half hR = (Half)linearCol.R;
            Half hG = (Half)linearCol.G;
            Half hB = (Half)linearCol.B;
            Half hA = (Half)1.0f; // Solid 100% target opacity

            bool useMask = wandTool != null && wandTool.HasSelection;

            if (ActiveLayer != null && !ActiveLayer.IsLocked && ActiveLayer.IsVisible)
            {
                EnsureCpuSynced();
                int bufferLen = atlasW * atlasH * 8;
                if (!IsStandaloneTextureMode && (_baseAtlasBuffer == null || !_hasPopulatedBaseAtlasBuffer || _baseAtlasBuffer.Length != bufferLen))
                {
                    RebuildBaseAtlasBuffer();
                }
                if (IsBaseTextureActive && _baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen)
                {
                    ActiveLayer.GpuData = _baseAtlasBuffer;
                    HasBaseTextureEdits = true;
                    if (_currentContext != null) _currentContext.HasBaseTextureEdits = true;
                }
                if (ActiveLayer.GpuData == null || ActiveLayer.GpuData.Length != bufferLen)
                {
                    ActiveLayer.GpuData = new byte[bufferLen];
                }

                bool[] submeshUvMask = BuildSubmeshUvMask(mesh, width, height, pos, size, out Rect2I uvBounds);
                bool hasValidUvMask = uvBounds.Size.X > 0 && uvBounds.Size.Y > 0;

                int bMinX = hasValidUvMask ? Math.Clamp(uvBounds.Position.X, 0, width - 1) : 0;
                int bMaxX = hasValidUvMask ? Math.Clamp(uvBounds.End.X - 1, 0, width - 1) : width - 1;
                int bMinY = hasValidUvMask ? Math.Clamp(uvBounds.Position.Y, 0, height - 1) : 0;
                int bMaxY = hasValidUvMask ? Math.Clamp(uvBounds.End.Y - 1, 0, height - 1) : height - 1;

                bool clipBase = !IsBaseTextureActive && (PreserveBaseAlpha || ActiveLayer.ClipToBaseAlpha) && _baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen;
                bool alphaLocked = ActiveLayer.IsAlphaLocked;

                unsafe
                {
                    ushort uR = BitConverter.HalfToUInt16Bits(hR);
                    ushort uG = BitConverter.HalfToUInt16Bits(hG);
                    ushort uB = BitConverter.HalfToUInt16Bits(hB);
                    ushort uA = BitConverter.HalfToUInt16Bits(hA);
                    ulong colorVal = (ulong)uR | ((ulong)uG << 16) | ((ulong)uB << 32) | ((ulong)uA << 48);

                    fixed (byte* pDst = ActiveLayer.GpuData, pBaseOuter = _baseAtlasBuffer)
                    {
                        ulong* uLayer = (ulong*)pDst;
                        Half* hLayerOuter = (Half*)pDst;
                        Half* hBaseOuter = (pBaseOuter != null && _baseAtlasBuffer.Length == bufferLen) ? (Half*)pBaseOuter : null;

                        void WriteFilledPixel(int pixelIndex)
                        {
                            int hOff = pixelIndex * 4;
                            if (alphaLocked)
                            {
                                float curA = (float)hLayerOuter[hOff + 3];
                                if (curA <= 0.001f) return;
                                hLayerOuter[hOff] = hR;
                                hLayerOuter[hOff + 1] = hG;
                                hLayerOuter[hOff + 2] = hB;
                            }
                            else if (clipBase && hBaseOuter != null)
                            {
                                float baseA = Mathf.Clamp((float)hBaseOuter[hOff + 3], 0f, 1f);
                                if (baseA <= 0.0001f)
                                {
                                    uLayer[pixelIndex] = 0;
                                }
                                else
                                {
                                    hLayerOuter[hOff] = hR;
                                    hLayerOuter[hOff + 1] = hG;
                                    hLayerOuter[hOff + 2] = hB;
                                    hLayerOuter[hOff + 3] = (Half)baseA;
                                }
                            }
                            else
                            {
                                uLayer[pixelIndex] = colorVal;
                            }
                        }

                        if (useMask && tolerance >= 0.99f)
                        {
                            // 100% Tolerance Fast Path with Selection: Fill matching mask pixels strictly within bounded submesh geometry
                            for (int y = bMinY; y <= bMaxY; y++)
                            {
                                int ay = startY + y;
                                int rowOffset = (startY + y) * atlasW;
                                int maskRow = y * width;
                                for (int x = bMinX; x <= bMaxX; x++)
                                {
                                    if (hasValidUvMask && !submeshUvMask[maskRow + x]) continue;
                                    int ax = startX + x;
                                    float maskVal = wandTool.GetPixelMaskValue(ax, ay);
                                    if (maskVal >= 0.5f)
                                    {
                                        WriteFilledPixel(rowOffset + (startX + x));
                                    }
                                }
                            }
                        }
                        else if (!useMask && tolerance >= 0.99f)
                        {
                            // 100% Tolerance Fast Path: Direct store over submesh geometry with zero allocations
                            for (int y = bMinY; y <= bMaxY; y++)
                            {
                                int rowOffset = (startY + y) * atlasW;
                                int maskRow = y * width;
                                for (int x = bMinX; x <= bMaxX; x++)
                                {
                                    if (!hasValidUvMask || submeshUvMask[maskRow + x])
                                    {
                                        WriteFilledPixel(rowOffset + (startX + x));
                                    }
                                }
                            }
                        }
                        else
                        {
                            // Tolerance-based flood fill with bounded queue from ArrayPool
                            int seedLocalX = width / 2;
                            int seedLocalY = height / 2;
                            if (hitUv.HasValue)
                            {
                                seedLocalX = Mathf.Clamp((int)(hitUv.Value.X * width), 0, width - 1);
                                seedLocalY = Mathf.Clamp((int)(hitUv.Value.Y * height), 0, height - 1);
                            }
                            else if (hasValidUvMask)
                            {
                                seedLocalX = uvBounds.Position.X + uvBounds.Size.X / 2;
                                seedLocalY = uvBounds.Position.Y + uvBounds.Size.Y / 2;
                            }

                            if (useMask && wandTool.GetPixelMaskValue(startX + seedLocalX, startY + seedLocalY) < 0.5f)
                            {
                                // Seed is outside the active selection mask: nothing to fill
                                return;
                            }

                            if (hasValidUvMask && !submeshUvMask[seedLocalY * width + seedLocalX])
                            {
                                int bestX = seedLocalX, bestY = seedLocalY;
                                float bestDistSq = float.MaxValue;
                                for (int dy = -16; dy <= 16; dy++)
                                {
                                    int cy = seedLocalY + dy;
                                    if (cy < 0 || cy >= height) continue;
                                    for (int dx = -16; dx <= 16; dx++)
                                    {
                                        int cx = seedLocalX + dx;
                                        if (cx < 0 || cx >= width) continue;
                                        if (submeshUvMask[cy * width + cx])
                                        {
                                            float dSq = dx * dx + dy * dy;
                                            if (dSq < bestDistSq)
                                            {
                                                bestDistSq = dSq;
                                                bestX = cx;
                                                bestY = cy;
                                            }
                                        }
                                    }
                                }
                                seedLocalX = bestX;
                                seedLocalY = bestY;
                            }

                            if (_baseAtlasBuffer == null || _baseAtlasBuffer.Length != bufferLen)
                            {
                                RebuildBaseAtlasBuffer();
                            }

                            bool[] fillMask = new bool[width * height];
                            int[] q = System.Buffers.ArrayPool<int>.Shared.Rent(width * height);
                            try
                            {
                                fixed (byte* pBase = _baseAtlasBuffer)
                                {
                                    Half* hBase = (Half*)pBase;
                                    Half* hLayer = (Half*)pDst;

                                    int seedAtlasIdx = ((startY + seedLocalY) * atlasW + (startX + seedLocalX)) * 4;

                                    float sR, sG, sB, sA;
                                    float layerA = (float)hLayer[seedAtlasIdx + 3];
                                    if (layerA > 0.05f)
                                    {
                                        sR = (float)hLayer[seedAtlasIdx];
                                        sG = (float)hLayer[seedAtlasIdx + 1];
                                        sB = (float)hLayer[seedAtlasIdx + 2];
                                        sA = layerA;
                                    }
                                    else if (hBase != null)
                                    {
                                        sR = (float)hBase[seedAtlasIdx];
                                        sG = (float)hBase[seedAtlasIdx + 1];
                                        sB = (float)hBase[seedAtlasIdx + 2];
                                        sA = (float)hBase[seedAtlasIdx + 3];
                                    }
                                    else
                                    {
                                        sR = 1f; sG = 1f; sB = 1f; sA = 1f;
                                    }

                                    int qHead = 0, qTail = 0;
                                    int seedIdx = seedLocalY * width + seedLocalX;
                                    fillMask[seedIdx] = true;
                                    q[qTail++] = seedIdx;

                                    while (qHead < qTail)
                                    {
                                        int curr = q[qHead++];
                                        int cx = curr % width;
                                        int cy = curr / width;

                                        void CheckNeighbor(int nx, int ny)
                                        {
                                            int nIdx = ny * width + nx;
                                            if (fillMask[nIdx]) return;
                                            if (hasValidUvMask && !submeshUvMask[nIdx]) return;
                                            if (useMask && wandTool.GetPixelMaskValue(startX + nx, startY + ny) < 0.5f) return;

                                            int atlasIdx = ((startY + ny) * atlasW + (startX + nx)) * 4;
                                            float cR, cG, cB, cA;
                                            float pA = (float)hLayer[atlasIdx + 3];
                                            if (pA > 0.05f)
                                            {
                                                cR = (float)hLayer[atlasIdx];
                                                cG = (float)hLayer[atlasIdx + 1];
                                                cB = (float)hLayer[atlasIdx + 2];
                                                cA = pA;
                                            }
                                            else if (hBase != null)
                                            {
                                                cR = (float)hBase[atlasIdx];
                                                cG = (float)hBase[atlasIdx + 1];
                                                cB = (float)hBase[atlasIdx + 2];
                                                cA = (float)hBase[atlasIdx + 3];
                                            }
                                            else
                                            {
                                                cR = 1f; cG = 1f; cB = 1f; cA = 1f;
                                            }

                                            if (sA > 0.001f && cA <= 0.001f) return;

                                            float dr = cR - sR;
                                            float dg = cG - sG;
                                            float db = cB - sB;
                                            float dist = MathF.Sqrt(0.299f * dr * dr + 0.587f * dg * dg + 0.114f * db * db);

                                            if (dist <= tolerance)
                                            {
                                                fillMask[nIdx] = true;
                                                q[qTail++] = nIdx;
                                            }
                                        }

                                        if (cx > 0) CheckNeighbor(cx - 1, cy);
                                        if (cx < width - 1) CheckNeighbor(cx + 1, cy);
                                        if (cy > 0) CheckNeighbor(cx, cy - 1);
                                        if (cy < height - 1) CheckNeighbor(cx, cy + 1);
                                    }
                                }
                            }
                            finally
                            {
                                System.Buffers.ArrayPool<int>.Shared.Return(q);
                            }

                            // 1-pixel dilation on bounded region
                            bool[] dilatedMask = (bool[])fillMask.Clone();
                            for (int y = bMinY; y <= bMaxY; y++)
                            {
                                int row = y * width;
                                for (int x = bMinX; x <= bMaxX; x++)
                                {
                                    if (fillMask[row + x])
                                    {
                                        void TryDilate(int dx, int dy)
                                        {
                                            int nx = x + dx;
                                            int ny = y + dy;
                                            if (nx >= 0 && nx < width && ny >= 0 && ny < height)
                                            {
                                                int nIdx = ny * width + nx;
                                                if ((!hasValidUvMask || submeshUvMask[nIdx]) && (!useMask || wandTool.GetPixelMaskValue(startX + nx, startY + ny) >= 0.5f))
                                                {
                                                    dilatedMask[nIdx] = true;
                                                }
                                            }
                                        }
                                        TryDilate(-1, 0);
                                        TryDilate(1, 0);
                                        TryDilate(0, -1);
                                        TryDilate(0, 1);
                                    }
                                }
                            }

                            for (int y = bMinY; y <= bMaxY; y++)
                            {
                                int rowOffset = (startY + y) * atlasW;
                                int maskRow = y * width;
                                for (int x = bMinX; x <= bMaxX; x++)
                                {
                                    if (dilatedMask[maskRow + x] && (!useMask || wandTool.GetPixelMaskValue(startX + x, startY + y) >= 0.5f))
                                    {
                                        WriteFilledPixel(rowOffset + (startX + x));
                                    }
                                }
                            }
                        }
                    }
                }

                if (IsBaseTextureActive)
                {
                    _baseAtlasBuffer = ActiveLayer.GpuData;
                    if (_currentContext != null) _currentContext.BaseAtlasBuffer = _baseAtlasBuffer;
                    SyncBaseTextureToGpu();
                    ApplyOverlayParametersToMeshes();
                }

                // Throttled dirty-rect GPU upload and recomposite (avoids 134MB PCIe freeze!)
                int dirtyAtlasX = startX + bMinX;
                int dirtyAtlasY = startY + bMinY;
                int dirtyAtlasW = Math.Max(1, bMaxX - bMinX + 1);
                int dirtyAtlasH = Math.Max(1, bMaxY - bMinY + 1);
                Rect2I dirtyRect = new Rect2I(dirtyAtlasX, dirtyAtlasY, dirtyAtlasW, dirtyAtlasH);

                UpdateActiveLayerGpuTextureThrottled(dirtyRect);
                RecompositeGpuLayers(dirtyRect);
            }

            RecordUndoSnapshot();

            if (!string.IsNullOrEmpty(_activeMaterialKey) && MeshHierarchy != null)
            {
                MeshHierarchy.MarkMaterialDirty(_activeMaterialKey, this);
            }
            else
            {
                MeshHierarchy?.MarkSubmeshDirty(mesh);
            }

            GD.Print($"[SkinLayerManager] Bucket filled submesh '{mesh.Name}' with {color.ToHtml()} (Tol={tolerance:F2}, UseMask={useMask}, HitUV={hitUv})");
        }

        public bool StampDecalToAtlas(
            Vector2 hitUv, 
            Texture2D decalTexture, 
            float rotationDeg, 
            float scale, 
            MagicWandTool wandTool = null,
            Vector3 decalRight = default,
            Vector3 decalDown = default,
            Vector3 worldTangent = default,
            Vector3 worldBitangent = default,
            float unitsU = 1.0f,
            float unitsV = 1.0f,
            Vector2? explicitPixelSize = null)
        {
            var stampAtlasMgr = _activeAtlasManager;
            if (decalTexture == null || _targetMesh == null || !GodotObject.IsInstanceValid(_targetMesh) || stampAtlasMgr == null || !GodotObject.IsInstanceValid(stampAtlasMgr))
            {
                return false;
            }

            if (_targetMesh.MaterialOverlay is not ShaderMaterial sm) return false;

            var posVar = sm.GetShaderParameter("position_in_atlas");
            var sizeVar = sm.GetShaderParameter("size_in_atlas");
            if (posVar.VariantType != Variant.Type.Vector2 || sizeVar.VariantType != Variant.Type.Vector2) return false;

            Vector2 pos = posVar.AsVector2();
            Vector2 size = sizeVar.AsVector2();

            var rd = RenderingServer.GetRenderingDevice();
            var ridVal = stampAtlasMgr.Get("atlas_texture_rid");
            if (ridVal.VariantType != Variant.Type.Rid) return false;
            Rid rid = ridVal.AsRid();
            if (!rid.IsValid || rd == null) return false;

            int atlasW = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int atlasH = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;

            Image decalImg = decalTexture.GetImage();
            if (decalImg == null) return false;
            if (decalImg.IsCompressed()) decalImg.Decompress();
            if (decalImg.GetFormat() != Image.Format.Rgba8) decalImg.Convert(Image.Format.Rgba8);

            int dW = decalImg.GetWidth();
            int dH = decalImg.GetHeight();
            if (dW <= 0 || dH <= 0) return false;

            byte[] rawDecal = decalImg.GetData();

            RecordInitialSnapshot();

            Vector2 atlasUv = explicitPixelSize.HasValue ? hitUv : (hitUv * size + pos);
            Vector2 centerPx = new Vector2(atlasUv.X * atlasW, atlasUv.Y * atlasH);

            float halfExtX;
            float halfExtY;
            if (explicitPixelSize.HasValue && explicitPixelSize.Value.X > 0 && explicitPixelSize.Value.Y > 0)
            {
                halfExtX = explicitPixelSize.Value.X * 0.5f;
                halfExtY = explicitPixelSize.Value.Y * 0.5f;
            }
            else
            {
                float aspect = (float)dW / dH;
                float spanU = (aspect >= 1.0f) ? scale : scale * aspect;
                float spanV = (aspect >= 1.0f) ? scale / aspect : scale;
                halfExtX = (spanU * size.X * atlasW) * 0.5f;
                halfExtY = (spanV * size.Y * atlasH) * 0.5f;
            }

            if (halfExtX < 1.0f) halfExtX = 1.0f;
            if (halfExtY < 1.0f) halfExtY = 1.0f;

            float rad = Mathf.DegToRad(rotationDeg);
            float cosR = Mathf.Cos(rad);
            float sinR = Mathf.Sin(rad);

            bool use3DProjection = decalRight.LengthSquared() > 0.001f && worldTangent.LengthSquared() > 0.001f;
            Vector3 T = worldTangent * unitsU;
            Vector3 B = worldBitangent * unitsV;

            float decalSizeX = (halfExtX * 2.0f / (size.X * atlasW)) * unitsU;
            float decalSizeZ = (halfExtY * 2.0f / (size.Y * atlasH)) * unitsV;
            if (decalSizeX < 1e-4f) decalSizeX = 1e-4f;
            if (decalSizeZ < 1e-4f) decalSizeZ = 1e-4f;

            float dU_decalX = T.Dot(decalRight) / decalSizeX;
            float dV_decalX = B.Dot(decalRight) / decalSizeX;
            float dU_decalZ = T.Dot(decalDown) / decalSizeZ;
            float dV_decalZ = B.Dot(decalDown) / decalSizeZ;

            float submeshW = size.X * atlasW;
            float submeshH = size.Y * atlasH;

            float diag = Mathf.Sqrt(halfExtX * halfExtX + halfExtY * halfExtY) * 2.5f;
            int minX = Mathf.Clamp((int)(centerPx.X - diag), 0, atlasW - 1);
            int maxX = Mathf.Clamp((int)(centerPx.X + diag), 0, atlasW - 1);
            int minY = Mathf.Clamp((int)(centerPx.Y - diag), 0, atlasH - 1);
            int maxY = Mathf.Clamp((int)(centerPx.Y + diag), 0, atlasH - 1);

            bool[] submeshMask = null;
            if (_targetMesh != null)
            {
                submeshMask = BuildSubmeshUvMask(_targetMesh, atlasW, atlasH, pos, size, out _);
            }

            int bufferLen = atlasW * atlasH * 8;
            if (ActiveLayer != null)
            {
                if (ActiveLayer.GpuData == null || ActiveLayer.GpuData.Length != bufferLen)
                {
                    ActiveLayer.GpuData = new byte[bufferLen];
                }
                unsafe
                {
                    fixed (byte* pDst = ActiveLayer.GpuData, pDecal = rawDecal)
                    {
                        Half* hLayer = (Half*)pDst;
                        for (int y = minY; y <= maxY; y++)
                        {
                            int rowOffset = y * atlasW * 4;
                            for (int x = minX; x <= maxX; x++)
                            {
                                // Submesh mask is bypassed when no Magic Wand selection mask is active to prevent clipping on surface relief, folds, and seams

                                float rx, ry;
                                if (use3DProjection)
                                {
                                    float deltaU = (float)(x - centerPx.X) / submeshW;
                                    float deltaV = (float)(y - centerPx.Y) / submeshH;
                                    rx = (deltaU * dU_decalX + deltaV * dV_decalX) * 2.0f;
                                    ry = (deltaU * dU_decalZ + deltaV * dV_decalZ) * 2.0f;
                                }
                                else
                                {
                                    float dx = (float)(x - centerPx.X);
                                    float dy = (float)(y - centerPx.Y);
                                    float localX = dx * cosR + dy * sinR;
                                    float localY = -dx * sinR + dy * cosR;
                                    rx = localX / halfExtX;
                                    ry = localY / halfExtY;
                                }

                                if (Mathf.Abs(rx) > 1.0f || Mathf.Abs(ry) > 1.0f) continue;
                                if (wandTool != null && wandTool.HasActiveSelection && !wandTool.IsPixelSelected(x, y)) continue;

                                float du = (rx + 1.0f) * 0.5f;
                                float dv = (ry + 1.0f) * 0.5f;

                                int px = Mathf.Clamp((int)(du * dW), 0, dW - 1);
                                int py = Mathf.Clamp((int)(dv * dH), 0, dH - 1);

                                int dOff = (py * dW + px) * 4;
                                byte rawA = pDecal[dOff + 3];
                                if (rawA == 0) continue;

                                float dAlpha = rawA / 255.0f;
                                Color dCol = new Color(pDecal[dOff] / 255.0f, pDecal[dOff + 1] / 255.0f, pDecal[dOff + 2] / 255.0f, dAlpha).SrgbToLinear();
                                if (dCol.A <= 0.001f) continue;

                                int idx = rowOffset + x * 4;
                                float curR = (float)hLayer[idx];
                                float curG = (float)hLayer[idx + 1];
                                float curB = (float)hLayer[idx + 2];
                                float curA = (float)hLayer[idx + 3];

                                float outA = Mathf.Clamp(dCol.A + curA * (1.0f - dCol.A), 0.0f, 1.0f);
                                float outR = (outA > 0.0f) ? (dCol.R * dCol.A + curR * curA * (1.0f - dCol.A)) / outA : dCol.R;
                                float outG = (outA > 0.0f) ? (dCol.G * dCol.A + curG * curA * (1.0f - dCol.A)) / outA : dCol.G;
                                float outB = (outA > 0.0f) ? (dCol.B * dCol.A + curB * curA * (1.0f - dCol.A)) / outA : dCol.B;

                                hLayer[idx] = (Half)outR;
                                hLayer[idx + 1] = (Half)outG;
                                hLayer[idx + 2] = (Half)outB;
                                hLayer[idx + 3] = (Half)outA;
                            }
                        }
                    }
                }
            }

            SyncActiveLayerGpuTexture();
            RecompositeGpuLayers();
            RecordUndoSnapshot();

            if (_targetMesh != null && MeshHierarchy != null)
            {
                MeshHierarchy.MarkSubmeshDirty(_targetMesh);
            }

            GD.Print($"[SkinLayerManager] Decal successfully stamped to atlas at ({centerPx.X:F0}, {centerPx.Y:F0})");
            return true;
        }

        public Texture2D GetAtlasTextureResource()
        {
            if (IsStandaloneTextureMode && _standaloneCompositeTexture != null)
            {
                return _standaloneCompositeTexture;
            }
            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                var rd = RenderingServer.GetRenderingDevice();
                var fullRes = _activeAtlasManager.Get("full_composite_resource");
                if (fullRes.VariantType == Variant.Type.Object && fullRes.AsGodotObject() is Texture2D fullTex)
                {
                    if (fullTex is not Texture2Drd trd || (trd.TextureRdRid.IsValid && rd != null && rd.TextureIsValid(trd.TextureRdRid)))
                        return fullTex;
                }
                var texRes = _activeAtlasManager.Get("atlas_texture_resource");
                if (texRes.VariantType == Variant.Type.Object && texRes.AsGodotObject() is Texture2D t2d)
                {
                    if (t2d is not Texture2Drd trd || (trd.TextureRdRid.IsValid && rd != null && rd.TextureIsValid(trd.TextureRdRid)))
                        return t2d;
                }
            }
            if (_standaloneCompositeTexture != null)
            {
                return _standaloneCompositeTexture;
            }
            return null;
        }

        private Texture2D ResolveRenderReadyAtlasResource(string propertyName)
        {
            if (_activeAtlasManager == null || !GodotObject.IsInstanceValid(_activeAtlasManager)) return null;
            var res = _activeAtlasManager.Get(propertyName);
            if (res.VariantType == Variant.Type.Object && res.AsGodotObject() is Texture2D tex && IsTextureRenderReady(tex))
            {
                return tex;
            }
            return null;
        }

        private bool HasVisibleLayerInRange(int startInclusive, int endExclusive)
        {
            int lo = Math.Max(0, startInclusive);
            int hi = Math.Min(_layers.Count, endExclusive);
            for (int i = lo; i < hi; i++)
            {
                if (_layers[i] != null && _layers[i].IsVisible) return true;
            }
            return false;
        }

        /// <summary>
        /// Exposes the live GPU layer resources (below, active, above, base) used by the 2D UV canvas
        /// so 3D GPU brush strokes appear in real time without waiting for CPU readback.
        /// </summary>
        public bool TryGetLiveCanvasTextures(
            out Texture2D belowTex,
            out Texture2D activeTex,
            out Texture2D aboveTex,
            out Texture2D baseTex,
            out Texture2D fallbackAtlasTex)
        {
            belowTex = null;
            activeTex = null;
            aboveTex = null;
            baseTex = null;
            fallbackAtlasTex = null;

            if (IsStandaloneTextureMode || _activeAtlasManager == null || !GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                return false;
            }

            bool hasBelow = !IsBaseTextureActive && _activeLayerIndex > 0 && HasVisibleLayerInRange(0, _activeLayerIndex);
            bool hasAbove = IsBaseTextureActive
                ? HasVisibleLayerInRange(0, _layers.Count)
                : (_activeLayerIndex >= 0 && _activeLayerIndex + 1 < _layers.Count && HasVisibleLayerInRange(_activeLayerIndex + 1, _layers.Count));

            belowTex = hasBelow ? ResolveRenderReadyAtlasResource("atlas_texture_resource") : null;
            activeTex = (!IsBaseTextureActive && ActiveLayer != null) ? ResolveRenderReadyAtlasResource("active_layer_resource") : null;
            aboveTex = hasAbove ? ResolveRenderReadyAtlasResource("composite_above_resource") : null;
            baseTex = GetBaseTextureResource();
            if (baseTex != null && !IsTextureRenderReady(baseTex)) baseTex = null;
            fallbackAtlasTex = GetAtlasTextureResource();

            return activeTex != null || belowTex != null || aboveTex != null || fallbackAtlasTex != null;
        }

        private Texture2Drd _baseTextureResource;
        private bool _hasPopulatedBaseAtlasBuffer = false;
        public bool HasPopulatedBaseAtlasBuffer => _hasPopulatedBaseAtlasBuffer;

        public Texture2D GetBaseTextureResourceForAtlas(Node atlasMgr)
        {
            if (atlasMgr == null || !GodotObject.IsInstanceValid(atlasMgr)) return null;
            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null) return null;

            var baseResVal = atlasMgr.Get("base_texture_resource");
            if (baseResVal.VariantType == Variant.Type.Object && baseResVal.AsGodotObject() is Texture2Drd baseResTd)
            {
                if (baseResTd.TextureRdRid.IsValid && rd.TextureIsValid(baseResTd.TextureRdRid))
                {
                    return baseResTd;
                }
            }

            var baseRidVal = atlasMgr.Get("base_texture_rid");
            if (baseRidVal.VariantType == Variant.Type.Rid)
            {
                Rid baseRid = baseRidVal.AsRid();
                if (baseRid.IsValid && rd.TextureIsValid(baseRid))
                {
                    if (atlasMgr.HasMethod("_apply_texture_to_texture_resource"))
                    {
                        atlasMgr.Call("_apply_texture_to_texture_resource");
                        var refreshed = atlasMgr.Get("base_texture_resource");
                        if (refreshed.VariantType == Variant.Type.Object && refreshed.AsGodotObject() is Texture2D rTex && IsTextureRenderReady(rTex))
                        {
                            return rTex;
                        }
                    }
                    if (_baseTextureResource == null || !GodotObject.IsInstanceValid(_baseTextureResource) || _baseTextureResource.TextureRdRid != baseRid)
                    {
                        _baseTextureResource = new Texture2Drd { TextureRdRid = baseRid };
                    }
                    return _baseTextureResource;
                }
            }
            return null;
        }

        public Texture2D GetBaseTextureResource()
        {
            if (IsStandaloneTextureMode && _standaloneBaseTexture != null)
            {
                return _standaloneBaseTexture;
            }
            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                if (_baseAtlasBuffer == null || !_hasPopulatedBaseAtlasBuffer)
                {
                    RebuildBaseAtlasBuffer();
                }

                var tex = GetBaseTextureResourceForAtlas(_activeAtlasManager);
                if (tex != null) return tex;
            }
            if (_standaloneBaseTexture != null)
            {
                return _standaloneBaseTexture;
            }
            return null;
        }

        public void UpdateStandaloneComposite(Rect2I? dirtyRect = null)
        {
            if (_activeAtlasManager != null || _standaloneCompositeTexture == null) return;
            int w = CanvasSize.X > 0 ? CanvasSize.X : 512;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 512;
            if (_layers == null || _layers.Count == 0) return;

            var baked = BakeCompositeImageFromLayers(_layers, w, h);
            if (baked != null && !baked.IsEmpty())
            {
                _standaloneCompositeTexture.SetImage(baked);
            }
        }

        public void EnsureCpuCompositeBufferSynced()
     {
         EnsureCpuSynced();
         int atlasW = CanvasSize.X > 0 ? CanvasSize.X : 2048;
         int atlasH = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
         int bufferLen = atlasW * atlasH * 8;

         if (_baseAtlasBuffer == null || !_hasPopulatedBaseAtlasBuffer || _baseAtlasBuffer.Length != bufferLen)
         {
             RebuildBaseAtlasBuffer();
         }

         if (_compositeBuffer == null || _compositeBuffer.Length != bufferLen)
         {
             _compositeBuffer = new byte[bufferLen];
         }
         else
         {
             Array.Clear(_compositeBuffer, 0, _compositeBuffer.Length);
         }

         if (_baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen && !IsStandaloneTextureMode)
         {
             Buffer.BlockCopy(_baseAtlasBuffer, 0, _compositeBuffer, 0, bufferLen);
         }

         for (int i = 0; i < _layers.Count; i++)
         {
             var layer = _layers[i];
             if (!layer.IsVisible || layer.GpuData == null || layer.GpuData.Length != bufferLen) continue;
             BlendLayerBuffer(_compositeBuffer, layer.GpuData, layer.Opacity, layer.BlendMode, _baseAtlasBuffer);
         }
     }

        public byte[] CompositeBuffer => _compositeBuffer;
        public byte[] BaseAtlasBuffer => _baseAtlasBuffer;

        public Color GetVisibleColorAtAtlasPx(int x, int y)
        {
            int atlasSize = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            if (x < 0 || x >= atlasSize || y < 0 || y >= atlasSize) return Colors.White;

            if (_baseAtlasBuffer == null || !_hasPopulatedBaseAtlasBuffer || _baseAtlasBuffer.Length < atlasSize * atlasSize * 8)
            {
                RebuildBaseAtlasBuffer();
            }

            int idx = (y * atlasSize + x) * 4;
            unsafe
            {
                float baseR = 1.0f, baseG = 1.0f, baseB = 1.0f;
                if (_baseAtlasBuffer != null && _baseAtlasBuffer.Length >= (idx + 4) * 2)
                {
                    fixed (byte* pBase = _baseAtlasBuffer)
                    {
                        Half* hBase = (Half*)pBase;
                        baseR = (float)hBase[idx];
                        baseG = (float)hBase[idx + 1];
                        baseB = (float)hBase[idx + 2];
                    }
                }

                if (_compositeBuffer != null && _compositeBuffer.Length >= (idx + 4) * 2)
                {
                    fixed (byte* pComp = _compositeBuffer)
                    {
                        Half* hComp = (Half*)pComp;
                        float r = (float)hComp[idx];
                        float g = (float)hComp[idx + 1];
                        float b = (float)hComp[idx + 2];
                        float a = (float)hComp[idx + 3];

                        if (a >= 0.999f)
                        {
                            return new Color(r, g, b, 1.0f).LinearToSrgb();
                        }
                        if (a > 0.001f)
                        {
                            float finalR = r * a + baseR * (1.0f - a);
                            float finalG = g * a + baseG * (1.0f - a);
                            float finalB = b * a + baseB * (1.0f - a);
                            return new Color(finalR, finalG, finalB, 1.0f).LinearToSrgb();
                        }
                    }
                }

                return new Color(baseR, baseG, baseB, 1.0f).LinearToSrgb();
            }
        }

        public unsafe Rect2I PaintDab2D(
            Vector2 atlasPx,
            Color color,
            float sizePx,
            float hardness,
            float flow,
            bool isErase,
            MagicWandTool wandTool = null,
            BrushShapeType shape = BrushShapeType.SoftCircle,
            Texture2D brushTex = null)
        {
            var layer = ActiveLayer;
            if (layer == null || layer.IsLocked || !layer.IsVisible) return new Rect2I();

            int atlasW = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int atlasH = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            int bufferLen = atlasW * atlasH * 8;
            if (!IsStandaloneTextureMode && (_baseAtlasBuffer == null || !_hasPopulatedBaseAtlasBuffer || _baseAtlasBuffer.Length != bufferLen))
            {
                RebuildBaseAtlasBuffer();
            }
            if (IsBaseTextureActive && _baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen)
            {
                layer.GpuData = _baseAtlasBuffer;
            }
            if (layer.GpuData == null || layer.GpuData.Length != bufferLen)
            {
                layer.GpuData = new byte[bufferLen];
            }

            float radius = sizePx * 0.5f;
            if (radius < 0.5f) radius = 0.5f;
            int intRadius = Mathf.CeilToInt(radius);

            int minX = Mathf.Clamp((int)(atlasPx.X - intRadius), 0, atlasW - 1);
            int maxX = Mathf.Clamp((int)(atlasPx.X + intRadius), 0, atlasW - 1);
            int minY = Mathf.Clamp((int)(atlasPx.Y - intRadius), 0, atlasH - 1);
            int maxY = Mathf.Clamp((int)(atlasPx.Y + intRadius), 0, atlasH - 1);

            float rSq = radius * radius;
            float hardFrac = Mathf.Clamp(hardness, 0.0f, 0.99f);
            float innerRadius = radius * hardFrac;
            float innerRadiusSq = innerRadius * innerRadius;
            float invFadeRange = 1.0f / MathF.Max(0.001f, radius - innerRadius);

            Color linCol = color.SrgbToLinear();

            Image brushImg = null;
            if ((shape == BrushShapeType.Splatter || shape == BrushShapeType.Grunge) && brushTex != null)
            {
                brushImg = brushTex.GetImage();
                if (brushImg != null && brushImg.IsCompressed()) brushImg.Decompress();
            }

            bool clipBase = !IsBaseTextureActive && (PreserveBaseAlpha || layer.ClipToBaseAlpha) && _baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen;
            bool eraseBaseCutout = isErase && (IsBaseTextureActive || EraseBaseAlphaMode);

            fixed (byte* pDst = layer.GpuData, pBase = _baseAtlasBuffer)
            {
                Half* hLayer = (Half*)pDst;
                Half* hBase = (pBase != null && _baseAtlasBuffer.Length == bufferLen) ? (Half*)pBase : null;
                for (int y = minY; y <= maxY; y++)
                {
                    int rowOffset = y * atlasW * 4;
                    float dy = y - atlasPx.Y;
                    float dySq = dy * dy;
                    if (shape != BrushShapeType.Square && dySq > rSq) continue;

                    float absY = MathF.Abs(dy);
                    int rowMinX = minX;
                    int rowMaxX = maxX;
                    if (shape != BrushShapeType.Square)
                    {
                        float spanX = MathF.Sqrt(rSq - dySq);
                        rowMinX = Math.Max(minX, (int)(atlasPx.X - spanX));
                        rowMaxX = Math.Min(maxX, (int)(atlasPx.X + spanX));
                    }

                    for (int x = rowMinX; x <= rowMaxX; x++)
                    {
                        float dx = x - atlasPx.X;
                        float absX = MathF.Abs(dx);

                        float falloff = 0.0f;

                        if (shape == BrushShapeType.Square)
                        {
                            if (absX > radius || absY > radius) continue;
                            float maxDist = Math.Max(absX, absY);
                            if (maxDist <= innerRadius)
                            {
                                falloff = 1.0f;
                            }
                            else
                            {
                                float t = (maxDist - innerRadius) / Math.Max(0.001f, radius - innerRadius);
                                falloff = Mathf.Clamp(1.0f - t, 0.0f, 1.0f);
                            }
                        }
                        else if (shape == BrushShapeType.HardCircle)
                        {
                            falloff = 1.0f;
                        }
                        else if (shape == BrushShapeType.Splatter || shape == BrushShapeType.Grunge)
                        {
                            float dSq = dx * dx + dySq;
                            if (dSq > rSq) continue;
                            float dist = Mathf.Sqrt(dSq);
                            float baseFalloff = (dist <= innerRadius) ? 1.0f : Mathf.Clamp(1.0f - (dist - innerRadius) / Math.Max(0.001f, radius - innerRadius), 0.0f, 1.0f);

                            if (brushImg != null)
                            {
                                float u = Math.Clamp((dx + radius) / (radius * 2.0f), 0.0f, 1.0f);
                                float v = Math.Clamp((dy + radius) / (radius * 2.0f), 0.0f, 1.0f);
                                int bx = Math.Clamp((int)(u * brushImg.GetWidth()), 0, brushImg.GetWidth() - 1);
                                int by = Math.Clamp((int)(v * brushImg.GetHeight()), 0, brushImg.GetHeight() - 1);
                                Color bPixel = brushImg.GetPixel(bx, by);
                                falloff = baseFalloff * bPixel.A;
                            }
                            else
                            {
                                falloff = baseFalloff;
                            }
                        }
                        else // SoftCircle
                        {
                            float dSq = dx * dx + dySq;
                            if (dSq > rSq) continue;
                            if (dSq <= innerRadiusSq)
                            {
                                falloff = 1.0f;
                            }
                            else
                            {
                                float dist = MathF.Sqrt(dSq);
                                float t = (dist - innerRadius) * invFadeRange;
                                falloff = Math.Clamp(1.0f - t, 0.0f, 1.0f);
                                falloff = falloff * falloff * (3.0f - 2.0f * falloff);
                            }
                        }

                        float wandWeight = 1.0f;
                        if (wandTool != null && wandTool.HasActiveSelection)
                        {
                            float maskVal = wandTool.GetPixelMaskValue(x, y);
                            if (maskVal < 0.5f) continue;
                            wandWeight = Math.Clamp((maskVal - 0.5f) / 0.5f, 0.0f, 1.0f);
                        }

                        float dabAlpha = falloff * flow * wandWeight;
                        if (dabAlpha <= 0.0001f) continue;

                        int idx = rowOffset + x * 4;

                        if (isErase)
                        {
                            if (layer.IsAlphaLocked) continue;
                            float curA = (float)hLayer[idx + 3];
                            hLayer[idx + 3] = (Half)Mathf.Clamp(curA * (1.0f - dabAlpha), 0.0f, 1.0f);
                            if (eraseBaseCutout && !IsBaseTextureActive && hBase != null && (_baseLayer == null || !_baseLayer.IsLocked))
                            {
                                float curBaseA = (float)hBase[idx + 3];
                                hBase[idx + 3] = (Half)Mathf.Clamp(curBaseA * (1.0f - dabAlpha), 0.0f, 1.0f);
                            }
                        }
                        else
                        {
                            float effDabAlpha = dabAlpha;
                            float maxAllowedA = 1.0f;
                            if (clipBase && hBase != null)
                            {
                                maxAllowedA = Mathf.Clamp((float)hBase[idx + 3], 0.0f, 1.0f);
                                effDabAlpha *= maxAllowedA;
                                if (effDabAlpha <= 0.0001f) continue;
                            }

                            float curR = (float)hLayer[idx];
                            float curG = (float)hLayer[idx + 1];
                            float curB = (float)hLayer[idx + 2];
                            float curA = (float)hLayer[idx + 3];

                            if (layer.IsAlphaLocked)
                            {
                                if (curA <= 0.001f) continue;
                                float t = Math.Clamp(effDabAlpha, 0.0f, 1.0f);
                                float outR = curR * (1.0f - t) + linCol.R * t;
                                float outG = curG * (1.0f - t) + linCol.G * t;
                                float outB = curB * (1.0f - t) + linCol.B * t;

                                hLayer[idx] = (Half)outR;
                                hLayer[idx + 1] = (Half)outG;
                                hLayer[idx + 2] = (Half)outB;
                                hLayer[idx + 3] = (Half)curA;
                            }
                            else
                            {
                                float rawOutA = Mathf.Clamp(effDabAlpha + curA * (1.0f - effDabAlpha), 0.0f, 1.0f);
                                float outA = clipBase ? Mathf.Min(rawOutA, maxAllowedA) : rawOutA;
                                float outR = (rawOutA > 0.0001f) ? (linCol.R * effDabAlpha + curR * curA * (1.0f - effDabAlpha)) / rawOutA : linCol.R;
                                float outG = (rawOutA > 0.0001f) ? (linCol.G * effDabAlpha + curG * curA * (1.0f - effDabAlpha)) / rawOutA : linCol.G;
                                float outB = (rawOutA > 0.0001f) ? (linCol.B * effDabAlpha + curB * curA * (1.0f - effDabAlpha)) / rawOutA : linCol.B;

                                hLayer[idx] = (Half)outR;
                                hLayer[idx + 1] = (Half)outG;
                                hLayer[idx + 2] = (Half)outB;
                                hLayer[idx + 3] = (Half)outA;
                            }
                        }
                    }
                }
            }
            layer.IsCpuSynced = true;
            if (IsBaseTextureActive || (eraseBaseCutout && (_baseLayer == null || !_baseLayer.IsLocked)))
            {
                bool wasEd = HasBaseTextureEdits;
                bool wasAlphaEd = HasBaseAlphaEdits;
                HasBaseTextureEdits = true;
                if (isErase)
                {
                    HasBaseAlphaEdits = true;
                    EnableAlphaTransparency = true;
                    Update3DMaterialTransparency(true);
                }
                if (_currentContext != null)
                {
                    _currentContext.BaseAtlasBuffer = _baseAtlasBuffer;
                    _currentContext.HasBaseTextureEdits = true;
                    _currentContext.HasBaseAlphaEdits = HasBaseAlphaEdits;
                    _currentContext.EnableAlphaTransparency = EnableAlphaTransparency;
                }
                if (!IsBaseTextureActive)
                {
                    SyncBaseTextureToGpu();
                }
                if (!wasEd || (isErase && !wasAlphaEd))
                {
                    ApplyOverlayParametersToMeshes();
                }
            }
            return new Rect2I(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }

        public Rect2I PaintStroke2D(
            Vector2 fromAtlasPx,
            Vector2 toAtlasPx,
            Color color,
            float sizePx,
            float hardness,
            float flow,
            bool isErase,
            MagicWandTool wandTool = null,
            BrushShapeType shape = BrushShapeType.SoftCircle,
            Texture2D brushTex = null)
        {
            int atlasSize = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            float radius = sizePx * 0.5f;
            int intRadius = Mathf.CeilToInt(radius);
            int minX = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(fromAtlasPx.X, toAtlasPx.X) - intRadius), 0, atlasSize - 1);
            int maxX = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(fromAtlasPx.X, toAtlasPx.X) + intRadius), 0, atlasSize - 1);
            int minY = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(fromAtlasPx.Y, toAtlasPx.Y) - intRadius), 0, atlasSize - 1);
            int maxY = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(fromAtlasPx.Y, toAtlasPx.Y) + intRadius), 0, atlasSize - 1);

            float dist = fromAtlasPx.DistanceTo(toAtlasPx);
            float brushRadius = sizePx * 0.5f;
            float stepDistance = MathF.Max(4.0f, brushRadius * 0.35f);
            int steps = Math.Clamp((int)MathF.Ceiling(dist / stepDistance), 1, 32);

            for (int i = 1; i <= steps; i++)
            {
                float t = (float)i / steps;
                Vector2 pt = fromAtlasPx.Lerp(toAtlasPx, t);
                PaintDab2D(pt, color, sizePx, hardness, flow, isErase, wandTool, shape, brushTex);
            }

            return new Rect2I(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }

        public unsafe Rect2I PaintCloneDab2D(
            Vector2 targetAtlasPx,
            Vector2 sourceAtlasPx,
            byte[] sampleBuffer,
            float sizePx,
            float hardness,
            float flow,
            MagicWandTool wandTool = null,
            BrushShapeType shape = BrushShapeType.SoftCircle,
            Texture2D brushTex = null)
        {
            var layer = ActiveLayer;
            if (layer == null || layer.IsLocked || !layer.IsVisible) return new Rect2I();

            int atlasW = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int atlasH = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            int bufferLen = atlasW * atlasH * 8;
            if (!IsStandaloneTextureMode && (_baseAtlasBuffer == null || !_hasPopulatedBaseAtlasBuffer || _baseAtlasBuffer.Length != bufferLen))
            {
                RebuildBaseAtlasBuffer();
            }
            if (IsBaseTextureActive && _baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen)
            {
                layer.GpuData = _baseAtlasBuffer;
            }
            if (layer.GpuData == null || layer.GpuData.Length != bufferLen)
            {
                layer.GpuData = new byte[bufferLen];
            }
            if (sampleBuffer == null || sampleBuffer.Length != bufferLen) return new Rect2I();

            float radius = sizePx * 0.5f;
            if (radius < 0.5f) radius = 0.5f;
            int intRadius = Mathf.CeilToInt(radius);

            int minX = Mathf.Clamp((int)(targetAtlasPx.X - intRadius), 0, atlasW - 1);
            int maxX = Mathf.Clamp((int)(targetAtlasPx.X + intRadius), 0, atlasW - 1);
            int minY = Mathf.Clamp((int)(targetAtlasPx.Y - intRadius), 0, atlasH - 1);
            int maxY = Mathf.Clamp((int)(targetAtlasPx.Y + intRadius), 0, atlasH - 1);

            float rSq = radius * radius;
            float hardFrac = Mathf.Clamp(hardness, 0.0f, 0.99f);
            float innerRadius = radius * hardFrac;
            float innerRadiusSq = innerRadius * innerRadius;
            float invFadeRange = 1.0f / MathF.Max(0.001f, radius - innerRadius);

            int offsetPxX = (int)Math.Round(sourceAtlasPx.X - targetAtlasPx.X);
            int offsetPxY = (int)Math.Round(sourceAtlasPx.Y - targetAtlasPx.Y);

            fixed (byte* pDst = layer.GpuData, pSample = sampleBuffer)
            {
                Half* hLayer = (Half*)pDst;
                Half* hSample = (Half*)pSample;

                for (int y = minY; y <= maxY; y++)
                {
                    int rowOffset = y * atlasW * 4;
                    float dy = y - targetAtlasPx.Y;
                    float dySq = dy * dy;
                    if (shape != BrushShapeType.Square && dySq > rSq) continue;

                    int srcY = y + offsetPxY;
                    if (srcY < 0 || srcY >= atlasH) continue;
                    int srcRowOffset = srcY * atlasW * 4;

                    int rowMinX = minX;
                    int rowMaxX = maxX;
                    if (shape != BrushShapeType.Square)
                    {
                        float spanX = MathF.Sqrt(rSq - dySq);
                        rowMinX = Math.Max(minX, (int)(targetAtlasPx.X - spanX));
                        rowMaxX = Math.Min(maxX, (int)(targetAtlasPx.X + spanX));
                    }

                    for (int x = rowMinX; x <= rowMaxX; x++)
                    {
                        int srcX = x + offsetPxX;
                        if (srcX < 0 || srcX >= atlasW) continue;

                        float dx = x - targetAtlasPx.X;
                        float falloff = 0.0f;

                        if (shape == BrushShapeType.HardCircle)
                        {
                            falloff = 1.0f;
                        }
                        else
                        {
                            float dSq = dx * dx + dySq;
                            if (dSq > rSq) continue;
                            if (dSq <= innerRadiusSq)
                            {
                                falloff = 1.0f;
                            }
                            else
                            {
                                float dist = MathF.Sqrt(dSq);
                                float t = (dist - innerRadius) * invFadeRange;
                                falloff = Math.Clamp(1.0f - t, 0.0f, 1.0f);
                                falloff = falloff * falloff * (3.0f - 2.0f * falloff);
                            }
                        }

                        float wandWeight = 1.0f;
                        if (wandTool != null && wandTool.HasActiveSelection)
                        {
                            float maskVal = wandTool.GetPixelMaskValue(x, y);
                            if (maskVal < 0.5f) continue;
                            wandWeight = Math.Clamp((maskVal - 0.5f) / 0.5f, 0.0f, 1.0f);
                        }

                        int srcIdx = srcRowOffset + srcX * 4;
                        float sampleA = (float)hSample[srcIdx + 3];
                        if (sampleA <= 0.0001f) continue;

                        float dabAlpha = falloff * flow * wandWeight * sampleA;
                        if (dabAlpha <= 0.0001f) continue;

                        float sampleR = (float)hSample[srcIdx];
                        float sampleG = (float)hSample[srcIdx + 1];
                        float sampleB = (float)hSample[srcIdx + 2];

                        int idx = rowOffset + x * 4;
                        float curR = (float)hLayer[idx];
                        float curG = (float)hLayer[idx + 1];
                        float curB = (float)hLayer[idx + 2];
                        float curA = (float)hLayer[idx + 3];

                        if (layer.IsAlphaLocked)
                        {
                            if (curA <= 0.001f) continue;
                            float t = Math.Clamp(dabAlpha, 0.0f, 1.0f);
                            float outR = curR * (1.0f - t) + sampleR * t;
                            float outG = curG * (1.0f - t) + sampleG * t;
                            float outB = curB * (1.0f - t) + sampleB * t;

                            hLayer[idx] = (Half)outR;
                            hLayer[idx + 1] = (Half)outG;
                            hLayer[idx + 2] = (Half)outB;
                            hLayer[idx + 3] = (Half)curA;
                        }
                        else
                        {
                            float outA = Mathf.Clamp(dabAlpha + curA * (1.0f - dabAlpha), 0.0f, 1.0f);
                            float outR = (outA > 0.0001f) ? (sampleR * dabAlpha + curR * curA * (1.0f - dabAlpha)) / outA : sampleR;
                            float outG = (outA > 0.0001f) ? (sampleG * dabAlpha + curG * curA * (1.0f - dabAlpha)) / outA : sampleG;
                            float outB = (outA > 0.0001f) ? (sampleB * dabAlpha + curB * curA * (1.0f - dabAlpha)) / outA : sampleB;

                            hLayer[idx] = (Half)outR;
                            hLayer[idx + 1] = (Half)outG;
                            hLayer[idx + 2] = (Half)outB;
                            hLayer[idx + 3] = (Half)outA;
                        }
                    }
                }
            }

            layer.IsCpuSynced = true;
            return new Rect2I(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }

        public Rect2I PaintCloneStroke2D(
            Vector2 fromTargetPx,
            Vector2 toTargetPx,
            Vector2 fromSourcePx,
            Vector2 toSourcePx,
            byte[] sampleBuffer,
            float sizePx,
            float hardness,
            float flow,
            MagicWandTool wandTool = null,
            BrushShapeType shape = BrushShapeType.SoftCircle,
            Texture2D brushTex = null)
        {
            float dist = fromTargetPx.DistanceTo(toTargetPx);
            float step = MathF.Max(1.0f, sizePx * 0.20f);
            int steps = Math.Max(1, (int)MathF.Ceiling(dist / step));

            Rect2I totalRect = default;
            for (int i = 0; i <= steps; i++)
            {
                float t = (float)i / steps;
                Vector2 curTarget = fromTargetPx.Lerp(toTargetPx, t);
                Vector2 curSource = fromSourcePx.Lerp(toSourcePx, t);
                var dabRect = PaintCloneDab2D(curTarget, curSource, sampleBuffer, sizePx, hardness, flow, wandTool, shape, brushTex);
                if (dabRect.Size.X > 0 && dabRect.Size.Y > 0)
                {
                    totalRect = (totalRect.Size.X == 0) ? dabRect : totalRect.Merge(dabRect);
                }
            }
            return totalRect;
        }

        public void Finish2DStroke(Rect2I? strokeDirtyRect = null)
        {
            SetActiveContextHasPaintStrokes(true);
            if (!strokeDirtyRect.HasValue || strokeDirtyRect.Value.Size.X <= 0 || strokeDirtyRect.Value.Size.Y <= 0)
            {
                SyncActiveLayerGpuTexture();
                RecompositeGpuLayers();
            }

            if (_activeAtlasManager == null && _standaloneCompositeTexture != null)
            {
                UpdateStandaloneComposite(strokeDirtyRect);
            }

            if (!string.IsNullOrEmpty(_activeMaterialKey) && MeshHierarchy != null)
            {
                MeshHierarchy.MarkMaterialDirty(_activeMaterialKey, this);
            }
            else if (_targetMesh != null && MeshHierarchy != null)
            {
                MeshHierarchy.MarkSubmeshDirty(_targetMesh);
            }
        }

        public unsafe void CommitStrokeToActiveLayer(byte[] preStrokeData, byte[] postStrokeData, Color? strokeColor = null, bool isErase = false, MagicWandTool wandTool = null)
        {
            var layer = ActiveLayer;
            if (layer == null || postStrokeData == null || postStrokeData.Length == 0) return;

            int len = postStrokeData.Length;
            if (layer.GpuData == null || layer.GpuData.Length != len)
            {
                layer.GpuData = new byte[len];
            }

            int pixelCount = len / 8;
            int atlasWidth = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            if (_activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                int amSize = (int)_activeAtlasManager.Get("atlas_size");
                if (amSize > 0) atlasWidth = amSize;
            }

            int numRows = pixelCount / atlasWidth;
            int globalMinX = int.MaxValue, globalMaxX = -1, globalMinY = int.MaxValue, globalMaxY = -1;
            object boundsLock = new object();
            bool checkWand = wandTool != null && wandTool.HasActiveSelection;

            fixed (byte* pPre = preStrokeData, pPost = postStrokeData, pLayer = layer.GpuData)
            {
                ulong* uPre = (ulong*)pPre;
                ulong* uPost = (ulong*)pPost;
                Half* hPre = (Half*)pPre;
                Half* hPost = (Half*)pPost;
                Half* hLayer = (Half*)pLayer;

                float op = Mathf.Max(layer.Opacity, 0.001f);
                bool hasPre = preStrokeData != null && preStrokeData.Length == len;

                System.Threading.Tasks.Parallel.For(0, numRows, () => (MinX: int.MaxValue, MaxX: -1, MinY: int.MaxValue, MaxY: -1), (py, state, localBounds) =>
                {
                    int rowOffset = py * atlasWidth;
                    for (int px = 0; px < atlasWidth; px++)
                    {
                        int i = rowOffset + px;
                        if (hasPre && uPost[i] == uPre[i]) continue;
                        if (checkWand && wandTool.GetPixelMaskValue(px, py) < 0.5f) continue;

                        if (px < localBounds.MinX) localBounds.MinX = px;
                        if (px > localBounds.MaxX) localBounds.MaxX = px;
                        if (py < localBounds.MinY) localBounds.MinY = py;
                        if (py > localBounds.MaxY) localBounds.MaxY = py;

                        int hOffset = i * 4;
                        float actualA = (float)hPost[hOffset + 3];
                        float unscaledA = Mathf.Clamp(actualA / op, 0.0f, 1.0f);

                        if (isErase)
                        {
                            float curA = (float)hLayer[hOffset + 3];
                            float deltaErase = 0.0f;
                            if (hasPre)
                            {
                                float rawPreA = (float)hPre[hOffset + 3];
                                deltaErase = Mathf.Max(0.0f, rawPreA - actualA);
                            }
                            else
                            {
                                deltaErase = 1.0f - actualA;
                            }
                            float newLayerA = Mathf.Clamp(curA - deltaErase / op, 0.0f, 1.0f);
                            hLayer[hOffset + 3] = (Half)newLayerA;
                        }
                        else if (strokeColor.HasValue)
                        {
                            Color c = strokeColor.Value.SrgbToLinear();
                            float curA = (float)hLayer[hOffset + 3];
                            if (curA <= 0.001f)
                            {
                                hLayer[hOffset] = (Half)c.R;
                                hLayer[hOffset + 1] = (Half)c.G;
                                hLayer[hOffset + 2] = (Half)c.B;
                                hLayer[hOffset + 3] = (Half)unscaledA;
                            }
                            else
                            {
                                float outA = Mathf.Clamp(unscaledA + curA * (1.0f - unscaledA), 0.0f, 1.0f);
                                float curR = (float)hLayer[hOffset];
                                float curG = (float)hLayer[hOffset + 1];
                                float curB = (float)hLayer[hOffset + 2];
                                float outR = (outA > 0.0001f) ? (c.R * unscaledA + curR * curA * (1.0f - unscaledA)) / outA : c.R;
                                float outG = (outA > 0.0001f) ? (c.G * unscaledA + curG * curA * (1.0f - unscaledA)) / outA : c.G;
                                float outB = (outA > 0.0001f) ? (c.B * unscaledA + curB * curA * (1.0f - unscaledA)) / outA : c.B;
                                hLayer[hOffset] = (Half)outR;
                                hLayer[hOffset + 1] = (Half)outG;
                                hLayer[hOffset + 2] = (Half)outB;
                                hLayer[hOffset + 3] = (Half)outA;
                            }
                        }
                        else
                        {
                            hLayer[hOffset] = hPost[hOffset];
                            hLayer[hOffset + 1] = hPost[hOffset + 1];
                            hLayer[hOffset + 2] = hPost[hOffset + 2];
                            hLayer[hOffset + 3] = (Half)unscaledA;
                        }
                    }
                    return localBounds;
                },
                localBounds =>
                {
                    if (localBounds.MaxX >= 0)
                    {
                        lock (boundsLock)
                        {
                            if (localBounds.MinX < globalMinX) globalMinX = localBounds.MinX;
                            if (localBounds.MaxX > globalMaxX) globalMaxX = localBounds.MaxX;
                            if (localBounds.MinY < globalMinY) globalMinY = localBounds.MinY;
                            if (localBounds.MaxY > globalMaxY) globalMaxY = localBounds.MaxY;
                        }
                    }
                });
            }

            int minX = globalMinX, maxX = globalMaxX, minY = globalMinY, maxY = globalMaxY;

            if (maxX >= 0 && MeshHierarchy != null)
            {
                float normMinX = (float)minX / atlasWidth;
                float normMaxX = (float)maxX / atlasWidth;
                float normMinY = (float)minY / atlasWidth;
                float normMaxY = (float)maxY / atlasWidth;
                Rect2 strokeRect = new Rect2(normMinX, normMinY, Mathf.Max(normMaxX - normMinX, 0.001f), Mathf.Max(normMaxY - normMinY, 0.001f));

                foreach (var submesh in MeshHierarchy.Submeshes)
                {
                    if (submesh.Mesh != null && submesh.Mesh.MaterialOverlay is ShaderMaterial sm)
                    {
                        var posVar = sm.GetShaderParameter("position_in_atlas");
                        var sizeVar = sm.GetShaderParameter("size_in_atlas");
                        if (posVar.VariantType == Variant.Type.Vector2 && sizeVar.VariantType == Variant.Type.Vector2)
                        {
                            Vector2 pos = posVar.AsVector2();
                            Vector2 size = sizeVar.AsVector2();
                            Rect2 submeshRect = new Rect2(pos, size);
                            if (strokeRect.Intersects(submeshRect))
                            {
                                submesh.IsDirty = true;
                                submesh.IsSelected = true;
                            }
                        }
                    }
                }
            }

            if (_targetMesh != null && MeshHierarchy != null)
            {
                MeshHierarchy.MarkSubmeshDirty(_targetMesh);
            }
        }

        private byte[] _baseAtlasBuffer;

        public void InvalidateBaseAtlasBuffer()
        {
            _baseAtlasBuffer = null;
            _hasPopulatedBaseAtlasBuffer = false;
        }

        public void RebuildBaseAtlasBuffer(
            MaterialTextureChannel? channelOverride = null,
            MeshInstance3D meshOverride = null,
            int widthOverride = 0,
            int heightOverride = 0,
            bool updateActiveContextAndGpu = true)
        {
            // In the per-submesh atlas model the buffer only needs to represent the target submesh.
            var targetMesh = meshOverride ?? _targetMesh;
            if (updateActiveContextAndGpu && (_activeAtlasManager == null || !GodotObject.IsInstanceValid(_activeAtlasManager))) return;
            if (targetMesh == null || !GodotObject.IsInstanceValid(targetMesh)) return;

            MaterialTextureChannel resolvedChannel = channelOverride ?? ActiveTextureChannel;

            int atlasW = widthOverride;
            int atlasH = heightOverride;
            if ((atlasW <= 0 || atlasH <= 0) && _activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
            {
                atlasW = (int)_activeAtlasManager.Get("atlas_width");
                atlasH = (int)_activeAtlasManager.Get("atlas_height");
            }
            if (atlasW <= 0 || atlasH <= 0)
            {
                atlasW = CanvasSize.X > 0 ? CanvasSize.X : 2048;
                atlasH = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            }
            int bufferLen = atlasW * atlasH * 8;

            // Never clobber an already-populated edited/restored Base Texture (e.g. from .dpp restore or user
            // Base Texture painting/import) when UI docks/tabs call RebuildBaseAtlasBuffer() on open!
            if (updateActiveContextAndGpu &&
                resolvedChannel == MaterialTextureChannel.Color &&
                (HasBaseTextureEdits || HasBaseAlphaEdits) &&
                _hasPopulatedBaseAtlasBuffer &&
                _baseAtlasBuffer != null &&
                _baseAtlasBuffer.Length == bufferLen)
            {
                var rdKeep = RenderingServer.GetRenderingDevice();
                if (rdKeep != null && _activeAtlasManager != null && GodotObject.IsInstanceValid(_activeAtlasManager))
                {
                    var baseRidVal = _activeAtlasManager.Get("base_texture_rid");
                    if (baseRidVal.VariantType == Variant.Type.Rid && baseRidVal.AsRid().IsValid && rdKeep.TextureIsValid(baseRidVal.AsRid()))
                    {
                        rdKeep.TextureUpdate(baseRidVal.AsRid(), 0, _baseAtlasBuffer);
                    }
                }
                return;
            }

            if (_baseAtlasBuffer == null || _baseAtlasBuffer.Length != bufferLen)
            {
                _baseAtlasBuffer = new byte[bufferLen];
            }

            // Fill with opaque white as the default background
            unsafe
            {
                fixed (byte* pBase = _baseAtlasBuffer)
                {
                    Half* hBase = (Half*)pBase;
                    Half one = (Half)1.0f;
                    int halfCount = bufferLen / 2;
                    for (int i = 0; i < halfCount; i++)
                    {
                        hBase[i] = one;
                    }
                }
            }

            // Resolve native texture for the target submesh & texture channel
            Texture2D baseTex = null;
            if (updateActiveContextAndGpu &&
                resolvedChannel == MaterialTextureChannel.Color &&
                (HasBaseTextureEdits || HasBaseAlphaEdits) &&
                _currentContext?.BakedEditedBaseTexture != null &&
                GodotObject.IsInstanceValid(_currentContext.BakedEditedBaseTexture))
            {
                baseTex = _currentContext.BakedEditedBaseTexture;
            }
            var chSet = GetChannelSetForMesh(targetMesh, StripChannelSuffix(_activeMaterialKey));
            var activeChEntry = chSet?.GetChannel(resolvedChannel);
            if (baseTex == null && activeChEntry != null)
            {
                activeChEntry.EnsureMaterialized();
                if (activeChEntry.OriginalTexture != null && GodotObject.IsInstanceValid(activeChEntry.OriginalTexture))
                {
                    baseTex = activeChEntry.OriginalTexture;
                }
                else if (activeChEntry.HasValidTexture)
                {
                    baseTex = activeChEntry.Texture;
                }
            }
            if (baseTex == null && resolvedChannel == MaterialTextureChannel.Color)
            {
                var smMat = targetMesh.MaterialOverlay as ShaderMaterial;
                if (smMat != null)
                {
                    var gColor = smMat.GetShaderParameter("g_tColor");
                    if (gColor.VariantType == Variant.Type.Object && gColor.AsGodotObject() is Texture2D gt)
                        baseTex = gt;
                }
            }
            Material fallbackColorMat = null;
            if (baseTex == null && resolvedChannel == MaterialTextureChannel.Color)
            {
                int sCount = targetMesh.Mesh != null ? targetMesh.Mesh.GetSurfaceCount() : 1;
                for (int s = 0; s < sCount; s++)
                {
                    var origMat = HeroMeshHierarchy.GetAuthenticMaterial(targetMesh, s)
                               ?? targetMesh.GetSurfaceOverrideMaterial(s)
                               ?? (targetMesh.Mesh != null ? targetMesh.Mesh.SurfaceGetMaterial(s) : null)
                               ?? targetMesh.MaterialOverride;
                    if (origMat != null)
                    {
                        fallbackColorMat ??= origMat;
                        baseTex = ExtractBaseTexture(origMat);
                        if (baseTex != null) break;
                    }
                }
            }

            if (baseTex == null)
            {
                // Solid-color textureless StandardMaterial3D (e.g. custom GLB parts with AlbedoTexture == null
                // like Railgun Scope): populate _baseAtlasBuffer and GPU base_texture_rid with its authentic
                // AlbedoColor instead of aborting and leaving base_texture_rid solid white!
                if (resolvedChannel == MaterialTextureChannel.Color && fallbackColorMat is BaseMaterial3D solidBaseMat)
                {
                    Color sc = solidBaseMat.AlbedoColor;
                    float origAlpha = solidBaseMat.HasMeta("OrigAlbedoAlpha")
                        ? solidBaseMat.GetMeta("OrigAlbedoAlpha").AsSingle()
                        : (sc.A <= 0.002f && solidBaseMat.AlphaScissorThreshold >= 0.999f ? 1.0f : sc.A);
                    Color lin = new Color(sc.R, sc.G, sc.B, 1.0f).SrgbToLinear();
                    Half hR = (Half)lin.R;
                    Half hG = (Half)lin.G;
                    Half hB = (Half)lin.B;
                    Half hA = (Half)Mathf.Clamp(origAlpha, 0f, 1f);
                    int solidPixelCount = atlasW * atlasH;
                    unsafe
                    {
                        fixed (byte* pBase = _baseAtlasBuffer)
                        {
                            Half* hBase = (Half*)pBase;
                            for (int i = 0; i < solidPixelCount; i++)
                            {
                                int dst = i * 4;
                                hBase[dst]     = hR;
                                hBase[dst + 1] = hG;
                                hBase[dst + 2] = hB;
                                hBase[dst + 3] = hA;
                            }
                        }
                    }

                    _hasPopulatedBaseAtlasBuffer = true;
                    if (!updateActiveContextAndGpu) return;
                    if (_pristineBaseAtlasBuffer == null || _pristineBaseAtlasBuffer.Length != bufferLen)
                    {
                        _pristineBaseAtlasBuffer = (byte[])_baseAtlasBuffer.Clone();
                    }
                    if (_currentContext != null)
                    {
                        _currentContext.BaseAtlasBuffer = _baseAtlasBuffer;
                        _currentContext.PristineBaseAtlasBuffer ??= _pristineBaseAtlasBuffer;
                    }
                    EnsureBaseLayer();
                    var solidRd = RenderingServer.GetRenderingDevice();
                    if (solidRd != null)
                    {
                        var baseRidVal = _activeAtlasManager.Get("base_texture_rid");
                        if (baseRidVal.VariantType == Variant.Type.Rid)
                        {
                            Rid baseRid = baseRidVal.AsRid();
                            if (baseRid.IsValid && solidRd.TextureIsValid(baseRid))
                            {
                                solidRd.TextureUpdate(baseRid, 0, _baseAtlasBuffer);
                            }
                        }
                    }
                    return;
                }

                _hasPopulatedBaseAtlasBuffer = false;
                _baseAtlasBuffer = null;
                return;
            }

            Image img = baseTex.GetImage();
            if (img == null) { _hasPopulatedBaseAtlasBuffer = false; _baseAtlasBuffer = null; return; }
            if (img.IsCompressed())
            {
                var err = img.Decompress();
                if (err != Error.Ok) { _hasPopulatedBaseAtlasBuffer = false; _baseAtlasBuffer = null; return; }
            }

            // Resize only if needed (should be 1:1 when atlas matches native size)
            if (img.GetWidth() != atlasW || img.GetHeight() != atlasH)
            {
                img.Resize(atlasW, atlasH, Image.Interpolation.Nearest);
            }

            if (img.GetFormat() != Image.Format.Rgba8)
            {
                img.Convert(Image.Format.Rgba8);
            }

            byte[] srcBytes = img.GetData();
            int pixelCount = atlasW * atlasH;

            unsafe
            {
                fixed (byte* pSrc = srcBytes)
                fixed (byte* pBase = _baseAtlasBuffer)
                {
                    Half* hBase = (Half*)pBase;

                    for (int i = 0; i < pixelCount; i++)
                    {
                        int srcIdx = i * 4;
                        byte bR = pSrc[srcIdx];
                        byte bG = pSrc[srcIdx + 1];
                        byte bB = pSrc[srcIdx + 2];
                        byte bA = pSrc[srcIdx + 3];

                        float a = bA / 255.0f;
                        float linR = s_srgb8ToLinear[bR];
                        float linG = s_srgb8ToLinear[bG];
                        float linB = s_srgb8ToLinear[bB];

                        hBase[srcIdx]     = (Half)linR;
                        hBase[srcIdx + 1] = (Half)linG;
                        hBase[srcIdx + 2] = (Half)linB;
                        hBase[srcIdx + 3] = (Half)a;
                    }
                }
            }

            _hasPopulatedBaseAtlasBuffer = true;
            if (!updateActiveContextAndGpu)
            {
                // Rebuilding an inactive material's CPU base buffer for workspace flush / VPK export:
                // never overwrite the currently active material's _currentContext or GPU base_texture_rid!
                return;
            }
            if (_pristineBaseAtlasBuffer == null || _pristineBaseAtlasBuffer.Length != bufferLen)
            {
                _pristineBaseAtlasBuffer = (byte[])_baseAtlasBuffer.Clone();
            }
            if (_currentContext != null)
            {
                _currentContext.BaseAtlasBuffer = _baseAtlasBuffer;
                _currentContext.PristineBaseAtlasBuffer ??= _pristineBaseAtlasBuffer;
            }
            EnsureBaseLayer();

            var rd = RenderingServer.GetRenderingDevice();
            if (rd != null)
            {
                var baseRidVal = _activeAtlasManager.Get("base_texture_rid");
                if (baseRidVal.VariantType == Variant.Type.Rid)
                {
                    Rid baseRid = baseRidVal.AsRid();
                    if (baseRid.IsValid && rd.TextureIsValid(baseRid))
                    {
                        rd.TextureUpdate(baseRid, 0, _baseAtlasBuffer);
                    }
                }
            }
        }

        public void RecompositeGpuLayers(Rect2I? dirtyRect = null)
        {
            if (_activeAtlasManager == null || !GodotObject.IsInstanceValid(_activeAtlasManager)) return;

            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null) return;

            int atlasW = (int)_activeAtlasManager.Get("atlas_width");
            int atlasH = (int)_activeAtlasManager.Get("atlas_height");
            if (atlasW <= 0 || atlasH <= 0)
            {
                atlasW = CanvasSize.X > 0 ? CanvasSize.X : 2048;
                atlasH = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            }

            var active = ActiveLayer;
            var compRidVal = _activeAtlasManager.Get("composite_texture_rid");
            var aboveRidVal = _activeAtlasManager.Get("composite_above_rid");
            var fullRidVal = _activeAtlasManager.Get("full_composite_rid");

            // FAST PATH: Single Normal layer at 100% opacity -> Pure GPU-to-GPU copy (0.01ms, ZERO CPU loops!)
            if (_activeLayerIndex != BaseTextureLayerIndex && _layers.Count == 1 && !PreserveBaseAlpha && !HasBaseTextureEdits && !HasBaseAlphaEdits && active != null && !active.ClipToBaseAlpha && active.BlendMode == LayerBlendMode.Normal && active.Opacity >= 0.999f && active.LayerRid.IsValid && rd.TextureIsValid(active.LayerRid))
            {
                if (_otherLayersDirty)
                {
                    if (compRidVal.VariantType == Variant.Type.Rid && compRidVal.AsRid().IsValid && rd.TextureIsValid(compRidVal.AsRid()))
                        rd.TextureClear(compRidVal.AsRid(), new Color(0, 0, 0, 0), 0, 1, 0, 1);
                    if (aboveRidVal.VariantType == Variant.Type.Rid && aboveRidVal.AsRid().IsValid && rd.TextureIsValid(aboveRidVal.AsRid()))
                        rd.TextureClear(aboveRidVal.AsRid(), new Color(0, 0, 0, 0), 0, 1, 0, 1);
                    _otherLayersDirty = false;
                }

                if (fullRidVal.VariantType == Variant.Type.Rid && fullRidVal.AsRid().IsValid && rd.TextureIsValid(fullRidVal.AsRid()))
                {
                    if (active.IsVisible)
                    {
                        rd.TextureCopy(active.LayerRid, fullRidVal.AsRid(), Vector3.Zero, Vector3.Zero, new Vector3(atlasW, atlasH, 1), 0, 0, 0, 0);
                    }
                    else
                    {
                        rd.TextureClear(fullRidVal.AsRid(), new Color(0, 0, 0, 0), 0, 1, 0, 1);
                    }
                }
                return;
            }

            int bufferLen = atlasW * atlasH * 8;

            if (_compositeBuffer == null || _compositeBuffer.Length != bufferLen)
            {
                _compositeBuffer = new byte[bufferLen];
                dirtyRect = null;
            }

            if (_otherLayersBuffer == null || _otherLayersBuffer.Length != bufferLen)
            {
                _otherLayersBuffer = new byte[bufferLen];
            }

            if (_aboveLayersBuffer == null || _aboveLayersBuffer.Length != bufferLen)
            {
                _aboveLayersBuffer = new byte[bufferLen];
            }

            if (_baseAtlasBuffer == null || _baseAtlasBuffer.Length != bufferLen)
            {
                RebuildBaseAtlasBuffer();
                dirtyRect = null;
            }

            // If we have a valid dirtyRect and other layers didn't change, only blend the dirtyRect!
            if (dirtyRect.HasValue && dirtyRect.Value.Size.X > 0 && dirtyRect.Value.Size.Y > 0 && !_otherLayersDirty)
            {
                var r = dirtyRect.Value.Intersection(new Rect2I(0, 0, atlasW, atlasH));
                if (r.Size.X > 0 && r.Size.Y > 0)
                {
                    int rowBytes = r.Size.X * 8;
                    for (int y = r.Position.Y; y < r.End.Y; y++)
                    {
                        Array.Clear(_compositeBuffer, (y * atlasW + r.Position.X) * 8, rowBytes);
                    }
                    for (int i = 0; i < _layers.Count; i++)
                    {
                        var layer = _layers[i];
                        if (!layer.IsVisible || layer.GpuData == null || layer.GpuData.Length != bufferLen) continue;
                        BlendLayerBufferRect(_compositeBuffer, layer.GpuData, layer.Opacity, layer.BlendMode, _baseAtlasBuffer, atlasW, atlasH, r, PreserveBaseAlpha || layer.ClipToBaseAlpha);
                    }
                    if (fullRidVal.VariantType == Variant.Type.Rid && fullRidVal.AsRid().IsValid)
                    {
                        UploadBufferRectChunked(rd, fullRidVal.AsRid(), _compositeBuffer, atlasW, atlasH, r);
                    }
                    return;
                }
            }

            Array.Clear(_compositeBuffer, 0, _compositeBuffer.Length);
            if (_otherLayersDirty)
            {
                Array.Clear(_otherLayersBuffer, 0, _otherLayersBuffer.Length);
                Array.Clear(_aboveLayersBuffer, 0, _aboveLayersBuffer.Length);
            }

            for (int i = 0; i < _layers.Count; i++)
            {
                var layer = _layers[i];
                if (!layer.IsVisible || layer.GpuData == null || layer.GpuData.Length != bufferLen)
                {
                    continue;
                }

                bool clipLayer = PreserveBaseAlpha || layer.ClipToBaseAlpha;
                BlendLayerBuffer(_compositeBuffer, layer.GpuData, layer.Opacity, layer.BlendMode, _baseAtlasBuffer, clipLayer);

                if (_otherLayersDirty)
                {
                    if (i < _activeLayerIndex)
                    {
                        BlendLayerBuffer(_otherLayersBuffer, layer.GpuData, layer.Opacity, layer.BlendMode, _baseAtlasBuffer, clipLayer);
                    }
                    else if (i > _activeLayerIndex)
                    {
                        BlendLayerBuffer(_aboveLayersBuffer, layer.GpuData, layer.Opacity, layer.BlendMode, _baseAtlasBuffer, clipLayer);
                    }
                }
            }

            if (_otherLayersDirty && compRidVal.VariantType == Variant.Type.Rid && compRidVal.AsRid().IsValid)
            {
                rd.TextureUpdate(compRidVal.AsRid(), 0, _otherLayersBuffer);
            }

            if (_otherLayersDirty && aboveRidVal.VariantType == Variant.Type.Rid && aboveRidVal.AsRid().IsValid)
            {
                rd.TextureUpdate(aboveRidVal.AsRid(), 0, _aboveLayersBuffer);
                _otherLayersDirty = false;
            }

            if (fullRidVal.VariantType == Variant.Type.Rid && fullRidVal.AsRid().IsValid)
            {
                rd.TextureUpdate(fullRidVal.AsRid(), 0, _compositeBuffer);
            }
            else
            {
                var atlasRidVal = _activeAtlasManager.Get("atlas_texture_rid");
                if (atlasRidVal.VariantType == Variant.Type.Rid && atlasRidVal.AsRid().IsValid && compRidVal.VariantType != Variant.Type.Rid)
                {
                    rd.TextureUpdate(atlasRidVal.AsRid(), 0, _compositeBuffer);
                }
            }
        }

        private byte[] _shapePreviewBuffer;
        private byte[] _fullShapePreviewBuffer;

        public void CancelShapePreview()
        {
                if (_shapePreviewBuffer != null)
                {
                    _shapePreviewBuffer = null;
                }
                if (_fullShapePreviewBuffer != null)
                {
                    _fullShapePreviewBuffer = null;
                }
        }

        public void UpdateShapePreview(ShapeTool shapeTool, Color color, bool forceImmediate = false)
        {
          // Zero-Cost: No rasterizamos en CPU ni saturamos PCIe durante el arrastre interactivo.
          // La previsualización 2D se gestiona vectorialmente en UVCanvas2DUI y la 3D mediante Decal en MeshPainter3D.
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static float GetLuminance(float r, float g, float b)
        {
            return 0.299f * r + 0.587f * g + 0.114f * b;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static void SetLuminance(float r, float g, float b, float l, out float resR, out float resG, out float resB)
        {
            float d = l - GetLuminance(r, g, b);
            float cr = r + d;
            float cg = g + d;
            float cb = b + d;
            float lum = GetLuminance(cr, cg, cb);
            float minC = MathF.Min(cr, MathF.Min(cg, cb));
            float maxC = MathF.Max(cr, MathF.Max(cg, cb));
            if (minC < 0.0f)
            {
                float denom = MathF.Max(lum - minC, 0.0001f);
                cr = lum + ((cr - lum) * lum) / denom;
                cg = lum + ((cg - lum) * lum) / denom;
                cb = lum + ((cb - lum) * lum) / denom;
            }
            if (maxC > 1.0f)
            {
                float denom = MathF.Max(maxC - lum, 0.0001f);
                cr = lum + ((cr - lum) * (1.0f - lum)) / denom;
                cg = lum + ((cg - lum) * (1.0f - lum)) / denom;
                cb = lum + ((cb - lum) * (1.0f - lum)) / denom;
            }
            resR = Math.Clamp(cr, 0.0f, 1.0f);
            resG = Math.Clamp(cg, 0.0f, 1.0f);
            resB = Math.Clamp(cb, 0.0f, 1.0f);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static void BlendRgb(float bR, float bG, float bB, float srcR, float srcG, float srcB, LayerBlendMode mode, out float outR, out float outG, out float outB)
        {
            if (mode == LayerBlendMode.Multiply)
            {
                outR = bR * srcR;
                outG = bG * srcG;
                outB = bB * srcB;
            }
            else if (mode == LayerBlendMode.Screen)
            {
                outR = 1.0f - (1.0f - bR) * (1.0f - srcR);
                outG = 1.0f - (1.0f - bG) * (1.0f - srcG);
                outB = 1.0f - (1.0f - bB) * (1.0f - srcB);
            }
            else if (mode == LayerBlendMode.Overlay)
            {
                outR = bR < 0.5f ? (2.0f * bR * srcR) : (1.0f - 2.0f * (1.0f - bR) * (1.0f - srcR));
                outG = bG < 0.5f ? (2.0f * bG * srcG) : (1.0f - 2.0f * (1.0f - bG) * (1.0f - srcG));
                outB = bB < 0.5f ? (2.0f * bB * srcB) : (1.0f - 2.0f * (1.0f - bB) * (1.0f - srcB));
            }
            else if (mode == LayerBlendMode.Darken)
            {
                outR = Mathf.Min(bR, srcR);
                outG = Mathf.Min(bG, srcG);
                outB = Mathf.Min(bB, srcB);
            }
            else if (mode == LayerBlendMode.Lighten)
            {
                outR = Mathf.Max(bR, srcR);
                outG = Mathf.Max(bG, srcG);
                outB = Mathf.Max(bB, srcB);
            }
            else if (mode == LayerBlendMode.ColorDodge)
            {
                outR = bR / Mathf.Max(1.0f - srcR, 0.001f);
                outG = bG / Mathf.Max(1.0f - srcG, 0.001f);
                outB = bB / Mathf.Max(1.0f - srcB, 0.001f);
            }
            else if (mode == LayerBlendMode.Color)
            {
                float baseLum = GetLuminance(bR, bG, bB);
                SetLuminance(srcR, srcG, srcB, baseLum, out outR, out outG, out outB);
            }
            else
            {
                outR = srcR;
                outG = srcG;
                outB = srcB;
            }
        }

        private static unsafe void BlendLayerBuffer(byte[] dst, byte[] src, float opacity, LayerBlendMode mode, byte[] baseBuffer, bool clipToBaseAlpha = false)
        {
            int pixelCount = dst.Length / 8;
            fixed (byte* pDst = dst, pSrc = src, pBase = baseBuffer)
            {
                ulong* uSrc = (ulong*)pSrc;
                ulong* uDst = (ulong*)pDst;
                Half* hSrc = (Half*)pSrc;
                Half* hDst = (Half*)pDst;
                Half* hBase = pBase != null ? (Half*)pBase : null;

                int chunkSize = 32768;
                int numChunks = (pixelCount + chunkSize - 1) / chunkSize;

                System.Threading.Tasks.Parallel.For(0, numChunks, chunkIdx =>
                {
                    int start = chunkIdx * chunkSize;
                    int end = Math.Min(start + chunkSize, pixelCount);

                    for (int i = start; i < end; i++)
                    {
                        if (uSrc[i] == 0) continue;

                        int hOffset = i * 4;
                        float srcA = (float)hSrc[hOffset + 3] * opacity;
                        if (srcA <= 0.0001f) continue;

                        float bA = hBase != null ? Mathf.Clamp((float)hBase[hOffset + 3], 0.0f, 1.0f) : 1.0f;
                        if (clipToBaseAlpha && hBase != null)
                        {
                            srcA *= bA;
                            if (srcA <= 0.0001f) continue;
                        }

                        float srcR = (float)hSrc[hOffset];
                        float srcG = (float)hSrc[hOffset + 1];
                        float srcB = (float)hSrc[hOffset + 2];

                        if (uDst[i] == 0)
                        {
                            if (bA <= 0.001f || hBase == null)
                            {
                                // Transparent base (e.g. Particle Layer 0): do not blend against black (0,0,0)
                                hDst[hOffset] = (Half)srcR;
                                hDst[hOffset + 1] = (Half)srcG;
                                hDst[hOffset + 2] = (Half)srcB;
                                hDst[hOffset + 3] = (Half)Mathf.Clamp(srcA, 0.0f, 1.0f);
                                continue;
                            }

                            float bR = (float)hBase[hOffset];
                            float bG = (float)hBase[hOffset + 1];
                            float bB = (float)hBase[hOffset + 2];

                            float outR, outG, outB;

                            if (mode == LayerBlendMode.Multiply)
                            {
                                outR = bR * srcR;
                                outG = bG * srcG;
                                outB = bB * srcB;
                            }
                            else if (mode == LayerBlendMode.Screen)
                            {
                                outR = 1.0f - (1.0f - bR) * (1.0f - srcR);
                                outG = 1.0f - (1.0f - bG) * (1.0f - srcG);
                                outB = 1.0f - (1.0f - bB) * (1.0f - srcB);
                            }
                            else if (mode == LayerBlendMode.Overlay)
                            {
                                outR = bR < 0.5f ? (2.0f * bR * srcR) : (1.0f - 2.0f * (1.0f - bR) * (1.0f - srcR));
                                outG = bG < 0.5f ? (2.0f * bG * srcG) : (1.0f - 2.0f * (1.0f - bG) * (1.0f - srcG));
                                outB = bB < 0.5f ? (2.0f * bB * srcB) : (1.0f - 2.0f * (1.0f - bB) * (1.0f - srcB));
                            }
                            else if (mode == LayerBlendMode.Darken)
                            {
                                outR = Mathf.Min(bR, srcR);
                                outG = Mathf.Min(bG, srcG);
                                outB = Mathf.Min(bB, srcB);
                            }
                            else if (mode == LayerBlendMode.Lighten)
                            {
                                outR = Mathf.Max(bR, srcR);
                                outG = Mathf.Max(bG, srcG);
                                outB = Mathf.Max(bB, srcB);
                            }
                            else if (mode == LayerBlendMode.ColorDodge)
                            {
                                outR = bR / Mathf.Max(1.0f - srcR, 0.001f);
                                outG = bG / Mathf.Max(1.0f - srcG, 0.001f);
                                outB = bB / Mathf.Max(1.0f - srcB, 0.001f);
                            }
                            else if (mode == LayerBlendMode.Color)
                            {
                                float baseLum = GetLuminance(bR, bG, bB);
                                SetLuminance(srcR, srcG, srcB, baseLum, out outR, out outG, out outB);
                            }
                            else
                            {
                                outR = srcR;
                                outG = srcG;
                                outB = srcB;
                            }

                            hDst[hOffset] = (Half)outR;
                            hDst[hOffset + 1] = (Half)outG;
                            hDst[hOffset + 2] = (Half)outB;
                            hDst[hOffset + 3] = (Half)Mathf.Clamp(srcA, 0.0f, 1.0f);
                        }
                        else
                        {
                            float dstR = (float)hDst[hOffset];
                            float dstG = (float)hDst[hOffset + 1];
                            float dstB = (float)hDst[hOffset + 2];
                            float dstA = (float)hDst[hOffset + 3];

                            float rawOutA = Mathf.Clamp(srcA + dstA * (1.0f - srcA), 0.0f, 1.0f);
                            float outA = (clipToBaseAlpha && hBase != null) ? Mathf.Min(rawOutA, bA) : rawOutA;
                            float outR, outG, outB;

                            if (mode == LayerBlendMode.Multiply)
                            {
                                float blendR = dstR * srcR;
                                float blendG = dstG * srcG;
                                float blendB = dstB * srcB;
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.Screen)
                            {
                                float blendR = 1.0f - (1.0f - dstR) * (1.0f - srcR);
                                float blendG = 1.0f - (1.0f - dstG) * (1.0f - srcG);
                                float blendB = 1.0f - (1.0f - dstB) * (1.0f - srcB);
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.Overlay)
                            {
                                float blendR = dstR < 0.5f ? (2.0f * dstR * srcR) : (1.0f - 2.0f * (1.0f - dstR) * (1.0f - srcR));
                                float blendG = dstG < 0.5f ? (2.0f * dstG * srcG) : (1.0f - 2.0f * (1.0f - dstG) * (1.0f - srcG));
                                float blendB = dstB < 0.5f ? (2.0f * dstB * srcB) : (1.0f - 2.0f * (1.0f - dstB) * (1.0f - srcB));
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.Darken)
                            {
                                float blendR = Mathf.Min(dstR, srcR);
                                float blendG = Mathf.Min(dstG, srcG);
                                float blendB = Mathf.Min(dstB, srcB);
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.Lighten)
                            {
                                float blendR = Mathf.Max(dstR, srcR);
                                float blendG = Mathf.Max(dstG, srcG);
                                float blendB = Mathf.Max(dstB, srcB);
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.ColorDodge)
                            {
                                float blendR = dstR / Mathf.Max(1.0f - srcR, 0.001f);
                                float blendG = dstG / Mathf.Max(1.0f - srcG, 0.001f);
                                float blendB = dstB / Mathf.Max(1.0f - srcB, 0.001f);
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.Color)
                            {
                                float underLum = GetLuminance(dstR, dstG, dstB);
                                SetLuminance(srcR, srcG, srcB, underLum, out float blendR, out float blendG, out float blendB);
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else
                            {
                                outR = (srcR * srcA + dstR * dstA * (1.0f - srcA)) / Mathf.Max(rawOutA, 0.0001f);
                                outG = (srcG * srcA + dstG * dstA * (1.0f - srcA)) / Mathf.Max(rawOutA, 0.0001f);
                                outB = (srcB * srcA + dstB * dstA * (1.0f - srcA)) / Mathf.Max(rawOutA, 0.0001f);
                            }

                            hDst[hOffset] = (Half)outR;
                            hDst[hOffset + 1] = (Half)outG;
                            hDst[hOffset + 2] = (Half)outB;
                            hDst[hOffset + 3] = (Half)outA;
                        }
                    }
                });
            }
        }

        private static unsafe void BlendLayerBufferRect(byte[] dst, byte[] src, float opacity, LayerBlendMode mode, byte[] baseBuffer, int atlasW, int atlasH, Rect2I rect, bool clipToBaseAlpha = false)
        {
            int minX = Math.Clamp(rect.Position.X, 0, atlasW - 1);
            int minY = Math.Clamp(rect.Position.Y, 0, atlasH - 1);
            int maxX = Math.Clamp(rect.End.X, 0, atlasW);
            int maxY = Math.Clamp(rect.End.Y, 0, atlasH);
            if (minX >= maxX || minY >= maxY) return;

            fixed (byte* pDst = dst, pSrc = src, pBase = baseBuffer)
            {
                ulong* uSrc = (ulong*)pSrc;
                ulong* uDst = (ulong*)pDst;
                Half* hSrc = (Half*)pSrc;
                Half* hDst = (Half*)pDst;
                Half* hBase = pBase != null ? (Half*)pBase : null;

                for (int y = minY; y < maxY; y++)
                {
                    int rowBase = y * atlasW;
                    for (int x = minX; x < maxX; x++)
                    {
                        int i = rowBase + x;
                        if (uSrc[i] == 0) continue;

                        int hOffset = i * 4;
                        float srcA = (float)hSrc[hOffset + 3] * opacity;
                        if (srcA <= 0.0001f) continue;

                        float bA = hBase != null ? Mathf.Clamp((float)hBase[hOffset + 3], 0.0f, 1.0f) : 1.0f;
                        if (clipToBaseAlpha && hBase != null)
                        {
                            srcA *= bA;
                            if (srcA <= 0.0001f) continue;
                        }

                        float srcR = (float)hSrc[hOffset];
                        float srcG = (float)hSrc[hOffset + 1];
                        float srcB = (float)hSrc[hOffset + 2];

                        if (uDst[i] == 0)
                        {
                            if (bA <= 0.001f || hBase == null)
                            {
                                // Transparent base (e.g. Particle Layer 0): do not blend against black (0,0,0)
                                hDst[hOffset] = (Half)srcR;
                                hDst[hOffset + 1] = (Half)srcG;
                                hDst[hOffset + 2] = (Half)srcB;
                                hDst[hOffset + 3] = (Half)Mathf.Clamp(srcA, 0.0f, 1.0f);
                                continue;
                            }

                            float bR = (float)hBase[hOffset];
                            float bG = (float)hBase[hOffset + 1];
                            float bB = (float)hBase[hOffset + 2];

                            float outR, outG, outB;

                            if (mode == LayerBlendMode.Multiply)
                            {
                                outR = bR * srcR;
                                outG = bG * srcG;
                                outB = bB * srcB;
                            }
                            else if (mode == LayerBlendMode.Screen)
                            {
                                outR = 1.0f - (1.0f - bR) * (1.0f - srcR);
                                outG = 1.0f - (1.0f - bG) * (1.0f - srcG);
                                outB = 1.0f - (1.0f - bB) * (1.0f - srcB);
                            }
                            else if (mode == LayerBlendMode.Overlay)
                            {
                                outR = bR < 0.5f ? (2.0f * bR * srcR) : (1.0f - 2.0f * (1.0f - bR) * (1.0f - srcR));
                                outG = bG < 0.5f ? (2.0f * bG * srcG) : (1.0f - 2.0f * (1.0f - bG) * (1.0f - srcG));
                                outB = bB < 0.5f ? (2.0f * bB * srcB) : (1.0f - 2.0f * (1.0f - bB) * (1.0f - srcB));
                            }
                            else if (mode == LayerBlendMode.Darken)
                            {
                                outR = Mathf.Min(bR, srcR);
                                outG = Mathf.Min(bG, srcG);
                                outB = Mathf.Min(bB, srcB);
                            }
                            else if (mode == LayerBlendMode.Lighten)
                            {
                                outR = Mathf.Max(bR, srcR);
                                outG = Mathf.Max(bG, srcG);
                                outB = Mathf.Max(bB, srcB);
                            }
                            else if (mode == LayerBlendMode.ColorDodge)
                            {
                                outR = bR / Mathf.Max(1.0f - srcR, 0.001f);
                                outG = bG / Mathf.Max(1.0f - srcG, 0.001f);
                                outB = bB / Mathf.Max(1.0f - srcB, 0.001f);
                            }
                            else if (mode == LayerBlendMode.Color)
                            {
                                float baseLum = GetLuminance(bR, bG, bB);
                                SetLuminance(srcR, srcG, srcB, baseLum, out outR, out outG, out outB);
                            }
                            else
                            {
                                outR = srcR;
                                outG = srcG;
                                outB = srcB;
                            }

                            hDst[hOffset] = (Half)outR;
                            hDst[hOffset + 1] = (Half)outG;
                            hDst[hOffset + 2] = (Half)outB;
                            hDst[hOffset + 3] = (Half)srcA;
                        }
                        else
                        {
                            float dstR = (float)hDst[hOffset];
                            float dstG = (float)hDst[hOffset + 1];
                            float dstB = (float)hDst[hOffset + 2];
                            float dstA = (float)hDst[hOffset + 3];

                            float rawOutA = Mathf.Clamp(srcA + dstA * (1.0f - srcA), 0.0f, 1.0f);
                            float outA = (clipToBaseAlpha && hBase != null) ? Mathf.Min(rawOutA, bA) : rawOutA;
                            float outR, outG, outB;

                            if (mode == LayerBlendMode.Multiply)
                            {
                                float blendR = dstR * srcR;
                                float blendG = dstG * srcG;
                                float blendB = dstB * srcB;
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.Screen)
                            {
                                float blendR = 1.0f - (1.0f - dstR) * (1.0f - srcR);
                                float blendG = 1.0f - (1.0f - dstG) * (1.0f - srcR);
                                float blendB = 1.0f - (1.0f - dstB) * (1.0f - srcB);
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.Overlay)
                            {
                                float blendR = dstR < 0.5f ? (2.0f * dstR * srcR) : (1.0f - 2.0f * (1.0f - dstR) * (1.0f - srcR));
                                float blendG = dstG < 0.5f ? (2.0f * dstG * srcG) : (1.0f - 2.0f * (1.0f - dstG) * (1.0f - srcG));
                                float blendB = dstB < 0.5f ? (2.0f * dstB * srcB) : (1.0f - 2.0f * (1.0f - dstB) * (1.0f - srcB));
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.Darken)
                            {
                                float blendR = Mathf.Min(dstR, srcR);
                                float blendG = Mathf.Min(dstG, srcG);
                                float blendB = Mathf.Min(dstB, srcB);
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.Lighten)
                            {
                                float blendR = Mathf.Max(dstR, srcR);
                                float blendG = Mathf.Max(dstG, srcG);
                                float blendB = Mathf.Max(dstB, srcB);
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.ColorDodge)
                            {
                                float blendR = dstR / Mathf.Max(1.0f - srcR, 0.001f);
                                float blendG = dstG / Mathf.Max(1.0f - srcG, 0.001f);
                                float blendB = dstB / Mathf.Max(1.0f - srcB, 0.001f);
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else if (mode == LayerBlendMode.Color)
                            {
                                float underLum = GetLuminance(dstR, dstG, dstB);
                                SetLuminance(srcR, srcG, srcB, underLum, out float blendR, out float blendG, out float blendB);
                                outR = Mathf.Lerp(dstR, blendR, srcA);
                                outG = Mathf.Lerp(dstG, blendG, srcA);
                                outB = Mathf.Lerp(dstB, blendB, srcA);
                            }
                            else
                            {
                                outR = (srcR * srcA + dstR * dstA * (1.0f - srcA)) / Mathf.Max(rawOutA, 0.0001f);
                                outG = (srcG * srcA + dstG * dstA * (1.0f - srcA)) / Mathf.Max(rawOutA, 0.0001f);
                                outB = (srcB * srcA + dstB * dstA * (1.0f - srcA)) / Mathf.Max(rawOutA, 0.0001f);
                            }

                            hDst[hOffset] = (Half)outR;
                            hDst[hOffset + 1] = (Half)outG;
                            hDst[hOffset + 2] = (Half)outB;
                            hDst[hOffset + 3] = (Half)outA;
                        }
                    }
                }
            }
        }

        private void RefreshAfterLayerPropertyChange()
        {
            if (!IsStandaloneTextureMode)
            {
                EnsureCpuSynced();
            }
            _otherLayersDirty = true;
            ApplyOverlayParametersToMeshes();
            RecompositeGpuLayers();
            UpdateStandaloneComposite();
            NotifyStackChanged();
            SetActiveContextHasPaintStrokes();
        }

        public void SetLayerVisibility(int index, bool visible)
        {
            if (index < 0 || index >= _layers.Count) return;
            _layers[index].SetVisibility(visible);
            RefreshAfterLayerPropertyChange();
        }

        public void SetLayerOpacity(int index, float opacity)
        {
            if (index < 0 || index >= _layers.Count) return;
            _layers[index].SetOpacity(opacity);
            RefreshAfterLayerPropertyChange();
        }

        public void SetLayerBlendMode(int index, LayerBlendMode mode)
        {
            if (index < 0 || index >= _layers.Count) return;
            _layers[index].SetBlendMode(mode);
            RefreshAfterLayerPropertyChange();
        }


        public Image BakeCompositeImageForSubmesh(SubmeshNodeInfo submesh)
        {
            if (submesh == null) return BakeCompositeImage();
            string matKey = !string.IsNullOrEmpty(submesh.OriginalVmatPath) ? submesh.OriginalVmatPath.ToLowerInvariant().Trim() : null;
            if (string.IsNullOrEmpty(matKey) && submesh.Mesh != null)
            {
                matKey = GetMaterialKey(submesh.Mesh, submesh.SurfaceIndex);
            }
            return BakeCompositeImageForMaterial(matKey, submesh.Mesh, submesh.SurfaceIndex);
        }

        public Image BakeCompositeImageForMaterial(string matKey, MeshInstance3D mesh = null, int surfaceIndex = 0)
        {
            if (string.IsNullOrEmpty(matKey) && mesh != null)
            {
                matKey = GetMaterialKey(mesh, surfaceIndex);
            }

            string cleanColorKey = StripChannelSuffix(matKey);
            string activeBaseKey = StripChannelSuffix(_activeMaterialKey);
            bool isTargetActiveMaterial = !string.IsNullOrEmpty(cleanColorKey) &&
                !string.IsNullOrEmpty(activeBaseKey) &&
                AreMaterialKeysEquivalent(cleanColorKey, activeBaseKey);

            // 1. If this is the currently active material AND we are currently on the Color channel, sync GPU->CPU and bake directly from layers
            if (isTargetActiveMaterial && ActiveTextureChannel == MaterialTextureChannel.Color)
            {
                EnsureCpuSynced();
                RecompositeGpuLayers();
                int w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
                int h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
                if (_layers.Count > 0)
                {
                    var layeredImg = BakeCompositeImageFromLayers(_layers, w, h, applyLinearToSrgb: true);
                    if (layeredImg != null && !layeredImg.IsEmpty()) return layeredImg;
                }
                return BakeAtlasImageFromManager(_activeAtlasManager, w, h);
            }

            // 2. Look up the persisted Color MaterialPaintingContext (by exact key or stem) and bake from its layers!
            // CRITICAL: Do NOT read full_composite_rid from an inactive targetAtlas first, because 3D strokes with PreserveBaseAlpha=true
            // do not update full_composite_rid until CPU sync + recomposite, which caused BakeAtlasImageFromManager to return the unedited base texture!
            if (TryFindMaterialContext(cleanColorKey, out var ctx) && ctx != null &&
                (ctx.Layers.Count > 0 || ctx.HasBaseTextureEdits || ctx.HasBaseAlphaEdits || ctx.HasPaintStrokes))
            {
                int cw = ctx.CanvasSize.X > 0 ? ctx.CanvasSize.X : 2048;
                int ch = ctx.CanvasSize.Y > 0 ? ctx.CanvasSize.Y : 2048;
                byte[] savedBaseBuf = _baseAtlasBuffer;
                bool savedPop = _hasPopulatedBaseAtlasBuffer;
                bool savedPreserve = PreserveBaseAlpha;
                string savedActiveMatKey = _activeMaterialKey;
                MeshInstance3D savedTargetMesh = _targetMesh;
                try
                {
                    if (mesh != null && GodotObject.IsInstanceValid(mesh))
                    {
                        _targetMesh = mesh;
                    }
                    if (ctx.BaseAtlasBuffer != null && ctx.BaseAtlasBuffer.Length == cw * ch * 8)
                    {
                        _baseAtlasBuffer = ctx.BaseAtlasBuffer;
                        _hasPopulatedBaseAtlasBuffer = true;
                    }
                    else
                    {
                        _baseAtlasBuffer = null;
                        _hasPopulatedBaseAtlasBuffer = false;
                        _activeMaterialKey = ctx.MaterialKey;
                        RebuildBaseAtlasBuffer(MaterialTextureChannel.Color, _targetMesh, widthOverride: cw, heightOverride: ch, updateActiveContextAndGpu: false);
                        if (_hasPopulatedBaseAtlasBuffer && _baseAtlasBuffer != null && _baseAtlasBuffer.Length == cw * ch * 8)
                        {
                            ctx.BaseAtlasBuffer = _baseAtlasBuffer;
                        }
                    }
                    PreserveBaseAlpha = ctx.PreserveBaseAlpha;
                    var img = BakeCompositeImageFromLayers(ctx.Layers, cw, ch, applyLinearToSrgb: true);
                    if (img != null && !img.IsEmpty()) return img;
                }
                finally
                {
                    _baseAtlasBuffer = savedBaseBuf;
                    _hasPopulatedBaseAtlasBuffer = savedPop;
                    PreserveBaseAlpha = savedPreserve;
                    _activeMaterialKey = savedActiveMatKey;
                    _targetMesh = savedTargetMesh;
                }
            }

            // 3. Do NOT fall back to BakeCompositeImage() (which returns the currently ACTIVE material's atlas!)
            // when a specific non-active material was requested and has no paint context. Falling back to the active
            // material duplicates one material's texture onto every other unedited material during multi-material VPK export!
            if (!string.IsNullOrEmpty(cleanColorKey) && !isTargetActiveMaterial)
            {
                return null;
            }

            return BakeCompositeImage();
        }

        public Image BakeCompositeImage(int surfaceIndex = -1)
        {
            if (surfaceIndex >= 0 && MeshHierarchy != null && surfaceIndex < MeshHierarchy.Submeshes.Count)
            {
                var sub = MeshHierarchy.Submeshes[surfaceIndex];
                if (sub != null)
                {
                    return BakeCompositeImageForSubmesh(sub);
                }
            }

            EnsureCpuSynced();
            RecompositeGpuLayers();
            Node targetAtlas = _activeAtlasManager;
            if (_standaloneBaseTexture == null && targetAtlas == null && _perMaterialAtlasManagers.Count > 0)
            {
                foreach (var mgr in _perMaterialAtlasManagers.Values)
                {
                    if (mgr != null && GodotObject.IsInstanceValid(mgr))
                    {
                        targetAtlas = mgr;
                        break;
                    }
                }
            }

            if (targetAtlas != null)
            {
                var img = BakeAtlasImageFromManager(targetAtlas, CanvasSize.X, CanvasSize.Y);
                if (img != null && !img.IsEmpty()) return img;
            }

            if (_layers != null && _layers.Count > 0)
            {
                return BakeCompositeImageFromLayers(_layers, CanvasSize.X, CanvasSize.Y);
            }

            return null;
        }

        private Image BakeAtlasImageFromManager(Node targetAtlas, int fallbackW = 2048, int fallbackH = 2048)
        {
            if (targetAtlas != null && GodotObject.IsInstanceValid(targetAtlas))
            {
                var rd = RenderingServer.GetRenderingDevice();
                var fullRidVal = targetAtlas.Get("full_composite_rid");
                Rid rid = (fullRidVal.VariantType == Variant.Type.Rid) ? fullRidVal.AsRid() : new Rid();
                if (!rid.IsValid || rd == null || !rd.TextureIsValid(rid))
                {
                    var ridVal = targetAtlas.Get("atlas_texture_rid");
                    rid = (ridVal.VariantType == Variant.Type.Rid) ? ridVal.AsRid() : new Rid();
                }

                if (rid.IsValid && rd != null && rd.TextureIsValid(rid))
                {
                    byte[] data = rd.TextureGetData(rid, 0);

                    int atlasW = fallbackW > 0 ? fallbackW : 2048;
                    int atlasH = fallbackH > 0 ? fallbackH : 2048;
                    var amW = targetAtlas.Get("atlas_width");
                    var amH = targetAtlas.Get("atlas_height");
                    if (amW.VariantType == Variant.Type.Int && amW.AsInt32() > 0) atlasW = amW.AsInt32();
                    if (amH.VariantType == Variant.Type.Int && amH.AsInt32() > 0) atlasH = amH.AsInt32();
                    else if (targetAtlas.HasMethod("get_native_atlas_width") && targetAtlas.HasMethod("get_native_atlas_height"))
                    {
                        atlasW = (int)targetAtlas.Call("get_native_atlas_width");
                        atlasH = (int)targetAtlas.Call("get_native_atlas_height");
                    }
                    else
                    {
                        var sz = targetAtlas.Get("atlas_size");
                        if (sz.VariantType == Variant.Type.Int && sz.AsInt32() > 0) { atlasW = sz.AsInt32(); atlasH = atlasW; }
                    }

                    if (data != null && data.Length > 0 && atlasW > 0 && atlasH > 0)
                    {
                        if (data.Length != atlasW * atlasH * 8)
                        {
                            if (data.Length == atlasW * atlasW * 8) atlasH = atlasW;
                            else if (data.Length == atlasH * atlasH * 8) atlasW = atlasH;
                        }

                        byte[] cleanData = (byte[])data.Clone();
                        byte[] refBase = (_baseAtlasBuffer != null && _baseAtlasBuffer.Length == cleanData.Length) ? _baseAtlasBuffer : null;
                        bool clipBase = PreserveBaseAlpha && refBase != null;

                        unsafe
                        {
                            fixed (byte* pClean = cleanData, pBase = refBase)
                            {
                                Half* h = (Half*)pClean;
                                Half* hBase = pBase != null ? (Half*)pBase : null;
                                int count = cleanData.Length / 8;
                                for (int i = 0; i < count; i++)
                                {
                                    int off = i * 4;
                                    float r = (float)h[off];
                                    float g = (float)h[off + 1];
                                    float b = (float)h[off + 2];
                                    float a = Mathf.Clamp((float)h[off + 3], 0.0f, 1.0f);

                                    if (hBase != null)
                                    {
                                        float bR = (float)hBase[off];
                                        float bG = (float)hBase[off + 1];
                                        float bB = (float)hBase[off + 2];
                                        float bA = Mathf.Clamp((float)hBase[off + 3], 0.0f, 1.0f);

                                        float effPaintA = clipBase ? (a * bA) : a;
                                        r = Mathf.Lerp(bR, r, effPaintA);
                                        g = Mathf.Lerp(bG, g, effPaintA);
                                        b = Mathf.Lerp(bB, b, effPaintA);
                                        a = clipBase ? bA : Mathf.Clamp(a + bA * (1.0f - a), 0.0f, 1.0f);
                                    }

                                    bool convSrgb = ActiveTextureChannel is MaterialTextureChannel.Color
                                        or MaterialTextureChannel.Shadow
                                        or MaterialTextureChannel.SelfIllum;
                                    if (convSrgb)
                                    {
                                        Color lin = new Color(r, g, b, a);
                                        Color srgb = lin.LinearToSrgb();
                                        h[off] = (Half)srgb.R;
                                        h[off + 1] = (Half)srgb.G;
                                        h[off + 2] = (Half)srgb.B;
                                    }
                                    h[off + 3] = (Half)a;
                                }
                            }
                        }
                        var img = Image.CreateFromData(atlasW, atlasH, false, Image.Format.Rgbah, cleanData);
                        img.Convert(Image.Format.Rgba8);
                        return img;
                    }
                }
            }

            return null;
        }

         private ImageTexture BakeCompositeImageTexture(Node atlasMgr)
        {
            if (atlasMgr == null || !GodotObject.IsInstanceValid(atlasMgr)) return null;
            var rd = RenderingServer.GetRenderingDevice();
            if (rd == null) return null;

            var fullRidVal = atlasMgr.Get("full_composite_rid");
            Rid rid = (fullRidVal.VariantType == Variant.Type.Rid) ? fullRidVal.AsRid() : new Rid();
            if (!rid.IsValid || !rd.TextureIsValid(rid))
            {
                var atlasRidVal = atlasMgr.Get("atlas_texture_rid");
                rid = (atlasRidVal.VariantType == Variant.Type.Rid) ? atlasRidVal.AsRid() : new Rid();
            }

            if (!rid.IsValid || !rd.TextureIsValid(rid)) return null;

            byte[] data = rd.TextureGetData(rid, 0);

            int atlasW = 2048, atlasH = 2048;
            var amW = atlasMgr.Get("atlas_width");
            var amH = atlasMgr.Get("atlas_height");
            if (amW.VariantType == Variant.Type.Int && amW.AsInt32() > 0) atlasW = amW.AsInt32();
            if (amH.VariantType == Variant.Type.Int && amH.AsInt32() > 0) atlasH = amH.AsInt32();
            else
            {
                int size = (int)atlasMgr.Get("atlas_size");
                if (size > 0) { atlasW = size; atlasH = size; }
            }

            if (data == null || data.Length == 0 || atlasW <= 0 || atlasH <= 0) return null;
            if (data.Length != atlasW * atlasH * 8)
            {
                if (data.Length == atlasW * atlasW * 8) atlasH = atlasW;
                else if (data.Length == atlasH * atlasH * 8) atlasW = atlasH;
            }

            var img = Image.CreateFromData(atlasW, atlasH, false, Image.Format.Rgbah, data);
            return ImageTexture.CreateFromImage(img);
        }

        private static unsafe bool HasMeaningfulAlphaCutout(byte[] baseBuffer, int bufferLen)
        {
            if (baseBuffer == null || baseBuffer.Length < bufferLen || bufferLen < 8) return false;
            int pixelCount = bufferLen / 8;
            int step = Math.Max(1, pixelCount / 2048);
            bool hasOpaque = false;
            bool hasTransparent = false;

            fixed (byte* pBase = baseBuffer)
            {
                Half* hBase = (Half*)pBase;
                for (int i = 0; i < pixelCount; i += step)
                {
                    float a = (float)hBase[i * 4 + 3];
                    if (a > 0.05f) hasOpaque = true;
                    if (a < 0.95f) hasTransparent = true;
                    if (hasOpaque && hasTransparent) return true;
                }
            }
            // Si todos los píxeles tienen Alpha == 0 (Metalness = 0 en Source 2), NO es un cutout de transparencia!
            return false;
        }

        private Image BakeCompositeImageFromLayers(List<SkinLayer> layers, int width, int height, bool applyLinearToSrgb = true)
        {
            if (layers == null || layers.Count == 0 || width <= 0 || height <= 0) return null;
            int bufferLen = width * height * 8;
            byte[] comp = new byte[bufferLen];

            // En personajes empezamos con la textura base; en partículas empezamos transparente para permitir borrar con Eraser
            if (!IsStandaloneTextureMode && (_baseAtlasBuffer == null || _baseAtlasBuffer.Length != bufferLen))
            {
                bool matchesActive = width == CanvasSize.X && height == CanvasSize.Y;
                RebuildBaseAtlasBuffer(widthOverride: width, heightOverride: height, updateActiveContextAndGpu: matchesActive);
            }
            if (_baseAtlasBuffer != null && _baseAtlasBuffer.Length == bufferLen && !IsStandaloneTextureMode)
            {
                Buffer.BlockCopy(_baseAtlasBuffer, 0, comp, 0, bufferLen);
            }
            var rd = RenderingServer.GetRenderingDevice();

            for (int lIdx = 0; lIdx < layers.Count; lIdx++)
            {
                var layer = layers[lIdx];
                if (layer == null || !layer.IsVisible || layer.Opacity <= 0.001f) continue;
                if (!layer.IsCpuSynced && layer.LayerRid.IsValid && rd != null && rd.TextureIsValid(layer.LayerRid))
                {
                    layer.GpuData = rd.TextureGetData(layer.LayerRid, 0);
                    layer.IsCpuSynced = true;
                }
                if (layer.GpuData == null || layer.GpuData.Length != bufferLen)
                {
                    layer.DecompressGpuData(bufferLen);
                }
                if (layer.GpuData == null || layer.GpuData.Length != bufferLen) continue;

                unsafe
                {
                    fixed (byte* pDst = comp, pSrc = layer.GpuData, pBase = _baseAtlasBuffer)
                    {
                        Half* hDst = (Half*)pDst;
                        Half* hSrc = (Half*)pSrc;
                        Half* hBase = (pBase != null && _baseAtlasBuffer.Length == bufferLen) ? (Half*)pBase : null;
                        int count = bufferLen / 8;
                        float op = layer.Opacity;
                        LayerBlendMode mode = layer.BlendMode;
                        // CRITICAL: In Source 2 Deadlock, g_tColor.a often stores Metalness (0 on cloth/skin, >0 on metallic trim)
                        // rather than alpha cutout transparency. Do NOT infer cutout clipping from non-uniform base alpha alone,
                        // or painting on non-metallic cloth (like Vindicta's dress) gets multiplied by baseA = 0 and silently discarded!
                        // Only clip paint layers to baseA when alpha transparency/erasing was explicitly enabled or ClipToBaseAlpha is set.
                        bool baseHasExplicitCutout = HasBaseAlphaEdits || EnableAlphaTransparency;
                        bool clipLayer = ((PreserveBaseAlpha && baseHasExplicitCutout) || layer.ClipToBaseAlpha) && hBase != null && !IsStandaloneTextureMode;

                        for (int i = 0; i < count; i++)
                        {
                            int off = i * 4;
                            float sA = (float)hSrc[off + 3] * op;
                            if (sA <= 0.0001f) continue;

                            float baseA = hBase != null ? Mathf.Clamp((float)hBase[off + 3], 0f, 1f) : 1.0f;
                            if (clipLayer)
                            {
                                sA *= baseA;
                                if (sA <= 0.0001f)
                                {
                                    hDst[off + 3] = (Half)baseA;
                                    continue;
                                }
                            }

                            float sR = (float)hSrc[off];
                            float sG = (float)hSrc[off + 1];
                            float sB = (float)hSrc[off + 2];

                            float dR = (float)hDst[off];
                            float dG = (float)hDst[off + 1];
                            float dB = (float)hDst[off + 2];
                            float dA = (float)hDst[off + 3];

                            if (dA <= 0.0001f)
                            {
                                if (mode != LayerBlendMode.Normal && hBase != null)
                                {
                                    float bR = (float)hBase[off];
                                    float bG = (float)hBase[off + 1];
                                    float bB = (float)hBase[off + 2];
                                    float bA = (float)hBase[off + 3];
                                    if (bA > 0.0001f)
                                    {
                                        BlendRgb(bR, bG, bB, sR, sG, sB, mode, out float outR, out float outG, out float outB);
                                        hDst[off] = (Half)Mathf.Lerp(bR, outR, sA);
                                        hDst[off + 1] = (Half)Mathf.Lerp(bG, outG, sA);
                                        hDst[off + 2] = (Half)Mathf.Lerp(bB, outB, sA);
                                        hDst[off + 3] = (Half)(clipLayer ? baseA : Mathf.Clamp(Mathf.Max(bA, sA) * op, 0f, 1f));
                                        continue;
                                    }
                                }

                                hDst[off] = (Half)sR;
                                hDst[off + 1] = (Half)sG;
                                hDst[off + 2] = (Half)sB;
                                hDst[off + 3] = (Half)(clipLayer ? baseA : Mathf.Clamp(sA, 0f, 1f));
                            }
                            else
                            {
                                // Hay píxeles debajo (Capa 1+ sobre Capa 0 en partícula, o cualquier capa sobre personaje):
                                BlendRgb(dR, dG, dB, sR, sG, sB, mode, out float blendR, out float blendG, out float blendB);
                                float rawOutA = Mathf.Clamp(sA + dA * (1.0f - sA), 0f, 1f);
                                float outA = clipLayer ? baseA : rawOutA;
                                float outR, outG, outB;
                                if (mode == LayerBlendMode.Normal)
                                {
                                    outR = (sR * sA + dR * dA * (1.0f - sA)) / Mathf.Max(rawOutA, 0.0001f);
                                    outG = (sG * sA + dG * dA * (1.0f - sA)) / Mathf.Max(rawOutA, 0.0001f);
                                    outB = (sB * sA + dB * dA * (1.0f - sA)) / Mathf.Max(rawOutA, 0.0001f);
                                }
                                else
                                {
                                    outR = Mathf.Lerp(dR, blendR, sA);
                                    outG = Mathf.Lerp(dG, blendG, sA);
                                    outB = Mathf.Lerp(dB, blendB, sA);
                                }
                                hDst[off] = (Half)outR;
                                hDst[off + 1] = (Half)outG;
                                hDst[off + 2] = (Half)outB;
                                hDst[off + 3] = (Half)outA;
                            }
                        }
                    }
                }
            }

            unsafe
            {
                fixed (byte* pDst = comp)
                {
                    Half* h = (Half*)pDst;
                    int count = bufferLen / 8;
                    for (int i = 0; i < count; i++)
                    {
                        int off = i * 4;
                        float r = (float)h[off];
                        float g = (float)h[off + 1];
                        float b = (float)h[off + 2];
                        float a = Mathf.Clamp((float)h[off + 3], 0f, 1f);
                        if (applyLinearToSrgb)
                        {
                            Color srgb = new Color(r, g, b, a).LinearToSrgb();
                            h[off] = (Half)srgb.R;
                            h[off + 1] = (Half)srgb.G;
                            h[off + 2] = (Half)srgb.B;
                        }
                        h[off + 3] = (Half)a;
                    }
                }
            }

            var img = Image.CreateFromData(width, height, false, Image.Format.Rgbah, comp);
            img.Convert(Image.Format.Rgba8);
            return img;
        }

        public Image BakeSingleLayerImage(SkinLayer layer, int width, int height)
        {
            if (layer == null || width <= 0 || height <= 0) return null;
            int bufferLen = width * height * 8;
            byte[] comp = new byte[bufferLen];

            var rd = RenderingServer.GetRenderingDevice();
            if (!layer.IsCpuSynced && layer.LayerRid.IsValid && rd != null && rd.TextureIsValid(layer.LayerRid))
            {
                layer.GpuData = rd.TextureGetData(layer.LayerRid, 0);
                layer.IsCpuSynced = true;
            }
            if (layer.GpuData == null || layer.GpuData.Length != bufferLen)
            {
                layer.DecompressGpuData(bufferLen);
            }
            if (layer.GpuData == null || layer.GpuData.Length != bufferLen) return null;

            unsafe
            {
                fixed (byte* pDst = comp, pSrc = layer.GpuData)
                {
                    Half* hDst = (Half*)pDst;
                    Half* hSrc = (Half*)pSrc;
                    int count = bufferLen / 8;
                    float op = layer.Opacity;

                    for (int i = 0; i < count; i++)
                    {
                        int off = i * 4;
                        float sA = (float)hSrc[off + 3] * op;
                        if (sA <= 0.0001f) continue;

                        float sR = (float)hSrc[off];
                        float sG = (float)hSrc[off + 1];
                        float sB = (float)hSrc[off + 2];

                        Color srgb = new Color(sR, sG, sB, sA).LinearToSrgb();
                        hDst[off] = (Half)srgb.R;
                        hDst[off + 1] = (Half)srgb.G;
                        hDst[off + 2] = (Half)srgb.B;
                        hDst[off + 3] = (Half)srgb.A;
                    }
                }
            }

            var singleImg = Image.CreateFromData(width, height, false, Image.Format.Rgbah, comp);
            singleImg.Convert(Image.Format.Rgba8);
            return singleImg;
        }

        public Image BakeActiveLayerImage()
        {
            var layer = ActiveLayer;
            if (layer == null) return null;
            int w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;
            return BakeSingleLayerImage(layer, w, h);
        }

        public static void RunHeroMaterialAudit(Node3D heroNode, HeroMeshHierarchy hierarchy = null)
        {
            GD.Print("[HeroAudit] Starting material inspection...");
            if (heroNode == null || !GodotObject.IsInstanceValid(heroNode))
            {
                GD.Print("[HeroAudit] Warning: heroNode is null or invalid.");
                return;
            }

            try
            {
                var allMeshes = new List<MeshInstance3D>();
                void FindMeshes(Node node)
                {
                    if (node is MeshInstance3D mi && HeroMeshHierarchy.IsAuthenticHeroMesh(mi))
                    {
                        allMeshes.Add(mi);
                    }
                    foreach (Node child in node.GetChildren())
                    {
                        if (HeroMeshHierarchy.IsEditorHelperNode(child))
                            continue;

                        FindMeshes(child);
                    }
                }
                FindMeshes(heroNode);

                var materialSlots = new Dictionary<string, (int Width, int Height, List<string> Meshes)>();
                int maxW = 0, maxH = 0;

                foreach (var mesh in allMeshes)
                {
                    if (!HeroMeshHierarchy.IsAuthenticHeroMesh(mesh)) continue;
                    string matKey = ResolveMaterialKey(mesh, 0, hierarchy);
                    if (string.IsNullOrEmpty(matKey)) matKey = "unassigned_material";

                    if (!materialSlots.ContainsKey(matKey))
                    {
                        var origMat = HeroMeshHierarchy.GetAuthenticMaterial(mesh, 0)
                                   ?? mesh.GetSurfaceOverrideMaterial(0)
                                   ?? (mesh.Mesh != null && mesh.Mesh.GetSurfaceCount() > 0 ? mesh.Mesh.SurfaceGetMaterial(0) : null)
                                   ?? mesh.MaterialOverride;
                        var baseTex = ExtractBaseTexture(origMat);
                        int w = baseTex?.GetWidth() ?? 2048;
                        int h = baseTex?.GetHeight() ?? 2048;
                        if (w > maxW) maxW = w;
                        if (h > maxH) maxH = h;

                        materialSlots[matKey] = (w, h, new List<string>());
                    }

                    materialSlots[matKey].Meshes.Add(mesh.Name);
                }

                string heroName = heroNode.Name.ToString().Replace("Hero_", "");
                GD.Print($"=== HERO MATERIAL AUDIT: [{heroName}] ===");
                GD.Print($"Total Submeshes: {allMeshes.Count}");
                GD.Print($"Unique Materials Found: {materialSlots.Count}");

                int slotIdx = 0;
                foreach (var kvp in materialSlots)
                {
                    string usedBy = string.Join(", ", kvp.Value.Meshes);
                    GD.Print($"  [Slot {slotIdx}] \"{kvp.Key}\" ({kvp.Value.Width}x{kvp.Value.Height}) -> Used by: {usedBy}");
                    slotIdx++;
                }

                GD.Print("--------------------------------------------------");
                GD.Print($"Required Overlay Atlas Managers: {materialSlots.Count} / 16 available");
                GD.Print($"Max Resolution Encountered: {maxW}x{maxH}");
                GD.Print("=== END AUDIT ===");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[Audit Error] {ex}");
            }
        }

        public void ClearAllLayers()
        {
            foreach (var kvp in _materialContexts)
            {
                foreach (var layer in kvp.Value.Layers)
                {
                    layer.CleanUp();
                }
            }
            _materialContexts.Clear();
            _currentContext = null;

            foreach (var layer in _layers)
            {
                layer.CleanUp();
            }
            _layers.Clear();
            _activeLayerIndex = 0;
            _activeSurfaceIndex = 0;
            _otherLayersBuffer = null;
            _compositeBuffer = null;
            _baseAtlasBuffer = null;
            _hasPopulatedBaseAtlasBuffer = false;
        }

        public void ResetMaterialContext(string matKey)
        {
            if (string.IsNullOrWhiteSpace(matKey)) return;

            string normKey = matKey.ToLowerInvariant().Trim().Replace('\\', '/');
            string targetStem = ExtractMaterialStem(normKey);
            var rd = RenderingServer.GetRenderingDevice();

            // Match exact, particle: prefix, path-boundary variations, or exact filename stem
            // (avoids unsafe partial substring matches like "body" matching "lowerbody")
            var matchingKeys = new List<string>();
            foreach (var key in _materialContexts.Keys)
            {
                string normCtxKey = key.Replace('\\', '/');
                if (string.Equals(normCtxKey, normKey, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normCtxKey, "particle:" + normKey, StringComparison.OrdinalIgnoreCase) ||
                    AreMaterialKeysEquivalent(normCtxKey, normKey))
                {
                    matchingKeys.Add(key);
                }
            }

            static void ClearAtlasManagerCompositeRids(Node mgr, RenderingDevice rdDev)
            {
                if (mgr == null || !GodotObject.IsInstanceValid(mgr) || rdDev == null) return;
                foreach (string prop in new[] { "full_composite_rid", "composite_texture_rid", "composite_above_rid" })
                {
                    var rv = mgr.Get(prop);
                    if (rv.VariantType == Variant.Type.Rid && rv.AsRid().IsValid && rdDev.TextureIsValid(rv.AsRid()))
                    {
                        rdDev.TextureClear(rv.AsRid(), new Color(0, 0, 0, 0), 0, 1, 0, 1);
                    }
                }
            }

            foreach (var key in matchingKeys)
            {
                if (key.StartsWith("particle:", StringComparison.OrdinalIgnoreCase))
                {
                    if (_materialContexts.TryGetValue(key, out var pCtx) && pCtx != null)
                    {
                        foreach (var l in pCtx.Layers) l.CleanUp();
                    }
                    _materialContexts.Remove(key);
                    continue;
                }
                if (_materialContexts.TryGetValue(key, out var ctx) && ctx != null)
                {
                    int w = ctx.CanvasSize.X > 0 ? ctx.CanvasSize.X : 2048;
                    int h = ctx.CanvasSize.Y > 0 ? ctx.CanvasSize.Y : 2048;
                    int bufLen = w * h * 8;

                    Node atlasMgr = null;
                    _perMaterialAtlasManagers.TryGetValue(key, out atlasMgr);
                    foreach (var l in ctx.Layers)
                    {
                        if (atlasMgr != null && GodotObject.IsInstanceValid(atlasMgr) && l.LayerRid.IsValid)
                        {
                            var curActiveRid = atlasMgr.Get("atlas_texture_rid");
                            if (curActiveRid.VariantType == Variant.Type.Rid && curActiveRid.AsRid() == l.LayerRid)
                            {
                                atlasMgr.Set("atlas_texture_rid", new Rid());
                                var resObj = atlasMgr.Get("active_layer_resource");
                                if (resObj.VariantType == Variant.Type.Object && resObj.AsGodotObject() is Texture2Drd texRd)
                                {
                                    texRd.TextureRdRid = new Rid();
                                }
                            }
                        }
                        l.CleanUp();
                    }
                    ClearAtlasManagerCompositeRids(atlasMgr, rd);

                    ctx.Layers.Clear();
                    ctx.UndoStack.Clear();
                    ctx.RedoStack.Clear();
                    ctx.BakedCompositeTexture = null;

                    var cleanLayer = new SkinLayer();
                    cleanLayer.Name = "Paint Layer 1";
                    cleanLayer.GpuData = new byte[bufLen];
                    cleanLayer.CompressGpuData();
                    ctx.Layers.Add(cleanLayer);
                    ctx.ActiveLayerIndex = 0;
                    ctx.HasPaintStrokes = false;
                    MeshHierarchy?.ClearMaterialDirty(key, this);
                }
            }

            // If active context was reset, clear live layers cleanly
            if (!string.IsNullOrEmpty(_activeMaterialKey) && (matchingKeys.Contains(_activeMaterialKey) || string.Equals(_activeMaterialKey, normKey, StringComparison.OrdinalIgnoreCase)))
            {
                if (_currentContext != null) _currentContext.HasPaintStrokes = false;
                MeshHierarchy?.ClearMaterialDirty(_activeMaterialKey, this);

                foreach (var l in _layers)
                {
                    DetachAtlasManagerLayerRid(l.LayerRid);
                    l.CleanUp();
                }
                _layers.Clear();
                _undoStack.Clear();
                _redoStack.Clear();
                ClearFastUndoRedo();
                _compositeBuffer = null;
                _baseAtlasBuffer = null;
                _hasPopulatedBaseAtlasBuffer = false;
                ClearAtlasManagerCompositeRids(_activeAtlasManager, rd);

                if (_standaloneBaseTexture != null)
                {
                    // If standalone texture, reinitialize cleanly from the base texture
                    SetupForStandaloneTexture(_activeMaterialKey, _standaloneBaseTexture);
                }
                else
                {
                    HasBaseTextureEdits = false;
                HasBaseAlphaEdits = false;
                _pristineBaseAtlasBuffer = null;
                EnsureBaseLayer();
                AddNewLayer("Paint Layer 1");
                    RecompositeGpuLayers();
                    NotifyStackChanged();
                    NotifyLayerSelected(0);
                }
            }

            ApplyOverlayParametersToMeshes();
            GD.Print($"[SkinLayerManager] ResetMaterialContext for '{matKey}' ({matchingKeys.Count} context(s) purged).");
        }

        public void ResetStandaloneToOriginalVpkTexture()
        {
            if (_standaloneBaseTexture == null || string.IsNullOrEmpty(_activeMaterialKey)) return;
            RecordInitialSnapshot();
            int w = CanvasSize.X > 0 ? CanvasSize.X : 512;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 512;
            int bufferLen = w * h * 8;
            byte[] initialSpriteData = new byte[bufferLen];

            var baseImg = _standaloneBaseTexture.GetImage();
            if (baseImg != null)
            {
                var sourceImg = (Image)baseImg.Duplicate();
                if (sourceImg.IsCompressed()) sourceImg.Decompress();
                if (sourceImg.HasMipmaps()) sourceImg.ClearMipmaps();
                if (sourceImg.GetWidth() != w || sourceImg.GetHeight() != h)
                {
                    sourceImg.Resize(w, h);
                }
                sourceImg.Convert(Image.Format.Rgba8);
                byte[] raw = sourceImg.GetData();
                if (raw != null && raw.Length >= w * h * 4)
                {
                    unsafe
                    {
                        fixed (byte* pDst = initialSpriteData, pSrc = raw)
                        {
                            Half* hDst = (Half*)pDst;
                            for (int i = 0; i < w * h; i++)
                            {
                                int srcOff = i * 4;
                                int dstOff = i * 4;
                                hDst[dstOff] = (Half)s_srgb8ToLinear[pSrc[srcOff]];
                                hDst[dstOff + 1] = (Half)s_srgb8ToLinear[pSrc[srcOff + 1]];
                                hDst[dstOff + 2] = (Half)s_srgb8ToLinear[pSrc[srcOff + 2]];
                                hDst[dstOff + 3] = (Half)(pSrc[srcOff + 3] / 255.0f);
                            }
                        }
                    }
                }
            }

            foreach (var l in _layers) l.CleanUp();
            _layers.Clear();
            _undoStack.Clear();
            _redoStack.Clear();
            ClearFastUndoRedo();
            _activeLayerIndex = 0;

            // Guardamos el sprite original en _baseAtlasBuffer para poder evaluar BlendModes incluso en la Capa 0!
            _baseAtlasBuffer = (byte[])initialSpriteData.Clone();
            _hasPopulatedBaseAtlasBuffer = true;

            AddNewLayer("Particle Base", initialData: initialSpriteData);

            if (_currentContext != null)
            {
                _currentContext.Layers = new List<SkinLayer>(_layers);
                _currentContext.ActiveLayerIndex = 0;
                _currentContext.BaseAtlasBuffer = _baseAtlasBuffer;
                _currentContext.HasPaintStrokes = false;
            }

            UpdateStandaloneComposite();
            RecordUndoSnapshot();
            NotifyStackChanged();
            NotifyLayerSelected(0);
            GD.Print($"[SkinLayerManager] Reset particle texture '{_activeMaterialKey}' to original VPK texture.");
        }

        public List<WorkspaceLayerEntry> StageMaterialLayersToWorkspace(string matKey, string vtexPath)
        {
            var result = new List<WorkspaceLayerEntry>();
            if (string.IsNullOrEmpty(matKey)) return result;

            if (string.Equals(matKey, _activeMaterialKey, StringComparison.OrdinalIgnoreCase))
            {
                EnsureCpuSynced();
            }

            List<SkinLayer> targetLayers = null;
            int w = CanvasSize.X > 0 ? CanvasSize.X : 2048;
            int h = CanvasSize.Y > 0 ? CanvasSize.Y : 2048;

            if (_materialContexts.TryGetValue(matKey, out var ctx) && ctx != null && ctx.Layers.Count > 0)
            {
                targetLayers = ctx.Layers;
                if (ctx.CanvasSize.X > 0) w = ctx.CanvasSize.X;
                if (ctx.CanvasSize.Y > 0) h = ctx.CanvasSize.Y;
            }
            else if (string.Equals(matKey, _activeMaterialKey, StringComparison.OrdinalIgnoreCase))
            {
                targetLayers = _layers;
            }

            if (targetLayers == null || targetLayers.Count == 0) return result;
            var rd = RenderingServer.GetRenderingDevice();
            int bufLen = w * h * 8;

            for (int i = 0; i < targetLayers.Count; i++)
            {
                var l = targetLayers[i];
                if (l == null) continue;
                if (!l.IsCpuSynced && l.LayerRid.IsValid && rd != null && rd.TextureIsValid(l.LayerRid))
                {
                    l.GpuData = rd.TextureGetData(l.LayerRid, 0);
                    l.IsCpuSynced = true;
                }
                if (l.GpuData == null || l.GpuData.Length != bufLen)
                {
                    l.DecompressGpuData(bufLen);
                }

                string layerKey = $"{vtexPath}__layer_{i}";
                string fileName = ModWorkspaceSession.Instance.SanitizePathToFileName(layerKey, ".png");
                string relPath = System.IO.Path.Combine("textures", fileName).Replace('\\', '/');

                if (l.GpuData != null && l.GpuData.Length == bufLen)
                {
                    var layerImg = ProjectFileManager.LayerGpuDataToImage(l.GpuData, w, h);
                    if (layerImg != null)
                    {
                        ModWorkspaceSession.Instance.StageRawLayerImage(layerKey, fileName, layerImg);
                    }
                }

                result.Add(new WorkspaceLayerEntry
                {
                    Name = l.Name,
                    Opacity = l.Opacity,
                    Visible = l.IsVisible,
                    BlendMode = (int)l.BlendMode,
                    Locked = l.IsLocked,
                    LayerPngRelPath = relPath
                });
            }
            return result;
        }

        public void CleanupHeroAtlas()
        {
            ClearAllAtlasManagers();
            ClearAllLayers();
            ClearHistory();
            _materialContexts.Clear();
            _currentContext = null;
            _currentHero = null;
        }

        private bool _isExitingTree = false;

        public override void _ExitTree()
        {
            if (Instance == this) Instance = null;
            _isExitingTree = true;
            ClearAllAtlasManagers();
            ClearAllLayers();
            ClearHistory();
            base._ExitTree();
        }

        private void NotifyLayerAdded(int index, string name) { if (!_isExitingTree) EmitSignal(SignalName.LayerAdded, index, name); }
        private void NotifyLayerRemoved(int index) { if (!_isExitingTree) EmitSignal(SignalName.LayerRemoved, index); }
        private void NotifyLayerSelected(int index) { if (!_isExitingTree) EmitSignal(SignalName.LayerSelected, index); }
        private void NotifyLayersReordered() { if (!_isExitingTree) EmitSignal(SignalName.LayersReordered); }
        public void NotifyStackChanged()
        {
            if (!_isExitingTree) EmitSignal(SignalName.StackChanged);
        }
    }
}