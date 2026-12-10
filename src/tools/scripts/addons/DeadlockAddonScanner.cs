using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Godot;
using ValvePak;
using DeadlockPlayground.Catalog;

namespace DeadlockPlayground.Addons
{
    public enum AddonModType
    {
        Vanilla,
        FullModel,
        TextureOnly,
        AnimationOnly,
        ParticleOnly,
        Mixed,
        Unknown
    }

    public class AddonModInfo
    {
        public string FilePath { get; set; } = "";
        public string FileName { get; set; } = "";
        public bool IsStandardPakFormat { get; set; } = true;
        public AddonModType ModType { get; set; } = AddonModType.Unknown;
        public string DetectedHeroCodename { get; set; } = "";
        public string DetectedHeroDisplayName { get; set; } = "";
        public string DisplayTitle { get; set; } = "";

        public List<string> ModelEntries { get; } = new();
        public List<string> MaterialEntries { get; } = new();
        public List<string> TextureEntries { get; } = new();
        public List<string> AnimationEntries { get; } = new();
        public List<string> ParticleEntries { get; } = new();
        public List<string> AllEntries { get; } = new();

        public override string ToString() => DisplayTitle;
    }

    /// <summary>
    /// Scans game/citadel/addons for user-installed *_dir.vpk files, inspects package entries,
    /// and classifies them into Full Model Replacement Mods or Texture-Only Mods.
    /// </summary>
    public static class DeadlockAddonScanner
    {
        private static readonly Regex HeroPathRegex = new(
            @"heroes(?:_staging|_wip)?/([^/]+)/",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );

        private static readonly Regex DataChunkVpkRegex = new(
            @"_\d{3}\.vpk$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );

        /// <summary>
        /// Scans the specified addons directory (including subfolders and non-standard single-file .vpk archives)
        /// and inspects their contents.
        /// </summary>
        public static List<AddonModInfo> ScanAddons(string addonsDirectory)
        {
            var results = new List<AddonModInfo>();

            if (string.IsNullOrWhiteSpace(addonsDirectory) || !Directory.Exists(addonsDirectory))
            {
                return results;
            }

            try
            {
                string rootFull = Path.GetFullPath(addonsDirectory).TrimEnd('\\', '/');
                var vpkFiles = Directory.GetFiles(addonsDirectory, "*.vpk", SearchOption.AllDirectories)
                    .Where(f => !DataChunkVpkRegex.IsMatch(Path.GetFileName(f)))
                    .ToArray();
                Array.Sort(vpkFiles, StringComparer.OrdinalIgnoreCase);

                foreach (var filePath in vpkFiles)
                {
                    try
                    {
                        var info = InspectAddonPackage(filePath);
                        if (info != null)
                        {
                            string fileDir = Path.GetDirectoryName(Path.GetFullPath(filePath))?.TrimEnd('\\', '/') ?? "";
                            bool isTopLevel = string.Equals(fileDir, rootFull, StringComparison.OrdinalIgnoreCase);
                            bool isDirVpk = info.FileName.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase);
                            info.IsStandardPakFormat = isTopLevel && isDirVpk;
                            results.Add(info);
                        }
                    }
                    catch (Exception ex)
                    {
                        GD.PrintErr($"[AddonScanner] Error inspecting '{Path.GetFileName(filePath)}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[AddonScanner] Failed to enumerate addons in '{addonsDirectory}': {ex.Message}");
            }

            return results;
        }

        /// <summary>
        /// Opens a single VPK package and classifies it based on embedded files.
        /// </summary>
        public static AddonModInfo InspectAddonPackage(string vpkPath)
        {
            if (!File.Exists(vpkPath)) return null;

            string fileName = Path.GetFileName(vpkPath);
            var modInfo = new AddonModInfo
            {
                FilePath = vpkPath,
                FileName = fileName
            };

            using var package = new Package();
            FileStream vpkStream = null;
            try
            {
                vpkStream = new FileStream(vpkPath, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                package.SetFileName(vpkPath);
                package.Read(vpkStream);
                vpkStream = null; // Owned and disposed by package.Dispose()
            }
            finally
            {
                vpkStream?.Dispose();
            }

            var heroFrequency = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            void RegisterHeroCandidate(string path)
            {
                var match = HeroPathRegex.Match(path.Replace('\\', '/'));
                if (match.Success)
                {
                    string candidate = match.Groups[1].Value.ToLowerInvariant();
                    heroFrequency[candidate] = heroFrequency.GetValueOrDefault(candidate, 0) + 1;
                }
            }

            foreach (var typeList in package.Entries.Values)
            {
                foreach (var entry in typeList)
                {
                    string dir = string.IsNullOrEmpty(entry.DirectoryName) ? "" : entry.DirectoryName.Trim('/');
                    string fullPath = string.IsNullOrEmpty(dir)
                        ? $"{entry.FileName}.{entry.TypeName}"
                        : $"{dir}/{entry.FileName}.{entry.TypeName}";
                    modInfo.AllEntries.Add(fullPath);

                    string lower = fullPath.Replace('\\', '/').ToLowerInvariant();

                    RegisterHeroCandidate(lower);

                    if (lower.EndsWith(".vmdl_c") || lower.EndsWith(".vmdl"))
                    {
                        // Exclude collision/ragdoll/physics models that cannot be rendered as character meshes
                        if (!lower.Contains("_physics") && !lower.Contains("_agdoll") && !lower.Contains("_hitbox"))
                        {
                            modInfo.ModelEntries.Add(fullPath);
                        }
                    }
                    else if (lower.EndsWith(".vmat_c") || lower.EndsWith(".vmat"))
                    {
                        modInfo.MaterialEntries.Add(fullPath);
                    }
                    else if (lower.EndsWith(".vtex_c") || lower.EndsWith(".vtex"))
                    {
                        modInfo.TextureEntries.Add(fullPath);
                    }
                    else if (lower.EndsWith(".vnmclip_c") || lower.EndsWith(".vnmclip") ||
                             lower.EndsWith(".vanim_c") || lower.EndsWith(".vanim") ||
                             lower.EndsWith(".vagrp_c") || lower.EndsWith(".vagrp") ||
                             lower.EndsWith(".vnmgraph_c") || lower.EndsWith(".vnmgraph"))
                    {
                        modInfo.AnimationEntries.Add(fullPath);
                    }
                    else if (lower.EndsWith(".vpcf_c") || lower.EndsWith(".vpcf"))
                    {
                        modInfo.ParticleEntries.Add(fullPath);
                    }
                }
            }

            // Exclude packages that do not contain models, materials, textures, animations or particles
            if (modInfo.ModelEntries.Count == 0 &&
                modInfo.TextureEntries.Count == 0 &&
                modInfo.MaterialEntries.Count == 0 &&
                modInfo.AnimationEntries.Count == 0 &&
                modInfo.ParticleEntries.Count == 0)
            {
                GD.Print($"[AddonScanner] Skipping '{fileName}': does not contain models, materials, textures, animations or particles.");
                return null;
            }

            // Fallback hero detection: if regex didn't find heroes/ in paths, scan against catalog codenames and aliases
            if (heroFrequency.Count == 0)
            {
                var candidateAliases = new[]
                {
                    "kali", "viper", "bull", "abrams", "spectre", "geist", "sumo", "dynamo",
                    "werewolf_wolf", "werewolf", "tengu", "ivy", "engineer", "mcginnis",
                    "gigawatt", "seven", "hornet", "vindicta", "inferno", "infernus",
                    "astro", "holliday", "fencer", "apollo", "nano", "calico", "digger"
                };

                foreach (var alias in candidateAliases)
                {
                    int matches = modInfo.AllEntries.Count(e => e.IndexOf(alias, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (matches > 0)
                    {
                        heroFrequency[alias] = matches;
                    }
                }
                foreach (var hero in DeadlockHeroCatalog.Entries)
                {
                    string code = hero.InternalCodename.ToLowerInvariant();
                    int matches = modInfo.AllEntries.Count(e => e.IndexOf(code, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (matches > 0)
                    {
                        heroFrequency[code] = matches;
                    }
                }
            }

            // Resolve target hero from highest frequency candidate and parse into real game display name (e.g. hornet_v3 -> Vindicta)
            if (heroFrequency.Count > 0)
            {
                string bestCandidate = heroFrequency.OrderByDescending(kvp => kvp.Value).First().Key;
                var catalogEntry = DeadlockHeroCatalog.ResolveHero(bestCandidate);

                if (catalogEntry != null)
                {
                    modInfo.DetectedHeroCodename = catalogEntry.InternalCodename;
                    modInfo.DetectedHeroDisplayName = catalogEntry.DisplayName;
                }
                else
                {
                    modInfo.DetectedHeroCodename = bestCandidate;
                    modInfo.DetectedHeroDisplayName = Capitalize(bestCandidate);
                }
            }
            else
            {
                // Detect environment / gameplay prop mods (e.g. models/props_gameplay/idol_urn/idol_urn.vmdl_c)
                string envModel = modInfo.ModelEntries.FirstOrDefault(DeadlockEnvironmentCatalog.IsEnvironmentVmdlPath);
                if (!string.IsNullOrEmpty(envModel))
                {
                    var envEntry = DeadlockEnvironmentCatalog.CreateAdHocEntry(envModel);
                    modInfo.DetectedHeroCodename = envEntry.StableKey;
                    modInfo.DetectedHeroDisplayName = envEntry.DisplayName;
                }
            }

            // Sort model entries so primary character models precede accessories/weapons
            if (modInfo.ModelEntries.Count > 1)
            {
                modInfo.ModelEntries.Sort((a, b) =>
                {
                    int Score(string path)
                    {
                        string fn = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
                        if (fn.Contains("_weapon") || fn.Contains("weapon_") || fn.Contains("_gun") || fn.Contains("_prop")) return 100;
                        if (fn.Contains("_cloth") || fn.Contains("_armor") || fn.Contains("_attachment")) return 50;
                        if (!string.IsNullOrEmpty(modInfo.DetectedHeroCodename) && fn.Equals(modInfo.DetectedHeroCodename, StringComparison.OrdinalIgnoreCase)) return -10;
                        return 0;
                    }
                    return Score(a).CompareTo(Score(b));
                });
            }

            // Classify mod type:
            // 1. If it contains .vmdl_c -> Full Model Replacement Mod
            // 2. Otherwise inspect non-model asset categories (Textures/Materials, Animations, Particles)
            bool hasTextures = modInfo.TextureEntries.Count > 0 || modInfo.MaterialEntries.Count > 0;
            bool hasAnimations = modInfo.AnimationEntries.Count > 0;
            bool hasParticles = modInfo.ParticleEntries.Count > 0;

            if (modInfo.ModelEntries.Count > 0)
            {
                modInfo.ModType = AddonModType.FullModel;
            }
            else
            {
                int activeCategories = (hasTextures ? 1 : 0) + (hasAnimations ? 1 : 0) + (hasParticles ? 1 : 0);
                if (activeCategories > 1)
                {
                    modInfo.ModType = AddonModType.Mixed;
                }
                else if (hasTextures)
                {
                    modInfo.ModType = AddonModType.TextureOnly;
                }
                else if (hasAnimations)
                {
                    modInfo.ModType = AddonModType.AnimationOnly;
                }
                else if (hasParticles)
                {
                    modInfo.ModType = AddonModType.ParticleOnly;
                }
                else
                {
                    modInfo.ModType = AddonModType.Unknown;
                }
            }

            // Format readable DisplayTitle: "Vindicta Model" / "Vindicta Animation Mod"
            string heroName = !string.IsNullOrEmpty(modInfo.DetectedHeroDisplayName)
                ? modInfo.DetectedHeroDisplayName
                : "Custom Character";

            string typeTag = modInfo.ModType switch
            {
                AddonModType.FullModel => $"{heroName} Model",
                AddonModType.TextureOnly => $"{heroName} Texture Mod",
                AddonModType.AnimationOnly => $"{heroName} Animation Mod",
                AddonModType.ParticleOnly => $"{heroName} VFX Mod",
                AddonModType.Mixed => $"{heroName} Mixed Mod",
                _ => $"{heroName} Mod"
            };

            modInfo.DisplayTitle = typeTag;

            return modInfo;
        }

        private static string Capitalize(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            return char.ToUpperInvariant(text[0]) + (text.Length > 1 ? text.Substring(1) : "");
        }
    }
}
