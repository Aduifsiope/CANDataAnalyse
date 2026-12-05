using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.CsvTemplates;
using Microsoft.Win32;

namespace CanDataAnalyse.App.CsvTemplates;

public partial class CsvTemplateEditorWindow : Window
{
    private readonly CsvTemplateLibrary _templateLibrary;
    private readonly CsvPreviewExecutionService _previewExecutionService;
    private readonly ObservableCollection<CsvPreviewRowViewModel> _previewRows = new();
    private readonly ObservableCollection<CsvPreviewFailure> _failures = new();
    private string? _currentTemplatePath;
    private string? _csvPath;
    private TextBox[] _dataColumnTextBoxes = Array.Empty<TextBox>();
    private CsvTimestampFormat _selectedTimestampFormat;
    private bool _isCustomTimestampFormatSelected;
    private CsvDataFormat _selectedDataFormat;
    private bool _isLoadingTemplate;
    private bool _isNewTemplateDraft;
    private readonly ILocalizationService? _localization;
    private readonly LocalizationSubscription _localizationSubscription;
    private string _statusKey = "CsvEditor.Status.Loaded";
    private string _statusFallback = "已加载当前 CSV 内置模板。";
    private object?[] _statusArguments = Array.Empty<object?>();
    private CancellationTokenSource? _previewCancellation;
    private int _previewRunId;

    public CsvTemplateEditorWindow(
        CsvTemplateLibrary? templateLibrary = null,
        CsvTemplate? initialTemplate = null,
        string? initialTemplatePath = null,
        string? initialCsvPath = null,
        CsvPreviewExecutionService? previewExecutionService = null)
    {
        InitializeComponent();
        _previewExecutionService = previewExecutionService ?? new CsvPreviewExecutionService();
        _localization = LocalizationRuntime.IsInitialized
            ? LocalizationRuntime.Current
            : null;
        _localizationSubscription = new LocalizationSubscription(RefreshLocalizedText);
        Closed += (_, _) =>
        {
            CancelPreview();
            _localizationSubscription.Dispose();
        };
        _templateLibrary = templateLibrary ?? new CsvTemplateLibrary();
        TimeUnitComboBox.DisplayMemberPath = nameof(Choice<CsvTimeUnit>.Label);
        TimeUnitComboBox.SelectedValuePath = nameof(Choice<CsvTimeUnit>.Value);
        CanIdFormatComboBox.DisplayMemberPath = nameof(Choice<CsvCanIdFormat>.Label);
        CanIdFormatComboBox.SelectedValuePath = nameof(Choice<CsvCanIdFormat>.Value);
        DataByteOrderComboBox.DisplayMemberPath = nameof(Choice<CsvDataByteOrder>.Label);
        DataByteOrderComboBox.SelectedValuePath = nameof(Choice<CsvDataByteOrder>.Value);
        RefreshLocalizedChoices();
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
        DelimiterTextBox.TextChanged += TimestampHeaderInput_Changed;
        HeaderRowsTextBox.TextChanged += TimestampHeaderInput_Changed;
        TimestampColumnTextBox.TextChanged += TimestampHeaderInput_Changed;
        PreviewLimitComboBox.ItemsSource = new[] { 100, 1000, 5000 };
        PreviewLimitComboBox.SelectedItem = 100;
        PreviewDataGrid.ItemsSource = _previewRows;
        FailureDataGrid.ItemsSource = _failures;
        LoadTemplate(
            initialTemplate ?? CsvTemplate.CreateCurrentSampleTemplate(),
            initialTemplate is null ? null : initialTemplatePath);
        SetCsvPath(initialCsvPath);
        if (initialTemplate is null)
        {
            SetStatus("CsvEditor.Status.Loaded", "已加载当前 CSV 内置模板。");
        }
        else
        {
            SetStatus(
                "CsvEditor.Status.CurrentTemplateFormat",
                "当前模板：{0}",
                initialTemplate.Name);
        }
    }

    public string? LastSavedTemplatePath { get; private set; }

    private void NewTemplate_Click(object sender, RoutedEventArgs e)
    {
        ResetEditorForNewTemplate();
        ClearPreview();
        SetStatus("CsvEditor.Status.New", "已新建模板。");
    }

    private void ResetEditorForNewTemplate()
    {
        _isLoadingTemplate = true;
        _isNewTemplateDraft = true;
        TemplateNameTextBox.Text = T("CsvEditor.NewTemplateName", "新建 CSV 模板");
        DelimiterTextBox.Text = ",";
        HeaderRowsTextBox.Text = "1";
        ChannelColumnTextBox.Text = string.Empty;
        DirectionColumnTextBox.Text = string.Empty;
        TimestampColumnTextBox.Text = string.Empty;
        CanIdColumnTextBox.Text = string.Empty;
        FrameFormatColumnTextBox.Text = string.Empty;
        FrameKindColumnTextBox.Text = string.Empty;
        DlcColumnTextBox.Text = string.Empty;
        DataColumnTextBox.Text = string.Empty;
        foreach (var textBox in _dataColumnTextBoxes)
        {
            textBox.Text = string.Empty;
        }

        TimestampPatternTextBox.Text = string.Empty;
        TimestampSampleTextBox.Text = string.Empty;
        TimestampIntervalCheckBox.IsChecked = false;
        var mappings = CsvFrameTextMappings.Default;
        StandardFrameAliasesTextBox.Text = JoinAliases(mappings.StandardFrameAliases);
        ExtendedFrameAliasesTextBox.Text = JoinAliases(mappings.ExtendedFrameAliases);
        DataFrameAliasesTextBox.Text = JoinAliases(mappings.DataFrameAliases);
        RemoteFrameAliasesTextBox.Text = JoinAliases(mappings.RemoteFrameAliases);
        ErrorFrameAliasesTextBox.Text = JoinAliases(mappings.ErrorFrameAliases);
        CanIdFormatComboBox.SelectedValue = CsvCanIdFormat.Hexadecimal;
        DataByteOrderComboBox.SelectedValue = CsvDataByteOrder.AsWritten;
        DataPrefixCheckBox.IsChecked = false;
        DataPrefixTextBox.Text = string.Empty;
        _selectedTimestampFormat = CsvTimestampFormat.RelativeNumber;
        RelativeTimeRadioButton.IsChecked = true;
        _selectedDataFormat = CsvDataFormat.SingleColumnHexBytes;
        SingleDataFormatRadioButton.IsChecked = true;
        TimeUnitComboBox.SelectedIndex = -1;
        _currentTemplatePath = null;
        _isLoadingTemplate = false;
        UpdateTimestampInputState();
        UpdateTimestampValidation();
        UpdateFrameAliasesValidation();
        UpdateDataColumnInputState();
        TrySuggestTimestampUnitFromHeader();
    }

    private void CopyBuiltInTemplate_Click(object sender, RoutedEventArgs e)
    {
        LoadTemplate(CsvTemplate.CreateCurrentSampleTemplate(), null);
        ClearPreview();
        SetStatus(
            "CsvEditor.Status.Copied",
            "已复制当前 CSV 内置模板，请另存为自定义模板。");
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
        SetStatus(
            "CsvEditor.Status.OpenedFormat",
            "已打开模板：{0}",
            dialog.SelectedTemplatePath);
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
            ShowBlockingError(
                T("CsvEditor.InvalidTemplateTitle", "模板配置无效"),
                exception);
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
            Filter = T(
                "CsvEditor.OpenCsvFilter",
                "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*"),
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        TrySelectPreviewCsv([dialog.FileName], showError: true);
    }

    private void CsvEditor_PreviewDragEnter(object sender, DragEventArgs e) =>
        UpdateCsvDropOverlay(e);

    private void CsvEditor_PreviewDragOver(object sender, DragEventArgs e) =>
        UpdateCsvDropOverlay(e);

    private void CsvEditor_PreviewDragLeave(object sender, DragEventArgs e) =>
        CsvDropOverlay.Visibility = Visibility.Collapsed;

    private void CsvEditor_Drop(object sender, DragEventArgs e)
    {
        CsvDropOverlay.Visibility = Visibility.Collapsed;
        if (!TryGetDroppedFiles(e, out var files))
        {
            return;
        }

        TrySelectPreviewCsv(files, showError: true);
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_csvPath))
        {
            MessageBox.Show(
                this,
                T("CsvEditor.RequireCsv", "请先选择 CSV 文件。"),
                T("CsvEditor.RequireCsvTitle", "缺少 CSV"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        CancelPreview();
        var runId = ++_previewRunId;
        var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;
        var csvPath = _csvPath;
        StartPreviewTestButton.IsEnabled = false;
        SetStatus(
            "CsvEditor.Status.PreviewRunning",
            "正在后台测试解析，可继续操作窗口。");

        try
        {
            var template = CreateTemplateFromEditor();
            var limit = (int)(PreviewLimitComboBox.SelectedItem ?? 100);
            var result = await _previewExecutionService.ParseAsync(
                csvPath,
                template,
                limit,
                cancellation.Token);
            if (runId != _previewRunId ||
                cancellation.IsCancellationRequested ||
                !string.Equals(csvPath, _csvPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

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

            SuccessCountText.Text = F(
                "CsvEditor.SuccessCountFormat",
                "成功 {0} 行",
                result.SuccessCount);
            FailureCountText.Text = F(
                "CsvEditor.FailureCountFormat",
                "失败 {0} 行",
                result.FailureCount);
            SetStatus(
                "CsvEditor.Status.PreviewCompleteFormat",
                "预览完成，共处理 {0} 行。",
                result.AttemptedRowCount);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (runId == _previewRunId)
            {
                SetStatus("CsvEditor.Status.PreviewCanceled", "测试解析已取消。");
            }
        }
        catch (Exception exception)
        {
            if (runId != _previewRunId)
            {
                return;
            }

            ClearPreview();
            ShowBlockingError(
                T("CsvEditor.PreviewFailedTitle", "CSV 预览失败"),
                exception);
        }
        finally
        {
            if (runId == _previewRunId)
            {
                StartPreviewTestButton.IsEnabled = true;
                _previewCancellation?.Dispose();
                _previewCancellation = null;
            }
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
            SetStatus(
                "CsvEditor.Status.SavedFormat",
                "模板已保存：{0}",
                filePath);
        }
        catch (Exception exception)
        {
            ShowBlockingError(
                T("CsvEditor.SaveFailedTitle", "保存模板失败"),
                exception);
        }
    }

    private void SetCsvPath(string? csvPath)
    {
        CancelPreview();
        _csvPath = string.IsNullOrWhiteSpace(csvPath) ? null : csvPath;
        if (_csvPath is not null)
        {
            CsvPathText.Text = _csvPath;
            CsvPathText.ToolTip = _csvPath;
        }

        TrySuggestTimestampUnitFromHeader();
    }

    private void CancelPreview()
    {
        _previewRunId++;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = null;
        StartPreviewTestButton.IsEnabled = true;
    }

    private void UpdateCsvDropOverlay(DragEventArgs e)
    {
        if (!TryGetDroppedFiles(e, out var files))
        {
            CsvDropOverlay.Visibility = Visibility.Collapsed;
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var selection = ValidatePreviewCsvSelection(files);
        CsvDropStatusText.Text = selection.IsValid
            ? T("CsvEditor.DropReady", "释放以选择此 CSV 作为预览样例")
            : selection.ErrorMessage!;
        CsvDropOverlay.Visibility = Visibility.Visible;
        e.Effects = selection.IsValid
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private bool TrySelectPreviewCsv(
        IReadOnlyCollection<string> filePaths,
        bool showError)
    {
        var selection = ValidatePreviewCsvSelection(filePaths);
        if (!selection.IsValid)
        {
            if (showError)
            {
                MessageBox.Show(
                    this,
                    selection.ErrorMessage!,
                    T("CsvEditor.DropRejectedTitle", "无法选择 CSV"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            return false;
        }

        SetCsvPath(selection.FilePath);
        ClearPreview();
        SetStatus(
            "CsvEditor.Status.CsvSelected",
            "已选择 CSV，点击“测试解析”开始预览。");
        return true;
    }

    private PreviewCsvSelection ValidatePreviewCsvSelection(
        IReadOnlyCollection<string> filePaths)
    {
        if (filePaths.Count != 1)
        {
            return PreviewCsvSelection.Invalid(T(
                "CsvEditor.DropSingleFileRequired",
                "请一次只拖入一个 CSV 文件。"));
        }

        var filePath = filePaths.Single();
        if (Directory.Exists(filePath))
        {
            return PreviewCsvSelection.Invalid(T(
                "CsvEditor.DropFolderRejected",
                "不能将文件夹作为 CSV 预览样例。"));
        }

        if (!File.Exists(filePath))
        {
            return PreviewCsvSelection.Invalid(T(
                "CsvEditor.DropFileMissing",
                "CSV 文件不存在或已无法读取。"));
        }

        if (!string.Equals(
                Path.GetExtension(filePath),
                ".csv",
                StringComparison.OrdinalIgnoreCase))
        {
            return PreviewCsvSelection.Invalid(T(
                "CsvEditor.DropCsvOnly",
                "仅支持将一个 CSV 文件拖入模板编辑器。"));
        }

        return PreviewCsvSelection.Valid(filePath);
    }

    private static bool TryGetDroppedFiles(DragEventArgs e, out string[] files)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] droppedFiles)
        {
            files = droppedFiles;
            return true;
        }

        files = Array.Empty<string>();
        return false;
    }

    private CsvTemplate CreateTemplateFromEditor()
    {
        var timestampFormat = GetTimestampFormatForSave();
        ValidateTimestampPatternForSave(timestampFormat);
        var template = new CsvTemplate(
            TemplateNameTextBox.Text,
            CsvFileEncoding.Utf8,
            DelimiterTextBox.Text,
            ParseRequiredInt(
                HeaderRowsTextBox.Text,
                T("CsvEditor.Field.HeaderRows", "表头行数"),
                allowZero: true),
            new CsvColumnMappings(
                Timestamp: ParseRequiredInt(
                    TimestampColumnTextBox.Text,
                    T("CsvEditor.Field.TimestampColumn", "时间戳列")),
                CanId: ParseRequiredInt(
                    CanIdColumnTextBox.Text,
                    T("CsvEditor.Field.CanIdColumn", "CAN ID 列")),
                Dlc: ParseRequiredInt(
                    DlcColumnTextBox.Text,
                    T("CsvEditor.Field.DlcColumn", "DLC 列")),
                Data: _selectedDataFormat == CsvDataFormat.SingleColumnHexBytes
                    ? ParseOptionalInt(
                        DataColumnTextBox.Text,
                        T("CsvEditor.Field.DataColumn", "Data 列"))
                    : null,
                DataColumns: _selectedDataFormat == CsvDataFormat.MultipleColumnsHexBytes
                    ? ParseDataColumns()
                    : Array.Empty<int>(),
                Channel: ParseOptionalInt(
                    ChannelColumnTextBox.Text,
                    T("CsvEditor.Field.ChannelColumn", "通道列")),
                Direction: ParseOptionalInt(
                    DirectionColumnTextBox.Text,
                    T("CsvEditor.Field.DirectionColumn", "传输方向列")),
                FrameFormat: ParseOptionalInt(
                    FrameFormatColumnTextBox.Text,
                    T("CsvEditor.Field.FrameFormatColumn", "帧格式列")),
                FrameKind: ParseOptionalInt(
                    FrameKindColumnTextBox.Text,
                    T("CsvEditor.Field.FrameKindColumn", "帧类型列"))),
            timestampFormat,
            SelectedValue(CanIdFormatComboBox, CsvCanIdFormat.Hexadecimal),
            CsvDlcFormat.DecimalOrHexadecimal,
            _selectedDataFormat,
            GetSelectedTimeUnit(),
            GetTimestampPattern(),
            CreateFrameTextMappings(),
            _selectedDataFormat == CsvDataFormat.SingleColumnHexBytes
                ? SelectedValue(DataByteOrderComboBox, CsvDataByteOrder.AsWritten)
                : CsvDataByteOrder.AsWritten,
            timestampFormat == CsvTimestampFormat.RelativeNumber &&
                TimestampIntervalCheckBox.IsChecked == true
                ? CsvTimestampValueMode.Interval
                : CsvTimestampValueMode.Timestamp,
            UseDataPrefix: _selectedDataFormat == CsvDataFormat.SingleColumnHexBytes && DataPrefixCheckBox.IsChecked == true,
            DataPrefix: _selectedDataFormat == CsvDataFormat.SingleColumnHexBytes && DataPrefixCheckBox.IsChecked == true
                ? DataPrefixTextBox.Text.Trim() : null);
        template.Validate();
        return template;
    }

    private void LoadTemplate(CsvTemplate template, string? filePath)
    {
        _isLoadingTemplate = true;
        _isNewTemplateDraft = false;
        TemplateNameTextBox.Text = template.Name;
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
        TimeUnitComboBox.SelectedValue = template.TimeUnit;
        TimestampPatternTextBox.Text = template.TimestampPattern ?? string.Empty;
        TimestampSampleTextBox.Text = string.Empty;
        TimestampIntervalCheckBox.IsChecked =
            template.TimestampValueMode == CsvTimestampValueMode.Interval;
        var mappings = template.EffectiveFrameTextMappings;
        StandardFrameAliasesTextBox.Text = JoinAliases(mappings.StandardFrameAliases);
        ExtendedFrameAliasesTextBox.Text = JoinAliases(mappings.ExtendedFrameAliases);
        DataFrameAliasesTextBox.Text = JoinAliases(mappings.DataFrameAliases);
        RemoteFrameAliasesTextBox.Text = JoinAliases(mappings.RemoteFrameAliases);
        ErrorFrameAliasesTextBox.Text = JoinAliases(mappings.ErrorFrameAliases);
        CanIdFormatComboBox.SelectedValue = template.CanIdFormat;
        DataByteOrderComboBox.SelectedValue = template.DataByteOrder;
        DataPrefixCheckBox.IsChecked = template.UseDataPrefix;
        DataPrefixTextBox.Text = template.DataPrefix ?? string.Empty;
        SetTimestampFormat(template.TimestampFormat, template.TimestampPattern);
        SetDataFormat(template.DataFormat);
        _currentTemplatePath = filePath;
        _isLoadingTemplate = false;
        UpdateTimestampValidation();
        UpdateFrameAliasesValidation();
    }

    private void ClearPreview()
    {
        CancelPreview();
        _previewRows.Clear();
        _failures.Clear();
        SuccessCountText.Text = T(
            "CsvEditor.SuccessCountInitial",
            "成功 0 行");
        FailureCountText.Text = T(
            "CsvEditor.FailureCountInitial",
            "失败 0 行");
    }

    private int ParseRequiredInt(string text, string fieldName, bool allowZero = false)
    {
        if (!int.TryParse(text, out var value) || value < (allowZero ? 0 : 1))
        {
            throw new CsvTemplateValidationException(F(
                "CsvEditor.ValidationIntegerFormat",
                "{0}必须是{1}整数。",
                fieldName,
                allowZero
                    ? T("CsvEditor.Validation.NonNegative", "非负")
                    : T("CsvEditor.Validation.Positive", "大于 0 的")));
        }

        return value;
    }

    private int? ParseOptionalInt(string text, string fieldName) =>
        string.IsNullOrWhiteSpace(text) ? null : ParseRequiredInt(text, fieldName);

    private int[] ParseDataColumns()
    {
        var values = _dataColumnTextBoxes
            .Select((textBox, index) => ParseOptionalInt(
                textBox.Text,
                F(
                    "CsvEditor.Field.DataIndexedColumnFormat",
                    "Data{0} 列",
                    index)))
            .ToArray();
        var firstGap = Array.FindIndex(values, value => value is null);
        if (firstGap >= 0 && values.Skip(firstGap + 1).Any(value => value is not null))
        {
            throw new CsvTemplateValidationException(F(
                "CsvEditor.ValidationDataGapFormat",
                "多列 Data 映射必须从 Data0 开始连续填写，Data{0} 不能为空。",
                firstGap));
        }

        return values
            .TakeWhile(value => value is not null)
            .Select(value => value!.Value)
            .ToArray();
    }

    private string? GetTimestampPattern()
    {
        if (!_isCustomTimestampFormatSelected)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(TimestampPatternTextBox.Text)
            ? null
            : TimestampPatternTextBox.Text.Trim();
    }

    private CsvTimeUnit GetSelectedTimeUnit()
    {
        if (_isCustomTimestampFormatSelected)
        {
            return CsvTimeUnit.Seconds;
        }

        if (TimeUnitComboBox.SelectedValue is CsvTimeUnit selected)
        {
            return selected;
        }

        if (_selectedTimestampFormat is
            CsvTimestampFormat.RelativeNumber or CsvTimestampFormat.UnixTimestamp)
        {
            throw new CsvTemplateValidationException(T(
                "CsvEditor.Validation.TimeUnitRequired",
                "数值时间必须明确选择秒、毫秒或微秒。"));
        }

        return CsvTimeUnit.Seconds;
    }

    private void TimestampFormatRadioButton_Checked(object sender, RoutedEventArgs e)
    {
        _isCustomTimestampFormatSelected =
            ReferenceEquals(sender, CustomTimestampFormatRadioButton);
        if (_isCustomTimestampFormatSelected)
        {
            UpdateTimestampInputState();
            UpdateTimestampValidation();
            return;
        }

        _selectedTimestampFormat = sender switch
        {
            RadioButton radio when ReferenceEquals(radio, RelativeTimeRadioButton) =>
                CsvTimestampFormat.RelativeNumber,
            RadioButton radio when ReferenceEquals(radio, UnixTimestampRadioButton) =>
                CsvTimestampFormat.UnixTimestamp,
            RadioButton radio when ReferenceEquals(radio, DateTimeRadioButton) =>
                CsvTimestampFormat.DateTimeText,
            RadioButton radio when ReferenceEquals(radio, TimeOfDayRadioButton) =>
                CsvTimestampFormat.TimeOfDayText,
            _ => CsvTimestampFormat.TimeOfDayIgnoreTrailingSegment
        };
        UpdateTimestampInputState();
        UpdateTimestampValidation();
        TrySuggestTimestampUnitFromHeader();
    }

    private void TimestampHeaderInput_Changed(object sender, TextChangedEventArgs e) =>
        TrySuggestTimestampUnitFromHeader();

    private void TrySuggestTimestampUnitFromHeader()
    {
        if (_isLoadingTemplate ||
            !_isNewTemplateDraft ||
            string.IsNullOrWhiteSpace(_csvPath) ||
            _isCustomTimestampFormatSelected ||
            _selectedTimestampFormat is not
                (CsvTimestampFormat.RelativeNumber or CsvTimestampFormat.UnixTimestamp) ||
            DelimiterTextBox.Text.Length != 1 ||
            !int.TryParse(HeaderRowsTextBox.Text, out var headerRows) ||
            headerRows < 1 ||
            !int.TryParse(TimestampColumnTextBox.Text, out var timestampColumn) ||
            timestampColumn < 1)
        {
            return;
        }

        try
        {
            var encoding = new CsvEncodingDetector().Detect(_csvPath).Encoding;
            var detection = CsvTimestampHeaderUnitInspector.DetectFile(
                _csvPath,
                DelimiterTextBox.Text[0],
                headerRows,
                timestampColumn,
                encoding);
            if (detection is not null)
            {
                TimeUnitComboBox.SelectedValue = detection.Unit;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            DecoderFallbackException or FormatException)
        {
            // Preview validation reports unreadable or malformed CSV files.
        }
    }

    private void DataFormatRadioButton_Checked(object sender, RoutedEventArgs e)
    {
        var format = ReferenceEquals(sender, MultipleDataFormatRadioButton)
            ? CsvDataFormat.MultipleColumnsHexBytes
            : CsvDataFormat.SingleColumnHexBytes;
        if (_selectedDataFormat != format && IsInitialized) ClearPreview();
        _selectedDataFormat = format;
        UpdateDataColumnInputState();
    }

    private void SetTimestampFormat(CsvTimestampFormat format, string? pattern = null)
    {
        _selectedTimestampFormat = format;
        _isCustomTimestampFormatSelected =
            !string.IsNullOrWhiteSpace(pattern) &&
            format is CsvTimestampFormat.RelativeNumber or
                CsvTimestampFormat.DateTimeText or
                CsvTimestampFormat.TimeOfDayText;
        if (_isCustomTimestampFormatSelected)
        {
            CustomTimestampFormatRadioButton.IsChecked = true;
            UpdateTimestampInputState();
            return;
        }

        switch (format)
        {
            case CsvTimestampFormat.RelativeNumber:
                RelativeTimeRadioButton.IsChecked = true;
                break;
            case CsvTimestampFormat.UnixTimestamp:
                UnixTimestampRadioButton.IsChecked = true;
                break;
            case CsvTimestampFormat.DateTimeText:
                DateTimeRadioButton.IsChecked = true;
                break;
            case CsvTimestampFormat.TimeOfDayText:
                TimeOfDayRadioButton.IsChecked = true;
                break;
            default:
                TrailingTimeRadioButton.IsChecked = true;
                break;
        }

        UpdateTimestampInputState();
    }

    private void SetDataFormat(CsvDataFormat format)
    {
        _selectedDataFormat = format;
        if (format == CsvDataFormat.MultipleColumnsHexBytes)
        {
            MultipleDataFormatRadioButton.IsChecked = true;
        }
        else
        {
            SingleDataFormatRadioButton.IsChecked = true;
        }

        UpdateDataColumnInputState();
    }

    private void UpdateTimestampInputState()
    {
        if (NumericTimeOptionsPanel is null ||
            TimestampPatternCard is null ||
            FixedTimeOptionsPanel is null ||
            TimestampIntervalCheckBox is null ||
            TimeUnitComboBox is null ||
            TimestampPatternTextBox is null ||
            TimestampPatternHintText is null)
        {
            return;
        }

        var isNumeric = !_isCustomTimestampFormatSelected &&
            _selectedTimestampFormat is
            CsvTimestampFormat.RelativeNumber or CsvTimestampFormat.UnixTimestamp;
        NumericTimeOptionsPanel.Visibility = isNumeric
            ? Visibility.Visible
            : Visibility.Collapsed;
        TimestampPatternCard.Visibility = _isCustomTimestampFormatSelected
            ? Visibility.Visible
            : Visibility.Collapsed;
        FixedTimeOptionsPanel.Visibility = !isNumeric && !_isCustomTimestampFormatSelected
            ? Visibility.Visible
            : Visibility.Collapsed;
        var hasInferredFormat = CsvTimestampPatternValidator.TryInferFormat(
            TimestampPatternTextBox.Text,
            out var inferredFormat,
            out _);
        var customRelative = _isCustomTimestampFormatSelected &&
            hasInferredFormat &&
            inferredFormat == CsvTimestampFormat.RelativeNumber;
        TimestampIntervalCheckBox.Visibility =
            (!_isCustomTimestampFormatSelected &&
                _selectedTimestampFormat == CsvTimestampFormat.RelativeNumber) ||
            customRelative
                ? Visibility.Visible
                : Visibility.Collapsed;
        TimeUnitComboBox.IsEnabled = true;
        TimestampPatternHintText.Text =
            !hasInferredFormat
                ? T(
                    "CsvEditor.ExactFormatHint",
                    "填写格式串后，系统会识别它表示完整日期、仅时分秒或累计秒。")
                : customRelative
                ? T(
                    "CsvEditor.RelativePatternHint",
                    "可选。S 表示总秒，f 表示秒的小数位，u 表示微秒，X 表示匹配但忽略；例如 SSS.fff.uuu。")
                : inferredFormat == CsvTimestampFormat.DateTimeText
                ? T(
                    "CsvEditor.DateTimePatternHint",
                    "可选。支持年月日时分秒、毫秒、微秒和忽略段，例如 yyyy/MM/dd HH:mm:ss.fff.uuu.XXX。")
                : T(
                    "CsvEditor.TimePatternHint",
                    "可选。支持时分秒、毫秒、微秒和忽略段，例如 HH:mm:ss.fff.uuu.XXX。");
    }

    private void TimestampValidationInput_Changed(
        object sender,
        TextChangedEventArgs e)
    {
        UpdateTimestampInputState();
        UpdateTimestampValidation();
    }

    private void TimestampFormatHelp_Click(object sender, RoutedEventArgs e)
    {
        new CsvTimestampFormatHelpWindow
        {
            Owner = this
        }.ShowDialog();
    }

    private void UpdateTimestampValidation()
    {
        if (_isLoadingTemplate ||
            TimestampValidationText is null ||
            TimestampPatternTextBox is null ||
            TimestampSampleTextBox is null)
        {
            return;
        }

        if (!_isCustomTimestampFormatSelected)
        {
            TimestampValidationText.Text = string.Empty;
            return;
        }

        var hasPattern = !string.IsNullOrWhiteSpace(TimestampPatternTextBox.Text);
        var hasSample = !string.IsNullOrWhiteSpace(TimestampSampleTextBox.Text);
        if (!hasPattern && !hasSample)
        {
            TimestampValidationText.Foreground =
                new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
            TimestampValidationText.Text = T(
                "CsvEditor.TimestampValidation.CustomRequired",
                "请选择精确时间格式后填写格式串。");
            return;
        }

        if (hasPattern && !hasSample)
        {
            var inferred = CsvTimestampPatternValidator.TryInferFormat(
                TimestampPatternTextBox.Text,
                out _,
                out _);
            TimestampValidationText.Foreground = new SolidColorBrush(
                inferred
                    ? Color.FromRgb(0x64, 0x74, 0x8B)
                    : Color.FromRgb(0xDC, 0x26, 0x26));
            TimestampValidationText.Text = inferred
                ? T(
                    "CsvEditor.TimestampValidation.SampleOptional",
                    "精确格式已启用；实际时间样例为可选，填写后才会校验。")
                : T(
                    "CsvEditor.TimestampValidation.InvalidPattern",
                    "格式串无法判断为完整日期、仅时分秒或累计秒。");
            return;
        }

        if (!CsvTimestampPatternValidator.TryInferFormat(
                TimestampPatternTextBox.Text,
                out var validationFormat,
                out _))
        {
            TimestampValidationText.Foreground =
                new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
            TimestampValidationText.Text = T(
                "CsvEditor.TimestampValidation.InvalidPattern",
                "格式串无法判断为完整日期、仅时分秒或累计秒。");
            return;
        }

        var result = CsvTimestampPatternValidator.Validate(
            validationFormat,
            TimestampPatternTextBox.Text,
            TimestampSampleTextBox.Text);
        TimestampValidationText.Foreground = result.IsValid
            ? new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A))
            : new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
        TimestampValidationText.Text = result.IsValid
            ? T("CsvEditor.TimestampValidation.Valid", "样例验证通过。")
            : T(
                "CsvEditor.TimestampValidation.Invalid",
                "样例与格式不匹配。");
    }

    private CsvTimestampFormat GetTimestampFormatForSave()
    {
        if (!_isCustomTimestampFormatSelected)
        {
            return _selectedTimestampFormat;
        }

        if (CsvTimestampPatternValidator.TryInferFormat(
                TimestampPatternTextBox.Text,
                out var format,
                out _))
        {
            return format;
        }

        throw new CsvTemplateValidationException(T(
            "CsvEditor.TimestampValidation.InvalidPattern",
            "格式串无法判断为完整日期、仅时分秒或累计秒。"));
    }

    private void ValidateTimestampPatternForSave(CsvTimestampFormat format)
    {
        if (!_isCustomTimestampFormatSelected)
        {
            return;
        }

        var pattern = GetTimestampPattern();
        if (pattern is null)
        {
            throw new CsvTemplateValidationException(T(
                "CsvEditor.TimestampValidation.PatternRequired",
                "选择精确时间格式后必须填写格式串。"));
        }

        if (string.IsNullOrWhiteSpace(TimestampSampleTextBox.Text))
        {
            return;
        }

        var result = CsvTimestampPatternValidator.Validate(
            format,
            pattern,
            TimestampSampleTextBox.Text);
        if (!result.IsValid)
        {
            throw new CsvTemplateValidationException(T(
                "CsvEditor.TimestampValidation.SaveBlocked",
                "时间样例与精确格式不匹配，无法保存模板。"));
        }
    }

    private CsvFrameTextMappings CreateFrameTextMappings() =>
        new(
            ParseAliases(StandardFrameAliasesTextBox.Text),
            ParseAliases(ExtendedFrameAliasesTextBox.Text),
            ParseAliases(DataFrameAliasesTextBox.Text),
            ParseAliases(RemoteFrameAliasesTextBox.Text),
            ParseAliases(ErrorFrameAliasesTextBox.Text));

    private void FrameAliasesTextBox_TextChanged(
        object sender,
        TextChangedEventArgs e) =>
        UpdateFrameAliasesValidation();

    private void UpdateFrameAliasesValidation()
    {
        if (_isLoadingTemplate || FrameAliasesValidationText is null)
        {
            return;
        }

        try
        {
            CreateFrameTextMappings().Validate();
            FrameAliasesValidationText.Text = string.Empty;
        }
        catch (CsvTemplateValidationException)
        {
            FrameAliasesValidationText.Text = T(
                "CsvEditor.FrameAliasesConflict",
                "别名不能为空，也不能同时属于多个帧类别。");
        }
    }

    private static string[] ParseAliases(string text) =>
        text.Split([',', '，'], StringSplitOptions.TrimEntries)
            .Where(alias => alias.Length > 0)
            .ToArray();

    private static string JoinAliases(IReadOnlyList<string> aliases) =>
        string.Join(", ", aliases);

    private void UpdateDataColumnInputState()
    {
        var isMultipleColumns =
            _selectedDataFormat == CsvDataFormat.MultipleColumnsHexBytes;
        SingleDataMappingPanel.Visibility = isMultipleColumns
            ? Visibility.Collapsed
            : Visibility.Visible;
        MultipleDataMappingPanel.Visibility = isMultipleColumns
            ? Visibility.Visible
            : Visibility.Collapsed;
        SingleDataOrderPanel.Visibility = isMultipleColumns
            ? Visibility.Collapsed
            : Visibility.Visible;
        SingleDataPrefixPanel.Visibility = isMultipleColumns ? Visibility.Collapsed : Visibility.Visible;
        UpdateDataPrefixInputState();
    }

    private void DataPrefix_Changed(object sender, RoutedEventArgs e)
    {
        UpdateDataPrefixInputState();
        if (IsInitialized && SuccessCountText is not null) ClearPreview();
    }

    private void UpdateDataPrefixInputState()
    {
        if (DataPrefixTextBox is not null)
            DataPrefixTextBox.IsEnabled = _selectedDataFormat == CsvDataFormat.SingleColumnHexBytes && DataPrefixCheckBox.IsChecked == true;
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

    private void RefreshLocalizedText()
    {
        RefreshLocalizedChoices();
        UpdateTimestampInputState();
        UpdateTimestampValidation();
        UpdateFrameAliasesValidation();
        foreach (var row in _previewRows)
        {
            row.RefreshLocalizedText();
        }
        StatusText.Text = F(_statusKey, _statusFallback, _statusArguments);
    }

    private void RefreshLocalizedChoices()
    {
        var hasSelectedTimeUnit =
            TimeUnitComboBox.SelectedValue is CsvTimeUnit;
        var selectedTimeUnit = hasSelectedTimeUnit
            ? (CsvTimeUnit)TimeUnitComboBox.SelectedValue
            : default;
        var selectedCanIdFormat = SelectedValue(
            CanIdFormatComboBox,
            CsvCanIdFormat.Hexadecimal);
        var selectedDataByteOrder = SelectedValue(
            DataByteOrderComboBox,
            CsvDataByteOrder.AsWritten);
        TimeUnitComboBox.ItemsSource = Choices(
            (T("CsvEditor.TimeUnit.Seconds", "秒，例如 1.5 表示 1.5 秒"), CsvTimeUnit.Seconds),
            (T("CsvEditor.TimeUnit.Milliseconds", "毫秒，例如 1500 表示 1.5 秒"), CsvTimeUnit.Milliseconds),
            (T("CsvEditor.TimeUnit.Microseconds", "微秒，例如 1500000 表示 1.5 秒"), CsvTimeUnit.Microseconds));
        if (hasSelectedTimeUnit)
        {
            TimeUnitComboBox.SelectedValue = selectedTimeUnit;
        }
        else
        {
            TimeUnitComboBox.SelectedIndex = -1;
        }
        CanIdFormatComboBox.ItemsSource = Choices(
            (T("CsvEditor.Id.Hex", "十六进制"), CsvCanIdFormat.Hexadecimal),
            (T("CsvEditor.Id.Decimal", "十进制"), CsvCanIdFormat.Decimal));
        CanIdFormatComboBox.SelectedValue = selectedCanIdFormat;
        DataByteOrderComboBox.ItemsSource = Choices(
            (T("CsvEditor.DataOrder.AsWritten", "按文件顺序"), CsvDataByteOrder.AsWritten),
            (T("CsvEditor.DataOrder.Reverse", "整帧字节反转"), CsvDataByteOrder.ReverseWholeFrame));
        DataByteOrderComboBox.SelectedValue = selectedDataByteOrder;
    }

    private void SetStatus(string key, string chineseFallback, params object?[] arguments)
    {
        _statusKey = key;
        _statusFallback = chineseFallback;
        _statusArguments = arguments;
        StatusText.Text = F(key, chineseFallback, arguments);
    }

    private string T(string key, string chineseFallback) =>
        LocalizationRuntime.GetStringOrFallback(
            key,
            chineseFallback,
            _localization);

    private string F(string key, string chineseFallback, params object?[] arguments) =>
        LocalizationRuntime.FormatOrFallback(
            key,
            chineseFallback,
            arguments,
            _localization);

    private void ShowBlockingError(string title, Exception exception)
    {
        var message = exception is CsvTimestampUnitMismatchException mismatch
            ? F(
                "CsvEditor.TimestampUnitMismatchFormat",
                "时间戳列表头“{0}”表示{1}，但模板选择了{2}。请修改时间单位。",
                mismatch.HeaderText,
                TimeUnitName(mismatch.HeaderUnit),
                TimeUnitName(mismatch.TemplateUnit))
            : exception.Message;
        StatusText.Text = message;
        MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private string TimeUnitName(CsvTimeUnit unit) => unit switch
    {
        CsvTimeUnit.Milliseconds => T("CsvEditor.TimeUnit.Name.Milliseconds", "毫秒"),
        CsvTimeUnit.Microseconds => T("CsvEditor.TimeUnit.Name.Microseconds", "微秒"),
        _ => T("CsvEditor.TimeUnit.Name.Seconds", "秒")
    };

    private sealed record Choice<T>(string Label, T Value);

    private sealed record PreviewCsvSelection(bool IsValid, string? FilePath, string? ErrorMessage)
    {
        public static PreviewCsvSelection Valid(string filePath) =>
            new(true, filePath, null);

        public static PreviewCsvSelection Invalid(string errorMessage) =>
            new(false, null, errorMessage);
    }
}
