using Grubs.Addons;
using Grubs.Bots.Addons;
using Grubs.Common;
using Grubs.Equipment;
using Grubs.Equipment.Weapons;
using Grubs.Helpers;
using Grubs.Pawn;
using Grubs.Systems.GameMode;
using Grubs.Systems.Pawn.Grubs;

namespace Grubs.Systems.Pawn;

[Title( "Grubs - Player Inventory" ), Category( "Grubs/Pawn" )]
public sealed class Inventory : LocalComponent<Inventory>
{
	private static readonly Logger Log = new("Inventory");
	
	[Property] public required List<GameObject> EquipmentPrefabs { get; set; } = new();
	[Property] public required Player Player { get; set; }

	public List<Equipment.Equipment> Equipment { get; set; } = new();
	public Equipment.Equipment ActiveEquipment => GetActiveEquipment();
	[Property, ReadOnly, Sync] public int ActiveSlot { get; set; }
	[Property, ReadOnly, Sync] public bool EquipmentActive { get; set; }

	public bool InventoryOpen { get; set; }
	public bool IsClosing { get; set; }
	
	protected override bool CanBeLocal => !Player.IsValid() || !Player.IsBot;

	protected override void OnStart()
	{
		if ( IsProxy || (Player.IsValid() && Player.IsBot) )
			return;

		Local = this;
	}
	
	public void Cleanup()
	{
		ForceDetachActiveRope();

		foreach (var t in Equipment)
			t?.GameObject?.Destroy();

		Equipment.Clear();
		InventoryOpen = false;
		EquipmentActive = false;
		ActiveSlot = 0;
	}

	public NinjaRopeWeapon GetAttachedRope()
	{
		foreach ( var eq in Equipment )
		{
			if ( !eq.IsValid() )
				continue;

			var rope = eq.Components.Get<NinjaRopeWeapon>();
			if ( rope.IsValid() && rope.IsAttached )
				return rope;
		}

		return null;
	}

	public void ForceDetachActiveRope()
	{
		var rope = GetAttachedRope();
		if ( rope.IsValid() )
			rope.ForceDetach();
	}

	/// <summary>
	/// Holsters the currently held weapon (consuming its ammo if used) and smoothly returns control
	/// to the attached Ninja Rope without detaching, allowing the player to swing and rope-jump away.
	/// </summary>
	public void ResumeAttachedRope( bool afterWeaponFired = true )
	{
		if ( IsProxy )
			return;

		var rope = GetAttachedRope();
		if ( !rope.IsValid() || !rope.Equipment.IsValid() )
			return;

		var ropeIndex = Equipment.IndexOf( rope.Equipment );
		if ( ropeIndex == -1 )
			return;

		if ( ActiveSlot != ropeIndex || !EquipmentActive )
		{
			HolsterActive();
			ActiveSlot = ropeIndex;
			Equip( ActiveSlot );
		}

		rope.ResumeFromWeaponSwap( afterWeaponFired );
		InventoryOpen = false;
	}

	/// <summary>
	/// Host helper that forwards the current synced add-on session config to the owning client's RPC.
	/// Intentionally not an RPC itself so it does not double-wrap <see cref="InitializeWeapons(string)"/>.
	/// </summary>
	public void InitializeWeapons()
	{
		if ( !Networking.IsHost )
			return;

		var ffa = BaseGameMode.Current as GameMode.FreeForAll;
		var mode = ffa.IsValid() ? ffa.ActiveMatchMode : GrubsConfig.SelectedMatchMode;
		var infiniteAmmo = (ffa.IsValid() && ffa.IsSandboxMode) || GrubsConfig.InfiniteAmmo;

		InitializeWeapons( AddonManager.Current?.SessionConfigJson ?? "", (int)mode, infiniteAmmo );
	}

	[Rpc.Owner( NetFlags.HostOnly )]
	public void InitializeWeapons( string addonSessionJson, int matchModeValue = 0, bool infiniteAmmo = false )
	{
		if ( IsProxy )
			return;

		if ( !Player.IsValid() )
		{
			Log.Error( "Player's active grub is invalid - this is probably a networking bug." );
			return;
		}

		var matchMode = Enum.IsDefined( typeof( GrubsConfig.MatchMode ), matchModeValue )
			? (GrubsConfig.MatchMode)matchModeValue
			: GrubsConfig.MatchMode.FreeForAll;

		EquipmentActive = false;

		foreach ( var prefab in EquipmentPrefabs )
		{
			if ( prefab is null )
				continue;

			var go = prefab.Clone();
			if ( !go.IsValid() )
			{
				Log.Warning( $"Failed to clone built-in equipment prefab '{prefab.Name}'." );
				continue;
			}

			TryAddSpawnedEquipment( go, infiniteAmmo, matchMode );
		}

		var config = string.IsNullOrEmpty( addonSessionJson )
			? AddonManager.GetEffectiveConfig()
			: AddonSessionConfig.Parse( addonSessionJson );

		foreach ( var entry in EquipmentCatalog.GetEnabledAddonEntries( config ) )
		{
			var go = EquipmentCatalog.ClonePrefab( entry );

			if ( go is null || !go.IsValid() )
			{
				Log.Warning( $"Failed to clone add-on equipment prefab '{entry.PrefabPath}'." );
				continue;
			}

			TryAddSpawnedEquipment( go, infiniteAmmo, matchMode );
		}

		SortEquipment();

		// Re-set equipment slot indexes
		foreach ( var item in Equipment )
		{
			item.SlotIndex = Equipment.IndexOf( item );
		}
	}

	private bool TryAddSpawnedEquipment( GameObject go, bool infiniteAmmo, GrubsConfig.MatchMode matchMode )
	{
		go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
		go.Network.SetOrphanedMode( NetworkOrphaned.Host );
		go.NetworkSpawn();

		var equipment = go.Components.Get<Equipment.Equipment>();
		if ( !equipment.IsValid() )
		{
			Log.Error( "Newly spawned equipment component is invalid." );
			if ( go.IsValid() )
				go.Destroy();
			return false;
		}

		Equipment.Add( equipment );
		equipment.SlotIndex = Equipment.Count - 1;

		if ( infiniteAmmo )
			equipment.SetInitialAmmo( -1 );
		else if ( matchMode != GrubsConfig.MatchMode.FreeForAll )
			equipment.SetInitialAmmo( GetMatchModeStartingAmmo( matchMode, equipment.Data ) );

		equipment.Initialize( Player );
		equipment.Holster();
		return true;
	}

	private static int GetMatchModeStartingAmmo( GrubsConfig.MatchMode mode, EquipmentResource data )
	{
		var name = data?.Name?.ToLowerInvariant() ?? "";

		return mode switch
		{
			GrubsConfig.MatchMode.Scavenger => name switch
			{
				"smoke break" => -1,
				"ninja rope" => -1,
				"baseball bat" => -1,
				"parachute" => 1,
				"blowtorch" => 4,
				"dynamite" => 1,
				_ => 0
			},
			GrubsConfig.MatchMode.RopeAndMelee => name switch
			{
				"smoke break" => -1,
				"ninja rope" => -1,
				"baseball bat" => -1,
				"brass knuckles" => -1,
				"parachute" => 2,
				"jetpack" => 2,
				"girder" => 2,
				"blowtorch" => 4,
				"dynamite" => 2,
				"landmine" => 2,
				"shotgun" => 1,
				_ => 0
			},
			GrubsConfig.MatchMode.Minefield => name switch
			{
				"dynamite" => 3,
				"landmine" => 3,
				"cluster grenade" => 4,
				"petrol bomb" => 6,
				_ => data?.DefaultAmmo ?? 0
			},
			GrubsConfig.MatchMode.BunkerSiege => name switch
			{
				"girder" => 6,
				"blowtorch" => 8,
				"landmine" => 3,
				"bunker buster" => 2,
				_ => data?.DefaultAmmo ?? 0
			},
			GrubsConfig.MatchMode.Knockback => name switch
			{
				"smoke break" => -1,
				"ninja rope" => -1,
				"baseball bat" => -1,
				"brass knuckles" => -1,
				"bazooka" => -1,
				"parachute" => 2,
				"shotgun" => 3,
				"dynamite" => 3,
				"jetpack" => 2,
				"girder" => 2,
				"blowtorch" => 4,
				"landmine" => 2,
				"revolver" => 2,
				_ => 0
			},
			GrubsConfig.MatchMode.ArsenalRoulette => name == "smoke break" ? -1 : 0,
			_ => data?.DefaultAmmo ?? 0
		};
	}

	[Rpc.Owner( NetFlags.HostOnly )]
	public void RollRouletteLoadoutRpc( bool isBot )
	{
		if ( IsProxy || Equipment.Count == 0 )
			return;

		// Clear previous turn's mystery gear (always keep Smoke Break available).
		foreach ( var eq in Equipment )
		{
			if ( !eq.IsValid() || !eq.Data.IsValid() )
				continue;

			var n = eq.Data.Name?.ToLowerInvariant() ?? "";
			eq.Ammo = n == "smoke break" ? -1 : 0;
		}

		var weaponPool = Equipment
			.Where( e => e.IsValid() && e.Data.IsValid() && e.Data.Type == EquipmentType.Weapon )
			.Where( e => !isBot || !AddonCatalog.IsAddonEquipment( e.Data ) || HasBotBehaviour( e ) )
			.ToList();

		var toolPool = Equipment
			.Where( e => e.IsValid() && e.Data.IsValid() && e.Data.Type == EquipmentType.Tool )
			.Where( e => (e.Data.Name?.ToLowerInvariant() ?? "") != "smoke break" )
			.Where( e => !isBot || !AddonCatalog.IsAddonEquipment( e.Data ) || HasBotBehaviour( e ) )
			.ToList();

		Equipment.Equipment rolledWeapon = weaponPool.Count > 0 ? Game.Random.FromList( weaponPool ) : null;
		Equipment.Equipment rolledTool = toolPool.Count > 0 ? Game.Random.FromList( toolPool ) : null;

		if ( rolledWeapon.IsValid() )
			rolledWeapon.Ammo = 1;
		if ( rolledTool.IsValid() )
			rolledTool.Ammo = 1;

		var wName = rolledWeapon?.Data?.Name ?? "Nothing";
		var tName = rolledTool?.Data?.Name ?? "Nothing";
		var displayName = Player.IsValid() ? Player.DisplayName : "Player";
		ChatHelper.Instance?.SendInfoMessage( $"{displayName} rolled: {wName} + {tName}!" );
	}

	private static bool HasBotBehaviour( Equipment.Equipment eq )
	{
		return eq.Components.Get<BotEquipmentBehaviour>().IsValid()
			|| eq.Components.GetAll<BotEquipmentBehaviour>( FindMode.EverythingInSelfAndChildren | FindMode.Enabled | FindMode.Disabled ).Any();
	}

	private void SortEquipment()
	{
		var builtins = Equipment.Where( e => e.IsValid() && !AddonCatalog.IsAddonEquipment( e.Data ) ).ToList();
		var addons = Equipment.Where( e => e.IsValid() && AddonCatalog.IsAddonEquipment( e.Data ) ).ToList();

		// Preserve the existing built-in ordering policy:
		// sort by drop chance (0 drop chance gets put to the front), then put tools at the front.
		var sortedBuiltins = builtins
			.OrderBy( x => x.Data is null || x.Data.DropChance == 0 ? -100f : -x.Data.DropChance )
			.OrderBy( x => (x.Data?.Type ?? EquipmentType.Weapon) != EquipmentType.Tool )
			.ToList();

		var sortedAddons = addons
			.OrderBy( x => (x.Data?.Type ?? EquipmentType.Weapon) != EquipmentType.Tool )
			.ThenBy( x => AddonCatalog.GetOwnerView( x.Data )?.Title ?? "", StringComparer.OrdinalIgnoreCase )
			.ThenBy( x => x.Data?.Name ?? "", StringComparer.OrdinalIgnoreCase )
			.ThenBy( x => x.Data?.ResourcePath ?? "", StringComparer.OrdinalIgnoreCase )
			.ToList();

		var ordered = new List<Equipment.Equipment>();
		ordered.AddRange( sortedBuiltins.Where( e => e.Data?.Type == EquipmentType.Tool ) );
		ordered.AddRange( sortedAddons.Where( e => e.Data?.Type == EquipmentType.Tool ) );
		ordered.AddRange( sortedBuiltins.Where( e => e.Data?.Type != EquipmentType.Tool ) );
		ordered.AddRange( sortedAddons.Where( e => e.Data?.Type != EquipmentType.Tool ) );
		Equipment = ordered;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		if ( IsProxy || (Player.IsValid() && Player.IsBot) )
			return;
	
		if ( Input.Pressed( "toggle_inventory" ) )
		{
			//Log.Info( $"Toggle inventory to: {!InventoryOpen}" );
			InventoryOpen = !InventoryOpen;
		}
	
		if ( Input.UsingController && InventoryOpen && Input.Released( "backflip" ) )
		{
			InventoryOpen = false;
			IsClosing = true;
			return;
		}
	
		if ( Input.Pressed( "next_equipment" ) )
		{
			CycleSlot();
		}
	
		if ( Input.Pressed( "previous_equipment" ) )
		{
			CycleSlot( false );
		}
	
		IsClosing = false;
	}

	// kidd: Called by PlayerInventory.razor, VS references won't pop.
	public void EquipItem( Equipment.Equipment equipment )
	{
		if ( !equipment.IsValid() )
			return;

		var attachedRope = GetAttachedRope();

		// Allow switching back to the already-attached Ninja Rope even after firing (e.g. post-shot escape),
		// otherwise block weapon swaps once the player has fired this turn.
		if ( Player.HasFiredThisTurn )
		{
			if ( attachedRope.IsValid() && attachedRope.Equipment == equipment )
				ResumeAttachedRope( afterWeaponFired: true );
			return;
		}
	
		var active = GetActiveEquipment();
		if ( active?.Components.TryGet<Weapon>( out var weapon ) ?? false )
		{
			if ( (weapon.IsFiring && !weapon.CanSwapDuringUse) || (weapon.TimesUsed > 0 && !weapon.CanSwapAfterUse) )
				return;
		}

		if ( attachedRope.IsValid() )
		{
			// Re-selecting the attached Ninja Rope returns direct control without detaching.
			if ( attachedRope.Equipment == equipment )
			{
				ResumeAttachedRope( afterWeaponFired: false );
				return;
			}

			if ( NinjaRopeWeapon.CanUseOnRope( equipment ) )
			{
				// Keep the Ninja Rope attached in the background while equipping the selected weapon!
				if ( active == attachedRope.Equipment )
					attachedRope.SuspendForWeaponSwap();
			}
			else
			{
				// Incompatible tool (e.g. Parachute, Jetpack, Girder, Teleporter) cleanly detaches first.
				attachedRope.ForceDetach();
			}
		}

		HolsterActive();
		var index = Equipment.IndexOf( equipment );
		if ( index == -1 )
			return;
		ActiveSlot = index;
		Equip( ActiveSlot );
	
		InventoryOpen = false;
	}

	public void HolsterActive()
	{
		Holster( ActiveSlot );
	}
	
	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	public void Equip( int slot )
	{
		if ( !Player.IsValid() || !Player.IsActive )
			return;
	
		var equipment = GetHolsteredEquipment( slot );
		if ( equipment is null || !equipment.IsValid() )
		{
			Log.Warning( $"Can't equip: nothing at slot {slot} or is null" );
			return;
		}
	
		if ( !IsProxy )
			EquipmentActive = true;
		equipment.Deploy( Player.ActiveGrub );
	}

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	public void Holster( int slot )
	{
		if ( !Player.IsValid() )
			return;
		
		var equipment = GetActiveEquipment( slot );

		if ( equipment is null || !equipment.IsValid() )
			return;

		if ( !IsProxy )
			EquipmentActive = false;
		equipment.Grub?.ActiveMountable?.Dismount();
		equipment.Holster();
	}

	private Equipment.Equipment GetActiveEquipment()
	{
		return !EquipmentActive ? null : GetActiveEquipment( ActiveSlot );
	}

	public int GetNextSlot()
	{
		if ( Equipment.Count == 0 )
			return 0;
		if ( ActiveSlot >= Equipment.Count - 1 )
			return 0;
		return ActiveSlot + 1;
	}

	public int GetPrevSlot()
	{
		if ( Equipment.Count == 0 )
			return 0;
		if ( ActiveSlot == 0 )
			return Equipment.Count - 1;
		return ActiveSlot - 1;
	}

	private Equipment.Equipment GetHolsteredEquipment( int slot )
	{
		return Player.GameObject.Components
			.GetAll<Equipment.Equipment>( FindMode.EverythingInSelfAndDescendants )
			.FirstOrDefault( x => x.IsValid() && !x.GameObject.IsDestroyed && x.SlotIndex == slot );
	}

	private Equipment.Equipment GetActiveEquipment( int slot )
	{
		if ( !Player.IsValid() || !Player.ActiveGrub.IsValid() )
			return null;

		return Player.ActiveGrub.GameObject.Components
			.GetAll<Equipment.Equipment>( FindMode.EverythingInSelfAndDescendants )
			.FirstOrDefault( x => x.IsValid() && !x.GameObject.IsDestroyed && x.SlotIndex == slot );
	}

	private void CycleSlot( bool forwards = true )
	{
		if ( Player.IsValid() && Player.HasFiredThisTurn )
			return;

		if ( Equipment.Count == 0 )
			return;

		var slot = forwards ? GetNextSlot() : GetPrevSlot();
		if ( slot < 0 || slot >= Equipment.Count )
			return;

		EquipItem( Equipment[slot] );
	}

	public override int GetHashCode()
	{
		return HashCode.Combine( Equipment.Where( e => e.IsValid() ).Sum( e => e.Ammo ), InventoryOpen );
	}
}
