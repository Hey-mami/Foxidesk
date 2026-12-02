using System.Runtime.InteropServices;

namespace FoxiDesk.Desktop.Services;

/// <summary>Windows ağ profili (NLM_NETWORK_CATEGORY): Ortak, Özel, Etki alanı.</summary>
public enum NetworkCategory
{
    Public = 0,
    Private = 1,
    DomainAuthenticated = 2,
}

/// <summary>
/// Bağlı ağların Windows profilini okur (S3-12, design.md "Ortak ağda" ipucu): Network List Manager COM API'si,
/// <c>INetworkListManager.GetNetworks(NLM_ENUM_NETWORK_CONNECTED)</c> → <c>INetwork.GetCategory</c>.
/// Elle yazılmış COM arayüzleri (yeni paket yok, ADR-006). Yalnızca okur; ağ trafiği üretmez.
/// </summary>
public static class NetworkProfile
{
    private const int NlmEnumNetworkConnected = 0x01;

    /// <summary>Bağlı ağların profilleri. Okunamazsa (COM hatası, eski Windows) null; hata günlüğe yazılır, fırlatılmaz.</summary>
    public static IReadOnlyList<NetworkCategory>? ConnectedCategories()
    {
        if (!OperatingSystem.IsWindows()) return null;
        INetworkListManager? nlm = null;
        IEnumNetworks? list = null;
        try
        {
            nlm = (INetworkListManager)new NetworkListManagerClass();
            list = nlm.GetNetworks(NlmEnumNetworkConnected);
            var result = new List<NetworkCategory>();
            var one = new INetwork[1];
            // Üst sınır: bozuk bir sayaç sonsuz döngüye sokmasın.
            for (var guard = 0; guard < 64; guard++)
            {
                one[0] = null!;
                var hr = list.Next(1, one, out var fetched);
                if (hr != 0 || fetched == 0 || one[0] == null) break;
                try
                {
                    result.Add(one[0].GetCategory());
                }
                finally
                {
                    Marshal.ReleaseComObject(one[0]);
                }
            }
            return result;
        }
        catch (Exception e)
        {
            AppLog.Error("Ağ profili okunamadı", e);
            return null;
        }
        finally
        {
            if (list != null) Marshal.ReleaseComObject(list);
            if (nlm != null) Marshal.ReleaseComObject(nlm);
        }
    }

    // ───────────────────────────── COM (netlistmgr.h) ─────────────────────────────
    // Çift (dual) arayüzler: IDispatch yuvalarını çalışma zamanı ekler; yöntemler vtable sırasıyla bildirilir.
    // Kullanılmayan ara yuvalar yer tutucudur (hiç çağrılmaz).

    [ComImport, Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")]
    private class NetworkListManagerClass;

    [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkListManager
    {
        IEnumNetworks GetNetworks(int flags);
    }

    [ComImport, Guid("DCB00003-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IEnumNetworks
    {
        void ReservedNewEnum(); // get__NewEnum

        [PreserveSig]
        int Next(uint celt, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] INetwork[] elements, out uint fetched);
    }

    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetwork
    {
        void ReservedGetName();
        void ReservedSetName();
        void ReservedGetDescription();
        void ReservedSetDescription();
        void ReservedGetNetworkId();
        void ReservedGetDomainType();
        void ReservedGetNetworkConnections();
        void ReservedGetTimeCreatedAndConnected();
        void ReservedIsConnectedToInternet();
        void ReservedIsConnected();
        void ReservedGetConnectivity();
        NetworkCategory GetCategory();
    }
}
