//-----------------------------------------------------------------------------
// Lumn for Windows - perimeter glow shader
//
// Draws a band of light around the inside edge of a display. The centre of the
// screen is never rasterised at all: the geometry is four non-overlapping quads
// that tile the perimeter band, so fill cost scales with (perimeter x thickness)
// rather than with screen area. A thin rim is close to free even on integrated
// graphics.
//
// There is deliberately no blur pass. Blurring a 1920x1200 surface every frame
// on an Iris Xe would cost more than this entire application is allowed to use.
// The falloff is evaluated analytically per pixel instead, which is a handful of
// ALU operations and produces a cleaner result than a separable blur of any
// affordable radius.
//
// Gradient interpolation happens in Oklab. Interpolating in sRGB sends a
// blue-to-orange sweep through a dead grey midpoint, and the midpoint is most of
// what the user actually looks at.
//
// Compiled at runtime with D3DCompile - there is no fxc.exe on the build machine.
//-----------------------------------------------------------------------------

cbuffer GlowParams : register(b0)
{
    float2 Resolution;      // physical pixels of this display
    float  Thickness;       // band depth in physical pixels
    float  FalloffPower;    // higher = tighter rim, lower = broader wash

    float  Intensity;       // master 0..1, after glow / audio / battery scaling
    float  FlowOffset;      // 0..1, rotates the gradient around the perimeter
    float  BalanceExponent; // biases the gradient toward primary or secondary
    float  Time;            // seconds since start, for dithering

    float4 PrimaryLab;      // Oklab L,a,b of the primary colour
    float4 SecondaryLab;    // Oklab L,a,b of the secondary colour
    float4 EdgeWeights;     // per-edge gain: top, right, bottom, left

    float  DitherAmount;    // 0 disables; ~1/255 removes banding on wide washes
    float  UseGradient;     // 0 = primary only, 1 = two-colour gradient
    float  CornerBoost;     // extra reach into the corners, 0..1
    float  _pad;
};

struct VSOutput
{
    float4 position : SV_Position;
};

//-----------------------------------------------------------------------------
// Vertex shader. Positions arrive already in normalised device coordinates; the
// CPU rebuilds the four quads whenever thickness or resolution changes, which is
// rare, so there is nothing to transform here.
//-----------------------------------------------------------------------------
VSOutput VSMain(float2 pos : POSITION)
{
    VSOutput o;
    o.position = float4(pos, 0.0f, 1.0f);
    return o;
}

//-----------------------------------------------------------------------------
// Oklab -> linear sRGB -> gamma sRGB.
//
// The swapchain is B8G8R8A8_UNORM (not _SRGB), so DWM interprets the stored
// values as already gamma-encoded and this shader must do the encode itself.
//-----------------------------------------------------------------------------
float3 OklabToLinearSrgb(float3 lab)
{
    float l_ = lab.x + 0.3963377774f * lab.y + 0.2158037573f * lab.z;
    float m_ = lab.x - 0.1055613458f * lab.y - 0.0638541728f * lab.z;
    float s_ = lab.x - 0.0894841775f * lab.y - 1.2914855480f * lab.z;

    float l = l_ * l_ * l_;
    float m = m_ * m_ * m_;
    float s = s_ * s_ * s_;

    return float3(
         4.0767416621f * l - 3.3077115913f * m + 0.2309699292f * s,
        -1.2684380046f * l + 2.6097574011f * m - 0.3413193965f * s,
        -0.0041960863f * l - 0.7034186147f * m + 1.7076147010f * s);
}

float3 LinearToGamma(float3 c)
{
    c = saturate(c);
    // Branchless sRGB encode. The lerp picks the linear segment below the knee.
    float3 hi = 1.055f * pow(c, 1.0f / 2.4f) - 0.055f;
    float3 lo = c * 12.92f;
    return lerp(lo, hi, step(0.0031308f, c));
}

//-----------------------------------------------------------------------------
// Cheap hash for dithering. Removes the visible banding that an 8-bit surface
// produces across a wide, slowly varying alpha ramp - which is exactly what a
// thick low-glow wash is.
//-----------------------------------------------------------------------------
float Hash21(float2 p)
{
    p = frac(p * float2(123.34f, 456.21f));
    p += dot(p, p + 45.32f);
    return frac(p.x * p.y);
}

//-----------------------------------------------------------------------------
// Pixel shader.
//-----------------------------------------------------------------------------
float4 PSMain(VSOutput input) : SV_Target
{
    float2 p = input.position.xy;           // pixel centre, physical pixels
    float2 res = max(Resolution, 1.0f);

    // Distance from this pixel to each of the four edges.
    float dTop    = p.y;
    float dRight  = res.x - p.x;
    float dBottom = res.y - p.y;
    float dLeft   = p.x;

    float d = min(min(dTop, dBottom), min(dLeft, dRight));

    // -- Falloff ------------------------------------------------------------
    // u runs 0 at the screen edge to 1 at the inner boundary of the band.
    float thickness = max(Thickness, 1.0f);
    float u = saturate(d / thickness);

    // pow(1-u, power) is bright at the edge and eases to nothing at the inner
    // boundary. The extra smoothstep removes the faint straight line that pow
    // alone leaves where its derivative is still non-zero at u = 1.
    float falloff = pow(saturate(1.0f - u), FalloffPower) * smoothstep(1.0f, 0.85f, u);

    // Corner compensation.
    //
    // A corner is where the second-nearest edge is also close. In the middle of an
    // edge the second-nearest edge is half a screen away, so it contributes nothing.
    //
    // The previous version of this computed
    //     min(min(dTop, dBottom), min(dLeft, dRight))
    // which is just d again - the nearest edge, not the second nearest - so
    // "cornerness" collapsed to (1 - u) and the boost applied uniformly along the
    // whole rim instead of at the corners. Corners got no compensation at all.
    float vertical = min(dTop, dBottom);
    float horizontal = min(dLeft, dRight);
    float second = max(vertical, horizontal);

    float cornerness = 1.0f - saturate(second / thickness);
    falloff *= 1.0f + CornerBoost * cornerness * cornerness;

    // -- Perimeter parameter ------------------------------------------------
    // Arc length clockwise from the top-left corner, normalised to 0..1. This is
    // continuous across the corner diagonals: at the top-right corner the top
    // edge reaches x = W and the right edge starts at W + 0, so they meet.
    float perimeter = 2.0f * (res.x + res.y);
    float arc;
    if (d == dTop)         arc = p.x;
    else if (d == dRight)  arc = res.x + p.y;
    else if (d == dBottom) arc = res.x + res.y + (res.x - p.x);
    else                   arc = 2.0f * res.x + res.y + (res.y - p.y);

    float t = frac(arc / perimeter + FlowOffset);

    // -- Gradient -----------------------------------------------------------
    // A triangular sweep so the gradient closes on itself with no seam where the
    // perimeter wraps. The exponent biases how much of the ring each colour owns:
    // a balance of 0.6 gives the primary roughly 60% of the perimeter.
    float tri = 1.0f - abs(2.0f * t - 1.0f);
    float mixAmount = pow(smoothstep(0.0f, 1.0f, tri), BalanceExponent);
    mixAmount *= UseGradient;

    float3 lab = lerp(PrimaryLab.rgb, SecondaryLab.rgb, mixAmount);
    float3 rgb = LinearToGamma(OklabToLinearSrgb(lab));

    // -- Per-edge gain (Spectrum mode) --------------------------------------
    // Inverse-distance weighting blends the two contributing edges smoothly
    // through each corner, so bass on the bottom edge does not end at a hard
    // diagonal where it meets the sides.
    float4 inv = 1.0f / (float4(dTop, dRight, dBottom, dLeft) + thickness * 0.5f);
    float4 w = inv / max(dot(inv, 1.0f.xxxx), 1e-5f);
    float edgeGain = dot(w, EdgeWeights);

    // -- Compose ------------------------------------------------------------
    float alpha = saturate(falloff * Intensity * edgeGain);

    // Dither before quantisation to 8 bits, not after.
    alpha += (Hash21(p + Time) - 0.5f) * DitherAmount;
    alpha = saturate(alpha);

    // Premultiplied: DirectComposition and DWM expect colour already scaled by
    // alpha. Returning straight alpha here produces a bright halo at the edges.
    return float4(rgb * alpha, alpha);
}
