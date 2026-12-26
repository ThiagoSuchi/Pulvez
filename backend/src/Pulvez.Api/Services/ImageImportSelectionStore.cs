namespace Pulvez.Api.Services;

public sealed class ImageImportSelectionStore
{
    private static readonly TimeSpan SelectionLifetime = TimeSpan.FromHours(2);
    private readonly object _sync = new();
    private Guid? _selectionId;
    private string[] _filePaths = [];
    private DateTimeOffset _expiresAt;

    public Guid ReplaceSelection(IReadOnlyList<string> filePaths)
    {
        lock (_sync)
        {
            var selectionId = Guid.NewGuid();
            _selectionId = selectionId;
            _filePaths = filePaths.ToArray();
            _expiresAt = DateTimeOffset.UtcNow.Add(SelectionLifetime);
            return selectionId;
        }
    }

    public bool TryTakeSelection(Guid selectionId, out IReadOnlyList<string> filePaths)
    {
        lock (_sync)
        {
            if (_selectionId != selectionId || DateTimeOffset.UtcNow >= _expiresAt)
            {
                if (DateTimeOffset.UtcNow >= _expiresAt)
                {
                    Clear();
                }

                filePaths = [];
                return false;
            }

            filePaths = _filePaths;
            Clear();
            return true;
        }
    }

    private void Clear()
    {
        _selectionId = null;
        _filePaths = [];
        _expiresAt = default;
    }
}
