const $ = selector => document.querySelector(selector);
const icons = {
  glasses: 'M2 9l3-4m17 4-3-4M2 10q4-2 10 0 6-2 10 0l-1 6q-1 2-6 1l-2-4h-2l-2 4q-5 1-6-1z',
  refresh: 'M20 10a8 8 0 1 0-1 7M20 4v6h-6',
  plus: 'M12 5v14M5 12h14',
  pc: 'M3 4h18v13H3zM12 17v4M7 21h10',
  laptop: 'M4 5h16v12H4zM4 17l-3 3h22l-3-3',
  next: 'M9 6l6 6-6 6',
  direct: 'M4 4h16v16H4zM9 15l7-7M10 8h6v6',
  vr: 'M6 5h12q3 0 3.5 4l1 7q0 3-3.5 3h-2l-3-4h-4l-3 4H5q-3.5 0-3.5-3l1-7Q3 5 6 5zM7 10h.1M17 10h.1',
  lock: 'M5 10h14v11H5zM8 10V7a4 4 0 0 1 8 0v3M12 15v2',
  wifi: 'M2 8q10-9 20 0M5.5 12q6.5-6 13 0M9 16q3-3 6 0M12 20h.1',
  info: 'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0M12 11v6M12 7v.1',
  arrow: 'M4 12h16m-6-6 6 6-6 6'
};
const icon = name => `<svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor"
  stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="${icons[name]}"/></svg>`;
document.querySelectorAll('[data-icon]').forEach(el => el.innerHTML = icon(el.dataset.icon));

const devices = [
  { name:'Studio PC', paired:true, trusted:true, online:true },
  { name:'Gaming PC', paired:false, trusted:true, online:true, remote:true, resume:true, vr:true },
  { name:'Travel laptop', laptop:true, paired:true, online:false },
  { name:'Office laptop', laptop:true, online:true }
];
let selected = devices[0], phase = 'home';
const mode = () => selected.vr ? 'SteamVR' : 'Direct';
const needsPair = () => !selected.vr && !selected.paired;
const unavailable = () => !selected.online || (needsPair() && selected.remote);
const action = () => !selected.online ? 'PC offline' : unavailable() ? 'Pairing required on local network' :
  needsPair() ? 'Pair for Direct' : selected.vr && selected.resume ? 'Resume SteamVR' :
  selected.vr ? 'Start SteamVR' : 'Start Direct Connection';
const route = () => !selected.online ? 'Open ALVR Beam Streamer on this PC' :
  unavailable() ? 'How to pair for remote Direct' :
  needsPair() ? 'Wi-Fi · One-time network pairing' :
  selected.vr ? `${selected.remote ? 'Tailscale' : 'Wi-Fi'} · SteamVR via ALVR` : 'Wi-Fi · Encrypted Direct';

function controls() {
  return `<div class="action">
    <div class="modes" role="group" aria-label="Stream mode">
      <button data-mode="direct" aria-pressed="${!selected.vr}">${icon('direct')}Direct</button>
      <button data-mode="vr" aria-pressed="${!!selected.vr}">${icon('vr')}SteamVR</button>
    </div>
    <button class="route" data-action="details">${icon(!selected.vr && selected.paired ? 'lock' : 'wifi')}${route()}${icon('info')}</button>
    <button class="primary" data-action="start" ${unavailable() ? 'disabled' : ''}>${action()}${unavailable() ? '' : icon('arrow')}</button>
  </div>`;
}

function row(pc) {
  const open = pc === selected;
  const status = !pc.online ? 'Offline' : pc.remote ? 'Remote' : 'Nearby';
  const label = pc.resume ? 'SteamVR running' : pc.paired ? 'Direct paired' : pc.trusted ? 'Known PC' : 'Not paired';
  return `<div class="item ${open ? 'open' : ''}">
    <button class="row" data-index="${devices.indexOf(pc)}" aria-expanded="${open}">
      <span class="tile">${icon(pc.laptop ? 'laptop' : 'pc')}</span>
      <span class="name"><strong>${pc.name}</strong><small class="${pc.online ? 'online' : 'offline'}">${status} · ${label}</small></span>
      <i>${icon('next')}</i>
    </button>${open ? controls() : ''}</div>`;
}

function draw() {
  const known = devices.filter(pc => pc.trusted || pc.paired);
  const nearby = devices.filter(pc => !known.includes(pc));
  $('#list').innerHTML = `<div class="group">My PCs <span>${known.length}</span></div>${known.map(row).join('')}` +
    (nearby.length ? `<div class="group">New on Wi-Fi <span>${nearby.length}</span></div>${nearby.map(row).join('')}` : '');
  $('#home').hidden = phase !== 'home';
  $('#flow').hidden = phase === 'home';
  const steps = {
    home: [null, '', '', 'Try Gaming PC to resume SteamVR, or Office laptop to preview first-time setup.'],
    network: ['Pair for Direct', 'Compare this code on both screens. Pairing saves the encrypted link, not keyboard or mouse access.', 'Codes match', 'Confirm the network pairing on this PC too.', 'A74B  3F21  86D0'],
    menu: ['Allow this session', 'Compare the menu code on both screens. This lets you choose what to run for this session only.', 'Codes match', 'Allow menu access for this session only.', '14DA  93B7  AC65'],
    trust: ['Approve on your PC', 'Match this headset ID in ALVR Beam Streamer, then choose Trust & connect there.', 'Simulate PC approval', 'Review the headset ID before trusting this Beam.', '1428.client'],
    live: [selected.vr ? 'SteamVR' : 'Direct Connection', 'Simulated stream · Keyboard and mouse access is separate and stays off.', 'End stream', 'Streaming to Beam Pro. No PC input access.']
  };
  const [heading, text, button, hint, code] = steps[phase];
  const match = code ? `<span class="code">${code}</span>` : '';
  $('#companion').innerHTML = `<div class="pc-title">${icon('pc')}${selected.name} · ${selected.online ? mode() : 'Offline'}</div>
    <p>${hint}</p>${match}${code ? '<small>Demo only · PC confirmation simulated</small>' : ''}`;
  $('#flow').innerHTML = !heading ? '' : `<div class="eyebrow">${selected.name} / ${mode()}</div>
    <h3>${heading}</h3><p>${text}</p>${match}
    <button class="primary" data-action="next">${button}</button>
    ${phase !== 'live' ? '<button class="secondary" data-action="cancel">Cancel</button>' : ''}`;
}

function advance() {
  if (phase === 'live') {
    selected.resume = false;
    phase = 'home';
  } else if (phase === 'home' && needsPair()) phase = 'network';
  else if (phase === 'network' || (phase === 'home' && !selected.trusted)) {
    if (phase === 'network') selected.paired = true;
    phase = 'menu';
  } else if (phase === 'menu' && !selected.trusted) phase = 'trust';
  else {
    selected.trusted = true;
    phase = 'live';
  }
  draw();
}

function sheet(title, content) {
  const dialog = $('#sheet');
  dialog.innerHTML = `<h3 id="sheet-title">${title}</h3>${content}<button class="secondary" data-action="close">Close</button>`;
  dialog.showModal();
}

document.addEventListener('click', event => {
  const target = event.target.closest('button');
  if (!target) return;
  const {index, mode: choice, action: command} = target.dataset;
  if (index != null) {
    selected = devices[index];
    draw();
    $('.open').scrollIntoView({block:'nearest'});
  } else if (choice) {
    selected.vr = choice === 'vr';
    draw();
    $(`[data-mode=${choice}]`).focus({preventScroll:true});
  } else if (command === 'details') {
    sheet('Connection details', `<p>${route()}</p>
      <p>${selected.vr ? 'SteamVR uses the existing ALVR connection. No Direct network pairing is required.' :
        selected.paired ? 'Direct is paired. To connect remotely, make sure both devices are online and reachable through Tailscale or your configured provider.' :
        'Before using Direct remotely, pair once on the same local network. Connect your Beam and PC to that network, tap Refresh, then select Direct and tap Pair for Direct. Confirm the code on both screens.'}</p>
      <p>${selected.trusted ? 'Headset trusted.' : 'Headset approval needed on the PC.'} Keyboard and mouse are off.</p>`);
  } else if (command === 'close') $('#sheet').close();
  else if (command === 'cancel') { phase = 'home'; draw(); }
  else if (command === 'start' || command === 'next') advance();
});
$('#reset').onclick = () => location.reload();
$('#scan').onclick = () => {
  $('#scan').classList.add('busy');
  setTimeout(() => {
    devices[2].online = true;
    $('#scan').classList.remove('busy');
    draw();
  }, 800);
};
$('#manual').onclick = () => {
  sheet('Add a PC', `<form><label>Wi-Fi or VPN address<input required placeholder="192.168.1.32" inputmode="decimal"></label>
    <p>Manual IP uses the existing ALVR connection.</p><button class="primary">Preview PC</button></form>`);
  $('#sheet form').onsubmit = event => {
    event.preventDefault();
    const input = $('#sheet input');
    const parts = input.value.trim().split('.');
    if (parts.length !== 4 || !parts.every(p => /^(0|[1-9]\d{0,2})$/.test(p) && Number(p) <= 255)) {
      input.setCustomValidity('Enter an IPv4 address.');
      input.reportValidity();
      input.oninput = () => input.setCustomValidity('');
      return;
    }
    selected = devices.find(pc => pc.manual) || { online:true, vr:true, manual:true };
    selected.name = parts.join('.');
    if (!devices.includes(selected)) devices.push(selected);
    $('#sheet').close();
    draw();
    $('.open').scrollIntoView({block:'nearest'});
  };
};
draw();
