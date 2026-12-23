using System.Text.Json;

namespace Grubs.Addons;

/// <summary>
/// Persisted per-add-on preference stored in <see cref="Game.Cookies"/>.
/// </summary>
public sealed class AddonPreference
{
	public bool Excluded { get; set; }
	public float DropMultiplier { get; set; } = 1f;
}

/// <summary>
/// User-persisted add-on preferences. Stored under <see cref="AddonSettings.CookieKey"/>.
/// </summary>
public sealed class AddonSettingsData
{
	public int Version { get; set; } = 1;
	public Dictionary<string, AddonPreference> Addons { get; set; } = new( StringComparer.OrdinalIgnoreCase );
}

/// <summary>
/// Host-authoritative per-session state for one add-on, serialized to clients.
/// </summary>
public sealed class AddonSessionEntry
{
	public bool Included { get; set; } = true;
	public float DropMultiplier { get; set; } = 1f;
}

/// <summary>
/// Host-authoritative session configuration shared between host and clients.
/// Unknown add-ons default to included with a 1x multiplier.
/// </summary>
public sealed class AddonSessionConfig
{
	public const float MinMultiplier = 0f;
	public const float MaxMultiplier = 5f;

	public int Version { get; set; } = 1;
	public Dictionary<string, AddonSessionEntry> Addons { get; set; } = new( StringComparer.OrdinalIgnoreCase );

	public bool IsIncluded( string addonId, bool defaultValue = true )
	{
		if ( string.IsNullOrEmpty( addonId ) )
			return defaultValue;

		if ( !Addons.TryGetValue( addonId, out var entry ) || entry is null )
			return defaultValue;

		return entry.Included;
	}

	public float GetMultiplier( string addonId )
	{
		if ( string.IsNullOrEmpty( addonId ) )
			return 1f;

		if ( !Addons.TryGetValue( addonId, out var entry ) || entry is null )
			return 1f;

		return SanitizeMultiplier( entry.DropMultiplier );
	}

	public void SetIncluded( string addonId, bool included )
	{
		if ( string.IsNullOrEmpty( addonId ) )
			return;

		if ( !Addons.TryGetValue( addonId, out var entry ) || entry is null )
			Addons[addonId] = entry = new AddonSessionEntry();

		entry.Included = included;
	}

	public void SetMultiplier( string addonId, float multiplier )
	{
		if ( string.IsNullOrEmpty( addonId ) )
			return;

		if ( !Addons.TryGetValue( addonId, out var entry ) || entry is null )
			Addons[addonId] = entry = new AddonSessionEntry();

		entry.DropMultiplier = SanitizeMultiplier( multiplier );
	}

	public void Sanitize()
	{
		if ( Addons is null )
		{
			Addons = new( StringComparer.OrdinalIgnoreCase );
			return;
		}

		if ( Addons.Comparer != StringComparer.OrdinalIgnoreCase )
		{
			var normalized = new Dictionary<string, AddonSessionEntry>( StringComparer.OrdinalIgnoreCase );
			foreach ( var (key, value) in Addons )
				normalized[key] = value;
			Addons = normalized;
		}

		foreach ( var key in Addons.Keys.ToList() )
		{
			var entry = Addons[key];

			if ( entry is null )
			{
				Addons[key] = new AddonSessionEntry();
				continue;
			}

			entry.DropMultiplier = SanitizeMultiplier( entry.DropMultiplier );
		}
	}

	public AddonSessionConfig Clone()
	{
		var copy = new AddonSessionConfig { Version = Version };

		foreach ( var (key, entry) in Addons )
		{
			copy.Addons[key] = new AddonSessionEntry
			{
				Included = entry?.Included ?? true,
				DropMultiplier = SanitizeMultiplier( entry?.DropMultiplier ?? 1f )
			};
		}

		return copy;
	}

	public string ToJson()
	{
		Sanitize();
		return JsonSerializer.Serialize( this );
	}

	public static AddonSessionConfig Parse( string json )
	{
		if ( string.IsNullOrWhiteSpace( json ) )
			return new AddonSessionConfig();

		try
		{
			var config = JsonSerializer.Deserialize<AddonSessionConfig>( json ) ?? new AddonSessionConfig();
			config.Addons ??= new( StringComparer.OrdinalIgnoreCase );
			config.Sanitize();
			return config;
		}
		catch ( JsonException )
		{
			return new AddonSessionConfig();
		}
	}

	public static float SanitizeMultiplier( float multiplier )
	{
		if ( float.IsNaN( multiplier ) || float.IsInfinity( multiplier ) )
			return 1f;

		return Math.Clamp( multiplier, MinMultiplier, MaxMultiplier );
	}
}

/// <summary>
/// Loads and saves user add-on preferences through <see cref="Game.Cookies"/>.
/// </summary>
public static class AddonSettings
{
	public const string CookieKey = "gr_addons";

	public static AddonSettingsData Load()
	{
		AddonSettingsData data = null;

		try
		{
			data = Game.Cookies?.Get<AddonSettingsData>( CookieKey, null );
		}
		catch ( Exception )
		{
			// Corrupt or unavailable cookie: fall back to defaults.
		}

		data ??= new AddonSettingsData();
		Sanitize( data );
		return data;
	}

	public static void Save( AddonSettingsData data )
	{
		if ( data is null )
			return;

		data.Version = 1;
		Sanitize( data );

		try
		{
			Game.Cookies?.Set( CookieKey, data );
		}
		catch ( Exception )
		{
			// Defaults remain active for this session if cookies are unavailable.
		}
	}

	public static void Sanitize( AddonSettingsData data )
	{
		if ( data is null )
			return;

		if ( data.Addons is null )
		{
			data.Addons = new( StringComparer.OrdinalIgnoreCase );
			return;
		}

		if ( data.Addons.Comparer != StringComparer.OrdinalIgnoreCase )
		{
			var normalized = new Dictionary<string, AddonPreference>( StringComparer.OrdinalIgnoreCase );
			foreach ( var (key, value) in data.Addons )
				normalized[key] = value;
			data.Addons = normalized;
		}

		foreach ( var key in data.Addons.Keys.ToList() )
		{
			var pref = data.Addons[key];

			if ( pref is null )
			{
				data.Addons[key] = new AddonPreference();
				continue;
			}

			pref.DropMultiplier = AddonSessionConfig.SanitizeMultiplier( pref.DropMultiplier );
		}
	}

	public static bool IsIncluded( AddonSettingsData data, string addonId, bool defaultValue = true )
	{
		if ( data is null || string.IsNullOrEmpty( addonId ) )
			return defaultValue;

		if ( !data.Addons.TryGetValue( addonId, out var pref ) || pref is null )
			return defaultValue;

		return !pref.Excluded;
	}

	public static float GetMultiplier( AddonSettingsData data, string addonId )
	{
		if ( data is null || string.IsNullOrEmpty( addonId ) )
			return 1f;

		return data.Addons.TryGetValue( addonId, out var pref ) && pref is not null
			? AddonSessionConfig.SanitizeMultiplier( pref.DropMultiplier )
			: 1f;
	}

	public static void SetIncluded( AddonSettingsData data, string addonId, bool included )
	{
		if ( data is null || string.IsNullOrEmpty( addonId ) )
			return;

		if ( !data.Addons.TryGetValue( addonId, out var pref ) || pref is null )
			data.Addons[addonId] = pref = new AddonPreference();

		pref.Excluded = !included;
	}

	public static void SetMultiplier( AddonSettingsData data, string addonId, float multiplier )
	{
		if ( data is null || string.IsNullOrEmpty( addonId ) )
			return;

		if ( !data.Addons.TryGetValue( addonId, out var pref ) || pref is null )
			data.Addons[addonId] = pref = new AddonPreference();

		pref.DropMultiplier = AddonSessionConfig.SanitizeMultiplier( multiplier );
	}

	public static AddonSessionConfig ToSessionConfig( AddonSettingsData data )
	{
		var config = new AddonSessionConfig();

		if ( data is null )
			return config;

		foreach ( var (id, pref) in data.Addons )
		{
			if ( pref is null )
				continue;

			config.Addons[id] = new AddonSessionEntry
			{
				Included = !pref.Excluded,
				DropMultiplier = AddonSessionConfig.SanitizeMultiplier( pref.DropMultiplier )
			};
		}

		return config;
	}
}
