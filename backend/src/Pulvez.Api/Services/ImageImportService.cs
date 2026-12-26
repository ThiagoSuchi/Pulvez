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
    IExifMetadataReader metadataReader,
    ILogger<ImageImportService> logger)
{
    private const int ImportBatchSize = 16;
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

    public Task ImportAsync(
        int operationId,
        int? zoneId,
        string directoryPath,
        long found,
        Func<ImageImportProgressDto, Task> reportProgress,
        CancellationToken cancellationToken) =>
        ImportPathsAsync(
            operationId,
            zoneId,
            Directory.EnumerateFiles(directoryPath, "*", SearchOption.TopDirectoryOnly),
            found,
            directoryPath,
            reportProgress,
            cancellationToken);

    public Task ImportSelectedAsync(
        int operationId,
        int? zoneId,
        IReadOnlyList<string> filePaths,
        Func<ImageImportProgressDto, Task> reportProgress,
        CancellationToken cancellationToken) =>
        ImportPathsAsync(
            operationId,
            zoneId,
            filePaths,
            filePaths.Count,
            directoryPath: null,
            reportProgress,
            cancellationToken);

    private async Task ImportPathsAsync(
        int operationId,
        int? zoneId,
        IEnumerable<string> filePaths,
        long found,
        string? directoryPath,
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
            var batch = new List<string>(ImportBatchSize);

            await reportProgress(new ImageImportProgressDto(
                found, processed, imported, duplicates, errors, null, null, completed));

            async Task ProcessBatchAsync(IReadOnlyList<string> filePaths)
            {
                var results = await ImportBatchAsync(
                    operationId,
                    zoneId,
                    filePaths,
                    directoryPath,
                    cancellationToken);

                foreach (var result in results)
                {
                    switch (result.Kind)
                    {
                        case ImportFileKind.Imported:
                            imported++;
                            break;
                        case ImportFileKind.Duplicate:
                            duplicates++;
                            break;
                        case ImportFileKind.Error:
                            break;
                    }

                    if (result.Error is not null)
                    {
                        errors++;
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
            }

            foreach (var filePath in filePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                batch.Add(filePath);
                if (batch.Count == ImportBatchSize)
                {
                    await ProcessBatchAsync(batch);
                    batch.Clear();
                }
            }

            if (batch.Count > 0)
            {
                await ProcessBatchAsync(batch);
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

    private async Task<IReadOnlyList<ImportFileResult>> ImportBatchAsync(
        int operationId,
        int? zoneId,
        IReadOnlyList<string> filePaths,
        string? directoryPath,
        CancellationToken cancellationToken)
    {
        var preparedFiles = new List<PreparedImportFile>(filePaths.Count);
        foreach (var filePath in filePaths)
        {
            preparedFiles.Add(await PrepareImportFileAsync(
                filePath,
                operationId,
                zoneId,
                directoryPath,
                cancellationToken));
        }

        var candidates = preparedFiles.Where(file => file.Image is not null).ToArray();
        if (candidates.Length > 0)
        {
            var metadataResults = await metadataReader.ExtractAsync(
                candidates.Select(file => file.Image!.FilePath).ToArray(),
                cancellationToken);

            for (var index = 0; index < candidates.Length; index++)
            {
                var preparedFile = candidates[index];
                var metadata = index < metadataResults.Count
                    ? metadataResults[index]
                    : new ExifMetadataResult(
                        null,
                        null,
                        null,
                        "O leitor EXIF não retornou um resultado para o arquivo.");

                preparedFile.MetadataError = metadata.Error;
                preparedFile.Image!.CapturedAt = metadata.CapturedAt;
                preparedFile.Image.Latitude = metadata.Latitude;
                preparedFile.Image.Longitude = metadata.Longitude;
                preparedFile.Image.MetadataStatus = metadata.Error is null
                    ? MetadataStatus.Extracted
                    : MetadataStatus.Failed;

                if (metadata.Error is not null)
                {
                    logger.LogWarning(
                        "Unable to extract EXIF metadata from {FileName}: {Error}",
                        preparedFile.FileName,
                        metadata.Error);
                }
            }
        }

        var results = new List<ImportFileResult>(preparedFiles.Count);
        foreach (var preparedFile in preparedFiles)
        {
            if (preparedFile.Image is null)
            {
                results.Add(preparedFile.IsDuplicate
                    ? ImportFileResult.DuplicateResult(preparedFile.FileName)
                    : ImportFileResult.ErrorResult(
                        preparedFile.FileName,
                        preparedFile.MetadataError!));
                continue;
            }

            db.Images.Add(preparedFile.Image);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                db.Entry(preparedFile.Image).State = EntityState.Detached;
                results.Add(ImportFileResult.ImportedResult(
                    preparedFile.FileName,
                    preparedFile.MetadataError));
            }
            catch (DbUpdateException exception)
            {
                db.Entry(preparedFile.Image).State = EntityState.Detached;
                logger.LogError(
                    exception,
                    "Unable to register imported image {FileName}.",
                    preparedFile.FileName);
                results.Add(ImportFileResult.ErrorResult(
                    preparedFile.FileName,
                    "Não foi possível registrar o arquivo."));
            }
        }

        return results;
    }

    private async Task<PreparedImportFile> PrepareImportFileAsync(
        string filePath,
        int operationId,
        int? zoneId,
        string? directoryPath,
        CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(filePath);
        var extension = Path.GetExtension(filePath);
        if (!extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            return PreparedImportFile.Error(fileName, "Extensão não suportada.");
        }

        if (!Path.IsPathFullyQualified(filePath))
        {
            return PreparedImportFile.Error(fileName, "O caminho do arquivo é inválido.");
        }

        try
        {
            var fullPath = Path.GetFullPath(filePath);
            var attributes = File.GetAttributes(fullPath);
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                return PreparedImportFile.Error(fileName, "O caminho selecionado não é um arquivo.");
            }

            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return PreparedImportFile.Error(
                    fileName,
                    "Links simbólicos não são aceitos na importação.");
            }

            var resolvedFile = ResolveExistingPath(fullPath);
            if (directoryPath is not null && !IsWithinDirectory(resolvedFile, directoryPath))
            {
                return PreparedImportFile.Error(
                    fileName,
                    "O arquivo aponta para fora da pasta autorizada.");
            }

            if (await db.Images.AnyAsync(
                    image => image.FilePath == fullPath,
                    cancellationToken))
            {
                return PreparedImportFile.Duplicate(fileName);
            }

            var fileInfo = new FileInfo(fullPath);
            if (fileInfo.Length < JpegSignature.Length)
            {
                return PreparedImportFile.Error(
                    fileName,
                    "Arquivo JPEG inválido ou incompleto.");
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
                    return PreparedImportFile.Error(
                        fileName,
                        "O conteúdo não corresponde a um JPEG.");
                }
            }

            return PreparedImportFile.Candidate(fileName, new Image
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
            });
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException or
                NotSupportedException or System.Security.SecurityException)
        {
            logger.LogWarning(exception, "Unable to read image file {FileName}.", fileName);
            return PreparedImportFile.Error(fileName, "Não foi possível ler o arquivo.");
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

    private sealed class PreparedImportFile(
        string fileName,
        Image? image,
        bool isDuplicate,
        string? error)
    {
        public string FileName { get; } = fileName;
        public Image? Image { get; } = image;
        public bool IsDuplicate { get; } = isDuplicate;
        public string? MetadataError { get; set; } = error;

        public static PreparedImportFile Candidate(string fileName, Image image) =>
            new(fileName, image, false, null);

        public static PreparedImportFile Duplicate(string fileName) =>
            new(fileName, null, true, null);

        public static PreparedImportFile Error(string fileName, string error) =>
            new(fileName, null, false, error);
    }

    private sealed record ImportFileResult(
        ImportFileKind Kind,
        string FileName,
        string? Error)
    {
        public static ImportFileResult ImportedResult(string fileName, string? error) =>
            new(ImportFileKind.Imported, fileName, error);

        public static ImportFileResult DuplicateResult(string fileName) =>
            new(ImportFileKind.Duplicate, fileName, null);

        public static ImportFileResult ErrorResult(string fileName, string error) =>
            new(ImportFileKind.Error, fileName, error);
    }
}
