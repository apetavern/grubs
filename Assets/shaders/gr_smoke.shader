// gr_smoke: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).

// HEADER: Description = "";

#include "sbox/pass.slangh"

Mode( Forward );
Mode( Depth );
Mode( ToolsShadingComplexity, "tools_shading_complexity.shader" );
#include "common/features.hlsl"

#ifndef S_ALPHA_TEST
#define S_ALPHA_TEST 1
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
	
float4 g_vColour < UiType( Color ); UiGroup( "Colour,0/,0/0" ); Default4( 1.00, 1.00, 1.00, 1.00 ); >;
float g_flVoronoiSpeed < UiGroup( ",0/,0/0" ); Default1( 1 ); Range1( 0, 25 ); >;
float g_flCellDensity < UiGroup( ",0/,0/0" ); Default1( 4 ); Range1( 0, 100 ); >;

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
	
	float4 l_0 = g_vColour;
	float l_1 = g_flVoronoiSpeed;
	float l_2 = g_flTime * l_1;
	float l_3 = g_flCellDensity;
	float l_4 = VoronoiNoise( i.vTextureCoords.xy, l_2, l_3 );
	float l_5 = saturate( l_4 );
	
	m.Albedo = l_0.xyz;
	m.Opacity = l_5;
	m.Roughness = 1;
	m.Metalness = 0;
	m.AmbientOcclusion = 1;
	
	
	m.AmbientOcclusion = saturate( m.AmbientOcclusion );
	m.Roughness = saturate( m.Roughness );
	m.Metalness = saturate( m.Metalness );
	m.Opacity = saturate( m.Opacity );
	
	// Result node takes normal as tangent space, convert it to world space now
	m.Normal = TransformNormal( m.Normal, i.vNormalWs, i.vTangentUWs, i.vTangentVWs );
	
	// for some toolvis shit
	m.WorldTangentU = i.vTangentUWs;
	m.WorldTangentV = i.vTangentVWs;
	m.TextureCoords = i.vTextureCoords.xy;
			
	return ShadingModelStandard::Shade( m );
}

#endif // PS

