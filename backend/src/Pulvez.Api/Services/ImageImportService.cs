using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pulvez.Api.Configuration;
using Pulvez.Api.Contracts.Images;
using Pulvez.Api.Data;
using Pulvez.Api.Domain.Entities;

namespace Pulvez.Api.Services;

public sealed class ImageImportService(
    AppDbContext db,
    IOptions<ImageImportOptions> options,
    ILogger<ImageImportService> logger)
{
    private static readonly SemaphoreSlim ImportGate = new(1, 1);
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];

    public string? ValidateDirectory(string? directoryPath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(directoryPath) ||
            !Path.IsPathFullyQualified(directoryPath))
        {
            return "Informe o caminho absoluto de uma pasta autorizada.";
        }

        string resolvedDirectory;
        try
        {
            var requestedPath = Path.GetFullPath(directoryPath);
            if (!Directory.Exists(requestedPath))
            {
                return "A pasta informada não existe ou não pode ser acessada.";
            }

            resolvedDirectory = ResolveExistingPath(requestedPath);
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException or
                NotSupportedException)
        {
            return "A pasta informada não existe ou não pode ser acessada.";
        }

        var allowedRoots = GetAllowedRoots();
        if (allowedRoots.Count == 0)
        {
            return "Nenhuma pasta de importação autorizada está configurada.";
        }

        foreach (var allowedRoot in allowedRoots)
        {
            if (!Path.IsPathFullyQualified(allowedRoot) || !Directory.Exists(allowedRoot))
            {
                continue;
            }

            try
            {
                var resolvedRoot = ResolveExistingPath(Path.GetFullPath(allowedRoot));
                if (IsWithinDirectory(resolvedDirectory, resolvedRoot))
                {
                    fullPath = resolvedDirectory;
                    return null;
                }
            }
            catch (Exception exception) when (
                exception is ArgumentException or IOException or UnauthorizedAccessException or
                    NotSupportedException)
            {
                logger.LogWarning(exception, "Ignoring unavailable image import root.");
            }
        }

        return "A pasta deve estar dentro de uma raiz de importação autorizada.";
    }

    public long CountFiles(string directoryPath) =>
        Directory.EnumerateFiles(directoryPath, "*", SearchOption.TopDirectoryOnly).LongCount();

    public async Task ImportAsync(
        int operationId,
        int? zoneId,
        string directoryPath,
        long found,
        Func<ImageImportProgressDto, Task> reportProgress,
        CancellationToken cancellationToken)
    {
        await ImportGate.WaitAsync(cancellationToken);
        try
        {
            long processed = 0;
            long imported = 0;
            long duplicates = 0;
            long errors = 0;
            var completed = found == 0;

            await reportProgress(new ImageImportProgressDto(
                found, processed, imported, duplicates, errors, null, null, completed));

            foreach (var filePath in Directory.EnumerateFiles(
                         directoryPath,
                         "*",
                         SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = await ImportFileAsync(
                    operationId,
                    zoneId,
                    filePath,
                    directoryPath,
                    cancellationToken);

                switch (result.Kind)
                {
                    case ImportFileKind.Imported:
                        imported++;
                        break;
                    case ImportFileKind.Duplicate:
                        duplicates++;
                        break;
                    case ImportFileKind.Error:
                        errors++;
                        break;
                }

                processed++;
                if (processed > found)
                {
                    found = processed;
                }

                completed = processed >= found;
                await reportProgress(new ImageImportProgressDto(
                    found,
                    processed,
                    imported,
                    duplicates,
                    errors,
                    result.FileName,
                    result.Error,
                    completed));
            }

            if (!completed)
            {
                await reportProgress(new ImageImportProgressDto(
                    found,
                    processed,
                    imported,
                    duplicates,
                    errors,
                    null,
                    null,
                    IsComplete: true));
            }
        }
        finally
        {
            ImportGate.Release();
        }
    }

    private async Task<ImportFileResult> ImportFileAsync(
        int operationId,
        int? zoneId,
        string filePath,
        string directoryPath,
        CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(filePath);
        var extension = Path.GetExtension(filePath);
        if (!extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            return ImportFileResult.ErrorResult(fileName, "Extensão não suportada.");
        }

        var fullPath = Path.GetFullPath(filePath);
        try
        {
            var attributes = File.GetAttributes(fullPath);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return ImportFileResult.ErrorResult(
                    fileName,
                    "Links simbólicos não são aceitos na importação.");
            }

            var resolvedFile = ResolveExistingPath(fullPath);
            if (!IsWithinDirectory(resolvedFile, directoryPath))
            {
                return ImportFileResult.ErrorResult(
                    fileName,
                    "O arquivo aponta para fora da pasta autorizada.");
            }

            if (await db.Images.AnyAsync(
                    image => image.FilePath == fullPath,
                    cancellationToken))
            {
                return ImportFileResult.DuplicateResult(fileName);
            }

            var fileInfo = new FileInfo(fullPath);
            if (fileInfo.Length < JpegSignature.Length)
            {
                return ImportFileResult.ErrorResult(fileName, "Arquivo JPEG inválido ou incompleto.");
            }

            await using (var stream = new FileStream(
                             fullPath,
                             FileMode.Open,
                             FileAccess.Read,
                             FileShare.Read,
                             bufferSize: 4096,
                             useAsync: true))
            {
                var signature = new byte[JpegSignature.Length];
                await stream.ReadExactlyAsync(signature, cancellationToken);
                if (!signature.AsSpan().SequenceEqual(JpegSignature))
                {
                    return ImportFileResult.ErrorResult(fileName, "O conteúdo não corresponde a um JPEG.");
                }
            }

            var image = new Image
            {
                OperationId = operationId,
                ZoneId = zoneId,
                FileName = fileName,
                FilePath = fullPath,
                FileSize = fileInfo.Length,
                CapturedAt = null,
                Latitude = null,
                Longitude = null,
                ImportedAt = DateTime.UtcNow,
                MetadataStatus = MetadataStatus.Pending,
            };

            db.Images.Add(image);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                db.Entry(image).State = EntityState.Detached;
            }
            catch (DbUpdateException exception)
            {
                db.Entry(image).State = EntityState.Detached;
                logger.LogError(exception, "Unable to register imported image {FileName}.", fileName);
                return ImportFileResult.ErrorResult(fileName, "Não foi possível registrar o arquivo.");
            }

            return ImportFileResult.ImportedResult(fileName);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            logger.LogWarning(exception, "Unable to read image file {FileName}.", fileName);
            return ImportFileResult.ErrorResult(fileName, "Não foi possível ler o arquivo.");
        }
    }

    private IReadOnlyList<string> GetAllowedRoots()
    {
        var configuredRoots = options.Value.AllowedRoots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .ToArray();
        if (configuredRoots.Length > 0)
        {
            return configuredRoots;
        }

        var picturesPath = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        return string.IsNullOrWhiteSpace(picturesPath) ? [] : [picturesPath];
    }

    private static string ResolveExistingPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var pathRoot = Path.GetPathRoot(fullPath)
            ?? throw new IOException("The path has no root.");
        var currentPath = pathRoot;
        var segments = fullPath[pathRoot.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            var candidate = Path.Combine(currentPath, segment);
            FileSystemInfo entry = Directory.Exists(candidate)
                ? new DirectoryInfo(candidate)
                : new FileInfo(candidate);
            if (!entry.Exists)
            {
                throw new FileNotFoundException("The path does not exist.", candidate);
            }

            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                currentPath = entry.ResolveLinkTarget(returnFinalTarget: true)?.FullName
                    ?? throw new IOException("Unable to resolve a symbolic link.");
            }
            else
            {
                currentPath = candidate;
            }
        }

        return Path.GetFullPath(currentPath);
    }

    private static bool IsWithinDirectory(string path, string directory)
    {
        var relativePath = Path.GetRelativePath(directory, path);
        return relativePath == "." ||
            (!Path.IsPathRooted(relativePath) &&
             relativePath != ".." &&
             !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
             !relativePath.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private enum ImportFileKind
    {
        Imported,
        Duplicate,
        Error,
    }

    private sealed record ImportFileResult(
        ImportFileKind Kind,
        string FileName,
        string? Error)
    {
        public static ImportFileResult ImportedResult(string fileName) =>
            new(ImportFileKind.Imported, fileName, null);

        public static ImportFileResult DuplicateResult(string fileName) =>
            new(ImportFileKind.Duplicate, fileName, null);

        public static ImportFileResult ErrorResult(string fileName, string error) =>
            new(ImportFileKind.Error, fileName, error);
    }
}
