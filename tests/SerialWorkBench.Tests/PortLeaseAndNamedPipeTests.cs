using System.IO.Pipes;
using System.Text;
using SerialWorkBench.Core.Flashing;
using SerialWorkBench.Hardware.Flashing;

namespace SerialWorkBench.Tests;

public sealed class PortLeaseAndNamedPipeTests
{
    [Fact]
    public void PortLeaseCoordinator_RefCountsOverlappingLeasesAndRespectsTargeting()
    {
        var coordinator = new PortLeaseCoordinator();

        // Targeted lease on COM16 should NOT lease COM7
        coordinator.AcquireLease("pipe:COM16", "COM16", "PlatformIO");
        Assert.True(coordinator.IsPortLeased("COM16", out var src1));
        Assert.Equal("PlatformIO", src1);
        Assert.False(coordinator.IsPortLeased("COM7", out _));

        // Second overlapping lease (e.g. watcher saw esptool PID)
        coordinator.AcquireLease("watcher:4242", "COM16", "esptool");
        Assert.Equal(2, coordinator.ActiveLeaseCount);

        // Releasing first lease keeps COM16 leased until second also releases
        coordinator.ReleaseLease("pipe:COM16");
        Assert.True(coordinator.IsPortLeased("COM16", out var src2));
        Assert.Equal("esptool", src2);

        coordinator.ReleaseLease("watcher:4242");
        Assert.False(coordinator.IsPortLeased("COM16", out _));
    }

    [Fact]
    public void PortLeaseCoordinator_GlobalLeaseCoversAllPortsAndExpiresByTtl()
    {
        var coordinator = new PortLeaseCoordinator();
        var t0 = new DateTimeOffset(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);

        coordinator.AcquireLease("pipe:ALL", null, "External", ttl: TimeSpan.FromSeconds(30), nowUtc: t0);
        Assert.True(coordinator.IsPortLeased("COM7", out _));
        Assert.True(coordinator.IsPortLeased("COM16", out _));

        Assert.Equal(0, coordinator.PruneExpired(t0.AddSeconds(29)));
        Assert.True(coordinator.IsPortLeased("COM16", out _));

        Assert.Equal(1, coordinator.PruneExpired(t0.AddSeconds(31)));
        Assert.False(coordinator.IsPortLeased("COM16", out _));
    }

    [Fact]
    public async Task NamedPipeLeaseServer_EndToEndPingReleaseResumeWorksSynchronously()
    {
        var pipeName = "SerialWorkBench_Test_" + Guid.NewGuid().ToString("N");
        var coordinator = new PortLeaseCoordinator();
        var syncCallbackInvokedCount = 0;

        using var server = new NamedPipeLeaseServer(
            coordinator,
            syncPortStateCallback: () =>
            {
                Interlocked.Increment(ref syncCallbackInvokedCount);
                return Task.CompletedTask;
            },
            pipeName: pipeName);

        server.Start();
        await Task.Delay(60);

        Assert.Equal("PONG", await SendAsync(pipeName, "PING"));

        Assert.Equal("OK", await SendAsync(pipeName, "RELEASE COM16 PlatformIO"));
        Assert.True(coordinator.IsPortLeased("COM16", out var source));
        Assert.Equal("PlatformIO", source);
        Assert.False(coordinator.IsPortLeased("COM7", out _));
        Assert.Equal(1, syncCallbackInvokedCount);

        Assert.Equal("OK", await SendAsync(pipeName, "RESUME COM16"));
        Assert.False(coordinator.IsPortLeased("COM16", out _));
        Assert.Equal(2, syncCallbackInvokedCount);
    }

    private static async Task<string> SendAsync(string pipeName, string command)
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(2000);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(client, new UTF8Encoding(false), leaveOpen: true);

        await writer.WriteLineAsync(command);
        return (await reader.ReadLineAsync())?.Trim() ?? string.Empty;
    }
}
