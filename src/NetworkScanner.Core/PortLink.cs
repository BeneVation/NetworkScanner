namespace NetworkScanner.Core;

/// <summary>What opens when the user taps a port.</summary>
public static class PortLink
{
    // Encrypted, but not made for a browser.
    private static readonly HashSet<int> NotWeb = [465, 636, 853, 990, 993, 995, 5061, 8883];
    private static readonly HashSet<int> Web = [80, 631, 3000, 5000, 8000, 8008, 8080, 8081, 8123, 8888, 9000, 9090, 32400];
    private static readonly HashSet<int> SecureWeb = [443, 4443, 5001, 8006, 8443, 9443];

    /// <summary>
    /// An address for the default app, or null if no kind of app is known. Only the IP address and the port number go
    /// into it, never text that a device has sent.
    /// </summary>
    public static Uri? For(string ip, PortResult port)
    {
        var scheme = port.Port switch
        {
            21 => "ftp",
            22 => "ssh",
            23 => "telnet",
            445 => "smb",
            554 or 8554 => "rtsp",
            3389 => "rdp",
            5900 or 5901 => "vnc",
            _ when port.Service == "SSH" => "ssh",
            _ when NotWeb.Contains(port.Port) => null,
            _ when SecureWeb.Contains(port.Port) || port.Banner.StartsWith("TLS 1.", StringComparison.Ordinal)
                || port.Banner.StartsWith("Old TLS", StringComparison.Ordinal) => "https",
            _ when Web.Contains(port.Port) || port.Service.StartsWith("HTTP", StringComparison.Ordinal) => "http",
            _ => null,
        };
        return scheme switch
        {
            null => null,
            "smb" => new Uri($"smb://{ip}/"),
            _ => new Uri($"{scheme}://{ip}:{port.Port}/"),
        };
    }
}
