using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Haptics;
using DrivingSimulator.Vehicles;

namespace DrivingSimulator.Practice
{
    // Measure hand motion in the column's frame so chassis motion never contributes to steering.
    public sealed class CockpitWheel : MonoBehaviour
    {
        sealed class Grip
        {
            public Transform hand;
            public Vector3 wheelContact;
            public float previousAngle;
            public bool sampled;
        }

        readonly List<Grip> grips = new List<Grip>(2);
        float angle, travel;
        Transform rotatingWheel;

        public static CockpitWheel Install(DusterRunningGear car)
        {
            var rim = new GameObject("Steering rim");
            rim.SetActive(false);
            rim.transform.SetParent(car.transform, false);
            rim.transform.position = car.SteeringWheel.position;
            rim.transform.localRotation = car.ColumnTilt;
            var interactable = rim.AddComponent<XRSimpleInteractable>();
            for (int i = 0; i < 16; i++)
            {
                float phase = i * Mathf.PI / 8f;
                var collider = rim.AddComponent<SphereCollider>();
                collider.center = new Vector3(Mathf.Sin(phase), Mathf.Cos(phase), 0f) * .166f;
                collider.radius = .04f;
                collider.isTrigger = true;
                interactable.colliders.Add(collider);
            }
            var wheel = rim.AddComponent<CockpitWheel>();
            wheel.travel = car.WheelTravel;
            wheel.rotatingWheel = car.SteeringWheel;
            interactable.selectMode = InteractableSelectMode.Multiple;
            interactable.selectEntered.AddListener(wheel.BeginGrip);
            interactable.selectExited.AddListener(wheel.EndGrip);
            rim.SetActive(true);
            return wheel;
        }

        void BeginGrip(SelectEnterEventArgs args)
        {
            var grip = new Grip { hand = args.interactorObject.transform };
            Vector3 touch = grip.hand.position;
            if (args.interactorObject is NearFarInteractor ray &&
                ray.TryGetCurveEndPoint(out Vector3 hit) == EndPointType.ValidCastHit &&
                (hit - NearestRimPoint(hit)).sqrMagnitude < .05f * .05f &&
                (touch - NearestRimPoint(touch)).sqrMagnitude > .065f * .065f)
                touch = hit;
            grip.wheelContact = rotatingWheel.InverseTransformPoint(NearestRimPoint(touch));
            Sample(grip, out _);
            grips.Add(grip);
            var haptics = grip.hand.GetComponentInParent<HapticImpulsePlayer>();
            if (haptics) haptics.SendHapticImpulse(.22f, .045f);
        }

        void EndGrip(SelectExitEventArgs args)
        {
            var hand = args.interactorObject.transform;
            grips.RemoveAll(grip => grip.hand == hand);
        }

        bool Sample(Grip grip, out float delta)
        {
            Vector3 local = transform.InverseTransformPoint(grip.hand.position);
            float current = Mathf.Atan2(local.x, local.y) * Mathf.Rad2Deg;
            bool valid = local.x * local.x + local.y * local.y > .004f;
            delta = valid && grip.sampled ? Mathf.DeltaAngle(grip.previousAngle, current) : 0f;
            grip.sampled = valid;
            grip.previousAngle = current;
            return valid;
        }

        public bool IsHeldBy(Transform controller)
            => TryGetContact(controller, out _);

        public bool TryGetContact(Transform controller, out Vector3 contact)
        {
            foreach (var grip in grips)
                if (grip.hand && (grip.hand == controller || grip.hand.IsChildOf(controller)))
                {
                    contact = rotatingWheel.TransformPoint(grip.wheelContact);
                    return true;
                }
            contact = default;
            return false;
        }

        public Vector3 NearestRimPoint(Vector3 hand)
        {
            Vector3 local = transform.InverseTransformPoint(hand);
            local.z = 0f;
            if (local.sqrMagnitude < .000001f) local = Vector3.up;
            // Centre of the leather section is 6 mm behind the steering-column pivot.
            return transform.TransformPoint(local.normalized * .166f + Vector3.forward * .006f);
        }

        public float ReadSteering()
        {
            float sum = 0f;
            int count = 0;
            foreach (var grip in grips)
            {
                if (!Sample(grip, out float delta)) continue;
                sum += delta;
                count++;
            }
            if (count > 0) angle = Mathf.Clamp(angle + sum / count, -travel, travel);
            else if (grips.Count == 0) angle = Mathf.MoveTowards(angle, 0f, Time.deltaTime * 240f);
            return angle / travel;
        }

        public void ResetSteering()
        {
            angle = 0f;
            foreach (var grip in grips) grip.sampled = false;
        }
    }
}
