const pageTabs = [...document.querySelectorAll('.page-tab')];
const pages = [...document.querySelectorAll('[data-page-panel]')];

pageTabs.forEach((tab) => {
  tab.addEventListener('click', () => {
    pageTabs.forEach((item) => item.classList.toggle('active', item === tab));
    pages.forEach((page) => page.classList.toggle('active', page.dataset.pagePanel === tab.dataset.page));
  });
});

const drawer = document.querySelector('#propertiesDrawer');
const drawerBackdrop = document.querySelector('#drawerBackdrop');
function setDrawer(open) {
  drawer.classList.toggle('open', open);
  drawerBackdrop.classList.toggle('open', open);
  drawer.setAttribute('aria-hidden', String(!open));
}
document.querySelector('#openProperties').addEventListener('click', () => setDrawer(true));
document.querySelector('#closeProperties').addEventListener('click', () => setDrawer(false));
document.querySelector('#cancelProperties').addEventListener('click', () => setDrawer(false));
document.querySelector('#saveProperties').addEventListener('click', () => setDrawer(false));
drawerBackdrop.addEventListener('click', () => setDrawer(false));

const switchButton = document.querySelector('#showDisabled');
switchButton.addEventListener('click', () => {
  const enabled = switchButton.classList.toggle('is-on');
  switchButton.setAttribute('aria-checked', String(enabled));
  document.querySelectorAll('.case-row[data-enabled="false"]').forEach((row) => {
    row.hidden = !enabled;
  });
});

const title = document.querySelector('#selectedCaseTitle');
document.querySelectorAll('.case-row').forEach((row) => {
  row.addEventListener('click', () => {
    document.querySelectorAll('.case-row').forEach((item) => item.classList.toggle('active', item === row));
    title.textContent = row.dataset.title;
  });
});

document.querySelector('#caseSearch').addEventListener('input', (event) => {
  const query = event.target.value.trim().toLowerCase();
  document.querySelectorAll('.case-row').forEach((row) => {
    const hiddenBySwitch = !switchButton.classList.contains('is-on') && row.dataset.enabled === 'false';
    row.hidden = hiddenBySwitch || !row.textContent.toLowerCase().includes(query);
  });
});

const dialog = document.querySelector('#injectionDialog');
document.querySelector('#singleInjection').addEventListener('click', () => dialog.showModal());

document.querySelectorAll('[data-design-tab]').forEach((tab) => {
  tab.addEventListener('click', () => {
    document.querySelectorAll('[data-design-tab]').forEach((item) => item.classList.toggle('active', item === tab));
    document.querySelectorAll('[data-design-panel]').forEach((panel) => {
      panel.classList.toggle('active', panel.dataset.designPanel === tab.dataset.designTab);
    });
  });
});

const phaseCopy = {
  prepare: ['测试前准备', '运行用例前依次发送，用于清理状态并建立基准。'],
  precheck: ['准备检查', '确认测试开始前 BMS 状态满足执行条件。'],
  inject: ['正式注入', '设置本用例要模拟的目标参数。'],
  response: ['响应检查', '并行检查一个或多个 BMS 响应及其时间。']
};
const phaseRows = {
  prepare: [
    ['1', '全部清除注入（0xFFFF）', '取消注入', '—', '0 ms'],
    ['2', '全部单体电压（0xFFFE）', '设置注入', '<b>$单节过压 Lv1 单体基准电压</b><small>4,100 mV</small>', '0 ms']
  ],
  precheck: [
    ['1', 'BMS_ErrorCode', '等于', '<b>0</b>', '有效期：自动 · 最长等待 60,000 ms']
  ],
  inject: [
    ['1', '单体电压 1（0x0101）', '设置注入', '<b>$单节过压 Lv1 触发测试值</b><small>4,200 mV</small>', '前项确认后 0 ms']
  ],
  response: [
    ['1', 'BMS_ErrorCode', '等于', '<b>256</b><small>故障码 bit 8</small>', '<b>$单节过压 Lv1 保护延时</b><small>3,000 ms ± 1,000 ms · 起算步骤 1</small>']
  ]
};
document.querySelectorAll('[data-phase]').forEach((tab) => {
  tab.addEventListener('click', () => {
    document.querySelectorAll('[data-phase]').forEach((item) => item.classList.toggle('active', item === tab));
    document.querySelector('#phaseTitle').textContent = phaseCopy[tab.dataset.phase][0];
    document.querySelector('#phaseHint').textContent = phaseCopy[tab.dataset.phase][1];
    const rows = phaseRows[tab.dataset.phase].map((row) =>
      `<div class="inline-row"><span>${row[0]}</span><strong>${row[1]}</strong><span>${row[2]}</span><span>${row[3]}</span><span>${row[4]}</span></div>`
    ).join('');
    document.querySelector('#phaseTable').innerHTML = '<div class="inline-head"><span>顺序</span><span>对象</span><span>操作 / 关系</span><span>设置值 / 期限</span><span>附加配置</span></div>' + rows;
  });
});

function applyVariant(name) {
  document.body.classList.remove('variant-document', 'variant-focus');
  if (name !== 'compact') document.body.classList.add(`variant-${name}`);
  document.querySelectorAll('[data-variant]').forEach((button) => {
    button.classList.toggle('active', button.dataset.variant === name);
  });
  const url = new URL(window.location.href);
  url.searchParams.set('variant', name);
  history.replaceState(null, '', url);
}

document.querySelectorAll('[data-variant]').forEach((button) => {
  button.addEventListener('click', () => applyVariant(button.dataset.variant));
});

const initialVariant = new URLSearchParams(window.location.search).get('variant');
applyVariant(['compact', 'document', 'focus'].includes(initialVariant) ? initialVariant : 'compact');

document.querySelectorAll('.step-row').forEach((row) => {
  row.addEventListener('click', () => {
    document.querySelectorAll('.step-row').forEach((item) => item.classList.toggle('active', item === row));
  });
});

if (window.lucide) window.lucide.createIcons();
