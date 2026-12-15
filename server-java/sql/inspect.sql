-- Откройте копию samples/scene/practice.sqlite. Запросы не меняют данные.
PRAGMA query_only=ON;
PRAGMA integrity_check;
PRAGMA foreign_key_check;

-- Структура и явные индексы. Поля каждой из десяти таблиц.
SELECT type,name,sql FROM sqlite_schema WHERE name NOT LIKE 'sqlite_%' ORDER BY type,name;
SELECT s.name AS table_name,p.name AS column_name,p.type,p."notnull",p.pk
FROM sqlite_schema AS s, pragma_table_xinfo(s.name) AS p
WHERE s.type='table' AND s.name NOT LIKE 'sqlite_%' ORDER BY s.name,p.cid;

-- История по упражнению и число нарушений, включая попытки без ошибок.
SELECT a.attempt_id,x.title,a.scenario_version,a.rules_version,a.duration_ms,r.status,r.finality,
       count(v.violation_no) AS errors
FROM attempt a JOIN exercise x USING(exercise_id)
LEFT JOIN result r USING(attempt_id) LEFT JOIN violation v USING(attempt_id)
WHERE a.learner_id='L-001'
GROUP BY a.attempt_id ORDER BY a.started_at,a.attempt_id;

-- Связь между нарушением и сигналом в момент проезда. В примере событие 65, группа 7.
SELECT v.attempt_id,v.type,v.t_ms,v.source_event_no,e.batch_number,
       json_extract(e.context,'$.signal') AS signal,v.reason
FROM violation v JOIN event e ON e.attempt_id=v.attempt_id AND e.event_no=v.source_event_no
WHERE v.type='STOP_LINE_PROHIBITED';

-- Сопоставление двух попыток остановки. Разницу считаем как вторая минус первая.
SELECT a.attempt_id AS first_id,b.attempt_id AS second_id,b.duration_ms-a.duration_ms AS delta_ms,
       (SELECT count(*) FROM violation WHERE attempt_id=b.attempt_id) -
       (SELECT count(*) FROM violation WHERE attempt_id=a.attempt_id) AS delta_errors
FROM attempt a JOIN attempt b USING(learner_id,exercise_id,scenario_version,rules_version)
JOIN result ra ON ra.attempt_id=a.attempt_id JOIN result rb ON rb.attempt_id=b.attempt_id
WHERE a.attempt_id='a-0001' AND b.attempt_id='a-0002' AND ra.finality='FINAL' AND rb.finality='FINAL';

-- Оба запроса должны вернуть ноль строк на комплектном журнале.
SELECT b.attempt_id,b.batch_number,b.event_count,count(e.event_no) AS received
FROM event_batch b LEFT JOIN event e USING(attempt_id,batch_number)
GROUP BY b.attempt_id,b.batch_number HAVING b.event_count<>count(e.event_no);
SELECT a.attempt_id,a.journal_revision,r.journal_revision
FROM attempt a JOIN result r USING(attempt_id) WHERE a.journal_revision<>r.journal_revision;
