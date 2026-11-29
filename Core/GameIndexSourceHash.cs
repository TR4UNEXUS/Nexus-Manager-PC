using System.Security.Cryptography;

namespace Nexus.Pc;

// Ncz.Decode seeks between the header, section table and packed body. Hash
// the member in storage order as it passes through the decoder's input.
internal sealed class GameIndexSourceHash(Stream input, Part member, CancellationToken cancel) : Stream
{
    readonly byte[] buffer = new byte[512 * 1024];
    readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    long position = member.Offset, hashed, page = -1;
    int filled;

    void Load(long relative)
    {
        cancel.ThrowIfCancellationRequested();
        int count = (int)Math.Min(buffer.Length, member.StoredSize - relative);
        input.Position = checked(member.Offset + relative);
        input.ReadExactly(buffer.AsSpan(0, count));
        page = relative;
        filled = count;
        if (relative == hashed)
        {
            hash.AppendData(buffer, 0, count);
            hashed += count;
        }
    }

    public byte[] FinishHash()
    {
        while (hashed < member.StoredSize) Load(hashed);
        return hash.GetHashAndReset();
    }

    public override int Read(Span<byte> target)
    {
        long relative = position - member.Offset;
        int count = (int)Math.Min(target.Length, member.StoredSize - relative);
        for (int copied = 0; copied < count;)
        {
            long start = relative - relative % buffer.Length;
            while (hashed < start) Load(hashed);
            if (page != start) Load(start);
            int offset = (int)(relative - start);
            int amount = Math.Min(count - copied, filled - offset);
            buffer.AsSpan(offset, amount).CopyTo(target[copied..]);
            copied += amount;
            relative += amount;
            position += amount;
        }
        return count;
    }

    public override long Position
    {
        get => position;
        set
        {
            if (value < member.Offset || value - member.Offset > member.StoredSize)
                throw new IOException("Seek outside compressed game member.");
            position = value;
        }
    }
    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(position + offset),
            SeekOrigin.End => checked(Length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        return position;
    }
    public override long Length => input.Length;
    public override int Read(byte[] bytes, int offset, int count) => Read(bytes.AsSpan(offset, count));
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] bytes, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) hash.Dispose();
        base.Dispose(disposing);
    }
}
