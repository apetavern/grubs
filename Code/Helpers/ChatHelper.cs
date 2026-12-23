using Grubs.Extensions;
using Grubs.Pawn;
using Grubs.Systems.Pawn;

namespace Grubs.Helpers;

[Title( "Grubs - Chat Helper" ), Category( "Networking" )]
public sealed class ChatHelper : Component
{
	public struct ChatMessage
	{
		public string AuthorName { get; init; }
		public ulong AuthorSteamId { get; init; }
		public string Message { get; init; }
		public string Color { get; init; }
		public TimeSince Lifetime { get; init; }
	}

	private const int MaxMessages = 100;

	public static ChatHelper Instance { get; private set; }

	public List<ChatMessage> Messages { get; } = new List<ChatMessage>();

	public delegate void MessageReceived( ChatMessage message );
	public event MessageReceived OnMessageReceived;

	public ChatHelper()
	{
		Instance = this;
	}

	[Rpc.Broadcast]
	public void SendMessage( string messageText )
	{
		if ( string.IsNullOrEmpty( messageText ) || messageText.Contains( '\n' ) || messageText.Contains( '\r' ) )
			return;

		var player = Scene.GetAllComponents<Player>().FirstOrDefault( x => x.Network.Owner == Rpc.Caller );
		var message = new ChatMessage
		{
			AuthorName = Rpc.Caller?.DisplayName ?? string.Empty,
			AuthorSteamId = Rpc.Caller?.SteamId ?? 0,
			Message = messageText,
			Color = player?.PlayerColor.Color().Hex ?? Color.White.Hex,
			Lifetime = 0f
		};

		AddMessage( message );
	}

	[Rpc.Broadcast]
	public void SendInfoMessage( string messageText )
	{
		if ( string.IsNullOrEmpty( messageText ) || messageText.Contains( '\n' ) || messageText.Contains( '\r' ) )
			return;

		var message = new ChatMessage()
		{
			AuthorName = string.Empty,
			AuthorSteamId = 0,
			Message = messageText,
			Color = Color.White.Hex,
			Lifetime = 0f
		};

		AddMessage( message );
	}

	private void AddMessage( ChatMessage message )
	{
		Messages.Add( message );
		while ( Messages.Count > MaxMessages )
			Messages.RemoveAt( 0 );

		OnMessageReceived?.Invoke( message );
	}
}
