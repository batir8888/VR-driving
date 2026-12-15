package checks;

import com.sun.net.httpserver.HttpServer;
import sim.HttpApi;
import sim.Json;
import sim.Storage;
import java.io.IOException;
import java.net.URI;
import java.net.http.*;
import java.nio.file.*;
import java.sql.*;
import java.time.Duration;
import java.util.List;
import java.util.Map;
import java.util.Objects;

/** Проверки на отдельной БД. Ни один сбой не создаётся в пользовательском хранилище. */
public final class DatabaseChecks {
    private static final String REQUEST = """
        {"learner_id":"L-001","exercise_id":"stop-zone","request_id":"start-01"}
        """;
    private static final String FINISH = """
        {"kind":"FINISH","duration_ms":3000,"finish_reason":"COMPLETED","declared_batch_count":1}
        """;
    private static final String BATCH = """
        {"kind":"BATCH","batch_number":1,"event_count":2,"events":[
          {"event_no":1,"t_ms":2000,"type":"CONTACT_STARTED",
           "context":{"object_id":"cone-1","object_kind":"OBSTACLE","speed_mps":2.5}},
          {"event_no":2,"t_ms":3000,"type":"POSITION_SAMPLE",
           "context":{"x":0,"z":43,"heading_deg":0,"speed_mps":0,"gear":"FORWARD"}}]}
        """;
    private static final String MESSAGES = "/attempts/a-0001/messages";
    private static final String RESULT = "/attempts/a-0001/result";
    private static final HttpClient HTTP = HttpClient.newHttpClient();
    private static int total;
    private static String base;

    public static void main(String[] args) throws Exception {
        Path root = Path.of(args.length == 0 ? "out/integration-" + System.currentTimeMillis() : args[0]);
        if (Files.exists(root)) throw new IOException("Ожидался новый каталог " + root);
        Path data = root.resolve("data");
        Path store = root.resolve("store");
        copy(Path.of("data"), data);
        HttpServer server = start(data, store);
        try (Connection db = open(store); Statement s = db.createStatement()) {
            eq("Схема",10L,number(s,"SELECT count(*) FROM sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%'"));
            eq("Пустая история", List.of(),get("/attempts"));
            eq("Оборванный JSON",400,post("/attempts","{").statusCode());
            eq("Повтор поля JSON",400,post("/attempts","{\"x\":1,\"x\":2}").statusCode());
            eq("Неизвестный сценарий",422,post("/attempts",REQUEST.replace("{","{\"scenario_version\":77,")).statusCode());
            eq("Создание",201,post("/attempts",REQUEST).statusCode());
            eq("Повтор после потери подтверждения создания", "a-0001",body(post("/attempts",REQUEST)).get("attempt_id"));
            eq("Создана только одна попытка",1L,number(s,"SELECT count(*) FROM attempt"));
            eq("Другой обучающийся с тем же номером запроса",409,post("/attempts",REQUEST.replace("001","002")).statusCode());
            eq("Ошибочная принадлежность",400,post(MESSAGES,BATCH.replaceFirst("\\{","{\"attempt_id\":\"a-0002\",")).statusCode());
            eq("Открытая попытка без оценки",404,request(RESULT,null).statusCode());
            eq("Окончание до первой группы",200,post(MESSAGES,FINISH).statusCode());
            var early = Json.map(get(RESULT));
            eq("Пропуск до доставки",List.of(1L),early.get("missing_batches"));
            eq("Неполный журнал", "PRELIMINARY",early.get("finality"));
            eq("Без конечного положения нет вымышленного выезда за рамку",List.of(),early.get("violations"));
            eq("Пустой журнал не даёт успеха", "NOT_ACHIEVED",early.get("status"));

            // Отказ в середине транзакции: INSERT событий уже прошёл, UPDATE результата ещё не завершён.
            s.execute("CREATE TRIGGER fail_result BEFORE UPDATE ON result BEGIN SELECT RAISE(ABORT,'forced result failure'); END");
            var stderr = System.err;
            var trace = new java.io.ByteArrayOutputStream();
            try (var captured = new java.io.PrintStream(trace,true,java.nio.charset.StandardCharsets.UTF_8)) {
                System.setErr(captured);
                eq("Искусственный сбой пересчёта",500,post(MESSAGES,BATCH).statusCode());
            } finally { System.setErr(stderr); }
            eq("Отказ вызван триггером записи результата",true,trace.toString(java.nio.charset.StandardCharsets.UTF_8).contains("forced result failure"));
            eq("Откат группы и обоих событий",0L,number(s,"SELECT (SELECT count(*) FROM event_batch)+(SELECT count(*) FROM event)"));
            eq("Откат сохраняет прежний результат",early,get(RESULT));
            s.execute("DROP TRIGGER fail_result");
            eq("Повтор после восстановления записи","ACCEPTED",body(post(MESSAGES,BATCH)).get("status"));
            var result = Json.map(get(RESULT));
            eq("Оценка после восстановления","FINAL",result.get("finality"));
            eq("Окончательный результат без пропусков",List.of(),result.get("missing_batches"));
            eq("Повтор той же группы","DUPLICATE",body(post(MESSAGES,BATCH)).get("status"));
            eq("Изменённая группа не заменяет принятую",409,post(MESSAGES,BATCH.replace("2.5","5.5")).statusCode());
            eq("Фактическое число групп",1L,number(s,"SELECT count(*) FROM event_batch"));
            eq("Фактическое число событий",2L,number(s,"SELECT count(*) FROM event"));
            eq("Совпадение ревизий",1L,number(s,"SELECT count(*) FROM attempt JOIN result USING(attempt_id,journal_revision) WHERE journal_revision=1"));
            eq("Одна ошибка по событию 1 с контекстом",1L,number(s,"""
                SELECT count(*) FROM violation v JOIN event e ON e.attempt_id=v.attempt_id AND e.event_no=v.source_event_no
                WHERE v.type='COLLISION' AND v.source_event_no=1 AND v.t_ms=2000 AND json_extract(e.context,'$.object_id')='cone-1'
                """));
            eq("Повтор FINISH с другой длительностью",409,post(MESSAGES,FINISH.replace("3000","3500")).statusCode());
            eq("Лишняя группа после завершения",409,post(MESSAGES,BATCH.replace("number\":1","number\":2")).statusCode());
            constraint(s,"Внешний ключ группы","INSERT INTO event_batch VALUES ('a-4040',1,1)");
            constraint(s,"Повтор ключа группы","INSERT INTO event_batch VALUES ('a-0001',1,2)");
            constraint(s,"Неверная ссылка на событие","UPDATE violation SET source_event_no=99");
            constraint(s,"Правило другого упражнения","UPDATE violation SET type='STOP_LINE_PROHIBITED'");
            constraint(s,"Неверная ревизия","UPDATE result SET journal_revision=99");
            constraint(s,"Отрицательное время","UPDATE event SET t_ms=-1");
            constraint(s,"Нецелый номер","UPDATE event SET event_no=3.5 WHERE event_no=2");
            eq("Подмена версии сценария",409,changeScenario(data));
            eq("Чтение первоначальных условий",result,get(RESULT));
            eq("Проверка внешних ключей",0L,number(s,"SELECT count(*) FROM pragma_foreign_key_check"));
            try (ResultSet rs = s.executeQuery("PRAGMA integrity_check")) {
                rs.next();
                eq("Целостность файла SQLite","ok",rs.getString(1));
            }
        } finally { server.stop(0); }
        var copy = root.resolve("database-only");
        Files.createDirectories(copy);
        Files.copy(store.resolve("practice.sqlite"),copy.resolve("practice.sqlite"));
        server = start(data,copy);
        try {
            eq("История из одной БД без каталога JSON",1,Json.list(get("/attempts?learner_id=L-001&exercise_id=stop-zone")).size());
            eq("Фильтр по обучающемуся",0,Json.list(get("/attempts?learner_id=L-002")).size());
            eq("Чтение ошибки после перезапуска",1,Json.list(Json.map(get(RESULT)).get("violations")).size());
            eq("Разные попытки обязательны","SAME_ATTEMPT",Json.map(get("/compare?b=a-0001&a=a-0001")).get("reason"));
            checkIncomplete();
        } finally { server.stop(0); }
        var old = root.resolve("legacy");
        copy(store.resolve("attempts"),old.resolve("attempts"));
        Path stale = old.resolve("attempts/a-0001/result.json");
        Files.writeString(stale,"{\"finality\":\"PRELIMINARY\"}");
        server = start(data,old);
        try {
            eq("Перенос прежней папки JSON с устаревшей оценкой","FINAL",Json.map(get(RESULT)).get("finality"));
            eq("Прежние данные при импорте не перезаписываются","{\"finality\":\"PRELIMINARY\"}",Files.readString(stale));
        } finally { server.stop(0); }
        System.out.println("Проверки SQLite и HTTP: выполнено " + total + ", ошибок 0");
    }

    private static void checkIncomplete() throws Exception {
        String id = Json.str(body(post("/attempts",REQUEST.replace("stop-zone","intersection").replace("start-01","start-02"))).get("attempt_id"));
        var route = "/attempts/"+id+"/messages";
        var sample = Json.map(Json.parse(BATCH));
        var events = Json.list(sample.get("events"));
        events.remove(0);
        sample.put("event_count",1L);
        var position = Json.map(events.get(0));
        position.put("event_no",1L);
        Json.map(position.get("context")).put("z",65L);
        eq("Конечная зона без стоп-линии",200,post(route,Json.write(sample)).statusCode());
        var bad = Json.map(body(post(route,FINISH)).get("result"));
        eq("В журнале нет события проезда", "PRELIMINARY",bad.get("finality"));
        eq("Проезд без сигнала не зачтён","NOT_ACHIEVED",bad.get("status"));
        eq("Указана причина предварительной оценки","Не зафиксировано пересечение стоп-линии.",bad.get("integrity_note"));
        String another = Json.str(body(post("/attempts",REQUEST.replace("start-01","start-03"))).get("attempt_id"));
        route = "/attempts/"+another+"/messages";
        eq("Группа с двумя событиями",200,post(route,BATCH).statusCode());
        eq("Повтор номеров событий в новой группе",409,post(route,BATCH.replace("number\":1","number\":2")).statusCode());
        eq("FINISH раньше события",400,post(route,FINISH.replace("3000","2999")).statusCode());
        var noEnd = Json.map(body(post(route,FINISH.replace("3000","4000"))).get("result"));
        eq("Нет последнего кадра","PRELIMINARY",noEnd.get("finality"));
        eq("Пара с неполным журналом", "PRELIMINARY",Json.map(get("/compare?b="+another+"&a=a-0001")).get("reason"));
        eq("Пара с другим упражнением","DIFFERENT_EXERCISE",Json.map(get("/compare?b="+id+"&a=a-0001")).get("reason"));
        String foreign = Json.str(body(post("/attempts",REQUEST.replace("start-01","start-04").replace("L-001","L-002"))).get("attempt_id"));
        eq("Явный выбор попытки другого обучающегося","DIFFERENT_LEARNER",Json.map(get("/compare?b="+foreign+"&a=a-0001")).get("reason"));
    }

    private static int changeScenario(Path data) throws Exception {
        Path sc = data.resolve("exercises/stop-zone/scenario-1.json");
        var saved = Files.readString(sc);
        var changed = Json.map(Json.parse(saved));
        changed.put("speed_limit_mps",1L);
        try {
            Storage.writeAtomic(sc,changed);
            return post("/attempts",REQUEST.replace("start-01","changed")).statusCode();
        } finally { Files.writeString(sc,saved); }
    }

    private static HttpServer start(Path data, Path store) throws IOException {
        var server = HttpApi.start(0,data,store);
        base = "http://127.0.0.1:" + server.getAddress().getPort();
        return server;
    }

    private static Connection open(Path root) throws SQLException {
        var db = DriverManager.getConnection("jdbc:sqlite:" + root.resolve("practice.sqlite").toAbsolutePath());
        try (Statement s = db.createStatement()) { s.execute("PRAGMA foreign_keys=ON"); }
        return db;
    }

    private static long number(Statement s, String query) throws SQLException {
        try (ResultSet rs = s.executeQuery(query)) { rs.next(); return rs.getLong(1); }
    }

    private static void constraint(Statement s, String label, String query) throws SQLException {
        try {
            s.execute(query);
            throw new AssertionError("Нет ожидаемого отказа: " + label);
        } catch (SQLException ex) {
            eq(label,19,ex.getErrorCode());
        }
    }

    private static void eq(String label, Object expected, Object actual) {
        if (!Objects.equals(expected,actual))
            throw new AssertionError(label + " | ожидалось " + expected + " | получено " + actual);
        ++total;
        System.out.println("[OK] " + label + " | ожидалось " + expected + " | получено " + actual);
    }

    private static HttpResponse<String> request(String path, String data) throws Exception {
        var req = HttpRequest.newBuilder(URI.create(base+path)).timeout(Duration.ofSeconds(10));
        if (data != null) req.header("Content-Type","application/json").POST(HttpRequest.BodyPublishers.ofString(data));
        return HTTP.send(req.build(),HttpResponse.BodyHandlers.ofString());
    }

    private static HttpResponse<String> post(String path, String data) throws Exception { return request(path,data); }
    private static Object get(String path) throws Exception {
        var r = request(path,null);
        if (r.statusCode()!=200) throw new AssertionError(path+" "+r.statusCode()+" "+r.body());
        return Json.parse(r.body());
    }
    private static Map<String,Object> body(HttpResponse<String> r) { return Json.map(Json.parse(r.body())); }

    private static void copy(Path source, Path target) throws IOException {
        try (var stream = Files.walk(source)) {
            for (var file : stream.toList()) {
                var out = target.resolve(source.relativize(file));
                if (Files.isDirectory(file)) Files.createDirectories(out);
                else Files.copy(file,out);
            }
        }
    }
}
