# AUDIT_REMEDIATION_REPORT — AccAIWeB

Клон: `claude/project-thread-lthco2` (база `audit/account-security-tests` @ `6db223b`) · PR #5 (чернова, не е слят)
Дата на доклада: 18.12.2026 · Изпълнител: Claude (Opus 5.5)

> Нищо не е слято в `main` и PR #5 остава чернова, докато докладът не бъде прегледан.
> Нормативните стойности, които не са сверени с официален текст, са отбелязани изрично в кода (`NormativeRule.Confirmation`, `OpenQuestion`) и в раздел 10.

---

## 1. Установени проблеми

| # | Проблем | Модул |
|---|---------|-------|
| P1 | 12 теста падат на SQLite: `no such table: TaxDifferences` (липсваща миграция) и `near "FROM": syntax error` (SQL за таблица без колони освен Id). | AccAI.Data, Backup |
| P2 | Регистърът на данъчните разлики няма миграция и за PostgreSQL; при пренос, архив и изтриване на фирма тези таблици се губят. | Migrations, CompanyTransfer, DataTransfer |
| P3 | Данъчна разлика може да се запише без правно основание и документ; сторниранията могат да надхвърлят първоначалната сума; няма защита при едновременен запис; повреден регистър в импортиран файл се приема; липсва история и UI в Closing.razor. | ClosingService, Closing.razor |
| P4 | ТРЗ взема последната таблица за година, за която няма данни; липсват МРЗ 2027 (660 €), промяната на максималния осигурителен доход от 01.08.2026 (2111,64 → 2300 €) и правилото за МОД по дейности. | PayrollRates, PayrollCalculator, PayrollService |
| P5 | ЗКПО (ДВ бр. 110/2026): праг 1000 € за ДМА от 2027 г.; специалният режим за AI/HPC активи не е реализиран; пренасянето на загуби не е покрито с тестове за новите правила. | DepreciationCalculator, FixedAssetService, TaxLossCarryForward |
| P6 | SAF-T: попълва данните на самата фирма като краен собственик на група; схемата се разпознава по име, не по съдържание; празен/невалиден файл може да се изтегли; няма ясно съобщение, че файлът НЕ е подаден. | SaftExporter, NapSchemaStore, Saft.razor |
| P7 | ДДС: праговете нямат източник; липсва отделна регистрация по чл. 97г; оборотът в Съюза (100 000 €) и проверката за предходната година не са отделени. | VatTurnoverCalculator, VatService, Vat.razor |
| P8 | Закриване на офис / изтриване на фирма: ZIP се „изтегля“ и данните се трият веднага — без проверка, че архивът е цял, че съдържа всички данни и че потребителят го е запазил; няма възстановяване на офис от архив, отчет за съдържанието, история и указание за сроковете за съхранение. | Office.razor, Archive.razor, OfficeTransfer, CompanyTransfer |

## 2. Направени корекции

| # | Корекция | Комит | Доказващи тестове |
|---|----------|-------|-------------------|
| P1 | Миграции `TaxDifferenceRegister` (SQLite + PG). `DataTransfer.SelectSql/InsertSql` дават валиден SQL за таблици само с `Id` (`SELECT Id`, `DEFAULT VALUES`). Липсваща таблица в източника → „Повреден файл“. | `749a3f1` | `MigrationTests.Row_copy_sql_is_valid_when_a_table_has_no_columns_besides_the_id`, `…Both_databases_have_the_tax_difference_migration`, `…An_existing_database_upgrades_to_the_tax_difference_register`, 12-те възстановени теста в `BackupTests`/`CompanyTransferTests` |
| P2 | Данъчните разлики и сторниранията се пренасят при експорт/импорт/изтриване/архив; тест, че планът за пренос покрива всяка таблица с `CompanyId`. | `749a3f1` | `MigrationTests.Every_table_in_the_transfer_plan_exists_in_the_model`, `…Sqlite_/Postgres_migrations_cover_the_whole_model`, `CompanyTransferTests.Deleting_a_company_removes_all_its_rows_and_nothing_else` |
| P3 | Задължителни основание и документ; `TaxDifferenceRegisterValidator` (структурни и документни грешки); сума на сторниранията ≤ първоначалната; `Revision` като concurrency token (миграция `TaxDifferenceRevision`); история от AuditLog; блокиращи проверки преди приключване на година; невалиден регистър във файл → нищо не се импортира; пълен UI в Closing.razor. | `d9128c9` | `TaxDifferenceTests` (10 теста), напр. `Reversals_cannot_exceed_the_original_amount`, `Two_users_reversing_at_the_same_time_cannot_over_reverse`, `An_edit_based_on_an_old_revision_is_refused`, `A_company_file_with_a_damaged_register_is_not_imported`, `Closing_is_blocked_by_undocumented_or_inconsistent_differences` |
| P4 | `RegulatoryDataMissingException` извън проверените периоди (без fallback); таблица `MinimumWage` (2026: 620,20 €; 2027: 660 €); ЗБДОО 2026 с два периода (2111,64 / 2300 €); МОД по таблица 1А за 08–12.2026 или ръчен МОД с източник; проверка на МРЗ при назначаване и при изчисляване; миграция `PayrollMinimumInsurableIncome`; UI показва периода и източника. | `6591303` | `PayrollRegulatoryTests` (12 метода, част са Theory), напр. `Maximum_insurable_income_is_2111_64_until_July_and_2300_from_August_2026`, `Rates_are_refused_outside_the_verified_periods`, `Payroll_for_an_unsupported_year_is_refused_with_a_clear_message`, `Part_time_employee_is_insured_on_the_prorated_minimum_insurable_income`, `Contract_terminated_mid_month_is_paid_only_for_days_under_contract` |
| P5 | Праг 357,90 € (700 лв.) до 2026 г. и 1000 € от 2027 г.; под прага данъчният план = счетоводния; AI/HPC режим само при изрично отбелязване + документи, двойна норма (до 100 %) само за 2027–2029; миграция `FixedAssetAiHpcRegime`; тестове за загубите (5 години за 2026, 70 % и FIFO от 2027). | `27051e6` | `ZkpoRulesTests` (20 случая), напр. `Below_the_threshold_tax_follows_the_accounting_depreciation`, `Special_regime_is_never_applied_automatically_to_computers_or_servers`, `Special_regime_doubles_the_rate_only_in_2027_to_2029`, `From_2027_the_deduction_is_capped_at_70_percent_and_applied_oldest_first` |
| P6 | Полета за собственост/група във фирмата (миграция `SaftOwnership`), без автоматично попълване на фирмата като собственик; разпознаване на схемата по съдържание + SHA-256; файл с грешки не се изтегля; имена `SAFT_{ЕИК}_{yyyyMM}.xml`; проверка на корен и namespace; съобщение „Файлът НЕ е подаден“ и следващи стъпки. | `afbe692` | `SaftTests.The_company_is_never_reported_as_its_own_group_parent`, `…Invalid_documents_are_rejected_by_the_schema`, `…File_names_carry_the_eik_and_period_in_ascii`, `…Built_in_schema_is_identified_by_content_not_by_name_or_attribute` |
| P7 | `VatRegistrationRules`: праг по години с член, ДВ, период и дата на проверка; чл. 97г като отделна регистрация (срок 7 дни преди данъчното събитие, само от 01.01.2027, независимо от оборота); оборот в Съюза 100 000 € като отделно правило; предходната година в годишния мониторинг; UI в Vat.razor. | `cc36043` | `VatRegistrationRulesTests` (15 случая): `Turnover_equal_to_the_threshold_is_not_an_exceedance_and_one_cent_more_is` (2026–2029), `Exceedance_on_31_December_gives_a_deadline_in_the_next_year`, `Article97g_deadline_is_seven_days_before_the_chargeable_event_regardless_of_turnover`, `Article97g_is_not_applied_before_it_enters_into_force`, `Union_limit_is_exceeded_only_above_100000`, `Annual_turnover_reports_previous_year_exceedance_separately` |
| P8 | `manifest.json` със SHA-256 на всеки файл в ZIP; `OfficeTransfer.VerifyAsync` (ZIP се отваря, контролни суми, всеки .accai е валиден и има същия брой записи като живите данни, всяка фирма точно веднъж, брой потребители/записи в дневника); `DeleteAsync(db, archive)` проверява отново в транзакцията на изтриването; `CompanyTransfer.DeleteVerifiedAsync` (публичното изтриване без архив е `internal`); замяна при импорт само с проверен архив на заменяната фирма; запис в дневника на офиса (име, ЕИК, SHA-256, брой записи); `RestoreCompaniesAsync` (всичко или нищо); отчет за съдържанието и срокове за съхранение (`RetentionRules`); UI на три стъпки: подготви+провери+изтегли → качи обратно запазения файл (SHA-256 трябва да съвпада) → потвърди съхранението и напиши име/ЕИК. | `c889a85` | `ArchiveSafetyTests` (6): `An_office_is_not_closed_without_an_archive_or_with_a_broken_one` (липсващ, отрязан, променен, непълен архив, без manifest), `An_archive_made_before_a_change_does_not_allow_deleting_the_newer_data`, `The_archive_report_lists_contents_hash_and_retention_dates`, `Retention_periods_are_fifty_years_for_payroll_and_ten_for_registers`, `A_closed_office_is_restored_from_its_archive_into_a_new_office`, `A_company_is_deleted_only_with_a_matching_archive_and_the_deletion_is_logged`; E2E стъпки `delete company with verified copy`, `restore company from office archive`, `close office with verified archive`, `closed office cannot sign in` |

Принцип за доказване: всеки нов тест пада на кода преди корекцията (липсваща таблица/миграция, липсващ API или поведение, което корекцията забранява) и минава след нея. За P1 падането е видимо в историята на CI на базовия клон; за P3–P8 тестовете проверяват поведение, което старият код разрешава (напр. изтриване без архив, сторниране над сумата, fallback към последната таблица).

## 3. Променени файлове (без генерираните `*.Designer.cs` и snapshot файловете)

- **Core:** `Closing/TaxDifferenceRegisterValidator.cs` (нов), `Entities/TaxDifference.cs`, `Entities/Payroll.cs`, `Payroll/PayrollRates.cs`, `Payroll/PayrollCalculator.cs`, `Assets/DepreciationCalculator.cs`, `Entities/FixedAsset.cs`, `Entities/Company.cs`, `Vat/VatRegistrationRules.cs` (нов), `Vat/VatTurnoverCalculator.cs`, `NormativeRule.cs` (нов), `Archiving/RetentionRules.cs` (нов)
- **Data:** `AccAI.Data.csproj`, `AccAIDbContext.cs`, `Backup/DataTransfer.cs`, `Backup/CompanyTransfer.cs`, `Backup/CompanyArchive.cs` (нов), `Backup/OfficeTransfer.cs`, `Services/ClosingService.cs`, `Services/PayrollService.cs`, `Services/FixedAssetService.cs`, `Services/CompanyService.cs`, `Services/VatService.cs`, `Saft/SaftExporter.cs`, `Saft/NapSchemaStore.cs`, миграции (раздел 4)
- **Web:** `Pages/Closing.razor`, `Pages/Payroll.razor`, `Pages/FixedAssets.razor`, `Pages/Saft.razor`, `Pages/Vat.razor`, `Pages/Office.razor`, `Pages/Archive.razor`, `Shared/CompanyDialog.razor`, `Shared/ArchiveReportView.razor` (нов), `wwwroot/app.css`
- **Tests:** `TestDb.cs`, `BackupTests.cs`, `CompanyTransferTests.cs`, `PayrollTests.cs`, `SaftTests.cs`, нови: `MigrationTests.cs`, `TaxDifferenceTests.cs`, `PayrollRegulatoryTests.cs`, `ZkpoRulesTests.cs`, `VatRegistrationRulesTests.cs`, `ArchiveSafetyTests.cs`, `SaftSchema103Tests.cs`, `AccAI.Tests.csproj` (официалните примери като тестови файлове); E2E `tests/e2e/smoke.js`
- **SAF-T 1.0.3 (раздел 14):** `Saft/NapSchemaStore.cs`, `Saft/SaftExporter.cs`, `Saft/SaftOpenQuestions.cs`, `Saft/SaftOwnershipRules.cs` (нов)
- **Документация:** `AUDIT_REMEDIATION_REPORT.md`, `docs/saft/SAFT_TECHNICAL.md` (нов), `docs/saft/official/` (официални файлове на НАП, непроменени, с README и SHA-256)

## 4. Миграции

Всички са генерирани с `dotnet ef migrations add` поотделно за двата доставчика; `has-pending-model-changes` е чист и се проверява и от `MigrationTests` при всяко пускане.

| Миграция | SQLite | PostgreSQL | Съдържание |
|----------|--------|------------|------------|
| TaxDifferenceRegister | `20261218224828` | `20261218224838` | Таблици `TaxDifferences`, `TaxDifferenceReversals` (FK Restrict), индекси |
| TaxDifferenceRevision | `20261218225803` | `20261218225816` | `TaxDifferences.Revision` (concurrency token) |
| PayrollMinimumInsurableIncome | `20261218230900` | `20261218230910` | `Employees.MinimumInsurableIncomeOverride`, `…Source` |
| FixedAssetAiHpcRegime | `20261218231538` | `20261218231545` | 6 полета за AI/HPC режима |
| SaftOwnership | `20261218232159` | `20261218232211` | 6 полета за собственост/група в `Companies` |

Фаза 6 не добавя миграции (manifest и проверка са във файла на архива; историята използва съществуващия `AuditLog`).

| RetentionRegister | `20261219002409` | `20261219002417` | Таблица `RetentionRecords` (категория, година, RetentionStartDate, RetentionYears, LegalBasis, EarliestReviewDate, LegalHold, статус, преглед); уникален индекс CompanyId+категория+година; пренася се с фирмата |

## 5. Тестове

- Unit/integration (xUnit): **317** теста (от 200 в началото). Нови файлове: виж раздел 3.
- E2E (Playwright, `tests/e2e/smoke.js`): 39 стъпки, от които нови — `tax difference register`, `payroll normative period`, `vat art. 97g deadline`, `delete company with verified copy`, `restore company from office archive`, `sign in again`, `close office with verified archive`, `closed office cannot sign in`.
- Нито един тест не е изключен, пропуснат или отслабен. Променени очаквания в съществуващи тестове: имената в ZIP на офиса включват `manifest.json`; замяната и изтриването на офис в тестовете подават архив (новото изискване).

## 6. Резултати на SQLite

`dotnet test -c Release` → **Passed 317 / 317**, Failed 0, Skipped 0 (локално, 19.12.2026, след корекцията SAF-T 1.0.3 по раздел 14).

## 7. Резултати на PostgreSQL

`ACCAI_TEST_POSTGRES="Host=localhost;Username=accai;Password=accai" dotnet test -c Release` → **Passed 317 / 317** (PostgreSQL 16, локално). Всеки тест работи в собствена нова база.

## 8. Docker и браузър

- **Браузър (локално):** web приложението (SQLite) е стартирано на `http://127.0.0.1:5080`; `node tests/e2e/smoke.js` → **ALL OK** (всички 39 стъпки, вкл. закриване на офис с проверен архив).
- **GitHub Actions** (jobs `test`, `browser`, `docker`): успешни за всеки комит от `749a3f1` до `c889a85` (runs 50405745958 … 50412500296). Резултатът за комита с този доклад и разширения smoke.js е в PR #5.
- **Docker локално:** `docker build` не можа да бъде изпълнен в средата за разработка — `dotnet restore` в контейнера няма достъп до `api.nuget.org` (мрежово ограничение на средата, грешка NU1301). Docker образът се изгражда в CI (job `docker`, успешен за всички комити до `c889a85`).

## 9. Проверени източници

| Правило | Източник | Член | В сила | Проверено | Ниво |
|---------|----------|------|--------|-----------|------|
| МРЗ 2026: 620,20 €, 3,74 €/ч | ПМС, ДВ (dv.parliament.bg idMat=238961) | — | 01.01.2026 | 18.12.2026 | официален текст |
| МРЗ 2027: 660 €, 3,98 €/ч | ПМС № 235/29.10.2026, ДВ бр. 100/03.11.2026 (idMat=247238) | — | 01.01.2027 | 18.12.2026 | официален текст |
| Макс. осигурителен доход 2111,64 / 2300 € | ЗБДОО 2026, ДВ бр. 68/28.07.2026 (idMat=244982) | чл. 9, т. 1 и т. 2 | 01.01.–31.07.2026 / 01.08.–31.12.2026 | 18.12.2026 | официален текст |
| МОД по дейности 08–12.2026 | ЗБДОО 2026, приложение 1А | чл. 9 | 01.08.2026 | 18.12.2026 | официален текст |
| Праг ДМА 1000 €, AI/HPC режим, загуби | ЗИД ЗКПО, ДВ бр. 110/08.12.2026 (idMat=248012) | § 1, § 2, § 48, § 49, § 50, § 56 | 01.01.2027 | 18.12.2026 | официален текст |
| ДДС праг 60 000 / 70 000 / 75 000 € | ЗИД ЗДДС, ДВ бр. 110/08.12.2026 (idMat=248036) | чл. 96, ал. 7 (нова) | 01.01.2027/2028/2029 | 18.12.2026 | официален текст |
| Регистрация по чл. 97г, срок 7 дни преди данъчното събитие | ЗИД ЗДДС, ДВ бр. 110/2026 | чл. 97г (нов) | 01.01.2027 | 18.12.2026 | официален текст |
| ДДС праг 2026: 51 130 €, текуща и предходна година, 7-дневен срок, дата на регистрация | ЗИД ЗДДС, ДВ бр. 115/30.12.2025 | чл. 96, ал. 1 и ал. 6, т. 1; чл. 103, т. 1; чл. 168в | 01.01.2026 | 18.12.2026 | вторични (kik-info.com, trudipravo.bg) |
| Оборот в Съюза 100 000 €, суфикс „-EX“ | ЗИД ЗДДС, ДВ бр. 115/2025; Директива 2006/112/ЕО чл. 284 (изм. 2020/285) | чл. 168е, чл. 168в, ал. 11 | 01.01.2026 | 18.12.2026 | вторични |
| SAF-T схема 1.0.3, Приложения № 1–3 | Заповед на НАП № З-ЦУ-30-1797/13.10.2026 (чл. 71к, ал. 4 ДОПК), nra.web.egov.bg/bg/documents/5269–5272 | т. 1 и т. 2 | 01.11.2026 (по дата на подаване) | 19.12.2026 | официален текст; вграденият XSD е идентичен (SHA-256 a152c5d0…188f) |
| SAF-T схема 1.0.2 | Заповед № З-ЦУ-30-359/27.02.2026 (nra.web.egov.bg/bg/documents/5280) | т. 1–3 | 01.04.2026 – 31.10.2026 | 19.12.2026 | официален текст; самата схема не е публикувана в архива на НАП |
| SAF-T Ownership S.O.1–S.O.11 | Приложение № 2 v1.0.3, лист „5. Structures“ | S.O.1, S.O.7 | 01.11.2026 | 19.12.2026 | официален текст |
| Съхранение: ведомости 50 г., регистри и ФО 10 г. | Закон за счетоводството (ДВ бр. 95/2015) | чл. 12, ал. 1, т. 1–2 | 01.01.2016 | 18.12.2026 | вторични (kik-info.com фиш I.V.4, trudipravo.bg) |

Всяко правило в кода носи тези данни (`NormativeRule`, `PayrollRates.Source/LastVerified`, `MinimumWage.Source`), а UI ги показва при изчисленията.

## 10. Оставащи рискове и непотвърдени въпроси

1. **ЗБДОО 2027** не е обнародван (потвърдено от отговорното лице, 19.12.2026) → ставки, максимален доход и МОД за 2027 г. **не са въведени**, окончателната ведомост за 2027 г. спира с ясно съобщение; има **предварително (неокончателно) изчисление**, което не се записва (раздел 13, т. 1).
2. **МРЗ 2025 (550,66 €):** номерът на акта и броят на ДВ не са сверени (отбелязано в кода).
3. **ДДС:** праговете 2026–2029 са потвърдени от отговорното лице по ДВ. Оборотът в Съюза **не се изчислява автоматично** — нужни са данни за доставките във всички държави членки; условията на държавата, в която се ползва освобождаването, не се проверяват.
4. **Преход 2026 → 2027 за ДДС:** законът няма преходно правило за лица, регистрирани през 2026 г. на прага 51 130 €; позиция на НАП не е публикувана. Проверката за предходна година за 2026 г. не е налична (2025 г. е по стария 12-месечен режим, който калкулаторът не моделира).
5. **чл. 97г при аванси по предварителен договор:** срокът тече от първото плащане — функцията приема датата на данъчното събитие, която потребителят трябва да въведе съответно.
6. **SAF-T:** официалният пакет 1.0.3 е изтеглен и сверен (раздел 14). Остават **NeedsNRAClarification**: `SAFT_EMPTY_MONTH` (Приложение № 2 няма правило за празни месечни секции) и `SAFT_OWNERSHIP`, вече само за S.O.7 при код 1, 2 или 5. Схемите 1.0.1 и 1.0.2 не са публикувани от НАП → файл с дата на подаване преди 01.11.2026 не може да се провери, докато не бъде заредена официалната схема. Годишният файл (активи, MF.A.*) и файлът при поискване не са реализирани; InvoiceSettlement и BeneficialOwner* не се генерират.
7. **ЗКПО загуби:** загубите от 2016–2020 г. се третират като изтекли по § 48 — тълкуване, което изисква потвърждение.
8. **Срокове за съхранение:** правилото по ЗСч чл. 12 и началото на срока са потвърдени от отговорното лице. Специалните срокове по ДОПК и КСО не се изчисляват автоматично: прегледът изисква изрично потвърждение, че са проверени.
9. **Закриване на офис:** историята на офиса се изтрива заедно с него (по дизайна за GDPR); следата остава в сървърния лог (SHA-256, брой фирми, потребител). Постоянен регистър на закритите офиси изисква отделна таблица — не е добавен. Потребителите не се възстановяват от архив (няма пароли).
10. **Docker** не е изграден локално (мрежово ограничение); разчита се на CI.
11. **Големи архиви:** проверката зарежда ZIP и всеки .accai файл в паметта; лимит за качване 500 MB (офис) / 200 MB (фирма).

## 11. Инструкции за внедряване и миграция

1. Направете резервно копие на базата (SQLite файл или `pg_dump`).
2. Слейте PR #5 в `audit/account-security-tests`, а след преглед — в `main` (нищо не е слято автоматично).
3. Миграциите се прилагат автоматично при старт (`Database.Migrate`). Ръчно: `dotnet ef database update -p src/AccAI.Data -s src/AccAI.Data` (SQLite) или `-p src/AccAI.Data.Postgres -s src/AccAI.Data.Postgres` (PostgreSQL).
4. След миграция: всички съществуващи данъчни разлики без основание/документ ще блокират приключването на съответната година — попълнете ги в „Годишно приключване“.
5. Служители със заплата до 31.07.2026 или след 01.08.2026 без МОД по таблица 1А: въведете ръчен МОД с източник в картона на служителя (иначе ТРЗ спира с обяснение).
6. ZIP архиви на офис от преди тази версия нямат `manifest.json` и не могат да се използват за закриване — изтеглете нов архив.
7. Проверка след внедряване: `curl /health`, после `ACCAI_URL=… node tests/e2e/smoke.js` срещу тестов екземпляр (скриптът създава и закрива тестов офис).

## 12. Оценка на готовността

- **Готово за преглед:** всички 7 фази са реализирани с тестове; 317/317 на SQLite и PostgreSQL; E2E „ALL OK“; CI зелен до `c889a85`.
- **Не е готово за продукция без:** (а) преглед на този доклад; (б) въвеждане на ЗБДОО 2027 след обнародването (окончателната ведомост за януари 2027 г. дотогава е блокирана); (в) указание от НАП по двата SAF-T въпроса (празен месец; S.O.7 при код 1, 2, 5); (г) зелен CI за последния комит.
- **Препоръка:** сливане след преглед, като въвеждането на ЗБДОО 2027 се направи като отделна промяна веднага след обнародването му.

## 13. Решения на отговорното лице по отворените въпроси (19.12.2026)

| # | Решение | Изпълнение | Комит | Тестове |
|---|---------|------------|-------|---------|
| 1 | ЗБДОО 2027 не е обнародван; без проектни стойности и без копиране на 2026; окончателните изчисления остават блокирани; въвеждането на служители и предварителните изчисления с потвърдени параметри са разрешени и обозначени като неокончателни; историческите ведомости не се променят. | `PayrollCalculator.Earnings` (бруто без осигуровки), `PayrollService.PreliminaryAsync` (не записва нищо; изчислява дни, основна заплата, стаж, отпуск, бонус и проверката за МРЗ 660 €; осигурителен доход, осигуровки, ДДФЛ, нето и болничните за сметка на работодателя са изброени като неизчислени). Бутон „Предварително изчисление“ с етикет „НЕОКОНЧАТЕЛНО“ в Payroll.razor. След обнародване на ЗБДОО 2027 се добавя нов ред в `PayrollRates` с дати на действие; старите редове не се променят. | `f9cd395` | `PayrollRegulatoryTests.Employees_can_be_hired_for_2027_against_the_confirmed_minimum_wage`, `…Preliminary_payroll_for_2027_computes_only_confirmed_amounts_and_saves_nothing` (декемврийската ведомост остава непроменена), `…Payroll_for_an_unsupported_year_is_refused_with_a_clear_message` |
| 2 | Национални прагове 51 130 / 60 000 / 70 000 / 75 000 €; 100 000 € за режима в ЕС е отделно правило. | Праговете са версионирани по години в `VatRegistrationRules.NationalThreshold` с член, ДВ, период и дата на проверка; 2026 е отбелязан `ConfirmedByResponsiblePerson`. `CheckEuSmeScheme` проверява оборота в Съюза за предходната и текущата година отделно от националния праг и изброява непроверените условия на държавата членка. Годишният мониторинг показва и предходната година с нейния праг. | `f9cd395` (по-рано `cc36043`) | `VatRegistrationRulesTests`: граници за всяка година, `Eu_sme_scheme_checks_the_union_limit_for_the_previous_and_the_current_year`, `Exceedance_late_in_2027_shows_as_previous_year_in_2028_with_each_years_threshold`, `Union_limit_is_exceeded_only_above_100000` |
| 3 | IsPartOfGroup: само официални стойности; при непотвърдено поведение — NeedsNRAClarification. | **Обновено в раздел 14:** след изтеглянето на Приложение № 2 кодовете 1–5 и правилото за „00“ са внедрени; отворено е само S.O.7 при код 1, 2, 5. Първоначално: XSD 1.0.3 (официалната схема) допуска само 1–5 и изисква петте елемента UltimateOwner*; BeneficialOwner* са незадължителни. Значенията на кодовете са в Приложение № 2, което не беше достъпно → `SaftOpenQuestions.Ownership` със статус **NeedsNRAClarification**: без стойност по подразбиране, без показани значения, файлът не се създава, докато счетоводителят не въведе кода сам; BeneficialOwner* не се попълват. | `eb88cbe` | `SaftTests.The_company_is_never_reported_as_its_own_group_parent`, `…Company_without_activity_for_the_whole_period_is_not_treated_as_exempt` (статусите) |
| 4 | Месец без движения: без фиктивни записи; три сценария; при невалидна схема — NeedsNRAClarification; липсата на дейност не е освобождаване. | XSD 1.0.3: GeneralLedgerEntries/Journal/Transaction, Customer, Supplier, Invoice (продажби и покупки) и Payment са с minOccurs=1; NumberOfEntries допуска 0; салдата се подават в GeneralLedgerAccounts независимо от транзакциите. `SaftExporter.ActivityAsync` разграничава: с движения / без движения със салда / без движения и салда / без дейност за целия период. Грешки, които са само празни задължителни секции → **NeedsNRAClarification**; други грешки остават „Невалиден“. Установено допълнително: и месец с продажби, но без плащане или покупка, е невалиден по схемата — също NeedsNRAClarification. | `eb88cbe` | `SaftTests.Month_without_transactions_but_with_balances_needs_nra_clarification_and_keeps_the_balances`, `…Month_without_transactions_or_balances_in_an_active_year_needs_nra_clarification`, `…Company_without_activity_for_the_whole_period_is_not_treated_as_exempt`, `…Month_with_a_sale_but_no_payment_or_purchase_needs_nra_clarification_not_padding` |
| 5 | ЗСч чл. 12; начало 1 януари на следващия отчетен период; полета; без автоматично изтриване; PendingRetentionReview; специални срокове; удължаване. | `RetentionRecord` (RetentionCategory, RetentionStartDate, RetentionYears, LegalBasis, EarliestReviewDate, LegalHold + основание и дата, статус, преглед), `RetentionService` (регистър от данните, преминаване в PendingRetentionReview, задържане/удължаване, преглед само с потвърдени специални срокове по ДОПК и КСО; нищо не се изтрива). Фирма или офис под задържане не се изтрива от сървъра. UI в „Архив“. | `994cb61` | `RetentionTests` (6): `Periods_start_on_1_January_of_the_following_year` (2026 → 01.01.2027, преглед от 01.01.2077 / 01.01.2037), `An_expired_period_goes_to_review_and_nothing_is_deleted`, `A_legal_hold_keeps_the_record_and_can_extend_the_period`, `Review_requires_the_special_periods_check_and_only_marks_the_record`, `A_company_under_legal_hold_is_not_deleted_even_with_a_verified_archive`, `Register_is_built_from_the_data_once` |
| 6 | Източник, член/алинея/точка, дата на влизане в сила, период, история, тестове; без непотвърдени стойности; NeedsNRAClarification за неразрешените въпроси. | `NormativeRule` (източник, член, EffectiveFrom/EffectiveTo, LastVerified, ниво на потвърждение) и `RegulatoryQuestion` (статус NeedsNRAClarification / NeedsLegalReview / Resolved). Историята на версиите е в таблиците по периоди (нов ред за нов период, старите не се променят) и в git. Пълен регистър с одобрение е предмет на отделната работа по Regulatory Intelligence Center. | `f9cd395`, `eb88cbe`, `994cb61` | всички горни |

Резултати след решенията: SQLite **284/284**, PostgreSQL **284/284**, `has-pending-model-changes` чист за двете бази, E2E `smoke.js` **ALL OK**.

## 14. Корекция на SAF-T модула – задължителна версия 1.0.3 (19.12.2026)

**Комит:** `2084d12`. **Основание:** Заповед № З-ЦУ-30-1797/13.10.2026 на изпълнителния директор на НАП (чл. 71к, ал. 4 ДОПК). Файловете се подават по 1.0.3 считано от 01.11.2026. Подробности: [docs/saft/SAFT_TECHNICAL.md](docs/saft/SAFT_TECHNICAL.md); официални файлове и SHA-256: [docs/saft/official/README.md](docs/saft/official/README.md).

| Задача | Резултат |
|--------|----------|
| Изтегляне на оригиналния пакет | Изтеглени на 19.12.2026 от nra.web.egov.bg/bg/documents/5269–5272 и intrastat.bg (заповедта): `SAFT_BG_Schema_V_1.0.3.rar` (SHA-256 `dd055c83…1e6b`), `SAF-T_BG_Structure_Definition_V_1.0.3.xlsx` (`e5ca32b5…a2a8`), `SAF-T_BG_Format_Reporting_V_1.0.1.pdf` (`d9e6cf0a…417f`), описанието на промените и заповедта. Пазят се непроменени в `docs/saft/official/1.0.3`. |
| Замяна на схемата | Не беше нужна: вграденият XSD е **байт по байт идентичен** с `BG_SAFT_Schema_V_1.0.3.xsd` от официалния архив (SHA-256 `a152c5d02f359d7d1c132121d82db63492eed23cf0475b85f27069a2074d188f`). `BuiltInSha256` вече е потвърден. |
| Атрибути, namespace, типове | targetNamespace `mf:nra:dgti:dxxxx:declaration:v1`. Коренният атрибут в официалния файл на НАП е `version="1.0.2"`, затова версията се разпознава по съдържание. Приложение № 3 остава 1.0.1. |
| Архив 1.0.2 | НАП не публикува `SAFT_BG_Schema_V_1.0.2.rar` в архива си, затова схемата не е налична и не е измислена. Архивирани са Заповед № З-ЦУ-30-359/27.02.2026 (1.0.2 от 01.04.2026) и описанието на промените в 1.0.2. |
| Седемте промени | Всички са сверени с официалния XSD и с листа Hist на xlsx (таблицата в SAFT_TECHNICAL.md) и имат тест. |
| Ownership | Приложение № 2, S.O.1–S.O.11: кодовете 1–5 с наименованията им; при 3/4 се попълва българската или чуждестранната част, а другата е „00“; при 1/2/5 S.O.8–S.O.11 са „00“. Внедрено в `SaftOwnershipRules`. Отворено остава S.O.7 при 1/2/5 (бележката не го покрива, а официалните примери ѝ противоречат) → **NeedsNRAClarification**, стойността се въвежда от счетоводителя. BeneficialOwner* (Optional, по ЗМИП) не се подават. |
| Празен месец | XSD и Приложение № 2 изискват поне един Transaction, Invoice (продажби и покупки) и Payment. Правило за празна секция има само за AnalysisTypeTable и AssetTransactions. Официалният месечен пример няма празни секции → сценарии A/B/C остават **NeedsNRAClarification**, без фиктивни записи. |
| Версия по дата на подаване | `SaftSchemaVersions.For(submissionDate)`: 1.0.1 до 31.03.2026, 1.0.2 от 01.04.2026 до 31.10.2026, 1.0.3 от 01.11.2026. `SaftExporter.Validate(xml, submissionDate)` проверява по версията към датата на подаване, включително за коригиращи файлове. Без официален файл за нужната версия проверката отказва и не ползва друга версия. UI: поле „Дата на подаване“. |
| Промяна в експорта | S.CI.1 ContactPerson е Optional → пише се само при попълнен МОЛ; МОЛ вече не е задължителен за SAF-T. Ownership се записва по правилата на Приложение № 2 (тестовата фирма вече е с код 3 и „00“ в чуждестранната част). |

**Тестове** (`tests/AccAI.Tests/SaftSchema103Tests.cs`, 30 нови случая):
- `Schema_version_is_chosen_by_submission_date`
- `A_corrective_file_for_an_earlier_period_is_checked_against_the_schema_on_the_submission_date`
- `Asset_with_depreciation_details_is_valid_and_StartUpDate_is_optional`
- `NonDepreciableAssetDetails_replaces_the_depreciation_details`
- `CategoryTaxDepreciable_accepts_only_0_to_7` (7 случая)
- `NumberMonthsDepreciationDuring_is_a_non_negative_whole_number` (5)
- `ContactPerson_is_optional_and_OtherTitles_may_repeat`
- `Header_contact_without_ContactPerson_is_valid_in_a_full_file`
- `InvoiceSettlement_may_appear_more_than_once_in_an_invoice`
- `Built_in_schema_is_byte_identical_to_the_official_1_0_3_file`
- `Official_sample_files_are_valid_against_1_0_3` (3)
- `Official_annual_sample_carries_the_1_0_3_asset_changes`
- `Generated_monthly_file_has_the_same_section_order_as_the_official_sample`
- `SaftOwnershipRulesTests` (8)

Сценариите A/B/C (`SaftTests`) се изпълняват спрямо 1.0.3. Нито един тест не е изключен.

**Резултати:** SQLite **317/317**, PostgreSQL **317/317**, `has-pending-model-changes` чист (няма промени в модела), E2E `smoke.js` **ALL OK** (включително смяна на версията по дата на подаване).

**Не е направено и защо:** годишният файл (активи) и файлът при поискване не се генерират. Затова промените MF.A.* са проверени само спрямо схемата. InvoiceSettlement не се генерира, защото Приложение № 2 не уточнява съдържанието му за плащания. Схемите 1.0.1 и 1.0.2 не са публикувани от НАП.
