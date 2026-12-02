using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SwarmDesk.E2ETests.Infrastructure;

public static class VisualCaptureHelper
{
    public static string GetScreenshotOutputDir()
    {
        string? envDir = Environment.GetEnvironmentVariable("SWARMDESK_SCREENSHOT_DIR");
        string dir = !string.IsNullOrWhiteSpace(envDir)
            ? envDir
            : Path.Combine(WpfAppFixture.FindRepoRoot(), "tests", "SwarmDesk.E2ETests", "TestArtifacts", "Screenshots");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string CaptureElementToPng(
        FrameworkElement element,
        string fileName,
        Brush? backingBrush = null,
        double dpi = 96.0,
        double contentScale = 1.0)
    {
        element.UpdateLayout();

        double dipW = Math.Max(1.0, element.ActualWidth);
        double dipH = Math.Max(1.0, element.ActualHeight);
        bool hasEffect = element.Effect is not null;
        if (hasEffect)
        {
            double extra = element.Effect is System.Windows.Media.Effects.DropShadowEffect dse
                ? (dse.BlurRadius + dse.ShadowDepth) * 2.0 + 8.0
                : 48.0;
            dipW += extra;
            dipH += extra;
        }
        double scaleFactor = dpi / 96.0;
        int pixelW = Math.Max(1, (int)Math.Ceiling(dipW * contentScale * scaleFactor));
        int pixelH = Math.Max(1, (int)Math.Ceiling(dipH * contentScale * scaleFactor));

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (backingBrush is not null)
                dc.DrawRectangle(backingBrush, null, new Rect(0, 0, dipW * contentScale, dipH * contentScale));

            if (Math.Abs(contentScale - 1.0) > 0.001)
                dc.PushTransform(new ScaleTransform(contentScale, contentScale));

            var vb = new VisualBrush(element)
            {
                Stretch = Stretch.None,
                AlignmentX = hasEffect ? AlignmentX.Center : AlignmentX.Left,
                AlignmentY = hasEffect ? AlignmentY.Center : AlignmentY.Top
            };
            dc.DrawRectangle(vb, null, new Rect(0, 0, dipW, dipH));

            if (Math.Abs(contentScale - 1.0) > 0.001)
                dc.Pop();
        }

        var rtb = new RenderTargetBitmap(pixelW, pixelH, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(dv);

        string outPath = Path.Combine(GetScreenshotOutputDir(), fileName);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(outPath))
        {
            encoder.Save(fs);
        }

        return outPath;
    }

    public static (long FileBytes, int Width, int Height, double MeanLuminance, int DistinctColorBuckets) AnalyzePng(string pngPath)
    {
        var fi = new FileInfo(pngPath);
        if (!fi.Exists)
            throw new FileNotFoundException("PNG screenshot was not written.", pngPath);

        var decoder = new PngBitmapDecoder(new Uri(pngPath, UriKind.Absolute), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

        int w = converted.PixelWidth;
        int h = converted.PixelHeight;
        int stride = w * 4;
        byte[] pixels = new byte[stride * h];
        converted.CopyPixels(pixels, stride, 0);

        double lumSum = 0;
        var buckets = new HashSet<int>();
        int sampleCount = 0;
        int step = Math.Max(1, (w * h) / 25000);

        for (int i = 0; i < w * h; i += step)
        {
            int idx = i * 4;
            byte b = pixels[idx];
            byte g = pixels[idx + 1];
            byte r = pixels[idx + 2];
            double lum = (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
            lumSum += lum;
            buckets.Add(((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4));
            sampleCount++;
        }

        return (fi.Length, w, h, sampleCount > 0 ? lumSum / sampleCount : 0, buckets.Count);
    }
}
