-- Схема 1. Внешние ключи включаются также при открытии каждого соединения JDBC.
PRAGMA foreign_keys = ON;

CREATE TABLE learner (
    learner_id TEXT PRIMARY KEY,
    code TEXT NOT NULL CHECK(length(code)>0)
) STRICT;

CREATE TABLE exercise (
    exercise_id TEXT PRIMARY KEY,
    title TEXT NOT NULL,
    kind TEXT NOT NULL CHECK(kind IN ('STOP_ZONE','SIGNALIZED_INTERSECTION','REVERSE_PARKING'))
) STRICT;

-- Геометрия участков и программа светофора различаются. Снимок сохраняет все параметры
-- без округления и позволяет повторить оценку после изменения справочных файлов.
CREATE TABLE scenario_version (
    exercise_id TEXT REFERENCES exercise,
    scenario_version INTEGER CHECK(scenario_version>0),
    configuration TEXT NOT NULL CHECK(json_valid(configuration)),
    speed_limit_mps REAL GENERATED ALWAYS AS (json_extract(configuration,'$.speed_limit_mps')) STORED NOT NULL CHECK(speed_limit_mps>0),
    sample_period_ms INTEGER GENERATED ALWAYS AS (json_extract(configuration,'$.sample_period_ms')) STORED NOT NULL CHECK(sample_period_ms>0),
    change_note TEXT GENERATED ALWAYS AS (json_extract(configuration,'$.change_note')) VIRTUAL,
    PRIMARY KEY (exercise_id,scenario_version),
    CHECK(json_extract(configuration,'$.exercise_id') IS exercise_id),
    CHECK(json_extract(configuration,'$.scenario_version') IS scenario_version)
) STRICT;

CREATE TABLE rule_version (
    exercise_id TEXT REFERENCES exercise,
    rules_version INTEGER CHECK(rules_version>0),
    change_note TEXT,
    PRIMARY KEY (exercise_id,rules_version)
) STRICT;

CREATE TABLE assessment_rule (
    exercise_id TEXT,
    rules_version INTEGER,
    rule_code TEXT,
    event_type TEXT NOT NULL CHECK(event_type IN ('POSITION_SAMPLE','CONTACT_STARTED','STOP_LINE_CROSSED','BOUNDARY_CROSSED','END')),
    PRIMARY KEY (exercise_id,rules_version,rule_code),
    FOREIGN KEY (exercise_id,rules_version) REFERENCES rule_version
) STRICT;

CREATE TABLE attempt (
    attempt_id TEXT PRIMARY KEY,
    learner_id TEXT NOT NULL REFERENCES learner,
    exercise_id TEXT NOT NULL,
    scenario_version INTEGER NOT NULL,
    rules_version INTEGER NOT NULL,
    started_at TEXT NOT NULL,
    state TEXT NOT NULL CHECK(state IN ('IN_PROGRESS','FINISHED')),
    duration_ms INTEGER CHECK(duration_ms>=0),
    finish_reason TEXT CHECK(finish_reason IN ('COMPLETED','ABORTED')),
    declared_batch_count INTEGER CHECK(declared_batch_count BETWEEN 0 AND 100000),
    journal_revision INTEGER NOT NULL DEFAULT 0 CHECK(journal_revision>=0),
    request_id TEXT UNIQUE,
    FOREIGN KEY (exercise_id,scenario_version) REFERENCES scenario_version,
    FOREIGN KEY (exercise_id,rules_version) REFERENCES rule_version,
    UNIQUE (attempt_id,exercise_id,rules_version),
    UNIQUE (attempt_id,journal_revision),
    CHECK ((state='IN_PROGRESS' AND duration_ms IS NULL AND finish_reason IS NULL AND declared_batch_count IS NULL)
        OR (state='FINISHED' AND duration_ms IS NOT NULL AND finish_reason IS NOT NULL AND declared_batch_count IS NOT NULL))
) STRICT;

CREATE INDEX attempt_history ON attempt(learner_id,exercise_id,started_at DESC,attempt_id DESC);

CREATE TABLE event_batch (
    attempt_id TEXT REFERENCES attempt,
    batch_number INTEGER CHECK(batch_number BETWEEN 1 AND 100000),
    event_count INTEGER NOT NULL CHECK(event_count BETWEEN 1 AND 1000000),
    PRIMARY KEY (attempt_id,batch_number)
) STRICT;

CREATE TABLE event (
    attempt_id TEXT,
    event_no INTEGER CHECK(event_no BETWEEN 1 AND 1000000),
    batch_number INTEGER NOT NULL,
    t_ms INTEGER NOT NULL CHECK(t_ms>=0),
    type TEXT NOT NULL CHECK(type IN ('POSITION_SAMPLE','CONTACT_STARTED','STOP_LINE_CROSSED','BOUNDARY_CROSSED')),
    context TEXT NOT NULL CHECK(json_valid(context) AND json_type(context)='object'),
    PRIMARY KEY (attempt_id,event_no),
    FOREIGN KEY (attempt_id,batch_number) REFERENCES event_batch
) STRICT;

CREATE INDEX event_by_batch ON event(attempt_id,batch_number,event_no);

-- Устаревший результат с другой ревизией не может остаться в базе после COMMIT.
CREATE TABLE result (
    attempt_id TEXT PRIMARY KEY REFERENCES attempt,
    status TEXT NOT NULL CHECK(status IN ('ACHIEVED','NOT_ACHIEVED')),
    finality TEXT NOT NULL CHECK(finality IN ('PRELIMINARY','FINAL')),
    missing_batches TEXT NOT NULL CHECK(json_valid(missing_batches) AND json_type(missing_batches)='array'),
    journal_revision INTEGER NOT NULL CHECK(journal_revision>=0),
    integrity_note TEXT,
    FOREIGN KEY (attempt_id,journal_revision) REFERENCES attempt(attempt_id,journal_revision) DEFERRABLE INITIALLY DEFERRED,
    CHECK((finality='PRELIMINARY' AND integrity_note IS NOT NULL AND status='NOT_ACHIEVED')
          OR (finality='FINAL' AND integrity_note IS NULL AND json_array_length(missing_batches)=0))
) STRICT;

CREATE TABLE violation (
    attempt_id TEXT REFERENCES result ON DELETE CASCADE,
    violation_no INTEGER CHECK(violation_no>0),
    exercise_id TEXT NOT NULL,
    rules_version INTEGER NOT NULL,
    type TEXT NOT NULL,
    t_ms INTEGER NOT NULL CHECK(t_ms>=0),
    reason TEXT NOT NULL CHECK(length(reason)>0),
    source_event_no INTEGER,
    PRIMARY KEY (attempt_id,violation_no),
    FOREIGN KEY (attempt_id,exercise_id,rules_version) REFERENCES attempt(attempt_id,exercise_id,rules_version),
    FOREIGN KEY (exercise_id,rules_version,type) REFERENCES assessment_rule,
    FOREIGN KEY (attempt_id,source_event_no) REFERENCES event
) STRICT;

PRAGMA user_version=1;
