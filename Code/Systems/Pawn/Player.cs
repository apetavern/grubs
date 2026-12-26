using Grubs.Bots;
using Grubs.Common;
using Grubs.Equipment.Weapons;
using Grubs.Systems.GameMode;
using Grubs.Systems.Pawn.Grubs;

namespace Grubs.Systems.Pawn;

[Title( "Player" ), Category( "Grubs/Pawn" )]
public sealed class Player : LocalComponent<Player>
{
	private static readonly Logger Log = new( "Player" );
	
	public static IEnumerable<Player> All => Game.ActiveScene.GetAllComponents<Player>();
	public static IEnumerable<Player> AllLiving => All.Where( p => p.IsPlaying && !p.IsDisconnected && !p.IsDead );

	[Sync( SyncFlags.FromHost )] 
	public NetList<Grub> Grubs { get; } = new();
	
	[Sync( SyncFlags.FromHost )]
	public Grub ActiveGrub { get; private set; }
	
	[Property]
	public GameObject GrubPrefab { get; private set; }
	
	[Property]
	public Inventory Inventory { get; private set; }

	[Sync( SyncFlags.FromHost )]
	public PlayerColor PlayerColor { get; set; } = PlayerColor.Khaki;
	
	[Sync( SyncFlags.FromHost )]
	public bool IsPlaying { get; set; }
	
	[Sync( SyncFlags.FromHost )]
	public bool IsDisconnected { get; set; }

	[Sync( SyncFlags.FromHost )]
	public bool IsBot { get; set; }

	[Sync( SyncFlags.FromHost )]
	public BotDifficulty BotDifficulty { get; set; } = BotDifficulty.Normal;

	[Sync( SyncFlags.FromHost )]
	public string BotName { get; set; }

	[Sync( SyncFlags.FromHost )]
	public ulong DisconnectedSteamId { get; set; }

	[Sync( SyncFlags.FromHost )]
	public bool WasHumanPlayer { get; set; }

	public string DisplayName => IsBot
		? (string.IsNullOrWhiteSpace( BotName ) ? "Bot" : BotName)
		: (Network.Owner?.DisplayName ?? "Player");

	private PlayerInput _input;
	public PlayerInput PlayerInput => _input ??= new PlayerInput( this );
	
	[Sync]
	public bool HasFiredThisTurn { get; private set; }

	[Sync]
	public string CustomAvatarJson { get; set; }

	[Sync]
	public Color CustomSkinColor { get; set; } = Color.White;

	[Sync]
	public string CustomGrubNamesJson { get; set; } = "";

	private List<string> _remainingCustomNames;
	private readonly HashSet<string> _assignedGrubNames = new( StringComparer.OrdinalIgnoreCase );

	public bool IsActive => BaseGameMode.Current.IsPlayerActive( this );
	public bool IsDead => Grubs.Count == 0;
	
	private int GetTotalGrubHealth => (int)Grubs.Sum( g =>
	{
		if ( g?.Health?.CurrentHealth != null ) 
			return g.Health.CurrentHealth.Clamp( 1, float.MaxValue );
		return 0;
	} ).Clamp( 0, float.MaxValue );
	protected override bool CanBeLocal => !IsBot;

	public int GetHealthPercentage
	{
		get
		{
			if ( !BaseGameMode.Current.IsValid() || BaseGameMode.Current.GrubCount <= 0 )
				return 0;

			var perGrubMax = Grubs.FirstOrDefault( g => g.IsValid() && g.Health.IsValid() && g.Health.MaxHealth > 0f )?.Health.MaxHealth ?? 150f;
			var totalMaxHealth = perGrubMax * BaseGameMode.Current.GrubCount;
			if ( totalMaxHealth <= 0f )
				return 0;

			return ((GetTotalGrubHealth / totalMaxHealth) * 100f).CeilToInt();
		}
	}

	public Vector3 MousePosition { get; private set; }
	private static readonly Plane Plane = 
		new( new Vector3( 0f, 512f, 0f ), Vector3.Left );


	protected override void OnStart()
	{
		if ( IsProxy || IsBot )
			return;

		Local = this;
		ApplyLocalCustomization( GrubCustomization.Load() );
	}

	public void ApplyLocalCustomization( GrubCustomizationData data )
	{
		if ( IsProxy || IsBot || data == null )
			return;

		CustomAvatarJson = data.AvatarJson ?? "";
		CustomSkinColor = GrubCustomization.ParseSkinColor( data.SkinColorHex );
		CustomGrubNamesJson = GrubCustomization.SerializeGrubNames( data.GrubNames );
	}

	[Rpc.Owner( NetFlags.HostOnly )]
	public void OnTakenOverByHuman()
	{
		if ( IsProxy || IsBot )
			return;

		Local = this;
		if ( Inventory.IsValid() )
			Inventory.Local = Inventory;

		ApplyLocalCustomization( GrubCustomization.Load() );
	}

	protected override void OnUpdate()
	{
		if ( IsBot )
			return;

		if ( !Scene.Camera.IsValid() )
			return;

		var cursorRay = Scene.Camera.ScreenPixelToRay( Input.UsingController
			? new Vector2( Screen.Width / 2, Screen.Height / 2 )
			: Mouse.Position );
		var endPos = Plane.Trace( cursorRay, twosided: true );
		MousePosition = endPos ?? new Vector3( 0f, 512f, 0f );
	}

	public void SetBotMousePosition( Vector3 worldPos )
	{
		MousePosition = worldPos.WithY( 512f );
	}

	public Grub AddGrub( Vector3 spawnPosition, float maxHealth = 0f )
	{
		Log.Info( $"Adding new grub for player {DisplayName} at {spawnPosition}." );
		
		var grubObj = GrubPrefab.Clone();
		grubObj.WorldPosition = spawnPosition;
		grubObj.Network.SetOrphanedMode( NetworkOrphaned.Host );
		grubObj.NetworkSpawn( Network.Owner );
		
		var grubName = PickNextGrubName();
		var grub = grubObj.GetComponent<Grub>();
		grub.SetOwner( this, grubName );

		if ( maxHealth > 0f && grub.Health.IsValid() )
			grub.Health.SetMaxHealthRpc( maxHealth );
		
		Grubs.Insert( 0, grub );

		if ( ActiveGrub is null )
		{
			RotateActiveGrub();
		}
		
		Log.Info( $"Created {grub}." );
		return grub;
	}

	public void OnGrubDied( Grub grub )
	{
		if ( Grubs.Remove( grub ) )
		{
			Log.Info( $"Removed {grub} from {this}." );
		}
	}

	public void RotateActiveGrub()
	{
		if ( Grubs.Count == 0 )
		{
			Log.Warning( "Trying to rotate grubs on a player with no grubs!" );
			return;
		}
		
		var nextGrub = Grubs.First();
		Grubs.Remove( nextGrub );
		Grubs.Add( nextGrub );

		ActiveGrub = nextGrub;
	}

	public void OnFired()
	{
		HasFiredThisTurn = true;
	}

	private string PickNextGrubName()
	{
		if ( _remainingCustomNames == null )
		{
			var ownerSteamId = !IsBot ? Network.Owner?.SteamId : null;
			_remainingCustomNames = GrubCustomization.ParseGrubNames( CustomGrubNamesJson, ownerSteamId );
			for ( var i = _remainingCustomNames.Count - 1; i > 0; i-- )
			{
				var j = Game.Random.Int( 0, i );
				(_remainingCustomNames[i], _remainingCustomNames[j]) = (_remainingCustomNames[j], _remainingCustomNames[i]);
			}
		}

		if ( _remainingCustomNames.Count > 0 )
		{
			var last = _remainingCustomNames.Count - 1;
			var picked = _remainingCustomNames[last];
			_remainingCustomNames.RemoveAt( last );
			_assignedGrubNames.Add( picked );
			return picked;
		}

		var unusedPresets = GrubsConfig.PresetGrubNames
			.Where( n => !_assignedGrubNames.Contains( n ) )
			.ToList();
		var fallback = unusedPresets.Count > 0
			? Game.Random.FromList( unusedPresets )
			: Game.Random.FromList( GrubsConfig.PresetGrubNames );
		_assignedGrubNames.Add( fallback );
		return fallback;
	}

	public void Cleanup()
	{
		Grubs.Clear();
		ActiveGrub = null;
		IsPlaying = false;
		_remainingCustomNames = null;
		_assignedGrubNames.Clear();
		
		CleanupRpc();
	}

	[Rpc.Owner( NetFlags.HostOnly )]
	private void CleanupRpc()
	{
		HasFiredThisTurn = false;
		Inventory.Cleanup();
	}

	[Rpc.Owner( NetFlags.HostOnly )]
	public void OnTurnStart( Grub grub )
	{
		if ( !IsBot )
			Sound.Play( "ui_turn_indicator" );
		
		if ( grub.IsValid() )
			grub.OnTurnStart();
	}

	[Rpc.Owner( NetFlags.HostOnly )]
	public void OnTurnEnd( Grub grub )
	{
		HasFiredThisTurn = false;
		if ( IsBot )
			PlayerInput.ResetBotInputs();
		Inventory?.ForceDetachActiveRope();
		Inventory?.HolsterActive();

		if ( grub.IsValid() )
			grub.OnGrubTurnEnd();

		foreach ( var singleGrub in Grubs )
		{
			singleGrub?.OnOwnerTurnEnd();
		}	
	}
}
