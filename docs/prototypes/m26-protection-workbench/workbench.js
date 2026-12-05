"use strict";

const groups = [
  { id: "ov", code: "OV", name: "单体过压", kind: "电压", unit: "mV", target: "单体 01", level: "一级", threshold: 4200, trigger: 4250, recover: 4050, edge: 4199, hold: 60, response: 3000, recovery: 3000, signal: "CellOverVoltage", enabled: true, boundary: true, recoveryThreshold: 4100, recoveryEdge: 4101, recoveryBoundary: true },
  { id: "uv", code: "UV", name: "单体欠压", kind: "电压", unit: "mV", target: "单体 01", level: "一级", threshold: 2800, trigger: 2750, recover: 2900, edge: 2801, hold: 60, response: 3000, recovery: 3000, signal: "CellUnderVoltage", enabled: true, boundary: false },
  { id: "charge-hot", code: "CHOT", name: "充电过温", kind: "温度", unit: "℃", target: "温度 01", level: "一级", threshold: 60, trigger: 65, recover: 50, edge: 59.9, hold: 60, response: 3000, recovery: 3000, signal: "ChargeOverTemperature", enabled: false, boundary: false, recoveryThreshold: 55, chargeSetup: true },
  { id: "charge-cold", code: "CHUT", name: "充电欠温", kind: "温度", unit: "℃", target: "温度 01", level: "一级", threshold: 0, trigger: -5, recover: 8, edge: 0.1, hold: 60, response: 3000, recovery: 3000, signal: "ChargeUnderTemperature", enabled: false, boundary: false, recoveryThreshold: 5, chargeSetup: true },
  { id: "mos", code: "MOS", name: "MOS 过温", kind: "温度", unit: "℃", target: "主充电 MOS 01", level: "一级", threshold: 85, trigger: 90, recover: 80, edge: 84.9, hold: 60, response: 3000, recovery: 3000, signal: "", enabled: false, boundary: false },
  { id: "charge", code: "OCC", name: "充电过流", kind: "电流", unit: "A", target: "总电流", level: "一级", threshold: 50, trigger: 55, recover: 45, edge: 49.999, hold: 60, response: 3000, recovery: 3000, signal: "", enabled: false, boundary: false, chargeSetup: true },
  { id: "discharge", code: "OCD", name: "放电过流", kind: "电流", unit: "A", target: "总电流", level: "一级", threshold: -100, trigger: -110, recover: -90, edge: -99.999, hold: 60, response: 3000, recovery: 3000, signal: "DischargeOverCurrent", enabled: false, boundary: false }
];
const demoTriggerTolerance = 200 * 2;
for (const item of groups) {
  const direction = ["UV", "CHUT", "OCD"].includes(item.code) ? -1 : 1;
  const step = { mV: 1, A: .001, "℃": .1 }[item.unit];
  item.recoveryThreshold ??= item.recover;
  item.recoveryEdge ??= Number((item.recoveryThreshold + direction * step).toFixed(3));
  item.recoveryHold = 60;
  item.recoveryBoundary ??= false;
  item.responseTolerance = demoTriggerTolerance;
  item.recoveryTolerance = -1;
  item.chargeSetup ??= false;
  item.chargeCurrent = 5;
}
const suite = { name: "BMS 基础保护验证", dbc: "Greenway_Matrix_Protocol.dbc", channel: "CAN1", deviation: 10, misses: 3 };
let selected = "ov", filter = "all", page = "workbench", lastRun = null;
const view = document.querySelector("#view");
const dialog = document.querySelector("#modal");
const statuses = {
  on: ["已启用", "on"], off: ["已关闭", ""], pending: ["待配置", "pending"],
  pass: ["通过", "on"], fail: ["失败", "fail"], unknown: ["无法判定", "pending"], skipped: ["未执行", ""]
};
const filters = { all: "全部", on: "已启用", off: "已关闭", pending: "待配置" };
const esc = value => String(value).replace(/[&<>"']/g, char => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[char]);
const icon = name => '<svg class="icon" aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">' + (window.LUCIDE?.[name] || "") + '</svg>';
const state = item => !item.signal ? "pending" : item.enabled ? "on" : "off";
const badge = key => '<span class="status ' + statuses[key][1] + '"><i></i>' + statuses[key][0] + '</span>';
const value = (item, field) => item[field] + ' ' + item.unit;
const boundaryCount = item => Number(Boolean(item.boundary)) + Number(Boolean(item.recoveryBoundary));
const timeWindow = (time, tolerance) => tolerance >= 0 ? Math.max(0, time - tolerance) + '–' + (time + tolerance) + ' ms' : '≤ ' + time + ' ms';
const currentValue = item => '+' + item.chargeCurrent + ' A';
const itemName = item => item.name + ' · ' + item.level;
const button = (label, attributes, iconName, extra = "") => '<button type="button" class="button ' + extra + '" ' + attributes + '>' + (iconName ? icon(iconName) : "") + label + '</button>';
const closeButton = () => button("", 'data-close title="关闭" aria-label="关闭"', "X", "icon-only");
const plan = () => groups.filter(item => item.enabled && item.signal);

document.querySelectorAll("[data-icon]").forEach(el => { if (el.dataset.icon) el.innerHTML = icon(el.dataset.icon); });

function toggle(name, attribute, checked, disabled = false) {
  return '<label class="switch-line"><input type="checkbox" role="switch" aria-label="' + esc(name) + '" ' + attribute + (checked ? " checked" : "") + (disabled ? " disabled" : "") + '></label>';
}

function phases(item) {
  return [
    ...(item.chargeSetup ? ["注入充电电流"] : []),
    ...(item.boundary ? ["触发边界"] : []),
    "保护触发",
    ...(item.recoveryBoundary ? ["恢复边界"] : []),
    "保护恢复",
    ...(item.chargeSetup ? ["取消电流注入"] : [])
  ];
}

function flow(items) {
  return '<div class="flow">' + items.map(label => '<span class="flow-step">' + esc(label) + '</span>').join(icon("ChevronRight")) + '</div>';
}

function metrics() {
  const cells = [
    ["已启用", groups.filter(p => state(p) === "on").length, "Check", "enabled"],
    ["已关闭", groups.filter(p => state(p) === "off").length, "Square", "off"],
    ["待配置", groups.filter(p => state(p) === "pending").length, "Settings2", "pending"],
    ["已启用边界阶段", plan().reduce((total, p) => total + boundaryCount(p), 0), "ChartNoAxesCombined", "edge"]
  ];
  return '<section class="surface metrics" aria-label="内置保护统计">' + cells.map(([label, count, glyph, type]) =>
    '<div class="metric ' + type + '"><div class="metric-icon">' + icon(glyph) + '</div><div><strong>' + count + '</strong><small>' + label + '</small></div></div>').join("") + '</section>';
}

function workbench() {
  const items = groups.filter(item => filter === "all" || state(item) === filter);
  const current = items.find(item => item.id === selected) || items[0];
  if (current) selected = current.id;
  return metrics() + '<div class="board"><section class="surface"><div class="panel-head"><div><h2>内置保护</h2><small>按保护级别独立启停</small></div>' +
    button('添加保护级别', 'data-add-level', "Plus") + '</div>' +
    '<div class="tabs" aria-label="状态筛选">' + Object.entries(filters).map(([key, label]) =>
      '<button class="tab' + (key === filter ? " active" : "") + '" data-filter="' + key + '" aria-pressed="' + (key === filter) + '">' + label + '<span class="count">' +
      groups.filter(p => key === "all" || state(p) === key).length + '</span></button>').join("") + '</div>' +
    '<table class="test-table"><colgroup><col style="width:30%"><col style="width:19%"><col style="width:24%"><col style="width:15%"><col style="width:12%"></colgroup>' +
    '<thead><tr><th>保护项目</th><th>状态</th><th>边界测试</th><th>运行</th><th><span class="hide-narrow">配置</span></th></tr></thead><tbody>' +
    (items.length ? items.map(item => {
      const pending = state(item) === "pending";
      return '<tr data-row="' + item.id + '" class="' + (item === current ? "selected" : "") + '"><td><button class="name-button" data-select="' + item.id + '">' + item.name +
        '</button><small class="row-meta">' + esc(item.level) + ' · ' + esc(item.target) + '</small></td><td>' + badge(state(item)) +
        '</td><td>' + (boundaryCount(item) ?
          '<span class="edge-value">' + (item.boundary ? '<small>触发 ' + value(item, "edge") + ' / ' + item.hold + ' s</small>' : '') +
          (item.recoveryBoundary ? '<small>恢复 ' + value(item, "recoveryEdge") + ' / ' + item.recoveryHold + ' s</small>' : '') +
          (!item.enabled ? '<small class="muted">随项目停用</small>' : '') + '</span>'
          : '<span class="muted">' + (pending ? '—' : '已关闭') + '</span>') +
        '</td><td>' + toggle(item.name + "运行", 'data-toggle="' + item.id + '"', item.enabled, pending) +
        '</td><td>' + button("", 'data-config="' + item.id + '" title="配置' + item.name + '" aria-label="配置' + item.name + '"', "Settings2", "icon-only") + '</td></tr>';
    }).join("") : '<tr><td colspan="5">没有符合该状态的保护项。</td></tr>') +
    '</tbody></table></section>' + inspect(current) + '</div>';
}

function inspect(item) {
  if (!item) return '<section class="surface empty">当前没有保护项。</section>';
  const edgeRow = (field, valueField, holdField, label, expected) =>
    '<div class="edge-inspector"><div class="title-line"><strong>' + label + '</strong>' +
    toggle(itemName(item) + label, 'data-boundary="' + field + '" data-edge="' + item.id + '"', item[field], !item.signal) + '</div>' +
    (item[field] ? '<small class="edge-value">' + value(item, valueField) + ' · ' + item[holdField] + ' 秒 · ' + expected + '</small>' :
      '<small class="muted">关闭</small>') + '</div>';
  return '<section class="surface" aria-label="保护项配置"><div class="details-top"><div><span class="detail-kicker mono">' + item.code + ' / 配置详情</span><h2>' + esc(itemName(item)) + '</h2></div>' + badge(state(item)) +
    '</div><div class="detail-body"><div class="detail-section"><div class="title-line"><h3>判定配置</h3>' + button('编辑', 'data-config="' + item.id + '"', "Pencil") + '</div><dl class="kv">' +
    '<dt>注入通道</dt><dd>' + esc(item.target) + '</dd><dt>判定信号</dt><dd class="mono">' + (item.signal || '未绑定') + '</dd>' +
    '<dt>工况注入</dt><dd>' + (item.chargeSetup ? '充电电流 ' + currentValue(item) + ' · 先确认' : '无') + '</dd></dl></div>' +
    '<div class="detail-section"><h3>注入与响应窗口</h3><dl class="kv"><dt>保护触发</dt><dd class="mono">' + value(item, "trigger") + ' · ' + timeWindow(item.response, item.responseTolerance) + '</dd>' +
    '<dt>保护恢复</dt><dd class="mono">' + value(item, "recover") + ' · ' + timeWindow(item.recovery, item.recoveryTolerance) + '</dd></dl></div>' +
    '<div class="detail-section"><h3>边界保持 <small class="muted">· 可独立启用</small></h3>' +
    edgeRow("boundary", "edge", "hold", "触发前不触发", "应保持未触发") +
    edgeRow("recoveryBoundary", "recoveryEdge", "recoveryHold", "恢复前不恢复", "应保持已触发") + '</div>' +
    '<div class="detail-section"><h3>执行顺序</h3>' + flow(phases(item)) + '</div></div></section>';
}

function render(focusSelector) {
  document.querySelector("#page-title").textContent = page === "results" ? "运行记录" : "集成保护测试";
  document.querySelectorAll("[data-page]").forEach(el => {
    el.classList.toggle("active", el.dataset.page === page);
    if (el.dataset.page === page) el.setAttribute("aria-current", "page"); else el.removeAttribute("aria-current");
  });
  document.querySelector("#suite-name").textContent = suite.name;
  document.querySelector("#dbc-name").textContent = suite.dbc;
  document.querySelector("#suite-channel").textContent = suite.channel;
  document.querySelector("#nav-channel").textContent = suite.channel + " · 500 kbit/s";
  document.querySelector("#run-count").textContent = plan().length;
  view.innerHTML = page === "workbench" ? workbench() : results();
  if (focusSelector) view.querySelector(focusSelector)?.focus({ preventScroll: true });
}

function openModal(title, body, footer, type = "") {
  dialog.dataset.type = type;
  dialog.innerHTML = '<header class="dialog-head"><h2 id="dialog-title">' + esc(title) + '</h2>' + closeButton() +
    '</header><div class="dialog-body">' + body + '</div><footer class="dialog-footer"><div class="dialog-actions">' + footer + '</div></footer>';
  if (!dialog.open) dialog.showModal();
}

const cancel = () => button("关闭", "data-close");
const save = form => '<button class="button primary" type="submit" form="' + form + '">' + icon("Save") + '应用</button>';
function field(label, name, content, type = "text", props = "") {
  return '<label>' + esc(label) + '<input name="' + name + '" type="' + type + '" value="' + esc(content) + '" required ' + props + '></label>';
}

function select(label, name, entries, active) {
  return '<label>' + esc(label) + '<select name="' + name + '">' + entries.map(([key, text]) =>
    '<option value="' + esc(key) + '"' + (key === active ? " selected" : "") + '>' + esc(text) + '</option>').join("") + '</select></label>';
}
const levels = ["一级", "二级", "三级", "四级", "五级", "六级"];
const choices = labels => labels.map(label => [label, label]);
const plainNumber = 'min="1" step="1"';
const toleranceInput = 'min="0" step="1"';
const timings = [["limit", "仅期限上限"], ["window", "期望时间 ± 误差"]];
function timingFields(label, prefix, time, tolerance) {
  const mode = tolerance < 0 ? "limit" : "window";
  return select(label + "判定模式", prefix + "Mode", timings, mode) +
    field(label + (mode === "window" ? "期望时间" : "期限") + "（ms）", prefix, time, "number", plainNumber) +
    field(label + "时间误差（ms）", prefix + "Tolerance", Math.max(0, tolerance), "number", toleranceInput + (mode === "limit" ? ' disabled' : ""));
}

function addLevel() {
  const family = groups.filter(item => !item.templateId);
  openModal("从内置模板添加保护级别",
    '<form id="level-form"><div class="field-grid">' +
    select("保护模板", "template", family.map(item => [item.id, item.name]), family.find(item => item.id === selected || groups.find(p => p.id === selected)?.templateId === item.id)?.id) +
    select("新增级别", "level", choices(levels), "二级") +
    '</div><div class="notice" id="level-error" hidden></div></form>', cancel() + save("level-form"));
}

function configure(item) {
  const targets = item.kind === "电压" ? ["单体 01", "单体 02", "单体 03"] : item.code === "MOS" ? ["主充电 MOS 01", "主放电 MOS 01", "PMOS 01"] : [item.target];
  const step = item.unit === "mV" ? "1" : item.unit === "A" ? ".001" : ".1";
  const stepAttr = 'step="' + step + '"';
  const family = groups.find(entry => entry.id === (item.templateId || item.id));
  const sensor = item.signal || family.signal || ({ mos: "MosOverTemperature", charge: "ChargeOverCurrent" })[family.id];
  const boundarySettings = (label, key, raw, seconds, hint) =>
    '<div class="title-line edge-heading"><strong>' + label + '</strong>' + toggle(label, 'name="' + key + '"', item[key]) +
    '</div><div class="field-grid">' + field("边界注入值（" + item.unit + "）", raw, item[raw], "number", stepAttr) +
    field("保持时间（秒）", seconds, item[seconds], "number", plainNumber) + '<small class="muted full">' + hint + '</small></div>';
  openModal(itemName(item) + " · 配置",
    '<form id="config-form" data-id="' + item.id + '">' +
    (!item.signal ? '<div class="notice">待配置：绑定判定信号后才能启用。</div>' : '') +
    '<h3>测试范围</h3><div class="field-grid">' + select("注入通道", "target", choices(targets), item.target) +
    select("DBC 判定信号", "signal", [["", "未绑定"], [sensor || item.code + "_Protection", (sensor || item.code + "_Protection") + "（示例）"]], item.signal) + '</div>' +
    '<details class="config-section"' + (item.chargeSetup ? ' open' : '') + '><summary>工况注入 · ' + (item.chargeSetup ? '充电电流 ' + currentValue(item) : '未启用') +
    '</summary><div class="title-line edge-heading"><strong>开始前注入充电电流</strong>' + toggle("开始前注入充电电流", 'name="chargeSetup"', item.chargeSetup) +
    '</div><div class="field-grid">' + field("充电电流（A）", "chargeCurrent", item.chargeCurrent, "number", 'min="0.001" step="0.001"' + (item.chargeSetup ? '' : ' disabled')) +
    '<small class="muted full">总电流 0x0501 · BMS 确认后开始保护测试 · 正常结束后取消此项注入</small></div></details>' +
    '<details class="config-section" open><summary>触发与恢复</summary><div class="field-grid">' +
    field("触发阈值（" + item.unit + "）", "threshold", item.threshold, "number", stepAttr) +
    field("触发注入值（" + item.unit + "）", "trigger", item.trigger, "number", stepAttr) +
    timingFields("触发", "response", item.response, item.responseTolerance) +
    field("触发判定值", "faultValue", item.faultValue ?? 1, "number", 'step="any"') + '</div><div class="field-grid">' +
    field("恢复阈值（" + item.unit + "）", "recoveryThreshold", item.recoveryThreshold, "number", stepAttr) +
    field("恢复注入值（" + item.unit + "）", "recover", item.recover, "number", stepAttr) +
    timingFields("恢复", "recovery", item.recovery, item.recoveryTolerance) +
    field("恢复判定值", "normalValue", item.normalValue ?? 0, "number", 'step="any"') + '</div></details>' +
    '<details class="config-section"><summary>边界保持 · ' + boundaryCount(item) + ' 阶段已选</summary>' +
    boundarySettings("触发前不触发", "boundary", "edge", "hold", "起点：边界注入确认 · 期待保护持续未触发") +
    boundarySettings("恢复前不恢复", "recoveryBoundary", "recoveryEdge", "recoveryHold", "起点：已确认保护触发后，恢复边界注入确认 · 期待保护持续已触发") +
    '</details></form>', cancel() + save("config-form"), "config");
}

function suiteSettings() {
  openModal("用例集设置", '<form id="suite-form"><h3>用例集与通信</h3><div class="field-grid">' +
    field("用例集名称", "name", suite.name, "text", 'maxlength="45"') +
    '<label>测试通道<select name="channel"><option>CAN1</option><option' + (suite.channel === "CAN2" ? " selected" : "") + '>CAN2</option></select></label>' +
    '<label class="full">DBC 绑定<input value="' + esc(suite.dbc) + '" disabled></label></div>' +
    '<h3>报文完整性</h3><div class="field-grid">' + field("周期允许偏差（%）", "deviation", suite.deviation, "number", 'min="0" max="100" step="1"') +
    field("连续超限次数", "misses", suite.misses, "number", 'min="1" step="1"') + '</div></form>', cancel() + save("suite-form"), "suite");
}

function previewRun() {
  const items = plan();
  const edges = items.reduce((total, item) => total + boundaryCount(item), 0);
  const scenarios = [["pass", "全部通过"]];
  if (items.some(item => item.boundary)) scenarios.push(["trigger-edge", "触发边界期间触发"]);
  if (items.some(item => item.recoveryBoundary)) scenarios.push(["recovery-edge", "恢复边界期间提前恢复"]);
  if (edges) scenarios.push(["missing", "边界保持期间报文缺失"]);
  if (items.some(item => item.chargeSetup)) scenarios.push(["charge-rejected", "充电电流注入未确认"]);
  if (items.some(item => (item.responseTolerance > 0 && item.response > item.responseTolerance) ||
    (item.recoveryTolerance > 0 && item.recovery > item.recoveryTolerance))) scenarios.push(["early", "响应早于允许窗口"]);
  const stagePlan = (item, stage) => {
    if (stage === "注入充电电流") return stage + ' · ' + currentValue(item) + ' · 等待 BMS 确认';
    if (stage === "取消电流注入") return stage + ' · 仅取消总电流';
    if (stage === "触发边界") return stage + ' · ' + value(item, "edge") + ' 保持 ' + item.hold + ' 秒';
    if (stage === "恢复边界") return stage + ' · ' + value(item, "recoveryEdge") + ' 保持 ' + item.recoveryHold + ' 秒';
    if (stage === "保护触发") return stage + ' · ' + value(item, "trigger") + ' · ' + timeWindow(item.response, item.responseTolerance);
    if (stage === "保护恢复") return stage + ' · ' + value(item, "recover") + ' · ' + timeWindow(item.recovery, item.recoveryTolerance);
    return stage;
  };
  openModal("预览本次运行",
    '<div class="notice">仅模拟 · 不发送 CAN 报文。保持及等待时长不按实时时间演示。</div>' +
    '<div class="title-line"><h3>' + items.length + ' 个项目 · ' + edges + ' 个边界阶段</h3><span class="mono muted">' + suite.channel + '</span></div>' +
    (items.length ? items.map((item, index) => '<div class="run-card"><strong>' + (index + 1) + '. ' + esc(itemName(item)) +
      '</strong><small class="row-meta">' + esc(item.target) + '</small>' +
      '<ol class="run-sequence">' + phases(item).map(stage => '<li>' + esc(stagePlan(item, stage)) + '</li>').join("") + '</ol></div>').join("") :
      '<p class="empty">没有启用的测试项目。</p>') +
    (scenarios.length > 1 ? '<div class="field-grid">' + select("模拟情景", "scenario", scenarios, "pass") + '</div>' : ''),
    cancel() + button("开始模拟", 'data-run' + (items.length ? "" : " disabled"), "Play", "primary"), "review");
}

function simulate() {
  const scenario = dialog.querySelector('[name="scenario"]')?.value || "pass";
  let stopped = false;
  const entries = plan().map(item => {
    const steps = phases(item).map(stage => {
      if (stopped) return { stage, state: "skipped", evidence: "未运行 · 无采样" };
      if (stage === "注入充电电流") {
        const failed = scenario === "charge-rejected";
        if (failed) stopped = true;
        return { stage, state: failed ? "fail" : "pass", evidence: currentValue(item) + (failed ? " · 演示：BMS 未确认，未执行后续温度或电流保护步骤" : " · 演示：BMS 已确认总电流注入") };
      }
      if (stage === "取消电流注入") {
        return { stage, state: "pass", evidence: "演示：BMS 已确认取消总电流覆盖，不影响其他参数" };
      }
      if (stage.endsWith("边界")) {
        const triggerSide = stage === "触发边界";
        const state = scenario === "missing" ? "unknown" : scenario === (triggerSide ? "trigger-edge" : "recovery-edge") ? "fail" : "pass";
        if (state !== "pass") stopped = true;
        const note = state === "unknown" ? "窗口内目标报文缺失，证据不完整" :
          state === "fail" ? (triggerSide ? "保持期间检测到保护触发" : "保持期间检测到保护提前恢复") :
          (triggerSide ? "窗口完整，保护持续未触发" : "窗口完整，保护持续已触发");
        return { stage, state, evidence: value(item, triggerSide ? "edge" : "recoveryEdge") + " · " +
          (triggerSide ? item.hold : item.recoveryHold) + " 秒窗口 · 演示采样：" + note };
      }
      if (stage === "保护触发" || stage === "保护恢复") {
        const triggerSide = stage === "保护触发";
        const time = triggerSide ? item.response : item.recovery;
        const tolerance = triggerSide ? item.responseTolerance : item.recoveryTolerance;
        const earlier = scenario === "early" && tolerance > 0 && time > tolerance;
        if (earlier) stopped = true;
        return { stage, state: earlier ? "fail" : "pass", evidence: value(item, triggerSide ? "trigger" : "recover") +
          " · 允许 " + timeWindow(time, tolerance) + " · 模拟响应 " + (earlier ? time - tolerance - 1 : time) +
          " ms" + (earlier ? "（过早）" : triggerSide ? "（已触发）" : "（已恢复）") };
      }
      return { stage, state: "unknown", evidence: "未知模拟阶段" };
    });
    return { name: itemName(item), steps, state: steps.find(step => step.state === "fail" || step.state === "unknown")?.state || steps[0].state };
  });
  lastRun = { entries, channel: suite.channel, name: suite.name, time: new Date() };
  dialog.close();
  page = "results";
  render();
}

function results() {
  if (!lastRun) return '<section class="surface history"><div class="panel-head"><h2>本次会话</h2></div><p class="empty">暂无模拟结果。</p></section>';
  return '<section class="surface history"><div class="panel-head"><div><h2>本次模拟结果</h2><small>' + esc(lastRun.name) + ' · ' + lastRun.channel + ' · ' +
    esc(lastRun.time.toLocaleTimeString("zh-CN")) + '</small></div>' + button("返回工作台", 'data-page="workbench"', "ChevronLeft") +
    '</div><div class="results">' + lastRun.entries.map((item, index) => '<details class="result-group"' + (index === 0 ? ' open' : '') +
    '><summary>' + esc(item.name) + badge(item.state) + '</summary>' + item.steps.map(step => '<div class="result-step"><strong>' + step.stage +
    '</strong> ' + badge(step.state) + '<small>' + esc(step.evidence) + '</small></div>').join("") + '</details>').join("") + '</div></section>';
}

document.addEventListener("click", event => {
  const action = event.target.closest("button");
  if (!action) {
    const row = event.target.closest("[data-row]");
    if (row && !event.target.closest("label,input")) { selected = row.dataset.row; render(); }
    return;
  }
  const { dataset } = action;
  if (dataset.page) { page = dataset.page; render(); }
  else if (dataset.filter) { filter = dataset.filter; render('[data-filter="' + filter + '"]'); }
  else if (dataset.select) { selected = dataset.select; render('[data-select="' + selected + '"]'); }
  else if (dataset.config) { selected = dataset.config; configure(groups.find(item => item.id === selected)); }
  else if (action.hasAttribute("data-add-level")) addLevel();
  else if (dataset.dialog === "suite") suiteSettings();
  else if (dataset.dialog === "review") previewRun();
  else if (action.hasAttribute("data-run")) simulate();
  else if (action.hasAttribute("data-close")) dialog.close();
});

document.addEventListener("change", event => {
  const { dataset, checked, name, value: fieldValue, form } = event.target;
  if (form && name === "chargeSetup") {
    form.elements.chargeCurrent.disabled = !checked;
    return;
  }
  if (form && (name === "responseMode" || name === "recoveryMode")) {
    const duration = name.slice(0, -4);
    form.elements[duration + "Tolerance"].disabled = fieldValue !== "window";
    return;
  }
  const id = dataset.toggle || dataset.edge;
  if (id) {
    const item = groups.find(entry => entry.id === id);
    if (dataset.toggle) item.enabled = checked; else item[dataset.boundary] = checked;
    render(dataset.toggle ? '[data-toggle="' + id + '"]' : '[data-edge="' + id + '"][data-boundary="' + dataset.boundary + '"]');
  }
});

document.addEventListener("submit", event => {
  event.preventDefault();
  const form = event.target;
  const data = new FormData(form);
  const read = name => String(data.get(name) || "").trim();
  const tolerance = phase => read(phase + "Mode") === "window" ? Number(read(phase + "Tolerance")) : -1;
  if (form.id === "level-form") {
    const template = groups.find(item => item.id === read("template"));
    const level = read("level");
    if (groups.some(item => (item.templateId || item.id) === template.id && item.level === level)) {
      const error = form.querySelector("#level-error");
      error.textContent = template.name + " " + level + "已存在。";
      error.hidden = false;
      return;
    }
    const item = { ...template, templateId: template.id, id: template.id + "-" + (levels.indexOf(level) + 1),
      level, enabled: false, signal: "", boundary: false, recoveryBoundary: false, responseTolerance: demoTriggerTolerance };
    const last = groups.findLastIndex(entry => (entry.templateId || entry.id) === template.id);
    groups.splice(last + 1, 0, item);
    filter = "all";
    selected = item.id;
    render();
    configure(item);
    return;
  } else if (form.id === "config-form") {
    const item = groups.find(entry => entry.id === form.dataset.id);
    for (const name of ["target", "signal"]) item[name] = read(name);
    for (const name of ["threshold", "trigger", "recover", "edge", "hold", "response", "recovery", "recoveryThreshold",
      "recoveryEdge", "recoveryHold", "faultValue", "normalValue"]) item[name] = Number(read(name));
    item.chargeSetup = data.has("chargeSetup");
    if (item.chargeSetup) item.chargeCurrent = Number(read("chargeCurrent"));
    item.responseTolerance = tolerance("response");
    item.recoveryTolerance = tolerance("recovery");
    item.boundary = data.has("boundary");
    item.recoveryBoundary = data.has("recoveryBoundary");
    if (!item.signal) item.enabled = false;
  } else if (form.id === "suite-form") {
    if (read("name")) suite.name = read("name");
    suite.channel = read("channel");
    suite.deviation = Number(read("deviation"));
    suite.misses = Number(read("misses"));
  }
  dialog.close();
  render();
});

render();
