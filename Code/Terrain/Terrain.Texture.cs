using Grubs.Addons;
using Sandbox.Sdf;

namespace Grubs.Terrain;

public partial class GrubsTerrain
{
	async Task SetupWorldFromMapAsync()
	{
		var version = _generationVersion;
		var entry = MapCatalog.ResolveSelected( GrubsConfig.WorldTerrainType, GrubsConfig.WorldMapId, GrubsConfig.WorldTerrainTexture );

		if ( entry is null )
		{
			SelectedMapId = "";
			_appliedSelectedMapId = "";
			ResetMapImageState();
			await SetupGeneratedWorldAsync();
			return;
		}

		if ( entry.RenderMode == MapRenderMode.LegacyLayers )
		{
			var ok = await SetupLegacyTextureWorldAsync( entry, version );

			if ( !IsValid || !SdfWorld.IsValid() || version != _generationVersion )
				return;

			if ( !ok )
			{
				Log.Error( $"Failed to load built-in map '{entry.Id}'; falling back to generated terrain." );
				SelectedMapId = "";
				_appliedSelectedMapId = "";
				ResetMapImageState();
				await SetupGeneratedWorldAsync();
			}

			return;
		}

		var mapOk = await SetupMapImageWorldAsync( entry, version );

		if ( !IsValid || !SdfWorld.IsValid() || version != _generationVersion )
			return;

		if ( mapOk )
			return;

		Log.Error( $"Failed to load add-on map '{entry.Id}'; falling back to built-in map '{GrubsConfig.WorldTerrainTexture}'." );
		var fallback = MapCatalog.GetBuiltin( GrubsConfig.WorldTerrainTexture );
		var fallbackOk = await SetupLegacyTextureWorldAsync( fallback, version );

		if ( !IsValid || !SdfWorld.IsValid() || version != _generationVersion )
			return;

		if ( !fallbackOk )
		{
			Log.Error( $"Failed to load fallback built-in map '{fallback.Id}'; falling back to generated terrain." );
			SelectedMapId = "";
			_appliedSelectedMapId = "";
			ResetMapImageState();
			await SetupGeneratedWorldAsync();
		}
	}

	async Task<bool> SetupLegacyTextureWorldAsync( MapEntry entry, int version )
	{
		ResetMapImageState();

		var mapSdfTexture = await Texture.LoadAsync( entry.ForegroundPath );

		if ( !IsValid || !SdfWorld.IsValid() || version != _generationVersion )
			return false;

		if ( mapSdfTexture is null || mapSdfTexture.IsError || mapSdfTexture.Width <= 0 || mapSdfTexture.Height <= 0 )
		{
			Log.Error( $"Failed to load map foreground texture '{entry.ForegroundPath}'." );
			return false;
		}

		SelectedMapId = entry.Id;
		_appliedSelectedMapId = entry.Id;

		WorldTextureHeight = mapSdfTexture.Height * 2;
		WorldTextureLength = mapSdfTexture.Width * 2;

		GrubsConfig.TerrainLength = mapSdfTexture.Width * 2;
		GrubsConfig.TerrainHeight = mapSdfTexture.Height * 2;

		var mapSdf = new TextureSdf( mapSdfTexture, 10, mapSdfTexture.Width * 2f, pivot: 0f );
		var transformedSdf = mapSdf.Transform( new Vector2( -GrubsConfig.TerrainLength / 2f, -64f ) );

		var cfg = new MaterialsConfig( true, true );
		var materials = GetActiveMaterials( cfg );

		await SdfWorld.AddAsync( transformedSdf, materials.ElementAt( 0 ).Key );

		if ( !IsValid || !SdfWorld.IsValid() || version != _generationVersion )
			return false;

		var backTexture = await Texture.LoadAsync( entry.BackgroundPath );

		if ( !IsValid || !SdfWorld.IsValid() || version != _generationVersion )
			return false;

		if ( backTexture is null || backTexture.IsError || backTexture.Width <= 0 || backTexture.Height <= 0 )
		{
			Log.Warning( $"Failed to load map background texture '{entry.BackgroundPath}'; skipping background layer." );
			return true;
		}

		mapSdf = new TextureSdf( backTexture, 10, backTexture.Width * 2f, pivot: 0f );
		transformedSdf = mapSdf.Transform( new Vector2( -GrubsConfig.TerrainLength / 2f, -64f ) );

		await SdfWorld.AddAsync( transformedSdf, materials.ElementAt( 1 ).Key );
		return true;
	}

	async Task<bool> SetupMapImageWorldAsync( MapEntry entry, int version )
	{
		if ( string.IsNullOrWhiteSpace( entry.ImagePath ) )
		{
			Log.Error( $"Add-on map '{entry.Id}' has no image path." );
			return false;
		}

		if ( MapMaterial is null || !MapMaterial.IsValid )
		{
			Log.Error( "Map SDF layer 'materials/sdf/map.sdflayer' is missing or invalid." );
			return false;
		}

		Texture mapTexture = null;

		try
		{
			mapTexture = await Texture.LoadAsync( entry.ImagePath );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Failed to load map image '{entry.ImagePath}': {e.Message}" );
		}

		if ( !IsValid || !SdfWorld.IsValid() || version != _generationVersion )
			return false;

		if ( mapTexture is null || mapTexture.IsError || mapTexture.Width <= 0 || mapTexture.Height <= 0 )
		{
			Log.Error( $"Failed to load add-on map image '{entry.ImagePath}' for map '{entry.Id}'." );
			return false;
		}

		ISdf2D mapSdf;

		try
		{
			mapSdf = new AlphaMaskSdf( mapTexture, mapTexture.Width * 2f );
		}
		catch ( Exception e )
		{
			Log.Error( e, $"Failed to create SDF for map '{entry.Id}'." );
			return false;
		}

		var width = mapTexture.Width * 2;
		var height = mapTexture.Height * 2;

		WorldTextureLength = width;
		WorldTextureHeight = height;

		GrubsConfig.TerrainLength = width;
		GrubsConfig.TerrainHeight = height;

		var transformedSdf = mapSdf.Transform( new Vector2( -width / 2f, -64f ) );

		EnsureRendererHook();
		SetMapImageState( mapTexture, mapTexture.Width, mapTexture.Height );

		SelectedMapId = entry.Id;
		_appliedSelectedMapId = entry.Id;

		try
		{
			await SdfWorld.AddAsync( transformedSdf, MapMaterial );
		}
		catch ( Exception e )
		{
			Log.Error( e, $"Failed to build SDF chunks for map '{entry.Id}'." );
			return false;
		}

		ApplyMapAttributesToChunks();
		return true;
	}

	[ConCmd( "gr_reload_texture_terrain" )]
	public static void RegenerateTextureTerrain()
	{
		if ( (!Game.IsEditor && !Networking.IsHost) || !Instance.IsValid() )
			return;

		Instance.ResetTextureTerrain();
	}

	private async void ResetTextureTerrain()
	{
		if ( SdfWorld is null || !SdfWorld.IsValid() )
			return;

		var version = ++_generationVersion;

		ResetTerrainPositionToInitial();
		await SdfWorld.ClearAsync();

		if ( !IsValid || !SdfWorld.IsValid() || version != _generationVersion )
			return;

		WorldTextureLength = 0;
		WorldTextureHeight = 0;
		ResetMapImageState();
		SelectedMapId = "";
		_appliedSelectedMapId = "";
		await SetupWorldFromMapAsync();
	}
}
