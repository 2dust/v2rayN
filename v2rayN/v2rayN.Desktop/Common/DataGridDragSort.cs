namespace v2rayN.Desktop.Common;

internal static class DataGridDragSort
{
    public static void Attach(DataGrid grid, IDataGridRowDropHandler handler,
        DataGridRowDragHandle handle = DataGridRowDragHandle.RowHeaderAndRow)
    {
        grid.CanUserReorderRows = true;
        grid.RowDragHandle = handle;
        if (handle is DataGridRowDragHandle.RowHeader or DataGridRowDragHandle.RowHeaderAndRow)
        {
            grid.RowDragHandleVisible = true;
        }
        grid.RowDragDropOptions = new DataGridRowDragDropOptions()
        {
            AllowedEffects = DragDropEffects.Move,
            DragSelectedRows = true,
            SuppressSelectionDragFromDragHandle = true,
        };
        grid.RowDropHandler = handler;
    }
}
