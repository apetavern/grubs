using Grubs.Systems.Wind;

namespace Grubs.Helpers;

/// <summary>
/// Drives the parachute model's three morph targets ("folded", "poof", "flutter")
/// and subtle wind/velocity sway across deploy, glide, and collapse phases.
/// </summary>
[Title( "Grubs - Parachute Visual" ), Category( "Grubs" )]
public sealed class ParachuteVisual : Component
{
	public enum VisualState
	{
		Stowed,
		Deploying,
		Gliding,
		Collapsing
	}

	[Property] public SkinnedModelRenderer Renderer { get; set; }

	/// <summary>
	/// Optional horizontal velocity (world X) fed by owner to lean the canopy gently into drift/steering.
	/// </summary>
	public float HorizontalVelocity { get; set; }

	public VisualState State { get; private set; } = VisualState.Stowed;
	public bool IsVisible => State != VisualState.Stowed;

	private float _stateTime;
	private float _flutterPhase;
	private float _foldedWeight = 1f;
	private float _poofWeight;
	private float _flutterWeight;
	private bool _destroyOnCollapse;
	private float _currentTilt;
	private Rotation _baseLocalRotation = Rotation.Identity;
	private bool _capturedBaseRotation;

	private const float DeployDuration = 0.55f;
	private const float CollapseDuration = 0.42f;

	protected override void OnAwake()
	{
		if ( !Renderer.IsValid() )
			Renderer = Components.Get<SkinnedModelRenderer>();

		_flutterPhase = Game.Random.Float( 0f, MathF.PI * 2f );
		CaptureBaseRotation();
	}

	protected override void OnStart()
	{
		if ( !Renderer.IsValid() )
			Renderer = Components.Get<SkinnedModelRenderer>();

		CaptureBaseRotation();

		if ( Renderer.IsValid() )
			Renderer.UseAnimGraph = false;

		ApplyMorphs();
	}

	private void CaptureBaseRotation()
	{
		if ( _capturedBaseRotation || !GameObject.IsValid() )
			return;

		_baseLocalRotation = GameObject.LocalRotation;
		_capturedBaseRotation = true;
	}

	public void BeginDeploy()
	{
		if ( !Renderer.IsValid() )
			Renderer = Components.Get<SkinnedModelRenderer>();

		if ( Renderer.IsValid() )
		{
			Renderer.UseAnimGraph = false;
			Renderer.Enabled = true;
		}

		State = VisualState.Deploying;
		_stateTime = 0f;
		_destroyOnCollapse = false;
		_foldedWeight = 1f;
		_poofWeight = 0f;
		_flutterWeight = 0f;
		ApplyMorphs();
	}

	public void BeginCollapse( bool destroyOnComplete = false, float startFolded = -1f, float startPoof = -1f, float startFlutter = -1f )
	{
		if ( !Renderer.IsValid() )
			Renderer = Components.Get<SkinnedModelRenderer>();

		if ( Renderer.IsValid() )
		{
			Renderer.UseAnimGraph = false;
			Renderer.Enabled = true;
		}

		if ( startFolded >= 0f ) _foldedWeight = startFolded;
		if ( startPoof >= 0f ) _poofWeight = startPoof;
		if ( startFlutter >= 0f ) _flutterWeight = startFlutter;

		State = VisualState.Collapsing;
		_stateTime = 0f;
		_destroyOnCollapse = destroyOnComplete;
		ApplyMorphs();
	}

	public void HideImmediate()
	{
		State = VisualState.Stowed;
		_stateTime = 0f;
		_foldedWeight = 1f;
		_poofWeight = 0f;
		_flutterWeight = 0f;
		_currentTilt = 0f;
		ApplyMorphs();

		if ( Renderer.IsValid() )
			Renderer.Enabled = false;
	}

	public (float Folded, float Poof, float Flutter) GetCurrentWeights() => (_foldedWeight, _poofWeight, _flutterWeight);

	protected override void OnUpdate()
	{
		if ( !Renderer.IsValid() )
			return;

		if ( State == VisualState.Stowed )
			return;

		_stateTime += Time.Delta;

		var windForce = WindSystem.Instance.IsValid() && WindSystem.Instance.WindEnabled
			? WindSystem.Instance.WindForce
			: 0f;
		var windMagnitude = MathF.Abs( windForce );

		switch ( State )
		{
			case VisualState.Deploying:
			{
				// Fast snap open (0..0.28s) with dramatic billowing poof overshoot (0.15..0.55s).
				var openT = (_stateTime / 0.28f).Clamp( 0f, 1f );
				var easeOutOpen = 1f - MathF.Pow( 1f - openT, 3f );
				_foldedWeight = 1f - easeOutOpen;

				var fullT = (_stateTime / DeployDuration).Clamp( 0f, 1f );
				if ( fullT < 0.5f )
				{
					var billowT = fullT / 0.5f;
					_poofWeight = MathF.Sin( billowT * MathF.PI * 0.5f );
				}
				else
				{
					var settleT = (fullT - 0.5f) / 0.5f;
					_poofWeight = MathX.Lerp( 1f, 0.22f, settleT * settleT );
				}

				_flutterWeight = MathX.Lerp( 0f, 0.35f, fullT );

				if ( _stateTime >= DeployDuration )
				{
					State = VisualState.Gliding;
					_stateTime = 0f;
				}
				break;
			}

			case VisualState.Gliding:
			{
				_foldedWeight = 0f;

				var flutterSpeed = 7.5f + windMagnitude * 2.2f + MathF.Min( MathF.Abs( HorizontalVelocity ) * 0.02f, 3f );
				_flutterPhase += Time.Delta * flutterSpeed;

				_flutterWeight = 0.5f + 0.5f * MathF.Sin( _flutterPhase );
				_poofWeight = 0.2f + 0.14f * MathF.Sin( _flutterPhase * 0.45f + 1.1f ) + MathF.Min( windMagnitude * 0.06f, 0.2f );
				break;
			}

			case VisualState.Collapsing:
			{
				var t = (_stateTime / CollapseDuration).Clamp( 0f, 1f );
				var easeIn = t * t;
				_foldedWeight = MathX.Lerp( _foldedWeight, 1f, MathF.Min( 1f, Time.Delta * 10f + easeIn * 0.35f ) );
				_poofWeight = MathX.Lerp( _poofWeight, 0f, MathF.Min( 1f, Time.Delta * 12f ) );
				_flutterWeight = MathX.Lerp( _flutterWeight, 0f, MathF.Min( 1f, Time.Delta * 12f ) );

				if ( _stateTime >= CollapseDuration )
				{
					if ( _destroyOnCollapse )
					{
						GameObject.Destroy();
						return;
					}

					HideImmediate();
					return;
				}
				break;
			}
		}

		// Subtle tilt on standalone visuals (not bone-merged equipment whose root follows the grub).
		if ( Renderer.BoneMergeTarget is null && GameObject.IsValid() )
		{
			var targetTilt = ((HorizontalVelocity * 0.065f) + (windForce * 2.8f)).Clamp( -14f, 14f );
			if ( State == VisualState.Collapsing )
				targetTilt = 0f;

			_currentTilt = MathX.Lerp( _currentTilt, targetTilt, Time.Delta * 6f );
			GameObject.LocalRotation = _baseLocalRotation * Rotation.FromPitch( _currentTilt );
		}

		ApplyMorphs();
	}

	private void ApplyMorphs()
	{
		if ( !Renderer.IsValid() )
			return;

		Renderer.Morphs.Set( "folded", _foldedWeight.Clamp( 0f, 1f ) );
		Renderer.Morphs.Set( "poof", _poofWeight.Clamp( 0f, 1f ) );
		Renderer.Morphs.Set( "flutter", _flutterWeight.Clamp( 0f, 1f ) );
	}

	/// <summary>
	/// Spawns a short-lived local parachute visual that plays the collapse morph animation
	/// at the given world transform and destroys itself once folded shut.
	/// </summary>
	public static void SpawnCollapseGhost( Scene scene, string modelPath, Vector3 worldPos, Rotation worldRot, float folded, float poof, float flutter )
	{
		if ( !scene.IsValid() )
			return;

		var ghost = scene.CreateObject();
		ghost.Name = "Parachute Collapse Ghost";
		ghost.Flags = GameObjectFlags.NotNetworked;
		ghost.WorldPosition = worldPos;
		ghost.WorldRotation = worldRot;

		var smr = ghost.Components.Create<SkinnedModelRenderer>();
		smr.Model = Model.Load( modelPath );
		smr.UseAnimGraph = false;

		var visual = ghost.Components.Create<ParachuteVisual>();
		visual.Renderer = smr;
		visual.BeginCollapse( destroyOnComplete: true, startFolded: folded, startPoof: poof, startFlutter: flutter );
	}
}
