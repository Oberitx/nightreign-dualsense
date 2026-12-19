using System.Text.Json.Serialization;

namespace NightreignDualSense.Telemetry;

internal sealed record FlaskLayout(uint InventoryOffset, VtableDefinition InventoryType, uint SlotOffset, uint InventoryLinkOffset);
internal sealed record FlaskReading(Evidence Evidence, int? GoodsId, int? Remaining, string? Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MappedDetails>? Failures = null);

internal static class FlaskCandidate
{
    private const int EntrySize = 0x14;
    private const int MaxSlots = 0xc00;

    public static FlaskReading Read(MemoryView memory, EquipmentLayout equipment, FlaskLayout layout, ulong player, Evidence grade)
    {
        if (ReadBinding(memory, equipment, layout, player, out var binding) is string reason)
            return new(Evidence.Unknown, null, null, reason);

        Span<byte> entry = stackalloc byte[12];
        Span<byte> confirm = stackalloc byte[12];
        if (!memory.ReadExternal(binding.Entry, entry) || !memory.ReadExternal(binding.Entry, confirm))
            return new(Evidence.Unknown, null, null, "flaskEntryReadFailed");
        if (!entry.SequenceEqual(confirm) || ReadBinding(memory, equipment, layout, player, out var current) is not null
            || current != binding)
            return new(Evidence.Unknown, null, null, "flaskEntryUnstable");

        uint goods = Le.U32(entry, 4);
        int remaining = Le.I32(entry, 8);
        if (Le.U32(entry, 0) != binding.Handle || goods is not (0x400003e8 or 0x400003e9) || remaining < 0)
            return new(Evidence.Unknown, null, null, "flaskEntryUnverified");
        return new(grade, (int)(goods & 0x0fffffffu), remaining, null);
    }

    private static string? ReadBinding(MemoryView memory, EquipmentLayout equipment, FlaskLayout layout, ulong player,
        out Binding binding)
    {
        binding = default;
        if (EquipmentReader.ReadOwnedEquipment(memory, equipment, player, out ulong playerData, out ulong equipmentObject) is not null
            || !MemoryView.TryField(equipmentObject, layout.InventoryOffset, 0x80, 8, out ulong inventory)
            || memory.ObjectType(inventory, layout.InventoryType) != TelemetryIssue.None
            || memory.HeapPointer(equipmentObject, layout.InventoryLinkOffset, out ulong linked) != TelemetryIssue.None
            || linked != inventory)
            return "flaskInventoryUnverified";

        Span<byte> slot = stackalloc byte[8];
        if (memory.Field(equipmentObject, layout.SlotOffset, slot, 8) != TelemetryIssue.None)
            return "flaskSlotReadFailed";
        uint handle = Le.U32(slot, 0);
        int index = Le.I32(slot, 4);
        if (handle is 0 or uint.MaxValue || index < 0)
            return "flaskSlotUnavailable";

        Span<byte> header = stackalloc byte[0x6c];
        if (memory.Field(inventory, 8, header, 8) != TelemetryIssue.None)
            return "flaskInventoryReadFailed";
        int total = Le.I32(header, 0);
        int leadingCount = Le.I32(header, 0x14);
        ulong trailing = Le.U64(header, 0x28);
        ulong leading = Le.U64(header, 0x38);
        int highestIndex = Le.I32(header, 0x68);
        if (total is <= 0 or > MaxSlots || leadingCount < 0 || leadingCount > total
            || highestIndex < index || highestIndex >= total)
            return "flaskInventoryBoundsInvalid";

        uint leadingBytes = (uint)(leadingCount * EntrySize);
        uint trailingBytes = (uint)((total - leadingCount) * EntrySize);
        ulong equipmentExtent = Math.Max(layout.InventoryOffset + 0x80, layout.InventoryLinkOffset + 8);
        if (!ValidArray(leading, leadingBytes) || !ValidArray(trailing, trailingBytes)
            || Overlap(leading, leadingBytes, trailing, trailingBytes))
            return "flaskInventoryBoundsInvalid";

        ulong address = index < leadingCount ? leading + (uint)(index * EntrySize)
            : trailing + (uint)((index - leadingCount) * EntrySize);
        binding = new(playerData, leading, trailing, total, leadingCount, highestIndex, index, handle, address);
        return null;

        bool ValidArray(ulong start, uint length) => length == 0 || (start % 4 == 0 && memory.ExternalRange(start, length)
            && !Overlap(start, length, equipmentObject, equipmentExtent));
    }

    private static bool Overlap(ulong left, ulong leftSize, ulong right, ulong rightSize) =>
        leftSize != 0 && rightSize != 0 && left < right + rightSize && right < left + leftSize;

    private readonly record struct Binding(ulong PlayerData, ulong Leading, ulong Trailing, int Total, int LeadingCount,
        int HighestIndex, int Index, uint Handle, ulong Entry);
}
