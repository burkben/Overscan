using System;
using System.Linq;
using System.Text.Json;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PanelElementTests
    {
        [Theory]
        [InlineData("000000", 0, 0, 0, 255)]
        [InlineData("FFFFFF", 255, 255, 255, 255)]
        [InlineData("ffC978", 255, 201, 120, 255)]
        [InlineData("A9CEFF80", 169, 206, 255, 128)]
        [InlineData("12345600", 18, 52, 86, 0)]
        public void ParsesRgbAndTrailingAlpha(string hex, int red, int green, int blue, int alpha)
        {
            var colour = PanelColour.Parse(hex);
            Assert.Equal(red, colour.Red); Assert.Equal(green, colour.Green);
            Assert.Equal(blue, colour.Blue); Assert.Equal(alpha, colour.Alpha);
        }

        [Theory]
        [InlineData(null)] [InlineData("")] [InlineData("FFF")] [InlineData("FFFFFFF")]
        [InlineData("#FFFFFF")] [InlineData("0xFFFFFF")] [InlineData("FFFFFF ")]
        [InlineData(" FFFFF")] [InlineData("GG0000")] [InlineData("-FFFFF")]
        public void RejectsInvalidColours(string hex)
        { Assert.Throws<FormatException>(() => PanelColour.Parse(hex)); }

        [Fact]
        public void DefaultsPreserveLegacySceneAndShapeNames()
        {
            var element = new PanelElement { Colour = "F1F4EB", Width = 84, Height = 84, Radius = 42 };
            Assert.Equal(PanelElementKind.Rect, element.Kind);
            Assert.Equal("F1F4EB-84x84-r42.png", element.ShapeFileName);
            Assert.Equal(1, element.Opacity);
            Assert.Equal(PanelFont.System, element.Font);
            Assert.Equal(400, element.Weight);
            Assert.Equal(PanelMotion.None, element.Motion);
            element.Text = "";
            Assert.Equal(PanelElementKind.Text, element.Kind);
            element.Kind = PanelElementKind.Image;
            Assert.Equal(PanelElementKind.Image, element.Kind);
        }

        [Fact]
        public void SameAsInvalidatesEveryPublicField()
        {
            // Reflect the contract so adding a field without updating SameAs fails.
            var original = new PanelElement();
            Assert.True(original.SameAs(new PanelElement()));
            Assert.False(original.SameAs(null));
            foreach (var field in typeof(PanelElement).GetFields())
            {
                var changed = new PanelElement();
                object value;
                if (field.FieldType == typeof(string)) value = "changed";
                else if (field.FieldType == typeof(int)) value = (int)field.GetValue(original) + 1;
                else if (field.FieldType == typeof(float)) value = (float)field.GetValue(original) + 0.25f;
                else if (field.FieldType == typeof(bool)) value = true;
                else if (field.FieldType.IsEnum) value = Enum.ToObject(field.FieldType, 1);
                else if (field.FieldType == typeof(PanelImageBorder)) value = new PanelImageBorder { Left = 1 };
                else throw new Exception("Add a SameAs case for " + field.Name);
                field.SetValue(changed, value);
                Assert.False(original.SameAs(changed), field.Name);
                Assert.False(changed.SameAs(original), field.Name);
            }
            Assert.False(original.SameAs(new PanelElement { Kind = PanelElementKind.Image }));
            foreach (var field in typeof(PanelImageBorder).GetFields())
            {
                object border = new PanelImageBorder();
                field.SetValue(border, 2);
                Assert.False(original.SameAs(new PanelElement { Border = (PanelImageBorder)border }), field.Name);
            }
        }

        [Fact]
        public void HelpersPreserveGeometryAndComposeAlpha()
        {
            var scene = new PanelScene();
            scene.Rect("alpha", 1, 2, 3, 4, "FFFFFF80", alpha: 0.5f);
            scene.Circle("circle", 5, 6, 84, "F1F4EB");
            scene.Image("image", "example.png", 7, 8, 9, 10, "FFC978", 0.25f);
            scene.Text("text", "Hello", 11, 12, 13, 14, 20, "FFFFFF", font: PanelFont.Mono, weight: 600);
            Assert.Equal("FFFFFF40", scene.Elements[0].Colour);
            Assert.Equal(42, scene.Elements[1].Radius);
            Assert.Equal(84, scene.Elements[1].Width);
            Assert.Equal(84, scene.Elements[1].Height);
            Assert.Equal(PanelElementKind.Image, scene.Elements[2].Kind);
            Assert.Equal(0.25f, scene.Elements[2].Opacity);
            Assert.Equal(PanelFont.Mono, scene.Elements[3].Font);
            Assert.Equal(600, scene.Elements[3].Weight);
            Assert.Throws<ArgumentOutOfRangeException>(() => PanelColour.WithAlpha("FFFFFF", float.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => PanelColour.WithAlpha("FFFFFF", -0.1f));
            Assert.Throws<ArgumentOutOfRangeException>(() => PanelColour.WithAlpha("FFFFFF", 1.1f));
        }

        [Theory]
        [InlineData(null)] [InlineData("")] [InlineData("../image.png")]
        [InlineData("/image.png")] [InlineData("folder\\image.png")] [InlineData("https:example.png")]
        public void AssetsStayInsideThePanelResourceDirectory(string asset)
        { Assert.Throws<ArgumentException>(() => PanelElement.AssetFileName(asset)); }

        [Fact]
        public void PreviewExportsTheNewContractAndAllSandboxFamiliesAndWeights()
        {
            using var json = JsonDocument.Parse(PanelPreviewJson.Serialize(PanelSandbox.Create()));
            var elements = json.RootElement.GetProperty("elements").EnumerateArray().ToArray();
            foreach (var element in elements)
                foreach (var field in new[] { "Kind", "Opacity", "Asset", "Tint", "Border", "Font", "Weight", "Motion" })
                    Assert.True(element.TryGetProperty(field, out _), field);
            var tint = elements.Single(e => e.GetProperty("Id").GetString() == "tint");
            Assert.Equal((int)PanelElementKind.Image, tint.GetProperty("Kind").GetInt32());
            Assert.Equal("FFC97880", tint.GetProperty("Tint").GetString());
            Assert.Equal(0.75f, tint.GetProperty("Opacity").GetSingle());
            var patch = elements.Single(e => e.GetProperty("Id").GetString() == "patch");
            foreach (var edge in new[] { "Left", "Right", "Bottom", "Top" })
                Assert.Equal(36, patch.GetProperty("Border").GetProperty(edge).GetInt32());
            foreach (PanelFont font in Enum.GetValues(typeof(PanelFont)))
                foreach (int weight in new[] { 400, 500, 600 })
                    Assert.Contains(elements, e => e.GetProperty("Id").GetString().StartsWith("font-")
                        && e.GetProperty("Font").GetInt32() == (int)font && e.GetProperty("Weight").GetInt32() == weight);
            Assert.Equal(new[] { PanelElementKind.Text, PanelElementKind.Rect, PanelElementKind.Image },
                Enumerable.Range(0, 3).Select(i => PanelSandbox.Create(i).Elements.Single(e => e.Id == "reuse").Kind));
        }
    }
}
