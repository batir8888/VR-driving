package sim;

import java.nio.file.Files;
import java.nio.file.Path;
import java.sql.SQLException;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

/** Однократный перенос прежних каталогов. Дальше JSON служит только читаемой копией данных SQLite. */
final class JsonArchive {
    private JsonArchive() {}

    static void export(Database db, Path store, String id) throws SQLException {
        Path dir = Storage.attemptDir(store,id);
        var attempt = Attempts.find(db,id);
        Storage.writeAtomic(dir.resolve("attempt.json"),attempt);
        if ((long) attempt.get("journal_revision") > 0) Storage.writeAtomic(dir.resolve("log.json"),Attempts.log(db,id));
        var result = Attempts.result(db,id);
        if (result != null) Storage.writeAtomic(dir.resolve("result.json"),result);
    }

    static void importExisting(Database db, Path data, Path store) throws SQLException {
        for (String id : Storage.attemptIds(store)) {
            if (!id.matches("a-[0-9]+")) continue;
            Path dir = Storage.attemptDir(store,id);
            var a = Json.map(Storage.read(dir.resolve("attempt.json")));
            if (!id.equals(a.get("attempt_id"))) throw new IllegalStateException("Неверное имя каталога " + id);
            var learner = Json.str(a.get("learner_id"));
            var exercise = Json.str(a.get("exercise_id"));
            var sv = Json.integer(a.get("scenario_version"));
            var rv = Json.integer(a.get("rules_version"));
            Catalog.read(data,learner,exercise,sv,rv).register(db);
            db.execute("""
                INSERT INTO attempt(attempt_id,learner_id,exercise_id,scenario_version,rules_version,started_at,
                                    state,duration_ms,finish_reason,declared_batch_count)
                VALUES (?,?,?,?,?,?,?,?,?,?)
                """,id,learner,exercise,sv,rv,a.get("started_at"),a.get("state"),a.get("duration_ms"),
                a.get("finish_reason"),a.get("declared_batch_count"));
            if (Files.isRegularFile(dir.resolve("log.json"))) {
                var log = Json.map(Storage.read(dir.resolve("log.json")));
                if (!id.equals(log.get("attempt_id"))) throw new IllegalStateException("Чужой журнал в " + id);
                Map<Long,List<Object>> byBatch = new HashMap<>();
                for (Object event : Json.list(log.get("events"))) {
                    long n = Json.integer(Json.map(event).get("batch_number"));
                    byBatch.computeIfAbsent(n,key -> new ArrayList<>()).add(event);
                }
                for (Object item : Json.list(log.get("batches"))) {
                    var batch = Json.map(item);
                    long number = Json.integer(batch.get("batch_number"));
                    var events = byBatch.remove(number);
                    batch.put("events",events);
                    String error = Receive.validateBatch(batch);
                    if (error != null) throw new IllegalStateException("Журнал " + id + ": " + error);
                    Attempts.append(db,id,number,events);
                }
                if (!byBatch.isEmpty()) throw new IllegalStateException("В журнале " + id + " есть события без группы");
            }
            // Пересчёт по фактам исправляет устаревшие предварительные оценки из старых каталогов.
            if ("FINISHED".equals(a.get("state"))) Evaluate.evaluateAttempt(db,id);
        }
    }
}
