using Grubs.Equipment;
using Grubs.Equipment.Weapons;
using Grubs.Systems.Pawn.Grubs;
using GrubPlayerController = Grubs.Systems.Pawn.Grubs.Controller.GrubPlayerController;

namespace Grubs.Pawn;

[Title( "Grubs - Animator" ), Category( "Grubs" )]
public sealed class GrubAnimator : Component
{
	[Property] public Grub Grub { get; set; }
	[Property] public SkinnedModelRenderer GrubRenderer { get; set; }
	[Property] public GrubPlayerController Controller { get; set; }

	[Sync] public bool IsOnJetpack { get; set; }
	[Sync] public float JetpackDir { get; set; }

	public bool Thinking { get; set; }
	private float Incline { get; set; }
	private Vector3 LookTarget { get; set; }

	protected override void OnUpdate()
	{
		if ( !Grub.IsValid() || !GrubRenderer.IsValid() || !Controller.IsValid() )
			return;

		var animation = GrubRenderer.Animation.Parameters;

		animation.Set( "aimangle", Controller.EyeRotation.Pitch() * -Controller.Facing );
		animation.Set( "grounded", Controller.ExternalMovement || Controller.IsGrounded );
		animation.Set( "velocity", Controller.ExternalMovement ? 0f : Controller.Velocity.Length );
		animation.Set( "bot_thinking", Thinking );
		animation.Set( "heightdiff", Controller.IsOnRope ? 15f : 0f );
		animation.Set( "jetpack_active", IsOnJetpack );
		var jetpackDir = animation.TryGetFloat( "jetpack_dir", out var currentJetpackDir ) ? currentJetpackDir : 0f;
		animation.Set( "jetpack_dir", MathX.Lerp( jetpackDir, JetpackDir, Time.Delta * 5f ) );

		var holdPose = HoldPose.None;
		if ( Grub.ActiveEquipment.IsValid() && Controller.ShouldShowWeapon() && Grub.IsActive() )
			holdPose = Grub.ActiveEquipment.HoldPose;

		animation.Set( "holdpose", holdPose.ToString() );

		var lowHp = animation.TryGetBool( "lowhp", out var currentLowHp ) && currentLowHp;
		var shouldLookAt = Controller.IsGrounded && (Grub.ActiveEquipment is null || !Controller.ShouldShowWeapon())
												 && !lowHp
												 && !Controller.IsChargingBackflip;

		var holdingWeaponOnRope = Controller.IsOnRope
			&& Grub.ActiveEquipment.IsValid()
			&& !Grub.ActiveEquipment.Components.Get<NinjaRopeWeapon>().IsValid();

		var shouldHideHands = Controller.Velocity.Length > 0 && !Controller.IsChargingBackflip && !IsOnJetpack && !Controller.IsParachuting && !Controller.IsOnRope && !Controller.ExternalMovement && (Grub.ActiveEquipment.IsValid() && Grub.ActiveEquipment.GetComponent<Weapon>()?.CanFireWhileMoving != true);

		GrubRenderer.SetBodyGroup( "hide_hands", shouldHideHands ? 1 : 0 );

		animation.Set( "onrope", Controller.IsOnRope && !holdingWeaponOnRope );

		var lookAtWeight = animation.TryGetFloat( "lookatweight", out var currentLookAtWeight ) ? currentLookAtWeight : 0f;
		animation.Set( "lookatweight",
			MathX.Lerp( lookAtWeight, shouldLookAt ? 1f : 0f,
				Time.Delta * 12f ) );

		LookTarget = Vector3.Lerp( LookTarget, new Vector3( 3f, 4f * -Controller.Facing, 0f ), Time.Delta * 5f );

		animation.Set( "looktarget", LookTarget );

		var tr = Scene.Trace
			.Ray(
				Controller.WorldPosition
				+ Controller.WorldRotation.Forward * 4f
				+ Controller.WorldRotation.Up * 10f,
				Controller.WorldPosition + Controller.WorldRotation.Down * 128 )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();
		Incline = MathX.Lerp( Incline, Controller.WorldRotation.Forward.Angle( tr.Normal ) - 90f, Time.Delta * 12f );
		animation.Set( "incline", Incline );
		animation.Set( "backflip_charge", Controller.BackflipCharge );
		animation.Set( "hardfall", Controller.IsHardFalling );

		if ( Grub.Health.IsValid() )
		{
			animation.Set( "lowhp", (Grub.Health.CurrentHealth <= Grub.Health.MaxHealth / 4f) || Grub.IsPoisoned );
			animation.Set( "explode", Grub.Health.DeathInvoked );
			animation.Set( "sliding", Grub.Health.HasBeenDamaged && !Controller.Velocity.IsNearlyZero( 2.5f ) );
		}
	}

	[Rpc.Broadcast]
	public void TriggerJump()
	{
		Sound.Play( "grub_jump", WorldPosition );
	}

	[Rpc.Broadcast]
	public void TriggerBackflip()
	{
		Sound.Play( "grub_backflip", WorldPosition );
		GrubRenderer.Animation.Parameters.TryTrigger( "backflip" );
	}

	[Rpc.Broadcast]
	public void Fire()
	{
		GrubRenderer.Animation.Parameters.TryTrigger( "fire" );
	}

	[Rpc.Broadcast]
	public void Punch( int value )
	{
		var id = Math.Clamp( value, 0, 3 ) + 1;
		GrubRenderer.Animation.Parameters.Set( "punch_combo", id.ToString() );
	}
}
