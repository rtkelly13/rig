using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Rig.Image.Lineage;

/// <summary>
/// Renders a <see cref="LineageGraph"/> into a self-contained interactive RL-style layered tree HTML visualization
/// with image thumbnails, highlighted winning trajectories, toggleable discarded dead ends, reward badges, and node inspection.
/// </summary>
public static class LineageVisualizer
{
    private static readonly JsonSerializerOptions ScriptJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// Generates a self-contained HTML document visualizing <paramref name="graph"/> as a layered decision-tree rollout.
    /// Asset paths in nodes are resolved relative to the HTML output directory (or embedded if already data URIs).
    /// </summary>
    public static string RenderHtml(LineageGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var layers = graph.ComputeLayers();
        var winningTrail = new HashSet<string>(StringComparer.Ordinal);
        foreach (var winner in graph.WinningNodes())
        {
            foreach (var anc in graph.AncestorLineage(winner.Id))
            {
                winningTrail.Add(anc.Id);
            }
        }

        var payload = new
        {
            project = graph.Project,
            goal = graph.Goal ?? string.Empty,
            nodes = graph.Nodes.Select(n => new
            {
                id = n.Id,
                label = n.Label,
                generator = n.Generator,
                assetPath = n.AssetPath,
                status = n.Status.ToString().ToLowerInvariant(),
                reason = n.DecisionReason ?? string.Empty,
                scores = n.Scores,
                parameters = n.Parameters,
                layer = layers[n.Id],
                onWinningPath = winningTrail.Contains(n.Id),
            }),
            edges = graph.Edges.Select(e => new
            {
                from = e.FromId,
                to = e.ToId,
                action = e.Action,
                delta = e.Delta ?? string.Empty,
                onWinningPath = winningTrail.Contains(e.FromId) && winningTrail.Contains(e.ToId),
            }),
        };

        var json = JsonSerializer.Serialize(payload, ScriptJsonOptions)
            .Replace("</", "<\\/", StringComparison.Ordinal);

        var title = WebUtility.HtmlEncode($"{graph.Project} — Image Lineage Graph");
        var goalHtml = WebUtility.HtmlEncode(graph.Goal ?? "Layered exploration rollout: decisions, mutations, rewards, and discarded dead ends.");

        var sb = new StringBuilder(8192);
        sb.Append(CultureInfo.InvariantCulture, $$"""
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>{{title}}</title>
<style>
  :root { color-scheme: dark; }
  * { box-sizing: border-box; }
  body { margin: 0; font-family: ui-sans-serif, system-ui, -apple-system, sans-serif; background: #090e15; color: #e2e8f0; display: flex; flex-direction: column; height: 100vh; overflow: hidden; }
  header { padding: 14px 22px; background: #0f1722; border-bottom: 1px solid #1e293b; display: flex; justify-content: space-between; align-items: center; gap: 16px; flex-wrap: wrap; }
  header h1 { margin: 0 0 2px; font-size: 18px; letter-spacing: -0.02em; }
  header p { margin: 0; font-size: 12.5px; color: #94a3b8; }
  .controls { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .btn { border: 1px solid #334155; background: #141f2e; color: #cbd5e1; padding: 6px 11px; border-radius: 7px; font-size: 12px; font-weight: 600; cursor: pointer; }
  .btn.active { background: #1e3a5f; border-color: #38bdf8; color: #f8fafc; }
  .stats { display: flex; gap: 10px; font-size: 11.5px; color: #94a3b8; }
  .stat b { color: #f8fafc; }
  .workspace { flex: 1; display: grid; grid-template-columns: 1fr 330px; min-height: 0; }
  @media (max-width: 960px) { .workspace { grid-template-columns: 1fr; grid-template-rows: minmax(0, 3fr) minmax(0, 2fr); } .inspector { border-left: 0; border-top: 1px solid #1e293b; } }
  .viewport { position: relative; overflow: auto; background: radial-gradient(circle at 20px 20px, #162130 1px, transparent 1px) 0 0 / 24px 24px #090e15; padding: 28px; }
  .stage { position: relative; min-width: 100%; min-height: 100%; }
  svg.links { position: absolute; inset: 0; pointer-events: none; overflow: visible; }
  .layer-band { position: absolute; top: 0; bottom: 0; border-right: 1px dashed rgba(51,65,85,0.45); pointer-events: none; }
  .layer-label { position: absolute; top: 4px; left: 10px; font-size: 10px; text-transform: uppercase; letter-spacing: 0.09em; color: #64748b; font-weight: 700; }
  .node { position: absolute; width: 224px; background: #111a26; border: 1.5px solid #243347; border-radius: 12px; overflow: hidden; cursor: pointer; transition: transform 0.14s ease, border-color 0.14s ease, opacity 0.18s ease; }
  .node:hover { transform: translateY(-2px); border-color: #64748b; }
  .node:focus-visible { outline: 2px solid #f8fafc; outline-offset: 3px; }
  .node.selected { box-shadow: 0 0 0 2px #38bdf8, 0 12px 28px rgba(0,0,0,0.45); border-color: #38bdf8; }
  .node.status-promoted { border-color: #fb923c; box-shadow: 0 0 0 1px rgba(251,146,60,0.35), 0 10px 24px rgba(234,88,12,0.18); }
  .node.status-kept { border-color: #34d399; box-shadow: 0 0 0 1px rgba(52,211,153,0.3); }
  .node.status-discarded { opacity: 0.56; border-style: dashed; border-color: #475569; }
  .node.status-discarded:hover { opacity: 0.95; }
  .node.dimmed { opacity: 0.22; }
  .thumb { height: 112px; background: #101923; display: flex; align-items: center; justify-content: center; border-bottom: 1px solid #1e293b; position: relative; }
  .thumb.light { background: #ffffff; }
  .thumb img { max-width: 96px; max-height: 96px; display: block; object-fit: contain; }
  .thumb .placeholder { font-size: 11px; color: #475569; }
  .pill { position: absolute; top: 7px; right: 7px; font-size: 9.5px; font-weight: 700; text-transform: uppercase; letter-spacing: 0.06em; padding: 2px 6px; border-radius: 999px; }
  .pill.promoted { background: #9a3412; color: #ffedd5; }
  .pill.kept { background: #065f46; color: #d1fae5; }
  .pill.discarded { background: #334155; color: #cbd5e1; }
  .pill.branched { background: #1e3a5f; color: #bae6fd; }
  .pill.exploring { background: #312e81; color: #e0e7ff; }
  .card-body { padding: 9px 11px 10px; }
  .card-title { font-size: 12.5px; font-weight: 700; color: #f8fafc; margin: 0 0 3px; line-height: 1.3; }
  .card-gen { font-size: 10px; color: #64748b; text-transform: uppercase; letter-spacing: 0.06em; margin-bottom: 4px; }
  .card-reason { font-size: 11px; color: #94a3b8; line-height: 1.38; margin: 0; display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
  .score-row { display: flex; gap: 5px; flex-wrap: wrap; margin-top: 6px; }
  .score-chip { font-size: 10px; font-family: ui-monospace, monospace; background: #0a1019; border: 1px solid #1e293b; padding: 1px 5px; border-radius: 4px; color: #7dd3fc; }
  .inspector { background: #0f1722; border-left: 1px solid #1e293b; padding: 18px; overflow-y: auto; display: flex; flex-direction: column; gap: 14px; }
  .inspector h2 { margin: 0; font-size: 15px; color: #f8fafc; }
  .insp-preview { background: #101923; border: 1px solid #1e293b; border-radius: 10px; height: 210px; display: flex; align-items: center; justify-content: center; }
  .insp-preview.light { background: #ffffff; }
  .insp-preview img { max-width: 180px; max-height: 180px; }
  .kv { width: 100%; border-collapse: collapse; font-size: 12px; }
  .kv td { padding: 5px 0; border-bottom: 1px solid #1a2433; vertical-align: top; }
  .kv td:first-child { color: #64748b; width: 92px; font-weight: 600; }
  .kv td:last-child { color: #e2e8f0; word-break: break-word; }
  .reason-box { background: #131d2b; border: 1px solid #243347; border-radius: 8px; padding: 10px 12px; font-size: 12.5px; line-height: 1.5; color: #cbd5e1; }
  .edge-tag { font-size: 10px; fill: #94a3b8; font-family: ui-monospace, monospace; }
  .edge-tag.win { fill: #fdba74; font-weight: 700; }
</style>
</head>
<body>
<header>
  <div>
    <h1>{{title}}</h1>
    <p>{{goalHtml}}</p>
  </div>
  <div class="controls">
    <div class="stats" id="stats"></div>
    <button class="btn active" id="btnDiscarded" onclick="toggleDiscarded()">Show Discarded</button>
    <button class="btn" id="btnWinOnly" onclick="toggleWinOnly()">Winning Trajectory Only</button>
    <button class="btn" id="btnBg" onclick="toggleThumbBg()">White Thumbs</button>
  </div>
</header>
<div class="workspace">
  <div class="viewport"><div class="stage" id="stage"></div></div>
  <aside class="inspector" id="inspector">
    <h2>Node Inspector</h2>
    <p style="font-size:12.5px;color:#94a3b8;margin:0;">Click any node in the rollout tree to inspect its asset, decision critique, parameters, reward metrics, and ancestor path.</p>
  </aside>
</div>
<script>
const DATA = {{json}};
let showDiscarded = true;
let winningOnly = false;
let whiteThumbs = false;
let selectedId = null;

// Builds DOM nodes; graph values only ever become text or attributes, never markup.
function h(tag, attrs, ...children) {
  const el = document.createElement(tag);
  Object.entries(attrs || {}).forEach(([k, v]) => el.setAttribute(k, v));
  children.flat().forEach(c => { if (c !== null && c !== undefined) el.append(c); });
  return el;
}

function preview(n) {
  return n.assetPath
    ? h('img', { src: n.assetPath, alt: n.label || '' })
    : h('span', { class: 'placeholder' }, 'no asset');
}

function select(id) {
  selectedId = (selectedId === id) ? null : id;
  render();
  renderInspector();
  // render() rebuilds the cards, so put keyboard focus back on the one that was activated.
  const card = [...document.querySelectorAll('.node')].find(el => el.dataset.id === id);
  if (card) card.focus({ preventScroll: true });
}

function computeStats() {
  const counts = { total: DATA.nodes.length, promoted: 0, kept: 0, discarded: 0 };
  DATA.nodes.forEach(n => { if (counts[n.status] !== undefined) counts[n.status]++; });
  document.getElementById('stats').innerHTML =
    `<span>Nodes <b>${counts.total}</b></span>` +
    `<span>Promoted <b style="color:#fb923c">${counts.promoted}</b></span>` +
    `<span>Kept <b style="color:#34d399">${counts.kept}</b></span>` +
    `<span>Discarded <b>${counts.discarded}</b></span>`;
}

function ancestorsOf(id) {
  const set = new Set([id]);
  let changed = true;
  while (changed) {
    changed = false;
    DATA.edges.forEach(e => {
      if (set.has(e.to) && !set.has(e.from)) { set.add(e.from); changed = true; }
    });
  }
  return set;
}

function render() {
  const stage = document.getElementById('stage');
  stage.innerHTML = '';
  const visibleNodes = DATA.nodes.filter(n => {
    if (winningOnly && !n.onWinningPath) return false;
    if (!showDiscarded && n.status === 'discarded') return false;
    return true;
  });
  const visSet = new Set(visibleNodes.map(n => n.id));
  const byLayer = new Map();
  let maxLayer = 0;
  visibleNodes.forEach(n => {
    if (!byLayer.has(n.layer)) byLayer.set(n.layer, []);
    byLayer.get(n.layer).push(n);
    if (n.layer > maxLayer) maxLayer = n.layer;
  });

  const colW = 296, rowH = 228, cardW = 224, cardH = 198, padX = 24, padY = 36;
  const pos = new Map();
  let maxRows = 1;
  byLayer.forEach(list => { if (list.length > maxRows) maxRows = list.length; });
  const totalW = padX * 2 + (maxLayer + 1) * colW;
  const totalH = padY * 2 + maxRows * rowH;
  stage.style.width = totalW + 'px';
  stage.style.height = totalH + 'px';

  for (let l = 0; l <= maxLayer; l++) {
    const band = document.createElement('div');
    band.className = 'layer-band';
    band.style.left = (padX + l * colW - 14) + 'px';
    band.style.width = colW + 'px';
    band.innerHTML = `<span class="layer-label">Layer ${l}</span>`;
    stage.appendChild(band);

    const list = byLayer.get(l) || [];
    const blockH = list.length * rowH;
    const startY = padY + (totalH - padY * 2 - blockH) / 2;
    list.forEach((n, idx) => {
      pos.set(n.id, { x: padX + l * colW, y: Math.max(padY, startY + idx * rowH) });
    });
  }

  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('class', 'links');
  svg.setAttribute('width', totalW);
  svg.setAttribute('height', totalH);
  const activeAnc = selectedId ? ancestorsOf(selectedId) : null;

  DATA.edges.forEach(e => {
    if (!visSet.has(e.from) || !visSet.has(e.to)) return;
    const a = pos.get(e.from), b = pos.get(e.to);
    const x1 = a.x + cardW, y1 = a.y + cardH / 2;
    const x2 = b.x, y2 = b.y + cardH / 2;
    const mx = (x1 + x2) / 2;
    const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    path.setAttribute('d', `M ${x1} ${y1} C ${mx} ${y1}, ${mx} ${y2}, ${x2} ${y2}`);
    path.setAttribute('fill', 'none');
    const isSelEdge = activeAnc && activeAnc.has(e.from) && activeAnc.has(e.to);
    const stroke = isSelEdge ? '#38bdf8' : e.onWinningPath ? '#fb923c' : '#334155';
    path.setAttribute('stroke', stroke);
    path.setAttribute('stroke-width', isSelEdge || e.onWinningPath ? '2.6' : '1.5');
    if (!e.onWinningPath && !isSelEdge) path.setAttribute('stroke-dasharray', '4 4');
    svg.appendChild(path);

    const txt = document.createElementNS('http://www.w3.org/2000/svg', 'text');
    txt.setAttribute('x', mx);
    txt.setAttribute('y', (y1 + y2) / 2 - 5);
    txt.setAttribute('text-anchor', 'middle');
    txt.setAttribute('class', 'edge-tag' + (e.onWinningPath ? ' win' : ''));
    txt.textContent = e.action;
    svg.appendChild(txt);
  });
  stage.appendChild(svg);

  visibleNodes.forEach(n => {
    const p = pos.get(n.id);
    const el = document.createElement('div');
    const dim = activeAnc && !activeAnc.has(n.id) ? ' dimmed' : '';
    const sel = selectedId === n.id ? ' selected' : '';
    el.className = `node status-${n.status}${dim}${sel}`;
    el.style.left = p.x + 'px';
    el.style.top = p.y + 'px';
    el.dataset.id = n.id;
    el.tabIndex = 0;
    el.setAttribute('role', 'button');
    el.setAttribute('aria-pressed', String(selectedId === n.id));
    el.setAttribute('aria-label', `${n.label} (${n.status})`);
    const chips = Object.entries(n.scores || {}).slice(0, 3)
      .map(([k, v]) => h('span', { class: 'score-chip' }, `${k}:${v}`));
    el.append(
      h('div', { class: whiteThumbs ? 'thumb light' : 'thumb' },
        preview(n),
        h('span', { class: `pill ${n.status}` }, n.status)),
      h('div', { class: 'card-body' },
        h('div', { class: 'card-gen' }, n.generator),
        h('div', { class: 'card-title' }, n.label),
        h('p', { class: 'card-reason' }, n.reason || '\u00a0'),
        chips.length ? h('div', { class: 'score-row' }, chips) : null));
    el.onclick = () => select(n.id);
    el.onkeydown = ev => {
      if (ev.key === 'Enter' || ev.key === ' ') { ev.preventDefault(); select(n.id); }
    };
    stage.appendChild(el);
  });
}

function renderInspector() {
  const insp = document.getElementById('inspector');
  const n = DATA.nodes.find(x => x.id === selectedId);
  if (!n) {
    insp.replaceChildren(
      h('h2', null, 'Node Inspector'),
      h('p', { style: 'font-size:12.5px;color:#94a3b8;margin:0;' }, 'Select any node to highlight its ancestor trajectory and inspect its decision critique, parameters, and reward scores.'));
    return;
  }
  const row = (key, value, code) => h('tr', null, h('td', null, key), h('td', null, code ? h('code', null, value) : value));
  insp.replaceChildren(
    h('h2', null, n.label),
    h('div', { class: whiteThumbs ? 'insp-preview light' : 'insp-preview' }, preview(n)),
    h('div', { class: 'reason-box' },
      h('strong', null, `Decision (${n.status}):`),
      h('br'),
      n.reason || 'No critique recorded yet.'),
    h('table', { class: 'kv' },
      row('ID', n.id, true),
      row('Layer', `Generation ${n.layer}`),
      row('Generator', n.generator),
      n.assetPath ? row('Asset', n.assetPath, true) : null,
      Object.entries(n.scores || {}).map(([k, v]) => row(k, String(v))),
      Object.entries(n.parameters || {}).map(([k, v]) => row(k, v, true))));
}

function toggleDiscarded() {
  showDiscarded = !showDiscarded;
  document.getElementById('btnDiscarded').classList.toggle('active', showDiscarded);
  render();
}
function toggleWinOnly() {
  winningOnly = !winningOnly;
  document.getElementById('btnWinOnly').classList.toggle('active', winningOnly);
  render();
}
function toggleThumbBg() {
  whiteThumbs = !whiteThumbs;
  document.getElementById('btnBg').classList.toggle('active', whiteThumbs);
  render();
  renderInspector();
}
computeStats();
render();
</script>
</body>
</html>
""");
        return sb.ToString();
    }
}
