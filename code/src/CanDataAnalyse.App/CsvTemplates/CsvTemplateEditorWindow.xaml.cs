using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.Core.CsvTemplates;
using Microsoft.Win32;

namespace CanDataAnalyse.App.CsvTemplates;

public partial class CsvTemplateEditorWindow : Window
{
    private readonly CsvTemplateLibrary _templateLibrary;
    private readonly CsvPreviewParser _previewParser = new();
    private readonly ObservableCollection<CsvPreviewRowViewModel> _previewRows = new();
    private readonly ObservableCollection<CsvPreviewFailure> _failures = new();
    private string? _currentTemplatePath;
    private string? _csvPath;
    private TextBox[] _dataColumnTextBoxes = Array.Empty<TextBox>();

    public CsvTemplateEditorWindow(CsvTemplateLibrary? templateLibrary = null)
    {
        InitializeComponent();
        _templateLibrary = templateLibrary ?? new CsvTemplateLibrary();
        EncodingComboBox.ItemsSource = Choices(
            ("UTF-8", CsvFileEncoding.Utf8),
            ("GBK", CsvFileEncoding.Gbk));
        EncodingComboBox.DisplayMemberPath = nameof(Choice<CsvFileEncoding>.Label);
        EncodingComboBox.SelectedValuePath = nameof(Choice<CsvFileEncoding>.Value);
        TimestampFormatComboBox.ItemsSource = Choices(
            ("时分秒（忽略末段）", CsvTimestampFormat.TimeOfDayIgnoreTrailingSegment),
            ("相对时间数值", CsvTimestampFormat.RelativeNumber),
            ("日期时间字符串", CsvTimestampFormat.DateTimeText),
            ("仅时间字符串", CsvTimestampFormat.TimeOfDayText),
            ("Unix 时间戳", CsvTimestampFormat.UnixTimestamp));
        TimeUnitComboBox.ItemsSource = Choices(
            ("秒", CsvTimeUnit.Seconds),
            ("毫秒", CsvTimeUnit.Milliseconds),
            ("微秒", CsvTimeUnit.Microseconds));
        CanIdFormatComboBox.ItemsSource = Choices(
            ("十六进制", CsvCanIdFormat.Hexadecimal),
            ("十进制", CsvCanIdFormat.Decimal));
        DataFormatComboBox.ItemsSource = Choices(
            ("单列 Data", CsvDataFormat.SingleColumnHexBytes),
            ("多列 Data0...Data7", CsvDataFormat.MultipleColumnsHexBytes));
        _dataColumnTextBoxes =
        [
            Data0ColumnTextBox,
            Data1ColumnTextBox,
            Data2ColumnTextBox,
            Data3ColumnTextBox,
            Data4ColumnTextBox,
            Data5ColumnTextBox,
            Data6ColumnTextBox,
            Data7ColumnTextBox
        ];
        PreviewLimitComboBox.ItemsSource = new[] { 100, 1000, 5000 };
        PreviewLimitComboBox.SelectedItem = 100;
        PreviewDataGrid.ItemsSource = _previewRows;
        FailureDataGrid.ItemsSource = _failures;
        LoadTemplate(CsvTemplate.CreateCurrentSampleTemplate(), null);
        StatusText.Text = "已加载当前 CSV 内置模板。";
    }

    public string? LastSavedTemplatePath { get; private set; }

    private void NewTemplate_Click(object sender, RoutedEventArgs e)
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Name = "新建 CSV 模板",
            Encoding = CsvFileEncoding.Utf8
        };
        LoadTemplate(template, null);
        ClearPreview();
        StatusText.Text = "已新建模板。";
    }

    private void CopyBuiltInTemplate_Click(object sender, RoutedEventArgs e)
    {
        LoadTemplate(CsvTemplate.CreateCurrentSampleTemplate(), null);
        ClearPreview();
        StatusText.Text = "已复制当前 CSV 内置模板，请另存为自定义模板。";
    }

    private void OpenTemplate_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new CsvTemplateSelectionWindow(_templateLibrary)
        {
            Owner = this
        };
        if (dialog.ShowDialog() != true ||
            dialog.SelectedTemplate is null ||
            dialog.SelectedTemplatePath is null)
        {
            return;
        }

        LoadTemplate(dialog.SelectedTemplate, dialog.SelectedTemplatePath);
        ClearPreview();
        StatusText.Text = $"已打开模板：{dialog.SelectedTemplatePath}";
    }

    private void SaveTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTemplatePath is null)
        {
            SaveAsTemplate_Click(sender, e);
            return;
        }

        SaveTemplate(Path.GetFileName(_currentTemplatePath));
    }

    private void SaveAsTemplate_Click(object sender, RoutedEventArgs e)
    {
        CsvTemplate template;
        try
        {
            template = CreateTemplateFromEditor();
        }
        catch (Exception exception)
        {
            ShowBlockingError("模板配置无效", exception);
            return;
        }

        var dialog = new CsvTemplateFileNameWindow(SanitizeFileName(template.Name))
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true)
        {
            SaveTemplate(dialog.FileName);
        }
    }

    private void SelectCsv_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _csvPath = dialog.FileName;
        CsvPathText.Text = dialog.FileName;
        ClearPreview();
        StatusText.Text = "已选择 CSV，点击“测试解析”开始预览。";
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_csvPath))
        {
            MessageBox.Show(this, "请先选择 CSV 文件。", "缺少 CSV", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var template = CreateTemplateFromEditor();
            var limit = (int)(PreviewLimitComboBox.SelectedItem ?? 100);
            var result = _previewParser.ParseFile(_csvPath, template, limit);

            _previewRows.Clear();
            foreach (var row in result.Rows)
            {
                _previewRows.Add(new CsvPreviewRowViewModel(row));
            }

            _failures.Clear();
            foreach (var failure in result.Failures)
            {
                _failures.Add(failure);
            }

            SuccessCountText.Text = $"成功 {result.SuccessCount} 行";
            FailureCountText.Text = $"失败 {result.FailureCount} 行";
            StatusText.Text = $"预览完成，共处理 {result.AttemptedRowCount} 行。";
        }
        catch (Exception exception)
        {
            ClearPreview();
            ShowBlockingError("CSV 预览失败", exception);
        }
    }

    private void SaveTemplate(string fileName)
    {
        try
        {
            var filePath = _templateLibrary.Save(
                fileName,
                CreateTemplateFromEditor());
            _currentTemplatePath = filePath;
            LastSavedTemplatePath = filePath;
            StatusText.Text = $"模板已保存：{filePath}";
        }
        catch (Exception exception)
        {
            ShowBlockingError("保存模板失败", exception);
        }
    }

    private CsvTemplate CreateTemplateFromEditor()
    {
        var template = new CsvTemplate(
            TemplateNameTextBox.Text,
            SelectedValue(EncodingComboBox, CsvFileEncoding.Utf8),
            DelimiterTextBox.Text,
            ParseRequiredInt(HeaderRowsTextBox.Text, "表头行数", allowZero: true),
            new CsvColumnMappings(
                Timestamp: ParseRequiredInt(TimestampColumnTextBox.Text, "时间戳列"),
                CanId: ParseRequiredInt(CanIdColumnTextBox.Text, "CAN ID 列"),
                Dlc: ParseRequiredInt(DlcColumnTextBox.Text, "DLC 列"),
                Data: ParseOptionalInt(DataColumnTextBox.Text, "Data 列"),
                DataColumns: ParseDataColumns(),
                Channel: ParseOptionalInt(ChannelColumnTextBox.Text, "通道列"),
                Direction: ParseOptionalInt(DirectionColumnTextBox.Text, "传输方向列"),
                FrameFormat: ParseOptionalInt(FrameFormatColumnTextBox.Text, "帧格式列"),
                FrameKind: ParseOptionalInt(FrameKindColumnTextBox.Text, "帧类型列")),
            SelectedValue(TimestampFormatComboBox, CsvTimestampFormat.TimeOfDayIgnoreTrailingSegment),
            SelectedValue(CanIdFormatComboBox, CsvCanIdFormat.Hexadecimal),
            CsvDlcFormat.DecimalOrHexadecimal,
            SelectedValue(DataFormatComboBox, CsvDataFormat.SingleColumnHexBytes),
            SelectedValue(TimeUnitComboBox, CsvTimeUnit.Seconds),
            string.IsNullOrWhiteSpace(TimestampPatternTextBox.Text) ? null : TimestampPatternTextBox.Text.Trim());
        template.Validate();
        return template;
    }

    private void LoadTemplate(CsvTemplate template, string? filePath)
    {
        TemplateNameTextBox.Text = template.Name;
        EncodingComboBox.SelectedValue = template.Encoding;
        DelimiterTextBox.Text = template.Delimiter;
        HeaderRowsTextBox.Text = template.HeaderRowCount.ToString();
        ChannelColumnTextBox.Text = FormatOptional(template.Columns.Channel);
        DirectionColumnTextBox.Text = FormatOptional(template.Columns.Direction);
        TimestampColumnTextBox.Text = template.Columns.Timestamp.ToString();
        CanIdColumnTextBox.Text = template.Columns.CanId.ToString();
        FrameFormatColumnTextBox.Text = FormatOptional(template.Columns.FrameFormat);
        FrameKindColumnTextBox.Text = FormatOptional(template.Columns.FrameKind);
        DlcColumnTextBox.Text = template.Columns.Dlc.ToString();
        DataColumnTextBox.Text = FormatOptional(template.Columns.Data);
        var dataColumns = template.Columns.DataColumns?.ToArray() ?? Array.Empty<int>();
        for (var index = 0; index < _dataColumnTextBoxes.Length; index++)
        {
            _dataColumnTextBoxes[index].Text = index < dataColumns.Length
                ? dataColumns[index].ToString()
                : string.Empty;
        }
        TimestampFormatComboBox.SelectedValue = template.TimestampFormat;
        TimeUnitComboBox.SelectedValue = template.TimeUnit;
        TimestampPatternTextBox.Text = template.TimestampPattern ?? string.Empty;
        CanIdFormatComboBox.SelectedValue = template.CanIdFormat;
        DataFormatComboBox.SelectedValue = template.DataFormat;
        UpdateDataColumnInputState();
        _currentTemplatePath = filePath;
    }

    private void ClearPreview()
    {
        _previewRows.Clear();
        _failures.Clear();
        SuccessCountText.Text = "成功 0 行";
        FailureCountText.Text = "失败 0 行";
    }

    private static int ParseRequiredInt(string text, string fieldName, bool allowZero = false)
    {
        if (!int.TryParse(text, out var value) || value < (allowZero ? 0 : 1))
        {
            throw new CsvTemplateValidationException($"{fieldName}必须是{(allowZero ? "非负" : "大于 0 的")}整数。");
        }

        return value;
    }

    private static int? ParseOptionalInt(string text, string fieldName) =>
        string.IsNullOrWhiteSpace(text) ? null : ParseRequiredInt(text, fieldName);

    private int[] ParseDataColumns()
    {
        var values = _dataColumnTextBoxes
            .Select((textBox, index) => ParseOptionalInt(textBox.Text, $"Data{index} 列"))
            .ToArray();
        var firstGap = Array.FindIndex(values, value => value is null);
        if (firstGap >= 0 && values.Skip(firstGap + 1).Any(value => value is not null))
        {
            throw new CsvTemplateValidationException($"多列 Data 映射必须从 Data0 开始连续填写，Data{firstGap} 不能为空。");
        }

        return values
            .TakeWhile(value => value is not null)
            .Select(value => value!.Value)
            .ToArray();
    }

    private void DataFormatComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_dataColumnTextBoxes.Length > 0)
        {
            UpdateDataColumnInputState();
        }
    }

    private void UpdateDataColumnInputState()
    {
        var isMultipleColumns =
            SelectedValue(DataFormatComboBox, CsvDataFormat.SingleColumnHexBytes) ==
            CsvDataFormat.MultipleColumnsHexBytes;
        DataColumnTextBox.IsEnabled = !isMultipleColumns;
        foreach (var textBox in _dataColumnTextBoxes)
        {
            textBox.IsEnabled = isMultipleColumns;
        }
    }

    private static string FormatOptional(int? value) => value?.ToString() ?? string.Empty;

    private static Choice<T>[] Choices<T>(params (string Label, T Value)[] values) =>
        values.Select(value => new Choice<T>(value.Label, value.Value)).ToArray();

    private static T SelectedValue<T>(ComboBox comboBox, T fallback) =>
        comboBox.SelectedValue is T value ? value : fallback;

    private static string SanitizeFileName(string name)
    {
        var invalidCharacters = Path.GetInvalidFileNameChars();
        var safeName = new string(name.Select(
            character => character == '.' || invalidCharacters.Contains(character)
                ? '_'
                : character).ToArray());
        return $"{safeName}.cantemplate";
    }

    private void ShowBlockingError(string title, Exception exception)
    {
        StatusText.Text = exception.Message;
        MessageBox.Show(this, exception.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private sealed record Choice<T>(string Label, T Value);
}
