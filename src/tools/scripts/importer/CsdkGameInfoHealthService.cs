using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Godot;

namespace DeadlockPlayground.Importer
{
    /// <summary>
    /// Validates and self-heals Source 2 <c>gameinfo.gi</c> files for CSDK13/CSDK12 <c>resourcecompiler.exe</c>
    /// invocations, strips conflicting inherited Source 2 environment variables (<c>VPROJECT</c>, <c>VGAME</c>,
    /// <c>VCONTENT</c>), builds explicit <c>-game "&lt;csdk&gt;/game/citadel"</c> arguments, and provides an
    /// explicit user-triggered Steam Deadlock <c>gameinfo.gi</c> repair helper.
    /// </summary>
    public static class CsdkGameInfoHealthService
    {
        private static readonly string[] ConflictingEnvVars = { "VPROJECT", "VGAME", "VCONTENT" };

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
        /// Resolves <c>&lt;csdkRoot&gt;\game\citadel</c> from a <c>resourcecompiler.exe</c> path
        /// (e.g. <c>D:\Reduced_CSDK_13\game\bin\win64\resourcecompiler.exe</c> -> <c>D:\Reduced_CSDK_13\game\citadel</c>).
        /// </summary>
        public static string ResolveCsdkGameCitadelDir(string compilerExe)
        {
            if (string.IsNullOrWhiteSpace(compilerExe)) return "";
            try
            {
                string full = Path.GetFullPath(compilerExe.Trim());
                string norm = full.Replace('\\', '/');
                int gameIdx = norm.LastIndexOf("/game/", StringComparison.OrdinalIgnoreCase);
                if (gameIdx > 0)
                {
                    string root = norm.Substring(0, gameIdx);
                    string candidate = Path.Combine(root.Replace('/', Path.DirectorySeparatorChar), "game", "citadel");
                    return candidate;
                }

                // Fallback: walk up to 4 parent directories looking for game/citadel
                string dir = Path.GetDirectoryName(full);
                for (int i = 0; i < 4 && !string.IsNullOrEmpty(dir); i++)
                {
                    string cand = Path.Combine(dir, "game", "citadel");
                    if (Directory.Exists(cand)) return cand;
                    string directCitadel = Path.Combine(dir, "citadel");
                    if (Directory.Exists(directCitadel) && Path.GetFileName(dir).Equals("game", StringComparison.OrdinalIgnoreCase))
                        return directCitadel;
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { /* non-fatal */ }
            return "";
        }

        /// <summary>
        /// Validates that a <c>gameinfo.gi</c> file exists, is readable, contains a <c>GameInfo</c>
        /// + <c>FileSystem</c> + <c>SearchPaths</c> block, and has balanced braces &amp; quotes.
        /// </summary>
        public static bool ValidateGameInfoFile(string gameInfoPath, out string reason)
        {
            reason = "";
            if (string.IsNullOrWhiteSpace(gameInfoPath) || !File.Exists(gameInfoPath))
            {
                reason = "gameinfo.gi file does not exist.";
                return false;
            }

            string text;
            try
            {
                text = File.ReadAllText(gameInfoPath);
            }
            catch (Exception ex)
            {
                reason = $"Unable to read gameinfo.gi: {ex.Message}";
                return false;
            }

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
            csdkGameCitadelDir = ResolveCsdkGameCitadelDir(compilerExe);
            var notes = new List<string>();

            if (!string.IsNullOrEmpty(compilerExe) && ContainsNonAscii(compilerExe))
            {
                notes.Add($"Warning: Compiler path '{compilerExe}' contains non-ASCII characters; Source 2 resourcecompiler.exe may fail on non-ASCII Windows paths. Move CSDK13 to e.g. C:\\Reduced_CSDK_13.");
            }

            if (string.IsNullOrEmpty(csdkGameCitadelDir))
            {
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
                notes.Add($"Steam Deadlock gameinfo.gi at '{giPath}' appears invalid ({reason}). Use 'Repair Steam gameinfo.gi' in Export Settings or point compiler to Reduced_CSDK_13.");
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

                    // If only UTF-8 BOM or trailing whitespace/brace issues exist, try restoring from an existing Steam backup first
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
        /// <c>VCONTENT</c>) from <paramref name="psi"/> and prepends <c>-game "&lt;csdkGameCitadelDir&gt;"</c>
        /// to <paramref name="arguments"/> when not already present.
        /// </summary>
        public static string PrepareCompilerStartInfo(
            ProcessStartInfo psi,
            string compilerExe,
            string arguments,
            out string diagnosticLog)
        {
            var logs = new List<string>();
            EnsureHealthyCsdkGameInfo(compilerExe, out string csdkGameCitadelDir, out string healthLog);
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

            string finalArgs = arguments ?? "";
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

        private static bool ContainsNonAscii(string s)
        {
            foreach (char c in s)
                if (c > 127) return true;
            return false;
        }
    }
}

