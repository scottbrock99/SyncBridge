'use strict';

const S = { jobs: [], settings: {}, history: [], runtimes: {}, page: 'jobs', version: '', description: '', dataFolder: '', update: null };
const $ = (sel, root = document) => root.querySelector(sel);
const $$ = (sel, root = document) => [...root.querySelectorAll(sel)];
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const DAYS = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];
const DEFAULT_EXCLUDES = ['Thumbs.db', 'desktop.ini', '.DS_Store', '~$*', '*.tmp', '$RECYCLE.BIN', 'System Volume Information', '#recycle', '@eaDir'];

// ---------- formatting ----------
function fmtBytes(b) {
  if (!b) return '0 B';
  const u = ['B', 'KB', 'MB', 'GB', 'TB']; let i = 0, v = b;
  while (v >= 1024 && i < u.length - 1) { v /= 1024; i++; }
  return i === 0 ? `${b} B` : `${v.toFixed(v < 10 ? 1 : 0)} ${u[i]}`;
}
function fmtWhen(isoStr) {
  if (!isoStr) return '';
  const d = new Date(isoStr), now = new Date();
  const diff = (d - now) / 60000, abs = Math.abs(diff);
  const time = d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });
  if (abs < 1) return 'just now';
  if (abs < 60) return diff < 0 ? `${Math.round(abs)} min ago` : `in ${Math.round(abs)} min`;
  const sameDay = d.toDateString() === now.toDateString();
  const tomorrow = new Date(now); tomorrow.setDate(now.getDate() + 1);
  const yesterday = new Date(now); yesterday.setDate(now.getDate() - 1);
  if (sameDay) return `today at ${time}`;
  if (d.toDateString() === tomorrow.toDateString()) return `tomorrow at ${time}`;
  if (d.toDateString() === yesterday.toDateString()) return `yesterday at ${time}`;
  return `${d.toLocaleDateString([], { weekday: 'short', month: 'short', day: 'numeric' })} at ${time}`;
}
const STATUS = {
  Success: ['badge-success', 'Synced'],
  NothingToDo: ['badge-success', 'Up to date'],
  Warnings: ['badge-warning', 'Finished with problems'],
  Failed: ['badge-error', 'Failed'],
  NeedsReview: ['badge-warning', 'Needs review'],
  Cancelled: ['badge-ghost', 'Stopped'],
  Skipped: ['badge-ghost', 'Skipped'],
};
function statusBadge(status) {
  const [cls, text] = STATUS[status] || ['badge-ghost', 'Not run yet'];
  return `<span class="badge badge-sm badge-soft ${cls}">${text}</span>`;
}
const MODE = {
  Backup: { cls: '', icon: 'arrow-right', name: 'Backup' },
  Mirror: { cls: 'mirror', icon: 'mirror', name: 'Mirror' },
  TwoWay: { cls: 'twoway', icon: 'swap', name: 'Two-way' },
};
const pathIcon = p => (p || '').startsWith('\\\\') ? 'server' : /^[A-Za-z]:\\?$/.test(p || '') || /^[D-Zd-z]:/.test(p || '') ? 'drive' : 'folder';

function toast(text, kind = 'info') {
  const el = document.createElement('div');
  el.className = `alert alert-${kind} alert-soft shadow-sm text-sm max-w-sm`;
  el.innerHTML = `<span>${esc(text)}</span>`;
  $('#toasts').appendChild(el);
  setTimeout(() => el.remove(), kind === 'error' ? 7000 : 3500);
}

async function call(cmd, args) {
  try { return await Bridge.call(cmd, args); }
  catch (e) { toast(e.message, 'error'); throw e; }
}

function confirmBox(title, text, yes) {
  return new Promise(resolve => {
    const d = $('#dlg-confirm');
    $('#confirm-title').textContent = title; $('#confirm-text').textContent = text; $('#confirm-yes').textContent = yes;
    const done = v => { d.close(); resolve(v); };
    $('#confirm-yes').onclick = () => done(true);
    $('#confirm-no').onclick = () => done(false);
    d.oncancel = () => resolve(false);
    d.showModal();
  });
}

// ---------- navigation ----------
function showPage(p) {
  S.page = p;
  $$('.page').forEach(el => el.classList.toggle('hidden', el.id !== 'page-' + p));
  $$('#nav .nav-item').forEach(b => b.classList.toggle('active', b.dataset.page === p));
  if (p === 'history') renderHistory();
  if (p === 'settings') renderSettings();
}

// ---------- jobs page ----------
function renderJobs() {
  $('#nav-jobcount').textContent = S.jobs.length || '';
  const list = $('#job-list');
  if (!S.jobs.length) {
    list.innerHTML = `
      <div class="px-8 py-14 flex flex-col items-start gap-3 max-w-xl">
        <h2 class="font-display text-lg font-semibold">Set up your first job</h2>
        <p class="text-base-content/70">A job keeps two folders in step — say, your Pictures folder and a folder on your NAS. Either side can be a folder on this PC, a mapped drive, or a shared folder on another computer.</p>
        <button class="btn btn-primary btn-sm mt-1" onclick="openEditor()">${icon('plus')}New job</button>
      </div>`;
    return;
  }
  list.innerHTML = S.jobs.map((j, i) => {
    const m = MODE[j.mode] || MODE.Backup;
    const next = j.enabled && j.nextRunLocal ? (new Date(j.nextRunLocal) <= new Date() ? 'Due now' : 'Next ' + fmtWhen(j.nextRunLocal)) : '';
    return `
    <div class="job-row ${j.enabled ? '' : 'disabled'}" data-id="${j.id}">
      <div class="min-w-0 flex flex-col gap-2.5">
        <div class="flex items-center gap-2 min-w-0">
          <button class="font-semibold text-[15px] truncate hover:underline text-left" data-act="edit">${esc(j.name)}</button>
          ${j.enabled ? statusBadge(j.lastStatus) : '<span class="badge badge-sm badge-ghost">Off</span>'}
        </div>
        <div class="bridge">
          <div class="bridge-end flex items-center gap-2" title="${esc(j.left.path)}">${icon(pathIcon(j.left.path), 15)}<span class="truncate">${esc(j.left.path)}</span></div>
          <div class="bridge-link ${m.cls}" title="${m.name}"><span class="rail"></span><span class="glyph">${icon(m.icon, 16)}</span><span class="rail"></span></div>
          <div class="bridge-end flex items-center gap-2" title="${esc(j.right.path)}">${icon(pathIcon(j.right.path), 15)}<span class="truncate">${esc(j.right.path)}</span></div>
        </div>
        <div class="flex flex-wrap items-center gap-x-5 gap-y-1 text-[12.5px] text-base-content/65">
          <span class="inline-flex items-center gap-1.5">${icon('clock', 14)}${esc(j.scheduleText || 'Manual')}</span>
          ${next ? `<span>${next}</span>` : ''}
          ${j.lastRunLocal ? `<span title="${esc(j.lastMessage)}">Last run ${fmtWhen(j.lastRunLocal)}${j.lastMessage ? ': ' + esc(j.lastMessage) : ''}</span>` : ''}
        </div>
        <div id="rt-${j.id}"></div>
      </div>
      <div class="flex items-start justify-end gap-1 w-[232px]" id="act-${j.id}"></div>
    </div>`;
  }).join('');
  S.jobs.forEach(j => renderRuntime(j.id));
}

function renderRuntime(id) {
  const rt = S.runtimes[id] || { activity: 'Idle' };
  const box = $('#rt-' + id), act = $('#act-' + id);
  if (!box || !act) return;
  const busy = rt.activity !== 'Idle';
  const idx = S.jobs.findIndex(j => j.id === id), job = S.jobs[idx];

  if (busy) {
    const pct = rt.bytesTotal > 0 ? Math.round(rt.bytesDone * 100 / rt.bytesTotal) : rt.total > 0 ? Math.round(rt.done * 100 / rt.total) : null;
    box.innerHTML = `
      <div class="flex flex-col gap-1.5 pt-1">
        ${pct === null ? '<progress class="progress progress-primary h-1.5"></progress>' : `<progress class="progress progress-primary h-1.5" value="${pct}" max="100"></progress>`}
        <div class="flex gap-3 text-xs text-base-content/65 min-w-0">
          <span class="shrink-0 font-medium text-base-content/80">${rt.activity === 'Analyzing' ? 'Comparing folders…' : rt.total ? `Syncing ${rt.done.toLocaleString()} of ${rt.total.toLocaleString()}` : 'Scanning…'}</span>
          ${rt.bytesTotal ? `<span class="shrink-0">${fmtBytes(rt.bytesDone)} of ${fmtBytes(rt.bytesTotal)}</span>` : ''}
          ${rt.current ? `<span class="truncate font-mono">${esc(rt.current)}</span>` : ''}
        </div>
      </div>`;
    act.innerHTML = `<button class="btn btn-sm" data-act="cancel">${icon('stop', 15)}Stop</button>`;
  } else {
    box.innerHTML = '';
    act.innerHTML = `
      <button class="btn btn-sm btn-ghost" data-act="analyze" title="See what would change, without changing anything">${icon('search', 16)}Analyze</button>
      <button class="btn btn-sm btn-primary btn-soft" data-act="sync">${icon('play', 15)}Sync</button>
      <div class="dropdown dropdown-end">
        <button tabindex="0" class="btn btn-sm btn-ghost btn-square" aria-label="More actions">${icon('more')}</button>
        <ul tabindex="0" class="dropdown-content menu bg-base-100 rounded-box border border-base-300 shadow-lg z-20 w-56 p-1.5 mt-1">
          <li><button data-act="edit">${icon('edit', 16)}Edit</button></li>
          <li><button data-act="duplicate">${icon('copy', 16)}Duplicate</button></li>
          <li><button data-act="toggle">${icon(job?.enabled ? 'x' : 'check', 16)}${job?.enabled ? 'Turn off' : 'Turn on'}</button></li>
          <li><button data-act="open-left">${icon('folder', 16)}Open left folder</button></li>
          <li><button data-act="open-right">${icon('folder', 16)}Open right folder</button></li>
          ${idx > 0 ? `<li><button data-act="up">${icon('up', 16)}Move up</button></li>` : ''}
          ${idx < S.jobs.length - 1 ? `<li><button data-act="down">${icon('down', 16)}Move down</button></li>` : ''}
          <li><button data-act="delete" class="text-error">${icon('trash', 16)}Delete job</button></li>
        </ul>
      </div>`;
  }
}

async function onJobAction(id, act) {
  const job = S.jobs.find(j => j.id === id);
  if (!job) return;
  document.activeElement?.blur();
  switch (act) {
    case 'edit': openEditor(job); break;
    case 'analyze': analyze(job); break;
    case 'sync': call('sync', { id, force: false }); break;
    case 'cancel': call('cancel', { id }); break;
    case 'duplicate': setJobs(await call('duplicateJob', { id })); break;
    case 'up': setJobs(await call('moveJob', { id, delta: -1 })); break;
    case 'down': setJobs(await call('moveJob', { id, delta: 1 })); break;
    case 'open-left': call('openPath', { path: job.left.path }); break;
    case 'open-right': call('openPath', { path: job.right.path }); break;
    case 'toggle': setJobs(await call('saveJob', { job: { ...job, enabled: !job.enabled } })); break;
    case 'delete':
      if (await confirmBox(`Delete "${job.name}"?`, 'This removes the job and its history from SyncBridge. Your files in both folders are not touched.', 'Delete job'))
        setJobs(await call('deleteJob', { id }));
      break;
  }
}

function setJobs(jobs) { if (Array.isArray(jobs)) { S.jobs = jobs; renderJobs(); renderHistoryFilter(); } }

// ---------- analyze / preview ----------
let planJob = null, planData = null, planFilter = 'all';

async function analyze(job) {
  planJob = job; planData = null; planFilter = 'all';
  $('#plan-title').textContent = `Analyze: ${job.name}`;
  $('#plan-sub').textContent = `${job.left.path}  ${job.mode === 'TwoWay' ? '⇄' : '→'}  ${job.right.path}`;
  $('#plan-body').innerHTML = `<div class="p-10 flex items-center gap-3 text-base-content/70"><span class="loading loading-spinner loading-sm"></span>Comparing both folders…</div>`;
  $('#plan-note').textContent = '';
  $('#btn-plan-sync').classList.add('hidden');
  $('#dlg-plan').showModal();
  try {
    planData = await Bridge.call('analyze', { id: job.id });
    renderPlan();
  } catch (e) {
    $('#plan-body').innerHTML = `<div class="p-8"><div class="alert alert-error alert-soft">${icon('alert')}<span>${esc(e.message)}</span></div></div>`;
  }
}

const ACT = {
  CopyToRight: { cls: 'act-copy', icon: 'arrow-right', label: 'Copy to right' },
  CopyToLeft: { cls: 'act-copy', icon: 'arrow-left', label: 'Copy to left' },
  DeleteRight: { cls: 'act-delete', icon: 'trash', label: 'Remove from right' },
  DeleteLeft: { cls: 'act-delete', icon: 'trash', label: 'Remove from left' },
  CreateDirRight: { cls: 'act-folder', icon: 'folder-plus', label: 'New folder on right' },
  CreateDirLeft: { cls: 'act-folder', icon: 'folder-plus', label: 'New folder on left' },
  DeleteDirRight: { cls: 'act-delete', icon: 'folder-x', label: 'Remove folder on right' },
  DeleteDirLeft: { cls: 'act-delete', icon: 'folder-x', label: 'Remove folder on left' },
  Skip: { cls: 'act-skip', icon: 'alert', label: 'Skipped' },
};

function renderPlan() {
  const p = planData, job = planJob;
  const work = p.actions.filter(a => a.kind !== 'Skip').length;
  const sync = $('#btn-plan-sync');
  sync.classList.toggle('hidden', work === 0);
  sync.classList.toggle('btn-warning', p.exceedsSafety);
  sync.classList.toggle('btn-primary', !p.exceedsSafety);
  sync.innerHTML = icon('play', 15) + (p.exceedsSafety ? 'Sync anyway' : 'Sync now');
  const archiveNote = job.useArchive ? 'Replaced and removed files will be kept in the archive folder.' : 'Replaced and removed files will be deleted for good.';
  $('#plan-note').textContent = work ? archiveNote : '';

  if (!p.actions.length) {
    $('#plan-body').innerHTML = `
      <div class="p-10 flex items-start gap-4">
        <span class="text-success mt-0.5">${icon('check', 22)}</span>
        <div><div class="font-medium">Both sides already match</div>
        <div class="text-sm text-base-content/65 mt-1">${p.leftFiles.toLocaleString()} files on the left, ${p.rightFiles.toLocaleString()} on the right. Nothing to do.</div>
        ${warningsHtml(p)}</div>
      </div>`;
    return;
  }

  const counts = {
    all: p.actions.length,
    copy: p.actions.filter(a => a.kind.startsWith('Copy')).length,
    delete: p.actions.filter(a => a.kind.startsWith('Delete')).length,
    conflict: p.actions.filter(a => a.isConflict).length,
  };
  const shown = p.actions.filter(a =>
    planFilter === 'all' ? true :
    planFilter === 'copy' ? a.kind.startsWith('Copy') :
    planFilter === 'delete' ? a.kind.startsWith('Delete') : a.isConflict);
  const tab = (k, label) => counts[k] || k === 'all'
    ? `<button class="tab ${planFilter === k ? 'tab-active' : ''}" data-pf="${k}">${label} <span class="ml-1.5 text-base-content/50">${counts[k].toLocaleString()}</span></button>` : '';

  $('#plan-body').innerHTML = `
    <div class="px-6 pt-4 flex flex-col gap-3">
      <div class="flex flex-wrap gap-x-8 gap-y-2">
        <div><div class="text-2xl font-display font-semibold">${p.copyCount.toLocaleString()}</div><div class="text-xs text-base-content/60">files to copy, ${fmtBytes(p.copyBytes)}</div></div>
        <div><div class="text-2xl font-display font-semibold ${p.deleteCount ? 'text-error' : ''}">${p.deleteCount.toLocaleString()}</div><div class="text-xs text-base-content/60">files to remove</div></div>
        <div><div class="text-2xl font-display font-semibold ${p.conflictCount ? 'text-warning' : ''}">${p.conflictCount.toLocaleString()}</div><div class="text-xs text-base-content/60">conflicts (newer file wins)</div></div>
      </div>
      ${p.exceedsSafety ? `<div class="alert alert-warning alert-soft text-sm">${icon('shield')}<span>${esc(p.safetyMessage)} Check the list below before you sync.</span></div>` : ''}
      ${warningsHtml(p)}
      <div role="tablist" class="tabs tabs-border -mb-px">${tab('all', 'All')}${tab('copy', 'Copies')}${tab('delete', 'Removals')}${tab('conflict', 'Conflicts')}</div>
    </div>
    <table class="table table-sm table-pin-rows">
      <thead><tr><th class="w-52 pl-6">Action</th><th>File</th><th>Why</th><th class="text-right pr-6">Size</th></tr></thead>
      <tbody>${shown.map(a => {
        const x = ACT[a.kind] || ACT.Skip;
        return `<tr class="hover:bg-base-200/60">
          <td class="pl-6"><span class="inline-flex items-center gap-2 ${x.cls}">${icon(x.icon, 15)}<span class="text-base-content/85">${x.label}</span></span></td>
          <td class="font-mono text-[12.5px] selectable break-all">${esc(a.path)}</td>
          <td class="text-xs ${a.isConflict ? 'text-warning' : 'text-base-content/65'}">${esc(a.reason)}</td>
          <td class="text-right pr-6 tabular-nums text-xs">${a.size ? fmtBytes(a.size) : ''}</td></tr>`;
      }).join('')}</tbody>
    </table>
    ${p.truncated ? `<div class="px-6 py-3 text-xs text-base-content/60">Showing the first ${p.actions.length.toLocaleString()} items. All of them will be synced.</div>` : ''}`;
}

function warningsHtml(p) {
  if (!p.warnings?.length) return '';
  return `<details class="collapse collapse-arrow bg-warning/10 border border-warning/30 text-sm mt-2">
    <summary class="collapse-title py-2 min-h-0 font-medium">${p.warnings.length} warning${p.warnings.length > 1 ? 's' : ''} while scanning</summary>
    <div class="collapse-content"><ul class="list-disc pl-5 space-y-1">${p.warnings.slice(0, 50).map(w => `<li>${esc(w)}</li>`).join('')}</ul></div></details>`;
}

// ---------- job editor ----------
let editing = null;

function sideHtml(side) {
  return `
    <div class="flex items-baseline justify-between mb-1.5">
      <label class="text-sm font-medium" for="f-${side}-path" id="lbl-${side}"></label>
      <span class="text-xs text-base-content/55">A folder, a drive like <span class="font-mono">Z:\\</span>, or a share like <span class="font-mono">\\\\NAS\\Photos</span></span>
    </div>
    <div class="join w-full">
      <input id="f-${side}-path" class="input join-item flex-1 font-mono text-[13px]" spellcheck="false" autocomplete="off">
      <button type="button" class="btn join-item" data-browse="${side}">${icon('folder', 16)}Browse</button>
      <button type="button" class="btn join-item" data-test="${side}">${icon('plug', 16)}Test</button>
    </div>
    <div id="f-${side}-test" class="text-xs mt-1.5 min-h-4"></div>
    <div id="f-${side}-login" class="hidden mt-1 rounded-box bg-base-200/70 p-3">
      <div class="text-xs text-base-content/70 mb-2">If this share asks for a user name and password, enter them here. Leave blank to use your Windows sign-in.</div>
      <div class="grid grid-cols-2 gap-2">
        <input id="f-${side}-user" class="input input-sm" placeholder="User name (e.g. NAS\\you)" autocomplete="off" spellcheck="false">
        <input id="f-${side}-pass" type="password" class="input input-sm" autocomplete="new-password">
      </div>
    </div>`;
}

function updateSideLabels() {
  const mode = $('input[name=mode]:checked')?.value || 'Backup';
  const two = mode === 'TwoWay';
  $('#lbl-left').textContent = two ? 'Left folder' : 'Copy from';
  $('#lbl-right').textContent = two ? 'Right folder' : 'Copy to';
}

function updateLoginVisibility(side) {
  const p = $(`#f-${side}-path`).value.trim();
  $(`#f-${side}-login`).classList.toggle('hidden', !(p.startsWith('\\\\') || p.startsWith('//')));
}

function openEditor(job) {
  const isNew = !job;
  editing = job ? structuredClone(job) : {
    id: null, name: '', enabled: true, mode: 'Backup', left: { path: '' }, right: { path: '' },
    filters: { exclude: [...DEFAULT_EXCLUDES], include: [] },
    schedule: { kind: 'Manual', intervalValue: 60, intervalUnit: 'Minutes', timeOfDay: '02:00', days: DAYS.slice(0, 5), catchUp: true, onStartup: false, whenAvailable: false, realTime: false, realTimeDelaySeconds: 15 },
    useArchive: true, archiveDays: 30, compareContents: false, safetyDeletePercent: 50,
  };
  const j = editing;
  $('#f-name').value = j.name;
  $('#f-enabled').checked = j.enabled;
  for (const side of ['left', 'right']) {
    $(`#f-${side}-path`).value = j[side].path || '';
    $(`#f-${side}-user`).value = j[side].userName || '';
    const pass = $(`#f-${side}-pass`);
    pass.value = '';
    pass.placeholder = j[side === 'left' ? 'hasLeftPassword' : 'hasRightPassword'] ? 'Saved (type to change)' : 'Password';
    $(`#f-${side}-test`).textContent = '';
    updateLoginVisibility(side);
  }
  $$('input[name=mode]').forEach(r => r.checked = r.value === j.mode);
  updateSideLabels();

  const s = j.schedule;
  setSchedKind(s.kind);
  $('#f-interval').value = s.intervalValue;
  $('#f-interval-unit').value = s.intervalUnit;
  $('#f-time').value = s.timeOfDay;
  $$('#f-days button').forEach(b => setDay(b, s.days.includes(b.dataset.day)));
  $('#f-catchup').checked = s.catchUp;
  $('#f-startup').checked = s.onStartup;
  $('#f-available').checked = s.whenAvailable;
  $('#f-realtime').checked = s.realTime;
  $('#f-rt-delay').value = s.realTimeDelaySeconds;

  $('#f-exclude').value = j.filters.exclude.join('\n');
  $('#f-include').value = j.filters.include.join('\n');
  $('#f-archive').checked = j.useArchive;
  $('#f-archive-days').value = j.archiveDays;
  $('#f-compare').checked = j.compareContents;
  $('#f-safety').value = j.safetyDeletePercent;

  $('#job-form-error').textContent = '';
  $('#btn-job-save').textContent = isNew ? 'Create job' : 'Save job';
  showTab('folders');
  updateSchedSummary();
  $('#dlg-job').showModal();
  if (isNew) $('#f-name').focus();
}

function showTab(t) {
  $$('#job-tabs .tab').forEach(b => b.classList.toggle('tab-active', b.dataset.tab === t));
  $$('#job-form [data-panel]').forEach(p => p.classList.toggle('hidden', p.dataset.panel !== t));
}

let schedKind = 'Manual';
function setSchedKind(k) {
  schedKind = k;
  $$('#sched-kind button').forEach(b => b.classList.toggle('btn-primary', b.dataset.kind === k));
  $('#sched-interval').classList.toggle('hidden', k !== 'Interval');
  $('#sched-days').classList.toggle('hidden', k !== 'Weekly');
  $('#sched-time').classList.toggle('hidden', k !== 'Daily' && k !== 'Weekly');
  $('#sched-catchup').classList.toggle('hidden', k !== 'Daily' && k !== 'Weekly');
  updateSchedSummary();
}
function setDay(b, on) { b.classList.toggle('btn-primary', on); b.dataset.on = on ? '1' : ''; }

function readSchedule() {
  return {
    kind: schedKind,
    intervalValue: Math.max(1, parseInt($('#f-interval').value) || 60),
    intervalUnit: $('#f-interval-unit').value,
    timeOfDay: $('#f-time').value || '02:00',
    days: $$('#f-days button').filter(b => b.dataset.on).map(b => b.dataset.day),
    catchUp: $('#f-catchup').checked,
    onStartup: $('#f-startup').checked,
    whenAvailable: $('#f-available').checked,
    realTime: $('#f-realtime').checked,
    realTimeDelaySeconds: Math.max(3, parseInt($('#f-rt-delay').value) || 15),
  };
}

function describeSchedule(s) {
  const t = s.timeOfDay ? new Date(`2000-01-01T${s.timeOfDay}`).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' }) : '';
  const parts = [];
  if (s.kind === 'Interval') parts.push(`every ${s.intervalValue} ${s.intervalUnit === 'Hours' ? 'hour' : 'minute'}${s.intervalValue == 1 ? '' : 's'}`);
  if (s.kind === 'Daily') parts.push(`every day at ${t}`);
  if (s.kind === 'Weekly') parts.push(s.days.length ? `on ${s.days.map(d => d.slice(0, 3)).join(', ')} at ${t}` : 'weekly (pick at least one day)');
  if (s.onStartup) parts.push('when SyncBridge starts');
  if (s.whenAvailable) parts.push('when both folders become reachable');
  if (s.realTime) parts.push(`${s.realTimeDelaySeconds} seconds after files change`);
  return parts;
}

function updateSchedSummary() {
  const parts = describeSchedule(readSchedule());
  $('#sched-summary').innerHTML = parts.length
    ? `${icon('clock', 16)}<span>This job will run ${esc(parts.length > 1 ? parts.slice(0, -1).join(', ') + ' and ' + parts.at(-1) : parts[0])}.</span>`
    : `${icon('clock', 16)}<span>This job only runs when you click Sync.</span>`;
}

function lines(text) { return text.split(/\r?\n/).map(s => s.trim()).filter(Boolean); }

async function saveEditor(e) {
  e.preventDefault();
  const err = $('#job-form-error');
  const name = $('#f-name').value.trim();
  const left = $('#f-left-path').value.trim(), right = $('#f-right-path').value.trim();
  if (!name) { err.textContent = 'Give the job a name.'; showTab('folders'); $('#f-name').focus(); return; }
  if (!left || !right) { err.textContent = 'Choose both folders.'; showTab('folders'); return; }
  const sched = readSchedule();
  if (sched.kind === 'Weekly' && !sched.days.length) { err.textContent = 'Pick at least one day for the weekly schedule.'; showTab('schedule'); return; }

  const j = editing;
  const job = {
    ...j, name, enabled: $('#f-enabled').checked,
    mode: $('input[name=mode]:checked').value,
    left: { path: left, userName: $('#f-left-user').value.trim() || null },
    right: { path: right, userName: $('#f-right-user').value.trim() || null },
    schedule: sched,
    filters: { exclude: lines($('#f-exclude').value), include: lines($('#f-include').value) },
    useArchive: $('#f-archive').checked,
    archiveDays: Math.max(1, parseInt($('#f-archive-days').value) || 30),
    compareContents: $('#f-compare').checked,
    safetyDeletePercent: Math.min(100, Math.max(1, parseInt($('#f-safety').value) || 50)),
  };
  const lp = $('#f-left-pass').value, rp = $('#f-right-pass').value;
  try {
    const jobs = await Bridge.call('saveJob', { job, leftPassword: lp || null, rightPassword: rp || null });
    $('#dlg-job').close();
    setJobs(jobs);
    toast(j.id ? 'Job saved' : 'Job created', 'success');
  } catch (ex) { err.textContent = ex.message; }
}

async function testSide(side) {
  const out = $(`#f-${side}-test`);
  const path = $(`#f-${side}-path`).value.trim();
  if (!path) { out.innerHTML = '<span class="text-error">Enter a folder first.</span>'; return; }
  out.innerHTML = '<span class="loading loading-spinner loading-xs"></span> Checking…';
  try {
    const r = await Bridge.call('testPath', {
      path, userName: $(`#f-${side}-user`).value.trim() || null,
      password: $(`#f-${side}-pass`).value || null, jobId: editing?.id, side,
    });
    out.innerHTML = `<span class="${r.ok ? 'text-success' : 'text-error'} inline-flex items-center gap-1">${icon(r.ok ? 'check' : 'alert', 14)}${esc(r.message)}</span>`;
  } catch (ex) { out.innerHTML = `<span class="text-error">${esc(ex.message)}</span>`; }
}

// ---------- history ----------
function renderHistoryFilter() {
  const sel = $('#history-filter'), cur = sel.value;
  sel.innerHTML = `<option value="">All jobs</option>` + S.jobs.map(j => `<option value="${j.id}">${esc(j.name)}</option>`).join('');
  sel.value = S.jobs.some(j => j.id === cur) ? cur : '';
}

function renderHistory() {
  const f = $('#history-filter').value;
  const rows = S.history.filter(h => !f || h.jobId === f);
  $('#history-body').innerHTML = rows.length ? rows.map(h => `
    <tr class="hover:bg-base-200/60">
      <td class="whitespace-nowrap">${fmtWhen(h.startedUtc)}</td>
      <td class="font-medium">${esc(h.jobName)}</td>
      <td class="text-base-content/65">${esc(h.trigger)}</td>
      <td><div class="flex flex-col gap-0.5">${statusBadge(h.status)}<span class="text-xs text-base-content/65">${esc(h.message)}</span></div></td>
      <td class="text-right tabular-nums">${h.copied.toLocaleString()}</td>
      <td class="text-right tabular-nums">${h.deleted.toLocaleString()}</td>
      <td class="text-right">${h.logFile ? `<button class="btn btn-xs btn-ghost" data-log="${h.id}">${icon('log', 14)}Log</button>` : ''}</td>
    </tr>`).join('')
    : `<tr><td colspan="7" class="py-10 text-center text-base-content/60">No runs yet. Results show up here after a job syncs.</td></tr>`;
}

async function showLog(runId) {
  const h = S.history.find(x => x.id === runId);
  $('#log-title').textContent = `${h?.jobName ?? 'Run'} — ${fmtWhen(h?.startedUtc)}`;
  $('#log-text').textContent = 'Loading…';
  $('#dlg-log').showModal();
  try { $('#log-text').textContent = await Bridge.call('readLog', { runId }); }
  catch (e) { $('#log-text').textContent = e.message; }
}

// ---------- settings ----------
function applyTheme(t) { document.documentElement.dataset.theme = t === 'dark' ? 'syncbridge-dark' : 'syncbridge'; }

function renderSettings() {
  $$('[data-setting]').forEach(el => el.checked = !!S.settings[el.dataset.setting]);
  $$('[data-theme-btn]').forEach(b => b.classList.toggle('btn-active', (S.settings.theme || 'light') === b.dataset.themeBtn));
  $('#about').textContent = `SyncBridge ${S.version}`;
}

function renderSchedulesToggle() {
  const paused = !!S.settings.schedulesPaused;
  $('#schedules-toggle').checked = !paused;
  $('#schedules-note').textContent = paused ? 'Paused. Jobs only run when you click Sync.' : 'Schedules and watchers are on.';
}

async function saveSettings(patch) {
  S.settings = { ...S.settings, ...patch };
  applyTheme(S.settings.theme); renderSettings(); renderSchedulesToggle();
  S.settings = await call('saveSettings', { settings: S.settings }) || S.settings;
}

// ---------- about & updates ----------
function openAbout(check) {
  $('#about-version').textContent = `Version ${S.version}`;
  $('#about-description').textContent = S.description;
  renderUpdate();
  const d = $('#dlg-about');
  if (!d.open) d.showModal();
  if (check) checkUpdates();
}

// The notes come from GitHub, so they only ever go in as text.
function renderUpdate(checking = false) {
  const u = S.update, newer = u?.status === 'Newer' && !checking;
  $('#update-status').textContent = checking ? 'Checking…' : u ? u.message : "See if there's a newer version.";
  $('#update-status').classList.toggle('font-medium', newer);
  $('#btn-update-check').disabled = checking;
  $('#btn-update-check').classList.toggle('hidden', newer);
  $('#btn-update-get').classList.toggle('hidden', !newer);
  $('#update-notes-box').classList.toggle('hidden', !(newer && u.notes));
  $('#update-notes').textContent = newer ? u.notes : '';
}

async function checkUpdates() {
  renderUpdate(true);
  try { S.update = await Bridge.call('checkUpdates'); }
  catch (e) { S.update = { status: 'Failed', message: e.message }; }
  renderUpdate();
}

async function showLicenses() {
  $('#log-title').textContent = 'License texts';
  $('#log-text').textContent = 'Loading…';
  $('#dlg-log').showModal();
  try { $('#log-text').textContent = `SyncBridge\n\n${await (await fetch('LICENSE.txt')).text()}\n\n${await (await fetch('third-party-notices.txt')).text()}`; }
  catch { $('#log-text').textContent = "Couldn't open the license texts. They're in LICENSE.txt and third-party-notices.txt in the SyncBridge program folder, under wwwroot."; }
}

// ---------- wiring ----------
function wire() {
  hydrateIcons();
  $('#side-left').innerHTML = sideHtml('left');
  $('#side-right').innerHTML = sideHtml('right');
  $('#f-days').innerHTML = DAYS.map(d => `<button type="button" class="btn btn-sm btn-square w-12" data-day="${d}">${d.slice(0, 3)}</button>`).join('');

  $$('#nav .nav-item').forEach(b => b.onclick = () => showPage(b.dataset.page));
  $('#btn-new-job').onclick = () => openEditor();
  $('#btn-sync-all').onclick = () => call('syncAll').then(() => toast('Started all jobs that are turned on'));
  $('#job-list').addEventListener('click', e => {
    const btn = e.target.closest('[data-act]');
    const row = e.target.closest('[data-id]');
    if (btn && row) onJobAction(row.dataset.id, btn.dataset.act);
  });

  $('#job-form').addEventListener('submit', saveEditor);
  $('#btn-job-cancel').onclick = () => $('#dlg-job').close();
  $$('#job-tabs .tab').forEach(b => b.onclick = () => showTab(b.dataset.tab));
  $$('input[name=mode]').forEach(r => r.onchange = updateSideLabels);
  $$('#sched-kind button').forEach(b => b.onclick = () => setSchedKind(b.dataset.kind));
  $('#f-days').addEventListener('click', e => { const b = e.target.closest('[data-day]'); if (b) { setDay(b, !b.dataset.on); updateSchedSummary(); } });
  $('[data-panel=schedule]').addEventListener('input', updateSchedSummary);
  $('[data-panel=schedule]').addEventListener('change', updateSchedSummary);
  $('#btn-default-excludes').onclick = () => $('#f-exclude').value = DEFAULT_EXCLUDES.join('\n');
  for (const side of ['left', 'right']) {
    $(`#f-${side}-path`).addEventListener('input', () => { updateLoginVisibility(side); $(`#f-${side}-test`).textContent = ''; });
  }
  $('#dlg-job').addEventListener('click', async e => {
    const b = e.target.closest('[data-browse]');
    if (b) {
      const side = b.dataset.browse, input = $(`#f-${side}-path`);
      const p = await call('browse', { initial: input.value });
      if (p) { input.value = p; updateLoginVisibility(side); if (!$('#f-name').value.trim() && side === 'left') $('#f-name').value = p.split(/[\\/]/).filter(Boolean).pop() || ''; }
    }
    const t = e.target.closest('[data-test]');
    if (t) testSide(t.dataset.test);
  });

  $('#btn-plan-close').onclick = () => $('#dlg-plan').close();
  $('#btn-plan-sync').onclick = () => { call('sync', { id: planJob.id, force: !!planData?.exceedsSafety }); $('#dlg-plan').close(); };
  $('#plan-body').addEventListener('click', e => { const t = e.target.closest('[data-pf]'); if (t) { planFilter = t.dataset.pf; renderPlan(); } });

  $('#history-filter').onchange = renderHistory;
  $('#history-body').addEventListener('click', e => { const b = e.target.closest('[data-log]'); if (b) showLog(b.dataset.log); });

  $$('[data-setting]').forEach(el => el.onchange = () => saveSettings({ [el.dataset.setting]: el.checked }));
  $$('[data-theme-btn]').forEach(b => b.onclick = () => saveSettings({ theme: b.dataset.themeBtn }));
  $('#schedules-toggle').onchange = e => saveSettings({ schedulesPaused: !e.target.checked });
  $('#btn-about').onclick = $('#btn-settings-about').onclick = () => openAbout(false);
  $('#btn-settings-updates').onclick = () => openAbout(true);
  $('#btn-update-check').onclick = checkUpdates;
  $('#btn-update-get').onclick = () => call('openProject', { url: S.update?.pageUrl });
  $('#btn-project').onclick = () => call('openProject');
  $('#btn-licenses').onclick = showLicenses;
  $('#btn-open-data').onclick = () => call('openPath', { path: S.dataFolder });

  // Events pushed from the app
  Bridge.on('runtime', rt => { S.runtimes[rt.jobId] = rt; renderRuntime(rt.jobId); });
  Bridge.on('jobs', jobs => setJobs(jobs));
  Bridge.on('history', h => { S.history = h; if (S.page === 'history') renderHistory(); });
  Bridge.on('settings', s => { S.settings = s; applyTheme(s.theme); renderSchedulesToggle(); if (S.page === 'settings') renderSettings(); });
  Bridge.on('runFinished', r => {
    if (r.status === 'Failed') toast(`${r.jobName}: ${r.message}`, 'error');
    else if (r.status === 'NeedsReview') toast(`${r.jobName} needs review: ${r.message}`, 'warning');
    else if (r.trigger === 'Manual') toast(`${r.jobName}: ${r.message}`, r.status === 'Warnings' ? 'warning' : 'success');
  });
  Bridge.on('about', a => openAbout(a.check));
  Bridge.on('update', u => { S.update = u; if ($('#dlg-about').open) renderUpdate(); });
  Bridge.on('navigate', p => showPage(p));

  // Refresh "in 5 min" style times.
  setInterval(() => { if (S.page === 'jobs' && !document.querySelector('.dropdown:focus-within')) renderJobs(); }, 60000);
}

async function start() {
  wire();
  const init = await call('init');
  Object.assign(S, { jobs: init.jobs, settings: init.settings, history: init.history, version: init.version, description: init.description, dataFolder: init.dataFolder, update: init.update || null });
  (init.runtimes || []).forEach(rt => S.runtimes[rt.jobId] = rt);
  applyTheme(S.settings.theme);
  renderJobs(); renderHistoryFilter(); renderSchedulesToggle();
  showPage('jobs');
  if (init.about) openAbout(init.about.check);
}

document.addEventListener('DOMContentLoaded', start);
