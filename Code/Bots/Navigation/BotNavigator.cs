using Grubs.Systems.Pawn;
using Grubs.Systems.Pawn.Grubs;

namespace Grubs.Bots.Navigation;

public enum NavStatus
{
	Moving,
	Arrived,
	Stuck
}

/// <summary>
/// Follows a sequence of <see cref="NavStep"/>s using real <see cref="PlayerInput"/>
/// (walking, turning, jumping, and charging/releasing backflips) with stuck detection.
/// </summary>
public sealed class BotNavigator
{
	private List<NavStep> _path = new();
	private int _stepIndex;
	private Vector3 _lastProgressPos;
	private float _stuckTimer;
	private bool _attemptedHop;
	private bool _waitingForAirborne;
	private float _bestStepDist;
	private float _noProgressTimer;
	private float _stepTimer;
	private int _lastDxSign;
	private int _directionReversals;
	private int _stepJumpAttempts;

	public bool HasPath => _stepIndex < _path.Count;

	public void SetPath( List<NavStep> path, Vector3 currentPos )
	{
		_path = path ?? new List<NavStep>();
		_stepIndex = 0;
		ResetStepTracking( currentPos );
	}

	public void Clear()
	{
		_path.Clear();
		_stepIndex = 0;
		_lastProgressPos = Vector3.Zero;
		_stuckTimer = 0f;
		_attemptedHop = false;
		_waitingForAirborne = false;
		_bestStepDist = float.PositiveInfinity;
		_noProgressTimer = 0f;
		_stepTimer = 0f;
		_lastDxSign = 0;
		_directionReversals = 0;
		_stepJumpAttempts = 0;
	}

	private void ResetStepTracking( Vector3 currentPos )
	{
		_lastProgressPos = currentPos;
		_stuckTimer = 0f;
		_attemptedHop = false;
		_waitingForAirborne = false;
		_noProgressTimer = 0f;
		_stepTimer = 0f;
		_lastDxSign = 0;
		_directionReversals = 0;
		_stepJumpAttempts = 0;
		_bestStepDist = HasPath
			? Dist2D( currentPos, _path[_stepIndex].TargetNode.Position )
			: float.PositiveInfinity;
	}

	private static float Dist2D( Vector3 a, Vector3 b )
	{
		var dx = b.x - a.x;
		var dz = b.z - a.z;
		return MathF.Sqrt( dx * dx + dz * dz );
	}

	public NavStatus Tick( Grub grub, PlayerInput input, float dt )
	{
		if ( !grub.IsValid() || !grub.PlayerController.IsValid() )
			return NavStatus.Stuck;

		if ( _stepIndex >= _path.Count )
		{
			input.BotAnalogMove = Vector3.Zero;
			input.SetBackflipDown( false );
			return NavStatus.Arrived;
		}

		var pc = grub.PlayerController;
		var pos = grub.WorldPosition;

		// Waypoint reached? Look ahead up to 4 steps so overshooting onto a later node on the path
		// advances cleanly instead of turning around to backtrack over an obstacle/indent.
		if ( pc.IsGrounded )
		{
			var maxLookahead = Math.Min( _path.Count - 1, _stepIndex + 4 );
			for ( var i = maxLookahead; i >= _stepIndex; i-- )
			{
				var nodePos = _path[i].TargetNode.Position;
				var xTol = i == _path.Count - 1 && _path[i].MoveType is NavMoveType.Walk or NavMoveType.Drop ? 12f : 20f;
				if ( MathF.Abs( nodePos.x - pos.x ) < xTol && MathF.Abs( nodePos.z - pos.z ) < 28f )
				{
					_stepIndex = i + 1;
					input.SetBackflipDown( false );

					if ( _stepIndex >= _path.Count )
					{
						input.BotAnalogMove = Vector3.Zero;
						return NavStatus.Arrived;
					}

					ResetStepTracking( pos );
					return NavStatus.Moving;
				}
			}
		}

		var step = _path[_stepIndex];
		var target = step.TargetNode.Position;
		var dx = target.x - pos.x;
		var dz = target.z - pos.z;
		var absDx = MathF.Abs( dx );
		var absDz = MathF.Abs( dz );
		var dist2D = MathF.Sqrt( dx * dx + dz * dz );

		// Progress, oscillation, and stuck detection (only while grounded and not actively charging a backflip).
		if ( pc.IsGrounded && !pc.IsChargingBackflip )
		{
			_stepTimer += dt;

			if ( dist2D < _bestStepDist - 6f )
			{
				_bestStepDist = dist2D;
				_noProgressTimer = 0f;
			}
			else
			{
				_noProgressTimer += dt;
			}

			if ( absDx > 8f )
			{
				var sign = dx > 0f ? 1 : -1;
				if ( _lastDxSign != 0 && sign != _lastDxSign )
				{
					_directionReversals++;
				}
				_lastDxSign = sign;
			}

			var maxReversals = step.MoveType is NavMoveType.Jump or NavMoveType.Backflip ? 2 : 3;
			if ( _directionReversals >= maxReversals || _noProgressTimer > 2.2f || _stepTimer > 3.5f )
			{
				input.BotAnalogMove = Vector3.Zero;
				input.SetBackflipDown( false );
				return NavStatus.Stuck;
			}

			if ( Vector3.DistanceBetween( pos, _lastProgressPos ) > 10f )
			{
				_lastProgressPos = pos;
				_stuckTimer = 0f;
			}
			else
			{
				_stuckTimer += dt;
				if ( _stuckTimer > 0.65f && !_attemptedHop && step.MoveType is NavMoveType.Walk or NavMoveType.Drop )
				{
					// Only hop over a small snag if the waypoint is far enough away that a fixed forward jump won't massively overshoot.
					if ( absDx >= 32f )
					{
						_attemptedHop = true;
						input.QueueJump();
					}
					else
					{
						input.BotAnalogMove = Vector3.Zero;
						input.SetBackflipDown( false );
						return NavStatus.Stuck;
					}
				}
				else if ( _stuckTimer > 1.45f )
				{
					input.BotAnalogMove = Vector3.Zero;
					input.SetBackflipDown( false );
					return NavStatus.Stuck;
				}
			}
		}

		// Remember: MoveInput = -1f moves +X (Facing = 1), MoveInput = +1f moves -X (Facing = -1).
		var desiredFacing = dx >= 0f ? 1 : -1;
		var moveY = dx >= 0f ? -1f : 1f;

		switch ( step.MoveType )
		{
			case NavMoveType.Backflip:
			{
				// If we're already at the target's elevation and close horizontally (e.g. landed slightly off), walk the rest.
				if ( pc.IsGrounded && !pc.IsChargingBackflip && absDx < 44f && absDz <= 18f )
				{
					input.SetBackflipDown( false );
					var speedScale = dist2D < 28f ? 0.5f : 1f;
					input.BotAnalogMove = new Vector3( 0f, moveY * speedScale, 0f );
					return NavStatus.Moving;
				}

				// Backflip launches in -Facing, so we must face AWAY from the target first.
				var awayFacing = -desiredFacing;
				if ( !pc.IsGrounded )
				{
					_waitingForAirborne = false;
					input.SetBackflipDown( false );
					input.BotAnalogMove = Vector3.Zero;
					return NavStatus.Moving;
				}

				if ( !pc.IsChargingBackflip && _stepJumpAttempts >= 2 )
				{
					input.BotAnalogMove = Vector3.Zero;
					input.SetBackflipDown( false );
					return NavStatus.Stuck;
				}

				if ( pc.Facing != awayFacing && !pc.IsChargingBackflip )
				{
					// Briefly tap movement away from target to flip Facing.
					input.BotAnalogMove = new Vector3( 0f, awayFacing > 0 ? -0.5f : 0.5f, 0f );
					input.SetBackflipDown( false );
					return NavStatus.Moving;
				}

				// Hold backflip until we reach the required charge, then release!
				input.BotAnalogMove = Vector3.Zero;
				if ( pc.BackflipCharge < step.RequiredCharge )
				{
					input.SetBackflipDown( true );
					_waitingForAirborne = true;
				}
				else
				{
					input.SetBackflipDown( false );
					if ( _waitingForAirborne )
					{
						_stepJumpAttempts++;
						_waitingForAirborne = false;
					}
				}
				return NavStatus.Moving;
			}

			case NavMoveType.Jump:
			{
				input.SetBackflipDown( false );

				// If already close horizontally on level ground (e.g. landed slightly short/past the jump node),
				// walk instead of launching another fixed-distance jump that would ping-pong over the target.
				if ( pc.IsGrounded && absDx < 44f && absDz <= 18f )
				{
					var speedScale = dist2D < 28f ? 0.5f : 1f;
					input.BotAnalogMove = new Vector3( 0f, moveY * speedScale, 0f );
					return NavStatus.Moving;
				}

				input.BotAnalogMove = new Vector3( 0f, moveY, 0f );

				if ( pc.IsGrounded && pc.Facing == desiredFacing && !_waitingForAirborne )
				{
					if ( _stepJumpAttempts >= 2 )
					{
						input.BotAnalogMove = Vector3.Zero;
						return NavStatus.Stuck;
					}

					input.QueueJump();
					_waitingForAirborne = true;
					_stepJumpAttempts++;
				}
				else if ( !pc.IsGrounded )
				{
					_waitingForAirborne = false;
				}
				return NavStatus.Moving;
			}

			case NavMoveType.Drop:
			case NavMoveType.Walk:
			default:
			{
				input.SetBackflipDown( false );
				// Slow down slightly when very close so we don't overshoot narrow ledges.
				var speedScale = dist2D < 28f ? 0.5f : 1f;
				input.BotAnalogMove = new Vector3( 0f, moveY * speedScale, 0f );
				return NavStatus.Moving;
			}
		}
	}
}
