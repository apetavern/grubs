# Grubs Add-on Authoring Guide

This guide documents the v1 community add-on contract for Grubs: custom weapons and tools,
per-add-on crate drop weights and multipliers, an in-game add-on manager, and image-rendered map
add-ons. It is based on the s&box engine source (`S:/sbox-public`) and the Grubs code in this
repository.

A complete, copyable reference project lives in
[`samples/addons/example_garden_party`](../../samples/addons/example_garden_party).

---

## 1. What an add-on can contain

An add-on is a normal s&box project with `"Type": "addon"` that targets Grubs.

- One add-on project = **one Workshop item** = **one add-on entry** in the in-game manager.
  There is no separate manifest resource: identity and display metadata come from the project's
  `.sbproj` `Metadata` (published into the Workshop item's metadata) and the Workshop listing.
- All equipment (`.geq`) and maps (`.gmap`) in that project belong to that add-on and toggle
  together in the in-game manager. For separately toggleable groups, publish separate add-on
  projects / Workshop items. Owned resources are attributed automatically from the mounted
  project/Workshop file path — `.geq`/`.gmap` files do not reference an add-on.
- Add-on logic lives in `.csx` scripts under `Assets/`. Add-on projects **cannot ship compiled
  `Code/` C#** — publishing skips `Code/` folders and the editor points authors at `.csx` files
  (verified in `AddonPublishingTests`). Everything a script needs from Grubs must be a public API
  in the game assembly (`Grubs.*`).
- Supported content types in v1: `.geq` weapons/tools, `.gmap` image maps, prefabs, models,
  textures, sounds, particles, `.csx` components.

### Project setup

Create an s&box **Addon** project and set Target Game to `apetavern.grubs`. The project file should
look like:

```json
{
  "Title": "Example Garden Party",
  "Type": "addon",
  "Org": "yourorg",
  "Ident": "example_garden_party",
  "Schema": 1,
  "IncludeSourceFiles": false,
  "Resources": "*",
  "PublishUsedAssetsOnly": false,
  "PackageReferences": [],
  "Metadata": {
    "ParentPackage": "apetavern.grubs",
    "Description": "Adds cool weapons and a map.",
    "Version": "1.0.0",
    "EnabledByDefault": true,
    "StartupScene": "scenes/addon_test.scene",
    "WorkshopTags": [ "Weapons", "Tools", "Maps" ]
  }
}
```

`Metadata.StartupScene` is optional but recommended: it is the scene the editor opens (and Play
runs) automatically. See **Playtesting before uploading** below. `Metadata.Description`,
`Metadata.Version`, `Metadata.EnabledByDefault` and `Metadata.WorkshopTags` are read when running
the local project in the editor; `Metadata.WorkshopId` is written automatically by the publisher
after upload. Note that s&box's publisher currently exports only `Metadata.ParentPackage` into a
published Workshop item's metadata, so `Version` and `EnabledByDefault` are local-only today
(published items display no version and default to included).

Verified `ProjectConfig` fields are `Title`, `Type`, `Org`, `OrgTitle`, `Ident`, `Schema`,
`IncludeSourceFiles`, `Resources`, `PublishUsedAssetsOnly`, `PackageReferences`, `EditorReferences`,
`Mounts`, `IsStandaloneOnly`, `AI`, `Metadata`. `HasAssets`/`HasCode`/`CodePath` are not
`ProjectConfig` fields. `Metadata.ParentPackage` must be the target game ident `apetavern.grubs`.
`WorkshopTags` picks up to five tags from the target game's `AddonTypes` (Grubs declares `Weapons`,
`Tools`, `Maps`). Publishing one add-on project produces one Workshop item tagged `addon` and
`target_ident:apetavern.grubs`; extra tags let the engine Add-ons browser filter it.

### Playtesting before uploading

The sample ships a complete, ready-to-play test scene at
`samples/addons/example_garden_party/Assets/scenes/addon_test.scene`. It is a copy of Grubs' main
`beach.scene` (network manager with `AddonManager`, terrain, lobby UI, game modes), so it works on
its own.

**To test your add-on locally:**

1. In your add-on project, copy `Assets/scenes/addon_test.scene` (and its `.meta`) from the sample
   project into your project's `Assets/scenes/` — or simply open the sample project itself.
2. Optionally set `"Metadata": { "StartupScene": "scenes/addon_test.scene" }` in your `.sbproj` so
   the editor opens the scene automatically. Otherwise just open `Assets/scenes/addon_test.scene`
   in the editor.
3. Press **Play**. Grubs' lobby loads, your local add-on project shows as included in
   **Lobby → Add-ons**, and your maps/weapons/tools are live without publishing.

The add-on project's parent package (`apetavern.grubs`) is mounted read-only and your project's
`Assets/` are mounted on top, so you do not need to copy Grubs code or assets. `AddonCatalog`
automatically detects the open add-on project and includes it as a local add-on
(`project:<Org>.<Ident>`, or `workshop:<WorkshopId>` once `Metadata.WorkshopId` is set).

If a Grubs build includes the editor tool, **Grubs → Open Add-on Test Scene** /
**Grubs → Play Add-on Test Scene** also opens and plays this scene.

Note: a test scene copied into your project's `Assets/` is uploaded with the add-on unless you
remove or exclude it before publishing.

**Testing maps:** the test scene's map defaults to the host's saved selection
(`AddonSettings`/session), so open **Terrain → Maps** in the lobby, pick your add-on map (it
carries the `ADDON` badge), then start. For a sandbox weapons test, add bots via **ADD BOT** and
start; bots plan with any add-on weapon that has a `BotEquipmentBehaviour` and skip those without
one. `gr_show_droprates` lists add-on entries with their weight/multiplier/share.

**Loop:** keep the add-on project open, edit a `.geq`/`.prefab`/`.gmap`/`.csx`, wait for the asset
or script recompile (the host editor logs script compile results in the console), and press Play
again. `AddonManager.OnStart` invalidates `EquipmentCatalog` so newly added or edited equipment
resources are picked up at each play start.

### Recommended layout

```
your_addon/
  your_addon.sbproj
  Assets/
    weapons/<weapon>/<weapon>.geq
    weapons/<weapon>/<weapon>.prefab
    weapons/<weapon>/<weapon>_projectile.prefab
    weapons/<weapon>/<WeaponScript>.csx
    weapons/<weapon>/<WeaponBot>.csx
    tools/<tool>/<tool>.geq
    tools/<tool>/<tool>.prefab
    tools/<tool>/<ToolScript>.csx
    maps/<map>/<map>.gmap
    maps/<map>/<map>.png          # RGBA: RGB art + alpha SDF mask
    scenes/addon_test.scene       # copy of the sample's ready-to-play test scene (see above)
```

All resource references inside `.geq`, `.gmap`, and prefabs are paths relative to the
add-on's `Assets/` folder (for example `"weapons/potato_gun/potato_gun.prefab"`). The add-on that
owns a resource is determined from its mounted file path (the open project's `Assets/` folder or
the Workshop item folder), not from a field inside the resource.

---

## 2. Add-on identity and metadata: `.sbproj`

There is no separate manifest file (no `.gaddon`). Grubs identifies an add-on by its s&box project
/ Workshop item and reads metadata from the project's `.sbproj` (`Metadata`) — which s&box
publishes into the Workshop item's metadata — and from the Steam Workshop query for subscribed
items.

- **Local add-on project:** detected when the open project has `"Type": "addon"` and
  `Metadata.ParentPackage` is `apetavern.grubs` (or the game's own ident).
- **Subscribed Workshop item:** detected from the mounted Workshop folder
  (`.../workshop/content/<appId>/<itemId>/`) and paired with the Workshop query (`Storage.Query`).
- **Config key:** `project:<Org>.<Ident>` before the first publish, then `workshop:<WorkshopId>`
  once `Metadata.WorkshopId` is set. Publishing writes `Metadata.WorkshopId` back into the
  `.sbproj` automatically (`Project.Config.SetMeta("WorkshopId", itemId)`), so don't set it by hand.
  The key is what include/exclude config and drop multipliers use.
- **Single row:** while an add-on project is open in the editor and has already been published, its
  local project view is merged with the matching subscribed Workshop item so it appears once.

`Metadata` fields used by Grubs:

| Field | Rules |
|---|---|
| `ParentPackage` | Required. Must be `apetavern.grubs` (the game ident). |
| `WorkshopId` | Written automatically by the s&box publisher after upload. Leave unset until published. |
| `Description` (or `Summary`) | Optional display text in the in-game manager; falls back to the Workshop description. |
| `Version` | Optional version string for local editor runs (defaults to `"1.0.0"`). Not currently exported into Workshop item metadata by s&box's publisher. |
| `EnabledByDefault` | Default inclusion when the host has no saved preference in local editor runs (defaults to `true`). Not currently exported into Workshop item metadata by s&box's publisher. |
| `WorkshopTags` | Up to five category tags from Grubs's `AddonTypes` (`Weapons`, `Tools`, `Maps`). |
| `StartupScene` | Optional scene opened/played by the editor for local testing. |
| `Title` (top-level), `OrgTitle`/`Org` | Display title and author; title falls back to `Org.Ident`. |

Rules enforced by `AddonCatalog`:

- Equipment and map resources that are not part of the built-in inventory are attributed to the
  add-on owning the file path (the configured local project's `Assets/` folder, or the mounted
  Workshop item folder). A resource that cannot be attributed to any installed add-on is ignored
  with a warning; it cannot silently become always-on built-in content.
- An add-on with no equipment and no maps is valid (`NO CONTENT` badge). Map-only add-ons are valid.
- Built-in equipment is identified from the built-in inventory prefab (`player_wrapper.prefab`).

Data-loading caveats (same as any s&box resource): a `.geq`/`.gmap` is ignored if its resource
type is invalid or its required fields are missing; map ids must be unique and must not use the
reserved `builtin:` prefix.

---

## 3. Equipment: `.geq` and prefabs

### 3.1 `.geq` fields

```json
{
  "Name": "Potato Gun",
  "Description": "Lobs a high-explosive potato.",
  "Icon": "models/weapons/grenade/grenade.vmdl_c.png",
  "Type": "Weapon",
  "EquipmentPrefab": "weapons/potato_gun/potato_gun.prefab",
  "HideHatWhenDeployed": false,
  "DefaultAmmo": 0,
  "DropChance": 2.0,
  "__references": [],
  "__version": 0
}
```

- There is no `Addon` field: equipment is assigned to the add-on that owns its `.geq` file
  (local project `Assets/` or the mounted Workshop item folder). Built-in equipment is identified
  by the built-in inventory prefab.
- `Type` — `Weapon` (weapon crate pool) or `Tool` (tool crate pool).
- `EquipmentPrefab` — **required for add-on equipment**. Must be a prefab with the components below.
- `DefaultAmmo` — `-1` unlimited; `0` starts unavailable in the inventory and a crate pickup grants
  ammo (`IncrementAmmo`); `>0` starting ammo. Values `< -1` are invalid and the entry is skipped.
  Add-on equipment is always spawned into each player's inventory (disabled when `DefaultAmmo` is 0)
  so crate pickups work.
- `DropChance` — **relative weight** for its crate pool (weapon or tool). `0` never drops from
  crates. The actual share is:

  `share = DropChance * add-on DropMultiplier / sum(DropChance * multiplier over enabled entries in that pool)`

  Negative, NaN, or infinite values are invalid and treated as `0` with a warning. Built-in
  equipment keeps multiplier `1.0`, so with no add-ons enabled the drop tables are unchanged.
- `Name` is display-only; **internal matching uses the resource reference/path**, not the name.
  Duplicate display names across enabled equipment produce a warning.
- `Icon` is shown in the inventory, the crate pickup popup, and the manager.

### 3.2 Prefab contract

A custom equipment prefab must contain, on its root object:

- `Grubs.Equipment.Equipment`
  - `Data` → this `.geq` resource (must match; mismatch is an error)
  - `Name` → should match `Data.Name` (mismatch warns; UI uses `Data.Name`)
  - `Model` → `SkinnedModelRenderer` on the prefab
  - `HoldPose` → one of the existing enum values: `None`, `Bazooka`, `Shotgun`, `Uzi`,
    `Throwable`, `Rifle`, `Swing`, `Droppable`, `Holdable`, `Minigun`, `Revolver`, `Knuckles`
  - `Icon` → texture path
- `Grubs.Equipment.Weapons.Weapon` or a subclass — `Grubs.Equipment.Tools.Tool` for `Type: Tool`
  (or another `Weapon` subclass). Equipment without a `Weapon` component is invalid and skipped.
- Optional `Grubs.Equipment.Weapons.ProjectileLauncher` for data-only projectile weapons, or a
  `.csx` script component for custom behaviour.

Weapons should expose a `muzzle` attachment/bone on the model; otherwise Grubs falls back to the
grub's eye position for firing and bot aiming. The existing `HoldPose` values can be reused; custom
grub animation graphs/hold poses are out of scope for v1.

Reusable compiled weapon behaviours include `HitScanWeapon`, `MeleeWeapon`, `MultiHitMeleeWeapon`,
`TargetingWeapon`, `RemoteDetonateWeapon`, `TorchWeapon`, `SkipTurnWeapon`, `ProjectileLauncher`,
and the projectile components (`Projectile`, `PhysicsProjectile`, `ExplosiveProjectile`,
`HomingProjectile`, `ArcProjectile`, `Shrapnel`, etc.). Script-visible properties that were
previously private are now public:

- `ExplosiveProjectile.ExplosionDamage`
- `PhysicsProjectile.Droppable`, `SetPositionOnStart`, `SetRotationOnStart`, `DirectionRandomizer`,
  `RotateTowardsVelocity`
- `Weapon.OwnerInput`, `Weapon.IsBotOwner`
- `Health.TakeDamage`, `GrubsDamageInfo` factories, `ExplosionHelper.Instance.Explode`,
  `WorldPopupHelper` RPCs, `GrubsTerrain` public `[Rpc.Host]` modification methods
- `Grub.Health`, `Grub.Owner`, `Grub.PlayerController`, `Grub.CharacterController`, `Grub.Animator`,
  `Grub.ActiveEquipment`, `Grub.WorldPosition`
- `Equipment.Grub`, `Equipment.Deployed`, `Equipment.Ammo`, `Equipment.Data`, `Equipment.Model`,
  `Equipment.UseBoneMerge` (set `false` on props/vehicles with their own skeleton so `Deploy()`
  parents them to the grub without bone-merging to `citizenworm.vmdl`)
- `GrubPlayerController.ExternalMovement` (lets a riding/vehicle tool drive `CharacterController`
  directly without standard walk/jump/backflip/gravity overrides, keeps the grub standing still
  with hands visible, forces `grounded = true` so mid-air animations don't play, and preserves
  `incline` for slope alignment) and `GrubPlayerController.SuppressFallDamage` (prevents fall
  damage, hard-fall holstering, and landing velocity damping while active)

**Non-bone-merged `Holster()` → `Deploy()` transform gotcha:** `Equipment.Holster()` re-parents
the equipment root back to `Grub.Owner.GameObject` with `keepWorldPosition: true`, which bakes the
grub's current world offset into the root's `LocalPosition`. On subsequent deploys,
`Equipment.Deploy()` calls `SetParent( grub.GameObject, false )`, preserving that stale local
offset unless it is reset. Current Grubs builds reset `LocalPosition`/`LocalRotation`/`LocalScale`
automatically when `!UseBoneMerge`; if your add-on may run against older Grubs builds, also reset
the root's local transform in your script on deploy (and while deployed). Similarly, if you need
procedural bone caches on a non-bone-merged `SkinnedModelRenderer`, clear and re-cache them on
re-deploy.

### 3.3 `.csx` script patterns

Scripts live under `Assets/` and are plain C# compiled by the engine. They can reference Grubs
public types. Script files are NOT a security sandbox: top-level statements run when the script is
loaded (even if the add-on is excluded in Grubs), so keep logic in component lifecycle methods on
prefabs.

**Pattern A — attach a component to a prefab that already has `Equipment`/`Weapon`:**

```csharp
using Grubs.Addons;

public sealed class PotatoGunWeapon : Component
{
    [Property] public GameObject ProjectilePrefab { get; set; }

    protected override void OnStart()
    {
        var weapon = AddonAPI.GetWeapon( this );
        if ( weapon.IsValid() )
            weapon.OnFire = Fire;
    }

    private void Fire( int charge )
    {
        var eq = AddonAPI.GetEquipment( this );
        var weapon = AddonAPI.GetWeapon( this );
        if ( !eq.IsValid() || !eq.Deployed || !weapon.IsValid() || IsProxy )
            return;

        // FiringType is Charged, so Weapon.OnUpdate calls FireFinished() after OnFire returns.
        AddonAPI.SpawnProjectile( weapon, ProjectilePrefab, charge );
    }
}
```

Setting `Weapon.OnFire` replaces `ProjectileLauncher`'s hook. Return early on `IsProxy` and when
not deployed. For `Instant` and `Cursor` weapons, call `Weapon.FireFinished()` when done so ammo,
turn state and `MaxUses` behave like built-ins; for `Charged` and `Continuous` weapons,
`Weapon.OnUpdate` calls `FireFinished()` automatically after `OnFire` returns (calling it inside
`OnFire` too is now safely deduplicated within the same shot, though unnecessary).

**Pattern B — derive a script component from `Weapon`/`Tool` (or override their virtuals):**
script classes can derive from Grubs compiled classes (`Weapon`/`Tool` are non-sealed; engine tests
cover deriving `.csx` components from native bases). Use this when you need to override
`FireImmediate`, `FireCharged`, or `HandleComplexFiringInput`.

`Weapon` hooks available to scripts: `OnFire` / `OnFireFinished` delegates, virtual
`FireImmediate`/`FireCharged`/`HandleComplexFiringInput`, `FireFinished()`, `SpawnProjectile(...)`,
`GetStartPosition()`, `GetMuzzleTransform()`, `GetMuzzleForward()`, `CurrentCharge`, `TimesUsed`,
`Cooldown`, `MaxUses`, `FiringType`, `OwnerInput`, `IsBotOwner`.

`AddonAPI` (`Grubs.Addons`) provides small helpers:

- `GetEquipment(Component)`, `GetWeapon(Component)`
- `SpawnProjectile(Weapon, GameObject prefab, int charge = 100)`
- `Explode(Component source, Vector3 pos, float radius, float damage, Guid attackerGuid, string attackerName, float force = 128f)`
- `IsHost`, `IsOwner(Component)`, `WarnOnce(string)`, `Info/Warn/Error(string)`

**Networking:** `.csx` components support `[Sync]` properties and `[Rpc.Host]` / `[Rpc.Owner]` /
`[Rpc.Broadcast]` methods (engine generates script networking wrappers; covered by engine tests).
**Important Breen / Script Editor gotcha:** do not write the token `Equipment` in a `using` or
qualified type name (e.g. `using Grubs.Equipment.Weapons;` or `Grubs.Equipment.Equipment`), and do
not use bare `Weapon` as a type name in `.csx` files. Breen's editor analyzer resolves every dotted
identifier token against `TypeLibrary` short names, where `Equipment` collides with
`Source1.L4d2.Equipment` and crashes the in-editor script editor, and bare `Weapon` collides with
mounted game types (`Quake.Weapon` / `Postal2.Weapons.Weapon`). Use `using Grubs.Addons;` with
`var weapon = AddonAPI.GetWeapon( this );` and `var eq = AddonAPI.GetEquipment( this );` instead.

Mirror Grubs conventions: check `IsProxy` for local-only logic, do authoritative damage/terrain
operations on the host, and use Grubs helpers (`ExplosionHelper`, `GrubsTerrain`, `Health`) where
possible. Scripts without networking attributes still run on host and owner as normal components.

---

## 4. Bot support: `BotEquipmentBehaviour`

Bots only plan/equip add-on equipment that has a component derived from
`Grubs.Bots.Addons.BotEquipmentBehaviour` attached to the equipment prefab. **Equipment without it
is skipped by bots entirely** (never planned, never equipped, never fired). Built-in equipment is
unaffected.

```csharp
using System;
using Grubs.Bots.Addons;
using Grubs.Bots.Combat;

public sealed class PotatoGunBot : BotEquipmentBehaviour
{

    public override AimSolution SolveBotAttack( BotWeaponSolveContext ctx )
    {
        if ( ctx.Shooter is null || ctx.PrimaryTarget is null || !ctx.PrimaryTarget.IsValid() )
            return default;

        var from = BotBallistics.GetGrubCenterAt( ctx.Shooter, ctx.StandPosition );
        var to = BotBallistics.GetGrubCenter( ctx.PrimaryTarget );
        var delta = (to - from).WithY( 0f );
        var distance = delta.Length;
        if ( distance < 1f ) return default;

        var facing = delta.x >= 0f ? 1 : -1;
        var elevation = Math.Clamp( 48f - distance * 0.012f, 20f, 60f ) * MathF.PI / 180f;
        var dir = new Vector3( facing * MathF.Cos( elevation ), 0f, MathF.Sin( elevation ) );
        var pitch = BotBallistics.DirectionToControllerPitch( dir, facing );
        var charge = (int)Math.Clamp( 35f + distance * 0.11f, 25f, 100f );

        return new AimSolution(
            Valid: true,
            Facing: facing,
            TargetPitch: pitch,
            TargetCharge: charge,
            CursorTarget: to,
            AirstrikeDirection: Vector3.Zero,
            ImpactPoint: to,
            ExpectedEnemyDamage: 60f,
            ExpectedSelfDamage: 0f,
            ExpectedFriendlyDamage: 0f,
            WaterKillScore: 0f,
            KillsAnyEnemy: false
        );
    }
}
```

Contract (`Grubs.Bots.Addons`):

- `AimSolution` is `readonly record struct` in `Grubs.Bots.Combat`:
  `Valid`, `Facing` (+1/-1), `TargetPitch` (grub controller look pitch in degrees),
  `TargetCharge` (15–100), `CursorTarget` (world position for cursor/complex aiming),
  `AirstrikeDirection`, `ImpactPoint`, `ExpectedEnemyDamage`, `ExpectedSelfDamage`,
  `ExpectedFriendlyDamage`, `WaterKillScore`, `KillsAnyEnemy`.
  Authors should estimate the damage fields; `BotTactics` uses the same scoring as built-ins
  (enemy damage, water kill, kill bonus, self/friendly damage penalties, move/crate/retreat/variety).
- `BotWeaponSolveContext`: `Scene`, `BotPlayer`, `Shooter`, `StandPosition` (candidate firing spot),
  `PrimaryTarget`, `Enemies`, `Friendlies`, `Equipment`, `Weapon`, `Difficulty`
  (`BotDifficultySettings`: `AimAngleJitterDeg`, `ChargeErrorPercent`, `WindAwareness`,
  `AimSpeedDegPerSec`, `ThinkTimeMin/Max`, `UtilityNoise`, `AllowBackflips`, `AllowRetreat`,
  `AllowUtilityTools`), `HasSafeRetreat`, `Wind` (wind force already scaled by difficulty wind
  awareness, matching built-in `BotBallistics`).
- `SolveBotAttack(ctx)` — return `Valid = true` for a candidate; return `default` to decline that
  `(node, target)` pair. Called for each candidate node and prioritized enemy (up to 3), like
  `BotBallistics.SolveWeapon`.
- `TryTickBotAim(BotWeaponRuntimeContext ctx)` — optional per-frame aim hook. Return `true` if you
  handle aim input this frame and set `ctx.AimingComplete = true` when ready to fire; return
  `false` to let `BotBrain` run generic aiming (`Facing`/`TargetPitch`/`TargetCharge`). For simple
  cursor/complex weapons with a non-zero `CursorTarget`, generic aiming/firing sets the bot mouse
  position automatically.
- `TryTickBotFire(BotWeaponRuntimeContext ctx)` — optional per-frame fire hook. Return `true` if you
  handle fire input and set `ctx.FiringComplete = true` when done (or let the weapon's
  `Weapon.FireFinished()` end the turn); return `false` to let generic firing handle
  `FiringType.Instant`, `Charged`, `Continuous`, or `Cursor`/`Complex` with `CursorTarget`.
  `BotWeaponRuntimeContext` exposes `SetMousePosition`, `SetFireDown`, `PulseFireOption`,
  `SetLookInput`, `SetAnalogMove`, `PlayerInput`, `Solution`, `TargetGrub`, `TimeInState`,
  `AimingComplete`, `FiringComplete`.
- Safety timeouts: custom aim hooks time out after ~4 seconds and custom fire hooks/generic add-on
  firing after ~5 seconds; `BotBrain` logs one warning and ends the turn safely, so a buggy script
  cannot hang a bot turn.
- Reusable ballistics helpers in `Grubs.Bots.Combat.BotBallistics`: `GetGrubCenter`,
  `GetGrubCenterAt`, `DirectionToControllerPitch`, `PitchToDirection`, `GetMeleeReach`, plus
  `SolveWeapon` for built-in solve paths. You can also copy the built-in solver patterns from
  `code/Bots/Combat/BotBallistics.cs` if you need custom projectile physics.

Without a `BotEquipmentBehaviour` component, the in-game manager shows `BOT SKIPPED` for the item;
with it, `BOT ENABLED`.

---

## 5. Map add-ons: `.gmap` + one RGBA PNG

### 5.1 Contract

A map add-on is data only: one `GrubsMapResource` (`.gmap`) plus one RGBA PNG. No script is
required, and a mixed add-on can contain weapons/tools plus maps.

```json
{
  "Id": "yourorg.garden_party.garden_bed",
  "Name": "Garden Bed",
  "Description": "A neat little patch of dirt and stone.",
  "Image": "maps/garden_bed/garden_bed.png",
  "IsLarge": false,
  "__references": [],
  "__version": 0
}
```

- `Id` — stable unique id, same character rules as add-on ids (lowercase `[a-z0-9_.-]`, 1–64
  chars), must not start with `builtin`; duplicates across add-on maps are rejected. Recommended
  prefix with your add-on's `Org.Ident`.
- `Name` / `Description` — shown in the lobby map picker (empty name warns and falls back to
  resource name).
- Ownership is automatic from the file path (same as equipment); there is no `Addon` field.
- `Image` — RGBA PNG resource path. The same PNG is used as the map card thumbnail.
- `IsLarge` — when `true`, forces the `LARGE` badge. Maps whose image is wider than 1280 px or
  taller than 640 px are automatically treated as large.

### 5.2 PNG format and world mapping

**One RGBA PNG = silhouette + art:**

- **Alpha = SDF solid mask:** opaque pixels (alpha > 0) are solid destructible terrain;
  transparent pixels (alpha 0) are air/sky. Hard alpha edges make crisp cliffs; soft/anti-aliased
  alpha edges become slopes/rounded edges (the SDF gradient width is 10 px; collision mesh grid is
  coarse — Medium quality = 16 samples per 256 world-unit chunk — so avoid 1–2 px platforms and
  tiny walkways; design readable silhouettes).
- **RGB = terrain art:** projected in world space onto the front/back terrain faces so it stays
  fixed to the map when craters are destroyed/rebuilt. Cut faces exposed by explosions use the
  tiling soil cut material (`materials/environment/dirt_a.vmat`) so craters look like dirt, not
  stretched artwork. Scorch overlays still darken terrain via the scorch layer.
- **Scale/origin:** 1 pixel = 2 world units. `WorldTextureLength = width * 2`,
  `WorldTextureHeight = height * 2`; bottom-left corner at
  `x = -WorldTextureLength / 2`, `z = -64`.
- **Orientation:** image left = world `-X`, image right = world `+X`, image top = high `+Z`,
  image bottom = base `z = -64` (so image top is near `z = height * 2 - 64`). Keep the spawnable
  ground connected and above water; leave transparent space above/around the playable area.
- **Size limits:** rejected if either dimension is `< 2` or image exceeds `4096x2048`; warns if
  larger than recommended `2048x1024` or if height exceeds width. Recommended width 1024–2048 px.
- **Content validation:** fully transparent alpha is a hard error (no terrain); fully opaque alpha
  warns (no air/spawn space); no solid pixels in the lower half warns (grubs may fail to spawn).
- Errors/warnings appear in Settings → Add-ons / lobby Add-ons diagnostics and map cards with
  errors are disabled in the picker. On runtime load failure the host logs an error and falls back
  to the selected built-in legacy map (then generated terrain if that also fails).
- **Built-in maps are unchanged:** the `GrubsConfig.TerrainTexture` enum entries stay as built-in
  map entries (`builtin:grubs`, `builtin:antfarm`, ..., `builtin:skullisland`) using the legacy
  two-layer tiling path (foreground `{enum}.png` + background `{enum}_back.png`). Add-on maps use
  the image-rendered path with `materials/sdf/map.sdflayer`, `materials/environment/map_terrain.vmat`,
  and `shaders/gr_map_terrain.shader`.

### 5.3 PNG authoring checklist

1. Create an RGBA PNG, e.g. 1024×512 or 2048×1024.
2. Paint the alpha silhouette: opaque = solid, transparent = air. Anti-alias edges for slopes.
3. Paint RGB art inside the opaque area (transparent pixels are not rendered as terrain).
4. Place the PNG and `.gmap` under the add-on's `Assets/`; reference `Image` relative to `Assets/`.
   Do not use external URLs.
5. Test with bots, sudden-death lowering, girder/teleporter placement, destruction, and craters.
6. Multiplayer: clients need the add-on installed. Publish (unlisted is fine) and subscribe; the
   engine Workshop requirement makes clients install the same add-on, and the host's synced map
   selection + SDF modifications drive rendering. A client missing the add-on map texture logs an
   error and renders a fallback material without crashing; geometry sync still needs the mounted
   texture.

---

## 6. In-game add-on manager, settings and sync

Two distinct concepts:

1. **Loaded this session** — chosen by the engine at startup from subscribed add-ons that are
   enabled in the s&box Add-ons menu. The engine mounts and compiles add-on scripts before the
   Grubs scene starts; there is no supported way to unload an add-on script inside a running
   session.
2. **Included in Grubs** — host-controlled include/exclude per add-on for gameplay. Excluding an
   add-on removes its equipment, maps and crate entries from Grubs immediately (next inventory
   init/round and map fallback), but if the engine already loaded its scripts those scripts remain
   loaded (avoid top-level script statements for this reason). To stop script loading entirely,
   disable the add-on in the s&box Add-ons menu and re-host, or restrict the dedicated server's
   Workshop collection / `config/workshop.json`.

Where the UI lives:

- **Main menu → Settings → Add-ons**: persistent user manager. Lists subscribed Workshop Grubs
  add-ons and the local add-on project (when one is open), shows
  loaded/not-loaded/local/no-content/error/excluded badges,
  validation diagnostics, equipment stats (type, author weight, ammo, effective drop share,
  `BOT ENABLED`/`BOT SKIPPED`), maps (dimensions, world size, LARGE, diagnostics), include/exclude
  toggle, and per-add-on drop-rate multiplier (0–5×). Edits save to `Game.Cookies` under key
  `gr_addons` and apply when you host or play locally. Published Workshop add-ons default to
  included (local editor runs respect `Metadata.EnabledByDefault: false` because s&box's publisher
  only exports `ParentPackage` into Workshop metadata).
- **Lobby → Add-ons**: opens the same view in lobby scope. Host can include/exclude and change
  multipliers before the match starts; changes apply to the current lobby, persist to the host's
  local preferences, and are synced to clients. Non-host clients see read-only synced state; edits
  are locked once a match is active.
- **Active match**: editing is disabled with a read-only explanation.

Networking and authority:

- Host owns the session config (`AddonManager.SessionConfigJson`, synced `FromHost` on the Network
  Manager object). Clients apply the synced config for inventory construction, drop tables, map
  availability, and read-only UI. Clients never use their own cookies for host match settings.
- `Inventory.InitializeWeapons( string addonSessionJson )` (host-only owner RPC) receives the
  serialized session config to eliminate startup races; clients parse that argument for the
  inventory build and use the same config for drop tables.
- Late joiners receive the synced config/scripts/resources; `InitializeWeapons` passes the current
  config when a player joins mid-game.
- Dedicated servers: host preferences persist in cookies; console commands below let admins
  configure without UI. Control which add-ons load at all via engine `workshop.json` /
  `host_workshop_collection`.

Trust warning: add-on scripts execute with the same privileges as Grubs code; there is no sandbox
or anti-cheat. Only include add-ons you trust.

### Console commands

| Command | Description |
|---|---|
| `gr_addons_list` | List add-on rows: key, title, status, included/excluded, drop multiplier, equipment/map counts, diagnostics. |
| `gr_addons_enable <id\|workshopId>` | Include an add-on (host, lobby only when a session exists; otherwise updates local prefs). |
| `gr_addons_disable <id\|workshopId>` | Exclude an add-on. |
| `gr_addons_dropmult <id\|workshopId> <float>` | Set the per-add-on drop multiplier (clamped 0–5, NaN/Inf rejected). |
| `gr_addons_refresh` | Rebuild catalogs, re-query Steam subscriptions, re-validate map images. |
| `gr_show_droprates` | Print weapon/tool drop tables with source add-on (or `Built-in`), author weight, multiplier, effective weight and normalized share percentage. |
| `gr_maps_list` | Print built-in and add-on map entries with status, badges and diagnostics. |
| `gr_map_select <mapId>` | Host-only map selection for admin/dedicated-server testing (`Init()` rebuilds terrain). |
| `gr_reload_texture_terrain` | Host/editor reload of the currently selected Texture/Maps terrain. |

### Drop table details

`CrateDrops` builds cached tables from the effective enabled equipment catalog:

- Separate weapon and tool pools (`EquipmentResource.Type`).
- Entries with `DropChance <= 0` or invalid (NaN/Inf/negative) are excluded.
- Effective weight = sanitized `DropChance * multiplier` (built-ins always `1.0`; per-add-on
  multiplier from session config).
- Entries with effective weight 0 are excluded; an empty pool returns `null` and a crate pickup
  leaves the crate in place with a warning (no crash).
- Cumulative thresholds are normalized to 1; floating-point overshoot returns the last entry.
- Crate pickup matches inventory equipment by `EquipmentResource` reference/path (not display
  name), increments ammo, and shows the pickup popup with `resource.Icon`. If the matching
  inventory item is missing, a warning is logged and the crate is left in place.
- With zero add-ons enabled, built-in entries and relative probabilities are identical to before.

---

## 7. Publishing and linking

1. Open the add-on project in s&box, set Target Game to `apetavern.grubs` (sets
   `Metadata.ParentPackage`), and choose applicable `WorkshopTags` from Grubs's `AddonTypes`
   (`Weapons`, `Tools`, `Maps`).
2. Publish to Workshop (Unlisted is fine for testing). Publishing uploads one Workshop item
   containing the project's compiled assets and `.csx` scripts plus `metadata.json`
   (`TypeName: "addon"`, `Meta.ParentPackage: "apetavern.grubs"`), automatically tagged `addon`
   and `target_ident:apetavern.grubs`.
3. Subscribe to the published item. The engine loads it at the next host startup (you can
   enable/disable it in the s&box Add-ons menu before hosting).
4. The s&box publisher writes the Workshop item id into `Metadata.WorkshopId` in the project's
   `.sbproj` (`Project.Config.SetMeta("WorkshopId", itemId)`). The open project's view then uses
   the key `workshop:<id>` and merges with the subscribed Workshop query item into a single
   manager row; no manual id syncing or manifest file is needed.
5. For multiplayer testing, clients must be able to install/subscribe to the add-on (unlisted or
   public Workshop item). Local unpublished add-ons require every client to have the same files
   mounted manually.
6. Do not use `AssetPackPublisher`/asset packs for gameplay add-ons: asset packs install assets
   into another project and are not mounted as game add-ons.

---

## 8. Reference sample

[`samples/addons/example_garden_party`](../../samples/addons/example_garden_party) contains:

- `example_garden_party.sbproj` — add-on metadata (`Metadata.ParentPackage`,
  `Description`, `Version`, `StartupScene`, `WorkshopTags`, `WorkshopId`).
- `Assets/weapons/potato_gun/` — `potato_gun.geq` (`DefaultAmmo: 0`, `DropChance: 2.0`),
  `potato_gun.prefab` (Equipment + Weapon + `PotatoGunWeapon` + `PotatoGunBot`),
  `potato_gun_projectile.prefab` (physics/explosive projectile cloned from Grenade, damage 75),
  `PotatoGunWeapon.csx` and `PotatoGunBot.csx`.
- `Assets/tools/leaf_blower/` — `leaf_blower.geq` (`Type: Tool`, `DefaultAmmo: 1`,
  `DropChance: 1.0`), `leaf_blower.prefab` (Equipment + Tool + `LeafBlower`),
  `LeafBlower.csx` (intentionally no `BotEquipmentBehaviour`, so bots skip it).
- `Assets/maps/garden_bed/` — `garden_bed.gmap` + `garden_bed.png` (1024×512 RGBA: transparent
  sky, opaque rolling grass/soil terrain with soft alpha edge, flowers in RGB).
- `Assets/models/equipment/leafblower/` and `Assets/models/traps/potato_cannon/` — source FBX,
  `.vmdl`, `.vmat` and texture assets for the sample equipment.
- `Assets/scenes/addon_test.scene` — copy of Grubs' main scene, wired as
  `Metadata.StartupScene` so pressing Play in the sample project immediately runs Grubs with the
  local add-on included.
- `README.md` — quick summary and test checklist.

The sample is not part of the Grubs game build and is not referenced by `grubs.slnx`.

---

## 9. Author verification checklist

- [ ] `.sbproj` has `"Type": "addon"`, `Metadata.ParentPackage = "apetavern.grubs"`, and the
  desired `Title`, `Org`, `Ident`, `WorkshopTags` and optional `Description` (plus optional
  `Version`/`EnabledByDefault` for local editor runs — not currently exported to Workshop metadata).
- [ ] Add-on weapon/tool prefabs have `Equipment` (Data points back to the `.geq`), a
  `Weapon`/`Tool` component, a model renderer, and valid `HoldPose`.
- [ ] `.csx` scripts avoid top-level statements; networking checks `IsProxy`, sync attributes/RPCs
  used where needed.
- [ ] Bot-enabled equipment has a `BotEquipmentBehaviour` subclass on the prefab; equipment without
  it is intentionally skipped by bots.
- [ ] Map PNG is RGBA with alpha silhouette and RGB art; dimensions within limits; lower half has
  walkable solid terrain; test craters, bots, girder/teleporter placement and sudden death.
- [ ] Play-test locally before publishing: either `StartupScene` points at an in-project copy of
  `beach.scene` (press Play and confirm your local add-on is included in Lobby → Add-ons), or use
  **Grubs → Play Add-on Test Scene** from the editor menu.
- [ ] Publish unlisted and subscribe (the publisher writes `Metadata.WorkshopId` into the `.sbproj`
  automatically). Verify Settings → Add-ons shows LOADED (with the local project merged into the
  subscribed item as one row) and the expected weapon/tool/map counts and badges.
- [ ] Host a lobby: toggle the add-on off/on, check its equipment disappears/reappears, its map is
  hidden/falls back when excluded, drop multiplier changes `gr_show_droprates`, and a client sees
  synced read-only state.
