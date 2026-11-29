using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CtrlDeck.Agent.Util;

/// <summary>Image → data: URL helpers (GDI+).</summary>
internal static class ImageData
{
    /// <summary>
    /// Decodes <paramref name="image"/>, scales it so neither side exceeds <paramref name="maxSize"/>
    /// (never upscales) and encodes it as a JPEG data URL. Null when the bytes are not an image.
    /// </summary>
    public static string? ToJpegDataUrl(ReadOnlySpan<byte> image, int maxSize = 256, long quality = 85)
    {
        if (image.IsEmpty) return null;
        try
        {
            using var input = new MemoryStream(image.ToArray());
            using var source = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
            var (w, h) = Fit(source.Width, source.Height, maxSize);
            using var scaled = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(scaled))
            {
                g.Clear(Color.Black); // JPEG has no alpha
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                using var attrs = new ImageAttributes();
                attrs.SetWrapMode(WrapMode.TileFlipXY); // no dark fringe at the edges
                g.DrawImage(source, new Rectangle(0, 0, w, h), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attrs);
            }
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.Quality, quality);
            using var output = new MemoryStream();
            scaled.Save(output, codec, parameters);
            return "data:image/jpeg;base64," + Convert.ToBase64String(output.GetBuffer(), 0, (int)output.Length);
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException)
        {
            return null; // GDI+ reports "not an image" as ArgumentException / OutOfMemoryException
        }
    }

    /// <summary>PNG data URL of a bitmap (icons keep their transparency).</summary>
    public static string ToPngDataUrl(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(output.GetBuffer(), 0, (int)output.Length);
    }

    /// <summary>Largest size with the same aspect ratio that fits in max×max; never larger than the original.</summary>
    public static (int Width, int Height) Fit(int width, int height, int max)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "image has no size");
        if (width <= max && height <= max) return (width, height);
        var scale = Math.Min((double)max / width, (double)max / height);
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>Decodes a base64 data URL (tests and diagnostics).</summary>
    public static byte[] DecodeDataUrl(string dataUrl)
    {
        ArgumentNullException.ThrowIfNull(dataUrl);
        var comma = dataUrl.IndexOf(',', StringComparison.Ordinal);
        if (!dataUrl.StartsWith("data:", StringComparison.Ordinal) || comma < 0) throw new FormatException("not a data URL");
        return Convert.FromBase64String(dataUrl[(comma + 1)..]);
    }
}
