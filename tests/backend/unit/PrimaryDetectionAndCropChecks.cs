using System.Text;
using SawFlaw.Application;
using SawFlaw.Domain;
using SawFlaw.Domain.Matching;
using SawFlaw.Infrastructure.Media;
using SkiaSharp;

internal static class PrimaryDetectionAndCropChecks
{
    public static IEnumerable<(string Name, bool Passed)> All()
    {
        var list = new List<(string Name, bool Passed)>();

        // 1) Center-closest beats far high-confidence box (AC-06 / K01)
        var centerVsHighConf = PrimaryDetectionSelector.Select(
            [
                new DetectionBoxInput(0, 0.99, 0, 0, 10, 10),     // center (5, 5), far from (50, 50)
                new DetectionBoxInput(1, 0.65, 45, 45, 10, 10)    // center (50, 50), exact center
            ],
            100, 100);
        list.Add(("AC-06 center-closest box beats far high-confidence box",
            centerVsHighConf.Primary?.DetectionIndex == 1
            && centerVsHighConf.Detections.Count(d => d.IsPrimary) == 1));

        // 2) Equal distance tie breaks by higher confidence (ADR-007)
        var tieConfidence = PrimaryDetectionSelector.Select(
            [
                new DetectionBoxInput(0, 0.72, 35, 45, 10, 10),   // center (40, 50), dist 10
                new DetectionBoxInput(1, 0.88, 55, 45, 10, 10)    // center (60, 50), dist 10
            ],
            100, 100);
        list.Add(("ADR-007 equal distance breaks tie by higher confidence",
            tieConfidence.Primary?.DetectionIndex == 1));

        // 3) Equal distance and confidence breaks tie by smaller oriented X (ADR-007)
        var tieX = PrimaryDetectionSelector.Select(
            [
                new DetectionBoxInput(0, 0.80, 55, 45, 10, 10),   // center (60, 50), x=55
                new DetectionBoxInput(1, 0.80, 35, 45, 10, 10)    // center (40, 50), x=35
            ],
            100, 100);
        list.Add(("ADR-007 equal distance and confidence breaks tie by smaller x",
            tieX.Primary?.DetectionIndex == 1));

        // 4) Equal distance, confidence, and X breaks tie by smaller oriented Y (ADR-007)
        var tieY = PrimaryDetectionSelector.Select(
            [
                new DetectionBoxInput(0, 0.80, 45, 55, 10, 10),   // center (50, 60), x=45, y=55
                new DetectionBoxInput(1, 0.80, 45, 35, 10, 10)    // center (50, 40), x=45, y=35
            ],
            100, 100);
        list.Add(("ADR-007 equal distance, confidence, and x breaks tie by smaller y",
            tieY.Primary?.DetectionIndex == 1));

        // 5) Rotated image (EXIF RightTop = 6, 90° CW): raw 120x80 -> oriented 80x120 (center 40,60)
        // Raw box A: (55, 35, 10, 10) -> oriented: x = 80 - 45 = 35, y = 55, w = 10, h = 10 -> center (40, 60), dist 0!
        // Raw box B: (10, 35, 10, 10) -> oriented: x = 35, y = 10, w = 10, h = 10 -> center (40, 15), dist 45.
        var rotated = PrimaryDetectionSelector.Select(
            [
                new DetectionBoxInput(0, 0.99, 10, 35, 10, 10),
                new DetectionBoxInput(1, 0.60, 55, 35, 10, 10)
            ],
            120, 80, ExifOrientation.RightTop, coordinatesAlreadyOriented: false);
        list.Add(("AC-06 rotated EXIF-6 image maps boxes to oriented coordinates and picks oriented center",
            rotated is { OrientedWidth: 80, OrientedHeight: 120 }
            && rotated.Primary is { DetectionIndex: 1, X: 35, Y: 55, Width: 10, Height: 10 }));

        // 6) Rotated tie-break happens in oriented coordinates (EXIF BottomRight = 3, 180°)
        // Raw 100x100: box 0 at raw (55, 45, 10, 10) -> oriented (35, 45) smaller oriented X!
        //              box 1 at raw (35, 45, 10, 10) -> oriented (55, 45) larger oriented X!
        var rotatedTie = PrimaryDetectionSelector.Select(
            [
                new DetectionBoxInput(0, 0.80, 55, 45, 10, 10),
                new DetectionBoxInput(1, 0.80, 35, 45, 10, 10)
            ],
            100, 100, ExifOrientation.BottomRight, coordinatesAlreadyOriented: false);
        list.Add(("ADR-007 tie-break uses oriented coordinates after 180-degree rotation",
            rotatedTie.Primary is { DetectionIndex: 0, X: 35, Y: 45 }));

        // 7) CandidateSnapshot fingerprint detects additions, removals, version bumps, and ignores order
        var id1 = new RoadIssueId(Guid.Parse("11111111-1111-4111-8111-111111111111"));
        var id2 = new RoadIssueId(Guid.Parse("22222222-2222-4222-8222-222222222222"));
        var fp1 = CandidateSnapshot.ComputeFingerprint([new NearbyIssue(id1, 1, 5, null), new NearbyIssue(id2, 2, 10, null)]);
        var fp2 = CandidateSnapshot.ComputeFingerprint([new NearbyIssue(id2, 2, 10, null), new NearbyIssue(id1, 1, 5, null)]);
        var fpBump = CandidateSnapshot.ComputeFingerprint([new NearbyIssue(id1, 2, 5, null), new NearbyIssue(id2, 2, 10, null)]);
        var fpDrop = CandidateSnapshot.ComputeFingerprint([new NearbyIssue(id1, 1, 5, null)]);
        list.Add(("candidate snapshot fingerprint is order-independent", fp1 == fp2));
        list.Add(("candidate snapshot fingerprint detects version change", fp1 != fpBump));
        list.Add(("candidate snapshot fingerprint detects removed candidate", fp1 != fpDrop));
        list.Add(("empty candidate snapshot fingerprint is empty string", CandidateSnapshot.ComputeFingerprint([]) == string.Empty));

        // 8) Updated match transitions for ADR-008/009 bounce-back
        list.Add(("confirmed-different can bounce to candidate-found when candidates change before approval",
            StatusTransitions.CanTransition(MatchStatus.ConfirmedDifferent, MatchStatus.CandidateFound)));
        list.Add(("manual-review can bounce to candidate-found when candidates appear before approval",
            StatusTransitions.CanTransition(MatchStatus.ManualReview, MatchStatus.CandidateFound)));

        // 9) SkiaImageCropProcessor: rotated JPEG with injected EXIF APP1 metadata -> EXIF-free upright PNG crop
        var (jpegWithExif, expectedCropColor) = CreateRotatedJpegWithExifOrientation6();
        var processor = new SkiaImageCropProcessor();
        var outcome = processor.SelectPrimaryAndCrop(
            jpegWithExif,
            [
                new InferenceDetection(0, 0.99, 5, 5, 16, 16, true),     // raw top-left (far from center)
                new InferenceDetection(1, 0.70, 50, 30, 20, 20, false)   // raw (50,30,20,20) in 120x80 -> oriented (30,50,20,20) exact center of 80x120!
            ],
            coordinatesAlreadyOriented: false);

        var cropBytes = outcome.Crop?.Bytes ?? [];
        var hasExifMarker = ContainsAscii(cropBytes, "Exif") || ContainsAscii(cropBytes, "SYNTHETIC-OWNER-GPS") || ContainsAscii(cropBytes, "eXIf");
        var pixelOk = false;
        if (outcome.Succeeded && outcome.Crop is not null)
        {
            using var decodedCrop = SKBitmap.Decode(cropBytes);
            if (decodedCrop is not null && decodedCrop.Width == 20 && decodedCrop.Height == 20)
            {
                var px = decodedCrop.GetPixel(10, 10);
                // JPEG compression has slight lossy variance; check dominant red channel vs blue background.
                pixelOk = px.Red > 200 && px.Green < 60 && px.Blue < 60;
            }
        }

        list.Add(("AC-06/07 rotated EXIF JPEG crops exact oriented center box as PNG",
            outcome.Succeeded
            && outcome.Selection?.Primary?.DetectionIndex == 1
            && outcome.Crop is { ContentType: "image/png", Width: 20, Height: 20 }
            && pixelOk));
        list.Add(("AC-07 re-encoded crop strips all EXIF and owner metadata bytes",
            outcome.Succeeded && !hasExifMarker));

        return list;
    }

    private static (byte[] JpegBytes, SKColor TargetColor) CreateRotatedJpegWithExifOrientation6()
    {
        // Raw 120x80 image: blue background, bright red target painted at raw (50..70, 30..50).
        // Under EXIF orientation 6 (90 deg CW), oriented size is 80x120 and the red patch lands at (30..50, 50..70) — exact center!
        var targetColor = new SKColor(240, 20, 20);
        using var bmp = new SKBitmap(120, 80, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(new SKColor(20, 40, 220));
            using var paint = new SKPaint { Color = targetColor };
            canvas.DrawRect(50, 30, 20, 20, paint);
            canvas.Flush();
        }

        using var img = SKImage.FromBitmap(bmp);
        using var encoded = img.Encode(SKEncodedImageFormat.Jpeg, 95);
        var rawJpeg = encoded.ToArray();

        // Inject a valid little-endian EXIF APP1 segment with Orientation = 6 (RightTop) and a synthetic marker string.
        var exifSegment = BuildExifApp1Segment(orientation: 6, syntheticComment: "SYNTHETIC-OWNER-GPS");
        var withExif = new byte[rawJpeg.Length + exifSegment.Length];
        withExif[0] = rawJpeg[0]; // 0xFF
        withExif[1] = rawJpeg[1]; // 0xD8 (SOI)
        Buffer.BlockCopy(exifSegment, 0, withExif, 2, exifSegment.Length);
        Buffer.BlockCopy(rawJpeg, 2, withExif, 2 + exifSegment.Length, rawJpeg.Length - 2);
        return (withExif, targetColor);
    }

    private static byte[] BuildExifApp1Segment(ushort orientation, string syntheticComment)
    {
        var commentBytes = Encoding.ASCII.GetBytes(syntheticComment + "\0");
        // TIFF header (8 bytes) + IFD0 count (2) + 2 entries (24) + next IFD offset (4) = 38 bytes before comment value.
        const int tiffHeaderSize = 8;
        const int ifdOffset = tiffHeaderSize;
        const int entryCount = 2;
        const int commentOffset = ifdOffset + 2 + entryCount * 12 + 4;

        using var tiff = new MemoryStream();
        using var bw = new BinaryWriter(tiff);
        bw.Write((byte)'I'); bw.Write((byte)'I'); // Little-endian
        bw.Write((ushort)42);
        bw.Write((uint)ifdOffset);

        bw.Write((ushort)entryCount);
        // Entry 1: Tag 0x0112 (Orientation), SHORT (3), count 1, value = orientation
        bw.Write((ushort)0x0112);
        bw.Write((ushort)3);
        bw.Write((uint)1);
        bw.Write(orientation);
        bw.Write((ushort)0);

        // Entry 2: Tag 0x010E (ImageDescription), ASCII (2), count = len, offset = commentOffset
        bw.Write((ushort)0x010E);
        bw.Write((ushort)2);
        bw.Write((uint)commentBytes.Length);
        bw.Write((uint)commentOffset);

        bw.Write((uint)0); // Next IFD = 0
        bw.Write(commentBytes);
        bw.Flush();

        var tiffPayload = tiff.ToArray();
        var exifHeader = Encoding.ASCII.GetBytes("Exif\0\0");
        var segPayloadLen = 2 + exifHeader.Length + tiffPayload.Length;
        var segment = new byte[2 + segPayloadLen];
        segment[0] = 0xFF;
        segment[1] = 0xE1; // APP1
        segment[2] = (byte)((segPayloadLen >> 8) & 0xFF);
        segment[3] = (byte)(segPayloadLen & 0xFF);
        Buffer.BlockCopy(exifHeader, 0, segment, 4, exifHeader.Length);
        Buffer.BlockCopy(tiffPayload, 0, segment, 4 + exifHeader.Length, tiffPayload.Length);
        return segment;
    }

    private static bool ContainsAscii(byte[] haystack, string needle)
    {
        var needleBytes = Encoding.ASCII.GetBytes(needle);
        return haystack.AsSpan().IndexOf(needleBytes) >= 0;
    }
}
