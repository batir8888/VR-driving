using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.UIElements;
using UnityEngine.XR;
using UnityEngine.XR.OpenXR;
using DrivingSimulator.Vehicles;

namespace DrivingSimulator.Practice
{
    public sealed class SeatedDriving : MonoBehaviour
    {
        [SerializeField] XROrigin rigPrefab;
        [SerializeField] InputActionAsset controls;
        [SerializeField] VisualTreeAsset displayLayout;
        [SerializeField] Material screenMaterial;
        readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>(1);
        XROrigin rig;
        Transform seatView;
        CockpitWheel wheel;
        SeatedDriverIK driver;
        GameObject screen;
        UIDocument document;
        RenderTexture pixels;
        PanelSettings panel;
        Material screenInstance;
        InputActionMap map;
        InputAction gas, brake, clutch, direction, reset, help, center, leftTracked, rightTracked;
        InputAction exercises, browse;
        VisualElement menuPage, resultPage;
        Label titleLabel, briefLabel, reasonLabel, resultCourse, footer;
        readonly Label[] options = new Label[3];
        bool stickReady, expanded;
        Label gearLabel, speedLabel, statusLabel;
        Label seatLabel;
        int seatStickDirection;
        int shownSpeed = -1;
        VisualElement drivePage, helpPage, gasBar, brakeBar, clutchBar;
        bool centered, armed, showHelp, resetFired;
        float resetHeld, messageUntil;
        string message;

        public bool Active { get; private set; }
        public float Steering { get; private set; }
        public float Gas { get; private set; }
        public float Brake { get; private set; }
        public float Clutch { get; private set; }

        public bool DisplayRunning()
        {
            SubsystemManager.GetSubsystems(displays);
            foreach (var display in displays) if (display.running) return true;
            return false;
        }

        public void SetActiveMode(bool value, DusterRunningGear car, PanelSettings theme)
        {
            if (Active == value) return;
            Active = value;
            if (value && !rig)
            {
                // The desktop camera sits close to the headrest. Reserve room behind the headset for the driver's head.
                seatView = new GameObject("VR seated eye").transform;
                seatView.SetParent(car.DriverEye, false);
                seatView.localPosition = new Vector3(0f, .015f, .20f);
                rig = Instantiate(rigPrefab, seatView, false);
                wheel = CockpitWheel.Install(car);
                BuildDisplay(car, theme);
                map = controls.FindActionMap("Driving", true);
                gas = map["Throttle"];
                brake = map["Brake"];
                clutch = map["Clutch"];
                direction = map["Direction"];
                reset = map["Restart"];
                help = map["Help"];
                center = map["CenterSeat"];
                leftTracked = map["LeftTracked"];
                rightTracked = map["RightTracked"];
                exercises = map["Exercises"];
                browse = map["Browse"];
                driver = rig.GetComponentInChildren<SeatedDriverIK>(true);
                if (driver) driver.Bind(seatView, car, wheel);
            }
            rig.gameObject.SetActive(value);
            wheel.gameObject.SetActive(value);
            screen.SetActive(value);
            document.enabled = value;
            if (value)
            {
                map.Enable();
                BindDisplay();
            }
            else map.Disable();
            centered = false;
            ResetInputs();
        }

        void BuildDisplay(DusterRunningGear car, PanelSettings theme)
        {
            pixels = new RenderTexture(1520, 912, 24, RenderTextureFormat.ARGB32)
            {
                name = "Console display", useMipMap = true, autoGenerateMips = true,
                filterMode = FilterMode.Trilinear, anisoLevel = 4, mipMapBias = -.4f
            };
            pixels.Create();
            panel = Instantiate(theme);
            panel.targetTexture = pixels;
            panel.scaleMode = PanelScaleMode.ConstantPixelSize;
            panel.scale = 2f;
            var displayObject = new GameObject("Console instruments");
            displayObject.transform.SetParent(car.transform, false);
            document = displayObject.AddComponent<UIDocument>();
            document.panelSettings = panel;
            document.visualTreeAsset = displayLayout;
            screen = GameObject.CreatePrimitive(PrimitiveType.Quad);
            screen.name = "Centre console display";
            var collider = screen.GetComponent<Collider>();
            collider.enabled = false;
            Destroy(collider);
            screen.transform.SetParent(car.transform, false);
            screen.transform.localPosition = new Vector3(.013f, .936f, .603f);
            screen.transform.localRotation = Quaternion.Euler(10.5f, 0f, 0f);
            screen.transform.localScale = new Vector3(.247f, .125f, 1f);
            screenInstance = new Material(screenMaterial) { mainTexture = pixels };
            screen.GetComponent<MeshRenderer>().sharedMaterial = screenInstance;
        }

        void BindDisplay()
        {
            var root = document.rootVisualElement;
            gearLabel = root.Q<Label>("gear");
            speedLabel = root.Q<Label>("speedValue");
            shownSpeed = -1;
            statusLabel = root.Q<Label>("status");
            drivePage = root.Q("drive");
            helpPage = root.Q("help");
            menuPage = root.Q("courses");
            resultPage = root.Q("result");
            titleLabel = root.Q<Label>("title");
            briefLabel = root.Q<Label>("brief");
            reasonLabel = root.Q<Label>("reason");
            resultCourse = root.Q<Label>("resultCourse");
            footer = root.Q<Label>("footer");
            seatLabel = root.Q<Label>("seat");
            for (int i = 0; i < 3; i++) options[i] = root.Q<Label>("course" + i);
            gasBar = root.Q("gas");
            brakeBar = root.Q("brake");
            clutchBar = root.Q("clutch");
            showHelp = false;
        }

        public void ResetInputs()
        {
            Gas = Steering = 0f;
            Clutch = Brake = 1f;
            armed = false;
            messageUntil = 0f;
            if (wheel) wheel.ResetSteering();
        }

        public void Read(DusterRunningGear car, DusterPractice practice, ref bool reverse)
        {
            var hmd = InputSystem.GetDevice<XRHMD>();
            bool headTracked = hmd != null && hmd.isTracked.isPressed;
            if (headTracked && (!centered || center.WasPressedThisFrame()))
            {
                rig.MatchOriginUpCameraForward(seatView.up, seatView.forward);
                rig.MoveCameraToWorldLocation(seatView.position);
                centered = true;
                wheel.ResetSteering();
            }
            if (driver) driver.SetHeadTracking(centered && headTracked);
            bool present = OpenXRUtility.IsSessionFocused && OpenXRUtility.IsUserPresent && headTracked;
            bool menuInput = present && rightTracked.IsPressed();
            bool tracked = menuInput && leftTracked.IsPressed();
            float throttle = gas.ReadValue<float>();
            var session = practice.Session;
            if (session.Result || session.Review.Active) showHelp = false;
            bool toggleHelp = present && leftTracked.IsPressed() && help.WasPressedThisFrame();
            if (showHelp)
            {
                ResetInputs();
                float axis = menuInput ? browse.ReadValue<float>() : 0f;
                int step = axis > .65f ? 1 : axis < -.65f ? -1 : 0;
                if (step != 0 && step != seatStickDirection && car.SpeedMps < .3f)
                    car.AdjustSeat(2 * step);
                if (step != 0 || Mathf.Abs(axis) < .35f) seatStickDirection = step;
                seatLabel.text = $"Правый стик ↕ — посадка   {car.SeatCentimetres:+0;-0;0} см";
                if (toggleHelp || (menuInput && direction.WasPressedThisFrame())) showHelp = false;
                DrawPages(session, menuInput);
                return;
            }
            if (toggleHelp && !session.Result && !session.Review.Active)
            {
                if (session.Menu || car.SpeedMps < .3f)
                {
                    showHelp = true;
                    seatStickDirection = 0;
                    seatLabel.text = $"Правый стик ↕ — посадка   {car.SeatCentimetres:+0;-0;0} см";
                    resetHeld = 0f;
                    resetFired = false;
                    ResetInputs();
                    DrawPages(session, menuInput);
                    return;
                }
                message = "Для справки остановитесь";
                messageUntil = Time.unscaledTime + 2f;
            }
            if (menuInput && exercises.WasPressedThisFrame() && (!session.Menu || session.Review.Active))
            {
                practice.Back();
                stickReady = false;
            }
            if (session.Menu || session.Result)
            {
                float axis = browse.ReadValue<float>();
                if (Mathf.Abs(axis) < .35f) stickReady = true;
                if (menuInput && stickReady && Mathf.Abs(axis) > .65f)
                {
                    session.Move(axis < 0 ? 1 : -1);
                    stickReady = false;
                }
                ResetInputs();
                resetHeld = 0; resetFired = false;
                if (menuInput && direction.WasPressedThisFrame()) practice.Confirm();
                else if (menuInput && reset.WasPressedThisFrame())
                {
                    if (session.Review.Active && session.Review.Listing) practice.Alternate();
                    else if (!session.Review.Active) session.OpenHistory();
                }
                DrawPages(session, menuInput);
                if (session.Driving) DrawInstruments(car, session, tracked, reverse);
                return;
            }
            bool externalWheel = practice.Wheel.Connected;
            if (present && externalWheel && practice.Wheel.Read(out float turn, out float pedal, out float stopping))
            {
                Steering = turn;
                Gas = pedal;
                Brake = stopping;
                Clutch = 0f;
                armed = true;
                if (practice.Wheel.DirectionPressed && car.SpeedMps < .3f) reverse = !reverse;
                if (menuInput && reset.WasPressedThisFrame()) session.Submit();
            }
            else if (!tracked)
            {
                ResetInputs();
                resetHeld = 0f;
                resetFired = false;
            }
            else
            {
                if (throttle < .05f) armed = true;
                Gas = armed ? throttle : 0f;
                Brake = armed ? brake.ReadValue<float>() : 1f;
                Clutch = clutch.ReadValue<float>();
                Steering = wheel.ReadSteering();
                if (direction.WasPressedThisFrame())
                {
                    if (car.SpeedMps < .3f && Clutch >= .85f) reverse = !reverse;
                    else
                    {
                        message = car.SpeedMps >= .3f ? "Сначала остановитесь" : "Выжмите сцепление";
                        messageUntil = Time.unscaledTime + 2f;
                    }
                }
                if (reset.IsPressed())
                {
                    resetHeld += Time.unscaledDeltaTime;
                    if (!resetFired && resetHeld >= 1f)
                    {
                        practice.Restart();
                        resetFired = true;
                    }
                }
                else
                {
                    if (resetHeld > 0 && !resetFired) session.Submit();
                    resetHeld = 0f; resetFired = false;
                }
            }
            DrawPages(session, menuInput);
            DrawInstruments(car, session, tracked || (present && externalWheel), reverse);
        }

        void DrawInstruments(DusterRunningGear car, PracticeSession session, bool tracked, bool reverse)
        {
            int kmh = Mathf.RoundToInt(car.SpeedMps * 3.6f);
            if (kmh != shownSpeed)
            {
                speedLabel.text = kmh.ToString();
                shownSpeed = kmh;
            }
            gearLabel.text = reverse ? "R" : "D";
            statusLabel.text = !tracked ? "Нужны шлем и оба контроллера" :
                !armed ? "Отпустите газ" : messageUntil > Time.unscaledTime ? message :
                resetHeld > 0f && !resetFired ? "Удерживайте для повтора…" :
                session.Status;
            gasBar.style.width = Length.Percent(Gas * 100f);
            brakeBar.style.width = Length.Percent(Brake * 100f);
            clutchBar.style.width = Length.Percent(Clutch * 100f);
        }

        void DrawPages(PracticeSession session, bool menuInput)
        {
            bool overlay = session.Menu || session.Result || showHelp;
            if (overlay != expanded)
            {
                expanded = overlay;
                var t = screen.transform;
                t.SetParent(overlay ? seatView : seatView.parent.parent, false);
                t.localPosition = overlay ? new Vector3(.03f, .095f, .56f) : new Vector3(.013f, .936f, .603f);
                t.localRotation = Quaternion.Euler(overlay ? -5f : 10.5f, 0, 0);
                t.localScale = overlay ? new Vector3(.54f, .324f, 1) : new Vector3(.247f, .125f, 1);
            }
            if (session.Review.Active)
            {
                var history = session.Review;
                titleLabel.text = history.Title;
                menuPage.style.display = history.HasRows ? DisplayStyle.Flex : DisplayStyle.None;
                resultPage.style.display = history.HasRows ? DisplayStyle.None : DisplayStyle.Flex;
                drivePage.style.display = helpPage.style.display = DisplayStyle.None;
                if (history.HasRows)
                {
                    for (int i = 0; i < options.Length; i++)
                    {
                        options[i].text = i < history.RowCount ? history.Row(i) : "";
                        options[i].EnableInClassList("selected", i == history.SelectedRow);
                    }
                    briefLabel.text = history.Caption + "\n" + history.Text;
                }
                else
                {
                    resultCourse.text = history.Course + (string.IsNullOrEmpty(history.Caption) ? "" : "\n" + history.Caption);
                    reasonLabel.text = history.Text;
                }
                footer.text = history.HasRows ? (history.Pinned ? "A — сравнить · B — отмена" : "A — открыть · B — выбрать пару") +
                    " · Нажатие стика — назад" : "Стик ↕ — листать · A — назад";
                return;
            }
            menuPage.style.display = session.Menu && !showHelp ? DisplayStyle.Flex : DisplayStyle.None;
            resultPage.style.display = session.Result && !showHelp ? DisplayStyle.Flex : DisplayStyle.None;
            drivePage.style.display = !overlay ? DisplayStyle.Flex : DisplayStyle.None;
            helpPage.style.display = showHelp ? DisplayStyle.Flex : DisplayStyle.None;
            titleLabel.text = showHelp ? "Управление" : session.Menu ? "Выбор упражнения" : session.Result ? session.ResultTitle :
                session.Current == 1 ? "Перекрёсток" : session.Current == 2 ? "Парковка" : "Остановка в зоне";
            if (session.Menu)
            {
                for (int i = 0; i < 3; i++)
                {
                    options[i].text = session.Title(i);
                    options[i].EnableInClassList("selected", i == session.Selected);
                }
                briefLabel.text = session.Brief + "\n" + session.Versions;
            }
            if (session.Result)
            {
                resultCourse.text = session.Title(session.Current) + "\n" + session.ResultInfo;
                reasonLabel.text = session.ResultDetail;
            }
            footer.text = showHelp ? "Нижняя слева или A справа — назад" :
                overlay && !menuInput ? "Клавиши ↑ ↓ · Enter — выбор · H — история" :
                session.Menu ? "Стик ↕ · A — начать · B — история · X — справка" :
                session.Result ? (session.DetailCount > 1 ? "Стик ↕ — ошибки · " : "") + "A — повтор · B — история · Стик — меню" :
                "Нижняя слева — справка на остановке";
        }

        void OnDestroy()
        {
            map?.Disable();
            if (seatView) Destroy(seatView.gameObject);
            if (wheel) Destroy(wheel.gameObject);
            if (screen) Destroy(screen);
            if (document) Destroy(document.gameObject);
            if (screenInstance) Destroy(screenInstance);
            if (panel) Destroy(panel);
            if (pixels) { pixels.Release(); Destroy(pixels); }
        }
    }
}
