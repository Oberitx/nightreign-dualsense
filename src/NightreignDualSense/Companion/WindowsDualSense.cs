using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NightreignDualSense.Companion;

internal sealed class WindowsDualSense : ITriggerHid
{
    private const uint GenericRead = 0x80000000;
    private const uint FileShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint Overlapped = 0x40000000;
    private const uint BufferSmall = 0x1a;
    private const uint HidpSuccess = 0x00110000;
    private const int MaxInterfaceChars = 65536;
    private const int MaxAncestorDepth = 16;
    private static readonly PropertyKey InstanceId = new(new("78c34fc8-104a-4aca-9ea4-524d52996e57"), 256);
    private static readonly PropertyKey Service = new(new("a45c254e-df1c-4efd-8020-67d146a850e0"), 6);

    public HidInventory Discover()
    {
        if (InterfacePaths() is not string[] paths)
            return new(InputIssue.DiscoveryFailed, []);
        var devices = new List<HidCollection>();
        int virtualInterfaces = 0;
        InputIssue issue = InputIssue.None;
        foreach (string path in paths)
        {
            // Filter before walking the tree. The interface name is never used as proof of ancestry.
            if (ModelHint(path) is not int model)
                continue;

            var ancestors = Ancestors(path);
            var (collection, isVirtual) = Classify(path, model, ancestors);
            if (isVirtual)
                virtualInterfaces++;
            else if (collection is not null)
                devices.Add(collection);
            else
                issue = InputIssue.UnverifiedTopology;
        }
        return new(issue, devices, virtualInterfaces);
    }

    public HidOpen Open(IReadOnlyList<HidCollection> collections, byte[]? key)
    {
        var (issue, chosen) = ChooseCollection(collections, ReadGamepadUsage);
        if (chosen is null)
            return new(issue);

        SafeFileHandle? handle = OpenHandle(chosen.Path, GenericRead);
        int error = Marshal.GetLastWin32Error();
        try
        {
            if (handle.IsInvalid)
                return new(error is 5 or 32 ? InputIssue.AccessDenied : InputIssue.ReadFailed);
            if (!TryCaps(handle, chosen.Model, out var caps) || !caps.Gamepad
                || caps.InputLength != DualSenseReports.InputLength(chosen.Connection)
                || caps.FeatureLength is < DualSenseReports.PairingLength or > 1024)
                return new(InputIssue.UnsupportedCollection);

            byte[] feature = new byte[caps.FeatureLength];
            string? identity;
            try
            {
                feature[0] = DualSenseReports.PairingId;
                identity = HidD_GetFeature(handle, feature, (uint)feature.Length)
                    ? DualSenseReports.PairingIdentity(chosen.Connection, feature, key) : null;
            }
            finally { Array.Clear(feature); }

            if (identity is null)
                return new(InputIssue.IdentityUnavailable);
            var reports = new WindowsReports(handle, chosen.Connection, caps.InputLength);
            handle = null;
            return new(InputIssue.None, reports, identity);
        }
        finally { handle?.Dispose(); }
    }

    internal static (InputIssue Issue, HidCollection? Collection) ChooseCollection(
        IReadOnlyList<HidCollection> collections, Func<HidCollection, bool?> gamepadUsage)
    {
        if (collections.Count == 1)
            return (InputIssue.None, collections[0]);

        // A physical controller can expose ancillary collections. An unreadable collection
        // or a second gamepad collection leaves the gamepad path ambiguous.
        HidCollection? chosen = null;
        foreach (var item in collections)
        {
            if (gamepadUsage(item) is not bool gamepad || gamepad && chosen is not null)
                return (InputIssue.AmbiguousCollection, null);
            if (gamepad)
                chosen = item;
        }
        return chosen is null ? (InputIssue.UnsupportedCollection, null) : (InputIssue.None, chosen);
    }

    private static bool? ReadGamepadUsage(HidCollection collection)
    {
        using var metadata = OpenHandle(collection.Path, 0);
        return !metadata.IsInvalid && TryCaps(metadata, collection.Model, out var caps) ? caps.Gamepad : null;
    }

    internal static (HidCollection? Collection, bool Virtual) Classify(string path, int model,
        IReadOnlyList<BusNode> ancestors)
    {
        if (ancestors.Any(node => node.Service.Equals("usbip2_ude", StringComparison.OrdinalIgnoreCase)
            || node.Service.Equals("ViGEmBus", StringComparison.OrdinalIgnoreCase)
            || node.Id.StartsWith(@"ROOT\VIGEMBUS\", StringComparison.OrdinalIgnoreCase)
            || UsbSerialIsDsz(node.Id, model)))
            return (null, true);

        // The HID function must lead to its USB composite parent and then through Windows hub(s)
        // to an in-box PCI USB host. A USB interface alone can also be built by an emulated bus.
        string usbId = model == 0 ? @"USB\VID_054C&PID_0CE6" : @"USB\VID_054C&PID_0DF2";
        if (ancestors.Count >= 5 && Starts(ancestors[0].Id, @"HID\")
            && Starts(ancestors[1].Id, usbId + "&MI_") && IsService(ancestors[1], "HidUsb")
            && Starts(ancestors[2].Id, usbId + @"\") && IsService(ancestors[2], "usbccgp")
            && HasUsbHost(ancestors, 3))
            return (new(path, ancestors[2].Id, Connection.Usb, model), false);

        // Accept the in-box Classic HID profile only when BTHENUM leads back to a BTHUSB radio
        // on a hardware USB host. The HID profile instance groups its child collections.
        const string hidProfile = @"BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}";
        if (ancestors.Count >= 6 && Starts(ancestors[0].Id, @"HID\")
            && Starts(ancestors[1].Id, hidProfile) && ModelHint(ancestors[1].Id) == model
            && IsService(ancestors[1], "HidBth"))
        {
            bool enumerator = false;
            for (int i = 2; i < ancestors.Count; i++)
            {
                var node = ancestors[i];
                if (Starts(node.Id, @"BTH\") && IsService(node, "BthEnum"))
                    enumerator = true;
                if (Starts(node.Id, @"USB\") && IsService(node, "BTHUSB") && enumerator && HasUsbHost(ancestors, i + 1))
                    return (new(path, ancestors[1].Id, Connection.Bluetooth, model), false);
                if (!Starts(node.Id, @"BTHENUM\") && !Starts(node.Id, @"BTH\"))
                    break;
            }
        }

        return (null, false);
    }

    private static bool HasUsbHost(IReadOnlyList<BusNode> ancestors, int firstHub)
    {
        for (int i = firstHub; i + 1 < ancestors.Count; i++)
        {
            var node = ancestors[i];
            if (!Starts(node.Id, @"USB\") || !(IsService(node, "USBHUB3") || IsService(node, "usbhub")))
                return false;
            if (!Starts(node.Id, @"USB\ROOT_HUB"))
                continue;

            var host = ancestors[i + 1];
            return Starts(host.Id, @"PCI\VEN_") && (IsService(host, "USBXHCI") || IsService(host, "USBEHCI")
                || IsService(host, "USBOHCI") || IsService(host, "USBUHCI"));
        }
        return false;
    }

    private static bool UsbSerialIsDsz(string id, int model)
    {
        string prefix = model == 0 ? @"USB\VID_054C&PID_0CE6\DSZV" : @"USB\VID_054C&PID_0DF2\DSZV";
        return Starts(id, prefix);
    }

    private static int? ModelHint(string value)
    {
        if (value.Contains("VID_054C&PID_0CE6", StringComparison.OrdinalIgnoreCase)
            || value.Contains("VID&0002054C_PID&0CE6", StringComparison.OrdinalIgnoreCase))
            return 0;
        if (value.Contains("VID_054C&PID_0DF2", StringComparison.OrdinalIgnoreCase)
            || value.Contains("VID&0002054C_PID&0DF2", StringComparison.OrdinalIgnoreCase))
            return 1;
        return null;
    }

    private static bool Starts(string value, string prefix) => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    private static bool IsService(BusNode node, string service) => node.Service.Equals(service, StringComparison.OrdinalIgnoreCase);

    private static string[]? InterfacePaths()
    {
        HidD_GetHidGuid(out Guid hid);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (CM_Get_Device_Interface_List_SizeW(out uint chars, ref hid, null, 0) != 0
                || chars is 0 or > MaxInterfaceChars)
                return null;
            var buffer = new char[chars];
            uint result = CM_Get_Device_Interface_ListW(ref hid, null, buffer, chars, 0);
            if (result == 0)
                return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (result != BufferSmall)
                break;
        }
        return null;
    }

    internal sealed record BusNode(string Id, string Service);

    private static IReadOnlyList<BusNode> Ancestors(string path)
    {
        var key = InstanceId;
        byte[] buffer = new byte[1024];
        uint size = (uint)buffer.Length;
        if (CM_Get_Device_Interface_PropertyW(path, ref key, out uint type, buffer, ref size, 0) != 0
            || PropertyString(buffer, type, size) is not string instance
            || CM_Locate_DevNodeW(out uint node, instance, 0) != 0)
            return [];

        var nodes = new List<BusNode>();
        var id = new StringBuilder(512);
        key = Service;
        for (int depth = 0; depth < MaxAncestorDepth; depth++)
        {
            if (CM_Get_Device_IDW(node, id, (uint)id.Capacity, 0) != 0)
                break;
            size = (uint)buffer.Length;
            string service = CM_Get_DevNode_PropertyW(node, ref key, out type, buffer, ref size, 0) == 0
                ? PropertyString(buffer, type, size) ?? "" : "";
            nodes.Add(new(id.ToString(), service));
            if (CM_Get_Parent(out uint parent, node, 0) != 0)
                break;
            node = parent;
        }
        return nodes;
    }

    private static string? PropertyString(byte[] data, uint type, uint size) =>
        type == 0x12 && size >= 2 && size <= data.Length && size % 2 == 0
            ? Encoding.Unicode.GetString(data, 0, (int)size).TrimEnd('\0') : null;

    private static SafeFileHandle OpenHandle(string path, uint access) =>
        CreateFileW(path, access, FileShareReadWrite, nint.Zero, OpenExisting, Overlapped, nint.Zero);

    private static bool TryCaps(SafeFileHandle handle, int model, out HidCaps caps)
    {
        caps = default;
        var attributes = new HidAttributes { Size = (uint)Marshal.SizeOf<HidAttributes>() };
        if (!HidD_GetAttributes(handle, ref attributes) || attributes.Vendor != 0x054C
            || attributes.Product != (model == 0 ? 0x0CE6 : 0x0DF2)
            || !HidD_GetPreparsedData(handle, out nint preparsed))
            return false;
        try { return HidP_GetCaps(preparsed, out caps) == HidpSuccess; }
        finally { HidD_FreePreparsedData(preparsed); }
    }

    private sealed class WindowsReports(SafeFileHandle handle, Connection transport, int reportLength) : IHidReports
    {
        private readonly FileStream stream = new(handle, FileAccess.Read, bufferSize: 1, isAsync: true);
        private readonly byte[] buffer = new byte[reportLength];

        public async ValueTask<HidReading> ReadAsync(CancellationToken token)
        {
            try
            {
                // Discard any queued entries on our handle before asking for a new report.
                if (!HidD_FlushQueue(handle))
                    return new(InputIssue.ReadFailed);
                int count = await stream.ReadAsync(buffer.AsMemory(), token);
                var axes = DualSenseReports.Decode(transport, buffer.AsSpan(0, count));
                return axes.HasValue ? new(InputIssue.None, axes) : new(InputIssue.InvalidReport);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return new(InputIssue.ReadFailed);
            }
        }

        public void Dispose() => stream.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyKey(Guid Format, uint Id);

    [StructLayout(LayoutKind.Sequential)]
    private struct HidAttributes
    {
        public uint Size;
        public ushort Vendor, Product, Version;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct HidCaps
    {
        public ushort Usage, UsagePage, InputLength, OutputLength, FeatureLength;
        public readonly bool Gamepad => UsagePage == 1 && Usage == 5;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid guid);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetAttributes(SafeFileHandle handle, ref HidAttributes attributes);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint preparsed);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(nint preparsed);

    [DllImport("hid.dll")]
    private static extern uint HidP_GetCaps(nint preparsed, out HidCaps caps);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetFeature(SafeFileHandle handle, [In, Out] byte[] report, uint length);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FlushQueue(SafeFileHandle handle);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint size, ref Guid guid, string? device, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid guid, string? device, [Out] char[] paths, uint size, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_PropertyW(string path, ref PropertyKey key, out uint type, [Out] byte[] buffer,
        ref uint bytes, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string instance, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_IDW(uint node, StringBuilder id, uint chars, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, [Out] byte[] buffer,
        ref uint bytes, uint flags);
}
