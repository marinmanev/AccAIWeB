# SAF-T в AccAI – техническа документация

Последна проверка: 19.12.2026. Официалните файлове и техните SHA-256 са в [official/README.md](official/README.md).

## Версия на схемата

| Версия | Подаване от | Подаване до | Основание | Файл в AccAI |
|--------|-------------|-------------|-----------|--------------|
| 1.0.1 | не е посочено в заповедите (непотвърдено) | 31.03.2026 | Заповед № З-ЦУ-30-1085/25.07.2025, изм. № З-ЦУ-30-1247/25.08.2025 | няма |
| 1.0.2 | 01.04.2026 | 31.10.2026 | Заповед № З-ЦУ-30-359/27.02.2026 | няма (НАП не го публикува в архива) |
| 1.0.3 | 01.11.2026 | – | Заповед № З-ЦУ-30-1797/13.10.2026 | вграден, идентичен с официалния |

Приложение № 3 (Format Reporting) остава **1.0.1**.

**Файлът се проверява по версията, действаща на датата на подаване**, не на отчетния период. Коригиращ файл за по-ранен месец също се проверява по схемата към датата на подаването му. Страницата SAF-T има поле „Дата на подаване“ (по подразбиране днес) и показва коя версия се прилага. Ако за тази дата се изисква версия, за която AccAI няма официален файл, проверката отказва. Файлът не се проверява спрямо друга версия.

Коренният атрибут на официалния XSD 1.0.3 е `version="1.0.2"`, а targetNamespace е `mf:nra:dgti:dxxxx:declaration:v1`. AccAI разпознава версията по съдържание (`NapSchemaStore.ContentVersion`: наличие на `NonDepreciableAssetDetails`).

## Промени в 1.0.3, сверени с официалния XSD и xlsx

| ID | Елемент | Промяна | XSD 1.0.3 | AccAI |
|----|---------|---------|-----------|-------|
| MF.A.45 | NumberMonthsDepreciationDuring | тип SAFshorttextType → nonNegativeInteger | `xs:nonNegativeInteger` | тест: 0 и 12 валидни; -1, 1.5 и текст невалидни |
| MF.A.9.1 | NonDepreciableAssetDetails | нов елемент (MF.A.49–54), алтернатива (choice) на Valuations | 6 задължителни суми | тест: валиден сам; двата заедно или нито един – невалидно |
| MF.A.36 | CategoryTaxDepreciable | стойности 0–7 | `xs:integer` 0..7 | тест: 0, 1, 7 валидни; -1, 8, 3.5 и A невалидни |
| MF.A.8 | StartUpDate | Mandatory → Optional | `minOccurs="0"` | тест: актив без StartUpDate е валиден |
| S.CI.1 | ContactPerson | Mandatory → Optional | `minOccurs="0"` в ContactInformationStructure | **експортът е променен**: ContactPerson се пише само при попълнен МОЛ; МОЛ вече не е задължителен за SAF-T |
| S.PN.8 | OtherTitles | Mandatory → Optional | `minOccurs="0" maxOccurs="unbounded"` | тест: без и с две стойности е валидно |
| – | InvoiceSettlement | може да се повтаря в InvoiceStructure | `minOccurs="0" maxOccurs="unbounded"` | тест: три записа в една фактура са валидни; SettlementAmount е задължителен |

Активите (MF.A.*) са в **годишния** файл. AccAI създава само месечния файл, затова промените по активите са проверени срещу схемата, без да се генерират. InvoiceSettlement не се генерира: Приложение № 2 не уточнява дали в него се подават плащанията по фактурата или договорените условия за плащане, затова AccAI не го попълва по предположение.

## Header/Ownership (Приложение № 2, лист „5. Structures“, S.O.1–S.O.11)

- IsPartOfGroup: 1 – централа на местна група; 2 – централа на мултинационална група; 3 – част от местна група; 4 – част от мултинационална група; 5 – не.
- При код 3 или 4 елементите S.O.8–S.O.11 са задължителни. При едно крайно предприятие майка се попълва или българската част (наименование и ЕИК), или чуждестранната (кирилица, латиница, държава). Другата част получава „00“. Фирмата не може да е собственото си предприятие майка.
- При код 1, 2 или 5 в S.O.8–S.O.11 се подава „00“.
- **Отворено (NeedsNRAClarification, `SAFT_OWNERSHIP`):** S.O.7 UltimateOwnerNameCyrillicBG при код 1, 2 или 5. XSD го изисква, а бележката дава „00“ само за S.O.8–S.O.11. Официалните примерни файлове ползват код 1 с попълнени данни за предприятие майка, което противоречи на бележката. AccAI иска стойността от счетоводителя и не я попълва сам.
- BeneficialOwner* (S.O.2–S.O.6) са Optional. Действителният собственик се определя по ЗМИП. AccAI не събира тези данни и не ги подава.

Код: `src/AccAI.Data/Saft/SaftOwnershipRules.cs`; въвеждане в „Данни за фирмата“ → „SAF-T: собственост и група“ (падащо меню с официалните кодове).

## Месец без движения (`SAFT_EMPTY_MONTH`, NeedsNRAClarification)

XSD 1.0.3 и Приложение № 2 изискват поне един запис в GeneralLedgerEntries/Journal/Transaction, SalesInvoices/Invoice, PurchaseInvoices/Invoice и Payments/Payment (всички са Mandatory). Изключения за празни секции има в Приложение № 2 само за AnalysisTypeTable (MF.AT.1: подават се само началният и крайният таг) и за AssetTransactions (SD.AT.2: NumberOfAssetTransactions = 0). За месечните фактури, плащания и записи няма такова правило. Приложение № 3 също не урежда месец без дейност. Официалният месечен пример не съдържа празни секции. Затова трите сценария остават NeedsNRAClarification:

- **A.** Няма движения, има салда.
- **B.** Няма движения и салда.
- **C.** Няма дейност за целия период.

AccAI не създава фиктивни записи и не предлага невалиден файл за изтегляне. Липсата на дейност не се третира като освобождаване от подаване.

## Сравнение с официалните примери

- Трите примерни файла от архива са валидни спрямо XSD 1.0.3 (тест `Official_sample_files_are_valid_against_1_0_3`).
- Годишният пример съдържа NonDepreciableAssetDetails и CategoryTaxDepreciable в 0–7.
- Месечният файл на AccAI има същите секции в същия ред като официалния месечен пример. Изключение е незадължителната CorrespondingAccountsReport, която AccAI не създава. AuditFileVersion е същата.

## Променени C# класове и файлове

- `src/AccAI.Data/Saft/NapSchemaStore.cs`: `SaftSchemaVersion`, `SaftSchemaVersions` (таблица и избор по дата на подаване), `SchemaBytes(version)` и `SchemaSet(version)`; SHA-256 потвърден.
- `src/AccAI.Data/Saft/SaftExporter.cs`: `Validate(xml, submissionDate)`; ContactPerson само при МОЛ; Ownership чрез `SaftOwnershipRules`.
- `src/AccAI.Data/Saft/SaftOwnershipRules.cs` (нов).
- `src/AccAI.Data/Saft/SaftOpenQuestions.cs`: `SAFT_OWNERSHIP` е стеснен до S.O.7; доказателствата са обновени.
- `src/AccAI.Web/Components/Pages/Saft.razor`: дата на подаване, версия, бележка за SHA-256.
- `src/AccAI.Web/Components/Shared/CompanyDialog.razor`: официалните кодове IsPartOfGroup и правилата за „00“.
- XSD: без промяна (вграденото копие вече е официалното). Нов `docs/saft/official/` с оригиналните файлове.
- Тестове: `tests/AccAI.Tests/SaftSchema103Tests.cs` (нов), `SaftTests.cs` (код 3 и „00“), `tests/e2e/smoke.js` (версия по дата на подаване).
