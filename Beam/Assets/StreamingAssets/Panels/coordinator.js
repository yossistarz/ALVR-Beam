const serviceTitle='Remote coordinator service';
let healthSequence=0;
paths.cloud='M6 18a4.5 4.5 0 0 1-.4-9A6.5 6.5 0 0 1 18 10a4 4 0 0 1 0 8H6Z';

function serviceRow(side) {
  const m=models[side];
  if(m.panel || m.page!==(side==='pc'?'Settings':'Devices'))return;
  const url=m.coordinator;
  let summary='Off · Find paired devices remotely';
  if(url) {
    try {summary=`On · ${clean(new URL(url).host)}`;} catch {summary='Check service URL';}
  }
  const row=button('coordinator',icon('cloud')+label(serviceTitle,summary)+icon('arrow'),url?'row configured':'row');
  const pane=$(`#${side} .pane`);
  if(side==='pc') {
    const network=pane.querySelector('[data-act=network]');
    network.parentElement.classList.add('coordinator-card');
    network.insertAdjacentHTML('afterend',row);
  } else {
    pane.querySelector('.head').insertAdjacentHTML('afterend',`<div class="card coordinator-card">${row}</div>`);
  }
}

function configureService(side,exampleHost='',demo=false) {
  const m=models[side],current=m.coordinator;
  const initial=current || (m.native?'':exampleHost);
  let enabled=!!current || (!m.native && demo),timer,verified='';
  show(side,serviceTitle,`Find paired devices outside your local network. Use the same service on your PC and Beam.
    <div class="service-switch"><b>Use service</b>
      <button class="toggle" aria-label="Use service" aria-pressed="${enabled}"></button></div>
    <div class="endpoint"><label>Service URL<input type="url" maxlength="512" autocomplete="off" spellcheck="false"
      placeholder="Enter an HTTPS URL" value="${clean(initial)}"></label>
      <div class="health" role="status" aria-live="polite"></div>
      <button class="retry">Test again</button></div>
    <p class="service-info">For connection setup only. <b>Video stays direct.</b></p>`,'Save');
  const box=$(`#${side} .box`);
  box.classList.add('coordinator');
  const input=box.querySelector('input'),toggle=box.querySelector('.toggle');
  const save=box.querySelector('[data-act=confirm]'),retry=box.querySelector('.retry');
  const result=box.querySelector('.health');
  function status(state,message) {
    result.dataset.status=state;
    result.innerHTML=(state==='ok'?icon('check'):state==='error'?icon('close'):'')+message;
  }
  function check() {
    const request=String(++healthSequence);
    m.healthRequest=request;
    clearTimeout(timer);
    verified='';
    save.disabled=enabled || !current;
    toggle.setAttribute('aria-pressed',enabled);
    box.querySelector('.endpoint').hidden=!enabled;
    retry.hidden=true;
    if(!enabled)return;
    const value=input.value.trim();
    if(!value)return status('idle','Enter an HTTPS address to check compatibility.');
    let url;
    try {url=new URL(value);} catch {}
    if(!url || url.protocol!=='https:' || url.username || url.password || /[?#\\]/.test(value))
      return status('error','Use an HTTPS URL without credentials, query or fragment.');
    status('checking','Checking /health…');
    m.healthResult=(id,version)=>{
      if(!box.isConnected || id!==m.healthRequest || !enabled || value!==input.value.trim())return;
      retry.hidden=false;
      if(version===-2)return status('error','Not a compatible coordinator service.');
      if(version<=0)return status('error','Service unreachable. Check the URL or network.');
      if(version!==1)return status('error',`Incompatible API · Service v${Number(version)}, expected v1.`);
      status('ok','Compatible · API v1');
      verified=value;
      save.disabled=false;
    };
    timer=setTimeout(()=>{
      if(box.isConnected && request===m.healthRequest)checkService(m,request,value);
    },500);
  }
  toggle.onclick=()=>{enabled=!enabled;check();if(enabled)input.focus();};
  input.oninput=retry.onclick=check;
  const apply=()=>{
    if(save.disabled || enabled && (!verified || input.value.trim()!==verified))return false;
    saveService(side,enabled?verified:'');
  };
  if(m.native)pending=apply;
  else m.pending=apply;
  check();
  if(!enabled)toggle.focus();
}

let lookupSequence=0,lookupTimer;
function cancelSuggestions() {
  if(!phone.lookup)return;
  phone.lookup=null;
  clearTimeout(lookupTimer);
  stopLookup();
}
function refreshSuggestions(focusFirst=false) {
  const list=$('#phone .suggestions');
  if(!list)return;
  cancelSuggestions();
  const id=String(++lookupSequence);
  list.setAttribute('aria-busy','true');
  list.innerHTML=`<div class="suggestions-title checking">${icon('refresh')} Verifying paired PCs…</div>`;
  phone.lookup=(reply,urls,rejected)=>{
    if(id!==reply || !list.isConnected || list.hidden)return;
    clearTimeout(lookupTimer);
    phone.lookup=null;
    list.setAttribute('aria-busy','false');
    list.innerHTML=`<div class="suggestions-title">${icon('lock')} ${urls.size?'Verified on this network':'Paired PCs on this network'}
      <button class="lookup-again" aria-label="Refresh PC suggestions" title="Refresh PC suggestions">${icon('refresh')}</button></div>`;
    list.querySelector('.lookup-again').onclick=()=>refreshSuggestions(true);
    if(rejected)list.insertAdjacentHTML('beforeend','<small class="not-verified">One PC could not verify its identity. Its URL is hidden.</small>');
    if(!urls.size && !rejected)list.insertAdjacentHTML('beforeend','<small>No suggestions yet. Check that a paired PC is on this network with the service enabled.</small>');
    for(const [url,names] of urls) {
      const option=document.createElement('button');
      option.className='row';
      option.innerHTML=icon('pc')+label(clean(names.join(', ')),clean(url));
      option.onclick=()=>{
        const input=$('#phone .endpoint input');
        input.value=url;
        input.dispatchEvent(new Event('input',{bubbles:true}));
        const source=$('#phone .verified-source');
        source.innerHTML=icon('lock')+`From ${clean(names.join(', '))} · Verified`;
        source.hidden=false;
      };
      list.append(option);
    }
    if(focusFirst)(list.querySelector('.row')||list.querySelector('.lookup-again')).focus();
  };
  lookupTimer=setTimeout(()=>{
    phone.lookup?.(id,new Map(),false);
    stopLookup();
  },8000);
  requestSuggestions(id);
}
function serviceDialog(side,exampleHost,demo=false,expand=false) {
  configureService(side,side==='phone' && (!demo || expand)?'':exampleHost,demo);
  const box=$(`#${side} .coordinator`);
  const intro=box.querySelector('.warn').firstChild;
  if(side==='pc') {
    intro.textContent='Find paired devices outside your local network.';
    box.querySelector('.endpoint').insertAdjacentHTML('beforeend',`<div class="setup-tip">${icon('phone')}
      <div><b>Set up your Beam too</b><small>Save here first. On your Beam, open Manage PCs → Remote coordinator service. Turn it on, choose ${clean(pc.name)} under Service URL, then save.</small>
      <small class="sharing-rule">${icon('lock')} This PC shares only the saved URL, and only with a verified, paired Beam on this network.</small></div></div>`);
    return;
  }
  intro.textContent='Your Beam and PC verify each other before sharing the URL. You can also type it in.';
  const input=box.querySelector('input');
  input.placeholder='Choose a PC or enter an HTTPS URL';
  const field=input.closest('label');
  field.className='suggest-field';
  field.insertAdjacentHTML('afterend',`<button class="suggest-toggle" aria-label="Show paired PC suggestions"
    aria-expanded="false" aria-controls="suggestions">${icon('arrow')}</button>
    <div id="suggestions" class="suggestions" aria-live="polite" hidden></div>
    <small class="verified-source" hidden></small>`);
  const list=box.querySelector('.suggestions'),toggle=box.querySelector('.suggest-toggle');
  function open(visible,focusFirst=false) {
    if(visible && list.hidden)refreshSuggestions(focusFirst);
    if(!visible)cancelSuggestions();
    list.hidden=!visible;
    toggle.setAttribute('aria-expanded',String(visible));
    if(visible)box.querySelector('.verified-source').hidden=true;
  }
  phone.hideChoices=()=>{if(list.hidden || !box.isConnected)return false;open(false);return true;};
  box.querySelector('.toggle').addEventListener('click',()=>open(!field.parentElement.hidden));
  toggle.onclick=()=>open(list.hidden);
  input.addEventListener('focus',()=>open(true));
  input.addEventListener('click',()=>open(true));
  input.addEventListener('input',()=>{open(false);box.querySelector('.verified-source').hidden=true;});
  box.addEventListener('keydown',event=>{
    if(event.key==='Escape' && !list.hidden) {event.stopPropagation();open(false);}
    if(event.key==='ArrowDown' && event.target===input) {event.preventDefault();open(true,true);list.querySelector('.row')?.focus();}
  });
  open(expand);
}