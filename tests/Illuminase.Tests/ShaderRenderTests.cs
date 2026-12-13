using System.Reflection;
using System.Runtime.InteropServices;
using Illuminase.Core.Audio;
using Illuminase.Core.Settings;
using Illuminase.Rendering;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Xunit;

namespace Illuminase.Tests;

/// <summary>
/// Renders Glow.hlsl for real and inspects the pixels.
///
/// Everything else in this suite stops at the boundary of the GPU, which leaves a gap: the
/// shader is where the perimeter field is turned into a shape, and a discontinuity introduced
/// there is invisible to any test that only looks at the numbers going in. The first version
/// of the field creased visibly along all four corner diagonals - the arc parameter switches
/// branch across them - and nothing on the CPU side could have caught it.
///
/// This runs on WARP, the software rasteriser, so it needs no graphics hardware and behaves
/// identically on any machine. It costs about a second.
/// </summary>
public sealed class ShaderRenderTests : IDisposable
{
    private const int Width = 480;
    private const int Height = 300;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11PixelShader _ps;

    /// <summary>
    /// The same pixel shader with the corner blend removed, so a test can show that the blend
    /// is doing something rather than merely asserting a number that happens to pass.
    /// </summary>
    private readonly ID3D11PixelShader _psWithoutCornerBlend;
    private readonly ID3D11InputLayout _layout;
    private readonly ID3D11Buffer _vertexBuffer;
    private readonly ID3D11Buffer _constantBuffer;
    private readonly ID3D11Texture2D _target;
    private readonly ID3D11Texture2D _staging;
    private readonly ID3D11RenderTargetView _rtv;
    private readonly ID3D11Texture2D _fieldTexture;
    private readonly ID3D11ShaderResourceView _fieldView;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11BlendState _blend;
    private readonly ID3D11RasterizerState _raster;
    private readonly MethodInfo _constantsFrom;

    public ShaderRenderTests()
    {
        D3D11.D3D11CreateDevice(
            null, DriverType.Warp, DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out _device!, out _, out _context!).CheckError();

        var assembly = typeof(LightingEngine).Assembly;

        using var stream = assembly.GetManifestResourceStream("Illuminase.Rendering.Shaders.Glow.hlsl")!;
        var source = new StreamReader(stream).ReadToEnd();

        Compiler.Compile(source, [], null!, "VSMain", "Glow.hlsl", "vs_5_0",
            ShaderFlags.OptimizationLevel3, EffectFlags.None, out var vsBlob, out _).CheckError();
        Compiler.Compile(source, [], null!, "PSMain", "Glow.hlsl", "ps_5_0",
            ShaderFlags.OptimizationLevel3, EffectFlags.None, out var psBlob, out _).CheckError();

        _vs = _device.CreateVertexShader(vsBlob);
        _ps = _device.CreatePixelShader(psBlob);
        _psWithoutCornerBlend = CompileWithoutCornerBlend(source);
        _layout = _device.CreateInputLayout(
            [new InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0)], vsBlob);

        vsBlob.Dispose();
        psBlob.Dispose();

        // One quad over the whole target. The four perimeter quads the renderer actually uses
        // are a fill-rate optimisation; the shader makes the interior transparent by itself,
        // so covering everything shows the same picture and also proves that it does.
        float[] verts = [-1f, 1f, 1f, 1f, -1f, -1f, 1f, 1f, 1f, -1f, -1f, -1f];
        _vertexBuffer = _device.CreateBuffer(verts, BindFlags.VertexBuffer, ResourceUsage.Immutable);

        var targetDesc = new Texture2DDescription
        {
            Width = Width, Height = Height, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget,
        };
        _target = _device.CreateTexture2D(targetDesc);
        _rtv = _device.CreateRenderTargetView(_target);

        _staging = _device.CreateTexture2D(targetDesc with
        {
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
        });

        var constantsType = assembly.GetType("Illuminase.Rendering.GlowConstants", throwOnError: true)!;
        _constantsFrom = constantsType.GetMethod("From", BindingFlags.Public | BindingFlags.Static)!;

        _constantBuffer = _device.CreateBuffer(new BufferDescription
        {
            ByteWidth = (uint)Marshal.SizeOf(constantsType),
            BindFlags = BindFlags.ConstantBuffer,
            Usage = ResourceUsage.Dynamic,
            CPUAccessFlags = CpuAccessFlags.Write,
        });

        _fieldTexture = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = PerimeterField.SampleCount, Height = 1, MipLevels = 1, ArraySize = 1,
            Format = Format.R16G16_Float,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.Write,
        });
        _fieldView = _device.CreateShaderResourceView(_fieldTexture);

        _sampler = _device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Wrap,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            ComparisonFunc = ComparisonFunction.Never,
            MaxLOD = 0f,
        });

        var blendDesc = new BlendDescription { AlphaToCoverageEnable = false, IndependentBlendEnable = false };
        blendDesc.RenderTarget[0] = new RenderTargetBlendDescription
        {
            BlendEnable = true,
            SourceBlend = Blend.One, DestinationBlend = Blend.InverseSourceAlpha,
            BlendOperation = BlendOperation.Add,
            SourceBlendAlpha = Blend.One, DestinationBlendAlpha = Blend.InverseSourceAlpha,
            BlendOperationAlpha = BlendOperation.Add,
            RenderTargetWriteMask = ColorWriteEnable.All,
        };
        _blend = _device.CreateBlendState(blendDesc);

        _raster = _device.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid, CullMode = CullMode.None, DepthClipEnable = false,
        });
    }

    /// <summary>
    /// Compiles a deliberately broken variant: the field is taken from the nearest vertical
    /// edge alone, which is what the shader did before the corner blend was added.
    /// </summary>
    private ID3D11PixelShader CompileWithoutCornerBlend(string source)
    {
        const string blended = "float2 field = lerp(fieldH, fieldV, blend);";
        Assert.Contains(blended, source);

        var naive = source.Replace(blended, "float2 field = fieldV;");

        Compiler.Compile(naive, [], null!, "PSMain", "GlowNaive.hlsl", "ps_5_0",
            ShaderFlags.OptimizationLevel3, EffectFlags.None, out var blob, out var errors).CheckError();

        using (blob)
        {
            errors?.Dispose();
            return _device.CreatePixelShader(blob);
        }
    }

    /// <summary>Renders one frame and returns the alpha channel, row-major.</summary>
    private unsafe byte[] RenderAlpha(in LightingFrame frame, ID3D11PixelShader? pixelShader = null)
    {
        var constants = _constantsFrom.Invoke(null, [frame, Width, Height])!;
        var mappedConstants = _context.Map(_constantBuffer, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        Marshal.StructureToPtr(constants, mappedConstants.DataPointer, false);
        _context.Unmap(_constantBuffer, 0);

        var mappedField = _context.Map(_fieldTexture, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        var texels = (ushort*)mappedField.DataPointer;
        for (var i = 0; i < PerimeterField.SampleCount; i++)
        {
            var d = frame.Field is null ? 0f : frame.Field.Displacement[i];
            var h = frame.Field is null ? 0f : frame.Field.Highlight[i];
            texels[i * 2] = BitConverter.HalfToUInt16Bits((Half)d);
            texels[i * 2 + 1] = BitConverter.HalfToUInt16Bits((Half)h);
        }
        _context.Unmap(_fieldTexture, 0);

        _context.OMSetRenderTargets(_rtv);
        _context.RSSetViewport(new Viewport(0, 0, Width, Height, 0f, 1f));
        _context.RSSetState(_raster);
        _context.ClearRenderTargetView(_rtv, new Color4(0f, 0f, 0f, 0f));
        _context.IASetInputLayout(_layout);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetVertexBuffer(0, _vertexBuffer, 8, 0);
        _context.VSSetShader(_vs);
        _context.PSSetShader(pixelShader ?? _ps);
        _context.PSSetConstantBuffer(0, _constantBuffer);
        _context.PSSetShaderResource(0, _fieldView);
        _context.PSSetSampler(0, _sampler);
        _context.OMSetBlendState(_blend);
        _context.Draw(6, 0);

        _context.CopyResource(_staging, _target);

        var mapped = _context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        var alpha = new byte[Width * Height];
        for (var y = 0; y < Height; y++)
        {
            var row = (byte*)mapped.DataPointer + y * (int)mapped.RowPitch;
            for (var x = 0; x < Width; x++) alpha[y * Width + x] = row[x * 4 + 3];
        }
        _context.Unmap(_staging, 0);

        return alpha;
    }

    /// <summary>
    /// The largest change in alpha between any two neighbouring pixels. A smooth glow has a
    /// small number here everywhere; any hard edge in the rendered result shows up as a spike.
    /// </summary>
    private static int LargestNeighbourJump(byte[] alpha)
    {
        var worst = 0;
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var here = alpha[y * Width + x];
            if (x + 1 < Width) worst = Math.Max(worst, Math.Abs(here - alpha[y * Width + x + 1]));
            if (y + 1 < Height) worst = Math.Max(worst, Math.Abs(here - alpha[(y + 1) * Width + x]));
        }
        return worst;
    }

    private static LightingFrame Frame(PerimeterField? field, float displacement, float highlight)
        => LightingFrame.Neutral with
        {
            Glow = 0.75f,
            Thickness = 0.4f,
            Intensity = 1f,
            Field = field,
            FieldDisplacement = displacement,
            FieldHighlight = highlight,
            AmbientWeight = 0.5f,
            CoreWeight = 0.5f,

            // Low disables dithering, which would otherwise put a least-significant bit of
            // noise on every pixel and blunt the measurement below.
            Quality = QualityLevel.Low,
        };

    private static PerimeterField DeformedField()
    {
        var field = new PerimeterField();
        var audio = new AudioSignal
        {
            Level = 0.85f, Bass = 0.9f, Mid = 0.8f, Treble = 0.7f, Sparkle = 0.7f,
            SectionEnergy = 0.8f, PhraseEnergy = 0.6f, SpectralCentroid = 0.4f, HasSignal = true,
        };

        for (var i = 0; i < 180; i++) field.Update(audio, StyleProfile.Spike, 1.5f, 1f / 60f);

        // Land a transient too, so an impact is in flight while the picture is taken.
        var hit = audio with { TransientSequence = 1, TransientStrength = 1f, PhraseEnergy = 0.95f };
        for (var i = 0; i < 5; i++) field.Update(hit, StyleProfile.Spike, 1.5f, 1f / 60f);

        return field;
    }

    [Fact]
    public void TheCornerBlendRemovesADiscontinuityThatIsOtherwiseThere()
    {
        // The regression this exists for. The arc parameter switches branch across each corner
        // diagonal, so a field indexed by it jumps there unless the shader blends the two
        // candidate positions through the corner. The failure was a crease along all four
        // diagonals - plainly visible, and invisible to every other test in this suite.
        //
        // Asserted by comparison rather than against a fixed number, because how steeply alpha
        // may legitimately change between neighbouring pixels depends on the band depth, the
        // falloff exponent and the render size. Against the naive shader, on identical input,
        // only the crease differs.
        var frame = Frame(DeformedField(), PerimeterField.MaxDisplacement, 1f);

        var blended = LargestNeighbourJump(RenderAlpha(frame));
        var naive = LargestNeighbourJump(RenderAlpha(frame, _psWithoutCornerBlend));

        Assert.True(naive > blended,
            $"the naive shader was no worse ({naive}/255) than the blended one ({blended}/255), " +
            "so this test is no longer measuring what it was written to measure");

        Assert.True(blended < naive * 0.7f,
            $"the corner blend is not removing the discontinuity: {blended}/255 between " +
            $"neighbouring pixels against {naive}/255 without it");
    }

    [Fact]
    public void ADeformedGlowIsNoSteeperThanItsOwnFalloffExplains()
    {
        // A displaced band is legitimately steeper where it is thinner, so the bound here is
        // derived rather than guessed: at its thinnest the band is (1 - MaxDisplacement) of its
        // nominal depth, and alpha crosses the full range over that depth.
        var alpha = RenderAlpha(Frame(DeformedField(), PerimeterField.MaxDisplacement, 1f));
        var jump = LargestNeighbourJump(alpha);

        var nominalDepth = LightingFrame.ThicknessToPixels(0.4f, Math.Min(Width, Height));
        var thinnestDepth = nominalDepth * (1f - PerimeterField.MaxDisplacement);

        // Twice the mean slope over the thinnest band, which allows for the falloff being
        // steeper at the edge than in the middle without allowing for a step.
        var bound = (int)(2f * 255f / thinnestDepth) + 4;

        Assert.True(jump <= bound,
            $"alpha jumps {jump}/255 between neighbouring pixels, above the {bound}/255 the " +
            "thinnest the band can get would account for");
    }

    [Fact]
    public void TheGlowStaysOnThePerimeterAndLeavesTheCentreAlone()
    {
        var alpha = RenderAlpha(Frame(DeformedField(), PerimeterField.MaxDisplacement, 1f));

        // Nothing at all in the middle half of the screen, however hard the field is driven.
        for (var y = Height / 4; y < Height * 3 / 4; y++)
        for (var x = Width / 4; x < Width * 3 / 4; x++)
            Assert.Equal(0, alpha[y * Width + x]);

        // And the very edge is lit all the way round.
        for (var x = 0; x < Width; x++)
        {
            Assert.True(alpha[x] > 0, $"the top edge is dark at x={x}");
            Assert.True(alpha[(Height - 1) * Width + x] > 0, $"the bottom edge is dark at x={x}");
        }

        for (var y = 0; y < Height; y++)
        {
            Assert.True(alpha[y * Width] > 0, $"the left edge is dark at y={y}");
            Assert.True(alpha[y * Width + Width - 1] > 0, $"the right edge is dark at y={y}");
        }
    }

    [Fact]
    public void DisplacementActuallyChangesTheDepthOfTheBand()
    {
        var field = DeformedField();

        var flat = DepthProfile(RenderAlpha(Frame(field, 0f, 0f)));
        var deformed = DepthProfile(RenderAlpha(Frame(field, PerimeterField.MaxDisplacement, 0f)));

        // With displacement disabled the band is the same depth all along the top edge.
        Assert.True(flat.Max - flat.Min <= 1,
            $"the band is uneven with displacement switched off ({flat.Min}..{flat.Max})");

        // With it enabled it is not.
        Assert.True(deformed.Max - deformed.Min >= 8,
            $"displacement barely changed the band depth ({deformed.Min}..{deformed.Max})");
    }

    /// <summary>How deep the lit band reaches at each column along the top edge.</summary>
    private static (int Min, int Max) DepthProfile(byte[] alpha)
    {
        var min = int.MaxValue;
        var max = 0;

        // Skipping the corners, where depth is legitimately shaped by both edges at once.
        for (var x = Width / 5; x < Width * 4 / 5; x++)
        {
            var depth = 0;
            while (depth < Height / 2 && alpha[depth * Width + x] > 0) depth++;

            min = Math.Min(min, depth);
            max = Math.Max(max, depth);
        }

        return (min, max);
    }

    public void Dispose()
    {
        _raster.Dispose();
        _blend.Dispose();
        _sampler.Dispose();
        _fieldView.Dispose();
        _fieldTexture.Dispose();
        _staging.Dispose();
        _rtv.Dispose();
        _target.Dispose();
        _constantBuffer.Dispose();
        _vertexBuffer.Dispose();
        _layout.Dispose();
        _psWithoutCornerBlend.Dispose();
        _ps.Dispose();
        _vs.Dispose();
        _context.Dispose();
        _device.Dispose();
    }
}
