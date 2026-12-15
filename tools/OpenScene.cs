// Выполняется только в отдельном редакторе для испытаний.
using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
var path = Environment.GetEnvironmentVariable("PRACTICE_STORE");
if (string.IsNullOrWhiteSpace(path) || !Application.isBatchMode || Application.isPlaying)
    throw new InvalidOperationException("Для проверки нужен изолированный редактор.");
var scene = EditorSceneManager.OpenScene("Assets/Practice/StopZone.unity");
var view = EditorWindow.GetWindow(typeof(Editor).Assembly.GetType("UnityEditor.GameView"));
view.position = new Rect(0,26,1600,921);
view.Repaint();
return new { scene=scene.name, path };
