/* Quick survey (shared by Animal Peekaboo, Piano Challenge and the print page).
   One place for the link, the reward text and the card design.
   Use:  QuickSurvey.button(parentElement, 'home' | 'result')   → adds the "📋 Quick survey" button
         QuickSurvey.open('why')                                → opens the big card */
(function () {
  const SURVEY = {
    // the QR image encodes this link (made from the survey's own QR code)
    url: 'https://forms.cloud.microsoft/Pages/ResponsePage.aspx?id=j_c6yWlyLESE0IAIAnxbrq2GNWEx2XhBs8l1HSX9ziFUQlJXMUNDR01XUVRYV01KWDJaRlhZMjlLSy4u&origin=QRCode',
    qr: 'img/survey_qr.png',
    reward: 'Free CASIO sticker',
    minutes: 1
  };
  const css = `
    .qs-btn { display: inline-flex; align-items: center; gap: 8px; font: 700 .9rem Inter, -apple-system, 'Helvetica Neue', sans-serif; color: #15151C;
      background: #fff; border: 1.5px solid #15151C; border-radius: 999px; padding: 9px 16px; cursor: pointer; }
    .qs-btn .qs-gift { font: 800 .7rem Inter, sans-serif; letter-spacing: .04em; color: #fff; background: linear-gradient(90deg, #FF5A5F, #F2569F);
      border-radius: 999px; padding: 3px 8px; }
    .qs-ov { position: fixed; inset: 0; z-index: 90; background: rgba(17,17,22,.55); display: grid; place-items: center; padding: 16px; }
    .qs-ov.hidden { display: none; }
    .qs-card { width: min(440px, 100%); max-height: 94vh; overflow-y: auto; background: #fff; border-radius: 26px; padding: 26px 26px 20px; text-align: center;
      font-family: Inter, -apple-system, 'Helvetica Neue', sans-serif; color: #15151C; box-shadow: 0 40px 80px -30px rgba(0,0,0,.45); position: relative; }
    .qs-eyebrow { font-size: .72rem; font-weight: 700; letter-spacing: .22em; color: #8A8A96; }
    .qs-card h3 { font: 700 1.75rem/1.1 Fredoka, Inter, sans-serif; margin-top: 8px; }
    .qs-reward { display: inline-flex; align-items: center; gap: 8px; margin-top: 12px; font-weight: 800; font-size: 1rem; color: #fff;
      background: linear-gradient(90deg, #FF5A5F, #F2569F); border-radius: 999px; padding: 9px 18px; box-shadow: 0 10px 24px -12px rgba(242,86,159,.8); }
    .qs-qr { width: min(240px, 62vw); aspect-ratio: 1; margin: 16px auto 0; padding: 8px; border: 1.5px solid #ECECF1; border-radius: 20px; background: #fff; }
    .qs-qr img { width: 100%; height: 100%; display: block; image-rendering: pixelated; }
    .qs-steps { display: grid; grid-template-columns: repeat(3, 1fr); gap: 8px; margin-top: 16px; text-align: center; }
    .qs-steps div { background: #F6F6F9; border-radius: 14px; padding: 10px 6px; font-size: .78rem; line-height: 1.3; color: #44444F; }
    .qs-steps b { display: grid; place-items: center; width: 24px; height: 24px; margin: 0 auto 4px; border-radius: 50%; background: #15151C; color: #fff; font-size: .78rem; }
    .qs-note { font-size: .74rem; color: #8A8A96; margin-top: 12px; line-height: 1.4; }
    .qs-close { margin-top: 14px; font: 700 .95rem Inter, sans-serif; color: #fff; background: #15151C; border: 0; border-radius: 999px; padding: 12px 34px; cursor: pointer; }
    /* Follow on Instagram (result screen, every player). Hidden while the top-3 Instagram form is still open. */
    .ig-follow { display: flex; align-items: center; gap: 14px; margin-top: 12px; padding: 10px 14px 10px 10px; border-radius: 18px; text-align: left;
      background: linear-gradient(120deg, #FFF0F6, #F3EEFF); border: 1.5px solid #F4D4E6; }
    .ig-follow img { width: 132px; height: 132px; flex: 0 0 132px; border-radius: 10px; background: #fff; image-rendering: pixelated; }
    .ig-follow .t1 { font: 700 1.35rem/1.15 Fredoka, Inter, sans-serif; color: #15151C; }
    .ig-follow .t1 b { background: linear-gradient(90deg, #F2569F, #7B61FF); -webkit-background-clip: text; background-clip: text; color: transparent; }
    .ig-follow .t2 { font-size: .82rem; color: #55555F; margin-top: 3px; line-height: 1.35; }
    .igbox:not(.hidden):not(.done) ~ .ig-follow { display: none; }
    .qs-x { position: absolute; top: 12px; right: 14px; width: 34px; height: 34px; border-radius: 50%; border: 1px solid #ECECF1; background: #fff; font-size: 1rem; cursor: pointer; color: #8A8A96; }`;
  const card = () => `
    <div class="qs-eyebrow">QUICK SURVEY · ${SURVEY.minutes} MIN</div>
    <h3>Tell us what you think</h3>
    <div class="qs-reward">🎁 ${SURVEY.reward}</div>
    <div class="qs-qr"><img src="${SURVEY.qr}" alt="QR code for the CASIO keyboard survey"></div>
    <div class="qs-steps">
      <div><b>1</b>Scan with your phone</div>
      <div><b>2</b>Answer the survey</div>
      <div><b>3</b>Show the finished screen to our staff</div>
    </div>
    <p class="qs-note">You can answer later, too — the link stays open. Scan now, answer anytime today.</p>`;
  let ov = null;
  function ensure() {
    if (ov) return;
    const st = document.createElement('style'); st.textContent = css; document.head.appendChild(st);
    ov = document.createElement('div'); ov.className = 'qs-ov hidden'; ov.id = 'qs-ov';
    ov.innerHTML = `<div class="qs-card" role="dialog" aria-label="Quick survey"><button class="qs-x" aria-label="Close">✕</button>${card()}<div><button class="qs-close">👍 Close</button></div></div>`;
    ov.addEventListener('click', e => { if (e.target === ov || e.target.closest('.qs-x, .qs-close')) close(); });
    document.body.appendChild(ov);
  }
  const log = (a, d) => { try { if (typeof window.oplog === 'function') window.oplog(a, 'survey', 'success', d); } catch (e) {} };
  function open(why) { ensure(); ov.classList.remove('hidden'); log('open_survey', why || ''); }
  function close() { if (ov) ov.classList.add('hidden'); }
  // "Follow @casiomusic_in" block with its QR (scan with the phone — tapping on the shared iPad would not help the guest)
  const INSTA = { handle: 'casiomusic_in', qr: 'img/instagram_qr.png' };
  // company version (config.js): followQR = false → no block; instagramPost = false → no "winners are posted" promise
  const FEAT = (window.APP_CONFIG && window.APP_CONFIG.features) || {};
  function follow(parent) {
    if (FEAT.followQR === false) return null;
    ensure();
    const line = FEAT.instagramPost === false ? 'Music news, events and fun from CASIO! Scan with your phone camera.'
      : "Today's #1 players are posted every hour! Scan with your phone camera.";
    const d = document.createElement('div'); d.className = 'ig-follow';
    d.innerHTML = `<img src="${INSTA.qr}" alt="QR code for CASIO Music India on Instagram"><div><div class="t1">Follow <b>@${INSTA.handle}</b></div>
      <div class="t2">${line}</div></div>`;
    parent.insertAdjacentElement('afterend', d); return d;   // placed right after the top-3 Instagram form
  }
  function button(parent, where) {
    ensure();
    const b = document.createElement('button'); b.type = 'button'; b.className = 'qs-btn';
    b.innerHTML = `📋 Quick survey <span class="qs-gift">🎁 FREE STICKER</span>`;
    b.onclick = () => open(where);
    parent.appendChild(b); return b;
  }
  window.QuickSurvey = { SURVEY, INSTA, card, css, open, close, button, follow };
})();
