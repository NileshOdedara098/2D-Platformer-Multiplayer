using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Platformer.UI
{
    public enum GameUIState
    {
        MainMenu,
        Matchmaking,
        Lobby,
        Countdown,
        Playing,
        RoundOver,
        Disconnected
    }

    /// <summary>
    /// Central UI state machine coordinating MainMenu, Matchmaking/Lobby, Countdown,
    /// Playing HUD, RoundOver results, and Disconnected feedback with smooth CanvasGroup fades.
    /// Zero per-frame Update() overhead; all transitions run via lightweight coroutines.
    /// </summary>
    [DisallowMultipleComponent]
    public class GameUIStateMachine : MonoBehaviour
    {
        public static GameUIStateMachine Instance { get; private set; }

        [Header("State Panels (CanvasGroups)")]
        [SerializeField] private CanvasGroup mainMenuGroup;
        [SerializeField] private CanvasGroup matchmakingGroup;
        [SerializeField] private CanvasGroup lobbyGroup;
        [SerializeField] private CanvasGroup countdownGroup;
        [SerializeField] private CanvasGroup hudGroup;
        [SerializeField] private CanvasGroup roundOverGroup;
        [SerializeField] private CanvasGroup disconnectedGroup;

        [Header("Status & Feedback Text (TMP)")]
        [SerializeField] private TMP_Text statusTitleText;
        [SerializeField] private TMP_Text lobbyPlayersText;
        [SerializeField] private TMP_Text lobbyRoomCodeText;
        [SerializeField] private TMP_Text countdownText;
        [SerializeField] private TMP_Text resultTitleText;
        [SerializeField] private TMP_Text resultSubtitleText;
        [SerializeField] private TMP_Text disconnectReasonText;

        [Header("Optional Actions")]
        [SerializeField] private Button retryButton;

        [Header("Optional Linked Controllers")]
        [SerializeField] private GameHUDController hudController;
        [SerializeField] private OnboardingPromptUI onboardingPrompt;

        [Header("Transition Tuning")]
        [SerializeField] private float fadeDuration = GameUITheme.PanelFadeDuration;

        public GameUIState CurrentState { get; private set; } = GameUIState.MainMenu;
        public event Action<GameUIState> OnStateChanged;

        private Coroutine _countdownCoroutine;
        private Coroutine[] _fadeCoroutines;
        private CanvasGroup[] _allGroups;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            _allGroups = new[]
            {
                mainMenuGroup,
                matchmakingGroup,
                lobbyGroup,
                countdownGroup,
                hudGroup,
                roundOverGroup,
                disconnectedGroup
            };
            _fadeCoroutines = new Coroutine[_allGroups.Length];

            if (retryButton != null)
            {
                retryButton.onClick.AddListener(HandleRetryClicked);
            }

            // Initialize panel visibility immediately without initial fade delay.
            ApplyStateImmediate(GameUIState.MainMenu);
        }

        private void OnDestroy()
        {
            if (retryButton != null)
            {
                retryButton.onClick.RemoveListener(HandleRetryClicked);
            }

            if (Instance == this)
            {
                Instance = null;
            }
        }

        public void SetState(GameUIState newState, string statusMessage = null)
        {
            if (newState != GameUIState.Countdown && _countdownCoroutine != null)
            {
                StopCoroutine(_countdownCoroutine);
                _countdownCoroutine = null;
            }

            CurrentState = newState;

            if (!string.IsNullOrEmpty(statusMessage))
            {
                UpdateStatusMessage(newState, statusMessage);
            }

            int activeIndex = (int)newState;
            for (int i = 0; i < _allGroups.Length; i++)
            {
                CanvasGroup group = _allGroups[i];
                if (group == null) continue;
                bool show = (i == activeIndex);
                StartFade(i, group, show);
            }

            if (newState == GameUIState.Playing && onboardingPrompt != null)
            {
                onboardingPrompt.ShowPrompt();
            }

            OnStateChanged?.Invoke(newState);
        }

        public void ShowMatchmaking(string message = "Joining Room...")
        {
            SetState(GameUIState.Matchmaking, message);
        }

        public void ShowLobby(string roomCode, int currentPlayers, int maxPlayers)
        {
            UpdateLobbyInfo(roomCode, currentPlayers, maxPlayers);
            SetState(GameUIState.Lobby);
        }

        public void UpdateLobbyInfo(string roomCode, int currentPlayers, int maxPlayers)
        {
            string codeDisplay = string.IsNullOrWhiteSpace(roomCode) ? "PUBLIC" : roomCode.ToUpperInvariant();

            if (lobbyRoomCodeText != null)
            {
                lobbyRoomCodeText.text = $"ROOM: {codeDisplay}";
            }

            if (lobbyPlayersText != null)
            {
                lobbyPlayersText.text = $"Waiting for Players {currentPlayers}/{maxPlayers}";
            }

            if (hudController != null)
            {
                hudController.SetRoomInfo(codeDisplay, currentPlayers, maxPlayers);
            }
        }

        public void StartCountdown(int seconds, Action onComplete = null)
        {
            if (_countdownCoroutine != null)
            {
                StopCoroutine(_countdownCoroutine);
            }

            SetState(GameUIState.Countdown);
            _countdownCoroutine = StartCoroutine(CountdownRoutine(Mathf.Max(1, seconds), onComplete));
        }

        public void ShowPlaying(string roomCode = null, int currentPlayers = 0, int maxPlayers = 0)
        {
            if (hudController != null && (roomCode != null || maxPlayers > 0))
            {
                hudController.SetRoomInfo(
                    string.IsNullOrWhiteSpace(roomCode) ? "PUBLIC" : roomCode.ToUpperInvariant(),
                    currentPlayers,
                    maxPlayers);
            }

            SetState(GameUIState.Playing);
        }

        public void ShowRoundOver(bool isWinner, string subtitle = "Returning to menu...")
        {
            if (resultTitleText != null)
            {
                resultTitleText.text = isWinner ? "VICTORY" : "ROUND OVER";
                resultTitleText.color = isWinner ? GameUITheme.Success : GameUITheme.Accent;
            }

            if (resultSubtitleText != null)
            {
                resultSubtitleText.text = subtitle;
            }

            SetState(GameUIState.RoundOver);
        }

        public void ShowDisconnected(string reason)
        {
            string safeReason = string.IsNullOrWhiteSpace(reason) ? "Connection lost. Try again." : reason;
            if (disconnectReasonText != null)
            {
                disconnectReasonText.text = safeReason;
            }

            SetState(GameUIState.Disconnected, safeReason);
        }

        private void HandleRetryClicked()
        {
            SetState(GameUIState.MainMenu);
        }

        private void UpdateStatusMessage(GameUIState state, string message)
        {
            switch (state)
            {
                case GameUIState.Matchmaking:
                    if (statusTitleText != null) statusTitleText.text = message;
                    break;
                case GameUIState.Disconnected:
                    if (disconnectReasonText != null) disconnectReasonText.text = message;
                    break;
                case GameUIState.RoundOver:
                    if (resultSubtitleText != null) resultSubtitleText.text = message;
                    break;
            }
        }

        private void ApplyStateImmediate(GameUIState state)
        {
            CurrentState = state;
            int activeIndex = (int)state;
            for (int i = 0; i < _allGroups.Length; i++)
            {
                CanvasGroup group = _allGroups[i];
                if (group == null) continue;
                bool show = (i == activeIndex);
                group.alpha = show ? 1f : 0f;
                group.interactable = show;
                group.blocksRaycasts = show;
                group.gameObject.SetActive(show);
            }
        }

        private void StartFade(int index, CanvasGroup group, bool show)
        {
            if (_fadeCoroutines[index] != null)
            {
                StopCoroutine(_fadeCoroutines[index]);
            }

            if (show && !group.gameObject.activeSelf)
            {
                group.alpha = 0f;
                group.gameObject.SetActive(true);
            }

            _fadeCoroutines[index] = StartCoroutine(FadeRoutine(index, group, show));
        }

        private IEnumerator FadeRoutine(int index, CanvasGroup group, bool show)
        {
            float startAlpha = group.alpha;
            float targetAlpha = show ? 1f : 0f;
            float duration = Mathf.Max(0.01f, fadeDuration);

            if (show)
            {
                group.interactable = true;
                group.blocksRaycasts = true;
            }
            else
            {
                group.interactable = false;
                group.blocksRaycasts = false;
            }

            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.unscaledDeltaTime;
                group.alpha = Mathf.Lerp(startAlpha, targetAlpha, elapsed / duration);
                yield return null;
            }

            group.alpha = targetAlpha;
            if (!show)
            {
                group.gameObject.SetActive(false);
            }

            _fadeCoroutines[index] = null;
        }

        private IEnumerator CountdownRoutine(int seconds, Action onComplete)
        {
            for (int remaining = seconds; remaining > 0; remaining--)
            {
                if (countdownText != null)
                {
                    countdownText.text = remaining.ToString();
                    StartCoroutine(PunchTransform(countdownText.rectTransform, 1.32f, 0.28f));
                }
                yield return new WaitForSecondsRealtime(1f);
            }

            if (countdownText != null)
            {
                countdownText.text = "GO!";
                countdownText.color = GameUITheme.Primary;
                StartCoroutine(PunchTransform(countdownText.rectTransform, 1.4f, 0.25f));
            }

            yield return new WaitForSecondsRealtime(0.45f);
            if (countdownText != null)
            {
                countdownText.color = GameUITheme.TextPrimary;
            }

            _countdownCoroutine = null;
            SetState(GameUIState.Playing);
            onComplete?.Invoke();
        }

        private static IEnumerator PunchTransform(RectTransform target, float peakScale, float duration)
        {
            if (target == null) yield break;
            float half = Mathf.Max(0.01f, duration * 0.5f);
            Vector3 baseScale = Vector3.one;
            Vector3 maxScale = Vector3.one * peakScale;

            float elapsed = 0f;
            while (elapsed < half)
            {
                elapsed += Time.unscaledDeltaTime;
                target.localScale = Vector3.Lerp(baseScale, maxScale, elapsed / half);
                yield return null;
            }

            elapsed = 0f;
            while (elapsed < half)
            {
                elapsed += Time.unscaledDeltaTime;
                target.localScale = Vector3.Lerp(maxScale, baseScale, elapsed / half);
                yield return null;
            }

            target.localScale = baseScale;
        }
    }
}
