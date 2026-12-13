//-----------------------------------------------------------------------------
// Illuminase for Windows - perimeter glow shader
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

    float  DisplacementScale; // how much of the band depth the field may add, 0 disables
    float  HighlightGain;     // brightness of the transient highlight layer
    float  AmbientWeight;     // weight of the wide soft layer, 0 skips it
    float  CoreWeight;        // weight of the tight rim layer, 0 skips it
};

//-----------------------------------------------------------------------------
// The perimeter field: one texel per sample point around the edge, red carrying
// displacement and green carrying the transient highlight.
//
// Sampled with linear filtering and wrapping in U, so the hardware supplies the
// interpolation between sample points for free and the field closes on itself
// across the top-left corner with no seam.
//-----------------------------------------------------------------------------
#define FIELD_SAMPLES 256.0f

Texture2D<float2> FieldMap : register(t0);
SamplerState FieldSampler : register(s0);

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

    // -- Perimeter parameter ------------------------------------------------
    // Arc length clockwise from the top-left corner, normalised to 0..1. This is
    // continuous across the corner diagonals: at the top-right corner the top
    // edge reaches x = W and the right edge starts at W + 0, so they meet.
    //
    // This is the position the colour gradient sweeps along. The field below uses
    // the same arc length but derives it differently; see there for why.
    float perimeter = 2.0f * (res.x + res.y);
    float arc;
    if (d == dTop)         arc = p.x;
    else if (d == dRight)  arc = res.x + p.y;
    else if (d == dBottom) arc = res.x + res.y + (res.x - p.x);
    else                   arc = 2.0f * res.x + res.y + (res.y - p.y);

    float s = arc / perimeter;

    // -- Field --------------------------------------------------------------
    // Two candidate positions, blended through the corners.
    //
    // The nearest edge alone will not do. Arc position switches branch across a
    // corner diagonal - a pixel just above it is a short way along the top edge,
    // one just below is a short way up the left edge - and those are genuinely
    // different points on the perimeter, so the field value jumps between them.
    // With a constant band depth that jump was invisible, and the gradient
    // survives it because its triangular sweep is symmetric about the wrap. An
    // arbitrary field has neither excuse and creases along every diagonal.
    //
    // So sample the nearest vertical edge and the nearest horizontal edge, and
    // cross-fade between them over a band-depth either side of the diagonal.
    // Exactly on it the two contribute equally, which is continuous, and it is
    // also the physically sensible reading: a corner is lit by both edges.
    float arcV = (dTop <= dBottom) ? p.x : (res.x + res.y + (res.x - p.x));
    float arcH = (dLeft <= dRight) ? (2.0f * res.x + res.y + (res.y - p.y)) : (res.x + p.y);

    float vertical = min(dTop, dBottom);
    float horizontal = min(dLeft, dRight);

    float baseThickness = max(Thickness, 1.0f);
    float blend = saturate(0.5f + 0.5f * (horizontal - vertical) / baseThickness);
    blend = blend * blend * (3.0f - 2.0f * blend);

    // Half a texel of offset puts the lookup on texel centres, so sample n of
    // the field lands exactly at arc position n / FIELD_SAMPLES rather than
    // half a sample out of step with it.
    float2 fieldV = FieldMap.SampleLevel(
        FieldSampler, float2(arcV / perimeter + 0.5f / FIELD_SAMPLES, 0.5f), 0.0f);
    float2 fieldH = FieldMap.SampleLevel(
        FieldSampler, float2(arcH / perimeter + 0.5f / FIELD_SAMPLES, 0.5f), 0.0f);

    float2 field = lerp(fieldH, fieldV, blend);

    float displacement = field.x * DisplacementScale;
    float highlight    = field.y;

    // -- Falloff ------------------------------------------------------------
    // The band deepens and shallows around the perimeter with the field. Only the
    // inner boundary moves: the outer one is the physical edge of the display and
    // has nowhere to go. Geometry is rasterised with headroom for the largest
    // displacement the field can produce, so a peak has pixels to be drawn into.
    float thickness = max(baseThickness * (1.0f + displacement), 1.0f);

    // u runs 0 at the screen edge to 1 at the inner boundary of the band.
    float u = saturate(d / thickness);
    float e = saturate(1.0f - u);

    // Removes the faint straight line that pow alone leaves where its derivative
    // is still non-zero at u = 1.
    float edgeFade = smoothstep(1.0f, 0.85f, u);

    // Three layers of light rather than one, summed and then normalised by their
    // own weights so that changing the mix changes the *shape* of the falloff and
    // not simply how bright it is. A blur pass per layer would be the textbook
    // approach and is unaffordable here; evaluating each analytically costs two
    // extra pow instructions and produces a cleaner result than a separable blur
    // of any radius this budget could pay for.
    //
    // Both extra layers are skipped when their weight is zero, which is the case
    // for every non-reactive path and for the Low quality tier. The branch is
    // uniform across the whole draw, so it costs nothing.
    float falloff = pow(e, FalloffPower);
    float weightSum = 1.0f;

    if (AmbientWeight > 0.0f)
    {
        // Very soft, reaching far further inward than the main band.
        falloff += AmbientWeight * pow(e, max(FalloffPower * 0.35f, 0.6f));
        weightSum += AmbientWeight;
    }

    if (CoreWeight > 0.0f)
    {
        // Tight to the edge, and the layer that follows the deformation most
        // closely because it is the one concentrated where the field acts.
        falloff += CoreWeight * pow(e, FalloffPower * 2.6f);
        weightSum += CoreWeight;
    }

    falloff = falloff / weightSum * edgeFade;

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
    float second = max(vertical, horizontal);

    float cornerness = 1.0f - saturate(second / thickness);
    falloff *= 1.0f + CornerBoost * cornerness * cornerness;

    // -- Gradient -----------------------------------------------------------
    // A triangular sweep so the gradient closes on itself with no seam where the
    // perimeter wraps. The exponent biases how much of the ring each colour owns:
    // a balance of 0.6 gives the primary roughly 60% of the perimeter.
    //
    // The gradient rotates with FlowOffset; the field above deliberately does not,
    // because the deformation belongs to the shape of the screen while the colour
    // travels around it.
    float t = frac(s + FlowOffset);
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

    // -- Transient highlight ------------------------------------------------
    // The fourth layer, and the one that makes a real musical moment feel like an
    // event: extremely tight to the edge, and present only for the fraction of a
    // second after an impact. Kept inside the same Intensity and edgeGain terms as
    // everything else so that pausing or fading still applies to it.
    float highlightFalloff = pow(e, FalloffPower * 2.4f + 2.0f);
    float emphasis = highlight * HighlightGain * highlightFalloff;

    // -- Compose ------------------------------------------------------------
    float alpha = saturate((falloff + emphasis) * Intensity * edgeGain);

    // Dither before quantisation to 8 bits, not after.
    alpha += (Hash21(p + Time) - 0.5f) * DitherAmount;
    alpha = saturate(alpha);

    // Premultiplied: DirectComposition and DWM expect colour already scaled by
    // alpha. Returning straight alpha here produces a bright halo at the edges.
    return float4(rgb * alpha, alpha);
}
