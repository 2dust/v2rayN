namespace ServiceLib.Models.Dto;

/// <summary>
/// Outcome of a batch import: how many profiles were added and which ones were dropped because
/// the running core cannot use them.
/// </summary>
public class BatchImportResult
{
    private readonly HashSet<string> _filteredKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// Remarks of the dropped profiles, one entry per distinct source entry.
    /// </summary>
    public List<string> FilteredRemarks { get; } = [];

    public int Filtered => _filteredKeys.Count;

    /// <summary>
    /// True when the import actually applied the "filter invalid profiles" option.
    /// </summary>
    public bool FilterEnabled { get; set; }

    public void AddFiltered(string key, string? remarks)
    {
        if (_filteredKeys.Add(key))
        {
            FilteredRemarks.Add(remarks ?? key);
        }
    }
}
