// Reproduces the projection of EFT's TextureDecalsPainter: the skinned mesh is rasterised in UV space and
// the stamp is projected with _Right/_Up/_Fwd (w = half size or projector height) around _Point.
Shader "Hidden/Rupture/EftPaintFixture"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "UnityCG.cginc"
            sampler2D _Decal;
            float4 _Right, _Up, _Fwd;
            float3 _Point;
            struct Varyings { float4 position : SV_POSITION; float3 world : TEXCOORD0; float3 normal : TEXCOORD1; };

            Varyings Vertex(appdata_base v)
            {
                Varyings o;
                float2 clipPosition = v.texcoord.xy * 2.0 - 1.0;
                clipPosition.y *= _ProjectionParams.x;
                o.position = float4(clipPosition, 0.5, 1.0);
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.normal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            float4 Fragment(Varyings i) : SV_Target
            {
                float3 rel = i.world - _Point;
                float3 q = float3(dot(rel, _Right.xyz) / _Right.w, dot(rel, _Up.xyz) / _Up.w, dot(rel, _Fwd.xyz) / _Fwd.w);
                clip(1.0 - abs(q));
                clip(dot(i.normal, _Up.xyz));
                return tex2D(_Decal, q.xz * 0.5 + 0.5);
            }
            ENDCG
        }
    }
}
