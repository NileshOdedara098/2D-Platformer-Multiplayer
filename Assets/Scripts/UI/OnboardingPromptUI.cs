using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Platformer.UI
{
    /// <summary>
    /// Lightweight onboarding keycap prompt (e.g., A/D, Space) at spawn.
    /// Auto-fades once the player presses a movement/jump key and disables itself to stop Update().
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CanvasGroup))]
    public class OnboardingPromptUI : MonoBehaviour
    {
        [SerializeField] private float restAlpha = 0.80f;
        [SerializeField] private float fadeDuration = GameUITheme.OnboardingFadeDuration;

        private CanvasGroup _canvasGroup;
        private bool _dismissed;
        private Coroutine _fadeCoroutine;

        private void Awake()
        {
            _canvasGroup = GetComponent<CanvasGroup>();
            _canvasGroup.interactable = false;
            _canvasGroup.blocksRaycasts = false;
            _canvasGroup.alpha = restAlpha;
        }

        public void ShowPrompt()
        {
            if (_dismissed) return;
            if (_fadeCoroutine != null)
            {
                StopCoroutine(_fadeCoroutine);
                _fadeCoroutine = null;
            }

            gameObject.SetActive(true);
            _canvasGroup.alpha = restAlpha;
            enabled = true;
        }

        public void DismissPrompt()
        {
            if (_dismissed) return;
            _dismissed = true;
            if (_fadeCoroutine != null) StopCoroutine(_fadeCoroutine);
            _fadeCoroutine = StartCoroutine(FadeOutAndDisable());
        }

        private void Update()
        {
            if (_dismissed) return;

            bool moved = false;

            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                moved = kb.aKey.wasPressedThisFrame ||
                        kb.dKey.wasPressedThisFrame ||
                        kb.leftArrowKey.wasPressedThisFrame ||
                        kb.rightArrowKey.wasPressedThisFrame ||
                        kb.spaceKey.wasPressedThisFrame ||
                        kb.wKey.wasPressedThisFrame;
            }

            if (!moved && Gamepad.current != null)
            {
                moved = Mathf.Abs(Gamepad.current.leftStick.x.ReadValue()) > 0.25f ||
                        Gamepad.current.buttonSouth.wasPressedThisFrame;
            }

            if (moved)
            {
                DismissPrompt();
            }
        }

        private IEnumerator FadeOutAndDisable()
        {
            float startAlpha = _canvasGroup.alpha;
            float duration = Mathf.Max(0.01f, fadeDuration);
            float elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.unscaledDeltaTime;
                _canvasGroup.alpha = Mathf.Lerp(startAlpha, 0f, elapsed / duration);
                yield return null;
            }

            _canvasGroup.alpha = 0f;
            _fadeCoroutine = null;
            gameObject.SetActive(false);
        }
    }
}
