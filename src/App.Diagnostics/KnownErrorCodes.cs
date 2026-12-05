using AutoUpdater.Core.Diagnostics;

namespace AutoUpdater.Diagnostics;

/// <summary>
/// Exit codes / HRESULTs that map to a root-cause category.
///
/// Sources:
///  * Win32 / HRESULT_FROM_WIN32 / WinINet / MSI values are documented Windows error codes.
///  * WinGet codes (0x8A15xxxx) follow the winget-cli "returnCodes.md" document
///    (https://github.com/microsoft/winget-cli/blob/master/doc/windows/package-manager/winget/returnCodes.md).
///    VERIFY: entries marked "VERIFY" below should be re-checked against that file for the winget version you target.
///  * Windows Update Agent codes (0x8024xxxx) follow the WUA error code reference on learn.microsoft.com.
/// </summary>
public static class KnownErrorCodes
{
    public sealed record CodeInfo(string Symbol, FailureCategory Category);

    public static readonly IReadOnlyDictionary<uint, CodeInfo> Map = new Dictionary<uint, CodeInfo>
    {
        // ---- Win32 / HRESULT_FROM_WIN32 ----
        [0x80070005] = new("E_ACCESSDENIED", FailureCategory.PermissionDenied),
        [5] = new("ERROR_ACCESS_DENIED", FailureCategory.PermissionDenied),
        [0x80070020] = new("ERROR_SHARING_VIOLATION", FailureCategory.AppRunningFileLocked),
        [32] = new("ERROR_SHARING_VIOLATION", FailureCategory.AppRunningFileLocked),
        [0x80070070] = new("ERROR_DISK_FULL", FailureCategory.DiskFull),
        [112] = new("ERROR_DISK_FULL", FailureCategory.DiskFull),
        [0x800704C7] = new("ERROR_CANCELLED", FailureCategory.UacDeclined),
        [1223] = new("ERROR_CANCELLED", FailureCategory.UacDeclined),
        [0x80070659] = new("HRESULT_FROM_WIN32(ERROR_INSTALL_PACKAGE_REJECTED)",FailureCategory.PolicyBlocked),
        [0x800B0100] = new("TRUST_E_NOSIGNATURE", FailureCategory.SignatureInvalid),
        [0x80096010] = new("TRUST_E_BAD_DIGEST", FailureCategory.SignatureInvalid),

        // ---- MSI exit codes ----
        [1602] = new("ERROR_INSTALL_USEREXIT", FailureCategory.Cancelled),
        [1618] = new("ERROR_INSTALL_ALREADY_RUNNING", FailureCategory.AnotherInstallInProgress),
        [1625] = new("ERROR_INSTALL_PACKAGE_REJECTED", FailureCategory.PolicyBlocked),
        [1641] = new("ERROR_SUCCESS_REBOOT_INITIATED", FailureCategory.RebootRequired),
        [3010] = new("ERROR_SUCCESS_REBOOT_REQUIRED", FailureCategory.RebootRequired),

        // ---- WinINet / WinHTTP (as HRESULT 0x80072xxx) ----
        [0x80072EE2] = new("ERROR_INTERNET_TIMEOUT", FailureCategory.NetworkTimeout),
        [0x80072EE7] = new("ERROR_INTERNET_NAME_NOT_RESOLVED", FailureCategory.NetworkUnavailable),
        [0x80072EFD] = new("ERROR_INTERNET_CANNOT_CONNECT", FailureCategory.NetworkUnavailable),
        [0x80072EFE] = new("ERROR_INTERNET_CONNECTION_ABORTED", FailureCategory.NetworkTimeout),
        [0x80072F8F] = new("ERROR_INTERNET_SECURE_FAILURE", FailureCategory.ProxyOrTlsBlocked),
        [0x80072F7D] = new("ERROR_INTERNET_SECURITY_CHANNEL_ERROR", FailureCategory.ProxyOrTlsBlocked),

        // ---- MSIX / Appx deployment ----
        [0x80073D02] = new("ERROR_PACKAGES_IN_USE", FailureCategory.AppRunningFileLocked),
        [0x80073CF3] = new("ERROR_INSTALL_RESOLVE_DEPENDENCY_FAILED", FailureCategory.DependencyMissing),
        [0x80073CFF] = new("ERROR_INSTALL_POLICY_FAILURE (sideloading disabled)", FailureCategory.PolicyBlocked),

        // ---- Windows Update Agent ----
        [0x80240017] = new("WU_E_NOT_APPLICABLE", FailureCategory.DriverNotApplicable),
        [0x8024001E] = new("WU_E_SERVICE_STOP", FailureCategory.WindowsUpdateServiceUnavailable),
        [0x8024402C] = new("WU_E_PT_WINHTTP_NAME_NOT_RESOLVED", FailureCategory.NetworkUnavailable),
        [0x80244022] = new("WU_E_PT_HTTP_STATUS_SERVICE_UNAVAIL", FailureCategory.NetworkTimeout),
        [0x80240438] = new("WU_E_PT_ENDPOINT_UNREACHABLE", FailureCategory.NetworkUnavailable),

        // ---- WinGet (APPINSTALLER_CLI_ERROR_*) ----
        [0x8A150011] = new("APPINSTALLER_CLI_ERROR_INSTALLER_HASH_MISMATCH", FailureCategory.HashMismatch),
        [0x8A150014] = new("APPINSTALLER_CLI_ERROR_NO_APPLICATIONS_FOUND", FailureCategory.PackageNotFound),
        [0x8A15002B] = new("APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE", FailureCategory.NoApplicableUpdate),
        [0x8A150101] = new("APPINSTALLER_CLI_ERROR_INSTALL_PACKAGE_IN_USE", FailureCategory.AppRunningFileLocked),
        [0x8A150102] = new("APPINSTALLER_CLI_ERROR_INSTALL_INSTALL_IN_PROGRESS", FailureCategory.AnotherInstallInProgress), // VERIFY
        [0x8A150103] = new("APPINSTALLER_CLI_ERROR_INSTALL_FILE_IN_USE", FailureCategory.AppRunningFileLocked), // VERIFY
        [0x8A150104] = new("APPINSTALLER_CLI_ERROR_INSTALL_MISSING_DEPENDENCY", FailureCategory.DependencyMissing), // VERIFY
        [0x8A150105] = new("APPINSTALLER_CLI_ERROR_INSTALL_DISK_FULL", FailureCategory.DiskFull), // VERIFY
        [0x8A150107] = new("APPINSTALLER_CLI_ERROR_INSTALL_NO_NETWORK", FailureCategory.NetworkUnavailable), // VERIFY
        [0x8A150109] = new("APPINSTALLER_CLI_ERROR_INSTALL_REBOOT_REQUIRED_TO_FINISH", FailureCategory.RebootRequired), // VERIFY
        [0x8A15010C] = new("APPINSTALLER_CLI_ERROR_INSTALL_CANCELLED_BY_USER", FailureCategory.Cancelled), // VERIFY
        [0x8A15010F] = new("APPINSTALLER_CLI_ERROR_INSTALL_BLOCKED_BY_POLICY", FailureCategory.PolicyBlocked), // VERIFY
    };

    public static bool TryGet(int code, out CodeInfo info) => Map.TryGetValue(unchecked((uint)code), out info!);

    /// <summary>"0x80070020 (ERROR_SHARING_VIOLATION)" or "1618 (ERROR_INSTALL_ALREADY_RUNNING)".</summary>
    public static string Format(int code)
    {
        var u = unchecked((uint)code);
        var text = u > 0xFFFF ? $"0x{u:X8}" : code.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return TryGet(code, out var info) ? $"{text} ({info.Symbol})" : text;
    }
}
