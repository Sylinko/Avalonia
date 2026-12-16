using System;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input.TextInput;
using Avalonia.Win32;
using Avalonia.Win32.Input;
using Avalonia.Win32.Interop;
using MicroCom.Runtime;
using Avalonia.Win32.DComposition;
using Xunit;
using static Avalonia.Win32.Interop.UnmanagedMethods;

namespace Avalonia.IntegrationTests.Win32;

public class CustomWindowFeatureTests : IDisposable
{
    private readonly Window _window = new();

    [Fact]
    public void InputFeature_WhenOverridden_UsesPerWindowPolicyAndRestoresDefault()
    {
        var platform = Assert.IsType<WindowImpl>(_window.PlatformImpl);
        var feature = Assert.IsAssignableFrom<IWindowInputFeature>(platform);
        var originalMethod = platform.TryGetFeature(typeof(ITextInputMethodImpl));
        Assert.True(feature.CanTakeFocusOnClick);
        feature.CanTakeFocusOnClick = false;
        var policy = typeof(WindowImpl).GetProperty("ShouldTakeFocusOnClick", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(policy);
        Assert.Equal(false, policy.GetValue(platform));
        var replacement = new InputMethod();
        feature.TextInputMethod = replacement;
        Assert.Same(replacement, platform.TryGetFeature(typeof(ITextInputMethodImpl)));
        feature.TextInputMethod = null;
        Assert.Same(originalMethod, platform.TryGetFeature(typeof(ITextInputMethodImpl)));
    }

    [Fact]
    public void CompositionFeature_WhenConfigured_SuppressesAndRestoresRadius()
    {
        var feature = Assert.IsAssignableFrom<IWindowCompositionFeature>(_window.PlatformImpl);
        Assert.False(feature.TryGetEffectiveCornerRadius(out _));
        feature.SetCornerRadius(12);
        Assert.True(feature.TryGetEffectiveCornerRadius(out var radius));
        Assert.Equal(12, radius);
        feature.SetCornerRadiusSuppressed(true);
        Assert.True(feature.TryGetEffectiveCornerRadius(out radius));
        Assert.Equal(0, radius);
        feature.SetCornerRadiusSuppressed(false);
        Assert.True(feature.TryGetEffectiveCornerRadius(out radius));
        Assert.Equal(12, radius);
        Assert.Throws<ArgumentOutOfRangeException>(() => feature.SetCornerRadius(double.NaN));
        feature.SetCustomRenderer(null);
    }

    [Fact]
    public void Imm32_WhenResetDiscardsCommit_ConsumesResultAndClearsCharacterSuppression()
    {
        // Reset completes the IME asynchronously. The consumed result must not be handed
        // back to DefWindowProc, and unrelated subsequent WM_CHAR must not be swallowed.
        var platform = Assert.IsType<WindowImpl>(_window.PlatformImpl);
        var method = new Imm32InputMethod();
        var parent = typeof(Imm32InputMethod).GetField("_parent", BindingFlags.NonPublic | BindingFlags.Instance);
        var ignored = typeof(Imm32InputMethod).GetField("_ignoreComposition", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(parent);
        Assert.NotNull(ignored);
        parent.SetValue(method, platform);
        ignored.SetValue(method, true);
        platform._ignoreWmChar = true;
        Assert.True(method.TryHandleComposition(0, (nint)GCS.GCS_RESULTSTR, 0));
        Assert.False(platform._ignoreWmChar);
        Assert.False(method.TryHandleComposition(0, 0, 0));
    }

    [Fact]
    public unsafe void RectangleClip_NativeSetters_UseComOverloadSlotOrder()
    {
        // The header declares float before animation, but the native COM ABI reverses
        // each overloaded pair. A wrong mapping crashes on the first real clip update.
        var iid = Guid.Parse("5f4633fe-1e08-4cb8-8c75-ce24333f5602");
        Assert.Equal(HRESULT.S_OK, Avalonia.Win32.DComposition.NativeMethods.DCompositionCreateDevice2(default, iid, out var pointer));
        using var device = MicroComRuntime.CreateProxyFor<IDCompositionDesktopDevice>(pointer, false);
        using var clip = device.CreateRectangleClip();
        clip.SetLeft(0);
        clip.SetTop(0);
        clip.SetRight(320);
        clip.SetBottom(180);
        clip.SetTopLeftRadiusX(20);
        clip.SetTopLeftRadiusY(20);
        clip.SetTopRightRadiusX(20);
        clip.SetTopRightRadiusY(20);
        clip.SetBottomLeftRadiusX(20);
        clip.SetBottomLeftRadiusY(20);
        clip.SetBottomRightRadiusX(20);
        clip.SetBottomRightRadiusY(20);
        using var visual = device.CreateVisual();
        visual.SetClip_IDCompositionClip((void*)clip.GetNativeIntPtr());
        device.Commit();
        visual.SetClip_IDCompositionClip(null);
        device.Commit();
    }

    [Fact]
    public void ClientRectToWindowRect_WhenCustomCornerRadiusConfigured_IncludesStandardFrame()
    {
        // Custom-frame windows keep the native resize border outside the client;
        // returning the client rect shrinks the client on every Resize/SizeToContent pass.
        var platform = Assert.IsType<WindowImpl>(_window.PlatformImpl);
        var feature = Assert.IsAssignableFrom<IWindowCompositionFeature>(platform);
        var method = typeof(WindowImpl).GetMethod(
            "ClientRectToWindowRect",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);

        var clientRect = new RECT { left = 0, top = 0, right = 640, bottom = 480 };
        var args = new object?[] { clientRect, null, null };
        var standardWindowRect = Assert.IsType<RECT>(method.Invoke(platform, args));

        feature.SetCornerRadius(12);
        var customFrameWindowRect = Assert.IsType<RECT>(method.Invoke(platform, args));

        Assert.Equal(standardWindowRect.left, customFrameWindowRect.left);
        Assert.Equal(standardWindowRect.top, customFrameWindowRect.top);
        Assert.Equal(standardWindowRect.right, customFrameWindowRect.right);
        Assert.Equal(standardWindowRect.bottom, customFrameWindowRect.bottom);
        Assert.NotEqual(clientRect.Width, customFrameWindowRect.Width);
    }

    public void Dispose() => _window.Close();

    private sealed class InputMethod : ITextInputMethodImpl
    {
        public void SetClient(TextInputMethodClient? client) { }
        public void SetCursorRect(Rect rect) { }
        public void SetOptions(TextInputOptions options) { }
        public void Reset() { }
    }
}
