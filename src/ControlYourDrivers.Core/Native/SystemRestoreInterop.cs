using System.Runtime.InteropServices;

namespace ControlYourDrivers.Core.Native;

public readonly record struct RestorePointResult(bool Succeeded, int ErrorCode, string Message);

public static class SystemRestoreInterop
{
    private const uint BEGIN_SYSTEM_CHANGE = 100;
    private const uint END_SYSTEM_CHANGE = 101;
    private const uint DEVICE_DRIVER_INSTALL = 10;
    private const int MAX_DESC_W = 256;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RESTOREPOINTINFOW
    {
        public uint dwEventType;
        public uint dwRestorePtType;
        public long llSequenceNumber;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MAX_DESC_W)]
        public string szDescription;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STATEMGRSTATUS
    {
        public uint nStatus;
        public long llSequenceNumber;
    }

    [DllImport("srclient.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SRSetRestorePointW(
        ref RESTOREPOINTINFOW pRestorePtSpec,
        out STATEMGRSTATUS pSMgrStatus);

    public static RestorePointResult CreateRestorePoint(string description)
    {
        try
        {
            var safeDescription = description.Length >= MAX_DESC_W
                ? description[..(MAX_DESC_W - 1)]
                : description;

            var beginInfo = new RESTOREPOINTINFOW
            {
                dwEventType = BEGIN_SYSTEM_CHANGE,
                dwRestorePtType = DEVICE_DRIVER_INSTALL,
                llSequenceNumber = 0,
                szDescription = safeDescription
            };

            if (!SRSetRestorePointW(ref beginInfo, out var beginStatus) || beginStatus.nStatus != 0)
            {
                var status = (int)beginStatus.nStatus;
                var msg = status switch
                {
                    1058 => "La Protección del Sistema (Restaurar sistema) está deshabilitada en Windows.",
                    112 => "No hay espacio suficiente en disco para crear el punto de restauración.",
                    5 => "Se requieren permisos de Administrador para crear un punto de restauración.",
                    _ => $"SRSetRestorePointW devolvió el código {status}."
                };
                return new RestorePointResult(false, status, msg);
            }

            var endInfo = new RESTOREPOINTINFOW
            {
                dwEventType = END_SYSTEM_CHANGE,
                dwRestorePtType = DEVICE_DRIVER_INSTALL,
                llSequenceNumber = beginStatus.llSequenceNumber,
                szDescription = safeDescription
            };

            SRSetRestorePointW(ref endInfo, out var endStatus);
            return new RestorePointResult(
                true,
                (int)endStatus.nStatus,
                $"Punto de restauración creado (#{beginStatus.llSequenceNumber}).");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException)
        {
            return new RestorePointResult(false, -1, ex.Message);
        }
    }
}
