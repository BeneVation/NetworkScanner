using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetworkScanner.Core;

namespace NetworkScanner.Integration.Tests;

/// <summary>Measures against a small LibreSpeed server on this computer, which limits its own speed.</summary>
public class SpeedTestTests
{
    [Fact]
    public async Task Measures_a_known_speed()
    {
        const double BytesPerSecond = 40e6 / 8;
        var token = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateSlimBuilder(["--urls", "http://127.0.0.1:0"]);
        await using var app = builder.Build();
        long sent = 0;
        var watch = new Stopwatch();
        app.MapMethods("/empty.php", ["GET", "POST"], async (HttpContext context) => await context.Request.Body.CopyToAsync(Stream.Null));
        app.MapGet("/garbage.php", async (HttpContext context) =>
        {
            watch.Start();
            var chunk = new byte[16 * 1024];
            for (var i = 0; i < 1600; i++)
            {
                var due = Interlocked.Add(ref sent, chunk.Length) / BytesPerSecond;
                if (due - watch.Elapsed.TotalSeconds is > 0 and var wait)
                {
                    await Task.Delay(TimeSpan.FromSeconds(wait), context.RequestAborted);
                }

                await context.Response.Body.WriteAsync(chunk, context.RequestAborted);
            }
        });
        await app.StartAsync(token);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

        var progress = 0.0;
        var result = await new SpeedTest(new Uri(address + "/")) { Phase = TimeSpan.FromSeconds(4) }
            .RunAsync((_, percent, _) => progress = Math.Max(progress, percent), token);

        Assert.InRange(result.Download, 32, 48);
        Assert.True(result.Upload > 0);
        Assert.InRange(progress, 90, 100);
    }
}
