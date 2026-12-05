using System.Text;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Recording;

public sealed record OnlineAscRecordingOptions(
    string Path,
    long MinimumFreeBytes = 1_073_741_824,
    long? MaximumVolumeBytes = 1_073_741_824,
    TimeSpan? MaximumVolumeDuration = null,
    int SubscriptionCapacity = 65_536,
    bool EnableTimeRotation = true)
{
    public TimeSpan? EffectiveMaximumVolumeDuration => EnableTimeRotation
        ? MaximumVolumeDuration ?? TimeSpan.FromHours(1) : null;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Path) || MinimumFreeBytes < 0 || SubscriptionCapacity < 1 ||
            MaximumVolumeBytes is < 10_000_000 or > 20_000_000_000 ||
            EffectiveMaximumVolumeDuration is { } duration &&
            (duration < TimeSpan.FromMinutes(1) || duration > TimeSpan.FromHours(24)))
            throw new ArgumentException("Invalid ASC recording options.");
    }
}

public sealed record OnlineAscRecordingSnapshot(
    Guid RecordingId,
    bool IsRecording,
    bool IsComplete,
    string CurrentPath,
    int PartIndex,
    long FrameCount,
    long LastWrittenSequence,
    long RejectedFrameCount,
    long? FirstRejectedSequence,
    DateTimeOffset? LastSuccessfulFlush,
    string? Diagnostic,
    TimeSpan Duration = default,
    long CurrentFileBytes = 0,
    long CurrentMetadataBytes = 0,
    DateTimeOffset StartedAt = default,
    DateTimeOffset? StoppedAt = null,
    OnlineRecordingOwnerKind OwnerKind = OnlineRecordingOwnerKind.Manual,
    Guid? OwnerTestRunId = null,
    int PendingFrameCount = 0,
    int QueueCapacity = 0,
    int BacklogWarningThreshold = 0,
    int BacklogRecoveryThreshold = 0,
    bool IsBacklogged = false,
    int PeakPendingFrameCount = 0);

public sealed record OnlineAscFileCheckpoint(string FilePath, long ByteLength);

public sealed record OnlineAscRecordingCheckpoint(Guid RecordingId, long LastWrittenSequence,
    bool IsComplete, IReadOnlyList<OnlineAscFileCheckpoint> Files, DateTimeOffset FlushedAt);

public sealed class OnlineAscRecorder : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly OnlineAscV1Header _firstHeader;
    private readonly OnlineAscRecordingOptions _options;
    private readonly Func<OnlineCanSessionSnapshot> _sessionSnapshot;
    private readonly long _initialKnownDrops;
    private readonly long _initialIntegrityAlertVersion;
    private readonly OnlineCanFrameSubscription _subscription;
    private readonly Task _worker;
    private readonly CancellationTokenSource _backlogCancellation = new();
    private readonly Task _backlogMonitor;
    private bool _isBacklogged;
    private int _peakPendingFrameCount;
    private int BacklogWarningThreshold => (int)Math.Ceiling(_options.SubscriptionCapacity * 0.75);
    private int BacklogRecoveryThreshold => _options.SubscriptionCapacity / 2;
    private readonly Action<CanSessionDiagnostic>? _reportDiagnostic;
    private readonly System.Diagnostics.Stopwatch _duration = new();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private DateTimeOffset? _stoppedAt;
    private long _currentFileBytes;
    private long _currentMetadataBytes;
    private bool _diagnosticReported;
    private FileStream? _stream;
    private StreamWriter? _writer;
    private FileStream? _metadataStream;
    private StreamWriter? _metadataWriter;
    private string _currentPath = string.Empty;
    private int _partIndex;
    private long _volumeFrameCount;
    private long _volumeLastSequence;
    private long _totalFrameCount;
    private long _lastWrittenSequence;
    private bool _isRecording = true;
    private bool _isComplete = true;
    private string? _diagnostic;
    private DateTimeOffset? _lastSuccessfulFlush;
    private DateTimeOffset _volumeStarted;
    private OnlineAscStandardTimeline _standardTimeline;
    private int _stopRequested;
    private readonly List<OnlineAscFileCheckpoint> _closedFiles = [];
    private OnlineAscRecordingCheckpoint? _checkpoint;

    private OnlineAscRecorder(
        IOnlineCanFrameSource source,
        OnlineAscV1Header header,
        OnlineAscRecordingOptions options,
        Func<OnlineCanSessionSnapshot> sessionSnapshot,
        Action<CanSessionDiagnostic>? reportDiagnostic)
    {
        _firstHeader = header;
        _standardTimeline = new OnlineAscStandardTimeline(header.TimestampCapability);
        _options = options;
        _sessionSnapshot = sessionSnapshot;
        _reportDiagnostic = reportDiagnostic;
        var initialSession = sessionSnapshot();
        _initialKnownDrops = CountKnownDrops(initialSession);
        _initialIntegrityAlertVersion = initialSession.IntegrityAlertVersion;
        try
        {
            OpenVolume(1);
            _subscription = source.Subscribe(
                $"asc-recorder-{header.RecordingId:N}", options.SubscriptionCapacity,
                OnlineFrameDeliveryClass.Complete);
        }
        catch
        {
            _writer?.Dispose();
            _stream?.Dispose();
            _metadataWriter?.Dispose();
            _metadataStream?.Dispose();
            throw;
        }

        _duration.Start();
        _backlogMonitor = Task.Run(MonitorBacklogAsync);
        _worker = Task.Run(WriteLoopAsync);
    }

    public static Task<OnlineAscRecorder> StartAsync(
        IOnlineCanFrameSource source,
        OnlineAscV1Header header,
        OnlineAscRecordingOptions options,
        Func<OnlineCanSessionSnapshot> sessionSnapshot,
        Action<CanSessionDiagnostic>? reportDiagnostic = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(sessionSnapshot);
        options.Validate();
        return Task.Run(() => new OnlineAscRecorder(source, header, options, sessionSnapshot, reportDiagnostic));
    }

    public OnlineAscRecordingSnapshot GetSnapshot()
    {
        RefreshIntegrity();
        lock (_gate)
        {
            return new OnlineAscRecordingSnapshot(
                _firstHeader.RecordingId, _isRecording, _isComplete,
                _currentPath, _partIndex, _totalFrameCount,
                _lastWrittenSequence, _subscription.RejectedCount,
                _subscription.FirstRejectedSequence, _lastSuccessfulFlush, _diagnostic,
                _duration.Elapsed, _currentFileBytes, _currentMetadataBytes, _startedAt, _stoppedAt,
                _firstHeader.OwnerKind, _firstHeader.OwnerTestRunId,
                _subscription.Reader.Count, _options.SubscriptionCapacity,
                BacklogWarningThreshold, BacklogRecoveryThreshold,
                _isBacklogged, _peakPendingFrameCount);
        }
    }

    public async Task<OnlineAscRecordingSnapshot> StopAsync()
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) == 0)
            _subscription.Dispose();
        try { await _worker.ConfigureAwait(false); }
        finally
        {
            await _backlogMonitor.ConfigureAwait(false);
            _backlogCancellation.Dispose();
        }
        return GetSnapshot();
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    public async Task<OnlineAscRecordingCheckpoint> CreateCheckpointAsync(
        long throughSequence, CancellationToken cancellationToken = default)
    {
        if (throughSequence < 0) throw new ArgumentOutOfRangeException(nameof(throughSequence));
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RefreshIntegrity();
            lock (_gate)
            {
                if (_checkpoint is { } checkpoint &&
                    (checkpoint.LastWrittenSequence >= throughSequence || !_isRecording))
                    return checkpoint with { IsComplete = _isComplete };
                if (!_isRecording)
                    throw new IOException("RECORDING_CHECKPOINT_UNAVAILABLE");
            }
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task MonitorBacklogAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(_backlogCancellation.Token).ConfigureAwait(false))
                ObserveBacklog();
        }
        catch (OperationCanceledException) when (_backlogCancellation.IsCancellationRequested) { }
    }

    private void ObserveBacklog()
    {
        CanSessionDiagnostic? diagnostic = null;
        lock (_gate)
        {
            if (!_isRecording) return;
            var pending = _subscription.Reader.Count;
            _peakPendingFrameCount = Math.Max(_peakPendingFrameCount, pending);
            var backlogged = _isBacklogged
                ? pending > BacklogRecoveryThreshold
                : pending >= BacklogWarningThreshold;
            if (backlogged == _isBacklogged) return;
            _isBacklogged = backlogged;
            diagnostic = new CanSessionDiagnostic(backlogged
                ? CanSessionDiagnosticCode.RecordingBacklog
                : CanSessionDiagnosticCode.RecordingBacklogRecovered,
                $"Recording write queue {(backlogged ? "backlogged" : "recovered")}: {pending}/{_options.SubscriptionCapacity} pending frames.",
                DateTimeOffset.Now, _firstHeader.RecordingId, _lastSuccessfulFlush);
        }
        _reportDiagnostic?.Invoke(diagnostic);
    }

    private async Task WriteLoopAsync()
    {
        var nextFlush = DateTimeOffset.UtcNow.AddSeconds(1);
        try
        {
            while (true)
            {
                if (!RefreshIntegrity()) return;
                while (_subscription.Reader.TryRead(out var frame))
                {
                    if ((_subscription.RejectedCount > 0 || _totalFrameCount % 256 == 0) &&
                        !RefreshIntegrity()) return;
                    if (frame.SessionId != _firstHeader.SessionId ||
                        _lastWrittenSequence > 0 && frame.SessionSequence != _lastWrittenSequence + 1)
                    {
                        MarkIncomplete("ASC recording has a missing or foreign session sequence.");
                        return;
                    }

                    OnlineAscV1Codec.WriteFrameMetadata(_metadataWriter!, CurrentHeader(), frame);
                    OnlineAscStandardCodec.WriteFrame(_writer!, frame, _standardTimeline);
                    lock (_gate)
                    {
                        _volumeFrameCount++;
                        _volumeLastSequence = frame.SessionSequence;
                        _totalFrameCount++;
                        _lastWrittenSequence = frame.SessionSequence;
                    }

                    if (DateTimeOffset.UtcNow >= nextFlush || _totalFrameCount % 256 == 0)
                    {
                        await FlushAsync().ConfigureAwait(false);
                        nextFlush = DateTimeOffset.UtcNow.AddSeconds(1);
                        if (ShouldRotate())
                            RotateVolume();
                    }
                }

                if (_subscription.Reader.Completion.IsCompleted) break;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                try
                {
                    if (!await _subscription.Reader.WaitToReadAsync(timeout.Token).ConfigureAwait(false))
                        break;
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    await FlushAsync().ConfigureAwait(false);
                    nextFlush = DateTimeOffset.UtcNow.AddSeconds(1);
                }
            }

            await _subscription.Reader.Completion.ConfigureAwait(false);
            ObserveBacklog();
        }
        catch (Exception exception)
        {
            MarkIncomplete($"ASC recording failed: {exception.Message}");
        }
        finally
        {
            if (_subscription.RejectedCount > 0)
                MarkIncomplete($"Recorder subscription rejected {_subscription.RejectedCount} frame(s), starting at sequence {_subscription.FirstRejectedSequence}.");
            try
            {
                var finalSession = _sessionSnapshot();
                if (CountKnownDrops(finalSession) > _initialKnownDrops)
                    MarkIncomplete("The device or session reported dropped receive frames during recording.");
                if (finalSession.IntegrityAlertVersion > _initialIntegrityAlertVersion)
                    MarkIncomplete(finalSession.LatestIntegrityAlert?.DiagnosticMessage ??
                        "The session reported an integrity discontinuity during recording.");
                CloseVolume();
            }
            catch (Exception exception)
            {
                MarkIncomplete($"ASC recording could not close cleanly: {exception.Message}");
            }
            finally
            {
                try
                {
                    _writer?.Dispose();
                    _stream?.Dispose();
                    _metadataWriter?.Dispose();
                    _metadataStream?.Dispose();
                }
                finally
                {
                    _subscription.Dispose();
                    lock (_gate)
                    {
                        _duration.Stop();
                        _stoppedAt = DateTimeOffset.Now;
                        _isRecording = false;
                    }
                    _backlogCancellation.Cancel();
                }
            }
        }
    }

    private OnlineAscV1Header CurrentHeader() => _firstHeader with { PartIndex = _partIndex };

    private void OpenVolume(int index)
    {
        var next = CreateVolume(index);
        AdoptVolume(next, index);
    }

    private void RotateVolume()
    {
        var index = _partIndex + 1;
        var next = CreateVolume(index);
        try
        {
            CloseVolume(continues: true);
            AdoptVolume(next, index);
        }
        catch
        {
            next.Writer.Dispose();
            next.Stream.Dispose();
            next.MetadataWriter.Dispose();
            next.MetadataStream.Dispose();
            File.Delete(next.Path);
            File.Delete(OnlineAscStandardCodec.MetadataPath(next.Path));
            throw;
        }
    }

    private (FileStream Stream, StreamWriter Writer, FileStream MetadataStream,
        StreamWriter MetadataWriter, string Path) CreateVolume(int index)
    {
        EnsureFreeSpace();
        var fullPath = System.IO.Path.GetFullPath(_options.Path);
        var directory = System.IO.Path.GetDirectoryName(fullPath)!;
        var name = System.IO.Path.GetFileNameWithoutExtension(fullPath);
        var path = System.IO.Path.Combine(directory, $"{name}.part{index:D4}.asc");
        var metadataPath = OnlineAscStandardCodec.MetadataPath(path);
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        FileStream? metadataStream = null;
        StreamWriter? writer = null;
        StreamWriter? metadataWriter = null;
        try
        {
            metadataStream = new FileStream(metadataPath,
                FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            writer = new StreamWriter(stream, new UTF8Encoding(false), 64 * 1024, leaveOpen: true);
            metadataWriter = new StreamWriter(metadataStream, new UTF8Encoding(false),
                64 * 1024, leaveOpen: true);
            OnlineAscStandardCodec.WriteHeader(writer, DateTimeOffset.Now);
            OnlineAscV1Codec.WriteHeader(metadataWriter,
                _firstHeader with { PartIndex = index });
            return (stream, writer, metadataStream, metadataWriter, path);
        }
        catch
        {
            metadataWriter?.Dispose();
            writer?.Dispose();
            metadataStream?.Dispose();
            stream.Dispose();
            File.Delete(path);
            if (metadataStream is not null) File.Delete(metadataPath);
            throw;
        }
    }

    private void AdoptVolume((FileStream Stream, StreamWriter Writer, FileStream MetadataStream,
        StreamWriter MetadataWriter, string Path) volume, int index)
    {
        _stream = volume.Stream;
        _writer = volume.Writer;
        _metadataStream = volume.MetadataStream;
        _metadataWriter = volume.MetadataWriter;
        lock (_gate)
        {
            _partIndex = index;
            _currentPath = volume.Path;
            _volumeFrameCount = 0;
            _volumeLastSequence = 0;
            _volumeStarted = DateTimeOffset.UtcNow;
            _currentFileBytes = volume.Stream.Length;
            _currentMetadataBytes = volume.MetadataStream.Length;
            _standardTimeline = new OnlineAscStandardTimeline(_firstHeader.TimestampCapability);
        }
    }

    private async Task FlushAsync()
    {
        EnsureFreeSpace();
        await _writer!.FlushAsync().ConfigureAwait(false);
        await _metadataWriter!.FlushAsync().ConfigureAwait(false);
        _stream!.Flush(flushToDisk: true);
        _metadataStream!.Flush(flushToDisk: true);
        UpdateFileSizes();
        PublishCheckpoint(closed: false);
    }

    private bool ShouldRotate() =>
        _options.MaximumVolumeBytes is { } size &&
        _stream!.Length + _metadataStream!.Length >= size ||
        _options.EffectiveMaximumVolumeDuration is { } duration &&
        DateTimeOffset.UtcNow - _volumeStarted >= duration;

    private void CloseVolume(bool continues = false)
    {
        if (_writer is null) return;
        RefreshIntegrity();
        OnlineAscStandardCodec.WriteEnd(_writer);
        OnlineAscV1Codec.WriteEnd(_metadataWriter!,
            new OnlineAscV1End(_volumeFrameCount, _volumeLastSequence,
                _isComplete, _isComplete ? null : _diagnostic, continues));
        _writer.Flush();
        _metadataWriter!.Flush();
        _stream!.Flush(flushToDisk: true);
        _metadataStream!.Flush(flushToDisk: true);
        UpdateFileSizes();
        PublishCheckpoint(closed: true);
        _writer.Dispose();
        _metadataWriter.Dispose();
        _stream.Dispose();
        _metadataStream.Dispose();
        _writer = null;
        _stream = null;
        _metadataWriter = null;
        _metadataStream = null;
    }

    private void PublishCheckpoint(bool closed)
    {
        var current = new[]
        {
            new OnlineAscFileCheckpoint(_currentPath, _stream!.Length),
            new OnlineAscFileCheckpoint(OnlineAscStandardCodec.MetadataPath(_currentPath), _metadataStream!.Length)
        };
        // Only the recording worker updates durable offsets, after both files have reached disk.
        lock (_gate)
        {
            _lastSuccessfulFlush = DateTimeOffset.UtcNow;
            var files = Array.AsReadOnly(_closedFiles.Concat(current).ToArray());
            _checkpoint = new(_firstHeader.RecordingId, _lastWrittenSequence, _isComplete,
                files, _lastSuccessfulFlush.Value);
            if (closed) _closedFiles.AddRange(current);
        }
    }

    private void EnsureFreeSpace()
    {
        if (_options.MinimumFreeBytes == 0) return;
        var root = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(_options.Path));
        if (root is null || new DriveInfo(root).AvailableFreeSpace < _options.MinimumFreeBytes)
            throw new IOException("The ASC recording drive has insufficient free space.");
    }

    private void MarkIncomplete(string diagnostic)
    {
        CanSessionDiagnostic? notification = null;
        lock (_gate)
        {
            _isComplete = false;
            _diagnostic ??= diagnostic;
            if (!_diagnosticReported)
            {
                _diagnosticReported = true;
                notification = new CanSessionDiagnostic(CanSessionDiagnosticCode.RecordingFailed,
                    _diagnostic, DateTimeOffset.Now, _firstHeader.RecordingId,
                    _lastSuccessfulFlush, "Unknown; recording is incomplete.");
            }
        }
        if (notification is not null) _reportDiagnostic?.Invoke(notification);
    }

    private void UpdateFileSizes()
    {
        // Only the recording worker queries streams; UI snapshots perform no file I/O.
        var ascBytes = _stream!.Length;
        var metadataBytes = _metadataStream!.Length;
        lock (_gate) { _currentFileBytes = ascBytes; _currentMetadataBytes = metadataBytes; }
    }

    private bool RefreshIntegrity()
    {
        lock (_gate) if (!_isRecording) return false;
        var session = _sessionSnapshot();
        var rejected = _subscription.RejectedCount;
        var knownDrops = CountKnownDrops(session);

        // Integrity loss changes the result, but queued frames are still valid evidence and
        // must be drained before the recorder closes.
        if (session.IntegrityAlertVersion > _initialIntegrityAlertVersion)
            MarkIncomplete(session.LatestIntegrityAlert?.DiagnosticMessage ??
                "The session reported an integrity discontinuity during recording.");
        else if (knownDrops > _initialKnownDrops)
            MarkIncomplete("The device or session reported dropped receive frames during recording.");
        else if (rejected > 0)
            MarkIncomplete($"Recorder subscription rejected {rejected} frame(s), starting at sequence {_subscription.FirstRejectedSequence}.");

        lock (_gate) return _isRecording;
    }

    private static long CountKnownDrops(OnlineCanSessionSnapshot snapshot) =>
        snapshot.Channels.Sum(channel =>
            channel.KnownDeviceDrops + channel.KnownDeviceOverflows +
            channel.ApplicationQueueOverflows);
}
