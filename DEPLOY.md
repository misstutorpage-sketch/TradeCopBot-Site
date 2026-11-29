# Deployment — tradecop.ai

## Chosen stack

| Layer | Choice | Why |
|---|---|---|
| Domain/DNS/WAF | Cloudflare free plan | HTTPS, DDoS protection, cheap DNS, WAF basics |
| Server | Hetzner Cloud CX22, Ubuntu 24.04 | Around €4–5/month, reliable, predictable |
| Web server | Caddy | Automatic HTTPS certificates |
| App | ASP.NET Core 10, `linux-x64` | Same portal code, low resource use |
| Payments | **Paystack Kenya** | M-PESA STK push + local/international debit/credit cards |
| Broker catalog | HFM, Exness, IC Markets, Paper | Expand after testing |

Paystack is a Stripe company. Stripe's own Kenya page lists Kenya as an "Extended network" and does not list M-PESA, so Paystack is the correct provider for the M-PESA + card requirement.

Paystack Kenya fees: M-PESA 1.5%, local cards 2.9%, international cards 3.8%. No setup or monthly fee. Default price in the portal is **KES 4,900** (`490000` minor units).

---

## 1. Create the Hetzner VPS

I cannot create the server inside your logged-in Hetzner console from this chat. Use your browser at:

```text
https://console.hetzner.com/projects
```

Steps:

1. Select your project.
2. Click **Create resource** / **Servers** → **Create server**.
3. Name: `tradecop-ai`.
4. Location: choose the closest region (Falkenstein or Helsinki are fine).
5. Image: **Ubuntu 24.04**.
6. Server type: **CX22** (2 vCPU, 4 GB RAM, 40 GB SSD).
7. Add your SSH public key. Do **not** paste a private key into Hetzner.
8. Enable public IPv4.
9. Click **Create and buy**.
10. Copy the public IPv4 address. That IP is not secret; send it to me when ready.

---

## 2. Cloudflare DNS

1. In Cloudflare, **Add a site**: `tradecop.ai`. Choose the **Free** plan.
2. Scan existing DNS records, then delete any wrong A/CNAME records for the root.
3. Add:

```text
Type: A
Name: tradecop.ai
IPv4: <YOUR_HETZNER_IP>
Proxy status: DNS only
```

4. Optional:

```text
Type: CNAME
Name: www
Target: tradecop.ai
Proxy status: DNS only
```

5. Keep proxy **DNS only** until Caddy has issued the certificate. After HTTPS works, switch proxy to **Proxied** (orange cloud) and set SSL mode to **Full (strict)**.

---

## 3. VPS bootstrap

SSH into the VPS and run:

```bash
curl -fsSL https://raw.githubusercontent.com/misstutorpage-sketch/TradeCopBot-Site/main/deploy/setup-vps.sh -o setup-vps.sh
bash setup-vps.sh
```

Or copy `deploy/setup-vps.sh` from this folder with `scp`.

The script installs .NET 10 and Caddy, creates `/opt/tradecop/portal` and `/opt/tradecop/private`, and writes the Caddy + systemd configs.

Create the environment file:

```bash
nano /etc/tradecop-portal.env
chmod 600 /etc/tradecop-portal.env
```

Contents:

```ini
PAYSTACK_SECRET_KEY=sk_live_XXXXXXXX
PAYSTACK_WEBHOOK_SECRET=whsec_XXXXXXXX
TRADECOP_PRICE_MINOR=490000
TRADECOP_CURRENCY=KES
TRADECOP_OWNER_TOKEN=YOUR_GLOBAL_OWNER_SECRET
TRADECOP_OWNER_API_TOKEN=YOUR_OWNER_API_SECRET
TRADECOP_LICENSE_TOOL=/opt/tradecop/private/LicenseTool-linux-x64/tradecop001.LicenseTool
TRADECOP_PRIVATE_KEY=/opt/tradecop/private/tradecop001-private-key.txt
Portal__PublicBaseUrl=https://tradecop.ai
Portal__DataPath=/opt/tradecop/portal-data/users.json
Portal__BrokerCatalogPath=/opt/tradecop/portal/BrokerCatalog.json
Portal__UserPackageZip=/opt/tradecop/portal/wwwroot/downloads/TradeCopBot-2.4.0-user-win-x64.zip
```

Use `sk_test_...` and the test `whsec_...` first. Switch to live keys only after a full test payment.

---

## 4. Paystack setup

1. Create/verify a Kenya Paystack business account.
2. In **Preferences / Payment methods**, enable:
   - **Cards** (local and international debit/credit)
   - **Mobile Money / M-PESA**
3. Add your settlement bank or M-PESA payout details.
4. In **Developers → API configuration**, add the webhook URL:

```text
https://tradecop.ai/api/payment/webhook
```

5. Generate the **webhook signing secret** (`whsec_...`) and put it in `/etc/tradecop-portal.env`.
6. Test mode first. Paystack test cards and M-PESA test flow are in the Paystack docs.

The portal calls `POST /transaction/initialize` with `channels: ["mobile_money", "card"]`, currency `KES`, amount `490000`, and metadata containing the user ID. Webhook `charge.success` is verified with `Paystack-Signature` and then re-checked with `GET /transaction/verify/:reference` before activation.

---

## 5. Publish and upload the portal

From Windows, in this folder:

```powershell
dotnet publish src\TradeCopPortal\TradeCopPortal.csproj -c Release -r linux-x64 --self-contained false -o deploy\portal-publish
```

Copy `deploy\portal-publish` to `/opt/tradecop/portal` on the VPS.

Publish the Linux LicenseTool:

```powershell
powershell -ExecutionPolicy Bypass -File deploy\publish-licensetool-linux.ps1
```

Copy `deploy\LicenseTool-linux-x64` and `tradecop001-private-key.txt` into `/opt/tradecop/private` on the VPS. Never commit them.

Then on the VPS:

```bash
chown -R tradecop:tradecop /opt/tradecop
chmod 600 /etc/tradecop-portal.env
systemctl restart tradecopportal
systemctl status tradecopportal
```

---

## 6. Verify

```bash
curl -I https://tradecop.ai/
curl https://tradecop.ai/api/brokers
```

Expected: HTTP `200` and four brokers (paper, HFM, Exness, IC Markets).

Make a small Paystack test payment, confirm `/api/users/{id}/status` returns `paid: true`, then download the package and check `policy.json` reports `PaymentActivated=true`. Do not paste policy files, tokens or webhook URLs into chat.

---

## 7. Cash fallback

For manual cash confirmations:

```powershell
Invoke-RestMethod -Method Post `
  -Uri 'https://tradecop.ai/api/owner/confirm-payment' `
  -Headers @{ 'X-Owner-Api-Token'='YOUR_OWNER_API_SECRET' } `
  -ContentType 'application/json' `
  -Body '{ "userId": "USER-XXXXXXXX" }'
```

---

## 8. Google

1. Confirm HTTPS works with and without `www`.
2. Enable Cloudflare proxy + Full (strict) after Caddy certificate is active.
3. Submit `https://tradecop.ai/sitemap.xml` in Google Search Console.
4. Confirm no `example.com` references remain.
5. Confirm the legal entity, jurisdiction and contact details in the privacy and terms pages before public launch. Broker setup guidance is at `/brokers.html` and is linked from the landing page and sitemap.

---

## 9. Broker notes

- HFM uses the tested `hfm-demo` profile.
- Exness and IC Markets use `mt5-custom` until their exact MT5 server names, symbol suffixes and contract sizes are verified per account. Example servers and suffixes are documented at `/brokers.html` but must be confirmed in the user's own terminal.
- Do not ask users for MT5 passwords anywhere.

---

## 10. Public repo safety

Before creating the public GitHub repo, confirm these are absent:

- `tradecop001-private-key.txt`, `*.key`, `*private-key*.txt`
- `license.json`, `policy.json`
- tokens, setup links, `INTERNET-LINK.txt`
- `OwnerTools`
- `deploy/LicenseTool-linux-x64/`
- trade/trial/security/decision ledgers
- real API keys or webhook secrets

A simple check from this folder:

```powershell
git grep -n -i -E 'sk_live_|sk_test_|whsec_|private-key|owner-token|INTERNET-LINK|OwnerTools|trades\.jsonl|decisions\.jsonl'
```
