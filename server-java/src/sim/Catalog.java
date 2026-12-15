package sim;

import java.nio.file.Files;
import java.nio.file.Path;
import java.sql.SQLException;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Objects;

/** Проверка справочников и фиксация неизменяемых условий при создании попытки. */
record Catalog(Map<String,Object> learner, Map<String,Object> exercise,
               Map<String,Object> scenario, Map<String,Object> rules) {
    static final class Refusal extends RuntimeException {
        private static final long serialVersionUID = 1L;
        final long code;
        Refusal(long code, String message) { super(message); this.code = code; }
    }

    private static long latest(Path dir, String prefix) {
        List<Long> versions = Storage.versions(dir, prefix);
        return versions.isEmpty() ? -1 : versions.get(versions.size() - 1);
    }

    static Catalog read(Path data, String learnerId, String exerciseId, Long sv, Long rv) {
        if (exerciseId == null || !exerciseId.matches("[a-z0-9-]+"))
            throw new Refusal(404, "неизвестное упражнение");
        Path dir = data.resolve("exercises").resolve(exerciseId);
        var learner = Json.list(Storage.read(data.resolve("learners.json"))).stream().map(Json::map)
            .filter(v -> Objects.equals(v.get("learner_id"), learnerId)).findFirst().orElse(null);
        if (learner == null || !Files.isRegularFile(dir.resolve("exercise.json")))
            throw new Refusal(404, "неизвестный обучающийся или упражнение");
        if (sv == null) sv = latest(dir, "scenario");
        if (rv == null) rv = latest(dir, "rules");
        Path scenarioPath = dir.resolve("scenario-" + sv + ".json");
        Path rulesPath = dir.resolve("rules-" + rv + ".json");
        if (!Files.isRegularFile(scenarioPath) || !Files.isRegularFile(rulesPath))
            throw new Refusal(422, "версия сценария или правил отсутствует");
        try {
            var ex = Json.map(Storage.read(dir.resolve("exercise.json")));
            var sc = Json.map(Storage.read(scenarioPath));
            var rules = Json.map(Storage.read(rulesPath));
            var catalog = new Catalog(learner, ex, sc, rules);
            if (!exerciseId.equals(ex.get("exercise_id")) || !exerciseId.equals(sc.get("exercise_id"))
                    || !exerciseId.equals(rules.get("exercise_id")) || !sv.equals(sc.get("scenario_version"))
                    || !rv.equals(rules.get("rules_version")) || sv <= 0 || rv <= 0)
                throw new Refusal(422, "описание не соответствует номеру версии или упражнению");
            catalog.validate();
            return catalog;
        } catch (IllegalArgumentException | IndexOutOfBoundsException ex) {
            throw new Refusal(422, "неполное описание задания: " + ex.getMessage());
        }
    }

    private void validate() {
        Json.str(exercise.get("title"));
        var start = Json.map(scenario.get("start_pose"));
        for (String key : List.of("x","z","heading_deg")) Json.num(start.get(key));
        Json.list(scenario.get("road_objects"));
        Json.str(scenario.get("travel_direction"));
        var facts = new AttemptFacts(Map.of(), exercise, scenario);
        if (facts.targetZone.length < 3 || Geometry.polygon(scenario.get("area_bounds")).length < 3
                || facts.speedLimit <= 0 || facts.length <= 0 || facts.width <= 0
                || facts.stopSpeed < 0 || facts.speedOver < 0 || facts.headingTol < 0
                || Json.integer(scenario.get("sample_period_ms")) <= 0
                || Json.str(scenario.get("task_text")).isBlank()
                || ("REVERSE_PARKING".equals(facts.kind) && facts.targetHeading == null)
                || ("SIGNALIZED_INTERSECTION".equals(facts.kind) && facts.permittedSignals.isEmpty()))
            throw new Refusal(422, "сценарий недоступен или неполон");
        var enabled = Json.list(rules.get("enabled_rules"));
        long defined = AssessmentRule.CATALOG.stream().filter(r -> enabled.contains(r.code)).count();
        if (defined != enabled.size() || !enabled.contains("ATTEMPT_ABORTED") || !enabled.contains("TARGET_ZONE_MISSED"))
            throw new Refusal(422, "недопустимый набор правил оценки");
    }

    void register(Database db) throws SQLException {
        var id = exercise.get("exercise_id");
        var sv = scenario.get("scenario_version");
        var rv = rules.get("rules_version");
        var oldExercise = db.one("SELECT title,kind FROM exercise WHERE exercise_id=?", id);
        var oldScenario = db.one("SELECT configuration FROM scenario_version WHERE exercise_id=? AND scenario_version=?", id, sv);
        var oldRules = db.one("SELECT change_note FROM rule_version WHERE exercise_id=? AND rules_version=?", id, rv);
        var enabled = Json.list(rules.get("enabled_rules"));
        if ((oldScenario != null && !scenario.equals(Json.parse(Json.str(oldScenario.get("configuration")))))
                || (oldRules != null && (!Objects.equals(oldRules.get("change_note"), rules.get("change_note"))
                    || !new HashSet<>(enabled).equals(new HashSet<>(ruleCodes(db,id,rv)))))
                || (oldExercise != null && !oldExercise.get("kind").equals(exercise.get("kind"))))
            throw new Refusal(409, "условия уже использованы в другой конфигурации, укажите новую версию");
        db.execute("INSERT INTO learner VALUES (?,?) ON CONFLICT DO NOTHING", learner.get("learner_id"),learner.get("code"));
        if (oldExercise == null)
            db.execute("INSERT INTO exercise VALUES (?,?,?)",id,exercise.get("title"),exercise.get("kind"));
        if (oldScenario == null)
            db.execute("INSERT INTO scenario_version(exercise_id,scenario_version,configuration) VALUES (?,?,?)",
                id,sv,Json.write(scenario));
        if (oldRules == null) {
            db.execute("INSERT INTO rule_version VALUES (?,?,?)",id,rv,rules.get("change_note"));
            for (var rule : AssessmentRule.CATALOG)
                if (enabled.contains(rule.code))
                    db.execute("INSERT INTO assessment_rule VALUES (?,?,?,?)",id,rv,rule.code,rule.eventType);
        }
    }

    static List<Object> ruleCodes(Database db, Object id, Object rv) throws SQLException {
        List<Object> list = new ArrayList<>();
        for (var row : db.rows("SELECT rule_code FROM assessment_rule WHERE exercise_id=? AND rules_version=?", id,rv))
            list.add(row.get("rule_code"));
        return list;
    }
}
