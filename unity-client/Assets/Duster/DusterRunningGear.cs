using System;
using UnityEngine;

namespace DrivingSimulator.Vehicles
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Rigidbody))]
    public sealed class DusterRunningGear : MonoBehaviour
    {
        [Serializable]
        public struct Wheel
        {
            public WheelCollider collider;
            public Transform mesh;
            public Transform caliper;
            public Renderer contactShade;
        }

        [SerializeField] Wheel[] wheels;
        [SerializeField] Transform steeringWheel;
        [SerializeField] Transform speedNeedle;
        [SerializeField] Transform tachNeedle;
        [SerializeField] Transform driverEye;
        [SerializeField] Transform driverSeat, clutchPedal, brakePedal, gasPedal;
        Vector3 seatRest, eyeRest;
        const string SeatPreference = "Duster.seatCentimetres";
        public int SeatCentimetres { get; private set; }
        public Transform ClutchPedal => clutchPedal;
        public Transform BrakePedal => brakePedal;
        public Transform GasPedal => gasPedal;
        public float BrakePressure { get; private set; }
        [SerializeField, Min(1f)] float steeringRatio = 14f;
        [SerializeField, Range(0f, 45f)] float columnTilt = 13.46f;
        [SerializeField, Min(0f)] float maximumSteer = 32f;
        [SerializeField, Min(0f)] float driveTorque = 740f;
        [SerializeField, Min(0f)] float brakeTorque = 2300f;

        Rigidbody chassis;
        Quaternion[] wheelOffsets, caliperOffsets;
        Quaternion steeringRest, speedRest, tachRest;
        float rpm;

        public Transform DriverEye => driverEye;
        public Transform SteeringWheel => steeringWheel;
        public float WheelTravel => maximumSteer * steeringRatio;
        public Quaternion ColumnTilt => Quaternion.AngleAxis(columnTilt, Vector3.right);
        public float SpeedMps => chassis.linearVelocity.magnitude;
        public void SetEngineRpm(float value) => rpm = Mathf.Clamp(value, 0f, 8000f);

        void Awake()
        {
            chassis = GetComponent<Rigidbody>();
            seatRest = driverSeat.localPosition;
            eyeRest = driverEye.localPosition;
            MoveSeat(PlayerPrefs.GetInt(SeatPreference, 0));
            wheelOffsets = new Quaternion[wheels.Length];
            caliperOffsets = new Quaternion[wheels.Length];
            for (int i = 0; i < wheels.Length; i++)
            {
                Wheel w = wheels[i];
                Quaternion inverse = Quaternion.Inverse(w.collider.transform.rotation);
                wheelOffsets[i] = inverse * w.mesh.rotation;
                if (w.caliper) caliperOffsets[i] = inverse * w.caliper.rotation;
            }
            steeringRest = Quaternion.Inverse(transform.rotation) * steeringWheel.rotation;
            speedRest = Quaternion.Inverse(transform.rotation) * speedNeedle.rotation;
            tachRest = Quaternion.Inverse(transform.rotation) * tachNeedle.rotation;
        }

        public void ApplyDriveInput(float steering, float throttle, float brake, bool reverse, float clutch = 0f)
        {
            BrakePressure = Mathf.Clamp01(brake);
            clutchPedal.localRotation = Quaternion.Euler(-23f * Mathf.Clamp01(clutch), 0f, 0f);
            brakePedal.localRotation = Quaternion.Euler(-14f * BrakePressure, 0f, 0f);
            gasPedal.localRotation = Quaternion.Euler(-19f * Mathf.Clamp01(throttle), 0f, 0f);
            float steer = Mathf.MoveTowards(wheels[0].collider.steerAngle,
                Mathf.Clamp(steering, -1f, 1f) * maximumSteer, Time.fixedDeltaTime * 68f);
            float speed = SpeedMps;
            float engagement = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.12f, .88f, clutch));
            float power = engagement * Mathf.Clamp01(throttle) * Mathf.Clamp01(1f - speed / (reverse ? 5f : 17f));
            float brakeForce = Mathf.Clamp01(brake) * brakeTorque;
            for (int i = 0; i < wheels.Length; i++)
            {
                var wheel = wheels[i].collider;
                wheel.steerAngle = i < 2 ? steer : 0f;
                wheel.motorTorque = i < 2 && brakeForce < 1f ? power * driveTorque * (reverse ? -1f : 1f) : 0f;
                wheel.brakeTorque = brakeForce;
            }
            float targetRpm = 850f + Mathf.Min(3000f, speed * 130f + power * 1450f);
            targetRpm = Mathf.Lerp(850f + 3700f * throttle, targetRpm, engagement);
            rpm = Mathf.MoveTowards(rpm, targetRpm, 4500f * Time.fixedDeltaTime);
        }

        public void AdjustSeat(int centimetres)
        {
            MoveSeat(SeatCentimetres + centimetres);
            PlayerPrefs.SetInt(SeatPreference, SeatCentimetres);
            PlayerPrefs.Save();
        }

        void MoveSeat(int centimetres)
        {
            SeatCentimetres = Mathf.Clamp(centimetres, -10, 10);
            var offset = Vector3.forward * (SeatCentimetres * .01f);
            driverSeat.localPosition = seatRest + offset;
            driverEye.localPosition = eyeRest + offset;
        }

        public void ResetVehicle(Vector3 position, Quaternion rotation)
        {
            chassis.position = position;
            chassis.rotation = rotation;
            transform.SetPositionAndRotation(position, rotation);
            chassis.linearVelocity = Vector3.zero;
            chassis.angularVelocity = Vector3.zero;
            foreach (Wheel w in wheels)
            {
                w.collider.motorTorque = 0f;
                w.collider.brakeTorque = brakeTorque;
                w.collider.steerAngle = 0f;
                w.collider.rotationSpeed = 0f;
            }
            SetEngineRpm(850f);
            chassis.WakeUp();
        }

        void LateUpdate()
        {
            for (int i = 0; i < wheels.Length; i++)
            {
                var w = wheels[i];
                w.collider.GetWorldPose(out var position, out var rotation);
                w.mesh.SetPositionAndRotation(position, rotation * wheelOffsets[i]);
                if (w.caliper)
                {
                    var carrier = w.collider.transform.rotation * Quaternion.Euler(0f, w.collider.steerAngle, 0f);
                    w.caliper.SetPositionAndRotation(position, carrier * caliperOffsets[i]);
                }
                if (w.contactShade)
                {
                    bool grounded = w.collider.GetGroundHit(out WheelHit hit);
                    w.contactShade.enabled = grounded;
                    if (grounded)
                        w.contactShade.transform.SetPositionAndRotation(hit.point + hit.normal * .016f,
                            Quaternion.LookRotation(-hit.normal, hit.forwardDir));
                }
            }
            float steering = (wheels[0].collider.steerAngle + wheels[1].collider.steerAngle) * .5f;
            var axis = Quaternion.AngleAxis(columnTilt, Vector3.right) * Vector3.back;
            steeringWheel.rotation = transform.rotation * Quaternion.AngleAxis(steering * steeringRatio, axis) * steeringRest;
            float kmh = Mathf.Abs(Vector3.Dot(chassis.linearVelocity, transform.forward)) * 3.6f;
            speedNeedle.rotation = DialRotation(kmh / 200f, speedRest);
            tachNeedle.rotation = DialRotation(rpm / 8000f, tachRest);
        }

        Quaternion DialRotation(float fraction, Quaternion rest)
        {
            return transform.rotation * Quaternion.AngleAxis(270f * Mathf.Clamp01(fraction), Vector3.back) * rest;
        }
    }
}
