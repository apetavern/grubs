namespace Grubs.Systems.Particles;

/// <summary>
/// Pre-warms custom shaders, particle prefabs, and weapon VFX on the first active scene
/// so Borealis compiles their GPU pipelines immediately instead of lazily on first use.
/// </summary>
public sealed class ShaderPrewarmer : GameObjectSystem<ShaderPrewarmer>
{
	private static readonly string[] PrewarmPrefabs =
	[
		"particles/fire/fireobject.prefab",
		"particles/fire/poisonobject.prefab",
		"particles/explosion/explosion.prefab",
		"particles/explosion/poison.prefab",
		"particles/muzzleflash/muzzleflash.prefab",
		"particles/guntrace/guntrace.prefab",
		"particles/guntrace/railgun.prefab",
		"particles/blueflame/blueflame.prefab",
		"particles/fuse/sparks.prefab",
		"particles/landimpact/landing_impact.prefab",
		"particles/poison/poison_bubbles.prefab",
		"particles/smoke/smoke.prefab",
		"particles/watersplash/water_splash.prefab",
	];

	private static bool _warmedUp;

	private GameObject _root;
	private int _framesRemaining;

	public ShaderPrewarmer( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 10, TickPrewarm, "ShaderPrewarmer" );
	}

	private void TickPrewarm()
	{
		if ( _warmedUp || Scene.IsEditor || Scene != Game.ActiveScene )
			return;

		var cam = Scene.Camera;
		if ( !cam.IsValid() )
			return;

		if ( !_root.IsValid() )
		{
			StartPrewarm( cam );
			return;
		}

		// Keep the sub-pixel rig inside the camera frustum so Borealis submits draw calls.
		_root.WorldPosition = GetPrewarmPosition( cam );
		_framesRemaining--;

		if ( _framesRemaining <= 0 )
		{
			_root.Destroy();
			_root = null;
			_warmedUp = true;
		}
	}

	private static Vector3 GetPrewarmPosition( CameraComponent cam )
	{
		return cam.WorldPosition + cam.WorldRotation.Forward * MathF.Max( cam.ZNear + 4f, 16f );
	}

	private void StartPrewarm( CameraComponent cam )
	{
		_root = Scene.CreateObject();
		_root.Name = "Shader Prewarmer";
		_root.Flags = GameObjectFlags.NotNetworked;
		_root.WorldPosition = GetPrewarmPosition( cam );
		_root.WorldScale = 0.001f;

		// Match Weapon.cs ChargeGauge setup (SkinnedModelRenderer + Bloom) so the exact PSO compiles.
		var chargeGo = Scene.CreateObject();
		chargeGo.Name = "Prewarm ChargeGauge";
		chargeGo.Flags = GameObjectFlags.NotNetworked;
		chargeGo.SetParent( _root, false );
		var chargeRenderer = chargeGo.Components.Create<SkinnedModelRenderer>();
		chargeRenderer.Model = Model.Load( "particles/weaponcharge/weapon_charge.vmdl" );
		chargeRenderer.RenderOptions.Bloom = true;
		chargeRenderer.Materials.GetOriginal( 0 )?.Set( "g_flfadeamount", 0.5f );

		// Pre-warm magic missile shader.
		var missileGo = Scene.CreateObject();
		missileGo.Name = "Prewarm MagicMissile";
		missileGo.Flags = GameObjectFlags.NotNetworked;
		missileGo.SetParent( _root, false );
		var missileRenderer = missileGo.Components.Create<ModelRenderer>();
		missileRenderer.Model = Model.Load( "particles/magicmissile/magic_missile.vmdl" );

		// Pre-warm particle prefabs at sub-pixel scale with lights disabled.
		foreach ( var path in PrewarmPrefabs )
		{
			var go = GameObject.Clone( path );
			if ( !go.IsValid() )
				continue;

			go.Flags |= GameObjectFlags.NotNetworked;
			go.SetParent( _root, false );
			go.LocalPosition = Vector3.Zero;
			go.LocalScale = 1f;

			foreach ( var light in go.Components.GetAll<ParticleLightRenderer>( FindMode.EverythingInSelfAndDescendants ) )
			{
				light.Enabled = false;
			}

			foreach ( var sprite in go.Components.GetAll<ParticleSpriteRenderer>( FindMode.EverythingInSelfAndDescendants ) )
			{
				sprite.Scale = 0.0001f;
			}

			foreach ( var model in go.Components.GetAll<ParticleModelRenderer>( FindMode.EverythingInSelfAndDescendants ) )
			{
				model.Scale = 0.0001f;
			}

			if ( go.Components.Get<BeamEffect>( FindMode.EverythingInSelfAndDescendants ).IsValid() )
			{
				foreach ( var child in go.Children )
				{
					child.LocalPosition = Vector3.Right * 0.01f;
				}
			}
		}

		_framesRemaining = 20;
	}
}
