/**
 * @OnlyCurrentDoc
 * ↑ limits the permission to THIS spreadsheet only (not all of your Google Sheets).
 *
 * Animal Peekaboo + Piano Challenge — shared score sheet (Google Apps Script web app)
 *
 * v2 (2026-11-23): added the "game" column so each game has its own ranking.
 *   Requests without "game" are treated as 'peekaboo' (old Peekaboo pages keep working unchanged).
 *   Old rows with an empty game cell also count as 'peekaboo'.
 *   After pasting this version: Deploy → Manage deployments → ✏ Edit → Version: New version → Deploy
 *   (the /exec URL stays the same, so no device needs new settings).
 *
 * v3 (2026-11-25): Instagram winners.
 *   - 2 new columns at the end of "plays": insta, insta_ok (filled later by action "insta").
 *   - POST action "winners" (key needed): today's #1 per game × level, with the Instagram ID
 *     ONLY of players who agreed. The public GET ranking never returns Instagram IDs.
 *   - POST action "posted" (key needed): staff mark a card as posted → "posts" sheet.
 *   Deploy the same way as v2 (Edit → New version), the URL stays the same.
 *
 * v4 (2026-11-25): played time + nickname check.
 *   - The game sends the time it was PLAYED ("ts"). ts_utc / ts_local / date now come from that time,
 *     so a score sent later (after the internet came back) still counts for the day it was played.
 *     An impossible time (more than 10 min in the future, or older than MAX_AGE_DAYS) is NOT used:
 *     the time the sheet received it is used instead, and the log says "bad device time".
 *   - New last column "received_utc" = when the sheet got the row.
 *   - GET action "nick" (game, nickname): is this nickname already used today in this game? (yes/no only)
 *   - POST action "unconsent" (key needed, staff page): a guest asked "do not post me" →
 *     clears insta / insta_ok on EVERY row with that Instagram ID, and replaces the ID in "posts" with "(removed)".
 *     The log keeps who / when / how many rows — never the ID itself.
 *   Deploy the same way (Edit → New version), the URL stays the same.
 *
 * v4.1 (2026-11-25): Instagram consent is per PLAYER per day (not per row).
 *   Before: only the row with the player's best score was checked, so an OK given on another play
 *   (e.g. same score twice, or a higher score earlier without OK) was missed on winners.html.
 *   Now: if the player said OK on ANY play today in that game, the card uses it (the newest OK wins).
 *   "unconsent" also finds that ID when the best row itself has none.
 *
 * v5 (2027-01): company version — no personal data (see SPEC_unified_mode.md).
 *   The games no longer send one row per play with a nickname. They send DAILY TOTALS only:
 *   - POST action "summary" (key needed): rows of §4 (date, device_id, site_code, game, level, song, time_band,
 *     plays, clears, avg_score, max_score, avg_accuracy, app_version, sent_at) → "summary" sheet.
 *     Same date + device_id + site_code + game + level + song + time_band again → the row is OVERWRITTEN
 *     (a re-send never doubles the numbers). Unknown values are refused with an error.
 *   - POST action "sites" (key needed): the active places from the "sites" sheet (for the Staff settings drop-down).
 *   - POST action "site_request" (key needed): "Not in the list" → a new row in "sites" with status needs_review.
 *   - POST action "pin" (key needed): checks the Staff PIN. The PIN is a separate Script property (STAFF_PIN),
 *     never the same as KEY. 5 wrong tries → that device waits 10 minutes.
 *   Old actions (add / insta / winners / posted / unconsent / nick / ranking) stay, but the company pages do not call them.
 *   Setup for v5: Script properties → add STAFF_PIN (4–8 digits, different from KEY) → run "setup" once
 *   (creates "summary" and "sites") → fill "sites" → Deploy → Manage deployments → Edit → New version.
 *
 * Setup (once):
 *   1. Create a new Google Sheet → Extensions → Apps Script → paste this file.
 *   2. Project Settings → Script properties → add  KEY = <any secret word, e.g. 8+ letters>.
 *      The game sends this key with every score. It is entered on each iPad's settings screen,
 *      never written in the game code (the GitHub repo is public).
 *   3. Run "setup" once (▶ button) and allow the permissions → creates the sheets.
 *   4. Deploy → New deployment → Web app
 *        Execute as: Me   /   Who has access: Anyone
 *      Copy the Web app URL (…/exec) and paste it into the game's settings.
 *   5. (Optional) Triggers → add "cleanup", time-driven, once a day → deletes rows older than KEEP_DAYS.
 *
 * Sheets:
 *   plays : 1 row = 1 play (this is the history)
 *   log   : operation log (who sent what, result, ms) — separate from plays on purpose
 *   posts : 1 row = 1 Instagram post made by staff (used for "NEW" and to avoid double posts)
 */

const KEEP_DAYS = 365;
const LEVELS = ['beginner', 'intermediate', 'advanced'];
const GAMES = ['peekaboo', 'piano'];
const MAX_SCORE = 20000;   // anything above this is treated as a broken/fake request
const MAX_AGE_DAYS = 7;    // a score waiting offline longer than this is dated by the time it arrives
const FUTURE_MS = 10 * 60 * 1000;   // device clocks can be a few minutes off; more than 10 min ahead = wrong clock
// "game" is the LAST column on purpose: existing sheets keep their columns, the header cell is added on the fly
const PLAY_HEAD = ['id', 'ts_utc', 'ts_local', 'date', 'device', 'nickname', 'level', 'variant',
                   'score', 'rank_letter', 'cleared', 'max_combo', 'accuracy', 'input', 'user_agent', 'is_test', 'game',
                   'insta', 'insta_ok', 'received_utc'];
const game_ = g => (GAMES.indexOf(g) >= 0 ? g : 'peekaboo');
const LOG_HEAD = ['ts_utc', 'ts_local', 'action', 'device', 'target', 'result', 'detail', 'ms'];
const POST_HEAD = ['ts_utc', 'ts_local', 'date', 'game', 'level', 'nickname', 'score', 'insta', 'play_id', 'staff'];
// v5: daily totals (no personal data) and the list of places
const SUM_HEAD = ['date', 'device_id', 'site_code', 'game', 'level', 'song', 'time_band', 'plays', 'clears', 'avg_score', 'max_score',
                  'avg_accuracy', 'app_version', 'sent_at', 'received_utc'];
const SUM_KEY = ['date', 'device_id', 'site_code', 'game', 'level', 'song', 'time_band'];
const SITE_HEAD = ['site_code', 'site_type', 'site_name', 'city', 'state', 'area', 'active', 'status'];
const SITE_TYPES = ['school', 'dealer', 'event'];
const SUMMARY_MAX_DAYS = 31;   // a device offline longer than this cannot send that day any more
const PIN_MAX_TRIES = 5, PIN_LOCK_SEC = 600;

function setup() {
  sheet_('plays', PLAY_HEAD);
  sheet_('log', LOG_HEAD);
  sheet_('posts', POST_HEAD);
  sheet_('summary', SUM_HEAD).getRange('A:A').setNumberFormat('@');   // keep "2027-01-15" as text
  sheet_('sites', SITE_HEAD);
}

/* ---------- GET: ping / ranking ---------- */
function doGet(e) {
  const t0 = Date.now(), p = (e && e.parameter) || {};
  try {
    // "games" tells new pages that this server understands the game column (v2)
    if (p.action === 'ping') return json_({ ok: true, time: new Date().toISOString(), version: 5, build: '5.0', games: GAMES, actions: ['summary', 'sites', 'site_request', 'pin'] });
    // nickname check: answers only yes/no (no scores, no devices)
    if (p.action === 'nick') {
      const n = clean_(p.nickname, 10).toLowerCase(), game = game_(p.game), date = today_(), c = name => PLAY_HEAD.indexOf(name);
      const exists = !!n && playRows_().some(r => cell_(r[c('date')], 'yyyy-MM-dd') === date && r[c('is_test')] !== true &&
        game_(String(r[c('game')] || '')) === game && String(r[c('nickname')]).toLowerCase() === n);
      return json_({ ok: true, exists });
    }
    if (p.action === 'ranking') {
      const level = LEVELS.indexOf(p.level) >= 0 ? p.level : 'beginner', game = game_(p.game);
      const r = ranking_(game, level, p.date || today_(), p.test === '1');
      return json_({ ok: true, game, level, date: p.date || today_(), total: r.length, top: r.slice(0, Number(p.limit) || 10) });
    }
    return json_({ ok: false, error: 'unknown action' });
  } catch (err) {
    log_('ranking', p.device, p.level, 'failed', String(err), Date.now() - t0);
    return json_({ ok: false, error: 'server error' });
  }
}

/* ---------- POST: add a play ----------
 * The game sends Content-Type text/plain (a "simple" request) so the browser does not send a
 * CORS preflight, which Apps Script cannot answer. The body is still JSON.
 */
function doPost(e) {
  const t0 = Date.now();
  let d = {};
  try { d = JSON.parse(e.postData.contents || '{}'); } catch (err) { return json_({ ok: false, error: 'bad json' }); }

  const key = PropertiesService.getScriptProperties().getProperty('KEY');
  if (!key || d.key !== key) {
    log_(d.action || 'add', d.device_id || d.device, '', 'failed', 'wrong key', Date.now() - t0);
    return json_({ ok: false, error: 'wrong key' });
  }
  // staff / follow-up actions (all need the key, checked above)
  try {
    if (d.action === 'insta') return setInsta_(d, t0);
    if (d.action === 'winners') { const w = winners_(); log_('winners', d.device, 'staff', 'success', '', Date.now() - t0); return json_(w); }
    if (d.action === 'posted') return posted_(d, t0);
    if (d.action === 'unconsent') return unconsent_(d, t0);
    // v5 (company version)
    if (d.action === 'summary') return summary_(d, t0);
    if (d.action === 'sites') return sites_(d, t0);
    if (d.action === 'site_request') return siteRequest_(d, t0);
    if (d.action === 'pin') return pin_(d, t0);
  } catch (err) {
    log_(d.action, d.device_id || d.device, '', 'failed', String(err), Date.now() - t0);
    return json_({ ok: false, error: 'server error' });
  }
  const bad = validate_(d);
  if (bad) {
    log_('add', d.device, d.nickname, 'failed', bad, Date.now() - t0);
    return json_({ ok: false, error: bad });
  }

  const played = playedAt_(d.ts);             // the time the game was played (checked)
  const lock = LockService.getScriptLock();   // two iPads may send at the same moment
  lock.waitLock(10000);
  try {
    const sh = sheet_('plays', PLAY_HEAD);
    if (d.id && idExists_(sh, d.id)) {        // resent after a network drop → do not double count
      log_('add', d.device, d.nickname, 'duplicate', d.id, Date.now() - t0);
    } else {
      const now = new Date(), at = played.at;
      if (!played.ok) log_('add', d.device, d.nickname, 'warning', 'bad device time: ' + clean_(d.ts, 40) + ' → used received time', 0);
      sh.appendRow([d.id || Utilities.getUuid(), at.toISOString(), local_(at), day_(at), clean_(d.device, 20),
        clean_(d.nickname, 10), d.level, clean_(d.variant || '', 10), Math.round(d.score), clean_(d.rankLetter || '', 2),
        Number(d.cleared) || 0, Number(d.maxCombo) || 0, Number(d.accuracy) || 0, clean_(d.input || '', 12),
        clean_(d.userAgent || '', 120), d.isTest ? true : false, game_(d.game), '', '', now.toISOString()]);
      log_('add', d.device, d.nickname + ' / ' + game_(d.game) + ' / ' + d.level, 'success', 'score ' + d.score, Date.now() - t0);
    }
  } finally { lock.releaseLock(); }

  // "You are #N" is for the day the game was played
  const r = ranking_(game_(d.game), d.level, day_(played.at), !!d.isTest);
  const me = r.findIndex(x => x.nickname === clean_(d.nickname, 10));
  return json_({ ok: true, game: game_(d.game), rank: me + 1, total: r.length, best: me >= 0 ? r[me].score : d.score, top: r.slice(0, 10) });
}

/* ---------- ranking: best score per nickname, per game, per level, per day ---------- */
// Public: only nickname / score / device / time. Never add Instagram fields here (anyone can call GET).
function ranking_(game, level, date, includeTest) {
  return bestRows_(playRows_(), game, level, date, includeTest)
    .map(b => ({ nickname: b.nickname, score: b.score, device: b.device, time: b.time }));
}
function playRows_() {
  const sh = sheet_('plays', PLAY_HEAD);
  return sh.getLastRow() > 1 ? sh.getRange(2, 1, sh.getLastRow() - 1, PLAY_HEAD.length).getValues() : [];
}
// best row per nickname (internal: also keeps the row's id and the player's Instagram consent)
// Consent = per player for the day in this game: an OK given on ANY of their plays counts (rows are in send order → newest OK wins).
function bestRows_(rows, game, level, date, includeTest) {
  const c = name => PLAY_HEAD.indexOf(name);
  const best = {}, okId = {};
  rows.forEach(r => {
    if (cell_(r[c('date')], 'yyyy-MM-dd') !== date || game_(String(r[c('game')] || '')) !== game) return;   // empty game (old rows) → peekaboo
    if (!includeTest && r[c('is_test')] === true) return;
    const n = String(r[c('nickname')]);
    if (r[c('insta_ok')] === true && String(r[c('insta')] || '')) okId[n.toLowerCase()] = String(r[c('insta')]);   // any level counts
    if (r[c('level')] !== level) return;
    const s = Number(r[c('score')]);
    if (!best[n] || s > best[n].score) best[n] = { nickname: n, score: s, device: r[c('device')],
      time: cell_(r[c('ts_local')], 'yyyy-MM-dd HH:mm:ss').slice(11, 16), id: String(r[c('id')]),
      variant: String(r[c('variant')] || ''), accuracy: Number(r[c('accuracy')]) || 0 };
  });
  return Object.values(best).map(b => Object.assign(b, { insta: okId[b.nickname.toLowerCase()] || '' })).sort((a, b) => b.score - a.score);
}

/* ---------- Instagram (v3) ---------- */
// The player agreed on the result screen → store the ID on THAT play row. No agreement → store nothing.
function setInsta_(d, t0) {
  const insta = String(d.insta || '').replace(/^@+/, '').trim();
  if (!d.id) return json_({ ok: false, error: 'id missing' });
  if (d.agree !== true || d.adult !== true) return json_({ ok: false, error: 'no consent' });
  if (!/^[A-Za-z0-9._]{1,30}$/.test(insta)) return json_({ ok: false, error: 'bad instagram id' });
  const sh = sheet_('plays', PLAY_HEAD);
  const cell = sh.getLastRow() > 1 ? sh.getRange(2, 1, sh.getLastRow() - 1, 1).createTextFinder(d.id).matchEntireCell(true).findNext() : null;
  if (!cell) { log_('insta', d.device, d.id, 'failed', 'play not found', Date.now() - t0); return json_({ ok: false, error: 'play not found' }); }
  sh.getRange(cell.getRow(), PLAY_HEAD.indexOf('insta') + 1, 1, 2).setValues([[insta, true]]);
  log_('insta', d.device, d.id, 'success', 'consent saved', Date.now() - t0);   // the ID itself is not logged
  return json_({ ok: true });
}
// Today's #1 per game × level. "pick" = best player who agreed (may differ from #1).
function winners_() {
  const rows = playRows_(), date = today_(), last = lastPosts_(date), out = [];
  GAMES.forEach(game => LEVELS.forEach(level => {
    const list = bestRows_(rows, game, level, date, false);
    const pick = list.find(b => b.insta) || null, lp = last[game + '|' + level] || null;
    out.push({ game, level, players: list.length,
      top: list[0] ? { nickname: list[0].nickname, score: list[0].score, agreed: !!list[0].insta } : null,
      pick: pick ? { nickname: pick.nickname, score: pick.score, insta: pick.insta, id: pick.id, variant: pick.variant,
                     accuracy: pick.accuracy, time: pick.time, rank: list.indexOf(pick) + 1 } : null,
      lastPosted: lp, isNew: !!pick && (!lp || lp.play_id !== pick.id) });
  }));
  return { ok: true, date, now: local_(new Date()).slice(11, 16), winners: out };
}
function lastPosts_(date) {
  const sh = sheet_('posts', POST_HEAD), m = {};
  if (sh.getLastRow() < 2) return m;
  sh.getRange(2, 1, sh.getLastRow() - 1, POST_HEAD.length).getValues().forEach(r => {
    if (cell_(r[2], 'yyyy-MM-dd') !== date) return;
    m[r[3] + '|' + r[4]] = { time: cell_(r[1], 'yyyy-MM-dd HH:mm:ss').slice(11, 16), nickname: String(r[5]), score: Number(r[6]), play_id: String(r[8]) };
  });
  return m;
}
function posted_(d, t0) {
  if (GAMES.indexOf(d.game) < 0 || LEVELS.indexOf(d.level) < 0 || !d.playId) return json_({ ok: false, error: 'bad request' });
  const n = new Date();
  sheet_('posts', POST_HEAD).appendRow([n.toISOString(), local_(n), today_(), d.game, d.level, clean_(d.nickname, 10),
    Number(d.score) || 0, clean_(d.insta, 30), clean_(d.playId, 60), clean_(d.staff || '', 20)]);
  log_('posted', d.device, d.game + ' / ' + d.level + ' / ' + clean_(d.nickname, 10), 'success', 'by ' + clean_(d.staff || '-', 20), Date.now() - t0);
  return json_({ ok: true });
}

// Guest withdrew consent: remove the Instagram ID everywhere (all days, all games), so the card never comes back.
function unconsent_(d, t0) {
  const sh = sheet_('plays', PLAY_HEAD), ci = PLAY_HEAD.indexOf('insta'), cid = PLAY_HEAD.indexOf('id');
  if (sh.getLastRow() < 2 || !d.playId) return json_({ ok: false, error: 'bad request' });
  const lock = LockService.getScriptLock(); lock.waitLock(10000);
  let rows = 0, posts = 0;
  try {
    const vals = sh.getRange(2, 1, sh.getLastRow() - 1, PLAY_HEAD.length).getValues();
    const hit = vals.find(r => String(r[cid]) === String(d.playId));
    if (!hit) { log_('unconsent', d.device, d.playId, 'failed', 'play not found', Date.now() - t0); return json_({ ok: false, error: 'play not found' }); }
    // the best row may have no ID (the OK was given on another play) → use the newest OK of the same player, same day, same game
    let insta = String(hit[ci] || '').toLowerCase();
    if (!insta) {
      const c = name => PLAY_HEAD.indexOf(name), nick = String(hit[c('nickname')]).toLowerCase(), day = cell_(hit[c('date')], 'yyyy-MM-dd'), g = game_(String(hit[c('game')] || ''));
      vals.forEach(r => { if (r[ci + 1] === true && String(r[ci] || '') && String(r[c('nickname')]).toLowerCase() === nick &&
        cell_(r[c('date')], 'yyyy-MM-dd') === day && game_(String(r[c('game')] || '')) === g) insta = String(r[ci]).toLowerCase(); });
    }
    vals.forEach((r, i) => {
      const same = String(r[cid]) === String(d.playId) || (insta && String(r[ci] || '').toLowerCase() === insta);
      if (same && (r[ci] !== '' || r[ci + 1] === true)) { sh.getRange(i + 2, ci + 1, 1, 2).setValues([['', false]]); rows++; }
    });
    const ps = sheet_('posts', POST_HEAD), pi = POST_HEAD.indexOf('insta');
    if (insta && ps.getLastRow() > 1) {
      const pv = ps.getRange(2, pi + 1, ps.getLastRow() - 1, 1).getValues();
      pv.forEach((r, i) => { if (String(r[0]).toLowerCase() === insta) { ps.getRange(i + 2, pi + 1).setValue('(removed)'); posts++; } });
    }
  } finally { lock.releaseLock(); }
  log_('unconsent', d.device, clean_(d.game, 10) + ' / ' + clean_(d.level, 12) + ' / ' + clean_(d.nickname, 10), 'success',
       `rows ${rows}, posts ${posts}, by ${clean_(d.staff || '-', 20)}`, Date.now() - t0);   // the Instagram ID itself is not logged
  return json_({ ok: true, rows, posts });
}

/* ---------- v5: daily totals ---------- */
function summary_(d, t0) {
  const dev = clean_(d.device_id, 12), rows = Array.isArray(d.rows) ? d.rows : [];
  if (!rows.length || rows.length > 500) return json_({ ok: false, error: rows.length ? 'too many rows' : 'no rows' });
  const codes = {};
  siteRows_().forEach(r => { codes[String(r[0])] = true; });   // needs_review places count too (their totals are kept)
  const rejected = [];
  rows.forEach((r, i) => { const e = checkSummary_(r, codes, dev); if (e) rejected.push({ i, error: e }); });
  if (rejected.length) {   // nothing is saved → the device keeps its data and can try again
    log_('summary', dev, '', 'failed', rejected.length + ' bad rows, first: ' + rejected[0].error, Date.now() - t0);
    return json_({ ok: false, error: 'bad rows: ' + rejected[0].error, rejected: rejected.slice(0, 20) });
  }
  const lock = LockService.getScriptLock(); lock.waitLock(10000);
  let added = 0, updated = 0;
  try {
    const sh = sheet_('summary', SUM_HEAD), now = new Date().toISOString(), at = {};
    if (sh.getLastRow() < 2) sh.getRange('A:A').setNumberFormat('@');
    if (sh.getLastRow() > 1) sh.getRange(2, 1, sh.getLastRow() - 1, SUM_KEY.length).getValues()
      .forEach((v, i) => { at[[cell_(v[0], 'yyyy-MM-dd')].concat(v.slice(1).map(String)).join('|')] = i + 2; });
    const fresh = [];
    rows.forEach(r => {
      const k = SUM_KEY.map(c => String(r[c] == null ? '' : r[c])).join('|');
      const vals = [String(r.date), String(r.device_id), String(r.site_code), r.game, r.level, String(r.song || ''), String(r.time_band),
        Number(r.plays), Number(r.clears), Math.round(Number(r.avg_score)), Math.round(Number(r.max_score)),
        r.avg_accuracy === '' || r.avg_accuracy == null ? '' : Number(r.avg_accuracy), clean_(r.app_version, 20),
        playedAt_(r.sent_at).ok ? new Date(r.sent_at).toISOString() : now, now];
      if (at[k]) { sh.getRange(at[k], 1, 1, SUM_HEAD.length).setValues([vals]); updated++; }
      else { at[k] = -1; fresh.push(vals); added++; }
    });
    if (fresh.length) sh.getRange(sh.getLastRow() + 1, 1, fresh.length, SUM_HEAD.length).setValues(fresh);
  } finally { lock.releaseLock(); }
  log_('summary', dev, String(rows[0].site_code), 'success', `${rows.length} rows (${added} new, ${updated} overwritten)`, Date.now() - t0);
  return json_({ ok: true, saved: rows.length, added, updated });
}
// fixed values only — anything else is refused (the sheet must stay clean for Power Query / Power BI)
function checkSummary_(r, codes, dev) {
  if (!r || typeof r !== 'object') return 'not a row';
  if (!/^\d{4}-\d{2}-\d{2}$/.test(String(r.date))) return 'bad date';
  const day = new Date(r.date + 'T12:00:00'), now = Date.now();
  if (!isFinite(day.getTime()) || day.getTime() > now + 2 * 864e5 || day.getTime() < now - SUMMARY_MAX_DAYS * 864e5) return 'date out of range';
  if (!/^d-[0-9a-f]{6}$/.test(String(r.device_id)) || String(r.device_id) !== dev) return 'bad device_id';
  if (!codes[String(r.site_code)]) return 'unknown site_code';
  if (GAMES.indexOf(r.game) < 0) return 'unknown game';
  if (LEVELS.indexOf(r.level) < 0) return 'unknown level';
  if (!/^[a-z0-9_-]{0,20}$/i.test(String(r.song || '')) || (r.game === 'peekaboo' && r.song)) return 'bad song';
  const b = /^(\d{2})-(\d{2})$/.exec(String(r.time_band));
  if (!b || +b[1] >= +b[2] || +b[2] > 24) return 'bad time_band';
  const n = x => Number(x), isInt = x => Number.isInteger(n(x));
  if (!isInt(r.plays) || n(r.plays) < 1 || n(r.plays) > 10000) return 'bad plays';
  if (!isInt(r.clears) || n(r.clears) < 0 || n(r.clears) > n(r.plays)) return 'bad clears';
  if (!isFinite(n(r.avg_score)) || n(r.avg_score) < 0 || n(r.avg_score) > MAX_SCORE) return 'bad avg_score';
  if (!isFinite(n(r.max_score)) || n(r.max_score) < n(r.avg_score) || n(r.max_score) > MAX_SCORE) return 'bad max_score';
  if (r.avg_accuracy !== '' && r.avg_accuracy != null && !(n(r.avg_accuracy) >= 0 && n(r.avg_accuracy) <= 1)) return 'bad avg_accuracy';
  if (!/^[\w.\-]{1,20}$/.test(String(r.app_version || ''))) return 'bad app_version';
  return '';
}
function siteRows_() {
  const sh = sheet_('sites', SITE_HEAD);
  return sh.getLastRow() > 1 ? sh.getRange(2, 1, sh.getLastRow() - 1, SITE_HEAD.length).getValues().filter(r => String(r[0]).trim()) : [];
}
// active places only (active = TRUE) → Staff settings drop-down
function sites_(d, t0) {
  const c = name => SITE_HEAD.indexOf(name);
  const list = siteRows_().filter(r => r[c('active')] === true || String(r[c('active')]).toUpperCase() === 'TRUE')
    .map(r => ({ site_code: String(r[c('site_code')]).trim(), site_type: String(r[c('site_type')]).trim().toLowerCase(),
      site_name: String(r[c('site_name')]).trim(), city: String(r[c('city')]).trim(), state: String(r[c('state')]).trim() }))
    .filter(s => SITE_TYPES.indexOf(s.site_type) >= 0 && s.site_name);
  log_('sites', d.device_id, '', 'success', list.length + ' sites', Date.now() - t0);
  return json_({ ok: true, sites: list });
}
// "Not in the list": a temporary row (not active, needs_review) — someone at CASIO checks it and makes it a real row
function siteRequest_(d, t0) {
  const type = String(d.site_type || ''), name = clean_(d.site_name, 80);
  if (SITE_TYPES.indexOf(type) < 0 || name.length < 3) return json_({ ok: false, error: 'bad request' });
  const code = 'NEW-' + Utilities.getUuid().replace(/-/g, '').slice(0, 6).toUpperCase();
  sheet_('sites', SITE_HEAD).appendRow([code, type, name, '', '', '', false, 'needs_review']);
  log_('site_request', d.device_id, code, 'success', type + ' / ' + name, Date.now() - t0);
  return json_({ ok: true, site: { site_code: code, site_type: type, site_name: name, city: '', state: '' } });
}
// Staff PIN — separate from KEY (D9). Wrong tries are counted per device.
function pin_(d, t0) {
  const props = PropertiesService.getScriptProperties(), pin = props.getProperty('STAFF_PIN'), dev = clean_(d.device_id, 12);
  if (!pin) { log_('pin', dev, 'settings', 'failed', 'STAFF_PIN not set', Date.now() - t0); return json_({ ok: false, error: 'pin not set' }); }
  if (pin === props.getProperty('KEY')) { log_('pin', dev, 'settings', 'failed', 'STAFF_PIN = KEY', Date.now() - t0); return json_({ ok: false, error: 'pin same as key' }); }
  const cache = CacheService.getScriptCache(), ck = 'pinfail_' + dev, fails = Number(cache.get(ck)) || 0;
  if (fails >= PIN_MAX_TRIES) { log_('pin', dev, 'settings', 'failed', 'locked (too many tries)', Date.now() - t0); return json_({ ok: false, error: 'too many tries' }); }
  if (String(d.pin || '') !== pin) {
    cache.put(ck, String(fails + 1), PIN_LOCK_SEC);
    log_('pin', dev, 'settings', 'failed', 'wrong pin (' + (fails + 1) + ')', Date.now() - t0);   // the PIN itself is never logged
    return json_({ ok: false, error: 'wrong pin' });
  }
  cache.remove(ck);
  log_('pin', dev, 'settings', 'success', '', Date.now() - t0);
  return json_({ ok: true });
}

/* ---------- retention ---------- */
function cleanup() {
  const sh = sheet_('plays', PLAY_HEAD), limit = Date.now() - KEEP_DAYS * 864e5;
  for (let i = sh.getLastRow(); i >= 2; i--) {
    if (new Date(sh.getRange(i, 2).getValue()).getTime() < limit) sh.deleteRow(i);
  }
  log_('cleanup', 'server', 'plays', 'success', 'older than ' + KEEP_DAYS + ' days', 0);
}

/* ---------- helpers ---------- */
function validate_(d) {
  const nick = clean_(d.nickname, 10);
  if (!nick) return 'nickname missing';
  if (LEVELS.indexOf(d.level) < 0) return 'unknown level';
  if (d.game && GAMES.indexOf(d.game) < 0) return 'unknown game';
  const s = Number(d.score);
  if (!isFinite(s) || s < 0 || s > MAX_SCORE) return 'score out of range';
  return '';
}
// strip characters that would turn a cell into a formula, trim to length
function clean_(v, max) { return String(v == null ? '' : v).replace(/^[=+\-@]+/, '').replace(/[\r\n\t]/g, ' ').trim().slice(0, max); }
function idExists_(sh, id) { return sh.getLastRow() > 1 && sh.getRange(2, 1, sh.getLastRow() - 1, 1).createTextFinder(id).matchEntireCell(true).findNext() !== null; }
function today_() { return day_(new Date()); }
function day_(d) { return Utilities.formatDate(d, Session.getScriptTimeZone(), 'yyyy-MM-dd'); }
// time sent by the game → used only when it is possible (not in the future, not too old)
function playedAt_(ts) {
  const now = new Date(), t = ts ? new Date(ts) : null;
  if (t && isFinite(t.getTime()) && t.getTime() <= now.getTime() + FUTURE_MS && t.getTime() >= now.getTime() - MAX_AGE_DAYS * 864e5) return { at: t, ok: true };
  return { at: now, ok: false };
}
function local_(d) { return Utilities.formatDate(d, Session.getScriptTimeZone(), 'yyyy-MM-dd HH:mm:ss'); }
// Sheets may turn "2026-11-19" text into a Date cell → normalise both forms back to text
function cell_(v, fmt) { return v instanceof Date ? Utilities.formatDate(v, Session.getScriptTimeZone(), fmt) : String(v); }
function json_(o) { return ContentService.createTextOutput(JSON.stringify(o)).setMimeType(ContentService.MimeType.JSON); }
function sheet_(name, head) {
  const ss = SpreadsheetApp.getActiveSpreadsheet();
  let sh = ss.getSheetByName(name);
  if (!sh) { sh = ss.insertSheet(name); sh.appendRow(head); sh.setFrozenRows(1); sh.getRange('D:D').setNumberFormat('@'); }
  // a sheet made by an older version has fewer header cells → add the new ones (e.g. "game")
  else if (sh.getLastColumn() < head.length) sh.getRange(1, sh.getLastColumn() + 1, 1, head.length - sh.getLastColumn()).setValues([head.slice(sh.getLastColumn())]);
  return sh;
}
// logging must never break the real request
function log_(action, device, target, result, detail, ms) {
  try { const n = new Date(); sheet_('log', LOG_HEAD).appendRow([n.toISOString(), local_(n), action, clean_(device, 20), clean_(target, 40), result, clean_(detail, 120), ms]); } catch (e) {}
}
