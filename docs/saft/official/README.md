# Официални файлове на НАП за SAF-T (непроменени)

Файловете в тази папка са изтеглени без промяна от официалния сайт на НАП на **19.12.2026**. Не ги редактирайте. При нова версия добавете нова папка и запишете хешовете тук.

Правно основание: **Заповед № З-ЦУ-30-1797/13.10.2026** на изпълнителния директор на НАП (чл. 71к, ал. 4 ДОПК). Тя изменя Заповед № З-ЦУ-30-1085/25.07.2025 (изм. с № З-ЦУ-30-1247/25.08.2025 и № З-ЦУ-30-359/27.02.2026). Файловете се подават по версия 1.0.3 **считано от 01.11.2026**.

Страница на НАП: https://nra.web.egov.bg/bg/proekti/sistema-za-schetovodno-otchitane/sistema-za-schetovodno-otchitane

## 1.0.3 (в сила от 01.11.2026)

| Файл | Приложение | Източник | SHA-256 |
|------|------------|----------|---------|
| `1.0.3/SAFT_BG_Schema_V_1.0.3.rar` | № 1 – XSD и примерни XML | https://nra.web.egov.bg/bg/documents/5269 | `dd055c835679d51ff4a38c7dcfc9a100c6848f5357a7ec5926ecb2ae21551e6b` |
| `1.0.3/SAF-T_BG_Structure_Definition_V_1.0.3.xlsx` | № 2 – описание на структурата | https://nra.web.egov.bg/bg/documents/5270 | `e5ca32b5757c3b609694f53e32d541e1fc634404161ed1c9c9e6e18d0fc3a2a8` |
| `1.0.3/SAF-T_BG_Format_Reporting_V_1.0.1.pdf` | № 3 – формат (без промяна, остава 1.0.1) | https://nra.web.egov.bg/bg/documents/5271 | `d9e6cf0a4caff4f15946d504eb775e05a15d55edacd3ad264686172eb25f417f` |
| `1.0.3/Opisanie_na_promenite_Prilozhenie_1.pdf` | описание на промените в XSD 1.0.3 | https://nra.web.egov.bg/bg/documents/5272 | `4ca027f75e7374bd5420c6eeeb479cef630f74e491ce2bd3df49f1b321faa9f1` |
| `1.0.3/Zapoved_Z-CU-30-1797_13.10.2026.pdf` | заповедта | https://intrastat.bg/docs/saf-t/zapoved-2026-izmenenie-v1.0.3.pdf | `9c48fbaed9aca75673dd9f57ff10bc777b2bce952cfd047422ad6d7ef8311060` |

Съдържание на архива (`1.0.3/extracted/`, разархивирано с bsdtar, без промяна):

| Файл | SHA-256 |
|------|---------|
| `BG_SAFT_Schema_V_1.0.3.xsd` | `a152c5d02f359d7d1c132121d82db63492eed23cf0475b85f27069a2074d188f` |
| `VS_SAMPLE_AuditFile_Monthly_V_1.0.2.xml` | `35e554039ac3ce4e11fd2fa5afd4fdd7eb1233777739ce1936e45217d1815521` |
| `VS_SAMPLE_AuditFile_Annual_V_1.0.1.xml` | `cd25e3a14231c7686c1e37739528e30dc10f0842aded8dab7da964982dbf24dc` |
| `VS_SAMPLE_AuditFile_OnDemand_V_1.0.xml` | `ac50f723e9857ca6345b94e868d1f64fe5430cb78aa8859b0948ab41bed00b34` |

Вграденият в AccAI файл `src/AccAI.Data/Saft/BG_SAFT_Schema_V_1.0.3.xsd` е **байт по байт идентичен** с официалния XSD (същият SHA-256). Тестът `SaftOfficialPackageTests.Built_in_schema_is_byte_identical_to_the_official_1_0_3_file` следи за това.

## Архив 1.0.2 (01.04.2026 – 31.10.2026)

Страницата „Архив SAF-T“ на НАП (https://nra.web.egov.bg/bg/proekti/sistema-za-schetovodno-otchitane/arhiv-saf-t) **не публикува** архива `SAFT_BG_Schema_V_1.0.2.rar`, нито xlsx 1.0.2. Затова схемата 1.0.2 не е налична в AccAI и не е измислена. Пазят се само документите, които определят периода ѝ:

| Файл | Източник | SHA-256 |
|------|----------|---------|
| `1.0.2-archive/Zapoved_Z-CU-30-359_27.02.2026.pdf` (подаване по 1.0.2 от 01.04.2026) | https://nra.web.egov.bg/bg/documents/5280 | `81b541dadef8b14ebff1b82699e01586559417345f88d1cb1f6b46c553cfc542` |
| `1.0.2-archive/Opisanie_na_promenite_Prilozhenie_1_V_1.0.2.pdf` | https://nra.web.egov.bg/bg/documents/5279 | `84bdd79c4482ebbfd8b3d611ecac4434cf591b84717a3477705761bd9aba5143` |
