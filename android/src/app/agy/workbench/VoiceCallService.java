package app.agy.workbench;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.os.Build;
import android.os.IBinder;

/**
 * 安卓实时语音通话前台保活服务：锁屏或切换其他应用时防止系统回收通话连接。
 */
public class VoiceCallService extends Service {
    private static final String CHANNEL_ID = "starry_voice_call_channel";
    private static final int NOTIF_ID = 7042;
    private static final String EXTRA_STATUS = "status";

    static void startCallKeepAlive(Context ctx, String statusText) {
        try {
            Intent i = new Intent(ctx, VoiceCallService.class);
            i.putExtra(EXTRA_STATUS, statusText == null || statusText.isEmpty() ? "正在与小伴实时语音通话 · 点击返回" : statusText);
            if (Build.VERSION.SDK_INT >= 26) {
                ctx.startForegroundService(i);
            } else {
                ctx.startService(i);
            }
        } catch (Exception ignored) {}
    }

    static void stopCallKeepAlive(Context ctx) {
        try {
            ctx.stopService(new Intent(ctx, VoiceCallService.class));
        } catch (Exception ignored) {}
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        String text = intent != null ? intent.getStringExtra(EXTRA_STATUS) : null;
        if (text == null || text.isEmpty()) text = "正在与小伴实时语音通话 · 点击返回";
        ensureChannel();

        Intent launch = new Intent(this, ChatActivity.class);
        launch.setFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        int piFlags = PendingIntent.FLAG_UPDATE_CURRENT | (Build.VERSION.SDK_INT >= 23 ? PendingIntent.FLAG_IMMUTABLE : 0);
        PendingIntent pi = PendingIntent.getActivity(this, 102, launch, piFlags);

        Notification.Builder nb = Build.VERSION.SDK_INT >= 26
                ? new Notification.Builder(this, CHANNEL_ID)
                : new Notification.Builder(this);
        Notification notif = nb
                .setContentTitle("星穹小伴 · 实时语音通话中")
                .setContentText(text)
                .setSmallIcon(android.R.drawable.stat_sys_phone_call)
                .setOngoing(true)
                .setContentIntent(pi)
                .build();
        startForeground(NOTIF_ID, notif);
        return START_NOT_STICKY;
    }

    private void ensureChannel() {
        if (Build.VERSION.SDK_INT < 26) return;
        NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        if (nm == null) return;
        NotificationChannel ch = new NotificationChannel(CHANNEL_ID, "实时语音通话保活", NotificationManager.IMPORTANCE_LOW);
        ch.setDescription("保持与小伴的实时语音通话在锁屏或后台不断线");
        ch.setSound(null, null);
        nm.createNotificationChannel(ch);
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }
}
