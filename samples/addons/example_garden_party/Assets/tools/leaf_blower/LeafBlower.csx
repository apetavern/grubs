// Reference scripted tool component for the Example Garden Party add-on.
// Continuous air-cannon that blasts enemy grubs, crates, and projectiles along the aim vector
// (with subtle air-jet recoil and smoke puffs). Intentionally has no BotEquipmentBehaviour.
using System;
using Grubs.Addons;
using Grubs.Systems.Particles;
using Grubs.Systems.Pawn.Grubs;

public sealed class LeafBlower : Component
{
	[Property] public float PushForce { get; set; } = 320f;
	[Property] public float ObjectForce { get; set; } = 750f;
	[Property] public float RecoilForce { get; set; } = 45f;
	[Property] public float Range { get; set; } = 260f;
	[Property] public float ConeDot { get; set; } = 0.45f;

	private int _puffCounter;

	protected override void OnStart()
	{
		var weapon = AddonAPI.GetWeapon( this );
		if ( weapon.IsValid() )
			weapon.OnFire = Blow;
	}

	private void Blow( int charge )
	{
		var eq = AddonAPI.GetEquipment( this );
		var weapon = AddonAPI.GetWeapon( this );
		if ( !eq.IsValid() || !eq.Deployed || !weapon.IsValid() || IsProxy )
			return;

		var shooter = eq.Grub;
		if ( !shooter.IsValid() || !shooter.PlayerController.IsValid() )
			return;

		var nozzle = eq.Model.IsValid() ? eq.Model.GetAttachment( "nozzle" ) : null;
		var origin = (nozzle?.Position ?? weapon.GetStartPosition()).WithY( 512f );

		var aim = shooter.PlayerController.EyeRotation.Forward * shooter.PlayerController.Facing;
		var direction = new Vector3( aim.x, 0f, aim.z );
		direction = direction.Length < 0.001f ? new Vector3( shooter.PlayerController.Facing, 0f, 0f ) : direction.Normal;

		_puffCounter++;
		var spawnPuff = _puffCounter % 3 == 1;

		BroadcastGust( origin, direction, shooter.Id, spawnPuff );
	}

	[Rpc.Broadcast]
	private void BroadcastGust( Vector3 origin, Vector3 direction, Guid shooterId, bool spawnPuff )
	{
		if ( spawnPuff && Scene.IsValid() )
		{
			var puffPos = origin + direction * 10f;
			SmokeStackParticles.Spawn().SetWorldPosition( puffPos );
		}

		if ( !Scene.IsValid() )
			return;

		// Push grubs on their own owning client so CharacterController.Punch works in multiplayer.
		foreach ( var grub in Scene.GetAllComponents<Grub>() )
		{
			if ( !grub.IsValid() || !grub.CharacterController.IsValid() )
				continue;

			if ( grub.IsProxy )
				continue;

			if ( grub.Id == shooterId )
			{
				// Subtle air-jet recoil lets the shooter surf slightly or cushion a drop.
				var recoil = -direction * RecoilForce;
				if ( recoil.z > 0f )
					grub.CharacterController.ReleaseFromGround();
				grub.CharacterController.Punch( recoil );
				continue;
			}

			var grubCenter = grub.WorldPosition + Vector3.Up * 16f;
			var toGrub = (grubCenter - origin).WithY( 0f );
			var distance = toGrub.Length;
			if ( distance < 1f || distance > Range )
				continue;

			var toDir = toGrub.Normal;
			if ( Vector3.Dot( toDir, direction ) < ConeDot )
				continue;

			var falloff = 1f - distance / Range;
			var strength = 0.35f + 0.65f * falloff;
			var impulse = (direction + Vector3.Up * 0.45f).Normal * (PushForce * strength);

			grub.CharacterController.ReleaseFromGround();
			grub.CharacterController.Punch( impulse );
		}

		// Deflect projectiles, grenades, potatoes, mines, and shove crates/barrels!
		foreach ( var rb in Scene.GetAllComponents<Rigidbody>() )
		{
			if ( !rb.IsValid() || !rb.MotionEnabled || rb.IsProxy )
				continue;

			var toBody = (rb.WorldPosition - origin).WithY( 0f );
			var distance = toBody.Length;
			if ( distance < 1f || distance > Range )
				continue;

			var toDir = toBody.Normal;
			if ( Vector3.Dot( toDir, direction ) < ConeDot )
				continue;

			var falloff = 1f - distance / Range;
			var strength = 0.35f + 0.65f * falloff;
			var mass = MathF.Max( rb.PhysicsBody.IsValid() ? rb.PhysicsBody.Mass : 1f, 1f );
			rb.ApplyImpulse( (direction + Vector3.Up * 0.2f).Normal * (ObjectForce * strength * mass * 0.12f) );
		}
	}
}
