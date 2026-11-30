using LiveSplit.Linux.Compat.Serialization;
using LiveSplit.Model;
using LiveSplit.Model.Comparisons;
using LiveSplit.Options.SettingsFactories;
using LiveSplit.UI;
using LiveSplit.UI.Components;
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Xml;
using Xunit;

namespace LiveSplit.Linux.Tests;

public class DrawingAndRenderingTests
{
    [Fact]
    public void NrbfDrawingSerializer_RoundTripsFontAndBitmapWithSettingsHelper()
    {
        var origFont = new Font("Segoe UI", 14.5f, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Point);
        var origBmp = new Bitmap(12, 12);
        origBmp.SetPixel(5, 6, Color.FromArgb(255, 10, 200, 150));

        var doc = new XmlDocument();
        var root = doc.CreateElement("Settings");
        doc.AppendChild(root);

        SettingsHelper.CreateSetting(doc, root, "TestFont", origFont);
        SettingsHelper.CreateSetting(doc, root, "TestImage", origBmp);

        Font loadedFont = SettingsHelper.GetFontFromElement(root["TestFont"]);
        Assert.NotNull(loadedFont);
        Assert.Equal("Segoe UI", loadedFont.Name);
        Assert.Equal(14.5f, loadedFont.Size, precision: 3);
        Assert.Equal(FontStyle.Bold | FontStyle.Italic, loadedFont.Style);

        Image loadedImg = SettingsHelper.GetImageFromElement(root["TestImage"]);
        Assert.NotNull(loadedImg);
        Assert.Equal(12, loadedImg.Width);
        Assert.Equal(12, loadedImg.Height);
        Color px = ((Bitmap)loadedImg).GetPixel(5, 6);
        Assert.Equal(10, px.R);
        Assert.Equal(200, px.G);
        Assert.Equal(150, px.B);
    }

    [Fact]
    public void ComponentRenderer_RendersDefaultUpstreamComponentsViaSkiaSharp()
    {
        var run = new Run(new StandardComparisonGeneratorsFactory())
        {
            GameName = "Hollow Knight",
            CategoryName = "Any% NMG"
        };
        run.AddSegment("Vengeful Spirit", pbSplitTime: new Time(TimeSpan.FromMinutes(4), null));
        run.AddSegment("Mothwing Cloak", pbSplitTime: new Time(TimeSpan.FromMinutes(9), null));
        run.AddSegment("Hollow Knight", pbSplitTime: new Time(TimeSpan.FromMinutes(35), null));

        var layout = new Layout { Settings = new StandardLayoutSettingsFactory().Create() };
        var state = new LiveSplitState(run, new System.Windows.Forms.Form(), layout, layout.Settings, new StandardSettingsFactory().Create())
        {
            CurrentComparison = Run.PersonalBestComparisonName,
            CurrentTimingMethod = TimingMethod.RealTime
        };

        var title = new TitleFactory().Create(state);
        var splitsPath = Path.Combine(AppContext.BaseDirectory, "LiveSplit.Splits.dll");
        var splitsFactory = ComponentManager.LoadFactory<IComponentFactory>(splitsPath);
        Assert.NotNull(splitsFactory);
        var splits = splitsFactory.Create(state);
        var timer = new TimerFactory().Create(state);
        var prevSeg = new PreviousSegmentFactory().Create(state);

        layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.Title.dll", title));
        layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.Splits.dll", splits));
        layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.Timer.dll", timer));
        layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.PreviousSegment.dll", prevSeg));

        var renderer = new ComponentRenderer
        {
            VisibleComponents = [title, splits, timer, prevSeg]
        };
        renderer.CalculateOverallSize(LayoutMode.Vertical);
        Assert.True(renderer.OverallSize > 100f);

        using var bmp = new Bitmap(300, 460);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(255, 16, 16, 20));
            var inv = new Invalidator(state.Form);
            renderer.Update(inv, state, 300, 460, LayoutMode.Vertical);
            using var clip = new Region(new RectangleF(0, 0, 300, 460));
            renderer.Render(g, state, 300, 460, LayoutMode.Vertical, clip);
        }

        // Verify pixels were actually drawn (not uniform background)
        int nonBgPixels = 0;
        for (int y = 0; y < 460; y += 2)
        {
            for (int x = 0; x < 300; x += 2)
            {
                Color c = bmp.GetPixel(x, y);
                if (Math.Abs(c.R - 16) > 5 || Math.Abs(c.G - 16) > 5 || Math.Abs(c.B - 20) > 5)
                {
                    nonBgPixels++;
                }
            }
        }
        Assert.True(nonBgPixels > 500, $"Expected >500 rendered foreground pixels, found {nonBgPixels}");

        // Verify PNG encoding succeeds cleanly
        using var pngStream = new MemoryStream();
        bmp.Save(pngStream, ImageFormat.Png);
        Assert.True(pngStream.Length > 1000);
    }

    [Fact]
    public void AllBuiltOfficialComponents_LoadAndInstantiateCleanly()
    {
#if DEBUG
        const string configDir = "debug";
#else
        const string configDir = "release";
#endif
        string buildComponentsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "build", configDir, "Components"));
        if (!Directory.Exists(buildComponentsDir)) return;

        ComponentManager.BasePath = Path.GetDirectoryName(buildComponentsDir);
        var factories = ComponentManager.LoadAllFactories<IComponentFactory>();
        Assert.True(factories.Count >= 20, $"Expected >=20 official component factories, loaded {factories.Count}");

        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "Test", CategoryName = "Any%" };
        run.AddSegment("Split 1");
        var layout = new Layout { Settings = new StandardLayoutSettingsFactory().Create() };
        var state = new LiveSplitState(run, new System.Windows.Forms.Form(), layout, layout.Settings, new StandardSettingsFactory().Create())
        {
            CurrentComparison = Run.PersonalBestComparisonName
        };

        foreach (var kv in factories)
        {
            using var comp = kv.Value.Create(state);
            Assert.NotNull(comp);
            Assert.False(string.IsNullOrWhiteSpace(comp.ComponentName));
            var ctrl = comp.GetSettingsControl(LayoutMode.Vertical);
            // Settings control may be null for components without settings, otherwise verify TriggerLoadRecursive succeeds
            ctrl?.TriggerLoadRecursive();
        }
    }
}
