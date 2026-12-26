using Pulvez.Api.Contracts.Images;

namespace Pulvez.Api.Services;

public sealed class DesktopImageSelectionService(ImageImportSelectionStore selectionStore)
{
    public bool TryRegister(
        DesktopImageSelectionRequestDto request,
        out DesktopImageSelectionResponseDto? selection,
        out string? error)
    {
        selection = null;
        error = null;
        var hasDirectory = !string.IsNullOrWhiteSpace(request.DirectoryPath);
        var hasFiles = request.FilePaths is not null;
        if (hasDirectory == hasFiles)
        {
            error = "Informe uma pasta ou uma lista de arquivos, mas não ambos.";
            return false;
        }

        string[] filePaths;
        if (hasDirectory)
        {
            if (!TryGetSupportedFiles(request.DirectoryPath!, out filePaths))
            {
                error = "A pasta informada não existe ou não pode ser acessada.";
                return false;
            }
        }
        else if (!TryNormalizeFilePaths(request.FilePaths!, out filePaths, out error))
        {
            return false;
        }

        var selectionId = selectionStore.ReplaceSelection(filePaths);
        selection = new DesktopImageSelectionResponseDto(
            selectionId,
            filePaths.Select(filePath => new FileInfo(filePath).Name).ToArray());
        return true;
    }

    private static bool TryGetSupportedFiles(string directoryPath, out string[] filePaths)
    {
        filePaths = [];
        if (!Path.IsPathFullyQualified(directoryPath))
        {
            return false;
        }

        try
        {
            var fullDirectoryPath = Path.GetFullPath(directoryPath);
            if (!Directory.Exists(fullDirectoryPath))
            {
                return false;
            }

            filePaths = Directory
                .EnumerateFiles(fullDirectoryPath, "*", SearchOption.TopDirectoryOnly)
                .Where(IsSupportedExtension)
                .Select(Path.GetFullPath)
                .ToArray();
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException or
                NotSupportedException)
        {
            return false;
        }
    }

    private static bool TryNormalizeFilePaths(
        IReadOnlyList<string> requestedPaths,
        out string[] filePaths,
        out string? error)
    {
        filePaths = [];
        error = null;
        if (requestedPaths.Count == 0 ||
            requestedPaths.Any(path => string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)))
        {
            error = "A seleção contém um caminho de arquivo inválido.";
            return false;
        }

        try
        {
            var pathComparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            filePaths = requestedPaths
                .Select(Path.GetFullPath)
                .Distinct(pathComparer)
                .ToArray();
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or NotSupportedException)
        {
            error = "A seleção contém um caminho de arquivo inválido.";
            return false;
        }
    }

    private static bool IsSupportedExtension(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
    }
}
