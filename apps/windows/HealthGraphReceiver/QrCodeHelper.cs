#nullable enable

using QRCoder;

namespace Klarbefund.Windows.HealthGraphReceiver;

public static class QrCodeHelper
{
    public static byte[] RenderPng(string link, int pixelsPerModule = 10)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.Q);
        var png = new PngByteQRCode(data);
        return png.GetGraphic(pixelsPerModule);
    }
}
