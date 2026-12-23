using Grubs.Common;
using Grubs.Equipment.Weapons;
using Grubs.Pawn;
using Grubs.Systems.Pawn;
using Grubs.Systems.Pawn.Grubs;
using Sandbox;
using Grub = Grubs.Systems.Pawn.Grubs.Grub;

namespace Grubs.Equipment;

[Title( "Grubs - Equipment" ), Category( "Equipment" )]
public class Equipment : Component
{
	[Property] public required string Name { get; set; } = "";
	[Property] public required SkinnedModelRenderer Model { get; set; }
	[Property] public HoldPose HoldPose { get; set; } = HoldPose.None;
	[Property, ResourceType( "jpg" )] public string Icon { get; set; } = "";
	[Property] public bool CameraCanZoom { get; set; } = true;
	[Property] public bool ShouldShowAimReticle { get; set; } = false;
	[Property] public bool UseBoneMerge { get; set; } = true;
	[Property] public int UnlockDelay { get; set; } = 0;

	/// <summary>
	/// Data from the GameResource for this Equipment.
	/// </summary>
	[Property, ResourceType( "geq" )] public required EquipmentResource Data { get; set; }

	[Property, Sync, ReadOnly] public int SlotIndex { get; set; }

	[Sync] public int Ammo { get; set; }

	public bool Deployed { get; set; }

	public Player Player { get; set; }
	public Grub Grub { get; set; }

	// public int RoundsUntilUnlock => (UnlockDelay - Gamemodes.Gamemode.GetCurrent().RoundsPassed).Clamp( 0, int.MaxValue );
	// public bool Unlocked => RoundsUntilUnlock == 0 || Ammo == -1;
	public bool IsAvailable => Ammo != 0;

	private bool _initialAmmoSet;

	public void SetInitialAmmo( int ammo )
	{
		Ammo = ammo;
		_initialAmmoSet = true;
	}

	protected override void OnStart()
	{
		base.OnStart();

		// If we've set ammo before OnStart (e.g. Infinite Ammo or match mode loadout), don't overwrite it.
		if ( !_initialAmmoSet && Ammo != -1 )
			Ammo = Data.DefaultAmmo;

		Holster();
	}

	protected override void OnUpdate()
	{
		UpdateVisibility();
	}

	private void UpdateVisibility()
	{
		if ( !Grub.IsValid() || !Grub.PlayerController.IsValid() )
			return;

		var show = Grub.PlayerController.ShouldShowWeapon() && Deployed;
		Model.Enabled = show;

		foreach ( var item in GetComponentsInChildren<SkinnedModelRenderer>( true ) )
		{
			item.Enabled = show;
		}

		Grub.SetHatVisible( !show || !Data.HideHatWhenDeployed );
	}

	public void Initialize( Player player )
	{
		if ( !player.IsValid() )
			return;
		
		Player = player;
		GameObject.SetParent( player.GameObject );
		Model.Enabled = false;
		Deployed = false;
	}

	public void Deploy( Grub grub )
	{
		Grub = grub;

		if ( !IsAvailable )
			return;

		if ( Components.TryGet( out Weapon weapon ) )
			weapon?.OnDeploy();

		if ( !GameObject.IsValid() || !grub.IsValid() || !Model.IsValid() )
			return;

		GameObject.SetParent( grub.GameObject, false );
		if ( !UseBoneMerge )
		{
			GameObject.LocalPosition = Vector3.Zero;
			GameObject.LocalRotation = Rotation.Identity;
			GameObject.LocalScale = Vector3.One;
		}

		var boneMergeTarget = UseBoneMerge ? grub.Components.Get<SkinnedModelRenderer>() : null;
		Model.BoneMergeTarget = boneMergeTarget;

		foreach ( var item in GetComponentsInChildren<SkinnedModelRenderer>(true) )
		{
			item.BoneMergeTarget = boneMergeTarget;
			item.Enabled = true;
		}

		Model.Enabled = true;
		Deployed = true;
		
		grub.SetHatVisible( !Data.HideHatWhenDeployed );

		if ( IsProxy )
			return;

		if ( GrubFollowCamera.Local.IsValid() )
			GrubFollowCamera.Local.AllowZooming = CameraCanZoom;
	}

	public void Holster()
	{
		if ( Grub.IsValid() && Grub.Owner.IsValid() )
		{
			Grub.SetHatVisible( true );
			GameObject.SetParent( Grub.Owner.GameObject );
		}

		if ( Components.TryGet( out Weapon weapon ) )
		{
			weapon.OnHolster();

			if ( weapon.TimesUsed > 0 )
				UseAmmo();

			weapon.TimesUsed = 0;
		}

		Grub = null;

		Model.BoneMergeTarget = null;

		foreach ( var item in GetComponentsInChildren<SkinnedModelRenderer>(true) )
		{
			item.BoneMergeTarget = null;
			item.Enabled = false;
		}

		Model.Enabled = false;
		Deployed = false;
		
		if ( !IsProxy && GrubFollowCamera.Local.IsValid() )
			GrubFollowCamera.Local.AllowZooming = true;
	}

	public void UseAmmo()
	{
		if ( Ammo <= 0 )
			return;
		Ammo -= 1;
	}

	public void IncrementAmmo()
	{
		if ( Ammo == -1 )
			return;
		Ammo += 1;
	}

	protected override void DrawGizmos()
	{
		var isPrefab = Scene.Source is PrefabFile;

		if ( !isPrefab ) return;
		var editorOffset = new Vector3( -50, -50, 0 );

		Gizmo.Transform = new Transform( editorOffset, Rotation.Identity, Vector3.One );
		Gizmo.Draw.Color = Color.White.WithAlpha( 1f);

		var citizen = Gizmo.Draw.Model( "models/citizenworm.vmdl" );
		if ( citizen.IsValid() )
		{
			citizen.Animation.Graph = Sandbox.Animation.Graph.Load( "models/citizenworm.ag" );
			citizen.Animation.Parameters.Set( "holdpose", HoldPose.ToString() );
			citizen.Animation.Parameters.Set( "grounded", true );
			citizen.Update( Time.Delta );
		}

		var modelRenderer = GetComponentsInChildren<SkinnedModelRenderer>();

		if ( modelRenderer.Count() == 0 )
			return;

		foreach ( var model in modelRenderer ) { 
			var item = Gizmo.Draw.Model( model.Model );
			if ( UseBoneMerge )
				item.MergeBones( citizen );
		}
	}
}
