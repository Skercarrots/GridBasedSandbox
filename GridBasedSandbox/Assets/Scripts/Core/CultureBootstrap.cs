using System.Globalization;
using System.Threading;
using UnityEngine;

/// <summary>Forces invariant (English) culture so all number formatting uses '.' and system text stays English.</summary>
public static class CultureBootstrap
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Initialize()
    {
        CultureInfo c = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentCulture = c;
        CultureInfo.DefaultThreadCurrentUICulture = c;
        Thread.CurrentThread.CurrentCulture = c;
        Thread.CurrentThread.CurrentUICulture = c;
        CultureInfo.CurrentCulture = c;
        CultureInfo.CurrentUICulture = c;
    }
}
