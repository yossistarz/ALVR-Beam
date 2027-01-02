// Browser preview only. The sample clock advances five times faster than real time.
function showPerformance(pc, close) {
  const panel = $('#performance');
  const original = ['#headset','#concept','#description'].map(selector => [$(selector),$(selector).innerHTML]);
  $('#headset').textContent = 'No glasses connected';
  $('#concept').innerHTML = 'Check the link.<br>Skip the glasses.';
  $('#description').textContent = 'Try the test on the phone. Switch demo conditions to see which part of the stream needs attention.';
  $('#companion').innerHTML = `<div class="pc-title">${icon('pc')}${pc.name}</div>
    <p>A simulated 30-second run takes six seconds here. Nothing leaves this browser.</p>`;
  let fps=72, bitrate=30, scenario='good', timer, samples=[];
  const duration=30;
  const modes={good:'Healthy connection',wifi:'Congested Wi-Fi',decode:'Slow phone decoder'};
  const top=`<button id="test-back">${icon('back')}Computers</button>
    <h1>Test streaming</h1>
    <div class="test-pc">${icon('pc')}<strong>${pc.name}</strong><small>${connectionLocation(pc)}</small></div>`;

  function view(content) {
    panel.innerHTML=top+content;
    $('.phone').scrollTop=0;
    $('#test-back').onclick=()=>{
      clearInterval(timer);
      original.forEach(([element,html])=>element.innerHTML=html);
      panel.replaceChildren();
      close();
    };
  }

  function setup() {
    clearInterval(timer);
    const options=(title,key,values,current)=>`<fieldset><legend>${title}</legend>
      <div class="test-options">${values.map(n=>`<button data-${key}="${n}" aria-pressed="${n===current}">${n}</button>`).join('')}</div>
      </fieldset>`;
    view(`<div class="test-card intro">
        <div class="test-path">${icon('pc')}<span></span>${icon('pulse')}<span></span>${icon('phone')}</div>
        <h3>Just your PC and phone</h3>
        <p>Check video encoding, connection and decoding using a moving test scene. No glasses or desktop capture needed.</p>
        <div class="test-format">30 seconds · H.264 · 1920 × 1080 per eye</div>
      </div>
      ${options('Frame rate · fps','fps',[60,72,90],fps)}
      ${options('Video bitrate · Mbps','rate',[10,20,30,50],bitrate)}
      <label class="demo-mode">Simulated conditions
        <select id="test-condition">${Object.entries(modes).map(([id,name])=>`<option value="${id}" ${scenario===id?'selected':''}>${name}</option>`).join('')}</select>
      </label>
      <button class="primary" id="test-run">${icon('pulse')}Run test</button>
      <p class="test-note">Preview only · No network traffic or settings changes</p>`);
    panel.querySelectorAll('.test-options button').forEach(button=>button.onclick=()=>{
      if(button.dataset.fps)fps=Number(button.dataset.fps);
      else bitrate=Number(button.dataset.rate);
      for(const sibling of button.parentElement.children)sibling.setAttribute('aria-pressed',sibling===button);
    });
    $('#test-condition').onchange=e=>scenario=e.target.value;
    $('#test-run').onclick=run;
  }

  function run() {
    clearInterval(timer);
    samples=[];
    const congested=scenario==='wifi' && bitrate>20;
    const slow=scenario==='decode' && fps>60;
    const names=['PC encode','Network RTT','Phone decode','Frames dropped'];
    view(`<div class="test-card readings">
        <div class="test-heading"><span id="test-status" role="status">Testing…</span><span id="test-time">0 / 30 s</span></div>
        <div class="test-fps"><strong id="test-fps">—</strong> / ${fps} fps</div>
        <svg class="test-chart" viewBox="0 0 300 82" preserveAspectRatio="none" aria-label="Simulated received bitrate over 30 seconds">
          <path d="M0 14H300M0 45H300M0 76H300" stroke="currentColor" stroke-opacity=".16" stroke-dasharray="3 4"/>
          <path id="test-area" fill="currentColor" opacity=".12"/>
          <polyline id="test-line" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linejoin="round"/>
        </svg>
        <div class="test-key"><span id="test-rate">Receiving…</span><span>${bitrate} Mbps target</span></div>
      </div>
      <dl>${names.map((name,i)=>`<div><dt>${name}</dt><dd id="metric-${i}">—</dd></div>`).join('')}</dl>
      <div id="test-advice" aria-live="polite">Simulating a moving scene · ${modes[scenario]}</div>
      <div id="test-buttons"><button class="secondary" id="test-cancel">Cancel test</button></div>
      <p class="test-note">Simulated data · Does not measure glasses latency</p>`);
    $('#test-cancel').onclick=setup;
    const mean=key=>samples.reduce((total,s)=>total+s[key],0)/samples.length;
    function step() {
      const t=samples.length+1;
      const wave=Math.sin(t*1.7);
      const dip=congested && (t%7<3 || t%11===0);
      const rate=Math.min(bitrate,congested ? (dip?12:24) : bitrate)*(.985+.031*wave);
      const delivered=slow ? 54+Math.round(2*wave) : dip ? Math.round(fps*rate/bitrate) : fps;
      samples.push({rate,delivered,encode:3.1+.3*wave,rtt:(dip?46:6)+wave,decode:(slow?18.5:5.7)+wave*.4});
      const points=samples.map((s,i)=>`${(300*i/(duration-1)).toFixed(1)},${(76-62*s.rate/bitrate).toFixed(1)}`).join(' ');
      $('#test-line').setAttribute('points',points);
      $('#test-area').setAttribute('d',`M0 76 L${points} L${300*(t-1)/(duration-1)} 76 Z`);
      $('#test-time').textContent=`${t} / ${duration} s`;
      $('#test-fps').textContent=Math.round(mean('delivered'));
      $('#test-rate').textContent=`${mean('rate').toFixed(1)} Mbps avg`;
      ['encode','rtt','decode'].forEach((key,i)=>$(`#metric-${i}`).textContent=mean(key).toFixed(1)+' ms');
      $('#metric-3').textContent=((1-mean('delivered')/fps)*100).toFixed(1)+'%';
      if(t<duration)return;
      clearInterval(timer);
      const problem=congested || slow;
      $('.readings').classList.toggle('limited',problem);
      $('#test-status').textContent=congested?'Wi-Fi limited':slow?'Decoder limited':'Smooth at this setting';
      $('#test-advice').textContent=congested?'The link dipped below the target. Try 20 Mbps at the same frame rate.':
        slow?'The phone needs more time per frame. Try 60 fps without lowering the bitrate.':
        `The phone sustained ${fps} fps at a ${bitrate} Mbps target. Try a higher setting or repeat for comparison.`;
      $('#test-buttons').innerHTML=`<button class="primary" id="test-repeat">${congested?'Retest at 20 Mbps':slow?'Retest at 60 fps':'Run again'}</button>
        <button class="secondary" id="test-edit">Change settings</button>`;
      $('#test-edit').onclick=setup;
      $('#test-repeat').onclick=()=>{
        if(congested)bitrate=20;
        if(slow)fps=60;
        run();
      };
    }
    timer=setInterval(step,200);
  }
  setup();
}
