using System.Threading;

namespace Grubs.Extensions;

public static class GrubsClothingExtensions
{
	public static async Task ApplyAsync( ClothingContainer container, SkinnedModelRenderer body, CancellationToken token, List<Clothing.ClothingCategory> allowedCategories, Color? skinColor = null )
	{
		if ( !body.IsValid() || container == null )
			return;

		// Strip any disallowed categories or full-body replacements.
		container.Clothing.RemoveAll( entry =>
			entry == null
			|| (entry.Clothing != null && (entry.Clothing.ReplacesBody || !allowedCategories.Contains( entry.Clothing.Category ))) );

		// Apply everything already loaded immediately.
		ApplyToGrub( container, body, skinColor );

		// If any entries need downloading (Cloud packages OR Workshop/community Steam Inventory items),
		// let s&box's built-in Dresser download & mount them into container.Clothing in-place,
		// then render them onto citizenworm.vmdl with ApplyToGrub.
		var needsDownload = container.Clothing.Any( x =>
			x != null
			&& x.ItemDefinitionId != 0
			&& (x.Clothing == null || string.IsNullOrEmpty( x.Clothing.ResourcePath )) );

		if ( needsDownload )
		{
			Dresser dresser;
			using ( body.Scene.Push() )
			{
				dresser = body.GameObject.Components.GetOrCreate<Dresser>();
				dresser.Source = Dresser.ClothingSource.Manual;
				dresser.BodyTarget = body;
			}

			await dresser.ApplyAsync( container, token );

			token.ThrowIfCancellationRequested();
			if ( !body.IsValid() )
				return;

			// Re-filter after download in case an item turned out to be a disallowed category or body replacement.
			container.Clothing.RemoveAll( entry =>
				entry == null
				|| (entry.Clothing != null && (entry.Clothing.ReplacesBody || !allowedCategories.Contains( entry.Clothing.Category ))) );

			using ( body.Scene.Push() )
			{
				ApplyToGrub( container, body, skinColor );
			}
		}
	}

	public static void ClearClothing( SkinnedModelRenderer body )
	{
		if ( !body.IsValid() || !body.GameObject.IsValid() )
			return;

		foreach ( var child in body.GameObject.GetAllObjects( false ).ToList() )
		{
			if ( child.IsValid() && child != body.GameObject && child.Tags.Has( "clothing" ) )
				child.Destroy();
		}
	}

	public static void ApplyToGrub( ClothingContainer container, SkinnedModelRenderer body, Color? skinColor = null )
	{
		if ( !body.IsValid() )
			return;

		ClearClothing( body );

		if ( skinColor.HasValue )
			body.Tint = skinColor.Value;

		var clothing = container?.Clothing;
		if ( clothing == null )
			return;

		body.Attributes.Set( "skin_age", container.Age );
		body.Attributes.Set( "skin_tint", container.Tint );

		var validClothingEntries = clothing
			.Where( x => x?.Clothing != null && !string.IsNullOrEmpty( x.Clothing.ResourcePath ) )
			.ToList();
		var tagSet = new TagSet();

		// Get skin and eyes material overrides
		var skinMaterial = validClothingEntries
			.Select( x => x.Clothing.SkinMaterial )
			.Where( x => !string.IsNullOrWhiteSpace( x ) )
			.Select( x => Material.Load( x ) )
			.FirstOrDefault();

		var eyesMaterial = validClothingEntries
			.Select( x => x.Clothing.EyesMaterial )
			.Where( x => !string.IsNullOrWhiteSpace( x ) )
			.Select( x => Material.Load( x ) )
			.FirstOrDefault();

		body.SetMaterialOverride( skinMaterial, "skin" );
		body.SetMaterialOverride( eyesMaterial, "eyes" );

		var humanTagSet = new TagSet { "human" };

		foreach ( var entry in validClothingEntries )
		{
			var clothingItem = entry.Clothing;
			var otherClothing = validClothingEntries.Select( x => x.Clothing ).Except( new[] { clothingItem } );
			var modelPath = clothingItem.GetModel( otherClothing, tagSet );
			var isHumanFallback = false;
			if ( string.IsNullOrEmpty( modelPath ) )
			{
				modelPath = clothingItem.GetModel( otherClothing, humanTagSet );
				isHumanFallback = !string.IsNullOrEmpty( modelPath );
			}

			if ( string.IsNullOrEmpty( modelPath ) || !string.IsNullOrEmpty( clothingItem.SkinMaterial ) )
				continue;

			var model = Model.Load( modelPath );
			if ( !model.IsValid() || model.IsError )
				continue;

			var clothingObject = new GameObject( enabled: false, $"Clothing - {clothingItem.ResourceName}" );
			clothingObject.Tags.Add( "clothing" );
			clothingObject.Tags.Add( clothingItem.Category.ToString().ToLowerInvariant() );

			var renderer = clothingObject.Components.Create<SkinnedModelRenderer>();
			renderer.Model = model;

			if ( isHumanFallback )
			{
				// Human-rigged Workshop cosmetics are ~0.62x Citizen/Grub head scale, so bone-merging at 1x
				// buries them inside the grub's head. Attach to the head bone and scale up to fit the grub!
				body.CreateBoneObjects = true;
				var headBoneObj = body.GetBoneObject( "head" );
				var capHeadBone = model.Bones?.GetBone( "head" );
				if ( headBoneObj.IsValid() && capHeadBone != null )
				{
					const float humanToGrubHeadScale = 1.67f;
					var isEyewear = clothingItem.Category is Clothing.ClothingCategory.Eyes
						or Clothing.ClothingCategory.Eyewear
						or Clothing.ClothingCategory.GlassesEye
						or Clothing.ClothingCategory.GlassesSun
						or Clothing.ClothingCategory.GlassesSpecial;
					var upOffset = isEyewear ? 0f : (1.1f / humanToGrubHeadScale);
					clothingObject.Parent = headBoneObj;
					var headToModel = new Transform( capHeadBone.LocalTransform.Position - Vector3.Up * upOffset, capHeadBone.LocalTransform.Rotation, 1f );
					var inv = headToModel.ToLocal( Transform.Zero );
					clothingObject.LocalPosition = inv.Position * humanToGrubHeadScale;
					clothingObject.LocalRotation = inv.Rotation;
					clothingObject.LocalScale = humanToGrubHeadScale;
				}
				else
				{
					clothingObject.Parent = body.GameObject;
					renderer.BoneMergeTarget = body;
				}
			}
			else
			{
				clothingObject.Parent = body.GameObject;
				renderer.BoneMergeTarget = body;
			}

			renderer.Attributes.Set( "skin_age", container.Age );
			renderer.Attributes.Set( "skin_tint", container.Tint );
			renderer.SetMaterialOverride( skinMaterial, "skin" );
			renderer.SetMaterialOverride( eyesMaterial, "eyes" );

			if ( !string.IsNullOrEmpty( clothingItem.MaterialGroup ) )
				renderer.MaterialGroup = clothingItem.MaterialGroup;

			if ( clothingItem.AllowTintSelect )
			{
				var tintValue = entry.Tint?.Clamp( 0f, 1f ) ?? clothingItem.TintDefault;
				var tintColor = clothingItem.TintSelection.Evaluate( tintValue );
				renderer.Tint = tintColor;
			}

			clothingObject.Enabled = true;
		}
	}
}
