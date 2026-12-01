using TaskbarCountdown.Rendering;
using Xunit;

namespace TaskbarCountdown.Rendering.Tests;

public sealed class MotionTimelineTests
{
    [Fact]
    public void FastOutSlowInClampsBoundsAndPreservesEndpoints()
    {
        Assert.Equal(0f, MotionEasing.FastOutSlowIn(-0.5f));
        Assert.Equal(0f, MotionEasing.FastOutSlowIn(0f));
        Assert.Equal(1f, MotionEasing.FastOutSlowIn(1f));
        Assert.Equal(1f, MotionEasing.FastOutSlowIn(1.5f));
    }

    [Fact]
    public void FastOutSlowInIsStrictlyMonotonicAndFrontLoaded()
    {
        float prev = MotionEasing.FastOutSlowIn(0f);
        for (int i = 1; i <= 20; i++)
        {
            float t = i / 20f;
            float value = MotionEasing.FastOutSlowIn(t);
            Assert.True(value > prev, $"Expected FastOutSlowIn({t}) = {value} > {prev}");
            prev = value;
        }

        // Fast-out-slow-in reaches more than half progress by t = 0.5
        float half = MotionEasing.FastOutSlowIn(0.5f);
        Assert.True(half > 0.5f && half < 1f, $"Expected midpoint > 0.5 and < 1.0, got {half}");
    }

    [Fact]
    public void LerpInterpolatesLinearlyBetweenEndpoints()
    {
        Assert.Equal(10f, MotionEasing.Lerp(10f, 30f, 0f), 4);
        Assert.Equal(20f, MotionEasing.Lerp(10f, 30f, 0.5f), 4);
        Assert.Equal(30f, MotionEasing.Lerp(10f, 30f, 1f), 4);
        Assert.Equal(-10f, MotionEasing.Lerp(10f, -30f, 0.5f), 4);
    }

    [Fact]
    public void FlyoutMotionSnapshotStoresActiveTransitionState()
    {
        Guid eventId = Guid.NewGuid();
        var toggles = new Dictionary<FlyoutActionKind, float>
        {
            [FlyoutActionKind.SetAnchor] = 0.75f
        };
        var dragOffsets = new Dictionary<Guid, float>
        {
            [eventId] = -12.5f
        };

        FlyoutMotionSnapshot snapshot = new(0.4f, 1, toggles, dragOffsets);

        Assert.Equal(0.4f, snapshot.PageProgress);
        Assert.Equal(1, snapshot.PageSlideDirection);
        Assert.NotNull(snapshot.ToggleProgress);
        Assert.Equal(0.75f, snapshot.ToggleProgress![FlyoutActionKind.SetAnchor]);
        Assert.NotNull(snapshot.DragRowYOffsets);
        Assert.Equal(-12.5f, snapshot.DragRowYOffsets![eventId]);
    }
}
