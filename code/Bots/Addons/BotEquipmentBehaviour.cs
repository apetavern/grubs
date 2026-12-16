using Grubs.Bots.Combat;
using Grubs.Equipment.Weapons;
using Grubs.Systems.Pawn;
using Grubs.Systems.Pawn.Grubs;

namespace Grubs.Bots.Addons;

/// <summary>
/// Context supplied when evaluating an add-on equipment as a bot attack candidate.
/// </summary>
public sealed class BotWeaponSolveContext
{
	public Scene Scene { get; init; }
	public Player BotPlayer { get; init; }
	public Grub Shooter { get; init; }
	public Vector3 StandPosition { get; init; }
	public Grub PrimaryTarget { get; init; }
	public IReadOnlyList<Grub> Enemies { get; init; }
	public IReadOnlyList<Grub> Friendlies { get; init; }
	public Grubs.Equipment.Equipment Equipment { get; init; }
	public Weapon Weapon { get; init; }
	public BotDifficultySettings Difficulty { get; init; }
	public bool HasSafeRetreat { get; init; }

	/// <summary>
	/// Current wind strength already scaled by the difficulty's wind awareness,
	/// matching the value used by built-in <see cref="BotBallistics"/> solvers.
	/// </summary>
	public float Wind { get; init; }
}

/// <summary>
/// Per-frame context while the bot is aiming/firing this add-on equipment.
/// </summary>
public sealed class BotWeaponRuntimeContext
{
	public Scene Scene { get; init; }
	public Player BotPlayer { get; init; }
	public Grub Shooter { get; init; }
	public Grubs.Equipment.Equipment Equipment { get; init; }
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

/// <summary>
/// Optional add-on component. Attach a .csx script subclass to an equipment prefab to let bots use it.
/// Add-on equipment without a <see cref="BotEquipmentBehaviour"/> is skipped by bots entirely.
/// </summary>
public class BotEquipmentBehaviour : Component
{
	/// <summary>
	/// Evaluate whether/how this equipment can attack from a candidate position.
	/// Return an AimSolution with Valid=true to become a bot candidate. The default is invalid,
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
