(() => {
Object.assign(paths, {
  sliders: '<path d="M3 5h3m4 0h11M3 12h11m4 0h3M3 19h3m4 0h11"/><circle cx="8" cy="5" r="2"/><circle cx="16" cy="12" r="2"/><circle cx="8" cy="19" r="2"/>',
  pointer: '<path d="m5 3 15 10-7 1-3 7z"/>',
  hands: '<path d="M7 13V5a1.5 1.5 0 0 1 3 0v6-8a1.5 1.5 0 0 1 3 0v8-7a1.5 1.5 0 0 1 3 0v8-5a1.5 1.5 0 0 1 3 0v8a7 7 0 0 1-12 5l-5-7a1.7 1.7 0 0 1 2.5-2z"/>',
  pad: '<rect x="2" y="4" width="20" height="16" rx="3"/><path d="M2 15h20m-10 0v5"/>',
  keyboard: '<rect x="1.5" y="5" width="21" height="14" rx="2.5"/><path d="M5 9h.1M8.5 9h.1M12 9h.1M15.5 9h.1M19 9h.1M5 12h.1M8.5 12h.1M12 12h.1M15.5 12h.1M19 12h.1M8 15.5h8"/>',
  mouse: '<rect x="5" y="2" width="14" height="20" rx="7"/><path d="M12 6v4"/>',
  steam: '<circle cx="15.7" cy="8.3" r="5"/><circle cx="15.7" cy="8.3" r="2.1"/><circle cx="8" cy="17" r="3.5"/><path d="M1 14l7 3m-1-3.5 4-7m-.5 13 8-7"/>',
  power: '<path d="M12 2v10m-6-7a9 9 0 1 0 12 0"/>',
  next: '<path d="m9 6 6 6-6 6"/>',
  check: '<path d="m4 12 5 5L20 6"/>',
  win: '<path fill="currentColor" stroke="none" d="M2 3h9v8H2zm11 0h9v8h-9zM2 13h9v8H2zm11 0h9v8h-9z"/>',
  search: '<circle cx="10" cy="10" r="6.5"/><path d="m15 15 6 6"/>',
  bt: '<path d="m5 6 13 12-6 5V1l6 5L5 18"/>',
  lock: '<rect x="4" y="10" width="16" height="12" rx="3"/><path d="M8 10V7a4 4 0 0 1 8 0v3m-4 5v2"/>',
  folder: '<path d="M2 6a2 2 0 0 1 2-2h5l3 3h8a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2z"/><path d="M2 10h20"/>',
});

const modes = {pointer: 'Beam', hands: 'Hands', pad: 'Touchpad', keyboard: 'Keyboard'};
const permissions = {
  glasses: ['Keep glasses on', 'Display over other apps', 'Keep streaming in your glasses while you use another phone app. PC keyboard and mouse input pauses until you return.'],
  win: ['Win & Alt shortcuts', 'Accessibility', 'Send Win and Alt shortcuts, including Alt+Tab, to your PC instead of switching Android apps. Android can share key events with this service. ALVR Beam only filters while focused and paired.']
};
const btn = (id, text, cls = '', label = '') =>
  `<button data-do="${id}" class="${cls}" ${label ? `aria-label="${label}" title="${label}"` : ''}>${text}</button>`;
const square = (id, symbol, label, cls = '') => btn(id, icon(symbol), `square ${cls}`, label);
const row = (id, symbol, title, detail, value = '', ok = false) =>
  btn(id, `${icon(symbol)}<span>${title}<small>${detail}</small></span><b class="${ok ? 'ok' : ''}">${value}</b>${icon('next')}`, 'row');
const status = (text, ready) => `<span class="badge ${ready ? 'ok' : ''}"><i></i>${text}</span>`;
const top = title => `<div class="bar">${square('back','back','Back')}<h2>${title}</h2></div>`;
const action = (id, title) => btn(id, title, 'primary');
const clamp = n => Math.max(2, Math.min(97, n));
const options = {
  neck: ['Neck compensation','Off','25%','50%','75%','100%'],
  zoom: ['Pinch zoom','Native','Fine Ctrl + wheel'],
  gain: ['Zoom sensitivity','1×','0.5×','1.5×','2×','3×'],
  height: ['Pointer height','Low','Eye'],
  overlay: ['Local overlay','Auto','Show','Hide'],
  targets: ['Target visibility','Show','Hide'],
  warp: ['Stabilization','Rotation','2 m','Off']
};
let session, screen, sheet, mode, pairing, pendingMode, prefs, text, dashboard, cursor, noticeTimer;
let storageWarning = false;

function preference(key, value) {
  const name = 'avtl.preview.' + key;
  try {
    if (value) localStorage.setItem(name, value);
    const saved = localStorage.getItem(name);
    if (key === 'targets' && saved === null && localStorage.getItem('avtl.preview.handStyle') === 'Outline only') return 'Hide';
    if (options[key].slice(1).includes(saved)) return saved;
  } catch (error) {
    if (!['SecurityError','QuotaExceededError'].includes(error.name)) throw error;
    storageWarning = true;
  }
  return value || options[key][1];
}

function reset(firstRun) {
  session = new Session();
  if (!firstRun) {
    session.trusted = true;
    session.connect();
    session.finishStartup();
  }
  screen = firstRun ? 'connect' : 'remote';
  sheet = '';
  pairing = null;
  pendingMode = null;
  prefs = {paired: !firstRun, input: !firstRun, glasses: !firstRun, win: false,
    mouse: false, keyboard: false, muted: false, dof: 6, brightness: 5, tint: 2};
  for (const key of Object.keys(options)) prefs[key] = preference(key);
  mode = 'pointer';
  text = '';
  dashboard = false;
  cursor = [65, 62];
  render();
}

function startPair() {
  pairing = {pc: false, beam: false, code: Math.random().toString(16).slice(2, 14).toUpperCase().padEnd(12,'0')};
  sheet = 'pair';
}

function confirm(side) {
  pairing[side] = true;
  if (!pairing.pc || !pairing.beam) return;
  prefs.paired = prefs.input = true;
  pairing = null;
  sheet = '';
  if (pendingMode) choose(pendingMode);
}

function choose(next) {
  if (['pad','keyboard'].includes(next) && !prefs.input) {
    pendingMode = next;
    if (prefs.paired) sheet = 'input';
    else startPair();
    return;
  }
  pendingMode = null;
  mode = next;
  dashboard = false;
}

function connect() {
  const pending = session.phase === 'request';
  return `<div class="onboard">
    <div class="brandline">${icon('brand')} ALVR Beam</div>
    <div class="intro">${icon(pending ? 'lock' : 'pc')}</div>
    <h1>${pending ? 'Approve on your PC' : 'Connect to your PC'}</h1>
    <p>${pending ? 'Choose Trust & connect in ALVR Beam Streamer on GAMING-PC.' : 'Start ALVR Beam Streamer on a PC connected to the same Wi-Fi.'}</p>
    <div class="group"><div class="row">${icon('pc')}<span>GAMING-PC<small>${session.ip}</small></span>${status('Online',true)}</div></div>
    <div class="push"></div>
    <p class="ready">${icon('glasses')} Air 2 Ultra · 6DoF ${icon('check')}</p>
    ${pending ? btn('cancel','Cancel request','ghost') : action('connect',session.trusted ? 'Reconnect' : 'Connect '+icon('arrow'))}
  </div>`;
}

function settings() {
  const setup = screen === 'setup';
  const inputState = !prefs.paired ? 'Pair' : prefs.input ? 'On' : 'Paused';
  return `<div class="page">
    ${setup ? `<h1>Set up your remote</h1><p>Streaming is ready. These extras are optional. Change them anytime in Settings.</p>` : top('Settings')}
    <div class="scroll">
      ${storageWarning ? '<p>Browser storage is unavailable. Changes may not survive a reload.</p>' : ''}
      <h3>PC control</h3>
      <div class="group">
        ${row(prefs.paired ? 'input' : 'pair','pc','Keyboard & mouse','Send input to GAMING-PC',inputState,prefs.input)}
        ${row('bluetooth','bt','Bluetooth devices', prefs.keyboard || prefs.mouse ?
          [prefs.keyboard && 'Keyboard',prefs.mouse && 'Mouse'].filter(Boolean).join(' + ')+' connected' : 'Or use the phone controls', 'Manage')}
        ${setup ? '' : row('zoom','mouse','Pinch zoom','All apps',prefs.zoom)+row('gain','focus','Zoom sensitivity','Touchpad',prefs.gain)}
      </div>
      ${setup ? '<small class="tip">No accessories? Pair PC input to use the phone keyboard and touchpad.</small>' : ''}
      <h3>Android permissions</h3>
      <div class="group">${Object.entries(permissions).map(([key,[title,detail]]) =>
        row(key,key,title,detail,prefs[key] ? 'On' : 'Set up',prefs[key])).join('')}</div>
      ${setup ? '' : `<h3>Glasses</h3><div class="group">
        ${row('height','pointer','Pointer height','Beam controller',prefs.height)}
        ${row('overlay','grid','Local overlay','Dots and hand outlines',prefs.overlay)}
        ${row('targets','focus','Target visibility','Beam and hand dots',prefs.targets)}
        ${row('warp','focus','Stabilization','Reprojection mode',prefs.warp)}
      </div>`}
    </div>
    ${setup ? action('done','Open remote '+icon('arrow')) : ''}
  </div>`;
}

function keyboard() {
  return `<div class="typing">
    <div class="keytitle shortcuts">
      ${['Left','Up','Down','Right'].map((name,i) => btn('shortcut:'+name,'←↑↓→'[i],'',name+' arrow')).join('')}
      ${btn('pad','Done','link')}
    </div>
    <textarea id="type" aria-label="Type on PC" dir="auto" inputmode="text" placeholder="Type in any language…" autocomplete="off" maxlength="160"></textarea>
    <small id="shortcut-hint" aria-live="polite">Tap a modifier, then the next key.</small>
    <div class="shortcuts">
      ${btn('shortcut:Esc','Esc')}${btn('shortcut:Tab','Tab')}
      ${['Ctrl','Shift','Alt','Win'].map(key => `<button data-do="modifier:${key}" aria-pressed="false">${key}</button>`).join('')}
      ${btn('shortcut:Enter','Enter')}
    </div>
  </div>`;
}

function surface() {
  if (mode === 'keyboard') return keyboard();
  if (mode === 'pad') return `<div class="track">
    <div class="touch zone" tabindex="0" role="button" aria-label="Move cursor">
      ${icon('mouse')}<strong>Slide to move</strong><small>Scroll both ways · Pinch to zoom ${prefs.gain}</small>
    </div><small class="lock-hint">Swipe down to lock · Tap the locked key to release</small>
    <div class="shortcuts">${['Ctrl','Shift','Alt','Win'].map(key =>
      `<button data-do="modifier:${key}" aria-pressed="false">${icon('lock')}${key}</button>`).join('')}</div>
    <div class="clicks">${btn('click','Left click')}${btn('right','Right click')}</div>
  </div>`;
  const hands = mode === 'hands';
  return btn('tap',`<span class="target"><span>${icon(mode)}</span></span>
      <strong>${hands ? 'Pinch to select' : 'Slide for thumbstick'}</strong>
      <small>${hands ? 'Use your thumb and index finger' : 'Tap to select · Hold for trigger'}</small>`, 'zone trigger');
}

function controller() {
  const missing = !prefs.win || !prefs.glasses || !prefs.input;
  return `<div class="controller">
    <div class="bar"><div class="title"><strong><i></i>GAMING-PC</strong><small>${icon('glasses')} Air 2 Ultra · ${prefs.dof}DoF</small></div>
    ${square('quick','sliders','Quick settings')}
    ${square('settings','gear','Settings',missing ? 'attention' : '')}${square('end','power','End stream','stop')}</div>
    <div class="modes">${Object.entries(modes).map(([id,title]) =>
      btn(id, icon(id)+title,mode === id ? 'selected' : '')).join('')}</div>
    ${surface()}
    ${mode === 'pointer' ? btn('centerBeam','Center Beam','center-beam') : ''}
    <div class="quick">${btn('center',icon('focus')+'Recenter View')}
      ${['pad','keyboard'].includes(mode) ? '<button disabled>VR paused</button>' :
        btn('steam',icon('steam')+'SteamVR',dashboard ? 'selected' : '')}
      ${btn('sound',prefs.muted ? icon('mute')+'Unmute' : icon('sound')+'Mute')}</div>
  </div>`;
}

function code() {
  return `<div class="code">${pairing.code.match(/.{4}/g).join(' ')}</div>`;
}

function sheetContent() {
  if (permissions[sheet]) {
    const [title, setting, detail] = permissions[sheet];
    return `<h3>Android · ${setting}</h3><h2>${title}</h2><p>${detail}</p>
      <div class="systemrow">${icon('brand')} ALVR Beam ${sheet === 'win' ? '– Win & Alt shortcuts' : ''}${status(prefs[sheet] ? 'On' : 'Off', prefs[sheet])}</div>
      ${action('permission',prefs[sheet] ? 'Turn off' : 'Allow')}`;
  }
  switch (sheet) {
    case 'quick': return `<h2>Quick settings</h2><p>Air 2 Ultra · ${prefs.dof}DoF</p>
      <h3>Head tracking</h3><div class="shortcuts">${[3,6].map(dof =>
        `<button data-do="dof:${dof}" aria-pressed="${prefs.dof === dof}">${dof}DoF</button>`).join('')}</div>
      ${prefs.dof === 3 ? `<h3>Neck compensation</h3><div class="shortcuts">${options.neck.slice(1).map(level =>
        `<button data-do="neck:${level}" aria-pressed="${prefs.neck === level}">${level}</button>`).join('')}</div>
        <small>Estimates movement as you turn your head. Leaning still requires 6DoF.</small>` : ''}
      ${[['brightness','Glasses brightness',8],['tint','Electrochromic dimming',3]].map(([key,name,max]) =>
        `<label class="level">${name}<input type="range" aria-label="${name}" data-level="${key}" min="1" max="${max}" value="${prefs[key]}"></label>`).join('')}`;
    case 'pair': return `${icon('lock')}<h2>Pair PC input</h2>
      <p>Check that this code matches ALVR Beam Streamer. Confirm on both devices.</p>${code()}
      <p>${pairing.pc ? 'PC approved' : 'Waiting for PC approval'}</p>
      ${pairing.beam ? status('Beam confirmed',true) : action('confirm','Codes match')}`;
    case 'declined': return `<h2>Pairing declined</h2><p>Your stream is still connected. No input is being sent.</p>${action('pair','Try again')}`;
    case 'input': return `<h2>Keyboard & mouse</h2><p>Paired with GAMING-PC. Phone controls and connected devices work only while the remote is in focus.</p>
      ${action('toggle', prefs.input ? 'Pause PC input' : 'Resume PC input')}${btn('forget','Forget pairing','danger')}`;
    case 'bluetooth': return `<h3>Android · Bluetooth</h3><h2>Physical devices</h2>
      <p>Put your device in pairing mode, then select it here. Phone controls also work without one.</p>
      <div class="group">${['mouse','keyboard'].map(key => row('bt:'+key,key,key === 'mouse' ? 'Mouse' : 'Keyboard',
        prefs[key] ? 'Connected' : 'Available nearby',prefs[key] ? 'Disconnect' : 'Pair',prefs[key])).join('')}</div>`;
    case 'end': return `<h2>End stream?</h2><p>Your PC and input pairing will be remembered.</p>${action('disconnect','End stream')}`;
    case 'zoom': case 'gain': case 'height': case 'overlay': case 'targets': case 'warp': {
      const [title,...values] = options[sheet];
      return `<h2>${title}</h2>${values.map(v => btn('option:'+v,v+(v === prefs[sheet] ? icon('check') : ''),'ghost')).join('')}`;
    }
  }
}

function windows() {
  const live = session.phase === 'live';
  $('#connection').innerHTML = status(live ? 'Streaming' : 'Ready',true);
  let contents = '';
  if (pairing) {
    contents = `<div class="approval"><h3>ALVR Beam Streamer</h3><h2>Allow PC input?</h2>
      <p>Match the code on your Beam Pro.</p>${code()}
      ${pairing.pc ? status('PC approved · Waiting for Beam',true) :
        `<div>${btn('reject','Decline','ghost')}${action('allow','Allow input')}</div>`}</div>`;
  } else if (!live) {
    const pending = session.phase === 'request';
    contents = `<div class="approval"><h3>ALVR Beam Streamer</h3>${icon(pending ? 'lock' : 'glasses')}
      <h2>${pending ? 'Trust this Beam Pro?' : 'Ready to stream'}</h2>
      <p>${pending ? 'XREAL Beam Pro · 192.168.1.63' : 'Select GAMING-PC on your Beam Pro.'}</p>
      ${pending ? `<div>${btn('cancel','Decline','ghost')}${action('trust','Trust & connect')}</div>` : ''}</div>`;
  } else if (dashboard) {
    contents = `<div class="approval">${icon('steam')}<h2>SteamVR dashboard</h2>${btn('steam','Back to desktop','ghost')}</div>`;
  } else if (mode === 'keyboard') {
    contents = `<div class="searchbox">${icon('search')}<span id="query" dir="auto"></span></div>`;
  } else {
    contents = `<div class="clock">19:42<small>Friday, December 18</small></div>`;
  }
  const visible = !['pointer','hands'].includes(mode) || (prefs.overlay !== 'Hide' && prefs.targets === 'Show');
  $('#desktop').innerHTML = `${contents}<div class="taskbar">${['win','search','folder','steam','brand'].map(icon).join('')}</div>
    ${live && !pairing && visible ? `<div id="cursor" style="left:${cursor[0]}%;top:${cursor[1]}%">${icon('pointer')}</div>` : ''}
    <output hidden></output>`;
  const hints = {
    connect: ['Connect your glasses', 'Choose the PC on your Wi-Fi, then approve the connection here.'],
    setup: ['One-time setup', 'Pair PC input once for both phone controls and physical devices.'],
    settings: ['Everything in one place', 'Check what’s off, change permissions or manage your paired devices.'],
    pointer: ['Beam pointer', 'Slide for the stick alone. Hold for 250 ms first to slide with the trigger pressed.'],
    hands: ['Hand tracking', 'Point with your fingers and pinch to select. Tap the hand to simulate a pinch.'],
    pad: ['Touchpad', 'Tap with two fingers for right-click. Slide both to scroll or pinch to zoom.'],
    keyboard: ['System keyboard', 'Use your usual keyboard and language. Try Ctrl + Shift + Esc.']
  };
  const [title,hint] = pairing ? ['Compare both codes','Confirm on the Beam and allow input on the PC. Either order works.'] :
    hints[screen === 'remote' ? mode : screen];
  $('#guide').innerHTML = `<span>${icon(pairing ? 'lock' : screen === 'remote' ? mode : 'sliders')}</span><div><h2>${title}</h2><p>${hint}</p></div>`;
  $('#devices-preview').innerHTML = live && !sheet ? ['mouse','keyboard'].map(key =>
    btn('bluetooth',`${icon(key)}<span>${key === 'mouse' ? 'Mouse' : 'Keyboard'}<small>${prefs[key] ? 'Connected' : 'Not connected'}</small></span>${icon('next')}`)).join('') : '';
  syncText();
}

function syncText() {
  if ($('#type')) $('#type').value = text;
  if ($('#query')) $('#query').textContent = text || 'Search on Windows';
}

function render() {
  fingers.clear();
  const approval = Boolean(pairing) || session.phase === 'request';
  document.body.classList.toggle('awaiting',approval);
  document.querySelectorAll('nav button').forEach(b => b.setAttribute('aria-pressed',
    b.dataset.do === (screen === 'remote' ? 'live' : screen === 'settings' ? 'settings' : 'fresh')));
  $('#remote').innerHTML = screen === 'remote' ? controller() : screen === 'connect' ? connect() : settings();
  $('#remote').inert = Boolean(sheet);
  $('#sheet').innerHTML = sheet ? `<div class="sheet" role="dialog" aria-label="Remote options">
    <div class="grab"></div>${sheetContent()}${btn('close',['bluetooth','quick'].includes(sheet) ? 'Done' : 'Cancel','ghost')}</div>` : '';
  windows();
  if (!sheet && $('#type')) $('#type').focus({preventScroll:true});
}

function feedback(message) {
  clearTimeout(noticeTimer);
  const notice = $('output');
  notice.textContent = message;
  notice.hidden = false;
  noticeTimer = setTimeout(() => notice.hidden = true, 1200);
}

function modifiers() {
  return [...document.querySelectorAll('.shortcuts [aria-pressed="true"]')];
}

function releaseTemporary() {
  modifiers().filter(button => !button.classList.contains('locked'))
    .forEach(button => button.setAttribute('aria-pressed','false'));
}

function shortcut(key) {
  const held = modifiers();
  const chord = [...held.map(button => button.textContent),key].join(' + ');
  releaseTemporary();
  if ($('#type')) {
    $('#shortcut-hint').textContent = chord;
    $('#type').focus({preventScroll:true});
  }
  feedback(chord);
}

// Keep the native keyboard and its composition session open when tapping the strip.
document.addEventListener('pointerdown', event => {
  if (event.target.closest('.shortcuts button')) event.preventDefault();
  const key = event.target.closest('.track .shortcuts button');
  if (!key) return;
  key.setPointerCapture(event.pointerId);
  const x = event.clientX, y = event.clientY;
  key.onpointerup = up => {
    const dx = up.clientX-x, dy = up.clientY-y;
    if (dy >= 24 && dy > Math.abs(dx)) {
      key.classList.add('locked');
      key.setAttribute('aria-pressed','true');
    }
    if (Math.hypot(dx,dy) > 8) key.dataset.swiped = 'true';
  };
  delete key.dataset.swiped;
});
window.addEventListener('blur', () => {
  if (mode !== 'pad') return;
  modifiers().forEach(button => button.classList.remove('locked'));
  releaseTemporary();
});

document.addEventListener('beforeinput', event => {
  if (event.target.id !== 'type' || event.isComposing || !event.cancelable || !modifiers().length) return;
  if (event.inputType === 'insertText' && event.data && Array.from(event.data).length === 1) {
    event.preventDefault();
    shortcut(event.data.toLocaleUpperCase());
  }
});

document.addEventListener('click', event => {
  const id = event.target.closest('button')?.dataset.do;
  if (!id) {
    if (event.target === $('#sheet')) return $('#sheet button[data-do="close"]').click();
    return;
  }
  const [key,value] = id.split(':');
  let message;
  switch (key) {
    case 'fresh': return reset(true);
    case 'reset': return reset(false);
    case 'live': case 'settings':
      if (session.phase !== 'live') reset(false);
      screen = key === 'live' ? 'remote' : 'settings';
      sheet = ''; pairing = null; pendingMode = null;
      break;
    case 'connect':
      session.connect();
      if (session.trusted) { session.finishStartup(); screen = 'remote'; }
      break;
    case 'trust': session.approve(); session.finishStartup(); screen = 'setup'; break;
    case 'cancel': session.end(); break;
    case 'back': case 'done': screen = 'remote'; break;
    case 'pointer': case 'hands': case 'pad': case 'keyboard': choose(key); break;
    case 'pair': startPair(); break;
    case 'confirm': confirm('beam'); break;
    case 'allow': confirm('pc'); break;
    case 'reject': pairing = null; sheet = 'declined'; break;
    case 'close': pairing = null; pendingMode = null; sheet = ''; break;
    case 'dof': prefs.dof = Number(value); break;
    case 'neck': prefs.neck = preference('neck',value); break;
    case 'quick': case 'end': case 'bluetooth': case 'input': case 'win': case 'glasses':
    case 'zoom': case 'gain': case 'height': case 'overlay': case 'targets': case 'warp': sheet = key; break;
    case 'option': prefs[sheet] = preference(sheet, value); sheet = ''; break;
    case 'bt': prefs[value] = !prefs[value]; break;
    case 'permission': prefs[sheet] = !prefs[sheet]; sheet = ''; break;
    case 'toggle': case 'forget':
      if (key === 'forget') prefs.paired = false;
      prefs.input = prefs.paired && !prefs.input;
      if (!prefs.input) { mode = 'pointer'; text = ''; pendingMode = null; }
      else if (pendingMode) choose(pendingMode);
      sheet = '';
      break;
    case 'disconnect':
      session.end(); screen = 'connect'; sheet = ''; text = ''; mode = 'pointer'; dashboard = false;
      break;
    case 'centerBeam': cursor = [50,50]; message = 'Beam centered'; break;
    case 'center': cursor = [50,50]; message = 'View recentered'; break;
    case 'sound': prefs.muted = !prefs.muted; message = prefs.muted ? 'Audio muted' : 'Audio on'; break;
    case 'steam': dashboard = !dashboard; break;
    case 'tap': return feedback(mode === 'hands' ? 'Pinch detected' : 'Left click');
    case 'click': return shortcut('Left click');
    case 'right': return shortcut('Right click');
    case 'shortcut': return shortcut(value);
    case 'modifier': {
      const button = event.target.closest('button');
      if (event.detail && button.dataset.swiped) return;
      button.classList.remove('locked');
      button.setAttribute('aria-pressed', button.getAttribute('aria-pressed') !== 'true');
      if (mode === 'pad') return;
      $('#shortcut-hint').textContent = modifiers().map(b => b.textContent).join(' + ') || 'Tap a modifier, then the next key.';
      $('#type').focus({preventScroll:true});
      return;
    }
    default: return;
  }
  render();
  if (message) feedback(message);
});

document.addEventListener('input', e => {
  if (e.target.dataset.level) prefs[e.target.dataset.level] = Number(e.target.value);
  if (e.target.id !== 'type') return;
  text = e.target.value;
  if ($('#query')) $('#query').textContent = text || 'Search on Windows';
});
document.addEventListener('keydown', e => {
  if (e.key === 'Escape' && sheet) $('#sheet button[data-do="close"]').click();
  if (e.target.id === 'type' && !e.isComposing && ['Escape','Enter'].includes(e.key)) {
    e.preventDefault();
    shortcut(e.key === 'Escape' ? 'Esc' : e.key);
  }
  if (e.target.matches('.touch') && ['Enter',' '].includes(e.key)) {
    e.preventDefault();
    feedback('Left click');
  }
});

const fingers = new Map();
let moved;
$('#remote').onpointerdown = e => {
  const pad = e.target.closest('.touch');
  if (!pad) return;
  pad.setPointerCapture(e.pointerId);
  fingers.set(e.pointerId, [e.clientX,e.clientY]);
  moved = fingers.size > 1;
};
$('#remote').onpointermove = e => {
  const prior = fingers.get(e.pointerId);
  if (!prior || !$('#cursor')) return;
  const dx = e.clientX-prior[0], dy = e.clientY-prior[1];
  if (!dx && !dy) return;
  moved = true;
  fingers.set(e.pointerId,[e.clientX,e.clientY]);
  if (fingers.size > 1) return feedback(Math.abs(dx) > Math.abs(dy) ?
    (dx < 0 ? 'Scroll right' : 'Scroll left') : (dy < 0 ? 'Scroll down' : 'Scroll up'));
  cursor = [clamp(cursor[0]+dx*.36),clamp(cursor[1]+dy*.48)];
  $('#cursor').style.left = cursor[0]+'%';
  $('#cursor').style.top = cursor[1]+'%';
};
$('#remote').onpointerup = e => {
  if (fingers.delete(e.pointerId) && !fingers.size) {
    if (!moved) shortcut('Left click');
    else releaseTemporary();
  }
};
$('#remote').onpointercancel = e => fingers.delete(e.pointerId);
reset(location.hash === '#setup');
})();
