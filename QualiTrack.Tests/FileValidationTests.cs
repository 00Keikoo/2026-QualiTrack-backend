using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using QualiTrack.Services;
using SkiaSharp;
using Xunit;

namespace QualiTrack.Tests;

public class FileValidationTests
{
    [Fact]
    public void ValidPdf_RemainsAcceptedAndReadable()
    {
        var bytes = "%PDF-1.4"u8.ToArray();
        using var stream = new MemoryStream(bytes);
        var file = CreateFile(stream, "report.pdf", "application/pdf");
        var validator = CreateValidator();
        Assert.True(validator.Validate(file).IsValid);
        Assert.True(validator.Validate(file).IsValid);
        using var copy = new MemoryStream();
        file.CopyTo(copy);
        Assert.Equal(bytes, copy.ToArray());
    }

    [Fact]
    public void TruncatedJpeg_IsRejected()
    {
        var bytes = Encode(SKEncodedImageFormat.Jpeg);
        using var stream = new MemoryStream(bytes[..(bytes.Length / 2)]);
        Assert.False(CreateValidator().Validate(CreateFile(stream, "truncated.jpg", "image/jpeg")).IsValid);
    }

    [Fact]
    public void ImageOverConfiguredPixelLimit_IsRejected()
    {
        var bytes = Encode(SKEncodedImageFormat.Png);
        using var stream = new MemoryStream(bytes);
        Assert.False(CreateValidator(100).Validate(CreateFile(stream, "large.png", "image/png")).IsValid);
    }

    private static byte[] Encode(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(format, 90);
        return encoded.ToArray();
    }

    private static FileValidationService CreateValidator(long maxPixels = 16_000_000) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["FileValidation:MaxImagePixels"] = maxPixels.ToString() }).Build());

    private static FormFile CreateFile(MemoryStream stream, string name, string type) =>
        new(stream, 0, stream.Length, "file", name)
        { Headers = new HeaderDictionary(), ContentType = type };
}
