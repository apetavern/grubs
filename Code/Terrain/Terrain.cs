using Grubs.Drops;
using Grubs.Equipment.Gadgets.Ground;
using Grubs.Equipment.Gadgets.Projectiles;
using Grubs.Pawn;
using Grubs.Systems.Pawn.Grubs;
using Sandbox.Sdf;

namespace Grubs.Terrain;

[Title( "Grubs - Terrain" )]
public partial class GrubsTerrain : Component
{
	public static GrubsTerrain Instance { get; set; }

	[Property] public required Sdf2DWorld SdfWorld { get; set; }
	[Property] public required Water Water { get; set; }

	private Vector3 _initialSdfWorldPosition;
	private bool _hasInitialSdfWorldPosition;
	private int _generationVersion;

	[Sync( SyncFlags.FromHost )] public string SelectedMapId { get; set; } = "";

	public int? SeedOverride { get; set; }
	public bool IsInitializing { get; private set; }

	protected override void OnAwake()
	{
		base.OnAwake();
		Instance = this;
	}

	protected override void OnStart()
	{
		base.OnStart();
		ResetTerrainPositionToInitial();
		EnsureRendererHook();
	}

	protected override void OnDestroy()
	{
		DetachRendererHook();
		if ( Instance == this )
			Instance = null;
		base.OnDestroy();
	}

	protected override void OnUpdate()
	{
		SdfMemoryDiagnostics.Tick();
		UpdateSelectedMapVisuals();
		UpdateMapImageProjection();
	}

	public async void Init()
	{
		var version = ++_generationVersion;
		IsInitializing = true;

		try
		{
			Game.SetRandomSeed( (int)(DateTime.Now - DateTime.UnixEpoch).TotalSeconds );

			if ( !SdfWorld.IsValid() )
			{
				Log.Error( "SdfWorld was null, this should never happen. Please report this issue." );
				Game.Close();
				return;
			}

			ResetTerrainPositionToInitial();
			EnsureRendererHook();
			await Clear();

			await Task.MainThread();

			if ( !IsValid || !SdfWorld.IsValid() || version != _generationVersion )
				return;

			if ( SdfWorld.Transform is null )
			{
				Log.Error( "SdfWorld.Transform was null, this should never happen. Please report this issue." );
				Game.Close();
				return;
			}

			SdfWorld.WorldRotation = Rotation.FromRoll( 90f );

			if ( GrubsConfig.WorldTerrainType is GrubsConfig.TerrainType.Texture )
			{
				await SetupWorldFromMapAsync();
			}
			else
			{
				SelectedMapId = "";
				_appliedSelectedMapId = "";
				ResetMapImageState();
				await SetupGeneratedWorldAsync();
			}

			// Wait two physics steps so freshly generated SDF colliders are queryable by spawn traces.
			await Task.FixedUpdate();
			await Task.FixedUpdate();
		}
		finally
		{
			if ( version == _generationVersion )
				IsInitializing = false;
		}
	}

	private void ResetTerrainPositionToInitial()
	{
		if ( SdfWorld is null || !SdfWorld.IsValid() )
			return;

		if ( !_hasInitialSdfWorldPosition )
		{
			_initialSdfWorldPosition = SdfWorld.WorldPosition;
			_hasInitialSdfWorldPosition = true;
			return;
		}

		SdfWorld.WorldPosition = _initialSdfWorldPosition;
		_lastMapWorldPosition = _initialSdfWorldPosition;
	}

	public async Task Clear()
	{
		ResetTerrainPositionToInitial();
		await SdfWorld.ClearAsync();
		WorldTextureLength = 0;
		WorldTextureHeight = 0;
		SelectedMapId = "";
		_appliedSelectedMapId = "";
		ResetMapImageState();
	}

	public Vector3 FindSpawnLocation( bool inAir = false, float size = 16f, float maxAngle = 55f )
	{
		var existingGrubs = Scene.GetAllComponents<Grub>().Select( g => g.GameObject );
		var existingDrops = Scene.GetAllObjects( true ).Where( go => go.IsRoot && go.Tags.Has( "drop" ) );
		var allAvoidances = existingGrubs.Concat( existingDrops ).ToList();

		var maxWidth = WorldTextureLength > 0 ? WorldTextureLength : GrubsConfig.TerrainLength;
		var mapHeight = WorldTextureHeight > 0 ? WorldTextureHeight : GrubsConfig.TerrainHeight;
		var maxHeight = Math.Max( 128, mapHeight - 32 );
		var minHeight = 60;

		var halfWidth = MathF.Max( 20f, size * 0.65f );
		var clearanceHeight = MathF.Max( 72f, size + 44f );

		var dist = 128f;
		const int maxRetries = 1200;
		var retries = 0;
		Vector3? bestFallback = null;
		var bestFallbackDist = -1f;

		while ( retries < maxRetries )
		{
			retries++;

			var randX = Game.Random.Int( maxWidth ) - maxWidth / 2;
			var randZ = Game.Random.Int( minHeight + 32, maxHeight + 128 );
			var startPos = new Vector3( randX, 512, randZ );

			var tr = Scene.Trace.Ray( startPos, startPos + Vector3.Down * (maxHeight + 128) )
				.WithAnyTags( "solid", "player" )
				.Run();

			if ( !tr.Hit || tr.StartedSolid )
				continue;

			if ( tr.GameObject.IsValid() && tr.GameObject.Components.TryGet( out Grub _, FindMode.EverythingInSelfAndAncestors ) )
				continue;

			if ( Vector3.GetAngle( Vector3.Up, tr.Normal ) > maxAngle )
				continue;

			var footPos = tr.EndPosition;
			if ( footPos.z < minHeight )
				continue;

			var spawnPosition = inAir ? startPos : footPos + Vector3.Up * 4f;
			if ( spawnPosition.z < minHeight )
				continue;

			if ( inAir )
			{
				var airBox = new BBox( new Vector3( -halfWidth, -halfWidth, -halfWidth ), new Vector3( halfWidth, halfWidth, halfWidth ) );
				var airTr = Scene.Trace.Box( airBox, spawnPosition, spawnPosition )
					.WithAnyTags( "solid", "player" )
					.Run();
				if ( airTr.Hit || airTr.StartedSolid )
					continue;
			}
			else if ( !HasSpawnClearance( footPos, spawnPosition, halfWidth, clearanceHeight ) )
			{
				continue;
			}

			var minAvoidDist = GetMinDistance( allAvoidances, spawnPosition );
			if ( minAvoidDist > bestFallbackDist )
			{
				bestFallbackDist = minAvoidDist;
				bestFallback = spawnPosition;
			}

			dist = MathF.Min( dist, 128f - (128f * (retries / (float)maxRetries)) );
			if ( minAvoidDist < dist )
				continue;

			return spawnPosition;
		}

		return bestFallback ?? new Vector3( 0, 512, maxHeight );
	}

	private bool HasSpawnClearance( Vector3 footPos, Vector3 spawnPos, float halfWidth, float clearanceHeight )
	{
		// 1. Full standing volume clearance above the foot point.
		var bodyBox = new BBox( new Vector3( -halfWidth, -halfWidth, 4f ), new Vector3( halfWidth, halfWidth, clearanceHeight ) );
		var bodyTr = Scene.Trace.Box( bodyBox, footPos, footPos )
			.WithAnyTags( "solid", "player" )
			.Run();

		if ( bodyTr.Hit || bodyTr.StartedSolid )
			return false;

		// 2. Short vertical sweep from slightly above to ensure no overhanging lip clips the head.
		var sweepBox = new BBox( new Vector3( -halfWidth, -halfWidth, 0f ), new Vector3( halfWidth, halfWidth, clearanceHeight - 4f ) );
		var sweepTr = Scene.Trace.Box( sweepBox, spawnPos + Vector3.Up * 16f, spawnPos )
			.WithAnyTags( "solid", "player" )
			.Run();

		if ( sweepTr.Hit || sweepTr.StartedSolid )
			return false;

		// 3. Horizontal clearance rays at waist and head height to reject narrow crevices/spikes.
		var sideDist = halfWidth + 4f;
		foreach ( var zOffset in new[] { 20f, 48f } )
		{
			var origin = footPos + Vector3.Up * zOffset;
			var leftTr = Scene.Trace.Ray( origin, origin + Vector3.Backward * sideDist ).WithAnyTags( "solid" ).Run();
			if ( leftTr.Hit || leftTr.StartedSolid )
				return false;

			var rightTr = Scene.Trace.Ray( origin, origin + Vector3.Forward * sideDist ).WithAnyTags( "solid" ).Run();
			if ( rightTr.Hit || rightTr.StartedSolid )
				return false;
		}

		return true;
	}

	private static float GetMinDistance( List<GameObject> objects, Vector3 pos )
	{
		var minDist = float.MaxValue;
		foreach ( var go in objects )
		{
			if ( !go.IsValid() )
				continue;

			var d = pos.Distance( go.WorldPosition );
			if ( d < minDist )
				minDist = d;
		}

		return minDist;
	}

	/// <summary>
	/// Given a list of GameObjects to check against, determine if a position is valid to spawn at.
	/// </summary>
	private bool IsDistanceValid( List<GameObject> objects, Vector3 pos, float minDistance )
	{
		bool validSpawn = true;

		foreach ( var go in objects )
		{
			if ( !go.IsValid() )
				continue;

			if ( pos.Distance( go.WorldPosition ) < minDistance )
				validSpawn = false;
		}

		return validSpawn;
	}

	public async Task LowerTerrain( float amount )
	{
		if ( !IsValid || !SdfWorld.IsValid() )
			return;

		LowerTerrainEffects( amount );
		
		var targetPosition = SdfWorld.WorldPosition - Vector3.Up * amount;

		while ( IsValid && SdfWorld.IsValid() && Vector3.DistanceBetween( SdfWorld.WorldPosition, targetPosition ) > Time.Delta * 5f )
		{
			var currentPosition = SdfWorld.WorldPosition;
			SdfWorld.WorldPosition = Vector3.Lerp( SdfWorld.WorldPosition, targetPosition, Time.Delta * 3f );

			var positionOffset = Vector3.Up * (SdfWorld.WorldPosition.z - currentPosition.z);
			var movedObjects = new HashSet<GameObject>();

			foreach ( var grub in Scene.GetAllComponents<Grub>() )
			{
				if ( grub.IsValid() && !grub.IsProxy && movedObjects.Add( grub.GameObject ) )
					grub.WorldPosition += positionOffset;
			}

			foreach ( var crate in Scene.GetAllComponents<Crate>() )
			{
				if ( crate.IsValid() && movedObjects.Add( crate.GameObject ) )
					crate.WorldPosition += positionOffset;
			}

			foreach ( var projectile in Scene.GetAllComponents<PhysicsProjectile>() )
			{
				if ( projectile.IsValid() && movedObjects.Add( projectile.GameObject ) )
					projectile.WorldPosition += positionOffset;
			}

			foreach ( var proximity in Scene.GetAllComponents<ProximityExplosive>() )
			{
				if ( proximity.IsValid() && movedObjects.Add( proximity.GameObject ) )
					proximity.WorldPosition += positionOffset;
			}

			foreach ( var destructibleObject in Scene.GetAllComponents<DestructibleObject>() )
			{
				if ( destructibleObject.IsValid() && movedObjects.Add( destructibleObject.GameObject ) )
					destructibleObject.WorldPosition += positionOffset;
			}

			foreach ( var grave in Scene.GetAllObjects( true ).Where( go => go.IsValid() && go.Tags.Has( "grave" ) ) )
			{
				if ( movedObjects.Add( grave ) )
					grave.WorldPosition += positionOffset;
			}
			
			await Task.DelaySeconds( Time.Delta / 2f );

			if ( !IsValid || !SdfWorld.IsValid() )
				return;
		}

		if ( IsValid && SdfWorld.IsValid() )
			SdfWorld.WorldPosition = targetPosition;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	private void LowerTerrainEffects( float amount )
	{
		Log.Info( "Playing sudden death terrain lowering effects." );
		
		Sound.Play( "suddendeath_rumble" );

		_ = ScreenShake();

		if ( !Networking.IsHost && amount > 0f )
			_ = LowerClientOwnedGrubs( amount );
	}

	private async Task LowerClientOwnedGrubs( float amount )
	{
		await Task.MainThread();

		var remaining = amount;
		while ( IsValid && Scene.IsValid() && remaining > Time.Delta * 5f )
		{
			var step = remaining * MathF.Min( 1f, Time.Delta * 3f );
			remaining -= step;
			var offset = Vector3.Down * step;

			foreach ( var grub in Scene.GetAllComponents<Grub>() )
			{
				if ( grub.IsValid() && !grub.IsProxy )
					grub.WorldPosition += offset;
			}

			await Task.DelaySeconds( Time.Delta / 2f );
		}

		if ( IsValid && Scene.IsValid() && remaining > 0f )
		{
			var finalOffset = Vector3.Down * remaining;
			foreach ( var grub in Scene.GetAllComponents<Grub>() )
			{
				if ( grub.IsValid() && !grub.IsProxy )
					grub.WorldPosition += finalOffset;
			}
		}
	}

	private async Task ScreenShake()
	{
		await Task.MainThread();
			
		if ( !IsValid || !Scene.Camera.IsValid() )
			return;

		var progress = 0f;
		while ( progress < 1f )
		{
			progress += Time.Delta / 2f;
			Scene.Camera.WorldPosition += Vector3.Random * 6f;
			await Task.DelaySeconds( Time.Delta / 2f );

			if ( !IsValid || !Scene.Camera.IsValid() )
				return;
		}
	}

	protected override void DrawGizmos()
	{
		base.DrawGizmos();

		Gizmo.Transform = global::Transform.Zero;

		float l = GrubsConfig.TerrainLength;
		float h = GrubsConfig.TerrainHeight;
		Gizmo.Draw.LineBBox( new BBox( new Vector3( -l / 2f, 512f - 32f, 0f ), new Vector3( l / 2f, 512f + 96f, h ) ) );
	}

	public bool PointInside( Vector3 point )
	{
		var tr = Scene.Trace.Ray( point, point + Vector3.Right * 64f )
			.WithAnyTags( "solid" )
			.Size( 2f )
			.Run();

		return tr.Hit;
	}

	[ConCmd( "gr_set_seed" )]
	public static void SetSeedOverride( int seed )
	{
		if ( !Networking.IsHost || !Instance.IsValid() )
			return;

		Instance.SeedOverride = seed;
		Instance.Init();
	}
}
