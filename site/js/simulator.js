// ============================================================================
// WinProvision Store 2.0 — Simulador Interativo no Navegador
// Inspirado em Winhance / UniGetUI · Nenhuma ação altera o PC do usuário
// ============================================================================

const PACKAGES = [
  { id: 'Microsoft.VisualStudioCode', name: 'Visual Studio Code', source: 'winget', ver: '1.96.0', color: '#0284C7', abbr: 'VS' },
  { id: 'Git.Git', name: 'Git for Windows', source: 'winget', ver: '2.47.1', color: '#EA580C', abbr: 'Gi' },
  { id: '7zip.7zip', name: '7-Zip', source: 'winget', ver: '24.09', color: '#334155', abbr: '7z' },
  { id: 'XP9KHM4BK9FZ7Q', name: 'Visual Studio Code (Store)', source: 'msstore', ver: 'Latest', color: '#2563EB', abbr: 'MS' },
  { id: 'nodejs-lts', name: 'Node.js LTS', source: 'choco', ver: '22.12.0', color: '#15803D', abbr: 'JS' },
  { id: 'PSReadLine', name: 'PSReadLine', source: 'pwsh', ver: '2.3.6', color: '#0369A1', abbr: 'PS' },
  { id: 'Microsoft.PowerToys', name: 'PowerToys', source: 'catalog', ver: '0.87.1', color: '#0EA5E9', abbr: 'PT' },
  { id: 'Mozilla.Firefox', name: 'Mozilla Firefox', source: 'winget', ver: '133.0', color: '#D97706', abbr: 'FF' }
];

const UPDATES = [
  { id: '7zip.7zip', name: '7-Zip', source: 'winget', from: '24.08', to: '24.09', date: '2026-11-30', color: '#334155', abbr: '7z' },
  { id: 'Git.Git', name: 'Git for Windows', source: 'winget', from: '2.47.0', to: '2.47.1', date: '2026-11-26', color: '#EA580C', abbr: 'Gi' },
  { id: 'Microsoft.VisualStudioCode', name: 'Visual Studio Code', source: 'winget', from: '1.95.2', to: '1.96.0', date: '2026-12-12', color: '#0284C7', abbr: 'VS' },
  { id: 'VideoLAN.VLC', name: 'VLC Media Player', source: 'choco', from: '3.0.20', to: '3.0.21', date: '2026-11-18', color: '#C2410C', abbr: 'VL' }
];

const BUNDLES = [
  {
    id: 'dev',
    title: { 'pt-BR': 'Dev Completo', 'en': 'Full Dev Setup' },
    desc: { 'pt-BR': 'Git, VS Code, Node.js LTS, PowerToys, Windows Terminal e 7-Zip.', 'en': 'Git, VS Code, Node.js LTS, PowerToys, Windows Terminal & 7-Zip.' },
    file: 'dev-completo.ubundle',
    packages: [
      { id: 'Git.Git', source: 'winget', scope: 'machine' },
      { id: 'Microsoft.VisualStudioCode', source: 'winget', scope: 'user' },
      { id: 'nodejs-lts', source: 'choco', scope: 'machine' },
      { id: 'Microsoft.PowerToys', source: 'winget', scope: 'user' },
      { id: 'Microsoft.WindowsTerminal', source: 'msstore', scope: 'user' },
      { id: '7zip.7zip', source: 'winget', scope: 'machine' }
    ]
  },
  {
    id: 'essentials',
    title: { 'pt-BR': 'Essenciais', 'en': 'Essentials' },
    desc: { 'pt-BR': 'Navegador, compactador, player de mídia e leitor PDF.', 'en': 'Browser, archiver, media player, and PDF reader.' },
    file: 'essenciais.ubundle',
    packages: [
      { id: 'Mozilla.Firefox', source: 'winget', scope: 'machine' },
      { id: '7zip.7zip', source: 'winget', scope: 'machine' },
      { id: 'VideoLAN.VLC', source: 'winget', scope: 'machine' },
      { id: 'SumatraPDF.SumatraPDF', source: 'winget', scope: 'user' }
    ]
  },
  {
    id: 'corporate',
    title: { 'pt-BR': 'Corporativo', 'en': 'Corporate' },
    desc: { 'pt-BR': 'Estação padrão com ferramentas remotas, segurança e Office ODT.', 'en': 'Standard workstation with remote tools, security, and Office ODT.' },
    file: 'corporativo.ubundle',
    packages: [
      { id: '7zip.7zip', source: 'winget', scope: 'machine' },
      { id: 'Adobe.Acrobat.Reader.64-bit', source: 'winget', scope: 'machine' },
      { id: 'Google.Chrome', source: 'winget', scope: 'machine' },
      { id: 'Microsoft.Teams', source: 'winget', scope: 'machine' }
    ]
  }
];

const OFFICE_APPS = [
  { id: 'Word', label: 'Word', defaultOn: true },
  { id: 'Excel', label: 'Excel', defaultOn: true },
  { id: 'PowerPoint', label: 'PowerPoint', defaultOn: true },
  { id: 'Outlook', label: 'Outlook', defaultOn: true },
  { id: 'OneNote', label: 'OneNote', defaultOn: false },
  { id: 'Access', label: 'Access', defaultOn: false },
  { id: 'Publisher', label: 'Publisher', defaultOn: false },
  { id: 'Teams', label: 'Teams', defaultOn: false }
];

const state = {
  view: 'discover',
  query: '',
  sourceFilter: 'all',
  installedIds: new Set(),
  updatedIds: new Set(),
  ops: [],
  bundleId: 'dev',
  provTab: 'json',
  prov: {
    theme: 'Dark',
    taskbarAlign: 'Left',
    showExtensions: true,
    removeBloatware: true,
    dns: 'Cloudflare',
    powerPlan: 'HighPerformance'
  },
  office: {
    product: 'ProPlus2024Volume',
    arch: '64',
    lang: 'pt-br',
    apps: new Set(OFFICE_APPS.filter((a) => a.defaultOn).map((a) => a.id))
  },
  cliCmd: 'winprovision search --source all'
};

let opCounter = 1;

function langKey() {
  return document.documentElement.lang === 'en' ? 'en' : 'pt-BR';
}

function escapeXml(v) {
  return String(v).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
}

function setCliReadout(cmd) {
  state.cliCmd = cmd;
  const el = document.getElementById('sim-cli-cmd');
  if (el) el.textContent = cmd;
}

function enqueueOp(label, source, id, onDone) {
  const opId = opCounter++;
  const op = {
    opId,
    label,
    source,
    id,
    progress: 8,
    done: false,
    log: langKey() === 'en' ? `Preparing ${id}...` : `Preparando ${id}...`
  };
  state.ops.unshift(op);
  if (state.ops.length > 5) state.ops.pop();
  renderOps();

  const stages = langKey() === 'en'
    ? [
        [28, `Resolving ${id} (${source})...`],
        [56, `Downloading installer · SHA-256 check...`],
        [84, `Running silent install via WinProvision Elevator...`],
        [100, `Completed (exit code 0)`]
      ]
    : [
        [28, `Resolvendo ${id} (${source})...`],
        [56, `Baixando instalador · verificação SHA-256...`],
        [84, `Executando instalação silenciosa via Elevator...`],
        [100, `Concluído com sucesso (exit code 0)`]
      ];

  let i = 0;
  const tick = () => {
    const [pct, msg] = stages[i++];
    op.progress = pct;
    op.log = msg;
    if (pct >= 100) {
      op.done = true;
      onDone?.();
      updateSidebarBadges();
      renderMain();
      renderOps();
      return;
    }
    renderOps();
    setTimeout(tick, 420);
  };
  setTimeout(tick, 320);
}

function renderOps() {
  const panel = document.getElementById('sim-ops-panel');
  const list = document.getElementById('sim-ops-list');
  const count = document.getElementById('sim-ops-count');
  const clearBtn = document.getElementById('sim-ops-clear');
  if (!panel || !list) return;

  if (clearBtn) {
    clearBtn.textContent = langKey() === 'en' ? 'Clear completed' : 'Limpar concluídas';
  }

  if (state.ops.length === 0) {
    panel.hidden = true;
    return;
  }
  panel.hidden = false;
  const active = state.ops.filter((o) => !o.done).length;
  if (count) {
    count.textContent = langKey() === 'en'
      ? `Operations queue · ${active} running / ${state.ops.length} total`
      : `Fila de operações · ${active} ativa(s) / ${state.ops.length} total`;
  }

  list.innerHTML = '';
  state.ops.forEach((op) => {
    const card = document.createElement('div');
    card.className = `sim-op-card${op.done ? ' done' : ''}`;
    card.innerHTML = `
      <span class="sim-op-title"></span>
      <span class="sim-op-log"></span>
      <span class="sim-op-status">${op.done ? 'OK' : `${op.progress}%`}</span>
      <div class="sim-op-progress"><span style="width:${op.progress}%"></span></div>
    `;
    card.querySelector('.sim-op-title').textContent = op.label;
    card.querySelector('.sim-op-log').textContent = op.log;
    list.appendChild(card);
  });
}

function updateSidebarBadges() {
  const badge = document.getElementById('sim-updates-badge');
  if (!badge) return;
  const remaining = UPDATES.filter((u) => !state.updatedIds.has(u.id)).length;
  badge.textContent = String(remaining);
  badge.classList.toggle('zero', remaining === 0);
}

function buildProvisionJson() {
  return JSON.stringify({
    schemaVersion: 2,
    metadata: { name: 'WinProvision Custom Profile', author: 'local' },
    appearance: {
      theme: state.prov.theme,
      taskbar: { alignment: state.prov.taskbarAlign }
    },
    system: {
      explorer: { hideFileExtensions: !state.prov.showExtensions },
      powerPlan: state.prov.powerPlan,
      dns: { provider: state.prov.dns },
      appxCleanup: state.prov.removeBloatware ? { preset: 'recommended-safe' } : undefined
    }
  }, null, 2);
}

function buildUnattendXml() {
  const alignVal = state.prov.taskbarAlign === 'Left' ? '0' : '1';
  const extVal = state.prov.showExtensions ? '0' : '1';
  const themeVal = state.prov.theme === 'Dark' ? '0' : '1';
  return `<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend">
  <settings pass="windowsPE">
    <component name="Microsoft-Windows-International-Core-WinPE">
      <UILanguage>pt-BR</UILanguage>
    </component>
  </settings>
  <settings pass="specialize">
    <component name="Microsoft-Windows-Shell-Setup">
      <ComputerName>WP-WORKSTATION</ComputerName>
    </component>
  </settings>
  <settings pass="oobeSystem">
    <component name="Microsoft-Windows-Shell-Setup">
      <FirstLogonCommands>
        <!-- HideFileExt=${extVal} | TaskbarAl=${alignVal} | Theme=${themeVal} -->
        <!-- DNS=${state.prov.dns} | PowerPlan=${state.prov.powerPlan} -->
        <SynchronousCommand wcm:action="add">
          <Order>1</Order>
          <CommandLine>winprovision apply profile.json --phase first-logon</CommandLine>
        </SynchronousCommand>
      </FirstLogonCommands>
    </component>
  </settings>
</unattend>`;
}

function buildOfficeXml() {
  const channel = state.office.product === 'ProPlus2024Volume' ? 'PerpetualVL2024' : 'Current';
  const excluded = OFFICE_APPS.filter((a) => !state.office.apps.has(a.id));
  const exclLines = excluded
    .map((a) => `        <ExcludeApp ID="${escapeXml(a.id)}" />`)
    .join('\n');
  return `<Configuration>
  <Add OfficeClientEdition="${escapeXml(state.office.arch)}" Channel="${channel}">
    <Product ID="${escapeXml(state.office.product)}">
      <Language ID="${escapeXml(state.office.lang)}" />
${exclLines ? `${exclLines}\n` : ''}    </Product>
  </Add>
  <Display Level="None" AcceptEULA="TRUE" />
  <Property Name="PinIconsToTaskbar" Value="FALSE" />
</Configuration>`;
}

function copyText(text, btn) {
  navigator.clipboard?.writeText(text).then(() => {
    const prev = btn.textContent;
    btn.textContent = langKey() === 'en' ? 'Copied!' : 'Copiado!';
    btn.classList.add('copied');
    setTimeout(() => {
      btn.textContent = prev;
      btn.classList.remove('copied');
    }, 1600);
  }).catch(() => {});
}

function renderDiscover(main) {
  const en = langKey() === 'en';
  const filters = ['all', 'winget', 'msstore', 'choco', 'pwsh', 'catalog'];
  const q = state.query.trim().toLowerCase();
  const visible = PACKAGES.filter((p) => {
    const matchSource = state.sourceFilter === 'all' || p.source === state.sourceFilter;
    const matchQ = !q || p.name.toLowerCase().includes(q) || p.id.toLowerCase().includes(q) || p.source.includes(q);
    return matchSource && matchQ;
  });

  main.innerHTML = `
    <div class="sim-page-header">
      <div>
        <h3>${en ? 'Discover' : 'Descobrir'}</h3>
        <p>${en ? 'Parallel search across 7 package providers.' : 'Busca paralela em 7 provedores de pacotes.'}</p>
      </div>
      <div class="sim-filters" id="sim-filters"></div>
    </div>
    <div class="sim-list" id="sim-pkg-list"></div>
  `;

  const filterHost = main.querySelector('#sim-filters');
  filters.forEach((f) => {
    const b = document.createElement('button');
    b.type = 'button';
    b.className = `sim-filter-pill${state.sourceFilter === f ? ' active' : ''}`;
    b.textContent = f === 'all' ? (en ? 'All' : 'Todos') : f;
    b.addEventListener('click', () => {
      state.sourceFilter = f;
      setCliReadout(`winprovision search${state.query ? ` "${state.query}"` : ''} --source ${f}`);
      renderMain();
    });
    filterHost.appendChild(b);
  });

  const list = main.querySelector('#sim-pkg-list');
  if (visible.length === 0) {
    const empty = document.createElement('p');
    empty.style.cssText = 'color: var(--text-tertiary); font-size: 0.9rem; margin: 16px 0;';
    empty.textContent = en ? 'No matching packages in this demo.' : 'Nenhum pacote encontrado nesta demonstração.';
    list.appendChild(empty);
    return;
  }

  visible.forEach((pkg) => {
    const installed = state.installedIds.has(pkg.id);
    const running = state.ops.some((o) => o.id === pkg.id && !o.done);
    const row = document.createElement('div');
    row.className = 'sim-pkg-row';
    row.innerHTML = `
      <div class="sim-pkg-icon" style="background:${pkg.color}">${pkg.abbr}</div>
      <div class="sim-pkg-info">
        <div class="sim-pkg-name"></div>
        <div class="sim-pkg-sub"></div>
      </div>
      <span class="sim-pkg-source">${pkg.source}</span>
      <button type="button" class="sim-action-btn${installed ? ' done' : ''}"></button>
    `;
    row.querySelector('.sim-pkg-name').textContent = pkg.name;
    row.querySelector('.sim-pkg-sub').textContent = `${pkg.id} · v${pkg.ver}`;
    const btn = row.querySelector('.sim-action-btn');
    if (installed) {
      btn.textContent = en ? 'Installed ✓' : 'Instalado ✓';
      btn.disabled = true;
    } else if (running) {
      btn.textContent = en ? 'Queued…' : 'Na fila…';
      btn.disabled = true;
    } else {
      btn.textContent = en ? 'Install' : 'Instalar';
      btn.addEventListener('click', () => {
        setCliReadout(`winprovision install ${pkg.id} --source ${pkg.source} --silent`);
        enqueueOp(pkg.name, pkg.source, pkg.id, () => state.installedIds.add(pkg.id));
        renderMain();
      });
    }
    list.appendChild(row);
  });
}

function renderUpdates(main) {
  const en = langKey() === 'en';
  const remaining = UPDATES.filter((u) => !state.updatedIds.has(u.id));

  main.innerHTML = `
    <div class="sim-page-header">
      <div>
        <h3>${en ? 'Updates' : 'Atualizações'}</h3>
        <p>${en ? 'Release dates, minimum age filter, and installer host verification.' : 'Datas de lançamento, filtro de idade mínima e verificação de host.'}</p>
      </div>
      <button type="button" class="sim-action-btn" id="sim-update-all"></button>
    </div>
    <div class="sim-list" id="sim-updates-list"></div>
  `;

  const allBtn = main.querySelector('#sim-update-all');
  if (remaining.length === 0) {
    allBtn.textContent = en ? 'All up to date ✓' : 'Tudo atualizado ✓';
    allBtn.classList.add('done');
    allBtn.disabled = true;
  } else {
    allBtn.textContent = en ? `Update all (${remaining.length})` : `Atualizar todos (${remaining.length})`;
    allBtn.addEventListener('click', () => {
      setCliReadout('winprovision upgrade --all --silent');
      remaining.forEach((u) => {
        if (!state.ops.some((o) => o.id === u.id && !o.done)) {
          enqueueOp(`${u.name} → ${u.to}`, u.source, u.id, () => state.updatedIds.add(u.id));
        }
      });
      renderMain();
    });
  }

  const list = main.querySelector('#sim-updates-list');
  UPDATES.forEach((u) => {
    const done = state.updatedIds.has(u.id);
    const running = state.ops.some((o) => o.id === u.id && !o.done);
    const row = document.createElement('div');
    row.className = 'sim-pkg-row';
    row.innerHTML = `
      <div class="sim-pkg-icon" style="background:${u.color}">${u.abbr}</div>
      <div class="sim-pkg-info">
        <div class="sim-pkg-name"></div>
        <div class="sim-pkg-sub"><span class="sim-ver-diff">${u.from} → ${u.to}</span> · ${u.date}</div>
      </div>
      <span class="sim-host-ok">${en ? 'Host OK' : 'Host OK'}</span>
      <button type="button" class="sim-action-btn${done ? ' done' : ''}"></button>
    `;
    row.querySelector('.sim-pkg-name').textContent = u.name;
    const btn = row.querySelector('.sim-action-btn');
    if (done) {
      btn.textContent = en ? 'Updated ✓' : 'Atualizado ✓';
      btn.disabled = true;
    } else if (running) {
      btn.textContent = en ? 'Updating…' : 'Atualizando…';
      btn.disabled = true;
    } else {
      btn.textContent = en ? 'Update' : 'Atualizar';
      btn.addEventListener('click', () => {
        setCliReadout(`winprovision upgrade ${u.id} --source ${u.source} --silent`);
        enqueueOp(`${u.name} → ${u.to}`, u.source, u.id, () => state.updatedIds.add(u.id));
        renderMain();
      });
    }
    list.appendChild(row);
  });
}

function renderBundles(main) {
  const en = langKey() === 'en';
  const active = BUNDLES.find((b) => b.id === state.bundleId) || BUNDLES[0];
  const jsonText = JSON.stringify({ format: 'ubundle', name: active.title[en ? 'en' : 'pt-BR'], packages: active.packages }, null, 2);

  main.innerHTML = `
    <div class="sim-page-header">
      <div>
        <h3>${en ? 'Collections (.ubundle)' : 'Coleções (.ubundle)'}</h3>
        <p>${en ? 'Export repeatable stacks or bundle them as offline ZIP archives.' : 'Exporte listas reutilizáveis ou gere pacotes ZIP offline com SHA-256.'}</p>
      </div>
    </div>
    <div class="sim-split">
      <div class="sim-preset-grid" id="sim-bundle-presets"></div>
      <div class="sim-code-pane">
        <div class="sim-code-head">
          <span class="sim-code-tab active">${active.file}</span>
          <button type="button" class="copy-chip" id="sim-copy-code">${en ? 'Copy' : 'Copiar'}</button>
        </div>
        <pre class="sim-code-body"></pre>
      </div>
    </div>
  `;

  const host = main.querySelector('#sim-bundle-presets');
  BUNDLES.forEach((b) => {
    const card = document.createElement('button');
    card.type = 'button';
    card.className = `sim-preset-card${b.id === active.id ? ' active' : ''}`;
    card.innerHTML = '<strong></strong><span></span>';
    card.querySelector('strong').textContent = b.title[en ? 'en' : 'pt-BR'];
    card.querySelector('span').textContent = b.desc[en ? 'en' : 'pt-BR'];
    card.addEventListener('click', () => {
      state.bundleId = b.id;
      setCliReadout(`winprovision offline export ${b.file} ${b.file.replace('.ubundle', '-offline.zip')}`);
      renderMain();
    });
    host.appendChild(card);
  });

  main.querySelector('.sim-code-body').textContent = jsonText;
  main.querySelector('#sim-copy-code').addEventListener('click', (e) => copyText(jsonText, e.currentTarget));
}

function renderProvisioning(main) {
  const en = langKey() === 'en';
  const codeText = state.provTab === 'xml' ? buildUnattendXml() : buildProvisionJson();

  main.innerHTML = `
    <div class="sim-page-header">
      <div>
        <h3>${en ? 'Provisioning (7 Steps)' : 'Provisionamento (7 Etapas)'}</h3>
        <p>${en ? 'Flip any option to generate the declarative v2 profile or autounattend.xml.' : 'Alterne opções para gerar o perfil declarativo v2 ou autounattend.xml.'}</p>
      </div>
    </div>
    <div class="sim-split">
      <div class="sim-controls-col">
        <div class="sim-toggle-row">
          <div class="sim-toggle-label"><strong>${en ? 'Windows Theme' : 'Tema do Windows'}</strong><span>HKCU\\Personalize</span></div>
          <select class="sim-select" id="sim-prov-theme">
            <option value="Dark"${state.prov.theme === 'Dark' ? ' selected' : ''}>Dark</option>
            <option value="Light"${state.prov.theme === 'Light' ? ' selected' : ''}>Light</option>
          </select>
        </div>
        <div class="sim-toggle-row">
          <div class="sim-toggle-label"><strong>${en ? 'Taskbar Alignment' : 'Alinhamento da Barra'}</strong><span>TaskbarAl</span></div>
          <select class="sim-select" id="sim-prov-align">
            <option value="Left"${state.prov.taskbarAlign === 'Left' ? ' selected' : ''}>${en ? 'Left' : 'Esquerda'}</option>
            <option value="Center"${state.prov.taskbarAlign === 'Center' ? ' selected' : ''}>${en ? 'Center' : 'Centro'}</option>
          </select>
        </div>
        <div class="sim-toggle-row">
          <div class="sim-toggle-label"><strong>${en ? 'DNS Provider' : 'Servidor DNS'}</strong><span>profile.system.dns</span></div>
          <select class="sim-select" id="sim-prov-dns">
            <option value="Cloudflare"${state.prov.dns === 'Cloudflare' ? ' selected' : ''}>Cloudflare (1.1.1.1)</option>
            <option value="Google"${state.prov.dns === 'Google' ? ' selected' : ''}>Google (8.8.8.8)</option>
            <option value="Quad9"${state.prov.dns === 'Quad9' ? ' selected' : ''}>Quad9 (9.9.9.9)</option>
          </select>
        </div>
        <label class="sim-toggle-row">
          <div class="sim-toggle-label"><strong>${en ? 'Show file extensions' : 'Mostrar extensões de arquivo'}</strong><span>HideFileExt = 0</span></div>
          <span class="sim-switch"><input type="checkbox" id="sim-prov-ext"${state.prov.showExtensions ? ' checked' : ''}><span class="sim-slider"></span></span>
        </label>
        <label class="sim-toggle-row">
          <div class="sim-toggle-label"><strong>${en ? 'Remove Appx bloatware' : 'Remover bloatware Appx'}</strong><span>${en ? 'Allowlist-protected cleanup' : 'Limpeza protegida por allowlist'}</span></div>
          <span class="sim-switch"><input type="checkbox" id="sim-prov-bloat"${state.prov.removeBloatware ? ' checked' : ''}><span class="sim-slider"></span></span>
        </label>
      </div>
      <div class="sim-code-pane">
        <div class="sim-code-head">
          <div class="sim-code-tabs">
            <button type="button" class="sim-code-tab${state.provTab === 'json' ? ' active' : ''}" data-ptab="json">profile.json</button>
            <button type="button" class="sim-code-tab${state.provTab === 'xml' ? ' active' : ''}" data-ptab="xml">autounattend.xml</button>
          </div>
          <button type="button" class="copy-chip" id="sim-copy-code">${en ? 'Copy' : 'Copiar'}</button>
        </div>
        <pre class="sim-code-body"></pre>
      </div>
    </div>
  `;

  main.querySelector('#sim-prov-theme').addEventListener('change', (e) => {
    state.prov.theme = e.target.value;
    setCliReadout('winprovision apply profile.json --phase first-logon');
    renderMain();
  });
  main.querySelector('#sim-prov-align').addEventListener('change', (e) => {
    state.prov.taskbarAlign = e.target.value;
    setCliReadout('winprovision apply profile.json --dry-run');
    renderMain();
  });
  main.querySelector('#sim-prov-dns').addEventListener('change', (e) => {
    state.prov.dns = e.target.value;
    setCliReadout('winprovision apply profile.json --phase setup-complete');
    renderMain();
  });
  main.querySelector('#sim-prov-ext').addEventListener('change', (e) => {
    state.prov.showExtensions = e.target.checked;
    setCliReadout('winprovision apply profile.json --phase first-logon');
    renderMain();
  });
  main.querySelector('#sim-prov-bloat').addEventListener('change', (e) => {
    state.prov.removeBloatware = e.target.checked;
    setCliReadout('winprovision apply profile.json --phase setup-complete');
    renderMain();
  });

  main.querySelectorAll('[data-ptab]').forEach((b) => {
    b.addEventListener('click', () => {
      state.provTab = b.dataset.ptab;
      setCliReadout(
        state.provTab === 'xml'
          ? 'winprovision unattend generate --preset corporate --out .\\autounattend.xml'
          : 'winprovision apply profile.json --dry-run'
      );
      renderMain();
    });
  });

  main.querySelector('.sim-code-body').textContent = codeText;
  main.querySelector('#sim-copy-code').addEventListener('click', (e) => copyText(codeText, e.currentTarget));
}

function renderOffice(main) {
  const en = langKey() === 'en';
  const xmlText = buildOfficeXml();

  main.innerHTML = `
    <div class="sim-page-header">
      <div>
        <h3>${en ? 'Microsoft Office (ODT)' : 'Microsoft Office (ODT)'}</h3>
        <p>${en ? 'Live validated configuration.xml for official Office Deployment Tool.' : 'configuration.xml validado em tempo real para o ODT oficial da Microsoft.'}</p>
      </div>
    </div>
    <div class="sim-split">
      <div class="sim-controls-col">
        <div class="sim-toggle-row">
          <div class="sim-toggle-label"><strong>${en ? 'Product' : 'Produto'}</strong><span>ProductId</span></div>
          <select class="sim-select" id="sim-off-prod">
            <option value="ProPlus2024Volume"${state.office.product === 'ProPlus2024Volume' ? ' selected' : ''}>Office LTSC 2024</option>
            <option value="O365ProPlusRetail"${state.office.product === 'O365ProPlusRetail' ? ' selected' : ''}>Microsoft 365</option>
          </select>
        </div>
        <div class="sim-toggle-row">
          <div class="sim-toggle-label"><strong>${en ? 'Architecture' : 'Arquitetura'}</strong><span>OfficeClientEdition</span></div>
          <select class="sim-select" id="sim-off-arch">
            <option value="64"${state.office.arch === '64' ? ' selected' : ''}>64-bit</option>
            <option value="32"${state.office.arch === '32' ? ' selected' : ''}>32-bit</option>
          </select>
        </div>
        <div class="sim-toggle-row">
          <div class="sim-toggle-label"><strong>${en ? 'Language' : 'Idioma'}</strong><span>Language ID</span></div>
          <select class="sim-select" id="sim-off-lang">
            <option value="pt-br"${state.office.lang === 'pt-br' ? ' selected' : ''}>Português (pt-br)</option>
            <option value="en-us"${state.office.lang === 'en-us' ? ' selected' : ''}>English (en-us)</option>
          </select>
        </div>
        <div class="sim-app-checks" id="sim-off-apps"></div>
      </div>
      <div class="sim-code-pane">
        <div class="sim-code-head">
          <span class="sim-code-tab active">configuration.xml</span>
          <button type="button" class="copy-chip" id="sim-copy-code">${en ? 'Copy' : 'Copiar'}</button>
        </div>
        <pre class="sim-code-body"></pre>
      </div>
    </div>
  `;

  const syncCli = () => {
    setCliReadout(`winprovision office export-xml --product ${state.office.product} --lang ${state.office.lang} --out .\\configuration.xml`);
  };

  main.querySelector('#sim-off-prod').addEventListener('change', (e) => {
    state.office.product = e.target.value;
    syncCli();
    renderMain();
  });
  main.querySelector('#sim-off-arch').addEventListener('change', (e) => {
    state.office.arch = e.target.value;
    syncCli();
    renderMain();
  });
  main.querySelector('#sim-off-lang').addEventListener('change', (e) => {
    state.office.lang = e.target.value;
    syncCli();
    renderMain();
  });

  const appsHost = main.querySelector('#sim-off-apps');
  OFFICE_APPS.forEach((a) => {
    const lbl = document.createElement('label');
    lbl.className = 'sim-app-check';
    lbl.innerHTML = `<input type="checkbox"${state.office.apps.has(a.id) ? ' checked' : ''}><span>${a.label}</span>`;
    lbl.querySelector('input').addEventListener('change', (e) => {
      if (e.target.checked) state.office.apps.add(a.id);
      else state.office.apps.delete(a.id);
      syncCli();
      renderMain();
    });
    appsHost.appendChild(lbl);
  });

  main.querySelector('.sim-code-body').textContent = xmlText;
  main.querySelector('#sim-copy-code').addEventListener('click', (e) => copyText(xmlText, e.currentTarget));
}

function renderMain() {
  const main = document.getElementById('sim-main');
  if (!main) return;
  if (state.view === 'discover') renderDiscover(main);
  else if (state.view === 'updates') renderUpdates(main);
  else if (state.view === 'bundles') renderBundles(main);
  else if (state.view === 'provisioning') renderProvisioning(main);
  else if (state.view === 'office') renderOffice(main);
}

function updateNavLabels() {
  const en = langKey() === 'en';
  const map = {
    discover: en ? 'Discover' : 'Descobrir',
    updates: en ? 'Updates' : 'Atualizações',
    bundles: en ? 'Collections' : 'Coleções',
    provisioning: en ? 'Provisioning' : 'Provisionamento',
    office: 'Office (ODT)'
  };
  document.querySelectorAll('.sim-nav-btn').forEach((btn) => {
    const lbl = btn.querySelector('.sim-nav-label');
    if (lbl && map[btn.dataset.simView]) lbl.textContent = map[btn.dataset.simView];
  });
  const search = document.getElementById('sim-search');
  if (search) search.placeholder = en ? 'Search packages...' : 'Pesquisar pacotes...';
}

export function initSimulator() {
  const shell = document.getElementById('sim-shell');
  if (!shell) return;

  document.getElementById('sim-hamburger')?.addEventListener('click', () => {
    shell.classList.toggle('sidebar-collapsed');
  });

  document.querySelectorAll('.sim-nav-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.view = btn.dataset.simView;
      document.querySelectorAll('.sim-nav-btn').forEach((b) => b.classList.toggle('active', b === btn));
      if (state.view === 'discover') setCliReadout('winprovision search --source all');
      if (state.view === 'updates') setCliReadout('winprovision updates --source all');
      if (state.view === 'bundles') setCliReadout('winprovision offline export dev-completo.ubundle dev-completo-offline.zip');
      if (state.view === 'provisioning') setCliReadout('winprovision apply profile.json --dry-run');
      if (state.view === 'office') setCliReadout(`winprovision office export-xml --product ${state.office.product} --lang ${state.office.lang} --out .\\configuration.xml`);
      renderMain();
    });
  });

  const search = document.getElementById('sim-search');
  search?.addEventListener('input', (e) => {
    state.query = e.target.value;
    if (state.view !== 'discover') {
      state.view = 'discover';
      document.querySelectorAll('.sim-nav-btn').forEach((b) => b.classList.toggle('active', b.dataset.simView === 'discover'));
    }
    setCliReadout(`winprovision search${state.query ? ` "${state.query}"` : ''} --source ${state.sourceFilter}`);
    renderMain();
  });

  document.getElementById('sim-ops-clear')?.addEventListener('click', () => {
    state.ops = state.ops.filter((o) => !o.done);
    renderOps();
  });

  document.getElementById('sim-cli-copy')?.addEventListener('click', (e) => {
    copyText(state.cliCmd, e.currentTarget);
  });

  document.addEventListener('winprovision:langchange', () => {
    updateNavLabels();
    renderMain();
    renderOps();
  });

  updateNavLabels();
  updateSidebarBadges();
  renderMain();
  renderOps();
  setCliReadout(state.cliCmd);
}
