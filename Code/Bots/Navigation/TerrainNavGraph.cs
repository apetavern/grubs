using Grubs.Equipment.Gadgets.Ground;
using Grubs.Helpers;
using Grubs.Terrain;

namespace Grubs.Bots.Navigation;

public enum NavMoveType
{
	Walk,
	Drop,
	Jump,
	Backflip
}

public sealed class NavNode
{
	public int Id { get; init; }
	public Vector3 Position { get; init; }
	public float GroundNormalZ { get; init; }
	public bool HasSkyClearance { get; set; }
	public float HazardCost { get; set; }
	public float ReachCost { get; set; } = float.PositiveInfinity;
	public List<NavEdge> Edges { get; } = new();
}

public readonly record struct NavEdge(
	int ToNodeId,
	NavMoveType MoveType,
	float Cost,
	float RequiredCharge = 0f
);

public readonly record struct NavStep(
	NavNode TargetNode,
	NavMoveType MoveType,
	float RequiredCharge
);

/// <summary>
/// Builds an on-demand 2D navigation graph on the Y = 512 gameplay slice of the destructible terrain.
/// Supports multi-layer surfaces (caverns, bridges, girders), hazard avoidance, and physics-checked
/// Walk, Drop, Jump, and Backflip edges.
/// </summary>
public sealed class TerrainNavGraph
{
	public const float PlayPlaneY = 512f;
	private const float ColumnSpacing = 24f;
	private const float ScanHalfWidth = 768f;
	private const float Gravity = 800f;
	private const float MinSafeZ = 22f;
	private const float MinStandableNormalZ = 0.70f;
	private const float AirDragFactor = 0.95f;

	private static readonly BBox GrubFootSettleBox = new( new Vector3( -14f, -14f, 0f ), new Vector3( 14f, 14f, 16f ) );
	private static readonly BBox GrubClearanceBox = new( new Vector3( -14f, -14f, 6f ), new Vector3( 14f, 14f, 62f ) );

	public List<NavNode> Nodes { get; } = new();
	public int StartNodeId { get; private set; } = -1;

	public static TerrainNavGraph Build( Scene scene, Vector3 originPos, bool allowBackflips, GameObject ignoreGrub = null )
	{
		var graph = new TerrainNavGraph();
		if ( !scene.IsValid() )
			return graph;

		var terrain = GrubsTerrain.Instance;
		var halfLen = (terrain.IsValid() && terrain.WorldTextureLength > 0 ? terrain.WorldTextureLength : GrubsConfig.TerrainLength) * 0.5f - 32f;
		var maxHeight = (terrain.IsValid() && terrain.WorldTextureHeight > 0 ? terrain.WorldTextureHeight : GrubsConfig.TerrainHeight) + 32f;

		var minX = MathF.Max( -halfLen, originPos.x - ScanHalfWidth );
		var maxX = MathF.Min( halfLen, originPos.x + ScanHalfWidth );

		// Gather active hazards once for cheap per-node scoring.
		var mines = scene.GetAllComponents<ProximityExplosive>()
			.Where( m => m.IsValid() )
			.Select( m => m.WorldPosition )
			.ToList();

		var firePositions = FireHelper.Instance.IsValid()
			? FireHelper.Instance.FireParticles.Select( f => f.Position ).ToList()
			: new List<Vector3>();

		var poisonPositions = PoisonHelper.Instance.IsValid()
			? PoisonHelper.Instance.PoisonParticles.Select( p => p.Position ).ToList()
			: new List<Vector3>();

		// Node 0: exact current grub position (snapped to ground if slightly floating).
		var startPos = originPos.WithY( PlayPlaneY );
		var startDown = scene.Trace.Ray( startPos + Vector3.Up * 16f, startPos - Vector3.Up * 64f )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( ignoreGrub )
			.Run();
		if ( startDown.Hit )
			startPos = startDown.HitPosition.WithY( PlayPlaneY );

		var startNode = graph.AddNode( scene, startPos, startDown.Hit ? startDown.Normal.z : 1f, maxHeight, mines, firePositions, poisonPositions, ignoreGrub );
		graph.StartNodeId = startNode.Id;

		// Column scan across the local play window.
		for ( var x = minX; x <= maxX; x += ColumnSpacing )
		{
			var probeZ = maxHeight;
			var guard = 0;

			while ( probeZ > MinSafeZ && guard++ < 8 )
			{
				var from = new Vector3( x, PlayPlaneY, probeZ );
				var to = new Vector3( x, PlayPlaneY, MinSafeZ - 8f );
				var tr = scene.Trace.Ray( from, to )
					.WithAnyTags( "solid", "terrain" )
					.IgnoreGameObjectHierarchy( ignoreGrub )
					.Run();

				if ( !tr.Hit )
					break;

				var hitZ = tr.HitPosition.z;
				if ( hitZ >= MinSafeZ
					&& TrySettleStandPosition( scene, x, hitZ, ignoreGrub, out var candidatePos, out var settledNormalZ )
					&& Vector3.DistanceBetween( candidatePos, startPos ) > 14f
					&& HasClearance( scene, candidatePos, ignoreGrub ) )
				{
					graph.AddNode( scene, candidatePos, settledNormalZ, maxHeight, mines, firePositions, poisonPositions, ignoreGrub );
				}

				// Step below this surface to discover caverns / lower ledges.
				probeZ = hitZ - 72f;
			}
		}

		// Build physics-checked traversal edges between nearby nodes.
		graph.BuildEdges( scene, allowBackflips, ignoreGrub );
		graph.ComputeReachableCosts( graph.StartNodeId );

		return graph;
	}

	private NavNode AddNode(
		Scene scene,
		Vector3 pos,
		float normalZ,
		float maxHeight,
		List<Vector3> mines,
		List<Vector3> fires,
		List<Vector3> poisons,
		GameObject ignoreGrub )
	{
		var skyTr = scene.Trace.Ray( pos + Vector3.Up * 64f, new Vector3( pos.x, PlayPlaneY, maxHeight + 128f ) )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( ignoreGrub )
			.Run();

		var hazard = 0f;
		if ( pos.z < 55f )
			hazard += (55f - pos.z) * 4f;

		foreach ( var m in mines )
		{
			var d = Vector3.DistanceBetween( pos, m );
			if ( d < 95f )
				hazard += (95f - d) * 8f;
		}

		foreach ( var f in fires )
		{
			var d = Vector3.DistanceBetween( pos, f );
			if ( d < 65f )
				hazard += (65f - d) * 6f;
		}

		foreach ( var p in poisons )
		{
			var d = Vector3.DistanceBetween( pos, p );
			if ( d < 75f )
				hazard += (75f - d) * 4f;
		}

		var node = new NavNode
		{
			Id = Nodes.Count,
			Position = pos,
			GroundNormalZ = normalZ,
			HasSkyClearance = !skyTr.Hit,
			HazardCost = hazard
		};
		Nodes.Add( node );
		return node;
	}

	/// <summary>
	/// Settles a ray-sampled surface hit using a grub-width footprint box so narrow terrain indents
	/// resolve to the actual Z where the grub's feet rest rather than the bottom of an unreachable crack.
	/// </summary>
	private static bool TrySettleStandPosition(
		Scene scene,
		float x,
		float rayHitZ,
		GameObject ignoreGrub,
		out Vector3 settledPos,
		out float settledNormalZ )
	{
		var from = new Vector3( x, PlayPlaneY, rayHitZ + 18f );
		var to = new Vector3( x, PlayPlaneY, rayHitZ - 6f );
		var settleTr = scene.Trace.Box( GrubFootSettleBox, from, to )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( ignoreGrub )
			.Run();

		if ( settleTr.StartedSolid || !settleTr.Hit || settleTr.EndPosition.z < MinSafeZ || settleTr.Normal.z < MinStandableNormalZ )
		{
			settledPos = default;
			settledNormalZ = 0f;
			return false;
		}

		settledPos = new Vector3( x, PlayPlaneY, settleTr.EndPosition.z );
		settledNormalZ = settleTr.Normal.z;
		return true;
	}

	private static bool HasClearance( Scene scene, Vector3 footPos, GameObject ignoreGrub )
	{
		var tr = scene.Trace.Box( GrubClearanceBox, footPos, footPos )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( ignoreGrub )
			.Run();
		return !tr.Hit;
	}

	private void BuildEdges( Scene scene, bool allowBackflips, GameObject ignoreGrub )
	{
		var count = Nodes.Count;
		for ( var i = 0; i < count; i++ )
		{
			var a = Nodes[i];
			for ( var j = 0; j < count; j++ )
			{
				if ( i == j )
					continue;

				var b = Nodes[j];
				var dx = b.Position.x - a.Position.x;
				var absDx = MathF.Abs( dx );
				var dz = b.Position.z - a.Position.z;

				if ( absDx > 145f || dz > 105f || dz < -180f )
					continue;

				// 1. Walk / Slope edge (matches GrubCharacterController.StepHeight = 18f)
				if ( absDx <= 36f && dz >= -26f && dz <= 18f )
				{
					var midA = a.Position + Vector3.Up * 26f;
					var midB = b.Position + Vector3.Up * 26f;
					var tr = scene.Trace.Box( new BBox( new Vector3( -10, -10, -10 ), new Vector3( 10, 10, 28 ) ), midA, midB )
						.WithAnyTags( "solid", "terrain" )
						.IgnoreGameObjectHierarchy( ignoreGrub )
						.Run();
					if ( !tr.Hit )
					{
						var cost = Vector3.DistanceBetween( a.Position, b.Position ) + b.HazardCost;
						a.Edges.Add( new NavEdge( j, NavMoveType.Walk, cost ) );
						continue;
					}
				}

				// 2. Safe Drop edge
				if ( absDx <= 52f && dz < -18f && dz >= -170f )
				{
					var edgeTop = new Vector3( b.Position.x, PlayPlaneY, a.Position.z + 24f );
					var trHoriz = scene.Trace.Ray( a.Position + Vector3.Up * 24f, edgeTop )
						.WithAnyTags( "solid", "terrain" )
						.IgnoreGameObjectHierarchy( ignoreGrub )
						.Run();
					if ( !trHoriz.Hit )
					{
						var trDrop = scene.Trace.Ray( edgeTop, b.Position + Vector3.Up * 20f )
							.WithAnyTags( "solid", "terrain" )
							.IgnoreGameObjectHierarchy( ignoreGrub )
							.Run();
						if ( !trDrop.Hit )
						{
							var fallPenalty = -dz > 55f ? (-dz - 55f) * 3.5f : 0f;
							var cost = absDx + (-dz) * 0.7f + fallPenalty + b.HazardCost + 12f;
							a.Edges.Add( new NavEdge( j, NavMoveType.Drop, cost ) );
							continue;
						}
					}
				}

				// 3. Forward Jump edge: real jump velocity (Facing * 175, 0, 220), Gravity = 800
				if ( absDx >= 32f && absDx <= 140f && dz >= -90f && dz <= 29f )
				{
					var dirX = dx >= 0f ? 1f : -1f;
					var v0 = new Vector3( dirX * 175f, 0f, 220f );
					if ( SimulateArcReaches( scene, a.Position, b.Position, v0, ignoreGrub ) )
					{
						var cost = Vector3.DistanceBetween( a.Position, b.Position ) * 1.35f + 25f + b.HazardCost;
						a.Edges.Add( new NavEdge( j, NavMoveType.Jump, cost ) );
						continue;
					}
				}

				// 4. Backflip edge: real velocity (-Facing * (12.5 + 45*c), 0, 200 + 220*c)
				if ( allowBackflips && absDx >= 10f && absDx <= 72f && dz >= 20f && dz <= 102f )
				{
					// Estimate required charge so apex exceeds dz + 14u margin.
					var neededVz = MathF.Sqrt( 2f * Gravity * (dz + 16f) );
					var charge = ((neededVz - 200f) / 220f).Clamp( 0.2f, 1.0f );
					var dirX = dx >= 0f ? 1f : -1f;
					var v0 = new Vector3( dirX * (12.5f + 45f * charge), 0f, 200f + 220f * charge );
					if ( SimulateArcReaches( scene, a.Position, b.Position, v0, ignoreGrub ) )
					{
						var cost = Vector3.DistanceBetween( a.Position, b.Position ) * 1.6f + 45f + b.HazardCost;
						a.Edges.Add( new NavEdge( j, NavMoveType.Backflip, cost, charge ) );
					}
				}
			}
		}
	}

	private static bool SimulateArcReaches( Scene scene, Vector3 start, Vector3 goal, Vector3 v0, GameObject ignoreGrub )
	{
		var effVx = v0.x * AirDragFactor;
		if ( MathF.Abs( effVx ) < 1f )
			return false;

		var dz = goal.z - start.z;
		var disc = v0.z * v0.z - 2f * Gravity * dz;
		if ( disc < 0f )
			return false;

		// Use the descending root so the grub actually lands on the target node instead of passing over it in mid-air.
		var tLand = (v0.z + MathF.Sqrt( disc )) / Gravity;
		if ( tLand <= 0.12f || tLand > 1.35f )
			return false;

		var xLand = start.x + effVx * tLand;
		if ( MathF.Abs( xLand - goal.x ) > 20f )
			return false;

		// Verify arc clearance in 6 segments along the real trajectory.
		const int steps = 6;
		var prev = start + Vector3.Up * 32f;
		for ( var s = 1; s <= steps; s++ )
		{
			var t = tLand * (s / (float)steps);
			var curr = new Vector3(
				start.x + effVx * t,
				PlayPlaneY,
				start.z + v0.z * t - 0.5f * Gravity * t * t + 32f );

			var tr = scene.Trace.Ray( prev, curr )
				.Size( 10f )
				.WithAnyTags( "solid", "terrain" )
				.IgnoreGameObjectHierarchy( ignoreGrub )
				.Run();

			if ( tr.Hit )
				return false;

			prev = curr;
		}

		return true;
	}

	private void ComputeReachableCosts( int startId )
	{
		if ( startId < 0 || startId >= Nodes.Count )
			return;

		var pq = new PriorityQueue<int, float>();
		Nodes[startId].ReachCost = 0f;
		pq.Enqueue( startId, 0f );

		while ( pq.Count > 0 )
		{
			pq.TryDequeue( out var u, out var dist );
			if ( dist > Nodes[u].ReachCost )
				continue;

			foreach ( var edge in Nodes[u].Edges )
			{
				var nd = dist + edge.Cost;
				if ( nd < Nodes[edge.ToNodeId].ReachCost )
				{
					Nodes[edge.ToNodeId].ReachCost = nd;
					pq.Enqueue( edge.ToNodeId, nd );
				}
			}
		}
	}

	public List<NavStep> FindPath( int goalNodeId )
	{
		var path = new List<NavStep>();
		if ( StartNodeId < 0 || goalNodeId < 0 || goalNodeId >= Nodes.Count )
			return path;

		if ( goalNodeId == StartNodeId )
			return path;

		if ( float.IsInfinity( Nodes[goalNodeId].ReachCost ) )
			return path;

		var gScore = new float[Nodes.Count];
		Array.Fill( gScore, float.PositiveInfinity );
		var cameFrom = new (int prevNode, NavEdge edge)[Nodes.Count];
		Array.Fill( cameFrom, (-1, default) );

		var pq = new PriorityQueue<int, float>();
		gScore[StartNodeId] = 0f;
		var goalPos = Nodes[goalNodeId].Position;
		pq.Enqueue( StartNodeId, Vector3.DistanceBetween( Nodes[StartNodeId].Position, goalPos ) );

		while ( pq.Count > 0 )
		{
			pq.TryDequeue( out var current, out _ );
			if ( current == goalNodeId )
				break;

			foreach ( var edge in Nodes[current].Edges )
			{
				var tentative = gScore[current] + edge.Cost;
				if ( tentative < gScore[edge.ToNodeId] )
				{
					gScore[edge.ToNodeId] = tentative;
					cameFrom[edge.ToNodeId] = (current, edge);
					var f = tentative + Vector3.DistanceBetween( Nodes[edge.ToNodeId].Position, goalPos );
					pq.Enqueue( edge.ToNodeId, f );
				}
			}
		}

		if ( cameFrom[goalNodeId].prevNode == -1 )
			return path;

		var cur = goalNodeId;
		while ( cur != StartNodeId && cur != -1 )
		{
			var (prev, edge) = cameFrom[cur];
			path.Add( new NavStep( Nodes[cur], edge.MoveType, edge.RequiredCharge ) );
			cur = prev;
		}

		path.Reverse();
		return path;
	}

	public NavNode FindNearestReachableNode( Vector3 worldPos, float maxSearchDist = 250f )
	{
		NavNode best = null;
		var bestDist = maxSearchDist;
		foreach ( var n in Nodes )
		{
			if ( float.IsInfinity( n.ReachCost ) )
				continue;
			var d = Vector3.DistanceBetween( n.Position, worldPos.WithY( PlayPlaneY ) );
			if ( d < bestDist )
			{
				bestDist = d;
				best = n;
			}
		}
		return best;
	}
}
