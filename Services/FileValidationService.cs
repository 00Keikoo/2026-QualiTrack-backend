namespace QualiTrack.Services;

public class FileValidationService(IConfiguration config)
{
    private readonly long _maxImagePixels = Math.Clamp(config.GetValue("FileValidation:MaxImagePixels", 16_000_000L), 1, 64_000_000);
    private static readonly HashSet<string> AllowedExtensions = new(
        StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".pdf"
    };

    private bool ValidateMagicBytes(IFormFile file, string extension)
    {
        using var stream = file.OpenReadStream();
        var buffer = new byte[8];
        var bytesRead = stream.Read(buffer, 0, buffer.Length);

        if (bytesRead < 4)
            return false;

        return extension.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => buffer[0] == 0xFF && buffer[1] == 0xD8 && buffer[2] == 0xFF,
            ".png" => buffer[0] == 0x89 && buffer[1] == 0x50 && buffer[2] == 0x4E && buffer[3] == 0x47,
            ".pdf" => buffer[0] == 0x25 && buffer[1] == 0x50 && buffer[2] == 0x44 && buffer[3] == 0x46, // %PDF
            _ => true // Default allow untuk types lain
        };
    }
    
    public (bool IsValid, string ErrorMessage) Validate(IFormFile file)
    {
        if (file == null || file.Length == 0)
            return (false, "File tidak boleh kosong.");
        
        const long maxSize = 10 * 1024 * 1024;
        if (file.Length > maxSize)
            return (false, $"Ukuran file maksimal 10 MB. File Anda {file.Length / (1024 * 1024)} MB.");
        
        var extension = Path.GetExtension(file.FileName);
        if (string.IsNullOrEmpty(extension) || !AllowedExtensions.Contains(extension))
            return (false, $"Ekstensi file tidak diizinkan. Gunakan: {string.Join(", ", AllowedExtensions)}.");

        var declaredType = file.ContentType;
        if (!string.IsNullOrWhiteSpace(declaredType) &&
            !declaredType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
        {
            var matches = extension.ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => declaredType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) ||
                    declaredType.Equals("image/jpg", StringComparison.OrdinalIgnoreCase),
                ".png" => declaredType.Equals("image/png", StringComparison.OrdinalIgnoreCase),
                ".pdf" => declaredType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase),
                _ => false
            };
            if (!matches)
                return (false, "File tidak sesuai dengan tipe yang dideklarasikan.");
        }
        
        // Validasi magic bytes untuk prevent spoofing
        if (!ValidateMagicBytes(file, extension) ||
            (!extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) && !ValidateImageHeader(file, extension)))
            return (false, "File tidak sesuai dengan tipe yang dideklarasikan.");
        
        return (true, string.Empty);
    }

    private bool ValidateImageHeader(IFormFile file, string extension)
    {
        try
        {
            using var stream = file.OpenReadStream();
            using var codec = SkiaSharp.SKCodec.Create(stream);
            var expectedFormat = extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
                ? SkiaSharp.SKEncodedImageFormat.Png
                : SkiaSharp.SKEncodedImageFormat.Jpeg;
            if (codec is null || codec.EncodedFormat != expectedFormat ||
                codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
                (long)codec.Info.Width * codec.Info.Height > _maxImagePixels)
                return false;

            var info = new SkiaSharp.SKImageInfo(codec.Info.Width, codec.Info.Height,
                SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
            using var bitmap = new SkiaSharp.SKBitmap(info);
            if (bitmap.GetPixels() == IntPtr.Zero ||
                codec.GetPixels(info, bitmap.GetPixels()) != SkiaSharp.SKCodecResult.Success)
                return false;

            if (expectedFormat == SkiaSharp.SKEncodedImageFormat.Png)
            {
                using var pngStream = file.OpenReadStream();
                return ValidatePngChunks(pngStream);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool ValidatePngChunks(Stream stream)
    {
        try
        {
            Span<byte> signature = stackalloc byte[8];
            stream.ReadExactly(signature);
            if (!signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return false;

            var sawImageData = false;
            Span<byte> header = stackalloc byte[8];
            Span<byte> expected = stackalloc byte[4];
            var buffer = new byte[8192];
            while (true)
            {
                stream.ReadExactly(header);
                var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
                if (length > 10 * 1024 * 1024) return false;
                uint crc = 0xffffffff;
                foreach (var b in header[4..]) crc = UpdateCrc(crc, b);
                var remaining = (int)length;
                while (remaining > 0)
                {
                    var count = stream.Read(buffer, 0, Math.Min(buffer.Length, remaining));
                    if (count == 0) return false;
                    foreach (var b in buffer.AsSpan(0, count)) crc = UpdateCrc(crc, b);
                    remaining -= count;
                }
                stream.ReadExactly(expected);
                if (~crc != System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(expected)) return false;
                if (header[4..].SequenceEqual("IDAT"u8)) sawImageData = true;
                if (header[4..].SequenceEqual("IEND"u8))
                    return sawImageData && length == 0 && stream.ReadByte() == -1;
            }
        }
        catch (EndOfStreamException) { return false; }
        catch (IOException) { return false; }
    }

    private static uint UpdateCrc(uint crc, byte value)
    {
        crc ^= value;
        for (var i = 0; i < 8; i++)
            crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
        return crc;
    }
    
    public static string GenerateUniqueFileName(string originalFileName)
    {
        var extension = Path.GetExtension(originalFileName);
        return $"{Guid.NewGuid():N}_{DateTime.UtcNow:yyyyMMddHHmmss}{extension}";
    }
}
