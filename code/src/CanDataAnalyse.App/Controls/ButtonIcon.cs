using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace CanDataAnalyse.App.Controls;

public static class ButtonIcon
{
    public const string Refresh = "RefreshCw";
    public const string Connect = "Plug";
    public const string Disconnect = "Unplug";
    public const string Info = "Info";
    public const string Settings = "Settings2";
    public const string Record = "CircleDot";
    public const string Stop = "Square";
    public const string Folder = "FolderOpen";
    public const string Help = "CircleHelp";
    public const string Delete = "Trash2";
    public const string Send = "SendHorizontal";
    public const string Play = "Play";
    public const string ChevronRight = "ChevronRight";
    public const string ChevronLeft = "ChevronLeft";
    public const string OpenFile = "FileInput";
    public const string Document = "FileCode2";
    public const string Chart = "ChartNoAxesCombined";
    public const string Picture = "ImageDown";
    public const string Table = "TableProperties";
    public const string Edit = "Pencil";
    public const string Language = "Languages";
    public const string FitPage = "Maximize2";
    public const string Align = "AlignHorizontalDistributeCenter";
    public const string Apply = "Check";
    public const string ClearSelection = "ListX";
    public const string Pause = "Pause";
    public const string Save = "Save";
    public const string SaveAs = "FileOutput";
    public const string Copy = "Copy";
    public const string Add = "Plus";
    public const string MoveUp = "ArrowUp";
    public const string MoveDown = "ArrowDown";
    public const string Cancel = "X";
    public const string ProtocolTest = "ClipboardCheck";
    public const string ExportExcel = "FileSpreadsheet";
    public const string FitX = "MoveHorizontal";
    public const string FitY = "MoveVertical";
    public const string LiveChart = "Activity";
    public const string FollowLatest = "LocateFixed";
    public const string Validate = "FileCheck2";
    public const string Change = "Replace";
    public const string Details = "ListChecks";
    public const string StopAll = "CircleStop";
    public const string PeriodicSend = "Repeat2";
    public const string NewDocument = "FilePlus2";
    public const string History = "History";
    public const string Recovery = "FileClock";
    public const string OpenResults = "FolderSearch";
    public const string ClearSearch = "CircleX";
    public const string Download = "Download";
    public const string Search = "FileSearch";
    public const string Filter = "Filter";
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached(
        "Glyph", typeof(string), typeof(ButtonIcon), new PropertyMetadata(string.Empty, GlyphChanged));
    public static string GetGlyph(DependencyObject element) => (string)element.GetValue(GlyphProperty);
    public static void SetGlyph(DependencyObject element, string value) => element.SetValue(GlyphProperty, value);
    private static void GlyphChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is Button { ToolTip: null } button)
            BindingOperations.SetBinding(button, FrameworkElement.ToolTipProperty,
                new Binding(nameof(Button.Content)) { Source = button });
    }
}
