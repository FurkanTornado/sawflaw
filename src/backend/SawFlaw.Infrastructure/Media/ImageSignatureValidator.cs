using System.Buffers.Binary;
using System.Security.Cryptography;
using SawFlaw.Application;

namespace SawFlaw.Infrastructure.Media;

public sealed class ImageSignatureValidator : IMediaValidator
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public MediaValidationOutcome Validate(string? declaredContentType, ReadOnlySpan<byte> payload, MediaValidationOptions options)
    {
        if (options.MaxUploadBytes <= 0 || options.MinWidth <= 0 || options.MinHeight <= 0
            || options.MaxWidth < options.MinWidth || options.MaxHeight < options.MinHeight || options.MaxPixels <= 0)
        {
            return new MediaValidationOutcome(false, ErrorCode: "invalid_validator_config",
                ErrorMessage: "Media validation bounds must be positive.");
        }

        var normalizedMime = NormalizeMime(declaredContentType);
        if (normalizedMime is not ("image/jpeg" or "image/png" or "image/webp"))
        {
            return new MediaValidationOutcome(false, ErrorCode: "unsupported_mime",
                ErrorMessage: "Content type must be image/jpeg, image/png, or image/webp.");
        }

        if (payload.Length == 0)
        {
            return new MediaValidationOutcome(false, ErrorCode: "empty_file",
                ErrorMessage: "Uploaded media payload cannot be empty.");
        }

        if (payload.Length > options.MaxUploadBytes)
        {
            return new MediaValidationOutcome(false, ErrorCode: "file_too_large",
                ErrorMessage: $"Uploaded media exceeds configured byte bound ({options.MaxUploadBytes} bytes).");
        }

        if (!TryInspectImage(payload, out var detectedMime, out var extension, out var width, out var height, out var inspectError))
        {
            return new MediaValidationOutcome(false, ErrorCode: "invalid_signature",
                ErrorMessage: inspectError ?? "File signature or image structure is invalid.");
        }

        if (!string.Equals(normalizedMime, detectedMime, StringComparison.Ordinal))
        {
            return new MediaValidationOutcome(false, ErrorCode: "mime_signature_mismatch",
                ErrorMessage: $"Declared MIME '{normalizedMime}' does not match detected signature '{detectedMime}'.");
        }

        if (width < options.MinWidth || height < options.MinHeight)
        {
            return new MediaValidationOutcome(false, ErrorCode: "dimensions_too_small",
                ErrorMessage: $"Image dimensions {width}x{height} are below configured minimum {options.MinWidth}x{options.MinHeight}.");
        }

        if (width > options.MaxWidth || height > options.MaxHeight || (long)width * height > options.MaxPixels)
        {
            return new MediaValidationOutcome(false, ErrorCode: "dimensions_too_large",
                ErrorMessage: $"Image dimensions {width}x{height} exceed configured bounds.");
        }

        var sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        return new MediaValidationOutcome(
            true,
            new ValidatedImageMetadata(detectedMime, extension, width, height, payload.Length, sha256));
    }

    private static string NormalizeMime(string? declared)
    {
        if (string.IsNullOrWhiteSpace(declared)) return string.Empty;
        var semi = declared.IndexOf(';');
        var core = semi >= 0 ? declared[..semi] : declared;
        return core.Trim().ToLowerInvariant();
    }

    private static bool TryInspectImage(
        ReadOnlySpan<byte> data,
        out string mime,
        out string extension,
        out int width,
        out int height,
        out string? error)
    {
        mime = string.Empty;
        extension = string.Empty;
        width = 0;
        height = 0;
        error = null;

        if (data.Length >= 8 && data[..8].SequenceEqual(PngSignature))
        {
            mime = "image/png";
            extension = "png";
            return TryParsePng(data, out width, out height, out error);
        }

        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xD8)
        {
            mime = "image/jpeg";
            extension = "jpg";
            return TryParseJpeg(data, out width, out height, out error);
        }

        if (data.Length >= 12
            && data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F'
            && data[8] == (byte)'W' && data[9] == (byte)'E' && data[10] == (byte)'B' && data[11] == (byte)'P')
        {
            mime = "image/webp";
            extension = "webp";
            return TryParseWebP(data, out width, out height, out error);
        }

        error = "Unsupported or unrecognized image signature.";
        return false;
    }

    private static bool TryParsePng(ReadOnlySpan<byte> data, out int width, out int height, out string? error)
    {
        width = 0;
        height = 0;
        error = null;

        if (data.Length < 33)
        {
            error = "PNG payload is truncated.";
            return false;
        }

        var ihdrLen = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(8, 4));
        if (ihdrLen != 13
            || data[12] != (byte)'I' || data[13] != (byte)'H' || data[14] != (byte)'D' || data[15] != (byte)'R')
        {
            error = "PNG is missing a valid IHDR header chunk.";
            return false;
        }

        var rawW = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(16, 4));
        var rawH = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(20, 4));
        if (rawW == 0 || rawH == 0 || rawW > int.MaxValue || rawH > int.MaxValue)
        {
            error = "PNG dimensions are invalid.";
            return false;
        }

        // Walk chunk boundaries safely to ensure well-formed PNG ending with IEND.
        var offset = 8;
        var sawIend = false;
        while (offset + 12 <= data.Length)
        {
            var chunkLen = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
            if (chunkLen > int.MaxValue || offset + 12L + chunkLen > data.Length)
            {
                error = "PNG chunk extends beyond payload bounds.";
                return false;
            }

            if (data[offset + 4] == (byte)'I' && data[offset + 5] == (byte)'E'
                && data[offset + 6] == (byte)'N' && data[offset + 7] == (byte)'D')
            {
                sawIend = chunkLen == 0;
                break;
            }

            offset += 12 + (int)chunkLen;
        }

        if (!sawIend)
        {
            error = "PNG payload is missing a valid IEND terminator chunk.";
            return false;
        }

        width = (int)rawW;
        height = (int)rawH;
        return true;
    }

    private static bool TryParseJpeg(ReadOnlySpan<byte> data, out int width, out int height, out string? error)
    {
        width = 0;
        height = 0;
        error = null;

        if (data.Length < 4)
        {
            error = "JPEG payload is truncated.";
            return false;
        }

        var pos = 2;
        var foundSof = false;
        var foundEoi = false;

        while (pos < data.Length)
        {
            if (data[pos] != 0xFF)
            {
                // Inside entropy-coded scan data after SOS we search for EOI marker.
                pos++;
                continue;
            }

            while (pos < data.Length && data[pos] == 0xFF) pos++;
            if (pos >= data.Length) break;

            var marker = data[pos++];
            if (marker == 0x00) continue; // Stuffed byte inside scan data.
            if (marker == 0xD9)
            {
                foundEoi = true;
                break;
            }

            if (marker is >= 0xD0 and <= 0xD8 or 0x01)
                continue;

            if (pos + 2 > data.Length)
            {
                error = "JPEG segment length is truncated.";
                return false;
            }

            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos, 2));
            if (segmentLength < 2 || pos + segmentLength > data.Length)
            {
                error = "JPEG segment bounds are invalid.";
                return false;
            }

            if (!foundSof && IsJpegSofMarker(marker))
            {
                if (segmentLength < 7)
                {
                    error = "JPEG SOF segment is too short.";
                    return false;
                }

                height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos + 3, 2));
                width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos + 5, 2));
                if (width <= 0 || height <= 0)
                {
                    error = "JPEG dimensions are invalid.";
                    return false;
                }

                foundSof = true;
            }

            pos += segmentLength;
        }

        if (!foundSof || !foundEoi)
        {
            error = !foundSof ? "JPEG payload is missing a valid SOF dimension header." : "JPEG payload is missing EOI terminator.";
            return false;
        }

        return true;
    }

    private static bool IsJpegSofMarker(byte marker) => marker is
        0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;

    private static bool TryParseWebP(ReadOnlySpan<byte> data, out int width, out int height, out string? error)
    {
        width = 0;
        height = 0;
        error = null;

        if (data.Length < 20)
        {
            error = "WebP payload is truncated.";
            return false;
        }

        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        if (riffSize < 12 || riffSize + 8L > data.Length)
        {
            error = "WebP RIFF header length is inconsistent.";
            return false;
        }

        var chunkFourCc = data.Slice(12, 4);
        var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(16, 4));
        if (20L + chunkSize > data.Length)
        {
            error = "WebP chunk length exceeds payload bounds.";
            return false;
        }

        var chunkPayload = data.Slice(20, (int)chunkSize);

        // VP8X extended format
        if (chunkFourCc[0] == (byte)'V' && chunkFourCc[1] == (byte)'P' && chunkFourCc[2] == (byte)'8' && chunkFourCc[3] == (byte)'X')
        {
            if (chunkPayload.Length < 10)
            {
                error = "WebP VP8X chunk is too short.";
                return false;
            }

            width = 1 + (chunkPayload[4] | (chunkPayload[5] << 8) | (chunkPayload[6] << 16));
            height = 1 + (chunkPayload[7] | (chunkPayload[8] << 8) | (chunkPayload[9] << 16));
            return width > 0 && height > 0;
        }

        // VP8L lossless format
        if (chunkFourCc[0] == (byte)'V' && chunkFourCc[1] == (byte)'P' && chunkFourCc[2] == (byte)'8' && chunkFourCc[3] == (byte)'L')
        {
            if (chunkPayload.Length < 5 || chunkPayload[0] != 0x2F)
            {
                error = "WebP VP8L header is invalid.";
                return false;
            }

            var bits = BinaryPrimitives.ReadUInt32LittleEndian(chunkPayload.Slice(1, 4));
            width = (int)(bits & 0x3FFF) + 1;
            height = (int)((bits >> 14) & 0x3FFF) + 1;
            return width > 0 && height > 0;
        }

        // VP8 lossy format
        if (chunkFourCc[0] == (byte)'V' && chunkFourCc[1] == (byte)'P' && chunkFourCc[2] == (byte)'8' && chunkFourCc[3] == (byte)' ')
        {
            if (chunkPayload.Length < 10 || chunkPayload[3] != 0x9D || chunkPayload[4] != 0x01 || chunkPayload[5] != 0x2A)
            {
                error = "WebP VP8 keyframe header is invalid.";
                return false;
            }

            width = BinaryPrimitives.ReadUInt16LittleEndian(chunkPayload.Slice(6, 2)) & 0x3FFF;
            height = BinaryPrimitives.ReadUInt16LittleEndian(chunkPayload.Slice(8, 2)) & 0x3FFF;
            return width > 0 && height > 0;
        }

        error = "Unsupported WebP chunk header.";
        return false;
    }
}
