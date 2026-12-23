using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SyncBridge.Core;

namespace SyncBridge.Platform;

/// <summary>Logs in to \\server\share paths that need a user name and password, and keeps those passwords encrypted.</summary>
public static class NetworkConnector
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SyncBridge.v1.share-login");

    public static string Protect(string plain) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));

    public static string? Unprotect(string? protectedB64)
    {
        if (string.IsNullOrEmpty(protectedB64)) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedB64), Entropy, DataProtectionScope.CurrentUser)); }
        catch { return null; } // saved by another Windows user or corrupted
    }

    /// <summary>\\server\share\a\b → \\server\share</summary>
    public static string? ShareRoot(string path)
    {
        var p = path.Replace('/', '\\');
        if (!p.StartsWith(@"\\")) return null;
        var parts = p.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $@"\\{parts[0]}\{parts[1]}" : null;
    }

    public static async Task ConnectAsync(Endpoint ep, CancellationToken ct, string? plainPassword = null)
    {
        if (!ep.IsNetworkPath || string.IsNullOrWhiteSpace(ep.UserName)) return; // uses the Windows sign-in
        var share = ShareRoot(ep.Path) ?? throw new IOException($"'{ep.Path}' isn't a complete network path. Use the form \\\\server\\share\\folder.");
        string? pw = plainPassword ?? Unprotect(ep.ProtectedPassword);

        int rc = await Task.Run(() =>
        {
            var nr = new NETRESOURCE { dwType = RESOURCETYPE_DISK, lpRemoteName = share };
            return WNetAddConnection2(ref nr, pw, ep.UserName, 0);
        }, ct).WaitAsync(TimeSpan.FromSeconds(45), ct);

        switch (rc)
        {
            case 0:
            case ERROR_ALREADY_ASSIGNED:
                return;
            case ERROR_SESSION_CREDENTIAL_CONFLICT:
                // Windows already has a connection to this server under another login. Fine if the folder is reachable.
                if (await SyncService.ExistsAsync(ep.Path, ct)) return;
                throw new IOException($"Windows is already connected to {share.Split('\\', StringSplitOptions.RemoveEmptyEntries)[0]} with a different user name. " +
                                      "Use the same login in both places, or disconnect the other connection (in File Explorer, or with \"net use\") and try again.");
            case ERROR_LOGON_FAILURE:
            case ERROR_INVALID_PASSWORD:
                throw new IOException($"The user name or password for {share} was rejected.");
            case ERROR_BAD_NETPATH:
            case ERROR_BAD_NET_NAME:
            case ERROR_NO_NETWORK:
                throw new IOException($"Can't reach {share}. Check that the computer or NAS is on and the share name is right.");
            default:
                throw new IOException($"Couldn't connect to {share}: {new Win32Exception(rc).Message}");
        }
    }

    const int RESOURCETYPE_DISK = 1;
    const int ERROR_ALREADY_ASSIGNED = 85;
    const int ERROR_INVALID_PASSWORD = 86;
    const int ERROR_BAD_NETPATH = 53;
    const int ERROR_BAD_NET_NAME = 67;
    const int ERROR_NO_NETWORK = 1222;
    const int ERROR_LOGON_FAILURE = 1326;
    const int ERROR_SESSION_CREDENTIAL_CONFLICT = 1219;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NETRESOURCE
    {
        public int dwScope, dwType, dwDisplayType, dwUsage;
        public string? lpLocalName, lpRemoteName, lpComment, lpProvider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetAddConnection2(ref NETRESOURCE netResource, string? password, string? username, int flags);
}
