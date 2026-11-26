HEADER
{
	Description = "Pulse minimap points and markers";
}

MODES
{
	Forward();
}

COMMON
{
	#include "common/shared.hlsl"
}

struct VertexInput
{
	#include "common/vertexinput.hlsl"
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
};

VS
{
	#include "common/vertex.hlsl"

	PixelInput MainVs( VertexInput input )
	{
		return FinalizeVertex( ProcessVertex( input ) );
	}
}

PS
{
	DynamicCombo( D_NO_ZTEST, 0..1, Sys( ALL ) );

	#if ( D_NO_ZTEST )
		RenderState( DepthEnable, false );
	#else
		RenderState( DepthEnable, true );
	#endif
	RenderState( DepthWriteEnable, false );

	float4 g_vPulseColor < Attribute( "PulseColor" ); Default4( 2.5, 2.5, 2.5, 1.0 ); >;

	float4 MainPs( PixelInput input ) : SV_Target0
	{
		return g_vPulseColor;
	}
}
