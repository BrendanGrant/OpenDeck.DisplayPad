using SkiaSharp;

namespace OpenDeck.DisplayPad;

internal static class ImagePayloadDecoder
{
    private const int BlueChannelOffset = 0;
    private const int GreenChannelOffset = 1;
    private const int RedChannelOffset = 2;

    public static byte[] DecodeToBgr24(string imagePayload, int width, int height)
    {
        var bytes = DecodeBytes(imagePayload);
        using var bitmap = SKBitmap.Decode(bytes) ?? throw new InvalidOperationException("Unable to decode image payload.");
        using var resized = bitmap.Resize(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.High)
            ?? throw new InvalidOperationException("Unable to resize image payload.");

        var pixels = new byte[width * height * DisplayPadProtocol.BytesPerPixel];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var color = resized.GetPixel(x, y);
                var offset = (y * width + x) * DisplayPadProtocol.BytesPerPixel;
                pixels[offset + BlueChannelOffset] = color.Blue;
                pixels[offset + GreenChannelOffset] = color.Green;
                pixels[offset + RedChannelOffset] = color.Red;
            }
        }

        return pixels;
    }

    private static byte[] DecodeBytes(string imagePayload)
    {
        var comma = imagePayload.IndexOf(',');
        var base64 = comma >= 0 ? imagePayload[(comma + 1)..] : imagePayload;
        return Convert.FromBase64String(base64);
    }
}
