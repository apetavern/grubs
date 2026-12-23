using Grubs.Common;
using Grubs.Pawn;
using Grubs.Systems.Pawn.Grubs;
using Grubs.Terrain;

namespace Grubs.Helpers;

[Title( "Grubs - Fire Helper" ), Category( "World" )]
public sealed class FireHelper : Component
{
	public static FireHelper Instance { get; set; }

	[Property] private GameObject FireObjectPrefab { get; set; }
	[Property] private float FireLifetime { get; set; } = 3f;
	[Property] private float MinParticleSpeed { get; set; } = 100f;

	[Sync] public NetList<FireParticle> FireParticles { get; private set; } = new();
	private List<GameObject> FireObjects { get; set; } = new();

	public FireHelper()
	{
		Instance = this;
	}

	[Rpc.Owner]
	public void CreateFire( FireParticle particle ) => FireParticles.Add( particle );

	protected override void OnUpdate()
	{
		base.OnUpdate();

		while ( FireObjects.Count > FireParticles.Count )
		{
			var last = FireObjects.Count - 1;
			if ( FireObjects[last].IsValid() )
				FireObjects[last].Destroy();
			FireObjects.RemoveAt( last );
		}
		while ( FireObjects.Count < FireParticles.Count && FireObjectPrefab.IsValid() )
		{
			FireObjects.Add( FireObjectPrefab.Clone() );
		}

		for ( var i = 0; i < FireObjects.Count && i < FireParticles.Count; i++ )
		{
			if ( !FireObjects[i].IsValid() )
				continue;

			FireObjects[i].WorldPosition = Vector3.Lerp( FireObjects[i].WorldPosition,
				FireParticles[i].Position,
				Time.Delta *
				Vector3.DistanceBetween( FireObjects[i].WorldPosition, FireParticles[i].Position ) );
		}

		for ( var i = FireParticles.Count - 1; i >= 0; i-- )
		{
			if ( FireParticles[i].TimeSinceCreated > FireLifetime )
			{
				if ( !IsProxy )
				{
					FireParticles.RemoveAt( i );
					if ( i < FireObjects.Count )
					{
						if ( FireObjects[i].IsValid() )
							FireObjects[i].Destroy();
						FireObjects.RemoveAt( i );
					}
				}
				continue;
			}

			ParticleTick( i );
		}
	}

	public void ParticleTick( int particle )
	{
		if ( particle < 0 || particle >= FireParticles.Count )
			return;

		FireParticle fire = FireParticles[particle];

		if ( !IsProxy )
		{
			fire.TimeSinceCreated += Time.Delta;
			fire.TimeSinceLastDestruction += Time.Delta;

			fire.Position += fire.Velocity * Time.Delta * 5f;

			if ( fire.Velocity.Length > MinParticleSpeed )
				fire.Velocity *= 0.95f;

			fire.Velocity += Vector3.Down;
			FireParticles[particle] = fire;
		}

		var tr = Scene.Trace.Ray( fire.Position,
			fire.Position + fire.Velocity.Normal * 5f )
			.WithoutTags("player")
			.Run();

		if ( !tr.Hit || IsProxy )
			return;

		fire.Velocity = Vector3.Reflect( fire.Velocity, tr.Normal );
		fire.Velocity *= 0.1f;
		fire.Velocity += new Vector3( Game.Random.Float( -10f, 10f ), 0, 0 );

		if ( fire.TimeSinceLastDestruction < 0.25f )
		{
			FireParticles[particle] = fire;
			return;
		}

		fire.TimeSinceLastDestruction = 0f;
		FireParticles[particle] = fire;

		var gos = Scene.FindInPhysics( new Sphere( fire.Position, 10f ) );
		foreach ( var go in gos )
		{
			if ( !go.IsValid() )
				continue;

			if ( go.Components.TryGet( out Grub grub, FindMode.EverythingInSelfAndAncestors ) )
				HandleGrubExplosion( grub, fire.Position );

			if ( !go.Components.TryGet( out Health health, FindMode.EverythingInSelfAndAncestors ) )
				continue;

			health.TakeDamage(
				GrubsDamageInfo.FromFire( 0.75f, Guid.Empty, "fire", worldPosition: fire.Position ) );
		}

		if ( !GrubsTerrain.Instance.IsValid() )
			return;

		const float torchSize = 6f;
		var startPos = fire.Position;
		var endPos = fire.Position + fire.Velocity.Normal * torchSize;

		using ( Rpc.FilterInclude( c => c.IsHost ) )
		{
			GrubsTerrain.Instance.SubtractLine( new Vector2( startPos.x, startPos.z ),
				new Vector2( endPos.x, endPos.z ), torchSize, 1 );
			GrubsTerrain.Instance.ScorchLine( new Vector2( startPos.x, startPos.z ),
				new Vector2( endPos.x, endPos.z ),
				torchSize + 8f );
		}
	}

	private void HandleGrubExplosion( Grub grub, Vector3 position )
	{
		if ( !grub.IsValid() || !grub.CharacterController.IsValid() )
			return;

		var dir = (grub.WorldPosition - position).Normal;
		dir = dir.WithY( 0f );

		grub.CharacterController.Punch( dir * 16f );
		grub.CharacterController.ReleaseFromGround();
	}
}

public struct FireParticle
{
	public Vector3 Position { get; set; }
	public Vector3 Velocity { get; set; }
	public float TimeSinceCreated { get; set; }
	public float TimeSinceLastDestruction { get; set; }
}
