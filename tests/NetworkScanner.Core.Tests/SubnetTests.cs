using System.Net;

namespace NetworkScanner.Core.Tests;

public class SubnetTests
{
    [Theory]
    [InlineData("192.168.1.77", 24, "192.168.1.0/24", 254, "192.168.1.1", "192.168.1.254", false)]
    [InlineData("10.1.2.3", 22, "10.1.0.0/22", 1022, "10.1.0.1", "10.1.3.254", false)]
    [InlineData("10.1.2.3", 21, "10.1.0.0/21", 2046, "10.1.0.1", "10.1.7.254", true)]
    [InlineData("10.0.0.5", 31, "10.0.0.4/31", 2, "10.0.0.4", "10.0.0.5", false)]
    [InlineData("255.255.255.250", 30, "255.255.255.248/30", 2, "255.255.255.249", "255.255.255.250", false)]
    public void Calculates_the_address_range(string address, int prefix, string text, int count, string first, string last, bool large)
    {
        var subnet = new Subnet(IPAddress.Parse(address), prefix);
        var hosts = subnet.Hosts().ToList();
        Assert.Equal(text, subnet.ToString());
        Assert.Equal(count, hosts.Count);
        Assert.Equal(count, subnet.HostCount);
        Assert.Equal(first, hosts[0].ToString());
        Assert.Equal(last, hosts[^1].ToString());
        Assert.Equal(large, subnet.IsLarge);
        Assert.All([hosts[0], hosts[^1]], h => Assert.True(subnet.Contains(h)));
    }

    [Fact]
    public void Knows_what_is_outside()
    {
        var subnet = new Subnet(IPAddress.Parse("192.168.1.0"), 24);
        Assert.False(subnet.Contains(IPAddress.Parse("192.168.2.1")));
        Assert.False(subnet.Contains(IPAddress.IPv6Loopback));
        Assert.Equal(117, subnet.IndexOf(IPAddress.Parse("192.168.1.117")));
    }

    [Theory]
    [InlineData("10.0.20.0/24", "10.0.20.0/24", true)]
    [InlineData(" 10.0.20.7 ", "10.0.20.0/24", true)]
    [InlineData("172.31.4.0/22", "172.31.4.0/22", true)]
    [InlineData("100.100.1.0/24", "100.100.1.0/24", true)]
    [InlineData("172.32.0.0/24", "172.32.0.0/24", false)]
    [InlineData("8.8.8.0/24", "8.8.8.0/24", false)]
    [InlineData("192.0.0.0/8", "192.0.0.0/8", false)]
    public void Reads_subnets_and_knows_private_ones(string text, string expected, bool isPrivate)
    {
        Assert.True(Subnet.TryParse(text, out var subnet));
        Assert.Equal(expected, subnet.ToString());
        Assert.Equal(isPrivate, subnet.IsPrivate);
    }

    [Theory]
    [InlineData("")]
    [InlineData("10.0.20/24")]
    [InlineData("10.0.20.0/33")]
    [InlineData("10.0.20.0/-1")]
    [InlineData("10.0.20.0/24/1")]
    [InlineData("fd00::/64")]
    [InlineData("office")]
    public void Refuses_what_is_no_subnet(string text) => Assert.False(Subnet.TryParse(text, out _));
}
