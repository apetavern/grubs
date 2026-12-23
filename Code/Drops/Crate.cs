using Grubs.Equipment;
using Grubs.Helpers;
using Grubs.Pawn;
using Grubs.Systems.GameMode;
using Grubs.Systems.Pawn.Grubs;

namespace Grubs.Drops;

[Title( "Grubs - Crate" ), Category( "Grubs" )]
public sealed class Crate : Component, Component.ITriggerListener
{
	private static readonly Logger Log = new( "Crate" );

	[Property] public DropType DropType { get; set; } = DropType.Weapon;
	[Property] public SoundEvent PickupSound { get; set; }

	private bool _pickedUp;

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
