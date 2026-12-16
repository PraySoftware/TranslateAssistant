namespace TranslateAssistant.Core.Projects;

public sealed class WheelPageTurnGate
{
    private const long StalePauseMs = 500;

    private readonly long cooldownMs;
    private readonly double edgeTolerance;
    private readonly double triggerDelta;

    private double accumulatedDelta;
    private int pendingDirection;
    private long lastEdgeEventMs = long.MinValue;
    private long lastTurnMs = long.MinValue;

    public WheelPageTurnGate(long cooldownMs = 260, double edgeTolerance = 1.5, double triggerDelta = 0.8)
    {
        this.cooldownMs = cooldownMs;
        this.edgeTolerance = edgeTolerance;
        this.triggerDelta = triggerDelta;
    }

    public int Evaluate(double deltaY, double offsetY, double maxOffsetY, long nowMs, bool enabled = true)
    {
        if (!enabled || deltaY == 0 || !double.IsFinite(deltaY))
        {
            ResetAccumulation();
            return 0;
        }

        if (lastTurnMs != long.MinValue && nowMs - lastTurnMs < cooldownMs)
        {
            ResetAccumulation();
            return 0;
        }

        bool atBottom = maxOffsetY <= 1.0 || offsetY >= maxOffsetY - edgeTolerance;
        bool atTop = maxOffsetY <= 1.0 || offsetY <= edgeTolerance;

        int candidate;
        if (deltaY < 0 && atBottom)
        {
            candidate = 1;
        }
        else if (deltaY > 0 && atTop)
        {
            candidate = -1;
        }
        else
        {
            ResetAccumulation();
            return 0;
        }

        if (pendingDirection != candidate
            || lastEdgeEventMs == long.MinValue
            || nowMs - lastEdgeEventMs > StalePauseMs)
        {
            accumulatedDelta = 0;
        }

        lastEdgeEventMs = nowMs;
        pendingDirection = candidate;
        accumulatedDelta += Math.Abs(deltaY);

        if (accumulatedDelta >= triggerDelta)
        {
            lastTurnMs = nowMs;
            accumulatedDelta = 0;
            pendingDirection = 0;
            return candidate;
        }

        return 0;
    }

    public void Reset()
    {
        accumulatedDelta = 0;
        pendingDirection = 0;
        lastEdgeEventMs = long.MinValue;
        lastTurnMs = long.MinValue;
    }

    private void ResetAccumulation()
    {
        accumulatedDelta = 0;
        pendingDirection = 0;
        lastEdgeEventMs = long.MinValue;
    }
}

public static class TranslationProgressFormatter
{
    public static double Ratio(int translated, int total)
        => total <= 0 ? 0.0 : Math.Clamp((double)translated / total, 0.0, 1.0);

    public static int Percent(int translated, int total)
        => (int)Math.Round(Ratio(translated, total) * 100.0);

    public static string FormatDirtyTitle(string name, bool isDirty)
        => isDirty && !string.IsNullOrWhiteSpace(name) ? $"• {name}" : name;
}
