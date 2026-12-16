using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public sealed class ReaderUxHelpersTests
{
    [Fact]
    public void ScrollingInTheMiddleOfATallPageNeverTurnsPages()
    {
        var gate = new WheelPageTurnGate();

        for (int i = 0; i < 20; i++)
        {
            Assert.Equal(0, gate.Evaluate(-3.0, 500, 1000, i * 16));
        }

        for (int i = 0; i < 20; i++)
        {
            Assert.Equal(0, gate.Evaluate(3.0, 500, 1000, 1040 + (i * 16)));
        }

        Assert.Equal(0, gate.Evaluate(-0.4, 500, 1000, 2000));
        Assert.Equal(0, gate.Evaluate(-0.4, 500, 1000, 2016));
        Assert.Equal(0, gate.Evaluate(-0.4, 500, 1000, 2032));
    }

    [Fact]
    public void ScrollingDownAtBottomWithSingleMouseWheelTickTurnsNextPage()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(1, gate.Evaluate(-1.0, 1000, 1000, 0));
    }

    [Fact]
    public void ScrollingDownAtBottomWithTrackpadTicksTurnsNextPageOnceTriggerIsMet()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(0, gate.Evaluate(-0.3, 1000, 1000, 0));
        Assert.Equal(0, gate.Evaluate(-0.3, 1000, 1000, 16));
        Assert.Equal(1, gate.Evaluate(-0.3, 1000, 1000, 32));
    }

    [Theory]
    [InlineData(-1.0, 0.0, 1)]
    [InlineData(1.0, 0.0, -1)]
    [InlineData(-1.0, 1.0, 1)]
    [InlineData(1.0, 1.0, -1)]
    public void ShortPageTurnsInTheScrolledDirection(double deltaY, double maxOffsetY, int expected)
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(expected, gate.Evaluate(deltaY, 0, maxOffsetY, 0));
    }

    [Fact]
    public void ScrollingUpAtTopTurnsPreviousPage()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(-1, gate.Evaluate(1.0, 0, 1000, 0));
    }

    [Fact]
    public void ScrollingUpAtTopWithTrackpadTicksTurnsPreviousPageOnceTriggerIsMet()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(0, gate.Evaluate(0.3, 0, 1000, 0));
        Assert.Equal(0, gate.Evaluate(0.3, 0, 1000, 16));
        Assert.Equal(-1, gate.Evaluate(0.3, 0, 1000, 32));
    }

    [Fact]
    public void ScrollingDownWithinBottomToleranceTurnsNextPage()
    {
        Assert.Equal(1, new WheelPageTurnGate().Evaluate(-1.0, 998.5, 1000, 0));
        Assert.Equal(0, new WheelPageTurnGate().Evaluate(-1.0, 998.4, 1000, 0));
    }

    [Fact]
    public void ScrollingUpWithinTopToleranceTurnsPreviousPage()
    {
        Assert.Equal(-1, new WheelPageTurnGate().Evaluate(1.0, 1.5, 1000, 0));
        Assert.Equal(0, new WheelPageTurnGate().Evaluate(1.0, 1.6, 1000, 0));
    }

    [Fact]
    public void CooldownAbsorbsTrackpadMomentumImmediatelyAfterATurn()
    {
        var gate = new WheelPageTurnGate(cooldownMs: 260);

        Assert.Equal(1, gate.Evaluate(-1.0, 1000, 1000, 1000));

        for (int i = 1; i <= 12; i++)
        {
            Assert.Equal(0, gate.Evaluate(-1.0, 1000, 1000, 1000 + (i * 16)));
        }

        Assert.Equal(0, gate.Evaluate(-1.0, 1000, 1000, 1259));
        Assert.Equal(1, gate.Evaluate(-1.0, 1000, 1000, 1260));
    }

    [Fact]
    public void EdgeScrollTurnsAgainOnceCooldownElapses()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(1, gate.Evaluate(-1.0, 1000, 1000, 1000));
        Assert.Equal(0, gate.Evaluate(-1.0, 1000, 1000, 1150));
        Assert.Equal(0, gate.Evaluate(-0.4, 1000, 1000, 1300));
        Assert.Equal(1, gate.Evaluate(-0.5, 1000, 1000, 1316));
    }

    [Fact]
    public void CooldownAppliesWhenTurningToThePreviousPageToo()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(1, gate.Evaluate(-1.0, 0, 0, 0));
        Assert.Equal(0, gate.Evaluate(1.0, 0, 0, 100));
        Assert.Equal(-1, gate.Evaluate(1.0, 0, 0, 260));
    }

    [Fact]
    public void ChangingDirectionResetsAccumulatedDelta()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(0, gate.Evaluate(-0.5, 0, 0, 0));
        Assert.Equal(0, gate.Evaluate(0.5, 0, 0, 50));
        Assert.Equal(-1, gate.Evaluate(0.4, 0, 0, 100));
    }

    [Fact]
    public void MovingAwayFromEdgeResetsAccumulatedDelta()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(0, gate.Evaluate(-0.5, 1000, 1000, 0));
        Assert.Equal(0, gate.Evaluate(-0.5, 500, 1000, 50));
        Assert.Equal(0, gate.Evaluate(-0.4, 1000, 1000, 100));
        Assert.Equal(1, gate.Evaluate(-0.5, 1000, 1000, 150));
    }

    [Fact]
    public void PausingLongerThan500MsResetsAccumulatedDelta()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(0, gate.Evaluate(-0.4, 1000, 1000, 0));
        Assert.Equal(0, gate.Evaluate(-0.4, 1000, 1000, 600));
        Assert.Equal(0, gate.Evaluate(-0.3, 1000, 1000, 650));
        Assert.Equal(1, gate.Evaluate(-0.2, 1000, 1000, 660));
    }

    [Fact]
    public void PauseOfExactly500MsDoesNotResetAccumulatedDelta()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(0, gate.Evaluate(-0.5, 1000, 1000, 0));
        Assert.Equal(1, gate.Evaluate(-0.5, 1000, 1000, 500));
    }

    [Fact]
    public void DisabledGateAlwaysReturnsZeroAndDoesNotAccumulateOrStartCooldown()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(0, gate.Evaluate(-0.5, 1000, 1000, 0, enabled: true));
        Assert.Equal(0, gate.Evaluate(-1.0, 1000, 1000, 16, enabled: false));
        Assert.Equal(0, gate.Evaluate(1.0, 0, 0, 32, enabled: false));
        Assert.Equal(0, gate.Evaluate(-0.4, 1000, 1000, 64, enabled: true));
        Assert.Equal(1, gate.Evaluate(-0.5, 1000, 1000, 80, enabled: true));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ZeroOrNonFiniteDeltaNeverTurnsOrAccumulates(double deltaY)
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(0, gate.Evaluate(-0.5, 1000, 1000, 0));
        Assert.Equal(0, gate.Evaluate(deltaY, 1000, 1000, 16));
        Assert.Equal(0, gate.Evaluate(-0.4, 1000, 1000, 32));
        Assert.Equal(1, gate.Evaluate(-0.5, 1000, 1000, 48));
    }

    [Fact]
    public void ResetClearsPendingAccumulation()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(0, gate.Evaluate(-0.5, 1000, 1000, 0));

        gate.Reset();

        Assert.Equal(0, gate.Evaluate(-0.4, 1000, 1000, 10));
        Assert.Equal(1, gate.Evaluate(-0.5, 1000, 1000, 20));
    }

    [Fact]
    public void ResetClearsCooldown()
    {
        var gate = new WheelPageTurnGate();

        Assert.Equal(1, gate.Evaluate(-1.0, 1000, 1000, 1000));
        Assert.Equal(0, gate.Evaluate(-1.0, 1000, 1000, 1010));

        gate.Reset();

        Assert.Equal(1, gate.Evaluate(-1.0, 1000, 1000, 1020));
    }

    [Fact]
    public void CustomTriggerDeltaRequiresEnoughAccumulation()
    {
        var gate = new WheelPageTurnGate(triggerDelta: 2.0);

        Assert.Equal(0, gate.Evaluate(-1.0, 1000, 1000, 0));
        Assert.Equal(0, gate.Evaluate(-0.5, 1000, 1000, 16));
        Assert.Equal(1, gate.Evaluate(-0.5, 1000, 1000, 32));
    }

    [Theory]
    [InlineData(0, 0, 0.0)]
    [InlineData(0, 10, 0.0)]
    [InlineData(5, 10, 0.5)]
    [InlineData(10, 10, 1.0)]
    [InlineData(12, 10, 1.0)]
    [InlineData(-3, 10, 0.0)]
    [InlineData(5, -1, 0.0)]
    public void RatioReturnsClampedFraction(int translated, int total, double expected)
    {
        Assert.Equal(expected, TranslationProgressFormatter.Ratio(translated, total), 10);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 10, 0)]
    [InlineData(5, 10, 50)]
    [InlineData(10, 10, 100)]
    [InlineData(12, 10, 100)]
    [InlineData(1, 3, 33)]
    [InlineData(2, 3, 67)]
    public void PercentReturnsRoundedPercentage(int translated, int total, int expected)
    {
        Assert.Equal(expected, TranslationProgressFormatter.Percent(translated, total));
    }

    [Fact]
    public void FormatDirtyTitleLeavesCleanTitleUnchanged()
    {
        Assert.Equal("Chapter One", TranslationProgressFormatter.FormatDirtyTitle("Chapter One", isDirty: false));
    }

    [Fact]
    public void FormatDirtyTitlePrefixesDirtyTitle()
    {
        Assert.Equal("• Chapter One", TranslationProgressFormatter.FormatDirtyTitle("Chapter One", isDirty: true));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    public void FormatDirtyTitleLeavesEmptyOrWhitespaceTitlesUnchanged(string name, bool isDirty)
    {
        Assert.Equal(name, TranslationProgressFormatter.FormatDirtyTitle(name, isDirty));
    }
}
