using System.Buffers;
using System.Security.Cryptography;
using LibHac.Common.Keys;

namespace Nexus.Pc;

public sealed class DirectUploadPackage : IDisposable
{
    public FileStream Content { get; }
    public string Digest { get; }
    public string Extension { get; }

    private DirectUploadPackage(FileStream content, string digest, string extension)
        => (Content, Digest, Extension) = (content, digest, extension);

    public static DirectUploadPackage Prepare(GameFolderPackage package, KeySet keys, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        const FileOptions options = FileOptions.SequentialScan | FileOptions.Asynchronous;
        var stream = new FileStream(package.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, options);
        try
        {
            if (stream.Length != package.SourceLength || File.GetLastWriteTimeUtc(package.SourcePath) != package.LastWriteUtc)
                throw new IOException("The source file changed after selection.");

            string extension = Path.GetExtension(package.SourcePath).ToLowerInvariant();
            string digest;
            if (extension is ".xcz" or ".nsz")
            {
                using var source = stream;
                var plan = GameFolderPreparation.Open(package.SourcePath, source, keys, cancel)
                    ?? throw new InvalidDataException("Could not read this compressed package.");
                extension = plan.OutputExtension;
                string path = Path.Combine(Path.GetTempPath(), "nexus-direct-" + Guid.NewGuid().ToString("N") + extension);
                stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    256 * 1024, options | FileOptions.DeleteOnClose);
                digest = plan.WriteForUpload(source, stream, cancel);
            }
            else
            {
                // The paired Switch needs the expected digest before accepting any bytes.
                const int block = 1024 * 1024;
                byte[] buffer = ArrayPool<byte>.Shared.Rent(block);
                try
                {
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    int read;
                    while ((read = stream.Read(buffer, 0, block)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        hash.AppendData(buffer, 0, read);
                    }
                    digest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            cancel.ThrowIfCancellationRequested();
            stream.Position = 0;
            return new(stream, digest, extension);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public void Dispose() => Content.Dispose();
}
