using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using Avalonia.OpenGL.Egl;
using Avalonia.Platform;
using Avalonia.Reactive;
using Avalonia.Rendering.Composition;
using Avalonia.Win32.DirectX;
using Avalonia.Win32.Interop;
using MicroCom.Runtime;

namespace Avalonia.Win32.WinRT.Composition;

internal class WinUiCompositedWindow : ISwapchainVisualHost, IDisposable
{
    public EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo WindowInfo { get; }
    private readonly WinUiCompositionShared _shared;
    private readonly ICompositionRoundedRectangleGeometry? _compositionRoundedRectangleGeometry;
    private readonly IVisual? _micaLight;
    private readonly IVisual? _micaDark;
    private readonly IVisual _blur;
    private readonly IVisual _visual;
    private PixelSize _size;
    private BlurEffect? _appliedBlurEffect;
    private readonly ICompositionSurfaceBrush _surfaceBrush;
    private readonly ICompositionTarget _target;
    private ICompositionSurface? _swapchainSurface;

    private const float BackdropClipInset = 2;
    private ICompositionRoundedRectangleGeometry? _customCornerGeometry;
    private ICompositionRoundedRectangleGeometry? _customBackdropCornerGeometry;
    private PixelSize _customCornerSize;
    private float _customCornerRadius = float.NaN;
    private bool _isCustomDisposed;

    private static bool TryGetCornerRadius(
        EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo windowInfo,
        out double radius)
    {
        if (windowInfo is IWindowCompositionFeature feature)
            return feature.TryGetEffectiveCornerRadius(out radius);

        radius = 0;
        return false;
    }

    internal void UpdateCustomComposition(PixelSize size, double scaling)
    {
        // BeginDraw holds the shared lock until the drawing session ends. Content can lag
        // behind HWND resize, so its scene size must never drive the outer window clip.
        if (!TryGetCornerRadius(WindowInfo, out var logicalRadius))
            return;

        var radius = Math.Clamp((float)(logicalRadius * scaling), 0, Math.Min(size.Width, size.Height) / 2f);
        SynchronizeCustomCornerClip();

        if (WindowInfo is WindowImpl window)
            window.UpdateCustomComposition(_shared.Compositor.GetNativeIntPtr(), scaling, radius);
    }

    internal bool SynchronizeCustomCornerClip()
    {
        // Both callers hold SyncRoot. WindowInfo.Size reads GetClientRect directly;
        // no cached layout size or asynchronous render-scene size participates here.
        if (_isCustomDisposed || !TryGetCornerRadius(WindowInfo, out var logicalRadius)) return false;
        var size = WindowInfo.Size;
        var radius = Math.Clamp((float)(logicalRadius * WindowInfo.Scaling), 0, Math.Min(size.Width, size.Height) / 2f);
        return UpdateCustomCornerClip(size, radius);
    }

    private bool UpdateCustomCornerClip(PixelSize size, float radius)
    {
        var shouldCreate = _customCornerGeometry is null;
        var hasSizeChanged = _customCornerSize != size;
        var hasRadiusChanged = float.IsNaN(_customCornerRadius) || Math.Abs(_customCornerRadius - radius) > float.Epsilon;

        if (!shouldCreate && !hasSizeChanged && !hasRadiusChanged) return false;

        if (shouldCreate)
        {
            // Keep the rendered content on the requested outer boundary. The backdrop uses
            // a separate, slightly inset clip so its bright edge sampling cannot appear as
            // a second border outside the Avalonia-rendered border.
            _customCornerGeometry = WinUiCompositionUtils.ClipVisual(
                _shared.Compositor,
                radius,
                _visual);
            _customBackdropCornerGeometry = WinUiCompositionUtils.ClipVisual(
                _shared.Compositor,
                Math.Max(0, radius - BackdropClipInset),
                _blur,
                _micaLight,
                _micaDark);
        }
        var geometry = _customCornerGeometry;
        if (geometry is null)
            return false;

        if (!shouldCreate && hasRadiusChanged)
            geometry.SetCornerRadius(new Vector2(radius, radius));

        if (shouldCreate || hasSizeChanged)
            geometry.SetSize(new Vector2(size.Width, size.Height));

        var backdropGeometry = _customBackdropCornerGeometry;
        if (backdropGeometry is not null)
        {
            // Maximized and snapped windows suppress their radius. Do not leave a one-pixel
            // backdrop gap along their square edges in that state.
            var backdropInset = radius > 0 ? BackdropClipInset : 0;
            if (shouldCreate || hasRadiusChanged)
            {
                backdropGeometry.SetCornerRadius(new Vector2(
                    Math.Max(0, radius - backdropInset),
                    Math.Max(0, radius - backdropInset)));
                backdropGeometry.SetOffset(new Vector2(backdropInset, backdropInset));
            }

            if (shouldCreate || hasSizeChanged || hasRadiusChanged)
            {
                backdropGeometry.SetSize(new Vector2(
                    Math.Max(0, size.Width - backdropInset * 2),
                    Math.Max(0, size.Height - backdropInset * 2)));
            }
        }

        _customCornerSize = size;
        _customCornerRadius = radius;
        return true;
    }


    public void Dispose()
    {
        lock (_shared.SyncRoot)
        {
            _isCustomDisposed = true;
            if (WindowInfo is WindowImpl window)
                window.ReleaseCustomComposition();
            _customCornerGeometry?.Dispose();
            _customCornerGeometry = null;
            _customBackdropCornerGeometry?.Dispose();
            _customBackdropCornerGeometry = null;
            _swapchainSurface?.Dispose();
            _compositionRoundedRectangleGeometry?.Dispose();
            _blur.Dispose();
            _micaLight?.Dispose();
            _micaDark?.Dispose();
            _visual.Dispose();
            _surfaceBrush.Dispose();
            _target.Dispose();
        }
    }

    public WinUiCompositedWindow(EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo info,
        WinUiCompositionShared shared, float? backdropCornerRadius)
    {
        WindowInfo = info;
        _shared = shared;
        using var desktopTarget = shared.DesktopInterop.CreateDesktopWindowTarget(WindowInfo.Handle, 0);
        _target = desktopTarget.QueryInterface<ICompositionTarget>();

        
        using var container = shared.Compositor.CreateContainerVisual();
        using var containerVisual = container.QueryInterface<IVisual>();
        using var containerVisual2 = container.QueryInterface<IVisual2>();
        containerVisual2.SetRelativeSizeAdjustment(new Vector2(1, 1));
        using var containerChildren = container.Children;

        _target.SetRoot(containerVisual);

        _blur = WinUiCompositionUtils.CreateBlurVisual(shared.Compositor, shared.BlurBrush);
        if (shared.MicaBrushLight != null)
        {
            _micaLight = WinUiCompositionUtils.CreateBlurVisual(shared.Compositor, shared.MicaBrushLight);
            containerChildren.InsertAtTop(_micaLight);
        }   
        
        if (shared.MicaBrushDark != null)
        {
            _micaDark = WinUiCompositionUtils.CreateBlurVisual(shared.Compositor, shared.MicaBrushDark);
            containerChildren.InsertAtTop(_micaDark);
        }

        _compositionRoundedRectangleGeometry =
            WinUiCompositionUtils.ClipVisual(shared.Compositor, backdropCornerRadius, _blur, _micaLight, _micaDark);

        containerChildren.InsertAtTop(_blur);
        using var spriteVisual = shared.Compositor.CreateSpriteVisual();
        _visual = spriteVisual.QueryInterface<IVisual>();
        containerChildren.InsertAtTop(_visual);

        _surfaceBrush = shared.Compositor.CreateSurfaceBrush();
        using var compositionBrush = _surfaceBrush.QueryInterface<ICompositionBrush>();
        spriteVisual.SetBrush(compositionBrush);
        _target.SetRoot(containerVisual);
    }

    public void SetSurface(ICompositionSurface surface) => _surfaceBrush.SetSurface(surface);

    public void SetSwapchainContent(IUnknown swapchain)
    {
        Debug.Assert(Monitor.IsEntered(_shared.SyncRoot));

        using var interop = _shared.Compositor.QueryInterface<ICompositorInterop>();
        var surface = interop.CreateCompositionSurfaceForSwapChain(swapchain);
        _surfaceBrush.SetSurface(surface);
        _swapchainSurface?.Dispose();
        _swapchainSurface = surface;
    }

    // Called from the render thread with the transaction (SyncRoot) held, so effect changes
    // are applied within the same composition batch as the frame they belong to.
    public void ApplyEffects(CompositionTransparencyLevel transparencyLevel, PlatformThemeVariant themeVariant)
    {
        Debug.Assert(Monitor.IsEntered(_shared.SyncRoot));

        var blurEffect = transparencyLevel switch
        {
            CompositionTransparencyLevel.AcrylicBlur => BlurEffect.Acrylic,
            CompositionTransparencyLevel.Mica when themeVariant == PlatformThemeVariant.Dark => BlurEffect.MicaDark,
            CompositionTransparencyLevel.Mica => BlurEffect.MicaLight,
            _ => BlurEffect.None
        };
        if (_appliedBlurEffect == blurEffect)
            return;

        _blur.SetIsVisible(blurEffect == BlurEffect.Acrylic
                           || (blurEffect == BlurEffect.MicaLight && _micaLight == null) ||
                           (blurEffect == BlurEffect.MicaDark && _micaDark == null) ?
            1 :
            0);
        _micaLight?.SetIsVisible(blurEffect == BlurEffect.MicaLight ? 1 : 0);
        _micaDark?.SetIsVisible(blurEffect == BlurEffect.MicaDark ? 1 : 0);
        _appliedBlurEffect = blurEffect;
    }

    public IDisposable BeginTransaction()
    {
        Monitor.Enter(_shared.SyncRoot);
        return Disposable.Create(() => Monitor.Exit(_shared.SyncRoot));
    }

    public void ResizeIfNeeded(PixelSize size)
    {
        Debug.Assert(Monitor.IsEntered(_shared.SyncRoot));

        if (_size != size)
        {
            _visual.SetSize(new Vector2(size.Width, size.Height));
            _compositionRoundedRectangleGeometry?.SetSize(new Vector2(size.Width, size.Height));
            _size = size;
        }
    }
}
