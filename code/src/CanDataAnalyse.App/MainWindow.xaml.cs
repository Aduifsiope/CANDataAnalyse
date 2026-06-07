using System.Windows;
using CanDataAnalyse.App.CsvTemplates;

namespace CanDataAnalyse.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void CsvTemplate_Click(object sender, RoutedEventArgs e)
    {
        var editor = new CsvTemplateEditorWindow
        {
            Owner = this
        };
        editor.ShowDialog();
    }
}
