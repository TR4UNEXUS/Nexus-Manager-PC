using System.Security.Cryptography;
using System.Text;
using LibHac.Common.Keys;
using LibHac.Fs;
using LibHac.Tools.FsSystem;
using LibHac.Tools.FsSystem.NcaUtils;
using Path = System.IO.Path;

namespace Nexus.Pc;

// Each compressed package becomes a playable NSP or XCI. Updates and DLC can
// be added to a game folder without rewriting its existing base game.
public sealed class GameFolderPreparation
{
    sealed record Member(string Name, Part Data, string? Id, byte[]? ExpectedHash, bool CheckFilename);
    readonly List<Member> members;
    readonly byte[] header;
    byte[]? writtenHash;
    const int BufferSize = 1024 * 1024;
    const long Prefix = 0x4000;
    public long Length { get; }

    readonly bool cartridge;
    public string OutputExtension => cartridge?".xci":".nsp";
    GameFolderPreparation(List<Member> entries,Stream source,bool cartridge)
    {
        members = entries;
        this.cartridge=cartridge;
        header = cartridge ? DirectPlayXci.Header(source,entries.Select(e=>(e.Name,e.Data)).ToList()) : MakeHeader(entries);
        Length = checked(header.Length + entries.Sum(entry => checked(entry.Data.Size+(cartridge?DirectPlayXci.Padding(entry.Data.Size):0))));
    }

    static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    public static GameFolderPreparation? Open(string path, Stream input, KeySet keys, CancellationToken token, bool cartridgeOutput=true)
    {
        token.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var entries = Packages.PackageDirectory(path,input);
        if (extension == ".xci") return null;
        if (extension is not (".nsz" or ".xcz") &&
            !entries.Any(entry => entry.Name.EndsWith(".ncz", StringComparison.OrdinalIgnoreCase)))
            return null;
        using var container = new StreamStorage(input, true);

        // Read signed-size fields and CNMT content hashes from the same locked
        // source that supplies the bytes. Read only game data from an XCI's secure partition.
        bool nsz=extension==".nsz";
        var package = Packages.Inspect(path, input, keys, token, [], allowEditedNsp:nsz);
        var contents = package.Files.ToDictionary(file => file.Id, StringComparer.OrdinalIgnoreCase);
        var output = new List<Member>(entries.Count);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var memberExtension = Path.GetExtension(entry.Name).ToLowerInvariant();
            string name = entry.Name;
            string? id = null;
            byte[]? expected = null;
            bool checkFilename=true;
            var data = entry;
            if (memberExtension is ".ncz" or ".nca")
            {
                id = entry.Name.Split('.')[0].ToLowerInvariant();
                Require(id.Length == 32 && id.All(Uri.IsHexDigit), "Invalid content filename in the package.");
                bool compressed = memberExtension == ".ncz";
                using var slice = container.Slice(entry.Offset, entry.Size, true);
                var archive = new Nca(keys, slice);
                long size = archive.Header.NcaSize;
                Require(compressed ? size >= Prefix : size == entry.Size, "The game content size disagrees with its header.");
                data = compressed ? entry with { Size = size, StoredSize = entry.Size } : entry;
                name = id + (archive.Header.ContentType == NcaContentType.Meta ? ".cnmt.nca" : ".nca");
                if (contents.TryGetValue(id, out var content)) {
                    expected=content.ExpectedHash;
                    if(nsz && content.IsMeta){
                        // A repacked NSZ may retain an older filename for the manifest itself.
                        // Bind reuse and conversion to this input's actual metadata bytes.
                        Require(data.Size<=64L*1024*1024,"Game metadata is too large.");
                        if(compressed){
                            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                            Ncz.Decode(input,data,(bytes,count)=>digest.AppendData(bytes,0,count),token);
                            expected=digest.GetHashAndReset();
                        }else{
                            using var meta=slice.AsStream(FileAccess.Read,true);
                            expected=SHA256.HashData(meta);
                        }
                    }
                    checkFilename=!nsz || expected==null;
                }
            }
            Require(names.Add(name), $"Two package members would have the same name: {name}");
            output.Add(new(name, data, id, expected,checkFilename));
        }
        return new(output,input,cartridgeOutput && extension==".xcz");
    }

    static byte[] MakeHeader(List<Member> members)
    {
        var names = members.Select(entry => Encoding.UTF8.GetBytes(entry.Name)).ToList();
        int nameBytes = names.Sum(name => name.Length + 1);
        int padding = (16 - (16 + members.Count * 24 + nameBytes) % 16) % 16;
        Require(nameBytes + padding <= 1048576, "The prepared game has too many long filenames.");
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, true);
        writer.Write("PFS0"u8);
        writer.Write(members.Count);
        writer.Write(nameBytes + padding);
        writer.Write(0);
        long offset = 0;
        int nameOffset = 0;
        for (int i = 0; i < members.Count; ++i)
        {
            writer.Write(offset);
            writer.Write(members[i].Data.Size);
            writer.Write(nameOffset);
            writer.Write(0);
            offset = checked(offset + members[i].Data.Size);
            nameOffset += names[i].Length + 1;
        }
        foreach (var name in names) { writer.Write(name); writer.Write((byte)0); }
        writer.Write(new byte[padding]);
        return buffer.ToArray();
    }

    static bool DigestMatches(Member member, byte[] digest) =>
        (member.ExpectedHash == null || digest.AsSpan().SequenceEqual(member.ExpectedHash)) &&
        (!member.CheckFilename || Packages.Hex(digest.AsSpan(0, 16)) == member.Id);

    public void Write(Stream input, Stream destination, CancellationToken token, Action<long> progress)
    {
        writtenHash = null;
        token.ThrowIfCancellationRequested();
        using var complete = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        destination.Write(header);
        complete.AppendData(header);
        long total = header.Length;
        var padding=new byte[512];
        byte[] buffer = new byte[BufferSize];
        foreach (var member in members)
        {
            token.ThrowIfCancellationRequested();
            using var hash = member.Id != null ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            long received = 0;
            void Accept(byte[] bytes, int count)
            {
                token.ThrowIfCancellationRequested();
                received = checked(received + count);
                Require(received <= member.Data.Size, "A compressed member exceeded its declared size.");
                destination.Write(bytes, 0, count);
                complete.AppendData(bytes, 0, count);
                hash?.AppendData(bytes, 0, count);
                total += count;
                progress(total);
            }
            if (member.Data.StoredSize != 0) Ncz.Decode(input, member.Data, Accept, token);
            else
            {
                input.Position = member.Data.Offset;
                while (received < member.Data.Size)
                {
                    int count = (int)Math.Min(buffer.Length, member.Data.Size - received);
                    input.ReadExactly(buffer, 0, count);
                    Accept(buffer, count);
                }
            }
            Require(received == member.Data.Size, "A game file was incomplete after preparation.");
            if (hash != null) Require(DigestMatches(member, hash.GetHashAndReset()), $"Game content failed verification: {member.Name}");
            if(cartridge){
                int pad=DirectPlayXci.Padding(member.Data.Size);
                destination.Write(padding,0,pad);complete.AppendData(padding,0,pad);total+=pad;progress(total);
            }
        }
        Require(total == Length, "The prepared package length is incorrect.");
        writtenHash = complete.GetHashAndReset();
    }

    // Validate game members against their original identities and check the full
    // bytes of any tickets, certificates or other metadata against this input.
    // Reusing a verified NSP requires no decompression or additional disk space.
    public bool Matches(Stream input, Stream existing, CancellationToken token)
    {
        Dictionary<string, Part> parts;
        try {
            existing.Position=0;Span<byte> magic=stackalloc byte[4];existing.ReadExactly(magic);
            parts=Packages.PackageDirectory(magic.SequenceEqual("PFS0"u8)?"existing.nsp":"existing.xci",existing)
                .ToDictionary(part=>part.Name,StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or DecoderFallbackException or OverflowException) { return false; }
        if (parts.Count!=members.Count || members.Any(member=>!parts.TryGetValue(member.Name,out var file) || file.Size!=member.Data.Size))
            return false;
        var a = new byte[BufferSize];
        var b = new byte[BufferSize];
        foreach (var member in members)
        {
            token.ThrowIfCancellationRequested();
            existing.Position=parts[member.Name].Offset;
            using var hash = member.Id != null ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            if (hash == null) input.Position = member.Data.Offset;
            for (long left = member.Data.Size; left > 0;)
            {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(a.Length, left);
                existing.ReadExactly(a, 0, count);
                if (hash != null) hash.AppendData(a, 0, count);
                else
                {
                    input.ReadExactly(b, 0, count);
                    if (!a.AsSpan(0, count).SequenceEqual(b.AsSpan(0, count))) return false;
                }
                left -= count;
            }
            if (hash != null && !DigestMatches(member, hash.GetHashAndReset())) return false;
        }
        return true;
    }

    // The receiver checks its copy against this digest before committing the upload.
    internal string WriteForUpload(Stream input, Stream output, CancellationToken token)
    {
        Write(input, output, token, _ => { });
        output.Flush();
        Require(output.Length == Length, "The temporary game file is incomplete.");
        return Convert.ToHexString(writtenHash!).ToLowerInvariant();
    }

    public void VerifyWritten(Stream output, CancellationToken token, Action<long>? progress = null)
        => VerifyAndGetDigest(output,token,progress);

    public string VerifyAndGetDigest(Stream output, CancellationToken token, Action<long>? progress = null)
    {
        Require(writtenHash != null && output.Length == Length, "The USB copy of the prepared package is incomplete.");
        output.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        for (long left = Length; left > 0;)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(left, buffer.Length);
            output.ReadExactly(buffer, 0, count);
            hash.AppendData(buffer, 0, count);
            left -= count;
            progress?.Invoke(Length - left);
        }
        var verified=hash.GetHashAndReset();
        Require(verified.AsSpan().SequenceEqual(writtenHash), "The USB drive did not read back the prepared game correctly.");
        return Convert.ToHexString(verified).ToLowerInvariant();
    }
}
