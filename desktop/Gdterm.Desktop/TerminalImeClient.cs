using Avalonia;
using Avalonia.Input.TextInput;

namespace Gdterm.Desktop;

// Composition stays local. Only the committed TextInput event sends text to SSH.
internal sealed class TerminalImeClient : TextInputMethodClient
{
    private readonly TerminalCanvas view;
    public TerminalImeClient(TerminalCanvas view) { this.view = view; }
    public override Visual TextViewVisual => view;
    public override bool SupportsPreedit => true;
    public override bool SupportsSurroundingText => false;
    public override string SurroundingText => "";
    public override Rect CursorRectangle => view.CursorRectangle;
    public override TextSelection Selection { get => new(0, 0); set { } }
    public override void SetPreeditText(string text) { view.Preedit = text ?? ""; view.InvalidateVisual(); }
    public void UpdateCursor() { RaiseCursorRectangleChanged(); }
}
