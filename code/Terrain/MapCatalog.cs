using Grubs.Addons;

namespace Grubs.Terrain;

public enum MapRenderMode
{
	LegacyLayers,
	MapImage
}

public sealed class MapTextureInfo
{
	public bool Checked { get; set; }
	public bool Loaded { get; set; }
	public int PixelWidth { get; set; }
	public int PixelHeight { get; set; }
	public bool AlphaAllTransparent { get; set; }
	public bool AlphaAllOpaque { get; set; }
	public List<AddonDiagnostic> Diagnostics { get; } = new();

	public bool HasErrors => Diagnostics.Exists( d => d.Severity == AddonDiagnosticSeverity.Error );
	public int WorldWidth => PixelWidth * 2;
	public int WorldHeight => PixelHeight * 2;
}

public sealed class MapEntry
{
	public string Id { get; init; } = "";
	public string DisplayName { get; init; } = "";
	public string Description { get; init; } = "";
	public string PreviewPath { get; init; } = "";
	public MapRenderMode RenderMode { get; init; } = MapRenderMode.LegacyLayers;
	public GrubsConfig.TerrainTexture BuiltinTexture { get; init; }
	public GrubsMapResource MapResource { get; init; }
	public AddonView AddonView { get; init; }
	public bool IsAddon => MapResource is not null;
	public bool IsLarge { get; set; }
	public string ForegroundPath { get; init; } = "";
	public string BackgroundPath { get; init; } = "";
	public string ImagePath { get; init; } = "";
	public List<AddonDiagnostic> Diagnostics { get; init; } = new();
	public MapTextureInfo TextureInfo { get; set; }

	public string AddonId => AddonView?.Key ?? "";
	public bool HasStructuralErrors => Diagnostics.Exists( d => d.Severity == AddonDiagnosticSeverity.Error );
	public bool HasErrors => HasStructuralErrors || TextureInfo?.HasErrors == true;
	public bool IsValid => !HasErrors;
	public IEnumerable<AddonDiagnostic> AllDiagnostics => Diagnostics.Concat( TextureInfo?.Diagnostics ?? Enumerable.Empty<AddonDiagnostic>() );
}

/// <summary>
/// Merges built-in terrain maps (legacy two-layer tiling path) with valid add-on image maps.
/// </summary>
public static class MapCatalog
{
	private static readonly Logger Log = new( "MapCatalog" );
	private const int MaxWidth = 4096;
	private const int MaxHeight = 2048;
	private const int RecommendedWidth = 2048;
	private const int RecommendedHeight = 1024;

	private static List<MapEntry> _builtins;
	private static List<MapEntry> _addonEntries;
	private static readonly Dictionary<string, MapTextureInfo> TextureCache = new( StringComparer.OrdinalIgnoreCase );
	private static Task _validationTask;
	private static int _revision;

	public static int Revision => _revision;

	public static void Invalidate()
	{
		_addonEntries = null;
		TextureCache.Clear();
		_revision++;
	}

	public static string BuiltinId( GrubsConfig.TerrainTexture texture )
	{
		return $"builtin:{texture.ToString().ToLowerInvariant()}";
	}

	public static IReadOnlyList<MapEntry> BuiltinEntries
	{
		get
		{
			_builtins ??= CreateBuiltinEntries();
			return _builtins;
		}
	}

	private static List<MapEntry> CreateBuiltinEntries()
	{
		var list = new List<MapEntry>();

		foreach ( var texture in Enum.GetValues<GrubsConfig.TerrainTexture>() )
		{
			var key = texture.ToString().ToLowerInvariant();
			list.Add( new MapEntry
			{
				Id = BuiltinId( texture ),
				DisplayName = FormatBuiltinName( texture ),
				Description = "",
				PreviewPath = $"textures/texturelevels/{key}.png",
				RenderMode = MapRenderMode.LegacyLayers,
				BuiltinTexture = texture,
				IsLarge = IsLargeBuiltin( texture ),
				ForegroundPath = $"textures/texturelevels/{key}.png",
				BackgroundPath = $"textures/texturelevels/{key}_back.png"
			} );
		}

		return list;
	}

	private static bool IsLargeBuiltin( GrubsConfig.TerrainTexture map )
	{
		return map is GrubsConfig.TerrainTexture.Hightower
			or GrubsConfig.TerrainTexture.Archipelago
			or GrubsConfig.TerrainTexture.Sandcastle
			or GrubsConfig.TerrainTexture.Shipwreck
			or GrubsConfig.TerrainTexture.Volcano
			or GrubsConfig.TerrainTexture.Viaduct;
	}

	private static string FormatBuiltinName( GrubsConfig.TerrainTexture map )
	{
		return map switch
		{
			GrubsConfig.TerrainTexture.AntFarm => "Ant Farm",
			GrubsConfig.TerrainTexture.SkullIsland => "Skull Island",
			_ => map.ToString()
		};
	}

	public static MapEntry GetBuiltin( GrubsConfig.TerrainTexture texture )
	{
		var id = BuiltinId( texture );
		return BuiltinEntries.FirstOrDefault( e => string.Equals( e.Id, id, StringComparison.OrdinalIgnoreCase ) )
			?? BuiltinEntries.FirstOrDefault();
	}

	public static MapEntry FindById( string id )
	{
		if ( string.IsNullOrWhiteSpace( id ) )
			return null;

		return BuiltinEntries.FirstOrDefault( e => string.Equals( e.Id, id, StringComparison.OrdinalIgnoreCase ) )
			?? GetAddonEntries().FirstOrDefault( e => string.Equals( e.Id, id, StringComparison.OrdinalIgnoreCase ) );
	}

	public static IReadOnlyList<MapEntry> GetAddonEntries()
	{
		_addonEntries ??= BuildAddonEntries();
		return _addonEntries;
	}

	public static MapEntry FindAddonEntry( GrubsMapResource resource )
	{
		if ( resource is null )
			return null;

		return GetAddonEntries().FirstOrDefault( e =>
			ReferenceEquals( e.MapResource, resource )
			|| string.Equals( e.MapResource?.ResourcePath, resource.ResourcePath, StringComparison.OrdinalIgnoreCase ) );
	}

	public static List<MapEntry> GetEntriesForAddon( string addonKey )
	{
		if ( string.IsNullOrWhiteSpace( addonKey ) )
			return new List<MapEntry>();

		return GetAddonEntries()
			.Where( e => string.Equals( e.AddonView?.Key, addonKey, StringComparison.OrdinalIgnoreCase ) )
			.ToList();
	}

	private static List<MapEntry> BuildAddonEntries()
	{
		var entries = new List<MapEntry>();
		var snapshot = AddonCatalog.GetSnapshot();
		var maps = ResourceLibrary.GetAll<GrubsMapResource>()
			.Where( m => m is not null )
			.ToList();

		var idCounts = maps
			.Where( m => !string.IsNullOrWhiteSpace( m.Id ) )
			.GroupBy( m => m.Id, StringComparer.OrdinalIgnoreCase )
			.ToDictionary( g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase );

		foreach ( var map in maps )
		{
			var view = snapshot.FindViewForResource( map.ResourcePath );
			if ( view is null )
				continue;

			var diagnostics = new List<AddonDiagnostic>();

			if ( !view.IsValid )
				diagnostics.Add( new( AddonDiagnosticSeverity.Error, "Add-on has validation errors." ) );

			var id = map.Id?.Trim() ?? "";
			if ( string.IsNullOrEmpty( id ) )
			{
				diagnostics.Add( new( AddonDiagnosticSeverity.Error, "Map Id is empty." ) );
			}
			else if ( id.StartsWith( "builtin:", StringComparison.OrdinalIgnoreCase ) )
			{
				diagnostics.Add( new( AddonDiagnosticSeverity.Error, "Map Id must not use the reserved 'builtin:' prefix." ) );
			}
			else if ( !AddonCatalog.IsValidId( id, out var idError ) )
			{
				diagnostics.Add( new( AddonDiagnosticSeverity.Error, $"Invalid map Id: {idError}." ) );
			}
			else if ( idCounts.TryGetValue( id, out var count ) && count > 1 )
			{
				diagnostics.Add( new( AddonDiagnosticSeverity.Error, $"Duplicate map Id '{id}' ({count} maps)." ) );
			}

			var imagePath = map.Image?.Trim() ?? "";
			if ( string.IsNullOrEmpty( imagePath ) )
				diagnostics.Add( new( AddonDiagnosticSeverity.Error, "Map Image path is empty." ) );

			var name = map.Name?.Trim() ?? "";
			if ( string.IsNullOrEmpty( name ) )
			{
				name = map.ResourceName;
				diagnostics.Add( new( AddonDiagnosticSeverity.Warning, "Map Name is empty; using resource name." ) );
			}

			var entry = new MapEntry
			{
				Id = id,
				DisplayName = name,
				Description = map.Description ?? "",
				PreviewPath = imagePath,
				RenderMode = MapRenderMode.MapImage,
				MapResource = map,
				AddonView = view,
				ImagePath = imagePath,
				IsLarge = map.IsLarge,
				Diagnostics = diagnostics
			};

			if ( !string.IsNullOrEmpty( imagePath ) && TextureCache.TryGetValue( imagePath, out var cached ) )
			{
				entry.TextureInfo = cached;
				UpdateLarge( entry );
			}

			entries.Add( entry );
		}

		return entries
			.OrderBy( e => e.AddonView?.Title ?? "", StringComparer.OrdinalIgnoreCase )
			.ThenBy( e => e.DisplayName ?? "", StringComparer.OrdinalIgnoreCase )
			.ThenBy( e => e.Id ?? "", StringComparer.OrdinalIgnoreCase )
			.ToList();
	}

	private static void UpdateLarge( MapEntry entry )
	{
		if ( entry is null || entry.MapResource is null )
			return;

		var info = entry.TextureInfo;
		entry.IsLarge = entry.MapResource.IsLarge
			|| (info is { Loaded: true } && (info.PixelWidth > 1280 || info.PixelHeight > 640));
	}

	/// <summary>
	/// Maps available for selection: all built-ins in enum order, then valid included add-on maps.
	/// </summary>
	public static List<MapEntry> GetAvailableMaps( AddonSessionConfig config = null )
	{
		config ??= AddonManager.GetEffectiveConfig();

		var result = new List<MapEntry>( BuiltinEntries );

		foreach ( var entry in GetAddonEntries() )
		{
			if ( !entry.IsValid )
				continue;

			if ( entry.AddonView is null || !entry.AddonView.IsValid )
				continue;

			if ( !config.IsIncluded( entry.AddonView.Id, entry.AddonView.EnabledByDefault ) )
				continue;

			result.Add( entry );
		}

		return result;
	}

	/// <summary>
	/// Resolves the selected map for the Texture terrain type. Never returns a map with errors;
	/// falls back to the legacy built-in texture map when the selected id is unavailable.
	/// </summary>
	public static MapEntry ResolveSelected( GrubsConfig.TerrainType type, string mapId, GrubsConfig.TerrainTexture legacyTexture,
		AddonSessionConfig config = null )
	{
		if ( type != GrubsConfig.TerrainType.Texture )
			return null;

		var fallback = GetBuiltin( legacyTexture );

		if ( string.IsNullOrWhiteSpace( mapId ) )
			return fallback;

		var available = GetAvailableMaps( config );
		var found = available.FirstOrDefault( e => string.Equals( e.Id, mapId, StringComparison.OrdinalIgnoreCase ) );

		if ( found is not null )
			return found;

		var known = FindById( mapId );
		var reason = known is null ? "unknown map id"
			: known.HasErrors ? "map validation failed"
			: "the add-on is excluded";

		Log.Warning( $"Selected map '{mapId}' is unavailable ({reason}); falling back to built-in map '{fallback.Id}'." );
		return fallback;
	}

	public static string GetSelectedId()
	{
		if ( GrubsConfig.WorldTerrainType != GrubsConfig.TerrainType.Texture )
			return "";

		if ( !string.IsNullOrWhiteSpace( GrubsConfig.WorldMapId ) )
			return GrubsConfig.WorldMapId;

		return BuiltinId( GrubsConfig.WorldTerrainTexture );
	}

	public static bool IsSelected( MapEntry entry )
	{
		if ( entry is null )
			return false;

		return string.Equals( GetSelectedId(), entry.Id, StringComparison.OrdinalIgnoreCase );
	}

	public static void SelectMap( MapEntry entry )
	{
		if ( entry is null )
			return;

		GrubsConfig.WorldTerrainType = GrubsConfig.TerrainType.Texture;
		GrubsConfig.WorldMapId = entry.Id;

		if ( !entry.IsAddon )
			GrubsConfig.WorldTerrainTexture = entry.BuiltinTexture;
	}

	public static bool NeedsLargerTerrain()
	{
		if ( GrubsConfig.WorldTerrainType == GrubsConfig.TerrainType.Texture )
		{
			var selected = FindById( GetSelectedId() );
			return selected is not null && !selected.IsLarge;
		}

		return GrubsConfig.TerrainLength < 3072;
	}

	/// <summary>
	/// Loads and validates add-on map PNGs (dimensions and alpha statistics). Safe to call repeatedly.
	/// </summary>
	public static async Task ValidateAllAsync( bool force = false )
	{
		if ( _validationTask is { IsCompleted: false } inFlight )
		{
			if ( !force )
			{
				await inFlight;
				return;
			}

			try { await inFlight; } catch ( Exception ) { }
		}

		_validationTask = ValidateAllInternalAsync( force );
		await _validationTask;

		if ( GrubsTerrain.Instance is not null && GrubsTerrain.Instance.IsValid() )
			GrubsTerrain.Instance.OnAddonConfigChanged();
	}

	private static async Task ValidateAllInternalAsync( bool force )
	{
		var entries = GetAddonEntries();

		foreach ( var entry in entries )
		{
			if ( string.IsNullOrEmpty( entry.ImagePath ) )
				continue;

			var key = entry.ImagePath;

			if ( !TextureCache.TryGetValue( key, out var info ) )
				TextureCache[key] = info = new MapTextureInfo();

			entry.TextureInfo = info;

			if ( info.Checked && !force )
			{
				UpdateLarge( entry );
				continue;
			}

			info.Diagnostics.Clear();
			info.Loaded = false;

			Texture texture = null;
			try
			{
				texture = await Texture.LoadAsync( key );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Failed to load map image '{key}': {e.Message}" );
			}

			await GameTask.MainThread();

			if ( texture is null || texture.IsError || texture.ResourceId == 0 )
			{
				info.Checked = true;
				info.Diagnostics.Add( new( AddonDiagnosticSeverity.Error, $"Failed to load map image '{key}'." ) );
				UpdateLarge( entry );
				continue;
			}

			var width = texture.Width;
			var height = texture.Height;
			info.PixelWidth = width;
			info.PixelHeight = height;
			info.Loaded = width > 0 && height > 0;

			if ( !info.Loaded )
			{
				info.Diagnostics.Add( new( AddonDiagnosticSeverity.Error, $"Map image '{key}' has invalid dimensions {width}x{height}." ) );
			}
			else
			{
				if ( width < 2 || height < 2 || width > MaxWidth || height > MaxHeight )
					info.Diagnostics.Add( new( AddonDiagnosticSeverity.Error, $"Map image {width}x{height} is outside the allowed 2x2..{MaxWidth}x{MaxHeight} range." ) );
				else if ( width > RecommendedWidth || height > RecommendedHeight )
					info.Diagnostics.Add( new( AddonDiagnosticSeverity.Warning, $"Map image {width}x{height} is larger than the recommended {RecommendedWidth}x{RecommendedHeight}; this uses more memory and build time." ) );

				if ( height > width )
					info.Diagnostics.Add( new( AddonDiagnosticSeverity.Warning, $"Map image height ({height}) exceeds width ({width}); landscape maps are recommended." ) );

				var pixels = texture.GetPixels();

				if ( pixels is null || pixels.Length == 0 )
				{
					info.Diagnostics.Add( new( AddonDiagnosticSeverity.Error, "Map image pixels could not be read." ) );
				}
				else
				{
					var allTransparent = true;
					var allOpaque = true;

					foreach ( var pixel in pixels )
					{
						if ( pixel.a > 0 ) allTransparent = false;
						if ( pixel.a < 255 ) allOpaque = false;

						if ( !allTransparent && !allOpaque )
							break;
					}

					info.AlphaAllTransparent = allTransparent;
					info.AlphaAllOpaque = allOpaque;

					if ( allTransparent )
					{
						info.Diagnostics.Add( new( AddonDiagnosticSeverity.Error, "Map image alpha mask is fully transparent (no solid terrain)." ) );
					}
					else if ( allOpaque )
					{
						info.Diagnostics.Add( new( AddonDiagnosticSeverity.Warning, "Map image alpha mask is fully opaque (no air/spawn space)." ) );
					}
					else if ( pixels.Length >= width * height )
					{
						var lowerHalfSolid = false;
						for ( var y = height / 2; y < height && !lowerHalfSolid; y++ )
						{
							var rowStart = y * width;
							for ( var x = 0; x < width; x++ )
							{
								if ( pixels[rowStart + x].a > 0 )
								{
									lowerHalfSolid = true;
									break;
								}
							}
						}

						if ( !lowerHalfSolid )
							info.Diagnostics.Add( new( AddonDiagnosticSeverity.Warning, "No solid terrain in the lower half of the map image; grubs may fail to spawn." ) );
					}
				}
			}

			info.Checked = true;

			foreach ( var target in entries )
			{
				if ( string.Equals( target.ImagePath, key, StringComparison.OrdinalIgnoreCase ) )
				{
					target.TextureInfo = info;
					UpdateLarge( target );
				}
			}
		}

		_revision++;
	}

	[ConCmd( "gr_maps_list" )]
	public static void ListMapsCommand()
	{
		Log.Info( "=== BUILT-IN MAPS ===" );
		foreach ( var entry in BuiltinEntries )
			Log.Info( $"{entry.Id} | {entry.DisplayName}{(entry.IsLarge ? " [LARGE]" : "")}" );

		var addonEntries = GetAddonEntries();

		Log.Info( $"=== ADD-ON MAPS ({addonEntries.Count}) ===" );
		foreach ( var entry in addonEntries )
		{
			var status = entry.IsValid ? "OK" : "INVALID";
			Log.Info( $"{entry.Id} | {entry.DisplayName} | addon={entry.AddonId} | {status}{(entry.IsLarge ? " [LARGE]" : "")}" );

			foreach ( var diagnostic in entry.AllDiagnostics )
				Log.Info( $"  [{diagnostic.Severity}] {diagnostic.Message}" );
		}
	}

	[ConCmd( "gr_map_select" )]
	public static void SelectMapCommand( string id )
	{
		if ( !Networking.IsHost )
		{
			Log.Warning( "gr_map_select is host-only." );
			return;
		}

		var entry = GetAvailableMaps().FirstOrDefault( e => string.Equals( e.Id, id, StringComparison.OrdinalIgnoreCase ) );

		if ( entry is null )
		{
			Log.Warning( $"Map '{id}' is not available. Use gr_maps_list to see valid ids." );
			return;
		}

		SelectMap( entry );
		Log.Info( $"Selected map '{entry.Id}'." );

		if ( GrubsTerrain.Instance.IsValid() )
			GrubsTerrain.Instance.Init();
	}
}
