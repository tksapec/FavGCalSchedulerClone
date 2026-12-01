using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class ThreeWayTextMergeTests
{
    [Fact]
    public void Merge_AppliesIndependentLocalAndRemoteFields()
    {
        var result = ThreeWayTextMerge.Merge(
            "base title", "local title", "base title",
            "base location", "base location", "remote location",
            "base description", "local description", "base description");

        Assert.False(result.HasConflicts);
        Assert.Equal("local title", result.Title);
        Assert.Equal("remote location", result.Location);
        Assert.Equal("local description", result.Description);
    }

    [Fact]
    public void Merge_AcceptsSameChangeMadeOnBothSides()
    {
        var result = ThreeWayTextMerge.Merge(
            "base", "shared", "shared", null, null, null, "base description", "base description", "remote description");

        Assert.False(result.HasConflicts);
        Assert.Equal("shared", result.Title);
        Assert.Equal("remote description", result.Description);
    }

    [Fact]
    public void Merge_ReportsTrueConflictAndKeepsLocalValueForReview()
    {
        var result = ThreeWayTextMerge.Merge(
            "base", "local", "remote", null, null, null, null, null, null);

        Assert.True(result.HasConflicts);
        Assert.Equal(["Title"], result.ConflictingFields);
        Assert.Equal("local", result.Title);
    }

    [Fact]
    public void Merge_UsesRemoteWhenLocalIsUnchanged()
    {
        var result = ThreeWayTextMerge.Merge("base", "base", "remote", null, null, null, null, null, null);

        Assert.False(result.HasConflicts);
        Assert.Equal("remote", result.Title);
    }
}
