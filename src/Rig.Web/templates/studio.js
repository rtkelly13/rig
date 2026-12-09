/**
 * Rig Control Plane // legacy operations view (estate grid, status, database backup)
 * Built on @rtkelly13/design-system Midnight Brutalist Tokens
 */

(function () {
  'use strict';


  // Application State
  const state = {
    activeTab: 'estate',
    estateProjects: [],
  };

  // DOM Elements
  const dom = {
    // Top Tabs
    envBadge: document.getElementById('env-badge'),
    tabBtnEstate: document.getElementById('tab-btn-estate'),
    viewEstate: document.getElementById('view-estate'),
    studioStatus: document.getElementById('studio-status'),

    // Estate View
    estateGrid: document.getElementById('estate-grid'),
    estateFilterBar: document.getElementById('estate-filter-bar'),
    estateRepoCount: document.getElementById('estate-repo-count'),
    btnRefreshEstate: document.getElementById('btn-refresh-estate'),
    btnBackupDb: document.getElementById('btn-backup-db'),
  };

  // -------------------------------------------------------------------------
  // Helpers
  // -------------------------------------------------------------------------
  function setStatus(msg, isError = false) {
    if (!dom.studioStatus) return;
    dom.studioStatus.textContent = msg;
    dom.studioStatus.style.color = isError
      ? 'var(--ds-intent-danger, #f955a4)'
      : 'var(--ds-intent-success, #39ff14)';
    setTimeout(() => {
      if (dom.studioStatus.textContent === msg) {
        dom.studioStatus.textContent = '';
      }
    }, 4000);
  }

  // -------------------------------------------------------------------------
  // Navigation Tab Switching
  // -------------------------------------------------------------------------
  function switchTab(tab) {
    const path = '/' + (tab === 'estate' ? 'estate/operations' : tab);
    if (location.pathname !== path) { history.pushState(null, '', path); window.dispatchEvent(new PopStateEvent('popstate')); }
    state.activeTab = tab;
    dom.tabBtnEstate?.classList.add('ds-btn-active');
    dom.viewEstate?.classList.add('active');
    fetchEstate();
  }

  window.addEventListener('rig:view', event => switchTab(event.detail));

  dom.tabBtnEstate?.addEventListener('click', () => switchTab('estate'));
  dom.btnRefreshEstate?.addEventListener('click', () => fetchEstate());

  // -------------------------------------------------------------------------
  // Estate Repositories View
  // -------------------------------------------------------------------------
  async function fetchEstate() {
    try {
      const res = await fetch('/api/estate');
      if (!res.ok) throw new Error(`HTTP error ${res.status}`);
      const data = await res.json();
      state.estateProjects = data.projects || [];
      renderEstateGrid();
    } catch (err) {
      console.error('Failed to load estate repositories:', err);
      setStatus(`[ ERR: ${err.message} ]`, true);
    }
  }

  let activeEstateFilter = 'all';

  function getProjectGroupCategory(proj) {
    if (proj.enabled === false) return 'Archive';
    const group = (proj.orca_group || '').trim();
    if (!group) return 'Core Tooling';
    if (group.startsWith('rtkelly-labs')) return 'rtkelly-labs';
    if (group.startsWith('Resultful')) return 'Resultful';
    if (group.startsWith('personal/knowledge')) return 'personal / knowledge';
    if (group.startsWith('personal/apps')) return 'personal / apps';
    if (group.startsWith('personal/tooling')) return 'personal / tooling';
    return group;
  }

  function renderEstateGrid() {
    if (!dom.estateGrid) return;
    dom.estateGrid.innerHTML = '';
    const active = state.estateProjects.filter((p) => p.enabled !== false);
    if (dom.estateRepoCount) {
      dom.estateRepoCount.textContent = `${active.length} active repositories in personal virtual monorepo`;
    }

    // Build categories and populate filter bar
    const categoryCounts = new Map();
    categoryCounts.set('all', state.estateProjects.length);
    state.estateProjects.forEach((proj) => {
      const cat = getProjectGroupCategory(proj);
      categoryCounts.set(cat, (categoryCounts.get(cat) || 0) + 1);
    });

    if (dom.estateFilterBar) {
      dom.estateFilterBar.innerHTML = '';
      for (const [cat, count] of categoryCounts.entries()) {
        const btn = document.createElement('button');
        btn.className = `ds-btn estate-filter-btn ${activeEstateFilter === cat ? 'ds-btn-active' : ''}`;
        btn.textContent = `[ ${cat.toUpperCase()} (${count}) ]`;
        btn.addEventListener('click', () => {
          activeEstateFilter = cat;
          renderEstateGrid();
        });
        dom.estateFilterBar.appendChild(btn);
      }
    }

    // Filter projects
    const filteredProjects = activeEstateFilter === 'all'
      ? state.estateProjects
      : state.estateProjects.filter((p) => getProjectGroupCategory(p) === activeEstateFilter);

    // Group filtered projects by category
    const grouped = new Map();
    filteredProjects.forEach((proj) => {
      const cat = getProjectGroupCategory(proj);
      if (!grouped.has(cat)) grouped.set(cat, []);
      grouped.get(cat).push(proj);
    });

    // Render group sections
    for (const [catName, projects] of grouped.entries()) {
      const section = document.createElement('div');
      section.className = 'estate-group-section';

      const header = document.createElement('div');
      header.className = 'estate-group-header';
      header.innerHTML = `
        <div class="estate-group-title">
          <span style="color:var(--ds-accent-primary,#22d3ee);">//</span>
          <span>${catName}</span>
          <span style="font-size:11px;color:var(--ds-text-muted,#94a3b8);font-weight:400;">[ ${projects.length} ]</span>
        </div>
      `;
      section.appendChild(header);

      const grid = document.createElement('div');
      grid.className = 'estate-grid';

      projects.forEach((proj) => {
        const card = document.createElement('div');
        card.className = 'estate-card';
        if (proj.color) {
          card.style.borderLeft = `4px solid ${proj.color}`;
        }

        const gitHubUrl = proj.repo.replace('git@github.com:', 'https://github.com/').replace(/\.git$/, '');
        const repoSlug = gitHubUrl.replace('https://github.com/', '');
        const bannerHtml = proj.banner_url
          ? `<div class="estate-card-banner" style="background-image: url('${proj.banner_url}');"></div>`
          : '';
        const logoHtml = proj.logo_url
          ? `<img src="${proj.logo_url}" alt="${proj.name}" class="estate-card-logo" onerror="this.style.display='none'">`
          : `<div class="estate-card-logo" style="display:flex;align-items:center;justify-content:center;color:${proj.color || 'var(--ds-accent-primary,#22d3ee)'};font-weight:700;font-size:12px;">//</div>`;

        const iconHtml = proj.icon
          ? `<span style="border: 1px solid ${proj.color || 'var(--ds-border-default)'}; color: ${proj.color || 'var(--ds-text-muted)'}; font-size: 10px; padding: 1px 4px; font-family: monospace; border-radius: 2px; margin-left: 6px;">${proj.icon}</span>`
          : '';

        const badgeStyle = proj.color
          ? `background: ${proj.color}18; color: ${proj.color}; border-color: ${proj.color}55;`
          : '';

        card.innerHTML = `
          ${bannerHtml}
          <div class="estate-card-top">
            <div class="estate-card-title-group">
              ${logoHtml}
              <div>
                <div style="display:flex; align-items:center;">
                  <a href="${gitHubUrl}" target="_blank" rel="noopener" class="estate-card-name">${proj.name}</a>
                  ${iconHtml}
                </div>
                <div class="estate-card-domain">
                  <span style="display:inline-block;width:7px;height:7px;border-radius:50%;background-color:${proj.color || '#22d3ee'};margin-right:5px;vertical-align:middle;"></span>
                  [ ${proj.orca_group ? `${proj.orca_group} · ` : ''}${proj.domain || 'Infrastructure'} ]
                </div>
              </div>
            </div>
            <span class="estate-badge" style="${badgeStyle}">${proj.stack || 'General'}</span>
          </div>
          <div class="estate-card-desc">${proj.description || 'Estate repository.'}</div>
          <div class="estate-card-bottom">
            <span style="color: ${proj.enabled === false ? 'var(--ds-text-muted)' : 'var(--ds-intent-success, #39ff14)'};">
              ${proj.enabled === false ? '● Archive' : '● Managed'}
            </span>
            <div style="display:flex; gap:6px;">
              ${proj.enabled !== false ? `<a href="/repos/${repoSlug}/triage/inbox" class="ds-btn ds-btn-sm" style="text-decoration:none;">[ 📋 Queue ]</a>` : ''}
            </div>
          </div>
        `;

        grid.appendChild(card);
      });

      section.appendChild(grid);
      dom.estateGrid.appendChild(section);
    }
  }

  // -------------------------------------------------------------------------
  // Server Status & Database Backup (jobs live in the SPA at /ops/jobs)
  // -------------------------------------------------------------------------
  async function fetchStatus() {
    try {
      const res = await fetch('/api/status');
      if (!res.ok) return;
      const data = await res.json();
      if (dom.envBadge) {
        dom.envBadge.textContent = `[ ${data.environment} :${data.port} ]`;
        dom.envBadge.style.borderColor = data.is_preview ? '#f955a4' : '#22d3ee';
        dom.envBadge.style.color = data.is_preview ? '#f955a4' : '#22d3ee';
      }
    } catch {
      // Ignore background status failure
    }
  }

  dom.btnBackupDb?.addEventListener('click', async () => {
    setStatus('[ CREATING SQLITE DATABASE BACKUP... ]');
    try {
      const res = await fetch('/api/db/backup', { method: 'POST' });
      const data = await res.json();
      if (data.status === 'ok') {
        const fname = data.backup_file.split('/').pop();
        setStatus(`[ DB BACKUP SAVED: ${fname} ]`);
      } else {
        setStatus('[ BACKUP FAILED ]', true);
      }
    } catch (err) {
      setStatus(`[ ERR: ${err.message} ]`, true);
    }
  });

  // -------------------------------------------------------------------------
  // Live Reload Polling (5s interval, pauses when tab is backgrounded)
  // -------------------------------------------------------------------------
  let lastMtime = null;
  let lastCssMtime = null;

  function reloadStylesheets() {
    const links = document.querySelectorAll('link[rel="stylesheet"]');
    links.forEach((link) => {
      const url = new URL(link.href, window.location.origin);
      url.searchParams.set('v', String(Date.now()));
      link.href = url.toString();
    });
    console.log('[LIVE_RELOAD] Hot-swapped CSS stylesheets without page reload');
  }

  async function checkLiveReload() {
    if (document.visibilityState !== 'visible') return;
    try {
      const res = await fetch('/api/dev/mtime');
      if (!res.ok) return;
      const data = await res.json();
      if (lastMtime === null) {
        lastMtime = data.mtime;
        lastCssMtime = data.css_mtime;
      } else if (data.mtime > lastMtime) {
        const isCssOnly = data.css_mtime > (lastCssMtime || 0) && data.mtime === data.css_mtime;
        lastMtime = data.mtime;
        lastCssMtime = data.css_mtime;
        if (isCssOnly) {
          reloadStylesheets();
        } else {
          console.log('[LIVE_RELOAD] Templates/scripts modified on disk; reloading page...');
          window.location.reload();
        }
      }
    } catch {
      // Server temporarily unreachable; ignore
    }
  }

  setInterval(checkLiveReload, 5000);
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible') {
      checkLiveReload();
    }
  });

  // Initialization
  function init() {
    fetchStatus();
    fetchEstate();
    checkLiveReload();
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', init);
  } else {
    init();
  }
})();
