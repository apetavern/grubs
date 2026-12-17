using System;
using System.Collections.Generic;
using Sandbox.Utility;

namespace Sandbox.Sdf;

/// <summary>
/// A 2D SDF generated from the alpha channel of a texture: alpha &gt;= 128 is solid, lower alpha is air.
/// A signed Euclidean distance field is precomputed in pixel space so the coarse SDF chunk grid can
/// reconstruct the silhouette accurately (unlike using <see cref="TextureSdf"/> on raw alpha, which
/// has no gradient and snaps the contour to chunk-grid midpoints).
/// </summary>
public readonly struct AlphaMaskSdf : ISdf2D
{
	/// <summary>Maximum distance, in world units, encoded by the distance field. Matches the map layer's MaxDistance.</summary>
	private const float MaxDistance = 64f;

	private readonly Texture _texture;
	private readonly Vector2 _worldSize;
	private readonly Vector2 _worldOffset;
	private readonly float _texelSize;
	private readonly int _pad;
	private readonly int _paddedWidth;
	private readonly int _paddedHeight;
	private readonly float[] _samples;

	/// <summary>
	/// Creates an alpha-mask SDF from <paramref name="texture"/> with the given world width.
	/// </summary>
	public AlphaMaskSdf( Texture texture, float worldWidth )
		: this(
			texture,
			texture is not null
				? new Vector2( worldWidth, worldWidth * texture.Height / Math.Max( texture.Width, 1 ) )
				: new Vector2( worldWidth, worldWidth ),
			Vector2.Zero )
	{
	}

	private AlphaMaskSdf( Texture texture, Vector2 worldSize, Vector2 worldOffset )
	{
		_texture = texture;
		_worldSize = worldSize;
		_worldOffset = worldOffset;

		if ( texture is null || texture.Width <= 0 || texture.Height <= 0 || texture.ResourceId == 0 )
		{
			_texelSize = 1f;
			_pad = 0;
			_paddedWidth = 0;
			_paddedHeight = 0;
			_samples = Array.Empty<float>();
			return;
		}

		var width = texture.Width;
		var height = texture.Height;
		_texelSize = worldSize.x / width;

		// Pad by slightly more than MaxDistance so points just outside the image still get a real distance.
		var pad = Math.Max( 2, (int)MathF.Ceiling( MaxDistance / _texelSize ) + 2 );
		_pad = pad;
		_paddedWidth = width + pad * 2;
		_paddedHeight = height + pad * 2;

		var colors = texture.GetPixels();
		var solid = new bool[_paddedWidth * _paddedHeight];

		for ( var y = 0; y < height; ++y )
		{
			var src = y * width;
			var dst = (y + pad) * _paddedWidth + pad;

			for ( var x = 0; x < width; ++x )
				solid[dst + x] = colors[src + x].a >= 128;
		}

		var distToSolid = new float[solid.Length];
		var distToAir = new float[solid.Length];

		for ( var i = 0; i < solid.Length; ++i )
		{
			distToSolid[i] = solid[i] ? 0f : 1e6f;
			distToAir[i] = solid[i] ? 1e6f : 0f;
		}

		Chamfer( distToSolid, _paddedWidth, _paddedHeight );
		Chamfer( distToAir, _paddedWidth, _paddedHeight );

		_samples = new float[solid.Length];

		for ( var i = 0; i < solid.Length; ++i )
		{
			// Boundary lies halfway between the nearest solid and air pixel centers.
			var pixelDistance = solid[i] ? -(distToAir[i] - 0.5f) : (distToSolid[i] - 0.5f);
			_samples[i] = Math.Clamp( pixelDistance * _texelSize, -MaxDistance, MaxDistance );
		}
	}

	/// <summary>Two-pass chamfer distance transform: distance in pixels to the nearest zero cell.</summary>
	private static void Chamfer( float[] dist, int width, int height )
	{
		const float straight = 1f;
		const float diagonal = 1.41421356f;

		for ( var y = 0; y < height; ++y )
		{
			var row = y * width;

			for ( var x = 0; x < width; ++x )
			{
				var i = row + x;
				var v = dist[i];

				if ( v <= 0f )
					continue;

				if ( x > 0 )
					v = MathF.Min( v, dist[i - 1] + straight );

				if ( y > 0 )
				{
					v = MathF.Min( v, dist[i - width] + straight );

					if ( x > 0 )
						v = MathF.Min( v, dist[i - width - 1] + diagonal );

					if ( x < width - 1 )
						v = MathF.Min( v, dist[i - width + 1] + diagonal );
				}

				dist[i] = v;
			}
		}

		for ( var y = height - 1; y >= 0; --y )
		{
			var row = y * width;

			for ( var x = width - 1; x >= 0; --x )
			{
				var i = row + x;
				var v = dist[i];

				if ( v <= 0f )
					continue;

				if ( x < width - 1 )
					v = MathF.Min( v, dist[i + 1] + straight );

				if ( y < height - 1 )
				{
					v = MathF.Min( v, dist[i + width] + straight );

					if ( x < width - 1 )
						v = MathF.Min( v, dist[i + width + 1] + diagonal );

					if ( x > 0 )
						v = MathF.Min( v, dist[i + width - 1] + diagonal );
				}

				dist[i] = v;
			}
		}
	}

	/// <inheritdoc />
	public Rect Bounds => new( _worldOffset, _worldSize );

	/// <inheritdoc />
	public float this[Vector2 pos]
	{
		get
		{
			if ( _samples is null || _samples.Length == 0 )
				return float.PositiveInfinity;

			var local = pos - _worldOffset;

			// Padded grid coordinates; row 0 is the top row of the image.
			var fx = local.x / _texelSize - 0.5f + _pad;
			var fy = (_worldSize.y - local.y) / _texelSize - 0.5f + _pad;

			if ( float.IsNaN( fx ) || float.IsNaN( fy ) )
				return float.PositiveInfinity;

			if ( fx < -1f || fy < -1f || fx > _paddedWidth || fy > _paddedHeight )
				return MaxDistance;

			fx = Math.Clamp( fx, 0f, _paddedWidth - 1f );
			fy = Math.Clamp( fy, 0f, _paddedHeight - 1f );

			var x0 = (int)fx;
			var y0 = (int)fy;
			var x1 = Math.Min( x0 + 1, _paddedWidth - 1 );
			var y1 = Math.Min( y0 + 1, _paddedHeight - 1 );
			var tx = fx - x0;
			var ty = fy - y0;

			var s0 = _samples[x0 + y0 * _paddedWidth];
			var s1 = _samples[x1 + y0 * _paddedWidth];
			var s2 = _samples[x0 + y1 * _paddedWidth];
			var s3 = _samples[x1 + y1 * _paddedWidth];

			return (s0 * (1f - tx) + s1 * tx) * (1f - ty) + (s2 * (1f - tx) + s3 * tx) * ty;
		}
	}

	public void WriteRaw( ref ByteStream writer, Dictionary<TypeDescription, int> sdfTypes )
	{
		writer.Write( _texture?.ResourcePath ?? "" );
		writer.Write( _worldSize );
		writer.Write( _worldOffset );
	}

	public static AlphaMaskSdf ReadRaw( ref ByteStream reader, IReadOnlyDictionary<int, SdfReader<ISdf2D>> sdfTypes )
	{
		return new AlphaMaskSdf(
			Texture.Load( reader.Read<string>() ),
			reader.Read<Vector2>(),
			reader.Read<Vector2>() );
	}
}
