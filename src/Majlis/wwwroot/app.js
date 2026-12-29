import { t, setLang, getLang, num, ago } from './i18n.js';

/* ---------------- bridge to the Windows host ---------------- */
const wv = window.chrome && window.chrome.webview;
const pending = new Map();
const listeners = {};
let seq = 0;
let mock = null;

if (wv) {
  wv.addEventListener('message', (e) => {
    const m = e.data;
    if (m && m.id && pending.has(m.id)) {
      const p = pending.get(m.id);
      pending.delete(m.id);
      m.ok ? p.resolve(m.result) : p.reject(new Error(m.error || 'error'));
    } else if (m && m.event) {
      (listeners[m.event] || []).forEach((f) => f(m.data));
    }
  });
}

function call(cmd, args = {}) {
  if (!wv) return mock.call(cmd, args);
  const id = ++seq;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    wv.postMessage({ id, cmd, args });
  });
}
const on = (ev, f) => (listeners[ev] ||= []).push(f);

window.addEventListener('error', (e) => { if (wv) wv.postMessage({ cmd: 'log', args: { message: `${e.message} @${e.filename}:${e.lineno}` } }); });
window.addEventListener('unhandledrejection', (e) => { if (wv) wv.postMessage({ cmd: 'log', args: { message: 'unhandled: ' + (e.reason && e.reason.message) } }); });

/* ---------------- state ---------------- */
const S = {
  data: null,          // from host: { settings, launchers, version, startWithWindows, dataDir }
  view: 'all',
  query: '',
  scanning: false,
  accounts: null,
  inst: 'installed',   // installed | missing | all: which games a view shows
};
// A download in progress counts as installed: it is on its way, and its progress shows on the card.
const onPc = (g) => g.installed !== false || g.download != null;
const instFilter = (list) => S.inst === 'all' ? list : list.filter((g) => (S.inst === 'missing') !== onPc(g));
const $ = (sel, root = document) => root.querySelector(sel);
const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const settings = () => S.data.settings;
const L = (l) => (getLang() === 'ar' ? l.nameAr : l.nameEn) || l.nameEn;
const fold = (s) => String(s).toLocaleLowerCase().normalize('NFKD').replace(/[\u0300-\u036f\u064B-\u065F\u0670™®©]/g, '').replace(/[أإآ]/g, 'ا').replace(/ة/g, 'ه').replace(/ى/g, 'ي');

const ICON = {
  search: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/></svg>',
  play: '<svg viewBox="0 0 24 24" fill="currentColor"><path d="M7 4.5v15a1 1 0 0 0 1.5.86l12.5-7.5a1 1 0 0 0 0-1.72L8.5 3.64A1 1 0 0 0 7 4.5Z"/></svg>',
  star: '<svg viewBox="0 0 24 24" fill="currentColor"><path d="m12 2.8 2.9 5.9 6.5.9-4.7 4.6 1.1 6.5L12 17.6l-5.8 3.1 1.1-6.5L2.6 9.6l6.5-.9L12 2.8Z"/></svg>',
  starO: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"><path d="m12 2.8 2.9 5.9 6.5.9-4.7 4.6 1.1 6.5L12 17.6l-5.8 3.1 1.1-6.5L2.6 9.6l6.5-.9L12 2.8Z"/></svg>',
  more: '<svg viewBox="0 0 24 24" fill="currentColor"><circle cx="5" cy="12" r="2"/><circle cx="12" cy="12" r="2"/><circle cx="19" cy="12" r="2"/></svg>',
  folder: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"><path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7Z"/></svg>',
  store: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"><path d="M4 9h16l-1 11H5L4 9Z"/><path d="M8 9V7a4 4 0 0 1 8 0v2"/></svg>',
  link: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><path d="M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1"/><path d="M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1"/></svg>',
  pen: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"><path d="M4 20h4L19 9l-4-4L4 16v4Z"/></svg>',
  eye: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"><path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12Z"/><circle cx="12" cy="12" r="3"/></svg>',
  eyeOff: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><path d="M3 3l18 18"/><path d="M10.6 5.1A10 10 0 0 1 12 5c6.5 0 10 7 10 7a17 17 0 0 1-3.2 4.2M6.6 6.6C3.8 8.4 2 12 2 12s3.5 7 10 7a9.6 9.6 0 0 0 5.4-1.6"/></svg>',
  refresh: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"><path d="M20 12a8 8 0 1 1-2.3-5.6"/><path d="M20 4v5h-5"/></svg>',
  gear: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1Z"/></svg>',
  plus: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg>',
  caret: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>',
  grid: '<svg viewBox="0 0 24 24" fill="currentColor"><rect x="3" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="3" width="7" height="7" rx="1.5"/><rect x="3" y="14" width="7" height="7" rx="1.5"/><rect x="14" y="14" width="7" height="7" rx="1.5"/></svg>',
  all: '<svg viewBox="0 0 24 24" fill="currentColor"><path d="M12 2 22 12 12 22 2 12Z" opacity=".35"/><path d="M12 7l5 5-5 5-5-5Z"/></svg>',
  clock: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="12" cy="12" r="8.5"/><path d="M12 7.5V12l3 2"/></svg>',
  hidden: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M3 3l18 18"/><path d="M10.6 5.1A10 10 0 0 1 12 5c6.5 0 10 7 10 7a17 17 0 0 1-3.2 4.2M6.6 6.6C3.8 8.4 2 12 2 12s3.5 7 10 7a9.6 9.6 0 0 0 5.4-1.6"/></svg>',
  open: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M14 4h6v6"/><path d="M20 4 11 13"/><path d="M19 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1h5"/></svg>',
  power: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M12 3v8"/><path d="M6.3 6.8a8 8 0 1 0 11.4 0"/></svg>',
  image: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"><rect x="3" y="4" width="18" height="16" rx="2"/><circle cx="9" cy="10" r="2"/><path d="m21 16-5-5-9 9"/></svg>',
  undo: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M4 9h11a5 5 0 0 1 0 10H9"/><path d="m8 5-4 4 4 4"/></svg>',
  down: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 4v11"/><path d="m7 10 5 5 5-5"/><path d="M5 20h14"/></svg>',
  trash: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M4 7h16"/><path d="M9 7V4h6v3"/><path d="M6 7l1 13h10l1-13"/></svg>',
  user: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="12" cy="8" r="4"/><path d="M4 21c1.5-4 4.5-6 8-6s6.5 2 8 6"/></svg>',
};

/* ---------------- derived data ---------------- */
function visibleLaunchers() {
  const s = settings();
  return S.data.launchers.filter((l) => {
    if (s.disabledLaunchers.includes(l.id)) return false;
    if (l.kind === 'custom') return true;
    if (!l.installed) return s.showNotInstalled;
    if (l.games.length === 0) return s.showEmptyLaunchers;
    return true;
  });
}

// Shortcuts the user made win over exes found by the drive scan.
const rank = (l) => (l.id === 'drives' ? 2 : l.kind === 'custom' ? 1 : 0);

function allGames() {
  // Builtin entries win over shortcuts to the same game.
  const seen = new Map();
  const out = [];
  const ordered = [...S.data.launchers].filter((l) => !settings().disabledLaunchers.includes(l.id))
    .sort((a, b) => rank(a) - rank(b));
  for (const l of ordered) {
    for (const g of l.games) {
      if (g.dedupeKey) {
        if (seen.has(g.dedupeKey)) continue;
        seen.set(g.dedupeKey, g);
      }
      out.push(g);
    }
  }
  return out;
}

const launcherById = (id) => S.data.launchers.find((l) => l.id === id);
const gameById = (id) => { for (const l of S.data.launchers) for (const g of l.games) if (g.id === id) return g; return null; };

function gamesForView(view) {
  const showHidden = settings().showHidden || view === 'hidden';
  let list;
  if (view === 'all') list = allGames();
  else if (view === 'fav') list = allGames().filter((g) => g.favorite);
  else if (view === 'recent') list = allGames().filter((g) => g.lastPlayed > 0);
  else if (view === 'hidden') list = allGames().filter((g) => g.hidden);
  else list = (launcherById(view)?.games) || [];
  if (!showHidden) list = list.filter((g) => !g.hidden);
  return list;
}

/** What the view shows after the installed / not installed choice. */
function filteredForView(view) {
  return instFilter(gamesForView(view));
}

function sortGames(list, view) {
  const by = view === 'recent' ? 'recent' : settings().sort;
  const coll = new Intl.Collator(getLang() === 'ar' ? 'ar' : 'en', { sensitivity: 'base', numeric: true });
  const arr = [...list];
  if (by === 'recent') arr.sort((a, b) => b.lastPlayed - a.lastPlayed || coll.compare(a.name, b.name));
  else if (by === 'most') arr.sort((a, b) => b.playCount - a.playCount || b.lastPlayed - a.lastPlayed || coll.compare(a.name, b.name));
  else arr.sort((a, b) => coll.compare(a.name, b.name));
  return arr;
}

/* ---------------- rendering ---------------- */
function glyph(l) {
  const letter = esc((l.nameEn || '?').trim()[0] || '?');
  return `<span class="glyph">${l.icon ? `<img src="${esc(l.icon)}" alt="" data-fallback="${letter}">` : letter}</span>`;
}

function renderSide() {
  const side = $('#side');
  const views = [
    ['all', t('allGames'), ICON.all, allGames().filter((g) => onPc(g) && (settings().showHidden || !g.hidden)).length],
    ['fav', t('favorites'), ICON.star, allGames().filter((g) => onPc(g) && g.favorite && !g.hidden).length],
    ['recent', t('recent'), ICON.clock, allGames().filter((g) => onPc(g) && g.lastPlayed > 0 && !g.hidden).length],
  ];
  if (settings().showHidden) views.push(['hidden', t('hiddenGames'), ICON.hidden, allGames().filter((g) => onPc(g) && g.hidden).length]);
  const vis = visibleLaunchers();
  const builtins = vis.filter((l) => l.kind !== 'custom');
  const customs = vis.filter((l) => l.kind === 'custom');
  const n0 = (n) => (n ? num(n) : '');
  const count = (l) => l.installed ? n0(l.games.filter((g) => onPc(g) && (settings().showHidden || !g.hidden)).length) : t('notInstalled');
  const lrow = (l) => `<button class="row ${l.installed ? '' : 'off'}" data-view="${esc(l.id)}" style="--row-c:${esc(l.color)}" aria-current="${S.view === l.id}">
      ${glyph(l)}<span class="label"><bdi>${esc(L(l))}</bdi></span><span class="count">${count(l)}</span></button>`;
  side.innerHTML = `
    <div class="brand"><img src="mark.png" alt=""><b>${esc(t('appName'))}</b></div>
    <div class="scroll">
      <nav class="nav">${views.map(([id, label, ic, n]) => `
        <button class="row" data-view="${id}" aria-current="${S.view === id}"><span class="glyph">${ic}</span><span class="label">${esc(label)}</span><span class="count">${n0(n)}</span></button>`).join('')}
      </nav>
      <div class="group"><h2>${esc(t('launchers'))}</h2><div class="nav">${builtins.map(lrow).join('')}</div></div>
      <div class="group"><h2>${esc(t('yourLaunchers'))}</h2><div class="nav">${customs.map(lrow).join('')}
        <button class="row add-row" data-act="add-launcher"><span class="glyph">${ICON.plus}</span><span class="label">${esc(t('addLauncher'))}</span><span></span></button>
      </div></div>
    </div>
    <div class="side-foot">
      <button class="row" data-act="settings"><span class="glyph">${ICON.gear}</span><span class="label">${esc(t('settings'))}</span></button>
      <button class="icon-btn lang-btn" data-act="lang" title="${esc(t('langSwitch'))}" aria-label="${esc(t('langSwitch'))}">${getLang() === 'ar' ? 'EN' : 'ع'}</button>
      <button class="icon-btn ${S.scanning ? 'spin' : ''}" data-act="rescan" title="${esc(t('rescan'))}" aria-label="${esc(t('rescan'))}">${ICON.refresh}</button>
    </div>`;
}

function viewMeta(view) {
  if (view === 'all') return { title: t('allGames'), color: 'var(--saffron)' };
  if (view === 'fav') return { title: t('favorites'), color: 'var(--saffron)' };
  if (view === 'recent') return { title: t('recent'), color: 'var(--saffron)' };
  if (view === 'hidden') return { title: t('hiddenGames'), color: 'var(--faint)' };
  const l = launcherById(view);
  return l ? { title: L(l), color: l.color, launcher: l } : { title: t('allGames'), color: 'var(--saffron)' };
}

function renderMain(keepScroll = false) {
  const main = $('#main');
  const prevScroll = keepScroll ? ($('.gridwrap', main)?.scrollTop || 0) : 0;
  const view = S.view;
  const meta = viewMeta(view);
  const l = meta.launcher;
  document.documentElement.style.setProperty('--lc', meta.color);
  const pool = gamesForView(view);
  const missingN = pool.filter((g) => !onPc(g)).length;
  if (!missingN && S.inst !== 'installed') S.inst = 'installed';
  const base = instFilter(pool);
  const q = fold(S.query.trim());
  const list = sortGames(q ? base.filter((g) => fold(g.name).includes(q) || fold(g.originalName).includes(q)) : base, view);
  const aggregate = !l;

  let subtitle;
  if (l) subtitle = l.installed ? t('installedCount', pool.length - missingN) + (missingN ? t('missingCount', missingN) : '') : t('notInstalled');
  else if (view === 'all') {
    const from = new Set(base.map((g) => g.launcherId)).size;
    subtitle = `${t('games', base.length)} ${from ? t('fromLaunchers', from) : ''}`;
  } else subtitle = t('games', base.length);

  const actions = [];
  if (l?.supportsAccounts && l.installed) actions.push(`<div class="acct" id="acct">${accountChip()}</div>`);
  if (l?.kind === 'custom') actions.push(`<button class="btn" data-act="edit-launcher" data-id="${esc(l.id)}">${ICON.pen}${esc(t('editLauncher'))}</button>`);
  if (l?.canOpen) actions.push(`<button class="btn primary" data-act="open-launcher" data-id="${esc(l.id)}">${ICON.open}${esc(t('open', L(l)))}</button>`);

  const notes = [];
  if (l?.error) notes.push(t('scanError', L(l)));
  for (const w of l?.warnings || []) notes.push(l.id === 'steam' ? t('missingLibrary', w) : t('missingFolder', w));

  const sortSel = view === 'recent' ? '' : `
    <select class="select" data-act="sort" aria-label="${esc(t('sortLabel'))}">
      ${[['name', t('sortName')], ['recent', t('sortRecent')], ['most', t('sortMost')]].map(([v, lab]) => `<option value="${v}" ${settings().sort === v ? 'selected' : ''}>${esc(lab)}</option>`).join('')}
    </select>`;
  const sizes = `<div class="seg" role="group" aria-label="${esc(t('sizeLabel'))}">
      ${[['s', t('sizeS'), 13], ['m', t('sizeM'), 16], ['l', t('sizeL'), 19]].map(([v, lab, px]) => `<button data-act="size" data-v="${v}" aria-pressed="${settings().cardSize === v}" title="${esc(lab)}" aria-label="${esc(lab)}"><span style="display:block;width:${px}px">${ICON.grid}</span></button>`).join('')}
    </div>`;

  main.innerHTML = `
    <header class="hero">
      ${l ? `<button class="hero-logo" style="--row-c:${esc(l.color)}" data-act="logo" data-id="${esc(l.id)}" title="${esc(t('changeLogo'))}" aria-label="${esc(t('changeLogo'))}">${glyph(l)}</button>` : ''}
      <div class="hero-text"><h1><bdi>${esc(meta.title)}</bdi></h1><p>${esc(subtitle)}</p></div>
      <div class="hero-actions">${actions.join('')}</div>
    </header>
    <div class="sadu" aria-hidden="true"></div>
    <div class="toolbar">
      <label class="search">${ICON.search}<input id="q" type="search" value="${esc(S.query)}" placeholder="${esc(l ? t('searchIn', L(l)) : t('search'))}" aria-label="${esc(t('search'))}" autocomplete="off" spellcheck="false"></label>
      <span class="spacer"></span>${missingN ? instSeg() : ''}${sortSel}${sizes}
    </div>
    ${notes.length ? `<div class="notes">${notes.map((n) => `<div class="note">${esc(n)}</div>`).join('')}</div>` : ''}
    <div class="gridwrap size-${esc(settings().cardSize)}">${list.length ? `<div class="grid">${list.map((g) => card(g, aggregate, view === 'recent')).join('')}</div>` : emptyState(view, l, base.length)}</div>`;
  if (keepScroll) $('.gridwrap', main).scrollTop = prevScroll;
}

function instSeg() {
  return `<div class="seg inst" role="group" aria-label="${esc(t('fLabel'))}">
    ${[['installed', t('fInstalled')], ['missing', t('fMissing')], ['all', t('fAll')]].map(([v, lab]) => `<button data-act="inst" data-v="${v}" aria-pressed="${S.inst === v}">${esc(lab)}</button>`).join('')}
  </div>`;
}

function artFor(g) {
  // Fallback chain: local cover -> remote cover -> wide art -> icon tile -> monogram.
  const chain = [];
  if (g.cover) chain.push(['cover', g.cover]);
  if (g.coverRemote && !g.customCover) chain.push(['cover', g.coverRemote]);
  if (g.hero && g.logo) chain.push(['logo', g.hero]);
  if (g.wide) chain.push(['wide', g.wide]);
  return chain;
}

function tile(g) {
  const letter = esc((g.name.trim()[0] || '?').toUpperCase());
  return `<span class="tile">${g.icon ? `<img class="ico" src="${esc(g.icon)}" alt="" data-mono="${letter}">` : `<span class="mono">${letter}</span>`}<span class="tname"><bdi>${esc(g.name)}</bdi></span></span>`;
}

function artInner(g, step) {
  const chain = artFor(g);
  const cur = chain[step];
  if (!cur) return { cls: '', html: tile(g) };
  const [kind, src] = cur;
  if (kind === 'logo') return { cls: 'logo', html: `<img class="herobg" src="${esc(src)}" alt="" data-step="${step}"><img class="glogo" src="${esc(g.logo)}" alt="" data-step="${step}">` };
  if (kind === 'wide') return { cls: 'wide', html: `<img class="blur" src="${esc(src)}" alt=""><img class="cover" src="${esc(src)}" alt="" data-step="${step}">` };
  return { cls: '', html: `<img class="cover" src="${esc(src)}" alt="" loading="lazy" data-step="${step}">` };
}

/** Card text for a download: a percent once the launcher says how far, otherwise what it is doing. */
const dlText = (d) => d > 0 ? t('downloading', d) : d < 0 ? t('downloadingNow') : t('queued');

function card(g, aggregate, showAgo) {
  const l = launcherById(g.launcherId);
  const { cls, html } = artInner(g, 0);
  const sub = showAgo && g.lastPlayed ? `<span class="sub">${esc(t('playedAgo', ago(g.lastPlayed)))}</span>`
    : aggregate && l ? `<span class="sub"><i style="background:${esc(l.color)}"></i><bdi>${esc(L(l))}</bdi></span>` : '';
  const dl = g.download != null;
  const unknown = g.download != null && g.download < 0;
  const missing = !onPc(g);
  const act = missing ? 'install' : dl ? 'menu' : 'launch';
  const bar = missing ? `<span class="playbar">${ICON.down}${esc(t('install'))}</span>`
    : dl ? `<span class="dlbar"><span class="dltext">${esc(dlText(g.download))}</span><span class="meter ${unknown ? 'indet' : ''}"><i style="width:${unknown ? 0 : g.download}%"></i></span></span>`
    : `<span class="playbar">${ICON.play}${esc(t('play'))}</span>`;
  return `<div class="card ${g.hidden ? 'is-hidden' : ''} ${missing ? 'missing' : ''} ${dl ? 'dl' : ''}" data-id="${esc(g.id)}">
    <button class="hit" data-act="${act}" title="${esc(g.name)}">
      <span class="art ${cls}">${html}${g.favorite ? `<span class="fav-mark">${ICON.star}</span>` : ''}${bar}</span>
      <span class="title"><bdi>${esc(g.name)}</bdi></span>${sub}
    </button>
    <button class="more" data-act="menu" aria-label="${esc(t('moreFor', g.name))}">${ICON.more}</button>
  </div>`;
}

function emptyState(view, l, baseCount) {
  let h, p, btn = '';
  if (S.query.trim() && baseCount) {
    h = t('emptySearchT', S.query.trim()); p = t('emptySearchP');
    btn = `<button class="btn" data-act="clear-search">${esc(t('clearSearch'))}</button>`;
  } else if (view === 'fav') { h = t('emptyFavT'); p = t('emptyFavP'); }
  else if (view === 'recent') { h = t('emptyRecentT'); p = t('emptyRecentP'); }
  else if (view === 'all' || view === 'hidden') {
    h = t('emptyAllT'); p = t('emptyAllP');
    btn = `<button class="btn primary" data-act="add-launcher">${ICON.plus}${esc(t('addLauncher'))}</button>`;
  } else if (l?.kind === 'custom') {
    h = t('emptyCustomT'); p = t('emptyCustomP');
    btn = `<button class="btn primary" data-act="edit-launcher" data-id="${esc(l.id)}">${ICON.pen}${esc(t('editLauncher'))}</button>`;
  } else if (l && !l.installed) { h = t('emptyNotInstalledT', L(l)); p = t('emptyNotInstalledP'); }
  else if (l) {
    h = t('emptyNoGamesT', L(l)); p = t('emptyNoGamesP', L(l));
    if (l.canOpen) btn = `<button class="btn primary" data-act="open-launcher" data-id="${esc(l.id)}">${ICON.open}${esc(t('open', L(l)))}</button>`;
  }
  return `<div class="empty"><div class="diamond"></div><h3>${esc(h)}</h3><p>${esc(p)}</p>${btn}</div>`;
}

const fixedViews = ['all', 'fav', 'recent', 'hidden'];
function render(keepScroll) {
  // A view can point at a launcher that no longer exists (deleted, disabled, or new data not loaded yet).
  if (!fixedViews.includes(S.view) && !launcherById(S.view)) S.view = 'all';
  renderSide();
  renderMain(keepScroll);
}

/* image fallbacks: error events do not bubble, so listen in the capture phase */
document.addEventListener('error', (e) => {
  const img = e.target;
  if (!(img instanceof HTMLImageElement)) return;
  if (img.closest('.glyph')) { img.replaceWith(document.createTextNode(img.dataset.fallback || '?')); return; }
  if (img.classList.contains('ico')) { const m = document.createElement('span'); m.className = 'mono'; m.textContent = img.dataset.mono || '?'; img.replaceWith(m); return; }
  if (img.classList.contains('avatar')) { img.style.visibility = 'hidden'; return; }
  const cardEl = img.closest('.card');
  if (!cardEl || img.classList.contains('blur')) return;
  const g = gameById(cardEl.dataset.id);
  if (!g) return;
  const art = img.closest('.art');
  if (!art || art.dataset.failed === img.dataset.step) return;
  art.dataset.failed = img.dataset.step;
  const next = Number(img.dataset.step || 0) + 1;
  const { cls, html } = artInner(g, next);
  art.className = `art ${cls}`;
  const keep = [...art.querySelectorAll('.fav-mark, .playbar')];
  art.innerHTML = html;
  keep.forEach((k) => art.appendChild(k));
}, true);

/* tint icon tiles with the icon's own colour */
const tintCache = new Map(JSON.parse(localStorage.getItem('tints') || '[]'));
document.addEventListener('load', (e) => {
  const img = e.target;
  if (!(img instanceof HTMLImageElement) || !img.classList.contains('ico')) return;
  const tileEl = img.closest('.tile');
  if (!tileEl) return;
  const key = img.getAttribute('src');
  let c = tintCache.get(key);
  if (!c) {
    c = dominant(img);
    if (!c) return;
    tintCache.set(key, c);
    clearTimeout(dominant.t);
    dominant.t = setTimeout(() => localStorage.setItem('tints', JSON.stringify([...tintCache].slice(-600))), 800);
  }
  tileEl.style.setProperty('--tint', c);
}, true);

function dominant(img) {
  try {
    const n = 24, cv = document.createElement('canvas');
    cv.width = cv.height = n;
    const ctx = cv.getContext('2d', { willReadFrequently: true });
    ctx.drawImage(img, 0, 0, n, n);
    const d = ctx.getImageData(0, 0, n, n).data;
    let r = 0, g = 0, b = 0, w = 0;
    for (let i = 0; i < d.length; i += 4) {
      const a = d[i + 3] / 255;
      if (a < 0.5) continue;
      const mx = Math.max(d[i], d[i + 1], d[i + 2]), mn = Math.min(d[i], d[i + 1], d[i + 2]);
      const sat = mx ? (mx - mn) / mx : 0;
      const wt = a * (0.15 + sat * sat) * (mx > 30 ? 1 : 0.2);
      r += d[i] * wt; g += d[i + 1] * wt; b += d[i + 2] * wt; w += wt;
    }
    if (!w) return null;
    return `rgb(${Math.round(r / w)} ${Math.round(g / w)} ${Math.round(b / w)})`;
  } catch { return null; }
}

/* ---------------- toasts ---------------- */
function toast(msg, err = false, ms = 2600) {
  const el = document.createElement('div');
  el.className = 'toast' + (err ? ' err' : '');
  el.textContent = msg;
  $('#toasts').appendChild(el);
  setTimeout(() => el.remove(), err ? ms + 2400 : ms);
}

/* ---------------- actions ---------------- */
async function setView(v) {
  if (S.view === v) return;
  S.view = v;
  S.query = '';
  closeMenu();
  render();
  $('#main').focus({ preventScroll: true });
  if (settings().rememberView) saveSettings({ lastView: v }, true);
}

async function launch(id) {
  const g = gameById(id);
  if (!g) return;
  const el = document.querySelector(`.card[data-id="${CSS.escape(id)}"]`);
  el?.classList.add('launching');
  setTimeout(() => el?.classList.remove('launching'), 800);
  toast(t('launching', g.name));
  try {
    await call('launchGame', { id });
    g.lastPlayed = Date.now();
    g.playCount++;
    renderSide();
  } catch (e) { toast(t('launchFailed', e.message), true); }
}

const errText = (e) => /game is running/i.test(e.message) ? t('steamBusy') : /not installed/i.test(e.message) ? t('notInstalledYet') : t('error', e.message);
const busy = new Set();   // games with an install / uninstall on its way

async function installGame(id) {
  const g = gameById(id);
  if (!g || busy.has(id)) return;
  if (!g.canInstall) { if (g.hasStore) call('openStore', { id }).catch(() => {}); return; }
  if (!(await confirmDialog(t('installConfirmT', g.name), t('installConfirmP'), t('installGo')))) return;
  busy.add(id);
  // The card shows "queued" at once; "started" is said only once Steam has taken the game,
  // so a refusal (a Steam game running) is never preceded by it, and the card goes back.
  g.download = 0; renderMain(true);
  try { applyState(await call('installGame', { id })); toast(t('installStarted', g.name), false, 4000); }
  catch (e) { g.download = null; renderMain(true); toast(errText(e), true); }
  busy.delete(id);
}

async function uninstallGame(id) {
  const g = gameById(id);
  if (!g || busy.has(id)) return;
  if (!(await confirmDialog(t('uninstallConfirmT', g.name), t('uninstallConfirmP'), t('uninstallGo'), true))) return;
  busy.add(id);
  try { applyState(await call('uninstallGame', { id })); toast(t('uninstalled', g.name)); }
  catch (e) { toast(errText(e), true); }
  busy.delete(id);
}

async function openLauncher(id) {
  const l = launcherById(id);
  if (!l) return;
  toast(t('openingLauncher', L(l)));
  try { await call('openLauncher', { id }); } catch (e) { toast(t('error', e.message), true); }
}

async function rescan(silent = false) {
  if (S.scanning) return;
  S.scanning = true;
  renderSide();
  if (!silent) toast(t('rescanning'), false, 1400);
  try {
    applyState(await call('rescan'));
    if (!silent) toast(t('rescanned'));
  } catch (e) { toast(t('error', e.message), true); }
  S.scanning = false;
  renderSide();
}

async function saveSettings(patch, quiet = false) {
  Object.assign(settings(), patch);
  try {
    const r = await call('saveSettings', patch);
    Object.assign(S.data.settings, r.settings);
    S.data.startWithWindows = r.startWithWindows;
  } catch (e) { if (!quiet) toast(t('error', e.message), true); }
}

async function setMeta(id, patch) {
  const g = gameById(id);
  try {
    await call('setMeta', { id, ...patch });
    if (g) {
      if ('favorite' in patch) g.favorite = patch.favorite;
      if ('hidden' in patch) g.hidden = patch.hidden;
      if (patch.resetName) g.name = g.originalName;
      else if ('name' in patch) g.name = patch.name.trim() || g.originalName;
    }
    render(true);
  } catch (e) { toast(t('error', e.message), true); }
}

async function pickCover(id) {
  const r = await call('pickFile', { kind: 'image' });
  if (!r) return;
  try { applyState(await call('setCover', { id, path: r.path })); toast(t('coverSet')); }
  catch (e) { toast(t('error', e.message), true); }
}

async function pickLogo(id) {
  const r = await call('pickFile', { kind: 'image' });
  if (!r) return false;
  try { applyState(await call('setLauncherLogo', { id, path: r.path })); toast(t('logoSet')); return true; }
  catch (e) { toast(t('error', e.message), true); return false; }
}

async function resetLogo(id) {
  try { applyState(await call('setLauncherLogo', { id, path: null })); toast(t('logoReset')); }
  catch (e) { toast(t('error', e.message), true); }
}

/* themes: [id, bg, side, panel, text, accent] — the colours drawn in each picker preview */
const THEMES = [
  ['system'],
  ['majlis', '#1a1411', '#211914', '#2a211b', '#ede3d3', '#e9a23b'],
  ['sand', '#efe5d4', '#e5d8c2', '#f8f1e5', '#2b1f16', '#a85a0b'],
  ['night', '#12121f', '#171728', '#1f1f35', '#e8e6f5', '#c4a5ff'],
  ['oasis', '#0f1914', '#13201a', '#1a2a22', '#e6eee4', '#d9b25a'],
  ['black', '#000000', '#090909', '#141414', '#f2ede6', '#e9a23b'],
];
const lightQuery = matchMedia('(prefers-color-scheme: light)');
function resolvedTheme() {
  const th = settings().theme || 'majlis';
  if (th === 'system') return lightQuery.matches ? 'sand' : 'majlis';
  return THEMES.some(([id]) => id === th) ? th : 'majlis';
}
function applyTheme() {
  const th = resolvedTheme();
  if (th === 'majlis') delete document.documentElement.dataset.theme;
  else document.documentElement.dataset.theme = th;
}
lightQuery.addEventListener('change', () => { if (S.data && settings().theme === 'system') { applyTheme(); call('themeChanged').catch(() => {}); } });

function applyState(state) {
  // Tell when a download that was going on has finished.
  if (S.data) {
    const was = new Map();
    for (const l of S.data.launchers) for (const g of l.games) if (g.download != null) was.set(g.id, g.name);
    for (const l of state.launchers) for (const g of l.games) if (was.has(g.id) && g.download == null && g.installed) toast(t('installDone', g.name), false, 6000);
  }
  S.data = state;
  applyTheme();
  setLang(state.settings.language);
  document.documentElement.lang = getLang();
  document.documentElement.dir = getLang() === 'ar' ? 'rtl' : 'ltr';
  document.documentElement.style.setProperty('--dir', document.documentElement.dir);
  document.title = t('appName');
  render(true);
}

/* ---------------- context menu ---------------- */
let menuFor = null;
function openMenu(id, x, y) {
  const g = gameById(id);
  if (!g) return;
  menuFor = id;
  const m = $('#menu');
  const missing = !onPc(g);
  const items = missing ? [
    g.canInstall && ['install', ICON.down, t('install')],
    ['fav', g.favorite ? ICON.starO : ICON.star, g.favorite ? t('removeFav') : t('addFav')],
    '-',
    g.hasStore && ['store', ICON.store, t('storePage')],
    ['hide', g.hidden ? ICON.eye : ICON.eyeOff, g.hidden ? t('unhide') : t('hide')],
  ].filter(Boolean) : [
    g.installed !== false && ['launch', ICON.play, t('play')],
    ['fav', g.favorite ? ICON.starO : ICON.star, g.favorite ? t('removeFav') : t('addFav')],
    '-',
    g.hasFolder && ['folder', ICON.folder, t('openFolder')],
    g.hasStore && ['store', ICON.store, t('storePage')],
    ['shortcut', ICON.link, t('desktopShortcut')],
    ['rename', ICON.pen, t('rename')],
    ['cover', ICON.image, t('changeCover')],
    g.customCover && ['cover-reset', ICON.undo, t('resetCover')],
    ['hide', g.hidden ? ICON.eye : ICON.eyeOff, g.hidden ? t('unhide') : t('hide')],
    g.canUninstall && '-',
    g.canUninstall && ['uninstall', ICON.trash, t('uninstall'), 'danger'],
  ].filter(Boolean);
  m.innerHTML = `<div class="head"><bdi>${esc(g.name)}</bdi></div>` + items.map((it) => it === '-' ? '<hr>' :
    `<button role="menuitem" data-mact="${it[0]}" class="${it[3] || ''}">${it[1]}<span>${esc(it[2])}</span></button>`).join('');
  m.hidden = false;
  const r = m.getBoundingClientRect();
  m.style.left = Math.max(8, Math.min(x, innerWidth - r.width - 8)) + 'px';
  m.style.top = Math.max(8, Math.min(y, innerHeight - r.height - 8)) + 'px';
  m.querySelector('button')?.focus();
}
function closeMenu() { $('#menu').hidden = true; menuFor = null; closePop(); }

$('#menu').addEventListener('click', async (e) => {
  const b = e.target.closest('[data-mact]');
  if (!b) return;
  const id = menuFor;
  const g = gameById(id);
  closeMenu();
  if (!g) return;
  try {
    switch (b.dataset.mact) {
      case 'launch': return launch(id);
      case 'install': return installGame(id);
      case 'uninstall': return uninstallGame(id);
      case 'fav': return setMeta(id, { favorite: !g.favorite });
      case 'folder': return await call('openFolder', { id });
      case 'store': return await call('openStore', { id });
      case 'shortcut': await call('desktopShortcut', { id }); return toast(t('shortcutMade'));
      case 'rename': return renameDialog(g);
      case 'cover': return pickCover(id);
      case 'cover-reset': applyState(await call('setCover', { id, path: null })); return toast(t('coverReset'));
      case 'hide':
        await setMeta(id, { hidden: !g.hidden });
        if (!g.hidden) return;
        return toast(t('hidden'), false, 4200);
    }
  } catch (err) { toast(t('error', err.message), true); }
});

/* ---------------- steam accounts ---------------- */
function accountChip() {
  const cur = S.accounts?.find((a) => a.current);
  const name = cur ? cur.personaName : t('account');
  const av = cur?.avatar ? `<img class="avatar" src="${esc(cur.avatar)}" alt="">` : `<span class="avatar">${ICON.user}</span>`;
  return `<button class="chip" data-act="accounts" aria-haspopup="true" title="${esc(t('switchAccount'))}">${av}<span class="name">${esc(name)}</span>${ICON.caret}</button>`;
}

async function loadAccounts() {
  try { S.accounts = await call('steamAccounts'); } catch { S.accounts = []; }
  const holder = $('#acct');
  if (holder) holder.innerHTML = accountChip();
}

let popEl = null;
function closePop() { popEl?.remove(); popEl = null; }

async function openAccounts(anchor) {
  if (popEl) { closePop(); return; }
  await loadAccounts();
  const list = S.accounts || [];
  popEl = document.createElement('div');
  popEl.className = 'pop';
  popEl.setAttribute('role', 'menu');
  popEl.innerHTML = `<div class="ptitle">${esc(t('switchAccount'))}</div>` +
    (list.length ? list.map((a) => `<button class="item" role="menuitem" data-acct="${esc(a.accountName)}" ${a.current ? 'aria-current="true"' : ''}>
      ${a.avatar ? `<img class="avatar" src="${esc(a.avatar)}" alt="">` : `<span class="avatar">${esc((a.personaName || '?')[0])}</span>`}
      <span class="who"><b><bdi>${esc(a.personaName)}</bdi></b><small>${esc(a.accountName)}</small></span>
      ${a.current ? `<span class="badge">${esc(t('currentAccount'))}</span>` : a.rememberPassword ? '' : `<span class="badge dim">${esc(t('needsPassword'))}</span>`}
    </button>`).join('') : `<p class="hint">${esc(t('noAccounts'))}</p>`) +
    `<hr><button class="item" role="menuitem" data-acct-picker><span class="avatar add">${ICON.user}</span><span class="who"><b>${esc(t('openPicker'))}</b><small>${esc(t('openPickerHint'))}</small></span></button>
     <button class="item" role="menuitem" data-acct-add><span class="avatar add">${ICON.plus}</span><span class="who"><b>${esc(t('addAccount'))}</b></span></button>
     <p class="hint">${esc(t('accountsHint'))}</p>`;
  document.body.appendChild(popEl);
  // loadAccounts() redrew the chip, so measure the live one.
  const r = ($('[data-act="accounts"]') || anchor).getBoundingClientRect();
  const pr = popEl.getBoundingClientRect();
  const left = getLang() === 'ar' ? r.left : r.right - pr.width;
  popEl.style.left = Math.max(8, Math.min(left, innerWidth - pr.width - 8)) + 'px';
  popEl.style.top = (r.bottom + 6) + 'px';
  popEl.querySelector('.item')?.focus();
  popEl.addEventListener('click', async (e) => {
    const add = e.target.closest('[data-acct-add]');
    if (e.target.closest('[data-acct-picker]')) {
      closePop();
      if (settings().confirmSteamSwitch && !(await confirmDialog(t('openPickerConfirmT'), t('openPickerConfirmP'), t('openPickerGo')))) return;
      toast(t('openingPicker'), false, 4000);
      try { await call('steamPicker'); } catch (err) { toast(t('error', err.message), true); }
      return;
    }
    const item = e.target.closest('[data-acct]');
    if (add) {
      closePop();
      if (await confirmDialog(t('addAccountConfirmT'), t('addAccountConfirmP'), t('addAccountGo'))) {
        try { await call('steamAddAccount'); } catch (err) { toast(t('error', err.message), true); }
      }
      return;
    }
    if (!item) return;
    const acct = list.find((a) => a.accountName === item.dataset.acct);
    closePop();
    if (!acct || acct.current) return;
    if (settings().confirmSteamSwitch && !(await confirmDialog(t('switchConfirmT', acct.personaName), t('switchConfirmP'), t('switchGo')))) return;
    toast(t('switching', acct.personaName), false, 4000);
    try {
      const r = await call('steamSwitch', { account: acct.accountName });
      const res = r?.result;
      if (res === 'SignedIn') toast(t('switched', acct.personaName), false, 4000);
      else if (res === 'NeedsPassword') toast(t('switchNeedsPassword', acct.personaName), true, 6000);
      else if (res === 'OtherAccount') toast(t('switchOther', acct.personaName), true, 6000);
      else toast(t('switchStarted'), false, 4000);
      await loadAccounts();
    } catch (err) { toast(t('error', err.message), true); }
  });
}

/* ---------------- dialogs ---------------- */
const dlg = $('#dlg');
function showDialog(html, cls = '') {
  dlg.className = 'dlg ' + cls;
  dlg.innerHTML = html;
  if (!dlg.open) dlg.showModal();
  return dlg;
}
dlg.addEventListener('close', () => { dlg.innerHTML = ''; });
dlg.addEventListener('click', (e) => { if (e.target === dlg) dlg.close('cancel'); });

function confirmDialog(title, text, go, danger = false) {
  return new Promise((resolve) => {
    showDialog(`<header><h2>${esc(title)}</h2><p>${esc(text)}</p></header>
      <footer><button class="btn ${danger ? 'danger' : 'primary'}" data-ok>${esc(go)}</button><button class="btn ghost" data-no>${esc(t('cancel'))}</button></footer>`, 'small');
    const done = (v) => { dlg.removeEventListener('close', onClose); if (dlg.open) dlg.close(); resolve(v); };
    const onClose = () => done(false);
    dlg.addEventListener('close', onClose);
    $('[data-ok]', dlg).onclick = () => done(true);
    $('[data-no]', dlg).onclick = () => done(false);
    $('[data-ok]', dlg).focus();
  });
}

function renameDialog(g) {
  showDialog(`<header><h2>${esc(t('renameT'))}</h2><p>${esc(g.originalName)}</p></header>
    <div class="body"><input class="input" id="rn" value="${esc(g.name)}" maxlength="120" spellcheck="false"></div>
    <footer><button class="btn primary" data-ok>${esc(t('renameSave'))}</button>
      ${g.name !== g.originalName ? `<button class="btn" data-reset>${esc(t('renameReset'))}</button>` : ''}
      <span class="grow"></span><button class="btn ghost" data-no>${esc(t('cancel'))}</button></footer>`, 'small');
  const input = $('#rn', dlg);
  input.select();
  const save = async () => { const v = input.value; dlg.close(); await setMeta(g.id, { name: v }); toast(t('renamed')); };
  $('[data-ok]', dlg).onclick = save;
  input.onkeydown = (e) => { if (e.key === 'Enter') save(); };
  $('[data-no]', dlg).onclick = () => dlg.close();
  const reset = $('[data-reset]', dlg);
  if (reset) reset.onclick = async () => { dlg.close(); await setMeta(g.id, { resetName: true }); };
}

/* settings: a tabbed window; every change saves on its own */
let settingsTab = 'general';
function settingsDialog(tab = settingsTab) {
  settingsTab = tab;
  const s = settings();
  const choice = (name, val, label, hint = '') => `<label class="choice"><input type="radio" name="${name}" value="${val}" ${s[name] === val ? 'checked' : ''}>
      <span class="ring"></span><span class="ctext"><b>${esc(label)}</b>${hint ? `<small>${esc(hint)}</small>` : ''}</span></label>`;
  const toggle = (key, label, checked, hint = '', disabled = false) => `<label class="switch-row ${disabled ? 'disabled' : ''}">
      <span class="ctext"><b>${esc(label)}</b>${hint ? `<small>${esc(hint)}</small>` : ''}</span>
      <input type="checkbox" class="switch" data-key="${key}" ${checked ? 'checked' : ''} ${disabled ? 'disabled' : ''}></label>`;
  const builtins = S.data.launchers.filter((l) => l.kind !== 'custom');
  const tabs = [
    ['general', t('sTabGeneral'), ICON.gear],
    ['startup', t('sStartup'), ICON.power],
    ['display', t('sDisplay'), ICON.grid],
    ['launchers', t('launchers'), ICON.all],
    ['steam', t('sSteam'), ICON.user],
  ];
  const panes = {
    general: `
      <h3>${esc(t('sLanguage'))}</h3>
      <div class="langs">
        <button class="lang" data-lang="ar" aria-pressed="${s.language === 'ar'}" lang="ar" dir="rtl"><b>العربية</b><small>الواجهة من اليمين لليسار</small></button>
        <button class="lang" data-lang="en" aria-pressed="${s.language === 'en'}" lang="en" dir="ltr"><b>English</b><small>Left-to-right interface</small></button>
      </div>
      <h3>${esc(t('sAfterLaunch'))}</h3>
      <div class="choices">${choice('afterLaunch', 'tray', t('sAfterTray'), t('sAfterTrayHint'))}${choice('afterLaunch', 'minimize', t('sAfterMin'))}${choice('afterLaunch', 'close', t('sAfterClose'))}${choice('afterLaunch', 'none', t('sAfterNone'))}</div>
      <h3>${esc(t('sCloseButton'))}</h3>
      <div class="choices two">${choice('closeButton', 'tray', t('sCloseTray'))}${choice('closeButton', 'exit', t('sCloseExit'))}</div>`,
    startup: `
      <h3>${esc(t('sStartup'))}</h3>
      <div class="switches">
        ${toggle('startWithWindows', t('sWithWindows'), S.data.startWithWindows, t('sWithWindowsHint'))}
        ${toggle('startHidden', t('sStartHidden'), s.startHidden, t('sStartHiddenHint'), !S.data.startWithWindows)}
        ${toggle('rescanOnShow', t('sRescanOnShow'), s.rescanOnShow)}
      </div>`,
    display: `
      <h3>${esc(t('sTheme'))}</h3>
      <div class="themes">${THEMES.map(([id, bg, side, panel, fg, acc]) => `<button class="theme" data-theme-pick="${id}" aria-pressed="${(s.theme || 'majlis') === id}">
          <span class="mini ${id === 'system' ? 'split' : ''}" style="${bg ? `--t-bg:${bg};--t-side:${side};--t-panel:${panel};--t-fg:${fg};--t-acc:${acc}` : '--t-fg:#888'}"><span class="ms"><i></i><i></i><i></i></span><span class="mm"><i></i><i></i><i></i></span></span>
          <b>${esc(t('theme_' + id))}</b><small>${esc(t('theme_' + id + 'Hint'))}</small></button>`).join('')}</div>
      <h3>${esc(t('sizeLabel'))}</h3>
      <div class="choices three">${choice('cardSize', 's', t('sizeS'))}${choice('cardSize', 'm', t('sizeM'))}${choice('cardSize', 'l', t('sizeL'))}</div>
      <h3>${esc(t('sDisplay'))}</h3>
      <div class="switches">
        ${toggle('showEmptyLaunchers', t('sShowEmpty'), s.showEmptyLaunchers)}
        ${toggle('showNotInstalled', t('sShowNotInstalled'), s.showNotInstalled)}
        ${toggle('showHidden', t('sShowHidden'), s.showHidden)}
        ${toggle('rememberView', t('sRememberView'), s.rememberView)}
      </div>`,
    launchers: `
      <h3>${esc(t('sLaunchers'))}</h3><p class="phint">${esc(t('sLaunchersHint'))}</p>
      <div class="switches">${builtins.map((l) => `<label class="switch-row">
          <span class="lmark" style="--row-c:${esc(l.color)}">${glyph(l)}</span>
          <span class="ctext"><b>${esc(L(l))}</b><small>${l.installed ? esc(t('installedCount', l.games.length)) : esc(t('notInstalled'))}</small></span>
          ${l.customLogo ? `<button class="icon-btn sm" data-logo-reset="${esc(l.id)}" title="${esc(t('resetLogo'))}" aria-label="${esc(t('resetLogo'))}">${ICON.undo}</button>` : ''}
          <button class="icon-btn sm" data-logo="${esc(l.id)}" title="${esc(t('changeLogo'))}" aria-label="${esc(t('changeLogo'))}">${ICON.image}</button>
          <input type="checkbox" class="switch" data-launcher="${esc(l.id)}" ${s.disabledLaunchers.includes(l.id) ? '' : 'checked'}></label>`).join('')}</div>`,
    steam: `
      <h3>${esc(t('sSteam'))}</h3>
      <div class="switches">${toggle('confirmSteamSwitch', t('sConfirmSwitch'), s.confirmSteamSwitch, t('sConfirmSwitchHint'))}</div>`,
  };
  showDialog(`<div class="settings">
      <nav class="stabs" role="tablist">
        <h2>${esc(t('settings'))}</h2>
        ${tabs.map(([id, label, ic]) => `<button role="tab" data-tab="${id}" aria-selected="${tab === id}">${ic}<span>${esc(label)}</span></button>`).join('')}
        <span class="grow"></span>
        <span class="foot-meta">${esc(t('sVersion', S.data.version))}</span>
      </nav>
      <div class="spane" id="sbody" role="tabpanel">${panes[tab]}</div>
    </div>
    <footer><button class="btn ghost" data-act-d="datadir">${ICON.folder}${esc(t('sDataDir'))}</button><span class="grow"></span>
      <span class="saved" id="saved" aria-live="polite"></span><button class="btn primary" data-close>${esc(t('close'))}</button></footer>`, 'wide');
  const flash = () => { const el = $('#saved', dlg); if (!el) return; el.textContent = t('sSaved'); el.classList.add('on'); clearTimeout(flash.t); flash.t = setTimeout(() => el.classList.remove('on'), 1400); };
  $('#sbody', dlg).addEventListener('change', async (e) => {
    const el = e.target;
    if (el.type === 'radio') await saveSettings({ [el.name]: el.value });
    else if (el.dataset.launcher) {
      const set = new Set(settings().disabledLaunchers);
      el.checked ? set.delete(el.dataset.launcher) : set.add(el.dataset.launcher);
      await saveSettings({ disabledLaunchers: [...set] });
    } else if (el.dataset.key) {
      await saveSettings({ [el.dataset.key]: el.checked });
      if (el.dataset.key === 'startWithWindows') {
        const sh = $('[data-key="startHidden"]', dlg);
        sh.disabled = !el.checked;
        sh.closest('.switch-row').classList.toggle('disabled', !el.checked);
      }
    }
    flash();
    render(true);
  });
  dlg.querySelector('.settings').addEventListener('click', async (e) => {
    const tb = e.target.closest('[data-tab]');
    if (tb) return settingsDialog(tb.dataset.tab);
    const lg = e.target.closest('[data-logo], [data-logo-reset]');
    if (lg) {
      e.preventDefault(); // the button sits inside a <label>: do not flip the switch
      if (lg.dataset.logo) await pickLogo(lg.dataset.logo); else await resetLogo(lg.dataset.logoReset);
      return settingsDialog('launchers');
    }
    const tp = e.target.closest('[data-theme-pick]');
    if (tp) {
      await saveSettings({ theme: tp.dataset.themePick });
      applyTheme();
      settingsDialog('display');
      return flash();
    }
    const b = e.target.closest('[data-lang]');
    if (!b || b.dataset.lang === settings().language) return;
    await setLanguage(b.dataset.lang);
    settingsDialog('general');
    flash();
  });
  $('[data-close]', dlg).onclick = () => dlg.close();
  $('[data-act-d="datadir"]', dlg).onclick = () => call('openDataDir');
  dlg.querySelector(`[data-tab="${tab}"]`)?.focus({ focusVisible: false });
}

async function setLanguage(l) {
  await saveSettings({ language: l });
  applyState(S.data);
}

/* custom launcher editor */
const SWATCHES = ['#C9A36A', '#E9A23B', '#C0533F', '#8E5A9B', '#4C7BB8', '#3E9C8F', '#79B84E', '#B8B2A6'];

function launcherDialog(id) {
  const existing = id ? launcherById(id)?.custom : null;
  const c = existing ? JSON.parse(JSON.stringify(existing)) : { id: '', name: '', color: SWATCHES[0], exePath: null, exeArgs: null, logo: null, folders: [], recursive: false, games: [] };
  const imgUrl = (p) => `https://majlis.local/img?p=${encodeURIComponent(p)}`;
  const draw = () => {
    showDialog(`<header><h2>${esc(existing ? t('editLauncherT', existing.name) : t('newLauncherT'))}</h2></header>
      <div class="body">
        <div class="field"><label for="ln">${esc(t('lName'))}</label><input class="input" id="ln" value="${esc(c.name)}" placeholder="${esc(t('lNamePh'))}" maxlength="60"></div>
        <div class="field"><span class="lbl">${esc(t('lColor'))}</span><div class="swatches">${SWATCHES.map((s) => `<button class="swatch" data-sw="${s}" style="background:${s}" aria-label="${s}" aria-pressed="${c.color === s}"></button>`).join('')}</div></div>
        <div class="field"><span class="lbl">${esc(t('lLogo'))}</span><p class="hint">${esc(t('lLogoHint'))}</p>
          <div class="pathline"><span class="logo-prev" style="--row-c:${esc(c.color)}">${c.logo ? `<img src="${esc(imgUrl(c.logo))}" alt="">` : c.exePath ? `<img src="https://majlis.local/icon?src=${encodeURIComponent(c.exePath)}&i=0" alt="">` : esc((c.name.trim()[0] || '?').toUpperCase())}</span>
          <button class="btn" data-pick-logo>${ICON.image}${esc(t('lPickLogo'))}</button>${c.logo ? `<button class="btn ghost" data-clear-logo>${esc(t('lClear'))}</button>` : ''}</div></div>
        <div class="field"><span class="lbl">${esc(t('lProgram'))}</span><p class="hint">${esc(t('lProgramHint'))}</p>
          <div class="pathline"><span class="path" title="${esc(c.exePath || '')}">${esc(c.exePath || t('lNoProgram'))}</span>
          <button class="btn" data-pick-exe>${esc(t('lPickProgram'))}</button>${c.exePath ? `<button class="btn ghost" data-clear-exe>${esc(t('lClear'))}</button>` : ''}</div></div>
        <div class="field"><span class="lbl">${esc(t('lFolders'))}</span><p class="hint">${esc(t('lFoldersHint'))}</p>
          <div class="list">${c.folders.map((f, i) => `<div class="item"><span class="path" title="${esc(f)}">${esc(f)}</span><button class="btn ghost" data-rm-folder="${i}">${esc(t('lRemove'))}</button></div>`).join('')}</div>
          <div class="pathline"><button class="btn" data-add-folder>${ICON.folder}${esc(t('lAddFolder'))}</button>
          <label class="opt" style="padding:0 8px"><input type="checkbox" id="lrec" ${c.recursive ? 'checked' : ''}><span>${esc(t('lRecursive'))}</span></label></div></div>
        <div class="field"><span class="lbl">${esc(t('lGames'))}</span>
          <div class="list">${c.games.map((g, i) => `<div class="item"><input class="input" data-gname="${i}" value="${esc(g.name)}" placeholder="${esc(t('lGameNamePh'))}"><span class="path" title="${esc(g.target)}">${esc(g.target)}</span><button class="btn ghost" data-rm-game="${i}">${esc(t('lRemove'))}</button></div>`).join('')}</div>
          <button class="btn" data-add-game>${ICON.plus}${esc(t('lAddGame'))}</button></div>
      </div>
      <footer><button class="btn primary" data-save>${esc(t('lSave'))}</button><button class="btn ghost" data-no>${esc(t('cancel'))}</button>
        <span class="grow"></span>${existing ? `<button class="btn danger" data-del>${esc(t('lDelete'))}</button>` : ''}</footer>`);
    const keep = () => {
      c.name = $('#ln', dlg).value;
      c.recursive = $('#lrec', dlg).checked;
      dlg.querySelectorAll('[data-gname]').forEach((el) => { c.games[+el.dataset.gname].name = el.value; });
    };
    dlg.querySelector('.body').onclick = async (e) => {
      const b = e.target.closest('button');
      if (!b) return;
      keep();
      if (b.dataset.sw) { c.color = b.dataset.sw; return draw(); }
      if ('pickExe' in b.dataset) { const r = await call('pickFile', { kind: 'launcher' }); if (r) { c.exePath = r.path; if (!c.name.trim()) c.name = r.name; } return draw(); }
      if ('clearExe' in b.dataset) { c.exePath = null; return draw(); }
      if ('pickLogo' in b.dataset) { const r = await call('pickFile', { kind: 'image' }); if (r) c.logo = r.path; return draw(); }
      if ('clearLogo' in b.dataset) { c.logo = null; return draw(); }
      if ('addFolder' in b.dataset) { const r = await call('pickFolder'); if (r && !c.folders.includes(r.path)) c.folders.push(r.path); return draw(); }
      if (b.dataset.rmFolder) { c.folders.splice(+b.dataset.rmFolder, 1); return draw(); }
      if ('addGame' in b.dataset) { const r = await call('pickFile', { kind: 'game' }); if (r) c.games.push({ id: '', name: r.name, target: r.path, args: null }); return draw(); }
      if (b.dataset.rmGame) { c.games.splice(+b.dataset.rmGame, 1); return draw(); }
    };
    $('[data-no]', dlg).onclick = () => dlg.close();
    $('[data-save]', dlg).onclick = async () => {
      keep();
      if (!c.name.trim()) { toast(t('lNameMissing'), true); $('#ln', dlg).focus(); return; }
      const btn = $('[data-save]', dlg);
      btn.disabled = true;
      try {
        const r = await call('saveCustomLauncher', { launcher: c });
        dlg.close();
        S.view = r.id;
        applyState(r.state);
        toast(t('lSaved'));
      } catch (err) { btn.disabled = false; toast(t('error', err.message), true); }
    };
    const del = $('[data-del]', dlg);
    if (del) del.onclick = async () => {
      keep();
      const name = existing.name;
      if (!(await confirmDialog(t('lDeleteT', name), t('lDeleteP'), t('lDelete'), true))) return launcherDialog(id);
      try {
        const st = await call('deleteCustomLauncher', { id });
        S.view = 'all';
        applyState(st);
        toast(t('lDeleted'));
      } catch (err) { toast(t('error', err.message), true); }
    };
    if (!existing && !c.name) $('#ln', dlg).focus();
  };
  draw();
}

/* ---------------- events ---------------- */
document.addEventListener('click', (e) => {
  const inMenu = e.target.closest('#menu, .pop');
  if (!inMenu) closeMenu();
  const el = e.target.closest('[data-view], [data-act]');
  if (!el || el.closest('dialog')) return;
  if (el.dataset.view) return setView(el.dataset.view);
  const card = el.closest('.card');
  switch (el.dataset.act) {
    case 'launch': return launch(card.dataset.id);
    case 'install': return installGame(card.dataset.id);
    case 'inst': S.inst = el.dataset.v; return renderMain();
    case 'menu': { const r = el.getBoundingClientRect(); return openMenu(card.dataset.id, getLang() === 'ar' ? r.left : r.right - 230, r.bottom + 4); }
    case 'open-launcher': return openLauncher(el.dataset.id);
    case 'rescan': return rescan();
    case 'settings': return settingsDialog('general');
    case 'lang': return setLanguage(getLang() === 'ar' ? 'en' : 'ar');
    case 'add-launcher': return launcherDialog(null);
    case 'edit-launcher': return launcherDialog(el.dataset.id);
    case 'size': saveSettings({ cardSize: el.dataset.v }); return renderMain(true);
    case 'clear-search': S.query = ''; renderMain(); return $('#q')?.focus();
    case 'accounts': e.stopPropagation(); return openAccounts(el);
    case 'logo': return pickLogo(el.dataset.id);
  }
});

document.addEventListener('contextmenu', (e) => {
  e.preventDefault();
  const card = e.target.closest('.card');
  if (card) openMenu(card.dataset.id, e.clientX, e.clientY);
  else closeMenu();
});

document.addEventListener('change', (e) => {
  if (e.target.dataset?.act === 'sort') { saveSettings({ sort: e.target.value }); renderMain(); }
});

let qTimer;
document.addEventListener('input', (e) => {
  if (e.target.id !== 'q') return;
  S.query = e.target.value;
  clearTimeout(qTimer);
  qTimer = setTimeout(() => {
    const pos = e.target.selectionStart;
    renderMain();
    const q = $('#q');
    q.focus();
    q.setSelectionRange(pos, pos);
  }, 90);
});

document.addEventListener('keydown', (e) => {
  if (dlg.open) return;
  const typing = e.target.closest?.('input, textarea, select');
  if (e.key === 'Escape') {
    if (!$('#menu').hidden || popEl) { closeMenu(); return; }
    if (S.query) { S.query = ''; renderMain(); }
    return;
  }
  if ((e.ctrlKey && e.key.toLowerCase() === 'f') || (!typing && e.key === '/')) { e.preventDefault(); $('#q')?.focus(); return; }
  if (e.ctrlKey && e.key.toLowerCase() === 'r') { e.preventDefault(); rescan(); return; }
  if ((e.key === 'ContextMenu' || (e.shiftKey && e.key === 'F10')) && e.target.closest?.('.card')) {
    e.preventDefault();
    const r = e.target.getBoundingClientRect();
    openMenu(e.target.closest('.card').dataset.id, r.left + 20, r.top + 20);
    return;
  }
  if (!typing && !e.ctrlKey && !e.altKey && !e.metaKey && e.key.length === 1 && /\S/.test(e.key) && $('#menu').hidden) {
    const q = $('#q');
    if (q) { q.focus(); }
  }
  if (!$('#menu').hidden && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) {
    e.preventDefault();
    const items = [...$('#menu').querySelectorAll('button')];
    const i = items.indexOf(document.activeElement);
    items[(i + (e.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length]?.focus();
  }
});

window.addEventListener('blur', () => closeMenu());
window.addEventListener('resize', () => closeMenu());

on('state', (state) => applyState(state));
// Download progress: only the cards change, so typing in search is not disturbed.
on('progress', (list) => {
  for (const p of list || []) {
    const g = gameById(p.id);
    if (!g) continue;
    g.download = p.download;
    const el = document.querySelector(`.card[data-id="${CSS.escape(p.id)}"]`);
    if (!el) continue;
    const txt = el.querySelector('.dltext');
    if (txt) txt.textContent = dlText(p.download);
    const bar = el.querySelector('.meter i');
    if (bar) bar.style.width = Math.max(0, p.download || 0) + '%';
    el.querySelector('.meter')?.classList.toggle('indet', p.download < 0);
  }
});

/* hooks for automated screenshots */
window.majlisTest = {
  view: (v) => { S.view = v; S.query = ''; render(); if (launcherById(v)?.supportsAccounts) loadAccounts(); return true; },
  settings: (tab) => { settingsDialog(tab || 'general'); return true; },
  // Presses Install / Uninstall and the confirm button, like a person would; the result goes to the log.
  installClick: (id) => { setTimeout(() => $('#dlg [data-ok]')?.click(), 500); return installGame(id).then(() => call('log', { message: 'TEST install ' + JSON.stringify(gameById(id)) })); },
  uninstallClick: (id) => { setTimeout(() => $('#dlg [data-ok]')?.click(), 500); return uninstallGame(id).then(() => call('log', { message: 'TEST uninstall ' + JSON.stringify(gameById(id)) })); },
  log: (m) => { call('log', { message: 'TEST ' + m }); return true; },
  cardState: (id) => {
    const g = gameById(id), el = document.querySelector(`.card[data-id="${CSS.escape(id)}"]`);
    const card = !el ? 'none' : el.classList.contains('missing') ? 'missing' : el.classList.contains('dl') ? 'dl:' + (el.querySelector('.dltext')?.textContent || '') : 'installed';
    return { installed: g?.installed, download: g?.download ?? null, card };
  },
  watch: (id) => {
    let last = '';
    new MutationObserver((ms) => { for (const m of ms) for (const n of m.addedNodes) call('log', { message: 'TEST toast ' + (n.classList.contains('err') ? 'ERROR ' : '') + n.textContent }); })
      .observe($('#toasts'), { childList: true });
    setInterval(() => {
      document.querySelector(`.card[data-id="${CSS.escape(id)}"]`)?.scrollIntoView({ block: 'center' });
      const s = JSON.stringify(majlisTest.cardState(id));
      if (s !== last) { last = s; call('log', { message: 'TEST state ' + s }); }
    }, 1000);
    return true;
  },
  inst: (v) => { S.inst = v; renderMain(); return document.querySelectorAll('.card').length; },
  fakeDownload: (i = 0, pct = 37) => { const c = document.querySelectorAll('.card')[i]; const g = c && gameById(c.dataset.id); if (!g) return false; g.download = pct; g.installed = false; renderMain(true); return g.name; },
  theme: async (id) => { await saveSettings({ theme: id }); applyTheme(); render(true); return resolvedTheme(); },
  editor: (id) => { launcherDialog(id || null); return true; },
  menu: (i = 0) => { const c = document.querySelectorAll('.card')[i]; if (!c) return false; const r = c.getBoundingClientRect(); openMenu(c.dataset.id, r.left + 40, r.top + 60); return true; },
  accounts: async () => { const b = document.querySelector('[data-act="accounts"]'); if (!b) return false; await openAccounts(b); return true; },
  search: (q) => { S.query = q; renderMain(); return true; },
  lang: async (l) => { await setLanguage(l); return true; },
  call: async (cmd, args) => { const r = await call(cmd, args); const st = r?.state || (r?.launchers && r?.settings ? r : null); if (st) applyState(st); return r; },
  // Show the hero + logo art by pretending the first n games of a launcher have no portrait cover.
  logoArt: (lid, n = 5) => { launcherById(lid).games.slice(0, n).forEach((g) => { g.cover = null; g.coverRemote = null; }); render(); return true; },
  state: () => ({ view: S.view, launchers: S.data.launchers.map((l) => [l.id, l.games.length]) }),
};

/* ---------------- boot ---------------- */
(async function boot() {
  if (!wv) { mock = await import('./mock.js'); }
  const state = await call('getState');
  const s = state.settings;
  if (s.rememberView && s.lastView) S.view = s.lastView;
  applyState(state);
  if (launcherById(S.view)?.supportsAccounts) loadAccounts();
  // Loading accounts whenever the Steam page is opened keeps the chip current.
  document.addEventListener('click', (e) => {
    const v = e.target.closest('[data-view]')?.dataset.view;
    if (v && launcherById(v)?.supportsAccounts) loadAccounts();
  });
  call('ready');
})();
