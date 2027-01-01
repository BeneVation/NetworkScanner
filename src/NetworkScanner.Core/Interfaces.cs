using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace NetworkScanner.Core;

public static class Interfaces
{
    /// <summary>Active IPv4 interfaces, those with a gateway first.</summary>
    public static IReadOnlyList<LocalNetwork> GetIPv4Networks() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n =>
            {
                var properties = n.GetIPProperties();
                var gateway = properties.GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                return properties.UnicastAddresses
                    .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(u => new LocalNetwork(n.Name, u.Address, gateway, u.PrefixLength));
            })
            .Where(n => n.PrefixLength is > 0 and < 32)
            .OrderBy(n => n.Gateway is null)
            .ToList();
}
