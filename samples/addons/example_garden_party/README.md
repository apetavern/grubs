# Example Garden Party (Reference Add-on)

A complete, minimal Grubs add-on project targeting `apetavern.grubs`. It demonstrates:

- one add-on project / Workshop item whose identity and metadata come from `example_garden_party.sbproj`
  (`Metadata`: `ParentPackage`, `Description`, `Version` [local editor runs only], `WorkshopTags`,
  `WorkshopId`) — there is no separate manifest resource,
- **Potato Gun** — a scripted weapon (`DefaultAmmo: 0`, `DropChance: 2.0`) with a custom
  projectile prefab and bot support (`PotatoGunWeapon.csx` + `PotatoGunBot.csx`),
- **Leaf Blower** — a scripted tool (`Type: Tool`, `DefaultAmmo: 1`, `DropChance: 1.0`) with no
  `BotEquipmentBehaviour`, so bots skip it,
- **Garden Bed** — an image-rendered map (`garden_bed.gmap` + 1024×512 RGBA `garden_bed.png`
  whose alpha channel is the solid-terrain mask and RGB is the painted grass/soil art).

See `docs/addons/AUTHORING.md` for the full contract.

## Files

```
example_garden_party.sbproj
Assets/
  weapons/potato_gun/
    potato_gun.geq
    potato_gun.prefab
    potato_gun_projectile.prefab
    PotatoGunWeapon.csx
    PotatoGunBot.csx
  tools/leaf_blower/
    leaf_blower.geq
    leaf_blower.prefab
    LeafBlower.csx
  maps/garden_bed/
    garden_bed.gmap
    garden_bed.png
  models/equipment/leafblower/      # source fbx, vmdl, vmat and textures
  models/traps/potato_cannon/       # source fbx, vmdl, skel/anim, vmat and textures
  scenes/addon_test.scene           # copy of Grubs' beach.scene for local Play-testing
```

Equipment and map ownership is inferred from the file path: anything under this project's
`Assets/` folder belongs to this add-on, and anything under a mounted Workshop item folder belongs
to that Workshop item. `.geq` and `.gmap` files do not contain an add-on reference.

## Testing locally (before publishing)

1. Open this folder as an s&box project (`example_garden_party.sbproj`). Target game is
   `apetavern.grubs` via `Metadata.ParentPackage`; Grubs is mounted read-only as the parent game,
   and this project's `Assets/` are mounted on top.
2. `Metadata.StartupScene` is `scenes/addon_test.scene` (a copy of Grubs' `beach.scene`), so the
   scene opens automatically — press **Play**. Grubs' lobby loads and the local add-on project
   shows as included in **Lobby → Add-ons**; the Potato Gun, Leaf Blower and Garden Bed map are
   live without any upload.
   - If the sample has not been published yet, its manager key is
     `project:shadb.example_garden_party`. Once `Metadata.WorkshopId` is set it becomes
     `workshop:<WorkshopId>` and merges with the matching subscribed Workshop item into a single row.
   - With the latest Grubs package installed, you can also use the editor menu
     **Grubs → Open Add-on Test Scene** / **Grubs → Play Add-on Test Scene** instead of the copied
     scene.
3. When ready to test published behavior, publish to the Workshop (Unlisted is fine) and subscribe.
   The s&box publisher writes the Workshop item id into `Metadata.WorkshopId` in this `.sbproj`
   automatically; keep the project open so the local view pairs with the subscribed item.
4. Host Grubs and open **Lobby → Add-ons** or **Settings → Add-ons**:
   - the row shows 1 weapon (`BOT ENABLED`) and 1 tool (`BOT SKIPPED`) and 1 map,
   - Potato Gun appears in the inventory disabled (`Ammo 0`) and is granted by weapon crates,
   - Leaf Blower appears in the tool pool/inventory and is never selected by bots,
   - `gr_show_droprates` includes the add-on entries with their author weight, multiplier and share,
   - Terrain → Maps shows **Garden Bed** with the `ADDON` badge and the PNG as its thumbnail.
5. Start a match / sandbox to try the Potato Gun (charged throw, explosive projectile), the Leaf
   Blower, and bots using the Potato Gun. Exclude the add-on in the lobby to verify its equipment
   disappears and selecting its map falls back to a built-in map.

## Map image notes

- `1024x512` RGBA PNG → `2048x1024` world units (1 px = 2 world units), bottom-left at
  `x = -1024`, `z = -64`.
- Left = `-X`, right = `+X`, top = high `+Z`, bottom = base `z = -64`.
- Alpha: `255` = solid terrain, `0` = air/sky; the 4 px anti-aliased edge becomes a soft SDF slope.
- RGB: grass strip + soil with pebbles and flowers.
