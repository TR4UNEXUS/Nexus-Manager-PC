using Nexus.Desktop;

internal static class UploadChecks
{
    sealed class Sink : MemoryStream
    {
        public int FailOnWrite, Calls;
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token=default)
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            if (++Calls==FailOnWrite) throw new IOException("Connection closed");
            Write(bytes.Span);
        }
    }

    sealed class Meter : IProgress<UploadSample>
    {
        public List<UploadSample> Samples { get; } = [];
        public void Report(UploadSample sample) => Samples.Add(sample);
    }

    public static async Task Run()
    {
        var source = new byte[3 * 256 * 1024 + 31];
        new Random(93).NextBytes(source);
        using var input = new MemoryStream(source, false);
        using var sink = new Sink();
        var meter = new Meter();
        await WifiInstallProgress.Copy(input, sink, meter, default);
        if (!source.AsSpan().SequenceEqual(sink.ToArray()) || meter.Samples[^1].Bytes != source.Length)
            throw new Exception("Completed upload or progress count differed from the source.");
        using var broken = new Sink { FailOnWrite=2 };
        input.Position=0;
        try { await WifiInstallProgress.Copy(input, broken, null, default); throw new Exception("Lost write error."); }
        catch (IOException ex) when (ex.Message=="Connection closed") {}
        if (broken.Length!=256*1024 || broken.Calls!=2) throw new Exception("Upload continued after a write failure.");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel(); input.Position=0;
        try { await WifiInstallProgress.Copy(input, broken, null, cancelled.Token); throw new Exception("Lost cancellation."); }
        catch (OperationCanceledException) {}
        Console.WriteLine("Pipelined upload order, partial tail, final byte count, disconnection and cancellation passed.");
    }
}

