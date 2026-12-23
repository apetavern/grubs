using Grubs.Addons;
using Grubs.Bots.Addons;
using Grubs.Bots.Navigation;
using Grubs.Drops;
using Grubs.Equipment;
using Grubs.Equipment.Tools;
using Grubs.Equipment.Weapons;
using Grubs.Systems.GameMode;
using Grubs.Systems.Pawn;
using Grubs.Systems.Pawn.Grubs;
using Grubs.Systems.Wind;

namespace Grubs.Bots.Combat;

public enum BotPlanKind
{
	Attack,
	GrabCrate,
	MoveToward,
	NinjaRope,
	Jetpack,
	Teleport,
	Girder,
	Blowtorch,
	SkipTurn
}

public sealed class BotPlan
{
	public BotPlanKind Kind { get; init; }
	public NavNode MoveToNode { get; init; }
	public List<NavStep> Path { get; init; } = new();
	public Grub TargetGrub { get; init; }
	public Crate TargetCrate { get; init; }
	public Vector3 MobilityTarget { get; init; }
	public Vector3 RopeAnchor { get; init; }
	public Equipment.Equipment Equipment { get; init; }
	public AimSolution Solution { get; init; }
	public BotEquipmentBehaviour Behaviour { get; init; }
	public float Score { get; init; }
}

/// <summary>
/// Evaluates candidate (FiringPosition, Target, Weapon, AimSolution) tuples across reachable
/// terrain nodes and picks the highest-utility tactical play, including crate opportunism,
/// mobility fallbacks (Teleporter / Blowtorch), and post-shot retreat paths.
/// </summary>
public static class BotTactics
{
	public static BotPlan TryBuildCratePlan(
		Scene scene,
		Player botPlayer,
		TerrainNavGraph graph,
		Grub shooter,
		bool isScavenger,
		BotDifficultySettings diff,
		IReadOnlyCollection<Crate> ignoreCrates = null )
	{
		if ( graph == null || !shooter.IsValid() || !botPlayer.IsValid() )
			return null;

		var crates = scene.GetAllComponents<Crate>()
			.Where( c => c.IsValid() && (ignoreCrates == null || !ignoreCrates.Contains( c )) )
			.ToList();
		if ( crates.Count == 0 )
			return null;

		var available = botPlayer.Inventory.IsValid()
			? botPlayer.Inventory.Equipment.Where( e => e.IsValid() && e.Data.IsValid() && e.Ammo != 0 ).ToList()
			: new List<Equipment.Equipment>();

		// Count usable limited-ammo weapons so normal-mode bots also hunt crates more eagerly when running dry.
		var usableWeapons = available.Count( e =>
		{
			if ( e.Data.Type != EquipmentType.Weapon )
				return false;
			var n = e.Data.Name?.ToLowerInvariant() ?? "";
			return n is not "baseball bat" and not "smoke break";
		} );
		var isLowOnWeapons = isScavenger || usableWeapons <= 2;

		var maxWalkDirectDist = isScavenger ? 1600f : (isLowOnWeapons ? 720f : 520f);
		var maxWalkCost = isScavenger ? 1200f : (isLowOnWeapons ? 620f : 460f);
		var allowAirTools = diff.AllowUtilityTools || isScavenger;

		BotPlan bestPlan = null;
		var bestScore = float.NegativeInfinity;

		foreach ( var crate in crates )
		{
			// Skip health crates if already basically full HP.
			if ( crate.DropType == DropType.Health && shooter.HealthPercentage >= 0.90f )
				continue;

			var baseValue = crate.DropType switch
			{
				DropType.Health => shooter.HealthPercentage < 0.65f ? 190f : 95f,
				DropType.Weapon => isScavenger ? 270f : (isLowOnWeapons ? 210f : 155f),
				_ => isScavenger ? 175f : 120f
			};

			// Project straight down if the crate is still parachuting/hovering so pathing finds the landing spot.
			var cratePos = crate.WorldPosition.WithY( TerrainNavGraph.PlayPlaneY );
			var downTr = scene.Trace.Ray( cratePos + Vector3.Up * 8f, new Vector3( cratePos.x, TerrainNavGraph.PlayPlaneY, 4f ) )
				.WithAnyTags( "solid", "terrain" )
				.IgnoreGameObjectHierarchy( shooter.GameObject )
				.Run();
			var crateGroundPos = downTr.Hit ? downTr.HitPosition.WithY( TerrainNavGraph.PlayPlaneY ) : cratePos;
			var directDist = Vector3.DistanceBetween( shooter.WorldPosition, crateGroundPos );

			// 1. Standard ground / jump / backflip pathfinding.
			if ( directDist <= maxWalkDirectDist )
			{
				var node = graph.FindNearestReachableNode( crateGroundPos, 110f );
				if ( node != null && node.Id != graph.StartNodeId && node.ReachCost <= maxWalkCost && node.HazardCost < 60f )
				{
					var score = baseValue - node.ReachCost * 0.22f - node.HazardCost;
					if ( score > bestScore )
					{
						var path = graph.FindPath( node.Id );
						if ( path.Count > 0 )
						{
							bestScore = score;
							bestPlan = new BotPlan
							{
								Kind = BotPlanKind.GrabCrate,
								MoveToNode = node,
								Path = path,
								TargetCrate = crate,
								Score = score
							};
						}
					}
				}
			}

			if ( !allowAirTools || directDist < 70f )
				continue;

			// 2. Jetpack to unreachable, high, or distant crates.
			var jetPlan = TryBuildJetpackPlan( scene, shooter, crate.WorldPosition, available, crate, baseValue - directDist * 0.24f - 28f );
			if ( jetPlan != null && jetPlan.Score > bestScore )
			{
				bestScore = jetPlan.Score;
				bestPlan = jetPlan;
			}

			// 3. Ninja Rope swing toward crates with a clean overhead latch point.
			var ropePlan = TryBuildNinjaRopePlan( scene, shooter, crate.WorldPosition, available, crate, baseValue - directDist * 0.26f - 22f );
			if ( ropePlan != null && ropePlan.Score > bestScore )
			{
				bestScore = ropePlan.Score;
				bestPlan = ropePlan;
			}
		}

		return bestPlan;
	}

	public static BotPlan TryBuildMoveTowardCratePlan(
		Scene scene,
		TerrainNavGraph graph,
		Grub shooter,
		IReadOnlyCollection<Crate> ignoreCrates = null )
	{
		if ( graph == null || !shooter.IsValid() || graph.Nodes.Count == 0 )
			return null;

		var crates = scene.GetAllComponents<Crate>()
			.Where( c => c.IsValid() && (ignoreCrates == null || !ignoreCrates.Contains( c )) )
			.Where( c => c.DropType != DropType.Health || shooter.HealthPercentage < 0.90f )
			.ToList();
		if ( crates.Count == 0 )
			return null;

		// Pick the nearest crate (prioritizing weapon crates slightly in Scavenger/low-ammo situations).
		var targetCrate = crates
			.OrderBy( c => Vector3.DistanceBetween( shooter.WorldPosition, c.WorldPosition ) - (c.DropType == DropType.Weapon ? 180f : 0f) )
			.First();

		return BuildMoveTowardPositionPlan( graph, shooter, targetCrate.WorldPosition, targetCrate, null );
	}

	public static BotPlan TryBuildMoveTowardEnemyPlan(
		TerrainNavGraph graph,
		Grub shooter,
		List<Grub> enemies )
	{
		if ( graph == null || !shooter.IsValid() || enemies == null || enemies.Count == 0 )
			return null;

		var target = enemies
			.Where( e => e.IsValid() )
			.OrderBy( e => Vector3.DistanceBetween( shooter.WorldPosition, e.WorldPosition ) )
			.FirstOrDefault();
		if ( target == null )
			return null;

		return BuildMoveTowardPositionPlan( graph, shooter, target.WorldPosition, null, target );
	}

	private static BotPlan BuildMoveTowardPositionPlan(
		TerrainNavGraph graph,
		Grub shooter,
		Vector3 goalPos,
		Crate targetCrate,
		Grub targetGrub )
	{
		var startPos = shooter.WorldPosition.WithY( TerrainNavGraph.PlayPlaneY );
		var goal = goalPos.WithY( TerrainNavGraph.PlayPlaneY );
		var startDist = Vector3.DistanceBetween( startPos, goal );

		NavNode bestNode = null;
		var bestScore = float.NegativeInfinity;

		foreach ( var n in graph.Nodes )
		{
			if ( n.Id == graph.StartNodeId || float.IsInfinity( n.ReachCost ) || n.HazardCost >= 60f )
				continue;

			var newDist = Vector3.DistanceBetween( n.Position, goal );
			var progress = startDist - newDist;
			if ( progress < 40f )
				continue;

			var score = progress - n.ReachCost * 0.15f - n.HazardCost * 0.5f;
			if ( score > bestScore )
			{
				bestScore = score;
				bestNode = n;
			}
		}

		if ( bestNode == null )
			return null;

		var path = graph.FindPath( bestNode.Id );
		if ( path.Count == 0 )
			return null;

		return new BotPlan
		{
			Kind = BotPlanKind.MoveToward,
			MoveToNode = bestNode,
			Path = path,
			TargetCrate = targetCrate,
			TargetGrub = targetGrub,
			MobilityTarget = goal,
			Score = 5f + bestScore * 0.05f
		};
	}

	public static BotPlan TryBuildNinjaRopePlan(
		Scene scene,
		Grub shooter,
		Vector3 goalPos,
		List<Equipment.Equipment> available,
		Crate targetCrate = null,
		float baseScore = 40f )
	{
		var ropeEq = available.FirstOrDefault( e => e.Components.Get<NinjaRopeWeapon>().IsValid() );
		if ( ropeEq == null )
			return null;

		var rope = ropeEq.Components.Get<NinjaRopeWeapon>();
		if ( !rope.IsValid() )
			return null;

		var start = (shooter.WorldPosition + Vector3.Up * 20f).WithY( TerrainNavGraph.PlayPlaneY );
		var goal = goalPos.WithY( TerrainNavGraph.PlayPlaneY );
		var toGoal = goal - start;
		var distToGoal = toGoal.Length;
		if ( distToGoal < 65f )
			return null;

		// If the target is far away, aim the first grapple partway in their direction (bot will chain ropes!).
		if ( distToGoal > 640f )
			goal = (start + toGoal.Normal * 480f).WithY( TerrainNavGraph.PlayPlaneY );

		if ( !FindBestRopeAnchor( scene, shooter, start, goal, rope.MaxRopeLength, out var bestAnchor, out var bestPitch, out var bestFacing, out var bestAnchorScore ) )
			return null;

		return new BotPlan
		{
			Kind = BotPlanKind.NinjaRope,
			TargetCrate = targetCrate,
			MobilityTarget = goal,
			RopeAnchor = bestAnchor,
			Equipment = ropeEq,
			Solution = new AimSolution( true, bestFacing, bestPitch, 100, Vector3.Zero, Vector3.Zero, goal, 0f, 0f, 0f, 0f, false ),
			Score = baseScore + MathF.Max( bestAnchorScore * 0.2f, -10f )
		};
	}

	/// <summary>
	/// Finds the best upward grapple anchor point from <paramref name="start"/> for swinging toward <paramref name="goal"/>.
	/// Shared between initial planning and mid-air Ninja Rope chaining.
	/// </summary>
	public static bool FindBestRopeAnchor(
		Scene scene,
		Grub shooter,
		Vector3 start,
		Vector3 goal,
		float maxRopeLength,
		out Vector3 bestAnchor,
		out float bestPitch,
		out int bestFacing,
		out float bestAnchorScore,
		Vector3? avoidAnchor = null )
	{
		bestAnchor = Vector3.Zero;
		bestPitch = 0f;
		bestFacing = goal.x >= start.x ? 1 : -1;
		bestAnchorScore = float.NegativeInfinity;

		var maxLen = MathF.Min( maxRopeLength - 20f, 500f );
		var goalDirX = goal.x >= start.x ? 1f : -1f;
		var primaryFacing = goalDirX >= 0f ? 1 : -1;
		int[] facings = MathF.Abs( goal.x - start.x ) < 60f ? [primaryFacing, -primaryFacing] : [primaryFacing];
		float[] elevations = [82f, 74f, 65f, 56f, 46f, 36f, 26f];

		foreach ( var facing in facings )
		{
			foreach ( var elev in elevations )
			{
				var pitch = facing == 1 ? -elev : elev;
				var dir = BotBallistics.PitchToDirection( facing, pitch );
				var tr = scene.Trace.Ray( start + dir * 10f, start + dir * maxLen )
					.WithoutTags( "player", "tool", "projectile", "crate" )
					.IgnoreGameObjectHierarchy( shooter.GameObject )
					.Radius( 2f )
					.Run();

				if ( !tr.Hit )
					continue;

				var anchor = tr.HitPosition.WithY( TerrainNavGraph.PlayPlaneY );
				var anchorDist = Vector3.DistanceBetween( start, anchor );

				// Must give enough vertical clearance and distance to actually swing/lift off the ground.
				if ( anchorDist < 56f || anchor.z < start.z + 28f )
					continue;

				// Skip an anchor we just failed on or are chaining away from.
				if ( avoidAnchor.HasValue && Vector3.DistanceBetween( anchor, avoidAnchor.Value ) < 48f )
					continue;

				// Prefer anchors ahead of us roughly above the midpoint toward the goal.
				var forwardProgress = (anchor.x - start.x) * goalDirX;
				var midX = MathX.Lerp( start.x, goal.x, 0.55f );
				var xScore = -MathF.Abs( anchor.x - midX ) * 0.35f + forwardProgress.Clamp( -80f, 220f ) * 0.18f;
				var heightScore = MathF.Min( anchor.z - MathF.Max( start.z, goal.z ), 220f ) * 0.25f;
				var lenPenalty = anchorDist > 360f ? (anchorDist - 360f) * 0.15f : 0f;

				// Check swing line from anchor toward the goal (inset slightly so we don't hit the anchor face itself).
				var toGoalVec = (goal + Vector3.Up * 24f) - anchor;
				var toGoalLen = toGoalVec.Length;
				var clearBonus = 0f;
				if ( toGoalLen > 24f )
				{
					var toGoalDir = toGoalVec / toGoalLen;
					var clearTr = scene.Trace.Ray( anchor + toGoalDir * 14f, goal + Vector3.Up * 24f )
						.WithoutTags( "player", "tool", "projectile", "crate" )
						.IgnoreGameObjectHierarchy( shooter.GameObject )
						.Run();
					clearBonus = !clearTr.Hit ? 55f : -25f;
				}

				// Penalize steep low-angle wall hits that immediately drag us into dirt.
				if ( elev < 32f && anchor.z < start.z + 65f )
					clearBonus -= 35f;

				var score = xScore + heightScore + clearBonus - lenPenalty;
				if ( score > bestAnchorScore )
				{
					bestAnchorScore = score;
					bestAnchor = anchor;
					bestPitch = pitch;
					bestFacing = facing;
				}
			}
		}

		return bestAnchor != Vector3.Zero && bestAnchorScore >= -65f;
	}

	public static BotPlan TryBuildJetpackPlan(
		Scene scene,
		Grub shooter,
		Vector3 goalPos,
		List<Equipment.Equipment> available,
		Crate targetCrate = null,
		float baseScore = 36f )
	{
		var jetEq = available.FirstOrDefault( e => e.Components.Get<JetpackTool>().IsValid() );
		if ( jetEq == null )
			return null;

		var jet = jetEq.Components.Get<JetpackTool>();
		if ( !jet.IsValid() )
			return null;

		var start = shooter.WorldPosition.WithY( TerrainNavGraph.PlayPlaneY );
		var goal = goalPos.WithY( TerrainNavGraph.PlayPlaneY );
		var toGoal = goal - start;
		var dist = toGoal.Length;

		// Conservative range matching JetpackTool MaxUses (~5s fuel). If farther, fly partway!
		if ( dist < 70f )
			return null;

		if ( dist > 560f )
		{
			goal = (start + toGoal.Normal * 500f).WithY( TerrainNavGraph.PlayPlaneY );
			goal.z = MathF.Max( goal.z, start.z + 80f );
		}

		var dz = goal.z - start.z;
		if ( dz > 420f )
			return null;

		// Verify enough headroom right above the grub to take off cleanly.
		var headroom = scene.Trace.Ray( start + Vector3.Up * 24f, start + Vector3.Up * 90f )
			.Size( 12f )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( shooter.GameObject )
			.Run();
		if ( headroom.Hit )
			return null;

		var facing = goal.x >= start.x ? 1 : -1;
		return new BotPlan
		{
			Kind = BotPlanKind.Jetpack,
			TargetCrate = targetCrate,
			MobilityTarget = goal,
			Equipment = jetEq,
			Solution = new AimSolution( true, facing, 0f, 100, Vector3.Zero, Vector3.Zero, goal, 0f, 0f, 0f, 0f, false ),
			Score = baseScore
		};
	}

	public static BotPlan ChoosePlan(
		Scene scene,
		Player botPlayer,
		Grub shooter,
		TerrainNavGraph graph,
		BotDifficultySettings diff,
		bool isStuck = false,
		IReadOnlyList<string> recentWeapons = null,
		bool standOnly = false,
		bool allowMobilityClose = true )
	{
		var allGrubs = scene.GetAllComponents<Grub>()
			.Where( g => g.IsValid() && g.Health.IsValid() && g.Health.CurrentHealth > 0f )
			.ToList();

		var enemies = allGrubs.Where( g => g.Owner != botPlayer ).ToList();
		var friendlies = allGrubs.Where( g => g.Owner == botPlayer ).ToList();

		var inventory = botPlayer.Inventory;
		var availableEquipment = inventory.IsValid()
			? inventory.Equipment.Where( e =>
				e.IsValid()
				&& e.Data.IsValid()
				&& e.Ammo != 0
				&& (!AddonCatalog.IsAddonEquipment( e.Data ) || GetAddonBehaviour( e ) is not null) ).ToList()
			: new List<Equipment.Equipment>();

		if ( enemies.Count == 0 || availableEquipment.Count == 0 )
		{
			return BuildSkipFallback( graph, availableEquipment );
		}

		var wind = GrubsConfig.WindEnabled && WindSystem.Instance.IsValid()
			? WindSystem.Instance.WindForce * diff.WindAwareness
			: 0f;

		// Prioritize up to 3 most relevant enemies (closest + lowest HP).
		var prioritizedEnemies = enemies
			.OrderBy( e => Vector3.DistanceBetween( shooter.WorldPosition, e.WorldPosition ) * 0.5f + e.Health.CurrentHealth * 2.5f )
			.Take( 3 )
			.ToList();

		// Collect candidate standing nodes: if standOnly (replanning after movement/stuck), only evaluate current spot!
		var candidateNodes = standOnly
			? (graph.StartNodeId >= 0 && graph.StartNodeId < graph.Nodes.Count ? new List<NavNode> { graph.Nodes[graph.StartNodeId] } : new List<NavNode>())
			: SelectCandidateFiringNodes( scene, graph, shooter, prioritizedEnemies );

		// Filter to usable offensive weapons (exclude pure mobility/skip tools from offensive pass).
		var offensiveWeapons = availableEquipment.Where( e =>
		{
			var w = e.Components.Get<Weapon>();
			if ( !w.IsValid() ) return false;
			if ( w is SkipTurnWeapon or TeleportTool or GirderTool or JetpackTool or TorchWeapon or NinjaRopeWeapon )
				return false;
			return true;
		} ).ToList();

		var bestByWeapon = new Dictionary<Equipment.Equipment, BotPlan>();

		foreach ( var node in candidateNodes )
		{
			var isMoved = node.Id != graph.StartNodeId;
			var movePenalty = node.ReachCost * 0.018f + node.HazardCost * 0.25f;
			var crateBonus = EvaluateCrateBonusAtNode( scene, node.Position, shooter );

			// Encourage natural player-like repositioning instead of standing rooted like a turret.
			var repositionBonus = 0f;
			if ( isMoved )
			{
				var distFromStart = Vector3.DistanceBetween( node.Position, shooter.WorldPosition );
				if ( distFromStart >= 40f && node.ReachCost < 280f && node.HazardCost < 20f )
					repositionBonus += 7f;
				if ( node.Position.z > shooter.WorldPosition.z + 20f )
					repositionBonus += 10f;
				if ( shooter.WorldPosition.z < 90f && node.Position.z > shooter.WorldPosition.z + 15f )
					repositionBonus += 12f;
			}

			// Check if we can safely retreat away from this firing node (required for Dynamite / Landmine!).
			var hasSafeRetreatFromNode = diff.AllowRetreat && graph.Nodes.Any( n =>
				!float.IsInfinity( n.ReachCost )
				&& n.HazardCost < 25f
				&& Vector3.DistanceBetween( n.Position, node.Position ) > 110f
				&& Vector3.DistanceBetween( n.Position, node.Position ) < 340f );

			foreach ( var enemy in prioritizedEnemies )
			{
				foreach ( var eq in offensiveWeapons )
				{
					var w = eq.Components.Get<Weapon>();
					if ( !w.IsValid() )
						continue;

					var isAddon = AddonCatalog.IsAddonEquipment( eq.Data );
					BotEquipmentBehaviour behaviour = isAddon ? GetAddonBehaviour( eq ) : null;

					if ( isAddon && behaviour is null )
						continue;

					AimSolution sol;

					if ( behaviour is not null )
					{
						sol = behaviour.SolveBotAttack( new BotWeaponSolveContext
						{
							Scene = scene,
							BotPlayer = botPlayer,
							Shooter = shooter,
							StandPosition = node.Position,
							PrimaryTarget = enemy,
							Enemies = enemies,
							Friendlies = friendlies,
							Equipment = eq,
							Weapon = w,
							Difficulty = diff,
							HasSafeRetreat = hasSafeRetreatFromNode,
							Wind = wind
						} );
					}
					else
					{
						sol = BotBallistics.SolveWeapon( scene, shooter, node.Position, enemy, enemies, friendlies, eq, diff, hasSafeRetreatFromNode );
					}

					if ( !sol.Valid )
						continue;

					// Reward bold close-range ambush plays (Dynamite, Landmine, Melee) when reachable!
					var eqName = eq.Data.Name?.ToLowerInvariant() ?? "";
					var closeRangeBonus = (w is MeleeWeapon or MultiHitMeleeWeapon || eqName.Contains( "dynamite" ) || eqName.Contains( "mine" ))
						? 14f
						: 0f;

					var score = ScorePlan( sol, eq, movePenalty, crateBonus + repositionBonus + closeRangeBonus, diff, recentWeapons );
					if ( !bestByWeapon.TryGetValue( eq, out var existing ) || score > existing.Score )
					{
						bestByWeapon[eq] = new BotPlan
						{
							Kind = BotPlanKind.Attack,
							MoveToNode = node,
							Path = standOnly ? new List<NavStep>() : graph.FindPath( node.Id ),
							TargetGrub = enemy,
							Equipment = eq,
							Solution = sol,
							Behaviour = behaviour,
							Score = score
						};
					}
				}
			}
		}

		var bestPlan = SelectWeightedWeaponPlan( bestByWeapon.Values, diff );
		var isRopeAndMelee = BaseGameMode.Current is FreeForAll ffa && ffa.ActiveMatchMode == GrubsConfig.MatchMode.RopeAndMelee;

		// If stuck, low HP and exposed, or no strong offensive shot was found, consider mobility or bunker tools!
		var wantsEscapeOrBunker = isStuck || bestPlan == null || bestPlan.Score < (isRopeAndMelee ? 16f : 22f);
		if ( (diff.AllowUtilityTools || isStuck || isRopeAndMelee) && wantsEscapeOrBunker )
		{
			var telePlan = TryBuildTeleportPlan( scene, shooter, enemies, availableEquipment, isStuck );
			if ( telePlan != null && (bestPlan == null || telePlan.Score > bestPlan.Score) )
				bestPlan = telePlan;

			// Use Jetpack or Ninja Rope to close distance toward enemies (especially aggressive in Rope & Melee!).
			var closestEnemy = enemies.OrderBy( e => Vector3.DistanceBetween( shooter.WorldPosition, e.WorldPosition ) ).FirstOrDefault();
			if ( allowMobilityClose && closestEnemy != null && Vector3.DistanceBetween( shooter.WorldPosition, closestEnemy.WorldPosition ) > 95f )
			{
				var ropeBaseScore = isRopeAndMelee ? 44f : (isStuck ? 36f : 28f);
				var jetBaseScore = isRopeAndMelee ? 42f : (isStuck ? 34f : 26f);

				var ropeClosePlan = TryBuildNinjaRopePlan( scene, shooter, closestEnemy.WorldPosition, availableEquipment, null, ropeBaseScore );
				if ( ropeClosePlan != null && (bestPlan == null || ropeClosePlan.Score > bestPlan.Score) )
					bestPlan = ropeClosePlan;

				var jetClosePlan = TryBuildJetpackPlan( scene, shooter, closestEnemy.WorldPosition, availableEquipment, null, jetBaseScore );
				if ( jetClosePlan != null && (bestPlan == null || jetClosePlan.Score > bestPlan.Score) )
					bestPlan = jetClosePlan;
			}

			// Don't turtle under sky-bunker girders in Rope & Melee — there are no airstrikes/bazookas to hide from.
			if ( !isRopeAndMelee )
			{
				var girderPlan = TryBuildGirderBunkerPlan( scene, shooter, graph, enemies, availableEquipment, isStuck );
				if ( girderPlan != null && (bestPlan == null || girderPlan.Score > bestPlan.Score) )
					bestPlan = girderPlan;
			}

			var torchPlan = TryBuildBlowtorchPlan( scene, graph, shooter, enemies, availableEquipment );
			if ( torchPlan != null && (bestPlan == null || torchPlan.Score > bestPlan.Score) )
				bestPlan = torchPlan;
		}
		else if ( !isRopeAndMelee && diff.AllowUtilityTools && shooter.HealthPercentage < 0.45f )
		{
			// Low-HP bot can proactively bunker itself in with a girder if exposed to open sky and only has a mediocre shot.
			var girderPlan = TryBuildGirderBunkerPlan( scene, shooter, graph, enemies, availableEquipment, false );
			if ( girderPlan != null && (bestPlan == null || girderPlan.Score > bestPlan.Score) )
				bestPlan = girderPlan;
		}

		if ( bestPlan != null )
			return bestPlan;

		// Before giving up and skipping the turn, move toward the nearest crate or enemy!
		if ( !standOnly )
		{
			if ( !isRopeAndMelee )
			{
				var moveCrate = TryBuildMoveTowardCratePlan( scene, graph, shooter );
				if ( moveCrate != null )
					return moveCrate;
			}

			var moveEnemy = TryBuildMoveTowardEnemyPlan( graph, shooter, enemies );
			if ( moveEnemy != null )
				return moveEnemy;

			var fallbackCrate = TryBuildMoveTowardCratePlan( scene, graph, shooter );
			if ( fallbackCrate != null )
				return fallbackCrate;
		}

		return BuildSkipFallback( graph, availableEquipment );
	}

	public static List<NavStep> FindRetreatPath(
		TerrainNavGraph graph,
		Vector3 currentPos,
		Vector3 dangerPos )
	{
		if ( graph == null || graph.Nodes.Count == 0 )
			return new List<NavStep>();

		NavNode best = null;
		var bestScore = float.NegativeInfinity;

		foreach ( var n in graph.Nodes )
		{
			if ( n.Id == graph.StartNodeId || float.IsInfinity( n.ReachCost ) || n.ReachCost > 360f )
				continue;

			var distFromDanger = Vector3.DistanceBetween( n.Position, dangerPos ).Clamp( 0f, 340f );
			var heightSafety = MathF.Min( n.Position.z, 250f ) * 0.25f;
			var coverBonus = n.HasSkyClearance ? 0f : 22f; // Prefer a roof overhead for safety!
			var score = distFromDanger + heightSafety + coverBonus - n.HazardCost * 1.5f - n.ReachCost * 0.15f;

			if ( score > bestScore )
			{
				bestScore = score;
				best = n;
			}
		}

		return best != null ? graph.FindPath( best.Id ) : new List<NavStep>();
	}

	private static List<NavNode> SelectCandidateFiringNodes(
		Scene scene,
		TerrainNavGraph graph,
		Grub shooter,
		List<Grub> enemies )
	{
		var selected = new List<NavNode>();
		if ( graph.StartNodeId >= 0 && graph.StartNodeId < graph.Nodes.Count )
			selected.Add( graph.Nodes[graph.StartNodeId] );

		var reachable = graph.Nodes
			.Where( n => n.Id != graph.StartNodeId && !float.IsInfinity( n.ReachCost ) && n.ReachCost < 520f && n.HazardCost < 80f )
			.ToList();

		if ( reachable.Count == 0 )
			return selected;

		var closestEnemy = enemies.OrderBy( e => Vector3.DistanceBetween( shooter.WorldPosition, e.WorldPosition ) ).First();

		// 1. Best reachable nodes that actually have direct Line of Sight to an enemy!
		var losNodes = reachable
			.Where( n => HasDirectLOS( scene, n.Position, closestEnemy, shooter ) )
			.OrderBy( n => n.ReachCost )
			.Take( 2 )
			.ToList();
		foreach ( var ln in losNodes )
			AddDistinct( selected, ln );

		// 2. Closest reachable node to EACH prioritized enemy (enables Dynamite / Landmine / Melee / Shotgun ambushes!)
		foreach ( var enemy in enemies )
		{
			var nearEnemy = reachable
				.OrderBy( n => Vector3.DistanceBetween( n.Position, enemy.WorldPosition ) )
				.FirstOrDefault();
			AddDistinct( selected, nearEnemy );
		}

		// 3. Highest reachable vantage point (great for bazooka/grenade arcs over hills)
		AddDistinct( selected, reachable.OrderByDescending( n => n.Position.z - n.ReachCost * 0.12f ).FirstOrDefault() );

		// 4. Meaningful left & right flank/peek nodes (60-240u away to reposition naturally before shooting)
		AddDistinct( selected, reachable.Where( n => n.Position.x < shooter.WorldPosition.x - 55f && n.ReachCost < 260f ).OrderBy( n => n.ReachCost ).FirstOrDefault() );
		AddDistinct( selected, reachable.Where( n => n.Position.x > shooter.WorldPosition.x + 55f && n.ReachCost < 260f ).OrderBy( n => n.ReachCost ).FirstOrDefault() );

		// 5. Node near any reachable Crate
		var crates = scene.GetAllComponents<Crate>().Where( c => c.IsValid() ).ToList();
		foreach ( var crate in crates.Take( 2 ) )
		{
			var nearCrate = reachable
				.Where( n => Vector3.DistanceBetween( n.Position, crate.WorldPosition ) < 80f )
				.OrderBy( n => n.ReachCost )
				.FirstOrDefault();
			AddDistinct( selected, nearCrate );
		}

		return selected;
	}

	private static bool HasDirectLOS( Scene scene, Vector3 standPos, Grub enemy, Grub shooter )
	{
		var from = BotBallistics.GetGrubCenterAt( shooter, standPos );
		var to = BotBallistics.GetGrubCenter( enemy );
		var tr = scene.Trace.Ray( from, to )
			.WithAnyTags( "solid", "terrain", "player" )
			.WithoutTags( "dead" )
			.IgnoreGameObjectHierarchy( shooter.GameObject )
			.Run();
		return tr.Hit && tr.GameObject.Tags.Has( "player" );
	}

	private static void AddDistinct( List<NavNode> list, NavNode node )
	{
		if ( node == null ) return;
		if ( list.Any( existing => Vector3.DistanceBetween( existing.Position, node.Position ) < 32f ) )
			return;
		list.Add( node );
	}

	private static float EvaluateCrateBonusAtNode( Scene scene, Vector3 nodePos, Grub shooter )
	{
		var bonus = 0f;
		foreach ( var crate in scene.GetAllComponents<Crate>() )
		{
			if ( !crate.IsValid() ) continue;
			if ( Vector3.DistanceBetween( nodePos, crate.WorldPosition ) < 64f )
			{
				if ( crate.DropType == DropType.Health )
					bonus += shooter.HealthPercentage < 0.7f ? 32f : 8f;
				else
					bonus += 22f;
			}
		}
		return bonus;
	}

	private static BotPlan SelectWeightedWeaponPlan( IEnumerable<BotPlan> candidates, BotDifficultySettings diff )
	{
		var list = candidates.OrderByDescending( p => p.Score ).ToList();
		if ( list.Count == 0 )
			return null;

		var top = list[0];
		if ( list.Count == 1 || top.Score <= 10f )
			return top;

		// Keep competitive viable weapons within a score band of the best play so bots shuffle their arsenal
		// without throwing away huge tactical advantages (like guaranteed lethal kills).
		var maxGap = diff.UtilityNoise <= 5f ? 18f : (diff.UtilityNoise >= 14f ? 38f : 22f);
		var temperature = diff.UtilityNoise <= 5f ? 12f : (diff.UtilityNoise >= 14f ? 24f : 14f);
		var minScore = MathF.Max( 12f, top.Score - maxGap );

		var viable = list.Where( p => p.Score >= minScore ).ToList();
		if ( viable.Count <= 1 )
			return top;

		var weights = new float[viable.Count];
		var totalWeight = 0f;
		for ( var i = 0; i < viable.Count; i++ )
		{
			weights[i] = MathF.Exp( (viable[i].Score - top.Score) / temperature );
			totalWeight += weights[i];
		}

		var roll = Game.Random.Float( 0f, totalWeight );
		var accum = 0f;
		for ( var i = 0; i < viable.Count; i++ )
		{
			accum += weights[i];
			if ( roll <= accum )
				return viable[i];
		}

		return top;
	}

	private static float ScorePlan(
		AimSolution sol,
		Equipment.Equipment eq,
		float movePenalty,
		float crateBonus,
		BotDifficultySettings diff,
		IReadOnlyList<string> recentWeapons = null )
	{
		var score = sol.ExpectedEnemyDamage * 1.25f
			+ sol.WaterKillScore * 1.15f
			+ (sol.KillsAnyEnemy ? 55f : 0f)
			+ crateBonus
			- sol.ExpectedSelfDamage * 3.5f
			- sol.ExpectedFriendlyDamage * 3.0f
			- movePenalty;

		// Ammo conservation: slightly prefer infinite weapons (-1) unless limited weapon gives strong payoff.
		if ( eq.Ammo > 0 )
		{
			var isRare = eq.Data.DropChance > 0f && eq.Data.DefaultAmmo == 0;
			score -= isRare ? 12f : 4f;
		}

		// Anti-repeat variety penalty so bots cycle through their arsenal instead of spamming the same weapon.
		if ( recentWeapons is { Count: > 0 } && eq.Data.IsValid() )
		{
			var eqName = eq.Data.Name;
			if ( recentWeapons[^1] == eqName )
				score -= 22f;
			else if ( recentWeapons.Count >= 2 && recentWeapons[^2] == eqName )
				score -= 10f;
		}

		// Slight variety noise so bots don't repeat the exact same weapon every turn.
		score += Game.Random.Float( -diff.UtilityNoise, diff.UtilityNoise );
		return score;
	}

	private static BotPlan TryBuildTeleportPlan(
		Scene scene,
		Grub shooter,
		List<Grub> enemies,
		List<Equipment.Equipment> available,
		bool isStuck )
	{
		var teleEq = available.FirstOrDefault( e => e.Components.Get<TeleportTool>().IsValid() );
		if ( teleEq == null )
			return null;

		var target = enemies.OrderBy( e => e.Health.CurrentHealth ).First();
		var bestSpot = Vector3.Zero;
		var bestScore = float.NegativeInfinity;

		// Sample high, open, safe spots around the map near an enemy or high ground.
		for ( var dx = -300f; dx <= 300f; dx += 60f )
		{
			var x = target.WorldPosition.x + dx;
			var tr = scene.Trace.Ray( new Vector3( x, TerrainNavGraph.PlayPlaneY, 900f ), new Vector3( x, TerrainNavGraph.PlayPlaneY, 48f ) )
				.WithAnyTags( "solid", "terrain" )
				.Run();

			if ( !tr.Hit || tr.HitPosition.z < 64f || tr.Normal.z < 0.7f )
				continue;

			var candidate = (tr.HitPosition + Vector3.Up * 16f).WithY( TerrainNavGraph.PlayPlaneY );
			if ( Vector3.DistanceBetween( candidate, shooter.WorldPosition ) < 100f )
				continue;

			if ( shooter.CharacterController.IsValid() )
			{
				var box = scene.Trace.Box( shooter.CharacterController.BoundingBox, candidate, candidate )
					.WithAnyTags( "solid", "terrain" )
					.Run();
				if ( box.Hit )
					continue;
			}

			var score = candidate.z * 0.2f + (320f - MathF.Abs( dx )) * 0.1f;
			if ( score > bestScore )
			{
				bestScore = score;
				bestSpot = candidate;
			}
		}

		if ( bestSpot == Vector3.Zero )
			return null;

		return new BotPlan
		{
			Kind = BotPlanKind.Teleport,
			TargetGrub = target,
			Equipment = teleEq,
			Solution = new AimSolution( true, 1, 0f, 100, bestSpot, Vector3.Zero, bestSpot, 0f, 0f, 0f, 0f, false ),
			Score = isStuck ? 38f : 26f
		};
	}

	private static BotPlan TryBuildGirderBunkerPlan(
		Scene scene,
		Grub shooter,
		TerrainNavGraph graph,
		List<Grub> enemies,
		List<Equipment.Equipment> available,
		bool isStuck )
	{
		var girderEq = available.FirstOrDefault( e => e.Components.Get<GirderTool>().IsValid() );
		if ( girderEq == null )
			return null;

		var girderTool = girderEq.Components.Get<GirderTool>();
		if ( !girderTool.IsValid() || !girderTool.CursorCollider.IsValid() || girderTool.CursorCollider.Model is null )
			return null;

		// Only bunker if currently exposed to open sky (no roof already protecting the bot).
		var startNode = graph.StartNodeId >= 0 && graph.StartNodeId < graph.Nodes.Count ? graph.Nodes[graph.StartNodeId] : null;
		if ( startNode != null && !startNode.HasSkyClearance && !isStuck )
			return null;

		var bounds = girderTool.CursorCollider.Model.Bounds.Grow( -2f );
		var basePos = shooter.WorldPosition.WithY( TerrainNavGraph.PlayPlaneY );

		// Try placing a protective roof girder right above the grub's head at several offsets.
		Vector3[] offsets =
		[
			new Vector3( 0f, 0f, 82f ),
			new Vector3( 0f, 0f, 96f ),
			new Vector3( 24f, 0f, 84f ),
			new Vector3( -24f, 0f, 84f ),
			new Vector3( 0f, 0f, 112f )
		];

		foreach ( var offset in offsets )
		{
			var candidate = basePos + offset;
			if ( candidate.Distance( shooter.WorldPosition ) > 240f )
				continue;

			var tr = scene.Trace.Box( bounds, candidate, candidate )
				.Rotated( Rotation.Identity )
				.IgnoreGameObjectHierarchy( shooter.GameObject )
				.Run();

			if ( !tr.Hit )
			{
				var score = isStuck ? 30f : (shooter.HealthPercentage < 0.45f ? 32f : 22f);
				return new BotPlan
				{
					Kind = BotPlanKind.Girder,
					TargetGrub = enemies.FirstOrDefault(),
					Equipment = girderEq,
					Solution = new AimSolution( true, 1, 0f, 100, candidate, Vector3.Zero, candidate, 0f, 0f, 0f, 0f, false ),
					Score = score
				};
			}
		}

		return null;
	}

	private static BotPlan TryBuildBlowtorchPlan(
		Scene scene,
		TerrainNavGraph graph,
		Grub shooter,
		List<Grub> enemies,
		List<Equipment.Equipment> available )
	{
		var torchEq = available.FirstOrDefault( e => e.Components.Get<TorchWeapon>().IsValid() );
		if ( torchEq == null )
			return null;

		var closest = enemies.OrderBy( e => Vector3.DistanceBetween( shooter.WorldPosition, e.WorldPosition ) ).First();
		var delta = BotBallistics.GetGrubCenter( closest ) - BotBallistics.GetGrubCenter( shooter );
		if ( delta.Length > 260f )
			return null;

		var dir = delta.Normal;
		var facing = dir.x >= 0f ? 1 : -1;
		var pitch = BotBallistics.DirectionToControllerPitch( dir, facing );

		return new BotPlan
		{
			Kind = BotPlanKind.Blowtorch,
			TargetGrub = closest,
			Equipment = torchEq,
			Solution = new AimSolution( true, facing, pitch, 100, Vector3.Zero, Vector3.Zero, closest.WorldPosition, 12f, 0f, 0f, 0f, false ),
			Score = 16f
		};
	}

	private static BotEquipmentBehaviour GetAddonBehaviour( Equipment.Equipment equipment )
	{
		if ( !equipment.IsValid() )
			return null;

		return equipment.Components.Get<BotEquipmentBehaviour>()
			?? equipment.Components.GetAll<BotEquipmentBehaviour>( FindMode.EverythingInSelfAndChildren | FindMode.Enabled | FindMode.Disabled ).FirstOrDefault();
	}

	private static BotPlan BuildSkipFallback( TerrainNavGraph graph, List<Equipment.Equipment> available )
	{
		var skipEq = available.FirstOrDefault( e => e.Components.Get<SkipTurnWeapon>().IsValid() );
		return new BotPlan
		{
			Kind = BotPlanKind.SkipTurn,
			Equipment = skipEq,
			Score = -100f
		};
	}
}
