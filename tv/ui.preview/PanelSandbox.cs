using TizenHueSync.Panel;

// Development-only scene. The normal TV build does not compile this file.
internal static class PanelSandbox
{
    public static PanelScene Create(int variant = 0)
    {
        var scene = new PanelScene();
        scene.Text("title", "Overscan renderer sandbox", 72, 36, 1136, 54, 28, PanelScene.Ink, singleLine: true);
        scene.Text("note", "Synthetic data · ARROWS change the reuse sample · BACK exits", 74, 96, 1130, 38, 16, PanelScene.Muted);
        scene.Rect("alpha-base", 72, 180, 184, 100, "FFFFFF");
        scene.Rect("alpha", 96, 200, 184, 100, "FF4F9A", alpha: 0.5f);
        scene.Elements[scene.Elements.Count - 1].Opacity = 0.5f;
        scene.Circle("circle", 324, 188, 84, "F1F4EB");
        const string image = "F1F4EB-84x84-r42.png";
        scene.Image("image", image, 468, 188, 140, 84);
        scene.Image("tint", image, 664, 188, 140, 84, "FFC97880", 0.75f);
        scene.Image("patch", "D2ED8C-544x82-r12.png", 900, 188, 236, 84, "A9CEFF", 0.8f,
            new PanelImageBorder(36, 36, 36, 36));
        string[] captions = { "Alpha × opacity", "Circle", "Image (stretched)", "Tint × opacity", "NPatch + tint" };
        int[] positions = { 72, 316, 468, 664, 900 };
        for (int i = 0; i < captions.Length; i++)
            scene.Text("caption-" + i, captions[i], positions[i], 316, 240, 36, 16, PanelScene.Ink);
        var families = new[] { PanelFont.System, PanelFont.Display, PanelFont.Body, PanelFont.Mono };
        for (int i = 0; i < families.Length; i++)
            for (int j = 0; j < 3; j++)
                scene.Text("font-" + i + "-" + j, families[i] + " " + (400 + j * 100),
                    72 + i * 288, 396 + j * 52, 272, 48, 20, PanelScene.Ink,
                    singleLine: true, font: families[i], weight: 400 + j * 100);
        scene.Text("reuse-label", "Reused ID: text / rectangle / image", 72, 580, 650, 42, 18, PanelScene.Muted);
        if (variant == 0) scene.Text("reuse", "Overscan", 800, 572, 336, 64, 24, PanelScene.Ink);
        else if (variant == 1) scene.Rect("reuse", 800, 572, 336, 64, "FFC97880");
        else scene.Image("reuse", image, 800, 572, 336, 64);
        return scene;
    }
}
