using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Platformer.UI
{
    /// <summary>
    /// Allocation-free hover and click scale punch for uGUI buttons.
    /// Runs only during pointer transitions via coroutine (no Update() loop).
    /// </summary>
    [DisallowMultipleComponent]
    public class UIButtonJuice : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
    {
        [SerializeField] private float hoverScale = GameUITheme.ButtonHoverScale;
        [SerializeField] private float pressScale = GameUITheme.ButtonPressScale;
        [SerializeField] private float duration = GameUITheme.ButtonTweenDuration;

        private Selectable _selectable;
        private Vector3 _baseScale = Vector3.one;
        private Coroutine _scaleCoroutine;
        private bool _isHovered;

        private void Awake()
        {
            _selectable = GetComponent<Selectable>();
            _baseScale = transform.localScale;
        }

        private void OnDisable()
        {
            if (_scaleCoroutine != null)
            {
                StopCoroutine(_scaleCoroutine);
                _scaleCoroutine = null;
            }
            transform.localScale = _baseScale;
            _isHovered = false;
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            _isHovered = true;
            if (!IsInteractable()) return;
            TweenTo(hoverScale);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _isHovered = false;
            TweenTo(1f);
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (!IsInteractable()) return;
            TweenTo(pressScale);
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            TweenTo(_isHovered && IsInteractable() ? hoverScale : 1f);
        }

        private bool IsInteractable()
        {
            return _selectable == null || _selectable.interactable;
        }

        private void TweenTo(float multiplier)
        {
            if (_scaleCoroutine != null)
            {
                StopCoroutine(_scaleCoroutine);
            }
            _scaleCoroutine = StartCoroutine(ScaleRoutine(_baseScale * multiplier));
        }

        private IEnumerator ScaleRoutine(Vector3 target)
        {
            Vector3 start = transform.localScale;
            float dur = Mathf.Max(0.01f, duration);
            float elapsed = 0f;

            while (elapsed < dur)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = elapsed / dur;
                float eased = 1f - (1f - t) * (1f - t);
                transform.localScale = Vector3.Lerp(start, target, eased);
                yield return null;
            }

            transform.localScale = target;
            _scaleCoroutine = null;
        }
    }
}
