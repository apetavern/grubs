namespace Grubs.Equipment.Tools;

public sealed class JetpackTool : Tool
{
	/// <summary>
	/// Forward/Back flame
	/// </summary>
	[Property] public GameObject FBFlame { get; set; }

	/// <summary>
	/// Up/Down flame 1
	/// </summary>
	[Property] public GameObject UDFlame1 { get; set; }

	/// <summary>
	/// Up/Down flame 2
	/// </summary>
	[Property] public GameObject UDFlame2 { get; set; }

	[Sync] private float Volume { get; set; }
	[Sync] private float ForwardBackFlameScale { get; set; }
	[Sync] private float UpDownFlameScale { get; set; }
	[Sync] private bool ShouldAnimate { get; set; }

	private float _jetpackDir;
	private SoundHandle _jetSound;

	public override void OnHolster()
	{
		base.OnHolster();

		if ( Equipment.IsValid() && Equipment.Grub.IsValid() && Equipment.Grub.Animator.IsValid() )
			Equipment.Grub.Animator.IsOnJetpack = false;

		if ( FBFlame.IsValid() ) FBFlame.Enabled = false;
		if ( UDFlame1.IsValid() ) UDFlame1.Enabled = false;
		if ( UDFlame2.IsValid() ) UDFlame2.Enabled = false;
		StopEffects();
	}

	public override void FireFinished()
	{
		base.FireFinished();

		if ( Equipment.IsValid() && Equipment.Grub.IsValid() && Equipment.Grub.Animator.IsValid() )
			Equipment.Grub.Animator.IsOnJetpack = false;

		if ( FBFlame.IsValid() ) FBFlame.Enabled = false;
		if ( UDFlame1.IsValid() ) UDFlame1.Enabled = false;
		if ( UDFlame2.IsValid() ) UDFlame2.Enabled = false;
		StopEffects();
	}

	public void AnimateFlames()
	{
		if ( !Equipment.IsValid()
		     || !Equipment.Model.IsValid()
		     || !Equipment.Grub.IsValid()
		     || !Equipment.Grub.CharacterController.IsValid()
		     || !Equipment.Grub.PlayerController.IsValid() )
			return;
		
		if ( !Equipment.Model.Active )
			return;

		if ( _jetSound.IsValid() )
			_jetSound.Volume = Volume;

		var characterController = Equipment.Grub.CharacterController;

		if ( !IsProxy )
		{
			ForwardBackFlameScale = MathF.Abs( Equipment.Grub.PlayerController.MoveInput * 0.4f );
			UpDownFlameScale = MathF.Abs( Equipment.Grub.PlayerController.LookInput * 0.4f );
		}

		var middleFlame = GetAttachmentOrDefault( "jet_middle" );
		var leftFlame = GetAttachmentOrDefault( "jet_left" );
		var rightFlame = GetAttachmentOrDefault( "jet_right" );

		if ( FBFlame.IsValid() )
		{
			FBFlame.Enabled = true;
			FBFlame.WorldPosition = middleFlame.Position + characterController.Velocity * Time.Delta;
			FBFlame.WorldRotation = middleFlame.Rotation;
			FBFlame.WorldScale = MathX.Lerp( FBFlame.WorldScale.x, ForwardBackFlameScale, Time.Delta * 5f );
		}

		if ( UDFlame1.IsValid() )
		{
			UDFlame1.Enabled = true;
			UDFlame1.WorldPosition = leftFlame.Position + characterController.Velocity / 100f;
			UDFlame1.WorldRotation = leftFlame.Rotation;
			UDFlame1.WorldScale = MathX.Lerp( UDFlame1.WorldScale.x, UpDownFlameScale, Time.Delta * 5f );
		}

		if ( UDFlame2.IsValid() )
		{
			UDFlame2.Enabled = true;
			UDFlame2.WorldPosition = rightFlame.Position + characterController.Velocity / 100f;
			UDFlame2.WorldRotation = rightFlame.Rotation;
			UDFlame2.WorldScale = MathX.Lerp( UDFlame2.WorldScale.x, UpDownFlameScale, Time.Delta * 5f );
		}

		if ( _jetSound.IsValid() )
			_jetSound.Position = Equipment.Grub.WorldPosition;
	}

	private Transform GetAttachmentOrDefault( string name )
	{
		if ( !Equipment.Model.IsValid() )
			return Transform.World;
		
		var transformNullable = Equipment.Model.GetAttachment( name );
		return transformNullable ?? Transform.World;
	}

	protected override void OnUpdate()
	{
		if ( !Equipment.IsValid() )
			return;
		
		if ( !IsProxy )
			ShouldAnimate = Equipment.Deployed && IsFiring;

		if ( ShouldAnimate )
			AnimateFlames();

		if ( !IsProxy && TimesUsed >= MaxUses && IsFiring )
			FireFinished();

		base.OnUpdate();
	}

	protected override void HandleComplexFiringInput()
	{
		base.HandleComplexFiringInput();

		if ( !Equipment.IsValid() || !Equipment.Grub.IsValid()
		     || !Equipment.Grub.CharacterController.IsValid()
		     || !Equipment.Grub.Animator.IsValid() )
			return;

		var input = OwnerInput;
		if ( (input?.FirePressed ?? Input.Pressed( "fire" )) && !IsFiring )
		{
			FireEffects();
			IsFiring = true;
		}

		if ( IsFiring )
		{
			var analogMove = input?.AnalogMove ?? Input.AnalogMove;
			var characterController = Equipment.Grub.CharacterController;
			var animator = Equipment.Grub.Animator;
			animator.IsOnJetpack = true;

			_jetpackDir = Vector3.Dot( new Vector3( -analogMove.y, 0, 0 ), characterController.Velocity.Normal );
			Volume = (analogMove.Length + 0.1f) * 0.5f;

			if ( analogMove.x > 0 && characterController.IsOnGround )
			{
				characterController.ReleaseFromGround();
			}

			if ( !characterController.IsOnGround )
			{
				TimesUsed += Time.Delta * analogMove.Length;
				UpdateRotation();
				characterController.Accelerate( new Vector3( -analogMove.y, 0, 0.75f + analogMove.x * 1.5f ) * 72f );
				characterController.CurrentGroundAngle = 0;
			}
			else
			{
				_jetpackDir = 0;
			}

			animator.JetpackDir = _jetpackDir;
		}
	}

	private void UpdateRotation()
	{
		if ( !Equipment.IsValid() || !Equipment.Grub.IsValid()
		     || !Equipment.Grub.CharacterController.IsValid()
		     || !Equipment.Grub.PlayerController.IsValid() )
			return;

		var characterController = Equipment.Grub.CharacterController;
		Rotation targetRotation = -characterController.Velocity.x switch
		{
			<= -1 => Equipment.Grub.WorldRotation.Angles().WithYaw( 0 ),
			>= 1 => Equipment.Grub.WorldRotation.Angles().WithYaw( 180 ),
			_ => Equipment.Grub.WorldRotation
		};

		Equipment.Grub.WorldRotation = Rotation.Lerp( Equipment.Grub.WorldRotation, targetRotation, Time.Delta * 5f );
		Equipment.Grub.PlayerController.Facing = targetRotation.y <= 0 ? 1 : -1;
	}

	[Rpc.Broadcast]
	private void FireEffects() => _jetSound = Sound.Play( "thrust" );

	[Rpc.Broadcast]
	private void StopEffects() => _jetSound?.Stop();

	protected override void OnDestroy()
	{
		base.OnDestroy();
		if ( _jetSound.IsValid() )
			_jetSound.Stop();
	}
}
