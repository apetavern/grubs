using Grubs.Equipment.Gadgets.Projectiles;
using Grubs.Terrain;

namespace Grubs;

[Title( "Grubs - Digging Explosive Projectile" ), Category( "Equipment" )]
public sealed class DiggingExplosiveProjectile : TargetedProjectile
{
	[Property] public float DigWidth { get; set; } = 10f;
	[Property] public float DigLength { get; set; } = 50f;
	[Property] public ExplosiveProjectile Explosive { get; set; }
	[Property] public Rigidbody Physics { get; set; }
	[Property] public ScriptedMovementProjectile Movement { get; set; }
	[Property, Description( "The seconds after making contact with terrain before exploding" )] public float TimeBeforeDetonation { get; set; } = 4f;
	public bool IsDigging => _timeSinceDug < 0.2f;

	private bool _isArmed = false; // Whether the projectile has made contact with terrain
	private TimeSince _timeSinceArmed = 0f;
	private TimeSince _timeSinceDug = 0f;

	public override void ShareData()
	{
		base.ShareData();
		if ( !GrubsTerrain.Instance.IsValid() )
			return;

		WorldPosition = ProjectileTarget.WithZ( GrubsTerrain.Instance.WorldTextureHeight + 256f );
	}

	protected override void OnFixedUpdate()
	{
		base.OnFixedUpdate();

		if ( IsProxy || !Physics.IsValid() || !Physics.PhysicsBody.IsValid() || !Movement.IsValid() || !Explosive.IsValid() )
			return;

		var startPos = WorldPosition;
		var endPos = startPos + Vector3.Down * DigLength;

		var tr = Scene.Trace.Body( Physics.PhysicsBody, endPos )
			.WithAnyTags( "player", "solid" )
			.WithoutTags( "dead" )
			.IgnoreGameObjectHierarchy( GameObject.Root )
			.Run();

		var hitTerrain = false;
		if ( tr.Hit && tr.GameObject.IsValid() )
		{
			var hit = tr.GameObject;
			if ( hit.Tags.Has( "terrain" ) )
			{
				hitTerrain = true;
				if ( !_isArmed )
				{
					_timeSinceArmed = 0f;
					_isArmed = true;
				}

				_timeSinceDug = 0f;
				Movement.OverrideMovement = Movement.Movement / 4f;
			}
			else
			{
				Explosive.Explode();
				return;
			}
		}
		else
		{
			if ( _timeSinceDug > 0.2f )
			{
				Movement.OverrideMovement = Vector3.Zero;
			}
		}

		if ( (_isArmed && _timeSinceArmed > TimeBeforeDetonation) || Vector3.DistanceBetween( WorldPosition, ProjectileTarget ) < 10f )
		{
			Explosive.Explode();
			return;
		}

		if ( hitTerrain && GrubsTerrain.Instance.IsValid() )
		{
			using ( Rpc.FilterInclude( c => c.IsHost ) )
			{
				GrubsTerrain.Instance.SubtractLine( new Vector2( startPos.x, startPos.z ),
					new Vector2( endPos.x, endPos.z ), DigWidth, 1 );
				GrubsTerrain.Instance.ScorchLine( new Vector2( startPos.x, startPos.z ),
					new Vector2( endPos.x, endPos.z ),
					DigWidth + 8f );
			}
		}
	}
}
