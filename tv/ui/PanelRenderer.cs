using System;
using System.Collections.Generic;
using System.Globalization;
using Path = System.IO.Path;
using Tizen.Applications;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using TizenHueSync.Panel;

namespace HueSyncProbe.Ui
{
    internal sealed class PanelRenderer
    {
        private readonly Window _window;
        private readonly Dictionary<string, View> _views = new Dictionary<string, View>();
        private readonly Dictionary<string, PanelElement> _previous = new Dictionary<string, PanelElement>();
        private HashSet<string> _visible = new HashSet<string>();
        private readonly List<string> _order = new List<string>();
        private float _lastScale;

        public PanelRenderer(Window window)
        { _window = window; _window.BackgroundColor = Parse(PanelScene.Background); }

        public void Render(PanelScene scene)
        {
            Size2D screen = _window.WindowSize;
            float scale = Math.Min(screen.Width / 1280f, screen.Height / 720f);
            var visible = new HashSet<string>();
            bool orderChanged = _order.Count != scene.Elements.Count;
            for (int i = 0; !orderChanged && i < _order.Count; i++)
                orderChanged = _order[i] != scene.Elements[i].Id;
            if (orderChanged) _order.Clear();
            foreach (PanelElement item in scene.Elements)
            {
                visible.Add(item.Id);
                if (!_views.TryGetValue(item.Id, out View view))
                {
                    view = item.Text == null ? new View() : new TextLabel("")
                    {
                        Ellipsis = true,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    view.ParentOrigin = ParentOrigin.Center;
                    view.PivotPoint = PivotPoint.Center;
                    view.PositionUsesPivotPoint = true;
                    _views.Add(item.Id, view);
                    _window.Add(view);
                }
                if (!_previous.TryGetValue(item.Id, out PanelElement previous) || !item.SameAs(previous) || scale != _lastScale)
                {
                    view.Size2D = new Size2D(Math.Max(1, (int)(item.Width * scale)), Math.Max(1, (int)(item.Height * scale)));
                    view.Position2D = new Position2D((int)((item.X + item.Width / 2f - 640) * scale),
                        (int)((item.Y + item.Height / 2f - 360) * scale));
                    if (view is TextLabel label)
                    {
                        label.MultiLine = !item.SingleLine;
                        label.Text = item.Text;
                        // Fixed pixel geometry and type scale together. Do not
                        // let a device DPI setting resize text out of its box.
                        label.PixelSize = item.PointSize * (4f / 3f) * scale;
                        label.TextColor = Parse(item.Colour);
                        label.HorizontalAlignment = item.Right ? HorizontalAlignment.End : HorizontalAlignment.Begin;
                    }
                    else if (item.Radius > 0)
                        // API 5 has BackgroundImage but no View.CornerRadius.
                        // These small, bundled shapes use the same geometry as
                        // the shared scene and preserve the approved design.
                        view.BackgroundImage = Path.Combine(Application.Current.DirectoryInfo.Resource, "panel", item.ShapeFileName);
                    else view.BackgroundColor = Parse(item.Colour);
                    _previous[item.Id] = item;
                }
                if (!_visible.Contains(item.Id)) view.Show();
                // A newly visited page may create a background after a reused
                // label. Restore scene order so it cannot cover the old text.
                if (orderChanged) { view.RaiseToTop(); _order.Add(item.Id); }
            }
            foreach (string id in _visible) if (!visible.Contains(id)) _views[id].Hide();
            _visible = visible;
            _lastScale = scale;
        }

        private static Color Parse(string hex)
        {
            int rgb = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);
        }
    }
}
