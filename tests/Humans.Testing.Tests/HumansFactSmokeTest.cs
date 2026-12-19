using Xunit;

namespace Humans.Testing.Tests;

public class HumansFactSmokeTest
{
    [HumansFact]
    public void SyncTest_DefaultTimeout_Runs() => Assert.True(true);

    [HumansFact(Timeout = 5000)]
    public void SyncTest_HigherTimeout_Runs() =>
        Assert.False(TestContext.Current.CancellationToken.IsCancellationRequested);

    [HumansFact]
    public Task AsyncTest_DefaultTimeout_Runs()
    {
        Assert.True(true);
        return Task.CompletedTask;
    }

    [HumansTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void SyncTheory_DefaultTimeout_Runs(int n) => Assert.True(n > 0);

    [HumansFact]
    public void DefaultTimeouts_AreThirtySeconds()
    {
        Assert.Equal(30000, new HumansFactAttribute().Timeout);
        Assert.Equal(30000, new HumansTheoryAttribute().Timeout);
    }

    [HumansFact]
    public void HumansFact_ZeroTimeout_IsRejected()
    {
        var ex = Assert.Throws<ArgumentException>(() => new HumansFactAttribute { Timeout = 0 });
        Assert.Contains("positive timeout", ex.Message, StringComparison.Ordinal);
    }

    [HumansFact]
    public void HumansFact_NegativeTimeout_IsRejected()
    {
        var ex = Assert.Throws<ArgumentException>(() => new HumansFactAttribute { Timeout = -1 });
        Assert.Equal("value", ex.ParamName);
    }

    [HumansFact]
    public void HumansTheory_ZeroTimeout_IsRejected()
    {
        var ex = Assert.Throws<ArgumentException>(() => new HumansTheoryAttribute { Timeout = 0 });
        Assert.Equal("value", ex.ParamName);
    }
}
