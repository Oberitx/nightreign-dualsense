using System.Security.Cryptography;
using System.Text.Json;
using NightreignDualSense.Telemetry;
using NightreignDualSense.Companion;

namespace NightreignDualSense.Tests;

public sealed class TelemetryExtensionTests
{
    private const ulong Player = FixtureGame.FirstPlayer;
    private const ulong MainId = Player + FixtureGame.AssemblyBaseAt + FixtureGame.GearRowAt + 4;
    private const ulong OffId = MainId - 4;
    private const ulong Data = FixtureGame.ParamData;
    private const ulong Index = FixtureGame.ParamIndex;
    private const ulong Descriptors = FixtureGame.ParamDescriptors;
    private const ulong Rows = FixtureGame.ParamRows;
    private const ulong MainRowMotion = Rows + FixtureGame.ParamRowSize + 0xe7;
    private const ulong MainRowType = Rows + FixtureGame.ParamRowSize + 0x1a6;
    private const ulong Context = Player + FixtureGame.RequestContextAt;
    private const ulong Requests = Player + FixtureGame.RequestBaseAt;

    private const ulong Skill = Player + FixtureGame.SkillAt;
    private const ulong Hero = Player + FixtureGame.PlayerDataBaseAt + 0xc7;

    [Fact]
    public void OnlyMappedHeroGetterBodyMayDiffer()
    {
        var fixture = new FixtureGame(actionCandidates: true);
        var profile = fixture.Profile;
        var trace = profile.ActionTrace!;
        var table = profile.Layout.PlayerVtable with { AdditionalSlots = [new(0x178, 0x1170)] };
        uint slot = table.Rva + 0x178;
        var disk = fixture.DiskBytes;
        BitConverter.GetBytes(0x140001170UL).CopyTo(disk, 0x400 + (int)slot - 0x2000);
        fixture.PutPointer(fixture.ImageBase + slot, fixture.ImageBase + 0x1170);
        var getter = new CalibrationAnchor(130, "getter", 0x1170, 20, Convert.ToHexString(SHA256.HashData(disk[0x370..0x384])));
        profile = profile with { ActionTrace = trace with { Tables = [.. trace.Tables, table], Anchors = [.. trace.Anchors, getter] } };
        VerifiedImage Verify() => ImageGate.Verify(new MemoryStream(disk), profile.Version,
            profile with { Sha256 = Convert.ToHexString(SHA256.HashData(disk)) }).Image!;
        var image = Verify();
        var mapped = new MappedGame(image, fixture);
        using var log = new StringWriter();
        var reader = new ActionCandidateReader(mapped, image, Evidence.StaticCandidate, log);
        ActionCandidatesReading Read() => reader.Read(Player, Player + FixtureGame.BagBaseAt,
            EquipmentReader.Read(mapped.Memory, profile.Layout.Equipment, Player, Evidence.StaticCandidate));
        fixture.PutByte(fixture.ImageBase + 0x1170, 0xe9);
        fixture.PutPointer(fixture.ImageBase + slot, 0);
        Assert.Equal("mappedAnchorMismatch", Read().Requests.Reason);
        fixture.PutPointer(fixture.ImageBase + slot, fixture.ImageBase + 0x1170);
        Assert.Empty(log.ToString());
        for (byte id = 1; id <= 10; id++)
        {
            fixture.PutByte(Hero, id);
            var action = Read();
            Assert.Equal(Evidence.StaticCandidate, action.Requests.Evidence);
            Assert.Equal(new HeroReading(Evidence.StaticCandidate, id, null), action.Hero);
            Assert.Equal(Evidence.StaticCandidate, action.Skill!.Evidence);
        }
        Assert.Equal(ActionCandidateReader.GetterInfo + Environment.NewLine, log.ToString());
        disk[0x370] = 0xe9;
        Assert.Null(Verify().ActionTrace);
    }

    [Fact]
    public void HeroIdAcceptsOnlyKnownValuesAndMarksUnselected()
    {
        var fixture = new FixtureGame(actionCandidates: true);
        var sampler = Bind(fixture);
        for (byte id = 0; id <= 11; id++)
        {
            fixture.PutByte(Hero, id);
            var hero = Sample(sampler).ActionCandidates!.Hero;
            Assert.Equal(id switch
            {
                0 => new HeroReading(Evidence.StaticCandidate, 0, "heroUnselected"),
                11 => new HeroReading(Evidence.Unknown, null, "heroIdInvalid"),
                _ => new HeroReading(Evidence.StaticCandidate, id, null)
            }, hero);
        }
    }

    [Theory]
    [InlineData(0, 0, 25, 100, false, 7, false, 25)]
    [InlineData(1, 0, 25, 100, true, 0, false, 25)]
    [InlineData(2, 0, 0, 0, false, 7, true, 100)]
    [InlineData(0, 1, 0, 0, true, 7, false, 0)]
    [InlineData(16, 2, 100, 100, true, 0, true, 100)]
    public void SkillDerivesReadinessAndCooldown(byte flags, byte charges, float ult, float max,
        bool ready, float remaining, bool ultReady, float percent)
    {
        var fixture = new FixtureGame(actionCandidates: true);
        fixture.PutByte(Skill + 0x30, flags);
        fixture.PutByte(Skill + 0x31, 7);
        fixture.PutByte(Skill + 0x20, charges);
        fixture.PutInt(Skill + 0x14, BitConverter.SingleToInt32Bits(ult));
        fixture.PutInt(Skill + 0x18, BitConverter.SingleToInt32Bits(max));
        Assert.Equal(new SkillReading(Evidence.StaticCandidate, 1100, ult, max, 0.5f, percent, ultReady,
            charges, 2, 1, 3, 10, 12, remaining, ready, $"0x{flags:x2}", "0x07"),
            Sample(Bind(fixture)).ActionCandidates!.Skill);
    }

    [Theory]
    [InlineData(0x10, -2)]
    [InlineData(0x14, 101)]
    [InlineData(0x18, 100001)]
    [InlineData(0x1c, float.NaN)]
    [InlineData(0x20, 100)]
    [InlineData(0x21, 100)]
    [InlineData(0x22, 100)]
    [InlineData(0x24, 121)]
    [InlineData(0x28, -1)]
    [InlineData(0x2c, float.PositiveInfinity)]
    public void SkillRejectsInvalidFields(uint offset, float value)
    {
        var fixture = new FixtureGame(actionCandidates: true);
        if (offset is >= 0x20 and <= 0x22)
            fixture.PutByte(Skill + offset, (byte)value);
        else
            fixture.PutInt(Skill + offset, offset == 0x10 ? (int)value : BitConverter.SingleToInt32Bits(value));
        Assert.Equal(new SkillReading(Evidence.Unknown, Reason: "skillValuesInvalid"),
            Sample(Bind(fixture)).ActionCandidates!.Skill);
    }

    [Fact]
    public void SkillAndHeroRejectTornReads()
    {
        var fixture = new FixtureGame(actionCandidates: true);
        int skills = 0, heroes = 0;
        fixture.BeforeRead = address =>
        {
            if (address == Skill + 0x10 && ++skills == 2)
                fixture.PutByte(Skill + 0x31, 2);
            if (address == Hero - 3 && ++heroes == 2)
                fixture.PutByte(Hero, 2);
        };
        var action = Sample(Bind(fixture)).ActionCandidates!;
        Assert.Equal("candidateFieldsUnstable", action.Skill!.Reason);
        Assert.Equal("heroUnstable", action.Hero!.Reason);
    }

    [Theory]
    [InlineData(0xc8)]
    [InlineData(0xf8)]
    [InlineData(0xfc)]
    public void ComboHoldChangesDoNotDiscardStableFields(uint offset)
    {
        var fixture = new FixtureGame(actionCandidates: true);
        fixture.Advance(4);
        var sampler = Bind(fixture);
        var before = Sample(sampler).ActionCandidates!.Requests;
        var expected = offset switch
        {
            0xc8 => before with { HoldTriSec = null },
            0xf8 => before with { HoldSkillSec = null },
            _ => before with { HoldUltSec = null }
        };
        int reads = 0;
        fixture.BeforeRead = address =>
        {
            if (address == Requests + 0x18 && ++reads == 2)
                fixture.PutInt(Requests + offset, 0);
        };
        Assert.Equal(expected, Sample(sampler).ActionCandidates!.Requests);
        fixture.PutInt(Requests + offset, BitConverter.SingleToInt32Bits(float.NaN));
        Assert.Equal(expected, Sample(sampler).ActionCandidates!.Requests);
    }

    // Synthetic WEP_TYPE values exercise production lookup. Independent name/class sources: docs/vanilla.md.
    [Theory]
    [InlineData(1750000, 1, "dagger")]
    [InlineData(3750000, 5, "greatsword")]
    [InlineData(11110000, 21, "hammer")]
    [InlineData(30750000, 65, "smallShield")]
    [InlineData(32170000, 69, "greatshield")]
    [InlineData(34070000, 61, "sacredSeal")]
    [InlineData(41020000, 51, "bow")]
    [InlineData(43110000, 55, "crossbow")]
    public void VanillaReferenceRowsRequireAnExactIndexAndIndependentType(int id, int type, string expected)
    {
        var fixture = new FixtureGame(weaponClasses: true);
        // Replace the highest sorted key, whose descriptor is physically third.
        fixture.PutInt(Index + 5 * 8, id);
        fixture.PutInt(Descriptors + 2 * FixtureGame.ParamDescriptorSize, id);
        const ulong field = Rows + 2 * FixtureGame.ParamRowSize + 0x1a6;
        fixture.PutU16(field, (ushort)type);
        fixture.PutInt(MainId, id);
        var sampler = Bind(fixture);
        var values = Sample(sampler);
        Assert.Equal(expected, Classes(values).MainHand.Category);
        var exact = Plan(values);
        Assert.Equal(type switch
        {
            1 => WeaponClass.VeryLight, 5 => WeaponClass.Heavy, 21 => WeaponClass.Medium,
            65 or 69 => WeaponClass.Shield, 61 => WeaponClass.Seal,
            51 => WeaponClass.Bow, 55 => WeaponClass.Crossbow, _ => WeaponClass.Unknown
        }, exact.Weapon);
        Assert.Equal(type is 65 or 69, exact.Right.IsNormal);

        fixture.PutInt(MainId, id + 2);
        var variant = Sample(sampler);
        Assert.Equal(id, Classes(variant).MainHand.BaseWeaponId);
        Assert.Equal(expected, Classes(variant).MainHand.Category);
        Assert.Equal(exact.Right, Plan(variant).Right);

        fixture.PutInt(MainId, id + 100);
        Assert.Equal("weaponRowMissing", Classes(Sample(sampler)).MainHand.Reason);
        fixture.PutInt(MainId, id);
        fixture.PutU16(field, 57);
        var conflict = Sample(sampler);
        Assert.Equal("glintstoneStaff", Classes(conflict).MainHand.Category);
        Assert.Equal(WeaponClass.Staff, Plan(conflict).Weapon);

        fixture.PutPointer(fixture.ImageBase + fixture.Profile.WeaponTrace!.Layout.FileType.Rva + 8, 0);
        var failed = Sample(sampler);
        Assert.Equal("mappedAnchorMismatch", Classes(failed).MainHand.Reason);
        Assert.Equal(WeaponClass.Unknown, Plan(failed).Weapon);

        static TriggerPlan Plan(GameReading game) => Loadout.Read(game.Equipment, Evidence.StaticCandidate)
            .Plan(Evidence.StaticCandidate, game.Vitals.Stamina, game.Equipment.WeaponClasses);
    }

    [Theory]
    [InlineData(1000, 1000, 50, "lightBow")]
    [InlineData(1001, 1000, 50, "lightBow")]
    [InlineData(1002, 1000, 50, "lightBow")]
    [InlineData(2199, 2100, 65, "smallShield")]
    [InlineData(2402, 2400, 55, "crossbow")]
    public void ExactFirstMiddleAndLastKeysResolveAcrossReinforcement(int id, int baseId, int wepType, string category)
    {
        var fixture = new FixtureGame(weaponClasses: true);
        fixture.PutInt(MainId, id);
        var values = Sample(Bind(fixture));
        Assert.Equal(id, values.Equipment.MainHandId);
        var reading = Classes(values).MainHand;
        Assert.Equal(baseId, reading.BaseWeaponId);
        Assert.Equal<int?>(wepType, reading.WepType);
        Assert.Equal(category, reading.Category);
        Assert.Equal(EquipmentState.Present, reading.State);
        Assert.NotEqual<int?>(wepType, reading.MotionCategory);
    }

    [Theory]
    [InlineData(12, 0)]
    [InlineData(1102, 1100)]
    [InlineData(2600, 2600)]
    [InlineData(0x0ffffffe, 268435400)]
    public void MissingRowsNeverFallBackToANearbyId(int id, int baseId)
    {
        var fixture = new FixtureGame(weaponClasses: true);
        fixture.PutInt(MainId, id);
        var hands = Classes(Sample(Bind(fixture)));
        Assert.Equal(WeaponClassReading.Unknown(baseId, "weaponRowMissing"), hands.MainHand);
        Assert.Equal("smallShield", hands.OffHand.Category);
    }

    [Fact]
    public void LoaderMayIndexFewerIdsThanThePhysicalRowCount()
    {
        var fixture = new FixtureGame(weaponClasses: true);
        fixture.PutInt(Data - 0x0c, FixtureGame.ParamRowCount - 1);
        fixture.PutInt(Descriptors + 2 * 24, 2300);
        fixture.PutInt(Index + 5 * 8, -1);
        fixture.PutInt(Index + 5 * 8 + 4, FixtureGame.ParamRowCount);
        var classes = Classes(Sample(Bind(fixture)));
        Assert.Equal("lightBow", classes.MainHand.Category);
        Assert.Equal("smallShield", classes.OffHand.Category);
    }

    [Fact]
    public void EmptyAndUnrecognizedTypeRetainDistinctStates()
    {
        var fixture = new FixtureGame(weaponClasses: true);
        fixture.PutInt(MainId, -1);
        fixture.PutInt(OffId, 2302);
        var hands = Classes(Sample(Bind(fixture)));
        Assert.Equal(new(Evidence.StaticCandidate, EquipmentState.Empty, null, null, null, null, null), hands.MainHand);
        Assert.Equal(new(Evidence.StaticCandidate, EquipmentState.Unknown, 2300, 0xa55a, 14, "unknown", "unrecognizedWepType", -128, 3, 456),
            hands.OffHand);
    }

    [Theory]
    [InlineData(91)]
    [InlineData(96)]
    public void UnverifiedExtendedTypesStayUnknown(ushort type)
    {
        Assert.Null(WeaponClassReader.WeaponCategoryName(type));
        var fixture = new FixtureGame(weaponClasses: true);
        fixture.PutU16(MainRowType, type);
        var hand = Classes(Sample(Bind(fixture))).MainHand;
        Assert.Equal("unknown", hand.Category);
        Assert.Equal("unrecognizedWepType", hand.Reason);
    }

    [Theory]
    [InlineData(0, "none")]
    [InlineData(51, "bow")]
    [InlineData(53, "greatbow")]
    [InlineData(56, "ballista")]
    [InlineData(57, "glintstoneStaff")]
    [InlineData(61, "sacredSeal")]
    [InlineData(67, "mediumShield")]
    [InlineData(69, "greatshield")]
    [InlineData(88, "handToHand")]
    [InlineData(89, "perfumeBottle")]
    [InlineData(90, "thrustingShield")]
    [InlineData(92, "backhandBlade")]
    [InlineData(93, "lightGreatsword")]
    [InlineData(94, "greatKatana")]
    [InlineData(95, "beastClaw")]
    public void WeptypeNamesUseTheTwoByteParameterField(int rawType, string name)
    {
        var fixture = new FixtureGame(weaponClasses: true);
        fixture.PutU16(MainRowType, (ushort)rawType);
        var hands = Classes(Sample(Bind(fixture)));
        Assert.Equal<int?>(rawType, hands.MainHand.WepType);
        Assert.Equal<int?>(10, hands.MainHand.MotionCategory);
        Assert.Equal(name, hands.MainHand.Category);
    }

    [Theory]
    [InlineData(0x02, 0, 0x30, 12)]
    [InlineData(0x03, 0, 0x40, 12)]
    [InlineData(0x04, 0, 0x40, 12)]
    [InlineData(0x04, 2, 0x40, 24)]
    [InlineData(0x05, 0, 0x40, 12)]
    [InlineData(0x85, 2, 0x40, 24)]
    public void DescriptorBranchesUseTheNativeHeaderOffsets(int format, int flags, int start, int width)
    {
        var fixture = new FixtureGame(weaponClasses: true);
        fixture.PutByte(Data + 0x2d, (byte)format);
        fixture.PutByte(Data + 0x2e, (byte)flags);
        if ((format & 0x7f) < 5)
        {
            ReadOnlySpan<byte> inlineType = "EQUIP_PARAM_WEAPON_ST\0"u8;
            for (int i = 0; i < inlineType.Length; i++)
                fixture.PutByte(Data + 0x0c + (uint)i, inlineType[i]);
        }
        else if (width == 12)
            fixture.PutInt(Data + 0x0c, FixtureGame.ParamTypeOffset);

        int[] physicalIds = [1200, 1000, 2400, 2100, 2300, 2200];
        for (int i = 0; i < physicalIds.Length; i++)
        {
            ulong descriptor = Data + (uint)(start + i * width);
            int offset = (int)(Rows - Data) + i * FixtureGame.ParamRowSize;
            fixture.PutInt(descriptor, physicalIds[i]);
            if (width == 12)
                fixture.PutInt(descriptor + 4, offset);
            else
                fixture.PutPointer(descriptor + 8, (uint)offset);
        }

        var hands = Classes(Sample(Bind(fixture)));
        Assert.Equal("lightBow", hands.MainHand.Category);
        Assert.Equal("smallShield", hands.OffHand.Category);
    }

    [Theory]
    [InlineData(Data - 0x10, uint.MaxValue, "paramHeaderMismatch")]
    [InlineData(Data - 0x0c, 7ul, "paramHeaderMismatch")]
    [InlineData(Data - 0x0c, 5ul, "paramIndexSentinelMismatch")]
    [InlineData(Index + FixtureGame.ParamRowCount * 8, 0ul, "paramIndexSentinelMismatch")]
    [InlineData(Data + 0x10, 0ul, "paramTypeOffsetInvalid")]
    [InlineData(Data + 0x10, ulong.MaxValue, "paramTypeOffsetInvalid")]
    [InlineData(Data + FixtureGame.ParamTypeOffset, 0ul, "paramTypeMismatch")]
    [InlineData(Descriptors + 8, 0ul, "paramRowOutOfBounds")]
    [InlineData(Descriptors + 8, ulong.MaxValue, "paramRowOutOfBounds")]
    [InlineData(Descriptors + 8, FixtureGame.ParamTypeOffset - 2ul, "paramRowOutOfBounds")]
    [InlineData(Descriptors + 8, FixtureGame.ParamTypeOffset - FixtureGame.ParamRowSize, "paramRowsOverlap")]
    public void BadHeaderOrRowSpansOnlyInvalidateWeaponClasses(ulong address, ulong overwritten, string reason)
    {
        var fixture = new FixtureGame(weaponClasses: true, actionCandidates: true);
        fixture.PutPointer(address, overwritten);
        var sample = Sample(Bind(fixture));
        Assert.Equal(1001, sample.Equipment.MainHandId);
        Assert.Equal(600, sample.Vitals.Hp.Current);
        Assert.NotNull(sample.Actions.RawRequests.PrimaryMaskHex);
        Assert.Equal("0x0000000000000200", sample.ActionCandidates!.Requests.Context!.MaskHex);
        Assert.Equal(WeaponClassReading.Unknown(1000, reason), Classes(sample).MainHand);
    }

    [Theory]
    [InlineData(Index + 8, 999, "paramIndexUnsorted")]
    [InlineData(Index + 8, 1000, "paramIndexUnsorted")]
    [InlineData(Index + 4, -1, "paramRowIndexInvalid")]
    [InlineData(Index + 4, 6, "paramRowIndexInvalid")]
    [InlineData(Descriptors + 24, 1001, "paramRowIdMismatch")]
    public void BadSortedIndexRejectsEvenWhenARequestedKeyWouldBeFound(ulong address, int value, string reason)
    {
        var fixture = new FixtureGame(weaponClasses: true);
        fixture.PutInt(address, value);
        Assert.Equal(reason, Classes(Sample(Bind(fixture))).MainHand.Reason);
    }

    [Theory]
    [InlineData(FixtureGame.ParamRepository, 0ul, "repositoryTypeMismatch")]
    [InlineData(FixtureGame.ParamRepository + 0x80, 9ul, "resourceCapacityInvalid")]
    [InlineData(FixtureGame.ParamRepository + 0x88, 0ul, "paramResourceUnavailable")]
    [InlineData(FixtureGame.ParamRepository + 0x88, ulong.MaxValue, "resourcePointerInvalid")]
    [InlineData(FixtureGame.ParamResource, 0ul, "resourceTypeMismatch")]
    [InlineData(FixtureGame.ParamResource + 0x78, 5ul, "resourceKindMismatch")]
    [InlineData(FixtureGame.ParamResource + 0x80, 0ul, "paramFileUnavailable")]
    [InlineData(FixtureGame.ParamResource + 0x80, 0x00007ffffffffff8ul, "paramFilePointerInvalid")]
    [InlineData(FixtureGame.ParamFile, 0ul, "paramFileTypeMismatch")]
    [InlineData(FixtureGame.ParamFile + 0x78, ulong.MaxValue, "paramExtentInvalid")]
    [InlineData(FixtureGame.ParamFile + 0x80, 0ul, "paramDataUnavailable")]
    [InlineData(FixtureGame.ParamFile + 0x80, 0x00007ffffffffff0ul, "paramExtentInvalid")]
    public void EachUntrustedPointerOrTypeFailsLocally(ulong address, ulong overwritten, string reason)
    {
        var fixture = new FixtureGame(weaponClasses: true);
        fixture.PutPointer(address, overwritten);
        var values = Sample(Bind(fixture));
        Assert.Equal(1001, values.Equipment.MainHandId);
        Assert.Equal(reason, Classes(values).MainHand.Reason);
    }

    [Theory]
    [InlineData(FixtureGame.ParamRepository, "repositoryReadFailed")]
    [InlineData(FixtureGame.ParamResource + 0x78, "resourceReadFailed")]
    [InlineData(FixtureGame.ParamFile + 0x78, "paramFileReadFailed")]
    [InlineData(Data - 0x10, "paramHeaderReadFailed")]
    [InlineData(Index, "paramIndexOrderReadFailed")]
    [InlineData(MainRowMotion, "weaponRowReadFailed")]
    public void ShortReadsNeverPublishAPartialClass(ulong address, string reason)
    {
        var fixture = new FixtureGame(weaponClasses: true) { ShortAt = address };
        var hands = Classes(Sample(Bind(fixture)));
        Assert.Equal(reason, hands.MainHand.Reason);
        Assert.Null(hands.MainHand.WepType);
        if (address == MainRowMotion)
            Assert.Equal("smallShield", hands.OffHand.Category);
    }

    private sealed class LargeParams : ITelemetryTarget
    {
        public readonly FixtureGame Fixture = new(weaponClasses: true);
        private const ulong Start = 0x400000000;
        private const ulong Payload = Start + 16;
        private readonly byte[] bytes;
        public ulong Order { get; }
        public ulong DescriptorStart => Payload + 64;
        public ulong? FailAt { get; set; }
        public bool Short { get; set; }
        public ulong ImageBase => Fixture.ImageBase;
        public uint ImageSize => Fixture.ImageSize;
        public TelemetryIssue CheckIdentity() => Fixture.CheckIdentity();

        public LargeParams(ushort count)
        {
            int rows = 64 + count * 24;
            int name = rows + count * FixtureGame.ParamRowSize;
            int size = name + 32;
            int order = (size + 15) & ~15;
            Order = Payload + (uint)order;
            bytes = new byte[16 + order + (count + 1) * 8];
            Fixture.PutPointer(FixtureGame.ParamFile + 0x78, (ulong)size);
            Fixture.PutPointer(FixtureGame.ParamFile + 0x80, Payload);
            void Put(int offset, int value) => BitConverter.TryWriteBytes(bytes.AsSpan(16 + offset), value);
            Put(-16, size);
            Put(-12, count);
            Put(8, 6 | count << 16);
            Put(0x10, name);
            Put(0x2c, 0x028500);
            "EQUIP_PARAM_WEAPON_ST\0"u8.CopyTo(bytes.AsSpan(16 + name));
            for (int i = 0; i < count; i++)
            {
                int row = rows + i * FixtureGame.ParamRowSize;
                Put(64 + i * 24, i);
                Put(72 + i * 24, row);
                Put(order + i * 8, i);
                Put(order + i * 8 + 4, i);
                Put(row + 0x1a6, i == 1000 ? 50 : 65);
            }
            Put(order + count * 8, -1);
            Put(order + count * 8 + 4, count);
        }

        public MemoryRead Read(ulong address, Span<byte> destination)
        {
            Assert.InRange(destination.Length, 1, PeImage.MaxHeaderSize);
            if (address == FailAt)
                return Short ? new(MemoryReadStatus.Complete, (ulong)destination.Length - 1)
                    : new(MemoryReadStatus.Failed, 0, 299);
            if (address < Start || address - Start >= (ulong)bytes.Length)
                return Fixture.Read(address, destination);
            bytes.AsSpan((int)(address - Start), destination.Length).CopyTo(destination);
            return new(MemoryReadStatus.Complete, (ulong)destination.Length);
        }
    }

    [Theory]
    [InlineData(3000)]
    [InlineData(8200)]
    public void LargeWideTablesRespectNativeReadLimit(ushort count)
    {
        var target = new LargeParams(count);
        var sampler = GameSampler.Bind(target.Fixture.VerifyDisk(), target, Evidence.StaticCandidate).Sampler!;
        var classes = Classes(Sample(sampler));
        Assert.Equal("lightBow", classes.MainHand.Category);
        Assert.Equal("smallShield", classes.OffHand.Category);
    }

    [Theory]
    [InlineData(3000, "descriptors", "paramIndexDescriptorsReadFailed", 6464, false)]
    [InlineData(8200, "order", "paramIndexOrderReadFailed", 72, false)]
    [InlineData(8200, "order", "paramIndexOrderReadFailed", 72, true)]
    [InlineData(3000, "entry", "paramIndexEntryReadFailed", 8, false)]
    public void IndexFailureIsSpecificAndDoesNotPublishPartialData(ushort count, string site, string reason,
        int expected, bool partial)
    {
        var target = new LargeParams(count) { Short = partial };
        var image = target.Fixture.VerifyDisk().Image!;
        var mapped = new MappedGame(image, target);
        using var log = new StringWriter();
        var reader = new WeaponClassReader(mapped, image.WeaponTrace, Evidence.StaticCandidate, log);
        var equipment = EquipmentReader.Read(mapped.Memory, image.Profile.Layout.Equipment, Player, Evidence.StaticCandidate).Values;
        target.FailAt = site switch
        {
            "order" => target.Order + 65536,
            "descriptors" => target.DescriptorStart + 65536,
            _ => target.Order + 1000 * 8
        };
        var result = reader.Read(equipment);
        Assert.Equal(reason, result.MainHand.Reason);
        Assert.Null(result.MainHand.WepType);
        if (site == "entry")
            Assert.Equal(reason, reader.Read(equipment).MainHand.Reason);
        target.FailAt = null;
        var next = reader.Read(equipment);
        if (site == "entry")
            Assert.Equal("lightBow", next.MainHand.Category);
        else
            Assert.Equal("paramIndexUnverified", next.MainHand.Reason);
        var line = Assert.Single(log.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith($"INFO ParamIndex read failed (site={site}, status={(partial ? "ByteCountMismatch" : "Failed")}, ", line);
        Assert.Contains($"offset={(site == "entry" ? 0 : 65536)}, expected={expected}, actual={(partial ? expected - 1 : 0)}, winErr={(partial ? 0 : 299)}, rows={count}, indexCount={count}, descSize=24,", line);
        Assert.Equal(line, PreflightCommand.SafeError(line));
        Assert.DoesNotContain("0x", line);
    }

    [Fact]
    public void ExternalRangeIsCheckedBeforeReadingAnyChunk()
    {
        var target = new FixtureGame();
        var memory = new MemoryView(target, target.ImageBase, target.ImageSize);
        int reads = target.ReadCount;
        Assert.True(memory.ReadExternalDetailed(0, [], out var empty, out int offset));
        Assert.True(empty.Complete);
        Assert.Equal(0, offset);
        var bytes = new byte[65537];
        Assert.False(memory.ReadExternalDetailed(target.ImageBase - 65536, bytes, out var failure, out offset));
        Assert.Equal(MemoryReadStatus.OutOfRange, failure.Status);
        Assert.Equal(0, offset);
        Assert.False(memory.ReadExternal(ulong.MaxValue - 1, bytes));
        Assert.Equal(reads, target.ReadCount);
        Assert.Equal(0x1010u, WindowsGame.ReaderAccess);
    }

    [Fact]
    public void CachedIndexIsNotScannedAgainAndMatchedDescriptorsAreRechecked()
    {
        var fixture = new FixtureGame(weaponClasses: true);
        var sampler = Bind(fixture);
        int wholeDescriptorReads = 0;
        fixture.BeforeRead = address =>
        {
            if (address == Descriptors)
                wholeDescriptorReads++;
        };
        Assert.Equal("lightBow", Classes(Sample(sampler)).MainHand.Category);
        Assert.Equal("lightBow", Classes(Sample(sampler)).MainHand.Category);
        Assert.Equal(1, wholeDescriptorReads);
        fixture.PutPointer(Descriptors + 24 + 8, Rows - Data);
        var changed = Classes(Sample(sampler));
        Assert.Equal("paramIndexChanged", changed.MainHand.Reason);
        Assert.Null(changed.MainHand.WepType);
    }

    [Theory]
    [InlineData(false, "paramBindingChanged")]
    [InlineData(true, "weaponRowUnstable")]
    public void BindingOrWeaponTypeChangeDuringTheReadIsDiscarded(bool changeRow, string reason)
    {
        var fixture = new FixtureGame(weaponClasses: true);
        var sampler = Bind(fixture);
        var initial = Classes(Sample(sampler));
        Assert.Equal("lightBow", initial.MainHand.Category);
        int reads = 0;
        fixture.BeforeRead = address =>
        {
            if (address != MainRowMotion || ++reads != 2)
                return;
            if (changeRow)
                fixture.PutU16(MainRowType, 53);
            else
                fixture.PutPointer(FixtureGame.ParamResource + 0x80, 0);
        };
        var changed = Classes(Sample(sampler));
        Assert.Equal(reason, changed.MainHand.Reason);
        Assert.Null(changed.MainHand.WepType);
    }

    [Fact]
    public void OptionalDiskEvidenceCanFailWithoutFailingTheCoreOrOtherTrace()
    {
        var fixture = new FixtureGame(weaponClasses: true, actionCandidates: true);
        fixture.DiskBytes[0x200 + FixtureGame.WeaponMarker - 0x1000] ^= 0xff;
        using var stream = new MemoryStream(fixture.DiskBytes, writable: false);
        var disk = ImageGate.Verify(stream, fixture.Profile.Version,
            fixture.Profile with { Sha256 = Convert.ToHexString(SHA256.HashData(fixture.DiskBytes)) });
        Assert.Equal(TelemetryIssue.None, disk.Issue);
        Assert.Null(disk.Image!.WeaponTrace);
        Assert.NotNull(disk.Image.ActionTrace);
        fixture.BeforeRead = address => Assert.NotEqual(fixture.ImageBase + FixtureGame.ParamRootRva, address);
        var values = Sample(GameSampler.Bind(disk, fixture, Evidence.StaticCandidate).Sampler!);
        Assert.Equal("diskEvidenceMismatch", Classes(values).MainHand.Reason);
        Assert.Equal(1001, values.Equipment.MainHandId);
        Assert.Equal(Evidence.StaticCandidate, values.ActionCandidates!.Requests.Evidence);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MappedExtensionAnchorAndVtableFailuresAreIndependentOfTheCore(bool vtable)
    {
        var fixture = new FixtureGame(weaponClasses: true, actionCandidates: true);
        var sampler = Bind(fixture);
        ulong root = fixture.ImageBase + FixtureGame.ParamRootRva;
        fixture.BeforeRead = address => Assert.NotEqual(root, address);
        var fileType = fixture.Profile.WeaponTrace!.Layout.FileType;
        if (vtable)
            fixture.PutPointer(fixture.ImageBase + fileType.Rva + 8, fixture.ImageBase + 0x1058);
        else
            fixture.ShortAt = fixture.ImageBase + FixtureGame.WeaponMarker;

        var sample = Sample(sampler);
        var classes = Classes(sample);
        Assert.Equal(1001, sample.Equipment.MainHandId);
        Assert.Equal("mappedAnchorMismatch", classes.MainHand.Reason);
        Assert.Equal(vtable ? "vtableTargetMismatch" : "anchorReadFailed", Assert.Single(classes.Failures!).Reason);
        Assert.Equal(Evidence.StaticCandidate, sample.ActionCandidates!.ThrowCounter.Evidence);
    }

    [Fact]
    public void FileTypeDiagnosticRequiresExplicitMappedWeaponTrace()
    {
        Assert.Null(TelemetryOptions.Parse(["--diagnose-file-type"]));
        Assert.Null(TelemetryOptions.Parse(["--check-image", "--weapon-classes", "--diagnose-file-type"]));
        Assert.True(TelemetryOptions.Parse(["--fixture", "--weapon-classes", "--diagnose-file-type"])!.DiagnoseFileType);
        var file = NightreignBuild.TelemetryTrace(true, true).WeaponTrace!.Layout.FileType;
        Assert.Equal(0x32ec918u, file.Rva + 8);
        Assert.Contains(new VtableSlot(8, 0x12ff60), file.AdditionalSlots);
    }

    // The small fixture PE uses RVA 0x1050. Model the production slot only after its disk gate.
    private static ImageVerification DestructorDisk(FixtureGame fixture)
    {
        var disk = fixture.VerifyDisk();
        var image = disk.Image!;
        var trace = image.WeaponTrace!;
        var evidence = trace.Evidence;
        var slots = evidence.VtableEntries.Select(slot => slot.TableRva == trace.Layout.FileType.Rva && slot.SlotOffset == 8
            ? slot with { FunctionRva = 0x12ff60 } : slot).ToArray();
        return disk with { Image = image with { WeaponTrace = trace with { Evidence = evidence with { VtableEntries = slots } } } };
    }

    [Fact]
    public void ExternalDestructorPreservesCompanionTriggersAndPairedL1()
    {
        var fixture = new FixtureGame(calibration: true, weaponClasses: true, actionCandidates: true);
        fixture.PutPointer(fixture.ImageBase + fixture.Profile.WeaponTrace!.Layout.FileType.Rva + 8, 0x7ff400056240);
        fixture.PutU16(MainRowType, 7);
        fixture.PutU16(Rows + 3 * FixtureGame.ParamRowSize + 0x1a6, 7);
        var sampler = GameSampler.Bind(DestructorDisk(fixture), fixture, Evidence.StaticCandidate, requireMenu: true).Sampler!;
        var equipment = Sample(sampler).Equipment;
        Assert.Null(equipment.WeaponClasses!.Failures);
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        long now = 0;
        CompanionDecision Step(ulong mask = 0, bool swing = false)
        {
            now += 40 * Monotonic.Millisecond;
            return policy.Observe(CompanionPolicyTests.Reading(mask: mask, equipment: equipment, swing: swing),
                new(GameplayState.Active, true, 0, 0), now, now);
        }
        Step();
        var plan = Step(4).Triggers;
        Assert.Equal(TriggerSetting.Resistance(4, 3), plan.Left);
        Assert.Equal(TriggerSetting.Vibration(6, 5, 60), plan.Right);
        Assert.Contains(CueKind.HeavyAttackColossal, Step(swing: true).Cues!);
    }

    [Fact]
    public void DiskRejectsReplacedDestructorEvenWithMatchingHash()
    {
        var fixture = new FixtureGame(weaponClasses: true);
        var disk = fixture.DiskBytes;
        var file = fixture.Profile.WeaponTrace!.Layout.FileType;
        disk[0x400 + file.Rva + 8 - 0x2000] ^= 1;
        var result = ImageGate.Verify(new MemoryStream(disk), fixture.Profile.Version,
            fixture.Profile with { Sha256 = Convert.ToHexString(SHA256.HashData(disk)) });
        Assert.Null(result.Image!.WeaponTrace);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExternalDestructorRequiresAllOtherEvidenceAndReportsOnce(bool diagnose)
    {
        var fixture = new FixtureGame(weaponClasses: true);
        var image = DestructorDisk(fixture).Image!;
        var mapped = new MappedGame(image, fixture, diagnose);
        var trace = image.WeaponTrace!;
        var file = trace.Layout.FileType;
        ulong table = fixture.ImageBase + file.Rva;
        fixture.PutPointer(table + 8, 0x7ff400056240);
        using var log = new StringWriter();
        var reader = new WeaponClassReader(mapped, trace, Evidence.StaticCandidate, log);
        WeaponClassesReading Read() => reader.Read(EquipmentReader.Read(mapped.Memory,
            image.Profile.Layout.Equipment, Player, Evidence.StaticCandidate).Values);
        Assert.NotNull(mapped.CheckGroup(trace.Evidence with { }));
        foreach (ulong invalid in new[] { 0ul, image.Headers.PreferredBase + 0x12ff60, fixture.ImageBase + file.FirstFunction, ulong.MaxValue })
        {
            fixture.PutPointer(table + 8, invalid);
            Assert.Equal("mappedAnchorMismatch", Read().MainHand.Reason);
        }
        int reads = 0;
        fixture.PutPointer(table + 8, 0x7ff400056240);
        fixture.BeforeRead = address =>
        {
            if (address == table + 8 && ++reads == 2)
                fixture.PutPointer(address, 0x7ff400056250);
        };
        Assert.Equal("mappedAnchorMismatch", Read().MainHand.Reason);
        fixture.BeforeRead = null;
        fixture.PutPointer(table, 0x7ff400056240);
        Assert.Equal("mappedAnchorMismatch", Read().MainHand.Reason);
        fixture.PutPointer(table, fixture.ImageBase + file.FirstFunction);
        fixture.ShortAt = fixture.ImageBase + FixtureGame.WeaponMarker;
        Assert.Equal("mappedAnchorMismatch", Read().MainHand.Reason);
        fixture.ShortAt = null;
        fixture.PutByte(Data + FixtureGame.ParamTypeOffset, 0);
        Assert.Equal("paramTypeMismatch", Read().MainHand.Reason);
        Assert.Empty(log.ToString());
        fixture.PutByte(Data + FixtureGame.ParamTypeOffset, (byte)'E');
        Assert.Equal("lightBow", Read().MainHand.Category);
        Assert.Null(Read().Failures);
        Assert.Equal(WeaponClassReader.DestructorInfo + Environment.NewLine, log.ToString());
    }

    [Theory]
    [InlineData("zero", "NullPointer")]
    [InlineData("preferred", "PreferredBaseExpected")]
    [InlineData("outside", "OtherOutsideImage")]
    [InlineData("inside", "WrongInImage")]
    [InlineData("short", "NoStableRead")]
    [InlineData("shortRepeat", "NoStableRead")]
    [InlineData("changed", "NoStableRead")]
    [InlineData("disabled", null)]
    public void SecondFileSlotRejectsWarmCacheUntilFreshEvidence(string mode, string? expected)
    {
        var fixture = new FixtureGame(weaponClasses: true, actionCandidates: true);
        var disk = fixture.VerifyDisk();
        var sampler = Assert.IsType<GameSampler>(GameSampler.Bind(disk, fixture, Evidence.StaticCandidate,
            diagnoseFileType: expected != null).Sampler);
        var file = fixture.Profile.WeaponTrace!.Layout.FileType;
        var second = Assert.Single(file.AdditionalSlots);
        Assert.Equal(8u, second.Offset);
        ulong slot = fixture.ImageBase + file.Rva + second.Offset;
        ulong correct = fixture.ImageBase + second.FunctionRva;
        int scans = 0, reads = 0;
        fixture.BeforeRead = address =>
        {
            if (address == Descriptors)
                scans++;
        };
        Assert.Equal("lightBow", Classes(Sample(sampler)).MainHand.Category);
        Assert.Equal(1, scans);
        fixture.PutPointer(slot, mode switch
        {
            "preferred" => disk.Image!.Headers.PreferredBase + second.FunctionRva,
            "outside" => ulong.MaxValue,
            "inside" => fixture.ImageBase + file.FirstFunction,
            _ => 0ul
        });
        fixture.BeforeRead = address =>
        {
            Assert.NotEqual(fixture.ImageBase + FixtureGame.ParamRootRva, address);
            Assert.NotEqual(ulong.MaxValue, address);
            if (address != slot)
                return;
            reads++;
            if (mode == "short" || (mode == "shortRepeat" && reads == 2))
                fixture.ShortAt = slot;
            if (mode == "changed" && reads == 2)
                fixture.PutPointer(slot, correct);
        };
        var sample = Sample(sampler);
        var hands = Classes(sample);
        Assert.Equal(1001, sample.Equipment.MainHandId);
        Assert.Equal(EquipmentState.Present, sample.Equipment.OffHandStatus.State);
        Assert.Equal("mappedAnchorMismatch", hands.MainHand.Reason);
        Assert.Equal("mappedAnchorMismatch", hands.OffHand.Reason);
        Assert.Equal(Evidence.StaticCandidate, sample.ActionCandidates!.ThrowCounter.Evidence);
        var failure = Assert.Single(hands.Failures!);
        Assert.Equal(8u, failure.SlotOffset);
        Assert.Equal(file.Rva + 8, failure.Rva);
        Assert.Equal(expected, failure.SlotObservation?.ToString());
        Assert.Null(failure.ObservedTargetRva);
        Assert.Equal(mode is "short" or "disabled" ? 1 : 2, reads);
        if (expected == null)
            Assert.DoesNotContain("SlotObservation", JsonSerializer.Serialize(failure));

        fixture.ShortAt = null;
        fixture.PutPointer(slot, correct);
        fixture.BeforeRead = address =>
        {
            if (address == Descriptors)
                scans++;
        };
        var recovered = Classes(Sample(sampler));
        Assert.Equal("lightBow", recovered.MainHand.Category);
        Assert.Equal("smallShield", recovered.OffHand.Category);
        Assert.Equal(2, scans);
    }

    [Fact]
    public void CoreHeaderStillBlocksBothExtensions()
    {
        var fixture = new FixtureGame(weaponClasses: true, actionCandidates: true);
        fixture.PutInt(fixture.ImageBase, 0);
        fixture.BeforeRead = address => Assert.Equal(fixture.ImageBase, address);
        var binding = GameSampler.Bind(fixture.VerifyDisk(), fixture, Evidence.StaticCandidate);
        Assert.Equal(TelemetryIssue.MappedHeaderMismatch, binding.Issue);
        Assert.Null(binding.Sampler);
    }

    [Fact]
    public void ActionAnchorFailureLeavesWeaponAndExistingRawRequestsAvailable()
    {
        var fixture = new FixtureGame(weaponClasses: true, actionCandidates: true)
        {
            FailAt = 0x160000000 + FixtureGame.ActionMarker,
        };
        var sampler = Bind(fixture);
        fixture.BeforeRead = address => Assert.NotEqual(Requests + 0x18, address);
        var sample = Sample(sampler);
        Assert.Equal("lightBow", Classes(sample).MainHand.Category);
        Assert.Equal(Evidence.Fixture, sample.Actions.RawRequests.Evidence);
        var actions = sample.ActionCandidates!;
        Assert.Equal("mappedAnchorMismatch", actions.Requests.Reason);
        Assert.Equal(FixtureGame.ActionMarker, Assert.Single(actions.Failures!).Rva);
    }

    [Fact]
    public void ActionValuesAreRawAndMissingReferencesHaveLocalReasons()
    {
        var fixture = new FixtureGame(actionCandidates: true);
        var sampler = Bind(fixture);
        fixture.Advance(4);
        var sample = Sample(sampler);
        Assert.Null(sample.Equipment.WeaponClasses);
        var actions = sample.ActionCandidates!;
        Assert.Equal(new(Evidence.StaticCandidate, 2, 100, null), actions.ThrowCounter);
        Assert.Equal("0x0008000000000000", actions.ActionFlags.Mask58Hex);
        Assert.Equal(new(Evidence.StaticCandidate, 7, 2, "0x0000000000000200", null), actions.Requests.Context);

        fixture.PutInt(Player + FixtureGame.ThrowBaseAt + 0x10, 3);
        fixture.PutPointer(Player + FixtureGame.FlagBaseAt + 8, FixtureGame.SecondPlayer);
        fixture.PutPointer(Requests + 0x68, Context - 1);
        actions = Sample(sampler).ActionCandidates!;
        Assert.Equal("throwCounterValuesInvalid", actions.ThrowCounter.Reason);
        Assert.Equal("candidateModuleUnverified", actions.ActionFlags.Reason);
        Assert.Equal(Evidence.StaticCandidate, actions.Requests.Evidence);
        Assert.Equal("requestContextBoundsInvalid", actions.Requests.Context!.Reason);
    }

    [Theory]
    [InlineData("short", "requestContextReadFailed")]
    [InlineData("race", "requestContextUnstable")]
    [InlineData("duplicate", "requestContextAmbiguous")]
    public void RequestVectorReadFailureNeverPublishesAHeldMask(string input, string reason)
    {
        var fixture = new FixtureGame(actionCandidates: true);
        var sampler = Bind(fixture);
        switch (input)
        {
            case "short":
                fixture.ShortAt = Context;
                break;
            case "race":
                int reads = 0;
                fixture.BeforeRead = address =>
                {
                    if (address == Context && ++reads == 2)
                        fixture.PutPointer(Context + 24, 0x400);
                };
                break;
            case "duplicate":
                fixture.PutInt(Context, 7);
                break;
        }

        var context = Sample(sampler).ActionCandidates!.Requests.Context!;
        Assert.Null(context.MaskHex);
        Assert.Equal(reason, context.Reason);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task FixtureUsesIndependentOptInFieldsAndTheOriginalSchema(bool weapons, bool actions)
    {
        List<string> args = ["--fixture", "--samples", "1", "--rate-hz", "120"];
        if (weapons)
            args.Add("--weapon-classes");
        if (actions)
            args.Add("--action-candidates");
        var options = Assert.IsType<TelemetryOptions>(TelemetryOptions.Parse([.. args]));
        using var output = new StringWriter();
        Assert.Equal(0, await TelemetryCommand.RunFixtureAsync(options, output, CancellationToken.None));
        string[] lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        using var start = JsonDocument.Parse(lines[0]);
        using var sample = JsonDocument.Parse(lines[1]);
        Assert.Equal(TelemetryCommand.Schema, start.RootElement.GetProperty("schema").GetString());
        var record = sample.RootElement;
        Assert.Equal(weapons || actions, start.RootElement.TryGetProperty("extensions", out _));
        Assert.Equal(weapons, record.GetProperty("equipment").TryGetProperty("weaponClasses", out _));
        Assert.Equal(actions, record.TryGetProperty("actionCandidates", out _));
        Assert.Equal(weapons || actions, record.TryGetProperty("sampleWorkUs", out _));
        Assert.Equal("fixture", record.GetProperty("actions").GetProperty("bow").GetProperty("evidence").GetString());
    }

    [Fact]
    public void LogAndCompanionUseSeparateProbeSets()
    {
        var profile = NightreignBuild.TelemetryTrace(true, true);
        var action = profile.ActionTrace!;
        var ids = action.Anchors.Concat(profile.WeaponTrace!.Anchors).Select(a => a.Index).Where(i => i >= 103);
        Assert.Equal(Enumerable.Range(103, 39).Concat([144, 145, 147, 148, 149]), ids.Order());
        var modules = action.Layout.Modules!;
        foreach (var probe in new[] { modules.HitStop, modules.Magic, modules.TimeAct, modules.SwordArts, modules.Skill })
            Assert.Contains(probe.Type, action.Tables);
        var live = NightreignBuild.CompanionTrace.ActionTrace!;
        foreach (var definition in new[] { action, live })
        {
            Assert.Contains(definition.Anchors, a => a is { Index: 130, Rva: 0x66c320, Size: 20 });
            Assert.Contains(definition.Tables, t => t.Rva == profile.Layout.PlayerVtable.Rva
                && t.AdditionalSlots.Contains(new VtableSlot(0x178, 0x66c320)));
        }
        Assert.Null(live.Layout.Modules);
        Assert.True(live.Layout.ExtendedRequests);
        Assert.Equal(modules.Skill, live.Layout.Skill);
        Assert.Contains(modules.Skill.Type, live.Tables);
        Assert.Equal(modules.Magic, live.Layout.Magic);
        Assert.Equal(modules.SwordArts, live.Layout.SwordArts);
        Assert.DoesNotContain(modules.HitStop.Type, live.Tables);
        Assert.DoesNotContain(modules.TimeAct.Type, live.Tables);
        Assert.Equal(Enumerable.Range(108, 9).Concat(Enumerable.Range(121, 5))
            .Concat(Enumerable.Range(130, 12)).Concat([144, 145, 147, 148, 149]),
            live.Anchors.Select(a => a.Index).Where(i => i >= 103).Order());
        Assert.False(NightreignBuild.CompanionTrace.WeaponTrace!.Layout.IncludeCapabilities);
    }

    [Fact]
    public void NewFieldsRoundTripAndMissingOrNullFieldsRemainUnknown()
    {
        var fixture = new FixtureGame(weaponClasses: true, actionCandidates: true);
        var sample = Sample(Bind(fixture));
        var json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };
        var node = JsonSerializer.SerializeToNode(sample, json)!;
        var actions = node["actionCandidates"]!.Deserialize<ActionCandidatesReading>(json)!;
        const Evidence grade = Evidence.StaticCandidate;
        Assert.Equal(new(grade, "0x0000000000000000", 1, sample.ActionCandidates!.Requests.Context, null,
            "0x0000001000000008", "0x0000000000000002", 0.25f, 0.5f, 0.75f, 1f, 1.25f, 0.5f, 0.75f), actions.Requests);
        Assert.Equal("0x00000060", actions.ActionFlags.Flags30Hex);
        Assert.Equal(new(grade, 0.025f, 0.05f, 0.008f, 0.016f, 3, 123, 2, 1, null), actions.HitStop);
        Assert.Equal(new(grade, 42, -1, null), actions.MagicState);
        Assert.Equal(new(grade, 8, 9, 429045000, 17, 1, null), actions.TimeAct);
        Assert.Equal(new(grade, 12, true, null), actions.SwordArts);
        var weapon = node["equipment"]!["weaponClasses"]!["mainHand"]!;
        Assert.Equal(new(grade, EquipmentState.Present, 1000, 50, 10, "lightBow", null, -128, 3, 456),
            weapon.Deserialize<WeaponClassReading>(json));

        var a = node["actionCandidates"]!.AsObject();
        foreach (var key in new[] { "hitStop", "timeAct", "magicState", "swordArts", "hero", "skill" })
            Assert.True(a.Remove(key));
        foreach (var key in new[] { "prevHeldMaskHex", "releaseMaskHex", "holdR1Sec", "holdR2Sec", "holdL1Sec", "holdL2Sec",
            "holdTriSec", "holdSkillSec", "holdUltSec" })
            Assert.True(a["requests"]!.AsObject().Remove(key));
        a["actionFlags"]!["flags30Hex"] = null;
        var old = a.Deserialize<ActionCandidatesReading>(json)!;
        Assert.Null(old.Hero);
        Assert.Null(old.Skill);
        Assert.Null(old.HitStop);
        Assert.Null(old.MagicState);
        Assert.Null(old.TimeAct);
        Assert.Null(old.SwordArts);
        Assert.Null(old.ActionFlags.Flags30Hex);
        Assert.Equal(new(grade, actions.Requests.Mask30Hex, 1, actions.Requests.Context, null), old.Requests);
        foreach (var key in new[] { "castCapabilityByte105", "castCapabilityByte106", "baseSwordArtsId" })
            Assert.True(weapon.AsObject().Remove(key));
        Assert.Equal(new(grade, EquipmentState.Present, 1000, 50, 10, "lightBow", null),
            weapon.Deserialize<WeaponClassReading>(json));
    }

    [Theory]
    [InlineData(0, float.NaN)]
    [InlineData(4, float.PositiveInfinity)]
    [InlineData(8, -1f)]
    [InlineData(12, 3601f)]
    public void BadFloatsAreNeverSerializedAndKeepIndependentEvidence(int offset, float bad)
    {
        var fixture = new FixtureGame(actionCandidates: true);
        int bits = BitConverter.SingleToInt32Bits(bad);
        fixture.PutInt(Requests + 0xb8 + (uint)offset, bits);
        fixture.PutInt(Player + FixtureGame.HitStopAt + 0x10 + (uint)offset, bits);
        fixture.Advance(4);
        var a = Sample(Bind(fixture)).ActionCandidates!;
        Assert.Equal("hitStopValuesInvalid", a.HitStop!.Reason);
        Assert.Null(a.HitStop.RemainingSeconds);
        Assert.Null(a.Requests.HoldR1Sec);
        Assert.Null(a.Requests.HoldR2Sec);
        Assert.Null(a.Requests.HoldL1Sec);
        Assert.Null(a.Requests.HoldL2Sec);
        Assert.Equal("0x0000000000000004", a.Requests.Mask30Hex);
        Assert.Equal((byte)1, a.Requests.Gate158);
        Assert.DoesNotContain("NaN", JsonSerializer.Serialize(a));
    }

    [Theory]
    [InlineData(-1, 0, 4, 1)]
    [InlineData(0, 10, 3, 2)]
    [InlineData(10, 0, 255, 0)]
    [InlineData(0, -1, 4, 0)]
    public void InvalidModuleValuesAreRejectedBeforeIndexing(int start, int current, byte stage, byte enabled)
    {
        var fixture = new FixtureGame(actionCandidates: true);
        fixture.PutInt(Player + FixtureGame.TimeActAt + 0xe8, start);
        fixture.PutInt(Player + FixtureGame.TimeActAt + 0xec, current);
        fixture.PutByte(Player + FixtureGame.HitStopAt + 0x20, stage);
        fixture.PutByte(Player + FixtureGame.HitStopAt + 0x29, enabled);
        fixture.PutInt(Player + FixtureGame.MagicAt + 0x18, -2);
        fixture.PutByte(Player + FixtureGame.SwordArtsAt + 0x14, 2);
        var a = Sample(Bind(fixture)).ActionCandidates!;
        Assert.Equal("timeActIndexInvalid", a.TimeAct!.Reason);
        Assert.Equal("hitStopValuesInvalid", a.HitStop!.Reason);
        Assert.Equal("magicIdsInvalid", a.MagicState!.Reason);
        Assert.Equal("swordArtsValuesInvalid", a.SwordArts!.Reason);
        Assert.Null(a.TimeAct.CurrentAnimId);
        Assert.Null(a.SwordArts.InsufficientFp);
    }

    [Fact]
    public void ChangingHoldTimersDoNotInvalidateStableLegacyRequestFields()
    {
        var fixture = new FixtureGame(actionCandidates: true);
        fixture.Advance(4);
        int reads = 0;
        fixture.BeforeRead = address =>
        {
            if (address == Requests + 0x18 && ++reads == 2)
                fixture.PutInt(Requests + 0xc4, 0);
        };
        var requests = Sample(Bind(fixture)).ActionCandidates!.Requests;
        Assert.Equal(new(Evidence.StaticCandidate, "0x0000000000000004", 1,
            new(Evidence.StaticCandidate, 7, 2, "0x0000000000000200", null), null,
            "0x0000001000000008", "0x0000000000000002", HoldTriSec: 1.25f, HoldSkillSec: 0.5f, HoldUltSec: 0.75f), requests);
    }

    [Fact]
    public void ChangedValuesAndWrongOwnersFailLocally()
    {
        var fixture = new FixtureGame(weaponClasses: true, actionCandidates: true);
        var sampler = Bind(fixture);
        fixture.PutPointer(Player + FixtureGame.HitStopAt + 8, FixtureGame.SecondPlayer);
        int reads = 0, rows = 0;
        fixture.BeforeRead = address =>
        {
            if (address == Player + FixtureGame.MagicAt + 0x10 && ++reads == 2)
                fixture.PutInt(address, 43);
            if (address == MainRowMotion && ++rows == 2)
                fixture.PutInt(address + 0x198 - 0xe7, 123);
        };
        var sample = Sample(sampler);
        Assert.Equal("candidateModuleUnverified", sample.ActionCandidates!.HitStop!.Reason);
        Assert.Equal("candidateFieldsUnstable", sample.ActionCandidates.MagicState!.Reason);
        Assert.Equal("weaponRowUnstable", Classes(sample).MainHand.Reason);
        Assert.Equal(Evidence.StaticCandidate, sample.ActionCandidates.TimeAct!.Evidence);
    }

    private static GameSampler Bind(FixtureGame fixture) =>
        Assert.IsType<GameSampler>(GameSampler.Bind(fixture.VerifyDisk(), fixture, Evidence.StaticCandidate).Sampler);

    private static GameReading Sample(GameSampler sampler)
    {
        var sample = sampler.Sample();
        Assert.Equal(TelemetryIssue.None, sample.Issue);
        return Assert.IsType<GameReading>(sample.Values);
    }

    private static WeaponClassesReading Classes(GameReading values) =>
        Assert.IsType<WeaponClassesReading>(values.Equipment.WeaponClasses);
}
