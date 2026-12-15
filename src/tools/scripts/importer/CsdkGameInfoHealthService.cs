using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Godot;

namespace DeadlockPlayground.Importer
{
    /// <summary>
    /// Unified CSDK directory &amp; <c>resourcecompiler.exe</c> auto-resolver and Source 2 <c>gameinfo.gi</c>
    /// health service. Guarantees that the staging root (<c>content/citadel_addons</c>) and compiler root
    /// (<c>-game "&lt;csdk&gt;/game/citadel"</c>) always resolve to the exact same validated CSDK directory,
    /// automatically unwraps nested zip folders (e.g. <c>C:\Reduced_CSDK_13\Reduced_CSDK_13</c> or parent wrapper
    /// folders), bridges non-ASCII Windows paths via 8.3 short paths or ASCII directory junctions, validates
    /// UTF-8 BOM-free <c>gameinfo.gi</c> files, and strips conflicting Source 2 environment variables.
    /// </summary>
    public static class CsdkGameInfoHealthService
    {
        private static readonly string[] ConflictingEnvVars = { "VPROJECT", "VGAME", "VCONTENT", "VMOD" };

        private static readonly string[] KnownCompilerRelativePaths =
        {
            Path.Combine("game", "bin", "win64", "resourcecompiler.exe"),
            Path.Combine("game", "bin_server", "win64", "resourcecompiler.exe"),
            Path.Combine("game", "bin_cs2", "win64", "resourcecompiler.exe"),
            Path.Combine("game", "bin_tools", "win64", "resourcecompiler.exe")
        };

        private static readonly string[] KnownWrapperSubfolderNames =
        {
            "Reduced_CSDK_13",
            "CSDK13",
            "CSDK_13",
            "Reduced_CSDK_12",
            "CSDK12",
            "CSDK_12"
        };

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetShortPathNameW(string lpszLongPath, StringBuilder lpszShortPath, uint cchBuffer);

        private const string CleanCsdkGameInfoTemplate =
@"""GameInfo""
{
	game 		""citadel""
	title 		""Citadel""
	type		multiplayer_only
	nomodels 1
	nohimodel 1
	nocrosshair 0
	nodegraph 0
	perfwizard 0
	tonemapping 0
	GameData	""citadel.fgd""

	FileSystem
	{
		SearchPaths
		{
			Game_UILanguage		citadel_*LANGUAGE*
			Game_LowViolence	citadel_lv

			Mod                 citadel
			Write               citadel
			Game                citadel
			Write               core
			Mod                 core
			Game                core
			AddonRoot           citadel_addons
			OfficialAddonRoot   citadel_community_addons
		}

		UserSettingsPathID		""MOD""
		UserSettingsFileEx      ""csdk14_""
	}

	MaterialSystem2
	{
		RenderModes
		{
			game Default
			game Forward
			game Deferred
			game Outline
			game Depth
			game FrontDepth
			game ShadowSilhouette
			dev ToolsVis
			dev ToolsWireframe
			tools ToolsUtil
		}
	}
}
";

        /// <summary>
        /// Cleans user-entered file or directory paths (trims whitespace and strips surrounding quotes from Windows "Copy as path").
        /// </summary>
        public static string CleanPathString(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            return raw.Trim().Trim('"').Trim();
        }

        /// <summary>
        /// Returns true if <paramref name="dir"/> is an authentic CSDK root directory containing a
        /// Source 2 <c>resourcecompiler.exe</c> under <c>game\bin*\win64\</c>.
        /// </summary>
        public static bool IsValidCsdkRoot(string dir)
        {
            return !string.IsNullOrEmpty(FindCompilerInsideCsdkRoot(dir));
        }

        /// <summary>
        /// Locates <c>resourcecompiler.exe</c> directly inside a candidate CSDK root directory
        /// (without descending into wrapper folders).
        /// </summary>
        public static string FindCompilerInsideCsdkRoot(string csdkRoot)
        {
            string clean = CleanPathString(csdkRoot);
            if (string.IsNullOrEmpty(clean) || !Directory.Exists(clean)) return "";

            bool looksLegacy12 = clean.Contains("CSDK12", StringComparison.OrdinalIgnoreCase) ||
                                 clean.Contains("CSDK_12", StringComparison.OrdinalIgnoreCase);

            if (looksLegacy12)
            {
                string binCs2 = Path.Combine(clean, "game", "bin_cs2", "win64", "resourcecompiler.exe");
                if (File.Exists(binCs2)) return Path.GetFullPath(binCs2);
            }

            foreach (string rel in KnownCompilerRelativePaths)
            {
                string candidate = Path.Combine(clean, rel);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }

            return "";
        }

        /// <summary>
        /// Derives the exact authoritative CSDK root directory (the parent of <c>game\</c> and <c>content\</c>)
        /// directly from a <c>resourcecompiler.exe</c> executable path.
        /// Handles <c>game/bin/win64</c>, <c>game/bin_server/win64</c>, <c>game/bin_cs2/win64</c>, and <c>game/bin_tools/win64</c>.
        /// </summary>
        public static string ResolveCsdkRootFromCompilerExe(string compilerExe)
        {
            string clean = CleanPathString(compilerExe);
            if (string.IsNullOrEmpty(clean)) return "";

            try
            {
                string full = Path.GetFullPath(clean);
                if (Directory.Exists(full))
                {
                    return NormalizeCsdkRootDirectory(full);
                }

                string norm = full.Replace('\\', '/');

                // 1. Authoritative match on /game/bin/ or /game/bin_<variant>/
                int searchFrom = norm.Length;
                while (searchFrom > 0)
                {
                    int gameBinIdx = norm.LastIndexOf("/game/bin", searchFrom - 1, StringComparison.OrdinalIgnoreCase);
                    if (gameBinIdx <= 0) break;

                    int afterBin = gameBinIdx + "/game/bin".Length;
                    if (afterBin < norm.Length && (norm[afterBin] == '/' || norm[afterBin] == '_'))
                    {
                        string rawRoot = norm.Substring(0, gameBinIdx);
                        return EnsureFullDirectoryPath(rawRoot);
                    }
                    searchFrom = gameBinIdx;
                }

                // 2. Fallback match on last /game/ segment
                int gameIdx = norm.LastIndexOf("/game/", StringComparison.OrdinalIgnoreCase);
                if (gameIdx > 0)
                {
                    string rawRoot = norm.Substring(0, gameIdx);
                    return EnsureFullDirectoryPath(rawRoot);
                }

                // 3. Walk up to 4 parent directories looking for game/citadel or sibling game+content
                string dir = Path.GetDirectoryName(full);
                for (int i = 0; i < 4 && !string.IsNullOrEmpty(dir); i++)
                {
                    if (Directory.Exists(Path.Combine(dir, "game", "citadel")) ||
                        (Directory.Exists(Path.Combine(dir, "game")) && Directory.Exists(Path.Combine(dir, "content"))))
                    {
                        return Path.GetFullPath(dir);
                    }
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { /* non-fatal */ }

            return "";
        }

        /// <summary>
        /// Normalizes any user-selected or auto-discovered CSDK directory into the exact CSDK root
        /// containing <c>game\</c> and <c>content\</c>:
        /// - If the user picked too deep (e.g. <c>...\Reduced_CSDK_13\game</c> or <c>...\game\bin\win64</c>), walks up to the root.
        /// - If the user picked an outer wrapper folder (e.g. <c>C:\Reduced_CSDK_13</c> containing <c>Reduced_CSDK_13\</c>,
        ///   or <c>D:\deadLO modding\csdk</c> containing <c>Reduced_CSDK_13\</c>), automatically unwraps into the real root.
        /// Returns <c>""</c> if no valid CSDK installation with <c>resourcecompiler.exe</c> exists at or around <paramref name="candidateDir"/>.
        /// </summary>
        public static string NormalizeCsdkRootDirectory(string candidateDir)
        {
            string clean = CleanPathString(candidateDir);
            if (string.IsNullOrEmpty(clean)) return "";

            try
            {
                string full = Path.GetFullPath(clean);
                if (File.Exists(full))
                {
                    return ResolveCsdkRootFromCompilerExe(full);
                }
                if (!Directory.Exists(full)) return "";

                // 1. Exact CSDK root
                if (IsValidCsdkRoot(full))
                    return full;

                // 2. Too deep (e.g. user selected ...\Reduced_CSDK_13\game or ...\game\citadel or ...\content)
                string parent = Path.GetDirectoryName(full);
                for (int up = 0; up < 4 && !string.IsNullOrEmpty(parent); up++)
                {
                    if (IsValidCsdkRoot(parent))
                        return Path.GetFullPath(parent);
                    parent = Path.GetDirectoryName(parent);
                }

                // 3. Too high / outer zip wrapper folder (check known wrapper folder names first, 1..2 levels deep)
                foreach (string subName in KnownWrapperSubfolderNames)
                {
                    string sub1 = Path.Combine(full, subName);
                    if (IsValidCsdkRoot(sub1)) return Path.GetFullPath(sub1);

                    foreach (string subName2 in KnownWrapperSubfolderNames)
                    {
                        string sub2 = Path.Combine(sub1, subName2);
                        if (IsValidCsdkRoot(sub2)) return Path.GetFullPath(sub2);
                    }
                }

                // 4. Generic child folder scan (up to 2 levels deep, preferring CSDK13 over legacy CSDK12)
                string fallback12 = "";
                string[] level1Dirs;
                try { level1Dirs = Directory.GetDirectories(full); }
                catch { level1Dirs = Array.Empty<string>(); }

                foreach (string d1 in level1Dirs)
                {
                    string name1 = Path.GetFileName(d1);
                    if (name1.Equals("game", StringComparison.OrdinalIgnoreCase) ||
                        name1.Equals("content", StringComparison.OrdinalIgnoreCase) ||
                        name1.StartsWith(".", StringComparison.Ordinal))
                        continue;

                    if (IsValidCsdkRoot(d1))
                    {
                        if (!IsLegacyCsdk12Path(d1)) return Path.GetFullPath(d1);
                        if (string.IsNullOrEmpty(fallback12)) fallback12 = Path.GetFullPath(d1);
                    }

                    string[] level2Dirs;
                    try { level2Dirs = Directory.GetDirectories(d1); }
                    catch { level2Dirs = Array.Empty<string>(); }

                    foreach (string d2 in level2Dirs)
                    {
                        if (IsValidCsdkRoot(d2))
                        {
                            if (!IsLegacyCsdk12Path(d2)) return Path.GetFullPath(d2);
                            if (string.IsNullOrEmpty(fallback12)) fallback12 = Path.GetFullPath(d2);
                        }
                    }
                }

                if (!string.IsNullOrEmpty(fallback12))
                    return fallback12;
            }
            catch { /* non-fatal */ }

            return "";
        }

        /// <summary>
        /// Single source of truth that resolves <c>resourcecompiler.exe</c> AND locks the staging root (<c>csdkRoot</c>)
        /// to the exact same CSDK installation so <c>-game</c> (<c>GAMEROOT</c>) and <c>-i</c> (<c>CONTENTROOT</c>)
        /// can never desynchronize across outer wrapper folders. Also transparently bridges non-ASCII Windows paths
        /// using 8.3 short paths or an ASCII NTFS directory junction.
        /// </summary>
        public static bool ResolveSynchronizedCompilerAndRoot(
            string preferredCompilerPath,
            string preferredCsdkPath,
            string deadlockGamePath,
            out string resolvedCompilerExe,
            out string resolvedCsdkRoot,
            out string diagnosticNote,
            bool applyAsciiSafeBridge = false)
        {
            resolvedCompilerExe = "";
            resolvedCsdkRoot = "";
            var notes = new List<string>();

            string cleanCompiler = CleanPathString(preferredCompilerPath);
            string cleanCsdk = CleanPathString(preferredCsdkPath);
            string cleanDeadlock = CleanPathString(deadlockGamePath);

            // 1. If configured paths point to legacy CSDK12, check if a valid CSDK13 installation is available to upgrade to
            bool configuredIsLegacy12 = IsLegacyCsdk12Path(cleanCompiler) ||
                                        (string.IsNullOrEmpty(cleanCompiler) && IsLegacyCsdk12Path(cleanCsdk));
            if (configuredIsLegacy12)
            {
                string upgraded = TryFindUpgradedCsdk13Compiler(cleanCompiler, cleanCsdk, cleanDeadlock);
                if (!string.IsNullOrEmpty(upgraded) && File.Exists(upgraded))
                {
                    resolvedCompilerExe = Path.GetFullPath(upgraded);
                }
            }

            // 2. Explicit compiler executable path (or directory accidentally pasted into compiler field)
            if (string.IsNullOrEmpty(resolvedCompilerExe) && !string.IsNullOrEmpty(cleanCompiler))
            {
                if (Directory.Exists(cleanCompiler))
                {
                    string normRoot = NormalizeCsdkRootDirectory(cleanCompiler);
                    if (!string.IsNullOrEmpty(normRoot))
                        resolvedCompilerExe = FindCompilerInsideCsdkRoot(normRoot);
                }
                else if (File.Exists(cleanCompiler))
                {
                    string fullComp = Path.GetFullPath(cleanCompiler);
                    if (IsLegacyCsdk12Path(fullComp) &&
                        fullComp.Replace('\\', '/').Contains("/game/bin/win64/resourcecompiler.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        string binCs2Sibling = fullComp.Replace('\\', '/')
                            .Replace("/game/bin/win64/resourcecompiler.exe", "/game/bin_cs2/win64/resourcecompiler.exe", StringComparison.OrdinalIgnoreCase)
                            .Replace('/', Path.DirectorySeparatorChar);
                        if (File.Exists(binCs2Sibling)) fullComp = Path.GetFullPath(binCs2Sibling);
                    }
                    resolvedCompilerExe = fullComp;
                }
            }

            // 3. Configured CSDK directory (auto-unwrapping outer folders like C:\Reduced_CSDK_13 or D:\deadLO modding\csdk)
            if (string.IsNullOrEmpty(resolvedCompilerExe) && !string.IsNullOrEmpty(cleanCsdk))
            {
                string normRoot = NormalizeCsdkRootDirectory(cleanCsdk);
                if (!string.IsNullOrEmpty(normRoot))
                {
                    resolvedCompilerExe = FindCompilerInsideCsdkRoot(normRoot);
                }
            }

            // 4. Auto-discover across Deadlock sibling folders and common drive roots (all validated & unwrapped)
            if (string.IsNullOrEmpty(resolvedCompilerExe))
            {
                resolvedCompilerExe = AutoDiscoverInstalledCompiler(cleanDeadlock);
            }

            if (string.IsNullOrEmpty(resolvedCompilerExe) || !File.Exists(resolvedCompilerExe))
            {
                diagnosticNote = "";
                return false;
            }

            // 5. Ironclad synchronization: ALWAYS derive csdkRoot from the resolved compilerExe
            string derivedRoot = ResolveCsdkRootFromCompilerExe(resolvedCompilerExe);
            if (!string.IsNullOrEmpty(derivedRoot))
            {
                resolvedCsdkRoot = derivedRoot;
                if (!string.IsNullOrEmpty(cleanCsdk))
                {
                    try
                    {
                        string fullUserCsdk = Path.GetFullPath(cleanCsdk).TrimEnd('\\', '/');
                        string fullDerived = resolvedCsdkRoot.TrimEnd('\\', '/');
                        if (!string.Equals(fullUserCsdk, fullDerived, StringComparison.OrdinalIgnoreCase))
                        {
                            notes.Add($"Auto-aligned CSDK staging root from '{cleanCsdk}' to '{resolvedCsdkRoot}' to match resourcecompiler.exe.");
                        }
                    }
                    catch { /* ignore malformed user path comparison */ }
                }
            }
            else
            {
                resolvedCsdkRoot = Path.GetDirectoryName(resolvedCompilerExe) ?? "";
                notes.Add($"Warning: '{resolvedCompilerExe}' is outside a standard '<CSDK>\\game\\bin\\win64\\' folder structure. Keep resourcecompiler.exe inside the full unpacked Reduced_CSDK_13 directory.");
            }

            // 6. Optional ASCII-safe path bridge for execution (fixes non-ASCII Windows usernames / localized OneDrive folders)
            if (applyAsciiSafeBridge && (ContainsNonAscii(resolvedCsdkRoot) || ContainsNonAscii(resolvedCompilerExe)))
            {
                if (TryBridgeNonAsciiCsdkRoot(resolvedCsdkRoot, resolvedCompilerExe, out string asciiRoot, out string asciiCompiler, out string bridgeMsg))
                {
                    resolvedCsdkRoot = asciiRoot;
                    resolvedCompilerExe = asciiCompiler;
                    if (!string.IsNullOrEmpty(bridgeMsg)) notes.Add(bridgeMsg);
                }
            }

            diagnosticNote = string.Join(" ", notes);
            return true;
        }

        /// <summary>
        /// Resolves <c>&lt;csdkRoot&gt;\game\citadel</c> from a <c>resourcecompiler.exe</c> path
        /// (e.g. <c>D:\Reduced_CSDK_13\game\bin\win64\resourcecompiler.exe</c> -> <c>D:\Reduced_CSDK_13\game\citadel</c>).
        /// </summary>
        public static string ResolveCsdkGameCitadelDir(string compilerExe)
        {
            string root = ResolveCsdkRootFromCompilerExe(compilerExe);
            if (!string.IsNullOrEmpty(root))
            {
                return Path.Combine(root, "game", "citadel");
            }

            string clean = CleanPathString(compilerExe);
            if (string.IsNullOrEmpty(clean)) return "";
            try
            {
                string full = Path.GetFullPath(clean);
                string dir = Path.GetDirectoryName(full);
                for (int i = 0; i < 4 && !string.IsNullOrEmpty(dir); i++)
                {
                    string cand = Path.Combine(dir, "game", "citadel");
                    if (Directory.Exists(cand)) return cand;
                    string directCitadel = Path.Combine(dir, "citadel");
                    if (Directory.Exists(directCitadel))
                        return directCitadel;
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { /* non-fatal */ }
            return "";
        }

        /// <summary>
        /// Validates that a <c>gameinfo.gi</c> file exists, is readable, has NO UTF-8/UTF-16 BOM
        /// (Source 2's C++ KeyValues parser rejects BOM bytes even though .NET strips them), contains
        /// <c>GameInfo</c> + <c>FileSystem</c> + <c>SearchPaths</c>, and has balanced braces &amp; quotes.
        /// </summary>
        public static bool ValidateGameInfoFile(string gameInfoPath, out string reason)
        {
            reason = "";
            if (string.IsNullOrWhiteSpace(gameInfoPath) || !File.Exists(gameInfoPath))
            {
                reason = "gameinfo.gi file does not exist.";
                return false;
            }

            byte[] rawBytes;
            try
            {
                rawBytes = File.ReadAllBytes(gameInfoPath);
            }
            catch (Exception ex)
            {
                reason = $"Unable to read gameinfo.gi: {ex.Message}";
                return false;
            }

            if (rawBytes == null || rawBytes.Length < 40)
            {
                reason = "gameinfo.gi is empty or truncated.";
                return false;
            }

            if (rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF)
            {
                reason = "gameinfo.gi contains a UTF-8 BOM header which Source 2 resourcecompiler rejects.";
                return false;
            }

            if (rawBytes.Length >= 2 && ((rawBytes[0] == 0xFF && rawBytes[1] == 0xFE) || (rawBytes[0] == 0xFE && rawBytes[1] == 0xFF)))
            {
                reason = "gameinfo.gi is UTF-16 encoded instead of UTF-8 without BOM.";
                return false;
            }

            for (int b = 0; b < rawBytes.Length; b++)
            {
                if (rawBytes[b] == 0x00)
                {
                    reason = "gameinfo.gi contains null bytes (binary/UTF-16 encoding).";
                    return false;
                }
            }

            string text = Encoding.UTF8.GetString(rawBytes);
            if (string.IsNullOrWhiteSpace(text) || text.Length < 40)
            {
                reason = "gameinfo.gi is empty or truncated.";
                return false;
            }

            if (!text.Contains("GameInfo", StringComparison.OrdinalIgnoreCase) ||
                !text.Contains("FileSystem", StringComparison.OrdinalIgnoreCase) ||
                !text.Contains("SearchPaths", StringComparison.OrdinalIgnoreCase))
            {
                reason = "gameinfo.gi is missing required GameInfo/FileSystem/SearchPaths sections.";
                return false;
            }

            int braceDepth = 0;
            bool inString = false;
            bool sawAnyBrace = false;
            string[] lines = text.Split('\n');
            for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
            {
                string line = lines[lineIdx];
                inString = false;
                for (int i = 0; i < line.Length; i++)
                {
                    char c = line[i];
                    if (!inString && c == '/' && i + 1 < line.Length && line[i + 1] == '/')
                        break; // line comment
                    if (c == '"' && (i == 0 || line[i - 1] != '\\'))
                    {
                        inString = !inString;
                        continue;
                    }
                    if (!inString)
                    {
                        if (c == '{') { braceDepth++; sawAnyBrace = true; }
                        else if (c == '}')
                        {
                            braceDepth--;
                            if (braceDepth < 0)
                            {
                                reason = $"Unmatched closing '}}' at line {lineIdx + 1}.";
                                return false;
                            }
                        }
                    }
                }
                if (inString)
                {
                    reason = $"Unclosed quote '\"' at line {lineIdx + 1}.";
                    return false;
                }
            }

            if (!sawAnyBrace || braceDepth != 0)
            {
                reason = $"Unbalanced braces in gameinfo.gi (final depth={braceDepth}).";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Ensures the isolated CSDK <c>game\citadel\gameinfo.gi</c> exists and parses cleanly before
        /// launching <c>resourcecompiler.exe</c>. Automatically backs up and repairs a missing/corrupted
        /// CSDK <c>gameinfo.gi</c> without ever touching the user's Steam Deadlock installation.
        /// </summary>
        public static bool EnsureHealthyCsdkGameInfo(string compilerExe, out string csdkGameCitadelDir, out string diagnosticLog)
        {
            string effectiveCompiler = CleanPathString(compilerExe);
            var notes = new List<string>();

            if (!string.IsNullOrEmpty(effectiveCompiler) && ContainsNonAscii(effectiveCompiler))
            {
                string rawRoot = ResolveCsdkRootFromCompilerExe(effectiveCompiler);
                if (!string.IsNullOrEmpty(rawRoot) &&
                    TryBridgeNonAsciiCsdkRoot(rawRoot, effectiveCompiler, out _, out string bridgedCompiler, out string bridgeNote))
                {
                    effectiveCompiler = bridgedCompiler;
                    if (!string.IsNullOrEmpty(bridgeNote)) notes.Add(bridgeNote);
                }
                else
                {
                    notes.Add($"Warning: Compiler path '{effectiveCompiler}' contains non-ASCII characters; Source 2 resourcecompiler.exe may fail on non-ASCII Windows paths. Move CSDK13 to e.g. C:\\Reduced_CSDK_13.");
                }
            }

            csdkGameCitadelDir = ResolveCsdkGameCitadelDir(effectiveCompiler);
            if (string.IsNullOrEmpty(csdkGameCitadelDir))
            {
                notes.Add(string.IsNullOrEmpty(effectiveCompiler)
                    ? "CSDK resourcecompiler.exe path is not configured."
                    : $"Could not locate '<CSDK>\\game\\citadel' relative to '{effectiveCompiler}'. Keep resourcecompiler.exe inside the full unpacked Reduced_CSDK_13 folder.");
                diagnosticLog = string.Join(" ", notes);
                return false;
            }

            // Guard: never silently rewrite Steam's live Deadlock gameinfo.gi if user pointed compiler at Steamapps!
            bool looksLikeSteamDeadlock = csdkGameCitadelDir.Contains("steamapps", StringComparison.OrdinalIgnoreCase) &&
                                          csdkGameCitadelDir.Contains("Deadlock", StringComparison.OrdinalIgnoreCase) &&
                                          !csdkGameCitadelDir.Contains("CSDK", StringComparison.OrdinalIgnoreCase);

            string giPath = Path.Combine(csdkGameCitadelDir, "gameinfo.gi");
            if (ValidateGameInfoFile(giPath, out string reason))
            {
                diagnosticLog = notes.Count > 0 ? string.Join(" ", notes) : "";
                return true;
            }

            if (looksLikeSteamDeadlock)
            {
                notes.Add($"Steam Deadlock gameinfo.gi at '{giPath}' appears invalid ({reason}). Use 'Repair gameinfo.gi' in Export Settings or point compiler to Reduced_CSDK_13.");
                diagnosticLog = string.Join(" ", notes);
                return false;
            }

            try
            {
                Directory.CreateDirectory(csdkGameCitadelDir);
                if (File.Exists(giPath))
                {
                    string backupPath = $"{giPath}.bak.{DateTime.Now:yyyyMMdd_HHmmss}";
                    File.Copy(giPath, backupPath, overwrite: true);
                    notes.Add($"Backed up broken CSDK gameinfo.gi ({reason}) to '{Path.GetFileName(backupPath)}'.");
                }
                else
                {
                    notes.Add($"CSDK gameinfo.gi was missing at '{giPath}'.");
                }

                File.WriteAllText(giPath, CleanCsdkGameInfoTemplate, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                notes.Add("Auto-repaired isolated CSDK game\\citadel\\gameinfo.gi.");
                diagnosticLog = string.Join(" ", notes);
                GD.Print($"[CsdkGameInfoHealthService] {diagnosticLog}");
                return true;
            }
            catch (Exception ex)
            {
                notes.Add($"Failed to auto-repair CSDK gameinfo.gi: {ex.Message}");
                diagnosticLog = string.Join(" ", notes);
                GD.PrintErr($"[CsdkGameInfoHealthService] {diagnosticLog}");
                return false;
            }
        }

        /// <summary>
        /// Explicit user-triggered repair for Steam Deadlock's <c>game\citadel\gameinfo.gi</c>.
        /// Backs up the existing file first, verifies syntax, and ensures <c>citadel/addons</c> mod search path is intact.
        /// </summary>
        public static bool RepairSteamDeadlockGameInfo(string deadlockGameRoot, out string statusMessage)
        {
            if (string.IsNullOrWhiteSpace(deadlockGameRoot) || !Directory.Exists(deadlockGameRoot))
            {
                statusMessage = "Deadlock game directory is not configured or does not exist.";
                return false;
            }

            string citadelDir = Path.Combine(deadlockGameRoot, "game", "citadel");
            string giPath = Path.Combine(citadelDir, "gameinfo.gi");
            if (!Directory.Exists(citadelDir))
            {
                statusMessage = $"Expected Deadlock folder not found: '{citadelDir}'.";
                return false;
            }

            if (ValidateGameInfoFile(giPath, out string reason))
            {
                statusMessage = $"Steam Deadlock gameinfo.gi is already valid at '{giPath}'.";
                return true;
            }

            try
            {
                string backupNote = "";
                if (File.Exists(giPath))
                {
                    string bak = $"{giPath}.bak.{DateTime.Now:yyyyMMdd_HHmmss}";
                    File.Copy(giPath, bak, overwrite: true);
                    backupNote = $" (backup saved to {Path.GetFileName(bak)})";

                    // If an earlier valid backup exists without BOM/syntax corruption, restore it first
                    string[] steamBackups = Directory.GetFiles(citadelDir, "gameinfo*.bak*");
                    foreach (string cand in steamBackups)
                    {
                        if (string.Equals(cand, bak, StringComparison.OrdinalIgnoreCase)) continue;
                        if (ValidateGameInfoFile(cand, out _))
                        {
                            File.Copy(cand, giPath, overwrite: true);
                            statusMessage = $"Restored valid Steam Deadlock gameinfo.gi from '{Path.GetFileName(cand)}'{backupNote}.";
                            return true;
                        }
                    }
                }

                // Write a clean, valid gameinfo.gi with citadel/addons search path enabled
                string steamTemplate = CleanCsdkGameInfoTemplate.Replace(
                    "Mod                 citadel",
                    "Game                citadel/addons\n\t\t\tMod                 citadel");
                File.WriteAllText(giPath, steamTemplate, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                statusMessage = $"Repaired Steam Deadlock gameinfo.gi ({reason}){backupNote}. If Steam later updates Deadlock, verify game files if needed.";
                return true;
            }
            catch (Exception ex)
            {
                statusMessage = $"Failed to repair Steam gameinfo.gi: {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// Strips conflicting inherited Source 2 environment variables (<c>VPROJECT</c>, <c>VGAME</c>,
        /// <c>VCONTENT</c>, <c>VMOD</c>) from <paramref name="psi"/>, bridges non-ASCII compiler/argument paths
        /// if needed, and prepends <c>-game "&lt;csdkGameCitadelDir&gt;"</c> to <paramref name="arguments"/>.
        /// </summary>
        public static string PrepareCompilerStartInfo(
            ProcessStartInfo psi,
            string compilerExe,
            string arguments,
            out string diagnosticLog)
        {
            var logs = new List<string>();
            string effectiveCompiler = CleanPathString(compilerExe);
            string finalArgs = arguments ?? "";

            // If caller passed non-ASCII paths directly (e.g. CustomModelExporter), transparently bridge both compilerExe and -i argument
            if (!string.IsNullOrEmpty(effectiveCompiler) && (ContainsNonAscii(effectiveCompiler) || ContainsNonAscii(finalArgs)))
            {
                string rawRoot = ResolveCsdkRootFromCompilerExe(effectiveCompiler);
                if (!string.IsNullOrEmpty(rawRoot) &&
                    TryBridgeNonAsciiCsdkRoot(rawRoot, effectiveCompiler, out string asciiRoot, out string asciiCompiler, out string bridgeNote))
                {
                    string normRawRootSlash = rawRoot.Replace('\\', '/');
                    string normAsciiRootSlash = asciiRoot.Replace('\\', '/');
                    finalArgs = finalArgs
                        .Replace(rawRoot, asciiRoot, StringComparison.OrdinalIgnoreCase)
                        .Replace(normRawRootSlash, normAsciiRootSlash, StringComparison.OrdinalIgnoreCase);

                    effectiveCompiler = asciiCompiler;
                    psi.FileName = asciiCompiler;
                    psi.WorkingDirectory = Path.GetDirectoryName(asciiCompiler) ?? psi.WorkingDirectory;
                    if (!string.IsNullOrEmpty(bridgeNote)) logs.Add(bridgeNote);
                }
            }

            EnsureHealthyCsdkGameInfo(effectiveCompiler, out string csdkGameCitadelDir, out string healthLog);
            if (!string.IsNullOrEmpty(healthLog))
                logs.Add(healthLog);

            var stripped = new List<string>();
            foreach (string envKey in ConflictingEnvVars)
            {
                if (psi.Environment.ContainsKey(envKey))
                {
                    psi.Environment.Remove(envKey);
                    stripped.Add(envKey);
                }
            }
            if (stripped.Count > 0)
            {
                logs.Add($"Cleared conflicting inherited env var(s): {string.Join(", ", stripped)}.");
            }

            if (!string.IsNullOrEmpty(csdkGameCitadelDir) &&
                Directory.Exists(csdkGameCitadelDir) &&
                !finalArgs.Contains("-game ", StringComparison.OrdinalIgnoreCase))
            {
                finalArgs = $"-game \"{csdkGameCitadelDir.Replace('\\', '/')}\" {finalArgs}";
            }

            psi.Arguments = finalArgs;
            diagnosticLog = string.Join(" ", logs);
            return finalArgs;
        }

        public static bool IsLegacyCsdk12Path(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string norm = path.Replace('\\', '/');
            return norm.Contains("CSDK12", StringComparison.OrdinalIgnoreCase) ||
                   norm.Contains("CSDK_12", StringComparison.OrdinalIgnoreCase) ||
                   norm.Contains("/bin_cs2/", StringComparison.OrdinalIgnoreCase) ||
                   norm.Contains("/bin_tools/", StringComparison.OrdinalIgnoreCase);
        }

        public static string TryFindUpgradedCsdk13Compiler(string configuredCompilerPath, string configuredCsdkPath, string deadlockGamePath = null)
        {
            if (!string.IsNullOrEmpty(configuredCsdkPath))
            {
                string upDir = configuredCsdkPath
                    .Replace("Reduced_CSDK_12", "Reduced_CSDK_13", StringComparison.OrdinalIgnoreCase)
                    .Replace("CSDK_12", "CSDK_13", StringComparison.OrdinalIgnoreCase)
                    .Replace("CSDK12", "CSDK13", StringComparison.OrdinalIgnoreCase);
                string normUp = NormalizeCsdkRootDirectory(upDir);
                if (!string.IsNullOrEmpty(normUp) && !IsLegacyCsdk12Path(normUp))
                {
                    string exe = FindCompilerInsideCsdkRoot(normUp);
                    if (!string.IsNullOrEmpty(exe)) return exe;
                }
            }

            if (!string.IsNullOrEmpty(configuredCompilerPath))
            {
                string upComp = configuredCompilerPath
                    .Replace("Reduced_CSDK_12", "Reduced_CSDK_13", StringComparison.OrdinalIgnoreCase)
                    .Replace("CSDK_12", "CSDK_13", StringComparison.OrdinalIgnoreCase)
                    .Replace("CSDK12", "CSDK13", StringComparison.OrdinalIgnoreCase)
                    .Replace("bin_cs2", "bin", StringComparison.OrdinalIgnoreCase)
                    .Replace("bin_tools", "bin", StringComparison.OrdinalIgnoreCase);
                if (File.Exists(upComp)) return Path.GetFullPath(upComp);
            }

            string discovered = AutoDiscoverInstalledCompiler(deadlockGamePath, csdk13Only: true);
            return !string.IsNullOrEmpty(discovered) ? discovered : "";
        }

        public static string AutoDiscoverInstalledCompiler(string deadlockGamePath = null, bool csdk13Only = false)
        {
            var candidateDirs = new List<string>();

            if (!string.IsNullOrEmpty(deadlockGamePath))
            {
                try
                {
                    string parent = Path.GetFullPath(Path.Combine(deadlockGamePath, ".."));
                    candidateDirs.Add(Path.Combine(parent, "Reduced_CSDK_13"));
                    candidateDirs.Add(Path.Combine(parent, "CSDK13"));
                    if (!csdk13Only)
                    {
                        candidateDirs.Add(Path.Combine(parent, "Reduced_CSDK_12"));
                        candidateDirs.Add(Path.Combine(parent, "CSDK12"));
                    }
                }
                catch { /* ignore */ }
            }

            string[] drives = { "C:\\", "D:\\", "E:\\", "F:\\" };
            foreach (string drv in drives)
            {
                candidateDirs.Add(Path.Combine(drv, "Reduced_CSDK_13"));
                candidateDirs.Add(Path.Combine(drv, "CSDK13"));
                candidateDirs.Add(Path.Combine(drv, "SteamLibrary", "steamapps", "common", "CSDK13"));
            }

            if (!csdk13Only)
            {
                foreach (string drv in drives)
                {
                    candidateDirs.Add(Path.Combine(drv, "Reduced_CSDK_12"));
                    candidateDirs.Add(Path.Combine(drv, "CSDK12"));
                    candidateDirs.Add(Path.Combine(drv, "SteamLibrary", "steamapps", "common", "CSDK12"));
                }
            }

            foreach (string rawCand in candidateDirs)
            {
                string normRoot = NormalizeCsdkRootDirectory(rawCand);
                if (string.IsNullOrEmpty(normRoot)) continue;
                if (csdk13Only && IsLegacyCsdk12Path(normRoot)) continue;

                string exe = FindCompilerInsideCsdkRoot(normRoot);
                if (!string.IsNullOrEmpty(exe)) return exe;
            }

            if (!csdk13Only && !string.IsNullOrEmpty(deadlockGamePath))
            {
                string inGameComp = Path.Combine(deadlockGamePath, "game", "bin", "win64", "resourcecompiler.exe");
                if (File.Exists(inGameComp)) return Path.GetFullPath(inGameComp);
            }

            return "";
        }

        private static string EnsureFullDirectoryPath(string rawRoot)
        {
            if (string.IsNullOrWhiteSpace(rawRoot)) return "";
            string sys = rawRoot.Replace('/', Path.DirectorySeparatorChar);
            // Guard bare Windows drive letters ("D:" -> "D:\") so Path.GetFullPath doesn't resolve drive-relative CWD
            if (sys.Length == 2 && sys[1] == ':')
                sys += Path.DirectorySeparatorChar;
            return Path.GetFullPath(sys).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool TryBridgeNonAsciiCsdkRoot(
            string csdkRoot,
            string compilerExe,
            out string asciiCsdkRoot,
            out string asciiCompilerExe,
            out string note)
        {
            asciiCsdkRoot = csdkRoot;
            asciiCompilerExe = compilerExe;
            note = "";

            if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(csdkRoot) || !Directory.Exists(csdkRoot))
                return false;

            try
            {
                string relCompiler = Path.GetRelativePath(csdkRoot, compilerExe);

                // Attempt 1: Windows 8.3 Short Path (zero disk footprint when enabled on the volume)
                var sb = new StringBuilder(1024);
                uint len = GetShortPathNameW(csdkRoot, sb, (uint)sb.Capacity);
                if (len > 0 && len < sb.Capacity)
                {
                    string shortRoot = sb.ToString();
                    if (!ContainsNonAscii(shortRoot) && Directory.Exists(shortRoot))
                    {
                        string shortComp = Path.Combine(shortRoot, relCompiler);
                        if (!ContainsNonAscii(shortComp) && File.Exists(shortComp))
                        {
                            asciiCsdkRoot = shortRoot;
                            asciiCompilerExe = shortComp;
                            note = $"Bridged non-ASCII CSDK path via Windows 8.3 short path '{shortRoot}'.";
                            return true;
                        }
                    }
                }

                // Attempt 2: Non-elevated NTFS Directory Junction in pure-ASCII CommonApplicationData (C:\ProgramData\...)
                string programData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData);
                if (string.IsNullOrEmpty(programData) || ContainsNonAscii(programData))
                {
                    string sysDrive = Path.GetPathRoot(System.Environment.SystemDirectory) ?? "C:\\";
                    programData = Path.Combine(sysDrive, "Users", "Public");
                }

                if (!ContainsNonAscii(programData) && Directory.Exists(programData))
                {
                    byte[] hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(csdkRoot.ToLowerInvariant()));
                    string shortHash = Convert.ToHexString(hashBytes).Substring(0, 10).ToLowerInvariant();
                    string junctionParent = Path.Combine(programData, "DeadlockPlayground", "csdk_links");
                    Directory.CreateDirectory(junctionParent);
                    string junctionPath = Path.Combine(junctionParent, $"csdk_{shortHash}");

                    if (!Directory.Exists(junctionPath))
                    {
                        var mkPsi = new ProcessStartInfo
                        {
                            FileName = "cmd.exe",
                            Arguments = $"/c mklink /J \"{junctionPath}\" \"{csdkRoot}\"",
                            CreateNoWindow = true,
                            UseShellExecute = false,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        };
                        using var mkProc = Process.Start(mkPsi);
                        mkProc?.WaitForExit(4000);
                    }

                    string juncComp = Path.Combine(junctionPath, relCompiler);
                    if (Directory.Exists(junctionPath) && !ContainsNonAscii(juncComp) && File.Exists(juncComp))
                    {
                        asciiCsdkRoot = junctionPath;
                        asciiCompilerExe = juncComp;
                        note = $"Bridged non-ASCII CSDK path via ASCII directory link '{junctionPath}'.";
                        return true;
                    }
                }
            }
            catch { /* non-fatal: caller falls back to original path + warning */ }

            return false;
        }

        private static bool ContainsNonAscii(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s)
                if (c > 127) return true;
            return false;
        }
    }
}

