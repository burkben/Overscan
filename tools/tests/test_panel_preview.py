"""Pixel and resource-contract checks for the laptop panel renderer."""
import tempfile
import unittest
from pathlib import Path

from PIL import Image
from tools.render_panel_preview import colour, font_file, image_element, render_scene, stretch_image


class PanelPreviewTests(unittest.TestCase):
    def test_alpha_and_opacity_blend_in_paint_order(self):
        scene = {"width": 4, "height": 4, "background": "0000FF", "elements": [
            {"Kind": 0, "X": 0, "Y": 0, "Width": 4, "Height": 4,
             "Colour": "FF000080", "Opacity": 0.5},
        ]}
        image, clipped = render_scene(scene, None)
        self.assertEqual(image.getpixel((1, 1)), (64, 0, 191))
        self.assertEqual(clipped, [])

    def test_circle_corners_remain_transparent(self):
        scene = {"width": 20, "height": 20, "background": "000000", "elements": [
            {"Kind": "Rect", "X": 0, "Y": 0, "Width": 20, "Height": 20,
             "Radius": 10, "Colour": "FFFFFF80"},
        ]}
        image, _ = render_scene(scene, None)
        self.assertEqual(image.getpixel((0, 0)), (0, 0, 0))
        self.assertEqual(image.getpixel((10, 10)), (128, 128, 128))

    def test_source_alpha_tint_alpha_and_opacity_multiply(self):
        with tempfile.TemporaryDirectory() as directory:
            resources = Path(directory)
            Image.new("RGBA", (2, 2), (255, 255, 255, 128)).save(resources / "image.png")
            element = {"Asset": "image.png", "Width": 4, "Height": 2, "Tint": "80FF0080", "Opacity": 0.5}
            image = image_element(element, resources)
            self.assertEqual(image.size, (4, 2))
            self.assertEqual(image.getpixel((0, 0)), (128, 255, 0, 32))
            element.update(Tint=None, Opacity=1)
            self.assertEqual(image_element(element, resources).getpixel((0, 0)), (255, 255, 255, 128))
            for asset in ("../image.png", "/image.png", "folder\\image.png", "https:image.png"):
                with self.subTest(asset=asset), self.assertRaises(ValueError):
                    image_element(dict(element, Asset=asset), resources)

    def test_npatch_keeps_corners_and_stretches_centre(self):
        source = Image.new("RGBA", (5, 5), (255, 255, 255, 128))
        for position, value in [((0, 0), (255, 0, 0, 255)), ((4, 0), (0, 255, 0, 255)),
                                ((0, 4), (0, 0, 255, 255)), ((4, 4), (255, 0, 255, 255))]:
            source.putpixel(position, value)
        result = stretch_image(source, (9, 7), dict(Left=1, Right=1, Top=1, Bottom=1))
        for original, target in [((0, 0), (0, 0)), ((4, 0), (8, 0)), ((0, 4), (0, 6)), ((4, 4), (8, 6))]:
            self.assertEqual(source.getpixel(original), result.getpixel(target))
        self.assertEqual(result.getpixel((4, 3)), (255, 255, 255, 128))
        with self.assertRaises(ValueError):
            stretch_image(source, (9, 7), dict(Left=3, Right=3))

    def test_family_weight_selection_and_missing_font_fallback(self):
        with tempfile.TemporaryDirectory() as directory:
            fonts = Path(directory)
            selected = fonts / "InstrumentSans-SemiBold.ttf"
            selected.touch()
            fallback = fonts / "system.ttc"
            self.assertEqual(font_file(dict(Font=2, Weight=600), fallback, fonts), selected)
            self.assertEqual(font_file(dict(Font="Body", Weight=600), fallback, fonts), selected)
            self.assertEqual(font_file(dict(Font=2, Weight=500), fallback, fonts), fallback)
            self.assertEqual(font_file(dict(Font=0, Weight=600), fallback, fonts), fallback)

    def test_exported_shape_keeps_colour_alpha_separate_from_view_opacity(self):
        with tempfile.TemporaryDirectory() as directory:
            assets = Path(directory)
            element = {"Kind": 0, "X": 0, "Y": 0, "Width": 20, "Height": 20, "Radius": 10,
                       "Colour": "FFFFFF80", "Opacity": 0.5, "ShapeFileName": "FFFFFF80-20x20-r10.png"}
            scene = {"width": 20, "height": 20, "background": "000000", "elements": [element]}
            image, _ = render_scene(scene, None, assets=assets)
            self.assertEqual(image.getpixel((10, 10)), (64, 64, 64))
            with Image.open(assets / element["ShapeFileName"]) as shape:
                self.assertEqual(shape.size, (60, 60))
                self.assertEqual(shape.getpixel((30, 30)), (255, 255, 255, 128))

    def test_offscreen_image_is_clipped_and_composited(self):
        with tempfile.TemporaryDirectory() as directory:
            resources = Path(directory)
            Image.new("RGBA", (2, 2), (255, 255, 255, 128)).save(resources / "image.png")
            scene = {"width": 4, "height": 4, "background": "000000", "elements": [
                {"Kind": 2, "Asset": "image.png", "X": -1, "Y": -1, "Width": 2, "Height": 2},
            ]}
            image, _ = render_scene(scene, None, resources=resources)
            self.assertEqual(image.getpixel((0, 0)), (128, 128, 128))
            self.assertEqual(image.getpixel((1, 1)), (0, 0, 0))

    def test_strict_colour_contract(self):
        self.assertEqual(colour("ffc978"), (255, 201, 120, 255))
        self.assertEqual(colour("A9CEFF80"), (169, 206, 255, 128))
        for value in (None, "", "FFF", "FFFFFFF", "#FFFFFF", "0xFFFFFF", " FFFFF", "FFFFFF ", "GG0000"):
            with self.subTest(value=value), self.assertRaises(ValueError):
                colour(value)


if __name__ == "__main__":
    unittest.main()
