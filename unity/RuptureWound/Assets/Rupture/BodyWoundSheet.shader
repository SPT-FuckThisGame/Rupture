// Draws the shared body wound sheet once: 8 x 8 tiles, one precomputed shape each.
//
// R  signed edge distance of the blood film, 0.5 at the outline (EDGE_SCALE per tile half size).
//    Lowering the threshold grows a stain, raising it shrinks one, and edges stay sharp when magnified.
// G  film thickness inside the outline; outside it, the density of the unresolved mist around the splat.
// B  damage: hole or tear, 0.5 at its outline.
// A  soak field: 1 at the centre, 0 where blood never reaches. For runs, the arrival order along the run.
//
// Rows: 0-1 entry, 2-3 exit, 4 graze, 5 strike on gear, 6 run (+x is downhill), 7 fine spray.
// It is drawn once, so detail here costs nothing per frame.
Shader "Hidden/Rupture/BodyWoundSheet"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Fragment
            #pragma target 4.5
            #include "UnityCG.cginc"

            #define TILES 8.0
            #define TAU 6.2831853
            #define EDGE_SCALE 2.0

            uint HashU(uint x)
            {
                x ^= x >> 16; x *= 0x7feb352du;
                x ^= x >> 15; x *= 0x846ca68bu;
                x ^= x >> 16;
                return x;
            }

            float Rand(uint seed, uint salt) { return HashU(seed ^ (salt * 0x9E3779B9u)) * (1.0 / 4294967296.0); }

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
                return lerp(lerp(Hash21(i), Hash21(i + float2(1, 0)), u.x), lerp(Hash21(i + float2(0, 1)), Hash21(i + float2(1, 1)), u.x), u.y);
            }

            float Fbm(float2 p)
            {
                float sum = 0.0, amplitude = 0.5;
                for (int octave = 0; octave < 5; octave++)
                {
                    sum += amplitude * ValueNoise(p);
                    p = p * 2.03 + 17.1;
                    amplitude *= 0.5;
                }
                return sum / 0.96875;
            }

            float SmoothMin(float a, float b, float k)
            {
                float h = saturate(0.5 + 0.5 * (b - a) / k);
                return lerp(b, a, h) - k * h * (1.0 - h);
            }

            // Clumpy core: metaballs around the centre with a two-scale ragged outline.
            float Core(float2 p, uint seed, float radius, float2 offset)
            {
                float d = length(p) - radius * 0.6;
                for (uint b = 0u; b < 7u; b++)
                {
                    float angle = Rand(seed, 20u + b) * TAU;
                    float2 c = float2(cos(angle), sin(angle)) * radius * (0.3 + 0.6 * Rand(seed, 30u + b));
                    d = SmoothMin(d, length(p - c) - radius * (0.2 + 0.35 * Rand(seed, 40u + b)), radius * 0.2);
                }
                // Three scales of raggedness: lobes, bites out of the outline, and a crisp broken rim.
                d += (Fbm(p / radius * 1.4 + offset) - 0.5) * radius * 1.1;
                d += (Fbm(p * 13.0 + offset) - 0.5) * radius * 0.55;
                d += (ValueNoise(p * 55.0 + offset) - 0.5) * 0.028;
                return d;
            }

            // Where thrown blood lands: densest at the centre, patchy, and heavier to one side.
            float SprayDensity(float2 p, uint seed, float2 offset, float spread)
            {
                float r = length(p), angle = Rand(seed, 60u) * TAU;
                float side = r > 1e-4 ? dot(p / r, float2(cos(angle), sin(angle))) : 0.0;
                float reach = spread * (1.0 + 0.35 * side);
                float patches = smoothstep(0.25, 0.75, Fbm(p * 4.5 + offset * 0.7));
                return exp(-r * r / (reach * reach)) * (0.25 + 1.1 * patches) * (1.0 - smoothstep(0.75, 0.92, r));
            }

            // Specks on a jittered grid, at most one per cell, kept with the spray density. Several layers
            // of shrinking cells give the many-small, few-large mix of real spatter.
            void Specks(float2 p, uint seed, uint salt, float2 offset, float spread, float cell, float amount, inout float d, inout float thickness)
            {
                float2 grid = floor(p / cell);
                for (int y = -1; y <= 1; y++)
                for (int x = -1; x <= 1; x++)
                {
                    int2 id = (int2)grid + int2(x, y);
                    uint s = HashU(seed ^ HashU((uint)id.x * 73856093u ^ (uint)id.y * 19349663u ^ salt));
                    float2 c = (float2(id) + 0.15 + 0.7 * float2(Rand(s, 1u), Rand(s, 2u))) * cell;
                    if (Rand(s, 3u) > SprayDensity(c, seed, offset, spread) * amount) continue;
                    float size = cell * (0.1 + 0.36 * pow(Rand(s, 4u), 2.5));
                    float2 dir = normalize(c + 1e-5), q = p - c;
                    float2 a = float2(dot(q, dir), dot(q, float2(-dir.y, dir.x)));
                    a.x /= 1.0 + 1.5 * Rand(s, 5u) * Rand(s, 6u);
                    // Slightly uneven and round, with a small satellite merged into some of the larger drops.
                    float ds = length(a) - size * (0.92 + 0.16 * ValueNoise(p / size * 0.9 + float2(id) * 7.1));
                    float turn = Rand(s, 7u) * TAU;
                    float2 bud = float2(cos(turn), sin(turn)) * size * (0.7 + 0.5 * Rand(s, 8u));
                    ds = SmoothMin(ds, length(q - bud) - size * 0.45 * Rand(s, 9u), size * 0.35);
                    if (ds < d) d = ds;
                    if (ds < 0.0) thickness = max(thickness, 0.35 + 0.3 * saturate(-ds / (size * 0.4)));
                }
            }

            void Spatter(float2 p, uint seed, float2 offset, float spread, float amount, inout float d, inout float thickness)
            {
                Specks(p, seed, 0xA511u, offset, spread, 0.13, 0.4 * amount, d, thickness);
                Specks(p, seed, 0x5EEDu, offset, spread, 0.08, 0.7 * amount, d, thickness);
                Specks(p, seed, 0x0157u, offset, spread * 1.05, 0.048, 0.8 * amount, d, thickness);
                Specks(p, seed, 0x7E57u, offset, spread * 1.1, 0.028, 0.7 * amount, d, thickness);
            }

            // Exit hole: a lopsided opening of merged lobes with a few tears of very different length,
            // at random angles. Never radially symmetric, or it reads as a star.
            float Rupture(float2 p, uint seed, float2 offset)
            {
                float2 q = p + (float2(Fbm(p * 7.0 + offset), Fbm(p * 7.0 + offset + 31.7)) - 0.5) * 0.1;
                float d = 1.0;
                for (uint k = 0u; k < 4u; k++)
                {
                    float angle = Rand(seed, 500u + k) * TAU, turn = Rand(seed, 510u + k) * TAU;
                    float2 c = q - float2(cos(angle), sin(angle)) * 0.045 * Rand(seed, 520u + k);
                    float2 local = float2(dot(c, float2(cos(turn), sin(turn))), dot(c, float2(-sin(turn), cos(turn))));
                    local.x *= 0.55 + 0.3 * Rand(seed, 530u + k);
                    d = SmoothMin(d, length(local) - (0.014 + 0.026 * Rand(seed, 540u + k)), 0.025);
                }
                uint tears = 1u + (uint)(Rand(seed, 550u) * 2.99);
                for (uint t = 0u; t < tears; t++)
                {
                    float angle = Rand(seed, 560u + t) * TAU, extent = 0.05 + 0.13 * pow(Rand(seed, 570u + t), 2.0);
                    float2 direction = float2(cos(angle), sin(angle));
                    float along = dot(q, direction), across = abs(dot(q, float2(-direction.y, direction.x)));
                    float width = 0.017 * pow(saturate(1.0 - along / extent), 0.6);
                    d = SmoothMin(d, max(across - width, max(-along, along - extent)), 0.016);
                }
                return d + (ValueNoise(p * 48.0 + offset) - 0.5) * 0.014;
            }

            // Radial streaks leaving the rim, breaking up toward the tip.
            float Streaks(float2 p, uint seed, uint count, float inner, float longest)
            {
                float d = 1.0;
                for (uint k = 0u; k < count; k++)
                {
                    float r1 = Rand(seed, 100u + k), r2 = Rand(seed, 200u + k), r3 = Rand(seed, 300u + k);
                    float heading = r1 * TAU;
                    float2 origin = float2(cos(heading), sin(heading)) * inner * 0.7;
                    float turn = heading + (Rand(seed, 350u + k) - 0.5) * 0.7;
                    float2 direction = float2(cos(turn), sin(turn));
                    float reach = longest * (0.2 + 0.8 * r2 * r2);
                    float2 q = p - origin;
                    float along = dot(q, direction), t = saturate(along / reach);
                    float across = abs(dot(q, float2(-direction.y, direction.x)) + (ValueNoise(float2(along * 14.0, r3 * 91.0)) - 0.5) * 0.03);
                    float breakup = saturate((ValueNoise(float2(t * 9.0, r3 * 47.0)) - 0.65 * t * t) * 4.0 + 0.4 * (1.0 - t));
                    // Hair-thin, a few heavier ones.
                    float width = (0.005 + 0.016 * pow(r3, 4.0)) * pow(1.0 - t, 0.6) * breakup;
                    float ds = max(across - width, max(-along, along - reach));
                    d = min(d, ds);
                }
                return d;
            }

            // Droplets with power-law sizes, denser near the centre, drawn out away from it.
            void Droplets(float2 p, uint seed, uint count, float nearest, float farthest, float largest, inout float d, inout float thickness)
            {
                for (uint k = 0u; k < count; k++)
                {
                    float r1 = Rand(seed, 1000u + k), r2 = Rand(seed, 2000u + k), r3 = Rand(seed, 3000u + k);
                    float reach = lerp(nearest, farthest, pow(r2, 1.7));
                    float2 dir = float2(cos(r1 * TAU), sin(r1 * TAU));
                    float2 q = p - dir * reach;
                    float size = largest * (0.12 + 0.88 * pow(r3, 4.0));
                    float2 a = float2(dot(q, dir), dot(q, float2(-dir.y, dir.x)));
                    a.x /= 1.0 + 1.6 * Rand(seed, 4000u + k) * reach;
                    float ds = length(a) - size;
                    d = min(d, ds);
                    thickness = max(thickness, saturate(-ds / (size * 0.3)) * 0.5);
                }
            }

            float Edge(float d) { return saturate(0.5 - d * EDGE_SCALE); }

            float4 Fragment(v2f_img i) : SV_Target
            {
                float2 grid = i.uv * TILES;
                uint2 tile = (uint2)floor(grid);
                float2 p = frac(grid) * 2.0 - 1.0;
                uint row = tile.y;
                uint seed = HashU(tile.y * 8u + tile.x + 77u);
                float2 offset = float2(Rand(seed, 11u), Rand(seed, 12u)) * 97.0;
                float r = length(p);
                // Every field reaches its empty value before the tile border, so mips never bleed.
                float border = 1.0 - smoothstep(0.86, 0.97, max(abs(p.x), abs(p.y)));

                float d = 1.0, thickness = 0.0, damage = 0.0, mist = 0.0;
                // Broad lobes and finer fingers scale the falloff instead of adding to it, so the field
                // always ends inside the tile and never in a straight tile edge.
                float soak = saturate((1.0 - r / 0.9) * (1.0 + (Fbm(p * 2.4 + offset) - 0.5) * 1.7 + (Fbm(p * 12.0 + offset) - 0.5) * 0.7));

                if (row <= 1u)
                {
                    float core = 0.2 + 0.1 * Rand(seed, 1u);
                    d = Core(p, seed, core, offset);
                    thickness = saturate(-d / (core * 0.4)) * (0.4 + 0.8 * Fbm(p * 9.0 + offset));
                    d = min(d, Streaks(p, seed, 16u, core, 0.45));
                    Spatter(p, seed, offset, core * 1.9, 0.8, d, thickness);
                    mist = SprayDensity(p, seed, offset, core * 1.5) * 0.35;
                    float hole = r - (0.05 + 0.012 * Rand(seed, 2u)) + (Fbm(p * 22.0 + offset) - 0.5) * 0.03;
                    damage = saturate(0.5 - hole * 9.0);
                }
                else if (row <= 3u)
                {
                    float core = 0.22 + 0.1 * Rand(seed, 1u);
                    d = Core(p, seed, core, offset);
                    // Torn gaps inside the core, so an exit is never one flat blob.
                    float gaps = Fbm(p * 7.5 + offset * 1.3);
                    d = max(d, (gaps - 0.67 - 0.6 * saturate(1.0 - r / 0.22)) * 0.35);
                    thickness = saturate(-d / (core * 0.35)) * (0.35 + 0.95 * Fbm(p * 8.0 + offset));
                    d = min(d, Streaks(p, seed, 34u, core, 0.62));
                    Spatter(p, seed, offset, 0.52, 1.15, d, thickness);
                    mist = SprayDensity(p, seed, offset, 0.42) * 0.5;
                    damage = saturate(0.5 - Rupture(p, seed, offset) * 9.0);
                }
                else if (row == 4u)
                {
                    // Graze: a tear along x, skin or threads dragged forward, a thin ragged film around it.
                    float extent = 0.45 + 0.2 * Rand(seed, 1u);
                    float taper = saturate(1.0 - abs(p.x) / extent);
                    float wander = (Fbm(float2(p.x * 3.0, 1.7) + offset) - 0.5) * 0.12;
                    float y = abs(p.y - wander);
                    damage = saturate(0.5 - (y - 0.055 * sqrt(taper) + (Fbm(p * float2(9.0, 26.0) + offset) - 0.5) * 0.05 + (taper <= 0.0 ? 0.2 : 0.0)) * 9.0);
                    d = y - 0.13 * sqrt(taper) + (Fbm(p * float2(4.0, 11.0) + offset) - 0.5) * 0.16 + (taper <= 0.0 ? 0.1 : 0.0);
                    thickness = saturate(-d / 0.12) * (0.4 + 0.5 * Fbm(p * float2(7.0, 20.0) + offset));
                    Droplets(p - float2(0.3, 0.0), seed, 22u, 0.1, 0.55, 0.022, d, thickness);
                    soak = saturate(1.0 - length(p * float2(1.15, 2.2)) + (Fbm(p * 4.0 + offset) - 0.5) * 0.4);
                }
                else if (row == 5u)
                {
                    // A round hitting gear. Columns 0-3: a crater in armour; 4-7: a hole torn through cloth.
                    // R = brightness of the bared rim, G = slow noise that makes the dent uneven, B = hole, A = powder and specks.
                    bool cloth = tile.x >= 4u;
                    float2 around = p / max(r, 1e-4);
                    float notch = Fbm(around * (cloth ? 5.0 : 2.0) + offset * 1.7) - 0.5;
                    float fine = Fbm(p * 26.0 + offset);
                    float hole = r - (cloth ? 0.095 : 0.075) - notch * (cloth ? 0.09 : 0.03) + (fine - 0.5) * 0.04;
                    float threads = Fbm(around * 4.0 + p * 9.0 + offset * 2.3);
                    float edge = r + notch * 0.07 + (fine - 0.5) * 0.05;
                    float rim = cloth
                        ? exp(-pow((edge - 0.16) / 0.05, 2.0)) * smoothstep(0.42, 0.66, threads) * (0.2 + 1.1 * fine)
                        : (1.0 - smoothstep(0.14, 0.19, edge)) * (0.25 + 0.55 * fine + 0.35 * exp(-pow((edge - 0.09) / 0.03, 2.0)));
                    // Dense powder around the rim, then rays: noise that varies around the centre and hardly along the radius.
                    float turn = Rand(seed, 3u) * TAU;
                    float2 lean = p - float2(cos(turn), sin(turn)) * 0.1;
                    float rays = Fbm(around * 7.0 + r * 1.1 + offset);
                    float core = 1.0 - smoothstep(0.16, cloth ? 0.5 : 0.36, length(lean) + (Fbm(p * 6.0 + offset) - 0.5) * 0.3);
                    float powder = max(core * 0.95, exp(-dot(lean, lean) / (cloth ? 0.13 : 0.085)) * smoothstep(0.36, 0.6, rays) * 1.4) * (0.75 + 0.5 * fine);
                    float specks = 1.0, unused = 0.0;
                    if (cloth) Specks(p, seed, 0x51A3u, offset, 0.55, 0.075, 0.55, specks, unused);
                    return float4(saturate(rim), Fbm(p * 2.2 + offset), saturate(0.5 - hole * 9.0), saturate(max(powder, 0.75 * saturate(0.5 - specks * 25.0)))) * border;
                }
                else if (row == 6u)
                {
                    // Run: 1-3 rivulets from x = -0.85 downhill to different lengths, each ending in a bead.
                    uint count = 1u + (uint)(Rand(seed, 1u) * 2.99);
                    float arrival = 1.0;
                    for (uint k = 0u; k < count; k++)
                    {
                        float a = Rand(seed, 400u + k), b = Rand(seed, 500u + k), c = Rand(seed, 600u + k);
                        float start = -0.85, stop = lerp(-0.1, 0.8, k == 0u ? 0.75 + 0.25 * a : a);
                        float lane = (b - 0.5) * 0.9 * (k == 0u ? 0.4 : 1.0);
                        float wobble = (Fbm(float2(p.x * 2.2, c * 53.0)) - 0.5) * 0.34;
                        float t = saturate((p.x - start) / (stop - start));
                        float width = lerp(0.13, 0.06, t) * (0.75 + 0.5 * ValueNoise(float2(p.x * 7.0, c * 31.0)));
                        float across = p.y - lane - wobble;
                        float body = p.x > start && p.x < stop ? abs(across) - width : 1.0;
                        float bead = length(float2((p.x - stop) * 2.2, across)) - 0.12;
                        float ds = min(body, bead);
                        if (ds < d) { d = ds; arrival = saturate((p.x + 0.85) / 1.7); }
                        thickness = max(thickness, saturate(-ds / 0.09) * lerp(0.55, 1.0, saturate(-bead / 0.08)));
                    }
                    soak = arrival;
                    return float4(lerp(0.0, Edge(d), border), thickness * border, 0.0, soak);
                }
                else
                {
                    Spatter(p, seed, offset, 0.6, 1.1, d, thickness);
                    mist = SprayDensity(p, seed, offset, 0.5) * 0.5;
                    soak = 0.0;
                }
                thickness = d < 0.0 ? max(thickness, 0.15) : mist;
                return float4(Edge(d) * border, thickness * border, damage * border, soak * border);
            }
            ENDCG
        }
    }
}
