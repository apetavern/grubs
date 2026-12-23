namespace Grubs.Terrain;

[Title( "World - Water" ), Category( "Grubs" )]
public sealed class Water : Component
{
	[Property] public int Resolution { get; set; } = 100;
	[Property] public int EdgeLength { get; set; } = 50;
	[Property] public Material Material { get; set; }

	protected override void OnStart()
	{
		var mesh = new Mesh();

		var vertices = new List<SimpleVertex>();
		var indices = new List<int>();

		var res = Math.Max( 2, Resolution );

		for ( var y = 0; y < res; y++ )
		{
			for ( var x = 0; x < res; x++ )
			{
				var i = x + y * res;
				var p = new Vector2( x, y ) / (res - 1);
				var point = Vector3.Up + (p.x - 0.5f) * EdgeLength * Vector3.Forward +
				            (p.y - 0.5f) * EdgeLength * Vector3.Left;
				vertices.Add( new SimpleVertex( point, Vector3.Up, Vector3.Forward, new Vector2( 0f ) ) );

				if ( x != res - 1 && y != res - 1 )
				{
					indices.Add( i );
					indices.Add( i + res + 1 );
					indices.Add( i + res );
					indices.Add( i );
					indices.Add( i + 1 );
					indices.Add( i + res + 1 );
				}
			}
		}

		mesh.CreateVertexBuffer( vertices.Count, SimpleVertex.Layout, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );

		var builder = new ModelBuilder();
		var model = builder.AddMesh( mesh )
			.AddCollisionMesh( vertices.Select( v => v.position ).ToArray(), indices.ToArray() )
			.Create();

		var mr = Components.GetOrCreate<ModelRenderer>();
		mr.Model = model;
		mr.SetMaterial( Material );
		mr.Enabled = true;
	}

	protected override void OnPreRender()
	{
		var mr = GameObject.Components.Get<ModelRenderer>();
		if ( !mr.IsValid() )
			return;

		var sceneObject = mr.SceneObject;
		if ( !sceneObject.IsValid() )
			return;

		sceneObject.Flags.IsTranslucent = true;
		sceneObject.Flags.IsOpaque = false;
	}
}
