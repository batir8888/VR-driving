using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Simulator.Client;
using UnityEngine;

namespace DrivingSimulator.Practice
{
    public sealed class DrivingCourse
    {
        public static readonly string[] Ids = { "stop-zone", "intersection", "reverse-parking" };
        public readonly Scenario Scenario;
        public readonly string Title;
        public readonly int RulesVersion;
        public readonly Rect Target;
        public readonly Rect Area;
        public readonly string Brief;
        public readonly string Hint;
        public bool Intersection => Scenario.ExerciseId == "intersection";

        public DrivingCourse(string data, int index)
        {
            var dir = Path.Combine(data, "exercises", Ids[index]);
            Title = (string)JObject.Parse(File.ReadAllText(Path.Combine(dir, "exercise.json")))["title"];
            string Latest(string prefix) => Directory.GetFiles(dir, prefix + "-*.json")
                .OrderByDescending(path => int.TryParse(Path.GetFileNameWithoutExtension(path).Substring(prefix.Length + 1), out var n) ? n : -1)
                .First();
            var j = JObject.Parse(File.ReadAllText(Latest("scenario")));
            RulesVersion = (int)JObject.Parse(File.ReadAllText(Latest("rules")))["rules_version"];
            var start = j["start_pose"];
            var tol = j["tolerances"];
            Scenario = new Scenario
            {
                ExerciseId = Ids[index],
                ScenarioVersion = (int)j["scenario_version"],
                StartPose = new Simulator.Client.Pose { X = (double)start["x"], Z = (double)start["z"], HeadingDeg = (double)start["heading_deg"] },
                AreaBounds = j["area_bounds"].ToObject<double[][]>(),
                TargetZone = j["target_zone"].ToObject<double[][]>(),
                TravelDirection = (string)j["travel_direction"],
                TaskText = (string)j["task_text"],
                LengthM = (double)j["vehicle_size"]["length_m"],
                WidthM = (double)j["vehicle_size"]["width_m"],
                StopSpeedMps = (double)tol["stop_speed_mps"],
                SpeedLimitMps = (double)j["speed_limit_mps"],
                HeadingTolDeg = (double)tol["heading_deg"],
                SamplePeriodMs = (int)j["sample_period_ms"],
                TargetHeadingDeg = (double?)j["target_heading_deg"] ?? 0
            };
            foreach (var item in j["road_objects"])
            {
                var geometry = item["geometry"];
                var state = item["initial_state"];
                var obj = new RoadObject
                {
                    Kind = (string)item["kind"],
                    ObjectId = (string)item["object_id"],
                    Polygon = geometry["polygon"]?.ToObject<double[][]>(),
                    Line = geometry["line"]?.ToObject<double[][]>(),
                    Direction = geometry["direction"]?.ToObject<double[]>(),
                    Position = geometry["position"]?.ToObject<double[]>()
                };
                if (state["program"] != null)
                {
                    obj.Program = state["program"].Select(p => new SignalPhase { Signal = (string)p["signal"], DurationMs = (long)p["duration_ms"] }).ToArray();
                    obj.PhaseIndex = (int)state["phase_index"];
                    obj.PhaseOffsetMs = (long)state["phase_offset_ms"];
                }
                Scenario.RoadObjects.Add(obj);
            }
            Target = Bounds(Scenario.TargetZone);
            Area = Bounds(Scenario.AreaBounds);
            string limit = (Scenario.SpeedLimitMps * 3.6).ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")) + " км/ч";
            if (Math.Abs(Scenario.SpeedLimitMps - 8.3) < 0.0001) limit = "30 км/ч";
            Brief = index == 0 ? $"Со старта прямо, до {limit}. Остановитесь так, чтобы автомобиль целиком оказался в жёлтой рамке." :
                index == 1 ? $"От начала полосы прямо, до {limit}. Пересеките стоп-линию на зелёный и доедьте до конечной зоны." :
                $"Место позади, между машинами. Выберите R, до {limit}. Остановитесь целиком в рамке вдоль линий.";
            Hint = (index == 0 ? "Остановка в рамке" : index == 1 ? "Прямо на зелёный" : "Назад между машинами") + " · до " + limit;
        }

        public static Rect Bounds(double[][] points) => Rect.MinMaxRect((float)points.Min(p => p[0]), (float)points.Min(p => p[1]),
            (float)points.Max(p => p[0]), (float)points.Max(p => p[1]));

        // Separating axes for an oriented vehicle footprint and an axis-aligned course marking.
        public bool Touches(Rect box, Frame f)
        {
            double a = f.HeadingDeg * Math.PI / 180, s = Math.Sin(a), c = Math.Cos(a);
            double dx = f.X - box.center.x, dz = f.Z - box.center.y;
            double hw = Scenario.WidthM / 2, hl = Scenario.LengthM / 2, ex = box.width / 2, ez = box.height / 2;
            return Math.Abs(dx) <= ex + hw * Math.Abs(c) + hl * Math.Abs(s) &&
                   Math.Abs(dz) <= ez + hw * Math.Abs(s) + hl * Math.Abs(c) &&
                   Math.Abs(dx * c - dz * s) <= hw + ex * Math.Abs(c) + ez * Math.Abs(s) &&
                   Math.Abs(dx * s + dz * c) <= hl + ex * Math.Abs(s) + ez * Math.Abs(c);
        }
    }
}
