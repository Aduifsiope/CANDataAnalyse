// Throwaway selector study. Dictionary: CAN-INJ-001/V1.4 + current application's 0/1 external-signal rule.
const groups = [
  { key: 'cell', name: '单体电压', icon: 'Activity' },
  { key: 'temperature', name: '温度', icon: 'MoveVertical' },
  { key: 'external', name: '外部原始信号', icon: 'CircleDot' },
  { key: 'state', name: '电池状态', icon: 'TableProperties' },
  { key: 'current', name: '总电流', icon: 'MoveHorizontal' },
  { key: 'command', name: '专用命令', icon: 'Settings2' }
];
const dictionary = [];
function parameter(id, group, name, key, unit, resolution, encoding, scope, extra = {}) {
  dictionary.push({ id, hex: `0x${id.toString(16).toUpperCase().padStart(4, '0')}`, group, name, key, unit, resolution, encoding, scope, operations: '设置 / 取消', ...extra });
}
for (let i = 1; i <= 30; i++) parameter(0x100 + i, 'cell', `单体电压 ${i}`, `CellVoltage${i}`, 'mV', '1 mV', 'uint32 · 小端', `仅第 ${i} 节单体电压`, { channel: i });
for (let i = 1; i <= 10; i++) parameter(0x200 + i, 'temperature', `温度 ${i}`, `Temperature${i}`, '℃', '0.1 ℃', 'int32 · 小端', `仅第 ${i} 路温度`, { channel: i });
for (let i = 1; i <= 10; i++) parameter(0x300 + i, 'external', `外部原始信号 ${i}`, `ExternalRaw${i}`, '无', '仅 0 / 1', '4 字节原始值', `仅第 ${i} 路外部信号`, { channel: i, note: '当前软件限定输入 0 或 1；按四字节小端发送，不分配具体业务信号名称。' });
[
  ['SOC', 'SOC', '%', '0.1 %'], ['SOH', 'SOH', '%', '0.1 %'], ['循环次数', 'CycleCount', '次', '1 次'],
  ['剩余容量', 'RemainingCapacity', 'mAh', '1 mAh'], ['满充容量', 'FullChargeCapacity', 'mAh', '1 mAh'],
  ['设计容量', 'DesignCapacity', 'mAh', '1 mAh'], ['累计充电容量', 'AccumulatedChargeCapacity', 'mAh', '1 mAh'],
  ['累计放电容量', 'AccumulatedDischargeCapacity', 'mAh', '1 mAh']
].forEach(([name, key, unit, resolution], index) => parameter(0x401 + index, 'state', name, key, unit, resolution, 'uint32 · 小端', `仅${name}`));
parameter(0x501, 'current', '总电流', 'PackCurrent', 'A', '0.001 A（1 mA）', 'int32 · 小端', '电池包电流', { note: '充电为正，放电为负。' });
parameter(0xfffe, 'command', '全部单体电压', 'AllCellVoltages', 'mV', '1 mV', 'uint32 · 小端', '全部已配置的有效单体电压通道', { operations: '仅设置', command: true, note: '单条命令设置全部有效单体电压；不改变温度、外部信号、电池状态和电流。取消单节使用对应单体编号。' });
parameter(0xffff, 'command', '全部清除注入', 'ClearAll', '无需数值', '不适用', '值字段固定为 0', 'BMS 内全部注入覆盖', { operations: '仅全部清除', command: true, clear: true, note: '包括当前上位机未记录的注入覆盖；成功后各参数恢复正常数据来源。' });
const variants = {
  A: { name: 'A · 分类列表', description: '沿用信号弹窗的三栏结构：类别 → 参数 → 属性。' },
  B: { name: 'B · 编号网格', description: '单体和温度按编号平铺，减少逐行寻找。' },
  C: { name: 'C · 搜索总表', description: '名称、编号、单位和操作在同一张表中对照。' }
};
const get = id => dictionary.find(item => item.id === Number(id));
const groupName = key => groups.find(group => group.key === key)?.name || '';
const e = value => String(value ?? '').replace(/[&<>"']/g, value => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[value]));
const icon = name => `<svg class="icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${LUCIDE[name] || LUCIDE.Info}</svg>`;
const identity = item => `${item.name} (${item.hex})`;
let variant = new URLSearchParams(location.search).get('variant') || 'A';
if (!variants[variant]) variant = 'A';
let applied = 0x101, candidate = applied, category = 'cell', query = '';
let visible = [], selectedGroup = 'all', lastClick = { id: null, time: 0 };
const overlay = document.querySelector('#overlay');
function filtered() {
  const terms = query.trim().toLowerCase().split(/\s+/).filter(Boolean);
  return dictionary.filter(item => terms.every(term => `${item.name} ${item.key} ${item.hex} ${item.id} ${groupName(item.group)} ${item.clear ? '清空 取消 全清' : ''} ${item.id === 0xfffe ? '一键 批量 全部 单节' : ''}`.toLowerCase().includes(term)));
}
function chip(item) { return `<span class="type-chip ${item.command ? 'command' : ''} ${item.clear ? 'clear' : ''}">${item.command ? icon(item.clear ? 'ListX' : 'TableProperties') : ''}${item.command ? '专用命令' : groupName(item.group)}</span>`; }
function inspector(item) {
  if (!item) return '<aside class="parameter-inspector"><div class="empty">没有匹配的参数</div></aside>';
  const fields = [['参数编号', item.hex], ['显示单位', item.unit], ['分辨率', item.resolution], ['编码类型', item.encoding], ['可用操作', item.operations]];
  return `<aside class="parameter-inspector">${chip(item)}<h2>${e(item.name)}</h2><div class="parameter-code">${item.hex} · ${e(item.key)}</div><dl>${fields.map(([label, value]) => `<dt>${label}</dt><dd>${e(value)}</dd>`).join('')}</dl><h3>作用范围</h3><p>${e(item.scope)}</p>${item.note ? `<h3>${item.clear ? '清除范围' : '参数约束'}</h3><p>${e(item.note)}</p>` : ''}${item.command ? `<div class="scope-warning">${item.clear ? '这是全部清除命令，不是取消某一个参数。' : '这是一次设置全部有效单体电压的命令，不是单节设置。'}</div>` : ''}</aside>`;
}
function row(item) {
  return `<button class="parameter-row ${candidate === item.id ? 'selected' : ''}" data-param="${item.id}" role="option" aria-selected="${candidate === item.id}" title="${e(identity(item))}"><span class="radio-dot"></span><span class="row-main"><strong>${e(item.name)}</strong><small>${e(item.key)}${item.command ? ` · ${item.operations}` : ''}</small></span><span class="parameter-id">${item.hex}</span><span class="row-unit">${e(item.unit)}</span></button>`;
}
function VariantA(results) {
  const availableGroups = groups.filter(group => results.some(item => item.group === group.key));
  if (!availableGroups.some(group => group.key === category)) category = availableGroups[0]?.key;
  visible = results.filter(item => item.group === category);
  if (!visible.some(item => item.id === candidate)) candidate = visible[0]?.id ?? null;
  return `<aside class="category-pane"><div class="section-label">参数类别</div><div class="category-list">${groups.map(group => {
    const count = results.filter(item => item.group === group.key).length;
    return `<button data-category="${group.key}" class="category-button ${category === group.key ? 'selected' : ''} ${group.key === 'command' ? 'command-category' : ''}" ${count ? '' : 'disabled'}>${icon(group.icon)}<span>${group.name}</span><span class="category-count">${count}</span></button>`;
  }).join('')}</div></aside><section class="parameter-area"><div class="pane-heading"><strong>${groupName(category) || '参数'}</strong><small>${visible.length} 项${category === 'command' ? ' · 作用于多个注入覆盖' : ''}</small></div><div class="parameter-list" role="listbox" aria-label="注入参数列表">${visible.map(row).join('') || '<div class="empty">没有匹配的参数</div>'}</div></section>${inspector(get(candidate))}`;
}
function tile(item) {
  return `<button class="number-tile ${item.channel ? '' : 'named-tile'} ${candidate === item.id ? 'selected' : ''}" data-param="${item.id}" title="${e(identity(item))}" aria-label="${e(identity(item))}" aria-pressed="${candidate === item.id}">${candidate === item.id ? icon('Check') : ''}<b>${item.channel ? String(item.channel).padStart(2, '0') : e(item.name)}</b><span>${item.hex}${item.channel ? '' : ` · ${e(item.unit)}`}</span></button>`;
}
function VariantB(results) {
  if (!results.some(item => item.group === category)) category = results[0]?.group;
  visible = results.filter(item => item.group === category);
  if (!visible.some(item => item.id === candidate)) candidate = visible[0]?.id ?? null;
  return `<section class="matrix-body"><nav class="group-tabs" aria-label="注入参数类别">${groups.map(group => {
    const count = results.filter(item => item.group === group.key).length;
    return `<button data-category="${group.key}" class="${category === group.key ? 'selected' : ''}" ${count ? '' : 'disabled'}>${group.name}<small>${count}</small></button>`;
  }).join('')}</nav><div class="matrix-content"><section class="number-area"><div class="matrix-heading">${groupName(category) || '参数'}${['cell', 'temperature', 'external'].includes(category) ? ' · 通道编号' : ''}</div><div class="number-grid">${visible.map(tile).join('')}</div>${visible.length ? '' : '<div class="empty">没有匹配的参数</div>'}</section>${inspector(get(candidate))}</div></section>`;
}
function VariantC(results) {
  visible = selectedGroup === 'all' ? results : results.filter(item => item.group === selectedGroup);
  if (!visible.some(item => item.id === candidate)) candidate = visible[0]?.id ?? null;
  const item = get(candidate);
  return `<section class="catalog-body"><div class="table-total">${visible.length} 项 · 单选</div><div class="catalog-scroll"><table class="catalog-table"><colgroup><col style="width:29%"><col style="width:15%"><col style="width:17%"><col style="width:13%"><col style="width:26%"></colgroup><thead><tr><th>注入参数</th><th>参数编号</th><th>类别</th><th>单位</th><th>可用操作</th></tr></thead><tbody>${visible.map(item => `<tr data-param="${item.id}" class="${candidate === item.id ? 'selected' : ''}" aria-selected="${candidate === item.id}"><td class="table-name">${e(item.name)}</td><td class="table-id">${item.hex}</td><td>${groupName(item.group)}</td><td>${e(item.unit)}</td><td>${item.operations}</td></tr>`).join('')}</tbody></table>${visible.length ? '' : '<div class="empty">没有匹配的参数</div>'}</div><div class="catalog-summary">${item ? `${chip(item)}<strong>${identity(item)}</strong><span class="compact-description">${e(item.scope)}<br>${e(item.command ? item.note : `分辨率 ${item.resolution} · ${item.encoding}${item.note ? ` · ${item.note}` : ''}`)}</span>` : '尚未选择参数'}</div></section>`;
}
function render(options = {}) {
  const focused = document.activeElement?.id === 'search';
  const caret = focused ? document.activeElement.selectionStart : null;
  const scrolls = {};
  if (options.keepScroll) overlay.querySelectorAll('.parameter-list,.number-area,.catalog-scroll,.parameter-inspector').forEach(element => scrolls[element.className] = element.scrollTop);
  const results = filtered();
  const content = ({ A: VariantA, B: VariantB, C: VariantC })[variant](results);
  const item = get(candidate);
  overlay.innerHTML = `<section class="dialog injection-${variant}" role="dialog" aria-modal="true" aria-labelledby="picker-title"><header class="dialog-header"><span class="heading-icon">${icon('Settings2')}</span><div><h1 id="picker-title">选择注入参数</h1><p>CAN-INJ-001 / V1.4 · 59 个参数 · 2 个专用命令</p></div><button class="close-button" id="close-picker" title="关闭" aria-label="关闭">${icon('X')}</button></header><div class="searchbar"><div class="search-box">${icon('FileSearch')}<input id="search" aria-label="搜索注入参数" placeholder="搜索参数名称、编号或关键词，如 单体电压 12 / 0x010C" value="${e(query)}" autocomplete="off"><button id="clear-search" title="清空搜索" aria-label="清空搜索">${icon('X')}</button></div>${variant === 'C' ? `<select id="category-filter" aria-label="参数类别"><option value="all">全部类别</option>${groups.map(group => `<option value="${group.key}" ${selectedGroup === group.key ? 'selected' : ''}>${group.name}</option>`).join('')}</select>` : '<span class="selection-hint">单选参数</span>'}</div><div class="dialog-body">${content}</div><footer class="dialog-footer selection-footer"><div class="selected-summary"><span>待选参数</span><strong>${item ? e(identity(item)) : '尚未选择'}</strong><small>${item ? `${item.operations} · ${e(item.unit)} · ${e(item.scope)}` : '请调整搜索条件'}</small></div><button id="cancel">取消</button><button id="confirm" class="primary" ${item ? '' : 'disabled'}>${icon('Check')}使用此参数</button></footer></section>`;
  overlay.querySelector('#close-picker').onclick = cancel;
  overlay.querySelector('#cancel').onclick = cancel;
  overlay.querySelector('#confirm').onclick = confirm;
  overlay.querySelector('#search').oninput = event => { query = event.target.value; render(); };
  overlay.querySelector('#clear-search').onclick = () => { query = ''; render(); overlay.querySelector('#search').focus(); };
  overlay.querySelector('#category-filter')?.addEventListener('change', event => { selectedGroup = event.target.value; render(); });
  overlay.querySelectorAll('[data-category]').forEach(button => { button.onclick = () => { category = button.dataset.category; candidate = null; render(); }; });
  overlay.querySelectorAll('[data-param]').forEach(element => { element.onclick = () => {
    candidate = Number(element.dataset.param); const now = performance.now();
    const double = lastClick.id === candidate && now - lastClick.time < 350;
    lastClick = { id: candidate, time: now };
    if (double) confirm(); else render({ keepScroll: true });
  }; });
  Object.entries(scrolls).forEach(([className, top]) => { const element = overlay.getElementsByClassName(className)[0]; if (element) element.scrollTop = top; });
  if (focused) { const input = overlay.querySelector('#search'); input.focus(); input.setSelectionRange(caret, caret); }
  if (options.reveal) overlay.querySelector(`[data-param="${candidate}"]`)?.scrollIntoView({ block: 'nearest' });
}
function open() {
  candidate = applied; category = get(applied).group; query = ''; selectedGroup = 'all'; lastClick = { id: null, time: 0 };
  overlay.classList.remove('closed'); render({ reveal: true }); overlay.querySelector('#search').focus();
}
function cancel() { overlay.classList.add('closed'); document.querySelector('#open-picker').focus(); }
function confirm() {
  if (!get(candidate)) return;
  const changed = candidate !== applied; applied = candidate;
  updateHost(changed); cancel();
  document.querySelector('#applied-note').textContent = `已选择 ${identity(get(applied))}。尚未发送任何命令。`;
}
function updateHost(changed = false) {
  const item = get(applied); const operation = document.querySelector('#host-operation'); const value = document.querySelector('#host-value');
  document.querySelector('#applied-parameter').textContent = identity(item);
  document.querySelector('#step-parameter').textContent = identity(item);
  document.querySelector('#host-unit').textContent = item.unit === '无' ? '' : item.unit;
  operation.innerHTML = item.clear ? '<option value="clear">全部清除注入</option>' : item.command ? '<option value="set">设置全部单体电压</option>' : '<option value="set">设置注入</option><option value="cancel">取消该参数注入</option>';
  operation.disabled = item.command;
  if (changed) value.value = '';
  value.placeholder = item.group === 'cell' || item.id === 0xfffe ? '例如 3600' : item.group === 'current' ? '例如 -10' : item.group === 'temperature' ? '例如 -10.0' : '';
  document.querySelector('#host-external').hidden = item.group !== 'external'; value.hidden = item.group === 'external';
  updateHostValue();
}
function updateHostValue() {
  const item = get(applied); const operation = document.querySelector('#host-operation').value;
  document.querySelector('#host-value-row').hidden = operation === 'clear' || operation === 'cancel';
  document.querySelector('#step-value').textContent = operation === 'clear' ? '全部清除' : operation === 'cancel' ? '取消注入' : item.group === 'external' ? document.querySelector('#host-external').value : `${document.querySelector('#host-value').value || '--'} ${item.unit}`;
}
function switchVariant(value) {
  variant = value; const url = new URL(location.href); url.searchParams.set('variant', value); history.replaceState(null, '', url);
  document.querySelector('#variant-label').textContent = variants[value].name;
  document.querySelector('#variant-description').textContent = variants[value].description;
  document.querySelectorAll('[data-variant]').forEach(button => button.classList.toggle('active', button.dataset.variant === value)); open();
}
function cycle(step) { switchVariant(['A', 'B', 'C'][(['A', 'B', 'C'].indexOf(variant) + step + 3) % 3]); }
document.querySelector('#open-picker').onclick = open;
document.querySelector('#host-operation').onchange = updateHostValue;
document.querySelector('#host-value').oninput = updateHostValue;
document.querySelector('#host-external').onchange = updateHostValue;
document.querySelector('#previous').innerHTML = icon('ChevronLeft'); document.querySelector('#previous').onclick = () => cycle(-1);
document.querySelector('#next').innerHTML = icon('ChevronRight'); document.querySelector('#next').onclick = () => cycle(1);
document.querySelectorAll('[data-variant]').forEach(button => { button.onclick = () => switchVariant(button.dataset.variant); });
document.addEventListener('keydown', event => {
  const editing = event.target.matches('input,select,textarea,[contenteditable]');
  if (!editing && ['ArrowLeft', 'ArrowRight'].includes(event.key)) { event.preventDefault(); cycle(event.key === 'ArrowLeft' ? -1 : 1); return; }
  if (overlay.classList.contains('closed')) return;
  if (event.key === 'Escape') { event.preventDefault(); cancel(); }
  if (event.key === 'Enter' && event.target.id === 'search') { event.preventDefault(); confirm(); }
  if (['ArrowDown', 'ArrowUp'].includes(event.key) && !event.target.matches('select')) {
    event.preventDefault(); const index = visible.findIndex(item => item.id === candidate);
    const next = visible[Math.min(Math.max(index + (event.key === 'ArrowDown' ? 1 : -1), 0), visible.length - 1)];
    if (next) { candidate = next.id; render({ keepScroll: true, reveal: true }); }
  }
  if (event.key === 'Tab') {
    const elements = [...overlay.querySelectorAll('button:not(:disabled),input,select')]; const first = elements[0], last = elements[elements.length - 1];
    if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
    else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
  }
});
document.querySelectorAll('[data-icon]').forEach(element => { element.innerHTML = icon(element.dataset.icon); });
updateHost(); switchVariant(variant);
