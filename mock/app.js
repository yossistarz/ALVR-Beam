const $ = selector => document.querySelector(selector);
const paths = {
  brand: '<path fill="currentColor" stroke="none" d="M0 21 10 3h5L5 21zm8 0 4.5-8H17l-2.3 4H18L14 10l2.6-4.6L25 21z"/>',
  pc: '<rect x="2" y="3" width="20" height="14" rx="2"/><path d="M12 17v4m-5 0h10"/>',
  phone: '<rect x="6" y="2" width="12" height="20" rx="3"/><path d="M11 19h2"/>',
  devices: '<path d="M12 16H3V4h16v2M8 16v4H5h7"/><rect x="15" y="9" width="7" height="12" rx="1.5"/>',
  glasses: '<path d="M2 9l3-4m17 4-3-4M2 10q4-2 10 0 6-2 10 0l-1 6q-1 2-6 1l-2-4h-2l-2 4q-5 1-6-1z"/>',
  sliders: '<path d="M3 7h4m4 0h10M3 17h10m4 0h4"/><circle cx="9" cy="7" r="2"/><circle cx="15" cy="17" r="2"/>',
  down: '<path d="m6 9 6 6 6-6"/>',
  reset: '<path d="M3 5v6h6M3 11a9 9 0 1 1 2 7"/>',
  wifi: '<path d="M2 8q10-9 20 0M5.5 12q6.5-6 13 0M9 16q3-3 6 0M12 20h.1"/>',
  signal: '<path stroke-width="3" d="M4 18v-2m5 2v-6m5 6V8m5 10V4"/>',
  battery: '<rect x="1" y="6" width="19" height="12" rx="3"/><path d="M23 10v4"/><path stroke-width="6" d="M6 12h9"/>',
  gear: '<circle cx="12" cy="12" r="3"/><path d="m10 2-.8 2.5-1.8.9-2.6-.5-2.2 4 1.9 2v2.2l-1.9 2 2.2 4 2.6-.5 1.8.9L10 22h4l.8-2.5 1.8-.9 2.6.5 2.2-4-1.9-2v-2.2l1.9-2-2.2-4-2.6.5-1.8-.9L14 2z"/>',
  arrow: '<path d="M4 12h16m-7-7 7 7-7 7"/>',
  back: '<path d="M20 12H4m7 7-7-7 7-7"/>',
  chip: '<rect x="5" y="5" width="14" height="14" rx="2"/><path d="M9 2v3m6-3v3M9 19v3m6-3v3M2 9h3m-3 6h3m14-6h3m-3 6h3M9 9h6v6H9z"/>',
  network: '<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3q-8 9 0 18 8-9 0-18"/>',
  focus: '<circle cx="12" cy="12" r="7"/><path d="M2 12h6m8 0h6M12 2v6m0 8v6"/>',
  sound: '<path d="M3 9h4l6-5v16l-6-5H3zm14 0q3 3 0 6m3-9q5 6 0 12"/>',
  mute: '<path d="M3 9h4l6-5v16l-6-5H3zm14 1 5 5m0-5-5 5"/>',
  grid: '<path d="M3 3h7v7H3zm11 0h7v7h-7zM3 14h7v7H3zm11 0h7v7h-7z"/>',
  chart: '<path d="M2 13h5l4-9 4 16 3-7h4"/>',
  warning: '<circle cx="12" cy="12" r="9"/><path d="M12 7v6m0 4h.1"/>',
};
function icon(name) {
  return `<svg class="icon ${name}" aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">${paths[name]}</svg>`;
}
document.querySelectorAll('[data-icon]').forEach(el => el.outerHTML = icon(el.dataset.icon));

if ($('#devices')) initDevices();

function initDevices() {
const button = (action, label, type = '', disabled = false) =>
  `<button data-action="${action}" class="${type}" ${disabled ? 'disabled' : ''}>${label}</button>`;
const settingsButton = action =>
  `<button data-action="${action}" aria-label="Settings" title="Settings">${icon('gear')}</button>`;

let session, view, tab, muted, dashboard, bitrate, timer;
function reset() {
  session = new Session();
  view = 'devices';
  tab = 'Connection';
  muted = false;
  dashboard = true;
  bitrate = 40;
}

function scenarioOptions() {
  const options = [
    ['', 'Simulate…'], ['Air 2 Ultra', 'Air 2 Ultra · 6DoF'], ['Air 2 Pro', 'Air 2 Pro · 3DoF'],
    ['One Pro', 'One Pro · without Eye'], ['unplug', 'Unplug glasses'],
    ['network', session.online ? 'Take PC offline' : 'Bring PC online'],
    ['steam', session.steamReady ? 'SteamVR unavailable' : 'Restore SteamVR']
  ];
  if (session.model === 'Air 2 Ultra') {
    options.push(['position', session.position ? 'Lose position tracking' : 'Restore position tracking']);
  }
  if (session.phase === 'live') options.push(['drop', 'Interrupt stream']);
  $('#simulate').innerHTML = options.map(([key, text]) => `<option value="${key}">${text}</option>`).join('');
}

function pcStatus() {
  const s = session;
  if (!s.online) return ['Offline', 'PC is offline', 'Reconnect this PC to the local network.', button('online', 'Restore network', 'secondary')];
  switch (s.phase) {
    case 'request':
      return ['Approval needed', 'Trust this Beam Pro?', 'XREAL Beam Pro · 192.168.1.63 wants to stream from this PC.',
        button('approve', 'Trust & connect', 'primary') + button('decline', 'Decline', 'secondary')];
    case 'starting': return ['Connected', 'Starting SteamVR', 'Preparing the video stream…', button('end', 'Cancel', 'secondary')];
    case 'live': return ['Streaming', 'XREAL Beam Pro', `XREAL ${s.model}  ·  ${s.tracking}  ·  ${muted ? 'Audio off' : 'Audio on'}`,
      button('glasses', `${icon('glasses')} Glasses view`, 'primary') + button('end', 'End stream', 'secondary')];
    case 'lost': return ['Interrupted', 'Connection lost', 'Waiting for Beam Pro to reconnect.', button('end', 'End session', 'secondary')];
    case 'failed': return ['Interrupted', 'SteamVR unavailable', 'Check SteamVR and the ALVR driver on this PC.', button('steam', 'Restore SteamVR', 'secondary')];
    default: return ['Online', s.trusted ? 'Ready to stream' : 'Ready to connect',
      s.trusted ? 'Beam Pro is trusted. Reconnect without approval.' : 'Open ALVR Beam on your Beam Pro and select this PC.', ''];
  }
}

function pcView() {
  const s = session;
  const [badge, title, info, actions] = pcStatus();
  const rows = [
    ['pc', 'PC name', 'GAMING-PC'], ['network', 'Local IP', s.online ? s.ip : 'Offline'],
    ['chip', 'Graphics', 'NVIDIA GeForce RTX 3070 Laptop GPU']
  ];
  const host = `<div class="hero">
      <div class="halo"></div><img src="visor.svg" alt="">
      <div class="badge ${['Offline','Interrupted','Approval needed'].includes(badge) ? 'amber' : ''}"><i></i>${badge}</div>
      <h1>${title}</h1><p>${info}</p><div class="actions">${actions}</div>
    </div>
    <div class="host-label">Host details ${s.trusted && !s.active ? button('forget', 'Forget Beam Pro') : ''}</div>
    <div class="rows">${rows.map(([name, key, value]) => `<div>${icon(name)}${key}<strong>${value}</strong></div>`).join('')}</div>`;
  const metrics = s.phase === 'live' ? `<div class="metrics"><h2>Stream performance</h2><p>Illustrative data, not device measurements</p>
    <div class="stats"><div>Frame rate<b>60 fps</b></div><div>Latency<b>48 ms</b></div><div>Bitrate cap<b>${bitrate} Mbps</b></div></div>
    <h3>Frame delivery · Last 30 seconds</h3>
    <svg viewBox="0 0 600 90" role="img" aria-label="Sample frame delivery graph"><path d="M0 20H600M0 45H600M0 70H600" stroke="#414248"/>
    <path stroke="#ff693d" stroke-width="2" fill="none" d="M0 25h65l15 11 12-11h30l11 8 15-9h63l9 2 8 30 18-31h72l8 9 14-10h32l12 7 19-6h43l12 10 10-10h12l12 3 10-4h98"/></svg></div>`
    : `<div class="empty">${icon('chart')}<h2>No active stream</h2><p>Connect your Beam Pro to see stream performance.</p>${button('Connection', 'Back to connection', 'secondary')}</div>`;
  $('#pc').innerHTML = `<div class="pcnav">${['Connection','Performance'].map(t => button(t, t, t === tab ? 'selected' : '')).join('')}
    ${button('pcSettings', `${icon('sliders')} Stream settings`)}</div>
    <div class="pcbody">${tab === 'Connection' ? host : metrics}</div>
    <div class="pcfoot"><i class="dot"></i>ALVR ${s.phase === 'live' ? 'streaming' : 'ready'}<span></span>
    ${icon('glasses')}SteamVR ${!s.steamReady ? 'unavailable' : s.phase === 'live' ? 'running' : s.phase === 'starting' ? 'starting' : 'standby'}</div>`;
}

function tracking() {
  const s = session;
  const lost = s.model === 'Air 2 Ultra' && !s.position;
  return `<div class="tracking">${icon('glasses')}<div><strong>${s.model ? `XREAL ${s.model}` : 'Glasses disconnected'}</strong>
    <small>${!s.model ? 'Plug in to continue' : lost ? 'Position lost · rotation only' : s.tracking === '6DoF' ? 'Position + rotation' : 'Rotation only'}</small></div>
    ${s.model ? `<b class="${lost ? 'fallback' : ''}">${s.tracking}</b>` : ''}</div>`;
}

function message(symbol, title, copy, controls) {
  return `<div class="message"><div class="symbol">${icon(symbol)}</div><h2>${title}</h2><p>${copy}</p>${controls}</div>`;
}

function phoneContent() {
  const s = session;
  const back = button('end', `${icon('back')} Back`, 'text');
  const manual = button('manual', 'Enter IP manually', 'text');
  if (!s.model) return message('glasses', 'Plug in your glasses', 'Use the glasses port on your Beam Pro. Tracking will be selected automatically.',
    button('plug', 'Simulate plugging in', 'primary'));
  switch (s.phase) {
    case 'manual': return `<form id="manual"><h2>Enter PC address</h2><p>Use the local IP shown in ALVR Beam Streamer on your PC.</p>
      <label for="ip">IPv4 address</label><input autofocus id="ip" inputmode="decimal" required placeholder="192.168.1.42" autocomplete="off">
      <small id="error" role="alert"></small><button class="primary">Connect ${icon('arrow')}</button>${back}</form>`;
    case 'scanning': return message('reset', 'Searching for PCs…', 'Looking on your local network.', button('end','Cancel','text'));
    case 'missing': return message('network', 'PC not found', 'Check that ALVR Beam Streamer is running and both devices are on the same network.',
      button('scan', 'Scan again', 'primary') + manual);
    case 'request': return message('pc', 'Approve on your PC', 'On GAMING-PC, select “Trust & connect” for this Beam Pro. Check that the address matches.',
      '<strong class="address">192.168.1.63</strong>' + button('end', 'Cancel request', 'secondary'));
    case 'declined': return message('warning', 'Request declined', 'GAMING-PC did not approve this Beam Pro.', button('connect','Try again','primary') + back);
    case 'starting': return message('reset', 'Starting SteamVR…', 'Connected to GAMING-PC. Preparing your glasses.', button('end','Cancel','text'));
    case 'lost': return message('warning', 'Stream interrupted', 'Check your Wi-Fi and make sure GAMING-PC is online.',
      button('retry', 'Reconnect', 'primary', !s.online) + button('end', 'End session', 'text'));
    case 'failed': return message('warning', 'SteamVR unavailable', 'Restore SteamVR on GAMING-PC. The stream will retry automatically.',
      button('end', 'End session', 'secondary'));
    case 'live': return `<div class="remote"><h2>GAMING-PC</h2><p><i class="dot"></i> Streaming · ${s.tracking}</p>
      <button class="pad" data-action="glasses">${icon('glasses')}View in glasses ${icon('arrow')}</button>
      <div class="controls">${button('center', `${icon('focus')}Recenter`)}${button('audio', `${icon(muted ? 'mute' : 'sound')}${muted ? 'Unmute' : 'Mute'}`)}
      ${button('dashboard', `${icon('grid')}${dashboard ? 'VR scene' : 'Desktop'}`)}</div>
      ${button('end', 'End stream', 'secondary')}</div>`;
    default: return `<div class="choose"><h2>Connect to PC</h2><p>Choose a PC on your network.</p>
        <div class="laptop"><div class="display"></div></div>
        <div class="found">Available PCs ${button('scan', `${icon('reset')} Scan again`)}</div>
        <div class="tile">${icon('pc')}<div><strong>GAMING-PC</strong><small>${s.ip}</small></div>${icon('wifi')}</div>
        ${button('connect', `${s.trusted ? 'Reconnect' : 'Connect'} ${icon('arrow')}`, 'primary')}${manual}</div>`;
  }
}

function guide() {
  const s = session;
  let text = ['Connect from Beam Pro', 'Tap Connect on the Beam Pro to request access.'];
  if (!s.model) text = ['Connect glasses', 'Plug in a pair or choose a model under Simulate.'];
  else if (!s.online) text = ['PC offline', 'Restore the network on the PC to continue.'];
  else if (s.phase === 'request') text = ['Approve on Windows', 'Choose Trust & connect on the PC. Only needed the first time.'];
  else if (s.phase === 'live') text = ['Look through your glasses', 'Open Glasses view, or simulate a change in tracking.'];
  else if (s.phase === 'starting') text = ['Starting the stream', 'SteamVR starts after the PC accepts your request.'];
  else if (s.phase === 'manual') text = ['Connect manually', `Enter ${s.ip} on the Beam Pro.`];
  else if (s.phase === 'missing') text = ['Find the PC', 'Scan again or enter the IP from Host details.'];
  else if (s.phase === 'declined') text = ['Request declined', 'Try again from Beam Pro or go back.'];
  else if (s.phase === 'lost') text = ['Restore the stream', 'Reconnect on Beam Pro without pairing again.'];
  else if (s.phase === 'failed') text = ['Start SteamVR', 'Restore SteamVR on the PC to retry the stream.'];
  else if (s.phase === 'scanning') text = ['Searching', 'The Beam Pro is scanning the local network.'];
  else if (s.trusted) text = ['Beam Pro remembered', 'Reconnect without approval, or forget the device on the PC.'];
  $('#guide').innerHTML = `<div class="step">${s.phase === 'request' ? '2' : s.active ? '3' : '1'}</div><div><strong>${text[0]}</strong><p>${text[1]}</p></div>`;
}

function glassesView() {
  const s = session;
  const live = s.phase === 'live';
  const idle = !s.model ? 'Connect glasses to Beam Pro' : {
    request: 'Waiting for PC approval', starting: 'Starting SteamVR…', lost: 'Stream interrupted',
    missing: 'PC not found', declined: 'Request declined', failed: 'SteamVR unavailable'
  }[s.phase] || 'Choose a PC on Beam Pro';
  $('#viewer').innerHTML = `<div class="scene ${live ? 'playing' : ''}">
    <div class="hud">${icon('brand')} ${live ? 'GAMING-PC' : 'ALVR Beam'} <span>${s.model || ''} · ${s.tracking}</span></div>
    ${!live ? `<div class="idle">${icon('glasses')}<h2>${idle}</h2>${button('devices','Back to devices','primary')}</div>` :
      `${dashboard ? '<div class="desktop"><time>09:41</time><span>Windows desktop preview</span></div>' : '<div class="horizon">+</div>'}
      <div class="dock">${button('dashboard', icon('grid') + (dashboard ? 'VR scene' : 'Desktop'))}
      ${button('center', icon('focus') + 'Recenter')}${button('audio', icon(muted ? 'mute' : 'sound') + (muted ? 'Unmute' : 'Mute'))}
      ${button('end','End stream')}</div>`}
    </div><p>${live ? 'Illustrative single-eye view · Move your pointer to preview head rotation.' : 'Mirrors the connection state on your Beam Pro.'}</p>`;
}

function render() {
  const glasses = view === 'glasses';
  $('#devices').hidden = glasses;
  $('#viewer').hidden = !glasses;
  document.querySelectorAll('nav button').forEach(el => el.setAttribute('aria-pressed', el.dataset.action === view));
  scenarioOptions();
  pcView();
  $('#link').innerHTML = icon(session.online ? 'wifi' : 'warning');
  $('#link').className = session.phase === 'live' ? 'connected' : '';
  $('#phone').innerHTML = `<div class="phonebar">${icon('brand')}ALVR Beam ${settingsButton('beamSettings')}</div>
    <div class="content ${session.phase}">${phoneContent()}</div>${tracking()}`;
  guide();
  if (glasses) glassesView();
  if ($('#ip')) $('#ip').focus();
}

function settings(pc) {
  const dialog = $('#settings');
  dialog.innerHTML = `<form method="dialog"><h2 id="settings-title">${pc ? 'Stream settings' : 'Beam Pro settings'}</h2>
    ${pc ? `<label>Video bitrate cap <output>${bitrate} Mbps</output><input type="range" min="10" max="100" step="5" value="${bitrate}"></label>
      <p>H.264 · Hardware decoding. Frame rate follows the XR runtime.</p>` :
      `<label>Stream PC audio <input type="checkbox" ${muted ? '' : 'checked'}></label>
      <h3>Automatic tracking</h3><p>Use 6DoF when position is available. Continue with rotation only (3DoF) if position is unavailable.</p>${tracking()}`}
    <div class="actions"><button value="cancel" class="secondary">Cancel</button><button value="save" class="primary">Save</button></div></form>`;
  dialog.returnValue = '';
  const input = dialog.querySelector('input');
  if (pc) input.oninput = () => dialog.querySelector('output').value = `${input.value} Mbps`;
  dialog.onclose = () => {
    if (dialog.returnValue !== 'save') return;
    if (pc) bitrate = Number(input.value);
    else muted = !input.checked;
    render();
  };
  dialog.showModal();
}

function update(previous) {
  const s = session;
  if (s.phase !== previous) {
    clearTimeout(timer);
    if (s.phase === 'starting' || s.phase === 'scanning') {
      timer = setTimeout(() => {
        if (s.phase === 'starting') s.finishStartup();
        else s.end();
        if (s.phase === 'failed') tab = 'Connection';
        render();
      }, s.phase === 'starting' ? 1800 : 950);
    }
    if (s.phase !== 'live') tab = 'Connection';
    if (!s.active) dashboard = true;
  }
  render();
  if (matchMedia('(max-width: 860px)').matches && previous !== s.phase) {
    const onPC = s.phase === 'request' || s.phase === 'failed';
    $(onPC ? '.host' : '.client').scrollIntoView({block: 'center'});
  }
}

$('#simulate').onchange = event => {
  const s = session;
  const previous = s.phase;
  switch (event.target.value) {
    case 'network': s.setOnline(!s.online); break;
    case 'steam': s.setSteamReady(!s.steamReady); break;
    case 'position': s.position = !s.position; break;
    case 'drop': s.phase = 'lost'; break;
    case 'unplug': s.setModel(''); break;
    default: s.setModel(event.target.value);
  }
  update(previous);
};

$('#phone').onsubmit = event => {
  event.preventDefault();
  const ip = $('#ip').value.trim();
  const parts = ip.split('.');
  if (parts.length !== 4 || !parts.every(p => /^(0|[1-9]\d{0,2})$/.test(p) && Number(p) <= 255)) {
    $('#error').textContent = 'Enter a valid IPv4 address.';
    return;
  }
  session.connect(ip);
  update('manual');
};

document.addEventListener('click', event => {
  const action = event.target.closest('button')?.dataset.action;
  const s = session;
  const previous = s.phase;
  switch (action) {
    case 'reset': reset(); break;
    case 'devices': case 'glasses': view = action; break;
    case 'Connection': case 'Performance': tab = action; break;
    case 'connect': s.connect(); break;
    case 'scan': s.phase = 'scanning'; break;
    case 'manual': s.phase = 'manual'; break;
    case 'approve': s.approve(); break;
    case 'decline': s.phase = 'declined'; break;
    case 'forget': s.trusted = false; break;
    case 'end': s.end(); view = 'devices'; break;
    case 'retry': s.end(); s.connect(); break;
    case 'online': s.setOnline(true); break;
    case 'steam': s.setSteamReady(true); break;
    case 'plug': s.setModel('Air 2 Ultra'); break;
    case 'audio': muted = !muted; break;
    case 'dashboard': dashboard = !dashboard; view = 'glasses'; break;
    case 'center':
      if (view === 'glasses') glassesView();
      event.target.closest('button').blur();
      document.querySelector('.notice')?.remove();
      const notice = document.createElement('div');
      notice.className = 'notice';
      notice.setAttribute('role', 'status');
      notice.textContent = 'View recentered';
      $(view === 'glasses' ? '.scene' : '.screen').append(notice);
      setTimeout(() => notice.remove(), 1500);
      return;
    case 'pcSettings': case 'beamSettings': settings(action === 'pcSettings'); return;
    default: return;
  }
  update(previous);
});

$('#viewer').onpointermove = event => {
  const scene = $('.playing');
  if (!scene || event.target.closest('button')) return;
  const box = scene.getBoundingClientRect();
  const x = (event.clientX - box.left) / box.width - .5;
  const y = (event.clientY - box.top) / box.height - .5;
  scene.style.backgroundPosition = `${50 + x * 80}% ${50 + y * 80}%`;
  if ($('.desktop')) $('.desktop').style.transform = `translate(${-x * 22}%,${-y * 18}%)`;
};
reset();
render();
}
