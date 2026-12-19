// Ballistic bot solver for the Potato Gun. Simulates PhysicsProjectile gravity, wind and
// terrain occlusion so bots aim cleanly instead of firing into nearby walls.
using System;
using Grubs.Bots.Addons;
using Grubs.Bots.Combat;

public sealed class PotatoGunBot : BotEquipmentBehaviour
{
	private const float ProjectileSpeed = 850f;
	private const float ProjectileMass = 57f;
	private const float ExplosionRadius = 100f;
	private const float ExplosionDamage = 48f;
	private const float StepDt = 0.05f;
	private const int MaxSteps = 72;

	public override AimSolution SolveBotAttack( BotWeaponSolveContext context )
	{
		if ( context.Scene is null || context.Shooter is null || context.PrimaryTarget is null || !context.PrimaryTarget.IsValid() )
			return default;

		var from = BotBallistics.GetGrubCenterAt( context.Shooter, context.StandPosition );
		var targetCenter = BotBallistics.GetGrubCenter( context.PrimaryTarget );
		var facing = targetCenter.x >= from.x ? 1 : -1;
		var gravity = context.Scene.PhysicsWorld.Gravity.WithY( 0f );
		var windAccel = new Vector3( context.Wind * 7500f / ProjectileMass, 0f, 0f );

		var best = default( AimSolution );
		var bestScore = float.NegativeInfinity;

		int[] charges = { 30, 45, 60, 75, 90, 100 };
		float[] elevations = { -15f, 0f, 15f, 25f, 35f, 45f, 55f, 65f };

		foreach ( var elevDeg in elevations )
		{
			var rad = elevDeg * MathF.PI / 180f;
			var dir = new Vector3( facing * MathF.Cos( rad ), 0f, MathF.Sin( rad ) ).Normal;
			var startPos = from + dir * 24f;

			foreach ( var charge in charges )
			{
				var speed = (charge * ProjectileSpeed) / ProjectileMass;
				var vel = dir * speed;
				var pos = startPos;
				Vector3? impact = null;

				for ( var step = 0; step < MaxSteps; step++ )
				{
					vel += (gravity + windAccel) * StepDt;
					var next = pos + vel * StepDt;

					var tr = context.Scene.Trace.Ray( pos, next )
						.WithAnyTags( "solid", "player" )
						.IgnoreGameObjectHierarchy( context.Shooter.GameObject )
						.Radius( 5f )
						.Run();

					if ( tr.Hit )
					{
						impact = tr.EndPosition;
						break;
					}

					pos = next;
					if ( pos.z < -200f )
						break;
				}

				if ( !impact.HasValue )
					continue;

				var hit = impact.Value;
				var enemyDmg = 0f;
				var friendlyDmg = 0f;
				var killsEnemy = false;

				var selfDist = Vector3.DistanceBetween( hit, from );
				var selfDmg = selfDist < ExplosionRadius
					? ExplosionDamage * (1f - MathF.Pow( selfDist / ExplosionRadius, 2f ).Clamp( 0f, 1f ))
					: 0f;

				if ( selfDmg > 15f )
					continue;

				foreach ( var enemy in context.Enemies )
				{
					if ( !enemy.IsValid() )
						continue;

					var d = Vector3.DistanceBetween( hit, BotBallistics.GetGrubCenter( enemy ) );
					if ( d > ExplosionRadius * 1.15f )
						continue;

					var f = (1f - MathF.Pow( (d / ExplosionRadius).Clamp( 0f, 1f ), 2f )).Clamp( 0f, 1f );
					var dmg = ExplosionDamage * f + 12f; // bonus for cluster spudlets
					enemyDmg += dmg;
					if ( enemy.Health.IsValid() && dmg >= enemy.Health.CurrentHealth )
						killsEnemy = true;
				}

				if ( enemyDmg < 10f )
					continue;

				foreach ( var ally in context.Friendlies )
				{
					if ( !ally.IsValid() || ally == context.Shooter )
						continue;

					var d = Vector3.DistanceBetween( hit, BotBallistics.GetGrubCenter( ally ) );
					if ( d > ExplosionRadius )
						continue;

					var f = 1f - MathF.Pow( d / ExplosionRadius, 2f ).Clamp( 0f, 1f );
					friendlyDmg += ExplosionDamage * f;
				}

				var score = enemyDmg - selfDmg * 2.2f - friendlyDmg * 1.8f + (killsEnemy ? 40f : 0f);
				if ( score <= bestScore )
					continue;

				bestScore = score;
				var pitch = BotBallistics.DirectionToControllerPitch( dir, facing );
				best = new AimSolution(
					Valid: true,
					Facing: facing,
					TargetPitch: pitch,
					TargetCharge: charge,
					CursorTarget: hit,
					AirstrikeDirection: Vector3.Zero,
					ImpactPoint: hit,
					ExpectedEnemyDamage: enemyDmg,
					ExpectedSelfDamage: selfDmg,
					ExpectedFriendlyDamage: friendlyDmg,
					WaterKillScore: 0f,
					KillsAnyEnemy: killsEnemy
				);
			}
		}

		return best;
	}
}
