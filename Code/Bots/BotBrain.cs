using Grubs.Addons;
using Grubs.Bots.Addons;
using Grubs.Bots.Combat;
using Grubs.Bots.Navigation;
using Grubs.Equipment;
using Grubs.Equipment.Tools;
using Grubs.Equipment.Weapons;
using Grubs.Pawn;
using Grubs.Systems.GameMode;
using Grubs.Systems.Pawn;
using Grubs.Systems.Pawn.Grubs;

namespace Grubs.Bots;

public enum BotState
{
	Idle,
	Thinking,
	Pausing,
	Moving,
	UsingMobilityTool,
	Equipping,
	Aiming,
	Firing,
	Retreating
}

/// <summary>
/// Host-side AI controller for a bot <see cref="Player"/>.
/// Drives <see cref="PlayerInput"/> cleanly through natural Thinking -> Moving -> Equipping -> Aiming -> Firing -> Retreating states.
/// </summary>
[Title( "Grubs - Bot Brain" ), Category( "Grubs/Bots" )]
public sealed class BotBrain : Component
{
	private const string ThinkingCloudSpritePath = "models/bots/cogs_cloud.sprite";
	private const string ThinkingCogsSpritePath = "models/bots/cogs_animated.sprite";

	[Property] public Player BotPlayer { get; set; }

	[Sync( SyncFlags.FromHost )]
	public bool IsThinking { get; private set; }

	[Sync( SyncFlags.FromHost )]
	public Vector3 CameraFocusPoint { get; private set; }

	private readonly BotNavigator _navigator = new();

	private BotState _state = BotState.Idle;
	private BotState _nextStateAfterPause = BotState.Idle;
	private float _pauseDuration;
	private TimeSince _timeInState;
	private float _thinkDelay;

	private GameObject _thinkingCogsGo;
	private SpriteRenderer _cloudSprite;
	private GameObject _cogsChildGo;
	private GameObject _cameraFocusMarker;
	private float _cogsPopScale;

	private TerrainNavGraph _graph;
	private BotPlan _plan;
	private float _aimAngleNoise;
	private float _jitteredPitch;
	private int _jitteredCharge;

	private bool _targetingClickSent;
	private bool _homingStage2Started;
	private TimeSince _timeInHomingStage2;
	private bool _goatLaunchSent;
	private float _goatClosestEnemyDist = float.MaxValue;
	private bool _retreatPlanned;
	private readonly List<string> _recentWeapons = new();
	private int _cratesGrabbedThisTurn;
	private readonly HashSet<Drops.Crate> _attemptedCrates = new();
	private bool _movedTowardGoalThisTurn;
	private bool _mobilityToolFailed;
	private bool _mobilityFired;
	private bool _ropeJumpDetaching;
	private bool _ropeChainPending;
	private int _ropeRetryCount;
	private Vector3 _activeRopeAnchor;
	private Vector3 _lastRopeAnchor;
	private float _ropeBestDistToTarget;
	private float _ropeStallTimer;
	private float _ropeWallBlockTimer;
	private TimeSince _timeInMobilityPhase;
	private Vector3 _dangerOrigin;
	private bool _warnedAddonAimTimeout;
	private bool _warnedAddonFireTimeout;

	protected override void OnStart()
	{
		if ( !BotPlayer.IsValid() )
			BotPlayer = Components.Get<Player>();
	}

	protected override void OnDestroy()
	{
		if ( _thinkingCogsGo.IsValid() )
			_thinkingCogsGo.Destroy();
		if ( _cameraFocusMarker.IsValid() )
			_cameraFocusMarker.Destroy();
	}

	protected override void OnUpdate()
	{
		if ( !BotPlayer.IsValid() || !BotPlayer.IsBot )
			return;

		// Update the thinking-cogs bubble and world-target camera focus on all clients.
		UpdateThinkingCogsVisual();
		UpdateWorldTargetCameraFocus();

		if ( !Networking.IsHost )
			return;

		var input = BotPlayer.PlayerInput;
		input.BeginBotFrame();

		var ffa = BaseGameMode.Current as FreeForAll;
		var isMyTurn = ffa.IsValid()
			&& ffa.State == FreeForAllState.Playing
			&& !ffa.TurnIsChanging
			&& BotPlayer.IsActive
			&& BotPlayer.ActiveGrub.IsValid()
			&& BotPlayer.ActiveGrub.Health.IsValid()
			&& BotPlayer.ActiveGrub.Health.CurrentHealth > 0f;

		if ( !isMyTurn )
		{
			if ( _state != BotState.Idle || IsThinking )
			{
				ResetTurnState();
				input.ResetBotInputs();
			}
			return;
		}

		var grub = BotPlayer.ActiveGrub;
		var diff = BotDifficultySettings.For( BotPlayer.BotDifficulty );

		switch ( _state )
		{
			case BotState.Idle:
				StartTurn( diff );
				break;

			case BotState.Thinking:
				TickThinking( grub, ffa, diff );
				break;

			case BotState.Pausing:
				TickPausing( input );
				break;

			case BotState.Moving:
				TickMoving( grub, input, ffa, diff );
				break;

			case BotState.UsingMobilityTool:
				TickMobilityTool( grub, input, ffa, diff );
				break;

			case BotState.Equipping:
				TickEquipping( grub, ffa );
				break;

			case BotState.Aiming:
				TickAiming( grub, input, ffa, diff );
				break;

			case BotState.Firing:
				TickFiring( grub, input, ffa, diff );
				break;

			case BotState.Retreating:
				TickRetreating( grub, input, diff );
				break;
		}
	}

	private void UpdateThinkingCogsVisual()
	{
		var grub = BotPlayer.ActiveGrub;
		var hasLivingGrub = grub.IsValid()
			&& grub.Health.IsValid()
			&& grub.Health.CurrentHealth > 0f;
		var shouldShow = IsThinking && hasLivingGrub;

		if ( shouldShow && !_thinkingCogsGo.IsValid() )
		{
			_thinkingCogsGo = Scene.CreateObject();
			_thinkingCogsGo.Name = "Bot Thinking Bubble";
			_thinkingCogsGo.Flags = GameObjectFlags.NotNetworked;

			_cloudSprite = _thinkingCogsGo.Components.Create<SpriteRenderer>();
			_cloudSprite.Sprite = ResourceLibrary.Get<Sprite>( ThinkingCloudSpritePath );
			_cloudSprite.Size = new Vector2( 44f, 44f );
			_cloudSprite.Billboard = SpriteRenderer.BillboardMode.Always;
			_cloudSprite.Lighting = false;
			_cloudSprite.Shadows = false;
			_cloudSprite.FogStrength = 0f;
			_cloudSprite.RenderOptions.Game = false;
			_cloudSprite.RenderOptions.Overlay = true;

			_cogsChildGo = Scene.CreateObject();
			_cogsChildGo.Name = "Bot Thinking Cogs";
			_cogsChildGo.Flags = GameObjectFlags.NotNetworked;
			_cogsChildGo.SetParent( _thinkingCogsGo, false );

			var cogsSprite = _cogsChildGo.Components.Create<SpriteRenderer>();
			cogsSprite.Sprite = ResourceLibrary.Get<Sprite>( ThinkingCogsSpritePath );
			cogsSprite.Size = new Vector2( 26f, 26f );
			cogsSprite.Billboard = SpriteRenderer.BillboardMode.Always;
			cogsSprite.PlaybackSpeed = 1f;
			cogsSprite.Lighting = false;
			cogsSprite.Shadows = false;
			cogsSprite.FogStrength = 0f;
			cogsSprite.RenderOptions.Game = false;
			cogsSprite.RenderOptions.Overlay = true;

			_cogsPopScale = 0f;
		}

		if ( !_thinkingCogsGo.IsValid() )
			return;

		var targetScale = shouldShow ? 1f : 0f;
		_cogsPopScale = _cogsPopScale.LerpTo( targetScale, Time.Delta * 12f );

		if ( !hasLivingGrub || (!shouldShow && _cogsPopScale < 0.02f) )
		{
			_cogsPopScale = 0f;
			_thinkingCogsGo.Enabled = false;
			return;
		}

		_thinkingCogsGo.Enabled = true;
		var facing = grub.PlayerController.IsValid() ? grub.PlayerController.Facing : 1;
		if ( _cloudSprite.IsValid() )
			_cloudSprite.FlipHorizontal = facing < 0;

		var headPos = grub.WorldPosition.WithY( 512f ) + Vector3.Up * 24f;
		var restPos = grub.WorldPosition.WithY( 512f ) + new Vector3( 20f * facing, 0f, 58f );
		var bubblePos = Vector3.Lerp( headPos, restPos, _cogsPopScale );

		_thinkingCogsGo.WorldPosition = bubblePos;
		_thinkingCogsGo.WorldRotation = Rotation.Identity;
		_thinkingCogsGo.WorldScale = _cogsPopScale;

		if ( _cogsChildGo.IsValid() )
		{
			// Keep the animated cogs slightly closer to the camera so they always draw over the cloud.
			var towardCam = Scene.Camera.IsValid() ? -Scene.Camera.WorldRotation.Forward : Vector3.Left;
			_cogsChildGo.WorldPosition = bubblePos + towardCam * 4f + Vector3.Up * (2f * _cogsPopScale);
		}
	}

	private void UpdateWorldTargetCameraFocus()
	{
		if ( CameraFocusPoint == Vector3.Zero || !GrubFollowCamera.Local.IsValid() )
			return;

		if ( !_cameraFocusMarker.IsValid() )
		{
			_cameraFocusMarker = Scene.CreateObject();
			_cameraFocusMarker.Name = "Bot Camera Focus";
			_cameraFocusMarker.Flags = GameObjectFlags.NotNetworked;
		}

		_cameraFocusMarker.WorldPosition = CameraFocusPoint.WithY( 512f );
		GrubFollowCamera.Local.QueueTarget( _cameraFocusMarker, 0.25f );
	}

	private void ResetTurnState()
	{
		_state = BotState.Idle;
		IsThinking = false;
		CameraFocusPoint = Vector3.Zero;
		_plan = null;
		_graph = null;
		_navigator.Clear();
		_targetingClickSent = false;
		_homingStage2Started = false;
		_goatLaunchSent = false;
		_goatClosestEnemyDist = float.MaxValue;
		_retreatPlanned = false;
		_cratesGrabbedThisTurn = 0;
		_attemptedCrates.Clear();
		_movedTowardGoalThisTurn = false;
		_mobilityToolFailed = false;
		_mobilityFired = false;
		_ropeJumpDetaching = false;
		_ropeChainPending = false;
		_ropeRetryCount = 0;
		_activeRopeAnchor = Vector3.Zero;
		_lastRopeAnchor = Vector3.Zero;
		_ropeBestDistToTarget = float.PositiveInfinity;
		_ropeStallTimer = 0f;
		_ropeWallBlockTimer = 0f;
		_warnedAddonAimTimeout = false;
		_warnedAddonFireTimeout = false;
	}

	private void SetState( BotState next )
	{
		_state = next;
		_timeInState = 0f;
		IsThinking = next == BotState.Thinking || next == BotState.Pausing;
	}

	private void PauseThen( float seconds, BotState nextState, FreeForAll ffa )
	{
		// Skip comical pauses if the turn clock is running low.
		if ( ffa.IsValid() && ffa.TimeUntilTurnOver < 6f )
		{
			SetState( nextState );
			return;
		}

		_pauseDuration = seconds;
		_nextStateAfterPause = nextState;
		SetState( BotState.Pausing );
	}

	private void TickPausing( PlayerInput input )
	{
		input.BotAnalogMove = Vector3.Zero;
		input.BotLookInput = 0f;
		input.SetFireDown( false );
		input.SetBackflipDown( false );

		if ( _timeInState >= _pauseDuration )
		{
			SetState( _nextStateAfterPause );
		}
	}

	private void StartTurn( BotDifficultySettings diff )
	{
		ResetTurnState();
		_thinkDelay = Game.Random.Float( diff.ThinkTimeMin, diff.ThinkTimeMax );
		SetState( BotState.Thinking );
	}

	private void TickThinking( Grub grub, FreeForAll ffa, BotDifficultySettings diff )
	{
		// Wait briefly for natural pacing and ensure grub is settled on ground.
		if ( _timeInState < _thinkDelay )
			return;

		if ( !grub.PlayerController.IsGrounded && _timeInState < 2.5f )
			return;

		_graph = TerrainNavGraph.Build( Scene, grub.WorldPosition, diff.AllowBackflips, grub.GameObject );

		var isScavenger = ffa.IsValid() && ffa.ActiveMatchMode == GrubsConfig.MatchMode.Scavenger;
		var maxCratesPerTurn = isScavenger ? 2 : 1;

		// Aggressively hunt crates across the map (especially in Scavenger mode or when low on weapons),
		// using walking, Ninja Rope, or Jetpack as needed while keeping time to attack.
		if ( _cratesGrabbedThisTurn < maxCratesPerTurn && (!ffa.IsValid() || ffa.TimeUntilTurnOver > 12f) )
		{
			var cratePlan = BotTactics.TryBuildCratePlan( Scene, BotPlayer, _graph, grub, isScavenger, diff, _attemptedCrates );
			if ( cratePlan != null )
			{
				_plan = cratePlan;
				if ( _plan.TargetCrate.IsValid() )
					_attemptedCrates.Add( _plan.TargetCrate );

				if ( _plan.Kind is BotPlanKind.NinjaRope or BotPlanKind.Jetpack )
				{
					BeginMobilityTool();
					return;
				}

				_navigator.SetPath( _plan.Path, grub.WorldPosition );
				SetState( BotState.Moving );
				return;
			}

			// In Scavenger, if no crate is directly reachable yet, walk/jump toward the nearest one
			// instead of standing still and skipping turns!
			if ( isScavenger && !_movedTowardGoalThisTurn && (!ffa.IsValid() || ffa.TimeUntilTurnOver > 14f) )
			{
				var chasePlan = BotTactics.TryBuildMoveTowardCratePlan( Scene, _graph, grub, _attemptedCrates );
				if ( chasePlan != null )
				{
					_plan = chasePlan;
					_movedTowardGoalThisTurn = true;
					_navigator.SetPath( _plan.Path, grub.WorldPosition );
					SetState( BotState.Moving );
					return;
				}
			}
		}

		var canUseMobilityClose = !_mobilityToolFailed && (!ffa.IsValid() || ffa.TimeUntilTurnOver > 12f);
		_plan = BotTactics.ChoosePlan( Scene, BotPlayer, grub, _graph, diff, false, _recentWeapons, standOnly: false, allowMobilityClose: canUseMobilityClose );
		ApplyDifficultyJitter( diff );

		if ( _plan.Kind is BotPlanKind.MoveToward && _plan.Path is { Count: > 0 } )
		{
			if ( _movedTowardGoalThisTurn )
			{
				// Already chased once this turn — evaluate strictly from here so we don't loop.
				_plan = BotTactics.ChoosePlan( Scene, BotPlayer, grub, _graph, diff, true, _recentWeapons, standOnly: true, allowMobilityClose: false );
				ApplyDifficultyJitter( diff );
				SetState( BotState.Equipping );
				return;
			}

			_movedTowardGoalThisTurn = true;
			_navigator.SetPath( _plan.Path, grub.WorldPosition );
			SetState( BotState.Moving );
			return;
		}

		if ( _plan.Kind is BotPlanKind.NinjaRope or BotPlanKind.Jetpack && canUseMobilityClose )
		{
			BeginMobilityTool();
			return;
		}

		if ( _plan.Path is { Count: > 0 } )
		{
			_navigator.SetPath( _plan.Path, grub.WorldPosition );
			SetState( BotState.Moving );
		}
		else
		{
			SetState( BotState.Equipping );
		}
	}

	private void BeginMobilityTool()
	{
		_mobilityFired = false;
		_ropeJumpDetaching = false;
		_ropeChainPending = false;
		_ropeRetryCount = 0;
		_activeRopeAnchor = _plan?.RopeAnchor ?? Vector3.Zero;
		_lastRopeAnchor = Vector3.Zero;
		_ropeBestDistToTarget = float.PositiveInfinity;
		_ropeStallTimer = 0f;
		_ropeWallBlockTimer = 0f;
		_timeInMobilityPhase = 0f;
		SetState( BotState.UsingMobilityTool );
	}

	private void TickMobilityTool( Grub grub, PlayerInput input, FreeForAll ffa, BotDifficultySettings diff )
	{
		if ( _plan == null || !_plan.Equipment.IsValid() )
		{
			FinishMobilityTool( grub, grabbedCrate: false );
			return;
		}

		if ( ffa.IsValid() && ffa.TimeUntilTurnOver < 9f )
		{
			FinishMobilityTool( grub, grabbedCrate: false );
			return;
		}

		if ( !BotPlayer.Inventory.IsValid() )
		{
			FinishMobilityTool( grub, grabbedCrate: false );
			return;
		}

		if ( BotPlayer.Inventory.ActiveEquipment != _plan.Equipment )
		{
			BotPlayer.Inventory.EquipItem( _plan.Equipment );
			_timeInMobilityPhase = 0f;
			return;
		}

		// Update target dynamically if hunting a crate that is still in the world.
		var targetPos = _plan.MobilityTarget;
		var crateGrabbed = false;
		if ( _plan.TargetCrate != null )
		{
			if ( _plan.TargetCrate.IsValid() )
				targetPos = _plan.TargetCrate.WorldPosition.WithY( TerrainNavGraph.PlayPlaneY );
			else
				crateGrabbed = true;
		}

		if ( _plan.Kind == BotPlanKind.Jetpack )
		{
			TickJetpackMobility( grub, input, targetPos, crateGrabbed );
			return;
		}

		if ( _plan.Kind == BotPlanKind.NinjaRope )
		{
			TickNinjaRopeMobility( grub, input, diff, targetPos, crateGrabbed );
			return;
		}

		FinishMobilityTool( grub, crateGrabbed );
	}

	private void TickJetpackMobility( Grub grub, PlayerInput input, Vector3 targetPos, bool crateGrabbed )
	{
		var jet = _plan.Equipment.Components.Get<JetpackTool>();
		if ( !jet.IsValid() )
		{
			FinishMobilityTool( grub, crateGrabbed );
			return;
		}

		var pos = grub.WorldPosition.WithY( TerrainNavGraph.PlayPlaneY );
		var dx = targetPos.x - pos.x;
		var dz = targetPos.z - pos.z;
		var dist = Vector3.DistanceBetween( pos, targetPos );
		var fuelRemaining = jet.MaxUses - jet.TimesUsed;

		// Stop conditions: crate grabbed, arrived close, fuel nearly out, or timeout.
		if ( crateGrabbed || dist < 34f || fuelRemaining < 0.45f || _timeInMobilityPhase > 4.6f )
		{
			FinishMobilityTool( grub, crateGrabbed || (_plan.TargetCrate != null && dist < 44f) );
			return;
		}

		// Ignite jetpack on first frame.
		if ( !_mobilityFired )
		{
			input.BotAnalogMove = new Vector3( 1f, 0f, 0f );
			input.SetFireDown( true );
			_mobilityFired = true;
			return;
		}

		input.SetFireDown( false );

		// Obstacle checks ahead and overhead so the bot climbs over cliffs instead of grinding walls.
		var moveDirX = dx >= 0f ? 1f : -1f;
		var wallAhead = Scene.Trace.Ray( pos + Vector3.Up * 24f, pos + new Vector3( moveDirX * 64f, 0f, 24f ) )
			.Size( 12f )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( grub.GameObject )
			.Run();

		var ceilingAbove = Scene.Trace.Ray( pos + Vector3.Up * 32f, pos + Vector3.Up * 78f )
			.Size( 10f )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( grub.GameObject )
			.Run();

		var desiredZ = MathF.Abs( dx ) > 42f ? MathF.Max( targetPos.z + 32f, pos.z + (wallAhead.Hit ? 65f : 0f) ) : targetPos.z;
		var thrustX = ((desiredZ - pos.z) / 55f).Clamp( -0.6f, 1f );
		var thrustY = (-dx / 65f).Clamp( -1f, 1f );

		if ( wallAhead.Hit )
		{
			thrustX = 1f;
			thrustY *= 0.25f;
		}

		if ( ceilingAbove.Hit && thrustX > 0f )
		{
			thrustX = -0.15f;
		}

		// Safety: if running low on fuel over water, keep lifting slightly while steering toward land.
		var groundBelow = Scene.Trace.Ray( pos + Vector3.Up * 12f, new Vector3( pos.x, TerrainNavGraph.PlayPlaneY, 4f ) )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( grub.GameObject )
			.Run();
		if ( (!groundBelow.Hit || groundBelow.HitPosition.z < 20f) && fuelRemaining < 1.2f )
		{
			thrustX = 1f;
		}

		input.BotAnalogMove = new Vector3( thrustX, thrustY, 0f );
	}

	private void TickNinjaRopeMobility( Grub grub, PlayerInput input, BotDifficultySettings diff, Vector3 targetPos, bool crateGrabbed )
	{
		var rope = _plan.Equipment.Components.Get<NinjaRopeWeapon>();
		if ( !rope.IsValid() )
		{
			FinishMobilityTool( grub, crateGrabbed );
			return;
		}

		var pc = grub.PlayerController;
		var cc = grub.CharacterController;
		var pos = grub.WorldPosition.WithY( TerrainNavGraph.PlayPlaneY );
		var grubAnchor = (pos + Vector3.Up * 20f).WithY( TerrainNavGraph.PlayPlaneY );
		var dx = targetPos.x - pos.x;
		var dirX = dx >= 0f ? 1f : -1f;
		var dist = Vector3.DistanceBetween( pos, targetPos );

		// Phase 1: aim pixel-precisely at the active anchor (pro rope skill on all difficulties!) and fire.
		if ( !_mobilityFired )
		{
			input.SetFireDown( false );

			if ( _activeRopeAnchor == Vector3.Zero )
			{
				if ( !BotTactics.FindBestRopeAnchor( Scene, grub, grubAnchor, targetPos, rope.MaxRopeLength, out _activeRopeAnchor, out _, out _, out _, _lastRopeAnchor == Vector3.Zero ? null : _lastRopeAnchor ) )
				{
					_mobilityToolFailed = true;
					FinishMobilityTool( grub, crateGrabbed );
					return;
				}
			}

			// Recompute facing & pitch live from current position so sliding/mid-air motion never causes a miss.
			var toAnchor = (_activeRopeAnchor - grubAnchor).WithY( 0f );
			var desiredFacing = toAnchor.x >= 0f ? 1 : -1;
			var targetPitch = BotBallistics.DirectionToControllerPitch( toAnchor.Normal, desiredFacing );

			if ( pc.Facing != desiredFacing )
			{
				input.BotAnalogMove = new Vector3( 0f, desiredFacing > 0 ? -0.5f : 0.5f, 0f );
				input.BotLookInput = 0f;
				return;
			}

			input.BotAnalogMove = Vector3.Zero;
			var pitchError = MathF.Abs( pc.LookAngles.pitch - targetPitch );
			if ( !SmoothAimTowardPitch( pc, input, targetPitch, 280f ) && pitchError > 2.5f && _timeInMobilityPhase < 0.9f )
				return;

			// Respect rope cooldown when chaining swings back-to-back.
			if ( rope.TimeSinceLastUsed < rope.Cooldown )
			{
				input.BotLookInput = 0f;
				return;
			}

			input.BotLookInput = 0f;
			input.SetFireDown( true );
			_mobilityFired = true;
			_ropeChainPending = false;
			_ropeBestDistToTarget = dist;
			_ropeStallTimer = 0f;
			_ropeWallBlockTimer = 0f;
			_timeInMobilityPhase = 0f;
			return;
		}

		// Release fire pulse on the next frame.
		input.SetFireDown( false );

		// Phase 2: wait for hook to latch, finish a rope-jump detach, or chain into the next mid-air grapple!
		if ( !rope.IsAttached )
		{
			if ( _ropeJumpDetaching )
			{
				FinishMobilityTool( grub, crateGrabbed || (_plan.TargetCrate != null && dist < 52f) );
				return;
			}

			if ( _ropeChainPending )
			{
				input.BotAnalogMove = Vector3.Zero;
				if ( !rope.IsFiring && rope.TimeSinceLastUsed >= rope.Cooldown && rope.TimesUsed < rope.MaxUses )
				{
					// Immediately re-aim from mid-air and fire the next chained grapple!
					_ropeChainPending = false;
					_mobilityFired = false;
					_timeInMobilityPhase = 0f;
				}
				else if ( _timeInMobilityPhase > 0.6f )
				{
					FinishMobilityTool( grub, crateGrabbed || (_plan.TargetCrate != null && dist < 52f) );
				}
				return;
			}

			input.BotAnalogMove = Vector3.Zero;
			if ( !rope.IsFiring || _timeInMobilityPhase > 1.5f )
			{
				if ( _ropeRetryCount < 2 && !crateGrabbed && rope.TimesUsed < rope.MaxUses )
				{
					_lastRopeAnchor = _activeRopeAnchor;
					_activeRopeAnchor = Vector3.Zero;
					_ropeRetryCount++;
					_mobilityFired = false;
					_timeInMobilityPhase = 0f;
					return;
				}

				_mobilityToolFailed = true;
				FinishMobilityTool( grub, crateGrabbed );
			}
			return;
		}

		// Phase 3: attached! Full Worms-style pendulum swinging, wall climbing, predictive release, and chaining.
		var pivot = rope.CurrentAnchorPoint;
		var ropeLen = Vector3.DistanceBetween( grubAnchor, pivot );
		var vel = cc.IsValid() ? cc.Velocity.WithY( 0f ) : Vector3.Zero;

		var groundBelow = Scene.Trace.Ray( pos + Vector3.Up * 12f, new Vector3( pos.x, TerrainNavGraph.PlayPlaneY, 4f ) )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( grub.GameObject )
			.Run();
		var safeBelow = groundBelow.Hit && groundBelow.HitPosition.z >= 26f;

		var wallAhead = Scene.Trace.Ray( pos + Vector3.Up * 20f, pos + new Vector3( dirX * 36f, 0f, 20f ) )
			.Size( 10f )
			.WithAnyTags( "solid", "terrain" )
			.IgnoreGameObjectHierarchy( grub.GameObject )
			.Run();

		// Track progress & wall stalls so we chain a smarter forward rope instead of hanging helplessly.
		if ( dist < _ropeBestDistToTarget - 14f )
		{
			_ropeBestDistToTarget = dist;
			_ropeStallTimer = 0f;
		}
		else
		{
			_ropeStallTimer += Time.Delta;
		}

		if ( wallAhead.Hit && MathF.Abs( vel.x ) < 60f )
			_ropeWallBlockTimer += Time.Delta;
		else
			_ropeWallBlockTimer = MathF.Max( 0f, _ropeWallBlockTimer - Time.Delta );

		// 1. Check predictive release trajectory (both clean release and rope-jump boost!).
		//    If releasing right now lands us on/near the crate or enemy, take the shot immediately!
		if ( !crateGrabbed && dist < 340f && _timeInMobilityPhase > 0.12f )
		{
			var cleanHits = DoesReleaseArcReachGoal( grub, pos, vel, targetPos, 36f );
			var jumpVel = new Vector3( vel.x, 0f, MathF.Max( vel.z + 140f, 220f ) );
			var jumpHits = DoesReleaseArcReachGoal( grub, pos, jumpVel, targetPos, 36f );

			if ( cleanHits || jumpHits )
			{
				if ( jumpHits && !cleanHits )
				{
					_ropeJumpDetaching = true;
					input.QueueJump();
					return;
				}

				input.SetFireDown( true );
				FinishMobilityTool( grub, _plan.TargetCrate != null && dist < 60f );
				return;
			}
		}

		// 2. Full-power pendulum pumping toward the target (gentle only right above the goal).
		var swingY = MathF.Abs( dx ) > 42f ? -dirX : (-dx / 42f).Clamp( -1f, 1f );

		// 3. Smart rope length control:
		//    - Reel IN when hitting a wall, too low/over water, below target, or whipping through the bottom of the arc.
		//    - Extend gently when far away on a short rope (so we get big sweeping arcs!) or dropping directly onto target.
		var climbX = 0f;
		var nearBottomWhip = pos.z < pivot.z - 40f && vel.x * dirX > 75f && ropeLen > 95f;
		if ( wallAhead.Hit || (!safeBelow && pos.z < 130f) || pos.z < targetPos.z - 28f || nearBottomWhip )
			climbX = 1f;
		else if ( MathF.Abs( dx ) < 60f && pos.z > targetPos.z + 50f )
			climbX = -0.9f;
		else if ( MathF.Abs( dx ) > 110f && ropeLen < 120f && pos.z > targetPos.z + 12f )
			climbX = -0.45f;

		input.BotAnalogMove = new Vector3( climbX, swingY, 0f );

		// 4. Chain a fresh forward grapple if we have uses left, are still far, and either swung past the anchor
		//    or stalled against an obstacle — classic Worms Ninja Rope chaining!
		var canChainMore = !crateGrabbed && dist > 105f && rope.TimesUsed < rope.MaxUses - 1 && _timeInMobilityPhase > 0.35f;
		var pastAnchor = (pos.x - pivot.x) * dirX > 36f && vel.x * dirX > 55f;
		var wantsChain = pastAnchor || _ropeStallTimer > 0.9f || _ropeWallBlockTimer > 0.55f;

		if ( canChainMore && wantsChain )
		{
			var nextStart = grubAnchor + vel * 0.1f;
			if ( BotTactics.FindBestRopeAnchor( Scene, grub, nextStart, targetPos, rope.MaxRopeLength, out var nextAnchor, out _, out _, out _, pivot ) )
			{
				var currPivotDist = MathF.Abs( targetPos.x - pivot.x );
				var nextPivotDist = MathF.Abs( targetPos.x - nextAnchor.x );
				if ( nextPivotDist < currPivotDist - 35f || _ropeStallTimer > 0.9f || _ropeWallBlockTimer > 0.55f )
				{
					_lastRopeAnchor = pivot;
					_activeRopeAnchor = nextAnchor;
					_ropeChainPending = true;
					_timeInMobilityPhase = 0f;

					// Jump-boost forward if rising/level helps reach the next anchor, otherwise clean release.
					if ( nextAnchor.z > pos.z + 60f || !safeBelow )
						input.QueueJump();
					else
						input.SetFireDown( true );
					return;
				}
			}
		}

		// 5. Final detach condition (reached crate/goal or safety timeout).
		var readyToDetach = crateGrabbed
			|| dist < 42f
			|| (MathF.Abs( dx ) < 34f && pos.z >= targetPos.z - 12f && pos.z <= targetPos.z + 85f)
			|| _timeInMobilityPhase > 3.8f;

		if ( readyToDetach && (safeBelow || _timeInMobilityPhase > 4.6f) )
		{
			var shouldJump = !crateGrabbed && targetPos.z > pos.z + 10f && pivot.z > pos.z + 20f;
			if ( shouldJump )
			{
				_ropeJumpDetaching = true;
				input.QueueJump();
				return;
			}

			input.SetFireDown( true );
			FinishMobilityTool( grub, crateGrabbed || (_plan.TargetCrate != null && dist < 52f) );
		}
	}

	private bool DoesReleaseArcReachGoal( Grub grub, Vector3 startPos, Vector3 startVel, Vector3 goalPos, float tolerance )
	{
		const float gravity = 800f;
		const float dt = 0.06f;

		var pos = startPos.WithY( TerrainNavGraph.PlayPlaneY );
		var vel = startVel.WithY( 0f );

		for ( var i = 0; i < 20; i++ )
		{
			vel.z -= gravity * dt;
			var nextPos = (pos + vel * dt).WithY( TerrainNavGraph.PlayPlaneY );

			var tr = Scene.Trace.Ray( pos + Vector3.Up * 16f, nextPos + Vector3.Up * 16f )
				.Size( 10f )
				.WithAnyTags( "solid", "terrain" )
				.IgnoreGameObjectHierarchy( grub.GameObject )
				.Run();

			if ( tr.Hit )
				return Vector3.DistanceBetween( tr.HitPosition.WithY( TerrainNavGraph.PlayPlaneY ), goalPos ) <= tolerance + 14f;

			if ( Vector3.DistanceBetween( nextPos, goalPos ) <= tolerance )
				return true;

			if ( nextPos.z <= 12f )
				return false;

			pos = nextPos;
		}

		return false;
	}

	private void FinishMobilityTool( Grub grub, bool grabbedCrate )
	{
		BotPlayer.PlayerInput.SetFireDown( false );
		BotPlayer.PlayerInput.BotAnalogMove = Vector3.Zero;
		BotPlayer.PlayerInput.BotLookInput = 0f;

		if ( BotPlayer.Inventory.IsValid() && BotPlayer.Inventory.ActiveEquipment == _plan?.Equipment )
			BotPlayer.Inventory.HolsterActive();

		if ( grabbedCrate )
			_cratesGrabbedThisTurn++;

		_mobilityFired = false;
		_ropeJumpDetaching = false;
		_ropeChainPending = false;
		_ropeRetryCount = 0;
		_activeRopeAnchor = Vector3.Zero;

		if ( _plan?.TargetCrate != null )
		{
			// Finished a crate-hunt maneuver — re-think to attack (or grab another crate in Scavenger).
			_thinkDelay = Game.Random.Float( 0.45f, 0.85f );
			SetState( BotState.Thinking );
		}
		else
		{
			// Finished closing distance toward an enemy — re-solve immediately from the landing spot.
			_thinkDelay = Game.Random.Float( 0.35f, 0.7f );
			_mobilityToolFailed = true;
			SetState( BotState.Thinking );
		}
	}

	private void ApplyDifficultyJitter( BotDifficultySettings diff )
	{
		if ( _plan == null || !_plan.Solution.Valid )
			return;

		var eqName = _plan.Equipment?.Data?.Name?.ToLowerInvariant() ?? "";
		var isHoming = eqName.Contains( "homing" );

		_aimAngleNoise = Game.Random.Float( -diff.AimAngleJitterDeg, diff.AimAngleJitterDeg );
		_jitteredPitch = (_plan.Solution.TargetPitch + _aimAngleNoise).Clamp( -80f, 75f );

		var chargeError = isHoming ? MathF.Min( diff.ChargeErrorPercent, 5f ) : diff.ChargeErrorPercent;
		var chargeNoise = Game.Random.Float( -chargeError, chargeError );
		_jitteredCharge = (int)(_plan.Solution.TargetCharge + chargeNoise).Clamp( 15f, isHoming ? 68f : 100f );

		if ( isHoming )
		{
			// Keep homing bazooka launches aimed steeply upward even on lower difficulties.
			var facing = _plan.Solution.Facing == 0 ? 1 : _plan.Solution.Facing;
			_jitteredPitch = facing == 1
				? MathF.Min( _jitteredPitch, -52f )
				: MathF.Max( _jitteredPitch, 52f );
		}
	}

	private void TickMoving( Grub grub, PlayerInput input, FreeForAll ffa, BotDifficultySettings diff )
	{
		// Don't let movement burn the whole turn clock — stop and fire with at least 8s left!
		if ( ffa.TimeUntilTurnOver < 8f || _timeInState > 10f )
		{
			input.BotAnalogMove = Vector3.Zero;
			input.SetBackflipDown( false );
			_navigator.Clear();
			ReplanFromCurrentPosition( grub, diff );
			SetState( BotState.Equipping );
			return;
		}

		var status = _navigator.Tick( grub, input, Time.Delta );
		if ( status == NavStatus.Arrived )
		{
			input.BotAnalogMove = Vector3.Zero;
			input.SetBackflipDown( false );

			if ( _plan?.Kind == BotPlanKind.MoveToward )
			{
				_thinkDelay = Game.Random.Float( 0.25f, 0.5f );
				SetState( BotState.Thinking );
				return;
			}

			if ( _plan?.Kind == BotPlanKind.GrabCrate )
			{
				// Grabbed the nearby crate — now think and pick a target/weapon (including any new crate item)!
				_cratesGrabbedThisTurn++;
				_thinkDelay = Game.Random.Float( 0.5f, 0.95f );
				SetState( BotState.Thinking );
				return;
			}

			// Verify close-range weapons (Melee / Dynamite / Landmine) are actually in range after arriving!
			if ( !IsStillInRangeForPlan( grub ) )
			{
				ReplanFromCurrentPosition( grub, diff, isStuck: false );
			}

			PauseThen( Game.Random.Float( 0.35f, 0.75f ), BotState.Equipping, ffa );
		}
		else if ( status == NavStatus.Stuck )
		{
			input.BotAnalogMove = Vector3.Zero;
			input.SetBackflipDown( false );

			if ( _plan?.Kind == BotPlanKind.MoveToward )
			{
				_thinkDelay = Game.Random.Float( 0.25f, 0.5f );
				SetState( BotState.Thinking );
				return;
			}

			if ( _plan?.Kind == BotPlanKind.GrabCrate )
			{
				// Already marked in _attemptedCrates — let Thinking try another crate or switch to attacking.
				_thinkDelay = Game.Random.Float( 0.45f, 0.8f );
				SetState( BotState.Thinking );
				return;
			}

			ReplanFromCurrentPosition( grub, diff, isStuck: true );
			PauseThen( Game.Random.Float( 0.55f, 1.15f ), BotState.Equipping, ffa );
		}
	}

	private bool IsStillInRangeForPlan( Grub grub )
	{
		if ( _plan == null || _plan.Kind != BotPlanKind.Attack || !_plan.Equipment.IsValid() || !_plan.TargetGrub.IsValid() )
			return true;

		var weapon = _plan.Equipment.Components.Get<Weapon>();
		if ( weapon is MeleeWeapon or MultiHitMeleeWeapon )
		{
			var reach = BotBallistics.GetMeleeReach( weapon );
			var dist = Vector3.DistanceBetween( BotBallistics.GetGrubCenter( grub ), BotBallistics.GetGrubCenter( _plan.TargetGrub ) );
			return dist <= reach;
		}

		var eqName = _plan.Equipment.Data?.Name?.ToLowerInvariant() ?? "";
		if ( eqName.Contains( "dynamite" ) || eqName.Contains( "mine" ) )
		{
			var maxDist = eqName.Contains( "dynamite" ) ? 96f : 64f;
			return Vector3.DistanceBetween( grub.WorldPosition, _plan.TargetGrub.WorldPosition ) <= maxDist;
		}

		return true;
	}

	private void ReplanFromCurrentPosition( Grub grub, BotDifficultySettings diff, bool isStuck = false )
	{
		// Quick local re-solve strictly from wherever the grub ended up (standOnly = true)
		// so we never pick a melee/droppable plan meant for a distant node and fire it from here!
		_graph = TerrainNavGraph.Build( Scene, grub.WorldPosition, false, grub.GameObject );
		var localPlan = BotTactics.ChoosePlan( Scene, BotPlayer, grub, _graph, diff, isStuck, _recentWeapons, standOnly: true, allowMobilityClose: false );
		if ( localPlan != null )
		{
			_plan = new BotPlan
			{
				Kind = localPlan.Kind,
				TargetGrub = localPlan.TargetGrub,
				Equipment = localPlan.Equipment,
				Solution = localPlan.Solution,
				Behaviour = localPlan.Behaviour,
				Score = localPlan.Score
			};
			ApplyDifficultyJitter( diff );
		}
	}

	private void TickEquipping( Grub grub, FreeForAll ffa )
	{
		BotPlayer.PlayerInput.BotAnalogMove = Vector3.Zero;
		BotPlayer.PlayerInput.BotLookInput = 0f;

		if ( _plan == null || !_plan.Equipment.IsValid() )
		{
			EndTurnSafely( grub, ffa );
			return;
		}

		// Wait until grub settles on ground so weapon deploys cleanly.
		if ( !grub.PlayerController.IsGrounded && _timeInState < 1.5f )
			return;

		if ( !BotPlayer.Inventory.IsValid() )
		{
			EndTurnSafely( grub, ffa );
			return;
		}

		if ( BotPlayer.Inventory.ActiveEquipment != _plan.Equipment )
		{
			BotPlayer.Inventory.EquipItem( _plan.Equipment );
		}

		if ( _timeInState >= 0.25f )
		{
			_targetingClickSent = false;
			_homingStage2Started = false;
			_goatLaunchSent = false;
			_goatClosestEnemyDist = float.MaxValue;
			PauseThen( Game.Random.Float( 0.55f, 1.2f ), BotState.Aiming, ffa );
		}
	}

	private void TickAiming( Grub grub, PlayerInput input, FreeForAll ffa, BotDifficultySettings diff )
	{
		if ( _plan == null || !_plan.Equipment.IsValid() )
		{
			EndTurnSafely( grub, ffa );
			return;
		}

		if ( _plan.Kind == BotPlanKind.SkipTurn )
		{
			SetState( BotState.Firing );
			return;
		}

		var weapon = _plan.Equipment.Components.Get<Weapon>();
		if ( !weapon.IsValid() )
		{
			EndTurnSafely( grub, ffa );
			return;
		}

		// Optional add-on aim hook. Returning true means the hook owns this frame's aim input.
		var behaviour = _plan.Behaviour;
		if ( behaviour.IsValid() )
		{
			var hookContext = BuildRuntimeContext( grub, input, diff );

			if ( behaviour.TryTickBotAim( hookContext ) )
			{
				input.BotAnalogMove = Vector3.Zero;

				if ( hookContext.AimingComplete )
				{
					input.BotLookInput = 0f;
					PauseThen( Game.Random.Float( 0.5f, 1.0f ), BotState.Firing, ffa );
					return;
				}

				if ( _timeInState > 4f )
				{
					if ( !_warnedAddonAimTimeout )
					{
						_warnedAddonAimTimeout = true;
						Log.Warning( $"Add-on bot aim hook for '{_plan.Equipment.Data?.Name}' timed out; aborting aim and ending turn safely." );
					}

					// Holster without consuming ammo (UseAmmo only fires when TimesUsed > 0), then advance the turn.
					if ( BotPlayer.Inventory.IsValid() && weapon.TimesUsed <= 0f )
						BotPlayer.Inventory.HolsterActive();

					EndTurnSafely( grub, ffa );
				}

				return;
			}
		}

		// Cursor / Targeting tools & weapons
		if ( weapon is TargetingWeapon targeting )
		{
			input.BotAnalogMove = Vector3.Zero;
			input.BotLookInput = 0f;
			BotPlayer.SetBotMousePosition( _plan.Solution.CursorTarget );
			CameraFocusPoint = _plan.Solution.CursorTarget;

			if ( targeting.Directional && _plan.Solution.AirstrikeDirection != Vector3.Zero && targeting.Direction != _plan.Solution.AirstrikeDirection )
			{
				input.PulseFireOption();
				return;
			}

			if ( _timeInState >= 0.75f )
				PauseThen( Game.Random.Float( 0.5f, 1.0f ), BotState.Firing, ffa );
			return;
		}

		if ( weapon is TeleportTool or GirderTool )
		{
			input.BotAnalogMove = Vector3.Zero;
			input.BotLookInput = 0f;
			BotPlayer.SetBotMousePosition( _plan.Solution.CursorTarget );
			CameraFocusPoint = _plan.Solution.CursorTarget;

			if ( _timeInState >= 0.75f )
				PauseThen( Game.Random.Float( 0.5f, 1.0f ), BotState.Firing, ffa );
			return;
		}

		// Simple add-on cursor/complex weapons with a non-zero CursorTarget use generic mouse aiming.
		if ( AddonCatalog.IsAddonEquipment( _plan.Equipment.Data )
			&& weapon.FiringType is FiringType.Cursor or FiringType.Complex
			&& _plan.Solution.CursorTarget != Vector3.Zero )
		{
			input.BotAnalogMove = Vector3.Zero;
			input.BotLookInput = 0f;
			BotPlayer.SetBotMousePosition( _plan.Solution.CursorTarget );
			CameraFocusPoint = _plan.Solution.CursorTarget;

			if ( _timeInState >= 0.75f )
				PauseThen( Game.Random.Float( 0.5f, 1.0f ), BotState.Firing, ffa );
			return;
		}

		// Standard aimed weapons: face target first, then smoothly rotate LookAngles.pitch.
		var pc = grub.PlayerController;
		var desiredFacing = _plan.Solution.Facing == 0 ? 1 : _plan.Solution.Facing;
		var targetPitch = _jitteredPitch;

		// For hitscan weapons, refine aim directly from the equipped weapon's live muzzle to the target's dynamic bounds center.
		if ( weapon is HitScanWeapon && _plan.TargetGrub.IsValid() )
		{
			var liveMuzzle = weapon.GetStartPosition();
			var liveTarget = BotBallistics.GetGrubCenter( _plan.TargetGrub );
			if ( liveMuzzle != Vector3.Zero )
			{
				var liveDelta = (liveTarget - liveMuzzle).WithY( 0f );
				if ( liveDelta.Length > 4f )
				{
					desiredFacing = liveDelta.x >= 0f ? 1 : -1;
					var livePitch = BotBallistics.DirectionToControllerPitch( liveDelta.Normal, desiredFacing );
					targetPitch = (livePitch + _aimAngleNoise).Clamp( -80f, 75f );
				}
			}
		}

		if ( pc.Facing != desiredFacing )
		{
			input.BotAnalogMove = new Vector3( 0f, desiredFacing > 0 ? -0.4f : 0.4f, 0f );
			input.BotLookInput = 0f;
			return;
		}

		input.BotAnalogMove = Vector3.Zero;

		if ( SmoothAimTowardPitch( pc, input, targetPitch, diff.AimSpeedDegPerSec ) || _timeInState > 2.2f )
		{
			input.BotLookInput = 0f;
			PauseThen( Game.Random.Float( 0.5f, 1.1f ), BotState.Firing, ffa );
		}
	}

	private static bool SmoothAimTowardPitch( Systems.Pawn.Grubs.Controller.GrubPlayerController pc, PlayerInput input, float targetPitch, float speedDegPerSec )
	{
		var currentPitch = pc.LookAngles.pitch;
		var diffPitch = targetPitch - currentPitch;
		if ( MathF.Abs( diffPitch ) <= 0.5f )
		{
			input.BotLookInput = 0f;
			return true;
		}

		// In GrubPlayerController.UpdateLookAngles: LookAngles += LookInput * nextFacing, where nextFacing = (WorldRotation.z <= 0 ? -1 : 1) == -Facing.
		var nextFacing = pc.WorldRotation.z <= 0 ? -1 : 1;
		var step = MathF.Min( MathF.Abs( diffPitch ), speedDegPerSec * Time.Delta );
		input.BotLookInput = MathF.Sign( diffPitch ) * step * nextFacing;
		return false;
	}

	private void TickFiring( Grub grub, PlayerInput input, FreeForAll ffa, BotDifficultySettings diff )
	{
		if ( BotPlayer.HasFiredThisTurn )
		{
			FinishFiring( grub, ffa );
			return;
		}

		if ( _plan == null || !_plan.Equipment.IsValid() )
		{
			EndTurnSafely( grub, ffa );
			return;
		}

		var weapon = _plan.Equipment.Components.Get<Weapon>();
		if ( !weapon.IsValid() )
		{
			EndTurnSafely( grub, ffa );
			return;
		}

		// Optional add-on fire hook. Returning true means the hook owns this frame's fire input.
		var behaviour = _plan.Behaviour;
		if ( behaviour.IsValid() )
		{
			var hookContext = BuildRuntimeContext( grub, input, diff );

			if ( behaviour.TryTickBotFire( hookContext ) )
			{
				if ( hookContext.FiringComplete || BotPlayer.HasFiredThisTurn )
				{
					EndTurnSafely( grub, ffa );
					return;
				}

				if ( _timeInState > 5f )
				{
					if ( !_warnedAddonFireTimeout )
					{
						_warnedAddonFireTimeout = true;
						Log.Warning( $"Add-on bot fire hook for '{_plan.Equipment.Data?.Name}' timed out; finishing turn safely." );
					}

					EndTurnSafely( grub, ffa );
				}

				return;
			}
		}

		// 1. TargetingWeapon (Airstrike, Bunker Buster, Concrete Garry, Homing Bazooka)
		if ( weapon is TargetingWeapon targeting )
		{
			BotPlayer.SetBotMousePosition( _plan.Solution.CursorTarget );

			if ( targeting.FiringType == FiringType.Complex )
			{
				if ( !_targetingClickSent )
				{
					input.SetFireDown( true );
					_targetingClickSent = true;
				}
				else
				{
					input.SetFireDown( false );
					if ( _timeInState > 1.2f && targeting.ProjectileTarget == Vector3.Zero )
					{
						// Placement was rejected; fall back cleanly.
						FinishFiring( grub, ffa );
					}
				}
				return;
			}

			// Stage 2 for Homing Bazooka (switched to FiringType.Charged after target lock!)
			if ( targeting.FiringType == FiringType.Charged )
			{
				if ( !_homingStage2Started )
				{
					_homingStage2Started = true;
					_timeInHomingStage2 = 0f;
				}

				CameraFocusPoint = Vector3.Zero;
				var pc = grub.PlayerController;
				var desiredFacing = _plan.Solution.Facing == 0 ? 1 : _plan.Solution.Facing;
				if ( pc.Facing != desiredFacing && !targeting.IsCharging )
				{
					input.BotAnalogMove = new Vector3( 0f, desiredFacing > 0 ? -0.4f : 0.4f, 0f );
					return;
				}
				input.BotAnalogMove = Vector3.Zero;

				if ( !targeting.IsCharging && !SmoothAimTowardPitch( pc, input, _jitteredPitch, diff.AimSpeedDegPerSec ) )
				{
					if ( _timeInHomingStage2 < 3.5f )
						return;

					// Failed to reach our steep open-air launch pitch in time; abort instead of shooting into a wall.
					input.BotLookInput = 0f;
					input.SetFireDown( false );
					if ( BotPlayer.Inventory.IsValid() && targeting.TimesUsed <= 0f )
						BotPlayer.Inventory.HolsterActive();
					EndTurnSafely( grub, ffa );
					return;
				}

				input.BotLookInput = 0f;
				if ( _timeInHomingStage2 > 4f )
				{
					input.SetFireDown( false );
					EndTurnSafely( grub, ffa );
					return;
				}
				if ( targeting.CurrentCharge < _jitteredCharge )
					input.SetFireDown( true );
				else
					input.SetFireDown( false );
				return;
			}
		}

		// 2. RemoteDetonateWeapon (Goat)
		if ( weapon is RemoteDetonateWeapon remote )
		{
			if ( !_goatLaunchSent )
			{
				input.SetFireDown( true );
				_goatLaunchSent = true;
				return;
			}

			input.SetFireDown( false );

			var proj = remote.ActiveProjectile;
			if ( proj.IsValid() )
			{
				var projPos = proj.WorldPosition;
				var nearestEnemy = Scene.GetAllComponents<Grub>()
					.Where( g => g.IsValid() && g.Owner != BotPlayer && g.Health.IsValid() && g.Health.CurrentHealth > 0f )
					.Select( g => Vector3.DistanceBetween( projPos, g.WorldPosition ) )
					.DefaultIfEmpty( float.MaxValue )
					.Min();

				var nearestFriendly = Scene.GetAllComponents<Grub>()
					.Where( g => g.IsValid() && g.Owner == BotPlayer && g.Health.IsValid() && g.Health.CurrentHealth > 0f )
					.Select( g => Vector3.DistanceBetween( projPos, g.WorldPosition ) )
					.DefaultIfEmpty( float.MaxValue )
					.Min();

				if ( nearestEnemy < _goatClosestEnemyDist )
					_goatClosestEnemyDist = nearestEnemy;

				var shouldDetonate = nearestFriendly > 115f
					&& (nearestEnemy < 62f || (_goatClosestEnemyDist < 110f && nearestEnemy > _goatClosestEnemyDist + 12f));

				if ( shouldDetonate )
				{
					input.SetFireDown( true );
				}
			}
			else if ( _timeInState > 1.0f )
			{
				FinishFiring( grub, ffa );
			}
			return;
		}

		// 3. TorchWeapon (Blowtorch)
		if ( weapon is TorchWeapon )
		{
			input.SetFireDown( true );
			var dirX = _plan.Solution.Facing >= 0 ? -1f : 1f;
			input.BotAnalogMove = new Vector3( 0f, dirX, 0f );
			if ( _timeInState > 3.5f || weapon.TimesUsed >= weapon.MaxUses )
				FinishFiring( grub, ffa );
			return;
		}

		// 4. Charged weapons (Bazooka, Grenades, Petrol/Poison Bomb)
		if ( weapon.FiringType == FiringType.Charged )
		{
			input.BotAnalogMove = Vector3.Zero;
			if ( _timeInState > 5f )
			{
				input.SetFireDown( false );
				EndTurnSafely( grub, ffa );
				return;
			}
			if ( _timeInState > 4f || weapon.CurrentCharge >= _jitteredCharge )
			{
				input.SetFireDown( false );
			}
			else
			{
				input.SetFireDown( true );
			}
			return;
		}

		// 5. Continuous weapons (MRL, Flamethrower, Gas Spray)
		if ( weapon.FiringType == FiringType.Continuous )
		{
			input.SetFireDown( true );
			if ( weapon.TimesUsed >= weapon.MaxUses || _timeInState > 2.4f )
			{
				input.SetFireDown( false );
				FinishFiring( grub, ffa );
			}
			return;
		}

		// 6. Instant & Cursor weapons (Hitscan, Melee, Dynamite, Landmine, Elemental Missile, Teleporter, Smoke Break)
		if ( weapon is TeleportTool or GirderTool
			|| (AddonCatalog.IsAddonEquipment( _plan.Equipment.Data )
				&& weapon.FiringType is FiringType.Cursor or FiringType.Complex
				&& _plan.Solution.CursorTarget != Vector3.Zero) )
		{
			BotPlayer.SetBotMousePosition( _plan.Solution.CursorTarget );
		}

		// Pulse fire cleanly (supports multi-use weapons like Shotgun / Brass Knuckles).
		if ( weapon.TimeSinceLastUsed > weapon.Cooldown + 0.08f && !input.FireDown )
		{
			input.SetFireDown( true );
		}
		else
		{
			input.SetFireDown( false );
		}

		if ( weapon.TimesUsed >= weapon.MaxUses || _timeInState > 4.5f )
		{
			if ( !BotPlayer.HasFiredThisTurn )
			{
				if ( AddonCatalog.IsAddonEquipment( _plan.Equipment.Data ) && _timeInState > 4.5f && !_warnedAddonFireTimeout )
				{
					_warnedAddonFireTimeout = true;
					Log.Warning( $"Add-on bot fire for '{_plan.Equipment.Data?.Name}' timed out; finishing turn safely." );
				}

				EndTurnSafely( grub, ffa );
				return;
			}

			FinishFiring( grub, ffa );
		}
	}

	private BotWeaponRuntimeContext BuildRuntimeContext( Grub grub, PlayerInput input, BotDifficultySettings diff )
	{
		return new BotWeaponRuntimeContext
		{
			Scene = Scene,
			BotPlayer = BotPlayer,
			Shooter = grub,
			Equipment = _plan.Equipment,
			Weapon = _plan.Equipment.Components.Get<Weapon>(),
			Input = input,
			Difficulty = diff,
			Solution = _plan.Solution,
			TargetGrub = _plan.TargetGrub,
			TimeInState = _timeInState
		};
	}

	private void EndTurnSafely( Grub grub, FreeForAll ffa )
	{
		if ( _plan?.Equipment.IsValid() == true && !BotPlayer.HasFiredThisTurn )
		{
			BotPlayer.OnFired();

			if ( BaseGameMode.Current.IsValid() )
				BaseGameMode.Current.EquipmentUsed( _plan.Equipment );
		}

		FinishFiring( grub, ffa );
	}

	private void FinishFiring( Grub grub, FreeForAll ffa )
	{
		if ( _plan?.Kind == BotPlanKind.Attack && _plan.Equipment.IsValid() && _plan.Equipment.Data.IsValid() )
		{
			_recentWeapons.Add( _plan.Equipment.Data.Name );
			if ( _recentWeapons.Count > 2 )
				_recentWeapons.RemoveAt( 0 );
		}

		BotPlayer.PlayerInput.SetFireDown( false );
		BotPlayer.PlayerInput.BotAnalogMove = Vector3.Zero;
		BotPlayer.PlayerInput.BotLookInput = 0f;
		CameraFocusPoint = Vector3.Zero;
		_dangerOrigin = _plan?.Solution.Valid == true ? _plan.Solution.ImpactPoint : grub.WorldPosition;
		_retreatPlanned = false;

		// Sprint away immediately after dropping Dynamite or Landmine instead of pausing next to a live fuse!
		var firedName = _plan?.Equipment?.Data?.Name?.ToLowerInvariant() ?? "";
		if ( firedName.Contains( "dynamite" ) || firedName.Contains( "mine" ) )
		{
			SetState( BotState.Retreating );
		}
		else
		{
			PauseThen( Game.Random.Float( 0.4f, 0.75f ), BotState.Retreating, ffa );
		}
	}

	private void TickRetreating( Grub grub, PlayerInput input, BotDifficultySettings diff )
	{
		input.SetFireDown( false );
		input.BotLookInput = 0f;

		if ( !diff.AllowRetreat )
		{
			input.BotAnalogMove = Vector3.Zero;
			return;
		}

		if ( !_retreatPlanned )
		{
			_retreatPlanned = true;
			var retreatGraph = TerrainNavGraph.Build( Scene, grub.WorldPosition, diff.AllowBackflips, grub.GameObject );
			var retreatPath = BotTactics.FindRetreatPath( retreatGraph, grub.WorldPosition, _dangerOrigin );
			_navigator.SetPath( retreatPath, grub.WorldPosition );
		}

		if ( _navigator.HasPath )
		{
			var status = _navigator.Tick( grub, input, Time.Delta );
			if ( status != NavStatus.Moving )
			{
				_navigator.Clear();
				input.BotAnalogMove = Vector3.Zero;
				input.SetBackflipDown( false );
			}
		}
		else
		{
			input.BotAnalogMove = Vector3.Zero;
			input.SetBackflipDown( false );
		}
	}
}
