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

    /// <summary>
    /// Offered, not-installed, non-hidden software (quality/feature/definition) updates with Microsoft's severity
    /// (IUpdate.MsrcSeverity), CVE ids (IUpdate.CveIDs) and KB numbers (IUpdate.KBArticleIDs).
    /// </summary>
    public static IReadOnlyList<Core.Models.PendingWindowsUpdate> SearchPendingSoftwareUpdates()
    {
        var session = CreateSession();
        dynamic searcher = session.CreateUpdateSearcher();
        dynamic result = searcher.Search("IsInstalled=0 and IsHidden=0 and Type='Software'");
        dynamic updates = result.Updates;
        var list = new List<Core.Models.PendingWindowsUpdate>();
        int count = updates.Count;
        for (var i = 0; i < count; i++)
        {
            dynamic u = updates[i];
            list.Add(new Core.Models.PendingWindowsUpdate(
                (string)u.Title,
                TryGet<string>(() => (string)u.MsrcSeverity) is { Length: > 0 } sev ? sev : null,
                ReadStrings(() => u.CveIDs),
                ReadStrings(() => u.KBArticleIDs).Select(k => "KB" + k).ToList()));
        }

        return list;
    }

    /// <summary>Reads an IStringCollection (Count + indexer) into a list; empty on any COM error.</summary>
    private static List<string> ReadStrings(Func<dynamic> get)
    {
        var values = new List<string>();
        try
        {
            dynamic collection = get();
            int n = collection.Count;
            for (var i = 0; i < n; i++)
            {
                values.Add((string)collection[i]);
            }
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
        {
        }

        return values;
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
