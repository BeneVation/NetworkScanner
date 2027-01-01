using System.Net;
using System.Net.Sockets;
using Android.Content;
using Android.Net;
using Android.Net.Wifi;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using NetworkScanner.Core;

namespace NetworkScanner.Platform.Android;

/// <summary>
/// Whether MAC addresses can be read depends on the Android version and on the targetSdkVersion in the manifest, so it is
/// tried once.
/// </summary>
/// <param name="context">The application context.</param>
/// <param name="requestPermission">Asks the user for one permission and returns whether it is granted.</param>
public sealed class AndroidPlatform(Context context, Func<string, Task<bool>> requestPermission) : IPlatform
{
    private const string LocalNetworkPermission = "android.permission.ACCESS_LOCAL_NETWORK";
    private const string KeyName = "networkscanner";
    private readonly Lazy<bool> _canReadMac = new(() => NetlinkNeighbours.Read() is not null);
    private WifiManager.MulticastLock? _multicastLock;

    public string Name => "Android";

    public bool CanReadMac => _canReadMac.Value;

    public int MaxConnections => 64;

    /// <summary>The active network according to ConnectivityManager, which works without netlink access.</summary>
    public IReadOnlyList<LocalNetwork> GetNetworks()
    {
        if (context.GetSystemService(Context.ConnectivityService) is not ConnectivityManager manager)
        {
            return [];
        }

        var result = new List<LocalNetwork>();
#pragma warning disable CA1422 // Marked as obsolete from API 31 on, but it is the only way to list networks without waiting for callbacks.
        foreach (var network in manager.GetAllNetworks())
#pragma warning restore CA1422
        {
            using var abilities = manager.GetNetworkCapabilities(network);
            using var properties = manager.GetLinkProperties(network);
            if (properties is null || abilities is null
                || !(abilities.HasTransport(TransportType.Wifi) || abilities.HasTransport(TransportType.Ethernet))
                || abilities.HasTransport(TransportType.Vpn))
            {
                continue;
            }

            var gateway = properties.Routes
                .Where(r => r.IsDefaultRoute)
                .Select(r => Parse(r.Gateway?.HostAddress))
                .FirstOrDefault(a => a is not null && !a.Equals(IPAddress.Any));
            foreach (var link in properties.LinkAddresses)
            {
                if (Parse(link.Address?.HostAddress) is { } address)
                {
                    result.Add(new LocalNetwork(
                        abilities.HasTransport(TransportType.Wifi) ? "Wi-Fi" : properties.InterfaceName ?? "Ethernet", address, gateway, link.PrefixLength));
                }
            }
        }

        return result;
    }

    public async Task<bool> PrepareAsync()
    {
        // The permission exists from Android 17 on.
        if (OperatingSystem.IsAndroidVersionAtLeast(37) && !await requestPermission(LocalNetworkPermission).ConfigureAwait(true))
        {
            return false;
        }

        // Without this lock, Wi-Fi hardware may drop incoming multicast packets.
        if (_multicastLock is null && context.GetSystemService(Context.WifiService) is WifiManager wifi)
        {
            _multicastLock = wifi.CreateMulticastLock("NetworkScanner");
            _multicastLock?.SetReferenceCounted(false);
            _multicastLock?.Acquire();
        }

        return true;
    }

    /// <summary>Saves battery while the app is in the background.</summary>
    public void ReleaseMulticast()
    {
        _multicastLock?.Release();
        _multicastLock?.Dispose();
        _multicastLock = null;
    }

    public Task<IReadOnlyList<Neighbour>> GetNeighboursAsync(LocalNetwork network, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<Neighbour>>(
            () => [.. (NetlinkNeighbours.Read() ?? []).Where(n => n.Confirmed).Select(n => new Neighbour(n.Address, n.Mac))], cancellationToken);

    public async Task<string?> ResolveMacAsync(IPAddress address, CancellationToken cancellationToken)
    {
        // A few tries, because the kernel needs a moment to ask a host it has not talked to.
        for (var i = 0; i < 4; i++)
        {
            var table = await Task.Run(NetlinkNeighbours.Read, cancellationToken).ConfigureAwait(false);
            if (table is null)
            {
                return null;
            }

            if (table.FirstOrDefault(n => n.Address.Equals(address)) is { } found)
            {
                return found.Mac;
            }

            try
            {
                // Any packet makes the kernel ask for the MAC address. Port 9 throws it away.
                using var client = new UdpClient(AddressFamily.InterNetwork);
                await client.SendAsync(new byte[1], new IPEndPoint(address, 9), cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                return null;
            }

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    public async Task<IReadOnlyList<AccessPoint>> GetAccessPointsAsync(CancellationToken cancellationToken)
    {
        if (!await requestPermission(global::Android.Manifest.Permission.AccessFineLocation).ConfigureAwait(true))
        {
            throw new NotSupportedException("Android shows Wi-Fi networks only to apps with location permission. The app does not use your location for anything else.");
        }

        if (context.GetSystemService(Context.LocationService) is global::Android.Locations.LocationManager { IsLocationEnabled: false })
        {
            throw new NotSupportedException("Turn on location in the Android settings. Android needs it to show Wi-Fi networks.");
        }

        var wifi = context.GetSystemService(Context.WifiService) as WifiManager ?? throw new NotSupportedException("This device has no Wi-Fi.");
#pragma warning disable CA1422 // Marked as obsolete, but Android offers no replacement for a scan on request.
        wifi.StartScan();
        var own = wifi.ConnectionInfo?.BSSID?.ToUpperInvariant();
#pragma warning restore CA1422
        await Task.Delay(TimeSpan.FromSeconds(4), cancellationToken).ConfigureAwait(false);
        return [.. (wifi.ScanResults ?? []).Select(r =>
        {
            var bssid = r.Bssid?.ToUpperInvariant() ?? string.Empty;
#pragma warning disable CA1422 // The replacement needs API 33.
            return new AccessPoint(Registry.Clean(r.Ssid) ?? string.Empty, bssid, r.Level, r.Frequency, bssid == own);
#pragma warning restore CA1422
        }).OrderByDescending(a => a.Signal)];
    }

    /// <summary>Encrypts with a key that never leaves the Android key store.</summary>
    public byte[] Protect(byte[] secret)
    {
        using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
        cipher.Init(CipherMode.EncryptMode, GetKey());
        return [.. cipher.GetIV()!, .. cipher.DoFinal(secret)!];
    }

    public byte[] Unprotect(byte[] data)
    {
        const int ivLength = 12;
        try
        {
            using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
            cipher.Init(CipherMode.DecryptMode, GetKey(), new GCMParameterSpec(128, data, 0, ivLength));
            return cipher.DoFinal(data, ivLength, data.Length - ivLength)!;
        }
        catch (GeneralSecurityException e)
        {
            throw new System.Security.Cryptography.CryptographicException("The saved data cannot be read.", e);
        }
    }

    private static IKey GetKey()
    {
        const string store = "AndroidKeyStore";
        using var keys = KeyStore.GetInstance(store)!;
        keys.Load(null);
        if (keys.GetKey(KeyName, null) is { } key)
        {
            return key;
        }

        using var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, store)!;
        generator.Init(new KeyGenParameterSpec.Builder(KeyName, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)!
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!
            .Build());
        return generator.GenerateKey()!;
    }

    private static IPAddress? Parse(string? text) =>
        IPAddress.TryParse(text, out var a) && a.AddressFamily == AddressFamily.InterNetwork ? a : null;
}
