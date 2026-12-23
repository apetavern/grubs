namespace Grubs.Equipment.Gadgets.Projectiles;

using Grubs.Systems.Wind;

[Title( "Grubs - Physics Projectile" ), Category( "Equipment" )]
public class PhysicsProjectile : Projectile
{
	[Property] public Rigidbody PhysicsBody { get; set; }
	[Property] public bool Droppable { get; set; } = false;
	[Property] public bool SetPositionOnStart { get; set; } = true;
	[Property] public bool SetRotationOnStart { get; set; } = false;
	[Property] public float DirectionRandomizer { get; set; } = 0f;
	
	/// <summary>
	/// Whether this projectile should rotate towards the velocity over time.
	/// </summary>
	[Property] public bool RotateTowardsVelocity { get; set; } = false;

	public override bool Resolved => !PhysicsBody.IsValid() || PhysicsBody.Velocity.IsNearlyZero( 0.1f );

	private Vector3 _rotationVelocity;

	protected override void OnStart()
	{
		if ( !Source.IsValid() || !PlayerController.IsValid() )
			return;

		if ( SetPositionOnStart )
		{
			WorldPosition = Source.GetStartPosition( Droppable );

			if ( Droppable )
				return;

			var dir = PlayerController.EyeRotation.Forward.Normal * PlayerController.Facing;
			dir *= Rotation.FromPitch( Game.Random.Float( -DirectionRandomizer, DirectionRandomizer ) );
			WorldPosition += dir * 16f;

			if ( !PhysicsBody.IsValid() )
				return;
			PhysicsBody.ApplyImpulseAt( PhysicsBody.WorldPosition + Vector3.Up * 0.5f,
				dir * Charge * ProjectileSpeed );
		}

		if ( SetRotationOnStart )
		{
			var dir = PlayerController.EyeRotation.Forward.Normal * PlayerController.Facing;
			WorldRotation = Rotation.LookAt( dir, Vector3.Up );
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( !PhysicsBody.IsValid() )
			return;

		if ( !IsProxy && WindSystem.Instance.IsValid() && GrubsConfig.WindEnabled )
		{
			var wind = new Vector3( WindSystem.Instance.WindForce * 7500f, 0f, 0f );
			PhysicsBody.ApplyForce( wind );
		}

		if ( !RotateTowardsVelocity )
			return;
		
		var velocity = PhysicsBody.Velocity;
		if ( velocity.Length <= 0.1f )
			return;

		var targetRotation = Rotation.LookAt( velocity.Normal, Vector3.Up );
		const float smoothTime = 0.5f;

		var newRotation = Rotation.SmoothDamp(
			PhysicsBody.WorldRotation, targetRotation, ref _rotationVelocity, smoothTime, Time.Delta );
		
		PhysicsBody.GameObject.WorldRotation = newRotation;
	}
}
