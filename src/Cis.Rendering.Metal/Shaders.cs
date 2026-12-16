namespace Cis.Rendering.Metal;

/// <summary>The renderer's Metal Shading Language source, compiled once per device when the first renderer starts.</summary>
/// <remarks>
/// <para>
/// One pipeline draws everything: each instance is a quad of whole device pixels (<c>bounds</c>) and the fragment
/// function computes the pixel's coverage and paint from the instance. Every value is derived from the pixel's own
/// device position through flat per-instance data, never from interpolated attributes, so a pixel comes out the
/// same however the quad around it is cut by damage, layers or clip windows.
/// </para>
/// <para>
/// Coverage follows the CPU reference: masks (glyphs, paths) are the same bytes it blends; rectangles get the exact
/// area of the pixel inside each pair of parallel edges (exact whenever edges are axis-aligned, and along any single
/// straight edge); corners use the area under the tangent line of the arc. Coverage is quantized to 8 bits before
/// blending, as the reference does. Blending is source-over on premultiplied, sRGB-encoded values.
/// </para>
/// <para>
/// <see cref="GpuInstance"/> and <see cref="GpuClip"/> mirror the structs here byte for byte; tests check the layout
/// against the compiler's.
/// </para>
/// <para>
/// The Direct3D 11 renderer's HLSL (<c>Cis.Rendering.D3D11.Shaders</c>) is the same program, section for section: a
/// change to one is made to the other, and both are held to the same reference snapshots.
/// </para>
/// </remarks>
internal static class Shaders
{
    public const string VertexFunction = "cis_vertex";
    public const string FragmentFunction = "cis_fragment";
    public const string LayoutKernel = "cis_layout";

    public const string Source = """
        #include <metal_stdlib>
        using namespace metal;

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

        enum Coverage : uint { CoverFull = 0, CoverShape = 1, CoverBorder = 2, CoverLine = 3, CoverShadow = 4, CoverMask = 5, CoverShadowOutside = 6, CoverArc = 7 };
        enum Paint : uint { PaintSolid = 0, PaintLinear = 1, PaintRadial = 2, PaintBitmap = 3, PaintTexture = 4 };

        struct VertexOut {
            float4 position [[position]];
            uint instance [[flat]];
        };

        vertex VertexOut cis_vertex(uint vid [[vertex_id]], uint iid [[instance_id]],
                                    const device Instance* instances [[buffer(0)]],
                                    constant float2& target_size [[buffer(1)]]) {
            int4 b = instances[iid].bounds;
            float2 corner = float2((vid & 1) ? b.z : b.x, (vid & 2) ? b.w : b.y) + float2(instances[iid].offset);
            float2 p = corner / target_size;
            VertexOut out;
            out.position = float4(p.x * 2 - 1, 1 - p.y * 2, 0, 1);
            out.instance = iid;
            return out;
        }

        // Area of the pixel square (centered on the origin) where dot(n, x) <= u, for a unit normal with
        // a = max(|n.x|, |n.y|) and b = min(|n.x|, |n.y|).
        static float half_plane(float u, float a, float b) {
            float h = 0.5f * (a + b);
            if (u <= -h) return 0;
            if (u >= h) return 1;
            float k = 0.5f * (a - b);
            if (u < -k) { float t = u + h; return t * t / (2 * a * b); }
            if (u <= k) return 0.5f + u / a;
            float t = h - u;
            return 1 - t * t / (2 * a * b);
        }

        static float half_plane(float u, float2 g) {
            float2 n = abs(g) / length(g);
            return half_plane(u, max(n.x, n.y), min(n.x, n.y));
        }

        // Area of the pixel where lo <= q <= hi, for a coordinate q with device-space gradient g at the pixel center.
        static float slab(float q, float lo, float hi, float2 g) {
            float len = length(g);
            if (!(len > 0)) return 0;
            return clamp(half_plane((hi - q) / len, g) - half_plane((lo - q) / len, g), 0.0f, 1.0f);
        }

        static float corner(float2 q, float2 gx, float2 gy, float2 c, float r, float2 side, float coverage) {
            float2 d = q - c;
            if (!(r > 0) || d.x * side.x <= 0 || d.y * side.y <= 0) return coverage;
            float dist = length(d);
            float2 n = d / max(dist, 1e-6f);
            float2 g = n.x * gx + n.y * gy;   // device-space gradient of the distance to the corner's center
            float len = length(g);
            if (!(len > 0)) return coverage;
            return min(coverage, half_plane((r - dist) / len, g));
        }

        // Coverage of a rounded rectangle in the space of q, whose coordinates have device gradients gx and gy.
        static float rounded_rect(float2 q, float2 gx, float2 gy, float4 r, float4 radii) {
            float c = slab(q.x, r.x, r.z, gx) * slab(q.y, r.y, r.w, gy);
            if (all(radii == 0) || c == 0) return c;
            c = corner(q, gx, gy, float2(r.x + radii.x, r.y + radii.x), radii.x, float2(-1, -1), c);
            c = corner(q, gx, gy, float2(r.z - radii.y, r.y + radii.y), radii.y, float2(1, -1), c);
            c = corner(q, gx, gy, float2(r.z - radii.z, r.w - radii.z), radii.z, float2(1, 1), c);
            c = corner(q, gx, gy, float2(r.x + radii.w, r.w - radii.w), radii.w, float2(-1, 1), c);
            return c;
        }

        // Area of the pixel where x <= limit, for a coordinate x with device-space gradient g at the pixel center.
        static float below(float x, float limit, float2 g) {
            float len = length(g);
            if (!(len > 0)) return x <= limit ? 1 : 0;
            return half_plane((limit - x) / len, g);
        }

        // Coverage of the cap past one end of an arc, whose middle ends at e: u points across the stroke (out from the
        // circle's center), t along the circle out of the arc. Only the part past the end, which the band leaves out.
        static float arc_cap(float2 q, float2 gx, float2 gy, float2 e, float2 u, float2 t, float h, uint cap) {
            float2 de = q - e;
            float along = dot(de, t);
            float2 ga = t.x * gx + t.y * gy;
            if (cap == 2) {
                float2 gr = u.x * gx + u.y * gy;
                return slab(dot(de, u), -h, h, gr) * slab(along, 0, h, ga);
            }
            float dist = length(de);
            if (dist > h + 2 * max(length(gx), length(gy))) return 0;
            float2 n = dist > 1e-6f ? de / dist : u;
            float2 g = n.x * gx + n.y * gy;
            float len = length(g);
            float disc = len > 0 ? half_plane((h - dist) / len, g) : (dist <= h ? 1 : 0);
            return disc * (1 - below(along, 0, ga));
        }

        // Coverage of a stretch of a circle's edge (see Outlines.AddArc): shape0 = center, radius to the middle of the
        // stroke, half its width; shape1 = start and sweep angles, cap (0 butt, 1 round, 2 square).
        static float arc(float2 q, float2 gx, float2 gy, float4 s0, float4 s1) {
            float2 c = s0.xy;
            float r = s0.z, h = s0.w;
            float start = s1.x, sweep = s1.y;
            uint cap = uint(s1.z);
            float2 d = q - c;
            float dist = length(d);
            float2 n = dist > 1e-6f ? d / dist : float2(1, 0);
            float band = slab(dist, r - h, r + h, n.x * gx + n.y * gy);
            if (abs(sweep) >= 2 * M_PI_F) return band;
            if (sweep < 0) { start += sweep; sweep = -sweep; }
            // Past the nearer end by how much of a turn: the line across the stroke there cuts the band, which holds
            // only near the end, so well past it or well before it the angle decides.
            float phi = atan2(d.y, d.x) - (start + sweep * 0.5f);
            phi -= 2 * M_PI_F * floor((phi + M_PI_F) / (2 * M_PI_F));
            float past = abs(phi) - sweep * 0.5f;
            float2 u0 = float2(cos(start), sin(start));
            float2 u1 = float2(cos(start + sweep), sin(start + sweep));
            float2 t0 = float2(u0.y, -u0.x), t1 = float2(-u1.y, u1.x);
            float inside;
            if (past > M_PI_2_F) inside = 0;
            else if (past < -M_PI_2_F) inside = 1;
            else {
                float2 u = phi > 0 ? u1 : u0, t = phi > 0 ? t1 : t0;
                float2 ga = t.x * gx + t.y * gy;
                inside = below(dot(q - (c + r * u), t), 0, ga);
            }
            float coverage = sweep > 0 ? band * inside : 0;
            if (cap != 0) {
                coverage += arc_cap(q, gx, gy, c + r * u0, u0, t0, h, cap);
                coverage += arc_cap(q, gx, gy, c + r * u1, u1, t1, h, cap);
            }
            return clamp(coverage, 0.0f, 1.0f);
        }

        static float2 erf2(float2 x) {
            float2 s = sign(x), a = abs(x);
            x = 1.0f + (0.278393f + (0.230389f + 0.078108f * (a * a)) * a) * a;
            x *= x;
            return s - s / (x * x);
        }

        // The integral over x of a Gaussian centered on p.x across one row of a rounded box, y from its center.
        static float shadow_row(float x, float y, float sigma, float rl, float rr, float2 half_size) {
            float dl = min(half_size.y - rl - abs(y), 0.0f);
            float left = half_size.x - rl + sqrt(max(0.0f, rl * rl - dl * dl));
            float dr = min(half_size.y - rr - abs(y), 0.0f);
            float right = half_size.x - rr + sqrt(max(0.0f, rr * rr - dr * dr));
            float2 integral = 0.5f + 0.5f * erf2((x + float2(left, -right)) * (M_SQRT1_2_F / sigma));
            return integral.x - integral.y;
        }

        // A rounded box convolved with an isotropic Gaussian: exact across x, sampled across y (after Evan Wallace).
        static float box_shadow(float2 q, float4 r, float4 radii, float sigma) {
            float2 center = (r.xy + r.zw) * 0.5f;
            float2 half_size = (r.zw - r.xy) * 0.5f;
            float2 p = q - center;
            float k = M_SQRT1_2_F / sigma;
            if (all(radii == 0)) {
                float4 e = 0.5f + 0.5f * float4(erf2((p.x + float2(half_size.x, -half_size.x)) * k),
                                                erf2((p.y + float2(half_size.y, -half_size.y)) * k));
                return (e.x - e.y) * (e.z - e.w);
            }
            const int samples = 16;
            float low = p.y - half_size.y, high = p.y + half_size.y;
            float start = clamp(-3 * sigma, low, high), end = clamp(3 * sigma, low, high);
            float step = (end - start) / samples;
            float y = start + step * 0.5f;
            float value = 0;
            for (int i = 0; i < samples; i++) {
                float row = p.y - y;
                float rl = row < 0 ? radii.x : radii.w;
                float rr = row < 0 ? radii.y : radii.z;
                float weight = exp(-(y * y) / (2 * sigma * sigma)) / (2.50662827f * sigma);
                value += shadow_row(p.x, row, sigma, rl, rr, half_size) * weight * step;
                y += step;
            }
            return value;
        }

        static float quantize(float coverage) {
            return floor(clamp(coverage, 0.0f, 1.0f) * 255 + 0.5f) / 255;
        }

        static float clip_coverage(int index, float2 p, const device ClipNode* clips) {
            float m = 1;
            while (index >= 0 && m > 0) {
                ClipNode c = clips[index];
                float2 gx = float2(c.inv.x, c.inv.z), gy = float2(c.inv.y, c.inv.w);
                float2 q = float2(dot(p, gx), dot(p, gy)) + c.invT;
                m *= quantize(rounded_rect(q, gx, gy, c.rect, c.radii));
                index = c.parent;
            }
            return m;
        }

        static float4 sample_bitmap(texture2d<float, access::read> tex, float2 q, float4 dst, float4 src, int4 limits) {
            if (limits.y < limits.x || limits.w < limits.z) return 0;
            float u = src.x + (q.x - dst.x) * src.z / dst.z;
            float v = src.y + (q.y - dst.y) * src.w / dst.w;
            float fx = u - 0.5f, fy = v - 0.5f;
            float x0f = floor(fx), y0f = floor(fy);
            float tx = fx - x0f, ty = fy - y0f;
            int x0 = int(x0f), y0 = int(y0f);
            uint xa = uint(clamp(x0, limits.x, limits.y)), xb = uint(clamp(x0 + 1, limits.x, limits.y));
            uint ya = uint(clamp(y0, limits.z, limits.w)), yb = uint(clamp(y0 + 1, limits.z, limits.w));
            float4 top = tex.read(uint2(xa, ya)) * (1 - tx) + tex.read(uint2(xb, ya)) * tx;
            float4 bottom = tex.read(uint2(xa, yb)) * (1 - tx) + tex.read(uint2(xb, yb)) * tx;
            return top * (1 - ty) + bottom * ty;
        }

        static float4 gradient(float4 c0, float4 c1, float t) {
            t = clamp(t, 0.0f, 1.0f);
            return c0 * (1 - t) + c1 * t;
        }

        fragment float4 cis_fragment(VertexOut in [[stage_in]],
                                     const device Instance* instances [[buffer(0)]],
                                     const device ClipNode* clips [[buffer(1)]],
                                     texture2d<float, access::read> tex [[texture(0)]]) {
            const device Instance& i = instances[in.instance];
            int2 pixel = int2(floor(in.position.xy)) - i.offset;
            float2 p = float2(pixel) + 0.5f;
            float2 gx = float2(i.inv.x, i.inv.z), gy = float2(i.inv.y, i.inv.w);
            float2 q = float2(dot(p, gx), dot(p, gy)) + i.invT;

            float coverage;
            switch (i.kind & 0xff) {
                case CoverShape:
                    coverage = quantize(rounded_rect(q, gx, gy, i.shape0, i.shape1));
                    break;
                case CoverBorder: {
                    float outer = rounded_rect(q, gx, gy, i.shape0, i.shape1);
                    float inner = i.shape2.z > i.shape2.x && i.shape2.w > i.shape2.y ? rounded_rect(q, gx, gy, i.shape2, i.shape3) : 0;
                    coverage = quantize(outer - inner);
                    break;
                }
                case CoverLine: {
                    // shape2 = (start, unit direction): measure along and across the line.
                    float2 d = q - i.shape2.xy, u = i.shape2.zw, n = float2(-u.y, u.x);
                    float2 lq = float2(dot(d, u), dot(d, n));
                    float2 lgx = u.x * gx + u.y * gy, lgy = n.x * gx + n.y * gy;
                    coverage = quantize(rounded_rect(lq, lgx, lgy, i.shape0, i.shape1));
                    break;
                }
                case CoverShadow:
                    coverage = quantize(box_shadow(q, i.shape0, i.shape1, i.shape2.x));
                    break;
                case CoverArc:
                    coverage = quantize(arc(q, gx, gy, i.shape0, i.shape1));
                    break;
                case CoverMask:
                    coverage = tex.read(uint2(pixel - i.tex.xy + i.tex.zw)).r;
                    break;
                case CoverShadowOutside: {
                    // Each quantized on its own, as the reference keeps the shadow's and the box's coverage in bytes.
                    float shadow = i.shape2.x > 0 ? box_shadow(q, i.shape0, i.shape1, i.shape2.x) : rounded_rect(q, gx, gy, i.shape0, i.shape1);
                    float s = i.shape2.w;
                    float4 box = i.shape0 - i.shape2.yzyz + float4(s, s, -s, -s);
                    coverage = quantize(quantize(shadow) * (1 - quantize(rounded_rect(q, gx, gy, box, i.shape3))));
                    break;
                }
                default:
                    coverage = 1;
                    break;
            }
            if (i.clip >= 0 && coverage > 0) coverage *= clip_coverage(i.clip, p, clips);

            float4 color;
            switch (i.kind >> 8) {
                case PaintLinear:
                    color = gradient(i.color0, i.color1, i.paint0.x * p.x + i.paint0.y * p.y + i.paint0.z);
                    break;
                case PaintRadial:
                    color = gradient(i.color0, i.color1, length(q - i.paint0.xy) / i.paint0.z);
                    break;
                case PaintBitmap:
                    color = sample_bitmap(tex, q, i.paint0, i.paint1, i.tex);
                    break;
                case PaintTexture:
                    color = tex.read(uint2(pixel - i.tex.xy));
                    break;
                default:
                    color = i.color0;
                    break;
            }
            return color * (coverage * i.opacity);
        }

        // Reports the struct layout the compiler chose, so tests can compare it with the C# mirror.
        #define CIS_OFFSET(p, field) uint((device const char*)&(p)->field - (device const char*)(p))
        kernel void cis_layout(device uint* out [[buffer(0)]],
                               device const Instance* i [[buffer(1)]],
                               device const ClipNode* c [[buffer(2)]]) {
            out[0] = sizeof(Instance);
            out[1] = CIS_OFFSET(i, inv);
            out[2] = CIS_OFFSET(i, invT);
            out[3] = CIS_OFFSET(i, kind);
            out[4] = CIS_OFFSET(i, clip);
            out[5] = CIS_OFFSET(i, color0);
            out[6] = CIS_OFFSET(i, shape0);
            out[7] = CIS_OFFSET(i, paint0);
            out[8] = CIS_OFFSET(i, tex);
            out[9] = CIS_OFFSET(i, opacity);
            out[15] = CIS_OFFSET(i, offset);
            out[10] = sizeof(ClipNode);
            out[11] = CIS_OFFSET(c, parent);
            out[12] = CIS_OFFSET(c, rect);
            out[13] = CIS_OFFSET(c, radii);
            out[14] = 0;
        }
        """;
}
