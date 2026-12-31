function device(id,name,type,online,last,since,grants) {
  return {id,name,type,online,last,since,grants:[...grants].map(v=>v==='1')};
}
function model(page,devices) {
  return {page,devices,filter:'All',q:'',history:devices.map(d=>({id:d.id,name:d.name,when:d.since,what:'Paired'})),note:''};
}
const pc = model('Overview',[
  device(1,'My Beam Pro','phone',true,'Just now','Dec 21, 2026','111'),
  device(2,'Living room Beam','phone',true,'Today, 09:42','Nov 8, 2026','110'),
  device(3,'Travel Beam','phone',false,'Dec 13, 2026','Oct 19, 2026','101'),
  device(4,'Office Beam','phone',false,'Oct 3, 2026','Aug 2, 2026','010')
]);
const phone = model(location.hash==='#devices'?'Devices':'Computers',[
  device(1,'Studio PC','pc',true,'Just now','Dec 21, 2026','111'),
  device(2,'Gaming PC','pc',true,'Yesterday, 18:12','Nov 14, 2026','010'),
  device(3,'Travel laptop','laptop',false,'Dec 11, 2026','Oct 12, 2026','110'),
  device(4,'Office desktop','pc',false,'Nov 18, 2026','Sep 2, 2026','001')
]);
const models = {pc,phone};
Object.assign(pc,{name:'Studio PC',network:'Studio PC · Wi-Fi · Tailscale',video:'3840 × 1088 · 72 Hz · NVENC',
  videoStatus:'Video settings verified',stats:'72 Hz · 24 Mbps · 18 ms latency',producer:'Selected on this PC'});
phone.tracking='Air 2 Ultra · 6DoF';
pc.nearby=[device(5,'Guest Beam','phone',true,'Nearby','','000')];
phone.nearby=[device(5,'Office laptop','laptop',true,'Nearby','','000')];
Object.assign(phone.devices[1],{remote:true,vr:true,resume:true});
let offline=false,mode='Direct',startup='Choose on Beam',automatic=true,autostart=false,streaming=null;
let selected=phone.devices[0];
let manualId=5;
const syncRefresh = computerRefresh(
  () => phone.page==='Computers' && document.body.dataset.view!=='pc' && !streaming && !$('#phone .sheet'),
  rescan => {
    const laptop=phone.devices.find(d=>d.id===3);
    if(!rescan || offline || !laptop || laptop.online)return;
    laptop.online=true;
    discoveryOrder.add(laptop);
    $('#online-pcs').insertAdjacentHTML('beforeend',computerCard(laptop));
    $('#online-count').textContent=$('#online-pcs').childElementCount;
  }
);
function optionsFor(d) {
  const counterpart=pc.devices.find(peer=>peer.id===1);
  const granted=i=>d.grants[i] && (d.id!==1 || !!counterpart?.grants[i]);
  return {paired:granted(0),trusted:granted(1),vr:d.vr,remote:d.remote,resume:d.resume};
}
function record(m,d,what) {
  if(!m.devices.includes(d)) {
    m.nearby=m.nearby.filter(other=>other!==d);
    m.devices.push(d);
    d.since='Today';
  }
  m.history.unshift({id:d.id,name:d.name,when:'Just now',what});
}
function pair(side,d) {
  const m=models[side];
  m.pending=()=>{
    d.grants[0]=true;
    record(m,d,'Direct paired');
    if(d.id===1) {
      const other=m===pc?phone:pc;
      const peer=[...other.devices,...other.nearby].find(p=>p.id===1);
      peer.grants[0]=true;
      record(other,peer,'Direct paired');
    }
    renderAll();
  };
  show(side,'Pair for Direct',`Compare this code on both screens for <b>${clean(d.name)}</b>.
    <div class="pair-code">A74B 3F21 86D0</div>Other device confirmation is simulated. PC input remains separate.`,'Codes match');
}
function startStream() {
  const options=optionsFor(selected);
  if(!online(selected) || connectionOptions(options).blocked)return;
  if(!options.vr && !options.paired)return pair('phone',selected);
  const counterpart=[...pc.devices,...pc.nearby].find(d=>d.id===1);
  if(!options.trusted) {
    phone.pending=()=>{
      selected.grants[1]=true;
      record(phone,selected,'Headset trusted');
      if(selected.id===1) {
        counterpart.grants[1]=true;
        record(pc,counterpart,'Headset trusted');
      }
      startStream();
    };
    return show('phone','Approve on the PC','Match the headset ID in the Streamer and select Trust & connect. This does not grant keyboard access.','Simulate PC approval');
  }
  streaming=selected;
  streaming.last='Just now';
  if(streaming.id===1) {
    mode=options.vr?'SteamVR':'Direct';
    pc.page='Overview';
    counterpart.last='Just now';
  }
  renderAll();
}
function forget(side,grant) {
  const m=models[side],d=item(m);
  const all=grant==null;
  const action=all?(m===phone?'Forget PC':'Forget device'):'Revoke access';
  const what=all?'All saved access for this device':permissions[grant][1];
  m.pending=()=>{
    if(affected)streaming=null;
    if(all)d.grants.fill(false);
    else d.grants[grant]=false;
    const removed=!d.grants.some(Boolean);
    m.history.unshift({id:d.id,name:d.name,when:'Just now',what:removed?'Forgotten':what+' revoked'});
    if(removed) {
      m.devices=m.devices.filter(other=>other!==d);
      if(!d.remote)m.nearby.push(d);
      m.page='Devices';
      m.note=d.name+' forgotten on this '+(m===pc?'PC':'Beam')+'.';
    }
    renderAll();
  };
  const affected=streaming && (m===phone?streaming===d:streaming.id===1 && d.id===1) && grant!==2;
  show(side,`${action}?`, `<strong>${clean(d.name)}</strong><p>${what} will be removed on this ${m===phone?'Beam':'PC'} only.
    ${all?'Pair again to reconnect.':'Other permissions stay unchanged.'}</p>
    <p>${affected?'The active stream will disconnect. ':''}The other device keeps its own record. A local history entry remains.</p>`,action,true);
}
document.querySelector('main').addEventListener('click',e=>{
  const b=e.target.closest('[data-act],[data-action],[data-mode]');
  if(!b)return;
  const side=b.closest('.device').id,m=models[side];
  const [command,arg]=(b.dataset.act || b.dataset.action || 'mode').split(':');
  if(command==='cancel') { m.pending=null;dismiss(side);return; }
  if(command==='confirm') {
    const pending=m.pending;
    m.pending=null;
    pending?.();
    return;
  }
  m.note='';
  switch(command) {
    case 'coordinator':return previewService(side);
    case 'device':m.id=Number(arg);m.page='detail';break;
    case 'forget':return forget(side);
    case 'revoke':return forget(side,Number(arg));
    case 'rename':{
      const d=item(m);
      show(side,'Rename device',`<label>Local nickname<input maxlength="32" value="${clean(d.name)}"></label>`,'Save');
      m.pending=()=>{
        d.name=$('#'+side+' .box input').value.trim()||d.name;
        m.q='';
        render(side);
      };
      return;
    }
    case 'select': {
      selected=[...phone.devices,...phone.nearby].find(d=>d.id===Number(arg));
      render('phone');
      $('.expanded').scrollIntoView({block:'nearest'});
      return;
    }
    case 'mode':
      selected.vr=b.dataset.mode==='vr';
      render('phone');
      $(`[data-mode="${b.dataset.mode}"]`).focus({preventScroll:true});
      $('.expanded').scrollIntoView({block:'nearest'});
      return;
    case 'details': {
      const options=connectionOptions(optionsFor(selected));
      return show('phone','Connection details',`<b>${options.route}</b><p>${options.explanation}</p>`);
    }
    case 'pair':return pair(side,m.nearby.find(d=>d.id===Number(arg)));
    case 'start':return startStream();
    case 'stop':streaming=null;renderAll();return;
    case 'switch':mode=mode==='Direct'?'SteamVR':'Direct';break;
    case 'network':return show(side,'PC details','Studio PC<br>Wi-Fi · 192.0.2.42<br>Tailscale · Connected<br><br>Addresses are shown here rather than on the main dashboard.');
    case 'alvr':return show(side,'ALVR Dashboard','This would open the Windows ALVR Dashboard. Nothing is launched from the preview.');
    case 'producer':return show(side,'Choose an app','In the Streamer, the Windows file picker opens here. Only this PC can choose the producer.');
    case 'manual':
      if(offline)return show('phone','No PCs online','Turn off All offline to simulate a manual connection.');
      show('phone','Enter IP address','<label>Wi-Fi or VPN address<input inputmode="decimal" maxlength="15" placeholder="192.0.2.42"></label><p>Simulate a reachable PC using the standard ALVR connection.</p>','Preview PC');
      m.pending=function submitAddress(){
        const input=$('#phone .box input'),address=input.value.trim();
        const parts=address.split('.');
        if(parts.length!==4 || !parts.every(p=>/^(0|[1-9]\d{0,2})$/.test(p) && Number(p)<=255)) {
          m.pending=submitAddress;
          input.setCustomValidity('Enter an IPv4 address.');
          input.reportValidity();
          input.oninput=()=>input.setCustomValidity('');
          return;
        }
        selected=[...m.devices,...m.nearby].find(d=>d.name===address);
        if(!selected) {
          selected=device(++manualId,address,'pc',true,'Nearby','','000');
          selected.manual=true;
          selected.vr=true;
          m.nearby.push(selected);
        }
        render(side);
        $('.expanded').scrollIntoView({block:'nearest'});
      };
      return;
    case 'Auto packet size':automatic=!automatic;break;
    case 'Auto-start app':autostart=!autostart;break;
    default:m.page=command;
  }
  render(side);
});
document.addEventListener('keydown',e=>{
  if(e.key==='Escape')document.querySelectorAll('.sheet').forEach(el=>dismiss(el.parentElement.id));
});
document.querySelector('main').addEventListener('input',e=>{
  const section=e.target.closest('.device'),m=models[section.id];
  if(e.target.matches('input[type=search]'))m.q=e.target.value;
  else if(e.target.hasAttribute('data-startup')){startup=e.target.value;return;}
  else if(e.target.matches('select'))m.filter=e.target.value;
  else return;
  section.querySelector('.results').innerHTML=results(m);
});
function view(name) {
  document.body.dataset.view=name;
  document.querySelectorAll('button[data-view]').forEach(b=>b.setAttribute('aria-pressed',b.dataset.view===name));
  syncRefresh();
}
document.querySelectorAll('button[data-view]').forEach(b=>b.onclick=()=>view(b.dataset.view));
$('#offline').onclick=()=>{
  offline=!offline;
  if(offline)streaming=null;
  $('#offline').setAttribute('aria-pressed',offline);
  renderAll();
};
$('#reset').onclick=()=>location.reload();
view(innerWidth<=930?'phone':'both');
const healthPreview=$('#health-preview');
const identityPreview=$('#identity-preview');
function checkService(m,id) {
  m.healthResult(id,offline || healthPreview.value==='offline'?0:healthPreview.value==='version'?2:1);
}
function saveService(side,value) {
  models[side].coordinator=value;
  render(side);
  if(side==='pc' && $('#phone .suggestions:not([hidden])'))refreshSuggestions();
}
// Simulate a new, mutually authenticated LAN request, not a pairing-time cache.
function verifiedSuggestions() {
  const urls=new Map();
  let rejected=false;
  for(const d of phone.devices) {
    if(identityPreview.value==='none' || !online(d) || d.remote || !d.grants[0])continue;
    if(d.id===1 && !pc.devices.some(p=>p.id===1 && p.grants[0]))continue;
    if(identityPreview.value==='mismatch' && d.id===1) {rejected=true;continue;}
    const url=d.id===1?pc.coordinator:d.service;
    if(!url)continue;
    if(!urls.has(url))urls.set(url,[]);
    urls.get(url).push(d.name);
  }
  return {urls,rejected};
}
let simulationTimer;
function requestSuggestions(id) {
  simulationTimer=setTimeout(()=>{
    const {urls,rejected}=verifiedSuggestions();
    phone.lookup?.(id,urls,rejected);
  },450);
}
function stopLookup(){clearTimeout(simulationTimer);}
function previewService(side,demo=false,expand=false) {
  serviceDialog(side,'https://coord.example.org',demo,expand);
}
identityPreview.onchange=()=>{
  const toggle=$('#phone .suggest-toggle');
  if(!toggle || toggle.closest('.endpoint').hidden)previewCoordinators(true);
  else if(toggle.getAttribute('aria-expanded')==='false')toggle.click();
  else refreshSuggestions();
};
healthPreview.onchange=()=>document.querySelectorAll('.coordinator .retry').forEach(b=>b.click());
function previewCoordinators(suggestions) {
  if(innerWidth<=930 && document.body.dataset.view==='both')view('phone');
  if(suggestions) {
    pc.coordinator ??= 'https://coord.example.org';
    const laptop=phone.devices.find(d=>d.id===3);
    if(laptop)Object.assign(laptop,{online:true,service:'https://travel.example.org'});
  }
  pc.page='Settings';
  phone.page='Devices';
  renderAll();
  previewService('pc',true);
  previewService('phone',true,suggestions);
}
$('#coordinator-preview').onclick=()=>previewCoordinators(false);
$('#suggestions-preview').onclick=()=>previewCoordinators(true);
if(location.hash==='#suggestions')previewCoordinators(true);
else if(location.hash==='#coordinator')previewCoordinators(false);
else renderAll();
