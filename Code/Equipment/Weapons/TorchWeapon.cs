using Grubs.Common;
using Grubs.Equipment.Weapons;
using Grubs.Terrain;

namespace Grubs;

[Title( "Grubs - Torch Weapon" ), Category( "Equipment" )]
public sealed class TorchWeapon : Weapon
{
	[Property] private float TorchSize { get; set; } = 10f;
	[Property] private GameObject TorchFlame { get; set; }

	[Sync] private bool TorchFlameEnabled { get; set; }

	private TimeSince _timeSinceLastTorchSound;
	private TimeSince _timeSinceLastCarve;

	protected override void OnUpdate()
	{
		var pc = Equipment?.Grub?.PlayerController;

		if ( TorchFlame.IsValid() )
		{
			TorchFlame.Enabled = TorchFlameEnabled;

			if ( pc.IsValid() )
			{
				TorchFlame.WorldPosition = GetStartPosition();
				TorchFlame.WorldRotation = Rotation.LookAt( pc.Facing * pc.EyeRotation.Forward );
			}
		}

		base.OnUpdate();
	}

	protected override void HandleComplexFiringInput()
	{
		base.HandleComplexFiringInput();

		var pc = Equipment.Grub.PlayerController;
		if ( !pc.IsValid() )
			return;

		var startPos = GetStartPosition();

		var input = OwnerInput;
		IsFiring |= input?.FireDown ?? Input.Down( "fire" );

		if ( !IsProxy )
			TorchFlameEnabled = IsFiring && Equipment.Deployed;

		if ( IsFiring )
		{
			TimesUsed += Time.Delta * ((input?.FirePressed ?? Input.Pressed( "fire" )) ? StartMultiplier : 1f);

			if ( TimesUsed >= MaxUses )
			{
				if ( TorchFlame.IsValid() )
					TorchFlame.Enabled = false;
				FireFinished();
				return;
			}

			var endPos = startPos + pc.Facing * pc.EyeRotation.Forward * 2f;

			if ( _timeSinceLastTorchSound > 0.2f )
			{
				FireEffects( startPos, endPos );
				_timeSinceLastTorchSound = 0f;
			}

			if ( !IsProxy && _timeSinceLastCarve > 0.05f && GrubsTerrain.Instance.IsValid() )
			{
				_timeSinceLastCarve = 0f;
				using ( Rpc.FilterInclude( c => c.IsHost ) )
				{
					GrubsTerrain.Instance.SubtractLine( new Vector2( startPos.x, startPos.z ),
						new Vector2( endPos.x, endPos.z ), TorchSize, 1 );
					GrubsTerrain.Instance.ScorchLine( new Vector2( startPos.x, startPos.z ),
						new Vector2( endPos.x, endPos.z ),
						TorchSize + 8f );
				}
			}
		}
	}

	[Rpc.Broadcast]
	public void FireEffects( Vector3 startPos, Vector3 endPos )
	{
		if ( !Equipment.IsValid() || !Equipment.Grub.IsValid() )
			return;

		Sound.Play( UseSound, Equipment.Grub.WorldPosition );

		if ( IsProxy )
			return;

		var tr = Scene.Trace.Ray( startPos, endPos )
						.WithAnyTags( "solid", "player", "pickup" )
						.WithoutTags( "dead" )
						.IgnoreGameObjectHierarchy( Equipment.Grub.GameObject )
						.Run();

		if ( !tr.Hit )
			return;

		if ( tr.GameObject.Components.TryGet<Health>( out var health, FindMode.EverythingInSelfAndAncestors ) )
		{
			health.TakeDamage( GrubsDamageInfo.FromFire( 1, Equipment.Grub.Id, Equipment.Grub.Name, tr.HitPosition ) );
		}
	}

	public override void FireFinished()
	{
		TorchFlameEnabled = false;

		base.FireFinished();
	}

	public override void OnHolster()
	{
		TorchFlameEnabled = false;

		base.OnHolster();
	}
}
