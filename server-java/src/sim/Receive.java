package sim;

import java.sql.SQLException;
import java.nio.file.Path;
import java.util.Arrays;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

/**
 * A4. Приём сообщения сервером и запись в журнал (компоненты приёма и хранения).
 * Схема: UP-004_A4_схема.png, шаги — таблица 4.7. Формат сообщений — docs/message-format.md.
 */
public final class Receive {
    private Receive() {}

    static final Set<String> EVENT_TYPES = new HashSet<>(Arrays.asList(
        "POSITION_SAMPLE", "CONTACT_STARTED", "STOP_LINE_CROSSED", "BOUNDARY_CROSSED"));

    /** Верхние границы номеров: A5 раскладывает группы и события в массивы по номеру, поэтому номер ограничивает память. */
    public static final long MAX_BATCH_NUMBER = 100_000L;
    public static final long MAX_EVENT_NO = 1_000_000L;

    public static Map<String, Object> receive(Path data, Path store, String id, Map<String, Object> msg) {
        return Database.transaction(data,store,db -> {
            var a = Attempts.find(db,id);
            if (a == null) return reply(404,"NOT_FOUND","попытка не найдена");
            if (msg.containsKey("attempt_id") && !id.equals(msg.get("attempt_id")))
                return reply(400,"BAD_FORMAT","номер попытки не совпадает с адресом");
            return switch (String.valueOf(msg.get("kind"))) {
                case "BATCH" -> acceptBatch(db,id,a,msg);
                case "FINISH" -> finish(db,id,a,msg);
                default -> reply(400,"BAD_FORMAT","неизвестный вид сообщения");
            };
        });
    }

    private static Map<String,Object> finish(Database db, String id, Map<String,Object> a,
                                              Map<String,Object> msg) throws SQLException {
        String problem = validateFinish(msg);
        if (problem != null) return reply(400,"BAD_FORMAT",problem);
        if ("FINISHED".equals(a.get("state"))) {
            for (String field : List.of("duration_ms","finish_reason","declared_batch_count"))
                if (!msg.get(field).equals(a.get(field))) return conflict("другие условия завершения");
            return duplicate(db,id,a);
        }
        if (db.one("SELECT 1 FROM event_batch WHERE attempt_id=? AND batch_number>? LIMIT 1",
                   id,msg.get("declared_batch_count")) != null
                || db.one("SELECT 1 FROM event WHERE attempt_id=? AND t_ms>? LIMIT 1",id,msg.get("duration_ms")) != null)
            return reply(400,"BAD_FORMAT","сведения о завершении противоречат журналу");
        db.execute("""
            UPDATE attempt SET state='FINISHED',duration_ms=?,finish_reason=?,declared_batch_count=?
            WHERE attempt_id=?
            """,msg.get("duration_ms"),msg.get("finish_reason"),msg.get("declared_batch_count"),id);
        return accepted(db,id,true);
    }

    private static Map<String,Object> acceptBatch(Database db, String id, Map<String,Object> a,
                                                   Map<String,Object> msg) throws SQLException {
        String problem = validateBatch(msg);
        if (problem != null) return reply(400,"BAD_FORMAT",problem);
        long number = Json.integer(msg.get("batch_number"));
        boolean finished = "FINISHED".equals(a.get("state"));
        if (finished && number > Json.integer(a.get("declared_batch_count")))
            return conflict("группа за пределами объявленного журнала");
        var events = Json.list(msg.get("events"));
        var saved = db.rows("""
            SELECT event_no,t_ms,type,context FROM event WHERE attempt_id=? AND batch_number=? ORDER BY event_no
            """,id,number);
        if (!saved.isEmpty()) {
            for (var event : saved) event.put("context", Json.parse(Json.str(event.get("context"))));
            if (!saved.equals(events)) return conflict("содержимое группы изменилось");
            return duplicate(db,id,a);
        }
        for (Object value : events) {
            var event = Json.map(value);
            if (finished && Json.integer(event.get("t_ms")) > Json.integer(a.get("duration_ms")))
                return conflict("событие за пределами длительности попытки");
            if (db.one("SELECT 1 FROM event WHERE attempt_id=? AND event_no=?",id,event.get("event_no")) != null)
                return conflict("номер события занят другой группой");
        }
        Attempts.append(db,id,number,events);
        return accepted(db,id,finished);
    }

    private static Map<String,Object> conflict(String text) {
        return reply(409,"CONFLICT",text);
    }

    private static Map<String,Object> duplicate(Database db, String id, Map<String,Object> attempt) throws SQLException {
        db.exportAfterCommit(id);
        if ("FINISHED".equals(attempt.get("state"))) {
            var result = Attempts.result(db,id);
            if (result == null || !attempt.get("journal_revision").equals(result.get("journal_revision")))
                return accepted(db,id,true);
        }
        return reply(200,"DUPLICATE","повтор: запись не создана");
    }

    private static Map<String,Object> accepted(Database db, String id, boolean evaluate) throws SQLException {
        db.exportAfterCommit(id);
        var response = reply(200,"ACCEPTED","принято");
        if (evaluate) response.put("result",Evaluate.evaluateAttempt(db,id));
        return response;
    }

    private static Map<String, Object> reply(long code, String status, String message) {
        return Json.obj("code", code, "status", status, "message", message);
    }

    /** Блок 7: duration_ms ≥ 0, finish_reason — COMPLETED или ABORTED, 0 ≤ declared_batch_count ≤ MAX_BATCH_NUMBER. */
    static String validateFinish(Map<String, Object> msg) {
        try {
            if (Json.integer(msg.get("duration_ms")) < 0) {
                return "duration_ms не может быть отрицательным";
            }
            long declared = Json.integer(msg.get("declared_batch_count"));
            if (declared < 0 || declared > MAX_BATCH_NUMBER) {
                return "declared_batch_count вне допустимого диапазона";
            }
            return oneOf(msg.get("finish_reason"), "finish_reason", "COMPLETED", "ABORTED");
        } catch (IllegalArgumentException ex) {
            return "неверный формат сообщения о завершении: " + ex.getMessage();
        }
    }

    /** Блок 6: 1 ≤ batch_number ≤ MAX_BATCH_NUMBER, event_count = числу событий, типы и контекст допустимы; один проход по списку. */
    static String validateBatch(Map<String, Object> msg) {
        try {
            long number = Json.integer(msg.get("batch_number"));
            if (number < 1 || number > MAX_BATCH_NUMBER) {
                return "batch_number вне допустимого диапазона";
            }
            List<Object> events = Json.list(msg.get("events"));
            if (events.isEmpty() || Json.integer(msg.get("event_count")) != events.size()) {
                return "event_count не совпадает с числом событий или группа пуста";
            }
            long lastNo = 0;
            long lastTime = -1;
            for (Object o : events) {
                Map<String, Object> e = Json.map(o);
                long no = Json.integer(e.get("event_no"));
                if (no <= lastNo || no > MAX_EVENT_NO || Json.integer(e.get("t_ms")) < Math.max(0,lastTime)) {
                    return "event_no и t_ms: недопустимые значения";
                }
                lastNo = no;
                lastTime = Json.integer(e.get("t_ms"));
                String type = Json.str(e.get("type"));
                if (!EVENT_TYPES.contains(type)) {
                    return "недопустимый тип события " + type;
                }
                String bad = validateContext(type, Json.map(e.get("context")));
                if (bad != null) {
                    return bad;
                }
            }
            return null;
        } catch (IllegalArgumentException ex) {
            return "неверный формат группы: " + ex.getMessage();
        }
    }

    private static String validateContext(String type, Map<String, Object> c) {
        if (c.containsKey("speed_mps") && Json.num(c.get("speed_mps")) < 0) return "отрицательная скорость";
        switch (type) {
            case "POSITION_SAMPLE":
                Json.num(c.get("x")); Json.num(c.get("z")); Json.num(c.get("heading_deg")); Json.num(c.get("speed_mps"));
                return oneOf(c.get("gear"), "gear", "FORWARD", "REVERSE");
            case "CONTACT_STARTED":
                Json.str(c.get("object_id")); Json.num(c.get("speed_mps"));
                return oneOf(c.get("object_kind"), "object_kind", "OBSTACLE", "BORDER");
            case "STOP_LINE_CROSSED":
                return oneOf(c.get("signal"), "signal", "GREEN", "YELLOW", "RED");
            default: // BOUNDARY_CROSSED
                return oneOf(c.get("direction"), "direction", "ENTER", "EXIT");
        }
    }

    private static String oneOf(Object value, String field, String... allowed) {
        return Arrays.asList(allowed).contains(value) ? null : "недопустимое значение поля " + field;
    }
}
