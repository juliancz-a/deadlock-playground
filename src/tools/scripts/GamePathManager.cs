using Godot;
using DeadlockPlayground.Core;
using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

public class GamePathManager
{
    private const string ConfigPath = "user://settings.cfg";
    private const string DeadlockRelativePath = "steamapps/common/Deadlock/game/citadel/pak01_dir.vpk";
    
    public string CurrentGamePath { get; private set; }
    public string CurrentSavePath { get; private set; }
    public string CurrentCsdkPath { get; private set; }
    public string CurrentResourceCompilerPath { get; private set; }

    public GamePathManager()
    {
        LoadConfig();
    }

    public void LoadConfig()
    {
        StartupDiagnosticTracker.Mark("GamePathManager: config load start");
        var config = new ConfigFile();
        Error err = config.Load(ConfigPath);
        if (err == Error.Ok)
        {
            CurrentGamePath = (string)config.GetValue("Paths", "GamePath", "");
            CurrentSavePath = (string)config.GetValue("Paths", "SavePath", "");
            CurrentCsdkPath = (string)config.GetValue("Paths", "CsdkPath", "");
            CurrentResourceCompilerPath = (string)config.GetValue("Paths", "ResourceCompilerPath", "");
        }
        StartupDiagnosticTracker.Mark($"GamePathManager: config load end (err={err}, gamePath='{CurrentGamePath}')");
    }

    public void SaveConfig(string gamePath, string savePath)
    {
        CurrentGamePath = gamePath;
        CurrentSavePath = savePath;
        
        var config = new ConfigFile();
        config.Load(ConfigPath); // Load existing to preserve other settings if any
        config.SetValue("Paths", "GamePath", gamePath);
        config.SetValue("Paths", "SavePath", savePath);
        config.Save(ConfigPath);
    }

    public void SaveCsdkPath(string csdkPath)
    {
        string cleaned = DeadlockPlayground.Importer.CsdkGameInfoHealthService.CleanPathString(csdkPath);
        if (!string.IsNullOrEmpty(cleaned))
        {
            string normalized = DeadlockPlayground.Importer.CsdkGameInfoHealthService.NormalizeCsdkRootDirectory(cleaned);
            if (!string.IsNullOrEmpty(normalized))
                cleaned = normalized;
        }

        CurrentCsdkPath = cleaned;
        var config = new ConfigFile();
        config.Load(ConfigPath);
        config.SetValue("Paths", "CsdkPath", cleaned);

        // If normalized CSDK root has a valid compiler and current compiler does not belong to it, sync compiler too
        if (!string.IsNullOrEmpty(cleaned))
        {
            string matchedCompiler = DeadlockPlayground.Importer.CsdkGameInfoHealthService.FindCompilerInsideCsdkRoot(cleaned);
            if (!string.IsNullOrEmpty(matchedCompiler))
            {
                string existingRoot = DeadlockPlayground.Importer.CsdkGameInfoHealthService.ResolveCsdkRootFromCompilerExe(CurrentResourceCompilerPath);
                if (string.IsNullOrEmpty(existingRoot) || !string.Equals(existingRoot, cleaned, StringComparison.OrdinalIgnoreCase))
                {
                    CurrentResourceCompilerPath = matchedCompiler;
                    config.SetValue("Paths", "ResourceCompilerPath", matchedCompiler);
                }
            }
        }

        config.Save(ConfigPath);
    }

    public void SaveResourceCompilerPath(string compilerPath)
    {
        string cleaned = DeadlockPlayground.Importer.CsdkGameInfoHealthService.CleanPathString(compilerPath);
        CurrentResourceCompilerPath = cleaned;

        var config = new ConfigFile();
        config.Load(ConfigPath);
        config.SetValue("Paths", "ResourceCompilerPath", cleaned);

        // Always keep CsdkPath synchronized with the selected resourcecompiler.exe so staging & -game never diverge
        if (!string.IsNullOrEmpty(cleaned) && File.Exists(cleaned))
        {
            string derivedRoot = DeadlockPlayground.Importer.CsdkGameInfoHealthService.ResolveCsdkRootFromCompilerExe(cleaned);
            if (!string.IsNullOrEmpty(derivedRoot))
            {
                CurrentCsdkPath = derivedRoot;
                config.SetValue("Paths", "CsdkPath", derivedRoot);
            }
        }
        else if (string.IsNullOrEmpty(cleaned))
        {
            CurrentCsdkPath = "";
            config.SetValue("Paths", "CsdkPath", "");
        }

        config.Save(ConfigPath);
    }

    public string ResolveResourceCompilerExe()
    {
        if (DeadlockPlayground.Importer.CsdkGameInfoHealthService.ResolveSynchronizedCompilerAndRoot(
                CurrentResourceCompilerPath,
                CurrentCsdkPath,
                CurrentGamePath,
                out string resolvedExe,
                out _,
                out _))
        {
            return resolvedExe;
        }

        return null;
    }

    public string ResolveSynchronizedCsdkRoot()
    {
        if (DeadlockPlayground.Importer.CsdkGameInfoHealthService.ResolveSynchronizedCompilerAndRoot(
                CurrentResourceCompilerPath,
                CurrentCsdkPath,
                CurrentGamePath,
                out _,
                out string resolvedRoot,
                out _))
        {
            return resolvedRoot;
        }

        return !string.IsNullOrEmpty(CurrentCsdkPath)
            ? DeadlockPlayground.Importer.CsdkGameInfoHealthService.NormalizeCsdkRootDirectory(CurrentCsdkPath)
            : "";
    }

    public static string TryResolveCsdk13CompilerUpgrade(string configuredCompilerPath, string configuredCsdkPath, string gamePath = null)
    {
        string cleanComp = DeadlockPlayground.Importer.CsdkGameInfoHealthService.CleanPathString(configuredCompilerPath);
        if (!string.IsNullOrEmpty(cleanComp) &&
            !DeadlockPlayground.Importer.CsdkGameInfoHealthService.IsLegacyCsdk12Path(cleanComp) &&
            File.Exists(cleanComp))
        {
            return Path.GetFullPath(cleanComp);
        }

        string upgraded = DeadlockPlayground.Importer.CsdkGameInfoHealthService.TryFindUpgradedCsdk13Compiler(cleanComp, configuredCsdkPath, gamePath);
        return !string.IsNullOrEmpty(upgraded) ? upgraded : null;
    }

    public async Task<string> AutoDetectDeadlockPathAsync()
    {
        return await Task.Run(AutoDetectDeadlockPath).ConfigureAwait(false);
    }

    /// <summary>
    /// Synchronous auto-detection (registry + libraryfolders.vdf). Safe to call from any thread;
    /// never touches the Godot synchronization context.
    /// </summary>
    public string AutoDetectDeadlockPath()
    {
        StartupDiagnosticTracker.Log("GamePathManager: auto-detect start");
        string detected = AutoDetectDeadlockPathCore();
        StartupDiagnosticTracker.Log($"GamePathManager: auto-detect end (result='{detected ?? "<null>"}')");
        return detected;
    }

    private string AutoDetectDeadlockPathCore()
    {
        {
            try
            {
                // 1. Find Steam installation path via Registry (Windows specific)
                string steamPath = "";
                if (OperatingSystem.IsWindows())
                {
                    string[] defaultPaths = {
                        @"C:\Program Files (x86)\Steam",
                        @"C:\Program Files\Steam"
                    };

                    foreach (var path in defaultPaths)
                    {
                        if (Directory.Exists(path))
                        {
                            steamPath = path;
                            break;
                        }
                    }

                    #pragma warning disable CA1416 // Validate platform compatibility
                    try
                    {
                        using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam") ?? 
                                       Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam"))
                        {
                            if (key != null)
                            {
                                var val = key.GetValue("InstallPath") as string;
                                if (!string.IsNullOrEmpty(val) && Directory.Exists(val))
                                {
                                    steamPath = val;
                                }
                            }
                        }
                    }
                    catch { /* Ignore registry errors */ }
                    #pragma warning restore CA1416
                }
                else if (OperatingSystem.IsLinux())
                {
                    steamPath = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".local/share/Steam");
                }
                
                if (string.IsNullOrEmpty(steamPath) || !Directory.Exists(steamPath))
                    return null;

                // 2. Check main steam path
                if (ValidateDeadlockPath(steamPath))
                    return Path.Combine(steamPath, "steamapps", "common", "Deadlock");

                // 3. Parse libraryfolders.vdf
                string vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdfPath))
                {
                    string content = File.ReadAllText(vdfPath);
                    // Match "path" "C:\\SteamLibrary"
                    var matches = Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\"");
                    foreach (Match m in matches)
                    {
                        if (m.Groups.Count > 1)
                        {
                            // VDF escapes backslashes
                            string libPath = m.Groups[1].Value.Replace("\\\\", "\\");
                            if (ValidateDeadlockPath(libPath))
                            {
                                return Path.Combine(libPath, "steamapps", "common", "Deadlock");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[GamePathManager] Auto-detect failed: {ex.Message}");
            }
            return null;
        }
    }

    public bool ValidateDeadlockPath(string baseLibraryPath)
    {
        // baseLibraryPath could be a steam library root OR the deadlock folder itself.
        string fullPath = Path.Combine(baseLibraryPath, DeadlockRelativePath);
        if (File.Exists(fullPath)) return true;

        string directPath = Path.Combine(baseLibraryPath, "game/citadel/pak01_dir.vpk");
        if (File.Exists(directPath)) return true;

        return false;
    }
}
