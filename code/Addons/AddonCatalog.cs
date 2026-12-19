using Grubs.Bots.Addons;
using Grubs.Equipment;
using Grubs.Equipment.Tools;
using Grubs.Equipment.Weapons;
using System.Text.Json;

namespace Grubs.Addons;

public enum AddonDiagnosticSeverity
{
	Info,
	Warning,
	Error
}

public readonly record struct AddonDiagnostic( AddonDiagnosticSeverity Severity, string Message );

public enum AddonLoadStatus
{
	Loaded,
	SubscribedNotLoaded
}

public sealed class AddonEquipmentInfo
{
	public EquipmentResource Resource { get; init; }
	public AddonView View { get; init; }
	public bool IsValid { get; init; }
	public bool HasBotBehaviour { get; init; }
	public string PrefabPath { get; init; } = "";
	public List<AddonDiagnostic> Diagnostics { get; init; } = new();

	public bool HasErrors => Diagnostics.Exists( d => d.Severity == AddonDiagnosticSeverity.Error );
	public float AuthorWeight => EquipmentCatalog.GetEffectiveAuthorWeight( Resource );
}

/// <summary>
/// One add-on, identified by its local project or its Workshop item.
/// Everything displayed comes from the add-on project's .sbproj metadata (published into the
/// Workshop item's metadata) and from the Steam Workshop query for subscribed items.
/// </summary>
public sealed class AddonView
{
	public string Key { get; init; } = "";
	public string Id => Key;
	public string Title { get; set; } = "";
	public string Description { get; set; } = "";
	public string Author { get; set; } = "";
	public string Version { get; set; } = "";
	public bool EnabledByDefault { get; set; } = true;
	public ulong WorkshopId { get; set; }
	public string PreviewPath { get; set; } = "";
	public bool IsLocalProject { get; set; }
	public bool IsSubscribed { get; set; }
	public bool IsLoaded { get; set; }
	public AddonLoadStatus Status { get; set; } = AddonLoadStatus.Loaded;
	public string ProjectIdent { get; set; } = "";
	public Storage.QueryItem QueryItem { get; set; }
	public List<string> TypeTags { get; } = new();
	public List<AddonEquipmentInfo> Equipment { get; } = new();
	public List<AddonDiagnostic> Diagnostics { get; } = new();

	public bool HasEquipment => Equipment.Count > 0;
	public bool HasDroppableEquipment => Equipment.Exists( e => e.IsValid && e.AuthorWeight > 0f );
	public bool IsValid => !Diagnostics.Exists( d => d.Severity == AddonDiagnosticSeverity.Error );
	public bool HasErrors => !IsValid || Equipment.Exists( e => e.HasErrors );
}

public sealed class AddonCatalogSnapshot
{
	private readonly Dictionary<string, AddonView> _ownersByResourcePath = new( StringComparer.OrdinalIgnoreCase );

	public int Revision { get; init; }
	public List<AddonView> Views { get; } = new();
	public List<AddonEquipmentInfo> Equipment { get; } = new();
	public List<AddonDiagnostic> GlobalDiagnostics { get; } = new();

	internal void SetOwner( string resourcePath, AddonView view )
	{
		if ( !string.IsNullOrEmpty( resourcePath ) && view is not null )
			_ownersByResourcePath[resourcePath] = view;
	}

	public AddonView FindViewForResource( string resourcePath )
	{
		if ( string.IsNullOrEmpty( resourcePath ) )
			return null;

		return _ownersByResourcePath.GetValueOrDefault( resourcePath );
	}

	public AddonEquipmentInfo FindEquipment( string resourcePath )
	{
		if ( string.IsNullOrEmpty( resourcePath ) )
			return null;

		return Equipment.FirstOrDefault( e =>
			string.Equals( e.Resource?.ResourcePath, resourcePath, StringComparison.OrdinalIgnoreCase ) );
	}

	public AddonView FindViewById( string addonId )
	{
		if ( string.IsNullOrEmpty( addonId ) )
			return null;

		return Views.FirstOrDefault( v => string.Equals( v.Key, addonId, StringComparison.OrdinalIgnoreCase ) );
	}
}

/// <summary>
/// Discovers add-ons from the current add-on project (when playing in the editor) and from
/// subscribed Workshop items, validates their equipment, and attributes resources to each add-on
/// by the mounted file that provides them. No separate manifest file is required.
/// </summary>
public static class AddonCatalog
{
	private static readonly Logger Log = new( "AddonCatalog" );
	private static readonly HashSet<string> LoggedMessages = new();

	private static AddonCatalogSnapshot _snapshot;
	private static int _revision;

	public static int Revision
	{
		get
		{
			GetSnapshot();
			return _revision;
		}
	}

	public static void Invalidate()
	{
		_revision++;
		_snapshot = null;
	}

	public static AddonCatalogSnapshot GetSnapshot()
	{
		_snapshot ??= BuildSnapshot();
		return _snapshot;
	}

	public static bool IsValidId( string id, out string error )
	{
		error = null;

		if ( string.IsNullOrEmpty( id ) )
		{
			error = "Id is empty";
			return false;
		}

		if ( id.Length > 64 )
		{
			error = "Id is longer than 64 characters";
			return false;
		}

		foreach ( var c in id )
		{
			if ( (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-' )
				continue;

			error = $"Id contains invalid character '{c}' (allowed: lowercase a-z, 0-9, _, ., -)";
			return false;
		}

		return true;
	}

	/// <summary>
	/// Returns the add-on that owns the given equipment or map resource, or null for built-ins
	/// and unattributed content.
	/// </summary>
	public static AddonView GetOwnerView( string resourcePath )
	{
		return GetSnapshot().FindViewForResource( resourcePath );
	}

	public static AddonView GetOwnerView( EquipmentResource resource )
	{
		return resource is null ? null : GetOwnerView( resource.ResourcePath );
	}

	public static bool IsAddonEquipment( EquipmentResource resource )
	{
		return GetOwnerView( resource ) is not null;
	}

	/// <summary>
	/// Pure path check used before the catalog snapshot exists (for example while the built-in
	/// equipment list is being constructed).
	/// </summary>
	public static bool IsAddonOwnedResourcePath( string resourcePath )
	{
		var fullPath = ResolveSourcePath( resourcePath );
		if ( string.IsNullOrEmpty( fullPath ) )
			return false;

		if ( TryGetLocalProjectAssetsRoot( out var assetsRoot ) && IsUnderDirectory( fullPath, assetsRoot ) )
			return true;

		return TryGetWorkshopItemId( fullPath, out _ );
	}

	private static AddonCatalogSnapshot BuildSnapshot()
	{
		var snapshot = new AddonCatalogSnapshot { Revision = _revision };
		var viewsByKey = new Dictionary<string, AddonView>( StringComparer.OrdinalIgnoreCase );

		AddonView AddView( AddonView view )
		{
			viewsByKey[view.Key] = view;
			snapshot.Views.Add( view );
			return view;
		}

		var localView = CreateLocalProjectView( out var assetsRoot );
		if ( localView is not null )
			AddView( localView );

		var queryItems = AddonManager.GetSubscribedSnapshot();

		foreach ( var item in queryItems )
		{
			if ( item is null || item.Id == 0 )
				continue;

			var key = $"workshop:{item.Id}";

			if ( viewsByKey.TryGetValue( key, out var existing ) )
			{
				// The add-on project is open in the editor and has already been published: merge the
				// Workshop listing into the local project view so the add-on appears once.
				existing.QueryItem = item;
				existing.IsSubscribed = true;
				existing.WorkshopId = item.Id;

				if ( string.IsNullOrWhiteSpace( existing.PreviewPath ) )
					existing.PreviewPath = item.Thumbnail ?? "";

				if ( string.IsNullOrWhiteSpace( existing.Author ) )
					existing.Author = item.OwnerName ?? "";

				if ( string.IsNullOrWhiteSpace( existing.Description ) )
					existing.Description = item.Description ?? "";

				if ( existing.TypeTags.Count == 0 )
				{
					foreach ( var tag in AddonManager.GetTypeTags( item ) )
						existing.TypeTags.Add( tag );
				}

				continue;
			}

			var view = CreateWorkshopView( item );
			AddView( view );
		}

		AddonView GetOrCreateWorkshopView( ulong workshopId )
		{
			var key = $"workshop:{workshopId}";

			if ( viewsByKey.TryGetValue( key, out var existing ) )
				return existing;

			var placeholder = new AddonView
			{
				Key = key,
				Title = $"Workshop item {workshopId}",
				WorkshopId = workshopId,
				IsSubscribed = true,
				IsLoaded = false,
				Status = AddonLoadStatus.SubscribedNotLoaded,
				Diagnostics = { new AddonDiagnostic( AddonDiagnosticSeverity.Info, "Workshop item metadata is not available yet." ) }
			};

			return AddView( placeholder );
		}

		AddonView ResolveOwnerView( string fullPath )
		{
			if ( string.IsNullOrEmpty( fullPath ) )
				return null;

			if ( localView is not null && !string.IsNullOrEmpty( assetsRoot ) && IsUnderDirectory( fullPath, assetsRoot ) )
				return localView;

			if ( TryGetWorkshopItemId( fullPath, out var workshopId ) )
				return GetOrCreateWorkshopView( workshopId );

			return null;
		}

		void MarkLoaded( AddonView view )
		{
			if ( view is null )
				return;

			view.IsLoaded = true;
			view.Status = AddonLoadStatus.Loaded;
		}

		var builtinPaths = EquipmentCatalog.BuiltinResourcePaths;

		foreach ( var resource in ResourceLibrary.GetAll<EquipmentResource>() )
		{
			if ( resource is null || string.IsNullOrEmpty( resource.ResourcePath ) )
				continue;

			if ( builtinPaths.Contains( resource.ResourcePath ) )
				continue;

			var fullPath = ResolveSourcePath( resource.ResourcePath );
			var view = ResolveOwnerView( fullPath );

			if ( view is null )
			{
				var message = $"Equipment '{resource.ResourcePath}' is not built-in and could not be attributed to an installed add-on; ignored.";
				snapshot.GlobalDiagnostics.Add( new( AddonDiagnosticSeverity.Warning, message ) );
				LogWarningOnce( message );
				continue;
			}

			MarkLoaded( view );
			snapshot.SetOwner( resource.ResourcePath, view );

			var info = ValidateEquipment( resource, view );
			view.Equipment.Add( info );
			snapshot.Equipment.Add( info );
		}

		// Warn on duplicate display names across built-ins and add-on equipment.
		var nameGroups = new Dictionary<string, List<AddonEquipmentInfo>>( StringComparer.OrdinalIgnoreCase );

		foreach ( var builtin in EquipmentCatalog.BuiltinEntries )
		{
			var name = builtin.Resource?.Name;

			if ( string.IsNullOrWhiteSpace( name ) )
				continue;

			if ( !nameGroups.TryGetValue( name, out var list ) )
				nameGroups[name] = list = new List<AddonEquipmentInfo>();

			list.Add( null );
		}

		foreach ( var info in snapshot.Equipment )
		{
			var name = info.Resource?.Name;

			if ( info.IsValid && !string.IsNullOrWhiteSpace( name ) )
			{
				if ( !nameGroups.TryGetValue( name, out var list ) )
					nameGroups[name] = list = new List<AddonEquipmentInfo>();

				list.Add( info );
			}
		}

		foreach ( var group in nameGroups.Values.Where( g => g.Count > 1 ) )
		{
			var name = group.FirstOrDefault( e => e is not null )?.Resource?.Name
				?? nameGroups.FirstOrDefault( kv => ReferenceEquals( kv.Value, group ) ).Key;

			foreach ( var info in group )
			{
				if ( info is null )
					continue;

				info.Diagnostics.Add( new( AddonDiagnosticSeverity.Warning, $"Duplicate equipment display name '{name}'; name matching is ambiguous." ) );
			}
		}

		foreach ( var map in ResourceLibrary.GetAll<GrubsMapResource>() )
		{
			if ( map is null || string.IsNullOrEmpty( map.ResourcePath ) )
				continue;

			var fullPath = ResolveSourcePath( map.ResourcePath );
			var view = ResolveOwnerView( fullPath );

			if ( view is null )
			{
				var message = $"Map '{map.ResourcePath}' could not be attributed to an installed add-on; ignored.";
				snapshot.GlobalDiagnostics.Add( new( AddonDiagnosticSeverity.Warning, message ) );
				LogWarningOnce( message );
				continue;
			}

			MarkLoaded( view );
			snapshot.SetOwner( map.ResourcePath, view );
		}

		foreach ( var view in snapshot.Views )
		{
			foreach ( var diagnostic in view.Diagnostics.Where( d => d.Severity is AddonDiagnosticSeverity.Warning or AddonDiagnosticSeverity.Error ) )
				LogWarningOnce( $"[{view.Key}] {diagnostic.Message}" );

			foreach ( var info in view.Equipment )
			{
				foreach ( var diagnostic in info.Diagnostics.Where( d => d.Severity is AddonDiagnosticSeverity.Warning or AddonDiagnosticSeverity.Error ) )
					LogWarningOnce( $"[{view.Key}] {info.Resource?.ResourcePath}: {diagnostic.Message}" );
			}
		}

		return snapshot;
	}

	private static AddonView CreateLocalProjectView( out string assetsRoot )
	{
		assetsRoot = null;

		var config = Project.Current?.Config;

		if ( config is null || !string.Equals( config.Type, "addon", StringComparison.OrdinalIgnoreCase ) )
			return null;

		var parent = config.GetMetaOrDefault<string>( "ParentPackage", null );

		if ( !IsGrubsParent( parent ) )
			return null;

		var workshopId = GetMetaUlong( config, "WorkshopId" );
		var key = workshopId != 0 ? $"workshop:{workshopId}" : $"project:{config.FullIdent}";
		var description = config.GetMetaOrDefault<string>( "Description", null )
			?? config.GetMetaOrDefault<string>( "Summary", "" );

		var view = new AddonView
		{
			Key = key,
			Title = string.IsNullOrWhiteSpace( config.Title ) ? config.FullIdent : config.Title,
			Description = description ?? "",
			Author = string.IsNullOrWhiteSpace( config.OrgTitle ) ? config.Org ?? "" : config.OrgTitle,
			Version = config.GetMetaOrDefault<string>( "Version", "1.0.0" ) ?? "1.0.0",
			EnabledByDefault = config.GetMetaOrDefault<bool>( "EnabledByDefault", true ),
			WorkshopId = workshopId,
			IsLocalProject = true,
			IsSubscribed = false,
			IsLoaded = true,
			Status = AddonLoadStatus.Loaded,
			ProjectIdent = config.FullIdent
		};

		var tags = config.GetMetaOrDefault<string[]>( "WorkshopTags", null );

		if ( tags is not null )
		{
			foreach ( var tag in tags )
			{
				if ( !string.IsNullOrWhiteSpace( tag ) && !view.TypeTags.Contains( tag, StringComparer.OrdinalIgnoreCase ) )
					view.TypeTags.Add( tag );
			}
		}

		if ( string.IsNullOrWhiteSpace( view.Title ) )
			view.Diagnostics.Add( new( AddonDiagnosticSeverity.Warning, "Add-on Title is empty." ) );

		var directory = GetCurrentProjectAssetsPath();

		if ( !string.IsNullOrWhiteSpace( directory ) )
			assetsRoot = NormalizePath( directory ).TrimEnd( '/' ) + "/";

		return view;
	}

	private static AddonView CreateWorkshopView( Storage.QueryItem item )
	{
		var key = $"workshop:{item.Id}";
		var view = new AddonView
		{
			Key = key,
			Title = string.IsNullOrWhiteSpace( item.Title ) ? key : item.Title,
			Description = item.Description ?? "",
			Author = item.OwnerName ?? "",
			// Note: s&box's ProjectPublisher only exports ParentPackage into Workshop metadata for add-ons,
			// so Version and EnabledByDefault are only populated if present (they default to "" / true on Workshop).
			Version = item.GetMeta<string>( "Version", "" ) ?? "",
			EnabledByDefault = item.GetMeta<bool>( "EnabledByDefault", true ),
			WorkshopId = item.Id,
			PreviewPath = item.Thumbnail ?? "",
			IsLocalProject = false,
			IsSubscribed = true,
			IsLoaded = false,
			Status = AddonLoadStatus.SubscribedNotLoaded,
			QueryItem = item
		};

		foreach ( var tag in AddonManager.GetTypeTags( item ) )
		{
			if ( !view.TypeTags.Contains( tag, StringComparer.OrdinalIgnoreCase ) )
				view.TypeTags.Add( tag );
		}

		return view;
	}

	private static bool IsGrubsParent( string parent )
	{
		if ( string.IsNullOrWhiteSpace( parent ) )
			return false;

		parent = StripVersion( parent );
		var gameIdent = StripVersion( Game.Ident ?? "" );

		return string.Equals( parent, gameIdent, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( parent, "apetavern.grubs", StringComparison.OrdinalIgnoreCase );
	}

	private static string StripVersion( string ident )
	{
		if ( string.IsNullOrEmpty( ident ) )
			return "";

		var hash = ident.IndexOf( '#' );
		return hash >= 0 ? ident[..hash] : ident;
	}

	private static ulong GetMetaUlong( Sandbox.DataModel.ProjectConfig config, string key )
	{
		if ( config?.Metadata is null || !config.Metadata.TryGetValue( key, out var value ) || value is null )
			return 0;

		if ( value is ulong u ) return u;
		if ( value is long l ) return l > 0 ? (ulong)l : 0;
		if ( value is int i ) return i > 0 ? (ulong)i : 0;
		if ( value is string s && ulong.TryParse( s, out var parsedString ) ) return parsedString;

		if ( value is JsonElement element && element.ValueKind == JsonValueKind.Number && element.TryGetUInt64( out var parsed ) )
			return parsed;

		return 0;
	}

	private static string GetCurrentProjectAssetsPath()
	{
		var project = Project.Current;
		if ( project is null )
			return null;

		var assets = project.GetAssetsPath();
		return string.IsNullOrWhiteSpace( assets ) ? project.GetRootPath() : assets;
	}

	private static bool TryGetLocalProjectAssetsRoot( out string assetsRoot )
	{
		assetsRoot = null;

		var config = Project.Current?.Config;

		if ( config is null
			|| !string.Equals( config.Type, "addon", StringComparison.OrdinalIgnoreCase )
			|| !IsGrubsParent( config.GetMetaOrDefault<string>( "ParentPackage", null ) ) )
			return false;

		var directory = GetCurrentProjectAssetsPath();

		if ( string.IsNullOrWhiteSpace( directory ) )
			return false;

		assetsRoot = NormalizePath( directory ).TrimEnd( '/' ) + "/";
		return true;
	}

	private static string ResolveSourcePath( string resourcePath )
	{
		if ( string.IsNullOrWhiteSpace( resourcePath ) )
			return null;

		try
		{
			var full = FileSystem.Mounted.GetFullPath( resourcePath );

			if ( string.IsNullOrWhiteSpace( full ) )
				full = FileSystem.Mounted.GetFullPath( resourcePath + "_c" );

			return string.IsNullOrWhiteSpace( full ) ? null : NormalizePath( full );
		}
		catch ( Exception )
		{
			return null;
		}
	}

	private static string NormalizePath( string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) )
			return null;

		return path.Replace( '\\', '/' );
	}

	private static bool IsUnderDirectory( string fullPath, string rootWithSlash )
	{
		return !string.IsNullOrEmpty( fullPath )
			&& !string.IsNullOrEmpty( rootWithSlash )
			&& fullPath.StartsWith( rootWithSlash, StringComparison.OrdinalIgnoreCase );
	}

	/// <summary>
	/// Steam installs Workshop content under .../steamapps/workshop/content/&lt;appId&gt;/&lt;itemId&gt;/.
	/// </summary>
	private static bool TryGetWorkshopItemId( string fullPath, out ulong workshopId )
	{
		workshopId = 0;

		if ( string.IsNullOrEmpty( fullPath ) )
			return false;

		var parts = fullPath.Split( '/', StringSplitOptions.RemoveEmptyEntries );

		for ( var i = 0; i + 3 < parts.Length; i++ )
		{
			if ( !string.Equals( parts[i], "workshop", StringComparison.OrdinalIgnoreCase )
				|| !string.Equals( parts[i + 1], "content", StringComparison.OrdinalIgnoreCase ) )
				continue;

			if ( ulong.TryParse( parts[i + 3], out var parsed ) && parsed != 0 )
			{
				workshopId = parsed;
				return true;
			}
		}

		return false;
	}

	private static AddonEquipmentInfo ValidateEquipment( EquipmentResource resource, AddonView view )
	{
		var diagnostics = new List<AddonDiagnostic>();
		var valid = true;
		var hasBotBehaviour = false;

		if ( string.IsNullOrWhiteSpace( resource.Name ) )
		{
			diagnostics.Add( new( AddonDiagnosticSeverity.Error, "Equipment Name is empty." ) );
			valid = false;
		}

		var drop = resource.DropChance;
		if ( float.IsNaN( drop ) || float.IsInfinity( drop ) || drop < 0f )
			diagnostics.Add( new( AddonDiagnosticSeverity.Warning, $"Invalid DropChance ({drop}); treated as 0." ) );

		if ( resource.DefaultAmmo < -1 )
		{
			diagnostics.Add( new( AddonDiagnosticSeverity.Error, $"Invalid DefaultAmmo ({resource.DefaultAmmo}); must be >= -1." ) );
			valid = false;
		}

		var prefab = resource.EquipmentPrefab;
		var prefabPath = prefab?.ResourcePath ?? "";

		if ( prefab is null || !prefab.IsValid )
		{
			diagnostics.Add( new( AddonDiagnosticSeverity.Error, "EquipmentPrefab is missing or invalid." ) );
			valid = false;
		}
		else
		{
			try
			{
				var prefabScene = SceneUtility.GetPrefabScene( prefab );

				if ( prefabScene is null )
				{
					diagnostics.Add( new( AddonDiagnosticSeverity.Error, "EquipmentPrefab could not be loaded." ) );
					valid = false;
				}
				else
				{
					var equipmentComp = prefabScene.GetAllComponents<Grubs.Equipment.Equipment>().FirstOrDefault();

					if ( equipmentComp is null )
					{
						diagnostics.Add( new( AddonDiagnosticSeverity.Error, "EquipmentPrefab has no Grubs.Equipment.Equipment component." ) );
						valid = false;
					}
					else
					{
						if ( equipmentComp.Data is null
							|| !string.Equals( equipmentComp.Data.ResourcePath, resource.ResourcePath, StringComparison.OrdinalIgnoreCase ) )
						{
							diagnostics.Add( new( AddonDiagnosticSeverity.Error, "Equipment.Data on the prefab does not reference this .geq resource." ) );
							valid = false;
						}

						if ( !string.IsNullOrWhiteSpace( equipmentComp.Name )
							&& !string.IsNullOrWhiteSpace( resource.Name )
							&& !string.Equals( equipmentComp.Name, resource.Name, StringComparison.Ordinal ) )
						{
							diagnostics.Add( new( AddonDiagnosticSeverity.Warning, $"Equipment.Name on the prefab ('{equipmentComp.Name}') differs from Data.Name ('{resource.Name}'); UI uses Data.Name." ) );
						}
					}

					var weapon = prefabScene.GetAllComponents<Weapon>().FirstOrDefault();

					if ( weapon is null )
					{
						diagnostics.Add( new( AddonDiagnosticSeverity.Error, "EquipmentPrefab has no Weapon (or subclass) component." ) );
						valid = false;
					}
					else if ( resource.Type == EquipmentType.Tool && weapon is not Tool )
					{
						diagnostics.Add( new( AddonDiagnosticSeverity.Warning, "Equipment Type is Tool but the prefab does not use a Tool component." ) );
					}

					hasBotBehaviour = prefabScene.GetAllComponents<BotEquipmentBehaviour>().Any();
				}
			}
			catch ( Exception e )
			{
				diagnostics.Add( new( AddonDiagnosticSeverity.Error, $"Failed to inspect equipment prefab: {e.Message}" ) );
				valid = false;
			}
		}

		return new AddonEquipmentInfo
		{
			Resource = resource,
			View = view,
			IsValid = valid,
			HasBotBehaviour = hasBotBehaviour,
			PrefabPath = prefabPath,
			Diagnostics = diagnostics
		};
	}

	private static void LogWarningOnce( string message )
	{
		if ( string.IsNullOrEmpty( message ) )
			return;

		if ( LoggedMessages.Count > 512 )
			LoggedMessages.Clear();

		if ( LoggedMessages.Add( message ) )
			Log.Warning( message );
	}
}
