// Talks to the C# side through WebView2. Requests: {id, cmd, args} -> {id, ok, result|error}. Events: {event, data}.
const Bridge = (() => {
  const wv = window.chrome && window.chrome.webview;
  const pending = new Map();
  const listeners = {};
  let nextId = 1;

  function dispatch(msg) {
    if (msg.id && pending.has(msg.id)) {
      const { resolve, reject } = pending.get(msg.id);
      pending.delete(msg.id);
      msg.ok ? resolve(msg.result) : reject(new Error(msg.error || 'Something went wrong.'));
    } else if (msg.event) {
      (listeners[msg.event] || []).forEach(fn => { try { fn(msg.data); } catch (e) { console.error(e); } });
    }
  }

  if (wv) wv.addEventListener('message', e => dispatch(typeof e.data === 'string' ? JSON.parse(e.data) : e.data));

  function call(cmd, args = {}) {
    if (!wv) return Mock.call(cmd, args, dispatch);
    const id = nextId++;
    return new Promise((resolve, reject) => {
      pending.set(id, { resolve, reject });
      wv.postMessage(JSON.stringify({ id, cmd, args }));
    });
  }

  function on(event, fn) { (listeners[event] ||= []).push(fn); }

  return { call, on, isDesktop: !!wv };
})();

// Browser-only stand-in so the page can be previewed outside the app. Not used inside SyncBridge.
const Mock = (() => {
  const now = Date.now(), min = 60000;
  const iso = t => new Date(t).toISOString();
  const state = {
    version: '1.0.1', description: 'Keeps folders, drives and network shares in sync.', dataFolder: 'C:\\Users\\you\\AppData\\Roaming\\SyncBridge',
    settings: { startWithWindows: true, startMinimized: false, closeToTray: true, notifyOnErrors: true, schedulesPaused: false, theme: 'light', checkForUpdates: false },
    jobs: [
      { id: 'a1', name: 'Photos to NAS', enabled: true, mode: 'Backup', left: { path: 'C:\\Users\\you\\Pictures' }, right: { path: '\\\\NAS\\Backup\\Pictures', userName: 'you' }, hasRightPassword: true,
        schedule: { kind: 'Daily', timeOfDay: '02:00', days: [], intervalValue: 60, intervalUnit: 'Minutes', catchUp: true, onStartup: false, whenAvailable: true, realTime: false, realTimeDelaySeconds: 15 },
        filters: { exclude: ['Thumbs.db', '*.tmp'], include: [] }, useArchive: true, archiveDays: 30, compareContents: false, safetyDeletePercent: 50,
        scheduleText: 'Daily at 2:00 AM, when connected', nextRunLocal: iso(now + 190 * min), lastRunLocal: iso(now - 22 * 60 * min), lastStatus: 'Success', lastMessage: '214 copied (3.2 GB), 0 removed' },
      { id: 'b2', name: 'Work folder', enabled: true, mode: 'TwoWay', left: { path: 'D:\\Work' }, right: { path: '\\\\OTHER-PC\\Work' },
        schedule: { kind: 'Interval', intervalValue: 30, intervalUnit: 'Minutes', timeOfDay: '02:00', days: [], catchUp: true, onStartup: true, whenAvailable: false, realTime: true, realTimeDelaySeconds: 15 },
        filters: { exclude: ['~$*', '*.tmp'], include: [] }, useArchive: true, archiveDays: 30, compareContents: false, safetyDeletePercent: 50,
        scheduleText: 'Every 30 minutes, at startup, on file changes', nextRunLocal: iso(now + 12 * min), lastRunLocal: iso(now - 18 * min), lastStatus: 'Warnings', lastMessage: '3 copied, 1 removed, 1 error(s)' },
      { id: 'c3', name: 'Movies mirror', enabled: false, mode: 'Mirror', left: { path: 'M:\\Movies' }, right: { path: 'E:\\Movies' },
        schedule: { kind: 'Weekly', days: ['Saturday'], timeOfDay: '23:00', intervalValue: 60, intervalUnit: 'Minutes', catchUp: false, onStartup: false, whenAvailable: false, realTime: false, realTimeDelaySeconds: 15 },
        filters: { exclude: ['*.nfo'], include: [] }, useArchive: true, archiveDays: 14, compareContents: false, safetyDeletePercent: 50,
        scheduleText: 'Sat at 11:00 PM', nextRunLocal: null, lastRunLocal: null, lastStatus: null, lastMessage: null },
    ],
    history: [
      { id: 'h1', jobId: 'b2', jobName: 'Work folder', trigger: 'File change', startedUtc: iso(now - 18 * min), endedUtc: iso(now - 17.5 * min), status: 'Warnings', message: '3 copied, 1 removed, 1 error(s)', copied: 3, deleted: 1, conflicts: 0, errors: 1, bytes: 120000 },
      { id: 'h2', jobId: 'a1', jobName: 'Photos to NAS', trigger: 'Schedule', startedUtc: iso(now - 22 * 60 * min), endedUtc: iso(now - 21.6 * 60 * min), status: 'Success', message: '214 copied (3.2 GB), 0 removed', copied: 214, deleted: 0, conflicts: 0, errors: 0, bytes: 3.2e9 },
      { id: 'h3', jobId: 'a1', jobName: 'Photos to NAS', trigger: 'Became available', startedUtc: iso(now - 47 * 60 * min), endedUtc: iso(now - 47 * 60 * min), status: 'Failed', message: "The right folder isn't reachable: \\\\NAS\\Backup\\Pictures.", copied: 0, deleted: 0, conflicts: 0, errors: 1, bytes: 0 },
    ],
  };
  const plan = {
    copyCount: 4, deleteCount: 1, conflictCount: 1, copyBytes: 48234000, leftFiles: 1820, rightFiles: 1816, exceedsSafety: false, warnings: [], truncated: false,
    actions: [
      { kind: 'CreateDirRight', path: '2026/December', reason: 'New folder', size: 0 },
      { kind: 'CopyToRight', path: '2026/December/IMG_4410.jpg', reason: 'New file', size: 5200000 },
      { kind: 'CopyToRight', path: '2026/December/IMG_4411.jpg', reason: 'New file', size: 4900000 },
      { kind: 'CopyToLeft', path: 'Budget 2027.xlsx', reason: 'Changed on the right', size: 84000 },
      { kind: 'CopyToRight', path: 'Notes/plan.docx', reason: 'Changed on both sides — left is newer', size: 38050000, isConflict: true },
      { kind: 'DeleteRight', path: 'old/draft.txt', reason: 'Deleted on the left', size: 1200 },
    ],
  };
  return {
    call(cmd, args, dispatch) {
      const r = {
        init: () => state, analyze: () => plan, browse: () => 'C:\\Users\\you\\Documents',
        testPath: () => ({ ok: true, message: 'Reachable — 1,204 items at the top level' }),
        readLog: () => '22:40:01  Job started\n22:40:03  Copied → a.txt (New file)\n22:40:04  Finished: Success',
        saveJob: () => state.jobs, deleteJob: () => state.jobs, duplicateJob: () => state.jobs, moveJob: () => state.jobs,
        checkUpdates: () => ({ status: 'Newer', message: 'Version 1.1.0 is available.', version: '1.1.0', notes: 'Sample release notes\n\n- First change\n- Second change', pageUrl: '' }), openProject: () => true,
        saveSettings: () => state.settings, sync: () => true, cancel: () => true, syncAll: () => true, openPath: () => true,
      }[cmd];
      return new Promise(res => setTimeout(() => res(r ? r(args) : null), 120));
    },
  };
})();
