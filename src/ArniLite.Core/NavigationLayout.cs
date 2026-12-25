using System;

namespace ArniLite.Core
{
    public static class NavigationLayout
    {
        public const double DefaultWidth = 248;
        public const double MinFraction = 0.10;
        public const double MaxFraction = 0.50;
        public const double ChatMinWidth = 340;

        public static double Preferred(double storedWidth)
        {
            return storedWidth > 0 && !double.IsNaN(storedWidth) && !double.IsInfinity(storedWidth)
                ? storedWidth
                : DefaultWidth;
        }

        public static void GetBounds(double windowWidth, double inspectorWidth, out double minWidth, out double maxWidth)
        {
            if (windowWidth <= 0)
            {
                minWidth = DefaultWidth;
                maxWidth = DefaultWidth;
                return;
            }

            minWidth = windowWidth * MinFraction;
            maxWidth = windowWidth * MaxFraction;
            var remaining = windowWidth - ChatMinWidth - Math.Max(0, inspectorWidth);
            if (remaining > 0 && remaining < maxWidth)
            {
                maxWidth = remaining;
            }

            if (maxWidth < minWidth)
            {
                minWidth = Math.Max(0, maxWidth);
            }

            if (maxWidth < minWidth)
            {
                maxWidth = minWidth;
            }
        }

        public static double Clamp(double width, double windowWidth, double inspectorWidth)
        {
            GetBounds(windowWidth, inspectorWidth, out var minWidth, out var maxWidth);
            width = Preferred(width);
            if (width < minWidth)
            {
                return minWidth;
            }

            if (width > maxWidth)
            {
                return maxWidth;
            }

            return width;
        }
    }
}
