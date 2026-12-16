// gr_map_terrain: world-projected add-on map image with scorch overlay (standalone module for Borealis.Vulkan).

// HEADER: Description = "";

#include "sbox/pass.slangh"

Mode( Forward );
Mode( Depth );
Mode( ToolsShadingComplexity, "tools_shading_complexity.shader" );
#include "common/features.hlsl"

#ifndef S_ALPHA_TEST
#define S_ALPHA_TEST 0
#endif
#ifndef S_TRANSLUCENT
#define S_TRANSLUCENT 0
#endif

#include "common/shared.hlsl"
#include "procedural.hlsl"

#define S_UV2 1

struct VertexInput
{
	#include "common/vertexinput.hlsl"
	float4 vColor : COLOR0 < Semantic( Color ); >;
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
	float3 vPositionOs : TEXCOORD14;
	float3 vNormalOs : TEXCOORD15;
	float4 vTangentUOs_flTangentVSign : TANGENT	< Semantic( TangentU_SignV ); >;
	float4 vColor : COLOR0;
	float4 vTintColor : COLOR1;
	#if ( PROGRAM == VFX_PROGRAM_PS )
		bool vFrontFacing : SV_IsFrontFace;
	#endif
};

#if ( PROGRAM == VFX_PROGRAM_VS )
#include "common/vertex.hlsl"

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput i = ProcessVertex( v );
	i.vPositionOs = v.vPositionOs.xyz;
	i.vColor = v.vColor;

	ExtraShaderData_t extraShaderData = GetExtraPerInstanceShaderData( v.nInstanceTransformID );
	i.vTintColor = extraShaderData.vTint;

	VS_DecodeObjectSpaceNormalAndTangent( v, i.vNormalOs, i.vTangentUOs_flTangentVSign );
	return FinalizeVertex( i );
}

#endif // VS

#if ( PROGRAM == VFX_PROGRAM_PS )
#include "common/pixel.hlsl"
RenderState( CullMode, F_RENDER_BACKFACES ? NONE : DEFAULT );

SamplerState g_sSampler0 < Filter( ANISO ); AddressU( CLAMP ); AddressV( CLAMP ); >;
SamplerState g_sSampler1 < Filter( ANISO ); AddressU( CLAMP ); AddressV( CLAMP ); >;

Texture2D g_tMap < Attribute( "MapTexture" ); SrgbRead( True ); >;
Texture2D g_tScorchLayer < Attribute( "ScorchLayer" ); >;

float4 g_vMapParams < Attribute( "MapParams" ); Default4( 0.0, 0.0, 2048.0, 1024.0 ); >;
float4 g_vMapTint < Attribute( "MapTint" ); Default4( 1.0, 1.0, 1.0, 1.0 ); >;
float4 g_vScorchLayer_Params < Attribute( "ScorchLayer_Params" ); Default4( 0.0, 0.0, 1.0, 64.0 ); >;
float g_flScorchBlendDistance < UiGroup( "Scorch,10/,0/10" ); Default1( 32 ); Range1( 0, 256 ); >;

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	Material m = Material::Init( i );
	m.Albedo = float3( 1, 1, 1 );
	m.Normal = float3( 0, 0, 1 );
	m.Roughness = 1;
	m.Metalness = 0;
	m.AmbientOcclusion = 1;
	m.TintMask = 1;
	m.Opacity = 1;
	m.Emission = float3( 0, 0, 0 );
	m.Transmission = 0;

	// World-projected map image: image left = -X, right = +X, top = +Z, bottom = base z = -64.
	float3 worldPos = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
	float2 mapUv = float2(
		(worldPos.x - g_vMapParams.x) / max( g_vMapParams.z, 0.0001 ),
		1.0 - (worldPos.z - g_vMapParams.y) / max( g_vMapParams.w, 0.0001 ) );
	float4 mapSample = Tex2DS( g_tMap, g_sSampler0, mapUv );
	float3 baseColour = mapSample.rgb * g_vMapTint.rgb;

	// Scorch layer sampled in chunk-local SDF space, matching the built-in terrain shaders.
	float2 scorchUv = g_vScorchLayer_Params.xy + g_vScorchLayer_Params.z * i.vPositionOs.xy;
	float4 scorchSample = Tex2DS( g_tScorchLayer, g_sSampler1, scorchUv );
	float scorchAmount = saturate( (scorchSample.r - 0.5) * g_vScorchLayer_Params.a * (g_vScorchLayer_Params.a / max( g_flScorchBlendDistance, 0.0001 )) * -0.5 );
	float3 scorchedColour = lerp( baseColour, baseColour * 0.22 + float3( 0.02, 0.015, 0.01 ), scorchAmount );

	m.Albedo = scorchedColour;
	m.Normal = TransformNormal( m.Normal, i.vNormalWs, i.vTangentUWs, i.vTangentVWs );
	m.Roughness = saturate( lerp( 0.9, 1.0, scorchAmount ) );
	m.Metalness = 0;
	m.AmbientOcclusion = 1;
	m.Opacity = 1;

	m.WorldTangentU = i.vTangentUWs;
	m.WorldTangentV = i.vTangentVWs;
	m.TextureCoords = i.vTextureCoords.xy;

	return ShadingModelStandard::Shade( m );
}

#endif // PS
