package app.otpclipboard.companion;

import android.app.Notification;
import android.os.BatteryManager;
import android.os.Build;
import android.os.SystemClock;
import android.bluetooth.*;
import android.content.SharedPreferences;
import android.service.notification.*;
import org.json.JSONObject;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.*;

public final class RelayService extends NotificationListenerService {
    private static final UUID SERVICE = UUID.fromString("7e350598-7864-4c87-917b-60186c3818c4");
    private static RelayService instance;
    static volatile String status = "等待通知服务就绪";
    private Session session;

    static void restart() { if (instance != null) instance.reload(); }
    static boolean listenerReady() { return instance != null; }

    @Override public void onListenerConnected() { instance = this; reload(); }
    @Override public void onListenerDisconnected() { shutdown(); }
    @Override public void onDestroy() { shutdown(); super.onDestroy(); }

    private void shutdown() {
        if (instance == this) instance = null;
        if (session != null) session.stopRelay();
        session = null;
        status = "等待通知服务就绪";
    }

    private void reload() {
        if (session != null) session.stopRelay();
        session = null;
        SharedPreferences prefs = getSharedPreferences("relay", MODE_PRIVATE);
        if (!prefs.getBoolean("enabled", false)) return;
        var peer = prefs.getString("peer", "");
        var apps = prefs.getStringSet("apps", Collections.emptySet());
        if (peer.isEmpty() || apps.isEmpty()) return;
        session = new Session(getSystemService(BluetoothManager.class).getAdapter(),
            getSystemService(BatteryManager.class), peer, apps);
        session.start();
    }

    @Override public void onNotificationPosted(StatusBarNotification notice) {
        var active = session;
        if (active == null || !active.connected || !active.apps.contains(notice.getPackageName())) return;
        var n = notice.getNotification();
        if ((n.flags & (Notification.FLAG_GROUP_SUMMARY | Notification.FLAG_ONGOING_EVENT)) != 0) {
            withdraw(active, notice);
            return;
        }
        try {
            CharSequence title = n.extras.getCharSequence(Notification.EXTRA_TITLE, "");
            CharSequence body = n.extras.getCharSequence(Notification.EXTRA_BIG_TEXT);
            if (body == null) body = n.extras.getCharSequence(Notification.EXTRA_TEXT, "");
            if (title.length() > 1024 || body.length() > 8192 || title.length() + body.length() == 0) {
                withdraw(active, notice);
                return;
            }
            String category = n.category;
            String pkg = notice.getPackageName();
            if ("com.google.android.apps.messaging".equals(pkg) || "com.android.mms".equals(pkg)
                    || "com.samsung.android.messaging".equals(pkg)) category = "sms";
            byte[] frame = new JSONObject().put("Package", pkg)
                .put("Id", active.identifier(notice.getKey())).put("Category", category)
                .put("Title", title.toString()).put("Body", body.toString()).toString().getBytes(StandardCharsets.UTF_8);
            if (frame.length <= 32768) active.send(frame);
            else withdraw(active, notice);
        } catch (Exception ignored) { withdraw(active, notice); }
    }

    @Override public void onNotificationRemoved(StatusBarNotification notice) {
        var active = session;
        if (active == null || !active.connected || !active.apps.contains(notice.getPackageName())) return;
        withdraw(active, notice);
    }

    // 已推送的通知若更新为不可见、空内容或过大的版本，也撤销桌面的旧内容。
    private static void withdraw(Session active, StatusBarNotification notice) {
        String id = active.removeIdentifier(notice.getKey());
        if (id == null) return;
        try {
            active.send(new JSONObject().put("Package", notice.getPackageName()).put("Id", id)
                .put("Title", "").put("Body", "").put("Removed", true).toString().getBytes(StandardCharsets.UTF_8));
        } catch (Exception ignored) { /* 不记录通知数据。 */ }
    }

    private static final class Session extends Thread {
        final BluetoothAdapter adapter;
        final BatteryManager battery;
        final String peer;
        final Set<String> apps;
        final ArrayBlockingQueue<byte[]> queue = new ArrayBlockingQueue<>(32);
        // 系统通知键可能包含私人标签。仅在本次连接中分配随机标识，不传输原键。
        private final LinkedHashMap<String,String> identifiers = new LinkedHashMap<>();
        synchronized String identifier(String key) {
            if (identifiers.size() >= 512 && !identifiers.containsKey(key))
                identifiers.remove(identifiers.keySet().iterator().next());
            return identifiers.computeIfAbsent(key, k -> UUID.randomUUID().toString());
        }
        synchronized String removeIdentifier(String key) { return identifiers.remove(key); }
        volatile boolean stopped, connected;
        volatile BluetoothServerSocket listener;
        volatile BluetoothSocket client;

        Session(BluetoothAdapter adapter, BatteryManager battery, String peer, Set<String> apps) {
            this.adapter = adapter; this.battery = battery; this.peer = peer; this.apps = new HashSet<>(apps);
        }

        private byte[] deviceInfo() {
            try {
                int level = battery.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY);
                var info = new JSONObject().put("Manufacturer", Build.MANUFACTURER).put("Model", Build.MODEL);
                if (level >= 0 && level <= 100) info.put("Battery", level);
                return new JSONObject().put("Device", info).toString().getBytes(StandardCharsets.UTF_8);
            } catch (Exception unavailable) { return new byte[0]; }
        }

        synchronized void send(byte[] bytes) {
            if (!connected || stopped) return;
            if (!queue.offer(bytes)) { queue.poll(); queue.offer(bytes); }
        }

        synchronized void stopRelay() {
            stopped = true; connected = false;
            interrupt();
            try { if (listener != null) listener.close(); } catch (IOException ignored) {}
            try { if (client != null) client.close(); } catch (IOException ignored) {}
            queue.clear();
            identifiers.clear();
        }

        @Override public void run() {
            while (!stopped) {
                try (var server = adapter.listenUsingRfcommWithServiceRecord("OtpClipboard", SERVICE)) {
                    listener = server;
                    if (stopped) return;
                    status = "等待已选电脑连接";
                    while (!stopped) {
                        try (var socket = server.accept()) {
                            client = socket;
                            var remote = socket.getRemoteDevice();
                            if (stopped || !peer.equals(remote.getAddress()) ||
                                remote.getBondState() != BluetoothDevice.BOND_BONDED) continue;
                            DataOutputStream out = new DataOutputStream(socket.getOutputStream());
                            out.writeInt(0); out.flush();
                            connected = true;
                            status = "已连接 · 正在转发所选应用";
                            long nextInfo = 0;
                            while (!stopped) {
                                if (SystemClock.elapsedRealtime() >= nextInfo) {
                                    byte[] info = deviceInfo();
                                    out.writeInt(info.length); out.write(info); out.flush();
                                    nextInfo = SystemClock.elapsedRealtime() + 60000;
                                }
                                byte[] frame = queue.poll(15, TimeUnit.SECONDS);
                                if (stopped) break;
                                out.writeInt(frame == null ? 0 : frame.length);
                                if (frame != null) out.write(frame);
                                out.flush();
                            }
                        } finally {
                            synchronized (this) { connected = false; client = null; queue.clear(); identifiers.clear(); }
                        }
                    }
                } catch (InterruptedException e) { return; }
                catch (IOException | SecurityException e) {
                    if (stopped) return;
                    status = "等待蓝牙可用，请检查蓝牙开关及权限";
                    try { Thread.sleep(3000); } catch (InterruptedException interrupted) { return; }
                } finally { listener = null; }
            }
        }
    }
}
