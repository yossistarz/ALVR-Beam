// Both previews simulate discovery without making any network requests.
function computerRefresh(visible, update) {
  let timer, pending, last;
  const button = () => document.querySelector('#scan');
  const active = () => !document.hidden && visible() && button();

  function status() {
    const control = button();
    if (!control) return;
    control.disabled = !timer;
    control.classList.toggle('busy', !!pending);
    control.setAttribute('aria-busy', String(!!pending));
    const note = document.querySelector('#scan-status');
    if (note) note.textContent = !timer ? 'Scan paused' : pending ? 'Scanning…' : `Updated ${last}`;
  }

  function scan(manual = false) {
    if (!active() || pending) return;
    pending = setTimeout(() => {
      pending = null;
      if (!active()) return;
      update(manual || !!last);
      last = new Date().toTimeString().slice(0, 8);
      status();
    }, manual ? 700 : 150);
    if (manual) status();
  }

  function sync() {
    if (!active()) {
      clearInterval(timer);
      clearTimeout(pending);
      timer = pending = null;
    } else if (!timer) {
      timer = setInterval(scan, 10000);
      scan();
    }
    status();
  }

  document.addEventListener('visibilitychange', sync);
  window.addEventListener('focus', () => scan());
  window.addEventListener('pageshow', sync);
  document.addEventListener('click', event => {
    if (event.target.closest('#scan')) scan(true);
  });
  return sync;
}
