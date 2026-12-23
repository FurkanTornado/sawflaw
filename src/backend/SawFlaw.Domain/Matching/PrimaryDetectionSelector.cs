namespace SawFlaw.Domain.Matching;

/// <summary>Standard EXIF orientation tags (1..8).</summary>
public enum ExifOrientation
{
    TopLeft = 1,
    TopRight = 2,
    BottomRight = 3,
    BottomLeft = 4,
    LeftTop = 5,
    RightTop = 6,
    RightBottom = 7,
    LeftBottom = 8
}

public sealed record DetectionBoxInput(
    int DetectionIndex,
    double Confidence,
    double X,
    double Y,
    double Width,
    double Height);

public sealed record OrientedDetection(
    int DetectionIndex,
    double Confidence,
    double X,
    double Y,
    double Width,
    double Height,
    double DistanceToCenterPixels,
    bool IsPrimary);

public sealed record PrimaryDetectionSelection(
    int OrientedWidth,
    int OrientedHeight,
    IReadOnlyList<OrientedDetection> Detections,
    OrientedDetection? Primary);

/// <summary>
/// Selects the single primary pothole detection per K01 and ADR-007:
/// closest bounding-box center to the orientation-corrected image center;
/// ties break by higher confidence, then smaller oriented x, then smaller oriented y.
/// </summary>
public static class PrimaryDetectionSelector
{
    private const double Epsilon = 1e-9;

    public static (int OrientedWidth, int OrientedHeight) OrientedDimensions(
        int rawWidth,
        int rawHeight,
        ExifOrientation orientation)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(rawWidth, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(rawHeight, 0);
        return IsTransposed(orientation) ? (rawHeight, rawWidth) : (rawWidth, rawHeight);
    }

    public static PrimaryDetectionSelection Select(
        IEnumerable<DetectionBoxInput> inputs,
        int rawWidth,
        int rawHeight,
        ExifOrientation orientation = ExifOrientation.TopLeft,
        bool coordinatesAlreadyOriented = false)
    {
        var (orientedW, orientedH) = OrientedDimensions(rawWidth, rawHeight, orientation);
        var centerX = orientedW / 2.0;
        var centerY = orientedH / 2.0;

        var candidates = new List<(DetectionBoxInput Raw, double X, double Y, double W, double H, double DistSq)>();
        foreach (var box in inputs)
        {
            if (box.DetectionIndex < 0
                || !double.IsFinite(box.Confidence) || box.Confidence is < 0 or > 1
                || !double.IsFinite(box.X) || !double.IsFinite(box.Y)
                || !double.IsFinite(box.Width) || !double.IsFinite(box.Height)
                || box.Width <= 0 || box.Height <= 0)
            {
                continue;
            }

            var (ox, oy, ow, oh) = coordinatesAlreadyOriented
                ? (box.X, box.Y, box.Width, box.Height)
                : TransformBox(box.X, box.Y, box.Width, box.Height, rawWidth, rawHeight, orientation);

            // Clamp to oriented image bounds so floating-point edge spillover remains valid.
            var left = Math.Clamp(ox, 0.0, orientedW);
            var top = Math.Clamp(oy, 0.0, orientedH);
            var right = Math.Clamp(ox + ow, 0.0, orientedW);
            var bottom = Math.Clamp(oy + oh, 0.0, orientedH);
            var clampedW = right - left;
            var clampedH = bottom - top;
            if (clampedW <= 0 || clampedH <= 0)
            {
                continue;
            }

            var boxCenterX = left + clampedW / 2.0;
            var boxCenterY = top + clampedH / 2.0;
            var dx = boxCenterX - centerX;
            var dy = boxCenterY - centerY;
            var distSq = dx * dx + dy * dy;
            candidates.Add((box, left, top, clampedW, clampedH, distSq));
        }

        if (candidates.Count == 0)
        {
            return new PrimaryDetectionSelection(orientedW, orientedH, [], null);
        }

        var bestIdx = 0;
        for (var i = 1; i < candidates.Count; i++)
        {
            if (Compare(candidates[i], candidates[bestIdx]) < 0)
            {
                bestIdx = i;
            }
        }

        var output = new List<OrientedDetection>(candidates.Count);
        OrientedDetection? primary = null;
        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            var isPrimary = i == bestIdx;
            var oriented = new OrientedDetection(
                c.Raw.DetectionIndex,
                c.Raw.Confidence,
                c.X,
                c.Y,
                c.W,
                c.H,
                Math.Sqrt(c.DistSq),
                isPrimary);
            output.Add(oriented);
            if (isPrimary) primary = oriented;
        }

        return new PrimaryDetectionSelection(orientedW, orientedH, output, primary);
    }

    private static int Compare(
        (DetectionBoxInput Raw, double X, double Y, double W, double H, double DistSq) a,
        (DetectionBoxInput Raw, double X, double Y, double W, double H, double DistSq) b)
    {
        // 1) Closer to oriented image center wins.
        if (Math.Abs(a.DistSq - b.DistSq) > Epsilon)
            return a.DistSq < b.DistSq ? -1 : 1;

        // 2) ADR-007: higher confidence wins on equal distance.
        if (Math.Abs(a.Raw.Confidence - b.Raw.Confidence) > Epsilon)
            return a.Raw.Confidence > b.Raw.Confidence ? -1 : 1;

        // 3) ADR-007: smaller oriented x wins next.
        if (Math.Abs(a.X - b.X) > Epsilon)
            return a.X < b.X ? -1 : 1;

        // 4) ADR-007: smaller oriented y wins next.
        if (Math.Abs(a.Y - b.Y) > Epsilon)
            return a.Y < b.Y ? -1 : 1;

        // 5) Deterministic fallback if identical boxes were emitted.
        return a.Raw.DetectionIndex.CompareTo(b.Raw.DetectionIndex);
    }

    private static bool IsTransposed(ExifOrientation orientation) => orientation is
        ExifOrientation.LeftTop or ExifOrientation.RightTop or ExifOrientation.RightBottom or ExifOrientation.LeftBottom;

    private static (double X, double Y, double W, double H) TransformBox(
        double x,
        double y,
        double w,
        double h,
        int rawW,
        int rawH,
        ExifOrientation orientation) => orientation switch
        {
            ExifOrientation.TopLeft => (x, y, w, h),
            ExifOrientation.TopRight => (rawW - (x + w), y, w, h),
            ExifOrientation.BottomRight => (rawW - (x + w), rawH - (y + h), w, h),
            ExifOrientation.BottomLeft => (x, rawH - (y + h), w, h),
            ExifOrientation.LeftTop => (y, x, h, w),
            ExifOrientation.RightTop => (rawH - (y + h), x, h, w),
            ExifOrientation.RightBottom => (rawH - (y + h), rawW - (x + w), h, w),
            ExifOrientation.LeftBottom => (y, rawW - (x + w), h, w),
            _ => (x, y, w, h)
        };
}
