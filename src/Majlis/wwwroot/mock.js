// Stand-in for the Windows host, used only when the page is opened in a normal browser (design work and tests).
const cdn = (id) => `https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/${id}/library_600x900.jpg`;
const steam = [
  [1174180, 'Red Dead Redemption 2'], [1938090, 'Call of DutyÂ®'], [1458140, 'Pacific Drive'], [2406770, 'Bodycam'],
  [3008130, 'Dying Light: The Beast'], [105600, 'Terraria'], [1281930, 'tModLoader'], [1422450, 'Deadlock'],
  [383870, 'Firewatch'], [413150, 'Stardew Valley'], [3808690, 'Pathogenic'],
].map(([id, name]) => ({ id: 'steam:' + id, launcherId: 'steam', name, originalName: name, coverRemote: cdn(id), favorite: id === 383870, hidden: false, lastPlayed: id === 413150 ? Date.now() - 86400e3 * 2 : 0, playCount: id === 413150 ? 3 : 0, hasFolder: true, hasStore: true, dedupeKey: 'steam:' + id }));

const custom = ['PCSX2', 'RPCS3', 'shadPS4', 'Forza Horizon 6', 'The Legend of Zelda  Breath of the Wild', 'Uncharted The Nathan Drake Collection']
  .map((name, i) => ({ id: 'c-desk:' + i, launcherId: 'c-desk', name, originalName: name, favorite: false, hidden: false, lastPlayed: 0, playCount: 0, hasFolder: true, hasStore: false }));

const state = {
  version: '1.0.0',
  startWithWindows: false,
  dataDir: 'C:\\Users\\you\\AppData\\Roaming\\Majlis',
  settings: {
    afterLaunch: 'tray', closeButton: 'tray', startWithWindows: false, startHidden: true, language: 'ar', cardSize: 'm', sort: 'name',
    showEmptyLaunchers: true, showNotInstalled: false, showHidden: false, confirmSteamSwitch: true, rescanOnShow: true, rememberView: true,
    disabledLaunchers: [], launcherOrder: [],
  },
  launchers: [
    { id: 'steam', nameAr: 'Ø³ØªÙŠÙ…', nameEn: 'Steam', color: '#6FA3CF', kind: 'builtin', installed: true, canOpen: true, supportsAccounts: true, warnings: [], games: steam },
    { id: 'epic', nameAr: 'Ø¥Ø¨ÙŠÙƒ Ù‚ÙŠÙ…Ø²', nameEn: 'Epic Games', color: '#D8D2C6', kind: 'builtin', installed: true, canOpen: true, warnings: [], games: [] },
    { id: 'xbox', nameAr: 'Ø¥ÙƒØ³ Ø¨ÙˆÙƒØ³', nameEn: 'Xbox', color: '#79B84E', kind: 'builtin', installed: true, canOpen: true, warnings: [], games: [] },
    { id: 'riot', nameAr: 'Ø±Ø§ÙŠÙˆØª', nameEn: 'Riot Games', color: '#E04A4F', kind: 'builtin', installed: true, canOpen: true, warnings: [], games: [
      { id: 'riot:league_of_legends', launcherId: 'riot', name: 'League of Legends', originalName: 'League of Legends', favorite: true, hidden: false, lastPlayed: Date.now() - 3600e3, playCount: 9, hasFolder: true, hasStore: false },
      { id: 'riot:teamfighttactics', launcherId: 'riot', name: 'Teamfight Tactics', originalName: 'Teamfight Tactics', favorite: false, hidden: false, lastPlayed: 0, playCount: 0, hasFolder: true, hasStore: false },
    ] },
    { id: 'rockstar', nameAr: 'Ø±ÙˆÙƒØ³ØªØ§Ø±', nameEn: 'Rockstar Games', color: '#E9B949', kind: 'builtin', installed: true, canOpen: true, warnings: [], games: [] },
    { id: 'ea', nameAr: 'Ø¥ÙŠ Ø¥ÙŠÙ‡', nameEn: 'EA app', color: '#E0574F', kind: 'builtin', installed: false, canOpen: false, warnings: [], games: [] },
    { id: 'c-desk', nameAr: 'Ø£Ù„Ø¹Ø§Ø¨ Ø³Ø·Ø­ Ø§Ù„Ù…ÙƒØªØ¨', nameEn: 'Ø£Ù„Ø¹Ø§Ø¨ Ø³Ø·Ø­ Ø§Ù„Ù…ÙƒØªØ¨', color: '#C9A36A', kind: 'custom', installed: true, canOpen: false, warnings: [], games: custom,
      custom: { id: 'c-desk', name: 'Ø£Ù„Ø¹Ø§Ø¨ Ø³Ø·Ø­ Ø§Ù„Ù…ÙƒØªØ¨', color: '#C9A36A', exePath: null, folders: ['C:\\Users\\you\\Desktop\\Ø£Ù„Ø¹Ø§Ø¨'], recursive: false, games: [] } },
  ],
};

const accounts = [
  { steamId: '1', accountName: 'player_main', personaName: 'Player', rememberPassword: true, current: true, avatar: null },
  { steamId: '2', accountName: 'player_alt', personaName: 'Player 2', rememberPassword: true, current: false, avatar: null },
  { steamId: '3', accountName: 'family01', personaName: 'Family', rememberPassword: false, current: false, avatar: null },
];

const find = (id) => state.launchers.flatMap((l) => l.games).find((g) => g.id === id);
const wait = (ms) => new Promise((r) => setTimeout(r, ms));

export async function call(cmd, a) {
  await wait(30);
  switch (cmd) {
    case 'getState': case 'rescan': return structuredClone(state);
    case 'launchGame': { const g = find(a.id); g.lastPlayed = Date.now(); g.playCount++; return { name: g.name }; }
    case 'setMeta': { const g = find(a.id); if ('favorite' in a) g.favorite = a.favorite; if ('hidden' in a) g.hidden = a.hidden; if (a.resetName) g.name = g.originalName; else if ('name' in a) g.name = a.name || g.originalName; return null; }
    case 'saveSettings': { for (const [k, v] of Object.entries(a)) if (k === 'startWithWindows') state.startWithWindows = v; else state.settings[k] = v; return { settings: state.settings, startWithWindows: state.startWithWindows }; }
    case 'steamAccounts': return structuredClone(accounts);
    case 'steamSwitch': accounts.forEach((x) => { x.current = x.accountName === a.account; }); await wait(600); return null;
    case 'pickFolder': return { path: 'C:\\Games\\Emulators' };
    case 'pickFile': return { path: 'C:\\Games\\Emulators\\Dolphin.exe', name: 'Dolphin' };
    case 'saveCustomLauncher': {
      const c = a.launcher;
      if (!c.id) c.id = 'c-' + Math.random().toString(16).slice(2, 10);
      const existing = state.launchers.find((l) => l.id === c.id);
      const l = existing || { id: c.id, kind: 'custom', installed: true, warnings: [], games: [] };
      Object.assign(l, { nameAr: c.name, nameEn: c.name, color: c.color, canOpen: !!c.exePath, custom: c });
      l.games = c.games.map((g, i) => ({ id: `${c.id}:m:${i}`, launcherId: c.id, name: g.name, originalName: g.name, favorite: false, hidden: false, lastPlayed: 0, playCount: 0, hasFolder: true, hasStore: false }));
      if (!existing) state.launchers.push(l);
      return { id: c.id, state: structuredClone(state) };
    }
    case 'deleteCustomLauncher': state.launchers = state.launchers.filter((l) => l.id !== a.id); return structuredClone(state);
    default: return null;
  }
}
