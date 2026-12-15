# Формат сообщений клиент ↔ сервер

Обмен — HTTP и JSON в кодировке UTF-8. Названия полей совпадают с атрибутами логической модели данных (`UP-003`). Время `t_ms` — миллисекунды от начала попытки; числа записываются с десятичной точкой независимо от языковых настроек.

## Создание попытки (алгоритм A1, серверная часть)

`POST /attempts`

```json
{"request_id": "demo-01", "learner_id": "L-001", "exercise_id": "stop-zone", "scenario_version": 1, "rules_version": 1}
```

Без `scenario_version` и `rules_version` сервер выбирает версии с наибольшим номером. Необязательный ключ `request_id` состоит из 1–80 латинских букв, цифр, дефисов и подчёркиваний. Unity формирует его один раз на попытку. При потере подтверждения повтор того же запроса возвращает прежний идентификатор. При замене уже использованного сценария или состава правил нужно увеличить номер версии.

| Код | Ответ |
|---|---|
| 201 | `{"ok": true, "code": 201, "attempt_id": "a-0001", "title": "…", "rules_version": 1, "scenario": { условия сценария }}` |
| 404 | неизвестный обучающийся или упражнение |
| 409 | конфликт идентификатора запроса или изменение условий под прежним номером версии |
| 422 | версия сценария или правил не найдена либо сценарий неполон |

Содержимое `scenario` — файл `data/exercises/<упражнение>/scenario-<N>.json`: `start_pose`, `travel_direction`, `speed_limit_mps`, `vehicle_size`, `area_bounds`, `target_zone`, `target_heading_deg`, `permitted_signals`, `tolerances`, `sample_period_ms`, `road_objects`, `task_text`.

## Сообщения попытки (алгоритмы A2–A4)

`POST /attempts/{attempt_id}/messages`

### Группа событий

```json
{"kind": "BATCH", "batch_number": 1, "event_count": 2, "events": [
  {"event_no": 1, "t_ms": 0,   "type": "POSITION_SAMPLE",
   "context": {"x": 0.0, "z": 0.0, "heading_deg": 0.0, "speed_mps": 0.0, "gear": "FORWARD"}},
  {"event_no": 2, "t_ms": 150, "type": "CONTACT_STARTED",
   "context": {"object_id": "cone-1", "object_kind": "OBSTACLE", "speed_mps": 2.0}}
]}
```

- `batch_number` — номер группы внутри попытки с 1 без пропусков; `event_no` — сквозной номер события в попытке с 1 без пропусков.
- Контекст по типам события:

| `type` | поля `context` |
|---|---|
| `POSITION_SAMPLE` | `x`, `z`, `heading_deg`, `speed_mps`, `gear` (`FORWARD`, `REVERSE`) |
| `CONTACT_STARTED` | `object_id`, `object_kind` (`OBSTACLE`, `BORDER`), `speed_mps` |
| `STOP_LINE_CROSSED` | `signal` (`GREEN`, `YELLOW`, `RED`) |
| `BOUNDARY_CROSSED` | `direction` (`ENTER`, `EXIT`) |

### Завершение попытки

```json
{"kind": "FINISH", "duration_ms": 8500, "finish_reason": "COMPLETED", "declared_batch_count": 5}
```

`finish_reason` — `COMPLETED` или `ABORTED`; `duration_ms` ≥ 0; `declared_batch_count` — номер последней отправленной группы, от 0 до 100 000. Сообщение с другими значениями получает ответ 400, и попытка не переходит в завершённое состояние. Длительность должна покрывать все события, число групп — все принятые номера. Точный повтор `FINISH` возвращает `DUPLICATE`, а если результата ещё нет (сбой оценки), выполняет оценку снова.

Ограничения группы: `batch_number` от 1 до 100 000, `event_no` от 1 до 1 000 000. `STOP_LINE_CROSSED` регистрируется, когда линию пересекает передний край автомобиля.

### Ответы

| Код | Тело | Смысл для клиента |
|---|---|---|
| 200 | `{"status": "ACCEPTED", …}` | принято; для `FINISH` и для групп, пришедших после него, в теле есть `result` |
| 200 | `{"status": "DUPLICATE", …}` | уже принято ранее, запись не создана; повторять не нужно |
| 400 | `{"status": "BAD_FORMAT", …}` | постоянная ошибка формата; сообщение клиент переносит в список отклонённых |
| 404 | `{"status": "NOT_FOUND", …}` | попытка неизвестна; повтор не поможет |
| 409 | `{"status":"CONFLICT", …}` | попытка изменить подтверждённые данные, повторить событие в другой группе или выйти за пределы уже завершённой попытки |
| 5xx, нет ответа | — | временная ошибка: сообщение остаётся в очереди, повтор с растущей паузой |

## Результат и история

| Запрос | Ответ |
|---|---|
| `GET /attempts/{id}/result` | `{"attempt_id", "exercise_title", "duration_ms", "status", "finality", "missing_batches", "violations": [{"violation_no", "type", "t_ms", "reason", "source_event_no"}]}`; 404, если результата ещё нет |
| `GET /attempts?learner_id=L-001&exercise_id=stop-zone` | история по убыванию времени создания. Оба фильтра необязательны. У каждой попытки есть состояние, версии, длительность, название, число ошибок, статус и признак окончательности, если оценка готова |
| `GET /compare?b={id}[&a={id}]` | сравнение (A7): `comparable: true` с разностями либо `comparable: false` с причиной `FIRST_ATTEMPT`, `VERSIONS_DIFFER`, `SAME_ATTEMPT`, `DIFFERENT_LEARNER`, `DIFFERENT_EXERCISE` или `PRELIMINARY` |

`status` — `ACHIEVED` или `NOT_ACHIEVED`; `finality` — `FINAL` или `PRELIMINARY`. Результат по неполному журналу всегда `PRELIMINARY` с перечнем `missing_batches`.

Результат включает также `exercise_id`, `scenario_version`, `rules_version`, `started_at`, `finish_reason`, `journal_revision` и `integrity_note`. Если номера событий разорваны или отсутствует завершающее положение, список недостающих групп может быть пустым. Для перекрёстка в конечной зоне обязательно событие пересечения стоп-линии. Причину предварительного статуса указывает `integrity_note`. Предварительная оценка не засчитывает выполнение. После доставки пропущенной группы сервер пересчитывает её целиком.

При сравнении разности вычисляются как B минус A. Если A не задана, выбирается последняя предшествующая попытка по тому же упражнению с совпадающими версиями. Для разных версий доступны номера и пояснение изменения. Сервер сопоставляет только окончательные результаты одного обучающегося.

## Хранение на сервере

Источник истории — `<store>/practice.sqlite`. [Схема](../server-java/sql/schema.sql) и [запросы](../server-java/sql/inspect.sql) применимы к [базе шести демонстрационных попыток](../samples/scene/practice.sqlite). После подтверждения транзакции сервер дополнительно обновляет читаемые копии.

```
<store>/attempts/<attempt_id>/attempt.json   описание попытки
<store>/attempts/<attempt_id>/log.json       группы и события журнала
<store>/attempts/<attempt_id>/result.json    результат (заменяется при пересчёте)
```
