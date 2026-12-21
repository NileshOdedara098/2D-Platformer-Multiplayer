using UnityEngine;

namespace Platformer.View
{
    /// <summary>
    /// Used to move a transform relative to the main camera position with a scale factor applied.
    /// Preserves the layer's initial world position offset and safely re-acquires Camera.main
    /// during additive scene transitions or standalone scene testing.
    /// </summary>
    public class ParallaxLayer : MonoBehaviour
    {
        /// <summary>
        /// Movement of the layer is scaled by this value relative to camera displacement.
        /// </summary>
        public Vector3 movementScale = Vector3.one;

        [Tooltip("Preserve the GameObject's initial world position instead of snapping to (0,0,0) on frame 1.")]
        public bool preserveInitialOffset = true;

        private Transform _camera;
        private Vector3 _initialPosition;
        private Vector3 _initialCameraPosition;
        private bool _hasBaseline;

        void Awake()
        {
#if UNITY_SERVER
            enabled = false;
            return;
#else
            _initialPosition = transform.position;
            TryResolveCamera();
#endif
        }

        void OnEnable()
        {
#if !UNITY_SERVER
            if (!_hasBaseline)
            {
                _initialPosition = transform.position;
                TryResolveCamera();
            }
#endif
        }

        void LateUpdate()
        {
#if !UNITY_SERVER
            if (_camera == null)
            {
                if (!TryResolveCamera()) return;
            }

            if (preserveInitialOffset)
            {
                Vector3 cameraDelta = _camera.position - _initialCameraPosition;
                Vector3 scaledDelta = Vector3.Scale(cameraDelta, movementScale);
                transform.position = new Vector3(
                    _initialPosition.x + scaledDelta.x,
                    _initialPosition.y + scaledDelta.y,
                    _initialPosition.z);
            }
            else
            {
                transform.position = Vector3.Scale(_camera.position, movementScale);
            }
#endif
        }

        /// <summary>
        /// Re-captures the current transform and camera positions as the parallax origin.
        /// </summary>
        public void ResetBaseline()
        {
            _initialPosition = transform.position;
            _hasBaseline = false;
            TryResolveCamera();
        }

        private bool TryResolveCamera()
        {
            Camera mainCam = Camera.main;
            if (mainCam == null) return false;

            _camera = mainCam.transform;
            _initialCameraPosition = _camera.position;
            _hasBaseline = true;
            return true;
        }
    }
}
