using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ControlYourDrivers.Core.Native;

public readonly record struct RollbackDriverResult(bool Succeeded, bool RebootRequired, int ErrorCode, string Message);

public static class NewDevInterop
{
    private const uint DIGCF_ALLCLASSES = 0x00000004;
    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint ROLLBACK_FLAG_NO_UI = 0x00000001;
    private const int ERROR_NO_MORE_ITEMS = 259;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        IntPtr classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiOpenDeviceInfoW(
        IntPtr deviceInfoSet,
        string deviceInstanceId,
        IntPtr hwndParent,
        uint openFlags,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DiRollbackDriver(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        IntPtr hwndParent,
        uint flags,
        out bool needReboot);

    public static RollbackDriverResult RollbackDeviceDriver(string deviceInstanceId)
    {
        if (string.IsNullOrWhiteSpace(deviceInstanceId))
        {
            return new RollbackDriverResult(false, false, -1, "InstanceId vacío.");
        }

        var deviceInfoSet = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_ALLCLASSES | DIGCF_PRESENT);
        if (deviceInfoSet == INVALID_HANDLE_VALUE || deviceInfoSet == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            return new RollbackDriverResult(false, false, err, new Win32Exception(err).Message);
        }

        try
        {
            var devInfoData = new SP_DEVINFO_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>()
            };

            if (!SetupDiOpenDeviceInfoW(deviceInfoSet, deviceInstanceId, IntPtr.Zero, 0, ref devInfoData))
            {
                var err = Marshal.GetLastWin32Error();
                return new RollbackDriverResult(false, false, err, $"No se pudo abrir el dispositivo: {new Win32Exception(err).Message}");
            }

            if (!DiRollbackDriver(deviceInfoSet, ref devInfoData, IntPtr.Zero, ROLLBACK_FLAG_NO_UI, out var needReboot))
            {
                var err = Marshal.GetLastWin32Error();
                if (err == ERROR_NO_MORE_ITEMS)
                {
                    return new RollbackDriverResult(false, false, err, "Windows no conserva una versión anterior de este controlador.");
                }

                return new RollbackDriverResult(false, false, err, new Win32Exception(err).Message);
            }

            return new RollbackDriverResult(true, needReboot, 0,
                needReboot ? "Controlador revertido. Es necesario reiniciar para completar el cambio." : "Controlador revertido correctamente.");
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }
    }
}
