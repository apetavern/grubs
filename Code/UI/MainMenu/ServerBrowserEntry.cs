using Sandbox.Network;
using Sandbox.Services;

namespace Grubs.UI.MainMenu;

public enum ServerBrowserSort
{
	Name,
	Map,
	Players,
	Ping
}

public readonly record struct ServerBrowserEntry(
	string Id,
	string Name,
	string Map,
	int Players,
	int MaxPlayers,
	int Ping,
	bool HasPassword,
	bool IsLobby,
	ulong LobbyId,
	string ConnectTarget )
{
	public bool IsEmpty => Players <= 0;
	public bool IsFull => MaxPlayers > 0 && Players >= MaxPlayers;

	public static ServerBrowserEntry FromLobby( in LobbyInformation lobby )
	{
		var name = string.IsNullOrWhiteSpace( lobby.Name ) ? "Grubs Lobby" : lobby.Name;
		var map = string.IsNullOrWhiteSpace( lobby.Map ) ? "gr_beach" : lobby.Map;

		return new ServerBrowserEntry(
			Id: $"lobby:{lobby.LobbyId}",
			Name: name,
			Map: map,
			Players: lobby.Members,
			MaxPlayers: lobby.MaxMembers,
			Ping: -1,
			HasPassword: false,
			IsLobby: true,
			LobbyId: lobby.LobbyId,
			ConnectTarget: lobby.LobbyId.ToString() );
	}

	public static ServerBrowserEntry FromServer( in ServerList.Entry entry )
	{
		var address = entry.IPAddressAndPort ?? "";
		var name = string.IsNullOrWhiteSpace( entry.Name ) ? address : entry.Name;
		var map = string.IsNullOrWhiteSpace( entry.Map ) ? "gr_beach" : entry.Map;
		var target = entry.SteamId != 0 ? entry.SteamId.ToString() : address;

		return new ServerBrowserEntry(
			Id: $"server:{target}",
			Name: name,
			Map: map,
			Players: entry.Players,
			MaxPlayers: entry.MaxPlayers,
			Ping: entry.Ping,
			HasPassword: entry.HasPassword,
			IsLobby: false,
			LobbyId: 0,
			ConnectTarget: target );
	}
}
