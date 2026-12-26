/* Sprint Engine UI logic. The HTML/CSS layout is locked; this script only fills it with real data from the C# bridge. */
(function () {
  'use strict';

  var bridge = window.chrome && window.chrome.webview ? window.chrome.webview : null;
  var pending = {};
  var reqSeq = 0;

  var state = {
    ready: false,
    installed: false,
    running: false,
    installing: false,
    phase: 'idle',
    packName: 'PvP Practice',
    packVersion: '7.5.8',
    mcVersion: '1.21.11',
    fabricVersion: '0.20.1',
    gameDir: '',
    accounts: [],
    settings: {
      ramGb: 4, ramAuto: true, fullscreen: false, resWidth: 1280, resHeight: 720,
      launchBehavior: 'minimize',     simDownloads: 8, customCursor: true, hideCharacter: false,
      preferredBrowser: 'chrome', selectedBg: 'arena', bgStyleMode: 'adaptive', hasCustomBg: false, tutorialDone: true
    },
    mods: [], coreFiles: 0,
    activeKey: '',
    activeTab: 'play',
    rightPrimary: 'leaderboard',
    rightTab: 'primary',
    lbFilter: 'overall',
    lbCache: {},
    lbPending: {},
    friendsTab: 'list',
    friends: [],
    friendRequests: [],
    friendsMessage: '',
    friendsLoadedFor: ''
    ,
    onlyInstalledMods: false,
    modCategory: 'mods',
    modQuery: '',
    modSearchTimer: null,
    modsRequestSeq: 0,
    modsCore: [],
    modsExtra: [],
    modsResults: [],
    modsLoading: false,
    modsSearchError: '',
    modsTotalHits: 0,
    modsHasMore: false,
    modsLoadingMore: false,
    modBusy: {},
    modCancelRequested: {},
    activeModDetail: null,
    modDetailSeq: 0,
    looksSubTab: 'skins',
    looksMode: 'discover',
    looksStyleFilter: 'All',
    looksVisibleSkins: 20,
    skinFilterQuery: '',
    capeFilterQuery: '',
    looksAnimMode: 'idle',
    savedSkins: [],
    savedCapes: [],
    looksSkinPreviewUrl: '',
    looksCapePreviewUrl: '',
    looksPreviewApply: null,
    looksFacingBack: false,
    looksSearchSeq: 0,
    launchSeconds: 0,
    timerHandle: null,
    runningPhaseLabel: 'Launching...',
    tourStep: -1,
    tourDoneSent: false,
    dropdownOpen: false,
    dropdownView: 'main',
    packStep: 'Looking for modpack updates...',
    packDoneCount: 0,
    packPct: 0,
    packMinimized: false,
    installPulseTimer: null,
    launching: false,
    launchStep: 'Preparing launch...',
    launchPct: 0,
    google: null,
    toastTimer: null
  };

  // ------------------------------------------------------------------ helpers

  function $(id) { return document.getElementById(id); }

  function esc(s) {
    return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
  }

  function fmtNum(n) {
    return Number(n || 0).toLocaleString('en-US');
  }

  function formatTimer(sec) {
    var h = Math.floor(sec / 3600);
    return (h ? h + ':' : '') + String(Math.floor(sec / 60) % 60).padStart(2, '0') + ':' + String(sec % 60).padStart(2, '0');
  }

  function playTimeText(sec) {
    if (!(sec >= 60)) return '';
    return ' &bull; ' + (sec < 3600 ? Math.floor(sec / 60) + ' min' : Math.floor(sec / 3600) + ' h') + ' played';
  }

  function showToast(msg, isError) {
    var el = $('toast');
    if (!el) return;
    var text = String(msg == null ? '' : msg);
    if (!text) return;
    $('toastMsg').textContent = text;
    el.style.borderColor = isError ? 'rgba(255, 51, 72, 0.85)' : 'rgba(255, 51, 72, 0.45)';
    el.classList.remove('hidden');
    clearTimeout(state.toastTimer);
    state.toastTimer = setTimeout(function () { el.classList.add('hidden'); }, isError ? 5200 : 3200);
  }

  function send(action, data, timeoutMs) {
    return new Promise(function (resolve, reject) {
      if (!bridge) { reject(new Error('Launcher bridge is not available.')); return; }
      var reqId = 'r' + (++reqSeq);
      var timer = setTimeout(function () {
        if (pending[reqId]) { delete pending[reqId]; reject(new Error('The launcher did not answer in time.')); }
      }, timeoutMs || 90000);
      pending[reqId] = {
        resolve: function (v) { clearTimeout(timer); resolve(v); },
        reject: function (e) { clearTimeout(timer); reject(e); }
      };
      bridge.postMessage({ action: action, reqId: reqId, data: data || {} });
    });
  }

  function getActiveAccount() {
    for (var i = 0; i < state.accounts.length; i++) if (state.accounts[i].active) return state.accounts[i];
    return state.accounts[0] || null;
  }

  // ------------------------------------------------------------------ skins / capes / skinview3d

  // Legacy shaded preset palettes (kept so accounts on an old preset still render).
  var legacySkinPalettes = [
    { id: 'crimson', name: 'Default skin', tag: 'Default', torso: '#e5394f', accent: '#0b0f19' },
    { id: 'obsidian', name: 'Obsidian Knight', tag: 'PvP Pack', torso: '#1e2436', accent: '#e5394f' },
    { id: 'cobalt', name: 'Cobalt Striker', tag: 'PvP Pack', torso: '#2563eb', accent: '#0f172a' },
    { id: 'emerald', name: 'Emerald Phantom', tag: 'PvP Pack', torso: '#2fc96b', accent: '#064e3b' },
    { id: 'solar', name: 'Solar Blade', tag: 'Season 1', torso: '#f59e0b', accent: '#451a03' },
    { id: 'frost', name: 'Frost Wraith', tag: 'PvP Pack', torso: '#38bdf8', accent: '#0c4a6e' }
  ];

  // Skin gallery. Each player is found by UUID, so the skin and the in-game name stay right after a rename.
  // known: the name of the channel, where it is not the in-game name.
  var skinPresets = [
    { ign: 'Technoblade', tag: 'PvP Legend', uuid: 'b876ec32e396476ba1158438d83c67d4' },
    { ign: 'ClownPierce', tag: 'PvP Legend', uuid: '9eec2157c0cb484698c2fd1a7cd2b88f' },
    { ign: 'Marlowww', tag: 'MCTiers', uuid: 'd219c8eed32e4da2b22e0aa69d36c88a', known: 'Marlow' },
    { ign: 'Dream', tag: 'Popular', uuid: 'ec70bcaf702f4bb8b48d276fa52a780c' },
    { ign: 'ProtonSir', tag: 'PvP Practice', uuid: '' },
    { ign: 'JumperWho', tag: 'PvP', uuid: '41251c16bbf74ef1a1818bd5c6fc9a1d' },
    { ign: 'FireBreathMan', tag: 'PvP', uuid: 'c3ef41ce0da54a23ae9484305de8d99b' },
    { ign: 'fruitberries', tag: 'PvP', uuid: '4d2eb01544af45ae9a2ca6a7bcbae7a4' },
    { ign: 'Purpled', tag: 'PvP', uuid: '1218cdf352bd4e18ba24d4b202ec85f3' },
    { ign: 'Illumina', tag: 'PvP', uuid: '46405168e9ce40a099a40b989a912c77' },
    { ign: 'TapL', tag: 'PvP', uuid: '2e12870c08ec4337bc2e8fbf54e79853' },
    { ign: 'Feinberg', tag: 'MCTiers', uuid: '9a8e24df4c8549d696a6951da84fa5c4' },
    { ign: 'BajanCanadian', tag: 'Classic', uuid: '91b4b2d607ae47bba66f13c28c3d1842' },
    { ign: 'GeorgeNotFound', tag: 'Popular', uuid: 'bd3dd5a404384699b2fd36f518154b41' },
    { ign: 'Sapnap', tag: 'Popular', uuid: 'c66f7c8aed0c446990b0421d8ff7ca49' },
    { ign: 'PhilzA', tag: 'Classic', uuid: 'f327197be9dd449182cd6cef1d59346e' },
    { ign: 'CaptainSparklez', tag: 'Classic', uuid: '5f820c3958834392b1743125ac05e38c' },
    { ign: 'FlameFrags', tag: 'MCTiers', uuid: '8ff756646afd4b6f96775d8120943f10' },
    { ign: 'Wemmbu', tag: 'PvP', uuid: '8af6c50833d54861b5c2dce1c16c6fae' },
    { ign: 'rekrap2', tag: 'Popular', uuid: '8fc93aecda5b4f699cf76694116eaf11' },
    { ign: 'ParrotX2', tag: 'Popular', uuid: 'b3a16c940898417ea6e5ffc2ed411dfb' },
    { ign: 'SpokeIsHere', tag: 'Popular', uuid: '734abedf785e4424a42b32f953c3c78d' },
    { ign: 'BranzyCraft', tag: 'PvP', uuid: 'd6b6744e5b764cc9b0b826bade2a421f', known: 'Branzy' },
    { ign: 'Vitalasy', tag: 'PvP', uuid: '25e557ebb9d6482b9a909dea32f84112' },
    { ign: 'Ashswag', tag: 'PvP', uuid: '773c61f097414e9490e3bf4344566ee6' },
    { ign: 'ManePear', tag: 'MCTiers', uuid: 'b01d1c8d4c5d4a4f9592fd082bd8f5b1' },
    { ign: 'minemanner', tag: 'MCTiers', uuid: '061575836bc64e4fa2a9c8ae99d29ca0' },
    { ign: 'Stimpy', tag: 'PvP Legend', uuid: '7711c2b0fb594b52ae8e12874e171de3' },
    { ign: 'Huahwi', tag: 'PvP Legend', uuid: '70a433ce7af940389122bf233ef761a5' },
    { ign: 'DanTDM', tag: 'Classic', uuid: '77cc85ae388a46eca5359e2ffef71b29' },
    { ign: 'stampylonghead', tag: 'Classic', uuid: '5188578cae78476e9bf3e930f7b49efb', known: 'Stampy' },
    { ign: 'Skeppy', tag: 'Popular', uuid: '8e176c5ac26d4c148efe77b598b8b3ea' },
    { ign: 'BadBoyHalo', tag: 'Popular', uuid: '26bdff37fec848f1980f66bf69ee751c' },
    { ign: 'TommyInnit', tag: 'Popular', uuid: 'e80e8194323e414298515e1bcb8a3508' },
    { ign: 'Tubbo_', tag: 'Popular', uuid: '06f7cd124f00434285f6956b1ca48d38', known: 'Tubbo' },
    { ign: 'Ranboo', tag: 'Popular', uuid: '284770fdd01a4507a0c947300c7d2b57' },
    { ign: 'WilburSoot', tag: 'Popular', uuid: 'd6ebd3e3c0ef4e5a80db6ee537115a17' },
    { ign: 'Quackity', tag: 'Popular', uuid: '26dd0066650149e891b5febedde19041' },
    { ign: 'Fundy', tag: 'Popular', uuid: 'ee72206bdc8e4f09aa106911ecd8a299' },
    { ign: 'Punz', tag: 'PvP', uuid: 'c30ecb029c1342d28c08984f1acbd8bf' },
    { ign: 'Antfrost', tag: 'PvP', uuid: '0a28b1829fb34d6ebd96fabd2fe6648a' },
    { ign: 'Wallibear', tag: 'PvP', uuid: '0f102fc922654de2b9391172cd942e39' },
    { ign: 'hannahxxrose', tag: 'PvP', uuid: '5237b4b75eed421da43f0e4968e69207' },
    { ign: 'gamerboy80', tag: 'PvP Legend', uuid: '24c182c6716b47c68f60a1be9045c449' },
    { ign: 'Astelic', tag: 'PvP', uuid: 'c116fcd8d9934a80a106b6ab91c401c6' },
    { ign: 'SammyGreen', tag: 'PvP', uuid: '0e109299164e431bb675e91932bd0798' },
    { ign: 'bombies', tag: 'PvP', uuid: 'e0f09cca449046aa9c953121c9a2adb6' },
    { ign: 'Kierrrr', tag: 'Popular', uuid: '5c22897fd31e4aa49c97a3ef0b5e0008', known: 'Kier' },
    { ign: 'Its_Dev_', tag: 'Popular', uuid: '60d988de3e76465a9802b4a7bb9a970a', known: 'Dev' },
    { ign: 'Wisp', tag: 'PvP', uuid: '5529ca0671ce49369c485cd0e55ed3b6' },
    { ign: 'xNestorio', tag: 'PvP Legend', uuid: '4d2ec0c2f6bc4b6fa2f7b23e8c6ad8d9' },
    { ign: 'PrestonPlayz', tag: 'Classic', uuid: '2fcddcb17ffa4518be635e7a78c535e1' },
    { ign: 'Lachlan', tag: 'Classic', uuid: '35adba03b157495cbe1649f17d627ab0' },
    { ign: 'MumboJumbo', tag: 'Classic', uuid: 'c7da90d56a054217b94a7d427cbbcad8' },
    { ign: 'Grian', tag: 'Classic', uuid: '5f8eb73b25be4c5aa50fd27d65e30ca0' },
    { ign: 'Etho', tag: 'Classic', uuid: '93b459bece4f4700b457c1aa91b3b687', known: 'EthosLab' },
    { ign: 'SSundee', tag: 'Classic', uuid: '6072021ca6c5480584a0e41d497ba7a7' },
    { ign: 'JeromeASF', tag: 'Classic', uuid: '135602356e7f47a29ff1ef7b39067185' },
    { ign: 'SkythekidRS', tag: 'Classic', uuid: '365bfa21803249ee9b634fe890c9d43f', known: 'SkyDoesMC' },
    { ign: 'YesSmartyPie', tag: 'Indian', uuid: '1559e2d9fa794cb2b4c9e70b532b8538', kw: 'smarty pie himlands india' },
    { ign: 'NotGamerFleet', tag: 'Indian', uuid: '7cd979e5263d4a3c899afd5252f6d82a', known: 'GamerFleet', kw: 'gamerfleet notgamerfleet anshu bisht herobrine smp india' },
    { ign: 'SenpaiSpider', tag: 'Indian', uuid: '2d1d1e40d88e4631accc987618405012', kw: 'senpai spider pvp india' },
    { ign: 'Nizgamer25', tag: 'Indian', uuid: '2b1dfc1711954efba65dcfe986173ed4', known: 'NizGamer', kw: 'niz gamer nizgamer25 pvp india' },
    { ign: '1PSD1', tag: 'Indian', uuid: '637ecbe711ce4d8689c0103d64a3d691', known: 'PSD1', kw: '1psd1 psd1 lifesteal pvp india' },
    { ign: 'ezio18rip', tag: 'Indian', uuid: '1cffb40cbd344908bd4d12148e2be10c', kw: 'ezio himlands india' },
    { ign: 'NotStevee', tag: 'Indian', uuid: 'df08df68b47b4b799ca5461b410de5e1', kw: 'not stevee pvp india' },
    { ign: 'NotRexy_', tag: 'Indian', uuid: '071469b570ad43cb9c3e95342b8ba17c', known: 'NotRexy', kw: 'not rexy pvp india' }
  ];

  // Real cape library: every cape is drawn as pixel art (64x32 texture + 10x16 preview).
  var capePresets = [
    { id: 'migrator', name: 'Migrator', tag: 'Mojang' },
    { id: 'anniversary15', name: '15th Anniversary', tag: 'Mojang' },
    { id: 'cherry', name: 'Cherry Blossom', tag: 'Season' },
    { id: 'purpleheart', name: 'Purple Heart', tag: 'Ranked' },
    { id: 'twitch', name: 'Twitch', tag: 'Creator' },
    { id: 'tiktok', name: 'TikTok', tag: 'Creator' },
    { id: 'vanilla', name: 'Vanilla', tag: 'Classic' },
    { id: 'minecon', name: 'Minecon Crimson', tag: 'Event' },
    { id: 'minecon2011', name: 'Minecon 2011', tag: 'Minecon' },
    { id: 'minecon2012', name: 'Minecon 2012', tag: 'Minecon' },
    { id: 'minecon2013', name: 'Minecon 2013', tag: 'Minecon' },
    { id: 'minecon2015', name: 'Minecon 2015', tag: 'Minecon' },
    { id: 'minecon2016', name: 'Minecon 2016', tag: 'Minecon' },
    { id: 'mcc15', name: 'MCC 15th Year', tag: 'Event' },
    { id: 'mojangoffice', name: 'Mojang Office', tag: 'Mojang' },
    { id: 'menace', name: 'Menace', tag: 'Event' },
    { id: 'home', name: 'Home', tag: 'Event' },
    { id: 'pan', name: 'Pan Cape', tag: 'Mojang' },
    { id: 'common', name: 'Common Cape', tag: 'Mojang' },
    { id: 'copper', name: 'Copper Cape', tag: 'Mojang' },
    { id: 'cobalt', name: 'Cobalt', tag: 'Rare' },
    { id: 'obsidian', name: 'Obsidian Crown', tag: 'Season 1' },
    { id: 'gold', name: 'HT1 Gold', tag: 'Ranked' },
    { id: 'crystal', name: 'End Crystal', tag: 'Crystal' },
    { id: 'none', name: 'No Cape', tag: 'Clean' }
  ];

  var presetSkinUrls = {};
  var presetCapeUrls = {};
  var snapshotCache = {};
  var snapshotPending = {};

  function shadeHex(hex, f) {
    var h = String(hex || '#888888').replace('#', '');
    if (h.length === 3) h = h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
    var r = parseInt(h.slice(0, 2), 16), g = parseInt(h.slice(2, 4), 16), b = parseInt(h.slice(4, 6), 16);
    function c(v) { return Math.max(0, Math.min(255, Math.round(f >= 1 ? v + (255 - v) * (f - 1) : v * f))); }
    return 'rgb(' + c(r) + ',' + c(g) + ',' + c(b) + ')';
  }

  // Shaded Minecraft 1.8+ (64x64) preset skin. The canvas starts transparent and only the
  // valid base UV faces are painted, so the 2nd overlay layer (hat, jacket, sleeves, pants)
  // stays empty and the skinview3d model keeps its real 3D shape.
  function makePresetSkinUrl(preset, hair) {
    var key = preset.id + '|' + (hair || '');
    if (presetSkinUrls[key]) return presetSkinUrls[key];
    var c = document.createElement('canvas');
    c.width = 64; c.height = 64;
    var g = c.getContext('2d', { willReadFrequently: true });
    g.clearRect(0, 0, 64, 64);
    var torso = preset.torso, accent = preset.accent, hairColor = hair || '#4a3222';
    var skin = '#c9906f', skinLight = shadeHex(skin, 1.14), skinDark = shadeHex(skin, 0.84), skinDeep = shadeHex(skin, 0.72);
    var pants = '#1b2233', pantsDark = shadeHex(pants, 0.78), shoe = '#0b0f18';

    // ----- HEAD base (0,0..32,16): top 8,0 | bottom 16,0 | right 0,8 | front 8,8 | left 16,8 | back 24,8 (8x8 each)
    g.fillStyle = skin; g.fillRect(8, 0, 8, 8); g.fillRect(16, 0, 8, 8); g.fillRect(0, 8, 32, 8);
    // top: hair with a lighter crown
    g.fillStyle = hairColor; g.fillRect(8, 0, 8, 8);
    g.fillStyle = shadeHex(hairColor, 1.25); g.fillRect(10, 1, 4, 3);
    g.fillStyle = shadeHex(hairColor, 0.8); g.fillRect(8, 6, 8, 2);
    // right (0,8) and left (16,8): hair on top rows, shaded skin below
    g.fillStyle = hairColor; g.fillRect(0, 8, 8, 3); g.fillRect(16, 8, 8, 3);
    g.fillStyle = shadeHex(hairColor, 0.82); g.fillRect(0, 10, 8, 1); g.fillRect(16, 10, 8, 1);
    g.fillStyle = skinDark; g.fillRect(0, 11, 8, 5); g.fillRect(16, 11, 8, 5);
    g.fillStyle = skin; g.fillRect(2, 12, 4, 3); g.fillRect(18, 12, 4, 3);
    // back (24,8): full hair with shading
    g.fillStyle = hairColor; g.fillRect(24, 8, 8, 8);
    g.fillStyle = shadeHex(hairColor, 0.82); g.fillRect(24, 13, 8, 3);
    // front face (8,8): fringe, eyes, nose, mouth
    g.fillStyle = skin; g.fillRect(8, 8, 8, 8);
    g.fillStyle = hairColor; g.fillRect(8, 8, 8, 2); g.fillRect(8, 10, 1, 1); g.fillRect(15, 10, 1, 1);
    g.fillStyle = skinLight; g.fillRect(9, 10, 6, 1);
    g.fillStyle = '#ffffff'; g.fillRect(9, 11, 2, 1); g.fillRect(13, 11, 2, 1);
    g.fillStyle = '#2563eb'; g.fillRect(10, 11, 1, 1); g.fillRect(14, 11, 1, 1);
    g.fillStyle = skinDeep; g.fillRect(11, 12, 2, 1); g.fillRect(10, 13, 4, 1);
    g.fillStyle = skinDark; g.fillRect(8, 15, 8, 1); g.fillRect(8, 14, 1, 1); g.fillRect(15, 14, 1, 1);

    // ----- BODY base (16,16..40,32): top 20,16 | bottom 28,16 | right 16,20 | front 20,20 | left 28,20 | back 32,20
    g.fillStyle = torso; g.fillRect(16, 16, 24, 16);
    g.fillStyle = shadeHex(torso, 1.2); g.fillRect(20, 16, 8, 4);   // shoulders (top)
    g.fillStyle = shadeHex(torso, 0.6); g.fillRect(28, 16, 8, 4);   // bottom
    g.fillStyle = shadeHex(torso, 0.78); g.fillRect(16, 20, 4, 12); // right side
    g.fillStyle = shadeHex(torso, 0.88); g.fillRect(28, 20, 4, 12); // left side
    g.fillStyle = shadeHex(torso, 0.72); g.fillRect(32, 20, 8, 12); // back
    g.fillStyle = shadeHex(torso, 0.62); g.fillRect(34, 21, 4, 4);  // hood on the back
    g.fillStyle = torso; g.fillRect(20, 20, 8, 12);                  // front
    g.fillStyle = shadeHex(torso, 1.28); g.fillRect(20, 20, 8, 2);  // collar highlight
    g.fillStyle = shadeHex(torso, 0.66); g.fillRect(21, 22, 2, 1); g.fillRect(25, 22, 2, 1); // collar folds
    g.fillStyle = accent; g.fillRect(23, 21, 2, 11);                 // zipper
    g.fillStyle = shadeHex(accent, 1.35); g.fillRect(23, 23, 2, 1); g.fillRect(23, 27, 2, 1); // zipper teeth
    g.fillStyle = accent; g.fillRect(26, 23, 2, 2);                  // chest emblem
    g.fillStyle = shadeHex(torso, 0.7); g.fillRect(21, 28, 6, 3);   // kangaroo pocket
    g.fillStyle = shadeHex(torso, 0.6); g.fillRect(21, 29, 6, 1);
    g.fillStyle = shadeHex(torso, 1.3); g.fillRect(20, 31, 8, 1);   // hem

    // ----- RIGHT ARM base (40,16..56,32): top 44,16 | bottom 48,16 | right 40,20 | front 44,20 | left 48,20 | back 52,20 (4x12)
    g.fillStyle = torso; g.fillRect(40, 16, 16, 16);
    g.fillStyle = shadeHex(torso, 1.2); g.fillRect(44, 16, 4, 4);
    g.fillStyle = shadeHex(torso, 0.6); g.fillRect(48, 16, 4, 4);
    g.fillStyle = shadeHex(torso, 0.76); g.fillRect(40, 20, 4, 12);
    g.fillStyle = torso; g.fillRect(44, 20, 4, 12);
    g.fillStyle = shadeHex(torso, 0.72); g.fillRect(48, 20, 4, 12);
    g.fillStyle = shadeHex(torso, 0.84); g.fillRect(52, 20, 4, 12);
    g.fillStyle = shadeHex(torso, 0.62); g.fillRect(40, 28, 16, 1);  // cuff shadow
    g.fillStyle = skinDark; g.fillRect(40, 29, 4, 3);
    g.fillStyle = skin; g.fillRect(44, 29, 4, 3);
    g.fillStyle = skinDark; g.fillRect(48, 29, 4, 3); g.fillRect(52, 29, 4, 3);
    g.fillStyle = skinLight; g.fillRect(44, 29, 4, 1);
    g.fillStyle = skinDeep; g.fillRect(45, 31, 1, 1); g.fillRect(47, 31, 1, 1);

    // ----- LEFT ARM base (32,48..48,64): top 36,48 | bottom 40,48 | right 32,52 | front 36,52 | left 40,52 | back 44,52
    g.fillStyle = torso; g.fillRect(32, 48, 16, 16);
    g.fillStyle = shadeHex(torso, 1.2); g.fillRect(36, 48, 4, 4);
    g.fillStyle = shadeHex(torso, 0.6); g.fillRect(40, 48, 4, 4);
    g.fillStyle = shadeHex(torso, 0.84); g.fillRect(32, 52, 4, 12);
    g.fillStyle = torso; g.fillRect(36, 52, 4, 12);
    g.fillStyle = shadeHex(torso, 0.72); g.fillRect(40, 52, 4, 12);
    g.fillStyle = shadeHex(torso, 0.76); g.fillRect(44, 52, 4, 12);
    g.fillStyle = shadeHex(torso, 0.62); g.fillRect(32, 60, 16, 1);
    g.fillStyle = skinDark; g.fillRect(32, 61, 4, 3); g.fillRect(40, 61, 4, 3); g.fillRect(44, 61, 4, 3);
    g.fillStyle = skin; g.fillRect(36, 61, 4, 3);
    g.fillStyle = skinLight; g.fillRect(36, 61, 4, 1);
    g.fillStyle = skinDeep; g.fillRect(37, 63, 1, 1); g.fillRect(39, 63, 1, 1);

    // ----- RIGHT LEG base (0,16..16,32): top 4,16 | bottom 8,16 | right 0,20 | front 4,20 | left 8,20 | back 12,20
    g.fillStyle = pants; g.fillRect(0, 16, 16, 16);
    g.fillStyle = shadeHex(pants, 1.15); g.fillRect(4, 16, 4, 4);
    g.fillStyle = shadeHex(pants, 0.6); g.fillRect(8, 16, 4, 4);
    g.fillStyle = pantsDark; g.fillRect(0, 20, 4, 12);
    g.fillStyle = pants; g.fillRect(4, 20, 4, 12);
    g.fillStyle = pantsDark; g.fillRect(8, 20, 4, 12);
    g.fillStyle = shadeHex(pants, 0.86); g.fillRect(12, 20, 4, 12);
    g.fillStyle = shadeHex(pants, 1.2); g.fillRect(4, 20, 4, 1);
    g.fillStyle = shoe; g.fillRect(0, 29, 16, 3);
    g.fillStyle = shadeHex(shoe, 1.5); g.fillRect(4, 30, 4, 1);

    // ----- LEFT LEG base (16,48..32,64): top 20,48 | bottom 24,48 | right 16,52 | front 20,52 | left 24,52 | back 28,52
    g.fillStyle = pants; g.fillRect(16, 48, 16, 16);
    g.fillStyle = shadeHex(pants, 1.15); g.fillRect(20, 48, 4, 4);
    g.fillStyle = shadeHex(pants, 0.6); g.fillRect(24, 48, 4, 4);
    g.fillStyle = shadeHex(pants, 0.86); g.fillRect(16, 52, 4, 12);
    g.fillStyle = pants; g.fillRect(20, 52, 4, 12);
    g.fillStyle = pantsDark; g.fillRect(24, 52, 4, 12); g.fillRect(28, 52, 4, 12);
    g.fillStyle = shadeHex(pants, 1.2); g.fillRect(20, 52, 4, 1);
    g.fillStyle = shoe; g.fillRect(16, 61, 16, 3);
    g.fillStyle = shadeHex(shoe, 1.5); g.fillRect(20, 62, 4, 1);

    presetSkinUrls[key] = c.toDataURL('image/png');
    return presetSkinUrls[key];
  }

  var presetCapePreviews = {};

  // Draws a 10x16 cape design. texture=true renders the 64x32 Minecraft cape texture
  // (the cape sits at x=1..10, y=1..16); texture=false renders a crisp 10x16 preview.
  function renderCapeArt(id, texture) {
    var c = document.createElement('canvas');
    c.width = texture ? 64 : 10;
    c.height = texture ? 32 : 16;
    var g = c.getContext('2d', { willReadFrequently: true });
    var ox = texture ? 1 : 0, oy = texture ? 1 : 0;
    function R(x, y, w, h, color) { g.fillStyle = color; g.fillRect(ox + x, oy + y, w, h); }
    if (id === 'migrator') {
      R(0, 0, 10, 16, '#2aa198');
      R(0, 0, 1, 16, '#16706a'); R(9, 0, 1, 16, '#16706a'); R(0, 15, 10, 1, '#16706a');
      R(4, 1, 2, 2, '#a8f0e8'); R(4, 4, 2, 2, '#a8f0e8'); R(3, 6, 4, 2, '#a8f0e8');
      R(2, 8, 6, 2, '#a8f0e8'); R(3, 10, 4, 2, '#a8f0e8'); R(4, 12, 2, 2, '#a8f0e8');
      R(4, 8, 2, 2, '#e8fffc');
    } else if (id === 'anniversary15') {
      R(0, 0, 10, 16, '#b3202e');
      R(0, 0, 1, 16, '#f5c542'); R(9, 0, 1, 16, '#f5c542'); R(0, 0, 10, 1, '#f5c542'); R(0, 15, 10, 1, '#f5c542');
      R(2, 4, 1, 8, '#f5c542'); R(1, 4, 1, 1, '#f5c542'); R(1, 8, 2, 1, '#f5c542');
      R(5, 4, 3, 1, '#f5c542'); R(5, 5, 1, 3, '#f5c542'); R(5, 7, 3, 1, '#f5c542');
      R(7, 8, 1, 3, '#f5c542'); R(5, 11, 3, 1, '#f5c542');
    } else if (id === 'cherry') {
      R(0, 0, 10, 16, '#ffc2d1');
      R(0, 0, 1, 16, '#e8769a'); R(9, 0, 1, 16, '#e8769a'); R(0, 0, 10, 1, '#e8769a'); R(0, 15, 10, 1, '#e8769a');
      R(2, 3, 2, 2, '#fff5f8'); R(6, 6, 2, 2, '#fff5f8'); R(3, 10, 2, 2, '#fff5f8'); R(6, 12, 2, 2, '#fff5f8');
      R(3, 4, 1, 1, '#e8769a'); R(6, 10, 1, 1, '#e8769a'); R(2, 12, 1, 1, '#ff8fb0'); R(7, 8, 1, 1, '#ff8fb0');
    } else if (id === 'purpleheart') {
      R(0, 0, 10, 16, '#2a1740');
      R(0, 0, 1, 16, '#4b2a6b'); R(9, 0, 1, 16, '#4b2a6b'); R(0, 0, 10, 1, '#4b2a6b'); R(0, 15, 10, 1, '#4b2a6b');
      R(2, 4, 2, 2, '#c06bff'); R(6, 4, 2, 2, '#c06bff'); R(1, 6, 8, 2, '#c06bff');
      R(2, 8, 6, 2, '#c06bff'); R(3, 10, 4, 2, '#c06bff'); R(4, 12, 2, 2, '#c06bff');
      R(3, 6, 1, 1, '#e3b5ff'); R(4, 8, 1, 1, '#e3b5ff');
    } else if (id === 'twitch') {
      R(0, 0, 10, 16, '#6441a5');
      R(0, 0, 1, 16, '#4a2f7d'); R(9, 0, 1, 16, '#4a2f7d'); R(0, 0, 10, 1, '#4a2f7d'); R(0, 15, 10, 1, '#4a2f7d');
      R(2, 3, 6, 2, '#ffffff'); R(2, 5, 1, 4, '#ffffff'); R(3, 9, 4, 1, '#ffffff'); R(7, 5, 1, 2, '#ffffff');
      R(4, 5, 1, 3, '#6441a5'); R(6, 5, 1, 3, '#6441a5');
    } else if (id === 'tiktok') {
      R(0, 0, 10, 16, '#101014');
      R(0, 0, 1, 16, '#000000'); R(9, 0, 1, 16, '#000000');
      R(2, 3, 2, 2, '#25f4ee'); R(3, 5, 2, 2, '#25f4ee'); R(5, 4, 1, 6, '#ffffff');
      R(5, 9, 2, 2, '#fe2c55'); R(4, 11, 2, 2, '#fe2c55'); R(2, 12, 2, 1, '#25f4ee'); R(6, 2, 2, 1, '#fe2c55');
    } else if (id === 'vanilla') {
      R(0, 0, 10, 16, '#c8323f');
      R(0, 0, 1, 16, '#8f1f2b'); R(9, 0, 1, 16, '#8f1f2b'); R(0, 0, 10, 1, '#8f1f2b'); R(0, 15, 10, 1, '#8f1f2b');
      for (var y = 2; y < 14; y++) { R((y * 2) % 8, y, 2, 1, '#f3d9a4'); }
      R(4, 7, 2, 2, '#ffffff');
    } else if (id === 'minecon') {
      R(0, 0, 10, 16, '#8e1b2c');
      R(0, 0, 1, 16, '#f5c542'); R(9, 0, 1, 16, '#f5c542'); R(0, 0, 10, 1, '#f5c542'); R(0, 14, 10, 1, '#f5c542');
      R(4, 4, 2, 2, '#f5c542'); R(3, 6, 4, 2, '#f5c542'); R(4, 8, 2, 2, '#f5c542'); R(4, 6, 2, 2, '#8e1b2c');
      R(1, 10, 2, 1, '#f5c542'); R(7, 10, 2, 1, '#f5c542');
    } else if (id === 'obsidian') {
      R(0, 0, 10, 16, '#0f1422');
      R(2, 0, 1, 16, '#1c2540'); R(7, 0, 1, 16, '#1c2540');
      R(1, 5, 2, 4, '#e5394f'); R(4, 3, 2, 6, '#e5394f'); R(7, 5, 2, 4, '#e5394f');
      R(1, 9, 8, 2, '#e5394f'); R(4, 3, 1, 1, '#ff6b7d'); R(4, 11, 2, 1, '#b8243a');
    } else if (id === 'gold') {
      R(0, 0, 10, 16, '#3b2404');
      R(0, 0, 10, 2, '#f5b942'); R(0, 5, 10, 2, '#f5b942'); R(0, 10, 10, 2, '#f5b942'); R(0, 14, 10, 2, '#f5b942');
      R(4, 6, 2, 4, '#ffe08a'); R(3, 7, 4, 2, '#ffe08a'); R(4, 7, 2, 2, '#f5b942');
    } else if (id === 'crystal') {
      R(0, 0, 10, 16, '#2e1065');
      R(0, 0, 1, 16, '#7c3aed'); R(9, 0, 1, 16, '#7c3aed'); R(0, 0, 10, 1, '#7c3aed'); R(0, 15, 10, 1, '#7c3aed');
      R(4, 2, 2, 10, '#a5f3fc'); R(3, 5, 1, 5, '#c4b5fd'); R(6, 4, 1, 7, '#c4b5fd');
      R(4, 4, 2, 2, '#ffffff'); R(2, 8, 1, 4, '#c4b5fd'); R(7, 7, 1, 5, '#c4b5fd'); R(4, 12, 2, 1, '#7c3aed');
    } else if (id === 'minecon2011') {
      R(0, 0, 10, 16, '#b81d24'); R(0, 0, 1, 16, '#7a1116'); R(9, 0, 1, 16, '#7a1116');
      R(2, 4, 2, 2, '#111111'); R(6, 4, 2, 2, '#111111'); R(4, 6, 2, 3, '#111111');
      R(3, 7, 1, 4, '#111111'); R(6, 7, 1, 4, '#111111'); R(4, 9, 2, 1, '#b81d24');
    } else if (id === 'minecon2012') {
      R(0, 0, 10, 16, '#1e429f'); R(0, 0, 1, 16, '#132a66'); R(9, 0, 1, 16, '#132a66');
      R(2, 3, 6, 2, '#f5c542'); R(4, 5, 2, 7, '#f5c542'); R(3, 3, 4, 1, '#ffe58a');
    } else if (id === 'minecon2013') {
      R(0, 0, 10, 16, '#237a3b'); R(0, 0, 1, 16, '#144d24'); R(9, 0, 1, 16, '#144d24');
      R(2, 4, 6, 3, '#a3a8b5'); R(3, 7, 4, 5, '#6b7280'); R(4, 5, 2, 2, '#e5e7eb');
    } else if (id === 'minecon2015') {
      R(0, 0, 10, 16, '#5c6370'); R(0, 0, 1, 16, '#393e47'); R(9, 0, 1, 16, '#393e47');
      R(2, 4, 6, 7, '#cbd5e1'); R(3, 6, 2, 2, '#1e293b'); R(6, 6, 1, 2, '#1e293b'); R(3, 9, 4, 1, '#475569');
    } else if (id === 'minecon2016') {
      R(0, 0, 10, 16, '#141418'); R(0, 0, 1, 16, '#2b1b3d'); R(9, 0, 1, 16, '#2b1b3d');
      R(1, 5, 3, 2, '#d946ef'); R(6, 5, 3, 2, '#d946ef'); R(2, 5, 1, 2, '#f5d0fe'); R(7, 5, 1, 2, '#f5d0fe');
    } else if (id === 'mcc15') {
      R(0, 0, 10, 16, '#1c2438'); R(0, 0, 1, 16, '#f5b942'); R(9, 0, 1, 16, '#f5b942');
      R(2, 4, 2, 3, '#f5b942'); R(4, 3, 2, 4, '#ffe08a'); R(6, 4, 2, 3, '#f5b942'); R(2, 7, 6, 2, '#e5394f');
    } else if (id === 'mojangoffice') {
      R(0, 0, 10, 16, '#3f3f46'); R(0, 0, 1, 16, '#27272a'); R(9, 0, 1, 16, '#27272a');
      R(2, 3, 2, 2, '#facc15'); R(6, 3, 2, 2, '#facc15'); R(2, 7, 2, 2, '#38bdf8'); R(6, 7, 2, 2, '#38bdf8'); R(3, 11, 4, 2, '#a1a1aa');
    } else if (id === 'menace') {
      R(0, 0, 10, 16, '#7f1d1d'); R(0, 0, 1, 16, '#450a0a'); R(9, 0, 1, 16, '#450a0a');
      R(2, 4, 2, 2, '#fb923c'); R(6, 4, 2, 2, '#fb923c'); R(3, 8, 4, 3, '#111111'); R(4, 9, 2, 1, '#f97316');
    } else if (id === 'home') {
      R(0, 0, 10, 16, '#1d4ed8'); R(0, 0, 1, 16, '#1e3a8a'); R(9, 0, 1, 16, '#1e3a8a');
      R(2, 6, 6, 6, '#38bdf8'); R(1, 5, 8, 2, '#93c5fd'); R(4, 8, 2, 4, '#1e3a8a');
    } else if (id === 'pan') {
      R(0, 0, 10, 16, '#f59e0b'); R(0, 0, 1, 16, '#b45309'); R(9, 0, 1, 16, '#b45309');
      R(2, 4, 6, 5, '#fef3c7'); R(3, 5, 4, 3, '#d97706'); R(4, 9, 2, 4, '#78350f');
    } else if (id === 'common') {
      R(0, 0, 10, 16, '#15803d'); R(0, 0, 1, 16, '#14532d'); R(9, 0, 1, 16, '#14532d');
      R(0, 0, 10, 3, '#4ade80'); R(2, 5, 6, 6, '#78350f'); R(3, 6, 4, 4, '#92400e');
    } else if (id === 'copper') {
      R(0, 0, 10, 16, '#c25934'); R(0, 0, 1, 16, '#7c341b'); R(9, 0, 1, 16, '#7c341b');
      R(0, 10, 10, 6, '#2dd4bf'); R(2, 4, 6, 4, '#ea8c55'); R(4, 5, 2, 2, '#14b8a6');
    } else if (id === 'cobalt') {
      R(0, 0, 10, 16, '#1e3a8a'); R(0, 0, 1, 16, '#60a5fa'); R(9, 0, 1, 16, '#60a5fa');
      R(3, 3, 4, 10, '#38bdf8'); R(4, 5, 2, 6, '#e0f2fe');
    }
    return c.toDataURL('image/png');
  }

  function makeCapeUrl(cape) {
    if (!cape || cape.id === 'none') return null;
    if (!presetCapeUrls[cape.id]) presetCapeUrls[cape.id] = renderCapeArt(cape.id, true);
    return presetCapeUrls[cape.id];
  }

  function makeCapePreviewUrl(capeId) {
    if (!capeId || capeId === 'none' || capeId === 'custom') return null;
    if (!presetCapePreviews[capeId]) presetCapePreviews[capeId] = renderCapeArt(capeId, false);
    return presetCapePreviews[capeId];
  }

  // ------------------------------------------------------------------ player skins (Mojang, through the launcher)

  var playerSkins = {};       // key -> promise of { name, dataUrl, slim }
  var skinModels = {};        // skin picture -> 'slim' | 'default'
  var skinThumbs = {};        // key -> front view

  function loadPlayerSkin(player, forGallery) {
    var name = String(player || '').replace(/-/g, '').toLowerCase();
    var key = forGallery && !playerSkins[name] ? name + ' gallery' : name;
    if (!playerSkins[key]) {
      playerSkins[key] = send('playerSkin', { player: name, forGallery: !!forGallery }, 40000).then(function (r) {
        if (!r || !r.found) throw new Error('No skin found for ' + player + '.');
        skinModels[r.dataUrl] = r.slim ? 'slim' : 'default';
        return r;
      });
      playerSkins[key].catch(function () { setTimeout(function () { delete playerSkins[key]; }, 15000); });
    }
    return playerSkins[key];
  }

  function skinModelFor(url) {
    if (skinModels[url]) return skinModels[url];
    for (var i = 0; i < state.accounts.length; i++) {
      var a = state.accounts[i];
      if (a.skinUrl === url && a.skinSlim != null) return a.skinSlim ? 'slim' : 'default';
    }
    return 'auto-detect';
  }

  // Front view of a 64x64 skin with its outer layer.
  function drawSkinFront(dataUrl, slim) {
    return new Promise(function (resolve, reject) {
      var img = new Image();
      img.onerror = function () { reject(new Error('The skin could not be read.')); };
      img.onload = function () {
        var s = 6, arm = slim ? 3 : 4;
        var c = document.createElement('canvas');
        c.width = 16 * s; c.height = 32 * s;
        var g = c.getContext('2d', { willReadFrequently: true });
        g.imageSmoothingEnabled = false;
        [[8, 8, 8, 8, 4, 0], [20, 20, 8, 12, 4, 8], [44, 20, arm, 12, 4 - arm, 8], [36, 52, arm, 12, 12, 8], [4, 20, 4, 12, 4, 20], [20, 52, 4, 12, 8, 20],
          [40, 8, 8, 8, 4, 0], [20, 36, 8, 12, 4, 8], [44, 36, arm, 12, 4 - arm, 8], [52, 52, arm, 12, 12, 8], [4, 36, 4, 12, 4, 20], [4, 52, 4, 12, 8, 20]
        ].forEach(function (p) { g.drawImage(img, p[0], p[1], p[2], p[3], p[4] * s, p[5] * s, p[2] * s, p[3] * s); });
        resolve(c.toDataURL('image/png'));
      };
      img.src = dataUrl;
    });
  }

  // An uploaded skin as the game will show it, with the width of its arms.
  function readSkin(dataUrl) {
    return send('readSkin', { dataUrl: dataUrl }, 30000).then(function (r) {
      skinModels[r.dataUrl] = r.slim ? 'slim' : 'default';
      return r;
    });
  }

  function ownSkinReady(item) {
    if (item.slim != null) return Promise.resolve(item);
    return readSkin(item.dataUrl).then(function (r) {
      item.dataUrl = r.dataUrl;
      item.slim = r.slim;
      persistSavedLooks();
      return item;
    });
  }

  // The next time the page is drawn, this picture is asked for again.
  function tryAgainLater(img) {
    var card = img.closest('.group');
    if (card) card.dataset.again = '1';
  }

  function hydrateSkinThumbs(container) {
    if (!container) return;
    container.querySelectorAll('img[data-player-skin]').forEach(function (img) {
      var key = img.dataset.playerSkin;
      if (skinThumbs[key]) { img.src = skinThumbs[key]; return; }
      loadPlayerSkin(key, true).then(function (r) { return drawSkinFront(r.dataUrl, r.slim); })
        .then(function (url) { skinThumbs[key] = url; img.src = url; })
        .catch(function () { img.src = makeFallbackHeadUrl(img.dataset.name || key); tryAgainLater(img); });
    });
    container.querySelectorAll('img[data-own-skin]').forEach(function (img) {
      var item = state.savedSkins[Number(img.dataset.ownSkin)];
      if (!item || !item.dataUrl) return;
      if (skinThumbs[item.id]) { img.src = skinThumbs[item.id]; return; }
      ownSkinReady(item).then(function () { return drawSkinFront(item.dataUrl, item.slim); })
        .then(function (url) { skinThumbs[item.id] = url; img.src = url; })
        .catch(function () { img.src = makeFallbackHeadUrl(item.name); tryAgainLater(img); });
    });
  }

  // An account without an own skin shows the skin its player name wears.
  var realSkinUrls = {};
  function probeRealSkin(name) {
    var key = String(name || '').toLowerCase();
    if (!key || key in realSkinUrls) return;
    realSkinUrls[key] = '';
    loadPlayerSkin(key).then(function (r) {
      realSkinUrls[key] = r.dataUrl;
      renderHomeState();
      if (state.activeTab === 'accounts') renderAccounts();
      if (state.activeTab === 'looks') renderLooks();
    }).catch(function () { });
  }

  function skinUrlFor(account, skinId) {
    var id = skinId || (account ? account.skin : 'crimson') || 'crimson';
    if (id === 'custom') return account && account.skinUrl ? account.skinUrl : makePresetSkinUrl(legacySkinPalettes[0], '');
    if (id === 'crimson' && account && account.name) {
      var key = String(account.name).toLowerCase();
      if (realSkinUrls[key]) return realSkinUrls[key];
      probeRealSkin(account.name);
      var pal0 = legacySkinPalettes[0];
      return makePresetSkinUrl(pal0, '');
    }
    var preset = null;
    for (var i = 0; i < legacySkinPalettes.length; i++) if (legacySkinPalettes[i].id === id) preset = legacySkinPalettes[i];
    return makePresetSkinUrl(preset || legacySkinPalettes[0], '');
  }

  function capeUrlFor(account, capeId) {
    var id = capeId || (account ? account.cape : 'obsidian') || 'obsidian';
    if (id === 'custom') return account && account.capeUrl ? account.capeUrl : makeCapeUrl(capePresets[0]);
    var cape = null;
    for (var i = 0; i < capePresets.length; i++) if (capePresets[i].id === id) cape = capePresets[i];
    return makeCapeUrl(cape || capePresets[0]);
  }

  // ------------------------------------------------------------------ looks remote image helpers

  function urlToDataUrl(url) {
    return fetch(url, { mode: 'cors', cache: 'force-cache' })
      .then(function (r) { if (!r.ok) throw new Error('http ' + r.status); return r.blob(); })
      .then(function (blob) {
        if (!blob || blob.size < 64) throw new Error('empty image');
        return new Promise(function (resolve, reject) {
          var fr = new FileReader();
          fr.onload = function () { resolve(String(fr.result)); };
          fr.onerror = function () { reject(new Error('read failed')); };
          fr.readAsDataURL(blob);
        });
      });
  }

  // Converts any cape image (64x32 texture, 128x64, or a raw 10x16 / 46x22 cape picture)
  // into a valid 64x32 Minecraft cape texture.
  function normalizeCapeImage(dataUrl) {
    return new Promise(function (resolve, reject) {
      var img = new Image();
      img.onload = function () {
        try {
          var c = document.createElement('canvas');
          c.width = 64; c.height = 32;
          var g = c.getContext('2d', { willReadFrequently: true });
          g.imageSmoothingEnabled = false;
          if (img.naturalWidth === 64 && img.naturalHeight === 32) g.drawImage(img, 0, 0);
          else if (img.naturalWidth === 128 && img.naturalHeight === 64) g.drawImage(img, 0, 0, 64, 32);
          else g.drawImage(img, 1, 1, 10, 16);
          resolve(c.toDataURL('image/png'));
        } catch (e) { reject(e); }
      };
      img.onerror = function () { reject(new Error('Could not read the cape image.')); };
      img.src = dataUrl;
    });
  }

  function makeFallbackHeadUrl(name) {
    var palette = ['#e5394f', '#2563eb', '#2fc96b', '#f59e0b', '#7c3aed', '#0ea5e9'];
    var idx = 0;
    for (var i = 0; i < name.length; i++) idx = (idx + name.charCodeAt(i)) % palette.length;
    return 'data:image/svg+xml,' + encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 48 48" shape-rendering="crispEdges"><path fill="#101624" d="M0 0h48v48H0z"/><path fill="' +
      palette[idx] + '" d="M4 4h40v40H4z"/><path fill="#0b0f19" d="M12 16h6v6h-6zm18 0h6v6h-6z"/><path fill="#eef2f8" d="M14 32h20v4H14z"/></svg>');
  }

  // skinview3d lighting: bright, crisp Minecraft colors with clean 3D depth.
  function applySkinLighting(viewer) {
    try {
      viewer.playerObject.traverse(function (part) {
        [].concat(part.material || []).forEach(function (m) { m.forceSinglePass = true; });
      });
    } catch (e0) { }
    try {
      if (viewer.globalLight) viewer.globalLight.intensity = 2.65;
      if (viewer.cameraLight) {
        viewer.cameraLight.intensity = 0.85;
        viewer.cameraLight.position.set(10, 18, 32);
      }
    } catch (e) { }
  }

  // Poses of the figure, with a 0.5 s move between them.
  function getPoseValues(kind, t) {
    var time = t || 0;
    var breath = Math.sin(time * 2.2);
    if (kind === 'hero') {
      return {
        rotY: 0.16,
        headX: 0.04 + 0.03 * breath, headY: -0.10 + 0.09 * Math.sin(time * 0.85), headZ: 0.02 * Math.sin(time * 0.6),
        rArmX: 0.14 + 0.04 * breath, rArmY: 0, rArmZ: -0.13 - 0.045 * breath,
        lArmX: -0.12 - 0.03 * breath, lArmY: 0, lArmZ: 0.13 + 0.045 * breath,
        rLegX: -0.06, rLegZ: -0.05, lLegX: 0.06, lLegZ: 0.05,
        capeX: 0.09 * Math.PI + 0.04 * Math.sin(time * 1.4)
      };
    } else if (kind === 'left') {
      return {
        rotY: 0.24,
        headX: 0.02, headY: -0.14, headZ: -0.05,
        rArmX: -2.68, rArmY: 0, rArmZ: -0.22 + 0.18 * Math.sin(time * 4.6),
        lArmX: 0.04, lArmY: 0, lArmZ: 0.08 + 0.02 * breath,
        rLegX: 0, rLegZ: -0.04, lLegX: 0, lLegZ: 0.04,
        capeX: 0.07 * Math.PI + 0.015 * breath
      };
    } else if (kind === 'right') {
      return {
        rotY: -0.24,
        headX: 0.05, headY: 0.14 + 0.03 * Math.sin(time * 0.8), headZ: 0,
        rArmX: -0.78 + 0.02 * breath, rArmY: -0.24, rArmZ: 0.46,
        lArmX: -0.82 - 0.02 * breath, lArmY: 0.24, lArmZ: -0.46,
        rLegX: 0, rLegZ: -0.035, lLegX: 0, lLegZ: 0.035,
        capeX: 0.07 * Math.PI
      };
    } else if (kind === 'looks_walk') {
      var w = Math.sin(time * 5.2);
      return {
        rotY: null,
        headX: 0.02 * Math.sin(time * 2.6), headY: 0.04 * Math.sin(time * 1.3), headZ: 0,
        rArmX: 0.55 * w, rArmY: 0, rArmZ: -0.08,
        lArmX: -0.55 * w, lArmY: 0, lArmZ: 0.08,
        rLegX: -0.62 * w, rLegZ: -0.03, lLegX: 0.62 * w, lLegZ: 0.03,
        capeX: 0.14 * Math.PI + 0.06 * Math.abs(w)
      };
    } else if (kind === 'looks_run') {
      var r = Math.sin(time * 9.5);
      return {
        rotY: null,
        headX: 0.06, headY: 0.05 * Math.sin(time * 2.4), headZ: 0,
        rArmX: 1.05 * r, rArmY: 0, rArmZ: -0.14,
        lArmX: -1.05 * r, lArmY: 0, lArmZ: 0.14,
        rLegX: -1.12 * r, rLegZ: -0.04, lLegX: 1.12 * r, lLegZ: 0.04,
        capeX: 0.28 * Math.PI + 0.09 * Math.abs(r)
      };
    } else if (kind === 'looks_wave') {
      return {
        rotY: null,
        headX: 0.02, headY: -0.10 + 0.06 * Math.sin(time * 2.2), headZ: -0.05,
        rArmX: -2.65, rArmY: 0, rArmZ: -0.22 + 0.24 * Math.sin(time * 5.4),
        lArmX: 0.04, lArmY: 0, lArmZ: 0.09 + 0.025 * breath,
        rLegX: 0, rLegZ: -0.04, lLegX: 0, lLegZ: 0.04,
        capeX: 0.07 * Math.PI + 0.02 * breath
      };
    } else if (kind === 'looks_hit') {
      var cyc = (time * 3.4) % 1;
      var sw = Math.sin(cyc * Math.PI);
      return {
        rotY: null,
        headX: 0.05, headY: -0.08 + 0.14 * sw, headZ: 0,
        rArmX: -0.55 - 1.35 * sw, rArmY: 0.22 * sw, rArmZ: -0.18 - 0.18 * sw,
        lArmX: -0.35 + 0.25 * sw, lArmY: -0.1, lArmZ: 0.16,
        rLegX: -0.18, rLegZ: -0.05, lLegX: 0.18, lLegZ: 0.05,
        capeX: 0.12 * Math.PI + 0.07 * sw
      };
    }
    return {
      rotY: null,
      headX: 0.02 * breath, headY: 0.04 * Math.sin(time * 0.9), headZ: 0,
      rArmX: 0, rArmY: 0, rArmZ: -0.08 - 0.025 * breath,
      lArmX: 0, lArmY: 0, lArmZ: 0.08 + 0.025 * breath,
      rLegX: 0, rLegZ: -0.035, lLegX: 0, lLegZ: 0.035,
      capeX: 0.01 * Math.sin(time * 2) + 0.06 * Math.PI
    };
  }

  function applyPoseValues(player, v, applyRotY) {
    if (!player || !player.skin) return;
    var skin = player.skin;
    var cape = player.cape;
    skin.body.rotation.set(0, 0, 0);
    player.position.y = 0;
    if (applyRotY && v.rotY !== null && v.rotY !== undefined) player.rotation.y = v.rotY;
    skin.head.rotation.set(v.headX, v.headY, v.headZ);
    skin.rightArm.rotation.set(v.rArmX, v.rArmY, v.rArmZ);
    skin.leftArm.rotation.set(v.lArmX, v.lArmY, v.lArmZ);
    skin.rightLeg.rotation.set(v.rLegX, 0, v.rLegZ);
    skin.leftLeg.rotation.set(v.lLegX, 0, v.lLegZ);
    if (cape) cape.rotation.x = v.capeX;
  }

  function applyPose(player, kind, t) {
    var v = getPoseValues(kind, t);
    applyPoseValues(player, v, kind === 'left' || kind === 'right');
  }

  var POSE_LERP_MS = 500;
  function makePoseAnimation(kind, fromKind) {
    if (!window.skinview3d || !skinview3d.PlayerAnimation) return null;
    class PoseAnimation extends skinview3d.PlayerAnimation {
      constructor() {
        super();
        this.speed = 1;
        this.fromKind = (fromKind === 'left' || fromKind === 'right') ? fromKind : null;
        this.transitionStart = this.fromKind ? performance.now() : 0;
        this.lastLooksMode = state.looksAnimMode || 'idle';
        this.prevLooksKind = null;
        this.looksTransitionStart = 0;
      }
      triggerTransition(nextFromKind) {
        this.fromKind = (nextFromKind === 'left' || nextFromKind === 'right') ? nextFromKind : null;
        this.transitionStart = this.fromKind ? performance.now() : 0;
      }
      animate(player) {
        if (kind === 'looks') {
          var curMode = state.looksAnimMode || 'idle';
          var targetKind = 'looks_' + curMode;
          if (curMode !== this.lastLooksMode) {
            this.prevLooksKind = 'looks_' + this.lastLooksMode;
            this.lastLooksMode = curMode;
            this.looksTransitionStart = performance.now();
          }
          var dstL = getPoseValues(targetKind, this.progress);
          if (this.prevLooksKind) {
            var rawL = Math.min(1, Math.max(0, (performance.now() - this.looksTransitionStart) / 260));
            var eL = 1 - Math.pow(1 - rawL, 3);
            var srcL = getPoseValues(this.prevLooksKind, this.progress);
            applyPoseValues(player, {
              rotY: null,
              headX: srcL.headX + (dstL.headX - srcL.headX) * eL,
              headY: srcL.headY + (dstL.headY - srcL.headY) * eL,
              headZ: srcL.headZ + (dstL.headZ - srcL.headZ) * eL,
              rArmX: srcL.rArmX + (dstL.rArmX - srcL.rArmX) * eL,
              rArmY: srcL.rArmY + (dstL.rArmY - srcL.rArmY) * eL,
              rArmZ: srcL.rArmZ + (dstL.rArmZ - srcL.rArmZ) * eL,
              lArmX: srcL.lArmX + (dstL.lArmX - srcL.lArmX) * eL,
              lArmY: srcL.lArmY + (dstL.lArmY - srcL.lArmY) * eL,
              lArmZ: srcL.lArmZ + (dstL.lArmZ - srcL.lArmZ) * eL,
              rLegX: srcL.rLegX + (dstL.rLegX - srcL.rLegX) * eL,
              rLegZ: srcL.rLegZ + (dstL.rLegZ - srcL.rLegZ) * eL,
              lLegX: srcL.lLegX + (dstL.lLegX - srcL.lLegX) * eL,
              lLegZ: srcL.lLegZ + (dstL.lLegZ - srcL.lLegZ) * eL,
              capeX: srcL.capeX + (dstL.capeX - srcL.capeX) * eL
            }, false);
            if (rawL >= 1) this.prevLooksKind = null;
            return;
          }
          applyPoseValues(player, dstL, false);
          return;
        }
        var dst = getPoseValues(kind, this.progress);
        if (this.fromKind && kind === 'hero') {
          var raw = Math.min(1, Math.max(0, (performance.now() - this.transitionStart) / POSE_LERP_MS));
          var e = 1 - Math.pow(1 - raw, 3); // smooth easeOutCubic over 0.50s
          var src = getPoseValues(this.fromKind, this.progress);
          var mix = {
            rotY: src.rotY + (dst.rotY - src.rotY) * e,
            headX: src.headX + (dst.headX - src.headX) * e,
            headY: src.headY + (dst.headY - src.headY) * e,
            headZ: src.headZ + (dst.headZ - src.headZ) * e,
            rArmX: src.rArmX + (dst.rArmX - src.rArmX) * e,
            rArmY: src.rArmY + (dst.rArmY - src.rArmY) * e,
            rArmZ: src.rArmZ + (dst.rArmZ - src.rArmZ) * e,
            lArmX: src.lArmX + (dst.lArmX - src.lArmX) * e,
            lArmY: src.lArmY + (dst.lArmY - src.lArmY) * e,
            lArmZ: src.lArmZ + (dst.lArmZ - src.lArmZ) * e,
            rLegX: src.rLegX + (dst.rLegX - src.rLegX) * e,
            rLegZ: src.rLegZ + (dst.rLegZ - src.rLegZ) * e,
            lLegX: src.lLegX + (dst.lLegX - src.lLegX) * e,
            lLegZ: src.lLegZ + (dst.lLegZ - src.lLegZ) * e,
            capeX: src.capeX + (dst.capeX - src.capeX) * e
          };
          applyPoseValues(player, mix, true);
          if (raw >= 1) this.fromKind = null;
          return;
        }
        applyPoseValues(player, dst, false);
      }
    }
    return new PoseAnimation();
  }

  // Single persistent WebGL viewer for the center hero (reused across switches for zero lag).
  var heroViewer = null;
  var heroViewerCanvas = null;
  var heroViewerKey = '';
  var heroPoseAnim = null;

  function syncViewerRenderPause() {
    var hidden = document.hidden || performance.now() < motionEnds; // a page is moving in
    if (hidden && !document.hidden) setTimeout(syncViewerRenderPause, motionEnds - performance.now() + 5);
    try { if (heroViewer) heroViewer.renderPaused = hidden || (state.activeTab !== 'play'); } catch (e) { }
    try { if (looksViewer) looksViewer.renderPaused = hidden || (state.activeTab !== 'looks'); } catch (e) { }
  }
  document.addEventListener('visibilitychange', syncViewerRenderPause);

  // The figure moves slowly: 30 pictures a second are enough, all of them while the mouse is on it.
  // A computer that needs long for one gets fewer, so the rest of the window stays quick.
  function drawLessWhenIdle(viewer) {
    var render = viewer.render.bind(viewer);
    var last = 0, cost = 0;
    viewer.render = function () {
      var now = performance.now();
      if (now - last < Math.max(30, Math.min(66, cost * 5)) && !viewer.canvas.matches(':hover')) return;
      last = now;
      render();
      cost = cost * 0.9 + (performance.now() - now) * 0.1;
    };
  }

  function disposeHeroViewer() {
    if (heroViewer) {
      try { heroViewer.dispose(); } catch (e) { }
      heroViewer = null;
      heroViewerCanvas = null;
      heroViewerKey = '';
      heroPoseAnim = null;
    }
  }

  function loadViewerSkinCape(viewer, skinUrl, capeUrl) {
    try {
      Promise.resolve(viewer.loadSkin(skinUrl, { model: skinModelFor(skinUrl) })).catch(function () { });
      Promise.resolve(capeUrl ? viewer.loadCape(capeUrl) : viewer.loadCape(null)).catch(function () { });
    } catch (e) { }
  }

  function ensureHeroViewer(containerEl, skinUrl, capeUrl, fromPose) {
    if (!window.skinview3d || !containerEl) return;
    var key = skinUrl + '|' + skinModelFor(skinUrl) + '|' + (capeUrl || 'none');
    if (!heroViewer || !heroViewerCanvas) {
      disposeHeroViewer();
      try {
        var canvas = document.createElement('canvas');
        canvas.id = 'heroSkinCanvas';
        canvas.width = 260;
        canvas.height = 340;
        canvas.style.cssText = 'display:block;width:260px;height:340px;cursor:grab;filter:drop-shadow(0 12px 18px rgba(0,0,0,0.68));';
        containerEl.innerHTML = '';
        containerEl.appendChild(canvas);
        heroPoseAnim = makePoseAnimation('hero', fromPose);
        heroViewer = new skinview3d.SkinViewer({
          canvas: canvas,
          width: 260,
          height: 340,
          background: null,
          animation: heroPoseAnim || new skinview3d.IdleAnimation(),
          zoom: 0.96,
          fov: 38
        });
        if (heroPoseAnim) heroViewer.animation = heroPoseAnim;
        try { if (heroViewer.renderer) heroViewer.renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 1.5)); } catch (e0) { }
        applySkinLighting(heroViewer);
        drawLessWhenIdle(heroViewer);
        heroViewer.autoRotate = false;
        heroViewer.controls.enableRotate = true;
        heroViewer.controls.enableZoom = false;
        heroViewer.controls.enablePan = false;
        heroViewer.controls.enableDamping = true;
        heroViewer.playerObject.rotation.y = fromPose === 'left' ? 0.24 : (fromPose === 'right' ? -0.24 : 0.14);
        heroViewer.camera.position.set(0, 1.5, 56);
        heroViewer.controls.update();
        loadViewerSkinCape(heroViewer, skinUrl, capeUrl);
        heroViewerCanvas = canvas;
        heroViewerKey = key;
        syncViewerRenderPause();
      } catch (e) {
        disposeHeroViewer();
      }
      return;
    }
    if (heroViewerCanvas.parentElement !== containerEl) {
      containerEl.innerHTML = '';
      containerEl.appendChild(heroViewerCanvas);
    }
    if (heroViewerKey !== key) {
      loadViewerSkinCape(heroViewer, skinUrl, capeUrl);
      heroViewerKey = key;
    }
    if (heroPoseAnim && (fromPose === 'left' || fromPose === 'right')) {
      heroPoseAnim.triggerTransition(fromPose);
      try {
        heroViewer.camera.position.set(0, 1.5, 56);
        heroViewer.controls.update();
      } catch (e1) { }
    }
    syncViewerRenderPause();
  }

  // Live draggable 360 degree Looks preview viewer.
  var looksViewer = null;
  var looksViewerCanvas = null;
  var looksViewerKey = '';

  function disposeLooksViewer() {
    if (looksViewer) {
      try { looksViewer.dispose(); } catch (e) { }
      looksViewer = null;
      looksViewerCanvas = null;
      looksViewerKey = '';
    }
  }

  function ensureLooksViewer(canvas, skinUrl, capeUrl) {
    if (!window.skinview3d || !canvas) return;
    if (!looksViewer || looksViewerCanvas !== canvas) {
      disposeLooksViewer();
      try {
        var looksAnim = makePoseAnimation('looks');
        looksViewer = new skinview3d.SkinViewer({
          canvas: canvas,
          width: 240,
          height: 320,
          background: null,
          animation: looksAnim || new skinview3d.IdleAnimation(),
          zoom: 0.92,
          fov: 45
        });
        try { if (looksViewer.renderer) looksViewer.renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 1.5)); } catch (e0) { }
        applySkinLighting(looksViewer);
        drawLessWhenIdle(looksViewer);
        looksViewer.autoRotate = false;
        looksViewer.controls.enableRotate = true;
        looksViewer.controls.enableZoom = false;
        looksViewer.controls.enablePan = false;
        looksViewer.controls.enableDamping = true;
        looksViewerCanvas = canvas;
        looksViewerKey = '';
      } catch (e) {
        looksViewer = null;
        looksViewerCanvas = null;
        looksViewerKey = '';
        return;
      }
    }
    var key = skinUrl + '|' + skinModelFor(skinUrl) + '|' + (capeUrl || 'none');
    if (looksViewerKey !== key) {
      loadViewerSkinCape(looksViewer, skinUrl, capeUrl);
      looksViewerKey = key;
    }
    try {
      looksViewer.playerObject.rotation.y = state.looksFacingBack ? Math.PI : 0;
      looksViewer.controls.update();
    } catch (e) { }
    syncViewerRenderPause();
  }

  // Lightweight cached 3D snapshot for side carousel characters.
  function getSnapshot(skinUrl, capeUrl, pose) {
    pose = pose || 'side';
    var key = pose + '|' + skinUrl + '|' + skinModelFor(skinUrl) + '|' + (capeUrl || 'none');
    if (snapshotCache[key]) return Promise.resolve(snapshotCache[key]);
    if (snapshotPending[key]) return snapshotPending[key];
    snapshotPending[key] = new Promise(function (resolve) {
      if (!window.skinview3d) { resolve(null); return; }
      try {
        var canvas = document.createElement('canvas');
        canvas.width = 260; canvas.height = 340;
        var v = new skinview3d.SkinViewer({
          canvas: canvas, width: 260, height: 340, background: null,
          renderPaused: true, preserveDrawingBuffer: true, enableControls: false, zoom: 0.94, fov: 38
        });
        applySkinLighting(v);
        Promise.resolve(v.loadSkin(skinUrl, { model: skinModelFor(skinUrl) }))
          .then(function () { return capeUrl ? v.loadCape(capeUrl) : v.loadCape(null); })
          .catch(function () { })
          .then(function () {
            try {
              applyPose(v.playerObject, pose === 'side' ? 'left' : pose, 0.5);
              v.camera.position.set(0, 1.5, 56);
              v.controls.update();
              v.render();
              var url = canvas.toDataURL('image/png');
              snapshotCache[key] = url;
              try { v.dispose(); } catch (e2) { }
              resolve(url);
            } catch (e3) {
              try { v.dispose(); } catch (e4) { }
              resolve(null);
            }
          });
      } catch (e) {
        resolve(null);
      }
    }).then(function (url) { delete snapshotPending[key]; return url; });
    return snapshotPending[key];
  }

  // ------------------------------------------------------------------ theme / settings DOM

  var presetAmbients = {
    arena: ['255, 51, 72', '44, 180, 255'],
    end: ['168, 85, 247', '217, 70, 239'],
    emerald: ['47, 201, 107', '20, 184, 166'],
    cobalt: ['56, 189, 248', '37, 99, 235']
  };
  var bgBlendMode = 'adaptive';

  var currentHeroBgUrl = null;
  var activeHeroBgLayer = 0;

  function getHeroBgTargetOpacity() {
    return bgBlendMode === 'blend' ? '0.55' : '0.85';
  }

  function transitionHeroBackground(nextUrl) {
    var url = nextUrl || '';
    var layerA = $('heroCustomImg');
    var layerB = $('heroCustomImgAlt');
    if (!layerA || !layerB) return;
    if (currentHeroBgUrl === url) return;
    var firstPaint = (currentHeroBgUrl === null);
    currentHeroBgUrl = url;
    var targetOp = getHeroBgTargetOpacity();
    var outgoing = activeHeroBgLayer === 0 ? layerA : layerB;
    var incoming = activeHeroBgLayer === 0 ? layerB : layerA;

    if (firstPaint) {
      layerA.style.transition = 'none';
      layerB.style.transition = 'none';
      if (url) {
        layerA.src = url;
        layerA.style.opacity = targetOp;
        layerA.style.transform = 'scale(1)';
        layerA.style.filter = 'blur(0px)';
      } else {
        layerA.style.opacity = '0';
        layerA.removeAttribute('src');
      }
      layerB.style.opacity = '0';
      layerB.removeAttribute('src');
      activeHeroBgLayer = 0;
      return;
    }

    var ease = '500ms cubic-bezier(0.22, 1, 0.36, 1)';
    if (!url) {
      // Smooth 0.5s Blur Dissolve out to default Obsidian Arena
      outgoing.style.transition = 'opacity ' + ease + ', transform ' + ease + ', filter ' + ease;
      outgoing.style.opacity = '0';
      outgoing.style.transform = 'scale(1.015)';
      outgoing.style.filter = 'blur(8px)';
      incoming.style.transition = 'opacity ' + ease;
      incoming.style.opacity = '0';
      return;
    }

    // Smooth 0.5s Blur Dissolve into new profile wallpaper
    incoming.style.transition = 'none';
    incoming.src = url;
    incoming.style.zIndex = '1';
    outgoing.style.zIndex = '0';
    incoming.style.opacity = '0';
    incoming.style.transform = 'scale(1.03)';
    incoming.style.filter = 'blur(12px)';
    void incoming.offsetWidth;

    incoming.style.transition = 'opacity ' + ease + ', transform ' + ease + ', filter ' + ease;
    outgoing.style.transition = 'opacity ' + ease + ', transform ' + ease + ', filter ' + ease;
    incoming.style.opacity = targetOp;
    incoming.style.transform = 'scale(1)';
    incoming.style.filter = 'blur(0px)';
    outgoing.style.opacity = '0';
    outgoing.style.transform = 'scale(1.015)';
    outgoing.style.filter = 'blur(8px)';
    activeHeroBgLayer = activeHeroBgLayer === 0 ? 1 : 0;
  }

  function setBgStyleMode(mode) {
    bgBlendMode = mode === 'blend' ? 'blend' : 'adaptive';
    state.settings.bgStyleMode = bgBlendMode;
    mode = bgBlendMode;
    var layers = [$('heroCustomImg'), $('heroCustomImgAlt')];
    var tint = $('heroAmbientTint');
    var bAdaptive = $('bgModeAdaptiveBtn');
    var bBlend = $('bgModeBlendBtn');
    if (!layers[0] || !tint || !bAdaptive || !bBlend) return;
    layers.forEach(function (img) {
      if (!img) return;
      img.classList.toggle('mix-blend-luminosity', mode === 'blend');
      img.style.filter = mode === 'blend' ? 'grayscale(100%) contrast(1.05)' : '';
    });
    if (currentHeroBgUrl) {
      var activeLayer = activeHeroBgLayer === 0 ? layers[0] : layers[1];
      if (activeLayer) activeLayer.style.opacity = getHeroBgTargetOpacity();
    }
    bAdaptive.classList.toggle('active', mode === 'adaptive');
    bBlend.classList.toggle('active', mode !== 'adaptive');
    if (mode === 'adaptive') {
      tint.style.background = 'radial-gradient(circle at 50% 45%, transparent 35%, rgba(7, 10, 18, 0.55) 100%)';
      tint.style.mixBlendMode = 'normal';
    } else {
      tint.style.background = 'radial-gradient(circle at 50% 55%, rgba(var(--ambient-1), 0.28), transparent 65%), linear-gradient(135deg, rgba(var(--ambient-1), 0.20), rgba(var(--ambient-2), 0.14))';
      tint.style.mixBlendMode = 'soft-light';
    }
  }

  function applyAmbientMood(rgb1, rgb2) {
    document.documentElement.style.setProperty('--ambient-1', rgb1);
    document.documentElement.style.setProperty('--ambient-2', rgb2);
    var s1 = $('ambientSwatch1');
    var s2 = $('ambientSwatch2');
    if (s1) s1.style.background = 'rgb(' + rgb1 + ')';
    if (s2) s2.style.background = 'rgb(' + rgb2 + ')';
  }

  var autoAmbientToken = 0;

  function boostAmbientRgb(r, g, b) {
    var max = Math.max(r, g, b), min = Math.min(r, g, b);
    var l = (max + min) / 2;
    if (max === min) return [255, 51, 72];
    var d = max - min;
    var s = l > 127 ? d / (510 - max - min) : d / (max + min);
    var targetL = Math.max(115, Math.min(165, l));
    var scale = targetL / Math.max(1, l);
    var nr = Math.min(255, Math.max(25, Math.round(r * scale)));
    var ng = Math.min(255, Math.max(25, Math.round(g * scale)));
    var nb = Math.min(255, Math.max(25, Math.round(b * scale)));
    if (s < 0.25) {
      var avg = (nr + ng + nb) / 3;
      nr = Math.min(255, Math.max(20, Math.round(avg + (nr - avg) * 1.65)));
      ng = Math.min(255, Math.max(20, Math.round(avg + (ng - avg) * 1.65)));
      nb = Math.min(255, Math.max(20, Math.round(avg + (nb - avg) * 1.65)));
    }
    return [nr, ng, nb];
  }

  var ambientSeen = {};
  function extractAmbientFromImage(url, fallbackPair, cb) {
    if (!url) { cb(fallbackPair[0], fallbackPair[1]); return; }
    if (ambientSeen.url === url) { cb(ambientSeen.c1, ambientSeen.c2); return; }
    var done = false;
    function finish(c1, c2) { if (!done) { done = true; ambientSeen = { url: url, c1: c1, c2: c2 }; cb(c1, c2); } }
    var img = new Image();
    if (!/^data:/i.test(url)) img.crossOrigin = 'anonymous';
    img.onload = function () {
      try {
        var c = document.createElement('canvas');
        c.width = 32; c.height = 32;
        var ctx = c.getContext('2d', { willReadFrequently: true });
        ctx.drawImage(img, 0, 0, 32, 32);
        var data = ctx.getImageData(0, 0, 32, 32).data;
        var buckets = {};
        for (var i = 0; i < data.length; i += 4) {
          if (data[i + 3] < 140) continue;
          var r = data[i], g = data[i + 1], b = data[i + 2];
          var max = Math.max(r, g, b), min = Math.min(r, g, b);
          var lum = (r * 0.299 + g * 0.587 + b * 0.114);
          if (lum < 26 || lum > 240) continue;
          var sat = max === 0 ? 0 : (max - min) / max;
          if (sat < 0.14) continue;
          var key = (r >> 5) + ',' + (g >> 5) + ',' + (b >> 5);
          if (!buckets[key]) buckets[key] = { w: 0, r: 0, g: 0, b: 0 };
          var weight = 1 + sat * 3.0;
          buckets[key].w += weight;
          buckets[key].r += r * weight;
          buckets[key].g += g * weight;
          buckets[key].b += b * weight;
        }
        var list = Object.keys(buckets).map(function (k) { return buckets[k]; }).sort(function (a, b) { return b.w - a.w; });
        if (!list.length) { finish(fallbackPair[0], fallbackPair[1]); return; }
        var p1 = boostAmbientRgb(list[0].r / list[0].w, list[0].g / list[0].w, list[0].b / list[0].w);
        var p2 = null;
        for (var j = 1; j < list.length; j++) {
          var cand = boostAmbientRgb(list[j].r / list[j].w, list[j].g / list[j].w, list[j].b / list[j].w);
          var dist = Math.abs(cand[0] - p1[0]) + Math.abs(cand[1] - p1[1]) + Math.abs(cand[2] - p1[2]);
          if (dist >= 110) { p2 = cand; break; }
        }
        if (!p2) p2 = [Math.min(255, Math.round(p1[2] * 0.7 + 45)), Math.min(255, Math.round(p1[0] * 0.65 + 40)), Math.min(255, Math.round(p1[1] * 0.75 + 55))];
        finish(p1.join(', '), p2.join(', '));
      } catch (e) {
        finish(fallbackPair[0], fallbackPair[1]);
      }
    };
    img.onerror = function () { finish(fallbackPair[0], fallbackPair[1]); };
    img.src = url;
  }

  function applyAutoMatchTheme() {
    var tok = ++autoAmbientToken;
    var acc = getActiveAccount();
    var hasBg = !!(acc && acc.customBgUrl);
    var srcUrl = hasBg ? acc.customBgUrl : (acc ? skinUrlFor(acc) : '');
    var fallback = hasBg ? ['168, 85, 247', '56, 189, 248'] : ['245, 185, 66', '255, 51, 72'];
    var sub = $('autoColorThemeSub');
    if (sub) sub.textContent = hasBg ? 'Matched Image' : (acc ? 'Matched Skin' : 'Auto Arena');
    extractAmbientFromImage(srcUrl, fallback, function (c1, c2) {
      if (tok !== autoAmbientToken || (state.settings.selectedBg || 'arena') !== 'auto') return;
      applyAmbientMood(c1, c2);
      var prev = $('autoColorThemePreview');
      if (prev) prev.style.background = 'linear-gradient(135deg, rgb(' + c1 + '), rgb(' + c2 + '))';
    });
  }

  function applyTheme(themeKey) {
    themeKey = themeKey || 'arena';
    state.settings.selectedBg = themeKey;
    var stage = $('heroStage');
    if (stage) {
      stage.classList.remove('scene-arena', 'scene-end', 'scene-emerald', 'scene-cobalt', 'scene-auto');
      stage.classList.add('scene-' + themeKey);
    }
    if (themeKey === 'auto') {
      document.body.classList.add('ui-adaptive-tint');
      applyAutoMatchTheme();
    } else {
      var amb = presetAmbients[themeKey] || presetAmbients.arena;
      applyAmbientMood(amb[0], amb[1]);
      document.body.classList.toggle('ui-adaptive-tint', themeKey !== 'arena');
    }
    document.querySelectorAll('.color-theme-card').forEach(function (x) {
      var on = x.dataset.theme === themeKey;
      x.classList.toggle('border-[#ff3348]', on);
      x.classList.toggle('border-[#222c41]', !on);
    });
  }

  function setToggleDom(id, on) {
    var btn = $(id);
    if (!btn) return;
    btn.dataset.on = String(!!on);
    btn.classList.toggle('bg-[#2fc96b]', !!on);
    btn.classList.toggle('bg-[#222c41]', !on);
    var thumb = btn.querySelector('.toggle-thumb');
    if (thumb) thumb.classList.toggle('translate-x-5', !!on);
  }

  function applySettingsToDom() {
    var s = state.settings;
    if ($('ramSlider')) {
      $('ramSlider').value = String(s.ramGb);
      $('ramValueLabel').textContent = Number(s.ramGb).toFixed(1) + ' GB';
    }
    setToggleDom('toggleFullscreen', s.fullscreen);
    if ($('resWidth')) $('resWidth').value = s.resWidth;
    if ($('resHeight')) $('resHeight').value = s.resHeight;
    if ($('launchBehaviorSelect')) $('launchBehaviorSelect').value = s.launchBehavior;
    if ($('simDlSlider')) {
      $('simDlSlider').value = String(s.simDownloads);
      $('simDlLabel').textContent = String(s.simDownloads);
    }
    setToggleDom('toggleCustomCursor', s.customCursor);
    document.body.classList.toggle('custom-cursor-on', !!s.customCursor);
    if (typeof syncRedDotCursor === 'function') syncRedDotCursor(!!s.customCursor);
    else if (!s.customCursor) { var d = $('pvpCursorDot'), h = $('pvpCursorHalo'); if (d) d.style.opacity = '0'; if (h) h.style.opacity = '0'; }
    setToggleDom('toggleHideChar', s.hideCharacter);
    if ($('browserSelect')) $('browserSelect').value = s.preferredBrowser;
    applyTheme(s.selectedBg);
    setBgStyleMode(s.bgStyleMode || 'adaptive');
  }

  // ------------------------------------------------------------------ carousel (skinview3d)

  var carouselNodes = {};
  var prevAccountSides = {};
  var stageWidth = 0;

  function renderCharacterCarousel() {
    var stage = $('charCarouselStage');
    if (!stage) return;
    var n = state.accounts.length;
    var emptyEl = $('carouselEmptyState');
    if (n === 0) {
      Object.keys(carouselNodes).forEach(function (id) { carouselNodes[id].remove(); });
      carouselNodes = {};
      prevAccountSides = {};
      disposeHeroViewer();
      if (!emptyEl) {
        var div = document.createElement('div');
        div.id = 'carouselEmptyState';
        div.className = 'absolute inset-0 flex flex-col items-center justify-center text-center p-6';
        div.innerHTML = '<div class="w-16 h-16 rounded-2xl bg-[#101624] border border-dashed border-[#32415f] flex items-center justify-center mb-3 text-[#8f9bb3]">' +
          '<svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><line x1="19" y1="8" x2="19" y2="14"/><line x1="22" y1="11" x2="16" y2="11"/></svg></div>' +
          '<div class="font-display text-xl font-bold text-white">No Account Added Yet</div>' +
          '<div class="text-xs text-[#8f9bb3] mt-1 max-w-xs">Add an account to play.</div>';
        stage.appendChild(div);
      }
      return;
    }
    if (emptyEl) emptyEl.remove();

    var activeIdx = 0;
    for (var ai = 0; ai < state.accounts.length; ai++) if (state.accounts[ai].active) { activeIdx = ai; break; }
    if (!stageWidth) {
      stageWidth = stage.clientWidth || 680;
      new ResizeObserver(function (list) {
        var w = Math.round(list[0].contentRect.width);
        if (!w || w === stageWidth) return;
        stageWidth = w;
        renderCharacterCarousel();
      }).observe(stage);
    }
    var stageW = stageWidth;
    var spread = Math.min(205, Math.max(140, stageW * 0.30));

    var currentIds = {};
    state.accounts.forEach(function (a) { currentIds[a.id] = true; });
    Object.keys(carouselNodes).forEach(function (id) {
      if (!currentIds[id]) { carouselNodes[id].remove(); delete carouselNodes[id]; }
    });

    state.accounts.forEach(function (acc, idx) {
      var offset = idx - activeIdx;
      if (offset > n / 2) offset -= n;
      if (offset < -n / 2) offset += n;

      var node = carouselNodes[acc.id];
      if (!node) {
        node = document.createElement('div');
        node.className = 'carousel-item cursor-pointer';
        node.dataset.accId = acc.id;
        node.addEventListener('click', function (e) {
          e.stopPropagation();
          // The "Skins & Capes" pill is the only way from the character to the Looks tab.
          if (e.target && e.target.closest && e.target.closest('.skins-pill')) { switchTab('looks'); return; }
          // Read the LIVE active account. The list re-renders when the active account changes.
          var live = getActiveAccount();
          var accId = node.dataset.accId || '';
          if (live && live.id === accId) return; // Center character: click/drag only rotates the 3D model.
          send('switchAccount', { id: accId }).catch(function (err) { showToast(err.message, true); });
        });
        stage.appendChild(node);
        carouselNodes[acc.id] = node;
      }

      var isCenter = offset === 0;
      var absOff = Math.abs(offset);
      var skinUrl = skinUrlFor(acc);
      var capeUrl = capeUrlFor(acc);

      var x = 0, y = 0, sc = 1, op = 1, zi = 30, pe = 'auto';
      if (isCenter) { x = 0; y = -2; sc = 1; op = 1; zi = 30; }
      else if (absOff === 1) { x = offset * spread; y = 22; sc = 0.78; op = 0.90; zi = 20; }
      else if (absOff === 2) { x = Math.sign(offset) * (spread * 1.56); y = 42; sc = 0.52; op = 0.40; zi = 10; }
      else { x = Math.sign(offset) * (spread * 1.9); y = 50; sc = 0.32; op = 0; zi = 1; pe = 'none'; }

      node.classList.toggle('is-center', isCenter);
      node.classList.toggle('is-side', !isCenter);
      node.style.transform = 'translate3d(' + x.toFixed(1) + 'px, ' + y + 'px, 0) scale(' + sc + ')';
      node.style.opacity = String(op);
      node.style.zIndex = String(zi);
      node.style.pointerEvents = pe;

      var pillHtml = isCenter
        ? '<span class="skins-pill char-pop absolute -bottom-2 left-1/2 whitespace-nowrap px-2.5 py-1 rounded-full bg-[#0b0f19]/[0.92] hover:bg-[#ff3348] border border-[#ff3348]/65 text-[10px] font-semibold text-white shadow-lg flex items-center gap-1 transition-colors" style="pointer-events:auto;cursor:pointer"><span>&#10024; Skins &amp; Capes</span></span>'
        : '<span class="char-pop absolute -bottom-2 left-1/2 whitespace-nowrap px-2.5 py-1 rounded-full bg-[#0b0f19]/[0.92] border border-[#222c41] text-[10px] font-semibold text-white shadow-lg flex items-center gap-1" style="pointer-events:none"><span class="text-[#ff3348]">&#8646;</span> Switch</span>';

      var sidePose = offset < 0 ? 'left' : 'right';
      var prevSide = prevAccountSides[acc.id] || null;
      prevAccountSides[acc.id] = isCenter ? 'hero' : sidePose;
      var renderKey = (isCenter ? 'c|hero|' : 's|' + sidePose + '|') + skinUrl + '|' + (capeUrl || 'none') + '|' + acc.name + '|' + (acc.googleLinked ? '1' : '0');
      if (node.dataset.renderKey === renderKey) return;
      node.dataset.renderKey = renderKey;

      // Preserve persistent WebGL canvas before rewriting a node that previously held it
      if (heroViewerCanvas && node.contains(heroViewerCanvas)) {
        heroViewerCanvas.remove();
      }

      if (isCenter) {
        node.innerHTML = '<div class="carousel-inner">' +
          '<div class="px-2.5 py-0.5 rounded-md bg-[#070a12]/80 border border-[#222c41] text-xs font-bold text-white mb-1.5 tracking-wide flex items-center gap-1.5 whitespace-nowrap"><span>' + esc(acc.name) + '</span>' +
          (acc.googleLinked ? '<span class="text-[10px] px-1.5 py-0.5 rounded bg-[#f5b942]/20 text-[#f5b942] font-mono">SYNCED</span>' : '') + '</div>' +
          '<div class="char3d-center" style="width:260px;height:340px"></div>' +
          pillHtml + '</div>';
        var centerBox = node.querySelector('.char3d-center');
        if (centerBox) ensureHeroViewer(centerBox, skinUrl, capeUrl, prevSide);
      } else {
        node.innerHTML = '<div class="carousel-inner">' +
          '<div class="px-2.5 py-0.5 rounded-md bg-[#070a12]/80 border border-[#222c41] text-xs font-bold text-white mb-1.5 tracking-wide flex items-center gap-1.5 whitespace-nowrap"><span>' + esc(acc.name) + '</span></div>' +
          '<div class="char3d-side" style="width:260px;height:340px;display:flex;align-items:center;justify-content:center"><img class="char-snap" width="238" height="312" alt="" style="opacity:0.001;filter:drop-shadow(0 10px 14px rgba(0,0,0,0.62));" /></div>' +
          pillHtml + '</div>';
        var img = node.querySelector('.char-snap');
        (function (image, sUrl, cUrl, pose) {
          getSnapshot(sUrl, cUrl, pose).then(function (url) {
            if (url && image && document.body.contains(image)) { image.src = url; image.style.opacity = '1'; }
          });
        })(img, skinUrl, capeUrl, sidePose);
      }
    });
  }

  // ------------------------------------------------------------------ home / header / dropdown

  function renderHomeState() {
    var acc = getActiveAccount();
    var badge = $('packStatusBadge');
    var installBtn = $('installPackBtn');
    var playGroup = $('playReadyGroup');
    var runningBox = $('runningControlBox');
    var lockExplore = $('navExploreLock');
    var lockLooks = $('navLooksLock');

    // Version labels come from the manifest / installed pack.
    var verSpan = document.querySelector('#heroStage h1 + span');
    if (verSpan) verSpan.textContent = 'v' + state.packVersion;
    var heroSub = document.querySelector('#heroStage h1') ? document.querySelector('#heroStage h1').parentElement.parentElement.querySelector('p') : null;
    if (heroSub) setHtml(heroSub, 'Minecraft ' + esc(state.mcVersion) + ' &bull; Fabric ' + esc(state.fabricVersion) + playTimeText(state.playSeconds));
    var packTitle = document.querySelector('#packInstallModal h3');
    if (packTitle) packTitle.textContent = 'Installing ' + state.packName + ' v' + state.packVersion;
    if ($('packNameHero')) $('packNameHero').textContent = state.packName;

    if (!state.installed) {
      setHtml(badge, '<span class="w-1.5 h-1.5 rounded-full bg-[#f5b942]"></span> Modpack Not Installed');
      installBtn.classList.remove('hidden');
      playGroup.classList.add('hidden');
      runningBox.classList.add('hidden');
      if (!state.running) { /* keep idle */ }
    } else if (state.running) {
      setHtml(badge, '<span class="w-1.5 h-1.5 rounded-full bg-[#2fc96b] animate-pulse"></span> Game Running');
      installBtn.classList.add('hidden');
      playGroup.classList.add('hidden');
      runningBox.classList.remove('hidden');
    } else {
      setHtml(badge, '<span class="w-1.5 h-1.5 rounded-full bg-[#2fc96b]"></span> Ready (v' + esc(state.packVersion) + ')');
      installBtn.classList.add('hidden');
      playGroup.classList.remove('hidden');
      runningBox.classList.add('hidden');
    }

    // Tab locks: Mods needs the modpack. Looks (Skins & Capes) only needs 1 account, even before install.
    lockExplore.classList.toggle('hidden', state.installed);
    if (lockLooks) lockLooks.classList.toggle('hidden', state.accounts.length > 0);

    // Play button: locked until at least 1 Minecraft account exists (Google is NOT required).
    var playBtn = $('playGameBtn');
    if (!acc) {
      setHtml(playBtn, '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><rect x="3" y="11" width="18" height="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg> Add Account to Play');
      playBtn.className = 'px-6 py-3.5 rounded-xl bg-[#141b2c] border border-[#32415f] text-[#8f9bb3] font-bold text-sm flex items-center gap-2 cursor-pointer hover:text-white hover:border-[#ff3348]/60 transition';
      playBtn.dataset.locked = 'true';
    } else {
      setHtml(playBtn, '<svg width="18" height="18" viewBox="0 0 24 24" fill="currentColor"><polygon points="6 3 20 12 6 21 6 3"/></svg> Play');
      playBtn.className = 'engine-btn px-8 py-3.5 rounded-xl btn-crimson font-bold text-base flex items-center gap-2.5 cursor-pointer';
      playBtn.dataset.locked = 'false';
    }

    // Active account header (uses synced website avatar from cached JSON when available)
    var subEl = $('topAccountSub');
    if (acc) {
      $('topAccountName').textContent = acc.name;
      var myCached = getCachedMyStanding(acc);
      renderAvatarInto($('topAvatarInitial'), acc, myCached && myCached.uuid, myCached && myCached.skin, 64);
      subEl.textContent = acc.googleLinked ? 'Synced with Google' : acc.type.split(' ')[0];
      subEl.className = acc.googleLinked ? 'text-[10px] font-medium text-[#2fc96b]' : 'text-[10px] text-[#8f9bb3]';
      $('topSyncDot').className = acc.googleLinked ? 'w-2 h-2 rounded-full bg-[#2fc96b]' : 'w-2 h-2 rounded-full bg-[#f5b942]';
      $('topSyncDot').title = acc.googleLinked ? 'Linked with Google' : 'Not linked with Google';
    } else {
      $('topAccountName').textContent = 'No Account';
      $('topAvatarInitial').textContent = '+';
      subEl.textContent = 'Add Account';
      subEl.className = 'text-[10px] text-[#f5b942]';
      $('topSyncDot').className = 'w-2 h-2 rounded-full bg-[#ff3348]';
      $('topSyncDot').title = 'No account';
    }

    // Character + background
    var wrap = $('heroCharacterWrap');
    wrap.classList.toggle('opacity-0', !!state.settings.hideCharacter);
    wrap.classList.toggle('pointer-events-none', !!state.settings.hideCharacter);

    var stage = $('heroStage');
    var theme = state.settings.selectedBg || 'arena';
    stage.classList.remove('scene-arena', 'scene-end', 'scene-emerald', 'scene-cobalt', 'scene-auto');
    stage.classList.add('scene-' + theme);
    transitionHeroBackground(acc && acc.customBgUrl ? acc.customBgUrl : '');
    if (theme === 'auto') applyAutoMatchTheme();

    renderCharacterCarousel();
    renderRightPanel();
    renderAccountDropdown();
  }

  function renderAccountDropdown() {
    var acc = getActiveAccount();
    var menu = $('accountDropdownMenu');
    var mainView = $('ddMainView');
    var switchView = $('ddSwitchView');
    var chevron = $('topAccChevron');

    menu.classList.toggle('hidden', !state.dropdownOpen);
    chevron.style.transform = state.dropdownOpen ? 'rotate(180deg)' : 'rotate(0deg)';
    menu.style.width = state.dropdownView === 'switch' ? '296px' : '272px';
    mainView.classList.toggle('hidden', state.dropdownView !== 'main');
    switchView.classList.toggle('hidden', state.dropdownView !== 'switch');

    var ddSub = $('ddAccountSub');
    if (acc) {
      var myCachedDd = getCachedMyStanding(acc);
      renderAvatarInto($('ddAvatarInitial'), acc, myCachedDd && myCachedDd.uuid, myCachedDd && myCachedDd.skin, 64);
      $('ddAccountName').textContent = acc.name;
      ddSub.textContent = acc.googleLinked ? 'Synced with Google' : acc.type.split(' ')[0];
      ddSub.className = acc.googleLinked ? 'text-[10px] font-medium text-[#2fc96b] truncate' : 'text-[10px] font-medium text-[#8f9bb3] truncate';
      $('ddStatsHint').textContent = acc.googleLinked ? 'My Profile & Board' : 'Leaderboard';
    } else {
      $('ddAvatarInitial').textContent = '+';
      $('ddAccountName').textContent = 'No Account';
      ddSub.textContent = 'Add an account first';
      ddSub.className = 'text-[10px] font-medium text-[#f5b942] truncate';
      $('ddStatsHint').textContent = 'Leaderboard';
    }
    $('ddAccountsCount').textContent = state.accounts.length + ' saved';
    $('ddLinkedCount').textContent = state.accounts.filter(function (a) { return a.googleLinked; }).length + ' Synced';

    var list = $('ddAccountsList');
    var fresh = setHtml(list, state.accounts.map(function (a) {
      return '<button data-dd-acc="' + esc(a.id) + '" class="dd-acc-item w-full p-2 rounded-xl border ' + (a.active ? 'border-white/20 bg-white/10 shadow-[inset_0_1px_0_rgba(255,255,255,0.14)]' : 'border-transparent hover:border-white/10 hover:bg-white/[0.06]') + ' flex items-center justify-between gap-2 text-left transition cursor-pointer">' +
        '<div class="flex items-center gap-2.5 min-w-0"><div class="w-7 h-7 rounded-lg bg-gradient-to-br from-[#ff3348] to-[#141b2c] border ' + (a.active ? 'border-white/30' : 'border-white/10') + ' flex items-center justify-center text-xs font-bold text-white shrink-0">' + accountFace(a) + '</div>' +
        '<div class="min-w-0"><div class="text-xs font-bold text-white truncate">' + esc(a.name) + '</div>' +
        '<div class="text-[10px] ' + (a.googleLinked ? 'text-[#2fc96b]' : 'text-[#8f9bb3]') + ' truncate">' + (a.googleLinked ? 'Synced with Google' : esc(a.type.split(' ')[0])) + '</div></div></div>' +
        (a.active ? '<span class="px-1.5 py-0.5 rounded bg-white/15 text-white text-[9px] font-bold uppercase shrink-0">Active</span>' : '<span class="w-2 h-2 rounded-full ' + (a.googleLinked ? 'bg-[#2fc96b]' : 'bg-white/20') + ' shrink-0"></span>') +
        '</button>';
    }).join(''));
    if (!fresh) return;

    list.querySelectorAll('.dd-acc-item').forEach(function (btn) {
      markBound(btn, 'click');
      btn.addEventListener('click', function (e) {
        e.stopPropagation();
        state.dropdownOpen = false;
        state.dropdownView = 'main';
        send('switchAccount', { id: btn.dataset.ddAcc }).catch(function (err) { showToast(err.message, true); });
      });
    });
  }

  // ------------------------------------------------------------------ right panel: leaderboard / profile / friends

  var lastRightPanelKey = '';

  function triggerRightPanelAnim(panelEl) {
    if (!panelEl) return;
    panelEl.animate([{ opacity: 0, transform: 'translateY(8px)' }, { opacity: 1, transform: 'none' }], { duration: 240, easing: 'cubic-bezier(0.22, 1, 0.36, 1)' });
  }

  function renderRightPanel() {
    var acc = getActiveAccount();
    var lbPanel = $('rightPanelLeaderboard');
    var profPanel = $('rightPanelProfile');
    var frPanel = $('rightPanelFriends');
    var tabBoard = $('rightTabBoard');
    var tabFriends = $('rightTabFriends');
    var toggleBtn = $('profileBoardToggleBtn');
    var toggleText = $('profileBoardToggleText');
    var mainTitle = $('rightMainTitle');

    if ((!acc || !acc.googleLinked) && state.rightPrimary === 'profile') state.rightPrimary = 'leaderboard';

    var nextRightKey = (acc ? acc.id : 'none') + '|' + state.rightTab + '|' + state.rightPrimary + '|' + state.lbFilter;
    var shouldAnim = (lastRightPanelKey !== '' && lastRightPanelKey !== nextRightKey);
    lastRightPanelKey = nextRightKey;

    lbPanel.classList.add('hidden');
    profPanel.classList.add('hidden');
    frPanel.classList.add('hidden');

    var shownPanel = lbPanel;
    if (state.rightTab === 'friends') {
      frPanel.classList.remove('hidden');
      shownPanel = frPanel;
      renderFriends();
    } else if (state.rightPrimary === 'profile' && acc && acc.googleLinked) {
      profPanel.classList.remove('hidden');
      shownPanel = profPanel;
      renderProfile(acc);
    } else {
      lbPanel.classList.remove('hidden');
      shownPanel = lbPanel;
      renderLeaderboard();
    }
    if (shouldAnim) triggerRightPanelAnim(shownPanel);

    var isProfilePrimary = !!(acc && acc.googleLinked && state.rightPrimary === 'profile');
    mainTitle.textContent = isProfilePrimary ? 'My Profile' : 'Leaderboard';

    tabBoard.classList.toggle('active', state.rightTab !== 'friends');
    tabFriends.classList.toggle('active', state.rightTab === 'friends');

    if (!acc || !acc.googleLinked) {
      toggleBtn.className = 'px-3 py-1.5 rounded-lg btn-crimson text-xs font-bold flex items-center gap-1.5 cursor-pointer whitespace-nowrap';
      toggleText.textContent = 'Link Google';
    } else if (isProfilePrimary) {
      toggleBtn.className = 'px-3 py-1.5 rounded-lg btn-ghost-pvp text-xs font-bold flex items-center gap-1.5 cursor-pointer whitespace-nowrap';
      toggleText.textContent = 'Leaderboard';
    } else {
      toggleBtn.className = 'px-3 py-1.5 rounded-lg btn-crimson text-xs font-bold flex items-center gap-1.5 cursor-pointer whitespace-nowrap';
      toggleText.textContent = 'My Profile';
    }
  }

  var SITE_SKIN_RE = /^(f:[A-Za-z0-9_-]{256}|n:[A-Za-z0-9_]{3,16})$/;
  var SITE_PREMIUM_UUID = /^[0-9a-f]{8}-?[0-9a-f]{4}-?4[0-9a-f]{3}-?[89ab][0-9a-f]{3}-?[0-9a-f]{12}$/i;
  var siteFaceCache = {};

  function websiteFaceUrl(skin) {
    if (siteFaceCache[skin]) return siteFaceCache[skin];
    try {
      var b64 = skin.slice(2).replace(/-/g, '+').replace(/_/g, '/');
      while (b64.length % 4) b64 += '=';
      var bin = atob(b64);
      if (bin.length === 192) {
        var rects = '';
        for (var i = 0; i < 64; i++) {
          var r = bin.charCodeAt(i * 3), g = bin.charCodeAt(i * 3 + 1), b = bin.charCodeAt(i * 3 + 2);
          var hex = ((r << 16) | (g << 8) | b).toString(16);
          while (hex.length < 6) hex = '0' + hex;
          rects += '<rect x="' + (i % 8) + '" y="' + ((i / 8) | 0) + '" width="1.02" height="1.02" fill="#' + hex + '"/>';
        }
        var svg = 'data:image/svg+xml;utf8,' + encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 8 8" shape-rendering="crispEdges">' + rects + '</svg>');
        siteFaceCache[skin] = svg;
        return svg;
      }
    } catch (e) { }
    return '';
  }

  function websiteAvatarUrl(name, uuid, skin, size) {
    var sz = size || 64;
    var sk = String(skin || '');
    if (SITE_SKIN_RE.test(sk)) {
      if (sk.charAt(0) === 'f') { var f = websiteFaceUrl(sk); if (f) return f; }
      else return 'https://mc-heads.net/avatar/' + encodeURIComponent(sk.slice(2)) + '/' + sz;
    }
    var id = SITE_PREMIUM_UUID.test(String(uuid || '')) ? String(uuid).replace(/-/g, '') : (name || '');
    return id ? ('https://mc-heads.net/avatar/' + encodeURIComponent(id) + '/' + sz) : '';
  }

  function findLeaderboardEntryFor(acc) {
    if (!acc || !acc.name) return null;
    var target = acc.name.toLowerCase();
    var keys = [state.lbFilter, 'overall', 'today', 'weekly'];
    for (var i = 0; i < keys.length; i++) {
      var d = state.lbCache[keys[i]];
      if (d && Array.isArray(d.entries)) {
        for (var j = 0; j < d.entries.length; j++) {
          var e = d.entries[j];
          if (e && e.name && e.name.toLowerCase() === target) return e;
        }
      }
    }
    return null;
  }

  function getCachedMyStanding(acc) {
    if (!acc || !acc.name) return null;
    var target = acc.name.toLowerCase();
    var keys = [state.lbFilter, 'overall', 'today', 'weekly'];
    for (var i = 0; i < keys.length; i++) {
      var d = state.lbCache[keys[i]];
      if (d && d.my && d.my.name && d.my.name.toLowerCase() === target) return d.my;
    }
    return null;
  }

  function resolveAvatarSkinAndUuid(acc, primaryObj) {
    var entry = findLeaderboardEntryFor(acc);
    var skin = (primaryObj && primaryObj.skin) || (entry && entry.skin) || '';
    var uuid = (primaryObj && primaryObj.uuid) || (entry && entry.uuid) || '';
    return { skin: skin, uuid: uuid };
  }

  function avatarImgHtml(name, uuid, skin, size, cls) {
    var url = websiteAvatarUrl(name, uuid, skin, size || 64);
    var init = esc((name || '?').charAt(0).toUpperCase());
    if (!url) return init;
    return '<img src="' + esc(url) + '" alt="' + init + '" class="' + (cls || 'w-full h-full object-cover rounded-[inherit]') + '" style="image-rendering:pixelated" onerror="this.parentNode.textContent=this.alt" />';
  }

  // The face of the skin the account wears in the launcher; '' when it has none.
  function accountFaceHtml(acc) {
    var url = acc.skin === 'custom' ? acc.skinUrl : realSkinUrls[acc.name.toLowerCase()];
    if (!url) return '';
    return '<div class="w-full h-full" style="border-radius:inherit;image-rendering:pixelated;background:url(' + esc(url) + ') 71.43% 14.29%/800% 800%,url(' + esc(url) + ') 14.29% 14.29%/800% 800%"></div>';
  }

  function accountFace(acc) {
    return accountFaceHtml(acc) || avatarImgHtml(acc.name, '', '', 64);
  }

  function renderAvatarInto(el, acc, uuid, skin, size) {
    if (!el) return;
    el.classList.add('overflow-hidden');
    setHtml(el, accountFaceHtml(acc) || avatarImgHtml(acc.name, uuid, skin, size || 64, 'w-full h-full object-cover block'));
  }

  function refreshLeaderboard(filter) {
    filter = filter || state.lbFilter;
    if (state.lbCache[filter] || state.lbPending[filter]) return;
    state.lbPending[filter] = true;
    send('getLeaderboard', { filter: filter }).then(function (data) {
      state.lbPending[filter] = false;
      state.lbCache[filter] = data || { status: 'offline', entries: [], my: null };
      var acc = getActiveAccount();
      if (acc) {
        var myMatch = (data && data.my && data.my.name && data.my.name.toLowerCase() === acc.name.toLowerCase()) ? data.my : getCachedMyStanding(acc);
        var av = resolveAvatarSkinAndUuid(acc, myMatch);
        if (av.skin || av.uuid) {
          renderAvatarInto($('topAvatarInitial'), acc, av.uuid, av.skin, 64);
          renderAvatarInto($('ddAvatarInitial'), acc, av.uuid, av.skin, 64);
          renderAvatarInto($('profAvatar'), acc, av.uuid, av.skin, 96);
        }
      }
      if (filter === state.lbFilter) renderRightPanel();
      else renderLeaderboard();
    }).catch(function () {
      state.lbPending[filter] = false;
      state.lbCache[filter] = { filter: filter, status: 'offline', entries: [], my: null, season: '' };
      renderLeaderboard();
    });
  }

  function renderLeaderboard() {
    var data = state.lbCache[state.lbFilter];
    var container = $('leaderboardRows');
    var pinnedWrap = $('pinnedMyRankWrap');
    var pinnedRow = $('pinnedMyRankRow');
    var pinnedDelta = $('pinnedNextDelta');
    var footer = $('lbFooterStatus');
    if (!data) {
      container.innerHTML = '<div class="text-center py-10 text-xs text-[#8f9bb3]">Loading leaderboard...</div>';
      pinnedWrap.classList.add('hidden');
      if (footer) footer.textContent = 'Connecting to pvp-practice.pages.dev...';
      refreshLeaderboard(state.lbFilter);
      return;
    }

    var acc = getActiveAccount();
    var entries = Array.isArray(data.entries) ? data.entries : [];
    if (!entries.length) {
      setHtml(container, '<div class="text-center py-10 text-xs text-[#8f9bb3]">' +
        (data.status === 'ok' ? 'No ranked players on this board yet.' : 'The rankings server cannot be reached right now. Try again in a minute.') + '</div>');
    } else {
      setHtml(container, entries.map(function (p) {
        var isMe = !!(acc && p.name && p.name.toLowerCase() === acc.name.toLowerCase());
        var color = p.rank === 1 ? '#f5b942' : p.rank === 2 ? '#e2e8f0' : p.rank === 3 ? '#f97316' : '#8f9bb3';
        return '<div class="px-3.5 py-2.5 rounded-xl border transition ' + (isMe ? 'bg-white/[0.09] border-white/[0.22] shadow-[inset_0_1px_0_rgba(255,255,255,0.14)]' : 'bg-[#101624]/[0.88] border-white/[0.08] hover:bg-white/[0.05] hover:border-white/15') + ' flex items-center justify-between gap-2.5">' +
          '<div class="flex items-center gap-3 min-w-0"><span class="font-display text-base font-bold w-8 text-center shrink-0" style="color:' + (isMe ? '#ffffff' : color) + '">#' + p.rank + '</span>' +
          '<div class="w-8 h-8 rounded-lg bg-[#141b2c] border border-white/[0.12] flex items-center justify-center text-xs font-bold text-white shrink-0 overflow-hidden">' + avatarImgHtml(p.name, p.uuid, p.skin, 64) + '</div>' +
          '<div class="min-w-0"><div class="text-[13px] font-bold text-white truncate leading-snug">' + esc(p.name) + ' ' + (isMe ? '<span class="text-[11px] font-semibold text-[#2fc96b]">(You)</span>' : '') + '</div>' +
          '<div class="text-[11px] text-[#8f9bb3] mt-0.5">&#128293; ' + (p.streak || 0) + 'd streak</div></div></div>' +
          '<div class="flex items-center gap-2.5 shrink-0"><span class="font-mono text-[13px] font-bold text-white">' + fmtNum(p.points) + '</span>' +
          '<span class="px-2 py-0.5 rounded-md bg-[#f5b942]/15 text-[#f5b942] border border-[#f5b942]/30 text-[11px] font-bold">' + esc(p.tier || '-') + '</span></div></div>';
      }).join(''));
    }

    // Sticky pinned "Your Global Standing" bar when the player's rank is outside Top 10.
    var my = data.my;
    if (my && my.rank > 10 && acc) {
      pinnedWrap.classList.remove('hidden');
      pinnedDelta.textContent = my.pointsToNext > 0 ? '+' + fmtNum(my.pointsToNext) + ' pts to #' + fmtNum(Math.max(1, my.rank - 1)) : 'Top 10 is within reach';
      pinnedRow.innerHTML = '<div class="flex items-center gap-3 min-w-0">' +
        '<span class="font-display text-base font-bold text-[#ff3348] shrink-0">#' + fmtNum(my.rank) + '</span>' +
        '<div class="w-8 h-8 rounded-lg bg-gradient-to-br from-[#ff3348] to-[#141b2c] border border-[#ff3348]/60 flex items-center justify-center text-xs font-bold text-white shrink-0 overflow-hidden">' + avatarImgHtml(acc.name, my.uuid, my.skin, 64) + '</div>' +
        '<div class="min-w-0"><div class="text-[13px] font-bold text-white truncate leading-snug">' + esc(acc.name) + ' <span class="text-[11px] font-semibold text-[#2fc96b]">(You)</span></div>' +
        '<div class="text-[11px] text-[#8f9bb3] mt-0.5">&#128293; ' + (my.streak || 0) + 'd streak &bull; ' + (acc.googleLinked ? 'Ranked' : 'Link Google to save') + '</div></div></div>' +
        '<div class="flex items-center gap-2.5 shrink-0"><span class="font-mono text-[13px] font-bold text-white">' + fmtNum(my.points) + '</span>' +
        '<span class="px-2 py-0.5 rounded-md bg-[#ff3348]/20 text-[#ff6b7d] border border-[#ff3348]/40 text-[11px] font-bold">' + esc(my.tier || '-') + '</span></div>';
    } else {
      pinnedWrap.classList.add('hidden');
    }

    if (footer) {
      var statusText = data.status === 'ok' ? 'Top 10' : 'Offline';
      footer.innerHTML = esc(statusText) + (data.season ? ' \u2022 ' + esc(data.season) : '');
    }
  }

  var MCTIER_MODES = [
    ['sword', 'Sword'], ['axe', 'Axe'], ['mace', 'Mace'], ['crystal', 'Crystal'],
    ['cpvp', 'CPvP'], ['uhc', 'UHC'], ['pot', 'Pot'], ['nethop', 'NethOP'],
    ['smp', 'SMP'], ['cart', 'Cart'], ['spear', 'Spear'], ['rocket', 'Rocket'],
    ['elytra', 'Elytra'], ['diasmp', 'Dia SMP']
  ];
  var MCTIER_NAMES = ['LT5', 'HT5', 'LT4', 'HT4', 'LT3', 'HT3', 'LT2', 'HT2', 'LT1', 'HT1'];
  function mctierIndex(t) {
    if (typeof t === 'number') return Math.max(0, Math.min(9, t));
    var i = MCTIER_NAMES.indexOf(String(t || '').toUpperCase());
    return i < 0 ? 0 : i;
  }
  function mctierBadgeClass(t) {
    var i = mctierIndex(t);
    if (i >= 8) return 'bg-[#f5b942]/20 text-[#f5b942]';
    if (i >= 6) return 'bg-[#ff3348]/20 text-[#ff6b7d]';
    if (i >= 4) return 'bg-purple-500/20 text-purple-300';
    if (i >= 2) return 'bg-sky-500/20 text-sky-300';
    return 'bg-[#2fc96b]/15 text-[#8f9bb3]';
  }

  function renderProfileModeRanks(my) {
    var box = $('profModeRanks');
    if (!box) return;
    if (!my) {
      box.innerHTML = '<div class="col-span-full p-3 rounded-xl bg-[#101624] border border-[#222c41] text-xs text-[#8f9bb3]">No cached rank found for this player yet. Sign in on pvp-practice.pages.dev and play a ranked match to get a rank.</div>';
      return;
    }
    var byMode = {};
    (Array.isArray(my.modes) ? my.modes : []).forEach(function (m) { if (m && m.mode) byMode[m.mode] = m; });
    var playedCount = 0;
    var cards = MCTIER_MODES.map(function (pair) {
      var m = byMode[pair[0]];
      var played = !!(m && (m.played || m.points > 0 || (m.wins || 0) + (m.losses || 0) > 0));
      if (played) playedCount++;
      var badge = played
        ? '<span class="px-2 py-0.5 rounded-md ' + mctierBadgeClass(m.tierName != null ? m.tierName : m.tier) + ' text-[11px] font-bold">' + esc(m.tierName || 'LT5') + '</span>'
        : '<span class="px-2 py-0.5 rounded-md bg-[#141b2c] border border-[#222c41] text-[#8f9bb3] text-[11px] font-bold" title="Not played yet">&mdash;</span>';
      return '<div class="px-3 py-2.5 rounded-xl bg-[#101624] border border-white/[0.08] flex items-center justify-between gap-2"><span class="text-[13px] font-medium text-gray-200 truncate">' + esc(pair[1]) + '</span>' + badge + '</div>';
    }).join('');
    var summaryTile = '<div class="px-3 py-2.5 rounded-xl bg-gradient-to-r from-[#ff3348]/[0.12] to-[#101624] border border-[#ff3348]/30 flex items-center justify-between gap-2"><span class="text-[13px] font-semibold text-white truncate">Tiered</span><span class="px-2 py-0.5 rounded-md bg-[#ff3348]/20 text-[#ff6b7d] text-[11px] font-bold">' + playedCount + '/' + MCTIER_MODES.length + '</span></div>';
    box.innerHTML = (playedCount > 0 ? '' : '<div class="col-span-full p-3 rounded-xl bg-[#101624] border border-[#222c41] text-xs text-[#8f9bb3]">No MCTiers mode ranks cached for ' + esc(my.name || 'this player') + ' yet. Play a ranked match to get a tier.</div>') + cards + summaryTile;
  }

  function renderProfile(acc) {
    $('profName').textContent = acc.name;
    var data = state.lbCache[state.lbFilter];
    var my = (data && data.my && data.my.name && data.my.name.toLowerCase() === acc.name.toLowerCase())
      ? data.my
      : getCachedMyStanding(acc);
    var av = resolveAvatarSkinAndUuid(acc, my);
    renderAvatarInto($('profAvatar'), acc, av.uuid, av.skin, 96);
    var rankTitleEl = $('profRankTitle');
    if (rankTitleEl) rankTitleEl.textContent = my ? (my.rankTitle || my.tier || 'Unranked') : 'Unranked';
    var stats = document.querySelectorAll('#rightPanelProfile .grid.grid-cols-3 .font-display');
    if (stats.length >= 3) {
      stats[0].textContent = my && my.rank > 0 ? '#' + fmtNum(my.rank) : '-';
      stats[1].textContent = my ? fmtNum(my.points) : '-';
      stats[2].textContent = my ? ('\uD83D\uDD25 ' + (my.streak || 0)) : '-';
    }
    renderProfileModeRanks(my);
  }

  function renderFriends() {
    var box = $('friendsContent');
    var friendsCountSpan = $('friendsCountSpan');
    if (friendsCountSpan) friendsCountSpan.textContent = state.friends.length;
    $('reqCountSpan').textContent = state.friendRequests.length;
    var badge = $('friendsBadge');
    badge.textContent = state.friendRequests.length;
    badge.classList.toggle('hidden', state.friendRequests.length === 0);

    if (state.friendsTab === 'list') {
      box.innerHTML = state.friends.length ? state.friends.map(function (f) {
        return '<div class="p-3 rounded-xl bg-[#101624] border border-[#222c41] flex items-center justify-between gap-2"><div class="flex items-center gap-2.5 min-w-0"><div class="w-7 h-7 rounded-lg bg-[#141b2c] border border-[#222c41] flex items-center justify-center text-xs font-bold text-white shrink-0 overflow-hidden">' + avatarImgHtml(f.name, f.uuid, f.skin, 64) + '</div><div class="text-xs font-bold text-white truncate">' + esc(f.name) + '</div></div>' +
          '<div class="text-[11px] text-[#8f9bb3] shrink-0">' + fmtNum(f.points) + ' pts' + (f.tier ? ' &bull; ' + esc(f.tier) : '') + '</div></div>';
      }).join('') : '<div class="text-center py-8 text-xs text-[#8f9bb3]">' + (state.friendsMessage ? esc(state.friendsMessage) : 'No friends synced yet.<br>Link with Google to sync Friends &amp; Rivals from pvp-practice.pages.dev.') + '</div>';
    } else if (state.friendsTab === 'requests') {
      box.innerHTML = state.friendRequests.length ? state.friendRequests.map(function (r) {
        return '<div class="p-3 rounded-xl bg-[#101624] border border-[#222c41] flex items-center justify-between gap-2"><div class="text-xs font-bold text-white">' + esc(r.name) + '</div>' +
          '<div class="text-[11px] text-[#8f9bb3]">' + fmtNum(r.points) + ' pts</div></div>';
      }).join('') : '<div class="text-center py-8 text-xs text-[#8f9bb3]">' + (state.friendsMessage && state.friends.length === 0 && !state.friendRequests.length ? esc(state.friendsMessage) : 'No pending friend requests.') + '</div>';
    } else {
      box.innerHTML = '<div class="text-center py-8 text-xs text-[#8f9bb3]">Open pvp-practice.pages.dev to start a rank race with a friend.</div>';
    }
  }

  // Friends come from the website hub API with the linked website session token (cached 5 min in C#).
  function refreshFriends(force) {
    var acc = getActiveAccount();
    if (!acc || !acc.googleLinked) {
      state.friendsLoadedFor = '';
      state.friends = [];
      state.friendRequests = [];
      state.friendsMessage = '';
      renderFriends();
      return;
    }
    if (!force && state.friendsLoadedFor === acc.id) return;
    state.friendsLoadedFor = acc.id;
    send('getFriends').then(function (res) {
      var live = getActiveAccount();
      if (!live || live.id !== acc.id) return;
      state.friends = Array.isArray(res && res.friends) ? res.friends : [];
      state.friendRequests = Array.isArray(res && res.requests) ? res.requests : [];
      state.friendsMessage = (res && res.message) || '';
      renderFriends();
    }).catch(function (err) {
      state.friendsLoadedFor = '';
      state.friendsMessage = err.message;
      renderFriends();
    });
  }

  // ------------------------------------------------------------------ mods

  function updateModsModeUI() {
    var mb = $('browseModrinthBtn');
    var ib = $('filterInstalledBtn');
    var inp = $('modSearchInput');
    if (mb) mb.classList.toggle('active', !state.onlyInstalledMods);
    if (ib) ib.classList.toggle('active', !!state.onlyInstalledMods);
    if (inp) {
      var catLabel = state.modCategory === 'resourcepacks' ? 'resource packs' : (state.modCategory === 'shaders' ? 'shaders' : 'mods');
      inp.placeholder = state.onlyInstalledMods ? ('Filter installed ' + catLabel + '...') : ('Search ' + catLabel + ' on Modrinth...');
    }
  }

  function findModById(id) {
    if (!id) return null;
    var lists = [state.modsResults || [], state.modsExtra || [], state.modsCore || []];
    for (var l = 0; l < lists.length; l++) {
      for (var i = 0; i < lists[l].length; i++) {
        if (lists[l][i].id === id || lists[l][i].projectId === id) return lists[l][i];
      }
    }
    return null;
  }

  function renderModInstallBanner() {
    var banner = $('modInstallBanner');
    if (!banner) return;
    var keys = Object.keys(state.modBusy || {});
    if (!keys.length) {
      banner.classList.add('hidden');
      return;
    }
    var active = state.modBusy[keys[0]];
    banner.classList.remove('hidden');
    var titleEl = $('modInstallBannerTitle');
    var stepEl = $('modInstallBannerStep');
    var barEl = $('modInstallBannerBar');
    var pctEl = $('modInstallBannerPct');
    if (titleEl) titleEl.textContent = (active.mode === 'removing' ? 'Removing ' : 'Installing ') + (active.title || 'Modrinth item');
    if (stepEl) stepEl.textContent = active.step || (active.mode === 'removing' ? 'Removing files...' : 'Downloading...');
    var pct = Math.max(0, Math.min(100, Math.round(active.pct || 0)));
    if (barEl) barEl.style.width = pct + '%';
    if (pctEl) pctEl.textContent = pct + '%';
  }

  // Progress ticks only touch the banner bar, percent and step text. The grid is never re-rendered here.
  function updateModInstallProgressDom(data) {
    var stepEl = $('modInstallBannerStep');
    var barEl = $('modInstallBannerBar');
    var pctEl = $('modInstallBannerPct');
    if (stepEl) stepEl.textContent = data.step || 'Downloading...';
    var pct = Math.max(0, Math.min(100, Math.round(data.pct || 0)));
    if (barEl) barEl.style.width = pct + '%';
    if (pctEl) pctEl.textContent = pct + '%';
  }

  function updateModDetailProgress() {
    var wrap = $('modDetailProgressWrap');
    var d = state.activeModDetail;
    if (!wrap || !d) return;
    var pid = d.projectId || d.id;
    var busy = pid ? state.modBusy[pid] : null;
    if (!busy) {
      wrap.classList.add('hidden');
      return;
    }
    wrap.classList.remove('hidden');
    var pct = Math.max(0, Math.min(100, Math.round(busy.pct || 0)));
    if ($('modDetailProgressStep')) $('modDetailProgressStep').textContent = busy.step || 'Downloading...';
    if ($('modDetailProgressPct')) $('modDetailProgressPct').textContent = pct + '%';
    if ($('modDetailProgressBar')) $('modDetailProgressBar').style.width = pct + '%';
  }

  function updateModDetailAction() {
    var btn = $('modDetailActionBtn');
    var d = state.activeModDetail;
    if (!btn || !d) return;
    var pid = d.projectId || d.id;
    var busy = pid ? state.modBusy[pid] : null;
    if (d.core) {
      btn.disabled = true;
      btn.className = 'px-2 py-2 text-xs font-semibold text-[#2fc96b] bg-transparent border-0 cursor-default';
      btn.textContent = '\u2713 Installed';
    } else if (busy) {
      btn.disabled = true;
      btn.className = 'px-5 py-2 rounded-xl btn-ghost-pvp text-xs font-bold opacity-90 cursor-wait min-w-[120px]';
      btn.textContent = busy.mode === 'removing' ? 'Removing...' : ('Installing ' + Math.round(busy.pct || 0) + '%');
    } else if (d.installed) {
      btn.disabled = false;
      btn.className = 'px-4 py-2 rounded-xl bg-[#ff3348]/15 hover:bg-[#ff3348] text-[#ff6b7d] hover:text-white border border-[#ff3348]/45 text-xs font-bold cursor-pointer transition min-w-[110px]';
      btn.textContent = 'Remove';
    } else {
      btn.disabled = false;
      btn.className = 'px-5 py-2 rounded-xl btn-crimson text-xs font-bold cursor-pointer min-w-[120px]';
      btn.textContent = 'Install';
    }
    updateModDetailProgress();
  }

  function findAddedMod(id) {
    return (state.modsExtra || []).filter(function (m) { return m.id === id; })[0] || null;
  }

  function applyAddedMods(res) {
    state.modsExtra = res.extra || [];
    state.mods = [].concat(state.modsCore, state.modsExtra, state.modsResults);
    renderModrinth();
  }

  function switchMod(id, on, name) {
    return send('modToggle', { id: id, on: on }).then(function (res) {
      applyAddedMods(res);
      showToast((name || 'Mod') + (on ? ' is on.' : ' is off.'));
    }).catch(function (err) { showToast(err.message, true); throw err; });
  }

  function installOrRemoveMod(mod) {
    if (!mod || mod.core) return;
    if (mod.own) {
      send('modRemoveOwn', { id: mod.id }).then(function (res) {
        applyAddedMods(res);
        showToast(mod.name + ' is in the Recycle Bin.');
      }).catch(function (err) { showToast(err.message, true); });
      return;
    }
    var pid = mod.projectId || mod.id;
    if (!pid || state.modBusy[pid]) return;
    var isRemoving = !!mod.installed;
    state.modBusy[pid] = {
      mode: isRemoving ? 'removing' : 'installing',
      title: mod.name || mod.title || pid,
      step: isRemoving ? 'Removing files...' : 'Connecting to Modrinth...',
      pct: isRemoving ? 40 : 8
    };
    renderModInstallBanner();
    renderModrinth();
    updateModDetailAction();
    if (isRemoving) {
      send('modrinthRemove', { projectId: pid, query: state.modQuery, category: state.modCategory }, 120000).then(function (list) {
        delete state.modBusy[pid];
        markInstalled(pid, false);
        applyModsList(list);
        if (state.activeModDetail && (state.activeModDetail.projectId === pid || state.activeModDetail.id === pid)) {
          state.activeModDetail.installed = false;
        }
        showToast('Removed ' + (mod.name || mod.title));
        renderModInstallBanner();
        renderModrinth();
        updateModDetailAction();
      }).catch(function (err) {
        delete state.modBusy[pid];
        renderModInstallBanner();
        renderModrinth();
        updateModDetailAction();
        showToast((err && err.message) || 'Remove failed.', true);
      });
    } else {
      state.modCancelRequested[pid] = false;
      send('modrinthInstall', { projectId: pid, title: mod.name || mod.title, category: mod.cat || state.modCategory, query: state.modQuery }, 300000).then(function (list) {
        var wasCancelled = !!state.modCancelRequested[pid];
        delete state.modCancelRequested[pid];
        delete state.modBusy[pid];
        if (wasCancelled) {
          renderModInstallBanner();
          renderModrinth();
          updateModDetailAction();
          return;
        }
        markInstalled(pid, true);
        applyModsList(list);
        if (state.activeModDetail && (state.activeModDetail.projectId === pid || state.activeModDetail.id === pid)) {
          state.activeModDetail.installed = true;
        }
        showToast('Installed ' + (mod.name || mod.title) + ' from Modrinth!');
        renderModInstallBanner();
        renderModrinth();
        updateModDetailAction();
      }).catch(function (err) {
        var wasCancelled = !!state.modCancelRequested[pid];
        delete state.modCancelRequested[pid];
        delete state.modBusy[pid];
        renderModInstallBanner();
        renderModrinth();
        updateModDetailAction();
        if (!wasCancelled) showToast((err && err.message) || 'Install failed.', true);
      });
    }
  }

  function renderModMarkdown(md) {
    if (!md) return '<div class="text-[#8f9bb3]">No detailed description provided by the author.</div>';
    var raw = String(md).replace(/\r\n/g, '\n');
    // Collapse multi-line linked badge markdown like [\n![alt](img)\n](url)
    raw = raw.replace(/\[\s*!\[([^\]]*)\]\((https?:\/\/[^\s)]+)\)\s*\]\((https?:\/\/[^\s)]+)\)/g, '[![$1]($2)]($3)');
    var lines = raw.split('\n');
    var out = [];
    var inList = false;
    function formatInline(s) {
      var safe = esc(s);
      safe = safe.replace(/\[\s*!\[([^\]]*)\]\((https?:\/\/[^\s)]+)\)\s*\]\((https?:\/\/[^\s)]+)\)/g, '<a href="$3" data-ext-url="$3" class="mod-ext-link inline-block my-1 mr-1.5"><img src="$2" alt="$1" class="max-h-12 rounded-lg border border-[#222c41] inline-block" /></a>');
      safe = safe.replace(/!\[([^\]]*)\]\((https?:\/\/[^\s)]+)\)/g, '<img src="$2" alt="$1" data-zoom-img="$2" data-zoom-cap="$1" class="mod-about-img max-w-full rounded-lg my-2 border border-[#222c41] cursor-zoom-in" />');
      safe = safe.replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, '<a href="$2" data-ext-url="$2" class="mod-ext-link text-[#58a6ff] hover:underline">$1</a>');
      safe = safe.replace(/`([^`]+)`/g, '<code class="px-1.5 py-0.5 rounded bg-[#141b2c] text-[#f5b942] font-mono text-[11px]">$1</code>');
      safe = safe.replace(/\*\*([^*]+)\*\*/g, '<strong class="text-white font-semibold">$1</strong>');
      safe = safe.replace(/__([^_]+)__/g, '<strong class="text-white font-semibold">$1</strong>');
      return safe;
    }
    for (var i = 0; i < lines.length; i++) {
      var line = lines[i].trim();
      if (!line || line === '---' || line === '***') {
        if (inList) { out.push('</ul>'); inList = false; }
        continue;
      }
      var imgTag = line.match(/<img[^>]+src=["'](https?:\/\/[^"']+)["'][^>]*>/i);
      if (imgTag) {
        if (inList) { out.push('</ul>'); inList = false; }
        var altMatch = line.match(/alt=["']([^"']*)["']/i);
        var altText = altMatch ? altMatch[1] : '';
        out.push('<img src="' + esc(imgTag[1]) + '" alt="' + esc(altText) + '" data-zoom-img="' + esc(imgTag[1]) + '" data-zoom-cap="' + esc(altText) + '" class="mod-about-img max-w-full rounded-lg my-2 border border-[#222c41] cursor-zoom-in" />');
        continue;
      }
      if (/^<[^>]+>$/.test(line)) continue;
      var h = line.match(/^(#{1,4})\s+(.+)$/);
      if (h) {
        if (inList) { out.push('</ul>'); inList = false; }
        var sz = h[1].length === 1 ? 'text-sm font-bold text-white pt-1' : 'text-xs font-bold text-white pt-1';
        out.push('<div class="' + sz + '">' + formatInline(h[2]) + '</div>');
        continue;
      }
      var li = line.match(/^[-*]\s+(.+)$/);
      if (li) {
        if (!inList) { out.push('<ul class="list-disc pl-4 space-y-1">'); inList = true; }
        out.push('<li>' + formatInline(li[1]) + '</li>');
        continue;
      }
      if (inList) { out.push('</ul>'); inList = false; }
      out.push('<p>' + formatInline(line) + '</p>');
    }
    if (inList) out.push('</ul>');
    return out.join('');
  }

  var lbState = { items: [], index: 0, scale: 1, tx: 0, ty: 0, dragging: false, sx: 0, sy: 0 };

  function applyLightboxTransform() {
    var img = $('modLightboxImg');
    if (!img) return;
    if (lbState.scale <= 1) { lbState.scale = 1; lbState.tx = 0; lbState.ty = 0; }
    img.style.transform = 'translate(' + Math.round(lbState.tx) + 'px, ' + Math.round(lbState.ty) + 'px) scale(' + lbState.scale.toFixed(2) + ')';
    img.style.cursor = lbState.scale > 1 ? (lbState.dragging ? 'grabbing' : 'grab') : 'zoom-in';
    if ($('modLightboxZoomPct')) $('modLightboxZoomPct').textContent = Math.round(lbState.scale * 100) + '%';
  }

  function setLightboxZoom(nextScale) {
    lbState.scale = Math.max(1, Math.min(4, nextScale));
    if (lbState.scale === 1) { lbState.tx = 0; lbState.ty = 0; }
    applyLightboxTransform();
  }

  function showLightboxIndex(idx) {
    if (!lbState.items.length) return;
    lbState.index = (idx + lbState.items.length) % lbState.items.length;
    var item = lbState.items[lbState.index];
    lbState.scale = 1; lbState.tx = 0; lbState.ty = 0;
    if ($('modLightboxImg')) $('modLightboxImg').src = item.url;
    if ($('modLightboxCaption')) $('modLightboxCaption').textContent = item.caption || '';
    if ($('modLightboxCounter')) $('modLightboxCounter').textContent = lbState.items.length > 1 ? ((lbState.index + 1) + ' / ' + lbState.items.length) : '';
    var multi = lbState.items.length > 1;
    if ($('modLightboxPrev')) $('modLightboxPrev').classList.toggle('hidden', !multi);
    if ($('modLightboxNext')) $('modLightboxNext').classList.toggle('hidden', !multi);
    applyLightboxTransform();
  }

  function openModLightbox(url, caption, items, index) {
    var lb = $('modGalleryLightbox');
    if (!lb || !url) return;
    lbState.items = (Array.isArray(items) && items.length) ? items : [{ url: url, caption: caption || '' }];
    showLightboxIndex(typeof index === 'number' ? index : 0);
    lb.classList.remove('hidden');
  }

  function closeModLightbox() {
    var lb = $('modGalleryLightbox');
    if (lb) lb.classList.add('hidden');
    lbState.dragging = false;
  }

  function closeModDetailModal() {
    var m = $('modDetailModal');
    if (m) m.classList.add('hidden');
    state.activeModDetail = null;
  }

  function openModDetailModal(mod) {
    if (!mod) return;
    var modal = $('modDetailModal');
    if (!modal) return;
    var pid = mod.projectId || (mod.core ? '' : mod.id);
    state.activeModDetail = {
      id: mod.id,
      projectId: pid,
      name: mod.name,
      author: mod.author,
      cat: mod.cat || state.modCategory,
      installed: !!mod.installed,
      core: !!mod.core,
      projectUrl: pid ? ('https://modrinth.com/project/' + pid) : ''
    };
    var fallbackIcon = makeFallbackHeadUrl(mod.name || 'M');
    var iconEl = $('modDetailIcon');
    if (iconEl) {
      iconEl.src = mod.icon || fallbackIcon;
      iconEl.dataset.fallback = fallbackIcon;
      bindImageFallbacks(modal);
    }
    if ($('modDetailTitle')) $('modDetailTitle').textContent = mod.name || 'Mod';
    var catLabel = (mod.cat || state.modCategory) === 'resourcepacks' ? 'RESOURCE PACK' : ((mod.cat || state.modCategory) === 'shaders' ? 'SHADER' : 'MOD');
    if ($('modDetailCatBadge')) $('modDetailCatBadge').textContent = catLabel;
    if ($('modDetailCoreBadge')) $('modDetailCoreBadge').classList.toggle('hidden', !mod.core);
    if ($('modDetailAuthor')) $('modDetailAuthor').textContent = 'by ' + (mod.author || 'Modrinth') + ' \u2022 Modrinth Verified';
    if ($('modDetailSummary')) $('modDetailSummary').textContent = mod.desc || '';
    if ($('modDetailStats')) {
      var pills = [];
      if (mod.downloads) pills.push('<span class="px-2.5 py-1 rounded-lg bg-[#101624] border border-[#222c41] text-[11px] text-white font-semibold">&#8595; ' + esc(mod.downloads) + ' downloads</span>');
      pills.push('<span class="px-2.5 py-1 rounded-lg bg-[#101624] border border-[#222c41] text-[11px] text-[#2fc96b] font-semibold">&#10003; Modrinth Verified</span>');
      $('modDetailStats').innerHTML = pills.join('');
    }
    if ($('modDetailTags')) $('modDetailTags').innerHTML = '';
    if ($('modDetailGalleryWrap')) $('modDetailGalleryWrap').classList.add('hidden');
    if ($('modDetailGallery')) $('modDetailGallery').innerHTML = '';
    if ($('modDetailLinks')) $('modDetailLinks').classList.add('hidden');
    if ($('modDetailOpenSiteBtn')) $('modDetailOpenSiteBtn').classList.toggle('hidden', !pid);
    updateModDetailAction();
    modal.classList.remove('hidden');

    if (!pid) {
      if ($('modDetailBody')) $('modDetailBody').innerHTML = '<p>' + esc(mod.desc || 'Core modpack file. Protected from removal.') + '</p>';
      return;
    }

    if ($('modDetailBody')) {
      $('modDetailBody').innerHTML = '<div class="flex items-center gap-2 text-[#8f9bb3] py-4"><span class="w-4 h-4 rounded-full border-2 border-[#ff3348] border-t-transparent animate-spin inline-block"></span><span>Loading full details &amp; screenshots from Modrinth...</span></div>';
    }
    var seq = ++state.modDetailSeq;
    send('modrinthDetails', { projectId: pid }, 30000).then(function (det) {
      if (seq !== state.modDetailSeq || !state.activeModDetail) return;
      state.activeModDetail.installed = !!det.installed;
      state.activeModDetail.core = !!det.core;
      state.activeModDetail.projectUrl = det.projectUrl || state.activeModDetail.projectUrl;
      state.activeModDetail.name = det.title || state.activeModDetail.name;
      if (det.icon && $('modDetailIcon')) $('modDetailIcon').src = det.icon;
      if ($('modDetailTitle')) $('modDetailTitle').textContent = det.title || mod.name;
      if ($('modDetailSummary')) $('modDetailSummary').textContent = det.description || mod.desc || '';
      if ($('modDetailCoreBadge')) $('modDetailCoreBadge').classList.toggle('hidden', !det.core);
      var statPills = [];
      if (det.downloads) statPills.push('<span class="px-2.5 py-1 rounded-lg bg-[#101624] border border-[#222c41] text-[11px] text-white font-semibold">&#8595; ' + esc(det.downloads) + ' downloads</span>');
      if (det.followers) statPills.push('<span class="px-2.5 py-1 rounded-lg bg-[#101624] border border-[#222c41] text-[11px] text-[#c3cee2]">&#9733; ' + esc(det.followers) + ' followers</span>');
      if (det.license) statPills.push('<span class="px-2.5 py-1 rounded-lg bg-[#101624] border border-[#222c41] text-[11px] text-[#8f9bb3]">' + esc(det.license) + '</span>');
      if (det.updated) {
        var dt = String(det.updated).slice(0, 10);
        statPills.push('<span class="px-2.5 py-1 rounded-lg bg-[#101624] border border-[#222c41] text-[11px] text-[#8f9bb3]">Updated ' + esc(dt) + '</span>');
      }
      if ($('modDetailStats')) $('modDetailStats').innerHTML = statPills.join('');

      var tags = [];
      (det.loaders || []).slice(0, 4).forEach(function (l) {
        tags.push('<span class="px-2 py-0.5 rounded-md bg-[#182236] border border-[#2b3752] text-[10px] font-bold text-[#9ec5ff] uppercase">' + esc(l) + '</span>');
      });
      (det.categories || []).slice(0, 6).forEach(function (c) {
        tags.push('<span class="px-2 py-0.5 rounded-md bg-[#101624] border border-[#222c41] text-[10px] text-[#98a6c0] capitalize">' + esc(c) + '</span>');
      });
      if (Array.isArray(det.gameVersions) && det.gameVersions.length) {
        var latestGv = det.gameVersions[det.gameVersions.length - 1];
        tags.push('<span class="px-2 py-0.5 rounded-md bg-[#2fc96b]/15 border border-[#2fc96b]/35 text-[10px] font-bold text-[#2fc96b]">MC ' + esc(latestGv) + '</span>');
      }
      if ($('modDetailTags')) $('modDetailTags').innerHTML = tags.join('');

      if (Array.isArray(det.gallery) && det.gallery.length && $('modDetailGalleryWrap') && $('modDetailGallery')) {
        var galItems = det.gallery.slice(0, 12).map(function (g) { return { url: g.url, caption: g.title || g.description || '' }; });
        $('modDetailGalleryWrap').classList.remove('hidden');
        $('modDetailGallery').innerHTML = galItems.map(function (g, idx) {
          return '<button type="button" data-img-idx="' + idx + '" data-img-url="' + esc(g.url) + '" data-img-cap="' + esc(g.caption) + '" class="mod-gal-thumb shrink-0 rounded-xl overflow-hidden border border-[#222c41] hover:border-[#ff3348] transition cursor-pointer bg-[#070a12]">' +
            '<img src="' + esc(g.url) + '" alt="" class="h-28 w-48 object-cover block" loading="lazy" /></button>';
        }).join('');
        $('modDetailGallery').querySelectorAll('.mod-gal-thumb').forEach(function (t) {
          markBound(t, 'click');
          t.addEventListener('click', function () { openModLightbox(t.dataset.imgUrl, t.dataset.imgCap, galItems, Number(t.dataset.imgIdx || 0)); });
        });
      }

      if ($('modDetailBody')) {
        $('modDetailBody').innerHTML = renderModMarkdown(det.body || det.description);
        $('modDetailBody').querySelectorAll('.mod-ext-link').forEach(function (a) {
          a.addEventListener('click', function (ev) {
            ev.preventDefault();
            var u = a.dataset.extUrl;
            if (u) send('openUrl', { url: u }).catch(function (err) { showToast(err.message, true); });
          });
        });
        $('modDetailBody').querySelectorAll('.mod-about-img').forEach(function (im) {
          im.addEventListener('click', function () {
            if (im.dataset.zoomImg) openModLightbox(im.dataset.zoomImg, im.dataset.zoomCap || '');
          });
        });
      }

      var links = [];
      if (det.sourceUrl) links.push({ label: 'Source Code', url: det.sourceUrl });
      if (det.wikiUrl) links.push({ label: 'Wiki / Guide', url: det.wikiUrl });
      if (det.issuesUrl) links.push({ label: 'Issue Tracker', url: det.issuesUrl });
      if (links.length && $('modDetailLinks')) {
        $('modDetailLinks').classList.remove('hidden');
        $('modDetailLinks').innerHTML = links.map(function (lk) {
          return '<button type="button" data-link-url="' + esc(lk.url) + '" class="mod-res-link px-3 py-1.5 rounded-lg btn-ghost-pvp text-[11px] font-semibold cursor-pointer">' + esc(lk.label) + ' &#8599;</button>';
        }).join('');
        $('modDetailLinks').querySelectorAll('.mod-res-link').forEach(function (b) {
          markBound(b, 'click');
          b.addEventListener('click', function () { send('openUrl', { url: b.dataset.linkUrl }).catch(function (err) { showToast(err.message, true); }); });
        });
      }
      updateModDetailAction();
    }).catch(function (err) {
      if (seq !== state.modDetailSeq) return;
      if ($('modDetailBody')) $('modDetailBody').innerHTML = '<div class="text-[#ff6b7d]">Could not load full Modrinth details: ' + esc((err && err.message) || 'Network error') + '</div>';
    });
  }

  // Each list has its own grid. The closed ones stay ready, so a switch only shows another grid.
  var modGrids = {};
  function modGrid() {
    var key = (state.onlyInstalledMods ? 'own ' : '') + state.modCategory;
    var open = $('modrinthGrid');
    var grid = modGrids[key];
    if (!grid) {
      if (!Object.keys(modGrids).length) grid = open;
      else {
        grid = document.createElement('div');
        grid.className = open.className;
        open.parentNode.insertBefore(grid, open.nextSibling);
      }
      modGrids[key] = grid;
    }
    if (grid !== open) {
      open.removeAttribute('id');
      open.classList.add('closed');
      grid.id = 'modrinthGrid';
      grid.classList.remove('closed');
    }
    return grid;
  }

  function renderModrinth() {
    var q = ($('modSearchInput').value || '').trim().toLowerCase();
    var grid = modGrid();
    updateModsModeUI();
    renderModInstallBanner();

    var installedAll = [].concat(state.modsExtra || [], state.modsCore || []);
    var installedInCat = installedAll.filter(function (m) {
      return (m.cat || 'mods') === state.modCategory;
    });
    var countEl = $('installedModCount');
    if (countEl) countEl.textContent = installedInCat.length;

    var items = [];
    if (state.onlyInstalledMods) {
      items = installedInCat.filter(function (m) {
        if (q && (m.name || '').toLowerCase().indexOf(q) < 0 && (m.desc || '').toLowerCase().indexOf(q) < 0) return false;
        return true;
      });
    } else {
      items = (state.modsResults || []).slice();
    }

    if (!state.onlyInstalledMods && state.modsLoading && !items.length) {
      var blank = [];
      for (var b = 0; b < 12; b++) blank.push({ key: 'blank ' + b, html: '<div class="mod-blank pvp-card p-4"><i></i><b></b><b></b><b></b></div>' });
      syncCards(grid, blank);
      return;
    }

    if (!state.onlyInstalledMods && state.modsSearchError && !items.length) {
      grid.innerHTML = '<div class="col-span-full pvp-card p-8 text-center space-y-3">' +
        '<div class="text-xs text-[#ff6b7d]">' + esc(state.modsSearchError) + '</div>' +
        '<button id="retryModrinthBtn" class="px-4 py-1.5 rounded-lg btn-crimson text-xs font-bold cursor-pointer">Retry Modrinth</button></div>';
      var rb = $('retryModrinthBtn');
      if (rb) { markBound(rb, 'click'); rb.addEventListener('click', loadMods); }
      return;
    }

    if (!items.length) {
      var catName = state.modCategory === 'resourcepacks' ? 'resource packs' : (state.modCategory === 'shaders' ? 'shaders' : 'mods');
      grid.innerHTML = '<div class="col-span-full pvp-card p-8 text-center text-xs text-[#8f9bb3]">' +
        (state.onlyInstalledMods
          ? ('No installed ' + catName + ' found' + (q ? (' matching "' + esc(q) + '"') : '') + '.')
          : ('No verified Modrinth ' + catName + ' found' + (q ? (' for "' + esc(q) + '"') : '') + '.')) + '</div>';
      return;
    }

    var mcVer = state.mcVersion || '1.21.11';
    var catTag = state.modCategory === 'resourcepacks' ? (mcVer + ' Pack') : (state.modCategory === 'shaders' ? (mcVer + ' Iris') : ('Fabric ' + mcVer));
    var cards = items.map(function (m) {
      var fallbackIcon = makeFallbackHeadUrl(m.name || 'M');
      var iconSrc = m.icon ? esc(m.icon) : fallbackIcon;
      var pid = m.projectId || m.id;
      var busy = state.modBusy[pid];
      var actionHtml = '';
      if (m.core) {
        actionHtml = '<span class="text-xs font-semibold text-[#2fc96b] inline-flex items-center gap-1">&#10003; Installed</span>';
      } else if (busy) {
        var pctTxt = busy.mode === 'removing' ? 'Removing...' : ('Installing ' + Math.round(busy.pct || 0) + '%');
        actionHtml = '<button disabled data-mod-id="' + esc(m.id) + '" class="toggle-mod-btn px-3 py-1.5 rounded-lg text-xs font-bold bg-[#182236] text-white border border-[#ff3348]/55 flex items-center gap-1.5 cursor-wait">' +
          '<span class="w-3 h-3 rounded-full border-2 border-[#ff3348] border-t-transparent animate-spin inline-block"></span>' + esc(pctTxt) + '</button>';
      } else if (m.installed) {
        actionHtml = '<div class="flex items-center gap-2.5">' +
          (m.enabled === undefined ? '<span class="text-xs font-semibold text-[#2fc96b]">&#10003; Installed</span>' :
          '<button data-switch-mod="' + esc(m.id) + '" data-on="' + m.enabled + '" title="' + (m.enabled ? 'On' : 'Off') + '" class="switch-mod-btn w-10 h-5 rounded-full p-0.5 transition cursor-pointer ' + (m.enabled ? 'bg-[#2fc96b]' : 'bg-[#222c41]') + '"><span class="block w-4 h-4 rounded-full bg-white transition' + (m.enabled ? ' translate-x-5' : '') + '"></span></button>') +
          '<button data-mod-id="' + esc(m.id) + '" class="toggle-mod-btn px-2.5 py-1 rounded-lg text-[11px] font-bold bg-[#ff3348]/15 hover:bg-[#ff3348] text-[#ff6b7d] hover:text-white border border-[#ff3348]/40 cursor-pointer transition">Remove</button>' +
          '</div>';
      } else {
        actionHtml = '<button data-mod-id="' + esc(m.id) + '" class="toggle-mod-btn px-4 py-1.5 rounded-lg text-xs font-bold cursor-pointer transition btn-crimson">Install</button>';
      }
      return { key: (state.onlyInstalledMods ? 'own ' : '') + state.modCategory + ' ' + m.id, html: '<div data-card-mod-id="' + esc(m.id) + '" class="mod-card pvp-card p-4 flex flex-col justify-between gap-3 hover:border-[#3a4b6e] transition duration-200 ' + (m.own ? '' : 'hover:-translate-y-0.5 cursor-pointer') + '">' +
        '<div class="flex items-start gap-3.5' + (m.enabled === false ? ' opacity-50' : '') + '">' +
        '<img src="' + iconSrc + '" data-fallback="' + fallbackIcon + '" alt="" loading="lazy" decoding="async" class="w-12 h-12 rounded-xl object-cover bg-[#101624] border border-white/10 shrink-0" />' +
        '<div class="min-w-0 flex-1">' +
        '<div class="flex items-center justify-between gap-1.5">' +
        '<div class="text-[15px] font-bold text-white truncate" title="' + esc(m.name) + '">' + esc(m.name) + '</div>' +
        (m.core ? '<span class="px-2 py-0.5 rounded bg-white/[0.06] text-[#8f9bb3] border border-white/10 text-[10px] font-bold shrink-0">CORE</span>' : '') +
        '</div>' +
        '<div class="text-xs text-[#8f9bb3] mt-0.5 truncate">' + (m.downloads ? ('&#8595; ' + esc(m.downloads) + ' &bull; ') : '') + esc(m.author || 'Modrinth') + ' &bull; ' + catTag + '</div>' +
        '<p class="text-xs text-[#98a6c0] mt-1.5 line-clamp-2 leading-relaxed">' + esc(m.desc || '') + '</p>' +
        '</div></div>' +
        '<div class="flex items-center justify-between pt-2.5 border-t border-white/[0.08]">' + (m.own ? '<span></span>' : '<span class="text-xs text-[#2fc96b] font-medium">&#10003; Modrinth Verified</span>') +
        actionHtml + '</div></div>' };
    });

    syncCards(grid, cards, function (card) {
      bindImageFallbacks(card);
      card.addEventListener('click', function () {
        var mod = findModById(card.dataset.cardModId);
        if (mod && !mod.own) openModDetailModal(mod);
      });
      var onOff = card.querySelector('.switch-mod-btn');
      if (onOff) {
        markBound(onOff, 'click');
        onOff.addEventListener('click', function (e) {
          e.stopPropagation();
          onOff.disabled = true;
          var mod = findAddedMod(onOff.dataset.switchMod);
          switchMod(onOff.dataset.switchMod, onOff.dataset.on !== 'true', mod && mod.name).catch(function () { }).then(function () { onOff.disabled = false; });
        });
      }
      var action = card.querySelector('.toggle-mod-btn');
      if (action) {
        markBound(action, 'click');
        action.addEventListener('click', function (e) {
          e.stopPropagation();
          var mod = findModById(action.dataset.modId);
          if (!mod) {
            showToast('Could not locate mod item. Refreshing list...', true);
            loadMods();
            return;
          }
          installOrRemoveMod(mod);
        });
      }
    });

    var mFooter = $('modrinthScrollFooter');
    if (mFooter) {
      if (state.onlyInstalledMods || !items.length) {
        mFooter.classList.add('hidden');
      } else {
        mFooter.classList.remove('hidden');
        var catLabel = state.modCategory === 'resourcepacks' ? 'resource packs' : (state.modCategory === 'shaders' ? 'shaders' : 'mods');
        if (state.modsLoadingMore) {
          mFooter.innerHTML = '<span class="inline-flex items-center gap-2"><span class="w-3.5 h-3.5 rounded-full border-2 border-[#ff3348] border-t-transparent animate-spin inline-block"></span>Loading more ' + catTag + ' ' + catLabel + '...</span>';
        } else if (state.modsHasMore) {
          mFooter.innerHTML = '<div class="inline-flex flex-col items-center gap-2.5"><span>Showing ' + items.length + (state.modsTotalHits ? (' of ' + fmtNum(state.modsTotalHits)) : '') + ' compatible ' + catTag + ' ' + catLabel + '</span><button type="button" id="loadMoreModsBtn" class="px-4 py-1.5 rounded-xl btn-ghost-pvp text-xs font-semibold hover:text-white cursor-pointer">Load More</button></div>';
          var lmb = $('loadMoreModsBtn');
          if (lmb) {
            markBound(lmb, 'click');
            lmb.addEventListener('click', loadMoreMods);
          }
        } else {
          mFooter.textContent = 'Showing all ' + items.length + ' compatible ' + catTag + ' ' + catLabel + '.';
        }
      }
    }
  }

  function rememberModList(list) {
    if (state.modQuery || !modLists[state.modCategory]) return;
    modLists[state.modCategory] = { results: state.modsResults.slice(), totalHits: list.totalHits, hasMore: list.hasMore };
  }

  function applyModsList(list, append) {
    if (!list) return;
    if (!append) {
      state.modsCore = list.core || [];
      state.modsExtra = list.extra || [];
      state.modsResults = list.results || [];
    } else {
      var seen = {};
      state.modsResults.forEach(function (r) { seen[r.projectId || r.id] = true; });
      (list.results || []).forEach(function (r) {
        var key = r.projectId || r.id;
        if (!seen[key]) { seen[key] = true; state.modsResults.push(r); }
      });
    }
    if (!append && list.results) rememberModList(list);
    state.modsTotalHits = Number(list.totalHits || state.modsResults.length || 0);
    state.modsHasMore = !!list.hasMore;
    state.modsSearchError = list.searchError || '';
    state.mods = [].concat(state.modsCore, state.modsExtra, state.modsResults);
    state.coreFiles = state.modsCore.length;
  }

  var modLists = {}; // category -> the last list without a search text

  // The remembered lists know about a mod that was just installed or removed.
  function markInstalled(id, on) {
    Object.keys(modLists).forEach(function (category) {
      modLists[category].results.forEach(function (m) { if ((m.projectId || m.id) === id) m.installed = on; });
    });
  }

  function loadMods() {
    var seq = ++state.modsRequestSeq;
    var query = ($('modSearchInput').value || '').trim();
    var category = state.modCategory;
    var known = query ? null : modLists[category];
    state.modQuery = query;
    state.modsLoadingMore = false;
    if (known) applyModsList({ core: state.modsCore, extra: state.modsExtra, results: known.results.slice(), totalHits: known.totalHits, hasMore: known.hasMore });
    else {
      state.modsHasMore = false;
      state.modsTotalHits = 0;
      state.modsSearchError = '';
    }
    state.modsLoading = !known; // a known list can be used while the newest one is on its way
    renderModrinth();
    if (known && known.fresh) { known.fresh = false; return; }
    send('modsList', { query: query, category: category, offset: 0, limit: 24 }).then(function (list) {
      if (!query && !list.searchError) modLists[category] = Object.assign(list, { results: list.results || [] });
      if (seq !== state.modsRequestSeq) return;
      state.modsLoading = false;
      if (known && (state.modsLoadingMore || state.modsResults.length > known.results.length)) { // more was loaded in between
        state.modsCore = list.core || state.modsCore;
        state.modsExtra = list.extra || state.modsExtra;
        afterMotion(renderModrinth);
        return;
      }
      if (list.searchError && known) list = Object.assign({}, known, { core: list.core, extra: list.extra });
      applyModsList(list, false);
      afterMotion(renderModrinth);
      prepareModLists();
    }).catch(function (err) {
      if (seq !== state.modsRequestSeq) return;
      state.modsLoading = false;
      state.modsSearchError = err && err.message ? err.message : 'Modrinth search failed.';
      renderModrinth();
      showToast(state.modsSearchError, true);
    });
  }

  // Fills one grid of a category while the page is closed.
  function prepareModGrid(category, own) {
    if (state.activeTab === 'explore' || state.modQuery || !modLists[category]) return;
    var keep = ['modCategory', 'onlyInstalledMods', 'modsResults', 'modsHasMore', 'modsTotalHits', 'modsSearchError', 'mods'];
    var was = keep.map(function (k) { return state[k]; });
    state.modCategory = category;
    state.onlyInstalledMods = own;
    state.modsResults = modLists[category].results || [];
    state.modsHasMore = !!modLists[category].hasMore;
    state.modsSearchError = '';
    renderModrinth();
    void $('modrinthGrid').offsetHeight;
    keep.forEach(function (k, i) { state[k] = was[i]; });
    modGrid();
    updateModsModeUI();
  }

  // Gets the first page of each category in a quiet moment, so opening it shows the list without a wait.
  var modListsAsked = {};
  function prepareModLists() {
    if (!state.installed) return;
    var next = ['mods', 'resourcepacks', 'shaders'].filter(function (c) { return !modLists[c] && !modListsAsked[c]; })[0];
    if (!next) return;
    modListsAsked[next] = true;
    send('modsList', { query: '', category: next, offset: 0, limit: 24 }).then(function (list) {
      if (!list.searchError && !modLists[next]) {
        list.fresh = true;
        (list.results || []).slice(0, 16).forEach(function (m) { if (m.icon) new Image().src = m.icon; });
        modLists[next] = list;
        state.modsCore = list.core || state.modsCore;
        state.modsExtra = list.extra || state.modsExtra;
        [false, true].forEach(function (own, i) {
          setTimeout(function () { requestIdleCallback(function () { prepareModGrid(next, own); }, { timeout: 3000 }); }, 150 + 250 * i);
        });
      }
      setTimeout(prepareModLists, 900);
    }).catch(function () { });
  }

  // Builds the other pages in small quiet steps while they are hidden, so the first visit is as quick as the next.
  function preparePages() {
    var steps = [
      prepareModLists,
      function () { if (state.accounts.length && state.activeTab !== 'looks') renderLooks(); },
      function () { if (state.activeTab !== 'accounts') renderAccounts(); },
      function () {
        var acc = getActiveAccount(), canvas = $('looksSkinCanvas');
        if (acc && canvas && !looksViewer) ensureLooksViewer(canvas, skinUrlFor(acc, acc.skin), capeUrlFor(acc, acc.cape));
      },
      function () { try { if (looksViewer && state.activeTab !== 'looks') looksViewer.render(); } catch (e) { } }
    ].concat(['explore', 'looks', 'accounts', 'settings'].map(function (name) {
      return function () { var first = $('tab-' + name).firstElementChild; if (first) void first.offsetHeight; };
    }));
    (function next() {
      requestIdleCallback(function () {
        steps.shift()();
        if (steps.length) setTimeout(next, 120);
      }, { timeout: 4000 });
    })();
  }

  // Runs work after the page move has ended, so nothing gets in its way.
  var motionEnds = 0;
  function afterMotion(work) {
    var wait = motionEnds - performance.now();
    if (wait > 0) setTimeout(work, wait); else work();
  }

  function loadMoreMods() {
    if (state.onlyInstalledMods || state.modsLoading || state.modsLoadingMore || !state.modsHasMore) return;
    var seq = state.modsRequestSeq;
    var nextOffset = state.modsResults.length;
    state.modsLoadingMore = true;
    renderModrinth();
    send('modsList', { query: state.modQuery || '', category: state.modCategory, offset: nextOffset, limit: 24 }).then(function (list) {
      if (seq !== state.modsRequestSeq) return;
      state.modsLoadingMore = false;
      applyModsList(list, true);
      renderModrinth();
    }).catch(function () {
      if (seq !== state.modsRequestSeq) return;
      state.modsLoadingMore = false;
      renderModrinth();
    });
  }

  // ------------------------------------------------------------------ looks

  // Sets the content only when it is new.
  function setHtml(el, html) {
    if (el.shownHtml === html && el.shownNode && el.firstChild === el.shownNode) return false;
    el.innerHTML = html;
    el.shownHtml = html;
    el.shownNode = el.firstChild;
    return true;
  }

  // Draws a list of cards. A card that looks the same as before keeps its element, so switching between lists
  // does not build everything again. onNew gets each new element once.
  function syncCards(grid, cards, onNew) {
    var kept = grid.cardCache || (grid.cardCache = new Map());
    var nodes = cards.map(function (card) {
      var old = kept.get(card.key);
      if (old && old.html === card.html) {
        kept.delete(card.key);
        kept.set(card.key, old); // newest last
        return old.node;
      }
      var box = document.createElement('template');
      box.innerHTML = card.html;
      var node = box.content.firstElementChild;
      if (onNew) onNew(node);
      kept.set(card.key, { html: card.html, node: node });
      return node;
    });
    var same = grid.childNodes.length === nodes.length && nodes.every(function (n, i) { return grid.childNodes[i] === n; });
    if (!same) grid.replaceChildren.apply(grid, nodes);
    for (var it = kept.keys(); kept.size > Math.max(160, nodes.length * 2);) kept.delete(it.next().value);
  }

  function bindImageFallbacks(root) {
    if (!root) return;
    root.querySelectorAll('img[data-fallback]').forEach(function (img) {
      img.addEventListener('error', function () {
        var fb = img.dataset.fallback;
        if (fb && img.src !== fb) img.src = fb;
      });
    });
  }

  function loadSavedLooks() {
    try {
      var sk = JSON.parse(localStorage.getItem('pvp_saved_skins_v1') || '[]');
      if (Array.isArray(sk)) state.savedSkins = sk;
    } catch (e) { state.savedSkins = []; }
    try {
      var cp = JSON.parse(localStorage.getItem('pvp_saved_capes_v1') || '[]');
      if (Array.isArray(cp)) state.savedCapes = cp;
    } catch (e) { state.savedCapes = []; }
  }
  loadSavedLooks();

  function persistSavedLooks() {
    try { localStorage.setItem('pvp_saved_skins_v1', JSON.stringify(state.savedSkins.slice(0, 40))); } catch (e) { }
    try { localStorage.setItem('pvp_saved_capes_v1', JSON.stringify(state.savedCapes.slice(0, 30))); } catch (e) { }
  }

  function isSkinSaved(key) {
    for (var i = 0; i < state.savedSkins.length; i++) {
      if (state.savedSkins[i].id === key || (state.savedSkins[i].ign && state.savedSkins[i].ign.toLowerCase() === String(key || '').toLowerCase())) return true;
    }
    return false;
  }

  function toggleSaveSkin(item) {
    if (!item) return false;
    var idx = -1;
    for (var i = 0; i < state.savedSkins.length; i++) {
      if (state.savedSkins[i].id === item.id || (item.ign && state.savedSkins[i].ign && state.savedSkins[i].ign.toLowerCase() === item.ign.toLowerCase())) { idx = i; break; }
    }
    if (idx >= 0) {
      state.savedSkins.splice(idx, 1);
      persistSavedLooks();
      return false;
    }
    state.savedSkins.unshift(item);
    persistSavedLooks();
    return true;
  }

  function autoSaveCustomSkin(dataUrl, slim, label) {
    if (!dataUrl) return;
    var clean = String(label || 'Custom Skin').replace(/\.png$/i, '').trim() || 'Custom Skin';
    for (var i = 0; i < state.savedSkins.length; i++) {
      if (state.savedSkins[i].dataUrl === dataUrl) return;
    }
    state.savedSkins.unshift({ id: 'custom_' + Date.now(), name: clean, tag: 'Custom Upload', dataUrl: dataUrl, slim: slim, isCustom: true });
    persistSavedLooks();
  }

  function isCapeSaved(key) {
    for (var i = 0; i < state.savedCapes.length; i++) {
      if (state.savedCapes[i].id === key) return true;
    }
    return false;
  }

  function toggleSaveCape(item) {
    if (!item) return false;
    var idx = -1;
    for (var i = 0; i < state.savedCapes.length; i++) {
      if (state.savedCapes[i].id === item.id) { idx = i; break; }
    }
    if (idx >= 0) {
      state.savedCapes.splice(idx, 1);
      persistSavedLooks();
      return false;
    }
    state.savedCapes.unshift(item);
    persistSavedLooks();
    return true;
  }

  function autoSaveCustomCape(dataUrl, label) {
    if (!dataUrl) return;
    var clean = String(label || 'Custom Cape').replace(/\.png$/i, '').trim() || 'Custom Cape';
    for (var i = 0; i < state.savedCapes.length; i++) {
      if (state.savedCapes[i].dataUrl === dataUrl) return;
    }
    state.savedCapes.unshift({ id: 'custom_cape_' + Date.now(), name: clean, tag: 'Custom Upload', dataUrl: dataUrl, isCustom: true });
    persistSavedLooks();
  }

  function clearLooksSearch(kind) {
    state.looksSearchSeq++;
    if (!kind || kind === 'skin') {
      var sBox = $('skinSearchResult');
      if (sBox) { sBox.classList.add('hidden'); sBox.innerHTML = ''; }
      if (state.looksPreviewApply && state.looksPreviewApply.type === 'skin') { state.looksPreviewApply = null; state.looksSkinPreviewUrl = ''; }
    }
    if (!kind || kind === 'cape') {
      var cBox = $('capeSearchResult');
      if (cBox) { cBox.classList.add('hidden'); cBox.innerHTML = ''; }
      if (state.looksPreviewApply && state.looksPreviewApply.type === 'cape') { state.looksPreviewApply = null; state.looksCapePreviewUrl = ''; }
    }
    updateLooksApplyButton();
  }

  function updateLooksApplyButton() {
    var btn = $('looksApplySearchBtn');
    if (!btn) return;
    var p = state.looksPreviewApply;
    if (!p) { btn.classList.add('hidden'); return; }
    btn.classList.remove('hidden');
    btn.textContent = p.type === 'cape' ? 'Apply Previewed Cape' : 'Apply Previewed Skin';
  }

  function applySkin(acc, dataUrl, slim, name) {
    return send('uploadSkin', { accountId: acc.id, dataUrl: dataUrl, slim: slim, name: name }, 60000).then(function () {
      state.looksSkinPreviewUrl = '';
      state.looksFacingBack = false;
      clearLooksSearch('skin');
      renderLooks();
      showToast(name + ' applied.');
    });
  }

  function applyPreviewed() {
    var acc = getActiveAccount();
    if (!acc) { showToast('Add a Minecraft account first.', true); return; }
    var p = state.looksPreviewApply;
    if (!p) { showToast('Search for a skin or cape first.', true); return; }
    if (p.type === 'skin') {
      applySkin(acc, p.dataUrl, p.slim, p.label).catch(function (err) { showToast(err.message, true); });
    } else if (p.type === 'cape') {
      send('uploadCape', { accountId: acc.id, dataUrl: p.dataUrl }, 60000).then(function () {
        state.looksCapePreviewUrl = p.dataUrl;
        clearLooksSearch('cape');
        renderLooks();
        showToast(p.label + ' cape applied.');
      }).catch(function (err) { showToast(err.message, true); });
    }
  }

  function applyCapeDataUrl(dataUrl, label) {
    var acc = getActiveAccount();
    if (!acc) { showToast('Add a Minecraft account first.', true); return Promise.reject(new Error('Add a Minecraft account first.')); }
    state.looksCapePreviewUrl = dataUrl;
    clearLooksSearch('cape');
    renderLooks();
    return send('uploadCape', { accountId: acc.id, dataUrl: dataUrl }, 60000).then(function () {
      state.looksCapePreviewUrl = dataUrl;
      renderLooks();
      showToast(label + ' cape applied.');
    }).catch(function (err) { showToast(err.message, true); throw err; });
  }

  function applyPlayerSkin(player, btn) {
    var acc = getActiveAccount();
    if (!acc) { showToast('Add a Minecraft account first.', true); return; }
    clearLooksSearch('skin');
    if (btn) btn.disabled = true;
    loadPlayerSkin(player).then(function (r) { return applySkin(acc, r.dataUrl, r.slim, r.name); })
      .catch(function (err) { showToast(err.message || 'Could not load this skin.', true); })
      .then(function () { if (btn) btn.disabled = false; });
  }

  function applySavedSkinItem(item, btn) {
    if (!item.dataUrl) { applyPlayerSkin(item.uuid || item.ign || item.name, btn); return; }
    var acc = getActiveAccount();
    if (!acc) { showToast('Add a Minecraft account first.', true); return; }
    if (btn) btn.disabled = true;
    ownSkinReady(item).then(function () { return applySkin(acc, item.dataUrl, item.slim, item.name); })
      .catch(function (err) { showToast(err.message, true); })
      .then(function () { if (btn) btn.disabled = false; });
  }

  function matchesKeywordTokens(haystack, query) {
    var q = String(query || '').trim().toLowerCase();
    if (!q) return true;
    var text = String(haystack || '').toLowerCase();
    var tokens = q.split(/\s+/).filter(Boolean);
    for (var i = 0; i < tokens.length; i++) {
      if (text.indexOf(tokens[i]) < 0) return false;
    }
    return true;
  }

  function getFilteredDiscoverSkins() {
    var q = (state.skinFilterQuery || '').trim();
    return skinPresets.filter(function (s) {
      if (!q && state.looksStyleFilter !== 'All' && s.tag !== state.looksStyleFilter) return false;
      if (q && !matchesKeywordTokens((s.known || '') + ' ' + s.ign + ' ' + (s.tag || '') + ' ' + (s.kw || ''), q)) return false;
      return true;
    });
  }

  function previewSearchedSkin(rawName) {
    var raw = String(rawName || '').trim();
    state.skinFilterQuery = raw;
    state.looksVisibleSkins = 40;
    renderLooks();
    var box = $('skinSearchResult');
    if (!raw) {
      if (box) { box.classList.add('hidden'); box.innerHTML = ''; }
      return;
    }
    var username = raw.replace(/^@/, '');
    // If query has spaces or is not a valid single MC username, multi-result gallery filter handles it cleanly.
    if (!/^[A-Za-z0-9_]{2,16}$/.test(username)) {
      if (box) { box.classList.add('hidden'); box.innerHTML = ''; }
      var matchCount = getFilteredDiscoverSkins().length;
      if (!matchCount) showToast('No skin found for "' + raw + '".', true);
      return;
    }
    if (box) { box.classList.remove('hidden'); box.innerHTML = '<div class="pvp-surface p-3.5 text-xs text-[#8f9bb3]">Loading ' + esc(username) + '...</div>'; }
    var seq = ++state.looksSearchSeq;
    loadPlayerSkin(username).then(function (r) {
      if (seq !== state.looksSearchSeq) return;
      username = r.name;
      state.looksSkinPreviewUrl = r.dataUrl;
      state.looksPreviewApply = { type: 'skin', dataUrl: r.dataUrl, slim: r.slim, label: username };
      state.looksFacingBack = false;
      renderLooks();
      if (!box) return;
      var saved = isSkinSaved(username);
      box.classList.remove('hidden');
      box.innerHTML = '<div class="pvp-surface p-3 flex items-center justify-between gap-3 border-white/15 bg-white/[0.06]">' +
        '<div class="flex items-center gap-3 min-w-0"><img data-player-skin="' + esc(username) + '" alt="" class="h-14 w-11 object-contain rounded-lg bg-[#070a12] shrink-0" />' +
        '<div class="min-w-0"><div class="text-sm font-bold text-white truncate">' + esc(username) + '</div></div></div>' +
        '<div class="flex items-center gap-1.5 shrink-0">' +
        '<button type="button" id="skinSearchSaveBtn" class="px-2.5 py-1.5 rounded-lg btn-ghost-pvp text-xs font-semibold cursor-pointer">' + (saved ? '&#9733; Saved' : '+ Save') + '</button>' +
        '<button type="button" id="skinSearchApplyBtn" class="px-3 py-1.5 rounded-lg btn-crimson text-xs font-bold cursor-pointer">Apply Skin</button>' +
        '<button type="button" id="skinSearchCloseBtn" title="Dismiss" class="w-7 h-7 rounded-lg btn-ghost-pvp text-xs font-bold cursor-pointer">&times;</button></div></div>';
      hydrateSkinThumbs(box);
      var applyBtn = $('skinSearchApplyBtn');
      if (applyBtn) { markBound(applyBtn, 'click'); applyBtn.addEventListener('click', applyPreviewed); }
      var saveBtn = $('skinSearchSaveBtn');
      if (saveBtn) {
        markBound(saveBtn, 'click');
        saveBtn.addEventListener('click', function () {
          var added = toggleSaveSkin({ id: 'ign_' + username.toLowerCase(), name: username, tag: 'Searched', ign: username });
          saveBtn.innerHTML = added ? '&#9733; Saved' : '+ Save';
          renderLooks();
          showToast(added ? ('Saved ' + username + ' to Saved skins!') : ('Removed ' + username + ' from Saved.'));
        });
      }
      var closeBtn = $('skinSearchCloseBtn');
      if (closeBtn) { markBound(closeBtn, 'click'); closeBtn.addEventListener('click', function () { clearLooksSearch('skin'); renderLooks(); }); }
    }).catch(function () {
      if (seq !== state.looksSearchSeq) return;
      var matches = getFilteredDiscoverSkins().length;
      if (matches > 0) {
        if (box) { box.classList.add('hidden'); box.innerHTML = ''; }
        return;
      }
      if (box) { box.classList.remove('hidden'); box.innerHTML = '<div class="pvp-surface p-3.5 text-xs text-[#ff6b7d]">No skin found for ' + esc(username) + '.</div>'; }
    });
  }

  function previewSearchedCapes(rawName) {
    var raw = String(rawName || '').trim();
    state.capeFilterQuery = raw;
    renderLooks();
    var box = $('capeSearchResult');
    if (!raw) {
      if (box) { box.classList.add('hidden'); box.innerHTML = ''; }
      return;
    }
    var username = raw.replace(/^@/, '');
    if (!/^[A-Za-z0-9_]{2,16}$/.test(username)) {
      if (box) { box.classList.add('hidden'); box.innerHTML = ''; }
      return;
    }
    if (box) { box.classList.remove('hidden'); box.innerHTML = '<div class="pvp-surface p-3.5 text-xs text-[#8f9bb3]">Checking live capes for ' + esc(username) + '...</div>'; }
    var seq = ++state.looksSearchSeq;
    fetch('https://api.capes.dev/load/' + encodeURIComponent(username))
      .then(function (r) { if (!r.ok) throw new Error('capes.dev returned ' + r.status); return r.json(); })
      .then(function (data) {
        if (seq !== state.looksSearchSeq) return;
        if (!data || data.success === false) throw new Error((data && data.error) ? data.error : 'Player not found on capes.dev.');
        var labels = { minecraft: 'Minecraft', optifine: 'OptiFine', labymod: 'LabyMod', minecraftcapes: 'MinecraftCapes', '5zig': '5zig', tlauncher: 'TLauncher', skinmc: 'SkinMC' };
        var entries = [];
        Object.keys(labels).forEach(function (k) {
          var e = data[k];
          if (e && e.exists && (e.imageUrl || e.capeUrl)) entries.push({ service: k, label: labels[k], imageUrl: e.imageUrl || e.capeUrl });
        });
        if (!box) return;
        if (!entries.length) {
          var capeMatches = capePresets.filter(function (c) { return c.id !== 'none' && matchesKeywordTokens(c.name + ' ' + c.tag + ' ' + c.id, raw); }).length;
          if (capeMatches > 0) { box.classList.add('hidden'); box.innerHTML = ''; return; }
          box.innerHTML = '<div class="pvp-surface p-3.5 text-xs text-[#8f9bb3]">No live player capes found for ' + esc(username) + ' on Minecraft, OptiFine, LabyMod or MinecraftCapes.</div>';
          return;
        }
        box.innerHTML = '<div class="pvp-surface p-3 space-y-2 border-white/15"><div class="flex items-center justify-between"><div class="text-xs font-bold text-white">Capes found for ' + esc(username) + '</div><button type="button" id="capeSearchCloseBtn" class="w-6 h-6 rounded-lg btn-ghost-pvp text-xs cursor-pointer">&times;</button></div>' +
          entries.map(function (e, idx) {
            return '<div class="flex items-center justify-between gap-3 rounded-lg bg-[#070a12]/70 border border-white/10 p-2">' +
              '<div class="flex items-center gap-3"><div class="w-10 h-16 rounded bg-[#070a12] border border-white/10 overflow-hidden flex items-center justify-center"><img src="' + esc(e.imageUrl) + '" alt="" style="max-width:100%;max-height:100%;image-rendering:pixelated" /></div>' +
              '<div><div class="text-xs font-bold text-white">' + esc(e.label) + ' Cape</div><div class="text-[10px] text-[#8f9bb3]">' + esc(username) + '</div></div></div>' +
              '<button type="button" data-cape-search-apply="' + idx + '" class="cape-search-apply-btn px-3 py-1.5 rounded-lg btn-crimson text-[11px] font-bold cursor-pointer">Apply</button></div>';
          }).join('') + '</div>';
        var cClose = $('capeSearchCloseBtn');
        if (cClose) { markBound(cClose, 'click'); cClose.addEventListener('click', function () { clearLooksSearch('cape'); renderLooks(); }); }
        box.querySelectorAll('.cape-search-apply-btn').forEach(function (b) {
          markBound(b, 'click');
          b.addEventListener('click', function () {
            var e = entries[Number(b.dataset.capeSearchApply)];
            if (!e) return;
            b.disabled = true; b.textContent = 'Loading...';
            urlToDataUrl(e.imageUrl).then(normalizeCapeImage).then(function (dataUrl) {
              autoSaveCustomCape(dataUrl, e.label + ' (' + username + ')');
              return applyCapeDataUrl(dataUrl, e.label + ' (' + username + ')');
            }).catch(function (err) {
              b.disabled = false; b.textContent = 'Apply';
              if (err && err.message) showToast(err.message, true);
            });
          });
        });
      })
      .catch(function (err) {
        if (seq !== state.looksSearchSeq) return;
        var capeMatches = capePresets.filter(function (c) { return c.id !== 'none' && matchesKeywordTokens(c.name + ' ' + c.tag + ' ' + c.id, raw); }).length;
        if (capeMatches > 0) {
          if (box) { box.classList.add('hidden'); box.innerHTML = ''; }
          return;
        }
        if (box) { box.classList.remove('hidden'); box.innerHTML = '<div class="pvp-surface p-3.5 text-xs text-[#ff6b7d]">' + esc(err.message || 'Could not load capes.') + '</div>'; }
      });
  }

  function renderLooks() {
    var acc = getActiveAccount();
    var activeSkinId = acc ? (acc.skin || 'crimson') : 'crimson';
    var activeCapeId = acc ? (acc.cape || 'obsidian') : 'obsidian';
    var isCapesTab = state.looksSubTab === 'capes';

    // Default to Discover cleanly if the active Saved list is empty.
    if (state.looksMode === 'saved') {
      var hasSaved = isCapesTab ? state.savedCapes.length > 0 : state.savedSkins.length > 0;
      if (!hasSaved) {
        state.looksMode = 'discover';
        if ($('looksModeSavedBtn')) $('looksModeSavedBtn').classList.remove('active');
        if ($('looksModeDiscoverBtn')) $('looksModeDiscoverBtn').classList.add('active');
      }
    }
    var isSavedMode = state.looksMode === 'saved';

    var savedCountEl = $('looksSavedCount');
    if (savedCountEl) savedCountEl.textContent = isCapesTab ? state.savedCapes.length : state.savedSkins.length;
    var chipsRow = $('skinStyleChips');
    if (chipsRow) chipsRow.classList.toggle('hidden', isSavedMode);
    var skinSearchRow = $('skinSearchBarRow');
    if (skinSearchRow) skinSearchRow.classList.toggle('hidden', isSavedMode);
    var capeSearchRow = $('capeSearchBarRow');
    if (capeSearchRow) capeSearchRow.classList.toggle('hidden', isSavedMode);

    var fresh = [];
    function keepNew(node) { fresh.push(node); }
    function eachNew(sel, work) { fresh.forEach(function (n) { n.querySelectorAll(sel).forEach(work); }); }
    var sGrid = $('skinPresetGrid');
    var sFooter = $('skinScrollFooter');
    if (isSavedMode) {
      if (sFooter) sFooter.classList.add('hidden');
      var list = state.savedSkins.slice();
      if (!list.length) {
        sGrid.innerHTML = '<div class="col-span-full pvp-surface p-7 text-center space-y-2">' +
          '<div class="text-sm font-bold text-white">No Saved Skins Yet</div>' +
          '<p class="text-xs text-[#8f9bb3]">Save a skin in Discover, or upload your own .png.</p></div>';
      } else {
        syncCards(sGrid, list.map(function (s, idx) {
          var picture = s.dataUrl ? 'data-own-skin="' + idx + '"' : 'data-player-skin="' + esc(s.uuid || s.ign || s.name) + '" data-name="' + esc(s.name) + '"';
          var on = !!(acc && acc.skin === 'custom' && acc.skinName === s.name);
          return { key: 'saved ' + (s.id || s.name) + ' ' + idx, html: '<div class="relative group">' +
            '<button type="button" data-saved-skin-idx="' + idx + '" class="saved-skin-pick-btn w-full p-2.5 rounded-xl border ' + (on ? 'bg-white/[0.09] border-white/25 shadow-[inset_0_1px_0_rgba(255,255,255,0.16)]' : 'bg-white/[0.03] border-white/[0.08] hover:border-white/20 hover:bg-white/[0.06]') + ' text-left cursor-pointer transition">' +
            '<div class="w-full h-24 rounded-lg mb-2 flex items-center justify-center bg-[#070a12]/70 overflow-hidden"><img ' + picture + ' alt="" decoding="async" class="h-24 object-contain" /></div>' +
            '<div class="text-xs font-bold text-white truncate pr-5">' + esc(s.name) + '</div>' +
            '<div class="text-[10px] text-[#8f9bb3] truncate">' + esc(s.tag || 'Saved') + '</div></button>' +
            '<button type="button" data-unsave-skin-idx="' + idx + '" title="Remove from Saved" class="unsave-skin-btn absolute top-2 right-2 w-6 h-6 rounded-lg bg-[#0b0f19]/85 border border-white/15 text-[11px] text-[#8f9bb3] hover:text-white hover:bg-[#ff3348] flex items-center justify-center cursor-pointer transition">&times;</button></div>' };
        }), keepNew);
      }
    } else {
      var filteredSkins = getFilteredDiscoverSkins();
      var isOffline = (typeof navigator !== 'undefined' && navigator.onLine === false);
      var cap = isOffline ? Math.min(18, filteredSkins.length) : Math.min(state.looksVisibleSkins || 20, filteredSkins.length);
      var visibleSkins = filteredSkins.slice(0, cap);
      if (!visibleSkins.length) {
        sGrid.innerHTML = '<div class="col-span-full pvp-surface p-6 text-center text-xs text-[#8f9bb3]">Not in the gallery. Press Search to look up "' + esc(state.skinFilterQuery) + '" as a player.</div>';
      } else {
        syncCards(sGrid, visibleSkins.map(function (s) {
          var on = !!(acc && acc.skin === 'custom' && acc.skinName === s.ign);
          var saved = isSkinSaved(s.ign);
          var player = s.uuid || s.ign;
          return { key: s.ign, html: '<div class="relative group">' +
            '<button type="button" data-skin-player="' + player + '" class="skin-pick-btn w-full p-2.5 rounded-xl border ' + (on ? 'bg-white/[0.09] border-white/25 shadow-[inset_0_1px_0_rgba(255,255,255,0.16)]' : 'bg-white/[0.03] border-white/[0.08] hover:border-white/20 hover:bg-white/[0.06]') + ' text-left cursor-pointer transition">' +
            '<div class="w-full h-24 rounded-lg mb-2 flex items-center justify-center bg-[#070a12]/70 overflow-hidden"><img data-player-skin="' + player + '" data-name="' + s.ign + '" alt="" decoding="async" class="h-24 object-contain" /></div>' +
            '<div class="text-xs font-bold text-white truncate">' + esc(s.ign) + '</div>' +
            '<div class="text-[10px] text-[#8f9bb3] truncate">' + esc(s.known ? s.known + ' \u2022 ' + s.tag : s.tag) + '</div></button>' +
            '<button type="button" data-save-skin="' + s.ign + '" title="' + (saved ? 'Remove from Saved' : 'Save Skin') + '" class="save-skin-btn absolute top-2 right-2 w-6 h-6 rounded-lg border text-[11px] flex items-center justify-center cursor-pointer transition ' + (saved ? 'bg-white/15 border-white/30 text-[#f5b942]' : 'bg-[#0b0f19]/80 border-white/10 text-[#8f9bb3] hover:text-white hover:border-white/25') + '">' + (saved ? '&#9733;' : '&#9734;') + '</button></div>' };
        }), keepNew);
      }
      if (sFooter) {
        sFooter.classList.remove('hidden');
        if (isOffline) {
          sFooter.textContent = 'Offline mode — showing ' + visibleSkins.length + ' built-in popular skins.';
        } else if (visibleSkins.length < filteredSkins.length) {
          sFooter.textContent = 'Showing ' + visibleSkins.length + ' of ' + filteredSkins.length + ' skins • Scroll down to load more…';
        } else {
          sFooter.textContent = '' + filteredSkins.length + ' skins';
        }
      }
      if ($('looksLibraryHint') && !isCapesTab) {
        $('looksLibraryHint').textContent = isOffline ? (visibleSkins.length + ' Offline Skins') : (filteredSkins.length + ' Skins');
      }
    }
    fresh.forEach(hydrateSkinThumbs);
    sGrid.querySelectorAll('[data-again]').forEach(function (card) { delete card.dataset.again; hydrateSkinThumbs(card); });

    var cGrid = $('capePresetGrid');
    if (isSavedMode) {
      var cList = state.savedCapes.slice();
      if (!cList.length) {
        cGrid.innerHTML = '<div class="col-span-full pvp-surface p-7 text-center space-y-2">' +
          '<div class="text-sm font-bold text-white">No Saved Capes Yet</div>' +
          '<p class="text-xs text-[#8f9bb3]">Save a cape in Discover, or upload your own .png.</p></div>';
      } else {
        syncCards(cGrid, cList.map(function (c, idx) {
          var prev = c.dataUrl ? '' : makeCapePreviewUrl(c.id);
          var on = (activeCapeId === c.id) || !!(acc && c.dataUrl && acc.capeUrl === c.dataUrl);
          return { key: 'saved ' + c.name + idx, html: '<div class="relative group">' +
            '<button type="button" data-saved-cape-idx="' + idx + '" class="saved-cape-pick-btn w-full p-2.5 rounded-xl border ' + (on ? 'bg-white/[0.09] border-white/25 shadow-[inset_0_1px_0_rgba(255,255,255,0.16)]' : 'bg-white/[0.03] border-white/[0.08] hover:border-white/20 hover:bg-white/[0.06]') + ' text-left cursor-pointer transition">' +
            '<div class="w-full h-20 rounded-lg mb-2 flex items-center justify-center bg-[#070a12]/70 overflow-hidden">' +
            (c.dataUrl ? '<div style="width:40px;height:64px;overflow:hidden;position:relative"><img src="' + esc(c.dataUrl) + '" alt="" style="position:absolute;left:-4px;top:-4px;width:256px;height:128px;image-rendering:pixelated" /></div>' : '<img src="' + prev + '" alt="" style="width:40px;height:64px;image-rendering:pixelated" />') +
            '</div><div class="text-xs font-bold text-white truncate pr-5">' + esc(c.name) + '</div><div class="text-[10px] text-[#8f9bb3] truncate">' + esc(c.tag || 'Saved') + '</div></button>' +
            '<button type="button" data-unsave-cape-idx="' + idx + '" title="Remove from Saved" class="unsave-cape-btn absolute top-2 right-2 w-6 h-6 rounded-lg bg-[#0b0f19]/85 border border-white/15 text-[11px] text-[#8f9bb3] hover:text-white hover:bg-[#ff3348] flex items-center justify-center cursor-pointer transition">&times;</button></div>' };
        }), keepNew);
      }
    } else {
      var capeQ = (state.capeFilterQuery || '').trim();
      var discoverCapes = capePresets.filter(function (c) {
        if (c.id === 'none') return false;
        if (capeQ && !matchesKeywordTokens(c.name + ' ' + c.tag + ' ' + c.id, capeQ)) return false;
        return true;
      });
      if (!discoverCapes.length) {
        cGrid.innerHTML = '<div class="col-span-full pvp-surface p-6 text-center text-xs text-[#8f9bb3]">No built-in capes matched "' + esc(capeQ) + '". Press Search to look up a player.</div>';
      } else {
        syncCards(cGrid, discoverCapes.map(function (c) {
          var on = activeCapeId === c.id;
          var saved = isCapeSaved(c.id);
          var prev = makeCapePreviewUrl(c.id);
          return { key: c.id, html: '<div class="relative group">' +
            '<button type="button" data-cape="' + c.id + '" class="cape-pick-btn w-full p-2.5 rounded-xl border ' + (on ? 'bg-white/[0.09] border-white/25 shadow-[inset_0_1px_0_rgba(255,255,255,0.16)]' : 'bg-white/[0.03] border-white/[0.08] hover:border-white/20 hover:bg-white/[0.06]') + ' text-left cursor-pointer transition">' +
            '<div class="w-full h-20 rounded-lg mb-2 flex items-center justify-center bg-[#070a12]/70 overflow-hidden">' +
            '<img src="' + prev + '" alt="" style="width:40px;height:64px;image-rendering:pixelated" />' +
            '</div><div class="text-xs font-bold text-white truncate">' + esc(c.name) + '</div><div class="text-[10px] text-[#8f9bb3] truncate">' + esc(c.tag) + '</div></button>' +
            '<button type="button" data-save-cape-id="' + esc(c.id) + '" data-save-cape-name="' + esc(c.name) + '" data-save-cape-tag="' + esc(c.tag) + '" title="' + (saved ? 'Remove from Saved' : 'Save Cape') + '" class="save-cape-btn absolute top-2 right-2 w-6 h-6 rounded-lg border text-[11px] flex items-center justify-center cursor-pointer transition ' + (saved ? 'bg-white/15 border-white/30 text-[#f5b942]' : 'bg-[#0b0f19]/80 border-white/10 text-[#8f9bb3] hover:text-white hover:border-white/25') + '">' + (saved ? '&#9733;' : '&#9734;') + '</button>' +
            '</div>' };
        }), keepNew);
      }
      if ($('looksLibraryHint') && isCapesTab) {
        $('looksLibraryHint').textContent = discoverCapes.length + ' Capes';
      }
    }

    var rmSkinBtn = $('looksRemoveSkinBtn');
    if (rmSkinBtn) rmSkinBtn.disabled = !acc || (activeSkinId === 'crimson' && !state.looksSkinPreviewUrl);
    var armsBtn = $('looksArmsBtn');
    if (armsBtn) {
      armsBtn.classList.toggle('hidden', activeSkinId !== 'custom' || !!state.looksSkinPreviewUrl);
      armsBtn.textContent = acc && acc.skinSlim ? 'Arms: Slim' : 'Arms: Wide';
    }
    var rmCapeBtn = $('looksRemoveCapeBtn');
    if (rmCapeBtn) rmCapeBtn.disabled = !acc || (activeCapeId === 'none' && !state.looksCapePreviewUrl);

    var skinName = '';
    if (activeSkinId === 'custom') skinName = acc.skinName || 'Custom skin';
    else {
      for (var i = 0; i < legacySkinPalettes.length; i++) if (legacySkinPalettes[i].id === activeSkinId) skinName = legacySkinPalettes[i].name;
    }
    if (!skinName) skinName = legacySkinPalettes[0].name;
    var capeName = 'No Cape';
    for (var j = 0; j < capePresets.length; j++) if (capePresets[j].id === activeCapeId) capeName = capePresets[j].name;
    if (activeCapeId === 'custom') capeName = 'Custom cape';
    $('looksActiveSummary').textContent = skinName + ' \u2022 ' + capeName;
    var note = $('looksPreviewNote');
    if (note) {
      note.textContent = state.looksPreviewApply
        ? 'Preview only \u2014 click "' + (state.looksPreviewApply.type === 'cape' ? 'Apply Previewed Cape' : 'Apply Previewed Skin') + '" to save it.'
        : 'Drag to rotate';
    }
    updateLooksApplyButton();

    // Live draggable 360 degree 3D preview.
    var canvas = $('looksSkinCanvas');
    var skinUrl = state.looksSkinPreviewUrl || skinUrlFor(acc, activeSkinId);
    var capeUrl = state.looksCapePreviewUrl || capeUrlFor(acc, activeCapeId);
    if (canvas && looksViewer) ensureLooksViewer(canvas, skinUrl, capeUrl);
    else if (canvas) afterMotion(function () { if (!looksViewer && state.activeTab === 'looks') ensureLooksViewer(canvas, skinUrl, capeUrl); });

    eachNew('.skin-pick-btn', function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function () {
        var acc = getActiveAccount();
        if (!acc) { showToast('Add a Minecraft account first.', true); return; }
        applyPlayerSkin(b.dataset.skinPlayer, b);
      });
    });
    eachNew('.save-skin-btn', function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function (ev) {
        ev.stopPropagation();
        var p = skinPresets.filter(function (x) { return x.ign === b.dataset.saveSkin; })[0];
        var added = toggleSaveSkin({ id: 'ign_' + p.ign.toLowerCase(), name: p.ign, tag: p.known || p.tag, ign: p.ign, uuid: p.uuid });
        renderLooks();
        showToast(added ? p.ign + ' saved.' : p.ign + ' removed from Saved.');
      });
    });
    eachNew('.saved-skin-pick-btn', function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function () {
        var item = state.savedSkins[Number(b.dataset.savedSkinIdx)];
        if (item) applySavedSkinItem(item, b);
      });
    });
    eachNew('.unsave-skin-btn', function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function (ev) {
        ev.stopPropagation();
        var idx = Number(b.dataset.unsaveSkinIdx);
        if (idx >= 0 && idx < state.savedSkins.length) {
          var removed = state.savedSkins.splice(idx, 1)[0];
          persistSavedLooks();
          renderLooks();
          if (removed) showToast('Removed ' + removed.name + ' from Saved.');
        }
      });
    });
    eachNew('.cape-pick-btn', function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function () {
        var acc = getActiveAccount();
        if (!acc) { showToast('Add a Minecraft account first.', true); return; }
        clearLooksSearch('cape');
        if (b.dataset.capeCustom) { showToast('Your custom cape is active.'); return; }
        state.looksCapePreviewUrl = '';
        send('setCape', { accountId: acc.id, cape: b.dataset.cape }).catch(function (err) { showToast(err.message, true); });
      });
    });
    eachNew('.save-cape-btn', function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function (ev) {
        ev.stopPropagation();
        var id = b.dataset.saveCapeId;
        var name = b.dataset.saveCapeName || id;
        var tag = b.dataset.saveCapeTag || 'Cape';
        var added = toggleSaveCape({ id: id, name: name, tag: tag });
        renderLooks();
        showToast(added ? ('Saved ' + name + ' to Saved capes!') : ('Removed ' + name + ' from Saved.'));
      });
    });
    eachNew('.saved-cape-pick-btn', function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function () {
        var acc = getActiveAccount();
        if (!acc) { showToast('Add a Minecraft account first.', true); return; }
        clearLooksSearch('cape');
        var item = state.savedCapes[Number(b.dataset.savedCapeIdx)];
        if (!item) return;
        if (item.dataUrl) {
          applyCapeDataUrl(item.dataUrl, item.name).catch(function () { });
        } else {
          state.looksCapePreviewUrl = '';
          send('setCape', { accountId: acc.id, cape: item.id }).catch(function (err) { showToast(err.message, true); });
        }
      });
    });
    eachNew('.unsave-cape-btn', function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function (ev) {
        ev.stopPropagation();
        var idx = Number(b.dataset.unsaveCapeIdx);
        if (idx >= 0 && idx < state.savedCapes.length) {
          var removed = state.savedCapes.splice(idx, 1)[0];
          persistSavedLooks();
          renderLooks();
          if (removed) showToast('Removed ' + removed.name + ' from Saved.');
        }
      });
    });
  }

  // ------------------------------------------------------------------ accounts

  // Remove and Unlink ask once more. Kept here and not in the button: the list can be drawn again in between.
  var accountAsk = '', accountAskTimer = 0;
  function askedBefore(what) {
    var yes = accountAsk === what;
    clearTimeout(accountAskTimer);
    accountAsk = yes ? '' : what;
    if (!yes) accountAskTimer = setTimeout(function () { accountAsk = ''; renderAccounts(); }, 4000);
    renderAccounts();
    return yes;
  }

  function renderAccounts() {
    var grid = $('accountsGrid');
    if (state.accounts.length === 0) {
      grid.innerHTML = '<div class="col-span-full pvp-card p-8 text-center space-y-2 border-dashed border-white/15">' +
        '<div class="font-display text-2xl font-bold text-white">No Accounts Yet</div>' +
        '<p class="text-xs text-[#8f9bb3] max-w-md mx-auto">Sign in with Microsoft or create a local account to play.</p></div>';
      return;
    }
    grid.innerHTML = state.accounts.map(function (a) {
      return '<div class="pvp-card p-4 border ' + (a.active ? 'border-white/25 bg-white/[0.04] shadow-[0_0_24px_rgba(255,255,255,0.06),inset_0_1px_0_rgba(255,255,255,0.16)]' : 'border-white/[0.09]') + ' flex flex-col justify-between gap-3.5">' +
        '<div class="flex items-center justify-between gap-2"><div class="flex items-center gap-3 min-w-0">' +
        '<div class="w-10 h-10 rounded-xl bg-gradient-to-br from-[#ff3348] to-[#141b2c] flex items-center justify-center font-bold text-white shrink-0">' + accountFace(a) + '</div>' +
        '<div class="min-w-0"><div class="text-sm font-bold text-white truncate">' + esc(a.name) + '</div><div class="text-[11px] text-[#8f9bb3]">' + esc(a.type) + '</div></div></div>' +
        (a.googleLinked ? '<span class="px-2 py-0.5 rounded bg-[#2fc96b]/15 text-[#2fc96b] border border-[#2fc96b]/35 text-[10px] font-bold shrink-0">Google Synced</span>' : '<span class="px-2 py-0.5 rounded bg-[#f5b942]/15 text-[#f5b942] text-[10px] font-bold shrink-0">Not Linked</span>') +
        '</div><div class="flex flex-col gap-2">' +
        '<button data-link-acc="' + esc(a.id) + '" class="link-google-acc-btn w-full py-2 rounded-lg text-xs font-bold cursor-pointer ' + (accountAsk === 'unlink ' + a.id ? 'bg-[#ff3348]/20 text-[#ff6b7d] border border-[#ff3348]/60' : a.googleLinked ? 'btn-emerald' : 'btn-crimson') + '">' +
        (accountAsk === 'unlink ' + a.id ? 'Click again to Unlink Google?' : a.googleLinked ? '&#10003; Synced to Website (Unlink)' : 'Link with Google (Sync Stats)') + '</button>' +
        '<div class="flex items-center gap-2">' +
        '<button data-select-acc="' + esc(a.id) + '" class="select-acc-btn flex-1 py-2 rounded-lg btn-ghost-pvp text-xs font-semibold cursor-pointer">' + (a.active ? 'Currently Active' : 'Switch to Account') + '</button>' +
        '<button data-remove-acc="' + esc(a.id) + '" data-remove-name="' + esc(a.name) + '" title="Remove Account" class="remove-acc-btn px-3 py-2 rounded-lg bg-[#ff3348]/10 hover:bg-[#ff3348] text-[#ff6b7d] hover:text-white border border-[#ff3348]/35 text-xs font-bold transition cursor-pointer shrink-0">' + (accountAsk === 'remove ' + a.id ? 'Confirm?' : 'Remove') + '</button>' +
        '</div></div></div>';
    }).join('');

    grid.querySelectorAll('.select-acc-btn').forEach(function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function () {
        send('switchAccount', { id: b.dataset.selectAcc }).then(function () {
          var acc = getActiveAccount();
          showToast('Active account switched to ' + (acc ? acc.name : ''));
        }).catch(function (err) { showToast(err.message, true); });
      });
    });
    grid.querySelectorAll('.link-google-acc-btn').forEach(function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function () {
        var acc = null;
        for (var i = 0; i < state.accounts.length; i++) if (state.accounts[i].id === b.dataset.linkAcc) acc = state.accounts[i];
        if (!acc) return;
        if (!acc.googleLinked) { openGoogleModal(acc); return; }
        if (!askedBefore('unlink ' + acc.id)) return;
        send('unlinkGoogle', { id: acc.id }).then(function () { showToast('Unlinked Google from "' + acc.name + '".'); }).catch(function (err) { showToast(err.message, true); });
      });
    });
    grid.querySelectorAll('.remove-acc-btn').forEach(function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function () {
        var id = b.dataset.removeAcc;
        var name = b.dataset.removeName || 'account';
        if (!askedBefore('remove ' + id)) return;
        send('removeAccount', { id: id }).then(function () {
          showToast('Removed account "' + name + '".');
        }).catch(function (err) { showToast(err.message, true); });
      });
    });
  }

  // ------------------------------------------------------------------ tabs and tour

  // One marker per tab group glides to the tab with the class "active". It also follows when a label or the
  // window changes size, and then it jumps without the animation.
  function glideTabs(group) {
    var line = group.classList.contains('seg-line');
    var mark = document.createElement('span');
    var shown = null;
    mark.className = 'seg-mark';
    mark.setAttribute('aria-hidden', 'true');
    group.insertBefore(mark, group.firstChild);
    var boxes = new Map(), at = null, moving = null;
    var nav = group.id === 'topNav';
    function measure() {
      group.querySelectorAll(':scope > button').forEach(function (tab) {
        var w = tab.offsetWidth;
        if (!w) { boxes.delete(tab); return; }
        var inset = nav ? parseFloat(getComputedStyle(tab).paddingLeft) : 0;
        boxes.set(tab, {
          x: tab.offsetLeft + inset, y: tab.offsetTop + (line ? tab.offsetHeight + (nav ? 6 : -1) : 0),
          w: w - inset * 2, h: line ? 3 : tab.offsetHeight
        });
      });
    }
    // Uses the measured places: a click must not make the browser lay out the page.
    function place() {
      var tab = group.querySelector(':scope > button.active');
      var to = tab && boxes.get(tab);
      if (!to) { shown = at = null; mark.style.opacity = '0'; return; }
      if (at && shown === tab && at.x === to.x && at.y === to.y && at.w === to.w && at.h === to.h) return;
      var from = shown && shown !== tab ? at : null;
      if (from && moving && moving.playState === 'running') {
        var m = new DOMMatrix(getComputedStyle(mark).transform);
        from = { x: m.e, w: at.w * m.a };
      }
      if (moving) { moving.cancel(); moving = null; }
      var put = 'translate(' + to.x + 'px,' + to.y + 'px)';
      mark.style.width = to.w + 'px';
      mark.style.height = to.h + 'px';
      mark.style.transform = put;
      mark.style.opacity = '1';
      if (from) {
        moving = mark.animate([{ transform: 'translate(' + from.x + 'px,' + to.y + 'px) scaleX(' + from.w / to.w + ')' }, { transform: put + ' scaleX(1)' }],
          { duration: 320, easing: 'cubic-bezier(0.3, 1.18, 0.4, 1)' });
      }
      shown = tab;
      at = to;
    }
    new MutationObserver(function (list) {
      if (list.some(function (m) { return m.target !== mark; })) place();
    }).observe(group, { subtree: true, attributes: true, attributeFilter: ['class'] });
    var sizes = new ResizeObserver(function () { measure(); place(); });
    sizes.observe(group);
    group.querySelectorAll(':scope > button').forEach(function (b) { sizes.observe(b); });
    measure();
    place();
  }

  function switchTab(tabName, fromTour) {
    if (tabName === 'mods') tabName = 'explore';
    if (tabName === 'customize') { openCustomizeModal(); return; }
    closeCustomizeModal();
    if (tabName === 'explore' && !state.installed) {
      if (state.installing) {
        openPackModal();
        showToast('Modpack download in progress...');
      } else {
        showToast('Install the modpack first to manage Mods.', true);
        pulseInstallButton();
      }
      return;
    }
    if (tabName === 'looks' && state.accounts.length === 0) {
      showToast('Add an account first.');
      return;
    }
    state.activeTab = tabName;
    var mainEl = $('appMain');
    if (mainEl) mainEl.scrollTop = 0;
    var el = $('tab-' + tabName);
    document.querySelectorAll('.tab-view').forEach(function (s) { s.classList.toggle('hidden', s !== el); });
    if (el) {
      motionEnds = performance.now() + 240;
      triggerRightPanelAnim(el);
    }
    document.querySelectorAll('.top-tab').forEach(function (b) { b.classList.toggle('active', b.dataset.tab === tabName); });
    var modDock = $('modCategoryDock');
    if (modDock) modDock.classList.toggle('hidden', tabName !== 'explore');
    syncViewerRenderPause();
    if (tabName === 'explore') loadMods();
    if (tabName === 'looks') renderLooks();
    if (tabName === 'accounts') renderAccounts();
    if (tabName === 'play') {
      afterMotion(renderHomeState);
      if (!state.lbCache[state.lbFilter]) refreshLeaderboard(state.lbFilter);
    }
    if (!fromTour && state.tourStep >= 0) {
      var step = tourSteps[state.tourStep];
      if (step && step.requireTab === tabName) setTimeout(renderTourStep, 200);
      else clearSpotlight();
    }
  }

  var tourSteps = [
    { targetId: 'installPackBtn', fallbackId: 'playGameBtn', requireTab: 'play', title: 'Play', desc: 'Install the modpack and start Minecraft here.' },
    { targetId: 'openCustomizeBtn', fallbackId: 'heroStage', requireTab: 'play', title: 'Theme and wallpaper', desc: 'Change the color and the wallpaper.' },
    { targetId: 'rightTabFriends', fallbackId: 'rightTabBoard', requireTab: 'play', title: 'Leaderboard and friends', desc: 'See the ranked leaderboard, your stats and your friends.' },
    { targetId: 'openAddAccountModalBtn', fallbackId: 'accountsGrid', requireTab: 'accounts', title: 'Accounts', desc: 'Add your accounts. Link one with Google to save its rank.' },
    { targetId: 'modSearchInput', fallbackId: 'modrinthGrid', requireTab: 'explore', title: 'Mods', desc: 'Find and install mods, resource packs and shaders.' },
    { targetId: 'looksTabSkinsBtn', fallbackId: 'looksPreviewBox', requireTab: 'looks', title: 'Skins and capes', desc: 'Pick a skin and a cape, or upload your own.' },
    { targetId: 'settingsSearchInput', fallbackId: 'settingsList', requireTab: 'settings', title: 'Settings', desc: 'Memory, window size and repair.' },
    { targetId: 'headerHelpBtn', fallbackId: 'playGameBtn', requireTab: 'play', title: 'Ready to play', desc: 'Press ? to see this tour again.' }
  ];

  var elevatedEl = null;

  function clearSpotlight() {
    if (elevatedEl) { elevatedEl.classList.remove('tour-elevated'); elevatedEl = null; }
    var ring = $('tourHighlightRing');
    var callout = $('tourCallout');
    if (ring) ring.classList.add('hidden');
    if (callout) callout.classList.add('hidden');
  }

  function spotlightElement(target, badgeText, title, desc) {
    clearSpotlight();
    var isFirst = state.tourStep <= 0;
    var isLast = state.tourStep >= tourSteps.length - 1;
    var prevBtn = $('tourPrevBtn');
    var nextBtn = $('tourNextFallback');
    if (prevBtn) {
      prevBtn.classList.toggle('opacity-40', isFirst);
      prevBtn.classList.toggle('pointer-events-none', isFirst);
    }
    if (nextBtn) {
      nextBtn.classList.remove('hidden');
      nextBtn.innerHTML = isLast ? 'Finish &#10003;' : 'Next &rarr;';
    }
    $('tourStepBadge').textContent = badgeText;
    $('tourTitle').textContent = title;
    $('tourDesc').textContent = desc;
    $('tourSkipBtn').classList.remove('hidden');

    var callout = $('tourCallout');
    if (!target || target.offsetParent === null) {
      callout.style.left = Math.max(16, Math.round((window.innerWidth - 310) / 2)) + 'px';
      callout.style.top = Math.max(80, Math.round((window.innerHeight - 200) / 2)) + 'px';
      callout.classList.remove('hidden');
      return;
    }
    try { target.scrollIntoView({ behavior: 'smooth', block: 'center' }); } catch (e) { }
    setTimeout(function () {
      if (state.tourStep < 0) return;
      var rect = target.getBoundingClientRect();
      var pad = 6;
      var ring = $('tourHighlightRing');
      ring.style.top = (rect.top - pad) + 'px';
      ring.style.left = (rect.left - pad) + 'px';
      ring.style.width = (rect.width + pad * 2) + 'px';
      ring.style.height = (rect.height + pad * 2) + 'px';
      ring.classList.remove('hidden');
      target.classList.add('tour-elevated');
      elevatedEl = target;
      var cw = 305;
      var left = rect.left;
      if (left + cw > window.innerWidth - 16) left = window.innerWidth - cw - 16;
      if (left < 16) left = 16;
      var top = rect.bottom + 14;
      if (top + 195 > window.innerHeight) top = Math.max(16, rect.top - 195);
      callout.style.left = left + 'px';
      callout.style.top = top + 'px';
      callout.classList.remove('hidden');
    }, 120);
  }

  function renderTourStep() {
    clearSpotlight();
    if (state.tourStep < 0 || state.tourStep >= tourSteps.length) {
      state.tourStep = -1;
      return;
    }
    var step = tourSteps[state.tourStep];
    if (step.requireTab && state.activeTab !== step.requireTab) {
      switchTab(step.requireTab, true);
      setTimeout(renderTourStep, 180);
      return;
    }
    if (step.targetId === 'looksTabSkinsBtn' && state.looksSubTab !== 'skins' && $('looksTabSkinsBtn')) {
      $('looksTabSkinsBtn').click();
    }
    var target = $(step.targetId);
    if (!target || target.offsetParent === null) {
      target = step.fallbackId ? $(step.fallbackId) : null;
    }
    spotlightElement(target, 'STEP ' + (state.tourStep + 1) + ' OF ' + tourSteps.length, step.title, step.desc);
  }

  function startInteractiveTour() {
    closeCustomizeModal();
    if ($('modDetailModal')) $('modDetailModal').classList.add('hidden');
    state.tourStep = 0;
    switchTab('play', true);
    setTimeout(renderTourStep, 160);
  }

  function endTour(completed) {
    clearSpotlight();
    state.tourStep = -1;
    if (!state.tourDoneSent) {
      state.tourDoneSent = true;
      send('setSetting', { key: 'tutorialDone', value: true }).catch(function () { });
    }
    if (completed) showToast('You are ready to play.');
  }

  function nextTourStep() {
    if (state.tourStep < 0) return;
    state.tourStep++;
    if (state.tourStep >= tourSteps.length) {
      endTour(true);
    } else {
      renderTourStep();
    }
  }

  function prevTourStep() {
    if (state.tourStep <= 0) return;
    state.tourStep--;
    renderTourStep();
  }

  function advanceTourIfAt(stepIdx) {
    if (state.tourStep !== stepIdx) return;
    nextTourStep();
  }

  function openCustomizeModal() {
    var m = $('customizeModal');
    if (!m) return;
    renderCustomizeTab();
    applyTheme(state.settings.selectedBg || 'arena');
    setBgStyleMode(state.settings.bgStyleMode || 'adaptive');
    m.classList.remove('hidden');
  }

  function closeCustomizeModal() {
    var m = $('customizeModal');
    if (m) m.classList.add('hidden');
  }

  function renderCustomizeTab() {
    var acc = getActiveAccount();
    var hasBg = !!(acc && acc.customBgUrl);
    var thumb = $('customBgThumb');
    var removeBtn = $('removeCustomBgBtn');
    var card = $('customBgCard');
    var arena = $('defaultArenaImgBtn');
    if (hasBg) {
      thumb.src = acc.customBgUrl;
      thumb.classList.remove('hidden');
      removeBtn.classList.remove('hidden');
      $('customBgLabelText').textContent = 'Change Custom Image';
      if (card) { card.classList.remove('border-[#222c41]'); card.classList.add('border-[#ff3348]'); }
      if (arena) { arena.classList.remove('border-[#ff3348]'); arena.classList.add('border-[#222c41]'); }
    } else {
      thumb.classList.add('hidden');
      thumb.removeAttribute('src');
      removeBtn.classList.add('hidden');
      $('customBgLabelText').textContent = 'Upload Custom Image';
      if (card) { card.classList.remove('border-[#ff3348]'); card.classList.add('border-[#222c41]'); }
      if (arena) { arena.classList.remove('border-[#222c41]'); arena.classList.add('border-[#ff3348]'); }
    }
  }

  // ------------------------------------------------------------------ Google link modal

  function openGoogleModal(acc) {
    if (!acc) { showToast('Add a Minecraft account first before linking Google!', true); switchTab('accounts'); return; }
    $('gLinkAccName').textContent = acc.name;
    $('googleOauthUrlInput').value = 'Preparing sign-in link...';
    $('openBrowserGoogleLabel').textContent = 'Open & Sign In';
    $('openBrowserGoogleBtn').disabled = true;
    if (state.tourStep === 3) clearSpotlight();
    $('googleLinkModal').classList.remove('hidden');
    send('googleBegin', { id: acc.id }, 60000).then(function (res) {
      state.google = res;
      $('googleOauthUrlInput').value = res.url;
      $('openBrowserGoogleLabel').textContent = 'Open in ' + res.browser + ' & Sign In';
      $('openBrowserGoogleBtn').disabled = false;
    }).catch(function (err) {
      state.google = null;
      $('googleOauthUrlInput').value = 'Could not create the sign-in link.';
      $('openBrowserGoogleLabel').textContent = 'Try Again';
      $('openBrowserGoogleBtn').disabled = false;
      showToast(err.message, true);
    });
  }

  function closeGoogleModal() {
    $('googleLinkModal').classList.add('hidden');
    if (state.google) {
      send('googleCancel').catch(function () { });
      state.google = null;
    }
  }

  function updateTimerDom() {
    var t = $('sessionTimerText');
    if (t) t.textContent = formatTimer(state.launchSeconds);
    var l = $('runningPhaseLabel');
    if (l) l.textContent = state.runningPhaseLabel;
  }

  function startLocalRun() {
    state.running = true;
    state.launching = true;
    state.phase = 'launching';
    state.runningPhaseLabel = 'Launching...';
    state.launchSeconds = 0;
    clearInterval(state.timerHandle);
    state.timerHandle = setInterval(function () {
      state.launchSeconds++;
      updateTimerDom();
    }, 1000);
    updateTimerDom();
    renderHomeState();
  }

  function stopLocalRun(phase) {
    clearInterval(state.timerHandle);
    state.timerHandle = null;
    state.running = false;
    state.launching = false;
    state.phase = phase || 'idle';
    state.runningPhaseLabel = 'Launching...';
    state.launchSeconds = 0;
    updateTimerDom();
    renderHomeState();
  }

  // ------------------------------------------------------------------ crash

  var crash = null;
  function openCrashModal(c) {
    crash = c;
    $('crashReason').textContent = c.reason;
    $('crashDetail').textContent = c.detail || '';
    $('crashDetail').classList.toggle('hidden', !c.detail);
    var memory = /Settings/.test(c.reason);
    $('crashFixBtn').classList.toggle('hidden', !c.modId && !memory);
    $('crashFixBtn').textContent = c.modId ? 'Turn off ' + c.modName : 'Open Settings';
    $('crashModal').classList.remove('hidden');
  }

  function closeCrashModal() { $('crashModal').classList.add('hidden'); }

  // ------------------------------------------------------------------ screenshots

  var SHOT_ICONS = {
    copy: '<rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/>',
    show: '<path d="M4 20h16a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-8l-2-3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z"/>',
    del: '<path d="M3 6h18M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"/>'
  };
  var shotThumbs = {}, shotWatcher = null;

  function openShots() {
    $('shotsModal').classList.remove('hidden');
    send('screenshots').then(renderShots).catch(function (err) { showToast(err.message, true); });
  }

  function closeShots() {
    $('shotsModal').classList.add('hidden');
    if (shotWatcher) shotWatcher.disconnect();
    $('shotsGrid').innerHTML = '';
  }

  function shotButton(what, title) {
    return '<button data-shot-do="' + what + '" title="' + title + '" class="w-8 h-8 rounded-lg bg-[#070a12]/80 border border-white/15 text-[#c9d2e3] hover:text-white flex items-center justify-center cursor-pointer">' +
      '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">' + SHOT_ICONS[what] + '</svg></button>';
  }

  function renderShots(res) {
    var items = res.items || [], grid = $('shotsGrid');
    $('shotsCount').textContent = items.length || '';
    if (!items.length) {
      grid.innerHTML = '<div class="col-span-full p-10 text-center text-xs text-[#8f9bb3]">No screenshots yet. Press F2 in the game.</div>';
      return;
    }
    var big = items.map(function (s) {
      return { url: 'https://screenshots.sprintengine.example/' + encodeURIComponent(s.name) + '?v=' + s.time, caption: new Date(s.time).toLocaleString() };
    });
    grid.innerHTML = items.map(function (s, i) {
      return '<div data-shot="' + i + '" class="group relative aspect-video rounded-xl overflow-hidden bg-[#101624] border border-white/10 hover:border-white/30 transition cursor-pointer">' +
        '<img alt="" class="w-full h-full object-cover"' + (shotThumbs[s.name + s.time] ? ' src="' + shotThumbs[s.name + s.time] + '"' : '') + ' />' +
        '<div class="absolute top-2 right-2 flex gap-1.5 opacity-0 group-hover:opacity-100 transition">' + shotButton('copy', 'Copy') + shotButton('show', 'Show in folder') + shotButton('del', 'Move to Recycle Bin') + '</div>' +
        '<div class="absolute inset-x-0 bottom-0 px-2.5 py-1.5 text-[11px] text-white bg-[#070a12]/70">' + esc(big[i].caption) + '</div></div>';
    }).join('');

    if (shotWatcher) shotWatcher.disconnect();
    shotWatcher = new IntersectionObserver(function (seen) {
      seen.forEach(function (e) {
        if (!e.isIntersecting) return;
        shotWatcher.unobserve(e.target);
        var s = items[e.target.dataset.shot], key = s.name + s.time;
        if (shotThumbs[key]) return;
        send('screenshotThumb', { name: s.name }).then(function (r) {
          shotThumbs[key] = r.dataUrl;
          e.target.querySelector('img').src = r.dataUrl;
        }).catch(function () { });
      });
    }, { root: grid, rootMargin: '300px' });

    grid.querySelectorAll('[data-shot]').forEach(function (tile) {
      shotWatcher.observe(tile);
      var i = Number(tile.dataset.shot), name = items[i].name;
      tile.addEventListener('click', function () { openModLightbox(big[i].url, big[i].caption, big, i); });
      tile.querySelectorAll('[data-shot-do]').forEach(function (b) {
        markBound(b, 'click');
        b.addEventListener('click', function (e) {
          e.stopPropagation();
          var what = b.dataset.shotDo;
          send({ copy: 'screenshotCopy', show: 'screenshotShow', del: 'screenshotDelete' }[what], { name: name }).then(function (r) {
            if (what === 'copy') showToast('Copied.');
            if (what === 'del') { renderShots(r); showToast('Moved to the Recycle Bin.'); }
          }).catch(function (err) { showToast(err.message, true); });
        });
      });
    });
  }

  // ------------------------------------------------------------------ bridge events

  function applyState(s) {
    if (!s || typeof s !== 'object') return;
    var prevActive = getActiveAccount();
    var prevKey = prevActive ? prevActive.id + '|' + prevActive.name + '|' + (prevActive.googleLinked ? '1' : '0') : '';
    state.installed = !!s.installed;
    state.installing = !!s.installing;
    state.phase = s.phase || state.phase || 'idle';
    if (state.phase === 'launching' || state.phase === 'running') state.running = true;
    else if ((state.phase === 'stopped' || state.phase === 'idle') && !state.launching) state.running = false;
    state.packName = s.packName || state.packName;
    state.packVersion = s.packVersion || state.packVersion;
    state.mcVersion = s.mcVersion || state.mcVersion;
    state.fabricVersion = s.fabricVersion || state.fabricVersion;
    state.gameDir = s.gameDir || state.gameDir;
    state.playSeconds = s.playSeconds || 0;
    state.accounts = Array.isArray(s.accounts) ? s.accounts : [];
    state.settings = Object.assign({}, state.settings, s.settings || {});
    if (Array.isArray(s.mods) && !state.modsCore.length) state.modsCore = s.mods.filter(function (m) { return m.core; });
    state.coreFiles = s.coreFiles || 0;

    var acc = getActiveAccount();
    var key = acc ? acc.id + '|' + acc.name + '|' + (acc.googleLinked ? '1' : '0') : '';
    if (key !== state.activeKey) {
      state.activeKey = key;
      state.lbCache = {};
      state.lbPending = {};
      state.friendsLoadedFor = '';
      state.friendsMessage = '';
      state.looksSkinPreviewUrl = '';
      state.looksCapePreviewUrl = '';
      state.looksPreviewApply = null;
      state.looksFacingBack = false;
      if (state.activeTab === 'play' || state.ready) refreshLeaderboard(state.lbFilter);
    }
    state.activeKey = key;

    state.launcherVersion = s.launcherVersion || state.launcherVersion;
    if (s.launcherUpdate || ['checking', 'newest'].indexOf(state.launcherUpdate) < 0) state.launcherUpdate = s.launcherUpdate || '';
    renderLauncherUpdate();

    applySettingsToDom();
    if (!state.running && state.phase !== 'stopped' && state.phase !== 'launching') updateTimerDom();
    renderHomeState();
    renderFriends();
    refreshFriends(false);
    if (state.activeTab === 'accounts') renderAccounts();
    if (state.activeTab === 'explore') renderModrinth();
    if (state.activeTab === 'looks') renderLooks();
    var customizeEl = $('customizeModal');
    if (customizeEl && !customizeEl.classList.contains('hidden')) renderCustomizeTab();

    if (!state.ready) {
      state.ready = true;
      if (window.__pvpTest) window.__pvpTest.ready = true;
      setTimeout(preparePages, 1500);
      if (!state.settings.tutorialDone && state.accounts.length === 0) {
        setTimeout(function () { if (state.ready && state.tourStep < 0) startInteractiveTour(); }, 600);
      }
    }
  }

  // ------------------------------------------------------------------ update of the launcher itself

  function renderLauncherUpdate() {
    var status = state.launcherUpdate, btn = $('checkLauncherUpdateBtn');
    $('launcherVersionLabel').textContent = state.launcherVersion || '';
    $('launcherUpdateBtn').classList.toggle('hidden', status !== 'ready');
    btn.disabled = status === 'checking' || status === 'downloading';
    btn.textContent = { checking: 'Checking...', downloading: 'Updating ' + (state.launcherUpdatePct || 0) + '%', ready: 'Restart now', newest: 'Up to date' }[status] || 'Check for updates';
  }

  function setLauncherUpdate(status, pct) {
    state.launcherUpdate = status;
    state.launcherUpdatePct = pct || 0;
    renderLauncherUpdate();
  }

  function restartToUpdate() {
    send('restartToUpdate', {}, 60000).catch(function (err) { showToast(err.message, true); });
  }

  function openPackModal() {
    state.packMinimized = false;
    var modal = $('packInstallModal');
    if (modal) modal.classList.remove('hidden');
    var pill = $('packMiniPill');
    if (pill) pill.classList.add('hidden');
  }

  function hidePackProgress() {
    state.packMinimized = false;
    var modal = $('packInstallModal');
    if (modal) modal.classList.add('hidden');
    var pill = $('packMiniPill');
    if (pill) pill.classList.add('hidden');
  }

  function renderPackPill() {
    var step = $('packMiniStep');
    if (step) step.textContent = state.packStep || 'Installing...';
    var pctEl = $('packMiniPct');
    if (pctEl) pctEl.textContent = Math.round(state.packPct || 0) + '%';
    var bar = $('packMiniBar');
    if (bar) bar.style.width = Math.max(0, Math.min(100, state.packPct || 0)) + '%';
  }

  function minimizePackModal() {
    state.packMinimized = true;
    var modal = $('packInstallModal');
    if (modal) modal.classList.add('hidden');
    renderPackPill();
    var pill = $('packMiniPill');
    if (pill) pill.classList.remove('hidden');
  }

  function renderPackProgress(data) {
    state.packStep = data.stepLabel || state.packStep;
    var pct = Math.max(0, Math.min(100, Math.round(data.pct || 0)));
    state.packPct = pct;
    $('packStepLabel').textContent = state.packStep;
    $('packPctLabel').textContent = pct + '%';
    $('packProgressBar').style.width = pct + '%';
    var files = Math.max(0, Number(data.fileCount) || 0);
    var total = Math.max(0, Number(data.total) || 0);
    $('packFileCount').textContent = files + ' / ' + total + ' files';
    renderPackPill();
    // Every pack install or startup auto-sync must show live progress: open the modal unless minimized.
    if (state.installing) {
      if (state.packMinimized) $('packMiniPill').classList.remove('hidden');
      else $('packInstallModal').classList.remove('hidden');
    }
  }

  function pulseInstallButton() {
    var btn = $('installPackBtn');
    if (!btn) return;
    btn.classList.remove('pulse-install');
    void btn.offsetWidth;
    btn.classList.add('pulse-install');
    clearTimeout(state.installPulseTimer);
    state.installPulseTimer = setTimeout(function () { btn.classList.remove('pulse-install'); }, 3000);
  }

  function showLaunchProgress(step, pct, detail) {
    state.launching = true;
    if (step) state.launchStep = step;
    if (pct != null) state.launchPct = Math.max(0, Math.min(100, Math.round(pct)));
    var m = $('launchProgressModal');
    if (m) m.classList.remove('hidden');
    var l = $('launchStepLabel');
    if (l) l.textContent = state.launchStep;
    var p = $('launchPctLabel');
    if (p) p.textContent = Math.round(state.launchPct) + '%';
    var b = $('launchProgressBar');
    if (b) b.style.width = Math.max(0, Math.min(100, state.launchPct)) + '%';
    if (detail) {
      var d = $('launchDetailLabel');
      if (d) d.textContent = detail;
    }
  }

  function hideLaunchProgress() {
    state.launching = false;
    var m = $('launchProgressModal');
    if (m) m.classList.add('hidden');
  }

  function handleEvent(name, data) {
    data = data || {};
    switch (name) {
      case 'state':
        applyState(data);
        break;
      case 'toast':
        showToast(data.message, !!data.error);
        break;
      case 'packProgress':
        renderPackProgress(data);
        break;
      case 'packDone':
        state.packDoneCount++;
        state.installed = true;
        state.installing = false;
        hidePackProgress();
        state.packName = data.packName || state.packName;
        showToast(data.skipped ? '' : state.packName + ' ' + (data.packVersion || state.packVersion) + ' installed.');
        advanceTourIfAt(0);
        break;
      case 'launcherUpdate':
        setLauncherUpdate(data.status, data.pct);
        break;
      case 'packFailed':
        state.installing = false;
        hidePackProgress();
        showToast(data.message || 'Install failed.', true);
        break;
      case 'launchProgress':
        showLaunchProgress(data.stepLabel || state.launchStep || 'Preparing launch...', data.pct || 0, data.detail || '');
        break;
      case 'gamePhase':
        state.phase = data.phase || state.phase;
        if (data.phase === 'running') {
          hideLaunchProgress();
          state.running = true;
          state.runningPhaseLabel = 'Running';
          updateTimerDom();
          renderHomeState();
        } else if (data.phase === 'launching') {
          if (data.pid && data.pid > 0) {
            // Minecraft spawned: drop the launch progress modal and show Running + STOP clearly.
            hideLaunchProgress();
          } else {
            showLaunchProgress('Preparing Minecraft ' + state.mcVersion + '...', state.launchPct || 0, '');
          }
          state.running = true;
          state.runningPhaseLabel = 'Launching...';
          updateTimerDom();
          renderHomeState();
        } else if (data.phase === 'stopped') {
          hideLaunchProgress();
          stopLocalRun('stopped');
        }
        break;
      case 'gameExited':
        hideLaunchProgress();
        state.phase = data.stopped ? 'stopped' : 'idle';
        state.playSeconds = data.playSeconds || state.playSeconds;
        if (!data.stopped) {
          if (data.crash) openCrashModal(data.crash);
          else if (data.noWindow) showToast('Minecraft could not start. Press Play to check the game files and try again.', true);
          else if (data.exitCode && data.exitCode !== 0) showToast('Minecraft closed with exit code ' + data.exitCode + '.', true);
          else showToast('Minecraft closed.');
        }
        stopLocalRun(data.stopped ? 'stopped' : 'idle');
        break;
      case 'modInstallProgress':
        if (data.projectId) {
          if (data.done) {
            delete state.modBusy[data.projectId];
            renderModInstallBanner();
            updateModDetailAction();
          } else {
            state.modBusy[data.projectId] = {
              mode: 'installing',
              title: data.title || data.projectId,
              step: data.step || 'Downloading...',
              pct: data.pct || 0
            };
            updateModInstallProgressDom(data);
            updateModDetailProgress();
          }
        }
        break;
      case 'repairProgress':
        if ($('checkRepairBtn').disabled) $('checkRepairBtn').textContent = 'Checking ' + data.pct + '%';
        break;
      case 'googleResult':
        $('googleLinkModal').classList.add('hidden');
        if (data.ok) {
          $('googleOauthUrlInput').value = '';
          state.google = null;
          showToast('Linked with Google' + (data.email ? ' (' + data.email + ')' : '') + '!');
          state.lbCache = {};
          state.lbPending = {};
          state.friendsLoadedFor = '';
          state.friendsMessage = '';
          refreshLeaderboard(state.lbFilter);
          refreshFriends(true);
          advanceTourIfAt(3);
        } else {
          showToast(data.error || 'Google sign-in failed.', true);
        }
        break;
    }
  }

  function onBridgeMessage(ev) {
    var msg = ev.data;
    if (!msg || typeof msg !== 'object') return;
    if (msg.type === 'reply') {
      var p = pending[msg.reqId];
      if (!p) return;
      delete pending[msg.reqId];
      if (msg.ok) p.resolve(msg.data);
      else p.reject(new Error(msg.error || 'Launcher error'));
    } else if (msg.type === 'event') {
      handleEvent(msg.name, msg.data);
    }
  }

  // ------------------------------------------------------------------ event wiring

  function markBound(el, ev) {
    if (!el) return;
    var list = el.dataset.bound ? el.dataset.bound.split(' ') : [];
    if (list.indexOf(ev) < 0) list.push(ev);
    el.dataset.bound = list.join(' ').trim();
  }

  function bind(id, event, fn) {
    var el = $(id);
    if (el) {
      el.addEventListener(event, fn);
      markBound(el, event);
    }
  }

  function bindToggle(id, cb) {
    var btn = $(id);
    if (!btn) return;
    markBound(btn, 'click');
    btn.addEventListener('click', function () {
      var next = btn.dataset.on !== 'true';
      setToggleDom(id, next);
      if (cb) cb(next);
    });
  }

  function wireEvents() {
    document.querySelectorAll('.top-tab').forEach(function (b) { markBound(b, 'click'); b.addEventListener('click', function () { switchTab(b.dataset.tab); }); });
    bind('brandHomeBtn', 'click', function () { switchTab('play'); });
    document.querySelectorAll('.open-site-link').forEach(function (link) {
      link.addEventListener('click', function (e) {
        e.preventDefault();
        send('openUrl', { url: 'https://pvp-practice.pages.dev/' }).catch(function (err) { showToast(err.message, true); });
      });
    });
    bind('bisectPartnerBtn', 'click', function () {
      send('openUrl', { url: 'https://url-shortener.curseforge.com/KTpt5' }).catch(function (err) { showToast(err.message, true); });
    });

    // Install modpack
    bind('installPackBtn', 'click', function () {
      // Never a silent click: an active download opens its progress modal again.
      if (state.installing || state.packMinimized) {
        state.installing = true;
        openPackModal();
        showToast('Modpack download in progress...');
        return;
      }
      state.installing = true;
      state.packMinimized = false;
      state.packStep = 'Looking for modpack updates...';
      state.packPct = 0;
      $('packStepLabel').textContent = state.packStep;
      $('packPctLabel').textContent = '0%';
      $('packProgressBar').style.width = '0%';
      $('packFileCount').textContent = '0 / 0 files';
      renderPackPill();
      openPackModal();
      send('installPack', {}, 30 * 60 * 1000).catch(function (err) {
        var msg = (err && err.message) || '';
        if (/already running/i.test(msg)) {
          // A startup auto-sync owns the install: show progress instead of an error.
          state.installing = true;
          openPackModal();
          showToast('Modpack download in progress...');
          return;
        }
        state.installing = false;
        hidePackProgress();
        showToast(msg, true);
      });
    });

    bind('packMinimizeBtn', 'click', function () {
      minimizePackModal();
      showToast('Download goes on in the corner.');
    });
    bind('packMiniPill', 'click', function () { openPackModal(); });

    // Play / Stop
    bind('playGameBtn', 'click', function () {
      var acc = getActiveAccount();
      if (!acc) {
        showToast('Add a Microsoft or Local account first to unlock Play!', true);
        switchTab('accounts');
        return;
      }
      if (state.installing || state.packMinimized) {
        state.installing = true;
        openPackModal();
        showToast('Modpack download in progress...');
        return;
      }
      if (!state.installed) {
        showToast('Install the modpack first.', true);
        pulseInstallButton();
        return;
      }
      if (state.running || state.launching) {
        showToast('Minecraft is already launching or running.');
        return;
      }
      startLocalRun();
      showToast('Launching Minecraft...');
      send('play', {}, 15 * 60 * 1000).then(function (res) {
        if (res && res.cancelled) {
          hideLaunchProgress();
          stopLocalRun('stopped');
        }
      }).catch(function (err) {
        hideLaunchProgress();
        stopLocalRun('idle');
        showToast(err.message, true);
      });
    });

    bind('cancelLaunchBtn', 'click', function () {
      showToast('Cancelling launch...');
      send('cancelLaunch', {}, 30000).then(function () {
        hideLaunchProgress();
        stopLocalRun('stopped');
        showToast('Launch cancelled.');
      }).catch(function (err) { showToast(err.message, true); });
    });

    function triggerStopGame() {
      send('stopGame', {}, 30000).then(function () {
        showToast('Minecraft stopped.');
      }).catch(function (err) { showToast(err.message, true); });
    }
    bind('stopGameBtn', 'click', triggerStopGame);

    // Right panel tabs + toggles
    document.querySelectorAll('.seg, .seg-line').forEach(glideTabs);
    bind('rightTabBoard', 'click', function () { if (state.rightTab === 'primary') return; state.rightTab = 'primary'; renderRightPanel(); });
    bind('rightTabFriends', 'click', function () { if (state.rightTab === 'friends') return; state.rightTab = 'friends'; refreshFriends(false); renderRightPanel(); });
    bind('profileBoardToggleBtn', 'click', function () {
      var acc = getActiveAccount();
      if (!acc) { showToast('Add a Minecraft account first!', true); switchTab('accounts'); return; }
      if (!acc.googleLinked) { openGoogleModal(acc); return; }
      state.rightPrimary = state.rightPrimary === 'profile' ? 'leaderboard' : 'profile';
      state.rightTab = 'primary';
      renderRightPanel();
    });

    document.querySelectorAll('.lb-seg-btn').forEach(function (btn) {
      markBound(btn, 'click');
      btn.addEventListener('click', function () {
        state.lbFilter = btn.dataset.lb;
        document.querySelectorAll('.lb-seg-btn').forEach(function (b) {
          b.classList.toggle('active', b === btn);
        });
        renderLeaderboard();
        refreshLeaderboard(state.lbFilter);
      });
    });
    document.querySelectorAll('.fr-seg-btn').forEach(function (btn) {
      markBound(btn, 'click');
      btn.addEventListener('click', function () {
        state.friendsTab = btn.dataset.ftab;
        document.querySelectorAll('.fr-seg-btn').forEach(function (b) {
          b.classList.toggle('active', b === btn);
        });
        renderFriends();
      });
    });

    // Google modal
    bind('copyLoginLinkBtn', 'click', function () {
      var input = $('googleOauthUrlInput');
      var url = input.value;
      if (!url || !state.google) { showToast('The sign-in link is not ready yet.', true); return; }
      function done() { showToast('Login link copied! Paste it in any browser to sign in.'); }
      if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(url).then(done).catch(fallback);
      else fallback();
      function fallback() {
        try { input.focus(); input.select(); document.execCommand('copy'); done(); } catch (e) { showToast('Select the link and copy it manually.', true); }
      }
    });
    bind('openBrowserGoogleBtn', 'click', function () {
      if (!state.google) { showToast('The sign-in link is not ready yet.', true); return; }
      send('googleOpenBrowser').then(function (res) {
        $('openBrowserGoogleLabel').textContent = 'Waiting for Google sign-in in ' + res.browser + '...';
        showToast('Opened ' + res.browser + '. Finish signing in, then return here.');
      }).catch(function (err) { showToast(err.message, true); });
    });
    bind('skipGoogleModalBtn', 'click', function () { closeGoogleModal(); advanceTourIfAt(3); });
    bind('closeGoogleModalBtn', 'click', function () { closeGoogleModal(); advanceTourIfAt(3); });

    // Account dropdown
    bind('openAccountsBtn', 'click', function (e) {
      e.stopPropagation();
      state.dropdownOpen = !state.dropdownOpen;
      if (state.dropdownOpen) state.dropdownView = 'main';
      renderAccountDropdown();
    });
    bind('ddSwitchBtn', 'click', function (e) { e.stopPropagation(); state.dropdownView = 'switch'; renderAccountDropdown(); });
    bind('ddBackToMainBtn', 'click', function (e) { e.stopPropagation(); state.dropdownView = 'main'; renderAccountDropdown(); });
    bind('ddStatsBtn', 'click', function (e) {
      e.stopPropagation();
      state.dropdownOpen = false;
      state.dropdownView = 'main';
      var acc = getActiveAccount();
      state.rightPrimary = (acc && acc.googleLinked) ? 'profile' : 'leaderboard';
      state.rightTab = 'primary';
      switchTab('play');
    });
    bind('ddAccountsBtn', 'click', function (e) {
      e.stopPropagation();
      state.dropdownOpen = false;
      state.dropdownView = 'main';
      renderAccountDropdown();
      switchTab('accounts');
    });
    bind('ddManageAccountsBtn', 'click', function (e) {
      e.stopPropagation();
      state.dropdownOpen = false;
      state.dropdownView = 'main';
      renderAccountDropdown();
      switchTab('accounts');
    });
    document.addEventListener('click', function (e) {
      if (state.dropdownOpen && !$('accountDropdownWrap').contains(e.target)) {
        state.dropdownOpen = false;
        state.dropdownView = 'main';
        renderAccountDropdown();
      }
    });
    bind('closeAccountsBtn', 'click', function () { switchTab('play'); });

    // Customize Theme & Background modal / quick home shortcuts (never dead buttons)
    bind('openCustomizeBtn', 'click', function () { openCustomizeModal(); });
    bind('closeCustomizeBtn', 'click', function () { closeCustomizeModal(); });
    bind('customizeModal', 'click', function (e) { if (e.target === $('customizeModal')) closeCustomizeModal(); });
    document.addEventListener('keydown', function (e) {
      if (e.key === 'Escape') {
        var m = $('customizeModal');
        if (m && !m.classList.contains('hidden')) closeCustomizeModal();
      }
    });
    bind('quickModsBtn', 'click', function () { switchTab('mods'); });
    bind('quickLooksBtn', 'click', function () { switchTab('looks'); });
    bind('quickShotsBtn', 'click', openShots);
    bind('closeShotsBtn', 'click', closeShots);
    bind('shotsModal', 'click', function (e) { if (e.target === $('shotsModal')) closeShots(); });
    bind('crashCloseBtn', 'click', closeCrashModal);
    bind('crashReportBtn', 'click', function () {
      send('openCrashReport').catch(function (err) { showToast(err.message, true); });
    });
    bind('crashFixBtn', 'click', function () {
      closeCrashModal();
      if (crash.modId) switchMod(crash.modId, false, crash.modName).catch(function () { });
      else switchTab('settings');
    });
    function openFolder(folder) {
      send('openFolder', { folder: folder }).catch(function (err) { showToast(err.message, true); });
    }
    document.querySelectorAll('.open-folder-btn').forEach(function (b) {
      markBound(b, 'click');
      b.addEventListener('click', function () { openFolder(b.dataset.folder); });
    });
    bind('openModsFolderBtn', 'click', function () {
      openFolder({ resourcepacks: 'resourcepacks', shaders: 'shaderpacks' }[state.modCategory] || 'mods');
    });
    document.querySelectorAll('.color-theme-card').forEach(function (c) {
      markBound(c, 'click');
      c.addEventListener('click', function () {
        var nextTheme = c.dataset.theme || 'arena';
        var prev = state.settings.selectedBg || 'arena';
        applyTheme(nextTheme);
        send('setSetting', { key: 'selectedBg', value: nextTheme }).then(function () {
          if (nextTheme === 'auto') {
            var acc = getActiveAccount();
            var hasBg = !!(acc && acc.customBgUrl);
            showToast('Color matched to your ' + (hasBg ? 'wallpaper.' : 'skin.'));
          } else {
            showToast('Color changed.');
          }
        }).catch(function (err) {
          applyTheme(prev);
          showToast(err.message, true);
        });
      });
    });
    bind('bgModeAdaptiveBtn', 'click', function () {
      setBgStyleMode('adaptive');
      send('setSetting', { key: 'bgStyleMode', value: 'adaptive' }).then(function () {
        showToast('Background: true colors.');
      }).catch(function (err) { showToast(err.message, true); });
    });
    bind('bgModeBlendBtn', 'click', function () {
      setBgStyleMode('blend');
      send('setSetting', { key: 'bgStyleMode', value: 'blend' }).then(function () {
        showToast('Background: monochrome.');
      }).catch(function (err) { showToast(err.message, true); });
    });
    bind('defaultArenaImgBtn', 'click', function () {
      send('clearBg').then(function () {
        if ((state.settings.selectedBg || 'arena') === 'auto') applyAutoMatchTheme();
        showToast('Default wallpaper.');
      }).catch(function (err) { showToast(err.message, true); });
    });
    bind('removeCustomBgBtn', 'click', function (e) {
      e.preventDefault();
      e.stopPropagation();
      send('clearBg').then(function () {
        if ((state.settings.selectedBg || 'arena') === 'auto') applyAutoMatchTheme();
        showToast('Wallpaper removed.');
      }).catch(function (err) { showToast(err.message, true); });
    });
    bind('customBgUpload', 'change', function (e) {
      var f = e.target.files && e.target.files[0];
      if (!f) return;
      if (f.size > 15 * 1024 * 1024) { showToast('Image is too big (max 15 MB).', true); return; }
      if (!getActiveAccount()) { showToast('Add a Minecraft account first.', true); return; }
      var r = new FileReader();
      r.onload = function () {
        send('uploadBg', { dataUrl: r.result }, 60000).then(function () {
          if ((state.settings.selectedBg || 'arena') === 'auto') applyAutoMatchTheme();
          showToast('Wallpaper changed.');
        }).catch(function (err) { showToast(err.message, true); });
      };
      r.readAsDataURL(f);
      e.target.value = '';
    });

    // Mods / Explore tab
    bind('modInstallCancelBtn', 'click', function () {
      var busy = state.modBusy || {};
      Object.keys(busy).forEach(function (pid) {
        if (busy[pid] && busy[pid].mode === 'installing') {
          state.modCancelRequested[pid] = true;
          delete state.modBusy[pid];
        }
      });
      renderModInstallBanner();
      renderModrinth();
      updateModDetailAction();
      showToast('Download cancelled.');
      send('modrinthCancel').catch(function () { });
    });
    bind('modSearchInput', 'input', function () {
      if (state.onlyInstalledMods) { renderModrinth(); return; }
      clearTimeout(state.modSearchTimer);
      state.modSearchTimer = setTimeout(loadMods, 400);
    });
    bind('modSearchInput', 'keydown', function (e) {
      if (e.key === 'Enter') {
        e.preventDefault();
        clearTimeout(state.modSearchTimer);
        if (state.onlyInstalledMods) renderModrinth(); else loadMods();
      }
    });
    bind('browseModrinthBtn', 'click', function () {
      state.onlyInstalledMods = false;
      loadMods();
    });
    bind('filterInstalledBtn', 'click', function () {
      state.onlyInstalledMods = true;
      renderModrinth();
    });
    document.querySelectorAll('.mod-cat-btn').forEach(function (btn) {
      markBound(btn, 'click');
      btn.addEventListener('click', function () {
        state.modCategory = btn.dataset.cat;
        document.querySelectorAll('.mod-cat-btn').forEach(function (b) {
          b.classList.toggle('active', b === btn);
        });
        state.modsResults = [];
        loadMods();
      });
    });
    bind('closeModDetailBtn', 'click', closeModDetailModal);
    bind('modDetailActionBtn', 'click', function () {
      var d = state.activeModDetail;
      if (!d || d.core) return;
      var mod = findModById(d.projectId || d.id) || d;
      installOrRemoveMod(mod);
    });
    bind('modDetailOpenSiteBtn', 'click', function () {
      var d = state.activeModDetail;
      if (d && d.projectUrl) send('openUrl', { url: d.projectUrl }).catch(function (err) { showToast(err.message, true); });
    });
    bind('closeModLightboxBtn', 'click', closeModLightbox);
    bind('modLightboxZoomIn', 'click', function () { setLightboxZoom(lbState.scale + 0.5); });
    bind('modLightboxZoomOut', 'click', function () { setLightboxZoom(lbState.scale - 0.5); });
    bind('modLightboxZoomReset', 'click', function () { setLightboxZoom(1); });
    bind('modLightboxPrev', 'click', function () { showLightboxIndex(lbState.index - 1); });
    bind('modLightboxNext', 'click', function () { showLightboxIndex(lbState.index + 1); });
    var detailBackdrop = $('modDetailModal');
    if (detailBackdrop) detailBackdrop.addEventListener('click', function (e) { if (e.target === detailBackdrop) closeModDetailModal(); });
    var lbBackdrop = $('modGalleryLightbox');
    var lbStage = $('modLightboxStage');
    var lbImg = $('modLightboxImg');
    if (lbBackdrop) lbBackdrop.addEventListener('click', function (e) { if (e.target === lbBackdrop || e.target === lbStage) closeModLightbox(); });
    if (lbStage) lbStage.addEventListener('wheel', function (e) {
      e.preventDefault();
      setLightboxZoom(lbState.scale + (e.deltaY < 0 ? 0.35 : -0.35));
    }, { passive: false });
    if (lbImg) {
      lbImg.addEventListener('dblclick', function () { setLightboxZoom(lbState.scale > 1.05 ? 1 : 2.2); });
      lbImg.addEventListener('mousedown', function (e) {
        if (lbState.scale <= 1) return;
        lbState.dragging = true;
        lbState.sx = e.clientX - lbState.tx;
        lbState.sy = e.clientY - lbState.ty;
        applyLightboxTransform();
      });
      window.addEventListener('mousemove', function (e) {
        if (!lbState.dragging) return;
        lbState.tx = e.clientX - lbState.sx;
        lbState.ty = e.clientY - lbState.sy;
        applyLightboxTransform();
      });
      window.addEventListener('mouseup', function () {
        if (!lbState.dragging) return;
        lbState.dragging = false;
        applyLightboxTransform();
      });
    }
    document.addEventListener('keydown', function (e) {
      var lb = $('modGalleryLightbox');
      if (!lb || lb.classList.contains('hidden')) return;
      if (e.key === 'Escape') { closeModLightbox(); e.stopImmediatePropagation(); }
      else if (e.key === 'ArrowLeft') showLightboxIndex(lbState.index - 1);
      else if (e.key === 'ArrowRight') showLightboxIndex(lbState.index + 1);
      else if (e.key === '+' || e.key === '=') setLightboxZoom(lbState.scale + 0.5);
      else if (e.key === '-') setLightboxZoom(lbState.scale - 0.5);
      else if (e.key === '0') setLightboxZoom(1);
    });

    // Looks tab
    bind('skinUploadInput', 'change', function (e) {
      var file = e.target.files && e.target.files[0];
      if (!file) return;
      var acc = getActiveAccount();
      if (!acc) { showToast('Add a Minecraft account first.', true); return; }
      if (!/\.png$/i.test(file.name)) { showToast('Skin must be a .png file.', true); return; }
      var fileName = file.name;
      var r = new FileReader();
      r.onload = function () {
        readSkin(String(r.result)).then(function (skin) {
          var name = fileName.replace(/\.png$/i, '');
          autoSaveCustomSkin(skin.dataUrl, skin.slim, name);
          return applySkin(acc, skin.dataUrl, skin.slim, name);
        }).catch(function (err) { showToast(err.message, true); });
      };
      r.readAsDataURL(file);
      e.target.value = '';
    });
    bind('capeUploadInput', 'change', function (e) {
      var file = e.target.files && e.target.files[0];
      if (!file) return;
      var acc = getActiveAccount();
      if (!acc) { showToast('Add a Minecraft account first.', true); return; }
      if (!/\.png$/i.test(file.name)) { showToast('Cape must be a .png file.', true); return; }
      var fileName = file.name;
      var r = new FileReader();
      r.onload = function () {
        normalizeCapeImage(String(r.result)).then(function (norm) {
          autoSaveCustomCape(norm, fileName);
          return applyCapeDataUrl(norm, 'Uploaded');
        }).catch(function (err) { showToast(err.message || 'Could not read the cape image.', true); });
      };
      r.readAsDataURL(file);
      e.target.value = '';
    });
    function setLooksSubTab(which) {
      var isCapes = which === 'capes';
      state.looksSubTab = isCapes ? 'capes' : 'skins';
      clearLooksSearch();
      var sp = $('looksSkinsPanel');
      var cp = $('looksCapesPanel');
      if (sp) sp.classList.toggle('hidden', isCapes);
      if (cp) cp.classList.toggle('hidden', !isCapes);
      triggerRightPanelAnim(isCapes ? cp : sp);
      if ($('looksTabSkinsBtn')) $('looksTabSkinsBtn').classList.toggle('active', !isCapes);
      if ($('looksTabCapesBtn')) $('looksTabCapesBtn').classList.toggle('active', isCapes);
      renderLooks();
    }
    function setLooksMode(mode) {
      state.looksMode = mode === 'saved' ? 'saved' : 'discover';
      clearLooksSearch();
      if ($('looksModeSavedBtn')) $('looksModeSavedBtn').classList.toggle('active', state.looksMode === 'saved');
      if ($('looksModeDiscoverBtn')) $('looksModeDiscoverBtn').classList.toggle('active', state.looksMode === 'discover');
      triggerRightPanelAnim(state.looksSubTab === 'capes' ? $('capePresetGrid') : $('skinPresetGrid'));
      renderLooks();
    }
    bind('looksTabSkinsBtn', 'click', function () { setLooksSubTab('skins'); });
    bind('looksTabCapesBtn', 'click', function () { setLooksSubTab('capes'); });
    bind('looksModeSavedBtn', 'click', function () { setLooksMode('saved'); });
    bind('looksModeDiscoverBtn', 'click', function () { setLooksMode('discover'); });
    bind('looksRemoveSkinBtn', 'click', function () {
      var acc = getActiveAccount();
      if (!acc) { showToast('Add a Minecraft account first.', true); return; }
      clearLooksSearch('skin');
      state.looksSkinPreviewUrl = '';
      send('setSkinPreset', { accountId: acc.id, skin: 'crimson' }).then(function () {
        renderLooks();
        showToast('Skin reset to default.');
      }).catch(function (err) { showToast(err.message || 'Could not reset skin.', true); });
    });
    bind('looksArmsBtn', 'click', function () {
      var acc = getActiveAccount();
      if (acc) send('setSkinSlim', { accountId: acc.id, slim: !acc.skinSlim }).then(renderLooks).catch(function (err) { showToast(err.message, true); });
    });
    bind('looksRemoveCapeBtn', 'click', function () {
      var acc = getActiveAccount();
      if (!acc) { showToast('Add a Minecraft account first.', true); return; }
      clearLooksSearch('cape');
      state.looksCapePreviewUrl = '';
      send('setCape', { accountId: acc.id, cape: 'none' }).then(function () {
        renderLooks();
        showToast('Cape removed.');
      }).catch(function (err) { showToast(err.message || 'Could not remove cape.', true); });
    });
    var appMainEl = $('appMain');
    if (appMainEl) {
      appMainEl.addEventListener('scroll', function () {
        if (state.activeTab !== 'explore' || state.onlyInstalledMods) return;
        if (!state.modsHasMore || state.modsLoading || state.modsLoadingMore) return;
        var nearBottom = appMainEl.scrollTop + appMainEl.clientHeight >= appMainEl.scrollHeight - 260;
        if (nearBottom) loadMoreMods();
      });
    }
    var skinScrollWrap = $('skinScrollWrap');
    if (skinScrollWrap) {
      skinScrollWrap.addEventListener('scroll', function () {
        if (state.looksMode !== 'discover' || state.looksSubTab !== 'skins') return;
        if (typeof navigator !== 'undefined' && navigator.onLine === false) return;
        var nearBottom = skinScrollWrap.scrollTop + skinScrollWrap.clientHeight >= skinScrollWrap.scrollHeight - 120;
        if (!nearBottom) return;
        var filteredCount = getFilteredDiscoverSkins().length;
        if ((state.looksVisibleSkins || 20) < filteredCount) {
          state.looksVisibleSkins = Math.min(filteredCount, (state.looksVisibleSkins || 20) + 16);
          renderLooks();
        }
      });
    }
    document.querySelectorAll('.looks-style-chip').forEach(function (btn) {
      markBound(btn, 'click');
      btn.addEventListener('click', function () {
        state.looksStyleFilter = btn.dataset.skinStyle || 'All';
        state.looksVisibleSkins = 20;
        if ($('skinScrollWrap')) $('skinScrollWrap').scrollTop = 0;
        document.querySelectorAll('.looks-style-chip').forEach(function (b) {
          b.classList.toggle('active', b === btn);
        });
        renderLooks();
      });
    });
    document.querySelectorAll('.looks-anim-btn').forEach(function (btn) {
      markBound(btn, 'click');
      btn.addEventListener('click', function () {
        state.looksAnimMode = btn.dataset.looksAnim || 'idle';
        document.querySelectorAll('.looks-anim-btn').forEach(function (b) {
          b.classList.toggle('active', b === btn);
        });
      });
    });
    bind('skinSearchBtn', 'click', function () { previewSearchedSkin($('skinSearchInput') ? $('skinSearchInput').value : ''); });
    bind('skinSearchInput', 'input', function (e) {
      state.skinFilterQuery = (e.target.value || '').trim();
      state.looksVisibleSkins = 40;
      renderLooks();
    });
    bind('skinSearchInput', 'keydown', function (e) {
      if (e.key === 'Enter') { e.preventDefault(); previewSearchedSkin(e.target.value || ''); }
    });
    bind('capeSearchBtn', 'click', function () { previewSearchedCapes($('capeSearchInput') ? $('capeSearchInput').value : ''); });
    bind('capeSearchInput', 'input', function (e) {
      state.capeFilterQuery = (e.target.value || '').trim();
      renderLooks();
    });
    bind('capeSearchInput', 'keydown', function (e) {
      if (e.key === 'Enter') { e.preventDefault(); previewSearchedCapes(e.target.value || ''); }
    });
    bind('looksApplySearchBtn', 'click', applyPreviewed);
    bind('looksFlipBtn', 'click', function () {
      state.looksFacingBack = !state.looksFacingBack;
      try {
        if (looksViewer) {
          looksViewer.playerObject.rotation.y = state.looksFacingBack ? Math.PI : 0;
          looksViewer.controls.update();
        }
      } catch (e) { }
    });
    bind('looksBackPlayBtn', 'click', function () {
      clearLooksSearch();
      switchTab('play');
    });

    // Add Account modal
    bind('openAddAccountModalBtn', 'click', function () {
      if (state.tourStep === 3) clearSpotlight();
      $('addAccountModal').classList.remove('hidden');
    });
    bind('closeAddAccModal', 'click', function () {
      $('addAccountModal').classList.add('hidden');
      if (state.tourStep === 3) renderTourStep();
    });
    bind('addMsAccountBtn', 'click', function () {
      var btn = $('addMsAccountBtn');
      if (btn.disabled) return;
      btn.disabled = true;
      btn.textContent = 'Waiting for Microsoft sign-in...';
      showToast('Opening Microsoft sign-in. Finish in the window that opens.');
      send('addMicrosoftAccount', {}, 10 * 60 * 1000).then(function (res) {
        btn.disabled = false;
        btn.textContent = 'Sign in with Microsoft';
        $('addAccountModal').classList.add('hidden');
        showToast('Microsoft Account added: ' + (res && res.added ? res.added : ''));
        advanceTourIfAt(3);
      }).catch(function (err) {
        btn.disabled = false;
        btn.textContent = 'Sign in with Microsoft';
        showToast(err.message, true);
      });
    });
    bind('addLocalAccountBtn', 'click', function () {
      var val = ($('newLocalUsername').value || '').trim();
      if (!/^[a-zA-Z0-9_]{3,16}$/.test(val)) { showToast('Username must be 3-16 letters/numbers/underscores.', true); return; }
      send('addLocalAccount', { name: val }).then(function () {
        $('newLocalUsername').value = '';
        $('addAccountModal').classList.add('hidden');
        showToast('Local account "' + val + '" created.');
        advanceTourIfAt(3);
      }).catch(function (err) { showToast(err.message, true); });
    });

    // Settings
    bindToggle('toggleFullscreen', function (v) {
      send('setSetting', { key: 'fullscreen', value: v }).catch(function (err) { showToast(err.message, true); });
      showToast(v ? 'Minecraft will launch in Fullscreen.' : 'Windowed resolution enabled.');
    });
    bindToggle('toggleHideChar', function (v) {
      state.settings.hideCharacter = v;
      renderHomeState();
      send('setSetting', { key: 'hideCharacter', value: v }).catch(function (err) { showToast(err.message, true); });
    });
    bind('ramSlider', 'input', function (e) {
      state.settings.ramGb = Number(e.target.value);
      $('ramValueLabel').textContent = Number(e.target.value).toFixed(1) + ' GB';
    });
    bind('ramSlider', 'change', function (e) {
      send('setSetting', { key: 'ramGb', value: Number(e.target.value) }).catch(function (err) { showToast(err.message, true); });
    });
    bind('simDlSlider', 'input', function (e) {
      state.settings.simDownloads = Number(e.target.value);
      $('simDlLabel').textContent = String(e.target.value);
    });
    bind('simDlSlider', 'change', function (e) {
      send('setSetting', { key: 'simDownloads', value: Number(e.target.value) }).catch(function (err) { showToast(err.message, true); });
    });
    bind('launchBehaviorSelect', 'change', function (e) {
      state.settings.launchBehavior = e.target.value;
      send('setSetting', { key: 'launchBehavior', value: e.target.value }).then(function () { showToast('Launch behavior updated.'); }).catch(function (err) { showToast(err.message, true); });
    });
    bind('browserSelect', 'change', function (e) {
      state.settings.preferredBrowser = e.target.value;
      send('setSetting', { key: 'preferredBrowser', value: e.target.value }).then(function () { showToast('Browser: ' + e.target.selectedOptions[0].text + '.'); }).catch(function (err) { showToast(err.message, true); });
    });
    bind('resWidth', 'change', function (e) {
      send('setSetting', { key: 'resWidth', value: Number(e.target.value) || 1280 }).catch(function (err) { showToast(err.message, true); });
    });
    bind('resHeight', 'change', function (e) {
      send('setSetting', { key: 'resHeight', value: Number(e.target.value) || 720 }).catch(function (err) { showToast(err.message, true); });
    });
    bind('toggleCustomCursor', 'click', function (e) {
      state.settings.customCursor = !state.settings.customCursor;
      setToggleDom('toggleCustomCursor', state.settings.customCursor);
      document.body.classList.toggle('custom-cursor-on', state.settings.customCursor);
      if (typeof syncRedDotCursor === 'function') {
        syncRedDotCursor(state.settings.customCursor, e && e.clientX, e && e.clientY);
      }
      send('setSetting', { key: 'customCursor', value: state.settings.customCursor }).catch(function (err) { showToast(err.message, true); });
    });
    bind('launcherUpdateBtn', 'click', restartToUpdate);
    bind('checkLauncherUpdateBtn', 'click', function () {
      if (state.launcherUpdate === 'ready') { restartToUpdate(); return; }
      setLauncherUpdate('checking');
      send('checkLauncherUpdate', {}, 40000).then(function (res) {
        if (state.launcherUpdate === 'checking') setLauncherUpdate(res.available ? 'downloading' : 'newest');
      }).catch(function () {
        setLauncherUpdate('');
        showToast('Could not check for updates.', true);
      });
    });
    bind('sendDiagBtn', 'click', function () {
      var btn = $('sendDiagBtn');
      if (btn.disabled) return;
      btn.disabled = true;
      showToast('Creating the report...');
      send('sendDiag', {}, 120000).then(function (res) {
        showToast('Report saved: ' + res.path);
      }).catch(function (err) { showToast(err.message, true); }).finally(function () { btn.disabled = false; });
    });
    bind('checkRepairBtn', 'click', function () {
      $('checkRepairBtn').disabled = true;
      $('checkRepairBtn').textContent = 'Checking...';
      send('checkRepair', {}, 15 * 60 * 1000).then(function (report) {
        showToast(report.message, report.failed > 0);
      }).catch(function (err) { showToast(err.message, true); }).finally(function () { $('checkRepairBtn').disabled = false; $('checkRepairBtn').textContent = 'Check and repair'; });
    });
    bind('undoRepairBtn', 'click', function () {
      send('undoRepair').then(function (res) {
        showToast('Restored ' + res.restored + ' files.');
      }).catch(function (err) { showToast(err.message, true); });
    });
    bind('testJavaBtn', 'click', function () {
      var out = $('testJavaResult');
      if (out) { out.classList.remove('hidden'); out.style.color = '#8f9bb3'; out.textContent = 'Testing Java...'; }
      send('testJava', {}, 40000).then(function (res) {
        var first = String(res.output || '').split('\n')[0] || 'No output';
        if (res.exitCode === 0) {
          if (out) { out.classList.remove('hidden'); out.style.color = '#2fc96b'; out.textContent = '✓ Java OK: ' + first; }
          showToast('Java OK: ' + first);
        } else {
          if (out) { out.classList.remove('hidden'); out.style.color = '#ff6b7d'; out.textContent = '✕ Java test failed (exit ' + res.exitCode + '): ' + first; }
          showToast('Java test failed (exit ' + res.exitCode + '): ' + first, true);
        }
      }).catch(function (err) {
        if (out) { out.classList.remove('hidden'); out.style.color = '#ff6b7d'; out.textContent = '✕ ' + (err.message || 'Java test failed.'); }
        showToast(err.message, true);
      });
    });
    // Clear Data & Cache Manager Modal (with safety countdown timer)
    var clearDataMode = 'cache';
    var clearCountdownTimer = null;
    function stopClearCountdown() {
      if (clearCountdownTimer) { clearInterval(clearCountdownTimer); clearCountdownTimer = null; }
    }
    function resetClearConfirmStep() {
      stopClearCountdown();
      if ($('clearDataConfirmBox')) $('clearDataConfirmBox').classList.add('hidden');
      if ($('clearDataStep1Actions')) $('clearDataStep1Actions').classList.remove('hidden');
      var cBtn = $('confirmClearDataBtn');
      if (cBtn) { cBtn.disabled = true; cBtn.textContent = 'Confirm Delete (5s)'; }
    }
    function setClearDataMode(mode) {
      clearDataMode = mode === 'custom' ? 'custom' : 'cache';
      resetClearConfirmStep();
      var isCache = clearDataMode === 'cache';
      if ($('clearCachePanel')) $('clearCachePanel').classList.toggle('hidden', !isCache);
      if ($('clearAllPanel')) $('clearAllPanel').classList.toggle('hidden', isCache);
      if ($('clearModeCacheBtn')) $('clearModeCacheBtn').classList.toggle('active', isCache);
      if ($('clearModeAllBtn')) $('clearModeAllBtn').classList.toggle('active', !isCache);
      if ($('startClearConfirmBtn')) {
        $('startClearConfirmBtn').textContent = isCache ? 'Continue to Clear Cache' : 'Continue to Delete Selected';
      }
    }
    function closeClearDataModal() {
      resetClearConfirmStep();
      if ($('clearDataModal')) $('clearDataModal').classList.add('hidden');
    }
    bind('clearDataBtn', 'click', function () {
      setClearDataMode('cache');
      if ($('clearDataModal')) $('clearDataModal').classList.remove('hidden');
    });
    bind('closeClearDataModal', 'click', closeClearDataModal);
    bind('cancelClearDataBtn', 'click', closeClearDataModal);
    bind('clearModeCacheBtn', 'click', function () { setClearDataMode('cache'); });
    bind('clearModeAllBtn', 'click', function () { setClearDataMode('custom'); });
    bind('clearSelectAllBtn', 'click', function () {
      document.querySelectorAll('.clear-data-check').forEach(function (cb) { cb.checked = true; });
      resetClearConfirmStep();
    });
    bind('clearDeselectAllBtn', 'click', function () {
      document.querySelectorAll('.clear-data-check').forEach(function (cb) { cb.checked = false; });
      resetClearConfirmStep();
    });
    bind('startClearConfirmBtn', 'click', function () {
      var labels = [];
      if (clearDataMode === 'cache') {
        labels.push('Launcher Cache & Temp Files');
      } else {
        document.querySelectorAll('.clear-data-check').forEach(function (cb) {
          if (cb.checked) labels.push(cb.getAttribute('data-label') || cb.id);
        });
      }
      if (!labels.length) {
        showToast('Select at least one category to delete.', true);
        return;
      }
      stopClearCountdown();
      if ($('clearDataConfirmList')) $('clearDataConfirmList').textContent = labels.join(' • ');
      if ($('clearDataConfirmBox')) $('clearDataConfirmBox').classList.remove('hidden');
      if ($('clearDataStep1Actions')) $('clearDataStep1Actions').classList.add('hidden');
      var cBtn = $('confirmClearDataBtn');
      var secs = clearDataMode === 'cache' ? 3 : 5;
      if (cBtn) {
        cBtn.disabled = true;
        cBtn.textContent = 'Confirm Delete (' + secs + 's)';
      }
      clearCountdownTimer = setInterval(function () {
        secs -= 1;
        if (secs <= 0) {
          stopClearCountdown();
          if (cBtn) {
            cBtn.disabled = false;
            cBtn.textContent = clearDataMode === 'cache' ? 'Confirm Clear Cache' : 'Confirm Permanent Delete';
          }
        } else if (cBtn) {
          cBtn.textContent = 'Confirm Delete (' + secs + 's)';
        }
      }, 1000);
    });
    bind('cancelClearConfirmBtn', 'click', resetClearConfirmStep);
    bind('confirmClearDataBtn', 'click', function () {
      var cBtn = $('confirmClearDataBtn');
      if (cBtn && cBtn.disabled) return;
      stopClearCountdown();
      var payload = clearDataMode === 'cache'
        ? { mode: 'cache', cache: true }
        : {
            mode: 'custom',
            cache: !!($('cdCheckCache') && $('cdCheckCache').checked),
            extraMods: !!($('cdCheckExtraMods') && $('cdCheckExtraMods').checked),
            resourcePacks: !!($('cdCheckResourcePacks') && $('cdCheckResourcePacks').checked),
            shaderPacks: !!($('cdCheckShaderPacks') && $('cdCheckShaderPacks').checked),
            saves: !!($('cdCheckSaves') && $('cdCheckSaves').checked),
            screenshotsAndLogs: !!($('cdCheckLogs') && $('cdCheckLogs').checked),
            userLooks: !!($('cdCheckLooks') && $('cdCheckLooks').checked)
          };
      if (cBtn) { cBtn.disabled = true; cBtn.textContent = 'Clearing...'; }
      send('clearData', payload, 120000).then(function (res) {
        if (payload.cache) state.lbCache = {};
        if (payload.userLooks) {
          state.savedSkins = [];
          state.savedCapes = [];
          persistSavedLooks();
          renderLooks();
        }
        closeClearDataModal();
        showToast(res && res.message ? res.message : 'Selected data cleared.');
        send('getState').then(applyState).catch(function () { });
      }).catch(function (err) {
        resetClearConfirmStep();
        showToast(err.message || 'Could not clear selected data.', true);
      });
    });
    bind('settingsSearchInput', 'input', function (e) {
      var q = (e.target.value || '').toLowerCase();
      var group = null;
      Array.from($('settingsList').children).forEach(function (r) {
        if (!r.classList.contains('setting-row')) { group = r; r.classList.toggle('hidden', !!q); return; }
        var found = !q || (r.textContent + ' ' + (r.dataset.keywords || '')).toLowerCase().includes(q);
        r.classList.toggle('hidden', !found);
        if (found && group) group.classList.remove('hidden');
      });
    });

    // Uninstall
    bind('openUninstallBtn', 'click', function () { $('uninstallModal').classList.remove('hidden'); });
    bind('cancelUninstallBtn', 'click', function () { $('uninstallModal').classList.add('hidden'); });
    bind('confirmUninstallBtn', 'click', function () {
      var keep = $('keepSavesCheck').checked;
      $('uninstallModal').classList.add('hidden');
      send('uninstall', { keepSaves: keep }).then(function () {
        showToast('Uninstall started.');
      }).catch(function (err) { showToast(err.message, true); });
    });

    // Tutorial
    bind('headerHelpBtn', 'click', startInteractiveTour);
    bind('tourSkipBtn', 'click', function () { endTour(false); });
    bind('tourPrevBtn', 'click', prevTourStep);
    bind('tourNextFallback', 'click', nextTourStep);

    // Integrated Custom Titlebar Controls & Window Drag
    bind('winMinBtn', 'click', function () { send('window', { op: 'minimize' }).catch(function () { }); });
    bind('winMaxBtn', 'click', function () { send('window', { op: 'maximize' }).catch(function () { }); });
    bind('winCloseBtn', 'click', function () { send('window', { op: 'close' }).catch(function () { }); });
    document.addEventListener('keydown', function (e) {
      if (e.key !== 'Escape') return;
      var lb = $('modGalleryLightbox');
      if (lb && !lb.classList.contains('hidden')) return;
      ['addAccountModal', 'uninstallModal', 'modDetailModal'].forEach(function (mid) {
        var m = $(mid);
        if (m && !m.classList.contains('hidden')) m.classList.add('hidden');
      });
      if (!$('shotsModal').classList.contains('hidden')) closeShots();
      closeCrashModal();
      if ($('clearDataModal') && !$('clearDataModal').classList.contains('hidden')) closeClearDataModal();
      if ($('customizeModal') && !$('customizeModal').classList.contains('hidden')) closeCustomizeModal();
      if (!$('googleLinkModal').classList.contains('hidden')) closeGoogleModal();
    });
    var appHeader = $('appHeader');
    if (appHeader) {
      appHeader.addEventListener('mousedown', function (e) {
        if (e.button !== 0) return;
        if (e.target && e.target.closest && e.target.closest('button, a, input, nav, #accountDropdownWrap')) return;
        send('window', { op: 'drag' }).catch(function () { });
      });
      appHeader.addEventListener('dblclick', function (e) {
        if (e.target && e.target.closest && e.target.closest('button, a, input, nav, #accountDropdownWrap')) return;
        send('window', { op: 'maximize' }).catch(function () { });
      });
    }

    window.addEventListener('resize', function () { renderCharacterCarousel(); });
  }

  // ------------------------------------------------------------------ glowing red-dot cursor (locked design)

  var syncRedDotCursor = null;

  function initRedDotCursor() {
    var dot = $('pvpCursorDot');
    var halo = $('pvpCursorHalo');
    if (!dot || !halo) return;
    var POOL = 7;
    var sparks = [];
    for (var i = 0; i < POOL; i++) {
      var el = document.createElement('div');
      el.className = 'pvp-cursor-spark';
      document.body.appendChild(el);
      sparks.push({ el: el, x: -100, y: -100, vx: 0, vy: 0, life: 0 });
    }
    var mx = -100, my = -100, hx = -100, hy = -100, lastSpawnX = -100, lastSpawnY = -100, sparkIdx = 0, visible = false, rafId = null;

    function tick() {
      hx += (mx - hx) * 0.28;
      hy += (my - hy) * 0.28;
      halo.style.transform = 'translate3d(' + hx.toFixed(1) + 'px, ' + hy.toFixed(1) + 'px, 0)';
      var anyAlive = Math.abs(mx - hx) > 0.35 || Math.abs(my - hy) > 0.35;
      for (var i = 0; i < POOL; i++) {
        var s = sparks[i];
        if (s.life > 0) {
          s.life -= 0.065;
          s.x += s.vx; s.y += s.vy;
          if (s.life <= 0) { s.life = 0; s.el.style.opacity = '0'; }
          else {
            anyAlive = true;
            s.el.style.opacity = (s.life * 0.72).toFixed(2);
            s.el.style.transform = 'translate3d(' + s.x.toFixed(1) + 'px, ' + s.y.toFixed(1) + 'px, 0) scale(' + (0.45 + s.life * 0.6).toFixed(2) + ')';
          }
        }
      }
      if (anyAlive && state.settings.customCursor && visible) rafId = requestAnimationFrame(tick);
      else rafId = null;
    }

    function clearCursorSparks() {
      visible = false;
      dot.style.opacity = '0';
      halo.style.opacity = '0';
      halo.classList.remove('is-hover');
      for (var i = 0; i < POOL; i++) { sparks[i].life = 0; sparks[i].el.style.opacity = '0'; }
      if (rafId) { cancelAnimationFrame(rafId); rafId = null; }
    }

    syncRedDotCursor = function (enabled, clientX, clientY) {
      if (!enabled) {
        clearCursorSparks();
        return;
      }
      var hasPos = typeof clientX === 'number' && typeof clientY === 'number' && (clientX > 0 || clientY > 0);
      if (hasPos) {
        mx = clientX; my = clientY;
        hx = clientX; hy = clientY;
        lastSpawnX = clientX; lastSpawnY = clientY;
        dot.style.transform = 'translate3d(' + mx + 'px, ' + my + 'px, 0)';
        halo.style.transform = 'translate3d(' + hx + 'px, ' + hy + 'px, 0)';
        visible = true;
        dot.style.opacity = '1';
        halo.style.opacity = '1';
      } else {
        visible = false;
      }
    };

    window.addEventListener('pointermove', function (e) {
      if (!state.settings.customCursor) return;
      mx = e.clientX; my = e.clientY;
      if (!visible) { visible = true; hx = mx; hy = my; }
      dot.style.opacity = '1';
      halo.style.opacity = '1';
      dot.style.transform = 'translate3d(' + mx + 'px, ' + my + 'px, 0)';
      var isInteractive = !!(e.target && e.target.closest && e.target.closest('button, a, input, select, label, .carousel-item'));
      halo.classList.toggle('is-hover', isInteractive);
      var dx = mx - lastSpawnX, dy = my - lastSpawnY;
      if (dx * dx + dy * dy > 320) {
        lastSpawnX = mx; lastSpawnY = my;
        var s = sparks[sparkIdx];
        sparkIdx = (sparkIdx + 1) % POOL;
        s.x = mx; s.y = my;
        s.vx = (Math.random() - 0.5) * 0.9; s.vy = (Math.random() - 0.5) * 0.9;
        s.life = 1;
      }
      if (!rafId) rafId = requestAnimationFrame(tick);
    }, { passive: true });

    document.addEventListener('mouseleave', clearCursorSparks);
    window.addEventListener('blur', clearCursorSparks);
  }

  // ------------------------------------------------------------------ test hook

  // Returns a label for each button without a click handler (used by the self-test audit).
  function collectUnboundButtons() {
    var missing = [];
    var list = document.querySelectorAll('button');
    for (var i = 0; i < list.length; i++) {
      var b = list[i];
      if (b.disabled) continue;
      if (b.dataset.bound && b.dataset.bound.indexOf('click') >= 0) continue;
      missing.push(b.id ? ('#' + b.id) : ((b.textContent || '').replace(/\s+/g, ' ').trim().slice(0, 30) || (b.className || '').split(' ')[0] || 'button'));
    }
    return missing;
  }

  window.__pvpTest = {
    ready: false,
    snapshot: function () {
      var acc = getActiveAccount();
      var playBtn = $('playGameBtn');
      return {
        accounts: state.accounts.length,
        activeName: acc ? acc.name : '',
        activeType: acc ? acc.type : '',
        activeTab: state.activeTab,
        installed: !!state.installed,
        running: !!state.running,
        phase: state.phase || 'idle',
        timerSec: state.launchSeconds || 0,
        playText: (playBtn.textContent || '').replace(/\s+/g, ' ').trim(),
        playLocked: playBtn.dataset.locked === 'true',
        runningBoxVisible: !$('runningControlBox').classList.contains('hidden'),
        playGroupVisible: !$('playReadyGroup').classList.contains('hidden'),
        installVisible: !$('installPackBtn').classList.contains('hidden'),
        packModalVisible: !$('packInstallModal').classList.contains('hidden'),
        packStep: $('packStepLabel').textContent,
        packFileCount: $('packFileCount').textContent,
        installing: !!state.installing,
        packPillVisible: !$('packMiniPill').classList.contains('hidden'),
        packMinimized: !!state.packMinimized,
        installPulsing: $('installPackBtn').classList.contains('pulse-install'),
        launchModalVisible: !$('launchProgressModal').classList.contains('hidden'),
        launchStep: $('launchStepLabel').textContent,
        launchPct: $('launchPctLabel').textContent,
        packDoneCount: state.packDoneCount,
        runningPhaseLabel: $('runningPhaseLabel').textContent,
        packVersion: state.packVersion,
        toast: $('toastMsg').textContent,
        theme: state.settings.selectedBg,
        bgMode: state.settings.bgStyleMode || bgBlendMode,
        customizeModalVisible: !$('customizeModal').classList.contains('hidden'),
        customizeBgLabel: $('customBgLabelText').textContent,
        hasCustomBg: !!(getActiveAccount() && getActiveAccount().customBgUrl),
        unboundButtons: collectUnboundButtons(),
        accountIds: state.accounts.map(function (a) { return a.id; }),
        centerAccId: (function () { var el = document.querySelector('.carousel-item.is-center'); return el ? (el.dataset.accId || '') : ''; })(),
        sideAccIds: Array.prototype.map.call(document.querySelectorAll('.carousel-item.is-side'), function (el) { return el.dataset.accId; }),
        looksUnlocked: state.accounts.length > 0,
        modsUnlocked: !!state.installed,
        friendsCount: state.friends.length,
        friendRequestCount: state.friendRequests.length,
        friendsMessage: state.friendsMessage || '',
        skinCards: document.querySelectorAll('#skinPresetGrid .skin-pick-btn').length,
        capeCards: document.querySelectorAll('#capePresetGrid .cape-pick-btn').length,
        skinThumbReal: document.querySelectorAll('#skinPresetGrid .skin-pick-btn img[data-player-skin]').length,
        capePreviews: document.querySelectorAll('#capePresetGrid .cape-pick-btn img[src^="data:image/png"]').length,
        looksViewerLive: !!looksViewer,
        looksLighting: (function () {
          var v = looksViewer || heroViewer;
          if (!v) return null;
          return { global: v.globalLight ? v.globalLight.intensity : 0, camera: v.cameraLight ? v.cameraLight.intensity : 0 };
        })()
      };
    },
    click: function (id) {
      var el = $(id);
      if (el) el.click();
      return !!el;
    },
    auditButtons: function () {
      return collectUnboundButtons();
    },
    emitEvent: function (name, data) {
      handleEvent(name, data || {});
      return true;
    }
  };

  // ------------------------------------------------------------------ init

  function init() {
    wireEvents();
    initRedDotCursor();
    if (window.lucide) { try { lucide.createIcons(); } catch (e) { } }
    applyTheme(state.settings.selectedBg);
    renderHomeState();
    if (!bridge) {
      showToast('Launcher bridge is not available.', true);
      return;
    }
    bridge.addEventListener('message', onBridgeMessage);
    bridge.postMessage({ action: 'hello' });
    send('getState').then(applyState).catch(function (err) { showToast(err.message, true); });
  }

  init();
})();
