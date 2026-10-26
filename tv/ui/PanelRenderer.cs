using System;
using System.Collections.Generic;
using System.IO;
using Path = System.IO.Path;
using Tizen.Applications;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using TizenHueSync.Panel;

namespace HueSyncProbe.Ui
{
    internal sealed class PanelRenderer : IDisposable
    {
        private readonly Window _window;
        private readonly Dictionary<string, View> _views = new Dictionary<string, View>();
        private readonly Dictionary<string, PanelElement> _previous = new Dictionary<string, PanelElement>();
        private HashSet<string> _visible = new HashSet<string>();
        private readonly List<string> _order = new List<string>();
        private float _lastScale;
        private static bool _fontsChecked;
        // Single switch for the low-motion device comparison.
        internal const bool MotionEnabled = true;
        private bool _motionActive = true, _motionFailed;
        private string _pageKey;
        private sealed class Crossfade { public ImageView Old; public Animation Animation; }
        private readonly Dictionary<string, Crossfade> _crossfades = new Dictionary<string, Crossfade>();
        private void EndCrossfade(string id)
        {
            if (!_crossfades.TryGetValue(id, out Crossfade fade)) return;
            fade.Animation.Stop(); fade.Animation.Dispose(); _window.Remove(fade.Old); fade.Old.Dispose();
            _crossfades.Remove(id);
        }
        private void FadeSpill(ImageView view, PanelElement item, PanelElement previous, float scale)
        {
            if (!MotionEnabled || !_motionActive || _motionFailed || previous == null || previous.Tint == item.Tint
                || item.Motion != PanelMotion.None || !item.Id.StartsWith("spill-", StringComparison.Ordinal)) return;
            EndCrossfade(item.Id);
            ImageView old = null; Animation animation = null;
            try
            {
                old = new ImageView { ParentOrigin = ParentOrigin.Center, PivotPoint = PivotPoint.Center, PositionUsesPivotPoint = true,
                    Size2D = view.Size2D, Position2D = view.Position2D, Scale = new Vector3(scale, scale, 1), Opacity = previous.Opacity };
                RenderImage(old, previous); _window.Add(old); old.Show();
                view.Opacity = 0;
                animation = new Animation(600) { EndAction = Animation.EndActions.StopFinal };
                using (var linear = new AlphaFunction(AlphaFunction.BuiltinFunctions.Linear))
                { animation.AnimateTo(old, "Opacity", 0f, linear); animation.AnimateTo(view, "Opacity", item.Opacity, linear); }
                _crossfades[item.Id] = new Crossfade { Old = old, Animation = animation }; animation.Play();
            }
            catch (Exception ex)
            {
                _crossfades.Remove(item.Id); animation?.Dispose();
                if (old != null) { _window.Remove(old); old.Dispose(); }
                _motionFailed = true; StopAnimations(); view.Opacity = item.Opacity;
                Tizen.Log.Info("TizenHueSync", "Panel crossfade unavailable (" + ex.GetType().Name + "); using static design.");
            }
        }

        private readonly Dictionary<string, Animation> _animations = new Dictionary<string, Animation>();
        public void PauseMotion() { _motionActive = false; StopAnimations(); LogMotion("paused"); }
        private void LogMotion(string reason)
        { Tizen.Log.Debug("TizenHueSync", "Panel motion " + reason + ": loops=" + _animations.Count + " fades=" + _crossfades.Count); }
        public void ResumeMotion() { _motionActive = true; }
        private void StopAnimation(string id)
        {
            if (_animations.TryGetValue(id, out Animation animation))
            { animation.Stop(); animation.Dispose(); _animations.Remove(id); }
        }
        private void StopAnimations()
        {
            foreach (var animation in _animations.Values) { animation.Stop(); animation.Dispose(); }
            _animations.Clear();
            foreach (string id in new List<string>(_crossfades.Keys)) EndCrossfade(id);
            foreach (var id in _visible) ResetMotion(_views[id], _previous[id]);
        }
        private void ResetMotion(View view, PanelElement item)
        {
            view.Opacity = item.Opacity;
            float scale = item.Kind == PanelElementKind.Image ? _lastScale : 1;
            view.Scale = new Vector3(scale, scale, 1);
            view.Orientation = new Rotation();
        }
        public void Dispose()
        {
            PauseMotion();
            foreach (var view in _views.Values) { _window.Remove(view); view.Dispose(); }
            _views.Clear(); _previous.Clear(); _visible.Clear();
        }
        private void StartMotion(View view, PanelElement item, float scale)
        {
            if (!MotionEnabled || !_motionActive || _motionFailed || item.Motion == PanelMotion.None || _animations.ContainsKey(item.Id)) return;
            Animation animation = null;
            try
            {
                int duration = PanelMotionTiming.Duration(item.Motion);
                animation = new Animation(duration) { Looping = true };
                using (var ease = new AlphaFunction(AlphaFunction.BuiltinFunctions.EaseInOutSine))
                using (var linear = new AlphaFunction(AlphaFunction.BuiltinFunctions.Linear))
                using (var keys = new KeyFrames())
                {
                    if (item.Motion == PanelMotion.Spin || item.Motion == PanelMotion.Sweep)
                    {
                        // Four quarter-turns avoid interpolating 0 and 360 as
                        // the same quaternion (which produces no rotation).
                        for (int i = 0; i <= 4; i++)
                            keys.Add(i / 4f, new Rotation(new Radian((float)(Math.PI * i / 2)), new Vector3(0, 0, 1)));
                        animation.AnimateBetween(view, "Orientation", keys, Animation.Interpolation.Linear, linear);
                    }
                    else if (item.Motion == PanelMotion.Sway)
                    {
                        keys.Add(0f, new Rotation(new Radian(-.021f), new Vector3(0, 0, 1)));
                        keys.Add(.5f, new Rotation(new Radian(.021f), new Vector3(0, 0, 1)));
                        keys.Add(1f, new Rotation(new Radian(-.021f), new Vector3(0, 0, 1)));
                        animation.AnimateBetween(view, "Orientation", keys, Animation.Interpolation.Linear, ease);
                    }
                    else
                    {
                        bool ripple = item.Motion == PanelMotion.Ripple || item.Motion == PanelMotion.RippleFast;
                        float low = item.Motion == PanelMotion.Ignite ? .18f : item.Motion == PanelMotion.Led ? .45f
                            : item.Motion == PanelMotion.Blink ? .25f : item.Motion == PanelMotion.Caret ? .2f
                            : item.Motion == PanelMotion.Pulse ? .45f : .55f;
                        if (ripple || item.Motion == PanelMotion.Restore)
                        { keys.Add(0f, item.Opacity); keys.Add(1f, 0f); }
                        else if (item.Motion == PanelMotion.Breathe)
                        { keys.Add(0f, .22f); keys.Add(.5f, .50f); keys.Add(1f, .22f); }
                        else if (item.Motion == PanelMotion.Dim)
                        { keys.Add(0f, .34f); keys.Add(1f, .14f); }
                        else if (item.Motion == PanelMotion.Press)
                        { keys.Add(0f, item.Opacity); keys.Add(1f, item.Opacity); }
                        else
                        { keys.Add(0f, item.Opacity * low); keys.Add(.5f, item.Opacity); keys.Add(1f, item.Opacity * low); }
                        if (ripple || item.Motion == PanelMotion.Ignite || item.Motion == PanelMotion.Press)
                        {
                            using (var sizes = new KeyFrames())
                            {
                                if (item.Motion == PanelMotion.Press)
                                {
                                    sizes.Add(0f, new Vector3(scale, scale, 1));
                                    sizes.Add(.7f, new Vector3(scale, scale, 1));
                                    sizes.Add(.8f, new Vector3(scale * .92f, scale * .92f, 1));
                                    sizes.Add(1f, new Vector3(scale, scale, 1));
                                }
                                else
                                {
                                    sizes.Add(0f, new Vector3(scale * .7f, scale * .7f, 1));
                                    sizes.Add(ripple ? 1f : .5f, new Vector3(scale * (ripple ? 2.1f : 1f), scale * (ripple ? 2.1f : 1f), 1));
                                    if (!ripple) sizes.Add(1f, new Vector3(scale * .7f, scale * .7f, 1));
                                }
                                animation.AnimateBetween(view, "Scale", sizes, Animation.Interpolation.Linear, linear);
                            }
                        }
                        animation.AnimateBetween(view, "Opacity", keys, Animation.Interpolation.Linear, ease);
                    }
                }
                _animations.Add(item.Id, animation);
                animation.PlayAfter(item.MotionDelay);
            }
            catch (Exception ex)
            {
                _animations.Remove(item.Id); animation?.Dispose(); _motionFailed = true; StopAnimations();
                Tizen.Log.Info("TizenHueSync", "Panel motion unavailable (" + ex.GetType().Name + "); using static design.");
            }
        }

        internal static void RegisterFonts()
        {
            if (_fontsChecked) return;
            _fontsChecked = true;
            try
            {
                string directory = Path.Combine(Application.Current.DirectoryInfo.Resource, "fonts");
                if (!Directory.Exists(directory) || Directory.GetFiles(directory, "*.ttf").Length == 0) return;
                if (!FontClient.Instance.AddCustomFontDirectory(directory))
                    Tizen.Log.Info("TizenHueSync", "Panel fonts unavailable; using system fallback.");
            }
            catch (Exception ex)
            {
                Tizen.Log.Info("TizenHueSync", "Panel font registration failed (" + ex.GetType().Name + "); using system fallback.");
            }
        }

        public PanelRenderer(Window window)
        { _window = window; _window.BackgroundColor = Parse(PanelScene.Background); }

        public void Render(PanelScene scene)
        {
            foreach (string id in new List<string>(_crossfades.Keys))
                if (_crossfades[id].Animation.State == Animation.States.Stopped) EndCrossfade(id);
            bool pageChanged = _pageKey != scene.PageKey;
            if (pageChanged) { StopAnimations(); LogMotion("page cleared"); _pageKey = scene.PageKey; }
            Size2D screen = _window.WindowSize;
            float scale = Math.Min(screen.Width / 1280f, screen.Height / 720f);
            var visible = new HashSet<string>();
            bool orderChanged = _order.Count != scene.Elements.Count;
            for (int i = 0; !orderChanged && i < _order.Count; i++)
            {
                var element = scene.Elements[i];
                orderChanged = _order[i] != element.Id
                    || (_previous.TryGetValue(element.Id, out PanelElement old) && old.Kind != element.Kind);
            }
            if (orderChanged) _order.Clear();
            foreach (PanelElement item in scene.Elements)
            {
                visible.Add(item.Id);
                _views.TryGetValue(item.Id, out View view);
                _previous.TryGetValue(item.Id, out PanelElement previous);
                if (view != null && previous.Kind != item.Kind)
                {
                    StopAnimation(item.Id);
                    _window.Remove(view);
                    view.Dispose();
                    _views.Remove(item.Id);
                    view = null;
                    previous = null;
                }
                bool created = view == null;
                if (created)
                {
                    view = item.Kind == PanelElementKind.Image ? new ImageView()
                        : item.Kind == PanelElementKind.Rect ? new View() : new TextLabel("")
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
                if (!item.SameAs(previous) || scale != _lastScale)
                {
                    StopAnimation(item.Id);
                    ResetMotion(view, item);
                    view.Opacity = item.Opacity;
                    // Scale images as a whole so NPatch source-pixel borders
                    // grow with the 1280x720 scene rather than staying tiny on
                    // a larger window. Keep the existing label/rect geometry.
                    float sizeScale = item.Kind == PanelElementKind.Image ? 1 : scale;
                    view.Size2D = new Size2D(Math.Max(1, (int)(item.Width * sizeScale)), Math.Max(1, (int)(item.Height * sizeScale)));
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
                        if (item.Font != PanelFont.System || item.Weight != 400
                            || (previous != null && (previous.Font != PanelFont.System || previous.Weight != 400)))
                        {
                            label.FontFamily = item.Font == PanelFont.Display ? "Sora"
                                : item.Font == PanelFont.Body ? "Instrument Sans"
                                : item.Font == PanelFont.Mono ? "JetBrains Mono" : "";
                            using (var style = new PropertyMap())
                            {
                                style.Add("weight", new PropertyValue(item.Weight == 600 ? "demibold" : item.Weight == 500 ? "medium" : "normal"));
                                label.FontStyle = style;
                            }
                        }
                    }
                    else if (view is ImageView image)
                    {
                        image.Scale = new Vector3(scale, scale, 1);
                        RenderImage(image, item);
                        FadeSpill(image, item, previous, scale);
                    }
                    else if (item.Radius > 0)
                        // API 5 has BackgroundImage but no View.CornerRadius.
                        // These small, bundled shapes use the same geometry as
                        // the shared scene and preserve the approved design.
                        view.BackgroundImage = Path.Combine(Application.Current.DirectoryInfo.Resource, "panel", item.ShapeFileName);
                    else view.BackgroundColor = Parse(item.Colour);
                    _previous[item.Id] = item;
                }
                if (created || !_visible.Contains(item.Id)) view.Show();
                StartMotion(view, item, scale);
                // A newly visited page may create a background after a reused
                // label. Restore scene order so it cannot cover the old text.
                if (orderChanged) { view.RaiseToTop(); _order.Add(item.Id); }
            }
            // API 5 documents LowerBelow but does not expose it publicly.
            // Restore paint order explicitly while temporary spill layers exist.
            if (_crossfades.Count > 0)
                foreach (var item in scene.Elements)
                {
                    if (_crossfades.TryGetValue(item.Id, out Crossfade fade)) fade.Old.RaiseToTop();
                    _views[item.Id].RaiseToTop();
                }
            foreach (string id in _visible) if (!visible.Contains(id)) { StopAnimation(id); EndCrossfade(id); ResetMotion(_views[id], _previous[id]); _views[id].Hide(); }
            _visible = visible;
            _lastScale = scale;
            if (pageChanged) LogMotion("page active");
        }

        private static Color Parse(string hex)
        {
            var colour = PanelColour.Parse(hex);
            return new Color(colour.Red / 255f, colour.Green / 255f, colour.Blue / 255f, colour.Alpha / 255f);
        }

        private static void RenderImage(ImageView image, PanelElement item)
        {
            string url = Path.Combine(Application.Current.DirectoryInfo.Resource, "panel", PanelElement.AssetFileName(item.Asset));
            image.ResourceUrl = url;
            using (var map = new PropertyMap())
            {
                bool patch = !item.Border.SameAs(default(PanelImageBorder));
                map.Add(Visual.Property.Type, new PropertyValue((int)(patch ? Visual.Type.NPatch : Visual.Type.Image)));
                map.Add(ImageVisualProperty.URL, new PropertyValue(url));
                if (patch)
                {
                    // API 5's ImageView.Border disables the Image setter. Keep
                    // border and tint together in the NPatch visual map instead.
                    using (var border = new Rectangle(item.Border.Left, item.Border.Right, item.Border.Bottom, item.Border.Top))
                        map.Add(NpatchImageVisualProperty.Border, new PropertyValue(border));
                }
                map.Add(Visual.Property.VisualFittingMode, new PropertyValue((int)VisualFittingModeType.Fill));
                var tint = PanelColour.Parse(item.Tint ?? "FFFFFF");
                using (var mix = new Vector4(tint.Red / 255f, tint.Green / 255f, tint.Blue / 255f, tint.Alpha / 255f))
                    map.Add(Visual.Property.MixColor, new PropertyValue(mix));
                // Null Tint leaves a pre-tinted asset unchanged, a fallback if tints fail.
                image.Image = map;
            }
        }
    }
}
