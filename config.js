// config.js — feature switches and settings for Game Zone, Animal Peekaboo and Piano Challenge.
// Why one file: when a feature is turned on/off (after Legal's answer) or the server moves,
// only this file changes, not every page.
//
// ⚠ The server URL and Key are NOT written here on purpose.
//   This repository and the site are public, so anything in this file can be read by anyone.
//   They are entered once per device in Game Zone → ⚙ Staff settings → 🔌 Connection (for IT)
//   and kept only on that device. After the move to the company server: relative path '/api' + device token.
window.APP_CONFIG = {
  appVersion: '2027.01.1',
  api: {
    url: '',   // keep empty here (see above)
    key: ''    // keep empty here (see above)
  },
  features: {
    nickname: false,        // nickname input (adults only) — turn on only after Legal says OK
    terms: false,           // Terms & Conditions tick box — turn on only after Legal says OK
    instagramPost: false,   // top-3 Instagram ID form + winners.html
    serverRanking: false,   // ranking across devices (needs nicknames on the server)
    followQR: true,         // "Follow us on Instagram" QR (collects no data)
    send: 'summary',        // 'summary' = send daily totals only | 'none' = send nothing
    unsetSite: 'block'      // 'block' = no site set → "Ask CASIO staff" | 'home' = play anyway (future, personal use)
  },
  timeBandHours: 24,        // 24 = one band for the whole day ('00-24'). Why: with smaller bands, a site + time of day
                            // could point to one child at a small school (Legal review, 2026-12). The column stays so the
                            // server and old data keep the same shape; a smaller number brings bands back if ever needed.
  rankingTopN: 3            // how many players the ranking shows
};
