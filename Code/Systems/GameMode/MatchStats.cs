using System.Text.Json;
using Grubs.Systems.Pawn;

namespace Grubs.Systems.GameMode;

public sealed class MatchSummary
{
	public string MatchModeName { get; set; } = "Free For All";
	public bool IsDraw { get; set; }
	public string WinnerName { get; set; } = "";
	public string WinnerColor { get; set; } = nameof( PlayerColor.Khaki );
	public int TotalTurns { get; set; }
	public int DurationSeconds { get; set; }
	public bool SuddenDeathReached { get; set; }
	public List<PlayerMatchResult> Players { get; set; } = new();
	public List<MatchAward> Awards { get; set; } = new();

	public string Serialize()
	{
		return JsonSerializer.Serialize( this );
	}

	public static MatchSummary TryDeserialize( string json )
	{
		if ( string.IsNullOrWhiteSpace( json ) )
			return null;

		try
		{
			return JsonSerializer.Deserialize<MatchSummary>( json );
		}
		catch
		{
			return null;
		}
	}
}

public sealed class PlayerMatchResult
{
	public string PlayerId { get; set; } = "";
	public string DisplayName { get; set; } = "";
	public string PlayerColor { get; set; } = nameof( Systems.Pawn.PlayerColor.Khaki );
	public bool IsBot { get; set; }
	public int Placement { get; set; }
	public bool Survived { get; set; }
	public int SurvivingGrubs { get; set; }
	public int RemainingHealth { get; set; }
	public int EnemyKills { get; set; }
	public int SelfKills { get; set; }
	public int EnemyDamageDealt { get; set; }
	public int SelfDamageDealt { get; set; }
	public int DamageTaken { get; set; }
	public int BiggestTurnDamage { get; set; }
	public int WaterDeaths { get; set; }
	public int CratesCollected { get; set; }
	public int TurnsTaken { get; set; }
}

public sealed class MatchAward
{
	public string Icon { get; set; } = "emoji_events";
	public string Title { get; set; } = "";
	public string Subtitle { get; set; } = "";
	public string PlayerName { get; set; } = "";
	public string PlayerColor { get; set; } = nameof( Systems.Pawn.PlayerColor.Khaki );
	public string ValueText { get; set; } = "";
}

/// <summary>
/// Host-side match statistics tracker that records per-player combat, crate, and survival metrics
/// and builds the serialized <see cref="MatchSummary"/> with Worms-style post-match awards.
/// </summary>
public sealed class MatchStatsTracker
{
	private sealed class PlayerRecord
	{
		public Guid PlayerId;
		public string DisplayName = "Player";
		public PlayerColor PlayerColor = PlayerColor.Khaki;
		public bool IsBot;
		public int EliminationOrder;
		public float EnemyDamageDealt;
		public float SelfDamageDealt;
		public float DamageTaken;
		public float BiggestTurnDamage;
		public int EnemyKills;
		public int SelfKills;
		public int WaterDeaths;
		public int CratesCollected;
		public int TurnsTaken;
	}

	private readonly Dictionary<Guid, PlayerRecord> _records = new();
	private readonly Dictionary<Guid, Guid> _grubToPlayer = new();
	private readonly Dictionary<Guid, float> _currentTurnEnemyDamage = new();
	private int _eliminationCounter;
	private DateTime _matchStartUtc = DateTime.UtcNow;

	public void Reset( IEnumerable<Player> players )
	{
		_records.Clear();
		_grubToPlayer.Clear();
		_currentTurnEnemyDamage.Clear();
		_eliminationCounter = 0;
		_matchStartUtc = DateTime.UtcNow;

		if ( players == null )
			return;

		foreach ( var player in players )
		{
			RegisterPlayer( player );
		}
	}

	public void RegisterPlayer( Player player )
	{
		if ( !player.IsValid() )
			return;

		if ( !_records.TryGetValue( player.Id, out var rec ) )
		{
			rec = new PlayerRecord { PlayerId = player.Id };
			_records[player.Id] = rec;
		}

		rec.DisplayName = player.DisplayName;
		rec.PlayerColor = player.PlayerColor;
		rec.IsBot = player.IsBot;
	}

	public void RegisterGrub( Guid grubGuid, Player owner )
	{
		if ( grubGuid == Guid.Empty || !owner.IsValid() )
			return;

		RegisterPlayer( owner );
		_grubToPlayer[grubGuid] = owner.Id;
	}

	public Guid ResolvePlayerGuidForGrub( Guid grubGuid )
	{
		if ( grubGuid == Guid.Empty )
			return Guid.Empty;

		if ( _grubToPlayer.TryGetValue( grubGuid, out var playerGuid ) )
			return playerGuid;

		// Fallback if grub was registered late.
		foreach ( var player in Player.All )
		{
			if ( !player.IsValid() )
				continue;

			foreach ( var grub in player.Grubs )
			{
				if ( grub.IsValid() && grub.Id == grubGuid )
				{
					_grubToPlayer[grubGuid] = player.Id;
					return player.Id;
				}
			}
		}

		return Guid.Empty;
	}

	public void BeginTurn( Player activePlayer )
	{
		FlushTurnDamage();

		if ( activePlayer.IsValid() )
		{
			RegisterPlayer( activePlayer );
			if ( _records.TryGetValue( activePlayer.Id, out var rec ) )
				rec.TurnsTaken++;
		}
	}

	public void RecordDamage( Guid victimPlayerGuid, Guid attackerGrubGuid, float damage )
	{
		if ( victimPlayerGuid == Guid.Empty || float.IsNaN( damage ) || float.IsInfinity( damage ) || damage <= 0f )
			return;

		// Guard against runaway/sentinel values.
		damage = MathF.Min( damage, 500f );

		if ( _records.TryGetValue( victimPlayerGuid, out var victimRec ) )
			victimRec.DamageTaken += damage;

		var attackerPlayerGuid = ResolvePlayerGuidForGrub( attackerGrubGuid );
		if ( attackerPlayerGuid == Guid.Empty || !_records.TryGetValue( attackerPlayerGuid, out var attackerRec ) )
			return;

		if ( attackerPlayerGuid == victimPlayerGuid )
		{
			attackerRec.SelfDamageDealt += damage;
		}
		else
		{
			attackerRec.EnemyDamageDealt += damage;
			_currentTurnEnemyDamage.TryGetValue( attackerPlayerGuid, out var turnTotal );
			turnTotal += damage;
			_currentTurnEnemyDamage[attackerPlayerGuid] = turnTotal;
			if ( turnTotal > attackerRec.BiggestTurnDamage )
				attackerRec.BiggestTurnDamage = turnTotal;
		}
	}

	public void RecordDeath( Guid victimPlayerGuid, Guid attackerGrubGuid, bool fromKillZone, bool fromDisconnect )
	{
		if ( victimPlayerGuid != Guid.Empty && _records.TryGetValue( victimPlayerGuid, out var victimRec ) )
		{
			if ( fromKillZone )
				victimRec.WaterDeaths++;
		}

		if ( fromDisconnect || attackerGrubGuid == Guid.Empty )
			return;

		var attackerPlayerGuid = ResolvePlayerGuidForGrub( attackerGrubGuid );
		if ( attackerPlayerGuid == Guid.Empty || !_records.TryGetValue( attackerPlayerGuid, out var attackerRec ) )
			return;

		if ( attackerPlayerGuid == victimPlayerGuid )
			attackerRec.SelfKills++;
		else
			attackerRec.EnemyKills++;
	}

	public void RecordPlayerEliminated( Player player )
	{
		if ( !player.IsValid() )
			return;

		RegisterPlayer( player );
		if ( _records.TryGetValue( player.Id, out var rec ) && rec.EliminationOrder == 0 )
			rec.EliminationOrder = ++_eliminationCounter;
	}

	public void RecordCratePickup( Player player )
	{
		if ( !player.IsValid() )
			return;

		RegisterPlayer( player );
		if ( _records.TryGetValue( player.Id, out var rec ) )
			rec.CratesCollected++;
	}

	public MatchSummary BuildSummary( string matchModeName, Player winner, IEnumerable<Player> currentPlayers, int totalTurns, bool suddenDeathReached )
	{
		FlushTurnDamage();

		var liveById = new Dictionary<Guid, Player>();
		if ( currentPlayers != null )
		{
			foreach ( var p in currentPlayers )
			{
				if ( !p.IsValid() )
					continue;

				liveById[p.Id] = p;
				RegisterPlayer( p );
			}
		}

		var results = new List<PlayerMatchResult>();
		var winnerGuid = winner.IsValid() ? winner.Id : Guid.Empty;

		foreach ( var rec in _records.Values )
		{
			liveById.TryGetValue( rec.PlayerId, out var livePlayer );
			var survivingGrubs = 0;
			var remainingHealth = 0;

			if ( livePlayer.IsValid() && !livePlayer.IsDisconnected )
			{
				foreach ( var g in livePlayer.Grubs )
				{
					if ( g.IsValid() && g.Health.IsValid() && g.Health.CurrentHealth > 0f )
					{
						survivingGrubs++;
						remainingHealth += Math.Max( 1, g.Health.CurrentHealth.CeilToInt() );
					}
				}
			}

			var survived = survivingGrubs > 0 && (!livePlayer.IsValid() || !livePlayer.IsDisconnected);
			if ( livePlayer.IsValid() )
			{
				rec.DisplayName = livePlayer.DisplayName;
				rec.PlayerColor = livePlayer.PlayerColor;
				rec.IsBot = livePlayer.IsBot;
			}

			results.Add( new PlayerMatchResult
			{
				PlayerId = rec.PlayerId.ToString(),
				DisplayName = rec.DisplayName,
				PlayerColor = rec.PlayerColor.ToString(),
				IsBot = rec.IsBot,
				Survived = survived,
				SurvivingGrubs = survivingGrubs,
				RemainingHealth = remainingHealth,
				EnemyKills = rec.EnemyKills,
				SelfKills = rec.SelfKills,
				EnemyDamageDealt = rec.EnemyDamageDealt.CeilToInt(),
				SelfDamageDealt = rec.SelfDamageDealt.CeilToInt(),
				DamageTaken = rec.DamageTaken.CeilToInt(),
				BiggestTurnDamage = rec.BiggestTurnDamage.CeilToInt(),
				WaterDeaths = rec.WaterDeaths,
				CratesCollected = rec.CratesCollected,
				TurnsTaken = rec.TurnsTaken
			} );
		}

		// Rank: winner first, then surviving players, then reverse elimination order, then kills & damage.
		results = results
			.OrderByDescending( r => winnerGuid != Guid.Empty && r.PlayerId == winnerGuid.ToString() )
			.ThenByDescending( r => r.Survived )
			.ThenByDescending( r => r.RemainingHealth )
			.ThenByDescending( r => _records.TryGetValue( Guid.Parse( r.PlayerId ), out var rec ) ? rec.EliminationOrder : 0 )
			.ThenByDescending( r => r.EnemyKills )
			.ThenByDescending( r => r.EnemyDamageDealt )
			.ToList();

		for ( var i = 0; i < results.Count; i++ )
		{
			results[i].Placement = i + 1;
		}

		var durationSeconds = Math.Max( 0, (int)(DateTime.UtcNow - _matchStartUtc).TotalSeconds );

		var summary = new MatchSummary
		{
			MatchModeName = string.IsNullOrWhiteSpace( matchModeName ) ? "Free For All" : matchModeName,
			IsDraw = !winner.IsValid(),
			WinnerName = winner.IsValid() ? winner.DisplayName : "",
			WinnerColor = winner.IsValid() ? winner.PlayerColor.ToString() : nameof( PlayerColor.Khaki ),
			TotalTurns = Math.Max( 1, totalTurns ),
			DurationSeconds = durationSeconds,
			SuddenDeathReached = suddenDeathReached,
			Players = results,
			Awards = BuildAwards( results, winnerGuid )
		};

		return summary;
	}

	private void FlushTurnDamage()
	{
		foreach ( var (playerGuid, turnDmg) in _currentTurnEnemyDamage )
		{
			if ( _records.TryGetValue( playerGuid, out var rec ) && turnDmg > rec.BiggestTurnDamage )
				rec.BiggestTurnDamage = turnDmg;
		}

		_currentTurnEnemyDamage.Clear();
	}

	private static List<MatchAward> BuildAwards( List<PlayerMatchResult> results, Guid winnerGuid )
	{
		var candidates = new List<(int Priority, PlayerMatchResult Player, MatchAward Award)>();
		if ( results.Count == 0 )
			return new List<MatchAward>();

		void AddTopCandidates<TKey>(
			int priority,
			Func<PlayerMatchResult, bool> predicate,
			Func<PlayerMatchResult, TKey> metricSelector,
			Func<PlayerMatchResult, MatchAward> awardFactory ) where TKey : IComparable<TKey>
		{
			var matching = results.Where( predicate ).ToList();
			if ( matching.Count == 0 )
				return;

			var maxMetric = matching.Select( metricSelector ).Max();
			foreach ( var p in matching.Where( r => metricSelector( r ).CompareTo( maxMetric ) == 0 ) )
			{
				candidates.Add( (priority, p, awardFactory( p )) );
			}
		}

		// 1. Heavy Hitter — Most enemy damage dealt
		AddTopCandidates( 100, r => r.EnemyDamageDealt >= 20, r => r.EnemyDamageDealt, p => new MatchAward
		{
			Icon = "local_fire_department",
			Title = "Heavy Hitter",
			Subtitle = "Most enemy damage",
			PlayerName = p.DisplayName,
			PlayerColor = p.PlayerColor,
			ValueText = $"{p.EnemyDamageDealt} DMG"
		} );

		// 2. Grim Reaper — Most enemy grub kills
		AddTopCandidates( 95, r => r.EnemyKills >= 1, r => r.EnemyKills, p => new MatchAward
		{
			Icon = "military_tech",
			Title = "Grim Reaper",
			Subtitle = "Most grubs eliminated",
			PlayerName = p.DisplayName,
			PlayerColor = p.PlayerColor,
			ValueText = p.EnemyKills == 1 ? "1 KILL" : $"{p.EnemyKills} KILLS"
		} );

		// 3. Untouchable — Won without taking a scratch
		var untouchable = winnerGuid != Guid.Empty
			? results.FirstOrDefault( r => r.PlayerId == winnerGuid.ToString() && r.DamageTaken == 0 )
			: null;
		if ( untouchable != null )
		{
			candidates.Add( (90, untouchable, new MatchAward
			{
				Icon = "verified",
				Title = "Untouchable",
				Subtitle = "Flawless victory",
				PlayerName = untouchable.DisplayName,
				PlayerColor = untouchable.PlayerColor,
				ValueText = "0 DMG TAKEN"
			}) );
		}

		// 4. Big Boom — Biggest single-turn damage burst
		AddTopCandidates( 85, r => r.BiggestTurnDamage >= 45, r => r.BiggestTurnDamage, p => new MatchAward
		{
			Icon = "bolt",
			Title = "Big Boom",
			Subtitle = "Biggest single turn",
			PlayerName = p.DisplayName,
			PlayerColor = p.PlayerColor,
			ValueText = $"{p.BiggestTurnDamage} DMG"
		} );

		// 5. Self-Saboteur — Classic Worms self-damage comedy award
		AddTopCandidates( 80, r => r.SelfDamageDealt >= 15 || r.SelfKills >= 1, r => r.SelfDamageDealt + r.SelfKills * 40, p => new MatchAward
		{
			Icon = "mood_bad",
			Title = "Self-Saboteur",
			Subtitle = "Their own worst enemy",
			PlayerName = p.DisplayName,
			PlayerColor = p.PlayerColor,
			ValueText = p.SelfKills > 0 && p.SelfDamageDealt < 15
				? (p.SelfKills == 1 ? "1 SELF-KILL" : $"{p.SelfKills} SELF-KILLS")
				: $"{p.SelfDamageDealt} SELF DMG"
		} );

		// 6. Crate Goblin — Most crates collected
		AddTopCandidates( 75, r => r.CratesCollected >= 2, r => r.CratesCollected, p => new MatchAward
		{
			Icon = "inventory_2",
			Title = "Crate Goblin",
			Subtitle = "Hoarded the drops",
			PlayerName = p.DisplayName,
			PlayerColor = p.PlayerColor,
			ValueText = $"{p.CratesCollected} CRATES"
		} );

		// 7. Deep Sea Diver — Most water deaths
		AddTopCandidates( 70, r => r.WaterDeaths >= 1, r => r.WaterDeaths, p => new MatchAward
		{
			Icon = "waves",
			Title = "Deep Sea Diver",
			Subtitle = "Sleeps with the fishes",
			PlayerName = p.DisplayName,
			PlayerColor = p.PlayerColor,
			ValueText = p.WaterDeaths == 1 ? "1 DROWNED" : $"{p.WaterDeaths} DROWNED"
		} );

		// 8. Punching Bag — Most damage endured
		AddTopCandidates( 65, r => r.DamageTaken >= 50, r => r.DamageTaken, p => new MatchAward
		{
			Icon = "shield",
			Title = "Punching Bag",
			Subtitle = "Took a beating",
			PlayerName = p.DisplayName,
			PlayerColor = p.PlayerColor,
			ValueText = $"{p.DamageTaken} TAKEN"
		} );

		// Pick up to 4 awards, spreading across distinct players first (including breaking ties for un-awarded players!).
		const int maxAwards = 4;
		var chosen = new List<MatchAward>();
		var chosenPlayers = new HashSet<string>();
		var usedTitles = new HashSet<string>();

		// Pass 1: prioritize unique players so more squads get a shoutout.
		foreach ( var item in candidates.OrderByDescending( c => c.Priority ) )
		{
			if ( chosen.Count >= maxAwards )
				break;

			if ( usedTitles.Contains( item.Award.Title ) || chosenPlayers.Contains( item.Player.PlayerId ) )
				continue;

			chosen.Add( item.Award );
			chosenPlayers.Add( item.Player.PlayerId );
			usedTitles.Add( item.Award.Title );
		}

		// Pass 2: fill remaining slots with highest-priority remaining award titles.
		foreach ( var item in candidates.OrderByDescending( c => c.Priority ) )
		{
			if ( chosen.Count >= maxAwards )
				break;

			if ( usedTitles.Contains( item.Award.Title ) )
				continue;

			chosen.Add( item.Award );
			usedTitles.Add( item.Award.Title );
		}

		return chosen;
	}
}
