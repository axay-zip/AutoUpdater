using System.Reflection;

namespace AutoUpdater.Core;

/// <summary>The version compiled into every assembly (Directory.Build.props → Version).</summary>
public static class AppVersionInfo
{
    static AppVersionInfo()
    {
        var version = typeof(AppVersionInfo).Assembly.GetName().Version ?? new Version(0, 0);
        Current = new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
        Display = $"{Current.Major}.{Current.Minor}.{Current.Build}";
    }

    /// <summary>Three-part version used for display and for comparing GitHub releases.</summary>
    public static Version Current { get; }

    /// <summary>Text shown in the title bar and Settings, for example <c>0.1.0</c>.</summary>
    public static string Display { get; }

    public static string ProductName =>
        typeof(AppVersionInfo).Assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "AutoUpdater";
}
