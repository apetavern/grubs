using Grubs.Pawn;
using Grubs.UI.Components;

namespace Grubs.Equipment.Tools;

[Title( "Grubs - Girder Tool" ), Category( "Equipment" )]
public sealed class GirderTool : Tool
{
	/*
	 * Cursor Properties
	 */
	[Property] private float CursorRange { get; set; } = 100f;

	[Property] public required ModelRenderer CursorVisual { get; set; }
	[Property] public required ModelCollider CursorCollider { get; set; }

	[Property] private GameObject GirderPrefab { get; set; }

	protected override void OnStart()
	{
		base.OnStart();

		if ( !CursorVisual.IsValid() )
			return;
		
		CursorVisual.GameObject.SetParent( Scene );
		CursorVisual.GameObject.Enabled = Equipment.Deployed;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		if ( IsProxy || !Equipment.IsValid() )
			return;

		if ( !CursorVisual.IsValid() || !CursorCollider.IsValid() )
			return;

		if ( !Equipment.Grub.IsValid() )
		{
			CursorVisual.GameObject.Enabled = false;
			CursorVisual.Enabled = false;
			CursorCollider.Enabled = false;
			return;
		}

		if ( !IsBotOwner )
			Cursor.Enabled( "clicktool", Equipment.Deployed );
		CursorVisual.Enabled = Equipment.Deployed;
		CursorCollider.Enabled = Equipment.Deployed;

		CursorVisual.GameObject.Enabled = Equipment.Deployed;

		if ( !Equipment.Deployed )
			return;

		var player = Equipment.Grub.Owner;
		if ( !player.IsValid() )
			return;
		
		CursorVisual.WorldPosition = player.MousePosition;
		var wheelDelta = IsBotOwner
			? (OwnerInput?.MouseWheelY ?? 0f) * 10f
			: (Input.UsingController ? Input.GetAnalog( InputAnalog.LeftStickY ) : Input.MouseWheel.y * 10f);
		CursorVisual.WorldRotation *= Rotation.FromPitch( wheelDelta );

		if ( !IsBotOwner && Input.UsingController )
			GrubFollowCamera.Local?.PanCamera();
		
		var isValidPlacement = CheckValidPlacement();
		CursorVisual.Tint = (isValidPlacement ? Color.Green : Color.Red).WithAlpha( 0.75f );
	}

	public override void OnDeploy()
	{
		base.OnDeploy();

		if ( !IsBotOwner && GrubFollowCamera.Local.IsValid() )
		{
			GrubFollowCamera.Local.AutomaticRefocus = false;
			GrubFollowCamera.Local.Distance = 1024f;
		}

		if ( IsBotOwner && CursorVisual.IsValid() )
			CursorVisual.WorldRotation = Rotation.Identity;
	}

	public override void OnHolster()
	{
		base.OnHolster();

		if ( !IsBotOwner && GrubFollowCamera.Local.IsValid() )
			GrubFollowCamera.Local.AutomaticRefocus = true;
	}

	private bool CheckValidPlacement()
	{
		if ( !Equipment.IsValid() || !Equipment.Grub.IsValid() )
			return false;

		var grub = Equipment.Grub;

		if ( !grub.Owner.IsValid() )
			return false;
		
		if ( grub.Owner.MousePosition.Distance( grub.WorldPosition ) > CursorRange )
			return false;

		if ( !CursorCollider.IsValid() || !GameObject.IsValid() )
			return false;

		var trLocation = Scene.Trace.Box( CursorCollider.Model.Bounds.Grow( -2f ), grub.Owner.MousePosition, grub.Owner.MousePosition )
			.Rotated( CursorVisual.WorldRotation )
			.IgnoreGameObject( GameObject )
			.Run();

		var terrain = Terrain.GrubsTerrain.Instance;
		if ( !terrain.IsValid() )
			return false;
		var exceedsTerrainHeight = GrubsConfig.WorldTerrainType is GrubsConfig.TerrainType.Texture && trLocation.EndPosition.z >= terrain.WorldTextureHeight + 64f;

		return !trLocation.Hit && !exceedsTerrainHeight;
	}

	protected override void FireImmediate()
	{
		if ( !Equipment.IsValid() || !Equipment.Deployed )
			return;

		var valid = CheckValidPlacement();
		if ( !valid )
			return;

		var placePosition = CursorVisual.WorldPosition;
		SpawnGirderRpc( placePosition, CursorVisual.WorldRotation );

		Equipment.Deployed = false;
		IsFiring = false;

		PlayPlaceSoundRpc( placePosition );

		FireFinished();
	}

	[Rpc.Broadcast]
	private void PlayPlaceSoundRpc( Vector3 position )
	{
		if ( UseSound is not null )
			Sound.Play( UseSound, position );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	private void SpawnGirderRpc( Vector3 position, Rotation rotation )
	{
		if ( !GirderPrefab.IsValid() )
			return;

		var girder = GirderPrefab.Clone( new Transform( position, rotation ) );
		girder.Network.SetOrphanedMode( NetworkOrphaned.Host );
		girder.NetworkSpawn( Connection.Host );
	}

	protected override void OnDestroy()
	{
		base.OnDestroy();
		if ( CursorVisual.IsValid() && CursorVisual.GameObject.IsValid() )
			CursorVisual.GameObject.Destroy();
	}
}
