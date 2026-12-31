const side=window.BeamPanel?'phone':'pc';
const root=$('.device');
root.id=side;
const pc={page:'Overview'},phone={page:'Computers'},models={pc,phone},model=models[side];
const offline=false;
const modes=new Map();
let selected,streaming,mode,startup,automatic,autostart;
let pending,promptId,refreshTimer,toastTimer,waiting;
Object.assign(model,{native:true,q:'',filter:'All',devices:[],nearby:[],history:[]});

function send(action,id='',value='') {
  const json=JSON.stringify({action,id:String(id),value:String(value)});
  if(side==='phone')window.BeamPanel.post(json);
  else window.chrome.webview.postMessage(json);
}
function checkService(m,id,value) {send('checkService',id,value);}
function saveService(side,value) {send('saveService',model.healthRequest,value);}
function requestSuggestions(id) {send('suggestions',id);}
function stopLookup() {send('suggestions','0');}
function optionsFor(d) {
  const vr=modes.get(d.id) ?? (d.preferred===2);
  const options={vr,paired:d.grants[0],trusted:d.grants[1],remote:d.remote,resume:d.active===2};
  const choice=connectionOptions(options);
  if(vr && !d.standard) {
    Object.assign(choice,{blocked:true,action:'Unavailable',route:'No SteamVR route',
      explanation:'SteamVR needs a local network or Tailscale route.'});
  } else if(!vr && !d.encrypted) {
    if(d.legacy) Object.assign(choice,{action:'Start Direct Connection',route:'Legacy Direct · Unencrypted',
      blocked:false,ready:false,explanation:'Legacy Direct sends unencrypted media. Use only on a trusted network.'});
    else if(!choice.blocked || options.paired) Object.assign(choice,{blocked:true,
      route:d.grants[0]?'Direct paired · No route':'Direct not paired',
      action:d.grants[0]?'Unavailable':'Pairing required on local network'});
  } else if(!vr && d.active===1 && options.paired)choice.action='Resume Direct Connection';
  return {...options,choice};
}
function connectionPanel(p) {
  return `<div class="session"><div class="eyebrow">${clean(p.title)}</div><h2>${clean(p.name)}</h2>
    <p class="warn">${clean(p.message)}</p>${p.code?`<div class="pair-code">${clean(p.code)}</div>`:''}
    ${p.buttons.map(b=>button('session:'+b.key,clean(b.text),b.primary?'primary':'button')).join('')}</div>`;
}
function syncRefresh() {
  if(side==='phone')window.BeamPanel.setBackEnabled?.(
    !!$('.sheet') || !!phone.panel || phone.page!=='Computers');
  const scan=$('#scan');
  const enabled=scan && !document.hidden && !root.querySelector('.sheet') && !phone.panel;
  if(!enabled) {
    clearInterval(refreshTimer);
    refreshTimer=null;
    return;
  }
  scan.classList.toggle('busy',!!phone.scanning);
  scan.setAttribute('aria-busy',String(phone.scanning));
  $('#scan-status').textContent=phone.scanning?'Scanning…':phone.updated?'Updated '+phone.updated:'';
  if(!refreshTimer)refreshTimer=setInterval(()=>send('scan'),10000);
}
function redraw() {
  const focus=document.activeElement;
  const pane=$('.pane'),scroll=$('.connections');
  const offsets=[pane?.scrollTop,scroll?.scrollTop];
  const search=focus?.type==='search',cursor=search?focus.selectionStart:null;
  render(side);
  if(search) {
    const input=$('input[type=search]');
    input?.focus({preventScroll:true});
    input?.setSelectionRange(cursor,cursor);
  }
  for(const [i,el] of [$('.pane'),$('.connections')].entries())if(el)el.scrollTop=offsets[i]||0;
}
function closeSheet() {
  cancelSuggestions();
  dismiss(side);
  pending=null;
  if(waiting) {
    const state=waiting;
    waiting=null;
    receive(state);
  }
}
function dialog(name,body,accept,callback,danger=false) {
  show(side,name,body,accept,danger);
  pending=callback;
}
function notify(message) {
  clearTimeout(toastTimer);
  document.querySelector('.toast')?.remove();
  const toast=document.createElement('div');
  toast.className='toast';
  toast.role='status';
  toast.textContent=message;
  document.body.append(toast);
  toastTimer=setTimeout(()=>toast.remove(),4500);
}
function receive(data) {
  if(data.lookupId){
    const urls=new Map();
    for(const {name,url} of data.choices||[]) {
      if(!urls.has(url))urls.set(url,[]);
      urls.get(url).push(name);
    }
    phone.lookup?.(data.lookupId,urls,data.rejected);
    return;
  }
  if(data.healthId){model.healthResult?.(data.healthId,data.version);return;}
  if(data.toast){notify(data.toast);return;}
  const approval=data.prompt;
  if($('.sheet') && !promptId && !approval && !data.panel) {waiting=data;return;}
  if(promptId && approval?.id===promptId)return;
  if($('.sheet')){cancelSuggestions();dismiss(side);}
  waiting=pending=promptId=null;
  const existing=new Map([...model.devices,...model.nearby].map(d=>[d.id,d]));
  function reconcile(list) {
    return list.map(d=>Object.assign(existing.get(d.id)||{},d));
  }
  const devices=reconcile(data.devices),nearby=reconcile(data.nearby);
  for(const d of discoveryOrder)if(!devices.includes(d)&&!nearby.includes(d))discoveryOrder.delete(d);
  Object.assign(model,data,{devices,nearby,panel:data.panel?.title?data.panel:null});
  if(model.page==='detail' && !item(model))model.page='Devices';
  mode=data.mode;
  startup=data.startup;
  automatic=data.automatic;
  autostart=data.autostart;
  streaming=data.connected?{id:data.connected}:null;
  redraw();
  if(approval) {
    promptId=approval.id;
    dialog(approval.title,`<div class="multiline">${clean(approval.message)}</div>`+(approval.code?`<div class="pair-code">${clean(approval.code)}</div>`:''),
      approval.accept,()=>send('approve',approval.id));
    $('[data-act="cancel"]').textContent='Decline';
  }
}
function navigate(page) {
  model.page=page;
  render(side);
  if(side==='phone' && page==='Computers')send('scan');
}
function closeDialog() {
  if(promptId)send('declinePrompt',promptId);
  promptId=null;
  closeSheet();
}
function navigateBack() {
  if(phone.hideChoices?.())return;
  if($('.sheet')) { closeDialog(); return; }
  if(side!=='phone')return;
  if(phone.panel) {
    const cancel=phone.panel.buttons.find(b=>b.key==='0' || b.key==='end');
    if(cancel)send('session',phone.panel.id,cancel.key);
  } else if(phone.page==='detail')navigate(phone.detailParent || 'Devices');
  else if(phone.page!=='Computers')navigate('Computers');
}
root.addEventListener('click',e=>{
  const b=e.target.closest('button');
  if(!b || b.disabled)return;
  if(b.closest('.coordinator') && !b.dataset.act)return;
  if(b.id==='scan'){send('scan');return;}
  const [command,arg]=(b.dataset.act || b.dataset.action || 'mode').split(':');
  if(command==='cancel'){closeDialog();return;}
  if(command==='confirm') {
    const input=$('.box input');
    if(input && !input.reportValidity())return;
    if(pending?.(input?.value.trim())===false)return;
    promptId=null;
    closeSheet();
    return;
  }
  switch(command) {
    case 'coordinator':serviceDialog(side,'');break;
    case 'device':model.detailParent=model.page;model.id=arg;navigate('detail');break;
    case 'Devices':
      if(side==='phone' && model.page==='detail')navigateBack();
      else navigate('Devices');
      break;
    case 'Overview':case 'Settings':case 'Computers':case 'History':navigate(command);break;
    case 'select':
      selected=[...model.devices,...model.nearby].find(d=>d.id===arg);
      redraw();
      $('.expanded')?.scrollIntoView({block:'nearest'});
      break;
    case 'mode':
      modes.set(selected.id,b.dataset.mode==='vr');
      redraw();
      $(`[data-mode="${b.dataset.mode}"]`).focus({preventScroll:true});
      $('.expanded')?.scrollIntoView({block:'nearest'});
      break;
    case 'details': {
      const d=selected,{choice,vr}=optionsFor(d);
      const legacy=!vr && !d.legacy && d.standard;
      dialog('Connection details',`<b>${clean(choice.route)}</b><p>${clean(choice.explanation)}</p>
        <p>${clean(d.address||'')} · PC input is separate.</p>`,legacy?'Legacy Direct (unencrypted)':'',
        ()=>send('connect',d.id,'legacy'));
      break;
    }
    case 'start': {
      const {choice,vr}=optionsFor(selected);
      if(!choice.blocked)send('connect',selected.id,vr?'steam':selected.legacy?'legacy':'direct');
      break;
    }
    case 'session':send('session',phone.panel.id,arg);break;
    case 'rename': {
      const d=item(model);
      dialog('Rename device',`<label>Local nickname<input maxlength="32" required pattern=".*\\S.*" autocomplete="off" value="${clean(d.name)}"></label>`,
        'Save',text=>send('rename',d.id,text));
      break;
    }
    case 'forget':case 'revoke': {
      const d=item(model),all=command==='forget';
      const action=all?(side==='phone'?'Forget PC':'Forget device'):'Revoke access';
      const what=all?'All saved access for this device':permissions[Number(arg)][1];
      dialog(action+'?',`<strong>${clean(d.name)}</strong><p>${what} will be removed on this ${side==='phone'?'Beam':'PC'} only. ${
        all?'Pair again to reconnect.':'Other permissions stay unchanged.'}</p>
        <p>${streaming?.id===d.id && arg!=='2'?'The active stream will disconnect. ':''}The other device keeps its own record. A local history entry remains.</p>`,
        action,()=>send(command,d.id,arg),true);
      break;
    }
    case 'manual':
      dialog('Enter IP address','<label>Wi-Fi or VPN address<input autocomplete="off" required maxlength="15" placeholder="192.168.1.32"></label><p>Manual IP uses the existing ALVR connection.</p>',
        'Connect',value=>send('manual','',value));break;
    case 'network':dialog('PC details',`<div class="multiline">${clean(pc.details)}</div>`);break;
    case 'launch':dialog('Start app?',clean(pc.producer),'Start app',()=>send('launch'));break;
    case 'pair':dialog('Pair for Direct','On the Beam, select this computer and choose Pair for Direct. Compare the code on both screens.');break;
    case 'trust':case 'decline':send(command,arg);break;
    default:send(command);
  }
});
root.addEventListener('input',e=>{
  if(e.target.type==='search')model.q=e.target.value;
  else if(e.target.hasAttribute('data-startup')){send('startup','',e.target.value);return;}
  else if(e.target.matches('select'))model.filter=e.target.value;
  else return;
  $('.results').innerHTML=results(model);
});
document.addEventListener('keydown',e=>{
  if(e.key==='Escape' && !e.repeat && !e.isComposing)navigateBack();
  if(e.key==='Enter' && $('.box input'))$('.box [data-act="confirm"]')?.click();
});
document.addEventListener('visibilitychange',()=>{
  syncRefresh();
  if(refreshTimer)send('scan');
});
if(side==='pc')window.chrome.webview.addEventListener('message',e=>receive(e.data));
send('ready');
