// Reference scripted weapon component for the Example Garden Party add-on.
// Hooks Weapon.OnFire to launch an explosive spud cluster with muzzle smoke/flash feedback.
using System;
using Grubs.Addons;
using Grubs.Systems.Particles;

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

		// FiringType is Charged, so Weapon.OnUpdate calls FireFinished() after OnFire returns.
		var go = AddonAPI.SpawnProjectile( weapon, ProjectilePrefab, charge );
		if ( go.IsValid() )
		{
			var muzzle = weapon.GetMuzzleTransform();
			var forward = weapon.GetMuzzleForward();
			var pitch = MathF.Atan2( forward.z, MathF.Abs( forward.x ) ) * (180f / MathF.PI);
			BroadcastFireEffects( muzzle.Position.WithY( 512f ), pitch );
		}
	}

	[Rpc.Broadcast]
	private void BroadcastFireEffects( Vector3 position, float pitch )
	{
		if ( !Scene.IsValid() )
			return;

		MuzzleParticles.Spawn()
			.SetWorldPosition( position )
			.SetPitch( pitch );

		SmokeStackParticles.Spawn()
			.SetWorldPosition( position );
	}
}
