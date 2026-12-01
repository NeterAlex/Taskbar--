namespace TaskbarCountdown.Rendering;

internal static class MotionEasing
{
    /// <summary>
    /// Fluent FastOutSlowIn deceleration curve (zero-allocation ease-out cubic).
    /// </summary>
    public static float FastOutSlowIn(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        float inv = 1f - t;
        return 1f - (inv * inv * inv);
    }

    public static float Lerp(float from, float to, float t) => from + ((to - from) * t);
}

internal readonly record struct FlyoutMotionSnapshot(
    float PageProgress,
    int PageSlideDirection,
    IReadOnlyDictionary<FlyoutActionKind, float>? ToggleProgress,
    IReadOnlyDictionary<Guid, float>? DragRowYOffsets);
