using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem.XR;
using DrivingSimulator.Vehicles;

namespace DrivingSimulator.Practice
{
    // Runs after the tracked pose drivers, and before the cockpit mirrors capture the driver.
    [DefaultExecutionOrder(140)]
    public sealed class SeatedDriverIK : MonoBehaviour
    {
        [SerializeField] Transform model, headset, leftGrip, rightGrip;
        [SerializeField] Vector3 eyesInModel = new Vector3(0f, .918f, .039f);
        [SerializeField, Min(.5f)] float bodyScale = 1.78f;
        [SerializeField, Range(.75f, 1f)] float seatedLegScale = .86f;

        Transform seat, chassis, head, neck, chest, spine;
        CockpitWheel wheel;
        DusterRunningGear car;
        float brakeFoot;
        readonly Dictionary<string, Transform> byName = new Dictionary<string, Transform>();
        struct Rest
        {
            public Transform bone;
            public Vector3 position;
            public Quaternion rotation;
        }
        Rest[] rest;
        Limb[] arms, legs;
        Transform[] shoulders;
        readonly Transform[] hairRoots = new Transform[3], hairEnds = new Transform[3];
        Quaternion hairHeading;
        double hairSampleTime = -1;
        Quaternion[] handFrame, footFrame;
        Finger[][] fingers;
        Quaternion headFrame, neckFrame;
        Vector3 sightOffset;
        bool headTracked;
        float lastYaw;
        double yawSampleTime;

        // Metres from the rim centreline, in the right-hand grip frame (outward, tangent, column).
        // Mirror this contact frame for the left hand. The free hand still follows controller roll.
        static readonly Vector3 gripWrist = new Vector3(0.0387f, -0.006f, -0.0774f);
        static readonly Vector3 gripForward = new Vector3(-0.0349f, 0.1041f, 0.994f);
        static readonly Vector3 gripPalm = new Vector3(-0.9978f, 0.0534f, -0.0406f);

        // Rest-space rotation vectors in degrees, ordered MCP/PIP/DIP, then thumb CMC/MCP/IP.
        // Each row was fitted to the actual skinned finger pads and the Duster rim cross-section.
        static readonly Vector3[] rimFingerRotations =
        {
            new Vector3(26.7227f, -32.0734f, -4.1958f), new Vector3(0f, -48.2797f, 7.0914f), new Vector3(0f, -32.8076f, 2.9535f), // Index
            new Vector3(-1.8147f, -32.8634f, -0.5779f), new Vector3(0f, -43.9063f, -5.4293f), new Vector3(0f, -29.248f, -4.5456f), // Middle
            new Vector3(-17.8289f, -31.8578f, 1.5936f), new Vector3(0f, -40.9069f, -9.7695f), new Vector3(0f, -28.0343f, -6.3154f), // Ring
            new Vector3(-25.7244f, -32.6788f, 2.0388f), new Vector3(0f, -35.2022f, -13.5335f), new Vector3(0f, -23.3017f, -10.4533f), // Little
            new Vector3(-6.0017f, -40.9907f, -37.7867f), new Vector3(34.0156f, -4.7225f, 24.58f), new Vector3(11.061f, 11.0809f, -0.8652f), // Thumb
        };

        struct Finger
        {
            public Transform joint;
            public Quaternion relaxedRotation;
            public Quaternion rimRotation;
        }

        sealed class Limb
        {
            public Transform root, mid, end, upperSupport, lowerSupport;
            public Quaternion rootRest, midRest, upperSupportRest, lowerSupportRest;

            public void Place(Vector3 target, Vector3 pole, Quaternion orientation)
            {
                Vector3 start = root.position;
                float upper = Vector3.Distance(start, mid.position);
                float lower = Vector3.Distance(mid.position, end.position);
                Vector3 reach = target - start;
                Vector3 axis = reach.sqrMagnitude > .000001f ? reach.normalized : (end.position - start).normalized;
                float distance = Mathf.Clamp(reach.magnitude, Mathf.Abs(upper - lower) + .0001f, upper + lower - .0001f);
                Vector3 bend = Vector3.ProjectOnPlane(pole, axis);
                if (bend.sqrMagnitude < .00001f) bend = Vector3.ProjectOnPlane(mid.position - start, axis);
                if (bend.sqrMagnitude < .00001f) bend = Vector3.Cross(axis, Mathf.Abs(axis.y) < .8f ? Vector3.up : Vector3.right);
                float along = (upper * upper - lower * lower + distance * distance) / (2f * distance);
                Vector3 elbow = start + along * axis + bend.normalized * Mathf.Sqrt(Mathf.Max(0f, upper * upper - along * along));
                root.rotation = Quaternion.FromToRotation(mid.position - start, elbow - start) * root.rotation;
                mid.rotation = Quaternion.FromToRotation(end.position - mid.position, start + distance * axis - mid.position) * mid.rotation;
                end.rotation = orientation;
                upperSupport.localRotation = Quaternion.Slerp(Quaternion.identity, root.localRotation * Quaternion.Inverse(rootRest), .5f) * upperSupportRest;
                lowerSupport.localRotation = Quaternion.Slerp(Quaternion.identity, mid.localRotation * Quaternion.Inverse(midRest), .5f) * lowerSupportRest;
            }
        }

        Limb Chain(string side, string a, string b, string end, string supportA, string supportB)
        {
            var chain = new Limb
            {
                root = byName[a + side],
                mid = byName[b + side],
                end = byName[end + side],
                upperSupport = byName[supportA + side],
                lowerSupport = byName[supportB + side]
            };
            chain.rootRest = chain.root.localRotation;
            chain.midRest = chain.mid.localRotation;
            chain.upperSupportRest = chain.upperSupport.localRotation;
            chain.lowerSupportRest = chain.lowerSupport.localRotation;
            return chain;
        }

        public void Bind(Transform seatedEye, DusterRunningGear vehicle, CockpitWheel steering)
        {
            seat = seatedEye;
            chassis = vehicle.transform;
            wheel = steering;
            car = vehicle;
            model.localScale = Vector3.one * bodyScale;
            var bones = model.GetComponentsInChildren<Transform>(true);
            var reference = new List<Rest>();
            foreach (var t in bones)
            {
                byName[t.name] = t;
                if (t != model) reference.Add(new Rest { bone = t, position = t.localPosition, rotation = t.localRotation });
            }
            rest = reference.ToArray();
            head = byName["Head"];
            neck = byName["Neck"];
            chest = byName["Chest"];
            spine = byName["Spine"];
            headFrame = Quaternion.Inverse(model.rotation) * head.rotation;
            neckFrame = Quaternion.Inverse(model.rotation) * neck.rotation;
            string[] locks = { ".L", ".R", ".Back" };
            for (int i = 0; i < locks.Length; i++)
            {
                hairRoots[i] = byName["Hair1" + locks[i]];
                hairEnds[i] = byName["Hair2" + locks[i]];
            }
            sightOffset = Quaternion.Inverse(head.rotation) * (model.TransformPoint(eyesInModel) - head.position);
            arms = new Limb[2]; legs = new Limb[2]; shoulders = new Transform[2];
            handFrame = new Quaternion[2]; footFrame = new Quaternion[2]; fingers = new Finger[2][];
            for (int i = 0; i < 2; i++)
            {
                string side = i == 0 ? ".L" : ".R";
                float sign = i == 0 ? -1f : 1f;
                shoulders[i] = byName["Clavicle" + side];
                arms[i] = Chain(side, "UpperArm", "Forearm", "Hand", "Bend_Shoulder", "Bend_Elbow");
                legs[i] = Chain(side, "Thigh", "Shin", "Foot", "Bend_Hip", "Bend_Knee");
                var hand = arms[i].end;
                Vector3 forward = (byName["Middle1" + side].position - hand.position).normalized;
                Vector3 palm = Vector3.Cross(byName["Index1" + side].position - byName["Little1" + side].position, forward).normalized;
                if (Vector3.Dot(palm, model.right * -sign) < 0) palm = -palm;
                handFrame[i] = Quaternion.Inverse(Quaternion.LookRotation(forward, palm)) * hand.rotation;
                // Calibrate the long-legged character to the fixed seat-to-pedal distance.
                legs[i].root.localScale *= seatedLegScale;
                legs[i].upperSupport.localScale *= Mathf.Lerp(1f, seatedLegScale, .5f);
                footFrame[i] = Quaternion.Inverse(model.rotation) * legs[i].end.rotation;
                var digits = new List<Finger>();
                var neutralGrip = Quaternion.LookRotation(forward, palm) *
                    Quaternion.Inverse(Quaternion.LookRotation(Vector3.forward, -sign * Vector3.right));
                foreach (string digit in new[] { "Index", "Middle", "Ring", "Little", "Thumb" })
                {
                    for (int j = 1; j <= 3; j++)
                    {
                        var bone = byName[digit + j + side];
                        Vector3 along = j == 3 ? bone.position - byName[digit + 2 + side].position : byName[digit + (j + 1) + side].position - bone.position;
                        Vector3 toward = digit == "Thumb" ? (byName["Middle1" + side].position - bone.position).normalized : palm;
                        Vector3 fitted = rimFingerRotations[digits.Count];
                        // A mirrored rotation axis is an axial vector.
                        fitted.y *= sign;
                        fitted.z *= sign;
                        Vector3 axis = bone.InverseTransformDirection(neutralGrip * fitted.normalized);
                        float relaxedBend = .18f * (digit == "Thumb" ? (j == 1 ? 18f : 24f) : (j == 2 ? 68f : 48f));
                        Vector3 relaxedAxis = bone.InverseTransformDirection(Vector3.Cross(along, toward).normalized);
                        digits.Add(new Finger
                        {
                            joint = bone,
                            rimRotation = Quaternion.AngleAxis(fitted.magnitude, axis),
                            relaxedRotation = Quaternion.AngleAxis(relaxedBend, relaxedAxis)
                        });
                    }
                }
                fingers[i] = digits.ToArray();
            }
        }

        public void SetHeadTracking(bool valid) => headTracked = valid;
        void OnEnable() => Application.onBeforeRender += BeforeRender;
        void OnDisable()
        {
            Application.onBeforeRender -= BeforeRender;
            headTracked = false;
            hairSampleTime = -1;
        }
        [BeforeRenderOrder(200)] void BeforeRender() => UpdatePose();
        void LateUpdate()
        {
            if (car)
                brakeFoot = Mathf.MoveTowards(brakeFoot, car.BrakePressure > .01f ? 1f : 0f, Time.deltaTime * 7f);
            UpdatePose();
        }

        void UpdatePose()
        {
            if (!seat) return;
            bool left = headTracked && XRController.leftHand?.isTracked.isPressed == true;
            bool right = headTracked && XRController.rightHand?.isTracked.isPressed == true;
            SolvePose(headTracked ? new Pose(headset.position, headset.rotation) : new Pose(seat.position, seat.rotation),
                new Pose(leftGrip.position, leftGrip.rotation), left, new Pose(rightGrip.position, rightGrip.rotation), right);
        }

        // World-space tracking poses. The seat stays attached to the chassis during turns and resets.
        public void SolvePose(Pose view, Pose left, bool trackLeft, Pose right, bool trackRight)
        {
            if (!seat) return;
            foreach (var p in rest) p.bone.SetLocalPositionAndRotation(p.position, p.rotation);
            Vector3 lean = Vector3.ClampMagnitude(seat.InverseTransformPoint(view.position), .28f);
            lean.y = Mathf.Clamp(lean.y, -.12f, .065f);
            Vector3 lc = default, rc = default;
            bool holdingLeft = trackLeft && wheel.TryGetContact(leftGrip, out lc);
            bool holdingRight = trackRight && wheel.TryGetContact(rightGrip, out rc);
            if (holdingLeft || holdingRight) lean.z = Mathf.Max(-.04f, lean.z);
            float reach = 0f;
            if (trackLeft) reach = Mathf.Max(reach, seat.InverseTransformPoint(holdingLeft ? lc : left.position).z);
            if (trackRight) reach = Mathf.Max(reach, seat.InverseTransformPoint(holdingRight ? rc : right.position).z);
            float assist = Mathf.SmoothStep(0f, .055f, Mathf.InverseLerp(.24f, .58f, reach));
            model.rotation = seat.rotation;
            // Keep the lap under the eyes when looking down. A head turn alone must not turn the torso.
            model.position = seat.TransformPoint(lean * .32f + new Vector3(0f, -.033f, assist - .017f)) - model.TransformVector(eyesInModel);
            PoseUpperBody(view, lean, assist);
            if (holdingLeft || holdingRight) LeanToWheel(holdingLeft, lc, holdingRight, rc);
            PoseHair();
            PlaceHand(0, left, trackLeft, holdingLeft, lc);
            PlaceHand(1, right, trackRight, holdingRight, rc);
            PlaceFoot(0);
            PlaceFoot(1);
        }

        void PoseHair()
        {
            // Measure motion in the cabin so steering the vehicle doesn't turn the hair on the scalp.
            Quaternion heading = Quaternion.Inverse(seat.rotation) * head.rotation;
            double now = Time.unscaledTimeAsDouble;
            float dt = (float)(now - hairSampleTime);
            if (hairSampleTime < 0 || dt > .25f || !headTracked) hairHeading = heading;
            else hairHeading = Quaternion.Slerp(hairHeading, heading, 1f - Mathf.Exp(-15f * dt));
            hairSampleTime = now;
            Quaternion lag = seat.rotation * hairHeading * Quaternion.Inverse(head.rotation);
            for (int i = 0; i < hairRoots.Length; i++)
            {
                Transform root = hairRoots[i], end = hairEnds[i];
                Vector3 delayed = head.position + lag * (end.position - head.position);
                Quaternion bend = Quaternion.FromToRotation(end.position - root.position, delayed - root.position);
                bend = Quaternion.RotateTowards(Quaternion.identity, bend, 8f);
                root.rotation = Quaternion.Slerp(Quaternion.identity, bend, .55f) * root.rotation;
                end.rotation = Quaternion.Slerp(Quaternion.identity, bend, .45f) * end.rotation;
            }
        }

        void PoseUpperBody(Pose view, Vector3 lean, float assist)
        {
            var localView = Quaternion.Inverse(seat.rotation) * view.rotation;
            var facing = localView * Vector3.forward;
            var right = localView * Vector3.right;
            float heading = facing.x * facing.x + facing.z * facing.z > .001f
                ? Mathf.Atan2(facing.x, facing.z) : Mathf.Atan2(-right.z, right.x);
            float headingDegrees = heading * Mathf.Rad2Deg;
            float yaw = Mathf.Clamp(headingDegrees, -105f, 105f);
            double now = Time.unscaledTimeAsDouble;
            if (headTracked)
            {
                // At the rear the same gaze can be reached over either shoulder. Keep the current side.
                if (Mathf.Abs(headingDegrees) > 145f && Mathf.Abs(lastYaw) > 75f)
                    yaw = Mathf.Abs(yaw) * Mathf.Sign(lastYaw);
                yaw = Mathf.MoveTowards(lastYaw, yaw, 540f * Mathf.Min(.05f, (float)(now - yawSampleTime)));
            }
            lastYaw = yaw;
            yawSampleTime = now;
            float pitch = -Mathf.Asin(Mathf.Clamp(facing.y, -1f, 1f)) * Mathf.Rad2Deg;
            var level = Quaternion.Euler(pitch, heading * Mathf.Rad2Deg, 0f);
            float roll = Vector3.SignedAngle(level * Vector3.up, localView * Vector3.up, facing);
            var look = seat.rotation * Quaternion.Euler(Mathf.Clamp(pitch, -48f, 65f), yaw, Mathf.Clamp(roll, -32f, 32f));

            // Tilt around the lumbar and thoracic joints. Keep every neck and head joint at its bind offset.
            var seatInverse = Quaternion.Inverse(seat.rotation);
            spine.rotation = seat.rotation * Quaternion.Euler(lean.z * 75f, yaw * .14f, -lean.x * 75f) * seatInverse * spine.rotation;
            chest.rotation = seat.rotation * Quaternion.Euler(lean.z * 34f + assist * 62f + 4f, yaw * .20f, -lean.x * 34f) * seatInverse * chest.rotation;
            neck.rotation = Quaternion.Slerp(neck.rotation, look * neckFrame, .48f);
            head.rotation = look * headFrame;

            // Fit the eyes within seated reach by shifting the entire rig on the cushion.
            Vector3 eye = head.position + head.rotation * sightOffset;
            Vector3 shift = seat.InverseTransformDirection(seat.TransformPoint(lean) - eye);
            shift.y = Mathf.Clamp(shift.y, -.055f, Mathf.Max(0f, lean.y * .75f));
            model.position += seat.TransformDirection(Vector3.ClampMagnitude(shift, .085f));
        }

        Vector3 RimWrist(float sign, Vector3 centre, out Quaternion rim)
        {
            Vector3 normal = wheel.transform.forward;
            Vector3 outward = Vector3.ProjectOnPlane(centre - wheel.transform.position, normal).normalized;
            rim = Quaternion.LookRotation(normal, Vector3.Cross(normal, outward * sign));
            return centre + rim * new Vector3(sign * gripWrist.x, gripWrist.y, gripWrist.z);
        }

        Vector3 ReachShortfall(int i, Vector3 target, Vector3 shift)
        {
            var arm = arms[i];
            float span = Vector3.Distance(arm.root.position, arm.mid.position) + Vector3.Distance(arm.mid.position, arm.end.position);
            Vector3 reach = target - arm.root.position - shift;
            return reach.normalized * Mathf.Max(0f, reach.magnitude - span + .002f);
        }

        void LeanToWheel(bool left, Vector3 lc, bool right, Vector3 rc)
        {
            Vector3 l = left ? RimWrist(-1f, lc, out _) : default;
            Vector3 r = right ? RimWrist(1f, rc, out _) : default;
            Vector3 shift = left ? ReachShortfall(0, l, Vector3.zero) : Vector3.zero;
            if (right) shift += ReachShortfall(1, r, shift);
            if (shift.sqrMagnitude < .000001f) return;

            // Reach from the waist first. Both shoulders remain attached to the rib cage.
            Quaternion gaze = head.rotation;
            Vector3 upper = neck.position - spine.position;
            var bend = Quaternion.FromToRotation(upper, upper + shift);
            spine.rotation = Quaternion.RotateTowards(Quaternion.identity, bend, 22f) * spine.rotation;
            head.rotation = gaze;
            shift = Vector3.zero;
            for (int pass = 0; pass < 3; pass++)
            {
                if (left) shift += ReachShortfall(0, l, shift);
                if (right) shift += ReachShortfall(1, r, shift);
            }
            model.position += shift;
        }

        void PlaceHand(int i, Pose grip, bool tracked, bool holding, Vector3 centre)
        {
            float sign = i == 0 ? -1f : 1f;
            if (!tracked)
            {
                grip.position = seat.TransformPoint(new Vector3(sign * .16f, -.43f, .22f));
                grip.rotation = seat.rotation * Quaternion.Euler(27f, -sign * 9f, sign * 62f);
            }
            Vector3 wrist;
            Quaternion hand;
            if (holding)
            {
                wrist = RimWrist(sign, centre, out Quaternion rim);
                Vector3 mirror = new Vector3(sign, 1f, 1f);
                hand = rim * Quaternion.LookRotation(Vector3.Scale(gripForward, mirror), Vector3.Scale(gripPalm, mirror)) * handFrame[i];
            }
            else
            {
                Vector3 direction = grip.rotation * Vector3.forward;
                Vector3 palm = grip.rotation * (Vector3.right * -sign);
                wrist = grip.position - direction * .065f - palm * .012f;
                hand = Quaternion.LookRotation(direction, palm) * handFrame[i];
            }
            Transform clav = shoulders[i];
            Quaternion towards = Quaternion.FromToRotation(arms[i].root.position - clav.position, wrist - clav.position) * clav.rotation;
            clav.rotation = Quaternion.RotateTowards(clav.rotation, towards, tracked ? 24f : 10f);
            arms[i].Place(wrist, seat.TransformDirection(new Vector3(sign * .7f, -1f, -.42f)), hand);
            foreach (var finger in fingers[i])
                finger.joint.localRotation *= holding ? finger.rimRotation : finger.relaxedRotation;
        }

        void PlaceFoot(int i)
        {
            float sign = i == 0 ? -1f : 1f;
            Transform pedal = i == 0 ? car.ClutchPedal : car.GasPedal;
            // Offset from the hinge to the rubber tread, in its unpressed frame.
            var tread = new Vector3(0f, -.161f, -.098f);
            Vector3 contact = pedal.TransformPoint(tread);
            Quaternion tilt = pedal.localRotation;
            if (i == 1)
            {
                contact = Vector3.Lerp(contact, car.BrakePedal.TransformPoint(tread), brakeFoot);
                contact += chassis.up * (.028f * 4f * brakeFoot * (1f - brakeFoot));
                tilt = Quaternion.Slerp(tilt, car.BrakePedal.localRotation, brakeFoot);
            }
            Quaternion shoe = chassis.rotation * Quaternion.Slerp(Quaternion.identity, tilt, .55f)
                * Quaternion.Euler(-17f, sign * 2f, 0f);
            // Contact on the front outsole of the skinned court sneaker, relative to its ankle.
            Vector3 ankle = contact - shoe * new Vector3(0f, -.0995f, .1685f);
            Vector3 kneeGuide = chassis.TransformPoint(new Vector3(i == 0 ? -.535f : -.284f, .82f, .23f));
            legs[i].Place(ankle, kneeGuide - legs[i].root.position, shoe * footFrame[i]);
        }
    }
}
