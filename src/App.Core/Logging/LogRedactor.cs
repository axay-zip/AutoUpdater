using System.Text.RegularExpressions;

namespace AutoUpdater.Core.Logging;

/// <summary>
/// Removes sensitive data before anything is written to disk or copied as "diagnostics":
/// user profile paths, user name, machine name, e-mail addresses, and key=value secrets / bearer tokens.
/// </summary>
public sealed partial class LogRedactor
{
    private readonly string? userProfile;
    private readonly string? userName;
    private readonly string? machineName;

    public LogRedactor(string? userProfile, string? userName, string? machineName)
    {
        this.userProfile = string.IsNullOrWhiteSpace(userProfile) ? null : userProfile.TrimEnd('\\');
        // Very short names would redact too much ordinary text.
        this.userName = userName is { Length: >= 3 } ? userName : null;
        this.machineName = machineName is { Length: >= 3 } ? machineName : null;
    }

    public static LogRedactor ForCurrentUser() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.UserName,
        Environment.MachineName);

    public string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var result = text;
        if (userProfile is not null)
        {
            result = result.Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }

        result = UsersPathRegex().Replace(result, "%USERPROFILE%");
        result = EmailRegex().Replace(result, "<email>");
        result = SecretKeyValueRegex().Replace(result, m => $"{m.Groups["key"].Value}=<redacted>");
        result = BearerRegex().Replace(result, "Bearer <redacted>");

        if (userName is not null)
        {
            result = Regex.Replace(result, $@"\b{Regex.Escape(userName)}\b", "<user>", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }

        if (machineName is not null)
        {
            result = Regex.Replace(result, $@"\b{Regex.Escape(machineName)}\b", "<machine>", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }

        return result;
    }

    [GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex UsersPathRegex();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?<key>password|passwd|pwd|token|secret|api[_-]?key|access[_-]?key|authorization)\s*[=:]\s*[^\s;,&]+", RegexOptions.IgnoreCase)]
    private static partial Regex SecretKeyValueRegex();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9._~+/=-]+", RegexOptions.IgnoreCase)]
    private static partial Regex BearerRegex();
}
