using Grubs.Systems.Pawn;
using Grubs.Systems.Pawn.Grubs;

namespace Grubs.Systems.GameMode;

public abstract class BaseGameMode : Component
{
	public static BaseGameMode Current { get; private set; }
	public virtual string Name => "Game Mode";

	public virtual int MaxPlayers => 8;
	
	[Sync( SyncFlags.FromHost )] 
	protected NetList<Player> Players { get; private set; } = new();
	
	[Sync( SyncFlags.FromHost )]
	public int GrubCount { get; set; }
	
	[Sync( SyncFlags.FromHost )]
	public bool IsSandboxMode { get; set; }
	
	public bool GameStarted => IsGameStarted();
	public virtual bool InLobby => !GameStarted;

	protected override void OnStart()
	{
		Current = this;
		
		if ( !Networking.IsHost )
			return;
		
		Init();
	}

	private void Init()
	{
		if ( !Networking.IsHost )
			return;
		
		OnModeInit();
	}
	
	protected virtual void OnModeInit() { }

	public void Start()
	{
		if ( !Networking.IsHost )
			return;
		
		OnModeStarted();
	}
	
	protected virtual void OnModeStarted() { }

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost )
			return;
		
		OnModeUpdate();
	}
	
	protected virtual void OnModeUpdate() { }

	public bool HandlePlayerJoined( Player player )
	{
		if ( !Networking.IsHost )
			return false;

		if ( Players.Count >= MaxPlayers )
		{
			Log.Warning( "Max players exceeded!" );
			return false;
		}

		AssignPlayerColor( player );
		Players.Add( player );
		OnPlayerJoined( player );
		return true;
	}

	public void HandlePlayerLeft( Player player )
	{
		if ( !Networking.IsHost )
			return;
		
		OnPlayerLeft( player );

		if ( !GameStarted )
		{
			Players.Remove( player );
		}
	}

	private void AssignPlayerColor( Player player )
	{
		var takenColors = Players.Where( p => p.IsValid() ).Select( p => p.PlayerColor ).ToHashSet();
		var allColors = Enum.GetValues<PlayerColor>().ToList();

		var selectedColor = allColors.FirstOrDefault( a => !takenColors.Contains( a ) );
		Log.Info( $"Assigning player color {selectedColor.ToString()} to player {player.DisplayName}." );
		player.PlayerColor = selectedColor;
	}

	[Rpc.Host]
	public void CyclePlayerColor( Player targetPlayer )
	{
		if ( !Networking.IsHost || !InLobby || !targetPlayer.IsValid() )
			return;

		if ( !Players.Contains( targetPlayer ) )
			return;

		var caller = Rpc.Caller;
		if ( targetPlayer.IsBot )
		{
			if ( caller != Connection.Host )
				return;
		}
		else if ( caller != targetPlayer.Network.Owner )
		{
			return;
		}

		var takenColors = Players
			.Where( p => p.IsValid() && p != targetPlayer )
			.Select( p => p.PlayerColor )
			.ToHashSet();

		var allColors = Enum.GetValues<PlayerColor>();
		var currentIndex = Array.IndexOf( allColors, targetPlayer.PlayerColor );
		if ( currentIndex < 0 )
			currentIndex = 0;

		for ( var offset = 1; offset <= allColors.Length; offset++ )
		{
			var candidate = allColors[(currentIndex + offset) % allColors.Length];
			if ( !takenColors.Contains( candidate ) )
			{
				targetPlayer.PlayerColor = candidate;
				return;
			}
		}
	}

	[Rpc.Host]
	public void RecordGrubDamageRpc( Guid victimPlayerGuid, Guid attackerGrubGuid, float damage )
	{
		if ( !Networking.IsHost )
			return;

		OnRecordGrubDamage( victimPlayerGuid, attackerGrubGuid, damage );
	}

	[Rpc.Host]
	public void RecordGrubDeathRpc( Guid victimPlayerGuid, Guid attackerGrubGuid, bool fromKillZone, bool fromDisconnect )
	{
		if ( !Networking.IsHost )
			return;

		OnRecordGrubDeath( victimPlayerGuid, attackerGrubGuid, fromKillZone, fromDisconnect );
	}

	[Rpc.Host]
	public void RecordCratePickupRpc( Player player )
	{
		if ( !Networking.IsHost )
			return;

		OnRecordCratePickup( player );
	}

	protected virtual void OnRecordGrubDamage( Guid victimPlayerGuid, Guid attackerGrubGuid, float damage ) { }

	protected virtual void OnRecordGrubDeath( Guid victimPlayerGuid, Guid attackerGrubGuid, bool fromKillZone, bool fromDisconnect ) { }

	protected virtual void OnRecordCratePickup( Player player ) { }
	
	/// <summary>
	/// Called after the player is added to the Players list.
	/// </summary>
	protected virtual void OnPlayerJoined( Player player ) { }
	
	/// <summary>
	/// Called after the player disconnects from the lobby.
	/// </summary>
	protected virtual void OnPlayerLeft( Player player ) { }

	/// <summary>
	/// Call for when a Grub is damaged.
	/// </summary>
	public void GrubDamaged( Grub grub )
	{
		OnGrubDamaged( grub );
	}

	/// <summary>
	/// Call for when a Grub dies.
	/// </summary>
	/// <param name="grub">The dead grub :sob:</param>
	public void GrubDied( Grub grub )
	{
		OnGrubDied( grub );
	}

	/// <summary>
	/// Call when Equipment is used.
	/// </summary>
	public void EquipmentUsed( Equipment.Equipment equipment )
	{
		OnEquipmentUsed( equipment );
	}

	protected virtual void OnGrubDamaged( Grub grub ) { }
	
	protected virtual void OnGrubDied( Grub grub ) { }

	protected virtual void OnEquipmentUsed( Equipment.Equipment equipment ) { }

	protected virtual bool IsGameStarted()
	{
		return false;
	}

	public virtual bool IsPlayerActive( Player player )
	{
		return false;
	}

	public virtual bool IsGrubActive( Grub grub )
	{
		return false;
	}
}
