using System.Runtime.InteropServices;

namespace AutoUpdater.Hardware.Interop;

/// <summary>
/// Win32 declarations written from the public Windows API documentation (learn.microsoft.com).
/// </summary>
internal static class NativeMethods
{
    public const int SmMaximumTouches = 95; // SM_MAXIMUMTOUCHES

    [StructLayout(LayoutKind.Sequential)]
    public struct SystemPowerStatus
    {
        public byte ACLineStatus;        // 0 = offline, 1 = online, 255 = unknown
        public byte BatteryFlag;         // 8 = charging, 128 = no system battery, 255 = unknown
        public byte BatteryLifePercent;  // 0-100, 255 = unknown
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    public enum FirmwareType
    {
        Unknown = 0,
        Bios = 1,
        Uefi = 2,
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetFirmwareType(out FirmwareType firmwareType);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);
}
