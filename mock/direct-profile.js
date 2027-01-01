// Offline Direct producer preview. Only named actions and fixed layout slots
// cross this boundary; the producer never supplies markup or event handlers.
const directProfile = (() => {
  Object.assign(paths,{
    world:'<circle cx="12" cy="12" r="9"/><ellipse cx="12" cy="12" rx="4" ry="9"/><path d="M3 12h18"/>',
    groups:'<rect x="3" y="7" width="13" height="13" rx="2.5"/><path d="M8 4h10a3 3 0 0 1 3 3v8"/>',
    overview:'<path d="M3 4h7v7H3zM14 4h7v7h-7zM3 15h7v5H3zM14 15h7v5h-7z"/>',
    layers:'<path d="m2 8 10-5 10 5-10 5zM2 12l10 5 10-5M2 16l10 5 10-5"/>',
    mic:'<rect x="8.5" y="2" width="7" height="13" rx="3.5"/><path d="M5 12a7 7 0 0 0 14 0M12 19v3M9 22h6"/>',
    micOff:'<path d="M9 5a3.5 3.5 0 0 1 7 0v6M5 12a7 7 0 0 0 11 6M12 19v3M9 22h6M3 3l18 18"/>'
  });
  const chords = ['Ctrl + Alt','Ctrl + Shift + Alt','Win + Tab','Ctrl + Shift','Alt + Tab'];
  const gestures = ['Two-finger tap','Three-finger tap','Swipe three left','Swipe three right'];
  const extra = ['Previous group','Next group'];
  const defaults = [
    {label:'World scroll',glyph:'world',chord:0,lock:true},
    {label:'Window groups',glyph:'groups',chord:1,lock:true},
    {label:'Overview',glyph:'overview',chord:2,lock:false}
  ];
  let slots, bindings, enabled, editing;
  function reset() {
    slots=defaults.map(s=>({...s}));
    bindings=[2,1,3,4];
    enabled=true;
    editing=false;
  }
  reset();
  function escape(value) {
    return value.replaceAll('&','&amp;').replaceAll('<','&lt;').replaceAll('>','&gt;').replaceAll('"','&quot;');
  }
  function strip() {
    return `<button data-do="profileInfo" class="profile-heading">${icon('layers')}Windows AR Space
      <span>Direct</span>${icon('next')}</button>`;
  }
  function buttons() {
    return `<small class="lock-hint">Tap for one gesture · Swipe down to lock</small>
      <div class="shortcuts app-keys">${slots.map(({label,glyph,lock},i)=>`
        <button data-do="appKey:${i}" data-lock="${lock}" ${lock?'aria-pressed="false"':''}>
          ${icon(glyph)}${icon('lock')}<span>${escape(label)}</span></button>`).join('')}</div>`;
  }
  function binding(i) { return slots[i]?.label ?? extra[i-slots.length]; }
  function info() {
    return `${icon('layers')}<h2>Windows AR Space</h2>
      <p>Air mouse · Direct only</p>
      <div class="group">${slots.map(s=>`<div class="row">${icon(s.glyph)}<span>${escape(s.label)}
        <small>${chords[s.chord]}</small></span><b>${s.lock?'Lockable':'Press'}</b></div>`).join('')}</div>
      <p>Tap to arm or clear. Swipe down to keep a shortcut locked, then tap to unlock.</p>
      ${gestures.map((g,i)=>`<div class="systemrow">${g}<b>${escape(binding(bindings[i]))}</b></div>`).join('')}
      <button class="primary" data-do="profileToggle">Use standard controls</button>`;
  }
  function select(name,choices,current) {
    return `<select aria-label="${name}">${choices.map((s,i)=>`<option value="${i}" ${i===current?'selected':''}>${escape(s)}</option>`).join('')}</select>`;
  }
  function preview() {
    const actions=slots.map(s=>s.label).concat(extra);
    return `<div class="producer-title">${icon('layers')}<div><b>Windows AR Space</b>
      <small>${editing?'Air mouse · Three shortcut slots':enabled?'Direct profile · Air mouse':'Standard controls'}</small></div>
      <button data-do="${enabled?'profileEdit':'profileToggle'}">${editing?'Cancel':enabled?'Edit profile':'Use app profile'}</button></div>`+
      (editing?`<form id="profile-editor">${slots.map((s,i)=>`<div class="slot">
        <input required maxlength="14" aria-label="Button ${i+1}" value="${escape(s.label)}">
        ${select('Shortcut '+(i+1),chords,s.chord)}${select('Behavior '+(i+1),['Press','Lockable'],Number(s.lock))}</div>`).join('')}
        <div class="bindings">${gestures.map((g,i)=>`<label>${g}${select(g,actions,bindings[i])}</label>`).join('')}</div>
        <div class="apply"><span role="alert">Pinch and primary click stay reserved.</span><button type="submit">Apply to Beam</button></div></form>`:
      enabled?`<div class="bindings">${gestures.map((g,i)=>`<button data-do="simulate:${i}">${g}
        <strong>${escape(binding(bindings[i]))}</strong></button>`).join('')}</div>
        <p class="event-log" role="status">Try a gesture above or use the phone pad.</p>`:'');
  }
  function apply(form) {
    const next = [...form.querySelectorAll('.slot')].map((row,i)=>{
      const [label,chord,type]=row.children;
      return {...slots[i],label:label.value.trim(),chord:Number(chord.value),lock:type.value==='1'};
    });
    const error = message => { form.querySelector('[role=alert]').textContent=message; return false; };
    if (next.some(s=>!s.label) || new Set(next.map(s=>s.label.toLowerCase())).size!==next.length)
      return error('Use a different name for each button.');
    if (next.some(s=>s.lock && ![0,1,3].includes(s.chord)))
      return error('Only modifier combinations can lock.');
    if (new Set(next.map(s=>s.chord)).size!==next.length) return error('Choose distinct shortcuts.');
    slots=next;
    bindings=[...form.querySelectorAll('.bindings select')].map(el=>Number(el.value));
    editing=false;
    return true;
  }
  function describe(id) {
    const s=slots[id];
    return s ? `${s.label} · ${chords[s.chord]}` : binding(id);
  }
  return {reset,strip,buttons,preview,info,apply,describe,
    get enabled(){return enabled;},
    toggle(){enabled=!enabled;editing=false;},
    edit(){editing=!editing;},
    gesture:i=>bindings[i], chord:i=>chords[slots[i].chord]};
})();
