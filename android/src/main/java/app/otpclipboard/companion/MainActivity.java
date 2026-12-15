package app.otpclipboard.companion;

import android.Manifest;
import android.app.Activity;
import android.app.NotificationManager;
import android.bluetooth.*;
import android.content.*;
import android.content.pm.*;
import android.graphics.Color;
import android.os.*;
import android.provider.Settings;
import android.view.View;
import android.view.WindowInsets;
import android.widget.*;
import java.util.*;

public final class MainActivity extends Activity {
    private final List<BluetoothDevice> paired = new ArrayList<>();
    private final List<String> apps = new ArrayList<>();
    private TextView status;
    private Spinner computers;
    private ListView sources;
    private SharedPreferences settings;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Runnable refresh = new Runnable() {
        public void run() {
            status.setText(!settings.getBoolean("enabled", false) ? "已停止转发"
                : !allowed() ? "请允许通知访问" : !canConnect() ? "请允许蓝牙连接" : RelayService.status);
            handler.postDelayed(this, 1500);
        }
    };

    private TextView text(LinearLayout layout, String value, int size) {
        TextView view = new TextView(this);
        view.setText(value);
        view.setTextSize(size);
        view.setTextColor(Color.rgb(37, 48, 68));
        view.setPadding(0, 12, 0, 12);
        layout.addView(view);
        return view;
    }

    private void button(LinearLayout parent, String label, View.OnClickListener click) {
        Button b = new Button(this);
        b.setText(label);
        b.setOnClickListener(click);
        parent.addView(b, new LinearLayout.LayoutParams(0, -2, 1));
    }

    private boolean allowed() {
        if (Build.VERSION.SDK_INT < 27) return RelayService.listenerReady();
        return getSystemService(NotificationManager.class).isNotificationListenerAccessGranted(
            new ComponentName(this, RelayService.class));
    }

    private boolean canConnect() {
        return Build.VERSION.SDK_INT < 31 ||
            checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED;
    }

    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        settings = getSharedPreferences("relay", MODE_PRIVATE);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        int p = (int)(16 * getResources().getDisplayMetrics().density);
        root.setPadding(p,p,p,p);
        root.setOnApplyWindowInsetsListener((v, insets) -> {
            if (Build.VERSION.SDK_INT >= 30) {
                var edges = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                v.setPadding(p + edges.left, p + edges.top, p + edges.right, p + edges.bottom);
            } else applyLegacyInsets(v, insets, p);
            return insets;
        });
        setContentView(root);
        text(root, "验证码剪贴板伴侣", 23);
        status = text(root, "", 16);
        text(root, "仅向选定电脑发送手机厂商、型号、电量和勾选应用的新通知。通知可能包含私人消息，系统隐藏的内容无法转发。", 14);
        LinearLayout row = new LinearLayout(this);
        root.addView(row);
        button(row, "通知访问", v -> startActivity(new Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)));
        button(row, "蓝牙配对", v -> {
            if (!canConnect()) requestPermissions(new String[]{Manifest.permission.BLUETOOTH_CONNECT}, 1);
            else startActivity(new Intent(Settings.ACTION_BLUETOOTH_SETTINGS));
        });
        computers = new Spinner(this);
        root.addView(computers, new LinearLayout.LayoutParams(-1, 3*p));
        text(root, "允许转发的应用", 16);
        sources = new ListView(this);
        sources.setChoiceMode(ListView.CHOICE_MODE_MULTIPLE);
        root.addView(sources, new LinearLayout.LayoutParams(-1,0,1));
        var labels = new ArrayList<String>();
        var pm = getPackageManager();
        var entries = pm.queryIntentActivities(new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER), 0);
        entries.sort(new ResolveInfo.DisplayNameComparator(pm));
        for (var entry : entries) {
            var pkg = entry.activityInfo.packageName;
            if (pkg.equals(getPackageName()) || apps.contains(pkg)) continue;
            apps.add(pkg);
            labels.add(entry.loadLabel(pm) + "\n" + pkg);
        }
        sources.setAdapter(new ArrayAdapter<>(this, android.R.layout.simple_list_item_multiple_choice, labels));
        var selected = settings.getStringSet("apps", Collections.emptySet());
        for (int i = 0; i < apps.size(); i++) sources.setItemChecked(i, selected.contains(apps.get(i)));
        var actions = new LinearLayout(this);
        root.addView(actions);
        button(actions, "停止转发", v -> {
            settings.edit().putBoolean("enabled", false).apply();
            RelayService.restart();
            status.setText("已停止转发");
        });
        button(actions, "保存并启用", v -> enable());
    }

    @SuppressWarnings("deprecation")
    private static void applyLegacyInsets(View v, WindowInsets insets, int p) {
        v.setPadding(p + insets.getSystemWindowInsetLeft(), p + insets.getSystemWindowInsetTop(),
            p + insets.getSystemWindowInsetRight(), p + insets.getSystemWindowInsetBottom());
    }

    private void enable() {
        int index = computers.getSelectedItemPosition() - 1;
        Set<String> selected = new HashSet<>();
        for (int i = 0; i < apps.size(); i++) if (sources.isItemChecked(i)) selected.add(apps.get(i));
        if (index < 0 || index >= paired.size() || selected.isEmpty() || !allowed() || !canConnect()) {
            Toast.makeText(this, "请授权通知和蓝牙，选择电脑并勾选应用", Toast.LENGTH_LONG).show();
            return;
        }
        settings.edit().putBoolean("enabled", true).putString("peer", paired.get(index).getAddress())
            .putStringSet("apps", selected).apply();
        RelayService.restart();
        Toast.makeText(this, "已保存，请在电脑上连接安卓伴侣", Toast.LENGTH_LONG).show();
    }

    private void devices() {
        var adapter = getSystemService(BluetoothManager.class).getAdapter();
        paired.clear();
        List<String> labels = new ArrayList<>();
        labels.add("选择已配对的电脑");
        int chosen = 0;
        try {
            if (canConnect() && adapter != null && adapter.isEnabled()) {
                for (var peer : adapter.getBondedDevices()) {
                    String name = peer.getName();
                    String address = peer.getAddress();
                    paired.add(peer);
                    labels.add((name == null || name.trim().isEmpty() ? "已配对设备" : name)
                        + " · " + address.substring(Math.max(0, address.length() - 5)));
                    if (address.equals(settings.getString("peer", ""))) chosen = paired.size();
                }
            }
        } catch (SecurityException denied) {
            paired.clear();
            labels.clear();
            labels.add("请先允许蓝牙连接");
            chosen = 0;
        }
        computers.setAdapter(new ArrayAdapter<>(this, android.R.layout.simple_spinner_dropdown_item, labels));
        computers.setSelection(chosen);
    }

    @Override protected void onResume() { super.onResume(); devices(); refresh.run(); }
    @Override protected void onPause() { handler.removeCallbacks(refresh); super.onPause(); }
    @Override public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(code, permissions, results);
        devices();
    }
}
