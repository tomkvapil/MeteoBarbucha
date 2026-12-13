using SkiaSharp;

namespace MeteoBarbucha.Rendering
{
    public static class RenderingBootstrap
    {
        public static SKColor ToSkColor(MeteoBarbucha.Core.Models.RgbaColor color)
        {
            return new SKColor(color.R, color.G, color.B, color.A);
        }
    }
}
