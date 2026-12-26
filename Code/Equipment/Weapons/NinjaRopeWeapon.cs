using Grubs.Systems.Pawn.Grubs;

namespace Grubs.Equipment.Weapons;

[Title( "Grubs - Ninja Rope Weapon" ), Category( "Equipment" )]
public class NinjaRopeWeapon : Weapon
{
	private enum RopeState
	{
		Idle,
		Extending,
		Retracting,
		Attached
	}

	// Kept for prefab/legacy compatibility
	public const float TimeOut = 3f;
	[Property] private GameObject ProjectilePrefab { get; set; }

	[Property] public float MaxRopeLength { get; set; } = 520f;
	[Property] public float MinRopeLength { get; set; } = 28f;
	[Property] public float HookShootSpeed { get; set; } = 1950f;
	[Property] public float HookRetractSpeed { get; set; } = 2800f;
	[Property] public float RopeClimbSpeed { get; set; } = 260f;
	[Property] public float RopeExtendSpeed { get; set; } = 260f;
	[Property] public float SwingAcceleration { get; set; } = 580f;
	[Property] public float AirSteerAcceleration { get; set; } = 260f;
	[Property] public float RopeGravity { get; set; } = 820f;
	[Property] public float MaxSwingSpeed { get; set; } = 740f;
	[Property] public float RopeJumpBoost { get; set; } = 140f;
	[Property] public float MinRopeJumpZ { get; set; } = 220f;

	private const float PlaneY = 512f;
	private const float GrubAnchorHeight = 20f;
	private const float MinWrapDistance = 24f;
	private const float WrapCornerOffset = 5f;
	private const int MaxWrapCorners = 8;

	[Sync] private RopeState State { get; set; } = RopeState.Idle;
	[Sync] private Vector3 HookPosition { get; set; }
	[Sync] private Rotation HookRotation { get; set; } = Rotation.Identity;
	[Sync] private NetList<Vector3> SyncAnchorPoints { get; set; } = new();
	[Sync] public bool IsHangingWithItem { get; private set; }
	[Sync] private Grub AttachedGrub { get; set; }

	private Vector3 _shootDirection;
	private float _activeSegmentLength;
	private readonly List<int> _wrapWinding = new();
	private float _savedHealth;
	private bool _suspendOnHolster;
	private TimeSince _timeSinceResumed;

	private GameObject _ropeVisualObj;
	private LineRenderer _ropeLine;
	private GameObject _hookVisualObj;
	private ModelRenderer _hookRenderer;

	public bool IsAttached => State == RopeState.Attached;
	public Vector3 CurrentAnchorPoint => SyncAnchorPoints.Count > 0 ? SyncAnchorPoints[^1] : HookPosition;

	private Grub EffectiveGrub => AttachedGrub.IsValid() ? AttachedGrub : Equipment?.Grub;

	/// <summary>
	/// Returns true if the given equipment can be held and activated while hanging on the Ninja Rope.
	/// </summary>
	public static bool CanUseOnRope( Equipment equipment )
	{
		if ( !equipment.IsValid() )
			return false;

		if ( equipment.Components.Get<NinjaRopeWeapon>().IsValid() )
			return false;

		if ( equipment.Components.Get<SkipTurnWeapon>().IsValid() )
			return false;

		if ( equipment.Components.Get<TargetingWeapon>().IsValid() )
			return false;

		if ( equipment.Components.Get<TorchWeapon>().IsValid() )
			return false;

		if ( equipment.Components.Get<Tools.Tool>().IsValid() )
			return false;

		return equipment.Components.Get<Weapon>().IsValid();
	}

	/// <summary>
	/// Keeps the rope attached and swinging while the player temporarily switches to another weapon.
	/// </summary>
	public void SuspendForWeaponSwap()
	{
		if ( State != RopeState.Attached )
			return;

		_suspendOnHolster = true;
		IsHangingWithItem = true;
	}

	/// <summary>
	/// Restores direct rope control after putting away or firing a weapon while hanging.
	/// </summary>
	public void ResumeFromWeaponSwap( bool afterWeaponFired )
	{
		_suspendOnHolster = false;
		IsHangingWithItem = false;
		_timeSinceResumed = 0f;

		if ( State == RopeState.Attached )
		{
			IsFiring = true;
			UpdateHints( true );
		}
	}

	/// <summary>
	/// Forces detachment regardless of whether the player is currently holding another weapon.
	/// </summary>
	public void ForceDetach()
	{
		_suspendOnHolster = false;
		IsHangingWithItem = false;

		if ( State == RopeState.Attached )
			DetachInternal( withJump: false, finishUse: false );
		else if ( State != RopeState.Idle )
			ResetRopeState();
	}

	protected override void OnDestroy()
	{
		CleanupVisuals();
		base.OnDestroy();
	}

	public override void OnDeploy()
	{
		base.OnDeploy();
		_suspendOnHolster = false;
		IsHangingWithItem = false;
		_timeSinceResumed = 0f;
		UpdateHints( State == RopeState.Attached );
	}

	public override void OnHolster()
	{
		if ( _suspendOnHolster && State == RopeState.Attached )
		{
			_suspendOnHolster = false;
			WeaponInfoPanel?.GameObject?.Destroy();
			return;
		}

		IsHangingWithItem = false;

		if ( State == RopeState.Attached )
		{
			var shouldFinishUse = !(EffectiveGrub?.Owner?.HasFiredThisTurn ?? false);
			DetachInternal( withJump: false, finishUse: shouldFinishUse );
		}
		else if ( State != RopeState.Idle )
		{
			ResetRopeState();
		}

		HideVisuals();
		base.OnHolster();
	}

	protected override void OnUpdate()
	{
		// Always update visuals on both owner and proxies so everyone sees the rope & hook.
		UpdateVisuals();

		if ( IsProxy )
			return;

		var grub = EffectiveGrub;
		if ( !Equipment.IsValid() || !grub.IsValid() || (!Equipment.Deployed && !IsHangingWithItem) )
		{
			if ( State != RopeState.Idle )
				DetachInternal( withJump: false, finishUse: false );
			return;
		}

		// Force detach if turn ended, grub died, or grub took damage while swinging.
		if ( State != RopeState.Idle )
		{
			var tookDamage = grub.Health.IsValid() && grub.Health.CurrentHealth < _savedHealth - 0.5f;
			if ( !grub.IsActive() || (grub.Health.IsValid() && grub.Health.DeathInvoked) || tookDamage )
			{
				var finishUse = State == RopeState.Attached && !IsHangingWithItem && !(grub.Owner?.HasFiredThisTurn ?? false);
				DetachInternal( withJump: false, finishUse: finishUse );
				return;
			}
		}

		// Handle detach / rope jump input immediately in OnUpdate so button presses are never missed.
		if ( State == RopeState.Attached )
		{
			if ( !IsHangingWithItem && WeaponInfoPanel.IsValid() && (WeaponInfoPanel.Inputs is null || !WeaponInfoPanel.Inputs.ContainsKey( "jump" )) )
				UpdateHints( true );

			var inventoryOpen = !IsBotOwner && (grub.Owner?.Inventory?.InventoryOpen ?? false);
			if ( !inventoryOpen )
			{
				var input = grub.Owner.IsValid() ? grub.Owner.PlayerInput : OwnerInput;
				var jumpPressed = input?.ConsumeJumpPressed() ?? Input.Pressed( "jump" );

				if ( jumpPressed )
				{
					var finishUse = !IsHangingWithItem && !(grub.Owner?.HasFiredThisTurn ?? false);
					DetachInternal( withJump: true, finishUse: finishUse );
					return;
				}

				// Fire releases the rope only when holding the rope itself (not when holding a droppable/weapon),
				// and respects a tiny resume guard so firing a weapon never also releases the rope on the next frame.
				if ( !IsHangingWithItem && (IsBotOwner || _timeSinceResumed >= 0.18f) )
				{
					var firePressed = input?.FirePressed ?? Input.Pressed( "fire" );
					if ( firePressed )
					{
						var finishUse = !(grub.Owner?.HasFiredThisTurn ?? false);
						DetachInternal( withJump: false, finishUse: finishUse );
						return;
					}
				}
			}

			// Skip base.OnUpdate() while attached so Weapon doesn't re-enter firing logic.
			return;
		}

		base.OnUpdate();
	}

	protected override void HandleComplexFiringInput()
	{
		if ( !Equipment.IsValid() || !Equipment.Grub.IsValid() )
			return;

		if ( State != RopeState.Idle )
			return;

		var input = OwnerInput;
		if ( input?.FirePressed ?? Input.Pressed( "fire" ) )
		{
			FireHook();
		}
	}

	protected override void OnFixedUpdate()
	{
		base.OnFixedUpdate();

		var grub = EffectiveGrub;
		if ( IsProxy || !Equipment.IsValid() || !grub.IsValid() )
			return;

		switch ( State )
		{
			case RopeState.Extending:
				StepExtending();
				break;
			case RopeState.Retracting:
				StepRetracting();
				break;
			case RopeState.Attached:
				StepSwinging();
				break;
		}
	}

	private void FireHook()
	{
		var grub = Equipment.Grub;
		if ( !grub.IsValid() || !grub.PlayerController.IsValid() )
			return;

		var aimDir = GetAimDirection( grub );
		var startPos = GetGrubAnchorPosition( grub );

		_shootDirection = aimDir;
		AttachedGrub = grub;
		IsHangingWithItem = false;
		HookPosition = startPos + aimDir * 6f;
		HookRotation = Rotation.LookAt( aimDir );
		SyncAnchorPoints.Clear();
		_wrapWinding.Clear();

		_savedHealth = grub.Health.IsValid() ? grub.Health.CurrentHealth : 100f;
		IsFiring = true;
		TimeSinceLastUsed = 0f;
		State = RopeState.Extending;

		PlayShootSoundRpc( startPos );
	}

	private void StepExtending()
	{
		var grub = Equipment.Grub;
		var grubAnchor = GetGrubAnchorPosition( grub );
		var prevPos = HookPosition;
		var nextPos = (prevPos + _shootDirection * (HookShootSpeed * Time.Delta)).WithY( PlaneY );

		var tr = TraceTerrain( prevPos, nextPos, grub, radius: 2f );
		if ( tr.Hit )
		{
			AttachToSurface( tr.HitPosition.WithY( PlaneY ), tr.Normal.WithY( 0f ).Normal );
			return;
		}

		HookPosition = nextPos;

		var dist = Vector3.DistanceBetween( grubAnchor, HookPosition );
		if ( dist >= MaxRopeLength )
		{
			HookPosition = (grubAnchor + _shootDirection * MaxRopeLength).WithY( PlaneY );
			State = RopeState.Retracting;
		}
	}

	private void StepRetracting()
	{
		var grub = Equipment.Grub;
		var grubAnchor = GetGrubAnchorPosition( grub );
		var toGrub = (grubAnchor - HookPosition).WithY( 0f );
		var step = HookRetractSpeed * Time.Delta;

		if ( toGrub.Length <= step + 8f )
		{
			ResetRopeState();
			return;
		}

		HookPosition = (HookPosition + toGrub.Normal * step).WithY( PlaneY );
	}

	private void AttachToSurface( Vector3 hitPos, Vector3 hitNormal )
	{
		var grub = EffectiveGrub;
		if ( !grub.IsValid() )
			return;

		AttachedGrub = grub;
		var grubAnchor = GetGrubAnchorPosition( grub );

		HookPosition = hitPos;
		HookRotation = Rotation.LookAt( _shootDirection );

		SyncAnchorPoints.Clear();
		SyncAnchorPoints.Add( HookPosition );
		_wrapWinding.Clear();

		var initialDist = Vector3.DistanceBetween( HookPosition, grubAnchor );
		_activeSegmentLength = initialDist.Clamp( MinRopeLength, MaxRopeLength );

		var wasGrounded = grub.CharacterController.IsOnGround;
		grub.CharacterController.ReleaseFromGround();
		grub.PlayerController.IsOnRope = true;
		grub.PlayerController.LastGroundHeight = grub.WorldPosition.z;
		grub.PlayerController.IsHardFalling = false;

		// Give a crisp lift-off nudge when latching from the ground so swinging starts immediately.
		var vel = grub.CharacterController.Velocity.WithY( 0f );
		if ( wasGrounded )
		{
			vel.z = MathF.Max( vel.z, 95f );
			grub.CharacterController.SetVelocity( vel );
		}

		_savedHealth = grub.Health.IsValid() ? grub.Health.CurrentHealth : 100f;
		State = RopeState.Attached;

		UpdateHints( true );
		PlayLatchSoundRpc( hitPos );
	}

	private void StepSwinging()
	{
		var grub = EffectiveGrub;
		if ( !grub.IsValid() || !grub.CharacterController.IsValid() || !grub.PlayerController.IsValid() )
		{
			DetachInternal( withJump: false, finishUse: false );
			return;
		}

		if ( SyncAnchorPoints.Count == 0 )
		{
			DetachInternal( withJump: false, finishUse: true );
			return;
		}

		var dt = Time.Delta;
		var pivot = SyncAnchorPoints[^1];
		var grubAnchor = GetGrubAnchorPosition( grub );

		// Read player movement inputs:
		// AnalogMove.y: A = +1 (left), D = -1 (right) -> horizInput: -1 = left, +1 = right (+X)
		// AnalogMove.x: W = +1 (up/reel in), S = -1 (down/extend)
		var input = grub.Owner.IsValid() ? grub.Owner.PlayerInput : OwnerInput;
		var analog = input?.AnalogMove ?? Input.AnalogMove;
		var horizInput = -analog.y;
		var climbInput = analog.x;

		// Reel rope in / out while respecting total MaxRopeLength across wrapped segments.
		var wrappedLen = GetWrappedSegmentsLength();
		var maxSegLen = MathF.Max( MinRopeLength, MaxRopeLength - wrappedLen );
		var prevSegLen = _activeSegmentLength;

		if ( climbInput > 0.05f )
			_activeSegmentLength -= climbInput * RopeClimbSpeed * dt;
		else if ( climbInput < -0.05f )
			_activeSegmentLength -= climbInput * RopeExtendSpeed * dt;

		_activeSegmentLength = _activeSegmentLength.Clamp( MinRopeLength, maxSegLen );
		var reelInDelta = prevSegLen - _activeSegmentLength;

		// Pendulum forces
		var vel = grub.CharacterController.Velocity.WithY( 0f );
		vel.z -= RopeGravity * dt;

		var offset = (grubAnchor - pivot).WithY( 0f );
		var dist = offset.Length;
		var radialDir = dist > 0.001f ? offset / dist : Vector3.Down;

		// Unit tangent pointing +X (right) when hanging below pivot (radialDir = (0,0,-1))
		var tangent = new Vector3( -radialDir.z, 0f, radialDir.x );
		var isTaut = dist >= _activeSegmentLength - 10f;

		if ( MathF.Abs( horizInput ) > 0.05f )
		{
			if ( isTaut )
			{
				// Classic Worms tangential swing pumping!
				vel += tangent * (horizInput * SwingAcceleration * dt);
			}
			else
			{
				// Responsive air control when the rope has slack
				vel.x += horizInput * AirSteerAcceleration * dt;
			}
		}

		// Conservation-of-angular-momentum tangential whip boost when reeling in during a swing.
		// Don't add inward radial velocity (the rope length constraint pulls the grub smoothly
		// without storing excess upward velocity that would cause an over-jump when you release W).
		if ( reelInDelta > 0.01f && isTaut )
		{
			var tangSpeed = Vector3.Dot( vel, tangent );
			var boostRatio = (reelInDelta / MathF.Max( dist, 56f )) * 0.35f;
			vel += tangent * (tangSpeed * boostRatio);
		}

		// Taut rope constraint: remove outward radial velocity so the rope never stretches/bounces,
		// and damp any residual inward pop when reeling or near minimum length so stopping is crisp.
		if ( dist >= _activeSegmentLength )
		{
			var radialSpeed = Vector3.Dot( vel, radialDir );
			if ( radialSpeed > 0f )
			{
				vel -= radialDir * radialSpeed;
			}

			// Subtle damping keeps swings smooth and controllable
			vel *= 0.9985f;
		}
		else if ( reelInDelta > 0.01f || _activeSegmentLength <= MinRopeLength + 4f )
		{
			var inwardSpeed = Vector3.Dot( vel, -radialDir );
			if ( inwardSpeed > 0f )
			{
				vel -= (-radialDir) * (inwardSpeed * 0.5f);
			}
		}

		if ( vel.Length > MaxSwingSpeed )
		{
			vel = vel.Normal * MaxSwingSpeed;
		}

		// Move the grub with full terrain collision (never clips into walls/ceilings)
		grub.CharacterController.MoveRope( vel );

		// Position constraint: project grub back onto the rope circle via swept MoveTo
		grubAnchor = GetGrubAnchorPosition( grub );
		offset = (grubAnchor - pivot).WithY( 0f );
		dist = offset.Length;

		if ( dist > _activeSegmentLength + 0.5f )
		{
			var constrainedAnchor = pivot + (offset / dist) * _activeSegmentLength;
			var constrainedPos = (constrainedAnchor - Vector3.Up * GrubAnchorHeight).WithY( PlaneY );
			grub.CharacterController.MoveTo( constrainedPos, false );

			// If terrain blocked the pull (e.g. wedged under an overhang while reeling), relax length slightly
			var actualDist = Vector3.DistanceBetween( GetGrubAnchorPosition( grub ).WithY( PlaneY ), pivot );
			if ( actualDist > _activeSegmentLength + 2f && reelInDelta > 0f )
			{
				_activeSegmentLength = actualDist.Clamp( MinRopeLength, maxSegLen );
			}
		}

		// Wrap / unwrap rope cleanly around terrain corners
		UpdateRopeWrapping( grub );

		// Update grub facing & smooth visual swing tilt
		UpdateSwingingPose( grub, horizInput, pivot );
	}

	private void UpdateRopeWrapping( Grub grub )
	{
		if ( SyncAnchorPoints.Count == 0 )
			return;

		var grubAnchor = GetGrubAnchorPosition( grub );

		// 1. Unwrap any corners that now have a clear line of sight to the previous anchor
		//    (a real rope never stays bent in open air — this prevents sticking on bumpy SDF edges).
		bool unwrapped = false;
		while ( SyncAnchorPoints.Count > 1 )
		{
			var currPivot = SyncAnchorPoints[^1];
			var prevPivot = SyncAnchorPoints[^2];
			var toPrev = (prevPivot - grubAnchor).WithY( 0f );
			var distToPrev = toPrev.Length;

			// If grub got very close to the wrap corner or has clear LOS to prevPivot, unwrap immediately.
			bool shouldUnwrap = distToPrev < 12f || Vector3.DistanceBetween( grubAnchor, currPivot ) < 14f;
			if ( !shouldUnwrap )
			{
				var dir = toPrev / distToPrev;
				// Check clear LOS slightly inset from endpoints so we don't snag on the anchor surface itself
				var inset = MathF.Min( 10f, distToPrev * 0.25f );
				var clearTrace = TraceTerrain( grubAnchor + dir * inset, prevPivot - dir * inset, grub, radius: 0f );
				if ( !clearTrace.Hit )
				{
					shouldUnwrap = true;
				}
			}

			if ( !shouldUnwrap )
				break;

			var freedSegment = Vector3.DistanceBetween( prevPivot, currPivot );
			SyncAnchorPoints.RemoveAt( SyncAnchorPoints.Count - 1 );
			if ( _wrapWinding.Count > 0 )
				_wrapWinding.RemoveAt( _wrapWinding.Count - 1 );
			_activeSegmentLength = (_activeSegmentLength + freedSegment).Clamp( MinRopeLength, MaxRopeLength );
			unwrapped = true;
		}

		if ( unwrapped )
			return;

		// 2. Check for a new terrain corner wrap between grub and current pivot
		if ( SyncAnchorPoints.Count >= MaxWrapCorners )
			return;

		var pivot = SyncAnchorPoints[^1];
		var toPivot = (pivot - grubAnchor).WithY( 0f );
		var len = toPivot.Length;
		if ( len < MinWrapDistance * 2f )
			return;

		var rayDir = toPivot / len;
		// Use a zero-radius ray inset from both ends so glancing edges / micro-bumps don't snag
		var wrapTrace = TraceTerrain( grubAnchor + rayDir * 14f, pivot - rayDir * 12f, grub, radius: 0f );
		if ( !wrapTrace.Hit )
			return;

		var hitNormal = wrapTrace.Normal.WithY( 0f );
		if ( hitNormal.IsNearZeroLength )
			hitNormal = new Vector3( -rayDir.z, 0f, rayDir.x );
		else
			hitNormal = hitNormal.Normal;

		var corner = (wrapTrace.HitPosition + hitNormal * WrapCornerOffset).WithY( PlaneY );
		var distToPivot = Vector3.DistanceBetween( corner, pivot );
		var distToGrub = Vector3.DistanceBetween( corner, grubAnchor );

		// Require meaningful distance from both endpoints so we never chain micro-wraps or pin the grub
		if ( distToPivot < MinWrapDistance || distToGrub < MinRopeLength * 0.75f )
			return;

		SyncAnchorPoints.Add( corner );
		_wrapWinding.Add( 0 );
		_activeSegmentLength = MathF.Max( MinRopeLength, _activeSegmentLength - distToPivot );
	}

	private void UpdateSwingingPose( Grub grub, float horizInput, Vector3 pivot )
	{
		if ( horizInput > 0.1f )
			grub.PlayerController.Facing = 1;
		else if ( horizInput < -0.1f )
			grub.PlayerController.Facing = -1;

		var facing = grub.PlayerController.Facing;
		var grubAnchor = GetGrubAnchorPosition( grub );
		var toPivot = (pivot - grubAnchor).WithY( 0f );

		// Angle from straight up (+Z) to rope direction, clamped to a natural ±35° body tilt
		var tiltDeg = MathF.Atan2( toPivot.x, MathF.Max( toPivot.z, 10f ) ) * (180f / MathF.PI);
		tiltDeg = tiltDeg.Clamp( -35f, 35f );

		var baseYaw = facing > 0 ? 0f : 180f;
		var signedPitch = facing > 0 ? tiltDeg : -tiltDeg;
		var targetRot = Rotation.From( signedPitch, baseYaw, 0f );
		grub.WorldRotation = Rotation.Lerp( grub.WorldRotation, targetRot, Time.Delta * 12f );

		if ( IsHangingWithItem )
		{
			// When holding a weapon on the rope, aim slightly forward-downward instead of up at the rope anchor
			// so thrown/fired weapons target enemies below rather than the ceiling above!
			grub.PlayerController.EyeRotation = Rotation.FromPitch( 12f );
		}
		else if ( toPivot.Length > 1f )
		{
			// Aim the grub's hands/head along the rope toward the pivot
			var ropePitch = MathF.Atan2( -toPivot.z, MathF.Abs( toPivot.x ) ) * (180f / MathF.PI);
			grub.PlayerController.EyeRotation = Rotation.FromPitch( ropePitch.Clamp( -80f, 75f ) );
		}
	}

	private void DetachInternal( bool withJump, bool finishUse )
	{
		var grub = EffectiveGrub;
		var wasAttached = State == RopeState.Attached;
		var hasFiredThisTurn = grub.IsValid() && grub.Owner.IsValid() && grub.Owner.HasFiredThisTurn;

		ResetRopeState();

		if ( grub.IsValid() && grub.PlayerController.IsValid() && grub.CharacterController.IsValid() )
		{
			grub.PlayerController.IsOnRope = false;
			grub.PlayerController.LastGroundHeight = grub.WorldPosition.z;
			grub.PlayerController.IsHardFalling = false;

			// Snap back upright preserving facing direction
			var uprightYaw = grub.PlayerController.Facing > 0 ? 0f : 180f;
			grub.WorldRotation = Rotation.From( 0f, uprightYaw, 0f );

			if ( wasAttached && withJump )
			{
				var vel = grub.CharacterController.Velocity.WithY( 0f );
				vel.z = MathF.Max( vel.z + RopeJumpBoost, MinRopeJumpZ );
				grub.CharacterController.SetVelocity( vel );
				grub.Animator?.TriggerJump();
			}
			else if ( wasAttached )
			{
				PlayReleaseSoundRpc( grub.WorldPosition );
			}
		}

		UpdateHints( false );

		if ( hasFiredThisTurn )
		{
			// Keep the rope equipped during the short post-shot grace period so the player can
			// even latch a quick escape swing before the turn timer finishes!
			TimeSinceLastUsed = 0f;
			return;
		}

		if ( finishUse )
		{
			TimeSinceLastUsed = 0f;
			FireFinished();
		}
	}

	private void ResetRopeState()
	{
		State = RopeState.Idle;
		IsFiring = false;
		IsHangingWithItem = false;
		_suspendOnHolster = false;
		AttachedGrub = null;
		SyncAnchorPoints.Clear();
		_wrapWinding.Clear();
		HideVisuals();
	}

	private void UpdateHints( bool attached )
	{
		if ( WeaponInfoPanel is null || !WeaponInfoPanel.IsValid() )
			return;

		var hasFired = EffectiveGrub?.Owner?.HasFiredThisTurn ?? false;

		if ( attached )
		{
			var hints = new Dictionary<string, string>
			{
				{ "fire", "Release" },
				{ "jump", "Rope Jump" }
			};
			if ( !hasFired )
				hints["toggle_inventory"] = "Equip Weapon";
			WeaponInfoPanel.Inputs = hints;
		}
		else
		{
			WeaponInfoPanel.Inputs = new Dictionary<string, string>
			{
				{ "fire", "Fire Rope" }
			};
		}
	}

	private void EnsureVisuals()
	{
		if ( !_ropeVisualObj.IsValid() )
		{
			_ropeVisualObj = new GameObject( true, "NinjaRopeLine" );
			_ropeVisualObj.Tags.Add( "tool" );
			_ropeLine = _ropeVisualObj.Components.Create<LineRenderer>();
			_ropeLine.Texturing = _ropeLine.Texturing with
			{
				Material = Material.Load( "materials/effects/rope/rope_a.vmat" ),
				WorldSpace = true,
				UnitsPerTexture = 10f
			};
			_ropeLine.Width = 2.6f;
			_ropeLine.UseVectorPoints = true;
			_ropeLine.Opaque = true;
			_ropeLine.Lighting = false;
			_ropeLine.CastShadows = false;
			_ropeLine.VectorPoints = new List<Vector3>();
		}

		if ( !_hookVisualObj.IsValid() )
		{
			_hookVisualObj = new GameObject( true, "NinjaRopeHook" );
			_hookVisualObj.Tags.Add( "tool" );
			_hookRenderer = _hookVisualObj.Components.Create<ModelRenderer>();
			_hookRenderer.Model = Model.Load( "models/tools/ninjarope/ninjarope_hook.vmdl" );
		}
	}

	private void HideVisuals()
	{
		if ( _ropeVisualObj.IsValid() )
			_ropeVisualObj.Enabled = false;
		if ( _hookVisualObj.IsValid() )
			_hookVisualObj.Enabled = false;
	}

	private void CleanupVisuals()
	{
		if ( _ropeVisualObj.IsValid() )
			_ropeVisualObj.Destroy();
		if ( _hookVisualObj.IsValid() )
			_hookVisualObj.Destroy();
	}

	private void UpdateVisuals()
	{
		var grub = EffectiveGrub;
		if ( State == RopeState.Idle || !Equipment.IsValid() || !grub.IsValid() )
		{
			HideVisuals();
			return;
		}

		EnsureVisuals();

		_ropeVisualObj.Enabled = true;
		_hookVisualObj.Enabled = true;

		_hookVisualObj.WorldPosition = HookPosition;
		_hookVisualObj.WorldRotation = HookRotation;

		var grubEnd = GetVisualGrubRopeEnd( grub );

		_ropeLine.VectorPoints.Clear();
		if ( State == RopeState.Attached && SyncAnchorPoints.Count > 0 )
		{
			for ( int i = 0; i < SyncAnchorPoints.Count; i++ )
			{
				_ropeLine.VectorPoints.Add( SyncAnchorPoints[i] );
			}
		}
		else
		{
			_ropeLine.VectorPoints.Add( HookPosition );
		}

		_ropeLine.VectorPoints.Add( grubEnd );
	}

	private Vector3 GetVisualGrubRopeEnd( Grub grub )
	{
		if ( !IsHangingWithItem && Equipment.IsValid() && Equipment.Deployed && Equipment.Model.IsValid() && Equipment.Model.Enabled )
		{
			var muzzle = Equipment.Model.GetAttachment( "muzzle" );
			if ( muzzle.HasValue )
				return muzzle.Value.Position.WithY( PlaneY );
		}

		return GetGrubAnchorPosition( grub );
	}

	private static Vector3 GetGrubAnchorPosition( Grub grub )
	{
		return (grub.WorldPosition + Vector3.Up * GrubAnchorHeight).WithY( PlaneY );
	}

	private static Vector3 GetAimDirection( Grub grub )
	{
		var dir = (grub.PlayerController.EyeRotation.Forward * grub.PlayerController.Facing).WithY( 0f );
		if ( dir.IsNearZeroLength )
			dir = new Vector3( grub.PlayerController.Facing, 0f, 0.5f );
		return dir.Normal;
	}

	private SceneTraceResult TraceTerrain( Vector3 from, Vector3 to, Grub grub, float radius )
	{
		var trace = Scene.Trace.Ray( from, to )
			.WithoutTags( "player", "tool", "projectile", "crate" )
			.IgnoreGameObjectHierarchy( grub.GameObject )
			.IgnoreGameObjectHierarchy( GameObject );

		if ( radius > 0f )
			trace = trace.Radius( radius );

		return trace.Run();
	}

	private float GetWrappedSegmentsLength()
	{
		float total = 0f;
		for ( int i = 1; i < SyncAnchorPoints.Count; i++ )
		{
			total += Vector3.DistanceBetween( SyncAnchorPoints[i - 1], SyncAnchorPoints[i] );
		}
		return total;
	}

	private static float Cross2D( Vector3 a, Vector3 b )
	{
		return a.x * b.z - a.z * b.x;
	}

	[Rpc.Broadcast]
	private void PlayShootSoundRpc( Vector3 position )
	{
		Sound.Play( "generic_throw", position );
	}

	[Rpc.Broadcast]
	private void PlayLatchSoundRpc( Vector3 position )
	{
		var handle = Sound.Play( "generic_impact", position );
		if ( handle.IsValid() )
		{
			handle.Pitch = 0.85f;
		}
	}

	[Rpc.Broadcast]
	private void PlayReleaseSoundRpc( Vector3 position )
	{
		Sound.Play( "parachute_disengage", position );
	}
}
