namespace CanDataAnalyse.App.Localization;

public sealed class LocalizationSubscription : IDisposable
{
    private readonly ILocalizationService? _service;
    private readonly EventHandler? _handler;

    public LocalizationSubscription(Action refresh)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        if (!LocalizationRuntime.IsInitialized)
        {
            return;
        }

        _service = LocalizationRuntime.Current;
        _handler = (_, _) => refresh();
        _service.CultureChanged += _handler;
    }

    public void Dispose()
    {
        if (_service is not null && _handler is not null)
        {
            _service.CultureChanged -= _handler;
        }
    }
}
