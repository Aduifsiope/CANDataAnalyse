// Throwaway interaction study: three alternatives for one DBC signal selection.
const messages = DBC_DATA.messages;
const signals = messages.flatMap(message => message.signals.map(signal => ({ ...signal, message })));
const byKey = key => signals.find(signal => signal.key === key);
const variants = {
  A: { name: 'A · 按报文浏览', description: '报文在左，信号在右；适合明确知道 CAN ID 的情况。' },
  B: { name: 'B · 全局搜索表', description: '所有信号同表对比；适合按名称查找、核对同名信号。' },
  C: { name: 'C · 快捷选择', description: '最近使用与常用优先；适合反复配置一小组信号。' }
};
let variant = variants[new URLSearchParams(location.search).get('variant')] ? new URLSearchParams(location.search).get('variant') : 'A';
let applied = '769:BMS_ErrorCode';
let pending = applied;
let messageId = 769;
let query = '';
let node = '';
let kind = '';
let quickTab = 'recent';
let recent = ['769:BMS_ErrorCode', '513:BMS_ChargeMosStatus', '257:BMS_PackVoltage', '785:BMS_ErrorCode', '257:BMS_Current'];
const favorites = new Set(['769:BMS_ErrorCode', '513:BMS_ChargeMosStatus', '257:BMS_PackVoltage']);
let visibleSignals = [];
let lastClicked = { key: null, time: 0 };
const overlay = document.querySelector('#overlay');
const escapeHtml = value => String(value ?? '').replace(/[&<>"']/g, value => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[value]));
const icon = name => `<svg class="icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${window.LUCIDE[name] || window.LUCIDE.FileSearch}</svg>`;
const typeName = signal => signal.values.length ? '枚举' : '数值';
const path = signal => `${signal.message.hex} / ${signal.message.name} / ${signal.name}`;
function icons(root = document) {
  root.querySelectorAll('[data-icon]').forEach(element => { element.innerHTML = icon(element.dataset.icon); });
}
function highlighted(value) {
  const safe = escapeHtml(value);
  if (!query.trim()) return safe;
  const words = query.trim().split(/\s+/).map(escapeHtml).filter(word => /[a-z0-9_]/i.test(word));
  if (!words.length) return safe;
  return safe.replace(new RegExp(words.map(word => word.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|'), 'ig'), match => `<mark>${match}</mark>`);
}
function alias(signal) {
  let result = '';
  if (/Voltage|Cell_/.test(signal.name)) result += ' 电压 单体 单节';
  if (/Current/.test(signal.name)) result += ' 电流';
  if (/Error|Fault|Warning/.test(signal.name)) result += ' 故障 告警 报警';
  if (/Temperature|Temp/.test(signal.name)) result += ' 温度';
  if (/Mos|Status|State/.test(signal.name)) result += ' 状态 开关';
  if (/SOC|Capacity/.test(signal.name)) result += ' 电量 容量';
  return result;
}
function filtered() {
  const terms = query.toLowerCase().trim().split(/\s+/).filter(Boolean);
  return signals.filter(signal => (!node || signal.message.node === node) && (!kind || typeName(signal) === kind)
    && terms.every(term => `${signal.name} ${signal.message.name} ${signal.message.hex} ${signal.message.id} ${signal.message.node} ${alias(signal)}`.toLowerCase().includes(term)));
}
function searchbar() {
  const nodes = [...new Set(messages.map(message => message.node))];
  return `<div class="searchbar"><div class="search-box">${icon('FileSearch')}<input id="search" aria-label="搜索信号" placeholder="搜索 CAN ID、报文名或信号名" value="${escapeHtml(query)}" autocomplete="off"><button id="clear-search" title="清空搜索" aria-label="清空搜索">${icon('X')}</button></div><select id="node-filter" aria-label="发送节点"><option value="">全部发送节点</option>${nodes.map(value => `<option ${node === value ? 'selected' : ''}>${escapeHtml(value)}</option>`).join('')}</select><select id="kind-filter" aria-label="信号类型"><option value="">全部类型</option>${['枚举', '数值'].map(value => `<option ${kind === value ? 'selected' : ''}>${value}</option>`).join('')}</select></div>`;
}
function details(signal) {
  if (!signal) return '<aside class="inspector"><div class="empty">没有匹配的信号</div></aside>';
  const m = signal.message;
  const fields = [['CAN ID', `${m.hex}（${m.id}）`], ['发送节点', m.node], ['报文周期', m.cycle ? `${m.cycle} ms` : '未定义'], ['单位', signal.unit || '无'], ['物理范围', `${signal.min} ~ ${signal.max}`], ['起始位 / 长度', `${signal.start} / ${signal.length} bit`], ['字节序', signal.endian === '1' ? 'Intel' : 'Motorola'], ['数值类型', signal.signed ? '有符号' : '无符号'], ['系数 / 偏移', `${signal.factor} / ${signal.offset}`]];
  const bits = new Set();
  let bit = signal.start;
  for (let i = 0; i < signal.length; i++) { bits.add(bit); bit = signal.endian === '1' ? bit + 1 : bit % 8 === 0 ? bit + 15 : bit - 1; }
  return `<aside class="inspector"><h2>${escapeHtml(signal.name)}</h2><div class="subtitle">${escapeHtml(m.name)}</div><dl>${fields.map(([label, value]) => `<dt>${label}</dt><dd>${escapeHtml(value)}</dd>`).join('')}</dl>${signal.values.length ? `<h3>枚举定义</h3>${signal.values.map(value => `<div class="enum-row"><b>${escapeHtml(value.raw)}</b>${escapeHtml(value.text)}</div>`).join('')}` : ''}<h3>报文位分布</h3><div class="bit-grid">${Array.from({ length: m.bytes * 8 }, (_, index) => { const bitIndex = Math.floor(index / 8) * 8 + 7 - index % 8; return `<span class="${bits.has(bitIndex) ? 'filled' : ''}">${bitIndex}</span>`; }).join('')}</div>${favoriteButton(signal)}</aside>`;
}
function favoriteButton(signal) {
  return `<button class="favorite-button" data-favorite="${signal.key}">${icon(favorites.has(signal.key) ? 'Check' : 'Plus')}${favorites.has(signal.key) ? '已加入常用' : '加入常用'}</button>`;
}
function signalRow(signal, showMessage = false) {
  return `<button class="signal-row ${signal.key === pending ? 'selected' : ''}" data-signal="${signal.key}" role="option" aria-selected="${signal.key === pending}"><span class="radio-dot"></span><span class="signal-primary">${highlighted(signal.name)}<small>${showMessage ? `${highlighted(signal.message.hex)} / ${highlighted(signal.message.name)}` : `${signal.start} | ${signal.length} bit · ${signal.endian === '1' ? 'Intel' : 'Motorola'}`}</small></span><span class="signal-meta">${escapeHtml(signal.unit)}<span class="badge">${showMessage ? escapeHtml(signal.message.node) : typeName(signal)}</span></span></button>`;
}
function VariantA(results) {
  const available = messages.filter(message => results.some(signal => signal.message.id === message.id));
  if (!available.some(message => message.id === messageId)) messageId = available[0]?.id ?? null;
  const message = messages.find(message => message.id === messageId);
  visibleSignals = results.filter(signal => signal.message.id === messageId);
  if (!visibleSignals.some(signal => signal.key === pending)) pending = visibleSignals[0]?.key ?? null;
  return `<aside class="messages"><div class="section-label"><span>CAN 报文</span><span>${available.length} 项</span></div><div class="message-list">${available.map(message => `<button class="message-button ${message.id === messageId ? 'selected' : ''}" data-message="${message.id}"><span class="message-top"><span class="can-id">${highlighted(message.hex)}</span><span class="badge">${escapeHtml(message.node)}</span><span class="message-count">${results.filter(signal => signal.message.id === message.id).length} 信号</span></span><span class="message-name">${highlighted(message.name)}</span></button>`).join('') || '<div class="empty">无匹配报文</div>'}</div></aside><section class="signals-pane"><div class="pane-heading"><strong>${message ? escapeHtml(message.name) : '信号'}</strong><small>${message ? `${message.hex} · ${message.bytes} 字节 · ${message.cycle || '--'} ms` : '请调整搜索条件'}</small></div><div class="signal-list" role="listbox" aria-label="报文中的信号">${visibleSignals.map(signal => signalRow(signal)).join('') || '<div class="empty">没有匹配的信号</div>'}</div></section>${details(byKey(pending))}`;
}
function VariantB(results) {
  visibleSignals = results;
  if (!results.some(signal => signal.key === pending)) pending = results[0]?.key ?? null;
  return `<section class="table-area"><div class="table-count">${results.length} 个信号 · ${new Set(results.map(signal => signal.message.id)).size} 个报文</div><div class="table-scroll"><table class="data-table"><colgroup><col style="width:33%"><col style="width:12%"><col class="col-message" style="width:30%"><col class="col-node" style="width:13%"><col style="width:12%"></colgroup><thead><tr><th>信号名称</th><th>CAN ID</th><th>所属报文</th><th>发送节点</th><th>单位</th></tr></thead><tbody>${results.map(signal => `<tr class="data-row ${pending === signal.key ? 'selected' : ''}" data-signal="${signal.key}" aria-selected="${pending === signal.key}"><td>${highlighted(signal.name)}</td><td>${highlighted(signal.message.hex)}</td><td>${highlighted(signal.message.name)}</td><td>${highlighted(signal.message.node)}</td><td>${escapeHtml(signal.unit) || '<span class="badge">' + typeName(signal) + '</span>'}</td></tr>`).join('')}</tbody></table>${results.length ? '' : '<div class="empty">没有匹配的信号<br>尝试其他 CAN ID 或信号名称</div>'}</div></section>${details(byKey(pending))}`;
}
function VariantC(results) {
  const tabs = [['recent', '最近使用'], ['favorite', `常用信号 ${favorites.size}`], ['all', '全部信号']];
  const keys = quickTab === 'recent' ? recent : [...favorites];
  visibleSignals = query.trim() || quickTab === 'all' ? results : keys.map(byKey).filter(signal => results.includes(signal));
  if (!visibleSignals.some(signal => signal.key === pending)) pending = visibleSignals[0]?.key ?? null;
  const selected = byKey(pending);
  const label = query.trim() ? `搜索结果 · ${visibleSignals.length} 项` : quickTab === 'recent' ? '最近选择的信号' : quickTab === 'favorite' ? '常用信号' : `全部信号 · ${visibleSignals.length} 项`;
  return `<section class="quick-body"><div class="quick-tabs">${tabs.map(([key, text]) => `<button data-quick="${key}" class="${quickTab === key ? 'active' : ''}">${key === 'recent' ? icon('History') : key === 'favorite' ? icon('ClipboardCheck') : icon('ListChecks')}${text}</button>`).join('')}</div><div class="quick-list" role="listbox" aria-label="快捷信号列表"><div class="group-heading">${label}</div>${visibleSignals.map(signal => signalRow(signal, true)).join('') || '<div class="empty">没有可选信号</div>'}</div><div class="quick-selection">${selected ? `<span>CAN ID <b>${selected.message.hex}</b></span><span>周期 <b>${selected.message.cycle || '--'} ms</b></span><span>单位 <b>${escapeHtml(selected.unit) || '无'}</b></span><span>类型 <b>${typeName(selected)} · ${selected.length} bit</b></span><button data-favorite="${selected.key}">${icon(favorites.has(selected.key) ? 'Check' : 'Plus')}${favorites.has(selected.key) ? '已加入常用' : '加入常用'}</button>` : '尚未选择信号'}</div></section>`;
}
function render(options = {}) {
  const searchFocused = document.activeElement?.id === 'search';
  const caret = searchFocused ? document.activeElement.selectionStart : null;
  const scrolls = {};
  if (options.keepScroll) overlay.querySelectorAll('.message-list,.signal-list,.table-scroll,.quick-list,.inspector').forEach(element => { scrolls[element.className] = element.scrollTop; });
  const results = filtered();
  const body = ({ A: VariantA, B: VariantB, C: VariantC })[variant](results);
  const selected = byKey(pending);
  overlay.innerHTML = `<section class="dialog variant-${variant}" role="dialog" aria-modal="true" aria-labelledby="picker-title"><header class="dialog-header"><span class="heading-icon">${icon(variant === 'C' ? 'History' : 'FolderSearch')}</span><div><h1 id="picker-title">选择 DBC 信号</h1><p>${DBC_DATA.file} · ${messages.length} 个报文 · ${signals.length} 个信号</p></div><button class="close-button" id="close-picker" title="关闭" aria-label="关闭">${icon('X')}</button></header>${searchbar()}<div class="dialog-body">${body}</div><footer class="dialog-footer"><div class="selected-summary"><span>待选信号</span><strong title="${selected ? escapeHtml(path(selected)) : ''}">${selected ? escapeHtml(path(selected)) : '尚未选择'}</strong></div><button id="cancel">取消</button><button id="confirm" class="primary" ${selected ? '' : 'disabled'}>${icon('Check')}使用此信号</button></footer></section>`;
  document.querySelector('#close-picker').onclick = cancel;
  document.querySelector('#cancel').onclick = cancel;
  document.querySelector('#confirm').onclick = confirm;
  document.querySelector('#search').oninput = event => { query = event.target.value; render(); };
  document.querySelector('#clear-search').onclick = () => { query = ''; render(); document.querySelector('#search').focus(); };
  document.querySelector('#node-filter').onchange = event => { node = event.target.value; render(); };
  document.querySelector('#kind-filter').onchange = event => { kind = event.target.value; render(); };
  overlay.querySelectorAll('[data-message]').forEach(button => { button.onclick = () => { messageId = Number(button.dataset.message); pending = null; render({ keepScroll: true }); }; });
  overlay.querySelectorAll('[data-signal]').forEach(button => {
    button.onclick = () => {
      pending = button.dataset.signal;
      const now = performance.now();
      const repeated = lastClicked.key === pending && now - lastClicked.time < 350;
      lastClicked = { key: pending, time: now };
      if (repeated) confirm(); else render({ keepScroll: true });
    };
    button.ondblclick = () => { pending = button.dataset.signal; confirm(); };
  });
  overlay.querySelectorAll('[data-quick]').forEach(button => { button.onclick = () => { quickTab = button.dataset.quick; render(); }; });
  overlay.querySelectorAll('[data-favorite]').forEach(button => { button.onclick = () => { const key = button.dataset.favorite; if (favorites.has(key)) favorites.delete(key); else favorites.add(key); render({ keepScroll: true }); }; });
  Object.entries(scrolls).forEach(([className, top]) => { const element = overlay.getElementsByClassName(className)[0]; if (element) element.scrollTop = top; });
  if (searchFocused) { const input = document.querySelector('#search'); input.focus(); input.setSelectionRange(caret, caret); }
  if (options.reveal) overlay.querySelector(`[data-signal="${pending}"]`)?.scrollIntoView({ block: 'nearest' });
}
function open() {
  lastClicked = { key: null, time: 0 };
  pending = applied; messageId = byKey(applied).message.id; query = ''; node = ''; kind = '';
  overlay.classList.remove('closed'); render({ reveal: true }); document.querySelector('#search').focus();
}
function cancel() { overlay.classList.add('closed'); document.querySelector('#open-picker').focus(); }
function confirm() {
  if (!byKey(pending)) return;
  applied = pending;
  recent = [applied, ...recent.filter(key => key !== applied)].slice(0, 8);
  document.querySelector('#applied-signal').textContent = path(byKey(applied));
  document.querySelector('#applied-note').textContent = `已选择 ${byKey(applied).message.hex} · ${byKey(applied).message.node} · ${byKey(applied).name}`;
  cancel();
}
function switchVariant(value) {
  variant = value;
  const url = new URL(location.href); url.searchParams.set('variant', variant); history.replaceState(null, '', url);
  document.querySelector('#variant-label').textContent = variants[variant].name;
  document.querySelector('#variant-description').textContent = variants[variant].description;
  document.querySelectorAll('[data-variant]').forEach(button => button.classList.toggle('active', button.dataset.variant === variant));
  open();
}
function cycle(step) { switchVariant(['A', 'B', 'C'][(['A', 'B', 'C'].indexOf(variant) + step + 3) % 3]); }
document.querySelector('#open-picker').onclick = open;
document.querySelector('#applied-signal').textContent = path(byKey(applied));
document.querySelector('#previous').innerHTML = icon('ChevronLeft');
document.querySelector('#next').innerHTML = icon('ChevronRight');
document.querySelector('#previous').onclick = () => cycle(-1);
document.querySelector('#next').onclick = () => cycle(1);
document.querySelectorAll('[data-variant]').forEach(button => { button.onclick = () => switchVariant(button.dataset.variant); });
document.addEventListener('keydown', event => {
  const editing = event.target.matches('input,textarea,select,[contenteditable]');
  if (!editing && ['ArrowLeft', 'ArrowRight'].includes(event.key)) { event.preventDefault(); cycle(event.key === 'ArrowLeft' ? -1 : 1); return; }
  if (overlay.classList.contains('closed')) return;
  if (event.key === 'Escape') { event.preventDefault(); cancel(); }
  if (event.key === 'Enter' && (event.target.id === 'search' || event.target.hasAttribute('data-signal'))) { event.preventDefault(); confirm(); }
  if (['ArrowUp', 'ArrowDown'].includes(event.key) && !event.target.matches('select')) {
    event.preventDefault(); const index = visibleSignals.findIndex(signal => signal.key === pending);
    const signal = visibleSignals[Math.min(Math.max(index + (event.key === 'ArrowDown' ? 1 : -1), 0), visibleSignals.length - 1)];
    if (signal) { pending = signal.key; render({ keepScroll: true, reveal: true }); }
  }
  if (event.key === 'Tab') {
    const focusable = [...overlay.querySelectorAll('button:not(:disabled),input,select')];
    const first = focusable[0], last = focusable[focusable.length - 1];
    if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
    else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
  }
});
icons(); switchVariant(variant);
