using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DrivingSimulator.Vehicles;
using Newtonsoft.Json.Linq;
using Simulator.Client;
using UnityEngine;

namespace DrivingSimulator.Practice
{
    public sealed class PracticeSession : MonoBehaviour
    {
        [SerializeField] GameObject[] stopOnly, sites, green, yellow, red;
        readonly List<Task<JObject>> pending = new List<Task<JObject>>();
        DrivingCourse[] courses;
        DusterRunningGear car;
        PracticeService service;
        RegState journal;
        Task<JObject> assessment;
        readonly Frame frame = new Frame();
        readonly List<(RoadObject item, Rect bounds)> obstacles = new List<(RoadObject, Rect)>();
        string signal;
        double elapsed, settled;
        bool hasMoved;
        int lastDistance;
        Vector3 origin;
        Quaternion facing;
        public AttemptReview Review { get; private set; }
        public string ResultId { get; private set; }
        public string ResultInfo { get; private set; }
        public string Versions => $"Сценарий {courses[Selected].Scenario.ScenarioVersion}   ·   Правила {courses[Selected].RulesVersion}";
        public string Signal => signal;
        public float Travel => (float)frame.Z;
        public int Selected { get; private set; }
        public int Current { get; private set; }
        public string Title(int i) => courses[i].Title;
        public string Brief => courses[Selected].Brief;
        public bool Menu { get; private set; } = true;
        public bool Driving => !Menu && journal != null;
        public bool Result => !Menu && journal == null;
        public string Status { get; private set; }
        public string ResultTitle { get; private set; }
        public string ResultDetail { get; private set; }
        string[] details = Array.Empty<string>();
        int detail;
        public int DetailCount => details.Length;

        public void Initialize(DusterRunningGear vehicle)
        {
            car = vehicle; origin = car.transform.position; facing = car.transform.rotation;
            var dir = PracticeService.DirectoryPath;
            courses = Enumerable.Range(0, 3).Select(i => new DrivingCourse(Path.Combine(dir, "data"), i)).ToArray();
            var store = Environment.GetEnvironmentVariable("PRACTICE_STORE");
            service = new PracticeService(dir, string.IsNullOrWhiteSpace(store)
                ? Path.Combine(Application.persistentDataPath, "PracticeHistory") : Path.GetFullPath(store));
            Review = new AttemptReview(service);
            ShowSite(0);
            Status = courses[0].Brief;
        }

        void ShowSite(int i)
        {
            foreach (var g in stopOnly) g.SetActive(i == 0);
            for (int n = 0; n < sites.Length; n++) sites[n].SetActive(i == n + 1);
        }

        public void OpenHistory()
        {
            if (!Driving) Review.Open(courses[Menu ? Selected : Current]);
        }

        public void ComparePrevious()
        {
            if (Result && ResultId != null) Review.Previous(courses[Current],ResultId);
        }

        public void OpenMenu()
        {
            Review.Close();
            if (journal != null) Finish("ABORTED");
            Selected = Current;
            Preview(Selected);
            Menu = true;
        }

        public void Move(int delta)
        {
            if (Review.Active) Review.Move(delta);
            else if (Menu)
            {
                Selected = (Selected + delta + courses.Length) % courses.Length;
                Preview(Selected);
            }
            else if (Result && details.Length > 0)
            {
                detail = (detail + delta + details.Length) % details.Length;
                ResultDetail = details[detail];
            }
        }

        void Preview(int index)
        {
            ShowSite(index);
            var start = courses[index].Scenario.StartPose;
            car.ResetVehicle(origin + facing * new Vector3((float)start.X, 0, (float)start.Z),
                facing * Quaternion.Euler(0, (float)start.HeadingDeg, 0));
            signal = null;
            if (courses[index].Intersection) SetSignal(Restore.SignalAt(courses[index].Scenario,0));
        }

        public void Begin(int index)
        {
            if (journal != null) Finish("ABORTED");
            Review.Close();
            Selected = Current = index;
            ResultInfo = "";
            ResultId = null;
            var course = courses[index];
            Preview(index);
            lastDistance = int.MinValue;
            obstacles.Clear();
            foreach (var obj in course.Scenario.RoadObjects)
                if (obj.Polygon != null) obstacles.Add((obj, DrivingCourse.Bounds(obj.Polygon)));
            Menu = false; elapsed = settled = 0; hasMoved = false;
            signal = null; details = Array.Empty<string>(); detail = 0;
            Status = course.Hint; ResultTitle = ResultDetail = "";
            journal = new RegState();
            assessment = service.Collect(course.Scenario, course.RulesVersion, journal);
            pending.Add(assessment);
            UpdateFrame(false);
            Registrar.ProcessFrame(journal, course.Scenario, frame);
        }

        void UpdateFrame(bool reverse)
        {
            var course = courses[Current];
            var sc = course.Scenario;
            var p = Quaternion.Inverse(facing) * (car.transform.position - origin);
            frame.TMs = (long)Math.Round(elapsed * 1000);
            frame.X = p.x; frame.Z = p.z; frame.HeadingDeg = Mathf.DeltaAngle(facing.eulerAngles.y, car.transform.eulerAngles.y);
            frame.SpeedMps = car.SpeedMps; frame.Gear = reverse ? "REVERSE" : "FORWARD"; frame.FinishReason = null;
            frame.Signal = Restore.SignalAt(sc, frame.TMs);
            if (frame.Signal != signal) SetSignal(frame.Signal);
            frame.Contacts.Clear();
            foreach (var o in obstacles) if (course.Touches(o.bounds, frame)) frame.Contacts.Add(new Contact(o.item.ObjectId, o.item.Kind));
        }

        void SetSignal(string value)
        {
            signal = value;
            foreach (var g in green) g.SetActive(false);
            foreach (var g in yellow) g.SetActive(false);
            foreach (var g in red) g.SetActive(false);
            var active = signal == "GREEN" ? green : signal == "YELLOW" ? yellow : red;
            foreach (var g in active) g.SetActive(true);
        }

        public void Step(float dt, bool reverse)
        {
            if (!Driving) return;
            elapsed += dt;
            var course = courses[Current];
            var sc = course.Scenario;
            UpdateFrame(reverse);
            var center = new Vector2((float)frame.X, (float)frame.Z);
            if (!Registrar.Inside(sc.AreaBounds, frame.X, frame.Z)) { Finish("COMPLETED"); return; }
            if (course.Intersection)
            {
                if (course.Target.Contains(center))
                {
                    if (journal.HasCrossedStopLine) { Finish("COMPLETED"); return; }
                    else Status = "Пропущена стоп-линия · повторите заезд";
                }
                Registrar.ProcessFrame(journal, sc, frame);
                return;
            }
            int distance = Mathf.RoundToInt((course.Target.center.y - center.y) * 10);
            if (distance != lastDistance)
            {
                lastDistance = distance;
                string rest = (Mathf.Abs(distance) / 10f).ToString("0.0",System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
                Status = course.Hint + (Mathf.Abs(distance) < 3 ? " · у центра зоны" :
                    " · до центра " + rest + " м " + (distance > 0 ? "вперёд" : "назад"));
            }
            hasMoved |= car.SpeedMps > sc.StopSpeedMps;
            if (hasMoved && course.Target.Contains(center) && car.SpeedMps <= sc.StopSpeedMps)
            {
                settled += dt;
                if (settled >= 1.25) { Finish("COMPLETED"); return; }
            }
            else settled = 0;
            Registrar.ProcessFrame(journal, sc, frame);
        }

        public void Submit()
        {
            if (!Driving) return;
            if (courses[Current].Intersection && !journal.HasCrossedStopLine && courses[Current].Target.Contains(new Vector2((float)frame.X, (float)frame.Z)))
            { Status = "Пропущена стоп-линия · повторите заезд"; return; }
            Finish("COMPLETED");
        }

        void Finish(string reason)
        {
            frame.FinishReason = reason;
            Registrar.ProcessFrame(journal, courses[Current].Scenario, frame);
            journal = null;
            ResultTitle = "Разбор попытки";
            ResultDetail = "Сервер проверяет журнал…";
            if (assessment.IsFaulted || assessment.IsCanceled)
            {
                ResultTitle = "Оценка недоступна";
                ResultDetail = assessment.Exception?.GetBaseException().Message ?? "Нет связи с сервером оценки";
            }
        }

        public void Poll()
        {
            Review.Poll();
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                var job = pending[i];
                if (!job.IsCompleted) continue;
                pending.RemoveAt(i);
                var error = job.Exception;
                if (job != assessment) continue;
                if (error != null || job.IsCanceled)
                {
                    ResultTitle = "Оценка недоступна";
                    Status = ResultDetail = error?.GetBaseException().Message ?? "Нет связи с сервером оценки";
                    continue;
                }
                var r = job.Result;
                ResultId = (string)r["attempt_id"];
                ResultTitle = AttemptText.Outcome(r);
                ResultInfo = AttemptText.Identity(r);
                details = AttemptText.Details(r);
                ResultDetail = details[0];
            }
        }

        void OnDestroy()
        {
            if (journal != null) Finish("ABORTED");
            try { if (pending.Count > 0) Task.WaitAll(pending.ToArray(), 900); }
            catch (AggregateException) { }
            Review?.Close();
            service?.Dispose();
        }
    }
}
