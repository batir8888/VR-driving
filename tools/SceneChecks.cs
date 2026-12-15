// Unity Pipeline, script eval --file. Запускать в Play Mode с отдельной PRACTICE_STORE.
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using DrivingSimulator.Practice;
using DrivingSimulator.Vehicles;
using Newtonsoft.Json.Linq;

string store = Environment.GetEnvironmentVariable("PRACTICE_STORE");
if (string.IsNullOrWhiteSpace(store) || !Application.isPlaying)
    throw new InvalidOperationException("Нужны Play Mode и отдельная PRACTICE_STORE для контрольных попыток.");
var practice = UnityEngine.Object.FindAnyObjectByType<DusterPractice>();
var car = UnityEngine.Object.FindAnyObjectByType<DusterRunningGear>();
var session = practice.Session;
var report = new List<string>();
var input = InputSystem.AddDevice<Gamepad>("PracticeCheck");
float priorStep = Time.captureDeltaTime;
Time.captureDeltaTime = .04f;
var startFrame = Time.frameCount;
Directory.CreateDirectory(store);

void Check(bool ok, string description)
{
    report.Add((ok ? "[OK] " : "[FAIL] ") + description);
    if (!ok) throw new InvalidOperationException(string.Join("\n",report));
}

async Task Frames(int n)
{
    for (int i=0; i<n; i++) await Awaitable.NextFrameAsync();
}

void Controls(float gas=0, float brake=0, float turn=0, bool direction=false)
{
    var state = new GamepadState {leftStick=new Vector2(turn,0), rightTrigger=gas, leftTrigger=brake};
    InputSystem.QueueStateEvent(input,state.WithButton(GamepadButton.South,direction));
}

async Task WaitFor(Func<bool> done)
{
    float deadline = Time.realtimeSinceStartup+15f;
    while (!done() && Time.realtimeSinceStartup<deadline) await Frames(1);
    if (!done()) throw new TimeoutException("Не получен ответ сервера. " + session.ResultDetail + " " + session.Review.Text);
    await Frames(3);
}

JObject Read(string id,string part)
{
    return JObject.Parse(File.ReadAllText(Path.Combine(store,"attempts",id,part+".json")));
}

async Task Configure()
{
    var wheel=practice.Wheel;
    wheel.Start();
    Controls();
    await Frames(4);
    wheel.Capture();
    Controls(turn:1);
    await Frames(3);
    wheel.Capture();
    Controls(gas:1);
    await Frames(3);
    wheel.Capture();
    Controls(brake:1);
    await Frames(3);
    wheel.Capture();
    Controls(direction:true);
    await Frames(3);
    wheel.Capture();
    Controls();
    await Frames(4);
    Check(wheel.Connected && !wheel.Configuring, "Назначены ось руля, две педали и кнопка D/R на виртуальном устройстве.");
}

async Task Choose(int index)
{
    session.OpenMenu();
    session.Move(index-session.Selected);
    await Frames(4);
    Check(session.Menu && session.Selected==index && !string.IsNullOrWhiteSpace(session.Brief),
        "Карточка задания до старта. " + session.Title(index) + " | " + session.Brief);
    practice.Confirm();
    Controls();
    await Frames(8);
    Check(session.Driving && session.Current==index && !practice.Reverse && car.SpeedMps<.1f
        && Mathf.Abs(session.Travel-(index==2?3f:0f))<.05f && (index!=1 || session.Signal=="GREEN"),
        "Восстановлены положение и направление, автомобиль неподвижен" + (index==1?", сигнал зелёный.":"."));
}

async Task<string> Drive(int index, bool fault)
{
    await Choose(index);
    if (index==2)
    {
        Controls(direction:true);
        await Frames(3);
        Controls();
        await Frames(2);
        Check(practice.Reverse,"На остановке кнопка перевела коробку в R.");
    }
    if (index==1 && fault) await Frames(175);
    float target=index==0 ? (fault?30f:43f) : index==1?65f:-7.5f;
    float limit=index==0?6f:index==1?7.1f:1.9f;
    int first=Time.frameCount;
    while (session.Driving && Time.frameCount-first<650)
    {
        float remaining=(target-session.Travel)*(index==2?-1f:1f);
        float speed=car.SpeedMps;
        float aim=Mathf.Min(limit, Mathf.Sqrt(6f*Mathf.Max(0,remaining)));
        float brake=remaining<.15f ? 1f : Mathf.Clamp01((speed-aim)*1.45f);
        float gas=brake>0?0:Mathf.Clamp01((aim-speed)*1.9f+.03f);
        // Уменьшаем ход руля по мере приближения к углу, чтобы не задеть границу на выбеге.
        float angle=Mathf.Abs(Mathf.DeltaAngle(car.transform.eulerAngles.y,0));
        float turn=index==2 && fault && session.Travel< -4.65f ? Mathf.Clamp((11.6f-angle)*.18f,0f,.6f) : 0f;
        Controls(gas,brake,turn);
        if (index==0 && fault && remaining<.2f && speed<.15f)
        {
            Controls(brake:1);
            await Frames(8);
            session.Submit();
        }
        await Frames(1);
    }
    Controls();
    Check(!session.Driving && session.Result,"Окончание заезда по условию упражнения или команде водителя.");
    await WaitFor(()=>session.ResultId!=null);
    string id=session.ResultId;
    var result=Read(id,"result");
    var log=Read(id,"log");
    var events=(JArray)log["events"];
    var violations=(JArray)result["violations"];
    string[] types=violations.Select(v=>(string)v["type"]).ToArray();
    string code=index==0?"TARGET_ZONE_MISSED":index==1?"STOP_LINE_PROHIBITED":"WRONG_ORIENTATION";
    string expected=fault?"NOT_ACHIEVED":"ACHIEVED";
    Check((string)result["status"]==expected && (string)result["finality"]=="FINAL" &&
        (fault?types.Length==1 && types[0]==code:types.Length==0),
        $"{id} | {session.Title(index)} | ожидалось {expected} {(fault?code:"")} | получено {result["status"]} {string.Join(", ",types)} | {session.ResultTitle}");
    Check(violations.All(v=>v["t_ms"]!=null && !string.IsNullOrEmpty((string)v["reason"])) &&
          events.Count>1 && (string)events.Last["type"]=="POSITION_SAMPLE" &&
          (long)events.Last["t_ms"]==(long)Read(id,"attempt")["duration_ms"],
          "Журнал содержит завершающее положение. Ошибки снабжены временем и причиной. " + session.ResultDetail.Replace("\n"," "));
    if (index==1)
    {
        var line=events.Single(v=>(string)v["type"]=="STOP_LINE_CROSSED");
        string signal=fault?"RED":"GREEN";
        Check((string)line["context"]["signal"]==signal && (!fault || violations.Any(v=>
            (long?)v["source_event_no"]==(long)line["event_no"] && (long)v["t_ms"]==(long)line["t_ms"])),
            $"Стоп-линия | ожидался {signal} | {line["context"]["signal"]} | {line["t_ms"]} мс.");
    }
    return id;
}

async Task Review(string bad,string good)
{
    var r=session.Review;
    session.OpenHistory();
    await WaitFor(()=>r.RowCount>=2);
    Check(r.Row(0).StartsWith(AttemptText.Number(good)) && r.Row(1).StartsWith(AttemptText.Number(bad)),
        "В истории сначала новая попытка. " + r.Row(0)+" | "+r.Row(1));
    session.Move(1);
    practice.Confirm();
    await WaitFor(()=> r.DetailCount>0);
    Check(r.Text.Contains("Положение автомобиля"),"Открыта сохранённая ошибка. " + r.Text.Replace("\n"," "));
    practice.Back();
    practice.Alternate();
    Check(r.Pinned && r.SelectedRow==0,"Первая попытка закреплена. Выбрана вторая.");
    practice.Confirm();
    await WaitFor(()=>r.DetailCount>0);
    Check(r.Text.Contains("Не выполнено") && r.Text.Contains("Выполнено") && r.Text.Contains("относительно"),
        "Сравнение двух выбранных попыток. " + r.Text.Replace("\n"," "));
    session.Move(1);
    Check(r.Text.Contains("-1"),"Изменение числа ошибок. " + r.Text.Replace("\n"," "));
    r.Close();
}

try
{
    Check(session.Menu && car.GetComponentsInChildren<WheelCollider>().Length==4,"Сцена загружена, есть четыре WheelCollider.");
    await Configure();
    string bad = await Drive(0,true);
    string good = await Drive(0,false);
    await Review(bad,good);
    await Drive(1,true);
    await Drive(1,false);
    await Drive(2,true);
    await Drive(2,false);
    Check(Time.frameCount-startFrame>500,"Сцена продолжала обновляться во время передачи событий.");
}
finally
{
    Controls();
    practice.Wheel.Clear();
    InputSystem.RemoveDevice(input);
    Time.captureDeltaTime=priorStep;
    session.OpenMenu();
    File.WriteAllLines(Path.Combine(store,"scene-checks.txt"),report);
}
return new { passed=report.Count,store,attempts=6 };
