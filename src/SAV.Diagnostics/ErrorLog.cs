namespace SAV.Diagnostics;

/// <summary>
/// Reads back the error log that the application writes.
///
/// <para>The diagnostic report has always had a <c>RecentErrors</c> field and
/// nothing ever filled it, so every report said <c>count=0</c> however many
/// errors the user had actually hit. That made the report worse than useless
/// for the one situation it exists for.</para>
/// </summary>
public static class ErrorLog
{
    public static string DirectoryPath => AppIdentity.DataRoot;

    public static string FilePath => Path.Combine(DirectoryPath, "errors.log");

    /// <summary>
    /// The last <paramref name="lines"/> entries, oldest first, re-redacted.
    ///
    /// <para>Redacting again on the way out is deliberate even though entries
    /// are redacted on the way in. A log file can outlive the code that wrote
    /// it: lines already on disk were written before the redaction rules were
    /// tightened, and this is the point where they would be pulled back into a
    /// report the user might send to someone. Redacting twice costs nothing;
    /// trusting the file costs the user their privacy.</para>
    /// </summary>
    public static IReadOnlyList<string> Tail(int lines = 20, IEnumerable<uint>? knownAccountIds = null)
    {
        if (lines <= 0) return [];

        try
        {
            if (!File.Exists(FilePath)) return [];

            // Share the file: the application has it open for appending.
            using var stream = new FileStream(
                FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);

            var ring = new Queue<string>(lines);
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (ring.Count == lines) ring.Dequeue();
                ring.Enqueue(line);
            }

            // Pass the caller's AccountIDs through. Without them Redact only
            // catches full SteamID64s, so a bare 32-bit AccountID sitting in an
            // older log line went into the report untouched -- and the caller
            // is the one place that knows which IDs are the user's.
            var known = knownAccountIds is null ? null : knownAccountIds.ToArray();
            return [.. ring.Select(l => DiagnosticReport.Redact(l, known))];
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }
}
