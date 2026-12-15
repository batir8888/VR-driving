using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace DrivingSimulator.Practice
{
    /// <summary>Асинхронный просмотр попыток и выбор пары. Окончательное решение о сравнении принимает сервер.</summary>
    public sealed class AttemptReview
    {
        enum Page { Closed, List, Details, Comparison }
        readonly PracticeService service;
        Page page;
        Task<JToken> loading;
        JArray entries = new JArray();
        int selected, detail;
        string first;
        string[] lines = Array.Empty<string>();
        public bool Active => page != Page.Closed;
        public bool Listing => page == Page.List;
        public bool HasRows => Listing && loading == null && entries.Count > 0;
        public string Title { get; private set; }
        public string Course { get; private set; }
        public string Caption { get; private set; }
        public string Text { get; private set; }
        public string CourseId { get; private set; }
        public int SelectedRow => selected % 3;
        public int RowCount => HasRows ? Math.Min(3,entries.Count - selected / 3 * 3) : 0;
        public int DetailCount => lines.Length;
        public bool Pinned => first != null;
        public int Revision { get; private set; }
        public AttemptReview(PracticeService service) { this.service = service; }

        public void Open(DrivingCourse course)
        {
            Course = course.Title;
            CourseId = course.Scenario.ExerciseId;
            first = null;
            selected = 0;
            entries.Clear();
            Load(Page.List, service.History(CourseId), "История попыток");
        }

        public void Previous(DrivingCourse course, string id)
        {
            Course = course.Title;
            CourseId = course.Scenario.ExerciseId;
            first = null;
            entries.Clear();
            Load(Page.Comparison,service.Compare(id),"Сравнение попыток");
        }

        public void Close()
        {
            page = Page.Closed;
            Forget();
            Revision++;
        }

        public void Back()
        {
            if (!Listing && entries.Count > 0)
            {
                Forget();
                page = Page.List;
                Title = "История попыток";
                first = null;
                lines = Array.Empty<string>();
                Refresh();
            }
            else if (Listing && Pinned) { first = null; Refresh(); }
            else Close();
        }

        void Forget()
        {
            if (loading != null)
                _ = loading.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            loading = null;
        }

        void Load(Page target, Task<JToken> task, string heading)
        {
            Forget();
            page = target;
            loading = task;
            Title = heading;
            Text = "Загрузка данных…";
            Caption = "";
            lines = Array.Empty<string>();
            detail = 0;
            Revision++;
        }

        public void Poll()
        {
            if (loading == null || !loading.IsCompleted) return;
            var task = loading;
            loading = null;
            Revision++;
            if (task.IsFaulted || task.IsCanceled)
            {
                Text = task.Exception?.GetBaseException().Message ?? "Чтение прервано";
                return;
            }
            if (Listing) entries = (JArray)task.Result;
            else if (page == Page.Details)
            {
                var r = task.Result;
                Title = AttemptText.Outcome(r);
                Caption = AttemptText.Identity(r);
                lines = AttemptText.Details(r);
            }
            else
            {
                var r = task.Result;
                if (!(bool)r["comparable"]) lines = new[]{(string)r["message"]};
                else
                {
                    var a = AttemptText.Number((string)r["attempt_a"]);
                    var b = AttemptText.Number((string)r["attempt_b"]);
                    var errorsA = ((JArray)r["violations_a"]).Count;
                    var errorsB = ((JArray)r["violations_b"]).Count;
                    Caption = $"Попытки {a} и {b}  ·  версии совпадают";
                    var summary = new List<string> {
                        $"{a}  {AttemptText.Status((string)r["status_a"])}  ·  ошибок {errorsA}\n" +
                        $"{b}  {AttemptText.Status((string)r["status_b"])}  ·  ошибок {errorsB}\n" +
                        $"Время {b} относительно {a}   " + AttemptText.Signed((long)r["duration_diff_ms"] / 1000d) + " с"
                    };
                    foreach (var difference in ((JObject)r["violations_diff"]).Properties())
                        summary.Add($"{AttemptText.Rule(difference.Name)}\nИзменение числа ошибок  {AttemptText.Signed((int)difference.Value)}");
                    lines = summary.ToArray();
                }
            }
            Refresh();
        }

        public void Move(int delta)
        {
            if (HasRows) selected = (selected + delta + entries.Count) % entries.Count;
            else if (!Listing && lines.Length > 0) detail = (detail + delta + lines.Length) % lines.Length;
            else return;
            Refresh();
        }

        public void SelectRow(int n)
        {
            if (n >= 0 && n < RowCount) Move(n - SelectedRow);
        }

        public void Select(bool compare)
        {
            if (!HasRows) return;
            string id = (string)entries[selected]["attempt_id"];
            if (entries[selected]["state"].ToString() != "FINISHED")
            {
                Text = "Попытка не завершена. Итоговой оценки пока нет.";
                Revision++;
                return;
            }
            if (first != null)
            {
                if (id == first) { first = null; Refresh(); return; }
                Load(Page.Comparison,service.Compare(id, first),"Сравнение попыток");
            }
            else if (!compare) Load(Page.Details,service.Result(id),"Разбор попытки");
            else if (entries.Count > 1) { first = id; Move(selected == 0 ? 1 : -1); }
            else { Text = "Для сравнения нужна ещё одна попытка этого упражнения."; Revision++; }
        }

        public string Row(int i)
        {
            var entry = entries[selected / 3 * 3 + i];
            string id = (string)entry["attempt_id"];
            var label = entry["state"].ToString() != "FINISHED" ? "Не завершена" :
                (string)entry["finality"] == "PRELIMINARY" ? "Предварительно" :
                (long)entry["error_count"] == 0 ? "Без ошибок" : "Ошибок " + entry["error_count"];
            return $"{(first == id ? "А  " : "")}{AttemptText.Number(id)}   ·   {AttemptText.Date(entry)}   ·   {label}";
        }

        void Refresh()
        {
            Revision++;
            if (Listing)
            {
                if (entries.Count == 0) { Text = "Здесь появятся результаты после первой попытки."; return; }
                var e = entries[selected];
                string duration = e["duration_ms"]?.Type == JTokenType.Integer ? AttemptText.Duration(e) + "   ·   " : "";
                Caption = $"{selected+1} из {entries.Count}   ·   {duration}{AttemptText.Versions(e)}";
                Text = Pinned ? $"Выбрана {AttemptText.Number(first)}. Укажите вторую попытку." : "Выберите попытку для разбора или сравнения.";
            }
            else if (lines.Length > 0)
                Text = (page == Page.Comparison && lines.Length > 1 ? $"{detail+1}/{lines.Length}  ·  " : "") + lines[detail];
        }
    }

    public static class AttemptText
    {
        static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
        public static string Number(string id) => "№" + id.Substring(2).TrimStart('0');
        public static string Signed(double delta) => delta.ToString("+0.###;-0.###;0",Ru);
        public static string Duration(JToken r) => ((long)r["duration_ms"] / 1000d).ToString("0.###",Ru) + " с";
        public static string Date(JToken r) => r["started_at"].ToObject<DateTimeOffset>().ToLocalTime().ToString("dd.MM.yy  HH:mm",Ru);
        public static string Versions(JToken r) => $"Сценарий {r["scenario_version"]}   ·   Правила {r["rules_version"]}";
        public static string Identity(JToken r) => $"{Number((string)r["attempt_id"])}   ·   {Versions(r)}";
        public static string Status(string status) => status == "ACHIEVED" ? "Выполнено" : "Не выполнено";
        public static string Outcome(JToken r)
        {
            var state = (string)r["finality"] != "FINAL" ? "Предварительно" :
                (string)r["finish_reason"] == "ABORTED" ? "Прервано" : Status((string)r["status"]);
            return state + "   ·   " + Duration(r);
        }

        public static string Rule(string code) => code switch {
            "STOP_LINE_PROHIBITED" => "Сигнал светофора", "COLLISION" => "Столкновение",
            "LEFT_AREA" => "Выезд за границу", "BORDER_CONTACT" => "Касание границы",
            "NOT_STOPPED" => "Нет остановки", "TARGET_ZONE_MISSED" => "Положение автомобиля",
            "WRONG_ORIENTATION" => "Ориентация автомобиля", "WRONG_ENTRY_DIRECTION" => "Направление заезда",
            "ATTEMPT_ABORTED" => "Прерывание", "SPEED_LIMIT_EXCEEDED" => "Превышение скорости",
            _ => code
        };

        public static string[] Details(JToken r)
        {
            var items = new List<string>();
            if ((string)r["finality"] != "FINAL")
            {
                string gaps = string.Join(", ",r["missing_batches"].Take(8).Select(x => x.ToString()));
                items.Add((string)r["integrity_note"] + (gaps.Length > 0 ? "\nПропущены группы " + gaps : ""));
            }
            var errors = (JArray)r["violations"];
            for (int i = 0; i < errors.Count; i++)
            {
                var v = errors[i];
                string reason = ((string)v["reason"]).Replace("при сигнале RED","на красный сигнал")
                    .Replace("при сигнале YELLOW","на жёлтый сигнал").Replace("объект car-left","автомобиль слева")
                    .Replace("объект car-right","автомобиль справа").Replace("с границей border-left","с левой границей места")
                    .Replace("с границей border-right","с правой границей места").Replace("объект cone-","конус №")
                    .Replace("объект obstacle-1","островок за перекрёстком");
                reason = Regex.Replace(reason,@"(?<=\d)\.(?=\d)",",").Replace(" градусов","°");
                string time = ((long)v["t_ms"]/1000d).ToString("0.###",Ru);
                items.Add($"{i+1}/{errors.Count}  ·  {time} с  ·  {Rule((string)v["type"])}\n{char.ToUpper(reason[0],Ru)}{reason.Substring(1)}.");
            }
            if (items.Count == 0) items.Add("Упражнение завершено без нарушений.");
            return items.ToArray();
        }
    }
}
