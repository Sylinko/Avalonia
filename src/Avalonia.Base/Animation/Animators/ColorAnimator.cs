// Original color interpolation code was written by Romain Guy and Francois Blavoet
// and adopted from LottieSharp Project (https://github.com/ascora/LottieSharp).

using System;
using Avalonia.Media;

namespace Avalonia.Animation.Animators
{
    /// <summary>
    /// Animator that interpolates <see cref="Color"/> in premultiplied linear sRGB.
    /// </summary>
    internal class ColorAnimator : Animator<Color>
    {
        /// <summary>
        /// Opto-electronic conversion function for the sRGB color space.
        /// Takes a linear sRGB value and converts it to a gamma-encoded sRGB value.
        /// </summary>
        private static double OECF_sRGB(double linear)
        {
            // IEC 61966-2-1:1999
            return linear <= 0.0031308d ? linear * 12.92d : (double)(Math.Pow(linear, 1.0d / 2.4d) * 1.055d - 0.055d);
        }

        /// <summary>
        /// Electro-optical conversion function for the sRGB color space.
        /// Takes a gamma-encoded sRGB value and converts it to a linear sRGB value.
        /// </summary>
        private static double EOCF_sRGB(double srgb)
        {
            // IEC 61966-2-1:1999
            return srgb <= 0.04045d ? srgb / 12.92d : (double)Math.Pow((srgb + 0.055d) / 1.055d, 2.4d);
        }

        public override Color Interpolate(double progress, Color oldValue, Color newValue)
        {
            return InterpolateCore(progress, oldValue, newValue);
        }

        private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 255));

        internal static Color InterpolateCore(double progress, Color oldValue, Color newValue)
        {
            // Preserve exact endpoint values, including hidden RGB in fully transparent colors.
            if (progress == 0)
                return oldValue;
            if (progress == 1)
                return newValue;

            // Normalize sRGB values.
            var oldA = oldValue.A / 255d;
            var oldR = oldValue.R / 255d;
            var oldG = oldValue.G / 255d;
            var oldB = oldValue.B / 255d;

            var newA = newValue.A / 255d;
            var newR = newValue.R / 255d;
            var newG = newValue.G / 255d;
            var newB = newValue.B / 255d;

            // convert from sRGB to linear
            oldR = EOCF_sRGB(oldR);
            oldG = EOCF_sRGB(oldG);
            oldB = EOCF_sRGB(oldB);

            newR = EOCF_sRGB(newR);
            newG = EOCF_sRGB(newG);
            newB = EOCF_sRGB(newB);

            // compute the interpolated color in linear space
            var a = oldA + progress * (newA - oldA);
            if (a <= 0)
                return default;

            // Hidden RGB in transparent endpoints must not tint a fade. Interpolate
            // premultiplied channels, then unpremultiply before encoding back to sRGB.
            var r = (oldR * oldA + progress * (newR * newA - oldR * oldA)) / a;
            var g = (oldG * oldA + progress * (newG * newA - oldG * oldA)) / a;
            var b = (oldB * oldA + progress * (newB * newA - oldB * oldA)) / a;

            // convert back to sRGB in the [0..255] range
            a *= 255d;
            r = OECF_sRGB(r) * 255d;
            g = OECF_sRGB(g) * 255d;
            b = OECF_sRGB(b) * 255d;

            // Easing functions may overshoot; saturate instead of wrapping byte channels.
            return new Color(ToByte(a), ToByte(r), ToByte(g), ToByte(b));
        }
    }
}
