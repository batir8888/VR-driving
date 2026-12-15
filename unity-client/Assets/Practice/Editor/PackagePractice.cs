using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace DrivingSimulator.Practice.Editor
{
    [InitializeOnLoad]
    public sealed class PackagePractice : IPostprocessBuildWithReport
    {
        static readonly string Project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        static readonly string Cache = Path.Combine(Project, "Library", "PracticeServiceSql");

        static PackagePractice()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode) Prepare();
            };
        }

        static void Prepare()
        {
            var script = Path.GetFullPath(Path.Combine(Project, "..", "package-practice.ps1"));
            var info = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -Destination \"{Cache}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using (var process = Process.Start(info))
            {
                var errors = process.StandardError.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new BuildFailedException(errors);
            }
        }

        public int callbackOrder => 0;
        public void OnPostprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.StandaloneWindows64) return;
            Prepare();
            var target = Path.Combine(Path.GetDirectoryName(report.summary.outputPath), "PracticeService");
            foreach (var file in Directory.EnumerateFiles(Cache, "*", SearchOption.AllDirectories))
            {
                var destination = Path.Combine(target, file.Substring(Cache.Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Copy(file, destination, true);
            }
        }
    }
}
