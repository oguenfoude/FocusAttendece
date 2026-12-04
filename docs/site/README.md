# FocusPlus public site

Static landing page served by GitHub Pages from `docs/site`. No build step, no CDN, no cookies, no tracking. `.github/workflows/pages.yml` deploys this folder on pushes to `main` that touch `docs/site/**`.

## Updating

- **Translations:** edit the `I18N.ar` and `I18N.fr` objects in `app.js`. Both must keep the same keys; every `data-i18n` / `data-i18n-html` / `data-i18n-aria` attribute in `index.html` must exist in both objects.
- **Version badge:** change `APP_VERSION` in `app.js` (the `data-version` spans are filled from it).
- **Release links:** keep the five `releases/latest/download/...` names in sync with `.github/workflows/release.yml`: `FocusPlus-windows-x64-setup.exe`, `FocusPlus-windows-x64.zip`, `FocusPlus-linux-x64.deb`, `FocusPlus-linux-x64.tar.gz`, `SHA256SUMS.txt`.
- **Icon:** copy `packaging/icon/focusplus-256.png` to `docs/site/assets/focusplus-256.png`. It is not present yet; the header falls back to the `FP` monogram when the file is missing.
- **Content changes:** update feature text only from `README.md` and `docs/SPEC.md`. Do not remove the “coming later” limitations until the features actually ship.

## Local preview

```bash
python3 -m http.server 8099 --directory docs/site
# http://localhost:8099
```

## Checks

```bash
grep -o 'releases/latest/download/[A-Za-z0-9._-]*' docs/site/index.html
grep -n 'dir="rtl"' docs/site/index.html
node -e "const fs=require('fs');const s=fs.readFileSync('docs/site/app.js','utf8');const a=[...s.matchAll(/data-i18n(?:-html|-aria)?=\"([^\"]+)\"/g)];console.log('keys in html:',new Set(a.map(m=>m[1])).size)"
```
