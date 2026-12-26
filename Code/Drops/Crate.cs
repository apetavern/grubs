using Grubs.Common;
using Grubs.Equipment;
using Grubs.Helpers;
using Grubs.Pawn;
using Grubs.Systems.GameMode;
using Grubs.Systems.Pawn.Grubs;
using Grubs.Systems.Wind;

namespace Grubs.Drops;

[Title( "Grubs - Crate" ), Category( "Grubs" )]
public sealed class Crate : Component, Component.ITriggerListener, Component.ICollisionListener, IResolvable
{
	private static readonly Logger Log = new( "Crate" );
	private const string CrateParachuteModelPath = "models/crates/crate_parachute/crate_parachute.vmdl";
	private const string ParachuteDeploySound = "sounds/weapons/parachute/parachute_deploy.sound";
	private const string ParachuteDisengageSound = "sounds/weapons/parachute/parachute_disengage.sound";
	private static readonly Vector3 ParachuteAttachLocalOffset = new( 0f, 0f, -7.485192f );

	[Property] public DropType DropType { get; set; } = DropType.Weapon;
	[Property] public SoundEvent PickupSound { get; set; }
	[Property] public float ParachuteFallSpeed { get; set; } = 110f;
	[Property] public float ParachuteWindDrift { get; set; } = 22f;

	[Sync( SyncFlags.FromHost )]
	public bool IsParachuting { get; private set; }

	private bool _pickedUp;
	private bool _wasParachutingVisual;
	private bool _landedByCollision;
	private TimeSince _timeSinceParachuteStarted;
	private Rigidbody _body;
	private ParachuteVisual _parachuteVisual;

	public bool Resolved => !IsParachuting || _timeSinceParachuteStarted > 4.5f;

	protected override void OnStart()
	{
		base.OnStart();
		_body = Components.Get<Rigidbody>();
	}

	public void DeployParachute()
	{
		if ( !Networking.IsHost || !IsValid )
			return;

		// Only open a chute if spawning in open air above terrain.
		var tr = Scene.Trace.Ray( WorldPosition + Vector3.Up * 8f, WorldPosition + Vector3.Down * 28f )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		if ( tr.Hit )
			return;

		IsParachuting = true;
		_landedByCollision = false;
		_timeSinceParachuteStarted = 0f;

		_body ??= Components.Get<Rigidbody>();
		if ( _body.IsValid() )
		{
			_body.GravityScale = 0.15f;
			_body.Velocity = new Vector3( _body.Velocity.x * 0.25f, 0f, MathF.Max( _body.Velocity.z, -ParachuteFallSpeed ) );
			_body.AngularVelocity = Vector3.Zero;
		}
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		if ( IsParachuting && !_wasParachutingVisual )
		{
			_wasParachutingVisual = true;
			SpawnParachuteVisual();
		}
		else if ( !IsParachuting && _wasParachutingVisual )
		{
			_wasParachutingVisual = false;
			CollapseParachuteVisual();
		}

		if ( IsParachuting && _parachuteVisual.IsValid() )
		{
			_body ??= Components.Get<Rigidbody>();
			_parachuteVisual.HorizontalVelocity = _body.IsValid() ? _body.Velocity.x : 0f;
		}
	}

	protected override void OnFixedUpdate()
	{
		base.OnFixedUpdate();

		if ( IsProxy || !IsParachuting )
			return;

		_body ??= Components.Get<Rigidbody>();
		if ( !_body.IsValid() )
		{
			LandParachute();
			return;
		}

		// Gently regulate descent speed and drift slightly with wind.
		var vel = _body.Velocity;
		if ( vel.z < -ParachuteFallSpeed )
			vel.z = MathX.Lerp( vel.z, -ParachuteFallSpeed, Time.Delta * 10f );
		else
			vel.z = MathF.Max( -ParachuteFallSpeed, vel.z );

		var targetWindX = WindSystem.Instance.IsValid() && WindSystem.Instance.WindEnabled
			? WindSystem.Instance.WindForce * ParachuteWindDrift
			: 0f;
		vel.x = MathX.Lerp( vel.x, targetWindX, Time.Delta * 3.5f );
		vel.y = 0f;

		_body.Velocity = vel;
		_body.AngularVelocity = Vector3.Zero;
		WorldPosition = WorldPosition.WithY( 512f );

		var groundTrace = Scene.Trace.Ray( WorldPosition + Vector3.Up * 6f, WorldPosition + Vector3.Down * 4f )
			.Size( new BBox( new Vector3( -10f, -10f, 0f ), new Vector3( 10f, 10f, 4f ) ) )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		if ( _landedByCollision || groundTrace.Hit || _timeSinceParachuteStarted > 10f )
		{
			LandParachute();
		}
	}

	private void LandParachute()
	{
		if ( !IsParachuting )
			return;

		IsParachuting = false;
		_landedByCollision = false;

		if ( _body.IsValid() )
		{
			// Restore full gravity and damp landing velocity so crates settle cleanly without bouncing off cliffs.
			_body.GravityScale = 1f;
			_body.Velocity = new Vector3( _body.Velocity.x * 0.2f, 0f, MathF.Min( 0f, _body.Velocity.z * 0.1f ) );
			_body.AngularVelocity = Vector3.Zero;
		}
	}

	private void SpawnParachuteVisual()
	{
		if ( _parachuteVisual.IsValid() && _parachuteVisual.GameObject.IsValid() )
			_parachuteVisual.GameObject.Destroy();

		var chuteGo = Scene.CreateObject();
		chuteGo.Name = "Crate Parachute";
		chuteGo.Flags = GameObjectFlags.NotNetworked;
		chuteGo.SetParent( GameObject, false );
		chuteGo.LocalPosition = ParachuteAttachLocalOffset;
		chuteGo.LocalRotation = Rotation.Identity;

		var smr = chuteGo.Components.Create<SkinnedModelRenderer>();
		smr.Model = Model.Load( CrateParachuteModelPath );
		smr.UseAnimGraph = false;

		_parachuteVisual = chuteGo.Components.Create<ParachuteVisual>();
		_parachuteVisual.Renderer = smr;
		_parachuteVisual.BeginDeploy();

		Sound.Play( ParachuteDeploySound, WorldPosition );
	}

	private void CollapseParachuteVisual()
	{
		Sound.Play( ParachuteDisengageSound, WorldPosition );

		if ( _parachuteVisual.IsValid() )
		{
			_parachuteVisual.BeginCollapse( destroyOnComplete: true );
			_parachuteVisual = null;
		}
	}

	public void OnCollisionStart( Collision collision )
	{
		if ( IsProxy || !IsParachuting )
			return;

		var otherGo = collision.Other.GameObject;
		if ( !otherGo.IsValid() || otherGo.Tags.Has( "player" ) )
			return;

		_landedByCollision = true;
	}

	public void OnTriggerEnter( Collider other )
	{
		if ( _pickedUp )
			return;

		if ( other.GameObject.Tags.Has( "player" ) )
		{
			switch ( DropType )
			{
				case DropType.Weapon:
					HandleEquipmentCrateTrigger( other );
					break;
				case DropType.Health:
					HandleHealthCrateTrigger( other );
					break;
				case DropType.Tool:
					HandleEquipmentCrateTrigger( other, true );
					break;
			}
		}
	}

	private void HandleEquipmentCrateTrigger( Collider other, bool isTool = false )
	{
		if ( Connection.Local != other.GameObject.Root.Network.Owner )
			return;

		EquipmentResource equipmentResource;
		if ( BaseGameMode.Current is FreeForAll ffa && ffa.ActiveMatchMode == GrubsConfig.MatchMode.RopeAndMelee )
		{
			var type = isTool ? EquipmentType.Tool : EquipmentType.Weapon;
			equipmentResource = CrateDrops.RollFiltered( type, FreeForAll.IsAllowedInRopeAndMeleeCrate );
		}
		else if ( BaseGameMode.Current is FreeForAll ffa2 && ffa2.ActiveMatchMode == GrubsConfig.MatchMode.Knockback )
		{
			var type = isTool ? EquipmentType.Tool : EquipmentType.Weapon;
			equipmentResource = CrateDrops.RollFiltered( type, FreeForAll.IsAllowedInKnockbackCrate );
		}
		else if ( BaseGameMode.Current is FreeForAll ffa3 && ffa3.ActiveMatchMode == GrubsConfig.MatchMode.Minefield && !isTool )
		{
			equipmentResource = CrateDrops.RollFiltered( EquipmentType.Weapon, FreeForAll.IsAllowedInMinefieldWeaponCrate );
		}
		else
		{
			equipmentResource = isTool ? CrateDrops.RollTool() : CrateDrops.RollWeapon();
		}

		if ( equipmentResource is null )
		{
			Log.Warning( "Equipment crate rolled an empty drop pool; leaving crate in place." );
			return;
		}

		var grub = other.GameObject.Root.Components.Get<Grub>( FindMode.EverythingInSelfAndAncestors | FindMode.EverythingInChildren );
		var inventory = grub.IsValid() ? grub.Owner?.Inventory : null;

		if ( inventory is not null )
		{
			var equipment = inventory.Equipment.FirstOrDefault( e =>
				e.Data == equipmentResource
				|| (e.Data is not null && string.Equals( e.Data.ResourcePath, equipmentResource.ResourcePath, StringComparison.OrdinalIgnoreCase )) );

			if ( equipment is null )
			{
				Log.Warning( $"Crate rolled '{equipmentResource.ResourcePath}' but the player inventory has no matching equipment; leaving crate in place." );
				return;
			}

			_pickedUp = true;
			PickupEffects();
			equipment.IncrementAmmo();
			if ( grub.Owner.IsValid() && BaseGameMode.Current.IsValid() )
				BaseGameMode.Current.RecordCratePickupRpc( grub.Owner );

			if ( WorldPopupHelper.Instance.IsValid() )
			{
				using ( Rpc.FilterInclude( grub.Network.Owner ) )
				{
					WorldPopupHelper.Instance.CreatePickupPopup( grub.GameObject.Id, equipmentResource.Icon );
				}
			}

			DestroyCrate();
			return;
		}

		Log.Warning( $"Crate pickup by a grub without a valid inventory; ignoring '{equipmentResource.ResourcePath}'." );
	}

	private void HandleHealthCrateTrigger( Collider other )
	{
		if ( Connection.Local != other.GameObject.Root.Network.Owner )
			return;

		var grub = other.GameObject.Root.Components.Get<Grub>( FindMode.EverythingInSelfAndAncestors | FindMode.EverythingInChildren );
		if ( !grub.IsValid() || !grub.Health.IsValid() )
			return;

		_pickedUp = true;
		PickupEffects();
		grub.Health.Heal( 25f );
		if ( grub.Owner.IsValid() && BaseGameMode.Current.IsValid() )
			BaseGameMode.Current.RecordCratePickupRpc( grub.Owner );

		DestroyCrate();
	}

	[Rpc.Owner]
	public void DestroyCrate() => GameObject.Destroy();

	[Rpc.Broadcast]
	private void PickupEffects()
	{
		if ( PickupSound != null )
			Sound.Play( PickupSound, WorldPosition );
	}
}
