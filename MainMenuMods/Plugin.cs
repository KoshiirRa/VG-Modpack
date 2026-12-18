using Behaviour.UI;
using BepInEx;

namespace MainMenuMods
{
    [BepInPlugin("com.koshiirra.vanguardgalaxy.mainmenumods", "Main Menu Mods", "0.1.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private StartupCapture _capture;
        private StartupReport _report;
        private MainMenuUI _menu;
        private ModsPanel _panel;

        private void Awake() => _capture = new StartupCapture(Logger);

        // Unity Start runs after the synchronous chainloader has loaded all plugins.
        private void Start() => _report = _capture.Finish();

        private void LateUpdate()
        {
            var menu = MainMenuUI.instance;
            if (_report == null)
                return;

            if (!menu || menu != _menu)
            {
                _panel?.Dispose();
                _panel = null;
                _menu = menu;
            }

            if (!menu || !menu.isActiveAndEnabled)
            {
                _panel?.Hide();
                return;
            }

            _panel ??= ModsPanel.Create(menu, _report);
            _panel?.UpdateLayout(!AlertPopup.IsOpen);
        }

        private void OnDestroy()
        {
            _capture?.Dispose();
            _panel?.Dispose();
        }
    }
}
