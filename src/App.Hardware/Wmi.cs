using System.Management;

namespace AutoUpdater.Hardware;

/// <summary>Small, exception-safe helpers over System.Management (WMI/CIM).</summary>
internal static class Wmi
{
    public static IReadOnlyList<ManagementBaseObject> Query(string wql, string scope = @"root\cimv2")
    {
        using var searcher = new ManagementObjectSearcher(scope, wql);
        using var results = searcher.Get();
        return results.Cast<ManagementBaseObject>().ToList();
    }

    /// <summary>Runs a query and returns an empty list (plus a warning) instead of throwing.</summary>
    public static IReadOnlyList<ManagementBaseObject> TryQuery(string wql, ICollection<string>? warnings = null, string scope = @"root\cimv2")
    {
        try
        {
            return Query(wql, scope);
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            warnings?.Add($"{wql.Split(' ').LastOrDefault()}: {ex.Message.Trim()}");
            return [];
        }
    }

    public static object? Get(ManagementBaseObject o, string property)
    {
        try
        {
            return o[property];
        }
        catch (ManagementException)
        {
            return null;
        }
    }

    public static string? Str(ManagementBaseObject o, string property)
    {
        var s = Get(o, property)?.ToString()?.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    public static ulong? ULong(ManagementBaseObject o, string property) =>
        Get(o, property) is { } v && ulong.TryParse(v.ToString(), out var r) ? r : null;

    public static int? Int(ManagementBaseObject o, string property) =>
        Get(o, property) is { } v && int.TryParse(v.ToString(), out var r) ? r : null;

    public static bool? Bool(ManagementBaseObject o, string property) => Get(o, property) as bool?;

    /// <summary>Converts a CIM DATETIME string (yyyymmddHHMMSS.mmmmmmsUUU) to DateTime.</summary>
    public static DateTime? Date(ManagementBaseObject o, string property)
    {
        var s = Str(o, property);
        if (s is null)
        {
            return null;
        }

        try
        {
            return ManagementDateTimeConverter.ToDateTime(s);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
