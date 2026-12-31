// Shared by the Beam and both design previews.
const discoveryOrder = new Set();
function availableComputers(online) {
  for (const device of online) discoveryOrder.add(device);
  return [...discoveryOrder].filter(device => online.includes(device));
}

function connectionLocation(device) {
  if (device.manual) return 'Manual IP';
  return device.remote ? 'Remote · Tailscale' : 'Nearby · Wi-Fi';
}

function connectionOptions({vr, paired, trusted, remote, resume}) {
  const pair = !vr && !paired;
  const blocked = pair && remote;
  const action = blocked ? 'Pairing required on local network' : pair ? 'Pair for Direct' :
    !vr ? 'Start Direct Connection' : !trusted ? 'Connect & request trust' :
    resume ? 'Resume SteamVR' : 'Start SteamVR';
  const route = !vr ? (paired ? 'Direct paired' : 'Direct not paired') :
    !trusted ? 'SteamVR approval needed' : resume ? 'SteamVR trusted · Running' : 'SteamVR trusted';
  const explanation = vr ?
    (trusted ? 'This headset is trusted for SteamVR.' : 'Match the headset ID on the PC and choose Trust & connect.') +
      ' SteamVR uses ALVR and does not require Direct pairing.' :
    paired ? 'Direct is paired. To connect remotely, make sure both devices are online and reachable through Tailscale or your configured provider.' :
    'Before using Direct remotely, pair once on the same local network. Connect your Beam and PC to that network, tap Refresh, then select Direct and tap Pair for Direct. Confirm the code on both screens.';
  return {action, route, explanation, blocked, ready:vr ? trusted : paired};
}

function connectionControls(device) {
  const {action, route, blocked, ready} = device.choice || connectionOptions(device);
  const symbols = {
    direct:'M4 4h16v16H4zM9 15l7-7M10 8h6v6',
    vr:'M6 5h12q3 0 3.5 4l1 7q0 3-3.5 3h-2l-3-4h-4l-3 4H5q-3.5 0-3.5-3l1-7Q3 5 6 5zM7 10h.1M17 10h.1',
    lock:'M5 10h14v11H5zM8 10V7a4 4 0 0 1 8 0v3M12 15v2',
    unlock:'M5 10h14v11H5zM8 10V7a4 4 0 0 1 8 0M12 15v2',
    info:'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0M12 11v6M12 7v.1',
    arrow:'M4 12h16m-6-6 6 6-6 6'
  };
  const glyph = name => `<svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor"
    stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="${symbols[name]}"/></svg>`;
  return `<div class="launch">
    <div class="modes" role="group" aria-label="Stream mode">
      <button data-mode="direct" aria-pressed="${!device.vr}">${glyph('direct')}Direct</button>
      <button data-mode="vr" aria-pressed="${!!device.vr}">${glyph('vr')}SteamVR</button>
    </div>
    <button class="route" data-action="details" data-ready="${!!ready}">${glyph(ready?'lock':'unlock')}${route}${glyph('info')}</button>
    <button class="primary" data-action="start" ${blocked?'disabled':''}>${action}${blocked?'':glyph('arrow')}</button>
  </div>`;
}
