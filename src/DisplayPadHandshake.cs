using System.Diagnostics;
using System.Threading.Channels;

namespace OpenDeck.DisplayPad;

internal static class DisplayPadHandshake
{
    // Base Camp repeats the enable command about once per second. In the USB
    // capture the first six probes went unanswered while the panel booted.
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(1);
    private const int MaxProbes = 10;

    public static async Task InitializeAsync(ChannelReader<byte[]> reports,
        Func<byte[], CancellationToken, Task> send, CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        var command = DisplayPadProtocol.CreateInitializationCommand();
        var sawStartup = false;
        for (var probe = 1; probe <= MaxProbes; probe++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await send(command, cancellationToken);
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            wait.CancelAfter(ProbeInterval);
            try
            {
                while (true)
                {
                    wait.Token.ThrowIfCancellationRequested();
                    var report = await reports.ReadAsync(wait.Token);
                    if (DisplayPadProtocol.IsInitializationAcknowledgment(report))
                    {
                        Log.Info($"DisplayPad initialization acknowledged after {elapsed.ElapsedMilliseconds} ms ({probe} probes).");
                        return;
                    }
                    if (!sawStartup && DisplayPadProtocol.IsStartupReport(report) && probe < MaxProbes)
                    {
                        sawStartup = true;
                        Log.Info($"DisplayPad startup report after {elapsed.ElapsedMilliseconds} ms. Retrying initialization.");
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (wait.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // Only the echo wait expired. Keep both USB interfaces open.
            }
        }
        throw new TimeoutException($"DisplayPad did not echo any of {MaxProbes} initialization probes.");
    }
}
