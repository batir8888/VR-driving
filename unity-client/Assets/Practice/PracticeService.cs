using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Simulator.Client;

namespace DrivingSimulator.Practice
{
    /// <summary>Один локальный сервер, общий для упражнений и просмотра сохранённых попыток.</summary>
    public sealed class PracticeService : IDisposable
    {
        public const string Learner = "L-001";
        readonly HttpClient http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        readonly object gate = new object();
        readonly ProcessStartInfo info;
        Process host;
        Task<string> endpoint;
        public static string DirectoryPath => Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath,
            UnityEngine.Application.isEditor ? "../Library/PracticeServiceSql" : "../PracticeService"));

        public PracticeService(string directory, string store)
        {
            string Quote(string path) => "\"" + path + "\"";
            var jars = Path.Combine(directory,"practice.jar") + Path.PathSeparator + Path.Combine(directory,"sqlite-jdbc.jar");
            info = new ProcessStartInfo(Path.Combine(directory, "runtime/bin/java.exe"),
                "--enable-native-access=ALL-UNNAMED -Dfile.encoding=UTF-8 -cp " + Quote(jars) +
                " sim.PracticeHost " + Quote(Path.Combine(directory, "data")) + " " + Quote(store))
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true
            };
        }

        Task<string> Address()
        {
            lock (gate)
            {
                stop.Token.ThrowIfCancellationRequested();
                if (host == null || host.HasExited)
                {
                    host?.Dispose();
                    host = Process.Start(info);
                    endpoint = ReadAddress(host);
                }
                return endpoint;
            }
        }

        static async Task<string> ReadAddress(Process process)
        {
            var line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
            if (!int.TryParse(line, out int port)) throw new IOException("Сервер оценки не запустился. Проверьте комплект программы и историю.");
            return "http://127.0.0.1:" + port;
        }

        ChannelResponse Post(string path, string json)
        {
            try
            {
                var url = Address().GetAwaiter().GetResult();
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var r = http.PostAsync(url + path, content, stop.Token).GetAwaiter().GetResult())
                    return new ChannelResponse((int)r.StatusCode, r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            }
            catch (HttpRequestException) { return null; }
            catch (TaskCanceledException) when (!stop.IsCancellationRequested) { return null; }
        }

        async Task<JToken> Get(string path)
        {
            for (int i = 0; i < 3; i++)
            {
                try
                {
                    var url = await Address().ConfigureAwait(false);
                    using (var r = await http.GetAsync(url + path, stop.Token).ConfigureAwait(false))
                    {
                        var body = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (r.IsSuccessStatusCode) return JToken.Parse(body);
                        if ((int)r.StatusCode < 500) throw new IOException(Reason(body));
                    }
                }
                catch (HttpRequestException) { }
                catch (TaskCanceledException) when (!stop.IsCancellationRequested) { }
                await Task.Delay((i + 1) * 200, stop.Token).ConfigureAwait(false);
            }
            throw new IOException("Сервер не ответил. Откройте историю ещё раз.");
        }

        static string Reason(string message)
        {
            try { return (string)JObject.Parse(message)["message"] ?? "Запрос отклонён."; }
            catch (Newtonsoft.Json.JsonException) { return "Запрос отклонён."; }
        }

        public Task<JToken> History(string course) =>
            Task.Run(() => Get("/attempts?learner_id=" + Learner + "&exercise_id=" + Uri.EscapeDataString(course)));
        public Task<JToken> Result(string id) =>
            Task.Run(() => Get("/attempts/" + Uri.EscapeDataString(id) + "/result"));
        public Task<JToken> Compare(string idB, string idA = null) =>
            Task.Run(() => Get("/compare?b=" + Uri.EscapeDataString(idB) + (idA == null ? "" : "&a=" + Uri.EscapeDataString(idA))));

        public Task<JObject> Collect(Scenario scenario, int rulesVersion, RegState journal) => Task.Run(async () =>
        {
            var create = new JObject
            {
                ["learner_id"] = Learner, ["exercise_id"] = scenario.ExerciseId,
                ["scenario_version"] = scenario.ScenarioVersion, ["rules_version"] = rulesVersion,
                ["request_id"] = Guid.NewGuid().ToString("N")
            }.ToString();
            ChannelResponse reply;
            int delay = 250;
            while ((reply = Post("/attempts",create)) == null || reply.Code >= 500)
            {
                await Task.Delay(delay,stop.Token).ConfigureAwait(false);
                delay = Math.Min(4000, delay * 2);
            }
            if (reply.Code != 201) throw new IOException(Reason(reply.Body));
            var id = (string)JObject.Parse(reply.Body)["attempt_id"];
            var delivery = new DeliveryState();
            using (stop.Token.Register(() => delivery.Stop.Set()))
            {
                while (true)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    var status = Delivery.Pump(journal.Outbox, delivery, id, Post,
                        ms => delivery.Stop.Wait(TimeSpan.FromMilliseconds(ms)));
                    if (delivery.Rejected.Count > 0) throw new IOException(Reason(delivery.Rejected[0].Reason));
                    if (status == PumpResult.Done) break;
                    await Task.Delay(60, stop.Token).ConfigureAwait(false);
                }
                return (JObject)await Get("/attempts/" + id + "/result").ConfigureAwait(false);
            }
        });

        public void Dispose()
        {
            stop.Cancel();
            lock (gate)
            {
                host?.StandardInput.Close();
                host?.Dispose();
                http.Dispose();
            }
        }
    }
}
