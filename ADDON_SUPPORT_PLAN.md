# Grubs Add-on Support — Implementation Plan (Draft for Approval)

Scope requested: community add-ons that add **custom weapons and tools** and **custom texture maps**, with per-weapon/tool **crate drop rates**, plus an **in-game add-on manager** for including/excluding subscribed add-ons.

This plan is based on the s&box engine source in the local install (`S:/Program Files/Steam/steamapps/common/sbox`), the `Facepunch/sbox-public` engine sources, the s&box docs, and the current Grubs source in this repo.

---

## 1. Research findings and hard constraints

### 1.1 How s&box add-ons work today

- **Add-on projects target a game.** An add-on `.sbproj` has a single `"Type": "addon"`, `Org`/`Ident`, and targets a game through `Metadata.ParentPackage` (set in Project Settings → Target Game). For Grubs that is `"apetavern.grubs"`.
  - The project is one package: `ProjectPublisher.WorkshopTypeFor` maps project `Type == "addon"` to Workshop type `"addon"`, and `PublishesOnlyToWorkshop` is true for `"addon"`, `"map"`, and `"clothing"`. Publishing the addon project creates/updates **one Workshop item** (saved `WorkshopId` in `.sbproj` Metadata) containing all published project files.
  - **One project can contain many content types** (prefabs, `.geq`, `.gmap`, textures, sounds, models, `.csx` scripts, etc.) inside its one Workshop item — but it does not contain multiple separately publishable/toggleable addon identities. To let users toggle groups separately, authors split them into separate addon projects/Workshop items.
  - **Workshop tags / addon types:** the upload tags the item `addon`, `target_ident:apetavern.grubs` (and `target:<gameWorkshopId>` if the game installs from Workshop). The publish modal picks up to 5 extra tags from the **target game's** `AddonTypes` metadata (e.g. `Weapons`, `Tools`, `Maps`); the engine Add-ons browser filters by one tag at a time, so one addon item tagged `Weapons` + `Maps` shows under both filters. `AddonTypes` does not create separate addons inside a project.
  - **Asset packs are a separate system:** `AssetPackPublisher`/`AssetPackContent` publishes an `Assets/<folder>` subfolder as an `assetpack` Workshop item (with `assetpack.json` + `Root`) that can be **installed into another project's Assets**; it is not mounted/loaded as a playable game addon. Do not confuse it with addon projects.
  - Docs: [Addon Project](https://sbox.game/dev/doc/getting-started/project-types/addon-project).
- **Add-on projects cannot ship compiled `Code/` C#.** `AddonPublishingTests` confirms addon publishing skips `Code/` folders/sources (shows feedback pointing to `.csx`); their logic lives in `.csx` script assets under `Assets/`. Scripts are plain C#-like source defining components, properties, and lifecycle methods, and have access to the target game's public API.
  - Docs: [Script Files](https://sbox.game/dev/doc/code/scripting/script-files) and [Scripting](https://sbox.game/dev/doc/code/scripting).
  - Engine implementation: `engine/Sandbox.Engine/Systems/Scripting/ScriptSystem*.cs`.
- **Scripts are networked safely for shared logic.** The host owns the script source; ordinary `.csx` files are replicated to clients (including late joiners), while `.server.csx` files execute only on the original host. `[Sync]` properties and `[Rpc.*]` methods on script components are supported by `ScriptNetworkWrappers` and covered by engine tests.
- **Host startup loads add-ons automatically.** `WorkshopAddons.GetEnabledAddonsAsync(gameIdent)` runs `Storage.Query { SubscribedOnly = true, TagsRequired = { "addon", "target_ident:<gameIdent>" } }`, filters by per-game enabled state (default enabled), and validates each item's `WorkshopItemMetaData` (`TypeName == "addon"`, `Meta.ParentPackage` ident matches the game). `GameInstance.cs` mounts all of them together and loads their scripts and resources **after** the game's own resources. `WorkshopItems` publishes the required Workshop IDs to clients, so clients install the same add-ons and receive the scripts. There is no pack/group layer above individual Workshop items: each subscribed item is independently toggled in the s&box Add-ons menu, but all loaded items' resources/scripts share the mounted game filesystem.
  - `engine/Sandbox.GameInstance/GameInstance.cs` (~lines 333–346)
  - `engine/Sandbox.Engine/Services/Workshop/WorkshopAddons.cs`
  - `engine/Sandbox.Engine/Services/Workshop/WorkshopItems.cs`
- **The engine menu already has an Add-ons page.** `game/addons/menu/Code/Platform/AddonsPage.razor`, `AddonCard.razor`, and `AddonPresets.cs` list subscribed/installed add-ons for the selected game, toggle them on/off, and save presets. It explicitly warns: *"Add-ons don't change in a running game. What you change here loads the next time you host."*
- **Engine per-game enable state is menu-side.** `MenuUtility.IsAddonEnabled/SetAddonEnabled/SetAddonsEnabled` live in the `Sandbox.Menu` assembly and write the engine's `workshop-addons` cookie (`WorkshopAddons`). `WorkshopAddons`, `WorkshopItems.GetMountedAddonIds()`, and `GameResource.Package` are internal.
  - The Grubs game project (`code/grubs.csproj`) references `Sandbox.System`, `Sandbox.Engine`, `Sandbox.Filesystem`, `Sandbox.Reflection`, and `Sandbox.Mounting` — not `Sandbox.Menu`.
- **Game-facing APIs that are available:**
  - `Storage.Query` / `Storage.QueryItem` / `Storage.IsSubscribed` / `Storage.IsInstalled` — list subscribed Workshop items for the game, with titles, thumbnails, tags, key-values, metadata, etc.
  - `Game.Ident` — current game ident (use `"apetavern.grubs"` / `Game.Ident`).
  - `Game.Cookies` — per-game persistent `CookieContainer` suitable for add-on manager preferences.
  - `ResourceLibrary.GetAll<T>()` — includes resources from mounted add-ons.
  - `GameResource.IsRemote` — public; `GameResource.Package` is internal, so resources cannot be directly mapped to a Workshop ID from the resource alone.
- **Existing texture maps are two PNG layers.** `code/Terrain/Terrain.Texture.cs` loads `textures/texturelevels/{Enum}.png` (foreground/sand layer) and `{Enum}_back.png` (background/rock layer) via `Texture.LoadAsync`, then adds each to `Sdf2DWorld` using `new TextureSdf( texture, 10, texture.Width * 2f, pivot: 0f )` transformed by `(-WorldTextureLength / 2f, -64f)`. `WorldTextureLength = foreground.Width * 2`, `WorldTextureHeight = foreground.Height * 2`. `TextureSdf` samples the **red channel** (bright/white = exterior/air, dark/black = interior/solid, with a 10px edge gradient); both built-in images have matching dimensions. These built-ins stay on that legacy two-layer tiling path. Add-on maps will use a new image-rendered layer (see §3.6): one RGBA PNG whose **alpha** builds the SDF and whose RGB is painted onto the terrain.
  - `code/Terrain/Terrain.Texture.cs`, `code/Terrain/Terrain.cs`
  - `code/Libraries/LibSdf/2D/Sdf2D.cs` (`TextureSdf`, `ColorChannel.R`)
  - `code/GrubsConfig.cs` (`TerrainType.Texture`, `TerrainTexture` enum)
  - `code/UI/Components/GameRules.razor` (map grid; hardcoded enum loop/path helpers)
- **Dedicated servers** load Workshop items from `host_workshop_collection` and `config/workshop.json` via `WorkshopServerItems`, then use the same `WorkshopItems` script/resource loading path.
- **Scripts are not a security sandbox.** They execute with the same privileges as game code. The in-game manager must clearly warn hosts that enabling an add-on runs its scripts; admins should only configure trusted add-ons.

### 1.2 Current Grubs gaps

| Area | Current behavior | Problem for add-ons |
|---|---|---|
| `code/Equipment/EquipmentResource.cs` | `.geq` has `Name`, `Description`, `Icon`, `Type`, `EquipmentPrefab`, `HideHatWhenDeployed`, `DefaultAmmo`, `DropChance`. `DropChance` is a relative crate weight. | No way to tag an equipment resource as belonging to an add-on; no manifest/identity; `DropChance` semantics are undocumented in code. |
| `code/Drops/CrateDrops.cs` | Static dictionaries/tables built from **all** `EquipmentResource.All`; `DropChance` normalized as `weight / sum(weights)`. `_init` cache; `RollForItem` indexes `dropMap[weapon]` without guarding an empty/overshoot result. | Add-on `.geq` files already leak into the drop tables as soon as the add-on is mounted, even though the player never receives the item; no enable/disable filtering, no multiplier, no robust empty-pool handling. |
| `code/Drops/Crate.cs` | Rolls the local drop table; `ResourceLibrary.Get<EquipmentResource>(resPath)`; finds existing inventory equipment by `Data.Name`; calls `IncrementAmmo()`. | If the add-on prefab is not in the player's inventory, the crate pickup silently does nothing. Name matching is brittle with duplicate names across add-ons. |
| `code/Systems/Pawn/Inventory.cs` | Clones the hard-coded `EquipmentPrefabs` list from `assets/prefabs/player/player_wrapper.prefab` (30 entries). `EquipmentResource.EquipmentPrefab` is currently unused at runtime. | Add-on equipment prefabs are never spawned in the inventory. `DefaultAmmo: 0` crate-only items require being present in the inventory for `Crate` to increment their ammo. |
| `code/Systems/GameMode/BaseGameMode.cs`, `FreeForAll.cs` | Host-authoritative sync fields; crates spawn at turn change; inventory initialized at round start. | No host-synced add-on configuration or session enable/disable state. |
| `code/UI/GameLanding/GameLanding.razor`, `GameRules.razor` | Host lobby UI and rules/terrain modal; no add-on UI. | Need in-game management and visibility for host/clients. |
| `code/UI/GameHud/InventoryDisplay.razor` | Fixed 5-column inventory grid; tooltip uses `Equipment.Name` (component property) and `Data.Description`. | Add-on equipment can grow the inventory and needs add-on-aware display/scroll. |
| `code/Bots/Combat/BotTactics.cs`, `BotBrain.cs` | Bots evaluate every available equipment with `Weapon` and known weapon types/names. | Unknown add-on weapons/tools may produce invalid bot plans or freeze bot turns. Bots use `BotEquipmentBehaviour` for add-on equipment and skip equipment without it. |
| `code/GrubsConfig.cs`, `code/Terrain/Terrain.Texture.cs` | Maps are a fixed `TerrainTexture` enum; loader hardcodes `textures/texturelevels/{enum}.png` + `_back.png`; terrain only renders tiling sand/rock materials; no map metadata, add-on ownership, preview, or validation. | Map add-ons cannot be discovered, selected, excluded, or rendered as image-textured terrain. Errors (missing image/bad dimensions) can crash or silently render nothing. |
| `code/UI/Components/GameRules.razor` | Map picker loops `Enum.GetValues<TerrainTexture>()`; preview path, large-map flag, and display names are hardcoded helpers. | Add-on maps cannot appear in the picker; no `ADDON` badge or validation diagnostics; helper logic must move to a catalog. |
| `code/Terrain/Terrain.cs`, `GameLanding.razor` | `WorldTextureLength/Height` are `[Sync]`, but there is no synced map ID; local `GrubsConfig.WorldTerrainTexture` is a ConVar; non-host map UI is not enforced read-only. | Clients need the host-selected map ID for lobby preview/name; add-on map selection must be host-controlled, synced, and validated when an add-on is excluded. |
| `code/grubs.csproj` / `.sbproj` | No `AddonTypes` metadata; no add-on documentation/sample. | Engine menu cannot categorize Grubs add-ons by type; authors lack a contract. |

### 1.3 Important engine limitation: toggling vs loading

The engine mounts and compiles add-on scripts **before** the Grubs scene starts. There is no supported way to unload an already-loaded add-on script/assembly inside a running session.

Therefore there are two distinct concepts that the UI must make explicit:

1. **Loaded this session** — chosen by the engine at host startup from subscribed, engine-enabled add-ons.
2. **Enabled in Grubs** — host-controlled include/exclude for gameplay (inventory, crates, equipment UI), which can change in the lobby and sync to clients immediately.

Disabling an add-on in Grubs can hide all of its weapons/tools and remove its drop entries for the current match, but its `.csx` script remains loaded if the engine already mounted it. To prevent script loading entirely, the host must disable the add-on in the **s&box Add-ons menu** before hosting (or configure the server's Workshop list). This is the same limitation the engine's own Add-ons page warns about.

> **Decided:** Grubs-level management only (no engine changes). The user's Add-ons settings menu controls Grubs-level inclusion/exclusion; scripts loaded by s&box at launch are still loaded by the engine, but excluded add-ons contribute no weapons/tools to Grubs gameplay or drop tables. The UI must show whether an add-on is engine-loaded vs Grubs-included and explain that stopping script loading requires the s&box Add-ons menu before hosting.

---

## 2. Goals and non-goals

### Goals

1. Add-on authors can create custom **weapons** and **tools** with:
   - custom `.geq` metadata,
   - custom prefabs, models, sounds, particles, and projectile/behaviour assets,
   - custom `.csx` script components for logic beyond data-only configuration,
   - per-equipment `DropChance` weights and `DefaultAmmo` behavior.
2. Add-ons are identified and validated by Grubs; invalid or conflicting content is reported clearly instead of silently breaking crates or inventory.
3. Users have an **Add-ons management menu in Settings** that:
   - lists subscribed Grubs add-ons from Steam and loaded Grubs add-on manifests,
   - shows whether each add-on is loaded this session, included in Grubs, and how many weapons/tools it contributes,
   - lets the user exclude included-by-default add-ons (all add-ons default to included),
   - lets the user set per-add-on crate drop-rate multipliers,
   - persists preferences via `Game.Cookies`,
   - shows validation errors and trust/load-timing warnings.
   The same reusable management view is available to the host in the lobby for match-specific edits before the match starts; edits are lobby-only and synced to clients by the host.
4. Droprate math is deterministic, visible (`gr_show_droprates`), and host/client consistent.
5. Existing no-add-on games behave exactly as before: same built-in inventory, same drop tables.
6. Provide a documented authoring workflow, a reference sample add-on, and a verification checklist.
7. Add-ons can implement bot logic through a documented contract (`BotEquipmentBehaviour`); if an add-on does not implement it, bots skip that equipment entirely and never use it.
8. Add-on authors can create **map add-ons** with a `.gmap` resource + one RGBA PNG: alpha builds the SDF silhouette and RGB is rendered onto the terrain as a world-projected image instead of a tiling material. Maps appear in the lobby map picker under "Maps", are host-selectable, sync to clients, and follow the add-on's Included/excluded state. Map-only add-ons are valid.

### Non-goals for v1

- Sandboxing or anti-cheat for untrusted add-on scripts (not provided by s&box scripting).
- Hot-loading/unloading add-on scripts within an active match (engine does not support it).
- Custom grub animation graphs or new hold poses (v1 uses existing `HoldPose` values).
- Full Workshop browser/storefront inside Grubs (the engine menu already has a full Add-ons page; Grubs shows subscribed/loaded add-ons).
- Changing engine assemblies or `Sandbox.Menu`; all work is in the Grubs repository.
- Code-defined/procedural map add-ons (v1 maps are texture image layers, matching the existing `TerrainType.Texture` path). Generated/cavern parameters remain built-in.
- Per-map drop tables, custom terrain materials/environments, custom water/skyboxes, map-owned scenes, or separate background/art layers as part of v1 map add-ons (document as future extension; first-party built-in maps keep their existing `_back.png` legacy path).

---

## 3. Proposed add-on contract

### 3.1 Add-on manifest: `GrubsAddonResource` (`.gaddon`)

New `GameResource` in `code/Addons/GrubsAddonResource.cs`:

```csharp
[GameResource( "Grubs Add-on", "gaddon", "Describes a Grubs add-on and its content.", Icon = "extension" )]
public sealed class GrubsAddonResource : GameResource
{
    /// <summary>Stable unique id, e.g. "yourorg.cool_weapons". Used as the config key.</summary>
    [Property] public string Id { get; set; } = "";

    /// <summary>Workshop item id once published. Used to match Steam subscription items.</summary>
    [Property] public ulong WorkshopId { get; set; }

    [Property] public string Title { get; set; } = "";
    [Property, TextArea] public string Description { get; set; } = "";
    [Property] public string Author { get; set; } = "";
    [Property] public string Version { get; set; } = "1.0.0";

    /// <summary>Default for hosts who have not saved a preference yet.</summary>
    [Property] public bool EnabledByDefault { get; set; } = true;
}
```

Authoring rules:

- Each add-on project contains exactly one manifest resource; recommended path `Assets/addons/<id>/addon.gaddon`. One addon project/Workshop item = one `GrubsAddonResource` group (all weapons/tools/maps in that project toggle together). For separately toggleable content groups, authors use separate addon projects/Workshop items.
- `Id` must be non-empty, lowercase, and unique across mounted add-ons (`[a-z0-9_.-]`, 1–64 chars). Recommend `Id` = the addon project's `Org.Ident` (e.g. `yourorg.garden_party`) so the manifest maps cleanly to the project/Workshop item; `WorkshopId` links the published item once known.
- `WorkshopId` may be `0` while developing locally. After the first Workshop upload, the author sets it so the in-game manager can pair the manifest with the subscribed Workshop item. Unlinked manifests still work as a Grubs add-on group; they are shown as "Local / not linked to Workshop".
- A manifest with no equipment and no maps is valid (content-only add-on); it simply shows 0 equipment/maps. A map-only add-on is also valid.

### 3.2 Extend `EquipmentResource` (`.geq`)

Update `code/Equipment/EquipmentResource.cs`:

```csharp
[Property, Category( "Add-on" )] public GrubsAddonResource Addon { get; set; }
```

- `Addon == null` means built-in Grubs equipment.
- Add-on equipment **must** reference its manifest via `Addon`; untagged resources not present in the base inventory list are ignored (with a warning), so an add-on `.geq` without a manifest cannot silently become always-on built-in content.
- Existing fields keep their meaning:
  - `DropChance` — **relative weight** for its crate pool (weapon or tool). `0` = never from crates; negative/NaN/Infinity are invalid and treated as 0 with a warning. It is **not** an absolute percentage; the UI shows the computed normalized share after all enabled weights are summed.
  - `DefaultAmmo` — `-1` unlimited; `0` starts in inventory unavailable (crate pickup grants ammo); `>0` starting ammo.
  - `Type` — `Weapon` or `Tool`, controls crate pool and inventory sorting.
  - `EquipmentPrefab` — **required** for add-on equipment.
  - `Name` — must be unique for display; internal matching uses `EquipmentResource` path/reference, not `Name`.
- Add XML doc comments / `[Description]` attributes for authoring clarity.
- Optional: fix the two built-in `.geq` entries (`brass_knuckles.geq`, `bunker_buster.geq`) whose `EquipmentPrefab` is currently null, or rely on the built-in prefab list fallback described in §4.2.

### 3.3 Prefab and script contract

A custom equipment prefab must contain:

- `Grubs.Equipment.Equipment`
  - `Data` → add-on's `.geq` resource
  - `Name` — should match `Data.Name` (UI/validation warns on mismatch; we will make UI prefer `Data.Name`)
  - `Model` → a `SkinnedModelRenderer` on the prefab (weapons should expose a `muzzle` attachment/bone; otherwise Grub eye position is used)
  - `HoldPose` — one of the existing `HoldPose` enum values (`Bazooka`, `Shotgun`, `Uzi`, `Throwable`, `Rifle`, `Swing`, `Droppable`, `Holdable`, `Minigun`, `Revolver`, `Knuckles`, `None`)
  - `Icon` path to a texture in the add-on (or a valid shared texture path)
- A `Grubs.Equipment.Weapons.Weapon` or subclass:
  - `Tool` for tools (`EquipmentResource.Type == Tool`)
  - existing compiled behaviours can be reused (`ProjectileLauncher`, `HitScanWeapon`, `TargetingWeapon`, `RemoteDetonateWeapon`, `SkipTurnWeapon`, `TorchWeapon`, etc.)
  - For projectile weapons, `ProjectileLauncher` on the same prefab with `ProjectilePrefab` pointing at an add-on projectile prefab.
- Optional custom `.csx` component(s) for unique behaviour. Two supported patterns (verify both in the Phase 0 spike):
  1. **Attach a script component to a prefab that already has `Weapon`/`Tool`**: script gets `[Property] public Weapon Weapon`/`Equipment`, sets `Weapon.OnFire = OnFire;` in `OnStart`, and uses `Weapon.SpawnProjectile(...)`, `Weapon.FireFinished()`, etc.
  2. **Derive a script component from `Weapon`/`Tool`** and override `FireImmediate` / `HandleComplexFiringInput` (if the engine allows deriving from Grubs compiled classes; verify in Phase 0).
- No top-level startup side effects in `.csx` files; all logic should live in components on prefabs. Add-ons excluded in Grubs are not spawned, but engine-loaded scripts still execute top-level startup statements.
- Bot support is optional and provided by attaching a `.csx` component derived from `Grubs.Bots.Addons.BotEquipmentBehaviour` to the prefab; see §3.4. Equipment without a `BotEquipmentBehaviour` is ignored by bots (never planned, equipped, or fired by AI).

### 3.4 Bot behaviour contract for add-ons

The user decision is that add-ons may implement bot logic, and bots skip add-on equipment that does not. Grubs exposes a compiled base class so a `.csx` script can opt in; engine tests already cover script classes deriving from a native base class (`ScriptLoadingTests.AssemblyGroups.cs`), and Phase 0 verifies it against Grubs types.

New compiled APIs in `code/Bots/Addons/`:

```csharp
namespace Grubs.Bots.Addons;

/// <summary>Context supplied when evaluating an add-on equipment as a bot attack candidate.</summary>
public sealed class BotWeaponSolveContext
{
    public Scene Scene { get; init; }
    public Player BotPlayer { get; init; }
    public Grub Shooter { get; init; }
    public Vector3 StandPosition { get; init; }
    public Grub PrimaryTarget { get; init; }
    public IReadOnlyList<Grub> Enemies { get; init; }
    public IReadOnlyList<Grub> Friendlies { get; init; }
    public Equipment.Equipment Equipment { get; init; }
    public Weapon Weapon { get; init; }
    public BotDifficultySettings Difficulty { get; init; }
    public bool HasSafeRetreat { get; init; }
    public float Wind { get; init; }
}

/// <summary>Per-frame context while the bot is aiming/firing this add-on equipment.</summary>
public sealed class BotWeaponRuntimeContext
{
    public Scene Scene { get; init; }
    public Player BotPlayer { get; init; }
    public Grub Shooter { get; init; }
    public Equipment.Equipment Equipment { get; init; }
    public Weapon Weapon { get; init; }
    public PlayerInput Input { get; init; }
    public BotDifficultySettings Difficulty { get; init; }
    public AimSolution Solution { get; init; }
    public Grub TargetGrub { get; init; }
    public float TimeInState { get; init; }

    /// <summary>Set by the add-on when its aiming phase is complete.</summary>
    public bool AimingComplete { get; set; }
    /// <summary>Set by the add-on when firing is complete and BotBrain should finish the turn.</summary>
    public bool FiringComplete { get; set; }

    public void SetMousePosition( Vector3 worldPos ) => BotPlayer.SetBotMousePosition( worldPos );
    public void SetFireDown( bool down ) => Input.SetFireDown( down );
    public void PulseFireOption() => Input.PulseFireOption();
    public void SetLookInput( float value ) => Input.BotLookInput = value;
    public void SetAnalogMove( Vector3 move ) => Input.BotAnalogMove = move;
    public PlayerInput PlayerInput => Input;
}

/// <summary>Optional add-on component. Attach a script subclass to the equipment prefab to let bots use it.</summary>
public class BotEquipmentBehaviour : Component
{
    /// <summary>
    /// Evaluate whether/how this equipment can attack from a candidate position.
    /// Return an AimSolution with Valid=true to become a bot candidate. Default is invalid,
    /// which means bots skip the equipment entirely.
    /// </summary>
    public virtual AimSolution SolveBotAttack( BotWeaponSolveContext context ) => default;

    /// <summary>
    /// Optional. Return true if this script handled aim input this frame; set
    /// context.AimingComplete when ready to fire. Return false to use BotBrain's generic aiming.
    /// </summary>
    public virtual bool TryTickBotAim( BotWeaponRuntimeContext context ) => false;

    /// <summary>
    /// Optional. Return true if this script handled fire input this frame; set
    /// context.FiringComplete when done. Return false to use BotBrain's generic firing.
    /// </summary>
    public virtual bool TryTickBotFire( BotWeaponRuntimeContext context ) => false;
}
```

Integration rules:

- `BotTactics.ChoosePlan` keeps the existing solver for built-ins. For add-on equipment (`EquipmentResource.Addon != null`), it finds the first `BotEquipmentBehaviour` component; if absent, the equipment is removed from bot `availableEquipment` and never considered. If present, it calls `SolveBotAttack` for each candidate `(node, enemy)` and builds a `BotPlan` from a valid `AimSolution`, using the same scoring (`ExpectedEnemyDamage`, `ExpectedSelfDamage`, `ExpectedFriendlyDamage`, `WaterKillScore`, `KillsAnyEnemy`, move/crate/retreat/variety penalties). Authors should estimate these values in `SolveBotAttack`.
- `BotBrain` caches the plan's `BotEquipmentBehaviour` when equipping. In `TickAiming`, if `TryTickBotAim` returns true, BotBrain skips generic aiming; when `AimingComplete` becomes true (and `TimeInState` timeout has not passed), it pauses and moves to `Firing`. If it returns false, generic aiming runs; for add-on `FiringType.Cursor`/`Complex` solutions with a non-zero `CursorTarget`, generic aiming also sets the bot mouse position to `CursorTarget` so simple cursor tools work without custom hooks.
- In `TickFiring`, if `TryTickBotFire` returns true, BotBrain skips generic firing; when `FiringComplete` or `BotPlayer.HasFiredThisTurn`, it calls `FinishFiring`. If it returns false, generic firing handles `Weapon.FiringType` (`Instant`, `Charged`, `Cursor`, `Continuous`, `Complex`) just like built-ins.
- Add safety timeouts for custom hooks (e.g., 4s aiming / 5s firing) so a buggy add-on script cannot hang a bot turn; log a warning once and finish the turn safely.
- Add-on tools can opt in the same way; `SolveBotAttack` can return a `CursorTarget` plan for cursor tools, or implement custom aim/fire hooks for special flow. Built-in utility planning (`Teleport`, `Girder`, `Blowtorch`) remains specialized; custom mobility tools use the generic attack/cursor path or custom hooks.
- Authoring docs must include a complete bot-enabled example with `SolveBotAttack` + `TryTickBotAim`/`TryTickBotFire`, explain `AimSolution` fields and difficulty values, and state that omitting `BotEquipmentBehaviour` means bots never use the equipment.

### 3.5 Public API surface for add-on scripts

Audit and expose only what authors need; keep existing compiled behavior stable:

- Existing public APIs already usable by scripts:
  - `Equipment`, `EquipmentResource`, `Weapon`, `Tool`, `ProjectileLauncher`
  - `Weapon.SpawnProjectile`, `Weapon.GetStartPosition`, `Weapon.GetMuzzleTransform`, `Weapon.GetMuzzleForward`, `Weapon.OnFire`/`OnFireFinished`, `Weapon.FireFinished`
  - `Health.TakeDamage`, `GrubsDamageInfo` factories, `ExplosionHelper.Instance.Explode`, `WorldPopupHelper` RPCs, `GrubsTerrain` public `[Rpc.Host]` modification methods
  - `Grub` properties (`Health`, `Owner`, `PlayerController`, `CharacterController`, `Animator`, `ActiveEquipment`, `WorldPosition`), `Equipment.Grub/Deployed/Ammo/Data/Model`
  - projectile components (`Projectile`, `PhysicsProjectile`, `ExplosiveProjectile`, `HomingProjectile`, `Shrapnel`, etc.)
- Planned visibility adjustments in Grubs C#:
  - `ExplosiveProjectile.ExplosionDamage` → public (currently private; add-on scripts cannot configure it dynamically)
  - `PhysicsProjectile` tunables (`Droppable`, `SetPositionOnStart`, `SetRotationOnStart`, `DirectionRandomizer`, `RotateTowardsVelocity`) → public
  - `Weapon.OwnerInput` and `IsBotOwner` → public read-only properties (scripts currently cannot read bot/local input through `Weapon`)
  - `EquipmentResource.DropChance/DefaultAmmo` XML docs and `[Range]`/`[Description]` metadata
  - `Equipment.Name` UI usage → prefer `Data.Name` (keep component property for compatibility)
- Add `code/Addons/AddonAPI.cs`: small documented static helper layer (not a wrapper that hides networking — just removes repeated boilerplate):
  - `GetEquipment(Component)`, `GetWeapon(Component)`, `SpawnProjectile(...)`
  - `Explode(Component source, Vector3 pos, float radius, float damage, Guid attackerGuid, string attackerName, float force = 128f)`
  - `IsHost`/`IsOwner` utilities
  - `WarnOnce`/logging helper for add-on diagnostics
- Expose reusable bot-solving helpers from `BotBallistics` for `BotEquipmentBehaviour.SolveBotAttack` authors:
  - existing public helpers (`GetGrubCenter`, `GetGrubCenterAt`, `DirectionToControllerPitch`, `PitchToDirection`) stay public and documented;
  - make the core aim solvers reusable, e.g. `TrySolveChargedArc(...)`, `TrySolveHitScan(...)`, `SolveDroppable(...)`, `SolveTargeting(...)` (or a small `BotAimSolvers` facade) so add-ons can solve common arc/hitscan/cursor/cursor-target patterns without reimplementing Grubs physics. Example add-on's bot script uses these helpers.
- Do not expose `WorkshopAddons`/internal engine APIs.

### 3.6 Map add-on contract (single RGBA PNG: RGB = terrain art, Alpha = SDF)

**Decision:** add-on maps are image-textured terrain, not tiling-material terrain. One RGBA PNG per map is both the visual texture and the SDF silhouette:

- **RGB** is sampled across the terrain faces (world-projected map image) instead of the tiling sand material.
- **Alpha** generates the SDF: **opaque (alpha > 0) = solid terrain, transparent (alpha 0) = empty/air**. Partial alpha gives edge gradients/soft SDF slopes.
- No separate `_back` image or low-res SDF image is required in v1. `TextureSdf` is sampled at the SDF layer's fixed grid resolution (Medium quality = 16 samples per 256-unit chunk), not at full image resolution, so the SDF is already lower resolution than the artwork; image dimensions only drive texture memory and visual detail. (If large-map performance requires it later, an optional lower-res SDF image can be added without changing the author contract.)

New `GameResource` in `code/Addons/GrubsMapResource.cs`:

```csharp
[GameResource( "Grubs Map", "gmap", "Describes an image-rendered Grubs map.", Icon = "map" )]
public sealed class GrubsMapResource : GameResource
{
    /// <summary>Stable unique id, e.g. "yourorg.garden_party.garden_bed". Must not collide with builtin: ids.</summary>
    [Property] public string Id { get; set; } = "";

    [Property] public string Name { get; set; } = "";
    [Property, TextArea] public string Description { get; set; } = "";
    [Property] public GrubsAddonResource Addon { get; set; }

    /// <summary>
    /// RGBA PNG. RGB is painted onto the terrain; alpha is the SDF mask
    /// (opaque = solid terrain, transparent = empty/air).
    /// </summary>
    [Property, ResourceType( "png" )] public string Image { get; set; } = "";

    /// <summary>Optional large-map badge override; if false/auto, computed from dimensions.</summary>
    [Property] public bool IsLarge { get; set; }
}
```

Image and world rules (document prominently in `AUTHORING.md` and editable map sample):

- **One RGBA PNG**, e.g. `Assets/maps/garden_bed/garden_bed.png`:
  - **Alpha mask:** opaque pixels create solid terrain, transparent pixels are air/sky. Hard alpha edges = crisp SDF surfaces; soft/anti-aliased alpha edges = gradients/slopes (existing 10px gradient width). Fully transparent image is invalid; fully opaque image is a solid block (warn).
  - **Color art:** RGB is projected in world space across the whole map rectangle and shown on the front/back terrain faces. `Srgb` sampling; shader should ignore the SDF mesh's tiling UV and derive map UV from world position so the image stays fixed to the map as chunks are destroyed/rebuilt.
  - **No `_back` layer in v1:** the image silhouette is the terrain; cut faces exposed by explosions/destruction use the existing tiling dirt/sand cut material (so craters look like soil, not stretched artwork). Scorch overlays remain supported by the map layer/shader (`ScorchLayer` attribute) for explosion darkening parity.
  - **Orientation:** image left = `-X`, image right = `+X`, image top = high `+Z`, image bottom = base `z = -64` (matching existing texture maps); verify/flip in Phase 0 and document with arrow diagram.
- **Scale/origin:** 1 pixel = 2 world units; `WorldTextureLength = width * 2`, `WorldTextureHeight = height * 2`; bottom-left at `x = -WorldTextureLength/2`, `z = -64` (same transform currently used by `DoTextureLoad`). SDF is `new TextureSdf( imageTexture, 10, imageTexture.Width * 2f, pivot: 0f, channel: ColorChannel.A, invert: true )` (alpha 255 = interior/solid, alpha 0 = exterior/air); `TextureSdf.WriteRaw` already persists channel + signed gradient width for client rebuild.
- **Size limits/guidance:** recommend 1024–2048px wide, height ≤ width; warn above `2048x1024`; reject 0/negative dimensions, > `4096x2048`, or missing/unloadable paths. Document that the SDF grid is coarse relative to art (Medium quality), so tiny details/1px walkways may not survive collision; design readable silhouettes.
- **Content checks:** warn if alpha is all 0 (no terrain), all 255 (no air/spawn space), or terrain exists only far from the lower spawn region; hard failures fall back safely on host load.
- **Preview:** use the same `Image` PNG for the map card thumbnail; no separate preview asset needed.
- **Ownership/manifest:** every `GrubsMapResource` must reference `Addon` (same manifest pattern as `.geq`). Untagged `.gmap` resources not in the built-in catalog are ignored with a warning. `GrubsAddonResource` groups enable/disable and Workshop identity; map-only add-ons are valid.
- **Built-in maps remain code-defined and unchanged:** existing `GrubsConfig.TerrainTexture` enum entries stay valid as built-in `MapCatalog` entries (`builtin:<enum-name>`) using the legacy two-layer tiling path. Addon maps use the new image-textured `map.sdflayer` path. Do not mutate the enum at runtime.
- **Add-on map identity:** `Id` is a stable string (`[a-z0-9_.-]`, 1–64 chars) unique across built-in and add-on maps; addon manifest `Id` prefixes recommended. `MapCatalog` keys selected maps by `Id`, not enum value/display name.
- **No scripts required:** map add-ons are PNG + `.gmap` data. They can coexist in a mixed add-on with weapons/tools. `AddonTypes` in Grubs `.sbproj` includes `"Maps"`; authors choose the Workshop Maps tag on publish.

Example `.gmap` (path relative to add-on `Assets/`):

```json
{
  "Id": "yourorg.garden_party.garden_bed",
  "Name": "Garden Bed",
  "Description": "A neat little patch of dirt and stone.",
  "Addon": "addons/yourorg.garden_party/addon.gaddon",
  "Image": "maps/garden_bed/garden_bed.png",
  "IsLarge": false,
  "__references": [],
  "__version": 0
}
```

Rendering pipeline requirements (new, §4.7 covers integration):

- New shader `assets/shaders/gr_map_terrain.shader` (based on `gr_foreground_scorch.shader` / Borealis standalone module) + material `assets/materials/environment/map_terrain.vmat`:
  - samples `Texture2D g_tMap < Attribute("MapTexture"); >;` using world-position-derived UV + `MapParams` attribute (world origin/size/flip);
  - samples `g_tScorchLayer`/`ScorchLayer_Params` like existing terrain shaders so scorched areas still darken;
  - uses standard lighting/fog/shading model and a neutral fallback texture if the map texture is missing;
  - ignores mesh UV for the front/back map image.
- New built-in SDF layer `assets/materials/sdf/map.sdflayer`: Medium quality, `Depth: 128`, `Offset: 0`, round edge matching sand; `FrontFaceMaterial`/`BackFaceMaterial` → `materials/environment/map_terrain.vmat`; `CutFaceMaterial` → existing `materials/environment/dirt_a.vmat` or `sand_shells.vmat`; `ReferencedTextures` includes `materials/sdf/scorch.sdflayer` as `ScorchLayer`; `CollisionTags: solid`.
- **SDF layer resource must be a disk resource:** `SdfWorld` network sync sends `modification.Resource.ResourceId` and clients resolve it with `ResourceLibrary.Get<TResource>(resId)` (`SdfWorld.ReadRange`). A runtime-created layer would have no resource ID. Use the single built-in `materials/sdf/map.sdflayer` for all addon maps; pass the per-map texture and UV rect through per-chunk renderer attributes.
- **Per-chunk renderer attributes:** add a generic hook in vendored `code/Libraries/LibSdf` (`SdfWorld`/`SdfChunk` renderer-created/updated event/callback) so `GrubsTerrain` can set `MapTexture` + `MapParams` on every chunk's `SceneObject` when built/rebuilt (and when the client map texture finishes loading). Existing `ScorchLayer` `Renderer.Attributes.Set` in `SdfChunk.UpdateLayerTexture` is the precedent.
- **Texture availability:** host and clients resolve the same addon map via mounted addon assets; clients get the addon through engine Workshop requirements. If the texture is missing/unloaded on a client, use the fallback material/texture and log an error; SDF geometry sync still needs the texture path in `TextureSdf`, so local/unlinked addon maps require clients to have the same addon (documented; use unlisted Workshop publish for multiplayer testing).

---

## 4. Runtime architecture

### 4.1 New modules

- `code/Addons/GrubsAddonResource.cs` — manifest resource.
- `code/Addons/GrubsMapResource.cs` — `.gmap` map resource (PNG paths + manifest link + metadata).
- `code/Addons/AddonCatalog.cs` — pure discovery/validation of loaded manifests, `.geq` resources, and `.gmap` resources.
- `code/Addons/AddonSettings.cs` — user-persisted preference model (serialized in `Game.Cookies`): per-addon `Included` (default `true`) and `DropMultiplier` (default `1.0`).
- `code/Addons/AddonManager.cs` — host-authoritative session manager, sync, Steam subscription query, events. Excluded add-ons are filtered from the effective equipment catalog and drop tables; default is included.
- `code/Addons/AddonAPI.cs` — author helper facade.
- `code/Equipment/EquipmentCatalog.cs` — builds the effective equipment catalog (built-in + enabled add-on equipment) and exposes prefab resolution/validation.
- `code/Terrain/MapCatalog.cs` — merges built-in `TerrainTexture` maps with valid enabled add-on `GrubsMapResource`s; resolves selected map, preview/large metadata, map IDs, validation diagnostics, fallback selection; distinguishes `LegacyLayers` vs `MapImage` render mode.
- `code/Terrain/GrubsTerrain.Renderer.cs` (or partial) — map texture loading, world→UV `MapParams`, per-chunk renderer attribute application, client sync/fallback handling.
- `assets/shaders/gr_map_terrain.shader`, `assets/materials/environment/map_terrain.vmat`, `assets/materials/sdf/map.sdflayer` — world-projected map image terrain rendering + SDF layer for addon maps.
- `code/Bots/Addons/BotEquipmentBehaviour.cs` — script-visible base component + `BotWeaponSolveContext` / `BotWeaponRuntimeContext` / `AimSolution` contract.
- `code/UI/Addons/AddonManagerView.razor` + `.scss` — reusable Add-ons management view used by Settings and lobby.
- `code/UI/Addons/AddonEntryView.cs` (optional view-model/row model) — keeps Razor logic simple.
- `docs/addons/AUTHORING.md` — author guide.
- `samples/addons/example_garden_party/` — reference add-on project with a weapon, a tool, and a small two-layer example map (not part of game build).

### 4.2 `EquipmentCatalog` (effective equipment)

Responsibilities:

1. **Built-in entries**: walk the existing `Inventory.EquipmentPrefabs` list from `player_wrapper.prefab` in its existing order, collecting each prefab's `Equipment.Data` `EquipmentResource` and prefab path. This preserves all existing built-ins (including the two `.geq` entries with null `EquipmentPrefab`) and gives us an authoritative built-in path set.
2. **Add-on entries**: scan `ResourceLibrary.GetAll<EquipmentResource>()` for resources with `Addon != null`; validate and group by manifest.
   - Validate:
     - manifest `Addon.Id` valid/non-empty/unique,
     - `EquipmentPrefab` non-null/valid,
     - `Name` non-empty; warn on duplicate display name across enabled equipment,
     - `Type` valid (`Weapon`/`Tool`), `HoldPose` valid (enum parse always valid; warn if `None` for a weapon that should hold something),
     - `DropChance` finite; treat non-finite/negative as 0 with warning,
     - `DefaultAmmo >= -1`,
     - prefab has `Equipment` component, `Equipment.Data == this resource`, and a `Weapon` component (or subclass); `EquipmentResource.Type == Tool` should correspond to a `Tool`/tool behaviour prefab.
   - Invalid entries are skipped from runtime pools and recorded in `AddonCatalog.Diagnostics` for UI/logs (`Log.Warning`).
3. **Untagged/unknown resources**: any `EquipmentResource` not in the built-in prefab list and with `Addon == null` is ignored (warning logged: missing `Addon` manifest reference). This prevents add-on `.geq` files from silently acting as built-ins.
4. **Filtering**:
   - `GetEnabledAddonEquipment()` returns valid add-on entries whose addon id is in the host's effective enabled set.
   - `GetEnabledEquipment()` returns built-ins + enabled add-on entries, deduped by resource path/prefab path.
   - `GetPrefabFor(EquipmentResource)` returns the built-in prefab or add-on `EquipmentPrefab` cloned via `SceneUtility.GetPrefabScene(prefab).Clone()` (verify exact prefab API in Phase 0).
   - Maintain a revision counter incremented when enabled set/multipliers/catalog change, used by `CrateDrops` caches.
5. **Built-in `Inventory.EquipmentPrefabs`**: keep the serialized list untouched for backwards compatibility and scene stability. Add-on prefabs are appended only on top of it.

### 4.3 `AddonCatalog` (manifest + subscription discovery)

- Builds a snapshot from `ResourceLibrary.GetAll<GrubsAddonResource>()`, `EquipmentResource`s, and `GrubsMapResource`s:
  - `AddonView`: manifest, `Id`, `WorkshopId`, `Title`, `Author`, `Version`, `EnabledByDefault`, equipment list, maps list, diagnostics, `IsLoaded` (manifest present), `HasEquipment`, `HasMaps`.
- Async Steam discovery in `AddonManager`:
  - `new Storage.Query { SubscribedOnly = true, TagsRequired = { "addon", $"target_ident:{Game.Ident}" } }.RunAll()` (or paged `Run`).
  - For each `QueryItem` create/merge a row:
    - match to manifest by `QueryItem.Id == manifest.WorkshopId` (primary); optional fallback matching by `QueryItem.PackageIdent == manifest.Id` or normalized title.
    - Match result: `Loaded` (manifest/resources discovered), `SubscribedNotLoaded` (Steam item but no manifest in mounted resources — e.g., engine disabled at launch or non-Grubs-content add-on), `UnlinkedManifest` (manifest with WorkshopId 0 or no Steam match).
  - Handle `QueryResult.Failed`, offline, or query exception gracefully: keep manifest-based rows, set `QueryError` for UI retry; never clear saved settings.
  - Row data for UI: `Id` (manifest Id or `workshop:<id>` fallback), `WorkshopId`, `Title`, `Author`, `Thumbnail`/`Preview`, `Description`, `TypeTags` (from `QueryItem.Tags` / `AddonTypes`), `EquipmentCount`, `MapCount`, `Enabled`, `DropMultiplier`, `Status`, `Diagnostics`.
  - Map validation metadata: image path, load state, dimensions, alpha statistics/empty/full warnings, `IsLarge`; maps from excluded add-ons are hidden from the picker but still listed in the manager with an excluded badge.
- No reliance on internal engine `GetMountedAddonIds`; manifest presence is the source of truth for loaded Grubs content.

### 4.4 `AddonManager` (session authority + sync)

- Implement as a scene component `Grubs.Systems.Addons.AddonManager` attached to the scene object hosting `GrubsNetworkManager` (or instantiate from `GrubsNetworkManager.OnStart` if absent). It can mirror the existing `LocalComponent`/host-authoritative patterns.
- Static `Current`/`Instance` for UI and inventory lookups.
- User-persisted config loaded from `Game.Cookies` key `"gr_addons"`:
  ```json
  {
    "Version": 1,
    "Addons": {
      "yourorg.cool_weapons": {
        "Excluded": false,
        "DropMultiplier": 1.0
      }
    }
  }
  ```
  - Unknown add-ons default to **included** (`Excluded = false`), matching the user decision; `DropMultiplier = 1.0`.
  - Clamp multiplier to `[0, 5]` and reject NaN/Infinity.
  - `AddonId` key is manifest `Id`; for subscribed/unlinked items without manifest, use `workshop:<WorkshopId>` so preferences survive if the manifest appears later (optionally migrate when `WorkshopId` matches).
  - The user's Settings → Add-ons tab edits this persisted config. When that user hosts, their exclusions/defaults seed the lobby's effective config.
- Host-only lobby editing (before `GameStarted` only):
  - `SetIncluded(string addonId, bool included)` / `SetDropMultiplier(string addonId, float multiplier)`
  - `IncludeAll/ExcludeAll` for currently known add-ons
  - Changes update the lobby's effective session config, persist to the host's `Game.Cookies`, and synchronize to clients. Active-match changes are disabled; the next lobby uses the saved prefs.
- Clients never mutate host match config. Their Settings → Add-ons prefs apply when they host (or local single-player); in a lobby they see read-only synced state. If a client has locally excluded an add-on that the host included, the host's synced config wins for that match.
- Session sync:
  - Add host-synced fields on `AddonManager` (or `BaseGameMode`) — e.g. `[Sync(SyncFlags.FromHost)] public string SessionConfigJson { get; private set; }` or `NetList<string>` + `NetDictionary<string,float>`; choose the simplest serialization supported by the engine. A compact JSON string is easiest to pass atomically and includes enabled IDs + drop multipliers; it can also be passed as an argument to `InitializeWeapons` to eliminate startup race (see §4.5).
  - Clients parse the session config and use it for `EquipmentCatalog`, `CrateDrops`, and UI read-only state. Clients never use their own local `Game.Cookies` for host match settings.
  - On late join / host migration, `AddonManager` reads current synced session config; `InitializeWeapons` for late-joining players uses it.
  - On include/exclude changes, notify `MapCatalog`/`GrubsTerrain`: if the currently selected addon map belongs to an addon that became excluded/unloaded, fall back to a safe built-in map and re-init/warn (see §4.7). Map-only add-ons do not show a drop multiplier control (no droppable equipment).
- Locking:
  - Editable only in lobby / before match start (`BaseGameMode.Current.GameStarted == false`) or sandbox? For safety, allow edits in lobby; during an active game, UI disables toggles and explains changes apply next lobby/match. Host can still edit via console before next round if desired; keep simple: lobby-only.
- Console commands (host only, useful for dedicated servers):
  - `gr_addons_list` — list manifests/subscribed rows, enabled state, multipliers, diagnostics.
  - `gr_addons_enable <id|workshopId>` / `gr_addons_disable <id|workshopId>`
  - `gr_addons_dropmult <id|workshopId> <float>`
  - Update existing `gr_show_droprates` to include source add-on and effective weight/normalized percentage.

### 4.5 Inventory startup and crate flow

**`Inventory.InitializeWeapons`** (`code/Systems/Pawn/Inventory.cs`):

- Keep `EquipmentPrefabs` as the built-in list.
- Build the list to spawn:
  - all built-in prefabs in existing order,
  - plus each enabled add-on `EquipmentResource.EquipmentPrefab` (validated, unique path) from `EquipmentCatalog` for the run's effective add-on config.
- Spawn each prefab in the same manner as today (`Clone`, `NetworkSpawn`, get `Equipment`, set `SlotIndex`, `Initialize(Player)`, `Holster()`), using `SceneUtility.GetPrefabScene(prefab).Clone()` for `PrefabFile` add-on prefabs.
- **Race elimination:** change `Inventory.InitializeWeapons()` to accept the host's serialized add-on session config (e.g., `[Rpc.Owner(NetFlags.HostOnly)] public void InitializeWeapons( string addonSessionJson )`); update the host call in `FreeForAll.StartRound` to pass `AddonManager.Current.SessionConfigJson`. Store it in `AddonManager`/local inventory context so clients build the exact same enabled equipment list even if synced NetList updates have not arrived yet. Keep a parameterless fallback for compatibility.
- If an enabled add-on prefab fails to load/clone on a client, log a warning and continue with remaining equipment (do not abort the whole inventory loop; current `return` on error should become `continue` per item with clear logging).
- Sorting: preserve current policy as much as possible, but ensure add-on equipment is appended after built-ins (or sort consistently) so toggling add-ons does not randomly reshuffle built-in slots. Suggested: tools first; within each group built-ins in existing order, then add-on equipment sorted by addon title + equipment name; keep existing `DropChance` sort only if it matters for built-ins — decide during implementation and keep clients/host identical.
- Bots: in `BotTactics` / `BotBrain`, use `BotEquipmentBehaviour` for add-on equipment (see §3.4); add-on equipment without that component is excluded from bot planning/equipment and never used by bots.

**`CrateDrops`** (`code/Drops/CrateDrops.cs`) — rewrite:

- Replace static `_init` dictionaries with a rebuildable `DropTables` built from `EquipmentCatalog.GetEnabledEquipment()`:
  - For weapons and tools separately, include entries where `DropChance > 0`.
  - Effective weight = `resource.DropChance * multiplierFor(resource.Addon)` (built-ins multiplier 1.0).
  - Skip zero/non-finite weights; guard `sum <= 0` → empty table.
  - Build cumulative thresholds normalized to 1; store `EquipmentResource` references (not just paths) for reliable lookup.
  - Roll with `roll = Game.Random.Float(0f, 1f)`, clamp to last entry if floating error; return `EquipmentResource` (or null if table empty).
- Rebuild trigger: `AddonManager` config changes, round start, catalog revision changes. Cheap enough to cache by revision.
- `gr_show_droprates`: print total count, source addon (or `Built-in`), author weight, multiplier, normalized percentage; guard empty tables.
- Preserve existing relative-weight behavior for built-ins when no add-ons are enabled (exact same weights/probabilities).

**`Crate`** (`code/Drops/Crate.cs`):

- Use `CrateDrops.RollWeapon()`/`RollTool()` returning `EquipmentResource` (or null when pool empty). If null, log/ignore pickup without crashing.
- Find player inventory equipment by `e.Data == resource` (or matching `ResourcePath`), not `Data.Name`.
- If not found (e.g., addon enabled mid-session before inventory refresh), either skip with warning or append/instantiate on demand; for v1 log warning; lobby-lock prevents normal mismatch. (Add-on equipment with `DefaultAmmo: 0` will be present in inventory.)
- Popup uses `resource.Icon`.

**`FreeForAll` / `BaseGameMode`**:

- Ensure host finalizes `AddonManager` session config before round start; pass to `Inventory.InitializeWeapons` RPC.
- On round start/host change, rebuild drop tables. On host leaving / host migration, new host adopts synced config; re-run.

### 4.6 Networking/security model

- Host is authoritative for add-on enablement, drop multipliers, and persisted Grubs settings.
- Clients receive host session config and apply the same filtering/drop tables; UI is read-only for non-hosts.
- Add-on scripts connect to prefabs; the game never spawns prefabs from excluded add-ons. Engine still shares/replicates scripts from host (including excluded add-ons if engine-mounted), so excluded add-ons' top-level script startup code still runs — documented warning.
- Provide `AddonAPI` and docs emphasizing:
  - `IsProxy` checks for local-only logic (mirror `Weapon.OnUpdate` patterns).
  - Use `[Rpc.Broadcast]`/`[Sync]` or `[Rpc.Host]` appropriately; use Grubs helpers (`ExplosionHelper`, `GrubsTerrain`, `Health.TakeDamage`) that already follow the game's networking conventions.
  - Prefer host-authoritative damage/terrain operations; follow existing weapon/projectile examples.
- Trust warning in UI: add-on scripts have game privileges; only hosts enable add-ons they trust. Dedicated servers use `workshop.json`/`host_workshop_collection` as the allowlist.
- If a client lacks an add-on prefab resource (mounted add-on failure), inventory skips it and logs an error; UI can show local catalog status on the client if manifest missing.

### 4.7 Map selection, terrain sync, and image-rendered maps

**`MapCatalog`**

- `MapEntry` fields: `Id` (`builtin:<enum>` or addon `GrubsMapResource.Id`), `DisplayName`, `Description`, `PreviewPath`, `RenderMode` (`LegacyLayers` for built-ins / `MapImage` for addon maps), `BuiltinTexture` (legacy enum fallback), `MapResource` (addon), `Addon`, `IsAddon`, `IsLarge`, `ForegroundPath`, `BackgroundPath`, `ImagePath`, `Width`, `Height`, `ValidationErrors/Warnings`.
- `AvailableMaps` / `GetAvailableMaps(includeAddons, addonConfig)` yields built-ins always (existing enum entries, existing order) and valid enabled addon maps (manifest included + not excluded). Excluded/unloaded addon maps are hidden/disabled from selection. Sorting: built-ins first in existing order, then addon maps by addon title/name.
- Built-in entries preserve current behavior: `builtin:grubs`, `builtin:antfarm`, `builtin:bunkers`, `builtin:hightower`, `builtin:archipelago`, `builtin:sandcastle`, `builtin:shipwreck`, `builtin:volcano`, `builtin:viaduct`, `builtin:skullisland`; paths `textures/texturelevels/{lower}.png` + `_back.png`; existing display-name/large-map mappings; legacy two-layer tiling render path unchanged.
- `ResolveSelected(TerrainType, string mapId, TerrainTexture legacyTexture)` returns a `MapEntry`; if mapId is empty, maps built-ins from `legacyTexture`; if an addon map is missing/excluded/invalid, returns fallback + diagnostics.
- Map resource validation (sync metadata + async texture checks cached in catalog): `Id` unique/valid, `Addon` valid and included, `Image` non-empty/loads via `Texture.LoadAsync`, dimensions positive and within limits (`<=4096x2048`, warn `>2048x1024`), alpha channel has both solid and empty pixels (warn all-empty/all-solid, hard reject all-empty), `IsLarge` computed from dimensions (width > 1280 or height > 640) unless explicitly overridden; duplicate IDs between addon and built-in (`builtin:` prefix reserved) rejected.

**`GrubsConfig` selection state**

- Keep `TerrainType` (`Generated`, `Texture`, `Cavern`) and `TerrainTexture` enum intact for compatibility; rename the UI label from "Texture" to **"Maps"** (the enum value remains `Texture`).
- Add `[ConVar("terrain_map_id")] public static string WorldMapId { get; set; } = "";` plus maybe keep `WorldTerrainTexture` as legacy fallback. Selecting a built-in map sets `WorldTerrainType = Texture`, `WorldMapId = "builtin:<enum>"`, and keeps `WorldTerrainTexture = enum` for fallback. Selecting an addon map sets `WorldTerrainType = Texture` and `WorldMapId = map.Id`; enum value stays whatever it was as fallback.
- Update terrain hash in `GameRules.razor` and `BuildHash` to include `WorldMapId`, plus selected addon map ID; map selection triggers `GrubsTerrain.Init()` after debounce like existing.

**`GrubsTerrain` host/client sync**

- Add `[Sync(SyncFlags.FromHost)] public string SelectedMapId { get; set; } = "";` (or reuse a new map-state component if cleaner). Host sets it on map selection and on `Init()`; clients read it for lobby cards/preview/name. Keep existing `WorldTextureLength/Height` sync.
- Host `Init()`:
  - resolve `MapCatalog.ResolveSelected(...)` to `MapEntry`.
  - if `LegacyLayers` (built-in texture): existing `SetupWorldFromTexture()` path but using `entry.ForegroundPath`/`BackgroundPath`.
  - if `MapImage` (addon map): load `Texture.LoadAsync(entry.ImagePath)`; validate; set `MapImageTexture` field; compute `WorldTextureLength = tex.Width * 2`, `WorldTextureHeight = tex.Height * 2`, update `GrubsConfig.TerrainLength/Height` (existing behavior); build `TextureSdf( tex, 10, tex.Width * 2f, pivot: 0f, channel: ColorChannel.A, invert: true )`; transform `(-WorldTextureLength / 2f, -64f)`; add to `SdfWorld` with `MapLayer` (`materials/sdf/map.sdflayer`); set `SelectedMapId = entry.Id`; initialize `MapParams` (world origin/size/flip) for renderer attributes.
  - On texture load/validation failure: log error with addon/map name; show fallback (safe built-in default map or `SetupGeneratedWorld()`); set `SelectedMapId` to fallback/empty; never crash.
  - `GrubsTerrain.Renderer`/partial helper subscribes to the new LibSdf renderer-updated hook; applies `MapTexture` + `MapParams` attributes to each chunk `SceneObject` for `MapImage` layers; re-applies when client map texture finishes loading; sets fallback material/attributes if texture unavailable.
- Client `Init` is not called (`BaseGameMode.OnStart` only host calls Init); clients receive `SelectedMapId`, SDF modifications (including serialized `TextureSdf` with `ColorChannel.A` + signed gradient width and `map.sdflayer` resource ID), and load the addon map texture for rendering/attributes and lobby preview. If the addon isn't mounted, render fallback and log; multiplayer map addons should be published unlisted/subscribed so clients receive the asset.
- `GameRules.razor` / map picker:
  - iterate `MapCatalog.AvailableMaps` instead of enum; use `MapEntry.PreviewPath` for card background; show `LARGE` and `ADDON` badges; `MapEntry.DisplayName`; select by `Id` (not enum int); host/local only (non-host clients read-only with synced `SelectedMapId`); add empty/error state if no maps.
  - labels: top terrain type button "Maps" (icon `image`/`map`); keep Generated/Cavern unchanged; update `GetTexturePreviewPath`/`IsLargeTextureMap`/`FormatMapName` into `MapCatalog`.
- `TerrainPreview.razor`: refresh icon allowed for host on generated/cavern and texture/addon maps; camera framing uses `WorldTextureLength/Height` (already fallback config); ensure addon map selected in lobby renders preview once host `Init` completes; clients preview updates from synced SDF/SelectedMapId.
- `GameLanding.UseLargerTerrain` / `ShouldSuggestLargerTerrain`: do not silently replace an addon map with Generated; evaluate selected `MapEntry` size; if map is too small for >4 players show a warning and only switch to Generated when the host explicitly clicks the "Use Larger Terrain" action (or if current behavior requires, document; preserve addon map selection where possible).
- Terrain-dependent systems: `GirderTool`, `TeleportTool`, `TargetingWeapon` already check `WorldTerrainType is Texture && z >= WorldTextureHeight + 64`; `TerrainNavGraph`/`BotTactics` already read `WorldTextureLength/Height` — addon maps inherit these paths; test spawns/navigation/sudden-death lowering on addon maps. `Sdf2DArray`/network path handles `TextureSdf` channel alpha via existing signed gradient serialization; verify.
- Console commands: `gr_reload_texture_terrain` should use `MapCatalog` resolution (works for addon maps), add `gr_map_select <id>` host-only for dedicated-server/admin testing (optional), and `gr_maps_list` diagnostic.

---

## 5. Add-ons management UI

### 5.1 Entry points and layout

- **Primary entry point — Settings menu:** add an **Add-ons** tab to `code/UI/Menu/Settings.razor` (next to Audio and Controls), using a new reusable `AddonManagerView.razor` inside the existing `.scrollable` area. This is the user-facing add-on management menu requested. It works in the main menu and is the place a user decides which subscribed add-ons to exclude; all add-ons are included by default and can be toggled off.
- **Lobby host entry point:** add a host-visible **ADD-ONS** button in `GameLanding.razor` (near `Change Settings` / `Edit Game Rules`, icon `extension`) that opens the same `AddonManagerView` in an overlay for lobby-only match edits (include/exclude + drop multipliers), synced to clients. Keep a compact lobby summary for all players (e.g., `Add-ons: 2 included · 3 weapons, 1 tool`).
- **Scope rules:**
  - Settings → Add-ons is the persistent user manager; changes save to `Game.Cookies` and apply when that user hosts (or plays locally).
  - Lobby → Add-ons is host-only and editable only before the match starts; clients see it read-only with the host's synced state. Changes are saved to the host's persisted config and take effect for the current lobby/next round.
  - During an active match, edits are disabled with a clear explanation.
- `AddonManagerView` sections:
  1. **Header**: "Add-ons", refresh icon, summary counts (weapons/tools/maps); in lobby add a close button.
  2. **Warning banner**:
     - "Add-ons run scripts with game privileges. Only include add-ons you trust."
     - "s&box loads enabled add-ons before Grubs starts. Excluding an add-on here removes its weapons/tools/maps from Grubs gameplay; to stop its script loading, disable it in the s&box Add-ons menu and re-host."
  3. **Filter/tabs**: All / Subscribed / Loaded / Contributed equipment / Errors (optional minimal: search + status filter).
  4. **Add-on cards/rows**:
     - Thumbnail/preview (from `Storage.QueryItem.Preview`/`Thumbnail` or manifest fallback icon).
     - Title, author, workshop ID, version, badges: `LOADED`, `NOT LOADED`, `LOCAL`, `NO CONTENT`, `ERROR`, `EXCLUDED`.
     - Toggle `Included` (default ON; toggling off excludes the add-on). Editable in Settings always; in lobby only by host before match start; otherwise disabled.
     - Per-add-on drop-rate multiplier control (slider 0–5× or numeric step 0.1) with current value; only meaningful if add-on has crate-droppable equipment. Editable in Settings and lobby by host; read-only for clients.
     - Equipment summary: "1 weapon · 1 tool"; expandable list rows:
       - icon, name, type, source `DropChance` weight, `DefaultAmmo`, effective weight, computed normalized drop share `%` in the current pool, validation error if any.
     - Map summary: "1 map"; expandable list rows:
       - thumbnail (map `Image`), name, dimensions/world size, `LARGE` badge, validation warnings/errors (`missing image`, `alpha empty`, `too large`, `duplicate id`, etc.).
     - Bot support badge (`BOT ENABLED` if equipment prefab has a `BotEquipmentBehaviour`; `BOT SKIPPED` otherwise with a short explanation).
     - Diagnostics text (missing prefab, missing Weapon component, duplicate name, invalid drop rate, invalid map image, missing manifest, etc.).
  5. **Footer/actions**:
     - `Include all` / `Exclude all` (for loaded/subscribed add-ons), reset multipliers.
     - `Refresh` re-runs Steam query and resource validation.
     - Error state with retry if `Storage.Query` fails.
     - Empty state when no subscribed/loaded add-ons.
- Non-host clients in a lobby: view read-only; toggles/multipliers disabled with "Host only" hint; they see synced state.
- `InventoryDisplay.razor`:
  - Prefer `Equipment.Data.Name` for tooltip; optionally show a small add-on marker/icon or "Add-on: <Title>" line.
  - Make the inventory body scrollable / handle more than 5 rows (currently 5 columns; add vertical scroll and `max-height` styles if needed).
  - Add-on equipment `DefaultAmmo: 0` shows disabled same as built-ins.
- Map picker (`GameRules.razor` Terrain tab) shows built-in maps + included addon maps with previews/`ADDON`/`LARGE` badges; addon map cards are host-selectable in lobby and hidden when their addon is excluded.

### 5.2 Map picker UX details

- Reuse the existing `.texture-map-grid` / `.texture-map-card` layout in `GameRules.razor.scss`; change "Texture" type label to "Maps" and render cards from `MapCatalog.AvailableMaps` (don't hardcode enum).
- Card preview: `<div class="texture-map-thumb" style="background-image: url( @entry.PreviewPath );" />`; add `ADDON` badge when `entry.IsAddon`, keep `LARGE` badge when `entry.IsLarge`.
- Selecting a map on host/local calls `GrubsTerrain.SelectMap(entry)`/config update; non-host clients see selected state from synced `SelectedMapId` and cannot change it.
- If an addon map fails validation, show card disabled + diagnostics tooltip; if it fails load at runtime, show console warning and fall back to built-in default.

### 5.3 UI state / data binding

- `AddonManagerView : Panel` (or `PanelComponent`) matching existing UI code style (`.razor` + `.razor.scss`); a `Settings` tab embeds it in the existing `.scrollable` area, and the lobby overlay reuses it with a close button.
- Pull `AddonManager.Current` snapshots + `Storage.Query` async results; call `StateHasChanged()` after updates; `BuildHash()` combines manager revision, selected filter, loading/error, editing scope (settings vs lobby), and host status.
- Reuse existing components (`ControlInput`, `Switch`, `SliderControl`, `WideStack`, `TallStack` etc. where appropriate) to match Grubs style; the Settings tabs currently have fixed-width buttons, so size the Add-ons tab text to fit ("Add-ons").
- Keep strings in English to match current Grubs UI; localization can be added later (current UI is hardcoded English).

---

## 6. Authoring workflow & sample

### 6.1 Project setup

Add-on author creates an s&box **Addon** project and sets Target Game to `apetavern.grubs` (or edits `.sbproj`):

```json
{
  "Title": "Example Grubs Weapons",
  "Type": "addon",
  "Org": "yourorg",
  "Ident": "grubs_example_weapons",
  "Schema": 1,
  "IncludeSourceFiles": false,
  "Resources": "*",
  "PublishUsedAssetsOnly": false,
  "PackageReferences": [],
  "Metadata": {
    "ParentPackage": "apetavern.grubs",
    "WorkshopTags": [ "Weapons", "Tools", "Maps" ]
  }
}
```

Verified against `ProjectConfig` and `AddonPublishingTests`:
- `Org`/`Ident`/`Type`/`Title`/`Schema` are the core project fields; `HasAssets`/`HasCode`/`CodePath` are not real `ProjectConfig` fields (old/misremembered template fields — do not use).
- `Metadata.ParentPackage` must be the target game ident (`apetavern.grubs`); `WorkshopTags` holds up to 5 chosen tags from the target game's `AddonTypes`.
- Add-on scripts live in `Assets/` as `.csx`; a `Code/` folder is skipped by addon publishing (C#/Razor there is not published).
- After publishing, the Workshop item ID is saved in `.sbproj` Metadata as `WorkshopId`.

Recommended layout:

```
your_addon/
  your_addon.sbproj
  Assets/
    addons/yourorg.cool_weapons/addon.gaddon
    weapons/watermelon/watermelon.geq
    weapons/watermelon/watermelon.prefab
    weapons/watermelon/WatermelonWeapon.csx
    weapons/watermelon/watermelon_projectile.prefab
    maps/your_map/your_map.gmap
    maps/your_map/your_map.png          # RGBA: RGB art + alpha SDF mask
    models/weapons/watermelon/...
    textures/weapons/watermelon/icon.png
    sounds/...
```

### 6.2 `.geq` example

```json
{
  "Name": "Watermelon Launcher",
  "Description": "It's mostly seed.",
  "Icon": "textures/weapons/watermelon/icon.png",
  "Type": "Weapon",
  "EquipmentPrefab": "weapons/watermelon/watermelon.prefab",
  "DefaultAmmo": 0,
  "DropChance": 2.0,
  "Addon": "addons/yourorg.cool_weapons/addon.gaddon",
  "__references": [],
  "__version": 0
}
```

Semantics:
- `DefaultAmmo: 0` → starts disabled in the inventory, granted by weapon crates (same as built-in Banana Bomb/Gibgun).
- `DropChance: 2.0` → relative weight; effective crate share is `2.0 * multiplier / sum(all active weapon weights)`.
- Tool add-ons use `"Type": "Tool"` and go into tool crates.

### 6.3 Prefab example

Clone an existing prefab (e.g., `assets/prefabs/weapons/grenade/grenade.prefab`) as a base and change:

- `Equipment.Data` → `weapons/watermelon/watermelon.geq`
- `Equipment.HoldPose` → existing enum value (e.g., `Throwable` or `Bazooka`)
- `Equipment.Name` → `Watermelon Launcher`
- model/renderer → add-on model; ensure a `muzzle` attachment or bone for weapons.
- `Weapon` / `ProjectileLauncher` properties and projectile prefab → add-on assets.
- optional `.csx` component attached to the same prefab (`__type` is the script class name, exactly matching the class in `WatermelonWeapon.csx`).

### 6.4 `.csx` example pattern

```csharp
// Assets/weapons/watermelon/WatermelonWeapon.csx
public sealed class WatermelonWeapon : Component
{
    [Property] public Grubs.Equipment.Weapons.Weapon Weapon { get; set; }
    [Property] public Grubs.Equipment.Equipment Equipment { get; set; }
    [Property] public GameObject ProjectilePrefab { get; set; }

    protected override void OnStart()
    {
        if ( Weapon.IsValid() )
            Weapon.OnFire = Fire;
    }

    void Fire( int charge )
    {
        if ( !Equipment.IsValid() || !Equipment.Deployed || IsProxy )
            return;

        var projectile = Weapon.SpawnProjectile( Weapon, ProjectilePrefab, charge );
        // custom script-driven behaviour here; use Grubs helpers for damage/terrain
        Weapon.FireFinished();
    }
}
```

Notes for authors:
- `Weapon.OnFire` is a delegate property; setting it replaces the `ProjectileLauncher` hook. If using `ProjectileLauncher`, do not also set `OnFire` unless intended.
- Use `[Sync]`/`[Rpc.Broadcast]`/`[Rpc.Host]` on script components as needed; verify `[Sync]`/RPC support in Phase 0 and document exact limitations (engine tests show it works; docs recommend native base for some cases).
- `IsProxy` avoids running local logic on remote copies; mirror existing Grubs weapon/projectile networking patterns.
- Avoid top-level statements in add-on scripts.
- **Bot logic:** attach a second `.csx` script deriving from `Grubs.Bots.Addons.BotEquipmentBehaviour` (or derive in the same script if only one component is needed). Override `SolveBotAttack` to return a valid `AimSolution`, and optionally `TryTickBotAim`/`TryTickBotFire` for custom input execution. Without this component, bots skip the equipment entirely. Full example goes in `AUTHORING.md` and the sample add-on.

```csharp
// Assets/weapons/watermelon/WatermelonBot.csx
public sealed class WatermelonBot : Grubs.Bots.Addons.BotEquipmentBehaviour
{
    [Property] public Grubs.Equipment.Equipment Equipment { get; set; }
    [Property] public Grubs.Equipment.Weapons.Weapon Weapon { get; set; }

    public override Grubs.Bots.Combat.AimSolution SolveBotAttack(
        Grubs.Bots.Addons.BotWeaponSolveContext ctx )
    {
        // Author estimates an arc/straight shot and damage; reuse Grubs.Bots.Combat.BotBallistics helpers as needed.
        // Return Valid = false to decline this candidate.
        return default;
    }

    public override bool TryTickBotFire( Grubs.Bots.Addons.BotWeaponRuntimeContext ctx )
    {
        // Example: drive bot input through ctx.SetFireDown/PulseFireOption/SetMousePosition.
        // Set ctx.FiringComplete = true when the shot resolves; return true if handled.
        return false;
    }
}
```

### 6.5 Map add-on example & image-authoring guidelines

Map-only add-on setup:

```
your_map_addon/
  your_map_addon.sbproj            # Type: addon, ParentPackage: apetavern.grubs
  Assets/
    addons/yourorg.your_map/addon.gaddon
    maps/your_map/your_map.gmap
    maps/your_map/your_map.png     # RGBA: RGB = painted terrain, Alpha = solid mask
```

`.gmap` example:

```json
{
  "Id": "yourorg.your_map.your_map",
  "Name": "Your Map",
  "Description": "A short description for the lobby map card.",
  "Addon": "addons/yourorg.your_map/addon.gaddon",
  "Image": "maps/your_map/your_map.png",
  "IsLarge": false,
  "__references": [],
  "__version": 0
}
```

PNG authoring instructions (to include in `AUTHORING.md`):

1. Create an RGBA PNG, e.g. 1024×512 or 2048×1024 (1px = 2 world units). Keep height ≤ width; larger than 4096×2048 is rejected; >2048×1024 warns because of memory/time.
2. Paint the **alpha** silhouette: fully opaque = solid destructible terrain; fully transparent = air/sky. Leave transparent space above/around the playable area. Soft alpha edges create rounded/sloped SDF edges (10px gradient); hard edges create sharp cliffs. Avoid tiny 1–2px platforms/details because the SDF grid is coarse (Medium = 16 samples per 256 units).
3. Paint the **RGB** appearance in the same opaque area (or anywhere; transparent pixels are not rendered as terrain). The image is projected in world space onto the front/back terrain faces, so it stays aligned when craters are destroyed; keep the interesting art inside the opaque area. Cut faces exposed by explosions use tiling soil/sand material.
4. Coordinate orientation: image left = world `-X`, image right = `+X`, image top = high `+Z`, image bottom = map base near `z = -64` (exact origin documented from Phase 0; include a small coordinate diagram). No separate `_back` or preview PNG is needed; `Image` is also the map card thumbnail.
5. Placement: keep the spawnable ground connected and above water; test with normal bots, sudden death lowering, girder/teleporter placement, and destruction. Maps with sparse islands/caverns may cause poor bot nav/spawns even if valid.
6. Put the PNG and `.gmap` in the addon's `Assets/`; reference the image by resource path. Do not use external URLs. Preserve alpha in s&box texture import (verify `GetPixels`/`TextureSdf` alpha sampling in Phase 0).
7. Test locally via unlisted Workshop publish/subscribe support; for multiplayer testing clients need the same addon (engine Workshop requirement handles subscribed published addons).

### 6.6 Publishing & linking

- Publish the add-on project to the Workshop for `apetavern.grubs` (Unlisted for testing is fine). Publishing uploads **one Workshop item per addon project** containing all published `Assets/` (prefabs, resources, PNGs, `.csx`, compiled files) plus `metadata.json` with `TypeName: "addon"` and `Meta.ParentPackage: "apetavern.grubs"`.
- The publisher automatically tags the item `addon` and `target_ident:apetavern.grubs` (plus `target:<workshopId>` for Workshop-installed games), and adds up to 5 picked `WorkshopTags` from Grubs's `AddonTypes`. Choose `Weapons`/`Tools`/`Maps` as applicable — one addon can carry multiple type tags and appears under each filter, but it is still one addon/Workshop item.
- Subscribe to it; on the next host the engine loads it automatically (or disable/re-enable in the s&box Add-ons page).
- Copy the Workshop item ID into `addon.gaddon` → `WorkshopId`, then update the add-on. This lets the in-game manager match the subscribed item to its loaded manifest.
- Grubs `.sbproj` metadata should declare:
  ```json
  "Metadata": {
    "AddonTypes": [ "Weapons", "Tools", "Maps" ],
    "AllowAddons": true
  }
  ```
  so the Add-ons browser offers those type tags, the publish modal lets addon authors choose them, and the engine metadata exposes them.
- Want separate addon toggles for weapons vs maps? Publish them as **separate addon projects** (separate Workshop items/manifests). Putting both in one addon project means the in-game manager includes/excludes the whole item together. Do not use `AssetPackPublisher` (asset packs install into a project's Assets and are not game addons).

### 6.7 Reference sample in repo

Add `samples/addons/example_garden_party/` (single mixed add-on):

- Minimal manifest, one scripted weapon with bot support (`Potato Gun`), one scripted tool without bot support (`Leaf Blower`), plus a small example map **`Garden Bed`** (`garden_bed.png` RGBA + `garden_bed.gmap`, e.g. 1024×512 simple hand-drawn ground outline with a colorful soil/grass image and transparent sky).
- The map demonstrates the single-PNG alpha SDF + image-rendered terrain path, local map selection, `ADDON` badge, exclusion fallback, and synced multiplayer rendering.
- README/authoring guide documenting every step, testing, image rules, and exact droprate/ammo behavior.
- Simple art: reuse built-in/shared simple models where possible or include tiny primitive assets; avoid heavy models. Ensure sample's compiled `_c`/`obj` artifacts are ignored and not committed; do not add sample to `grubs.sln` or game compile.

---

## 7. File-by-file change plan

### New C# files

| File | Purpose |
|---|---|
| `code/Addons/GrubsAddonResource.cs` | `.gaddon` manifest `GameResource`. |
| `code/Addons/GrubsMapResource.cs` | `.gmap` map resource (`Image` PNG + manifest link + metadata). |
| `code/Addons/AddonCatalog.cs` | Discover/validate manifests + add-on equipment + add-on maps; diagnostics; identity/Workshop matching. |
| `code/Addons/AddonSettings.cs` | User-persisted settings model (`Game.Cookies` key `gr_addons`): Included (default true) + DropMultiplier. |
| `code/Addons/AddonManager.cs` | Host-authoritative session config, Steam subscription query, sync, mutators, concommands, events. |
| `code/Addons/AddonAPI.cs` | Public helper facade for add-on scripts. |
| `code/Equipment/EquipmentCatalog.cs` | Effective built-in + included add-on equipment/prefab catalog and prefab resolution. |
| `code/Terrain/MapCatalog.cs` | Built-in + included add-on map catalog, IDs, previews, validation, fallback, render mode. |
| `code/Terrain/GrubsTerrain.Renderer.cs` | Map texture loading, map UV/params, per-chunk renderer attributes for image-rendered maps. |
| `code/Bots/Addons/BotEquipmentBehaviour.cs` | Script-visible bot contract (`BotWeaponSolveContext`, `BotWeaponRuntimeContext`, `SolveBotAttack`, `TryTickBotAim`, `TryTickBotFire`). |
| `code/UI/Addons/AddonManagerView.razor` | Reusable Add-ons management view for Settings tab + lobby overlay. |
| `code/UI/Addons/AddonManagerView.razor.scss` | Styles matching Grubs Settings/lobby UI. |
| `docs/addons/AUTHORING.md` | Add-on author guide. |
| `samples/addons/example_garden_party/...` | Reference mixed add-on (weapon, tool, map + docs). |
| `assets/shaders/gr_map_terrain.shader` | World-projected map image terrain shader (with scorch overlay). |
| `assets/materials/environment/map_terrain.vmat` | Material using `gr_map_terrain.shader` for addon map faces. |
| `assets/materials/sdf/map.sdflayer` | Built-in SDF layer used by addon maps (map material front/back, dirt cut face, scorch ref). |

### Modified C# / asset files

| File | Change |
|---|---|
| `code/Equipment/EquipmentResource.cs` | Add `Addon` manifest reference; document `DropChance`/`DefaultAmmo`; validation/UI metadata. |
| `code/GrubsConfig.cs` | Add `WorldMapId` ConVar (`terrain_map_id`); preserve legacy `TerrainTexture` fallback. |
| `code/Terrain/Terrain.cs` | Sync `SelectedMapId`; resolve `MapCatalog` entries; image-map SDF creation (`TextureSdf` alpha/invert); fallback on load error. |
| `code/Terrain/Terrain.Texture.cs` | Route legacy built-in paths through `MapCatalog`; add addon image-map load/SDF build path (or move to new partial). |
| `code/Libraries/LibSdf/SdfWorld.cs`, `SdfChunk.cs` | Add generic renderer-created/updated callback hook so Grubs can set `MapTexture`/`MapParams` attributes per chunk. |
| `code/Terrain/Terrain.Generate.cs` / `Terrain.Materials.cs` | Expose map layer + map material/fallback; ensure map layer participates in destruction/scorch paths. |
| `code/UI/Components/GameRules.razor` (+ `.scss`) | Map grid from `MapCatalog`; `ADDON`/`LARGE` badges, previews, host-only selection, "Maps" label; map hash includes ID. |
| `code/UI/GameLanding/TerrainPreview.razor` | Preview/refresh support for addon maps and synced selected map. |
| `code/UI/GameLanding/GameLanding.razor` | Preserve addon map when suggesting larger terrain; host-only map selection/summary updates. |
| `code/Systems/Pawn/Inventory.cs` | Spawn base + enabled add-on equipment; `InitializeWeapons` accepts session config; graceful per-item failure; add-on sort; skip missing prefab. |
| `code/Drops/CrateDrops.cs` | Replace static unchecked tables with `EquipmentCatalog`-driven rebuildable weighted tables, multipliers, empty-pool guards, add-on metadata in `gr_show_droprates`. |
| `code/Drops/Crate.cs` | Use rolled `EquipmentResource`, match by reference/path, handle empty/missing inventory gracefully. |
| `code/Systems/GameMode/FreeForAll.cs` | Finalize add-on config before round start; pass session config to `InitializeWeapons`; rebuild drop tables; ensure host/client sync ordering. |
| `code/Systems/GameMode/BaseGameMode.cs` (if sync fields live there) | Optional host-synced add-on session config / cleanup hooks. |
| `code/Systems/Network/GrubsNetworkManager.cs` | Ensure `AddonManager` exists/initializes; handle player join/host migration sync if needed. |
| `code/Equipment/Gadgets/Projectiles/ExplosiveProjectile.cs` | `ExplosionDamage` public (and any other required script-visible properties). |
| `code/Equipment/Gadgets/Projectiles/PhysicsProjectile.cs` | Make tunables public for script authors. |
| `code/Equipment/Weapons/Weapon.cs` | Expose `OwnerInput`/`IsBotOwner` public read-only; no behavior change. |
| `code/UI/Menu/Settings.razor` (+ `.scss`) | Add **Add-ons** tab; embed `AddonManagerView`; expose refresh/status. |
| `code/UI/GameLanding/GameLanding.razor` (+ `.scss`) | Add host-only Add-ons button + lobby summary; open overlay; lock during active match. |
| `code/UI/GameHud/InventoryDisplay.razor` (+ `.scss`) | Prefer `Data.Name`; display add-on source; scroll/layout for larger inventory. |
| `code/Bots/Combat/BotTactics.cs` | For add-on equipment, find `BotEquipmentBehaviour`; skip equipment with none; call `SolveBotAttack` for candidates. |
| `code/Bots/BotBrain.cs` | Cache plan's `BotEquipmentBehaviour`; call `TryTickBotAim`/`TryTickBotFire` hooks; set cursor for simple add-on cursor plans; safety timeouts. |
| `code/Bots/Addons/BotEquipmentBehaviour.cs` | New script-visible bot contract (`BotWeaponSolveContext`, `BotWeaponRuntimeContext`, `SolveBotAttack`, `TryTickBotAim`, `TryTickBotFire`). |
| `.sbproj` | Add `"AddonTypes": [ "Weapons", "Tools", "Maps" ]` and explicitly `"AllowAddons": true` in `Metadata` (and publish config if required). |
| `README.md` / docs | Short pointer to add-on docs/sample; optional. |

### Scene wiring

- Add `Grubs.Systems.Addons.AddonManager` component to `assets/scenes/beach.scene` (and `net_test.scene` if used) on the existing root/scene object, or auto-create it from `GrubsNetworkManager.OnStart` if absent (prefer explicit scene component for predictable `[Sync]`/lifetime; verify in Phase 0).
- No changes needed to `main_menu.scene` unless showing add-on info in main menu (not required).

---

## 8. Implementation phases

### Phase 0 — Feasibility spike (must pass before full build)

1. Create a minimal local add-on project targeting `apetavern.grubs` with:
   - `addon.gaddon` manifest,
   - `example.geq` with `Addon` reference + `DropChance`,
   - prefab cloning a built-in with `Equipment`/`Weapon`/`ProjectileLauncher`,
   - a `.csx` component referencing `Grubs.Equipment.Equipment`, `Grubs.Equipment.Weapons.Weapon`, `Weapon.OnFire`/`SpawnProjectile`,
   - optionally a `[Sync]` property / `[Rpc.Broadcast]` method,
   - a `.gmap` map resource + small RGBA PNG (alpha silhouette + colored terrain) under `Assets/maps/...`.
2. Verify:
   - engine loads the add-on (unlisted publish/subscribe or local test path) and compiles the `.csx` against Grubs types,
   - `ResourceLibrary.GetAll<GrubsAddonResource>()`, `<EquipmentResource>()`, and `<GrubsMapResource>()` include the add-on's resources in game runtime,
   - `GameResource.IsRemote` / manifest discovery works for built-in vs add-on resources,
   - `Storage.Query` in game returns subscribed Grubs add-ons with metadata/title/thumbnail,
   - `Game.Cookies` persists,
   - `SceneUtility.GetPrefabScene(resource.EquipmentPrefab).Clone()` works for add-on prefabs,
   - `[Sync]`/RPC in `.csx` works; if not, add a small compiled base component in Grubs and document,
   - **map spike:** `Texture.LoadAsync(addonPath)` loads an addon RGBA PNG with intact alpha; `TextureSdf(..., channel: ColorChannel.A, invert: true)` builds the expected SDF shape and serializes/rebuilds on clients; custom map shader/material renders the image across chunk meshes with world-projected UV; per-chunk `MapTexture`/`MapParams` renderer attributes update/rebuild correctly; `SdfWorld` network sync works with built-in `map.sdflayer` resource ID and addon texture path; client receives addon via Workshop requirement.
3. Record results; if a blocker exists (e.g., target-game scripts cannot reference Grubs types, add-on resources aren't visible to `ResourceLibrary.GetAll`, alpha texture sampling is altered by import, or renderer attribute hooks can't be applied), stop and propose engine-side fix rather than building around it.

### Phase 1 — Data model and validation

- Add `GrubsAddonResource`, `GrubsMapResource`, `EquipmentResource.Addon`, `AddonCatalog`, `MapCatalog`, `AddonSettings`.
- Add validation/diagnostics model (equipment, maps, alpha/dimensions) and tests via concommands/logging.
- Add `"AddonTypes"`/`"AllowAddons"` to `.sbproj`.
- No behavior change to existing game with zero add-ons; built-in maps keep legacy path.

### Phase 2 — Runtime equipment, crates, and bot extension

- Add `EquipmentCatalog`.
- Refactor `Inventory.InitializeWeapons` for add-on prefabs and session config.
- Rewrite `CrateDrops` and `Crate`; update `gr_show_droprates`.
- Expose needed public API (`AddonAPI`, `ExplosiveProjectile`, `PhysicsProjectile`, `Weapon`, UI name fixes).
- Add `BotEquipmentBehaviour` contract + `BotTactics`/`BotBrain` integration; built-ins unchanged; add-on equipment without behavior is skipped by bots; add-on with behavior can be planned and executed by bots.
- Update inventory UI.
- Integration test with Phase 0 sample (with bot behaviour) + an add-on without bot behaviour + multiple add-ons.

### Phase 2b — Image-rendered map terrain

- Add `GrubsMapResource`, `MapCatalog`, `GrubsConfig.WorldMapId`, `GrubsTerrain.SelectedMapId`.
- Add `gr_map_terrain.shader`, `map_terrain.vmat`, `map.sdflayer`; extend vendored LibSdf with renderer attribute hook.
- Implement `GrubsTerrain` image-map load/SDF alpha build (`TextureSdf` channel Alpha invert true), world UV `MapParams`, renderer attributes, client sync/fallback; legacy built-in map path unchanged.
- Implement map validation (dimensions/alpha/content) and addon API integration; add host console command `gr_map_select`.
- Verify single-PNG map renders/art aligns through destruction/scorch, collisions and bots work, clients receive addon map.

### Phase 3 — AddonManager session/sync/persistence

- Implement `AddonManager` component; attach scene; user config load/save (`Game.Cookies`) with default included; Steam query; lobby host include/exclude/multiplier mutators; sync JSON; round-start integration; late join/host migration; dedicated server concommands.
- Verify Settings persistence, host vs client sync, `Game.Cookies` defaults (included), and lobby-only locking rules.

### Phase 4 — Add-ons management UI

- Implement reusable `AddonManagerView.razor/.scss`; add **Add-ons** tab to `Settings.razor`; add host-only lobby overlay button in `GameLanding`; default included; client read-only in lobby; warnings, loading/error states, diagnostics, bot badges, equipment/drop breakdown, map list, multiplier controls.
- Update `GameRules.razor` map picker to `MapCatalog` with previews/`ADDON`/`LARGE` badges and host-only selection/sync; update `TerrainPreview`/`GameLanding` for addon maps.
- Polish inventory UI for add-on content and counts.

### Phase 5 — Docs and sample

- Write `docs/addons/AUTHORING.md`; add `samples/addons/example_garden_party/` (weapon, tool, map); update `README.md`; document `.geq` semantics, map `.gmap`/RGBA alpha format/coordinate rules/image authoring, script patterns, bot behaviour, networking, publishing, trust/limitations, and engine menu load-timing.
- Maybe add a small `gr_addons_validate` / diagnostics output for authors.

### Phase 6 — Verification and cleanup

- Run full verification checklist (§10); remove throwaway spike artifacts/scripts, keep sample/docs.
- Confirm zero warnings compile and no dead code/legacy unused fields.

---

## 9. Decisions (resolved with user)

1. **Engine-level enabled state:** Grubs-level only. Add-ons are managed via a user-facing Add-ons menu in **Settings** where users exclude subscribed add-ons (included by default). No engine/`Sandbox.Menu` changes. Gameplay filtering and drop tables respect exclusions; script unload still requires s&box Add-ons menu before hosting and must be explained in UI/docs.
2. **Default inclusion:** All add-ons are included by default; users can toggle them off in the Add-ons manager.
3. **Drop-rate control:** Per-add-on multiplier (0–5×) + author-defined `DropChance` relative weight in `.geq`. No per-equipment host override.
4. **Editing window:** Lobby-only editing for match-specific changes (host only, before match starts); Settings tab edits persist user defaults. Active match UI is locked/read-only.
5. **Bots:** Add-ons may implement bot logic via `BotEquipmentBehaviour` (base class + solve/aim/fire hooks). If an add-on doesn't implement it, bots skip that equipment entirely and never use it. Authoring docs must cover this fully.
6. **Bot contract fallback:** Phase 0 verifies `.csx` deriving from `BotEquipmentBehaviour`; if that fails on a Grubs type (unlikely given engine native-base tests), the fallback is an interface/duck-typed component registered via `AddonAPI.RegisterBotBehaviour`, decided in Phase 0 rather than changing gameplay design.
7. **Hold poses/custom animation:** v1 requires existing `HoldPose` values; custom grub animation/hold pose is a separate extension.
8. **Dedicated server configuration:** Host prefs in `Game.Cookies` plus console commands; admins control which add-ons load via engine `workshop.json`/`host_workshop_collection`. No separate Grubs server config file unless requested.
9. **Manifest linking:** `WorkshopId` in `addon.gaddon` is the primary matching key; title/metadata fallback + "Local/unlinked" status for pre-publish/local testing.
10. **Map add-ons:** Single RGBA PNG per map; **alpha = SDF solid mask** (opaque solid, transparent air), **RGB = terrain image texture**; maps use a new image-rendered terrain layer/shader (world-projected) rather than tiling materials. No `_back` layer and no separate low-res SDF image in v1; SDF is sampled at layer resolution. Built-in maps keep their legacy two-layer tiling path. Map add-ons are data-only, use the same manifest + Included toggle (default included), appear in the lobby map picker under "Maps" with `ADDON` badges, and map-only add-ons do not expose drop multipliers.

---

## 10. Verification / acceptance checklist

### Regression (no add-ons)

- [ ] Built-in inventory count/order/slots matches current `player_wrapper` behavior.
- [ ] `gr_show_droprates` weapon/tool tables match current relative weights (normalized sum 100%, same entries).
- [ ] Existing built-in weapons and tools still fire, consume ammo, and appear in crates.
- [ ] Bots behave as before with no add-ons; compile has 0 warnings.
- [ ] Add-on without `BotEquipmentBehaviour`: bots never choose it.
- [ ] Add-on with `BotEquipmentBehaviour`: bots consider it, aim/fire via hooks, don't hang on bad script (timeout fallback).

### Add-on content

- [ ] Sample add-on manifest is discovered; appears in Settings → Add-ons with title/status/equipment counts/bot badge.
- [ ] Add-on weapon prefab is spawned into each player inventory when enabled; `DefaultAmmo: -1`, `0`, `>0` behave correctly.
- [ ] Add-on tool appears in tool crate pool/inventory and not weapon pool.
- [ ] Custom `.csx` weapon/tool script loads, fires, spawns networked projectile, applies damage/terrain, and works on host and client.
- [ ] Script `[Sync]`/RPC state replicates correctly; `IsProxy` paths do not double-fire.
- [ ] `EquipmentResource.EquipmentPrefab` clone path works on clients; missing prefab logs warning and does not abort inventory.

### Map add-ons

- [ ] Built-in maps still appear and render exactly as before (legacy two-layer path unchanged).
- [ ] Add-on map `.gmap` loads its PNG; appears in Terrain → Maps with `ADDON` badge and `Image` thumbnail.
- [ ] Host selects addon map in lobby → SDF built from **alpha** (opaque solid/transparent air), RGB projected onto front/back terrain faces, cut faces use soil material, scorch overlay still darkens.
- [ ] Image orientation matches documented mapping (left/right/top/bottom) and stays fixed as chunks rebuild after destruction.
- [ ] Map dimensions set `WorldTextureLength/Height = width*2/height*2`; spawns, bot nav, water/sudden death lowering, girder/teleporter placement work on addon maps.
- [ ] Clients receive synced SDF + `SelectedMapId` and render the same addon map texture via mounted addon; late join works; missing addon texture logs fallback error without crash.
- [ ] Excluding addon hides its maps; if selected map's addon is excluded/unloaded, selection falls back safely to built-in default with warning.
- [ ] Invalid maps (missing file, no alpha, all transparent, all opaque warning, >4096×2048, duplicate id, missing manifest link) show diagnostics and never crash; host falls back on load failure.
- [ ] Map picker is host-only in lobby; non-host clients see synced selection read-only; Settings → Add-ons shows maps count/list and map-only addon has no drop multiplier.
- [ ] `gr_maps_list` / `gr_reload_texture_terrain` / `gr_map_select` behave correctly; map addon works on dedicated server with Workshop collection.

### Droprates

- [ ] `DropChance: 0` excludes from crates; negative/NaN/Infinity rejected/clamped with warning.
- [ ] `DropChance` relative weight and normalized percentage are correct; addon enable/disable adds/removes pool entries.
- [ ] Per-add-on drop multiplier changes effective share; 0 excludes; 5× scales weight; host/client effective tables match.
- [ ] Empty pool/zero sum does not throw; crate pickup handles missing/no drop gracefully.
- [ ] `gr_show_droprates` lists source add-on, weight, multiplier, and percentages summing to 100%.
- [ ] `DefaultAmmo: 0` add-on weapon starts unavailable and crate pickup increments ammo (configured item present in inventory).

### In-game management

- [ ] Settings → Add-ons lists subscribed add-ons, default Included; user toggles one off, persists across restart via `Game.Cookies`, and it is excluded when that user hosts.
- [ ] Lobby host can toggle loaded add-on off/on and set per-add-on drop multiplier before start; equipment disappears/reappears and drop table updates immediately; synced to clients.
- [ ] Non-host clients in lobby see synced state read-only; toggles/multipliers disabled.
- [ ] Subscribed add-on not loaded this session is shown as `Not loaded`; unlinked/local manifest shown; query failure shows retry/empty fallback without losing settings.
- [ ] Active match UI locks changes with clear explanation; no mid-match crash/desync if add-on state changes.
- [ ] Diagnostics show invalid manifest/prefab/component/drop/duplicate/bot-hook cases.
- [ ] Inventory UI scrolls/shows add-on badge/tooltip and handles many add-ons.

### Network / edge cases

- [ ] Host + client with add-on installed via Workshop requirement: clients download/mount add-on, scripts replicate, inventory/drop tables match.
- [ ] Late joiner mid-game receives scripts/resources and synced add-on config; spawned inventory includes enabled add-on equipment.
- [ ] Host migration retains add-on config and content; no duplicate/missing inventory.
- [ ] Dedicated server: configured Workshop add-ons load; `gr_addons_list` / `gr_addons_disable` / drop multipliers work headless; no UI dependency.
- [ ] Add-on disabled in Grubs but engine-loaded: its prefabs are never spawned/crated; UI warning explains script remains loaded until re-host.
- [ ] Duplicate addon Id / WorkshopId / equipment display names: deterministic validation/reporting, no crashes.
- [ ] Add-on `.geq` without manifest: ignored with warning, does not pollute built-in drop tables.
- [ ] Missing/broken add-on resources (bad prefab, missing `Equipment`/`Weapon`, invalid hold pose): diagnostics shown; game still runs.

### Code quality / cleanup

- [ ] No new compiler warnings; `sbox-cli`/editor compile clean.
- [ ] Temporary test/spike files removed; sample add-on/doc kept intentionally.
- [ ] No engine-source changes unless Option B approved.

---

## 11. Reference links / research notes

- s&box docs: [Addon Project](https://sbox.game/dev/doc/getting-started/project-types/addon-project), [Script Files](https://sbox.game/dev/doc/code/scripting/script-files), [Scripting](https://sbox.game/dev/doc/code/scripting), [Networking](https://sbox.game/dev/doc/networking), [Update 26.07.08 — targeted addons](https://sbox.game/news/update-26-07-08), [Making Waves — workshop addons & scripting](https://sbox.game/news/making-waves).
- Engine source (local install + GitHub `Facepunch/sbox-public`):
  - `engine/Sandbox.GameInstance/GameInstance.cs` (load enabled add-ons before scene)
  - `engine/Sandbox.Engine/Services/Workshop/WorkshopAddons.cs` (enabled query/cookie)
  - `engine/Sandbox.Engine/Services/Workshop/WorkshopItems.cs` (mount, script/resource loading, client sync)
  - `engine/Sandbox.Engine/Services/Workshop/WorkshopServerItems.cs` (dedicated server Workshop config)
  - `engine/Sandbox.Menu/MenuUtility.Addons.cs` (menu-side enable/disable API)
  - `game/addons/menu/Code/Platform/AddonsPage.razor`, `AddonCard.razor`, `AddonPresets.cs` (existing engine UX)
  - `engine/Sandbox.Engine/Systems/Scripting/ScriptNetworkWrappers.cs` (script `[Sync]`/RPC support)
  - `engine/Sandbox.Engine/Resources/GameResource.cs` (`IsRemote`/internal `Package`)
  - `engine/Sandbox.Engine/Services/Packages/Package.Info.cs` (`AllowAddons`, `AddonTypes`)
  - `templates/sandbox.addon/$ident.sbproj`, `templates/sandbox.addon/Assets/entity/PetMelon.csx` (targeted addon example)
  - Add-on project/publishing model: `engine/Sandbox.Projects/ProjectConfig.cs`, `engine/Sandbox.Tools/Utility/ProjectPublisher/ProjectPublisher.cs`, `ProjectPublisher.Workshop.cs`, `AssetPackPublisher.cs`, `AssetPackContent.cs`, `engine/Tests/Sandbox.Test.Unit/Publishing/AddonPublishingTests.cs`, `engine/Sandbox.Engine/Services/Workshop/WorkshopAddons.cs`, `engine/Sandbox.Engine/Game/Avatar/WorkshopItemMetaData.cs`
  - `game/addons/menu/Code/Platform/PlatformMenu.cs` (`AddonTypes` filter), `WorkshopPublishModal.razor.cs`
  - `game/addons/sandbox/Code/Game/Entity/ScriptedEntity.cs` + `Code/Spawner/EntitySpawner.cs` (`.sent` prefab/script resource pattern)
- Grubs source references:
  - `code/Equipment/EquipmentResource.cs`, `code/Equipment/Equipment.cs`, `code/Equipment/Weapons/Weapon.cs`, `code/Equipment/Weapons/ProjectileLauncher.cs`
  - `code/Drops/CrateDrops.cs`, `code/Drops/Crate.cs`, `code/Drops/CrateUtility.cs`
  - `code/Systems/Pawn/Inventory.cs`, `code/Systems/Pawn/Player.cs`
  - `code/Systems/GameMode/BaseGameMode.cs`, `code/Systems/GameMode/FreeForAll.cs`
  - `assets/prefabs/player/player_wrapper.prefab`
  - `code/UI/Menu/Settings.razor`, `code/UI/GameLanding/GameLanding.razor`, `code/UI/Components/GameRules.razor`, `code/UI/GameHud/InventoryDisplay.razor`
- `code/Bots/Combat/BotTactics.cs`, `code/Bots/Combat/BotBallistics.cs`, `code/Bots/BotBrain.cs`
  - `engine/Tests/Sandbox.Test.Integration/Scripting/ScriptLoadingTests.AssemblyGroups.cs` (native-base script derivation precedent)
- Map / SDF references:
  - `code/Terrain/Terrain.Texture.cs`, `code/Terrain/Terrain.cs`, `code/Terrain/Terrain.Modifications.cs`, `code/Terrain/Terrain.Materials.cs`
  - `code/GrubsConfig.cs` (`TerrainType`, `TerrainTexture`), `code/Libraries/LibSdf/2D/Sdf2D.cs` (`TextureSdf`, `ColorChannel`), `code/Libraries/LibSdf/SdfWorld.cs`, `code/Libraries/LibSdf/SdfChunk.cs`, `code/Libraries/LibSdf/2D/Sdf2DLayer.cs`, `code/Libraries/LibSdf/2D/Sdf2DMeshWriter.cs`
  - `code/UI/Components/GameRules.razor` (+ `.scss`), `code/UI/GameLanding/TerrainPreview.razor`, `code/UI/GameLanding/GameLanding.razor`
  - `assets/textures/texturelevels/` (built-in foreground/`_back` PNG examples), `assets/materials/sdf/*.sdflayer`, `assets/shaders/gr_foreground*.shader`
