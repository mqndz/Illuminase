using System.Runtime.InteropServices;
using Illuminase.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Illuminase.Rendering;

/// <summary>
/// One renderable glow surface, bound to a window handle.
///
/// Used both for a full-display overlay and for the live preview inside the settings
/// window. That reuse is the point: there is exactly one implementation of the glow, so the
/// preview cannot drift from what the overlay actually shows.
///
/// Owns a DirectComposition target, visual and composition swapchain. All methods must be
/// called on the thread that owns the <see cref="GraphicsDevice"/>.
/// </summary>
public sealed class GlowSurface : IDisposable
{
    // Four quads (top, right, bottom, left) that tile the perimeter band without
    // overlapping, six vertices each. This is why fill cost scales with the band area and
    // not the screen area - the middle of the screen is never rasterised.
    private const int VertexCount = 24;
    private const int VertexStride = 8;   // float2

    private readonly GraphicsDevice _gfx;
    private readonly nint _hwnd;

    /// <summary>Reused so that dragging the thickness slider does not allocate per frame.</summary>
    private readonly float[] _vertexScratch = new float[VertexCount * 2];

    private IDXGISwapChain1? _swapChain;
    private IDXGISwapChain2? _swapChain2;
    private ID3D11RenderTargetView? _renderTarget;
    private IDCompositionTarget? _compTarget;
    private IDCompositionVisual? _visual;
    private ID3D11Buffer? _vertexBuffer;

    private int _width;
    private int _height;
    private int _geometryBandPx = -1;

    /// <summary>
    /// True once the field texture has been filled with zeroes, so a surface that is drawing
    /// no field at all does not re-upload 1 KB of nothing on every frame.
    /// </summary>
    private bool _fieldCleared;
    private bool _disposed;
    private Color4 _clearColor = new(0f, 0f, 0f, 0f);

    public int Width => _width;
    public int Height => _height;

    /// <summary>
    /// A waitable handle that becomes signalled when the swapchain is ready for the next
    /// frame. Waiting on this is what paces rendering to the display refresh without a
    /// timer and without spinning.
    /// </summary>
    public nint FrameLatencyWaitableObject { get; private set; }

    private GlowSurface(GraphicsDevice gfx, nint hwnd)
    {
        _gfx = gfx;
        _hwnd = hwnd;
    }

    /// <summary>
    /// Creates a surface for a window, or null if the GPU resources could not be created.
    /// Null rather than an exception: a monitor disconnecting mid-creation is routine.
    ///
    /// <paramref name="opaqueBackground"/> makes the surface clear to a solid dark panel
    /// colour instead of transparent. The display overlay must stay transparent so the
    /// desktop shows through, but the settings preview must not: an HwndHost child window is
    /// an airspace hole that WPF cannot paint behind, so a transparent preview would reveal
    /// whatever pixels happened to be in the framebuffer underneath it.
    /// </summary>
    public static GlowSurface? Create(
        GraphicsDevice gfx, nint hwnd, int width, int height, bool topmost, bool opaqueBackground = false)
    {
        var surface = new GlowSurface(gfx, hwnd);
        try
        {
            if (opaqueBackground)
            {
                // Matches the panel colour used around the preview, so the surface reads as
                // a switched-off display rather than a hole in the UI.
                surface._clearColor = new Color4(0.031f, 0.031f, 0.043f, 1f);
            }

            surface.Initialise(width, height, topmost);
            return surface;
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to create a glow surface for hwnd {hwnd}.", ex);
            surface.Dispose();
            return null;
        }
    }

    private void Initialise(int width, int height, bool topmost)
    {
        _width = Math.Max(width, 1);
        _height = Math.Max(height, 1);

        var desc = new SwapChainDescription1
        {
            Width = (uint)_width,
            Height = (uint)_height,
            Format = Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,

            // Composition swapchains must use Stretch scaling and a flip model.
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,

            // Premultiplied is what DirectComposition and DWM expect. With Straight or
            // Ignore the glow composites as an opaque black rectangle.
            AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied,

            Flags = SwapChainFlags.FrameLatencyWaitableObject,
        };

        _swapChain = _gfx.DxgiFactory.CreateSwapChainForComposition(_gfx.Device, desc, null);

        _swapChain2 = _swapChain.QueryInterfaceOrNull<IDXGISwapChain2>();
        if (_swapChain2 is not null)
        {
            _swapChain2.MaximumFrameLatency = 1;
            FrameLatencyWaitableObject = _swapChain2.FrameLatencyWaitableObject;
        }
        else
        {
            // Pre-Windows-8.1 or an unusual driver. The render loop falls back to a timed
            // wait, which is slightly less precise but functionally identical.
            Log.Warn("IDXGISwapChain2 unavailable; frame pacing will use a timer instead.");
        }

        CreateRenderTarget();

        var hr = _gfx.Composition.CreateTargetForHwnd(_hwnd, topmost, out var target);
        if (hr.Failure || target is null)
            throw new InvalidOperationException($"CreateTargetForHwnd failed: {hr.Description}");

        _compTarget = target;
        _visual = _gfx.Composition.CreateVisual();
        _visual.SetContent(_swapChain);
        _compTarget.SetRoot(_visual);
        _gfx.Composition.Commit();
    }

    private void CreateRenderTarget()
    {
        using var backBuffer = _swapChain!.GetBuffer<ID3D11Texture2D>(0);
        _renderTarget = _gfx.Device.CreateRenderTargetView(backBuffer, null);
    }

    /// <summary>
    /// Resizes the swapchain after a resolution or DPI change. Returns false if the resize
    /// failed, which the caller treats as "rebuild this surface from scratch".
    /// </summary>
    public bool Resize(int width, int height)
    {
        if (_disposed || _swapChain is null) return false;
        if (width == _width && height == _height) return true;

        try
        {
            _renderTarget?.Dispose();
            _renderTarget = null;

            _width = Math.Max(width, 1);
            _height = Math.Max(height, 1);

            _swapChain.ResizeBuffers(
                2, (uint)_width, (uint)_height, Format.B8G8R8A8_UNorm,
                SwapChainFlags.FrameLatencyWaitableObject);

            CreateRenderTarget();

            // Geometry is expressed in normalised device coordinates derived from the pixel
            // size, so it has to be rebuilt whenever the size changes.
            _geometryBandPx = -1;
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Swapchain resize to {width}x{height} failed.", ex);
            return false;
        }
    }

    /// <summary>
    /// Draws one frame and presents it.
    ///
    /// <paramref name="syncInterval"/> is 1 for vsync-locked (the normal 60 Hz case) and 2
    /// to halve the rate on battery. Returns false when the device was lost, so the caller
    /// can rebuild.
    /// </summary>
    public bool Render(in LightingFrame frame, int syncInterval)
    {
        if (_disposed || _swapChain is null || _renderTarget is null) return true;

        try
        {
            var constants = GlowConstants.From(frame, _width, _height);
            var thicknessPx = (int)constants.Thickness;

            // The quads have to be tall enough for the deepest displacement the field can
            // ever ask for, because a pixel with no geometry under it cannot be shaded however
            // much the shader would like to light it. The band is therefore built against the
            // hard maximum rather than against the current displacement, so a peak does not
            // trigger a geometry rebuild in the middle of the moment it is drawing.
            //
            // Nothing is paid for this when no field is active, and even with one the extra
            // area is transparent wherever the displacement is small.
            var bandPx = constants.DisplacementScale > 0f
                ? (int)MathF.Ceiling(thicknessPx * (1f + PerimeterField.MaxDisplacement))
                : thicknessPx;

            EnsureGeometry(bandPx);
            UploadConstants(in constants);
            UploadField(frame.Field);

            var ctx = _gfx.Context;

            ctx.OMSetRenderTargets(_renderTarget, null);
            ctx.RSSetViewport(new Viewport(0, 0, _width, _height, 0f, 1f));
            ctx.RSSetState(_gfx.RasterizerState);

            // Everything the shader does not cover keeps the clear value. For the overlay
            // that is fully transparent - the untouched centre of the display. For the
            // preview it is an opaque panel colour; see Create.
            ctx.ClearRenderTargetView(_renderTarget, _clearColor);

            ctx.IASetInputLayout(_gfx.InputLayout);
            ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            ctx.IASetVertexBuffer(0, _vertexBuffer!, VertexStride, 0);

            ctx.VSSetShader(_gfx.VertexShader);
            ctx.PSSetShader(_gfx.PixelShader);
            ctx.PSSetConstantBuffer(0, _gfx.ConstantBuffer);
            ctx.PSSetShaderResource(0, _gfx.FieldView);
            ctx.PSSetSampler(0, _gfx.FieldSampler);

            // Premultiplied source-over. See GraphicsDevice.PremultipliedBlend for why this
            // is required even though the perimeter quads never overlap each other.
            ctx.OMSetBlendState(_gfx.PremultipliedBlend);

            ctx.Draw(VertexCount, 0);

            var result = _swapChain.Present((uint)syncInterval, PresentFlags.None);

            if (result.Failure)
            {
                if (result.Code == unchecked((int)0x887A0005) ||   // DXGI_ERROR_DEVICE_REMOVED
                    result.Code == unchecked((int)0x887A0007))     // DXGI_ERROR_DEVICE_RESET
                {
                    Log.Error($"Present reported device loss: {result.Description.Trim()}");
                    return false;
                }

                Log.Warn($"Present failed: {result.Description.Trim()}");
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Glow surface render failed.", ex);
            return false;
        }
    }

    /// <summary>
    /// Rebuilds the four perimeter quads, but only when the band depth or the surface size
    /// has actually changed. Dragging the thickness slider therefore costs one small buffer
    /// upload per distinct pixel value, not one per frame.
    ///
    /// The depth passed in already includes any headroom the perimeter field needs; see the
    /// comment in Render.
    /// </summary>
    private void EnsureGeometry(int bandPx)
    {
        if (_vertexBuffer is not null && bandPx == _geometryBandPx) return;

        // Clamp so the band can never overlap itself in the middle of a small surface,
        // which would double-shade the centre of the settings preview.
        var t = Math.Clamp(bandPx, 1, Math.Max(1, Math.Min(_width, _height) / 2));

        var verts = _vertexScratch;
        var i = 0;

        // Pixel space to normalised device coordinates: x maps 0..W to -1..1, y maps 0..H
        // to 1..-1 (the Y axis is flipped in NDC).
        AppendQuad(verts, ref i, 0, 0, _width, t, _width, _height);                       // top
        AppendQuad(verts, ref i, 0, _height - t, _width, _height, _width, _height);       // bottom
        AppendQuad(verts, ref i, 0, t, t, _height - t, _width, _height);                  // left
        AppendQuad(verts, ref i, _width - t, t, _width, _height - t, _width, _height);    // right

        _vertexBuffer?.Dispose();
        _vertexBuffer = _gfx.Device.CreateBuffer(
            verts,
            BindFlags.VertexBuffer,
            ResourceUsage.Immutable,
            CpuAccessFlags.None,
            ResourceOptionFlags.None,
            (uint)(VertexCount * VertexStride),
            0);

        _geometryBandPx = bandPx;
    }

    /// <summary>
    /// Writes one axis-aligned quad as two triangles, converting pixel coordinates to
    /// normalised device coordinates on the way.
    /// </summary>
    private static void AppendQuad(
        float[] verts, ref int i,
        float x0, float y0, float x1, float y1,
        int surfaceWidth, int surfaceHeight)
    {
        var l = x0 / surfaceWidth * 2f - 1f;
        var r = x1 / surfaceWidth * 2f - 1f;
        var t = 1f - y0 / surfaceHeight * 2f;
        var b = 1f - y1 / surfaceHeight * 2f;

        verts[i++] = l; verts[i++] = t;
        verts[i++] = r; verts[i++] = t;
        verts[i++] = l; verts[i++] = b;

        verts[i++] = r; verts[i++] = t;
        verts[i++] = r; verts[i++] = b;
        verts[i++] = l; verts[i++] = b;
    }

    private unsafe void UploadConstants(in GlowConstants constants)
    {
        var mapped = _gfx.Context.Map(_gfx.ConstantBuffer, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        try
        {
            // A direct unmanaged store rather than Marshal.StructureToPtr. The struct is
            // blittable, so the reflective marshaller has nothing to do that a copy does not,
            // and this runs once per surface per frame.
            *(GlowConstants*)mapped.DataPointer = constants;
        }
        finally
        {
            _gfx.Context.Unmap(_gfx.ConstantBuffer, 0);
        }
    }

    /// <summary>
    /// Writes the perimeter field into its texture as packed half floats.
    ///
    /// A null field means "no deformation", which is written as zeroes once and then left
    /// alone - a static glow should not be paying for a map and a kilobyte of writes on
    /// every frame it happens to be redrawn for some other reason.
    /// </summary>
    private unsafe void UploadField(PerimeterField? field)
    {
        if (field is null && _fieldCleared) return;

        var mapped = _gfx.Context.Map(
            _gfx.FieldTexture, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var dst = (ushort*)mapped.DataPointer;

            if (field is null)
            {
                for (var i = 0; i < PerimeterField.SampleCount * 2; i++) dst[i] = 0;
                _fieldCleared = true;
                return;
            }

            var displacement = field.Displacement;
            var highlight = field.Highlight;

            for (var i = 0; i < PerimeterField.SampleCount; i++)
            {
                dst[i * 2] = BitConverter.HalfToUInt16Bits((Half)displacement[i]);
                dst[i * 2 + 1] = BitConverter.HalfToUInt16Bits((Half)highlight[i]);
            }

            _fieldCleared = false;
        }
        finally
        {
            _gfx.Context.Unmap(_gfx.FieldTexture, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _vertexBuffer?.Dispose();
        _renderTarget?.Dispose();
        _visual?.Dispose();
        _compTarget?.Dispose();
        _swapChain2?.Dispose();
        _swapChain?.Dispose();

        FrameLatencyWaitableObject = nint.Zero;
    }
}
