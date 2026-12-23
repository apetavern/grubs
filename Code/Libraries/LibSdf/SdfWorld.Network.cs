using System.Collections.Generic;

namespace Sandbox.Sdf;

public partial class SdfWorld<TWorld, TChunk, TResource, TChunkKey, TArray, TSdf> : Component
{
	private Dictionary<Connection, ConnectionState> ConnectionStates { get; } = new();

	private record struct ConnectionState( int clearCount, int modificationCount, TimeSince lastMessage );

	private const float HeartbeatPeriod = 2f;
	private const float MinSendInterval = 0.05f;

	private void PruneDisconnectedConnections()
	{
		if ( ConnectionStates.Count == 0 )
			return;

		List<Connection> toRemove = null;
		foreach ( var conn in ConnectionStates.Keys )
		{
			if ( conn is null || !conn.IsActive )
			{
				toRemove ??= new List<Connection>();
				toRemove.Add( conn );
			}
		}

		if ( toRemove is not null )
		{
			foreach ( var conn in toRemove )
				ConnectionStates.Remove( conn );
		}
	}

	private void SendPendingModifications()
	{
		Dictionary<int, List<Connection>> batches = null;

		foreach ( var conn in Connection.All )
		{
			if ( conn == Connection.Host || !conn.IsActive )
				continue;

			if ( !ConnectionStates.TryGetValue( conn, out var state ) )
				state = new ConnectionState( 0, 0, MinSendInterval );

			if ( state.clearCount != ClearCount )
			{
				state = state with { clearCount = ClearCount, modificationCount = 0 };
				ConnectionStates[conn] = state;
			}
			else if ( state.modificationCount >= ModificationCount )
			{
				if ( state.lastMessage < HeartbeatPeriod )
					continue;
			}
			else if ( state.lastMessage < MinSendInterval )
			{
				continue;
			}

			batches ??= new Dictionary<int, List<Connection>>();
			if ( !batches.TryGetValue( state.modificationCount, out var group ) )
			{
				group = new List<Connection>();
				batches[state.modificationCount] = group;
			}

			group.Add( conn );
		}

		if ( batches is null )
			return;

		foreach ( var (prevModCount, group) in batches )
		{
			var byteStream = ByteStream.Create( 512 );
			var count = Write( ref byteStream, prevModCount );
			var payload = byteStream.ToArray();
			byteStream.Dispose();

			var newModCount = prevModCount + count;
			foreach ( var conn in group )
			{
				ConnectionStates[conn] = new ConnectionState( ClearCount, newModCount, 0f );
			}

			using ( Rpc.FilterInclude( group ) )
			{
				Rpc_SendModifications( payload );
			}
		}
	}

	[Rpc.Broadcast]
	private void Rpc_RequestMissing( int clearCount, int modificationCount )
	{
		var conn = Rpc.Caller;

		if ( !ConnectionStates.TryGetValue( conn, out var state ) )
		{
			Log.Info( $"Can't find connection state for {conn.DisplayName}" );
			return;
		}

		if ( state.clearCount != clearCount || state.modificationCount <= modificationCount )
			return;
		
		ConnectionStates[conn] = new ConnectionState( clearCount, modificationCount, MinSendInterval );
	}

	private TimeSince _notifiedMissingModifications = float.PositiveInfinity;

	[Rpc.Broadcast]
	private void Rpc_SendModifications( byte[] bytes )
	{
		var byteStream = ByteStream.CreateReader( bytes );
		try
		{
			if ( Read( ref byteStream ) )
			{
				_notifiedMissingModifications = float.PositiveInfinity;
				return;
			}
		}
		finally
		{
			byteStream.Dispose();
		}

		if ( _notifiedMissingModifications >= 0.25f )
		{
			_notifiedMissingModifications = 0f;

			using ( Rpc.FilterInclude( Rpc.Caller ) )
			{
				Rpc_RequestMissing( ClearCount, ModificationCount );
			}
		}
	}
}
