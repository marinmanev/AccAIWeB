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

**Миграции:** `20261219001142_RegulatoryIntelligenceCenter` и `20261219035703_RegulatorySourcesAndManualReview` (SQLite, `AccAI.Data`); `20261219001152_RegulatoryIntelligenceCenter` и `20261219035720_RegulatorySourcesAndManualReview` (PostgreSQL, `AccAI.Data.Postgres`). Само добавят таблици и nullable колони (`PayrollRuns.RegulatoryBasis`, таблицата `RegulatorySourceStates`, полетата за ръчно добавени документи).

**Променени:** `AccAIDbContext.cs` (DbSet-ове, конфигурация, Guard във всички Save пътища, регулаторните таблици не влизат в одита на офиса), `Core/Entities/Payroll.cs` (`RegulatoryBasis`), `PayrollCalculator.cs` (по избор приема ставки; без тях поведението е както досега), `PayrollService.cs` (ставки и МРЗ от машината, записва основанието; D1 файлът също), `Backup/DataTransfer.cs` (глобалните таблици не се изнасят във файл на фирма), `AccAI.Data.csproj` (PdfPig 0.1.16, Apache-2.0), `Program.cs` (DI, cookie-aware HttpClient за JSF, seed на базовата линия, hosted service), `appsettings.json` (секция `Regulatory`), `MainLayout.razor` (връзка „Нормативни промени“ с брой непрочетени за регулаторните администратори).

**Тестове:** `tests/AccAI.Tests/Regulatory/` — `RegulatoryFixtures.cs`, `RegulatoryAnalysisTests.cs`, `RegulatoryMonitorTests.cs`, `RegulatoryRulesTests.cs`, `RegulatoryEnvironmentTests.cs` — общо 48 теста.

## 4. Тестове и резултати

| Среда | Резултат |
|---|---|
| SQLite (по подразбиране) | **332 / 332** успешни (284 други + 48 на нормативния център), след сливане с последния `claude/project-thread-lthco2` |
| PostgreSQL 16 (`ACCAI_TEST_POSTGRES=…`) | **332 / 332** успешни |

Покрити сценарии: нов брой; повторно изтегляне без дубликати; нова редакция на материал и сравнение; дублиран акт в един брой; повреден PDF; нечетим текст; PDF по страници и сканиран PDF; недостъпен сайт и продължаване; временни HTTP грешки с backoff; реални формати на ДВ (списък, материали, PDF диалог, RSS); fallback от RSS към списъка; изменение на алинея (стар/нов текст); отмяна; нов член; преходни разпоредби и отложено влизане; влизане в сила от обнародването; липсваща дата → правна проверка, без изчисляване; постановление за МРЗ с бъдеща дата; противоречиви документи; AI с измислени членове → отхвърлени находки; неуспешен AI; инструкции в документа; логическа промяна → предложение с модули и известие; одобрение/отказ/насрочване (Scheduled)/rollback; неизтриваеми версии и журнал; хеш-верига; ведомост за стар период запазва старите стойности и записва версиите.

Тестове за ограниченията на средата (`RegulatoryEnvironmentTests`):

| Сценарий | Тест |
|---|---|
| Празен `Regulatory:Administrators` | `Empty_administrator_list_lets_nobody_in_and_explains_why` |
| Неоторизиран потребител | `A_user_who_is_not_listed_is_refused` |
| Оторизиран потребител (масив или „a;b“), невалидни записи се игнорират | `A_listed_user_is_allowed_from_an_array_or_a_separated_value_and_bad_entries_are_ignored` |
| PDF без текст → NeedsManualReview, без анализ и без извод, оригиналът е запазен | `Pdf_without_text_needs_manual_review_and_is_not_analysed_or_concluded` |
| PDF с извличаем текст | `Pdf_with_extractable_text_is_read_and_analysed` |
| Недостъпен източник → SourceUnavailable, час на грешката, без последен успех, известие | `An_unreachable_source_is_marked_unavailable_and_never_read_as_no_changes` |
| Повторна проверка след временна грешка, растящ backoff, ръчната проверка не чака | `A_source_is_checked_again_after_the_backoff_and_marked_available_after_a_temporary_error` |
| Ръчно качен официален документ (източник, дата, SHA-256, второ лице) | `A_manually_uploaded_official_document_keeps_source_date_and_hash_and_needs_a_second_person` |
| Забрана за активиране на непотвърдени правила | `Unconfirmed_rules_are_never_activated_by_the_scheduler` + `No_activation_without_verified_source_...` |

Ръчни проверки (19.12.2026, от средата на разработка):
* Приложението стартира (`/health` ok). С празен списък администратори в лога има грешка „no administrator configured“ и страницата показва обяснение; с `Regulatory__Administrators=admin@test.bg` страницата се отваря (проверено с Playwright), включително новия раздел „Източници и ръчно добавяне“.
* Пълен цикъл на монитора срещу реалните сайтове: ДВ — RSS 37 материала, 10 броя от списъка, бр. 114 обработен (38 материала, относимите архивирани, PDF на броя 114_26.pdf с извличаем текст), без грешки. НОИ — достъпен. **НАП** — `SourceUnavailable` (SSL връзката не се осъществява), **МФ** — `SourceUnavailable` (HTTP 403), **EUR-Lex** — `SourceUnavailable` (HTTP 202 със страница за защита, вместо съдържание). За трите е записан часът на неуспеха и следващият опит след 30 мин.
* Парсерът върху реалния ЗИД на ЗДДС (idMat=248036): вид „Закон“, заглавие „ЗАКОН за изменение и допълнение на Закона за данък върху добавената стойност“, 108 изменения, 11 нови, 5 отменени, 12 преходни, влизане в сила 01.01.2027 с отложени части, област ЗДДС. 184-те страници на PDF-а се извличат с PdfPig.
* **Не са проверени:** имейл известията (няма SMTP сървър в средата), създаването на draft PR за логическа промяна (няма GitHub token за приложението), OCR (не е включен), автоматичното четене на НАП, МФ и EUR-Lex (недостъпни от средата).

## 5. Проверени източници и формати (19.12.2026)

| Източник | Адрес / формат | Как се ползва |
|---|---|---|
| Списък с броеве | `https://dv.parliament.bg/DVWeb/broeveList.faces` — редове „Брой 114, 18.12.2026 г.“ (+ „(извънреден)“), JSF връзки `oamSubmitForm(... [['broi_','114'],['idObj','12764'],['date_izd_','2026-12-18'] ...])` | Основен източник, винаги се чете |
| Начална страница | `https://dv.parliament.bg/DVWeb/index.faces` | Втори списък (последният брой) |
| Официален раздел на брой | `https://dv.parliament.bg/DVWeb/materiali.faces?idObj=N` — 30 материала на страница, следващи страници с POST на `material_form` (`_idcl=material_form:next_`, ViewState, сесийна бисквитка) | Списък на материалите |
| Материал | `https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=N` — HTML (UTF-8) с указа за обнародване отпред | Текст за анализа |
| PDF на броя | postback „Изтегли броя“ (`broi_form:dataTable1:N:_idJsp109`, `id_=idObj`) → диалог с `fileUploadShowing.jsp?idFileAtt=N` (NNN_YY.pdf и .rtf) | Оригинал, архивира се |
| RSS | `https://dv.parliament.bg/DVWeb/rss_newspaper.jsp` — един запис на материал от последния брой, линк `materiali.faces?idObj=N`, pubDate; **без номер на брой**, заглавието на канала е с грешно кодиране и съдържа буквално „br.getNomer()“ | Само втори сигнал |
| НОИ | `https://www.nssi.bg/` — достъпен (200) | Следи се достъпността (`Reachability`) |
| НАП | `https://nra.bg/` — **недостъпен** от средата (timeout / SSL грешка) | Следи се само достъпността (`Reachability`); статус `SourceUnavailable`; документите се добавят ръчно |
| МФ | `https://www.minfin.bg/` — **недостъпен** (403 за автоматизиран клиент) | Същото |
| EUR-Lex | `https://eur-lex.europa.eu/homepage.html` — **недостъпен** (202 със страница за защита; не се брои за успех) | Същото |

API на ДВ не е открит и не е измислян. Пълнотекстовото търсене на ДВ не е интегрирано (JSF форма без стабилен адрес); търсенето в приложението е по архивираните документи.

## 6. Конфигурация (`appsettings.json` → `Regulatory`)

* `Administrators` — имейли на регулаторните администратори. **Празно = никой няма достъп до центъра** (виж т. 8).
* `Monitor` — `Enabled`, `IntervalMinutes` (360), `InitialDelaySeconds`, `InitialIssuesToProcess` (3), `DownloadAllMaterials`, `AnalyzeAutomatically`, `StoragePath` (архив на оригиналите; в Docker `/data/regulatory`, отделен volume), `SourceBackoffMinutes` (30), `MaxSourceBackoffHours` (24).
* `Sources` — адресите от таблицата горе, `WatchedPages` (име, URL, вид, `Mode`: `Content` — архивира и сравнява страницата, `Reachability` — само достъпност; по подразбиране НАП, НОИ, МФ и EUR-Lex с `Reachability`), `UserAgent`, таймаут, максимален размер.
* `Ai` — `Enabled` (false), `ApiKey` (или ключът на асистента), `Model`.
* `Smtp` — по избор, за имейл известия.
* `GitHub` — `Owner`, `Repo`, `Token`, `BaseBranch` за draft PR на логически промени.

## 7. Статуси

| Статус | Къде | Значение |
|---|---|---|
| `SourceUnavailable` | `RegulatorySourceState.Status` | Източникът не отговори на последната проверка. Записват се последният успешен контакт, часът и причината на неуспеха и следващият автоматичен опит. **Не означава, че няма нови изменения.** |
| `NeedsLegalReview` | правило / предложение / анализ | Документът е открит и прочетен, но е нужна правна преценка (липсва дата, правно основание, противоречие, непотвърден източник, скок над 50 % и т.н.). |
| `NeedsManualReview` | документ / анализ | Текстът не може да бъде извлечен автоматично (PDF без текстов слой, OCR не е включен). Документът не е „анализиран“ и не се прави извод за липса на изменения. |
| Verified | документ (`IsSourceVerified`), находка (`FoundInSource` / `ConfirmedByReviewer`) | Документът идва от официален адрес (изтеглен автоматично) или ръчно качен файл е потвърден от второ отговорно лице; находката е открита дословно в оригинала или потвърдена от проверяващ. |
| `Approved` | правило / предложение | Одобрена промяна за използване (активира се веднага, ако датата е настъпила). |
| `Scheduled` | правило / предложение | Одобрена промяна с бъдеща дата на активиране; в деня проверките минават отново и тогава става `Active`. |

## 8. Ограничения на средата и как се обработват

**Администраторски достъп.** Достъпът се проверява на три места: страницата, връзката в менюто и адреса за оригиналите (`/admin/regulatory-center/documents/{id}/original`). При празен списък никой няма достъп — няма резервен достъп за всички влезли потребители или за администраторите на офиси. Записи, които не са имейл, се игнорират и се отбелязват в лога. При старт приложението пише грешка в лога, ако няма администратор, а страницата показва какво да се направи. Имейли не са измисляни и не са записани в репото (`appsettings.json` съдържа празен списък).

Как собственикът на системата добавя първоначалните администратори (без да ги записва в GitHub):
1. **Docker Compose (препоръчително):** във файла `.env` до `docker-compose.yml` на сървъра (той е в `.gitignore`) добавете `REGULATORY_ADMINISTRATORS=ime@firma.bg;drug@firma.bg` и изпълнете `docker compose up -d`. `docker-compose.yml` го подава като `Regulatory__Administrators`.
2. **Променлива на средата без Docker:** `Regulatory__Administrators=ime@firma.bg;drug@firma.bg` или поотделно `Regulatory__Administrators__0=ime@firma.bg`.
3. **Файл само на сървъра:** `appsettings.Production.json` до приложението със `{"Regulatory": {"Administrators": ["ime@firma.bg"]}}` (не се добавя в репото).
4. Рестартирайте приложението и проверете в лога реда „Regulatory Intelligence Center: N administrator(s) configured“. Имейлът трябва да е потребителското име, с което лицето влиза в AccAIWeB. Одобрението на промени изисква второ лице, затова са нужни поне двама администратори.

**OCR не е активиран.** Не се приема, че всеки PDF има текст. PDF без извличаем текст получава `NeedsManualReview`; анализът е `NeedsManualReview` без находки и предложения; създава се известие „Документ за ръчен преглед“ с връзка към оригинала; оригиналът остава в архива (write-once, SHA-256) за последваща обработка. Бутонът „Опитай извличане на текста отново“ използва интерфейса `IOcrEngine`; когато бъде регистриран безплатен двигател (напр. Tesseract), документите могат да се обработят без промени в модула. Платена OCR услуга не е добавяна.

**Недостъпни източници.** Всеки източник има запис в `RegulatorySourceStates`. При неуспех: `SourceUnavailable`, час на неуспеха, причина, брой поредни неуспехи, известие при първия неуспех и запис в журнала. Една проверка прави най-много 4 опита (RetryPolicy с експоненциално изчакване); след неуспех планираните проверки изчакват 30 мин., 1 ч., 2 ч. … до 24 ч., а „Провери сега“ не чака. При възстановяване статусът става „достъпен“ и се записва последният успешен контакт. Неуспешната проверка прави изпълнението „частично неуспешно“, а не „успешно“.

**Ръчно добавяне.** В раздел „Източници и ръчно добавяне“ администраторът качва PDF/HTML/текст и посочва официалния адрес (само dv.parliament.bg, nra.bg, nssi.bg, minfin.bg, eur-lex.europa.eu) и датата на публикуване. Пазят се файлът (write-once), SHA-256, адресът, датата, името на файла, кой го е качил и бележка; действието се записва в журнала. Документът се анализира като останалите, но източникът му е непотвърден, докато **друго** отговорно лице не натисне „Потвърди източника“. Дотогава одобрението на правило от него връща `NeedsLegalReview` с причина „Няма проверен оригинален източник“. Нова версия на правило може да се подготви и от ръчно добавен документ, без изтегляне по адрес.

## 9. Ограничения

* **OCR** не е включен (виж т. 8).
* **НАП, МФ и EUR-Lex** не са достъпни автоматично от средата на разработка; на production сървъра може да са достъпни, но това не е проверено. Те се следят само за достъпност; съдържанието им се добавя ръчно.
* **Изчисленията по ДДС и ЗКПО** още ползват статичните си таблици; машината пази правилата за тях (праг за регистрация, праг за ДМА), но само ведомостите (осигуровки, ДДФЛ, МРЗ) четат от машината. Минималният осигурителен доход по икономически дейности остава статичен.
* **Логическите промени** създават клон и draft PR само с конфигуриран GitHub token (не е проверено в средата); без него предложението остава в центъра със статус и техническо описание.
* **Имейл известията** работят само с конфигуриран SMTP (не е проверено в средата); известията в приложението работят винаги.
* **Анализаторът** е детерминистичен и разпознава стандартните формулировки на ЗИД и постановления; нестандартен текст отива за правна проверка, вместо да се гадае. AI е изключен по подразбиране.
* **Първото пускане** обработва само последните 3 броя; по-старите се отбелязват като видени, без да се изтеглят.
* Сайтът на ДВ е JSF; промяна на разметката му ще изисква промяна на парсерите (тестът с реални откъси ще я хване). Пълнотекстовото търсене на ДВ не е интегрирано.
* Разрешените мрежови адреси в средата на разработка бяха разширени с dv.parliament.bg, nra.bg, www.nssi.bg и eur-lex.europa.eu само за проверките.
