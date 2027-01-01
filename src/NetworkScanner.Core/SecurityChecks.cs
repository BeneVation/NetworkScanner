using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;

namespace NetworkScanner.Core;

/// <param name="Ok">Null when the check could not be done.</param>
public sealed record CheckResult(string Title, string Detail, bool? Ok);

public static class SecurityChecks
{
    /// <summary>Checks the router from the inside. Never tries a password.</summary>
    public static async Task<IReadOnlyList<CheckResult>> CheckGatewayAsync(LocalNetwork network, CancellationToken cancellationToken)
    {
        var gateway = network.Gateway ?? throw new InvalidOperationException("This network has no router.");
        async Task<PortState> State(int port) =>
            await PortScanner.CheckAsync(gateway, port, TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        var telnet = State(23);
        var ssh = State(22);
        var http = State(80);
        var https = State(443);
        var upnp = HasPortMappingAsync(network, gateway, cancellationToken);
        await Task.WhenAll(telnet, ssh, http, https, upnp).ConfigureAwait(false);

        var results = new List<CheckResult>
        {
            await upnp
                ? new("UPnP is on", "Devices may be able to open the router to the internet. Check in the router settings whether port sharing by UPnP is allowed.", null)
                : new("UPnP not found", "The router does not offer it to this device.", true),
            await telnet == PortState.Open
                ? new("Telnet is open", "Telnet sends passwords without encryption. Turn it off.", false)
                : new("Telnet is not open", "Port 23 accepts no connection.", true),
            await ssh == PortState.Open
                ? new("SSH is open", "Fine if you use it. Otherwise turn it off.", null)
                : new("SSH is not open", "Port 22 accepts no connection.", true),
        };

        if (await http == PortState.Open)
        {
            var page = await PortScanner.IdentifyAsync(gateway, 80, cancellationToken).ConfigureAwait(false);
            results.Add(page.Unencrypted
                ? new("Login page without encryption", "Others in the network could read the router password. Use the https address.", false)
                : new("No password field on the plain web page", "Pages that need scripts to show the login cannot be judged.", true));
        }

        if (await https == PortState.Open)
        {
            results.Add(await AcceptsOldTlsAsync(gateway, cancellationToken).ConfigureAwait(false) switch
            {
                true => new("Old encryption is accepted", "The router still accepts TLS 1.0 or 1.1. Update its software.", false),
                false => new("Old encryption is refused", "TLS 1.0 and 1.1 are not accepted.", true),
                null => new("Old encryption could not be tested", "This system does not allow old TLS versions, so there is no result.", null),
            });
        }

        return results;
    }

    /// <summary>
    /// Looks for signs of ARP spoofing: one MAC address that answers for the gateway and for another host.
    /// Routers and repeaters can do this for good reasons, so this is a hint only.
    /// </summary>
    public static CheckResult CheckDuplicateMac(LocalNetwork network, IReadOnlyList<Neighbour> table)
    {
        var gateway = table.FirstOrDefault(n => n.Address.Equals(network.Gateway))?.Mac;
        if (gateway is null)
        {
            return new("Duplicate answers", "The router's MAC address is not known yet.", null);
        }

        var others = table.Where(n => n.Mac == gateway && network.Subnet.Contains(n.Address) && !n.Address.Equals(network.Gateway)).ToList();
        return others.Count == 0
            ? new("No duplicate answers", "Only the router answers with its MAC address.", true)
            : new("Another address uses the router's MAC", $"{string.Join(", ", others.Take(3).Select(o => o.Address))}. This can be an attack or a second router address.", false);
    }

    /// <summary>
    /// Compares access points that use the connected network's name with the approved ones.
    /// </summary>
    public static IReadOnlyList<AccessPoint> UnknownAccessPoints(IReadOnlyList<AccessPoint> seen, IReadOnlyCollection<string> approved)
    {
        var ssid = seen.FirstOrDefault(a => a.Connected)?.Ssid;
        return string.IsNullOrEmpty(ssid) ? [] : [.. seen.Where(a => a.Ssid == ssid && !approved.Contains(a.Bssid))];
    }

    private static async Task<bool> HasPortMappingAsync(LocalNetwork network, IPAddress gateway, CancellationToken cancellationToken)
    {
        Uri? location = null;
        try
        {
            await Protocols.SearchUpnpAsync(network, TimeSpan.FromSeconds(3), (from, uri) =>
            {
                if (from.Equals(gateway))
                {
                    location = uri;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            return false;
        }

        return location is not null
            && await Protocols.ReadDescriptionAsync(location, cancellationToken).ConfigureAwait(false) is { Type: { } type }
            && type.Contains("InternetGatewayDevice", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<bool?> AcceptsOldTlsAsync(IPAddress gateway, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await client.ConnectAsync(gateway, 443, limit.Token).ConfigureAwait(false);
            await using var stream = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
#pragma warning disable CS0618, SYSLIB0039 // Old versions are requested on purpose, to find out whether the router accepts them.
            await stream.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions { TargetHost = string.Empty, EnabledSslProtocols = SslProtocols.Tls | SslProtocols.Tls11 }, limit.Token)
                .ConfigureAwait(false);
#pragma warning restore CS0618, SYSLIB0039
            return true;
        }
        catch (AuthenticationException e) when (e.InnerException is System.ComponentModel.Win32Exception)
        {
            // Raised by the local system as well as after an alert from the router.
            return null;
        }
        catch (Exception e) when (e is AuthenticationException or IOException)
        {
            return false;
        }
        catch (Exception e) when (e is SocketException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }
}
