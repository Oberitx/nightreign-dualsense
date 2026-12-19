using System.Security.Cryptography;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class TelemetryActionStateTests
{
    private const ulong Player = FixtureGame.FirstPlayer;
    private const ulong Slot = Player + FixtureGame.FlaskSlotAt;
    private const ulong Inventory = Player + FixtureGame.InventoryBaseAt;
    private const ulong LeadingEntry = Player + FixtureGame.LeadingInventoryAt;
    private const ulong BoltSlots = Player + FixtureGame.BoltSlotsAt;
    private const ulong Flags = Player + FixtureGame.FlagBaseAt;

    [Theory]
    [InlineData(0, 1001, 3)]
    [InlineData(5, 1001, 0)]
    [InlineData(8, 1000, 2)]
    public void ReservedSlotReadsCurrentAmountFromEitherPartition(int step, int goods, int remaining)
    {
        var fixture = new FixtureGame(actionCandidates: true);
        var sampler = Bind(fixture);
        fixture.Advance(step);
        Assert.Equal(new(Evidence.StaticCandidate, goods, remaining, null), Read(sampler).Flask);
    }

    [Theory]
    [InlineData(Slot + 4, -1, "flaskSlotUnavailable")]
    [InlineData(Slot, -1, "flaskSlotUnavailable")]
    [InlineData(Slot + 4, 8, "flaskInventoryBoundsInvalid")]
    [InlineData(Inventory + 0x1c, -1, "flaskInventoryBoundsInvalid")]
    [InlineData(LeadingEntry, 0x40000020, "flaskEntryUnverified")]
    [InlineData(LeadingEntry + 4, 0x400003f2, "flaskEntryUnverified")]
    [InlineData(LeadingEntry + 8, -1, "flaskEntryUnverified")]
    public void UntrustedInventoryDoesNotPublishZeroOrDisturbOtherGroups(ulong address, int value, string reason)
    {
        var fixture = new FixtureGame(actionCandidates: true);
        fixture.PutInt(address, value);
        var actions = Read(Bind(fixture));
        Assert.Equal(new(Evidence.Unknown, null, null, reason), actions.Flask);
        Assert.Equal(Evidence.StaticCandidate, actions.AnimationEnd.Evidence);
        Assert.Equal(Evidence.StaticCandidate, actions.Requests.Evidence);
    }

    [Theory]
    [InlineData("count")]
    [InlineData("slot")]
    [InlineData("owner")]
    [InlineData("short")]
    public void FlaskRejectsMixedSnapshots(string input)
    {
        var fixture = new FixtureGame(actionCandidates: true);
        var sampler = Bind(fixture);
        int reads = 0;
        if (input == "short")
            fixture.ShortAt = LeadingEntry;
        else
            fixture.BeforeRead = address =>
            {
                if (address != LeadingEntry || ++reads != 2)
                    return;
                if (input == "count")
                    fixture.PutInt(LeadingEntry + 8, 2);
                else if (input == "slot")
                    fixture.PutInt(Slot + 4, 3);
                else
                    fixture.PutPointer(Slot + 0x10, FixtureGame.SecondPlayer + FixtureGame.InventoryBaseAt);
            };
        var flask = Read(sampler).Flask;
        Assert.Equal(input == "short" ? "flaskEntryReadFailed" : "flaskEntryUnstable", flask.Reason);
        Assert.Null(flask.Remaining);
    }

    [Fact]
    public void BoltStateFollowsSelectedHandsAndOnlyRejectsTheChangedByte()
    {
        var fixture = new FixtureGame(actionCandidates: true);
        var sampler = Bind(fixture);
        fixture.Advance(3);
        fixture.PutByte(BoltSlots + 2, 0);
        fixture.PutByte(BoltSlots + 1, 0);
        fixture.PutByte(BoltSlots, 1);
        var bolts = Read(sampler).BoltLoading;
        Assert.True(bolts.MainHand.Loaded);
        Assert.False(bolts.OffHand.Loaded);

        int reads = 0;
        fixture.BeforeRead = address =>
        {
            if (address == BoltSlots && ++reads == 2)
                fixture.PutByte(BoltSlots + 5, 0);
        };
        bolts = Read(sampler).BoltLoading;
        Assert.Equal(new(Evidence.Unknown, null, "boltSlotUnstable"), bolts.MainHand);
        Assert.False(bolts.OffHand.Loaded);
    }

    [Fact]
    public void AnimationMaskUsesAllEightBytesAndRequiresTheSameOwnerAndValue()
    {
        var fixture = new FixtureGame(actionCandidates: true);
        var sampler = Bind(fixture);
        fixture.PutPointer(Flags + 0x220, 0x8000000000000005);
        Assert.Equal("0x8000000000000005", Read(sampler).AnimationEnd.Mask220Hex);

        int reads = 0;
        fixture.BeforeRead = address =>
        {
            if (address == Flags + 0x220 && ++reads == 2)
                fixture.PutPointer(Flags + 0x220, 5);
        };
        Assert.Equal("candidateFieldsUnstable", Read(sampler).AnimationEnd.Reason);
        fixture.PutPointer(Flags + 8, FixtureGame.SecondPlayer);
        Assert.Equal("candidateModuleUnverified", Read(sampler).AnimationEnd.Reason);
    }

    [Fact]
    public void SupplementalDiskAndMappedChecksAreIndependent()
    {
        var fixture = new FixtureGame(actionCandidates: true);
        fixture.DiskBytes[0x200 + FixtureGame.FlaskMarker - 0x1000] ^= 0xff;
        using var stream = new MemoryStream(fixture.DiskBytes, writable: false);
        var profile = fixture.Profile with { Sha256 = Convert.ToHexString(SHA256.HashData(fixture.DiskBytes)) };
        var disk = ImageGate.Verify(stream, profile.Version, profile);
        var sampler = Assert.IsType<GameSampler>(GameSampler.Bind(disk, fixture, Evidence.StaticCandidate).Sampler);
        fixture.ShortAt = fixture.ImageBase + FixtureGame.BoltMarker;
        var actions = Read(sampler);
        Assert.Equal("diskEvidenceMismatch", actions.Flask.Reason);
        Assert.Equal("mappedAnchorMismatch", actions.BoltLoading.MainHand.Reason);
        Assert.Equal(FixtureGame.BoltMarker, Assert.Single(actions.BoltLoading.Failures!).Rva);
        Assert.Equal(Evidence.StaticCandidate, actions.AnimationEnd.Evidence);
        Assert.Equal(Evidence.StaticCandidate, actions.ThrowCounter.Evidence);
    }

    private static GameSampler Bind(FixtureGame fixture) =>
        Assert.IsType<GameSampler>(GameSampler.Bind(fixture.VerifyDisk(), fixture, Evidence.StaticCandidate).Sampler);

    private static ActionCandidatesReading Read(GameSampler sampler)
    {
        var sample = sampler.Sample();
        Assert.Equal(TelemetryIssue.None, sample.Issue);
        return Assert.IsType<ActionCandidatesReading>(sample.Values!.ActionCandidates);
    }
}
