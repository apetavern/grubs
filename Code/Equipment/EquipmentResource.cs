namespace Grubs.Equipment;

[GameResource( "Equipment", "geq", "Describes a piece of equipment", Icon = "hardware" )]
public class EquipmentResource : GameResource
{
	public string Name { get; set; } = "Equipment";
	public string Description { get; set; } = "Equipment definition.";
	[ResourceType( "jpg" )] public string Icon { get; set; } = "";
	public EquipmentType Type { get; set; } = EquipmentType.Weapon;

	public required PrefabFile EquipmentPrefab { get; set; }

	/// <summary>
	/// Whether the player's hat should be hidden while this equipment is deployed.
	/// </summary>
	public bool HideHatWhenDeployed { get; set; } = false;

	/// <summary>
	/// The default amount of ammo a piece of equipment has.
	/// -1 represents unlimited ammo.
	/// 0 starts unavailable in the inventory and is granted by crate pickups.
	/// Greater than 0 is the starting ammo count.
	/// </summary>
	[Description( "Starting ammo: -1 = unlimited, 0 = unavailable until picked up from a crate, >0 = starting ammo." )]
	[Category( "Drops" )] public int DefaultAmmo { get; set; } = 1;

	/// <summary>
	/// Relative crate weight for this equipment. 0 means it will not spawn from a crate.
	/// Negative, NaN or infinite values are invalid and treated as 0.
	/// The actual share is weight * add-on drop multiplier / sum of enabled weights.
	/// </summary>
	[Description( "Relative crate weight. 0 = never from crates. Share = weight * add-on multiplier / sum of active weights." )]
	[Category( "Drops" )] public float DropChance { get; set; } = 1f;

	public static IEnumerable<EquipmentResource> All => ResourceLibrary.GetAll<EquipmentResource>();

	public static IEnumerable<EquipmentResource> AllOfType( EquipmentType type )
	{
		return ResourceLibrary.GetAll<EquipmentResource>().Where( res => res.Type == type );
	}
}

public enum EquipmentType
{
	Weapon,
	Tool
};
