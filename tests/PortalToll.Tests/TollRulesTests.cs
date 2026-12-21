using PortalToll;
using Xunit;

public class TollRulesTests
{
    private static double Never() => 0.0;

    [Fact]
    public void Loss_UpRoundsAgainstPlayer()
    {
        Assert.Equal(3, TollRules.Loss(5, 0.5f, 0, Rounding.Up, Never));
        Assert.Equal(1, TollRules.Loss(1, 0.5f, 0, Rounding.Up, Never));
        Assert.Equal(10, TollRules.Loss(20, 0.5f, 0, Rounding.Up, Never));
    }

    [Fact]
    public void Loss_Down_Nearest()
    {
        Assert.Equal(2, TollRules.Loss(5, 0.5f, 0, Rounding.Down, Never));
        Assert.Equal(3, TollRules.Loss(5, 0.5f, 0, Rounding.Nearest, Never));
        Assert.Equal(2, TollRules.Loss(5, 0.3f, 0, Rounding.Nearest, Never));
    }

    [Fact]
    public void Loss_Random()
    {
        Assert.Equal(2, TollRules.Loss(5, 0.5f, 0, Rounding.Random, () => 0.9));
        Assert.Equal(3, TollRules.Loss(5, 0.5f, 0, Rounding.Random, () => 0.1));
    }

    [Fact]
    public void Loss_FreeAllowance()
    {
        Assert.Equal(3, TollRules.Loss(10, 0.5f, 4, Rounding.Up, Never));
        Assert.Equal(0, TollRules.Loss(3, 0.5f, 4, Rounding.Up, Never));
    }

    [Fact]
    public void Take_SpillsFromPocketsIntoBackpack()
    {
        Assert.Equal(new[] { 4, 3, 3 }, TollRules.Take(10, new[] { 4, 3, 20 }));
    }

    [Fact]
    public void Take_LossLargerThanStacks()
    {
        Assert.Equal(new[] { 4, 3 }, TollRules.Take(50, new[] { 4, 3 }));
    }

    [Fact]
    public void CanPass_RestrictedInPockets_Passes()
    {
        Assert.True(TollRules.CanPass(new[] { new Carried { Restricted = true } }, BackpackMode.Toll));
    }

    [Fact]
    public void CanPass_ForbiddenInBackpack_Blocks()
    {
        var items = new[] { new Carried { InBackpack = true, Forbidden = true } };
        Assert.False(TollRules.CanPass(items, BackpackMode.Toll));
        Assert.False(TollRules.CanPass(items, BackpackMode.Ignore));
    }

    [Fact]
    public void CanPass_AlteredItem_Blocks()
    {
        var items = new[] { new Carried { Altered = true } };
        Assert.False(TollRules.CanPass(items, BackpackMode.Toll));
        Assert.False(TollRules.CanPass(items, BackpackMode.Block));
        Assert.False(TollRules.CanPass(items, BackpackMode.Ignore));
    }

    [Fact]
    public void CanPass_BlockMode_RestrictedInBackpack_Blocks()
    {
        var items = new[] { new Carried { InBackpack = true, Restricted = true } };
        Assert.False(TollRules.CanPass(items, BackpackMode.Block));
        Assert.True(TollRules.CanPass(items, BackpackMode.Toll));
    }

    [Fact]
    public void CanPass_IgnoreMode_SupportedBackpackPasses()
    {
        var items = new[] { new Carried { Altered = true, IsSupportedBackpack = true } };
        Assert.True(TollRules.CanPass(items, BackpackMode.Ignore));
    }

    [Fact]
    public void Tolls_IgnoreMode_SkipsOnlyBackpackContents()
    {
        Assert.False(TollRules.Tolls(new Carried { InBackpack = true, Restricted = true }, BackpackMode.Ignore));
        Assert.True(TollRules.Tolls(new Carried { Restricted = true }, BackpackMode.Ignore));
        Assert.True(TollRules.Tolls(new Carried { InBackpack = true, Restricted = true }, BackpackMode.Toll));
        Assert.True(TollRules.Tolls(new Carried { InBackpack = true, Restricted = true }, BackpackMode.Block));
    }

    [Fact]
    public void CanPass_IgnoreMode_ForbiddenInsideSupportedBackpack_Blocks()
    {
        var items = new[] { new Carried { Altered = true, IsSupportedBackpack = true }, new Carried { InBackpack = true, Forbidden = true } };
        Assert.False(TollRules.CanPass(items, BackpackMode.Ignore));
    }
}
