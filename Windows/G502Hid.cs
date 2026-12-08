using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace KeyboardTyper;

internal sealed class G502Hid : IDisposable
{
    private const int ReportSize = 20;
    private const int ReplyTimeout = 400;
    private const byte LongReport = 0x11, DirectDevice = 0xFF;
    private readonly FileStream reader, writer;
    private readonly byte deviceIndex;
    private readonly byte[] readBuffer = new byte[ReportSize];
    private Task<int>? pendingRead;
    private byte requestId, spy, profiles;

    private G502Hid(FileStream reader, FileStream writer, byte deviceIndex = DirectDevice) =>
        (this.reader, this.writer, this.deviceIndex) = (reader, writer, deviceIndex);

    internal static G502Hid Open()
    {
        var (path, devIdx) = FindDevice();
        var reader = OpenStream(path, FileAccess.Read);
        try
        {
            var writer = OpenStream(path, FileAccess.Write);
            return new G502Hid(reader, writer, devIdx);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private static FileStream OpenStream(string path, FileAccess access)
    {
        const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
        const uint ShareReadAndWrite = 3, OpenExisting = 3, Overlapped = 0x40000000;
        // The path-based FileStream constructor can reject a non-file HID endpoint.
        SafeFileHandle handle = CreateFile(path, access == FileAccess.Read ? GenericRead : GenericWrite,
            ShareReadAndWrite, IntPtr.Zero, OpenExisting, Overlapped, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            handle.Dispose();
            throw new IOException($"无法打开 G502 HERO 的 HID 接口：{error.Message}", error);
        }
        // Each transfer is a complete HID report. Avoid buffering or flushing it as a disk file.
        try { return new FileStream(handle, access, bufferSize: 1, isAsync: true); }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal void Initialize()
    {
        // Resolve HID++ feature indices on each connection. They are assigned by firmware.
        spy = Request(0, 0, 0x81, 0x10)[4];
        profiles = Request(0, 0, 0x81, 0x00)[4];
        if (spy == 0 || profiles == 0 || Request(spy, 0)[4] != TriggerInput.G502SlotCount)
            throw new IOException("当前 G502 HERO 固件未提供预期的物理按键接口。");
    }

    internal byte Mode => Request(profiles, 2)[4];
    internal void SetMode(byte mode) => Request(profiles, 1, mode);
    internal byte[] Mapping
    {
        get
        {
            var mapping = new byte[TriggerInput.G502SlotCount];
            Array.Copy(Request(spy, 3), 4, mapping, 0, mapping.Length);
            return mapping;
        }
        set => Request(spy, 4, value);
    }
    internal void StartSpy() => Request(spy, 1);
    internal void StopSpy() => Request(spy, 2);

    internal int? ReadMask(int timeout)
    {
        if (Read(timeout) is { } report && report[0] == LongReport && report[1] == deviceIndex &&
            report[2] == spy && report[3] == 0)
            return (report[4] << 8 | report[5]) & TriggerInput.G502Mask;
        return null;
    }

    private byte[] Request(byte feature, byte function, params byte[] parameters)
    {
        byte tag = (byte)((function << 4) | (requestId++ % 15 + 1));
        var request = new byte[ReportSize];
        request[0] = LongReport;
        request[1] = deviceIndex;
        request[2] = feature;
        request[3] = tag;
        parameters.CopyTo(request, 4);
        Await(writer.WriteAsync(request, 0, request.Length), ReplyTimeout);

        var clock = Stopwatch.StartNew();
        int remaining;
        while ((remaining = ReplyTimeout - (int)clock.ElapsedMilliseconds) > 0 && Read(remaining) is { } reply)
        {
            if (reply[0] != LongReport || reply[1] != deviceIndex)
                continue;
            if (reply[2] == feature && reply[3] == tag)
                return reply;
            if (reply[2] == 0xFF && reply[3] == feature && reply[4] == tag)
                throw new IOException($"G502 HERO 拒绝 HID++ 请求（0x{reply[5]:X2}）。");
        }
        throw new IOException("G502 HERO 未回复 HID++ 请求。");
    }

    private byte[]? Read(int timeout)
    {
        pendingRead ??= reader.ReadAsync(readBuffer, 0, readBuffer.Length);
        if (!Await(pendingRead, timeout, throwOnTimeout: false))
            return null;
        int bytes = pendingRead.GetAwaiter().GetResult();
        pendingRead = null;
        if (bytes != ReportSize)
            throw new IOException("G502 HERO 的 HID 连接已中断。");
        return readBuffer;
    }

    private static bool Await(Task task, int timeout, bool throwOnTimeout = true)
    {
        try
        {
            if (task.Wait(timeout))
                return true;
        }
        catch (AggregateException error)
        {
            throw new IOException("G502 HERO 的 HID 连接已中断。", error.GetBaseException());
        }
        if (throwOnTimeout)
            throw new IOException("G502 HERO 的 HID 写入超时。");
        return false;
    }

    private static (string Path, byte DeviceIndex) FindDevice()
    {
        var hid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        const uint PresentAndDeviceInterface = 0x12;
        IntPtr set = SetupDiGetClassDevs(ref hid, IntPtr.Zero, IntPtr.Zero, PresentAndDeviceInterface);
        if (set == new IntPtr(-1))
            throw new IOException("无法枚举 Windows HID 设备。");

        string? found = null;
        try
        {
            var item = new DeviceInterfaceData { Size = Marshal.SizeOf<DeviceInterfaceData>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref item); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref item, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                if (size <= 0)
                    continue;
                IntPtr detail = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref item, detail, size, out _, IntPtr.Zero))
                        continue;
                    string? path = Marshal.PtrToStringUni(IntPtr.Add(detail, sizeof(int)));
                    if (path is null || path.IndexOf("vid_046d&pid_c08b&mi_01&col05#", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    if (found is not null)
                        throw new IOException("连接了多只 G502 HERO。请只保留要用于直连触发的鼠标。");
                    found = path;
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        if (found is not null)
            return (found, DirectDevice);
        if (LogitechHid.FindSpyDevice() is { } generic)
            return generic;
        throw new IOException("未找到支持 HID++ 0x8110 按键直连的罗技鼠标（如 G502 HERO / LIGHTSPEED）。");
    }

    public void Dispose()
    {
        try { writer.Dispose(); }
        finally
        {
            if (pendingRead is { IsCompleted: false })
                CancelIoEx(reader.SafeFileHandle, IntPtr.Zero);
            reader.Dispose();
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle handle, IntPtr overlapped);

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInterfaceData
    {
        internal int Size;
        private Guid deviceInterfaceClass;
        private int flags;
        private IntPtr reserved;
    }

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
