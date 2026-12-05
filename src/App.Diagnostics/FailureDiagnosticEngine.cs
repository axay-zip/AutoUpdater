using System.ComponentModel;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using AutoUpdater.Core.Diagnostics;

namespace AutoUpdater.Diagnostics;

/// <summary>
/// Classifies a failure (exception, exit code / HRESULT, tool output) into a <see cref="FailureCategory"/> and builds a
/// plain-language explanation plus numbered manual remediation steps tailored to the item and its source.
/// Order of evidence: exception type → known exit code → output text patterns → stage-based fallback.
/// </summary>
public sealed partial class FailureDiagnosticEngine : IFailureDiagnosticEngine
{
    private static readonly (Regex Pattern, FailureCategory Category)[] TextRules =
    [
        (Rx(@"device not present|no matching device|device is not connected"), FailureCategory.DeviceNotPresent),
        (Rx(@"hash (does not match|mismatch)|installer hash"), FailureCategory.HashMismatch),
        (Rx(@"currently running|in use by another process|being used by another process|close the application|packages? in use"), FailureCategory.AppRunningFileLocked),
        (Rx(@"another installation is (already )?in progress|install(ation)? in progress"), FailureCategory.AnotherInstallInProgress),
        (Rx(@"(certificate|ssl|tls|secure channel|schannel)"), FailureCategory.ProxyOrTlsBlocked),
        (Rx(@"proxy|407"), FailureCategory.ProxyOrTlsBlocked),
        (Rx(@"timed? ?out|timeout"), FailureCategory.NetworkTimeout),
        (Rx(@"no internet|network is unreachable|could not resolve|name not resolved|no such host|unable to connect|connection (was )?(reset|refused)"), FailureCategory.NetworkUnavailable),
        // Policy must be tested before "administrator" so "disabled by your administrator" is not read as a permission error.
        (Rx(@"blocked by (group )?policy|disabled by (your )?(organization|administrator|policy)|forbidden by system policy"), FailureCategory.PolicyBlocked),
        (Rx(@"access is denied|run as administrator|requires administrator|elevation|requires admin|permission denied"), FailureCategory.PermissionDenied),
        (Rx(@"\binteractive\b|user interaction|requires user input"), FailureCategory.InteractiveInstallerRequired),
        (Rx(@"no silent package available|no silent|cannot be upgraded using winget|upgrade.*(not supported|unavailable)|install technology.*different"), FailureCategory.NoSilentPackage),
        (Rx(@"no applicable (update|upgrade|installer)|no newer package versions"), FailureCategory.NoApplicableUpdate),
        (Rx(@"no package found|no installed package found"), FailureCategory.PackageNotFound),
        (Rx(@"not enough (disk )?space|disk (is )?full"), FailureCategory.DiskFull),
        (Rx(@"restart (is )?required|reboot (is )?required"), FailureCategory.RebootRequired),
        (Rx(@"signature|not (digitally )?signed|untrusted publisher"), FailureCategory.SignatureInvalid),
        (Rx(@"(microsoft )?store (is )?(not available|unavailable|disabled)|app installer (is )?(missing|not installed)|winget.*not (found|recognized)"), FailureCategory.StoreOrAppInstallerMissing),
        (Rx(@"dependenc"), FailureCategory.DependencyMissing),
    ];

    public FailureDiagnosis Diagnose(FailureContext context)
    {
        var (category, code) = Classify(context);
        return RemediationCatalog.Build(category, context, code);
    }

    internal static (FailureCategory Category, string? CodeDisplay) Classify(FailureContext context)
    {
        string? codeDisplay = context.ExitCode is { } c ? KnownErrorCodes.Format(c) : null;

        // 1) Exceptions
        switch (context.Exception)
        {
            case OperationCanceledException:
                return (FailureCategory.Cancelled, codeDisplay);
            case Win32Exception w when w.NativeErrorCode == 1223:
                return (FailureCategory.UacDeclined, "1223 (ERROR_CANCELLED)");
            case Win32Exception w when w.NativeErrorCode == 2:
                return (context.Source is "winget" or "msstore" ? FailureCategory.StoreOrAppInstallerMissing : FailureCategory.PackageNotFound, "2 (ERROR_FILE_NOT_FOUND)");
            case UnauthorizedAccessException:
                return (FailureCategory.PermissionDenied, codeDisplay);
            case TimeoutException:
                return (FailureCategory.NetworkTimeout, codeDisplay);
            case HttpRequestException h when h.InnerException is System.Security.Authentication.AuthenticationException:
                return (FailureCategory.ProxyOrTlsBlocked, codeDisplay);
            case HttpRequestException or SocketException:
                return (FailureCategory.NetworkUnavailable, codeDisplay);
            case IOException io when io.HResult == unchecked((int)0x80070070):
                return (FailureCategory.DiskFull, KnownErrorCodes.Format(io.HResult));
            case IOException io when io.HResult == unchecked((int)0x80070020):
                return (FailureCategory.AppRunningFileLocked, KnownErrorCodes.Format(io.HResult));
            case System.Runtime.InteropServices.COMException com when KnownErrorCodes.TryGet(com.HResult, out var comInfo):
                return (comInfo.Category, KnownErrorCodes.Format(com.HResult));
        }

        // 2) Known exit codes
        if (context.ExitCode is { } exit && exit != 0 && KnownErrorCodes.TryGet(exit, out var info))
        {
            return (info.Category, codeDisplay);
        }

        // 3) Tool output text
        var text = string.Concat(context.Output, " ", context.Exception?.Message);
        foreach (var (pattern, category) in TextRules)
        {
            if (pattern.IsMatch(text))
            {
                return (category, codeDisplay);
            }
        }

        // 4) Fallback by stage
        return (context.Stage == FailureStage.Download ? FailureCategory.NetworkUnavailable : FailureCategory.Unknown, codeDisplay);
    }

    private static Regex Rx(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
}
