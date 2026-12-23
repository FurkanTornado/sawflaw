using System.Security.Cryptography;
using SawFlaw.Application;
using SawFlaw.Domain.Matching;
using SkiaSharp;

namespace SawFlaw.Infrastructure.Media;

/// <summary>
/// Decodes an uploaded image, applies EXIF orientation to pixel coordinates,
/// selects the primary detection per K01/ADR-007, crops it, and re-encodes as
/// clean PNG with all EXIF/metadata stripped (AC-06, AC-07).
/// </summary>
public sealed class SkiaImageCropProcessor : IImageCropProcessor
{
    public PrimaryCropOutcome SelectPrimaryAndCrop(
        ReadOnlySpan<byte> originalImageBytes,
        IReadOnlyList<InferenceDetection> detections,
        bool coordinatesAlreadyOriented = false)
    {
        if (originalImageBytes.IsEmpty)
        {
            return new PrimaryCropOutcome(false, ErrorCode: "empty_image", ErrorMessage: "Original media bytes are empty.");
        }

        if (detections.Count == 0)
        {
            return new PrimaryCropOutcome(false, ErrorCode: "no_detections", ErrorMessage: "No detections provided for cropping.");
        }

        using var data = SKData.CreateCopy(originalImageBytes);
        using var codec = SKCodec.Create(data);
        if (codec is null)
        {
            return new PrimaryCropOutcome(false, ErrorCode: "image_decode_failed", ErrorMessage: "Original image could not be decoded for cropping.");
        }

        var rawInfo = codec.Info;
        if (rawInfo.Width <= 0 || rawInfo.Height <= 0)
        {
            return new PrimaryCropOutcome(false, ErrorCode: "invalid_dimensions", ErrorMessage: "Decoded image has invalid dimensions.");
        }

        var orientation = MapOrigin(codec.EncodedOrigin);
        var boxInputs = detections.Select(d => new DetectionBoxInput(
            d.DetectionIndex, d.Confidence, d.X, d.Y, d.Width, d.Height));

        var selection = PrimaryDetectionSelector.Select(
            boxInputs,
            rawInfo.Width,
            rawInfo.Height,
            orientation,
            coordinatesAlreadyOriented);

        if (selection.Primary is null)
        {
            return new PrimaryCropOutcome(false, Selection: selection, ErrorCode: "no_valid_detection", ErrorMessage: "No valid detection remained within image bounds.");
        }

        using var rawBitmap = new SKBitmap(new SKImageInfo(rawInfo.Width, rawInfo.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var decodeResult = codec.GetPixels(rawBitmap.Info, rawBitmap.GetPixels());
        if (decodeResult is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            return new PrimaryCropOutcome(false, Selection: selection, ErrorCode: "pixel_decode_failed", ErrorMessage: $"Pixel decoding failed ({decodeResult}).");
        }

        using var orientedBitmap = ApplyOrientation(rawBitmap, orientation, selection.OrientedWidth, selection.OrientedHeight);

        var primary = selection.Primary;
        var left = Math.Clamp((int)Math.Floor(primary.X), 0, selection.OrientedWidth - 1);
        var top = Math.Clamp((int)Math.Floor(primary.Y), 0, selection.OrientedHeight - 1);
        var right = Math.Clamp((int)Math.Ceiling(primary.X + primary.Width), left + 1, selection.OrientedWidth);
        var bottom = Math.Clamp((int)Math.Ceiling(primary.Y + primary.Height), top + 1, selection.OrientedHeight);
        var cropW = right - left;
        var cropH = bottom - top;

        using var cropBitmap = new SKBitmap(new SKImageInfo(cropW, cropH, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(cropBitmap))
        {
            canvas.DrawBitmap(
                orientedBitmap,
                new SKRectI(left, top, right, bottom),
                new SKRect(0, 0, cropW, cropH));
            canvas.Flush();
        }

        // Re-encoding via SKImage.Encode(Png) writes raw RGBA pixels only (IHDR/IDAT/IEND);
        // no EXIF, GPS, IPTC, XMP, or comment metadata from the original file survives.
        using var cropImage = SKImage.FromBitmap(cropBitmap);
        using var encoded = cropImage.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded is null)
        {
            return new PrimaryCropOutcome(false, Selection: selection, ErrorCode: "crop_encode_failed", ErrorMessage: "Failed to encode EXIF-free PNG crop.");
        }

        var cropBytes = encoded.ToArray();
        var sha256 = Convert.ToHexString(SHA256.HashData(cropBytes)).ToLowerInvariant();
        return new PrimaryCropOutcome(
            true,
            selection,
            new GeneratedCropData(cropBytes, "image/png", "png", cropW, cropH, sha256));
    }

    private static ExifOrientation MapOrigin(SKEncodedOrigin origin) => origin switch
    {
        SKEncodedOrigin.TopLeft => ExifOrientation.TopLeft,
        SKEncodedOrigin.TopRight => ExifOrientation.TopRight,
        SKEncodedOrigin.BottomRight => ExifOrientation.BottomRight,
        SKEncodedOrigin.BottomLeft => ExifOrientation.BottomLeft,
        SKEncodedOrigin.LeftTop => ExifOrientation.LeftTop,
        SKEncodedOrigin.RightTop => ExifOrientation.RightTop,
        SKEncodedOrigin.RightBottom => ExifOrientation.RightBottom,
        SKEncodedOrigin.LeftBottom => ExifOrientation.LeftBottom,
        _ => ExifOrientation.TopLeft
    };

    private static SKBitmap ApplyOrientation(SKBitmap source, ExifOrientation orientation, int orientedW, int orientedH)
    {
        var oriented = new SKBitmap(new SKImageInfo(orientedW, orientedH, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(oriented);
        switch (orientation)
        {
            case ExifOrientation.TopRight:
                canvas.Translate(orientedW, 0);
                canvas.Scale(-1, 1);
                break;
            case ExifOrientation.BottomRight:
                canvas.Translate(orientedW, orientedH);
                canvas.RotateDegrees(180);
                break;
            case ExifOrientation.BottomLeft:
                canvas.Translate(0, orientedH);
                canvas.Scale(1, -1);
                break;
            case ExifOrientation.LeftTop:
                canvas.RotateDegrees(90);
                canvas.Scale(1, -1);
                break;
            case ExifOrientation.RightTop:
                canvas.Translate(orientedW, 0);
                canvas.RotateDegrees(90);
                break;
            case ExifOrientation.RightBottom:
                canvas.Translate(orientedW, orientedH);
                canvas.RotateDegrees(270);
                canvas.Scale(1, -1);
                break;
            case ExifOrientation.LeftBottom:
                canvas.Translate(0, orientedH);
                canvas.RotateDegrees(270);
                break;
            default:
                break;
        }

        canvas.DrawBitmap(source, 0, 0);
        canvas.Flush();
        return oriented;
    }
}
