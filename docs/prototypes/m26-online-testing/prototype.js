/* Throwaway interaction simulation. No CAN APIs, file writes, or production test engine. */
(() => {
  'use strict';
  const $ = selector => document.querySelector(selector);
  const clone = value => JSON.parse(JSON.stringify(value));
  const esc = value => String(value ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const icon = name => `<svg class="icon" viewBox="0 0 24 24" aria-hidden="true">${window.LUCIDE[name] || window.LUCIDE.Info}</svg>`;
  const button = (action, label, image, disabled = false, kind = '') => `<button data-action="${action}" class="${kind}" ${disabled ? 'disabled' : ''}>${icon(image)}${label}</button>`;
  const badge = (label, tone = 'neutral') => `<span class="badge ${tone}">${esc(label)}</span>`;
  const fmt = value => Number(value).toLocaleString('en-US', {maximumFractionDigits:3});
  const now = () => performance.now();
  const parameters = {
    cell1:{name:'单体 1 电压',id:0x0101,unit:'V',scale:1000,signed:false,normal:3.6,fault:'BMS_CellUnderVoltageAlarm',faultName:'单体欠压故障',alarm:value => value < 2.8},
    temp1:{name:'温度 1',id:0x0201,unit:'℃',scale:10,signed:true,normal:25,fault:'BMS_OverTemperatureAlarm',faultName:'过温故障',alarm:value => value > 60},
    current:{name:'电池包电流',id:0x0501,unit:'A',scale:1000,signed:true,normal:0,fault:'BMS_ChargeOverCurrentAlarm',faultName:'充电过流故障',alarm:value => value > 100}
  };
  for (let i = 2;i <= 30;i++) parameters[`cell${i}`] = {...parameters.cell1,name:`单体 ${i} 电压`,id:0x0100 + i};
  for (let i = 2;i <= 10;i++) parameters[`temp${i}`] = {...parameters.temp1,name:`温度 ${i}`,id:0x0200 + i};
  for (let i = 1;i <= 10;i++) parameters[`external${i}`] = {name:`外部信号 ${i}`,id:0x0300 + i,raw:true,unit:'原始字节',normal:'00 00 00 00'};
  for (const [key,name,id,unit,scale] of [
    ['soc','SOC',0x0401,'%',10],['soh','SOH',0x0402,'%',10],['cycles','循环次数',0x0403,'次',1],
    ['remaining','剩余容量',0x0404,'mAh',1],['full','满充容量',0x0405,'mAh',1],['design','设计容量',0x0406,'mAh',1],
    ['charge','累计充电容量',0x0407,'mAh',1],['discharge','累计放电容量',0x0408,'mAh',1]
  ]) parameters[key] = {name,id,unit,scale,signed:false,normal:0};
  const formalKeys = ['cell1','temp1','current'];
  const preparationDefaults = () => [
    {id:'prep-voltage',parameter:'cell1',value:'3.600'},
    {id:'prep-temperature',parameter:'temp1',value:'25.0'},
    {id:'prep-current',parameter:'current',value:'0.000'}
  ];
  const seedCases = [
    {id:'uv',name:'单节欠压功能验证',version:'1.0',parameter:'cell1',preparations:preparationDefaults(),injections:[{id:'uv-low',parameter:'cell1',value:'2.000',delayMs:0},{id:'uv-restore',parameter:'cell1',value:'3.600',delayMs:1000}],anchorId:'uv-low',checkBaseline:true,expected:'1',responseMs:500},
    {id:'ot',name:'过温功能验证',version:'1.0',parameter:'temp1',preparations:preparationDefaults(),injections:[{id:'ot-hot',parameter:'temp1',value:'70.0',delayMs:0}],anchorId:'ot-hot',checkBaseline:true,expected:'1',responseMs:500},
    {id:'oc',name:'充电过流功能验证',version:'1.0',parameter:'current',preparations:preparationDefaults(),injections:[{id:'oc-high',parameter:'current',value:'120.000',delayMs:0}],anchorId:'oc-high',checkBaseline:true,expected:'1',responseMs:500}
  ];
  const titles = {idle:'待准备',preparing:'准备中',ready:'准备完成',injecting:'正在自动注入',waiting:'等待故障响应',passed:'通过',failed:'不通过',unknown:'无法判定',stopped:'已停止',prepareFailed:'准备失败'};
  let generation = 0, state;
  const timers = new Set();
  const selected = () => state.cases.find(c => c.id === state.selected);
  const caseActive = () => ['preparing','injecting','waiting'].includes(state.phase);
  const active = () => caseActive() || !!state.suite?.running;
  const param = (definition = selected()) => parameters[definition.parameter];
  const signature = () => JSON.stringify([selected(),state.channel,state.dbc]);
  const elapsed = time => `${((time - state.origin) / 1000).toFixed(3)} s`;
  const displayValue = (key,value) => parameters[key].raw ? String(value).toUpperCase() : `${fmt(value)} ${parameters[key].unit}`;
  const preparationText = c => c.preparations.map(row => `${parameters[row.parameter].name} ${displayValue(row.parameter,row.value)}`).join('；');
  const anchorIndex = c => c.injections.findIndex(row => row.id === c.anchorId);
  function parameterOptions(value,keys = Object.keys(parameters)) {
    return keys.map(key => `<option value="${key}" ${key === value ? 'selected' : ''}>0x${parameters[key].id.toString(16).toUpperCase().padStart(4,'0')} / ${parameters[key].name}</option>`).join('');
  }
  function schedule(callback, delay) {
    const epoch = generation;
    const timer = setTimeout(() => {timers.delete(timer);if (epoch === generation) callback();},delay);
    timers.add(timer);
  }
  function reset() {
    generation++;
    for (const timer of timers) clearTimeout(timer);
    timers.clear();
    if ($('#modal').open) $('#modal').close();
    $('#toast').classList.remove('visible');$('#toast').textContent = '';
    state = {view:'work',cases:clone(seedCases),selected:'uv',connected:true,link:0,phaseToken:0,channel:1,dbc:'BMS_Demo.dbc',phase:'idle',scenario:'normal',prepared:null,snapshot:null,
      run:null,suite:null,caseStatuses:{},prepCursor:-1,prepStates:[],injCursor:-1,injStates:[],history:[],events:[],operations:[],sequence:0,acks:0,busy:false,override:{},values:Object.fromEntries(Object.entries(parameters).map(([key,p]) => [key,p.normal])),faults:Object.fromEntries(Object.keys(parameters).map(key => [key,0])),
      status:'用例尚未准备。',steps:['pending','pending','pending'],stepDetails:['','',''],points:[],origin:now(),message:'',dirty:false};
    render();
  }
  function event(kind,title,detail = '',raw = '') {
    state.events.push({time:now(),kind,title,detail,raw,runId:state.run?.id || null});
  }
  function notify(message) {
    $('#toast').textContent = message;$('#toast').classList.add('visible');
    schedule(() => $('#toast').classList.remove('visible'),2600);
  }
  function invalidate(message) {
    state.prepared = null;state.run = null;state.phase = 'idle';
    state.steps = ['pending','pending','pending'];state.stepDetails = ['','',''];state.message = '';state.status = message;
    state.prepCursor = -1;state.prepStates = [];
    state.injCursor = -1;state.injStates = [];
  }
  function bytes(definition,value,cancel,sequence) {
    const p = param(definition),text = String(value).trim();
    if (p.raw) {
      const hex = cancel ? '00000000' : text.replace(/\s/g,'');
      if (!/^[0-9a-fA-F]{8}$/.test(hex)) throw Error(`${p.name}请填写 4 个原始十六进制字节。`);
      return [p.id & 255,p.id >> 8,...hex.match(/../g).map(byte => parseInt(byte,16)),cancel ? 1 : 0,sequence].map(x => x.toString(16).padStart(2,'0').toUpperCase()).join(' ');
    }
    if (!/^-?\d+(?:\.\d+)?$/.test(text)) throw Error('请输入有效的十进制数值。');
    const negative = text.startsWith('-'),parts = text.replace(/^-/, '').split('.');
    const scaled = BigInt(parts.join('')) * BigInt(p.scale),denominator = 10n ** BigInt((parts[1] || '').length);
    if (!cancel && scaled % denominator !== 0n) throw Error(`数值必须可按 ${1 / p.scale} ${p.unit} 精确编码。`);
    const integer = cancel ? 0n : (negative ? -1n : 1n) * scaled / denominator;
    if (integer < (p.signed ? -2147483648n : 0n) || integer > (p.signed ? 2147483647n : 4294967295n)) throw Error('数值超出协议整数范围。');
    const raw = BigInt.asUintN(32,integer);
    return [p.id & 255,p.id >> 8,...[0n,8n,16n,24n].map(shift => Number((raw >> shift) & 255n)),cancel ? 1 : 0,sequence].map(x => x.toString(16).padStart(2,'0').toUpperCase()).join(' ');
  }
  function validate(c) {
    if (!c.name.trim()) throw Error('请填写用例名称。');
    if (!c.preparations.length) throw Error('请至少添加一项测试前准备。');
    for (const [index,row] of c.preparations.entries()) {
      if (!parameters[row.parameter]) throw Error(`第 ${index + 1} 项准备未选择参数。`);
      try {bytes(row,row.value,false,0);} catch(error) {throw Error(`第 ${index + 1} 项准备：${error.message}`);}
    }
    if (!c.injections.length) throw Error('请至少添加一项正式注入。');
    for (const [index,row] of c.injections.entries()) {
      if (!parameters[row.parameter]) throw Error(`第 ${index + 1} 项正式注入未选择参数。`);
      try {bytes(row,row.value,false,1);} catch(error) {throw Error(`第 ${index + 1} 项正式注入：${error.message}`);}
      if (!Number.isFinite(Number(row.delayMs)) || row.delayMs < 0 || row.delayMs > 3600000) throw Error(`第 ${index + 1} 项注入间隔应为 0–3600000 ms。`);
    }
    if (anchorIndex(c) < 0) throw Error('请选择响应检查关联的注入步骤。');
    if (!Number.isFinite(Number(c.responseMs)) || c.responseMs < 1 || c.responseMs > 60000) throw Error('响应期限应为 1–60000 ms。');
  }
  function setStep(index,status,detail) {state.steps[index] = status;state.stepDetails[index] = detail;}
  function observe(key,value,fault,detail) {
    state.values[key] = value;
    if (fault !== null) state.faults[key] = fault;
    const time = now();
    state.points.push({time,value,fault:state.faults[key],key});
    if (state.points.length > 200) state.points.shift();
    event('Rx',detail,`${parameters[key].name} = ${displayValue(key,value)}${parameters[key].faultName ? `；${parameters[key].faultName} = ${state.faults[key]}` : ''}`);
    const run = state.run;
    if (run && !run.result && !run.checkResult && run.definition.parameter === key && time >= run.submitAt && fault === Number(run.definition.expected)) {
      run.observation = {time,value,fault};
      if (run.ackAt !== null) evaluate(run);
    }
    render();
  }
  function operation(definition,value,phase,cancel,callback) {
    if (state.busy || !state.connected) return false;
    const sequence = state.sequence,raw = bytes(definition,value,cancel,sequence);
    state.sequence = (sequence + 1) & 255;
    const op = {id:state.operations.length + 1,rowId:definition.id,parameter:definition.parameter,phase,value:cancel ? null : param(definition).raw ? String(value) : Number(value),cancel,sequence,raw,submitAt:now(),ackAt:null,status:'pending',caseId:state.selected,suiteId:state.suite?.running ? state.suite.id : null};
    state.operations.push(op);state.busy = true;
    const connectionGeneration = state.link,phaseToken = state.phaseToken;
    event('Tx',cancel ? '提交取消注入' : phase === 'prepare' ? '提交准备注入' : '提交正式注入',`${param(definition).name} ${cancel ? '解除覆盖' : displayValue(definition.parameter,value)} · 序号 ${sequence}`,raw);
    const scenario = state.scenario;
    const rejected = phase === 'prepare' ? scenario === 'prepare-error' || scenario === 'second-prepare-error' && state.prepCursor === 1 : phase === 'formal' && (scenario === 'error' || scenario === 'second-formal-error' && state.injCursor === 1);
    const lost = phase === 'formal' && scenario === 'timeout',applies = !rejected;
    if (applies) schedule(() => {
      if (!state.connected || state.link !== connectionGeneration) return;
      const p = param(definition),actual = cancel ? p.normal : p.raw ? String(value) : Number(value);
      state.override[definition.parameter] = {status:'unconfirmed',value:actual};
      observe(definition.parameter,actual,null,cancel ? '恢复正常数据来源' : '收到注入后的参数采样');
      if ((phase === 'prepare' || cancel) && p.alarm) observe(definition.parameter,actual,Number(p.alarm(actual)),'收到准备状态采样');
    },80);
    if (phase === 'formal' && applies && param(definition).alarm && scenario === 'early-target') schedule(() => {
      if (state.connected && state.link === connectionGeneration) observe(definition.parameter,Number(value),Number(param(definition).alarm(Number(value))),'收到业务故障采样（注入确认前）');
    },180);
    schedule(() => {
      if (!state.connected || state.link !== connectionGeneration) return;
      state.busy = false;op.status = lost ? 'timeout' : rejected ? 'rejected' : 'confirmed';op.ackAt = lost ? null : now();
      if (lost) {
        state.override[definition.parameter] = {status:'uncertain',value:op.value};
        event('超时','注入确认超时','发送后 1 秒未收到匹配回复；不重试、不取消');
      } else {
        const ack = raw.split(' ');ack[6] = rejected ? '04' : '00';
        event('ACK',rejected ? 'BMS 拒绝注入' : cancel ? '取消注入确认成功' : '注入确认成功',rejected ? '结果码 0x04：当前状态不允许' : '结果码 0x00；编号、数值、序号匹配',ack.join(' '));
        if (!rejected) {state.acks++;state.override[definition.parameter] = cancel ? {status:'released'} : {status:'confirmed',value:op.value};}
      }
      if (state.phaseToken === phaseToken) callback(op);
      else state.status = '执行已停止；已提交请求的回复仍保留，未继续后续步骤。';
      if (phase === 'formal' && applies && param(definition).alarm && !['no-target','early-target','timeout'].includes(scenario)) schedule(() => {
        if (state.connected && state.link === connectionGeneration) observe(definition.parameter,Number(value),Number(param(definition).alarm(Number(value))),scenario === 'late-target' ? '收到迟到故障采样' : '收到业务故障采样');
      },scenario === 'late-target' ? Number(state.run?.definition.responseMs || 500) + 250 : 180);
      render();
    },lost ? 1000 : 320);
    render();return op;
  }
  function prepare(automatic = false) {
    if (caseActive() || state.suite?.running && !automatic || state.busy || !state.connected) return;
    try {validate(selected());} catch(error) {notify(error.message);return;}
    if (!automatic) {state.suite = null;state.caseStatuses = {};}
    state.phaseToken++;state.snapshot = clone(selected());state.prepared = null;state.run = null;state.phase = 'preparing';
    state.steps = ['current','pending','pending'];state.stepDetails = ['逐项发送准备参数并等待确认','',''];state.message = '';state.status = '正在执行用例定义的测试前准备。';
    const eventStart = state.events.length,startedAt = now(),operations = [],token = state.phaseToken;
    state.prepStates = state.snapshot.preparations.map(() => 'pending');
    event('准备','开始测试前准备',`${state.snapshot.preparations.length} 项：${preparationText(state.snapshot)}`);
    function failPreparation(reason) {
      state.phase = 'prepareFailed';setStep(0,'failed',reason);state.message = `${reason}；未提交正式测试注入。`;state.status = state.message;
      if (automatic && state.suite?.running) {
        const run = {id:crypto.randomUUID(),definition:clone(state.snapshot),preparation:clone(operations),suiteId:state.suite.id,startedAt,finishedAt:now(),ackAt:null,elapsedMs:null,early:false,result:'prepareFailed',reason:state.message,events:state.events.slice(eventStart)};
        state.history.unshift(clone(run));state.suite.results.push(clone(run));state.caseStatuses[state.selected] = 'prepareFailed';endSuite('aborted',state.message);
      }
      render();
    }
    function next(index) {
      if (state.phaseToken !== token || state.phase !== 'preparing') return;
      if (index === state.snapshot.preparations.length) {
        if (state.snapshot.checkBaseline && state.faults[state.snapshot.parameter] !== 0) {failPreparation('准备注入已确认，但初始故障不为 0');return;}
        state.prepCursor = -1;state.phase = 'ready';state.prepared = {signature:signature(),completedAt:now(),definition:clone(state.snapshot),eventStart,operations:clone(operations)};
        setStep(0,'done',`${operations.length} 项全部确认${state.snapshot.checkBaseline ? '；初始故障 = 0' : ''}`);
        state.message = automatic ? '所有准备参数已确认，即将自动开始当前用例。' : '准备完成，等待开始当前用例。';state.status = state.message;
        event('准备','测试前准备完成','正式注入尚未发送，响应计时尚未开始');render();
        if (automatic) schedule(() => {if (state.phaseToken === token && state.suite?.running) start(true);},100);
        return;
      }
      state.prepCursor = index;state.prepStates[index] = 'current';
      const row = state.snapshot.preparations[index];
      setStep(0,'current',`准备 ${index + 1} / ${state.snapshot.preparations.length}：${param(row).name} ${displayValue(row.parameter,row.value)}`);
      operation(row,row.value,'prepare',false,op => {
        operations.push(clone(op));state.prepStates[index] = op.status === 'confirmed' ? 'done' : 'failed';
        if (op.status !== 'confirmed') {failPreparation(`第 ${index + 1} 项${param(row).name}注入未成功`);return;}
        next(index + 1);
      });
    }
    next(0);
  }
  function runSuite() {
    if (active() || state.busy || !state.connected) return;
    for (const c of state.cases) {
      try {validate(c);} catch(error) {modal('用例集预检失败',`<p>${esc(c.name)}：${esc(error.message)}</p><p>本次未发送任何准备或正式注入。</p>`);return;}
    }
    state.suite = {id:crypto.randomUUID(),running:true,outcome:'running',queue:clone(state.cases),cursor:0,results:[],startedAt:now(),reason:''};
    state.caseStatuses = Object.fromEntries(state.cases.map(c => [c.id,'pending']));state.view = 'work';
    event('用例集','开始运行用例集',`共 ${state.cases.length} 项，按列表顺序执行`);
    beginSuiteCase();
  }
  function beginSuiteCase() {
    const suite = state.suite;
    if (!suite?.running || !state.connected || state.busy) return;
    state.selected = suite.queue[suite.cursor].id;
    invalidate(`正在自动执行第 ${suite.cursor + 1} / ${suite.queue.length} 项`);
    state.caseStatuses[state.selected] = 'running';
    prepare(true);
  }
  function endSuite(outcome,reason) {
    if (!state.suite?.running) return;
    state.suite.running = false;state.suite.outcome = outcome;state.suite.reason = reason;state.suite.finishedAt = now();
    event('用例集',outcome === 'completed' ? '用例集执行完成' : '用例集已停止',reason);
    state.status = reason;
  }
  function advanceSuite(run) {
    const suite = state.suite;
    if (!suite?.running || run.suiteId !== suite.id) return;
    suite.results.push(clone(run));state.caseStatuses[run.definition.id] = run.result;
    if (!['passed','failed'].includes(run.result)) {endSuite('aborted','当前用例执行异常，用例集停止；后续未执行，未自动取消注入。');return;}
    if (suite.cursor + 1 === suite.queue.length) {
      const failed = suite.results.filter(r => r.result === 'failed').length;
      endSuite('completed',`用例集已完成：通过 ${suite.results.length - failed}，不通过 ${failed}。已生效注入未自动取消。`);
      return;
    }
    schedule(() => {
      if (state.suite === suite && suite.running && state.connected) {suite.cursor++;beginSuiteCase();}
    },400);
  }
  function start(automatic = false) {
    if (state.suite?.running && !automatic || state.busy || !state.connected || !state.prepared || state.prepared.signature !== signature()) return;
    const prepared = state.prepared;
    state.snapshot = clone(prepared.definition);state.phaseToken++;state.prepared = null;state.phase = 'injecting';
    const run = {id:crypto.randomUUID(),definition:clone(state.snapshot),preparation:prepared.operations,formal:[],formalComplete:false,checkResult:null,checkReason:'',checkFinishedAt:null,suiteId:automatic ? state.suite.id : null,scenario:state.scenario,startedAt:now(),submitAt:Infinity,ackAt:null,deadline:null,observation:null,result:null,reason:'',elapsedMs:null,early:false,nextDueAt:null,eventsStart:prepared.eventStart};
    state.run = run;state.injStates = run.definition.injections.map(() => 'pending');state.steps = ['done','current','current'];
    setStep(1,'current','按清单执行正式注入');setStep(2,'current',`接收已开启，等待第 ${anchorIndex(run.definition) + 1} 项注入确认`);state.message = '正式注入与响应检查已同时启动。';
    event('开始','开始正式用例',state.snapshot.name);
    const token = state.phaseToken;
    function next(index) {
      if (state.run !== run || run.result || state.phaseToken !== token || !state.connected) return;
      if (index === run.definition.injections.length) {
        state.injCursor = -1;run.nextDueAt = null;run.formalComplete = true;
        setStep(1,'done',`${run.formal.length} 项正式注入全部确认`);
        completeIfReady(run);render();return;
      }
      state.injCursor = index;state.injStates[index] = 'current';run.nextDueAt = null;state.phase = 'injecting';
      const row = run.definition.injections[index];
      setStep(1,'current',`注入 ${index + 1} / ${run.definition.injections.length}：${param(row).name} ${displayValue(row.parameter,row.value)}`);
      const op = operation(row,row.value,'formal',false,result => {
        state.injStates[index] = result.status === 'confirmed' ? 'done' : 'failed';
        if (result.status !== 'confirmed') {
          setStep(1,'failed',`第 ${index + 1} 项${result.status === 'timeout' ? '确认超时' : '被 BMS 拒绝'}`);
          if (!run.checkResult) {run.checkResult = 'unknown';run.checkReason = '注入流程异常，检查前提不完整';setStep(2,'pending',run.checkReason);}
          finish(run,'unknown',`第 ${index + 1} 项正式注入未获成功确认；后续停止，已形成的业务检查结果保留。`);return;
        }
        if (row.id === run.definition.anchorId) {
          run.ackAt = result.ackAt;run.deadline = run.ackAt + Number(run.definition.responseMs);
          setStep(2,'current',`第 ${index + 1} 项确认后，检查 ${run.definition.responseMs} ms 闭区间`);
          event('计时','开始故障响应计时',`关联第 ${index + 1} 项成功回复；期限 ${run.definition.responseMs} ms；后续注入继续并行`);
          evaluate(run);
          schedule(() => {
            if (state.run === run && state.phaseToken === token && !run.result && !run.checkResult) recordCheck(run,'failed',`${param(run.definition).faultName}未在第 ${index + 1} 项注入确认后的 ${run.definition.responseMs} ms 内达到 ${run.definition.expected}。`);
          },Number(run.definition.responseMs) + 1);
        }
        const nextRow = run.definition.injections[index + 1];
        if (!nextRow) {next(index + 1);return;}
        run.nextDueAt = result.ackAt + Number(nextRow.delayMs);state.injStates[index + 1] = 'waiting';
        setStep(1,'current',`等待 ${nextRow.delayMs} ms 后执行第 ${index + 2} 项；检查持续进行`);
        state.message = run.checkResult ? `检查已${run.checkResult === 'passed' ? '通过' : '不通过'}，后续注入仍按清单执行。` : '正在等待下一项注入，业务检查持续进行。';
        event('间隔',`等待第 ${index + 2} 项注入`,`从第 ${index + 1} 项成功回复开始等待 ${nextRow.delayMs} ms，不暂停检查`);
        schedule(() => next(index + 1),Math.max(0,run.nextDueAt - now()));
      });
      op.configuredDelayMs = index === 0 ? 0 : Number(row.delayMs);
      op.previousAckAt = index === 0 ? null : run.formal[index - 1].ackAt;
      run.formal.push(op);
      if (row.id === run.definition.anchorId) run.submitAt = op.submitAt;
      render();
    }
    next(0);
  }
  function evaluate(run) {
    if (!run.observation || run.ackAt === null || run.result || run.checkResult || run.observation.time > run.deadline) return;
    run.early = run.observation.time < run.ackAt;run.elapsedMs = run.early ? null : Math.round(run.observation.time - run.ackAt);
    recordCheck(run,'passed',run.early ? '关联注入提交后、确认成功前已收到本次目标；确认成功，检查通过。' : `${param(run.definition).faultName}在关联注入确认后 ${run.elapsedMs} ms 达到期望，期限 ${run.definition.responseMs} ms。`);
  }
  function recordCheck(run,result,reason) {
    if (run.result || run.checkResult) return;
    run.checkResult = result;run.checkReason = reason;run.checkFinishedAt = now();
    setStep(2,result === 'passed' ? 'done' : 'failed',reason);
    state.message = `${reason}${run.formalComplete ? '' : ' 正式注入尚未全部完成。'}`;state.status = state.message;
    event('实时检查',result === 'passed' ? '业务检查通过' : '业务检查不通过',reason);
    completeIfReady(run);render();
  }
  function completeIfReady(run) {
    if (run.result) return;
    if (run.formalComplete && run.checkResult) {finish(run,run.checkResult,run.checkReason);return;}
    if (run.formalComplete) {state.phase = 'waiting';state.message = '正式注入全部确认，业务检查仍在等待响应。';}
  }
  function finish(run,result,reason) {
    if (run.result) return;
    if (['unknown','stopped'].includes(result) && !run.checkResult) {run.checkResult = result;run.checkReason = reason;run.checkFinishedAt = now();}
    run.result = result;run.reason = reason;run.finishedAt = now();state.phase = result;state.message = reason;state.status = `${titles[result]}：${reason} 已生效注入未自动取消。`;
    if (result === 'passed') setStep(2,'done',run.early ? '确认前已报出；不显示负响应时间' : `响应 ${run.elapsedMs} ms / 期限 ${run.definition.responseMs} ms`);
    if (result === 'failed') setStep(2,'failed','响应期限内未收到满足期望的故障采样');
    if (result === 'stopped') state.steps.forEach((status,index) => {if (status === 'current') setStep(index,'pending','用户停止；未继续后续步骤');});
    event('结论',titles[result],reason);
    const record = clone({...run,events:state.events.slice(run.eventsStart)});state.history.unshift(record);advanceSuite(record);
  }
  function stop() {
    if (!active()) return;
    const wasCaseActive = caseActive();
    if (state.suite?.running) {
      state.caseStatuses[state.selected] = wasCaseActive ? 'stopped' : state.caseStatuses[state.selected];
      endSuite('stopped','用户停止用例集；未启动后续用例，已生效注入保留。');
    }
    state.phaseToken++;state.prepared = null;
    if (state.run && !state.run.result) finish(state.run,'stopped','用户停止本次用例；不发送取消注入或恢复指令。');
    else {state.phase = 'stopped';if (wasCaseActive) setStep(0,'pending','准备已停止，不能直接开始用例');state.message = '已停止执行；已提交的请求不可撤回，未启动后续步骤或用例。';state.status = state.message;event('停止','停止执行','不取消 BMS 已生效覆盖');}
    render();
  }
  function cancelInjection() {
    if (active() || state.busy || !state.connected) return;
    const keys = [...new Set([...selected().injections,...selected().preparations].map(row => row.parameter))];
    modal('取消指定参数注入',`<div class="form-row"><label for="cancel-target">取消参数</label><select id="cancel-target">${parameterOptions(selected().injections[0].parameter,keys)}</select></div><p>只取消所选参数，不自动取消其他已经生效的注入。</p>`,button('close-modal','返回','ChevronLeft') + button('confirm-cancel','确认取消注入','Unplug',false,'primary'));
  }
  function connection() {
    if (state.suite?.running) {state.caseStatuses[state.selected] = caseActive() ? 'unknown' : state.caseStatuses[state.selected];endSuite('aborted','设备断开，停止整个用例集；后续未执行。');}
    if (active()) {
      state.phaseToken++;
      if (state.run && !state.run.result) finish(state.run,'unknown','设备断开，测试证据中断，停止后续步骤。');
      else {state.phase = 'unknown';setStep(0,'failed','设备断开');}
    } else invalidate('设备身份变化，原准备状态已失效。');
    state.connected = !state.connected;state.link++;state.busy = false;
    for (const op of state.operations.filter(o => o.status === 'pending')) op.status = 'uncertain';
    for (const key of Object.keys(state.override)) if (state.override[key].status !== 'released') state.override[key].status = 'uncertain';
    state.prepared = null;state.status = state.connected ? '模拟设备已连接，请执行准备。' : '设备已断开；已生效注入不因断开而解除。';
    event('设备',state.connected ? '设备已连接' : '设备已断开',state.status);render();
  }
  function stepRow(index,heading,subtitle) {
    const status = state.steps[index],labels = {pending:'未执行',current:'执行中',done:'已完成',failed:'失败'};
    return `<div class="step ${status}" data-step="${index}"><div class="step-number">${status === 'done' ? icon('ListChecks') : String(index + 1).padStart(2,'0')}</div><div><strong>${esc(heading)}</strong><p>${esc(subtitle)}</p><p>${esc(state.stepDetails[index])}</p></div><span class="step-state ${status === 'failed' ? 'text-red' : status === 'done' ? 'text-green' : 'muted'}">${labels[status]}</span></div>`;
  }
  function sidebar() {
    const labels = {pending:'未执行',running:'执行中',passed:'通过',failed:'不通过',unknown:'无法判定',stopped:'已停止',prepareFailed:'准备失败'};
    return `<aside class="case-nav"><div class="nav-heading">测试用例 <span>${state.cases.length} 项</span></div>${state.cases.map((c,i) => `<button class="case-choice ${c.id === state.selected ? 'active' : ''}" data-case="${c.id}" ${active() || state.busy ? 'disabled' : ''}><strong>${String(i + 1).padStart(2,'0')}　${esc(c.name)}</strong><small>准备 ${c.preparations.length} 项 · 正式注入 ${c.injections.length} 项</small>${state.caseStatuses[c.id] ? badge(labels[state.caseStatuses[c.id]],state.caseStatuses[c.id] === 'passed' ? 'green' : ['failed','prepareFailed'].includes(state.caseStatuses[c.id]) ? 'red' : state.caseStatuses[c.id] === 'running' ? 'blue' : 'neutral') : ''}</button>`).join('')}<div class="nav-note">保护功能测试.cantest.json<br>按列表顺序执行</div></aside>`;
  }
  function suiteSummary() {
    const suite = state.suite;if (!suite) return '';
    const passed = suite.results.filter(r => r.result === 'passed').length,failed = suite.results.filter(r => r.result === 'failed').length;
    const interrupted = Object.values(state.caseStatuses).filter(status => ['unknown','prepareFailed','stopped'].includes(status)).length;
    const unexecuted = Object.values(state.caseStatuses).filter(status => status === 'pending').length;
    const title = suite.running ? `用例集执行中 · 第 ${suite.cursor + 1} / ${suite.queue.length} 项` : suite.outcome === 'completed' ? `用例集完成 · ${failed ? '不通过' : '全部通过'}` : '用例集已停止';
    const tone = suite.running ? 'blue' : suite.outcome !== 'completed' ? 'amber' : failed ? 'red' : 'green';
    return `<section class="suite-summary ${tone}" aria-label="用例集进度"><div><strong>${esc(title)}</strong><small>${suite.running ? esc(selected().name) : esc(suite.reason)}</small></div><div class="suite-counts"><span>已完成 <b>${suite.results.length} / ${suite.queue.length}</b></span><span class="text-green">通过 <b>${passed}</b></span><span class="${failed ? 'text-red' : ''}">不通过 <b>${failed}</b></span>${interrupted ? `<span>异常 / 中断 <b>${interrupted}</b></span>` : ''}<span>未执行 <b>${unexecuted}</b></span></div></section>`;
  }
  function preparationPreview(c) {
    return `<div class="prep-preview"><table><thead><tr><th>顺序</th><th>准备参数</th><th>设置值</th><th>状态</th></tr></thead><tbody>${c.preparations.map((row,index) => `<tr class="${state.prepStates[index] === 'current' ? 'preparing-row' : ''}"><td>${index + 1}</td><td>${esc(parameters[row.parameter].name)}</td><td class="mono">${esc(displayValue(row.parameter,row.value))}</td><td>${badge(({pending:'待执行',current:'等待确认',done:'已确认',failed:'失败'})[state.prepStates[index] || 'pending'],state.prepStates[index] === 'done' ? 'green' : state.prepStates[index] === 'failed' ? 'red' : 'neutral')}</td></tr>`).join('')}</tbody></table></div>`;
  }
  function preparationEditor(c) {
    return `<div class="preparation-editor"><div class="prep-editor-heading"><span>准备参数 <b>${c.preparations.length}</b></span><button data-prep-action="add" type="button">${icon('Plus')}添加参数</button></div><div class="prep-column-labels"><span>注入参数</span><span>准备值</span><span>顺序 / 删除</span></div><div id="preparation-rows">${c.preparations.map((row,index) => `<div class="prep-editor-row" data-row-id="${row.id}"><select class="prep-parameter" aria-label="第 ${index + 1} 项准备参数"><option value="">选择准备参数</option>${parameterOptions(row.parameter)}</select><div class="with-unit"><input class="prep-value" value="${esc(row.value)}" aria-label="第 ${index + 1} 项准备值" placeholder="${parameters[row.parameter]?.raw ? '00 00 00 00' : '输入数值'}"><span>${esc(parameters[row.parameter]?.unit || '')}</span></div><div class="prep-row-actions"><button type="button" class="icon-button small" data-prep-action="up" data-index="${index}" title="上移" aria-label="上移第 ${index + 1} 项" ${index === 0 ? 'disabled' : ''}>${icon('ArrowUp')}</button><button type="button" class="icon-button small" data-prep-action="down" data-index="${index}" title="下移" aria-label="下移第 ${index + 1} 项" ${index === c.preparations.length - 1 ? 'disabled' : ''}>${icon('ArrowDown')}</button><button type="button" class="icon-button small" data-prep-action="remove" data-index="${index}" title="删除参数" aria-label="删除第 ${index + 1} 项">${icon('Trash2')}</button></div></div>`).join('')}</div></div>`;
  }
  function injectionPreview(c) {
    const labels = {pending:'待执行',waiting:'间隔等待',current:'等待确认',done:'已确认',failed:'失败'};
    return `<div class="prep-preview formal-preview"><table><thead><tr><th>顺序</th><th>正式注入</th><th>值</th><th>间隔</th><th>状态</th></tr></thead><tbody>${c.injections.map((row,index) => `<tr class="${['current','waiting'].includes(state.injStates[index]) ? 'preparing-row' : ''}"><td>${index + 1}${row.id === c.anchorId ? ' *' : ''}</td><td>${esc(param(row).name)}</td><td class="mono">${esc(displayValue(row.parameter,row.value))}</td><td>${index ? `${row.delayMs} ms` : '立即'}</td><td>${badge(labels[state.injStates[index] || 'pending'],state.injStates[index] === 'done' ? 'green' : state.injStates[index] === 'failed' ? 'red' : 'neutral')}</td></tr>`).join('')}</tbody></table><div class="injection-wait" id="next-injection-timer"></div></div>`;
  }
  function injectionEditor(c) {
    return `<div class="preparation-editor"><div class="prep-editor-heading"><span>正式注入 <b>${c.injections.length}</b></span><button data-inj-action="add" type="button">${icon('Plus')}添加注入</button></div><div class="inj-column-labels"><span>注入参数</span><span>注入值</span><span title="上一项注入成功回复后开始等待">确认后间隔 (ms)</span><span>顺序 / 删除</span></div><div id="injection-rows">${c.injections.map((row,index) => `<div class="inj-editor-row" data-row-id="${row.id}"><select class="inj-parameter" aria-label="第 ${index + 1} 项正式注入参数"><option value="">选择注入参数</option>${parameterOptions(row.parameter)}</select><div class="with-unit"><input class="inj-value" value="${esc(row.value)}" aria-label="第 ${index + 1} 项正式注入值"><span>${esc(parameters[row.parameter]?.unit || '')}</span></div><label class="inj-delay-field"><span>确认后间隔 (ms)</span><input class="inj-delay" aria-label="第 ${index + 1} 项确认后间隔" title="上一项成功回复后等待的时间，期间持续检查" type="number" min="0" max="3600000" value="${index ? row.delayMs : 0}" ${index ? '' : 'disabled'}></label><div class="prep-row-actions"><button type="button" class="icon-button small" data-inj-action="up" data-index="${index}" title="上移" aria-label="上移第 ${index + 1} 项注入" ${index === 0 ? 'disabled' : ''}>${icon('ArrowUp')}</button><button type="button" class="icon-button small" data-inj-action="down" data-index="${index}" title="下移" aria-label="下移第 ${index + 1} 项注入" ${index === c.injections.length - 1 ? 'disabled' : ''}>${icon('ArrowDown')}</button><button type="button" class="icon-button small" data-inj-action="remove" data-index="${index}" title="删除注入" aria-label="删除第 ${index + 1} 项注入">${icon('Trash2')}</button></div></div>`).join('')}</div></div>`;
  }
  function anchorOptions(c) {
    return '<option value="">选择关联注入步骤</option>' + c.injections.map((row,index) => `<option value="${row.id}" ${row.id === c.anchorId ? 'selected' : ''}>第 ${index + 1} 项 / ${esc(parameters[row.parameter]?.name || '未选择参数')} / ${esc(row.value)}</option>`).join('');
  }
  function workView() {
    const c = selected(),p = param(c),run = state.run,override = state.override[c.parameter];
    const check = run?.checkResult;
    const result = check === 'passed' ? 'pass' : check === 'failed' || state.phase === 'prepareFailed' ? 'fail' : check === 'unknown' ? 'unknown' : '';
    const headline = run ? check ? `业务检查${titles[check]}` : run.ackAt === null ? '接收已开启 · 等待关联注入确认' : `正在检查${p.faultName}` : titles[state.phase];
    return `<div class="workspace">${sidebar()}<div class="workspace-body">${suiteSummary()}<div class="case-heading"><div><h1>${esc(c.name)}</h1><p>目标：${esc(p.faultName)} · 版本 ${esc(c.version)}</p></div><div class="case-actions">${button('edit','编辑用例','Settings2',active() || state.busy)}${button('save-case','保存','Save',active() || state.busy)}</div></div>
      <div class="flow-summary"><span>准备 <strong>${c.preparations.length} 项</strong></span>${icon('ChevronRight')}<span>正式注入 <strong>${c.injections.length} 项</strong></span>${icon('Activity')}<span><strong>并行检查${esc(p.faultName)}</strong> · 第 ${anchorIndex(c) + 1} 项确认后 ${c.responseMs} ms 内</span></div>
      <div class="run-content"><section class="steps"><div class="section-title"><h2>执行步骤</h2><span>按用例自动执行</span></div><div class="phase-title">测试前准备<i></i></div>
      ${stepRow(0,`依次设置 ${c.preparations.length} 个准备参数`,`逐项等待成功确认${c.checkBaseline ? `；全部完成后检查${p.faultName} = 0` : ''}`)}${preparationPreview(c)}<div class="phase-title">正式测试<i></i></div>
      ${stepRow(1,`执行 ${c.injections.length} 项正式注入`,'按确认后间隔执行；业务检查独立运行')}${injectionPreview(c)}${stepRow(2,`并行检查${p.faultName} = ${c.expected}`,`第 ${anchorIndex(c) + 1} 项成功回复起算；不等待全部注入完成`)}<div class="steps-foot">${icon('Info')}停止执行不会撤销已经生效的注入</div></section>
      <section class="telemetry"><div class="section-title"><h2>实时观测与判定</h2><span>与注入并行</span></div><div class="result-banner ${result}" id="result-banner"><div>${icon(check === 'passed' ? 'FileCheck2' : check === 'failed' ? 'CircleX' : active() ? 'Activity' : 'CircleDot')}<strong id="live-check-result" data-status="${check || 'pending'}">${esc(headline)}</strong></div><p>${esc(run?.checkReason || state.message || '尚未执行测试前准备。')}</p>${run ? `<div class="case-result-note">${badge(run.result ? `本用例：${titles[run.result]}` : run.formalComplete ? '注入已完成 · 检查未结束' : '注入尚未完成',run.result === 'unknown' ? 'amber' : 'neutral')}</div>` : ''}<div class="countdown"><span id="timer-text">${run?.early ? '确认前已报出' : `计时起点：第 ${anchorIndex(c) + 1} 项注入成功回复`}</span><span>期限 ${c.responseMs} ms</span></div><div class="progress-track"><div id="progress-value"></div></div></div>
      <div class="observation"><label>${esc(p.name)}</label><strong id="actual-value">${fmt(state.values[c.parameter])} <small style="display:inline;font-size:12px">${p.unit}</small></strong><small>覆盖状态：${override ? ({confirmed:'最后设置已确认',unconfirmed:'已提交，未确认',uncertain:'不确定',released:'取消已确认'}[override.status]) : '尚无确认的注入操作'}</small></div>
      <div class="observation"><label>${esc(p.fault)}<br>${esc(p.faultName)}</label><strong id="actual-fault" class="${state.faults[c.parameter] ? 'fault-bad' : 'fault-good'}">${state.faults[c.parameter]} <small style="display:inline;font-size:12px">${state.faults[c.parameter] ? '已报出' : '未报出'}</small></strong><small>目标：${c.expected} · 准备状态和历史故障不直接计为本次通过</small></div>
      <div class="chart-wrap"><div class="chart-caption"><span>本次参数与故障</span><span class="chart-keys"><span class="chart-key">参数</span><span class="chart-key fault">故障</span></span></div><canvas id="live-chart" aria-label="参数与故障模拟曲线"></canvas></div></section></div>${eventView()}</div></div>`;
  }
  function eventView() {
    return `<section class="event-section"><div class="event-heading"><h2>执行记录 <span class="muted">${state.events.length}</span></h2>${button('evidence','查看证据','FileSearch',!state.events.length)}</div><div class="table-scroll"><table class="event-table"><thead><tr><th>会话相对时间</th><th>阶段 / 方向</th><th>事件</th><th>详情 / 原始字节</th></tr></thead><tbody>${state.events.slice(-12).reverse().map(e => `<tr><td class="mono">${elapsed(e.time)}</td><td>${esc(e.kind)}</td><td>${esc(e.title)}</td><td class="event-detail">${esc(e.detail)}${e.raw ? `<br><code>${e.raw}</code>` : ''}</td></tr>`).join('')}</tbody></table>${state.events.length ? '' : '<div class="empty">暂无执行记录</div>'}</div></section>`;
  }
  function editorView() {
    const c = state.editorDraft || selected(),p = param(c),disabled = active() || state.busy;
    return `<form class="editor" id="case-form"><div class="editor-heading"><div><h1>用例设计</h1><p>${esc(c.name)} · 在线自动注入测试</p></div>${button('work','返回执行','ChevronLeft')}</div><fieldset ${disabled ? 'disabled' : ''} style="border:0;margin:0;padding:0;min-width:0">
      <section class="editor-section"><h2>基本信息</h2><div class="form-row"><label for="field-name">用例名称</label><input id="field-name" name="name" value="${esc(c.name)}" required></div></section>
      <section class="editor-section"><h2>01　测试前准备 <span>用例集自动执行；也可单项执行准备</span></h2>${preparationEditor(c)}<div class="form-row"><label>准备完成条件</label><div><div class="check-label">${icon('FileCheck2')}所有准备参数均收到成功回复</div><label class="check-label"><input name="checkBaseline" type="checkbox" ${c.checkBaseline ? 'checked' : ''}><span id="baseline-label">${esc(p.faultName)}必须为 0</span></label></div></div></section>
      <section class="editor-section"><h2>02　正式测试注入 <span>执行期间持续接收、实时检查</span></h2>${injectionEditor(c)}</section>
      <section class="editor-section"><h2>03　并行响应检查</h2><div class="form-row"><label for="field-signal">目标 DBC 信号</label><select id="field-signal" name="signal">${formalKeys.map(key => `<option value="${key}" ${key === c.parameter ? 'selected' : ''}>${esc(parameters[key].fault)} / ${esc(parameters[key].faultName)}</option>`).join('')}</select></div><div class="form-row"><label for="field-expected">期望值</label><select id="field-expected" name="expected"><option value="1" ${c.expected === '1' ? 'selected' : ''}>等于 1（故障报出）</option><option value="0" ${c.expected === '0' ? 'selected' : ''}>等于 0（故障未报出）</option></select></div><div class="form-row"><label for="field-response">响应期限</label><div class="with-unit"><input id="field-response" name="responseMs" type="number" min="1" max="60000" value="${c.responseMs}" required><span>ms</span></div></div><div class="form-row"><label for="field-anchor">关联注入步骤</label><select id="field-anchor" name="anchorId">${anchorOptions(c)}</select></div><div class="form-row"><label>响应计时起点</label><div class="check-label">关联步骤的注入成功回复</div></div></section>
      <div class="editor-actions">${button('save-editor','保存并返回','Save',disabled,'primary')}${button('preview','查看注入报文','FileCode2',disabled)}</div><div class="validation" id="editor-error" role="alert"></div></fieldset></form>`;
  }
  function historyView() {
    return `<section class="history"><h1>历史结果</h1>${suiteSummary()}<div class="table-scroll"><table><thead><tr><th>用例 / 运行</th><th>准备 / 正式注入</th><th>用例结论</th><th>实时检查 / 响应</th><th>证据</th></tr></thead><tbody>${state.history.map((run,index) => `<tr><td>${esc(run.definition.name)}<br><span class="muted mono">${run.id.slice(0,8)}${run.suiteId ? ` · 用例集 ${run.suiteId.slice(0,8)}` : ''}</span></td><td>${run.definition.preparations.length} / ${run.definition.injections.length} 项</td><td>${badge(titles[run.result],run.result === 'passed' ? 'green' : ['failed','prepareFailed'].includes(run.result) ? 'red' : 'amber')}</td><td>${run.checkResult ? titles[run.checkResult] : '--'} · ${run.early ? '确认前已报出' : run.elapsedMs === null ? '--' : `${run.elapsedMs} ms`} / ${run.definition.responseMs} ms</td><td><button data-history="${index}" class="icon-button" title="查看本次结果" aria-label="查看本次结果">${icon('FileSearch')}</button></td></tr>`).join('')}</tbody></table>${state.history.length ? '' : '<div class="empty">尚无本次会话的已结束运行</div>'}</div></section>`;
  }
  function render() {
    document.querySelectorAll('[data-view]').forEach(b => b.classList.toggle('active',b.dataset.view === state.view));
    $('#connection-indicator').className = `dot ${state.connected ? 'green' : 'red'}`;$('#source-label').textContent = `CANalyst-II · CAN${state.channel}`;
    $('#connection-button').title = $('#connection-button').ariaLabel = state.connected ? '断开模拟设备' : '连接模拟设备';$('#connection-button').innerHTML = icon(state.connected ? 'Unplug' : 'Plug');
    $('#dbc-name').textContent = state.dbc;$('[data-action="dbc"]').disabled = active() || state.busy;$('[data-action="open-case"]').disabled = active() || state.busy;
    $('#run-state').innerHTML = badge(titles[state.phase],['passed','ready'].includes(state.phase) ? 'green' : ['failed','prepareFailed'].includes(state.phase) ? 'red' : state.phase === 'unknown' ? 'amber' : active() ? 'blue' : 'neutral') + `<span class="run-title">${state.suite?.running ? `用例集 ${state.suite.cursor + 1} / ${state.suite.queue.length}` : '用例自动执行'}</span>`;
    if (state.suite?.outcome === 'completed') {
      const failed = state.suite.results.some(r => r.result !== 'passed');
      $('#run-state').innerHTML = badge(failed ? '用例集不通过' : '用例集通过',failed ? 'red' : 'green') + `<span class="run-title">${state.suite.results.length} 项已完成</span>`;
    }
    $('#suite-button').disabled = active() || state.busy || !state.connected || state.view === 'editor';
    $('#prepare-button').disabled = active() || state.busy || !state.connected || state.view === 'editor';$('#prepare-button').innerHTML = icon('ListChecks') + (state.phase === 'ready' || state.run?.result ? '重新准备' : '执行准备');
    $('#start-button').disabled = active() || state.busy || !state.connected || state.view === 'editor' || state.prepared?.signature !== signature();$('#stop-button').disabled = !active();$('#cancel-button').disabled = active() || state.busy || !state.connected;
    $('#scenario-select').value = state.scenario;$('#scenario-select').disabled = active() || state.busy;
    $('#main').innerHTML = state.view === 'editor' ? editorView() : state.view === 'history' ? historyView() : workView();
    $('#status-message').textContent = state.status;$('#footer-stat').textContent = `Tx ${state.operations.length} · 确认 ${state.acks}`;
    document.querySelectorAll('[data-icon]').forEach(host => {host.innerHTML = icon(host.dataset.icon);host.classList.add('icon-host');});
    updateTimer();requestAnimationFrame(drawChart);
  }
  function updateTimer() {
    const run = state.run;
    if ($('#next-injection-timer')) $('#next-injection-timer').textContent = run?.nextDueAt && !run.result ? `下一项注入还需 ${Math.max(0,Math.ceil(run.nextDueAt - now()))} ms · 业务检查持续运行` : '';
    if (!$('#timer-text') || !run || run.ackAt === null) return;
    const duration = run.early ? 0 : run.checkResult === 'passed' ? run.elapsedMs : Math.max(0,Math.min((run.checkFinishedAt || now()) - run.ackAt,Number(run.definition.responseMs)));
    $('#timer-text').textContent = run.early ? '确认前已报出' : `确认后 ${Math.round(duration)} ms`;
    $('#progress-value').style.width = `${Math.min(100,duration / run.definition.responseMs * 100)}%`;
  }
  function drawChart() {
    const canvas = $('#live-chart');if (!canvas) return;
    const rect = canvas.getBoundingClientRect();if (!rect.width || !rect.height) return;
    const dpr = window.devicePixelRatio || 1;
    canvas.width = Math.round(rect.width * dpr);canvas.height = Math.round(rect.height * dpr);
    const ctx = canvas.getContext('2d');ctx.scale(dpr,dpr);const w = rect.width,h = rect.height;
    ctx.fillStyle = '#fff';ctx.fillRect(0,0,w,h);ctx.strokeStyle = '#e8edf3';ctx.lineWidth = 1;
    for (let i = 0;i < 5;i++) {const y = 8 + i * (h - 24) / 4;ctx.beginPath();ctx.moveTo(0,y);ctx.lineTo(w,y);ctx.stroke();}
    const points = state.points.filter(p => p.key === selected().parameter);
    const values = points.length ? points : [{time:state.origin,value:state.values[selected().parameter],fault:state.faults[selected().parameter]}];
    const initialValue = Number(selected().preparations.find(row => row.parameter === selected().parameter)?.value ?? param().normal);
    const injectedValues = selected().injections.filter(row => row.parameter === selected().parameter).map(row => Number(row.value));
    const min = Math.min(...values.map(p => p.value),...injectedValues,initialValue);
    const max = Math.max(...values.map(p => p.value),...injectedValues,initialValue),span = max - min || 1;
    const t0 = values[0].time,t1 = Math.max(t0 + 1200,values[values.length - 1].time + 100);
    function line(color,ordinate) {ctx.strokeStyle = color;ctx.lineWidth = 1.5;ctx.beginPath();let lastY;values.forEach((p,i) => {const x = 4 + (p.time - t0) / (t1 - t0) * (w - 8),y = ordinate(p);if (!i) ctx.moveTo(0,y);else ctx.lineTo(x,lastY);ctx.lineTo(x,y);lastY = y;});ctx.lineTo(w,lastY);ctx.stroke();}
    line('#3d7fc2',p => 9 + (max - p.value) / span * (h - 29));line('#c25c66',p => p.fault ? 16 : h - 15);
    ctx.fillStyle = '#94a1ad';ctx.font = '9px Segoe UI';ctx.fillText('会话相对时间',3,h - 2);
  }
  function modal(title,body,actions = button('close-modal','关闭','CircleX')) {
    $('#modal-content').innerHTML = `<header class="modal-head"><h2>${esc(title)}</h2><button class="icon-button quiet" data-action="close-modal" title="关闭" aria-label="关闭">${icon('CircleX')}</button></header><div class="modal-body">${body}</div><footer class="modal-actions">${actions}</footer>`;
    if (!$('#modal').open) $('#modal').showModal();
  }
  function readEditor() {
    const data = new FormData($('#case-form'));
    return {...selected(),name:String(data.get('name')).trim(),parameter:data.get('signal'),preparations:[...document.querySelectorAll('.prep-editor-row')].map(row => ({id:row.dataset.rowId,parameter:row.querySelector('.prep-parameter').value,value:row.querySelector('.prep-value').value.trim()})),injections:[...document.querySelectorAll('.inj-editor-row')].map((row,index) => ({id:row.dataset.rowId,parameter:row.querySelector('.inj-parameter').value,value:row.querySelector('.inj-value').value.trim(),delayMs:index ? row.querySelector('.inj-delay').value.trim() === '' ? NaN : Number(row.querySelector('.inj-delay').value) : 0})),anchorId:data.get('anchorId'),expected:data.get('expected'),responseMs:Number(data.get('responseMs')),checkBaseline:data.has('checkBaseline')};
  }
  function saveEditor() {
    try {const c = readEditor();validate(c);state.cases[state.cases.findIndex(item => item.id === state.selected)] = c;state.editorDraft = null;state.suite = null;state.caseStatuses = {};invalidate('用例配置已更新，原准备状态失效，请重新执行准备。');state.dirty = true;state.view = 'work';render();notify('已更新本次模拟用例；未发送任何报文。');}
    catch(error) {$('#editor-error').textContent = error.message;}
  }
  function showEvidence(run = state.run) {
    const events = run?.events || state.events;
    modal(run?.result ? `${run.definition.name} · ${titles[run.result]}` : '执行证据',`${run?.reason ? `<p class="${run.result === 'failed' ? 'text-red' : ''}">${esc(run.reason)}</p>` : ''}<dl><dt>请求 / 回复 ID</dt><dd class="mono">0x18FF7AE5 / 0x18FF7BE5</dd><dt>实时检查</dt><dd>${run?.checkResult ? titles[run.checkResult] : '尚未得出结论'}${run?.checkReason ? `：${esc(run.checkReason)}` : ''}</dd><dt>响应计时起点</dt><dd>关联第 ${anchorIndex(run?.definition || selected()) + 1} 项注入的匹配成功回复</dd><dt>步骤间隔</dt><dd>上一项成功回复后等待；并行检查不暂停</dd><dt>收尾</dt><dd>没有隐含取消或恢复；只执行用例明确列出的步骤</dd></dl><pre>${esc(events.map(e => `${elapsed(e.time)}  ${e.kind}  ${e.title}\n  ${e.detail}${e.raw ? `\n  ${e.raw}` : ''}`).join('\n\n'))}</pre>`);
  }
  const actions = {
    prepare,start,stop,connection,'cancel-injection':cancelInjection,reset,'run-suite':runSuite,
    'confirm-cancel':() => {if (active() || state.busy || !state.connected) return;const key = $('#cancel-target').value;if (!parameters[key]) return;$('#modal').close();invalidate(`正在单独取消${parameters[key].name}注入。`);state.phaseToken++;operation({parameter:key},'0','cancel',true,op => {state.status = op.status === 'confirmed' ? `${parameters[key].name}取消已确认，其他覆盖未自动取消。` : '取消未获成功确认，覆盖状态不确定。';});},
    edit:() => {state.editorDraft = clone(selected());state.view = 'editor';render();},work:() => {state.editorDraft = null;state.view = 'work';render();},'save-editor':saveEditor,
    'save-case':() => {state.dirty = false;notify('用例已保存在本次原型会话中，未写入文件。');},'close-modal':() => $('#modal').close(),evidence:() => showEvidence(),
    inspect:() => modal('模拟状态',`<pre>${esc(JSON.stringify({phase:state.phase,prepared:state.prepared,run:state.run,operations:state.operations,overrides:state.override},null,2))}</pre>`),
    preview:() => {try {const c = readEditor();validate(c);modal('注入报文预览',`${c.preparations.map((row,index) => `<h3>准备 ${index + 1} · ${esc(param(row).name)} ${esc(displayValue(row.parameter,row.value))}</h3><pre>0x18FF7AE5  ${bytes(row,row.value,false,(state.sequence + index) & 255)}</pre>`).join('')}${c.injections.map((row,index) => `<h3>正式 ${index + 1} · ${esc(param(row).name)} ${esc(displayValue(row.parameter,row.value))}</h3><p>${index ? `上一项成功回复后等待 ${row.delayMs} ms` : '立即执行'}${row.id === c.anchorId ? ' · 本步骤成功回复是响应检查起点' : ''}</p><pre>0x18FF7AE5  ${bytes(row,row.value,false,(state.sequence + c.preparations.length + index) & 255)}</pre>`).join('')}<p>仅预览，不发送。实际序号在提交时分配。</p>`);} catch(error) {$('#editor-error').textContent = error.message;}},
    dbc:() => modal('DBC 绑定',`<dl><dt>模拟 DBC</dt><dd>${esc(state.dbc)}</dd><dt>业务信号</dt><dd>${formalKeys.map(key => esc(parameters[key].fault)).join('<br>')}</dd></dl><p>此原型使用内置示例信号，不读取实际 DBC 文件。</p>`),
    'open-case':() => modal('打开用例',state.cases.map(c => `<button class="case-choice" data-case="${c.id}"><strong>${esc(c.name)}</strong><small>${c.preparations.length} 项准备 → ${c.injections.length} 项正式注入 · 并行检查</small></button>`).join('')),
    settings:() => modal('运行设置',`<div class="form-row"><label for="setting-channel">模拟通道</label><select id="setting-channel" ${active() || state.busy ? 'disabled' : ''}><option value="1" ${state.channel === 1 ? 'selected' : ''}>CAN1</option><option value="2" ${state.channel === 2 ? 'selected' : ''}>CAN2</option></select></div><dl><dt>注入通讯等待</dt><dd>固定 1 秒</dd><dt>故障响应起点</dt><dd>正式注入确认成功</dd><dt>时间显示</dt><dd>模拟会话相对时间</dd></dl><p>此处仅供交互评审；没有连接设备，也不能据此确认实物响应精度。</p>`),
    help:() => modal('用例执行帮助',`<h3>1. 整集运行与多参数准备</h3><p>“运行用例集”依次自动执行所有用例；每项自己的准备清单逐项确认后，才进入正式测试。参数可添加、删除、调整顺序。部分准备成功不会因后续失败自动回滚。</p><h3>2. 多项正式注入与间隔</h3><p>正式注入每行独立选择参数和值。第 1 项立即执行；第 2 项起，“确认后间隔”表示从上一项成功回复开始再等待多少毫秒，达到后提交本项。0 ms 表示上一项确认后立即继续，仍不允许同时存在两个未完成请求。</p><h3>3. 实时检查，不等待注入结束</h3><p>第一项正式注入前已开启接收。响应检查选择一个“关联注入步骤”，该步骤成功回复开始计算响应期限；其提交后、确认前的新目标采样也保留。检查在后续注入、等待间隔和等待回复期间持续进行，形成结果后立即显示，迟到恢复不改写结果。</p><p>示例：第 1 项注入 2 V，成功回复后检查 500 ms；第 2 项等 1000 ms 再明确注入 3.6 V。若 180 ms 报出欠压，检查立即通过，此时第 2 项还没发送。3.6 V 是用例明确配置的动作，不是停止时的自动恢复。</p><h3>4. 检查结论与用例结论</h3><p>原型暂按：检查一旦通过或不通过便保留，正式清单继续执行；全部注入成功且检查结束后才汇总当前用例、进入下一用例。后续注入失败时，保留先前的检查结果，但整个用例为无法判定并停止后续。纯业务不通过在当前清单结束后按整集策略继续。</p><h3>5. 停止与取消注入</h3><p>停止取消剩余间隔等待、后续注入与后续用例，不跳到清单中的恢复步骤。已提交指令不能撤回。单独取消时需选择参数并收到成功回复，不自动取消其他覆盖。</p><h3>6. 原型边界</h3><p>注入列表支持 V1.2 参数字典，外部信号填 4 个原始字节。当前每个用例仍只有一项可关联步骤的响应检查，示例目标为欠压、过温、过流，不是完整 BMS 仿真或正式 V2 文件格式。只在内存模拟，不连接硬件。</p>`)
  };
  document.addEventListener('click',e => {
    const view = e.target.closest('[data-view]');if (view) {state.view = view.dataset.view;state.editorDraft = null;render();return;}
    const prepAction = e.target.closest('[data-prep-action]');
    if (prepAction) {
      e.preventDefault();if (prepAction.disabled || active() || state.busy) return;
      const c = readEditor(),index = Number(prepAction.dataset.index),action = prepAction.dataset.prepAction;
      if (action === 'add') c.preparations.push({id:crypto.randomUUID(),parameter:'',value:''});
      if (action === 'remove') c.preparations.splice(index,1);
      const other = action === 'up' ? index - 1 : index + 1;
      if (['up','down'].includes(action) && other >= 0 && other < c.preparations.length) [c.preparations[index],c.preparations[other]] = [c.preparations[other],c.preparations[index]];
      state.editorDraft = c;render();return;
    }
    const injAction = e.target.closest('[data-inj-action]');
    if (injAction) {
      e.preventDefault();if (injAction.disabled || active() || state.busy) return;
      const c = readEditor(),index = Number(injAction.dataset.index),action = injAction.dataset.injAction;
      if (action === 'add') c.injections.push({id:crypto.randomUUID(),parameter:'',value:'',delayMs:0});
      if (action === 'remove') c.injections.splice(index,1);
      const other = action === 'up' ? index - 1 : index + 1;
      if (['up','down'].includes(action) && other >= 0 && other < c.injections.length) [c.injections[index],c.injections[other]] = [c.injections[other],c.injections[index]];
      if (c.injections[0]) c.injections[0].delayMs = 0;
      state.editorDraft = c;render();return;
    }
    const choice = e.target.closest('[data-case]');
    if (choice && !choice.disabled && !active() && !state.busy) {
      state.selected = choice.dataset.case;state.editorDraft = null;invalidate('已切换用例，请执行测试前准备。');state.view = 'work';
      const result = state.suite?.results.find(r => r.definition.id === state.selected);
      if (result) {
        state.run = clone(result);state.phase = result.result;state.message = result.reason;state.status = '正在查看本次用例集的已保存结果；未重新发送。';
        state.prepStates = result.preparation.map(op => op.status === 'confirmed' ? 'done' : 'failed');
        state.injStates = result.definition.injections.map(row => {const op = result.formal?.find(o => o.rowId === row.id);return op ? op.status === 'confirmed' ? 'done' : 'failed' : 'pending';});
        state.steps = ['done','done',result.result === 'passed' ? 'done' : 'failed'];state.stepDetails = ['准备参数全部确认','正式注入已确认',result.reason];
        if (result.result === 'prepareFailed') {state.steps = ['failed','pending','pending'];state.stepDetails = [result.reason,'未执行','未执行'];}
        if (result.result === 'unknown') {state.steps = ['done','failed','pending'];state.stepDetails = ['准备参数全部确认',result.reason,'未进入有效业务判定'];}
      }
      if ($('#modal').open) $('#modal').close();render();return;
    }
    const history = e.target.closest('[data-history]');if (history) {showEvidence(state.history[Number(history.dataset.history)]);return;}
    const action = e.target.closest('[data-action]');if (action && !action.disabled) {e.preventDefault();actions[action.dataset.action]?.();}
  });
  document.addEventListener('submit',e => {if (e.target.id === 'case-form') {e.preventDefault();saveEditor();}});
  document.addEventListener('change',e => {
    if (e.target.id === 'scenario-select') {state.scenario = e.target.value;state.status = '模拟情景已切换，仅影响后续操作。';$('#status-message').textContent = state.status;}
    if (e.target.id === 'setting-channel') {state.channel = Number(e.target.value);invalidate('已变更通道，原准备状态失效。');render();}
    if (e.target.id === 'field-signal') $('#baseline-label').textContent = `${parameters[e.target.value].faultName}必须为 0`;
    if (e.target.classList.contains('prep-parameter')) {const row = e.target.closest('.prep-editor-row'),p = parameters[e.target.value];row.querySelector('.with-unit span').textContent = p?.unit || '';row.querySelector('.prep-value').placeholder = p?.raw ? '00 00 00 00' : '输入数值';}
    if (e.target.classList.contains('inj-parameter')) {const row = e.target.closest('.inj-editor-row'),p = parameters[e.target.value];row.querySelector('.with-unit span').textContent = p?.unit || '';row.querySelector('.inj-value').placeholder = p?.raw ? '00 00 00 00' : '输入数值';}
    if (e.target.classList.contains('inj-parameter') || e.target.classList.contains('inj-value')) {const c = readEditor();$('#field-anchor').innerHTML = anchorOptions(c);}
  });
  window.addEventListener('resize',drawChart);setInterval(updateTimer,50);
  window.M26Prototype = {snapshot:() => clone(state),reset};
  reset();
})();
