using Grubs.Addons;
using Grubs.Equipment;

namespace Grubs.Drops;

public sealed class DropTableEntry
{
	public EquipmentResource Resource { get; init; }
	public AddonView Addon { get; init; }
	public string SourceName => Addon is null ? "Built-in" : (string.IsNullOrWhiteSpace( Addon.Title ) ? Addon.Key : Addon.Title);
	public float AuthorWeight { get; init; }
	public float Multiplier { get; init; }
	public float EffectiveWeight { get; init; }
	public float Share { get; init; }
	public float Cumulative { get; init; }
}

public sealed class DropTable
{
	public EquipmentType Type { get; init; }
	public List<DropTableEntry> Entries { get; } = new();
	public float TotalWeight { get; set; }

	public bool IsEmpty => Entries.Count == 0;

	public EquipmentResource Roll()
	{
		if ( Entries.Count == 0 )
			return null;

		var roll = Game.Random.Float( 0f, 1f );

		foreach ( var entry in Entries )
		{
			if ( roll <= entry.Cumulative )
				return entry.Resource;
		}

		// Guard against floating point overshoot at the very top of the range.
		return Entries[^1].Resource;
	}
}

public static class CrateDrops
{
	private static readonly Logger Log = new( "CrateDrops" );

	private static DropTable _weapons;
	private static DropTable _tools;
	private static int _cacheRevision = -1;
	private static string _cacheConfigJson = "";

	/// <summary>
	/// Invalidates cached drop tables. The next roll or query rebuilds from the current catalog and session config.
	/// </summary>
	public static void Rebuild()
	{
		_cacheRevision = -1;
		_cacheConfigJson = "";
	}

	private static void EnsureTables()
	{
		var config = AddonManager.GetEffectiveConfig();
		var json = config.ToJson();
		var revision = EquipmentCatalog.Revision;

		if ( _weapons is not null && _tools is not null && _cacheRevision == revision && string.Equals( _cacheConfigJson, json, StringComparison.Ordinal ) )
			return;

		_cacheRevision = revision;
		_cacheConfigJson = json;

		var entries = EquipmentCatalog.GetEnabledEntries( config );
		_weapons = BuildTable( EquipmentType.Weapon, entries, config );
		_tools = BuildTable( EquipmentType.Tool, entries, config );
	}

	private static DropTable BuildTable( EquipmentType type, List<EquipmentCatalogEntry> entries, AddonSessionConfig config )
	{
		var table = new DropTable { Type = type };
		var working = new List<(EquipmentResource Resource, AddonView Addon, float AuthorWeight, float Multiplier, float EffectiveWeight)>();
		var totalWeight = 0f;

		foreach ( var entry in entries )
		{
			var resource = entry?.Resource;

			if ( resource is null || resource.Type != type )
				continue;

			var authorWeight = EquipmentCatalog.GetEffectiveAuthorWeight( resource );

			if ( authorWeight <= 0f )
				continue;

			var multiplier = entry.IsBuiltin ? 1f : config.GetMultiplier( entry.AddonView?.Key );

			if ( float.IsNaN( multiplier ) || float.IsInfinity( multiplier ) )
				continue;

			var effectiveWeight = authorWeight * multiplier;

			if ( float.IsNaN( effectiveWeight ) || float.IsInfinity( effectiveWeight ) || effectiveWeight <= 0f )
				continue;

			working.Add( (resource, entry.AddonView, authorWeight, multiplier, effectiveWeight) );
			totalWeight += effectiveWeight;
		}

		if ( totalWeight <= 0f || float.IsNaN( totalWeight ) || float.IsInfinity( totalWeight ) )
			return table;

		table.TotalWeight = totalWeight;
		var cumulative = 0f;

		foreach ( var item in working )
		{
			var share = item.EffectiveWeight / totalWeight;
			cumulative += share;

			table.Entries.Add( new DropTableEntry
			{
				Resource = item.Resource,
				Addon = item.Addon,
				AuthorWeight = item.AuthorWeight,
				Multiplier = item.Multiplier,
				EffectiveWeight = item.EffectiveWeight,
				Share = share,
				Cumulative = MathF.Min( cumulative, 1f )
			} );
		}

		return table;
	}

	public static DropTable GetWeaponTable()
	{
		EnsureTables();
		return _weapons;
	}

	public static DropTable GetToolTable()
	{
		EnsureTables();
		return _tools;
	}

	public static EquipmentResource RollWeapon()
	{
		return GetWeaponTable().Roll();
	}

	public static EquipmentResource RollTool()
	{
		return GetToolTable().Roll();
	}

	public static EquipmentResource RollFiltered( EquipmentType type, Func<EquipmentResource, bool> predicate )
	{
		var table = type == EquipmentType.Tool ? GetToolTable() : GetWeaponTable();
		if ( table.IsEmpty || predicate is null )
			return table.Roll();

		var filtered = table.Entries.Where( e => e.Resource is not null && predicate( e.Resource ) ).ToList();
		if ( filtered.Count == 0 )
			return null;

		var totalWeight = filtered.Sum( e => e.EffectiveWeight );
		if ( totalWeight <= 0f || float.IsNaN( totalWeight ) || float.IsInfinity( totalWeight ) )
			return filtered[^1].Resource;

		var roll = Game.Random.Float( 0f, totalWeight );
		var accum = 0f;
		foreach ( var entry in filtered )
		{
			accum += entry.EffectiveWeight;
			if ( roll <= accum )
				return entry.Resource;
		}

		return filtered[^1].Resource;
	}

	[ConCmd( "gr_show_droprates" )]
	public static void ShowDropRates()
	{
		Rebuild();

		var weapons = GetWeaponTable();
		var tools = GetToolTable();

		Log.Info( "Weapons Available: " + weapons.Entries.Count );
		Log.Info( "Tools Available: " + tools.Entries.Count );

		LogDropTable( "WEAPONS DROP TABLE", weapons );
		LogDropTable( "TOOLS DROP TABLE", tools );
	}

	private static void LogDropTable( string title, DropTable table )
	{
		Log.Info( $"=== {title} ===" );

		if ( table.IsEmpty )
		{
			Log.Info( "  (empty pool)" );
			return;
		}

		var totalShare = 0f;

		foreach ( var entry in table.Entries )
		{
			totalShare += entry.Share;
			Log.Info( $"{entry.Resource.ResourcePath} [{entry.SourceName}] weight={entry.AuthorWeight:0.###} x{entry.Multiplier:0.##} effective={entry.EffectiveWeight:0.###} share={entry.Share * 100f:0.##}%" );
		}

		Log.Info( $"Total share: {totalShare * 100f:0.##}%" );
	}
}
