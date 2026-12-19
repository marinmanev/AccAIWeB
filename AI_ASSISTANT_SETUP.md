# Настройка на AI асистента (Cloudflare Workers AI)

AI асистентът на AccAIWeB работи по подразбиране с **Cloudflare Workers AI** и модела **GLM-4.7 Flash**
(`@cf/zai-org/glm-4.7-flash`) през OpenAI-съвместимия Chat Completions API. Безплатният план на Cloudflare дава
**10 000 Neurons на ден** за целия акаунт. Anthropic Claude е по желание и не е нужен.

## 1. Създаване на Cloudflare акаунт
1. Регистрирайте се на <https://dash.cloudflare.com/sign-up>. За безплатния план (Workers Free) обикновено не се изисква банкова карта.
2. Не включвайте Workers Paid, ако не искате плащане: на безплатния план заявките над квотата просто се отказват.
   AccAIWeB никога не включва платено използване само.

## 2. Account ID
В Cloudflare dashboard отворете **Workers AI** (или началната страница на акаунта). Account ID е 32-символен низ.
Той се вижда и в адреса: `https://dash.cloudflare.com/<ACCOUNT_ID>/...`.

## 3. API токен за Workers AI
1. Отворете **Workers AI → Use REST API → Create a Workers AI API Token** (шаблонът е попълнен).
2. Ако създавате собствен токен (*My Profile → API Tokens → Create Custom Token*), дайте му правата
   **Workers AI - Read** и **Workers AI - Edit**, ограничени до вашия акаунт.
3. Копирайте токена. Той се показва само веднъж.

## 4. Конфигурация на AccAIWeB
Account ID и токенът са тайни. Задават се **само на сървъра**, като environment variables или в secret manager.
Не ги пишете в `appsettings.json` и не ги качвайте в GitHub. Програмата не ги изпраща към браузъра и не ги показва.

С Docker Compose, в `.env` до `docker-compose.yml` (файлът `.env` не се commit-ва):

```sh
CLOUDFLARE_ACCOUNT_ID=ваш_account_id
CLOUDFLARE_API_TOKEN=ваш_токен
```

След това `docker compose up -d`. Без Docker задайте:

```sh
CloudflareAI__AccountId=...
CloudflareAI__ApiToken=...
```

| Настройка | По подразбиране | Значение |
| --- | --- | --- |
| `CloudflareAI:Enabled` | `true` | `false` изключва Cloudflare |
| `CloudflareAI:AccountId` | празно | Account ID (тайна) |
| `CloudflareAI:ApiToken` | празно | API токен (тайна) |
| `CloudflareAI:Model` | `@cf/zai-org/glm-4.7-flash` | Модел на Workers AI |
| `CloudflareAI:TimeoutSeconds` | `90` | Време за едно извикване |
| `CloudflareAI:MaxRetries` | `2` | Повторни опити при 429 (честота), 5xx и прекъсната връзка |
| `CloudflareAI:MaxOutputTokens` | `8192` | Най-дълъг отговор |
| `CloudflareAI:RequestsPerMinute` | `30` | Заявки в минута от целия сървър |

Кой модел отговаря: собственият ключ на офиса за Anthropic (ако е въведен), иначе Cloudflare, иначе сървърният ключ за Anthropic (`Assistant:ApiKey`).

## 5. Избор на модел
Моделът трябва да поддържа **function calling**, защото асистентът чете книгите чрез инструменти.
GLM-4.7 Flash (контекст 131 072 токена, function calling, zero data retention) е избран по подразбиране.
Ако смените модела, обновете и цените в Neurons (`CloudflareAI:InputNeuronsPerMillionTokens` и `OutputNeuronsPerMillionTokens`)
от страницата на модела в <https://developers.cloudflare.com/workers-ai/models/>. 1 000 Neurons струват $0,011.

## 6. Безплатната дневна квота
- 10 000 Neurons на ден за целия Cloudflare акаунт, нулират се в 00:00 UTC (02:00 българско зимно време).
- За GLM-4.7 Flash: около 5 500 Neurons на милион входни токена и 36 364 на милион изходни.
  Един въпрос с няколко справки изпраща около 10 000–20 000 входни токена (системни инструкции, инструменти, помощ и резултати),
  тоест около 60–150 Neurons. Безплатната квота стига за около 60–150 въпроса на ден за целия сървър.
- AccAIWeB брои използваните токени от всеки отговор (`usage`) и ги превръща в Neurons. Броенето се пази във файл и не се губи при рестарт.
  Това е оценка: Cloudflare не връща Neurons в отговора. Точното използване се вижда в Cloudflare dashboard → Workers AI.

## 7. Лимити
| Настройка | По подразбиране | Значение |
| --- | --- | --- |
| `Assistant:DailyMessagesPerOffice` | `30` | Съобщения на офис на ден |
| `Assistant:DailyMessagesTotal` | `300` | Съобщения за целия сървър на ден |
| `CloudflareAI:DailyNeuronBudget` | `9000` | Оценка на Neurons за целия сървър на ден (под безплатните 10 000) |
| `CloudflareAI:DailyNeuronsPerOffice` | `2000` | Оценка на Neurons на офис на ден, за да не изчерпа един офис квотата |
| `Assistant:UsageFile` | `<DataProtection:KeysPath>/assistant-usage.json` | Файл с днешното използване |

С Docker: `ASSISTANT_DAILY_MESSAGES`, `ASSISTANT_DAILY_MESSAGES_TOTAL`, `CLOUDFLARE_DAILY_NEURONS`, `CLOUDFLARE_DAILY_NEURONS_PER_OFFICE` в `.env`.
Когато лимит бъде достигнат, асистентът показва ясно съобщение и спира до следващия ден. Ако Cloudflare върне грешката за изчерпана
дневна квота (например код 4006), асистентът спира за всички офиси до 00:00 UTC и не опитва повторно.

## 8. Диагностика
- **Тест на връзката**: администраторът на офиса отваря „Офис и потребители“ → „AI асистент“ → „Тест на връзката“.
  Изпраща се кратка заявка без данни на фирми и се показва резултатът и времето.
- Горе на страницата „AI асистент“ се виждат доставчикът, моделът, статусът на връзката, оставащите съобщения и квота и времето за последния отговор.

| Съобщение | Причина | Какво да направите |
| --- | --- | --- |
| „Cloudflare отказа достъп до Workers AI…“ | Невалиден или изтекъл токен, или без права Workers AI | Създайте нов токен (точка 3) |
| „Cloudflare не намира акаунта…“ | Грешен Account ID | Проверете `CloudflareAI__AccountId` |
| „Моделът … не е намерен“ | Грешно име на модела | Проверете `CloudflareAI__Model` |
| „Безплатната дневна квота … е изчерпана“ | 10 000 Neurons са използвани | Изчакайте 00:00 UTC |
| „Дневният лимит на офиса…“ / „Общият дневен лимит…“ | Лимит на AccAIWeB | Изчакайте или увеличете лимита |
| „… не отговори за 90 секунди“ | Бавен отговор | Опитайте пак или увеличете `TimeoutSeconds` |
| „Асистентът не е настроен на сървъра“ | Липсват Account ID или токен | Точка 4 |

Интеграционни тестове с реален токен (използват няколкостотин Neurons):

```sh
CLOUDFLARE_ACCOUNT_ID=... CLOUDFLARE_API_TOKEN=... dotnet test --filter Category=Integration
```

Без тези променливи тестовете се пропускат. Обикновените тестове не правят реални заявки.

## 9. Обновяване на базата знания за програмата
Асистентът обяснява работата с програмата по Markdown файловете в `docs/assistant-knowledge/`.
- Всеки файл е една тема (`# Заглавие`), всеки раздел `## …` е самостоятелна част, която асистентът може да получи.
- Пишете само това, което програмата прави. Посочвайте екраните с пътя им в обратни апострофи, например „Продажби“ (`/`),
  а бутоните точно както са на екрана. Тест проверява, че всички пътища съществуват.
- Файловете се вграждат в програмата при компилация, така че след промяна е нужна нова версия (`docker compose build`).
- За промяна без нова версия задайте `Assistant__KnowledgePath` към папка с файловете. Индексът се обновява автоматично
  до 10 секунди след промяна на файл.
