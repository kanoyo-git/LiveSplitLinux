using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using LiveSplit.Linux.UI.Core;
using System;
using System.Drawing;

namespace LiveSplit.Linux.UI.Controls;

/// <summary>
/// Hardware-accelerated Avalonia control that acquires the live SkiaSharp SKCanvas
/// and executes LiveSplit's ComponentRenderer directly onto it.
/// </summary>
public sealed class LiveSplitCanvas : Control
{
    public LiveSplitAppController Controller { get; set; }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Controller == null || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        context.Custom(new LiveSplitDrawOp(new Rect(0, 0, Bounds.Width, Bounds.Height), Controller));
    }

    private sealed class LiveSplitDrawOp : ICustomDrawOperation
    {
        private readonly LiveSplitAppController _controller;
        public Rect Bounds { get; }

        public LiveSplitDrawOp(Rect bounds, LiveSplitAppController controller)
        {
            Bounds = bounds;
            _controller = controller;
        }

        public void Dispose() { }
        public bool Equals(ICustomDrawOperation other) => false;
        public bool HitTest(Avalonia.Point p) => Bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature == null) return;

            using var lease = leaseFeature.Lease();
            var skCanvas = lease?.SkCanvas;
            if (skCanvas == null) return;

            using var g = Graphics.FromCanvas(skCanvas);
            _controller.RenderOnly(g, (float)Bounds.Width, (float)Bounds.Height);
        }
    }
}
