const $ = q => document.querySelector(q);
const paths = {
  refresh:'M20 10a8 8 0 1 0-1 7M20 4v6h-6',
  pc:'M3 4h18v13H3zM12 17v4M7 21h10',
  phone:'M8 2h8q2 0 2 2v16q0 2-2 2H8q-2 0-2-2V4q0-2 2-2M11 18h2',
  laptop:'M4 5h16v12H4zM4 17l-3 3h22l-3-3',
  devices:'M10 16H2V4h17v2M7 16v4H4h6M14 9h8v12h-8z',
  glasses:'M2 9l3-4m17 4-3-4M2 10q4-2 10 0 6-2 10 0l-1 6q-1 2-6 1l-2-4h-2l-2 4q-5 1-6-1z',
  home:'M3 10l9-8 9 8v11h-6v-7H9v7H3z', arrow:'M9 6l6 6-6 6',back:'M15 6l-6 6 6 6',
  tune:'M3 7h4m4 0h10M3 17h10m4 0h4M7 7a2 2 0 1 0 4 0 2 2 0 1 0-4 0M13 17a2 2 0 1 0 4 0 2 2 0 1 0-4 0',
  clock:'M3 12a9 9 0 1 0 18 0 9 9 0 1 0-18 0M12 7v5l4 2',
  search:'M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0M15 15l6 6',
  key:'M4 5h16q2 0 2 2v10q0 2-2 2H4q-2 0-2-2V7q0-2 2-2M6 9h.1M10 9h.1M14 9h.1M18 9h.1M7 14h10',
  lock:'M5 10h14v11H5zM8 10V7a4 4 0 0 1 8 0v3M12 15v2',
  remove:'M3 6h18M9 6V3h6v3M6 6l1 15h10l1-15M10 10v7m4-7v7',
  edit:'M4 16L16 4l4 4L8 20H4zM14 6l4 4',
  signal:'M2 8q10-9 20 0M5.5 12q6.5-6 13 0M9 16q3-3 6 0M12 20h.1',
  external:'M11 5H4v15h15v-7M12 12L21 3M14 3h7v7',
  close:'M5 5l14 14M19 5L5 19', min:'M4 12h16', max:'M5 5h14v14H5z',
  play:'M7 4l13 8L7 20z', plus:'M5 12h14M12 5v14', check:'M4 13l5 5L20 6'
};
function icon(name) {
  const mark = '<path fill="currentColor" stroke="none" d="M0 21 10 3h5L5 21zm8 0 4.5-8H17l-2.3 4H18L14 10l2.6-4.6L25 21z"/>';
  return `<svg aria-hidden="true" viewBox="0 0 25 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">${name==='logo'?mark:`<path d="${paths[name]}"/>`}</svg>`;
}
const logo = `<div class="logo">${icon('logo')}<span><b>ALVR</b> Beam</span></div>`;
const art = `<svg class="art" viewBox="0 0 260 194" fill="none" aria-hidden="true">
  <g stroke="#ff9466" stroke-opacity=".25" transform="rotate(-18 146 98)">
    ${[42,65,90,116,145].map(r=>`<ellipse cx="148" cy="95" rx="${r}" ry="${r*.72}"/>`).join('')}
  </g>
  <circle cx="209" cy="34" r="3" fill="#ffb298"/><circle cx="64" cy="145" r="4" fill="#ff8459"/>
  <g transform="translate(52 52) rotate(-10 85 48)" stroke-linejoin="round" stroke-linecap="round">
    <path d="M12 52L45 6q4-5 13-3l35 9M173 59l-12-41-37-7" stroke="#ffa17b" stroke-width="6"/>
    <path d="M6 34Q39 24 84 39Q134 26 177 42l-10 43q-5 14-23 13l-33-3q-12-1-17-16l-6-16q-4-6-8-1L67 81Q62 91 49 88l-26-6q-10-3-12-13z" fill="#201c24" stroke="#ff9e78" stroke-width="3"/>
    <path d="M16 43q26-5 57 2L48 78l-23-6q-5-1-6-10zM98 48q37-8 68 0l-8 32q-1 8-11 7l-33-3q-6-1-9-11z" fill="#633c3a" stroke="#dd7454"/>
    <path d="M30 49l-6 10m18-9L28 70m96-16-12 21m24-21-13 23" stroke="#fea07c" stroke-opacity=".55" stroke-width="3"/>
  </g></svg>`;
const permissions = [
  ['lock','Direct pairing','Encrypted remote connections'],
  ['glasses','ALVR trust','Headset streaming'],
  ['key','PC input','Keyboard and mouse']
];
function clean(text) {
  const span=document.createElement('span');
  span.textContent=text;
  return span.innerHTML.replaceAll('"','&quot;');
}
const online=d=>!offline && d.online;
const state=d=>`<span class="state"><span class="dot ${online(d)?'':'off'}"></span>${online(d)?'Online':'Offline'}</span>`;
const tile=d=>`<span class="tile ${online(d)?'online':''}">${icon(d.type)}</span>`;
const title=m=>m===phone?'Manage PCs':'Paired devices';
const item=m=>m.devices.find(d=>d.id===m.id);
const active=(a,b)=>a===b?'active':'';
const label=(text,sub)=>`<span class="text"><b>${text}</b><small>${sub}</small></span>`;
const button=(id,text,kind='button')=>`<button class="${kind}" data-act="${id}">${text}</button>`;
function rows(m,devices) {
  return devices.map(d=>{
    const names=['Direct','ALVR','Input'].filter((_,i)=>d.grants[i]).join(' · ');
    const detail=m===phone?`${online(d)?'Online':'Offline'} · ${names}`:`${names}  ·  ${clean(d.last)}`;
    return button(`device:${d.id}`,`${tile(d)}${label(clean(d.name),detail)}${state(d)}${icon('arrow')}`,'row');
  }).join('') || '<div class="empty">No matching devices</div>';
}
function events(m,id) {
  return m.history.filter(e=>!id || id===e.id).map(e=>{
    const entry=`${icon(e.what==='Forgotten'?'remove':'clock')}${label(clean(e.name),clean(e.what))}<time>${clean(e.when)}</time>`;
    return !id && m.devices.some(d=>d.id===e.id) ? button('device:'+e.id,entry+icon('arrow'),'row event') :
      `<div class="row event">${entry}</div>`;
  }).join('');
}
function results(m) {
  if(m.page==='History')return events(m);
  return rows(m,m.devices.filter(d=>d.name.toLowerCase().includes(m.q.toLowerCase()) &&
    (m.filter==='All' || online(d)===(m.filter==='Online'))));
}
function list(m) {
  return `${m===phone?button('Computers',icon('back')+'Computers','back'):''}
    <div class="head"><h1>${title(m)}</h1></div>
    <div class="tabs">${button('Devices',`Saved <b>${m.devices.length}</b>`,active(m.page,'Devices'))}
      ${button('History','Pairing history',active(m.page,'History'))}</div>
    ${m.note?`<p class="hint" role="status">${clean(m.note)}</p>`:''}
    ${m.page==='History'?'<p class="hint">Local history, newest first. Forgotten devices no longer have access.</p>':`
    <div class="options"><label class="search">${icon('search')}<input type="search" aria-label="Search saved devices" placeholder="Search" value="${clean(m.q)}"></label>
    <select aria-label="Availability">${['All','Online','Offline'].map(f=>`<option ${f===m.filter?'selected':''} value="${f}">${f==='All'?'All states':f}</option>`).join('')}</select></div>`}
    <div class="card results">${results(m)}</div>
    ${m.page==='History'?'':'<p class="hint">You can manage offline devices too.</p>'}`;
}
function detail(m) {
  const d=item(m);
  return `${button('Devices',icon('back')+title(m),'back')}
    <div class="identity">${tile(d)}<div class="text"><h2>${clean(d.name)}</h2>${state(d)}</div>
    <button class="icon" data-act="rename" aria-label="Rename device">${icon('edit')}</button></div>
    <p class="hint">Paired ${clean(d.since)}<br>Last connected: ${clean(d.last)}</p>
    <div class="spread section"><h3>Access on this ${m===pc?'PC':'Beam'}</h3></div>
    <div class="card">${permissions.map(([glyph,name,sub],i)=>`<div class="row">${icon(glyph)}
      ${label(name,sub)}${d.grants[i]?button('revoke:'+i,'Revoke','danger'):'<small>Off</small>'}</div>`).join('')}</div>
    <div class="spread section"><h3>Pairing history</h3></div>
    <div class="card">${events(m,d.id)}</div>
    ${button('forget',`${icon('remove')} Forget ${m===phone?'PC':'device'}`,'danger full')}
    <p class="hint">Works offline. This removes local access, not the saved record on the other device.</p>`;
}

function overview() {
  const known=pc.devices.filter(online),nearby=pc.nearby.filter(online);
  const connected=!!streaming && (pc.native || streaming.id===1);
  const available=known.map(d=>button(`device:${d.id}`,tile(d)+label(clean(d.name),
    connected && d.id===streaming.id?`Streaming · ${mode}`:connectionLocation(d))+state(d)+icon('arrow'),'row'));
  const fresh=nearby.map(d=>button(`pair:${d.id}`,tile(d)+label(clean(d.name),connectionLocation(d))+
    '<span class="accent">Pair</span>'+icon('arrow'),'row'));
  return `<div class="head"><h1>Overview</h1><span class="pill"><span class="dot"></span>${pc.offline?'Unavailable':'Streamer online'}</span></div>
    <div class="hero">${art}<div class="eyebrow">${connected?`Streaming · ${mode}`:mode+' mode'}</div>
      <h2>${connected?'Connected to '+clean(pc.devices.find(d=>d.id===streaming.id)?.name || 'Beam Pro'):clean(pc.heading || 'Ready to connect')}</h2>
      <p>${connected?clean(pc.stats):pc.directOnly?'Open ALVR Beam, select this PC and choose Direct.':'Open ALVR Beam, select this PC and choose Direct or SteamVR.'}</p>
      <div class="action">${connected?button('stop','Disconnect','button'):pc.directOnly?
        (mode==='Direct'?'':button('switch','Start Direct')):mode==='Choose on Beam'?
        button('switch','Start Direct')+button('steam','Start SteamVR'):button('switch',`Switch to ${mode==='Direct'?'SteamVR':'Direct'}`)}
      ${button('network','PC details','')}</div>
    </div>
    ${pc.requests?.length?`<div class="section spread"><h3>Headset requests</h3></div><div class="card">${
      pc.requests.map(d=>`<div class="row">${label(clean(d.name),clean(d.label))}${button('decline:'+d.id,'Decline')}${button('trust:'+d.id,'Trust & connect','primary')}</div>`).join('')}</div>`:''}
    <div class="section spread"><h3>Available now · ${available.length+fresh.length}</h3>${button('Devices','Manage all '+icon('arrow'),'')}</div>
    <div class="card">${[...available,...fresh].join('') || '<div class="empty">No devices online. Find saved devices in Manage all.</div>'}</div>`;
}
function startupSelect() {
  const choices=pc.directOnly?['Choose on Beam','Direct']:['Choose on Beam','Direct','SteamVR'];
  return `<select aria-label="On startup" data-startup>${choices.map(s=>`<option ${s===startup?'selected':''}>${s}</option>`).join('')}</select>`;
}
function toggle(key,on) {
  return `<button class="toggle" aria-label="${key}" data-act="${key}" aria-pressed="${on}"></button>`;
}
function settings() {
  return `<div class="head"><h1>Settings</h1></div>
    <div class="card"><div class="row">${label('On startup','Which mode to start')}${startupSelect()}</div>
      ${button('network',icon('signal')+label('Network & identity',clean(pc.network))+icon('arrow'),'row')}</div>
    <div class="section spread"><h3>Direct</h3></div>
    <div class="card"><div class="row">${label('Auto packet size','Check before each legacy stream')}${toggle('Auto packet size',automatic)}</div>
      <div class="row">${label('Auto-start app','Only when a trusted stream starts')}${toggle('Auto-start app',autostart)}</div>
      <div class="row">${pc.canLaunch?`<button class="producer" data-act="launch" title="Start app">${label('Producer',clean(pc.producer))}</button>`:
        label('Producer',clean(pc.producer))}${button('producer','Choose app')}</div></div>
    <div class="section spread"><h3>Diagnostics</h3></div>
    <div class="card"><div class="row">${label('Video',clean(pc.video))}${icon('check')}</div>
    ${mode==='SteamVR' && pc.native?`<div class="row">${label('Automatic compatibility','Check video settings before connecting')}${toggle('Compatibility',pc.compatible)}</div>`:''}
    <div class="row">${label('ALVR 20.14.1',clean(pc.videoStatus))}${button('alvr','Open ALVR')}</div></div>`;
}
function computerCard(d) {
  const open=selected===d;
  return `<div class="card computer ${open?'expanded':''}">
    <button class="row" data-act="select:${d.id}" aria-expanded="${open}">${tile(d)}
      ${label(clean(d.name),`<span class="dot"></span> ${connectionLocation(d)}`)}${icon('arrow')}</button>
    ${open?connectionControls(optionsFor(d)):''}</div>`;
}
function computers() {
  const visible=availableComputers([...phone.devices,...phone.nearby].filter(online));
  if(!visible.includes(selected))selected=visible[0];
  return `<div class="head computer-heading"><h1>Computers</h1>
    <div class="scan-tools">${button('Devices','Manage')}
    <button class="icon" id="scan" aria-label="Refresh computers" title="Refresh computers">${icon('refresh')}</button></div></div>
    <div class="eyebrow spread scan-line"><span>${streaming?'Streaming':`Available PCs · <span id="online-count">${visible.length}</span>`}</span><small id="scan-status"></small></div>
    ${streaming?`<div class="card"><div class="row">${tile(streaming)}${label(clean(streaming.name),streaming.vr?'SteamVR':'Direct Connection')}</div></div>
      ${button('stop','End stream','full button')}`:`
    <div class="connections"><div id="online-pcs">${visible.map(computerCard).join('')}</div>
    ${visible.length?'':`<div class="card empty">${phone.scanning?'Looking for computers…':'No PCs online.<br>Saved PCs are still in Manage.'}</div>`}
    </div>${button('manual',icon('plus')+'Enter IP address','manual')}`}`;
}
function content(m) {
  if(m.panel)return connectionPanel(m.panel);
  if(m.page==='Overview')return overview();
  if(m.page==='Settings')return settings();
  if(m.page==='Computers')return computers();
  if(m.page==='detail')return detail(m);
  return list(m);
}
function render(side) {
  const m=models[side],area=$('#'+side);
  if(m===pc) {
    const nav=[['home','Overview'],['devices','Devices'],['tune','Settings']];
    area.innerHTML=`<div class="pc-title">${icon('logo')} ALVR Beam Streamer
      <div class="chrome">${['min','max','close'].map((key,i)=>`<button data-act="${key}" aria-label="${['Minimize','Maximize or restore','Close'][i]}">${icon(key)}</button>`).join('')}</div></div>
      <div class="shell"><div class="rail">${logo}
      ${nav.map(([glyph,name])=>`<button aria-label="${name}" title="${name}" class="${active(name,['detail','History'].includes(m.page)?'Devices':m.page)}"
        data-act="${name}">${icon(glyph)}<span class="label">${name}</span>${name==='Devices'?`<span class="badge">${m.devices.length}</span>`:''}</button>`).join('')}
      <div class="bottom"><button data-act="alvr" title="Open ALVR">${icon('external')}<span class="label">Open ALVR</span></button>
        <div class="local"><b>${clean(pc.name)}</b><small>ALVR Beam Streamer</small></div></div>
      </div><div class="pane ${m.page==='Overview'?'overview':''}">${content(m)}</div></div>`;
  } else {
    area.innerHTML=`<div class="bar">${logo}<div class="state">${icon('glasses')} ${clean(phone.tracking)}</div></div>
      <div class="pane ${m.page==='Computers'?'computers':''}">${content(m)}</div>`;
    syncRefresh();
  }
  serviceRow(side);
}
function renderAll() { render('pc'); render('phone'); }
function show(side,title,body,accept='',destructive=false) {
  const area=$('#'+side);
  const modal=document.createElement('div');
  modal.className='sheet';
  modal.innerHTML=`<div class="box" role="dialog" aria-modal="true" aria-label="${clean(title)}">
    <h2>${clean(title)}</h2><div class="warn">${body}</div>
    <div class="action">${button('cancel',accept?'Cancel':'Close','')}${accept?button('confirm',accept,destructive?'delete':'primary'):''}</div></div>`;
  [...area.children].forEach(el=>el.inert=true);
  area.append(modal);
  if(side==='phone')syncRefresh();
  (modal.querySelector('input')||modal.querySelector('button')).focus();
}
function dismiss(side) {
  const area=$('#'+side);
  area.querySelector('.sheet')?.remove();
  [...area.children].forEach(el=>el.inert=false);
  if(side==='phone')syncRefresh();
}
