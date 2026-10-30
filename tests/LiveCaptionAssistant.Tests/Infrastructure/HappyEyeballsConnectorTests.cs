using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LiveCaptionAssistant.Infrastructure.Networking;
using Microsoft.Extensions.Time.Testing;

namespace LiveCaptionAssistant.Tests.Infrastructure;

public sealed class HappyEyeballsConnectorTests
{
    private static readonly TimeSpan Delay = HappyEyeballsConnector.AttemptDelay;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly IPAddress V6A = IPAddress.Parse("2001:db8::1");
    private static readonly IPAddress V6B = IPAddress.Parse("2001:db8::2");
    private static readonly IPAddress V4A = IPAddress.Parse("192.0.2.1");
    private static readonly IPAddress V4B = IPAddress.Parse("192.0.2.2");

    [Fact]
    public void Address_families_alternate_starting_with_the_resolver_preference()
    {
        Assert.Equal([V6A, V4A, V6B, V4B], HappyEyeballsConnector.InterleaveAddressFamilies([V6A, V6B, V4A, V4B]));
        Assert.Equal([V4A, V6A, V4B], HappyEyeballsConnector.InterleaveAddressFamilies([V4A, V4B, V6A]));
    }

    [Fact]
    public async Task An_unresponsive_ipv6_address_does_not_hold_up_the_connection()
    {
        var time = new FakeTimeProvider();
        var network = new FakeNetwork { Stalled = { V6A } };

        var connecting = HappyEyeballsConnector.ConnectFirstAsync([V6A, V4A], network.ConnectAsync, Delay, time, CancellationToken.None);
        Assert.False(connecting.IsCompleted);
        Assert.Equal([V6A], network.Attempts);
        time.Advance(Delay);
        var connection = await connecting.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(V4A, connection.Address);
        Assert.Equal([V6A], network.Cancelled);
    }

    [Fact]
    public async Task A_refused_address_moves_on_without_waiting_for_the_delay()
    {
        var network = new FakeNetwork { Refused = { V6A } };

        var connection = await HappyEyeballsConnector
            .ConnectFirstAsync([V6A, V4A], network.ConnectAsync, Delay, new FakeTimeProvider(), CancellationToken.None)
            .WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(V4A, connection.Address);
    }

    [Fact]
    public async Task Every_failure_is_reported_when_no_address_connects()
    {
        var network = new FakeNetwork { Refused = { V6A, V4A } };

        var exception = await Assert.ThrowsAsync<AggregateException>(() => HappyEyeballsConnector
            .ConnectFirstAsync([V6A, V4A], network.ConnectAsync, Delay, new FakeTimeProvider(), CancellationToken.None));

        Assert.Equal(2, exception.InnerExceptions.Count);
        Assert.All(exception.InnerExceptions, error => Assert.IsType<SocketException>(error));
    }

    [Fact]
    public async Task A_connection_that_completes_after_the_winner_is_disposed()
    {
        var time = new FakeTimeProvider();
        var network = new FakeNetwork();
        var late = network.Hold(V6A);

        var connecting = HappyEyeballsConnector.ConnectFirstAsync([V6A, V4A], network.ConnectAsync, Delay, time, CancellationToken.None);
        time.Advance(Delay);
        var winner = await connecting.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        var loser = new FakeConnection(V6A);
        late.SetResult(loser);

        await loser.Disposed.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(V4A, winner.Address);
        Assert.False(winner.Disposed.IsCompleted);
    }

    [Fact]
    public async Task Http_requests_connect_through_the_handler()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serving = ServeOneResponseAsync(listener, cancellationToken);

        using var http = new HttpClient(HappyEyeballsConnector.CreateHandler());
        var body = await http.GetStringAsync(new Uri($"http://localhost:{port}/"), cancellationToken);

        Assert.Equal("OK", body);
        await serving.WaitAsync(Timeout, cancellationToken);
    }

    private static async Task ServeOneResponseAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = client.GetStream();
        var request = new StringBuilder();
        var buffer = new byte[4096];
        while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                return;
            }

            request.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray(), cancellationToken);
    }

    private sealed class FakeConnection(IPAddress address) : IDisposable
    {
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IPAddress Address { get; } = address;

        public Task Disposed => _disposed.Task;

        public void Dispose() => _disposed.TrySetResult();
    }

    private sealed class FakeNetwork
    {
        private readonly ConcurrentDictionary<IPAddress, TaskCompletionSource<FakeConnection>> _held = new();

        public HashSet<IPAddress> Refused { get; } = [];

        /// <summary>Addresses whose attempts never complete unless cancelled, like unreachable IPv6.</summary>
        public HashSet<IPAddress> Stalled { get; } = [];

        public ConcurrentQueue<IPAddress> Attempts { get; } = new();

        public ConcurrentQueue<IPAddress> Cancelled { get; } = new();

        /// <summary>The attempt for <paramref name="address"/> completes only when the test sets the result, ignoring cancellation.</summary>
        public TaskCompletionSource<FakeConnection> Hold(IPAddress address) =>
            _held.GetOrAdd(address, _ => new TaskCompletionSource<FakeConnection>(TaskCreationOptions.RunContinuationsAsynchronously));

        public Task<FakeConnection> ConnectAsync(IPAddress address, CancellationToken cancellationToken)
        {
            Attempts.Enqueue(address);
            if (Refused.Contains(address))
            {
                return Task.FromException<FakeConnection>(new SocketException((int)SocketError.ConnectionRefused));
            }

            if (_held.TryGetValue(address, out var held))
            {
                return held.Task;
            }

            if (Stalled.Contains(address))
            {
                var stalled = new TaskCompletionSource<FakeConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
                cancellationToken.Register(() =>
                {
                    Cancelled.Enqueue(address);
                    stalled.TrySetCanceled(cancellationToken);
                });
                return stalled.Task;
            }

            return Task.FromResult(new FakeConnection(address));
        }
    }
}
