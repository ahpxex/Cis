using System.Runtime.InteropServices;

namespace Cis.Rendering.D3D11;

/// <summary>
/// The renderer's HLSL source (Shader Model 5.0), compiled at run time by the system's compiler: the same program as
/// the Metal renderer's <c>Shaders.Source</c>, section for section, so a change to one is made to the other.
/// </summary>
/// <remarks>
/// <para>
/// One pipeline draws everything: each instance is a quad of whole device pixels (<c>bounds</c>) and the pixel shader
/// computes the pixel's coverage and paint from the instance. Every value is derived from the pixel's own device
/// position through flat per-instance data, never from interpolated attributes, so a pixel comes out the same however
/// the quad around it is cut by damage, layers or clip windows.
/// </para>
/// <para>
/// Where the languages differ: instances and clip nodes are structured buffers (<c>t0</c>, <c>t1</c>), whose elements
/// are packed without the 16-byte alignment of constant buffers, so <c>Instance</c> names the padding Metal adds
/// before <c>offset</c>; <c>SV_InstanceID</c> counts from 0 whatever instance a draw starts at, so the batch's first
/// instance comes in the constant buffer (<see cref="Constants"/>); textures are read with <c>Load</c>, by texel,
/// as Metal's <c>read</c> is; identifiers that are HLSL keywords (<c>in</c>, <c>out</c>, <c>step</c>) are renamed;
/// and each function returns in one place, the same arithmetic in branches where the Metal returns early, as the
/// compiler warns of early returns (X4000) and the source is compiled with warnings as errors.
/// </para>
/// <para>
/// <see cref="GpuInstance"/>, <see cref="GpuClip"/> and <see cref="Constants"/> mirror the structs here byte for
/// byte; tests check them against the compiler's reflection of the compiled code.
/// </para>
/// </remarks>
internal static class Shaders
{
    public const string VertexEntry = "cis_vertex";
    public const string PixelEntry = "cis_pixel";
    public const string VertexProfile = "vs_5_0";
    public const string PixelProfile = "ps_5_0";

    /// <summary>The constant buffer <c>Frame</c> (<c>b0</c>): what a draw needs beyond its instances.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Constants
    {
        public const int Size = 16;

        /// <summary>The render target's size in pixels.</summary>
        public float TargetWidth;
        public float TargetHeight;

        /// <summary>The index in the instance buffer of the draw's first instance.</summary>
        public uint BaseInstance;
        public uint Padding;
    }

    public const string Source = """
        struct Instance {
            int4 bounds;     // quad, device pixels: x0, y0, x1, y1
            float4 inv;      // device -> local, row-vector convention: m11, m12, m21, m22
            float2 invT;     // m31, m32
            uint kind;       // coverage | paint << 8
            int clip;        // innermost clip node, or -1
            float4 color0;   // premultiplied RGBA
            float4 color1;
            float4 shape0;
            float4 shape1;
            float4 shape2;
            float4 shape3;
            float4 paint0;
            float4 paint1;
            int4 tex;
            float opacity;
            uint pad;        // where Metal aligns the int2 that follows to 8 bytes
            int2 offset;     // texel of device pixel p in the target: p + offset
        };

        struct ClipNode {
            float4 inv;
            float2 invT;
            int parent;
            int pad;
            float4 rect;     // left, top, right, bottom
            float4 radii;    // top-left, top-right, bottom-right, bottom-left
        };

        StructuredBuffer<Instance> instances : register(t0);
        StructuredBuffer<ClipNode> clips : register(t1);
        Texture2D<float4> tex : register(t2);

        cbuffer Frame : register(b0) {
            float2 targetSize;
            uint baseInstance;
            uint framePad;
        };

        #define COVER_FULL 0u
        #define COVER_SHAPE 1u
        #define COVER_BORDER 2u
        #define COVER_LINE 3u
        #define COVER_SHADOW 4u
        #define COVER_MASK 5u
        #define COVER_SHADOW_OUTSIDE 6u
        #define COVER_ARC 7u

        #define PAINT_SOLID 0u
        #define PAINT_LINEAR 1u
        #define PAINT_RADIAL 2u
        #define PAINT_BITMAP 3u
        #define PAINT_TEXTURE 4u

        static const float PI = 3.14159265358979f;
        static const float PI_2 = 1.57079632679490f;
        static const float SQRT1_2 = 0.70710678118655f;

        struct Varyings {
            float4 position : SV_Position;
            nointerpolation uint instance : INSTANCE;
        };

        Varyings cis_vertex(uint vid : SV_VertexID, uint iid : SV_InstanceID) {
            uint index = baseInstance + iid;
            int4 b = instances[index].bounds;
            float2 at = float2((vid & 1u) != 0u ? b.z : b.x, (vid & 2u) != 0u ? b.w : b.y) + float2(instances[index].offset);
            float2 p = at / targetSize;
            Varyings v;
            v.position = float4(p.x * 2 - 1, 1 - p.y * 2, 0, 1);
            v.instance = index;
            return v;
        }

        // Area of the pixel square (centered on the origin) where dot(n, x) <= u, for a unit normal with
        // a = max(|n.x|, |n.y|) and b = min(|n.x|, |n.y|).
        // Here and below each function returns in one place: fxc takes an early return inside a branch that is
        // inlined under flow control for a value that may be left unset (X4000), and warnings are errors.
        float half_plane(float u, float a, float b) {
            float h = 0.5f * (a + b);
            float k = 0.5f * (a - b);
            float area;
            if (u <= -h) area = 0;
            else if (u >= h) area = 1;
            else if (u < -k) { float t = u + h; area = t * t / (2 * a * b); }
            else if (u <= k) area = 0.5f + u / a;
            else { float t = h - u; area = 1 - t * t / (2 * a * b); }
            return area;
        }

        float half_plane(float u, float2 g) {
            float2 n = abs(g) / length(g);
            return half_plane(u, max(n.x, n.y), min(n.x, n.y));
        }

        // Area of the pixel where lo <= q <= hi, for a coordinate q with device-space gradient g at the pixel center.
        float slab(float q, float lo, float hi, float2 g) {
            float len = length(g);
            float area = 0;
            if (len > 0) area = clamp(half_plane((hi - q) / len, g) - half_plane((lo - q) / len, g), 0.0f, 1.0f);
            return area;
        }

        float corner(float2 q, float2 gx, float2 gy, float2 c, float r, float2 side, float coverage) {
            float2 d = q - c;
            if (r > 0 && d.x * side.x > 0 && d.y * side.y > 0) {
                float dist = length(d);
                float2 n = d / max(dist, 1e-6f);
                float2 g = n.x * gx + n.y * gy;   // device-space gradient of the distance to the corner's center
                float len = length(g);
                if (len > 0) coverage = min(coverage, half_plane((r - dist) / len, g));
            }
            return coverage;
        }

        // Coverage of a rounded rectangle in the space of q, whose coordinates have device gradients gx and gy.
        float rounded_rect(float2 q, float2 gx, float2 gy, float4 r, float4 radii) {
            float c = slab(q.x, r.x, r.z, gx) * slab(q.y, r.y, r.w, gy);
            if (any(radii != 0) && c != 0) {
                c = corner(q, gx, gy, float2(r.x + radii.x, r.y + radii.x), radii.x, float2(-1, -1), c);
                c = corner(q, gx, gy, float2(r.z - radii.y, r.y + radii.y), radii.y, float2(1, -1), c);
                c = corner(q, gx, gy, float2(r.z - radii.z, r.w - radii.z), radii.z, float2(1, 1), c);
                c = corner(q, gx, gy, float2(r.x + radii.w, r.w - radii.w), radii.w, float2(-1, 1), c);
            }
            return c;
        }

        // Area of the pixel where x <= limit, for a coordinate x with device-space gradient g at the pixel center.
        float below(float x, float limit, float2 g) {
            float len = length(g);
            float area;
            if (len > 0) area = half_plane((limit - x) / len, g);
            else area = x <= limit ? 1.0f : 0.0f;
            return area;
        }

        // Coverage of the cap past one end of an arc, whose middle ends at e: u points across the stroke (out from the
        // circle's center), t along the circle out of the arc. Only the part past the end, which the band leaves out.
        float arc_cap(float2 q, float2 gx, float2 gy, float2 e, float2 u, float2 t, float h, uint cap) {
            float2 de = q - e;
            float along = dot(de, t);
            float2 ga = t.x * gx + t.y * gy;
            float coverage = 0;
            float dist = length(de);
            if (cap == 2u) {
                float2 gr = u.x * gx + u.y * gy;
                coverage = slab(dot(de, u), -h, h, gr) * slab(along, 0, h, ga);
            } else if (dist <= h + 2 * max(length(gx), length(gy))) {
                float2 n = u;
                if (dist > 1e-6f) n = de / dist;
                float2 g = n.x * gx + n.y * gy;
                float len = length(g);
                float disc;
                if (len > 0) disc = half_plane((h - dist) / len, g);
                else disc = dist <= h ? 1.0f : 0.0f;
                coverage = disc * (1 - below(along, 0, ga));
            }
            return coverage;
        }

        // Coverage of a stretch of a circle's edge (see Outlines.AddArc): shape0 = center, radius to the middle of the
        // stroke, half its width; shape1 = start and sweep angles, cap (0 butt, 1 round, 2 square).
        float arc(float2 q, float2 gx, float2 gy, float4 s0, float4 s1) {
            float2 c = s0.xy;
            float r = s0.z, h = s0.w;
            float start = s1.x, sweep = s1.y;
            uint cap = (uint)s1.z;
            float2 d = q - c;
            float dist = length(d);
            float2 n = float2(1, 0);
            if (dist > 1e-6f) n = d / dist;
            float band = slab(dist, r - h, r + h, n.x * gx + n.y * gy);
            float coverage = band;
            if (abs(sweep) < 2 * PI) {
                if (sweep < 0) { start += sweep; sweep = -sweep; }
                // Past the nearer end by how much of a turn: the line across the stroke there cuts the band, which
                // holds only near the end, so well past it or well before it the angle decides.
                float phi = atan2(d.y, d.x) - (start + sweep * 0.5f);
                phi -= 2 * PI * floor((phi + PI) / (2 * PI));
                float past = abs(phi) - sweep * 0.5f;
                float2 u0 = float2(cos(start), sin(start));
                float2 u1 = float2(cos(start + sweep), sin(start + sweep));
                float2 t0 = float2(u0.y, -u0.x), t1 = float2(-u1.y, u1.x);
                float inside;
                if (past > PI_2) inside = 0;
                else if (past < -PI_2) inside = 1;
                else {
                    float2 u = u0, t = t0;
                    if (phi > 0) { u = u1; t = t1; }
                    float2 ga = t.x * gx + t.y * gy;
                    inside = below(dot(q - (c + r * u), t), 0, ga);
                }
                coverage = sweep > 0 ? band * inside : 0.0f;
                if (cap != 0u) {
                    coverage += arc_cap(q, gx, gy, c + r * u0, u0, t0, h, cap);
                    coverage += arc_cap(q, gx, gy, c + r * u1, u1, t1, h, cap);
                }
                coverage = clamp(coverage, 0.0f, 1.0f);
            }
            return coverage;
        }

        float2 erf2(float2 x) {
            float2 s = float2(sign(x)), a = abs(x);
            x = 1.0f + (0.278393f + (0.230389f + 0.078108f * (a * a)) * a) * a;
            x *= x;
            return s - s / (x * x);
        }

        // The integral over x of a Gaussian centered on p.x across one row of a rounded box, y from its center.
        float shadow_row(float x, float y, float sigma, float rl, float rr, float2 half_size) {
            float dl = min(half_size.y - rl - abs(y), 0.0f);
            float left = half_size.x - rl + sqrt(max(0.0f, rl * rl - dl * dl));
            float dr = min(half_size.y - rr - abs(y), 0.0f);
            float right = half_size.x - rr + sqrt(max(0.0f, rr * rr - dr * dr));
            float2 integral = 0.5f + 0.5f * erf2((x + float2(left, -right)) * (SQRT1_2 / sigma));
            return integral.x - integral.y;
        }

        // A rounded box convolved with an isotropic Gaussian: exact across x, sampled across y (after Evan Wallace).
        float box_shadow(float2 q, float4 r, float4 radii, float sigma) {
            float2 center = (r.xy + r.zw) * 0.5f;
            float2 half_size = (r.zw - r.xy) * 0.5f;
            float2 p = q - center;
            float k = SQRT1_2 / sigma;
            float value = 0;
            if (all(radii == 0)) {
                float4 e = 0.5f + 0.5f * float4(erf2((p.x + float2(half_size.x, -half_size.x)) * k),
                                                erf2((p.y + float2(half_size.y, -half_size.y)) * k));
                value = (e.x - e.y) * (e.z - e.w);
            } else {
                const int samples = 16;
                float low = p.y - half_size.y, high = p.y + half_size.y;
                float start = clamp(-3 * sigma, low, high), end = clamp(3 * sigma, low, high);
                float dy = (end - start) / samples;
                float y = start + dy * 0.5f;
                // Kept a loop: unrolled, sixteen inlined copies of the row would make the shader larger and slower to compile.
                [loop] for (int i = 0; i < samples; i++) {
                    float row = p.y - y;
                    float rl = row < 0 ? radii.x : radii.w;
                    float rr = row < 0 ? radii.y : radii.z;
                    float weight = exp(-(y * y) / (2 * sigma * sigma)) / (2.50662827f * sigma);
                    value += shadow_row(p.x, row, sigma, rl, rr, half_size) * weight * dy;
                    y += dy;
                }
            }
            return value;
        }

        float quantize(float coverage) {
            return floor(clamp(coverage, 0.0f, 1.0f) * 255 + 0.5f) / 255;
        }

        float clip_coverage(int index, float2 p) {
            float m = 1;
            [loop] while (index >= 0 && m > 0) {
                ClipNode c = clips[index];
                float2 gx = float2(c.inv.x, c.inv.z), gy = float2(c.inv.y, c.inv.w);
                float2 q = float2(dot(p, gx), dot(p, gy)) + c.invT;
                m *= quantize(rounded_rect(q, gx, gy, c.rect, c.radii));
                index = c.parent;
            }
            return m;
        }

        float4 sample_bitmap(float2 q, float4 dst, float4 src, int4 limits) {
            float4 color = float4(0, 0, 0, 0);
            if (limits.y >= limits.x && limits.w >= limits.z) {
                float u = src.x + (q.x - dst.x) * src.z / dst.z;
                float v = src.y + (q.y - dst.y) * src.w / dst.w;
                float fx = u - 0.5f, fy = v - 0.5f;
                float x0f = floor(fx), y0f = floor(fy);
                float tx = fx - x0f, ty = fy - y0f;
                int x0 = (int)x0f, y0 = (int)y0f;
                int xa = clamp(x0, limits.x, limits.y), xb = clamp(x0 + 1, limits.x, limits.y);
                int ya = clamp(y0, limits.z, limits.w), yb = clamp(y0 + 1, limits.z, limits.w);
                float4 top = tex.Load(int3(xa, ya, 0)) * (1 - tx) + tex.Load(int3(xb, ya, 0)) * tx;
                float4 bottom = tex.Load(int3(xa, yb, 0)) * (1 - tx) + tex.Load(int3(xb, yb, 0)) * tx;
                color = top * (1 - ty) + bottom * ty;
            }
            return color;
        }

        float4 gradient(float4 c0, float4 c1, float t) {
            t = clamp(t, 0.0f, 1.0f);
            return c0 * (1 - t) + c1 * t;
        }

        float4 cis_pixel(Varyings input) : SV_Target {
            Instance i = instances[input.instance];
            int2 pixel = (int2)floor(input.position.xy) - i.offset;
            float2 p = float2(pixel) + 0.5f;
            float2 gx = float2(i.inv.x, i.inv.z), gy = float2(i.inv.y, i.inv.w);
            float2 q = float2(dot(p, gx), dot(p, gy)) + i.invT;

            float coverage;
            switch (i.kind & 0xffu) {
                case COVER_SHAPE:
                    coverage = quantize(rounded_rect(q, gx, gy, i.shape0, i.shape1));
                    break;
                case COVER_BORDER: {
                    float outer = rounded_rect(q, gx, gy, i.shape0, i.shape1);
                    float inner = 0;
                    if (i.shape2.z > i.shape2.x && i.shape2.w > i.shape2.y) inner = rounded_rect(q, gx, gy, i.shape2, i.shape3);
                    coverage = quantize(outer - inner);
                    break;
                }
                case COVER_LINE: {
                    // shape2 = (start, unit direction): measure along and across the line.
                    float2 d = q - i.shape2.xy, u = i.shape2.zw, n = float2(-u.y, u.x);
                    float2 lq = float2(dot(d, u), dot(d, n));
                    float2 lgx = u.x * gx + u.y * gy, lgy = n.x * gx + n.y * gy;
                    coverage = quantize(rounded_rect(lq, lgx, lgy, i.shape0, i.shape1));
                    break;
                }
                case COVER_SHADOW:
                    coverage = quantize(box_shadow(q, i.shape0, i.shape1, i.shape2.x));
                    break;
                case COVER_ARC:
                    coverage = quantize(arc(q, gx, gy, i.shape0, i.shape1));
                    break;
                case COVER_MASK:
                    coverage = tex.Load(int3(pixel - i.tex.xy + i.tex.zw, 0)).r;
                    break;
                case COVER_SHADOW_OUTSIDE: {
                    // Each quantized on its own, as the reference keeps the shadow's and the box's coverage in bytes.
                    float shadow;
                    if (i.shape2.x > 0) shadow = box_shadow(q, i.shape0, i.shape1, i.shape2.x);
                    else shadow = rounded_rect(q, gx, gy, i.shape0, i.shape1);
                    float s = i.shape2.w;
                    float4 box = i.shape0 - i.shape2.yzyz + float4(s, s, -s, -s);
                    coverage = quantize(quantize(shadow) * (1 - quantize(rounded_rect(q, gx, gy, box, i.shape3))));
                    break;
                }
                default:
                    coverage = 1;
                    break;
            }
            if (i.clip >= 0 && coverage > 0) coverage *= clip_coverage(i.clip, p);

            float4 color;
            switch (i.kind >> 8u) {
                case PAINT_LINEAR:
                    color = gradient(i.color0, i.color1, i.paint0.x * p.x + i.paint0.y * p.y + i.paint0.z);
                    break;
                case PAINT_RADIAL:
                    color = gradient(i.color0, i.color1, length(q - i.paint0.xy) / i.paint0.z);
                    break;
                case PAINT_BITMAP:
                    color = sample_bitmap(q, i.paint0, i.paint1, i.tex);
                    break;
                case PAINT_TEXTURE:
                    color = tex.Load(int3(pixel - i.tex.xy, 0));
                    break;
                default:
                    color = i.color0;
                    break;
            }
            return color * (coverage * i.opacity);
        }
        """;
}
