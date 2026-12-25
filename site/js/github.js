// ============================================================================
// WinProvision Store 2.0 — Integração resiliente com a API pública do GitHub
// ============================================================================

const REPO = 'winprovision/WinProvision-Store';
const CACHE_KEY = 'wp-gh-meta-v2';
const CACHE_TTL_MS = 15 * 60 * 1000;
const FALLBACK_RELEASES_URL = `https://github.com/${REPO}/releases`;

function formatBytes(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return '';
  const mb = bytes / (1024 * 1024);
  return `${mb.toFixed(1)} MB`;
}

function readCache() {
  try {
    const raw = sessionStorage.getItem(CACHE_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw);
    if (!parsed || Date.now() - parsed.ts > CACHE_TTL_MS) return null;
    return parsed.data;
  } catch {
    return null;
  }
}

function writeCache(data) {
  try {
    sessionStorage.setItem(CACHE_KEY, JSON.stringify({ ts: Date.now(), data }));
  } catch { /* noop */ }
}

async function fetchGitHubMeta() {
  const cached = readCache();
  if (cached) return cached;

  const data = { stars: null, release: null };

  try {
    const repoRes = await fetch(`https://api.github.com/repos/${REPO}`, {
      headers: { Accept: 'application/vnd.github+json' }
    });
    if (repoRes.ok) {
      const repoJson = await repoRes.json();
      if (typeof repoJson.stargazers_count === 'number') {
        data.stars = repoJson.stargazers_count;
      }
    }
  } catch {
    // Sem rede ou bloqueio de API: mantém fallback silenciosamente
  }

  try {
    const relRes = await fetch(`https://api.github.com/repos/${REPO}/releases/latest`, {
      headers: { Accept: 'application/vnd.github+json' }
    });
    // Enquanto v2.0.0 não estiver publicada, /releases/latest retorna 404 — esperado.
    if (relRes.ok) {
      const relJson = await relRes.json();
      const assets = Array.isArray(relJson.assets) ? relJson.assets : [];
      const msi = assets.find((a) => typeof a.name === 'string' && a.name.toLowerCase().endsWith('.msi'));
      const shaAsset = assets.find((a) => typeof a.name === 'string' && a.name.toLowerCase().endsWith('.sha256'));

      let sha256 = null;
      if (msi && typeof msi.digest === 'string' && msi.digest.startsWith('sha256:')) {
        sha256 = msi.digest.slice('sha256:'.length);
      }

      data.release = {
        tag: relJson.tag_name || 'v2.0.0',
        url: relJson.html_url || FALLBACK_RELEASES_URL,
        msiUrl: msi?.browser_download_url || null,
        msiName: msi?.name || null,
        msiSize: msi?.size ? formatBytes(msi.size) : '',
        shaUrl: shaAsset?.browser_download_url || null,
        sha256
      };
    }
  } catch {
    // Mantém fallback para /releases sem poluir o console
  }

  writeCache(data);
  return data;
}

function updateUI(meta) {
  // Estrelas no header
  const starEl = document.getElementById('gh-star-count');
  if (starEl && typeof meta.stars === 'number') {
    starEl.textContent = meta.stars >= 1000
      ? `${(meta.stars / 1000).toFixed(1)}k`
      : String(meta.stars);
    starEl.hidden = false;
  }

  const release = meta.release;
  const targetUrl = release?.msiUrl || release?.url || FALLBACK_RELEASES_URL;

  document.querySelectorAll('[data-download-link]').forEach((link) => {
    link.setAttribute('href', targetUrl);
    if (release?.msiUrl) {
      link.setAttribute('rel', 'noopener');
      link.setAttribute('data-has-msi', 'true');
    }
  });

  const versionBadge = document.getElementById('header-version');
  if (versionBadge && release?.tag) {
    versionBadge.textContent = release.tag.startsWith('v') ? release.tag : `v${release.tag}`;
  }

  const releaseInfo = document.getElementById('release-hash-wrap');
  const releaseInfoText = document.getElementById('release-hash-text');
  const releaseCopyBtn = document.getElementById('release-hash-copy');
  const releaseNote = document.getElementById('release-note');

  if (release?.msiUrl) {
    if (releaseNote) releaseNote.hidden = true;
    if (releaseInfo && releaseInfoText) {
      const shortSha = release.sha256 ? ` · SHA-256: ${release.sha256.slice(0, 16)}…` : '';
      const sizePart = release.msiSize ? ` (${release.msiSize})` : '';
      releaseInfoText.textContent = `${release.msiName}${sizePart}${shortSha}`;
      releaseInfo.hidden = false;
      if (releaseCopyBtn && release.sha256) {
        releaseCopyBtn.hidden = false;
        releaseCopyBtn.dataset.copyValue = release.sha256;
      }
    }
  } else if (releaseNote) {
    releaseNote.hidden = false;
  }
}

export function initGitHub() {
  fetchGitHubMeta().then(updateUI);
}
