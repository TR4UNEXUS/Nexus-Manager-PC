using System.Diagnostics;

namespace Nexus.Desktop;

internal readonly record struct UploadSample(long Bytes, double BytesPerSecond);

internal static class WifiInstallProgress
{
    // Count only bytes accepted by the network stream. Installation completion
    // is acknowledged separately by the Switch after it finishes the package.
    internal static async Task Copy(Stream input, Stream output, IProgress<UploadSample>? progress,
        CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        long sent = 0, previous = 0;
        var last = TimeSpan.Zero;
        var buffer = new byte[256 * 1024];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        while (true) {
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            int count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (count == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
            sent += count;
            var now = clock.Elapsed;
            if ((now - last).TotalMilliseconds < 350) continue;
            progress?.Report(new(sent, (sent - previous) / (now - last).TotalSeconds));
            previous = sent;
            last = now;
        }
        progress?.Report(new(sent, 0));
    }
}
