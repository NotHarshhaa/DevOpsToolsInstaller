# DevOps Tools Installer — Static Marketing Website

A fast static marketing website for **DevOps Tools Installer** (native Windows 11 WinUI 3 app). Built with pure HTML5 and CSS3, zero external dependencies, and zero build steps. The look follows Windows 11 (Fluent / WinUI) and shares its palette with the desktop app.

---

## 📁 Folder Structure

```text
web/
├── index.html                   # Homepage (Hero, Tool Wall, How It Works, Features, Principles, Comparison)
├── catalog.html                # Live tool catalog: 113 tools with vendor logos, search/filter, 14 stacks
├── features.html                # Detailed feature showcase with app captures
├── security.html                # 6-stage zero-trust verification pipeline & negative guarantees
├── cli.html                     # Headless CLI command reference & automation examples
├── download.html                # Distribution channels, system requirements, checksum verification
├── faq.html                     # 12-question accordion (safe, zero silent installs, zero telemetry)
├── favicon.svg                  # Site icon
├── robots.txt                   # Search crawler directives and sitemap reference
├── sitemap.xml                  # XML sitemap for SEO discovery
├── README.md                    # This website documentation
└── assets/
    ├── banner.png               # Banner graphic
    ├── catalog.json             # Site payload exported from the signed catalog (tools, stacks, categories)
    ├── css/
    │   └── style.css            # Single stylesheet (tokens, reset, base, layout, components, utilities, pages)
    ├── img/
    │   ├── logo.svg             # Wordmark logo (not used by the pages)
    │   ├── app-icon.png         # App icon used in the header and footer
    │   ├── Homepage-dark.png    # Real app capture — home dashboard, dark theme (hero)
    │   ├── Homepage.png         # Real app capture — home dashboard
    │   ├── Tool-Catalog.png     # Real app capture — tool catalog
    │   ├── Stacks.png           # Real app capture — stacks
    │   ├── Downloads.png        # Real app capture — downloads & deployments
    │   ├── Installed.png        # Real app capture — installed inventory
    │   ├── Profiles&History.png # Real app capture — profiles & history
    │   ├── Doctor.png           # Real app capture — workstation doctor
    │   ├── Custom-tools.png     # Real app capture — custom tools editor
    │   ├── Settings.png         # Real app capture — settings
    │   ├── About.png            # Real app capture — about
    │   └── *.webp               # Generated WebP variants (see below)
    └── logos/                   # Vendor logos (copied from the app's Assets/logos)
```

---

## 🧩 Keeping the site catalog in sync

`catalog.html` and the homepage tool wall render from `web/assets/catalog.json`, which is
**generated from the signed catalog** — never hand-edited. Regenerate it after any catalog
change (the Catalog Refresh Bot workflow does this automatically):

```powershell
pwsh -File catalog/export-site-catalog.ps1
```

The script:

1. Copies every vendor logo from `src/DevOpsToolsInstaller/Assets/logos` into `web/assets/logos`.
2. Writes `web/assets/catalog.json` with the trimmed payload the site needs
   (`id`, `name`, `category`, `version`, `kind`, `description`, `homepage`, `logo`) plus the
   14 curated stacks from `catalog/bundles.json`.

> **Note on logos:** vendor logos keep their brand colours. In dark theme they sit on a light plate
> (`--logo-plate`) so dark marks stay visible; the white ngrok mark is darkened in `style.css`.

---

## 🖼️ Image pipeline (WebP + lazy loading)

The application screenshots are served as **WebP with a PNG fallback**, at two widths, and are
lazy-loaded because they sit below the fold:

```html
<picture>
  <source type="image/webp" srcset="assets/img/Homepage-960.webp 960w, assets/img/Homepage.webp 1920w"
          sizes="(max-width: 768px) 100vw, 520px">
  <img src="assets/img/Homepage.png" alt="…" width="1920" height="1020" loading="lazy" decoding="async">
</picture>
```

- A phone downloads the **960w** variants — about **237 KB** for the whole tour instead of 1.6 MB.
- Desktop (or any 2× display) pulls the 1920w variants; a browser without WebP falls back to PNG.
- `banner.png` is intentionally **not** converted — it is the `og:image` social preview, and
  crawlers expect PNG/JPEG.

Regenerate the variants after replacing a screenshot:

```powershell
pip install pillow
python web/tools/optimize-images.py
```

Captures come from a real machine, so check them for personal paths, account names and keys first.

The script writes `web/assets/img/<name>.webp` (1920w) and `<name>-960.webp` (960w) and prints
the before/after sizes.

---

## ✨ Interactive & motion components

The homepage ships several data-driven, motion-aware components. All of them degrade
gracefully: no JavaScript → the static markup still renders, and `prefers-reduced-motion`
disables every animation (the marquee stops, reveals are shown immediately, counters jump
to their final value).

| Component | Class | Behaviour |
| :--- | :--- | :--- |
| Reading progress | `.page-progress` | Fixed 3px rail that fills as the page scrolls |
| Stats band | `.stats-band` / `.stat` | Count-up numbers triggered by `IntersectionObserver`, values seeded from `assets/catalog.json` |
| Logo marquee | `.marquee` / `.marquee__track` | Endless ticker; the track is duplicated so the `translateX(-50%)` loop is seamless, pauses on hover, fades at both edges |
| Stack Explorer | `.stack-picker` | 14 curated stacks as a tab list; selecting one renders that stack's tools (with logos) from the catalog export |
| Scroll reveal | `.reveal` | Fades content up the first time it enters the viewport |

Reveal targets are marked with the `reveal` class in the markup; the observer adds
`is-visible` once and then stops watching the element.

---

## 🎨 Design System

The site mirrors the desktop app's Windows 11 look. Tokens live at the top of
`assets/css/style.css`; keep them in step with `src/DevOpsToolsInstaller/Themes/Styles.xaml`.
Dark values appear twice (system setting and manual toggle) and must stay identical.

| Token | Light | Dark | Used for |
| :--- | :--- | :--- | :--- |
| `--mica` | `#f3f3f3` | `#202020` | Header, footer, alternate bands |
| `--layer` | `#f9f9f9` | `#272727` | Page content |
| `--surface` | `#ffffff` | `#323232` | Cards |
| `--ink` / `--mute` | `#1b1b1b` / `#5d5d5d` | `#ffffff` / `#c5c5c5` | Primary / secondary text |
| `--accent` | `#c2410c` | `#c4491a` | Primary buttons, selected filters |
| `--accent-text` | `#b43b0b` | `#f48c64` | Links, captions, selection pills |

- **Type:** Segoe UI Variable, sentence-case labels, nothing below 12px. Monospace is for code only.
- **Corners:** 4px on controls and tags, 8px on cards, dialogs and flyouts.
- **Selection:** short accent pill under the current tab, or on the left edge in lists.
- **Components:** `.corner-box` (card), `.card-icon`, `.badge-chip` (tag), `.faq-item` (expander),
  `.callout-box` (info bar), `.band-layer` (alternate band), `.app-window` (framed capture),
  `.pipeline`, `.log-drawer__*`.
- **Theme-aware captures:** wrap each variant in `<picture class="shot-light">` / `<picture class="shot-dark">`.

---

## ➕ How to Add a New Page

To add a new page (e.g., `docs.html`):

1. **Duplicate Page Template**: Copy `faq.html` or `security.html` to `docs.html`.
2. **Update Document Metadata**:
   - Update `<title>` with a unique, descriptive page title.
   - Update `<meta name="description">` and Open Graph (`og:title`, `og:description`, `og:url`).
   - Update `<link rel="canonical" href="https://notharshhaa.github.io/DevOpsToolsInstaller/docs.html">`.
3. **Update Navigation Link**:
   - In `<nav id="site-nav">`, locate the link to the new page.
   - Add `aria-current="page"` to the current page's `<a>` tag:
     ```html
     <li><a href="docs.html" class="nav-link" aria-current="page">Docs</a></li>
     ```
   - Ensure all other navigation links do **not** have `aria-current="page"`.
4. **Update Breadcrumb**:
   - Adjust `<ol class="breadcrumb-list">`:
     ```html
     <li class="breadcrumb-item"><a href="index.html" class="breadcrumb-link">Home</a></li>
     <li class="breadcrumb-item" aria-current="page">Docs</li>
     ```
5. **Add Main Landmark & Content**:
   - Add a single `<h1>` inside the first `<section>`.
   - Start each section with a sentence-case `.micro-label` caption above its heading.
   - Use `.corner-box` for cards and content blocks.
6. **Register in `sitemap.xml`**:
   - Add a new `<url>` entry with appropriate `<changefreq>` and `<priority>`.

---

## 🚀 How to Deploy to GitHub Pages

The repository contains an automated GitHub Actions deployment workflow at `.github/workflows/pages.yml`.

### Minimal GitHub Actions Workflow (`.github/workflows/pages.yml`)

```yaml
name: Deploy Static Website to GitHub Pages

on:
  push:
    branches:
      - master
    paths:
      - '**.html'
      - 'assets/**'
      - 'favicon.svg'
      - 'robots.txt'
      - 'sitemap.xml'
  workflow_dispatch:

permissions:
  contents: read
  pages: write
  id-token: write

concurrency:
  group: 'pages'
  cancel-in-progress: true

jobs:
  deploy:
    environment:
      name: github-pages
      url: ${{ steps.deployment.outputs.page_url }}
    runs-on: ubuntu-latest
    steps:
      - name: Checkout
        uses: actions/checkout@v4

      - name: Setup Pages
        uses: actions/configure-pages@v5

      - name: Upload Pages Artifact
        uses: actions/upload-pages-artifact@v3
        with:
          path: '.'

      - name: Deploy to GitHub Pages
        id: deployment
        uses: actions/deploy-pages@v4
```

### Enabling GitHub Pages in Repository Settings:
1. Open the repository on GitHub: `https://github.com/NotHarshhaa/DevOpsToolsInstaller`.
2. Go to **Settings &rarr; Pages**.
3. Under **Build and deployment &rarr; Source**, select **GitHub Actions**.
4. Pushing to `master` will now automatically deploy the website.
