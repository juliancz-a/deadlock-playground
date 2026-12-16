using Godot;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using ValveResourceFormat;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;
using System.Threading.Tasks;
using DeadlockPlayground.Tools;
using DeadlockPlayground.Materials;
using DeadlockPlayground.Catalog;
using DeadlockPlayground.Addons;
using DeadlockPlayground.Animation;
using ValvePak;

public partial class VpkLoaderTest : Node3D
{
    [Signal]
    public delegate void LoadStartedEventHandler();
    [Signal]
    public delegate void LoadProgressEventHandler(string message);
    [Signal]
    public delegate void LoadFinishedEventHandler();
    [Signal]
    public delegate void HeroLoadedEventHandler(Node3D heroNode);
    [Signal]
    public delegate void HeroUnloadedEventHandler();

	[Export]
	public PackedScene PoseEditorScene;
	
	[Export]
	public string VpkPath = "";

	[Export]
	public string AddonVpkPath { get; set; } = "";

	public string ActiveAddonVpkPath => AddonVpkPath;
	public DeadlockHeroEntry LastLoadedHeroEntry { get; private set; }
	public DeadlockHeroEntry BaseHeroEntry { get; private set; }
	public bool IsExtraModelLoaded { get; private set; }
	public bool IsEnvironmentModelLoaded { get; private set; }
	public EnvironmentModelEntry LastLoadedEnvironmentEntry { get; private set; }
	public List<EnvironmentModelEntry> CurrentPropBreakPieces { get; private set; } = new();
	public EnvironmentModelEntry ParentFullPropEntry { get; private set; }
	public List<string> CurrentPropAmbientParticles { get; private set; } = new();
	public string LastLoadedVmdlPath { get; private set; }
	public string LastLoadedHeroKey { get; private set; }
	public string LastLoadedDisplayName { get; private set; }
	public AddonModInfo ActiveAddonInfo { get; set; }

	[Export]
	public string HeroName = "viper";
	public string HeroModelName = "viper";

    private Node3D _currentHeroNode;
    public Node3D CurrentHeroNode => _currentHeroNode;
    private PoseEditorUI _currentPoseEditor;

    private ValveResourceFormat.Resource _currentVrfResource;
    private Model _currentVrfModel;
    public Model CurrentVrfModel => _currentVrfModel;
    private IFileLoader _currentFileLoader;
    public IFileLoader CurrentFileLoader => _currentFileLoader;

    public static VpkLoaderTest ActiveInstance { get; private set; }
    private readonly object _addonLock = new();

    private Package _basePackage;
    private Package _corePackage;
    private Package _addonPackage;
    public Package AddonPackage => _addonPackage;

    public void EnsureVpkPathResolved()
    {
        if (!string.IsNullOrEmpty(VpkPath) && File.Exists(VpkPath))
        {
            return;
        }

        string resolved = DeadlockPlayground.Particles.HeroParticleService.ResolveVpkPath();
        if (!string.IsNullOrEmpty(resolved) && File.Exists(resolved))
        {
            VpkPath = resolved;
        }
    }

    public Package GetOrCreateBasePackage()
    {
        if (_basePackage != null) return _basePackage;
        EnsureVpkPathResolved();
        if (File.Exists(VpkPath))
        {
            try
            {
                _basePackage = new Package();
                _basePackage.Read(VpkPath);
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[VpkLoader] Failed to read base package '{VpkPath}': {ex.Message}");
                _basePackage?.Dispose();
                _basePackage = null;
            }
        }
        return _basePackage;
    }

    public Package GetOrCreateCorePackage()
    {
        if (_corePackage != null) return _corePackage;
        EnsureVpkPathResolved();
        if (!string.IsNullOrEmpty(VpkPath))
        {
            try
            {
                string citadelDir = Path.GetDirectoryName(VpkPath);
                string gameDir = Path.GetDirectoryName(citadelDir);
                if (!string.IsNullOrEmpty(gameDir))
                {
                    string coreVpk = Path.Combine(gameDir, "core", "pak01_dir.vpk");
                    if (File.Exists(coreVpk))
                    {
                        _corePackage = new Package();
                        _corePackage.Read(coreVpk);
                        DeadlockPlayground.Materials.Source2TextureLoader.CorePackage = _corePackage;
                        GD.Print($"[VpkLoader] Successfully mounted Source 2 core package: '{coreVpk}'");
                    }
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[VpkLoader] Failed to read core package: {ex.Message}");
                _corePackage?.Dispose();
                _corePackage = null;
            }
        }
        return _corePackage;
    }

    public IFileLoader GetOrCreateFileLoader()
    {
        if (_currentFileLoader != null) return _currentFileLoader;

        var basePkg = GetOrCreateBasePackage();
        var corePkg = GetOrCreateCorePackage();

        IFileLoader composite = null;
        if (basePkg != null)
        {
            IFileLoader baseLoader = new GameFileLoader(basePkg, "");
            if (corePkg != null)
            {
                IFileLoader coreLoader = new GameFileLoader(corePkg, "");
                composite = new DualLayerGameFileLoader(baseLoader, coreLoader);
            }
            else
            {
                composite = baseLoader;
            }
        }
        else if (corePkg != null)
        {
            composite = new GameFileLoader(corePkg, "");
        }

        if (composite != null && !string.IsNullOrEmpty(AddonVpkPath) && File.Exists(AddonVpkPath))
        {
            lock (_addonLock)
            {
                try
                {
                    _addonPackage?.Dispose();
                    _addonPackage = new Package();
                    var fs = new FileStream(AddonVpkPath, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    _addonPackage.SetFileName(AddonVpkPath);
                    _addonPackage.Read(fs);
                    IFileLoader addonLoader = new GameFileLoader(_addonPackage, "");
                    _currentFileLoader = new DualLayerGameFileLoader(addonLoader, composite);
                }
                catch
                {
                    _addonPackage?.Dispose();
                    _addonPackage = null;
                    _currentFileLoader = composite;
                }
            }
        }
        else
        {
            _currentFileLoader = composite;
        }

        return _currentFileLoader;
    }

    public List<DeadlockPlayground.Tools.DeadlockAnimLoader.AnimSequenceInfo> CurrentHeroAnimations { get; private set; } = new();

    public Godot.Animation DecodeAnimation(
        DeadlockPlayground.Tools.DeadlockAnimLoader.AnimSequenceInfo info,
        Skeleton3D skeleton,
        AnimationPlayer animPlayer,
        DeadlockPlayground.Tools.DeadlockAnimLoader.AnimSequenceInfo idleInfo = null,
        string targetAnimName = null,
        bool inPlace = true)
    {
        if (_currentVrfModel == null || info == null || skeleton == null || animPlayer == null) return null;
        return DeadlockPlayground.Tools.DeadlockAnimLoader.DecodeAnimationToGodot(info, skeleton, animPlayer, _currentVrfModel, GetOrCreateFileLoader(), idleInfo, targetAnimName, inPlace);
    }

	private void EmitLoadProgress(string msg)
	{
		EmitSignal(SignalName.LoadProgress, msg);
	}

	/// <summary>
	/// Releases any open file handles on the currently mounted addon VPK
	/// so the file can be safely overwritten or moved during mod export.
	/// </summary>
	public void ReleaseAddonFileLocks()
	{
		lock (_addonLock)
		{
			_currentFileLoader = null;
			if (_addonPackage != null)
			{
				try
				{
					_addonPackage.Dispose();
				}
				catch { }
				_addonPackage = null;
			}
		}
	}

	/// <summary>
	/// Thread-safe static helper called by <c>SkinExporter</c> right before moving or overwriting
	/// an addon VPK in Priority Mode / Overwrite Mode so live preview handles never lock the file.
	/// </summary>
	public static void ReleaseAllAddonFileLocks()
	{
		var inst = ActiveInstance;
		if (inst != null && GodotObject.IsInstanceValid(inst))
		{
			inst.ReleaseAddonFileLocks();
		}
	}

	/// <summary>
	/// Updates the mounted <see cref="AddonVpkPath"/> if Priority Mode relocated the source mod VPK
	/// to a higher slot (e.g. pak26_dir.vpk -> pak29_dir.vpk) so subsequent edits/exports stay valid.
	/// </summary>
	public static void NotifyAddonVpkRelocated(string oldPath, string newPath)
	{
		var inst = ActiveInstance;
		if (inst == null || !GodotObject.IsInstanceValid(inst)) return;
		if (string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath)) return;
		if (!string.IsNullOrWhiteSpace(inst.AddonVpkPath) &&
			string.Equals(Path.GetFullPath(inst.AddonVpkPath), Path.GetFullPath(oldPath), StringComparison.OrdinalIgnoreCase))
		{
			inst.AddonVpkPath = newPath;
			if (inst.ActiveAddonInfo != null)
				inst.ActiveAddonInfo.FilePath = newPath;
		}
	}

	public void SetActiveAddon(string addonVpkPath, AddonModInfo modInfo = null)
	{
		AddonVpkPath = addonVpkPath ?? "";
		ActiveAddonInfo = modInfo;
		ReleaseAddonFileLocks();
		GD.Print($"[VpkLoader] Active Addon set to: {(string.IsNullOrEmpty(AddonVpkPath) ? "None (Vanilla)" : Path.GetFileName(AddonVpkPath))}");
	}

	public async Task ReloadCurrentHeroAsync()
	{
		if (LastLoadedHeroEntry != null)
		{
			await LoadHeroModelAsync(LastLoadedHeroEntry);
		}
		else if (!string.IsNullOrEmpty(LastLoadedVmdlPath))
		{
			await LoadModelInternalAsync(LastLoadedVmdlPath, LastLoadedHeroKey ?? HeroName, LastLoadedDisplayName ?? HeroName);
		}
	}

	private bool _clearHeroEditsOnNextLoad = false;

	/// <summary>
	/// Directly loads an addon model or texture-only mod without requiring prior vanilla hero selection.
	/// </summary>
	public async Task<Node3D> LoadAddonModelAsync(AddonModInfo modInfo, string explicitVmdlPath = null)
	{
		if (modInfo == null) return null;

		_clearHeroEditsOnNextLoad = true;
		SetActiveAddon(modInfo.FilePath, modInfo);

		// If package info is incomplete, inspect package directly to populate model, texture, animation and particle entries
		if (modInfo.ModelEntries.Count == 0 &&
			modInfo.TextureEntries.Count == 0 &&
			modInfo.AnimationEntries.Count == 0 &&
			modInfo.ParticleEntries.Count == 0 &&
			File.Exists(modInfo.FilePath))
		{
			var inspected = DeadlockAddonScanner.InspectAddonPackage(modInfo.FilePath);
			if (inspected != null)
			{
				modInfo = inspected;
				ActiveAddonInfo = inspected;
			}
		}

		// If non-model mod (TextureOnly, AnimationOnly, ParticleOnly, Mixed) with detected hero, load the corresponding hero from catalog
		if (modInfo.ModType == AddonModType.TextureOnly ||
			modInfo.ModType == AddonModType.AnimationOnly ||
			modInfo.ModType == AddonModType.ParticleOnly ||
			modInfo.ModType == AddonModType.Mixed)
		{
			var catalogEntry = !string.IsNullOrEmpty(modInfo.DetectedHeroCodename)
				? (DeadlockHeroCatalog.GetByCodename(modInfo.DetectedHeroCodename) ?? DeadlockHeroCatalog.ResolveHero(modInfo.DetectedHeroCodename))
				: null;

			catalogEntry ??= BaseHeroEntry;

			if (catalogEntry != null)
			{
				GD.Print($"[VpkLoader] Loading hero '{catalogEntry.DisplayName}' with addon ({modInfo.ModType}) from '{modInfo.FileName}'...");
				return await LoadHeroModelAsync(catalogEntry);
			}
		}

		// Full model mod or explicit model route
		string targetRoute = explicitVmdlPath;
		if (string.IsNullOrEmpty(targetRoute))
		{
			targetRoute = modInfo.ModelEntries.FirstOrDefault();
		}

		if (string.IsNullOrEmpty(targetRoute))
		{
			var fallbackHero = !string.IsNullOrEmpty(modInfo.DetectedHeroCodename)
				? (DeadlockHeroCatalog.GetByCodename(modInfo.DetectedHeroCodename) ?? DeadlockHeroCatalog.ResolveHero(modInfo.DetectedHeroCodename))
				: null;

			if (fallbackHero != null)
			{
				GD.Print($"[VpkLoader] No .vmdl_c in addon '{modInfo.FileName}', applying textures to hero '{fallbackHero.DisplayName}'...");
				return await LoadHeroModelAsync(fallbackHero);
			}

			GD.PrintErr($"[VpkLoader] No .vmdl_c found in addon '{modInfo.FileName}' to load.");
			return null;
		}

		string heroKey = !string.IsNullOrEmpty(modInfo.DetectedHeroCodename)
			? modInfo.DetectedHeroCodename
			: (DeadlockEnvironmentCatalog.IsEnvironmentVmdlPath(targetRoute)
				? DeadlockEnvironmentCatalog.BuildStableKey(targetRoute)
				: Path.GetFileNameWithoutExtension(targetRoute));

		string displayName = !string.IsNullOrEmpty(modInfo.DetectedHeroDisplayName)
			? $"{modInfo.DetectedHeroDisplayName} (Addon)"
			: (modInfo.DisplayTitle ?? Path.GetFileNameWithoutExtension(targetRoute));

		if (DeadlockEnvironmentCatalog.IsEnvironmentVmdlPath(targetRoute))
		{
			var envEntry = DeadlockEnvironmentCatalog.ResolveEntry(GetOrCreateBasePackage(), targetRoute)
			            ?? DeadlockEnvironmentCatalog.CreateAdHocEntry(targetRoute, displayName);
			return await LoadEnvironmentModelAsync(envEntry.VmdlRelativePath, displayName, envEntry.StableKey);
		}

		if (!string.IsNullOrEmpty(modInfo.DetectedHeroCodename))
		{
			LastLoadedHeroEntry = DeadlockHeroCatalog.GetByCodename(modInfo.DetectedHeroCodename);
		}
		else
		{
			LastLoadedHeroEntry = null;
		}

		IsEnvironmentModelLoaded = false;
		LastLoadedEnvironmentEntry = null;
		LastLoadedVmdlPath = targetRoute;
		LastLoadedHeroKey = heroKey;
		LastLoadedDisplayName = displayName;

		return await LoadModelInternalAsync(targetRoute, heroKey, displayName);
	}

	public override void _Ready()
	{
		ActiveInstance = this;
		// Don't auto-load, wait for UI to trigger
	}

	/// <summary>
	/// Loads a hero model using its explicit catalog entry.
	/// Handles arbitrary directory depths, folder name mismatches, and staging vs WIP models.
	/// </summary>
	public async Task<Node3D> LoadHeroModelAsync(DeadlockHeroEntry entry)
	{
		if (entry == null) return null;
		// 1. Cleanup and flush previous hero before overwriting hero metadata
		CleanupCurrentHero();

		LastLoadedHeroEntry = entry;
		BaseHeroEntry = entry;
		IsExtraModelLoaded = false;
		IsEnvironmentModelLoaded = false;
		LastLoadedEnvironmentEntry = null;
		CurrentPropBreakPieces.Clear();
		ParentFullPropEntry = null;
		CurrentPropAmbientParticles.Clear();
		LastLoadedVmdlPath = entry.VmdlRelativePath;
		LastLoadedHeroKey = entry.InternalCodename;
		LastLoadedDisplayName = entry.DisplayName;
		HeroName = entry.InternalCodename;
		HeroModelName = Path.GetFileNameWithoutExtension(entry.VmdlRelativePath);
		return await LoadModelInternalAsync(entry.VmdlRelativePath, entry.InternalCodename, entry.DisplayName);
	}

	/// <summary>
	/// Loads an extra or ability-specific 3D model (e.g. bookworm_dragon.vmdl_c, summons, turrets).
	/// Cleans up any previously loaded model, displays the extra model in the 3D viewport,
	/// and emits HeroLoaded to automatically populate Painter Tab and Submesh Visibility.
	/// </summary>
	public async Task<Node3D> LoadExtraModelAsync(string vmdlPath, string heroKey, string displayName)
	{
		if (string.IsNullOrEmpty(vmdlPath)) return null;
		// 1. Cleanup and flush previous hero before overwriting hero metadata
		CleanupCurrentHero();

		LastLoadedVmdlPath = vmdlPath;
		LastLoadedHeroKey = heroKey ?? Path.GetFileNameWithoutExtension(vmdlPath);
		LastLoadedDisplayName = displayName ?? Path.GetFileNameWithoutExtension(vmdlPath);
		LastLoadedHeroEntry = null;
		IsExtraModelLoaded = true;
		IsEnvironmentModelLoaded = false;
		LastLoadedEnvironmentEntry = null;
		CurrentPropBreakPieces.Clear();
		ParentFullPropEntry = null;
		CurrentPropAmbientParticles.Clear();
		HeroName = LastLoadedHeroKey;
		HeroModelName = Path.GetFileNameWithoutExtension(vmdlPath);
		return await LoadModelInternalAsync(vmdlPath, LastLoadedHeroKey, LastLoadedDisplayName);
	}

	/// <summary>
	/// Loads an in-game environment or gameplay prop model (e.g., Soul Urn, Shop, Sinner's Sacrifice Vault,
	/// Basketball, Rejuvenator, Item Crates) into the main 3D stage for painting, sculpting, or 3D replacement.
	/// </summary>
	public Task<Node3D> LoadEnvironmentModelAsync(EnvironmentModelEntry entry)
	{
		if (entry == null || string.IsNullOrWhiteSpace(entry.VmdlRelativePath))
			return Task.FromResult<Node3D>(null);
		return LoadEnvironmentModelAsync(entry.VmdlRelativePath, entry.DisplayName, entry.StableKey);
	}

	public async Task<Node3D> LoadEnvironmentModelAsync(string vmdlPath, string displayName = null, string stableKey = null)
	{
		if (string.IsNullOrWhiteSpace(vmdlPath)) return null;
		CleanupCurrentHero();

		string normPath = DeadlockEnvironmentCatalog.NormalizeVmdlPath(vmdlPath);
		var resolvedEntry = DeadlockEnvironmentCatalog.ResolveEntry(GetOrCreateBasePackage(), normPath)
		                 ?? DeadlockEnvironmentCatalog.CreateAdHocEntry(normPath, displayName);
		string key = !string.IsNullOrWhiteSpace(stableKey) ? stableKey : resolvedEntry.StableKey;
		string title = !string.IsNullOrWhiteSpace(displayName) ? displayName : resolvedEntry.DisplayName;

		LastLoadedHeroEntry = null;
		BaseHeroEntry = null;
		IsExtraModelLoaded = false;
		IsEnvironmentModelLoaded = true;
		if (!resolvedEntry.IsBreakablePiece)
		{
			ParentFullPropEntry = null;
		}
		CurrentPropBreakPieces.Clear();
		CurrentPropAmbientParticles.Clear();
		LastLoadedEnvironmentEntry = resolvedEntry;
		LastLoadedVmdlPath = normPath;
		LastLoadedHeroKey = key;
		LastLoadedDisplayName = title;
		HeroName = key;
		HeroModelName = Path.GetFileNameWithoutExtension(normPath);

		var loaded = await LoadModelInternalAsync(normPath, key, title);
		if (loaded != null)
		{
			PopulateEnvironmentPropCompanions(_currentVrfResource, GetOrCreateBasePackage());
		}
		return loaded;
	}

	public async Task<Node3D> LoadEnvironmentBreakPieceAsync(EnvironmentModelEntry pieceEntry)
	{
		if (pieceEntry == null) return null;
		if (LastLoadedEnvironmentEntry != null && !LastLoadedEnvironmentEntry.IsBreakablePiece)
		{
			ParentFullPropEntry = LastLoadedEnvironmentEntry;
		}
		return await LoadEnvironmentModelAsync(pieceEntry);
	}

	public async Task<Node3D> RestoreParentFullPropAsync()
	{
		if (ParentFullPropEntry == null) return null;
		var target = ParentFullPropEntry;
		ParentFullPropEntry = null;
		return await LoadEnvironmentModelAsync(target);
	}

	private void PopulateEnvironmentPropCompanions(ValveResourceFormat.Resource vrfRes, Package basePkg)
	{
		CurrentPropBreakPieces.Clear();
		CurrentPropAmbientParticles.Clear();
		if (basePkg == null) return;

		try
		{
			var seenPieces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var seenParticles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			void ScanResourceRefs(ValveResourceFormat.Resource res)
			{
				var extRefs = res?.ExternalReferences?.ResourceRefInfoList;
				if (extRefs == null) return;

				foreach (var r in extRefs)
				{
					string refPath = r.Name?.Replace('\\', '/').TrimStart('/');
					if (string.IsNullOrWhiteSpace(refPath)) continue;

					if (refPath.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase) ||
					    refPath.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase))
					{
						string normC = refPath.EndsWith("_c", StringComparison.OrdinalIgnoreCase) ? refPath : refPath + "_c";
						string leaf = Path.GetFileNameWithoutExtension(normC);
						if ((leaf.StartsWith("piece", StringComparison.OrdinalIgnoreCase) || normC.Contains("/piece", StringComparison.OrdinalIgnoreCase)) &&
						    seenPieces.Add(normC))
						{
							var pe = DeadlockEnvironmentCatalog.ResolveEntry(basePkg, normC)
							      ?? DeadlockEnvironmentCatalog.CreateAdHocEntry(normC);
							if (pe != null) CurrentPropBreakPieces.Add(pe);
						}
					}
					else if (refPath.EndsWith(".vpcf", StringComparison.OrdinalIgnoreCase) ||
					         refPath.EndsWith(".vpcf_c", StringComparison.OrdinalIgnoreCase))
					{
						string normC = refPath.EndsWith("_c", StringComparison.OrdinalIgnoreCase) ? refPath : refPath + "_c";
						if (basePkg.FindEntry(normC) != null && seenParticles.Add(normC))
						{
							CurrentPropAmbientParticles.Add(normC);
						}
					}
				}
			}

			ScanResourceRefs(vrfRes);

			// If the active model came from a custom/addon VPK that stripped vanilla BreakPieceList or GameDataList refs,
			// also inspect the vanilla base VPK resource at LastLoadedVmdlPath so breakable pieces & ambient VFX remain available.
			if ((CurrentPropBreakPieces.Count == 0 || CurrentPropAmbientParticles.Count == 0) &&
			    !string.IsNullOrWhiteSpace(LastLoadedVmdlPath))
			{
				string normVmdl = LastLoadedVmdlPath.Replace('\\', '/').TrimStart('/');
				var baseEntry = basePkg.FindEntry(normVmdl);
				if (baseEntry != null)
				{
					basePkg.ReadEntry(baseEntry, out byte[] vanillaBytes);
					if (vanillaBytes != null && vanillaBytes.Length > 0)
					{
						using var vanillaRes = new ValveResourceFormat.Resource();
						using var ms = new MemoryStream(vanillaBytes);
						vanillaRes.Read(ms);
						ScanResourceRefs(vanillaRes);
					}
				}
			}

			CurrentPropBreakPieces.Sort((a, b) =>
				DeadlockPlayground.Importer.BreakableShatterEngine.ComparePieceModelPaths(
					a?.VmdlRelativePath ?? a?.FileName,
					b?.VmdlRelativePath ?? b?.FileName));
			if (CurrentPropBreakPieces.Count > 0 || CurrentPropAmbientParticles.Count > 0)
			{
				GD.Print($"[VpkLoader] Prop companions discovered: {CurrentPropBreakPieces.Count} breakable piece(s), {CurrentPropAmbientParticles.Count} ambient VFX.");
			}
		}
		catch (Exception ex)
		{
			GD.PrintErr($"[VpkLoader] PopulateEnvironmentPropCompanions warning: {ex.Message}");
		}
	}

	/// <summary>
	/// Lazily extracts and builds a standalone vanilla Deadlock hero/model Node3D in memory
	/// (with authentic Source 2 PBR materials) WITHOUT touching the active stage hero,
	/// animations, or workspace state. Caller owns the returned Node3D lifetime.
	/// </summary>
	public async Task<Node3D> LoadStandaloneVanillaModelAsync(
		string vmdlRelativePath,
		string heroCodename,
		Action<string> onProgress = null)
	{
		if (string.IsNullOrWhiteSpace(vmdlRelativePath)) return null;

		var basePackage = GetOrCreateBasePackage();
		if (basePackage == null)
		{
			GD.PrintErr("[VpkLoader] Cannot lazy-load vanilla model: base pak01_dir.vpk is not available.");
			return null;
		}

		string normalizedRoute = vmdlRelativePath.Replace('\\', '/').TrimStart('/');
		var entry = basePackage.FindEntry(normalizedRoute);
		if (entry == null)
		{
			GD.PrintErr($"[VpkLoader] Standalone vanilla model not found in VPK: '{normalizedRoute}'");
			return null;
		}

		string heroKey = string.IsNullOrWhiteSpace(heroCodename)
			? Path.GetFileNameWithoutExtension(normalizedRoute)
			: heroCodename;

		onProgress?.Invoke($"Extracting {heroKey} geometry from VPK...");

		byte[] glbBytes = null;
		Dictionary<string, List<string>> meshMaterialMap = null;

		try
		{
			await Task.Run(() =>
			{
				basePackage.ReadEntry(entry, out byte[] resourceData);
				using var resource = new ValveResourceFormat.Resource();
				using var stream = new MemoryStream(resourceData);
				resource.Read(stream);

				meshMaterialMap = BuildMeshMaterialMap(resource, basePackage);

				var fileLoader = new GameFileLoader(basePackage, entry.DirectoryName);
				var exporter = new GltfModelExporter(fileLoader)
				{
					ExportAnimations = false,
					AdaptTextures = true,
					ExportMaterials = false,
					ExportExtras = false
				};

				string tempGlbPath = Path.Combine(Path.GetTempPath(), $"donor_{heroKey}_{Guid.NewGuid():N}.glb");
				try
				{
					exporter.Export(resource, tempGlbPath);
					glbBytes = File.ReadAllBytes(tempGlbPath);
				}
				finally
				{
					if (File.Exists(tempGlbPath))
					{
						File.Delete(tempGlbPath);
					}
				}
			});
		}
		catch (Exception ex)
		{
			GD.PrintErr($"[VpkLoader] Failed to extract standalone vanilla model '{normalizedRoute}': {ex.Message}");
			return null;
		}

		if (glbBytes == null || glbBytes.Length == 0)
			return null;

		onProgress?.Invoke($"Resolving {heroKey} materials...");

		try
		{
			var gltfDoc = new GltfDocument();
			var gltfState = new GltfState();
			Error err = gltfDoc.AppendFromBuffer(glbBytes, "", gltfState);
			if (err != Error.Ok)
			{
				GD.PrintErr($"[VpkLoader] Failed to parse standalone vanilla GLB for '{heroKey}': {err}");
				return null;
			}

			var modelScene = gltfDoc.GenerateScene(gltfState) as Node3D;
			if (modelScene == null) return null;

			modelScene.Name = $"VanillaDonor_{heroKey}";
			ApplyMaterialsRecursively(modelScene, heroKey, basePackage, meshMaterialMap ?? new Dictionary<string, List<string>>(), null);
			DeadlockMaterialResolver.ApplyInitialSubmeshVisibility(modelScene, heroKey);
			ProceduralClothSolver.EnforceClothTwoSidedMaterials(modelScene);

			var skel = SearchSkeleton(modelScene);
			skel?.ResetBonePoses();

			GD.Print($"[VpkLoader] Lazy-loaded standalone vanilla model '{heroKey}' ({glbBytes.Length / 1024} KB).");
			return modelScene;
		}
		catch (Exception ex)
		{
			GD.PrintErr($"[VpkLoader] Failed to instantiate standalone vanilla model '{heroKey}': {ex.Message}");
			return null;
		}
	}

	public async Task LoadHeroAsync(string hero, string model)
	{
		var catalogEntry = DeadlockHeroCatalog.GetByCodename(hero) ??
		                   DeadlockHeroCatalog.GetByCodename(model) ??
		                   DeadlockHeroCatalog.ResolveHero(hero) ??
		                   DeadlockHeroCatalog.ResolveHero(model);
		if (catalogEntry != null)
		{
			await LoadHeroModelAsync(catalogEntry);
			return;
		}

		string internalRoute = hero.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
			? hero
			: $"models/heroes_staging/{hero}/{model}.vmdl_c";
		await LoadModelInternalAsync(internalRoute, hero, hero);
	}

	private async Task<Node3D> LoadModelInternalAsync(string internalRoute, string heroKey, string displayName)
	{
		HeroName = heroKey;
		HeroModelName = Path.GetFileNameWithoutExtension(internalRoute);
		EmitSignal(SignalName.LoadStarted);
		DeadlockPlayground.Core.StartupDiagnosticTracker.Log($"VpkLoader: loading '{displayName}' ({internalRoute})");
		EmitSignal(SignalName.LoadProgress, $"Reading archive for '{displayName}'...");

		// 1. Cleanup old hero completely
		CleanupCurrentHero();

		// Ensure addon mods selected from the Mod Picker always load cleanly without inheriting
		// previous vanilla or other-mod staged textures for the same hero.
		if (_clearHeroEditsOnNextLoad)
		{
			_clearHeroEditsOnNextLoad = false;
			DeadlockPlayground.Workspace.ModWorkspaceSession.Instance?.ClearHeroMaterialEdits(heroKey);
		}

		EnsureVpkPathResolved();

		if (!File.Exists(VpkPath))
		{
			GD.PrintErr($"No se encontró el archivo VPK en: {VpkPath}");
			EmitSignal(SignalName.LoadFinished);
			return null;
		}

		Package addonPackage = null;
		if (!string.IsNullOrWhiteSpace(AddonVpkPath) && File.Exists(AddonVpkPath))
		{
			try
			{
				addonPackage = new Package();
				addonPackage.Read(AddonVpkPath);
				GD.Print($"[VpkLoader] Active Addon VPK opened: {Path.GetFileName(AddonVpkPath)}");
			}
			catch (Exception ex)
			{
				GD.PrintErr($"[VpkLoader] Failed to open Addon VPK '{AddonVpkPath}': {ex.Message}");
				addonPackage?.Dispose();
				addonPackage = null;
			}
		}

		try
		{
			GD.Print($"[VpkLoader] Abriendo VPK para cargar '{displayName}' ({internalRoute})...");
			using var basePackage = new Package();
			basePackage.Read(VpkPath);

			string searchRoute = internalRoute.Replace('\\', '/');
			if (!searchRoute.EndsWith("_c")) searchRoute += "_c";

			PackageEntry entry = null;
			Package modelOwnerPackage = null;

			// Priority 1: Active Addon VPK
			if (addonPackage != null)
			{
				entry = FindModelEntry(addonPackage, searchRoute, heroKey, isAddon: true, addonDetectedHeroCodename: ActiveAddonInfo?.DetectedHeroCodename);
				if (entry != null)
				{
					modelOwnerPackage = addonPackage;
					GD.Print($"[VpkLoader] Injected model override from Addon VPK: {entry.DirectoryName}/{entry.FileName}.{entry.TypeName}");
				}
			}

			// Priority 2: Base Game VPK
			if (entry == null)
			{
				entry = FindModelEntry(basePackage, searchRoute, heroKey, isAddon: false);
				if (entry != null)
				{
					modelOwnerPackage = basePackage;
				}
			}

			if (entry == null)
			{
				GD.PrintErr($"No se encontró el modelo para '{internalRoute}' dentro del VPK.");
				EmitSignal(SignalName.LoadFinished);
				return null;
			}

			GD.Print($"Modelo encontrado: {entry.DirectoryName}/{entry.FileName}.{entry.TypeName} (Origen: {(modelOwnerPackage == addonPackage ? "Addon" : "Base")})");
			EmitSignal(SignalName.LoadProgress, $"Found model: {entry.FileName}.{entry.TypeName} ({(modelOwnerPackage == addonPackage ? "Addon" : "Base Game")})");

			byte[] glbBytes = null;
			Dictionary<string, List<string>> meshMaterialMap = null;
			IFileLoader fileLoader = null;

			EmitSignal(SignalName.LoadProgress, "Extracting Source 2 model and draw calls...");

			// Run heavy extraction and GLTF export in background thread
			await Task.Run(() => 
			{
				// 1. Extraemos y parseamos el recurso de Source 2
				modelOwnerPackage.ReadEntry(entry, out byte[] resourceData);
				using var resource = new ValveResourceFormat.Resource();
				using var stream = new MemoryStream(resourceData);
				resource.Read(stream);

				// 2. Extraemos el mapa mesh → materiales desde los draw calls del VMDL
				meshMaterialMap = BuildMeshMaterialMap(resource, modelOwnerPackage ?? basePackage);

				// 3. Exportamos a glTF 2.0 (GLB binario) sin pistas continuas pesadas (Zero-RAM Pose Mode)
				GD.Print("Generando GLB con VRF (Zero-RAM Pose Mode)...");
				SafeCallDeferredProgress("Compiling rigged glTF 2.0 geometry & bones...");

				if (addonPackage != null)
				{
					var primaryLoader = new GameFileLoader(addonPackage, entry.DirectoryName);
					var secondaryLoader = new GameFileLoader(basePackage, entry.DirectoryName);
					fileLoader = new DualLayerGameFileLoader(primaryLoader, secondaryLoader);
				}
				else
				{
					fileLoader = new GameFileLoader(basePackage, entry.DirectoryName);
				}

				var exporter = new GltfModelExporter(fileLoader)
				{
					ExportAnimations = true, // REQUIRED: Generates Skeleton3D, joints, skins, and inverse bind matrices
					ComposeAdditiveAnimations = true, // Composes additive sequences over bind pose so exported animations don't collapse to 0
					AdaptTextures = true,
					ExportMaterials = false,
					ExportExtras = false,
					ProgressReporter = new Progress<string>(msg =>
					{
						GD.Print($"[VRF] {msg}");
						SafeCallDeferredProgress(msg);
					})
				};

				// Pre-Export Pruning: Keep ExportAnimations = true, but filter down registered sequences
				// from ~80 to ~15-20 usable discrete action clips to keep GLB export under 1 second
				if (resource.DataBlock is Model vModel)
				{
					try
					{
						var allAnims = vModel.GetAllAnimations(fileLoader).ToList();

						var validAnims = allAnims.Where(a =>
						{
							if (DeadlockPlayground.Tools.DeadlockAnimLoader.IsBlacklisted(a.Name, a.IsAdditive, a.TargetSkeletonName)) return false;

							string n = a.Name.ToLowerInvariant();
							if (n.Contains("_nw") || n.Contains("_ne") || n.Contains("_sw") || n.Contains("_se") ||
							    n.EndsWith("_w") || n.EndsWith("_e") || n.EndsWith("_s")) return false;

							return true;
						}).ToList();

						var categorized = validAnims
							.GroupBy(a => DeadlockPlayground.Tools.DeadlockAnimLoader.ClassifyCategory(DeadlockPlayground.Tools.DeadlockAnimLoader.SanitizePoseName(a.Name), a.IsAdditive))
							.ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

						var selectedAnims = new List<ValveResourceFormat.ResourceTypes.ModelAnimation.AnimationBase>();

						// Environment/gameplay props (e.g. Sinner's Sacrifice Vault with big_hit_*, light_hit_*, orb_drop_*,
						// vault_death_*) do not use hero categories — preserve all distinct prop clips directly!
						if (IsEnvironmentModelLoaded || validAnims.Count <= 36)
						{
							var seenPropClips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
							foreach (var a in validAnims)
							{
								string cleanClip = DeadlockPlayground.Tools.DeadlockAnimLoader.SanitizePoseName(a.Name);
								if (seenPropClips.Add(cleanClip))
								{
									selectedAnims.Add(a);
									if (selectedAnims.Count >= 36) break;
								}
							}
						}
						else
						{
						// Idle clips (take up to 4, prioritized)
						if (categorized.TryGetValue("Idles & Stances", out var idles) || categorized.TryGetValue("Idle", out idles))
						{
							selectedAnims.AddRange(idles.OrderBy(a =>
							{
								string n = a.Name.ToLowerInvariant();
								if (n.Contains("stand_idle") || n.Contains("primary_idle") || n.Contains("ui_hero_select")) return 1;
								if (n.Contains("idle")) return 2;
								return 3;
							}).Take(4));
						}

						// Locomotion clips (walk, run, sprint, jump - take up to 4)
						if (categorized.TryGetValue("Locomotion", out var locos))
						{
							selectedAnims.AddRange(locos.OrderBy(a =>
							{
								string n = a.Name.ToLowerInvariant();
								if (n.Contains("run")) return 1;
								if (n.Contains("walk")) return 2;
								if (n.Contains("sprint")) return 3;
								return 4;
							}).Take(4));
						}

						// Traversal clips (jump, zipline, mantle, air - take up to 3)
						if (categorized.TryGetValue("Traversal & Zipline", out var traversals))
						{
							selectedAnims.AddRange(traversals.Take(3));
						}

						// Combat clips (shoot, reload, melee, aim - take up to 4)
						if (categorized.TryGetValue("Combat & Attacks", out var combats) || categorized.TryGetValue("Combat", out combats))
						{
							selectedAnims.AddRange(combats.OrderBy(a =>
							{
								string n = a.Name.ToLowerInvariant();
								if (n.Contains("shoot") || n.Contains("fire")) return 1;
								if (n.Contains("reload")) return 2;
								if (n.Contains("melee")) return 3;
								return 4;
							}).Take(4));
						}

						// Abilities clips (take up to 3)
						if (categorized.TryGetValue("Abilities & Magic", out var abilities) || categorized.TryGetValue("Abilities", out abilities))
						{
							selectedAnims.AddRange(abilities.Take(3));
						}

						// Emotes & Expressions (take up to 3)
						if (categorized.TryGetValue("Emotes & Taunts", out var emotes) || categorized.TryGetValue("Emotes & Expressions", out emotes))
						{
							selectedAnims.AddRange(emotes.Take(3));
						}

						// Reactions (take up to 2)
						if (categorized.TryGetValue("Reactions & Status", out var reactions) || categorized.TryGetValue("Reactions", out reactions))
						{
							selectedAnims.AddRange(reactions.Take(2));
						}
						}

						// Fallback if none matched
						if (selectedAnims.Count == 0 && validAnims.Count > 0)
						{
							selectedAnims = validAnims.Take(10).ToList();
						}

						foreach (var a in selectedAnims)
						{
							string raw = a.Name;
							string clean = raw.Replace('\\', '/');
							string withoutExt = Path.ChangeExtension(clean, null);
							exporter.AnimationFilter.Add(raw);
							exporter.AnimationFilter.Add(clean);
							exporter.AnimationFilter.Add("@" + clean);
							exporter.AnimationFilter.Add(withoutExt);
							exporter.AnimationFilter.Add(Path.GetFileName(clean));
							exporter.AnimationFilter.Add(Path.GetFileName(withoutExt));
						}

						GD.Print($"[VRF] Pre-export pruning: registered {selectedAnims.Count} discrete high-value sequences in AnimationFilter.");
					}
					catch (Exception ex)
					{
						GD.PrintErr($"[VRF] Error populating animation filter: {ex.Message}");
					}
				}

				string tempGlbPath = Path.Combine(Path.GetTempPath(), $"{heroKey}_{Guid.NewGuid():N}.glb");
				try
				{
					exporter.Export(resource, tempGlbPath);
					glbBytes = File.ReadAllBytes(tempGlbPath);
				}
				finally
				{
					if (File.Exists(tempGlbPath))
					{
						File.Delete(tempGlbPath);
					}
				}
			});

		if (glbBytes != null)
		{
			GD.Print($"GLB generado con éxito ({glbBytes.Length / (1024 * 1024)} MB). Importando a Godot...");
			EmitSignal(SignalName.LoadProgress, "Importing 3D skeleton and mesh parts into Godot...");
			
			// Clean up previous VRF resource if active
			_currentVrfResource?.Dispose();
			_currentVrfResource = null;
			_currentVrfModel = null;
			_currentFileLoader = fileLoader;

			modelOwnerPackage.ReadEntry(entry, out byte[] modelData);
			var modelRes = new ValveResourceFormat.Resource();
			var ms = new MemoryStream(modelData);
			modelRes.Read(ms);
			var vrfModel = modelRes.DataBlock as Model;
			_currentVrfResource = modelRes;
			_currentVrfModel = vrfModel;

			// Index sequence metadata without decoding frames (Source 2 Viewer VRF pattern)
			CurrentHeroAnimations = DeadlockPlayground.Tools.DeadlockAnimLoader.IndexAnimations(vrfModel, fileLoader);

			// If a custom-model mod .vmdl_c only carries a stub bind_idle_ref AnimationList (or stripped AnimGraph2),
			// fall back to indexing the vanilla hero's animations from basePackage so Pose / Player tab stays populated.
			if (addonPackage != null && (CurrentHeroAnimations == null || CurrentHeroAnimations.Count < 5) && basePackage != null)
			{
				try
				{
					var vanillaEntry = FindModelEntry(basePackage, searchRoute, heroKey, isAddon: false);
					if (vanillaEntry != null)
					{
						using var vanRes = new ValveResourceFormat.Resource();
						using var vanStream = basePackage.GetMemoryMappedStreamIfPossible(vanillaEntry);
						vanRes.Read(vanStream);
						if (vanRes.DataBlock is Model vanModel)
						{
							var vanLoader = new GameFileLoader(basePackage, vanillaEntry.DirectoryName);
							var vanAnims = DeadlockPlayground.Tools.DeadlockAnimLoader.IndexAnimations(vanModel, vanLoader);
							if (vanAnims != null && vanAnims.Count > (CurrentHeroAnimations?.Count ?? 0))
							{
								CurrentHeroAnimations = vanAnims;
								GD.Print($"[VpkLoaderTest] Mod '{heroKey}' yielded few animations; restored {vanAnims.Count} animations from vanilla '{vanillaEntry.GetFullPath()}'.");
							}
						}
					}
				}
				catch (Exception animFbEx)
				{
					GD.PrintErr($"[VpkLoaderTest] Vanilla animation fallback warning for '{heroKey}': {animFbEx.Message}");
				}
			}

			EmitSignal(SignalName.LoadProgress, "Resolving hero materials and compiling PBR shaders...");
			InstantiateInScene(glbBytes, heroKey, basePackage, meshMaterialMap, vrfModel, entry.DirectoryName, addonPackage);
			EmitSignal(SignalName.LoadProgress, $"Finished loading {displayName}.");
		}

		EmitSignal(SignalName.LoadFinished);
		return _currentHeroNode;
		}
		finally
		{
			_currentFileLoader = null;
			addonPackage?.Dispose();
		}
	}

    private void CleanupCurrentHero()
    {
        SceneTree tree = IsInsideTree() ? GetTree() : null;
        var paintTab = (tree?.Root?.FindChild("PaintTab", true, false) 
                     ?? tree?.Root?.FindChild("PaintTabUI", true, false)) as global::PaintTabUI;
        paintTab?.FlushActiveChangesToWorkspace(true);

        EmitSignal(SignalName.HeroUnloaded);

        if (_currentPoseEditor != null)
        {
            _currentPoseEditor.QueueFree();
            _currentPoseEditor = null;
        }

        if (_currentHeroNode != null)
        {
            var animPlayer = SearchAnimationPlayer(_currentHeroNode);
            if (animPlayer != null)
            {
                DeadlockAnimLoader.ClearAnimationLibrary(animPlayer);
            }
            DeadlockPlayground.Particles.ModelAttachmentRegistry.ClearHeroAttachments(_currentHeroNode);
            DeadlockAnimLoader.ClearHeroPoses(_currentHeroNode);
            DisposeNodeRecursively(_currentHeroNode);
            _currentHeroNode.GetParent()?.RemoveChild(_currentHeroNode);
            _currentHeroNode.QueueFree();
            _currentHeroNode = null;
        }

        CurrentHeroAnimations.Clear();
        _currentVrfResource?.Dispose();
        _currentVrfResource = null;
        _currentVrfModel = null;
        _currentFileLoader = null;

        // Unload active particle effect and badge
        var stage = tree?.Root?.FindChild("ParticleStage3D", true, false) as DeadlockPlayground.Particles.ParticleStage3D;
        stage?.UnloadActiveParticle();
        var badge = tree?.Root?.FindChild("ActiveParticleBadge", true, false) as DeadlockPlayground.UI.ActiveParticleBadgeUI;
        badge?.HideBadge();

        // Clean texture cache so reloading a hero or switching heroes never accesses disposed texture objects
        Source2MaterialHelper.cleanCache();

        // Force Garbage Collection to clean up VRF memory dumps
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    private void DisposeNodeRecursively(Node node)
    {
        if (node is MeshInstance3D mi && mi.Mesh != null)
        {
            for (int i = 0; i < mi.Mesh.GetSurfaceCount(); i++)
            {
                var mat = mi.GetSurfaceOverrideMaterial(i) ?? mi.Mesh.SurfaceGetMaterial(i);
                if (mat != null)
                {
                    mat.Dispose();
                }
            }
            mi.Mesh.Dispose();
        }

        foreach (Node child in node.GetChildren())
        {
            DisposeNodeRecursively(child);
        }
    }
	/// Lee los draw calls de cada malla embebida en el VMDL para construir
	/// un mapa: nombre_de_malla → lista ordenada de rutas .vmat (una por superficie).
	/// </summary>
	private Dictionary<string, List<string>> BuildMeshMaterialMap(ValveResourceFormat.Resource modelResource, Package package = null)
	{
		var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

		if (modelResource.DataBlock is not Model model)
		{
			GD.PrintErr("[MaterialMap] El recurso no es un modelo VMDL.");
			return map;
		}

		void ExtractDrawCalls(ValveResourceFormat.ResourceTypes.Mesh mesh, string meshName)
		{
			var materials = new List<string>();
			var sceneObjects = mesh?.Data?.GetArray("m_sceneObjects");
			if (sceneObjects != null)
			{
				foreach (var sceneObj in sceneObjects)
				{
					var drawCalls = sceneObj.GetArray("m_drawCalls");
					if (drawCalls != null)
					{
						for (int d = 0; d < drawCalls.Count; d++)
						{
							string matPath = drawCalls[d].GetStringProperty("m_material");
							materials.Add(matPath);
						}
					}
				}
			}
			map[meshName] = materials;
			GD.Print($"[MaterialMap] Mesh '{meshName}': {materials.Count} superficie(s) → [{string.Join(", ", materials.Select(Path.GetFileNameWithoutExtension))}]");
		}

		foreach (var (mesh, meshIndex, meshName, _) in model.GetEmbeddedMeshes())
		{
			ExtractDrawCalls(mesh, meshName);
		}

		// Also inspect referenced external .vmesh_c files (common on environment/world props like shop_01 or crates)
		if (package != null)
		{
			foreach (var (_, refMeshPath, _) in model.GetReferenceMeshNamesAndLoD())
			{
				if (string.IsNullOrWhiteSpace(refMeshPath)) continue;
				string refNorm = refMeshPath.Replace('\\', '/').TrimStart('/');
				if (!refNorm.EndsWith("_c", StringComparison.OrdinalIgnoreCase)) refNorm += "_c";
				string refMeshName = Path.GetFileNameWithoutExtension(refNorm);
				if (map.ContainsKey(refMeshName)) continue;

				var refEntry = package.FindEntry(refNorm);
				if (refEntry == null) continue;
				try
				{
					package.ReadEntry(refEntry, out byte[] refBytes);
					using var refRes = new ValveResourceFormat.Resource { FileName = refNorm };
					using var refMs = new MemoryStream(refBytes, writable: false);
					refRes.Read(refMs);
					if (refRes.DataBlock is ValveResourceFormat.ResourceTypes.Mesh refMesh)
					{
						ExtractDrawCalls(refMesh, refMeshName);
					}
				}
				catch (Exception ex)
				{
					GD.PrintErr($"[MaterialMap] Failed to read referenced mesh '{refNorm}': {ex.Message}");
				}
			}
		}

		return map;
	}

	private void AutoFrameCameraForModel(Node3D modelScene)
	{
		if (modelScene == null || !GodotObject.IsInstanceValid(modelScene)) return;
		Aabb? acc = null;
		void WalkBounds(Node n, Transform3D parentXf)
		{
			Transform3D curXf = n is Node3D n3 ? parentXf * n3.Transform : parentXf;
			if (n is MeshInstance3D mi && mi.Mesh != null)
			{
				Aabb local = mi.Mesh.GetAabb();
				Vector3 p = local.Position;
				Vector3 s = local.Size;
				for (int c = 0; c < 8; c++)
				{
					Vector3 pt = curXf * new Vector3(
						p.X + ((c & 1) != 0 ? s.X : 0f),
						p.Y + ((c & 2) != 0 ? s.Y : 0f),
						p.Z + ((c & 4) != 0 ? s.Z : 0f));
					acc = acc.HasValue ? acc.Value.Expand(pt) : new Aabb(pt, Vector3.Zero);
				}
			}
			foreach (Node ch in n.GetChildren())
				WalkBounds(ch, curXf);
		}
		WalkBounds(modelScene, Transform3D.Identity);
		if (!acc.HasValue || acc.Value.Size.LengthSquared() < 1e-6f) return;

		var orbitCam = GetTree()?.Root?.FindChild("OrbitCamera", true, false) as OrbitCamera;
		if (orbitCam == null) return;

		Aabb aabb = acc.Value;
		Vector3 center = aabb.Position + aabb.Size * 0.5f;
		float radius = MathF.Max(aabb.Size.Length() * 0.5f, 0.08f);
		float idealZoom = Mathf.Clamp(radius * 2.65f, 0.45f, 16.0f);
		orbitCam.RecenterOnTarget(center, idealZoom);
	}

	private void InstantiateInScene(byte[] glbBytes, string hero, Package package, Dictionary<string, List<string>> meshMaterialMap, Model vrfModel, string vmdlDirectory, Package addonPackage = null)
	{
		try
		{
			var gltfDoc = new GltfDocument();
			var gltfState = new GltfState();

			// Parseamos el buffer GLB
			Error err = gltfDoc.AppendFromBuffer(glbBytes, "", gltfState);
			if (err != Error.Ok)
			{
				GD.PrintErr($"Error de Godot al parsear el buffer GLTF: {err}");
				return;
			}

			// Generamos los nodos 3D (MeshInstance3D, Skeleton3D, etc.)
			Node3D modelScene = (Node3D)gltfDoc.GenerateScene(gltfState);
			modelScene.Name = IsEnvironmentModelLoaded
				? $"Env_{HeroModelName}"
				: $"Hero_{hero}";
			modelScene.SetMeta("ModelKind", IsEnvironmentModelLoaded ? "EnvironmentProp" : (IsExtraModelLoaded ? "HeroExtraModel" : "Hero"));
			modelScene.SetMeta("TargetVmdlPath", LastLoadedVmdlPath ?? "");
			modelScene.SetMeta("HeroId", LastLoadedHeroKey ?? hero ?? "");
			modelScene.SetMeta("HeroDisplayName", LastLoadedDisplayName ?? hero ?? "");

			// [MOD MERGE SUPPORT] Stamp the source addon VPK path on the hero root node
			if (!string.IsNullOrWhiteSpace(AddonVpkPath) && File.Exists(AddonVpkPath))
			{
				modelScene.SetMeta("SourceAddonVpkPath", AddonVpkPath);
				if (DeadlockPlayground.Workspace.ModWorkspaceSession.Instance != null)
				{
					DeadlockPlayground.Workspace.ModWorkspaceSession.Instance.RegisterHeroSourceAddonVpk(hero, LastLoadedDisplayName ?? hero, AddonVpkPath);
				}
			}

			_currentHeroNode = modelScene;

			// Register authoritative Model Attachments for data-driven particle sockets
			DeadlockPlayground.Particles.ModelAttachmentRegistry.RegisterAttachments(modelScene, vrfModel);

			AddChild(modelScene);
			GD.Print($"¡Héroe '{hero}' instanciado en el Viewport con éxito!");

			GD.Print("Malla instanciada. Enlazando materiales por submalla...");
			ApplyMaterialsRecursively(modelScene, hero, package, meshMaterialMap, addonPackage);

			// Apply initial submesh visibility rules (hero-only: e.g. Viscous core/body, hair, weapons)
			if (!IsEnvironmentModelLoaded)
			{
				ApplyDefaultMeshGroupVisibility(modelScene, vrfModel);
				DeadlockMaterialResolver.ApplyInitialSubmeshVisibility(modelScene, hero);
				// Ensure two-sided rendering on character clothing so inner fabric is never culled
				ProceduralClothSolver.EnforceClothTwoSidedMaterials(modelScene);
			}
			else
			{
				AutoFrameCameraForModel(modelScene);
			}

			// Note: Retargeted, clean poses were exported directly into glTF AnimationPlayer by VRF.
			// DeadlockAnimLoader.LoadHeroPoses is bypassed here so it does not clear AnimationPlayer or push unretargeted raw bone frames.

			// Buscamos si generó el Skeleton3D para confirmar que vino riggeado
			var skeleton = SearchSkeleton(modelScene);
			var animPlayer = SearchAnimationPlayer(modelScene);
			if (skeleton != null)
			{
				GD.Print($"Skeleton detectado con éxito: {skeleton.GetBoneCount()} huesos encontrados.");
				StampVanillaMeshDeformBoneMetadata(skeleton, vrfModel, package, LastLoadedVmdlPath);
				ProceduralClothSolver.EnsureClothingBonesParented(skeleton);
				if (vrfModel != null && (vrfModel.BoneConstraints.Count > 0 || (vrfModel.GetEmbeddedPhys()?.FeModel?.JiggleBones.Length ?? 0) > 0))
				{
					var constraintDriver = new Source2BoneConstraintDriver
					{
						Name = "Source2BoneConstraintDriver",
						ProcessPriority = 50
					};
					modelScene.AddChild(constraintDriver);
					constraintDriver.Initialize(vrfModel, skeleton, modelScene);
					constraintDriver.EvaluateNow(0f);
					GD.Print($"[Constraints] Attached Source2BoneConstraintDriver ({constraintDriver.ConstraintCount} constraints, {constraintDriver.JiggleBoneCount} jiggle bones).");
				}
				StageAddonAnimationsToWorkspace(hero, vrfModel, skeleton, animPlayer, addonPackage);
			}

			EmitSignal(SignalName.HeroLoaded, modelScene);
			DeadlockPlayground.Painter.SkinLayerManager.RunHeroMaterialAudit(modelScene);

		if (skeleton != null)
		{
			
			// Instanciar y configurar la UI del Pose Editor legacy si está explícitamente asignada
			if (PoseEditorScene != null)
			{
				var instancedNode = PoseEditorScene.Instantiate();
				var poseEditor = instancedNode as PoseEditorUI;
				
				if (poseEditor != null)
				{
					poseEditor.Name = "PoseEditorUI";
					_currentPoseEditor = poseEditor;
					AddChild(poseEditor);
					poseEditor.SetSkeleton(skeleton);
					if (animPlayer != null)
					{
						poseEditor.SetAnimationPlayer(animPlayer);
					}

					var gizmoManager = new SkeletonGizmoManager();
					gizmoManager.Name = "SkeletonGizmoManager";
					gizmoManager.TargetSkeleton = skeleton;
					gizmoManager.UIManager = poseEditor;
					skeleton.AddChild(gizmoManager);
				}
				else
				{
					GD.PrintErr("ERROR: The PoseEditorScene does not have the 'PoseEditorUI.cs' script attached to its root node!");
					instancedNode.QueueFree();
				}
			}
		}
		else
		{
			GD.Print("Aviso: No se detectó un Skeleton3D en la raíz de la malla generada.");
		}
		}
		catch (Exception ex)
		{
			GD.PrintErr($"[InstantiateInScene Crash]: {ex.Message}\n{ex.StackTrace}");
		}
	}

	/// <summary>
	/// Stamps authoritative vanilla <c>ModelSkeletonBoneFlags.Mesh</c> metadata onto <paramref name="skeleton"/>
	/// (always consulting the vanilla <paramref name="basePackage"/> <c>.vmdl_c</c> when available so previously
	/// modded addon VPKs do not pollute bone flags). Prevents auto-rigging and Weight Paint Subtract from
	/// falling back onto non-mesh rig/Maya conversion root bones (such as <c>root</c> on Sinner's Sacrifice Vault,
	/// whose <c>.vmdl_c</c> bind rotation differs by 120° from <c>.vnmskel</c>).
	/// </summary>
	private static void StampVanillaMeshDeformBoneMetadata(
		Skeleton3D skeleton,
		Model fallbackVrfModel,
		Package basePackage,
		string vmdlRelPath)
	{
		if (skeleton == null) return;
		Model authModel = fallbackVrfModel;
		ValveResourceFormat.Resource tempVanillaRes = null;
		try
		{
			if (basePackage != null && !string.IsNullOrWhiteSpace(vmdlRelPath))
			{
				string norm = vmdlRelPath.Replace('\\', '/').TrimStart('/');
				if (!norm.EndsWith("_c", StringComparison.OrdinalIgnoreCase)) norm += "_c";
				var baseEntry = basePackage.FindEntry(norm);
				if (baseEntry != null)
				{
					basePackage.ReadEntry(baseEntry, out byte[] bytes);
					tempVanillaRes = new ValveResourceFormat.Resource { FileName = norm };
					tempVanillaRes.Read(new MemoryStream(bytes, writable: false));
					if (tempVanillaRes.DataBlock is Model baseMdl && baseMdl.Skeleton?.Bones?.Length > 0)
						authModel = baseMdl;
				}
			}

			var vrfBones = authModel?.Skeleton?.Bones;
			if (vrfBones == null || vrfBones.Length == 0) return;

			var meshBoneSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var nonMeshBones = new List<string>();
			foreach (var b in vrfBones)
			{
				if (b == null || string.IsNullOrWhiteSpace(b.Name)) continue;
				if ((b.Flags & ValveResourceFormat.ModelSkeletonBoneFlags.Mesh) != 0)
					meshBoneSet.Add(b.Name);
				else
					nonMeshBones.Add(b.Name);
			}

			if (meshBoneSet.Count == 0) return;

			string primaryMeshBone = null;
			foreach (var b in vrfBones)
			{
				if (b == null || !meshBoneSet.Contains(b.Name)) continue;
				if (b.Parent == null || !meshBoneSet.Contains(b.Parent.Name))
				{
					primaryMeshBone = b.Name;
					break;
				}
			}
			primaryMeshBone ??= vrfBones.First(b => b != null && meshBoneSet.Contains(b.Name)).Name;

			skeleton.SetMeta("PrimaryVanillaMeshBone", primaryMeshBone);
			if (nonMeshBones.Count > 0)
				skeleton.SetMeta("NonMeshVanillaBones", nonMeshBones.ToArray());
		}
		catch (Exception ex)
		{
			GD.PrintErr($"[VpkLoader] StampVanillaMeshDeformBoneMetadata warning: {ex.Message}");
		}
		finally
		{
			tempVanillaRes?.Dispose();
		}
	}

	private void StageAddonAnimationsToWorkspace(string heroKey, Model vrfModel, Skeleton3D skeleton, AnimationPlayer animPlayer, Package addonPackage)
	{
		if (addonPackage == null || ActiveAddonInfo?.AnimationEntries == null || ActiveAddonInfo.AnimationEntries.Count == 0)
			return;

		var session = DeadlockPlayground.Workspace.ModWorkspaceSession.Instance;
		if (session == null || skeleton == null || animPlayer == null || CurrentHeroAnimations == null)
			return;

		string heroDisplayName = LastLoadedDisplayName ?? heroKey;
		string modelVpkPath = LastLoadedVmdlPath ?? "";

		var idleInfo = CurrentHeroAnimations.FirstOrDefault(a =>
			a.CleanName.Equals("stand_idle", StringComparison.OrdinalIgnoreCase) ||
			a.CleanName.Equals("idle", StringComparison.OrdinalIgnoreCase))
			?? CurrentHeroAnimations.FirstOrDefault(a => a.Category == "Idles & Stances" && !a.IsAdditive);

		foreach (var addonAnim in ActiveAddonInfo.AnimationEntries)
		{
			if (string.IsNullOrEmpty(addonAnim)) continue;
			string normPath = addonAnim.Replace('\\', '/').TrimStart('/');
			if (!normPath.EndsWith(".vnmclip_c", StringComparison.OrdinalIgnoreCase) &&
			    !normPath.EndsWith(".vnmclip", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			string clipFileName = Path.GetFileNameWithoutExtension(normPath);
			if (clipFileName.EndsWith(".vnmclip", StringComparison.OrdinalIgnoreCase))
				clipFileName = Path.GetFileNameWithoutExtension(clipFileName);

			var match = CurrentHeroAnimations.FirstOrDefault(a =>
				(!string.IsNullOrEmpty(a.VpkClipPath) && a.VpkClipPath.Replace('\\', '/').TrimStart('/').Equals(normPath, StringComparison.OrdinalIgnoreCase)) ||
				a.CleanName.Equals(clipFileName, StringComparison.OrdinalIgnoreCase) ||
				a.RawName.Equals(clipFileName, StringComparison.OrdinalIgnoreCase));

			if (match == null) continue;

			if (session.Manifest?.Heroes != null &&
			    session.Manifest.Heroes.TryGetValue(heroKey, out var hEntry) &&
			    hEntry.Assets.Any(ast => ast.Animations.Any(sa => sa.CleanName.Equals(match.CleanName, StringComparison.OrdinalIgnoreCase))))
			{
				continue;
			}

			var decodedAnim = DeadlockPlayground.Tools.DeadlockAnimLoader.DecodeAnimationToGodot(
				match, skeleton, animPlayer, vrfModel, _currentFileLoader, idleInfo, match.CleanName, inPlace: true);

			if (decodedAnim != null)
			{
				string targetVpkPath = !string.IsNullOrEmpty(match.VpkClipPath) ? match.VpkClipPath : normPath;
				session.StageAnimation(
					heroKey,
					heroDisplayName,
					modelVpkPath,
					match.RawName,
					match.CleanName,
					decodedAnim,
					match.Fps > 0 ? match.Fps : 30f,
					skeleton,
					targetVpkPath);
				GD.Print($"[VpkLoader] Staged addon animation '{match.CleanName}' -> '{targetVpkPath}' into ModWorkspaceSession.");
			}
		}
	}

	/// <summary>
	/// Recorre recursivamente los nodos buscando MeshInstance3D y les aplica
	/// los materiales según el mapa extraído del VMDL (draw calls).
	/// Prioriza addonPackage (Priority 1) sobre package base (Priority 2).
	/// </summary>
	private void ApplyMaterialsRecursively(Node node, string heroName, Package package, Dictionary<string, List<string>> meshMaterialMap, Package addonPackage = null)
	{
		if (node is MeshInstance3D meshInstance && meshInstance.Mesh != null)
		{
			// VRF nombra los nodos como ".body", ".head", etc.
			// Godot convierte el "." a "_" en nombres de nodo, así que quitamos ambos
			string meshName = meshInstance.Name.ToString().TrimStart('.', '_');

			// Match mesh name against embedded draw call material map
			if (!meshMaterialMap.TryGetValue(meshName, out var materialPaths))
			{
				foreach (var kvp in meshMaterialMap.OrderByDescending(k => k.Key.Length))
				{
					if (meshName.Equals(kvp.Key, StringComparison.OrdinalIgnoreCase) ||
						meshName.EndsWith(kvp.Key, StringComparison.OrdinalIgnoreCase) ||
						kvp.Key.EndsWith(meshName, StringComparison.OrdinalIgnoreCase) ||
						meshName.Contains(kvp.Key, StringComparison.OrdinalIgnoreCase) ||
						kvp.Key.Contains(meshName, StringComparison.OrdinalIgnoreCase))
					{
						materialPaths = kvp.Value;
						break;
					}
				}
			}

			if (!IsEnvironmentModelLoaded && materialPaths == null && meshName.Contains("jitter", StringComparison.OrdinalIgnoreCase))
			{
				foreach (var kvp in meshMaterialMap)
				{
					if (kvp.Key.Contains("jitter", StringComparison.OrdinalIgnoreCase) && kvp.Value != null && kvp.Value.Count > 0)
					{
						materialPaths = kvp.Value;
						break;
					}
				}
				if (materialPaths == null)
				{
					materialPaths = new List<string> { "models/heroes_wip/punkgoat/materials/punkgoat_border_jitter01.vmat" };
				}
			}

			// Wraith hand card: match mesh name, node parent hierarchy, or surface material names (hero-only)
			bool isCardMesh = !IsEnvironmentModelLoaded && (
			                  meshName.Contains("card", StringComparison.OrdinalIgnoreCase) ||
			                  meshName.Contains("deck", StringComparison.OrdinalIgnoreCase) ||
			                  node.Name.ToString().Contains("card", StringComparison.OrdinalIgnoreCase) ||
			                  (node.GetParent() != null && (
			                      node.GetParent().Name.ToString().Contains("card", StringComparison.OrdinalIgnoreCase) ||
			                      node.GetParent().Name.ToString().Contains("wraith_card", StringComparison.OrdinalIgnoreCase)
			                  )) ||
			                  (node.GetParent()?.GetParent() != null && (
			                      node.GetParent().GetParent().Name.ToString().Contains("card", StringComparison.OrdinalIgnoreCase) ||
			                      node.GetParent().GetParent().Name.ToString().Contains("wraith_card", StringComparison.OrdinalIgnoreCase)
			                  )));

			if (!IsEnvironmentModelLoaded && !isCardMesh && meshInstance.Mesh != null)
			{
				for (int s = 0; s < meshInstance.Mesh.GetSurfaceCount(); s++)
				{
					var sm = meshInstance.Mesh.SurfaceGetMaterial(s) ?? meshInstance.GetSurfaceOverrideMaterial(s);
					if (sm != null)
					{
						string sName = (sm.ResourceName + " " + sm.ResourcePath).ToLowerInvariant();
						if (sName.Contains("card") || sName.Contains("deck"))
						{
							isCardMesh = true;
							break;
						}
					}
				}
			}

			if (!IsEnvironmentModelLoaded && materialPaths == null && isCardMesh)
			{
				materialPaths = new List<string> { "models/heroes_wip/wraith/materials/wraith_cards.vmat" };
				GD.Print($"  [MaterialMap] Mapped card mesh '{meshName}' (parent: '{node.GetParent()?.Name}') to 'models/heroes_wip/wraith/materials/wraith_cards.vmat'");
			}

			// Lady Geist shawl fur shells (ghost_shawl_fur01-05, geist_fur, etc.): hero-only
			bool isFurOrShawlMesh = !IsEnvironmentModelLoaded && (
			                        meshName.Contains("fur", StringComparison.OrdinalIgnoreCase) ||
			                        meshName.Contains("shawl", StringComparison.OrdinalIgnoreCase) ||
			                        node.Name.ToString().Contains("fur", StringComparison.OrdinalIgnoreCase) ||
			                        node.Name.ToString().Contains("shawl", StringComparison.OrdinalIgnoreCase) ||
			                        (node.GetParent() != null && (
			                            node.GetParent().Name.ToString().Contains("fur", StringComparison.OrdinalIgnoreCase) ||
			                            node.GetParent().Name.ToString().Contains("shawl", StringComparison.OrdinalIgnoreCase)
			                        )) ||
			                        (node.GetParent()?.GetParent() != null && (
			                            node.GetParent().GetParent().Name.ToString().Contains("fur", StringComparison.OrdinalIgnoreCase) ||
			                            node.GetParent().GetParent().Name.ToString().Contains("shawl", StringComparison.OrdinalIgnoreCase)
			                        )));

			bool isFurShellSubmesh = isFurOrShawlMesh && meshName.Contains("fur", StringComparison.OrdinalIgnoreCase);

			bool hasAuthenticFurMaterial = materialPaths != null && materialPaths.Any(p => p.Contains("fur", StringComparison.OrdinalIgnoreCase) && !IsDummyMaterialPath(p));

			// If materialPaths is missing, empty, or consists exclusively of dev dummy materials (e.g. primary_white.vmat),
			// or if this is a fur shell submesh that matched a non-fur base cloth (e.g. ghost_shawl_fur01 matched ghost_shawl.vmat):
			if (isFurOrShawlMesh && (materialPaths == null || materialPaths.Count == 0 || (isFurShellSubmesh && !hasAuthenticFurMaterial)))
			{
				materialPaths = null;
				// First check for dedicated non-dummy fur materials in meshMaterialMap
				foreach (var kvp in meshMaterialMap)
				{
					if (kvp.Key.Contains("fur", StringComparison.OrdinalIgnoreCase) &&
					    kvp.Value != null && kvp.Value.Any(p => !IsDummyMaterialPath(p)))
					{
						materialPaths = kvp.Value.Where(p => !IsDummyMaterialPath(p)).ToList();
						GD.Print($"  [MaterialMap] Mapped fur mesh '{meshName}' to '{kvp.Key}' ({string.Join(", ", materialPaths.Select(Path.GetFileNameWithoutExtension))})");
						break;
					}
				}
				// Next check for authentic shawl materials in meshMaterialMap ONLY IF this is a base shawl mesh (NOT a fur shell)
				if (materialPaths == null && !isFurShellSubmesh)
				{
					foreach (var kvp in meshMaterialMap)
					{
						if (kvp.Key.Contains("shawl", StringComparison.OrdinalIgnoreCase) &&
						    kvp.Value != null && kvp.Value.Any(p => !IsDummyMaterialPath(p)))
						{
							materialPaths = kvp.Value.Where(p => !IsDummyMaterialPath(p)).ToList();
							GD.Print($"  [MaterialMap] Mapped fur/shawl mesh '{meshName}' to '{kvp.Key}' ({string.Join(", ", materialPaths.Select(Path.GetFileNameWithoutExtension))})");
							break;
						}
					}
				}
				// Cross-model authentic fallback: fur shells prioritize ghost_shawl_fur.vmat / geist_fur.vmat; base shawl prioritizes geist_shawl.vmat / ghost_shawl.vmat
				if (materialPaths == null || materialPaths.Count == 0)
				{
					string fallbackVmat = isFurShellSubmesh
						? (heroName.Contains("ghost", StringComparison.OrdinalIgnoreCase)
							? "models/heroes_staging/ghost/materials/ghost_shawl_fur.vmat"
							: "models/heroes_wip/geist/materials/geist_fur.vmat")
						: (heroName.Contains("ghost", StringComparison.OrdinalIgnoreCase)
							? "models/heroes_staging/ghost/materials/ghost_shawl.vmat"
							: "models/heroes_wip/geist/materials/geist_shawl.vmat");
					materialPaths = new List<string> { fallbackVmat };
					GD.Print($"  [MaterialMap] Fallback fur/shawl mesh '{meshName}' to '{fallbackVmat}'");
				}
			}

			if (materialPaths != null)
			{
				var mesh = meshInstance.Mesh;
				int surfaceCount = mesh.GetSurfaceCount();

				// Resolve numeric shell index for single-surface layered shells (e.g. ghost_shawl_fur01 to fur05)
				int targetMaterialIndex = DeadlockMaterialResolver.ResolveFurShellIndex(meshName, surfaceCount, materialPaths.Count);

				for (int i = 0; i < surfaceCount; i++)
				{
					int matIdx = targetMaterialIndex + i;
					if (matIdx >= materialPaths.Count) matIdx = materialPaths.Count - 1;
					string vmatPath = materialPaths[matIdx];

					// If fur shell draw call points to a dummy, replace with non-dummy candidate in materialPaths
					if (isFurShellSubmesh && IsDummyMaterialPath(vmatPath))
					{
						var nonDummy = materialPaths.FirstOrDefault(p => !IsDummyMaterialPath(p));
						if (!string.IsNullOrEmpty(nonDummy))
						{
							vmatPath = nonDummy;
						}
					}

					// Resolve submesh material fallbacks (e.g. fur shells pointing to base cloth, weapon staging placeholders like tengu_gun.vmat)
					string submeshFb = DeadlockMaterialResolver.ResolveSubmeshMaterialFallback(meshName, vmatPath);
					if (!string.IsNullOrEmpty(submeshFb))
					{
						vmatPath = submeshFb;
					}

					Godot.Material mat = Source2MaterialHelper.CreateMaterialFromVmat(package, vmatPath, meshName, addonPackage, heroName);

					// If material is a dummy, null, or untextured on a fur/shawl mesh, cascade through authentic hero fur materials
					if (isFurOrShawlMesh && (IsDummyMaterial(mat, vmatPath) || (isFurShellSubmesh && !vmatPath.Contains("fur", StringComparison.OrdinalIgnoreCase))))
					{
						// Cascade 1: Any non-dummy candidate from meshMaterialMap matching fur
						foreach (var kvp in meshMaterialMap)
						{
							if (kvp.Key.Contains("fur", StringComparison.OrdinalIgnoreCase) && kvp.Value != null)
							{
								foreach (var cand in kvp.Value)
								{
									if (!IsDummyMaterialPath(cand))
									{
										var fbMat = Source2MaterialHelper.CreateMaterialFromVmat(package, cand, meshName, addonPackage, heroName);
										if (!IsDummyMaterial(fbMat, cand))
										{
											mat = fbMat;
											vmatPath = cand;
											break;
										}
									}
								}
								if (mat != null && !IsDummyMaterial(mat, vmatPath)) break;
							}
						}

						// Cascade 2: ghost_shawl_fur.vmat
						if (mat == null || IsDummyMaterial(mat, vmatPath) || (isFurShellSubmesh && !vmatPath.Contains("fur", StringComparison.OrdinalIgnoreCase)))
						{
							string ghostFurFallback = "models/heroes_staging/ghost/materials/ghost_shawl_fur.vmat";
							var fbMat = Source2MaterialHelper.CreateMaterialFromVmat(package, ghostFurFallback, meshName, addonPackage, heroName);
							if (fbMat != null && !IsDummyMaterial(fbMat, ghostFurFallback))
							{
								mat = fbMat;
								vmatPath = ghostFurFallback;
							}
						}

						// Cascade 3: geist_fur.vmat (authentic Lady Geist fur card material)
						if (mat == null || IsDummyMaterial(mat, vmatPath) || (isFurShellSubmesh && !vmatPath.Contains("fur", StringComparison.OrdinalIgnoreCase)))
						{
							string geistFallback = "models/heroes_wip/geist/materials/geist_fur.vmat";
							var fbMat = Source2MaterialHelper.CreateMaterialFromVmat(package, geistFallback, meshName, addonPackage, heroName);
							if (fbMat != null && !IsDummyMaterial(fbMat, geistFallback))
							{
								mat = fbMat;
								vmatPath = geistFallback;
							}
						}

						// Cascade 4: geist_shawl.vmat / ghost_shawl.vmat (strictly for base cloth shawl, NOT for fur shell submeshes!)
						if (!isFurShellSubmesh && (mat == null || IsDummyMaterial(mat, vmatPath)))
						{
							string geistShawlFallback = "models/heroes_wip/geist/materials/geist_shawl.vmat";
							var fbMat = Source2MaterialHelper.CreateMaterialFromVmat(package, geistShawlFallback, meshName, addonPackage, heroName);
							if (fbMat != null && !IsDummyMaterial(fbMat, geistShawlFallback))
							{
								mat = fbMat;
								vmatPath = geistShawlFallback;
							}
							else
							{
								string ghostFallback = "models/heroes_staging/ghost/materials/ghost_shawl.vmat";
								fbMat = Source2MaterialHelper.CreateMaterialFromVmat(package, ghostFallback, meshName, addonPackage, heroName);
								if (fbMat != null && !IsDummyMaterial(fbMat, ghostFallback))
								{
									mat = fbMat;
									vmatPath = ghostFallback;
								}
							}
						}
					}

					if (isFurShellSubmesh && !IsDummyMaterial(mat, vmatPath))
					{
						GD.Print($"  [FurShell] Resolved authentic fur material '{vmatPath}' for mesh '{meshName}'");
					}

					if (!IsEnvironmentModelLoaded && mat == null && (meshName.Contains("jitter", StringComparison.OrdinalIgnoreCase) || vmatPath.Contains("jitter", StringComparison.OrdinalIgnoreCase)))
					{
						mat = Source2MaterialHelper.CreateMaterialFromVmat(package, "models/heroes_wip/punkgoat/materials/punkgoat_border_jitter01.vmat", meshName, addonPackage, heroName);
					}
					if (!IsEnvironmentModelLoaded && mat == null && isCardMesh)
					{
						mat = Source2MaterialHelper.CreateMaterialFromVmat(package, "models/heroes_wip/wraith/materials/wraith_cards.vmat", meshName, addonPackage, heroName);
					}
					if (!IsEnvironmentModelLoaded && mat == null && (isFurOrShawlMesh || meshName.Contains("shawl", StringComparison.OrdinalIgnoreCase) || meshName.Contains("fur", StringComparison.OrdinalIgnoreCase)))
					{
						mat = DeadlockPlayground.Materials.Heroes.LadyGeistMaterialConfig.CreateShawlMaterial(package, vmatPath ?? "models/heroes_wip/geist/materials/geist_shawl.vmat", meshName, addonPackage);
					}

					if (mat != null)
					{
						mat.ResourceName = vmatPath;
						// [MOD MERGE SUPPORT] Stamp source addon VPK path on material & meshInstance
						if (!string.IsNullOrWhiteSpace(AddonVpkPath) && File.Exists(AddonVpkPath))
						{
							mat.SetMeta("SourceAddonVpkPath", AddonVpkPath);
							meshInstance.SetMeta("SourceAddonVpkPath", AddonVpkPath);
						}

						if (!IsEnvironmentModelLoaded)
						{
							HeroMaterialManager.ConfigureMaterial(heroName, meshName, i, vmatPath, mat, package, addonPackage);
						}
						meshInstance.SetSurfaceOverrideMaterial(i, mat);
						if (meshInstance.Mesh is ArrayMesh arrMesh)
						{
							arrMesh.SurfaceSetMaterial(i, mat);
						}
						meshInstance.SetMeta($"OriginalMaterial_{i}", mat);
						GD.Print($"  ✓ Material aplicado: '{Path.GetFileNameWithoutExtension(vmatPath)}' → {meshName}[{i}]");
					}
					else
					{
						GD.PrintErr($"  ✗ No se pudo crear material: '{vmatPath}' para {meshName}[{i}]");
					}
				}

				if (surfaceCount > materialPaths.Count)
				{
					var fallbackMat = meshInstance.GetSurfaceOverrideMaterial(0);
					if (fallbackMat != null)
					{
						for (int extra = materialPaths.Count; extra < surfaceCount; extra++)
						{
							meshInstance.SetSurfaceOverrideMaterial(extra, fallbackMat);
							if (meshInstance.Mesh is ArrayMesh arrMesh)
							{
								arrMesh.SurfaceSetMaterial(extra, fallbackMat);
							}
							meshInstance.SetMeta($"OriginalMaterial_{extra}", fallbackMat);
						}
					}
				}

				if (surfaceCount != materialPaths.Count && targetMaterialIndex == 0)
				{
					GD.Print($"  ⚠ Desajuste: mesh '{meshName}' tiene {surfaceCount} superficies pero el VMDL declara {materialPaths.Count} draw calls.");
				}
			}
			else
			{
				GD.Print($"  ? Mesh '{meshName}' no encontrada en el mapa de materiales del VMDL.");
			}
		}

		foreach (Node child in node.GetChildren())
		{
			ApplyMaterialsRecursively(child, heroName, package, meshMaterialMap, addonPackage);
		}
	}

	private static void ApplyDefaultMeshGroupVisibility(Node3D modelScene, Model vrfModel)
	{
		if (modelScene == null || vrfModel?.Data == null) return;
		try
		{
			ulong defaultMask = (ulong)vrfModel.Data.GetIntegerProperty("m_defaultMeshGroupMask");
			if (defaultMask == 0) return;

			var refMasks = vrfModel.Data.GetIntegerArray("m_refMeshGroupMasks");
			if (refMasks == null || refMasks.Length == 0) return;

			var inactiveMeshNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var (_, meshIndex, meshName, _) in vrfModel.GetEmbeddedMeshes())
			{
				if (meshIndex < 0 || meshIndex >= refMasks.Length || string.IsNullOrEmpty(meshName)) continue;
				ulong mask = (ulong)refMasks[meshIndex];
				if (mask != 0 && (mask & defaultMask) == 0)
				{
					string leaf = Path.GetFileNameWithoutExtension(meshName).TrimStart('.', '_');
					inactiveMeshNames.Add(meshName.TrimStart('.', '_'));
					if (!string.IsNullOrEmpty(leaf))
						inactiveMeshNames.Add(leaf);
				}
			}

			if (inactiveMeshNames.Count == 0) return;

			void Walk(Node n)
			{
				if (n is MeshInstance3D mi && !mi.HasMeta("UserVisibility"))
				{
					string miName = mi.Name.ToString().TrimStart('.', '_');
					if (inactiveMeshNames.Contains(miName))
					{
						mi.Visible = false;
						mi.SetMeta("InactiveMeshGroupByDefault", true);
					}
				}
				foreach (Node child in n.GetChildren())
					Walk(child);
			}
			Walk(modelScene);
		}
		catch (Exception ex)
		{
			GD.Print($"[VpkLoader] Skipping default mesh group mask visibility: {ex.Message}");
		}
	}

	private static PackageEntry FindModelEntry(Package package, string searchRoute, string heroKey, bool isAddon = false, string addonDetectedHeroCodename = null)
	{
		if (package == null) return null;

		string normRoute = searchRoute.Replace('\\', '/').TrimStart('/');
		var entry = package.FindEntry(normRoute);
		if (entry != null) return entry;

		if (normRoute.EndsWith("_c", StringComparison.OrdinalIgnoreCase))
		{
			entry = package.FindEntry(normRoute.Substring(0, normRoute.Length - 2));
			if (entry != null) return entry;
		}
		else
		{
			entry = package.FindEntry(normRoute + "_c");
			if (entry != null) return entry;
		}

		string fileNameOnly = Path.GetFileNameWithoutExtension(searchRoute);
		if (fileNameOnly.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase))
		{
			fileNameOnly = Path.GetFileNameWithoutExtension(fileNameOnly);
		}

		string dirName = searchRoute.Replace('\\', '/').Trim('/');
		if (dirName.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase) || dirName.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase))
		{
			dirName = Path.GetDirectoryName(dirName)?.Replace('\\', '/').Trim('/') ?? "";
		}

		foreach (var ext in new[] { "vmdl_c", "vmdl" })
		{
			if (package.Entries.TryGetValue(ext, out var modelEntries) && modelEntries.Count > 0)
			{
				// 1. If directory is known, search within that directory for the primary model
				if (!string.IsNullOrEmpty(dirName))
				{
					var inDir = modelEntries.Where(e => e.DirectoryName.Equals(dirName, StringComparison.OrdinalIgnoreCase)).ToList();
					if (inDir.Count > 0)
					{
						// Exact filename match in directory
						entry = inDir.Find(e => e.FileName.Equals(fileNameOnly, StringComparison.OrdinalIgnoreCase));
						if (entry != null) return entry;

						// Hero key match in directory
						if (!string.IsNullOrEmpty(heroKey))
						{
							entry = inDir.Find(e => e.FileName.Equals(heroKey, StringComparison.OrdinalIgnoreCase));
							if (entry != null) return entry;
						}

						// Primary character model candidate in directory (skip physics, ragdoll, hitbox, anim, weapon)
						var cleanInDir = inDir.Find(e =>
							!e.FileName.Contains("_physics", StringComparison.OrdinalIgnoreCase) &&
							!e.FileName.Contains("_agdoll", StringComparison.OrdinalIgnoreCase) &&
							!e.FileName.Contains("_hitbox", StringComparison.OrdinalIgnoreCase) &&
							!e.FileName.Contains("_anim", StringComparison.OrdinalIgnoreCase) &&
							!e.FileName.Contains("_weapon", StringComparison.OrdinalIgnoreCase));
						if (cleanInDir != null) return cleanInDir;

						return inDir[0];
					}
				}

				// 2. Match exact filename
				entry = modelEntries.Find(e => e.FileName.Equals(fileNameOnly, StringComparison.OrdinalIgnoreCase));
				if (entry != null) return entry;

				// 3. Match hero key if hero-specific
				if (!string.IsNullOrEmpty(heroKey))
				{
					entry = modelEntries.Find(e =>
						!e.FileName.Contains("_physics", StringComparison.OrdinalIgnoreCase) &&
						!e.FileName.Contains("_agdoll", StringComparison.OrdinalIgnoreCase) &&
						(e.FileName.Equals(heroKey, StringComparison.OrdinalIgnoreCase)
						 || e.DirectoryName.Contains($"/{heroKey}", StringComparison.OrdinalIgnoreCase)
						 || e.DirectoryName.EndsWith($"/{heroKey}", StringComparison.OrdinalIgnoreCase)));
					if (entry != null) return entry;
				}

				// 4. For addon packages: fallback to primary character model only when the addon targets this hero and we're resolving the primary hero model
				if (isAddon)
				{
					bool addonTargetsHero = string.IsNullOrEmpty(addonDetectedHeroCodename)
						|| (!string.IsNullOrEmpty(heroKey) && addonDetectedHeroCodename.Equals(heroKey, StringComparison.OrdinalIgnoreCase));
					bool requestingPrimaryHeroModel = !string.IsNullOrEmpty(heroKey)
						&& fileNameOnly.Equals(heroKey, StringComparison.OrdinalIgnoreCase);

					if (addonTargetsHero && requestingPrimaryHeroModel)
					{
						var candidates = modelEntries.Where(e =>
							!e.FileName.Contains("_physics", StringComparison.OrdinalIgnoreCase) &&
							!e.FileName.Contains("_agdoll", StringComparison.OrdinalIgnoreCase) &&
							!e.FileName.Contains("_hitbox", StringComparison.OrdinalIgnoreCase)).ToList();

						if (candidates.Count > 0)
						{
							var nonWeapon = candidates.Find(e => !e.FileName.Contains("_weapon", StringComparison.OrdinalIgnoreCase));
							return nonWeapon ?? candidates[0];
						}
					}
				}
			}
		}

		return null;
	}

	private static bool IsDummyMaterialPath(string path)
	{
		if (string.IsNullOrWhiteSpace(path)) return true;
		string p = path.ToLowerInvariant();
		return p.Contains("dev/") ||
		       p.Contains("default") ||
		       p.Contains("primary_white") ||
		       p.Contains("vertcolor_pbr_basic") ||
		       p.Contains("498635a");
	}

	private static bool IsDummyMaterial(Godot.Material mat, string vmatPath)
	{
		if (mat == null) return true;
		if (IsDummyMaterialPath(vmatPath)) return true;
		if (mat is StandardMaterial3D sm)
		{
			if (sm.AlbedoTexture == null) return true;
			string texName = (sm.AlbedoTexture.ResourceName + " " + sm.AlbedoTexture.ResourcePath).ToLowerInvariant();
			if (texName.Contains("primary_white") || texName.Contains("498635a") || texName.Contains("dev/"))
			{
				return true;
			}
		}
		return false;
	}

	private Skeleton3D SearchSkeleton(Node node)
	{
		if (node is Skeleton3D sk) return sk;

		foreach (Node child in node.GetChildren())
		{
			var res = SearchSkeleton(child);
			if (res != null) return res;
		}
		return null;
	}

	private AnimationPlayer SearchAnimationPlayer(Node node)
	{
		if (node is AnimationPlayer ap) return ap;

		foreach (Node child in node.GetChildren())
		{
			var res = SearchAnimationPlayer(child);
			if (res != null) return res;
		}
		return null;
	}

	private void SafeCallDeferredProgress(string msg)
	{
		try
		{
			if (GodotObject.IsInstanceValid(this) && !IsQueuedForDeletion())
			{
				CallDeferred(nameof(EmitLoadProgress), msg);
			}
		}
		catch (ObjectDisposedException)
		{
			// Ignore late ThreadPool progress callbacks after node disposal.
		}
	}
}
