namespace ServiceLib.Models.Dto;

/// <summary>
/// Outcome of a batch import: how many profiles were dropped because the current core cannot use them.
/// </summary>
public class BatchImportResult
{
    private readonly HashSet<string> _filtered = new(StringComparer.Ordinal);

    /// <summary>
    /// True when the import actually applied the "filter invalid profiles" option.
    /// </summary>
    public bool FilterEnabled { get; set; }

    public int Filtered => _filtered.Count;

    /// <summary>
    /// Counted once per source entry: the same data may be parsed by several strategies.
    /// </summary>
    public void AddFiltered(string key) => _filtered.Add(key);
}
