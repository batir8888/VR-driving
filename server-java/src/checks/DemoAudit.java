package checks;

import java.nio.file.*;
import java.sql.*;

/** Независимая сверка двух проходов демонстрации по данным SQLite. */
public final class DemoAudit {
    public static void main(String[] args) throws SQLException {
        var file = Path.of(args[0]);
        if (!Files.isRegularFile(file)) throw new IllegalArgumentException("Не найдена база " + file);
        try (var db = DriverManager.getConnection("jdbc:sqlite:" + file.toAbsolutePath());
             var s = db.createStatement()) {
            s.execute("PRAGMA query_only=ON");
            expect(s, "SELECT count(*) FROM pragma_foreign_key_check", 0);
            expect(s, "SELECT count(*) FROM result WHERE finality='FINAL'", 30);
            expect(s, "SELECT count(*) FROM attempt WHERE state='FINISHED'", 30);
            expect(s, """
                SELECT count(*) FROM attempt a WHERE a.declared_batch_count<>a.journal_revision OR
                a.declared_batch_count<>(SELECT count(*) FROM event_batch b WHERE b.attempt_id=a.attempt_id)
                """, 0);
            expect(s, """
                SELECT count(*) FROM event_batch b WHERE event_count<>(
                SELECT count(*) FROM event e WHERE e.attempt_id=b.attempt_id AND e.batch_number=b.batch_number)
                """, 0);
            // Участники двух проходов различаются только идентификатором попытки и моментом старта.
            for (String part : new String[]{
                "attempt:learner_id,exercise_id,scenario_version,rules_version,duration_ms,finish_reason,declared_batch_count",
                "event_batch:batch_number,event_count", "event:event_no,batch_number,type,t_ms,context",
                "result:finality,status,missing_batches,journal_revision",
                "violation:violation_no,type,t_ms,reason,source_event_no"
            }) {
                String[] fields = part.split(":");
                String query = "SELECT CAST(substr(attempt_id,3) AS INTEGER) - %d AS pair_no," + fields[1]
                    + " FROM " + fields[0] + " WHERE CAST(substr(attempt_id,3) AS INTEGER) %s 15";
                String a = query.formatted(0,"<="), b = query.formatted(15,">");
                expect(s,"SELECT count(*) FROM ("+a+" EXCEPT "+b+")",0);
                expect(s,"SELECT count(*) FROM ("+b+" EXCEPT "+a+")",0);
                try (var rs = s.executeQuery("SELECT count(*) FROM " + fields[0])) {
                    rs.next();
                    System.out.println("[OK] " + fields[0] + " | строк " + rs.getLong(1) + " | различий между проходами 0");
                }
            }
            try (var rs = s.executeQuery("""
                SELECT a.exercise_id,r.status,count(*),round(avg(a.duration_ms),1)
                FROM attempt a JOIN result r USING(attempt_id)
                GROUP BY a.exercise_id,r.status ORDER BY a.exercise_id,r.status
                """)) {
                while(rs.next()) System.out.println(rs.getString(1)+" | "+rs.getString(2)+" | попыток "+rs.getLong(3)
                    +" | средняя длительность, мс "+rs.getDouble(4));
            }
            System.out.println("[OK] Совпадают 15 пар журналов и оценок, ошибок целостности нет");
        }
    }

    private static void expect(Statement s,String query,long expected) throws SQLException {
        try (var rs = s.executeQuery(query)) {
            if (!rs.next() || rs.getLong(1) != expected) throw new AssertionError(query + " | ожидалось " + expected);
        }
    }
}
