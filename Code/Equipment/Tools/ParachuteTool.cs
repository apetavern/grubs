using Grubs.Helpers;
using Grubs.Systems.Wind;

namespace Grubs.Equipment.Tools;

[Title( "Grubs - Parachute Tool" ), Category( "Equipment" )]
public sealed class ParachuteTool : Tool
{
	private const string ParachuteModelPath = "models/tools/parachute/parachute.vmdl";

	[Property, ResourceType( "sound" )] public string DeploySound { get; set; } = "sounds/weapons/parachute/parachute_deploy.sound";
	[Property, ResourceType( "sound" )] public string DisengageSound { get; set; } = "sounds/weapons/parachute/parachute_disengage.sound";

	[Property] public float TerminalFallSpeed { get; set; } = 75f;
	[Property] public float HorizontalControlSpeed { get; set; } = 140f;
	[Property] public float WindDriftMultiplier { get; set; } = 36f;

	[Sync] public bool IsChuteOpen { get; private set; }

	private ParachuteVisual _visual;
	private bool _wasChuteOpenVisual;
	private bool _autoDeployedThisFrame;

	protected override void OnStart()
	{
		base.OnStart();

		EnsureVisual();
		ForceHideWeapon = true;
	}

	private ParachuteVisual EnsureVisual()
	{
		if ( _visual.IsValid() )
			return _visual;

		_visual = Components.GetOrCreate<ParachuteVisual>();
		if ( Equipment.IsValid() && Equipment.Model.IsValid() )
		{
			Equipment.Model.UseAnimGraph = false;
			_visual.Renderer = Equipment.Model;
		}
		return _visual;
	}

	public override void OnDeploy()
	{
		base.OnDeploy();

		EnsureVisual();
		ForceHideWeapon = !IsChuteOpen;
		if ( !IsChuteOpen )
			_visual?.HideImmediate();
	}

	public override void OnHolster()
	{
		if ( !IsProxy && IsChuteOpen )
			CloseChute( playEffects: true );

		ForceHideWeapon = true;
		_wasChuteOpenVisual = false;
		_visual?.HideImmediate();

		base.OnHolster();
	}

	protected override void OnDestroy()
	{
		if ( !IsProxy && IsChuteOpen && Equipment.IsValid() && Equipment.Grub.IsValid() && Equipment.Grub.PlayerController.IsValid() )
		{
			Equipment.Grub.PlayerController.IsParachuting = false;
			Equipment.Grub.PlayerController.SuppressFallDamage = false;
		}

		base.OnDestroy();
	}

	/// <summary>
	/// Called by <see cref="Systems.Pawn.Grubs.Controller.GrubPlayerController"/> when the active grub
	/// is falling fast enough to take fall damage and needs an automatic safety deploy.
	/// </summary>
	public bool TryAutoDeploy()
	{
		if ( IsProxy || IsChuteOpen || !Equipment.IsValid() || !Equipment.Deployed || !Equipment.Grub.IsValid() )
			return false;

		if ( TimesUsed >= MaxUses )
			return false;

		if ( Equipment.Grub.PlayerController.IsGrounded )
			return false;

		OpenChute();
		_autoDeployedThisFrame = true;
		return true;
	}

	protected override void OnUpdate()
	{
		if ( !Equipment.IsValid() )
			return;

		var visual = EnsureVisual();

		// Sync canopy visibility and morph animation across host and all remote clients.
		ForceHideWeapon = !IsChuteOpen;

		if ( IsChuteOpen && !_wasChuteOpenVisual )
		{
			_wasChuteOpenVisual = true;
			visual?.BeginDeploy();
		}
		else if ( !IsChuteOpen && _wasChuteOpenVisual )
		{
			_wasChuteOpenVisual = false;
			visual?.HideImmediate();
		}

		if ( IsChuteOpen && visual.IsValid() && Equipment.Grub.IsValid() && Equipment.Grub.CharacterController.IsValid() )
		{
			visual.HorizontalVelocity = Equipment.Grub.CharacterController.Velocity.x;
		}

		base.OnUpdate();
		_autoDeployedThisFrame = false;
	}

	protected override void HandleComplexFiringInput()
	{
		base.HandleComplexFiringInput();

		if ( IsProxy || !Equipment.IsValid() || !Equipment.Grub.IsValid() || !Equipment.Grub.PlayerController.IsValid() )
			return;

		var grub = Equipment.Grub;
		var pc = grub.PlayerController;
		var input = OwnerInput;
		var firePressed = !_autoDeployedThisFrame && (input?.FirePressed ?? Input.Pressed( "fire" ));

		if ( !IsChuteOpen )
		{
			// Only deploy in mid-air so pressing Fire on the ground doesn't waste a charge.
			if ( firePressed && !pc.IsGrounded )
			{
				OpenChute();
			}
			return;
		}

		// Allow manual disengage mid-air or automatic finish upon touching down.
		if ( firePressed || pc.IsGrounded )
		{
			CloseChute( playEffects: true );
			FireFinished();
		}
	}

	protected override void OnFixedUpdate()
	{
		base.OnFixedUpdate();

		if ( IsProxy || !IsChuteOpen )
			return;

		if ( !Equipment.IsValid() || !Equipment.Deployed || !Equipment.Grub.IsValid() )
		{
			CloseChute( playEffects: false );
			return;
		}

		var grub = Equipment.Grub;
		var pc = grub.PlayerController;
		var cc = grub.CharacterController;

		if ( !pc.IsValid() || !cc.IsValid() )
			return;

		if ( pc.IsGrounded )
		{
			CloseChute( playEffects: true );
			FireFinished();
			return;
		}

		SimulateGlide( grub, pc, cc );
	}

	private void SimulateGlide( Systems.Pawn.Grubs.Grub grub, Systems.Pawn.Grubs.Controller.GrubPlayerController pc, Systems.Pawn.Grubs.Controller.GrubCharacterController cc )
	{
		pc.IsParachuting = true;
		pc.SuppressFallDamage = true;
		pc.LastGroundHeight = grub.WorldPosition.z;
		pc.FallVelocity = 0f;
		pc.IsHardFalling = false;

		var vel = cc.Velocity.WithY( 0f );

		// Gentle aerodynamic descent toward TerminalFallSpeed.
		if ( vel.z > -TerminalFallSpeed )
		{
			vel.z = MathF.Max( -TerminalFallSpeed, vel.z - pc.Gravity.z * 0.45f * Time.Delta );
		}
		else
		{
			vel.z = MathX.Lerp( vel.z, -TerminalFallSpeed, Time.Delta * 10f );
		}

		// Horizontal steering + wind drift.
		var steer = -pc.MoveInput * HorizontalControlSpeed;
		var wind = WindSystem.Instance.IsValid() && WindSystem.Instance.WindEnabled
			? WindSystem.Instance.WindForce * WindDriftMultiplier
			: 0f;

		var targetX = (steer + wind).Clamp( -220f, 220f );
		vel.x = MathX.Lerp( vel.x, targetX, Time.Delta * 4.5f );

		cc.SetVelocity( vel );
		cc.Move();

		// Turn grub smoothly toward horizontal steering/drift direction.
		if ( MathF.Abs( pc.MoveInput ) > 0.05f )
		{
			grub.WorldRotation = pc.MoveInput < 0f ? Rotation.Identity : Rotation.From( 0f, 180f, 0f );
			pc.Facing = pc.MoveInput < 0f ? 1 : -1;
		}

		// If Move() landed us on ground this tick, finish immediately so landing feels crisp.
		if ( pc.IsGrounded )
		{
			cc.SetVelocity( new Vector3( cc.Velocity.x * 0.25f, 0f, 0f ) );
			CloseChute( playEffects: true );
			FireFinished();
		}
	}

	private void OpenChute()
	{
		if ( IsChuteOpen || !Equipment.IsValid() || !Equipment.Grub.IsValid() )
			return;

		var grub = Equipment.Grub;
		var pc = grub.PlayerController;
		var cc = grub.CharacterController;

		IsChuteOpen = true;
		IsFiring = true;
		ForceHideWeapon = false;

		if ( pc.IsValid() )
		{
			pc.IsParachuting = true;
			pc.SuppressFallDamage = true;
			pc.LastGroundHeight = grub.WorldPosition.z;
			pc.FallVelocity = 0f;
			pc.IsHardFalling = false;
		}

		if ( cc.IsValid() && cc.Velocity.z < -TerminalFallSpeed )
		{
			// Immediate soft air-brake snap when canopy catches air.
			cc.SetVelocity( cc.Velocity.WithZ( MathX.Lerp( cc.Velocity.z, -TerminalFallSpeed, 0.55f ) ) );
		}

		PlayDeploySoundRpc( grub.WorldPosition );
	}

	private void CloseChute( bool playEffects )
	{
		if ( !IsChuteOpen )
			return;

		var spawnPos = Vector3.Zero;
		var spawnRot = Rotation.Identity;
		var hasTransform = false;

		if ( Equipment.IsValid() && Equipment.Grub.IsValid() )
		{
			var grub = Equipment.Grub;
			if ( grub.Animator.IsValid() && grub.Animator.GrubRenderer.IsValid() && grub.Animator.GrubRenderer.TryGetBoneTransform( "parachute_attach", out var boneTx ) )
			{
				spawnPos = boneTx.Position;
				spawnRot = boneTx.Rotation;
			}
			else
			{
				spawnPos = grub.WorldPosition + Vector3.Up * -4.04f;
				spawnRot = grub.WorldRotation;
			}
			hasTransform = true;

			if ( grub.PlayerController.IsValid() )
			{
				grub.PlayerController.IsParachuting = false;
				grub.PlayerController.SuppressFallDamage = false;
				grub.PlayerController.LastGroundHeight = grub.WorldPosition.z;
				grub.PlayerController.FallVelocity = 0f;
				grub.PlayerController.IsHardFalling = false;
			}
		}

		var (folded, poof, flutter) = _visual.IsValid() ? _visual.GetCurrentWeights() : (0f, 0.2f, 0.4f);

		IsChuteOpen = false;
		IsFiring = false;
		ForceHideWeapon = true;

		if ( playEffects && hasTransform )
		{
			PlayDisengageEffectsRpc( spawnPos, spawnRot, folded, poof, flutter );
		}
	}

	[Rpc.Broadcast]
	private void PlayDeploySoundRpc( Vector3 position )
	{
		if ( !string.IsNullOrEmpty( DeploySound ) )
			Sound.Play( DeploySound, position );
	}

	[Rpc.Broadcast]
	private void PlayDisengageEffectsRpc( Vector3 position, Rotation rotation, float folded, float poof, float flutter )
	{
		if ( !string.IsNullOrEmpty( DisengageSound ) )
			Sound.Play( DisengageSound, position );

		ParachuteVisual.SpawnCollapseGhost( Scene, ParachuteModelPath, position, rotation, folded, poof, flutter );
	}
}
