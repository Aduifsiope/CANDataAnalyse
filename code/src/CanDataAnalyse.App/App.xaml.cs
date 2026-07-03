using System.Configuration;
using System.Data;
using System.Windows;

using System.Globalization;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        var store = new LanguagePreferenceStore(AppContext.BaseDirectory);
        var language = LanguageResolver.Resolve(
            store.Load(),
            CultureInfo.CurrentUICulture);
        LocalizationRuntime.Initialize(
            new LocalizationService(Resources, language),
            store);
        base.OnStartup(e);
    }
}

