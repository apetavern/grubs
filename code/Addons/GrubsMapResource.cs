namespace Grubs.Addons;

/// <summary>
/// Describes an image-rendered Grubs map.
/// </summary>
[AssetType( Name = "Grubs Map", Extension = "gmap", Category = "Grubs" )]
public sealed class GrubsMapResource : GameResource
{
	/// <summary>
	/// Stable unique id, e.g. "yourorg.garden_party.garden_bed".
	/// Must not collide with builtin: ids.
	/// </summary>
	[Property] public string Id { get; set; } = "";

	[Property] public string Name { get; set; } = "";
	[Property, TextArea] public string Description { get; set; } = "";

	/// <summary>
	/// RGBA PNG. RGB is painted onto the terrain; alpha is the SDF mask
	/// (opaque = solid terrain, transparent = empty/air).
	/// 1 pixel = 2 world units.
	/// </summary>
	[Property, ResourceType( "png" )] public string Image { get; set; } = "";

	/// <summary>
	/// Force the LARGE badge. Maps with images wider than 1280px or taller than 640px
	/// are treated as large automatically.
	/// </summary>
	[Property] public bool IsLarge { get; set; }

	public static IEnumerable<GrubsMapResource> All => ResourceLibrary.GetAll<GrubsMapResource>();
}
