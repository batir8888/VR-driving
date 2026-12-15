package sim;

import java.nio.file.Path;
import java.sql.SQLException;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.TreeSet;

/** A7. Сопоставление двух окончательных результатов одного обучающегося. */
public final class Compare {
    private Compare() {}

    public static Map<String,Object> compare(Path data, Path store, String idB, String idA) {
        return Database.transaction(data,store,db -> compare(db,idB,idA));
    }

    private static Map<String,Object> compare(Database db, String idB, String idA) throws SQLException {
        var b = Attempts.find(db,idB);
        if (b == null) return missing();
        if (idB.equals(idA)) return refuse("SAME_ATTEMPT","выберите две разные попытки");
        var a = idA == null ? previous(db,b,true) : Attempts.find(db,idA);
        if (a == null) {
            if (idA != null) return missing();
            a = previous(db,b,false);
            if (a == null) return refuse("FIRST_ATTEMPT","Это первая попытка по данному упражнению.");
        }
        if (!a.get("learner_id").equals(b.get("learner_id")))
            return refuse("DIFFERENT_LEARNER","попытки принадлежат разным обучающимся");
        if (!a.get("exercise_id").equals(b.get("exercise_id")))
            return refuse("DIFFERENT_EXERCISE","выбраны разные упражнения");
        if (!a.get("scenario_version").equals(b.get("scenario_version")) || !a.get("rules_version").equals(b.get("rules_version")))
            return refuse("VERSIONS_DIFFER",versionNote(db,a,b));
        idA = Json.str(a.get("attempt_id"));
        var ra = Attempts.result(db,idA);
        var rb = Attempts.result(db,idB);
        if (ra == null || rb == null || !"FINAL".equals(ra.get("finality")) || !"FINAL".equals(rb.get("finality"))) {
            var missing = new ArrayList<>();
            if (ra != null) missing.addAll(Json.list(ra.get("missing_batches")));
            if (rb != null) missing.addAll(Json.list(rb.get("missing_batches")));
            var response = refuse("PRELIMINARY","Для сравнения нужны два окончательных результата.");
            response.put("missing_batches",missing);
            return response;
        }
        var cntA = counts(ra);
        var cntB = counts(rb);
        var codes = new TreeSet<>(cntA.keySet());
        codes.addAll(cntB.keySet());
        var diff = new LinkedHashMap<String,Long>();
        for (String code : codes) diff.put(code,cntB.getOrDefault(code,0L)-cntA.getOrDefault(code,0L));
        return Json.obj("code",200L,"comparable",true,"attempt_a",idA,"attempt_b",idB,
            "duration_diff_ms",Json.integer(b.get("duration_ms"))-Json.integer(a.get("duration_ms")),
            "status_a",ra.get("status"),"status_b",rb.get("status"),"violations_diff",diff,
            "violations_a",ra.get("violations"),"violations_b",rb.get("violations"));
    }

    private static Map<String,Object> previous(Database db, Map<String,Object> b, boolean same) throws SQLException {
        var query = """
            SELECT * FROM attempt WHERE learner_id=? AND exercise_id=?
            AND (started_at,attempt_id)<(?,?)
            """;
        var args = new ArrayList<>();
        for (var field : new String[]{"learner_id","exercise_id","started_at","attempt_id"}) args.add(b.get(field));
        if (same) {
            query += " AND scenario_version=? AND rules_version=?";
            args.add(b.get("scenario_version"));
            args.add(b.get("rules_version"));
        }
        return db.one(query + " ORDER BY started_at DESC,attempt_id DESC LIMIT 1",args.toArray());
    }

    private static Map<String,Object> missing() {
        return Json.obj("code",404L,"comparable",false,"reason","NOT_FOUND","message","попытка не найдена");
    }

    private static Map<String,Object> refuse(String reason, String message) {
        return Json.obj("code",200L,"comparable",false,"reason",reason,"message",message);
    }

    private static String versionNote(Database db, Map<String,Object> a, Map<String,Object> b) throws SQLException {
        var note = new StringBuilder("Разные условия. Сценарий ").append(a.get("scenario_version")).append(" и ")
            .append(b.get("scenario_version")).append(", правила ").append(a.get("rules_version")).append(" и ")
            .append(b.get("rules_version")).append('.');
        for (String key : new String[]{"scenario_version","rules_version"}) {
            long x = Json.integer(a.get(key)), y = Json.integer(b.get(key));
            if (x != y) {
                var sql = key.equals("scenario_version")
                    ? "SELECT change_note FROM scenario_version WHERE exercise_id=? AND scenario_version=?"
                    : "SELECT change_note FROM rule_version WHERE exercise_id=? AND rules_version=?";
                var row = db.one(sql,b.get("exercise_id"),Math.max(x,y));
                if (row.get("change_note") != null) note.append(' ').append(row.get("change_note"));
            }
        }
        return note.toString();
    }

    private static Map<String,Long> counts(Map<String,Object> r) {
        var counts = new LinkedHashMap<String,Long>();
        for (Object item : Json.list(r.get("violations"))) counts.merge(Json.str(Json.map(item).get("type")),1L,Long::sum);
        return counts;
    }
}
