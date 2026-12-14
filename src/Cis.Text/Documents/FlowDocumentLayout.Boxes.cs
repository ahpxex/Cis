using Cis.Graphics;

namespace Cis.Text;

// Boxes: each block laid out as the pieces the flow is cut into, lines of text, an image, a rule, a table's rows.
public sealed partial class FlowDocumentLayout
{
    /// <summary>Text styles for spans, made once per distinct style, size and font, and shared.</summary>
    private sealed class StyleCache(FontLibrary fonts, FlowSettings settings, string language)
    {
        private readonly Dictionary<(SpanStyle Span, float Size, FontRole Font), TextStyle> _styles = new();

        public FontLibrary Fonts => fonts;

        public TextStyle Get(SpanStyle span, float blockScale, FontRole blockFont)
        {
            var font = span.Font == FontRole.Body ? blockFont : span.Font;
            var size = settings.Size * blockScale * span.Scale;
            if (_styles.TryGetValue((span, size, font), out var style)) return style;
            var description = new FontDescription(settings.FamiliesOf(font), span.Weight, style: span.Italic ? FontStyle.Italic : FontStyle.Normal);
            style = new TextStyle(description, size, span.Language ?? language, span.SmallCaps ? [new FontFeature("smcp")] : null);
            _styles[(span, size, font)] = style;
            return style;
        }

        /// <summary>The style runs of a block's text, with the shifts of its raised and lowered spans in its size.</summary>
        public TextStyleRun[] Runs(TextBlock block, FontRole blockFont)
        {
            var size = settings.Size * block.Scale;
            if (block.Spans.IsEmpty) return [new TextStyleRun(0, Get(SpanStyle.Plain, block.Scale, blockFont))];
            var runs = new TextStyleRun[block.Spans.Length];
            for (var i = 0; i < runs.Length; i++)
            {
                var span = block.Spans[i];
                runs[i] = new TextStyleRun(span.Start, Get(span.Style, block.Scale, blockFont), span.Style.Paint, span.Style.Decoration,
                    span.Style.BaselineShift * size);
            }
            return runs;
        }
    }

    private abstract class Box
    {
        /// <summary>Where the box is in the flow, and how wide its content is (the column less its margins).</summary>
        public float Left, Top, ContentWidth, Height;

        /// <summary>Whether it drew text since the frame's drawing was last finished.</summary>
        public bool Drawn;

        /// <summary>The pieces pages are cut between: lines, a table's rows, or the box whole.</summary>
        public abstract int PieceCount { get; }

        /// <summary>Whether the pieces are lines, which pages keep a few of together.</summary>
        public virtual bool KeepsLinesTogether => false;

        public abstract void Arrange(FlowDocumentLayout layout);

        public abstract float PieceTop(int piece);

        public abstract float PieceBottom(int piece);

        /// <summary>The offset in the block's text that a piece starts at.</summary>
        public abstract int PieceStart(int piece);

        public abstract void Draw(FlowDocumentLayout layout, DrawingContext context, Point origin, int first, int count, FlowPaint paint);

        public virtual void AddLayouts(List<TextLayout> layouts)
        {
        }

        /// <summary>The offset in the block's text nearest <paramref name="point"/>, from the box's top left.</summary>
        public abstract int HitTest(Point point);

        /// <summary>The offset in the block's text of what is drawn under <paramref name="point"/>, from the box's top left; -1 for nothing.</summary>
        public abstract int CharacterAt(Point point);

        public abstract Rect Caret(int offset);

        public abstract void Selection(int start, int end, List<Rect> bounds);

        /// <summary>The word at <paramref name="offset"/> in the block's text, as <see cref="GetWordRange"/>.</summary>
        public abstract (int Start, int End) WordRange(int offset);

        // Moving through the block's text (see "Moving through the text"); offsets are in the block's text, without
        // the line feed after it.

        /// <summary>The character boundary after <paramref name="offset"/>, which is before the text's end.</summary>
        public abstract int NextBoundary(int offset);

        /// <summary>The character boundary before <paramref name="offset"/>, which is after the text's start.</summary>
        public abstract int PreviousBoundary(int offset);

        /// <summary>Where the word movement forward from <paramref name="offset"/> stops in the block; the offset itself if nowhere.</summary>
        public abstract int NextWordEnd(int offset);

        /// <summary>Where the word movement backward from <paramref name="offset"/> stops in the block; the offset itself if nowhere.</summary>
        public abstract int PreviousWordStart(int offset);

        /// <summary>One character left or right on the screen within the block; the position itself at its visual ends.</summary>
        public abstract TextPosition MoveVisually(TextPosition position, bool toRight);

        public abstract bool IsRightToLeft(int piece);

        /// <summary>The piece (line, row) <paramref name="position"/> is on.</summary>
        public abstract int PieceOf(TextPosition position);

        public abstract TextPosition LineStart(int piece);

        public abstract TextPosition LineEnd(int piece);

        public abstract TextPosition LineLeft(int piece);

        public abstract TextPosition LineRight(int piece);

        /// <summary>The position on piece <paramref name="piece"/> nearest <paramref name="x"/>, from the box's left.</summary>
        public abstract TextPosition HitTestPiece(int piece, float x);

        /// <summary>The caret at <paramref name="position"/>; at a wrap, on the line its affinity picks.</summary>
        public virtual Rect Caret(TextPosition position) => Caret(position.Offset);

        /// <summary>The images in <paramref name="block"/>'s text at their own size, as its layout first takes them.</summary>
        protected static InlineObject[] NaturalImages(TextBlock block)
        {
            var objects = new InlineObject[block.Images.Length];
            for (var i = 0; i < objects.Length; i++)
            {
                var image = block.Images[i];
                objects[i] = new InlineObject(image.Offset, image.Image.PixelWidth, image.Image.PixelHeight);
            }
            return objects;
        }

        /// <summary>Sets each image in <paramref name="block"/>'s text no wider than <paramref name="width"/> and no taller than a page.</summary>
        protected static void FitImages(TextLayout text, TextBlock block, float width, float pageHeight)
        {
            if (block.Images.IsEmpty) return;
            var objects = new InlineObject[block.Images.Length];
            var changed = false;
            for (var i = 0; i < objects.Length; i++)
            {
                var image = block.Images[i].Image;
                var scale = Math.Min(1, Math.Min(width / image.PixelWidth, pageHeight / image.PixelHeight));
                objects[i] = new InlineObject(block.Images[i].Offset, image.PixelWidth * scale, image.PixelHeight * scale);
                changed |= objects[i] != text.Objects[i];
            }
            if (!changed) return;
            text.SetText(block.Text, text.Styles, objects);
        }

        /// <summary>Draws the images in lines <paramref name="first"/> to <paramref name="first"/> + <paramref name="count"/> of <paramref name="text"/>, set at <paramref name="origin"/>.</summary>
        protected static void DrawImages(TextLayout text, TextBlock block, DrawingContext context, Point origin, int first, int count, FlowPaint paint)
        {
            foreach (var placement in text.ObjectPlacements)
            {
                if (placement.Line < first || placement.Line >= first + count) continue;
                var bounds = placement.Bounds;
                paint.DrawImage(context, block.Images[placement.Index].Image, new Rect(origin.X + bounds.X, origin.Y + bounds.Y, bounds.Width, bounds.Height));
            }
        }
    }

    private sealed class TextBox : Box
    {
        private readonly TextBlock _block;
        private readonly TextLayout _layout;
        private readonly TextLayout? _marker;
        private readonly float _indent;

        public TextBox(TextBlock block, StyleCache styles, FlowSettings settings, FontLibrary fonts)
        {
            _block = block;
            var font = block.Role switch
            {
                BlockRole.Heading => FontRole.Heading,
                BlockRole.Preformatted => FontRole.Monospace,
                _ => FontRole.Body,
            };
            var runs = styles.Runs(block, font);
            _layout = new TextLayout(fonts)
            {
                Alignment = settings.Justify && block.Role == BlockRole.Paragraph && block.Alignment == TextAlignment.Start ? TextAlignment.Justify : block.Alignment,
                LineHeight = block.LineHeight > 0 ? block.LineHeight : settings.LineHeight,
                Hyphenation = settings.Hyphenate && block.Role is BlockRole.Paragraph or BlockRole.ListItem,
            };
            _indent = block.FirstLineIndent * settings.Size;
            _layout.SetText(block.Text, runs, NaturalImages(block));
            _layout.FirstLineIndent = _indent;
            if (block.Marker is { Length: > 0 } marker)
            {
                _marker = new TextLayout(fonts) { LineHeight = _layout.LineHeight };
                _marker.SetText(marker, runs[0].Style);
            }
        }

        public override int PieceCount => _layout.Lines.Length;

        public override bool KeepsLinesTogether => true;

        public override void Arrange(FlowDocumentLayout layout)
        {
            _layout.MaxWidth = ContentWidth;
            FitImages(_layout, _block, ContentWidth, layout._pageHeight);
            Height = _layout.Height;
        }

        public override float PieceTop(int piece) => _layout.Lines[piece].Top;

        public override float PieceBottom(int piece) => _layout.Lines[piece].Top + _layout.Lines[piece].Height;

        public override int PieceStart(int piece) => _layout.Lines[piece].Start;

        public override void Draw(FlowDocumentLayout layout, DrawingContext context, Point origin, int first, int count, FlowPaint paint)
        {
            _layout.Draw(context, origin, paint.Palette, first, count);
            layout.Drew(this);
            if (_marker is not null && first == 0) DrawMarker(context, origin, paint);
            DrawImages(_layout, _block, context, origin, first, count, paint);
        }

        /// <summary>Sets the marker before the first line, on its baseline, in the margin on the side the line starts at.</summary>
        private void DrawMarker(DrawingContext context, Point origin, FlowPaint paint)
        {
            var line = _layout.Lines[0];
            var marker = _marker!;
            var gap = MarkerGap * marker.Styles[0].Style.Size;
            var x = line.IsRightToLeft ? line.Left + line.Width + gap : line.Left - gap - marker.Width;
            marker.Draw(context, new Point(origin.X + x, origin.Y + line.Baseline - marker.Lines[0].Baseline), paint.Palette);
        }

        public override void AddLayouts(List<TextLayout> layouts) => layouts.Add(_layout);

        public override int HitTest(Point point) => _layout.HitTest(point).Offset;

        public override int CharacterAt(Point point) => _layout.GetCharacterAt(point);

        public override Rect Caret(int offset) => _layout.GetCaretBounds(new TextPosition(Math.Min(offset, _block.Text.Length)));

        public override void Selection(int start, int end, List<Rect> bounds) =>
            _layout.GetSelectionBounds(start, Math.Min(end, _block.Text.Length), bounds);

        public override (int Start, int End) WordRange(int offset) => _layout.GetWordRange(new TextPosition(Math.Min(offset, _block.Text.Length)));

        public override int NextBoundary(int offset) => _layout.GetNextGraphemeBoundary(offset);

        public override int PreviousBoundary(int offset) => _layout.GetPreviousGraphemeBoundary(offset);

        public override int NextWordEnd(int offset) => _layout.GetNextWordEnd(offset);

        public override int PreviousWordStart(int offset) => _layout.GetPreviousWordStart(offset);

        public override TextPosition MoveVisually(TextPosition position, bool toRight) => _layout.MoveVisually(position, toRight);

        public override bool IsRightToLeft(int piece) => _layout.Lines[piece].IsRightToLeft;

        public override int PieceOf(TextPosition position) => _layout.GetLineIndex(position);

        public override TextPosition LineStart(int piece) => _layout.GetLineStart(piece);

        public override TextPosition LineEnd(int piece) => _layout.GetLineEnd(piece);

        public override TextPosition LineLeft(int piece) => _layout.GetLineLeft(piece);

        public override TextPosition LineRight(int piece) => _layout.GetLineRight(piece);

        public override TextPosition HitTestPiece(int piece, float x) => _layout.HitTestLine(piece, x);

        public override Rect Caret(TextPosition position) => _layout.GetCaretBounds(position);
    }

    private sealed class ImageBox(ImageSource image) : Box
    {
        private Rect _bounds;

        public override int PieceCount => 1;

        public override void Arrange(FlowDocumentLayout layout)
        {
            var scale = Math.Min(1, Math.Min(ContentWidth / image.PixelWidth, layout._pageHeight / image.PixelHeight));
            var width = image.PixelWidth * scale;
            _bounds = new Rect((ContentWidth - width) / 2, 0, width, image.PixelHeight * scale);
            Height = _bounds.Height;
        }

        public override float PieceTop(int piece) => 0;

        public override float PieceBottom(int piece) => Height;

        public override int PieceStart(int piece) => 0;

        public override void Draw(FlowDocumentLayout layout, DrawingContext context, Point origin, int first, int count, FlowPaint paint) =>
            paint.DrawImage(context, image, new Rect(origin.X + _bounds.X, origin.Y + _bounds.Y, _bounds.Width, _bounds.Height));

        public override int HitTest(Point point) => point.X < _bounds.X + (_bounds.Width / 2) ? 0 : 1;

        public override int CharacterAt(Point point) => _bounds.Contains(point) ? 0 : -1;

        public override Rect Caret(int offset) => new(offset == 0 ? _bounds.X : _bounds.Right, 0, 0, Height);

        public override void Selection(int start, int end, List<Rect> bounds)
        {
            if (start < 1 && end > 0) bounds.Add(_bounds);
        }

        public override (int Start, int End) WordRange(int offset) => (0, 1);

        // One character, and one word: its text is the one U+FFFC.
        public override int NextBoundary(int offset) => 1;

        public override int PreviousBoundary(int offset) => 0;

        public override int NextWordEnd(int offset) => 1;

        public override int PreviousWordStart(int offset) => 0;

        public override TextPosition MoveVisually(TextPosition position, bool toRight)
        {
            var target = toRight ? 1 : 0;
            return position.Offset == target ? position : new TextPosition(target);
        }

        public override bool IsRightToLeft(int piece) => false;

        public override int PieceOf(TextPosition position) => 0;

        public override TextPosition LineStart(int piece) => new(0);

        public override TextPosition LineEnd(int piece) => new(1);

        public override TextPosition LineLeft(int piece) => new(0);

        public override TextPosition LineRight(int piece) => new(1);

        public override TextPosition HitTestPiece(int piece, float x) => new(HitTest(new Point(x, 0)));
    }

    private sealed class RuleBox(float fraction) : Box
    {
        public override int PieceCount => 1;

        public override void Arrange(FlowDocumentLayout layout) => Height = Math.Max(1, layout._em / 16);

        public override float PieceTop(int piece) => 0;

        public override float PieceBottom(int piece) => Height;

        public override int PieceStart(int piece) => 0;

        public override void Draw(FlowDocumentLayout layout, DrawingContext context, Point origin, int first, int count, FlowPaint paint)
        {
            var width = ContentWidth * fraction;
            context.FillRectangle(new Rect(origin.X + ((ContentWidth - width) / 2), origin.Y, width, Height), paint.Rule);
        }

        public override int HitTest(Point point) => 0;

        public override int CharacterAt(Point point) => -1;

        public override Rect Caret(int offset) => new(0, 0, 0, Height);

        public override void Selection(int start, int end, List<Rect> bounds)
        {
        }

        public override (int Start, int End) WordRange(int offset) => (0, 0);

        // No text: its one position, before the line feed after it, is all there is.
        public override int NextBoundary(int offset) => 0;

        public override int PreviousBoundary(int offset) => 0;

        public override int NextWordEnd(int offset) => 0;

        public override int PreviousWordStart(int offset) => 0;

        public override TextPosition MoveVisually(TextPosition position, bool toRight) => position;

        public override bool IsRightToLeft(int piece) => false;

        public override int PieceOf(TextPosition position) => 0;

        public override TextPosition LineStart(int piece) => new(0);

        public override TextPosition LineEnd(int piece) => new(0);

        public override TextPosition LineLeft(int piece) => new(0);

        public override TextPosition LineRight(int piece) => new(0);

        public override TextPosition HitTestPiece(int piece, float x) => new(0);
    }

    private sealed class TableBox : Box
    {
        private readonly TableBlock _table;
        private readonly TextLayout[][] _cells;
        private readonly float[] _natural;
        private readonly float[] _columns;
        private readonly float[] _rowTops;
        private readonly float _padX, _padY;
        private readonly List<Rect> _cellScratch = new();
        private bool _measured;

        public TableBox(TableBlock table, StyleCache styles, FlowSettings settings, FontLibrary fonts)
        {
            _table = table;
            _padX = CellPaddingX * settings.Size;
            _padY = CellPaddingY * settings.Size;
            _cells = new TextLayout[table.Rows.Length][];
            for (var r = 0; r < _cells.Length; r++)
            {
                var row = table.Rows[r];
                _cells[r] = new TextLayout[row.Length];
                for (var c = 0; c < row.Length; c++)
                {
                    var cell = row[c];
                    var layout = new TextLayout(fonts)
                    {
                        Alignment = cell.Alignment,
                        LineHeight = cell.LineHeight > 0 ? cell.LineHeight : settings.LineHeight,
                    };
                    layout.SetText(cell.Text, styles.Runs(cell, cell.Role == BlockRole.Heading ? FontRole.Heading : FontRole.Body), NaturalImages(cell));
                    _cells[r][c] = layout;
                }
            }
            _natural = new float[table.Columns];
            _columns = new float[table.Columns];
            _rowTops = new float[table.Rows.Length + 1];
        }

        public override int PieceCount => _cells.Length;

        public override void Arrange(FlowDocumentLayout layout)
        {
            // Each column as wide as its widest cell's text on one line; if they don't all fit, the width is shared in
            // proportion to that.
            if (!_measured)
            {
                _measured = true;
                foreach (var row in _cells)
                {
                    for (var c = 0; c < row.Length; c++)
                    {
                        row[c].MaxWidth = float.PositiveInfinity;
                        _natural[c] = Math.Max(_natural[c], row[c].Width + (2 * _padX));
                    }
                }
            }
            var total = _natural.Sum();
            for (var c = 0; c < _columns.Length; c++)
            {
                _columns[c] = total <= ContentWidth || total == 0 ? _natural[c] : _natural[c] * ContentWidth / total;
            }
            var top = 0f;
            for (var r = 0; r < _cells.Length; r++)
            {
                _rowTops[r] = top;
                var height = 0f;
                for (var c = 0; c < _cells[r].Length; c++)
                {
                    var width = Math.Max(0, _columns[c] - (2 * _padX));
                    _cells[r][c].MaxWidth = width;
                    FitImages(_cells[r][c], _table.Rows[r][c], width, layout._pageHeight);
                    height = Math.Max(height, _cells[r][c].Height);
                }
                top += height + (2 * _padY);
            }
            _rowTops[_cells.Length] = top;
            Height = top;
        }

        public override float PieceTop(int piece) => _rowTops[piece];

        public override float PieceBottom(int piece) => _rowTops[piece + 1];

        public override int PieceStart(int piece) => _table.CellStart(piece, 0);

        private float ColumnLeft(int column)
        {
            var x = 0f;
            for (var c = 0; c < column; c++) x += _columns[c];
            return x;
        }

        public override void Draw(FlowDocumentLayout layout, DrawingContext context, Point origin, int first, int count, FlowPaint paint)
        {
            for (var r = first; r < first + count; r++)
            {
                var x = 0f;
                for (var c = 0; c < _cells[r].Length; c++)
                {
                    var cellOrigin = new Point(origin.X + x + _padX, origin.Y + _rowTops[r] + _padY);
                    _cells[r][c].Draw(context, cellOrigin, paint.Palette);
                    DrawImages(_cells[r][c], _table.Rows[r][c], context, cellOrigin, 0, _cells[r][c].Lines.Length, paint);
                    x += _columns[c];
                }
            }
        }

        public override int HitTest(Point point)
        {
            var r = 0;
            while (r < _cells.Length - 1 && point.Y >= _rowTops[r + 1]) r++;
            var c = 0;
            while (c < _cells[r].Length - 1 && point.X >= ColumnLeft(c + 1)) c++;
            var cell = _cells[r][c];
            return _table.CellStart(r, c) + cell.HitTest(new Point(point.X - ColumnLeft(c) - _padX, point.Y - _rowTops[r] - _padY)).Offset;
        }

        public override int CharacterAt(Point point)
        {
            for (var r = 0; r < _cells.Length; r++)
            {
                if (point.Y < _rowTops[r] || point.Y >= _rowTops[r + 1]) continue;
                for (var c = 0; c < _cells[r].Length; c++)
                {
                    var left = ColumnLeft(c);
                    if (point.X < left || point.X >= left + _columns[c]) continue;
                    var local = _cells[r][c].GetCharacterAt(new Point(point.X - left - _padX, point.Y - _rowTops[r] - _padY));
                    return local < 0 ? -1 : _table.CellStart(r, c) + local;
                }
                return -1;
            }
            return -1;
        }

        /// <summary>The cell the offset is in, and the offset in it.</summary>
        private (int Row, int Column, int Offset) CellAt(int offset)
        {
            for (var r = 0; r < _cells.Length; r++)
            {
                for (var c = 0; c < _cells[r].Length; c++)
                {
                    var start = _table.CellStart(r, c);
                    if (offset <= start + _table.Rows[r][c].Text.Length) return (r, c, Math.Max(offset - start, 0));
                }
            }
            var last = _cells.Length - 1;
            return (last, _cells[last].Length - 1, _table.Rows[last][^1].Text.Length);
        }

        public override Rect Caret(int offset)
        {
            var (r, c, local) = CellAt(offset);
            var caret = _cells[r][c].GetCaretBounds(new TextPosition(local));
            return caret with { X = caret.X + ColumnLeft(c) + _padX, Y = caret.Y + _rowTops[r] + _padY };
        }

        public override void Selection(int start, int end, List<Rect> bounds)
        {
            var cell = _cellScratch;
            for (var r = 0; r < _cells.Length; r++)
            {
                for (var c = 0; c < _cells[r].Length; c++)
                {
                    var cellStart = _table.CellStart(r, c);
                    var length = _table.Rows[r][c].Text.Length;
                    if (end <= cellStart || start > cellStart + length) continue;
                    cell.Clear();
                    _cells[r][c].GetSelectionBounds(Math.Max(start - cellStart, 0), Math.Min(end - cellStart, length), cell);
                    foreach (var rect in cell) bounds.Add(new Rect(rect.X + ColumnLeft(c) + _padX, rect.Y + _rowTops[r] + _padY, rect.Width, rect.Height));
                }
            }
        }

        public override (int Start, int End) WordRange(int offset)
        {
            var (r, c, local) = CellAt(offset);
            var start = _table.CellStart(r, c);
            var (wordStart, wordEnd) = _cells[r][c].GetWordRange(new TextPosition(local));
            return (start + wordStart, start + wordEnd);
        }

        // Within a cell, its text layout's steps; between cells, over the tab or line feed that parts them.

        private int CellLength(int row, int column) => _table.Rows[row][column].Text.Length;

        private int TextLength
        {
            get
            {
                var last = _cells.Length - 1;
                return _table.CellStart(last, _cells[last].Length - 1) + CellLength(last, _cells[last].Length - 1);
            }
        }

        public override int NextBoundary(int offset)
        {
            var (r, c, local) = CellAt(offset);
            return local < CellLength(r, c) ? _table.CellStart(r, c) + _cells[r][c].GetNextGraphemeBoundary(local) : offset + 1;
        }

        public override int PreviousBoundary(int offset)
        {
            var (r, c, local) = CellAt(offset);
            return local > 0 ? _table.CellStart(r, c) + _cells[r][c].GetPreviousGraphemeBoundary(local) : offset - 1;
        }

        public override int NextWordEnd(int offset)
        {
            var (r, c, local) = CellAt(offset);
            while (true)
            {
                if (local < CellLength(r, c))
                {
                    var end = _cells[r][c].GetNextWordEnd(local);
                    if (end > local) return _table.CellStart(r, c) + end;
                }
                if (++c == _cells[r].Length)
                {
                    if (++r == _cells.Length) return TextLength;
                    c = 0;
                }
                local = 0;
            }
        }

        public override int PreviousWordStart(int offset)
        {
            var (r, c, local) = CellAt(offset);
            while (true)
            {
                if (local > 0)
                {
                    var start = _cells[r][c].GetPreviousWordStart(local);
                    if (start < local) return _table.CellStart(r, c) + start;
                }
                if (--c < 0)
                {
                    if (--r < 0) return 0;
                    c = _cells[r].Length - 1;
                }
                local = CellLength(r, c);
            }
        }

        /// <summary>Within the cell on the screen; off its ends, to the cell before or after in reading order.</summary>
        public override TextPosition MoveVisually(TextPosition position, bool toRight)
        {
            var (r, c, local) = CellAt(position.Offset);
            var start = _table.CellStart(r, c);
            var from = new TextPosition(local, local > 0 ? position.Affinity : CaretAffinity.Downstream);
            var moved = _cells[r][c].MoveVisually(from, toRight);
            if (moved != from) return new TextPosition(start + moved.Offset, moved.Affinity);
            if (toRight) return start + CellLength(r, c) < TextLength ? new TextPosition(start + CellLength(r, c) + 1) : position;
            return start > 0 ? new TextPosition(start - 1) : position;
        }

        public override bool IsRightToLeft(int piece) => false;

        public override int PieceOf(TextPosition position) => CellAt(position.Offset).Row;

        public override TextPosition LineStart(int piece) => new(_table.CellStart(piece, 0));

        public override TextPosition LineEnd(int piece)
        {
            var last = _cells[piece].Length - 1;
            return new TextPosition(_table.CellStart(piece, last) + CellLength(piece, last));
        }

        public override TextPosition LineLeft(int piece) => LineStart(piece);

        public override TextPosition LineRight(int piece) => LineEnd(piece);

        public override TextPosition HitTestPiece(int piece, float x) => new(HitTest(new Point(x, (_rowTops[piece] + _rowTops[piece + 1]) / 2)));
    }
}
