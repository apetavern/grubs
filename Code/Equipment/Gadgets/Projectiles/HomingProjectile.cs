namespace Grubs.Equipment.Gadgets.Projectiles;

[Title( "Grubs - Homing Projectile" ), Category( "Equipment" )]
public class HomingProjectile : TargetedProjectile
{
	[Property] private float TimeBeforeHoming { get; set; } = 1f;
	[Property] private SoundEvent HomingLockSound { get; set; }

	public override void ShareData()
	{
		base.ShareData();
		StartHoming();
	}

	public async void StartHoming()
	{
		await Task.DelaySeconds( TimeBeforeHoming );
		if ( !this.IsValid() || !GameObject.IsValid() )
			return;

		if ( ProjectileMovement is not PhysicsProjectile pp || !pp.IsValid() || !pp.PhysicsBody.IsValid() )
			return;

		HomingEffects();

		pp.PhysicsBody.Gravity = false;
		pp.PhysicsBody.AngularDamping = 5f;
		if ( pp.Model.IsValid() )
			pp.Model.SetBodyGroup( "flame", 1 );

		const float maxHomingDuration = 10f;
		TimeSince elapsed = 0f;
		while ( this.IsValid() && GameObject.IsValid() && pp.IsValid() && pp.PhysicsBody.IsValid() && elapsed < maxHomingDuration && Vector3.DistanceBetween( WorldPosition, ProjectileTarget ) > 10f )
		{
			await Task.FixedUpdate();
			if ( !this.IsValid() || !GameObject.IsValid() || !pp.IsValid() || !pp.PhysicsBody.IsValid() )
				return;

			pp.PhysicsBody.Velocity = WorldRotation.Forward * ProjectileSpeed;
			WorldRotation = Rotation.Lerp( WorldRotation, Rotation.LookAt( ProjectileTarget - WorldPosition ), 4f * Time.Delta );
		}
	}

	[Rpc.Broadcast]
	private void HomingEffects()
	{
		Sound.Play( HomingLockSound, WorldPosition );
	}
}
