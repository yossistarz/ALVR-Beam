const test = require('node:test');
const assert = require('node:assert/strict');
const Session = require('../session');

test('cancelled requests cannot grant trust; subsequent requests need approval', () => {
  const s = new Session();
  s.connect();
  s.end();
  s.approve();
  s.connect();
  assert.equal(s.phase, 'request');
  assert.equal(s.trusted, false);
});

test('a trusted device cannot start a stream from an unknown or offline host', () => {
  const s = new Session();
  s.connect();
  s.approve();
  s.end();
  s.connect('192.168.1.77');
  assert.equal(s.phase, 'missing');
  s.setOnline(false);
  s.connect();
  assert.equal(s.phase, 'missing');
  s.setOnline(true);
  s.connect();
  assert.equal(s.phase, 'starting');
});

test('stale startup completion after network or glasses loss cannot resume streaming', () => {
  const s = new Session();
  s.connect();
  s.approve();
  s.setOnline(false);
  s.finishStartup();
  assert.equal(s.phase, 'lost');
  s.setOnline(true);
  s.end();
  s.connect();
  s.setModel('');
  s.finishStartup();
  s.connect();
  assert.equal(s.active, false);
});

test('rotation stays available when position drops; only capable glasses recover 6DoF', () => {
  const s = new Session();
  s.connect();
  s.approve();
  s.finishStartup();
  s.position = false;
  assert.equal(s.tracking, '3DoF');
  s.position = true;
  assert.equal(s.tracking, '6DoF');
  s.setModel('Air 2 Pro');
  assert.equal(s.tracking, '3DoF');
  assert.equal(s.phase, 'live');
});
