using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Godot;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockPlayground.Materials;

/// <summary>
/// Extracts compiled Source 2 Panorama Vector Graphics (<c>.vsvg_c</c>) from <c>pak01_dir.vpk</c>
/// and rasterizes them into crisp high-DPI Godot <see cref="ImageTexture"/> icons.
/// </summary>
public static class Source2VsvgLoader
{
    private static readonly Dictionary<string, ImageTexture> _cache = new(StringComparer.OrdinalIgnoreCase);

    public static void ClearCache() => _cache.Clear();

    /// <summary>
    /// Extracts the raw UTF-8 <c>&lt;svg&gt;...&lt;/svg&gt;</c> payload from a compiled <c>.vsvg_c</c> VPK entry.
    /// </summary>
    public static byte[] ExtractSvgBytes(Package package, string internalPath)
    {
        if (package == null || string.IsNullOrWhiteSpace(internalPath))
            return null;

        string normalized = internalPath.Replace('\\', '/').TrimStart('/');
        var entry = package.FindEntry(normalized);
        if (entry == null && !normalized.EndsWith("_c", StringComparison.OrdinalIgnoreCase))
            entry = package.FindEntry(normalized + "_c");
        if (entry == null)
            return null;

        byte[] rawBytes;
        try
        {
            package.ReadEntry(entry, out rawBytes);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Source2VsvgLoader] Failed to read VPK entry '{normalized}': {ex.Message}");
            return null;
        }

        if (rawBytes == null || rawBytes.Length == 0)
            return null;

        // 1. Primary path: parse through ValveResourceFormat's Panorama DataBlock
        try
        {
            using var res = new ValveResourceFormat.Resource { FileName = normalized };
            using var ms = new MemoryStream(rawBytes, writable: false);
            res.Read(ms);
            if (res.DataBlock is Panorama panorama && panorama.Data != null && panorama.Data.Length > 0)
            {
                var sliced = SliceSvgXml(panorama.Data);
                if (sliced != null && sliced.Length > 0)
                    return sliced;
            }
        }
        catch
        {
            // Fall through to direct XML slice on raw compiled bytes
        }

        // 2. Fallback: slice <svg ...>...</svg> directly out of the compiled buffer
        return SliceSvgXml(rawBytes);
    }

    /// <summary>
    /// Loads and rasterizes a compiled <c>.vsvg_c</c> from <paramref name="package"/> into a cached <see cref="ImageTexture"/>.
    /// </summary>
    public static ImageTexture LoadVsvgTexture(
        Package package,
        string internalPath,
        float scale = 4.0f,
        string fallbackLocalIconResPath = null)
    {
        if (string.IsNullOrWhiteSpace(internalPath))
            return LoadLocalFallback(fallbackLocalIconResPath, scale);

        string normalized = internalPath.Replace('\\', '/').TrimStart('/');
        string cacheKey = $"{normalized}@{scale:F2}";
        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            if (GodotObject.IsInstanceValid(cached))
                return cached;
            _cache.Remove(cacheKey);
        }

        byte[] svgBytes = ExtractSvgBytes(package, normalized);
        if (svgBytes != null && svgBytes.Length > 0)
        {
            try
            {
                var img = new Image();
                Error err = img.LoadSvgFromBuffer(svgBytes, MathF.Max(1.0f, scale));
                if (err == Error.Ok && !img.IsEmpty())
                {
                    var tex = ImageTexture.CreateFromImage(img);
                    tex.ResourceName = normalized;
                    _cache[cacheKey] = tex;
                    return tex;
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[Source2VsvgLoader] Failed to rasterize SVG '{normalized}': {ex.Message}");
            }
        }

        return LoadLocalFallback(fallbackLocalIconResPath, scale);
    }

    private static byte[] SliceSvgXml(byte[] data)
    {
        if (data == null || data.Length < 10) return null;
        string text = Encoding.UTF8.GetString(data);
        int start = text.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        int end = text.IndexOf("</svg>", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0) return null;
        string xml = text.Substring(start, (end + 6) - start);
        return Encoding.UTF8.GetBytes(xml);
    }

    private static ImageTexture LoadLocalFallback(string resPath, float scale)
    {
        if (string.IsNullOrWhiteSpace(resPath)) return null;
        string key = $"local::{resPath}@{scale:F2}";
        if (_cache.TryGetValue(key, out var cached) && GodotObject.IsInstanceValid(cached))
            return cached;

        try
        {
            if (resPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) && Godot.FileAccess.FileExists(resPath))
            {
                byte[] bytes = Godot.FileAccess.GetFileAsBytes(resPath);
                if (bytes != null && bytes.Length > 0)
                {
                    var img = new Image();
                    if (img.LoadSvgFromBuffer(bytes, MathF.Max(1.0f, scale)) == Error.Ok && !img.IsEmpty())
                    {
                        var tex = ImageTexture.CreateFromImage(img);
                        _cache[key] = tex;
                        return tex;
                    }
                }
            }
        }
        catch { /* ignore fallback errors */ }

        return null;
    }
}

