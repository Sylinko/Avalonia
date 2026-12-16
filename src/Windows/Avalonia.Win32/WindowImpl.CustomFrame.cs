using System;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Win32.Interop;
using Avalonia.Win32.WinRT.Composition;

namespace Avalonia.Win32;

internal partial class WindowImpl : IWindowCompositionFeature
{
    public bool IsCustomCornerRadiusSupported => _glSurface is WinUiCompositedWindowSurface;

    /// <summary>
    /// Gets whether the window currently uses an application-managed custom frame.
    /// </summary>
    private bool HasCustomFrame => Volatile.Read(ref _customCornerRadiusConfigured) != 0;

    private long _customCornerRadiusBits;
    private int _customCornerRadiusConfigured;
    private int _customCornerRadiusSuppressed;
    private IWindowCompositionRenderer? _customRenderer;

    public void SetCornerRadius(double radius)
    {
        if (!double.IsFinite(radius) || radius < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(radius), radius, "The corner radius must be finite and non-negative.");
        }

        radius = Math.Min(radius, 4096);
        Volatile.Write(ref _customCornerRadiusBits, BitConverter.DoubleToInt64Bits(radius));
        Volatile.Write(ref _customCornerRadiusConfigured, 1);
    }

    public void SetCornerRadiusSuppressed(bool isSuppressed)
    {
        Volatile.Write(ref _customCornerRadiusSuppressed, isSuppressed ? 1 : 0);
    }

    public bool TryGetEffectiveCornerRadius(out double radius)
    {
        if (Volatile.Read(ref _customCornerRadiusConfigured) == 0)
        {
            radius = 0;
            return false;
        }

        if (Volatile.Read(ref _customCornerRadiusSuppressed) != 0)
        {
            radius = 0;
            return true;
        }

        var bits = Volatile.Read(ref _customCornerRadiusBits);
        radius = BitConverter.Int64BitsToDouble(bits);
        return true;
    }

    public void SetCustomRenderer(IWindowCompositionRenderer? renderer)
    {
        if (_glSurface is not WinUiCompositedWindowSurface surface)
        {
            if (renderer is not null) throw new NotSupportedException("Custom rendering requires WinUI Composition.");
            return;
        }

        // Use the same transaction lock as drawing, commits and surface disposal. After this
        // returns, the UI thread can destroy the old renderer's HWND without an in-flight update.
        lock (surface.SyncRoot)
        {
            if (ReferenceEquals(_customRenderer, renderer)) return;
            var previous = _customRenderer;
            _customRenderer = null;
            previous?.ReleaseResources();
            _customRenderer = renderer;
        }
    }

    public void RequestCompositionFrame()
    {
        if (_owner?.FocusRoot is TopLevel topLevel)
        {
            // Invalidating an unchanged draw list can produce no pixel damage. RequestRedraw
            // ensures BeginDraw runs, while InvalidateVisual schedules the usual async commit.
            topLevel.Renderer.CompositionTarget.RequestRedraw();
            topLevel.InvalidateVisual();
        }
    }

    public void SynchronizeCornerClip()
    {
        if (_glSurface is WinUiCompositedWindowSurface surface)
            surface.SynchronizeCornerClip();
    }

    internal void UpdateCustomComposition(nint compositor, double scaling, float radius)
    {
        // Called only inside WinUiCompositedWindow's existing composition transaction.
        _customRenderer?.Update(compositor, scaling, radius);
    }

    internal void ReleaseCustomComposition()
    {
        // The caller holds the same shared lock. Retain registration for surface recreation.
        _customRenderer?.ReleaseResources();
    }
}
