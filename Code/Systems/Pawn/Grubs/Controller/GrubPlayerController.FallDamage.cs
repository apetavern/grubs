using Grubs.Common;
using Grubs.Equipment.Tools;
using Grubs.Equipment.Weapons;

namespace Grubs.Systems.Pawn.Grubs.Controller;

public partial class GrubPlayerController
{
	public static float FallVelocityDamageThreshold => MathF.Sqrt( 2 * 800f * 15 * 12 );
	public static float FallVelocityFatalThreshold => MathF.Sqrt( 2 * 800f * 50 * 12 );
	public static float FallDistanceThreshold => 50f;
	public static float FallPunchThreshold => 300f;
	public static float FallDamage => 100f / (FallVelocityFatalThreshold - FallVelocityDamageThreshold);
	public static float FallDamageModifier => 0.13f;

	public float LastGroundHeight { get; set; }

	[Sync] public bool IsHardFalling { get; set; }
	public float FallVelocity { get; set; }

	private void UpdateFallVelocity()
	{
		if ( SuppressFallDamage || IsParachuting )
		{
			FallVelocity = 0f;
			IsHardFalling = false;
			return;
		}

		FallVelocity = -Velocity.z;
		IsHardFalling = !IsGrounded && FallVelocity > FallVelocityDamageThreshold;

		if ( !IsGrounded && !IsOnRope && !ExternalMovement && Grub.IsValid() && Grub.IsActive() )
		{
			TryAutoDeployParachute();
		}
	}

	private void TryAutoDeployParachute()
	{
		if ( LastGroundHeight - WorldPosition.z < 35f )
			return;

		// 1. If Parachute is already equipped, deploy early before fall damage threshold.
		if ( Grub.ActiveEquipment.IsValid()
		     && Grub.ActiveEquipment.Components.TryGet<ParachuteTool>( out var equippedChute )
		     && equippedChute.IsValid() )
		{
			if ( FallVelocity >= FallVelocityDamageThreshold * 0.60f )
			{
				equippedChute.TryAutoDeploy();
			}
			return;
		}

		// 2. Passive safety auto-deploy: if falling fast enough to take fall damage on your own turn
		//    and you have a Parachute in inventory (without an active weapon firing), pop it automatically!
		if ( FallVelocity < FallVelocityDamageThreshold * 0.85f )
			return;

		var owner = Grub.Owner;
		if ( !owner.IsValid() || owner.HasFiredThisTurn || !owner.Inventory.IsValid() )
			return;

		if ( Grub.ActiveEquipment.IsValid() && Grub.ActiveEquipment.Components.TryGet<Weapon>( out var activeWeapon ) && activeWeapon.IsValid() )
		{
			if ( (activeWeapon.IsFiring && !activeWeapon.CanSwapDuringUse) || activeWeapon.IsCharging || (activeWeapon.TimesUsed > 0 && !activeWeapon.CanSwapAfterUse) )
				return;
		}

		var parachuteEquipment = owner.Inventory.Equipment.FirstOrDefault( e =>
			e.IsValid()
			&& e.Ammo != 0
			&& e.Components.Get<ParachuteTool>().IsValid() );

		if ( !parachuteEquipment.IsValid() )
			return;

		owner.Inventory.EquipItem( parachuteEquipment );
		var chute = parachuteEquipment.Components.Get<ParachuteTool>();
		chute?.TryAutoDeploy();
	}

	public void CheckFallDamage()
	{
		if ( SuppressFallDamage )
			return;

		if ( FallVelocity < FallPunchThreshold )
			return;

		if ( LastGroundHeight - WorldPosition.z < FallDistanceThreshold )
			return;
		
		Log.Info( $"Fall Velocity: {FallVelocity}, Threshold: {FallVelocityDamageThreshold}" );

		if ( FallVelocity < FallVelocityDamageThreshold )
			return;
		
		ApplyFallDamage();
	}

	private void ApplyFallDamage()
	{
		var fallDamage = (FallVelocity - FallVelocityDamageThreshold) * FallDamage * FallDamageModifier;
		var health = GameObject.Components.Get<Health>();
		
		Log.Info( fallDamage );
		
		if ( health.IsValid() )
			health.TakeDamage( GrubsDamageInfo.FromFall( fallDamage, Grub.Id, Grub.Name ) );
	}
}
