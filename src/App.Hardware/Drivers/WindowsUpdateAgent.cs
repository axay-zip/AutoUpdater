using System.Runtime.InteropServices;

namespace AutoUpdater.Hardware.Drivers;

/// <summary>A driver update offered by Windows Update (IWindowsDriverUpdate).</summary>
public sealed record WuDriverUpdate(
    string UpdateId,
    string Title,
    string? HardwareId,
    string? DriverModel,
    string? DriverClass,
    string? DriverManufacturer,
    DateTime? DriverDate,
    bool EulaAccepted);

/// <summary>
/// Thin late-bound wrapper over the Windows Update Agent COM API (ProgID "Microsoft.Update.Session").
/// Late binding avoids shipping an interop assembly; the API is documented at learn.microsoft.com (Windows Update Agent API).
/// Searching works unelevated; downloading/installing requires administrator rights (done in the elevated worker).
/// </summary>
internal static class WindowsUpdateAgent
{
    public const string DriverCriteria = "IsInstalled=0 and Type='Driver' and IsHidden=0";

    public static dynamic CreateSession()
    {
        var type = Type.GetTypeFromProgID("Microsoft.Update.Session")
                   ?? throw new COMException("Windows Update Agent is not available.");
        dynamic session = Activator.CreateInstance(type)!;
        session.ClientApplicationID = "AutoUpdater";
        return session;
    }

    public static IReadOnlyList<WuDriverUpdate> SearchDrivers(out dynamic rawUpdates)
    {
        var session = CreateSession();
        dynamic searcher = session.CreateUpdateSearcher();
        dynamic result = searcher.Search(DriverCriteria);
        rawUpdates = result.Updates;

        var list = new List<WuDriverUpdate>();
        int count = rawUpdates.Count;
        for (var i = 0; i < count; i++)
        {
            dynamic u = rawUpdates[i];
            list.Add(new WuDriverUpdate(
                (string)u.Identity.UpdateID,
                (string)u.Title,
                TryGet<string>(() => u.DriverHardwareID),
                TryGet<string>(() => u.DriverModel),
                TryGet<string>(() => u.DriverClass),
                TryGet<string>(() => u.DriverManufacturer),
                TryGet<DateTime?>(() => (DateTime)u.DriverVerDate),
                TryGet<bool?>(() => (bool)u.EulaAccepted) ?? true));
        }

        return list;
    }

    /// <summary>Titles of offered, not-installed, non-hidden software (quality/feature/definition) updates.</summary>
    public static IReadOnlyList<string> SearchPendingSoftwareTitles()
    {
        var session = CreateSession();
        dynamic searcher = session.CreateUpdateSearcher();
        dynamic result = searcher.Search("IsInstalled=0 and IsHidden=0 and Type='Software'");
        dynamic updates = result.Updates;
        var titles = new List<string>();
        int count = updates.Count;
        for (var i = 0; i < count; i++)
        {
            titles.Add((string)updates[i].Title);
        }

        return titles;
    }

    /// <summary>
    /// Windows' own Automatic Updates history (ProgID "Microsoft.Update.AutoUpdate", IAutomaticUpdatesResults):
    /// last successful search and installation. Null values when unavailable.
    /// </summary>
    public static (DateTime? LastSearch, DateTime? LastInstall) GetAutomaticUpdatesResults()
    {
        try
        {
            var type = Type.GetTypeFromProgID("Microsoft.Update.AutoUpdate");
            if (type is null)
            {
                return (null, null);
            }

            dynamic au = Activator.CreateInstance(type)!;
            dynamic results = au.Results;
            return (TryGet<DateTime?>(() => (DateTime)results.LastSearchSuccessDate), TryGet<DateTime?>(() => (DateTime)results.LastInstallationSuccessDate));
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return (null, null);
        }
    }

    private static T? TryGet<T>(Func<T?> get)
    {
        try
        {
            return get();
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
        {
            return default;
        }
    }
}
