namespace LANCommander.Plugins.Amazon.Storage;

/// <summary>Which LANCommander game an Amazon product was last imported as.</summary>
public sealed record AmazonImportRecord
{
    public string ProductId { get; init; } = string.Empty;
    public Guid GameId { get; init; }
    public string Title { get; init; } = string.Empty;
    /// <summary>Amazon's version id of the build imported; a different live version means an update.</summary>
    public string? Version { get; init; }
    public DateTimeOffset ImportedOn { get; init; }
}

/// <summary>
/// Remembers which game each Amazon product was imported as, so that importing it again updates that
/// game with a new version instead of adding a second one.
/// </summary>
public sealed class AmazonImportMapStore(AmazonPluginPaths paths)
{
    private readonly Lock _lock = new();
    private Dictionary<string, AmazonImportRecord>? _records;

    public event Action? Changed;

    public AmazonImportRecord? Get(string productId)
    {
        lock (_lock)
            return Records.GetValueOrDefault(productId);
    }

    public IReadOnlyDictionary<string, AmazonImportRecord> GetAll()
    {
        lock (_lock)
            return new Dictionary<string, AmazonImportRecord>(Records);
    }

    public void Record(AmazonImportRecord record)
    {
        lock (_lock)
        {
            Records[record.ProductId] = record;

            JsonFile.Write(paths.Imports, Records, AmazonJsonContext.Default.DictionaryStringAmazonImportRecord);
        }

        Changed?.Invoke();
    }

    private Dictionary<string, AmazonImportRecord> Records
        => _records ??= JsonFile.Read(paths.Imports, AmazonJsonContext.Default.DictionaryStringAmazonImportRecord) ?? [];
}
