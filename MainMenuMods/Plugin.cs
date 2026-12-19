using Behaviour.UI;
using BepInEx;
using System;

namespace MainMenuMods
{
    [BepInPlugin(ModStore.ManagerGuid, "VG Mod Manager", "0.2.1")]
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

            _panel ??= ModsPanel.Create(menu, _report, ModStore.ForBepInEx(),
                AppDomain.CurrentDomain.GetData(ModStore.ReadyKey) is true,
                message => Logger.LogWarning(message));
            _panel?.UpdateLayout(!AlertPopup.IsOpen);
        }

        private void OnDestroy()
        {
            _capture?.Dispose();
            _panel?.Dispose();
        }
    }
}
