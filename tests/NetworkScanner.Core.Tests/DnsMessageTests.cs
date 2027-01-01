using NetworkScanner.Core;

namespace NetworkScanner.Core.Tests;

public class DnsMessageTests
{
    private static readonly byte[] Response =
    [
        0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0,
        1, (byte)'a', 0, // owner name
        0, 12, 0, 1, 0, 0, 0, 120, 0, 8, // PTR, IN, TTL, length
        5, (byte)'_', (byte)'h', (byte)'t', (byte)'t', (byte)'p', 0xC0, 12, // "_http" + pointer to "a"
    ];

    [Fact]
    public void Reads_ptr_answer_with_compression_pointer() =>
        Assert.Equal(["_http.a"], DnsMessage.ReadPtrAnswers(Response));

    [Fact]
    public void Survives_every_truncation()
    {
        for (var length = 0; length < Response.Length; length++)
        {
            Assert.Empty(DnsMessage.ReadPtrAnswers(Response.AsSpan(0, length)));
        }
    }

    [Fact]
    public void Survives_pointer_loop()
    {
        byte[] loop = [0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0xC0, 12];
        Assert.Empty(DnsMessage.ReadPtrAnswers(loop));
    }

    [Fact]
    public void Survives_random_input()
    {
        var random = new Random(1);
        var buffer = new byte[200];
        for (var i = 0; i < 20_000; i++)
        {
            random.NextBytes(buffer);
            buffer[2] |= 0x80;
            buffer[4] = buffer[6] = buffer[8] = buffer[10] = 0;
            _ = DnsMessage.ReadPtrAnswers(buffer);
        }
    }

    [Fact]
    public void Ignores_queries() =>
        Assert.Empty(DnsMessage.ReadPtrAnswers(DnsMessage.BuildPtrQuery("_services._dns-sd._udp.local")));
}
