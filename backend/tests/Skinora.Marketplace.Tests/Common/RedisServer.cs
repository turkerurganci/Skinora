using System.Net;
using System.Net.Sockets;
using Garnet;
using StackExchange.Redis;

namespace Skinora.Marketplace.Tests.Common;

/// <summary>
/// T186 — a Redis-compatible server inside the test process (Garnet), so the
/// scripts really run and no container is needed. One per test class; keys are
/// per user, so tests do not meet.
/// </summary>
public sealed class RedisServer : IAsyncLifetime
{
    /// <summary>
    /// For tests that are not about a slow Redis. Garnet starts its script engine
    /// with the first script and takes 0.2–0.6 seconds for it, more than the 250 ms
    /// the marketplace gives Redis; a real Redis needs 13–30 ms (measured, T186).
    /// </summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private GarnetServer _server = null!;

    public int Port { get; private set; }

    public ConnectionMultiplexer Connection { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        for (var attempt = 1; ; attempt++)
        {
            Port = FreePort();
            try
            {
                _server = new GarnetServer(
                    ["--port", $"{Port}", "--bind", "127.0.0.1", "--lua", "--memory", "64m", "--index", "1m"]);
                _server.Start();
                break;
            }
            catch (Exception) when (attempt < 5)
            {
                // Another process took the port in between.
            }
        }
        Connection = await ConnectionMultiplexer.ConnectAsync($"127.0.0.1:{Port}");
    }

    public async Task DisposeAsync()
    {
        await Connection.DisposeAsync();
        _server.Dispose();
    }

    /// <summary>A connection to nowhere: the client is up, Redis is not.</summary>
    public static ConnectionMultiplexer ConnectToNothing() => ConnectionMultiplexer.Connect(
        $"127.0.0.1:{FreePort()},abortConnect=false,connectTimeout=200,connectRetry=0");

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

/// <summary>Stands between the client and Redis and can stop passing anything on: Redis that is up but does not answer.</summary>
public sealed class StallingProxy : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly int _target;
    private volatile bool _stalled;

    public StallingProxy(int target)
    {
        _target = target;
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Stall() => _stalled = true;

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                var server = new TcpClient();
                await server.ConnectAsync(IPAddress.Loopback, _target, _stop.Token);
                _ = PumpAsync(client, server);
                _ = PumpAsync(server, client);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task PumpAsync(TcpClient from, TcpClient to)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            int read;
            while ((read = await from.GetStream().ReadAsync(buffer, _stop.Token)) > 0)
            {
                while (_stalled) await Task.Delay(20, _stop.Token);
                await to.GetStream().WriteAsync(buffer.AsMemory(0, read), _stop.Token);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException
            or InvalidOperationException)
        {
        }
        finally
        {
            from.Dispose();
            to.Dispose();
        }
    }
}
