# Deployment — DigitalOcean App Platform

## Chosen stack

| Layer | Choice | Why |
|---|---|---|
| Hosting | DigitalOcean App Platform static site | HTTPS and CDN with no server to maintain |
| Source | `misstutorpage-sketch/TradeCopBot-Site`, branch `main` | Public repo already separated from the private engine |
| Output directory | `src/TradeCopPortal/wwwroot` | Existing static site content |
| Domain | DigitalOcean-generated `*.ondigitalocean.app` first | Works while no custom domain is configured |
| Trading engine | Owner's Windows PC with MT5 desktop | Unchanged; this site does not host trading |

The first goal is Google discoverability: a fast HTTPS page with clear TradeCopBot and Polymorphic AI Bot wording, a verified download, and an indexable sitemap.

---

## 1. Finish DigitalOcean billing privately

In the in-app browser, open the DigitalOcean dashboard and complete **Add a payment method**. Stripe handles card data. Do not paste card details, tokens or passwords into chat.

Continue only when **Billing** no longer shows `ACTION NEEDED`.

---

## 2. Create the static app

In the DigitalOcean control panel:

1. Open **Apps** → **Create App**.
2. Choose **GitHub** and select `misstutorpage-sketch/TradeCopBot-Site`.
3. Branch: `main`.
4. Region: choose the region closest to your users.
5. Resource type: **Static Site**.
6. Name: `tradecopbot-site`.
7. Source directory: `/`.
8. Output directory: `src/TradeCopPortal/wwwroot`.
9. Index document: `index.html`.
10. Error document: `404.html`.
11. Enable automatic deploys on push.
12. Click **Create App** and wait for the first deployment.

An equivalent app spec is in `app.yaml`. If `doctl` is already authenticated locally, `doctl apps create --spec app.yaml` also works. Do not paste a DigitalOcean API token into chat.

Copy the generated HTTPS URL, for example `https://tradecopbot-site-xxxx.ondigitalocean.app`.

---

## 3. Set the live base URL

The site files intentionally contain the placeholder `__SITE_BASE_URL__` until the live URL is known. Replace it:

```powershell
powershell -ExecutionPolicy Bypass -File tools\Set-SiteUrl.ps1 -BaseUrl "https://YOUR-LIVE-URL"
```

Commit and push. Automatic deployment updates canonical tags, Open Graph URLs, structured data, `robots.txt` and `sitemap.xml`:

```powershell
git add -A
git commit -m "Set public site base URL"
git push
```

If you later control a custom domain, add it to the DigitalOcean app, point DNS to DigitalOcean, then rerun the script with the custom HTTPS URL.

---

## 4. Verify the live site

```powershell
curl -I https://YOUR-LIVE-URL/
curl -I https://YOUR-LIVE-URL/features.html
curl -I https://YOUR-LIVE-URL/faq.html
curl -I https://YOUR-LIVE-URL/release-notes.html
curl -I https://YOUR-LIVE-URL/robots.txt
curl -I https://YOUR-LIVE-URL/sitemap.xml
```

Check the download:

```powershell
curl -L -o user-package.zip https://YOUR-LIVE-URL/downloads/TradeCopBot-2.6.0-user-win-x64.zip
certutil -hashfile user-package.zip SHA256
```

Expected hash:

```text
e436da51397b67b397bee9cae511cedf29f0a38f5f554492530b1aa6a1800880
```

---

## 5. Google Search Console

1. Add a **URL-prefix property** for the exact live URL.
2. Verify ownership using the method offered by Google.
3. Submit `https://YOUR-LIVE-URL/sitemap.xml`.
4. Request indexing for `/`, `/features.html`, `/faq.html` and `/release-notes.html`.
5. Search Google for `TradeCopBot`, `TradeCopBot 2.6` and `Polymorphic AI Bot` after indexing has had time to propagate.

Search ranking is not immediate or guaranteed, but the site structure gives Google crawlable pages, metadata and a sitemap.

---

## 6. Portal and payments — later phase

The ASP.NET portal source remains in the repo for self-service licensing, but it is not part of the static site deployment. When it is time to enable it:

- Add a separate App Platform service component.
- Put Paystack, licence tool and signing material in encrypted App Platform environment variables.
- Never commit `license.json`, `policy.json`, private keys, tokens, webhook URLs or ledgers.
- Do not collect MT5 passwords anywhere.
- Confirm legal entity, jurisdiction and contact details before accepting payments.

Paystack, custom DNS/WAF and legal details are currently deferred.

---

## 7. Public-safety checklist

Run from this folder:

```powershell
git grep -n -i -E 'sk_live_|sk_test_|whsec_|private-key|owner-token|INTERNET-LINK|OwnerTools|trades\.jsonl|decisions\.jsonl' -- ':!DEPLOY.md'
```

Expected: no matches outside safety documentation that intentionally says no outcome is guaranteed. Also confirm:

- Only `TradeCopBot-2.6.0-user-win-x64.zip` is in `wwwroot/downloads`.
- No `license.json`, `policy.json`, tokens, private keys or ledgers are present.
- The page text makes no prediction, profit claim or outcome guarantee.
- The $500 Polymorphic AI Bot ceiling is stated consistently.
