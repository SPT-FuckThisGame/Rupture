// Record-driven environment blood for EFT's deferred pipeline.
//
// Every instance is one BloodSplat record from _RuptureBloodSplats. The vertex
// shader expands it into an oriented box around the stain; the fragment shader
// reconstructs the scene position from depth, evaluates the stain procedurally
// from the record, its age and its seed, and blends into the four deferred
// targets with an independent coverage per target. The contract mirrors EFT's
// static decal shader (SPT-Knowledge effects/deferred-decal-shader-gbuffer-contract):
// RT0 albedo, RT1 F0 + smoothness, RT2 world normal, RT3 ambient/emission.
// Differences on purpose: occlusion in GBuffer0.a is preserved, the surface
// agreement test fades instead of cutting, and back faces are drawn so the
// projector also works with the camera inside its box.
Shader "Rupture/ProceduralBlood"
{
    Properties
    {
        _Temperature ("_Temperature(min, max, factor)", Vector) = (0.1, 1, 5, 0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "DEFERRED BLOOD"
            Cull Front
            ZTest GEqual
            ZWrite Off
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
            #include "UnityCG.cginc"

            #define KIND_SPLAT 0
            #define KIND_POOL 1
            #define KIND_SPATTER 2
            #define KIND_FOOTPRINT 3
            #define KIND_SMEAR 4
            #define TAU 6.2831853
            #define PI 3.14159265
            // Smear cut angles beyond this mark a free (unjoined) end.
            #define FREE_END 4.0

            struct BloodSplat
            {
                float3 position; float radius;
                float3 normal; float spawnTime;
                float3 flow; float volume;
                uint seed; uint kind; float stretch; float growth;
                float rainAtSpawn; float smearLength; float side; float headCut;
            };

            StructuredBuffer<BloodSplat> _RuptureBloodSplats;
            float _RuptureBloodTime;
            float _RuptureBloodDryTime;
            float _RuptureBloodCullDistance;
            float _ThermalVisionOn;
            float _RuptureBloodRainTime;
            // EFT's rain cover map and surface wetness (DepthPhotograper, WetRenderer globals).
            sampler2D _WeatherDepthMap;
            float4 _MapStart;
            float4 _MapScale;
            float _SurfaceWetBias;
            float _SurfaceWetIntensity;
            float4 _Temperature;
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _NormalsCopy;

            // Rain-wetness seconds that wash a stain under open sky away completely.
            #define WASH_RAIN_SECONDS 240.0

            // 1 under open sky, 0 under authored rain cover, as EFT's wetness pass decides it:
            // the point's normalised height against the top-down cover map. Before EFT has
            // rendered that map (_MapScale unset) everything counts as sheltered.
            float RainExposure(float3 world)
            {
                if (_MapScale.y <= 0.0) return 0.0;
                float2 uv = saturate((world.xz - _MapStart.xz) * _MapScale.xz);
                float height = saturate((world.y - _MapStart.y) * _MapScale.y);
                float cover = tex2Dlod(_WeatherDepthMap, float4(uv, 0, 0)).r;
                return saturate((height - cover) / max(2.0 * _SurfaceWetBias, 1e-4));
            }

            // ---- hashing and noise -------------------------------------------------

            uint HashU(uint x)
            {
                x ^= x >> 16; x *= 0x7feb352du;
                x ^= x >> 15; x *= 0x846ca68bu;
                x ^= x >> 16;
                return x;
            }

            float Rand(uint seed, uint salt)
            {
                return HashU(seed ^ (salt * 0x9E3779B9u)) * (1.0 / 4294967296.0);
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i), b = Hash21(i + float2(1, 0));
                float c = Hash21(i + float2(0, 1)), d = Hash21(i + float2(1, 1));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float Noise1(float x)
            {
                float i = floor(x), f = frac(x);
                return lerp(Hash21(float2(i, 17.0)), Hash21(float2(i + 1.0, 17.0)), f * f * (3.0 - 2.0 * f));
            }

            float Fbm(float2 p)
            {
                float sum = 0.0, amplitude = 0.5;
                [unroll] for (int octave = 0; octave < 3; octave++)
                {
                    sum += amplitude * ValueNoise(p);
                    p = p * 2.03 + 17.1;
                    amplitude *= 0.5;
                }
                return sum / 0.875;
            }

            float SmoothMin(float a, float b, float k)
            {
                float h = saturate(0.5 + 0.5 * (b - a) / k);
                return lerp(b, a, h) - k * h * (1.0 - h);
            }

            // ---- record frame -------------------------------------------------------

            struct SplatFrame
            {
                float3 x;       // downhill on slopes, else the impact travel direction
                float3 n;       // surface normal of the hit
                float3 z;       // cross(x, n); (x, n, z) is a proper rotation
                float3 center;  // box centre (shifted downhill for runs and drift)
                float3 extent;  // box half extents along (x, n, z)
                float2 flow;    // impact travel direction in (x, z)
                float steep;    // sine of the surface slope
                float runLength;
            };

            // Radius of the solid part of a stain: the whole splat, or the core of a spatter.
            float CoreRadius(BloodSplat s)
            {
                return s.kind == KIND_SPATTER ? s.radius * 0.2 * (0.6 + 0.8 * saturate(s.volume)) : s.radius;
            }

            float RunLength(BloodSplat s, float steep)
            {
                // Gravity only pulls a film on steep faces, and only when there is enough volume.
                float slope = saturate((steep - 0.35) / 0.4);
                float wet = saturate((s.volume - 0.2) / 0.3);
                return min(1.2, slope * wet * CoreRadius(s) * (1.5 + 10.0 * saturate(s.volume)));
            }

            // Crown spikes and edge noise push a splat's outline at most this far out (ellipse units).
            float SplatOutline(BloodSplat s)
            {
                return 1.175 + 0.06 + 0.45 * saturate(s.volume);
            }

            // Rain halo reach beyond a stain's edge: the widest the halo can be for the rain that
            // fell since the stain landed (full exposure), plus the one-centimetre base. Boxes grow
            // by it, so a halo never ends at a box face.
            float HaloMargin(BloodSplat s)
            {
                float dilute = saturate(max(_RuptureBloodRainTime - s.rainAtSpawn, 0.0) / WASH_RAIN_SECONDS * 1.8);
                return 0.01 + 0.5 * s.radius * dilute;
            }

            // Tight half extents of a splat in (flow, side) metres, and its largest radial reach:
            // the crowned, noisy core plus every satellite drop, from the same seeded values
            // EvaluateStain draws them with (at full spread).
            float2 SplatBounds(BloodSplat s, out float radial)
            {
                float radius = s.radius;
                float stretch = max(s.stretch, 1.0);
                float directional = saturate((stretch - 1.0) / 1.5);
                float a = radius * stretch;
                float outline = SplatOutline(s);
                float2 bounds = float2(a, radius) * outline;
                radial = a * outline;
                uint satellites = min(10u, (uint)(2.0 + Rand(s.seed, 3u) * 4.0 + saturate(s.volume) * 3.0 + min(stretch - 1.0, 3.0)));
                [loop] for (uint k = 0u; k < satellites; k++)
                {
                    float r1 = Rand(s.seed, 100u + k), r2 = Rand(s.seed, 200u + k), r3 = Rand(s.seed, 300u + k);
                    float heading = lerp(r1 * TAU, (r1 - 0.5) * 1.1, directional);
                    float reach = lerp(radius * (1.3 + 1.4 * r2), a * (1.05 + 0.6 * r2) + radius * 0.25, directional);
                    float2 c = float2(cos(heading), sin(heading)) * reach;
                    // Drops are drawn out along their heading by up to 2.2 times their radius.
                    float drop = radius * (0.05 + 0.14 * r3 * r3) * (1.0 + directional * 1.2);
                    bounds = max(bounds, abs(c) + drop);
                    radial = max(radial, reach + drop);
                }
                return bounds;
            }

            SplatFrame BuildFrame(BloodSplat s)
            {
                SplatFrame f;
                f.n = normalize(s.normal);
                float3 downhill = float3(0, -1, 0) - f.n * (-f.n.y);
                f.steep = length(downhill);
                float3 flow = s.flow - f.n * dot(s.flow, f.n);
                float3 fallback = normalize(cross(f.n, abs(f.n.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0)));
                float3 travel = dot(flow, flow) > 1e-8 ? normalize(flow) : fallback;
                // Liquid stains align with gravity on slopes; prints and smears keep the walking/drag direction.
                bool tracked = s.kind == KIND_FOOTPRINT || s.kind == KIND_SMEAR;
                f.x = f.steep > 0.2 && !tracked ? downhill / f.steep : travel;
                f.z = cross(f.x, f.n);
                float2 planar = float2(dot(travel, f.x), dot(travel, f.z));
                f.flow = dot(planar, planar) > 1e-8 ? normalize(planar) : float2(1, 0);
                float reach, along, across = -1.0;
                f.runLength = 0;
                if (s.kind == KIND_POOL)
                {
                    reach = s.radius * 1.35;
                    along = s.radius * f.steep * 2.4;
                }
                else if (s.kind == KIND_FOOTPRINT)
                {
                    reach = s.radius * (1.25 + 0.3 * saturate(s.stretch - 1.0));
                    along = 0.0;
                }
                else if (s.kind == KIND_SMEAR)
                {
                    // The smear runs back from the record position (its newest end) over its length.
                    reach = s.radius * 1.3;
                    along = -s.smearLength;
                }
                else if (s.kind == KIND_SPLAT)
                {
                    // Box axes follow the travel direction except on steep faces (downhill).
                    float radial;
                    float2 bounds = SplatBounds(s, radial);
                    float margin = HaloMargin(s);
                    bool aligned = !(f.steep > 0.2);
                    reach = (aligned ? bounds.x : radial) + margin;
                    across = (aligned ? bounds.y : radial) + margin;
                    f.runLength = RunLength(s, f.steep);
                    along = f.runLength;
                }
                else
                {
                    float stretch = max(s.stretch, 1.0);
                    reach = s.radius * (1.15 * stretch + 0.15);
                    f.runLength = RunLength(s, f.steep);
                    along = f.runLength;
                }
                if (across < 0.0) across = reach;
                // A spray stretched along the travel direction stays narrow across it: where the
                // box is aligned with the travel (not on steep faces), it need not be square.
                if (s.kind == KIND_SPATTER && !(f.steep > 0.2)) across = min(reach, s.radius * (1.3 + 0.2 * saturate((s.stretch - 1.0) / 1.5)));
                if (s.kind != KIND_SPLAT)
                {
                    float margin = HaloMargin(s);
                    reach += margin;
                    across += margin;
                }
                f.extent = float3(reach + abs(along) * 0.5, clamp(reach * 0.6, 0.05, 0.3), across);
                f.center = s.position + f.x * (along * 0.5);
                return f;
            }

            // ---- vertex -------------------------------------------------------------

            struct Varyings
            {
                float4 position : SV_POSITION;
                float4 screen : TEXCOORD0;
                float3 ray : TEXCOORD1;
                nointerpolation uint id : TEXCOORD2;
                // The record's frame, built once per vertex instead of per pixel.
                nointerpolation float3 frameX : TEXCOORD3;
                nointerpolation float3 frameN : TEXCOORD4;
                nointerpolation float4 centerSteep : TEXCOORD5;
                nointerpolation float4 extentRun : TEXCOORD6;
                nointerpolation float2 flow : TEXCOORD7;
            };

            // Unit cube from SV_VertexID: six faces, two triangles each. cross(u, v)
            // is the outward normal, so triangles are front-facing from outside.
            float3 CubeCorner(uint vertex)
            {
                uint face = vertex / 6u, corner = vertex % 6u;
                uint k = face >> 1;
                float faceSign = (face & 1u) != 0u ? -1.0 : 1.0;
                float3 n = float3(k == 0u, k == 1u, k == 2u) * faceSign;
                float3 u = float3(k == 2u, k == 0u, k == 1u);
                float3 v = float3(k == 1u, k == 2u, k == 0u);
                if (faceSign < 0.0) { float3 t = u; u = v; v = t; }
                float2 q = corner == 0u || corner == 3u ? float2(-1, -1)
                    : corner == 1u ? float2(1, -1)
                    : corner == 5u ? float2(-1, 1) : float2(1, 1);
                return n + u * q.x + v * q.y;
            }

            Varyings Vertex(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
            {
                Varyings o = (Varyings)0;
                BloodSplat s = _RuptureBloodSplats[instanceId];
                o.id = instanceId;
                float age = _RuptureBloodTime - s.spawnTime;
                bool culled = s.radius <= 0.0 || age < 0.0 ||
                    (_RuptureBloodCullDistance > 0.0 && distance(_WorldSpaceCameraPos, s.position) > _RuptureBloodCullDistance);
                if (culled)
                {
                    // Every vertex of the instance collapses to one point: zero-area triangles.
                    o.position = float4(0, 0, 0, 1);
                    return o;
                }
                SplatFrame f = BuildFrame(s);
                float3 local = CubeCorner(vertexId) * f.extent;
                float3 world = f.center + f.x * local.x + f.n * local.y + f.z * local.z;
                o.position = UnityWorldToClipPos(world);
                o.screen = ComputeScreenPos(o.position);
                o.ray = UnityWorldToViewPos(world) * float3(-1, -1, 1);
                o.frameX = f.x;
                o.frameN = f.n;
                o.centerSteep = float4(f.center, f.steep);
                o.extentRun = float4(f.extent, f.runLength);
                o.flow = f.flow;
                return o;
            }

            // ---- stain field --------------------------------------------------------

            // Irregular crown: 7-15 spikes with jittered positions, random widths and
            // lengths. Evaluates the angular cell and both neighbours so spikes never clip.
            float Crown(BloodSplat s, float angle)
            {
                float cells = 7.0 + floor(Rand(s.seed, 1u) * 9.0);
                float x = (angle / TAU + Rand(s.seed, 2u)) * cells;
                float cell = floor(x);
                float crown = 0.0;
                [unroll] for (int j = -1; j <= 1; j++)
                {
                    float c = cell + j;
                    uint index = (uint)(c - cells * floor(c / cells));
                    float center = c + 0.5 + (Rand(s.seed, 700u + index) - 0.5) * 0.6;
                    float width = 0.1 + 0.22 * Rand(s.seed, 800u + index);
                    float spike = pow(Rand(s.seed, 900u + index), 1.6);
                    crown = max(crown, spike * pow(saturate(1.0 - abs(x - center) / width), 1.5));
                }
                return crown;
            }

            // Gravity runs from the stain's core down a steep face: 1-4 rivulets that
            // ease to their length over a few seconds, wobble, taper and end in a bead.
            void AddRuns(BloodSplat s, SplatFrame f, float2 p, float age, float core, inout float d, inout float h)
            {
                if (f.runLength <= 0.0) return;
                uint runs = min(4u, 1u + (uint)(saturate(s.volume) * 2.5 + Rand(s.seed, 4u) * 1.5));
                [loop] for (uint r = 0u; r < runs; r++)
                {
                    float ra = Rand(s.seed, 400u + r), rb = Rand(s.seed, 500u + r), rc = Rand(s.seed, 600u + r);
                    float maxLength = f.runLength * (0.45 + 0.55 * ra);
                    float runLength = maxLength * (1.0 - exp(-age / (2.0 + 5.0 * rb)));
                    float startX = core * (0.2 + 0.5 * rc);
                    float startZ = (rb - 0.5) * core * 1.4;
                    float width0 = clamp(core * (0.08 + 0.1 * ra), 0.002, 0.012);
                    float x = p.x - startX;
                    float wobble = (Noise1(x * 18.0 + ra * 50.0) - 0.5) * 0.012 + sin(x * 7.0 + rc * 6.0) * 0.004;
                    float width = width0 * (1.0 - 0.45 * saturate(x / max(maxLength, 1e-4)));
                    float dr = x >= 0.0 && x <= runLength ? abs(p.y - startZ - wobble) - width : 1e3;
                    float tipWobble = (Noise1(runLength * 18.0 + ra * 50.0) - 0.5) * 0.012 + sin(runLength * 7.0 + rc * 6.0) * 0.004;
                    dr = min(dr, length(float2(x - runLength, p.y - startZ - tipWobble)) - width0 * 1.3);
                    d = min(d, dr);
                    h = max(h, saturate(-dr / max(width0 * 0.6, 0.001)) * 0.6);
                }
            }

            // Spray density of a spatter at q (flow-aligned, metres): a Gaussian lobe,
            // pushed forward and stretched along the flow for oblique sprays.
            float SprayDensity(float2 q, float radius, float stretch, float directional)
            {
                float2 rel = (q - float2(radius * 0.35 * directional, 0.0)) / float2(stretch, 1.0);
                float rn = length(rel) / radius;
                return exp(-rn * rn * 2.5);
            }

            // Spatter lands in place, never by scaling: material near the origin arrives
            // first and the outermost drops about 60 ms later. Returns when q is reached.
            float SprayArrival(float2 q, float radius, float stretch)
            {
                return 0.06 * saturate(length(q / float2(stretch, 1.0)) / radius);
            }

            // One layer of droplets on a jittered grid: each cell holds at most one drop,
            // kept with the spray density, sized by a power law and drawn out into a tail
            // pointing away from the origin. Cells smaller than a few pixels collapse into
            // their expected coverage (returned as haze) instead of aliasing into sparkle.
            float DropletLayer(BloodSplat s, uint salt, float2 q, float age, float stretch, float directional, float cell, float sizeScale,
                float probability, float pixel, inout float d, inout float h)
            {
                float radius = s.radius;
                float resolved = smoothstep(2.5, 5.0, cell / max(pixel, 1e-5));
                // The densest neighbouring cell is at most 1.5 cells closer to the spray centre;
                // where even that keeps almost no drops, skip the 3x3 search.
                float reachable = SprayDensity(q - normalize(q + 1e-6) * min(length(q), 1.5 * cell), radius, stretch, directional);
                if (resolved > 0.0 && reachable * probability > 0.015)
                {
                    // Drops sit in the middle 70 % of their cell and reach at most 0.6 cells, so
                    // only the cell and its three neighbours on q's side can reach q.
                    float2 grid = floor(q / cell);
                    float2 toward = frac(q / cell) < 0.5 ? -1.0 : 1.0;
                    [unroll] for (int y = 0; y <= 1; y++)
                    [unroll] for (int x = 0; x <= 1; x++)
                    {
                        float2 id = grid + float2(x, y) * toward;
                        uint cellSeed = HashU(s.seed ^ HashU((uint)(int)id.x * 73856093u ^ (uint)(int)id.y * 19349663u ^ salt));
                        float2 position = (id + 0.15 + 0.7 * float2(Rand(cellSeed, 1u), Rand(cellSeed, 2u))) * cell;
                        float density = SprayDensity(position, radius, stretch, directional) * probability;
                        if (Rand(cellSeed, 3u) > density) continue;
                        // Each drop appears at its own arrival time and spreads around its
                        // own centre over 25 ms; the pattern itself never moves.
                        float landed = saturate((age - SprayArrival(position, radius, stretch) * (0.7 + 0.6 * Rand(cellSeed, 6u))) / 0.025);
                        if (landed <= 0.0) continue;
                        float size = min(cell * sizeScale * (0.15 + 0.85 * pow(Rand(cellSeed, 4u), 3.0)) * (0.45 + 0.55 * landed), 0.6 * cell);
                        float2 radial = normalize(position - float2(radius * 0.35 * directional, 0.0) + 1e-6);
                        float2 lq = q - position;
                        float2 a = float2(dot(lq, radial), dot(lq, float2(-radial.y, radial.x)));
                        float rn = length(position) / radius;
                        float tail = min(1.0 + (1.0 + 2.0 * directional) * saturate(rn) * Rand(cellSeed, 5u), 0.6 * cell / size);
                        if (a.x > 0.0) a.x /= tail;
                        float dd = length(a) - size;
                        d = min(d, dd);
                        h = max(h, saturate(-dd / (size * 0.6)) * 0.55 * resolved);
                    }
                }
                // Mean drop area per cell, scaled by the local keep probability, once the drops there have landed.
                float front = saturate((age - SprayArrival(q, radius, stretch)) / 0.03);
                return (1.0 - resolved) * front * SprayDensity(q, radius, stretch, directional) * probability * sizeScale * sizeScale * 0.45;
            }

            // High-velocity spatter (gunshot exit, through-shot): a clumpy core, spines
            // radiating from it, a layer of drops and a mist of fine specks over a faint
            // aerosol haze, all thrown forward and stretched for oblique sprays.
            // haloEdge is the edge distance the rain halo grows from: the core, streaks and runs
            // only. Droplets are searched in grid cells, so their distance is valid only near
            // each drop and a halo around them would end in cell squares; under rain the drops
            // dissolve into wash instead: a broad, uneven diluted film, densest where most blood
            // was thrown, reaching about as far as halos around the outer drops would.
            float EvaluateSpatter(BloodSplat s, SplatFrame f, float2 p, float age, float pixel, out float edge, out float haze,
                out float haloEdge, out float wash)
            {
                float radius = s.radius;
                float stretch = max(s.stretch, 1.0);
                float directional = saturate((stretch - 1.0) / 1.5);
                float volume = saturate(s.volume);
                float2 forward = f.flow, side = float2(-f.flow.y, f.flow.x);
                float2 q = float2(dot(p, forward), dot(p, side));
                float2 seedOffset = float2(Rand(s.seed, 11u), Rand(s.seed, 12u)) * 97.0;
                float core = CoreRadius(s);
                // Beyond the longest possible streak and where the spray has thinned out,
                // nothing lands: skip the whole evaluation (most of the box).
                float haloMargin = HaloMargin(s);
                float spineReach = core * (1.3 + 3.8 * (1.0 + 0.8 * directional)) + haloMargin;
                wash = 0.0;
                if (haloMargin > 0.0101)
                    wash = saturate(SprayDensity(q, radius * 1.4, stretch, directional) * (1.6 + 1.2 * volume))
                        * (0.55 + 0.45 * Fbm(q / radius * 2.0 + seedOffset * 0.7));
                if (length(q) > spineReach && SprayDensity(q, radius, stretch, directional) < 0.003 && f.runLength <= 0.0)
                {
                    edge = 1e3;
                    haloEdge = 1e3;
                    haze = 0.0;
                    return 0.0;
                }

                float2 cq = q / float2(lerp(1.0, 1.5, directional), 1.0);
                float dc = length(cq) - core * 0.45;
                // Lobes reach 1.55 core and the noise 0.6 more: farther out, the plain
                // distance is a close enough edge distance and the core is skipped.
                if (dc < core * 1.75)
                {
                    [unroll] for (uint b = 0u; b < 5u; b++)
                    {
                        float angle = lerp(Rand(s.seed, 20u + b) * TAU, (Rand(s.seed, 20u + b) - 0.5) * 2.0, directional);
                        float2 c = float2(cos(angle), sin(angle)) * core * (0.3 + 0.7 * Rand(s.seed, 30u + b));
                        dc = SmoothMin(dc, length(cq - c) - core * (0.2 + 0.35 * Rand(s.seed, 40u + b)), core * 0.2);
                    }
                    // Two noise scales: lumps break the outline, finer noise punches holes and gaps.
                    dc += (Fbm(q / core * 1.7 + seedOffset) - 0.5) * core * 0.7;
                    dc += (ValueNoise(q / core * 5.5 + seedOffset * 1.3) - 0.5) * core * 0.45;
                }
                else dc -= core * 1.15;
                // The core fills in over 50 ms: its outline is eroded and recedes, the
                // noise stays fixed in place, so lobes join up rather than zooming.
                dc += core * 0.35 * (1.0 - saturate(age / 0.05));
                float d = dc;
                float h = saturate(-dc / (core * 0.35)) * (0.6 + 0.4 * volume);

                // Streaks: short wedges that leave the core from points on its rim (not
                // from one shared centre), roughly radial with jitter, mostly short with
                // a few long ones, breaking up into dashes toward the tip and often ending
                // in an elongated drop.
                uint spines = 3u + (uint)(volume * 6.0 + Rand(s.seed, 5u) * 3.0);
                float qLength = length(q);
                [loop] for (uint k = 0u; k < spines; k++)
                {
                    float r2 = Rand(s.seed, 200u + k);
                    // Most streaks are short: skip those that cannot reach q before any trigonometry.
                    float longest = core * (0.6 + 2.6 * pow(r2, 2.5)) * (1.0 + 0.8 * directional);
                    if (qLength > core * 1.05 + longest * 1.25 + core * 0.25 + haloMargin) continue;
                    float r1 = Rand(s.seed, 100u + k), r3 = Rand(s.seed, 300u + k);
                    float r4 = Rand(s.seed, 350u + k), r5 = Rand(s.seed, 380u + k);
                    float heading = (r1 - 0.5) * lerp(TAU, 1.8, directional);
                    float2 rim = float2(cos(heading), sin(heading));
                    float2 origin = rim * core * (0.3 + 0.4 * r5) * float2(lerp(1.0, 1.5, directional), 1.0);
                    float turn = heading + (r4 - 0.5) * 0.5;
                    float2 direction = float2(cos(turn), sin(turn));
                    float spineLength = core * (0.6 + 2.6 * pow(r2, 2.5)) * (1.0 + 0.8 * directional * max(direction.x, 0.0));
                    float2 local = q - origin;
                    float along = dot(local, direction);
                    float across = dot(local, float2(-direction.y, direction.x));
                    // Far from this streak and its tip drop: nothing to draw.
                    if (along < -core * 0.2 - haloMargin || along > spineLength * 1.25 + core * 0.25 + haloMargin ||
                        abs(across) > core * 0.25 + haloMargin) continue;
                    // A streak is drawn out by fluid skidding outward: its visible length
                    // advances over the first 40 ms, the tip drop lands at the end.
                    float drawn = saturate((age - 0.004) / 0.04);
                    float t = saturate(along / spineLength);
                    float breakup = saturate((Noise1(t * 7.0 + r3 * 30.0) - (0.1 + 0.6 * t * t)) * 5.0 + 0.4 * (1.0 - t));
                    float width = core * (0.07 + 0.09 * r3) * pow(1.0 - t, 1.3) * breakup;
                    float ds = along >= 0.0 && along <= spineLength * drawn ? abs(across) - width : 1e3;
                    if (r4 > 0.35 && drawn >= 1.0)
                    {
                        // Teardrop at the tip, drawn out along the streak.
                        float2 tip = local - direction * spineLength * (1.08 + 0.1 * r5);
                        float2 drop = float2(dot(tip, direction) / 2.2, dot(tip, float2(-direction.y, direction.x)));
                        ds = min(ds, length(drop) - core * (0.035 + 0.05 * r4));
                    }
                    d = min(d, ds);
                    h = max(h, saturate(-ds / max(width * 0.8, 0.0008)) * 0.5);
                }

                // Runs are drawn before the droplets so they keep their halo.
                AddRuns(s, f, p, age, core, d, h);
                haloEdge = d;
                haze = DropletLayer(s, 0xA511u, q, age, stretch, directional, radius * 0.085, 0.45, 0.25 + 0.7 * volume, pixel, d, h);
                haze += DropletLayer(s, 0x5EEDu, q, age, stretch, directional, radius * 0.03, 0.4, 0.6 + 0.4 * volume, pixel, d, h);
                haze += DropletLayer(s, 0x0157u, q, age, stretch, directional, radius * 0.012, 0.35, 0.9, pixel, d, h);
                // Aerosol deposit: a faint stain under the whole spray, densest at the core.
                haze += SprayDensity(q, radius * 0.7, stretch, directional) * (0.12 + 0.22 * volume)
                    * saturate((age - SprayArrival(q, radius, stretch)) / 0.03);
                edge = d;
                return h;
            }

            float EllipseDistance(float2 q, float2 radii)
            {
                return (length(q / radii) - 1.0) * min(radii.x, radii.y);
            }

            // Shoe print in (walk direction, side) metres: ball and heel pads joined by a
            // waist on the outer edge, chevron lugs that print alone when the sole carried
            // little blood and fill in when it carried a lot, patchy transfer, and a toe-off
            // smear for fast steps. Left prints are mirrored.
            float EvaluateFootprint(BloodSplat s, float2 p, out float edge)
            {
                float footLength = s.radius * 2.0;
                float blood = saturate(s.volume);
                float2 seedOffset = float2(Rand(s.seed, 11u), Rand(s.seed, 12u)) * 97.0;
                float2 q = float2(p.x, s.side < 0.0 ? -p.y : p.y) / footLength;
                float slip = saturate(s.stretch - 1.0);
                float2 ball = q - float2(0.2, 0.02);
                if (ball.x > 0.0) ball.x /= 1.0 + slip * 0.6;
                float d = EllipseDistance(ball, float2(0.31, 0.19));
                d = SmoothMin(d, EllipseDistance(q - float2(-0.31, -0.01), float2(0.19, 0.15)), 0.04);
                float2 waistA = float2(-0.25, -0.04), waistB = float2(0.08, -0.03);
                float t = saturate(dot(q - waistA, waistB - waistA) / dot(waistB - waistA, waistB - waistA));
                d = SmoothMin(d, length(q - lerp(waistA, waistB, t)) - 0.085, 0.05);
                d += (ValueNoise(q * 14.0 + seedOffset) - 0.5) * 0.03;
                float lugs = frac((q.x + abs(q.y) * 0.7) / 0.055 + Rand(s.seed, 15u));
                float lug = smoothstep(0.2, 0.35, lugs) * (1.0 - smoothstep(0.7, 0.85, lugs));
                float pattern = lerp(lug, 1.0, saturate((blood - 0.3) / 0.4) * 0.85);
                // A sole low on blood prints only where it pressed hardest: ball and heel first.
                float pressure = Fbm(q * 5.0 + seedOffset) + 0.2 * (abs(q.x) - 0.1);
                float transfer = smoothstep(0.8 - 0.75 * blood, 0.95 - 0.7 * blood, pressure);
                edge = d * footLength;
                return saturate(-d / 0.03) * pattern * transfer * (0.2 + 0.4 * blood);
            }

            // Drag smear in (drag direction, side) metres: a band running back from the
            // record position over its length, brushed with streaks along the drag, with a
            // ragged, wandering edge and gaps where the body lifted off the floor.
            // Segments of one drag join end to end: every irregularity eases out toward
            // both ends, so neighbours meet with the same centre line, width and streak
            // lanes. The ends are cut square through cut (each pixel belongs to exactly one
            // segment, so no gap and no doubled film), while the thickness profile itself
            // runs on past them, so the cut puts no false edge into the liquid normal or rim.
            float EvaluateSmear(BloodSplat s, float2 p, out float edge, out float cut)
            {
                float width = s.radius;
                float strokeLength = max(s.smearLength, 0.01);
                float blood = saturate(s.volume);
                float2 seedOffset = float2(Rand(s.seed, 11u), Rand(s.seed, 12u)) * 97.0;
                float t = saturate(-p.x / strokeLength);
                float envelope = sin(t * PI);
                float wander = (ValueNoise(float2(p.x * 3.0, 0.5) + seedOffset) - 0.5) * width * 0.6 * envelope;
                float halfWidth = width * (0.95 + 0.5 * (ValueNoise(float2(p.x * 2.0, 5.5) + seedOffset) - 0.5) * envelope);
                halfWidth *= 1.0 + (ValueNoise(p * 28.0 + seedOffset) - 0.5) * 0.3 * envelope;
                float dy = abs(p.y - wander) - halfWidth;
                float dx = max(p.x, -strokeLength - p.x);
                // The ends are cut along the bisector with the neighbouring segment (angles
                // from the record; 0 is square), so bends leave neither a wedge gap nor overlap.
                // A free end (no neighbour: |angle| beyond FREE_END) is where the drag began or
                // currently stops: ragged, and thinning out as the body lifts off.
                bool freeHead = abs(s.headCut) > FREE_END, freeTail = abs(s.side) > FREE_END;
                float raggedHead = (ValueNoise(float2(p.y * 14.0, 2.5) + seedOffset) - 0.3) * halfWidth * 0.8;
                float raggedTail = (ValueNoise(float2(p.y * 14.0, 6.5) + seedOffset) - 0.3) * halfWidth * 0.8;
                bool inside = (freeHead ? p.x <= raggedHead : dot(p, float2(cos(s.headCut), sin(s.headCut))) <= 0.0) &&
                    (freeTail ? p.x >= -strokeLength - raggedTail : dot(p - float2(-strokeLength, 0.0), float2(cos(s.side), sin(s.side))) >= 0.0);
                cut = inside ? 1.0 : 0.0;
                float taper = (freeHead ? saturate((raggedHead - p.x) / (halfWidth * 1.5)) : 1.0) *
                    (freeTail ? saturate((p.x + strokeLength + raggedTail) / (halfWidth * 1.2)) : 1.0);
                edge = dy;
                // Streak lanes are a function of the distance from the centre line, bent and
                // varied only away from the ends.
                float across = (p.y - wander) / max(halfWidth, 1e-4);
                float2 lane = float2(p.x * 0.8 * envelope, across * 9.0 + (ValueNoise(float2(p.x * 4.0, 9.5) + seedOffset) - 0.5) * 2.0 * envelope);
                float streaks = lerp(ValueNoise(lane + 3.1), ValueNoise(lane * float2(2.0, 2.6) + 7.7), 0.4);
                float lift = lerp(1.0, smoothstep(0.3, 0.5, Fbm(float2(p.x * 2.5, 3.5) + seedOffset)), envelope);
                float h = saturate(-dy / (halfWidth * 0.35 + 0.002)) * lerp(0.35, 1.0, streaks) * lerp(0.3, 1.0, lift)
                    * (0.25 + 0.5 * blood) * sqrt(taper);
                return max(0.0, h - 0.05);
            }

            // Thickness in [0, 1] (0 outside the stain), the signed edge distance in metres
            // (negative inside) and an extra translucent haze coverage, in decal-plane
            // coordinates p = (x, z). pixel is the footprint of one screen pixel in metres.
            // cut is a hard 0/1 mask on top of the antialiased coverage (square smear ends).
            // haloEdge is the edge distance the rain halo grows from; wash an extra diluted film
            // under rain (spray droplets).
            float EvaluateStain(BloodSplat s, SplatFrame f, float2 p, float age, float pixel, out float edge, out float haze, out float cut,
                out float haloEdge, out float wash)
            {
                haze = 0.0;
                wash = 0.0;
                cut = 1.0;
                if (s.kind == KIND_SPATTER) return EvaluateSpatter(s, f, p, age, pixel, edge, haze, haloEdge, wash);
                if (s.kind == KIND_FOOTPRINT)
                {
                    float footprint = EvaluateFootprint(s, p, edge);
                    haloEdge = edge;
                    return footprint;
                }
                if (s.kind == KIND_SMEAR)
                {
                    float smear = EvaluateSmear(s, p, edge, cut);
                    haloEdge = edge;
                    return smear;
                }
                float radius = s.radius;
                float2 seedOffset = float2(Rand(s.seed, 11u), Rand(s.seed, 12u)) * 97.0;
                float h = 0.0;
                float d = 1e3;
                if (s.kind == KIND_POOL)
                {
                    // Grows toward its final radius; slopes pull it downhill and stretch it.
                    float grown = radius * max(1.0 - exp(-age / max(s.growth, 0.05)), 0.06);
                    float2 q = p - float2(f.steep * grown * 1.2, 0.0);
                    q.x /= 1.0 + f.steep * 1.6;
                    float dp = length(q) - grown * 0.62;
                    [unroll] for (uint b = 0u; b < 4u; b++)
                    {
                        float angle = Rand(s.seed, 20u + b) * TAU;
                        float2 c = float2(cos(angle), sin(angle)) * grown * (0.25 + 0.3 * Rand(s.seed, 30u + b));
                        dp = SmoothMin(dp, length(q - c) - grown * (0.3 + 0.2 * Rand(s.seed, 40u + b)), grown * 0.25);
                    }
                    // World-fixed noise: the front advances through fixed irregularities
                    // instead of the whole outline swimming as the pool grows.
                    dp += (Fbm(p / radius * 2.2 + seedOffset) - 0.5) * grown * 0.35;
                    edge = dp;
                    haloEdge = dp;
                    return sqrt(saturate(-dp / (grown * 0.3 + 0.004)));
                }

                float spread = 0.55 + 0.45 * saturate(age / 0.12);
                float stretch = max(s.stretch, 1.0);
                float directional = saturate((stretch - 1.0) / 1.5);
                float2 forward = f.flow, side = float2(-f.flow.y, f.flow.x);
                float2 q = float2(dot(p, forward), dot(p, side));
                float a = radius * stretch * spread, b = radius * spread;
                float2 e = q / float2(q.x > 0.0 ? a : a * 0.7, b);
                // Beyond the farthest crown spike and noise, and beyond any rain halo, the plain
                // ellipse distance is a lower bound of the edge distance that changes nothing
                // drawn there: skip the crown and the noise (most of the box).
                d = (length(e) - SplatOutline(s)) * min(a, b);
                if (!(d > HaloMargin(s)))
                {
                    float angle = atan2(e.y, e.x);
                    float crown = Crown(s, angle)
                        * (0.06 + 0.45 * saturate(s.volume))
                        * lerp(1.0, saturate(0.15 + 0.85 * cos(angle)), directional);
                    float edgeNoise = (Fbm(p / radius * 3.0 + seedOffset) - 0.5) * 0.35;
                    d = (length(e) - 1.0 - crown - edgeNoise) * min(a, b);
                }
                h = saturate(-d / (0.4 * b + 0.002)) * (0.45 + 0.55 * saturate(s.volume * 2.0));

                uint satellites = min(10u, (uint)(2.0 + Rand(s.seed, 3u) * 4.0 + saturate(s.volume) * 3.0 + min(stretch - 1.0, 3.0)));
                // Every drop sits at its reach from the centre and is drawn out by at most
                // 1 + 1.2 directional: a drop whose ring misses q (with the rain halo) is skipped
                // before its heading and trigonometry, which is most drops for most pixels.
                float rho = length(q), haloMargin = HaloMargin(s), elongation = 1.0 + directional * 1.2;
                [loop] for (uint k = 0u; k < satellites; k++)
                {
                    float r2 = Rand(s.seed, 200u + k), r3 = Rand(s.seed, 300u + k);
                    float reach = lerp(radius * (1.3 + 1.4 * r2), a * (1.05 + 0.6 * r2) + radius * 0.25, directional) * spread;
                    float drop = radius * (0.05 + 0.14 * r3 * r3);
                    if (abs(rho - reach) > (drop + haloMargin) * elongation) continue;
                    float r1 = Rand(s.seed, 100u + k);
                    float heading = lerp(r1 * TAU, (r1 - 0.5) * 1.1, directional);
                    float2 c = float2(cos(heading), sin(heading)) * reach;
                    float2 dir = normalize(c + 1e-5);
                    float2 lq = q - c;
                    float2 along = float2(dot(lq, dir), dot(lq, float2(-dir.y, dir.x)));
                    float ds = length(along / float2(elongation, 1.0)) - drop;
                    d = min(d, ds);
                    h = max(h, saturate(-ds / (drop * 0.7)) * 0.5);
                }
                AddRuns(s, f, p, age, radius, d, h);
                edge = d;
                haloEdge = d;
                return h;
            }

            // ---- fragment -----------------------------------------------------------

            struct GBufferOutput
            {
                half4 albedo : SV_Target0;
                half4 specular : SV_Target1;
                half4 normal : SV_Target2;
                half4 emission : SV_Target3;
            };

            GBufferOutput Fragment(Varyings i)
            {
                BloodSplat s = _RuptureBloodSplats[i.id];
                SplatFrame f;
                f.x = i.frameX;
                f.n = i.frameN;
                f.z = cross(f.x, f.n);
                f.center = i.centerSteep.xyz;
                f.steep = i.centerSteep.w;
                f.extent = i.extentRun.xyz;
                f.runLength = i.extentRun.w;
                f.flow = i.flow;
                float age = _RuptureBloodTime - s.spawnTime;

                float2 uv = i.screen.xy / i.screen.w;
                float depth = Linear01Depth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0, 0)));
                float3 viewPosition = i.ray * (_ProjectionParams.z / i.ray.z) * depth;
                float3 world = mul(unity_CameraToWorld, float4(viewPosition, 1)).xyz;
                float3 relative = world - f.center;
                float3 local = float3(dot(relative, f.x), dot(relative, f.n), dot(relative, f.z));
                clip(f.extent - abs(local));

                float3 surfaceNormal = normalize(tex2Dlod(_NormalsCopy, float4(uv, 0, 0)).xyz * 2.0 - 1.0);
                float fade = smoothstep(0.45, 0.75, dot(surfaceNormal, f.n));
                float plane = dot(world - s.position, f.n);
                if (s.kind == KIND_POOL)
                {
                    // Liquid stays on its own level: never climbs a curb, never drops off a ledge.
                    fade *= 1.0 - smoothstep(0.01, 0.03, plane);
                    fade *= 1.0 - smoothstep(0.02, 0.05, -plane);
                }
                else
                {
                    fade *= 1.0 - smoothstep(0.55, 1.0, abs(local.y) / f.extent.y);
                }

                float2 p = float2(dot(world - s.position, f.x), dot(world - s.position, f.z));
                float pixel = max(length(ddx(p)), length(ddy(p)));
                // Faces the stain does not lie on (walls inside a floor box, characters) end here.
                clip(fade - 1e-3);
                float edge, haze, cut, haloEdge, sprayWash;
                float h = EvaluateStain(s, f, p, age, pixel, edge, haze, cut, haloEdge, sprayWash);
                // Nothing here and beyond the widest rain halo: done before the rain lookups.
                float haloMargin = HaloMargin(s);
                bool rained = haloMargin > 0.0101;
                clip(cut > 0.0 && (h > 0.0 || haze > 0.0 || haloEdge < haloMargin || (rained && sprayWash > 0.003)) ? 1.0 : -1.0);

                // Rain: under open sky a stain thins, bleeds a diluted halo and washes away
                // with the rain that fell since it landed; a surface that is wet right now
                // rewets even dried blood. Sheltered stains are untouched.
                float exposure = RainExposure(world);
                float wash = exposure * saturate(max(_RuptureBloodRainTime - s.rainAtSpawn, 0.0) / WASH_RAIN_SECONDS);
                float wetNow = exposure * saturate(_SurfaceWetIntensity);
                // Rain dissolves thin, small blood first: within about a centimetre of an edge
                // (fine droplets whole, the rims of everything else) blood washes up to 2.2 times
                // as fast as deep inside a large stain, so drops shrink and the specks go first.
                // Unresolved specks (haze) take the fast rate, halos the stain's own.
                float washLocal = saturate(wash * lerp(2.2, 1.0, saturate(-edge / 0.012)));
                float washFast = saturate(wash * 2.2);
                // Dilution shows early (the first minute of rain), removal comes last.
                float dilute = saturate(wash * 1.8);
                h *= 1.0 - 0.6 * saturate(washLocal * 1.8);
                float haloWidth = 0.01 + 0.5 * s.radius * dilute;
                float halo = haloEdge > 0.0 ? dilute * 0.35 * (1.0 - smoothstep(0.0, haloWidth, haloEdge)) : 0.0;
                // Dissolved spray droplets: a broad diluted film over the spray.
                halo = max(halo, dilute * 0.45 * sprayWash);
                // Guard for stain parts that reach the box (spray droplets far out): the halo
                // fades out before a box face instead of ending in a straight line.
                float2 inset = f.extent.xz - abs(local.xz);
                halo *= saturate(min(inset.x, inset.y) / max(0.5 * haloWidth, 0.002));

                // One-pixel antialiased outline; the interior keeps its thickness-driven look.
                // Unresolved spray (haze) and diluted rain halos add translucent coverage on their own.
                float coverage = max(max(
                    saturate(h / max(fwidth(h), 1e-4)) * (1.0 - smoothstep(0.6, 1.0, washLocal)),
                    saturate(haze) * (1.0 - smoothstep(0.6, 1.0, washFast))),
                    saturate(halo) * (1.0 - smoothstep(0.6, 1.0, wash))) * fade;
                clip(coverage - 1e-3);

                float thick = saturate(h * 1.4);
                float dryTime = max(_RuptureBloodDryTime, 1.0);
                float dry = smoothstep(0.0, 1.0, saturate(age / (dryTime * (0.2 + 1.3 * thick)))) * (1.0 - 0.8 * wetNow);
                float rim = saturate(1.0 - (-edge) / (0.004 + 0.06 * s.radius));
                float rimDark = rim * smoothstep(0.1, 0.6, dry);
                float variation = 0.9 + 0.2 * ValueNoise(p * 60.0 + float2(Rand(s.seed, 13u), Rand(s.seed, 14u)) * 31.0);

                // Gamma-space albedo, as EFT's G-buffer stores it.
                float3 fresh = lerp(float3(0.22, 0.012, 0.01), float3(0.12, 0.004, 0.003), thick);
                float3 dried = lerp(float3(0.13, 0.04, 0.028), float3(0.06, 0.015, 0.01), thick);
                float3 albedo = lerp(fresh, dried, dry) * (1.0 - 0.55 * rimDark) * variation;
                // Rain-diluted blood turns a lighter, watery red.
                albedo = lerp(albedo, float3(0.3, 0.05, 0.045) * variation, 0.65 * dilute);
                // Fresh thin films let the floor show through; dried films are an opaque crust.
                float albedoCoverage = coverage * lerp(lerp(0.7, 1.0, thick), lerp(0.85, 1.0, thick), dry) * lerp(1.0, 0.6, dilute);

                // RT1 alpha is both the blend factor and the stored smoothness, so the
                // result is c^2 + dst * (1 - c). Writing sqrt(smoothness) keeps a fully
                // covered pixel close to the target smoothness for any floor value.
                float f0 = lerp(0.17, 0.09, dry);
                float smoothness = lerp(lerp(lerp(0.8, 0.95, thick), lerp(0.1, 0.22, thick), dry), 0.9, wetNow);
                // A diluted halo is mostly tinted water: keep its sheen as faint as its colour.
                float specularCoverage = coverage * sqrt(smoothness) * (h > 0.0 ? 1.0 : 0.5);

                // Liquid surface: the decal normal, tilted by the thickness gradient
                // (meniscus, domed droplets). Thin and dried films keep the floor detail.
                float2 dpx = ddx(p), dpy = ddy(p);
                float dhx = ddx(h), dhy = ddy(h);
                float det = dpx.x * dpy.y - dpx.y * dpy.x;
                float2 gradient = abs(det) > 1e-12
                    ? float2(dpy.y * dhx - dpx.y * dhy, dpx.x * dhy - dpy.x * dhx) / det
                    : float2(0, 0);
                // Pools and drips are domed liquid; spray specks, prints and smears are thin films.
                float liquidHeight = s.kind == KIND_SPLAT || s.kind == KIND_POOL ? 0.0025 : 0.0008;
                float2 tilt = gradient * liquidHeight * (1.0 - 0.6 * dry);
                float tiltLength = length(tilt);
                if (tiltLength > 0.8) tilt *= 0.8 / tiltLength;
                float3 bloodNormal = normalize(f.n - f.x * tilt.x - f.z * tilt.y);
                float normalCoverage = coverage * saturate(thick * 1.6) * lerp(1.0, 0.4, dry);

                float3 ambient = 0;
                #if defined(LIGHTPROBE_SH)
                    ambient = max(0, ShadeSH9(float4(surfaceNormal, 1)));
                    #if defined(UNITY_COLORSPACE_GAMMA)
                        ambient = LinearToGammaSpace(ambient);
                    #endif
                #endif
                float3 emission = ambient * albedo;
                #if !defined(UNITY_HDR_ON)
                    emission = exp2(-emission);
                #endif

                if (_ThermalVisionOn > 0.0)
                {
                    // EFT's material remap; fresh blood starts hot and cools as it dries.
                    albedo = clamp(albedo * _Temperature.z * (1.0 - 0.85 * dry), _Temperature.x, _Temperature.y) + _Temperature.w;
                }

                GBufferOutput o;
                o.albedo = half4(albedo, albedoCoverage);
                o.specular = half4(f0, f0, f0, specularCoverage);
                o.normal = half4(bloodNormal * 0.5 + 0.5, normalCoverage);
                o.emission = half4(emission, albedoCoverage);
                return o;
            }
            ENDCG
        }
    }
}
