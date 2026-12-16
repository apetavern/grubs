// Reference scripted tool component for the Example Garden Party add-on.
// This tool intentionally has no BotEquipmentBehaviour: bots never plan or use it.
using Grubs.Addons;
using Grubs.Systems.Pawn.Grubs;

public sealed class LeafBlower : Component
{
	[Property] public float PushForce { get; set; } = 140f;
	[Property] public float Range { get; set; } = 160f;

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

		var origin = weapon.GetStartPosition();
		var muzzleForward = weapon.GetMuzzleForward();
		var forward = new Vector3( muzzleForward.x, 0f, muzzleForward.z );

		if ( forward.Length < 0.001f )
			forward = Vector3.Forward;
		else
			forward = forward.Normal;

		foreach ( var grub in Scene.GetAllComponents<Grub>() )
		{
			if ( !grub.IsValid() || !grub.CharacterController.IsValid() )
				continue;

			var toGrub = grub.WorldPosition - origin;
			toGrub = new Vector3( toGrub.x, 0f, toGrub.z );

			var distance = toGrub.Length;
			if ( distance < 1f || distance > Range )
				continue;

			var direction = toGrub.Normal;
			if ( Vector3.Dot( direction, forward ) < 0.25f )
				continue;

			var strength = 1f - distance / Range;
			grub.CharacterController.Punch( (direction + Vector3.Up * 0.35f) * PushForce * strength );
			grub.CharacterController.ReleaseFromGround();
		}

		weapon.FireFinished();
	}
}
