using System.Security.Cryptography;
using SawFlaw.Application;

namespace SawFlaw.Infrastructure.Media;

public sealed class PrivateVolumeMediaStorage : IPrivateMediaStorage
{
    private readonly string _rootPath;
    private readonly string _stagingPath;
    private readonly string _privatePath;

    public PrivateVolumeMediaStorage(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
            throw new ArgumentException("Private media volume root path is required.", nameof(rootPath));

        _rootPath = Path.GetFullPath(rootPath);
        _stagingPath = Path.Combine(_rootPath, "staging");
        _privatePath = Path.Combine(_rootPath, "private");
        Directory.CreateDirectory(_stagingPath);
        Directory.CreateDirectory(_privatePath);
    }

    public string RootPath => _rootPath;

    public async Task<string> StageAndCommitAsync(
        Guid submissionId,
        int version,
        Guid mediaAssetId,
        string extension,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken)
    {
        if (version <= 0) throw new ArgumentOutOfRangeException(nameof(version));
        if (extension is not ("jpg" or "png" or "webp"))
            throw new ArgumentException("Unsupported media extension.", nameof(extension));

        var storageKey = $"private/submissions/{submissionId:N}/v{version}/{mediaAssetId:N}.{extension}";
        var targetPath = ResolveSafePrivatePath(storageKey);
        var stagedPath = Path.Combine(_stagingPath, $"{Guid.NewGuid():N}.tmp");

        Directory.CreateDirectory(_stagingPath);
        var targetDir = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException("Target directory could not be resolved.");
        Directory.CreateDirectory(targetDir);

        try
        {
            await using (var fs = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await fs.WriteAsync(payload, cancellationToken);
                await fs.FlushAsync(cancellationToken);
                fs.Flush(flushToDisk: true);
            }

            File.Move(stagedPath, targetPath, overwrite: false);
            return storageKey;
        }
        catch
        {
            TryDeleteFileQuietly(stagedPath);
            throw;
        }
    }

    public Task TryDeleteUncommittedAsync(string storageKey, CancellationToken cancellationToken)
    {
        if (TryResolveSafePrivatePath(storageKey, out var fullPath))
        {
            TryDeleteFileQuietly(fullPath);
        }

        return Task.CompletedTask;
    }

    public async Task<Stream?> OpenReadVerifiedAsync(string storageKey, string expectedSha256, CancellationToken cancellationToken)
    {
        if (!TryResolveSafePrivatePath(storageKey, out var fullPath) || !File.Exists(fullPath))
            return null;

        var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        try
        {
            var actualHash = await SHA256.HashDataAsync(stream, cancellationToken);
            var actualHex = Convert.ToHexString(actualHash).ToLowerInvariant();
            var expectedBytes = System.Text.Encoding.ASCII.GetBytes(expectedSha256.Trim().ToLowerInvariant());
            var actualBytes = System.Text.Encoding.ASCII.GetBytes(actualHex);
            if (expectedBytes.Length != actualBytes.Length || !CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
            {
                await stream.DisposeAsync();
                throw new InvalidDataException($"Private media integrity mismatch for storage key '{storageKey}'.");
            }

            stream.Position = 0;
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    public async Task<bool> ExistsVerifiedAsync(string storageKey, string expectedSha256, CancellationToken cancellationToken)
    {
        await using var stream = await OpenReadVerifiedAsync(storageKey, expectedSha256, cancellationToken);
        return stream is not null;
    }

    public Task<MediaReconciliationReport> ReconcileAsync(
        IReadOnlySet<string> committedStorageKeys,
        TimeSpan orphanGracePeriod,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_stagingPath);
        Directory.CreateDirectory(_privatePath);

        var cutoffUtc = DateTime.UtcNow - orphanGracePeriod;
        var stagingRemoved = 0;
        var privateRemoved = 0;
        var removedKeys = new List<string>();
        var missingKeys = new List<string>();

        foreach (var stagedFile in Directory.EnumerateFiles(_stagingPath, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.GetLastWriteTimeUtc(stagedFile) <= cutoffUtc)
            {
                var rel = Path.GetRelativePath(_rootPath, stagedFile).Replace('\\', '/');
                if (TryDeleteFileQuietly(stagedFile))
                {
                    stagingRemoved++;
                    removedKeys.Add(rel);
                }
            }
        }

        foreach (var privateFile in Directory.EnumerateFiles(_privatePath, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relKey = Path.GetRelativePath(_rootPath, privateFile).Replace('\\', '/');
            if (!committedStorageKeys.Contains(relKey) && File.GetLastWriteTimeUtc(privateFile) <= cutoffUtc)
            {
                if (TryDeleteFileQuietly(privateFile))
                {
                    privateRemoved++;
                    removedKeys.Add(relKey);
                }
            }
        }

        foreach (var committedKey in committedStorageKeys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryResolveSafePrivatePath(committedKey, out var fullPath) || !File.Exists(fullPath))
            {
                missingKeys.Add(committedKey);
            }
        }

        return Task.FromResult(new MediaReconciliationReport(
            stagingRemoved,
            privateRemoved,
            missingKeys.Count,
            removedKeys,
            missingKeys));
    }

    private string ResolveSafePrivatePath(string storageKey)
    {
        if (!TryResolveSafePrivatePath(storageKey, out var fullPath))
            throw new InvalidOperationException($"Invalid private storage key '{storageKey}'.");
        return fullPath;
    }

    private bool TryResolveSafePrivatePath(string storageKey, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(storageKey)
            || !storageKey.StartsWith("private/", StringComparison.Ordinal)
            || storageKey.Contains("..", StringComparison.Ordinal)
            || storageKey.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        var candidate = Path.GetFullPath(Path.Combine(_rootPath, storageKey));
        var privatePrefix = _privatePath.EndsWith(Path.DirectorySeparatorChar)
            ? _privatePath
            : _privatePath + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(privatePrefix, StringComparison.Ordinal))
            return false;

        fullPath = candidate;
        return true;
    }

    private static bool TryDeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return false;
    }
}
