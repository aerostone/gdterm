using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Gdterm.Terminal.Rendering.Vt;
using Gdterm.Core.Models;

namespace Gdterm.Desktop;

// Rendering only: columns, colors, cursor position and selection text come from the shared engine.
internal class TerminalCanvas : Control, IDisposable
{
    private sealed record ImageOverlay(Bitmap Bitmap, int ImageId, int PlacementId, int AbsoluteRow,
        int Column, int OffsetX, int OffsetY, int Columns, int Rows);
    private readonly List<ImageOverlay> images = new();
    private const int MaxImages = 24, MaxImageDimension = 4096;
    private const long MaxImageBytes = 64L * 1024 * 1024;
    private long imageBytes;
    private volatile bool imagesDisposed;
    private int imageEpoch;
    private readonly double fontPixels;
    private readonly Typeface face;
    private readonly bool trimWhitespace;
    private readonly IBrush backdrop = new SolidColorBrush(Color.Parse("#000000"));
    public VtTerminalEngine Engine { get; }
    public bool AutoResizeGrid { get; set; } = true;
    public double CellWidth { get; private set; }
    public double CellHeight { get; private set; }
    public string Preedit { get; set; } = "";
    protected (int X, int Y)? SelectionStart;
    protected (int X, int Y) SelectionEnd;

    public TerminalCanvas(VtTerminalEngine engine, TerminalProfile profile = null)
    {
        string font = string.IsNullOrWhiteSpace(profile?.FontName) || profile.FontName == "Consolas"
            ? "Cascadia Mono, DejaVu Sans Mono, Menlo, monospace" : profile.FontName + ", monospace";
        face = new Typeface(font);
        fontPixels = profile?.FontSize > 0 ? Math.Clamp(profile.FontSize, 6, 48) * 96.0 / 72 : 16;
        trimWhitespace = profile?.TrimTrailingWhitespace != false;
        Engine = engine; ClipToBounds = true;
        SizeChanged += (_, _) => ResizeGrid();
        var sample = Text("M", Brushes.White, false);
        CellWidth = sample.WidthIncludingTrailingWhitespace;
        CellHeight = Math.Ceiling(sample.Height);
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
        Engine.ImageReceived += ImageReceived;
        Engine.ImageDeleted += ImageDeleted;
    }

    private void ImageReceived(object sender, TerminalImage image) => UpdateImages(() =>
    {
        Bitmap bitmap;
        try { bitmap = DecodeImage(image); }
        catch (Exception ex)
        {
            Gdterm.Terminal.Diagnostics.TerminalLog.Swallowed("TerminalCanvas.DecodeImage", ex); return;
        }
        for (int i = images.Count - 1; i >= 0; i--)
            if (image.ImageId != 0 && images[i].ImageId == image.ImageId && images[i].PlacementId == image.PlacementId)
                RemoveImage(i);
        long bytes = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
        while (images.Count > 0 && (images.Count >= MaxImages || imageBytes + bytes > MaxImageBytes)) RemoveImage(0);
        images.Add(new ImageOverlay(bitmap, image.ImageId, image.PlacementId, image.AbsoluteRow,
            image.CursorColumn, image.OffsetX, image.OffsetY, image.Columns, image.Rows));
        imageBytes += bytes;
    });

    private void ImageDeleted(object sender, TerminalImageDeleteEventArgs deleted) => UpdateImages(() =>
    {
        if (deleted == null || (deleted.PlacementOnly && deleted.ImageId == 0)) return;
        for (int i = images.Count - 1; i >= 0; i--)
            if (deleted.ImageId == 0 || images[i].ImageId == deleted.ImageId) RemoveImage(i);
    });

    private void UpdateImages(Action update)
    {
        int epoch = System.Threading.Volatile.Read(ref imageEpoch);
        void Apply()
        {
            if (imagesDisposed || epoch != imageEpoch) return;
            update(); InvalidateVisual();
        }
        if (imagesDisposed) return;
        if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
    }

    private static Bitmap DecodeImage(TerminalImage image)
    {
        if (image?.Rgba == null) throw new InvalidDataException("Missing terminal image pixels.");
        int width = image.Width, height = image.Height;
        if (image.Format == 100)
        {
            // Validate PNG dimensions before the platform decoder allocates its bitmap.
            var data = image.Rgba.AsSpan();
            if (data.Length < 33 || data.Length > 8 * 1024 * 1024 ||
                !data.Slice(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                BinaryPrimitives.ReadInt32BigEndian(data.Slice(8, 4)) != 13 ||
                !data.Slice(12, 4).SequenceEqual("IHDR"u8)) throw new InvalidDataException("Invalid terminal PNG header.");
            width = BinaryPrimitives.ReadInt32BigEndian(data.Slice(16, 4));
            height = BinaryPrimitives.ReadInt32BigEndian(data.Slice(20, 4));
        }
        if (width <= 0 || height <= 0 || width > MaxImageDimension || height > MaxImageDimension)
            throw new InvalidDataException("Terminal image dimensions exceed the supported limit.");
        if (image.Format == 100)
        {
            using var stream = new MemoryStream(image.Rgba, false);
            return new Bitmap(stream);
        }
        if ((long)width * height * 4 > image.Rgba.Length) throw new InvalidDataException("Incomplete terminal image pixels.");
        var pinned = GCHandle.Alloc(image.Rgba, GCHandleType.Pinned);
        try
        {
            // This constructor copies RGBA pixels; no buffer or GDI object is retained.
            return new WriteableBitmap(PixelFormats.Rgba8888, AlphaFormat.Unpremul,
                pinned.AddrOfPinnedObject(), new PixelSize(width, height), new Vector(96, 96), width * 4);
        }
        finally { pinned.Free(); }
    }

    private void RemoveImage(int index)
    {
        var image = images[index]; images.RemoveAt(index);
        imageBytes -= (long)image.Bitmap.PixelSize.Width * image.Bitmap.PixelSize.Height * 4;
        image.Bitmap.Dispose();
    }

    public void ClearImages()
    {
        Dispatcher.UIThread.VerifyAccess();
        System.Threading.Interlocked.Increment(ref imageEpoch);
        while (images.Count > 0) RemoveImage(images.Count - 1);
        InvalidateVisual();
    }

    public virtual void Dispose()
    {
        if (imagesDisposed) return;
        imagesDisposed = true;
        Engine.ImageReceived -= ImageReceived; Engine.ImageDeleted -= ImageDeleted;
        if (Dispatcher.UIThread.CheckAccess()) ClearImages(); else Dispatcher.UIThread.Post(ClearImages);
    }
    public void ResizeGrid()
    {
        if (!AutoResizeGrid) return;
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        int cols = Math.Max(2, (int)(Bounds.Width / CellWidth)), rows = Math.Max(1, (int)(Bounds.Height / CellHeight));
        if (cols != Engine.Columns || rows != Engine.Rows) Engine.Resize(cols, rows);
        Engine.SetQueryMetadata("#CCCCCC", "#000000", "#C9D1D9", (int)Math.Round(CellWidth), (int)Math.Round(CellHeight));
    }
    protected (int X, int Y) Cell(Point p) =>
        (Math.Max(0, Math.Min(Engine.Columns - 1, (int)(p.X / CellWidth))),
         Math.Max(0, Math.Min(Engine.Rows - 1, (int)(p.Y / CellHeight))));
    protected string SelectedText() => SelectionStart is { } start
        ? TerminalSelection.ComputeText(Engine.SnapshotVisible(), start.X, start.Y, SelectionEnd.X, SelectionEnd.Y, trimWhitespace) : "";
    public Rect CursorRectangle => new(Engine.CursorColumn * CellWidth, Engine.CursorRow * CellHeight, CellWidth, CellHeight);
    private FormattedText Text(string value, IBrush brush, bool bold) =>
        new(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            bold ? new Typeface(face.FontFamily, FontStyle.Normal, FontWeight.Bold) : face, fontPixels, brush);
    private static IBrush Brush(System.Drawing.Color c) => new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B));

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(backdrop, new Rect(Bounds.Size));
        var page = Engine.SnapshotVisible();
        for (int row = 0; row < page.Lines.Count; row++)
        {
            var line = page.Lines[row]; int column = 0;
            if (line?.Spans == null) continue;
            double scale = line.DoubleWidth ? 2 : 1;
            // Model spans count UTF-16 cells, including filler. Do not count a CJK filler twice.
            foreach (var span in line.Spans)
            {
                context.FillRectangle(Brush(span.Background),
                    new Rect(column * CellWidth * scale, row * CellHeight, span.Text.Length * CellWidth * scale, CellHeight));
                column += span.Text.Length;
            }
            column = 0;
            foreach (var span in line.Spans)
            {
                var brush = Brush(span.Foreground);
                for (int i = 0; i < span.Text.Length;)
                {
                    char ch = span.Text[i];
                    int units = char.IsHighSurrogate(ch) && i + 1 < span.Text.Length && char.IsLowSurrogate(span.Text[i + 1]) ? 2 : 1;
                    string glyph = span.Text.Substring(i, units);
                    int width = Math.Max(1, WideText.Columns(glyph));
                    var cell = new Rect(column * CellWidth * scale, row * CellHeight, width * CellWidth * scale, CellHeight);
                    if (ch != WideText.Filler && !span.Hidden)
                    {
                        using (context.PushClip(cell))
                            context.DrawText(Text(glyph, brush, span.Bold), cell.TopLeft);
                        if (span.Underline)
                            context.DrawLine(new Pen(brush), new Point(cell.Left, cell.Bottom - 2), new Point(cell.Right, cell.Bottom - 2));
                    }
                    column += units; i += units;
                }
            }
        }
        int imageTopRow = Engine.ViewportTopRow;
        foreach (var image in images)
        {
            var destination = new Rect(image.Column * CellWidth + image.OffsetX,
                (image.AbsoluteRow - imageTopRow) * CellHeight + image.OffsetY,
                image.Columns > 0 ? image.Columns * CellWidth : image.Bitmap.PixelSize.Width,
                image.Rows > 0 ? image.Rows * CellHeight : image.Bitmap.PixelSize.Height);
            if (destination.Intersects(new Rect(Bounds.Size))) context.DrawImage(image.Bitmap, destination);
        }
        if (SelectionStart is { } start)
        {
            var end = SelectionEnd;
            if (end.Y < start.Y || (end.Y == start.Y && end.X < start.X)) (start, end) = (end, start);
            for (int row = start.Y; row <= end.Y; row++)
            {
                int left = row == start.Y ? start.X : 0, right = row == end.Y ? end.X + 1 : Engine.Columns;
                context.FillRectangle(new SolidColorBrush(Color.FromArgb(110, 50, 110, 190)),
                    new Rect(left * CellWidth, row * CellHeight, (right - left) * CellWidth, CellHeight));
            }
        }
        int shape = Engine.CursorShape;
        if (page.ShowCursor && page.CursorRow >= 0 && page.CursorRow < page.Rows &&
            (shape % 2 == 0 || DateTime.UtcNow.Millisecond < 550))
        {
            var rect = CursorRectangle;
            if (shape == 3 || shape == 4) rect = new Rect(rect.X, rect.Bottom - 2, rect.Width, 2);
            else if (shape == 5 || shape == 6) rect = new Rect(rect.X, rect.Y, 2, rect.Height);
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(150, 200, 210, 220)), rect);
        }
        if (!string.IsNullOrEmpty(Preedit))
        {
            var text = Text(Preedit, Brushes.White, false);
            var rect = new Rect(CursorRectangle.TopLeft, new Size(text.WidthIncludingTrailingWhitespace, CellHeight));
            context.FillRectangle(Brushes.Black, rect);
            context.DrawText(text, rect.TopLeft);
            context.DrawLine(new Pen(Brushes.White), new Point(rect.Left, rect.Bottom - 1), new Point(rect.Right, rect.Bottom - 1));
        }
    }
}
