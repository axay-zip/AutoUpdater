using AutoUpdater.Core.Diagnostics;

namespace AutoUpdater.Core.Models;

public enum UpdateStage
{
    Queued,
    CheckingPrerequisites,
    Downloading,
    Verifying,
    Installing,
    Retrying,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>Live progress report for one item. <see cref="Percent"/> is null when indeterminate.</summary>
public sealed record UpdateProgress(string ItemKey, string ItemName, UpdateStage Stage, double? Percent = null, string? Message = null);

public enum UpdateOutcome
{
    Succeeded,
    SucceededRebootRequired,
    Failed,
    Cancelled,
    Skipped,
    DryRun,
}

/// <summary>Raw result returned by a provider for one update/install operation.</summary>
public sealed record ProviderOperationResult
{
    public bool Success { get; init; }

    public int? ExitCode { get; init; }

    public string Output { get; init; } = string.Empty;

    public bool RebootRequired { get; init; }

    /// <summary>Stage the operation reached when it stopped (used for diagnosis).</summary>
    public FailureStage Stage { get; init; } = FailureStage.Install;

    public Exception? Exception { get; init; }

    public static ProviderOperationResult Ok(string output = "", bool reboot = false, int exitCode = 0) =>
        new() { Success = true, Output = output, RebootRequired = reboot, ExitCode = exitCode };

    public static ProviderOperationResult Fail(int? exitCode, string output, FailureStage stage, Exception? ex = null) =>
        new() { Success = false, ExitCode = exitCode, Output = output, Stage = stage, Exception = ex };
}

/// <summary>Final, user-facing result for one item after retries and diagnosis.</summary>
public sealed record UpdateResult(string ItemKey, string ItemName, UpdateOutcome Outcome)
{
    public int? ExitCode { get; init; }

    public int Attempts { get; init; }

    public TimeSpan Duration { get; init; }

    public FailureDiagnosis? Diagnosis { get; init; }

    public string? Message { get; init; }

    public bool IsSuccess => Outcome is UpdateOutcome.Succeeded or UpdateOutcome.SucceededRebootRequired or UpdateOutcome.DryRun;
}

/// <summary>Options passed to providers for an update operation.</summary>
public sealed record UpdateRequestOptions
{
    public bool DryRun { get; init; }

    /// <summary>Allow an interactive installer UI (used by manual "retry interactively" actions).</summary>
    public bool Interactive { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(30);
}
