using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace Shadow.Detector.Android;

[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMediaProjection)]
public sealed class ProjectionHoldService : Service
{
    private const string ChannelId = "shadow-detector-listen";
    private const int NotificationId = 41;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var notification = BuildNotification();
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
            StartForeground(NotificationId, notification, ForegroundService.TypeMediaProjection);
        else
            StartForeground(NotificationId, notification);

        return StartCommandResult.Sticky;
    }

    private Notification BuildNotification()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            var manager = (NotificationManager?)GetSystemService(NotificationService);
            manager?.CreateNotificationChannel(new NotificationChannel(ChannelId, "Shadow Detector", NotificationImportance.Low)
            {
                Description = "Microphone and speaker capture while listening"
            });
        }

        var builder = OperatingSystem.IsAndroidVersionAtLeast(26)
            ? new Notification.Builder(this, ChannelId)
            : new Notification.Builder(this);

        return builder
            .SetContentTitle("Shadow Detector")!
            .SetContentText("Listen and probe are running")!
            .SetSmallIcon(global::Android.Resource.Drawable.StatNotifyMore)!
            .SetOngoing(true)!
            .Build()!;
    }
}
