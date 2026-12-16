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
| 2 | Web app: public sign-up, sign-in, inviting colleagues, ledger and documents screens | ⏳ next |
| 3 | The remaining modules: bank and cash, inventory, fixed assets, VAT, payroll, closing, SAF-T, AI assistant | |
| 4 | Public launch: security, GDPR, AI usage limits, backups, deployment | |

Accounts are free.

## How the code is organised

| Project | What it is |
| --- | --- |
| `AccAI.Core` | Bulgarian accounting rules: ledger, VAT, payroll, depreciation, ЕИК / ЕГН / IBAN checks. No database. |
| `AccAI.Data` | The database model, services and the AI assistant, with the SQLite migrations. |
| `AccAI.Data.Postgres` | The PostgreSQL migrations the web server uses. |
| `AccAI.Printing` | Invoice and statement PDFs, Excel exports. |
| `tests/AccAI.Tests` | Tests for all of the above. |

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

CI runs the tests on both databases and fails when a migration is missing.
