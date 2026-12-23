using Grubs.Common;
using Grubs.Pawn;
using Grubs.Systems.Pawn.Grubs;
using Grubs.Terrain;

namespace Grubs.Helpers;

[Title( "Grubs - Poison Helper" ), Category( "World" )]
public sealed class PoisonHelper : Component
{
	public static PoisonHelper Instance { get; set; }

	[Property] private GameObject FireObjectPrefab { get; set; }
	[Property] private float FireLifetime { get; set; } = 3f;
	[Property] private float MinParticleSpeed { get; set; } = 100f;

	[Sync] public NetList<FireParticle> PoisonParticles { get; private set; } = new();
	private List<GameObject> PoisonObjects { get; set; } = new();

	public PoisonHelper()
	{
		Instance = this;
	}

	[Rpc.Owner]
	public void CreatePoison( FireParticle particle ) => PoisonParticles.Add( particle );

	protected override void OnUpdate()
	{
		base.OnUpdate();

		while ( PoisonObjects.Count > PoisonParticles.Count )
		{
			var last = PoisonObjects.Count - 1;
			if ( PoisonObjects[last].IsValid() )
				PoisonObjects[last].Destroy();
			PoisonObjects.RemoveAt( last );
		}
		while ( PoisonObjects.Count < PoisonParticles.Count && FireObjectPrefab.IsValid() )
		{
			PoisonObjects.Add( FireObjectPrefab.Clone() );
		}

		for ( var i = 0; i < PoisonObjects.Count && i < PoisonParticles.Count; i++ )
		{
			if ( !PoisonObjects[i].IsValid() )
				continue;

			PoisonObjects[i].WorldPosition = Vector3.Lerp( PoisonObjects[i].WorldPosition,
				PoisonParticles[i].Position,
				Time.Delta *
				Vector3.DistanceBetween( PoisonObjects[i].WorldPosition, PoisonParticles[i].Position ) );
		}

		for ( var i = PoisonParticles.Count - 1; i >= 0; i-- )
		{
			if ( PoisonParticles[i].TimeSinceCreated > FireLifetime )
			{
				if ( !IsProxy )
				{
					PoisonParticles.RemoveAt( i );
					if ( i < PoisonObjects.Count )
					{
						if ( PoisonObjects[i].IsValid() )
							PoisonObjects[i].Destroy();
						PoisonObjects.RemoveAt( i );
					}
				}
				continue;
			}

			ParticleTick( i );
		}
	}

	public void ParticleTick( int particle )
	{
		if ( particle < 0 || particle >= PoisonParticles.Count )
			return;

		FireParticle fire = PoisonParticles[particle];

		if ( !IsProxy )
		{
			fire.TimeSinceCreated += Time.Delta;
			fire.TimeSinceLastDestruction += Time.Delta;

			fire.Position += fire.Velocity * Time.Delta * 5f;

			if ( fire.Velocity.Length > MinParticleSpeed )
				fire.Velocity *= 0.95f;

			fire.Velocity += Vector3.Up * 0.05f;
			PoisonParticles[particle] = fire;
		}

		var tr = Scene.Trace.Ray( fire.Position,
			fire.Position + fire.Velocity.Normal * 5f )
			.Run();

		if ( !tr.Hit || IsProxy )
			return;

		fire.Velocity = Vector3.Reflect( fire.Velocity, tr.Normal );
		fire.Velocity *= 0.1f;

		if ( fire.TimeSinceLastDestruction < 0.05f )
		{
			PoisonParticles[particle] = fire;
			return;
		}

		fire.TimeSinceLastDestruction = 0f;
		PoisonParticles[particle] = fire;

		var gos = Scene.FindInPhysics( new Sphere( fire.Position, 35f ) );
		foreach ( var go in gos )
		{
			if ( !go.IsValid() )
				continue;

			if ( go.Components.TryGet( out Grub grub, FindMode.EverythingInSelfAndAncestors ) )
				HandleGrubPoisoning( grub, fire.Position );
		}
	}

	private void HandleGrubPoisoning( Grub grub, Vector3 position )
	{
		if ( !grub.IsValid() )
			return;

		grub.SetPoisoned( true );
	}
}
