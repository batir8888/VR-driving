using System.Threading.Tasks;
using UnityEngine;
using DrivingSimulator.Practice;
var deadline=Time.realtimeSinceStartup+30f;
while (Time.realtimeSinceStartup<deadline)
{
    var running=UnityEngine.Object.FindAnyObjectByType<DusterPractice>();
    if (Application.isPlaying && running != null && running.Session != null && running.Session.Menu && Time.frameCount>=5)
        return new {running=true,frame=Time.frameCount};
    await Task.Delay(100);
}
throw new System.TimeoutException("Сцена не начала обновляться.");
