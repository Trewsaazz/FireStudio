<#
.SYNOPSIS
    Regenerates the Windows icon and transparent app, web, and Store logos from Assets/FireStudioLogo.png.

.DESCRIPTION
    The logo is a solid gradient flame on a grey background. The icon keeps the
    flame and drops the background: each pixel's alpha comes from its colour saturation (the flame is
    vivid, the background is grey), and its colour is un-mixed from the background so the edges do not
    keep a grey fringe. The flame is cropped to its bounds, centred on a square with a small margin,
    and resized to the sizes Windows asks for (16 to 256 px).

    Sizes below 256 px are stored as 32-bit bitmaps, the 256 px image as PNG, as Windows expects.
    The logos folder also receives the transparent master, manifest variants and Store listing artwork.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'src/FireStudio.App/Assets'
$source = Join-Path $assets 'FireStudioLogo.png'
$output = Join-Path $assets 'FireStudio.ico'
$logos = Join-Path $root 'logos'

Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public static class FireStudioAppIcon
{
    // Saturation (brightest minus dimmest channel) above the background's own: below Low a pixel is
    // background, above High it is fully flame.
    const int Low = 28;
    const int High = 170;
    const int MasterSide = 1024;
    // Empty margin around the flame, as a share of the icon's side.
    const double Margin = 0.06;

    public static void Generate(string sourcePath, string outputPath, string logoDirectory, int[] sizes)
    {
        using (var logo = new Bitmap(sourcePath))
        using (var square = ToTransparentSquare(logo))
        {
            Directory.CreateDirectory(logoDirectory);
            WritePng(square, logoDirectory, "FireStudio.png", MasterSide, 0);
            var images = new List<KeyValuePair<int, byte[]>>();
            foreach (var size in sizes)
            {
                using (var image = Render(square, size))
                    images.Add(new KeyValuePair<int, byte[]>(size, size >= 256 ? Png(image) : Dib(image)));
            }
            WriteIco(outputPath, images);
            WriteStoreLogos(square, logoDirectory);
        }
    }

    static void WriteStoreLogos(Bitmap square, string logoDirectory)
    {
        var store = Path.Combine(logoDirectory, "MicrosoftStore");
        var package = Path.Combine(store, "Package");
        Directory.CreateDirectory(package);
        WriteScaleVariants(square, package, "Square44x44Logo", 44);
        WriteScaleVariants(square, package, "Square150x150Logo", 150);
        WriteScaleVariants(square, package, "StoreLogo", 50);
        foreach (var size in new[] { 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256 })
            foreach (var suffix in new[] { "", "_altform-unplated", "_altform-lightunplated" })
                WritePng(square, package, "Square44x44Logo.targetsize-" + size + suffix + ".png", size, 0);
        WritePng(square, store, "StoreListing-300x300.png", 300, 0.08);
        WritePng(square, store, "StoreListing-150x150.png", 150, 0.08);
        WriteStoreArt(square, store, "PosterArt-720x1080.png", 720, 1080, 0.8);
        WriteStoreArt(square, store, "PosterArt-1440x2160.png", 1440, 2160, 0.8);
        WriteStoreArt(square, store, "BoxArt-1080x1080.png", 1080, 1080, 0.7);
        WriteStoreArt(square, store, "BoxArt-2160x2160.png", 2160, 2160, 0.7);
    }

    static void WriteStoreArt(Bitmap square, string directory, string name, int width, int height, double fill)
    {
        int side = (int)Math.Round(Math.Min(width, height) * fill);
        using (var logo = Render(square, side))
        using (var image = new Bitmap(width, height, PixelFormat.Format24bppRgb))
        using (var graphics = Graphics.FromImage(image))
        {
            graphics.Clear(Color.FromArgb(24, 23, 27));
            graphics.DrawImageUnscaled(logo, (width - side) / 2, (height - side) / 2);
            File.WriteAllBytes(Path.Combine(directory, name), Png(image));
        }
    }

    static void WriteScaleVariants(Bitmap square, string directory, string name, int baseSize)
    {
        WritePng(square, directory, name + ".png", baseSize, 0.08);
        foreach (var scale in new[] { 125, 150, 200, 250, 300, 400 })
        {
            int size = (int)Math.Round(baseSize * scale / 100.0, MidpointRounding.AwayFromZero);
            WritePng(square, directory, name + ".scale-" + scale + ".png", size, 0.08);
        }
    }

    static void WritePng(Bitmap square, string directory, string name, int size, double margin)
    {
        using (var image = Render(square, size, margin))
            File.WriteAllBytes(Path.Combine(directory, name), Png(image));
    }

    // The grey background becomes transparent; the flame is cropped and centred on a square with a margin.
    static Bitmap ToTransparentSquare(Bitmap logo)
    {
        int w = logo.Width, h = logo.Height;
        var pixels = Read(logo);

        // The background's colour and saturation, measured on the four corners.
        int block = Math.Min(w, h) / 20;
        double bgB = 0, bgG = 0, bgR = 0, bgSat = 0; int n = 0;
        foreach (var cx in new[] { 0, w - block })
        foreach (var cy in new[] { 0, h - block })
        for (int y = cy; y < cy + block; y++)
        for (int x = cx; x < cx + block; x++)
        {
            int i = (y * w + x) * 4;
            bgB += pixels[i]; bgG += pixels[i + 1]; bgR += pixels[i + 2];
            bgSat += Math.Max(pixels[i + 2], Math.Max(pixels[i + 1], pixels[i])) - Math.Min(pixels[i + 2], Math.Min(pixels[i + 1], pixels[i]));
            n++;
        }
        bgB /= n; bgG /= n; bgR /= n; bgSat /= n;

        int left = w, top = h, right = -1, bottom = -1;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = (y * w + x) * 4;
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            double saturation = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) - bgSat;
            double alpha = Math.Max(0, Math.Min(1, (saturation - Low) / (High - Low)));
            if (alpha <= 0) { pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = 0; continue; }
            // Un-mix the background: pixel = alpha * flame + (1 - alpha) * background.
            pixels[i] = Unmix(b, bgB, alpha);
            pixels[i + 1] = Unmix(g, bgG, alpha);
            pixels[i + 2] = Unmix(r, bgR, alpha);
            pixels[i + 3] = (byte)Math.Round(alpha * 255);
            if (alpha > 0.5) { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
        }
        if (right < 0) throw new InvalidOperationException("The logo has no visible pixels.");

        int contentW = right - left + 1, contentH = bottom - top + 1;
        int side = (int)Math.Ceiling(Math.Max(contentW, contentH) / (1 - 2 * Margin));
        var square = new Bitmap(side, side, PixelFormat.Format32bppArgb);
        var target = new byte[side * side * 4];
        int offsetX = (side - contentW) / 2, offsetY = (side - contentH) / 2;
        for (int y = 0; y < contentH; y++)
            Buffer.BlockCopy(pixels, ((top + y) * w + left) * 4, target, ((offsetY + y) * side + offsetX) * 4, contentW * 4);
        Write(square, target);

        return square;
    }

    static byte Unmix(int value, double background, double alpha)
    {
        return (byte)Math.Max(0, Math.Min(255, Math.Round((value - (1 - alpha) * background) / alpha)));
    }

    static Bitmap Render(Bitmap square, int size, double margin = 0)
    {
        var image = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        int inset = (int)Math.Round(size * margin);
        using (var graphics = Graphics.FromImage(image))
        using (var attributes = new ImageAttributes())
        {
            graphics.Clear(Color.Transparent);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(square, new Rectangle(inset, inset, size - 2 * inset, size - 2 * inset),
                0, 0, square.Width, square.Height, GraphicsUnit.Pixel, attributes);
        }
        return image;
    }

    static byte[] Png(Bitmap image)
    {
        using (var stream = new MemoryStream())
        {
            image.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
    }

    // An icon bitmap: BITMAPINFOHEADER (height doubled for the mask), bottom-up BGRA rows, then the
    // 1-bit AND mask (all zero: the alpha channel decides).
    static byte[] Dib(Bitmap image)
    {
        int size = image.Width;
        var pixels = Read(image);
        int maskStride = ((size + 31) / 32) * 4;
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(40); writer.Write(size); writer.Write(size * 2);
            writer.Write((short)1); writer.Write((short)32); writer.Write(0);
            writer.Write(size * size * 4 + maskStride * size);
            writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
            for (int y = size - 1; y >= 0; y--) writer.Write(pixels, y * size * 4, size * 4);
            writer.Write(new byte[maskStride * size]);
            return stream.ToArray();
        }
    }

    static void WriteIco(string path, List<KeyValuePair<int, byte[]>> images)
    {
        using (var stream = File.Create(path))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write((short)0); writer.Write((short)1); writer.Write((short)images.Count);
            int offset = 6 + 16 * images.Count;
            foreach (var image in images)
            {
                writer.Write((byte)(image.Key >= 256 ? 0 : image.Key));
                writer.Write((byte)(image.Key >= 256 ? 0 : image.Key));
                writer.Write((byte)0); writer.Write((byte)0);
                writer.Write((short)1); writer.Write((short)32);
                writer.Write(image.Value.Length); writer.Write(offset);
                offset += image.Value.Length;
            }
            foreach (var image in images) writer.Write(image.Value);
        }
    }

    static byte[] Read(Bitmap image)
    {
        var rect = new Rectangle(0, 0, image.Width, image.Height);
        var data = image.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[image.Width * image.Height * 4];
            for (int y = 0; y < image.Height; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * image.Width * 4, image.Width * 4);
            return bytes;
        }
        finally { image.UnlockBits(data); }
    }

    static void Write(Bitmap image, byte[] bytes)
    {
        var rect = new Rectangle(0, 0, image.Width, image.Height);
        var data = image.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < image.Height; y++)
                Marshal.Copy(bytes, y * image.Width * 4, data.Scan0 + y * data.Stride, image.Width * 4);
        }
        finally { image.UnlockBits(data); }
    }
}
'@

[FireStudioAppIcon]::Generate($source, $output, $logos, [int[]](16, 20, 24, 32, 40, 48, 64, 128, 256))
Write-Host "Wrote $output"
Write-Host "Wrote transparent artwork and Store variants in $logos"
