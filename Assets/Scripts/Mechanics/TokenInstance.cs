using Platformer.Gameplay;
using UnityEngine;
using static Platformer.Core.Simulation;


namespace Platformer.Mechanics
{
    /// <summary>
    /// This class contains the data required for implementing token collection mechanics.
    /// It does not perform animation of the token, this is handled in a batch by the 
    /// TokenController in the scene.
    /// </summary>
    [RequireComponent(typeof(Collider2D))]
    public class TokenInstance : MonoBehaviour
    {
        public AudioClip tokenCollectAudio;
        [Tooltip("If true, animation will start at a random position in the sequence.")]
        public bool randomAnimationStartTime = false;
        [Tooltip("List of frames that make up the animation.")]
        public Sprite[] idleAnimation, collectedAnimation;

        internal Sprite[] sprites = new Sprite[0];

        internal SpriteRenderer _renderer;

        //unique index which is assigned by the TokenController in a scene.
        internal int tokenIndex = -1;
        internal TokenController controller;
        //active frame in animation, updated by the controller.
        internal int frame = 0;
        internal bool collected = false;

        /// <summary>
        /// Optional networked hook invoked when the local player collects this token.
        /// Wired by LevelGenerator to broadcast collection via NetworkList.
        /// </summary>
        public System.Action<int> onCollectedCallback;

        void Awake()
        {
            _renderer = GetComponent<SpriteRenderer>();
            sprites = idleAnimation;
            if (randomAnimationStartTime && sprites != null && sprites.Length > 0)
                frame = Random.Range(0, sprites.Length);
        }

        void OnTriggerEnter2D(Collider2D other)
        {
            // Only execute OnPlayerEnter for the local player (or offline scenes where IsSpawned is false).
            var player = other.gameObject.GetComponent<PlayerController>();
            if (player != null && (!player.IsSpawned || player.IsLocalPlayer))
                OnPlayerEnter(player);
        }

        void OnPlayerEnter(PlayerController player)
        {
            if (collected) return;
            ApplyCollectedVisuals(playSound: true, player: player);
            onCollectedCallback?.Invoke(tokenIndex);
        }

        /// <summary>
        /// Applies pickup animation/state deterministically (called locally and from network sync).
        /// </summary>
        public void ApplyCollectedVisuals(bool playSound = true, PlayerController player = null)
        {
            if (collected) return;
            frame = 0;
            sprites = collectedAnimation != null && collectedAnimation.Length > 0 ? collectedAnimation : idleAnimation;
            collected = true;

#if UNITY_SERVER
            gameObject.SetActive(false);
#else
            if (controller == null)
            {
                gameObject.SetActive(false);
            }

            if (playSound && tokenCollectAudio != null)
            {
                var ev = Schedule<PlayerTokenCollision>();
                ev.token = this;
                ev.player = player;
            }
#endif
        }
    }
}