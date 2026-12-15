package sim;

import java.sql.SQLException;
import java.util.Map;

/**
 * A6. Оценка событий по правилам и формирование результата; A6.1 — применение правил к событию.
 * Схемы: UP-004_A6_схема.png, UP-004_A6_1_схема.png; шаги — таблицы 4.9 и 4.10; правила — таблица 4.2.
 * Оценка использует только журнал, сценарий и версию правил, поэтому воспроизводима.
 */
public final class Evaluate {
    private Evaluate() {}

    // ------------------------------------------------------------------ A4 → A5 → A6

    /** Проверка и пересчёт в той же транзакции, что и приём группы или завершения. */
    static Map<String,Object> evaluateAttempt(Database db, String id) throws SQLException {
        var attempt = Attempts.find(db,id);
        var report = Completeness.check(attempt, Attempts.log(db,id));
        if (!report.finished) return null;
        var exercise = db.one("SELECT * FROM exercise WHERE exercise_id=?",attempt.get("exercise_id"));
        var version = db.one("SELECT configuration FROM scenario_version WHERE exercise_id=? AND scenario_version=?",
                attempt.get("exercise_id"),attempt.get("scenario_version"));
        var scenario = Json.map(Json.parse(Json.str(version.get("configuration"))));
        var rules = Json.obj("enabled_rules",Catalog.ruleCodes(db,attempt.get("exercise_id"),attempt.get("rules_version")));
        Attempts.saveResult(db,attempt,score(attempt,exercise,scenario,rules,report));
        return Attempts.view(db,id);
    }

    // ------------------------------------------------------------------ A6

    public static Map<String, Object> score(Map<String, Object> attempt, Map<String, Object> exercise,
                                            Map<String, Object> scenario, Map<String, Object> rules,
                                            Completeness.Report report) {
        ScoringSession session = new ScoringSession(new AttemptFacts(attempt, exercise, scenario),
            Json.list(rules.get("enabled_rules")));
        return session.score(report);
    }
}
