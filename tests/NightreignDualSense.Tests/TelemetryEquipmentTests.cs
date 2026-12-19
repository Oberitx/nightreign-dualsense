using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class TelemetryEquipmentTests
{
    private const ulong Player = FixtureGame.FirstPlayer;
    private const ulong PlayerData = Player + FixtureGame.PlayerDataBaseAt;
    private const ulong Equip = PlayerData + FixtureGame.InlineEquipmentAt;
    private const ulong Assembly = Player + FixtureGame.AssemblyBaseAt;
    private const ulong RightSelector = Assembly + 8;
    private const ulong LeftSelector = Assembly + 4;
    private const ulong Rows = Assembly + FixtureGame.GearRowAt;

    [Theory]
    [InlineData(0, 1, 1001, 2200, 1, "OneHanded")]
    [InlineData(1, 2, 1201, 2300, 2, "TwoHandedOff")]
    [InlineData(2, 0, 2401, 2100, 3, "TwoHandedMain")]
    public void SelectorsIndexAlternatingParameterRows(int main, int off, int mainId, int offId, int gripCode, string stance)
    {
        var target = new FixtureGame();
        target.PutInt(RightSelector, main);
        target.PutInt(LeftSelector, off);
        target.PutInt(Assembly, gripCode);

        var gear = Read(Bind(target));
        Assert.Equal(mainId, gear.MainHandId);
        Assert.Equal(offId, gear.OffHandId);
        Assert.Equal(stance, gear.Stance?.ToString());
        Assert.Equal(new EquipmentField(Evidence.StaticCandidate, EquipmentState.Present, null, main), gear.MainHandStatus);
        Assert.Equal(new EquipmentField(Evidence.StaticCandidate, EquipmentState.Present, null, off), gear.OffHandStatus);
        Assert.Equal(new EquipmentField(Evidence.StaticCandidate, EquipmentState.Present, null, null), gear.StanceStatus);
    }

    [Fact]
    public void NonPolymorphicAssemblyMayBeAlignedToFourBytes()
    {
        var target = new FixtureGame();
        ulong shifted = Player + FixtureGame.SpareAssemblyAt + 4;
        target.PutPointer(Player + FixtureGame.RuntimeAssemblyAt, shifted);
        target.PutInt(shifted, 1);
        target.PutInt(shifted + 4, 0);
        target.PutInt(shifted + 8, 0);
        target.PutInt(shifted + FixtureGame.GearRowAt, 2511);
        target.PutInt(shifted + FixtureGame.GearRowAt + 4, 3607);

        var gear = Read(Bind(target));
        Assert.Equal(3607, gear.MainHandId);
        Assert.Equal(2511, gear.OffHandId);
        Assert.Equal(HandStance.OneHanded, gear.Stance);
    }

    [Theory]
    [InlineData(Player + FixtureGame.EquippedAt, 0ul, "playerDataUnavailable")]
    [InlineData(Player + FixtureGame.EquippedAt, ulong.MaxValue, "playerDataUnavailable")]
    [InlineData(Player + FixtureGame.EquippedAt, Player, "playerDataTypeUnverified")]
    [InlineData(Equip, 0ul, "equipmentTypeUnverified")]
    [InlineData(Equip + FixtureGame.EquipmentOwnerAt, FixtureGame.SecondPlayer + FixtureGame.PlayerDataBaseAt, "equipmentOwnerUnverified")]
    [InlineData(Player + FixtureGame.RuntimeAssemblyAt, 0ul, "runtimeAssemblyUnavailable")]
    [InlineData(Player + FixtureGame.RuntimeAssemblyAt, Assembly + 2, "runtimeAssemblyUnavailable")]
    [InlineData(Player + FixtureGame.RuntimeAssemblyAt, 0x0000800000000000ul, "runtimeAssemblyUnavailable")]
    public void InvalidBindingLeavesEquipmentUnknown(ulong address, ulong replacement, string reason)
    {
        var target = new FixtureGame();
        var sampler = Bind(target);
        target.PutPointer(address, replacement);
        target.BeforeRead = readAddress => Assert.NotEqual(Rows, readAddress);

        var gear = Read(sampler);
        Assert.Equal(Evidence.Unknown, gear.Evidence);
        Assert.Equal(reason, gear.Reason);
        Assert.Null(gear.MainHandId);
        Assert.Null(gear.OffHandId);
        Assert.Null(gear.Stance);
        Assert.Equal(EquipmentField.Unknown(reason), gear.MainHandStatus);
        Assert.Equal(EquipmentField.Unknown(reason), gear.OffHandStatus);
        Assert.Equal(EquipmentField.Unknown(reason), gear.StanceStatus);
    }

    [Fact]
    public void AssemblyFieldsCannotCrossTheUserAddressCeiling()
    {
        const ulong lastWord = 0x00007ffffffffffc;
        var target = new FixtureGame();
        target.PutPointer(Player + FixtureGame.RuntimeAssemblyAt, lastWord);
        target.BeforeRead = address => Assert.True(address <= lastWord);

        var gear = Read(Bind(target));
        Assert.Equal("selectorReadFailed", gear.MainHandStatus.Reason);
        Assert.Equal("selectorReadFailed", gear.OffHandStatus.Reason);
        Assert.Equal("stanceReadFailed", gear.StanceStatus.Reason);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(int.MaxValue)]
    public void OutOfRangeSelectorsDoNotReachTheRows(int slot)
    {
        var target = new FixtureGame();
        target.PutInt(RightSelector, slot);
        target.BeforeRead = address => Assert.NotEqual(Rows + 4, address);

        var gear = Read(Bind(target));
        Assert.Null(gear.MainHandId);
        Assert.Equal(EquipmentField.Unknown("selectorOutOfRange"), gear.MainHandStatus);
        Assert.Equal(2100, gear.OffHandId);
        Assert.Equal(HandStance.OneHanded, gear.Stance);
    }

    [Fact]
    public void ShortRowsAndUnrecognizedValuesDegradeIndependently()
    {
        var target = new FixtureGame { ShortAt = Rows + 4 };
        var sampler = Bind(target);
        target.PutInt(Assembly, 4);
        var partial = Read(sampler);
        Assert.Equal(Evidence.StaticCandidate, partial.Evidence);
        Assert.Equal(EquipmentField.Unknown("paramRowReadFailed", 0), partial.MainHandStatus);
        Assert.Equal(2100, partial.OffHandId);
        Assert.Null(partial.Stance);
        Assert.Equal(EquipmentField.Unknown("stanceCodeUnverified"), partial.StanceStatus);

        target.ShortAt = null;
        target.PutInt(Rows + 4, 0x0fffffff);
        target.PutInt(Rows, -2);
        var invalid = Read(sampler);
        Assert.Null(invalid.MainHandId);
        Assert.Null(invalid.OffHandId);
        Assert.Equal(EquipmentField.Unknown("paramRowOutOfRange", 0), invalid.MainHandStatus);
        Assert.Equal(EquipmentField.Unknown("paramRowOutOfRange", 0), invalid.OffHandStatus);
    }

    [Theory]
    [InlineData(Player + FixtureGame.RuntimeAssemblyAt, Player + FixtureGame.SpareAssemblyAt)]
    [InlineData(Player + FixtureGame.EquippedAt, FixtureGame.SecondPlayer + FixtureGame.PlayerDataBaseAt)]
    [InlineData(FixtureGame.World + FixtureGame.LocalAt, FixtureGame.SecondPlayer)]
    public void ABindingChangeDuringTheConfirmingReadDiscardsTheObservation(ulong pointer, ulong next)
    {
        var target = new FixtureGame();
        var sampler = Bind(target);
        _ = Read(sampler);
        int rowReads = 0;
        target.BeforeRead = address =>
        {
            if (address == Rows + 4 && ++rowReads == 2)
                target.PutPointer(pointer, next);
        };

        var unstable = sampler.Sample();
        Assert.Equal(TelemetryIssue.InconsistentRead, unstable.Issue);
        Assert.Null(unstable.Values);
        Assert.Empty(unstable.Changes);
        Assert.Equal(1, unstable.Epoch);
        target.BeforeRead = null;
        var recovered = sampler.Sample();
        Assert.NotNull(recovered.Values);
        Assert.Empty(recovered.Changes);
    }

    [Fact]
    public void ASelectorChangeWhileReadingTheRowDoesNotPublishTheOldSlot()
    {
        var target = new FixtureGame();
        var sampler = Bind(target);
        _ = Read(sampler);
        int rowReads = 0;
        target.BeforeRead = address =>
        {
            if (address == Rows + 4 && ++rowReads == 2)
                target.PutInt(RightSelector, 2);
        };

        var unstable = sampler.Sample();
        Assert.Equal(TelemetryIssue.InconsistentRead, unstable.Issue);
        Assert.Empty(unstable.Changes);
        target.BeforeRead = null;
        var recovered = sampler.Sample();
        Assert.Equal(2401, recovered.Values!.Equipment.MainHandId);
        Assert.Empty(recovered.Changes);
    }

    [Fact]
    public void ChangesSkipDuplicatesUnknownsAndAnAssemblyReplacement()
    {
        var target = new FixtureGame();
        var sampler = Bind(target);
        Assert.Empty(sampler.Sample().Changes);
        Assert.Empty(sampler.Sample().Changes);

        target.PutInt(Rows + 4, -1);
        var empty = sampler.Sample();
        Assert.Equal(new EquipmentField(Evidence.StaticCandidate, EquipmentState.Empty, null, 0),
            empty.Values!.Equipment.MainHandStatus);
        Assert.Equal(new ChangeReading("equipment.mainHandId", 1001, null, Evidence.StaticCandidate), Assert.Single(empty.Changes));

        target.PutInt(Rows + 4, 1200);
        Assert.Equal(new ChangeReading("equipment.mainHandId", null, 1200, Evidence.StaticCandidate),
            Assert.Single(sampler.Sample().Changes));

        target.ShortAt = Rows + 4;
        target.PutInt(Rows, 2101);
        var partial = sampler.Sample();
        Assert.Equal(EquipmentState.Unknown, partial.Values!.Equipment.MainHandStatus.State);
        Assert.Equal(new ChangeReading("equipment.offHandId", 2100, 2101, Evidence.StaticCandidate), Assert.Single(partial.Changes));

        target.ShortAt = null;
        target.PutInt(Rows + 4, 1002);
        Assert.Empty(sampler.Sample().Changes);
        target.PutInt(Rows + 4, 1003);
        Assert.Equal(new ChangeReading("equipment.mainHandId", 1002, 1003, Evidence.StaticCandidate),
            Assert.Single(sampler.Sample().Changes));

        target.PutPointer(Player + FixtureGame.RuntimeAssemblyAt, Player + FixtureGame.SpareAssemblyAt);
        var replacement = sampler.Sample();
        Assert.Equal(TelemetryIssue.RootChanged, replacement.Issue);
        Assert.Empty(replacement.Changes);
        var baseline = sampler.Sample();
        Assert.Equal(1001, baseline.Values!.Equipment.MainHandId);
        Assert.Empty(baseline.Changes);
    }

    private static GameSampler Bind(FixtureGame target) =>
        Assert.IsType<GameSampler>(GameSampler.Bind(target.VerifyDisk(), target, Evidence.StaticCandidate).Sampler);

    private static EquipmentReading Read(GameSampler sampler) => Assert.IsType<GameReading>(sampler.Sample().Values).Equipment;
}
