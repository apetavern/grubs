using Grubs.Common;
using Grubs.Extensions;
using Grubs.Pawn;
using Grubs.Systems.GameMode;
using Grubs.Systems.Pawn.Grubs.Controller;
using Grubs.UI.World;
using System.Threading;
using static Sandbox.ClothingContainer;

namespace Grubs.Systems.Pawn.Grubs;

[Title( "Grub" ), Category( "Grubs/Pawn" )]
public sealed class Grub : Component, IResolvable
{
	private static readonly Logger Log = new("Grub");
	private CancellationToken token;

	[Sync] public Player Owner { get; private set; }

	[Sync] public string Name { get; private set; }

	private string _cachedRawName;
	private string _cachedDisplayName;

	public string DisplayName
	{
		get
		{
			if ( _cachedRawName != Name )
			{
				_cachedRawName = Name;
				var ownerSteamId = Owner.IsValid() && !Owner.IsBot ? Owner.Network.Owner?.SteamId : null;
				_cachedDisplayName = GrubCustomization.FilterGrubName( Name, ownerSteamId );
			}
			return _cachedDisplayName ?? string.Empty;
		}
	}

	[Sync] public Mountable ActiveMountable { get; set; }

	[Sync,Property] public bool IsPoisoned { get; set; }

	public bool IsActive()
	{
		return BaseGameMode.Current.IsValid() && BaseGameMode.Current.IsGrubActive( this );
	}

	[Property] public Health Health { get; set; }
	[Property] public GrubPlayerController PlayerController { get; set; }
	[Property] public GrubCharacterController CharacterController { get; set; }
	[Property] public GrubAnimator Animator { get; set; }
	[Property] private TurnIndicator TurnIndicator { get; set; }

	public Equipment.Equipment ActiveEquipment => Owner?.Inventory.ActiveEquipment;

	public float HealthPercentage => Health.CurrentHealth / Health.MaxHealth;

	public Transform EyePosition => WorldTransform.WithPosition( WorldPosition + Vector3.Up * 24f );

	[Sync] public Color SkinColor { get; set; } = Color.White;

	GameObject PoisonEffects;

	protected override void OnStart()
	{
		if ( !IsProxy && string.IsNullOrWhiteSpace( Name ) )
			Name = Game.Random.FromList( GrubsConfig.PresetGrubNames );

		if ( Animator.IsValid() && Animator.GrubRenderer.IsValid() )
			Animator.GrubRenderer.Tint = SkinColor;

		if ( Networking.IsHost )
		{
			var isBot = Owner.IsValid() && Owner.IsBot;
			var avatarData = Owner.IsValid() && !string.IsNullOrWhiteSpace( Owner.CustomAvatarJson )
				? Owner.CustomAvatarJson
				: (isBot ? "" : Network.Owner.GetUserData( "avatar" ));
			var skinColor = Owner.IsValid() ? Owner.CustomSkinColor : Color.White;
			DressGrub( avatarData, skinColor, isBot );
		}
	}

	[Rpc.Owner( NetFlags.HostOnly )]
	private void DressGrub( string avatarData, Color skinColor, bool isBot )
	{
		SkinColor = skinColor;

		var clothingContainer = ClothingContainer.CreateFromJson( avatarData );
		if ( !isBot )
			clothingContainer.RemoveUnownedItems( Network.Owner );
		GrubCustomization.FilterContainer( clothingContainer );

		_ = GrubsClothingExtensions.ApplyAsync( clothingContainer, Animator.GrubRenderer, token, GrubCustomization.ValidCategories, skinColor );

		Network.Refresh();
	}

	public void SetHatVisible( bool visible )
	{
		foreach (var go in GameObject.Children.Where(go => go.Tags.Has( Clothing.ClothingCategory.Hat.ToString() ) ||
		                                                   go.Tags.Has( Clothing.ClothingCategory.Hair.ToString() )))
		{
			if ( go.Components.TryGet<SkinnedModelRenderer>( out var renderer, FindMode.EverythingInSelf ) )
			{
				renderer.Enabled = visible;
			}
		}
	}

	[Rpc.Owner( NetFlags.HostOnly )]
	public void SetOwner( Player player, string customName = null )
	{
		Owner = player;
		if ( !string.IsNullOrWhiteSpace( customName ) )
			Name = customName;
		Log.Info( $"Set owner of {this} to {player}." );
	}

	[Rpc.Owner]
	public void SetPoisoned( bool value )
	{
		IsPoisoned = value;
	}

	public void OnHardFall()
	{
		if ( !Owner.IsValid() || !Owner.Inventory.IsValid() )
			return;
		Owner?.Inventory.HolsterActive();
	}

	public void OnTurnStart()
	{
		TurnIndicator.Show( this );
	}

	[Rpc.Owner]
	public void OnOwnerTurnEnd()
	{
		if ( IsPoisoned )
		{
			var dmg = new GrubsDamageInfo( 10, new Guid(), "poison", WorldPosition );
			Health.TakeDamage( dmg );
			Health.ApplyDamage();
		}
	}

	public void OnGrubTurnEnd()
	{
		if ( PlayerController.IsValid() )
		{
			PlayerController.ExternalMovement = false;
			PlayerController.SuppressFallDamage = false;
		}
	}

	protected override void OnUpdate()
	{
		if ( IsPoisoned && Health.CurrentHealth > 0)
		{
			Animator.GrubRenderer.Tint = Color.Green;
			if( PoisonEffects.IsValid() )
			{
				PoisonEffects.WorldPosition = WorldPosition + Vector3.Up * 24f;
			}
			else
			{
				PoisonEffects = GameObject.Clone( "particles/poison/poison_bubbles.prefab" );
				PoisonEffects.Enabled = true;
			}
		}
		else
		{
			if ( Animator.IsValid() && Animator.GrubRenderer.IsValid() )
				Animator.GrubRenderer.Tint = SkinColor;

			if ( PoisonEffects.IsValid() )
			{
				PoisonEffects.Enabled = false;
			}
		}
	}

	public override string ToString()
	{
		return $"Grub {Name} on {GameObject?.Name ?? "null"}";
	}

	[ConCmd( "gr_set_active_grub_health" )]
	public static void SetActiveGrubHealth( float health )
	{
		if ( BaseGameMode.Current is FreeForAll freeForAll )
		{
			freeForAll.ActivePlayer.ActiveGrub.Health.CurrentHealth = health;
		}
	}

	public bool Resolved => IsResolved();

	private bool IsResolved()
	{
		if ( !PlayerController.IsValid() )
			return true;
		
		return PlayerController.Velocity.IsNearlyZero( 0.1f ) || HealthPercentage <= 0f;
	}
}
