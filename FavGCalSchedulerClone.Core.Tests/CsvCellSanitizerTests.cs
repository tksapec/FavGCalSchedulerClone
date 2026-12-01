using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class CsvCellSanitizerTests
{
    [Theory]
    [InlineData("=1+1")]
    [InlineData("+SUM(A1:A2)")]
    [InlineData("-2+3")]
    [InlineData("@SUM(A1:A2)")]
    [InlineData("＝1+1")]
    [InlineData("＋SUM(A1:A2)")]
    [InlineData("－2+3")]
    [InlineData("＠SUM(A1:A2)")]
    public void NeutralizeForSpreadsheet_RestoresFormulaPrefixes(string input)
    {
        var sanitized = CsvCellSanitizer.NeutralizeForSpreadsheet(input);

        Assert.StartsWith("'", sanitized, StringComparison.Ordinal);
        Assert.Equal(input, CsvCellSanitizer.RestoreNeutralizedValue(sanitized));
    }

    [Fact]
    public void NeutralizeForSpreadsheet_PreservesLiteralApostropheBeforeFormula()
    {
        const string input = "'=1+1";

        var sanitized = CsvCellSanitizer.NeutralizeForSpreadsheet(input);

        Assert.Equal("''=1+1", sanitized);
        Assert.Equal(input, CsvCellSanitizer.RestoreNeutralizedValue(sanitized));
    }
}
