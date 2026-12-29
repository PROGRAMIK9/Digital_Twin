using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PipeLab.Integration
{
    /// <summary>
    /// Button that sinks into the panel while it is pressed and fades its label when it is disabled.
    /// Everything happens on state changes, so a button at rest costs nothing.
    /// </summary>
    public sealed class PipeLabButton : Button
    {
        private const float PressDepth = 3f; // millimetres

        private TextMeshProUGUI label;
        private float pressedAt = float.NegativeInfinity;
        private bool clicked;
        private Color textColor = PipeLabUiTheme.Text;

        internal void SetLabel(TextMeshProUGUI value)
        {
            label = value;
            RefreshLabel();
        }

        internal void SetTextColor(Color value)
        {
            textColor = value;
            RefreshLabel();
        }

        // Keyboard navigation is off, and a kept selection would hide the hover colour after a click.
        public override void OnSelect(BaseEventData eventData) { }

        public override void OnPointerDown(PointerEventData eventData)
        {
            base.OnPointerDown(eventData);
            pressedAt = Time.unscaledTime;
            clicked = false;
        }

        public override void OnPointerClick(PointerEventData eventData)
        {
            clicked = true;
            base.OnPointerClick(eventData);
        }

        /// <summary>
        /// A hand ray often slips off a small button while the fingers close or open. Unity then drops the click,
        /// so a short press that ended just beside the button still counts.
        /// </summary>
        public override void OnPointerUp(PointerEventData eventData)
        {
            base.OnPointerUp(eventData);
            bool shortPress = Time.unscaledTime - pressedAt < 0.8f;
            pressedAt = float.NegativeInfinity;
            if (shortPress && isActiveAndEnabled) StartCoroutine(ClickIfDropped());
        }

        // Unity sends its own click right after the release, in the same frame.
        private IEnumerator ClickIfDropped()
        {
            yield return null;
            if (clicked || !IsActive() || !IsInteractable()) yield break;
            clicked = true;
            onClick.Invoke();
        }

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            base.DoStateTransition(state, instant);
            if (!gameObject.activeInHierarchy) return;
            var rect = (RectTransform)transform;
            Vector3 position = rect.anchoredPosition3D;
            float depth = state == SelectionState.Pressed ? PressDepth : 0f;
            if (!Mathf.Approximately(position.z, depth))
            {
                position.z = depth;
                rect.anchoredPosition3D = position;
            }
            RefreshLabel();
        }

        private void RefreshLabel()
        {
            if (label != null) label.color = IsInteractable() ? textColor : PipeLabUiTheme.TextDisabled;
        }
    }
}
