using Grubs.Equipment.Weapons;
using Grubs.Pawn;
using Grubs.UI.Components;

namespace Grubs.Systems.Pawn.Grubs.Controller;

[Title( "Grubs - Player Controller" ), Category( "Grubs" )]
public sealed partial class GrubPlayerController : Component
{
	[Property] public required GameObject Body { get; set; }
	[Property] public required GameObject Head { get; set; }
	[Property] public required GrubAnimator Animator { get; set; }
	[Property] public required Grub Grub { get; set; }
	[Property] public required GrubCharacterController CharacterController { get; set; }

	[Property] public Vector3 Gravity { get; set; } = new( 0, 0, 800 );
	[Property] public float WishSpeed { get; set; } = 80f;

	private bool IsBotOwner => Grub.IsValid() && Grub.Owner.IsValid() && Grub.Owner.IsBot;
	private PlayerInput OwnerInput => Grub.IsValid() && Grub.Owner.IsValid() ? Grub.Owner.PlayerInput : null;

	public float MouseLookInput => !IsBotOwner && Input.Down( "precision_aim" ) ? Mouse.Delta.y * -0.25f : 0f;
	public float MoveInput => ShouldAcceptInput() ? (OwnerInput?.AnalogMove.y ?? Input.AnalogMove.y) : 0f;

	public float LookInput => ShouldAcceptInput()
		? IsBotOwner
			? (OwnerInput?.BotLookInput ?? 0f)
			: (Input.UsingController ? -Input.GetAnalog( InputAnalog.RightStickY ) : Input.AnalogMove.x + MouseLookInput)
		: 0f;

	[Sync] public Angles LookAngles { get; set; }
	[Sync] public int Facing { get; set; } = 1;
	public int LastFacing { get; set; } = 1;
	[Sync] public Rotation EyeRotation { get; set; }
	[Sync] public bool IsChargingBackflip { get; set; }
	[Sync] public float BackflipCharge { get; set; }
	[Sync] public bool IsOnRope { get; set; }
	[Sync] public bool IsParachuting { get; set; }
	[Sync] public bool ExternalMovement { get; set; }
	[Sync] public bool SuppressFallDamage { get; set; }
	public bool IsGrounded => CharacterController.IsOnGround;
	public Vector3 Velocity => CharacterController.Velocity;

	protected override void OnUpdate()
	{
		if ( IsProxy )
			return;

		UpdateRotation();
		UpdateLookAngles();
		UpdateEyeRotation();
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy )
			return;

		if ( IsOnRope || IsParachuting )
		{
			LastGroundHeight = WorldPosition.z;
			FallVelocity = 0f;
			IsHardFalling = false;
			IsChargingBackflip = false;
			BackflipCharge = 0f;
			return;
		}

		if ( ExternalMovement )
		{
			if ( SuppressFallDamage )
			{
				LastGroundHeight = WorldPosition.z;
				FallVelocity = 0f;
				IsHardFalling = false;
			}
			else
			{
				UpdateFallVelocity();
			}

			IsChargingBackflip = false;
			BackflipCharge = 0f;
			return;
		}

		UpdateJump();
		UpdateBackflip();
		UpdateFallVelocity();

		if ( IsGrounded )
		{
			var wishVel = GetWishVelocity();

			CharacterController.SetVelocity( CharacterController.Velocity.WithZ( 0f ) );
			CharacterController.Accelerate( wishVel );
			CharacterController.ApplyFriction( 4f, 100f );
		}
		else
		{
			CharacterController.SetVelocity( Velocity - Gravity * Time.Delta * 0.5f );
			CharacterController.ApplyFriction( 0.1f );
		}

		CharacterController.Move();

		if ( !IsGrounded )
			CharacterController.SetVelocity( Velocity - Gravity * Time.Delta * 0.5f );
	}

	private void UpdateRotation()
	{
		if ( IsOnRope || IsParachuting || ExternalMovement || IsChargingBackflip )
			return;

		var canTurnMidAir = Grub.ActiveEquipment.IsValid()
			&& Grub.ActiveEquipment.Components.Get<NinjaRopeWeapon>() is not null;

		if ( !IsGrounded && !canTurnMidAir )
			return;

		WorldRotation = MoveInput switch
		{
			< 0 => Rotation.Identity,
			> 0 => Rotation.From( 0, 180, 0 ),
			_ => WorldRotation
		};
	}

	private void UpdateLookAngles()
	{
		if ( IsOnRope || IsParachuting || ExternalMovement )
			return;

		if ( Grub.ActiveEquipment.IsValid() && Grub.ActiveEquipment.Components.TryGet<Weapon>( out var weapon ) )
		{
			if ( !weapon.IsValid() || weapon.IsCharging )
				return;
		}

		var nextFacing = WorldRotation.z <= 0 ? -1 : 1;

		var look = (LookAngles + LookInput * nextFacing * Time.Delta * 60f).Normal;
		LookAngles = look.WithPitch( look.pitch.Clamp( -80f, 75f ) )
			.WithRoll( 0f )
			.WithYaw( 0f );

		if ( nextFacing != LastFacing )
			LookAngles = LookAngles.WithPitch( LookAngles.pitch * -1 );

		LastFacing = nextFacing;
	}

	private void UpdateEyeRotation()
	{
		Facing = WorldRotation.z <= 0 ? 1 : -1;
		EyeRotation = LookAngles.ToRotation();
	}

	private void UpdateJump()
	{
		if ( IsChargingBackflip || !IsGrounded || !ShouldAcceptMoveInput() )
			return;

		if ( OwnerInput?.ConsumeJumpPressed() ?? Input.Pressed( "jump" ) )
		{
			CharacterController.SetVelocity( new Vector3( Facing * 175f, 0f, 220f ) );
			CharacterController.ReleaseFromGround();
			Animator.TriggerJump();
		}
	}

	private void UpdateBackflip()
	{
		if ( !IsGrounded || !ShouldAcceptInput() )
		{
			IsChargingBackflip = false;
			BackflipCharge = 0f;
		}

		var backflipDown = OwnerInput?.BackflipDown ?? Input.Down( "backflip" );
		if ( !backflipDown && IsChargingBackflip )
			DoBackflip();

		if ( backflipDown && IsGrounded && ShouldAcceptMoveInput() )
		{
			IsChargingBackflip = true;
			BackflipCharge += 0.02f;
			BackflipCharge = BackflipCharge.Clamp( 0f, 1f );
		}
	}

	private void DoBackflip()
	{
		CharacterController.SetVelocity(
			new Vector3( -Facing * (12.5f + 45f * BackflipCharge), 0f, 200f + 220f * BackflipCharge ) );
		CharacterController.ReleaseFromGround();
		Animator.TriggerBackflip();
		IsChargingBackflip = false;
		BackflipCharge = 0f;
	}

	private Vector3 GetWishVelocity()
	{
		if ( !ShouldAcceptMoveInput() || IsChargingBackflip )
			return 0f;

		var result = new Vector3().WithX( -MoveInput );
		var inSpeed = result.Length.Clamp( 0f, 1f );

		result.z = 0f;

		result = result.Normal * inSpeed;
		result *= WishSpeed;

		return result;
	}

	public bool ShouldShowWeapon()
	{
		if ( !Grub.IsValid() )
			return false;

		if ( !Grub.ActiveEquipment.IsValid() )
			return false;

		var showWhileMoving = false;
		if ( Grub.ActiveEquipment is { } equipment )
		{
			if ( equipment.Ammo == 0 )
				return false;

			if ( equipment.Components.Get<Weapon>() is { } weapon )
			{
				if ( weapon.CanFireWhileMoving )
					showWhileMoving = true;

				if ( weapon.ForceHideWeapon )
					return false;
			}
		}

		return (Velocity.IsNearlyZero( 2.5f ) && IsGrounded || IsOnRope || showWhileMoving) && !IsChargingBackflip;
	}

	public bool ShouldAcceptMoveInput()
	{
		var equipment = Grub.ActiveEquipment;
		if ( equipment is null )
			return ShouldAcceptInput();
		if ( !equipment.Components.TryGet( out Weapon weapon ) )
			return ShouldAcceptInput();
		return ShouldAcceptInput() && ((!weapon.IsFiring && !weapon.IsCharging) || weapon.CanFireWhileMoving);
	}

	public bool ShouldAcceptInput()
	{
		if ( IsProxy || !Grub.IsValid() )
			return false;

		if ( !Grub.IsActive() )
			return false;

		if ( !IsBotOwner && Input.UsingController && Cursor.IsEnabled() )
			return false;
		
		return true;
	}
}
