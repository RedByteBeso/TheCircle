using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;
namespace TheCircle;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle savedInstanceState)
    {
        base.OnCreate(savedInstanceState); Notifier.Channels(this);
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu && CheckSelfPermission("android.permission.POST_NOTIFICATIONS") != Permission.Granted)
            RequestPermissions(new[] { "android.permission.POST_NOTIFICATIONS" }, 1);
    }
    protected override void OnResume() { base.OnResume(); Hub.Foreground = true; Hub.Start(); Notifier.StartSync(this); }
    protected override void OnPause() { base.OnPause(); Hub.Foreground = false; }
}

[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeSpecialUse)]
public class SyncService : Service
{
    public override IBinder OnBind(Intent intent) => null;
    public override StartCommandResult OnStartCommand(Intent intent, StartCommandFlags flags, int startId)
    {
        Notifier.Channels(this);
        var b = new NotificationCompat.Builder(this, "sync");
        b.SetSmallIcon(Resources.GetIdentifier("ic_notify", "drawable", PackageName)); b.SetContentTitle("The Circle"); b.SetContentText("Listening for messages and events"); b.SetOngoing(true);
        StartForeground(1, b.Build(), ForegroundService.TypeSpecialUse);
        Hub.Start();
        return StartCommandResult.Sticky;
    }
}

public static class Notifier
{
    public static void Channels(Context c)
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O) return;
        var nm = (NotificationManager)c.GetSystemService(Context.NotificationService);
        if (nm.GetNotificationChannel("chat") != null) return;
        nm.CreateNotificationChannel(new NotificationChannel("chat", "Chat messages", NotificationImportance.High));
        nm.CreateNotificationChannel(new NotificationChannel("events", "Events & reminders", NotificationImportance.High));
        nm.CreateNotificationChannel(new NotificationChannel("sync", "Background sync", NotificationImportance.Low));
    }
    public static void StartSync(Context c) { if (!Hub.Joined) return; try { c.StartForegroundService(new Intent(c, typeof(SyncService))); } catch { } }
    public static void Show(string key, string title, string text, string channel)
    {
        var c = Android.App.Application.Context; Channels(c);
        var open = c.PackageManager.GetLaunchIntentForPackage(c.PackageName);
        var tap = PendingIntent.GetActivity(c, 0, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var b = new NotificationCompat.Builder(c, channel);
        b.SetSmallIcon(c.Resources.GetIdentifier("ic_notify", "drawable", c.PackageName)); b.SetColor(unchecked((int)0xFFEF4444));
        b.SetContentTitle(title); b.SetContentText(text); b.SetStyle(new NotificationCompat.BigTextStyle().BigText(text));
        b.SetPriority(NotificationCompat.PriorityHigh); b.SetDefaults(NotificationCompat.DefaultAll); b.SetAutoCancel(true); b.SetContentIntent(tap);
        ((NotificationManager)c.GetSystemService(Context.NotificationService)).Notify(Math.Abs(key.GetHashCode()) % 100000 + 10, b.Build());
    }
}
