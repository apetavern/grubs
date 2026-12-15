namespace Grubs.Systems.Pawn;

/// <summary>
/// Unified input facade on <see cref="Player"/>.
/// For human players, delegates directly to <see cref="Sandbox.Input"/>.
/// For bots, exposes virtual input state driven by BotBrain with clean Pressed/Released edge detection.
/// </summary>
public sealed class PlayerInput
{
	private readonly Player _player;

	private bool _fireDown;
	private bool _prevFireDown;
	private bool _fireOptionQueued;
	private bool _jumpQueued;
	private bool _backflipDown;
	private float _mouseWheelY;

	public Vector3 BotAnalogMove { get; set; }
	public float BotLookInput { get; set; }

	public PlayerInput( Player player )
	{
		_player = player;
	}

	private bool IsBot => _player.IsValid() && _player.IsBot;

	/// <summary>
	/// Called once per frame by BotBrain before writing this frame's virtual inputs.
	/// </summary>
	public void BeginBotFrame()
	{
		_prevFireDown = _fireDown;
		_fireOptionQueued = false;
		_mouseWheelY = 0f;
	}

	public void SetFireDown( bool down ) => _fireDown = down;

	public void PulseFireOption() => _fireOptionQueued = true;

	public void QueueJump() => _jumpQueued = true;

	public void SetBackflipDown( bool down ) => _backflipDown = down;

	public void SetMouseWheelY( float delta ) => _mouseWheelY = delta;

	public void ResetBotInputs()
	{
		_fireDown = false;
		_prevFireDown = false;
		_fireOptionQueued = false;
		_jumpQueued = false;
		_backflipDown = false;
		_mouseWheelY = 0f;
		BotAnalogMove = Vector3.Zero;
		BotLookInput = 0f;
	}

	/// <summary>
	/// Consumes a queued jump press inside OnFixedUpdate so jumps are never missed between render frames.
	/// </summary>
	public bool ConsumeJumpPressed()
	{
		if ( !IsBot )
			return Input.Pressed( "jump" );

		if ( !_jumpQueued )
			return false;

		_jumpQueued = false;
		return true;
	}

	public bool FireDown => IsBot ? _fireDown : Input.Down( "fire" );
	public bool FirePressed => IsBot ? (_fireDown && !_prevFireDown) : Input.Pressed( "fire" );
	public bool FireReleased => IsBot ? (!_fireDown && _prevFireDown) : Input.Released( "fire" );
	public bool FireOptionPressed => IsBot ? _fireOptionQueued : Input.Pressed( "fire_option" );
	public bool BackflipDown => IsBot ? _backflipDown : Input.Down( "backflip" );
	public Vector3 AnalogMove => IsBot ? BotAnalogMove : Input.AnalogMove;
	public float MouseWheelY => IsBot ? _mouseWheelY : Input.MouseWheel.y;
}
