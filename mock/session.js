// A single simulated session drives all three views. No network or device access.
class Session {
  constructor() {
    this.phase = 'ready';
    this.model = 'Air 2 Ultra';
    this.position = true;
    this.online = true;
    this.steamReady = true;
    this.trusted = false;
    this.ip = '192.168.1.42';
  }

  get tracking() {
    if (!this.model) return 'No glasses';
    return this.model === 'Air 2 Ultra' && this.position ? '6DoF' : '3DoF';
  }

  get active() {
    return ['starting', 'live', 'lost', 'failed'].includes(this.phase);
  }

  connect(ip = this.ip) {
    if (this.active || !this.model) return;
    if (!this.online || ip !== this.ip) {
      this.phase = 'missing';
      return;
    }
    this.phase = this.trusted ? 'starting' : 'request';
  }

  approve() {
    if (this.phase !== 'request') return;
    this.trusted = true;
    this.phase = 'starting';
  }

  finishStartup() {
    if (this.phase === 'starting') this.phase = this.steamReady ? 'live' : 'failed';
  }

  setSteamReady(ready) {
    this.steamReady = ready;
    if (!ready && this.phase === 'live') this.phase = 'failed';
    if (ready && this.phase === 'failed') this.phase = 'starting';
  }

  setOnline(online) {
    this.online = online;
    if (!online) this.phase = this.active ? 'lost' : 'missing';
    else if (this.phase === 'missing') this.phase = 'ready';
  }

  setModel(model) {
    this.model = model;
    this.position = true;
    if (!model) this.end();
  }

  end() {
    this.phase = this.online ? 'ready' : 'missing';
  }
}

if (typeof module !== 'undefined') module.exports = Session;
