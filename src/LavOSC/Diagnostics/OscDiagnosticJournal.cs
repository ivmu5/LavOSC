using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO.Compression;
using System.Text.Json;
using Laveyana.Maui.UI.Core;

namespace Laveyana.LavOSC.Diagnostics;

/// <summary>Local persistence and ZIP export of the common library event buffer.</summary>
public sealed class OscDiagnosticJournal : IAsyncDisposable
{
    public const int Capacity = 4096;
    public const int RetainedSessions = 5;
    private readonly UiDiagnosticBuffer buffer;
    private readonly UiDiagnostics diagnostics;
    private readonly string directory, session;
    private readonly object storage = new();
    private readonly CancellationTokenSource stop = new();
    private Task? worker;
    private int disposed, fatalWritten;
    private volatile bool storageFailed;
    private bool enabled;

    public OscDiagnosticJournal(UiDiagnosticBuffer buffer, UiDiagnostics diagnostics, string directory)
    {
        this.buffer = buffer;
        this.diagnostics = diagnostics;
        this.directory = directory;
        enabled = buffer.Enabled;
        session = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture)
            + "_" + Guid.NewGuid().ToString("N");
    }

    public bool Enabled => buffer.Enabled;
    public bool StorageFailed => storageFailed;
    public long OverwrittenCount => buffer.OverwrittenCount;
    public string DirectoryPath => directory;
    private string SnapshotPath => Path.Combine(directory, session + ".events.json");
    private string CrashPath => Path.Combine(directory, session + ".crash.json");

    public void Configure(bool collect)
    {
        lock (storage)
        {
            if (enabled == collect) return;
            if (!collect && buffer.Enabled) CheckpointLocked();
            buffer.Enabled = enabled = collect;
            if (collect) Record("system", "collection.enabled");
        }
    }

    public void Start()
    {
        if (worker is not null || Volatile.Read(ref disposed) != 0) return;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        Record("system", "session.start");
        worker = Task.Run(CheckpointLoopAsync);
    }

    public void Record(string subsystem, string name, EventLevel level = EventLevel.Informational)
        => diagnostics.TryWrite("lavosc." + subsystem, name, level);

    public void Metric(string subsystem, string name, double value)
    {
        if (Enabled && double.IsFinite(value)) diagnostics.TryWriteMetric("lavosc." + subsystem, name, value);
    }

    public void Failure(string subsystem, string name, Exception? failure, bool fatal = false)
    {
        if (!Enabled || Volatile.Read(ref disposed) != 0) return;
        diagnostics.TryWrite("lavosc." + subsystem, name,
            fatal ? EventLevel.Critical : EventLevel.Error,
            new UiError("failure", failure?.GetType().Name ?? "Unknown"));
        if (failure is not null) Metric(subsystem, name + ".hresult", failure.HResult);
        if (!fatal || Interlocked.Exchange(ref fatalWritten, 1) != 0) return;
        // A terminating process might never schedule the normal checkpoint.
        // Write the small crash file independently of the export/storage lock.
        try
        {
            if (!Enabled) return;
            Directory.CreateDirectory(directory);
            string[] frames = failure is null ? [] : new StackTrace(failure, false).GetFrames()
                .Take(40).Select(frame =>
                {
                    var method = frame.GetMethod();
                    return Limit((method?.DeclaringType?.FullName ?? "") + "." + (method?.Name ?? ""));
                }).ToArray();
            AtomicWrite(CrashPath, stream => JsonSerializer.Serialize(stream, new
            {
                schema = 1, time = DateTimeOffset.UtcNow, eventName = name,
                exception = Limit(failure?.GetType().FullName ?? "Unknown"),
                hresult = failure?.HResult, frames
            }));
            if (Monitor.TryEnter(storage, TimeSpan.FromMilliseconds(100)))
            {
                try { if (Enabled) CheckpointLocked(); }
                finally { Monitor.Exit(storage); }
            }
        }
        catch (Exception ex) { storageFailed = true; Debug.WriteLine(ex.GetType().Name); }
    }

    private static string Limit(string text) => text.Length <= 256 ? text : text[..256];
    private void OnUnhandled(object sender, UnhandledExceptionEventArgs args) =>
        Failure("system", "process.unhandled", args.ExceptionObject as Exception, args.IsTerminating);
    private void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs args) =>
        Failure("system", "task.unobserved", args.Exception);

    private async Task CheckpointLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false))
                if (Enabled) Checkpoint();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    public bool Checkpoint()
    {
        try
        {
            lock (storage)
            {
                if (Enabled) CheckpointLocked();
                storageFailed = false;
                return true;
            }
        }
        catch (Exception ex) { storageFailed = true; Debug.WriteLine(ex.GetType().Name); return false; }
    }

    private void CheckpointLocked()
    {
        Directory.CreateDirectory(directory);
        AtomicWrite(SnapshotPath, stream => buffer.ExportAsync(stream).GetAwaiter().GetResult());
        TrimLocked();
    }

    private static void AtomicWrite(string path, Action<Stream> write)
    {
        var temp = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private IEnumerable<string> ReportFiles() => Directory.Exists(directory)
        ? Directory.EnumerateFiles(directory, "*.json").Where(path =>
            Path.GetFileName(path).EndsWith(".events.json", StringComparison.Ordinal) ||
            Path.GetFileName(path).EndsWith(".crash.json", StringComparison.Ordinal))
        : [];

    private void TrimLocked()
    {
        var groups = ReportFiles().GroupBy(path => Path.GetFileName(path).Split('.')[0])
            .OrderByDescending(group => group.Key, StringComparer.Ordinal).ToArray();
        foreach (var group in groups.Skip(RetainedSessions))
            foreach (var path in group) File.Delete(path);
    }

    public IReadOnlyList<UiDiagnosticSample> Recent(bool errorsOnly = false) =>
        buffer.Capture().Where(item => !errorsOnly || item.HasError ||
            item.Level is EventLevel.Error or EventLevel.Critical).Reverse().Take(100).ToArray();

    public string Export(string destinationDirectory)
    {
        lock (storage)
        {
            Directory.CreateDirectory(destinationDirectory);
            string destination = Path.Combine(destinationDirectory, "LavOSC_Diagnostics_" +
                DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmssfff") + "_" + Guid.NewGuid().ToString("N")[..8] + ".zip");
            try
            {
                using var archive = new ZipArchive(new FileStream(destination, FileMode.CreateNew), ZipArchiveMode.Create);
                foreach (string file in ReportFiles().Where(path => path != SnapshotPath))
                    archive.CreateEntryFromFile(file, "sessions/" + Path.GetFileName(file), CompressionLevel.Optimal);
                using (var current = archive.CreateEntry("sessions/" + session + ".events.json").Open())
                    buffer.ExportAsync(current).GetAwaiter().GetResult();
                using (var manifest = archive.CreateEntry("manifest.json").Open())
                    JsonSerializer.Serialize(manifest, new
                    {
                        schema = 1, exportedUtc = DateTimeOffset.UtcNow,
                        app = typeof(OscDiagnosticJournal).Assembly.GetName().Version?.ToString(),
                        library = typeof(UiDiagnosticBuffer).Assembly.GetName().Version?.ToString(),
                        runtime = Environment.Version.ToString(), os = Environment.OSVersion.Version.ToString(),
                        architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                        logicalProcessors = Environment.ProcessorCount,
                        bufferCapacity = buffer.Capacity, retainedSessions = RetainedSessions,
                        collectionEnabled = Enabled, overwritten = buffer.OverwrittenCount
                    });
                return destination;
            }
            catch { if (File.Exists(destination)) File.Delete(destination); throw; }
        }
    }

    public void Clear()
    {
        lock (storage)
        {
            buffer.Clear();
            foreach (var path in ReportFiles().ToArray()) File.Delete(path);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandled;
        TaskScheduler.UnobservedTaskException -= OnUnobserved;
        stop.Cancel();
        if (worker is not null) await worker.ConfigureAwait(false);
        Record("system", "session.end");
        if (Enabled) await Task.Run(Checkpoint).ConfigureAwait(false);
        stop.Dispose();
    }
}
