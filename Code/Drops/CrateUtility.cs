namespace Grubs.Drops;

[Title( "Grubs - Crate Utility" ), Category( "Utility" )]
public sealed class CrateUtility : Component
{
	[Property] public GameObject WeaponsCratePrefab { get; set; }
	[Property] public GameObject HealthCratePrefab { get; set; }
	[Property] public GameObject ToolsCratePrefab { get; set; }

	public static CrateUtility Instance { get; set; }

	public CrateUtility()
	{
		Instance = this;
	}

	public GameObject SpawnCrate( DropType dropType )
	{
		var prefab = dropType switch
		{
			DropType.Weapon => WeaponsCratePrefab,
			DropType.Health => HealthCratePrefab,
			DropType.Tool => ToolsCratePrefab,
			_ => WeaponsCratePrefab
		};

		if ( !prefab.IsValid() )
			return null;

		var go = prefab.Clone();
		if ( !go.IsValid() )
			return null;

		go.Network.SetOrphanedMode( NetworkOrphaned.Host );
		go.NetworkSpawn();

		return go;
	}
}
