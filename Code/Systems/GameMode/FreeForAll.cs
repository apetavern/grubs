using Grubs.Addons;
using Grubs.Common;
using Grubs.Drops;
using Grubs.Equipment.Gadgets.Ground;
using Grubs.Helpers;
using Grubs.Pawn;
using Grubs.Systems.Network;
using Grubs.Systems.Pawn;
using Grubs.Systems.Pawn.Grubs;
using Grubs.Systems.Wind;
using Grubs.Terrain;

namespace Grubs.Systems.GameMode;

[Title( "Grubs - Free For All" ), Category( "Grubs/Game Mode" )]
public sealed class FreeForAll : BaseGameMode
{
	private static readonly Logger Log = new( "FreeForAll" );
	
	public override string Name => ActiveMatchMode switch
	{
		GrubsConfig.MatchMode.Scavenger => "Scavenger",
		GrubsConfig.MatchMode.RopeAndMelee => "Rope & Melee",
		GrubsConfig.MatchMode.Minefield => "Minefield",
		GrubsConfig.MatchMode.BunkerSiege => "Bunker Siege",
		GrubsConfig.MatchMode.Knockback => "Knockback",
		GrubsConfig.MatchMode.ArsenalRoulette => "Arsenal Roulette",
		_ => "Free For All"
	};

	[Sync( SyncFlags.FromHost )]
	public GrubsConfig.MatchMode ActiveMatchMode { get; private set; } = GrubsConfig.MatchMode.FreeForAll;
	
	[Sync( SyncFlags.FromHost )]
	public FreeForAllState State { get; set; } = FreeForAllState.Lobby;

	[Sync( SyncFlags.FromHost )]
	private NetList<Player> PlayerQueue { get; set; } = new();
	
	[Sync( SyncFlags.FromHost )]
	public Player ActivePlayer { get; private set; }
	
	[Sync( SyncFlags.FromHost )]
	public TimeUntil TimeUntilTurnOver { get; private set; }
	
	[Sync( SyncFlags.FromHost )]
	public bool TurnIsChanging { get; private set; }
	
	[Sync( SyncFlags.FromHost )]
	public bool SuddenDeathEnabled { get; private set; }

	[Sync( SyncFlags.FromHost )]
	public bool SuddenDeathConfigEnabled { get; private set; } = true;

	[Sync( SyncFlags.FromHost )]
	public int RoundsUntilSuddenDeath { get; private set; }

	[Sync( SyncFlags.FromHost )]
	public bool SuddenDeathOneHealthActive { get; private set; }

	[Sync( SyncFlags.FromHost )]
	public TimeSince TimeSinceSuddenDeathActivated { get; private set; }

	[Sync( SyncFlags.FromHost )]
	public string MatchSummaryJson { get; private set; } = "";

	[Sync( SyncFlags.FromHost )]
	public TimeUntil TimeUntilLobbyReturn { get; private set; }

	[Sync( SyncFlags.FromHost )]
	public bool IsRematchStarting { get; private set; }

	public override bool InLobby => State == FreeForAllState.Lobby;

	private readonly MatchStatsTracker _matchStats = new();
	private bool _suddenDeathAnnouncementSent;
	private bool _pendingRematch;
	private TimeSince _timeSinceRematchRequested;

	private Queue<Grub> DamageQueue { get; } = new();
	private Queue<Grub> DeathQueue { get; } = new();
	private Grub ActiveDamagedGrub { get; set; }
	private TimeUntil TimeUntilNextDequeue { get; set; }
	
	private int TurnsPlayed { get; set; }
	
	/// <summary>
	/// The amount of time elapsed since we started changing turns.
	/// Used to check for the minimum and maximum turn change wait.
	/// </summary>
	private TimeSince TimeSinceTurnChangeStarted { get; set; }
	
	/// <summary>
	/// The amount of time elapsed since we tried resolving in turn change.
	/// </summary>
	private TimeSince TimeSinceResolveAttempted { get; set; }

	private const float MaximumWorldResolveDuration = 20f;
	private const float GameOverDisplayDuration = 25f;

	protected override void OnModeInit()
	{
		Log.Info( $"{Name} mode initializing." );

		State = FreeForAllState.Lobby;
		ActiveMatchMode = GrubsConfig.SelectedMatchMode;

		GrubsTerrain.Instance?.Init();
	}

	public void SetMatchMode( GrubsConfig.MatchMode mode )
	{
		GrubsConfig.SelectedMatchMode = mode;

		if ( Networking.IsHost && State == FreeForAllState.Lobby )
			ActiveMatchMode = mode;
	}

	public static bool IsAllowedInRopeAndMeleeCrate( Equipment.EquipmentResource resource )
	{
		var name = resource?.Name?.ToLowerInvariant() ?? "";
		return name is
			"ninja rope" or "jetpack" or "parachute" or "girder" or "blowtorch" or "teleporter" or
			"baseball bat" or "brass knuckles" or "dynamite" or "landmine" or
			"shotgun" or "flamethrower" or "gas spray" or "petrol bomb" or "gas grenade";
	}

	public static bool IsAllowedInKnockbackCrate( Equipment.EquipmentResource resource )
	{
		var name = resource?.Name?.ToLowerInvariant() ?? "";
		return name is
			"baseball bat" or "brass knuckles" or "shotgun" or "dynamite" or "landmine" or "bazooka" or "revolver" or
			"ninja rope" or "jetpack" or "parachute" or "girder" or "blowtorch" or "teleporter";
	}

	public static bool IsAllowedInMinefieldWeaponCrate( Equipment.EquipmentResource resource )
	{
		var name = resource?.Name?.ToLowerInvariant() ?? "";
		return name is
			"dynamite" or "landmine" or "cluster grenade" or "banana bomb" or
			"petrol bomb" or "gas grenade" or "bazooka" or "multiple rocket launcher";
	}

	private int GetTurnDurationForCurrentTurn()
	{
		if ( ActiveMatchMode == GrubsConfig.MatchMode.BunkerSiege && TurnsPlayed < Math.Max( 1, Player.AllLiving.Count() ) )
			return Math.Clamp( (int)(GrubsConfig.TurnDuration * 1.5f), 45, 90 );

		return GrubsConfig.TurnDuration;
	}

	protected override void OnModeStarted()
	{
		if ( State is FreeForAllState.Playing )
		{
			Log.Warning( $"Tried to start {Name}, but State is already Playing." );
			return;
		}
		
		Log.Info( $"{Name} mode starting." );
		
		GrubCount = GrubsConfig.GrubCount;
		RoundsUntilSuddenDeath = GrubsConfig.SuddenDeathDelay;
		SuddenDeathConfigEnabled = GrubsConfig.SuddenDeathEnabled;
		SuddenDeathEnabled = false;
		SuddenDeathOneHealthActive = false;
		_suddenDeathAnnouncementSent = false;
		MatchSummaryJson = "";
		IsRematchStarting = false;
		_pendingRematch = false;
		TurnsPlayed = 0;
		ActiveMatchMode = IsSandboxMode ? GrubsConfig.MatchMode.FreeForAll : GrubsConfig.SelectedMatchMode;

		// Finalize the host's add-on session configuration before round start.
		AddonManager.Current?.PrepareForRoundStart();

		_matchStats.Reset( Players );

		// For each player, spawn Grubs and initialize their inventory.
		foreach ( var player in Players )
		{
			InitializePlayer( player );

			if ( !IsSandboxMode && player.IsValid() && !player.IsBot && player.Network.Owner != null )
			{
				using ( Rpc.FilterInclude( player.Network.Owner ) )
				{
					Stats.IncrementGamesPlayed( "ffa" );
				}
			}
		}

		if ( ActiveMatchMode == GrubsConfig.MatchMode.Scavenger )
		{
			SpawnStartingScavengerCrates();
		}

		// Spawn map hazards (previously never invoked in FreeForAll!).
		var hazardCount = ActiveMatchMode == GrubsConfig.MatchMode.Minefield
			? 16
			: GrubsConfig.LandmineSpawnCount;
		SpawnInitialHazards( hazardCount );

		if ( ActiveMatchMode == GrubsConfig.MatchMode.BunkerSiege )
			ChatHelper.Instance?.SendInfoMessage( "Setup round — build your bunker!" );

		RotateActivePlayer();
		_matchStats.BeginTurn( ActivePlayer );
		if ( ActiveMatchMode == GrubsConfig.MatchMode.ArsenalRoulette && ActivePlayer.IsValid() )
			ActivePlayer.Inventory?.RollRouletteLoadoutRpc( ActivePlayer.IsBot );

		if ( WindSystem.Instance.IsValid() && GrubsConfig.WindEnabled )
			WindSystem.Instance.Randomize();

		TimeUntilTurnOver = GetTurnDurationForCurrentTurn();
		State = FreeForAllState.Playing;
	}

	protected override void OnModeUpdate()
	{
		if ( _pendingRematch )
		{
			var terrainReady = !GrubsTerrain.Instance.IsValid() || !GrubsTerrain.Instance.IsInitializing;
			if ( (terrainReady && _timeSinceRematchRequested > 0.25f) || _timeSinceRematchRequested > 10f )
			{
				_pendingRematch = false;
				IsRematchStarting = false;
				MatchSummaryJson = "";

				if ( Player.All.Count() > 1 || Game.IsEditor )
				{
					State = FreeForAllState.Lobby;
					ActiveMatchMode = GrubsConfig.SelectedMatchMode;
					Start();
				}
				else
				{
					State = FreeForAllState.Lobby;
					ActiveMatchMode = GrubsConfig.SelectedMatchMode;
				}
			}
			return;
		}

		if ( State is FreeForAllState.Playing )
		{
			if ( TimeUntilTurnOver && !TurnIsChanging )
			{
				StartTurnChange();
			}

			if ( TurnIsChanging )
			{
				UpdateTurnChange();
			}
		}

		if ( State is FreeForAllState.GameOver )
		{
			if ( TimeUntilLobbyReturn )
			{
				Log.Info( "GameOver state time elapsed. Moving to Lobby state." );
				ReturnToLobby();
			}
		}
	}

	protected override void OnPlayerJoined( Player player )
	{
		Log.Info( $"Adding {player.GameObject.Name} to Free For All game mode." );

		if ( State is not FreeForAllState.Playing )
			return;

		if ( GrubsConfig.SpawnLateJoiners )
		{
			InitializePlayer( player );
		}
		else
		{
			Log.Warning( "Player joined late. What do we do here?" );
		}
	}

	protected override void OnPlayerLeft( Player player )
	{
		if ( player == ActivePlayer )
		{
			Log.Info( "Active player has left, skipping turn!" );
			TimeUntilTurnOver = 0f;
		}

		Log.Info( "Giving all disconnected player's grubs disconnect damage." );
		foreach ( var grub in player.Grubs )
		{
			grub.Health.TakeDamage( GrubsDamageInfo.FromDisconnect() );
		}

		if ( State is not FreeForAllState.Playing && player.IsValid() )
		{
			player.Cleanup();
			player.GameObject.Destroy();
		}
	}

	protected override void OnGrubDamaged( Grub grub )
	{
		if ( !DamageQueue.Contains( grub ) )
			DamageQueue.Enqueue( grub );

		if ( IsGrubActive( grub ) )
			TimeUntilTurnOver = 0;
	}

	protected override void OnGrubDied( Grub grub )
	{
		const float grubDeathTurnRemainder = 3f;

		if ( !grub.IsValid() || !grub.Owner.IsValid() )
		{
			Log.Warning( "Tried to call OnGrubDied but Grub or Grub.Owner was invalid." );
			return;
		}
		
		grub.Owner.OnGrubDied( grub );

		if ( grub.Owner.IsDead )
			_matchStats.RecordPlayerEliminated( grub.Owner );
		
		// If the grub is the active grub, end the turn.
		if ( ActivePlayer.IsValid() && grub == ActivePlayer.ActiveGrub )
		{
			TimeUntilTurnOver = Math.Min( TimeUntilTurnOver, grubDeathTurnRemainder );
		}
		
		// If a grub died while the turn is changing, let's process their death immediately.
		if ( TurnIsChanging )
		{
			Log.Info( $"Grub died while turn is changing: {grub}." );
			DeathQueue.Enqueue( grub );
		}
	}

	protected override void OnEquipmentUsed( Equipment.Equipment eq )
	{
		var activeGrub = (eq.IsValid() && eq.Grub.IsValid()) ? eq.Grub : ActivePlayer?.ActiveGrub;
		var usedOnRope = activeGrub.IsValid() && activeGrub.PlayerController.IsValid() && activeGrub.PlayerController.IsOnRope;
		if ( usedOnRope )
		{
			// Guarantee the full movement grace period so players can swing away and rope-jump to safety after rope-dropping an item.
			TimeUntilTurnOver = GrubsConfig.MovementGracePeriod;
		}
		else
		{
			TimeUntilTurnOver = Math.Min( TimeUntilTurnOver, GrubsConfig.MovementGracePeriod );
		}
	}

	protected override bool IsGameStarted()
	{
		return State is FreeForAllState.Playing;
	}

	public override bool IsPlayerActive( Player player )
	{
		return ActivePlayer == player && !TurnIsChanging;
	}

	public override bool IsGrubActive( Grub grub )
	{
		if ( !ActivePlayer.IsValid() )
			return false;
		return ActivePlayer.ActiveGrub == grub && !TurnIsChanging;
	}

	private void InitializePlayer( Player player )
	{
		const float grubSize = 32f;
		
		if ( !player.IsValid() )
			return;

		player.IsPlaying = true;
		
		var grubMaxHealth = ActiveMatchMode == GrubsConfig.MatchMode.Knockback ? 350f : 0f;
		for ( var i = 0; i < GrubsConfig.GrubCount; i++ )
		{
			var spawnLocation = GrubsTerrain.Instance.FindSpawnLocation( size: grubSize );
			var grub = player.AddGrub( spawnLocation, grubMaxHealth );
			if ( grub.IsValid() )
				_matchStats.RegisterGrub( grub.Id, player );
		}
		
		var inv = player.Components.Get<Inventory>();
		inv.Player = player;
		var infiniteAmmo = IsSandboxMode || GrubsConfig.InfiniteAmmo;
		inv.InitializeWeapons( AddonManager.Current?.SessionConfigJson ?? "", (int)ActiveMatchMode, infiniteAmmo );
			
		PlayerQueue.Add( player );
	}

	private void StartTurnChange()
	{
		Log.Info( $"Starting turn change (finished: {ActivePlayer})." );
		
		if ( ActivePlayer.IsValid() )
			ActivePlayer.OnTurnEnd(ActivePlayer.ActiveGrub);
		TurnsPlayed++;
		TimeSinceTurnChangeStarted = 0;
		_loggedResolveTimeout = false;
		TurnIsChanging = true;
	}

	private bool _loggedResolveTimeout;
	private bool CratesResolved { get; set; } = false;
	private bool CratesSpawnStarted { get; set; } = false;
	
	private bool SuddenDeathEffectStarted { get; set; } = false;
	private bool SuddenDeathEffectEnded { get; set; } = false;

	private void UpdateTurnChange()
	{
		// Wait one second before trying to process the turn change, in case of any race conditions.
		if ( TimeSinceTurnChangeStarted < 1f )
			return;

		var isResolved = Resolution.IsWorldResolved();
		if ( !isResolved && TimeSinceTurnChangeStarted < MaximumWorldResolveDuration )
		{
			if ( !CratesSpawnStarted )
				TimeSinceResolveAttempted = 0f;
			return;
		}

		if ( !isResolved && !_loggedResolveTimeout )
		{
			_loggedResolveTimeout = true;
			var blockers = Scene.GetAllComponents<IResolvable>()
				.Where( r => !Resolution.ForceResolved.Contains( ((Component)r).GameObject.Id ) && !r.Resolved )
				.Select( r => $"{r.GetType().Name}({((Component)r).GameObject.Name})" );
			Log.Warning( $"World resolution timed out after {MaximumWorldResolveDuration}s! Unresolved: {string.Join( ", ", blockers )}" );
		}
		
		// Wait 1s after initial resolving to avoid whiplash.
		if ( !CratesSpawnStarted && TimeSinceResolveAttempted < 1f )
			return;
		
		Log.Trace( $"Damage Queue Count: {DamageQueue.Count}" );

		if ( !TimeUntilNextDequeue )
			return;

		if ( DeathQueue.Count != 0 )
		{
			Log.Trace( $"Let's process the death queue (count: {DeathQueue.Count}" );
			ProcessDeathQueue();
			return;
		}
		
		if ( DamageQueue.Count != 0 )
		{
			Log.Trace( $"Let's process the damage queue: {DamageQueue.Count != 0} || {!TimeUntilNextDequeue}" );
			ProcessDamageQueue();
			return;
		}
		
		Log.Trace( $"No more damage queue. Moving on." );
		
		if ( !CratesSpawnStarted )
			_ = ResolveCrates();

		if ( !CratesResolved )
			return;

		if ( GrubsConfig.SuddenDeathEnabled )
		{
			SuddenDeathEnabled = RoundsUntilSuddenDeath <= 0;

			if ( SuddenDeathEnabled && !_suddenDeathAnnouncementSent )
			{
				_suddenDeathAnnouncementSent = true;
				TimeSinceSuddenDeathActivated = 0f;

				if ( GrubsConfig.SuddenDeathOneHealth )
				{
					SuddenDeathOneHealthActive = true;
					foreach ( var grub in Scene.GetAllComponents<Grub>() )
					{
						if ( grub.IsValid() && grub.Health.IsValid() && !grub.Health.DeathInvoked && grub.Health.CurrentHealth > 1f )
						{
							grub.Health.SetHealthToOneRpc();
						}
					}
					ChatHelper.Instance?.SendInfoMessage( "SUDDEN DEATH! All grubs reduced to 1 HP and the island is sinking!" );
				}
				else
				{
					ChatHelper.Instance?.SendInfoMessage( "SUDDEN DEATH! The island is sinking!" );
				}
			}

			if ( !SuddenDeathEffectStarted && SuddenDeathEnabled )
				_ = HandleSuddenDeath();

			if ( !SuddenDeathEffectEnded && SuddenDeathEnabled )
				return;
		}

		var livingPlayers = Player.AllLiving.ToList();
		
		// If only one player or less is alive, the game is over.
		if ( livingPlayers.Count <= 1 && (!GrubsConfig.KeepGameAlive || Player.All.Sum( p => p.Grubs.Count ) < 1 ) )
		{
			Log.Info( "Match concluded. Moving to GameOver state." );
			EnterGameOver( livingPlayers.FirstOrDefault() );
			return;
		}
		
		TurnIsChanging = false;
		TimeUntilTurnOver = GetTurnDurationForCurrentTurn();

		var playersToRemove = PlayerQueue.Where( player => !player.IsValid() || player.IsDisconnected ).ToList();
		foreach ( var player in playersToRemove )
		{
			PlayerQueue.Remove( player );
		}
		
		RotateActivePlayer();
		
		while ( ActivePlayer.IsValid() && ActivePlayer.IsDead && _rotateCount < Player.All.Count() )
			RotateActivePlayer();

		foreach ( var player in Player.All.ToList() )
		{
			if ( player.IsValid() && player.IsDead && player.IsDisconnected )
			{
				Players.Remove( player );
				player.GameObject.Destroy();
			}
		}

		_matchStats.BeginTurn( ActivePlayer );

		if ( ActiveMatchMode == GrubsConfig.MatchMode.ArsenalRoulette && ActivePlayer.IsValid() )
			ActivePlayer.Inventory?.RollRouletteLoadoutRpc( ActivePlayer.IsBot );
		
		// Send the ActivePlayer's ActiveGrub in case the synced ActiveGrub hasn't been processed yet.
		if ( ActivePlayer.IsValid() )
			ActivePlayer.OnTurnStart( ActivePlayer.ActiveGrub );

		if ( WindSystem.Instance.IsValid() && GrubsConfig.WindEnabled )
			WindSystem.Instance.Randomize();
		_rotateCount = 0;

		CratesSpawnStarted = false;
		CratesResolved = false;
		
		SuddenDeathEffectStarted = false;
		SuddenDeathEffectEnded = false;
	}

	private void SpawnStartingScavengerCrates()
	{
		if ( !GrubsTerrain.Instance.IsValid() || !CrateUtility.Instance.IsValid() )
			return;

		for ( var i = 0; i < 4; i++ )
		{
			var crate = CrateUtility.Instance.SpawnCrate( DropType.Weapon );
			if ( crate.IsValid() )
			{
				crate.WorldPosition = GrubsTerrain.Instance.FindSpawnLocation( inAir: true, maxAngle: 25f );
				crate.Components.Get<Crate>()?.DeployParachute();
			}
		}

		for ( var i = 0; i < 2; i++ )
		{
			var toolCrate = CrateUtility.Instance.SpawnCrate( DropType.Tool );
			if ( toolCrate.IsValid() )
			{
				toolCrate.WorldPosition = GrubsTerrain.Instance.FindSpawnLocation( inAir: true, maxAngle: 25f );
				toolCrate.Components.Get<Crate>()?.DeployParachute();
			}
		}
	}

	private void SpawnInitialHazards( int count )
	{
		if ( count <= 0 || !GrubsTerrain.Instance.IsValid() || !LandmineUtility.Instance.IsValid() )
			return;

		var allGrubs = Scene.GetAllComponents<Grub>().Where( g => g.IsValid() ).ToList();
		var spawnedPositions = new List<Vector3>();

		for ( var i = 0; i < count; i++ )
		{
			var pos = FindHazardSpawnLocation( allGrubs, spawnedPositions );
			if ( !pos.HasValue )
				continue;

			var hazard = LandmineUtility.Instance.Spawn( pos.Value + Vector3.Up * 8f );
			if ( !hazard.IsValid() )
				continue;

			spawnedPositions.Add( pos.Value );

			if ( ActiveMatchMode == GrubsConfig.MatchMode.Minefield )
			{
				var prox = hazard.Components.Get<ProximityExplosive>( FindMode.EverythingInSelfAndChildren );
				if ( prox.IsValid() )
				{
					prox.ArmTime = 1.5f;
					prox.DetonateTime = 0.4f;
				}
			}
		}
	}

	private Vector3? FindHazardSpawnLocation( List<Grub> grubs, List<Vector3> existingHazards )
	{
		const float minGrubDist = 90f;
		const float minHazardDist = 56f;

		for ( var attempt = 0; attempt < 10; attempt++ )
		{
			var candidate = GrubsTerrain.Instance.FindSpawnLocation( inAir: false, size: 22f, maxAngle: 42f );
			if ( candidate == Vector3.Zero )
				continue;

			if ( grubs.Any( g => Vector3.DistanceBetween( g.WorldPosition, candidate ) < minGrubDist ) )
				continue;

			if ( existingHazards.Any( h => Vector3.DistanceBetween( h, candidate ) < minHazardDist ) )
				continue;

			return candidate;
		}

		return null;
	}

	private async Task ResolveCrates()
	{
		CratesSpawnStarted = true;

		try
		{
			if ( ActiveMatchMode == GrubsConfig.MatchMode.Scavenger )
			{
				await RollCrateSpawn( DropType.Weapon, 1f, "A weapon crate has been spawned!", 1f );
				await RollCrateSpawn( DropType.Weapon, 0.65f, "A bonus weapon crate has been spawned!", 1f );
				await RollCrateSpawn( DropType.Tool, 0.45f, "A tool crate has been spawned!", 1f );
				await RollCrateSpawn( DropType.Health, 0.25f, "A health crate has been spawned!", 1f );
			}
			else if ( ActiveMatchMode == GrubsConfig.MatchMode.RopeAndMelee )
			{
				await RollCrateSpawn( DropType.Weapon, 0.55f, "A weapon crate has been spawned!", 1.5f );
				await RollCrateSpawn( DropType.Tool, 0.35f, "A tool crate has been spawned!", 1.5f );
				await RollCrateSpawn( DropType.Health, 0.20f, "A health crate has been spawned!", 1.5f );
			}
			else if ( ActiveMatchMode == GrubsConfig.MatchMode.Minefield )
			{
				await RollCrateSpawn( DropType.Weapon, 0.45f, "An explosive crate has been spawned!", 1.5f );
				await RollCrateSpawn( DropType.Tool, 0.25f, "A tool crate has been spawned!", 1.5f );
				await RollCrateSpawn( DropType.Health, 0.25f, "A health crate has been spawned!", 1.5f );

				// 50% chance to drop a fresh mine or oil barrel every turn!
				if ( Game.Random.Float( 1f ) < 0.50f && LandmineUtility.Instance.IsValid() && GrubsTerrain.Instance.IsValid() )
				{
					var pos = FindHazardSpawnLocation(
						Scene.GetAllComponents<Grub>().Where( g => g.IsValid() ).ToList(),
						new List<Vector3>() );
					if ( pos.HasValue )
					{
						var hazard = LandmineUtility.Instance.Spawn( pos.Value + Vector3.Up * 36f );
						var prox = hazard.IsValid() ? hazard.Components.Get<ProximityExplosive>( FindMode.EverythingInSelfAndChildren ) : null;
						if ( prox.IsValid() )
						{
							prox.ArmTime = 1.5f;
							prox.DetonateTime = 0.4f;
						}
						ChatHelper.Instance?.SendInfoMessage( "A fresh hazard has dropped!" );
					}
				}
			}
			else if ( ActiveMatchMode == GrubsConfig.MatchMode.Knockback )
			{
				await RollCrateSpawn( DropType.Weapon, 0.40f, "A weapon crate has been spawned!", 1.5f );
				await RollCrateSpawn( DropType.Tool, 0.35f, "A tool crate has been spawned!", 1.5f );
			}
			else if ( ActiveMatchMode == GrubsConfig.MatchMode.ArsenalRoulette )
			{
				await RollCrateSpawn( DropType.Health, 0.20f, "A health crate has been spawned!", 1.5f );
			}
			else
			{
				await RollCrateSpawn( DropType.Weapon,
					GetEscalatedCrateChance( GrubsConfig.WeaponCrateChancePerTurn, 0.02f, 0.50f ),
					"A weapon crate has been spawned!" );
				await RollCrateSpawn( DropType.Health,
					GetEscalatedCrateChance( GrubsConfig.HealthCrateChancePerTurn, 0.01f, 0.25f ),
					"A health crate has been spawned!" );
				await RollCrateSpawn( DropType.Tool,
					GetEscalatedCrateChance( GrubsConfig.ToolCrateChancePerTurn, 0.015f, 0.35f ),
					"A tool crate has been spawned!" );
			}
		}
		finally
		{
			CratesResolved = true;
		}
	}

	private float GetEscalatedCrateChance( float baseChance, float perTurnBonus, float maxChance )
	{
		if ( baseChance <= 0f )
			return 0f;

		var scaled = baseChance + Math.Max( 0, TurnsPlayed - 1 ) * perTurnBonus;
		return MathF.Min( scaled, MathF.Max( baseChance, maxChance ) );
	}

	private async Task RollCrateSpawn( DropType dropType, float chance, string message, float crateSpawnDelay = 2.5f )
	{
		if ( Game.Random.Float( 1f ) >= chance )
			return;

		await Task.MainThread();

		if ( !GrubsTerrain.Instance.IsValid() || !CrateUtility.Instance.IsValid() )
			return;

		var spawnPos = GrubsTerrain.Instance.FindSpawnLocation( inAir: true, maxAngle: 25f );
		var crate = CrateUtility.Instance.SpawnCrate( dropType );
		if ( !crate.IsValid() )
			return;

		crate.WorldPosition = spawnPos;
		crate.Components.Get<Crate>()?.DeployParachute();
		
		ChatHelper.Instance?.SendInfoMessage( message );
		
		QueueCameraTarget( crate, crateSpawnDelay );

		await Task.DelaySeconds( crateSpawnDelay );
	}

	private async Task HandleSuddenDeath()
	{
		SuddenDeathEffectStarted = true;
		
		try
		{
			const float suddenDeathDelay = 1f;

			if ( GrubsTerrain.Instance.IsValid() )
				await GrubsTerrain.Instance.LowerTerrain( (float)GrubsConfig.SuddenDeathAggression );
			
			await Task.DelaySeconds( suddenDeathDelay );
		}
		finally
		{
			SuddenDeathEffectEnded = true;
		}
	}

	private void ProcessDeathQueue()
	{
		const float timeBetweenDeaths = 2f;

		if ( !TimeUntilNextDequeue )
			return;
		
		var dyingGrub = DeathQueue.Dequeue();
		if ( !dyingGrub.IsValid() )
		{
			Log.Warning( $"Grub in death queue is invalid, skipping." );
			return;
		}

		ActiveDamagedGrub = dyingGrub;
		
		Log.Info( $"Set ActiveDamagedGrub to {ActiveDamagedGrub} from death queue." );
		
		QueueCameraTarget( ActiveDamagedGrub.GameObject, timeBetweenDeaths );
		TimeUntilNextDequeue = timeBetweenDeaths;
	}

	private void ProcessDamageQueue()
	{
		const float timeBetweenDamagedGrubs = 2f;

		if ( !TimeUntilNextDequeue ) 
			return;
		
		var damagedGrub = DamageQueue.Dequeue();
		if ( !damagedGrub.IsValid() )
		{
			Log.Warning( "Grub in queue is invalid, skipping." );
			return;
		}

		ActiveDamagedGrub = damagedGrub;
		
		Log.Info( $"Set ActiveDamagedGrub to {ActiveDamagedGrub} from damage queue." );
		
		QueueCameraTarget( ActiveDamagedGrub.GameObject, timeBetweenDamagedGrubs );
		TimeUntilNextDequeue = timeBetweenDamagedGrubs;
		ActiveDamagedGrub.Health.ApplyDamage();
	}

	private int _rotateCount;

	private void RotateActivePlayer()
	{
		Log.Info( $"Rotating active player (current: {ActivePlayer}) (count: {_rotateCount})." );
		if ( PlayerQueue.Count == 0 )
		{
			Log.Info( $"Lowering rounds until sudden death to {RoundsUntilSuddenDeath - 1}" );
			RoundsUntilSuddenDeath -= 1;
			
			foreach ( var player in Player.AllLiving )
				PlayerQueue.Add( player );
		}

		if ( PlayerQueue.Count == 0 )
		{
			ActivePlayer = null;
			_rotateCount++;
			return;
		}
		
		var nextPlayer = PlayerQueue.First();
		PlayerQueue.Remove( nextPlayer );
		
		Log.Info( $"New active player: {nextPlayer}." );
		ActivePlayer = nextPlayer;
		ActivePlayer?.RotateActiveGrub();
		
		_rotateCount++;
	}

	protected override void OnRecordGrubDamage( Guid victimPlayerGuid, Guid attackerGrubGuid, float damage )
	{
		if ( State is not FreeForAllState.Playing )
			return;

		_matchStats.RecordDamage( victimPlayerGuid, attackerGrubGuid, damage );
	}

	protected override void OnRecordGrubDeath( Guid victimPlayerGuid, Guid attackerGrubGuid, bool fromKillZone, bool fromDisconnect )
	{
		if ( State is not FreeForAllState.Playing )
			return;

		_matchStats.RecordDeath( victimPlayerGuid, attackerGrubGuid, fromKillZone, fromDisconnect );

		if ( IsSandboxMode || fromDisconnect || attackerGrubGuid == Guid.Empty )
			return;

		var attackerPlayerGuid = _matchStats.ResolvePlayerGuidForGrub( attackerGrubGuid );
		if ( attackerPlayerGuid == Guid.Empty )
			return;

		var attackerPlayer = Player.All.FirstOrDefault( p => p.IsValid() && p.Id == attackerPlayerGuid );
		if ( attackerPlayer.IsValid() && !attackerPlayer.IsBot && attackerPlayer.Network.Owner != null )
		{
			using ( Rpc.FilterInclude( attackerPlayer.Network.Owner ) )
			{
				Stats.IncrementGrubsKilled( victimPlayerGuid );
			}
		}
	}

	protected override void OnRecordCratePickup( Player player )
	{
		if ( State is not FreeForAllState.Playing )
			return;

		_matchStats.RecordCratePickup( player );
	}

	private void EnterGameOver( Player winner )
	{
		if ( ActivePlayer.IsValid() )
			ActivePlayer.OnTurnEnd( ActivePlayer.ActiveGrub );

		var summary = _matchStats.BuildSummary( Name, winner, Player.All, TurnsPlayed, SuddenDeathEnabled );
		MatchSummaryJson = summary.Serialize();

		TurnIsChanging = false;
		ActivePlayer = null;
		DamageQueue.Clear();
		DeathQueue.Clear();
		ActiveDamagedGrub = null;
		CratesSpawnStarted = false;
		CratesResolved = false;
		SuddenDeathEffectStarted = false;
		SuddenDeathEffectEnded = false;

		State = FreeForAllState.GameOver;
		TimeUntilLobbyReturn = GameOverDisplayDuration;

		if ( winner.IsValid() )
		{
			ChatHelper.Instance?.SendInfoMessage( $"{winner.DisplayName} won the match!" );

			var winningGrub = winner.Grubs.FirstOrDefault( g => g.IsValid() && g.Health.IsValid() && g.Health.CurrentHealth > 0f );
			if ( winningGrub.IsValid() )
				QueueCameraTarget( winningGrub.GameObject, GameOverDisplayDuration );

			if ( !IsSandboxMode && !winner.IsBot && winner.Network.Owner != null )
			{
				using ( Rpc.FilterInclude( winner.Network.Owner ) )
				{
					Stats.IncrementGamesWon( "ffa" );
				}
			}
		}
		else
		{
			ChatHelper.Instance?.SendInfoMessage( "The match ended in a draw!" );
		}
	}

	public void ReturnToLobby()
	{
		if ( !Networking.IsHost )
			return;

		_pendingRematch = false;
		IsRematchStarting = false;
		MatchSummaryJson = "";
		ResetGameMode();
		State = FreeForAllState.Lobby;
		ActiveMatchMode = GrubsConfig.SelectedMatchMode;
	}

	public void StartRematch()
	{
		if ( !Networking.IsHost || State is not FreeForAllState.GameOver || _pendingRematch )
			return;

		Log.Info( "Host requested rematch." );
		IsRematchStarting = true;
		_pendingRematch = true;
		_timeSinceRematchRequested = 0f;
		ResetGameMode();
	}

	public void ExitSandbox()
	{
		if ( !Networking.IsHost )
			return;

		ReturnToLobby();
	}

	public void ResetGameMode()
	{
		Log.Info( "Resetting FFA mode to defaults." );

		// Clear mode flags first so cleanup exceptions can never leak sandbox settings into the next match.
		GrubsConfig.InfiniteAmmo = false;
		GrubsConfig.KeepGameAlive = false;
		IsSandboxMode = false;
		
		PlayerQueue.Clear();
		ActivePlayer = null;
		TurnIsChanging = false;
		SuddenDeathEnabled = false;
		SuddenDeathOneHealthActive = false;
		_suddenDeathAnnouncementSent = false;
		
		DamageQueue.Clear();
		DeathQueue.Clear();
		ActiveDamagedGrub = null;

		CratesSpawnStarted = false;
		CratesResolved = false;
		SuddenDeathEffectStarted = false;
		SuddenDeathEffectEnded = false;

		foreach ( var player in Player.All.ToList() )
		{
			if ( player.IsBot && player.WasHumanPlayer )
			{
				GrubsNetworkManager.Instance?.RemoveBot( player );
				continue;
			}
			player.Cleanup();
		}
		
		Scene.Children
			.Where( x => x.Tags.HasAny( "projectile", "cleanup" ) )
			.ToList()
			.ForEach( x =>
			{
				Log.Info( $"Destroying {x}." );
				x.Root.Destroy();
			} );
		
		_rotateCount = 0;
		TurnsPlayed = 0;
		
		GrubsTerrain.Instance?.Init();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	private void QueueCameraTarget( GameObject target, float duration )
	{
		if ( !target.IsValid() )
			return;

		GrubFollowCamera.Local?.QueueTarget( target, duration );
	}

	[ConCmd( "gr_ffa_next_state" )]
	public static void NextStateCmd()
	{
		if ( !Networking.IsHost )
			return;

		if ( Current is not FreeForAll ffa )
			return;

		switch ( ffa.State )
		{
			case FreeForAllState.Lobby:
				ffa.Start();
				break;
			case FreeForAllState.Playing:
				ffa.EnterGameOver( Player.AllLiving.FirstOrDefault() );
				break;
			case FreeForAllState.GameOver:
				ffa.ReturnToLobby();
				break;
		}
		Log.Info( $"Set state to {ffa.State}." );
	}
}

public enum FreeForAllState
{
	Lobby,
	Playing,
	GameOver
}
