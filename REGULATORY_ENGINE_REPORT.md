# Нормативен център (Regulatory Intelligence Center) — отчет

Дата: 19.12.2026 · Клон: `claude/project-thread-i9y8vc` (върху `claude/project-thread-lthco2`) · Няма сливане в `main`.

Модулът е вграден в съществуващата архитектура на AccAIWeB: същите проекти (`AccAI.Core`, `AccAI.Data`, `AccAI.Web`), същият `AccAIDbContext` (EF Core 8, SQLite и PostgreSQL), същият DI и същата Blazor Server админ част. Не е отделно приложение и не добавя платени услуги.

## 1. Архитектура

```
dv.parliament.bg ─┐                                         ┌─ /admin/regulatory-center (Blazor)
nssi/nra/minfin/  ├─ StateGazetteClient (retry, JSF, RSS) ──┤
eur-lex (watched) ┘          │                              └─ /admin/regulatory-center/documents/{id}/original
                             ▼
RegulatoryMonitorService (BackgroundService, интервал + ръчно „Провери сега“)
        └─ RegulatoryMonitor.RunOnceAsync ─ архив (SHA-256, write-once) ─ RegulatoryDocument / GazetteIssue / MonitorRun
                             ▼
RegulatoryDocumentAnalyzer ─ DocumentTextExtractor (HTML / PdfPig / OCR fallback)
        ├─ AmendmentParser (детерминистичен, винаги)
        ├─ IRegulatoryAi (Claude, по избор, изключен по подразбиране; само проверени цитати се приемат)
        └─ Findings (източник, страница, чл./ал./т., откъс, увереност, статус на проверка)
                             ▼
RegulatoryChangeProposal ── A: параметър → нова версия на правило (PendingApproval / NeedsLegalReview)
                         └─ B: логика → техническо предложение, чеклист, отделен клон + draft PR (LogicChangePublisher)
                             ▼
RegulatoryRuleEngine ─ одобрение (транзакция, ActivationGuard) → активиране сега или на дата → rollback
        └─ PayrollService чете ставките и МРЗ от машината за датата на периода; RegulatoryBasis се записва във ведомостта
RegulatoryJournal ─ неизтриваем журнал с хеш-верига · RegulatoryNotifier ─ в приложението, по имейл (по избор)
```

Основни правила, наложени в кода (не само в UI):

* **Без AI в production без човек.** Всяко правило минава през `ApproveAsync` от регулаторен администратор, различен от създателя. Логическите промени стават само draft PR, който никога не се слива автоматично.
* **ActivationGuard** спира активирането без проверен източник (URL + SHA-256), дата на влизане в сила, правно основание (акт + член/параграф), непротиворечиви източници, потвърждение от проверяващия и минали проверки (за параметри: стойност > 0, същата мярка, скок над 50 % изисква правна проверка). Иначе статусът е `NeedsLegalReview`. AI увереността не се взема предвид.
* **Версии.** Промяна = нова версия (`RuleCode`, `Version` уникални). Старите версии не се изтриват; `RegulatoryModel.Guard` забранява изтриване и промяна на стойностите, позволява само полетата на жизнения цикъл. Офис контекстите могат само да четат.
* **Дати.** Обнародване (`PublishedAt`), влизане в сила (`ValidFrom`), активиране (`ActivationDate`/`ActivatedAt`) се пазят отделно. Изборът на правило е по датата на периода, не по днешна дата, затова старите периоди запазват старите стойности.
* **Стари изчисления не се променят.** Ведомостта пази в `PayrollRun.RegulatoryBasis` кодовете, версиите, стойностите и източниците на използваните правила. Новата версия не преизчислява нищо автоматично.
* **Недоверено съдържание.** Документите са данни. Системният prompt на AI го казва изрично, анализаторът маркира текстове-инструкции („ignore previous instructions“, „игнорирай…“ и т.н.) и ги пуска за правна проверка. AI находка се приема само ако откъсът дословно съществува на посочената страница, посоченият член е в контекста и стойността/старият текст са в откъса.
* **Журнал.** Всяко действие (проверка, архив, анализ, предложение, одобрение, отказ, насрочване, активиране, rollback, PR) отива в `RegulatoryJournalEntry` с хеш на предишния запис. `FirstBrokenEntryAsync` открива подменен запис; страницата го показва.

## 2. Нормативни области и засегнати модули

14 области (`RegulatoryArea`): ЗДДС, ЗКПО, ЗДДФЛ, КСО, ЗЗО, КТ, ЗСч/СС, ДОПК, амортизации, SAF-T, минимална заплата, осигурителни прагове и ставки, местни данъци, ЕС право/други. `RegulatoryAreaMap.Modules` ги свързва с модулите: ЗДДС→VAT, ЗКПО→Corporate Tax, КСО/ЗЗО/ЗДДФЛ/МРЗ→Payroll, КТ→HR, ЗСч→Accounting, амортизации→Fixed Assets, SAF-T→SAF-T.

## 3. Файлове

**Нови — AccAI.Core/Regulatory:** `RegulatoryEnums.cs`, `RegulatoryEntities.cs` (RegulatoryRule с всички полета от заданието + ActivationDate, StatusReason, ProposalId, PreviousVersionId; GazetteIssue; RegulatoryDocument; RegulatoryMonitorRun; RegulatoryAnalysis; RegulatoryFinding; RegulatoryChangeProposal; RegulatoryAffectedModule; RegulatoryNotification; RegulatoryJournalEntry), `RegulatoryAreaMap.cs`, `RuleCatalog.cs` (кодове на правилата и базова линия от проверените статични таблици), `RuleResolution.cs` (избор на версия, ActivationGuard), `BulgarianLegalDates.cs`, `AmendmentParser.cs`, `RedactionComparer.cs`.

**Нови — AccAI.Data/Regulatory:** `RegulatoryModel.cs` (EF конфигурация + защити), `RegulatoryJournal.cs`, `RegulatoryRuleEngine.cs`, `RegulatoryDocumentStore.cs`, `DocumentTextExtractor.cs`, `RetryPolicy.cs`, `StateGazetteClient.cs` (клиент и парсери за реалния ДВ), `RegulatoryAi.cs`, `RegulatoryDocumentAnalyzer.cs`, `RegulatoryNotifier.cs`, `RegulatoryMonitor.cs`, `LogicChangePublisher.cs`, `RegulatoryCenterService.cs`.

**Нови — AccAI.Web:** `Regulatory/RegulatoryHosting.cs` (RegulatoryAccess, RegulatoryMonitorService, ръчен тригер), `Regulatory/RegulatoryEndpoints.cs` (оригиналът с проверка на SHA-256 и CSP sandbox), `Components/Pages/RegulatoryCenter.razor`.

**Миграции:** `20261219001142_RegulatoryIntelligenceCenter` (SQLite, `AccAI.Data`) и `20261219001152_RegulatoryIntelligenceCenter` (PostgreSQL, `AccAI.Data.Postgres`). Само добавят таблици и колоната `PayrollRuns.RegulatoryBasis` (nullable).

**Променени:** `AccAIDbContext.cs` (DbSet-ове, конфигурация, Guard във всички Save пътища, регулаторните таблици не влизат в одита на офиса), `Core/Entities/Payroll.cs` (`RegulatoryBasis`), `PayrollCalculator.cs` (по избор приема ставки; без тях поведението е както досега), `PayrollService.cs` (ставки и МРЗ от машината, записва основанието; D1 файлът също), `Backup/DataTransfer.cs` (глобалните таблици не се изнасят във файл на фирма), `AccAI.Data.csproj` (PdfPig 0.1.16, Apache-2.0), `Program.cs` (DI, cookie-aware HttpClient за JSF, seed на базовата линия, hosted service), `appsettings.json` (секция `Regulatory`), `MainLayout.razor` (връзка „Нормативни промени“ с брой непрочетени за регулаторните администратори).

**Тестове:** `tests/AccAI.Tests/Regulatory/` — `RegulatoryFixtures.cs`, `RegulatoryAnalysisTests.cs` (15), `RegulatoryMonitorTests.cs` (12), `RegulatoryRulesTests.cs` (12) плюс теории — общо 53 нови теста.

## 4. Тестове и резултати

| Среда | Резултат |
|---|---|
| SQLite (по подразбиране) | **323 / 323** успешни (270 стари + 53 нови), след сливане с последния `claude/project-thread-lthco2` |
| PostgreSQL 16 (`ACCAI_TEST_POSTGRES=…`) | **307 / 307** успешни |

Покрити сценарии: нов брой; повторно изтегляне без дубликати; нова редакция на материал и сравнение; дублиран акт в един брой; повреден PDF; нечетим текст; PDF по страници и сканиран PDF → OCR; недостъпен сайт и продължаване; временни HTTP грешки с backoff; реални формати на ДВ (списък, материали, PDF диалог, RSS); fallback от RSS към списъка; изменение на алинея (стар/нов текст); отмяна; нов член; преходни разпоредби и отложено влизане; влизане в сила от обнародването; липсваща дата → правна проверка, без изчисляване; постановление за МРЗ с бъдеща дата; противоречиви документи; AI с измислени членове → отхвърлени находки; неуспешен AI; инструкции в документа; логическа промяна → предложение с модули и известие; одобрение/отказ/насрочване/rollback; неизтриваеми версии и журнал; хеш-верига; ведомост за стар период запазва старите стойности и записва версиите.

Ръчни проверки: приложението стартира (`/health` ok), страницата `/admin/regulatory-center` се зарежда с 21 активни и 6 бъдещи правила от базовата линия. Клиентът е пуснат срещу живия dv.parliament.bg: 10 броя от списъка (вкл. извънреден), 37 материала на бр. 114 (две страници през JSF postback), PDF на броя 114_26.pdf (3,3 MB, валиден %PDF), RSS 37 записа. Парсерът върху реалния ЗИД на ЗДДС (idMat=248036): вид „Закон“, заглавие „ЗАКОН за изменение и допълнение на Закона за данък върху добавената стойност“, 108 изменения, 11 нови, 5 отменени, 12 преходни, влизане в сила 01.01.2027 с отложени части, област ЗДДС. 184-те страници на PDF-а се извличат с PdfPig без OCR.

## 5. Проверени източници и формати (19.12.2026)

| Източник | Адрес / формат | Как се ползва |
|---|---|---|
| Списък с броеве | `https://dv.parliament.bg/DVWeb/broeveList.faces` — редове „Брой 114, 18.12.2026 г.“ (+ „(извънреден)“), JSF връзки `oamSubmitForm(... [['broi_','114'],['idObj','12764'],['date_izd_','2026-12-18'] ...])` | Основен източник, винаги се чете |
| Начална страница | `https://dv.parliament.bg/DVWeb/index.faces` | Втори списък (последният брой) |
| Официален раздел на брой | `https://dv.parliament.bg/DVWeb/materiali.faces?idObj=N` — 30 материала на страница, следващи страници с POST на `material_form` (`_idcl=material_form:next_`, ViewState, сесийна бисквитка) | Списък на материалите |
| Материал | `https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=N` — HTML (UTF-8) с указа за обнародване отпред | Текст за анализа |
| PDF на броя | postback „Изтегли броя“ (`broi_form:dataTable1:N:_idJsp109`, `id_=idObj`) → диалог с `fileUploadShowing.jsp?idFileAtt=N` (NNN_YY.pdf и .rtf) | Оригинал, архивира се |
| RSS | `https://dv.parliament.bg/DVWeb/rss_newspaper.jsp` — един запис на материал от последния брой, линк `materiali.faces?idObj=N`, pubDate; **без номер на брой**, заглавието на канала е с грешно кодиране и съдържа буквално „br.getNomer()“ | Само втори сигнал |
| НОИ | `https://www.nssi.bg/` — достъпен (200) | Наблюдавана страница (по конфигурация) |
| НАП | `https://nra.bg/` — от средата на разработка не отговаря (timeout) | Конфигурира се като наблюдавана страница; ще работи, ако сървърът е достъпен |
| МФ | `https://www.minfin.bg/` — 403 за автоматизиран клиент | Само ръчно архивиране на конкретен URL от админ страницата |
| EUR-Lex | `https://eur-lex.europa.eu/` — 202 (защита срещу ботове) | Само ръчно архивиране на конкретен URL |

API на ДВ не е открит и не е измислян. Пълнотекстовото търсене на ДВ не е интегрирано (JSF форма без стабилен адрес); търсенето в приложението е по архивираните документи.

## 6. Конфигурация (`appsettings.json` → `Regulatory`)

* `Administrators` — имейли на регулаторните администратори. **Празно = никой няма достъп до центъра.**
* `Monitor` — `Enabled`, `IntervalMinutes` (360), `InitialDelaySeconds`, `InitialIssuesToProcess` (3), `DownloadAllMaterials`, `AnalyzeAutomatically`, `StoragePath` (архив на оригиналите).
* `Sources` — адресите от таблицата горе, `WatchedPages` (име, URL, вид), `UserAgent`, таймаут, максимален размер.
* `Ai` — `Enabled` (false), `ApiKey` (или ключът на асистента), `Model`.
* `Smtp` — по избор, за имейл известия.
* `GitHub` — `Owner`, `Repo`, `Token`, `BaseBranch` за draft PR на логически промени.

## 7. Ограничения

* **OCR** не е вграден: има интерфейс `IOcrEngine` и fallback, но без регистриран двигател сканираните PDF-и получават статус „нужен OCR“ и отиват за ръчна проверка (Tesseract може да се добави безплатно).
* **Изчисленията по ДДС и ЗКПО** още ползват статичните си таблици; машината пази правилата за тях (праг за регистрация, праг за ДМА), но само ведомостите (осигуровки, ДДФЛ, МРЗ) вече четат от машината. Минималният осигурителен доход по икономически дейности остава статичен.
* **Логическите промени** създават клон и draft PR само с конфигуриран GitHub token; без него предложението остава в центъра със статус и техническо описание.
* **Анализаторът** е детерминистичен и разпознава стандартните формулировки на ЗИД и постановления; нестандартен текст отива за правна проверка, вместо да се гадае. AI е изключен по подразбиране.
* **Първото пускане** обработва само последните 3 броя; по-старите не се изтеглят автоматично.
* **НАП, МФ и EUR-Lex** не са достъпни автоматично от тази среда (виж т. 5); сайтът на ДВ е JSF и промяна на разметката му ще изисква промяна на парсерите (тестът с реални откъси ще я хване).
* Разрешените мрежови адреси в средата на разработка бяха разширени с dv.parliament.bg, nra.bg, www.nssi.bg и eur-lex.europa.eu само за проверките; в production сървърът има нормален достъп.
