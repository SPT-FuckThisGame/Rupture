Shader "Rupture/LimbSeverSurface"
{
    Properties
    {
        _FleshTex ("EFT Flesh Albedo", 2D) = "white" {}
        [Normal] _FleshNormal ("EFT Flesh Normal", 2D) = "bump" {}
        _BloodTex ("EFT Blood Albedo", 2D) = "white" {}
        [Normal] _BloodNormal ("EFT Blood Normal", 2D) = "bump" {}
        _NormalStrength ("Normal Strength", Range(0, 2)) = 1.15
        _VariationOffset ("Per Cut Variation", Vector) = (0, 0, 0, 0)
        [Header(Cross section)]
        _SkinWidth ("Skin Rim Width (rim distance)", Range(0, 0.2)) = 0.03
        _FatWidth ("Fat Band Width (rim distance)", Range(0, 0.4)) = 0.15
        _CompartmentScale ("Muscle Compartment Scale (cut-plane UV)", Range(1, 6)) = 2.4
        _FasciaWidth ("Fascia Line Width", Range(0, 0.15)) = 0.05
        _VesselDensity ("Vessel Opening Density", Range(0, 1)) = 0.4
        _VesselRadius ("Vessel Lumen Radius (cell units)", Range(0, 0.2)) = 0.065
        _LegFatScale ("Leg Fat Band Scale", Range(1, 2)) = 1.35
        _MarrowRadius ("Marrow Radius (bone cap radius)", Range(0, 1)) = 0.6
        _BloodCover ("Blood Cover", Range(0, 1)) = 0.62
        _TissueSmoothness ("Tissue Smoothness", Range(0, 1)) = 0.38
        _BloodSmoothness ("Blood Smoothness", Range(0, 1)) = 0.72
        _TissueSpecular ("Bare Tissue Specular Scale", Range(0, 1)) = 0.4
        _BloodSpecular ("Blood Specular Scale", Range(0, 1)) = 0.7
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry+1" }
        LOD 350

        CGPROGRAM
        #pragma surface surf StandardSpecular fullforwardshadows addshadow vertex:vert
        #pragma target 3.0

        sampler2D _FleshTex;
        sampler2D _FleshNormal;
        sampler2D _BloodTex;
        sampler2D _BloodNormal;
        half _NormalStrength;
        float4 _VariationOffset;
        half _SkinWidth;
        half _FatWidth;
        half _CompartmentScale;
        half _FasciaWidth;
        half _VesselDensity;
        half _VesselRadius;
        half _LegFatScale;
        half _MarrowRadius;
        half _BloodCover;
        half _TissueSmoothness;
        half _BloodSmoothness;
        half _TissueSpecular;
        half _BloodSpecular;

        struct Input
        {
            float2 uv_FleshTex;
            float4 color : COLOR;
            // Generated wound vertices carry (layer coordinate, layer id) in TEXCOORD3; see
            // ProceduralLimbWoundGeometry.GeneratedVertex.Anatomy. Layer 0 = no anatomy (legacy look).
            float2 anatomy;
        };

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            o.anatomy = v.texcoord3.xy;
        }

        float Hash(float2 p)
        {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }

        float ValueNoise(float2 p)
        {
            float2 i = floor(p);
            float2 f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x),
                lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
        }

        // Cellular noise: x = distance to nearest feature, y = border distance (F2 - F1), z = nearest cell hash.
        float3 Cells(float2 p)
        {
            float2 cell = floor(p);
            float2 f = frac(p);
            float first = 8.0, second = 8.0, id = 0.0;
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                float2 offset = float2(x, y);
                float2 feature = offset + 0.15 + 0.7 * float2(Hash(cell + offset), Hash(cell + offset + 17.31)) - f;
                float distance = dot(feature, feature);
                if (distance < first) { second = first; first = distance; id = Hash(cell + offset + 3.7); }
                else if (distance < second) second = distance;
            }
            return float3(sqrt(first), sqrt(second) - sqrt(first), id);
        }

        void surf(Input IN, inout SurfaceOutputStandardSpecular output)
        {
            float2 uvA = IN.uv_FleshTex * 1.31 + _VariationOffset.xy;
            float2 uvB = float2(-IN.uv_FleshTex.y, IN.uv_FleshTex.x) * 2.17 +
                _VariationOffset.yx * 0.73 + float2(0.19, 0.43);
            float2 uvC = IN.uv_FleshTex * 4.07 + _VariationOffset.xy * 1.91 + float2(0.61, 0.07);

            fixed4 fleshA = tex2D(_FleshTex, uvA);
            fixed4 fleshB = tex2D(_FleshTex, uvB);
            fixed4 bloodA = tex2D(_BloodTex, uvB);
            fixed4 bloodB = tex2D(_BloodTex, uvC);
            half3 fleshNormalA = UnpackNormal(tex2D(_FleshNormal, uvA));
            half3 fleshNormalB = UnpackNormal(tex2D(_FleshNormal, uvB));
            half3 bloodNormalA = UnpackNormal(tex2D(_BloodNormal, uvB));
            half3 bloodNormalB = UnpackNormal(tex2D(_BloodNormal, uvC));

            half freshBlood = saturate(IN.color.r);
            half bone = saturate(IN.color.g);
            half tissueVariation = saturate(IN.color.b);
            half wetness = saturate(IN.color.a);
            // Alpha zero belongs only to generated cloth-lip vertices. Legacy
            // flesh/bone wetness stays above this reserved range.
            half cloth = 1.0h - step(0.05h, IN.color.a);
            half clot = saturate(tissueVariation * (1.0h - freshBlood * 0.45h));

            half3 variedFlesh = lerp(fleshA.rgb, fleshB.rgb, tissueVariation);
            half3 variedBlood = lerp(bloodA.rgb, bloodB.rgb, clot);
            half3 softTissue = lerp(variedFlesh, variedBlood, saturate(freshBlood * 0.88h + 0.12h));
            softTissue *= lerp(1.0h, 0.34h, clot * 0.78h);

            half grime = saturate((bloodB.r + fleshB.g) * 0.5h);
            half3 dirtyBone = lerp(half3(0.46h, 0.39h, 0.27h), half3(0.82h, 0.76h, 0.59h), grime);
            dirtyBone = lerp(dirtyBone, variedBlood * 0.72h, freshBlood * 0.62h);
            half3 albedo = lerp(softTissue, dirtyBone, bone);

            half3 softNormal = normalize(lerp(fleshNormalA, bloodNormalA, freshBlood));
            softNormal = normalize(lerp(softNormal, bloodNormalB, clot * 0.62h));
            half3 boneNormal = normalize(lerp(fleshNormalB, bloodNormalB, freshBlood * 0.45h));
            half3 normal = normalize(lerp(softNormal, boneNormal, bone) * half3(_NormalStrength, _NormalStrength, 1));
            half smoothness = lerp(0.16h, 0.93h, wetness) * lerp(1.0h, 0.48h, bone);
            half occlusion = lerp(0.52h, 0.91h, freshBlood) * lerp(1.0h, 0.86h, clot);
            half3 specular = unity_ColorSpaceDielectricSpec.rgb;

            // Anatomical cross section. Layer ids: 1 flesh face, 2 bone shaft, 3 bone end cap (2..3 blend across
            // the cap fan), 4 flap, 5 cord, 6 cloth. Cloth keeps the alpha-zero path below unchanged.
            half layer = IN.anatomy.y;
            half anatomical = step(0.5h, layer) * (1.0h - cloth);
            if (anatomical > 0.5h)
            {
                float2 plane = IN.uv_FleshTex + _VariationOffset.xy * 0.37;
                half rim = saturate(IN.anatomy.x);
                half wobble = ValueNoise(plane * 9.0) - 0.5h;
                half fine = ValueNoise(plane * 41.0);
                half3 fleshTone = variedFlesh;

                // Skin: pale, slightly rolled (bright crest), a dark dermal line just under it.
                half skinEdge = _SkinWidth * (1.0h + wobble * 0.5h);
                half skin = 1.0h - smoothstep(skinEdge * 0.75h, skinEdge, rim);
                half dermis = saturate(1.0h - abs(rim - skinEdge * 1.2h) / (skinEdge * 0.4h + 0.001h));
                half3 skinTone = lerp(half3(0.62h, 0.47h, 0.39h), half3(0.72h, 0.56h, 0.47h), fine) *
                    lerp(0.9h, 1.05h, saturate(dot(fleshTone, half3(0.3h, 0.59h, 0.11h)) * 1.5h));
                skinTone *= 0.88h + 0.12h * saturate(1.0h - abs(rim - skinEdge * 0.45h) / (skinEdge * 0.5h + 0.001h));

                // Fat: pale cream band, softly mottled, its width broken up along the rim (thicker on legs) and
                // its inner edge frayed into the muscle; blood seeps into it in irregular stains.
                half fatWidth = _FatWidth * lerp(1.0h, _LegFatScale, _VariationOffset.w) *
                    (0.8h + 0.4h * frac(_VariationOffset.x * 7.13h)) *
                    max(0.15h, 1.0h + (ValueNoise(plane * 2.6 + 3.1) - 0.5h) * 1.4h + (ValueNoise(plane * 6.5 + 8.4) - 0.5h) * 0.8h);
                half fatEdge = skinEdge + fatWidth + (ValueNoise(plane * 23.0 + 4.6) - 0.5h) * 0.035h;
                half fat = 1.0h - smoothstep(fatEdge - 0.03h, fatEdge + 0.015h, rim);
                half mottle = ValueNoise(plane * 13.0 + 9.0) * 0.6h + ValueNoise(plane * 29.0 + 2.0) * 0.4h;
                half3 fatTone = lerp(half3(0.70h, 0.56h, 0.37h), half3(0.83h, 0.72h, 0.52h), mottle);
                // Seeped blood forms distinct dark stains, mostly towards the muscle; a broad weak tint read as a
                // flat salmon ring.
                half seep = smoothstep(0.62h, 0.74h, ValueNoise(plane * 7.5 + _VariationOffset.yx * 0.5) +
                    saturate((rim - skinEdge) / (fatWidth + 0.001h)) * 0.25h);
                fatTone = lerp(fatTone, half3(0.30h, 0.05h, 0.04h), seep * 0.85h);

                // Muscle: compartments split by pale fascia; fine dark fibre stipple, not stripes.
                // Domain warp keeps fascia from reading as straight cracks.
                float2 warped = plane * _CompartmentScale + _VariationOffset.yx * 0.11 +
                    float2(ValueNoise(plane * 4.0 + 7.7), ValueNoise(plane * 4.0 + 1.3)) * 0.55;
                float3 compartments = Cells(warped);
                half fasciaBreak = smoothstep(0.25h, 0.6h, ValueNoise(plane * 11.0 + 2.2));
                half fascia = (1.0h - smoothstep(_FasciaWidth * 0.35h, _FasciaWidth, compartments.y + wobble * 0.03h)) *
                    lerp(0.35h, 1.0h, fasciaBreak);
                // Rotated, warped octaves: a single axis-aligned value-noise octave read as a square weave.
                float2 fibre = mul(float2x2(0.8, -0.6, 0.6, 0.8), plane) * 63.0 + compartments.z * 13.0 +
                    float2(ValueNoise(plane * 17.0 + 3.3), ValueNoise(plane * 17.0 + 8.1)) * 2.5;
                half stippleNoise = ValueNoise(fibre) * 0.55h +
                    ValueNoise(mul(float2x2(0.28, -0.96, 0.96, 0.28), fibre) * 1.93 + 5.1) * 0.45h;
                half stipple = smoothstep(0.5h, 0.82h, stippleNoise);
                half3 muscleTone = lerp(half3(0.22h, 0.028h, 0.024h), half3(0.46h, 0.075h, 0.06h), compartments.z * compartments.z);
                muscleTone *= lerp(0.85h, 1.1h, saturate(dot(fleshTone, half3(0.5h, 0.3h, 0.2h)) * 1.6h));
                muscleTone *= 1.0h - stipple * 0.3h;
                half3 fasciaTone = half3(0.66h, 0.48h, 0.43h);

                // Vessel openings: small irregular maroon lumens with a thin wet wall, near compartment borders.
                float3 vessels = Cells(plane * 7.0 + 11.3);
                half vesselSite = step(1.0h - _VesselDensity, vessels.z) * (1.0h - smoothstep(0.2h, 0.45h, compartments.y)) *
                    step(fatEdge + 0.04h, rim);
                half vesselShape = vessels.x + (ValueNoise(plane * 60.0 + vessels.z * 31.0) - 0.5h) * 0.035h;
                half lumen = vesselSite * (1.0h - smoothstep(_VesselRadius - 0.012h, _VesselRadius + 0.008h, vesselShape));
                half wall = vesselSite * saturate(1.0h - abs(vesselShape - _VesselRadius - 0.014h) / 0.012h) * (1.0h - lumen);

                half3 face = lerp(muscleTone, fasciaTone, fascia * 0.8h);
                face = lerp(face, half3(0.46h, 0.11h, 0.09h), wall * 0.7h);
                face = lerp(face, half3(0.15h, 0.018h, 0.02h), lumen);
                face = lerp(face, fatTone, fat);
                face = lerp(face, half3(0.16h, 0.018h, 0.016h), dermis * 0.9h);
                face = lerp(face, skinTone, skin);
                half faceOcclusion = (1.0h - lumen * 0.45h) * (1.0h - dermis * 0.3h) * (1.0h - fascia * 0.1h);
                half faceSmooth = lerp(_TissueSmoothness, _TissueSmoothness * 0.75h, fat) * (1.0h - skin * 0.35h);
                faceSmooth = lerp(faceSmooth, _BloodSmoothness, saturate(wall + lumen + dermis));

                // Bone: the legacy dirty bone (grime and blood smears), dark red cancellous marrow in the end-cap
                // centre and only a faint cortical ring around it.
                half radius = saturate(IN.anatomy.x);
                half pores = smoothstep(0.35h, 0.15h, Cells(plane * 38.0).x);
                half3 marrowTone = lerp(half3(0.30h, 0.06h, 0.045h), half3(0.11h, 0.014h, 0.01h), pores);
                half marrow = 1.0h - smoothstep(_MarrowRadius - 0.06h, _MarrowRadius + 0.04h, radius + wobble * 0.08h);
                half cortexRing = saturate(1.0h - abs(radius - _MarrowRadius - 0.1h) / 0.1h) * (1.0h - marrow);
                half3 boneTone = lerp(dirtyBone * (1.0h + cortexRing * 0.08h), marrowTone, marrow);

                // Flaps: muscle at the root fraying into fat/skin at the tip. Cord stubs: anatomy x below 0.5 is a
                // pale glossy tendon end, from 0.5 a vessel wall whose end cap rises to 1 at its dark open lumen.
                half3 flapTone = lerp(muscleTone, lerp(fatTone, skinTone, 0.5h), smoothstep(0.55h, 1.0h, rim + wobble * 0.3h));
                half vesselCord = step(0.5h, radius);
                half cordLumen = vesselCord * smoothstep(0.8h, 0.95h, radius);
                half3 cordTone = lerp(half3(0.82h, 0.72h, 0.64h), half3(0.40h, 0.07h, 0.065h), vesselCord);
                cordTone = lerp(cordTone, half3(0.06h, 0.008h, 0.01h), cordLumen);

                half isBone = step(1.5h, layer) * (1.0h - step(3.5h, layer));
                half isFlap = step(3.5h, layer) * (1.0h - step(4.5h, layer));
                half isCord = step(4.5h, layer);
                half3 tissue = face;
                tissue = lerp(tissue, boneTone, isBone);
                tissue = lerp(tissue, flapTone, isFlap);
                tissue = lerp(tissue, cordTone, isCord);
                faceSmooth = lerp(faceSmooth, lerp(0.74h, 0.62h, vesselCord), isCord);
                faceOcclusion = lerp(faceOcclusion, 1.0h - cordLumen * 0.6h, isCord);

                // Blood and clots back on top. Coverage comes from seeded noise at several scales, so every cut
                // lands near _BloodCover; the per-vertex fresh-blood mask only nudges it. The EFT splash albedo has
                // pale, nearly white texels outside its stains, so blood takes only its luminance as detail on a
                // fixed dark-red ramp (it washed faces pink before). Bone keeps its legacy smeared look.
                half splash = ValueNoise(plane * 4.6 + _VariationOffset.yx) * 0.5h +
                    ValueNoise(plane * 9.5 + 5.0) * 0.3h + ValueNoise(plane * 21.0 + 1.7) * 0.2h;
                half threshold = lerp(0.7h, 0.42h, _BloodCover) - (freshBlood - 0.7h) * 0.15h;
                half cover = smoothstep(threshold - 0.04h, threshold + 0.04h, splash) * (1.0h - isBone) * (1.0h - isCord * 0.7h);
                half clotCover = smoothstep(threshold + 0.04h, threshold + 0.16h, splash + clot * 0.1h) * (1.0h - isBone);
                half bloodDetail = saturate(dot(variedBlood, half3(0.3h, 0.59h, 0.11h)) * 1.6h);
                half3 bloodTone = lerp(half3(0.22h, 0.018h, 0.014h), half3(0.48h, 0.045h, 0.035h), bloodDetail);
                half3 blood = lerp(bloodTone, bloodTone * 0.38h, clotCover);
                albedo = lerp(tissue, blood, cover);

                half bloodSmooth = lerp(_BloodSmoothness, 0.5h, clotCover) * lerp(0.85h, 1.0h, wetness);
                smoothness = lerp(lerp(faceSmooth, smoothness, isBone), bloodSmooth, cover);
                occlusion = lerp(faceOcclusion, occlusion, isBone) * lerp(1.0h, 0.8h, clotCover);
                half3 tissueNormal = normalize(lerp(fleshNormalA, fleshNormalB, fascia) * half3(0.7h, 0.7h, 1.0h));
                normal = normalize(lerp(lerp(tissueNormal, normal, cover), normal, isBone));
                // A full dielectric response washed bare muscle and fat out into a pale pink sheen under bright sky
                // and turned blood grey-violet at grazing angles; bone keeps the legacy response.
                specular *= lerp(lerp(_TissueSpecular, _BloodSpecular, cover), 1.0h, isBone);
            }

            half3 soakedCloth = lerp(half3(0.009h, 0.001h, 0.001h),
                half3(0.055h, 0.004h, 0.003h), saturate(bloodB.r * 1.8h + tissueVariation * 0.2h));
            output.Albedo = lerp(albedo, soakedCloth, cloth);
            output.Normal = normalize(lerp(normal, half3(0, 0, 1), cloth * 0.85h));
            // Keep the existing dielectric tissue response, but make the cloth
            // reflection weak and blood-tinted instead of a broad gray highlight.
            output.Specular = lerp(specular, half3(0.006h, 0.0008h, 0.0006h), cloth);
            output.Smoothness = lerp(smoothness, 0.12h, cloth);
            output.Occlusion = occlusion;
            output.Alpha = 1;
        }
        ENDCG
    }

    FallBack "Diffuse"
}
