using UnityEngine;

namespace Platformer.Mechanics
{
    /// <summary>
    /// This class animates all token instances in a scene.
    /// This allows a single update call to animate hundreds of sprite 
    /// animations.
    /// If the tokens property is empty, it will automatically find and load 
    /// all token instances in the scene at runtime.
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
            if (tokens == null || tokens.Length == 0) return;
            //if it's time for the next frame...
            if (Time.time - nextFrameTime > (1f / frameRate))
            {
                //update all tokens with the next animation frame.
                for (var i = 0; i < tokens.Length; i++)
                {
                    var token = tokens[i];
                    //if token is null, it has been disabled and is no longer animated.
                    if (token != null && token._renderer != null && token.sprites != null && token.sprites.Length > 0)
                    {
                        token._renderer.sprite = token.sprites[token.frame];
                        if (token.collected && token.frame == token.sprites.Length - 1)
                        {
                            token.gameObject.SetActive(false);
                            tokens[i] = null;
                        }
                        else
                        {
                            token.frame = (token.frame + 1) % token.sprites.Length;
                        }
                    }
                }
                //calculate the time of the next frame.
                nextFrameTime += 1f / frameRate;
            }
        }

    }
}