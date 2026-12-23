using Grubs.Addons;
using Grubs.Bots;
using Grubs.Helpers;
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

	private static readonly Dictionary<string, string[]> BotGrubNames = new()
	{
		["Sgt. Squirm"] = ["Squirmy", "Twitch", "Jitterbug", "Wriggler", "Fidget", "Squeak", "Bouncy", "Jolts"],
		["Col. Crawler"] = ["Inchworm", "Scuttler", "Trencher", "Tunnelrat", "Prowler", "Skitter", "Creepy", "Burrower"],
		["Maj. Dirtbag"] = ["Compost", "Mulch", "Dusty", "Grimey", "Loam", "Pebble", "Sod", "Topsoil"],
		["Pvt. Wiggles"] = ["Wiggly", "Jiggles", "Wobbles", "Giggles", "Bumble", "Nugget", "Sprout", "Doodle"],
		["Cpl. Noodle"] = ["Spaghetti", "Macaroni", "Rigatoni", "Ramen", "Linguine", "Penne", "Udon", "Meatball"],
		["Gen. Grub"] = ["Grubbs", "Bunker", "Mortar", "Shrapnel", "Cadet", "Trooper", "Sarge", "Artillery"],
		["Capt. Mud"] = ["Puddle", "Swampy", "Boggy", "Sludge", "Silt", "Muck", "Marsh", "Soggy"],
		["Lt. Slinky"] = ["Springy", "Stretchy", "Boing", "Sneaky", "Zippy", "Coil", "Bungee", "Slither"]
	};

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
			MaxPlayers = 8,
			Privacy = LobbyPrivacy.Public,
		};
		Log.Info( "Creating new Grubs lobby." );
		Networking.CreateLobby( lobbyConfig );
	}

	public void OnActive( Connection connection )
	{
		connection.CanRefreshObjects = true;

		var gameMode = BaseGameMode.Current;
		if ( gameMode.IsValid() && gameMode.GameStarted )
		{
			// 1. Rejoining human: reclaim their exact original squad if a bot is currently holding it!
			var originalSquad = Player.All.FirstOrDefault( p =>
				p.IsValid()
				&& p.IsBot
				&& p.WasHumanPlayer
				&& p.DisconnectedSteamId == connection.SteamId
				&& !p.IsDead );

			if ( originalSquad.IsValid() )
			{
				TakeOverBotPlayer( originalSquad, connection, isRejoin: true );
				return;
			}

			// 2. New mid-game joiner: take over a living bot's team (preferring regular bots over disconnected-human bots).
			var botToReplace = Player.All
				.Where( p => p.IsValid() && p.IsBot && p.IsPlaying && !p.IsDead )
				.OrderBy( p => p.WasHumanPlayer ? 1 : 0 )
				.FirstOrDefault();

			if ( botToReplace.IsValid() )
			{
				TakeOverBotPlayer( botToReplace, connection, isRejoin: false );
				return;
			}
		}
		else if ( gameMode.IsValid() && Player.All.Count() >= gameMode.MaxPlayers )
		{
			// In the lobby and full: automatically remove one bot to make room for the joining human.
			var lobbyBot = Player.All.LastOrDefault( p => p.IsValid() && p.IsBot );
			if ( lobbyBot.IsValid() )
			{
				RemoveBot( lobbyBot );
			}
		}
		
		Log.Info( $"Spawning client prefab for connection {connection.DisplayName} ({connection.Id})." );
		var playerObj = PlayerPrefab.Clone();
		playerObj.Name = $"Client ({connection.DisplayName})";
		playerObj.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
		playerObj.Network.SetOrphanedMode( NetworkOrphaned.Host );
		playerObj.NetworkSpawn( connection );
		
		Log.Info( $"Assigning connection {connection.Id} to Client component." );
		var player = playerObj.GetComponent<Player>();
		
		if ( !BaseGameMode.Current.IsValid() || !BaseGameMode.Current.HandlePlayerJoined( player ) )
		{
			Log.Warning( $"Failed to add player {connection.DisplayName} to game mode, destroying spawned prefab." );
			playerObj.Destroy();
		}
	}

	public void OnDisconnected( Connection connection )
	{
		var player = Player.All.FirstOrDefault( p => p.IsValid() && !p.IsBot && p.Network.Owner == connection );
		if ( !player.IsValid() )
			return;

		var gameMode = BaseGameMode.Current;
		if ( gameMode.IsValid() && gameMode.GameStarted && player.IsPlaying && !player.IsDead )
		{
			// Mid-game disconnect: replace with a bot keeping their name & SteamId so they can rejoin later!
			ConvertPlayerToBot( player, connection );
			return;
		}
		
		Log.Info( $"Handling disconnect for connection {connection.DisplayName}." );
		player.IsDisconnected = true;
		BaseGameMode.Current.HandlePlayerLeft( player );

		if ( !gameMode.IsValid() || !gameMode.GameStarted )
		{
			if ( player.IsValid() )
			{
				player.Cleanup();
				player.GameObject.Destroy();
			}
		}
	}

	private void ConvertPlayerToBot( Player player, Connection departedConnection )
	{
		var originalName = departedConnection?.DisplayName ?? "Player";
		player.IsBot = true;
		player.WasHumanPlayer = true;
		player.DisconnectedSteamId = departedConnection?.SteamId ?? 0;
		player.BotName = $"{originalName} (Bot)";
		player.BotDifficulty = BotDifficulty.Normal;
		player.IsDisconnected = false;
		player.GameObject.Name = $"Bot ({player.BotName})";

		TransferPlayerOwnership( player, Connection.Host );

		player.PlayerInput.ResetBotInputs();

		if ( player.Inventory.IsValid() )
		{
			for ( var i = player.Inventory.Equipment.Count - 1; i >= 0; i-- )
			{
				if ( !player.Inventory.Equipment[i].IsValid() )
					player.Inventory.Equipment.RemoveAt( i );
			}

			if ( player.Inventory.Equipment.Count == 0 && BaseGameMode.Current is FreeForAll ffa )
			{
				var infiniteAmmo = ffa.IsSandboxMode || GrubsConfig.InfiniteAmmo;
				player.Inventory.InitializeWeapons( AddonManager.Current?.SessionConfigJson ?? "", (int)ffa.ActiveMatchMode, infiniteAmmo );
			}
		}

		var brain = player.GameObject.Components.GetOrCreate<BotBrain>();
		brain.BotPlayer = player;
		brain.Enabled = true;

		ChatHelper.Instance?.SendInfoMessage( $"{originalName} left — a bot has taken over their team!" );
		Log.Info( $"Converted disconnected player {originalName} into bot {player.BotName}." );
	}

	private void TakeOverBotPlayer( Player botPlayer, Connection joiningConnection, bool isRejoin )
	{
		var oldBotName = botPlayer.DisplayName;

		var brain = botPlayer.GameObject.Components.Get<BotBrain>();
		if ( brain.IsValid() )
			brain.Destroy();

		botPlayer.PlayerInput.ResetBotInputs();
		botPlayer.IsBot = false;
		botPlayer.WasHumanPlayer = false;
		botPlayer.DisconnectedSteamId = 0;
		botPlayer.BotName = null;
		botPlayer.IsDisconnected = false;
		botPlayer.GameObject.Name = $"Client ({joiningConnection.DisplayName})";

		TransferPlayerOwnership( botPlayer, joiningConnection );
		botPlayer.OnTakenOverByHuman();

		if ( isRejoin )
		{
			ChatHelper.Instance?.SendInfoMessage( $"{joiningConnection.DisplayName} rejoined and took back their team!" );
		}
		else
		{
			ChatHelper.Instance?.SendInfoMessage( $"{joiningConnection.DisplayName} joined and took over for {oldBotName}!" );
		}

		Log.Info( $"Transferred bot player ({oldBotName}) to {joiningConnection.DisplayName} (rejoin={isRejoin})." );
	}

	private static void TransferPlayerOwnership( Player player, Connection newOwner )
	{
		if ( !player.IsValid() || newOwner == null )
			return;

		player.GameObject.Network.AssignOwnership( newOwner );

		foreach ( var grub in player.Grubs )
		{
			if ( grub.IsValid() )
				grub.GameObject.Network.AssignOwnership( newOwner );
		}

		if ( player.Inventory.IsValid() )
		{
			foreach ( var eq in player.Inventory.Equipment )
			{
				if ( eq.IsValid() )
					eq.GameObject.Network.AssignOwnership( newOwner );
			}
		}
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

		var (botAvatar, botSkin) = GrubCustomization.CreateRandomBotLook();
		player.CustomAvatarJson = botAvatar;
		player.CustomSkinColor = botSkin;
		if ( BotGrubNames.TryGetValue( botName, out var themedNames ) )
		{
			player.CustomGrubNamesJson = GrubCustomization.SerializeGrubNames( themedNames );
		}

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
		if ( bot.IsValid() )
		{
			bot.Cleanup();
			bot.GameObject.Destroy();
		}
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
