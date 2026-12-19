# Putting AccAI Web on a public server

This guide takes a fresh Linux server to a running AccAI Web at `https://your-domain`, with HTTPS, daily backups
and updates. It takes about half an hour.

## What you need first

| Thing | Why | Notes |
| --- | --- | --- |
| A Linux server (VPS) | Runs the app and the database | 2 CPU, 4 GB RAM, 40 GB disk is plenty to start. Pick a data centre in the EU (GDPR). Ubuntu 24.04. |
| A domain name | The address offices open | Point an `A` record (and `AAAA` for IPv6) at the server's IP. |
| A Cloudflare account (free) | The AI assistant, with no cost up to the free daily quota | See [AI assistant](#ai-assistant-cloudflare-workers-ai) below. Without it the assistant needs an Anthropic key. |
| An Anthropic API key (optional) | Claude instead of the free model, only if Cloudflare is not set up | From console.anthropic.com. Offices can also enter their own key on the *Офис и потребители* page. |
| Your details as the operator | Shown in the privacy policy and terms | Company or person name, e-mail, address, hosting provider. Have the texts checked by a lawyer before launch. |

## 1. Install Docker

```sh
curl -fsSL https://get.docker.com | sh
```

## 2. Get the code and fill in the settings

```sh
git clone https://github.com/marinmanev/AccAIWeB.git /opt/accai
cd /opt/accai
cp .env.example .env
nano .env
```

In `.env` set at least `POSTGRES_PASSWORD` (a long random string: `openssl rand -base64 32`) and the four `LEGAL_*`
lines. `.env` holds secrets: never commit it.

## 3. Start it

There are two ways to run HTTPS. Pick one.

**A. Everything in Docker (simplest).** Set `DOMAIN` in `.env` to your domain (for example `accai.example.bg`), then:

```sh
docker compose --profile https up -d --build
docker compose ps          # db and web "healthy", caddy "running", after a minute
```

The `caddy` service gets and renews the Let's Encrypt certificate by itself and forwards to the app. Its settings
are in `deploy/Caddyfile`. Skip step 4.

**B. Your own HTTPS proxy on the server.** Leave `DOMAIN` empty and start only the app and the database:

```sh
docker compose up -d --build
docker compose ps          # both services "healthy" after a minute
curl http://127.0.0.1:8080/health
```

Then do step 4.

Either way the database is created and migrated on first start, and the app itself listens only on
`127.0.0.1:8080`.

## 4. HTTPS with Caddy on the server (only for option B)

Caddy gets and renews the Let's Encrypt certificate by itself. Any other proxy (nginx, Traefik, the hosting
provider's load balancer) works too, as long as it supports WebSockets and sends `X-Forwarded-For` and
`X-Forwarded-Proto`.

```sh
apt install -y caddy
cat > /etc/caddy/Caddyfile <<'CADDY'
your-domain.bg {
    encode gzip
    reverse_proxy 127.0.0.1:8080
    header Strict-Transport-Security "max-age=31536000; includeSubDomains"
}
CADDY
systemctl reload caddy
```

Open `https://your-domain.bg/account/signup` and register the first office.

Keep ports 80 and 443 open and **nothing else** except SSH. The app trusts the `X-Forwarded-For` header for its
sign-in limits, so it must only be reachable through the proxy.

## 5. Backups

Everything worth keeping is in two places:

- the PostgreSQL database (all offices, companies and books);
- the `accai_keys` volume, which encrypts sign-in cookies and the offices' own AI keys. Without it, users have to sign in
  again and offices have to re-enter their AI key; no accounting data is lost.

A nightly dump, kept for 30 days:

```sh
mkdir -p /opt/accai-backups
cat > /etc/cron.daily/accai-backup <<'SH'
#!/bin/sh
set -e
cd /opt/accai
f=/opt/accai-backups/accai-$(date +%F).sql.gz
docker compose exec -T db pg_dump -U accai accai | gzip > "$f"
docker run --rm -v accai_keys:/k -v /opt/accai-backups:/b busybox tar czf /b/keys-$(date +%F).tgz -C /k .
find /opt/accai-backups -mtime +30 -delete
SH
chmod +x /etc/cron.daily/accai-backup
```

Copy `/opt/accai-backups` off the server too (another provider's storage box or S3 bucket). A backup on the same
disk doesn't survive losing the server.

The volumes are always called `accai_db`, `accai_keys` and `accai_nap` (the Compose project is named `accai`),
whatever folder the code is in.

To restore: `gunzip -c accai-DATE.sql.gz | docker compose exec -T db psql -U accai accai` on an empty database.

Each office can also download all its own data at any time (*Офис и потребители → Изтегли всички данни*): one
`.accai` file per company that the desktop program opens.

## 6. Updates

```sh
cd /opt/accai
git pull
docker compose up -d --build        # add --profile https if you use option A
```

Database migrations run by themselves when the new version starts. Take a backup first.

## 7. SAF-T schema

SAF-T files are checked against NAP's XSD schema. The app has a built-in copy (v1.0.3). When NAP publishes a newer
one on nra.bg, save it as `BG_SAFT_Schema.xsd` in the `nap` volume and every office uses it:

```sh
docker compose cp BG_SAFT_Schema.xsd web:/data/nap/BG_SAFT_Schema.xsd
```

## AI assistant (Cloudflare Workers AI)

The assistant runs on Cloudflare Workers AI by default, with the model `@cf/zai-org/glm-4.7-flash` through the
OpenAI-compatible endpoint `https://api.cloudflare.com/client/v4/accounts/{ACCOUNT_ID}/ai/v1/chat/completions`.
The Workers Free plan includes 10,000 Neurons a day for the whole account; past that, requests fail until 00:00 UTC
(the Workers Paid plan bills the extra instead).

1. In the Cloudflare dashboard, copy your **Account ID** (on the account home page or under Workers & Pages).
2. Create an API token with the **Workers AI** template (*Workers AI → Use REST API → Create a Workers AI API Token*).
   A custom token needs both **Workers AI - Read** and **Workers AI - Edit**.
3. Put both in `.env` on the server, then `docker compose up -d`:

   ```sh
   CLOUDFLARE_ACCOUNT_ID=...
   CLOUDFLARE_API_TOKEN=...
   ```

The id and token stay on the server: they are not in `appsettings.json`, not in the repository, and never sent to the
browser. Each office is limited to `Assistant__DailyMessagesPerOffice` messages a day, so one office can't use up the
shared quota. An office that enters its own Anthropic key uses Claude instead, with no daily limit.
Full guide: [AI_ASSISTANT_SETUP.md](../AI_ASSISTANT_SETUP.md).

## Trying it on your own computer

With Docker Desktop (Windows or Mac) or Docker on Linux, in the code's folder:

```sh
cp .env.example .env        # set POSTGRES_PASSWORD to anything
docker compose up -d --build
```

Open `http://127.0.0.1:8080/account/signup`. To try the HTTPS setup too, run
`docker compose --profile https up -d` with `DOMAIN` left empty and open `https://localhost`: Caddy uses a
self-signed certificate, so the browser warns once. `docker compose down` stops it; add `-v` to delete the data.

## Settings

All settings can be given in `.env` (see `docker-compose.yml`) or as environment variables with `__` between the
parts, for example `Assistant__DailyMessagesPerOffice=50`.

| Setting | Default | What it does |
| --- | --- | --- |
| `DOMAIN` (in `.env` only) | empty (`localhost`) | The address Caddy serves with the `https` profile |
| `ConnectionStrings__AccAI` | set by compose | PostgreSQL connection |
| `Database__Provider` | `Postgres` in the image | `Sqlite` for a single-file trial |
| `SignUp__Enabled` | `true` | `false` closes public sign-up; existing offices keep working |
| `CloudflareAI__AccountId` | empty | Cloudflare account id for Workers AI (secret: keep it in `.env`) |
| `CloudflareAI__ApiToken` | empty | Cloudflare API token with the Workers AI permission (secret: keep it in `.env`) |
| `CloudflareAI__Enabled` | `true` | `false` turns the free model off |
| `CloudflareAI__Model` | `@cf/zai-org/glm-4.7-flash` | Workers AI model; it must support function calling |
| `CloudflareAI__TimeoutSeconds` | `90` | Time limit for one call to Cloudflare |
| `CloudflareAI__MaxRetries` | `2` | Retries after a rate limit, a 5xx or a dropped connection |
| `CloudflareAI__MaxOutputTokens` | `8192` | Longest answer, reasoning included |
| `CloudflareAI__RequestsPerMinute` | `30` | Calls to Cloudflare per minute from the whole server; `0` for no limit |
| `Assistant__ApiKey` | empty | Server's Anthropic key, used only when Cloudflare is not set up |
| `Assistant__DailyMessagesPerOffice` | `30` | Limit per office per day on the server's model (Cloudflare or Anthropic) |
| `Assistant__DailyMessagesTotal` | `300` | Limit for the whole server per day |
| `CloudflareAI__DailyNeuronBudget` | `9000` | Estimated Neurons the whole server may use per UTC day (below the free 10,000) |
| `CloudflareAI__DailyNeuronsPerOffice` | `2000` | Estimated Neurons one office may use per UTC day |
| `Assistant__KnowledgePath` | empty | Folder with the assistant's help (Markdown); empty uses the built-in copy |
| `Assistant__UsageFile` | `<keys>/assistant-usage.json` | Where today's AI usage is kept across restarts |
| `Legal__Operator`, `__Email`, `__Address`, `__Hosting` | empty | Shown on `/legal/privacy` and `/legal/terms` |
| `DataProtection__KeysPath` | `/data/keys` | Where the encryption keys are kept |
| `Saft__SchemaFolder` | `/data/nap` | NAP's SAF-T XSD files |

## Security in place

- Passwords hashed with PBKDF2; at least 8 characters.
- Sign-in and sign-up limited to 10 tries per 5 minutes per IP address, and an e-mail address is locked for
  15 minutes after 5 wrong passwords.
- Every office is walled off in the database layer: queries only see its own rows, and writes into another office's
  data are refused even with forged ids (covered by tests on SQLite and PostgreSQL).
- Cookies are `HttpOnly` and `Secure` over HTTPS; forms use anti-forgery tokens.
- Content-Security-Policy, `X-Frame-Options: DENY`, `nosniff`, HSTS.
- Every change to the books is written to the office's audit log.
- An office administrator can export all the office's data and close the office, which deletes everything.

## Not done yet

- E-mail: there is no e-mail confirmation of sign-ups and no "forgot password" link. An office administrator resets
  a colleague's password on *Офис и потребители*. If the administrator forgets their own password, the server
  operator has to help. Adding this needs an SMTP account (for example from the hosting provider, Brevo or Amazon SES).
- Two-factor sign-in.
