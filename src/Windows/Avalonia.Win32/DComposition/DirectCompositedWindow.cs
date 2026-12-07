using System;
using System.Threading;
using Avalonia.OpenGL.Egl;
using Avalonia.Platform;
using Avalonia.Reactive;
using Avalonia.Rendering.Composition;
using Avalonia.Win32.DirectX;
using Avalonia.Win32.Interop;
using MicroCom.Runtime;

namespace Avalonia.Win32.DComposition;

internal class DirectCompositedWindow : ISwapchainVisualHost, IDisposable
{
    private readonly DirectCompositionShared _shared;
    public EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo WindowInfo { get; }
    private readonly IDCompositionVisual _container;
    private readonly IDCompositionTarget _target;
    private readonly IDCompositionDevice2 _device;

    private IDCompositionRectangleClip? _customCornerClip;
    private PixelSize _customCornerSize;
    private double _customCornerScaling;
    private float _customCornerRadius = float.NaN;

    private static bool TryGetCornerRadius(
        EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo windowInfo,
        out double radius)
    {
        if (windowInfo is IWindowCompositionFeature feature)
            return feature.TryGetEffectiveCornerRadius(out radius);

        radius = 0;
        return false;
    }

    private unsafe void UpdateCustomCornerClip()
    {
        if (!TryGetCornerRadius(WindowInfo, out var logicalRadius))
            return;

        var size = WindowInfo.Size;
        var scaling = WindowInfo.Scaling;
        var radius = (float)(logicalRadius * scaling);
        var shouldCreate = _customCornerClip is null;
        var hasSizeChanged = _customCornerSize != size;
        var hasScaleChanged = Math.Abs(_customCornerScaling - scaling) > double.Epsilon;
        var hasRadiusChanged = float.IsNaN(_customCornerRadius) || Math.Abs(_customCornerRadius - radius) > float.Epsilon;

        if (shouldCreate)
        {
            _customCornerClip = _device.CreateRectangleClip();
        }

        var clip = _customCornerClip;
        if (clip is null)
            return;

        if (shouldCreate || hasSizeChanged || hasScaleChanged)
        {
            clip.SetLeft(0);
            clip.SetTop(0);
            clip.SetRight(size.Width);
            clip.SetBottom(size.Height);
        }

        if (shouldCreate || hasRadiusChanged)
        {
            clip.SetTopLeftRadiusX(radius);
            clip.SetTopLeftRadiusY(radius);
            clip.SetTopRightRadiusX(radius);
            clip.SetTopRightRadiusY(radius);
            clip.SetBottomLeftRadiusX(radius);
            clip.SetBottomLeftRadiusY(radius);
            clip.SetBottomRightRadiusX(radius);
            clip.SetBottomRightRadiusY(radius);
        }

        if (shouldCreate)
            _container.SetClip_IDCompositionClip((void*)clip.GetNativeIntPtr());

        _customCornerSize = size;
        _customCornerScaling = scaling;
        _customCornerRadius = radius;
    }

    public unsafe void Dispose()
    {
        lock (_shared.SyncRoot)
        {
            if (_customCornerClip is not null)
            {
                _container.SetClip_IDCompositionClip(null);
                _customCornerClip.Dispose();
                _customCornerClip = null;
            }
            _container.Dispose();
            _target.Dispose();
            _device.Dispose();
        }
    }

    public DirectCompositedWindow(EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo info, DirectCompositionShared shared)
    {
        WindowInfo = info;
        _shared = shared;
        _device = shared.Device.CloneReference();

        using var desktopTarget = shared.Device.CreateTargetForHwnd(WindowInfo.Handle, 0);
        _target = desktopTarget.QueryInterface<IDCompositionTarget>();

        using var container = shared.Device.CreateVisual();
        _container = container.CloneReference();

        _target.SetRoot(container);
    }

    public void SetSurface(IDCompositionSurface surface) => _container.SetContent(surface);

    public void SetSwapchainContent(IUnknown swapchain) => _container.SetContent(swapchain);

    // A DComp visual displays its content at native size, nothing to resize
    public void ResizeIfNeeded(PixelSize size)
    {
    }

    // No composition effects on the DComp path
    public void ApplyEffects(CompositionTransparencyLevel transparencyLevel, PlatformThemeVariant themeVariant)
    {
    }

    public IDisposable BeginTransaction()
    {
        Monitor.Enter(_shared.SyncRoot);
        try
        {
            UpdateCustomCornerClip();
            return Disposable.Create(() =>
            {
                try
                {
                    _device.Commit();
                }
                finally
                {
                    Monitor.Exit(_shared.SyncRoot);
                }
            });
        }
        catch
        {
            Monitor.Exit(_shared.SyncRoot);
            throw;
        }
    }
}
