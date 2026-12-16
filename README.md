<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/logo-header-dark.png">
  <img src="docs/logo-header.png" alt="AccAI" width="360">
</picture>

**Уеб версия на AccAI: счетоводство за счетоводни къщи в България, с вграден AI асистент.**

The web version of [AccAI](https://github.com/marinmanev/AccAI): Bulgarian accounting with an AI assistant, for any accounting office that signs up.

</div>

---

## Status

The web version is being built in four steps. The desktop app stays and keeps being developed on its own.

| Step | What | State |
| --- | --- | --- |
| 1 | Shared accounting code, offices (tenants), PostgreSQL | ✅ done |
| 2 | Web app: public sign-up, sign-in, office users, ledger and documents screens | ✅ done |
| 3 | The remaining modules: bank and cash, inventory, fixed assets, VAT, payroll, closing, SAF-T, AI assistant, moving companies (.accai) between desktop and web | ✅ done |
| 4 | Public launch: security, GDPR export and office deletion, AI usage limits, backups, Docker, deployment guide | ✅ done, see [docs/DEPLOY.md](docs/DEPLOY.md) |

Accounts are free.

## How the code is organised

| Project | What it is |
| --- | --- |
| `AccAI.Core` | Bulgarian accounting rules: ledger, VAT, payroll, depreciation, ЕИК / ЕГН / IBAN checks. No database. |
| `AccAI.Data` | The database model, services and the AI assistant, with the SQLite migrations. |
| `AccAI.Data.Postgres` | The PostgreSQL migrations the web server uses. |
| `AccAI.Printing` | Invoice and statement PDFs, Excel exports. |
| `AccAI.Web` | The web app: ASP.NET Core Blazor (interactive server), cookie sign-in. |
| `tests/AccAI.Tests` | Tests for all of the above. |
| `tests/e2e` | A browser test that signs up and clicks through every screen. |

`AccAI.Core`, `AccAI.Data` and `AccAI.Printing` were copied from the desktop repository on 16 December 2026.
A fix to an accounting rule in one repository has to be made in the other one too.

## Offices

Every accounting office that signs up is an **office**. It has its own users and its own client companies, and it
can't see or change anything of another office.

- `OfficeService.SignUpAsync` creates an office and its first administrator. The user name is the e-mail address,
  unique across all offices.
- A context created with an `ICurrentUser` whose `OfficeId` is set only sees that office: query filters on every
  table hide other offices' companies, users, books and audit log.
- On save, new companies and users get the office's id, and any write into another office's company is refused,
  even with a forged id.
- A context without an office sees everything. Only sign-up, sign-in and server administration use it.
- The same ЕИК can be a client of two different offices.

## Moving a company between desktop and web

Both programs read and write the same `.accai` company file. On the web, *Архив* downloads the open company as
`.accai` and uploads one (replacing the company with the same ЕИК if the office already has it). In the desktop
program the same file is made by *Архив → Архив на текущата фирма* and read by *Архив → Импорт на фирма от архив*.

## Running it on a server

See [docs/DEPLOY.md](docs/DEPLOY.md): Docker Compose with PostgreSQL, HTTPS with Caddy, backups and updates.

## For developers

You need the .NET 8 SDK. For the PostgreSQL tests you also need a PostgreSQL 16 server.

```sh
dotnet test                                                   # all tests on in-memory SQLite
ACCAI_TEST_POSTGRES="Host=localhost;Username=accai;Password=accai" dotnet test   # the same tests on PostgreSQL
```

With `ACCAI_TEST_POSTGRES` set, each test creates its own database on that server and drops it afterwards, so the
user needs the `CREATEDB` right.

After changing the model, add a migration for **both** databases:

```sh
dotnet ef migrations add Name -p src/AccAI.Data
dotnet ef migrations add Name -p src/AccAI.Data.Postgres -s src/AccAI.Data.Postgres
```

Run the web app on a laptop (SQLite file, no setup):

```sh
dotnet run --project src/AccAI.Web        # then open the URL it prints and sign up
```

Browser test against a running app (needs Node and `npm install playwright`):

```sh
ACCAI_URL=http://127.0.0.1:5080 node tests/e2e/smoke.js
```

CI runs the tests on both databases, fails when a migration is missing, runs the browser test and builds the Docker
image.
