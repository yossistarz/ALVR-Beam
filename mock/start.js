const $ = selector => document.querySelector(selector);
const icons = {
  phone: 'M8 2h8q2 0 2 2v16q0 2-2 2H8q-2 0-2-2V4q0-2 2-2zM11 18h2',
  pulse: 'M2 12h5l3-8 4 16 3-8h5',
  back: 'M20 12H4m7-7-7 7 7 7',
  glasses: 'M2 9l3-4m17 4-3-4M2 10q4-2 10 0 6-2 10 0l-1 6q-1 2-6 1l-2-4h-2l-2 4q-5 1-6-1z',
  refresh: 'M20 10a8 8 0 1 0-1 7M20 4v6h-6',
  plus: 'M12 5v14M5 12h14',
  pc: 'M3 4h18v13H3zM12 17v4M7 21h10',
  laptop: 'M4 5h16v12H4zM4 17l-3 3h22l-3-3',
  next: 'M9 6l6 6-6 6'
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
let selected = devices[0], phase = location.hash === '#performance' ? 'performance' : 'home';
const mode = () => selected.vr ? 'SteamVR' : 'Direct';
const needsPair = () => !selected.vr && !selected.paired;

function row(pc) {
  const open = pc === selected;
  return `<div class="item ${open ? 'open' : ''}">
    <button class="row" data-index="${devices.indexOf(pc)}" aria-expanded="${open}">
      <span class="tile">${icon(pc.laptop ? 'laptop' : 'pc')}</span>
      <span class="name"><strong>${pc.name}</strong><small class="online">${connectionLocation(pc)}</small></span>
      <i>${icon('next')}</i>
    </button>${open ? connectionControls(pc) : ''}
    ${open && pc.paired ? `<button class="test-stream" data-action="performance">${icon('pulse')}Test streaming</button>` : ''}</div>`;
}

const syncRefresh = computerRefresh(() => phase === 'home' && !$('#sheet').open, rescan => {
  const laptop = devices[2];
  if (!rescan || laptop.online) return;
  laptop.online = true;
  discoveryOrder.add(laptop);
  $('#online-pcs').insertAdjacentHTML('beforeend',row(laptop));
  $('#online-count').textContent = $('#online-pcs').childElementCount;
});

function draw() {
  const testing = phase === 'performance';
  $('#performance').hidden = !testing;
  $('#home').hidden = phase !== 'home';
  $('#flow').hidden = phase === 'home' || testing;
  syncRefresh();
  if (testing) return showPerformance(selected, () => { phase='home'; draw(); });
  const online = availableComputers(devices.filter(pc => pc.online));
  $('#list').innerHTML = `<div class="group"><span>Available PCs · <span id="online-count">${online.length}</span></span><span id="scan-status"></span></div>
    <div id="online-pcs">${online.map(row).join('')}</div>`;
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
  syncRefresh();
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
  } else if (command === 'performance') {
    phase='performance';
    draw();
  } else if (command === 'details') {
    const {route, explanation} = connectionOptions(selected);
    sheet('Connection details', `<p>${route}</p>
      <p>${explanation}</p>
      <p>${selected.trusted ? 'Headset trusted.' : 'Headset approval needed on the PC.'} Keyboard and mouse are off.</p>`);
  } else if (command === 'close') $('#sheet').close();
  else if (command === 'cancel') { phase = 'home'; draw(); }
  else if (command === 'start' || command === 'next') advance();
});
$('#reset').onclick = () => location.reload();
$('#sheet').addEventListener('close', syncRefresh);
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
