Shader "Custom/Piece"
{
    Properties
    {
        _FixtureColor ("Test color", Color) = (1,1,1,1)
        _ValueNoise ("Color noise", Float) = 0
        _ValueNoiseVertex ("Vertex noise", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            struct Vertex { float4 position : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            float4 vert(Vertex v) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(v);
                return UnityObjectToClipPos(v.position);
            }
            float4 _FixtureColor;
            float4 frag() : SV_Target { return _FixtureColor; }
            ENDCG
        }
    }
}
