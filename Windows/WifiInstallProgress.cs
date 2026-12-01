using System.Buffers;
using System.Diagnostics;

namespace Nexus.Desktop;

internal readonly record struct UploadSample(long Bytes, double BytesPerSecond)
{
    internal string DirectPlayStatus(string title, long size)
    {
        if (Bytes == size && BytesPerSecond == 0) return "Finishing on Switch USB · " + title;
        string rate = BytesPerSecond > 0 ? $" · {BytesPerSecond/1048576:F1} MiB/s" : "";
        return $"Sending over Wi-Fi · {title} · {Bytes/(double)size:P0}{rate}";
    }
}

internal static class WifiInstallProgress
{
    internal static async Task Copy(Stream input, Stream output, IProgress<UploadSample>? progress, CancellationToken cancel)
    {
        const int block = 256 * 1024;
        var pool = ArrayPool<byte>.Shared;
        byte[] sending = pool.Rent(block), next = pool.Rent(block);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var clock = Stopwatch.StartNew();
        long sent = 0, previous = 0;
        var last = TimeSpan.Zero;
        try {
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            int count = await input.ReadAsync(sending.AsMemory(0,block),timeout.Token).ConfigureAwait(false);
            while (count > 0) {
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                // Keep one read ahead while TLS accepts the current buffer. Both
                // operations finish before either buffer can be reused or returned.
                var write = output.WriteAsync(sending.AsMemory(0,count),timeout.Token);
                int following;
                try { following = await input.ReadAsync(next.AsMemory(0,block),timeout.Token).ConfigureAwait(false); }
                finally { await write.ConfigureAwait(false); }
                sent += count;
                var now=clock.Elapsed;
                if ((now-last).TotalMilliseconds>=350) {
                    progress?.Report(new(sent,(sent-previous)/(now-last).TotalSeconds));
                    previous=sent;last=now;
                }
                (sending,next)=(next,sending);
                count=following;
            }
            progress?.Report(new(sent,0));
        } finally {
            pool.Return(next);pool.Return(sending);
        }
    }
}

