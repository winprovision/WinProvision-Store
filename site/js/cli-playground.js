// ============================================================================
// WinProvision Store 2.0 — Playground Interativo da CLI NativeAOT
// Todos os comandos seguem exatamente docs/cli.md da v2.0.0
// ============================================================================

const COMMANDS = [
  {
    id: 'doctor',
    label: 'doctor',
    cmd: 'winprovision doctor',
    hint: {
      'pt-BR': 'Diagnostica provedores, elevação, ambiente e integridade SHA-256 de Tools/.',
      'en': 'Diagnoses providers, elevation, environment, and SHA-256 integrity of Tools/.'
    },
    output: [
      { cls: 'line-accent', text: 'WinProvision Store CLI v2.0.0 (NativeAOT · win-x64)' },
      { cls: 'line-muted', text: '────────────────────────────────────────────────────' },
      { cls: 'line-ok', text: '[OK] WinGet         CLI + API COM disponível (v1.9)' },
      { cls: 'line-ok', text: '[OK] Microsoft Store store.exe operacional' },
      { cls: 'line-ok', text: '[OK] Chocolatey     v2.x detectado' },
      { cls: 'line-ok', text: '[OK] PowerShell     5.1 e 7.4 disponíveis' },
      { cls: 'line-ok', text: '[OK] Installer      Fontes locais/HTTPS prontas' },
      { cls: 'line-ok', text: '[OK] Catálogo v3    https://cdn.winprovisionstore.com.br/v3/winget/' },
      { cls: 'line-ok', text: '[OK] Tools/ SHA-256 Todos os binários conferem com ToolPins.cs' },
      { cls: 'line-muted', text: 'Tempo de diagnóstico: 142 ms · Exit code: 0' }
    ]
  },
  {
    id: 'install',
    label: 'install',
    cmd: 'winprovision install Git.Git --source winget --scope machine --silent',
    hint: {
      'pt-BR': 'Instala um pacote em escopo de máquina de forma silenciosa usando WinProvision Elevator.',
      'en': 'Silently installs a machine-scope package via WinProvision Elevator.'
    },
    output: [
      { cls: 'line-accent', text: '→ Resolvendo Git.Git na fonte winget...' },
      { cls: 'line-muted', text: '  Manifesto verificado · Escopo: machine · Modo: silent' },
      { cls: 'line-muted', text: '  Elevação UAC em cache via WinProvision Elevator' },
      { cls: 'line-muted', text: '  Baixando instalador (64.2 MB)... 100%' },
      { cls: 'line-muted', text: '  Verificando mutex Global\\_MSIExecute... livre' },
      { cls: 'line-ok', text: '[OK] Git.Git instalado com sucesso (exit code 0)' },
      { cls: 'line-muted', text: '  Duração total: 11.4 s · Sem reinicialização pendente' }
    ]
  },
  {
    id: 'upgrade',
    label: 'upgrade',
    cmd: 'winprovision upgrade --all --silent',
    hint: {
      'pt-BR': 'Atualiza todos os pacotes elegíveis respeitando regras de idade mínima e mudança de host.',
      'en': 'Upgrades all eligible packages while honoring minimum age and host-change policies.'
    },
    output: [
      { cls: 'line-accent', text: '→ Verificando atualizações em todos os provedores...' },
      { cls: 'line-muted', text: '  4 pacotes elegíveis · 0 bloqueados por política' },
      { cls: 'line-ok', text: '[1/4] 7zip.7zip                  24.08 → 24.09   [OK]' },
      { cls: 'line-ok', text: '[2/4] Git.Git                    2.47.0 → 2.47.1 [OK]' },
      { cls: 'line-ok', text: '[3/4] Microsoft.VisualStudioCode 1.95.2 → 1.96.0 [OK]' },
      { cls: 'line-ok', text: '[4/4] VideoLAN.VLC               3.0.20 → 3.0.21 [OK]' },
      { cls: 'line-accent', text: 'Resumo: 4 atualizados, 0 falhas · Exit code: 0' }
    ]
  },
  {
    id: 'offline',
    label: 'offline',
    cmd: 'winprovision offline export estacao.ubundle estacao-offline.zip',
    hint: {
      'pt-BR': 'Empacota instaladores de uma coleção .ubundle em ZIP autossuficiente com SHA-256.',
      'en': 'Bundles installers from a .ubundle collection into a SHA-256 verified offline ZIP.'
    },
    output: [
      { cls: 'line-accent', text: '→ Lendo coleção estacao.ubundle (6 pacotes)...' },
      { cls: 'line-muted', text: '  [1/6] 7zip.7zip                   (1.6 MB)  SHA-256 ✓' },
      { cls: 'line-muted', text: '  [2/6] Git.Git                     (64.2 MB) SHA-256 ✓' },
      { cls: 'line-muted', text: '  [3/6] Microsoft.VisualStudioCode  (98.4 MB) SHA-256 ✓' },
      { cls: 'line-muted', text: '  [4/6] Microsoft.PowerToys         (284 MB)  SHA-256 ✓' },
      { cls: 'line-muted', text: '  [5/6] Mozilla.Firefox             (62.8 MB) SHA-256 ✓' },
      { cls: 'line-muted', text: '  [6/6] Notepad++.Notepad++         (4.9 MB)  SHA-256 ✓' },
      { cls: 'line-ok', text: '[OK] Pacote gerado: estacao-offline.zip (515.9 MB)' },
      { cls: 'line-muted', text: '  Instale offline com: winprovision offline install estacao-offline.zip --yes' }
    ]
  },
  {
    id: 'unattend',
    label: 'unattend',
    cmd: 'winprovision unattend generate --preset corporate --out .\\autounattend.xml',
    hint: {
      'pt-BR': 'Gera arquivo de resposta oficial cobrindo windowsPE → specialize → oobeSystem.',
      'en': 'Generates a valid answer file covering windowsPE → specialize → oobeSystem.'
    },
    output: [
      { cls: 'line-accent', text: '→ Gerando autounattend.xml (preset: corporate)...' },
      { cls: 'line-muted', text: '  Pass 1: windowsPE   (idioma, teclado, layout GPT/EFI)' },
      { cls: 'line-muted', text: '  Pass 2: specialize  (nome do host, ajustes HKLM, rede)' },
      { cls: 'line-muted', text: '  Pass 3: oobeSystem  (OOBE limpo, SetupComplete + FirstLogon)' },
      { cls: 'line-ok', text: '[OK] Arquivo salvo em .\\autounattend.xml (esquema validado)' },
      { cls: 'line-warn', text: '  Nota: nenhuma senha ou PIDKEY armazenada no perfil JSON v2.' }
    ]
  },
  {
    id: 'office',
    label: 'office',
    cmd: 'winprovision office export-xml --product ProPlus2024Volume --lang pt-br --out .\\configuration.xml',
    hint: {
      'pt-BR': 'Exporta configuration.xml validado para uso com o Office Deployment Tool (ODT).',
      'en': 'Exports a validated configuration.xml for Microsoft Office Deployment Tool (ODT).'
    },
    output: [
      { cls: 'line-accent', text: '→ Gerando configuration.xml via OfficeConfigurationBuilder...' },
      { cls: 'line-muted', text: '  <Configuration>' },
      { cls: 'line-muted', text: '    <Add OfficeClientEdition="64" Channel="PerpetualVL2024">' },
      { cls: 'line-muted', text: '      <Product ID="ProPlus2024Volume">' },
      { cls: 'line-muted', text: '        <Language ID="pt-br" />' },
      { cls: 'line-muted', text: '      </Product>' },
      { cls: 'line-muted', text: '    </Add>' },
      { cls: 'line-muted', text: '    <Display Level="None" AcceptEULA="TRUE" />' },
      { cls: 'line-muted', text: '    <Property Name="PinIconsToTaskbar" Value="FALSE" />' },
      { cls: 'line-muted', text: '  </Configuration>' },
      { cls: 'line-ok', text: '[OK] XML validado e salvo em .\\configuration.xml' }
    ]
  },
  {
    id: 'json',
    label: '--json',
    cmd: 'winprovision updates --source all --json',
    hint: {
      'pt-BR': 'Saída estruturada em linha única (JsonSerializerContext source-generated).',
      'en': 'Single-line structured JSON envelope (source-generated JsonSerializerContext).'
    },
    output: [
      { cls: 'line-accent', text: '{' },
      { cls: 'line-muted', text: '  "command": "updates",' },
      { cls: 'line-muted', text: '  "exitCode": 0,' },
      { cls: 'line-ok', text: '  "status": "ok",' },
      { cls: 'line-muted', text: '  "items": [' },
      { cls: 'line-muted', text: '    { "id": "7zip.7zip", "source": "winget", "installed": "24.08", "available": "24.09" },' },
      { cls: 'line-muted', text: '    { "id": "Git.Git", "source": "winget", "installed": "2.47.0", "available": "2.47.1" }' },
      { cls: 'line-muted', text: '  ]' },
      { cls: 'line-accent', text: '}' }
    ]
  }
];

let activeId = 'doctor';
let streamTimer = null;

function stopStream() {
  if (streamTimer) {
    clearTimeout(streamTimer);
    streamTimer = null;
  }
}

function renderOutput(cmdDef, animate = true) {
  stopStream();
  const outEl = document.getElementById('cli-output');
  if (!outEl) return;
  outEl.innerHTML = '';

  const reduced = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
  if (!animate || reduced) {
    cmdDef.output.forEach((line) => {
      const div = document.createElement('div');
      div.className = line.cls;
      div.textContent = line.text;
      outEl.appendChild(div);
    });
    return;
  }

  let idx = 0;
  const cursor = document.createElement('span');
  cursor.className = 'cursor';
  outEl.appendChild(cursor);

  const step = () => {
    if (idx >= cmdDef.output.length) {
      cursor.remove();
      return;
    }
    const line = cmdDef.output[idx++];
    const div = document.createElement('div');
    div.className = line.cls;
    div.textContent = line.text;
    outEl.insertBefore(div, cursor);
    outEl.scrollTop = outEl.scrollHeight;
    streamTimer = setTimeout(step, 95);
  };
  step();
}

function selectCommand(id, animate = true) {
  const def = COMMANDS.find((c) => c.id === id) || COMMANDS[0];
  activeId = def.id;

  document.querySelectorAll('.cli-tab').forEach((btn) => {
    const isAct = btn.dataset.cliId === def.id;
    btn.classList.toggle('active', isAct);
    btn.setAttribute('aria-selected', String(isAct));
  });

  const codeEl = document.getElementById('cli-active-cmd');
  if (codeEl) codeEl.textContent = def.cmd;

  const hintEl = document.getElementById('cli-hint');
  const lang = document.documentElement.lang === 'en' ? 'en' : 'pt-BR';
  if (hintEl) hintEl.textContent = def.hint[lang] || def.hint['pt-BR'];

  renderOutput(def, animate);
}

export function initCliPlayground() {
  const tabsEl = document.getElementById('cli-tabs');
  if (!tabsEl) return;

  tabsEl.innerHTML = '';
  COMMANDS.forEach((c) => {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'cli-tab';
    btn.dataset.cliId = c.id;
    btn.setAttribute('role', 'tab');
    btn.textContent = c.label;
    btn.addEventListener('click', () => selectCommand(c.id, true));
    tabsEl.appendChild(btn);
  });

  const runBtn = document.getElementById('cli-run-btn');
  runBtn?.addEventListener('click', () => selectCommand(activeId, true));

  const copyBtn = document.getElementById('cli-copy-btn');
  copyBtn?.addEventListener('click', async () => {
    const def = COMMANDS.find((c) => c.id === activeId);
    if (!def) return;
    try {
      await navigator.clipboard.writeText(def.cmd);
      const prev = copyBtn.textContent;
      copyBtn.textContent = document.documentElement.lang === 'en' ? 'Copied!' : 'Copiado!';
      copyBtn.classList.add('copied');
      setTimeout(() => {
        copyBtn.textContent = prev;
        copyBtn.classList.remove('copied');
      }, 1800);
    } catch { /* noop */ }
  });

  document.addEventListener('winprovision:langchange', () => {
    const def = COMMANDS.find((c) => c.id === activeId);
    const hintEl = document.getElementById('cli-hint');
    const lang = document.documentElement.lang === 'en' ? 'en' : 'pt-BR';
    if (def && hintEl) hintEl.textContent = def.hint[lang] || def.hint['pt-BR'];
  });

  selectCommand('doctor', false);
}
