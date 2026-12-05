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
