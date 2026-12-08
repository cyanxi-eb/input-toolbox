using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace KeyboardTyper;

internal sealed class LogitechDeviceInfo
{
    internal string Name { get; set; } = "";
    internal ushort ProductId { get; set; }
    internal byte DeviceIndex { get; set; } = 0xFF;
    internal string DevicePath { get; set; } = "";
    internal bool SupportsMouseButtonSpy { get; set; }
    internal bool SupportsOnboardProfiles { get; set; }
    internal bool SupportsReprogControls { get; set; }
    internal int ButtonCount { get; set; }
    internal byte OnboardMode { get; set; }
    internal int? BatteryPercent { get; set; }

    internal bool IsWireless => DeviceIndex != 0xFF;
    internal bool SupportsDirectSpy => SupportsMouseButtonSpy && SupportsOnboardProfiles && ButtonCount == TriggerInput.G502SlotCount;

    internal string ModeLabel => OnboardMode switch
    {
        1 => "板载模式",
        2 => "软件模式",
        _ => "",
    };

    internal string Summary
    {
        get
        {
            var parts = new List<string> { $"{Name} (046D:{ProductId:X4})" };
            var feats = new List<string>();
            if (SupportsMouseButtonSpy)
                feats.Add("Spy");
            if (SupportsOnboardProfiles)
                feats.Add("板载");
            if (SupportsReprogControls)
                feats.Add("可编程键");
            if (feats.Count > 0)
                parts.Add("HID++ " + string.Join("/", feats));
            if (ButtonCount > 0)
                parts.Add($"{ButtonCount} 键");
            if (ModeLabel.Length > 0)
                parts.Add(ModeLabel);
            if (BatteryPercent is int pct)
                parts.Add($"电量 {pct}%");
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>
/// Generic Logitech HID++ 2.0 device discovery across wired USB and Lightspeed receivers
/// (inspired by Logitech OMM's HIDDevice feature probing via Root 0x0000).
/// </summary>
internal static class LogitechHid
{
    private const int LongReportSize = 20;
    private const byte LongReportId = 0x11;
    private const byte DirectDeviceIndex = 0xFF;
    private const int ProbeTimeoutMs = 140;

    // Standard Logitech HID++ 2.0 feature IDs
    internal const ushort FeatureDeviceName = 0x0005;
    internal const ushort FeatureBatteryStatus = 0x1000;
    internal const ushort FeatureUnifiedBattery = 0x1004;
    internal const ushort FeatureReprogControlsV4 = 0x1B04;
    internal const ushort FeatureOnboardProfiles = 0x8100;
    internal const ushort FeatureMouseButtonSpy = 0x8110;

    private static readonly Dictionary<ushort, string> KnownPids = new()
    {
        [0xC07D] = "G502 Proteus Core",
        [0xC332] = "G502 Proteus Spectrum",
        [0xC08B] = "G502 HERO",
        [0xC08D] = "G502 LIGHTSPEED",
        [0xC099] = "G502 X",
        [0xC09A] = "G502 X LIGHTSPEED",
        [0xC09D] = "G502 X PLUS",
        [0xC088] = "PRO Wireless",
        [0xC094] = "PRO X SUPERLIGHT",
        [0xC09B] = "PRO X SUPERLIGHT 2",
        [0xC092] = "G203 / G102 LIGHTSYNC",
        [0xC083] = "G403 Prodigy",
        [0xC08F] = "G403 HERO",
        [0xC087] = "G703 LIGHTSPEED",
        [0xC086] = "G903 LIGHTSPEED",
        [0xC091] = "G903 HERO",
        [0xC539] = "LIGHTSPEED Receiver",
        [0xC53F] = "G304 / G305 Receiver",
        [0xC547] = "LIGHTSPEED Receiver",
        [0xC54D] = "LIGHTSPEED Receiver",
    };

    internal static string FriendlyModelName(ushort pid) =>
        KnownPids.TryGetValue(pid, out string name) ? name : $"Logitech HID++ (0x{pid:X4})";

    internal static bool TryParsePid(string path, out ushort pid)
    {
        pid = 0;
        if (string.IsNullOrEmpty(path))
            return false;
        int idx = path.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
        if (idx < 0 || idx + 8 > path.Length)
            return false;
        return ushort.TryParse(path.Substring(idx + 4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pid);
    }

    internal static bool IsLogitechHidppEndpoint(string path) =>
        !string.IsNullOrEmpty(path) && path.IndexOf("vid_046d", StringComparison.OrdinalIgnoreCase) >= 0;

    internal static IReadOnlyList<LogitechDeviceInfo> DiscoverDevices()
    {
        var results = new List<LogitechDeviceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string path in EnumerateLogitechPaths())
        {
            if (!TryParsePid(path, out ushort pid))
                continue;
            if (!IsHidppLongReportCollection(path))
                continue;

            bool isReceiver = pid is 0xC539 or 0xC53F or 0xC547 or 0xC54D;
            byte[] indices = isReceiver ? [1, 2, 3, DirectDeviceIndex] : [DirectDeviceIndex];
            foreach (byte devIndex in indices)
            {
                var info = ProbeEndpoint(path, pid, devIndex);
                if (info is null)
                    continue;
                string dedup = $"{info.ProductId:X4}:{info.DeviceIndex:X2}:{info.Name}";
                if (seen.Add(dedup))
                    results.Add(info);
            }
        }
        return results;
    }

    internal static (string Path, byte DeviceIndex)? FindSpyDevice()
    {
        foreach (var dev in DiscoverDevices())
            if (dev.SupportsDirectSpy)
                return (dev.DevicePath, dev.DeviceIndex);
        return null;
    }

    private static IEnumerable<string> EnumerateLogitechPaths()
    {
        var hid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        const uint PresentAndDeviceInterface = 0x12;
        IntPtr set = SetupDiGetClassDevs(ref hid, IntPtr.Zero, IntPtr.Zero, PresentAndDeviceInterface);
        if (set == new IntPtr(-1))
            yield break;

        try
        {
            var item = new DeviceInterfaceData { Size = Marshal.SizeOf<DeviceInterfaceData>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref item); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref item, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                if (size <= 0)
                    continue;
                IntPtr detail = Marshal.AllocHGlobal(size);
                string? path = null;
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetail(set, ref item, detail, size, out _, IntPtr.Zero))
                        path = Marshal.PtrToStringUni(IntPtr.Add(detail, sizeof(int)));
                }
                finally { Marshal.FreeHGlobal(detail); }

                if (path is not null && IsLogitechHidppEndpoint(path))
                    yield return path;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    private static bool IsHidppLongReportCollection(string path)
    {
        const uint ShareReadAndWrite = 3, OpenExisting = 3;
        using SafeFileHandle handle = CreateFile(path, 0, ShareReadAndWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            return false;
        if (!HidD_GetPreparsedData(handle, out IntPtr preparsed) || preparsed == IntPtr.Zero)
            return false;
        try
        {
            if (HidP_GetCaps(preparsed, out HidpCaps caps) != 0x00110000)
                return false;
            return (caps.UsagePage == 0xFF00 || caps.UsagePage == 0xFF43) &&
                caps.OutputReportByteLength >= LongReportSize && caps.InputReportByteLength >= LongReportSize;
        }
        finally
        {
            HidD_FreePreparsedData(preparsed);
        }
    }

    private static LogitechDeviceInfo? ProbeEndpoint(string path, ushort pid, byte deviceIndex)
    {
        const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
        const uint ShareReadAndWrite = 3, OpenExisting = 3, Overlapped = 0x40000000;
        SafeFileHandle? readHandle = null, writeHandle = null;
        FileStream? reader = null, writer = null;
        try
        {
            readHandle = CreateFile(path, GenericRead, ShareReadAndWrite, IntPtr.Zero, OpenExisting, Overlapped, IntPtr.Zero);
            writeHandle = CreateFile(path, GenericWrite, ShareReadAndWrite, IntPtr.Zero, OpenExisting, Overlapped, IntPtr.Zero);
            if (readHandle.IsInvalid || writeHandle.IsInvalid)
                return null;
            reader = new FileStream(readHandle, FileAccess.Read, bufferSize: 1, isAsync: true);
            readHandle = null;
            writer = new FileStream(writeHandle, FileAccess.Write, bufferSize: 1, isAsync: true);
            writeHandle = null;

            byte reqId = 1;
            byte[]? Request(byte feature, byte function, params byte[] parameters)
            {
                byte tag = (byte)((function << 4) | (reqId++ % 15 + 1));
                var req = new byte[LongReportSize];
                req[0] = LongReportId;
                req[1] = deviceIndex;
                req[2] = feature;
                req[3] = tag;
                parameters.CopyTo(req, 4);
                var writeTask = writer.WriteAsync(req, 0, req.Length);
                if (!writeTask.Wait(ProbeTimeoutMs))
                    return null;

                var buf = new byte[LongReportSize];
                var sw = Stopwatch.StartNew();
                int rem;
                while ((rem = ProbeTimeoutMs - (int)sw.ElapsedMilliseconds) > 0)
                {
                    var readTask = reader.ReadAsync(buf, 0, buf.Length);
                    if (!readTask.Wait(rem))
                    {
                        CancelIoEx(reader.SafeFileHandle, IntPtr.Zero);
                        return null;
                    }
                    if (readTask.Result != LongReportSize)
                        return null;
                    if (buf[0] != LongReportId || buf[1] != deviceIndex)
                        continue;
                    if (buf[2] == feature && buf[3] == tag)
                        return (byte[])buf.Clone();
                    if (buf[2] == 0xFF && buf[3] == feature && buf[4] == tag)
                        return null;
                }
                return null;
            }

            // Ping HID++ 2.0 Root (feature 0, func 1)
            var ping = Request(0, 1, 0, 0, 0x5A);
            if (ping is null || ping[4] < 2)
                return null;

            byte GetFeatureIndex(ushort featureId)
            {
                var rep = Request(0, 0, (byte)(featureId >> 8), (byte)(featureId & 0xFF));
                return rep is not null ? rep[4] : (byte)0;
            }

            byte spyIdx = GetFeatureIndex(FeatureMouseButtonSpy);
            byte profilesIdx = GetFeatureIndex(FeatureOnboardProfiles);
            byte reprogIdx = GetFeatureIndex(FeatureReprogControlsV4);
            byte nameIdx = GetFeatureIndex(FeatureDeviceName);
            byte unifiedBattIdx = GetFeatureIndex(FeatureUnifiedBattery);
            byte battIdx = unifiedBattIdx == 0 ? GetFeatureIndex(FeatureBatteryStatus) : (byte)0;

            string modelName = FriendlyModelName(pid);
            if (nameIdx != 0 && Request(nameIdx, 0) is { } lenRep && lenRep[4] > 0 && lenRep[4] <= 64)
            {
                int nameLen = lenRep[4];
                var sb = new StringBuilder(nameLen);
                for (int offset = 0; offset < nameLen; offset += 16)
                {
                    var chunk = Request(nameIdx, 1, (byte)offset);
                    if (chunk is null)
                        break;
                    int take = Math.Min(16, nameLen - offset);
                    for (int k = 0; k < take; k++)
                    {
                        byte ch = chunk[4 + k];
                        if (ch == 0)
                            break;
                        sb.Append((char)ch);
                    }
                }
                string fetched = sb.ToString().Trim();
                if (fetched.Length > 0)
                    modelName = fetched;
            }

            int buttonCount = 0;
            if (spyIdx != 0 && Request(spyIdx, 0) is { } spyInfo)
                buttonCount = spyInfo[4];
            else if (reprogIdx != 0 && Request(reprogIdx, 0) is { } reprogInfo)
                buttonCount = reprogInfo[4];

            byte mode = 0;
            if (profilesIdx != 0 && Request(profilesIdx, 2) is { } modeRep)
                mode = modeRep[4];

            int? battery = null;
            if (unifiedBattIdx != 0 && Request(unifiedBattIdx, 1) is { } ub && ub[4] <= 100)
                battery = ub[4];
            else if (battIdx != 0 && Request(battIdx, 0) is { } b && b[4] <= 100)
                battery = b[4];

            return new LogitechDeviceInfo
            {
                Name = modelName,
                ProductId = pid,
                DeviceIndex = deviceIndex,
                DevicePath = path,
                SupportsMouseButtonSpy = spyIdx != 0,
                SupportsOnboardProfiles = profilesIdx != 0,
                SupportsReprogControls = reprogIdx != 0,
                ButtonCount = buttonCount,
                OnboardMode = mode,
                BatteryPercent = battery,
            };
        }
        catch
        {
            return null;
        }
        finally
        {
            try { writer?.Dispose(); } catch { }
            try { reader?.Dispose(); } catch { }
            readHandle?.Dispose();
            writeHandle?.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInterfaceData
    {
        internal int Size;
        private Guid deviceInterfaceClass;
        private int flags;
        private IntPtr reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidpCaps
    {
        internal ushort Usage;
        internal ushort UsagePage;
        internal ushort InputReportByteLength;
        internal ushort OutputReportByteLength;
        internal ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        internal ushort[] Reserved;
        internal ushort NumberLinkCollectionNodes;
        internal ushort NumberInputButtonCaps;
        internal ushort NumberInputValueCaps;
        internal ushort NumberInputDataIndices;
        internal ushort NumberOutputButtonCaps;
        internal ushort NumberOutputValueCaps;
        internal ushort NumberOutputDataIndices;
        internal ushort NumberFeatureButtonCaps;
        internal ushort NumberFeatureValueCaps;
        internal ushort NumberFeatureDataIndices;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle handle, IntPtr overlapped);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps capabilities);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid hid, IntPtr enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid hid, uint index, ref DeviceInterfaceData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref DeviceInterfaceData data, IntPtr detail,
        int size, out int required, IntPtr device);

    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}
