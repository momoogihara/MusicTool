// Runs tests/fixtures/summary_cases.json through Code.gs v5 (gas/Code.gs) with a fake spreadsheet,
// to prove the C# SummaryValidator copies Code.gs: same input → same error.
//   node server/tests/check_codegs_parity.js
// Dates: Code.gs compares 12:00 of the day with "now", so the fixture avoids the exact edge days
// (those are tested only in C#, where the rule is whole India days — SPEC_server.md §4-3).
const fs = require('fs'), path = require('path');
const root = path.join(__dirname, '..', '..');
const src = fs.readFileSync(path.join(root, 'gas', 'Code.gs'), 'utf8');
const fx = JSON.parse(fs.readFileSync(path.join(__dirname, 'fixtures', 'summary_cases.json'), 'utf8'));

const sheets = {};
function mkSheet() {
  const data = [];
  return { data, getLastRow: () => data.length, getLastColumn: () => (data[0] ? data[0].length : 0), appendRow: r => data.push(r.slice()), setFrozenRows() {},
    getRange(a, c, nr, nc) {
      if (typeof a === 'string') return { setNumberFormat() {} };
      return { getValues: () => Array.from({ length: nr }, (_, i) => Array.from({ length: nc }, (_, j) => ((data[a - 1 + i] || [])[c - 1 + j] ?? ''))),
        setValues: v => v.forEach((row, i) => { data[a - 1 + i] = data[a - 1 + i] || []; row.forEach((x, j) => { data[a - 1 + i][c - 1 + j] = x; }); }) };
    } };
}
const ss = { getSheetByName: n => sheets[n] || null, insertSheet: n => (sheets[n] = mkSheet()) };
const pad = n => String(n).padStart(2, '0'), day = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
const g = {
  SpreadsheetApp: { getActiveSpreadsheet: () => ss },
  PropertiesService: { getScriptProperties: () => ({ getProperty: k => ({ KEY: 'test-key' })[k] || null }) },
  CacheService: { getScriptCache: () => ({ get: () => null, put() {}, remove() {} }) },
  LockService: { getScriptLock: () => ({ waitLock() {}, releaseLock() {} }) },
  Utilities: { getUuid: () => '00000000-0000-0000-0000-000000000000', formatDate: (d, tz, f) => (f === 'yyyy-MM-dd' ? day(d) : day(d) + ' 00:00:00') },
  Session: { getScriptTimeZone: () => 'Asia/Kolkata' },
  ContentService: { createTextOutput: t => ({ setMimeType: () => JSON.parse(t) }), MimeType: { JSON: 1 } }
};
const S = new Function(...Object.keys(g), src + '\nreturn { doPost, setup, checkSummary_ };')(...Object.values(g));
S.setup();
fx.sites.forEach(code => sheets.sites.data.push([code, 'school', 'Test place', '', '', '', true, 'confirmed']));

const today = new Date();
const fill = v => (typeof v === 'string' ? v.replace(/\{today([+-]\d+)?\}/, (_, n) => day(new Date(today.getTime() + (Number(n) || 0) * 864e5))) : v);
function makeRow(patch) {
  if (patch === '__null__') return null;
  if (patch === '__text__') return 'x';
  const r = {};
  Object.entries(fx.base).forEach(([k, v]) => { r[k] = fill(v); });
  Object.entries(patch || {}).forEach(([k, v]) => { if (v === '__delete__') delete r[k]; else r[k] = fill(v); });
  return r;
}
const codes = Object.fromEntries(fx.sites.map(c => [c, true]));
let pass = 0, fail = 0;
const check = (name, got, want) => { if (got === want) pass++; else { fail++; console.log(`FAIL ${name}: Code.gs says "${got}", fixture says "${want}"`); } };

fx.rows.forEach(c => check(c.name, S.checkSummary_(makeRow(c.patch), codes, fx.device_id), c.error));
fx.batches.forEach(b => {
  const body = { key: 'test-key', action: 'summary', device_id: fx.device_id };
  if (b.repeat) body.rows = Array.from({ length: b.repeat }, (_, i) => makeRow(Object.assign({ time_band: `${pad(i % 23)}-${pad(i % 23 + 1)}`, song: 's' + i }, b.patch || {})));
  else if (b.rows !== '__delete__') body.rows = b.rows.map(makeRow);
  const r = S.doPost({ postData: { contents: JSON.stringify(body) } });
  check(b.name, r.ok ? '' : r.error, b.error);
  if (b.rejected) check(b.name + ' (rejected rows)', JSON.stringify((r.rejected || []).map(x => x.i)), JSON.stringify(b.rejected));
  if (b.rejectedCount) check(b.name + ' (rejected count)', (r.rejected || []).length, b.rejectedCount);
});
console.log(`Code.gs parity: ${pass} passed, ${fail} failed`);
process.exit(fail ? 1 : 0);
