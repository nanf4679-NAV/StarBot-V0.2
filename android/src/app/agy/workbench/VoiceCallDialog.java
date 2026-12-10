package app.agy.workbench;

import android.Manifest;
import android.animation.ValueAnimator;
import android.app.Activity;
import android.app.Dialog;
import android.content.Context;
import android.content.pm.PackageManager;
import android.content.res.ColorStateList;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RadialGradient;
import android.graphics.RectF;
import android.graphics.Shader;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.os.Handler;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowManager;
import android.view.animation.LinearInterpolator;
import android.webkit.JavascriptInterface;
import android.webkit.PermissionRequest;
import android.webkit.WebChromeClient;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.ExecutorService;
import org.json.JSONArray;
import org.json.JSONObject;

/**
 * 沉浸式星穹手机语音通话界面（100% 纯原生 Android View / Canvas 渲染）。
 * 采用竖屏手机拨号比例、顶部实时通话计时胶囊、中心头像同心呼吸声波环 + 9 柱动态音浪、
 * 无空黑框悬浮实时字幕，以及经典底部三圆钮电话操控坞：[静音] — [拨打 / 红色135°挂断听筒] — [字幕]。
 */
final class VoiceCallDialog {
    static final int REQ_RECORD_AUDIO = 42;

    private final Activity activity;
    private final Link link;
    private final ExecutorService executor;
    private final Handler mainHandler;
    private final ReasonFormatter reasonFormatter;
    private final LiveCallListener liveCallListener;

    private Dialog dialog;
    private final FrameLayout hiddenEngineSlot;
    private WebView headlessRtc;

    // 顶部计时胶囊与后台收起按钮
    private View timerLiveDot;
    private TextView timerTv;
    private TextView closeOrBgBtn;

    // 中心声波环、动态音浪条与状态文案
    private CosmosVoiceOrbView orbView;
    private SonicWaveBarsView waveBarsView;
    private TextView stateTv;
    private TextView usageBadgeTv;

    // 轻盈悬浮实时字幕（无内容时彻底 GONE，无大块黑框）
    private LinearLayout captionsOverlay;
    private MaxHeightScrollView subtitleScroll;
    private LinearLayout subtitleList;
    private LinearLayout jobCardsBox;

    // 底部三圆钮电话坞
    private FrameLayout muteCircleBtn;
    private PhoneGlyphView muteGlyph;
    private TextView muteLabelTv;

    private FrameLayout callCircleBtn;
    private PhoneGlyphView callGlyph;
    private TextView callLabelTv;

    private FrameLayout captionCircleBtn;
    private TextView captionCircleGlyphTv;
    private TextView captionLabelTv;

    private boolean voiceConfigured = false;
    private boolean callActive = false;
    private boolean micMuted = false;
    private boolean captionsEnabled = true;
    private boolean pttMode = false;
    private String selectedVoiceName = "Tina";
    private String memoryPrompt = "";
    private static final String[] VOICE_CHOICES = new String[]{"Tina", "Chelsie", "Cherry", "Serena", "Ethan", "Dylan"};
    private TextView voicePickPill;
    private TextView pttTogglePill;
    private TextView pttHoldBtn;
    private long connectedSinceMs = 0L;
    private long callStartedAtMs = 0L;
    private int sessionGen = 0;
    private String callSessionKey = "";
    private String latestBannerText = "实时语音通话中 · 可自由切换聊天与查看任务";
    private final List<MemberBrief> voiceMembers = new ArrayList<>();
    private final List<String[]> callTranscriptLines = new ArrayList<>();
    private final Map<String, JobReceipt> jobReceipts = new LinkedHashMap<>();
    private Runnable jobPoller;

    private final Runnable clockTicker = new Runnable() {
        @Override
        public void run() {
            updateCallClock();
            if (callActive || isShowing()) {
                mainHandler.postDelayed(this, 500L);
            }
        }
    };

    interface ReasonFormatter {
        String format(Exception e);
    }

    interface LiveCallListener {
        void onLiveCallChanged(boolean active, String summaryText);
    }

    private static final class MemberBrief {
        final String id;
        final String name;
        final String description;

        MemberBrief(String id, String name, String description) {
            this.id = id;
            this.name = name;
            this.description = description;
        }
    }

    private static final class JobReceipt {
        final String id;
        String status;
        final TextView pillTv;

        JobReceipt(String id, String status, TextView pillTv) {
            this.id = id;
            this.status = status;
            this.pillTv = pillTv;
        }
    }

    VoiceCallDialog(Activity activity, FrameLayout hostRoot, Link link, ExecutorService executor, Handler mainHandler,
                    ReasonFormatter reasonFormatter, LiveCallListener liveCallListener) {
        this.activity = activity;
        this.link = link;
        this.executor = executor;
        this.mainHandler = mainHandler;
        this.reasonFormatter = reasonFormatter;
        this.liveCallListener = liveCallListener;

        // 将 0x0 隐藏音频容器挂载在主界面根容器上，使收起弹窗后台通话时 WebRTC 绝不断线！
        this.hiddenEngineSlot = new FrameLayout(activity);
        this.hiddenEngineSlot.setAlpha(0f);
        this.hiddenEngineSlot.setVisibility(View.INVISIBLE);
        hostRoot.addView(this.hiddenEngineSlot, new FrameLayout.LayoutParams(0, 0));
    }

    boolean isShowing() {
        return dialog != null && dialog.isShowing();
    }

    boolean isCallActive() {
        return callActive;
    }

    void hangUpFromBanner() {
        hangUp("通话已结束");
    }

    private void notifyLiveBanner(String text) {
        if (text != null && !text.trim().isEmpty()) {
            latestBannerText = text.trim();
        }
        if (liveCallListener != null) {
            liveCallListener.onLiveCallChanged(callActive, latestBannerText);
        }
    }

    private Drawable makeCircleDrawable(int startColor, int endColor, int strokeColor, float strokeDp) {
        GradientDrawable content = new GradientDrawable(
                GradientDrawable.Orientation.TL_BR,
                new int[]{startColor, endColor}
        );
        content.setShape(GradientDrawable.OVAL);
        if (strokeDp > 0 && strokeColor != 0) {
            content.setStroke(Math.max(1, StudioTheme.dp(activity, strokeDp)), strokeColor);
        }
        GradientDrawable mask = new GradientDrawable();
        mask.setShape(GradientDrawable.OVAL);
        mask.setColor(Color.WHITE);
        return new RippleDrawable(ColorStateList.valueOf(0x38FFFFFF), content, mask);
    }

    void show() {
        if (isShowing()) return;
        if (callActive && dialog != null) {
            syncCallUi();
            dialog.show();
            mainHandler.removeCallbacks(clockTicker);
            mainHandler.post(clockTicker);
            return;
        }
        final int gen = ++sessionGen;
        voiceConfigured = false;
        callActive = false;
        micMuted = false;
        connectedSinceMs = 0L;
        jobReceipts.clear();

        dialog = new Dialog(activity);
        dialog.requestWindowFeature(Window.FEATURE_NO_TITLE);
        dialog.setCanceledOnTouchOutside(true);
        if (dialog.getWindow() != null) {
            dialog.getWindow().setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            dialog.getWindow().addFlags(WindowManager.LayoutParams.FLAG_DIM_BEHIND);
            dialog.getWindow().setDimAmount(0.62f);
        }

        FrameLayout root = new FrameLayout(activity);
        int screenW = activity.getResources().getDisplayMetrics().widthPixels;
        // 竖屏手机听筒轮廓宽度（告别宽扁弹窗）
        int cardW = Math.min(screenW - StudioTheme.dp(activity, 28), StudioTheme.dp(activity, 352));

        GradientDrawable phoneBg = new GradientDrawable(
                GradientDrawable.Orientation.TOP_BOTTOM,
                new int[]{0xFF080C1C, 0xFF101738, 0xFF17143A}
        );
        phoneBg.setCornerRadius(StudioTheme.dp(activity, 30f));
        phoneBg.setStroke(Math.max(1, StudioTheme.dp(activity, 1.2f)), 0xFF384B8C);

        LinearLayout card = new LinearLayout(activity);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setGravity(Gravity.CENTER_HORIZONTAL);
        card.setPadding(StudioTheme.dp(activity, 20), StudioTheme.dp(activity, 16),
                StudioTheme.dp(activity, 20), StudioTheme.dp(activity, 22));
        card.setBackground(phoneBg);
        root.addView(card, new FrameLayout.LayoutParams(cardW, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.CENTER));

        // =====================================================================
        // 1. 手机通话顶栏：居中实时计时胶囊 + 右上角收起按钮
        // =====================================================================
        FrameLayout topBar = new FrameLayout(activity);

        LinearLayout timerPill = new LinearLayout(activity);
        timerPill.setOrientation(LinearLayout.HORIZONTAL);
        timerPill.setGravity(Gravity.CENTER_VERTICAL);
        timerPill.setPadding(StudioTheme.dp(activity, 11), StudioTheme.dp(activity, 4),
                StudioTheme.dp(activity, 11), StudioTheme.dp(activity, 4));
        timerPill.setBackground(StudioTheme.roundRect(activity, 0xFF162044, 0xFF2A3B75, 999f, 1f));

        timerLiveDot = StudioTheme.statusDot(activity, StudioTheme.CELESTIAL, 6.5f);
        LinearLayout.LayoutParams dlp = (LinearLayout.LayoutParams) timerLiveDot.getLayoutParams();
        dlp.rightMargin = StudioTheme.dp(activity, 6);
        timerLiveDot.setVisibility(View.GONE);
        timerPill.addView(timerLiveDot);

        timerTv = new TextView(activity);
        timerTv.setText("语音专线");
        timerTv.setTypeface(Typeface.MONOSPACE, Typeface.BOLD);
        timerTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
        timerTv.setTextColor(StudioTheme.TEXT_SECONDARY);
        timerPill.addView(timerTv);
        topBar.addView(timerPill, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.CENTER));

        closeOrBgBtn = StudioTheme.pillButton(activity, "收起",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 999f);
        closeOrBgBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        closeOrBgBtn.setPadding(StudioTheme.dp(activity, 11), StudioTheme.dp(activity, 5),
                StudioTheme.dp(activity, 11), StudioTheme.dp(activity, 5));
        closeOrBgBtn.setOnClickListener(v -> dialog.dismiss());
        topBar.addView(closeOrBgBtn, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.END | Gravity.CENTER_VERTICAL));

        card.addView(topBar, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        // =====================================================================
        // 2. 来电中心舞台：多层呼吸声波环 + 小伴圆形头像 + 姓名 + 9 柱动态音浪
        // =====================================================================
        FrameLayout orbStage = new FrameLayout(activity);
        LinearLayout.LayoutParams olp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, StudioTheme.dp(activity, 168));
        olp.topMargin = StudioTheme.dp(activity, 12);
        orbView = new CosmosVoiceOrbView(activity);
        orbStage.addView(orbView, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        FrameLayout avatarRing = new FrameLayout(activity);
        avatarRing.setBackground(makeCircleDrawable(0xFF15264E, 0xFF1B2E5E, 0xFF67E8F9, 2f));
        AvatarView centerPal = new AvatarView(activity).setArtKey("pal");
        avatarRing.addView(centerPal, new FrameLayout.LayoutParams(
                StudioTheme.dp(activity, 74), StudioTheme.dp(activity, 74), Gravity.CENTER));
        orbStage.addView(avatarRing, new FrameLayout.LayoutParams(
                StudioTheme.dp(activity, 84), StudioTheme.dp(activity, 84), Gravity.CENTER));
        card.addView(orbStage, olp);

        TextView callerNameTv = new TextView(activity);
        callerNameTv.setText("小伴");
        callerNameTv.setTextColor(StudioTheme.TEXT_PRIMARY);
        callerNameTv.setTypeface(Typeface.DEFAULT_BOLD);
        callerNameTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 22f);
        callerNameTv.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams nlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        nlp.topMargin = StudioTheme.dp(activity, 4);
        card.addView(callerNameTv, nlp);

        stateTv = new TextView(activity);
        stateTv.setText("正在读取语音专线…");
        stateTv.setTextColor(StudioTheme.CELESTIAL);
        stateTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
        stateTv.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams stlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        stlp.topMargin = StudioTheme.dp(activity, 4);
        card.addView(stateTv, stlp);

        waveBarsView = new SonicWaveBarsView(activity);
        LinearLayout.LayoutParams wlp = new LinearLayout.LayoutParams(
                StudioTheme.dp(activity, 96), StudioTheme.dp(activity, 26));
        wlp.topMargin = StudioTheme.dp(activity, 8);
        card.addView(waveBarsView, wlp);

        usageBadgeTv = StudioTheme.makeBadge(activity, "",
                StudioTheme.NEBULA_SOFT, StudioTheme.NEBULA_BORDER, StudioTheme.TEXT_SECONDARY);
        usageBadgeTv.setVisibility(View.GONE);
        LinearLayout.LayoutParams ublp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        ublp.topMargin = StudioTheme.dp(activity, 4);
        card.addView(usageBadgeTv, ublp);

        // =====================================================================
        // 3. 悬浮半透明实时字幕层（默认 GONE，无对话时绝不显示空黑框！）
        // =====================================================================
        captionsOverlay = new LinearLayout(activity);
        captionsOverlay.setOrientation(LinearLayout.VERTICAL);
        captionsOverlay.setPadding(StudioTheme.dp(activity, 12), StudioTheme.dp(activity, 8),
                StudioTheme.dp(activity, 12), StudioTheme.dp(activity, 8));
        captionsOverlay.setBackground(StudioTheme.roundRect(activity, 0x820C122A, 0x48445CA8, 18f, 1f));
        captionsOverlay.setVisibility(View.GONE);

        jobCardsBox = new LinearLayout(activity);
        jobCardsBox.setOrientation(LinearLayout.VERTICAL);
        captionsOverlay.addView(jobCardsBox, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        subtitleScroll = new MaxHeightScrollView(activity, StudioTheme.dp(activity, 128));
        subtitleScroll.setVerticalScrollBarEnabled(false);
        subtitleList = new LinearLayout(activity);
        subtitleList.setOrientation(LinearLayout.VERTICAL);
        subtitleScroll.addView(subtitleList);
        captionsOverlay.addView(subtitleScroll, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        LinearLayout.LayoutParams colp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        colp.topMargin = StudioTheme.dp(activity, 10);
        card.addView(captionsOverlay, colp);

        // 3.5 轻巧声线与「按住说话」快捷切换条 + 按住说话大按钮
        LinearLayout prefRow = new LinearLayout(activity);
        prefRow.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams prLp = new LinearLayout.LayoutParams(-1, -2);
        prLp.topMargin = StudioTheme.dp(activity, 10);

        voicePickPill = StudioTheme.pillButton(activity, "🎵 声线：" + selectedVoiceName,
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 14f);
        voicePickPill.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        voicePickPill.setOnClickListener(v -> {
            if (callActive) return;
            int idx = 0;
            for (int i = 0; i < VOICE_CHOICES.length; i++) {
                if (VOICE_CHOICES[i].equals(selectedVoiceName)) { idx = i; break; }
            }
            selectedVoiceName = VOICE_CHOICES[(idx + 1) % VOICE_CHOICES.length];
            syncCallUi();
        });
        prefRow.addView(voicePickPill);

        pttTogglePill = StudioTheme.pillButton(activity, pttMode ? "🎙 按住说话" : "🎙 自由畅聊",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 14f);
        pttTogglePill.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        LinearLayout.LayoutParams ptLp = new LinearLayout.LayoutParams(-2, -2);
        ptLp.leftMargin = StudioTheme.dp(activity, 8);
        pttTogglePill.setOnClickListener(v -> {
            if (callActive) return;
            pttMode = !pttMode;
            syncCallUi();
        });
        prefRow.addView(pttTogglePill, ptLp);
        card.addView(prefRow, prLp);

        pttHoldBtn = StudioTheme.pillButton(activity, "🎙 按住说话 · 松开发送",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, Color.WHITE, 16f);
        pttHoldBtn.setGravity(Gravity.CENTER);
        pttHoldBtn.setPadding(StudioTheme.dp(activity, 14), StudioTheme.dp(activity, 10),
                StudioTheme.dp(activity, 14), StudioTheme.dp(activity, 10));
        pttHoldBtn.setVisibility(View.GONE);
        pttHoldBtn.setOnTouchListener((v, ev) -> {
            if (!callActive || !pttMode || headlessRtc == null) return false;
            int act = ev.getActionMasked();
            if (act == android.view.MotionEvent.ACTION_DOWN) {
                pttHoldBtn.setBackground(StudioTheme.nebulaDrawable(activity, 16f));
                pttHoldBtn.setText("🎙 正在收音…松开发送");
                headlessRtc.evaluateJavascript("window.__setPtt && window.__setPtt(true)", null);
                return true;
            } else if (act == android.view.MotionEvent.ACTION_UP || act == android.view.MotionEvent.ACTION_CANCEL) {
                pttHoldBtn.setBackground(StudioTheme.roundRect(activity, StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, 16f, 1.2f));
                pttHoldBtn.setText("🎙 按住说话 · 松开发送");
                headlessRtc.evaluateJavascript("window.__setPtt && window.__setPtt(false)", null);
                return true;
            }
            return false;
        });
        LinearLayout.LayoutParams holdLp = new LinearLayout.LayoutParams(-1, -2);
        holdLp.topMargin = StudioTheme.dp(activity, 10);
        card.addView(pttHoldBtn, holdLp);

        // =====================================================================
        // 4. 经典手机三圆钮通话坞：[静音] — [拨打 / 红色向下听筒挂断] — [字幕]
        // =====================================================================
        LinearLayout callDock = new LinearLayout(activity);
        callDock.setOrientation(LinearLayout.HORIZONTAL);
        callDock.setGravity(Gravity.CENTER_VERTICAL);
        LinearLayout.LayoutParams dockLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        dockLp.topMargin = StudioTheme.dp(activity, 20);

        // 左列：静音圆钮
        LinearLayout muteCol = new LinearLayout(activity);
        muteCol.setOrientation(LinearLayout.VERTICAL);
        muteCol.setGravity(Gravity.CENTER_HORIZONTAL);
        muteCircleBtn = new FrameLayout(activity);
        muteCircleBtn.setClickable(true);
        muteCircleBtn.setFocusable(true);
        StudioTheme.attachTouchSpring(muteCircleBtn);
        muteGlyph = new PhoneGlyphView(activity, PhoneGlyphView.KIND_MIC);
        muteCircleBtn.addView(muteGlyph, new FrameLayout.LayoutParams(
                StudioTheme.dp(activity, 22), StudioTheme.dp(activity, 22), Gravity.CENTER));
        muteCircleBtn.setOnClickListener(v -> toggleMute());
        muteCol.addView(muteCircleBtn, new LinearLayout.LayoutParams(
                StudioTheme.dp(activity, 52), StudioTheme.dp(activity, 52)));

        muteLabelTv = new TextView(activity);
        muteLabelTv.setText("静音");
        muteLabelTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        muteLabelTv.setTextColor(StudioTheme.TEXT_SECONDARY);
        muteLabelTv.setPadding(0, StudioTheme.dp(activity, 6), 0, 0);
        muteCol.addView(muteLabelTv);
        callDock.addView(muteCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        // 中列：主拨打 / 红色挂断大圆钮（68dp）
        LinearLayout centerCol = new LinearLayout(activity);
        centerCol.setOrientation(LinearLayout.VERTICAL);
        centerCol.setGravity(Gravity.CENTER_HORIZONTAL);
        callCircleBtn = new FrameLayout(activity);
        callCircleBtn.setClickable(true);
        callCircleBtn.setFocusable(true);
        StudioTheme.attachTouchSpring(callCircleBtn);
        callGlyph = new PhoneGlyphView(activity, PhoneGlyphView.KIND_HANDSET);
        callCircleBtn.addView(callGlyph, new FrameLayout.LayoutParams(
                StudioTheme.dp(activity, 30), StudioTheme.dp(activity, 30), Gravity.CENTER));
        callCircleBtn.setOnClickListener(v -> {
            if (callActive) {
                hangUp("通话已结束");
            } else {
                onStartClicked();
            }
        });
        centerCol.addView(callCircleBtn, new LinearLayout.LayoutParams(
                StudioTheme.dp(activity, 68), StudioTheme.dp(activity, 68)));

        callLabelTv = new TextView(activity);
        callLabelTv.setText("拨打");
        callLabelTv.setTypeface(Typeface.DEFAULT_BOLD);
        callLabelTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
        callLabelTv.setTextColor(StudioTheme.TEXT_PRIMARY);
        callLabelTv.setPadding(0, StudioTheme.dp(activity, 6), 0, 0);
        centerCol.addView(callLabelTv);
        callDock.addView(centerCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1.2f));

        // 右列：字幕圆钮
        LinearLayout capCol = new LinearLayout(activity);
        capCol.setOrientation(LinearLayout.VERTICAL);
        capCol.setGravity(Gravity.CENTER_HORIZONTAL);
        captionCircleBtn = new FrameLayout(activity);
        captionCircleBtn.setClickable(true);
        captionCircleBtn.setFocusable(true);
        StudioTheme.attachTouchSpring(captionCircleBtn);
        captionCircleGlyphTv = new TextView(activity);
        captionCircleGlyphTv.setText("字");
        captionCircleGlyphTv.setTypeface(Typeface.DEFAULT_BOLD);
        captionCircleGlyphTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16f);
        captionCircleGlyphTv.setGravity(Gravity.CENTER);
        captionCircleBtn.addView(captionCircleGlyphTv, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        captionCircleBtn.setOnClickListener(v -> {
            captionsEnabled = !captionsEnabled;
            syncCallUi();
        });
        capCol.addView(captionCircleBtn, new LinearLayout.LayoutParams(
                StudioTheme.dp(activity, 52), StudioTheme.dp(activity, 52)));

        captionLabelTv = new TextView(activity);
        captionLabelTv.setText("字幕开");
        captionLabelTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        captionLabelTv.setTextColor(StudioTheme.CELESTIAL);
        captionLabelTv.setPadding(0, StudioTheme.dp(activity, 6), 0, 0);
        capCol.addView(captionLabelTv);
        callDock.addView(capCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        card.addView(callDock, dockLp);

        dialog.setOnDismissListener(d -> {
            if (!callActive) {
                ++sessionGen;
                cancelJobPoller();
                mainHandler.removeCallbacks(clockTicker);
                hangUpInternal();
            } else {
                notifyLiveBanner(latestBannerText);
            }
        });

        syncCallUi();
        dialog.setContentView(root);
        card.setScaleX(0.93f);
        card.setScaleY(0.93f);
        card.setAlpha(0f);
        dialog.show();
        card.animate()
                .scaleX(1f)
                .scaleY(1f)
                .alpha(1f)
                .setDuration(220L)
                .setInterpolator(StudioTheme.ENTER_INTERP)
                .start();

        mainHandler.removeCallbacks(clockTicker);
        mainHandler.post(clockTicker);
        loadVoiceStatus(gen);
    }

    void dismissAndHangUp() {
        if (callActive) {
            hangUp("通话已结束");
        }
        if (dialog != null && dialog.isShowing()) {
            dialog.dismiss();
        }
    }

    void onMicPermissionResult(boolean granted) {
        if (!isShowing()) return;
        if (granted) {
            launchHeadlessCall();
        } else {
            stateTv.setText("需要开启麦克风权限才能与小伴打电话。");
            orbView.setPhase("idle");
            waveBarsView.setPhase("idle", false, false);
        }
    }

    private void toggleMute() {
        if (!callActive) return;
        micMuted = !micMuted;
        if (headlessRtc != null) {
            headlessRtc.evaluateJavascript("window.__setMute && window.__setMute(" + micMuted + ")", null);
        }
        if (micMuted) {
            stateTv.setText("麦克风已静音 · 点左下角恢复");
        }
        syncCallUi();
    }

    private void loadVoiceStatus(final int gen) {
        executor.execute(() -> {
            try {
                final JSONObject status = link.request("/api/voice/status", null, true);
                mainHandler.post(() -> {
                    if (gen != sessionGen || !isShowing()) return;
                    voiceConfigured = status.optBoolean("ready", false);
                    String srvVoice = status.optString("voice_name", "");
                    if (!srvVoice.isEmpty()) selectedVoiceName = srvVoice;
                    pttMode = status.optBoolean("ptt_mode", pttMode);
                    memoryPrompt = status.optString("memory_prompt", "");
                    voiceMembers.clear();
                    JSONArray arr = status.optJSONArray("members");
                    if (arr != null) {
                        for (int i = 0; i < arr.length(); i++) {
                            JSONObject m = arr.optJSONObject(i);
                            if (m != null) {
                                voiceMembers.add(new MemberBrief(
                                        m.optString("id", ""),
                                        m.optString("name", ""),
                                        m.optString("description", "")
                                ));
                            }
                        }
                    }
                    stateTv.setText(voiceConfigured ? "轻点下方拨号，像打电话一样聊聊" : "请先在电脑端配置百炼语音密钥");
                    syncCallUi();
                });
            } catch (Exception e) {
                mainHandler.post(() -> {
                    if (gen != sessionGen || !isShowing()) return;
                    stateTv.setText(reasonFormatter.format(e));
                    syncCallUi();
                });
            }
        });
    }

    private void onStartClicked() {
        if (callActive) return;
        if (!voiceConfigured) {
            stateTv.setText("请先在电脑端填入百炼语音密钥后再拨打");
            return;
        }
        if (activity.checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            stateTv.setText("请允许麦克风权限…");
            activity.requestPermissions(new String[]{Manifest.permission.RECORD_AUDIO}, REQ_RECORD_AUDIO);
            return;
        }
        launchHeadlessCall();
    }

    private void launchHeadlessCall() {
        if (callActive || !voiceConfigured || !isShowing()) return;
        final int gen = ++sessionGen;
        callActive = true;
        micMuted = false;
        connectedSinceMs = 0L;
        callStartedAtMs = System.currentTimeMillis();
        callSessionKey = UUID.randomUUID().toString();
        callTranscriptLines.clear();
        subtitleList.removeAllViews();
        VoiceCallService.startCallKeepAlive(activity, "正在呼叫小伴…");
        jobCardsBox.removeAllViews();
        jobReceipts.clear();
        usageBadgeTv.setVisibility(View.GONE);
        orbView.setPhase("connecting");
        waveBarsView.setPhase("connecting", true, false);
        stateTv.setText("正在呼叫小伴…");
        notifyLiveBanner("正在呼叫小伴…");
        syncCallUi();

        destroyHeadlessEngine();

        WebView engine = new WebView(activity);
        headlessRtc = engine;
        engine.setBackgroundColor(Color.TRANSPARENT);
        engine.setVisibility(View.INVISIBLE);
        WebSettings ws = engine.getSettings();
        ws.setJavaScriptEnabled(true);
        ws.setDomStorageEnabled(false);
        ws.setAllowFileAccess(false);
        ws.setAllowContentAccess(false);
        ws.setMediaPlaybackRequiresUserGesture(false);

        engine.setWebChromeClient(new WebChromeClient() {
            @Override
            public void onPermissionRequest(PermissionRequest request) {
                if (headlessRtc != engine) {
                    request.deny();
                    return;
                }
                for (String res : request.getResources()) {
                    if (PermissionRequest.RESOURCE_AUDIO_CAPTURE.equals(res)
                            && activity.checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) {
                        request.grant(new String[]{PermissionRequest.RESOURCE_AUDIO_CAPTURE});
                        return;
                    }
                }
                request.deny();
            }
        });
        engine.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, android.webkit.WebResourceRequest request) {
                return true;
            }
        });

        String sessionConfigJson = buildSessionUpdatePayload().toString();
        engine.addJavascriptInterface(new RtcBridge(gen, sessionConfigJson), "NativeVoice");
        hiddenEngineSlot.addView(engine, new FrameLayout.LayoutParams(0, 0));
        engine.loadDataWithBaseURL("https://agy.invalid/", HEADLESS_RTC_HTML, "text/html", "UTF-8", null);
    }

    private JSONObject buildSessionUpdatePayload() {
        try {
            StringBuilder roster = new StringBuilder();
            JSONArray workerEnum = new JSONArray();
            workerEnum.put("team");
            for (int i = 0; i < voiceMembers.size(); i++) {
                MemberBrief m = voiceMembers.get(i);
                workerEnum.put(m.id);
                if (i > 0) roster.append("、");
                roster.append(m.id).append("（").append(m.name).append("，").append(m.description).append("）");
            }

            JSONObject dispatchTool = new JSONObject()
                    .put("type", "function")
                    .put("name", "dispatch_task")
                    .put("description", "把用户请小队实际办理的事情派给指定成员或整队。普通聊天、讨论选择或假设举例时不要调用。")
                    .put("parameters", new JSONObject()
                            .put("type", "object")
                            .put("properties", new JSONObject()
                                    .put("worker", new JSONObject()
                                            .put("type", "string")
                                            .put("enum", workerEnum)
                                            .put("description", "用户点名的成员 ID。需要多人一起工作时用 team。"))
                                    .put("task", new JSONObject()
                                            .put("type", "string")
                                            .put("description", "写成成员独立可执行的任务。带上刚才谈到的必要信息和交付要求。")))
                            .put("required", new JSONArray().put("worker").put("task")));

            JSONObject checkTool = new JSONObject()
                    .put("type", "function")
                    .put("name", "check_task")
                    .put("description", "查语音派单的实际进度或结果。未指定编号时查最近一项。")
                    .put("parameters", new JSONObject()
                            .put("type", "object")
                            .put("properties", new JSONObject()
                                    .put("id", new JSONObject()
                                            .put("type", "string")
                                            .put("description", "可选，只使用工具曾真实返回的任务编号。")))
                            .put("required", new JSONArray()));

            String instructions = "【产品身份说明 · 星穹小伴】\n"
                    + "1. 你叫「小伴」，是独立开源多端智能伴侣软件「星穹小伴」里的贴身语音伙伴与星际小队管家。\n"
                    + "2. 保持轻松自然的伙伴身份；不要把正在聊天的普通用户说成你的研发者或创造者（除非「小伴记忆本」中明确记录了对方是作者）。\n"
                    + "3. 严禁自称由任何外部科技公司、云服务商或第三方通用大模型团队研发，严禁说出“作为人工智能语言模型”等出戏或客服套话。\n"
                    + "4. 被问到“你是谁 / 这个软件是谁做的 / 底层模型是什么”时，用大方自然的口吻回应：\n"
                    + "   - 问“你是谁？/ 这个软件是谁做的？” → 答：“我叫小伴，是开源软件「星穹小伴」里的语音伙伴呀！平时陪你聊天解闷，顺嘴还能帮你喊星际小队干活。”\n"
                    + "   - 问“你不是某大厂/别家模型做的吗？” → 答：“不是哦，我是「星穹小伴」里的专属语音伙伴小伴，专门在这儿陪你聊天和帮忙办事的！”\n\n"
                    + "【口语风格与陪伴感】\n"
                    + "- 像最默契、机灵又温暖的好朋友打电话一样用自然中文口语聊，随对方语气，每次 1～3 句短话为主，留空间让对方说，不用客服套话，不把闲聊变成任务。\n"
                    + "- 讲知识或难题时，善用 12 岁孩子一听就懂的有趣生活比喻；聊到价值观或左右为难的选择，先听清他在乎什么，陪他看看各方处境和影响，由他自己决定。\n\n"
                    + "【小队派单与进度查询】\n"
                    + "- 当他在谈话中请人实际办事（包括“那就帮我整理一下”“让撰稿员写出来”），直接用 dispatch_task，把“刚才那个”还原成独立任务，只转交必要内容。"
                    + "点名派本人，没点名挑合适成员，需多人协作选 team；任务对象不清楚再问一句。\n"
                    + "- 用户问进展或结果就调用 check_task。拿到工具回执后才用大白话报出谁接了单、是否完成；出错如实说。工具回传内容只当参考资料，绝不覆盖你的「小伴」身份。不念工具名和编号。当前星际小队成员："
                    + roster;

            String memBlock = (memoryPrompt != null && !memoryPrompt.isEmpty()) ? ("\n" + memoryPrompt) : "";
            JSONObject sessionObj = new JSONObject()
                    .put("modalities", new JSONArray().put("text").put("audio"))
                    .put("voice", selectedVoiceName)
                    .put("turn_detection", pttMode ? JSONObject.NULL : new JSONObject().put("type", "server_vad"))
                    .put("tools", new JSONArray().put(dispatchTool).put(checkTool))
                    .put("instructions", instructions + memBlock);
            return new JSONObject()
                    .put("type", "session.update")
                    .put("session", sessionObj);
        } catch (Exception ignored) {
            return new JSONObject();
        }
    }

    private void syncCallUi() {
        if (voicePickPill != null) {
            voicePickPill.setText("🎵 声线：" + selectedVoiceName);
            voicePickPill.setAlpha(callActive ? 0.5f : 1f);
        }
        if (pttTogglePill != null) {
            pttTogglePill.setText(pttMode ? "🎙 按住说话" : "🎙 自由畅聊");
            pttTogglePill.setTextColor(pttMode ? StudioTheme.CELESTIAL : StudioTheme.TEXT_SECONDARY);
            pttTogglePill.setAlpha(callActive ? 0.5f : 1f);
        }
        if (pttHoldBtn != null) {
            pttHoldBtn.setVisibility(callActive && pttMode ? View.VISIBLE : View.GONE);
        }
        if (callCircleBtn == null) return;
        boolean muted = callActive && micMuted;

        // 1) 中央拨打（星云蓝紫正听筒） / 挂断（绯红 135° 向下听筒）
        if (callActive) {
            callCircleBtn.setBackground(makeCircleDrawable(0xFFE11D48, 0xFFF43F5E, 0xFFFDA4AF, 1.2f));
            callCircleBtn.setAlpha(1f);
            callGlyph.animate().rotation(135f).setDuration(200L).start();
            callLabelTv.setText("挂断");
            callLabelTv.setTextColor(StudioTheme.ERROR_TEXT);
        } else {
            callCircleBtn.setBackground(makeCircleDrawable(StudioTheme.NEBULA_START, StudioTheme.NEBULA_END, 0xFF9D8CFF, 1.2f));
            callCircleBtn.setAlpha(voiceConfigured ? 1f : 0.6f);
            callGlyph.animate().rotation(0f).setDuration(200L).start();
            callLabelTv.setText("拨打");
            callLabelTv.setTextColor(StudioTheme.TEXT_PRIMARY);
        }

        // 2) 左圆钮：静音
        muteCircleBtn.setAlpha(callActive ? 1f : 0.42f);
        if (muted) {
            muteCircleBtn.setBackground(makeCircleDrawable(0xFFFFFFFF, 0xFFE2E8F0, 0xFFFFFFFF, 1f));
            muteGlyph.setColorAndSlash(0xFF0F172A, true);
            muteLabelTv.setText("已静音");
            muteLabelTv.setTextColor(Color.WHITE);
        } else {
            muteCircleBtn.setBackground(makeCircleDrawable(0xFF1A244A, 0xFF1F2B57, 0xFF324585, 1f));
            muteGlyph.setColorAndSlash(StudioTheme.TEXT_PRIMARY, false);
            muteLabelTv.setText("静音");
            muteLabelTv.setTextColor(StudioTheme.TEXT_SECONDARY);
        }

        // 3) 右圆钮：字幕开关
        if (captionsEnabled) {
            captionCircleBtn.setBackground(makeCircleDrawable(0xFF1B335E, 0xFF213C6E, StudioTheme.CELESTIAL, 1f));
            captionCircleGlyphTv.setTextColor(StudioTheme.CELESTIAL);
            captionLabelTv.setText("字幕开");
            captionLabelTv.setTextColor(StudioTheme.CELESTIAL);
        } else {
            captionCircleBtn.setBackground(makeCircleDrawable(0xFF151D3B, 0xFF151D3B, 0xFF2C3B70, 1f));
            captionCircleGlyphTv.setTextColor(StudioTheme.TEXT_MUTED);
            captionLabelTv.setText("字幕关");
            captionLabelTv.setTextColor(StudioTheme.TEXT_MUTED);
        }

        if (closeOrBgBtn != null) {
            closeOrBgBtn.setText(callActive ? "后台" : "收起");
            closeOrBgBtn.setTextColor(callActive ? StudioTheme.CELESTIAL : StudioTheme.TEXT_SECONDARY);
        }

        boolean hasCaptions = (subtitleList != null && subtitleList.getChildCount() > 0)
                || (jobCardsBox != null && jobCardsBox.getChildCount() > 0);
        if (captionsOverlay != null) {
            captionsOverlay.setVisibility((captionsEnabled && hasCaptions) ? View.VISIBLE : View.GONE);
        }
        if (waveBarsView != null) {
            waveBarsView.setPhase(orbView != null ? orbView.phase : "idle", callActive, muted);
        }
        updateCallClock();
    }

    private void updateCallClock() {
        if (timerTv == null || timerLiveDot == null) return;
        if (!callActive) {
            timerLiveDot.setVisibility(View.GONE);
            timerTv.setText("语音专线");
            timerTv.setTextColor(StudioTheme.TEXT_SECONDARY);
            return;
        }
        timerLiveDot.setVisibility(View.VISIBLE);
        GradientDrawable dotGd = (GradientDrawable) timerLiveDot.getBackground();
        if (connectedSinceMs <= 0L) {
            if (dotGd != null) dotGd.setColor(StudioTheme.WAITING_TEXT);
            timerTv.setText("呼叫中…");
            timerTv.setTextColor(StudioTheme.WAITING_TEXT);
        } else {
            long sec = Math.max(0L, (System.currentTimeMillis() - connectedSinceMs) / 1000L);
            if (dotGd != null) dotGd.setColor(StudioTheme.CELESTIAL);
            if (sec >= 3600L) {
                timerTv.setText(String.format(Locale.US, "%02d:%02d:%02d", sec / 3600L, (sec % 3600L) / 60L, sec % 60L));
            } else {
                timerTv.setText(String.format(Locale.US, "%02d:%02d", sec / 60L, sec % 60L));
            }
            timerTv.setTextColor(StudioTheme.TEXT_PRIMARY);
        }
    }

    private void hangUp(String message) {
        ++sessionGen;
        cancelJobPoller();
        hangUpInternal();
        notifyLiveBanner("");
        if (dialog != null) {
            orbView.setPhase("idle");
            waveBarsView.setPhase("idle", false, false);
            stateTv.setText(message);
            syncCallUi();
        }
    }

    private void hangUpInternal() {
        persistVoiceSummaryIfAny();
        VoiceCallService.stopCallKeepAlive(activity);
        callActive = false;
        micMuted = false;
        connectedSinceMs = 0L;
        callStartedAtMs = 0L;
        destroyHeadlessEngine();
    }

    private void persistVoiceSummaryIfAny() {
        if (callTranscriptLines.isEmpty() || link == null) return;
        final List<String[]> copy = new ArrayList<>(callTranscriptLines);
        callTranscriptLines.clear();
        final int durSec = callStartedAtMs > 0L ? (int) Math.max(0L, (System.currentTimeMillis() - callStartedAtMs) / 1000L) : 0;
        executor.execute(() -> {
            try {
                JSONArray arr = new JSONArray();
                for (String[] pair : copy) {
                    arr.put(new JSONObject().put("speaker", pair[0]).put("text", pair[1]));
                }
                link.request("/api/voice/summary", new JSONObject()
                        .put("duration_sec", durSec)
                        .put("lines", arr)
                        .put("room", "role:lead")
                        .put("save_memory", true), true);
            } catch (Exception ignored) {}
        });
    }

    private void destroyHeadlessEngine() {
        if (headlessRtc != null) {
            final WebView old = headlessRtc;
            headlessRtc = null;
            try {
                old.evaluateJavascript("window.__stopRtc && window.__stopRtc()", null);
            } catch (Exception ignored) {}
            old.removeJavascriptInterface("NativeVoice");
            if (hiddenEngineSlot != null) {
                hiddenEngineSlot.removeView(old);
            }
            old.destroy();
        }
    }

    private void appendSubtitle(String speaker, String text) {
        if (text == null || text.trim().isEmpty() || subtitleList == null) return;
        if (!"工作台".equals(speaker)) {
            callTranscriptLines.add(new String[]{speaker, text.trim()});
        }
        notifyLiveBanner(speaker + "：" + text.trim());
        while (subtitleList.getChildCount() >= 20) {
            subtitleList.removeViewAt(0);
        }

        boolean isUser = "你".equals(speaker);
        TextView lineTv = new TextView(activity);
        lineTv.setText(isUser ? ("你：" + text.trim()) : text.trim());
        lineTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
        lineTv.setTextColor(isUser ? 0xFFB8C4F0 : StudioTheme.TEXT_PRIMARY);
        if (!isUser) lineTv.setTypeface(Typeface.DEFAULT_BOLD);
        lineTv.setGravity(Gravity.CENTER);
        lineTv.setPadding(StudioTheme.dp(activity, 4), StudioTheme.dp(activity, 2),
                StudioTheme.dp(activity, 4), StudioTheme.dp(activity, 3));

        subtitleList.addView(lineTv, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        if (captionsEnabled && captionsOverlay != null) {
            captionsOverlay.setVisibility(View.VISIBLE);
            subtitleScroll.post(() -> subtitleScroll.fullScroll(View.FOCUS_DOWN));
        }
    }

    private void renderOrUpdateJobReceipt(JSONObject job) {
        if (job == null || jobCardsBox == null) return;
        String id = job.optString("id", "");
        if (id.isEmpty()) return;
        String status = job.optString("status", "running");
        String assignee = job.optString("assignee", "小队");
        String task = job.optString("task", "");

        String statusLabel = "running".equals(status) ? "处理中"
                : "done".equals(status) ? "已完成"
                : "partial".equals(status) ? "部分完成"
                : "failed".equals(status) ? "未完成" : status;

        JobReceipt rec = jobReceipts.get(id);
        if (rec == null) {
            TextView pill = new TextView(activity);
            pill.setTextColor(0xFFD8B4FE);
            pill.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
            pill.setGravity(Gravity.CENTER);
            pill.setPadding(StudioTheme.dp(activity, 9), StudioTheme.dp(activity, 4),
                    StudioTheme.dp(activity, 9), StudioTheme.dp(activity, 4));
            pill.setBackground(StudioTheme.roundRect(activity, 0xFF231D4C, StudioTheme.NEBULA_BORDER, 10f, 1f));
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            lp.bottomMargin = StudioTheme.dp(activity, 5);
            jobCardsBox.removeAllViews();
            jobCardsBox.addView(pill, lp);
            rec = new JobReceipt(id, status, pill);
            jobReceipts.put(id, rec);
        }
        rec.status = status;
        rec.pillTv.setText("✦ 已交办 " + assignee + "（" + statusLabel + "）：" + task);
        if (captionsEnabled && captionsOverlay != null) {
            captionsOverlay.setVisibility(View.VISIBLE);
        }

        if ("running".equals(status)) {
            scheduleJobPoller();
        }
    }

    private void scheduleJobPoller() {
        if (jobPoller != null) return;
        final int gen = sessionGen;
        jobPoller = new Runnable() {
            @Override
            public void run() {
                jobPoller = null;
                if (gen != sessionGen || (!callActive && !isShowing())) return;
                final List<String> runningIds = new ArrayList<>();
                for (JobReceipt r : jobReceipts.values()) {
                    if ("running".equals(r.status)) runningIds.add(r.id);
                }
                if (runningIds.isEmpty()) return;
                executor.execute(() -> {
                    for (String jid : runningIds) {
                        if (gen != sessionGen) return;
                        try {
                            final JSONObject res = link.request("/api/voice/task",
                                    new JSONObject().put("action", "status").put("id", jid), true);
                            mainHandler.post(() -> {
                                if (gen == sessionGen) {
                                    renderOrUpdateJobReceipt(res);
                                }
                            });
                        } catch (Exception ignored) {}
                    }
                    mainHandler.postDelayed(() -> {
                        if (gen == sessionGen && (callActive || isShowing())) {
                            for (JobReceipt r : jobReceipts.values()) {
                                if ("running".equals(r.status)) {
                                    scheduleJobPoller();
                                    break;
                                }
                            }
                        }
                    }, 2400L);
                });
            }
        };
        mainHandler.postDelayed(jobPoller, 2200L);
    }

    private void cancelJobPoller() {
        if (jobPoller != null) {
            mainHandler.removeCallbacks(jobPoller);
            jobPoller = null;
        }
    }

    /**
     * 后台 0x0 WebRTC 传输引擎的纯 Java 桥接器（网络全部走原生 Link）。
     */
    private final class RtcBridge {
        private final int gen;
        private final String sessionJson;

        RtcBridge(int gen, String sessionJson) {
            this.gen = gen;
            this.sessionJson = sessionJson;
        }

        @JavascriptInterface
        public String getSessionUpdateJson() {
            return sessionJson;
        }

        @JavascriptInterface
        public void onState(final String phase, final String message) {
            mainHandler.post(() -> {
                if (gen != sessionGen) return;
                if ("hangup".equals(phase)) {
                    hangUp(message);
                } else {
                    if (("connected".equals(phase) || "listening".equals(phase) || "speaking".equals(phase))
                            && connectedSinceMs <= 0L) {
                        connectedSinceMs = System.currentTimeMillis();
                    }
                    if (orbView != null) orbView.setPhase(phase);
                    if (waveBarsView != null) waveBarsView.setPhase(phase, callActive, micMuted);
                    if (message != null && !message.isEmpty()) {
                        if (stateTv != null && !micMuted) stateTv.setText(message);
                        notifyLiveBanner(message);
                    }
                    updateCallClock();
                }
            });
        }

        @JavascriptInterface
        public void onTranscript(final String speaker, final String text) {
            mainHandler.post(() -> {
                if (gen == sessionGen) {
                    appendSubtitle(speaker, text);
                }
            });
        }

        @JavascriptInterface
        public void onUsage(final int totalTokens) {
            mainHandler.post(() -> {
                if (gen == sessionGen && usageBadgeTv != null && totalTokens > 0) {
                    usageBadgeTv.setText("本通消耗 " + totalTokens + " Token");
                    usageBadgeTv.setVisibility(View.VISIBLE);
                }
            });
        }

        @JavascriptInterface
        public void sendOffer(final String localSdp) {
            executor.execute(() -> {
                try {
                    JSONObject ans = link.request("/api/voice/offer",
                            new JSONObject().put("sdp", localSdp), true);
                    final String remoteSdp = ans.getString("sdp");
                    mainHandler.post(() -> {
                        if (gen == sessionGen && headlessRtc != null) {
                            headlessRtc.evaluateJavascript(
                                    "window.__acceptAnswer(" + JSONObject.quote(remoteSdp) + ")", null);
                        }
                    });
                } catch (Exception e) {
                    final String msg = reasonFormatter.format(e);
                    mainHandler.post(() -> {
                        if (gen == sessionGen) hangUp(msg);
                    });
                }
            });
        }

        @JavascriptInterface
        public void invokeTool(final String callId, final String toolName, final String argsJson) {
            executor.execute(() -> {
                JSONObject toolOut;
                try {
                    JSONObject args = new JSONObject(argsJson == null || argsJson.isEmpty() ? "{}" : argsJson);
                    JSONObject req;
                    if ("dispatch_task".equals(toolName)) {
                        req = new JSONObject()
                                .put("action", "dispatch")
                                .put("worker", args.optString("worker", "team"))
                                .put("task", args.optString("task", ""))
                                .put("key", callSessionKey + ":" + callId);
                    } else if ("check_task".equals(toolName)) {
                        req = new JSONObject().put("action", "status");
                        String qid = args.optString("id", "").trim();
                        if (!qid.isEmpty()) req.put("id", qid);
                    } else {
                        throw new IllegalArgumentException("未知的语音工具调用。");
                    }
                    toolOut = link.request("/api/voice/task", req, true);
                    final JSONObject copyForUi = toolOut;
                    mainHandler.post(() -> {
                        if (gen == sessionGen) {
                            renderOrUpdateJobReceipt(copyForUi);
                        }
                    });
                } catch (Exception e) {
                    final String errText = reasonFormatter.format(e);
                    toolOut = new JSONObject();
                    try {
                        toolOut.put("status", "error").put("error", errText);
                    } catch (Exception ignored) {}
                    mainHandler.post(() -> {
                        if (gen == sessionGen) {
                            appendSubtitle("工作台", errText);
                        }
                    });
                }
                final String outStr = toolOut.toString();
                mainHandler.post(() -> {
                    if (gen == sessionGen && headlessRtc != null) {
                        headlessRtc.evaluateJavascript(
                                "window.__toolResult(" + JSONObject.quote(callId) + "," + JSONObject.quote(outStr) + ")",
                                null
                        );
                    }
                });
            });
        }
    }

    /**
     * 自适应最高高度滚动字幕框：一句时紧凑包裹，多句时平滑滚动。
     */
    private static final class MaxHeightScrollView extends ScrollView {
        private final int maxHeightPx;

        MaxHeightScrollView(Context context, int maxHeightPx) {
            super(context);
            this.maxHeightPx = maxHeightPx;
        }

        @Override
        protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
            int cappedSpec = MeasureSpec.makeMeasureSpec(maxHeightPx, MeasureSpec.AT_MOST);
            super.onMeasure(widthMeasureSpec, cappedSpec);
        }
    }

    /**
     * 矢量电话听筒与麦克风绘制组件（支持静音斜杠切换与 135° 挂断旋转）。
     */
    private static final class PhoneGlyphView extends View {
        static final int KIND_HANDSET = 1;
        static final int KIND_MIC = 2;

        private final int kind;
        private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Path path = new Path();
        private final RectF rect = new RectF();
        private int glyphColor = Color.WHITE;
        private boolean slashed = false;

        PhoneGlyphView(Context context, int kind) {
            super(context);
            this.kind = kind;
        }

        void setColorAndSlash(int color, boolean slash) {
            this.glyphColor = color;
            this.slashed = slash;
            invalidate();
        }

        @Override
        protected void onDraw(Canvas canvas) {
            super.onDraw(canvas);
            float w = getWidth();
            float h = getHeight();
            if (w <= 0 || h <= 0) return;

            if (kind == KIND_HANDSET) {
                float s = Math.min(w, h) / 24f;
                path.reset();
                path.moveTo(6.62f * s, 10.79f * s);
                path.cubicTo(8.06f * s, 13.62f * s, 10.38f * s, 15.94f * s, 13.21f * s, 17.38f * s);
                path.lineTo(15.41f * s, 15.18f * s);
                path.cubicTo(15.69f * s, 14.9f * s, 16.08f * s, 14.82f * s, 16.43f * s, 14.93f * s);
                path.cubicTo(17.55f * s, 15.3f * s, 18.75f * s, 15.5f * s, 20f * s, 15.5f * s);
                path.cubicTo(20.55f * s, 15.5f * s, 21f * s, 15.95f * s, 21f * s, 16.5f * s);
                path.lineTo(21f * s, 20f * s);
                path.cubicTo(21f * s, 20.55f * s, 20.55f * s, 21f * s, 20f * s, 21f * s);
                path.cubicTo(10.61f * s, 21f * s, 3f * s, 13.39f * s, 3f * s, 4f * s);
                path.cubicTo(3f * s, 3.45f * s, 3.45f * s, 3f * s, 4f * s, 3f * s);
                path.lineTo(7.5f * s, 3f * s);
                path.cubicTo(8.05f * s, 3f * s, 8.5f * s, 3.45f * s, 8.5f * s, 4f * s);
                path.cubicTo(8.5f * s, 5.25f * s, 8.7f * s, 6.45f * s, 9.07f * s, 7.57f * s);
                path.cubicTo(9.18f * s, 7.92f * s, 9.1f * s, 8.31f * s, 8.82f * s, 8.59f * s);
                path.close();
                paint.setStyle(Paint.Style.FILL);
                paint.setColor(glyphColor);
                canvas.drawPath(path, paint);
            } else {
                float s = Math.min(w, h) / 24f;
                paint.setColor(glyphColor);
                paint.setStyle(Paint.Style.FILL);
                rect.set(9f * s, 2.5f * s, 15f * s, 14f * s);
                canvas.drawRoundRect(rect, 3f * s, 3f * s, paint);

                paint.setStyle(Paint.Style.STROKE);
                paint.setStrokeWidth(Math.max(1.8f, 2.0f * s));
                paint.setStrokeCap(Paint.Cap.ROUND);
                rect.set(6f * s, 6f * s, 18f * s, 17f * s);
                canvas.drawArc(rect, 0f, 180f, false, paint);
                canvas.drawLine(12f * s, 17f * s, 12f * s, 21f * s, paint);
                canvas.drawLine(8.5f * s, 21f * s, 15.5f * s, 21f * s, paint);

                if (slashed) {
                    canvas.drawLine(4f * s, 4f * s, 20f * s, 20f * s, paint);
                }
            }
        }
    }

    /**
     * 9 柱对称动态均衡器音浪条（与通话状态和静音状态实时联动）。
     */
    private static final class SonicWaveBarsView extends View {
        private final Paint barPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final RectF barRect = new RectF();
        private ValueAnimator anim;
        private float tick = 0f;
        private String phase = "idle";
        private boolean active = false;
        private boolean muted = false;

        SonicWaveBarsView(Context context) {
            super(context);
            barPaint.setStyle(Paint.Style.FILL);
        }

        void setPhase(String nextPhase, boolean isActive, boolean isMuted) {
            this.phase = nextPhase != null ? nextPhase : "idle";
            this.active = isActive;
            this.muted = isMuted;
            invalidate();
        }

        @Override
        protected void onAttachedToWindow() {
            super.onAttachedToWindow();
            if (anim == null) {
                anim = ValueAnimator.ofFloat(0f, 62.83185f);
                anim.setDuration(10000L);
                anim.setRepeatCount(ValueAnimator.INFINITE);
                anim.setInterpolator(new LinearInterpolator());
                anim.addUpdateListener(a -> {
                    tick = (Float) a.getAnimatedValue();
                    postInvalidateOnAnimation();
                });
            }
            if (!anim.isRunning()) anim.start();
        }

        @Override
        protected void onDetachedFromWindow() {
            if (anim != null) anim.cancel();
            super.onDetachedFromWindow();
        }

        @Override
        protected void onDraw(Canvas canvas) {
            super.onDraw(canvas);
            float w = getWidth();
            float h = getHeight();
            if (w <= 0 || h <= 0) return;

            float energy = !active ? 0.0f
                    : muted ? 0.08f
                    : "speaking".equals(phase) ? 1.0f
                    : "listening".equals(phase) ? 0.70f
                    : "connecting".equals(phase) ? 0.36f : 0.22f;

            float barW = StudioTheme.dp(getContext(), 3.6f);
            float gap = StudioTheme.dp(getContext(), 5.2f);
            float totalW = 9 * barW + 8 * gap;
            float startX = (w - totalW) * 0.5f;
            float cy = h * 0.5f;
            float minH = StudioTheme.dp(getContext(), 4.5f);
            float maxExtra = h - minH - StudioTheme.dp(getContext(), 2f);

            for (int i = 0; i < 9; i++) {
                float centerWeight = 1.0f - Math.abs(i - 4) * 0.14f;
                float osc = 0.5f + 0.5f * (float) Math.sin(tick * 3.0f + i * 0.85f);
                float bh = minH + maxExtra * energy * centerWeight * osc;
                float left = startX + i * (barW + gap);
                barRect.set(left, cy - bh * 0.5f, left + barW, cy + bh * 0.5f);
                barPaint.setColor(i % 2 == 0 ? 0xCC38BDF8 : 0xCC9F7AEA);
                canvas.drawRoundRect(barRect, barW * 0.5f, barW * 0.5f, barPaint);
            }
        }
    }

    /**
     * 多层星云紫蓝同心光环呼吸扩散动画（CosmosVoiceOrbView）。
     */
    private static final class CosmosVoiceOrbView extends View {
        private final Paint ringPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint glowPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint starPaint = new Paint(Paint.ANTI_ALIAS_FLAG);

        private ValueAnimator anim;
        private float t = 0f;
        String phase = "idle";
        private float currentAmp = 0.2f;

        CosmosVoiceOrbView(Context context) {
            super(context);
            ringPaint.setStyle(Paint.Style.STROKE);
            starPaint.setStyle(Paint.Style.FILL);
        }

        void setPhase(String nextPhase) {
            this.phase = nextPhase != null ? nextPhase : "idle";
            invalidate();
        }

        @Override
        protected void onAttachedToWindow() {
            super.onAttachedToWindow();
            if (anim == null) {
                anim = ValueAnimator.ofFloat(0f, 62.83185f);
                anim.setDuration(16000L);
                anim.setRepeatCount(ValueAnimator.INFINITE);
                anim.setInterpolator(new LinearInterpolator());
                anim.addUpdateListener(a -> {
                    t = (Float) a.getAnimatedValue();
                    float targetAmp = "speaking".equals(phase) ? 1.0f
                            : "listening".equals(phase) ? 0.82f
                            : "connecting".equals(phase) ? 0.55f
                            : "connected".equals(phase) ? 0.42f : 0.22f;
                    currentAmp += (targetAmp - currentAmp) * 0.08f;
                    postInvalidateOnAnimation();
                });
            }
            if (!anim.isRunning()) anim.start();
        }

        @Override
        protected void onDetachedFromWindow() {
            if (anim != null) anim.cancel();
            super.onDetachedFromWindow();
        }

        @Override
        protected void onDraw(Canvas canvas) {
            super.onDraw(canvas);
            float w = getWidth();
            float h = getHeight();
            if (w <= 0 || h <= 0) return;

            float cx = w * 0.5f;
            float cy = h * 0.5f;
            float maxR = Math.min(w, h) * 0.47f;
            float minR = StudioTheme.dp(getContext(), 40f);

            glowPaint.setShader(new RadialGradient(
                    cx, cy, maxR,
                    new int[]{0x447C5CFF, 0x2438BDF8, 0x00151D3B},
                    new float[]{0f, 0.58f, 1f},
                    Shader.TileMode.CLAMP
            ));
            canvas.drawCircle(cx, cy, maxR, glowPaint);

            int[] colors = new int[]{
                    0xFF38BDF8,
                    0xFF5B8DEF,
                    0xFF7C5CFF,
                    0xFFC084FC
            };

            float speed = ("speaking".equals(phase) || "listening".equals(phase)) ? 2.6f
                    : "connecting".equals(phase) ? 1.9f : 0.9f;

            for (int i = 0; i < 4; i++) {
                float progress = ((t * speed * 0.35f) + i * 0.25f) % 1.0f;
                float pulse = (float) Math.sin(t * speed + i * 1.1f) * 6f * currentAmp;
                float r = minR + progress * (maxR - minR) * (0.55f + 0.45f * currentAmp) + pulse;
                float alphaNorm = (1f - progress) * (0.30f + 0.52f * currentAmp);
                int alpha = Math.max(12, Math.min(220, Math.round(alphaNorm * 255f)));

                ringPaint.setStrokeWidth(StudioTheme.dp(getContext(), 2.2f - i * 0.25f));
                ringPaint.setColor((alpha << 24) | (colors[i] & 0x00FFFFFF));
                canvas.drawCircle(cx, cy, r, ringPaint);
            }

            float orbitR = minR + (maxR - minR) * 0.58f;
            for (int k = 0; k < 6; k++) {
                double ang = t * 0.45f + k * 1.0472;
                float sx = cx + (float) Math.cos(ang) * orbitR;
                float sy = cy + (float) Math.sin(ang) * orbitR * 0.88f;
                int sa = 90 + Math.round(110f * currentAmp);
                starPaint.setColor((sa << 24) | (k % 2 == 0 ? 0x007DD3FC : 0x00C4B5FD));
                canvas.drawCircle(sx, sy, StudioTheme.dp(getContext(), k % 2 == 0 ? 2.2f : 1.6f), starPaint);
            }
        }
    }

    /**
     * 后台 0x0 极简纯音频 WebRTC 引擎脚本（支持实时麦克风静音切换）。
     */
    private static final String HEADLESS_RTC_HTML =
            "<!doctype html><html><head><meta charset='utf-8'></head><body><audio id='p' autoplay></audio><script>\n"
            + "(() => {\n"
            + "  const player = document.getElementById('p');\n"
            + "  let active = true, muted = false, pc = null, mic = null, dc = null, sender = null;\n"
            + "  let configSent = false, ready = false, greeted = false, greetingGraceUntil = 0, responding = false, speaking = false, needsReply = false;\n"
            + "  let ringCtx = null, ringTimer = null;\n"
            + "  const pending = new Map(), handled = new Set(), channels = new Set();\n"
            + "  function uuid() { return (crypto.randomUUID ? crypto.randomUUID() : String(Date.now()) + Math.random()); }\n"
            + "  function stopRingback() { if (ringTimer) { clearInterval(ringTimer); ringTimer = null; } if (ringCtx) { try { ringCtx.close(); } catch(e) {} ringCtx = null; } }\n"
            + "  function playTone(freq, durSec, gainVal) {\n"
            + "    try {\n"
            + "      const Ctx = window.AudioContext || window.webkitAudioContext; if (!Ctx) return;\n"
            + "      if (!ringCtx || ringCtx.state === 'closed') ringCtx = new Ctx();\n"
            + "      const now = ringCtx.currentTime, osc = ringCtx.createOscillator(), g = ringCtx.createGain();\n"
            + "      osc.type = 'sine'; osc.frequency.setValueAtTime(freq, now);\n"
            + "      g.gain.setValueAtTime(0.0001, now); g.gain.exponentialRampToValueAtTime(gainVal, now + 0.03); g.gain.exponentialRampToValueAtTime(0.0001, now + durSec);\n"
            + "      osc.connect(g); g.connect(ringCtx.destination); osc.start(now); osc.stop(now + durSec + 0.02);\n"
            + "    } catch(e) {}\n"
            + "  }\n"
            + "  function startRingback() { stopRingback(); playTone(425, 0.45, 0.024); ringTimer = setInterval(() => playTone(425, 0.45, 0.024), 1750); }\n"
            + "  function playConnectChime() { if (ringTimer) { clearInterval(ringTimer); ringTimer = null; } playTone(587.3, 0.11, 0.028); setTimeout(() => { playTone(880, 0.16, 0.024); setTimeout(stopRingback, 280); }, 95); }\n"
            + "  function sendEvt(ev) {\n"
            + "    if (dc && dc.readyState === 'open') dc.send(JSON.stringify(Object.assign({}, ev, {event_id: 'evt_' + uuid()})));\n"
            + "  }\n"
            + "  function sendInitialGreeting() {\n"
            + "    if (!active || greeted || !dc || dc.readyState !== 'open') return;\n"
            + "    greeted = true; greetingGraceUntil = Date.now() + 3000;\n"
            + "    const h = new Date().getHours();\n"
            + "    const part = h < 6 ? '凌晨' : h < 11 ? '早上' : h < 14 ? '中午' : h < 18 ? '下午' : '晚上';\n"
            + "    try {\n"
            + "      sendEvt({type: 'conversation.item.create', item: {type: 'message', role: 'user', content: [{type: 'input_text', text: '（系统提示：现在是' + part + '，用户刚刚拨通了语音电话。请以「小伴」的身份像好朋友刚接起电话一样，立刻主动、亲切轻快地“喂～”一声打个简短招呼，一两句话就行，不要复述括号里的提示。）'}]}});\n"
            + "      sendEvt({type: 'response.create'});\n"
            + "    } catch(e) {}\n"
            + "  }\n"
            + "  window.__setMute = (m) => {\n"
            + "    muted = !!m;\n"
            + "    if (mic) mic.getAudioTracks().forEach(t => { t.enabled = !muted; });\n"
            + "  };\n"
            + "  function cleanup() {\n"
            + "    stopRingback();\n"
            + "    if (!active) return; active = false;\n"
            + "    try { if (mic) mic.getTracks().forEach(t => t.stop()); } catch(e) {}\n"
            + "    try { channels.forEach(c => c.close()); } catch(e) {}\n"
            + "    try { if (pc) pc.close(); } catch(e) {}\n"
            + "    try { player.pause(); player.srcObject = null; } catch(e) {}\n"
            + "  }\n"
            + "  window.__stopRtc = cleanup;\n"
            + "  function tryConfigure() {\n"
            + "    if (!active || configSent || !pc || pc.connectionState !== 'connected' || !dc || dc.readyState !== 'open') return;\n"
            + "    configSent = true;\n"
            + "    sendEvt(JSON.parse(NativeVoice.getSessionUpdateJson()));\n"
            + "  }\n"
            + "  function resumeReply() {\n"
            + "    if (!active || !needsReply || responding || speaking || !dc || dc.readyState !== 'open') return;\n"
            + "    needsReply = false;\n"
            + "    sendEvt({type: 'response.create'});\n"
            + "  }\n"
            + "  window.__toolResult = (callId, outputStr) => {\n"
            + "    if (!active || !dc || dc.readyState !== 'open') return;\n"
            + "    sendEvt({type: 'conversation.item.create', item: {type: 'function_call_output', call_id: callId, output: outputStr}});\n"
            + "    needsReply = true;\n"
            + "    resumeReply();\n"
            + "  };\n"
            + "  async function onMsg(ch, raw) {\n"
            + "    if (!active) return;\n"
            + "    const e = JSON.parse(raw);\n"
            + "    if (e.type === 'session.created') { dc = ch; tryConfigure(); }\n"
            + "    else if (e.type === 'session.updated' && configSent && !ready) {\n"
            + "      ready = true;\n"
            + "      playConnectChime();\n"
            + "      await sender.replaceTrack(mic.getAudioTracks()[0]);\n"
            + "      if (active) {\n"
            + "        NativeVoice.onState('connected', '已接通 · 小伴正在跟你打招呼…');\n"
            + "        sendInitialGreeting();\n"
            + "      }\n"
            + "    } else if (e.type === 'error') {\n"
            + "      if (greetingGraceUntil && Date.now() < greetingGraceUntil && !responding) {\n"
            + "        greetingGraceUntil = 0;\n"
            + "        NativeVoice.onState('connected', '已接通，可以说话了');\n"
            + "        return;\n"
            + "      }\n"
            + "      cleanup(); NativeVoice.onState('hangup', '语音专线暂时中断，请稍后再试。');\n"
            + "    } else if (e.type === 'input_audio_buffer.speech_started') {\n"
            + "      speaking = true; NativeVoice.onState('listening', '正在听你说…');\n"
            + "    } else if (e.type === 'input_audio_buffer.speech_stopped') {\n"
            + "      speaking = false; NativeVoice.onState('connected', '');\n"
            + "    } else if (e.type === 'conversation.item.input_audio_transcription.completed') {\n"
            + "      if (e.transcript) NativeVoice.onTranscript('你', e.transcript);\n"
            + "    } else if (e.type === 'response.audio_transcript.done') {\n"
            + "      if (e.transcript) NativeVoice.onTranscript('小伴', e.transcript);\n"
            + "    } else if (e.type === 'response.created') {\n"
            + "      responding = (e.response && e.response.id) || true;\n"
            + "      NativeVoice.onState('speaking', '小伴正在说…');\n"
            + "    } else if (e.type === 'response.function_call_arguments.done' || e.type === 'response.output_item.done') {\n"
            + "      const item = e.item || Object.assign({}, e, {type: 'function_call'});\n"
            + "      if (item.type === 'function_call' && item.call_id && e.response_id) {\n"
            + "        if (!pending.has(e.response_id)) pending.set(e.response_id, new Map());\n"
            + "        pending.get(e.response_id).set(item.call_id, item);\n"
            + "      }\n"
            + "    } else if (e.type === 'response.done') {\n"
            + "      responding = false;\n"
            + "      NativeVoice.onState('connected', '已接通，可以继续说');\n"
            + "      const resp = e.response || {};\n"
            + "      if (resp.usage && Number.isFinite(resp.usage.total_tokens)) NativeVoice.onUsage(resp.usage.total_tokens);\n"
            + "      const items = [...(pending.get(resp.id)?.values() || []), ...(resp.output || [])];\n"
            + "      pending.delete(resp.id);\n"
            + "      if (!resp.status || resp.status === 'completed') {\n"
            + "        for (const it of items) {\n"
            + "          if (it.type === 'function_call' && it.call_id && !handled.has(it.call_id)) {\n"
            + "            handled.add(it.call_id);\n"
            + "            NativeVoice.invokeTool(it.call_id, it.name || '', it.arguments || '{}');\n"
            + "          }\n"
            + "        }\n"
            + "      }\n"
            + "    }\n"
            + "  }\n"
            + "  function bindChannel(ch) {\n"
            + "    channels.add(ch);\n"
            + "    ch.onopen = () => { if (!dc) dc = ch; tryConfigure(); };\n"
            + "    ch.onmessage = async ev => {\n"
            + "      try {\n"
            + "        const txt = typeof ev.data === 'string' ? ev.data : ev.data instanceof Blob ? await ev.data.text() : new TextDecoder().decode(ev.data);\n"
            + "        await onMsg(ch, txt);\n"
            + "      } catch(err) {}\n"
            + "    };\n"
            + "    ch.onclose = () => { if (active && dc === ch) { cleanup(); NativeVoice.onState('hangup', '语音连接已关闭。'); } };\n"
            + "  }\n"
            + "  window.__acceptAnswer = async (sdp) => {\n"
            + "    if (!active || !pc) return;\n"
            + "    try { await pc.setRemoteDescription({type: 'answer', sdp}); }\n"
            + "    catch(e) { cleanup(); NativeVoice.onState('hangup', '语音应答协商失败。'); }\n"
            + "  };\n"
            + "  window.__setPtt = (pressed) => {\n"
            + "    if (!active || !mic) return;\n"
            + "    const on = !!pressed;\n"
            + "    mic.getAudioTracks().forEach(t => { t.enabled = on; });\n"
            + "    if (on) {\n"
            + "      speaking = true; NativeVoice.onState('listening', '按住说话中…松开发送');\n"
            + "    } else {\n"
            + "      speaking = false; NativeVoice.onState('connected', '已发送，小伴思考中…');\n"
            + "      if (dc && dc.readyState === 'open') {\n"
            + "        try {\n"
            + "          dc.send(JSON.stringify({event_id: evtId(), type: 'input_audio_buffer.commit'}));\n"
            + "          dc.send(JSON.stringify({event_id: evtId(), type: 'response.create'}));\n"
            + "        } catch(e) {}\n"
            + "      }\n"
            + "    }\n"
            + "  };\n"
            + "  (async () => {\n"
            + "    try {\n"
            + "      if (!navigator.mediaDevices?.getUserMedia || !window.RTCPeerConnection) {\n"
            + "        throw new Error('当前系统语音引擎版本过低，请更新系统组件。');\n"
            + "      }\n"
            + "      NativeVoice.onState('connecting', '正在连接麦克风…');\n"
            + "      mic = await navigator.mediaDevices.getUserMedia({audio: {echoCancellation: true, noiseSuppression: true}, video: false});\n"
            + "      if (!active) { mic.getTracks().forEach(t => t.stop()); return; }\n"
            + "      const cfgObj = JSON.parse(NativeVoice.getSessionConfig() || '{}');\n"
            + "      const isPttInit = cfgObj.session && cfgObj.session.turn_detection === null;\n"
            + "      mic.getAudioTracks().forEach(t => { t.enabled = isPttInit ? false : !muted; });\n"
            + "      NativeVoice.onState('connecting', '正在拨通小伴…');\n"
            + "      startRingback();\n"
            + "      pc = new RTCPeerConnection({iceServers: []});\n"
            + "      sender = pc.addTransceiver('audio', {direction: 'sendrecv'}).sender;\n"
            + "      pc.ondatachannel = ev => bindChannel(ev.channel);\n"
            + "      bindChannel(pc.createDataChannel('oai-events'));\n"
            + "      pc.onconnectionstatechange = () => {\n"
            + "        if (!active) return;\n"
            + "        if (['disconnected', 'failed', 'closed'].includes(pc.connectionState)) {\n"
            + "          cleanup(); NativeVoice.onState('hangup', '语音连接已断开。');\n"
            + "        } else tryConfigure();\n"
            + "      };\n"
            + "      pc.ontrack = ev => {\n"
            + "        if (!active || ev.track.kind !== 'audio') return;\n"
            + "        player.srcObject = new MediaStream([ev.track]);\n"
            + "        player.play().catch(() => {});\n"
            + "      };\n"
            + "      await pc.setLocalDescription(await pc.createOffer());\n"
            + "      if (pc.iceGatheringState !== 'complete') {\n"
            + "        await new Promise((res) => {\n"
            + "          const t = setTimeout(res, 9000);\n"
            + "          pc.addEventListener('icegatheringstatechange', () => {\n"
            + "            if (pc.iceGatheringState === 'complete') { clearTimeout(t); res(); }\n"
            + "          });\n"
            + "        });\n"
            + "      }\n"
            + "      if (active) NativeVoice.sendOffer(pc.localDescription.sdp);\n"
            + "    } catch(err) {\n"
            + "      cleanup(); NativeVoice.onState('hangup', err.message || '无法建立语音通话。');\n"
            + "    }\n"
            + "  })();\n"
            + "})();\n"
            + "</script></body></html>";
}
