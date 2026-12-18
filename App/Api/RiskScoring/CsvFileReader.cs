using CsvHelper;

namespace BlueTrack.Api.RiskScoring;

/// <summary>
/// This app's first browser-uploaded-file parsing (confirmed zero
/// precedent elsewhere -- the real ETL only ever does server-side-path
/// BULK INSERT). Uses CsvHelper rather than hand-rolled comma/quote
/// splitting, same "don't hand-roll something a vetted library already
/// solves correctly" reasoning as this app's own MailKit dependency.
/// </summary>
public static class CsvFileReader
{
    /// <summary>
    /// D-198: the most data rows one file may have. Every row is held in
    /// memory while it's imported, so an unbounded file (a browser upload or
    /// a feed) could exhaust the API's memory. Split a bigger file.
    /// </summary>
    public const int MaxRows = 250_000;

    /// <summary>
    /// D-397: CsvHelper 34 detects the separator, recovers from bad quoting
    /// and reads an Excel "sep=" line by default. Pin the CsvHelper 33
    /// behaviour these files were written for: comma-separated, and a
    /// malformed file is an error rather than a guess. Encoding is the
    /// default, as before: a byte order mark is honoured, otherwise UTF-8.
    /// A field missing from a short row reads as "" (the default).
    /// </summary>
    internal static readonly CsvReaderOptions Options = new()
    {
        Separator = ',',
        DetectSeparatorHint = false,
        MalformedData = CsvMalformedDataHandling.Throw
    };

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> ReadRowsAsync(Stream fileStream)
    {
        await using var csv = CsvReader.Create(fileStream, Options, leaveOpen: true);

        var rows = new List<IReadOnlyDictionary<string, string>>();
        while (await csv.ReadAsync())
        {
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in csv.Headers)
            {
                row[header] = csv.GetString(header);
            }
            rows.Add(row);
            if (rows.Count > MaxRows)
            {
                throw Errors.ApiProblemException.BadRequest(
                    $"The file has more than {MaxRows:N0} rows. Split it into smaller files and import each one.");
            }
        }

        // CsvHelper 33 threw on a file with no header row; 34 reads it as no rows. Keep it an error.
        if (csv.Headers.Count == 0)
            throw Errors.ApiProblemException.BadRequest("The file is empty: it has no header row.");

        return rows;
    }

    /// <summary>D-181: just the header row, for the Data Sources Test button (doesn't read the rest of the file).</summary>
    public static async Task<IReadOnlyList<string>> ReadHeaderAsync(Stream fileStream)
    {
        await using var csv = CsvReader.Create(fileStream, Options, leaveOpen: true);
        await csv.ReadAsync();
        return [.. csv.Headers];
    }
}
