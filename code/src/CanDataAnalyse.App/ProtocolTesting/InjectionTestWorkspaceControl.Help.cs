using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    private Window? helpWindow;
    private void Help_Click(object sender, RoutedEventArgs e)
    {
        if (helpWindow is not null) { helpWindow.Activate(); return; }
        var body = new FlowDocumentScrollViewer { IsToolBarVisible = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        void RefreshHelp()
        {
            var document = TextPresentation.Document(); document.PagePadding = new Thickness(20);
            foreach (var section in new[] { "Design", "Parameters", "Run", "Preview", "Response", "Stop", "Files" })
            {
                document.Blocks.Add(TextPresentation.Section(ProtocolTestUi.Text($"Injection.Help.{section}.Title")));
                document.Blocks.Add(TextPresentation.Body(ProtocolTestUi.Text($"Injection.Help.{section}.Body")));
            }
            document.Blocks.Add(TextPresentation.Section("一次设置全部单体电压"));
            document.Blocks.Add(TextPresentation.Body("准备或正式注入中选择“全部单体电压（0xFFFE）”，以 mV 输入固定值，或引用单位为 mV/V 的命名注入参数。软件只发送一条请求，BMS 将当前配置的全部有效单体通道设为同一电压，其他类别参数不受影响。未配置通道不参与，实际有效通道范围由 BMS 决定。"));
            document.Blocks.Add(TextPresentation.Body("该命令只允许设置，收到完整匹配成功回复才表示全部有效通道均已执行。拒绝或 1 秒超时停止后续发送，不重试、不拆成逐节请求、不自动恢复。需要解除覆盖时，显式执行单节取消或“全部清除注入（0xFFFF）”；停止测试不会取消已生效覆盖。新命令要求用例声明 V1.4，选择时更新声明，但不代表固件一定支持，仍以 BMS 实际回复为准。"));
            document.Blocks.Add(TextPresentation.Section("响应误差时间"));
            document.Blocks.Add(TextPresentation.Body("报文周期容差在工具栏“用例集设置”中统一配置，默认延迟 10%、连续 3 次。目标报文周期取 DBC，没有设置时用 100 ms；它与采样数据有效期、响应期限及响应误差时间不同。200 ms 周期下 202.67 ms 不超限，220 ms 才计超限；连续超限不足阈值不会永久锁存，正常间隔清零。同一设备时间的重复帧不证明周期已恢复。"));
            document.Blocks.Add(TextPresentation.Body("目标停报时仍按缺失周期累计：上述配置下等待达到 220/420/620 ms 分别计 1/2/3 次。其他 Rx 帧可推进设备时间，但不替代目标采样、不清零其统计；全总线停报仍由既有时钟停滞健康检查中止。周期不足在窗口内不是立即终止条件；收到允许响应窗口内的真实有效满足采样仍通过，历史抖动不否定该证据。到期仍不足或未收到目标数据才无法判定，恢复正常且未满足则按响应超期判定。解码无效、真实丢帧、断线和时间域错误不被周期容差掩盖。"));
            document.Blocks.Add(TextPresentation.Body("不勾选误差时间时，从选定正式注入步骤的 BMS 成功回复开始，到响应期限内收到满足条件的有效采样即通过，截止点包含在内。后续注入和间隔等待期间仍持续检查。"));
            document.Blocks.Add(TextPresentation.Body("勾选后，响应期限表示期望响应时长 T，误差时间为 E，允许区间为 [max(0, T−E), T+E]，两个端点都包含。例如 T=5000 ms、E=400 ms，只接受确认后 4600～5400 ms 的首次有效满足采样；4600 ms 前已满足则过早违例，5400 ms 后满足也不通过，后续恢复不改变终局结果。"));
            document.Blocks.Add(TextPresentation.Body("误差默认使用目标信号所属 DBC 报文周期 × 2；没有报文周期时用 100 ms × 2，即 200 ms。可手动填写非负数，清空恢复默认。误差时间不是数值容差，也不是数据有效期；无效或缺失数据不算满足，数据不足仍单独报告。注入协议回复等待超时与业务响应窗口也是两个不同限制。"));
            document.Blocks.Add(TextPresentation.Section("结果中的证据报文"));
            document.Blocks.Add(TextPresentation.Body("在执行或历史页选择用例及步骤，右侧“证据报文”页签显示该步骤对应的原始数据：准备/正式动作显示请求记录和匹配回复，准备检查显示判定采样，正式响应显示关联注入与业务采样。复制按钮包含报文及会话、帧序号、时间域等追溯信息。"));
            document.Blocks.Add(TextPresentation.Body("请求记录显示主机提交时刻，不代表总线回读，也不单独证明 BMS 执行成功。接收证据显示设备时间；时间不可用就标明不可用，不用 PC 时间代替。没有目标采样时明确显示缺失，不以注入回复证明业务通过；历史查看只读取已保存证据，不从当前流水补造，不重发。"));
            document.Blocks.Add(TextPresentation.Section("导出注入测试报告"));
            document.Blocks.Add(TextPresentation.Body("在执行或历史页显示已完整保存的运行结果后，点击“导出报告”，选择 Excel、PDF 或两者，并指定保存位置。导出只读取该次运行冻结的用例、DBC、参数覆盖和原始证据，不使用当前草稿，不需要连接设备，也不会重新执行。"));
            document.Blocks.Add(TextPresentation.Body("报告分别列出准备检查、逐步注入、BMS 确认、SDK 返回和业务判定。BMS 确认不等于业务通过；停止及发送异常保留独立状态。源文件或证据校验失败时拒绝导出。取消不会发布半份报告，重复导出使用新目录。"));
            document.Blocks.Add(TextPresentation.Body(BmsInjectionReportData.EvidenceNotice));
            body.Document = document;
        }
        helpWindow = new() { Owner = HostWindow, Width = 640, Height = 440, MinWidth = 360, MinHeight = 260,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = body };
        ProtocolTestUi.AttachFallback(helpWindow);
        helpWindow.SetResourceReference(Window.TitleProperty, "Injection.Help.Title");
        RefreshHelp();
        var helpLocalization = new LocalizationSubscription(RefreshHelp);
        helpWindow.Closed += (_, _) => { helpLocalization.Dispose(); helpWindow = null; };
        helpWindow.Show();
    }
}
