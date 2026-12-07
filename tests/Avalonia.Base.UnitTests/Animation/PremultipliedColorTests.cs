using System;
using Avalonia.Animation;
using Avalonia.Animation.Animators;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition.Animations;
using Avalonia.UnitTests;
using Xunit;

namespace Avalonia.Base.UnitTests.Animation;

public class PremultipliedColorTests : ScopedTestBase
{
    // Transparent's hidden white used to flash grey when fading into a dark brush.
    [Theory]
    [InlineData("#00FFFFFF", "#281E1E28", "#141E1E28")]
    [InlineData("#00000000", "#28DCDCE6", "#14DCDCE6")]
    [InlineData("#281E1E28", "#00FFFFFF", "#141E1E28")]
    [InlineData("#28DCDCE6", "#00000000", "#14DCDCE6")]
    [InlineData("#00FFFFFF", "#00000000", "#00000000")]
    [InlineData("#FF000000", "#FFFFFFFF", "#FFBCBCBC")]
    [InlineData("#80FF0000", "#400000FF", "#60D5009C")]
    public void Interpolate_AtMidpoint_UsesPremultipliedLinearSrgb(string from, string to, string expected)
    {
        var oldColor = Color.Parse(from);
        var newColor = Color.Parse(to);
        var expectedColor = Color.Parse(expected);
        Assert.Equal(expectedColor, new ColorAnimator().Interpolate(0.5, oldColor, newColor));
        Assert.Equal(expectedColor, ColorInterpolator.Instance.Interpolate(oldColor, newColor, 0.5f));
        Assert.Equal(expectedColor, new ISolidColorBrushAnimator().Interpolate(
            0.5, new SolidColorBrush(oldColor), new SolidColorBrush(newColor))?.Color);
    }

    [Fact]
    public void Interpolate_AtEndpoints_PreservesHiddenRgb()
    {
        var from = Colors.Transparent;
        var to = Color.Parse("#281E1E28");
        Assert.Equal(from, ColorInterpolator.LerpRGB(from, to, 0));
        Assert.Equal(to, ColorInterpolator.LerpRGB(from, to, 1));
    }

    [Theory]
    [InlineData(-0.25, "#00000000")]
    [InlineData(1.25, "#FFFFFFFF")]
    public void Interpolate_WhenEasingOvershoots_SaturatesChannels(double progress, string expected)
    {
        Assert.Equal(Color.Parse(expected), new ColorAnimator().Interpolate(progress, default, Colors.White));
    }

    [Fact]
    public void Transitions_FromTransparent_PreserveTargetRgb()
    {
        var color = Color.Parse("#281E1E28");
        var expected = Color.Parse("#141E1E28");
        var brushClock = new TestClock();
        var oldBrush = new SolidColorBrush(Colors.Transparent);
        var newBrush = new SolidColorBrush(color);
        var border = new Border { Background = oldBrush };
        var brushTransition = new BrushTransition
        {
            Property = Border.BackgroundProperty,
            Duration = TimeSpan.FromSeconds(1)
        };
        using var brushSubscription = brushTransition.Apply(border, brushClock, oldBrush, newBrush);
        brushClock.Pulse(TimeSpan.Zero);
        brushClock.Pulse(TimeSpan.FromSeconds(0.5));
        Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(border.Background).Color);

        var colorClock = new TestClock();
        var brush = new SolidColorBrush(Colors.Transparent);
        var colorTransition = new ColorTransition
        {
            Property = SolidColorBrush.ColorProperty,
            Duration = TimeSpan.FromSeconds(1)
        };
        using var colorSubscription = colorTransition.Apply(brush, colorClock, Colors.Transparent, color);
        colorClock.Pulse(TimeSpan.Zero);
        colorClock.Pulse(TimeSpan.FromSeconds(0.5));
        Assert.Equal(expected, brush.Color);
    }
}
