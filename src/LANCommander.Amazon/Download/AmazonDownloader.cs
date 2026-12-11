using System.Security.Cryptography;
using LANCommander.Amazon.Api;
using LANCommander.Amazon.Manifests;

namespace LANCommander.Amazon.Download;

/// <summary>How far a download has come.</summary>
public sealed record DownloadProgress(long BytesDone, long BytesTotal, int FilesDone, int FilesTotal, string? CurrentFile);

/// <summary>A file to download and where to put it.</summary>
/// <param name="File">The file, as the manifest lists it.</param>
/// <param name="TargetPath">Where it goes, relative to the destination folder, with <c>/</c>.</param>
public sealed record DownloadItem(ManifestFile File, string TargetPath);

public sealed class DownloadOptions
{
    /// <summary>Files downloaded at the same time. nile uses 6.</summary>
    public int Parallelism { get; init; } = 6;

    /// <summary>Attempts per file before the download fails.</summary>
    public int Attempts { get; init; } = 3;

    /// <summary>
    /// Keep a file that is already in place with the right size and hash, so an interrupted
    /// download picks up where it stopped.
    /// </summary>
    public bool Resume { get; init; } = true;
}

/// <summary>
/// Downloads a game's files from the CDN (<c>{downloadUrl}/files/{sha256}</c>), checking each
/// against its SHA-256. Each file is written to <c>name.part</c> and renamed when it checks out.
/// </summary>
public sealed class AmazonDownloader(HttpClient http)
{
    public async Task DownloadAsync(
        GameDownload download,
        IReadOnlyList<DownloadItem> items,
        string destination,
        DownloadOptions? options = null,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new DownloadOptions();

        var root = Path.GetFullPath(destination);
        var total = items.Sum(item => item.File.Size);
        long bytesDone = 0;
        var filesDone = 0;

        void Report(long bytes, bool fileFinished, string? name)
        {
            var doneBytes = Interlocked.Add(ref bytesDone, bytes);
            var doneFiles = fileFinished ? Interlocked.Increment(ref filesDone) : Volatile.Read(ref filesDone);
            progress?.Report(new DownloadProgress(doneBytes, total, doneFiles, items.Count, name));
        }

        Directory.CreateDirectory(root);

        await Parallel.ForEachAsync(
            items,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Parallelism), CancellationToken = cancellationToken },
            async (item, token) =>
            {
                var target = Path.GetFullPath(Path.Combine(root, item.TargetPath));

                // A manifest path can't be allowed to write outside the destination.
                if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new InvalidOperationException($"{item.TargetPath} is outside the download folder.");

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                if (options.Resume && await IsInPlaceAsync(target, item.File, token))
                {
                    Report(item.File.Size, true, item.TargetPath);
                    return;
                }

                await DownloadFileAsync(download, item, target, options.Attempts, bytes => Report(bytes, false, item.TargetPath), token);
                Report(0, true, item.TargetPath);
            });
    }

    private async Task DownloadFileAsync(GameDownload download, DownloadItem item, string target, int attempts, Action<long> reportBytes, CancellationToken cancellationToken)
    {
        var part = target + ".part";

        for (var attempt = 1; ; attempt++)
        {
            long written = 0;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, download.FileUrl(item.File.Sha256));
                request.Headers.TryAddWithoutValidation("User-Agent", AmazonHttp.UserAgent);

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                if (!response.IsSuccessStatusCode)
                    throw new AmazonApiException($"Downloading {item.File.Path}: Amazon answered {(int)response.StatusCode} {response.ReasonPhrase}.", response.StatusCode);

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                {
                    var buffer = new byte[1 << 16];
                    int read;

                    while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        written += read;
                        reportBytes(read);
                    }
                }

                var actual = Convert.ToHexStringLower(hash.GetHashAndReset());

                if (written != item.File.Size || actual != item.File.Sha256)
                    throw new InvalidDataException($"{item.File.Path} arrived damaged ({written} bytes, hash {actual[..12]}…).");

                File.Move(part, target, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < attempts && ex is not OperationCanceledException)
            {
                reportBytes(-written);
                TryDelete(part);
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancellationToken);
            }
            catch
            {
                reportBytes(-written);
                TryDelete(part);
                throw;
            }
        }
    }

    private static async Task<bool> IsInPlaceAsync(string path, ManifestFile file, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);

        if (!info.Exists || info.Length != file.Size)
            return false;

        await using var stream = info.OpenRead();
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);

        return Convert.ToHexStringLower(hash) == file.Sha256;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
