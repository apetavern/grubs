using Grubs.Equipment.Weapons;
using Grubs.Helpers;

namespace Grubs.Addons;

/// <summary>
/// Small documented helper facade for add-on .csx scripts. It only removes repeated boilerplate;
/// networking rules still follow the normal Grubs patterns (IsProxy, [Sync], [Rpc.*], host authority).
/// </summary>
public static class AddonAPI
{
	private static readonly Logger Log = new( "GrubsAddon" );
	private static readonly HashSet<string> WarningOnceMessages = new();

	public static bool IsHost => Networking.IsHost;

	public static bool IsOwner( Component component )
	{
		return component.IsValid()
			&& component.GameObject.Network.Owner == Connection.Local;
	}

	/// <summary>Finds the Equipment component on this object or its ancestors.</summary>
	public static Grubs.Equipment.Equipment GetEquipment( Component component )
	{
		return component.IsValid()
			? component.Components.Get<Grubs.Equipment.Equipment>( FindMode.InSelf | FindMode.InAncestors | FindMode.Enabled | FindMode.Disabled )
			: null;
	}

	/// <summary>Finds the Weapon (or Tool) component on this object or its ancestors.</summary>
	public static Weapon GetWeapon( Component component )
	{
		return component.IsValid()
			? component.Components.Get<Weapon>( FindMode.InSelf | FindMode.InAncestors | FindMode.Enabled | FindMode.Disabled )
			: null;
	}

	/// <summary>Clones and network-spawns a projectile prefab through the standard Weapon flow.</summary>
	public static GameObject SpawnProjectile( Weapon source, GameObject projectilePrefab, int charge = 100 )
	{
		if ( !source.IsValid() || !projectilePrefab.IsValid() )
			return null;

		return Weapon.SpawnProjectile( source, projectilePrefab, charge );
	}

	/// <summary>Runs the standard Grubs explosion (damage, knockback, terrain subtraction and scorch).</summary>
	public static void Explode( Component source, Vector3 position, float radius, float damage, Guid attackerGuid, string attackerName, float force = 128f )
	{
		if ( ExplosionHelper.Instance.IsValid() )
			ExplosionHelper.Instance.Explode( source, position, radius, damage, attackerGuid, attackerName, force );
	}

	/// <summary>Logs a warning only once per session for the given message.</summary>
	public static void WarnOnce( string message )
	{
		if ( string.IsNullOrEmpty( message ) )
			return;

		if ( WarningOnceMessages.Count > 256 )
			WarningOnceMessages.Clear();

		if ( WarningOnceMessages.Add( message ) )
			Log.Warning( message );
	}

	public static void Info( string message ) => Log.Info( message );
	public static void Warn( string message ) => Log.Warning( message );
	public static void Error( string message ) => Log.Error( message );
}
