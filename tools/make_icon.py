#!/usr/bin/env python3
"""Generates Resources/caffeine.ico: an amber tile with a white mug, drawn per size."""
from PIL import Image, ImageDraw

AMBER = (245, 158, 11, 255)
AMBER_DARK = (180, 83, 9, 255)
WHITE = (255, 255, 255, 255)


def draw(size: int) -> Image.Image:
    s = size * 4
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    radius = int(s * 0.22)
    d.rounded_rectangle([0, 0, s - 1, s - 1], radius=radius, fill=AMBER, outline=AMBER_DARK, width=max(1, int(s * 0.02)))

    # Mug handle first so the body overlaps its left side and leaves a C shape.
    hx0, hy0, hx1, hy1 = int(s * 0.56), int(s * 0.42), int(s * 0.80), int(s * 0.66)
    stroke = max(2, int(s * 0.075))
    d.ellipse([hx0, hy0, hx1, hy1], outline=WHITE, width=stroke)

    # Mug body.
    bx0, by0, bx1, by1 = int(s * 0.22), int(s * 0.36), int(s * 0.63), int(s * 0.70)
    body_radius = int(s * 0.06)
    d.rounded_rectangle([bx0, by0, bx1, by1], radius=body_radius, fill=WHITE)

    # Liquid line inside the mug, keeps the shape readable at 32 px and above.
    if size >= 32:
        d.rounded_rectangle(
            [int(s * 0.26), int(s * 0.40), int(s * 0.59), int(s * 0.45)],
            radius=int(s * 0.02),
            fill=AMBER_DARK,
        )

    # Steam, only where there is room for it.
    if size >= 48:
        steam_width = max(2, int(s * 0.028))
        for x in (0.34, 0.49):
            d.line(
                [
                    (int(s * x), int(s * 0.30)),
                    (int(s * (x + 0.02)), int(s * 0.25)),
                    (int(s * x), int(s * 0.20)),
                ],
                fill=WHITE,
                width=steam_width,
                joint="curve",
            )

    # Saucer.
    d.rounded_rectangle(
        [int(s * 0.17), int(s * 0.72), int(s * 0.68), int(s * 0.78)],
        radius=int(s * 0.03),
        fill=WHITE,
    )

    return img.resize((size, size), Image.LANCZOS)


def main() -> None:
    sizes = [16, 20, 24, 32, 48, 64, 128, 256]
    frames = [draw(s) for s in sizes]
    frames[-1].save(
        "Resources/caffeine.ico",
        format="ICO",
        sizes=[(s, s) for s in sizes],
        append_images=frames[:-1],
    )
    frames[-1].save("Resources/caffeine-256.png")
    print("wrote Resources/caffeine.ico", sizes)


if __name__ == "__main__":
    main()
