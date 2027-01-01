/* DevOps Tools Installer — Shared Website UI Script
 * Zero dependencies: theme persistence, mobile nav dismissal, copy buttons,
 * toast feedback, and global Ctrl+K command palette with catalog search. */
(() => {
  const rootEl = document.documentElement;

  const isDarkActive = () =>
    rootEl.getAttribute('data-theme') === 'dark' ||
    (!rootEl.getAttribute('data-theme') &&
      window.matchMedia('(prefers-color-scheme: dark)').matches);

  const syncThemeButton = (btn) => {
    if (!btn) return;
    const dark = isDarkActive();
    btn.setAttribute('aria-pressed', String(dark));
    btn.title = dark ? 'Switch to Light theme' : 'Switch to Dark theme';
  };

  // Theme toggle (initial attribute is restored pre-paint in <head>)
  const themeBtn = document.getElementById('theme-toggle');
  syncThemeButton(themeBtn);
  if (themeBtn) {
    themeBtn.addEventListener('click', () => {
      const next = isDarkActive() ? 'light' : 'dark';
      rootEl.setAttribute('data-theme', next);
      try { localStorage.setItem('theme', next); } catch (_) {}
      syncThemeButton(themeBtn);
    });
  }

  // Mobile navigation toggle + Escape / outside-click / link dismissal
  const navBtn = document.getElementById('nav-toggle');
  const navMenu = document.getElementById('site-nav');
  const closeNav = () => {
    if (!navBtn || !navMenu || !navMenu.classList.contains('is-open')) return;
    navMenu.classList.remove('is-open');
    navBtn.setAttribute('aria-expanded', 'false');
  };

  if (navBtn && navMenu) {
    navBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      const isOpen = navMenu.classList.toggle('is-open');
      navBtn.setAttribute('aria-expanded', String(isOpen));
    });
    navMenu.querySelectorAll('a').forEach((link) => {
      link.addEventListener('click', closeNav);
    });
    document.addEventListener('click', (e) => {
      if (!navMenu.contains(e.target) && e.target !== navBtn) closeNav();
    });
  }

  // Toast helper
  let toastEl = null;
  let toastTimer = null;
  window.dtiToast = (message) => {
    if (!toastEl) {
      toastEl = document.createElement('div');
      toastEl.className = 'site-toast';
      toastEl.setAttribute('role', 'status');
      toastEl.setAttribute('aria-live', 'polite');
      document.body.appendChild(toastEl);
    }
    toastEl.textContent = message;
    toastEl.classList.add('is-visible');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toastEl.classList.remove('is-visible'), 2200);
  };

  // Copy buttons across code blocks
  window.dtiCopyText = async (text, feedbackLabel) => {
    try {
      await navigator.clipboard.writeText(text);
      window.dtiToast(feedbackLabel || 'Copied to clipboard');
      return true;
    } catch (_) {
      return false;
    }
  };

  document.addEventListener('click', (e) => {
    const btn = e.target.closest('.copy-btn');
    if (!btn) return;
    const block = btn.closest('.code-block');
    const codeEl = block && block.querySelector('.code-content');
    if (!codeEl) return;
    window.dtiCopyText(codeEl.textContent.trim(), 'Command copied to clipboard').then((ok) => {
      if (!ok) return;
      const old = btn.textContent;
      btn.textContent = 'Copied';
      btn.classList.add('is-copied');
      setTimeout(() => {
        btn.textContent = old;
        btn.classList.remove('is-copied');
      }, 1700);
    });
  });

  // ── Global Ctrl+K Command Palette ─────────────────────────────────────
  const baseCommands = [
    { title: 'Browse Tool Catalog (113 tools)', cat: 'Page', hint: 'catalog.html', run: () => { location.href = 'catalog.html'; } },
    { title: 'Explore Features & Architecture', cat: 'Page', hint: 'features.html', run: () => { location.href = 'features.html'; } },
    { title: 'Inspect 6-Stage Security Pipeline', cat: 'Page', hint: 'security.html', run: () => { location.href = 'security.html'; } },
    { title: 'Headless CLI & Command Composer', cat: 'Page', hint: 'cli.html', run: () => { location.href = 'cli.html'; } },
    { title: 'Download DevOps Tools Installer (v3.1.5)', cat: 'Action', hint: 'download.html', run: () => { location.href = 'download.html'; } },
    { title: 'Frequently Asked Questions', cat: 'Page', hint: 'faq.html', run: () => { location.href = 'faq.html'; } },
    { title: 'Copy WinGet Install Command', cat: 'Command', hint: 'winget', run: () => window.dtiCopyText('winget install NotHarshhaa.DevOpsToolsInstaller', 'Copied WinGet command') },
    { title: 'Copy Kubernetes Stack CLI Install', cat: 'Command', hint: '--install-bundle', run: () => window.dtiCopyText('.\\DevOpsToolsInstaller.exe --install-bundle k8s-starter', 'Copied stack CLI command') },
    { title: 'Copy Workstation Doctor Check', cat: 'Command', hint: '--path-doctor', run: () => window.dtiCopyText('.\\DevOpsToolsInstaller.exe --path-doctor', 'Copied PATH Doctor command') },
    { title: 'Switch Theme (Dark / Light)', cat: 'UI', hint: 'theme', run: () => themeBtn && themeBtn.click() }
  ];

  let catalogItems = null;
  let paletteBackdrop = null;
  let paletteInput = null;
  let paletteList = null;
  let activeIdx = 0;
  let filtered = [];

  const ensureCatalogLoaded = async () => {
    if (catalogItems !== null) return;
    try {
      const res = await fetch('assets/catalog.json');
      if (!res.ok) { catalogItems = []; return; }
      const data = await res.json();
      catalogItems = (data.tools || []).map((t) => ({
        title: `${t.name} (v${t.version})`,
        cat: t.category || 'Tool',
        hint: `--install ${t.id}`,
        searchText: `${t.name} ${t.id} ${t.category} ${t.description || ''}`.toLowerCase(),
        run: () => { location.href = `catalog.html#${encodeURIComponent(t.id)}`; }
      }));
    } catch (_) {
      catalogItems = [];
    }
  };

  const escapeHtml = (s) => String(s || '').replace(/[&<>"']/g, (c) =>
    ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c])
  );

  const renderPaletteItems = () => {
    if (!paletteList) return;
    const q = (paletteInput.value || '').trim().toLowerCase();
    const pool = catalogItems ? [...baseCommands, ...catalogItems] : baseCommands;
    filtered = pool.filter((item) => {
      if (!q) return true;
      const hay = item.searchText || `${item.title} ${item.cat} ${item.hint}`.toLowerCase();
      return hay.includes(q);
    }).slice(0, q ? 12 : 8);

    if (activeIdx >= filtered.length) activeIdx = 0;

    if (!filtered.length) {
      paletteList.innerHTML = '<div class="cmd-empty">No matching pages, commands, or catalog tools.</div>';
      return;
    }

    paletteList.innerHTML = filtered.map((item, idx) => `
      <button type="button" class="cmd-item ${idx === activeIdx ? 'is-selected' : ''}" data-idx="${idx}">
        <span class="cmd-item__title">${escapeHtml(item.title)}</span>
        <span class="cmd-item__meta">
          <span class="cmd-item__hint">${escapeHtml(item.hint)}</span>
          <span class="cmd-item__cat">${escapeHtml(item.cat)}</span>
        </span>
      </button>
    `).join('');

    paletteList.querySelectorAll('.cmd-item').forEach((btn) => {
      btn.addEventListener('click', () => {
        const chosen = filtered[Number(btn.dataset.idx)];
        closePalette();
        if (chosen) chosen.run();
      });
    });
  };

  const openPalette = async () => {
    if (!paletteBackdrop) {
      paletteBackdrop = document.createElement('div');
      paletteBackdrop.className = 'cmd-backdrop';
      paletteBackdrop.setAttribute('role', 'dialog');
      paletteBackdrop.setAttribute('aria-modal', 'true');
      paletteBackdrop.setAttribute('aria-label', 'Command Palette');
      paletteBackdrop.innerHTML = `
        <div class="cmd-dialog">
          <div class="cmd-input-row">
            <svg class="icon" viewBox="0 0 20 20" aria-hidden="true"><circle cx="8.5" cy="8.5" r="5"/><path d="M12.2 12.2 17 17"/></svg>
            <input id="cmd-palette-input" type="search" class="cmd-input" placeholder="Jump to page, CLI flag, or tool…" autocomplete="off">
            <button type="button" class="cmd-close" aria-label="Close command palette">Esc</button>
          </div>
          <div id="cmd-palette-list" class="cmd-list" role="listbox"></div>
          <div class="cmd-foot">
            <span>↑↓ Navigate</span>
            <span>↵ Open</span>
            <span>Esc Close</span>
          </div>
        </div>
      `;
      document.body.appendChild(paletteBackdrop);
      paletteInput = document.getElementById('cmd-palette-input');
      paletteList = document.getElementById('cmd-palette-list');

      paletteBackdrop.addEventListener('click', (e) => {
        if (e.target === paletteBackdrop) closePalette();
      });
      paletteBackdrop.querySelector('.cmd-close').addEventListener('click', closePalette);
      paletteInput.addEventListener('input', () => {
        activeIdx = 0;
        renderPaletteItems();
      });
      paletteInput.addEventListener('keydown', (e) => {
        if (e.key === 'ArrowDown' && filtered.length) {
          e.preventDefault();
          activeIdx = (activeIdx + 1) % filtered.length;
          renderPaletteItems();
        } else if (e.key === 'ArrowUp' && filtered.length) {
          e.preventDefault();
          activeIdx = (activeIdx - 1 + filtered.length) % filtered.length;
          renderPaletteItems();
        } else if (e.key === 'Enter' && filtered[activeIdx]) {
          e.preventDefault();
          const chosen = filtered[activeIdx];
          closePalette();
          chosen.run();
        }
      });
    }

    paletteBackdrop.classList.add('is-open');
    paletteInput.value = '';
    activeIdx = 0;
    renderPaletteItems();
    requestAnimationFrame(() => paletteInput.focus());
    await ensureCatalogLoaded();
    renderPaletteItems();
  };

  const closePalette = () => {
    if (paletteBackdrop) paletteBackdrop.classList.remove('is-open');
  };

  const cmdTrigger = document.getElementById('cmd-palette-btn');
  if (cmdTrigger) {
    cmdTrigger.addEventListener('click', openPalette);
  }

  document.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
      e.preventDefault();
      if (paletteBackdrop && paletteBackdrop.classList.contains('is-open')) closePalette();
      else openPalette();
    } else if (e.key === 'Escape') {
      closePalette();
      closeNav();
    }
  });
})();
