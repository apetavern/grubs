using Grubs.Bots.Navigation;
using Grubs.Equipment;
using Grubs.Equipment.Weapons;
using Grubs.Systems.Pawn.Grubs;
using Grubs.Systems.Wind;
using Grubs.Terrain;

namespace Grubs.Bots.Combat;

public readonly record struct AimSolution(
	bool Valid,
	int Facing,
	float TargetPitch,
	int TargetCharge,
	Vector3 CursorTarget,
	Vector3 AirstrikeDirection,
	Vector3 ImpactPoint,
	float ExpectedEnemyDamage,
	float ExpectedSelfDamage,
	float ExpectedFriendlyDamage,
	float WaterKillScore,
	bool KillsAnyEnemy
);

/// <summary>
/// Physics-accurate ballistics and damage evaluator for every Grubs weapon category.
/// Mirrors ArcTrace (Bazooka), PhysicsProjectile + Wind (Grenades/Missiles), HitScan (including Gibgun wallbang),
/// Targeting/Sky-Drop (Airstrike, Bunker Buster, Concrete Garry, Homing Bazooka), Melee knockback, Droppables, and Spray.
/// </summary>
public static class BotBallistics
{
	private const float Gravity = 800f;
	private const float PlayPlaneY = TerrainNavGraph.PlayPlaneY;

	/// <summary>
	/// Returns the dynamic world-space center-mass of a grub from its physics hitbox bounds
	/// (falling back to character controller / renderer bounds) so aiming never targets the feet origin.
	/// </summary>
	public static Vector3 GetGrubCenter( Grub grub )
	{
		if ( !grub.IsValid() )
			return Vector3.Zero;

		if ( grub.PlayerController.IsValid() && grub.PlayerController.Body.IsValid() )
		{
			var bodyCollider = grub.PlayerController.Body.Components.Get<Collider>();
			if ( bodyCollider.IsValid() )
			{
				return bodyCollider.WorldTransform.PointToWorld( bodyCollider.LocalBounds.Center ).WithY( PlayPlaneY );
			}
		}

		if ( grub.CharacterController.IsValid() )
			return (grub.WorldPosition + grub.CharacterController.BoundingBox.Center).WithY( PlayPlaneY );

		if ( grub.Animator.IsValid() && grub.Animator.GrubRenderer.IsValid() )
			return grub.Animator.GrubRenderer.Bounds.Center.WithY( PlayPlaneY );

		return grub.WorldPosition.WithY( PlayPlaneY );
	}

	/// <summary>
	/// Returns the grub's dynamic center-mass offset applied to a candidate standing position.
	/// </summary>
	public static Vector3 GetGrubCenterAt( Grub grub, Vector3 standPos )
	{
		if ( !grub.IsValid() )
			return standPos.WithY( PlayPlaneY );

		var centerOffset = GetGrubCenter( grub ) - grub.WorldPosition.WithY( PlayPlaneY );
		return (standPos + centerOffset).WithY( PlayPlaneY );
	}

	public static float DirectionToControllerPitch( Vector3 dir, int facing )
	{
		var elevDeg = MathF.Atan2( dir.z, MathF.Abs( dir.x ) ) * (180f / MathF.PI);
		var pitch = facing == 1 ? -elevDeg : elevDeg;
		return pitch.Clamp( -80f, 75f );
	}

	public static Vector3 PitchToDirection( int facing, float pitchDeg )
	{
		var elevRad = (facing == 1 ? -pitchDeg : pitchDeg) * (MathF.PI / 180f);
		return new Vector3( facing * MathF.Cos( elevRad ), 0f, MathF.Sin( elevRad ) ).Normal;
	}

	public static AimSolution SolveWeapon(
		Scene scene,
		Grub shooter,
		Vector3 standPos,
		Grub primaryTarget,
		List<Grub> enemies,
		List<Grub> friendlies,
		Equipment.Equipment equipment,
		BotDifficultySettings diff,
		bool hasSafeRetreat )
	{
		if ( !equipment.IsValid() || !equipment.Data.IsValid() )
			return default;

		var weapon = equipment.Components.Get<Weapon>();
		if ( !weapon.IsValid() )
			return default;

		var name = equipment.Data.Name?.ToLowerInvariant() ?? "";
		var wind = GrubsConfig.WindEnabled && WindSystem.Instance.IsValid()
			? WindSystem.Instance.WindForce * diff.WindAwareness
			: 0f;

		// 1. Hitscan weapons (Revolver, Shotgun, Uzi, Minigun, Gibgun)
		if ( weapon is HitScanWeapon hitscan )
		{
			return SolveHitScan( scene, shooter, standPos, primaryTarget, enemies, friendlies, hitscan, name );
		}

		// 2. Melee weapons (Baseball Bat, Brass Knuckles)
		if ( weapon is MeleeWeapon || weapon is MultiHitMeleeWeapon )
		{
			return SolveMelee( scene, shooter, standPos, primaryTarget, enemies, weapon, name );
		}

		// 3. Targeting / Sky-drop weapons (Airstrike, Bunker Buster, Concrete Garry, Homing Bazooka)
		if ( weapon is TargetingWeapon targeting )
		{
			return SolveTargeting( scene, shooter, standPos, primaryTarget, enemies, friendlies, targeting, name, wind );
		}

		// 4. Remote detonate (Goat)
		if ( weapon is RemoteDetonateWeapon )
		{
			return SolveGoat( scene, shooter, standPos, primaryTarget, enemies, friendlies );
		}

		// 5. Charged Arc Projectile (Bazooka)
		if ( name.Contains( "bazooka" ) && !name.Contains( "homing" ) )
		{
			return SolveBazookaArc( scene, shooter, standPos, primaryTarget, enemies, friendlies, wind );
		}

		// 6. Droppables (Dynamite, Landmine)
		if ( name.Contains( "dynamite" ) || name.Contains( "landmine" ) || name.Contains( "mine" ) )
		{
			if ( !hasSafeRetreat )
				return default;

			return SolveDroppable( scene, standPos, primaryTarget, enemies, friendlies, name );
		}

		// 7. Continuous close-range sprays (Flamethrower, Gas Spray)
		if ( name.Contains( "flame" ) || name.Contains( "gas spray" ) || name.Contains( "gasthrower" ) )
		{
			return SolveSpray( scene, shooter, standPos, primaryTarget, enemies, friendlies, name );
		}

		// 8. Charged / Physics thrown projectiles (Grenade, Cluster, Banana Bomb, Petrol Bomb, Gas Grenade, Elemental Missile, MRL)
		if ( weapon.FiringType is FiringType.Charged || name.Contains( "elemental" ) || name.Contains( "rocket" ) || name.Contains( "mrl" ) )
		{
			return SolvePhysicsProjectile( scene, shooter, standPos, primaryTarget, enemies, friendlies, weapon, name, wind );
		}

		return default;
	}

	private static AimSolution SolveHitScan(
		Scene scene,
		Grub shooter,
		Vector3 standPos,
		Grub primaryTarget,
		List<Grub> enemies,
		List<Grub> friendlies,
		HitScanWeapon hitscan,
		string name )
	{
		var muzzle = GetGrubCenterAt( shooter, standPos );
		var targetPos = GetGrubCenter( primaryTarget );
		var delta = targetPos - muzzle;
		var dist = delta.Length;
		if ( dist < 10f || dist > hitscan.TraceDistance )
			return default;

		var dir = delta / dist;
		var facing = dir.x >= 0f ? 1 : -1;
		var pitch = DirectionToControllerPitch( dir, facing );

		// Check if terrain blocks LOS (Gibgun penetrates world!).
		var penetratesWorld = name.Contains( "gib" );
		if ( !penetratesWorld )
		{
			var tr = scene.Trace.Ray( muzzle, targetPos )
				.WithAnyTags( "solid", "terrain", "player" )
				.WithoutTags( "dead" )
				.IgnoreGameObjectHierarchy( shooter.GameObject )
				.Run();

			// If we hit solid/terrain instead of a player, the shot is blocked by a wall!
			if ( !tr.Hit || !tr.GameObject.Tags.Has( "player" ) )
				return default;
		}

		// Reject if a friendly grub is in the line of fire.
		foreach ( var ally in friendlies )
		{
			if ( !ally.IsValid() || ally == shooter )
				continue;
			var allyPos = GetGrubCenter( ally );
			if ( PointToSegmentDist( allyPos, muzzle, targetPos ) < 24f )
				return default;
		}

		// Estimate expected damage by weapon type & distance.
		float dmg;
		if ( name.Contains( "gib" ) )
		{
			dmg = 95f;
		}
		else if ( name.Contains( "shotgun" ) )
		{
			// 2 shots x 5 pellets x 5 dmg, falls off with distance due to spread.
			var hitRatio = (1f - dist / 1400f).Clamp( 0.25f, 1f );
			dmg = 50f * hitRatio;
		}
		else if ( name.Contains( "minigun" ) )
		{
			var hitRatio = (1f - dist / 1800f).Clamp( 0.3f, 0.85f );
			dmg = 70f * hitRatio;
		}
		else if ( name.Contains( "uzi" ) || name.Contains( "smg" ) )
		{
			var hitRatio = (1f - dist / 1600f).Clamp( 0.25f, 0.85f );
			dmg = 75f * hitRatio;
		}
		else // Revolver
		{
			dmg = 35f;
		}

		var waterBonus = EstimateKnockbackWaterBonus( scene, primaryTarget.WorldPosition, dir * 220f );
		var kills = dmg >= primaryTarget.Health.CurrentHealth;

		return new AimSolution(
			Valid: true,
			Facing: facing,
			TargetPitch: pitch,
			TargetCharge: 100,
			CursorTarget: Vector3.Zero,
			AirstrikeDirection: Vector3.Zero,
			ImpactPoint: targetPos,
			ExpectedEnemyDamage: dmg,
			ExpectedSelfDamage: 0f,
			ExpectedFriendlyDamage: 0f,
			WaterKillScore: waterBonus,
			KillsAnyEnemy: kills
		);
	}

	public static float GetMeleeReach( Weapon weapon )
	{
		if ( weapon is MultiHitMeleeWeapon multi )
			return MathF.Max( multi.HitDistance, 20f ) + 14f;
		if ( weapon is MeleeWeapon melee )
			return MathF.Max( melee.HitSize.x, 36f ) + 14f;
		return 36f;
	}

	private static AimSolution SolveMelee(
		Scene scene,
		Grub shooter,
		Vector3 standPos,
		Grub primaryTarget,
		List<Grub> enemies,
		Weapon weapon,
		string name )
	{
		var isBat = name.Contains( "bat" );
		var maxRange = GetMeleeReach( weapon );
		var muzzle = GetGrubCenterAt( shooter, standPos );
		var targetPos = GetGrubCenter( primaryTarget );
		var delta = targetPos - muzzle;
		var dist = delta.Length;
		if ( dist > maxRange || dist < 1f )
			return default;

		// Ensure no solid wall blocks the swing/punch.
		var losTr = scene.Trace.Ray( muzzle, targetPos )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( shooter.GameObject )
			.IgnoreGameObjectHierarchy( primaryTarget.GameObject )
			.Run();
		if ( losTr.Hit )
			return default;

		var dir = delta / dist;
		var facing = dir.x >= 0f ? 1 : -1;
		// Aim slightly upward for Baseball Bat to launch enemies over edges into water!
		var aimDir = isBat ? new Vector3( facing * 0.85f, 0f, 0.52f ).Normal : dir;
		var pitch = DirectionToControllerPitch( aimDir, facing );

		var dmg = isBat ? 40f : 78f; // Brass knuckles 3-hit combo: 16 + 22 + 40
		var knockVel = isBat ? aimDir * 512f : new Vector3( facing * 250f, 0f, 200f );
		var waterBonus = EstimateKnockbackWaterBonus( scene, primaryTarget.WorldPosition, knockVel ) * (isBat ? 1.6f : 1.1f);
		var kills = dmg >= primaryTarget.Health.CurrentHealth || waterBonus >= 80f;

		return new AimSolution(
			Valid: true,
			Facing: facing,
			TargetPitch: pitch,
			TargetCharge: 100,
			CursorTarget: Vector3.Zero,
			AirstrikeDirection: Vector3.Zero,
			ImpactPoint: targetPos,
			ExpectedEnemyDamage: dmg,
			ExpectedSelfDamage: 0f,
			ExpectedFriendlyDamage: 0f,
			WaterKillScore: waterBonus,
			KillsAnyEnemy: kills
		);
	}

	private static AimSolution SolveBazookaArc(
		Scene scene,
		Grub shooter,
		Vector3 standPos,
		Grub primaryTarget,
		List<Grub> enemies,
		List<Grub> friendlies,
		float windForce )
	{
		var muzzle = GetGrubCenterAt( shooter, standPos );
		var dx = primaryTarget.WorldPosition.x - standPos.x;
		var facing = dx >= 0f ? 1 : -1;

		var best = default( AimSolution );
		var bestScore = float.NegativeInfinity;

		// Coarse search over elevation angles and charge levels
		int[] charges = [30, 50, 70, 88, 100];
		for ( var elev = -45f; elev <= 75f; elev += 12f )
		{
			var pitch = facing == 1 ? -elev : elev;
			var dir = PitchToDirection( facing, pitch );

			foreach ( var charge in charges )
			{
				var candidate = EvaluateBazookaCandidate( scene, shooter, standPos, muzzle, dir, facing, pitch, charge, windForce, enemies, friendlies );
				if ( !candidate.Valid )
					continue;

				var score = ScoreImpact( candidate );
				if ( score > bestScore )
				{
					bestScore = score;
					best = candidate;
				}
			}
		}

		// Local refinement around the best coarse angle & charge
		if ( best.Valid )
		{
			var baseElev = facing == 1 ? -best.TargetPitch : best.TargetPitch;
			for ( var dElev = -9f; dElev <= 9f; dElev += 3f )
			{
				var pitch = (facing == 1 ? -(baseElev + dElev) : (baseElev + dElev)).Clamp( -80f, 75f );
				var dir = PitchToDirection( facing, pitch );
				for ( var dCharge = -10; dCharge <= 10; dCharge += 5 )
				{
					var charge = (best.TargetCharge + dCharge).Clamp( 15, 100 );
					var candidate = EvaluateBazookaCandidate( scene, shooter, standPos, muzzle, dir, facing, pitch, charge, windForce, enemies, friendlies );
					if ( !candidate.Valid )
						continue;

					var score = ScoreImpact( candidate );
					if ( score > bestScore )
					{
						bestScore = score;
						best = candidate;
					}
				}
			}
		}

		return best;
	}

	private static AimSolution EvaluateBazookaCandidate(
		Scene scene,
		Grub shooter,
		Vector3 standPos,
		Vector3 muzzle,
		Vector3 dir,
		int facing,
		float pitch,
		int charge,
		float windForce,
		List<Grub> enemies,
		List<Grub> friendlies )
	{
		// Exact mirror of ArcTrace.RunTowards in Code/Helpers/ArcSegment.cs
		// First check muzzle barrel clearance so we never fire straight into an adjacent wall.
		var barrelCheck = scene.Trace.Ray( muzzle, muzzle + dir * 34f )
			.Size( 5f )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( shooter.GameObject )
			.Run();
		if ( barrelCheck.Hit )
			return default;

		var pos = muzzle + dir * 16f;
		var vel = (charge * 0.5f) * -dir;
		var gravStep = scene.PhysicsWorld.Gravity * 0.001f;
		var windStep = new Vector3( windForce / 2f, 0f, 0f );

		var hitPos = pos;
		var hitSomething = false;

		for ( var i = 0; i < 160; i++ )
		{
			vel -= windStep;
			vel -= gravStep;
			var nextPos = (pos - vel).WithY( PlayPlaneY );

			var tr = scene.Trace.Ray( pos, nextPos )
				.Size( 4f )
				.WithAnyTags( "solid", "terrain", "player" )
				.WithoutTags( "dead" )
				.IgnoreGameObjectHierarchy( shooter.GameObject )
				.Run();

			if ( tr.Hit )
			{
				hitPos = tr.HitPosition.WithY( PlayPlaneY );
				hitSomething = true;
				break;
			}

			if ( nextPos.z <= 0f )
				return default;

			pos = nextPos;
		}

		if ( !hitSomething )
			return default;

		return BuildExplosionSolution( scene, standPos, shooter, facing, pitch, charge, Vector3.Zero, Vector3.Zero, hitPos, 50f, 100f, enemies, friendlies );
	}

	private static AimSolution SolvePhysicsProjectile(
		Scene scene,
		Grub shooter,
		Vector3 standPos,
		Grub primaryTarget,
		List<Grub> enemies,
		List<Grub> friendlies,
		Weapon weapon,
		string name,
		float windForce )
	{
		var muzzle = GetGrubCenterAt( shooter, standPos );
		var dx = primaryTarget.WorldPosition.x - standPos.x;
		var facing = dx >= 0f ? 1 : -1;

		// Match each weapon's real PhysicsProjectile stats
		float speed = 800f, mass = 57f, gravScale = 1f, blastDamage = 50f, blastRadius = 100f;
		bool explodeOnHit = false;
		float bounceDamping = 0.55f;
		bool isFixedCharge = weapon.FiringType != FiringType.Charged;

		if ( name.Contains( "banana" ) )
		{
			blastDamage = 95f; blastRadius = 165f; bounceDamping = 0.85f;
		}
		else if ( name.Contains( "cluster" ) )
		{
			blastDamage = 65f; blastRadius = 130f;
		}
		else if ( name.Contains( "petrol" ) )
		{
			speed = 1000f; blastDamage = 50f; blastRadius = 75f; explodeOnHit = true;
		}
		else if ( name.Contains( "gas" ) || name.Contains( "poison" ) )
		{
			blastDamage = 35f; blastRadius = 85f;
		}
		else if ( name.Contains( "elemental" ) )
		{
			speed = 200f; mass = 25f; gravScale = 0.2f; blastDamage = 35f; blastRadius = 60f; explodeOnHit = true;
		}
		else if ( name.Contains( "rocket" ) || name.Contains( "mrl" ) )
		{
			speed = 150f; mass = 25f; gravScale = 1f; blastDamage = 75f; blastRadius = 80f; explodeOnHit = true;
		}

		int[] charges = isFixedCharge ? [100] : [35, 60, 80, 100];
		var best = default( AimSolution );
		var bestScore = float.NegativeInfinity;

		for ( var elev = -20f; elev <= 75f; elev += 12f )
		{
			var pitch = facing == 1 ? -elev : elev;
			var dir = PitchToDirection( facing, pitch );

			foreach ( var charge in charges )
			{
				var hitPos = SimulatePhysicsFlight( scene, shooter, muzzle, dir, charge, speed, mass, gravScale, windForce, explodeOnHit, bounceDamping );
				if ( !hitPos.HasValue )
					continue;

				var candidate = BuildExplosionSolution( scene, standPos, shooter, facing, pitch, charge, Vector3.Zero, Vector3.Zero, hitPos.Value, blastDamage, blastRadius, enemies, friendlies );
				if ( !candidate.Valid )
					continue;

				var score = ScoreImpact( candidate );
				if ( score > bestScore )
				{
					bestScore = score;
					best = candidate;
				}
			}
		}

		return best;
	}

	private static Vector3? SimulatePhysicsFlight(
		Scene scene,
		Grub shooter,
		Vector3 muzzle,
		Vector3 dir,
		int charge,
		float speed,
		float mass,
		float gravScale,
		float windForce,
		bool explodeOnHit,
		float bounceDamping )
	{
		// Reject shots that immediately clip a wall right in front of the muzzle.
		var barrelCheck = scene.Trace.Ray( muzzle, muzzle + dir * 34f )
			.Size( 5f )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( shooter.GameObject )
			.Run();
		if ( barrelCheck.Hit )
			return null;

		var pos = muzzle + dir * 18f;
		var vel = dir * (charge * speed / MathF.Max( mass, 1f ));
		var windAccelX = (windForce * 7500f) / MathF.Max( mass, 1f );
		const float dt = 0.05f;
		var bounces = 0;

		for ( var step = 0; step < 80; step++ ) // 4.0 seconds fuse
		{
			vel.x += windAccelX * dt;
			vel.z -= Gravity * gravScale * dt;
			var nextPos = (pos + vel * dt).WithY( PlayPlaneY );

			var tr = scene.Trace.Ray( pos, nextPos )
				.Size( 4f )
				.WithAnyTags( "solid", "terrain", "player" )
				.WithoutTags( "dead" )
				.IgnoreGameObjectHierarchy( shooter.GameObject )
				.Run();

			if ( tr.Hit )
			{
				if ( explodeOnHit )
					return tr.HitPosition.WithY( PlayPlaneY );

				// Bounce & continue until fuse expires or velocity settles
				pos = (tr.HitPosition + tr.Normal * 5f).WithY( PlayPlaneY );
				vel = Vector3.Reflect( vel, tr.Normal ) * bounceDamping;
				bounces++;
				if ( bounces >= 4 || vel.Length < 45f )
					return pos;
			}
			else
			{
				pos = nextPos;
			}

			if ( pos.z <= 2f )
				return null;
		}

		return pos;
	}

	private static AimSolution SolveTargeting(
		Scene scene,
		Grub shooter,
		Vector3 standPos,
		Grub primaryTarget,
		List<Grub> enemies,
		List<Grub> friendlies,
		TargetingWeapon targeting,
		string name,
		float windForce )
	{
		var terrain = GrubsTerrain.Instance;
		var maxHeight = (terrain.IsValid() && terrain.WorldTextureHeight > 0 ? terrain.WorldTextureHeight : GrubsConfig.TerrainHeight) + 200f;
		var targetPos = GetGrubCenter( primaryTarget );

		// Measure overhead cover thickness using both top-down and bottom-up traces:
		// thin ceilings/crusts can still be blasted through by Airstrike/Concrete Garry,
		// while thick roofs/caves block them and call for Bunker Buster.
		var skyDown = scene.Trace.Ray( new Vector3( targetPos.x, PlayPlaneY, maxHeight ), targetPos )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( primaryTarget.GameObject )
			.Run();

		var ceilingThickness = 0f;
		var roofTopZ = targetPos.z;
		if ( skyDown.Hit && skyDown.HitPosition.z > targetPos.z + 24f )
		{
			roofTopZ = skyDown.HitPosition.z;
			var skyUp = scene.Trace.Ray( targetPos + Vector3.Up * 12f, new Vector3( targetPos.x, PlayPlaneY, maxHeight ) )
				.WithAnyTags( "solid", "terrain" )
				.IgnoreGameObjectHierarchy( primaryTarget.GameObject )
				.Run();

			var roofBottomZ = (!skyUp.StartedSolid && skyUp.Hit) ? skyUp.HitPosition.z : targetPos.z + 12f;
			ceilingThickness = MathF.Max( 0f, roofTopZ - roofBottomZ );
		}

		var hasOpenSkyForAirstrike = ceilingThickness <= 42f;
		var hasOpenSkyForGarry = ceilingThickness <= 75f;
		var isCoveredForBunkerBuster = ceilingThickness > 36f;

		// 1. Bunker Buster: shines when enemy is UNDER substantial terrain / roof!
		// Drills straight down from the sky and detonates when it reaches ProjectileTarget (the enemy grub itself).
		if ( name.Contains( "bunker" ) )
		{
			if ( !isCoveredForBunkerBuster )
				return default; // Save Bunker Buster for enemies under real cover!

			// Target the enemy grub's own position (slightly below feet into terrain if box-trace hits the grub,
			// so TargetingWeapon.CheckValidPlacement accepts it and the missile explodes right on the grub!).
			var cursor = primaryTarget.WorldPosition.WithY( PlayPlaneY );
			if ( shooter.CharacterController.IsValid() )
			{
				var checkBox = scene.Trace.Box( shooter.CharacterController.BoundingBox, cursor, cursor )
					.IgnoreGameObject( shooter.GameObject )
					.Run();
				if ( checkBox.Hit && !checkBox.GameObject.Tags.Contains( "terrain" ) )
				{
					// Shift slightly down into the terrain right beneath the enemy's feet so CanTargetTerrain passes.
					cursor = (primaryTarget.WorldPosition - Vector3.Up * 12f).WithY( PlayPlaneY );
				}
			}

			var sol = BuildExplosionSolution( scene, standPos, shooter, 1, 0f, 100, cursor, Vector3.Zero, targetPos, 45f, 100f, enemies, friendlies );
			if ( !sol.Valid )
				return default;
			return sol with { ExpectedEnemyDamage = sol.ExpectedEnemyDamage + 8f };
		}

		// 2. Airstrike: evaluate Forward (+X) and Backward (-X) 5-bomb carpet sweeps under open sky or thin ceiling.
		if ( name.Contains( "airstrike" ) )
		{
			if ( !hasOpenSkyForAirstrike )
				return default;

			// Find valid open-air cursor slightly above enemy (or above a thin ceiling crust).
			var cursor = new Vector3( targetPos.x, PlayPlaneY, MathF.Max( targetPos.z, roofTopZ ) + 36f );
			var best = default( AimSolution );
			var bestScore = float.NegativeInfinity;

			foreach ( var dir in new[] { Vector3.Forward, Vector3.Backward } )
			{
				var totalEnemyDmg = 0f;
				var totalSelfDmg = 0f;
				var totalFriendlyDmg = 0f;
				var totalWater = 0f;
				var kills = false;

				for ( var b = -2; b <= 2; b++ )
				{
					var dropX = targetPos.x + dir.x * (b * 65f) + windForce * 18f;
					var bombTr = scene.Trace.Ray( new Vector3( dropX, PlayPlaneY, maxHeight ), new Vector3( dropX, PlayPlaneY, 0f ) )
						.WithAnyTags( "solid", "terrain", "player" )
						.Run();
					if ( !bombTr.Hit )
						continue;

					var bombSol = BuildExplosionSolution( scene, standPos, shooter, 1, 0f, 100, cursor, dir, bombTr.HitPosition.WithY( PlayPlaneY ), 35f, 125f, enemies, friendlies );
					totalEnemyDmg += bombSol.ExpectedEnemyDamage;
					totalSelfDmg += bombSol.ExpectedSelfDamage;
					totalFriendlyDmg += bombSol.ExpectedFriendlyDamage;
					totalWater += bombSol.WaterKillScore * 0.5f;
					kills |= bombSol.KillsAnyEnemy;
				}

				if ( totalSelfDmg > 10f || totalFriendlyDmg > 20f || totalEnemyDmg < 15f )
					continue;

				var cand = new AimSolution( true, 1, 0f, 100, cursor, dir, targetPos, totalEnemyDmg, totalSelfDmg, totalFriendlyDmg, totalWater, kills );
				var score = ScoreImpact( cand );
				if ( score > bestScore )
				{
					bestScore = score;
					best = cand;
				}
			}

			return best;
		}

		// 3. Concrete Garry: massive bouncing vertical bomb under open sky or breakable ceiling.
		if ( name.Contains( "garry" ) || name.Contains( "concrete" ) )
		{
			if ( !hasOpenSkyForGarry )
				return default;

			var cursor = new Vector3( targetPos.x, PlayPlaneY, MathF.Max( targetPos.z, roofTopZ ) + 40f );
			return BuildExplosionSolution( scene, standPos, shooter, 1, 0f, 100, cursor, Vector3.Zero, targetPos, 90f, 180f, enemies, friendlies );
		}

		// 4. Homing Bazooka: requires full open sky above both shooter and target, plus a clear
		// pre-homing ballistic arc (~1.1s before homing engages) and unobstructed homing corridor.
		if ( name.Contains( "homing" ) )
		{
			return SolveHomingBazooka( scene, shooter, standPos, primaryTarget, enemies, friendlies, targetPos, ceilingThickness, maxHeight, windForce );
		}

		return default;
	}

	private static AimSolution SolveHomingBazooka(
		Scene scene,
		Grub shooter,
		Vector3 standPos,
		Grub primaryTarget,
		List<Grub> enemies,
		List<Grub> friendlies,
		Vector3 targetPos,
		float targetCeilingThickness,
		float maxHeight,
		float windForce )
	{
		// Reject targets under any roof, tunnel, or ceiling.
		if ( targetCeilingThickness > 0f )
			return default;

		var muzzle = GetGrubCenterAt( shooter, standPos );
		var dist = Vector3.DistanceBetween( muzzle, targetPos );
		if ( dist < 240f )
			return default;

		// Require full open sky directly above the target.
		var targetSky = scene.Trace.Ray( targetPos + Vector3.Up * 16f, new Vector3( targetPos.x, PlayPlaneY, maxHeight ) )
			.Size( 12f )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( primaryTarget.GameObject )
			.IgnoreGameObjectHierarchy( shooter.GameObject )
			.Run();
		if ( targetSky.Hit )
			return default;

		// Require full open sky directly above the shooter (no overhang/cave roof).
		var shooterSky = scene.Trace.Ray( muzzle + Vector3.Up * 16f, new Vector3( muzzle.x, PlayPlaneY, maxHeight ) )
			.Size( 12f )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( shooter.GameObject )
			.Run();
		if ( shooterSky.Hit )
			return default;

		// Cursor sits in open air just above the target.
		var cursor = (targetPos + Vector3.Up * 36f).WithY( PlayPlaneY );
		if ( shooter.CharacterController.IsValid() )
		{
			var cursorBox = scene.Trace.Box( shooter.CharacterController.BoundingBox, cursor, cursor )
				.WithAnyTags( "solid", "terrain" )
				.IgnoreGameObjectHierarchy( shooter.GameObject )
				.IgnoreGameObjectHierarchy( primaryTarget.GameObject )
				.Run();
			if ( cursorBox.Hit )
				return default;
		}

		// Ensure the target isn't wedged inside a narrow pocket/wall nook.
		Vector3[] pocketChecks =
		[
			Vector3.Forward * 80f,
			Vector3.Backward * 80f,
			Vector3.Up * 110f,
			(Vector3.Forward + Vector3.Up).Normal * 100f,
			(Vector3.Backward + Vector3.Up).Normal * 100f
		];
		foreach ( var offset in pocketChecks )
		{
			var tr = scene.Trace.Ray( cursor, cursor + offset )
				.Size( 8f )
				.WithAnyTags( "solid", "terrain" )
				.IgnoreGameObjectHierarchy( primaryTarget.GameObject )
				.IgnoreGameObjectHierarchy( shooter.GameObject )
				.Run();
			if ( tr.Hit )
				return default;
		}

		var facing = targetPos.x >= standPos.x ? 1 : -1;

		// Use steep upward angles (all inside [-80, 75] for both facings) and moderate charges
		// so the missile arcs cleanly into open sky instead of slamming into walls.
		float[] elevations = [72f, 64f, 56f];
		int[] charges = [42, 52, 62];

		foreach ( var elev in elevations )
		{
			var pitch = facing == 1 ? -elev : elev;
			var dir = PitchToDirection( facing, pitch );

			// Check straight barrel/launch clearance along both target angle and slightly flatter jitter angle.
			var jitterDir = PitchToDirection( facing, facing == 1 ? -(elev - 8f) : (elev - 8f) );
			var straightClear = scene.Trace.Ray( muzzle + dir * 16f, muzzle + dir * 480f )
				.Size( 14f )
				.WithAnyTags( "solid", "terrain" )
				.IgnoreGameObjectHierarchy( shooter.GameObject )
				.Run();
			var jitterClear = scene.Trace.Ray( muzzle + jitterDir * 16f, muzzle + jitterDir * 360f )
				.Size( 12f )
				.WithAnyTags( "solid", "terrain" )
				.IgnoreGameObjectHierarchy( shooter.GameObject )
				.Run();
			if ( straightClear.Hit || jitterClear.Hit )
				continue;

			foreach ( var charge in charges )
			{
				// Simulate conservative pre-homing flight (~1.1s for TimeBeforeHoming = 1.0s + margin).
				var lockPoint = SimulateHomingPreLock( scene, shooter, muzzle, dir, charge, windForce, 1.1f );
				if ( !lockPoint.HasValue )
					continue;

				// Also check the homing approach corridor from the lock point (and slightly lower to account
				// for the missile's wide turning radius) to the cursor so it won't clip a hill or ledge.
				var approachClear = scene.Trace.Ray( lockPoint.Value, cursor )
					.Size( 16f )
					.WithAnyTags( "solid", "terrain" )
					.IgnoreGameObjectHierarchy( shooter.GameObject )
					.IgnoreGameObjectHierarchy( primaryTarget.GameObject )
					.Run();
				if ( approachClear.Hit )
					continue;

				if ( lockPoint.Value.z > targetPos.z + 100f )
				{
					var midTurn = Vector3.Lerp( lockPoint.Value, cursor, 0.35f ) + Vector3.Down * 40f;
					var turnClearA = scene.Trace.Ray( lockPoint.Value, midTurn )
						.Size( 12f )
						.WithAnyTags( "solid", "terrain" )
						.IgnoreGameObjectHierarchy( shooter.GameObject )
						.IgnoreGameObjectHierarchy( primaryTarget.GameObject )
						.Run();
					var turnClearB = scene.Trace.Ray( midTurn, cursor )
						.Size( 12f )
						.WithAnyTags( "solid", "terrain" )
						.IgnoreGameObjectHierarchy( shooter.GameObject )
						.IgnoreGameObjectHierarchy( primaryTarget.GameObject )
						.Run();
					if ( turnClearA.Hit || turnClearB.Hit )
						continue;
				}

				return BuildExplosionSolution( scene, standPos, shooter, facing, pitch, charge, cursor, Vector3.Zero, targetPos, 30f, 100f, enemies, friendlies );
			}
		}

		return default;
	}

	private static Vector3? SimulateHomingPreLock(
		Scene scene,
		Grub shooter,
		Vector3 muzzle,
		Vector3 dir,
		int charge,
		float windForce,
		float duration )
	{
		const float speed = 700f;
		const float mass = 50f;
		const float linearDamping = 1f;
		const float dt = 0.08f;

		var pos = muzzle + dir * 18f;
		var vel = dir * (charge * speed / mass);
		var windAccelX = (windForce * 7500f) / mass;
		var steps = Math.Max( 1, (int)MathF.Ceiling( duration / dt ) );

		for ( var i = 0; i < steps; i++ )
		{
			vel.x += windAccelX * dt;
			vel.z -= Gravity * dt;
			vel *= MathF.Max( 0f, 1f - linearDamping * dt );
			var nextPos = (pos + vel * dt).WithY( PlayPlaneY );

			var tr = scene.Trace.Ray( pos, nextPos )
				.Size( 12f )
				.WithAnyTags( "solid", "terrain" )
				.IgnoreGameObjectHierarchy( shooter.GameObject )
				.Run();
			if ( tr.Hit || nextPos.z <= 24f )
				return null;

			pos = nextPos;
		}

		return pos;
	}

	private static AimSolution SolveGoat(
		Scene scene,
		Grub shooter,
		Vector3 standPos,
		Grub primaryTarget,
		List<Grub> enemies,
		List<Grub> friendlies )
	{
		var dx = primaryTarget.WorldPosition.x - standPos.x;
		var dist = MathF.Abs( dx );
		if ( dist < 90f || dist > 650f )
			return default;

		var facing = dx >= 0f ? 1 : -1;
		// Check immediate forward space isn't a sheer wall or instant water pit.
		var ahead = (standPos + new Vector3( facing * 48f, 0f, 24f )).WithY( PlayPlaneY );
		var wallTr = scene.Trace.Ray( (standPos + Vector3.Up * 24f).WithY( PlayPlaneY ), ahead )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( shooter.GameObject )
			.Run();
		if ( wallTr.Hit )
			return default;

		return BuildExplosionSolution( scene, standPos, shooter, facing, 0f, 100, Vector3.Zero, Vector3.Zero, primaryTarget.WorldPosition.WithY( PlayPlaneY ), 75f, 150f, enemies, friendlies );
	}

	private static AimSolution SolveDroppable(
		Scene scene,
		Vector3 standPos,
		Grub primaryTarget,
		List<Grub> enemies,
		List<Grub> friendlies,
		string name )
	{
		var isDynamite = name.Contains( "dynamite" );
		var radius = isDynamite ? 150f : 80f;
		var dmg = isDynamite ? 75f : 60f;

		var dist = Vector3.DistanceBetween( standPos, primaryTarget.WorldPosition );
		if ( dist > MathF.Min( radius * 0.65f, 82f ) )
			return default;

		// Ignore self-damage here because BotBrain immediately sprints away after dropping!
		var enemyDmg = 0f;
		var friendlyDmg = 0f;
		var waterScore = 0f;
		var kills = false;

		foreach ( var e in enemies )
		{
			if ( !e.IsValid() ) continue;
			var d = Vector3.DistanceBetween( standPos, e.WorldPosition );
			if ( d < radius )
			{
				var factor = 1f - d / radius;
				var ed = dmg * factor;
				enemyDmg += ed;
				if ( ed >= e.Health.CurrentHealth ) kills = true;

				var pushDir = (e.WorldPosition - standPos).WithY( 0f ).Normal;
				if ( pushDir.IsNearlyZero() ) pushDir = Vector3.Up;
				waterScore += EstimateKnockbackWaterBonus( scene, e.WorldPosition, (pushDir + Vector3.Up * 0.6f).Normal * (300f * factor) );
			}
		}

		foreach ( var f in friendlies )
		{
			if ( !f.IsValid() ) continue;
			var d = Vector3.DistanceBetween( standPos, f.WorldPosition );
			if ( d < radius && d > 8f )
				friendlyDmg += dmg * (1f - d / radius);
		}

		if ( enemyDmg < 22f || friendlyDmg > 18f )
			return default;

		var facing = primaryTarget.WorldPosition.x >= standPos.x ? 1 : -1;
		return new AimSolution( true, facing, 0f, 100, Vector3.Zero, Vector3.Zero, standPos, enemyDmg, 0f, friendlyDmg, waterScore, kills );
	}

	private static AimSolution SolveSpray(
		Scene scene,
		Grub shooter,
		Vector3 standPos,
		Grub primaryTarget,
		List<Grub> enemies,
		List<Grub> friendlies,
		string name )
	{
		var muzzle = GetGrubCenterAt( shooter, standPos );
		var targetPos = GetGrubCenter( primaryTarget );
		var delta = targetPos - muzzle;
		var dist = delta.Length;
		if ( dist > 230f || dist < 15f )
			return default;

		var tr = scene.Trace.Ray( muzzle, targetPos )
			.WithAnyTags( "solid", "terrain", "player" )
			.WithoutTags( "dead" )
			.IgnoreGameObjectHierarchy( shooter.GameObject )
			.Run();
		if ( !tr.Hit || !tr.GameObject.Tags.Has( "player" ) )
			return default;

		var facing = delta.x >= 0f ? 1 : -1;
		var aimDir = (delta.Normal + Vector3.Up * 0.22f).Normal;
		var pitch = DirectionToControllerPitch( aimDir, facing );
		var dmg = name.Contains( "flame" ) ? 45f : 30f;

		return new AimSolution( true, facing, pitch, 100, Vector3.Zero, Vector3.Zero, targetPos, dmg, 0f, 0f, 0f, dmg >= primaryTarget.Health.CurrentHealth );
	}

	private static AimSolution BuildExplosionSolution(
		Scene scene,
		Vector3 standPos,
		Grub shooter,
		int facing,
		float pitch,
		int charge,
		Vector3 cursorTarget,
		Vector3 airstrikeDir,
		Vector3 impactPos,
		float maxDamage,
		float radius,
		List<Grub> enemies,
		List<Grub> friendlies )
	{
		var enemyDmg = 0f;
		var selfDmg = 0f;
		var friendlyDmg = 0f;
		var waterScore = 0f;
		var kills = false;

		var selfDist = Vector3.DistanceBetween( GetGrubCenterAt( shooter, standPos ), impactPos );
		if ( selfDist < MathF.Max( radius * 0.85f, 65f ) )
		{
			// Too close to shooter — don't shoot walls right in front of our face!
			return default;
		}

		if ( selfDist < radius )
		{
			selfDmg = maxDamage * (1f - selfDist / radius);
		}

		// Never willingly blow ourselves up severely!
		if ( selfDmg > 15f )
			return default;

		foreach ( var e in enemies )
		{
			if ( !e.IsValid() ) continue;
			var ePos = GetGrubCenter( e );
			var d = Vector3.DistanceBetween( ePos, impactPos );
			if ( d < radius )
			{
				// Check if solid terrain sits between the explosion and the enemy!
				var wallTr = scene.Trace.Ray( impactPos, ePos )
					.WithAnyTags( "solid", "terrain" )
					.IgnoreGameObjectHierarchy( e.GameObject )
					.Run();

				var wallPenalty = 1f;
				if ( wallTr.Hit && Vector3.DistanceBetween( wallTr.HitPosition, ePos ) > 18f )
				{
					// Enemy is behind a wall! Unless impact is very close (< 40% radius) to blast through,
					// treat the enemy as shielded so the bot doesn't shoot uselessly into walls.
					if ( d > radius * 0.4f )
						continue;
					wallPenalty = 0.35f;
				}

				var factor = (1f - d / radius) * wallPenalty;
				var dmg = maxDamage * factor;
				enemyDmg += dmg;
				if ( dmg >= e.Health.CurrentHealth )
					kills = true;

				var pushDir = (ePos - impactPos).Normal;
				if ( pushDir.IsNearlyZero() ) pushDir = Vector3.Up;
				waterScore += EstimateKnockbackWaterBonus( scene, e.WorldPosition, pushDir * (260f * factor) );
			}
		}

		foreach ( var f in friendlies )
		{
			if ( !f.IsValid() || f == shooter ) continue;
			var fPos = GetGrubCenter( f );
			var d = Vector3.DistanceBetween( fPos, impactPos );
			if ( d < radius )
			{
				friendlyDmg += maxDamage * (1f - d / radius);
			}
		}

		if ( enemyDmg < 8f && waterScore < 20f )
			return default;

		return new AimSolution(
			Valid: true,
			Facing: facing,
			TargetPitch: pitch,
			TargetCharge: charge,
			CursorTarget: cursorTarget,
			AirstrikeDirection: airstrikeDir,
			ImpactPoint: impactPos,
			ExpectedEnemyDamage: enemyDmg,
			ExpectedSelfDamage: selfDmg,
			ExpectedFriendlyDamage: friendlyDmg,
			WaterKillScore: waterScore,
			KillsAnyEnemy: kills
		);
	}

	private static float EstimateKnockbackWaterBonus( Scene scene, Vector3 enemyPos, Vector3 knockVel )
	{
		if ( knockVel.Length < 40f )
			return 0f;

		var pos = (enemyPos + Vector3.Up * 16f).WithY( PlayPlaneY );
		var vel = knockVel;
		const float dt = 0.08f;

		for ( var i = 0; i < 20; i++ )
		{
			vel.z -= Gravity * dt;
			var next = (pos + vel * dt).WithY( PlayPlaneY );

			if ( next.z <= 8f )
				return 95f; // High chance of knocking enemy into water!

			var tr = scene.Trace.Ray( pos, next )
				.WithAnyTags( "solid", "terrain" )
				.Run();
			if ( tr.Hit )
				return 0f;

			pos = next;
		}

		return 0f;
	}

	private static float ScoreImpact( AimSolution s )
	{
		return s.ExpectedEnemyDamage
			+ s.WaterKillScore
			+ (s.KillsAnyEnemy ? 45f : 0f)
			- s.ExpectedSelfDamage * 3.0f
			- s.ExpectedFriendlyDamage * 2.5f;
	}

	private static float PointToSegmentDist( Vector3 p, Vector3 a, Vector3 b )
	{
		var ab = b - a;
		var lenSq = ab.LengthSquared;
		if ( lenSq < 0.001f )
			return Vector3.DistanceBetween( p, a );
		var t = (Vector3.Dot( p - a, ab ) / lenSq).Clamp( 0f, 1f );
		return Vector3.DistanceBetween( p, a + ab * t );
	}
}
