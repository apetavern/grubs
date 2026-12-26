using GrubsEquipment = Grubs.Equipment.Equipment;
using Grubs.Equipment.Gadgets.Projectiles;
using Grubs.Pawn;
using Grubs.Systems.GameMode;
using Grubs.Systems.Pawn;
using Grubs.UI;

namespace Grubs.Equipment.Weapons;

[Title( "Grubs - Weapon" ), Category( "Equipment" )]
public partial class Weapon : Component
{
	public delegate void OnFireDelegate( int charge );
	public delegate void OnFireFinishedDelegate();

	[Property] public required GrubsEquipment Equipment { get; set; }

	[Property] public float Cooldown { get; set; } = 2f;
	[Property] public bool CanFireWhileMoving { get; set; } = false;
	[Property] public bool CanSwapAfterUse { get; set; } = false;
	[Property] public bool CanSwapDuringUse { get; set; } = false;
	[Property] public int MaxUses { get; set; } = 1;
	[Property] public int StartMultiplier { get; set; } = 1;
	[Property] public FiringType FiringType { get; set; } = FiringType.Instant;
	[Property] public AmmoType AmmoType { get; set; } = AmmoType.Numbered;
	[Property] public SoundEvent UseSound { get; set; }
	[Property] public GameObject Muzzle { get; set; }
	[Property] public OnFireDelegate OnFire { get; set; }
	[Property] public OnFireFinishedDelegate OnFireFinished { get; set; }

	public bool IsFiring { get; set; }
	public bool IsCharging { get; set; }
	public bool ForceHideWeapon { get; set; }
	public TimeSince TimeSinceLastUsed { get; set; }
	public float TimesUsed { get; set; }

	protected WeaponInfo WeaponInfoPanel;

	private int _weaponCharge;
	private bool _fireFinishedThisShot;
	private TimeSince _timeSinceDeployed;
	private SoundHandle ChargeSound { get; set; }

	private SkinnedModelRenderer ChargeGauge { get; set; }

	protected override void OnStart()
	{
		base.OnStart();

		TimeSinceLastUsed = Cooldown;

		Sound.Preload( "charge" );
	}

	protected override void OnUpdate()
	{
		if ( Equipment.Grub is not { } grub )
			return;

		if ( IsProxy || !Equipment.Deployed )
			return;

		if ( TimeSinceLastUsed < Cooldown )
			return;

		if ( !CanFireWhileMoving && !grub.PlayerController.IsOnRope && !grub.PlayerController.Velocity.IsNearlyZero( 0.002f ) )
			return;

		if ( TimesUsed >= MaxUses )
			return;

		var input = OwnerInput;
		var isBot = IsBotOwner;

		// Prevent clicking a weapon in the Inventory UI from accidentally firing it on the same click.
		if ( !isBot && ((grub.Owner?.Inventory?.InventoryOpen ?? false) || _timeSinceDeployed < 0.18f) )
			return;

		if ( FiringType is FiringType.Charged )
		{
			if ( input?.FireDown ?? Input.Down( "fire" ) )
			{
				OnChargedHeld();
				if ( _weaponCharge < 100 )
					return;
			}

			if ( (input?.FireReleased ?? Input.Released( "fire" )) || _weaponCharge >= 100 )
			{
				IsFiring = true;
				IsCharging = false;
				ChargeSound?.Stop();

				FireEffects( GetStartPosition() );

				if ( ChargeGauge.IsValid() && ChargeGauge.GameObject.IsValid() )
					ChargeGauge.GameObject.Enabled = false;

				_fireFinishedThisShot = false;

				if ( OnFire is not null )
					OnFire.Invoke( _weaponCharge );
				else
					FireCharged( _weaponCharge );

				TimeSinceLastUsed = 0;
				_weaponCharge = 0;

				if ( !_fireFinishedThisShot )
					FireFinished();
			}
		}
		else if ( FiringType is FiringType.Instant )
		{
			if ( input?.FirePressed ?? Input.Pressed( "fire" ) )
			{
				IsFiring = true;

				FireEffects( GetStartPosition() );

				if ( OnFire is not null )
					OnFire.Invoke( 100 );
				else
					FireImmediate();

				TimeSinceLastUsed = 0;

				if ( !isBot && Input.UsingController ) Input.TriggerHaptics( 0, 0.25f, rightTrigger: 0.25f );
			}
		}
		else if ( FiringType is FiringType.Cursor )
		{
			if ( input?.FirePressed ?? Input.Pressed( "fire" ) )
			{
				IsFiring = true;

				if ( OnFire is not null )
					OnFire.Invoke( 100 );
				else
					FireImmediate();

				TimeSinceLastUsed = 0;

				if ( !isBot && Input.UsingController ) Input.TriggerHaptics( 0, 0.25f, rightTrigger: 0.25f );
			}
		}
		else if ( FiringType is FiringType.Complex )
		{
			HandleComplexFiringInput();
		}
		else if ( FiringType is FiringType.Continuous )
		{
			if ( (input?.FireDown ?? Input.Down( "fire" )) && TimesUsed < MaxUses && TimeSinceLastUsed > Cooldown )
			{
				IsFiring = true;

				FireEffects( GetStartPosition() );

				_fireFinishedThisShot = false;

				if ( OnFire is not null )
					OnFire.Invoke( 100 );
				else
					FireImmediate();

				if ( !isBot && Input.UsingController ) Input.TriggerHaptics( 0, 0.25f, rightTrigger: 0.25f );

				TimeSinceLastUsed = 0;
				if ( StartMultiplier > 1 && (input?.FirePressed ?? Input.Pressed( "fire" )) )
					TimesUsed += StartMultiplier - 1;

				if ( !_fireFinishedThisShot )
					FireFinished();
			}
		}
	}

	public PlayerInput OwnerInput => Equipment?.Grub?.Owner?.PlayerInput;
	public bool IsBotOwner => Equipment?.Grub?.Owner?.IsBot ?? false;
	public int CurrentCharge => _weaponCharge;

	protected virtual void FireImmediate() { }
	protected virtual void FireCharged( int charge ) { }
	protected virtual void HandleComplexFiringInput() { }

	public static GameObject SpawnProjectile( Weapon source, GameObject projectile, int charge )
	{
		var go = projectile.Clone();
		go.NetworkSpawn();
		if ( go.Components.TryGet( out Projectile pc ) )
		{
			pc.SourceId = source.Id;
			pc.Charge = charge;
		}

		source.TimeSinceLastUsed = 0f;
		return go;
	}

	public virtual void OnDeploy()
	{
		_timeSinceDeployed = 0f;

		if ( IsProxy )
			return;

		var prefab = ResourceLibrary.Get<PrefabFile>( "prefabs/world/weaponinfo.prefab" );
		var panel = SceneUtility.GetPrefabScene( prefab ).Clone();

		if ( !panel.IsValid() )
			return;

		WeaponInfoPanel = panel.Components.Get<WeaponInfo>();
		if ( !WeaponInfoPanel.IsValid() )
			return;

		WeaponInfoPanel.Target = Equipment?.Grub?.GameObject;
		WeaponInfoPanel.Weapon = this;
	}

	public virtual void OnHolster()
	{
		IsFiring = false;
		WeaponInfoPanel?.GameObject?.Destroy();
		if ( ChargeGauge.IsValid() && ChargeGauge.GameObject.IsValid() )
			ChargeGauge.GameObject.Enabled = false;
	}

	public virtual void FireFinished()
	{
		_fireFinishedThisShot = true;
		IsFiring = false;
		TimesUsed++;

		if ( GrubFollowCamera.Local.IsValid() )
			GrubFollowCamera.Local.AutomaticRefocus = true;

		if ( TimesUsed >= MaxUses )
		{
			if ( !Equipment.IsValid() || !Equipment.Grub.IsValid() )
				return;

			var grub = Equipment.Grub;

			// re-write this nonsense next time you see this and have free time

			if ( !CanSwapAfterUse )
			{
				if ( grub.Owner.IsValid() )
					grub.Owner.OnFired();
				EquipmentUsedRpc( Equipment );

				// If this weapon was used while hanging on a Ninja Rope, immediately holster it (consuming ammo)
				// and return control to the attached rope so the player can swing and rope-jump away during grace!
				if ( grub.PlayerController.IsValid() && grub.PlayerController.IsOnRope && grub.Owner.IsValid() && grub.Owner.Inventory.IsValid() )
				{
					grub.Owner.Inventory.ResumeAttachedRope( afterWeaponFired: true );
				}
			}
			else
			{
				if ( grub.Owner.IsValid() && grub.Owner.Inventory.IsValid() )
					grub.Owner.Inventory.HolsterActive();
			}
		}

		OnFireFinished?.Invoke();
	}

	private TimeSince _startedCharging;
	protected void OnChargedHeld()
	{
		if ( !IsCharging )
			_startedCharging = 0f;

		if ( ChargeSound == null || !ChargeSound.IsPlaying )
			ChargeSound = Sound.Play( "charge" );

		if ( !ChargeGauge.IsValid() )
		{
			ChargeGauge = new GameObject().Components.Create<SkinnedModelRenderer>();
			ChargeGauge.Model = Model.Load( "particles/weaponcharge/weapon_charge.vmdl" );
			ChargeGauge.MaterialOverride = ChargeGauge.Materials.GetOriginal( 0 )?.CreateCopy();
			ChargeGauge.RenderOptions.Game = false;
			ChargeGauge.RenderOptions.Overlay = true;
			ChargeGauge.RenderOptions.Bloom = true;
		}
		ChargeGauge.GameObject.Enabled = true;

		IsCharging = true;

		var muzzle = GetMuzzleTransform();

		ChargeGauge.WorldPosition = muzzle.Position.WithY( 495f );
		ChargeGauge.WorldRotation = Rotation.LookAt( GetMuzzleForward() ) * Rotation.FromPitch( 90 );
		(ChargeGauge.MaterialOverride ?? ChargeGauge.Materials.GetOriginal( 0 ))?.Set( "g_flfadeamount", _weaponCharge / 100f );

		_weaponCharge = (int)Math.Clamp( _startedCharging / 2f * 100f, 0f, 100f );

		if ( !IsBotOwner && Input.UsingController ) Input.TriggerHaptics( 0, _weaponCharge / 100f, rightTrigger: _weaponCharge / 100f );
	}

	public Vector3 GetStartPosition( bool isDroppable = false, Systems.Pawn.Grubs.Grub grubOverride = null )
	{
		if ( !Scene.IsValid() )
			return Vector3.Zero;

		var grub = grubOverride.IsValid() ? grubOverride : (Equipment.IsValid() ? Equipment.Grub : null);
		if ( !grub.IsValid() )
			return Vector3.Zero;

		if ( FiringType is FiringType.Cursor )
			return Vector3.Zero;

		var controller = grub.CharacterController;

		if ( !controller.IsValid() )
			return Vector3.Zero;

		if ( isDroppable )
		{
			if ( grub.PlayerController.IsValid() && grub.PlayerController.IsOnRope )
			{
				var center = (grub.WorldPosition + Vector3.Up * 14f).WithY( 512f );
				var ropeDropTr = Scene.Trace.Ray( center, center + Vector3.Down * 12f )
					.IgnoreGameObjectHierarchy( grub.GameObject )
					.IgnoreGameObject( GameObject )
					.WithoutTags( "projectile", "tool" )
					.Radius( 2f )
					.Run();
				return ropeDropTr.EndPosition.WithY( 512f );
			}

			// Perform a forward trace to find the position to drop the item
			var dropTr = Scene.Trace.Ray( grub.EyePosition.Position,
					grub.EyePosition.Position + grub.WorldRotation.Forward * 25f )
				.IgnoreGameObjectHierarchy( grub.GameObject )
				.IgnoreGameObject( GameObject )
				.Radius( 1f )
				.Run();

			var startPosition = dropTr.EndPosition;

			if ( dropTr.Hit )
			{
				startPosition -= grub.WorldRotation.Forward * 10f;
			}

			return startPosition.WithY( 512 );
		}

		var muzzle = Equipment.IsValid() && Equipment.Grub == grub ? GetMuzzleTransform() : grub.EyePosition;

		var position = muzzle.Position + grub.WorldRotation.Forward * 4f;
		var tr = Scene.Trace.Ray( controller.BoundingBox.Center + grub.WorldPosition, position )
			.IgnoreGameObjectHierarchy( grub.GameObject )
			.WithoutTags( "projectile" )
			.Radius( 1f )
			.Run();

		return tr.EndPosition.WithY( 512 );
	}

	public Transform GetMuzzleTransform()
	{
		if ( !Equipment.IsValid() || !Equipment.Grub.IsValid() )
			return Transform.World;

		var muzzleTransform = Equipment.Model.GetAttachment( "muzzle" );
		return muzzleTransform ?? Equipment.Grub.EyePosition;
	}

	public Vector3 GetMuzzleForward()
	{
		if ( !Equipment.IsValid() || !Equipment.Grub.IsValid() || !Equipment.Grub.PlayerController.IsValid() )
			return 0f;

		if ( Equipment.Model.TryGetBoneTransform( "muzzle", out var tx ) )
		{
			return tx.Rotation.Forward;
		}

		return Equipment.Grub.PlayerController.EyeRotation.Forward * Equipment.Grub.PlayerController.Facing;
	}

	public string GetFireInputActionDescription()
	{
		return FiringType switch
		{
			FiringType.Instant => "Fire",
			FiringType.Complex => "Fire",
			FiringType.Charged => "Fire (Hold)",
			FiringType.Continuous => "Fire (Hold)",
			FiringType.Cursor => "Set Target",
			_ => string.Empty
		};
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	private void EquipmentUsedRpc( GrubsEquipment equipment )
	{
		BaseGameMode.Current.EquipmentUsed( equipment );
	}

	[Rpc.Broadcast]
	private void FireEffects( Vector3 position )
	{
		Sound.Play( UseSound, position );
	}

	protected override void OnDestroy()
	{
		base.OnDestroy();

		if ( ChargeGauge.IsValid() && ChargeGauge.GameObject.IsValid() )
			ChargeGauge.GameObject.Destroy();
	}
}
