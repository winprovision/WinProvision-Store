// ============================================================================
// WinProvision Store — Demonstração Interativa da CLI (Para TI e Automação)
// Todos os comandos seguem exatamente docs/uso/cli/referencia-cli.md
// ============================================================================

const COMMANDS = [
  {
    id: 'doctor',
    label: 'doctor',
    cmd: 'winprovision doctor',
    hint: {
      'pt-BR': 'Verifica fontes de apps, permissões e integridade SHA-256 das ferramentas.',
      'en': 'Checks app sources, permissions, and SHA-256 integrity of bundled tools.'
    },
    output: {
      'pt-BR': [
        { cls: 'line-accent', text: 'WinProvision Store CLI v2.0.0 (NativeAOT · win-x64)' },
        { cls: 'line-muted', text: '────────────────────────────────────────────────────' },
        { cls: 'line-ok', text: '[OK] WinGet         CLI + API COM disponível' },
        { cls: 'line-ok', text: '[OK] Microsoft Store store.exe operacional' },
        { cls: 'line-ok', text: '[OK] Chocolatey     Detectado e pronto' },
        { cls: 'line-ok', text: '[OK] PowerShell     5.1 e 7 disponíveis' },
        { cls: 'line-ok', text: '[OK] Installer      Fontes locais/HTTPS prontas' },
        { cls: 'line-ok', text: '[OK] Catálogo v3    https://cdn.winprovisionstore.com.br/v3/winget/' },
        { cls: 'line-ok', text: '[OK] Tools/ SHA-256 Todos os binários conferem' },
        { cls: 'line-muted', text: 'Tempo de diagnóstico: 142 ms · Exit code: 0' }
      ],
      'en': [
        { cls: 'line-accent', text: 'WinProvision Store CLI v2.0.0 (NativeAOT · win-x64)' },
        { cls: 'line-muted', text: '────────────────────────────────────────────────────' },
        { cls: 'line-ok', text: '[OK] WinGet         CLI + COM API ready' },
        { cls: 'line-ok', text: '[OK] Microsoft Store store.exe operational' },
        { cls: 'line-ok', text: '[OK] Chocolatey     Detected and ready' },
        { cls: 'line-ok', text: '[OK] PowerShell     5.1 and 7 available' },
        { cls: 'line-ok', text: '[OK] Installer      Local/HTTPS feeds ready' },
        { cls: 'line-ok', text: '[OK] Catalog v3     https://cdn.winprovisionstore.com.br/v3/winget/' },
        { cls: 'line-ok', text: '[OK] Tools/ SHA-256 All binaries verified' },
        { cls: 'line-muted', text: 'Diagnostic time: 142 ms · Exit code: 0' }
      ]
    }
  },
  {
    id: 'install',
    label: 'install',
    cmd: 'winprovision install Git.Git --source winget --scope machine --silent',
    hint: {
      'pt-BR': 'Instala um programa para todos os usuários de forma silenciosa.',
      'en': 'Silently installs a package machine-wide.'
    },
    output: {
      'pt-BR': [
        { cls: 'line-accent', text: '→ Resolvendo Git.Git na fonte winget...' },
        { cls: 'line-muted', text: '  Manifesto verificado · Escopo: machine · Modo: silent' },
        { cls: 'line-muted', text: '  Baixando instalador oficial (64.2 MB)... 100%' },
        { cls: 'line-muted', text: '  Verificando bloqueios de instalador MSI... livre' },
        { cls: 'line-ok', text: '[OK] Git.Git instalado com sucesso (exit code 0)' },
        { cls: 'line-muted', text: '  Duração total: 11.4 s · Sem reinicialização pendente' }
      ],
      'en': [
        { cls: 'line-accent', text: '→ Resolving Git.Git on source winget...' },
        { cls: 'line-muted', text: '  Manifest verified · Scope: machine · Mode: silent' },
        { cls: 'line-muted', text: '  Downloading official installer (64.2 MB)... 100%' },
        { cls: 'line-muted', text: '  Checking MSI installer locks... clear' },
        { cls: 'line-ok', text: '[OK] Git.Git installed successfully (exit code 0)' },
        { cls: 'line-muted', text: '  Total duration: 11.4 s · No reboot required' }
      ]
    }
  },
  {
    id: 'upgrade',
    label: 'upgrade',
    cmd: 'winprovision upgrade --all --silent',
    hint: {
      'pt-BR': 'Atualiza todos os programas elegíveis respeitando suas políticas de segurança.',
      'en': 'Upgrades all eligible apps while honoring your safety rules.'
    },
    output: {
      'pt-BR': [
        { cls: 'line-accent', text: '→ Verificando atualizações em todas as fontes...' },
        { cls: 'line-muted', text: '  4 pacotes elegíveis · 0 bloqueados por política' },
        { cls: 'line-ok', text: '[1/4] 7zip.7zip                  24.08 → 24.09   [OK]' },
        { cls: 'line-ok', text: '[2/4] Git.Git                    2.47.0 → 2.47.1 [OK]' },
        { cls: 'line-ok', text: '[3/4] Microsoft.VisualStudioCode 1.95.2 → 1.96.0 [OK]' },
        { cls: 'line-ok', text: '[4/4] VideoLAN.VLC               3.0.20 → 3.0.21 [OK]' },
        { cls: 'line-accent', text: 'Resumo: 4 atualizados, 0 falhas · Exit code: 0' }
      ],
      'en': [
        { cls: 'line-accent', text: '→ Checking for updates across all sources...' },
        { cls: 'line-muted', text: '  4 eligible packages · 0 held by policy' },
        { cls: 'line-ok', text: '[1/4] 7zip.7zip                  24.08 → 24.09   [OK]' },
        { cls: 'line-ok', text: '[2/4] Git.Git                    2.47.0 → 2.47.1 [OK]' },
        { cls: 'line-ok', text: '[3/4] Microsoft.VisualStudioCode 1.95.2 → 1.96.0 [OK]' },
        { cls: 'line-ok', text: '[4/4] VideoLAN.VLC               3.0.20 → 3.0.21 [OK]' },
        { cls: 'line-accent', text: 'Summary: 4 updated, 0 failed · Exit code: 0' }
      ]
    }
  },
  {
    id: 'offline',
    label: 'offline',
    cmd: 'winprovision offline export estacao.ubundle estacao-offline.zip',
    hint: {
      'pt-BR': 'Empacota os instaladores de uma coleção em um ZIP verificado para instalar sem internet.',
      'en': 'Bundles a collection into a SHA-256 verified ZIP for offline installs.'
    },
    output: {
      'pt-BR': [
        { cls: 'line-accent', text: '→ Lendo coleção estacao.ubundle (6 pacotes)...' },
        { cls: 'line-muted', text: '  [1/6] 7zip.7zip                   (1.6 MB)  SHA-256 OK' },
        { cls: 'line-muted', text: '  [2/6] Git.Git                     (64.2 MB) SHA-256 OK' },
        { cls: 'line-muted', text: '  [3/6] Microsoft.VisualStudioCode  (98.4 MB) SHA-256 OK' },
        { cls: 'line-muted', text: '  [4/6] Microsoft.PowerToys         (284 MB)  SHA-256 OK' },
        { cls: 'line-muted', text: '  [5/6] Mozilla.Firefox             (62.8 MB) SHA-256 OK' },
        { cls: 'line-muted', text: '  [6/6] Notepad++.Notepad++         (4.9 MB)  SHA-256 OK' },
        { cls: 'line-ok', text: '[OK] Pacote gerado: estacao-offline.zip (515.9 MB)' },
        { cls: 'line-muted', text: '  Instale offline com: winprovision offline install estacao-offline.zip --yes' }
      ],
      'en': [
        { cls: 'line-accent', text: '→ Reading collection estacao.ubundle (6 packages)...' },
        { cls: 'line-muted', text: '  [1/6] 7zip.7zip                   (1.6 MB)  SHA-256 OK' },
        { cls: 'line-muted', text: '  [2/6] Git.Git                     (64.2 MB) SHA-256 OK' },
        { cls: 'line-muted', text: '  [3/6] Microsoft.VisualStudioCode  (98.4 MB) SHA-256 OK' },
        { cls: 'line-muted', text: '  [4/6] Microsoft.PowerToys         (284 MB)  SHA-256 OK' },
        { cls: 'line-muted', text: '  [5/6] Mozilla.Firefox             (62.8 MB) SHA-256 OK' },
        { cls: 'line-muted', text: '  [6/6] Notepad++.Notepad++         (4.9 MB)  SHA-256 OK' },
        { cls: 'line-ok', text: '[OK] Bundle created: estacao-offline.zip (515.9 MB)' },
        { cls: 'line-muted', text: '  Install offline with: winprovision offline install estacao-offline.zip --yes' }
      ]
    }
  },
  {
    id: 'unattend',
    label: 'unattend',
    cmd: 'winprovision unattend generate --preset corporate --out .\\autounattend.xml',
    hint: {
      'pt-BR': 'Gera arquivo de resposta oficial para instalação automática do Windows.',
      'en': 'Generates a valid answer file for automated Windows installation.'
    },
    output: {
      'pt-BR': [
        { cls: 'line-accent', text: '→ Gerando autounattend.xml (preset: corporate)...' },
        { cls: 'line-muted', text: '  Etapa 1: windowsPE   (idioma, teclado, disco GPT/EFI)' },
        { cls: 'line-muted', text: '  Etapa 2: specialize  (nome do computador, rede, ajustes)' },
        { cls: 'line-muted', text: '  Etapa 3: oobeSystem  (OOBE limpo, SetupComplete + FirstLogon)' },
        { cls: 'line-ok', text: '[OK] Arquivo salvo em .\\autounattend.xml (validado)' },
        { cls: 'line-warn', text: '  Nota: senhas e chaves não ficam gravadas no perfil JSON.' }
      ],
      'en': [
        { cls: 'line-accent', text: '→ Generating autounattend.xml (preset: corporate)...' },
        { cls: 'line-muted', text: '  Pass 1: windowsPE   (language, keyboard, GPT/EFI disk)' },
        { cls: 'line-muted', text: '  Pass 2: specialize  (PC name, network, system tweaks)' },
        { cls: 'line-muted', text: '  Pass 3: oobeSystem  (clean OOBE, SetupComplete + FirstLogon)' },
        { cls: 'line-ok', text: '[OK] Saved to .\\autounattend.xml (schema validated)' },
        { cls: 'line-warn', text: '  Note: passwords and product keys are never stored in JSON profiles.' }
      ]
    }
  },
  {
    id: 'office',
    label: 'office',
    cmd: 'winprovision office export-xml --product ProPlus2024Volume --lang pt-br --out .\\configuration.xml',
    hint: {
      'pt-BR': 'Exporta configuration.xml pronto para o Office Deployment Tool (ODT).',
      'en': 'Exports a ready-to-use configuration.xml for Office Deployment Tool (ODT).'
    },
    output: {
      'pt-BR': [
        { cls: 'line-accent', text: '→ Gerando configuration.xml para o Office oficial...' },
        { cls: 'line-muted', text: '  <Configuration>' },
        { cls: 'line-muted', text: '    <Add OfficeClientEdition="64" Channel="PerpetualVL2024">' },
        { cls: 'line-muted', text: '      <Product ID="ProPlus2024Volume">' },
        { cls: 'line-muted', text: '        <Language ID="pt-br" />' },
        { cls: 'line-muted', text: '      </Product>' },
        { cls: 'line-muted', text: '    </Add>' },
        { cls: 'line-muted', text: '    <Display Level="None" AcceptEULA="TRUE" />' },
        { cls: 'line-muted', text: '  </Configuration>' },
        { cls: 'line-ok', text: '[OK] XML validado e salvo em .\\configuration.xml' }
      ],
      'en': [
        { cls: 'line-accent', text: '→ Generating configuration.xml for official Microsoft Office...' },
        { cls: 'line-muted', text: '  <Configuration>' },
        { cls: 'line-muted', text: '    <Add OfficeClientEdition="64" Channel="PerpetualVL2024">' },
        { cls: 'line-muted', text: '      <Product ID="ProPlus2024Volume">' },
        { cls: 'line-muted', text: '        <Language ID="pt-br" />' },
        { cls: 'line-muted', text: '      </Product>' },
        { cls: 'line-muted', text: '    </Add>' },
        { cls: 'line-muted', text: '    <Display Level="None" AcceptEULA="TRUE" />' },
        { cls: 'line-muted', text: '  </Configuration>' },
        { cls: 'line-ok', text: '[OK] XML validated and saved to .\\configuration.xml' }
      ]
    }
  },
  {
    id: 'json',
    label: '--json',
    cmd: 'winprovision updates --source all --json',
    hint: {
      'pt-BR': 'Saída JSON estruturada para integrar facilmente em scripts.',
      'en': 'Structured JSON output for easy script integration.'
    },
    output: {
      'pt-BR': [
        { cls: 'line-accent', text: '{' },
        { cls: 'line-muted', text: '  "command": "updates",' },
        { cls: 'line-muted', text: '  "exitCode": 0,' },
        { cls: 'line-ok', text: '  "status": "ok",' },
        { cls: 'line-muted', text: '  "items": [' },
        { cls: 'line-muted', text: '    { "id": "7zip.7zip", "source": "winget", "installed": "24.08", "available": "24.09" },' },
        { cls: 'line-muted', text: '    { "id": "Git.Git", "source": "winget", "installed": "2.47.0", "available": "2.47.1" }' },
        { cls: 'line-muted', text: '  ]' },
        { cls: 'line-accent', text: '}' }
      ],
      'en': [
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
  }
];

let activeId = 'doctor';
let streamTimer = null;

function currentLang() {
  return document.documentElement.lang === 'en' ? 'en' : 'pt-BR';
}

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

  const lines = cmdDef.output[currentLang()] || cmdDef.output['pt-BR'];
  const reduced = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
  if (!animate || reduced) {
    lines.forEach((line) => {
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
    if (idx >= lines.length) {
      cursor.remove();
      return;
    }
    const line = lines[idx++];
    const div = document.createElement('div');
    div.className = line.cls;
    div.textContent = line.text;
    outEl.insertBefore(div, cursor);
    outEl.scrollTop = outEl.scrollHeight;
    streamTimer = setTimeout(step, 85);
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
  const lang = currentLang();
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
      copyBtn.textContent = currentLang() === 'en' ? 'Copied!' : 'Copiado!';
      copyBtn.classList.add('copied');
      setTimeout(() => {
        copyBtn.textContent = prev;
        copyBtn.classList.remove('copied');
      }, 1800);
    } catch { /* noop */ }
  });

  document.addEventListener('winprovision:langchange', () => {
    selectCommand(activeId, false);
  });

  selectCommand('doctor', false);
}
