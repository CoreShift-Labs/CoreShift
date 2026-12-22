using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace CoreShift.Desktop;

internal sealed class TranscriptLineReveal
{
    private readonly RichTextBox transcript;
    private readonly DispatcherTimer timer;
    private readonly RectangleGeometry clip = new();
    private FrameworkElement? content;
    private double[] lineBottoms = [];
    private int visibleLine;

    internal TranscriptLineReveal(RichTextBox transcript)
    {
        this.transcript = transcript;
        timer = new DispatcherTimer(DispatcherPriority.Render, transcript.Dispatcher);
        timer.Tick += Advance;
        transcript.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));
        transcript.SizeChanged += (_, _) => Finish();
    }

    internal void Start(TextPointer heading, TextPointer end)
    {
        if (transcript.Template.FindName("PART_ContentHost", transcript) is not ScrollViewer { Content: FrameworkElement surface } ||
            surface.Clip is not null)
            return;

        // Measure the rendered lines so wrapping, lists and code use the same reveal as plain text.
        var bottoms = new SortedSet<double>();
        double scrollOffset = transcript.VerticalOffset;
        for (var line = heading.GetLineStartPosition(1); line is not null && line.CompareTo(end) < 0;
             line = line.GetLineStartPosition(1))
        {
            var rectangle = line.GetCharacterRect(LogicalDirection.Forward);
            if (!rectangle.IsEmpty)
                bottoms.Add(Math.Ceiling(rectangle.Bottom + scrollOffset));
        }
        if (bottoms.Count <= 1)
            return;

        lineBottoms = bottoms.ToArray();
        visibleLine = 0;
        content = surface;
        UpdateClip();
        surface.Clip = clip;
        timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(1400d / lineBottoms.Length, 12, 45));
        timer.Start();
    }

    internal void Finish()
    {
        timer.Stop();
        if (content is not null)
            content.Clip = null;
        content = null;
        lineBottoms = [];
    }

    private void Advance(object? sender, EventArgs e)
    {
        if (++visibleLine >= lineBottoms.Length - 1)
            Finish();
        else
            UpdateClip();
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateClip();

    private void UpdateClip()
    {
        if (content is { } surface)
        {
            double height = Math.Clamp(lineBottoms[visibleLine] - transcript.VerticalOffset, 0, surface.ActualHeight);
            clip.Rect = new Rect(0, 0, surface.ActualWidth, height);
        }
    }
}
