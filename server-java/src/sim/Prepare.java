package sim;

import java.nio.file.Path;
import java.sql.SQLException;
import java.util.Locale;
import java.util.Map;
import java.util.Objects;

/** A1. Подготовка попытки. Одна и та же заявка после потери подтверждения сохраняет свой номер. */
public final class Prepare {
    private Prepare() {}

    public static Map<String,Object> createAttempt(Path data, Path store, String learnerId, String exerciseId,
                                                  Long sv, Long rv, String startedAt) {
        return createAttempt(data, store, learnerId, exerciseId, sv, rv, startedAt, null);
    }

    static Map<String,Object> createAttempt(Path data, Path store, String learnerId, String exerciseId,
                                            Long sv, Long rv, String startedAt, String requestId) {
        if (requestId != null && !requestId.matches("[a-zA-Z0-9_-]{1,80}"))
            return refusal(400,"неверный идентификатор запроса");
        try {
            return Database.transaction(data, store, db -> {
                if (requestId != null) {
                    var existing = db.one("SELECT * FROM attempt WHERE request_id=?", requestId);
                    if (existing != null) {
                        if (!Objects.equals(learnerId, existing.get("learner_id"))
                                || !Objects.equals(exerciseId, existing.get("exercise_id"))
                                || (sv != null && !sv.equals(existing.get("scenario_version")))
                                || (rv != null && !rv.equals(existing.get("rules_version"))))
                            return refusal(409,"запрос уже связан с другой попыткой");
                        return response(db, Json.str(existing.get("attempt_id")));
                    }
                }
                Catalog catalog = Catalog.read(data, learnerId, exerciseId, sv, rv);
                catalog.register(db);
                long next = (long) db.one("SELECT coalesce(max(cast(substr(attempt_id,3) AS INTEGER)),0)+1 AS n FROM attempt").get("n");
                String id = String.format(Locale.ROOT,"a-%04d", next);
                db.execute("""
                    INSERT INTO attempt(attempt_id,learner_id,exercise_id,scenario_version,rules_version,started_at,state,request_id)
                    VALUES (?,?,?,?,?,?,'IN_PROGRESS',?)
                    """, id, learnerId, exerciseId, catalog.scenario().get("scenario_version"),
                    catalog.rules().get("rules_version"), startedAt, requestId);
                db.exportAfterCommit(id);
                return response(db,id);
            });
        } catch (Catalog.Refusal why) {
            return refusal(why.code, why.getMessage());
        }
    }

    private static Map<String,Object> response(Database db, String id) throws SQLException {
        var row = db.one("""
            SELECT title,configuration,rules_version FROM attempt JOIN exercise USING(exercise_id)
            JOIN scenario_version USING(exercise_id,scenario_version) WHERE attempt_id=?
            """, id);
        return Json.obj("ok", true, "code", 201L, "attempt_id", id, "title", row.get("title"),
            "rules_version",row.get("rules_version"), "scenario",Json.parse(Json.str(row.get("configuration"))));
    }

    private static Map<String,Object> refusal(long code, String message) {
        return Json.obj("ok", false, "code", code, "message", message);
    }
}
