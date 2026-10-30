using System.Net;
using System.Net.Sockets;

namespace LiveCaptionAssistant.Infrastructure.Networking;

/// <summary>
/// Opens TCP connections as described by RFC 8305 ("Happy Eyeballs"): connection attempts alternate
/// between IPv6 and IPv4, each starting shortly after the previous one, and the first to connect wins.
/// </summary>
/// <remarks>
/// The default connect tries the resolved addresses one at a time and waits for the operating system's
/// timeout (about 21 seconds) on each unreachable one. On networks whose IPv6 does not work, that delayed
/// every new connection to OpenAI by about 40 seconds.
/// </remarks>
internal static class HappyEyeballsConnector
{
    public static readonly TimeSpan AttemptDelay = TimeSpan.FromMilliseconds(250);

    public static SocketsHttpHandler CreateHandler() => new() { ConnectCallback = ConnectAsync };

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var endPoint = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(endPoint.Host, cancellationToken).ConfigureAwait(false);
        var socket = await ConnectFirstAsync(
            InterleaveAddressFamilies(addresses),
            (address, token) => ConnectSocketAsync(new IPEndPoint(address, endPoint.Port), token),
            AttemptDelay,
            TimeProvider.System,
            cancellationToken).ConfigureAwait(false);
        return new NetworkStream(socket, ownsSocket: true);
    }

    /// <summary>Alternates address families, starting with the family the resolver listed first.</summary>
    internal static IReadOnlyList<IPAddress> InterleaveAddressFamilies(IReadOnlyList<IPAddress> addresses)
    {
        if (addresses.Count == 0)
        {
            return addresses;
        }

        var firstFamily = addresses[0].AddressFamily;
        var preferred = new Queue<IPAddress>(addresses.Where(address => address.AddressFamily == firstFamily));
        var others = new Queue<IPAddress>(addresses.Where(address => address.AddressFamily != firstFamily));
        var ordered = new List<IPAddress>(addresses.Count);
        while (preferred.Count > 0 || others.Count > 0)
        {
            if (preferred.TryDequeue(out var address))
            {
                ordered.Add(address);
            }

            if (others.TryDequeue(out address))
            {
                ordered.Add(address);
            }
        }

        return ordered;
    }

    /// <summary>
    /// Starts an attempt for each address in order, the next one after <paramref name="attemptDelay"/> or as soon as
    /// an attempt fails, and returns the first connection; the remaining attempts are cancelled and their connections disposed.
    /// </summary>
    internal static async Task<T> ConnectFirstAsync<T>(
        IReadOnlyList<IPAddress> addresses,
        Func<IPAddress, CancellationToken, Task<T>> connect,
        TimeSpan attemptDelay,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
        where T : class, IDisposable
    {
        if (addresses.Count == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        using var attemptsCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var attempts = new List<Task<T>> { connect(addresses[0], attemptsCancellation.Token) };
        var failures = new List<Exception>();
        var next = 1;
        try
        {
            while (true)
            {
                IEnumerable<Task> pending = next < addresses.Count
                    ? attempts.Append<Task>(Task.Delay(attemptDelay, timeProvider, attemptsCancellation.Token))
                    : attempts;
                var completed = await Task.WhenAny(pending).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                if (completed is Task<T> attempt)
                {
                    attempts.Remove(attempt);
                    if (attempt.IsCompletedSuccessfully)
                    {
                        return attempt.Result;
                    }

                    failures.Add(attempt.Exception?.InnerException ?? new OperationCanceledException());
                    if (next >= addresses.Count)
                    {
                        if (attempts.Count == 0)
                        {
                            throw failures.Count == 1 ? failures[0] : new AggregateException("No address could be connected.", failures);
                        }

                        continue;
                    }
                }

                attempts.Add(connect(addresses[next++], attemptsCancellation.Token));
            }
        }
        finally
        {
            await attemptsCancellation.CancelAsync().ConfigureAwait(false);
            foreach (var loser in attempts)
            {
                _ = loser.ContinueWith(
                    static task =>
                    {
                        if (task.IsCompletedSuccessfully)
                        {
                            task.Result.Dispose();
                        }
                        else
                        {
                            _ = task.Exception;
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    private static async Task<Socket> ConnectSocketAsync(IPEndPoint endPoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(endPoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endPoint, cancellationToken).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
