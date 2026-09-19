/**
 * Asset Studio // Frontend Controller
 * Built on @rtkelly13/design-system Midnight Brutalist Tokens
 */

(function () {
  'use strict';

  // Application State
  const state = {
    projects: [],
    currentProject: null,
    currentReference: null,
    currentCandidate: null,
    currentMode: 'side-by-side', // 'side-by-side' | 'split-slider' | 'diff-heatmap'
    zoom: 2, // 1, 2, 4, 8
    metrics: {
      ssim: null,
      psnr: null,
      rmse: null,
      cand_size: null,
    },
  };

  // DOM Elements
  const dom = {
    projectSelect: document.getElementById('project-select'),
    modeSideBySide: document.getElementById('mode-side-by-side'),
    modeSplitSlider: document.getElementById('mode-split-slider'),
    modeDiffHeatmap: document.getElementById('mode-diff-heatmap'),
    zoomButtons: document.querySelectorAll('.zoom-btn'),
    btnQuickSnapshot: document.getElementById('btn-quick-snapshot'),
    studioStatus: document.getElementById('studio-status'),

    referenceList: document.getElementById('reference-list'),
    cutsList: document.getElementById('cuts-list'),
    variationsTree: document.getElementById('variations-tree'),

    metricRefName: document.getElementById('metric-ref-name'),
    metricCandName: document.getElementById('metric-cand-name'),
    metricSsim: document.getElementById('metric-ssim'),
    metricPsnr: document.getElementById('metric-psnr'),
    metricRmse: document.getElementById('metric-rmse'),
    metricLum: document.getElementById('metric-lum'),
    metricChrom: document.getElementById('metric-chrom'),
    metricEdge: document.getElementById('metric-edge'),
    metricBias: document.getElementById('metric-bias'),
    metricSize: document.getElementById('metric-size'),

    modeDiagnostics: document.getElementById('mode-diagnostics'),
    diagnosticsDrawer: document.getElementById('diagnostics-drawer'),
    diagnosticsMode: document.getElementById('diagnostics-mode'),
    diagnosticsHotspotsList: document.getElementById('diagnostics-hotspots-list'),
    diagnosticsRecsList: document.getElementById('diagnostics-recs-list'),

    viewport: document.getElementById('workbench-viewport'),
    containerReference: document.getElementById('container-reference'),
    containerCandidate: document.getElementById('container-candidate'),
    containerHeatmap: document.getElementById('container-heatmap'),
    imgReference: document.getElementById('img-reference'),
    imgCandidate: document.getElementById('img-candidate'),
    imgHeatmap: document.getElementById('img-heatmap'),
    panelRefInfo: document.getElementById('panel-ref-info'),
    panelCandInfo: document.getElementById('panel-cand-info'),

    splitSliderContainer: document.getElementById('split-slider-container'),
    sliderDivider: document.getElementById('slider-divider'),
    sliderClipOverlay: document.getElementById('slider-clip-overlay'),
    sliderImgReference: document.getElementById('slider-img-reference'),
    sliderImgCandidate: document.getElementById('slider-img-candidate'),

    diffHeatmapContainer: document.getElementById('diff-heatmap-container'),
  };

  // -------------------------------------------------------------------------
  // Helpers
  // -------------------------------------------------------------------------
  function formatBytes(bytes) {
    if (!bytes || bytes === 0) return '0 B';
    const k = 1024;
    const sizes = ['B', 'KB', 'MB', 'GB'];
    const i = Math.floor(Math.log(bytes) / Math.log(k));
    return parseFloat((bytes / Math.pow(k, i)).toFixed(1)) + ' ' + sizes[i];
  }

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
  // API Calls
  // -------------------------------------------------------------------------
  async function fetchProjects() {
    try {
      const res = await fetch('/api/projects');
      if (!res.ok) throw new Error(`HTTP error ${res.status}`);
      const data = await res.json();
      state.projects = data.projects || [];
      populateProjectSelect();
      if (state.projects.length > 0) {
        // Check URL param or default to first project
        const urlParams = new URLSearchParams(window.location.search);
        const requestedProj = urlParams.get('project');
        const initialProj = state.projects.find((p) => p.name === requestedProj) || state.projects[0];
        selectProject(initialProj.name);
      }
    } catch (err) {
      console.error('Failed to load projects:', err);
      setStatus(`[ ERR: ${err.message} ]`, true);
    }
  }

  function populateProjectSelect() {
    dom.projectSelect.innerHTML = '';
    state.projects.forEach((proj) => {
      const opt = document.createElement('option');
      opt.value = proj.name;
      opt.textContent = `[ ${proj.name} ]`;
      dom.projectSelect.appendChild(opt);
    });
  }

  function selectProject(projectName) {
    const proj = state.projects.find((p) => p.name === projectName);
    if (!proj) return;

    state.currentProject = proj;
    dom.projectSelect.value = projectName;

    // Pick default reference (last in sequence or first)
    // Pick default reference (prioritize original concept / sequence 1)
    if (proj.references && proj.references.length > 0) {
      const primary = proj.references.find((r) => r.sequence_number === 1) || proj.references[0];
      state.currentReference = primary;
    } else {
      state.currentReference = null;
    }

    // Pick default candidate (master SVG or first production cut)
    if (proj.master_svg) {
      state.currentCandidate = {
        filename: proj.master_svg.split('/').pop(),
        url: proj.master_svg,
        cut_type: 'master_svg',
      };
    } else if (proj.production_cuts && proj.production_cuts.length > 0) {
      state.currentCandidate = proj.production_cuts[0];
    } else {
      state.currentCandidate = null;
    }

    renderSidebar();
    updateViewports();
    computeDiff();
  }

  // -------------------------------------------------------------------------
  // Sidebar Rendering
  // -------------------------------------------------------------------------
  function renderSidebar() {
    const proj = state.currentProject;
    if (!proj) return;

    // 1. References List
    dom.referenceList.innerHTML = '';
    if (!proj.references || proj.references.length === 0) {
      dom.referenceList.innerHTML = '<li class="empty-hint">No reference sequence found</li>';
    } else {
      proj.references.forEach((ref) => {
        const li = document.createElement('li');
        li.className = 'asset-tree-item' + (state.currentReference && state.currentReference.filename === ref.filename ? ' selected' : '');
        li.innerHTML = `
          <span class="asset-name">${ref.filename}</span>
          <span class="asset-size">#${ref.sequence_number}</span>
        `;
        li.addEventListener('click', () => {
          state.currentReference = ref;
          renderSidebar();
          updateViewports();
          computeDiff();
        });
        dom.referenceList.appendChild(li);
      });
    }

    // 2. Production Cuts List
    dom.cutsList.innerHTML = '';
    if (!proj.production_cuts || proj.production_cuts.length === 0) {
      dom.cutsList.innerHTML = '<li class="empty-hint">No production cuts found</li>';
    } else {
      proj.production_cuts.forEach((cut) => {
        const li = document.createElement('li');
        const isSel = state.currentCandidate && state.currentCandidate.filename === cut.filename;
        li.className = 'asset-tree-item' + (isSel ? ' selected' : '');
        const dimTag = (cut.width && cut.height) ? `[ ${cut.width}×${cut.height} ]` : (cut.cut_type ? `[ ${cut.cut_type} ]` : '');
        const purposeTag = cut.purpose ? `<span class="cut-purpose">${cut.purpose}</span>` : '';
        li.innerHTML = `
          <div class="cut-info-row">
            <span class="asset-name" title="${cut.description || cut.filename}">${cut.filename}</span>
            <span class="cut-dims">${dimTag}</span>
          </div>
          <div class="cut-meta-row">
            ${purposeTag}
            <span class="asset-size">${formatBytes(cut.size_bytes)}</span>
          </div>
        `;
        li.addEventListener('click', () => {
          state.currentCandidate = cut;
          renderSidebar();
          updateViewports();
          computeDiff();
        });
        dom.cutsList.appendChild(li);
      });
    }

    // 3. Variations Tree
    dom.variationsTree.innerHTML = '';
    if (!proj.variation_runs || proj.variation_runs.length === 0) {
      dom.variationsTree.innerHTML = '<div class="empty-hint">No variation runs captured yet.</div>';
    } else {
      proj.variation_runs.forEach((run) => {
        const runBox = document.createElement('div');
        runBox.className = 'variation-run-box';
        runBox.innerHTML = `<div class="run-header">[ RUN: ${run.run_id} ]</div>`;
        const stepsList = document.createElement('ul');
        stepsList.className = 'asset-tree-list';

        run.steps.forEach((step) => {
          const li = document.createElement('li');
          const stepCandUrl = step.svg_url || step.png_url;
          const isSel = state.currentCandidate && state.currentCandidate.url === stepCandUrl;
          li.className = 'asset-tree-item' + (isSel ? ' selected' : '');
          li.innerHTML = `
            <span class="asset-name">${step.step_idx}. ${step.step_name}</span>
            <span class="asset-size">${step.metrics?.ssim ? 'SSIM ' + step.metrics.ssim : ''}</span>
          `;
          li.addEventListener('click', () => {
            state.currentCandidate = {
              filename: `${step.step_name} (${run.run_id})`,
              url: stepCandUrl,
              cut_type: 'variation_step',
            };
            renderSidebar();
            updateViewports();
            computeDiff();
          });
          stepsList.appendChild(li);
        });

        runBox.appendChild(stepsList);
        dom.variationsTree.appendChild(runBox);
      });
    }
  }

  // -------------------------------------------------------------------------
  // Viewports & Transforms
  // -------------------------------------------------------------------------
  function updateViewports() {
    const ref = state.currentReference;
    const cand = state.currentCandidate;

    // Names in Top Strip
    dom.metricRefName.textContent = ref ? ref.filename : 'None';
    dom.metricCandName.textContent = cand ? cand.filename : 'None';

    // Panel Headers
    dom.panelRefInfo.textContent = ref ? `[ Seq ${ref.sequence_number} ]` : '';
    dom.panelCandInfo.textContent = cand ? `[ ${cand.cut_type || 'cut'} ]` : '';

    // Images
    if (ref && ref.url) {
      dom.imgReference.src = ref.url;
      dom.sliderImgReference.src = ref.url;
    } else {
      dom.imgReference.src = '';
      dom.sliderImgReference.src = '';
    }

    if (cand && cand.url) {
      dom.imgCandidate.src = cand.url;
      dom.sliderImgCandidate.src = cand.url;
    } else {
      dom.imgCandidate.src = '';
      dom.sliderImgCandidate.src = '';
    }

    applyZoom();
  }

  const BASE_DIM = 450;

  function centerContainer(container) {
    if (!container) return;
    container.scrollLeft = Math.max(0, (container.scrollWidth - container.clientWidth) / 2);
    container.scrollTop = Math.max(0, (container.scrollHeight - container.clientHeight) / 2);
  }

  function applyZoom() {
    const scale = state.zoom;
    const targetPx = Math.round(BASE_DIM * scale);
    const images = [dom.imgReference, dom.imgCandidate, dom.imgHeatmap, dom.sliderImgReference, dom.sliderImgCandidate];
    images.forEach((img) => {
      if (img) {
        img.style.width = `${targetPx}px`;
        img.style.height = `${targetPx}px`;
        img.style.transform = 'none';
      }
    });

    requestAnimationFrame(() => {
      centerContainer(dom.containerReference);
      centerContainer(dom.containerCandidate);
      centerContainer(dom.containerHeatmap);
    });
  }

  // -------------------------------------------------------------------------
  // Drift & Diff Calculation
  // -------------------------------------------------------------------------
  async function computeDiff() {
    const ref = state.currentReference;
    const cand = state.currentCandidate;

    if (!ref || !cand || !ref.url || !cand.url) {
      dom.metricSsim.textContent = '-';
      dom.metricPsnr.textContent = '-';
      dom.metricRmse.textContent = '-';
      dom.metricSize.textContent = '-';
      return;
    }

    dom.metricSsim.textContent = '...';
    dom.metricPsnr.textContent = '...';
    dom.metricRmse.textContent = '...';

    try {
      const query = new URLSearchParams({
        ref: ref.url,
        cand: cand.url,
      });

      const res = await fetch(`/api/diff?${query.toString()}`);
      if (!res.ok) {
        const errJson = await res.json().catch(() => ({}));
        throw new Error(errJson.error || `HTTP ${res.status}`);
      }

      const data = await res.json();
      state.metrics = {
        ssim: data.ssim,
        psnr: data.psnr_db,
        rmse: data.rmse_pct,
        cand_size: data.cand_size_bytes,
        decomposed: data.decomposed,
      };

      dom.metricSsim.textContent = data.ssim !== undefined ? data.ssim : '-';
      dom.metricPsnr.textContent = data.psnr_db !== undefined ? `${data.psnr_db} dB` : '-';
      dom.metricRmse.textContent = data.rmse_pct !== undefined ? `${data.rmse_pct}%` : '-';
      dom.metricSize.textContent = data.cand_size_bytes ? formatBytes(data.cand_size_bytes) : '-';

      if (data.decomposed) {
        const d = data.decomposed;
        if (dom.metricLum) dom.metricLum.textContent = d.luminance_rmse_pct !== undefined ? `${d.luminance_rmse_pct}%` : '-';
        if (dom.metricChrom) dom.metricChrom.textContent = d.chrominance_rmse_pct !== undefined ? `${d.chrominance_rmse_pct}%` : '-';
        if (dom.metricEdge) dom.metricEdge.textContent = d.edge_correlation !== undefined ? `${d.edge_correlation}%` : '-';
        if (dom.metricBias) {
          const biasSign = d.boundary_dilation_bias > 0 ? '+' : '';
          dom.metricBias.textContent = d.boundary_dilation_bias !== undefined ? `${biasSign}${d.boundary_dilation_bias}` : '-';
        }
        renderDiagnostics(d);
      } else {
        if (dom.metricLum) dom.metricLum.textContent = '-';
        if (dom.metricChrom) dom.metricChrom.textContent = '-';
        if (dom.metricEdge) dom.metricEdge.textContent = '-';
        if (dom.metricBias) dom.metricBias.textContent = '-';
      }

      if (data.diff_heatmap_data) {
        dom.imgHeatmap.src = data.diff_heatmap_data;
      }
    } catch (err) {
      console.warn('Drift calculation error:', err);
      dom.metricSsim.textContent = 'N/A';
      dom.metricPsnr.textContent = 'N/A';
      dom.metricRmse.textContent = 'N/A';
      if (dom.metricLum) dom.metricLum.textContent = 'N/A';
      if (dom.metricChrom) dom.metricChrom.textContent = 'N/A';
      if (dom.metricEdge) dom.metricEdge.textContent = 'N/A';
      if (dom.metricBias) dom.metricBias.textContent = 'N/A';
    }
  }

  function renderDiagnostics(d) {
    if (!dom.diagnosticsDrawer) return;
    if (dom.diagnosticsMode) {
      let modeText = 'BALANCED';
      if (d.color_to_geometry_ratio > 1.8) {
        modeText = 'CHROMATIC_DRIFT';
      } else if (d.luminance_rmse_pct > 1.8 * d.chrominance_rmse_pct) {
        modeText = 'GEOMETRIC_DISPLACEMENT';
      }
      dom.diagnosticsMode.textContent = modeText;
    }
    if (dom.diagnosticsHotspotsList) {
      if (!d.hotspots || d.hotspots.length === 0) {
        dom.diagnosticsHotspotsList.innerHTML = '<div class="empty-hint">No significant localized hotspots detected.</div>';
      } else {
        dom.diagnosticsHotspotsList.innerHTML = d.hotspots.map((h) => {
          const modeClass = h.dominant_mode && h.dominant_mode.includes('GEOMETRY') ? 'mode-geometry' : 'mode-color';
          return `
            <div class="hotspot-entry ${modeClass}">
              <strong>#${h.rank} [X:${h.x0}..${h.x1}, Y:${h.y0}..${h.y1}]</strong> — ${h.error_pct}% (${h.dominant_mode}): ${h.summary}
            </div>
          `;
        }).join('');
      }
    }
    if (dom.diagnosticsRecsList) {
      if (!d.recommendations || d.recommendations.length === 0) {
        dom.diagnosticsRecsList.innerHTML = '<li>Fidelity targets satisfied across all physical channels.</li>';
      } else {
        dom.diagnosticsRecsList.innerHTML = d.recommendations.map(r => `<li>${r}</li>`).join('');
      }
    }
  }

  // -------------------------------------------------------------------------
  // Synchronized Scrolling / Panning
  // -------------------------------------------------------------------------
  let isSyncing = false;
  function handleSyncScroll(source, target) {
    if (isSyncing) return;
    isSyncing = true;
    if (target) {
      target.scrollLeft = source.scrollLeft;
      target.scrollTop = source.scrollTop;
    }
    requestAnimationFrame(() => {
      isSyncing = false;
    });
  }

  dom.containerReference.addEventListener('scroll', () => {
    handleSyncScroll(dom.containerReference, dom.containerCandidate);
  });

  dom.containerCandidate.addEventListener('scroll', () => {
    handleSyncScroll(dom.containerCandidate, dom.containerReference);
  });

  // -------------------------------------------------------------------------
  // View Modes (Side-by-Side, Split Slider, Diff Heatmap, Diagnostics)
  // -------------------------------------------------------------------------
  function setViewMode(mode) {
    state.currentMode = mode;

    dom.modeSideBySide.classList.toggle('ds-btn-active', mode === 'side-by-side');
    dom.modeSplitSlider.classList.toggle('ds-btn-active', mode === 'split-slider');
    dom.modeDiffHeatmap.classList.toggle('ds-btn-active', mode === 'diff-heatmap');
    if (dom.modeDiagnostics) {
      dom.modeDiagnostics.classList.toggle('ds-btn-active', mode === 'diagnostics');
    }

    const panelRef = dom.viewport.querySelector('.panel-reference');
    const panelCand = dom.viewport.querySelector('.panel-candidate');

    if (mode === 'side-by-side') {
      panelRef.style.display = 'flex';
      panelCand.style.display = 'flex';
      dom.splitSliderContainer.style.display = 'none';
      dom.diffHeatmapContainer.style.display = 'none';
      if (dom.diagnosticsDrawer) dom.diagnosticsDrawer.style.display = 'none';
    } else if (mode === 'split-slider') {
      panelRef.style.display = 'none';
      panelCand.style.display = 'none';
      dom.splitSliderContainer.style.display = 'flex';
      dom.diffHeatmapContainer.style.display = 'none';
      if (dom.diagnosticsDrawer) dom.diagnosticsDrawer.style.display = 'none';
    } else if (mode === 'diff-heatmap') {
      panelRef.style.display = 'none';
      panelCand.style.display = 'none';
      dom.splitSliderContainer.style.display = 'none';
      dom.diffHeatmapContainer.style.display = 'flex';
      if (dom.diagnosticsDrawer) dom.diagnosticsDrawer.style.display = 'none';
    } else if (mode === 'diagnostics') {
      panelRef.style.display = 'flex';
      panelCand.style.display = 'flex';
      dom.splitSliderContainer.style.display = 'none';
      dom.diffHeatmapContainer.style.display = 'none';
      if (dom.diagnosticsDrawer) dom.diagnosticsDrawer.style.display = 'block';
    }
  }

  dom.modeSideBySide.addEventListener('click', () => setViewMode('side-by-side'));
  dom.modeSplitSlider.addEventListener('click', () => setViewMode('split-slider'));
  dom.modeDiffHeatmap.addEventListener('click', () => setViewMode('diff-heatmap'));
  if (dom.modeDiagnostics) {
    dom.modeDiagnostics.addEventListener('click', () => {
      const newMode = state.currentMode === 'diagnostics' ? 'side-by-side' : 'diagnostics';
      setViewMode(newMode);
    });
  }

  // -------------------------------------------------------------------------
  // Split Slider Drag Interaction
  // -------------------------------------------------------------------------
  let isDraggingSlider = false;

  function updateSliderPosition(clientX) {
    const rect = dom.splitSliderContainer.getBoundingClientRect();
    const x = clientX - rect.left;
    const pct = Math.max(0, Math.min(100, (x / rect.width) * 100));

    dom.sliderDivider.style.left = `${pct}%`;
    dom.sliderClipOverlay.style.clipPath = `inset(0 ${100 - pct}% 0 0)`;
  }

  dom.splitSliderContainer.addEventListener('mousedown', (e) => {
    isDraggingSlider = true;
    updateSliderPosition(e.clientX);
  });

  window.addEventListener('mousemove', (e) => {
    if (!isDraggingSlider) return;
    updateSliderPosition(e.clientX);
  });

  window.addEventListener('mouseup', () => {
    isDraggingSlider = false;
  });

  // Touch events for split slider
  dom.splitSliderContainer.addEventListener('touchstart', (e) => {
    if (e.touches.length > 0) {
      isDraggingSlider = true;
      updateSliderPosition(e.touches[0].clientX);
    }
  });

  window.addEventListener('touchmove', (e) => {
    if (isDraggingSlider && e.touches.length > 0) {
      updateSliderPosition(e.touches[0].clientX);
    }
  });

  window.addEventListener('touchend', () => {
    isDraggingSlider = false;
  });

  // -------------------------------------------------------------------------
  // Zoom Buttons
  // -------------------------------------------------------------------------
  dom.zoomButtons.forEach((btn) => {
    btn.addEventListener('click', () => {
      dom.zoomButtons.forEach((b) => b.classList.remove('ds-btn-active'));
      btn.classList.add('ds-btn-active');
      state.zoom = parseFloat(btn.dataset.zoom) || 1;
      applyZoom();
    });
  });


  // -------------------------------------------------------------------------
  // Quick Snapshot Action
  // -------------------------------------------------------------------------
  dom.btnQuickSnapshot.addEventListener('click', async () => {
    if (!state.currentProject) return;

    const stepName = window.prompt(
      `Capture snapshot step for [${state.currentProject.name}]:`,
      'manual-checkpoint'
    );
    if (!stepName) return;

    const payload = {
      project: state.currentProject.name,
      run_id: 'studio-run',
      step_idx: 1,
      step_name: stepName.toLowerCase().replace(/[^a-z0-9_-]/g, '-'),
      notes: `Captured via Asset Studio UI against ${state.currentReference ? state.currentReference.filename : 'baseline'}`,
      metrics: state.metrics,
    };

    try {
      const res = await fetch('/api/snapshot', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(payload),
      });
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      setStatus(`[ SNAPSHOT_CAPTURED: ${payload.step_name} ]`);
      // Reload project details to refresh variations sidebar
      const projRes = await fetch(`/api/project/${state.currentProject.name}`);
      if (projRes.ok) {
        const updatedProj = await projRes.json();
        // Update local object in projects array
        const idx = state.projects.findIndex((p) => p.name === updatedProj.name);
        if (idx !== -1) state.projects[idx] = updatedProj;
        state.currentProject = updatedProj;
        renderSidebar();
      }
    } catch (err) {
      console.error('Snapshot capture error:', err);
      setStatus(`[ ERR: ${err.message} ]`, true);
    }
  });

  // -------------------------------------------------------------------------
  // Project Select Change Event
  // -------------------------------------------------------------------------
  dom.projectSelect.addEventListener('change', (e) => {
    selectProject(e.target.value);
  });

  // -------------------------------------------------------------------------
  // Initialization
  // -------------------------------------------------------------------------
  document.addEventListener('DOMContentLoaded', () => {
    fetchProjects();
  });
})();
