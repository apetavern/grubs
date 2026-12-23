using Grubs.Helpers;
using Grubs.Pawn;
using Grubs.Systems.Pawn.Grubs;

namespace Grubs.Common;

[Title( "Grubs - Kill Zone" ), Category( "Grubs" )]
public class KillZone : Component, Component.ITriggerListener
{

	[Property] public SoundEvent KillSound { get; set; }

	public void OnTriggerEnter( Collider other )
	{
		// kidd: Workaround for ArcProjectile being destroyed immediately for non-owner clients,
		// despite the Transform appearing to be fine. Probably an interp bug, but Transform.ClearInterpolation()
		// in ArcProjectile.OnStart() didn't do SHIT.
		// kidd 7/2/24: Added Transform.ClearInterpolation to ArcProjectile.OnStart() because this same bug started popping.
		// It fixed it, but removing this code caused it to start happening on other clients again...
		var otherOwner = other.GameObject.Root.Network.Owner;
		if ( otherOwner == null )
		{
			if ( !Networking.IsHost )
				return;
		}
		else if ( otherOwner != Connection.Local )
		{
			return;
		}

		if ( other.WorldPosition == 0f )
			return;

		CollisionEffects( other.Transform.World );

		if ( other.GameObject.Components.TryGet( out Grub grub, FindMode.EverythingInSelfAndAncestors ) )
		{
			grub.Health.TakeDamage( GrubsDamageInfo.FromKillZone( other.WorldPosition ), true );
		}
		else if ( other.GameObject.Components.TryGet( out Mountable mountable, FindMode.EverythingInSelfAndAncestors ) )
		{
			var mountableGrub = mountable.Grub;
			if ( mountableGrub.IsValid() )
				mountableGrub.Health.TakeDamage( GrubsDamageInfo.FromKillZone( other.WorldPosition ), true );
			
			mountable.Dismount();
		}
		else
		{
			DestroyObjectWithTags( other.GameObject, "projectile", "drop" );
		}
	}

	private void DestroyObjectWithTags( GameObject go, params string[] args )
	{
		foreach ( var tag in args )
		{
			if ( go.Tags.Has( "ignore_killzone" ) )
				continue;

			if ( go.Tags.Has( tag ) && go.WorldPosition != 0f )
				go.Destroy();
		}
	}

	public void OnTriggerExit( Collider other )
	{
	}

	private const string WaterSplashParticlesPath = "particles/watersplash/water_splash.prefab";
	
	[Rpc.Broadcast]
	public void CollisionEffects( Transform transform )
	{
		if ( KillSound is not null )
			Sound.Play( KillSound, transform.Position );

		var go = GameObject.Clone( WaterSplashParticlesPath );
		go.WorldPosition = transform.Position;
	}
}
