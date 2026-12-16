/* casio-data.js — shared by Game Zone (index.html), Animal Peekaboo and Piano Challenge.
   Why one file: the device ID, the site, the play records, the ranking and the daily summary must
   work the SAME way on all three pages; three copies would drift apart.

   What is kept on this device (localStorage):
     casio.device_id  'd-7f3a9c' (made once, automatically)
     casio.site       { site_code, site_type, site_name, state }  — set in ⚙ Staff settings
     casio.plays      1 row per play: game, level, song, score, clear, accuracy, date, time band ('00-24' = whole day),
                      site_code, display name ("🐼 Panda 03"), sent flag. No nickname, no exact time.
   What is sent to CASIO: only daily totals (summaryRows) — never the display name or the time of a play.
   Needs config.js first. */
(function () {
  const CFG = window.APP_CONFIG || {}, F = CFG.features || {};
  const store = {
    get(k, d) { try { const v = JSON.parse(localStorage.getItem(k)); return v == null ? d : v; } catch (e) { return d; } },
    set(k, v) { try { localStorage.setItem(k, JSON.stringify(v)); return true; } catch (e) { return false; } }
  };
  const K = { conn: 'peekaboo.settings', dev: 'casio.device_id', site: 'casio.site', plays: 'casio.plays', sites: 'casio.sites_cache' };
  const pad = n => String(n).padStart(2, '0');
  const dayOf = (d = new Date()) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
  const rand = n => Math.floor(Math.random() * n);
  const KEEP_UNSENT_DAYS = 31;   // the server does not accept older days, so older unsent plays are dropped

  /* ---------- device / connection / site ---------- */
  function deviceId() {
    let id = store.get(K.dev, '');
    if (!/^d-[0-9a-f]{6}$/.test(id)) {
      const hex = crypto.randomUUID ? crypto.randomUUID() : Array.from(crypto.getRandomValues(new Uint8Array(3)), b => pad(b.toString(16))).join('');
      id = 'd-' + hex.slice(0, 6); store.set(K.dev, id);
    }
    return id;
  }
  // URL / key: entered once per device in Staff settings (never in the code — the repo is public)
  const conn = () => { const c = store.get(K.conn, {}) || {}; return { url: String(c.url || CFG.api && CFG.api.url || ''), key: String(c.key || CFG.api && CFG.api.key || '') }; };
  const setConn = (url, key) => store.set(K.conn, Object.assign({}, store.get(K.conn, {}), { url, key }));
  const site = () => { const s = store.get(K.site, null); return s && s.site_code ? s : null; };
  const siteCode = () => (site() || {}).site_code || '';
  const setSite = s => store.set(K.site, s);

  /* ---------- time band (local time of the device) ---------- */
  function timeBand(d = new Date()) {
    // fallback is the whole day, so a missing setting never sends the time of day
    const n = Math.max(1, Number(CFG.timeBandHours) || 24), s = Math.floor(d.getHours() / n) * n;
    return `${pad(s)}-${pad(Math.min(24, s + n))}`;
  }

  /* ---------- display names: animal + 2-digit number, unique per day on this device ---------- */
  const ANIMALS = [['Lion', '🦁'], ['Cat', '🐱'], ['Rabbit', '🐰'], ['Squirrel', '🐿️'], ['Elephant', '🐘'], ['Fox', '🦊'],
                   ['Panda', '🐼'], ['Giraffe', '🦒'], ['Koala', '🐨'], ['Alligator', '🐊'], ['Flamingo', '🦩'], ['Bird', '🐦']];
  function newName(date, all) {
    const used = new Set(all.filter(p => p.date === date).map(p => p.name));
    for (let i = 0; i < 500; i++) { const a = ANIMALS[rand(ANIMALS.length)], n = `${a[1]} ${a[0]} ${pad(1 + rand(99))}`; if (!used.has(n)) return n; }
    return `🎵 Player ${all.length + 1}`;   // 1,188 names are used up — practically never
  }

  /* ---------- name badge on the result screen ----------
     "🦊 Fox 32" alone looked like a random label, so the result shows it as the player's name for today:
     a big animal + "YOUR NAME TODAY" + the name (same look in both games). */
  const escH = s => String(s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  function nameParts(n) { const m = /^(\S+)\s+(.+)$/.exec(String(n || '')); return m ? { emoji: m[1], label: m[2] } : { emoji: '🎵', label: String(n || '') }; }
  let badgeCss = false;
  // img = the game's own animal picture (same art as the game); without it the emoji is shown
  function nameBadge(n, sub, img) {
    if (!badgeCss) {
      badgeCss = true;
      const st = document.createElement('style');
      st.textContent = `.cd-name { display: inline-flex; align-items: center; gap: 12px; margin: 8px auto 2px; padding: 7px 20px 7px 8px; border-radius: 999px;
          background: #FFF6DC; border: 2px solid #FFD66B; color: #15151C; max-width: 100%; }
        .cd-name .cd-emo img { width: 80%; height: 80%; object-fit: contain; }
        .cd-name .cd-emo { flex: 0 0 auto; width: 58px; height: 58px; display: grid; place-items: center; font-size: 2.3rem; line-height: 1; background: #fff; border-radius: 50%; box-shadow: 0 2px 8px rgba(0,0,0,.08); }
        .cd-name .cd-txt { display: flex; flex-direction: column; text-align: left; line-height: 1.15; min-width: 0; }
        .cd-name small { font: 800 .66rem Inter, sans-serif; letter-spacing: .14em; color: #9A7414; }
        .cd-name b { font: 700 1.55rem Fredoka, Inter, sans-serif; white-space: nowrap; }
        .cd-name i { font: 500 .84rem Inter, sans-serif; font-style: normal; color: #6E6E7A; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
        @media (max-height: 500px) and (orientation: landscape) { .cd-name { margin: 2px auto 0; padding: 4px 14px 4px 5px; gap: 8px; }
          .cd-name .cd-emo { width: 40px; height: 40px; font-size: 1.6rem; } .cd-name b { font-size: 1.15rem; } .cd-name small { font-size: .58rem; } }`;
      document.head.appendChild(st);
    }
    const p = nameParts(n);
    return `<span class="cd-name"><span class="cd-emo">${img ? `<img src="${escH(img)}" alt="">` : escH(p.emoji)}</span><span class="cd-txt"><small>YOUR NAME TODAY</small><b>${escH(p.label)}</b>${sub ? `<i>🎵 ${escH(sub)}</i>` : ''}</span></span>`;
  }

  /* ---------- plays ---------- */
  const plays = () => store.get(K.plays, []);
  // r = { level, song, score, clear (bool), acc (0–1 or null) } → saved play + its place today
  function addPlay(game, r) {
    const now = new Date(), date = dayOf(now), limit = dayOf(new Date(Date.now() - KEEP_UNSENT_DAYS * 864e5));
    const all = plays().filter(p => p.date >= limit);
    const p = { id: crypto.randomUUID ? crypto.randomUUID() : Date.now() + '-' + rand(1e9), game, date, band: timeBand(now), site: siteCode(),
      level: r.level, song: r.song || '', score: Math.max(0, Math.round(Number(r.score) || 0)), clear: !!r.clear,
      acc: r.acc == null || !isFinite(r.acc) ? null : Math.max(0, Math.min(1, r.acc)), name: newName(date, all), sent: false, hidden: false };
    const ok = store.set(K.plays, all.concat(p));
    const list = ranking(game, r.level);
    return Object.assign({ saved: ok, rank: list.findIndex(x => x.id === p.id) + 1, total: list.length }, p);
  }
  // today's plays of this site, best first (same score → the earlier play stays above)
  function ranking(game, level, date = dayOf()) {
    const code = siteCode();
    return plays().filter(p => p.date === date && p.game === game && p.level === level && !p.hidden && p.site === code)
      .map((p, i) => [p, i]).sort((a, b) => b[0].score - a[0].score || a[1] - b[1]).map(x => x[0]);
  }
  const todayCount = game => plays().filter(p => p.date === dayOf() && p.game === game).length;
  const waiting = game => plays().filter(p => !p.sent && (!game || p.game === game)).length;
  // "Reset today's ranking": hides today's plays from the ranking only — they are still counted in the summary
  function resetRanking() {
    const t = dayOf(); let n = 0;
    store.set(K.plays, plays().map(p => { if (p.date === t && !p.hidden) { n++; return Object.assign({}, p, { hidden: true }); } return p; }));
    return n;
  }

  /* ---------- daily summary (§4 of the spec) ---------- */
  // ALL plays of the given days are counted (sent or not), so a re-send overwrites the row with the full total
  function summaryRows(dates) {
    const want = new Set(dates), g = {}, dev = deviceId();
    plays().filter(p => want.has(p.date) && p.site).forEach(p => {
      const k = [p.date, p.site, p.game, p.level, p.song, p.band].join('|');
      const s = g[k] || (g[k] = { date: p.date, device_id: dev, site_code: p.site, game: p.game, level: p.level, song: p.song, time_band: p.band,
        plays: 0, clears: 0, sum: 0, max_score: 0, accSum: 0, accN: 0 });
      s.plays++; if (p.clear) s.clears++; s.sum += p.score; s.max_score = Math.max(s.max_score, p.score);
      if (p.acc != null) { s.accSum += p.acc; s.accN++; }
    });
    return Object.values(g).map(s => ({ date: s.date, device_id: s.device_id, site_code: s.site_code, game: s.game, level: s.level, song: s.song,
      time_band: s.time_band, plays: s.plays, clears: s.clears, avg_score: Math.round(s.sum / s.plays), max_score: s.max_score,
      avg_accuracy: s.accN ? Math.round(s.accSum / s.accN * 100) / 100 : '', app_version: CFG.appVersion || '' }));
  }
  const allDates = () => [...new Set(plays().map(p => p.date))].sort();

  /* ---------- server ---------- */
  // no Content-Type header → text/plain → no CORS preflight (Apps Script cannot answer one)
  async function api(method, params, body, c = conn()) {
    if (!c.url) throw new Error('not connected');
    const ctl = new AbortController(), t = setTimeout(() => ctl.abort(), 12000);
    try {
      const url = c.url + (params ? '?' + new URLSearchParams(params) : '');
      const r = await fetch(url, method === 'POST' ? { method, body: JSON.stringify(Object.assign({ key: c.key, device_id: deviceId() }, body)), signal: ctl.signal } : { signal: ctl.signal });
      return await r.json();
    } finally { clearTimeout(t); }
  }
  let sending = null;
  // which: 'all' = every day with unsent plays (+ today) | 'old' = only days before today
  function send(which = 'all') {
    if (sending) return sending;
    sending = (async () => {
      const t = dayOf(), c = conn();
      if (F.send !== 'summary') return { ok: false, error: 'sending is off' };
      if (!c.url || !c.key) return { ok: false, error: 'not connected' };
      // Days the server would refuse ("date out of range") are dropped first. Why: one refused row makes the
      // whole send fail, so a device left unused for a month would otherwise never send again.
      // Stricter than the server by one day, so a small clock difference cannot block the send.
      const oldest = dayOf(new Date(Date.now() - (KEEP_UNSENT_DAYS - 1) * 864e5));
      if (plays().some(p => p.date < oldest)) store.set(K.plays, plays().filter(p => p.date >= oldest));
      let dates = [...new Set(plays().filter(p => !p.sent).map(p => p.date))];
      if (which === 'old') dates = dates.filter(d => d < t);
      else if (plays().some(p => p.date === t) && !dates.includes(t)) dates.push(t);
      const rows = summaryRows(dates);
      if (!rows.length) { cleanOld(); return { ok: true, rows: 0, plays: 0 }; }
      const sentAt = new Date().toISOString();
      const r = await api('POST', null, { action: 'summary', rows: rows.map(x => Object.assign({}, x, { sent_at: sentAt })) });
      if (!r.ok) return { ok: false, error: r.error || 'failed', rejected: r.rejected };
      const set = new Set(dates); let n = 0;
      store.set(K.plays, plays().map(p => { if (set.has(p.date) && !p.sent) { n++; return Object.assign({}, p, { sent: true }); } return p; }));
      cleanOld();
      return { ok: true, rows: rows.length, plays: n, updated: r.updated || 0 };
    })().catch(e => ({ ok: false, error: e.name === 'AbortError' ? 'timeout' : e.message })).finally(() => { sending = null; });
    return sending;
  }
  // details of days that are over and fully sent are not needed any more → removed from this device
  function cleanOld() { const t = dayOf(); store.set(K.plays, plays().filter(p => p.date >= t || !p.sent)); }
  // "forgot to send yesterday" → sent automatically the next time a page opens (or the internet comes back)
  async function autoSend(log) {
    cleanOld();
    if (F.send !== 'summary' || !conn().url || navigator.onLine === false) return null;
    if (!plays().some(p => !p.sent && p.date < dayOf())) return null;
    const t0 = performance.now(), r = await send('old');
    if (typeof log === 'function') log('auto_send_summary', 'summary', r.ok ? 'success' : 'failed', r.ok ? `${r.rows} rows, ${r.plays} plays` : r.error, Math.round(performance.now() - t0));
    return r;
  }
  const checkPin = pin => api('POST', null, { action: 'pin', pin });
  async function loadSites() {
    const r = await api('POST', null, { action: 'sites' });
    if (!r.ok) throw new Error(r.error || 'failed');
    store.set(K.sites, r.sites); return r.sites;
  }
  const cachedSites = () => store.get(K.sites, []);
  const requestSite = (site_type, site_name) => api('POST', null, { action: 'site_request', site_type, site_name });
  // company server (SPEC_server.md §10): the server adds api.url = '/api' to config.js. Google / Cloudflare keep it empty.
  const isServer = () => !!(CFG.api && CFG.api.url === '/api');
  // set-up QR from CASIO staff → this device gets its own token and its place (the code itself is never stored or logged)
  async function activate(code) {
    const r = await api('POST', null, { action: 'activate', code }, { url: '/api', key: '' });
    if (r.ok) {
      setConn('/api', r.token);
      setSite({ site_code: r.site.site_code, site_type: r.site.site_type, site_name: r.site.site_name, state: r.site.state || '', city: r.site.city || '', set_at: new Date().toISOString() });
    }
    return r;
  }

  /* ---------- no site → games stop here (one switch: features.unsetSite) ---------- */
  function guard(page) {
    if (site() || F.unsetSite === 'home') return false;
    const el = document.createElement('div');
    el.setAttribute('role', 'alertdialog');
    el.style.cssText = 'position:fixed;inset:0;z-index:9999;display:grid;place-items:center;padding:20px;background:#F6F6F9;font-family:Inter,system-ui,sans-serif;color:#15151C';
    el.innerHTML = `<div style="max-width:460px;width:100%;background:#fff;border-radius:24px;padding:28px 24px;text-align:center;box-shadow:0 10px 40px rgba(0,0,0,.08)">
      <div style="font-size:3rem">🔧</div>
      <h2 style="font-size:1.4rem;margin:8px 0 6px">This device is not set up yet.</h2>
      <p style="color:#55555F;font-size:1.05rem;line-height:1.5;margin:0 0 18px">Please ask CASIO staff.</p>
      <a href="index.html#games" style="display:inline-block;background:#15151C;color:#fff;text-decoration:none;font-weight:700;padding:13px 22px;border-radius:14px">← Game Zone</a></div>`;
    document.body.appendChild(el);
    return true;
  }

  window.CasioData = { F, CFG, store, today: dayOf, deviceId, conn, setConn, site, siteCode, setSite, timeBand, plays, addPlay, ranking,
    todayCount, waiting, resetRanking, nameParts, nameBadge, summaryRows, allDates, api, send, autoSend, checkPin, loadSites, cachedSites, requestSite, guard, isServer, activate };
})();
