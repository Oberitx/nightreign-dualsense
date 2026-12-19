using System.Buffers.Binary;
using System.Security.Cryptography;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class TelemetryMappedGateTests
{
    private const int SectionTableEnd = 0x180;

    [Theory]
    [InlineData("failed", "headerReadFailed")]
    [InlineData("short", "headerReadFailed")]
    [InlineData("malformed", "headerParseFailed")]
    [InlineData("validDifference", "headerFieldMismatch")]
    public void HeaderGateIdentifiesTheFailureBehindTheSamePublicIssue(string input, string reason)
    {
        var target = new FixtureGame();
        switch (input)
        {
            case "failed":
                target.FailAt = target.ImageBase;
                target.FailureRead = new(MemoryReadStatus.Failed, 16, 299);
                break;
            case "short": target.ShortAt = target.ImageBase; break;
            case "malformed": target.PutInt(target.ImageBase, 0); break;
            case "validDifference": target.PutInt(target.ImageBase + 0x88, 101); break;
        }
        target.BeforeRead = address => Assert.NotEqual(FixtureGame.WorldSlot, address);

        var details = Reject(target, TelemetryIssue.MappedHeaderMismatch, reason);
        switch (input)
        {
            case "failed":
                Assert.Equal(MemoryReadStatus.Failed, details.ReadStatus);
                Assert.Equal(SectionTableEnd, details.ExpectedBytes);
                Assert.Equal(16ul, details.ActualBytes);
                Assert.Equal(299, details.WindowsError);
                break;
            case "short":
                Assert.Equal(MemoryReadStatus.ByteCountMismatch, details.ReadStatus);
                Assert.Equal(SectionTableEnd, details.ExpectedBytes);
                Assert.Equal((ulong)SectionTableEnd - 1, details.ActualBytes);
                Assert.Null(details.WindowsError);
                break;
            case "malformed":
                Assert.Equal("dosSignature", details.Field);
                Assert.Equal("0x5A4D", details.Expected);
                Assert.Equal("0x0", details.Observed);
                break;
            case "validDifference":
                Assert.Equal("timestamp", details.Field);
                Assert.Equal("0x64", details.Expected);
                Assert.Equal("0x65", details.Observed);
                break;
        }
    }

    [Fact]
    public void MappedGateNeedsOnlyTheVerifiedHeadersThroughTheSectionTable()
    {
        var fixture = new FixtureGame();
        var target = new HeaderWindow(fixture);
        var binding = GameSampler.Bind(fixture.VerifyDisk(), target, Evidence.Fixture);

        Assert.True(binding.Issue == TelemetryIssue.None,
            $"Gate requested {target.RequestedHeaderBytes} bytes but the complete metadata occupies {SectionTableEnd}: {binding.Issue}.");
        Assert.Equal(SectionTableEnd, target.RequestedHeaderBytes);
        Assert.NotNull(binding.Sampler);
    }

    [Fact]
    public void AClaimedLargerSectionTableDoesNotTriggerAnUnverifiedHeaderRead()
    {
        var fixture = new FixtureGame();
        fixture.PutInt(fixture.ImageBase + 0x84, 0x00048664);
        var target = new HeaderWindow(fixture);
        var result = GameSampler.Bind(fixture.VerifyDisk(), target, Evidence.Fixture);

        Assert.Equal(TelemetryIssue.MappedHeaderMismatch, result.Issue);
        Assert.Null(result.Sampler);
        Assert.Equal(SectionTableEnd, target.RequestedHeaderBytes);
        var details = Assert.IsType<MappedDetails>(result.Details);
        Assert.Equal("headerParseFailed", details.Reason);
        Assert.Equal("sectionTableEnd", details.Field);
        Assert.Equal("0x1A8", details.Observed);
    }

    [Fact]
    public void SameNameSectionsReportTheSpecificIndexAndDifferingFlags()
    {
        var target = new FixtureGame();
        const int thirdSection = 0x158;
        ulong textName = BinaryPrimitives.ReadUInt64LittleEndian(".text\0\0\0"u8);
        BinaryPrimitives.WriteUInt64LittleEndian(target.DiskBytes.AsSpan(thirdSection), textName);
        target.PutPointer(target.ImageBase + thirdSection, textName);
        var disk = VerifyModifiedFixture(target);
        Assert.NotNull(GameSampler.Bind(disk, target, Evidence.Fixture).Sampler);

        target.PutInt(target.ImageBase + thirdSection + 36, unchecked((int)0xc0000000));
        var mismatch = Reject(target, TelemetryIssue.MappedHeaderMismatch, "headerFieldMismatch", disk);
        Assert.Equal(2, mismatch.SectionIndex);
        Assert.Equal(".text", mismatch.SectionName);
        Assert.Equal("section.flags", mismatch.Field);
        Assert.Equal("0xC0000040", mismatch.Expected);
        Assert.Equal("0xC0000000", mismatch.Observed);
    }

    [Theory]
    [InlineData(0xa8, 0x1010, "entryRva", "0x1000", "0x1010")]
    [InlineData(0xdc, 0x00400000, "dllCharacteristics", "0x0", "0x40")]
    public void ValidAlternativeHeaderFieldsRemainRejected(uint offset, int value, string field, string before, string after)
    {
        var target = new FixtureGame();
        target.PutInt(target.ImageBase + offset, value);
        var mismatch = Reject(target, TelemetryIssue.MappedHeaderMismatch, "headerFieldMismatch");
        Assert.Equal(field, mismatch.Field);
        Assert.Equal(before, mismatch.Expected);
        Assert.Equal(after, mismatch.Observed);
    }

    [Theory]
    [InlineData(0x3e00u)]
    [InlineData(0x4000u)]
    public void ModuleExtentMayBeDeclaredOrRoundedWhileStoredHeaderSizeAndPreferredBaseStayExact(uint reported)
    {
        var target = new FixtureGame { ImageSize = reported };
        BinaryPrimitives.WriteUInt32LittleEndian(target.DiskBytes.AsSpan(0xd0), 0x3e00);
        target.PutInt(target.ImageBase + 0xd0, 0x3e00);
        var disk = VerifyModifiedFixture(target);
        Assert.NotEqual(disk.Image!.Headers.PreferredBase, target.ImageBase);
        var binding = GameSampler.Bind(disk, target, Evidence.Fixture);
        var sampler = Assert.IsType<GameSampler>(binding.Sampler);
        Assert.NotNull(sampler.Sample().Values);

        target.PutInt(target.ImageBase + 0xd0, 0x4000);
        var wrongSize = Reject(target, TelemetryIssue.MappedHeaderMismatch, "headerFieldMismatch", disk);
        Assert.Equal("sizeOfImage", wrongSize.Field);
        Assert.Equal("0x3E00", wrongSize.Expected);
        Assert.Equal("0x4000", wrongSize.Observed);
        Assert.Equal(reported, wrongSize.ReportedModuleSize);

        target.PutInt(target.ImageBase + 0xd0, 0x3e00);
        target.PutPointer(target.ImageBase + 0xb0, target.ImageBase);
        var wrongPreferred = Reject(target, TelemetryIssue.MappedHeaderMismatch, "headerFieldMismatch", disk);
        Assert.Equal("preferredImageBase", wrongPreferred.Field);
    }

    [Fact]
    public void DynamicImageMayRecordTheVerifiedModuleBaseButNotAnUnrelatedBase()
    {
        var target = new FixtureGame();
        BinaryPrimitives.WriteUInt16LittleEndian(target.DiskBytes.AsSpan(0xde), 0x40);
        target.PutInt(target.ImageBase + 0xdc, 0x00400000);
        var disk = VerifyModifiedFixture(target);
        target.PutPointer(target.ImageBase + 0xb0, target.ImageBase);
        var binding = GameSampler.Bind(disk, target, Evidence.Fixture);
        Assert.True(binding.Issue == TelemetryIssue.None, $"The verified, relocated module was rejected as {binding.Details}.");
        var sampler = Assert.IsType<GameSampler>(binding.Sampler);
        Assert.Equal(MappedHeaderBase.ModuleBase, sampler.HeaderBase);
        Assert.NotNull(sampler.Sample().Values);

        target.PutPointer(target.ImageBase + 0xb0, target.ImageBase + 0x1000);
        var mismatch = Reject(target, TelemetryIssue.MappedHeaderMismatch, "headerFieldMismatch", disk);
        Assert.Equal("preferredImageBase", mismatch.Field);
        Assert.Equal("module RVA 0x1000", mismatch.Observed);

        target.PutPointer(target.ImageBase + 0xb0, target.ImageBase);
        target.AlterEquipmentAnchor();
        Reject(target, TelemetryIssue.MappedAnchorMismatch, "anchorByteMismatch", disk);
    }

    [Fact]
    public void UnexpectedModuleExtentStopsBeforeTheReadAndReportsTheExpectedExtent()
    {
        var target = new FixtureGame { ImageSize = 0x4100 };
        var mismatch = Reject(target, TelemetryIssue.MappedRangeInvalid, "moduleExtentMismatch");
        Assert.Equal("moduleSize", mismatch.Field);
        Assert.Equal("0x4100", mismatch.Observed);
        Assert.Equal(0x4100u, mismatch.ReportedModuleSize);
        Assert.Equal(0, target.ReadCount);
    }

    [Theory]
    [InlineData(true, "anchorReadFailed")]
    [InlineData(false, "anchorByteMismatch")]
    public void ReportsTheNamedAnchorThatFailed(bool failRead, string reason)
    {
        var target = new FixtureGame();
        var anchor = target.Profile.Anchors[1];
        if (failRead)
        {
            target.FailAt = target.ImageBase + anchor.Rva;
            target.FailureRead = new(MemoryReadStatus.Failed, 1, 299);
        }
        else
            target.AlterEquipmentAnchor();
        var mismatch = Reject(target, TelemetryIssue.MappedAnchorMismatch, reason);
        Assert.Equal(anchor.Name, mismatch.Anchor);
        Assert.Equal(1, mismatch.AnchorIndex);
        Assert.Equal(anchor.Rva, mismatch.Rva);
        if (failRead)
        {
            Assert.Equal(MemoryReadStatus.Failed, mismatch.ReadStatus);
            Assert.Equal(3, mismatch.ExpectedBytes);
            Assert.Equal(1ul, mismatch.ActualBytes);
            Assert.Equal(299, mismatch.WindowsError);
        }
    }

    [Theory]
    [InlineData("read", "vtableReadFailed")]
    [InlineData("inImage", "vtableTargetMismatch")]
    [InlineData("outside", "vtableTargetOutsideImage")]
    public void ReportsTheVtableSlotAndOnlyRelativeTargets(string input, string reason)
    {
        var target = new FixtureGame();
        var table = target.Profile.Layout.Equipment!.EquipmentType;
        var slot = Assert.Single(table.AdditionalSlots);
        uint entry = table.Rva + slot.Offset;
        switch (input)
        {
            case "read": target.ShortAt = target.ImageBase + entry; break;
            case "inImage": target.PutPointer(target.ImageBase + entry, target.ImageBase + 0x1000); break;
            case "outside": target.PutPointer(target.ImageBase + entry, target.ImageBase + target.ImageSize); break;
        }
        var mismatch = Reject(target, TelemetryIssue.MappedAnchorMismatch, reason);
        Assert.Equal(entry, mismatch.Rva);
        Assert.Equal(table.Rva, mismatch.VtableRva);
        Assert.Equal(slot.Offset, mismatch.SlotOffset);
        Assert.Equal(slot.FunctionRva, mismatch.ExpectedTargetRva);
        Assert.Equal(input == "inImage" ? 0x1000u : (uint?)null, mismatch.ObservedTargetRva);
        if (input == "read")
        {
            Assert.Equal(MemoryReadStatus.ByteCountMismatch, mismatch.ReadStatus);
            Assert.Equal(8, mismatch.ExpectedBytes);
            Assert.Equal(7ul, mismatch.ActualBytes);
            Assert.Null(mismatch.WindowsError);
        }
    }

    private static MappedDetails Reject(FixtureGame target, TelemetryIssue issue, string reason, ImageVerification? disk = null)
    {
        target.BeforeRead = address => Assert.NotEqual(FixtureGame.WorldSlot, address);
        var binding = GameSampler.Bind(disk ?? target.VerifyDisk(), target, Evidence.Fixture);
        Assert.Equal(issue, binding.Issue);
        Assert.Null(binding.Sampler);
        var details = Assert.IsType<MappedDetails>(binding.Details);
        Assert.Equal(reason, details.Reason);
        return details;
    }

    private static ImageVerification VerifyModifiedFixture(FixtureGame target)
    {
        using var stream = new MemoryStream(target.DiskBytes, writable: false);
        var profile = target.Profile with { Sha256 = Convert.ToHexString(SHA256.HashData(target.DiskBytes)) };
        var disk = ImageGate.Verify(stream, profile.Version, profile);
        Assert.Equal(TelemetryIssue.None, disk.Issue);
        return disk;
    }

    private sealed class HeaderWindow(FixtureGame fixture) : ITelemetryTarget
    {
        public ulong ImageBase => fixture.ImageBase;
        public uint ImageSize => fixture.ImageSize;
        public int RequestedHeaderBytes { get; private set; }

        public TelemetryIssue CheckIdentity() => fixture.CheckIdentity();

        public MemoryRead Read(ulong address, Span<byte> destination)
        {
            if (address == ImageBase)
            {
                RequestedHeaderBytes = destination.Length;
                if (destination.Length > SectionTableEnd)
                    return new(MemoryReadStatus.Failed, WindowsError: 299);
            }
            return fixture.Read(address, destination);
        }
    }
}
