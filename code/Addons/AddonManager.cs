using Grubs.Drops;
using Grubs.Equipment;
using Grubs.Systems.GameMode;
using Grubs.Terrain;

namespace Grubs.Addons;

public sealed class AddonRow
{
	private static readonly List<AddonEquipmentInfo> EmptyEquipment = new();

	public string Key { get; init; } = "";
	public AddonView View { get; init; }
	public Storage.QueryItem QueryItem { get; init; }
	public string Title { get; init; } = "";
	public string Description { get; init; } = "";
	public string Author { get; init; } = "";
	public string Version { get; init; } = "";
	public string PreviewPath { get; init; } = "";
	public ulong WorkshopId { get; init; }
	public AddonLoadStatus Status { get; init; }
	public bool IsLocal { get; init; }
	public bool IsSubscribed { get; init; }
	public List<string> TypeTags { get; init; } = new();
	public bool Included { get; set; }
	public float DropMultiplier { get; set; } = 1f;
	public List<MapEntry> Maps { get; init; } = new();
	public List<AddonDiagnostic> Diagnostics { get; init; } = new();

	public bool IsLoaded => View?.IsLoaded == true;
	public List<AddonEquipmentInfo> Equipment => View?.Equipment ?? EmptyEquipment;
	public bool HasContent => Equipment.Count > 0 || Maps.Count > 0;
	public bool HasDroppableEquipment => Equipment.Exists( e => e.IsValid && e.AuthorWeight > 0f );
	public bool HasErrors => IsLoaded && (View?.HasErrors == true || Maps.Exists( m => m.HasErrors ));

	public bool HasWarnings => Diagnostics.Exists( d => d.Severity == AddonDiagnosticSeverity.Warning );
}

/// <summary>
/// Host-authoritative add-on session manager. Owns the persisted local preferences,
/// the synced per-match configuration, Steam subscription discovery and console commands.
/// </summary>
[Title( "Grubs - Addon Manager" ), Category( "Grubs/Addons" )]
public sealed class AddonManager : Component
{
	private static readonly Logger Log = new( "AddonManager" );
	private static readonly List<Storage.QueryItem> SubscribedItems = new();
	private static readonly List<Storage.QueryItem> EmptyQueryItems = new();

	private static AddonSettingsData _localPrefs;
	private static bool _isQuerying;
	private static string _queryError;
	private static int _subscriptionRevision;
	private static bool _hasQueried;
	private static Task _queryTask;

	public static AddonManager Current { get; private set; }
	public static event Action OnConfigChanged;

	[Sync( SyncFlags.FromHost )]
	public string SessionConfigJson { get; private set; } = "";

	public AddonSessionConfig EffectiveConfig { get; private set; } = new();
	public int ConfigRevision { get; private set; }

	private string _lastAppliedJson;
	private bool _wasHost;

	public static AddonSettingsData LocalPrefs
	{
		get
		{
			_localPrefs ??= AddonSettings.Load();
			return _localPrefs;
		}
	}

	public static bool IsQuerying => _isQuerying;
	public static string QueryError => _queryError;
	public static int SubscriptionRevision => _subscriptionRevision;
	public static int Revision => (Current?.ConfigRevision ?? 0) + _subscriptionRevision + AddonCatalog.Revision + MapCatalog.Revision;

	protected override void OnAwake()
	{
		base.OnAwake();
		Current = this;
	}

	protected override void OnStart()
	{
		base.OnStart();

		// Rebuild catalogs at play start so edits made in the editor while testing add-ons are picked up.
		EquipmentCatalog.Invalidate();

		_localPrefs = AddonSettings.Load();

		if ( Networking.IsHost )
		{
			SeedHostConfigFromPrefs();
		}
		else
		{
			ApplySessionJson( SessionConfigJson, force: true );
		}

		_ = RefreshSubscriptionsAsync();

		_wasHost = Networking.IsHost;

		_ = MapCatalog.ValidateAllAsync();
	}

	protected override void OnDestroy()
	{
		if ( ReferenceEquals( Current, this ) )
			Current = null;

		base.OnDestroy();
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		var isHost = Networking.IsHost;

		if ( !isHost )
		{
			if ( !string.Equals( _lastAppliedJson, SessionConfigJson, StringComparison.Ordinal ) )
				ApplySessionJson( SessionConfigJson );
		}
		else if ( !_wasHost )
		{
			// Host migration: adopt the synced session configuration as-is.
			ApplySessionJson( SessionConfigJson, force: true );
		}

		_wasHost = isHost;
	}

	public static AddonSessionConfig GetEffectiveConfig()
	{
		if ( Current is not null && Current.IsValid() && Current.EffectiveConfig is not null )
			return Current.EffectiveConfig;

		return AddonSettings.ToSessionConfig( LocalPrefs );
	}

	public bool CanEditSession => Networking.IsHost && !(BaseGameMode.Current?.GameStarted ?? false);

	public void PrepareForRoundStart()
	{
		if ( !Networking.IsHost )
			return;

		if ( string.IsNullOrEmpty( SessionConfigJson ) )
			PushSessionConfig();

		CrateDrops.Rebuild();
	}

	private void SeedHostConfigFromPrefs()
	{
		EffectiveConfig = AddonSettings.ToSessionConfig( _localPrefs );
		PushSessionConfig();
	}

	private void PushSessionConfig()
	{
		EffectiveConfig.Sanitize();
		var json = EffectiveConfig.ToJson();
		SessionConfigJson = json;
		_lastAppliedJson = json;
		ConfigRevision++;
		CrateDrops.Rebuild();
		OnConfigChanged?.Invoke();

		if ( GrubsTerrain.Instance is not null && GrubsTerrain.Instance.IsValid() )
			GrubsTerrain.Instance.OnAddonConfigChanged();
	}

	private void ApplySessionJson( string json, bool force = false )
	{
		if ( !force && string.Equals( _lastAppliedJson, json, StringComparison.Ordinal ) )
			return;

		EffectiveConfig = AddonSessionConfig.Parse( json );
		_lastAppliedJson = json;
		ConfigRevision++;
		CrateDrops.Rebuild();
		OnConfigChanged?.Invoke();

		if ( GrubsTerrain.Instance is not null && GrubsTerrain.Instance.IsValid() )
			GrubsTerrain.Instance.OnAddonConfigChanged();
	}

	public void SetIncluded( string addonId, bool included )
	{
		if ( string.IsNullOrEmpty( addonId ) )
			return;

		if ( !CanEditSession )
		{
			Log.Warning( "Add-on configuration can only be changed by the host before the match starts." );
			return;
		}

		EffectiveConfig.SetIncluded( addonId, included );
		AddonSettings.SetIncluded( _localPrefs, addonId, included );
		AddonSettings.Save( _localPrefs );
		PushSessionConfig();
	}

	public void SetDropMultiplier( string addonId, float multiplier )
	{
		if ( string.IsNullOrEmpty( addonId ) )
			return;

		if ( !CanEditSession )
		{
			Log.Warning( "Add-on configuration can only be changed by the host before the match starts." );
			return;
		}

		multiplier = AddonSessionConfig.SanitizeMultiplier( multiplier );
		EffectiveConfig.SetMultiplier( addonId, multiplier );
		AddonSettings.SetMultiplier( _localPrefs, addonId, multiplier );
		AddonSettings.Save( _localPrefs );
		PushSessionConfig();
	}

	public void IncludeAll( bool included )
	{
		if ( !CanEditSession )
			return;

		foreach ( var row in BuildRows( sessionScope: true ) )
		{
			EffectiveConfig.SetIncluded( row.Key, included );
			AddonSettings.SetIncluded( _localPrefs, row.Key, included );
		}

		AddonSettings.Save( _localPrefs );
		PushSessionConfig();
	}

	public void ResetMultipliers()
	{
		if ( !CanEditSession )
			return;

		foreach ( var row in BuildRows( sessionScope: true ) )
		{
			EffectiveConfig.SetMultiplier( row.Key, 1f );
			AddonSettings.SetMultiplier( _localPrefs, row.Key, 1f );
		}

		AddonSettings.Save( _localPrefs );
		PushSessionConfig();
	}

	public static void SetLocalIncluded( string addonId, bool included )
	{
		if ( string.IsNullOrEmpty( addonId ) )
			return;

		AddonSettings.SetIncluded( LocalPrefs, addonId, included );
		AddonSettings.Save( LocalPrefs );
		NotifyChanged();
	}

	public static void SetLocalMultiplier( string addonId, float multiplier )
	{
		if ( string.IsNullOrEmpty( addonId ) )
			return;

		AddonSettings.SetMultiplier( LocalPrefs, addonId, multiplier );
		AddonSettings.Save( LocalPrefs );
		NotifyChanged();
	}

	public static void SetAllLocalIncluded( bool included )
	{
		foreach ( var row in BuildRows( sessionScope: false ) )
			AddonSettings.SetIncluded( LocalPrefs, row.Key, included );

		AddonSettings.Save( LocalPrefs );
		NotifyChanged();
	}

	public static void ResetAllLocalMultipliers()
	{
		foreach ( var row in BuildRows( sessionScope: false ) )
			AddonSettings.SetMultiplier( LocalPrefs, row.Key, 1f );

		AddonSettings.Save( LocalPrefs );
		NotifyChanged();
	}

	public static void NotifyChanged()
	{
		_subscriptionRevision++;
		OnConfigChanged?.Invoke();
	}

	public static bool CanEditLocal => true;

	public static bool CanEditLobby()
	{
		if ( BaseGameMode.Current is not null && BaseGameMode.Current.GameStarted )
			return false;

		return Networking.IsHost;
	}

	public static Task RefreshSubscriptionsAsync( bool force = false )
	{
		if ( _queryTask is { IsCompleted: false } )
			return _queryTask;

		if ( _hasQueried && !force )
			return _queryTask ?? System.Threading.Tasks.Task.CompletedTask;

		_hasQueried = true;
		_queryTask = RefreshSubscriptionsInternalAsync();
		return _queryTask;
	}

	private static async Task RefreshSubscriptionsInternalAsync()
	{
		_isQuerying = true;
		_queryError = null;
		_subscriptionRevision++;
		OnConfigChanged?.Invoke();

		try
		{
			var query = new Storage.Query
			{
				SubscribedOnly = true,
				TagsRequired = { "addon", $"target_ident:{Game.Ident}" }
			};

			var result = await query.RunAll();

			if ( result is null || result.Failed )
			{
				_queryError = "Steam Workshop query failed. Showing loaded add-ons only.";
				Log.Warning( _queryError );
			}
			else
			{
				lock ( SubscribedItems )
				{
					SubscribedItems.Clear();

					foreach ( var item in result.Items )
					{
						if ( item is null || item.Id == 0 || item.Banned )
							continue;

						SubscribedItems.Add( item );
					}
				}
			}
		}
		catch ( Exception e )
		{
			_queryError = e.Message;
			Log.Warning( e, "Failed to query subscribed add-ons." );
		}
		finally
		{
			_isQuerying = false;
			_subscriptionRevision++;
			AddonCatalog.Invalidate();
			MapCatalog.Invalidate();
			CrateDrops.Rebuild();
			OnConfigChanged?.Invoke();
		}

		try
		{
			await MapCatalog.ValidateAllAsync();
		}
		catch ( Exception e )
		{
			Log.Warning( e, "Failed to validate add-on maps." );
		}
	}

	internal static List<Storage.QueryItem> GetSubscribedSnapshot()
	{
		lock ( SubscribedItems )
			return SubscribedItems.Count == 0 ? EmptyQueryItems : SubscribedItems.ToList();
	}

	internal static List<string> GetTypeTags( Storage.QueryItem item )
	{
		var result = new List<string>();

		if ( item?.Tags is null )
			return result;

		foreach ( var tag in item.Tags )
		{
			if ( string.IsNullOrWhiteSpace( tag ) )
				continue;

			if ( string.Equals( tag, "addon", StringComparison.OrdinalIgnoreCase ) )
				continue;

			if ( tag.StartsWith( "target_ident:", StringComparison.OrdinalIgnoreCase ) )
				continue;

			if ( tag.StartsWith( "target:", StringComparison.OrdinalIgnoreCase ) )
				continue;

			if ( !result.Contains( tag, StringComparer.OrdinalIgnoreCase ) )
				result.Add( tag );
		}

		return result;
	}

	/// <summary>
	/// Builds rows for the add-ons discovered in the current project and subscribed Workshop query.
	/// In session scope the host's effective config is used; otherwise the user's local preferences.
	/// </summary>
	public static List<AddonRow> BuildRows( bool sessionScope )
	{
		var config = sessionScope
			? GetEffectiveConfig()
			: AddonSettings.ToSessionConfig( LocalPrefs );

		var snapshot = AddonCatalog.GetSnapshot();
		var rows = new List<AddonRow>();

		foreach ( var view in snapshot.Views )
		{
			var maps = MapCatalog.GetEntriesForAddon( view.Key );
			var diagnostics = new List<AddonDiagnostic>( view.Diagnostics );

			foreach ( var map in maps )
				diagnostics.AddRange( map.AllDiagnostics );

			var key = view.Key;

			rows.Add( new AddonRow
			{
				Key = key,
				View = view,
				QueryItem = view.QueryItem,
				Title = string.IsNullOrWhiteSpace( view.Title ) ? key : view.Title,
				Description = view.Description,
				Author = string.IsNullOrWhiteSpace( view.Author ) ? view.QueryItem?.OwnerName ?? "" : view.Author,
				Version = view.Version,
				PreviewPath = string.IsNullOrWhiteSpace( view.PreviewPath )
					? view.QueryItem?.Thumbnail ?? maps.FirstOrDefault( m => !string.IsNullOrEmpty( m.PreviewPath ) )?.PreviewPath ?? ""
					: view.PreviewPath,
				WorkshopId = view.WorkshopId,
				Status = view.Status,
				IsLocal = view.IsLocalProject,
				IsSubscribed = view.IsSubscribed,
				TypeTags = view.TypeTags,
				Included = config.IsIncluded( key, view.EnabledByDefault ),
				DropMultiplier = config.GetMultiplier( key ),
				Maps = maps,
				Diagnostics = diagnostics
			} );
		}

		return rows
			.OrderBy( r => r.IsLoaded ? 0 : 1 )
			.ThenBy( r => r.Title, StringComparer.OrdinalIgnoreCase )
			.ThenBy( r => r.Key, StringComparer.OrdinalIgnoreCase )
			.ToList();
	}

	private static int _summaryRevision = -1;
	private static string _summaryText;

	public static string GetSummaryText()
	{
		var revision = Revision;

		if ( revision == _summaryRevision && _summaryText is not null )
			return _summaryText;

		var rows = BuildRows( sessionScope: true );
		var includedAddons = 0;
		var weapons = 0;
		var tools = 0;
		var maps = 0;

		foreach ( var row in rows )
		{
			if ( !row.IsLoaded || !row.Included || row.View is null || !row.View.IsValid )
				continue;

			includedAddons++;

			foreach ( var eq in row.Equipment )
			{
				if ( !eq.IsValid || eq.Resource is null )
					continue;

				if ( eq.Resource.Type == EquipmentType.Tool )
					tools++;
				else
					weapons++;
			}

			maps += row.Maps.Count( m => m.IsValid );
		}

		_summaryRevision = revision;
		_summaryText = $"Add-ons: {includedAddons} included · {weapons} weapons, {tools} tools, {maps} maps";
		return _summaryText;
	}

	public static AddonRow FindRow( string token )
	{
		if ( string.IsNullOrWhiteSpace( token ) )
			return null;

		token = token.Trim();
		var rows = BuildRows( sessionScope: true );

		var row = rows.FirstOrDefault( r => string.Equals( r.Key, token, StringComparison.OrdinalIgnoreCase ) )
			?? rows.FirstOrDefault( r => string.Equals( r.Title, token, StringComparison.OrdinalIgnoreCase ) );

		if ( row is not null )
			return row;

		if ( ulong.TryParse( token, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var workshopId ) )
			return rows.FirstOrDefault( r => r.WorkshopId == workshopId );

		return null;
	}

	[ConCmd( "gr_addons_list" )]
	public static void ListAddonsCommand()
	{
		var sessionScope = Current is not null;
		var rows = BuildRows( sessionScope );

		Log.Info( $"=== GRUBS ADD-ONS ({rows.Count}) ===" );

		foreach ( var row in rows )
		{
			var state = row.Included ? "INCLUDED" : "EXCLUDED";
			Log.Info( $"{row.Key} | {row.Title} | {row.Status} | {state} | drop x{row.DropMultiplier:0.##} | eq={row.Equipment.Count} maps={row.Maps.Count}" );

			foreach ( var diagnostic in row.Diagnostics )
				Log.Info( $"  [{diagnostic.Severity}] {diagnostic.Message}" );
		}

		var global = AddonCatalog.GetSnapshot().GlobalDiagnostics;
		foreach ( var diagnostic in global )
			Log.Info( $"  [global/{diagnostic.Severity}] {diagnostic.Message}" );
	}

	[ConCmd( "gr_addons_enable" )]
	public static void EnableAddonCommand( string token )
	{
		SetAddonIncludedCommand( token, true );
	}

	[ConCmd( "gr_addons_disable" )]
	public static void DisableAddonCommand( string token )
	{
		SetAddonIncludedCommand( token, false );
	}

	private static void SetAddonIncludedCommand( string token, bool included )
	{
		if ( Current is not null && !Current.CanEditSession )
		{
			Log.Warning( "Add-ons can only be toggled by the host before the match starts." );
			return;
		}

		var row = FindRow( token );

		if ( row is null )
		{
			Log.Warning( $"Unknown add-on '{token}'. Use gr_addons_list." );
			return;
		}

		if ( Current is not null )
		{
			Current.SetIncluded( row.Key, included );
		}
		else
		{
			SetLocalIncluded( row.Key, included );
		}

		Log.Info( $"Add-on '{row.Key}' {(included ? "included" : "excluded")}." );
	}

	[ConCmd( "gr_addons_dropmult" )]
	public static void DropMultiplierCommand( string token, float multiplier )
	{
		if ( Current is not null && !Current.CanEditSession )
		{
			Log.Warning( "Drop multipliers can only be changed by the host before the match starts." );
			return;
		}

		if ( float.IsNaN( multiplier ) || float.IsInfinity( multiplier ) )
		{
			Log.Warning( "Drop multiplier must be a finite number between 0 and 5." );
			return;
		}

		multiplier = AddonSessionConfig.SanitizeMultiplier( multiplier );
		var row = FindRow( token );

		if ( row is null )
		{
			Log.Warning( $"Unknown add-on '{token}'. Use gr_addons_list." );
			return;
		}

		if ( Current is not null )
		{
			Current.SetDropMultiplier( row.Key, multiplier );
		}
		else
		{
			SetLocalMultiplier( row.Key, multiplier );
		}

		Log.Info( $"Add-on '{row.Key}' drop multiplier set to {multiplier:0.##}." );
	}

	[ConCmd( "gr_addons_refresh" )]
	public static void RefreshCommand()
	{
		EquipmentCatalog.Invalidate();
		_ = RefreshSubscriptionsAsync( force: true );
		_ = MapCatalog.ValidateAllAsync( force: true );
		NotifyChanged();
		Log.Info( "Refreshed add-on catalog and Workshop subscriptions." );
	}
}
