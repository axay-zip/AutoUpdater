using System.Runtime.InteropServices;

namespace AutoUpdater.Security.Interop;

/// <summary>Win32 declarations written from the public Windows documentation (learn.microsoft.com).</summary>
internal static class SecurityNative
{
    /// <summary>SystemSpeculationControlInformation (documented by Microsoft for Spectre/Meltdown status reporting).</summary>
    public const int SystemSpeculationControlInformation = 201;

    /// <summary>SystemKernelVaShadowInformation (kernel VA shadowing = Meltdown mitigation).</summary>
    public const int SystemKernelVaShadowInformation = 196;

    [DllImport("ntdll.dll")]
    public static extern int NtQuerySystemInformation(int systemInformationClass, out uint systemInformation, int length, out int returnLength);

    [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
    public static extern int BCryptOpenAlgorithmProvider(out IntPtr handle, string algorithmId, string? implementation, uint flags);

    [DllImport("bcrypt.dll")]
    public static extern int BCryptCloseAlgorithmProvider(IntPtr handle, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    public struct TbsDeviceInfo
    {
        public uint StructVersion;
        public uint TpmVersion; // 1 = TPM 1.2, 2 = TPM 2.0
        public uint TpmInterfaceType;
        public uint TpmImpRevision;
    }

    [DllImport("tbs.dll")]
    public static extern uint Tbsi_GetDeviceInfo(uint size, out TbsDeviceInfo info);

    /// <summary>Returns the NTSTATUS of opening a CNG algorithm provider (0 = available).</summary>
    public static int ProbeCngAlgorithm(string algorithmId)
    {
        var status = BCryptOpenAlgorithmProvider(out var handle, algorithmId, null, 0);
        if (status == 0)
        {
            _ = BCryptCloseAlgorithmProvider(handle, 0); // closing a probe handle; failure is irrelevant
        }

        return status;
    }

    public static uint? QueryFlags(int infoClass) =>
        NtQuerySystemInformation(infoClass, out var flags, sizeof(uint), out _) == 0 ? flags : null;
}
