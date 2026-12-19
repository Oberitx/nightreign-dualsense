using System.Text.Json.Serialization;

namespace NightreignDualSense.Telemetry;

internal enum HandStance { OneHanded, TwoHandedMain, TwoHandedOff }
internal enum EquipmentState { Present, Empty, Unknown }
internal sealed record EquipmentField(Evidence Evidence, EquipmentState State, string? Reason, int? SelectedSlot)
{
    public static EquipmentField Unknown(string reason, int? slot = null) =>
        new(Evidence.Unknown, EquipmentState.Unknown, reason, slot);

    public bool ComparableWith(EquipmentField other) =>
        Evidence != Evidence.Unknown && Evidence == other.Evidence
        && State != EquipmentState.Unknown && other.State != EquipmentState.Unknown;
}

internal sealed record EquipmentReading(Evidence Evidence, int? MainHandId, int? OffHandId, HandStance? Stance, string? Reason,
    EquipmentField MainHandStatus, EquipmentField OffHandStatus, EquipmentField StanceStatus,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    WeaponClassesReading? WeaponClasses = null);

internal readonly record struct EquipmentBinding(ulong PlayerData, ulong RuntimeAssembly);
internal readonly record struct EquipmentSample(EquipmentBinding? Binding, EquipmentReading Values);

internal static class EquipmentReader
{
    public static EquipmentSample Read(MemoryView memory, EquipmentLayout? layout, ulong player, Evidence evidence)
    {
        if (layout is null)
            return Unavailable("layoutUnverified");
        if (ReadBinding(memory, layout, player, out var binding) is string reason)
            return Unavailable(reason);

        var main = ReadHand(memory, layout, binding.RuntimeAssembly, layout.MainSelector, hand: 1, evidence);
        var off = ReadHand(memory, layout, binding.RuntimeAssembly, layout.OffSelector, hand: 0, evidence);
        var grip = ReadGrip(memory, layout.Grip, binding.RuntimeAssembly, evidence);
        bool observed = main.Status.State != EquipmentState.Unknown || off.Status.State != EquipmentState.Unknown
            || grip.Status.State != EquipmentState.Unknown;
        return new EquipmentSample(binding, new EquipmentReading(observed ? evidence : Evidence.Unknown,
            main.Id, off.Id, grip.Stance, observed ? null : "equipmentFieldsUnavailable", main.Status, off.Status, grip.Status));
    }

    public static bool StillBound(MemoryView memory, EquipmentLayout? layout, ulong player, EquipmentBinding? expected) =>
        expected is null || (layout is not null && ReadBinding(memory, layout, player, out var current) is null && current == expected);

    private static string? ReadBinding(MemoryView memory, EquipmentLayout layout, ulong player, out EquipmentBinding binding)
    {
        binding = default;
        if (ReadOwnedEquipment(memory, layout, player, out ulong playerData, out _) is string reason)
            return reason;
        if (memory.HeapPointer(player, layout.RuntimeAssemblyPointer, out ulong assembly, pointeeAlignment: 4) != TelemetryIssue.None
            || assembly == 0)
            return "runtimeAssemblyUnavailable";
        binding = new EquipmentBinding(playerData, assembly);
        return null;
    }

    internal static string? ReadOwnedEquipment(MemoryView memory, EquipmentLayout layout, ulong player,
        out ulong playerData, out ulong equipment)
    {
        equipment = 0;
        if (memory.HeapPointer(player, layout.PlayerDataPointer, out playerData) != TelemetryIssue.None || playerData == 0)
            return "playerDataUnavailable";
        if (memory.ObjectType(playerData, layout.PlayerDataType) != TelemetryIssue.None)
            return "playerDataTypeUnverified";
        if (!MemoryView.TryField(playerData, layout.EmbeddedEquipment, 8, 8, out equipment)
            || memory.ObjectType(equipment, layout.EquipmentType) != TelemetryIssue.None)
            return "equipmentTypeUnverified";
        if (memory.HeapPointer(equipment, layout.Owner, out ulong owner) != TelemetryIssue.None || owner != playerData)
            return "equipmentOwnerUnverified";
        return null;
    }

    private static (int? Id, EquipmentField Status) ReadHand(MemoryView memory, EquipmentLayout layout, ulong assembly,
        uint selector, uint hand, Evidence evidence)
    {
        Span<byte> raw = stackalloc byte[4];
        if (memory.Field(assembly, selector, raw, 4, ownerAlignment: 4) != TelemetryIssue.None)
            return (null, EquipmentField.Unknown("selectorReadFailed"));
        int slot = Le.I32(raw, 0);
        if ((uint)slot >= layout.SlotsPerHand)
            return (null, EquipmentField.Unknown("selectorOutOfRange"));

        ulong offset = layout.ParamRows + ((ulong)slot * 2 + hand) * 4;
        if (offset > uint.MaxValue || memory.Field(assembly, (uint)offset, raw, 4, ownerAlignment: 4) != TelemetryIssue.None)
            return (null, EquipmentField.Unknown("paramRowReadFailed", slot));
        int id = Le.I32(raw, 0);
        if (memory.Field(assembly, selector, raw, 4, ownerAlignment: 4) != TelemetryIssue.None || Le.I32(raw, 0) != slot)
            return (null, EquipmentField.Unknown("selectorUnstable"));
        if (id == -1)
            return (null, new EquipmentField(evidence, EquipmentState.Empty, null, slot));
        if (id < 0 || id > layout.MaxWeaponId)
            return (null, EquipmentField.Unknown("paramRowOutOfRange", slot));
        return (id, new EquipmentField(evidence, EquipmentState.Present, null, slot));
    }

    private static (HandStance? Stance, EquipmentField Status) ReadGrip(MemoryView memory, GripLayout? layout,
        ulong assembly, Evidence evidence)
    {
        if (layout is null)
            return (null, EquipmentField.Unknown("stanceLayoutUnverified"));
        Span<byte> raw = stackalloc byte[4];
        if (memory.Field(assembly, layout.Offset, raw, 4, ownerAlignment: 4) != TelemetryIssue.None)
            return (null, EquipmentField.Unknown("stanceReadFailed"));
        int code = Le.I32(raw, 0);
        if (code == layout.OneHanded)
            return (HandStance.OneHanded, Present(evidence));
        if (code == layout.TwoHandedOff)
            return (HandStance.TwoHandedOff, Present(evidence));
        if (code == layout.TwoHandedMain)
            return (HandStance.TwoHandedMain, Present(evidence));
        return (null, EquipmentField.Unknown("stanceCodeUnverified"));
    }

    private static EquipmentField Present(Evidence evidence) => new(evidence, EquipmentState.Present, null, null);

    private static EquipmentSample Unavailable(string reason)
    {
        var unknown = EquipmentField.Unknown(reason);
        return new EquipmentSample(null, new EquipmentReading(Evidence.Unknown, null, null, null, reason, unknown, unknown, unknown));
    }
}
