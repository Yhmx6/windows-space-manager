using System;
using System.Windows.Media;

namespace SpaceManager
{
    internal static class Glass
    {
        internal static Color Blend(Color a, Color b, double v, byte alpha)
        {
            byte Mix(byte x,byte y) => (byte)Math.Round(x * (1-v) + y*v);
            return Color.FromArgb(alpha,Mix(a.R,b.R),Mix(a.G,b.G),Mix(a.B,b.B));
        }
    }
}

