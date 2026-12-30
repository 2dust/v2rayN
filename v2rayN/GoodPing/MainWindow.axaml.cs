using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace GoodPing;

public sealed partial class MainWindow : Window
{
    public const double FullHeight = 720;

    private AppModel Model => (AppModel)DataContext!;

    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>On a small screen the window is lower, and the list of servers scrolls.</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (DataContext is AppModel { IsLogin: true })
        {
            Email.Focus();
        }
        if (Screens.ScreenFromWindow(this) is not { } screen)
        {
            return;
        }
        var area = screen.WorkingArea;
        var height = Math.Min(FullHeight, (area.Height / screen.Scaling) - 16);
        if (height < Height)
        {
            Height = height;
            Position = new Avalonia.PixelPoint(
                area.X + (int)((area.Width - (Width * screen.Scaling)) / 2),
                area.Y + (int)((area.Height - (height * screen.Scaling)) / 2));
        }
    }

    /// <summary>While connected, the window goes next to the clock and the connection stays.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (e.CloseReason == WindowCloseReason.WindowClosing && DataContext is AppModel { IsOff: false })
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    public void BringUp()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
    }

    private void DragWindow(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void Minimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();

    private async void Login(object? sender, RoutedEventArgs e) => await Model.Login();

    private void OpenSettings(object? sender, RoutedEventArgs e) => Model.OpenSettings();

    private void OpenHome(object? sender, RoutedEventArgs e) => Model.OpenHome();

    private void PickVip(object? sender, RoutedEventArgs e) => Model.PickTab(false);

    private void PickNim(object? sender, RoutedEventArgs e) => Model.PickTab(true);

    private void PickServer(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is ServerItem server)
        {
            Model.PickServer(server);
        }
    }

    private async void TestAll(object? sender, RoutedEventArgs e) => await Model.TestAll();

    private void Toggle(object? sender, RoutedEventArgs e) => Model.Toggle();

    private void AskLogout(object? sender, RoutedEventArgs e) => Model.AskLogout();

    private void Logout(object? sender, RoutedEventArgs e) => Model.Logout();

    private void ClosePopup(object? sender, RoutedEventArgs e) => Model.ClosePopup();

    private async void InstallUpdate(object? sender, RoutedEventArgs e) => await Model.InstallUpdate();

    private void OpenUpdateInBrowser(object? sender, RoutedEventArgs e) => Model.OpenUpdateInBrowser();

    private void PostponeUpdate(object? sender, RoutedEventArgs e) => Model.PostponeUpdate();

    private void OfferUpdate(object? sender, RoutedEventArgs e) => Model.OfferUpdate();

    private void Quit(object? sender, RoutedEventArgs e) => Model.Quit();

    private void OpenSupport(object? sender, RoutedEventArgs e) => Support.Open();
}
