using Semi.Avalonia;

namespace v2rayN.Desktop.ViewModels;

public partial class ThemeSettingViewModel : MyReactiveObject
{
    private const double DefaultFontSize = 14.0;

    [Reactive] public partial string CurrentTheme { get; set; }

    [Reactive] public partial int CurrentFontSize { get; set; }

    [Reactive] public partial string CurrentLanguage { get; set; }

    public ThemeSettingViewModel()
    {
        _config = ConfigTextHandler.Config;

        BindingUI();
        RestoreUI();
    }

    private void RestoreUI()
    {
        ModifyTheme();
        ModifyFontFamily();
        ModifyFontSize();
    }

    private void BindingUI()
    {
        CurrentTheme = _config.UiItem.CurrentTheme;
        CurrentFontSize = _config.UiItem.CurrentFontSize;
        CurrentLanguage = _config.UiItem.CurrentLanguage;

        // Set Default Value
        ModifyFontSizeEx(DefaultFontSize);

        this.WhenAnyValue(x => x.CurrentTheme)
            .Where(y => y.IsNotEmpty())
            .SubscribeAsync(async _ =>
            {
                if (_config.UiItem.CurrentTheme != CurrentTheme)
                {
                    _config.UiItem.CurrentTheme = CurrentTheme;
                    ModifyTheme();
                    await ConfigTextHandler.SaveConfig();
                }
            });

        this.WhenAnyValue(x => x.CurrentFontSize)
            .Where(y => y > 0)
            .SubscribeAsync(async _ =>
            {
                if (_config.UiItem.CurrentFontSize != CurrentFontSize && CurrentFontSize >= Global.MinFontSize)
                {
                    _config.UiItem.CurrentFontSize = CurrentFontSize;
                    ModifyFontSize();
                    await ConfigTextHandler.SaveConfig();
                }
            });

        this.WhenAnyValue(x => x.CurrentLanguage)
            .Where(y => !y.IsNullOrEmpty())
            .SubscribeAsync(async _ =>
            {
                if (CurrentLanguage.IsNotEmpty() && _config.UiItem.CurrentLanguage != CurrentLanguage)
                {
                    _config.UiItem.CurrentLanguage = CurrentLanguage;
                    Thread.CurrentThread.CurrentUICulture = new(CurrentLanguage);
                    await ConfigTextHandler.SaveConfig();
                    NoticeManager.Instance.Enqueue(ResUI.NeedRebootTips);
                }
            });
    }

    private void ModifyTheme()
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }
        app.RequestedThemeVariant = CurrentTheme switch
        {
            nameof(ETheme.Dark) => ThemeVariant.Dark,
            nameof(ETheme.Light) => ThemeVariant.Light,
            nameof(ETheme.Aquatic) => SemiTheme.Aquatic,
            nameof(ETheme.Desert) => SemiTheme.Desert,
            nameof(ETheme.Dusk) => SemiTheme.Dusk,
            nameof(ETheme.NightSky) => SemiTheme.NightSky,
            _ => ThemeVariant.Default,
        };
    }

    private void ModifyFontSize()
    {
        double size = CurrentFontSize;
        if (size < Global.MinFontSize)
        {
            return;
        }
        try
        {
            ApplyFontScaleFromRegular(size);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("ApplyFontScaleFromRegular", ex);
            return;
        }
        ModifyFontSizeEx(size);
    }

    private void ModifyFontSizeEx(double size)
    {
        //DataGrid
        var rowHeight = 20 + (size / 2);
        Application.Current!.Resources["DataGridRowHeight"] = rowHeight;
    }

    private void ModifyFontFamily()
    {
        var currentFontFamily = _config.UiItem.CurrentFontFamily;
        if (currentFontFamily.IsNullOrEmpty())
        {
            return;
        }

        try
        {
            Application.Current!.Resources["DefaultFontFamily"] = new FontFamily(currentFontFamily);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("ModifyFontFamily", ex);
        }
    }

    private static readonly Dictionary<List<string>, double> BaseFontSizes =
        new()
        {
            [["SemiFontSizeSmall", "LabelTagFontSize", "TextBlockCodeFontSize", "RadioButtonButtonSmallFontSize", "CommandBarButtonLabelFontSize", "ToggleSwitchDefaultFontSize"]] = 12.0,
            [["SemiFontSizeRegular", "DefaultFontSize", "MenuFlyoutFontSize", "RadioButtonFontSize", "TextBlockFontSize", "NotificationCardMessageFontSize", "ButtonDefaultFontSize", "ToggleSwitchLargeFontSize", "CheckBoxFontSize", "ToggleButtonDefaultFontSize", "HyperlinkButtonFontSize"]] = 14.0,
            [["SemiFontSizeHeader6", "DrawerPageTitleFontSize", "NotificationCardTitleFontSize"]] = 16.0,
            [["SemiFontSizeHeader5"]] = 18.0,
            [["SemiFontSizeHeader4", "NotificationCardIconWidth", "NotificationCardIconHeight"]] = 20.0,
            [["SemiFontSizeHeader3"]] = 24.0,
            [["SemiFontSizeHeader2"]] = 28.0,
            [["SemiFontSizeHeader1"]] = 32.0,
        };

    private static void ApplyFontScaleFromRegular(
        double targetRegularFontSize,
        double? maxScale = null,
        double roundToStep = 0.5)
    {
        if (double.IsNaN(targetRegularFontSize)
            || double.IsInfinity(targetRegularFontSize)
            || targetRegularFontSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetRegularFontSize));
        }

        var scale = targetRegularFontSize / DefaultFontSize;
        if (maxScale is { } cap and > 0)
        {
            scale = Math.Min(scale, cap);
        }

        var resources = Application.Current?.Resources
            ?? throw new InvalidOperationException("Application.Current is null.");

        foreach (var (key, baseSize) in BaseFontSizes)
        {
            var value = key.Contains("SemiFontSizeRegular")
                ? targetRegularFontSize
                : baseSize * scale;

            if (roundToStep > 0)
            {
                value = Math.Round(value / roundToStep, MidpointRounding.AwayFromZero) * roundToStep;
            }

            foreach (var k in key)
            {
                resources[k] = value;
            }
        }
    }
}
