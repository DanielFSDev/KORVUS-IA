using Korvus.Casino;
using Xunit;

namespace Korvus.Tests;

public sealed class CasinoChipProfitTests
{
    [Theory]
    [InlineData(1_000, 1_000, "1k")]
    [InlineData(5_000, 5_000, "5k")]
    [InlineData(25_000, 25_000, "25k")]
    [InlineData(50_000, 50_000, "50k")]
    [InlineData(100_000, 100_000, "100k")]
    [InlineData(0, 1_000, "1k")]
    [InlineData(-5_000, 1_000, "1k")]
    [InlineData(10_000, 1_000, "1k")]
    public void NormalizeAndLabel_SupportsExpectedChipTiers(int input, int expectedNormalized, string expectedLabel)
    {
        Assert.Equal(expectedNormalized, CasinoSettings.NormalizeSimulationChipValue(input));
        Assert.Equal(expectedLabel, CasinoDisplayText.FormatChipLabel(input));
    }

    [Fact]
    public void CasinoSettings_CloneAndNormalize_PreserveSimulationChipValue()
    {
        var s = new CasinoSettings { SimulationChipValue = 25_000 };
        s.Normalize();
        Assert.Equal(25_000, s.SimulationChipValue);

        var clone = s.Clone();
        Assert.Equal(25_000, clone.SimulationChipValue);

        clone.SimulationChipValue = 999;
        clone.Normalize();
        Assert.Equal(1_000, clone.SimulationChipValue);
    }

    [Theory]
    [InlineData(0, 1_000, "$0", "$0")]
    [InlineData(1, 1_000, "+$1k", "+$1.000")]
    [InlineData(-4, 5_000, "-$20k", "-$20.000")]
    [InlineData(10, 25_000, "+$250k", "+$250.000")]
    [InlineData(25, 50_000, "+$1,25M", "+$1.250.000")]
    [InlineData(20, 100_000, "+$2M", "+$2.000.000")]
    [InlineData(-15, 100_000, "-$1,5M", "-$1.500.000")]
    public void FormatChipMoney_FormatsCompactAndExactValues(
        int units,
        int chipValue,
        string expectedCompact,
        string expectedExact)
    {
        Assert.Equal((long)units * chipValue, CasinoDisplayText.ComputeChipMoney(units, chipValue));
        Assert.Equal(expectedCompact, CasinoDisplayText.FormatChipMoney(units, chipValue));
        Assert.Equal(expectedExact, CasinoDisplayText.FormatChipMoneyExact(units, chipValue));
    }

    [Theory]
    [InlineData(3_000, 1_000, 3_000)]
    [InlineData(3_000, 5_000, 15_000)]
    [InlineData(-2_000, 25_000, -50_000)]
    [InlineData(500, 50_000, 25_000)]
    [InlineData(12_000, 100_000, 1_200_000)]
    public void ScalePaperBase1kProfit_ScalesLinearlyWithChipTier(int profitBase1k, int chipValue, long expectedMoney)
    {
        Assert.Equal(expectedMoney, CasinoDisplayText.ScalePaperBase1kProfit(profitBase1k, chipValue));
    }
}
