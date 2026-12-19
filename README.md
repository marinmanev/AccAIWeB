<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/logo-header-dark.png">
  <img src="docs/logo-header.png" alt="AccAI" width="360">
</picture>

### Счетоводство за счетоводни къщи в България, в браузъра, с вграден AI асистент

[![CI](https://github.com/marinmanev/AccAIWeB/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/marinmanev/AccAIWeB/actions/workflows/ci.yml)
![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![Blazor](https://img.shields.io/badge/Blazor-Server-512BD4?logo=blazor&logoColor=white)
![PostgreSQL 16](https://img.shields.io/badge/PostgreSQL-16-4169E1?logo=postgresql&logoColor=white)
![SAF-T 1.0.3](https://img.shields.io/badge/SAF--T-1.0.3-2E7D32)
![Cloudflare Workers AI](https://img.shields.io/badge/AI-Cloudflare%20Workers%20AI-F38020?logo=cloudflare&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-ready-2496ED?logo=docker&logoColor=white)

[Възможности](#-възможности) · [Какво е новото](#-какво-е-новото-декември-2026) · [Бърз старт](#-бърз-старт) · [На сървър](#-пускане-на-сървър) · [За разработчици](#-за-разработчици) · [Документация](#-документация)

<sub>The web version of <a href="https://github.com/marinmanev/AccAI">AccAI</a>: Bulgarian accounting for any accounting office that signs up, with an AI assistant. Accounts are free.</sub>

</div>

---

## ✨ Възможности

Всяка счетоводна къща се регистрира сама и получава свой **офис** с потребители и клиентски фирми. Регистрацията е безплатна.

| | Модул | Какво прави |
| --- | --- | --- |
| 📒 | **Счетоводство** | Сметкоплан, статии, дневник, оборотна ведомост, справки |
| 🧾 | **Продажби и покупки** | Фактури, известия, контрагенти, PDF и Excel |
| 🏦 | **Банка и каса** | Плащания, извлечения, равнения |
| 📦 | **Склад** | Наличности и движения |
| 🏗️ | **ДМА** | Счетоводни и данъчни амортизации по ЗКПО, включително прага от 1000 € от 2027 г. |
| 💶 | **ДДС** | Дневници, справка-декларация, прагове за регистрация, чл. 97г, оборот в Съюза |
| 👥 | **ТРЗ** | Ведомости по МРЗ, МОД и осигурителни прагове за датата на периода |
| 📅 | **Годишно приключване** | Регистър на данъчните разлики, пренасяне на загуби, финансови отчети |
| 📤 | **SAF-T** | Месечен файл по схема 1.0.3 на НАП, проверен преди изтегляне |
| ⚖️ | **Нормативен център** | Следи Държавен вестник и институциите, предлага нови версии на правилата за одобрение |
| 🤖 | **AI асистент** | Отговаря по книгите на фирмата и по помощта на програмата, с цитати на одобрените правила |
| 🗄️ | **Архив** | Пренос на фирма като `.accai` между настолната и уеб версията, проверени архиви при закриване |

## 🆕 Какво е новото (декември 2026)

<table>
<tr>
<td width="50%" valign="top">

#### 🧮 Ремонт на счетоводните изчисления
- **ДДС:** праговете по години с член и брой на ДВ, отделна регистрация по чл. 97г, оборот в Съюза 100 000 €
- **ТРЗ:** МРЗ 2027 (660 €), максимален осигурителен доход 2300 € от 01.08.2026, МОД по дейности; програмата отказва, вместо да гадае, за период без проверени данни
- **ДМА:** праг 1000 € от 2027 г., режим за AI/HPC активи само при изрично отбелязване
- **Приключване:** задължително основание и документ за всяка данъчна разлика, защита при едновременна работа, 70 % и FIFO за загубите от 2027 г.
- **Архив:** офис или фирма не се изтрива без цял и проверен архив (SHA-256)

Подробно: [AUDIT_REMEDIATION_REPORT.md](AUDIT_REMEDIATION_REPORT.md)

</td>
<td width="50%" valign="top">

#### 📤 SAF-T 1.0.3
- Вградената схема е идентична с официалната на НАП
- Проверка по версията, действаща на **датата на подаване**
- Схемата се разпознава по съдържание, не по име
- Файл с грешки не може да се изтегли
- Данни за собственост и група, без фирмата да се записва като собствено предприятие майка

Подробно: [docs/saft/SAFT_TECHNICAL.md](docs/saft/SAFT_TECHNICAL.md)

</td>
</tr>
<tr>
<td valign="top">

#### ⚖️ Regulatory Intelligence Center
- Следи `dv.parliament.bg`, НАП, НОИ, МФ и EUR-Lex по график или с „Провери сега“
- Архивира оригиналите със SHA-256 и намира промените по членове
- Всяка промяна е **нова версия** на правило, която друг администратор одобрява
- Старите периоди пазят старите стойности; ведомостта записва кои правила е ползвала
- Неизтриваем журнал с хеш-верига

Страница: `/admin/regulatory-center` · Подробно: [REGULATORY_ENGINE_REPORT.md](REGULATORY_ENGINE_REPORT.md)

</td>
<td valign="top">

#### 🤖 AI асистент с Cloudflare Workers AI
- По подразбиране **GLM-4.7 Flash** в Cloudflare Workers AI, в безплатната дневна квота от 10 000 Neurons
- Anthropic Claude е по желание: сървърен ключ или собствен ключ на офиса
- Чете книгите чрез инструменти и цитира одобрените правила от Нормативния център
- Дневни лимити на офис и на сървър, „Тест на връзката“ за администратора
- База знания за програмата в [`docs/assistant-knowledge/`](docs/assistant-knowledge/)

Настройка: [AI_ASSISTANT_SETUP.md](AI_ASSISTANT_SETUP.md)

</td>
</tr>
</table>

## 🚀 Бърз старт

На лаптоп, със SQLite файл и без друга настройка (нужен е .NET 8 SDK):

```sh
git clone https://github.com/marinmanev/AccAIWeB.git
cd AccAIWeB
dotnet run --project src/AccAI.Web        # отворете адреса, който се изписва, и се регистрирайте
```

С Docker и PostgreSQL:

```sh
cp .env.example .env                      # попълнете поне POSTGRES_PASSWORD
docker compose up -d
```

За AI асистента добавете `CLOUDFLARE_ACCOUNT_ID` и `CLOUDFLARE_API_TOKEN` в `.env` (виж [AI_ASSISTANT_SETUP.md](AI_ASSISTANT_SETUP.md)).
Тези тайни стоят само на сървъра и никога не се изпращат към браузъра.

## 🌍 Пускане на сървър

| Вариант | Ръководство |
| --- | --- |
| Linux сървър с Docker Compose, PostgreSQL, HTTPS с Caddy, архиви и обновяване | [docs/DEPLOY.md](docs/DEPLOY.md) |
| Малка виртуална машина за VMware Workstation (Debian 13, PostgreSQL 17, Caddy) | [vm/README.md](vm/README.md) |

## 🏢 Офиси и изолация на данните

Всеки офис има свои потребители и клиентски фирми и не вижда и не променя нищо на друг офис.

- `OfficeService.SignUpAsync` създава офис и първия му администратор. Потребителското име е имейлът, уникален за всички офиси.
- Контекст с `ICurrentUser`, чийто `OfficeId` е зададен, вижда само този офис: филтри върху всяка таблица крият чуждите фирми, потребители, книги и дневник.
- При запис новите фирми и потребители получават id на офиса, а запис във фирма на друг офис се отказва, дори с подправен id.
- Контекст без офис вижда всичко. Ползват го само регистрацията, влизането и администрацията на сървъра.
- Един и същ ЕИК може да е клиент на два различни офиса.

## 🔁 Пренос на фирма между настолната и уеб версията

Двете програми четат и пишат един и същ `.accai` файл. В уеб версията *Архив* изтегля отворената фирма като `.accai`
и качва такава (заменя фирмата със същия ЕИК, ако офисът вече я има, само срещу проверен архив). В настолната програма
файлът се прави от *Архив → Архив на текущата фирма* и се чете от *Архив → Импорт на фирма от архив*.

## 🧩 Как е организиран кодът

```mermaid
flowchart LR
    Web["AccAI.Web<br/>Blazor Server"] --> Data["AccAI.Data<br/>EF Core, услуги, AI, SAF-T,<br/>Нормативен център"]
    Web --> Printing["AccAI.Printing<br/>PDF и Excel"]
    Data --> Core["AccAI.Core<br/>счетоводни правила"]
    Printing --> Core
    Data --> PG[("PostgreSQL")]
    Data --> SQ[("SQLite")]
    Data -.-> CF["Cloudflare Workers AI"]
    Data -.-> AN["Anthropic Claude<br/>(по желание)"]
```

| Проект | Какво е |
| --- | --- |
| `AccAI.Core` | Българските счетоводни правила: книги, ДДС, ТРЗ, амортизации, приключване, проверки на ЕИК / ЕГН / IBAN, модел на нормативните правила. Без база данни. |
| `AccAI.Data` | Моделът на базата, услугите, AI асистентът, SAF-T и Нормативният център, със SQLite миграциите. |
| `AccAI.Data.Postgres` | PostgreSQL миграциите, които ползва уеб сървърът. |
| `AccAI.Printing` | PDF на фактури и отчети, Excel експорти. |
| `AccAI.Web` | Уеб приложението: ASP.NET Core Blazor (interactive server), вход с бисквитка. |
| `tests/AccAI.Tests` | Тестове за всичко горе. |
| `tests/e2e` | Браузърен тест, който се регистрира и минава през всеки екран. |

> [!IMPORTANT]
> `AccAI.Core`, `AccAI.Data` и `AccAI.Printing` са копирани от [настолното хранилище](https://github.com/marinmanev/AccAI) на 16.12.2026.
> Поправка на счетоводно правило в едното хранилище трябва да се направи и в другото.

## 🛠️ За разработчици

Нужен е .NET 8 SDK. За тестовете с PostgreSQL трябва и PostgreSQL 16 сървър.

```sh
dotnet test                                                                       # всички тестове върху SQLite в паметта
ACCAI_TEST_POSTGRES="Host=localhost;Username=accai;Password=accai" dotnet test    # същите тестове върху PostgreSQL
```

С `ACCAI_TEST_POSTGRES` всеки тест създава своя база на сървъра и я изтрива след това, затова потребителят трябва да има право `CREATEDB`.

<details>
<summary><b>Миграции</b></summary>

След промяна на модела добавете миграция и за **двете** бази:

```sh
dotnet ef migrations add Name -p src/AccAI.Data
dotnet ef migrations add Name -p src/AccAI.Data.Postgres -s src/AccAI.Data.Postgres
```

</details>

<details>
<summary><b>Браузърен тест</b></summary>

Срещу работещо приложение (нужни са Node и `npm install playwright`):

```sh
ACCAI_URL=http://127.0.0.1:5080 node tests/e2e/smoke.js
```

</details>

<details>
<summary><b>Интеграционни тестове на AI асистента</b></summary>

С реален Cloudflare токен (използват няколкостотин Neurons). Без тези променливи се пропускат:

```sh
CLOUDFLARE_ACCOUNT_ID=... CLOUDFLARE_API_TOKEN=... dotnet test --filter Category=Integration
```

</details>

CI пуска тестовете на двете бази, пада при липсваща миграция, пуска браузърния тест и строи Docker образа.

## 📚 Документация

| Документ | За какво |
| --- | --- |
| [docs/DEPLOY.md](docs/DEPLOY.md) | Пускане на публичен сървър |
| [AI_ASSISTANT_SETUP.md](AI_ASSISTANT_SETUP.md) | Настройка на AI асистента, лимити, диагностика |
| [AI_ASSISTANT_IMPLEMENTATION_REPORT.md](AI_ASSISTANT_IMPLEMENTATION_REPORT.md) | Как е изграден асистентът |
| [REGULATORY_ENGINE_REPORT.md](REGULATORY_ENGINE_REPORT.md) | Архитектура на Нормативния център |
| [AUDIT_REMEDIATION_REPORT.md](AUDIT_REMEDIATION_REPORT.md) | Ремонтът на счетоводните изчисления, с тестовете към всяка поправка |
| [docs/NORMATIVE_AUDIT_2026-12-18.md](docs/NORMATIVE_AUDIT_2026-12-18.md) | Нормативният одит, от който тръгна ремонтът |
| [docs/saft/SAFT_TECHNICAL.md](docs/saft/SAFT_TECHNICAL.md) | SAF-T: версии, промени в 1.0.3, отворени въпроси |
| [docs/assistant-knowledge/](docs/assistant-knowledge/) | Помощта за програмата, по която отговаря асистентът |

---

<div align="center">
<sub>AccAI Web е проверка на правилата в код, а не правно становище. Отворените нормативни въпроси са отбелязани в кода и в докладите.</sub>
</div>
