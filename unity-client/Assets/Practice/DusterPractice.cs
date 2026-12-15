using UnityEngine;
using UnityEngine.UIElements;
using DrivingSimulator.Vehicles;

namespace DrivingSimulator.Practice
{
    [DefaultExecutionOrder(100)]
    public sealed class DusterPractice : MonoBehaviour
    {
        [SerializeField] DusterRunningGear car;
        [SerializeField] Camera drivingCamera;
        [SerializeField] UIDocument instruments;
        [SerializeField] SeatedDriving vr;
        public PracticeSession Session { get; private set; }
        TrainingPanel panel;
        public WheelControls Wheel { get; private set; }
        public bool Reverse => reverse;
        DusterMirrors mirrors;
        bool outside, reverse;
        float throttle, steer, brake, yaw, pitch;
        float clutch;
        float orbitDistance = 5.9f;


        void Start()
        {
            Session = GetComponent<PracticeSession>();
            Session.Initialize(car);
            Wheel = new WheelControls(string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("PRACTICE_STORE")));
            panel = new TrainingPanel(instruments.rootVisualElement, this, Wheel);
            mirrors = car.GetComponent<DusterMirrors>();
            mirrors.enabled = true;
            panel.Draw(car,reverse);
        }

        public void Restart()
        {
            StartExercise(Session.Current);
        }

        public void StartExercise(int index)
        {
            throttle = steer = 0f;
            brake = 1f;
            clutch = 0f;
            Wheel.Reset();
            if (vr) vr.ResetInputs();
            reverse = false;
            yaw = pitch = 0f;
            Session.Begin(index);
            panel.Draw(car,reverse);
        }

        public void SwitchCamera()
        {
            if (vr && vr.Active) return;
            outside = !outside;
            mirrors.enabled = !outside;
            yaw = pitch = 0f;
            PositionCamera();
        }

        public void Confirm()
        {
            if (Wheel.Configuring) Wheel.Capture();
            else if (Session.Review.Active)
            {
                if (Session.Review.HasRows) Session.Review.Select(false);
                else Session.Review.Back();
            }
            else if (Session.Driving) Session.Submit();
            else StartExercise(Session.Menu ? Session.Selected : Session.Current);
        }

        public void Alternate()
        {
            if (Wheel.Configuring) Wheel.Cancel();
            else if (Session.Review.Active)
            {
                if (!Session.Review.HasRows) Session.Move(1);
                else if (Session.Review.Pinned) Session.Review.Back();
                else Session.Review.Select(true);
            }
            else if (!Session.Driving) Session.OpenHistory();
        }

        public void Back()
        {
            if (Wheel.Configuring) Wheel.Cancel();
            else if (Session.Review.Active) Session.Review.Back();
            else Session.OpenMenu();
        }

        void ReadMenu()
        {
            if (Input.GetKeyDown(KeyCode.Tab) || Input.GetKeyDown(KeyCode.Escape)) { Back(); return; }
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) { Confirm(); return; }
            if (Wheel.Configuring)
            {
                if (Input.GetKeyDown(KeyCode.Delete)) Wheel.Clear();
                return;
            }
            if (Input.GetKeyDown(KeyCode.DownArrow)) Session.Move(1);
            if (Input.GetKeyDown(KeyCode.UpArrow)) Session.Move(-1);
            if (Session.Review.Active)
            {
                if (Input.GetKeyDown(KeyCode.H)) Session.Review.Close();
                else if (Input.GetKeyDown(KeyCode.Space)) Alternate();
                return;
            }
            if (Input.GetKeyDown(KeyCode.H)) { Session.OpenHistory(); return; }
            if (Input.GetKeyDown(KeyCode.V)) { Session.ComparePrevious(); return; }
            if (Input.GetKeyDown(KeyCode.F2) && Session.Menu && (!vr || !vr.Active)) { Wheel.Start(); return; }
            for (int i = 0; i < 3; i++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i))
                {
                    if (Session.Result) Session.OpenMenu();
                    Session.Move(i - Session.Selected);
                    return;
                }
            if (Input.GetKeyDown(KeyCode.R) && Session.Result) Restart();
        }

        void Update()
        {
            Session.Poll();
            if (vr)
            {
                bool immersive = vr.DisplayRunning();
                if (immersive != vr.Active)
                {
                    if (Wheel.Configuring) Wheel.Cancel();
                    outside = false;
                    mirrors.enabled = true;
                    drivingCamera.gameObject.SetActive(!immersive);
                    instruments.rootVisualElement.style.display = immersive ? DisplayStyle.None : DisplayStyle.Flex;
                    vr.SetActiveMode(immersive, car, instruments.panelSettings);
                }
                if (vr.Active)
                {
                    if (!Session.Driving) ReadMenu();
                    else if (Input.GetKeyDown(KeyCode.Tab)) Back();
                    else if (Input.GetKeyDown(KeyCode.Return)) Session.Submit();
                    else if (Input.GetKeyDown(KeyCode.R)) Restart();
                    vr.Read(car, this, ref reverse);
                    steer = vr.Steering;
                    throttle = vr.Gas;
                    brake = vr.Brake;
                    clutch = vr.Clutch;
                    return;
                }
            }
            clutch = 0f;
            if (car.SpeedMps < .3f)
            {
                if (Input.GetKeyDown(KeyCode.PageUp)) car.AdjustSeat(2);
                if (Input.GetKeyDown(KeyCode.PageDown)) car.AdjustSeat(-2);
            }
            if (!Session.Driving)
            {
                ReadMenu();
                panel.Draw(car,reverse);
                return;
            }
            if (Input.GetKeyDown(KeyCode.Tab) || Input.GetKeyDown(KeyCode.Escape)) { Back(); panel.Draw(car,reverse); return; }
            if (Input.GetKeyDown(KeyCode.Return)) Session.Submit();
            if (Input.GetKeyDown(KeyCode.R)) Restart();
            if (Input.GetKeyDown(KeyCode.C)) SwitchCamera();
            if (outside) orbitDistance = Mathf.Clamp(orbitDistance - Input.mouseScrollDelta.y * .45f, 3.4f, 10f);
            if (Input.GetKeyDown(KeyCode.Q) && car.SpeedMps < .3f) reverse = !reverse;
            steer = (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow) ? 1f : 0f) -
                    (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f);
            throttle = Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow) ? 1f : 0f;
            brake = Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow) ? 1f : 0f;
            if (Wheel.Read(out float wheelTurn, out float gas, out float footBrake))
            {
                if (Wheel.DirectionPressed && car.SpeedMps < .3f) reverse = !reverse;
                if (Mathf.Abs(steer) < .01f) steer = wheelTurn;
                throttle = Mathf.Max(throttle,gas);
                brake = Mathf.Max(brake,footBrake);
            }
            if (Input.GetMouseButton(1))
            {
                yaw += Input.GetAxisRaw("Mouse X") * 2.4f;
                if (!outside) yaw = Mathf.Clamp(yaw, -110f, 110f);
                pitch = Mathf.Clamp(pitch - Input.GetAxisRaw("Mouse Y") * 2f, -27f, 27f);
            }
            panel.Draw(car,reverse);
        }

        void FixedUpdate()
        {
            if (!Session || !Session.Driving) { car.ApplyDriveInput(0f, 0f, 1f, false, 1f); return; }
            Session.Step(Time.fixedDeltaTime, reverse);
            if (Session.Driving) car.ApplyDriveInput(steer, throttle, brake, reverse, clutch);
            else car.ApplyDriveInput(0f, 0f, 1f, false, 1f);
        }
        void LateUpdate()
        {
            if (!vr || !vr.Active) PositionCamera();
        }

        void PositionCamera()
        {
            Transform body = car.transform, eye = car.DriverEye;
            if (outside)
            {
                Vector3 focus = body.position + Vector3.up * .82f;
                var orbit = Quaternion.Euler(Mathf.Clamp(14f + pitch, 4f, 44f), body.eulerAngles.y + 28f + yaw, 0f);
                var position = focus + orbit * new Vector3(0f, 0f, -orbitDistance);
                drivingCamera.transform.SetPositionAndRotation(position, Quaternion.LookRotation(focus - position));
                drivingCamera.fieldOfView = 41f;
            }
            else
            {
                drivingCamera.transform.SetPositionAndRotation(eye.position, eye.rotation * Quaternion.Euler(6.8f + pitch, yaw, 0f));
                drivingCamera.fieldOfView = 69f;
            }
        }

        void OnDestroy() => Wheel?.Dispose();
    }
}
