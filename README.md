# TradeCopBot public site

Public landing and download site for **TradeCopBot 2.6.0**, hosted on DigitalOcean App Platform. The trading engine and MetaTrader 5 bridge stay on the owner's Windows PC; this site only publishes documentation and the customer package.

## Contents

- `src/TradeCopPortal/wwwroot` — indexable static pages, SEO metadata, `robots.txt`, `sitemap.xml`, and the v2.6 user ZIP.
- `app.yaml` — DigitalOcean App Platform static-site spec.
- `tools/Set-SiteUrl.ps1` — replaces `__SITE_BASE_URL__` with the live HTTPS URL before final deploy.
- `DEPLOY.md` — DigitalOcean setup, Google Search Console steps, and safety checklist.
- `src/TradeCopPortal/Program.cs` — self-service portal source retained for a later phase; it is not part of the static deployment.

## Public package

Only `TradeCopBot-2.6.0-user-win-x64.zip` is published. Its SHA-256 is:

```text
e436da51397b67b397bee9cae511cedf29f0a38f5f554492530b1aa6a1800880
```

The owner package, `OwnerTools`, licence tool, signed licence/policy files, tokens, private keys and ledgers are never published here.

## Before final deploy

Replace the placeholder base URL, commit and push:

```powershell
powershell -ExecutionPolicy Bypass -File tools\Set-SiteUrl.ps1 -BaseUrl "https://YOUR-LIVE-URL"
```

Use the exact HTTPS URL DigitalOcean issues, or your own domain once DNS is configured.
