using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

// Value, Selection, Table and TableCell.
internal sealed partial class AtspiBridge
{
    /// <summary>A number within bounds: a slider's, a progress indicator's, a splitter's.</summary>
    private sealed class ValueInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.ValueInterface,
            properties:
            [
                new("MinimumValue", "d"), new("MaximumValue", "d"), new("MinimumIncrement", "d"),
                new("CurrentValue", "d", DBusPropertyAccess.ReadWrite), new("Text", "s"),
            ]);

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            var node = NodeAt(path).Node;
            var range = node.Range ?? default;
            switch (property.Name)
            {
                case "MinimumValue":
                    writer.WriteDouble(range.Minimum);
                    break;
                case "MaximumValue":
                    writer.WriteDouble(range.Maximum);
                    break;
                case "MinimumIncrement":
                    writer.WriteDouble(range.SmallChange);
                    break;
                case "CurrentValue":
                    writer.WriteDouble(range.Value);
                    break;
                case "Text":
                    writer.WriteString(node.Value ?? "");
                    break;
                default:
                    base.GetProperty(path, property, writer);
                    break;
            }
        }

        public override void SetProperty(string path, DBusPropertyInfo property, DBusValue value)
        {
            var node = NodeAt(path).Node;
            if (property.Name != "CurrentValue")
            {
                base.SetProperty(path, property, value);
                return;
            }
            var number = value.AsDouble();
            if (!double.IsFinite(number)) throw new DBusException(DBusErrors.InvalidArgs, "The value isn't a finite number.");
            if ((node.States & AccessibilityStates.Disabled) != 0 || !node.SetValue(number))
            {
                throw new DBusException(DBusErrors.Failed, "The value can't be set.");
            }
        }
    }

    // ---- Selection --------------------------------------------------------------------------------------------

    /// <summary>
    /// The choice a container holds among its children (a radio group's, a tab group's, a list's, a tree's, a table's
    /// rows): those chosen are selected. Choosing one is pressing it, as the user does; a choice is taken back only by
    /// choosing another, as the user's gestures do, so deselecting and clearing work only where nothing is to be undone.
    /// </summary>
    private sealed class SelectionInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.SelectionInterface,
            [
                new("GetSelectedChild", [Arg("index", "i")], [Arg("child", "(so)")]),
                new("SelectChild", [Arg("index", "i")], [Arg("done", "b")]),
                new("DeselectSelectedChild", [Arg("index", "i")], [Arg("done", "b")]),
                new("IsChildSelected", [Arg("index", "i")], [Arg("selected", "b")]),
                new("SelectAll", outArgs: [Arg("done", "b")]),
                new("ClearSelection", outArgs: [Arg("done", "b")]),
                new("DeselectChild", [Arg("index", "i")], [Arg("done", "b")]),
            ],
            properties: [new("NSelectedChildren", "i")]);

        public override bool HandleCall(DBusMethodCall call)
        {
            var obj = NodeAt(call.Path);
            var children = new List<IAccessibilityNode>();
            Bridge.ReadChildren(obj, children);
            TellChildren(obj, children);
            switch (call.Member)
            {
                case "GetSelectedChild":
                    {
                        var index = call.GetReader().ReadInt32();
                        IAccessibilityNode? found = null;
                        foreach (var child in children)
                        {
                            if (!IsChosenChild(child) || index-- != 0) continue;
                            found = child;
                            break;
                        }
                        ReplyRef(call, found is null ? null : Bridge.Meet(obj.Window, found));
                        return true;
                    }
                case "SelectChild":
                    {
                        var child = ChildAt(children, call.GetReader().ReadInt32());
                        Reply(call, child is not null && AtspiRoles.IsSelectable(child) && (AtspiRoles.IsChosen(child) || Perform(child, AccessibilityActions.Press)));
                        return true;
                    }
                case "IsChildSelected":
                    Reply(call, ChildAt(children, call.GetReader().ReadInt32()) is { } chosen && IsChosenChild(chosen));
                    return true;
                case "DeselectSelectedChild":
                    // A chosen child stays chosen until another is.
                    _ = call.GetReader().ReadInt32();
                    Reply(call, false);
                    return true;
                case "DeselectChild":
                    Reply(call, ChildAt(children, call.GetReader().ReadInt32()) is { } unchosen && !IsChosenChild(unchosen));
                    return true;
                case "SelectAll":
                    Reply(call, children.TrueForAll(child => !AtspiRoles.IsSelectable(child) || AtspiRoles.IsChosen(child)));
                    return true;
                case "ClearSelection":
                    Reply(call, !children.Exists(IsChosenChild));
                    return true;
                default:
                    return false;
            }
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            var obj = NodeAt(path);
            if (property.Name != "NSelectedChildren")
            {
                base.GetProperty(path, property, writer);
                return;
            }
            var children = new List<IAccessibilityNode>();
            Bridge.ReadChildren(obj, children);
            writer.WriteInt32(children.Count(IsChosenChild));
        }

        private static IAccessibilityNode? ChildAt(List<IAccessibilityNode> children, int index) =>
            index >= 0 && index < children.Count ? children[index] : null;

        private static bool IsChosenChild(IAccessibilityNode child) => AtspiRoles.IsSelectable(child) && AtspiRoles.IsChosen(child);
    }

    // ---- Table and TableCell ----------------------------------------------------------------------------------

    /// <summary>
    /// A table: its rows are its <see cref="AccessibilityRole.TableRow"/> children (those made: a long table makes the
    /// rows that show), each by its item's index, their cells by column, and the column headers its
    /// <see cref="AccessibilityRole.ColumnHeader"/> children. A cell's index is its row times the columns plus its
    /// column. Rows have no headers; columns aren't selected, rows are.
    /// </summary>
    private sealed class TableInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.TableInterface,
            [
                new("GetAccessibleAt", [Arg("row", "i"), Arg("column", "i")], [Arg("cell", "(so)")]),
                new("GetIndexAt", [Arg("row", "i"), Arg("column", "i")], [Arg("index", "i")]),
                new("GetRowAtIndex", [Arg("index", "i")], [Arg("row", "i")]),
                new("GetColumnAtIndex", [Arg("index", "i")], [Arg("column", "i")]),
                new("GetRowDescription", [Arg("row", "i")], [Arg("description", "s")]),
                new("GetColumnDescription", [Arg("column", "i")], [Arg("description", "s")]),
                new("GetRowExtentAt", [Arg("row", "i"), Arg("column", "i")], [Arg("extent", "i")]),
                new("GetColumnExtentAt", [Arg("row", "i"), Arg("column", "i")], [Arg("extent", "i")]),
                new("GetRowHeader", [Arg("row", "i")], [Arg("header", "(so)")]),
                new("GetColumnHeader", [Arg("column", "i")], [Arg("header", "(so)")]),
                new("GetSelectedRows", outArgs: [Arg("rows", "ai")]),
                new("GetSelectedColumns", outArgs: [Arg("columns", "ai")]),
                new("IsRowSelected", [Arg("row", "i")], [Arg("selected", "b")]),
                new("IsColumnSelected", [Arg("column", "i")], [Arg("selected", "b")]),
                new("IsSelected", [Arg("row", "i"), Arg("column", "i")], [Arg("selected", "b")]),
                new("AddRowSelection", [Arg("row", "i")], [Arg("done", "b")]),
                new("AddColumnSelection", [Arg("column", "i")], [Arg("done", "b")]),
                new("RemoveRowSelection", [Arg("row", "i")], [Arg("done", "b")]),
                new("RemoveColumnSelection", [Arg("column", "i")], [Arg("done", "b")]),
                new("GetRowColumnExtentsAtIndex", [Arg("index", "i")],
                    [Arg("found", "b"), Arg("row", "i"), Arg("column", "i"), Arg("row_extents", "i"), Arg("column_extents", "i"), Arg("selected", "b")]),
            ],
            properties:
            [
                new("NRows", "i"), new("NColumns", "i"), new("Caption", "(so)"), new("Summary", "(so)"),
                new("NSelectedRows", "i"), new("NSelectedColumns", "i"),
            ]);

        public override bool HandleCall(DBusMethodCall call)
        {
            var obj = NodeAt(call.Path);
            var table = obj.Node;
            var rows = Math.Max(table.ItemCount, 0);
            var columns = Math.Max(table.ColumnCount, 0);
            var reader = call.GetReader();
            switch (call.Member)
            {
                case "GetAccessibleAt":
                    {
                        int row = reader.ReadInt32(), column = reader.ReadInt32();
                        var cell = InTable(row, column, rows, columns) ? CellOf(table, row, column) : null;
                        ReplyRef(call, cell is null ? null : Bridge.Meet(obj.Window, cell));
                        return true;
                    }
                case "GetIndexAt":
                    {
                        int row = reader.ReadInt32(), column = reader.ReadInt32();
                        Reply(call, InTable(row, column, rows, columns) ? (int)Math.Min((long)row * columns + column, int.MaxValue) : -1);
                        return true;
                    }
                case "GetRowAtIndex":
                case "GetColumnAtIndex":
                    {
                        var index = reader.ReadInt32();
                        var inTable = index >= 0 && columns > 0 && index / columns < rows;
                        Reply(call, !inTable ? -1 : call.Member == "GetRowAtIndex" ? index / columns : index % columns);
                        return true;
                    }
                case "GetRowDescription":
                    _ = reader.ReadInt32();
                    Reply(call, "");
                    return true;
                case "GetColumnDescription":
                    {
                        var header = HeaderOf(table, reader.ReadInt32());
                        Reply(call, header is null ? "" : AtspiRoles.NameOf(header));
                        return true;
                    }
                case "GetRowExtentAt":
                case "GetColumnExtentAt":
                    {
                        int row = reader.ReadInt32(), column = reader.ReadInt32();
                        Reply(call, InTable(row, column, rows, columns) ? 1 : 0);
                        return true;
                    }
                case "GetRowHeader":
                    _ = reader.ReadInt32();
                    ReplyRef(call, null);
                    return true;
                case "GetColumnHeader":
                    {
                        var header = HeaderOf(table, reader.ReadInt32());
                        ReplyRef(call, header is null ? null : Bridge.Meet(obj.Window, header));
                        return true;
                    }
                case "GetSelectedRows":
                    {
                        var reply = call.CreateReply("ai");
                        reply.BeginArray();
                        foreach (var row in SelectedRows(table)) reply.WriteInt32(row);
                        reply.EndArray();
                        call.Reply(reply);
                        return true;
                    }
                case "GetSelectedColumns":
                    {
                        var reply = call.CreateReply("ai");
                        reply.BeginArray();
                        reply.EndArray();
                        call.Reply(reply);
                        return true;
                    }
                case "IsRowSelected":
                    Reply(call, RowOf(table, reader.ReadInt32()) is { } shown && AtspiRoles.IsChosen(shown));
                    return true;
                case "IsSelected":
                    {
                        int row = reader.ReadInt32(), column = reader.ReadInt32();
                        Reply(call, InTable(row, column, rows, columns) && RowOf(table, row) is { } cellRow && AtspiRoles.IsChosen(cellRow));
                        return true;
                    }
                case "IsColumnSelected":
                case "AddColumnSelection":
                case "RemoveColumnSelection":
                case "RemoveRowSelection":
                    _ = reader.ReadInt32();
                    Reply(call, false);
                    return true;
                case "AddRowSelection":
                    Reply(call, RowOf(table, reader.ReadInt32()) is { } added && (AtspiRoles.IsChosen(added) || Perform(added, AccessibilityActions.Press)));
                    return true;
                case "GetRowColumnExtentsAtIndex":
                    {
                        var index = reader.ReadInt32();
                        var found = index >= 0 && columns > 0 && index / columns < rows;
                        var row = found ? index / columns : 0;
                        var reply = call.CreateReply("biiiib");
                        reply.WriteBoolean(found);
                        reply.WriteInt32(row);
                        reply.WriteInt32(found ? index % columns : 0);
                        reply.WriteInt32(found ? 1 : 0);
                        reply.WriteInt32(found ? 1 : 0);
                        reply.WriteBoolean(found && RowOf(table, row) is { } indexRow && AtspiRoles.IsChosen(indexRow));
                        call.Reply(reply);
                        return true;
                    }
                default:
                    return false;
            }
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            var table = NodeAt(path).Node;
            switch (property.Name)
            {
                case "NRows":
                    writer.WriteInt32(Math.Max(table.ItemCount, 0));
                    break;
                case "NColumns":
                    writer.WriteInt32(Math.Max(table.ColumnCount, 0));
                    break;
                case "Caption":
                case "Summary":
                    Bridge.WriteRef(writer, null);
                    break;
                case "NSelectedRows":
                    writer.WriteInt32(SelectedRows(table).Count);
                    break;
                case "NSelectedColumns":
                    writer.WriteInt32(0);
                    break;
                default:
                    base.GetProperty(path, property, writer);
                    break;
            }
        }

        private static bool InTable(int row, int column, int rows, int columns) => row >= 0 && column >= 0 && row < rows && column < columns;

        private static List<int> SelectedRows(IAccessibilityNode table)
        {
            var rows = new List<int>();
            foreach (var child in Children(table))
            {
                if (child.Role == AccessibilityRole.TableRow && child.ItemIndex >= 0 && AtspiRoles.IsChosen(child)) rows.Add(child.ItemIndex);
            }
            rows.Sort();
            return rows;
        }
    }

    /// <summary>A table's cell: where it is (its row's item, its column), and the header of its column.</summary>
    private sealed class TableCellInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.TableCellInterface,
            [
                new("GetRowHeaderCells", outArgs: [Arg("cells", "a(so)")]),
                new("GetColumnHeaderCells", outArgs: [Arg("cells", "a(so)")]),
                new("GetRowColumnSpan", outArgs: [Arg("row", "i"), Arg("column", "i"), Arg("row_span", "i"), Arg("column_span", "i")]),
            ],
            properties: [new("ColumnSpan", "i"), new("Position", "(ii)"), new("RowSpan", "i"), new("Table", "(so)")]);

        public override bool HandleCall(DBusMethodCall call)
        {
            var obj = NodeAt(call.Path);
            var cell = obj.Node;
            switch (call.Member)
            {
                case "GetRowHeaderCells":
                    ReplyRefs(call, []);
                    return true;
                case "GetColumnHeaderCells":
                    {
                        var header = cell.Parent?.Parent is { } table ? HeaderOf(table, cell.ColumnIndex) : null;
                        ReplyRefs(call, header is null ? [] : [Bridge.Meet(obj.Window, header)]);
                        return true;
                    }
                case "GetRowColumnSpan":
                    {
                        var reply = call.CreateReply("iiii");
                        reply.WriteInt32(cell.Parent?.ItemIndex ?? -1);
                        reply.WriteInt32(cell.ColumnIndex);
                        reply.WriteInt32(1);
                        reply.WriteInt32(1);
                        call.Reply(reply);
                        return true;
                    }
                default:
                    return false;
            }
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            var obj = NodeAt(path);
            var cell = obj.Node;
            switch (property.Name)
            {
                case "ColumnSpan":
                case "RowSpan":
                    writer.WriteInt32(1);
                    break;
                case "Position":
                    writer.BeginStruct();
                    writer.WriteInt32(cell.Parent?.ItemIndex ?? -1);
                    writer.WriteInt32(cell.ColumnIndex);
                    writer.EndStruct();
                    break;
                case "Table":
                    Bridge.WriteRef(writer, cell.Parent?.Parent is { } table ? Bridge.Meet(obj.Window, table) : null);
                    break;
                default:
                    base.GetProperty(path, property, writer);
                    break;
            }
        }
    }

    private static List<IAccessibilityNode> Children(IAccessibilityNode node)
    {
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        return children;
    }

    /// <summary>The table's row showing item <paramref name="row"/>, or null when it isn't made.</summary>
    private static IAccessibilityNode? RowOf(IAccessibilityNode table, int row)
    {
        if (row < 0) return null;
        foreach (var child in Children(table))
        {
            if (child.Role == AccessibilityRole.TableRow && child.ItemIndex == row) return child;
        }
        return null;
    }

    /// <summary>The cell in <paramref name="column"/> of the row showing item <paramref name="row"/>, or null when that row isn't made.</summary>
    private static IAccessibilityNode? CellOf(IAccessibilityNode table, int row, int column)
    {
        if (RowOf(table, row) is not { } found) return null;
        foreach (var cell in Children(found))
        {
            if (cell.Role == AccessibilityRole.Cell && cell.ColumnIndex == column) return cell;
        }
        return null;
    }

    /// <summary>The header of <paramref name="column"/>, or null.</summary>
    private static IAccessibilityNode? HeaderOf(IAccessibilityNode table, int column)
    {
        if (column < 0) return null;
        foreach (var child in Children(table))
        {
            if (child.Role == AccessibilityRole.ColumnHeader && child.ColumnIndex == column) return child;
        }
        return null;
    }
}
