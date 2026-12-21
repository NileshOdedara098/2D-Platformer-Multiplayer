using Unity.Netcode;
using UnityEngine;

namespace Platformer.Mechanics
{
    /// <summary>
    /// Animates all token instances in a single batched loop.
    /// Synchronizes idle spin frames via NetworkManager.ServerTime when online
    /// so every player sees coins shimmer in exact lockstep.
    /// </summary>
    public class TokenController : MonoBehaviour
    {
        [Tooltip("Frames per second at which tokens are animated.")]
        public float frameRate = 12;
        [Tooltip("Instances of tokens which are animated. If empty, token instances are found and loaded at runtime.")]
        public TokenInstance[] tokens;

        float nextFrameTime = 0;

        [ContextMenu("Find All Tokens")]
        void FindAllTokensInScene()
        {
            tokens = UnityEngine.Object.FindObjectsByType<TokenInstance>();
        }

        void Awake()
        {
            // If tokens are empty, find all instances.
            // If tokens are not empty, they've been added at editor time.
            if (tokens == null || tokens.Length == 0)
                FindAllTokensInScene();
            RegisterTokens(tokens);
#if UNITY_SERVER
            enabled = false;
#endif
        }

        /// <summary>
        /// Registers a batch of tokens (e.g. from procedural level generation) for single-loop animation.
        /// </summary>
        public void RegisterTokens(TokenInstance[] newTokens)
        {
            tokens = newTokens ?? new TokenInstance[0];
            for (var i = 0; i < tokens.Length; i++)
            {
                if (tokens[i] == null) continue;
                tokens[i].tokenIndex = i;
                tokens[i].controller = this;
                if (tokens[i]._renderer == null)
                    tokens[i]._renderer = tokens[i].GetComponent<SpriteRenderer>();
                if (tokens[i].sprites == null || tokens[i].sprites.Length == 0)
                    tokens[i].sprites = tokens[i].idleAnimation;
            }
            nextFrameTime = Time.time;
        }

        void Update()
        {
#if UNITY_SERVER
            return;
#else
            if (tokens == null || tokens.Length == 0 || frameRate <= 0.01f) return;

            bool useServerClock = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            double now = useServerClock ? NetworkManager.Singleton.ServerTime.Time : Time.time;

            if (Time.time - nextFrameTime >= (1f / frameRate))
            {
                int syncedIdleFrame = Mathf.FloorToInt((float)(now * frameRate));
                for (var i = 0; i < tokens.Length; i++)
                {
                    var token = tokens[i];
                    if (token == null || token._renderer == null || token.sprites == null || token.sprites.Length == 0)
                        continue;

                    if (token.collected)
                    {
                        int f = Mathf.Clamp(token.frame, 0, token.sprites.Length - 1);
                        token._renderer.sprite = token.sprites[f];
                        if (f >= token.sprites.Length - 1)
                        {
                            token.gameObject.SetActive(false);
                            tokens[i] = null;
                        }
                        else
                        {
                            token.frame = f + 1;
                        }
                    }
                    else
                    {
                        int f = useServerClock
                            ? Mathf.Abs(syncedIdleFrame) % token.sprites.Length
                            : token.frame % token.sprites.Length;
                        token.frame = (f + 1) % token.sprites.Length;
                        token._renderer.sprite = token.sprites[f];
                    }
                }
                nextFrameTime = Time.time;
            }
#endif
        }
    }
}