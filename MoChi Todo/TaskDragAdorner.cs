using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MoChiTodo;

// A light snapshot follows the pointer without intercepting drag events.
internal sealed class TaskDragAdorner : Adorner
{
    private readonly BitmapSource snapshot;
    private readonly Size cardSize;
    private readonly Point grabOffset;
    private Point pointer;

    public TaskDragAdorner(UIElement adornedElement, BitmapSource snapshot,
        Size cardSize, Point grabOffset) : base(adornedElement)
    {
        this.snapshot = snapshot;
        this.cardSize = cardSize;
        this.grabOffset = grabOffset;
        IsHitTestVisible = false;
    }

    public void SetPosition(Point position)
    {
        pointer = position;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var origin = new Point(pointer.X - grabOffset.X, pointer.Y - grabOffset.Y - 3);
        drawingContext.PushOpacity(0.94);
        drawingContext.DrawImage(snapshot, new Rect(origin, cardSize));
        drawingContext.Pop();
    }
}
