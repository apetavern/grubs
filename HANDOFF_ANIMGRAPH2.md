# AnimGraph 2 migration handoff

## Status
All legacy AnimGraph 1 (`.vanmgrph`) assets in the repo were converted to AnimGraph 2 (`.ag` + `.skel` + `.anim` clips).
The working tree is uncommitted.

## What was done
- Built `assets/models/citizenworm.ag` (and `citizenworm.skel` + `citizenworm_clips/*.anim`) as the AG2 replacement for the grub's `citizenworm.vanmgrph`.
  - Uses `AnimationPoseNode` for original `CSingleFrameAnimNode` frames (frame indices 0/1/2, `UseFramesAsInput: true`).
  - Uses `Blend1DNode` with per-point subgraphs for `AimBlend`, walk/lowhp/incline blends.
  - Uses `StateMachineNode` + `StateMachineLayerNode` for movement, blinking, weapon aiming and weapon fire states.
  - Uses global ID transitions on `holdpose` / `punch_combo` instead of legacy selectors.
- Migrated all other props/weapons from `.vanmgrph` to `.ag`:
  - `plane`, `goat`, `minigun`, `oildrum`, `petrolbomb`, `poisonbomb`, `smg`, `crate_parachute`, `parachute`, `teleporter`.
- Cleared `anim_graph_name` in all converted `.vmdl` files (including `citizenworm.vmdl`) and recompiled them.
- Added `"Animation": { "Graph": "...", "Parameters": {} }` to every prefab/scene renderer using converted models:
  - `Assets/prefabs/grub/grub.prefab`
  - `Assets/prefabs/weapons/teleporter/teleporter.prefab` (also fixed the grub-preview child renderer that had wrongly been pointed at `teleporter.ag`)
  - plus the weapon/prop prefabs updated earlier.
- Converted C# parameter API usage:
  - `Code/Pawn/GrubAnimator.cs`
  - `Code/Pawn/CustomizationGrubAnimator.cs`
  - `Code/Common/Mountable.cs`
  - `Code/UI/Customizer/GrubCustomizer.razor`
  - `Code/Equipment/Equipment.cs` (gizmo preview)
  - Uses `renderer.Animation.Parameters.Set/TryGetFloat/TryGetBool/TryTrigger`.
  - `Punch(int value)` maps legacy 0-based combo index to AG2 ID string `1..4`.
- Fixed `assets/models/citizenworm_clips/revolver_aim.anim` source to `citizen_sixshooter_aim.fbx`.
- Deleted obsolete `.vanmgrph` + `.meta` sources and stale `.vanmgrph_c` artifacts.

## Verification run
- `animgraph_compile` on `models/citizenworm.ag`: 0 warnings.
- `editor_status`: C# compile succeeded, 0 errors.
- Runtime `run_csharp`: cloned `prefabs/grub/grub.prefab`; `Animation.Graph = models/citizenworm.ag`, `Animation.IsValid == true`, parameters set/triggered OK.
- Audited prefab/scene renderers using converted models: all 11 point to the matching `.ag`.
- Console clean for animgraph warnings after recompiling assets.

## User-reported bug (still open)
> "Aiming is busted, looks like if I hold W or S it just bounces up and down instead of stopping at the end of the animation pose, that's no good"

Context:
- W/S are bound to aim up/down (`aim_up` / `aim_down` in input settings). `GrubAnimator` sets `aimangle = Controller.EyeRotation.Pitch() * -Controller.Facing`.
- Aiming in AG2 goes through `AimBlend` (`Blend1DNode` on `aimangle`) with three `AnimationPoseNode` points:
  - `AimUp` @ 90 -> `bazooka_aim` / `uzi_aim` frame 1
  - `AimStraight` @ 0 -> frame 0
  - `AimDown` @ -90 -> frame 2
- Original AG1 graph used `CBlendAnimNode` `AimBlend_Bazooka` driven by `aimangle`, with `CSingleFrameAnimNode` children at frames 1/0/2.
- Likely suspects:
  1. AG2 `AnimationPoseNode` fixed-time/frame semantics (`FixedTime` + `UseFramesAsInput`) — check whether frames are being sampled/clamped as intended or the pose is interpolating/looping.
  2. Aim pose clips: `assets/models/citizenworm_clips/bazooka_aim.anim` (`citizenworm.fbx` 64..66 @3fps), `uzi_aim.anim` (0..2 @3fps), `jetpack_aim.anim` (0..2 @3fps), `revolver_aim.anim` (single frame 9).
  3. Weapon state machines (`aim_sm` / `wep_sm` in `citizenworm.ag`) or `weapon overall` layering: `GrubAnimator` changes `holdpose` and `aimangle`; check whether state transitions/layer weights are causing the bounce instead of holding the extreme aim pose.
- Original AG1 graph is still recoverable from git for comparison:
  - `git show HEAD:Assets/models/citizenworm.vanmgrph`

## Known parity approximations from this migration
- `HitReact`: not important — AG2 has no equivalent node, no game code sets hit parameters, so this was intentionally left out.
- **Blinking is not at 1:1 parity yet**: the original graph had a weighted-random `CChoiceAnimNode` (`eyes_open` weight 0.85 / `eyes_closed` weight 0.01, per-child blend time 0.08, change OnResetOrCycleEnd). AG2 has no weighted-random `Choice` node, so the current graph only has a simple fixed-timer state machine (`eyes_open` 3s -> `eyes_closed` -> back); its `StateMachineLayerNode` weight/mask still needs verification.
- **Randomized idle behaviors are missing**: the original `WeightedRandomNoRepeat` idle choice (`nothing` 7.0, `cough` 0.1, `lookaround` 0.1, `scratch` 0.15 on `idlemask`/`head_light`, changing OnCycleEnd) is not implemented in the AG2 graph; `cough`, `lookaround`, and `scratch` idle poses are completely absent. Only the `bot_thinking` -> `scratch_loop` overlay is preserved.
- Walk speed scale currently uses `velocity * 0.015` into `SpeedScaleNode` as a tuning factor.
- LookAt uses model chains `head` (weight 0.803), `eye_L`, `eye_R` (weight 1) with `ReferenceBone: head`, `ReferenceAngles: 0,90,0`; target vector converted to angles via `VectorInfoNode`.

## Files/scripts
- Builder script used for the main grub graph (temp dir, not in repo):
  - `C:/Users/bri_a/AppData/Local/Temp/build_worm2.py`
  - Helper: `C:/Users/bri_a/.gemini/antigravity/brain/2809b76d-f340-4072-806e-fa35568a31e0/scratch/ag2_helper.py`
- The main graph was also patched directly afterward via `sbox-cli animgraph_edit` for state-machine layer fixes and the walking layering chain.
