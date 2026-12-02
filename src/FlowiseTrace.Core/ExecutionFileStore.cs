using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FlowiseTrace.Core;

public sealed record SingleSaveResult(string FilePath, bool Reused);

/// <summary>
/// File layout under the executions folder next to the EXE:
/// <c>{yyyy-MM-dd}/single/{HH-mm-ss}_{agentflow}_{executionId}.json</c> (execution creation time, local) and
/// <c>{yyyy-MM-dd}/{HH-mm-ss}_{agentflow}_{count}/{NNN}_{executionId}.json</c> (batch start time, local).
/// Every write is atomic (temporary file + move without overwrite); nothing is ever deleted or overwritten.
/// </summary>
public sealed partial class ExecutionFileStore
{
    /// <summary>Classic Windows MAX_PATH minus the terminating null: paths stay usable without long-path support.</summary>
    public const int MaxPathLength = 259;
    private const int MaxNameLength = 40;
    private const int TempSuffixLength = 13; // ".{8 hex}.tmp"
    private const int MaxVersionSuffixLength = 6; // "_v9999"
    private const int MinSingleLabelLength = 8;

    private readonly TimeZoneInfo _timeZone;

    public ExecutionFileStore(string executionsRoot, TimeZoneInfo? timeZone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executionsRoot);
        Root = Path.GetFullPath(executionsRoot);
        _timeZone = timeZone ?? TimeZoneInfo.Local;
    }

    public string Root { get; }

    /// <summary>Creates the executions folder if needed and proves it is writable, before any network request.</summary>
    public void EnsureWritable()
    {
        try
        {
            Directory.CreateDirectory(Root);
            var probe = Path.Combine(Root, $".write-test-{Guid.NewGuid():N}.tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            throw Unwritable(Root, ex);
        }
    }

    public Task<SingleSaveResult> SaveSingleAsync(NormalizedExecution execution, Guid executionId, DateTimeOffset retrievedAt, CancellationToken cancellationToken) =>
        SaveSingleAsync(execution, executionId, agentflowName: null, retrievedAt, cancellationToken);

    /// <summary>
    /// Saves <c>{HH-mm-ss}_{agentflow}_{executionId}.json</c>. The agentflow part is the sanitized
    /// <paramref name="agentflowName"/>, else the execution's agentflowId; it is shortened to fit the path limit and left
    /// out (<c>{HH-mm-ss}_{executionId}.json</c>) when neither is available or there is no room. Identical content already
    /// saved under any of these names for the same execution is reused; changed content gets the next <c>_vN</c>.
    /// </summary>
    public async Task<SingleSaveResult> SaveSingleAsync(NormalizedExecution execution, Guid executionId, string? agentflowName, DateTimeOffset retrievedAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        var stamp = TimeZoneInfo.ConvertTime(execution.CreatedDate ?? retrievedAt, _timeZone);
        var directory = Path.Combine(Root, stamp.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "single");
        var id = executionId.ToString("D");
        var time = stamp.ToString("HH-mm-ss", CultureInfo.InvariantCulture);
        EnsureUnderRoot(directory);

        // Worst case without the agentflow part: directory \ time_uuid_v9999.json + temporary suffix.
        var fixedLength = directory.Length + 1 + time.Length + 1 + id.Length + MaxVersionSuffixLength + 5 + TempSuffixLength;
        EnsurePathLength(fixedLength);
        var agentflow = SingleFileAgentflowLabel(agentflowName, execution.AgentflowId, Math.Min(MaxNameLength, MaxPathLength - fixedLength - 1));
        var baseName = agentflow.Length == 0 ? $"{time}_{id}" : $"{time}_{agentflow}_{id}";

        var bytes = execution.ToUtf8Json();
        CreateDirectory(directory);

        var maxVersion = 0;
        foreach (var existing in EnumerateVersions(directory, id))
        {
            maxVersion = Math.Max(maxVersion, existing.Version);
            if (await HasSameContentAsync(existing.Path, bytes, cancellationToken).ConfigureAwait(false))
            {
                return new SingleSaveResult(existing.Path, Reused: true);
            }
        }

        for (var version = maxVersion + 1; version < maxVersion + 100; version++)
        {
            var name = version == 1 ? baseName + ".json" : $"{baseName}_v{version.ToString(CultureInfo.InvariantCulture)}.json";
            var path = Path.Combine(directory, name);
            if (await AtomicFile.TryWriteNewAsync(path, bytes, cancellationToken).ConfigureAwait(false))
            {
                return new SingleSaveResult(path, Reused: false);
            }
        }

        throw new ExportFileException(ExportFileErrorKind.WriteFailed, $"Cannot create a new file version in {directory}.");
    }

    /// <summary>Plans a unique batch folder. The folder is created only when the first execution is saved.</summary>
    public BatchFolder CreateBatchFolder(DateTimeOffset startedAt, string agentflowLabel, Guid agentflowId, int requested)
    {
        var stamp = TimeZoneInfo.ConvertTime(startedAt, _timeZone);
        var dateDirectory = Path.Combine(Root, stamp.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var time = stamp.ToString("HH-mm-ss", CultureInfo.InvariantCulture);
        var count = requested.ToString(CultureInfo.InvariantCulture);
        var width = BatchFolder.IndexWidth(requested);

        // Worst case: date folder \ time_name_count-99 \ NNN_uuid.json + temporary suffix.
        var fixedLength = dateDirectory.Length + 1 + time.Length + 1 + 1 + count.Length + 3 + 1 + width + 1 + 36 + 5 + TempSuffixLength;
        var available = Math.Min(MaxNameLength, MaxPathLength - fixedLength);
        if (available < 8)
        {
            throw PathTooLong();
        }

        var name = SanitizeSegment(agentflowLabel, available);
        if (name.Length == 0)
        {
            name = SanitizeSegment(agentflowId.ToString("D"), available);
        }

        var folder = new BatchFolder(this, dateDirectory, $"{time}_{name}_{count}", width);
        EnsureUnderRoot(folder.PlannedPath);
        return folder;
    }

    /// <summary>
    /// Makes a string safe as one folder-name segment: letters, digits, '-', '_' and '.' are kept, everything else
    /// (path separators, reserved characters, whitespace, control characters) becomes '-'. Windows reserved device
    /// names are prefixed with '_'. Returns an empty string when nothing usable remains.
    /// </summary>
    public static string SanitizeSegment(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value) || maxLength <= 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var ch in value.Normalize(NormalizationForm.FormC))
        {
            var keep = char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.';
            if (keep)
            {
                builder.Append(ch);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var result = CollapseDashes().Replace(builder.ToString(), "-").Trim('-', '.', '_', ' ');
        if (result.Length > maxLength)
        {
            result = result[..maxLength].TrimEnd('-', '.', '_', ' ');
        }

        if (IsReservedName(result))
        {
            result = ("_" + result)[..Math.Min(result.Length + 1, maxLength)];
        }

        return result;
    }

    /// <summary>The agentflow part of a single-execution file name: sanitized name, else agentflowId, else empty.</summary>
    internal static string SingleFileAgentflowLabel(string? agentflowName, string? agentflowId, int available)
    {
        if (available < MinSingleLabelLength)
        {
            return string.Empty;
        }

        var label = SanitizeSegment(agentflowName, available);
        return label.Length > 0 ? label : SanitizeSegment(agentflowId, available);
    }

    public static bool IsReservedName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd(' ');
        return ReservedName().IsMatch(stem);
    }

    internal void EnsureUnderRoot(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new ExportFileException(ExportFileErrorKind.WriteFailed, "Refusing to write outside the executions folder.");
        }
    }

    internal static void EnsurePathLength(int length)
    {
        if (length > MaxPathLength)
        {
            throw PathTooLong();
        }
    }

    internal static void CreateDirectory(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            throw Unwritable(directory, ex);
        }
    }

    internal static bool IsFileSystemError(Exception ex) =>
        ex is UnauthorizedAccessException or IOException or NotSupportedException or System.Security.SecurityException;

    internal static ExportFileException Unwritable(string path, Exception? inner) =>
        new(ExportFileErrorKind.Unwritable, $"Cannot write to {path}. Move FlowiseTrace to a folder you can write to.", inner);

    private static ExportFileException PathTooLong() =>
        new(ExportFileErrorKind.PathTooLong, "The export path is too long. Move FlowiseTrace to a folder with a shorter path.");

    private static IEnumerable<(string Path, int Version)> EnumerateVersions(string directory, string id)
    {
        // Matches both "{time}_{id}.json" (files saved before the agentflow part existed) and "{time}_{agentflow}_{id}.json".
        var pattern = new Regex(@"^\d{2}-\d{2}-\d{2}_(?:.+_)?" + Regex.Escape(id) + @"(?:_v(\d{1,4}))?\.json$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var result = new List<(string, int)>();
        foreach (var file in Directory.EnumerateFiles(directory, "*" + id + "*.json"))
        {
            var match = pattern.Match(Path.GetFileName(file));
            if (match.Success)
            {
                var version = match.Groups[1].Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 1;
                result.Add((file, version));
            }
        }

        result.Sort((a, b) => a.Item2.CompareTo(b.Item2));
        return result;
    }

    private static async Task<bool> HasSameContentAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length != bytes.Length)
            {
                return false;
            }

            var existing = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            return existing.AsSpan().SequenceEqual(bytes);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return false;
        }
    }

    [GeneratedRegex("-{2,}")]
    private static partial Regex CollapseDashes();

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedName();
}

/// <summary>One batch export folder. Created lazily and uniquely on the first saved execution.</summary>
public sealed class BatchFolder
{
    private readonly ExecutionFileStore _store;
    private readonly string _dateDirectory;
    private readonly string _baseName;
    private readonly int _indexWidth;
    private readonly Lock _gate = new();
    private string? _createdPath;

    internal BatchFolder(ExecutionFileStore store, string dateDirectory, string baseName, int indexWidth)
    {
        _store = store;
        _dateDirectory = dateDirectory;
        _baseName = baseName;
        _indexWidth = indexWidth;
    }

    /// <summary>The folder path, or null while nothing has been saved.</summary>
    public string? CreatedPath
    {
        get
        {
            lock (_gate)
            {
                return _createdPath;
            }
        }
    }

    internal string PlannedPath => Path.Combine(_dateDirectory, _baseName);

    public static int IndexWidth(int count) => Math.Max(3, count.ToString(CultureInfo.InvariantCulture).Length);

    public async Task<string> WriteAsync(int index, Guid executionId, byte[] bytes, CancellationToken cancellationToken)
    {
        var folder = EnsureCreated();
        var name = index.ToString(CultureInfo.InvariantCulture).PadLeft(_indexWidth, '0') + "_" + executionId.ToString("D") + ".json";
        var path = Path.Combine(folder, name);
        _store.EnsureUnderRoot(path);
        if (!await AtomicFile.TryWriteNewAsync(path, bytes, cancellationToken).ConfigureAwait(false))
        {
            throw new ExportFileException(ExportFileErrorKind.WriteFailed, $"File already exists: {path}");
        }

        return path;
    }

    private string EnsureCreated()
    {
        lock (_gate)
        {
            if (_createdPath is not null)
            {
                return _createdPath;
            }

            for (var suffix = 1; suffix < 100; suffix++)
            {
                var candidate = Path.Combine(_dateDirectory, suffix == 1 ? _baseName : $"{_baseName}-{suffix.ToString(CultureInfo.InvariantCulture)}");
                if (Directory.Exists(candidate) || File.Exists(candidate))
                {
                    continue;
                }

                ExecutionFileStore.CreateDirectory(candidate);
                _createdPath = candidate;
                return candidate;
            }

            throw new ExportFileException(ExportFileErrorKind.WriteFailed, $"Cannot create a unique batch folder in {_dateDirectory}.");
        }
    }
}

internal static class AtomicFile
{
    /// <summary>
    /// Writes to a temporary file in the same folder, flushes it to disk and moves it to <paramref name="path"/>
    /// without overwriting. Returns false when the target already exists. The temporary file never survives a failure
    /// or cancellation.
    /// </summary>
    public static async Task<bool> TryWriteNewAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        if (File.Exists(path))
        {
            return false;
        }

        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
            await using (stream.ConfigureAwait(false))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(path))
            {
                return false;
            }

            File.Move(temp, path, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(path))
        {
            return false;
        }
        catch (Exception ex) when (ExecutionFileStore.IsFileSystemError(ex))
        {
            throw new ExportFileException(
                ex is UnauthorizedAccessException ? ExportFileErrorKind.Unwritable : ExportFileErrorKind.WriteFailed,
                ex is UnauthorizedAccessException
                    ? $"Cannot write to {Path.GetDirectoryName(path)}. Move FlowiseTrace to a folder you can write to."
                    : $"Cannot save {Path.GetFileName(path)}: {ex.Message}",
                ex);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ExecutionFileStore.IsFileSystemError(ex))
        {
            // Best effort: the temporary name never matches an export file name.
        }
    }
}
