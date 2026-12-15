package sim;

import java.sql.SQLException;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

/** Чтение и запись журнала, результата и истории в пределах транзакции вызывающего кода. */
final class Attempts {
    private Attempts() {}

    static Map<String,Object> find(Database db, String id) throws SQLException {
        return db.one("""
            SELECT attempt_id,learner_id,exercise_id,scenario_version,rules_version,started_at,
                   state,duration_ms,finish_reason,declared_batch_count,journal_revision
            FROM attempt WHERE attempt_id=?
            """,id);
    }

    static List<Map<String,Object>> history(Database db, String learner, String exercise) throws SQLException {
        var query = """
            SELECT a.*,e.title AS exercise_title,r.status,r.finality,
                  (SELECT count(*) FROM violation v WHERE v.attempt_id=a.attempt_id) AS error_count
            FROM attempt a JOIN exercise e USING(exercise_id) LEFT JOIN result r USING(attempt_id)
            WHERE 1=1
            """;
        List<Object> args = new ArrayList<>();
        if (learner != null) { query += " AND a.learner_id=?"; args.add(learner); }
        if (exercise != null) { query += " AND a.exercise_id=?"; args.add(exercise); }
        var result = db.rows(query + " ORDER BY a.started_at DESC, a.attempt_id DESC", args.toArray());
        result.forEach(row -> row.remove("request_id"));
        return result;
    }

    static void append(Database db, String id, long number, List<Object> events) throws SQLException {
        db.execute("INSERT INTO event_batch VALUES (?,?,?)",id,number,events.size());
        var rows = new ArrayList<Object[]>();
        for (Object value : events) {
            var e = Json.map(value);
            rows.add(new Object[]{id,e.get("event_no"),number,e.get("t_ms"),e.get("type"),Json.write(e.get("context"))});
        }
        db.batch("INSERT INTO event(attempt_id,event_no,batch_number,t_ms,type,context) VALUES (?,?,?,?,?,?)",rows);
        db.execute("UPDATE attempt SET journal_revision=journal_revision+1 WHERE attempt_id=?",id);
    }

    static Map<String,Object> log(Database db, String id) throws SQLException {
        var batches = db.rows("SELECT batch_number,event_count FROM event_batch WHERE attempt_id=? ORDER BY batch_number",id);
        var events = db.rows("SELECT event_no,batch_number,t_ms,type,context FROM event WHERE attempt_id=? ORDER BY event_no",id);
        for (var event : events) event.put("context", Json.parse(Json.str(event.get("context"))));
        return Json.obj("attempt_id",id,"batches",batches,"events",events);
    }

    static void saveResult(Database db, Map<String,Object> attempt, Map<String,Object> result) throws SQLException {
        Object id = attempt.get("attempt_id");
        db.execute("""
            INSERT INTO result VALUES (?,?,?,?,?,?)
            ON CONFLICT(attempt_id) DO UPDATE SET status=excluded.status,finality=excluded.finality,
              missing_batches=excluded.missing_batches,journal_revision=excluded.journal_revision,integrity_note=excluded.integrity_note
            """,id,result.get("status"),result.get("finality"),Json.write(result.get("missing_batches")),attempt.get("journal_revision"),result.get("integrity_note"));
        db.execute("DELETE FROM violation WHERE attempt_id=?",id);
        var rows = new ArrayList<Object[]>();
        for (var item : Json.list(result.get("violations"))) {
            var v = Json.map(item);
            rows.add(new Object[]{id,v.get("violation_no"),attempt.get("exercise_id"),attempt.get("rules_version"),
                    v.get("type"),v.get("t_ms"),v.get("reason"),v.get("source_event_no")});
        }
        db.batch("INSERT INTO violation VALUES (?,?,?,?,?,?,?,?)",rows);
    }

    static Map<String,Object> result(Database db, String id) throws SQLException {
        var r = db.one("SELECT * FROM result WHERE attempt_id=?",id);
        if (r == null) return null;
        r.put("missing_batches",Json.parse(Json.str(r.get("missing_batches"))));
        r.put("violations",db.rows("""
            SELECT violation_no,type,t_ms,reason,source_event_no
            FROM violation WHERE attempt_id=? ORDER BY violation_no
            """,id));
        return r;
    }

    static Map<String,Object> view(Database db, String id) throws SQLException {
        var result = result(db,id);
        if (result == null) return null;
        var info = db.one("""
            SELECT title AS exercise_title,exercise_id,scenario_version,rules_version,duration_ms,finish_reason,started_at
            FROM attempt JOIN exercise USING(exercise_id) WHERE attempt_id=?
            """,id);
        result.putAll(info);
        return result;
    }
}
