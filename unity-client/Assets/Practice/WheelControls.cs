using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace DrivingSimulator.Practice
{
    /// <summary>Привязка осей по изменению относительно нейтрали. Допускает обратный ход оси педали.</summary>
    public sealed class WheelControls
    {
        const string Key = "Practice.Wheel.v1";
        [Serializable]
        sealed class Profile
        {
            public string[] paths = new string[4];
            public float[] idle = new float[3];
            public float[] range = new float[3];
        }

        static readonly string[] Tasks = {
            "Поставьте руль прямо и отпустите обе педали.",
            "Поверните руль до упора вправо и удерживайте.",
            "Верните руль прямо. Нажмите только газ до упора.",
            "Отпустите газ. Нажмите только тормоз до упора.",
            "Отпустите педали. Удерживайте кнопку смены D/R."
        };
        readonly Dictionary<AxisControl,float> neutral = new Dictionary<AxisControl,float>();
        readonly AxisControl[] bound = new AxisControl[4];
        readonly bool save;
        Profile profile, setup;
        int step;
        bool armed;
        public bool Configuring => setup != null;
        public bool Connected => profile != null && bound[0] != null && bound[1] != null && bound[2] != null && bound[3] != null;
        public string Name => Connected ? bound[0].device.displayName : profile == null ? "Клавиатура" : "Руль отключён";
        public string Prompt => $"Шаг {step + 1} из 5\n{Tasks[step]}\n{Feedback}";
        public string Feedback { get; private set; }
        public bool DirectionPressed => Connected && ((ButtonControl)bound[3]).wasPressedThisFrame;

        public WheelControls(bool save = true)
        {
            this.save = save;
            if (save && PlayerPrefs.HasKey(Key)) profile = JsonUtility.FromJson<Profile>(PlayerPrefs.GetString(Key));
            Reconnect();
            InputSystem.onDeviceChange += Changed;
        }

        static IEnumerable<AxisControl> Controls() => InputSystem.devices
            .Where(d => d.enabled && (d is Joystick || d is Gamepad || d.description.interfaceName == "HID" && !(d is Mouse) && !(d is Keyboard)))
            .SelectMany(d => d.allControls).OfType<AxisControl>()
            .Where(c => !c.noisy && !c.synthetic && !(c.parent is DpadControl));

        public void Dispose() => InputSystem.onDeviceChange -= Changed;
        void Changed(InputDevice device, InputDeviceChange change)
        {
            if (change == InputDeviceChange.Added || change == InputDeviceChange.Removed ||
                change == InputDeviceChange.Disconnected || change == InputDeviceChange.Reconnected ||
                change == InputDeviceChange.Enabled || change == InputDeviceChange.Disabled) Reconnect();
        }

        void Reconnect()
        {
            armed = false;
            Array.Clear(bound,0,bound.Length);
            if (profile == null) return;
            foreach (var c in Controls())
                for (int i = 0; i < bound.Length; i++)
                    if (profile.paths[i] == c.path && (i < 3 || c is ButtonControl)) bound[i] = c;
        }

        public void Start()
        {
            step = 0;
            setup = new Profile();
            Feedback = Controls().Any() ? "Для записи положения нажмите Enter." : "Подключите руль и педали.";
        }

        public void Cancel() { setup = null; neutral.Clear(); }
        public void Clear()
        {
            Cancel();
            profile = null;
            if (save) { PlayerPrefs.DeleteKey(Key); PlayerPrefs.Save(); }
            Reconnect();
        }

        public void Capture()
        {
            if (!Configuring) return;
            if (step == 0)
            {
                neutral.Clear();
                foreach (var c in Controls()) neutral[c] = c.ReadValue();
                if (neutral.Count == 0) { Feedback = "Устройство ввода не обнаружено."; return; }
            }
            else
            {
                var slot = step - 1;
                AxisControl best = null;
                float change = 0;
                foreach (var pair in neutral)
                {
                    var c = pair.Key;
                    if (!c.device.added || !c.device.enabled) continue;
                    bool digital = c is ButtonControl && c.stateBlock.sizeInBits == 1;
                    if (slot == 3 && !(c is ButtonControl) || slot != 3 && digital) continue;
                    float delta = c.ReadValue() - pair.Value;
                    if (Mathf.Abs(delta) < .24f || Mathf.Abs(delta) <= Mathf.Abs(change)) continue;
                    if (slot > 0 && c.path == setup.paths[0]) continue;
                    bool sharedPedals = slot == 2 && c.path == setup.paths[1] && delta * setup.range[1] < 0;
                    if (!sharedPedals && Array.IndexOf(setup.paths,c.path) >= 0) continue;
                    if (slot == 3 && delta <= 0) continue;
                    best = c;
                    change = delta;
                }
                if (best == null) { Feedback = "Нет нового сигнала. Повторите этот шаг."; return; }
                setup.paths[slot] = best.path;
                if (slot < 3) { setup.idle[slot] = neutral[best]; setup.range[slot] = change; }
                else
                {
                    profile = setup;
                    if (save) { PlayerPrefs.SetString(Key,JsonUtility.ToJson(profile)); PlayerPrefs.Save(); }
                    Cancel();
                    Reconnect();
                    return;
                }
            }
            Feedback = "Для записи положения нажмите Enter.";
            ++step;
        }

        float Value(int i)
        {
            float v = (bound[i].ReadValue() - profile.idle[i]) / profile.range[i];
            return Mathf.Abs(v) < .025f ? 0f : Mathf.Clamp(v,i == 0 ? -1f : 0f,1f);
        }

        public void Reset() => armed = false;

        public bool Read(out float turn, out float gas, out float brake)
        {
            turn = gas = brake = 0;
            if (!Connected || Configuring) return false;
            if (Value(1) < .05f) armed = true;
            turn = Value(0);
            gas = armed ? Value(1) : 0;
            brake = armed ? Value(2) : 1;
            return true;
        }
    }
}
