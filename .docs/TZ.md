# ТЗ: Stockhold — сервис резервирования складских остатков

Пет-проект для GitHub-резюме middle backend на C#. Один HTTP API и один фоновый процесс. Предметная задача: удержать товар за заказом, не продать одну штуку двум покупателям и не потерять событие, если процесс упадёт после записи в базу.

Документ самодостаточен: по нему можно реализовать сервис, не додумывая контракты и инварианты.

## 1. Зачем этот проект

Ревьюер за 15 минут должен увидеть:

- вертикальный срез от HTTP-запроса до строки в PostgreSQL и сообщения в брокере;
- предметное правило, которое можно нарушить (нельзя зарезервировать больше доступного остатка);
- атомарное изменение счётчиков при параллельных запросах;
- идемпотентный повтор записи;
- outbox в той же транзакции, что и бизнес-данные;
- интеграционный тест на эти сценарии, а не только моки.

## 2. Контекст

Интернет-магазин при оформлении заказа просит удержать позиции на складе. Резерв живёт ограниченное время. Подтверждение списывает товар. Отмена и истечение срока возвращают доступный остаток.

Внешние участники:

| Участник | Что делает |
|---|---|
| Checkout | Создаёт, подтверждает и отменяет резерв |
| Warehouse | Проводит приход товара |
| Viewer | Читает остатки и резервы |
| Worker | Снимает просроченные резервы и публикует события |

UI, оплата, доставка, пользователи магазина и несколько складов с перемещениями в эту версию не входят. Склад в модели один: код `MAIN`, он заложен миграцией. Поле `warehouseCode` в API остаётся, чтобы контракт не притворялся единственным складом навсегда.

## 3. Стек

| Слой | Выбор |
|---|---|
| Runtime | .NET 8, ASP.NET Core |
| API | Controllers или Minimal API — один стиль на весь сервис |
| Данные | PostgreSQL 16, EF Core, миграции |
| Брокер | RabbitMQ 3 |
| Контракт | OpenAPI, `application/problem+json` (RFC 9457) |
| Проверки | FluentValidation, JWT bearer, authorization policies |
| Логи | Serilog, JSON в консоль, `CorrelationId` |
| Запуск | Dockerfile для API и worker, `docker-compose.yml` |
| Тесты | xUnit, Testcontainers (PostgreSQL и RabbitMQ), `WebApplicationFactory` |
| CI | GitHub Actions: restore, build, test |

Redis, MediatR, event sourcing, generic repository и отдельный IdentityServer не используются.

## 4. Состав решения

```text
src/
  Stockhold.Domain/          правила, статусы, ошибки предметной области
  Stockhold.Application/     сценарии использования, порты
  Stockhold.Infrastructure/  EF Core, RabbitMQ, JWT, время
  Stockhold.Api/             HTTP, состав DI, dev-token
  Stockhold.Worker/          срок резерва, публикация outbox, приём inbox
tests/
  Stockhold.IntegrationTests/
```

Домен не ссылается на ASP.NET, EF Core и RabbitMQ. Сценарии приложения зависят от портов (`IStockRepository`, `IReservationRepository`, `IOutbox`, `IClock`), реализации живут в Infrastructure.

Один worker-процесс, три `BackgroundService`:

1. `ReservationExpirationService` — снимает просроченные резервы.
2. `OutboxPublisherService` — публикует непубликованные сообщения.
3. `InboxConsumerService` — потребляет события и пишет inbox.

Три класса в одном процессе: на ревью видно разделение ролей, а `docker compose up` поднимает два контейнера приложения, а не пять.

## 5. Предметная модель

### StockItem

Остаток одного SKU на складе.

| Поле | Смысл |
|---|---|
| `Sku` | Код товара, 1–64 символа, `[A-Z0-9-]` |
| `OnHand` | Физический остаток, целое ≥ 0 |
| `Reserved` | Сумма активных резервов, целое ≥ 0 |
| Доступно | `OnHand - Reserved`, в базе не хранится |

Инварианты: `Reserved ≤ OnHand`, оба поля ≥ 0.

### Reservation

Удержание набора позиций одного склада.

| Поле | Смысл |
|---|---|
| `Id` | UUID, генерирует сервер |
| `Status` | `Pending`, `Confirmed`, `Released`, `Expired` |
| `ExpiresAt` | Момент UTC, до которого резерв активен |
| `IdempotencyKey` | Ключ клиента, уникален в паре с `sub` токена |
| `RequestHash` | SHA-256 канонического тела запроса |
| `Lines` | 1–20 строк: `Sku`, `Quantity` |

`Quantity` — целое от 1 до 1 000 000. Повтор SKU внутри одного резерва запрещён.

### Переходы статуса

```text
Pending → Confirmed
Pending → Released
Pending → Expired
```

`Confirmed`, `Released`, `Expired` — конечные статусы.

| Повтор | Результат |
|---|---|
| Confirm уже `Confirmed` | 200 и текущее тело резерва |
| Release уже `Released` | 200 и текущее тело резерва |
| Confirm для `Released` или `Expired` | 409 `reservation_not_pending` |
| Release для `Confirmed` или `Expired` | 409 `reservation_not_pending` |

Подтверждение идемпотентно само по себе: повторный confirm не списывает остаток второй раз. Отдельный `Idempotency-Key` на confirm и release не требуется.

Истечение и отмена оба возвращают `Reserved`, но это разные факты: отмена — решение клиента, истечение — решение worker. Release просроченного резерва не маскируется под успешную отмену.

### Как меняются счётчики

Все строки резерва применяются вместе. Частичного удержания нет.

| Операция | `OnHand` | `Reserved` | Доступно |
|---|---|---|---|
| Приход `q` | +q | без изменений | +q |
| Создание резерва `q` | без изменений | +q | −q |
| Confirm `q` | −q | −q | без изменений |
| Release или Expire `q` | без изменений | −q | +q |

## 6. Сценарии

### 6.1. Приход товара

Кто: policy `stock.receive`.

Если SKU на складе ещё нет, строка создаётся с `OnHand = quantity`, `Reserved = 0`. Если есть, `OnHand` увеличивается.

Заголовок `Idempotency-Key` обязателен. Повтор с тем же ключом и тем же телом возвращает исходный результат и не увеличивает остаток повторно. Повтор с тем же ключом и другим телом — 409 `idempotency_key_reuse`.

Неизвестный `warehouseCode` — 404 `warehouse_not_found`.

### 6.2. Создание резерва

Кто: policy `reservations.manage`.

Вход: склад, срок жизни в секундах, строки. Заголовок `Idempotency-Key` обязателен.

Срок: от 60 до 3600 секунд включительно. `ExpiresAt = now + expiresInSeconds`.

Порядок в одной транзакции:

1. Найти существующий резерв по (`sub`, `Idempotency-Key`). Если найден и hash совпал — вернуть его, не меняя остатки. Если hash другой — 409 `idempotency_key_reuse`.
2. Проверить, что склад существует и каждый SKU есть. Неизвестный SKU — 404 `stock_item_not_found`, остатки не меняются.
3. Для каждой строки, в порядке SKU:

```sql
UPDATE stock_items
SET reserved = reserved + @qty
WHERE warehouse_id = @warehouseId
  AND sku = @sku
  AND on_hand - reserved >= @qty;
```

Ноль обновлённых строк — нехватка остатка. Транзакция откатывается, ответ 409 `insufficient_stock`. В `ProblemDetails` есть `sku` и текущее `available`.

4. Вставить резерв в статусе `Pending` и строки.
5. Вставить в outbox событие `reservation.created`.
6. Зафиксировать транзакцию.

Порядок блокировок: сначала строка резерва (на confirm, release, expire), затем `stock_items` по возрастанию SKU. Так два параллельных запроса не берут одни и те же строки в разном порядке.

Условный `UPDATE` — обязательный способ защиты счётчика. Проверка доступности отдельным `SELECT` с последующим слепым `UPDATE` не проходит приёмку, даже если вокруг есть транзакция `Read Committed`.

### 6.3. Подтверждение

Кто: policy `reservations.manage`.

1. `SELECT` резерва `FOR UPDATE`.
2. Уже `Confirmed` — вернуть 200 без движения остатков и без нового события.
3. Статус не `Pending` — 409 `reservation_not_pending`.
4. Для каждой строки по возрастанию SKU:

```sql
UPDATE stock_items
SET on_hand = on_hand - @qty,
    reserved = reserved - @qty
WHERE warehouse_id = @warehouseId
  AND sku = @sku
  AND on_hand >= @qty
  AND reserved >= @qty;
```

Ноль строк здесь — порча инварианта, а не штатная нехватка. Транзакция откатывается, в лог пишется ошибка, клиент получает 500. Такой исход интеграционным тестом не имитируется через API.

5. Статус `Confirmed`, outbox `reservation.confirmed`, commit.

### 6.4. Отмена

Кто: policy `reservations.manage`.

Тот же каркас, что у подтверждения. Для `Released` — 200 без движения. Для иного конечного статуса — 409.

```sql
UPDATE stock_items
SET reserved = reserved - @qty
WHERE warehouse_id = @warehouseId
  AND sku = @sku
  AND reserved >= @qty;
```

Событие: `reservation.released`.

### 6.5. Истечение срока

Worker каждые 5 секунд делает до 50 проходов. Каждый проход — отдельная транзакция и один резерв:

```sql
SELECT id
FROM reservations
WHERE status = 'pending'
  AND expires_at <= now()
ORDER BY expires_at, id
LIMIT 1
FOR UPDATE SKIP LOCKED;
```

Пустая выборка заканчивает цикл раньше 50. Дальше в этой же транзакции выполняется та же смена счётчиков, что при отмене, статус становится `Expired`, в outbox пишется `reservation.expired`. Сбой одного резерва откатывает только его транзакцию; следующий проход берёт другую строку. `SKIP LOCKED` нужен, чтобы второй экземпляр worker не ждал чужую строку.

Повторный проход не уменьшает `Reserved` второй раз, потому что статус уже не `Pending`.

### 6.6. Чтение

Кто: policy `reservations.read`.

- Карточка резерва по id.
- Список резервов: фильтры `status`, `sku`, курсор, `limit`.
- Карточка остатка по SKU и `warehouseCode`.
- Список остатков склада: курсор, `limit`.

Курсор непрозрачный, внутри это пара (`created_at` или `sku`, `id`) в base64url. `limit` по умолчанию 20, максимум 100. Сортировка списка резервов: `created_at DESC, id DESC`. Сортировка остатков: `sku ASC, id ASC`.

Несуществующий id даёт 404. Отдельной видимости «только свои резервы» нет: любая учётная запись с `reservations.read` читает любой резерв.

## 7. HTTP-контракт

Базовый префикс: `/api`. Время в JSON — ISO-8601 UTC. Имена в JSON — camelCase.

Аутентификация бизнес-методов: `Authorization: Bearer <jwt>`.

### 7.1. Методы

| Метод | Путь | Policy |
|---|---|---|
| POST | `/api/dev/token` | анонимно, только Development |
| POST | `/api/stock/receipts` | `stock.receive` |
| GET | `/api/stock?warehouseCode=&cursor=&limit=` | `reservations.read` |
| GET | `/api/stock/{sku}?warehouseCode=` | `reservations.read` |
| POST | `/api/reservations` | `reservations.manage` |
| GET | `/api/reservations?status=&sku=&cursor=&limit=` | `reservations.read` |
| GET | `/api/reservations/{id}` | `reservations.read` |
| POST | `/api/reservations/{id}/confirm` | `reservations.manage` |
| POST | `/api/reservations/{id}/release` | `reservations.manage` |
| GET | `/health/live` | анонимно |
| GET | `/health/ready` | анонимно |

`POST /api/dev/token` отсутствует в окружении, отличном от Development: маршрут не регистрируется.

### 7.2. Тела

Приход:

```json
{
  "warehouseCode": "MAIN",
  "sku": "MUG-1",
  "quantity": 10
}
```

Ответ 201:

```json
{
  "sku": "MUG-1",
  "warehouseCode": "MAIN",
  "onHand": 10,
  "reserved": 0,
  "available": 10
}
```

Повтор идемпотентного прихода тоже 201 с теми же числами, что были в первом ответе. Текущий остаток мог вырасти из-за других приходов; повтор возвращает сохранённый ответ первого запроса, а не пересчитанную карточку. Сохранённый ответ лежит рядом с ключом идемпотентности.

Резерв:

```http
POST /api/reservations
Idempotency-Key: 3f1c2c0e-6b1a-4a0e-9d2a-1c0b9a8e7d61
```

```json
{
  "warehouseCode": "MAIN",
  "expiresInSeconds": 900,
  "lines": [
    { "sku": "MUG-1", "quantity": 2 }
  ]
}
```

Ответ 201:

```json
{
  "id": "6f1b5d3a-1c2e-4b8a-9d0e-7a6b5c4d3e2f",
  "warehouseCode": "MAIN",
  "status": "Pending",
  "expiresAt": "2026-11-30T13:15:00Z",
  "lines": [
    { "sku": "MUG-1", "quantity": 2 }
  ]
}
```

Повтор с тем же ключом и тем же телом — 201 и тот же `id`. Confirm и release возвращают 200 и карточку резерва. Confirm и release без тела.

Список:

```json
{
  "items": [],
  "nextCursor": null
}
```

`nextCursor` равен `null`, когда страница последняя.

Dev-token:

```json
{ "user": "checkout" }
```

Ответ 200: `{ "accessToken": "<jwt>", "expiresIn": 28800 }`.

Допустимые `user`: `checkout`, `warehouse`, `viewer`. Иное значение — 400.

### 7.3. JWT

Симметричная подпись HMAC-SHA256, ключ из конфигурации `Auth:SigningKey` (не короче 32 символов). В репозитории ключа нет: локально он приходит из user secrets или переменной окружения compose.

| `user` | `sub` | policies |
|---|---|---|
| `checkout` | `checkout` | `reservations.manage`, `reservations.read` |
| `warehouse` | `warehouse` | `stock.receive`, `reservations.read` |
| `viewer` | `viewer` | `reservations.read` |

Время жизни токена — 8 часов. Claims: `sub`, `permissions` (массив). Policy требует наличие нужного permission. Ролей ASP.NET Identity нет.

### 7.4. Идемпотентность

Обязательна на `POST /api/stock/receipts` и `POST /api/reservations`.

- Заголовок отсутствует или пустой — 400 `idempotency_key_required`.
- Длина ключа 8–100 символов, алфавит `[A-Za-z0-9_-]` — иначе 400.
- Ключ уникален в паре с `sub`.
- Hash считается по каноническому JSON: свойства по алфавиту, без пробелов, числа как целые, строки SKU как в запросе после верхнего регистра. `expiresInSeconds` входит в hash.

Приход хранит ключ, hash и тело первого ответа в таблице `idempotency_records`. Резерв хранит ключ и hash на своей строке: ключ идентифицирует сам резерв.

Гонка двух одинаковых первых запросов завершается одним резервом и одним увеличением `Reserved`. Второй запрос после уникального конфликта перечитывает запись и отвечает как повтор.

### 7.5. Ошибки

Тип контента `application/problem+json`. Поля RFC 9457: `type`, `title`, `status`, `detail`. Расширения добавляются только там, где названы ниже.

`type` имеет вид `urn:stockhold:<code>`.

| HTTP | code | Когда | Доп. поля |
|---|---|---|---|
| 400 | `validation_failed` | тело или query не прошли FluentValidation | `errors[]` с `field` и `message` |
| 400 | `idempotency_key_required` | нет ключа на методе, где он обязателен | |
| 401 | `unauthorized` | нет или неверен bearer | |
| 403 | `forbidden` | policy не выполнена | |
| 404 | `warehouse_not_found` | нет склада | |
| 404 | `stock_item_not_found` | нет SKU при резерве или чтении карточки | `sku` |
| 404 | `reservation_not_found` | нет резерва | |
| 409 | `insufficient_stock` | доступно меньше запрошенного | `sku`, `available` |
| 409 | `idempotency_key_reuse` | тот же ключ, другое тело | |
| 409 | `reservation_not_pending` | недопустимый переход | `status` |
| 500 | `unexpected` | иначе | без stack trace в теле |

Ошибки валидации собираются списком за один проход, а не по первой ошибке.

SKU в пути и в теле приводится к верхнему регистру до поиска. `mug-1` и `MUG-1` — один товар.

## 8. Данные

### warehouses

| Колонка | Ограничение |
|---|---|
| `id` uuid PK | |
| `code` text | unique, not null |

Сид: `MAIN`.

### stock_items

| Колонка | Ограничение |
|---|---|
| `id` uuid PK | |
| `warehouse_id` uuid FK | |
| `sku` text | |
| `on_hand` int | not null, ≥ 0 |
| `reserved` int | not null, ≥ 0 |
| unique | (`warehouse_id`, `sku`) |
| check | `reserved ≤ on_hand` |

### reservations

| Колонка | Ограничение |
|---|---|
| `id` uuid PK | |
| `warehouse_id` uuid FK | |
| `status` text | `pending`, `confirmed`, `released`, `expired` |
| `expires_at` timestamptz | not null |
| `subject` text | `sub` создателя |
| `idempotency_key` text | |
| `request_hash` text | not null |
| `created_at`, `updated_at` timestamptz | |
| unique | (`subject`, `idempotency_key`) |

Индекс под worker: (`status`, `expires_at`, `id`) где `status = 'pending'`.

### reservation_lines

| Колонка | Ограничение |
|---|---|
| `id` uuid PK | |
| `reservation_id` uuid FK | on delete cascade |
| `sku` text | |
| `quantity` int | ≥ 1 |
| unique | (`reservation_id`, `sku`) |

### idempotency_records

Для прихода.

| Колонка | Ограничение |
|---|---|
| `id` uuid PK | |
| `subject` text | |
| `idempotency_key` text | |
| `request_hash` text | |
| `response_body` jsonb | первый ответ |
| `created_at` timestamptz | |
| unique | (`subject`, `idempotency_key`) |

### outbox_messages

| Колонка | Ограничение |
|---|---|
| `id` uuid PK | id сообщения, он же ключ дедупликации |
| `type` text | имя события |
| `payload` jsonb | |
| `created_at` timestamptz | |
| `published_at` timestamptz | null, пока не опубликовано |
| `attempts` int | default 0 |
| `failed_at` timestamptz | null, пока сообщение не признано ядовитым |

Индекс публикации: (`created_at`, `id`) где `published_at is null and failed_at is null`.

### inbox_messages

| Колонка | Ограничение |
|---|---|
| `message_id` uuid PK | равен `outbox_messages.id` |
| `type` text | |
| `processed_at` timestamptz | |

Повторная доставка с тем же `message_id` — успешный no-op.

## 9. События

Обмен RabbitMQ: topic exchange `stockhold.events`, durable. Routing key равен `type`. Очередь consumer: `stockhold.inbox`, durable, привязка `#`.

Сообщение: persistent, `messageId` = id строки outbox, `contentType` = `application/json`, тело = `payload`.

Общие поля payload: `eventId`, `type`, `occurredAt`, плюс поля факта.

| type | Поля факта |
|---|---|
| `stock.received` | `sku`, `warehouseCode`, `quantity`, `onHand` |
| `reservation.created` | карточка резерва |
| `reservation.confirmed` | карточка резерва |
| `reservation.released` | карточка резерва |
| `reservation.expired` | карточка резерва |

`onHand` в `stock.received` — значение после этого прихода, взятое из той же транзакции.

За один цикл публикатор делает до 100 транзакций, в каждой ровно одно сообщение. Пустая выборка заканчивает цикл:

```sql
SELECT id, type, payload, attempts
FROM outbox_messages
WHERE published_at IS NULL
  AND failed_at IS NULL
ORDER BY created_at, id
LIMIT 1
FOR UPDATE SKIP LOCKED;
```

В этой же транзакции публикатор отправляет сообщение и ставит `published_at = now()`. Откат этой транзакции не меняет `attempts`: счётчик пишется отдельной короткой транзакцией после ошибки отправки. На 10-й неудаче та же короткая транзакция ставит `failed_at`. Публикатор пишет ошибку в лог и больше не берёт строку. Отдельной очереди dead-letter в этой версии нет.

Повторная отправка возможна, если процесс умрёт после ack брокера и до commit. Inbox считает такую доставку дублем.

Интервал простоя публикатора — 2 секунды. Consumer подтверждает сообщение брокеру только после фиксации inbox. Исключение до ack оставляет сообщение в очереди.

## 10. Наблюдаемость и конфигурация

Каждый запрос получает `X-Correlation-Id`: берётся из входящего заголовка, если тот не длиннее 64 символов, иначе создаётся. Тот же идентификатор уходит в ответ и в свойство лога `CorrelationId`. Сообщения outbox копируют его в payload как `correlationId`.

Health:

- `/health/live` — процесс запущен, без проверки зависимостей.
- `/health/ready` — открывается соединение с PostgreSQL и с RabbitMQ. Для API ready зависит только от PostgreSQL. Для worker ready зависит от PostgreSQL и RabbitMQ.

Логи сериализуются в JSON. В лог не попадают токен, signing key и тело `Authorization`.

Секреты: `Auth:SigningKey`, пароль PostgreSQL, пароль RabbitMQ. В `appsettings.json` их нет. Compose передаёт их через env, значения в compose-файле годятся только для локального брокера и помечены как локальные.

`IClock` — единственный источник текущего времени. В тестах часы подменяются.

## 11. Запуск

`docker compose up --build` поднимает PostgreSQL, RabbitMQ, API и worker. API применяет миграции на старте. После старта:

- `GET /health/ready` API возвращает 200;
- `POST /api/dev/token` выдаёт токен пользователя `warehouse`;
- приход и резерв из README выполняются без ручного SQL.

Порты по умолчанию: API `8080`, PostgreSQL `5432`, RabbitMQ `5672`, управление RabbitMQ `15672`.

## 12. Тесты

Интеграционные тесты поднимают PostgreSQL и RabbitMQ через Testcontainers и хост API через `WebApplicationFactory`. Worker-сценарии вызывают те же сервисы приложения, что и hosted services, чтобы тест не зависел от пятисекундного таймера. Отдельный тест публикатора использует реальный брокер и проверяет строку inbox.

Обязательные случаи:

| # | Случай | Ожидание |
|---|---|---|
| 1 | Приход нового SKU | 201, `onHand = quantity` |
| 2 | Повтор прихода с тем же ключом и телом | остаток не вырос второй раз |
| 3 | Тот же ключ прихода, другое количество | 409 `idempotency_key_reuse` |
| 4 | Резерв в пределах доступного | 201, `reserved` вырос, `onHand` тот же |
| 5 | Резерв больше доступного | 409 `insufficient_stock`, остатки как до запроса |
| 6 | Две строки, второй SKU отсутствует | 404, первый SKU не зарезервирован |
| 7 | Два параллельных резерва последней штуки | один 201, второй 409, `reserved = 1` |
| 8 | Два параллельных одинаковых создания с одним ключом | один резерв, `reserved` увеличен один раз |
| 9 | Confirm | `onHand` и `reserved` уменьшились, доступно то же |
| 10 | Повторный confirm | 200, счётчики не изменились, в outbox одно `reservation.confirmed` |
| 11 | Release | `reserved` уменьшился, `onHand` тот же |
| 12 | Expire просроченного `Pending` | статус `Expired`, `reserved` вернулся |
| 13 | Confirm после expire | 409, счётчики как после expire |
| 14 | Создание резерва | строка outbox есть до возврата ответа; при откате транзакции строки outbox нет |
| 15 | Публикация | после публикатора `published_at` заполнен, в inbox одна строка; повторная доставка не создаёт вторую |
| 16 | Запрос без нужной policy | 403 |
| 17 | Dev-token в тестовом окружении, собранном как Development | 200; хост, собранный как Production, не содержит маршрут |

Тест 7 гоняет не меньше 16 параллельных попыток на один остаток размером 1. Допустим ровно один успех.

Юнит-тесты домена покрывают переходы статуса и отказ резерва с неположительным количеством. Дублировать интеграционные сценарии моками репозитория не нужно.

## 13. README репозитория

Разделы по порядку:

1. Что делает сервис и чего он намеренно не делает.
2. Схема: клиент → API → PostgreSQL → outbox → worker → RabbitMQ → inbox.
3. Три решения: условный `UPDATE` счётчиков, идемпотентный ключ, outbox в транзакции бизнес-записи. По одному абзацу на решение.
4. Запуск: `docker compose up --build`, получение токена, приход, резерв, confirm.
5. Пример 409 `insufficient_stock`.
6. Как запустить тесты.
7. Структура проектов в пять строк.

Схема — mermaid в README, без внешнего редактора диаграмм.

## 14. Критерии приёмки

Работа считается сделанной, когда одновременно:

- `docker compose up --build` поднимает API, worker, PostgreSQL и RabbitMQ, миграции применяются сами;
- сценарии из раздела 6 соблюдают таблицы переходов и счётчиков;
- параллельный тест последней штуки стабильно даёт один успех;
- событие резерва не появляется в брокере, если транзакция создания откатилась;
- повторная доставка не дублирует inbox;
- `/health/ready` отражает недоступность своей зависимости;
- OpenAPI описывает методы раздела 7;
- GitHub Actions выполняет `dotnet test` на чистом раннере;
- в истории репозитория нет секретов и нет учебный остатков шаблона (`WeatherForecast`).

## 15. Вне этой версии

Следующие вещи не проектируются и не оставляются «на потом» в коде:

- личный кабинет, роли сотрудников, внешний OAuth-провайдер;
- несколько складов, перемещения, резерв сразу на двух складах;
- дробные количества, партии, сроки годности;
- оплата, заказы, уведомления покупателю;
- ретраи HTTP наружу, Saga, event sourcing;
- Kubernetes, autoscaling, распределённый трейсинг;
- удаление ядовитых outbox-сообщений и dead-letter очередь;
- интерфейс оператора.

Новый сценарий добавляется отдельным изменением ТЗ, а не расширением реализации мимо этого файла.
