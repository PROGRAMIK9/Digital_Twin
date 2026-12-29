using Microsoft.MixedReality.Toolkit;
using Microsoft.MixedReality.Toolkit.Input;
using System.Collections.Generic;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>Makes parts and the whole table grabbable by hand, hand ray or mouse.</summary>
    public sealed class PipeLabManipulation : MonoBehaviour, IMixedRealitySourceStateHandler
    {
        [Tooltip("Turn a held part by 15 degrees, mainly for mouse users.")]
        [SerializeField] private KeyCode turnLeftKey = KeyCode.LeftBracket;
        [SerializeField] private KeyCode turnRightKey = KeyCode.RightBracket;

        private readonly List<PipeLabGrabbablePart> held = new List<PipeLabGrabbablePart>(2);
        private PipeLabTableHandle handle;
        private IMixedRealityInputSystem inputSystem;
        private bool subscribed;

        public PipeLabProjectClient Client { get; private set; }
        public PipeLabProjectRenderer Renderer { get; private set; }
        /// <summary>A hand holds a part or the whole table.</summary>
        public bool IsBusy => held.Count > 0 || (handle != null && handle.IsHeld);

        public void SetReferences(PipeLabProjectClient client, PipeLabProjectRenderer renderer)
        {
            if (Client == client && Renderer == renderer) return;
            Unsubscribe();
            Client = client;
            Renderer = renderer;
            if (isActiveAndEnabled) Subscribe();
        }

        private void OnEnable() { Subscribe(); }

        private void Start() { RegisterInput(); }

        private void OnDisable()
        {
            Unsubscribe();
            inputSystem?.UnregisterHandler<IMixedRealitySourceStateHandler>(this);
            inputSystem = null;
        }

        private void RegisterInput()
        {
            if (inputSystem != null) return;
            inputSystem = CoreServices.InputSystem;
            if (inputSystem == null)
                Debug.LogWarning("[PipeLab] No MRTK input system in this scene, so parts cannot be grabbed.", this);
            else inputSystem.RegisterHandler<IMixedRealitySourceStateHandler>(this);
        }

        private void Subscribe()
        {
            if (subscribed || Client == null || Renderer == null) return;
            subscribed = true;
            RegisterInput();
            Renderer.ViewCreated += OnViewCreated;
            Renderer.LayoutChanged += OnLayoutChanged;
            Client.SnapshotLoaded += OnSnapshotLoaded;
            if (Client.CurrentProject?.components != null)
                foreach (PipeLabComponentDto component in Client.CurrentProject.components)
                    if (component != null && Renderer.TryGetView(component.id, out GameObject view)) OnViewCreated(view, component);
            OnLayoutChanged();
        }

        private void Unsubscribe()
        {
            CancelAll();
            if (handle != null) Destroy(handle.gameObject);
            handle = null;
            if (!subscribed) return;
            subscribed = false;
            if (Renderer != null)
            {
                Renderer.ViewCreated -= OnViewCreated;
                Renderer.LayoutChanged -= OnLayoutChanged;
            }
            if (Client != null) Client.SnapshotLoaded -= OnSnapshotLoaded;
        }

        private void OnViewCreated(GameObject view, PipeLabComponentDto component)
        {
            if (view == null || component == null || view.GetComponent<PipeLabGrabbablePart>() != null) return;
            view.AddComponent<PipeLabGrabbablePart>().Initialize(this, component);
        }

        private void OnSnapshotLoaded(PipeLabProjectSnapshot snapshot) { RefreshHeld(); }

        private void OnLayoutChanged()
        {
            RefreshHeld();
            PlaceHandle();
        }

        private void RefreshHeld()
        {
            for (int i = held.Count - 1; i >= 0; i--) held[i].ProjectChanged();
        }

        private void PlaceHandle()
        {
            // Moving the bar under a hand that holds it, or beside a moving part, would be confusing.
            if (Renderer == null || Renderer.ContentRoot == null || held.Count > 0 || (handle != null && handle.IsHeld)) return;
            if (!TryGetLayoutBounds(out Bounds bounds))
            {
                if (handle != null) handle.gameObject.SetActive(false);
                return;
            }
            if (handle == null)
            {
                handle = PipeLabTableHandle.Create(Renderer.ContentRoot);
                handle.Released += PlaceHandle;
            }
            handle.gameObject.SetActive(true);
            handle.Place(bounds);
        }

        private bool TryGetLayoutBounds(out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            PipeLabComponentDto[] components = Client != null ? Client.CurrentProject?.components : null;
            if (components == null) return false;
            foreach (PipeLabComponentDto component in components)
            {
                if (component == null || !Renderer.TryGetView(component.id, out GameObject view) || view == null) continue;
                // Port reach is about one unit either side; that is close enough for placing a handle.
                var part = new Bounds(view.transform.localPosition, new Vector3(2f, 0.5f, 2f) * view.transform.localScale.x);
                if (any) bounds.Encapsulate(part);
                else bounds = part;
                any = true;
            }
            return any;
        }

        internal void PartGrabbed(PipeLabGrabbablePart part)
        {
            if (!held.Contains(part)) held.Add(part);
            Client.SetInteractionLock(part.ComponentId, true);
            // Targets on a part that another hand just picked up are no longer valid.
            for (int i = 0; i < held.Count; i++) if (held[i] != part) held[i].ProjectChanged();
        }

        internal void PartReleased(PipeLabGrabbablePart part)
        {
            held.Remove(part);
            if (Client != null) Client.SetInteractionLock(part.ComponentId, false);
            if (!subscribed) return;
            RefreshHeld();
            PlaceHandle();
        }

        internal void SelectPart(string componentId)
        {
            if (Renderer != null && Renderer.SelectedComponentId != componentId) Renderer.Select(componentId);
        }

        internal float ReadTurnKeys()
        {
            if (Input.GetKeyDown(turnLeftKey)) return -15f;
            return Input.GetKeyDown(turnRightKey) ? 15f : 0f;
        }

        private void CancelAll()
        {
            for (int i = held.Count - 1; i >= 0; i--)
                if (held[i] != null) held[i].Cancel(true);
            held.Clear();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) CancelAll();
        }

        public void OnSourceDetected(SourceStateEventData eventData) { }

        public void OnSourceLost(SourceStateEventData eventData)
        {
            for (int i = held.Count - 1; i >= 0; i--) held[i].SourceLost(eventData.SourceId);
            if (handle != null) handle.SourceLost(eventData.SourceId);
        }
    }
}
