using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace CanDataAnalyse.App.Controls;

public sealed class LucideGeometryConverter : IValueConverter
{
    private static readonly Lazy<IReadOnlyDictionary<string, Geometry>> Icons = new(LoadIcons);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string name && Icons.Value.TryGetValue(name, out var geometry) ? geometry : Geometry.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;

    private static IReadOnlyDictionary<string, Geometry> LoadIcons()
    {
        var resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/CanDataAnalyse.App;component/Resources/LucideIcons.xaml", UriKind.Relative));
        var icons = new Dictionary<string, Geometry>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in resources)
        {
            if (entry.Key is not string name || entry.Value is not Geometry geometry) continue;
            if (geometry.CanFreeze) geometry.Freeze();
            icons.Add(name, geometry);
        }
        return icons;
    }
}
