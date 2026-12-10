package app.agy.workbench;

import android.app.Activity;
import android.app.Dialog;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.os.Handler;
import android.text.TextUtils;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.Window;
import android.view.WindowManager;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicReference;
import org.json.JSONArray;
import org.json.JSONObject;

/**
 * 原生安卓 Grok Bot 云电脑工作站对话框：
 * 1. 实时低带宽云电脑画面流（按需推帧）+ 精准触控点击/双击/右键/滚轮/中文输入 + 一键接管与交还 Bot
 * 2. 7x24 云端定时巡检（Routines）管理（查看/新建/开关/立即运行/删除）
 */
final class CloudWorkstationDialogs {
    private CloudWorkstationDialogs() {}

    static void openLiveCloudDesktop(
            final Activity host,
            final Link link,
            final ExecutorService jobs,
            final Handler main,
            final boolean startTakeover,
            final String initialUrl
    ) {
        if (link == null) {
            Toast.makeText(host, "尚未连接云端工作站。", Toast.LENGTH_SHORT).show();
            return;
        }
        final Dialog dlg = new Dialog(host, android.R.style.Theme_Black_NoTitleBar_Fullscreen);
        dlg.requestWindowFeature(Window.FEATURE_NO_TITLE);

        LinearLayout root = new LinearLayout(host);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(StudioTheme.STATUS_BAR);
        int pad = StudioTheme.dp(host, 10);

        // 顶部状态与接管控制栏
        LinearLayout topBar = new LinearLayout(host);
        topBar.setOrientation(LinearLayout.HORIZONTAL);
        topBar.setGravity(Gravity.CENTER_VERTICAL);
        topBar.setBackgroundColor(StudioTheme.SIDEBAR_BG);
        topBar.setPadding(pad, StudioTheme.dp(host, 8), pad, StudioTheme.dp(host, 8));

        LinearLayout titleCol = new LinearLayout(host);
        titleCol.setOrientation(LinearLayout.VERTICAL);
        final TextView titleTv = new TextView(host);
        titleTv.setText("🖥 实时云电脑 · LIVE");
        titleTv.setTextColor(StudioTheme.TEXT_PRIMARY);
        titleTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f);
        titleTv.setTypeface(null, Typeface.BOLD);
        final TextView subTv = new TextView(host);
        subTv.setText("正在连接实时桌面画面…");
        subTv.setTextColor(StudioTheme.TEXT_SECONDARY);
        subTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.2f);
        subTv.setSingleLine(true);
        subTv.setEllipsize(TextUtils.TruncateAt.END);
        titleCol.addView(titleTv);
        titleCol.addView(subTv);
        topBar.addView(titleCol, new LinearLayout.LayoutParams(0, -2, 1f));

        final TextView takeoverBtn = StudioTheme.pillButton(
                host, startTakeover ? "🤖 交还 Bot" : "✋ 接管控制",
                StudioTheme.WAITING_BG, StudioTheme.WAITING_BORDER, StudioTheme.WAITING_TEXT, 14f);
        takeoverBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
        LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(-2, -2);
        tlp.rightMargin = StudioTheme.dp(host, 6);
        topBar.addView(takeoverBtn, tlp);

        TextView closeBtn = StudioTheme.pillButton(
                host, "关闭", StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, StudioTheme.TEXT_SECONDARY, 14f);
        closeBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
        closeBtn.setOnClickListener(v -> dlg.dismiss());
        topBar.addView(closeBtn);
        root.addView(topBar, new LinearLayout.LayoutParams(-1, -2));

        // Bot 请求接管横幅
        final LinearLayout botBanner = new LinearLayout(host);
        botBanner.setOrientation(LinearLayout.HORIZONTAL);
        botBanner.setGravity(Gravity.CENTER_VERTICAL);
        botBanner.setBackgroundColor(0xFF2D210B);
        botBanner.setPadding(pad, StudioTheme.dp(host, 7), pad, StudioTheme.dp(host, 7));
        botBanner.setVisibility(View.GONE);
        final TextView botReasonTv = new TextView(host);
        botReasonTv.setTextColor(StudioTheme.WAITING_TEXT);
        botReasonTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
        botBanner.addView(botReasonTv, new LinearLayout.LayoutParams(0, -2, 1f));
        TextView handBackBtn = StudioTheme.pillButton(
                host, "✅ 弄好了，交还 Bot", 0xFF14352A, 0xFF257A5E, 0xFF6EE7B7, 12f);
        handBackBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        botBanner.addView(handBackBtn);
        root.addView(botBanner, new LinearLayout.LayoutParams(-1, -2));

        // 云端 Chrome 快速网址栏
        LinearLayout urlBar = new LinearLayout(host);
        urlBar.setOrientation(LinearLayout.HORIZONTAL);
        urlBar.setGravity(Gravity.CENTER_VERTICAL);
        urlBar.setBackgroundColor(StudioTheme.STAGE_TOP);
        urlBar.setPadding(pad, StudioTheme.dp(host, 6), pad, StudioTheme.dp(host, 6));
        final EditText urlInput = new EditText(host);
        urlInput.setHint("🌐 输入网址直接在云电脑 Chrome 打开…");
        urlInput.setHintTextColor(StudioTheme.TEXT_MUTED);
        urlInput.setTextColor(StudioTheme.TEXT_PRIMARY);
        urlInput.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        urlInput.setSingleLine(true);
        urlInput.setBackground(StudioTheme.roundRect(host, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, 10f, 1f));
        urlInput.setPadding(StudioTheme.dp(host, 10), StudioTheme.dp(host, 6), StudioTheme.dp(host, 10), StudioTheme.dp(host, 6));
        if (initialUrl != null && !initialUrl.trim().isEmpty()) {
            urlInput.setText(initialUrl.trim());
        }
        LinearLayout.LayoutParams ulp = new LinearLayout.LayoutParams(0, -2, 1f);
        ulp.rightMargin = StudioTheme.dp(host, 6);
        urlBar.addView(urlInput, ulp);
        TextView goUrlBtn = StudioTheme.pillButton(
                host, "打开", StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 10f);
        goUrlBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
        urlBar.addView(goUrlBtn);
        root.addView(urlBar, new LinearLayout.LayoutParams(-1, -2));

        // 实时交互屏幕画布
        final FrameLayout stage = new FrameLayout(host);
        stage.setBackgroundColor(Color.BLACK);
        final ImageView screenIv = new ImageView(host);
        screenIv.setScaleType(ImageView.ScaleType.FIT_CENTER);
        stage.addView(screenIv, new FrameLayout.LayoutParams(-1, -1));

        final TextView placeholderTv = new TextView(host);
        placeholderTv.setText("正在拉取云电脑实时画面…\n点击画面任意位置可直接操作云电脑");
        placeholderTv.setTextColor(StudioTheme.TEXT_SECONDARY);
        placeholderTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
        placeholderTv.setGravity(Gravity.CENTER);
        stage.addView(placeholderTv, new FrameLayout.LayoutParams(-1, -1));

        final View tapDot = new View(host);
        tapDot.setBackground(StudioTheme.roundRect(host, 0x66F59E0B, StudioTheme.WAITING_TEXT, 20f, 2f));
        tapDot.setVisibility(View.GONE);
        int dotPx = StudioTheme.dp(host, 26);
        stage.addView(tapDot, new FrameLayout.LayoutParams(dotPx, dotPx));

        root.addView(stage, new LinearLayout.LayoutParams(-1, 0, 1f));

        // 底部远程键盘与快捷手势栏
        LinearLayout dock = new LinearLayout(host);
        dock.setOrientation(LinearLayout.VERTICAL);
        dock.setBackgroundColor(StudioTheme.SIDEBAR_BG);
        dock.setPadding(pad, StudioTheme.dp(host, 7), pad, StudioTheme.dp(host, 9));

        LinearLayout typeRow = new LinearLayout(host);
        typeRow.setOrientation(LinearLayout.HORIZONTAL);
        typeRow.setGravity(Gravity.CENTER_VERTICAL);
        final EditText typeInput = new EditText(host);
        typeInput.setHint("⌨️ 输入文字发送到云电脑（支持中文）…");
        typeInput.setHintTextColor(StudioTheme.TEXT_MUTED);
        typeInput.setTextColor(StudioTheme.TEXT_PRIMARY);
        typeInput.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        typeInput.setSingleLine(true);
        typeInput.setBackground(StudioTheme.roundRect(host, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, 10f, 1f));
        typeInput.setPadding(StudioTheme.dp(host, 10), StudioTheme.dp(host, 6), StudioTheme.dp(host, 10), StudioTheme.dp(host, 6));
        LinearLayout.LayoutParams tipLp = new LinearLayout.LayoutParams(0, -2, 1f);
        tipLp.rightMargin = StudioTheme.dp(host, 6);
        typeRow.addView(typeInput, tipLp);

        TextView sendTxtBtn = StudioTheme.pillButton(
                host, "输入", StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, StudioTheme.TEXT_PRIMARY, 10f);
        sendTxtBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
        LinearLayout.LayoutParams sblp = new LinearLayout.LayoutParams(-2, -2);
        sblp.rightMargin = StudioTheme.dp(host, 5);
        typeRow.addView(sendTxtBtn, sblp);

        TextView sendEnterBtn = StudioTheme.pillButton(
                host, "回车发送", StudioTheme.NEBULA_SOFT, StudioTheme.NEBULA_BORDER, StudioTheme.BUBBLE_TEXT, 10f);
        sendEnterBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
        typeRow.addView(sendEnterBtn);
        dock.addView(typeRow, new LinearLayout.LayoutParams(-1, -2));

        HorizontalScrollView keysScroll = new HorizontalScrollView(host);
        keysScroll.setHorizontalScrollBarEnabled(false);
        LinearLayout keysRow = new LinearLayout(host);
        keysRow.setPadding(0, StudioTheme.dp(host, 7), 0, 0);

        final AtomicReference<String> clickMode = new AtomicReference<>("click");
        final AtomicBoolean takeoverActive = new AtomicBoolean(startTakeover);
        final AtomicBoolean closed = new AtomicBoolean(false);
        final AtomicInteger lastSeq = new AtomicInteger(0);
        final AtomicReference<Bitmap> currentBmp = new AtomicReference<>(null);

        final TextView modeClickBtn = StudioTheme.pillButton(host, "单点", StudioTheme.NEBULA_SOFT, StudioTheme.NEBULA_BORDER, StudioTheme.BUBBLE_TEXT, 10f);
        final TextView modeDblBtn = StudioTheme.pillButton(host, "双击", StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, StudioTheme.TEXT_SECONDARY, 10f);
        final TextView modeRightBtn = StudioTheme.pillButton(host, "右键", StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, StudioTheme.TEXT_SECONDARY, 10f);

        Runnable refreshModeBtns = () -> {
            String m = clickMode.get();
            modeClickBtn.setBackground(StudioTheme.roundRect(host, "click".equals(m) ? StudioTheme.NEBULA_SOFT : StudioTheme.PANEL_SECONDARY,
                    "click".equals(m) ? StudioTheme.NEBULA_BORDER : StudioTheme.BORDER, 10f, 1f));
            modeDblBtn.setBackground(StudioTheme.roundRect(host, "double_click".equals(m) ? StudioTheme.NEBULA_SOFT : StudioTheme.PANEL_SECONDARY,
                    "double_click".equals(m) ? StudioTheme.NEBULA_BORDER : StudioTheme.BORDER, 10f, 1f));
            modeRightBtn.setBackground(StudioTheme.roundRect(host, "right_click".equals(m) ? StudioTheme.NEBULA_SOFT : StudioTheme.PANEL_SECONDARY,
                    "right_click".equals(m) ? StudioTheme.NEBULA_BORDER : StudioTheme.BORDER, 10f, 1f));
        };
        modeClickBtn.setOnClickListener(v -> { clickMode.set("click"); refreshModeBtns.run(); });
        modeDblBtn.setOnClickListener(v -> { clickMode.set("double_click"); refreshModeBtns.run(); });
        modeRightBtn.setOnClickListener(v -> { clickMode.set("right_click"); refreshModeBtns.run(); });

        LinearLayout.LayoutParams klp = new LinearLayout.LayoutParams(-2, -2);
        klp.rightMargin = StudioTheme.dp(host, 6);
        keysRow.addView(modeClickBtn, klp);
        keysRow.addView(modeDblBtn, klp);
        keysRow.addView(modeRightBtn, klp);

        final java.util.function.Consumer<JSONObject> postInput = (payload) -> jobs.execute(() -> {
            try {
                link.request("/api/cloud-screen/input", payload, true);
            } catch (Exception ignored) {}
        });

        final java.util.function.Consumer<String> toggleTakeover = (act) -> jobs.execute(() -> {
            try {
                JSONObject res = link.request("/api/cloud-screen/takeover", new JSONObject().put("action", act), true);
                JSONObject tk = res.optJSONObject("takeover");
                boolean active = tk != null ? tk.optBoolean("active", "take".equals(act)) : "take".equals(act);
                takeoverActive.set(active);
                main.post(() -> {
                    takeoverBtn.setText(active ? "🤖 交还 Bot" : "✋ 接管控制");
                    if (!active) botBanner.setVisibility(View.GONE);
                    Toast.makeText(host, active ? "✋ 已接管云电脑：点屏幕任意处即可操控" : "✅ 已交还控制权给 Bot", Toast.LENGTH_SHORT).show();
                });
            } catch (Exception e) {
                main.post(() -> Toast.makeText(host, "切换接管失败：" + e.getMessage(), Toast.LENGTH_SHORT).show());
            }
        });

        String[][] quickKeys = new String[][]{
                {"↑上滚", "scroll", "420"},
                {"↓下滚", "scroll", "-420"},
                {"回车", "hotkey", "enter"},
                {"退格", "hotkey", "backspace"},
                {"Esc", "hotkey", "escape"},
                {"粘贴", "hotkey", "ctrl+v"},
                {"切窗", "hotkey", "alt+tab"},
                {"刷新", "capture", ""}
        };
        for (final String[] qk : quickKeys) {
            TextView kb = StudioTheme.pillButton(host, qk[0], StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, StudioTheme.TEXT_SECONDARY, 10f);
            kb.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
            kb.setOnClickListener(v -> {
                try {
                    JSONObject obj = new JSONObject().put("action", qk[1]);
                    if ("scroll".equals(qk[1])) {
                        obj.put("x", 500).put("y", 500).put("delta", Integer.parseInt(qk[2]));
                    } else if ("hotkey".equals(qk[1])) {
                        obj.put("keys", qk[2]);
                    }
                    postInput.accept(obj);
                } catch (Exception ignored) {}
            });
            keysRow.addView(kb, klp);
        }
        keysScroll.addView(keysRow);
        dock.addView(keysScroll, new LinearLayout.LayoutParams(-1, -2));
        root.addView(dock, new LinearLayout.LayoutParams(-1, -2));

        // 按钮绑定
        takeoverBtn.setOnClickListener(v -> toggleTakeover.accept(takeoverActive.get() ? "release" : "take"));
        handBackBtn.setOnClickListener(v -> toggleTakeover.accept("release"));

        goUrlBtn.setOnClickListener(v -> {
            String u = urlInput.getText().toString().trim();
            if (u.isEmpty()) return;
            try {
                postInput.accept(new JSONObject().put("action", "open_url").put("url", u));
                Toast.makeText(host, "🌐 正在云电脑 Chrome 打开 " + u, Toast.LENGTH_SHORT).show();
            } catch (Exception ignored) {}
        });

        View.OnClickListener sendTextFn = v -> {
            String txt = typeInput.getText().toString();
            if (txt.isEmpty()) return;
            boolean enter = (v == sendEnterBtn);
            try {
                if (!takeoverActive.get()) toggleTakeover.accept("take");
                postInput.accept(new JSONObject().put("action", "type").put("text", txt).put("press_enter", enter));
                typeInput.setText("");
            } catch (Exception ignored) {}
        };
        sendTxtBtn.setOnClickListener(sendTextFn);
        sendEnterBtn.setOnClickListener(sendTextFn);

        // 触控精准坐标映射（支持 FIT_CENTER 黑边自适应 + 点按反馈红/琥珀点）
        screenIv.setOnTouchListener((v, ev) -> {
            if (ev.getAction() != MotionEvent.ACTION_UP) return true;
            Bitmap bmp = currentBmp.get();
            if (bmp == null || bmp.getWidth() <= 0 || bmp.getHeight() <= 0) return true;
            float vw = v.getWidth();
            float vh = v.getHeight();
            float bw = bmp.getWidth();
            float bh = bmp.getHeight();
            float scale = Math.min(vw / bw, vh / bh);
            float drawnW = bw * scale;
            float drawnH = bh * scale;
            float offX = (vw - drawnW) / 2f;
            float offY = (vh - drawnH) / 2f;
            float rx = (ev.getX() - offX) / drawnW;
            float ry = (ev.getY() - offY) / drawnH;
            if (rx < 0f || rx > 1f || ry < 0f || ry > 1f) return true;
            int nx = Math.max(0, Math.min(1000, Math.round(rx * 1000f)));
            int ny = Math.max(0, Math.min(1000, Math.round(ry * 1000f)));

            // 视觉点击反馈
            FrameLayout.LayoutParams dlp = (FrameLayout.LayoutParams) tapDot.getLayoutParams();
            dlp.leftMargin = Math.max(0, Math.round(ev.getX() - dotPx / 2f));
            dlp.topMargin = Math.max(0, Math.round(ev.getY() - dotPx / 2f));
            tapDot.setLayoutParams(dlp);
            tapDot.setVisibility(View.VISIBLE);
            tapDot.setAlpha(1f);
            tapDot.animate().alpha(0f).setDuration(420).withEndAction(() -> tapDot.setVisibility(View.GONE)).start();

            if (!takeoverActive.get()) toggleTakeover.accept("take");
            try {
                postInput.accept(new JSONObject().put("action", clickMode.get()).put("x", nx).put("y", ny));
            } catch (Exception ignored) {}
            return true;
        });

        // 后台实时拉帧循环（关闭弹窗立刻终止，零后台耗电耗流量）
        final Runnable pollTask = new Runnable() {
            @Override
            public void run() {
                if (closed.get()) return;
                jobs.execute(() -> {
                    if (closed.get()) return;
                    try {
                        JSONObject st = link.request("/api/cloud-screen/state", null, true);
                        boolean online = st.optBoolean("pc_online", false);
                        int seq = st.optInt("seq", 0);
                        String winTitle = st.optString("active_window", "");
                        JSONObject tk = st.optJSONObject("takeover");
                        boolean reqByBot = tk != null && tk.optBoolean("requested_by_bot", false);
                        boolean tkActive = tk != null && tk.optBoolean("active", false);
                        String tkReason = tk != null ? tk.optString("reason", "") : "";

                        Bitmap nextBmp = null;
                        if (seq > 0 && seq != lastSeq.get()) {
                            byte[] raw = link.requestRawBytes("/api/cloud-screen/frame");
                            if (raw != null && raw.length > 0) {
                                nextBmp = BitmapFactory.decodeByteArray(raw, 0, raw.length);
                                if (nextBmp != null) lastSeq.set(seq);
                            }
                        }
                        final Bitmap finalBmp = nextBmp;
                        main.post(() -> {
                            if (closed.get()) return;
                            titleTv.setText(online ? "🖥 实时云电脑 · LIVE" : "🖥 云电脑 · 离线");
                            subTv.setText(!winTitle.isEmpty() ? winTitle : (online ? "桌面已就绪 · 点击任意位置即可操作" : "等待云电脑上线…"));
                            takeoverActive.set(tkActive);
                            takeoverBtn.setText(tkActive ? "🤖 交还 Bot" : "✋ 接管控制");
                            if (reqByBot) {
                                botReasonTv.setText("✋ Bot 等待你接管：" + (tkReason.isEmpty() ? "请完成登录或验证" : tkReason));
                                botBanner.setVisibility(View.VISIBLE);
                            } else {
                                botBanner.setVisibility(View.GONE);
                            }
                            if (finalBmp != null) {
                                currentBmp.set(finalBmp);
                                screenIv.setImageBitmap(finalBmp);
                                placeholderTv.setVisibility(View.GONE);
                            }
                        });
                    } catch (Exception ignored) {
                    } finally {
                        if (!closed.get()) {
                            main.postDelayed(this, 520);
                        }
                    }
                });
            }
        };

        dlg.setContentView(root);
        if (dlg.getWindow() != null) {
            dlg.getWindow().setLayout(WindowManager.LayoutParams.MATCH_PARENT, WindowManager.LayoutParams.MATCH_PARENT);
            dlg.getWindow().setBackgroundDrawable(new ColorDrawable(StudioTheme.STATUS_BAR));
            dlg.getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        }
        dlg.setOnDismissListener(d -> closed.set(true));
        dlg.show();

        if (startTakeover) {
            toggleTakeover.accept("take");
        }
        if (initialUrl != null && !initialUrl.trim().isEmpty()) {
            try {
                postInput.accept(new JSONObject().put("action", "open_url").put("url", initialUrl.trim()));
            } catch (Exception ignored) {}
        }
        pollTask.run();
    }

    static void openRoutinesDialog(
            final Activity host,
            final Link link,
            final ExecutorService jobs,
            final Handler main
    ) {
        if (link == null) {
            Toast.makeText(host, "尚未连接云端工作站。", Toast.LENGTH_SHORT).show();
            return;
        }
        final Dialog dlg = new Dialog(host, android.R.style.Theme_Black_NoTitleBar_Fullscreen);
        dlg.requestWindowFeature(Window.FEATURE_NO_TITLE);

        LinearLayout root = new LinearLayout(host);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(StudioTheme.STATUS_BAR);
        int pad = StudioTheme.dp(host, 14);

        LinearLayout header = new LinearLayout(host);
        header.setOrientation(LinearLayout.HORIZONTAL);
        header.setGravity(Gravity.CENTER_VERTICAL);
        header.setBackgroundColor(StudioTheme.SIDEBAR_BG);
        header.setPadding(pad, StudioTheme.dp(host, 12), pad, StudioTheme.dp(host, 12));
        TextView title = new TextView(host);
        title.setText("⏰ 7×24 云端定时巡检（Routines）");
        title.setTextColor(StudioTheme.TEXT_PRIMARY);
        title.setTextSize(TypedValue.COMPLEX_UNIT_SP, 15.5f);
        title.setTypeface(null, Typeface.BOLD);
        header.addView(title, new LinearLayout.LayoutParams(0, -2, 1f));
        TextView closeBtn = StudioTheme.pillButton(host, "关闭", StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, StudioTheme.TEXT_SECONDARY, 12f);
        closeBtn.setOnClickListener(v -> dlg.dismiss());
        header.addView(closeBtn);
        root.addView(header, new LinearLayout.LayoutParams(-1, -2));

        ScrollView scroll = new ScrollView(host);
        LinearLayout content = new LinearLayout(host);
        content.setOrientation(LinearLayout.VERTICAL);
        content.setPadding(pad, pad, pad, StudioTheme.dp(host, 24));

        final LinearLayout jobsHost = new LinearLayout(host);
        jobsHost.setOrientation(LinearLayout.VERTICAL);
        content.addView(jobsHost, new LinearLayout.LayoutParams(-1, -2));

        // 新建定时任务表单
        LinearLayout form = new LinearLayout(host);
        form.setOrientation(LinearLayout.VERTICAL);
        form.setBackground(StudioTheme.roundRect(host, StudioTheme.CARD_SLATE, StudioTheme.BORDER, 14f, 1f));
        form.setPadding(pad, pad, pad, pad);
        LinearLayout.LayoutParams flp = new LinearLayout.LayoutParams(-1, -2);
        flp.topMargin = StudioTheme.dp(host, 14);

        TextView ft = new TextView(host);
        ft.setText("＋ 新建每日定时巡检");
        ft.setTextColor(StudioTheme.TEXT_PRIMARY);
        ft.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f);
        ft.setTypeface(null, Typeface.BOLD);
        form.addView(ft);

        final EditText nameEt = makeDarkInput(host, "任务名称（如：每日早报 / 价格盯盘）");
        final EditText timeEt = makeDarkInput(host, "每日执行时间 HH:MM（如 08:30）");
        timeEt.setText("08:30");
        final EditText promptEt = makeDarkInput(host, "到点后让云电脑自动执行的指令…");
        promptEt.setSingleLine(false);
        promptEt.setMinLines(3);
        form.addView(nameEt, spacedLp(host, 8));
        form.addView(timeEt, spacedLp(host, 8));
        form.addView(promptEt, spacedLp(host, 8));

        TextView createBtn = StudioTheme.pillButton(host, "创建并启用", StudioTheme.NEBULA_SOFT, StudioTheme.NEBULA_BORDER, StudioTheme.BUBBLE_TEXT, 12f);
        createBtn.setGravity(Gravity.CENTER);
        createBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
        form.addView(createBtn, spacedLp(host, 10));
        content.addView(form, flp);

        scroll.addView(content);
        root.addView(scroll, new LinearLayout.LayoutParams(-1, 0, 1f));

        final Runnable[] refreshHolder = new Runnable[1];
        refreshHolder[0] = () -> jobs.execute(() -> {
            try {
                JSONObject res = link.request("/api/automations", null, true);
                JSONArray arr = res.optJSONArray("jobs");
                main.post(() -> {
                    jobsHost.removeAllViews();
                    if (arr == null || arr.length() == 0) {
                        TextView empty = new TextView(host);
                        empty.setText("暂无定时任务。你可以在下方新建，或在聊天里直接说「每天早 8:30 帮我…」。");
                        empty.setTextColor(StudioTheme.TEXT_SECONDARY);
                        empty.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
                        jobsHost.addView(empty);
                        return;
                    }
                    for (int i = 0; i < arr.length(); i++) {
                        JSONObject j = arr.optJSONObject(i);
                        if (j == null) continue;
                        final String jid = j.optString("id", "");
                        final String jname = j.optString("name", "未命名任务");
                        final boolean enabled = j.optBoolean("enabled", true);
                        String trig = j.optString("trigger_type", "daily");
                        String sched = "daily".equals(trig) ? ("每天 " + j.optString("time_hhmm", "08:30"))
                                : "interval".equals(trig) ? ("每 " + j.optInt("interval_minutes", 60) + " 分钟")
                                : j.optString("cron_expr", trig);

                        LinearLayout card = new LinearLayout(host);
                        card.setOrientation(LinearLayout.VERTICAL);
                        card.setBackground(StudioTheme.roundRect(host, StudioTheme.CARD_SLATE, StudioTheme.BORDER, 12f, 1f));
                        card.setPadding(StudioTheme.dp(host, 12), StudioTheme.dp(host, 10), StudioTheme.dp(host, 12), StudioTheme.dp(host, 10));
                        LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(-1, -2);
                        clp.bottomMargin = StudioTheme.dp(host, 8);

                        TextView head = new TextView(host);
                        head.setText((enabled ? "● " : "⏸ ") + jname + " · " + sched);
                        head.setTextColor(StudioTheme.TEXT_PRIMARY);
                        head.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
                        head.setTypeface(null, Typeface.BOLD);
                        card.addView(head);

                        TextView pr = new TextView(host);
                        pr.setText(j.optString("prompt", ""));
                        pr.setTextColor(StudioTheme.TEXT_SECONDARY);
                        pr.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
                        card.addView(pr, spacedLp(host, 4));

                        String sum = j.optString("last_summary", "");
                        if (!sum.isEmpty()) {
                            TextView sm = new TextView(host);
                            sm.setText("上次状态：" + j.optString("last_status", "idle") + " · " + sum);
                            sm.setTextColor(StudioTheme.TEXT_MUTED);
                            sm.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.2f);
                            card.addView(sm, spacedLp(host, 3));
                        }

                        LinearLayout acts = new LinearLayout(host);
                        acts.setOrientation(LinearLayout.HORIZONTAL);
                        LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(-2, -2);
                        alp.rightMargin = StudioTheme.dp(host, 6);

                        TextView runBtn = StudioTheme.pillButton(host, "▶ 立即跑", StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 10f);
                        runBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
                        runBtn.setOnClickListener(v -> jobs.execute(() -> {
                            try {
                                link.request("/api/automations", new JSONObject().put("action", "run_now").put("id", jid), true);
                                main.post(() -> {
                                    Toast.makeText(host, "▶ 已触发「" + jname + "」在云电脑执行", Toast.LENGTH_SHORT).show();
                                    refreshHolder[0].run();
                                });
                            } catch (Exception ignored) {}
                        }));
                        acts.addView(runBtn, alp);

                        TextView togBtn = StudioTheme.pillButton(host, enabled ? "暂停" : "启用", StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, StudioTheme.TEXT_PRIMARY, 10f);
                        togBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
                        togBtn.setOnClickListener(v -> jobs.execute(() -> {
                            try {
                                link.request("/api/automations", new JSONObject().put("action", "toggle").put("id", jid).put("enabled", !enabled), true);
                                main.post(refreshHolder[0]);
                            } catch (Exception ignored) {}
                        }));
                        acts.addView(togBtn, alp);

                        TextView delBtn = StudioTheme.pillButton(host, "删除", StudioTheme.ERROR_BG, StudioTheme.ERROR_BORDER, StudioTheme.ERROR_TEXT, 10f);
                        delBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
                        delBtn.setOnClickListener(v -> jobs.execute(() -> {
                            try {
                                link.request("/api/automations", new JSONObject().put("action", "delete").put("id", jid), true);
                                main.post(refreshHolder[0]);
                            } catch (Exception ignored) {}
                        }));
                        acts.addView(delBtn);

                        card.addView(acts, spacedLp(host, 8));
                        jobsHost.addView(card, clp);
                    }
                });
            } catch (Exception e) {
                main.post(() -> Toast.makeText(host, "加载定时任务失败：" + e.getMessage(), Toast.LENGTH_SHORT).show());
            }
        });

        createBtn.setOnClickListener(v -> {
            String n = nameEt.getText().toString().trim();
            String tm = timeEt.getText().toString().trim();
            String pr = promptEt.getText().toString().trim();
            if (n.isEmpty() || pr.isEmpty()) {
                Toast.makeText(host, "请填写任务名称和执行指令", Toast.LENGTH_SHORT).show();
                return;
            }
            jobs.execute(() -> {
                try {
                    JSONObject job = new JSONObject()
                            .put("name", n)
                            .put("trigger_type", "daily")
                            .put("time_hhmm", tm.isEmpty() ? "08:30" : tm)
                            .put("prompt", pr)
                            .put("enabled", true);
                    link.request("/api/automations", new JSONObject().put("action", "upsert").put("job", job), true);
                    main.post(() -> {
                        nameEt.setText("");
                        promptEt.setText("");
                        Toast.makeText(host, "✅ 已创建 7×24 云端定时任务「" + n + "」", Toast.LENGTH_SHORT).show();
                        refreshHolder[0].run();
                    });
                } catch (Exception e) {
                    main.post(() -> Toast.makeText(host, "创建失败：" + e.getMessage(), Toast.LENGTH_SHORT).show());
                }
            });
        });

        dlg.setContentView(root);
        if (dlg.getWindow() != null) {
            dlg.getWindow().setLayout(WindowManager.LayoutParams.MATCH_PARENT, WindowManager.LayoutParams.MATCH_PARENT);
            dlg.getWindow().setBackgroundDrawable(new ColorDrawable(StudioTheme.STATUS_BAR));
            dlg.getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        }
        dlg.show();
        refreshHolder[0].run();
    }

    private static EditText makeDarkInput(Activity host, String hint) {
        EditText et = new EditText(host);
        et.setHint(hint);
        et.setHintTextColor(StudioTheme.TEXT_MUTED);
        et.setTextColor(StudioTheme.TEXT_PRIMARY);
        et.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
        et.setSingleLine(true);
        et.setBackground(StudioTheme.roundRect(host, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, 10f, 1f));
        et.setPadding(StudioTheme.dp(host, 10), StudioTheme.dp(host, 8), StudioTheme.dp(host, 10), StudioTheme.dp(host, 8));
        return et;
    }

    private static LinearLayout.LayoutParams spacedLp(Activity host, float topDp) {
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-1, -2);
        lp.topMargin = StudioTheme.dp(host, topDp);
        return lp;
    }
}
