using System.Buffers.Binary;
using System.Security.Cryptography;
using LibHac.Common.Keys;

namespace Nexus.Pc;

// The game-folder writer holds the drive's session lock until the indexes
// and original package have been published. Original game data is read-only.
public sealed class GameFolderIndexFiles : IDisposable
{
    const int HeaderSize = 160;
    readonly string root;
    readonly CancellationToken token;
    readonly Action? checkVolume;
    readonly List<(string Temporary, string Final)> pending = [];
    readonly byte[] buffer = new byte[256 * 1024];
    public int BuiltCount => pending.Count;
    public int ReusedCount { get; private set; }
    bool published;

    GameFolderIndexFiles(string root, CancellationToken token, Action? checkVolume)
    {
        this.root = Path.GetFullPath(root);
        this.token = token;
        this.checkVolume = checkVolume;
    }

    string Local(string path) => Installer.LocalPath(root, path);
    void Check() { token.ThrowIfCancellationRequested(); checkVolume?.Invoke(); }

    public static GameFolderIndexFiles Stage(string root, string path, Stream input,
        KeySet keys, CancellationToken token, Action<long,long> progress, Action? check = null)
    {
        var stage = new GameFolderIndexFiles(root, token, check);
        try
        {
            stage.Check();
            var entries = Path.GetExtension(path).ToLowerInvariant() is ".xci" or ".xcz"
                ? Packages.Cartridge(input) : Packages.Directory(input);
            if (!entries.Any(p => p.Name.EndsWith(".ncz", StringComparison.OrdinalIgnoreCase)))
                return stage;
            var package = Packages.Inspect(path, input, keys, token, []);
            var members = package.Files.Where(c => c.Part.StoredSize > 0 &&
                Ncz.RequiresPreparation(input, c.Part)).ToList();
            long total = members.Sum(c => c.Part.Size), done = 0;
            foreach (var member in members)
            {
                stage.Check();
                stage.StageMember(input, member, bytes => progress(done + bytes, total));
                done += member.Part.Size;
                progress(done, total);
            }
            return stage;
        }
        catch { stage.Dispose(); throw; }
    }

    byte[] HashRange(Stream input, long at, long length, Action<long,long>? progress = null)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        input.Position = at;
        long total=length;
        while (length > 0)
        {
            Check();
            int n = (int)Math.Min(length, buffer.Length);
            input.ReadExactly(buffer.AsSpan(0,n));
            sha.AppendData(buffer,0,n);
            length -= n;
            progress?.Invoke(total-length,total);
        }
        return sha.GetHashAndReset();
    }

    void Verify(FileStream side, Content content, byte[]? storedHash, Action<long,long>? progress = null)
    {
        byte[] h = new byte[HeaderSize];
        side.Position = 0;
        side.ReadExactly(h);
        long Field(int i) => BinaryPrimitives.ReadInt64LittleEndian(h.AsSpan(i));
        int format = BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(8));
        long spans = Field(32), trees = Field(40);
        bool valid = h.AsSpan(0,8).SequenceEqual("NXSLIDX1"u8) && format is 1 or 2 &&
            BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(12)) == HeaderSize &&
            Field(16) == content.Part.StoredSize && Field(24) == content.Part.Size &&
            spans > 0 && spans <= content.Part.Size - 0x4000 && trees >= 0 &&
            h.AsSpan(48,16).SequenceEqual(Convert.FromHexString(content.Id)) &&
            h.AsSpan(64,16).SequenceEqual(h.AsSpan(48,16)) &&
            (content.ExpectedHash == null || h.AsSpan(64,32).SequenceEqual(content.ExpectedHash));
        long available = side.Length - HeaderSize;
        if (valid && trees <= available / 32)
        {
            available -= trees * 32;
            valid = format == 1 ? available % 24 == 0 && spans == available / 24
                : (spans - 1) / 256 + 1 <= available / 16 && spans <= (available - 16*((spans-1)/256+1))/2;
        }
        else valid = false;
        if (!valid) throw new InvalidDataException("The USB game index has an invalid header or belongs to different game data.");
        if (storedHash != null && !h.AsSpan(96,32).SequenceEqual(storedHash))
            throw new IOException("A different compressed copy already uses this game index. Use the original package that created the index.");
        if (!h.AsSpan(128,32).SequenceEqual(HashRange(side,HeaderSize,side.Length-HeaderSize,progress)))
            throw new InvalidDataException("The USB game index failed its checksum. Remove the damaged .nxi file and add the original package again.");
    }

    void StageMember(Stream input, Content member, Action<long> progress)
    {
        string leaf = $"{member.Id}-{input.Length:x16}-{member.Part.Offset:x16}.nxi";
        string final = "nexus/game-index/v1/" + leaf;
        string temporary = "nexus/pc-import/v1/game-folders/" + leaf + ".partial";
        // A former interrupted attempt can leave only this exact staging path.
        string temp = Local(temporary);
        long size=member.Part.Size;
        void Report(double fraction) => progress(Math.Min(size-1,(long)(fraction*size)));
        if (File.Exists(temp)) File.Delete(temp);
        if (File.Exists(Local(final)))
        {
            using var existing = File.OpenRead(Local(final));
            double work=member.Part.StoredSize+(double)(existing.Length-HeaderSize);
            var digest = HashRange(input, member.Part.Offset, member.Part.StoredSize,
                (bytes,_)=>Report(bytes/Math.Max(1,work)));
            Verify(existing, member, digest, (bytes,_)=>Report((member.Part.StoredSize+(double)bytes)/Math.Max(1,work)));
            ++ReusedCount;
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        using var output = new FileStream(Local(temporary), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 256*1024, FileOptions.SequentialScan);
        pending.Add((temporary, final));
        SolidGameIndex.Build(input, member.Part, member.Id, member.ExpectedHash, output, token,
            bytes => { Check(); Report(.95*bytes/size); });
        Check();
        output.Flush(true);
        Verify(output, member, null, (bytes,total)=>Report(.95+.05*bytes/total));
    }

    public void Publish()
    {
        if (published || pending.Count == 0) return;
        var committed = new List<string>();
        try
        {
            Check();
            Directory.CreateDirectory(Local("nexus/game-index/v1"));
            foreach (var item in pending)
            {
                Check();
                File.Move(Local(item.Temporary), Local(item.Final), false);
                committed.Add(item.Final);
            }
            published = true;
        }
        catch (Exception failure)
        {
            foreach (var path in committed)
            {
                try { checkVolume?.Invoke(); File.Delete(Local(path)); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    failure.Data["IndexCleanup"] = cleanup.Message;
                }
            }
            throw;
        }
    }

    public void RollbackPublished()
    {
        if (!published) return;
        foreach (var item in pending)
        {
            checkVolume?.Invoke();
            File.Delete(Local(item.Final));
        }
        published = false;
    }

    public void Dispose()
    {
        if (published) return;
        foreach (var item in pending)
        {
            // Don't delete on a replacement drive if the original disappeared.
            try { checkVolume?.Invoke(); File.Delete(Local(item.Temporary)); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // StageMember reclaims this exact partial when this drive returns.
            }
        }
    }
}
