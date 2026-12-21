using Platformer.Mechanics;
using Platformer.UI;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Platformer.UI
{
    /// <summary>
    /// The MetaGameController is responsible for switching control between the high level
    /// contexts of the application, eg the Main Menu and Gameplay systems.
    /// </summary>
    public class MetaGameController : MonoBehaviour
    {
        /// <summary>
        /// The main UI object which used for the menu.
        /// </summary>
        public MainUIController mainMenu;

        /// <summary>
        /// A list of canvas objects which are used during gameplay (when the main ui is turned off)
        /// </summary>
        public Canvas[] gamePlayCanvasii;

        /// <summary>
        /// The game controller.
        /// </summary>
        public GameController gameController;

        bool showMainCanvas = false;

        void OnEnable()
        {
            _ToggleMainMenu(showMainCanvas);
        }

        /// <summary>
        /// Turn the main menu on or off.
        /// </summary>
        /// <param name="show"></param>
        public void ToggleMainMenu(bool show)
        {
            if (this.showMainCanvas != show)
            {
                _ToggleMainMenu(show);
            }
        }

        void _ToggleMainMenu(bool show)
        {
#if UNITY_SERVER
            return;
#else
            bool inNetworkSession = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            if (show)
            {
                if (!inNetworkSession) Time.timeScale = 0;
                if (mainMenu != null) mainMenu.gameObject.SetActive(true);
                if (gamePlayCanvasii != null)
                {
                    foreach (var i in gamePlayCanvasii) if (i != null) i.gameObject.SetActive(false);
                }
            }
            else
            {
                if (!inNetworkSession) Time.timeScale = 1;
                if (mainMenu != null) mainMenu.gameObject.SetActive(false);
                if (gamePlayCanvasii != null)
                {
                    foreach (var i in gamePlayCanvasii) if (i != null) i.gameObject.SetActive(true);
                }
            }
            this.showMainCanvas = show;
#endif
        }

        void Update()
        {
#if !UNITY_SERVER
            if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
            {
                ToggleMainMenu(show: !showMainCanvas);
            }
#endif
        }

    }
}
