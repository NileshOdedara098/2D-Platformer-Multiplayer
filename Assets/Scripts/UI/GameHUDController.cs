using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Platformer.UI
{
    /// <summary>
    /// Minimal top-corner gameplay HUD keeping the center 2D playfield unobstructed.
    /// Provides allocation-free pooled score/damage popups and hit-flash feedback.
    /// </summary>
    [DisallowMultipleComponent]
    public class GameHUDController : MonoBehaviour
    {
        [Header("Top-Left: Health & Lives")]
        [SerializeField] private Image[] healthPips;
        [SerializeField] private Image healthFillBar;
        [SerializeField] private TMP_Text livesText;

        [Header("Top-Right: Room, Players & Objective")]
        [SerializeField] private TMP_Text roomCodeText;
        [SerializeField] private TMP_Text playerCountText;
        [SerializeField] private Image objectiveFillBar;
        [SerializeField] private TMP_Text objectiveLabelText;
        [SerializeField] private TMP_Text scoreText;

        [Header("Screen-Edge Hit Flash")]
        [SerializeField] private CanvasGroup hitFlashGroup;
        [SerializeField] private Image hitFlashImage;

        [Header("Pooled Floating Popups (Pre-placed TMP objects)")]
        [SerializeField] private TMP_Text[] popupPool;

        private int _nextPopupIndex;
        private int _lastHealth = -1;
        private Coroutine _hitFlashCoroutine;
        private Coroutine[] _popupCoroutines;
        private Vector2[] _popupBasePositions;

        private void Awake()
        {
            if (popupPool != null && popupPool.Length > 0)
            {
                _popupCoroutines = new Coroutine[popupPool.Length];
                _popupBasePositions = new Vector2[popupPool.Length];
                for (int i = 0; i < popupPool.Length; i++)
                {
                    if (popupPool[i] == null) continue;
                    _popupBasePositions[i] = popupPool[i].rectTransform.anchoredPosition;
                    popupPool[i].gameObject.SetActive(false);
                }
            }

            if (hitFlashImage != null)
            {
                hitFlashImage.color = GameUITheme.HitFlash;
            }

            if (hitFlashGroup != null)
            {
                hitFlashGroup.alpha = 0f;
                hitFlashGroup.blocksRaycasts = false;
                hitFlashGroup.interactable = false;
            }
        }

        public void SetHealth(int current, int max)
        {
            int safeMax = Mathf.Max(1, max);
            int clamped = Mathf.Clamp(current, 0, safeMax);

            if (healthPips != null)
            {
                for (int i = 0; i < healthPips.Length; i++)
                {
                    Image pip = healthPips[i];
                    if (pip == null) continue;
                    pip.enabled = i < safeMax;
                    pip.color = i < clamped ? GameUITheme.Primary : GameUITheme.DarkBackdrop;
                }
            }

            if (healthFillBar != null)
            {
                healthFillBar.fillAmount = (float)clamped / safeMax;
                healthFillBar.color = clamped <= 1 ? GameUITheme.Danger : GameUITheme.Primary;
            }

            if (_lastHealth >= 0 && clamped < _lastHealth)
            {
                TriggerHitFlash();
                SpawnPopup($"-{_lastHealth - clamped} HP", GameUITheme.Danger, Vector2.zero);
            }

            _lastHealth = clamped;
        }

        public void SetLives(int lives)
        {
            if (livesText != null)
            {
                livesText.text = $"x{Mathf.Max(0, lives)}";
            }
        }

        public void SetRoomInfo(string roomCode, int currentPlayers, int maxPlayers)
        {
            if (roomCodeText != null)
            {
                string display = string.IsNullOrWhiteSpace(roomCode) ? "PUBLIC" : roomCode.ToUpperInvariant();
                roomCodeText.text = display;
            }

            if (playerCountText != null)
            {
                playerCountText.text = maxPlayers > 0 ? $"{currentPlayers}/{maxPlayers}" : $"{currentPlayers}";
            }
        }

        public void SetObjectiveProgress(float normalizedProgress, string label = null)
        {
            if (objectiveFillBar != null)
            {
                objectiveFillBar.fillAmount = Mathf.Clamp01(normalizedProgress);
            }

            if (objectiveLabelText != null && !string.IsNullOrEmpty(label))
            {
                objectiveLabelText.text = label;
            }
        }

        public void SetScore(int score, int delta = 0)
        {
            if (scoreText != null)
            {
                scoreText.text = score.ToString("N0");
            }

            if (delta > 0)
            {
                SpawnPopup($"+{delta}", GameUITheme.Accent, Vector2.zero);
            }
        }

        public void TriggerHitFlash()
        {
            if (hitFlashGroup == null) return;
            if (_hitFlashCoroutine != null)
            {
                StopCoroutine(_hitFlashCoroutine);
            }
            _hitFlashCoroutine = StartCoroutine(HitFlashRoutine());
        }

        public void SpawnPopup(string message, Color color, Vector2 offset)
        {
            if (popupPool == null || popupPool.Length == 0) return;

            int idx = _nextPopupIndex;
            _nextPopupIndex = (_nextPopupIndex + 1) % popupPool.Length;

            TMP_Text popup = popupPool[idx];
            if (popup == null) return;

            if (_popupCoroutines[idx] != null)
            {
                StopCoroutine(_popupCoroutines[idx]);
            }

            popup.text = message;
            color.a = 1f;
            popup.color = color;
            popup.rectTransform.anchoredPosition = _popupBasePositions[idx] + offset;
            popup.gameObject.SetActive(true);

            _popupCoroutines[idx] = StartCoroutine(PopupRoutine(idx, popup, _popupBasePositions[idx] + offset));
        }

        private IEnumerator HitFlashRoutine()
        {
            const float duration = 0.28f;
            hitFlashGroup.alpha = 1f;

            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.unscaledDeltaTime;
                hitFlashGroup.alpha = 1f - (elapsed / duration);
                yield return null;
            }

            hitFlashGroup.alpha = 0f;
            _hitFlashCoroutine = null;
        }

        private IEnumerator PopupRoutine(int index, TMP_Text popup, Vector2 startPos)
        {
            float duration = GameUITheme.PopupDuration;
            Vector2 endPos = startPos + Vector2.up * GameUITheme.PopupRiseDistance;
            Color baseColor = popup.color;

            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = elapsed / duration;
                float eased = 1f - (1f - t) * (1f - t);
                popup.rectTransform.anchoredPosition = Vector2.Lerp(startPos, endPos, eased);
                baseColor.a = 1f - t;
                popup.color = baseColor;
                yield return null;
            }

            popup.gameObject.SetActive(false);
            _popupCoroutines[index] = null;
        }
    }
}
