using System.Text.Json;
using TizenHueSync.Panel;

internal static class PanelPreviewJson
{
    public static string Serialize(PanelScene scene)
    {
        return JsonSerializer.Serialize(new
        {
            width = 1280, height = 720, background = PanelScene.Background,
            note = "Layout preview using synthetic data; not a TV screenshot.",
            elements = scene.Elements,
        }, new JsonSerializerOptions { IncludeFields = true, WriteIndented = true });
    }
}
