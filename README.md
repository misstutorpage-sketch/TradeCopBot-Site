# TradeCopBot public site + self-service portal

This folder is intentionally separate from the private `TradeCopBot` repository. Everything here is safe to publish to a public GitHub repo or static host **after** you fill in placeholders and confirm no secrets are present.

## Contents

- `src/TradeCopPortal` — ASP.NET Core app that serves the public site and the self-service API.
- `src/TradeCopPortal/wwwroot` — public landing page, portal, privacy/terms, downloadable user ZIP.
- `DEPLOY.md` — deployment and Google Search Console steps.

## Never publish here

- `tradecop001-private-key.txt`
- `license.json`, `policy.json`
- tokens, setup links, `INTERNET-LINK.txt`
- `OwnerTools`
- trade/trial/security ledgers
- webhook URLs

All of those stay on the operator's private machine/VPS and are passed to the app through environment variables in `DEPLOY.md`.
