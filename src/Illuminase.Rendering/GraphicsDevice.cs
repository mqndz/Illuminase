using System.Reflection;
using System.Runtime.InteropServices;
using Illuminase.Core;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;

namespace Illuminase.Rendering;

/// <summary>
/// The Direct3D 11 device, DirectComposition device and compiled shader pipeline, shared by
/// every surface Illuminase draws (all display overlays plus the settings preview).
///
/// One device for everything, deliberately: creating a device per monitor would triple
/// driver memory and make the settings preview inconsistent with the real output. The
/// trade-off is that all rendering must happen on the thread that constructed this object,
/// because an ID3D11DeviceContext is not thread-safe and IDCompositionDevice::Commit must
/// be called from its creating thread.
/// </summary>
public sealed class GraphicsDevice : IDisposable
{
    private const string GlowShaderResourceName = "Illuminase.Rendering.Shaders.Glow.hlsl";

    private bool _disposed;

    internal ID3D11Device Device { get; }
    internal ID3D11DeviceContext Context { get; }
    internal IDXGIFactory2 DxgiFactory { get; }
    internal IDCompositionDevice Composition { get; }

    internal ID3D11VertexShader VertexShader { get; }
    internal ID3D11PixelShader PixelShader { get; }
    internal ID3D11InputLayout InputLayout { get; }
    internal ID3D11RasterizerState RasterizerState { get; }
    internal ID3D11BlendState PremultipliedBlend { get; }
    internal ID3D11Buffer ConstantBuffer { get; }

    /// <summary>
    /// The perimeter field, as a one-dimensional texture the pixel shader samples by arc
    /// position: red is displacement, green is the transient highlight.
    ///
    /// A texture rather than an array in the constant buffer, for two reasons. The sampler
    /// interpolates between adjacent samples in hardware, which is free and is what turns 256
    /// discrete points into a continuous curve; and a texture fetch avoids the dynamically
    /// indexed constant-buffer reads that the array version would need per pixel.
    /// </summary>
    internal ID3D11Texture2D FieldTexture { get; }

    internal ID3D11ShaderResourceView FieldView { get; }

    /// <summary>Linear filtering, wrapping in U so the field closes on itself at the corner.</summary>
    internal ID3D11SamplerState FieldSampler { get; }

    /// <summary>True when the device fell back to the WARP software rasteriser.</summary>
    public bool IsSoftwareRenderer { get; }

    /// <summary>Feature level actually obtained, for the About page and the log.</summary>
    public string FeatureLevelName { get; }

    /// <summary>Adapter description, for the About page and the log.</summary>
    public string AdapterName { get; }

    public GraphicsDevice(bool preferHardware = true)
    {
        // BgraSupport is required for a B8G8R8A8 composition swapchain.
        // Singlethreaded removes the driver's internal locking, which is correct here
        // because all rendering is confined to one thread by design.
        const DeviceCreationFlags flags =
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.Singlethreaded;

        FeatureLevel[] levels =
        [
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0,
            FeatureLevel.Level_10_1,
            FeatureLevel.Level_10_0,
        ];

        ID3D11Device? device = null;
        ID3D11DeviceContext? context = null;
        var software = false;
        FeatureLevel obtained = default;

        if (preferHardware)
        {
            var hr = D3D11.D3D11CreateDevice(
                IntPtr.Zero, DriverType.Hardware, flags, levels,
                out var hwDevice, out obtained, out var hwContext);

            if (hr.Success)
            {
                device = hwDevice;
                context = hwContext;
            }
            else
            {
                Log.Warn($"Hardware D3D11 device creation failed ({hr.Description.Trim()}); trying WARP.");
            }
        }

        if (device is null || context is null)
        {
            // WARP is genuinely slower but keeps the application usable on a broken or
            // blacklisted driver, which beats refusing to start.
            var hr = D3D11.D3D11CreateDevice(
                IntPtr.Zero, DriverType.Warp, flags, levels,
                out var warpDevice, out obtained, out var warpContext);

            if (hr.Failure)
                throw new InvalidOperationException(
                    $"Could not create a Direct3D 11 device on hardware or WARP: {hr.Description}");

            device = warpDevice;
            context = warpContext;
            software = true;
        }

        Device = device;
        Context = context;
        IsSoftwareRenderer = software;
        FeatureLevelName = obtained.ToString();

        using var dxgiDevice = Device.QueryInterface<IDXGIDevice1>();

        // One queued frame. The default of 3 adds up to two extra frames of latency between
        // a beat being detected and the light responding to it, which is plainly visible.
        dxgiDevice.MaximumFrameLatency = 1;

        using (var adapter = dxgiDevice.GetAdapter())
        {
            AdapterName = adapter.Description.Description.Trim();
        }

        DxgiFactory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);

        var hrComp = DComp.DCompositionCreateDevice(dxgiDevice, out IDCompositionDevice? composition);
        if (hrComp.Failure || composition is null)
            throw new InvalidOperationException(
                $"DCompositionCreateDevice failed: {hrComp.Description}");

        Composition = composition;

        (VertexShader, PixelShader, InputLayout) = CompileShaderPair(GlowShaderResourceName, "Glow.hlsl");

        RasterizerState = Device.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,        // the perimeter quads are 2D, winding is irrelevant
            FrontCounterClockwise = false,
            DepthClipEnable = false,
            ScissorEnable = false,
            MultisampleEnable = false,
            AntialiasedLineEnable = false,
        });

        // Standard "source-over" for premultiplied alpha: dst = src + dst * (1 - srcAlpha).
        //
        // Needed even though the four perimeter quads never overlap each other. Without
        // blending the shader replaces the alpha channel wherever it draws, which punches
        // translucent holes through the opaque background the settings preview clears to,
        // and those holes then show whatever pixels happened to be underneath the airspace
        // of the host window. Blending against the transparent clear the overlay uses gives
        // an identical result, so one state serves both.
        var blendDesc = new BlendDescription
        {
            AlphaToCoverageEnable = false,
            IndependentBlendEnable = false,
        };

        blendDesc.RenderTarget[0] = new RenderTargetBlendDescription
        {
            BlendEnable = true,
            SourceBlend = Blend.One,
            DestinationBlend = Blend.InverseSourceAlpha,
            BlendOperation = BlendOperation.Add,
            SourceBlendAlpha = Blend.One,
            DestinationBlendAlpha = Blend.InverseSourceAlpha,
            BlendOperationAlpha = BlendOperation.Add,
            RenderTargetWriteMask = ColorWriteEnable.All,
        };

        PremultipliedBlend = Device.CreateBlendState(blendDesc);

        ConstantBuffer = CreateConstantBuffer<GlowConstants>();

        (FieldTexture, FieldView, FieldSampler) = CreateFieldResources();

        Log.Info($"Graphics device ready: {AdapterName}, {FeatureLevelName}" +
                 (software ? " (WARP software rasteriser)" : string.Empty));
    }

    /// <summary>
    /// Creates the 256x1 field texture, its view and its sampler.
    ///
    /// R16G16_Float rather than a full float pair: displacement and highlight are both small
    /// bounded numbers where half precision is finer than the eye can distinguish, and it
    /// halves what has to be written every frame.
    /// </summary>
    private (ID3D11Texture2D, ID3D11ShaderResourceView, ID3D11SamplerState) CreateFieldResources()
    {
        var desc = new Texture2DDescription
        {
            Width = PerimeterField.SampleCount,
            Height = 1,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R16G16_Float,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.None,
        };

        var texture = Device.CreateTexture2D(desc);
        var view = Device.CreateShaderResourceView(texture);

        var sampler = Device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,

            // Wrapping in U is what makes the field seamless: sample 255 blends into sample 0
            // across the top-left corner exactly as any other pair of neighbours does.
            AddressU = TextureAddressMode.Wrap,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            ComparisonFunc = ComparisonFunction.Never,
            MinLOD = 0f,
            MaxLOD = 0f,
        });

        return (texture, view, sampler);
    }

    private ID3D11Buffer CreateConstantBuffer<T>() where T : unmanaged
    {
        var cbDesc = new BufferDescription
        {
            ByteWidth = (uint)Marshal.SizeOf<T>(),
            BindFlags = BindFlags.ConstantBuffer,
            Usage = ResourceUsage.Dynamic,
            CPUAccessFlags = CpuAccessFlags.Write,
        };
        return Device.CreateBuffer(in cbDesc, (SubresourceData?)null);
    }

    /// <summary>
    /// Compiles one embedded HLSL file's VSMain/PSMain pair at runtime.
    ///
    /// Runtime compilation rather than a pre-built .cso because there is no Windows SDK -
    /// and therefore no fxc.exe - on the build machine. The cost is a few milliseconds once
    /// at startup, and the benefit is that the shader stays readable HLSL in the repository
    /// instead of a committed binary. Glow.hlsl uses the
    /// "a single float2 POSITION in NDC, everything else evaluated per-pixel" convention.
    /// </summary>
    private (ID3D11VertexShader, ID3D11PixelShader, ID3D11InputLayout) CompileShaderPair(
        string resourceName, string debugName)
    {
        var source = ReadEmbeddedShader(resourceName);

        const ShaderFlags shaderFlags =
#if DEBUG
            ShaderFlags.Debug | ShaderFlags.SkipOptimization;
#else
            ShaderFlags.OptimizationLevel3;
#endif

        var vsResult = Compiler.Compile(
            source, [], null!, "VSMain", debugName, "vs_5_0", shaderFlags,
            EffectFlags.None, out var vsBlob, out var vsError);

        if (vsResult.Failure || vsBlob is null)
            throw new InvalidOperationException(
                $"Vertex shader compilation failed ({debugName}): {vsError?.AsString() ?? vsResult.Description}");

        var psResult = Compiler.Compile(
            source, [], null!, "PSMain", debugName, "ps_5_0", shaderFlags,
            EffectFlags.None, out var psBlob, out var psError);

        if (psResult.Failure || psBlob is null)
            throw new InvalidOperationException(
                $"Pixel shader compilation failed ({debugName}): {psError?.AsString() ?? psResult.Description}");

        using (vsBlob)
        using (psBlob)
        {
            var vs = Device.CreateVertexShader(vsBlob);
            var ps = Device.CreatePixelShader(psBlob);

            // A single float2 position in normalised device coordinates. The pixel shader
            // reads its screen position from SV_Position, so nothing else needs to travel
            // through the vertex stage.
            InputElementDescription[] elements =
            [
                new("POSITION", 0, Format.R32G32_Float, 0, 0),
            ];

            var layout = Device.CreateInputLayout(elements, vsBlob);
            return (vs, ps, layout);
        }
    }

    private static string ReadEmbeddedShader(string resourceName)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Embedded shader '{resourceName}' is missing. Available resources: " +
                string.Join(", ", assembly.GetManifestResourceNames()));

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Publishes every pending visual-tree change to the compositor. Called once per frame
    /// after all surfaces have presented, not once per surface, so a multi-monitor update
    /// lands as a single atomic composition.
    /// </summary>
    public void Commit()
    {
        try
        {
            Composition.Commit();
        }
        catch (Exception ex)
        {
            Log.Warn("DirectComposition Commit failed.", ex);
        }
    }

    /// <summary>
    /// Detects a lost device (driver reset, GPU hang, external adapter unplugged). The
    /// caller recreates everything rather than trying to recover in place.
    /// </summary>
    public bool IsDeviceLost()
    {
        var reason = Device.DeviceRemovedReason;
        if (reason.Success) return false;

        Log.Error($"Direct3D device removed: {reason.Description.Trim()}");
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        FieldSampler?.Dispose();
        FieldView?.Dispose();
        FieldTexture?.Dispose();
        ConstantBuffer?.Dispose();
        PremultipliedBlend?.Dispose();
        RasterizerState?.Dispose();
        InputLayout?.Dispose();
        PixelShader?.Dispose();
        VertexShader?.Dispose();
        Composition?.Dispose();
        DxgiFactory?.Dispose();
        Context?.Dispose();
        Device?.Dispose();
    }
}
