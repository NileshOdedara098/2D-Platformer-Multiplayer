using System.Collections;
using UnityEngine;

namespace Platformer.UI
{
    /// <summary>
    /// Controller for switching between menu UI panels with optional CanvasGroup fade transitions.
    /// Backward-compatible with existing Inspector panels[] bindings.
    /// </summary>
    public class MainUIController : MonoBehaviour
    {
        public GameObject[] panels;

        [SerializeField] private float fadeDuration = GameUITheme.PanelFadeDuration;
        [SerializeField] private bool useFadeTransitions = true;

        private Coroutine[] _fadeCoroutines;

        void Awake()
        {
            if (panels != null)
            {
                _fadeCoroutines = new Coroutine[panels.Length];
            }
        }

        public void SetActivePanel(int index)
        {
            if (panels == null) return;
            if (_fadeCoroutines == null || _fadeCoroutines.Length != panels.Length)
            {
                _fadeCoroutines = new Coroutine[panels.Length];
            }

            for (var i = 0; i < panels.Length; i++)
            {
                var g = panels[i];
                if (g == null) continue;
                var active = i == index;

                if (useFadeTransitions && isActiveAndEnabled && g.TryGetComponent<CanvasGroup>(out var cg))
                {
                    if (_fadeCoroutines[i] != null) StopCoroutine(_fadeCoroutines[i]);
                    if (active && !g.activeSelf)
                    {
                        cg.alpha = 0f;
                        g.SetActive(true);
                    }
                    _fadeCoroutines[i] = StartCoroutine(FadePanel(i, g, cg, active));
                }
                else if (g.activeSelf != active)
                {
                    g.SetActive(active);
                }
            }
        }

        void OnEnable()
        {
            SetActivePanel(0);
        }

        private IEnumerator FadePanel(int index, GameObject panel, CanvasGroup cg, bool show)
        {
            float start = cg.alpha;
            float target = show ? 1f : 0f;
            float duration = Mathf.Max(0.01f, fadeDuration);

            cg.interactable = show;
            cg.blocksRaycasts = show;

            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.unscaledDeltaTime;
                cg.alpha = Mathf.Lerp(start, target, elapsed / duration);
                yield return null;
            }

            cg.alpha = target;
            if (!show) panel.SetActive(false);
            _fadeCoroutines[index] = null;
        }
    }
}