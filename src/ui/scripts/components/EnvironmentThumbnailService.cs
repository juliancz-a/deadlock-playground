using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DeadlockPlayground.Catalog;
using DeadlockPlayground.Materials;
using Godot;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;
using VrfMaterial = ValveResourceFormat.ResourceTypes.Material;

namespace DeadlockPlayground.UI;

/// <summary>
/// Offscreen 3D thumbnail renderer for Deadlock environment / world prop <c>.vmdl_c</c> models.
/// Uses an isolated <c>SubViewport</c> with an unshaded directional-lit textured shader (zero Forward+
/// descriptor-set errors, Visual Layer 21 cleared), background VPK/GLB extraction, visibility-prioritized
/// queueing, and a persistent PNG disk cache under <c>user://cache/env_thumbs_v1</c>.
/// </summary>
public partial class EnvironmentThumbnailService : Node
{
    private sealed class ThumbJob
    {
        public EnvironmentModelEntry Entry;
        public string DiskCachePath;
        public Action<ImageTexture> Callback;
    }

    private sealed class ExtractedThumbModel
    {
        public byte[] GlbBytes;
        public Dictionary<string, List<string>> MeshMaterialMap = new(StringComparer.OrdinalIgnoreCase);
        public List<string> FallbackMaterials = new();
    }

    private const int ThumbWidth = 192;
    private const int ThumbHeight = 144;

    private SubViewport _viewport;
    private Camera3D _camera;
    private Node3D _stageRoot;
    private Shader _litTexShader;
    private Shader _litClayShader;

    private readonly LinkedList<ThumbJob> _queue = new();
    private readonly Dictionary<string, LinkedListNode<ThumbJob>> _queuedByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageTexture> _memCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageTexture> _albedoTexCache = new(StringComparer.OrdinalIgnoreCase);

    private string _inFlightKey;
    private readonly List<Action<ImageTexture>> _inFlightCallbacks = new();

    private Package _package;
    private string _cacheDir;
    private bool _busy;
    private bool _paused;

    public override void _Ready()
    {
        _cacheDir = ProjectSettings.GlobalizePath("user://cache/env_thumbs_v1");
        try { Directory.CreateDirectory(_cacheDir); } catch { /* ignore */ }
        SetupViewport();
    }

    public void SetPackage(Package package)
    {
        _package = package;
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (!_paused && !_busy && _queue.Count > 0)
        {
            _ = ProcessQueueAsync();
        }
    }

    public void ClearQueue()
    {
        _queue.Clear();
        _queuedByKey.Clear();
        _inFlightCallbacks.Clear();
    }

    /// <summary>
    /// Attempts to return a cached thumbnail synchronously from RAM or disk PNG cache without queueing.
    /// </summary>
    public ImageTexture TryGetCachedThumbnail(EnvironmentModelEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.VmdlRelativePath)) return null;
        string key = GetCacheKey(entry);
        if (_memCache.TryGetValue(key, out var memTex) && GodotObject.IsInstanceValid(memTex))
            return memTex;

        string diskPath = GetDiskPath(key);
        if (!string.IsNullOrEmpty(diskPath) && File.Exists(diskPath))
        {
            var img = new Image();
            if (img.Load(diskPath) == Error.Ok && !img.IsEmpty())
            {
                var tex = ImageTexture.CreateFromImage(img);
                _memCache[key] = tex;
                return tex;
            }
        }
        return null;
    }

    /// <summary>
    /// Requests a 3D preview thumbnail for <paramref name="entry"/>. If already cached in RAM or on disk,
    /// invokes <paramref name="callback"/> immediately; otherwise enqueues (optionally at high priority).
    /// </summary>
    public void RequestThumbnail(EnvironmentModelEntry entry, Action<ImageTexture> callback, bool highPriority = true)
    {
        if (entry == null || callback == null || string.IsNullOrEmpty(entry.VmdlRelativePath)) return;

        var cached = TryGetCachedThumbnail(entry);
        if (cached != null)
        {
            callback(cached);
            return;
        }

        string key = GetCacheKey(entry);
        if (_failedKeys.Contains(key))
        {
            callback(null);
            return;
        }

        if (_inFlightKey != null && string.Equals(_inFlightKey, key, StringComparison.OrdinalIgnoreCase))
        {
            _inFlightCallbacks.Add(callback);
            return;
        }

        if (_queuedByKey.TryGetValue(key, out var existingNode))
        {
            existingNode.Value.Callback = callback;
            if (highPriority && existingNode != _queue.First)
            {
                _queue.Remove(existingNode);
                _queue.AddFirst(existingNode);
            }
            if (!_busy && !_paused && IsInsideTree())
            {
                _ = ProcessQueueAsync();
            }
            return;
        }

        var job = new ThumbJob
        {
            Entry = entry,
            DiskCachePath = GetDiskPath(key),
            Callback = callback
        };
        var node = highPriority ? _queue.AddFirst(job) : _queue.AddLast(job);
        _queuedByKey[key] = node;

        if (!_busy && !_paused && IsInsideTree())
        {
            _ = ProcessQueueAsync();
        }
    }

    /// <summary>
    /// Synchronously renders a single environment model thumbnail on demand (used by headless verification tests).
    /// </summary>
    public async Task<ImageTexture> RenderSingleNowAsync(Package package, EnvironmentModelEntry entry)
    {
        if (package != null) _package = package;
        if (entry == null || _package == null) return null;
        if (string.IsNullOrEmpty(_cacheDir))
        {
            _cacheDir = ProjectSettings.GlobalizePath("user://cache/env_thumbs_v1");
            try { Directory.CreateDirectory(_cacheDir); } catch { }
        }
        SetupViewport();
        string key = GetCacheKey(entry);
        var tex = await RenderEntryAsync(entry, GetDiskPath(key));
        if (tex != null) _memCache[key] = tex;
        return tex;
    }

    private void SetupViewport()
    {
        if (_viewport != null && GodotObject.IsInstanceValid(_viewport)) return;

        _viewport = new SubViewport
        {
            Size = new Vector2I(ThumbWidth, ThumbHeight),
            OwnWorld3D = true,
            World3D = new World3D(),
            TransparentBg = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            Msaa3D = Viewport.Msaa.Msaa2X
        };
        AddChild(_viewport);

        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.ClearColor,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.75f, 0.78f, 0.82f),
            AmbientLightEnergy = 1.0f
        };
        _viewport.AddChild(new WorldEnvironment { Environment = env });

        _camera = new Camera3D
        {
            Projection = Camera3D.ProjectionType.Perspective,
            Fov = 36.0f,
            Near = 0.01f,
            Far = 500.0f,
            Current = true
        };
        _viewport.AddChild(_camera);

        _stageRoot = new Node3D { Name = "EnvThumbStageRoot" };
        _viewport.AddChild(_stageRoot);

        // Unshaded studio-lit shaders avoid Forward+ Descriptor Set 3 issues in headless/offscreen SubViewports.
        _litTexShader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode unshaded, cull_disabled;
uniform sampler2D albedo_tex : source_color, hint_default_white;
uniform vec4 tint_color : source_color = vec4(1.0, 1.0, 1.0, 1.0);
void fragment() {
    vec4 tex = texture(albedo_tex, UV);
    vec3 n = normalize(NORMAL);
    float key = clamp(dot(n, normalize(vec3(0.45, 0.70, 0.55))) * 0.52 + 0.56, 0.34, 1.12);
    float rim = pow(1.0 - abs(dot(n, vec3(0.0, 0.0, 1.0))), 2.2) * 0.14;
    ALBEDO = tex.rgb * tint_color.rgb * key + vec3(0.14, 0.16, 0.18) * rim;
}
"
        };

        _litClayShader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode unshaded, cull_disabled;
uniform vec4 base_color : source_color = vec4(0.76, 0.80, 0.78, 1.0);
void fragment() {
    vec3 n = normalize(NORMAL);
    float key = clamp(dot(n, normalize(vec3(0.45, 0.70, 0.55))) * 0.52 + 0.52, 0.28, 1.08);
    float rim = pow(1.0 - abs(dot(n, vec3(0.0, 0.0, 1.0))), 2.2) * 0.16;
    ALBEDO = base_color.rgb * key + vec3(0.14, 0.16, 0.18) * rim;
}
"
        };
    }

    private async Task ProcessQueueAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            SetupViewport();
            while (_queue.Count > 0 && !_paused && GodotObject.IsInstanceValid(this) && IsInsideTree())
            {
                var first = _queue.First;
                if (first == null) break;
                var job = first.Value;
                _queue.RemoveFirst();
                string key = GetCacheKey(job.Entry);
                _queuedByKey.Remove(key);

                var cached = TryGetCachedThumbnail(job.Entry);
                if (cached != null)
                {
                    job.Callback?.Invoke(cached);
                    continue;
                }

                _inFlightKey = key;
                _inFlightCallbacks.Clear();
                if (job.Callback != null)
                    _inFlightCallbacks.Add(job.Callback);

                var tex = await RenderEntryAsync(job.Entry, job.DiskCachePath);
                var callbacks = _inFlightCallbacks.ToArray();
                _inFlightKey = null;
                _inFlightCallbacks.Clear();

                if (tex != null)
                {
                    _memCache[key] = tex;
                }
                else
                {
                    _failedKeys.Add(key);
                }

                foreach (var cb in callbacks)
                {
                    cb?.Invoke(tex);
                }
            }
        }
        finally
        {
            _busy = false;
            if (!_paused && _queue.Count > 0 && GodotObject.IsInstanceValid(this) && IsInsideTree())
            {
                _ = ProcessQueueAsync();
            }
        }
    }

    private async Task<ImageTexture> RenderEntryAsync(EnvironmentModelEntry entry, string diskPath)
    {
        if (_package == null || entry == null || !GodotObject.IsInstanceValid(_viewport))
            return null;

        string vmdlPath = entry.VmdlRelativePath;
        Package pkg = _package;

        ExtractedThumbModel extracted = null;
        try
        {
            extracted = await Task.Run(() => ExtractModelGeometryAndMaterials(pkg, vmdlPath));
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[EnvironmentThumbnailService] Extraction failed for '{vmdlPath}': {ex.Message}");
            return null;
        }

        if (extracted?.GlbBytes == null || extracted.GlbBytes.Length == 0)
            return null;
        if (!GodotObject.IsInstanceValid(this) || !GodotObject.IsInstanceValid(_stageRoot))
            return null;

        Node3D modelScene = null;
        try
        {
            var gltfDoc = new GltfDocument();
            var gltfState = new GltfState();
            if (gltfDoc.AppendFromBuffer(extracted.GlbBytes, "", gltfState) != Error.Ok)
                return null;

            modelScene = gltfDoc.GenerateScene(gltfState) as Node3D;
            if (modelScene == null) return null;

            // Clear any leftover children from previous snapshot
            foreach (Node ch in _stageRoot.GetChildren())
            {
                _stageRoot.RemoveChild(ch);
                ch.QueueFree();
            }

            ApplyLightweightMaterials(modelScene, pkg, extracted);
            _stageRoot.AddChild(modelScene);

            var bounds = ComputeWorldAabb(modelScene);
            if (!bounds.HasValue || bounds.Value.Size.LengthSquared() < 1e-6f)
            {
                return null;
            }

            Aabb aabb = bounds.Value;
            Vector3 center = aabb.Position + aabb.Size * 0.5f;
            float radius = MathF.Max(aabb.Size.Length() * 0.5f, 0.05f);
            float fovRad = Mathf.DegToRad(_camera.Fov);
            float dist = (radius / MathF.Sin(fovRad * 0.5f)) * 1.12f;

            // Clean 3/4 isometric studio view slightly above horizon
            Vector3 viewDir = new Vector3(0.58f, 0.34f, 0.74f).Normalized();
            _camera.Near = MathF.Max(0.005f, dist * 0.02f);
            _camera.Far = MathF.Max(50.0f, dist * 8.0f);
            _camera.Position = center + viewDir * dist;
            _camera.LookAt(center, Vector3.Up);

            _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            if (!GodotObject.IsInstanceValid(this) || !GodotObject.IsInstanceValid(_viewport))
                return null;

            var img = _viewport.GetTexture()?.GetImage();
            if (img == null || img.IsEmpty())
                return null;

            if (!string.IsNullOrEmpty(diskPath))
            {
                try { img.SavePng(diskPath); } catch { /* non-fatal cache write failure */ }
            }

            return ImageTexture.CreateFromImage(img);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[EnvironmentThumbnailService] Render failed for '{vmdlPath}': {ex.Message}");
            return null;
        }
        finally
        {
            if (modelScene != null && GodotObject.IsInstanceValid(modelScene))
            {
                modelScene.GetParent()?.RemoveChild(modelScene);
                modelScene.QueueFree();
            }
        }
    }

    private static ExtractedThumbModel ExtractModelGeometryAndMaterials(Package pkg, string vmdlPath)
    {
        if (pkg == null || string.IsNullOrWhiteSpace(vmdlPath)) return null;
        string norm = vmdlPath.Replace('\\', '/').TrimStart('/');
        var vpkEntry = pkg.FindEntry(norm);
        if (vpkEntry == null) return null;

        byte[] data;
        lock (pkg)
        {
            pkg.ReadEntry(vpkEntry, out data);
        }
        if (data == null || data.Length == 0) return null;

        using var res = new ValveResourceFormat.Resource { FileName = norm };
        using var ms = new MemoryStream(data, writable: false);
        res.Read(ms);

        var output = new ExtractedThumbModel();
        if (res.DataBlock is Model model)
        {
            foreach (var (mesh, _, meshName, _) in model.GetEmbeddedMeshes())
            {
                CollectMeshMaterials(mesh, meshName, output);
            }
            foreach (var (_, refMeshPath, _) in model.GetReferenceMeshNamesAndLoD())
            {
                if (string.IsNullOrWhiteSpace(refMeshPath)) continue;
                string refNorm = refMeshPath.Replace('\\', '/').TrimStart('/');
                if (!refNorm.EndsWith("_c", StringComparison.OrdinalIgnoreCase)) refNorm += "_c";
                var refEntry = pkg.FindEntry(refNorm);
                if (refEntry == null) continue;
                try
                {
                    byte[] refData;
                    lock (pkg)
                    {
                        pkg.ReadEntry(refEntry, out refData);
                    }
                    using var refRes = new ValveResourceFormat.Resource { FileName = refNorm };
                    using var refMs = new MemoryStream(refData, writable: false);
                    refRes.Read(refMs);
                    if (refRes.DataBlock is ValveResourceFormat.ResourceTypes.Mesh refMesh)
                    {
                        CollectMeshMaterials(refMesh, Path.GetFileNameWithoutExtension(refNorm), output);
                    }
                }
                catch { /* ignore individual ref mesh read errors */ }
            }
        }

        string tempGlb = Path.Combine(Path.GetTempPath(), $"envthumb_{Guid.NewGuid():N}.glb");
        try
        {
            lock (pkg)
            {
                var fileLoader = new GameFileLoader(pkg, vpkEntry.DirectoryName);
                var exporter = new GltfModelExporter(fileLoader)
                {
                    ExportAnimations = false,
                    AdaptTextures = false,
                    ExportMaterials = false,
                    ExportExtras = false
                };
                exporter.Export(res, tempGlb);
            }
            if (File.Exists(tempGlb))
                output.GlbBytes = File.ReadAllBytes(tempGlb);
        }
        finally
        {
            try { if (File.Exists(tempGlb)) File.Delete(tempGlb); } catch { }
        }

        return output;
    }

    private static void CollectMeshMaterials(ValveResourceFormat.ResourceTypes.Mesh mesh, string meshName, ExtractedThumbModel output)
    {
        if (mesh?.Data == null) return;
        var mats = new List<string>();
        var sceneObjects = mesh.Data.GetArray("m_sceneObjects");
        if (sceneObjects != null)
        {
            foreach (var sceneObj in sceneObjects)
            {
                var drawCalls = sceneObj.GetArray("m_drawCalls");
                if (drawCalls == null) continue;
                for (int d = 0; d < drawCalls.Count; d++)
                {
                    string matPath = drawCalls[d].GetStringProperty("m_material");
                    if (!string.IsNullOrWhiteSpace(matPath))
                    {
                        mats.Add(matPath);
                        if (!output.FallbackMaterials.Contains(matPath))
                            output.FallbackMaterials.Add(matPath);
                    }
                }
            }
        }
        if (!string.IsNullOrWhiteSpace(meshName) && mats.Count > 0)
            output.MeshMaterialMap[meshName] = mats;
    }

    private void ApplyLightweightMaterials(Node root, Package pkg, ExtractedThumbModel extracted)
    {
        if (root is MeshInstance3D mi && mi.Mesh != null)
        {
            // Strictly isolate from GPU Texture Painter CameraBrush layer (bit 20)
            mi.Layers &= ~(1u << 20);

            string mName = mi.Name.ToString();
            List<string> matPaths = null;
            if (!extracted.MeshMaterialMap.TryGetValue(mName, out matPaths))
            {
                foreach (var kv in extracted.MeshMaterialMap)
                {
                    if (mName.Contains(kv.Key, StringComparison.OrdinalIgnoreCase) ||
                        kv.Key.Contains(mName, StringComparison.OrdinalIgnoreCase))
                    {
                        matPaths = kv.Value;
                        break;
                    }
                }
            }
            matPaths ??= extracted.FallbackMaterials;

            int surfCount = mi.Mesh.GetSurfaceCount();
            for (int s = 0; s < surfCount; s++)
            {
                string vmat = (matPaths != null && s < matPaths.Count)
                    ? matPaths[s]
                    : (matPaths != null && matPaths.Count > 0 ? matPaths[0] : null);

                var tex = ResolveThumbnailAlbedoTexture(pkg, vmat);
                if (tex != null)
                {
                    var sm = new ShaderMaterial { Shader = _litTexShader };
                    sm.SetShaderParameter("albedo_tex", tex);
                    mi.SetSurfaceOverrideMaterial(s, sm);
                }
                else
                {
                    var clay = new ShaderMaterial { Shader = _litClayShader };
                    clay.SetShaderParameter("base_color", new Color(0.76f, 0.80f, 0.78f, 1.0f));
                    mi.SetSurfaceOverrideMaterial(s, clay);
                }
            }
        }

        foreach (Node ch in root.GetChildren())
            ApplyLightweightMaterials(ch, pkg, extracted);
    }

    private ImageTexture ResolveThumbnailAlbedoTexture(Package pkg, string vmatPath)
    {
        if (pkg == null || string.IsNullOrWhiteSpace(vmatPath)) return null;
        string normVmat = vmatPath.Replace('\\', '/').TrimStart('/');
        if (!normVmat.EndsWith("_c", StringComparison.OrdinalIgnoreCase)) normVmat += "_c";

        if (_albedoTexCache.TryGetValue(normVmat, out var cached))
            return GodotObject.IsInstanceValid(cached) ? cached : null;

        var entry = pkg.FindEntry(normVmat);
        if (entry == null)
        {
            _albedoTexCache[normVmat] = null;
            return null;
        }

        try
        {
            byte[] data;
            lock (pkg)
            {
                pkg.ReadEntry(entry, out data);
            }
            using var res = new ValveResourceFormat.Resource { FileName = normVmat };
            using var ms = new MemoryStream(data, writable: false);
            res.Read(ms);
            if (res.DataBlock is VrfMaterial vmat)
            {
                string[] paramCandidates =
                {
                    "g_tColor", "g_tColorA", "g_tColor1", "g_tBaseColor", "g_tDiffuse", "g_tAlbedo"
                };
                string texPath = null;
                foreach (string p in paramCandidates)
                {
                    if (vmat.TextureParams != null && vmat.TextureParams.TryGetValue(p, out string val) && !string.IsNullOrWhiteSpace(val))
                    {
                        texPath = val;
                        break;
                    }
                }
                if (string.IsNullOrWhiteSpace(texPath) && vmat.TextureParams != null)
                {
                    foreach (var kv in vmat.TextureParams)
                    {
                        if (kv.Key.Contains("Color", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
                        {
                            texPath = kv.Value;
                            break;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(texPath) && !Source2MaterialHelper.IsEngineDummyOrPlaceholderTexture(texPath))
                {
                    var tex = Source2TextureLoader.ExtractVtexToGodot(pkg, texPath, maxDimension: 256, forceOpaque: true);
                    _albedoTexCache[normVmat] = tex;
                    return tex;
                }
            }
        }
        catch { /* fallback to clay */ }

        _albedoTexCache[normVmat] = null;
        return null;
    }

    private static Aabb? ComputeWorldAabb(Node root)
    {
        Aabb? acc = null;
        void Walk(Node n, Transform3D parentXf)
        {
            Transform3D curXf = n is Node3D n3 ? parentXf * n3.Transform : parentXf;
            if (n is MeshInstance3D mi && mi.Mesh != null)
            {
                Aabb local = mi.Mesh.GetAabb();
                Vector3 p = local.Position;
                Vector3 s = local.Size;
                for (int corner = 0; corner < 8; corner++)
                {
                    var pt = curXf * new Vector3(
                        p.X + ((corner & 1) != 0 ? s.X : 0f),
                        p.Y + ((corner & 2) != 0 ? s.Y : 0f),
                        p.Z + ((corner & 4) != 0 ? s.Z : 0f));
                    acc = acc.HasValue ? acc.Value.Expand(pt) : new Aabb(pt, Vector3.Zero);
                }
            }
            foreach (Node ch in n.GetChildren())
                Walk(ch, curXf);
        }
        Walk(root, Transform3D.Identity);
        return acc;
    }

    private static string GetCacheKey(EnvironmentModelEntry entry)
    {
        return $"{entry.VmdlRelativePath.ToLowerInvariant()}_{entry.VpkCrc:X8}";
    }

    private string GetDiskPath(string cacheKey)
    {
        if (string.IsNullOrEmpty(_cacheDir)) return null;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey));
        string hex = Convert.ToHexString(hash)[..16].ToLowerInvariant();
        return Path.Combine(_cacheDir, $"{hex}.png");
    }
}

