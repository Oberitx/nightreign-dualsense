using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class TelemetrySamplerTests
{
    [Theory]
    [InlineData("worldMissing", (int)TelemetryIssue.RootUnavailable)]
    [InlineData("playerMissing", (int)TelemetryIssue.LocalPlayerUnavailable)]
    [InlineData("worldUnaligned", (int)TelemetryIssue.InvalidPointer)]
    [InlineData("worldOutOfRange", (int)TelemetryIssue.InvalidPointer)]
    [InlineData("playerIntoImage", (int)TelemetryIssue.InvalidPointer)]
    [InlineData("playerType", (int)TelemetryIssue.ObjectTypeMismatch)]
    [InlineData("dataSlotEmpty", (int)TelemetryIssue.InvalidSlot)]
    [InlineData("dataOwnerWrong", (int)TelemetryIssue.InvalidSlot)]
    [InlineData("shortRead", (int)TelemetryIssue.MemoryReadFailed)]
    [InlineData("apiReadFailed", (int)TelemetryIssue.MemoryReadFailed)]
    [InlineData("invalidVitals", (int)TelemetryIssue.InvalidVitals)]
    public void InvalidOrPartialChainsDoNotPublishValues(string scenario, int issue)
    {
        var target = new FixtureGame();
        var sampler = Bound(target);
        ulong values = FixtureGame.FirstPlayer + FixtureGame.DataAt + FixtureGame.ValueAt;
        switch (scenario)
        {
            case "worldMissing": target.PutPointer(FixtureGame.WorldSlot, 0); break;
            case "playerMissing": target.PutPointer(FixtureGame.World + FixtureGame.LocalAt, 0); break;
            case "worldUnaligned": target.PutPointer(FixtureGame.WorldSlot, FixtureGame.World + 1); break;
            case "worldOutOfRange": target.PutPointer(FixtureGame.WorldSlot, ulong.MaxValue - 7); break;
            case "playerIntoImage": target.PutPointer(FixtureGame.World + FixtureGame.LocalAt, target.ImageBase); break;
            case "playerType": target.PutPointer(FixtureGame.FirstPlayer, target.ImageBase + 0x2020); break;
            case "dataSlotEmpty": target.PutPointer(FixtureGame.FirstPlayer + FixtureGame.BagBaseAt, 0); break;
            case "dataOwnerWrong": target.PutPointer(FixtureGame.FirstPlayer + FixtureGame.DataAt + 8, FixtureGame.SecondPlayer); break;
            case "shortRead": target.ShortAt = values; break;
            case "apiReadFailed": target.FailAt = values; break;
            case "invalidVitals": target.PutInt(values, 602); break;
        }
        var sample = sampler.Sample();
        Assert.Equal((TelemetryIssue)issue, sample.Issue);
        Assert.Null(sample.Values);
        Assert.Empty(sample.Changes);
    }

    [Fact]
    public void FieldArithmeticCannotOverflowIntoAnotherPointerRange()
    {
        Assert.False(MemoryView.TryField(ulong.MaxValue - 7, 12, 8, 8, out _));
        Assert.False(MemoryView.TryField(0x00007ffffffff000, 0x1000, 8, 8, out _));
        Assert.False(MemoryView.TryField(FixtureGame.FirstPlayer, uint.MaxValue, 4, 4, out _));
        Assert.False(MemoryView.TryField(FixtureGame.FirstPlayer, 3, 8, 8, out _));
        Assert.True(MemoryView.TryField(FixtureGame.FirstPlayer, FixtureGame.BagAt, 8, 8, out var pointer));
        Assert.Equal(FixtureGame.FirstPlayer + FixtureGame.BagAt, pointer);
    }

    [Fact]
    public void APlayerSwitchDuringTheReadDiscardsTheWholeObservation()
    {
        var target = new FixtureGame();
        var sampler = Bound(target);
        Assert.NotNull(sampler.Sample().Values);
        target.BeforeRead = address =>
        {
            if (address == FixtureGame.FirstPlayer + FixtureGame.DataAt + FixtureGame.ValueAt)
                target.PutPointer(FixtureGame.World + FixtureGame.LocalAt, FixtureGame.SecondPlayer);
        };
        var raced = sampler.Sample();
        Assert.Equal(TelemetryIssue.InconsistentRead, raced.Issue);
        Assert.Null(raced.Values);
        Assert.Equal(1, raced.Epoch);
        target.BeforeRead = null;
        target.Advance(10);
        var baseline = sampler.Sample();
        Assert.Equal(430, baseline.Values!.Vitals.Hp.Current);
        Assert.Empty(baseline.Changes);
    }

    [Theory]
    [InlineData((int)TelemetryIssue.ProcessExited)]
    [InlineData((int)TelemetryIssue.IdentityChanged)]
    public void IdentityRecheckedAfterTheSampleCanTerminateAndCannotReattach(int issue)
    {
        var target = new FixtureGame();
        var sampler = Bound(target);
        Assert.NotNull(sampler.Sample().Values);
        target.BeforeRead = address =>
        {
            if (address == FixtureGame.FirstPlayer + FixtureGame.DataAt + FixtureGame.ValueAt)
                target.Identity = (TelemetryIssue)issue;
        };
        var invalid = sampler.Sample();
        Assert.True(invalid.Terminal);
        Assert.Null(invalid.Values);
        Assert.Equal((TelemetryIssue)issue, invalid.Issue);
        target.Identity = TelemetryIssue.None;
        target.BeforeRead = null;
        int reads = target.ReadCount;
        Assert.Equal((TelemetryIssue)issue, sampler.Sample().Issue);
        Assert.Equal(reads, target.ReadCount);
    }

    [Fact]
    public void ImageChangesShrinkTheSessionWithoutAnotherFieldRead()
    {
        var target = new FixtureGame();
        var sampler = Bound(target);
        Assert.NotNull(sampler.Sample().Values);
        target.AlterAnchor();
        target.BeforeRead = address => Assert.NotEqual(FixtureGame.WorldSlot, address);
        var invalid = sampler.Sample();
        Assert.Equal(TelemetryIssue.MappedAnchorMismatch, invalid.Issue);
        Assert.True(invalid.Terminal);
        Assert.Empty(invalid.Changes);
    }

    [Fact]
    public void AClockGapResetsTheEdgeBaseline()
    {
        var target = new FixtureGame();
        var sampler = Bound(target);
        Assert.NotNull(sampler.Sample().Values);
        var gap = sampler.MissedWindow();
        Assert.Equal(TelemetryIssue.CadenceGap, gap.Issue);
        Assert.Equal(1, gap.Epoch);
        target.Advance(2);
        var restarted = sampler.Sample();
        Assert.True(restarted.Values!.Actions.Guard.Active);
        Assert.Empty(restarted.Changes);
    }

    [Fact]
    public void FixtureShowsTypedStateAndActionEdgesOnlyAcrossConsecutiveValidSamples()
    {
        var target = new FixtureGame();
        var sampler = Bound(target);
        var initial = At(0);
        Assert.Empty(initial.Changes);
        Assert.Equal(new ResourceReading(600, 600, 600), initial.Values!.Vitals.Hp);
        Assert.Equal(1001, initial.Values.Equipment.MainHandId);
        Assert.Equal(HandStance.OneHanded, initial.Values.Equipment.Stance);
        Assert.False(initial.Values.Actions.Guard.Requested);
        Assert.False(initial.Values.Actions.Guard.Active);
        var request = At(1);
        Assert.True(request.Values!.Actions.Guard.Requested);
        Assert.False(request.Values.Actions.Guard.Active);
        Assert.Contains(request.Changes, edge => edge.Field == "actions.guard.requested" && Equals(edge.After, true));
        Assert.Contains(request.Changes, edge => edge.Field == "vitals.hp.current" && Equals(edge.After, 580));
        var guard = At(2);
        Assert.Contains(guard.Changes, edge => edge.Field == "actions.guard.active" && Equals(edge.After, true));
        var bow = At(3);
        Assert.Contains(bow.Changes, edge => edge.Field == "equipment.stance" && Equals(edge.After, HandStance.TwoHandedMain));
        Assert.True(bow.Values!.Actions.Bow.Active);
        Assert.True(At(4).Values!.Actions.Roll.Requested);
        var roll = At(5);
        Assert.True(roll.Values!.Actions.Roll.Active);
        Assert.True(roll.Values.Actions.Drink.Requested);
        Assert.False(roll.Values.Actions.Drink.Active);
        var gap = At(6);
        Assert.Equal(TelemetryIssue.RootUnavailable, gap.Issue);
        Assert.Equal(1, gap.Epoch);
        var returned = At(7);
        Assert.Equal(Evidence.Unknown, returned.Values!.Actions.Drink.Evidence);
        Assert.Empty(returned.Changes);
        var drink = At(8);
        Assert.True(drink.Values!.Actions.Drink.Active);
        Assert.DoesNotContain(drink.Changes, edge => edge.Field == "actions.drink.active");
        Assert.Equal(TelemetryIssue.RootChanged, At(9).Issue);
        var replacement = At(10);
        Assert.Null(replacement.Values!.Equipment.OffHandId);
        Assert.Equal(2, replacement.Epoch);
        Assert.Empty(replacement.Changes);
        Assert.Contains(At(11).Changes, edge => edge.Field == "actions.bow.active" && Equals(edge.After, false));

        SampleReading At(int step)
        {
            target.Advance(step);
            return sampler.Sample();
        }
    }

    [Fact]
    public void RawActionRequestReadsDoNotInventEquipmentOrNamedActions()
    {
        var target = new FixtureGame(rawRequestOnly: true);
        var sampler = Bound(target, Evidence.StaticCandidate);
        Assert.Empty(sampler.Sample().Changes);
        target.Advance(2);
        var observed = sampler.Sample();
        var actions = observed.Values!.Actions;
        Assert.Equal(Evidence.StaticCandidate, observed.Values.Vitals.Evidence);
        Assert.Equal(Evidence.Unknown, observed.Values.Equipment.Evidence);
        Assert.Equal("layoutUnverified", observed.Values.Equipment.Reason);
        Assert.Equal("0x0000000000000003", actions.RawRequests.PrimaryMaskHex);
        Assert.Equal(0x800u, actions.RawRequests.RawStatus);
        Assert.Equal(Evidence.Unknown, actions.Guard.Evidence);
        Assert.Null(actions.Guard.Requested);
        Assert.Null(actions.Guard.Active);
        Assert.Contains(observed.Changes, item => item.Field == "actions.rawRequests.primaryMaskHex");
        Assert.DoesNotContain(observed.Changes, item => item.Field.StartsWith("actions.guard", StringComparison.Ordinal));

        target.PutPointer(FixtureGame.FirstPlayer + 0x1200 + 0x50, 0);
        var noRequests = sampler.Sample();
        Assert.NotNull(noRequests.Values);
        Assert.Equal(Evidence.Unknown, noRequests.Values.Actions.RawRequests.Evidence);
        Assert.Null(noRequests.Values.Actions.RawRequests.PrimaryMaskHex);
    }

    private static GameSampler Bound(FixtureGame target, Evidence grade = Evidence.Fixture) =>
        Assert.IsType<GameSampler>(GameSampler.Bind(target.VerifyDisk(), target, grade).Sampler);
}
