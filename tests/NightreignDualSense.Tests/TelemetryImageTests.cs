using System.Buffers.Binary;
using System.Security.Cryptography;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class TelemetryImageTests
{
    [Fact]
    public void PeReaderChecksNativeX64AndSeparatesMappedFromFileBackedRanges()
    {
        var target = new FixtureGame();
        var bytes = target.DiskBytes;
        var image = Assert.IsType<PeImage>(PeImage.ParseDisk(bytes, bytes.Length));
        Assert.Equal(0x140000000ul, image.PreferredBase);
        Assert.Equal(0x4000u, image.ImageSize);
        Assert.Equal(0x200u, image.HeaderSize);
        Assert.Equal(0x240L, image.FileOffset(0x1040, 3));
        Assert.True(image.SectionAt(0x1040, 3)?.IsExecutable);
        Assert.True(image.SectionAt(0x3020, 8)?.IsWritable);
        Assert.Null(image.FileOffset(0x11ff, 2));
        Assert.Null(image.FileOffset(uint.MaxValue, 2));
        Assert.Equal(0x180, image.SectionTableEnd);
        Assert.Null(PeImage.ParseDisk(bytes.AsSpan(0, image.SectionTableEnd), bytes.Length));
        var mapped = Assert.IsType<PeImage>(PeImage.ParseMapped(bytes.AsSpan(0, image.SectionTableEnd), out var problem));
        Assert.Null(problem);
        Assert.Null(image.FirstMappingDifference(mapped, image.PreferredBase));
        // A writable section can have an in-memory tail beyond its on-disk bytes.
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x158 + 8), 0x700);
        image = Assert.IsType<PeImage>(PeImage.ParseDisk(bytes, bytes.Length));
        Assert.NotNull(image.SectionAt(0x3400, 8));
        Assert.Null(image.FileOffset(0x3400, 8));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0x3d, 0xff)]
    [InlineData(0x84, 0x4c)]
    [InlineData(0x98, 0x0b)]
    [InlineData(0x86, 97)]
    [InlineData(0x130 + 13, 0x10)] // Section overlaps its predecessor.
    [InlineData(0x158 + 20, 0xff)] // Raw section would run past the disk file.
    public void PeReaderRejectsMalformedAndUnsupportedHeaders(int offset, byte corrupt)
    {
        var fixture = new FixtureGame();
        if (offset == 0x98)
            fixture.DiskBytes[offset + 1] = 0x01;
        fixture.DiskBytes[offset] = corrupt;
        Assert.Null(PeImage.ParseDisk(fixture.DiskBytes, fixture.DiskBytes.Length));
    }

    [Fact]
    public void NoReadIsPossibleThroughTheSamplerAfterAnyDiskGateFailure()
    {
        var fixture = new FixtureGame();
        Assert.Equal(TelemetryIssue.None, fixture.VerifyDisk().Issue);
        fixture.BeforeRead = _ => throw new InvalidOperationException("An unverified fixture must never be read.");
        using var file = new MemoryStream(fixture.DiskBytes, writable: false);

        AssertDenied(ImageGate.Verify(file, new Version(0, 0, 0, 2), fixture.Profile), TelemetryIssue.UnsupportedVersion);
        AssertDenied(ImageGate.Verify(file, fixture.Profile.Version, fixture.Profile with { FileSize = file.Length + 1 }),
            TelemetryIssue.ImageSizeMismatch);
        fixture.DiskBytes[0x240] ^= 0xff;
        AssertDenied(fixture.VerifyDisk(), TelemetryIssue.FingerprintMismatch);
        string modifiedHash = Convert.ToHexString(SHA256.HashData(fixture.DiskBytes));
        AssertDenied(ImageGate.Verify(file, fixture.Profile.Version, fixture.Profile with { Sha256 = modifiedHash }),
            TelemetryIssue.DiskEvidenceMismatch);
        fixture.DiskBytes[0] = 0;
        AssertDenied(fixture.VerifyDisk(), TelemetryIssue.InvalidPe);
        Assert.Equal(0, fixture.ReadCount);
        Assert.Equal(0, fixture.IdentityCount);

        void AssertDenied(ImageVerification verification, TelemetryIssue expected)
        {
            Assert.Equal(expected, verification.Issue);
            var binding = GameSampler.Bind(verification, fixture, Evidence.Fixture);
            Assert.Equal(expected, binding.Issue);
            Assert.Null(binding.Sampler);
        }
    }

    [Theory]
    [InlineData("header")]
    [InlineData("anchor")]
    [InlineData("range")]
    [InlineData("identity")]
    public void MappedGateStopsBeforeReadingAWorldSlot(string mismatch)
    {
        var target = new FixtureGame();
        var disk = target.VerifyDisk();
        target.BeforeRead = address => Assert.NotEqual(FixtureGame.WorldSlot, address);
        TelemetryIssue expected;
        switch (mismatch)
        {
            case "header": target.ShortAt = target.ImageBase; expected = TelemetryIssue.MappedHeaderMismatch; break;
            case "anchor": target.AlterAnchor(); expected = TelemetryIssue.MappedAnchorMismatch; break;
            case "range": target.ImageSize = 0x3000; expected = TelemetryIssue.MappedRangeInvalid; break;
            default: target.Identity = TelemetryIssue.IdentityChanged; expected = TelemetryIssue.IdentityChanged; break;
        }
        var binding = GameSampler.Bind(disk, target, Evidence.Fixture);
        Assert.Equal(expected, binding.Issue);
        Assert.Null(binding.Sampler);
    }

    [Theory]
    [InlineData("anchor")]
    [InlineData("vtable")]
    [InlineData("vtableSlot")]
    public void ModifiedEquipmentEvidenceIsRejectedOnDiskAndInTheMappedImage(string mismatch)
    {
        var target = new FixtureGame();
        var disk = target.VerifyDisk();
        var image = Assert.IsType<VerifiedImage>(disk.Image);
        var type = target.Profile.Layout.Equipment!.EquipmentType;
        var slot = Assert.Single(type.AdditionalSlots);
        uint rva = mismatch switch
        {
            "anchor" => Assert.Single(target.Profile.Anchors, evidence => evidence.Name == "fixture equipment marker").Rva,
            "vtable" => type.Rva,
            _ => type.Rva + slot.Offset
        };
        long offset = Assert.IsType<long>(image.Headers.FileOffset(rva, 1));
        target.DiskBytes[(int)offset] ^= 0xff;
        var altered = target.Profile with { Sha256 = Convert.ToHexString(SHA256.HashData(target.DiskBytes)) };
        using var diskStream = new MemoryStream(target.DiskBytes, writable: false);
        Assert.Equal(TelemetryIssue.DiskEvidenceMismatch, ImageGate.Verify(diskStream, altered.Version, altered).Issue);

        var sampler = Assert.IsType<GameSampler>(GameSampler.Bind(disk, target, Evidence.Fixture).Sampler);
        Assert.NotNull(sampler.Sample().Values);
        if (mismatch == "anchor")
            target.AlterEquipmentAnchor();
        else
            target.PutPointer(target.ImageBase + rva, target.ImageBase + 0x1000);
        target.BeforeRead = address => Assert.NotEqual(FixtureGame.WorldSlot, address);
        var invalid = sampler.Sample();
        Assert.Equal(TelemetryIssue.MappedAnchorMismatch, invalid.Issue);
        Assert.True(invalid.Terminal);
        Assert.Null(invalid.Values);
        Assert.Empty(invalid.Changes);
    }

    [Fact]
    public void ReadOnlyWindowsReaderChecksTheOrdinaryTestProcessHeaderAndPreservesNativeReadErrors()
    {
        Assert.Equal(0x1010u, WindowsGame.ReaderAccess);
        using var image = ExecutableFile.Open(Environment.ProcessPath!);
        Assert.NotNull(image);
        var opened = WindowsGame.Open(image, (uint)Environment.ProcessId);
        Assert.Equal(TelemetryIssue.None, opened.Issue);
        using var target = Assert.IsType<WindowsGame>(opened.Game);
        Assert.Equal((uint)Environment.ProcessId, target.Stamp.Pid);
        Assert.Equal(TelemetryIssue.None, target.CheckIdentity());
        byte[] diskBytes = new byte[(int)Math.Min(PeImage.MaxHeaderSize, image.Stream.Length)];
        image.Stream.ReadExactly(diskBytes);
        var diskHeader = Assert.IsType<PeImage>(PeImage.ParseDisk(diskBytes, image.Stream.Length));
        byte[] window = new byte[diskHeader.SectionTableEnd];
        var read = target.Read(target.ImageBase, window);
        Assert.True(read.Complete);
        Assert.Equal((ulong)window.Length, read.Count);
        Assert.Null(read.WindowsError);
        var mapped = Assert.IsType<PeImage>(PeImage.ParseMapped(window, out _));
        Assert.True(mapped.PreferredBase == diskHeader.PreferredBase || mapped.PreferredBase == target.ImageBase);
        Assert.Null(diskHeader.FirstMappingDifference(mapped, target.ImageBase));
        uint page = (uint)Environment.SystemPageSize;
        ulong pageRounded = ((ulong)diskHeader.ImageSize + page - 1) / page * page;
        Assert.True(target.ImageSize == diskHeader.ImageSize || target.ImageSize == pageRounded);

        var denied = target.Read(0, window);
        Assert.Equal(MemoryReadStatus.Failed, denied.Status);
        Assert.Equal(0ul, denied.Count);
        Assert.True(denied.WindowsError > 0);
        var resumed = target.Read(target.ImageBase, window);
        Assert.True(resumed.Complete);
        Assert.Null(resumed.WindowsError);
        Assert.Equal(TelemetryIssue.ProcessNotFound, WindowsGame.Open(image, uint.MaxValue).Issue);
    }
}
