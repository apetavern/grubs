using Sandbox.Services;
using Sandbox.Utility;

namespace Grubs.Systems.Pawn;

public sealed class GrubCustomizationData
{
	public string AvatarJson { get; set; } = "";
	public string SkinColorHex { get; set; } = "#FFFFFF";
	public List<string> GrubNames { get; set; } = new();
}

/// <summary>
/// Manages local grub customization persistence (skin color + owned/free cosmetics + custom grub names)
/// and queries both local Clothing assets and the player's owned Steam Inventory items.
/// </summary>
public static class GrubCustomization
{
	private const string SaveFileName = "grubs_customization.json";
	public const int MaxGrubNames = 32;
	public const int MaxNameLength = 24;

	public static bool IsValidCategory( Clothing.ClothingCategory category ) => category switch
	{
		Clothing.ClothingCategory.Hat
			or Clothing.ClothingCategory.HatCap
			or Clothing.ClothingCategory.HatBeanie
			or Clothing.ClothingCategory.HatCostume
			or Clothing.ClothingCategory.HatSpecial
			or Clothing.ClothingCategory.Headwear
			or Clothing.ClothingCategory.HeadSpecial
			or Clothing.ClothingCategory.Hair
			or Clothing.ClothingCategory.HairShort
			or Clothing.ClothingCategory.HairMedium
			or Clothing.ClothingCategory.HairLong
			or Clothing.ClothingCategory.Facial
			or Clothing.ClothingCategory.FacialHairBeard
			or Clothing.ClothingCategory.FacialHairMustache
			or Clothing.ClothingCategory.Eyes
			or Clothing.ClothingCategory.Eyewear
			or Clothing.ClothingCategory.GlassesEye
			or Clothing.ClothingCategory.GlassesSun
			or Clothing.ClothingCategory.GlassesSpecial => true,
		_ => false
	};

	public static List<Clothing.ClothingCategory> ValidCategories =>
	[
		Clothing.ClothingCategory.Hat,
		Clothing.ClothingCategory.HatCap,
		Clothing.ClothingCategory.HatBeanie,
		Clothing.ClothingCategory.HatCostume,
		Clothing.ClothingCategory.HatSpecial,
		Clothing.ClothingCategory.Headwear,
		Clothing.ClothingCategory.HeadSpecial,
		Clothing.ClothingCategory.Hair,
		Clothing.ClothingCategory.HairShort,
		Clothing.ClothingCategory.HairMedium,
		Clothing.ClothingCategory.HairLong,
		Clothing.ClothingCategory.Facial,
		Clothing.ClothingCategory.FacialHairBeard,
		Clothing.ClothingCategory.FacialHairMustache,
		Clothing.ClothingCategory.Eyes,
		Clothing.ClothingCategory.Eyewear,
		Clothing.ClothingCategory.GlassesEye,
		Clothing.ClothingCategory.GlassesSun,
		Clothing.ClothingCategory.GlassesSpecial
	];

	public static readonly Color[] SkinPresets =
	[
		Color.White,                     // Classic default
		Color.Parse( "#F5C6A5" )!.Value, // Warm Peach
		Color.Parse( "#F29BB0" )!.Value, // Classic Pink Worm
		Color.Parse( "#E87A90" )!.Value, // Rosy Pink
		Color.Parse( "#D9A077" )!.Value, // Tan
		Color.Parse( "#9B6B43" )!.Value, // Chestnut
		Color.Parse( "#C8E087" )!.Value, // Lime Grub
		Color.Parse( "#7BB661" )!.Value, // Olive Green
		Color.Parse( "#5FB89F" )!.Value, // Mint
		Color.Parse( "#6EC6E6" )!.Value, // Sky Blue
		Color.Parse( "#5A7FD4" )!.Value, // Cobalt
		Color.Parse( "#B58CE0" )!.Value, // Lavender
		Color.Parse( "#8E4EC6" )!.Value, // Royal Purple
		Color.Parse( "#F2C94C" )!.Value, // Golden
		Color.Parse( "#F2794B" )!.Value, // Coral Orange
		Color.Parse( "#4A4E54" )!.Value  // Charcoal
	];

	public static GrubCustomizationData Load()
	{
		try
		{
			if ( FileSystem.Data.FileExists( SaveFileName ) )
			{
				var loaded = FileSystem.Data.ReadJson<GrubCustomizationData>( SaveFileName );
				if ( loaded != null )
				{
					loaded.GrubNames = SanitizeGrubNames( loaded.GrubNames );
					return loaded;
				}
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"Failed to read grub customization: {e.Message}" );
		}

		// First time: seed from the local user's s&box avatar filtered to valid grub categories.
		var container = CreateDefaultFromLocalUser();
		return new GrubCustomizationData
		{
			AvatarJson = container.Serialize(),
			SkinColorHex = "#FFFFFF"
		};
	}

	public static void Save( GrubCustomizationData data )
	{
		if ( data == null )
			return;

		data.GrubNames = SanitizeGrubNames( data.GrubNames );

		try
		{
			FileSystem.Data.WriteJson( SaveFileName, data );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Failed to save grub customization: {e.Message}" );
		}

		// Sync immediately to the local Player if we're already in a lobby.
		if ( Player.Local.IsValid() && !Player.Local.IsBot )
		{
			Player.Local.ApplyLocalCustomization( data );
		}
	}

	public static Color ParseSkinColor( string hex )
	{
		if ( !string.IsNullOrWhiteSpace( hex ) && Color.TryParse( hex, out var color ) )
			return color;
		return Color.White;
	}

	public static string FilterGrubName( string text, SteamId? sourceSteamId = null )
	{
		if ( string.IsNullOrWhiteSpace( text ) )
			return string.Empty;

		try
		{
			var filtered = Steam.FilterName( text, sourceSteamId ) ?? text;
			filtered = Steam.FilterChat( filtered, sourceSteamId ) ?? filtered;
			return filtered.Trim();
		}
		catch
		{
			return text.Trim();
		}
	}

	public static string SanitizeGrubName( string raw, SteamId? sourceSteamId = null )
	{
		if ( string.IsNullOrWhiteSpace( raw ) )
			return string.Empty;

		var cleaned = raw.Replace( "\r", "" ).Replace( "\n", " " ).Trim();
		if ( cleaned.Length > MaxNameLength )
			cleaned = cleaned[..MaxNameLength].Trim();

		return FilterGrubName( cleaned, sourceSteamId );
	}

	public static List<string> SanitizeGrubNames( IEnumerable<string> names, SteamId? sourceSteamId = null )
	{
		var result = new List<string>();
		if ( names == null )
			return result;

		foreach ( var raw in names )
		{
			if ( result.Count >= MaxGrubNames )
				break;

			var clean = SanitizeGrubName( raw, sourceSteamId );
			if ( !string.IsNullOrEmpty( clean ) )
				result.Add( clean );
		}

		return result;
	}

	public static string SerializeGrubNames( IEnumerable<string> names )
	{
		var clean = SanitizeGrubNames( names );
		return clean.Count == 0 ? "" : Json.Serialize( clean );
	}

	public static List<string> ParseGrubNames( string json, SteamId? sourceSteamId = null )
	{
		if ( string.IsNullOrWhiteSpace( json ) )
			return new List<string>();

		try
		{
			var parsed = Json.Deserialize<List<string>>( json );
			return SanitizeGrubNames( parsed, sourceSteamId );
		}
		catch
		{
			return new List<string>();
		}
	}

	public static ClothingContainer CreateDefaultFromLocalUser()
	{
		var container = ClothingContainer.CreateFromLocalUser();
		FilterContainer( container );
		return container;
	}

	public static void FilterContainer( ClothingContainer container )
	{
		if ( container == null )
			return;

		container.Clothing.RemoveAll( entry =>
		{
			if ( entry == null )
				return true;

			if ( entry.Clothing != null )
				return !IsValidCategory( entry.Clothing.Category );

			if ( entry.ItemDefinitionId != 0 )
			{
				var def = Sandbox.Services.Inventory.FindDefinition( entry.ItemDefinitionId );
				if ( def != null && Enum.TryParse<Clothing.ClothingCategory>( def.Category, true, out var cat ) )
					return !IsValidCategory( cat );
			}

			return false;
		} );
	}

	public static bool IsOwnedBoughtItem( Clothing clothing )
	{
		return clothing?.SteamItemDefinitionId is int id && Sandbox.Services.Inventory.HasItem( id );
	}

	public static string GetIconPath( Clothing clothing )
	{
		return clothing?.Icon.Path?.Trim( '/' ) ?? "";
	}

	/// <summary>
	/// Returns all head/face cosmetics the local player can equip:
	/// free/built-in citizen clothes plus all owned ("bought") Steam Inventory items.
	/// </summary>
	public static List<Clothing> GetAvailableClothing()
	{
		var result = new List<Clothing>();
		var seenDefIds = new HashSet<int>();

		// 1. Local / built-in Clothing resources (free items + already-loaded owned items)
		foreach ( var clothing in ResourceLibrary.GetAll<Clothing>() )
		{
			if ( clothing == null )
				continue;

			if ( !IsValidCategory( clothing.Category ) )
				continue;

			if ( !clothing.HasPermissions() )
				continue;

			if ( string.IsNullOrEmpty( clothing.Icon.Path ) )
				continue;

			result.Add( clothing );
			if ( clothing.SteamItemDefinitionId is int defId )
				seenDefIds.Add( defId );
		}

		// 2. Owned Steam Inventory items not yet in ResourceLibrary (mirrors s&box AvatarCatalog)
		foreach ( var def in Sandbox.Services.Inventory.Definitions )
		{
			if ( def == null || seenDefIds.Contains( def.Id ) )
				continue;

			if ( !Sandbox.Services.Inventory.HasItem( def.Id ) )
				continue;

			if ( !Enum.TryParse<Clothing.ClothingCategory>( def.Category, true, out var category ) )
				continue;

			if ( !IsValidCategory( category ) )
				continue;

			var placeholder = new Clothing
			{
				Title = def.Name,
				Category = category,
				Icon = new Clothing.IconSetup { Path = def.IconUrl },
				SteamItemDefinitionId = def.Id
			};

			result.Add( placeholder );
			seenDefIds.Add( def.Id );
		}

		// Show owned Steam Inventory items first, then alphabetically.
		return result
			.OrderByDescending( c => c.SteamItemDefinitionId.HasValue )
			.ThenBy( c => c.Title )
			.ToList();
	}

	public static (string AvatarJson, Color SkinColor) CreateRandomBotLook()
	{
		var container = new ClothingContainer();
		var freePool = ResourceLibrary.GetAll<Clothing>()
			.Where( c => c != null
				&& !c.SteamItemDefinitionId.HasValue
				&& !c.ReplacesBody
				&& IsValidCategory( c.Category )
				&& !string.IsNullOrEmpty( c.GetModel( Array.Empty<Clothing>(), new TagSet() ) ) )
			.ToList();

		void TryPickFromGroup( string group, float chance )
		{
			if ( Game.Random.Float( 0f, 1f ) > chance )
				return;

			var candidates = freePool.Where( c => GetCategoryGroup( c.Category ) == group ).ToList();
			if ( candidates.Count == 0 )
				return;

			var picked = Game.Random.FromList( candidates );
			var entry = container.Add( picked );
			if ( entry != null && picked.AllowTintSelect )
				entry.Tint = Game.Random.Float( 0f, 1f );
		}

		TryPickFromGroup( "hair", 0.55f );
		TryPickFromGroup( "face", 0.45f );
		TryPickFromGroup( "eyewear", 0.50f );
		TryPickFromGroup( "hats", 0.75f );

		var skinColor = Game.Random.FromArray( SkinPresets );
		return (container.Serialize(), skinColor);
	}

	public static string GetCategoryGroup( Clothing.ClothingCategory category )
	{
		return category switch
		{
			Clothing.ClothingCategory.Hat
				or Clothing.ClothingCategory.HatCap
				or Clothing.ClothingCategory.HatBeanie
				or Clothing.ClothingCategory.HatCostume
				or Clothing.ClothingCategory.HatSpecial
				or Clothing.ClothingCategory.Headwear
				or Clothing.ClothingCategory.HeadSpecial => "hats",
			Clothing.ClothingCategory.Hair
				or Clothing.ClothingCategory.HairShort
				or Clothing.ClothingCategory.HairMedium
				or Clothing.ClothingCategory.HairLong => "hair",
			Clothing.ClothingCategory.Eyes
				or Clothing.ClothingCategory.Eyewear
				or Clothing.ClothingCategory.GlassesEye
				or Clothing.ClothingCategory.GlassesSun
				or Clothing.ClothingCategory.GlassesSpecial => "eyewear",
			Clothing.ClothingCategory.Facial
				or Clothing.ClothingCategory.FacialHairBeard
				or Clothing.ClothingCategory.FacialHairMustache => "face",
			_ => "other"
		};
	}
}
