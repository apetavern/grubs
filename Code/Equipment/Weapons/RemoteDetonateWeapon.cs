using Grubs.Equipment.Gadgets.Projectiles;
using Grubs.Pawn;
using Grubs.UI;

namespace Grubs.Equipment.Weapons;

public sealed class RemoteDetonateWeapon : Weapon
{
	private ExplosiveProjectile Projectile { get; set; }
	public ExplosiveProjectile ActiveProjectile => Projectile;

	private bool _projectileExploded;

	protected override void HandleComplexFiringInput()
	{
		base.HandleComplexFiringInput();

		if ( _projectileExploded || (IsFiring && !Projectile.IsValid()) )
		{
			_projectileExploded = false;
			Projectile = null;
			ForceHideWeapon = false;
			FireFinished();
			return;
		}

		if ( Projectile.IsValid() && GrubFollowCamera.Local.IsValid() )
			GrubFollowCamera.Local.QueueTarget( Projectile.GameObject );

		var firePressed = OwnerInput?.FirePressed ?? Input.Pressed( "fire" );

		if ( firePressed && IsFiring && Projectile.IsValid() )
		{
			FireFinished();

			Projectile.Explode();

			_projectileExploded = false;
			Projectile = null;
			ForceHideWeapon = false;

			return;
		}

		if ( firePressed && !IsFiring )
		{
			IsFiring = true;
			ForceHideWeapon = true;
			if ( OnFire is not null )
				OnFire.Invoke( 100 );
			else
				FireImmediate();

			if ( Projectile.IsValid() )
			{
				Projectile.ProjectileExploded += () =>
				{
					_projectileExploded = true;
					WeaponInfoPanel?.GameObject?.Destroy();
				};
			}
		}
	}

	public void ReceiveProjectile( GameObject ProjectileObject )
	{
		Projectile = ProjectileObject.Components.Get<ExplosiveProjectile>();

		if ( WeaponInfoPanel is null )
			return;

		WeaponInfoPanel.Target = ProjectileObject;
		WeaponInfoPanel.Inputs = new Dictionary<string, string>()
		{
			{ "fire", "Detonate" }
		};
	}
}
