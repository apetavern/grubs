// gr_weapon_charge: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).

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
	
SamplerState g_sSampler0 < Filter( ANISO ); AddressU( WRAP ); AddressV( WRAP ); >;
CreateInputTexture2D( gradient, Linear, 8, "None", "_mask", ",0/,0/0", DefaultFile( "particles/weaponcharge/textures/gradient.png" ) );
Texture2D g_tgradient < Channel( RGBA, Box( gradient ), Linear ); OutputFormat( DXT5 ); SrgbRead( False ); >;
TextureAttribute( LightSim_DiffuseAlbedoTexture, g_tgradient )
TextureAttribute( RepresentativeTexture, g_tgradient )
float4 g_vcolorend < UiType( Color ); UiGroup( ",0/,0/0" ); Default4( 0.94, 0.12, 0.03, 1.00 ); >;
float4 g_vcolorstart < UiType( Color ); UiGroup( ",0/,0/0" ); Default4( 1.00, 0.80, 0.00, 1.00 ); >;
float g_flfadeamount < UiGroup( ",0/,0/0" ); Default1( 1 ); Range1( 0, 1 ); >;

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
	
	float4 l_0 = g_vcolorend;
	float4 l_1 = g_vcolorstart;
	float4 l_2 = Tex2DS( g_tgradient, g_sSampler0, i.vTextureCoords.xy );
	float4 l_3 = lerp( l_0, l_1, l_2.r );
	float l_4 = g_flfadeamount;
	float l_5 = 1 - l_4;
	float l_6 = l_2.r - l_5;
	float l_7 = pow( l_6, l_5 );
	float l_8 = saturate( ( l_7 - 0 ) / ( 1 - 0 ) ) * ( 1 - 0.499 ) + 0.499;
	
	m.Albedo = l_3.xyz;
	m.Emission = l_3.xyz;
	m.Opacity = l_8;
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

