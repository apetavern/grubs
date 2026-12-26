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

	public override bool Resolved => IsBodyResolved();

	private Vector3 _rotationVelocity;
	private Vector3 _lastProgressPosition;
	private TimeSince _timeSinceSignificantMove;

	private bool IsBodyResolved()
	{
		if ( !PhysicsBody.IsValid() || PhysicsBody.Sleeping )
			return true;

		// Grounded droppable hazards (landmines, oil drums) sit on SDF triangles that cause
		// tiny micro-jitter velocities well above 0.1f; use a practical settle threshold and
		// treat wedged bodies that aren't actually travelling anywhere as resolved.
		var settleThreshold = Droppable ? 8f : 1.5f;
		if ( PhysicsBody.Velocity.IsNearlyZero( settleThreshold ) )
			return true;

		if ( Droppable && _timeSinceSignificantMove > 1.5f && PhysicsBody.Velocity.Length < 45f )
			return true;

		return false;
	}

	protected override void OnStart()
	{
		_lastProgressPosition = WorldPosition;
		_timeSinceSignificantMove = 0f;

		if ( !Source.IsValid() || !PlayerController.IsValid() )
			return;

		if ( SetPositionOnStart )
		{
			var onRope = PlayerController.IsOnRope;
			var grubVel = Grub.IsValid() && Grub.CharacterController.IsValid()
				? Grub.CharacterController.Velocity.WithY( 0f )
				: Vector3.Zero;

			// Quick-tap on a charged throwable (e.g. Grenade, Cluster, Banana, Petrol, Poison) while hanging
			// drops it right off the rope like classic Worms! Holding Fire still lets you throw it forward.
			var dropFromRope = onRope && (Droppable || Charge < 18);

			WorldPosition = Source.GetStartPosition( Droppable || dropFromRope, Grub );

			if ( dropFromRope )
			{
				if ( PhysicsBody.IsValid() )
				{
					PhysicsBody.Velocity = new Vector3(
						(grubVel.x * 0.35f).Clamp( -160f, 160f ),
						0f,
						MathF.Min( 0f, grubVel.z * 0.25f ) - 25f );
				}
				return;
			}

			if ( Droppable )
				return;

			var dir = PlayerController.EyeRotation.Forward.Normal * PlayerController.Facing;
			dir *= Rotation.FromPitch( Game.Random.Float( -DirectionRandomizer, DirectionRandomizer ) );
			WorldPosition += dir * 16f;

			if ( !PhysicsBody.IsValid() )
				return;

			if ( onRope )
				PhysicsBody.Velocity = new Vector3( (grubVel.x * 0.25f).Clamp( -120f, 120f ), 0f, 0f );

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

		if ( Vector3.DistanceBetween( WorldPosition, _lastProgressPosition ) >= 6f )
		{
			_lastProgressPosition = WorldPosition;
			_timeSinceSignificantMove = 0f;
		}

		// Only apply wind to airborne fired/thrown projectiles, never to heavy droppable ground
		// hazards (landmines, oil barrels, dynamite) which would otherwise slide forever and block turns.
		if ( !Droppable && !IsProxy && WindSystem.Instance.IsValid() && GrubsConfig.WindEnabled )
		{
			var wind = new Vector3( WindSystem.Instance.WindForce * 7500f, 0f, 0f );
			PhysicsBody.ApplyForce( wind );
		}

		// Gently damp residual SDF micro-jitter on settled droppables so they come to rest cleanly.
		if ( Droppable && !IsProxy && !PhysicsBody.Sleeping && _timeSinceSignificantMove > 0.6f
			&& PhysicsBody.Velocity.Length < 4f && PhysicsBody.AngularVelocity.Length < 1f )
		{
			PhysicsBody.Velocity *= 0.5f;
			PhysicsBody.AngularVelocity *= 0.5f;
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
