using Grubs.Bots;
using Grubs.Systems.GameMode;
using Grubs.Systems.Pawn;

namespace Grubs.Systems.Network;

[Title( "Grubs - Network Manager" ), Category("Grubs/Network")]
public sealed class GrubsNetworkManager : Component, Component.INetworkListener
{
	private static readonly string[] BotNames =
	[
		"Sgt. Squirm",
		"Col. Crawler",
		"Maj. Dirtbag",
		"Pvt. Wiggles",
		"Cpl. Noodle",
		"Gen. Grub",
		"Capt. Mud",
		"Lt. Slinky"
	];

	public static GrubsNetworkManager Instance { get; private set; }

	[Property] public required GameObject PlayerPrefab { get; set; }
	
	protected override void OnAwake()
	{
		Instance = this;
	}

	protected override void OnStart()
	{
		if ( Networking.IsActive ) 
			return;
		
		var lobbyConfig = new LobbyConfig
		{
			DestroyWhenHostLeaves = false,
			AutoSwitchToBestHost = false,
			MaxPlayers = 4,
			Privacy = LobbyPrivacy.Public,
		};
		Log.Info( "Creating new Grubs lobby." );
		Networking.CreateLobby( lobbyConfig );
	}

	public void OnActive( Connection connection )
	{
		connection.CanRefreshObjects = true;
		
		Log.Info( $"Spawning client prefab for connection {connection.DisplayName} ({connection.Id})." );
		var playerObj = PlayerPrefab.Clone();
		playerObj.Name = $"Client ({connection.DisplayName})";
		playerObj.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
		playerObj.Network.SetOrphanedMode( NetworkOrphaned.Host );
		playerObj.NetworkSpawn( connection );
		
		Log.Info( $"Assigning connection {connection.Id} to Client component." );
		var player = playerObj.GetComponent<Player>();
		
		BaseGameMode.Current.HandlePlayerJoined( player );
	}

	public void OnDisconnected( Connection connection )
	{
		var player = Player.All.FirstOrDefault( player => !player.IsBot && player.Network.Owner == connection );
		Log.Info( $"Found player: {player}." );
		if ( !player.IsValid() )
			return;
		
		Log.Info( $"Handling disconnect for connection {connection.DisplayName}." );
		player.IsDisconnected = true;
		BaseGameMode.Current.HandlePlayerLeft( player );
	}

	public Player AddBot( BotDifficulty difficulty = BotDifficulty.Normal )
	{
		if ( !Networking.IsHost || !BaseGameMode.Current.IsValid() )
			return null;

		if ( Player.All.Count() >= BaseGameMode.Current.MaxPlayers )
			return null;

		var usedNames = Player.All.Where( p => p.IsBot ).Select( p => p.BotName ).ToHashSet();
		var botName = BotNames.FirstOrDefault( n => !usedNames.Contains( n ) ) ?? $"Grub Bot {Player.All.Count( p => p.IsBot ) + 1}";

		var playerObj = PlayerPrefab.Clone();
		playerObj.Name = $"Bot ({botName})";
		playerObj.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
		playerObj.Network.SetOrphanedMode( NetworkOrphaned.Host );
		playerObj.NetworkSpawn( Connection.Host );

		var player = playerObj.GetComponent<Player>();
		player.IsBot = true;
		player.BotDifficulty = difficulty;
		player.BotName = botName;

		var brain = playerObj.Components.Create<BotBrain>();
		brain.BotPlayer = player;

		BaseGameMode.Current.HandlePlayerJoined( player );
		Log.Info( $"Added bot {botName} ({difficulty})." );
		return player;
	}

	public void RemoveBot( Player bot )
	{
		if ( !Networking.IsHost || !bot.IsValid() || !bot.IsBot )
			return;

		BaseGameMode.Current.HandlePlayerLeft( bot );
		bot.Cleanup();
		bot.GameObject.Destroy();
		Log.Info( $"Removed bot {bot.DisplayName}." );
	}

	public void CycleBotDifficulty( Player bot )
	{
		if ( !Networking.IsHost || !bot.IsValid() || !bot.IsBot )
			return;

		bot.BotDifficulty = bot.BotDifficulty switch
		{
			BotDifficulty.Easy => BotDifficulty.Normal,
			BotDifficulty.Normal => BotDifficulty.Hard,
			_ => BotDifficulty.Easy
		};
	}
}
