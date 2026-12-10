using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ValvePak;

namespace DeadlockPlayground.Catalog;

public enum EnvironmentModelCategory
{
    ObjectivesAndShops,
    CratesAndBreakables,
    PowerupsAndCollectibles,
    InteractiveAndHideout,
    NpcsAndStructures,
    WorldProps
}

public sealed class EnvironmentModelEntry
{
    public string StableKey { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string VmdlRelativePath { get; init; } = "";
    public string FileName { get; init; } = "";
    public string FolderGroup { get; init; } = "";
    public string TopFolder { get; init; } = "";
    public EnvironmentModelCategory Category { get; init; } = EnvironmentModelCategory.WorldProps;
    public bool IsBreakablePiece { get; init; }
    public bool IsCuratedGameplay { get; init; }
    public uint VpkCrc { get; init; }
}

/// <summary>
/// Dynamically scans <c>pak01_dir.vpk</c> for modifiable in-game environment, gameplay, hideout,
/// NPC/structure, and world prop <c>.vmdl_c</c> models, organizing them into clean categories
/// while filtering out auxiliary triggers, test meshes, and shatter fragments by default.
/// </summary>
public static class DeadlockEnvironmentCatalog
{
    public const string KeyPrefix = "env__";
    public const string EnvironmentIconVsvgPath = "panorama/images/main_menu/icons/menu_practice.vsvg_c";

    private static string _cachedPkgSignature = "";
    private static List<EnvironmentModelEntry> _cachedEntries = new();
    private static Dictionary<string, EnvironmentModelEntry> _byStableKey = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, EnvironmentModelEntry> _byNormalizedPath = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> CuratedDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["models/props_gameplay/idol_urn/idol_urn.vmdl_c"] = "Soul Urn",
        ["models/props_gameplay/shop/shop_01.vmdl_c"] = "Curiosity Shop (01)",
        ["models/props_gameplay/shop/shop_02.vmdl_c"] = "Curiosity Shop (02)",
        ["models/props_gameplay/shop/open_sign_01.vmdl_c"] = "Shop Open Sign",
        ["models/props_gameplay/gun_shop/gun_shop.vmdl_c"] = "Gun Shop",
        ["models/props_gameplay/sinners_sacrifice_vault/sinners_sacrifice.vmdl_c"] = "Sinner's Sacrifice Vault",
        ["models/props_gameplay/neutral_vault/neutral_vault.vmdl_c"] = "Neutral Vault",
        ["models/props_gameplay/neutral_vault/neutral_vault_breakable.vmdl_c"] = "Neutral Vault (Breakable)",
        ["models/props_gameplay/soul_container/soul_container.vmdl_c"] = "Soul Container",
        ["models/props_gameplay/basketball/basketball.vmdl_c"] = "Basketball",
        ["models/props_gameplay/rejuv/rejuv.vmdl_c"] = "Rejuvenator",
        ["models/props_gameplay/rejuv/rejuv_crystal.vmdl_c"] = "Rejuvenator Crystal",
        ["models/props_gameplay/rejuv/rejuv_crystal_damaged.vmdl_c"] = "Rejuvenator Crystal (Damaged)",
        ["models/props_gameplay/base_core.vmdl_c"] = "Base Core",
        ["models/props_gameplay/gold_crate.vmdl_c"] = "Golden Crate",
        ["models/props_gameplay/payload/payload.vmdl_c"] = "Payload",
        ["models/props_gameplay/mid_floor_hatch/mid_floor_hatch.vmdl_c"] = "Midboss Floor Hatch",
        ["models/props_gameplay/mystical_piano/mystical_piano.vmdl_c"] = "Mystical Piano",
        ["models/props_gameplay/bridge_troll/bridge_troll.vmdl_c"] = "Bridge Troll",
        ["models/props_gameplay/coin/gold_coin.vmdl_c"] = "Gold Coin",
        ["models/props_gameplay/ammo_stand/ammo_stand.vmdl_c"] = "Ammo Stand",
        ["models/props_gameplay/explosive_trap/explosive_trap.vmdl_c"] = "Explosive Trap",
        ["models/props_gameplay/laser_mine/laser_mine.vmdl_c"] = "Laser Mine",
        ["models/props_gameplay/generator_charger/generator_charger.vmdl_c"] = "Generator Charger",
        ["models/props_gameplay/item_container_breakable/item_container.vmdl_c"] = "Breakable Item Container",
        ["models/props_gameplay/jar_01/jar_01.vmdl_c"] = "Breakable Jar",
        ["models/props_gameplay/vase_large/vase_large.vmdl_c"] = "Large Vase",
        ["models/props_gameplay/sake_barrel_01/sake_barrel_01.vmdl_c"] = "Sake Barrel",
        ["models/props_gameplay/lion_statue_01/lion_statue_01.vmdl_c"] = "Golden Lion Statue (01)",
        ["models/props_gameplay/lion_statue_02/lion_statue_02.vmdl_c"] = "Golden Lion Statue (02)",
        ["models/props_gameplay/wooden_crate_02/wooden_crate_02.vmdl_c"] = "Wooden Crate (02)",
        ["models/props_gameplay/wooden_crate_03/wooden_crate_03.vmdl_c"] = "Wooden Crate (03)",
        ["models/props_gameplay/powerup_cursed_apple/powerup_cursed_apple.vmdl_c"] = "Cursed Apple Powerup",
        ["models/props_gameplay/powerup_cursed_apple/powerup_cursed_apple_rigged.vmdl_c"] = "Cursed Apple Powerup (Rigged)",
        ["models/props_gameplay/powerup_idol/powerup_idol.vmdl_c"] = "Golden Idol Powerup",
        ["models/props_gameplay/powerup_idol/powerup_coffeebagel.vmdl_c"] = "Coffee & Bagel Powerup",
        ["models/props_gameplay/powerup_idol/powerup_deadcoin.vmdl_c"] = "Deadcoin Powerup",
        ["models/items/item_crate.vmdl_c"] = "Item Crate",
        ["models/items/item_crate_tough.vmdl_c"] = "Tough Item Crate",
        ["models/items/crystal_crate.vmdl_c"] = "Crystal Crate",
        ["models/props_gameplay/halloween/halloween_cauldron/halloween_cauldron.vmdl_c"] = "Halloween Cauldron",
    };

    private static readonly HashSet<string> ObjectivesFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "shop", "gun_shop", "idol_urn", "rejuv", "sinners_sacrifice_vault",
        "neutral_vault", "soul_container", "payload", "mid_floor_hatch", "zipline_coils"
    };

    private static readonly HashSet<string> BreakablesFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "item_container_breakable", "wooden_crate_01", "wooden_crate_02", "wooden_crate_03",
        "jar_01", "vase_large", "sake_barrel_01", "lion_statue_01", "lion_statue_02", "scrap_metal"
    };

    private static readonly HashSet<string> PowerupsFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "powerup", "powerup_cursed_apple", "powerup_idol", "powerup_tomes", "coin", "mask", "halloween", "items"
    };

    private static readonly HashSet<string> InteractiveFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "basketball", "mystical_piano", "bridge_troll", "cockroach", "ammo_stand",
        "explosive_trap", "laser_mine", "generator_charger", "br_wall"
    };

    public static string NormalizeVmdlPath(string vmdlPath)
    {
        if (string.IsNullOrWhiteSpace(vmdlPath)) return "";
        string p = vmdlPath.Replace('\\', '/').Trim().TrimStart('/');
        if (p.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase))
            p += "_c";
        else if (!p.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase))
            p += ".vmdl_c";
        return p;
    }

    public static string BuildStableKey(string vmdlPath)
    {
        string norm = NormalizeVmdlPath(vmdlPath).ToLowerInvariant();
        if (norm.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase))
            norm = norm[..^7];
        // Use '~' as lossless, cross-platform filesystem-safe separator (valid in Windows folders & .dpp ZIP entries)
        return KeyPrefix + norm.Replace('/', '~');
    }

    public static bool IsEnvironmentKey(string candidateKey)
    {
        if (string.IsNullOrWhiteSpace(candidateKey)) return false;
        return candidateKey.StartsWith(KeyPrefix, StringComparison.OrdinalIgnoreCase) ||
               candidateKey.StartsWith("env::", StringComparison.OrdinalIgnoreCase);
    }

    public static string ResolveVmdlPathFromStableKey(string stableKey)
    {
        if (!IsEnvironmentKey(stableKey)) return "";
        int prefixLen = stableKey.StartsWith(KeyPrefix, StringComparison.OrdinalIgnoreCase) ? KeyPrefix.Length : 5;
        string body = stableKey.Substring(prefixLen).Replace('~', '/').Replace('\\', '/').TrimStart('/');
        return NormalizeVmdlPath(body);
    }

    /// <summary>
    /// Returns true if a VPK model path represents a non-hero world/environment/gameplay prop.
    /// </summary>
    public static bool IsEnvironmentVmdlPath(string vmdlPath)
    {
        if (string.IsNullOrWhiteSpace(vmdlPath)) return false;
        string p = vmdlPath.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (!p.StartsWith("models/")) return false;
        if (p.StartsWith("models/heroes/") ||
            p.StartsWith("models/heroes_wip/") ||
            p.StartsWith("models/heroes_staging/"))
            return false;
        return true;
    }

    public static string GetCategoryLabel(EnvironmentModelCategory cat) => cat switch
    {
        EnvironmentModelCategory.ObjectivesAndShops => "Objectives & Shops",
        EnvironmentModelCategory.CratesAndBreakables => "Crates & Breakables",
        EnvironmentModelCategory.PowerupsAndCollectibles => "Powerups & Items",
        EnvironmentModelCategory.InteractiveAndHideout => "Hideout & Interactive",
        EnvironmentModelCategory.NpcsAndStructures => "NPCs & Structures",
        _ => "All World Folders"
    };

    /// <summary>
    /// Scans and caches all modifiable environment/world <c>.vmdl_c</c> entries in <paramref name="package"/>.
    /// </summary>
    public static IReadOnlyList<EnvironmentModelEntry> DiscoverFromPackage(Package package)
    {
        if (package == null) return Array.Empty<EnvironmentModelEntry>();

        int entryCount = package.Entries != null && package.Entries.TryGetValue("vmdl_c", out var vmdls)
            ? vmdls.Count
            : 0;
        string sig = $"{package.FileName ?? "pkg"}::{entryCount}";
        if (sig == _cachedPkgSignature && _cachedEntries.Count > 0)
            return _cachedEntries;

        var discovered = new List<EnvironmentModelEntry>(1024);
        var byKey = new Dictionary<string, EnvironmentModelEntry>(StringComparer.OrdinalIgnoreCase);
        var byPath = new Dictionary<string, EnvironmentModelEntry>(StringComparer.OrdinalIgnoreCase);

        if (package.Entries != null && package.Entries.TryGetValue("vmdl_c", out var list))
        {
            foreach (var e in list)
            {
                string dir = (e.DirectoryName ?? "").Replace('\\', '/').Trim('/');
                string fn = e.FileName ?? "";
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fn)) continue;

                string fullPath = $"{dir}/{fn}.vmdl_c";
                string lowerPath = fullPath.ToLowerInvariant();
                string lowerFn = fn.ToLowerInvariant();

                // Exclude heroes, hero abilities, pure particle meshes, triggers, and non-renderable helper assets
                if (!lowerPath.StartsWith("models/")) continue;
                if (lowerPath.StartsWith("models/heroes/") ||
                    lowerPath.StartsWith("models/heroes_wip/") ||
                    lowerPath.StartsWith("models/heroes_staging/") ||
                    lowerPath.StartsWith("models/abilities/") ||
                    lowerPath.StartsWith("models/particle/") ||
                    lowerPath.StartsWith("models/dev/") ||
                    lowerPath.StartsWith("models/editor/"))
                    continue;

                if (lowerPath.Contains("/triggers/") ||
                    lowerFn.Contains("_physics") ||
                    lowerFn.Contains("_ragdoll") ||
                    lowerFn.Contains("_hitbox") ||
                    lowerFn.Contains("_skeleton") ||
                    lowerFn.Contains("_anim") ||
                    lowerFn.Contains("_delete") ||
                    lowerFn.Contains("_preview") ||
                    lowerFn.EndsWith("_lod1") ||
                    lowerFn.EndsWith("_lod2") ||
                    lowerFn.EndsWith("_lod3"))
                    continue;

                bool isPiece = lowerFn == "piece" ||
                               lowerFn.StartsWith("piece_") ||
                               (lowerFn.StartsWith("piece") && lowerFn.Length > 5 && char.IsDigit(lowerFn[5])) ||
                               lowerFn.Contains("_piece_") ||
                               lowerFn.Contains("_gib");

                string[] parts = dir.Split('/');
                string topFolder = parts.Length >= 2 ? $"{parts[0]}/{parts[1]}" : dir;
                string subFolder = parts.Length >= 3 ? parts[2] : "(root)";

                var (cat, curated) = ClassifyModel(topFolder, subFolder, lowerFn);
                string displayName = BuildDisplayName(fullPath, fn, subFolder, isPiece);
                string stableKey = BuildStableKey(fullPath);

                var item = new EnvironmentModelEntry
                {
                    StableKey = stableKey,
                    DisplayName = displayName,
                    VmdlRelativePath = fullPath,
                    FileName = fn,
                    FolderGroup = parts.Length >= 3 ? $"{parts[1]}/{parts[2]}" : (parts.Length >= 2 ? parts[1] : dir),
                    TopFolder = topFolder,
                    Category = cat,
                    IsBreakablePiece = isPiece,
                    IsCuratedGameplay = curated,
                    VpkCrc = e.CRC32
                };

                discovered.Add(item);
                byKey[stableKey] = item;
                byPath[fullPath] = item;
            }
        }

        // Order curated named entries first within each category, then alphabetically
        discovered.Sort((a, b) =>
        {
            int catCmp = a.Category.CompareTo(b.Category);
            if (catCmp != 0) return catCmp;
            int pieceCmp = a.IsBreakablePiece.CompareTo(b.IsBreakablePiece);
            if (pieceCmp != 0) return pieceCmp;
            bool aNamed = CuratedDisplayNames.ContainsKey(a.VmdlRelativePath);
            bool bNamed = CuratedDisplayNames.ContainsKey(b.VmdlRelativePath);
            if (aNamed != bNamed) return aNamed ? -1 : 1;
            return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
        });

        _cachedEntries = discovered;
        _byStableKey = byKey;
        _byNormalizedPath = byPath;
        _cachedPkgSignature = sig;
        return _cachedEntries;
    }

    public static EnvironmentModelEntry ResolveEntry(Package package, string keyOrVmdlPath)
    {
        if (string.IsNullOrWhiteSpace(keyOrVmdlPath)) return null;
        if (package != null) DiscoverFromPackage(package);

        if (_byStableKey.TryGetValue(keyOrVmdlPath, out var byK)) return byK;
        string norm = NormalizeVmdlPath(keyOrVmdlPath);
        if (_byNormalizedPath.TryGetValue(norm, out var byP)) return byP;

        if (IsEnvironmentKey(keyOrVmdlPath))
        {
            string resolvedPath = ResolveVmdlPathFromStableKey(keyOrVmdlPath);
            if (_byNormalizedPath.TryGetValue(resolvedPath, out var byResolved)) return byResolved;
            return CreateAdHocEntry(resolvedPath);
        }

        if (IsEnvironmentVmdlPath(norm))
            return CreateAdHocEntry(norm);

        return null;
    }

    public static EnvironmentModelEntry CreateAdHocEntry(string vmdlPath, string displayName = null)
    {
        string norm = NormalizeVmdlPath(vmdlPath);
        string fn = Path.GetFileNameWithoutExtension(norm);
        string dir = Path.GetDirectoryName(norm)?.Replace('\\', '/').Trim('/') ?? "";
        string[] parts = dir.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string topFolder = parts.Length >= 2 ? $"{parts[0]}/{parts[1]}" : dir;
        string subFolder = parts.Length >= 3 ? parts[2] : "(root)";
        var (cat, curated) = ClassifyModel(topFolder, subFolder, fn.ToLowerInvariant());

        return new EnvironmentModelEntry
        {
            StableKey = BuildStableKey(norm),
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? BuildDisplayName(norm, fn, subFolder, false) : displayName,
            VmdlRelativePath = norm,
            FileName = fn,
            FolderGroup = parts.Length >= 3 ? $"{parts[1]}/{parts[2]}" : (parts.Length >= 2 ? parts[1] : dir),
            TopFolder = topFolder,
            Category = cat,
            IsBreakablePiece = false,
            IsCuratedGameplay = curated,
            VpkCrc = 0
        };
    }

    private static (EnvironmentModelCategory Category, bool IsCurated) ClassifyModel(string topFolder, string subFolder, string lowerFn)
    {
        string top = topFolder.ToLowerInvariant();
        if (top == "models/props_gameplay")
        {
            if (ObjectivesFolders.Contains(subFolder) || lowerFn.Contains("base_core") || lowerFn.Contains("urn") || lowerFn.Contains("shop") || lowerFn.Contains("rejuv"))
                return (EnvironmentModelCategory.ObjectivesAndShops, true);
            if (BreakablesFolders.Contains(subFolder) || lowerFn.Contains("crate") || lowerFn.Contains("jar") || lowerFn.Contains("vase") || lowerFn.Contains("barrel"))
                return (EnvironmentModelCategory.CratesAndBreakables, true);
            if (PowerupsFolders.Contains(subFolder) || lowerFn.Contains("powerup") || lowerFn.Contains("tome") || lowerFn.Contains("coin"))
                return (EnvironmentModelCategory.PowerupsAndCollectibles, true);
            if (InteractiveFolders.Contains(subFolder))
                return (EnvironmentModelCategory.InteractiveAndHideout, true);
            return (EnvironmentModelCategory.ObjectivesAndShops, true);
        }

        if (top == "models/items")
            return (EnvironmentModelCategory.CratesAndBreakables, true);

        if (top == "models/hideout")
            return (EnvironmentModelCategory.InteractiveAndHideout, true);

        if (top == "models/npc_units" || top == "models/npc" || top == "models/props_endgame")
            return (EnvironmentModelCategory.NpcsAndStructures, false);

        return (EnvironmentModelCategory.WorldProps, false);
    }

    private static string BuildDisplayName(string fullPath, string fileName, string subFolder, bool isPiece)
    {
        if (CuratedDisplayNames.TryGetValue(fullPath, out string curated))
            return curated;

        string raw = fileName;
        if (isPiece && !string.IsNullOrEmpty(subFolder) && subFolder != "(root)")
        {
            raw = $"{subFolder} ({fileName})";
        }
        string formatted = raw.Replace('_', ' ').Replace('-', ' ');
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(formatted.ToLowerInvariant());
    }
}
