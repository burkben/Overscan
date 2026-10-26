#if RENDERER_SANDBOX
using Tizen.NUI;

namespace HueSyncProbe.Ui
{
    // Explicit development build only; never sends AppControl or pairs a bridge.
    internal sealed class PanelSandboxApp : NUIApplication
    {
        private PanelRenderer _renderer;
        private int _variant;
        protected override void OnCreate()
        {
            base.OnCreate();
            PanelRenderer.RegisterFonts();
            _renderer = new PanelRenderer(Window.Instance);
            Window.Instance.KeyEvent += (sender, e) =>
            {
                if (e.Key.State != Key.StateType.Down) return;
                switch (e.Key.KeyPressedName)
                {
                    case "XF86Back": case "Escape": case "BackSpace": Exit(); return;
                    case "Left": case "Right": case "Up": case "Down":
                        _variant = (_variant + 1) % 3;
                        _renderer.Render(PanelSandbox.Create(_variant));
                        break;
                }
            };
            _renderer.Render(PanelSandbox.Create());
        }
    }
}
#endif
