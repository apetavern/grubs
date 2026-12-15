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

	public bool HasPath => _stepIndex < _path.Count;

	public void SetPath( List<NavStep> path, Vector3 currentPos )
	{
		_path = path ?? new List<NavStep>();
		_stepIndex = 0;
		_lastProgressPos = currentPos;
		_stuckTimer = 0f;
		_attemptedHop = false;
		_waitingForAirborne = false;
	}

	public void Clear()
	{
		_path.Clear();
		_stepIndex = 0;
		_stuckTimer = 0f;
		_attemptedHop = false;
		_waitingForAirborne = false;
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
		var step = _path[_stepIndex];
		var target = step.TargetNode.Position;
		var dx = target.x - pos.x;
		var dz = target.z - pos.z;
		var dist2D = MathF.Sqrt( dx * dx + dz * dz );

		// Waypoint reached?
		if ( pc.IsGrounded && MathF.Abs( dx ) < 18f && MathF.Abs( dz ) < 26f )
		{
			_stepIndex++;
			_stuckTimer = 0f;
			_attemptedHop = false;
			_waitingForAirborne = false;
			input.SetBackflipDown( false );

			if ( _stepIndex >= _path.Count )
			{
				input.BotAnalogMove = Vector3.Zero;
				return NavStatus.Arrived;
			}
			return NavStatus.Moving;
		}

		// Stuck detection (only while grounded and not actively charging a backflip).
		if ( pc.IsGrounded && !pc.IsChargingBackflip )
		{
			if ( Vector3.DistanceBetween( pos, _lastProgressPos ) > 10f )
			{
				_lastProgressPos = pos;
				_stuckTimer = 0f;
				_attemptedHop = false;
			}
			else
			{
				_stuckTimer += dt;
				if ( _stuckTimer > 0.65f && !_attemptedHop )
				{
					_attemptedHop = true;
					input.QueueJump();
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
				// Backflip launches in -Facing, so we must face AWAY from the target first.
				var awayFacing = -desiredFacing;
				if ( !pc.IsGrounded )
				{
					_waitingForAirborne = false;
					input.SetBackflipDown( false );
					input.BotAnalogMove = Vector3.Zero;
					return NavStatus.Moving;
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
				}
				return NavStatus.Moving;
			}

			case NavMoveType.Jump:
			{
				input.SetBackflipDown( false );
				input.BotAnalogMove = new Vector3( 0f, moveY, 0f );

				if ( pc.IsGrounded && pc.Facing == desiredFacing && !_waitingForAirborne )
				{
					input.QueueJump();
					_waitingForAirborne = true;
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
