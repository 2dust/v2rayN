using Avalonia.Controls.DataGridFiltering;

namespace v2rayN.Desktop.Common;

public sealed class ColumnTextFilterContext : ReactiveObject
{
    private readonly IFilteringModel _model;
    private readonly object _columnId;
    private readonly string _propertyPath;
    private string _text = string.Empty;

    public ColumnTextFilterContext(IFilteringModel model, object columnId, string propertyPath)
    {
        _model = model;
        _columnId = columnId;
        _propertyPath = propertyPath;
    }

    public string Text
    {
        get => _text;
        set
        {
            var next = value ?? string.Empty;
            if (next == _text)
            {
                return;
            }
            this.RaiseAndSetIfChanged(ref _text, next);

            var text = next.Trim();
            if (text.Length == 0)
            {
                _model.Remove(_columnId);
                return;
            }
            _model.SetOrUpdate(new FilteringDescriptor(
                _columnId,
                FilteringOperator.Contains,
                _propertyPath,
                value: text,
                stringComparison: StringComparison.OrdinalIgnoreCase));
        }
    }
}
