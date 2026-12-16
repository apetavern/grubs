// Reference scripted weapon component for the Example Garden Party add-on.
// The prefab already has Grubs.Equipment.Equipment and Grubs.Equipment.Weapons.Weapon;
// this script hooks Weapon.OnFire and spawns its projectile prefab via AddonAPI.
using Grubs.Addons;

public sealed class PotatoGunWeapon : Component
{
	[Property] public GameObject ProjectilePrefab { get; set; }

	protected override void OnStart()
	{
		var weapon = AddonAPI.GetWeapon( this );
		if ( weapon.IsValid() )
			weapon.OnFire = Fire;
	}

	private void Fire( int charge )
	{
		var eq = AddonAPI.GetEquipment( this );
		var weapon = AddonAPI.GetWeapon( this );
		if ( !eq.IsValid() || !eq.Deployed || !weapon.IsValid() || IsProxy )
			return;

		AddonAPI.SpawnProjectile( weapon, ProjectilePrefab, charge );
		weapon.FireFinished();
	}
}
