using Grubs.UI;

namespace Grubs.Helpers;

[Title( "Grubs - World Popup Helper" ), Category( "World" )]
public sealed class WorldPopupHelper : Component
{
	private static readonly Logger Log = new("WorldPopupHelper");
	public static WorldPopupHelper Instance { get; private set; }

	[Property] public GameObject DamageNumberPrefab { get; set; }
	[Property] public GameObject CratePickupPrefab { get; set; }
	[Property] public GameObject KillZoneDeathIndicatorPrefab { get; set; }

	public WorldPopupHelper()
	{
		Instance = this;
	}

	[Rpc.Broadcast]
	public void CreateDamagePopup( Guid targetIdent, float damageTaken )
	{
		if ( !Scene.IsValid() || !DamageNumberPrefab.IsValid() || damageTaken == 0 )
			return;

		var target = Scene.Directory.FindByGuid( targetIdent );
		if ( !target.IsValid() )
			return;

		var popupPrefab = DamageNumberPrefab.Clone();
		if ( !popupPrefab.IsValid() )
			return;

		var damageNumber = popupPrefab.Components.Get<DamageNumber>();
		if ( !damageNumber.IsValid() )
			return;

		damageNumber.Target = target;
		damageNumber.Damage = damageTaken;
	}

	[Rpc.Broadcast]
	public void CreatePickupPopup( Guid targetIdent, string icon )
	{
		if ( !Scene.IsValid() || !CratePickupPrefab.IsValid() || icon == null )
			return;

		var target = Scene.Directory.FindByGuid( targetIdent );
		if ( !target.IsValid() )
			return;

		var popupPrefab = CratePickupPrefab.Clone();
		if ( !popupPrefab.IsValid() )
			return;

		var cratePickup = popupPrefab.Components.Get<CratePickup>();
		if ( !cratePickup.IsValid() )
			return;

		cratePickup.Target = target;
		cratePickup.Icon = icon;
	}

	[Rpc.Broadcast]
	public void CreateKillZoneDeathIndicator( Vector3 worldPosition )
	{
		if ( !KillZoneDeathIndicatorPrefab.IsValid() )
			return;

		Log.Info( $"Creating kill zone death indicator at {worldPosition}." );

		var safePosition = worldPosition.WithZ( 20f );
		var target = new GameObject { WorldPosition = safePosition };
		
		var go = KillZoneDeathIndicatorPrefab.Clone();
		if ( !go.IsValid() )
		{
			target.Destroy();
			return;
		}

		go.SetParent( target );
		var indicator = go.Components.Get<KillZoneDeathIndicator>();
		if ( !indicator.IsValid() )
		{
			target.Destroy();
			return;
		}

		indicator.Target = target;
		indicator.DestroyTargetOnDestroy = true;
	}
}
