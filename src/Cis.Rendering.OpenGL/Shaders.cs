namespace Cis.Rendering.OpenGL;

/// <summary>
/// The renderer's GLSL 4.50 source, compiled at run time by the driver: the same program as the Metal renderer's
/// <c>Shaders.Source</c> and the Direct3D 11 renderer's HLSL, section for section and computing the same values (laid
/// out differently for Mesa's llvmpipe, with a small second program for the draws that replace, see the remarks), so a
/// change to one is made to the others, and all three are held to the same reference snapshots.
/// </summary>
/// <remarks>
/// <para>
/// One pipeline draws everything: each instance is a quad of whole device pixels (<c>bounds</c>) and the fragment
/// shader computes the pixel's coverage and paint from the instance. Every value is derived from the pixel's own
/// device position through flat per-instance data, never from interpolated attributes, so a pixel comes out the same
/// however the quad around it is cut by damage, layers or clip windows.
/// </para>
/// <para>
/// Where the languages differ: one source holds both stages, each compiled with <see cref="VertexStage"/> or
/// <see cref="FragmentStage"/> (or <see cref="ReplacingStage"/>, see below) defined after the <c>#version</c> line. GL
/// 4.5 core guarantees shader storage blocks only in the fragment stage (the vertex stage's minimum is 0), so the vertex
/// shader reads the two members it needs, <c>bounds</c> and <c>offset</c>, as per-instance integer attributes from the
/// same buffer (<see cref="BoundsAttribute"/>, <see cref="OffsetAttribute"/>), and the fragment shader reads the whole
/// instance from the storage block.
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
/// The source is laid out for llvmpipe, Mesa's software driver (CI, virtual machines, machines without a GPU). It
/// compiles the fragment shader with LLVM at the first draw with each combination of pipeline state it hasn't compiled
/// yet: whether the draw blends, the target's format, and the format of each texture the shader reads and whether its
/// sides are powers of two (twice for a draw that doesn't blend, once for the pixels a triangle covers wholly). Each
/// compile inlines every call and runs both sides of every branch under a mask, so it costs what the code at every call
/// site comes to, and the first frame waits for every state it draws with. Its disk cache doesn't save that: it is
/// empty on a machine's first run, and on later runs Mesa 25.2 and 26.2 often missed variants in it, the blending ones
/// most (roadmap 2.3, item 11). So the backend keeps the states few, and the code each one compiles small.
/// </para>
/// <para>
/// The states: the instances drawn replacing are only the frame's background and the finished frame copied to the
/// window, which the core draws with full coverage, no clip and a solid or texture paint
/// (<see cref="IGpuBackend.SetPipeline"/>), so the replacing pipeline is a program of its own (<see cref="ReplacingStage"/>)
/// whose fragment shader is the few lines of <c>main</c> those instances reach, the same values for them. And the
/// textures are read from two units, <c>masks</c> for R8 and <c>images</c> for the rest (all RGBA8 to GL), the one a
/// draw doesn't read holding that unit's empty texture: as one unit, the mask atlas and the color atlas made two states
/// of every pipeline that reads either; as two, every draw of atlas pages or of no texture is one state. The first frame
/// so compiles the uber-shader once, blending, and the small replacing shader for the frame and for the window, where
/// it compiled the uber-shader six times.
/// </para>
/// <para>
/// The code: the arithmetic is MSL's, but the cases made of rounded rectangles and box shadows evaluate them first, in
/// one loop, and then combine them as MSL's cases do (MSL's main calls <c>rounded_rect</c> at six places and
/// <c>box_shadow</c> at two), so <c>rounded_rect</c> is reached from two call sites (that loop and the clip nodes');
/// the corners of a rounded rectangle and the caps of an arc go one at a time through one call of <c>corner</c> and
/// <c>arc_cap</c>, in loops over a bit set of what is left, which the compiler can't unroll back into four or two
/// copies; <c>arc_cap</c> is two slabs for either kind of cap; and <c>half_plane</c>, <c>slab</c>, <c>corner</c> and
/// <c>below</c> pick their result by selection rather than early returns. That took the fragment shader from about
/// 12100 to 5200 machine instructions per compile (Mesa 25.2, arm64; 14600 to 7100 on x86-64 with AVX2), and each
/// compile to under half the time. Each function's comment says where it differs from MSL's and why that gives the
/// same values.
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

    /// <summary>Defined for the replacing pipeline's fragment stage (see the remarks).</summary>
    public const string ReplacingStage = "#define CIS_REPLACING 1\n";

    /// <summary>The vertex attribute that is the instance's <c>bounds</c>.</summary>
    public const uint BoundsAttribute = 0;

    /// <summary>The vertex attribute that is the instance's <c>offset</c>.</summary>
    public const uint OffsetAttribute = 1;

    /// <summary>The storage block binding of the instances.</summary>
    public const uint InstanceBinding = 0;

    /// <summary>The storage block binding of the clip nodes.</summary>
    public const uint ClipBinding = 1;

    /// <summary>The texture unit of <c>masks</c>: where an R8 texture is bound.</summary>
    public const uint MaskUnit = 0;

    /// <summary>The texture unit of <c>images</c>: where an RGBA or BGRA texture is bound (as GL's RGBA8).</summary>
    public const uint ImageUnit = 1;

    /// <summary>The location of <c>targetSize</c>: the render target's size in pixels.</summary>
    public const int TargetSizeUniform = 0;

    /// <summary>The location of <c>baseInstance</c>: the index in this flush's instances of the draw's first instance.</summary>
    public const int BaseInstanceUniform = 1;

    /// <summary>The location of <c>flipRows</c>: whether the target is the window's framebuffer, shown bottom row first.</summary>
    public const int FlipRowsUniform = 2;

    /// <summary>The location of <c>cornerRadius</c>, the replacing program's: the radius the window's corners are cut to, 0 for none.</summary>
    public const int CornerRadiusUniform = 3;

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

        #if defined(CIS_FRAGMENT) || defined(CIS_REPLACING)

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
        // The texture an instance reads is on the unit for its format, and the other unit holds that one's empty texture.
        layout(binding = 0) uniform sampler2D masks;    // one byte of coverage a texel: glyph and path masks
        layout(binding = 1) uniform sampler2D images;   // premultiplied RGBA: bitmaps, color glyphs, layers, the frame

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

        #endif

        #ifdef CIS_REPLACING

        // The replacing pipeline's fragment shader (see the remarks): what main below computes for the only instances
        // drawn replacing, full coverage with no clip, painted with a solid color (the frame's background) or a texture
        // (the finished frame copied to the window, whose corners are cut to a radius: the coverage of the disc at each
        // by its distance, the same in WindowCorners).
        layout(location = 3) uniform float cornerRadius;

        void main() {
            Instance i = instances[instanceIndex];
            ivec2 row = ivec2(floor(gl_FragCoord.xy));
            if (flipRows) row.y = int(targetSize.y) - 1 - row.y;
            ivec2 pixel = row - i.offset;
            vec4 color = (i.kind >> 8u) == PAINT_TEXTURE ? texelFetch(images, pixel - i.tex.xy, 0) : i.color0;
            vec2 past = abs(gl_FragCoord.xy - targetSize * 0.5) - (targetSize * 0.5 - cornerRadius);
            float inside = past.x > 0 && past.y > 0 ? clamp(cornerRadius - length(past) + 0.5, 0, 1) : 1;
            fragColor = color * i.opacity * inside;
        }

        #endif

        #ifdef CIS_FRAGMENT

        const float PI = 3.14159265358979;
        const float PI_2 = 1.57079632679490;
        const float SQRT1_2 = 0.70710678118655;

        // Area of the pixel square (centered on the origin) where dot(n, x) <= u, for a unit normal with
        // a = max(|n.x|, |n.y|) and b = min(|n.x|, |n.y|). The pieces are picked by selection rather than by early
        // returns, and the two tails share one division (see the remarks): the same values as MSL's half_plane.
        float half_plane(float u, float a, float b) {
            float h = 0.5 * (a + b), k = 0.5 * (a - b);
            float t = h - abs(u);
            float tail = t * t / (2 * a * b);
            float ramp = u < -k ? tail : u <= k ? 0.5 + u / a : 1 - tail;
            return u <= -h ? 0 : u >= h ? 1 : ramp;
        }

        float half_plane(float u, vec2 g) {
            vec2 n = abs(g) / length(g);
            return half_plane(u, max(n.x, n.y), min(n.x, n.y));
        }

        // Area of the pixel where lo <= q <= hi, for a coordinate q with device-space gradient g at the pixel center.
        float slab(float q, float lo, float hi, vec2 g) {
            float len = length(g);
            float c = clamp(half_plane((hi - q) / len, g) - half_plane((lo - q) / len, g), 0.0, 1.0);
            return len > 0 ? c : 0;
        }

        // The coverage c of a rectangle cut by one rounded corner, whose radius r is above 0.
        float corner(vec2 q, vec2 gx, vec2 gy, vec2 c, float r, vec2 side, float coverage) {
            vec2 d = q - c;
            float dist = length(d);
            vec2 n = d / max(dist, 1e-6);
            vec2 g = n.x * gx + n.y * gy;   // device-space gradient of the distance to the corner's center
            float len = length(g);
            bool within = d.x * side.x > 0 && d.y * side.y > 0 && len > 0;
            return within ? min(coverage, half_plane((r - dist) / len, g)) : coverage;
        }

        // Coverage of a rounded rectangle in the space of q, whose coordinates have device gradients gx and gy. The
        // corners with a radius are taken one at a time through one copy of corner (MSL calls it for each of the four;
        // one without a radius leaves the coverage as it is, and the minimum is the same in any order).
        float rounded_rect(vec2 q, vec2 gx, vec2 gy, vec4 r, vec4 radii) {
            float c = slab(q.x, r.x, r.z, gx) * slab(q.y, r.y, r.w, gy);
            uint corners = uint(radii.x > 0) | uint(radii.y > 0) << 1 | uint(radii.z > 0) << 2 | uint(radii.w > 0) << 3;
            for (; corners != 0u && c > 0; corners &= corners - 1u) {
                // 0 top-left, 1 top-right, 2 bottom-right, 3 bottom-left
                uint k = uint(findLSB(corners));
                float radius = radii[k];
                vec2 side = vec2(k == 0u || k == 3u ? -1 : 1, k < 2u ? -1 : 1);
                vec2 center = vec2(side.x < 0 ? r.x + radius : r.z - radius, side.y < 0 ? r.y + radius : r.w - radius);
                c = corner(q, gx, gy, center, radius, side, c);
            }
            return c;
        }

        // Area of the pixel where x <= limit, for a coordinate x with device-space gradient g at the pixel center.
        float below(float x, float limit, vec2 g) {
            float len = length(g);
            return len > 0 ? half_plane((limit - x) / len, g) : (x <= limit ? 1 : 0);
        }

        // Coverage of the cap past one end of an arc, whose middle ends at e: u points across the stroke (out from the
        // circle's center), t along the circle out of the arc. Only the part past the end, which the band leaves out.
        // Both kinds are the product of two slabs: a square cap is the square across the stroke out to half its width
        // past the end; a round cap is the disc of half the width around the end (a slab of the distance from it, open
        // below) past the line across the stroke there (a slab of the distance along, open above). With the open sides
        // far away each slab is MSL's half_plane and 1 - below, and where MSL returns 0 early for a pixel well outside
        // the disc the disc's slab is 0 too. MSL's disc and below fall back to a step where the gradient is zero,
        // which needs a singular transform: those draw nothing (GpuRenderer checks the transform inverts).
        float arc_cap(vec2 q, vec2 gx, vec2 gy, vec2 e, vec2 u, vec2 t, float h, uint cap) {
            const float far = 1e30;
            vec2 de = q - e;
            bool square = cap == 2u;
            float dist = length(de);
            vec2 n = square || !(dist > 1e-6) ? u : de / dist;
            vec2 g = n.x * gx + n.y * gy, ga = t.x * gx + t.y * gy;
            float across = slab(square ? dot(de, u) : dist, square ? -h : -far, h, g);
            return across * slab(dot(de, t), 0, square ? h : far, ga);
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
            vec2 u = phi > 0 ? u1 : u0, t = phi > 0 ? t1 : t0;
            float inside = past > PI_2 ? 0 : past < -PI_2 ? 1 : below(dot(q - (c + r * u), t), 0, t.x * gx + t.y * gy);
            float coverage = sweep > 0 ? band * inside : 0;
            // The caps, the ends one at a time through one copy of arc_cap (bit 0 the start, bit 1 the end).
            for (uint ends = cap != 0u ? 3u : 0u; ends != 0u; ends &= ends - 1u) {
                bool first = (ends & 1u) != 0u;
                vec2 ue = first ? u0 : u1, te = first ? t0 : t1;
                coverage += arc_cap(q, gx, gy, c + r * ue, ue, te, h, cap);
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
            vec4 top = texelFetch(images, ivec2(xa, ya), 0) * (1 - tx) + texelFetch(images, ivec2(xb, ya), 0) * tx;
            vec4 bottom = texelFetch(images, ivec2(xa, yb), 0) * (1 - tx) + texelFetch(images, ivec2(xb, yb), 0) * tx;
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

            // The kinds made of rounded rectangles and box shadows evaluate theirs first, each through one copy of
            // rounded_rect and box_shadow, into shapes: [0] the shape, the border's outer edge, the line, the shadow;
            // [1] the border's inner edge or the box an outside shadow leaves out. MSL calls them in each case.
            uint cover = i.kind & 0xffu;
            vec2 sq = q, sgx = gx, sgy = gy;   // where shape0 and shape1 are
            if (cover == COVER_LINE) {
                // shape2 = (start, unit direction): measure along and across the line.
                vec2 d = q - i.shape2.xy, u = i.shape2.zw, n = vec2(-u.y, u.x);
                sq = vec2(dot(d, u), dot(d, n));
                sgx = u.x * gx + u.y * gy;
                sgy = n.x * gx + n.y * gy;
            }
            bool blurred = cover == COVER_SHADOW || (cover == COVER_SHADOW_OUTSIDE && i.shape2.x > 0);
            float s = i.shape2.w;
            vec4 inner = cover == COVER_BORDER ? i.shape2 : i.shape0 - i.shape2.yzyz + vec4(s, s, -s, -s);
            int count = cover == COVER_SHAPE || cover == COVER_LINE || cover == COVER_SHADOW ? 1
                : cover == COVER_BORDER ? (inner.z > inner.x && inner.w > inner.y ? 2 : 1)
                : cover == COVER_SHADOW_OUTSIDE ? 2 : 0;
            float shapes[2] = float[2](blurred ? box_shadow(q, i.shape0, i.shape1, i.shape2.x) : 0.0, 0.0);
            for (int k = blurred ? 1 : 0; k < count; k++)
                shapes[k] = rounded_rect(sq, sgx, sgy, k == 0 ? i.shape0 : inner, k == 0 ? i.shape1 : i.shape3);

            float coverage;
            switch (cover) {
                case COVER_SHAPE:
                case COVER_LINE:
                case COVER_SHADOW:
                    coverage = quantize(shapes[0]);
                    break;
                case COVER_BORDER:
                    coverage = quantize(shapes[0] - shapes[1]);
                    break;
                case COVER_ARC:
                    coverage = quantize(arc(q, gx, gy, i.shape0, i.shape1));
                    break;
                case COVER_MASK:
                    coverage = texelFetch(masks, pixel - i.tex.xy + i.tex.zw, 0).r;
                    break;
                case COVER_SHADOW_OUTSIDE:
                    // Each quantized on its own, as the reference keeps the shadow's and the box's coverage in bytes.
                    coverage = quantize(quantize(shapes[0]) * (1 - quantize(shapes[1])));
                    break;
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
                    color = texelFetch(images, pixel - i.tex.xy, 0);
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
