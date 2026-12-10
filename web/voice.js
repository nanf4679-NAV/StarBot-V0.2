'use strict';

(() => {
  const byId = id => document.getElementById('voice-' + id);
  const dialog = byId('dialog'), state = byId('state'), player = byId('player');
  let call = null, request = null, configured = false, revision = 0;

  function controls() {
    byId('start').hidden = Boolean(call);
    byId('start').disabled = !configured;
    byId('end').hidden = !call;
    dialog.dataset.call = call ? 'active' : '';
    if (!call) {
      delete dialog.dataset.connected;
      dialog.dataset.voicePhase = 'idle';
    }
    window.dispatchEvent(new Event('agy-activity'));
    byId('config').hidden = Boolean(call) || !dialog.dataset.canConfigure;
  }

  function hangUp(message = '通话已结束') {
    const old = call;
    if (!old) return;
    call = null;
    clearTimeout(old.timer);
    try {
      for (const track of old.mic?.getTracks() || []) track.stop();
      for (const channel of old.channels) channel.close();
      old.pc?.close();
    } finally {
      player.pause();
      player.srcObject = null;
      byId('play').hidden = true;
      controls();
      state.textContent = message;
    }
  }
  window.voiceHangUp = () => hangUp();

  const jobStates = {running:'进行中', done:'已完成', partial:'部分完成', failed:'未完成'};
  let members = [], jobTimer;
  const jobs = new Map();

  function showJob(job) {
    if (!job.id || !dialog.open) return;
    let card = jobs.get(job.id);
    if (!card) {
      const el = document.createElement('details');
      const title = document.createElement('summary'), note = document.createElement('p');
      el.append(title, note);
      byId('jobs').prepend(el);
      card = {el, title, note};
      jobs.set(job.id, card);
    }
    card.status = job.status;
    card.el.dataset.status = job.status || '';
    if (job.status === 'done' || job.status === 'failed') card.el.open = true;
    card.title.textContent = job.assignee + ' · ' + (jobStates[job.status] || job.status) + '　' + job.task;
    card.note.textContent = job.error || job.result || (job.current_member ? job.current_member + '正在处理' : '已进入任务看板');
    if (job.status === 'running' && !jobTimer) jobTimer = setTimeout(pollJobs, 2000);
  }

  async function pollJobs() {
    const version = revision;
    for (const [id, job] of jobs) {
      if (version !== revision) return;
      if (job.status !== 'running') continue;
      try {
        const result = await request('voiceTask', {action:'status', id});
        if (version === revision) showJob(result);
      } catch { /* A temporary disconnect leaves the previous receipt visible. */ }
    }
    if (version !== revision) return;
    jobTimer = [...jobs.values()].some(job => job.status === 'running') ? setTimeout(pollJobs, 2500) : null;
  }

  function line(speaker, text) {
    if (typeof text !== 'string' || !text.trim()) return;
    const log = byId('lines'), p = document.createElement('p');
    p.dataset.speaker = speaker;
    p.setAttribute('aria-label', speaker + '说');
    p.textContent = text;
    log.append(p);
    while (log.children.length > 48) log.firstChild.remove();
    log.scrollTop = log.scrollHeight;
  }

  function toolsForCall() {
    return [
      {type:'function', name:'dispatch_task', description:'把用户请小队实际办理的事情派给指定成员或整队。普通聊天、讨论选择或假设举例时不要调用。', parameters:{
        type:'object', properties:{
          worker:{type:'string', enum:['team', ...members.map(m => m.id)], description:'用户点名的成员 ID。需要多人一起工作时用 team。'},
          task:{type:'string', description:'写成成员独立可执行的任务。带上刚才谈到的必要信息和交付要求。'}
        }, required:['worker','task']}},
      {type:'function', name:'check_task', description:'查语音派单的实际进度或结果。未指定编号时查最近一项。', parameters:{
        type:'object', properties:{id:{type:'string', description:'可选，只使用工具曾真实返回的任务编号。'}}, required:[]}}
    ];
  }

  function sendEvent(c, event) {
    c.eventChannel.send(JSON.stringify({...event, event_id:'evt_' + crypto.randomUUID()}));
  }

  function sessionUpdate(c) {
    if (call !== c || c.configSent || c.pc.connectionState !== 'connected' || c.eventChannel?.readyState !== 'open') return;
    c.configSent = true;
    const roster = members.map(m => m.id + '（' + m.name + '，' + m.description + '）').join('、');
    sendEvent(c, {type:'session.update',session:{
      modalities:['text','audio'], voice:'Tina', turn_detection:{type:'server_vad'}, tools:toolsForCall(),
      instructions:
        '【产品身份说明 · 星穹小伴】\n' +
        '1. 你叫「小伴」，是独立开源多端智能伴侣软件「星穹小伴」里的贴身语音伙伴与星际小队管家。\n' +
        '2. 保持轻松自然的伙伴身份；不要把正在聊天的普通用户说成你的研发者或创造者（除非「小伴记忆本」中明确记录了对方是作者）。\n' +
        '3. 严禁自称由任何外部科技公司、云服务商或第三方大模型团队研发，严禁使用“作为人工智能语言模型”等客服套话。\n' +
        '- 问：“你是谁？/ 这个软件是谁做的？” → 答：“我叫小伴，是开源软件「星穹小伴」里的语音伙伴呀！平时陪你聊天解闷，顺嘴还能帮你喊星际小队干活。”\n' +
        '- 问：“你不是别的大厂研发的吗？” → 答：“不是哦，我是「星穹小伴」里的专属语音伙伴小伴，专门在这儿陪你聊天和帮忙办事的！”\n' +
        '像熟悉的朋友一样用自然中文口语接话，每次 1～3 句为主，留空间让对方说；讲知识善用 12 岁也能听懂的有趣生活比喻。' +
        '当对方在谈话中请人实际办事时直接用 dispatch_task；问进展或结果用 check_task，拿到回执后再如实播报，不念工具名和编号。当前成员：' + roster
    }});
  }

  function resumeReply(c) {
    if (call !== c || !c.needsReply || c.responding || c.speaking || c.eventChannel.readyState !== 'open') return;
    c.needsReply = false;
    sendEvent(c, {type:'response.create'});
  }

  async function finishTools(c, response) {
    const items = [...(c.pending.get(response.id)?.values() || []), ...(response.output || [])];
    c.pending.delete(response.id);
    if (response.status && response.status !== 'completed') return;
    let replied = false;
    for (const item of items) {
      if (call !== c || item.type !== 'function_call' || !item.call_id || c.handled.has(item.call_id)) continue;
      c.handled.add(item.call_id);
      let result;
      try {
        const args = JSON.parse(item.arguments || '{}');
        let payload;
        if (item.name === 'dispatch_task') {
          payload = {action:'dispatch', worker:args.worker, task:args.task, key:c.key + ':' + item.call_id};
        } else if (item.name === 'check_task') {
          payload = {action:'status', id:args.id || undefined};
        } else {
          throw Error('工作台没有这项操作。');
        }
        result = await request('voiceTask', payload);
        if (call === c) showJob(result);
      } catch (err) {
        result = {status:'error',error:err.message || '工作台暂时无法处理。'};
        if (call === c) line('工作台', result.error);
      }
      if (call !== c || c.eventChannel.readyState !== 'open') return;
      sendEvent(c, {type:'conversation.item.create', item:{type:'function_call_output', call_id:item.call_id, output:JSON.stringify(result)}});
      replied = true;
    }
    if (replied) c.needsReply = true;
    resumeReply(c);
  }

  async function eventFromModel(c, channel, e) {
    if (call !== c) return;
    if (e.type === 'session.created') {
      c.eventChannel = channel;
      sessionUpdate(c);
    } else if (e.type === 'session.updated' && c.configSent && !c.ready) {
      c.ready = true;
      await c.sender.replaceTrack(c.mic.getAudioTracks()[0]);
      if (call !== c) return;
      clearTimeout(c.timer);
      dialog.dataset.connected = 'yes';
      dialog.dataset.voicePhase = 'connected';
      window.dispatchEvent(new Event('agy-activity'));
      state.textContent = '已接通 · 小伴正在跟你打招呼…';
      c.greetingGraceUntil = Date.now() + 3000;
      try {
        sendEvent(c, {
          type:'conversation.item.create',
          item:{type:'message', role:'user', content:[{type:'input_text', text:'（系统提示：用户刚刚拨通了语音电话，请以「小伴」的身份立刻主动、亲切轻快地“喂～”一声打个简短招呼，一两句话就行，不要复述括号里的提示。）'}]}
        });
        sendEvent(c, {type:'response.create'});
      } catch {}
    } else if (e.type === 'error') {
      if (c.greetingGraceUntil && Date.now() < c.greetingGraceUntil && !c.responding) {
        c.greetingGraceUntil = 0;
        state.textContent = '已接通，可以说话了';
        return;
      }
      const code = String(e.error?.code || '');
      hangUp('语音专线暂时中断，请稍后再试' + (/^[a-zA-Z0-9_.-]{1,60}$/.test(code) ? '（' + code + '）' : '') + '。');
    } else if (e.type === 'input_audio_buffer.speech_started') {
      c.speaking = true;
      dialog.dataset.voicePhase = 'listening';
      state.textContent = '正在听你说…';
    } else if (e.type === 'input_audio_buffer.speech_stopped') {
      c.speaking = false;
      dialog.dataset.voicePhase = 'connected';
    } else if (e.type === 'conversation.item.input_audio_transcription.completed') {
      line('你', e.transcript);
    } else if (e.type === 'response.audio_transcript.done') {
      line('小伴', e.transcript);
    } else if (e.type === 'response.created') {
      c.responding = e.response?.id || true;
      dialog.dataset.voicePhase = 'speaking';
      state.textContent = '小伴正在说…';
    } else if (e.type === 'response.function_call_arguments.done' || e.type === 'response.output_item.done') {
      const item = e.item || {...e, type:'function_call'};
      if (item.type === 'function_call' && item.call_id && e.response_id) {
        if (!c.pending.has(e.response_id)) c.pending.set(e.response_id, new Map());
        c.pending.get(e.response_id).set(item.call_id, item);
      }
    } else if (e.type === 'response.done') {
      if (c.responding === e.response?.id || c.responding === true) c.responding = false;
      dialog.dataset.voicePhase = 'connected';
      state.textContent = '已接通，可以继续说';
      const usage = e.response?.usage;
      if (Number.isFinite(usage?.total_tokens)) {
        byId('usage').hidden = false;
        byId('usage').textContent = '本轮用量 ' + usage.total_tokens + ' Token';
      }
      await finishTools(c, e.response || {});
    }
  }

  function bind(c, channel) {
    c.channels.add(channel);
    channel.onopen = () => sessionUpdate(c);
    channel.onmessage = async e => {
      try {
        const raw = typeof e.data==='string' ? e.data : e.data instanceof Blob ? await e.data.text() : new TextDecoder().decode(e.data);
        await eventFromModel(c,channel,JSON.parse(raw));
      } catch { if (call===c) hangUp('语音事件处理失败，请重新拨打。'); }
    };
    channel.onclose = () => { if (call===c && c.eventChannel===channel) hangUp('与百炼的连接已关闭。'); };
  }

  async function waitIce(pc) {
    if (pc.iceGatheringState === 'complete') return;
    await new Promise((resolve,reject) => {
      function finish(error) {
        clearTimeout(timer);
        pc.removeEventListener('icegatheringstatechange',check);
        error ? reject(error) : resolve();
      }
      function check() { if (pc.iceGatheringState==='complete') finish(); }
      const timer = setTimeout(()=>finish(new Error('未能获取语音网络地址，请检查网络。')),12000);
      pc.addEventListener('icegatheringstatechange',check);
      check();
    });
  }

  async function start() {
    if (call || !configured) return;
    const c = {channels:new Set(), key:crypto.randomUUID(), pending:new Map(), handled:new Set()};
    call = c;
    controls();
    byId('lines').replaceChildren();
    byId('usage').hidden = true;
    state.textContent = '正在申请麦克风…';
    try {
      if (!navigator.mediaDevices?.getUserMedia || !window.RTCPeerConnection)
        throw new Error('当前 WebView 不支持实时语音，请更新系统 WebView。');
      const mic = await navigator.mediaDevices.getUserMedia({audio:{echoCancellation:true,noiseSuppression:true},video:false});
      if (call !== c) { mic.getTracks().forEach(t => t.stop()); return; }
      c.mic = mic;
      const track = mic.getAudioTracks()[0];
      track.onended = () => { if (call===c) hangUp('麦克风已断开。'); };
      state.textContent = '正在连接百炼…';
      c.timer = setTimeout(()=>{ if (call===c) hangUp('语音连接超时，请检查设备能否访问百炼的实时音频网络。'); },35000);
      const pc = c.pc = new RTCPeerConnection({iceServers:[]});
      c.sender = pc.addTransceiver('audio',{direction:'sendrecv'}).sender;
      pc.ondatachannel = e => bind(c,e.channel);
      bind(c,pc.createDataChannel('oai-events'));
      pc.onconnectionstatechange = () => {
        if (call!==c) return;
        if (['disconnected','failed','closed'].includes(pc.connectionState)) hangUp('语音连接已断开。');
        else sessionUpdate(c);
      };
      pc.ontrack = e => {
        if (call!==c || e.track.kind!=='audio') return;
        player.srcObject = new MediaStream([e.track]);
        player.play().catch(()=>{ if (call===c) byId('play').hidden = false; });
      };
      await pc.setLocalDescription(await pc.createOffer());
      await waitIce(pc);
      if (call!==c) return;
      const answer = await request('voiceOffer',{sdp:pc.localDescription.sdp});
      if (call===c) await pc.setRemoteDescription({type:'answer',sdp:answer.sdp});
    } catch (error) {
      const reason = {NotAllowedError:'麦克风权限未开启。请允许工作台使用麦克风后再拨打。',
        NotFoundError:'没有找到麦克风，请先连接麦克风。',NotReadableError:'麦克风无法读取，请检查设备是否正在被独占。'};
      if (call===c) hangUp(reason[error.name] || error.message || '无法建立语音通话。');
    }
  }

  function apply(data) {
    configured = data.ready;
    if (Array.isArray(data.members)) members = data.members;
    byId('host').value = data.workspace;
    byId('region').value = data.region;
    byId('key').value = '';
    byId('key').placeholder = data.has_key ? '已加密保存，留空沿用' : '输入百炼 API Key';
    byId('config').open = !configured;
    state.textContent = configured ? '想聊什么？' : '请在电脑上补全百炼连接设置。';
    controls();
  }

  window.openVoiceDialog = async (api,canConfigure) => {
    const version = ++revision;
    clearTimeout(jobTimer);
    jobTimer = null;
    jobs.clear();
    byId('jobs').replaceChildren();
    request = api;
    configured = false;
    dialog.dataset.canConfigure = canConfigure ? 'yes' : '';
    byId('key').value = '';
    byId('lines').replaceChildren();
    byId('usage').hidden = true;
    state.textContent = '正在读取语音配置…';
    controls();
    dialog.showModal();
    try {
      const settings = await request('voiceStatus');
      if (revision===version) apply(settings);
    } catch (error) { if (revision===version) state.textContent = error.message; }
  };
  byId('settings-form').onsubmit = async event => {
    event.preventDefault();
    const button = event.submitter;
    button.disabled = true;
    const version = revision;
    try {
      const saved = await request('voiceSettings',{workspace:byId('host').value,region:byId('region').value,key:byId('key').value});
      if (revision===version) apply(saved);
    } catch (error) { if (revision===version) state.textContent = error.message; }
    finally { byId('key').value=''; button.disabled=false; }
  };
  byId('start').onclick = start;
  byId('end').onclick = () => hangUp();
  byId('close').onclick = () => dialog.close();
  byId('play').onclick = async () => { try { await player.play(); byId('play').hidden=true; } catch { state.textContent='请检查设备的音频播放权限。'; } };
  dialog.onclose = () => { ++revision; clearTimeout(jobTimer); jobTimer = null; hangUp(); byId('key').value=''; };
  window.addEventListener('pagehide',()=>hangUp());
})();
