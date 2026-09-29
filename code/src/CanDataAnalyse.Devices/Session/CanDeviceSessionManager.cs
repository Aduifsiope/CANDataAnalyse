using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Session;

public sealed class CanDeviceSessionManager : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ICanDeviceProvider> _providers;
    private readonly IHostClock _clock;
    private readonly OnlineCanSessionOptions _options;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private IReadOnlyList<CanDeviceError> _lastEnumerationErrors = Array.Empty<CanDeviceError>();
    private OnlineCanSession? _activeSession;
    private bool _opening;
    private Task _openingCompletion = Task.CompletedTask;
    private bool _disposed;

    public CanDeviceSessionManager(
        IEnumerable<ICanDeviceProvider> providers,
        IHostClock clock,
        OnlineCanSessionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToDictionary(
            provider => provider.Adapter.AdapterType,
            StringComparer.Ordinal);
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _options = options ?? new OnlineCanSessionOptions();
        _ = _options.ValidatedIngressBatchCapacity;
    }

    public OnlineCanSession? ActiveSession
    {
        get
        {
            lock (_gate)
            {
                return _activeSession;
            }
        }
    }

    public IReadOnlyList<CanDeviceError> LastEnumerationErrors
    {
        get
        {
            lock (_gate)
            {
                return _lastEnumerationErrors;
            }
        }
    }

    public async ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var result = new List<CanDeviceDescriptor>();
        var errors = new List<CanDeviceError>();
        foreach (var provider in _providers.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                result.AddRange(await provider.EnumerateAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (CanDeviceOperationException exception)
            {
                errors.Add(exception.Error);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                errors.Add(new CanDeviceError(
                    CanDeviceErrorCode.InternalError,
                    $"{provider.Adapter.AdapterType.ToUpperInvariant()}_ENUMERATION_FAILED",
                    exception.Message,
                    true));
            }
        }

        lock (_gate)
        {
            _lastEnumerationErrors = errors.ToArray();
        }

        return result;
    }

    public async ValueTask<CanSessionOpenResult> OpenAsync(
        CanDeviceDescriptor device,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ThrowIfDisposed();

        if (!_providers.TryGetValue(device.AdapterType, out var provider))
        {
            return CanSessionOpenResult.Failure(new CanDeviceError(
                CanDeviceErrorCode.DeviceNotFound,
                string.Empty,
                "No provider is registered for the selected adapter type.",
                false));
        }

        TaskCompletionSource openingCompletion;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_activeSession is not null || _opening)
            {
                return CanSessionOpenResult.Failure(new CanDeviceError(
                    CanDeviceErrorCode.DeviceBusy,
                    string.Empty,
                    "Another CAN device session is already active.",
                    true));
            }

            _opening = true;
            openingCompletion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _openingCompletion = openingCompletion.Task;
        }

        ICanDeviceConnection? connection = null;
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetimeCancellation.Token);
        try
        {
            connection = await provider.OpenAsync(device, linkedCancellation.Token)
                .ConfigureAwait(false);
            var session = new OnlineCanSession(
                connection,
                _clock,
                _options,
                OnSessionClosed);

            var accepted = false;
            lock (_gate)
            {
                if (!_disposed && _activeSession is null)
                {
                    _activeSession = session;
                    accepted = true;
                }

            }

            if (!accepted)
            {
                await session.DisposeAsync().ConfigureAwait(false);
                return CanSessionOpenResult.Failure(new CanDeviceError(
                    CanDeviceErrorCode.DeviceNotOpen,
                    string.Empty,
                    "The session manager was disposed while the device was opening.",
                    false));
            }

            return CanSessionOpenResult.Success(session);
        }
        catch (OperationCanceledException)
        {
            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }

            return CanSessionOpenResult.Failure(new CanDeviceError(
                CanDeviceErrorCode.Canceled,
                string.Empty,
                "Opening the CAN device was canceled.",
                true));
        }
        catch (CanDeviceOperationException exception)
        {
            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }

            return CanSessionOpenResult.Failure(exception.Error);
        }
        catch (Exception exception)
        {
            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }

            return CanSessionOpenResult.Failure(new CanDeviceError(
                CanDeviceErrorCode.InternalError,
                exception.GetType().Name,
                exception.Message,
                false));
        }
        finally
        {
            lock (_gate)
            {
                _opening = false;
            }

            openingCompletion.TrySetResult();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task openingCompletion;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            openingCompletion = _openingCompletion;
        }

        _lifetimeCancellation.Cancel();
        await openingCompletion.ConfigureAwait(false);

        OnlineCanSession? session;
        lock (_gate)
        {
            session = _activeSession;
        }

        if (session is not null)
        {
            await session.CloseAsync().ConfigureAwait(false);
        }
    }

    private void OnSessionClosed(OnlineCanSession session)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_activeSession, session))
            {
                _activeSession = null;
            }
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
