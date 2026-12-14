using Microsoft.Maui.Controls.PlatformConfiguration;
using Microsoft.Maui.Controls.PlatformConfiguration.AndroidSpecific;
using AndroidPlat = Microsoft.Maui.Controls.PlatformConfiguration.Android;
namespace TheCircle;
public partial class App : Microsoft.Maui.Controls.Application
{
    public static Microsoft.Maui.Controls.TabbedPage Tabs;
    public App() { InitializeComponent(); UserAppTheme = AppTheme.Dark; }
    protected override Window CreateWindow(IActivationState state) => new Window(Hub.Joined ? Main() : new NavigationPage(new JoinPage()) { BarBackgroundColor = T.Bg, BarTextColor = Colors.White });
    public static Page Main()
    {
        Tabs = new Microsoft.Maui.Controls.TabbedPage { BarBackgroundColor = T.Card, SelectedTabColor = T.Red, UnselectedTabColor = T.Muted, Children = { new HomePage(), new EventsPage(), new ChatPage() } };
        Tabs.On<AndroidPlat>().SetToolbarPlacement(ToolbarPlacement.Bottom);
        return new NavigationPage(Tabs) { BarBackgroundColor = T.Bg, BarTextColor = Colors.White };
    }
    public static void Show() => Microsoft.Maui.Controls.Application.Current.Windows[0].Page = Main();
}
