// Optional bot support for the Potato Gun. Deriving from BotEquipmentBehaviour lets BotTactics
// plan attacks with this weapon; without this component bots would skip it entirely.
using System;
using Grubs.Bots.Addons;
using Grubs.Bots.Combat;

public sealed class PotatoGunBot : BotEquipmentBehaviour
{
	public override AimSolution SolveBotAttack( BotWeaponSolveContext context )
	{
		if ( context.Shooter is null || context.PrimaryTarget is null || !context.PrimaryTarget.IsValid() )
			return default;

		var from = BotBallistics.GetGrubCenterAt( context.Shooter, context.StandPosition );
		var to = BotBallistics.GetGrubCenter( context.PrimaryTarget );
		var delta = (to - from).WithY( 0f );
		var distance = delta.Length;

		if ( distance < 1f )
			return default;

		// Rough ballistic estimate; authors with custom physics should use their own solver.
		var facing = delta.x >= 0f ? 1 : -1;
		var elevationDeg = Math.Clamp( 48f - distance * 0.012f, 20f, 60f );
		var elevationRad = elevationDeg * MathF.PI / 180f;
		var direction = new Vector3( facing * MathF.Cos( elevationRad ), 0f, MathF.Sin( elevationRad ) );
		var pitch = BotBallistics.DirectionToControllerPitch( direction, facing );
		var charge = (int)Math.Clamp( 35f + distance * 0.11f, 25f, 100f );

		var targetHealth = context.PrimaryTarget.Health;
		var estimatedDamage = targetHealth.IsValid() ? targetHealth.CurrentHealth * 0.85f : 40f;

		return new AimSolution(
			Valid: true,
			Facing: facing,
			TargetPitch: pitch,
			TargetCharge: charge,
			CursorTarget: to,
			AirstrikeDirection: Vector3.Zero,
			ImpactPoint: to,
			ExpectedEnemyDamage: estimatedDamage,
			ExpectedSelfDamage: 0f,
			ExpectedFriendlyDamage: 0f,
			WaterKillScore: 0f,
			KillsAnyEnemy: targetHealth.IsValid() && estimatedDamage >= targetHealth.CurrentHealth
		);
	}
}
