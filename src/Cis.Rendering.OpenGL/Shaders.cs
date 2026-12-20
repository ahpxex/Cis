namespace Cis.Rendering.OpenGL;

/// <summary>
/// The renderer's GLSL 4.50 source, compiled at run time by the driver: the same program as the Metal renderer's
/// <c>Shaders.Source</c> and the Direct3D 11 renderer's HLSL, section for section, so a change to one is made to the
/// others, and all three are held to the same reference snapshots.
/// </summary>
/// <remarks>
/// <para>
/// One pipeline draws everything: each instance is a quad of whole device pixels (<c>bounds</c>) and the fragment
/// shader computes the pixel's coverage and paint from the instance. Every value is derived from the pixel's own
/// device position through flat per-instance data, never from interpolated attributes, so a pixel comes out the same
/// however the quad around it is cut by damage, layers or clip windows.
/// </para>
/// <para>
/// Where the languages differ: one source holds both stages, compiled twice with <see cref="VertexStage"/> or
/// <see cref="FragmentStage"/> defined after the <c>#version</c> line. GL 4.5 core guarantees shader storage blocks only
/// in the fragment stage (the vertex stage's minimum is 0), so the vertex shader reads the two members it needs,
/// <c>bounds</c> and <c>offset</c>, as per-instance integer attributes from the same buffer (<see cref="BoundsAttribute"/>,
/// <see cref="OffsetAttribute"/>), and the fragment shader reads the whole instance from the storage block.
/// <c>gl_InstanceID</c> counts from 0 whatever instance a draw starts at (the draw's base instance moves only the
/// attributes), so the draw's first instance comes in a uniform, as HLSL's comes in its constant buffer. Textures are
/// read with <c>texelFetch</c>, by texel, as Metal's <c>read</c> and HLSL's <c>Load</c> are.
/// </para>
/// <para>
/// Rows: GL numbers a framebuffer's rows from the bottom of the window, but a texture's rows from the first one
/// uploaded. Device row y is kept in texture row y everywhere (uploads, readback, the atlas pages read by
/// <c>texelFetch</c>, the layer pages and the frame drawn into), so the vertex shader maps device y = 0 to clip y = -1,
/// which lands in framebuffer row 0, and the fragment's device row is its framebuffer row; images read back top row
/// first, as the other backends'. The window's own framebuffer is shown with row 0 at the bottom, so when drawing into
/// it (<see cref="FlipRowsUniform"/>) both are turned over.
/// </para>
/// <para>
/// <see cref="GpuInstance"/> and <see cref="GpuClip"/> mirror the structs here byte for byte under the <c>std430</c>
/// layout (16-byte <c>vec4</c>s, 8-byte <c>vec2</c>s, the structs' sizes rounded to 16), which puts <c>offset</c> at 200
/// after <c>opacity</c> and the padding Metal adds; tests check them against the driver's reflection of the program.
/// </para>
/// </remarks>
internal static class Shaders
{
    /// <summary>The line that starts each stage's source.</summary>
    public const string Version = "#version 450 core\n";

    /// <summary>Defined for the vertex stage's compilation.</summary>
    public const string VertexStage = "#define CIS_VERTEX 1\n";

    /// <summary>Defined for the fragment stage's compilation.</summary>
    public const string FragmentStage = "#define CIS_FRAGMENT 1\n";

    /// <summary>The vertex attribute that is the instance's <c>bounds</c>.</summary>
    public const uint BoundsAttribute = 0;

    /// <summary>The vertex attribute that is the instance's <c>offset</c>.</summary>
    public const uint OffsetAttribute = 1;

    /// <summary>The storage block binding of the instances.</summary>
    public const uint InstanceBinding = 0;

    /// <summary>The storage block binding of the clip nodes.</summary>
    public const uint ClipBinding = 1;

    /// <summary>The texture unit of <c>tex</c>.</summary>
    public const uint TextureUnit = 0;

    /// <summary>The location of <c>targetSize</c>: the render target's size in pixels.</summary>
    public const int TargetSizeUniform = 0;

    /// <summary>The location of <c>baseInstance</c>: the index in this flush's instances of the draw's first instance.</summary>
    public const int BaseInstanceUniform = 1;

    /// <summary>The location of <c>flipRows</c>: whether the target is the window's framebuffer, shown bottom row first.</summary>
    public const int FlipRowsUniform = 2;

    public const string Source = """
        layout(location = 0) uniform vec2 targetSize;
        layout(location = 1) uniform uint baseInstance;
        layout(location = 2) uniform bool flipRows;

        #ifdef CIS_VERTEX

        layout(location = 0) in ivec4 bounds;   // the instance's quad, device pixels: x0, y0, x1, y1
        layout(location = 1) in ivec2 offset;   // texel of device pixel p in the target: p + offset

        flat out uint instanceIndex;

        void main() {
            uint vid = uint(gl_VertexID);
            vec2 at = vec2((vid & 1u) != 0u ? bounds.z : bounds.x, (vid & 2u) != 0u ? bounds.w : bounds.y) + vec2(offset);
            vec2 p = at / targetSize;
            gl_Position = vec4(p.x * 2 - 1, flipRows ? 1 - p.y * 2 : p.y * 2 - 1, 0, 1);
            instanceIndex = baseInstance + uint(gl_InstanceID);
        }

        #endif

        #ifdef CIS_FRAGMENT

        struct Instance {
            ivec4 bounds;    // quad, device pixels: x0, y0, x1, y1
            vec4 inv;        // device -> local, row-vector convention: m11, m12, m21, m22
            vec2 invT;       // m31, m32
            uint kind;       // coverage | paint << 8
            int clip;        // innermost clip node, or -1
            vec4 color0;     // premultiplied RGBA
            vec4 color1;
            vec4 shape0;
            vec4 shape1;
            vec4 shape2;
            vec4 shape3;
            vec4 paint0;
            vec4 paint1;
            ivec4 tex;
            float opacity;
            uint pad;        // where Metal aligns the int2 that follows to 8 bytes
            ivec2 offset;    // texel of device pixel p in the target: p + offset
        };

        struct ClipNode {
            vec4 inv;
            vec2 invT;
            int parent;
            int pad;
            vec4 rect;       // left, top, right, bottom
            vec4 radii;      // top-left, top-right, bottom-right, bottom-left
        };

        layout(std430, binding = 0) readonly buffer Instances { Instance instances[]; };
        layout(std430, binding = 1) readonly buffer Clips { ClipNode clips[]; };
        layout(binding = 0) uniform sampler2D tex;

        flat in uint instanceIndex;
        layout(location = 0) out vec4 fragColor;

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

        const float PI = 3.14159265358979;
        const float PI_2 = 1.57079632679490;
        const float SQRT1_2 = 0.70710678118655;

        // Area of the pixel square (centered on the origin) where dot(n, x) <= u, for a unit normal with
        // a = max(|n.x|, |n.y|) and b = min(|n.x|, |n.y|).
        float half_plane(float u, float a, float b) {
            float h = 0.5 * (a + b);
            if (u <= -h) return 0;
            if (u >= h) return 1;
            float k = 0.5 * (a - b);
            if (u < -k) { float t = u + h; return t * t / (2 * a * b); }
            if (u <= k) return 0.5 + u / a;
            float t = h - u;
            return 1 - t * t / (2 * a * b);
        }

        float half_plane(float u, vec2 g) {
            vec2 n = abs(g) / length(g);
            return half_plane(u, max(n.x, n.y), min(n.x, n.y));
        }

        // Area of the pixel where lo <= q <= hi, for a coordinate q with device-space gradient g at the pixel center.
        float slab(float q, float lo, float hi, vec2 g) {
            float len = length(g);
            if (!(len > 0)) return 0;
            return clamp(half_plane((hi - q) / len, g) - half_plane((lo - q) / len, g), 0.0, 1.0);
        }

        float corner(vec2 q, vec2 gx, vec2 gy, vec2 c, float r, vec2 side, float coverage) {
            vec2 d = q - c;
            if (!(r > 0) || d.x * side.x <= 0 || d.y * side.y <= 0) return coverage;
            float dist = length(d);
            vec2 n = d / max(dist, 1e-6);
            vec2 g = n.x * gx + n.y * gy;   // device-space gradient of the distance to the corner's center
            float len = length(g);
            if (!(len > 0)) return coverage;
            return min(coverage, half_plane((r - dist) / len, g));
        }

        // Coverage of a rounded rectangle in the space of q, whose coordinates have device gradients gx and gy.
        float rounded_rect(vec2 q, vec2 gx, vec2 gy, vec4 r, vec4 radii) {
            float c = slab(q.x, r.x, r.z, gx) * slab(q.y, r.y, r.w, gy);
            if (all(equal(radii, vec4(0))) || c == 0) return c;
            c = corner(q, gx, gy, vec2(r.x + radii.x, r.y + radii.x), radii.x, vec2(-1, -1), c);
            c = corner(q, gx, gy, vec2(r.z - radii.y, r.y + radii.y), radii.y, vec2(1, -1), c);
            c = corner(q, gx, gy, vec2(r.z - radii.z, r.w - radii.z), radii.z, vec2(1, 1), c);
            c = corner(q, gx, gy, vec2(r.x + radii.w, r.w - radii.w), radii.w, vec2(-1, 1), c);
            return c;
        }

        // Area of the pixel where x <= limit, for a coordinate x with device-space gradient g at the pixel center.
        float below(float x, float limit, vec2 g) {
            float len = length(g);
            if (!(len > 0)) return x <= limit ? 1 : 0;
            return half_plane((limit - x) / len, g);
        }

        // Coverage of the cap past one end of an arc, whose middle ends at e: u points across the stroke (out from the
        // circle's center), t along the circle out of the arc. Only the part past the end, which the band leaves out.
        float arc_cap(vec2 q, vec2 gx, vec2 gy, vec2 e, vec2 u, vec2 t, float h, uint cap) {
            vec2 de = q - e;
            float along = dot(de, t);
            vec2 ga = t.x * gx + t.y * gy;
            if (cap == 2u) {
                vec2 gr = u.x * gx + u.y * gy;
                return slab(dot(de, u), -h, h, gr) * slab(along, 0, h, ga);
            }
            float dist = length(de);
            if (dist > h + 2 * max(length(gx), length(gy))) return 0;
            vec2 n = dist > 1e-6 ? de / dist : u;
            vec2 g = n.x * gx + n.y * gy;
            float len = length(g);
            float disc = len > 0 ? half_plane((h - dist) / len, g) : (dist <= h ? 1 : 0);
            return disc * (1 - below(along, 0, ga));
        }

        // Coverage of a stretch of a circle's edge (see Outlines.AddArc): shape0 = center, radius to the middle of the
        // stroke, half its width; shape1 = start and sweep angles, cap (0 butt, 1 round, 2 square).
        float arc(vec2 q, vec2 gx, vec2 gy, vec4 s0, vec4 s1) {
            vec2 c = s0.xy;
            float r = s0.z, h = s0.w;
            float start = s1.x, sweep = s1.y;
            uint cap = uint(s1.z);
            vec2 d = q - c;
            float dist = length(d);
            vec2 n = dist > 1e-6 ? d / dist : vec2(1, 0);
            float band = slab(dist, r - h, r + h, n.x * gx + n.y * gy);
            if (abs(sweep) >= 2 * PI) return band;
            if (sweep < 0) { start += sweep; sweep = -sweep; }
            // Past the nearer end by how much of a turn: the line across the stroke there cuts the band, which holds
            // only near the end, so well past it or well before it the angle decides.
            float phi = atan(d.y, d.x) - (start + sweep * 0.5);
            phi -= 2 * PI * floor((phi + PI) / (2 * PI));
            float past = abs(phi) - sweep * 0.5;
            vec2 u0 = vec2(cos(start), sin(start));
            vec2 u1 = vec2(cos(start + sweep), sin(start + sweep));
            vec2 t0 = vec2(u0.y, -u0.x), t1 = vec2(-u1.y, u1.x);
            float inside;
            if (past > PI_2) inside = 0;
            else if (past < -PI_2) inside = 1;
            else {
                vec2 u = phi > 0 ? u1 : u0, t = phi > 0 ? t1 : t0;
                vec2 ga = t.x * gx + t.y * gy;
                inside = below(dot(q - (c + r * u), t), 0, ga);
            }
            float coverage = sweep > 0 ? band * inside : 0;
            if (cap != 0u) {
                coverage += arc_cap(q, gx, gy, c + r * u0, u0, t0, h, cap);
                coverage += arc_cap(q, gx, gy, c + r * u1, u1, t1, h, cap);
            }
            return clamp(coverage, 0.0, 1.0);
        }

        vec2 erf2(vec2 x) {
            vec2 s = sign(x), a = abs(x);
            x = 1.0 + (0.278393 + (0.230389 + 0.078108 * (a * a)) * a) * a;
            x *= x;
            return s - s / (x * x);
        }

        // The integral over x of a Gaussian centered on p.x across one row of a rounded box, y from its center.
        float shadow_row(float x, float y, float sigma, float rl, float rr, vec2 half_size) {
            float dl = min(half_size.y - rl - abs(y), 0.0);
            float left = half_size.x - rl + sqrt(max(0.0, rl * rl - dl * dl));
            float dr = min(half_size.y - rr - abs(y), 0.0);
            float right = half_size.x - rr + sqrt(max(0.0, rr * rr - dr * dr));
            vec2 integral = 0.5 + 0.5 * erf2((x + vec2(left, -right)) * (SQRT1_2 / sigma));
            return integral.x - integral.y;
        }

        // A rounded box convolved with an isotropic Gaussian: exact across x, sampled across y (after Evan Wallace).
        float box_shadow(vec2 q, vec4 r, vec4 radii, float sigma) {
            vec2 center = (r.xy + r.zw) * 0.5;
            vec2 half_size = (r.zw - r.xy) * 0.5;
            vec2 p = q - center;
            float k = SQRT1_2 / sigma;
            if (all(equal(radii, vec4(0)))) {
                vec4 e = 0.5 + 0.5 * vec4(erf2((p.x + vec2(half_size.x, -half_size.x)) * k),
                                          erf2((p.y + vec2(half_size.y, -half_size.y)) * k));
                return (e.x - e.y) * (e.z - e.w);
            }
            const int samples = 16;
            float low = p.y - half_size.y, high = p.y + half_size.y;
            float start = clamp(-3 * sigma, low, high), end = clamp(3 * sigma, low, high);
            float dy = (end - start) / samples;
            float y = start + dy * 0.5;
            float value = 0;
            for (int i = 0; i < samples; i++) {
                float row = p.y - y;
                float rl = row < 0 ? radii.x : radii.w;
                float rr = row < 0 ? radii.y : radii.z;
                float weight = exp(-(y * y) / (2 * sigma * sigma)) / (2.50662827 * sigma);
                value += shadow_row(p.x, row, sigma, rl, rr, half_size) * weight * dy;
                y += dy;
            }
            return value;
        }

        float quantize(float coverage) {
            return floor(clamp(coverage, 0.0, 1.0) * 255 + 0.5) / 255;
        }

        float clip_coverage(int index, vec2 p) {
            float m = 1;
            while (index >= 0 && m > 0) {
                ClipNode c = clips[index];
                vec2 gx = vec2(c.inv.x, c.inv.z), gy = vec2(c.inv.y, c.inv.w);
                vec2 q = vec2(dot(p, gx), dot(p, gy)) + c.invT;
                m *= quantize(rounded_rect(q, gx, gy, c.rect, c.radii));
                index = c.parent;
            }
            return m;
        }

        vec4 sample_bitmap(vec2 q, vec4 dst, vec4 src, ivec4 limits) {
            if (limits.y < limits.x || limits.w < limits.z) return vec4(0);
            float u = src.x + (q.x - dst.x) * src.z / dst.z;
            float v = src.y + (q.y - dst.y) * src.w / dst.w;
            float fx = u - 0.5, fy = v - 0.5;
            float x0f = floor(fx), y0f = floor(fy);
            float tx = fx - x0f, ty = fy - y0f;
            int x0 = int(x0f), y0 = int(y0f);
            int xa = clamp(x0, limits.x, limits.y), xb = clamp(x0 + 1, limits.x, limits.y);
            int ya = clamp(y0, limits.z, limits.w), yb = clamp(y0 + 1, limits.z, limits.w);
            vec4 top = texelFetch(tex, ivec2(xa, ya), 0) * (1 - tx) + texelFetch(tex, ivec2(xb, ya), 0) * tx;
            vec4 bottom = texelFetch(tex, ivec2(xa, yb), 0) * (1 - tx) + texelFetch(tex, ivec2(xb, yb), 0) * tx;
            return top * (1 - ty) + bottom * ty;
        }

        vec4 gradient(vec4 c0, vec4 c1, float t) {
            t = clamp(t, 0.0, 1.0);
            return c0 * (1 - t) + c1 * t;
        }

        void main() {
            Instance i = instances[instanceIndex];
            ivec2 row = ivec2(floor(gl_FragCoord.xy));
            if (flipRows) row.y = int(targetSize.y) - 1 - row.y;
            ivec2 pixel = row - i.offset;
            vec2 p = vec2(pixel) + 0.5;
            vec2 gx = vec2(i.inv.x, i.inv.z), gy = vec2(i.inv.y, i.inv.w);
            vec2 q = vec2(dot(p, gx), dot(p, gy)) + i.invT;

            float coverage;
            switch (i.kind & 0xffu) {
                case COVER_SHAPE:
                    coverage = quantize(rounded_rect(q, gx, gy, i.shape0, i.shape1));
                    break;
                case COVER_BORDER: {
                    float outer = rounded_rect(q, gx, gy, i.shape0, i.shape1);
                    float inner = i.shape2.z > i.shape2.x && i.shape2.w > i.shape2.y ? rounded_rect(q, gx, gy, i.shape2, i.shape3) : 0;
                    coverage = quantize(outer - inner);
                    break;
                }
                case COVER_LINE: {
                    // shape2 = (start, unit direction): measure along and across the line.
                    vec2 d = q - i.shape2.xy, u = i.shape2.zw, n = vec2(-u.y, u.x);
                    vec2 lq = vec2(dot(d, u), dot(d, n));
                    vec2 lgx = u.x * gx + u.y * gy, lgy = n.x * gx + n.y * gy;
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
                    coverage = texelFetch(tex, pixel - i.tex.xy + i.tex.zw, 0).r;
                    break;
                case COVER_SHADOW_OUTSIDE: {
                    // Each quantized on its own, as the reference keeps the shadow's and the box's coverage in bytes.
                    float shadow = i.shape2.x > 0 ? box_shadow(q, i.shape0, i.shape1, i.shape2.x) : rounded_rect(q, gx, gy, i.shape0, i.shape1);
                    float s = i.shape2.w;
                    vec4 box = i.shape0 - i.shape2.yzyz + vec4(s, s, -s, -s);
                    coverage = quantize(quantize(shadow) * (1 - quantize(rounded_rect(q, gx, gy, box, i.shape3))));
                    break;
                }
                default:
                    coverage = 1;
                    break;
            }
            if (i.clip >= 0 && coverage > 0) coverage *= clip_coverage(i.clip, p);

            vec4 color;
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
                    color = texelFetch(tex, pixel - i.tex.xy, 0);
                    break;
                default:
                    color = i.color0;
                    break;
            }
            fragColor = color * (coverage * i.opacity);
        }

        #endif
        """;
}
