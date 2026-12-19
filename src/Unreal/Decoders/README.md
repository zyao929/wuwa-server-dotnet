# Vendored texture decoder

- Project: AssetRipper.TextureDecoder (ASTC + Rgb helper sources)
- Source: https://github.com/AssetRipper/TextureDecoder
- Source tree SHA observed: `0c0a94818f864ed6933807172647a55a861fb7ec`
- License: MIT (see `LICENSE-AssetRipper.TextureDecoder.txt`)
- Usage: `Texture2DReader` calls `AstcDecoder.DecodeASTC<ColorRGBA<byte>, byte>` for `PF_ASTC_6x6`.
- Verification: every decoded image is rasterized to RGBA8, checksummed, written as PNG by `PngWriter`, validated by `PngWriter.Validate` (chunks/CRC/zlib/IHDR dimensions), and independently opened by Pillow in the audit run.
