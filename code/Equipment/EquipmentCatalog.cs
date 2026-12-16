using Grubs.Addons;
using Grubs.Drops;
using Grubs.Systems.Pawn;
using Grubs.Terrain;

namespace Grubs.Equipment;

/// <summary>
/// One equipment definition plus how to instantiate its prefab.
/// Built-in entries wrap the prefab GameObjects listed in player_wrapper.prefab.
/// Add-on entries wrap the PrefabFile referenced by the add-on .geq resource.
/// </summary>
public sealed class EquipmentCatalogEntry
{
	public EquipmentResource Resource { get; init; }
	public AddonView AddonView { get; init; }
	public AddonEquipmentInfo Info { get; init; }
	public GameObject BuiltinPrefab { get; init; }
	public PrefabFile Prefab { get; init; }
	public string PrefabPath { get; init; } = "";

	public bool IsBuiltin => AddonView is null;
}

/// <summary>
/// Authoritative runtime view of equipment: built-ins from the player inventory prefab plus
/// validated add-on equipment filtered by the effective host session configuration.
/// </summary>
public static class EquipmentCatalog
{
	private static readonly Logger Log = new( "EquipmentCatalog" );
	private const string PlayerWrapperPrefabPath = "prefabs/player/player_wrapper.prefab";

	private static List<EquipmentCatalogEntry> _builtinEntries;
	private static HashSet<string> _builtinPaths;
	private static int _revision;

	public static int Revision => _revision + AddonCatalog.Revision;

	public static void Invalidate()
	{
		_revision++;
		AddonCatalog.Invalidate();
		MapCatalog.Invalidate();
		CrateDrops.Rebuild();
	}

	public static IReadOnlyList<EquipmentCatalogEntry> BuiltinEntries
	{
		get
		{
			EnsureBuiltins();
			return _builtinEntries;
		}
	}

	public static IReadOnlyCollection<string> BuiltinResourcePaths
	{
		get
		{
			EnsureBuiltins();
			return _builtinPaths;
		}
	}

	public static bool IsBuiltinPath( string resourcePath )
	{
		if ( string.IsNullOrEmpty( resourcePath ) )
			return false;

		EnsureBuiltins();
		return _builtinPaths.Contains( resourcePath );
	}

	private static void EnsureBuiltins()
	{
		if ( _builtinEntries is not null )
			return;

		var entries = new List<EquipmentCatalogEntry>();
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var prefab = ResourceLibrary.Get<PrefabFile>( PlayerWrapperPrefabPath );

		if ( prefab is not null && prefab.IsValid )
		{
			var scene = SceneUtility.GetPrefabScene( prefab );
			var inventory = scene?.GetAllComponents<Inventory>().FirstOrDefault();

			if ( inventory is not null && inventory.EquipmentPrefabs is not null )
			{
				foreach ( var prefabGo in inventory.EquipmentPrefabs )
				{
					if ( prefabGo is null )
						continue;

					var equipment = prefabGo.Components.Get<Equipment>();
					var data = equipment?.Data;

					if ( data is null || string.IsNullOrEmpty( data.ResourcePath ) )
					{
						Log.Warning( $"Built-in equipment prefab '{prefabGo.Name}' has no Equipment.Data; skipped." );
						continue;
					}

					if ( !seen.Add( data.ResourcePath ) )
						continue;

					entries.Add( new EquipmentCatalogEntry
					{
						Resource = data,
						BuiltinPrefab = prefabGo,
						PrefabPath = data.EquipmentPrefab?.ResourcePath ?? data.ResourcePath
					} );
				}
			}
		}

		if ( entries.Count == 0 )
		{
			Log.Error( $"Could not read the built-in equipment list from '{PlayerWrapperPrefabPath}'. Falling back to untagged equipment resources." );
			foreach ( var res in ResourceLibrary.GetAll<EquipmentResource>() )
			{
				if ( res is null || string.IsNullOrEmpty( res.ResourcePath ) || AddonCatalog.IsAddonOwnedResourcePath( res.ResourcePath ) )
					continue;

				if ( res.EquipmentPrefab is null || !res.EquipmentPrefab.IsValid )
					continue;

				if ( !seen.Add( res.ResourcePath ) )
					continue;

				entries.Add( new EquipmentCatalogEntry
				{
					Resource = res,
					Prefab = res.EquipmentPrefab,
					PrefabPath = res.EquipmentPrefab.ResourcePath
				} );
			}
		}

		_builtinEntries = entries;
		_builtinPaths = new HashSet<string>( entries.Select( e => e.Resource.ResourcePath ), StringComparer.OrdinalIgnoreCase );
	}

	/// <summary>
	/// Relative author weight for crate drops. Negative, NaN and infinite values are invalid and treated as zero.
	/// </summary>
	public static float GetEffectiveAuthorWeight( EquipmentResource resource )
	{
		if ( resource is null )
			return 0f;

		var weight = resource.DropChance;
		if ( float.IsNaN( weight ) || float.IsInfinity( weight ) || weight <= 0f )
			return 0f;

		return weight;
	}

	public static bool IsIncluded( AddonView view, AddonSessionConfig config )
	{
		if ( view is null )
			return false;

		if ( !view.IsValid )
			return false;

		return config is null
			? view.EnabledByDefault
			: config.IsIncluded( view.Key, view.EnabledByDefault );
	}

	/// <summary>
	/// Valid add-on equipment entries whose add-on is included in the given session configuration.
	/// </summary>
	public static List<EquipmentCatalogEntry> GetEnabledAddonEntries( AddonSessionConfig config = null )
	{
		config ??= AddonManager.GetEffectiveConfig();

		var snapshot = AddonCatalog.GetSnapshot();
		var result = new List<EquipmentCatalogEntry>();

		foreach ( var info in snapshot.Equipment )
		{
			if ( info is null || !info.IsValid || info.View is null || !info.View.IsValid )
				continue;

			if ( !IsIncluded( info.View, config ) )
				continue;

			if ( info.Resource.EquipmentPrefab is null || !info.Resource.EquipmentPrefab.IsValid )
				continue;

			result.Add( new EquipmentCatalogEntry
			{
				Resource = info.Resource,
				AddonView = info.View,
				Info = info,
				Prefab = info.Resource.EquipmentPrefab,
				PrefabPath = info.Resource.EquipmentPrefab.ResourcePath
			} );
		}

		return result
			.OrderBy( e => e.AddonView.Title ?? "", StringComparer.OrdinalIgnoreCase )
			.ThenBy( e => e.Resource.Name ?? "", StringComparer.OrdinalIgnoreCase )
			.ThenBy( e => e.Resource.ResourcePath ?? "", StringComparer.OrdinalIgnoreCase )
			.ToList();
	}

	/// <summary>
	/// Built-in equipment plus enabled add-on equipment.
	/// </summary>
	public static List<EquipmentCatalogEntry> GetEnabledEntries( AddonSessionConfig config = null )
	{
		var entries = new List<EquipmentCatalogEntry>( BuiltinEntries );
		entries.AddRange( GetEnabledAddonEntries( config ) );
		return entries;
	}

	/// <summary>
	/// Instantiates a fresh prefab clone for the given catalog entry. Returns null if it cannot be created.
	/// </summary>
	public static GameObject ClonePrefab( EquipmentCatalogEntry entry )
	{
		if ( entry is null )
			return null;

		if ( entry.BuiltinPrefab is not null && entry.BuiltinPrefab.IsValid() )
			return entry.BuiltinPrefab.Clone();

		if ( entry.Prefab is not null && entry.Prefab.IsValid )
		{
			var scene = SceneUtility.GetPrefabScene( entry.Prefab );
			return scene?.Clone();
		}

		return null;
	}
}
