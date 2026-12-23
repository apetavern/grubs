using Sandbox.Sdf;

namespace Grubs.Terrain;

public partial class GrubsTerrain
{
	private bool _isMapImageWorld;
	private Texture _mapImageTexture;
	private int _mapPixelWidth = 1024;
	private int _mapPixelHeight = 512;
	private Vector3 _lastMapWorldPosition;
	private bool _rendererHookAttached;
	private string _appliedSelectedMapId = "";
	private Texture _fallbackMapTexture;

	public bool IsMapImageWorld => _isMapImageWorld;

	private void EnsureRendererHook()
	{
		if ( _rendererHookAttached || SdfWorld is null || !SdfWorld.IsValid() )
			return;

		SdfWorld.ChunkRendererChanged += OnChunkRendererChanged;
		_rendererHookAttached = true;
	}

	private void DetachRendererHook()
	{
		if ( !_rendererHookAttached || SdfWorld is null || !SdfWorld.IsValid() )
			return;

		SdfWorld.ChunkRendererChanged -= OnChunkRendererChanged;
		_rendererHookAttached = false;
	}

	private void OnChunkRendererChanged( Sdf2DChunk chunk )
	{
		ApplyMapAttributes( chunk );
	}

	private bool IsMapLayer( Sdf2DChunk chunk )
	{
		if ( chunk is null || chunk.Resource is null || MapMaterial is null )
			return false;

		return ReferenceEquals( chunk.Resource, MapMaterial )
			|| string.Equals( chunk.Resource.ResourcePath, MapMaterial.ResourcePath, StringComparison.OrdinalIgnoreCase );
	}

	private void ApplyMapAttributes( Sdf2DChunk chunk )
	{
		if ( !_isMapImageWorld || chunk is null || !IsMapLayer( chunk ) )
			return;

		var renderer = chunk.Renderer;

		if ( renderer is null )
			return;

		var texture = _mapImageTexture ?? (_fallbackMapTexture ??= Texture.White);

		renderer.Attributes.Set( "MapTexture", texture );
		renderer.Attributes.Set( "MapParams", GetMapImageParams( _mapPixelWidth, _mapPixelHeight ) );
		renderer.Attributes.Set( "MapTint", _mapImageTexture is not null
			? new Vector4( 1f, 1f, 1f, 1f )
			: new Vector4( 0.62f, 0.48f, 0.34f, 1f ) );
	}

	private void ApplyMapAttributesToChunks()
	{
		if ( !_isMapImageWorld || SdfWorld is null || !SdfWorld.IsValid() )
			return;

		foreach ( var chunk in SdfWorld.Chunks )
			ApplyMapAttributes( chunk );

		_lastMapWorldPosition = SdfWorld.WorldPosition;
	}

	private void UpdateMapImageProjection()
	{
		if ( !_isMapImageWorld || SdfWorld is null || !SdfWorld.IsValid() )
			return;

		var pos = SdfWorld.WorldPosition;
		if ( pos == _lastMapWorldPosition )
			return;

		_lastMapWorldPosition = pos;
		ApplyMapAttributesToChunks();
	}

	private void SetMapImageState( Texture texture, int pixelWidth, int pixelHeight )
	{
		_isMapImageWorld = true;
		_mapImageTexture = texture;
		_mapPixelWidth = pixelWidth > 0 ? pixelWidth : 1024;
		_mapPixelHeight = pixelHeight > 0 ? pixelHeight : 512;
	}

	private void ResetMapImageState()
	{
		_isMapImageWorld = false;
		_mapImageTexture = null;
		_mapPixelWidth = 1024;
		_mapPixelHeight = 512;
	}

	private void UpdateSelectedMapVisuals()
	{
		if ( string.Equals( _appliedSelectedMapId, SelectedMapId, StringComparison.Ordinal ) )
			return;

		_appliedSelectedMapId = SelectedMapId;
		_ = ApplySyncedMapVisualsAsync( SelectedMapId );
	}

	private async Task ApplySyncedMapVisualsAsync( string mapId )
	{
		if ( string.IsNullOrEmpty( mapId ) )
		{
			ResetMapImageState();
			return;
		}

		var entry = MapCatalog.FindById( mapId );

		if ( entry is null || entry.RenderMode != MapRenderMode.MapImage )
		{
			if ( entry is null )
				Log.Warning( $"Synced map '{mapId}' is not present locally; rendering built-in fallback materials." );

			ResetMapImageState();
			return;
		}

		// Publish a safe fallback before the texture finishes loading so chunks built meanwhile get attributes.
		var guessInfo = entry.TextureInfo is { Loaded: true } loadedInfo ? loadedInfo : null;
		var guessWidth = guessInfo?.PixelWidth ?? 1024;
		var guessHeight = guessInfo?.PixelHeight ?? 512;
		SetMapImageState( null, guessWidth, guessHeight );
		ApplyMapAttributesToChunks();

		Texture texture = null;

		try
		{
			texture = await Texture.LoadAsync( entry.ImagePath );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Failed to load map image '{entry.ImagePath}': {e.Message}" );
		}

		if ( !IsValid || !SdfWorld.IsValid() )
			return;

		if ( !string.Equals( SelectedMapId, mapId, StringComparison.Ordinal ) )
			return;

		if ( texture is null || texture.IsError || texture.Width <= 0 || texture.Height <= 0 )
		{
			Log.Error( $"Map image '{entry.ImagePath}' for synced map '{mapId}' could not be loaded; using fallback texture." );
			SetMapImageState( null, guessWidth, guessHeight );
			ApplyMapAttributesToChunks();
			return;
		}

		SetMapImageState( texture, texture.Width, texture.Height );
		ApplyMapAttributesToChunks();
	}

	private Vector4 GetMapImageParams( int pixelWidth, int pixelHeight )
	{
		var width = pixelWidth * 2f;
		var height = pixelHeight * 2f;

		var transform = SdfWorld is not null && SdfWorld.IsValid()
			? SdfWorld.Transform.World
			: Transform.World;

		// SDF local map rect is (-width/2, -64) .. (width/2, height - 64). Shader UVs use world X/Z,
		// so convert the rect into world space to keep the image aligned with the terrain silhouette.
		var min = transform.PointToWorld( new Vector3( -width * 0.5f, -64f, 0f ) );
		var max = transform.PointToWorld( new Vector3( width * 0.5f, height - 64f, 0f ) );

		return new Vector4(
			MathF.Min( min.x, max.x ),
			MathF.Min( min.z, max.z ),
			MathF.Abs( max.x - min.x ),
			MathF.Abs( max.z - min.z ) );
	}


	/// <summary>
	/// Called when add-on inclusion or multipliers change. If the selected add-on map belongs to an
	/// excluded or invalid add-on, the host falls back to the legacy built-in texture map.
	/// </summary>
	public void OnAddonConfigChanged()
	{
		if ( !Networking.IsHost )
			return;

		if ( GrubsConfig.WorldTerrainType != GrubsConfig.TerrainType.Texture )
			return;

		var selectedId = GrubsConfig.WorldMapId;

		if ( string.IsNullOrWhiteSpace( selectedId ) )
			return;

		var available = MapCatalog.GetAvailableMaps();
		if ( available.Any( e => string.Equals( e.Id, selectedId, StringComparison.OrdinalIgnoreCase ) ) )
			return;

		var fallback = MapCatalog.GetBuiltin( GrubsConfig.WorldTerrainTexture );
		Log.Warning( $"Selected map '{selectedId}' is no longer available; falling back to '{fallback.Id}'." );
		MapCatalog.SelectMap( fallback );
		Init();
	}
}
