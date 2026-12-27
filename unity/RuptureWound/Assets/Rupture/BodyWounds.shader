// Wounds on skinned bodies, clothing and gear, drawn over the deferred G-buffer.
//
// The renderer itself is drawn again with this material (CommandBuffer.DrawRenderer), so positions
// come from the same skinned vertices as the first draw. Vertices without wounds collapse; each
// remaining triangle reads up to eight wound indices, so a pixel tests only the wounds of its own
// triangle and all of them are combined in one output: wounds never stack as overdraw.
// Wounds live in the mesh's rest pose and bend with it. Shapes come from the shared wound sheet.
Shader "Rupture/BodyWounds"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "DEFERRED BODY WOUNDS"
            Cull Back
            ZTest LEqual
            ZWrite Off
            // The same mesh gives the same depth; this only absorbs rounding between two compiled vertex shaders.
            // No slope factor: it would pull edge-on triangles of a fold through the surface in front of them.
            Offset 0, -1
            Blend 0 SrcAlpha OneMinusSrcAlpha, Zero One
            Blend 1 SrcAlpha OneMinusSrcAlpha, SrcAlpha OneMinusSrcAlpha
            Blend 2 SrcAlpha OneMinusSrcAlpha, Zero One
            Blend 3 SrcAlpha OneMinusSrcAlpha, Zero One

            CGPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma target 4.5
            #pragma multi_compile __ UNITY_HDR_ON
            #pragma multi_compile __ LIGHTPROBE_SH
            #pragma multi_compile __ WOUND_DEBUG_FILL WOUND_DEBUG_DAMAGE
            #include "UnityCG.cginc"

            #define KIND_ENTRY 0u
            #define KIND_EXIT 1u
            #define KIND_THROUGH_ARMOR 2u
            #define KIND_ABSORBED 3u
            #define KIND_GRAZE 4u
            #define KIND_SPLASH 5u
            #define SURFACE_SKIN 0
            #define SURFACE_FABRIC 1
            #define SURFACE_ARMOR 2
            #define EDGE_SCALE 2.0
            #define TEAR_SCALE 1.5

            struct BodyWound
            {
                float3 center; float size;       // rest pose; half extent of the shape tile (m)
                float3 axis; float spawnTime;    // unit shot direction in the rest pose
                float3 tangent; float stretch;   // unit, perpendicular to axis; elongation along it
                float3 down; float runLength;    // gravity in the rest pose when hit
                uint kind; uint tile; uint runTile; float volume;
            };

            StructuredBuffer<BodyWound> _BodyWounds;
            StructuredBuffer<uint2> _BodyWoundTriangles; // eight 8-bit wound indices + 1, 0 = none
            StructuredBuffer<uint> _BodyWoundVertices;   // one bit per vertex that any wound touches
            StructuredBuffer<float4> _BodyWoundRest;     // rest position, packed rest normal
            int _BodyWoundTriangleBase;
            int _BodyWoundSurface;
            float _RuptureBloodTime;
            float _RuptureBloodDryTime;
            float _ThermalVisionOn;
            sampler2D _BodyWoundSheet;
            sampler2D _NormalsCopy;

            struct Attributes
            {
                float4 vertex : POSITION;
                uint id : SV_VertexID;
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float3 rest : TEXCOORD0;
                float3 restNormal : TEXCOORD1;
                float3 world : TEXCOORD2;
            };

            float3 UnpackNormal10(uint packed)
            {
                return float3(packed & 1023u, (packed >> 10) & 1023u, (packed >> 20) & 1023u) / 511.5 - 1.0;
            }

            Varyings Vertex(Attributes v)
            {
                Varyings o;
                float4 rest = _BodyWoundRest[v.id];
                bool used = (_BodyWoundVertices[v.id >> 5] >> (v.id & 31u)) & 1u;
                // NaN positions discard every triangle that has one untouched vertex.
                o.position = used ? UnityObjectToClipPos(v.vertex) : asfloat(0x7fc00000).xxxx;
                o.rest = rest.xyz;
                o.restNormal = UnpackNormal10(asuint(rest.w));
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                return o;
            }

            struct GBufferOutput
            {
                half4 albedo : SV_Target0;
                half4 specular : SV_Target1;
                half4 normal : SV_Target2;
                half4 emission : SV_Target3;
            };

            // Coordinates within one sheet tile; q is in [-1, 1].
            float4 SampleTile(uint tile, float2 q, float2 dx, float2 dy)
            {
                float2 uv = (float2(tile & 7u, tile >> 3) + saturate(q * 0.5 + 0.5)) / 8.0;
                return tex2Dgrad(_BodyWoundSheet, uv, dx / 16.0, dy / 16.0);
            }

            // Accumulated over the wounds of one pixel.
            struct Layers
            {
                float film;      // free liquid coverage
                float thick;     // its thickness
                float mist;      // unresolved fine spray, a faint tint
                float soak;      // blood absorbed by the material
                float soakDeep;  // 0 at the rim of a soaked patch, 1 where it is saturated
                float hole;      // punched or torn through
                float flesh;     // part of the hole that is an open exit: wet and red, not a dark puncture
                float depth;     // 0 at a hole's rim, 1 deep inside
                float rim;       // brightness of bared metal or torn threads around a strike on gear
                float soot;      // powder and lead blown around it
                float dent;      // where the surface is pushed in: its normal changes, its colour does not
                float shade;     // how deep in that dent
                float2 slope;    // height change (metres) to the next pixel along ddx and ddy, for the normal
                float filmHeight;
                float2 filmSlope;
                float age;       // of the strongest film
                float strongest;
            };

            // Slopes are evaluated at the neighbouring positions instead of with ddx/ddy: along a triangle's edge those would
            // compare with helper pixels, which need not read the wound buffers.
            void AddFilm(inout Layers l, float coverage, float thickness, float age, float height, float2 slope)
            {
                l.film = 1.0 - (1.0 - l.film) * (1.0 - coverage);
                l.thick = max(l.thick, thickness * coverage);
                if (height > l.filmHeight) { l.filmHeight = height; l.filmSlope = slope; }
                if (coverage > l.strongest) { l.strongest = coverage; l.age = age; }
            }

            float FilmHeight(float4 shape, float threshold, float pixel, float thickness, float metres)
            {
                return saturate((shape.r - threshold) / (pixel * EDGE_SCALE) + 0.5) * saturate(shape.g * thickness) * metres;
            }

            float StrikeHeight(float2 q, float uneven, bool armor)
            {
                float r = length(q) * uneven;
                float bowl = exp(-r * r * 12.0), pit = 1.0 - smoothstep(0.05, 0.17, r), lip = exp(-(r - 0.21) * (r - 0.21) / 0.0018);
                return armor ? 0.0014 * lip - 0.016 * bowl - 0.003 * pit : 0.0008 * lip - 0.005 * bowl;
            }

            // What a round does to gear itself. Armour is dented around a bared crater; cloth tears and shows its shreds.
            void AddStrike(inout Layers l, float4 shape, float2 q, float2 dx, float2 dy, float pixel, float facing, bool through, float powder)
            {
                bool armor = _BodyWoundSurface == SURFACE_ARMOR;
                float hole = saturate((shape.b - 0.5) / (pixel * 9.0) + 0.5) * facing;
                // What armour stopped sits at the bottom of the pit, so that is dark but not an opening.
                l.hole = max(l.hole, hole * (armor && !through ? 0.8 : 1.0));
                l.rim = max(l.rim, shape.r * facing);
                l.soot = max(l.soot, shape.a * facing * powder);
                float uneven = 0.75 + 0.5 * shape.g, r = length(q) * uneven;
                float bowl = exp(-r * r * 12.0);
                l.dent = max(l.dent, saturate(bowl * 8.0) * facing);
                l.shade = max(l.shade, bowl * facing * (armor ? 1.0 : 0.4));
                l.slope += (float2(StrikeHeight(q + dx, uneven, armor), StrikeHeight(q + dy, uneven, armor)) - StrikeHeight(q, uneven, armor)) * facing;
            }

            void AddWound(inout Layers l, BodyWound w, float3 rest, float3 restNormal, float3 restDx, float3 restDy)
            {
                float age = _RuptureBloodTime - w.spawnTime;
                float3 rel = rest - w.center;
                float along = dot(rel, w.axis);
                float2 plane = float2(dot(rel, w.tangent), dot(rel, cross(w.axis, w.tangent)));
                float2 scale = 1.0 / (w.size * float2(w.stretch, 1.0));
                float2 q = plane * scale;
                // Exits are painted by a shot leaving the surface, everything else by one arriving.
                float side = w.kind == KIND_EXIT ? 1.0 : -1.0;
                float facing = smoothstep(0.0, 0.35, dot(restNormal, w.axis) * side)
                    * (1.0 - smoothstep(0.6, 1.0, abs(along) / (w.size * 0.9 + 0.02)));
                if (age < 0.0 || facing <= 0.0) return;

                // Holes belong to the surface that was hit: never on another layer behind it.
                float punched = 1.0 - smoothstep(0.012, 0.022, abs(along));
                float3 bitangent = cross(w.axis, w.tangent);
                bool fabric = _BodyWoundSurface == SURFACE_FABRIC, armor = _BodyWoundSurface == SURFACE_ARMOR;

                if (max(abs(q.x), abs(q.y)) < 1.0)
                {
                    float2 dx = float2(dot(restDx, w.tangent), dot(restDx, bitangent)) * scale;
                    float2 dy = float2(dot(restDy, w.tangent), dot(restDy, bitangent)) * scale;
                    // Strikes on gear come in two sets of four tiles, one for armour and one for cloth.
                    uint strike = 40u + (w.tile & 3u) + (armor ? 0u : 4u);
                    float4 shape = SampleTile(w.kind == KIND_ABSORBED ? strike : w.tile, q, dx, dy);
                    // One pixel in tile units, so outlines stay antialiased at any distance.
                    float pixel = max(max(length(dx), length(dy)), 0.004);

                    if (w.kind == KIND_ABSORBED)
                    {
                        AddStrike(l, shape, q, dx, dy, pixel, facing * punched, false, 1.0);
                        return;
                    }
                    // A round that went through leaves the same mark, with a little blood on top.
                    if (w.kind == KIND_THROUGH_ARMOR) AddStrike(l, SampleTile(strike, q, dx, dy), q, dx, dy, pixel, facing * punched, true, 1.0);
                    // Clothing tears the same way, only smaller, and most of the powder stays off it.
                    if (w.kind == KIND_ENTRY && fabric)
                    {
                        float2 tq = q * TEAR_SCALE, tx = dx * TEAR_SCALE, ty = dy * TEAR_SCALE;
                        if (max(abs(tq.x), abs(tq.y)) < 1.0) AddStrike(l, SampleTile(strike, tq, tx, ty), tq, tx, ty, pixel * TEAR_SCALE, facing * punched, true, 0.45);
                    }

                    if (w.kind == KIND_SPLASH) shape.b = 0.0;
                    float hole = saturate((shape.b - 0.5) / (pixel * 9.0) + 0.5) * facing * punched;
                    l.hole = max(l.hole, hole);
                    l.depth = max(l.depth, saturate(shape.b * 2.0 - 1.0) * hole);
                    if (w.kind == KIND_EXIT) l.flesh = max(l.flesh, hole);

                    // The film lands within 80 ms, then wells outward for a few seconds.
                    float amount = armor && w.kind != KIND_EXIT ? w.volume * 0.35 : w.volume;
                    float landed = saturate(age / 0.08);
                    // Only the wound itself keeps bleeding: thrown droplets stay the size they landed.
                    float welling = (1.0 - exp(-age / 3.0)) * (1.0 - smoothstep(0.25, 0.5, length(q)));
                    // Where the surface turns away the stain erodes along its own shape instead of ending in a line.
                    float threshold = (w.kind == KIND_THROUGH_ARMOR ? 0.66 : 0.5) + 0.22 * (1.0 - landed) + 0.05 * (1.0 - saturate(amount * 1.6)) - 0.07 * amount * welling
                        + 0.3 * (1.0 - facing);
                    float film = saturate((shape.r - threshold) / (pixel * EDGE_SCALE) + 0.5) * landed * saturate(facing * 20.0);
                    float thickness = 0.6 + 0.7 * amount;
                    float4 right = SampleTile(w.tile, q + dx, dx, dy), down = SampleTile(w.tile, q + dy, dx, dy);
                    float height = FilmHeight(shape, threshold, pixel, thickness, 0.0009);
                    AddFilm(l, film, saturate(shape.g * thickness), age, height,
                        float2(FilmHeight(right, threshold, pixel, thickness, 0.0009), FilmHeight(down, threshold, pixel, thickness, 0.0009)) - height);
                    if (w.kind != KIND_SPLASH) l.slope -= (float2(right.b, down.b) - shape.b) * 0.0025 * facing * punched;
                    l.mist = max(l.mist, shape.g * (1.0 - film) * facing * landed * amount);

                    if (!armor)
                    {
                        // Wicks into cloth over about a minute; skin only gets a faint smear.
                        float reach = (fabric ? 0.6 : 0.12) * saturate(0.25 + w.volume) * (1.0 - exp(-age / 14.0));
                        float field = shape.a * facing;
                        float soak = smoothstep(1.0 - reach, 1.0 - reach + (fabric ? 0.07 : 0.3), field) * saturate(age / 0.4);
                        l.soak = 1.0 - (1.0 - l.soak) * (1.0 - soak);
                        l.soakDeep = max(l.soakDeep, smoothstep(1.0 - reach, 1.0 - reach * 0.35, field) * soak);
                    }
                }

                if (w.runLength > 0.0)
                {
                    // Runs leave the wound along gravity. Cloth drinks most of them.
                    float3 across = normalize(cross(w.axis, w.down));
                    float2 runScale = 1.0 / float2(w.runLength * 0.5, 0.017);
                    float2 r = float2(dot(rel, w.down) - w.runLength * 0.5, dot(rel, across)) * runScale;
                    if (max(abs(r.x), abs(r.y)) < 1.0)
                    {
                        float2 dx = float2(dot(restDx, w.down), dot(restDx, across)) * runScale;
                        float2 dy = float2(dot(restDy, w.down), dot(restDy, across)) * runScale;
                        float4 run = SampleTile(w.runTile, r, dx, dy);
                        float front = 1.0 - exp(-max(age - 0.6, 0.0) / 5.0);
                        float reached = smoothstep(0.0, 0.03, front - run.a);
                        float pixel = max(max(length(dx), length(dy)), 0.004);
                        float film = saturate((run.r - 0.5) / (pixel * EDGE_SCALE) + 0.5) * reached * facing;
                        if (fabric)
                        {
                            float wet = smoothstep(0.34, 0.5, run.r) * reached * facing;
                            l.soak = 1.0 - (1.0 - l.soak) * (1.0 - wet * 0.9);
                            l.soakDeep = max(l.soakDeep, wet * 0.5);
                            film *= 0.35;
                        }
                        float height = FilmHeight(run, 0.5, pixel, 0.7, 0.0014);
                        AddFilm(l, film, run.g * 0.7, age, height, (float2(FilmHeight(SampleTile(w.runTile, r + dx, dx, dy), 0.5, pixel, 0.7, 0.0014),
                            FilmHeight(SampleTile(w.runTile, r + dy, dx, dy), 0.5, pixel, 0.7, 0.0014)) - height) * (fabric ? 0.35 : 1.0));
                    }
                }
            }

            // Lays colour over what is already there (straight alpha).
            void Over(inout float3 colour, inout float alpha, float3 layer, float coverage)
            {
                float total = coverage + alpha * (1.0 - coverage);
                colour = total > 1e-4 ? (layer * coverage + colour * alpha * (1.0 - coverage)) / total : layer;
                alpha = total;
            }

            GBufferOutput Fragment(Varyings i, uint primitive : SV_PrimitiveID)
            {
                GBufferOutput o = (GBufferOutput)0;
                #if defined(WOUND_DEBUG_FILL)
                    o.albedo = o.specular = o.normal = o.emission = half4(0, 1, 0, 1);
                    return o;
                #endif

                // Blood is as warm as the body it covers, so a thermal sight does not tell them apart.
                clip(_ThermalVisionOn > 0.0 ? -1.0 : 1.0);
                uint2 packed = _BodyWoundTriangles[primitive + (uint)_BodyWoundTriangleBase];
                clip((packed.x | packed.y) != 0u ? 1.0 : -1.0);
                float3 restDx = ddx(i.rest), restDy = ddy(i.rest);
                float3 restNormal = normalize(i.restNormal);

                Layers l = (Layers)0;
                [loop] for (uint slot = 0u; slot < 8u; slot++)
                {
                    uint index = ((slot < 4u ? packed.x : packed.y) >> ((slot & 3u) * 8u)) & 255u;
                    if (index == 0u) break;
                    AddWound(l, _BodyWounds[index - 1u], i.rest, restNormal, restDx, restDy);
                }

                #if defined(WOUND_DEBUG_DAMAGE)
                    clip(l.hole - 0.5);
                    o.albedo = o.specular = o.normal = o.emission = half4(0, 1, 0, 1);
                    return o;
                #endif

                float any = max(max(max(l.film, l.mist), max(l.soak, l.soot)), max(max(l.hole, l.rim), l.dent));
                clip(any - 0.004);

                float2 uv = i.position.xy / _ScreenParams.xy;
                float3 surfaceNormal = normalize(tex2Dlod(_NormalsCopy, float4(uv, 0, 0)).xyz * 2.0 - 1.0);

                float dryTime = max(_RuptureBloodDryTime, 1.0);
                float dry = smoothstep(0.0, 1.0, saturate(l.age / (dryTime * (0.2 + 1.3 * l.thick))));

                bool fabric = _BodyWoundSurface == SURFACE_FABRIC, armor = _BodyWoundSurface == SURFACE_ARMOR;
                // Bump from the height field over the surface's own mapped normal.
                float3 px = ddx(i.world), py = ddy(i.world);
                float dhx = l.slope.x + l.filmSlope.x, dhy = l.slope.y + l.filmSlope.y;
                float3 r1 = cross(py, surfaceNormal), r2 = cross(surfaceNormal, px);
                float det = dot(px, r1);
                float3 gradient = sign(det) * (dhx * r1 + dhy * r2);
                float3 bumped = normalize(abs(det) * surfaceNormal - gradient * lerp(1.0, 0.5, dry));
                float3 colour = 0;
                float alpha = 0;
                // Gamma-space colours, as in the G-buffer and in the environment blood.
                // Soaked cloth: a thin, brighter rim where the cloth shows through, near opaque dark red inside.
                float3 soaked = lerp(lerp(float3(0.165, 0.0, 0.0), float3(0.095, 0.0, 0.0), l.soakDeep),
                    lerp(float3(0.13, 0.03, 0.02), float3(0.07, 0.012, 0.008), l.soakDeep), dry);
                Over(colour, alpha, soaked, l.soak * (fabric ? lerp(0.6, 0.92, l.soakDeep) : 0.4));
                Over(colour, alpha, lerp(float3(0.22, 0.0, 0.0), float3(0.13, 0.03, 0.02), dry), saturate(l.mist));
                // Ambient light does not know about the dent, so its floor is darkened a little here.
                Over(colour, alpha, float3(0.03, 0.03, 0.03), l.shade * 0.4);
                Over(colour, alpha, float3(0.04, 0.038, 0.036), saturate(l.soot) * 0.88);
                float rim = smoothstep(0.04, 0.3, l.rim);
                float3 bared = float3(0.6, 0.57, 0.5);
                if (armor)
                {
                    // Bare metal mirrors its surroundings: bright where the crater faces the sky, dark where it faces the
                    // ground. The G-buffer has no reflection of that size, so the gradient is part of the colour.
                    float3 mirrored = reflect(normalize(i.world - _WorldSpaceCameraPos), bumped);
                    float sky = smoothstep(-0.55, 0.75, mirrored.y);
                    bared = lerp(float3(0.22, 0.215, 0.21), float3(0.66, 0.67, 0.7), sky);
                }
                float3 torn = bared * saturate(l.rim * 0.9 + 0.1);
                Over(colour, alpha, torn, rim * (armor ? 0.95 : 0.8));
                float3 fresh = lerp(float3(0.18, 0.0, 0.0), float3(0.1, 0.0, 0.0), saturate(l.thick * 1.6));
                float3 dried = lerp(float3(0.13, 0.04, 0.028), float3(0.06, 0.015, 0.01), l.thick);
                Over(colour, alpha, lerp(fresh, dried, dry), l.film * lerp(0.84, 1.0, l.thick));
                // Torn threads stand up through the blood and are soaked by it.
                if (fabric) Over(colour, alpha, torn * lerp(float3(0.36, 0.05, 0.045), float3(0.24, 0.08, 0.055), dry), rim * l.film * 0.7);
                float3 puncture = armor || l.soot > 0.1 ? float3(0.02, 0.02, 0.02) : float3(0.035, 0.004, 0.004);
                // An exit shows wet, dark tissue that only goes near black deep inside.
                float3 opened = lerp(lerp(float3(0.095, 0.006, 0.005), float3(0.05, 0.012, 0.009), dry), float3(0.022, 0.002, 0.002), l.depth);
                Over(colour, alpha, lerp(puncture, opened, l.flesh), l.hole);

                float wetFilm = l.film * (1.0 - l.hole);
                float f0 = lerp(0.05, lerp(fabric ? 0.1 : 0.17, 0.09, dry), saturate(wetFilm));
                float smoothness = lerp(lerp(0.78, 0.94, l.thick), 0.18, dry);
                float soakedSmoothness = lerp(0.2, 0.06, dry);
                float gloss = lerp(soakedSmoothness, smoothness, saturate(wetFilm));
                // Cloth drinks the film within seconds and takes its shine.
                if (fabric) gloss = lerp(gloss, 0.3, 0.8 * (1.0 - exp(-l.age / 6.0)) * (1.0 - dry));
                gloss = lerp(gloss, 0.05, max(l.hole * (1.0 - l.flesh), l.soot * (1.0 - wetFilm) * 0.8));
                // Bared metal shines in its crater.
                float metal = armor ? rim * (1.0 - l.hole) * (1.0 - wetFilm) : 0.0;
                f0 = lerp(f0, 0.17, metal);
                gloss = lerp(gloss, 0.5, metal);
                gloss = lerp(gloss, lerp(0.6, 0.12, dry), l.flesh);
                // An opening reflects nothing, so the shine of the cloth around it must not stay inside.
                float opening = l.hole * (1.0 - l.flesh);
                float specularCoverage = lerp(alpha * sqrt(gloss), 0.75, opening);

                float normalCoverage = saturate(max(l.film * saturate(l.thick * 2.0), max(max(l.hole, l.rim), l.dent)));

                float3 ambient = 0;
                #if defined(LIGHTPROBE_SH)
                    ambient = max(0, ShadeSH9(float4(surfaceNormal, 1)));
                    #if defined(UNITY_COLORSPACE_GAMMA)
                        ambient = LinearToGammaSpace(ambient);
                    #endif
                #endif
                float3 emission = ambient * colour;
                #if !defined(UNITY_HDR_ON)
                    emission = exp2(-emission);
                #endif

                o.albedo = half4(colour, alpha);
                o.specular = half4(f0.xxx * (1.0 - opening), specularCoverage);
                o.normal = half4(bumped * 0.5 + 0.5, normalCoverage);
                o.emission = half4(emission, alpha);
                return o;
            }
            ENDCG
        }
    }
}
