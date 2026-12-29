using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.XR;

namespace PipeLab.Integration
{
    /// <summary>
    /// Keeps the network and both panels around the user as one group: places them once the headset really knows
    /// where the head is, again when its floor changes, on Recentre, and while Follow me is on.
    /// </summary>
    public sealed class PipeLabPlacement : MonoBehaviour
    {
        // A head that jumps this far within one frame means the headset moved its origin, not the user.
        private const float OriginJump = 0.35f;
        private const float SettleSeconds = 0.4f;
        private const float GiveUpSeconds = 8f;
        private const float FollowAngle = 25f, FollowDistance = 0.3f, FollowHeight = 0.12f;

        private static readonly List<XRInputSubsystem> InputSystems = new List<XRInputSubsystem>();
        private static readonly XRNode[] HeadNodes = { XRNode.CenterEye, XRNode.Head };

        private PipeLabProjectClient client;
        private PipeLabProjectRenderer view;
        private PipeLabManipulation hands;
        private PipeLabControlPanel controls;
        private PipeLabPartsPalette palette;

        private Pose anchor = Pose.identity;       // where the user stood when everything was last placed or moved
        private Vector3 lastHead;
        private bool hasLastHead;
        private bool pending = true;
        private bool catchingUp;
        private float steadySince = -1f;
        private float pendingSince;

        public static PipeLabPlacement Instance { get; private set; }
        public bool Following { get; private set; }

        public void SetReferences(PipeLabProjectClient projectClient, PipeLabProjectRenderer renderer, PipeLabManipulation manipulation,
            PipeLabControlPanel panel, PipeLabPartsPalette parts)
        {
            client = projectClient;
            view = renderer;
            hands = manipulation;
            controls = panel;
            palette = parts;
        }

        /// <summary>
        /// Head pose in the world, straight from the headset when there is one. False while it is not tracked yet;
        /// the pose is then only the best guess.
        /// </summary>
        public static bool TryGetHead(out Vector3 position, out Quaternion rotation)
        {
            Camera camera = Camera.main;
            position = camera != null ? camera.transform.position : Vector3.zero;
            rotation = camera != null ? camera.transform.rotation : Quaternion.identity;
            if (camera == null) return false;
            if (!XRSettings.isDeviceActive) return true;
            foreach (XRNode node in HeadNodes)
            {
                InputDevice device = InputDevices.GetDeviceAtXRNode(node);
                if (!device.isValid || (device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && !tracked)) continue;
                bool found = node == XRNode.CenterEye
                    ? device.TryGetFeatureValue(CommonUsages.centerEyePosition, out Vector3 at) & device.TryGetFeatureValue(CommonUsages.centerEyeRotation, out Quaternion turn)
                    : device.TryGetFeatureValue(CommonUsages.devicePosition, out at) & device.TryGetFeatureValue(CommonUsages.deviceRotation, out turn);
                if (!found || (at == Vector3.zero && turn == Quaternion.identity)) continue;
                Transform space = camera.transform.parent;
                position = space != null ? space.TransformPoint(at) : at;
                rotation = space != null ? space.rotation * turn : turn;
                return true;
            }
            return false;
        }

        /// <summary>Upright pose at the head that looks where the user looks.</summary>
        public static Pose Upright(Vector3 position, Quaternion rotation)
        {
            Vector3 forward = Vector3.ProjectOnPlane(rotation * Vector3.forward, Vector3.up);
            // Looking straight up or down: the top of the head shows the direction.
            if (forward.sqrMagnitude < 0.01f)
                forward = Vector3.ProjectOnPlane(rotation * ((rotation * Vector3.forward).y > 0f ? Vector3.down : Vector3.up), Vector3.up);
            return new Pose(position, Quaternion.LookRotation(forward.sqrMagnitude < 0.0001f ? Vector3.forward : forward, Vector3.up));
        }

        /// <summary>Everything back in front of the user, at eye height.</summary>
        public void Recentre()
        {
            Report("recentre pressed");
            PlaceAll("recentre");
        }

        public void SetFollowing(bool value)
        {
            Following = value;
            catchingUp = value;
            Report(value ? "follow on" : "follow off");
        }

        private void Awake() => Instance = this;

        private void OnEnable()
        {
            pending = true;
            pendingSince = Time.unscaledTime;
            SubsystemManager.GetInstances(InputSystems);
            foreach (XRInputSubsystem system in InputSystems) system.trackingOriginUpdated += OnOriginUpdated;
        }

        private void OnDisable()
        {
            foreach (XRInputSubsystem system in InputSystems) system.trackingOriginUpdated -= OnOriginUpdated;
            InputSystems.Clear();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void OnApplicationPause(bool paused)
        {
            // The headset may have been put down and picked up somewhere else.
            if (!paused) hasLastHead = false;
        }

        private void OnOriginUpdated(XRInputSubsystem system) => PlaceWhenSteady();

        /// <summary>Places everything again as soon as the head is tracked and steady.</summary>
        internal void PlaceWhenSteady()
        {
            pending = true;
            pendingSince = Time.unscaledTime;
            steadySince = -1f;
        }

        private void LateUpdate()
        {
            bool tracked = TryGetHead(out Vector3 position, out Quaternion rotation);
            float now = Time.unscaledTime;
            bool jumped = hasLastHead && (position - lastHead).sqrMagnitude > OriginJump * OriginJump && Time.unscaledDeltaTime < 0.2f;
            lastHead = position;
            hasLastHead = true;
            if (jumped && !pending) PlaceWhenSteady();
            if (pending)
            {
                if (!tracked || jumped) steadySince = -1f;
                else if (steadySince < 0f) steadySince = now;
                if ((steadySince >= 0f && now - steadySince > SettleSeconds) || now - pendingSince > GiveUpSeconds)
                    PlaceAll(tracked ? "head found" : "head never found");
                return;
            }
            if (Following && tracked) Follow(Upright(position, rotation));
        }

        private void PlaceAll(string reason)
        {
            pending = false;
            TryGetHead(out Vector3 position, out Quaternion rotation);
            anchor = Upright(position, rotation);
            if (view != null) view.Recenter();
            if (controls != null) controls.PlaceInFrontOfUser();
            if (palette != null) palette.PlaceInFrontOfUser();
            KeepAboveFloor(controls != null ? controls.PanelTransform : null);
            KeepAboveFloor(palette != null ? palette.PanelTransform : null);
            catchingUp = false;
            Report(reason);
        }

        // The floor would cut off the lowest row of buttons.
        private void KeepAboveFloor(Transform panel)
        {
            if (panel == null || view == null) return;
            var canvas = panel.GetComponentInChildren<Canvas>(true);
            if (canvas == null) return;
            var rect = (RectTransform)canvas.transform;
            float bottom = rect.position.y - rect.rect.height * 0.5f * rect.lossyScale.y;
            float lift = view.FloorWorldHeight + 0.03f - bottom;
            if (lift > 0f) panel.position += Vector3.up * Mathf.Min(lift, 0.25f);
        }

        private void Follow(Pose head)
        {
            // Never pull things out of the user's hands or from under their fingers.
            if ((hands != null && hands.IsBusy) || (controls != null && controls.IsTyping)) return;
            float angle = Quaternion.Angle(anchor.rotation, head.rotation);
            Vector3 way = head.position - anchor.position;
            float height = Mathf.Abs(way.y);
            way.y = 0f;
            float distance = way.magnitude;
            // Small head movements leave everything still, so it can be read and touched.
            if (!catchingUp) catchingUp = angle > FollowAngle || distance > FollowDistance || height > FollowHeight;
            if (!catchingUp) return;
            float step = 1f - Mathf.Exp(-5f * Time.unscaledDeltaTime);
            var next = new Pose(Vector3.Lerp(anchor.position, head.position, step), Quaternion.Slerp(anchor.rotation, head.rotation, step));
            if (view != null) Carry(view.ContentRoot, anchor, next);
            if (controls != null) Carry(controls.PanelTransform, anchor, next);
            if (palette != null) Carry(palette.PanelTransform, anchor, next);
            anchor = next;
            if (angle < 1.5f && distance < 0.02f && height < 0.02f) catchingUp = false;
        }

        /// <summary>Moves something as if it were fixed to the first pose while that moves to the second.</summary>
        public static void Carry(Transform item, Pose from, Pose to)
        {
            if (item == null) return;
            Quaternion turn = to.rotation * Quaternion.Inverse(from.rotation);
            item.SetPositionAndRotation(to.position + turn * (item.position - from.position), turn * item.rotation);
        }

        // ---------------------------------------------------------------- report

        /// <summary>Test builds tell the PipeLab server what the headset sees, because nobody can look inside it.</summary>
        private void Report(string what)
        {
            if (!Debug.isDebugBuild) return;
            bool tracked = TryGetHead(out Vector3 head, out _);
            Camera camera = Camera.main;
            Vector3 eye = camera != null ? camera.transform.position : Vector3.zero;
            Vector3 network = view != null ? view.ContentRoot.position : Vector3.zero;
            string origin = InputSystems.Count > 0 ? InputSystems[0].GetTrackingOriginMode().ToString() : "none";
            string text = what + " | headset " + XRSettings.isDeviceActive + " tracked " + tracked + " origin " + origin +
                " | head " + Text(head) + " camera " + Text(eye) + " network " + Text(network) + " following " + Following;
            Debug.Log("[PipeLab] Placement: " + text);
            if (client != null && XRSettings.isDeviceActive) client.SendNote(text);
        }

        private static string Text(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "({0:0.00}, {1:0.00}, {2:0.00})", v.x, v.y, v.z);
    }
}
