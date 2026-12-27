// Stand-in for EFT's "Bumped Specular SMap_Decal": cloth textures plus the per-renderer decal texture.
Shader "Rupture/EftClothFixture"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _BumpMap ("Normal", 2D) = "bump" {}
        _DecalsTex ("Decals", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma surface Surface StandardSpecular fullforwardshadows
        #pragma target 4.5
        sampler2D _MainTex, _BumpMap, _DecalsTex;
        struct Input { float2 uv_MainTex; };

        void Surface(Input i, inout SurfaceOutputStandardSpecular o)
        {
            half4 decal = tex2D(_DecalsTex, i.uv_MainTex);
            o.Albedo = lerp(tex2D(_MainTex, i.uv_MainTex).rgb, decal.rgb, decal.a);
            o.Normal = UnpackNormalmapRGorAG(tex2D(_BumpMap, i.uv_MainTex));
            o.Specular = 0.2;
            o.Smoothness = 0.12;
        }
        ENDCG
    }
}
