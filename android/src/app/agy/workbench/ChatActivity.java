package app.agy.workbench;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.app.Dialog;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Color;
import android.graphics.Outline;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.text.Editable;
import android.text.InputType;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.util.Base64;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.ViewOutlineProvider;
import android.view.Window;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.spec.GCMParameterSpec;
import org.json.JSONArray;
import org.json.JSONObject;

/**
 * 100% 纯原生 Android 平板客户端主界面（深邃神秘星空 Starry Cosmos 视觉体系，零 WebView 界面，零绿色）。
 * 完整支持局域网 TLS 电脑直连 + 电脑关机后国内服务器自动无缝接力。
 */
public class ChatActivity extends Activity
        implements WorkbenchDialogs.HostCallbacks, WorkspaceSideDrawer.Host {

    private static final String KEY_ALIAS = "agy.tablet.device.v1";
    private static final int REQ_SAVE_DOC = 7;
    private static final int REQ_PICK_IMAGE = 8;
    private static final int REQ_CAPTURE_PHOTO = 9;
    private static final int REQ_PICK_FILE = 10;

    private static final class PendingAttachment {
        final String id;
        final String name;
        final String kind;
        final String sizeLabel;
        final Bitmap thumb;
        PendingAttachment(String id, String name, String kind, String sizeLabel, Bitmap thumb) {
            this.id = id;
            this.name = name;
            this.kind = kind;
            this.sizeLabel = sizeLabel;
            this.thumb = thumb;
        }
    }

    private final List<PendingAttachment> pendingAttachments = new ArrayList<>();
    private final Map<String, Bitmap> attachmentBitmaps = new HashMap<>();
    private final List<JSONObject> searchHistoryHits = new ArrayList<>();
    private String searchLastQuery = "";
    private final Runnable searchDebounceTask = () -> {
        String q = this.searchInput != null ? this.searchInput.getText().toString().trim() : "";
        runGlobalHistorySearch(q);
    };

    private final ExecutorService jobs = Executors.newFixedThreadPool(5);
    private final Handler main = new Handler(Looper.getMainLooper());
    private SharedPreferences prefs;
    private Link link;
    private volatile int generation;
    private byte[] pendingDownloadBytes;

    // 核心业务状态
    private final List<Models.RoleItem> roles = new ArrayList<>();
    private final Map<String, Models.RoleItem> roleMap = new LinkedHashMap<>();
    private final List<Models.GroupItem> groups = new ArrayList<>();
    private final List<Models.RunData> recentRuns = new ArrayList<>();
    private final List<Models.RunData> activeRuns = new ArrayList<>();
    private final List<Models.RunData> conversationRuns = new ArrayList<>();
    private final List<Models.SessionItem> currentSessions = new ArrayList<>();
    private Models.HostState hostState;
    private Models.RunData currentRun;
    private LinearLayout takeoverAlertBanner;
    private TextView takeoverAlertText;

    private String currentRoom = "role:lead";
    private String currentSession = "main";
    private int currentEpoch = 0;
    private String activeMode = "chat";
    private String dispatchRole = "writer";
    private String directoryTab = "private"; // "private" | "groups"
    private boolean localOnly = false;
    private boolean allowCloudTools = false;
    private boolean allowEdits = false;
    private boolean webSearchEnabled = false;
    private boolean computerUseEnabled = false;
    private final Set<String> selectedMentions = new HashSet<>();
    private final Map<String, String> drafts = new HashMap<>();
    private String lastStreamSignature = "";
    private boolean hasMoreHistory = false;
    private boolean loadingMoreHistory = false;
    private boolean inChatScreen = false;
    private boolean pollInFlight = false;

    // 零闪烁增量渲染与 25ms 匀速打字机状态
    private final Map<String, View> renderedTurnViews = new HashMap<>();
    private final Map<String, String> renderedTurnSigs = new HashMap<>();
    private final List<String> renderedTurnOrder = new ArrayList<>();
    private final Set<String> animatedTurnIds = new HashSet<>();
    private String renderedStageHeaderSig = "";
    private View trailingEpochBanner;
    private String justSentRunId;

    private String streamRunId;
    private String streamMode = ""; // "single" | "group"
    private String streamGroupRoleId;
    private int streamGroupSpokenCount;
    private LinearLayout streamCardLayout;
    private LinearLayout streamBodyHost;
    private TextView streamTextView;
    private TextView streamLiveBadge;
    private String streamTargetText = "";
    private int streamShownLen = 0;
    private double streamCharBudget = 0.0;
    private boolean streamFinalizing = false;
    private boolean typewriterScheduled = false;
    private Models.RunData streamPendingFinalRun;

    // 原生视图引用
    private boolean isWideTablet;
    private StarfieldView starfieldView;
    private View sidebarScrim;
    private LinearLayout sidebarContainer;
    private NavIconView navChatIcon;
    private NavIconView navTasksIcon;
    private EditText searchInput;
    private TextView tabPrivateBtn;
    private TextView tabGroupsBtn;
    private LinearLayout contactsList;
    private LinearLayout recentList;
    private View footerDot;
    private TextView footerStatusTv;
    private TextView serverModelBtn;

    private AvatarView headerAvatar;
    private TextView headerTitleTv;
    private TextView headerSubtitleTv;
    private TextView sessionPickerBtn;
    private TextView teamBuildBtn;
    private LinearLayout liveVoiceBar;
    private TextView liveVoiceTextTv;

    private ScrollView messagesScroll;
    private LinearLayout messagesList;
    private TextView noticeBanner;

    private HorizontalScrollView inChatMagicBar;
    private HorizontalScrollView mentionsScroll;
    private LinearLayout mentionsRow;
    private HorizontalScrollView attachmentsScroll;
    private LinearLayout attachmentsRow;
    private EditText promptInput;
    private TextView attachBtn;
    private TextView webSearchBtn;
    private TextView computerUseBtn;
    private TextView modeBtn;
    private TextView dispatchTargetBtn;
    private TextView accessBtn;
    private TextView sendBtn;
    private TextView scopeFootTv;

    private WorkbenchDialogs.HudSheet hudSheet;
    private WorkspaceSideDrawer sideDrawer;
    private VoiceCallDialog voiceDialog;
    private final Map<String, Bitmap> artifactBitmapCache = new HashMap<>();

    private final Runnable typewriterTick = new Runnable() {
        @Override public void run() {
            typewriterScheduled = false;
            onTypewriterTick();
        }
    };

    private final Runnable livePoller = new Runnable() {
        @Override public void run() {
            if (!inChatScreen || link == null) return;
            pollLiveState();
            boolean streaming = currentRun != null && ("running".equals(currentRun.status) || "waiting_pc".equals(currentRun.status));
            if (!streaming) {
                for (Models.RunData r : conversationRuns) {
                    if ("running".equals(r.status) || "waiting_pc".equals(r.status)) { streaming = true; break; }
                }
            }
            main.postDelayed(this, streaming ? 150L : 1500L);
        }
    };

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        getWindow().setStatusBarColor(StudioTheme.STATUS_BAR);
        if (Build.VERSION.SDK_INT >= 27) {
            getWindow().setNavigationBarColor(StudioTheme.NAV_RAIL);
        }
        prefs = getSharedPreferences("connection", MODE_PRIVATE);
        try {
            String pcAddr = prefs.getString("address", "");
            String pcPin = prefs.getString("pin", "");
            String pcTok = decryptOrEmpty(prefs.getString("token", ""));
            String srvUrl = prefs.getString("server_url", "");
            String srvPin = prefs.getString("server_pin", "");
            String srvTok = decryptOrEmpty(prefs.getString("server_token", ""));
            link = new Link(pcAddr, pcPin, pcTok, srvUrl, srvPin, srvTok);
            openNativeWorkspace();
        } catch (Exception ignored) {
            openConnectScreen();
        }
    }

    // =========================================================================
    // Android Keystore 硬件加密存取
    // =========================================================================
    private String decryptOrEmpty(String value) {
        if (value == null || value.isEmpty()) return "";
        try {
            return crypt(value, false);
        } catch (Exception ignored) {
            return "";
        }
    }

    private String crypt(String value, boolean encrypt) throws Exception {
        KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        if (!ks.containsAlias(KEY_ALIAS)) {
            if (!encrypt) throw new IOException("请重新配对连接。");
            KeyGenerator gen = KeyGenerator.getInstance("AES", "AndroidKeyStore");
            gen.init(new KeyGenParameterSpec.Builder(
                    KEY_ALIAS, KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                    .build());
            gen.generateKey();
        }
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        if (encrypt) {
            c.init(Cipher.ENCRYPT_MODE, ks.getKey(KEY_ALIAS, null));
            return Base64.encodeToString(c.getIV(), Base64.NO_WRAP) + "."
                    + Base64.encodeToString(c.doFinal(value.getBytes(StandardCharsets.UTF_8)), Base64.NO_WRAP);
        }
        String[] parts = value.split("\\.");
        c.init(Cipher.DECRYPT_MODE, ks.getKey(KEY_ALIAS, null),
                new GCMParameterSpec(128, Base64.decode(parts[0], Base64.DEFAULT)));
        return new String(c.doFinal(Base64.decode(parts[1], Base64.DEFAULT)), StandardCharsets.UTF_8);
    }

    private void saveRelayFallbackFromHost(JSONObject fallback) {
        if (fallback == null || link == null) return;
        try {
            String url = fallback.optString("url", "").trim();
            String pin = fallback.optString("pin", "").trim();
            String tok = fallback.optString("tablet_token", "").trim();
            if (url.isEmpty()) return;
            link.configureRelay(url, pin, tok);
            String enc = tok.isEmpty() ? prefs.getString("server_token", "") : crypt(tok, true);
            prefs.edit()
                    .putString("server_url", link.activeServerUrl())
                    .putString("server_pin", pin.toLowerCase(Locale.ROOT))
                    .putString("server_token", enc)
                    .apply();
        } catch (Exception ignored) {}
    }

    // =========================================================================
    // 1. 原生深空星穹连接与配对界面（双通道：电脑局域网 + 关机接力服务器）
    // =========================================================================
    private void openConnectScreen() {
        ++generation;
        inChatScreen = false;
        main.removeCallbacks(livePoller);
        stopActiveTypewriter();
        if (voiceDialog != null) voiceDialog.dismissAndHangUp();

        FrameLayout root = new FrameLayout(this);
        root.setBackground(StudioTheme.gradientRect(this, StudioTheme.STAGE_TOP, StudioTheme.STAGE_BOTTOM,
                android.graphics.drawable.GradientDrawable.Orientation.TOP_BOTTOM, 0, 0f, 0f));
        starfieldView = new StarfieldView(this);
        root.addView(starfieldView, new FrameLayout.LayoutParams(-1, -1));

        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        LinearLayout outer = new LinearLayout(this);
        outer.setGravity(Gravity.CENTER);
        int pad = StudioTheme.dp(this, 20);
        outer.setPadding(pad, pad, pad, pad);

        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        int cpad = StudioTheme.dp(this, 24);
        card.setPadding(cpad, cpad, cpad, cpad);
        card.setBackground(StudioTheme.roundRect(this, StudioTheme.CARD_SLATE, StudioTheme.BORDER, 22f, 1.2f));

        TextView title = new TextView(this);
        title.setText("✦ 连接星穹工作台或接力服务器");
        title.setTextColor(StudioTheme.TEXT_PRIMARY);
        title.setTextSize(TypedValue.COMPLEX_UNIT_SP, 21f);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        card.addView(title);

        TextView sub1 = new TextView(this);
        sub1.setText("1 · 同一 Wi-Fi 连接电脑：打开电脑端「连接平板」，填入电脑局域网地址完成 8 位数字核对。若电脑已绑定接力服务器，配对后会自动同步到本平板。");
        sub1.setTextColor(StudioTheme.TEXT_SECONDARY);
        sub1.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
        sub1.setPadding(0, StudioTheme.dp(this, 10), 0, StudioTheme.dp(this, 8));
        card.addView(sub1);

        final EditText addrInput = StudioTheme.styledInput(this, "电脑局域网地址，如 192.168.1.20");
        addrInput.setText(prefs.getString("address", ""));
        card.addView(addrInput);

        final TextView pairBtn = StudioTheme.nebulaButton(this, "配对连接电脑", 18f);
        LinearLayout.LayoutParams btnLp = new LinearLayout.LayoutParams(-1, -2);
        btnLp.topMargin = StudioTheme.dp(this, 10);
        card.addView(pairBtn, btnLp);

        View div = StudioTheme.divider(this, StudioTheme.SIDEBAR_DIVIDER, false);
        LinearLayout.LayoutParams dlp = new LinearLayout.LayoutParams(-1, StudioTheme.dp(this, 1));
        dlp.topMargin = StudioTheme.dp(this, 18);
        dlp.bottomMargin = StudioTheme.dp(this, 14);
        card.addView(div, dlp);

        TextView sub2 = new TextView(this);
        sub2.setText("2 · 电脑关机后继续用（云端接力服务器）：电脑离线时平板自动切换至此服务器；若电脑当前已关机，可直接填入服务器 HTTPS 地址与平板令牌。");
        sub2.setTextColor(StudioTheme.TEXT_SECONDARY);
        sub2.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
        sub2.setPadding(0, 0, 0, StudioTheme.dp(this, 8));
        card.addView(sub2);

        final EditText srvUrlInput = StudioTheme.styledInput(this, "服务器地址，如 https://starry.example.com:17935");
        srvUrlInput.setText(prefs.getString("server_url", ""));
        card.addView(srvUrlInput);

        boolean hasSavedSrvTok = !prefs.getString("server_token", "").isEmpty();
        final EditText srvTokInput = StudioTheme.styledInput(this,
                hasSavedSrvTok ? "已加密保存服务器令牌（留空沿用）" : "服务器 Tablet Token");
        srvTokInput.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
        LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(-1, -2);
        tlp.topMargin = StudioTheme.dp(this, 8);
        card.addView(srvTokInput, tlp);

        final EditText srvPinInput = StudioTheme.styledInput(this, "可选：自签名证书 SHA-256 指纹（正规域名留空）");
        srvPinInput.setText(prefs.getString("server_pin", ""));
        card.addView(srvPinInput, tlp);

        final TextView srvBtn = StudioTheme.pillButton(this, "保存并连接接力服务器",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 18f);
        srvBtn.setGravity(Gravity.CENTER);
        card.addView(srvBtn, btnLp);

        final TextView statusTv = new TextView(this);
        statusTv.setTextColor(StudioTheme.WAITING_TEXT);
        statusTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
        statusTv.setPadding(0, StudioTheme.dp(this, 12), 0, 0);
        card.addView(statusTv);

        if (link != null) {
            TextView backBtn = StudioTheme.pillButton(this, "返回当前星穹会话",
                    StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 18f);
            backBtn.setGravity(Gravity.CENTER);
            backBtn.setOnClickListener(v -> openNativeWorkspace());
            card.addView(backBtn, btnLp);
        }

        pairBtn.setOnClickListener(v -> startLanPairing(addrInput.getText().toString().trim(), pairBtn, statusTv));
        srvBtn.setOnClickListener(v -> startDirectServerLink(
                srvUrlInput.getText().toString().trim(),
                srvTokInput.getText().toString().trim(),
                srvPinInput.getText().toString().trim(),
                srvBtn, statusTv));

        int maxW = Math.min(getResources().getDisplayMetrics().widthPixels - StudioTheme.dp(this, 32), StudioTheme.dp(this, 520));
        outer.addView(card, new LinearLayout.LayoutParams(maxW, -2));
        scroll.addView(outer);
        root.addView(scroll, new FrameLayout.LayoutParams(-1, -1));
        setContentView(root);
        StudioTheme.animateEntrance(card, 0);
    }

    private void startLanPairing(final String host, final TextView btn, final TextView infoTv) {
        final int gen = ++generation;
        btn.setEnabled(false);
        infoTv.setText("正在通过 TLS 连接电脑…");
        jobs.execute(() -> {
            try {
                Link candidate = new Link(host, "", "");
                String code = candidate.begin(Build.MANUFACTURER + " " + Build.MODEL);
                main.post(() -> {
                    if (gen == generation) {
                        infoTv.setText("核对码  " + code.substring(0, 4) + " " + code.substring(4)
                                + "\n请在电脑端确认相同的 8 位核对码。");
                    }
                });
                long until = SystemClock.elapsedRealtime() + 120000L;
                while (SystemClock.elapsedRealtime() < until && gen == generation) {
                    Thread.sleep(1000);
                    if (candidate.approved()) {
                        candidate.request("/paired", null, true);
                        String enc = crypt(candidate.token, true);
                        String srvUrl = prefs.getString("server_url", "");
                        String srvPin = prefs.getString("server_pin", "");
                        String srvTok = decryptOrEmpty(prefs.getString("server_token", ""));
                        if (!srvUrl.isEmpty()) candidate.configureRelay(srvUrl, srvPin, srvTok);
                        main.post(() -> {
                            if (gen != generation) return;
                            prefs.edit()
                                    .putString("address", candidate.host)
                                    .putString("pin", candidate.pin)
                                    .putString("token", enc)
                                    .apply();
                            link = candidate;
                            openNativeWorkspace();
                        });
                        return;
                    }
                }
                throw new IOException("配对已超时，请重新发起连接。");
            } catch (Exception e) {
                main.post(() -> {
                    if (gen == generation) {
                        infoTv.setText(reason(e));
                        btn.setEnabled(true);
                    }
                });
            }
        });
    }

    private void startDirectServerLink(final String srvUrl, final String typedTok, final String srvPin,
                                       final TextView btn, final TextView infoTv) {
        final int gen = ++generation;
        final String existingTok = decryptOrEmpty(prefs.getString("server_token", ""));
        final String pcTok = decryptOrEmpty(prefs.getString("token", ""));
        final String useTok = !typedTok.isEmpty() ? typedTok : (!existingTok.isEmpty() ? existingTok : pcTok);
        btn.setEnabled(false);
        infoTv.setText("正在验证云端接力服务器…");
        jobs.execute(() -> {
            try {
                String pcAddr = prefs.getString("address", "");
                String pcPin = prefs.getString("pin", "");
                Link candidate = new Link(pcAddr, pcPin, pcTok, srvUrl, srvPin, useTok);
                candidate.verifyServer();
                String encSrvTok = useTok.isEmpty() ? "" : crypt(useTok, true);
                main.post(() -> {
                    if (gen != generation) return;
                    prefs.edit()
                            .putString("server_url", candidate.activeServerUrl())
                            .putString("server_pin", srvPin.toLowerCase(Locale.ROOT))
                            .putString("server_token", encSrvTok)
                            .apply();
                    link = candidate;
                    openNativeWorkspace();
                });
            } catch (Exception e) {
                main.post(() -> {
                    if (gen == generation) {
                        infoTv.setText(reason(e));
                        btn.setEnabled(true);
                    }
                });
            }
        });
    }

    // =========================================================================
    // 2. 纯原生深空星穹协作主工作台构建
    // =========================================================================
    private void openNativeWorkspace() {
        ++generation;
        inChatScreen = true;
        int screenDp = Math.round(getResources().getDisplayMetrics().widthPixels
                / getResources().getDisplayMetrics().density);
        isWideTablet = screenDp >= 720;

        FrameLayout root = new FrameLayout(this);
        root.setBackground(StudioTheme.gradientRect(this, StudioTheme.STAGE_TOP, StudioTheme.STAGE_BOTTOM,
                android.graphics.drawable.GradientDrawable.Orientation.TOP_BOTTOM, 0, 0f, 0f));
        starfieldView = new StarfieldView(this);
        root.addView(starfieldView, new FrameLayout.LayoutParams(-1, -1));

        LinearLayout mainColumns = new LinearLayout(this);
        mainColumns.setOrientation(LinearLayout.HORIZONTAL);

        // 列 0：最左深渊星轨导航栏
        mainColumns.addView(buildNavRail(), new LinearLayout.LayoutParams(StudioTheme.dp(this, 62), -1));

        // 宽屏平板固定左栏；窄屏放入可滑出抽屉层
        sidebarContainer = buildContactsSidebar();
        if (isWideTablet) {
            mainColumns.addView(sidebarContainer, new LinearLayout.LayoutParams(StudioTheme.dp(this, 276), -1));
        }

        // 主对话舞台
        mainColumns.addView(buildConversationStage(), new LinearLayout.LayoutParams(0, -1, 1f));
        root.addView(mainColumns, new FrameLayout.LayoutParams(-1, -1));

        // 窄屏左栏遮罩与抽屉
        if (!isWideTablet) {
            sidebarScrim = new View(this);
            sidebarScrim.setBackgroundColor(0x98040713);
            sidebarScrim.setVisibility(View.GONE);
            sidebarScrim.setOnClickListener(v -> toggleMobileSidebar(false));
            root.addView(sidebarScrim, new FrameLayout.LayoutParams(-1, -1));

            FrameLayout.LayoutParams slp = new FrameLayout.LayoutParams(StudioTheme.dp(this, 290), -1, Gravity.START);
            slp.leftMargin = StudioTheme.dp(this, 62);
            sidebarContainer.setVisibility(View.GONE);
            root.addView(sidebarContainer, slp);
        }

        // 右侧「会话详情 / 交付成稿 / 任务看板」滑出抽屉
        View rightScrim = new View(this);
        rightScrim.setBackgroundColor(0x96040713);
        rightScrim.setVisibility(View.GONE);
        sideDrawer = new WorkspaceSideDrawer(this, this, rightScrim);
        rightScrim.setOnClickListener(v -> sideDrawer.close());
        root.addView(rightScrim, new FrameLayout.LayoutParams(-1, -1));

        FrameLayout.LayoutParams rlp = new FrameLayout.LayoutParams(
                Math.min(getResources().getDisplayMetrics().widthPixels - StudioTheme.dp(this, 56), StudioTheme.dp(this, 390)),
                -1, Gravity.END);
        root.addView(sideDrawer.view(), rlp);

        // 底部短线 HUD 悬浮抽屉（本轮用量 + 模型与思考切换）
        hudSheet = new WorkbenchDialogs.HudSheet(this, this);
        root.addView(hudSheet.view(), new FrameLayout.LayoutParams(-1, -1));

        voiceDialog = new VoiceCallDialog(this, root, link, jobs, main, this::reason, this::updateLiveVoiceBanner);

        setContentView(root);
        loadInitialWorkspace();
        main.postDelayed(livePoller, 1600);
    }

    private LinearLayout buildNavRail() {
        LinearLayout rail = new LinearLayout(this);
        rail.setOrientation(LinearLayout.VERTICAL);
        rail.setGravity(Gravity.CENTER_HORIZONTAL);
        rail.setBackgroundColor(StudioTheme.NAV_RAIL);
        int p = StudioTheme.dp(this, 8);
        rail.setPadding(p, StudioTheme.dp(this, 14), p, StudioTheme.dp(this, 14));

        NavIconView brand = new NavIconView(this, NavIconView.KIND_BRAND);
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(StudioTheme.dp(this, 42), StudioTheme.dp(this, 42));
        blp.bottomMargin = StudioTheme.dp(this, 18);
        brand.setOnClickListener(v -> { if (!isWideTablet) toggleMobileSidebar(sidebarContainer.getVisibility() != View.VISIBLE); });
        rail.addView(brand, blp);

        LinearLayout.LayoutParams ilp = new LinearLayout.LayoutParams(StudioTheme.dp(this, 44), StudioTheme.dp(this, 44));
        ilp.bottomMargin = StudioTheme.dp(this, 10);

        navChatIcon = new NavIconView(this, NavIconView.KIND_CHAT);
        navChatIcon.setActive(true);
        navChatIcon.setOnClickListener(v -> {
            sideDrawer.close();
            if (!isWideTablet) toggleMobileSidebar(sidebarContainer.getVisibility() != View.VISIBLE);
        });
        rail.addView(navChatIcon, ilp);

        navTasksIcon = new NavIconView(this, NavIconView.KIND_TASKS);
        navTasksIcon.setOnClickListener(v -> sideDrawer.toggleInbox(true));
        rail.addView(navTasksIcon, ilp);

        NavIconView navVoice = new NavIconView(this, NavIconView.KIND_VOICE);
        navVoice.setOnClickListener(v -> openVoiceDialog());
        rail.addView(navVoice, ilp);

        TextView navMemory = StudioTheme.pillButton(this, "🧠",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_PRIMARY, 13f);
        navMemory.setGravity(Gravity.CENTER);
        navMemory.setTextSize(TypedValue.COMPLEX_UNIT_SP, 17f);
        navMemory.setPadding(0, 0, 0, 0);
        navMemory.setOnClickListener(v -> WorkbenchDialogs.showMemoryDialog(this, this));
        rail.addView(navMemory, ilp);

        View spacer = new View(this);
        rail.addView(spacer, new LinearLayout.LayoutParams(1, 0, 1f));

        NavIconView navLink = new NavIconView(this, NavIconView.KIND_LINK);
        navLink.setOnClickListener(v -> openConnectScreen());
        rail.addView(navLink, new LinearLayout.LayoutParams(StudioTheme.dp(this, 44), StudioTheme.dp(this, 44)));
        return rail;
    }

    private LinearLayout buildContactsSidebar() {
        LinearLayout side = new LinearLayout(this);
        side.setOrientation(LinearLayout.VERTICAL);
        side.setBackgroundColor(StudioTheme.SIDEBAR_BG);

        // 顶栏标题 + 新建群组
        LinearLayout topRow = new LinearLayout(this);
        topRow.setGravity(Gravity.CENTER_VERTICAL);
        topRow.setPadding(StudioTheme.dp(this, 16), StudioTheme.dp(this, 14), StudioTheme.dp(this, 14), StudioTheme.dp(this, 8));

        TextView headTv = new TextView(this);
        headTv.setText("星穹会话");
        headTv.setTextColor(StudioTheme.TEXT_PRIMARY);
        headTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 18f);
        headTv.setTypeface(Typeface.DEFAULT_BOLD);
        topRow.addView(headTv, new LinearLayout.LayoutParams(0, -2, 1f));

        TextView newGroupBtn = StudioTheme.pillButton(this, "＋ 建群",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 14f);
        newGroupBtn.setOnClickListener(v -> WorkbenchDialogs.showGroupDialog(this, this, null));
        topRow.addView(newGroupBtn);
        side.addView(topRow);

        // 搜索框 + 私聊/群聊切换
        LinearLayout filterBox = new LinearLayout(this);
        filterBox.setOrientation(LinearLayout.VERTICAL);
        filterBox.setPadding(StudioTheme.dp(this, 14), 0, StudioTheme.dp(this, 14), StudioTheme.dp(this, 8));
        searchInput = StudioTheme.styledInput(this, "🔍 搜伙伴或历史聊天记录…");
        searchInput.addTextChangedListener(new SimpleWatcher(() -> {
            String rawQ = searchInput.getText().toString().trim();
            main.removeCallbacks(searchDebounceTask);
            if (rawQ.isEmpty()) {
                searchHistoryHits.clear();
                searchLastQuery = "";
                renderContactsList();
            } else {
                renderContactsList();
                main.postDelayed(searchDebounceTask, 280L);
            }
        }));
        filterBox.addView(searchInput);

        LinearLayout tabRow = new LinearLayout(this);
        tabRow.setPadding(0, StudioTheme.dp(this, 8), 0, 0);
        tabPrivateBtn = StudioTheme.nebulaButton(this, "私聊", 14f);
        tabPrivateBtn.setPadding(StudioTheme.dp(this, 16), StudioTheme.dp(this, 6), StudioTheme.dp(this, 16), StudioTheme.dp(this, 6));
        tabPrivateBtn.setOnClickListener(v -> { directoryTab = "private"; updateDirectoryTabStyle(); renderContactsList(); });

        tabGroupsBtn = StudioTheme.pillButton(this, "群聊",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 14f);
        LinearLayout.LayoutParams glp = new LinearLayout.LayoutParams(-2, -2);
        glp.leftMargin = StudioTheme.dp(this, 8);
        tabGroupsBtn.setOnClickListener(v -> { directoryTab = "groups"; updateDirectoryTabStyle(); renderContactsList(); });

        tabRow.addView(tabPrivateBtn);
        tabRow.addView(tabGroupsBtn, glp);
        filterBox.addView(tabRow);
        side.addView(filterBox);

        // 联系人滚动区
        ScrollView cScroll = new ScrollView(this);
        contactsList = new LinearLayout(this);
        contactsList.setOrientation(LinearLayout.VERTICAL);
        int cp = StudioTheme.dp(this, 10);
        contactsList.setPadding(cp, 0, cp, cp);
        cScroll.addView(contactsList);
        side.addView(cScroll, new LinearLayout.LayoutParams(-1, 0, 1f));

        // 最近会话
        side.addView(StudioTheme.divider(this, StudioTheme.SIDEBAR_DIVIDER, false));
        LinearLayout recentWrap = new LinearLayout(this);
        recentWrap.setOrientation(LinearLayout.VERTICAL);
        recentWrap.setPadding(StudioTheme.dp(this, 12), StudioTheme.dp(this, 8), StudioTheme.dp(this, 12), StudioTheme.dp(this, 6));
        TextView recLabel = new TextView(this);
        recLabel.setText("最近会话");
        recLabel.setTextColor(StudioTheme.TEXT_MUTED);
        recLabel.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11f);
        recentWrap.addView(recLabel);
        recentList = new LinearLayout(this);
        recentList.setOrientation(LinearLayout.VERTICAL);
        recentWrap.addView(recentList);
        side.addView(recentWrap);

        // 底栏：在线状态 + 接力模型配置 + 连接设置
        side.addView(StudioTheme.divider(this, StudioTheme.SIDEBAR_DIVIDER, false));
        LinearLayout foot = new LinearLayout(this);
        foot.setOrientation(LinearLayout.VERTICAL);
        foot.setPadding(StudioTheme.dp(this, 14), StudioTheme.dp(this, 9), StudioTheme.dp(this, 14), StudioTheme.dp(this, 10));

        LinearLayout statusLine = new LinearLayout(this);
        statusLine.setGravity(Gravity.CENTER_VERTICAL);
        footerDot = StudioTheme.statusDot(this, StudioTheme.DOT_ONLINE, 8f);
        statusLine.addView(footerDot);
        footerStatusTv = new TextView(this);
        footerStatusTv.setText("正在同步连接状态…");
        footerStatusTv.setTextColor(StudioTheme.TEXT_SECONDARY);
        footerStatusTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
        footerStatusTv.setPadding(StudioTheme.dp(this, 7), 0, 0, 0);
        statusLine.addView(footerStatusTv);
        foot.addView(statusLine);

        LinearLayout footBtns = new LinearLayout(this);
        footBtns.setPadding(0, StudioTheme.dp(this, 6), 0, 0);
        serverModelBtn = StudioTheme.pillButton(this, "接力模型",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 12f);
        serverModelBtn.setVisibility(View.GONE);
        serverModelBtn.setOnClickListener(v -> WorkbenchDialogs.showServerModelDialog(this, this));
        footBtns.addView(serverModelBtn);

        TextView linkCfgBtn = StudioTheme.pillButton(this, "连接设置",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 12f);
        LinearLayout.LayoutParams llp = new LinearLayout.LayoutParams(-2, -2);
        llp.leftMargin = StudioTheme.dp(this, 8);
        linkCfgBtn.setOnClickListener(v -> openConnectScreen());
        footBtns.addView(linkCfgBtn, llp);
        foot.addView(footBtns);

        side.addView(foot);
        return side;
    }

    private LinearLayout buildConversationStage() {
        LinearLayout stage = new LinearLayout(this);
        stage.setOrientation(LinearLayout.VERTICAL);

        // 1. 顶部会话栏
        LinearLayout header = new LinearLayout(this);
        header.setOrientation(LinearLayout.VERTICAL);
        header.setPadding(StudioTheme.dp(this, 18), StudioTheme.dp(this, 12), StudioTheme.dp(this, 18), StudioTheme.dp(this, 10));

        LinearLayout topIdentity = new LinearLayout(this);
        topIdentity.setGravity(Gravity.CENTER_VERTICAL);

        if (!isWideTablet) {
            NavIconView menuBtn = new NavIconView(this, NavIconView.KIND_DRAWER);
            LinearLayout.LayoutParams mlp = new LinearLayout.LayoutParams(StudioTheme.dp(this, 36), StudioTheme.dp(this, 36));
            mlp.rightMargin = StudioTheme.dp(this, 8);
            menuBtn.setOnClickListener(v -> toggleMobileSidebar(true));
            topIdentity.addView(menuBtn, mlp);
        }

        headerAvatar = new AvatarView(this);
        headerAvatar.setArtKey("lead");
        LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(StudioTheme.dp(this, 40), StudioTheme.dp(this, 40));
        alp.rightMargin = StudioTheme.dp(this, 12);
        topIdentity.addView(headerAvatar, alp);

        LinearLayout titleCol = new LinearLayout(this);
        titleCol.setOrientation(LinearLayout.VERTICAL);
        headerTitleTv = new TextView(this);
        headerTitleTv.setText("总管");
        headerTitleTv.setTextColor(StudioTheme.TEXT_PRIMARY);
        headerTitleTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 17f);
        headerTitleTv.setTypeface(Typeface.DEFAULT_BOLD);
        titleCol.addView(headerTitleTv);

        headerSubtitleTv = new TextView(this);
        headerSubtitleTv.setText("星穹协作中枢");
        headerSubtitleTv.setTextColor(StudioTheme.TEXT_SECONDARY);
        headerSubtitleTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
        headerSubtitleTv.setSingleLine(true);
        headerSubtitleTv.setEllipsize(TextUtils.TruncateAt.END);
        titleCol.addView(headerSubtitleTv);
        topIdentity.addView(titleCol, new LinearLayout.LayoutParams(0, -2, 1f));

        TextView voiceQuickBtn = StudioTheme.pillButton(this, "📞 打电话",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 15f);
        voiceQuickBtn.setOnClickListener(v -> openVoiceDialog());
        topIdentity.addView(voiceQuickBtn);

        TextView guideQuickBtn = StudioTheme.pillButton(this, "🧭 玩法",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.CELESTIAL, 15f);
        LinearLayout.LayoutParams glpTop = new LinearLayout.LayoutParams(-2, -2);
        glpTop.leftMargin = StudioTheme.dp(this, 6);
        guideQuickBtn.setOnClickListener(v -> showQuickGuideDialog());
        topIdentity.addView(guideQuickBtn, glpTop);

        TextView detailBtn = StudioTheme.pillButton(this, "📖 作品",
                StudioTheme.CARD_SLATE, StudioTheme.BORDER, StudioTheme.TEXT_PRIMARY, 15f);
        LinearLayout.LayoutParams dlp = new LinearLayout.LayoutParams(-2, -2);
        dlp.leftMargin = StudioTheme.dp(this, 6);
        detailBtn.setOnClickListener(v -> sideDrawer.toggleDetails(false, true));
        topIdentity.addView(detailBtn, dlp);
        header.addView(topIdentity);

        // 会话切换工具行
        LinearLayout sessRow = new LinearLayout(this);
        sessRow.setGravity(Gravity.CENTER_VERTICAL);
        sessRow.setPadding(0, StudioTheme.dp(this, 8), 0, 0);

        TextView newSessBtn = StudioTheme.pillButton(this, "＋ 新话题",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 13f);
        newSessBtn.setOnClickListener(v -> performSessionAction("new"));
        sessRow.addView(newSessBtn);

        sessionPickerBtn = StudioTheme.pillButton(this, "话题列表 ▾",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_PRIMARY, 13f);
        LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(-2, -2);
        slp.leftMargin = StudioTheme.dp(this, 8);
        sessionPickerBtn.setOnClickListener(v -> showSessionPickerPopup());
        sessRow.addView(sessionPickerBtn, slp);

        teamBuildBtn = StudioTheme.pillButton(this, "👥 组小队",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 13f);
        teamBuildBtn.setOnClickListener(v -> {
            promptInput.setText("请按我的目标挑合适的成员建一个群：");
            promptInput.setSelection(promptInput.getText().length());
            promptInput.requestFocus();
        });
        sessRow.addView(teamBuildBtn, slp);

        sessRow.addView(new View(this), new LinearLayout.LayoutParams(0, 1, 1f));

        TextView delSessBtn = StudioTheme.pillButton(this, "🗑️ 删话题",
                StudioTheme.ERROR_BG, StudioTheme.ERROR_BORDER, StudioTheme.ERROR_TEXT, 13f);
        LinearLayout.LayoutParams dslp = new LinearLayout.LayoutParams(-2, -2);
        dslp.rightMargin = StudioTheme.dp(this, 6);
        delSessBtn.setOnClickListener(v -> confirmAndDeleteSession(currentSession, null));
        sessRow.addView(delSessBtn, dslp);

        TextView resetBtn = StudioTheme.pillButton(this, "🧹 忘上文",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_MUTED, 13f);
        resetBtn.setOnClickListener(v -> performSessionAction("reset"));
        sessRow.addView(resetBtn);

        header.addView(sessRow);

        // 非阻塞后台实时语音悬浮状态条（通话时可自由切换聊天、看结果或派活）
        liveVoiceBar = new LinearLayout(this);
        liveVoiceBar.setOrientation(LinearLayout.HORIZONTAL);
        liveVoiceBar.setGravity(Gravity.CENTER_VERTICAL);
        liveVoiceBar.setBackground(StudioTheme.roundRect(this, StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, 12f, 1f));
        int vbp = StudioTheme.dp(this, 10);
        liveVoiceBar.setPadding(vbp, StudioTheme.dp(this, 7), vbp, StudioTheme.dp(this, 7));
        liveVoiceBar.setVisibility(View.GONE);
        LinearLayout.LayoutParams vblp = new LinearLayout.LayoutParams(-1, -2);
        vblp.topMargin = StudioTheme.dp(this, 8);

        TextView vTag = StudioTheme.makeBadge(this, "🎙 通话中",
                StudioTheme.NEBULA_SOFT, StudioTheme.NEBULA_BORDER, StudioTheme.CELESTIAL);
        liveVoiceBar.addView(vTag);

        liveVoiceTextTv = new TextView(this);
        liveVoiceTextTv.setText("后台实时通话中 · 可自由切换会话或派活");
        liveVoiceTextTv.setTextColor(StudioTheme.TEXT_PRIMARY);
        liveVoiceTextTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
        liveVoiceTextTv.setSingleLine(true);
        liveVoiceTextTv.setEllipsize(TextUtils.TruncateAt.END);
        liveVoiceTextTv.setPadding(StudioTheme.dp(this, 8), 0, StudioTheme.dp(this, 8), 0);
        liveVoiceBar.addView(liveVoiceTextTv, new LinearLayout.LayoutParams(0, -2, 1f));

        TextView expandVoiceBtn = StudioTheme.pillButton(this, "展开",
                StudioTheme.PANEL_SECONDARY, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 12f);
        expandVoiceBtn.setOnClickListener(v -> {
            if (voiceDialog != null) voiceDialog.show();
        });
        liveVoiceBar.addView(expandVoiceBtn);

        TextView endVoiceBtn = StudioTheme.pillButton(this, "挂断",
                StudioTheme.ERROR_BG, StudioTheme.ERROR_BORDER, StudioTheme.ERROR_TEXT, 12f);
        LinearLayout.LayoutParams evlp = new LinearLayout.LayoutParams(-2, -2);
        evlp.leftMargin = StudioTheme.dp(this, 6);
        endVoiceBtn.setOnClickListener(v -> {
            if (voiceDialog != null) voiceDialog.hangUpFromBanner();
        });
        liveVoiceBar.addView(endVoiceBtn, evlp);
        header.addView(liveVoiceBar, vblp);

        stage.addView(header);
        stage.addView(StudioTheme.divider(this, StudioTheme.SIDEBAR_DIVIDER, false));

        // 2. 消息滚动流
        messagesScroll = new ScrollView(this);
        messagesScroll.setFillViewport(true);
        messagesList = new LinearLayout(this);
        messagesList.setOrientation(LinearLayout.VERTICAL);
        int mp = StudioTheme.dp(this, 18);
        messagesList.setPadding(mp, StudioTheme.dp(this, 14), mp, StudioTheme.dp(this, 14));
        messagesScroll.addView(messagesList);
        stage.addView(messagesScroll, new LinearLayout.LayoutParams(-1, 0, 1f));

        // 3. 底部输入舱 + 零抖动短线触控条
        LinearLayout composeWrap = new LinearLayout(this);
        composeWrap.setOrientation(LinearLayout.VERTICAL);
        composeWrap.setPadding(StudioTheme.dp(this, 18), StudioTheme.dp(this, 4), StudioTheme.dp(this, 18), StudioTheme.dp(this, 10));

        noticeBanner = new TextView(this);
        noticeBanner.setVisibility(View.GONE);
        noticeBanner.setTextColor(StudioTheme.ERROR_TEXT);
        noticeBanner.setBackground(StudioTheme.roundRect(this, StudioTheme.ERROR_BG, StudioTheme.ERROR_BORDER, 12f, 1f));
        int np = StudioTheme.dp(this, 10);
        noticeBanner.setPadding(np, StudioTheme.dp(this, 6), np, StudioTheme.dp(this, 6));
        composeWrap.addView(noticeBanner);

        // Bot 请求人工接管提示横幅（当云端 Bot 碰到扫码/登录/验证码暂停时自动弹出）
        takeoverAlertBanner = new LinearLayout(this);
        takeoverAlertBanner.setOrientation(LinearLayout.HORIZONTAL);
        takeoverAlertBanner.setGravity(Gravity.CENTER_VERTICAL);
        takeoverAlertBanner.setBackground(StudioTheme.roundRect(this, StudioTheme.WAITING_BG, StudioTheme.WAITING_BORDER, 12f, 1f));
        takeoverAlertBanner.setPadding(np, StudioTheme.dp(this, 7), np, StudioTheme.dp(this, 7));
        takeoverAlertBanner.setVisibility(View.GONE);
        takeoverAlertText = new TextView(this);
        takeoverAlertText.setTextColor(StudioTheme.WAITING_TEXT);
        takeoverAlertText.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
        takeoverAlertBanner.addView(takeoverAlertText, new LinearLayout.LayoutParams(0, -2, 1f));
        TextView takeNowBtn = StudioTheme.pillButton(this, "✋ 立即接管", 0xFF3E2C0B, StudioTheme.WAITING_BORDER, StudioTheme.WAITING_TEXT, 10f);
        takeNowBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        takeNowBtn.setOnClickListener(v -> CloudWorkstationDialogs.openLiveCloudDesktop(this, link, jobs, main, true, null));
        takeoverAlertBanner.addView(takeNowBtn);
        LinearLayout.LayoutParams tblp = new LinearLayout.LayoutParams(-1, -2);
        tblp.bottomMargin = StudioTheme.dp(this, 6);
        composeWrap.addView(takeoverAlertBanner, tblp);

        // 云电脑与 Grok Bot 快捷操作栏（实时云电脑触控接管 / 7×24 定时巡检 / 云浏览器 / 截屏）
        inChatMagicBar = new HorizontalScrollView(this);
        inChatMagicBar.setHorizontalScrollBarEnabled(false);
        inChatMagicBar.setVisibility(View.VISIBLE);
        LinearLayout magicRow = new LinearLayout(this);
        magicRow.setPadding(0, 0, 0, StudioTheme.dp(this, 6));

        TextView liveDesktopBtn = StudioTheme.pillButton(this, "🖥 实时云电脑",
                StudioTheme.NEBULA_SOFT, StudioTheme.NEBULA_BORDER, StudioTheme.BUBBLE_TEXT, 14f);
        liveDesktopBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
        LinearLayout.LayoutParams qslp = new LinearLayout.LayoutParams(-2, -2);
        qslp.rightMargin = StudioTheme.dp(this, 6);
        liveDesktopBtn.setOnClickListener(v -> CloudWorkstationDialogs.openLiveCloudDesktop(this, link, jobs, main, false, null));
        magicRow.addView(liveDesktopBtn, qslp);

        TextView routinesBtn = StudioTheme.pillButton(this, "⏰ 定时巡检",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 14f);
        routinesBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
        routinesBtn.setOnClickListener(v -> CloudWorkstationDialogs.openRoutinesDialog(this, link, jobs, main));
        magicRow.addView(routinesBtn, qslp);

        TextView quickBrowserBtn = StudioTheme.pillButton(this, "🌐 云浏览器",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 14f);
        quickBrowserBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
        quickBrowserBtn.setOnClickListener(v -> showCloudBrowserPromptDialog());
        magicRow.addView(quickBrowserBtn, qslp);

        TextView quickScreenBtn = StudioTheme.pillButton(this, "📸 截屏发对话",
                0xB4131B38, 0x38DCEBFF, StudioTheme.TEXT_SECONDARY, 14f);
        quickScreenBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        quickScreenBtn.setOnClickListener(v -> {
            promptInput.setText("/screen");
            submitCurrentMessage();
        });
        magicRow.addView(quickScreenBtn, qslp);

        String[][] magicItems = new String[][]{
                {"继续深入", "请接着刚才的结论继续深入拆解关键细节。"},
                {"精简总结", "请把上面的内容压缩成 3 条要点。"}
        };
        for (final String[] mi : magicItems) {
            TextView mChip = StudioTheme.pillButton(this, mi[0],
                    0xB4131B38, 0x38DCEBFF, StudioTheme.TEXT_SECONDARY, 14f);
            mChip.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
            LinearLayout.LayoutParams mlp = new LinearLayout.LayoutParams(-2, -2);
            mlp.rightMargin = StudioTheme.dp(this, 6);
            mChip.setOnClickListener(v -> {
                promptInput.setText(mi[1]);
                promptInput.setSelection(promptInput.getText().length());
                promptInput.requestFocus();
            });
            magicRow.addView(mChip, mlp);
        }
        inChatMagicBar.addView(magicRow);
        composeWrap.addView(inChatMagicBar);

        LinearLayout compCard = new LinearLayout(this);
        compCard.setOrientation(LinearLayout.VERTICAL);
        compCard.setBackground(StudioTheme.roundRect(this, 0xD2131B3A, 0x48DCEBFF, 20f, 1.1f));
        int cp = StudioTheme.dp(this, 12);
        compCard.setPadding(cp, StudioTheme.dp(this, 10), cp, StudioTheme.dp(this, 10));

        mentionsScroll = new HorizontalScrollView(this);
        mentionsScroll.setHorizontalScrollBarEnabled(false);
        mentionsScroll.setVisibility(View.GONE);
        mentionsRow = new LinearLayout(this);
        mentionsRow.setPadding(0, 0, 0, StudioTheme.dp(this, 6));
        mentionsScroll.addView(mentionsRow);
        compCard.addView(mentionsScroll);

        attachmentsScroll = new HorizontalScrollView(this);
        attachmentsScroll.setHorizontalScrollBarEnabled(false);
        attachmentsScroll.setVisibility(View.GONE);
        attachmentsRow = new LinearLayout(this);
        attachmentsRow.setGravity(Gravity.CENTER_VERTICAL);
        attachmentsRow.setPadding(0, 0, 0, StudioTheme.dp(this, 8));
        attachmentsScroll.addView(attachmentsRow);
        compCard.addView(attachmentsScroll);

        promptInput = new EditText(this);
        promptInput.setBackground(null);
        promptInput.setTextColor(StudioTheme.TEXT_PRIMARY);
        promptInput.setHintTextColor(StudioTheme.TEXT_MUTED);
        promptInput.setHint("问小伴任何事，点左下角 📎 可发图或文档…");
        promptInput.setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f);
        promptInput.setMinLines(1);
        promptInput.setMaxLines(5);
        promptInput.addTextChangedListener(new SimpleWatcher(() -> {
            rememberDraft();
            updateSendState();
        }));
        compCard.addView(promptInput);

        LinearLayout toolRow = new LinearLayout(this);
        toolRow.setGravity(Gravity.CENTER_VERTICAL);
        toolRow.setPadding(0, StudioTheme.dp(this, 8), 0, 0);

        attachBtn = StudioTheme.pillButton(this, "📎",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_PRIMARY, 14f);
        attachBtn.setOnClickListener(v -> showAttachmentPickerDialog());
        LinearLayout.LayoutParams attachLp = new LinearLayout.LayoutParams(-2, -2);
        attachLp.rightMargin = StudioTheme.dp(this, 6);
        toolRow.addView(attachBtn, attachLp);

        webSearchBtn = StudioTheme.pillButton(this, "🌐 联网",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 14f);
        webSearchBtn.setOnClickListener(v -> {
            if (localOnly) {
                showNotice("离线模式下暂不联网，关闭「仅本地」即可开启联网搜索。");
                return;
            }
            webSearchEnabled = !webSearchEnabled;
            updateWebSearchBtnStyle();
        });
        toolRow.addView(webSearchBtn, attachLp);

        computerUseBtn = StudioTheme.pillButton(this, "🖥️ 操控",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 14f);
        computerUseBtn.setOnClickListener(v -> {
            computerUseEnabled = !computerUseEnabled;
            updateComputerUseBtnStyle();
            showNotice(computerUseEnabled ? "🖥️ 已开启电脑操控：连电脑时可遥控桌面与内置工具链（默认先经你批准）。" : "");
        });
        toolRow.addView(computerUseBtn, attachLp);

        modeBtn = StudioTheme.pillButton(this, "自动分工 ▾",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_PRIMARY, 14f);
        modeBtn.setOnClickListener(v -> showModeSelectorDialog());
        toolRow.addView(modeBtn);

        dispatchTargetBtn = StudioTheme.pillButton(this, "派给 撰稿员 ▾",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 14f);
        dispatchTargetBtn.setVisibility(View.GONE);
        LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(-2, -2);
        tlp.leftMargin = StudioTheme.dp(this, 6);
        dispatchTargetBtn.setOnClickListener(v -> showDispatchRecipientDialog());
        toolRow.addView(dispatchTargetBtn, tlp);

        accessBtn = StudioTheme.pillButton(this, "聊天设置 ▾",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 14f);
        accessBtn.setOnClickListener(v -> WorkbenchDialogs.showAccessDialog(
                this, this, localOnly, allowCloudTools, allowEdits, scopeFootTv.getText().toString()));
        toolRow.addView(accessBtn, tlp);

        toolRow.addView(new View(this), new LinearLayout.LayoutParams(0, 1, 1f));

        sendBtn = StudioTheme.nebulaButton(this, "发送 ↑", 16f);
        sendBtn.setPadding(StudioTheme.dp(this, 18), StudioTheme.dp(this, 7), StudioTheme.dp(this, 18), StudioTheme.dp(this, 7));
        sendBtn.setEnabled(false);
        sendBtn.setAlpha(0.45f);
        sendBtn.setOnClickListener(v -> submitCurrentMessage());
        toolRow.addView(sendBtn);
        compCard.addView(toolRow);
        composeWrap.addView(compCard);

        // 标志性短线触控条（点击弹出用量与模型切换 HUD）
        FrameLayout meterTouchZone = new FrameLayout(this);
        meterTouchZone.setPadding(0, StudioTheme.dp(this, 8), 0, StudioTheme.dp(this, 6));
        View meterPill = new View(this);
        meterPill.setBackground(StudioTheme.roundRect(this, StudioTheme.BORDER_GLOW, 0, 3f, 0f));
        FrameLayout.LayoutParams plp = new FrameLayout.LayoutParams(StudioTheme.dp(this, 72), StudioTheme.dp(this, 5), Gravity.CENTER);
        meterTouchZone.addView(meterPill, plp);
        StudioTheme.attachTouchSpring(meterTouchZone);
        meterTouchZone.setOnClickListener(v -> hudSheet.toggle());
        composeWrap.addView(meterTouchZone);

        scopeFootTv = new TextView(this);
        scopeFootTv.setText("正在同步运行环境…");
        scopeFootTv.setTextColor(StudioTheme.TEXT_MUTED);
        scopeFootTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        composeWrap.addView(scopeFootTv);

        stage.addView(composeWrap);
        return stage;
    }

    // =========================================================================
    // 3. 数据同步、房间加载与轮询
    // =========================================================================
    private void loadInitialWorkspace() {
        final int gen = generation;
        jobs.execute(() -> {
            try {
                JSONObject settings = link.request("/api/settings", null, true);
                JSONObject recent = link.request("/api/runs", null, true);
                main.post(() -> {
                    if (gen != generation) return;
                    applySettingsPayload(settings);
                    applyRecentPayload(recent);
                    openConversation("role:lead", "latest", true);
                });
            } catch (Exception e) {
                main.post(() -> {
                    if (gen == generation) showNotice(reason(e));
                });
            }
        });
    }

    private void updateLiveVoiceBanner(boolean active, String summaryText) {
        if (liveVoiceBar == null) return;
        liveVoiceBar.setVisibility(active ? View.VISIBLE : View.GONE);
        if (active && liveVoiceTextTv != null && summaryText != null && !summaryText.isEmpty()) {
            liveVoiceTextTv.setText(summaryText);
        }
    }

    private void applySettingsPayload(JSONObject settings) {
        roles.clear();
        roleMap.clear();
        JSONArray rArr = settings.optJSONArray("roles");
        if (rArr != null) {
            for (int i = 0; i < rArr.length(); i++) {
                JSONObject ro = rArr.optJSONObject(i);
                if (ro != null) {
                    Models.RoleItem item = Models.RoleItem.fromJson(ro);
                    roles.add(item);
                    roleMap.put(item.id, item);
                }
            }
        }
        Models.HostState hs = Models.HostState.fromJson(settings.optJSONObject("host_state"));
        if (hs != null) {
            hostState = hs;
            if (hs.relayFallback != null) saveRelayFallbackFromHost(hs.relayFallback);
        }
        updateHostFooterUi();
    }

    private void applyRecentPayload(JSONObject recent) {
        groups.clear();
        JSONArray gArr = recent.optJSONArray("groups");
        if (gArr != null) {
            for (int i = 0; i < gArr.length(); i++) {
                JSONObject go = gArr.optJSONObject(i);
                if (go != null) groups.add(Models.GroupItem.fromJson(go));
            }
        }

        recentRuns.clear();
        JSONArray recArr = recent.optJSONArray("runs");
        if (recArr != null) {
            for (int i = 0; i < recArr.length(); i++) {
                JSONObject ro = recArr.optJSONObject(i);
                if (ro != null) recentRuns.add(new Models.RunData(ro));
            }
        }

        activeRuns.clear();
        JSONArray actArr = recent.optJSONArray("active");
        boolean hasWarn = false;
        if (actArr != null) {
            for (int i = 0; i < actArr.length(); i++) {
                JSONObject ao = actArr.optJSONObject(i);
                if (ao != null) {
                    Models.RunData rd = new Models.RunData(ao);
                    activeRuns.add(rd);
                    if (rd.awaitingApproval || "waiting_pc".equals(rd.status)) hasWarn = true;
                }
            }
        }

        Models.HostState hs = Models.HostState.fromJson(recent.optJSONObject("host_state"));
        if (hs != null) {
            boolean flipped = hostState != null && (hostState.pcOnline != hs.pcOnline || hostState.standbyActive != hs.standbyActive);
            hostState = hs;
            if (hs.relayFallback != null) saveRelayFallbackFromHost(hs.relayFallback);
            if (flipped) refreshSettingsQuietly();
        }

        if (navTasksIcon != null) navTasksIcon.setBadge(activeRuns.size(), hasWarn);
        updateHostFooterUi();
        renderContactsList();
        renderRecentList();
        if (sideDrawer != null) sideDrawer.refreshIfVisible();
    }

    private void refreshSettingsQuietly() {
        final int gen = generation;
        jobs.execute(() -> {
            try {
                JSONObject settings = link.request("/api/settings", null, true);
                main.post(() -> {
                    if (gen != generation) return;
                    applySettingsPayload(settings);
                    updateHeaderAndComposerUi();
                });
            } catch (Exception ignored) {}
        });
    }

    private void updateHostFooterUi() {
        if (footerStatusTv == null) return;
        if (takeoverAlertBanner != null && takeoverAlertText != null) {
            if (hostState != null && hostState.takeoverRequested) {
                String r = hostState.takeoverReason == null || hostState.takeoverReason.isEmpty()
                        ? "需要你手动完成登录或验证"
                        : hostState.takeoverReason;
                takeoverAlertText.setText("✋ Bot 等待你接管云电脑：" + r);
                takeoverAlertBanner.setVisibility(View.VISIBLE);
            } else {
                takeoverAlertBanner.setVisibility(View.GONE);
            }
        }
        if (hostState != null && hostState.standbyActive) {
            footerDot.setBackground(StudioTheme.roundRect(this, StudioTheme.DOT_ICE, 0, 8f, 0f));
            footerStatusTv.setText("电脑离线 · " + hostState.serverProviderName + " 接力中");
            serverModelBtn.setVisibility(View.VISIBLE);
        } else if (hostState != null && "server".equals(hostState.connectedVia) && hostState.pcOnline) {
            footerDot.setBackground(StudioTheme.roundRect(this, StudioTheme.DOT_ONLINE, 0, 8f, 0f));
            footerStatusTv.setText("电脑在线 · 已恢复本机角色配置");
            serverModelBtn.setVisibility(View.VISIBLE);
        } else {
            footerDot.setBackground(StudioTheme.roundRect(this, StudioTheme.DOT_ONLINE, 0, 8f, 0f));
            footerStatusTv.setText("已连电脑 · 本机主力模型在线");
            serverModelBtn.setVisibility(View.GONE);
        }
    }

    private void openConversation(final String room, final String sessionTarget, final boolean animate) {
        rememberDraft();
        currentRoom = room;
        selectedMentions.clear();
        showNotice("");
        if (!isWideTablet) toggleMobileSidebar(false);

        // Keep activeMode strictly as lead's collaboration mode ("chat" | "dispatch" | "swarm"), never overwritten by "group"!
        if (!"chat".equals(activeMode) && !"dispatch".equals(activeMode) && !"swarm".equals(activeMode)) {
            activeMode = "chat";
        }

        restoreDraft();
        updateHeaderAndComposerUi();
        renderContactsList();

        final int gen = generation;
        jobs.execute(() -> {
            try {
                String path = "/api/runs?room=" + android.net.Uri.encode(room)
                        + "&session=" + android.net.Uri.encode(sessionTarget != null ? sessionTarget : "latest");
                JSONObject roomObj = link.request(path, null, true);
                String resolvedSession = roomObj.optString("session", "main");
                int resolvedEpoch = roomObj.optInt("epoch", 0);

                List<Models.SessionItem> sessItems = new ArrayList<>();
                JSONArray sArr = roomObj.optJSONArray("sessions");
                if (sArr != null) {
                    for (int i = 0; i < sArr.length(); i++) {
                        JSONObject so = sArr.optJSONObject(i);
                        if (so != null) sessItems.add(Models.SessionItem.fromJson(so));
                    }
                }

                JSONArray rArr = roomObj.optJSONArray("runs");
                final boolean moreAvail = rArr != null && rArr.length() >= 30;
                List<Models.RunData> detailed = new ArrayList<>();
                if (rArr != null) {
                    for (int i = rArr.length() - 1; i >= 0; i--) {
                        JSONObject brief = rArr.optJSONObject(i);
                        if (brief != null) {
                            String rid = brief.optString("id", "");
                            JSONObject full = link.request("/api/run?id=" + android.net.Uri.encode(rid), null, true);
                            detailed.add(new Models.RunData(full));
                        }
                    }
                }

                main.post(() -> {
                    if (gen != generation || !room.equals(currentRoom)) return;
                    resetMessageStreamCache(true);
                    currentSession = resolvedSession;
                    currentEpoch = resolvedEpoch;
                    hasMoreHistory = moreAvail;
                    currentSessions.clear();
                    currentSessions.addAll(sessItems);
                    conversationRuns.clear();
                    conversationRuns.addAll(detailed);
                    currentRun = conversationRuns.isEmpty() ? null : conversationRuns.get(conversationRuns.size() - 1);
                    restoreDraft();
                    updateHeaderAndComposerUi();
                    renderMessagesStream(animate);
                    if (hudSheet != null) hudSheet.refreshIfOpen();
                    if (sideDrawer != null) sideDrawer.refreshIfVisible();
                });
            } catch (Exception e) {
                main.post(() -> { if (gen == generation) showNotice(reason(e)); });
            }
        });
    }

    private void pollLiveState() {
        if (pollInFlight) return;
        pollInFlight = true;
        final int gen = generation;
        final String roomSnap = currentRoom;
        final List<String> pollRunIds = new ArrayList<>();
        for (Models.RunData r : conversationRuns) {
            if ("running".equals(r.status) || "waiting_pc".equals(r.status)) pollRunIds.add(r.id);
        }
        final boolean roomStreaming = !pollRunIds.isEmpty();

        jobs.execute(() -> {
            try {
                // 流式输出期间仅拉取活跃回合 /api/run，不频繁重建侧栏；完成后再统一刷新侧栏
                JSONObject recent = roomStreaming ? null : link.request("/api/runs", null, true);
                Map<String, Models.RunData> updatedMap = new HashMap<>();
                boolean justFinished = false;
                for (String rid : pollRunIds) {
                    JSONObject full = link.request("/api/run?id=" + android.net.Uri.encode(rid), null, true);
                    Models.RunData parsed = new Models.RunData(full);
                    updatedMap.put(rid, parsed);
                    if (!"running".equals(parsed.status) && !"waiting_pc".equals(parsed.status)) {
                        justFinished = true;
                    }
                }
                if (justFinished && recent == null) {
                    try { recent = link.request("/api/runs", null, true); } catch (Exception ignored) {}
                }
                final JSONObject finalRecent = recent;
                main.post(() -> {
                    pollInFlight = false;
                    if (gen != generation || !inChatScreen) return;
                    if (finalRecent != null) applyRecentPayload(finalRecent);
                    if (!roomSnap.equals(currentRoom) || updatedMap.isEmpty()) return;
                    for (int i = 0; i < conversationRuns.size(); i++) {
                        Models.RunData upd = updatedMap.get(conversationRuns.get(i).id);
                        if (upd != null) conversationRuns.set(i, upd);
                    }
                    currentRun = conversationRuns.isEmpty() ? null : conversationRuns.get(conversationRuns.size() - 1);
                    renderMessagesStream(false);
                    updateSendState();
                    if (hudSheet != null) hudSheet.refreshIfOpen();
                });
            } catch (Exception ignored) {
                main.post(() -> pollInFlight = false);
            }
        });
    }

    // =========================================================================
    // 4. 渲染联系人、消息流、派单进度卡、审批卡与等待电脑上线卡
    // =========================================================================
    private void updateDirectoryTabStyle() {
        boolean priv = "private".equals(directoryTab);
        tabPrivateBtn.setBackground(priv ? StudioTheme.nebulaDrawable(this, 14f)
                : StudioTheme.roundRect(this, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, 14f, 1f));
        tabPrivateBtn.setTextColor(priv ? StudioTheme.BUBBLE_TEXT : StudioTheme.TEXT_SECONDARY);

        tabGroupsBtn.setBackground(!priv ? StudioTheme.nebulaDrawable(this, 14f)
                : StudioTheme.roundRect(this, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, 14f, 1f));
        tabGroupsBtn.setTextColor(!priv ? StudioTheme.BUBBLE_TEXT : StudioTheme.TEXT_SECONDARY);
    }

    private void renderContactsList() {
        if (contactsList == null) return;
        String q = searchInput != null ? searchInput.getText().toString().trim().toLowerCase(Locale.ROOT) : "";
        contactsList.removeAllViews();

        if ("private".equals(directoryTab)) {
            if (q.isEmpty() || "小伴实时语音".contains(q)) {
                LinearLayout palCard = new LinearLayout(this);
                palCard.setGravity(Gravity.CENTER_VERTICAL);
                int p = StudioTheme.dp(this, 11);
                palCard.setPadding(p, StudioTheme.dp(this, 9), p, StudioTheme.dp(this, 9));
                palCard.setBackground(StudioTheme.roundRect(this, StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, 14f, 1f));

                AvatarView av = new AvatarView(this).setArtKey("pal");
                LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(StudioTheme.dp(this, 36), StudioTheme.dp(this, 36));
                alp.rightMargin = StudioTheme.dp(this, 10);
                palCard.addView(av, alp);

                LinearLayout col = new LinearLayout(this);
                col.setOrientation(LinearLayout.VERTICAL);
                TextView t1 = new TextView(this);
                t1.setText("小伴 · 实时语音");
                t1.setTextColor(StudioTheme.TEXT_PRIMARY);
                t1.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.8f);
                t1.setTypeface(Typeface.DEFAULT_BOLD);
                col.addView(t1);

                TextView t2 = new TextView(this);
                t2.setText("闲聊解闷 · 顺嘴点名小队干活");
                t2.setTextColor(StudioTheme.CELESTIAL);
                t2.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
                col.addView(t2);
                palCard.addView(col, new LinearLayout.LayoutParams(0, -2, 1f));

                StudioTheme.attachTilt3D(palCard);
                palCard.setOnClickListener(v -> openVoiceDialog());
                LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(-1, -2);
                clp.bottomMargin = StudioTheme.dp(this, 8);
                contactsList.addView(palCard, clp);
            }

            for (final Models.RoleItem role : roles) {
                String friendly = friendlyPartnerDesc(role.id, role.description);
                if (!q.isEmpty() && !role.name.toLowerCase(Locale.ROOT).contains(q)
                        && !friendly.toLowerCase(Locale.ROOT).contains(q)) continue;
                final String rKey = "role:" + role.id;
                String snippet = latestSnippetForRoom(rKey, friendly);
                boolean active = rKey.equals(currentRoom);
                contactsList.addView(buildContactRow(role, null, role.name, snippet, active,
                        v -> openConversation(rKey, "latest", true)));
            }
        } else {
            for (final Models.GroupItem grp : groups) {
                if (!q.isEmpty() && !grp.name.toLowerCase(Locale.ROOT).contains(q)) continue;
                final String gKey = "group:" + grp.id;
                String snippet = latestSnippetForRoom(gKey, grp.members.size() + " 位成员协作群聊");
                boolean active = gKey.equals(currentRoom);
                View row = buildContactRow(null, grp, grp.name, snippet, active,
                        v -> openConversation(gKey, "latest", true));
                row.setOnLongClickListener(v -> {
                    WorkbenchDialogs.showGroupDialog(this, this, grp);
                    return true;
                });
                contactsList.addView(row);
            }
        }

        // 全局历史聊天记录匹配结果区
        if (!q.isEmpty()) {
            TextView hitHead = new TextView(this);
            hitHead.setText(searchHistoryHits.isEmpty() ? "🔍 聊天记录匹配" : "🔍 聊天记录匹配（" + searchHistoryHits.size() + "）");
            hitHead.setTextColor(StudioTheme.CELESTIAL);
            hitHead.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
            hitHead.setTypeface(Typeface.DEFAULT_BOLD);
            hitHead.setPadding(StudioTheme.dp(this, 4), StudioTheme.dp(this, 10), StudioTheme.dp(this, 4), StudioTheme.dp(this, 6));
            contactsList.addView(hitHead);

            if (searchHistoryHits.isEmpty()) {
                TextView emptyTv = new TextView(this);
                emptyTv.setText(searchLastQuery.equals(searchInput.getText().toString().trim()) ? "未找到包含该关键词的历史聊天" : "正在检索历史聊天…");
                emptyTv.setTextColor(StudioTheme.TEXT_MUTED);
                emptyTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
                emptyTv.setPadding(StudioTheme.dp(this, 6), 0, StudioTheme.dp(this, 4), StudioTheme.dp(this, 6));
                contactsList.addView(emptyTv);
            } else {
                for (final JSONObject hit : searchHistoryHits) {
                    final String hRoom = hit.optString("room", "role:lead");
                    final String hSess = hit.optString("session", "main");
                    String hSrc = hit.optString("source", "对话");
                    String hSnip = hit.optString("snippet", "");
                    LinearLayout card = new LinearLayout(this);
                    card.setOrientation(LinearLayout.VERTICAL);
                    card.setBackground(StudioTheme.roundRect(this, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, 11f, 1f));
                    int hp = StudioTheme.dp(this, 10);
                    card.setPadding(hp, StudioTheme.dp(this, 7), hp, StudioTheme.dp(this, 7));

                    LinearLayout top = new LinearLayout(this);
                    top.setGravity(Gravity.CENTER_VERTICAL);
                    TextView roomTv = new TextView(this);
                    roomTv.setText(roomDisplayName(hRoom));
                    roomTv.setTextColor(StudioTheme.TEXT_PRIMARY);
                    roomTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.2f);
                    roomTv.setTypeface(Typeface.DEFAULT_BOLD);
                    roomTv.setSingleLine(true);
                    roomTv.setEllipsize(TextUtils.TruncateAt.END);
                    top.addView(roomTv, new LinearLayout.LayoutParams(0, -2, 1f));
                    top.addView(StudioTheme.makeBadge(this, hSrc, StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL));
                    card.addView(top);

                    TextView snipTv = new TextView(this);
                    snipTv.setText(hSnip);
                    snipTv.setTextColor(StudioTheme.TEXT_SECONDARY);
                    snipTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
                    snipTv.setMaxLines(2);
                    snipTv.setEllipsize(TextUtils.TruncateAt.END);
                    snipTv.setPadding(0, StudioTheme.dp(this, 3), 0, 0);
                    card.addView(snipTv);

                    card.setOnClickListener(v -> {
                        openConversation(hRoom, hSess, true);
                        if (!isWideTablet) toggleMobileSidebar(false);
                    });
                    LinearLayout.LayoutParams hlp = new LinearLayout.LayoutParams(-1, -2);
                    hlp.bottomMargin = StudioTheme.dp(this, 5);
                    contactsList.addView(card, hlp);
                }
            }
        }
    }

    private void runGlobalHistorySearch(final String query) {
        if (link == null || query == null || query.isEmpty()) return;
        final int gen = generation;
        jobs.execute(() -> {
            try {
                JSONObject res = link.request("/api/search?q=" + Uri.encode(query), null, true);
                JSONArray arr = res.optJSONArray("results");
                final List<JSONObject> parsed = new ArrayList<>();
                if (arr != null) {
                    for (int i = 0; i < arr.length(); i++) {
                        JSONObject item = arr.optJSONObject(i);
                        if (item != null) parsed.add(item);
                    }
                }
                main.post(() -> {
                    if (gen != generation) return;
                    if (searchInput == null || !query.equals(searchInput.getText().toString().trim())) return;
                    searchLastQuery = query;
                    searchHistoryHits.clear();
                    searchHistoryHits.addAll(parsed);
                    renderContactsList();
                });
            } catch (Exception ignored) {}
        });
    }

    private View buildContactRow(Models.RoleItem role, Models.GroupItem grp, String title,
                                 String snippet, boolean selected, View.OnClickListener onClick) {
        LinearLayout row = new LinearLayout(this);
        row.setGravity(Gravity.CENTER_VERTICAL);
        int p = StudioTheme.dp(this, 10);
        row.setPadding(p, StudioTheme.dp(this, 9), p, StudioTheme.dp(this, 9));
        row.setBackground(StudioTheme.rippleCard(this,
                selected ? StudioTheme.NAV_ACTIVE : Color.TRANSPARENT,
                selected ? StudioTheme.NEBULA_BORDER : Color.TRANSPARENT, 13f, selected ? 1f : 0f));

        AvatarView av = new AvatarView(this);
        if (role != null) av.setRole(role);
        else if (grp != null) {
            List<Models.RoleItem> mList = new ArrayList<>();
            for (String mid : grp.members) {
                Models.RoleItem mr = roleMap.get(mid);
                if (mr != null) mList.add(mr);
            }
            av.setGroup(mList, grp.members.size());
        }
        LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(StudioTheme.dp(this, 36), StudioTheme.dp(this, 36));
        alp.rightMargin = StudioTheme.dp(this, 10);
        row.addView(av, alp);

        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        TextView t1 = new TextView(this);
        t1.setText(title);
        t1.setTextColor(StudioTheme.TEXT_PRIMARY);
        t1.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.8f);
        t1.setTypeface(selected ? Typeface.DEFAULT_BOLD : Typeface.DEFAULT);
        col.addView(t1);

        TextView t2 = new TextView(this);
        t2.setText(snippet.replace('\n', ' '));
        t2.setTextColor(selected ? StudioTheme.TEXT_SECONDARY : StudioTheme.TEXT_MUTED);
        t2.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        t2.setSingleLine(true);
        t2.setEllipsize(TextUtils.TruncateAt.END);
        col.addView(t2);

        row.addView(col, new LinearLayout.LayoutParams(0, -2, 1f));
        StudioTheme.attachTouchSpring(row);
        row.setOnClickListener(onClick);

        LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(-1, -2);
        rlp.bottomMargin = StudioTheme.dp(this, 4);
        row.setLayoutParams(rlp);
        return row;
    }

    private void renderRecentList() {
        if (recentList == null) return;
        recentList.removeAllViews();
        Set<String> seen = new HashSet<>();
        int count = 0;
        for (final Models.RunData r : recentRuns) {
            if (r.room.isEmpty()) continue;
            String key = r.room + "::" + r.session;
            if (!seen.add(key)) continue;

            LinearLayout row = new LinearLayout(this);
            row.setGravity(Gravity.CENTER_VERTICAL);
            int p = StudioTheme.dp(this, 7);
            row.setPadding(p, StudioTheme.dp(this, 5), p, StudioTheme.dp(this, 5));

            TextView tv = new TextView(this);
            tv.setText(r.prompt.replace('\n', ' '));
            tv.setTextColor(StudioTheme.TEXT_SECONDARY);
            tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
            tv.setSingleLine(true);
            tv.setEllipsize(TextUtils.TruncateAt.END);
            row.addView(tv, new LinearLayout.LayoutParams(0, -2, 1f));

            TextView badge = StudioTheme.makeBadge(this, roomDisplayName(r.room),
                    StudioTheme.NEBULA_SOFT, StudioTheme.NEBULA_BORDER, StudioTheme.TEXT_PRIMARY);
            row.addView(badge);

            row.setOnClickListener(v -> openConversation(r.room, r.session, true));
            recentList.addView(row);
            if (++count >= 3) break;
        }
    }

    private void updateHeaderAndComposerUi() {
        if (headerTitleTv == null) return;
        mentionsRow.removeAllViews();

        if (currentRoom.startsWith("group:")) {
            Models.GroupItem grp = findGroup(currentRoom.substring(6));
            String gName = grp != null ? grp.name : "群聊";
            headerTitleTv.setText(gName);
            List<Models.RoleItem> mRoles = new ArrayList<>();
            if (grp != null) {
                for (String mid : grp.members) {
                    Models.RoleItem r = roleMap.get(mid);
                    if (r != null) mRoles.add(r);
                }
            }
            headerAvatar.setGroup(mRoles, grp != null ? grp.members.size() : 0);
            headerSubtitleTv.setText("星团群聊 · " + (grp != null ? grp.members.size() : 0) + " 位成员共同在线");
            teamBuildBtn.setVisibility(View.GONE);
            modeBtn.setVisibility(View.GONE);
            dispatchTargetBtn.setVisibility(View.GONE);

            mentionsScroll.setVisibility(View.VISIBLE);
            for (final Models.RoleItem mr : mRoles) {
                final boolean chosen = selectedMentions.contains(mr.id);
                final TextView chip = StudioTheme.pillButton(this, "@" + mr.name,
                        chosen ? StudioTheme.NEBULA_START : StudioTheme.PANEL_SECONDARY,
                        chosen ? StudioTheme.NEBULA_END : StudioTheme.BORDER_SUBTLE,
                        chosen ? StudioTheme.BUBBLE_TEXT : StudioTheme.TEXT_SECONDARY, 12f);
                LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(-2, -2);
                clp.rightMargin = StudioTheme.dp(this, 6);
                chip.setOnClickListener(v -> {
                    if (selectedMentions.contains(mr.id)) selectedMentions.remove(mr.id);
                    else selectedMentions.add(mr.id);
                    updateHeaderAndComposerUi();
                });
                mentionsRow.addView(chip, clp);
            }
        } else {
            String rid = currentRoom.startsWith("role:") ? currentRoom.substring(5) : "lead";
            Models.RoleItem r = roleMap.get(rid);
            headerAvatar.setRole(r);
            String rName = r != null ? r.name : rid;
            headerTitleTv.setText(rName);
            headerSubtitleTv.setText(friendlyPartnerDesc(rid, r != null ? r.description : ""));
            mentionsScroll.setVisibility(View.GONE);

            boolean isLead = "lead".equals(rid);
            teamBuildBtn.setVisibility(isLead ? View.VISIBLE : View.GONE);
            modeBtn.setVisibility(isLead ? View.VISIBLE : View.GONE);
            modeBtn.setText("dispatch".equals(activeMode) ? "🎯 找某位伙伴 ▾"
                    : "swarm".equals(activeMode) ? "🚀 全队大合作 ▾" : "✨ 聊天方式 ▾");

            if (isLead && "dispatch".equals(activeMode)) {
                Models.RoleItem target = roleMap.get(dispatchRole);
                dispatchTargetBtn.setText("找 " + (target != null ? target.name : dispatchRole) + " ▾");
                dispatchTargetBtn.setVisibility(View.VISIBLE);
            } else {
                dispatchTargetBtn.setVisibility(View.GONE);
            }
        }

        Models.SessionItem curSessObj = null;
        for (Models.SessionItem s : currentSessions) {
            if (s.id.equals(currentSession)) { curSessObj = s; break; }
        }
        String sessLabel = curSessObj != null
                ? ((curSessObj.localOnly ? "🔒 " : "") + curSessObj.title + " ▾")
                : "话题列表 ▾";
        sessionPickerBtn.setText(sessLabel);

        promptInput.setHint("在这里问" + headerTitleTv.getText() + "任何事，或点上面空间卡片试试…");
        accessBtn.setText(localOnly ? "💻 断网模式 ▾" : allowCloudTools ? "📂 已允许看目录 ▾" : "🛡️ 隐私权限 ▾");

        if (hostState != null && hostState.standbyActive) {
            scopeFootTv.setText("☁ 云端小助手在线接力 · 电脑关机也能继续聊");
        } else {
            scopeFootTv.setText("✨ 伙伴在线 · 点底部光条可切换 AI 大脑");
        }
        updateSendState();
    }

    private static String friendlyPartnerDesc(String roleId, String fallback) {
        if ("lead".equals(roleId)) return "星际小队长 · 陪你聊天，也会叫伙伴一起帮忙";
        if ("companion".equals(roleId)) return "暖心好友 · 陪你聊日常、讲趣事、倾听心事";
        if ("companion2".equals(roleId)) return "脑洞大王 · 编奇幻故事、想点子、玩文字游戏";
        if ("writer".equals(roleId)) return "写作小帮手 · 写作文、改句子、整理笔记";
        if ("planner".equals(roleId)) return "计划达人 · 把大目标拆成简单好玩的小步骤";
        if ("research".equals(roleId)) return "百科侦探 · 查资料、讲知识、解答好奇心";
        if ("builder".equals(roleId)) return "动手达人 · 做小游戏、写网页和代码作品";
        if ("verifier".equals(roleId)) return "细心考官 · 帮忙检查答案和挑出小疏漏";
        return (fallback == null || fallback.isEmpty()) ? "你的专属星穹 AI 小伙伴" : fallback;
    }

    private static String friendlyRoleBadge(String roleId) {
        if ("lead".equals(roleId)) return "星际小队长";
        if ("companion".equals(roleId)) return "暖心好友";
        if ("companion2".equals(roleId)) return "脑洞大王";
        if ("writer".equals(roleId)) return "写作小帮手";
        if ("planner".equals(roleId)) return "计划达人";
        if ("research".equals(roleId)) return "百科侦探";
        if ("builder".equals(roleId)) return "动手达人";
        if ("verifier".equals(roleId)) return "细心考官";
        if ("group".equals(roleId)) return "多人小队";
        return "星穹伙伴";
    }

    private void stopActiveTypewriter() {
        main.removeCallbacks(typewriterTick);
        typewriterScheduled = false;
        streamRunId = null;
        streamMode = "";
        streamGroupRoleId = null;
        streamGroupSpokenCount = 0;
        streamCardLayout = null;
        streamBodyHost = null;
        streamTextView = null;
        streamLiveBadge = null;
        streamTargetText = "";
        streamShownLen = 0;
        streamCharBudget = 0.0;
        streamFinalizing = false;
        streamPendingFinalRun = null;
    }

    private void resetMessageStreamCache(boolean clearAnimated) {
        stopActiveTypewriter();
        renderedTurnViews.clear();
        renderedTurnSigs.clear();
        renderedTurnOrder.clear();
        if (clearAnimated) animatedTurnIds.clear();
        renderedStageHeaderSig = "";
        trailingEpochBanner = null;
        lastStreamSignature = "";
    }

    private void scheduleTypewriter() {
        if (!typewriterScheduled) {
            typewriterScheduled = true;
            main.postDelayed(typewriterTick, 25L);
        }
    }

    private boolean isMessagesNearBottom() {
        if (messagesScroll == null || messagesList == null) return true;
        int diff = messagesList.getBottom() - (messagesScroll.getHeight() + messagesScroll.getScrollY());
        return diff <= StudioTheme.dp(this, 100);
    }

    private static String extractSingleLiveText(Models.RunData run) {
        if (run == null || run.live == null || run.live.isEmpty()) return "";
        StringBuilder sb = new StringBuilder();
        for (Models.LiveItem li : run.live) {
            if ("command".equals(li.kind) || "thought".equals(li.kind)) continue;
            if (li.text != null && !li.text.isEmpty()) sb.append(li.text);
        }
        return sb.toString();
    }

    private static String extractGroupRoleLiveText(Models.RunData run, String roleId) {
        if (run == null || run.live == null || roleId == null) return "";
        StringBuilder sb = new StringBuilder();
        for (Models.LiveItem li : run.live) {
            if ("command".equals(li.kind) || "thought".equals(li.kind)) continue;
            if (roleId.equalsIgnoreCase(li.role) && li.text != null && !li.text.isEmpty()) {
                sb.append(li.text);
            }
        }
        return sb.toString();
    }

    private static int countGroupSpokenEvents(List<Models.EventItem> evs) {
        int c = 0;
        if (evs == null) return 0;
        for (Models.EventItem ev : evs) {
            if ("group".equals(ev.phase) || "error".equals(ev.phase) || "verification_required".equals(ev.phase)) c++;
        }
        return c;
    }

    private boolean tryUpdateActiveStreamInPlace(Models.RunData run) {
        if (run == null || streamRunId == null || !streamRunId.equals(run.id)
                || streamTextView == null || streamBodyHost == null || streamCardLayout == null) {
            return false;
        }
        if ("waiting_pc".equals(run.status) || run.approval != null || (run.error != null && !run.error.isEmpty())) {
            stopActiveTypewriter();
            return false;
        }
        if ("group".equals(streamMode)) {
            if (!"group".equals(run.mode) || !"running".equals(run.status) || streamGroupRoleId == null) {
                stopActiveTypewriter();
                return false;
            }
            if (countGroupSpokenEvents(run.events) != streamGroupSpokenCount) {
                stopActiveTypewriter();
                return false;
            }
            String liveText = extractGroupRoleLiveText(run, streamGroupRoleId);
            if (!liveText.isEmpty() && (liveText.length() >= streamTargetText.length() || !streamTargetText.startsWith(liveText))) {
                streamTargetText = liveText;
                if (streamShownLen < streamTargetText.length()) scheduleTypewriter();
            }
            return true;
        }

        boolean delegated = "dispatch".equals(run.mode) || "swarm".equals(run.mode);
        boolean hasSpecial = false;
        for (Models.EventItem ev : run.events) {
            if ("assign".equals(ev.phase) || "work".equals(ev.phase)) delegated = true;
            if ("group_created".equals(ev.phase)) hasSpecial = true;
        }
        if ("group".equals(run.mode) || delegated || hasSpecial) {
            stopActiveTypewriter();
            return false;
        }

        if ("running".equals(run.status)) {
            String liveText = extractSingleLiveText(run);
            if (!liveText.isEmpty() && (liveText.length() >= streamTargetText.length() || !streamTargetText.startsWith(liveText))) {
                streamTargetText = liveText;
                if (streamShownLen < streamTargetText.length()) scheduleTypewriter();
            }
            return true;
        }

        if ("done".equals(run.status) || "partial".equals(run.status)) {
            streamPendingFinalRun = run;
            streamFinalizing = true;
            String res = run.result != null ? run.result : "";
            if (!res.isEmpty()) {
                if (res.length() >= streamShownLen) {
                    streamTargetText = res;
                } else {
                    streamTargetText = res;
                    streamShownLen = res.length();
                }
            }
            if (streamShownLen < streamTargetText.length()) {
                scheduleTypewriter();
            } else {
                finalizeActiveStreamCardInPlace();
            }
            return true;
        }

        stopActiveTypewriter();
        return false;
    }

    private void onTypewriterTick() {
        if (streamTextView == null || streamRunId == null) {
            stopActiveTypewriter();
            return;
        }
        int targetLen = streamTargetText.length();
        if (streamShownLen < targetLen) {
            int backlog = targetLen - streamShownLen;
            double charsPerSec = streamFinalizing
                    ? Math.max(56.0, Math.min(420.0, Math.max(56.0, backlog / 0.72)))
                    : Math.max(38.0, Math.min(220.0, 38.0 + backlog * 0.85));
            streamCharBudget += charsPerSec * 0.025;
            int step = (int) Math.floor(streamCharBudget);
            if (step >= 1) {
                streamCharBudget -= step;
                int nextLen = Math.min(targetLen, streamShownLen + step);
                if (nextLen < targetLen && Character.isHighSurrogate(streamTargetText.charAt(nextLen - 1))) {
                    nextLen = Math.min(targetLen, nextLen + 1);
                }
                boolean stickBottom = isMessagesNearBottom();
                streamShownLen = nextLen;
                streamTextView.setTextColor(StudioTheme.TEXT_PRIMARY);
                boolean showCaret = !streamFinalizing || streamShownLen < targetLen;
                streamTextView.setText(showCaret
                        ? streamTargetText.substring(0, streamShownLen) + " ▍"
                        : streamTargetText);
                if (streamLiveBadge != null && streamLiveBadge.getVisibility() != View.VISIBLE) {
                    streamLiveBadge.setVisibility(View.VISIBLE);
                }
                if (stickBottom) {
                    messagesScroll.post(() -> messagesScroll.fullScroll(View.FOCUS_DOWN));
                }
            }
        }

        if (streamFinalizing && streamShownLen >= targetLen) {
            finalizeActiveStreamCardInPlace();
        } else if (streamShownLen < targetLen) {
            scheduleTypewriter();
        }
    }

    private void finalizeActiveStreamCardInPlace() {
        final Models.RunData finalRun = streamPendingFinalRun;
        LinearLayout bodyHost = streamBodyHost;
        LinearLayout cardLayout = streamCardLayout;
        TextView liveBadge = streamLiveBadge;
        String rid = streamRunId;
        stopActiveTypewriter();

        if (finalRun == null || bodyHost == null || cardLayout == null || rid == null) return;
        boolean stickBottom = isMessagesNearBottom();
        String finalText = finalRun.result != null ? finalRun.result : "";
        if (liveBadge != null) liveBadge.setVisibility(View.GONE);

        // 仅原地切换正文容器为富文本 Markdown、内联截屏产物并追加复制/重答条，零整页闪烁！
        StudioTheme.renderMarkdown(this, bodyHost, finalText, false, roleMap);
        attachRunImageArtifacts(bodyHost, finalRun);
        if (!finalText.trim().isEmpty()) {
            LinearLayout rActs = new LinearLayout(this);
            rActs.setPadding(0, StudioTheme.dp(this, 8), 0, 0);
            rActs.addView(makeCopyMicroChip("📋 复制回复", finalText));
            if (finalRun.prompt != null && !finalRun.prompt.trim().isEmpty()) {
                TextView regen = makeMicroActionChip("🔄 重新回答", v -> regenerateRun(finalRun));
                LinearLayout.LayoutParams rglp = new LinearLayout.LayoutParams(-2, -2);
                rglp.leftMargin = StudioTheme.dp(this, 6);
                rActs.addView(regen, rglp);
            }
            cardLayout.addView(rActs);
        }
        renderedTurnSigs.put(rid, finalRun.rawSignature);
        if (stickBottom) {
            messagesScroll.post(() -> messagesScroll.fullScroll(View.FOCUS_DOWN));
        }
        updateSendState();
    }

    private void renderMessagesStream(boolean forceAnimate) {
        renderMessagesStream(forceAnimate, true);
    }

    private void renderMessagesStream(boolean forceAnimate, boolean scrollToBottom) {
        StringBuilder sig = new StringBuilder();
        sig.append(currentRoom).append('|').append(currentSession).append('|').append(currentEpoch).append('|').append(hasMoreHistory);
        for (Models.RunData r : conversationRuns) sig.append('|').append(r.rawSignature);
        String nextSig = sig.toString();
        if (!forceAnimate && nextSig.equals(lastStreamSignature)) return;
        lastStreamSignature = nextSig;

        if (inChatMagicBar != null) {
            inChatMagicBar.setVisibility(View.VISIBLE);
        }

        if (conversationRuns.isEmpty()) {
            stopActiveTypewriter();
            renderedTurnViews.clear();
            renderedTurnSigs.clear();
            renderedTurnOrder.clear();
            trailingEpochBanner = null;
            renderedStageHeaderSig = currentRoom + "|" + currentSession + "|" + hasMoreHistory + "|empty";
            messagesList.removeAllViews();
            View hero = buildEmptyHeroCard();
            messagesList.addView(hero);
            StudioTheme.animateEntrance(hero, 0);
            return;
        }

        String headerSig = currentRoom + "|" + currentSession + "|" + hasMoreHistory + "|nonempty";
        boolean orderMatches = renderedTurnOrder.size() <= conversationRuns.size();
        if (orderMatches) {
            for (int i = 0; i < renderedTurnOrder.size(); i++) {
                if (!renderedTurnOrder.get(i).equals(conversationRuns.get(i).id)) {
                    orderMatches = false;
                    break;
                }
            }
        }
        boolean needFullRebuild = forceAnimate
                || !headerSig.equals(renderedStageHeaderSig)
                || renderedTurnOrder.isEmpty()
                || !orderMatches;

        if (needFullRebuild) {
            stopActiveTypewriter();
            renderedTurnViews.clear();
            renderedTurnSigs.clear();
            renderedTurnOrder.clear();
            trailingEpochBanner = null;
            renderedStageHeaderSig = headerSig;
            messagesList.removeAllViews();

            if (hasMoreHistory) {
                LinearLayout moreWrap = new LinearLayout(this);
                moreWrap.setGravity(Gravity.CENTER);
                moreWrap.setPadding(0, StudioTheme.dp(this, 4), 0, StudioTheme.dp(this, 12));
                TextView moreBtn = StudioTheme.pillButton(this, "↑ 加载更早的历史消息",
                        StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 14f);
                moreBtn.setOnClickListener(v -> loadOlderMessages());
                moreWrap.addView(moreBtn);
                messagesList.addView(moreWrap);
            }

            int prevEp = conversationRuns.get(0).epoch;
            for (int i = 0; i < conversationRuns.size(); i++) {
                Models.RunData run = conversationRuns.get(i);
                if (run.epoch > prevEp) {
                    messagesList.addView(buildEpochBanner("✦ 以上为历史记录 · 新对话从这里开始 ✦"));
                    prevEp = run.epoch;
                }
                boolean isLast = i == conversationRuns.size() - 1;
                View card = buildTurnView(run, isLast);
                messagesList.addView(card);
                renderedTurnViews.put(run.id, card);
                renderedTurnSigs.put(run.id, run.rawSignature);
                renderedTurnOrder.add(run.id);
                if (forceAnimate) {
                    animatedTurnIds.add(run.id);
                    if (scrollToBottom) StudioTheme.animateEntrance(card, Math.min(i, 4));
                } else if (scrollToBottom && isLast && animatedTurnIds.add(run.id)) {
                    StudioTheme.animateEntrance(card, 0);
                }
            }
            if (currentEpoch > prevEp) {
                trailingEpochBanner = buildEpochBanner("✦ 上下文已清空 · 后续消息不携带上方历史 ✦");
                messagesList.addView(trailingEpochBanner);
            }
            if (scrollToBottom) {
                messagesScroll.post(() -> messagesScroll.fullScroll(View.FOCUS_DOWN));
            }
            return;
        }

        // 零闪烁增量更新：绝不 removeAllViews()，绝不重复触发入场透明度动画！
        for (int i = 0; i < conversationRuns.size(); i++) {
            Models.RunData run = conversationRuns.get(i);
            boolean isLast = i == conversationRuns.size() - 1;
            if (run.id.equals(streamRunId) && tryUpdateActiveStreamInPlace(run)) {
                continue;
            }
            View existing = renderedTurnViews.get(run.id);
            if (existing != null) {
                String oldSig = renderedTurnSigs.get(run.id);
                if (run.rawSignature != null && run.rawSignature.equals(oldSig)) {
                    continue;
                }
                int idx = messagesList.indexOfChild(existing);
                boolean stickBottom = scrollToBottom && isMessagesNearBottom();
                View replacement = buildTurnView(run, isLast);
                if (idx >= 0) {
                    messagesList.removeViewAt(idx);
                    messagesList.addView(replacement, idx);
                } else {
                    messagesList.addView(replacement);
                }
                renderedTurnViews.put(run.id, replacement);
                renderedTurnSigs.put(run.id, run.rawSignature);
                if (stickBottom) {
                    messagesScroll.post(() -> messagesScroll.fullScroll(View.FOCUS_DOWN));
                }
            } else {
                if (trailingEpochBanner != null) {
                    messagesList.removeView(trailingEpochBanner);
                    trailingEpochBanner = null;
                }
                if (i > 0 && run.epoch > conversationRuns.get(i - 1).epoch) {
                    messagesList.addView(buildEpochBanner("✦ 以上为历史记录 · 新对话从这里开始 ✦"));
                }
                View card = buildTurnView(run, isLast);
                messagesList.addView(card);
                renderedTurnViews.put(run.id, card);
                renderedTurnSigs.put(run.id, run.rawSignature);
                renderedTurnOrder.add(run.id);
                if (scrollToBottom && animatedTurnIds.add(run.id)) {
                    StudioTheme.animateEntrance(card, 0);
                }
                if (scrollToBottom) {
                    messagesScroll.post(() -> messagesScroll.fullScroll(View.FOCUS_DOWN));
                }
            }
        }

        int lastEp = conversationRuns.get(conversationRuns.size() - 1).epoch;
        if (currentEpoch > lastEp) {
            if (trailingEpochBanner == null) {
                trailingEpochBanner = buildEpochBanner("✦ 上下文已清空 · 后续消息不携带上方历史 ✦");
                messagesList.addView(trailingEpochBanner);
            }
        } else if (trailingEpochBanner != null) {
            messagesList.removeView(trailingEpochBanner);
            trailingEpochBanner = null;
        }
    }

    private void loadOlderMessages() {
        if (loadingMoreHistory || !hasMoreHistory || conversationRuns.isEmpty()) return;
        final String oldestId = conversationRuns.get(0).id;
        final String roomSnap = currentRoom;
        final String sessSnap = currentSession;
        final int gen = generation;
        loadingMoreHistory = true;
        final int oldScrollY = messagesScroll.getScrollY();
        final int oldHeight = messagesList.getHeight();

        jobs.execute(() -> {
            try {
                String path = "/api/runs?room=" + android.net.Uri.encode(roomSnap)
                        + "&session=" + android.net.Uri.encode(sessSnap)
                        + "&before=" + android.net.Uri.encode(oldestId);
                JSONObject page = link.request(path, null, true);
                JSONArray rArr = page.optJSONArray("runs");
                final boolean moreAvail = rArr != null && rArr.length() >= 30;
                final List<Models.RunData> older = new ArrayList<>();
                if (rArr != null) {
                    for (int i = rArr.length() - 1; i >= 0; i--) {
                        JSONObject brief = rArr.optJSONObject(i);
                        if (brief != null) {
                            String rid = brief.optString("id", "");
                            JSONObject full = link.request("/api/run?id=" + android.net.Uri.encode(rid), null, true);
                            older.add(new Models.RunData(full));
                        }
                    }
                }
                main.post(() -> {
                    loadingMoreHistory = false;
                    if (gen != generation || !roomSnap.equals(currentRoom) || !sessSnap.equals(currentSession)) return;
                    hasMoreHistory = moreAvail;
                    if (!older.isEmpty()) {
                        conversationRuns.addAll(0, older);
                    }
                    resetMessageStreamCache(false);
                    renderMessagesStream(false, false);
                    messagesScroll.post(() -> {
                        int delta = Math.max(0, messagesList.getHeight() - oldHeight);
                        messagesScroll.scrollTo(0, oldScrollY + delta);
                    });
                });
            } catch (Exception e) {
                main.post(() -> {
                    loadingMoreHistory = false;
                    if (gen == generation) showNotice(reason(e));
                });
            }
        });
    }

    private View buildEmptyHeroCard() {
        String kind = currentRoom.startsWith("group:") ? "group"
                : currentRoom.startsWith("role:") ? currentRoom.substring(5) : "lead";

        LinearLayout wrap = new LinearLayout(this);
        wrap.setOrientation(LinearLayout.VERTICAL);
        wrap.setGravity(Gravity.CENTER_HORIZONTAL);
        wrap.setPadding(StudioTheme.dp(this, 8), StudioTheme.dp(this, 6),
                StudioTheme.dp(this, 8), StudioTheme.dp(this, 16));

        // 1. 极简高级空间玻璃 2.5D 活角色立体卡（四层错位视差 + 按压倾角 + 轻点弹跳回应）
        String nameLabel = headerTitleTv.getText().toString();
        final SpatialCharacterCardView charCard = new SpatialCharacterCardView(
                this, kind, nameLabel, friendlyRoleBadge(kind), false);
        if (currentRoom.startsWith("role:")) {
            charCard.bindRole(roleMap.get(kind), kind);
        }
        LinearLayout.LayoutParams cclp = new LinearLayout.LayoutParams(
                StudioTheme.dp(this, 260), StudioTheme.dp(this, 174));
        cclp.bottomMargin = StudioTheme.dp(this, 10);
        wrap.addView(charCard, cclp);

        final TextView bubbleTv = StudioTheme.makeBadge(this,
                "滑动感受立体视差，戳一下" + nameLabel + "打个招呼，或点下方卡片开始",
                0xA4131B38, 0x36DCEBFF, StudioTheme.TEXT_SECONDARY);
        bubbleTv.setSingleLine(false);
        bubbleTv.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(-2, -2);
        blp.bottomMargin = StudioTheme.dp(this, 12);
        wrap.addView(bubbleTv, blp);

        final String[] funLines = new String[]{
                "你好呀！直接点下面任意一张空间卡片，马上陪你开始～",
                "有什么好奇的、想写的、想做的，像跟朋友说话一样发给我就行。",
                "点右上角「📞 打电话」就能像用手机一样直接和小伴语音聊哦。",
        };
        final int[] tapIdx = new int[]{0};
        charCard.setOnPokeListener(() -> {
            bubbleTv.setText(funLines[tapIdx[0] % funLines.length]);
            bubbleTv.setTextColor(StudioTheme.CELESTIAL);
            tapIdx[0]++;
            if (starfieldView != null) starfieldView.triggerWarp();
        });

        TextView t1 = new TextView(this);
        t1.setText(currentRoom.startsWith("group:")
                ? "欢迎来到「" + headerTitleTv.getText() + "」小队"
                : "嗨！我是" + headerTitleTv.getText());
        t1.setTextColor(StudioTheme.TEXT_PRIMARY);
        t1.setTextSize(TypedValue.COMPLEX_UNIT_SP, 20f);
        t1.setTypeface(Typeface.DEFAULT_BOLD);
        t1.setGravity(Gravity.CENTER);
        wrap.addView(t1);

        TextView t2 = new TextView(this);
        t2.setText(headerSubtitleTv.getText());
        t2.setTextColor(StudioTheme.TEXT_SECONDARY);
        t2.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
        t2.setGravity(Gravity.CENTER);
        t2.setPadding(StudioTheme.dp(this, 12), StudioTheme.dp(this, 4), StudioTheme.dp(this, 12), StudioTheme.dp(this, 14));
        wrap.addView(t2);

        // 2. 4 张 3D 触控倾角一键任务卡（2x2 网格，12 岁孩子看一眼就会玩！）
        String[][] missions = getAndroidKidMissions(kind);
        for (int rowIdx = 0; rowIdx < 2; rowIdx++) {
            LinearLayout row = new LinearLayout(this);
            row.setOrientation(LinearLayout.HORIZONTAL);
            LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(-1, -2);
            rlp.bottomMargin = StudioTheme.dp(this, 10);
            for (int colIdx = 0; colIdx < 2; colIdx++) {
                final String[] m = missions[rowIdx * 2 + colIdx];
                LinearLayout mCard = new LinearLayout(this);
                mCard.setOrientation(LinearLayout.VERTICAL);
                int cp = StudioTheme.dp(this, 13);
                mCard.setPadding(cp, StudioTheme.dp(this, 11), cp, StudioTheme.dp(this, 11));
                mCard.setBackground(StudioTheme.rippleCard(this, 0xB8141C3C, 0x3ADCEBFF, 18f, 1.05f));
                mCard.setClickable(true);
                mCard.setFocusable(true);
                StudioTheme.attachTilt3D(mCard);

                TextView titleTv = new TextView(this);
                titleTv.setText(m[0] + " " + m[1]);
                titleTv.setTextColor(StudioTheme.TEXT_PRIMARY);
                titleTv.setTypeface(Typeface.DEFAULT_BOLD);
                titleTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.8f);
                mCard.addView(titleTv);

                TextView subTv = new TextView(this);
                subTv.setText(m[2]);
                subTv.setTextColor(StudioTheme.TEXT_SECONDARY);
                subTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
                subTv.setPadding(0, StudioTheme.dp(this, 3), 0, 0);
                mCard.addView(subTv);

                mCard.setOnClickListener(v -> {
                    charCard.poke();
                    if (starfieldView != null) starfieldView.triggerWarp();
                    promptInput.setText(m[3]);
                    promptInput.setSelection(promptInput.getText().length());
                    promptInput.requestFocus();
                });

                LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0, -1, 1f);
                if (colIdx == 0) clp.rightMargin = StudioTheme.dp(this, 8);
                row.addView(mCard, clp);
            }
            wrap.addView(row, rlp);
        }

        // 底部快速入口：30 秒玩法指南 & 打电话
        LinearLayout quickRow = new LinearLayout(this);
        quickRow.setGravity(Gravity.CENTER);
        TextView guideBtn = StudioTheme.pillButton(this, "🧭 30 秒新手玩法指南",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 15f);
        guideBtn.setOnClickListener(v -> showQuickGuideDialog());
        quickRow.addView(guideBtn);

        TextView callBtn = StudioTheme.pillButton(this, "📞 给小伴打电话",
                StudioTheme.CARD_SLATE, StudioTheme.BORDER, StudioTheme.TEXT_PRIMARY, 15f);
        LinearLayout.LayoutParams callLp = new LinearLayout.LayoutParams(-2, -2);
        callLp.leftMargin = StudioTheme.dp(this, 8);
        callBtn.setOnClickListener(v -> openVoiceDialog());
        quickRow.addView(callBtn, callLp);
        wrap.addView(quickRow);

        return wrap;
    }

    private static String[][] getAndroidKidMissions(String kind) {
        if ("companion".equals(kind)) {
            return new String[][]{
                    {"💬", "聊聊今天趣事", "像好朋友一样随便唠唠", "嗨！今天发生了一件超有意思的事，我想跟你说说："},
                    {"🎲", "玩猜谜小游戏", "你出题我来猜，轻松解闷", "我们来玩一个有趣的猜谜或故事接龙游戏吧！你先出第一题！"},
                    {"🌈", "倾听小烦恼", "陪我聊天，一起想好办法", "我今天有点小郁闷，想找你聊聊天："},
                    {"✨", "讲个冷知识", "每天学一个超神奇的小知识", "给我讲一个连大人都很少知道的神奇科学冷知识吧！"}
            };
        }
        if ("companion2".equals(kind)) {
            return new String[][]{
                    {"💡", "三个神奇脑洞", "天马行空一起想超酷点子", "帮我围绕这个主题想 3 个超有创意的脑洞点子："},
                    {"🦸", "设计动漫主角", "定制超能力和酷炫外号", "帮我设计一个原创动漫主角，要有独特的超能力和一个小缺点："},
                    {"🧩", "脑筋急转弯", "连出三道好玩的急转弯", "出 3 道好玩的脑筋急转弯考考我吧，先别直接告诉我答案！"},
                    {"🏷️", "起个超酷名字", "给小队、角色或宠物起名", "帮我想 6 个又酷又好记的名字，用途是："}
            };
        }
        if ("writer".equals(kind)) {
            return new String[][]{
                    {"✍️", "作文好开头", "给出 3 种吸引人的精彩开头", "我想写一篇作文，帮我想 3 个吸引人的开头，主题是："},
                    {"🪄", "句子更生动", "帮我润色文字并讲清怎么改", "帮我把下面这段文字润色得更生动自然，顺便告诉我改了哪里："},
                    {"📝", "整理读书笔记", "提炼故事亮点和读后感悟", "帮我整理一份清晰的读书笔记提纲，我刚读的书是："},
                    {"💌", "写张暖心贺卡", "送给家人、老师或好朋友", "帮我写一段真诚又温暖的祝福卡片，送给："}
            };
        }
        if ("group".equals(kind)) {
            return new String[][]{
                    {"🎉", "轮流打个招呼", "看看群里各位小伙伴的绝活", "大家好！请群里的每位伙伴用一句话介绍一下自己最拿手的本领吧！"},
                    {"💡", "一起头脑风暴", "每人从不同角度出好点子", "大家一起来头脑风暴，每人给我想一个不同的创意："},
                    {"🎭", "太空小剧场", "群里小伙伴轮流接力演趣事", "我们来演一场搞笑的太空飞船小剧场吧，每个人按顺序接一句台词！"},
                    {"📋", "齐心完成目标", "群里伙伴互相配合出方案", "请大家齐心协力帮我搞定这个小目标："}
            };
        }
        return new String[][]{
                {"📚", "讲懂一道难题", "用有趣的生活例子一步步讲明白", "请用简单有趣的生活例子，一步步帮我讲懂这个问题："},
                {"🎨", "编太空冒险故事", "你开头我选剧情，像玩游戏一样", "请给我开一个超好玩的太空冒险故事开头，并在结尾给我 3 个选项让我决定下一步！"},
                {"🗓️", "排个好玩计划", "兼顾作业、运动和自由玩耍", "帮我做一个轻松又高效的周末计划表，留出写作业、运动和玩耍的时间："},
                {"🚀", "召唤全队帮忙", "多位小伙伴分工查资料写成品", "我有个超酷的想法，请总管叫上小队成员一起帮我出主意并分工实现："}
        };
    }

    private void showQuickGuideDialog() {
        final Dialog dlg = new Dialog(this);
        dlg.requestWindowFeature(Window.FEATURE_NO_TITLE);
        if (dlg.getWindow() != null) {
            dlg.getWindow().setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
        }
        int sw = getResources().getDisplayMetrics().widthPixels;
        int cardW = Math.min(sw - StudioTheme.dp(this, 28), StudioTheme.dp(this, 430));

        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setGravity(Gravity.CENTER_HORIZONTAL);
        int p = StudioTheme.dp(this, 20);
        card.setPadding(p, StudioTheme.dp(this, 18), p, StudioTheme.dp(this, 18));
        card.setBackground(StudioTheme.roundRect(this, StudioTheme.CARD_SLATE, StudioTheme.BORDER, 24f, 1.2f));

        SpatialCharacterCardView miniCard = new SpatialCharacterCardView(this, "pal", "小伴", "星穹伙伴", true);
        LinearLayout.LayoutParams mclp = new LinearLayout.LayoutParams(StudioTheme.dp(this, 108), StudioTheme.dp(this, 108));
        mclp.bottomMargin = StudioTheme.dp(this, 10);
        card.addView(miniCard, mclp);

        TextView head = new TextView(this);
        head.setText("🧭 30 秒学会玩「星穹小伴」");
        head.setTextColor(StudioTheme.TEXT_PRIMARY);
        head.setTypeface(Typeface.DEFAULT_BOLD);
        head.setTextSize(TypedValue.COMPLEX_UNIT_SP, 18f);
        head.setGravity(Gravity.CENTER);
        card.addView(head);

        String[][] steps = new String[][]{
                {"1️⃣ 点首页 3D 卡片直接开聊", "不用背命令！点卡片就能讲懂难题、编科幻冒险故事或排周末计划。"},
                {"2️⃣ 像手机一样给「小伴」打电话", "点右上角「📞 打电话」就能直接语音聊，收起还能后台继续聊。"},
                {"3️⃣ 大任务一键召唤「全队大合作」", "点「✨ 聊天方式 → 🚀 全队大合作」，小伙伴们会一起分工帮你搞定！"}
        };
        for (String[] s : steps) {
            LinearLayout sc = new LinearLayout(this);
            sc.setOrientation(LinearLayout.VERTICAL);
            sc.setPadding(StudioTheme.dp(this, 13), StudioTheme.dp(this, 10), StudioTheme.dp(this, 13), StudioTheme.dp(this, 10));
            sc.setBackground(StudioTheme.roundRect(this, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, 14f, 1f));
            StudioTheme.attachTilt3D(sc);
            TextView st1 = new TextView(this);
            st1.setText(s[0]);
            st1.setTextColor(StudioTheme.CELESTIAL);
            st1.setTypeface(Typeface.DEFAULT_BOLD);
            st1.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
            TextView st2 = new TextView(this);
            st2.setText(s[1]);
            st2.setTextColor(StudioTheme.TEXT_SECONDARY);
            st2.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.2f);
            st2.setPadding(0, StudioTheme.dp(this, 2), 0, 0);
            sc.addView(st1);
            sc.addView(st2);
            LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(-1, -2);
            slp.topMargin = StudioTheme.dp(this, 9);
            card.addView(sc, slp);
        }

        LinearLayout btns = new LinearLayout(this);
        btns.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams bRowLp = new LinearLayout.LayoutParams(-1, -2);
        bRowLp.topMargin = StudioTheme.dp(this, 14);

        TextView callNow = StudioTheme.pillButton(this, "📞 试试打电话",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 999f);
        callNow.setOnClickListener(v -> { dlg.dismiss(); openVoiceDialog(); });
        btns.addView(callNow);

        TextView okBtn = StudioTheme.nebulaButton(this, "🚀 我会了，开始玩！", 999f);
        LinearLayout.LayoutParams okLp = new LinearLayout.LayoutParams(-2, -2);
        okLp.leftMargin = StudioTheme.dp(this, 10);
        okBtn.setOnClickListener(v -> dlg.dismiss());
        btns.addView(okBtn, okLp);
        card.addView(btns, bRowLp);

        FrameLayout container = new FrameLayout(this);
        container.addView(card, new FrameLayout.LayoutParams(cardW, -2, Gravity.CENTER));
        dlg.setContentView(container);
        dlg.show();
    }

    private View buildEpochBanner(String label) {
        TextView tv = StudioTheme.makeBadge(this, label,
                StudioTheme.NEBULA_SOFT, StudioTheme.BORDER_SUBTLE, StudioTheme.CELESTIAL);
        tv.setGravity(Gravity.CENTER);
        LinearLayout wrap = new LinearLayout(this);
        wrap.setGravity(Gravity.CENTER);
        wrap.setPadding(0, StudioTheme.dp(this, 10), 0, StudioTheme.dp(this, 12));
        wrap.addView(tv);
        return wrap;
    }

    private View buildTurnView(final Models.RunData run, boolean bindLiveStream) {
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(-1, -2);
        blp.bottomMargin = StudioTheme.dp(this, 16);
        box.setLayoutParams(blp);

        // 1. 用户星云渐变气泡（含图片缩略图与文档芯片）
        LinearLayout userRow = new LinearLayout(this);
        userRow.setGravity(Gravity.END);
        LinearLayout userBubble = new LinearLayout(this);
        userBubble.setOrientation(LinearLayout.VERTICAL);
        userBubble.setBackground(StudioTheme.nebulaDrawable(this, 16f));
        int up = StudioTheme.dp(this, 13);
        userBubble.setPadding(up, StudioTheme.dp(this, 10), up, StudioTheme.dp(this, 10));
        if (!run.attachments.isEmpty()) {
            HorizontalScrollView attHs = new HorizontalScrollView(this);
            attHs.setHorizontalScrollBarEnabled(false);
            LinearLayout attWrap = new LinearLayout(this);
            attWrap.setOrientation(LinearLayout.HORIZONTAL);
            attWrap.setPadding(0, 0, 0, StudioTheme.dp(this, 7));
            for (final Models.AttachmentItem att : run.attachments) {
                if ("image".equals(att.kind) && !att.id.isEmpty()) {
                    final ImageView iv = new ImageView(this);
                    iv.setScaleType(ImageView.ScaleType.CENTER_CROP);
                    iv.setBackground(StudioTheme.roundRect(this, 0x44080C1B, 0x66FFFFFF, 11f, 1f));
                    iv.setClipToOutline(true);
                    iv.setOutlineProvider(new ViewOutlineProvider() {
                        @Override public void getOutline(View v, Outline outline) {
                            outline.setRoundRect(0, 0, v.getWidth(), v.getHeight(), StudioTheme.dp(ChatActivity.this, 11));
                        }
                    });
                    LinearLayout.LayoutParams ilp = new LinearLayout.LayoutParams(StudioTheme.dp(this, 142), StudioTheme.dp(this, 104));
                    ilp.rightMargin = StudioTheme.dp(this, 6);
                    Bitmap cached = attachmentBitmaps.get(att.id);
                    if (cached != null) iv.setImageBitmap(cached);
                    else loadAttachmentBitmap(att.id, iv);
                    iv.setOnClickListener(v -> {
                        Bitmap b = attachmentBitmaps.get(att.id);
                        if (b != null) showFullImageDialog(att.name, att.sizeLabel, b);
                    });
                    attWrap.addView(iv, ilp);
                } else {
                    TextView chip = new TextView(this);
                    chip.setText("📄 " + att.name + (att.sizeLabel.isEmpty() ? "" : " · " + att.sizeLabel));
                    chip.setTextColor(Color.WHITE);
                    chip.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
                    chip.setSingleLine(true);
                    chip.setEllipsize(TextUtils.TruncateAt.END);
                    chip.setMaxWidth(StudioTheme.dp(this, 220));
                    chip.setBackground(StudioTheme.roundRect(this, 0x38FFFFFF, 0x60FFFFFF, 10f, 1f));
                    chip.setPadding(StudioTheme.dp(this, 9), StudioTheme.dp(this, 5), StudioTheme.dp(this, 9), StudioTheme.dp(this, 5));
                    LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(-2, -2);
                    clp.rightMargin = StudioTheme.dp(this, 6);
                    attWrap.addView(chip, clp);
                }
            }
            attHs.addView(attWrap);
            userBubble.addView(attHs);
        }
        StudioTheme.renderMarkdown(this, userBubble, run.prompt, true, roleMap);

        LinearLayout.LayoutParams ulp = new LinearLayout.LayoutParams(-2, -2);
        ulp.leftMargin = StudioTheme.dp(this, 48);
        ulp.bottomMargin = StudioTheme.dp(this, 4);
        userRow.addView(userBubble, ulp);
        box.addView(userRow);

        // 用户气泡轻巧操作条（复制 / 编辑重发）
        LinearLayout userActs = new LinearLayout(this);
        userActs.setGravity(Gravity.END);
        LinearLayout.LayoutParams ualp = new LinearLayout.LayoutParams(-1, -2);
        ualp.bottomMargin = StudioTheme.dp(this, 8);
        userActs.addView(makeCopyMicroChip("📋 复制", run.prompt));
        if (run.prompt != null && !run.prompt.trim().isEmpty()) {
            TextView editBtn = makeMicroActionChip("✏️ 编辑重发", v -> {
                promptInput.setText(run.prompt);
                promptInput.setSelection(run.prompt.length());
                promptInput.requestFocus();
            });
            LinearLayout.LayoutParams elp = new LinearLayout.LayoutParams(-2, -2);
            elp.leftMargin = StudioTheme.dp(this, 6);
            userActs.addView(editBtn, elp);
        }
        box.addView(userActs, ualp);

        List<Models.EventItem> evs = run.normalizedEvents();

        // 2. 等待电脑上线深星金卡片
        if ("waiting_pc".equals(run.status)) {
            LinearLayout waitCard = new LinearLayout(this);
            waitCard.setOrientation(LinearLayout.VERTICAL);
            waitCard.setBackground(StudioTheme.roundRect(this, StudioTheme.WAITING_BG, StudioTheme.WAITING_BORDER, 15f, 1.2f));
            int wp = StudioTheme.dp(this, 15);
            waitCard.setPadding(wp, StudioTheme.dp(this, 12), wp, StudioTheme.dp(this, 12));

            TextView wt = new TextView(this);
            wt.setText("⏳ 等待电脑上线");
            wt.setTextColor(StudioTheme.WAITING_TEXT);
            wt.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f);
            wt.setTypeface(Typeface.DEFAULT_BOLD);
            waitCard.addView(wt);

            String reason = "此任务需要读取电脑本地文件、软件或本机登录账号，待电脑上线后执行。";
            for (Models.EventItem ev : evs) {
                if ("waiting_pc".equals(ev.phase) && !ev.text.isEmpty()) { reason = ev.text; break; }
            }
            TextView wb = new TextView(this);
            wb.setText(reason + "\n电脑恢复在线后将按原角色配置自动执行一次，无需重复发送。");
            wb.setTextColor(StudioTheme.TEXT_PRIMARY);
            wb.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.8f);
            wb.setPadding(0, StudioTheme.dp(this, 5), 0, 0);
            waitCard.addView(wb);
            box.addView(waitCard);
            return box;
        }

        // 3. 派单 / Swarm 小队协作链路条与专员交付卡
        boolean delegated = run.isDelegated();
        if (delegated) {
            LinearLayout tracker = new LinearLayout(this);
            tracker.setGravity(Gravity.CENTER_VERTICAL);
            tracker.setBackground(StudioTheme.roundRect(this, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, 12f, 1f));
            int tp = StudioTheme.dp(this, 10);
            tracker.setPadding(tp, StudioTheme.dp(this, 6), tp, StudioTheme.dp(this, 6));

            List<Models.TrackerStep> steps = Models.buildTrackerSteps(run, evs);
            StringBuilder sb = new StringBuilder("✦ ");
            for (int i = 0; i < steps.size(); i++) {
                if (i > 0) sb.append(" → ");
                Models.RoleItem sr = roleMap.get(steps.get(i).roleId);
                sb.append(sr != null ? sr.name : steps.get(i).roleId).append(" ").append(steps.get(i).stateLabel);
            }
            TextView trTv = new TextView(this);
            trTv.setText(sb.toString());
            trTv.setTextColor(StudioTheme.STARLIGHT_ROSE);
            trTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
            tracker.addView(trTv, new LinearLayout.LayoutParams(0, -2, 1f));

            LinearLayout.LayoutParams trLp = new LinearLayout.LayoutParams(-1, -2);
            trLp.bottomMargin = StudioTheme.dp(this, 8);
            box.addView(tracker, trLp);

            for (Models.EventItem ev : evs) {
                if (!"assign".equals(ev.phase) && !"work".equals(ev.phase) && !"revision".equals(ev.phase)) continue;
                boolean isAssign = "assign".equals(ev.phase);
                LinearLayout stepCard = new LinearLayout(this);
                stepCard.setOrientation(LinearLayout.VERTICAL);
                stepCard.setBackground(StudioTheme.roundRect(this,
                        isAssign ? StudioTheme.ASSIGN_BG : StudioTheme.WORK_BG,
                        isAssign ? StudioTheme.ASSIGN_BORDER : StudioTheme.WORK_BORDER, 14f, 1f));
                int sp = StudioTheme.dp(this, 12);
                stepCard.setPadding(sp, StudioTheme.dp(this, 9), sp, StudioTheme.dp(this, 9));

                Models.RoleItem er = roleMap.get(ev.role);
                TextView sh = new TextView(this);
                sh.setText((er != null ? er.name : ev.role) + " · " + (isAssign ? "派单" : "交付"));
                sh.setTextColor(isAssign ? StudioTheme.STARLIGHT_ROSE : StudioTheme.CELESTIAL);
                sh.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
                sh.setTypeface(Typeface.DEFAULT_BOLD);
                stepCard.addView(sh);

                String preview = ev.text.length() > 320 && !isAssign ? ev.text.substring(0, 320) + "…" : ev.text;
                LinearLayout stepBody = new LinearLayout(this);
                stepBody.setOrientation(LinearLayout.VERTICAL);
                StudioTheme.renderMarkdown(this, stepBody, preview, false, roleMap);
                stepCard.addView(stepBody);
                box.addView(stepCard, trLp);
            }
        }

        // 4. 群聊多位成员独立气泡卡片 vs 单人主回复卡片
        if ("group".equals(run.mode)) {
            List<String[]> groupBubbles = extractGroupSpeakerBubbles(run, evs);
            for (int gi = 0; gi < groupBubbles.size(); gi++) {
                String[] gb = groupBubbles.get(gi);
                String memberRoleId = gb[0];
                String memberName = gb[1];
                String memberBody = gb[2];
                boolean memberErr = "1".equals(gb[3]);
                boolean memberIsLive = gb.length > 4 && "1".equals(gb[4]);
                boolean memberIsPlaceholder = gb.length > 5 && "1".equals(gb[5]);

                Models.RoleItem memberRole = roleMap.get(memberRoleId);
                LinearLayout memberCard = new LinearLayout(this);
                memberCard.setOrientation(LinearLayout.VERTICAL);
                memberCard.setBackground(StudioTheme.roundRect(this,
                        memberErr ? StudioTheme.ERROR_BG : StudioTheme.CARD_SLATE,
                        memberErr ? StudioTheme.ERROR_BORDER : StudioTheme.BORDER, 16f, 1f));
                int rp = StudioTheme.dp(this, 14);
                memberCard.setPadding(rp, StudioTheme.dp(this, 11), rp, StudioTheme.dp(this, 11));

                LinearLayout meta = new LinearLayout(this);
                meta.setGravity(Gravity.CENTER_VERTICAL);
                AvatarView rav = new AvatarView(this).setRole(memberRole);
                LinearLayout.LayoutParams ralp = new LinearLayout.LayoutParams(StudioTheme.dp(this, 24), StudioTheme.dp(this, 24));
                ralp.rightMargin = StudioTheme.dp(this, 8);
                meta.addView(rav, ralp);

                TextView nameTv = new TextView(this);
                nameTv.setText(memberName);
                nameTv.setTextColor(StudioTheme.TEXT_SECONDARY);
                nameTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
                nameTv.setTypeface(Typeface.DEFAULT_BOLD);
                meta.addView(nameTv, new LinearLayout.LayoutParams(0, -2, 1f));

                Models.BadgeSpec spec = Models.executionBadge(run, memberRoleId);
                if (spec != null) {
                    boolean isSrv = "server".equals(spec.hostKind);
                    meta.addView(StudioTheme.makeBadge(this, spec.label,
                            isSrv ? StudioTheme.CELESTIAL_BG : StudioTheme.NEBULA_SOFT,
                            isSrv ? StudioTheme.CELESTIAL_BORDER : StudioTheme.NEBULA_BORDER,
                            isSrv ? StudioTheme.CELESTIAL : StudioTheme.TEXT_PRIMARY));
                }
                boolean bindGroupMemberStream = bindLiveStream && "running".equals(run.status)
                        && gi == groupBubbles.size() - 1 && memberIsLive;
                LinearLayout memberBodyHost = new LinearLayout(this);
                memberBodyHost.setOrientation(LinearLayout.VERTICAL);
                if (bindGroupMemberStream) {
                    TextView liveBadge = StudioTheme.makeBadge(this, "✦ 实时输出中",
                            StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL);
                    liveBadge.setVisibility(View.GONE);
                    meta.addView(liveBadge);
                    meta.setPadding(0, 0, 0, StudioTheme.dp(this, 6));
                    memberCard.addView(meta);

                    TextView streamTv = new TextView(this);
                    streamTv.setTextColor(StudioTheme.TEXT_SECONDARY);
                    streamTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f);
                    streamTv.setLineSpacing(StudioTheme.dp(this, 4), 1.0f);
                    streamTv.setText("✦ 正在思考与输入…");
                    memberBodyHost.addView(streamTv);
                    memberCard.addView(memberBodyHost);

                    stopActiveTypewriter();
                    streamRunId = run.id;
                    streamMode = "group";
                    streamGroupRoleId = memberRoleId;
                    streamGroupSpokenCount = countGroupSpokenEvents(evs);
                    streamCardLayout = memberCard;
                    streamBodyHost = memberBodyHost;
                    streamTextView = streamTv;
                    streamLiveBadge = liveBadge;
                    streamTargetText = memberIsPlaceholder ? "" : memberBody;
                    streamShownLen = 0;
                    streamCharBudget = 0.0;
                    streamFinalizing = false;
                    streamPendingFinalRun = null;
                    if (!streamTargetText.isEmpty()) scheduleTypewriter();
                } else {
                    meta.setPadding(0, 0, 0, StudioTheme.dp(this, 6));
                    memberCard.addView(meta);
                    StudioTheme.renderMarkdown(this, memberBodyHost, memberBody, false, roleMap);
                    memberCard.addView(memberBodyHost);
                }

                if (!"running".equals(run.status) && memberBody != null && !memberBody.trim().isEmpty()) {
                    LinearLayout mActs = new LinearLayout(this);
                    mActs.setPadding(0, StudioTheme.dp(this, 8), 0, 0);
                    mActs.addView(makeCopyMicroChip("📋 复制", memberBody));
                    if (gi == groupBubbles.size() - 1) {
                        TextView rg = makeMicroActionChip("🔄 重答本轮", v -> regenerateRun(run));
                        LinearLayout.LayoutParams rglp = new LinearLayout.LayoutParams(-2, -2);
                        rglp.leftMargin = StudioTheme.dp(this, 6);
                        mActs.addView(rg, rglp);
                    }
                    memberCard.addView(mActs);
                }

                LinearLayout.LayoutParams mclp = new LinearLayout.LayoutParams(-1, -2);
                if (gi < groupBubbles.size() - 1) {
                    mclp.bottomMargin = StudioTheme.dp(this, 9);
                }
                box.addView(memberCard, mclp);
            }
        } else {
            String primaryRoleId = run.roles.isEmpty() ? "lead" : run.roles.get(0);
            Models.RoleItem primaryRole = roleMap.get(primaryRoleId);
            LinearLayout replyCard = new LinearLayout(this);
            replyCard.setOrientation(LinearLayout.VERTICAL);
            boolean hasErr = !run.error.isEmpty();
            replyCard.setBackground(StudioTheme.roundRect(this,
                    hasErr ? StudioTheme.ERROR_BG : StudioTheme.CARD_SLATE,
                    hasErr ? StudioTheme.ERROR_BORDER : StudioTheme.BORDER, 16f, 1f));
            int rp = StudioTheme.dp(this, 14);
            replyCard.setPadding(rp, StudioTheme.dp(this, 11), rp, StudioTheme.dp(this, 11));

            LinearLayout meta = new LinearLayout(this);
            meta.setGravity(Gravity.CENTER_VERTICAL);
            AvatarView rav = new AvatarView(this).setRole(primaryRole);
            LinearLayout.LayoutParams ralp = new LinearLayout.LayoutParams(StudioTheme.dp(this, 24), StudioTheme.dp(this, 24));
            ralp.rightMargin = StudioTheme.dp(this, 8);
            meta.addView(rav, ralp);

            TextView nameTv = new TextView(this);
            nameTv.setText(primaryRole != null ? primaryRole.name : primaryRoleId);
            nameTv.setTextColor(StudioTheme.TEXT_SECONDARY);
            nameTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
            nameTv.setTypeface(Typeface.DEFAULT_BOLD);
            meta.addView(nameTv, new LinearLayout.LayoutParams(0, -2, 1f));

            Models.BadgeSpec spec = Models.executionBadge(run, primaryRoleId);
            if (spec != null) {
                boolean isSrv = "server".equals(spec.hostKind);
                meta.addView(StudioTheme.makeBadge(this, spec.label,
                        isSrv ? StudioTheme.CELESTIAL_BG : StudioTheme.NEBULA_SOFT,
                        isSrv ? StudioTheme.CELESTIAL_BORDER : StudioTheme.NEBULA_BORDER,
                        isSrv ? StudioTheme.CELESTIAL : StudioTheme.TEXT_PRIMARY));
            }
            boolean hasGroupCreated = false;
            for (Models.EventItem ev : evs) {
                if ("group_created".equals(ev.phase)) { hasGroupCreated = true; break; }
            }
            boolean isJustSentFastDone = ("done".equals(run.status) || "partial".equals(run.status))
                    && justSentRunId != null && justSentRunId.equals(run.id)
                    && run.result != null && !run.result.trim().isEmpty();
            boolean canBindSingleStream = bindLiveStream
                    && !delegated && !hasErr && run.approval == null && !hasGroupCreated
                    && (("running".equals(run.status) && (run.result == null || run.result.isEmpty())) || isJustSentFastDone);

            LinearLayout replyBodyHost = new LinearLayout(this);
            replyBodyHost.setOrientation(LinearLayout.VERTICAL);

            if (canBindSingleStream) {
                if (run.id.equals(justSentRunId)) justSentRunId = null;
                TextView liveBadge = StudioTheme.makeBadge(this, "✦ 实时输出中",
                        StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL);
                liveBadge.setVisibility(View.GONE);
                meta.addView(liveBadge);
                meta.setPadding(0, 0, 0, StudioTheme.dp(this, 6));
                replyCard.addView(meta);

                TextView streamTv = new TextView(this);
                streamTv.setTextColor(StudioTheme.TEXT_SECONDARY);
                streamTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f);
                streamTv.setLineSpacing(StudioTheme.dp(this, 4), 1.0f);
                streamTv.setText("✦ 正在星穹轨道中推演与处理…");
                replyBodyHost.addView(streamTv);
                replyCard.addView(replyBodyHost);

                stopActiveTypewriter();
                streamRunId = run.id;
                streamMode = "single";
                streamCardLayout = replyCard;
                streamBodyHost = replyBodyHost;
                streamTextView = streamTv;
                streamLiveBadge = liveBadge;
                streamShownLen = 0;
                streamCharBudget = 0.0;
                if (isJustSentFastDone) {
                    streamTargetText = run.result;
                    streamFinalizing = true;
                    streamPendingFinalRun = run;
                } else {
                    streamTargetText = extractSingleLiveText(run);
                    streamFinalizing = false;
                    streamPendingFinalRun = null;
                }
                if (!streamTargetText.isEmpty()) scheduleTypewriter();
            } else {
                String body = hasErr ? run.error : run.result;
                boolean isLiveStreaming = false;
                if ("running".equals(run.status) && body.isEmpty()) {
                    String liveTxt = extractSingleLiveText(run);
                    if (!liveTxt.trim().isEmpty()) {
                        body = liveTxt;
                        isLiveStreaming = true;
                    } else {
                        body = "✦ 正在星穹轨道中推演与处理…";
                    }
                }
                if (isLiveStreaming) {
                    meta.addView(StudioTheme.makeBadge(this, "✦ 实时输出中",
                            StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL));
                }
                meta.setPadding(0, 0, 0, StudioTheme.dp(this, 6));
                replyCard.addView(meta);
                attachThinkingCollapse(replyCard, run, primaryRoleId);
                StudioTheme.renderMarkdown(this, replyBodyHost, isLiveStreaming ? body + " ▍" : body, false, roleMap);
                attachRunImageArtifacts(replyBodyHost, run);
                replyCard.addView(replyBodyHost);

                // 回复气泡操作条：复制回复 / 重新回答
                if (!"running".equals(run.status) && body != null && !body.trim().isEmpty()) {
                    LinearLayout rActs = new LinearLayout(this);
                    rActs.setPadding(0, StudioTheme.dp(this, 8), 0, 0);
                    rActs.addView(makeCopyMicroChip("📋 复制回复", body));
                    if (run.prompt != null && !run.prompt.trim().isEmpty()) {
                        TextView regen = makeMicroActionChip("🔄 重新回答", v -> regenerateRun(run));
                        LinearLayout.LayoutParams rglp = new LinearLayout.LayoutParams(-2, -2);
                        rglp.leftMargin = StudioTheme.dp(this, 6);
                        rActs.addView(regen, rglp);
                    }
                    replyCard.addView(rActs);
                }

                // 查看交付成稿 / 进入新建群聊按钮
                if (delegated && ("done".equals(run.status) || "partial".equals(run.status))) {
                    TextView cta = StudioTheme.pillButton(this, "查看交付成稿 →",
                            StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 14f);
                    LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(-2, -2);
                    clp.topMargin = StudioTheme.dp(this, 8);
                    cta.setOnClickListener(v -> sideDrawer.openDetails(run, true, true));
                    replyCard.addView(cta, clp);
                }
                for (Models.EventItem ev : evs) {
                    if ("group_created".equals(ev.phase)) {
                        try {
                            JSONObject gSpec = new JSONObject(ev.text);
                            final String gid = gSpec.optString("id", "");
                            String gTitle = gSpec.optString("name", "新群聊");
                            if (!gid.isEmpty()) {
                                TextView gBtn = StudioTheme.nebulaButton(this, "进入「" + gTitle + "」群聊 →", 14f);
                                LinearLayout.LayoutParams glp = new LinearLayout.LayoutParams(-2, -2);
                                glp.topMargin = StudioTheme.dp(this, 8);
                                gBtn.setOnClickListener(v -> openConversation("group:" + gid, "main", true));
                                replyCard.addView(gBtn, glp);
                            }
                        } catch (Exception ignored) {}
                    }
                }
            }
            box.addView(replyCard);
        }

        // 5. 本机工具单次审批卡片
        if (run.approval != null) {
            final Models.ApprovalItem ap = run.approval;
            LinearLayout apCard = new LinearLayout(this);
            apCard.setOrientation(LinearLayout.VERTICAL);
            apCard.setBackground(StudioTheme.roundRect(this, StudioTheme.WAITING_BG, StudioTheme.WAITING_BORDER, 14f, 1.2f));
            int apPad = StudioTheme.dp(this, 14);
            apCard.setPadding(apPad, StudioTheme.dp(this, 11), apPad, StudioTheme.dp(this, 11));
            LinearLayout.LayoutParams aplp = new LinearLayout.LayoutParams(-1, -2);
            aplp.topMargin = StudioTheme.dp(this, 8);

            TextView at = new TextView(this);
            at.setText("🔒 待批准本机操作：" + ap.label + " (" + ap.target + ")");
            at.setTextColor(StudioTheme.WAITING_TEXT);
            at.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
            at.setTypeface(Typeface.DEFAULT_BOLD);
            apCard.addView(at);

            if (!ap.detail.isEmpty()) {
                TextView ad = new TextView(this);
                ad.setText(ap.detail);
                ad.setTextColor(StudioTheme.TEXT_SECONDARY);
                ad.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
                ad.setPadding(0, StudioTheme.dp(this, 4), 0, StudioTheme.dp(this, 8));
                apCard.addView(ad);
            }

            LinearLayout btns = new LinearLayout(this);
            btns.setGravity(Gravity.END);
            TextView denyB = StudioTheme.pillButton(this, "拒绝",
                    StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 14f);
            denyB.setOnClickListener(v -> submitApprovalDecision(run.id, ap.id, false, false));
            btns.addView(denyB);

            TextView allowAllB = StudioTheme.pillButton(this, "⚡ 本次全放行",
                    StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 14f);
            LinearLayout.LayoutParams aallp = new LinearLayout.LayoutParams(-2, -2);
            aallp.leftMargin = StudioTheme.dp(this, 6);
            allowAllB.setOnClickListener(v -> submitApprovalDecision(run.id, ap.id, true, true));
            btns.addView(allowAllB, aallp);

            TextView allowB = StudioTheme.nebulaButton(this, "批准一次", 14f);
            LinearLayout.LayoutParams allp = new LinearLayout.LayoutParams(-2, -2);
            allp.leftMargin = StudioTheme.dp(this, 6);
            allowB.setOnClickListener(v -> submitApprovalDecision(run.id, ap.id, true, false));
            btns.addView(allowB, allp);
            apCard.addView(btns);
            box.addView(apCard, aplp);
        }
        return box;
    }

    private List<String[]> extractGroupSpeakerBubbles(Models.RunData run, List<Models.EventItem> evs) {
        List<String[]> out = new ArrayList<>();
        Set<String> hasGroupReply = new HashSet<>();
        for (Models.EventItem ev : evs) {
            if ("group".equals(ev.phase) && ev.text != null && !ev.text.trim().isEmpty()) {
                hasGroupReply.add(ev.role);
            }
        }

        Set<String> spoken = new HashSet<>();
        for (Models.EventItem ev : evs) {
            String er = ev.role != null ? ev.role : "";
            String ep = ev.phase != null ? ev.phase : "";
            String et = ev.text != null ? ev.text.trim() : "";
            if (er.isEmpty() || "user".equals(er) || et.isEmpty()) continue;

            if ("group".equals(ep)) {
                Models.RoleItem r = roleMap.get(er);
                out.add(new String[]{er, r != null ? r.name : er, et, "0"});
                spoken.add(er);
            } else if (("error".equals(ep) || "verification_required".equals(ep))
                    && !hasGroupReply.contains(er) && !spoken.contains(er)) {
                Models.RoleItem r = roleMap.get(er);
                out.add(new String[]{er, r != null ? r.name : er, et, "1"});
                spoken.add(er);
            }
        }

        if (out.isEmpty() && run.result != null && !run.result.trim().isEmpty()) {
            String normalized = run.result.replace("\r\n", "\n").trim();
            if (normalized.startsWith("## ")) {
                String[] parts = normalized.split("(?:^|\\n\\n)##\\s+");
                int idx = 0;
                for (String chunk : parts) {
                    if (chunk == null || chunk.trim().isEmpty()) continue;
                    int nl = chunk.indexOf('\n');
                    String heading = (nl >= 0 ? chunk.substring(0, nl) : chunk).trim();
                    String body = (nl >= 0 ? chunk.substring(nl + 1) : "").trim();
                    if (body.isEmpty()) continue;

                    String matchedId = "";
                    for (Models.RoleItem cand : roles) {
                        if (cand.name.equalsIgnoreCase(heading) || cand.id.equalsIgnoreCase(heading)) {
                            matchedId = cand.id;
                            break;
                        }
                    }
                    if (matchedId.isEmpty()) {
                        matchedId = idx < run.roles.size() ? run.roles.get(idx) : "lead";
                    }
                    Models.RoleItem r = roleMap.get(matchedId);
                    out.add(new String[]{matchedId, r != null ? r.name : heading, body, "0"});
                    spoken.add(matchedId);
                    idx++;
                }
            } else {
                String rid = run.roles.isEmpty() ? "lead" : run.roles.get(0);
                Models.RoleItem r = roleMap.get(rid);
                out.add(new String[]{rid, r != null ? r.name : rid, normalized, "0"});
                spoken.add(rid);
            }
        }

        if ("running".equals(run.status)) {
            boolean addedLive = false;
            if (!run.live.isEmpty()) {
                Map<String, StringBuilder> liveMap = new LinkedHashMap<>();
                for (Models.LiveItem li : run.live) {
                    if (li.role == null || li.role.isEmpty() || spoken.contains(li.role) || li.text == null || li.text.isEmpty()) continue;
                    StringBuilder sb = liveMap.get(li.role);
                    if (sb == null) {
                        sb = new StringBuilder();
                        liveMap.put(li.role, sb);
                    }
                    sb.append(li.text);
                }
                for (Map.Entry<String, StringBuilder> e : liveMap.entrySet()) {
                    Models.RoleItem r = roleMap.get(e.getKey());
                    out.add(new String[]{e.getKey(), r != null ? r.name : e.getKey(), e.getValue().toString(), "0", "1", "0"});
                    spoken.add(e.getKey());
                    addedLive = true;
                }
            }
            if (!addedLive) {
                String nextRole = "";
                for (int i = evs.size() - 1; i >= 0; i--) {
                    Models.EventItem ev = evs.get(i);
                    if ("active".equals(ev.phase) && !spoken.contains(ev.role)) {
                        nextRole = ev.role;
                        break;
                    }
                }
                if (nextRole.isEmpty()) {
                    for (String rId : run.roles) {
                        if (!spoken.contains(rId)) { nextRole = rId; break; }
                    }
                }
                if (!nextRole.isEmpty()) {
                    Models.RoleItem r = roleMap.get(nextRole);
                    out.add(new String[]{nextRole, r != null ? r.name : nextRole, "✦ 正在思考与输入…", "0", "1", "1"});
                }
            }
        }

        if (out.isEmpty() && !run.error.isEmpty()) {
            String rid = run.roles.isEmpty() ? "lead" : run.roles.get(0);
            Models.RoleItem r = roleMap.get(rid);
            out.add(new String[]{rid, r != null ? r.name : rid, run.error, "1"});
        }
        return out;
    }

    // =========================================================================
    // 5. 发送消息、会话动作与权限回调实现
    // =========================================================================
    private void submitCurrentMessage() {
        String text = promptInput.getText().toString().trim();
        if (text.isEmpty() && pendingAttachments.isEmpty()) return;
        showNotice("");

        if (currentRoom.startsWith("group:") && !selectedMentions.isEmpty() && !text.isEmpty() && !text.contains("@")) {
            StringBuilder prefix = new StringBuilder();
            for (String m : selectedMentions) prefix.append("@").append(m).append(" ");
            text = prefix.toString() + text;
        }

        final String finalPrompt = text;
        final List<String> sendAttIds = new ArrayList<>();
        for (PendingAttachment pa : pendingAttachments) sendAttIds.add(pa.id);
        final String mode = currentRoom.startsWith("group:") ? "group"
                : ("role:lead".equals(currentRoom) ? activeMode : "chat");
        final String roleId = currentRoom.startsWith("role:")
                ? ("dispatch".equals(mode) ? dispatchRole : currentRoom.substring(5))
                : "lead";
        Models.GroupItem activeGrp = currentRoom.startsWith("group:") ? findGroup(currentRoom.substring(6)) : null;
        final String prevId = Models.findPreviousTurn(
                conversationRuns, mode, currentRoom, currentSession, currentEpoch,
                "configured", localOnly, allowCloudTools, roleId, finalPrompt, activeGrp, roleMap);
        final String reqId = "req_" + UUID.randomUUID().toString().replace("-", "");

        boolean sessLocalOnly = false;
        for (Models.SessionItem s : currentSessions) {
            if (s.id.equals(currentSession)) { sessLocalOnly = s.localOnly; break; }
        }
        final boolean strictPcOnly = localOnly || sessLocalOnly;

        sendBtn.setEnabled(false);
        sendBtn.setAlpha(0.45f);
        final int gen = generation;

        jobs.execute(() -> {
            try {
                JSONObject payload = new JSONObject()
                        .put("request_id", reqId)
                        .put("mode", mode)
                        .put("room", currentRoom)
                        .put("role", roleId)
                        .put("session", currentSession)
                        .put("epoch", currentEpoch)
                        .put("runtime", "configured")
                        .put("local", localOnly)
                        .put("allow_cloud_tools", allowCloudTools || computerUseEnabled)
                        .put("allow_workspace_edits", allowEdits || computerUseEnabled)
                        .put("web_search", webSearchEnabled && !localOnly)
                        .put("computer_use", computerUseEnabled)
                        .put("lead_routing", "role:lead".equals(currentRoom) && "chat".equals(mode))
                        .put("prompt", finalPrompt);
                if (!sendAttIds.isEmpty()) {
                    JSONArray attArr = new JSONArray();
                    for (String aid : sendAttIds) attArr.put(aid);
                    payload.put("attachments", attArr);
                }
                if (prevId != null && !prevId.isEmpty() && ("chat".equals(mode) || "group".equals(mode))) {
                    payload.put("previous", prevId);
                }

                // Never transmit localOnly / local_only session prompts to the cloud relay server when PC is unreachable!
                JSONObject started = strictPcOnly
                        ? link.requestPcOnly("/api/runs", payload)
                        : link.request("/api/runs", payload, true);
                String runId = started.optString("id", "");
                JSONObject full = strictPcOnly
                        ? link.requestPcOnly("/api/run?id=" + android.net.Uri.encode(runId), null)
                        : link.request("/api/run?id=" + android.net.Uri.encode(runId), null, true);
                final Models.RunData created = new Models.RunData(full);

                main.post(() -> {
                    if (gen != generation) return;
                    if (streamFinalizing && streamRunId != null) finalizeActiveStreamCardInPlace();
                    promptInput.setText("");
                    pendingAttachments.clear();
                    renderPendingAttachments();
                    drafts.remove(currentRoom + "::" + currentSession);
                    justSentRunId = created.id;
                    conversationRuns.add(created);
                    currentRun = created;
                    renderMessagesStream(false);
                    updateSendState();
                    main.removeCallbacks(livePoller);
                    main.postDelayed(livePoller, 150L);
                });
            } catch (Exception e) {
                main.post(() -> {
                    if (gen == generation) {
                        showNotice(reason(e));
                        updateSendState();
                    }
                });
            }
        });
    }

    private TextView makeMicroActionChip(String label, View.OnClickListener onClick) {
        TextView btn = StudioTheme.pillButton(this, label, 0x99101836, 0x38DCEBFF, StudioTheme.TEXT_MUTED, 9f);
        btn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.2f);
        btn.setPadding(StudioTheme.dp(this, 8), StudioTheme.dp(this, 3), StudioTheme.dp(this, 8), StudioTheme.dp(this, 3));
        btn.setOnClickListener(onClick);
        return btn;
    }

    private TextView makeCopyMicroChip(final String label, final String textToCopy) {
        final TextView btn = StudioTheme.pillButton(this, label, 0x99101836, 0x38DCEBFF, StudioTheme.TEXT_MUTED, 9f);
        btn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.2f);
        btn.setPadding(StudioTheme.dp(this, 8), StudioTheme.dp(this, 3), StudioTheme.dp(this, 8), StudioTheme.dp(this, 3));
        btn.setOnClickListener(v -> {
            android.content.ClipboardManager cm = (android.content.ClipboardManager) getSystemService(CLIPBOARD_SERVICE);
            if (cm != null) {
                cm.setPrimaryClip(android.content.ClipData.newPlainText("starry_copy", textToCopy == null ? "" : textToCopy));
            }
            btn.setText("✓ 已复制");
            btn.setTextColor(StudioTheme.CELESTIAL);
            main.postDelayed(() -> {
                btn.setText(label);
                btn.setTextColor(StudioTheme.TEXT_MUTED);
            }, 1500L);
        });
        return btn;
    }

    private void regenerateRun(final Models.RunData srcRun) {
        if (link == null || srcRun == null || srcRun.prompt == null || srcRun.prompt.trim().isEmpty()) return;
        if (currentRun != null && "running".equals(currentRun.status)) {
            showNotice("当前回复正在进行中，稍等片刻再重新回答哦。");
            return;
        }
        showNotice("");
        final String mode = srcRun.mode != null && !srcRun.mode.isEmpty() ? srcRun.mode : "chat";
        final String roleId = !srcRun.roles.isEmpty() ? srcRun.roles.get(0)
                : (currentRoom.startsWith("role:") ? currentRoom.substring(5) : "lead");
        final String reqId = "req_" + UUID.randomUUID().toString().replace("-", "");
        final int gen = generation;

        boolean sessLocalOnly = false;
        for (Models.SessionItem s : currentSessions) {
            if (s.id.equals(currentSession)) { sessLocalOnly = s.localOnly; break; }
        }
        final boolean strictPcOnly = localOnly || sessLocalOnly;

        jobs.execute(() -> {
            try {
                JSONObject payload = new JSONObject()
                        .put("request_id", reqId)
                        .put("mode", mode)
                        .put("room", currentRoom)
                        .put("role", roleId)
                        .put("session", currentSession)
                        .put("epoch", currentEpoch)
                        .put("runtime", srcRun.runtime != null && !srcRun.runtime.isEmpty() ? srcRun.runtime : "configured")
                        .put("local", localOnly)
                        .put("allow_cloud_tools", allowCloudTools || computerUseEnabled)
                        .put("allow_workspace_edits", allowEdits || computerUseEnabled)
                        .put("web_search", webSearchEnabled && !localOnly)
                        .put("computer_use", computerUseEnabled)
                        .put("lead_routing", "role:lead".equals(currentRoom) && "chat".equals(mode))
                        .put("prompt", srcRun.prompt);
                if (!srcRun.attachments.isEmpty()) {
                    JSONArray attArr = new JSONArray();
                    for (Models.AttachmentItem a : srcRun.attachments) {
                        if (!a.id.isEmpty()) attArr.put(a.id);
                    }
                    if (attArr.length() > 0) payload.put("attachments", attArr);
                }
                if (srcRun.previous != null && !srcRun.previous.isEmpty() && ("chat".equals(mode) || "group".equals(mode))) {
                    payload.put("previous", srcRun.previous);
                }
                JSONObject started = strictPcOnly
                        ? link.requestPcOnly("/api/runs", payload)
                        : link.request("/api/runs", payload, true);
                String runId = started.optString("id", "");
                JSONObject full = strictPcOnly
                        ? link.requestPcOnly("/api/run?id=" + Uri.encode(runId), null)
                        : link.request("/api/run?id=" + Uri.encode(runId), null, true);
                final Models.RunData created = new Models.RunData(full);
                main.post(() -> {
                    if (gen != generation) return;
                    if (streamFinalizing && streamRunId != null) finalizeActiveStreamCardInPlace();
                    justSentRunId = created.id;
                    conversationRuns.add(created);
                    currentRun = created;
                    renderMessagesStream(false);
                    updateSendState();
                    main.removeCallbacks(livePoller);
                    main.postDelayed(livePoller, 150L);
                });
            } catch (Exception e) {
                main.post(() -> {
                    if (gen == generation) showNotice(reason(e));
                });
            }
        });
    }

    private void performSessionAction(final String action) {
        final int gen = generation;
        jobs.execute(() -> {
            try {
                JSONObject res = link.request("/api/sessions", new JSONObject()
                        .put("action", action)
                        .put("room", currentRoom)
                        .put("session", currentSession)
                        .put("epoch", currentEpoch), true);
                final String nextSess = res.optString("session", currentSession);
                main.post(() -> {
                    if (gen == generation) openConversation(currentRoom, nextSess, true);
                });
            } catch (Exception e) {
                main.post(() -> { if (gen == generation) showNotice(reason(e)); });
            }
        });
    }

    private void submitApprovalDecision(final String runId, final String appId, final boolean allow, final boolean approveAll) {
        jobs.execute(() -> {
            try {
                link.request("/api/approval", new JSONObject()
                        .put("run", runId)
                        .put("id", appId)
                        .put("allow", allow)
                        .put("approve_all", approveAll), true);
                main.post(this::pollLiveState);
            } catch (Exception e) {
                main.post(() -> showNotice(reason(e)));
            }
        });
    }

    private void showModeSelectorDialog() {
        final String[] modes = new String[]{"chat", "dispatch", "swarm"};
        String[] labels = new String[]{
                "由总管理解我的话（聊天或顺口派活）",
                "指定一个人接单（直接派给选定专员）",
                "让全队一起协作（多人并行拆解与验收）"
        };
        new AlertDialog.Builder(this, android.R.style.Theme_Material_Dialog_Alert)
                .setTitle("选择协作方式")
                .setItems(labels, (d, which) -> {
                    activeMode = modes[which];
                    updateHeaderAndComposerUi();
                })
                .show();
    }

    private void showDispatchRecipientDialog() {
        final List<Models.RoleItem> choices = new ArrayList<>();
        List<String> names = new ArrayList<>();
        for (Models.RoleItem r : roles) {
            if (!"lead".equals(r.id)) {
                choices.add(r);
                names.add(r.name + " · " + r.description);
            }
        }
        if (choices.isEmpty()) return;
        new AlertDialog.Builder(this, android.R.style.Theme_Material_Dialog_Alert)
                .setTitle("派给哪位专员？")
                .setItems(names.toArray(new String[0]), (d, which) -> {
                    dispatchRole = choices.get(which).id;
                    updateHeaderAndComposerUi();
                })
                .show();
    }

    private void confirmAndDeleteSession(final String targetSession, final Dialog pickerToClose) {
        Models.SessionItem targetObj = null;
        for (Models.SessionItem s : currentSessions) {
            if (s.id.equals(targetSession)) { targetObj = s; break; }
        }
        boolean nonEmpty = (targetObj != null && targetObj.hasMessages)
                || (targetSession.equals(currentSession) && !conversationRuns.isEmpty());
        if (!nonEmpty) {
            deleteSessionById(targetSession, pickerToClose);
            return;
        }
        String title = targetObj != null ? targetObj.title : "此会话";
        new AlertDialog.Builder(this, android.R.style.Theme_Material_Dialog_Alert)
                .setTitle("确认删除会话")
                .setMessage("确定要删除会话「" + title + "」及其全部聊天记录吗？\n删除后无法恢复；若曾同步至接力服务器，云端副本也将一并清除。")
                .setNegativeButton("取消", null)
                .setPositiveButton("确认删除", (d, w) -> deleteSessionById(targetSession, pickerToClose))
                .show();
    }

    private void deleteSessionById(final String targetSession, final Dialog pickerToClose) {
        final int gen = generation;
        final boolean deletingCurrent = targetSession.equals(currentSession);
        jobs.execute(() -> {
            try {
                JSONObject res = link.request("/api/sessions", new JSONObject()
                        .put("action", "delete")
                        .put("room", currentRoom)
                        .put("session", targetSession), true);
                final String nextSess = res.optString("session", "main");
                main.post(() -> {
                    if (gen != generation) return;
                    drafts.remove(currentRoom + "::" + targetSession);
                    if (pickerToClose != null && pickerToClose.isShowing()) {
                        pickerToClose.dismiss();
                    }
                    openConversation(currentRoom, deletingCurrent ? nextSess : currentSession, true);
                });
            } catch (Exception e) {
                main.post(() -> { if (gen == generation) showNotice(reason(e)); });
            }
        });
    }

    private void showSessionPickerPopup() {
        if (currentSessions.isEmpty()) return;
        final Dialog dlg = new Dialog(this);
        dlg.requestWindowFeature(Window.FEATURE_NO_TITLE);
        if (dlg.getWindow() != null) {
            dlg.getWindow().setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
        }

        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        int pad = StudioTheme.dp(this, 18);
        card.setPadding(pad, pad, pad, pad);
        card.setBackground(StudioTheme.roundRect(this, StudioTheme.CARD_SLATE, StudioTheme.BORDER, 20f, 1.2f));

        TextView title = new TextView(this);
        title.setText("切换或删除会话");
        title.setTextColor(StudioTheme.TEXT_PRIMARY);
        title.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16.5f);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        title.setPadding(0, 0, 0, StudioTheme.dp(this, 10));
        card.addView(title);

        ScrollView sv = new ScrollView(this);
        LinearLayout list = new LinearLayout(this);
        list.setOrientation(LinearLayout.VERTICAL);

        int total = currentSessions.size();
        for (int i = 0; i < total; i++) {
            final Models.SessionItem s = currentSessions.get(i);
            final boolean selected = s.id.equals(currentSession);
            String label = (total - i) + " · " + (s.localOnly ? "🔒 仅本地 · " : "") + s.title;

            LinearLayout row = new LinearLayout(this);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            int rp = StudioTheme.dp(this, 11);
            row.setPadding(rp, StudioTheme.dp(this, 9), rp, StudioTheme.dp(this, 9));
            row.setBackground(StudioTheme.roundRect(this,
                    selected ? StudioTheme.NEBULA_SOFT : StudioTheme.PANEL_SECONDARY,
                    selected ? StudioTheme.NEBULA_BORDER : StudioTheme.BORDER_SUBTLE, 12f, 1f));

            TextView tv = new TextView(this);
            tv.setText(label);
            tv.setTextColor(StudioTheme.TEXT_PRIMARY);
            tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.8f);
            if (selected) tv.setTypeface(Typeface.DEFAULT_BOLD);
            tv.setOnClickListener(v -> {
                dlg.dismiss();
                if (!selected) openConversation(currentRoom, s.id, true);
            });
            row.addView(tv, new LinearLayout.LayoutParams(0, -2, 1f));

            TextView delBtn = StudioTheme.pillButton(this, "✕ 删除",
                    StudioTheme.ERROR_BG, StudioTheme.ERROR_BORDER, StudioTheme.ERROR_TEXT, 11f);
            LinearLayout.LayoutParams dlp = new LinearLayout.LayoutParams(-2, -2);
            dlp.leftMargin = StudioTheme.dp(this, 8);
            delBtn.setOnClickListener(v -> confirmAndDeleteSession(s.id, dlg));
            row.addView(delBtn, dlp);

            LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(-1, -2);
            rlp.bottomMargin = StudioTheme.dp(this, 7);
            list.addView(row, rlp);
        }
        sv.addView(list);
        card.addView(sv, new LinearLayout.LayoutParams(
                Math.min(getResources().getDisplayMetrics().widthPixels - StudioTheme.dp(this, 48), StudioTheme.dp(this, 420)),
                ViewGroup.LayoutParams.WRAP_CONTENT));
        dlg.setContentView(card);
        dlg.show();
    }

    private void openVoiceDialog() {
        if (voiceDialog == null) return;
        voiceDialog.show();
    }

    private void toggleMobileSidebar(boolean open) {
        if (isWideTablet || sidebarContainer == null || sidebarScrim == null) return;
        StudioTheme.slideHorizontal(sidebarContainer, sidebarScrim, open, -StudioTheme.dp(this, 300));
    }

    private void updateWebSearchBtnStyle() {
        if (webSearchBtn == null) return;
        boolean on = webSearchEnabled && !localOnly;
        webSearchBtn.setText(on ? "🌐 联网开" : "🌐 联网");
        webSearchBtn.setBackground(StudioTheme.roundRect(this,
                on ? StudioTheme.CELESTIAL_BG : StudioTheme.PANEL_SECONDARY,
                on ? StudioTheme.CELESTIAL_BORDER : StudioTheme.BORDER_SUBTLE, 14f, 1f));
        webSearchBtn.setTextColor(on ? StudioTheme.CELESTIAL : StudioTheme.TEXT_SECONDARY);
    }

    private void updateComputerUseBtnStyle() {
        if (computerUseBtn == null) return;
        computerUseBtn.setText(computerUseEnabled ? "🖥️ 操控开" : "🖥️ 操控");
        computerUseBtn.setBackground(computerUseEnabled
                ? StudioTheme.nebulaDrawable(this, 14f)
                : StudioTheme.roundRect(this, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, 14f, 1f));
        computerUseBtn.setTextColor(computerUseEnabled ? StudioTheme.BUBBLE_TEXT : StudioTheme.TEXT_SECONDARY);
    }

    private void updateSendState() {
        if (sendBtn == null || promptInput == null) return;
        boolean busy = currentRun != null && "running".equals(currentRun.status);
        boolean ok = !busy && (!promptInput.getText().toString().trim().isEmpty() || !pendingAttachments.isEmpty());
        sendBtn.setEnabled(ok);
        sendBtn.setAlpha(ok ? 1.0f : 0.45f);
    }

    // =========================================================================
    // 5.5 多模态图片 / 拍照 / 文档上传与气泡预览
    // =========================================================================
    private void showAttachmentPickerDialog() {
        if (pendingAttachments.size() >= 4) {
            showNotice("每次最多同时附带 4 张图片或文档哦。");
            return;
        }
        String[] options = new String[]{"🖼 选择相册图片", "📷 拍张照片", "📄 选择文档或代码文件"};
        new AlertDialog.Builder(this)
                .setTitle("添加图片或文件发给小伴")
                .setItems(options, (dialog, which) -> {
                    try {
                        if (which == 0) {
                            Intent i = new Intent(Intent.ACTION_GET_CONTENT);
                            i.setType("image/*");
                            i.addCategory(Intent.CATEGORY_OPENABLE);
                            startActivityForResult(Intent.createChooser(i, "选择图片"), REQ_PICK_IMAGE);
                        } else if (which == 1) {
                            Intent i = new Intent(MediaStore.ACTION_IMAGE_CAPTURE);
                            startActivityForResult(i, REQ_CAPTURE_PHOTO);
                        } else {
                            Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT);
                            i.addCategory(Intent.CATEGORY_OPENABLE);
                            i.setType("*/*");
                            startActivityForResult(i, REQ_PICK_FILE);
                        }
                    } catch (Exception e) {
                        Toast.makeText(this, "当前设备无法打开系统选择器。", Toast.LENGTH_SHORT).show();
                    }
                }).show();
    }

    private void renderPendingAttachments() {
        if (attachmentsRow == null || attachmentsScroll == null) return;
        attachmentsRow.removeAllViews();
        if (pendingAttachments.isEmpty()) {
            attachmentsScroll.setVisibility(View.GONE);
            return;
        }
        attachmentsScroll.setVisibility(View.VISIBLE);
        for (int i = 0; i < pendingAttachments.size(); i++) {
            final PendingAttachment pa = pendingAttachments.get(i);
            if ("image".equals(pa.kind) && pa.thumb != null) {
                FrameLayout box = new FrameLayout(this);
                int sz = StudioTheme.dp(this, 56);
                LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(sz, sz);
                blp.rightMargin = StudioTheme.dp(this, 8);

                ImageView iv = new ImageView(this);
                iv.setImageBitmap(pa.thumb);
                iv.setScaleType(ImageView.ScaleType.CENTER_CROP);
                iv.setClipToOutline(true);
                iv.setOutlineProvider(new ViewOutlineProvider() {
                    @Override public void getOutline(View v, Outline outline) {
                        outline.setRoundRect(0, 0, v.getWidth(), v.getHeight(), StudioTheme.dp(ChatActivity.this, 10));
                    }
                });
                iv.setOnClickListener(v -> showFullImageDialog(pa.name, pa.sizeLabel, pa.thumb));
                box.addView(iv, new FrameLayout.LayoutParams(-1, -1));

                TextView rm = new TextView(this);
                rm.setText("×");
                rm.setTextColor(Color.WHITE);
                rm.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
                rm.setGravity(Gravity.CENTER);
                rm.setBackground(StudioTheme.roundRect(this, 0xCC0D142E, 0x77FFFFFF, 10f, 1f));
                FrameLayout.LayoutParams rlp = new FrameLayout.LayoutParams(StudioTheme.dp(this, 20), StudioTheme.dp(this, 20), Gravity.TOP | Gravity.END);
                rlp.setMargins(0, StudioTheme.dp(this, 2), StudioTheme.dp(this, 2), 0);
                rm.setOnClickListener(v -> {
                    pendingAttachments.remove(pa);
                    renderPendingAttachments();
                    updateSendState();
                });
                box.addView(rm, rlp);
                attachmentsRow.addView(box, blp);
            } else {
                LinearLayout chip = new LinearLayout(this);
                chip.setGravity(Gravity.CENTER_VERTICAL);
                chip.setBackground(StudioTheme.roundRect(this, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, 12f, 1f));
                chip.setPadding(StudioTheme.dp(this, 10), StudioTheme.dp(this, 5), StudioTheme.dp(this, 8), StudioTheme.dp(this, 5));
                TextView tv = new TextView(this);
                tv.setText("📄 " + pa.name + (pa.sizeLabel.isEmpty() ? "" : " · " + pa.sizeLabel));
                tv.setTextColor(StudioTheme.TEXT_PRIMARY);
                tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
                tv.setSingleLine(true);
                tv.setMaxWidth(StudioTheme.dp(this, 180));
                tv.setEllipsize(TextUtils.TruncateAt.END);
                chip.addView(tv);

                TextView rm = new TextView(this);
                rm.setText(" ×");
                rm.setTextColor(StudioTheme.TEXT_SECONDARY);
                rm.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f);
                rm.setOnClickListener(v -> {
                    pendingAttachments.remove(pa);
                    renderPendingAttachments();
                    updateSendState();
                });
                chip.addView(rm);

                LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(-2, -2);
                clp.rightMargin = StudioTheme.dp(this, 8);
                attachmentsRow.addView(chip, clp);
            }
        }
    }

    private void uploadUriAttachment(final Uri uri, final boolean asImage) {
        if (uri == null || link == null) return;
        showNotice("正在准备附件…");
        final int gen = generation;
        jobs.execute(() -> {
            try {
                String name = queryDisplayName(uri, asImage ? "photo.jpg" : "document.txt");
                String mime = getContentResolver().getType(uri);
                byte[] raw;
                Bitmap previewBmp = null;
                if (asImage || (mime != null && mime.startsWith("image/"))) {
                    byte[] orig = readUriBytes(uri, 12_000_000);
                    Bitmap decoded = BitmapFactory.decodeByteArray(orig, 0, orig.length);
                    if (decoded == null) throw new IOException("图片无法解码，请换一张试试。");
                    Bitmap scaled = scaleDownBitmap(decoded, 1600);
                    ByteArrayOutputStream bos = new ByteArrayOutputStream();
                    scaled.compress(Bitmap.CompressFormat.JPEG, 88, bos);
                    raw = bos.toByteArray();
                    previewBmp = scaled;
                    mime = "image/jpeg";
                    if (!name.toLowerCase(Locale.US).endsWith(".jpg") && !name.toLowerCase(Locale.US).endsWith(".jpeg")) {
                        name = name.replaceFirst("\\.[^.]+$", "") + ".jpg";
                    }
                } else {
                    raw = readUriBytes(uri, 7_500_000);
                    if (mime == null) mime = "application/octet-stream";
                }
                uploadRawAttachmentBytes(name, mime, raw, previewBmp, gen);
            } catch (Exception e) {
                main.post(() -> {
                    if (gen == generation) showNotice(reason(e));
                });
            }
        });
    }

    private void uploadBitmapAttachment(final Bitmap bmp) {
        if (bmp == null || link == null) return;
        showNotice("正在上传照片…");
        final int gen = generation;
        jobs.execute(() -> {
            try {
                Bitmap scaled = scaleDownBitmap(bmp, 1600);
                ByteArrayOutputStream bos = new ByteArrayOutputStream();
                scaled.compress(Bitmap.CompressFormat.JPEG, 90, bos);
                String name = "拍照-" + (System.currentTimeMillis() % 100000) + ".jpg";
                uploadRawAttachmentBytes(name, "image/jpeg", bos.toByteArray(), scaled, gen);
            } catch (Exception e) {
                main.post(() -> {
                    if (gen == generation) showNotice(reason(e));
                });
            }
        });
    }

    private void uploadRawAttachmentBytes(String name, String mime, byte[] raw, Bitmap previewBmp, final int gen) throws Exception {
        JSONObject payload = new JSONObject()
                .put("name", name)
                .put("mime", mime)
                .put("data_b64", Base64.encodeToString(raw, Base64.NO_WRAP));
        JSONObject meta = link.request("/api/attachments", payload, true);
        final String id = meta.optString("id", "");
        final String savedName = meta.optString("name", name);
        final String kind = meta.optString("kind", "text");
        final String sizeLabel = meta.optString("size_label", "");
        final String note = meta.optString("note", "");
        final Bitmap finalThumb = previewBmp;
        main.post(() -> {
            if (gen != generation) return;
            showNotice(note);
            if (finalThumb != null && !id.isEmpty()) attachmentBitmaps.put(id, finalThumb);
            pendingAttachments.add(new PendingAttachment(id, savedName, kind, sizeLabel, finalThumb));
            renderPendingAttachments();
            updateSendState();
        });
    }

    private void loadAttachmentBitmap(final String attId, final ImageView target) {
        if (link == null || attId == null || attId.isEmpty()) return;
        jobs.execute(() -> {
            try {
                JSONObject res = link.request("/api/attachment?id=" + Uri.encode(attId), null, true);
                String b64 = res.optString("data_b64", "");
                if (b64.isEmpty()) return;
                byte[] bytes = Base64.decode(b64, Base64.DEFAULT);
                final Bitmap bmp = BitmapFactory.decodeByteArray(bytes, 0, bytes.length);
                if (bmp != null) {
                    main.post(() -> {
                        attachmentBitmaps.put(attId, bmp);
                        target.setImageBitmap(bmp);
                    });
                }
            } catch (Exception ignored) {}
        });
    }

    private void showCloudBrowserPromptDialog() {
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        int p = StudioTheme.dp(this, 16);
        body.setPadding(p, StudioTheme.dp(this, 12), p, StudioTheme.dp(this, 8));

        TextView hint = new TextView(this);
        hint.setText("输入要在云电脑 Chrome 打开的网址（留空直接截取当前浏览器页面）：");
        hint.setTextColor(StudioTheme.TEXT_SECONDARY);
        hint.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        hint.setPadding(0, 0, 0, StudioTheme.dp(this, 8));
        body.addView(hint);

        final EditText urlInput = new EditText(this);
        urlInput.setHint("https://www.baidu.com");
        urlInput.setHintTextColor(StudioTheme.TEXT_MUTED);
        urlInput.setTextColor(StudioTheme.TEXT_PRIMARY);
        urlInput.setSingleLine(true);
        urlInput.setBackground(StudioTheme.roundRect(this, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, 10f, 1f));
        urlInput.setPadding(StudioTheme.dp(this, 12), StudioTheme.dp(this, 9), StudioTheme.dp(this, 12), StudioTheme.dp(this, 9));
        body.addView(urlInput);

        new AlertDialog.Builder(this)
                .setTitle("🌐 云电脑真实 Chrome 浏览器")
                .setView(body)
                .setPositiveButton("实时打开并触控", (d, w) -> {
                    String u = urlInput.getText().toString().trim();
                    CloudWorkstationDialogs.openLiveCloudDesktop(this, link, jobs, main, true, u.isEmpty() ? null : u);
                })
                .setNeutralButton("发到对话截图", (d, w) -> {
                    String u = urlInput.getText().toString().trim();
                    promptInput.setText(u.isEmpty() ? "/browser" : ("/browser " + u));
                    submitCurrentMessage();
                })
                .setNegativeButton("取消", null)
                .show();
    }

    private void attachThinkingCollapse(LinearLayout parent, Models.RunData run, String roleId) {
        if (run == null || run.events == null) return;
        StringBuilder sb = new StringBuilder();
        int totalMs = 0;
        for (Models.EventItem ev : run.events) {
            if (!"thought".equals(ev.phase)) continue;
            if (roleId != null && !roleId.isEmpty() && ev.role != null && !ev.role.isEmpty()
                    && !roleId.equalsIgnoreCase(ev.role)) {
                continue;
            }
            String raw = ev.text == null ? "" : ev.text.trim();
            if (raw.isEmpty()) continue;
            if (raw.startsWith("{")) {
                try {
                    JSONObject o = new JSONObject(raw);
                    String t = o.optString("text", "").trim();
                    totalMs += Math.max(0, o.optInt("ms", 0));
                    if (!t.isEmpty()) {
                        if (sb.length() > 0) sb.append("\n\n");
                        sb.append(t);
                    }
                    continue;
                } catch (Exception ignored) {}
            }
            if (sb.length() > 0) sb.append("\n\n");
            sb.append(raw);
        }
        if (sb.length() == 0) return;
        final String thought = sb.toString();
        String dur = totalMs >= 200 ? String.format(Locale.US, " · %.1fs", totalMs / 1000.0) : "";
        final String collapsedLabel = "▸ 思考过程" + dur + " · " + thought.length() + " 字";
        final String expandedLabel = "▾ 收起思考" + dur + " · " + thought.length() + " 字";

        LinearLayout wrap = new LinearLayout(this);
        wrap.setOrientation(LinearLayout.VERTICAL);
        LinearLayout.LayoutParams wlp = new LinearLayout.LayoutParams(-1, -2);
        wlp.bottomMargin = StudioTheme.dp(this, 8);

        final TextView toggle = StudioTheme.pillButton(this, collapsedLabel,
                0xA0101218, 0xFF232734, StudioTheme.TEXT_MUTED, 8f);
        toggle.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        wrap.addView(toggle, new LinearLayout.LayoutParams(-2, -2));

        final TextView bodyTv = new TextView(this);
        bodyTv.setText(thought);
        bodyTv.setTextColor(0xFF94A3B8);
        bodyTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.2f);
        bodyTv.setLineSpacing(StudioTheme.dp(this, 3), 1.0f);
        bodyTv.setBackground(StudioTheme.roundRect(this, 0xCC0C0E14, 0xFF2A2F3F, 8f, 1f));
        int bp = StudioTheme.dp(this, 10);
        bodyTv.setPadding(bp, StudioTheme.dp(this, 8), bp, StudioTheme.dp(this, 8));
        bodyTv.setVisibility(View.GONE);
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(-1, -2);
        blp.topMargin = StudioTheme.dp(this, 6);
        wrap.addView(bodyTv, blp);

        toggle.setOnClickListener(v -> {
            boolean open = bodyTv.getVisibility() != View.VISIBLE;
            bodyTv.setVisibility(open ? View.VISIBLE : View.GONE);
            toggle.setText(open ? expandedLabel : collapsedLabel);
        });
        parent.addView(wrap, wlp);
    }

    private void attachRunImageArtifacts(LinearLayout parent, Models.RunData run) {
        if (run == null || run.artifacts == null || run.artifacts.isEmpty() || link == null) return;
        for (final String name : run.artifacts) {
            String low = name == null ? "" : name.toLowerCase(Locale.US);
            if (!(low.endsWith(".png") || low.endsWith(".jpg") || low.endsWith(".jpeg") || low.endsWith(".webp"))) {
                continue;
            }
            LinearLayout card = new LinearLayout(this);
            card.setOrientation(LinearLayout.VERTICAL);
            card.setBackground(StudioTheme.roundRect(this, 0xCC0D1017, 0xFF282E3F, 12f, 1f));
            int pad = StudioTheme.dp(this, 6);
            card.setPadding(pad, pad, pad, pad);
            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(-1, -2);
            clp.topMargin = StudioTheme.dp(this, 8);

            final TextView cap = new TextView(this);
            cap.setText("🖼️ " + name + "（点击放大查看高清图）");
            cap.setTextColor(StudioTheme.TEXT_MUTED);
            cap.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.2f);
            cap.setPadding(StudioTheme.dp(this, 4), 0, StudioTheme.dp(this, 4), StudioTheme.dp(this, 5));
            card.addView(cap);

            final ImageView iv = new ImageView(this);
            iv.setAdjustViewBounds(true);
            iv.setScaleType(ImageView.ScaleType.FIT_CENTER);
            iv.setMaxHeight(StudioTheme.dp(this, 320));
            iv.setMinimumHeight(StudioTheme.dp(this, 120));
            iv.setBackgroundColor(0xFF0A0C12);
            card.addView(iv, new LinearLayout.LayoutParams(-1, -2));
            parent.addView(card, clp);

            final String cacheKey = run.id + "/" + name;
            Bitmap cached = artifactBitmapCache.get(cacheKey);
            if (cached != null) {
                iv.setImageBitmap(cached);
                iv.setOnClickListener(v -> showFullImageDialog(name, "云电脑实拍截图", cached));
                continue;
            }

            final int gen = generation;
            final String runIdCopy = run.id;
            jobs.execute(() -> {
                try {
                    String q = "/api/artifact?id=" + java.net.URLEncoder.encode(runIdCopy, "UTF-8")
                            + "&name=" + java.net.URLEncoder.encode(name, "UTF-8");
                    JSONObject res = link.request(q, null, true);
                    String b64 = res.optString("base64", "");
                    if (b64.isEmpty()) return;
                    byte[] raw = Base64.decode(b64, Base64.DEFAULT);
                    final Bitmap bmp = BitmapFactory.decodeByteArray(raw, 0, raw.length);
                    if (bmp == null) return;
                    main.post(() -> {
                        if (gen != generation) return;
                        artifactBitmapCache.put(cacheKey, bmp);
                        iv.setImageBitmap(bmp);
                        iv.setOnClickListener(v -> showFullImageDialog(name, "云电脑实拍截图", bmp));
                    });
                } catch (Exception ignored) {}
            });
        }
    }

    private void showFullImageDialog(String title, String sizeLabel, Bitmap bmp) {
        Dialog dlg = new Dialog(this, android.R.style.Theme_Black_NoTitleBar_Fullscreen);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(0xF2080C1B);
        int pad = StudioTheme.dp(this, 14);
        root.setPadding(pad, pad, pad, pad);

        LinearLayout bar = new LinearLayout(this);
        bar.setGravity(Gravity.CENTER_VERTICAL);
        TextView tv = new TextView(this);
        tv.setText(title + (sizeLabel == null || sizeLabel.isEmpty() ? "" : " · " + sizeLabel));
        tv.setTextColor(Color.WHITE);
        tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f);
        tv.setSingleLine(true);
        tv.setEllipsize(TextUtils.TruncateAt.END);
        bar.addView(tv, new LinearLayout.LayoutParams(0, -2, 1f));

        TextView close = StudioTheme.pillButton(this, "关闭", StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, Color.WHITE, 14f);
        close.setOnClickListener(v -> dlg.dismiss());
        bar.addView(close);
        root.addView(bar);

        ImageView iv = new ImageView(this);
        iv.setImageBitmap(bmp);
        iv.setScaleType(ImageView.ScaleType.FIT_CENTER);
        iv.setOnClickListener(v -> dlg.dismiss());
        root.addView(iv, new LinearLayout.LayoutParams(-1, 0, 1f));
        dlg.setContentView(root);
        dlg.show();
    }

    private String queryDisplayName(Uri uri, String fallback) {
        try (Cursor c = getContentResolver().query(uri, new String[]{OpenableColumns.DISPLAY_NAME}, null, null, null)) {
            if (c != null && c.moveToFirst()) {
                String n = c.getString(0);
                if (n != null && !n.trim().isEmpty()) return n.trim();
            }
        } catch (Exception ignored) {}
        String seg = uri.getLastPathSegment();
        return seg != null && !seg.trim().isEmpty() ? seg.substring(seg.lastIndexOf('/') + 1) : fallback;
    }

    private byte[] readUriBytes(Uri uri, int maxBytes) throws IOException {
        try (InputStream in = getContentResolver().openInputStream(uri)) {
            if (in == null) throw new IOException("无法读取所选文件。");
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[16384];
            int total = 0;
            int n;
            while ((n = in.read(buf)) > 0) {
                total += n;
                if (total > maxBytes) throw new IOException("文件超过 7.5 MB 上限，请换一个小一点的文件。");
                out.write(buf, 0, n);
            }
            return out.toByteArray();
        }
    }

    private static Bitmap scaleDownBitmap(Bitmap src, int maxDim) {
        int w = src.getWidth(), h = src.getHeight();
        if (w <= maxDim && h <= maxDim) return src;
        float ratio = Math.min((float) maxDim / w, (float) maxDim / h);
        return Bitmap.createScaledBitmap(src, Math.max(1, Math.round(w * ratio)), Math.max(1, Math.round(h * ratio)), true);
    }

    private void rememberDraft() {
        if (promptInput == null) return;
        String key = currentRoom + "::" + currentSession;
        String txt = promptInput.getText().toString();
        if (txt.isEmpty()) drafts.remove(key);
        else drafts.put(key, txt);
    }

    private void restoreDraft() {
        if (promptInput == null) return;
        String saved = drafts.get(currentRoom + "::" + currentSession);
        promptInput.setText(saved != null ? saved : "");
        promptInput.setSelection(promptInput.getText().length());
    }

    private void showNotice(String msg) {
        if (noticeBanner == null) return;
        if (msg == null || msg.trim().isEmpty()) {
            noticeBanner.setVisibility(View.GONE);
        } else {
            noticeBanner.setText(msg);
            noticeBanner.setVisibility(View.VISIBLE);
        }
    }

    private Models.GroupItem findGroup(String id) {
        for (Models.GroupItem g : groups) if (g.id.equals(id)) return g;
        return null;
    }

    private String roomDisplayName(String room) {
        if (room.startsWith("role:")) {
            Models.RoleItem r = roleMap.get(room.substring(5));
            return r != null ? r.name : room.substring(5);
        }
        if (room.startsWith("group:")) {
            Models.GroupItem g = findGroup(room.substring(6));
            return g != null ? g.name : "群聊";
        }
        return room;
    }

    private String latestSnippetForRoom(String room, String fallback) {
        for (Models.RunData r : recentRuns) {
            if (room.equals(r.room)) {
                if (!r.lastMessage.isEmpty()) return r.lastMessage;
                if (!r.snippet.isEmpty()) return r.snippet;
                if (!r.prompt.isEmpty()) return r.prompt;
            }
        }
        return fallback;
    }

    // =========================================================================
    // HostCallbacks & WorkspaceSideDrawer.Host 接口实现
    // =========================================================================
    @Override public Link link() { return link; }
    @Override public ExecutorService executor() { return jobs; }
    @Override public Handler mainHandler() { return main; }
    @Override public List<Models.RoleItem> roles() { return roles; }
    @Override public Map<String, Models.RoleItem> roleMap() { return roleMap; }
    @Override public Models.RunData currentRun() { return currentRun; }
    @Override public List<Models.RunData> activeRuns() { return activeRuns; }
    @Override public List<Models.RunData> recentRuns() { return recentRuns; }

    @Override
    public List<String> activeParticipantIds() {
        if (currentRoom.startsWith("group:")) {
            Models.GroupItem g = findGroup(currentRoom.substring(6));
            return g != null ? new ArrayList<>(g.members) : Collections.singletonList("lead");
        }
        String rid = currentRoom.startsWith("role:") ? currentRoom.substring(5) : "lead";
        if ("lead".equals(rid) && "dispatch".equals(activeMode)) {
            return Collections.singletonList(dispatchRole);
        }
        return Collections.singletonList(rid);
    }

    @Override public List<String> currentParticipantIds() { return activeParticipantIds(); }

    @Override
    public void onRoleTuningUpdated(String roleId, String model, Object thinking) {
        Models.RoleItem r = roleMap.get(roleId);
        if (r != null) {
            r.model = model;
            r.thinking = thinking;
        }
        updateHeaderAndComposerUi();
    }

    @Override
    public void onGroupSaved(Models.GroupItem group, boolean isEdit) {
        boolean replaced = false;
        for (int i = 0; i < groups.size(); i++) {
            if (groups.get(i).id.equals(group.id)) {
                groups.set(i, group);
                replaced = true;
                break;
            }
        }
        if (!replaced) groups.add(group);
        directoryTab = "groups";
        updateDirectoryTabStyle();
        openConversation("group:" + group.id, isEdit ? currentSession : "main", true);
    }

    @Override
    public void onAskLeadBuildTeam(String groupName) {
        openConversation("role:lead", currentSession, true);
        String hint = groupName != null && !groupName.isEmpty()
                ? "请为「" + groupName + "」挑合适的成员建一个群："
                : "请按我的目标挑合适的成员建一个群：";
        promptInput.setText(hint);
        promptInput.setSelection(promptInput.getText().length());
    }

    @Override
    public void onServerModelSaved() {
        refreshSettingsQuietly();
    }

    @Override
    public void onAccessChanged(boolean nextLocal, boolean nextCloud, boolean nextEdits) {
        this.localOnly = nextLocal;
        this.allowCloudTools = nextCloud;
        this.allowEdits = nextEdits;
        updateWebSearchBtnStyle();
        updateHeaderAndComposerUi();
    }

    @Override
    public void onSelectTaskRun(String runId) {
        for (Models.RunData r : recentRuns) {
            if (r.id.equals(runId) && !r.room.isEmpty()) {
                sideDrawer.close();
                openConversation(r.room, r.session, true);
                return;
            }
        }
    }

    @Override
    public void requestSaveDocument(String fileName, String mimeType, byte[] bytes) {
        if (pendingDownloadBytes != null) return;
        Intent intent = new Intent(Intent.ACTION_CREATE_DOCUMENT);
        intent.addCategory(Intent.CATEGORY_OPENABLE);
        intent.setType(mimeType != null ? mimeType : "text/markdown");
        intent.putExtra(Intent.EXTRA_TITLE, fileName);
        try {
            pendingDownloadBytes = bytes;
            startActivityForResult(intent, REQ_SAVE_DOC);
        } catch (Exception e) {
            pendingDownloadBytes = null;
            Toast.makeText(this, "当前设备不支持系统文件保存器。", Toast.LENGTH_LONG).show();
        }
    }

    @Override
    public void onDrawerModeChanged(String mode) {
        if (navTasksIcon != null) navTasksIcon.setActive(WorkspaceSideDrawer.MODE_INBOX.equals(mode));
        if (navChatIcon != null) navChatIcon.setActive(WorkspaceSideDrawer.MODE_NONE.equals(mode));
    }

    @Override
    public String reason(Exception e) {
        String msg = e != null ? e.getMessage() : null;
        return msg != null && msg.matches(".*[\\u3400-\\u9fff].*")
                ? msg
                : "连接暂不可用，请检查电脑地址、Wi-Fi 或接力服务器配置。";
    }

    @Override
    protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if (request == REQ_PICK_IMAGE && result == RESULT_OK && data != null && data.getData() != null) {
            uploadUriAttachment(data.getData(), true);
            return;
        }
        if (request == REQ_PICK_FILE && result == RESULT_OK && data != null && data.getData() != null) {
            uploadUriAttachment(data.getData(), false);
            return;
        }
        if (request == REQ_CAPTURE_PHOTO && result == RESULT_OK && data != null) {
            if (data.getData() != null) {
                uploadUriAttachment(data.getData(), true);
            } else if (data.getExtras() != null && data.getExtras().get("data") instanceof Bitmap) {
                uploadBitmapAttachment((Bitmap) data.getExtras().get("data"));
            }
            return;
        }
        if (request != REQ_SAVE_DOC) return;
        final byte[] bytes = pendingDownloadBytes;
        pendingDownloadBytes = null;
        if (result == RESULT_OK && data != null && data.getData() != null && bytes != null) {
            jobs.execute(() -> {
                try (OutputStream out = getContentResolver().openOutputStream(data.getData())) {
                    if (out != null) out.write(bytes);
                    main.post(() -> Toast.makeText(this, "成稿已保存 ✓", Toast.LENGTH_SHORT).show());
                } catch (Exception e) {
                    main.post(() -> Toast.makeText(this, "文件保存失败。", Toast.LENGTH_LONG).show());
                }
            });
        }
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == VoiceCallDialog.REQ_RECORD_AUDIO && voiceDialog != null) {
            boolean ok = grantResults.length > 0 && grantResults[0] == PackageManager.PERMISSION_GRANTED;
            voiceDialog.onMicPermissionResult(ok);
        }
    }

    @Override
    protected void onStop() {
        // Keep active background voice calls running when user switches out to check other apps; hang up only on explicit hangup or Activity destroy.
        super.onStop();
    }

    @Override
    public void onBackPressed() {
        if (!inChatScreen) {
            if (link != null) openNativeWorkspace();
            else super.onBackPressed();
            return;
        }
        if (hudSheet != null && hudSheet.isOpen()) { hudSheet.close(); return; }
        if (sideDrawer != null && sideDrawer.isOpen()) { sideDrawer.close(); return; }
        if (!isWideTablet && sidebarContainer != null && sidebarContainer.getVisibility() == View.VISIBLE) {
            toggleMobileSidebar(false);
            return;
        }
        moveTaskToBack(true);
    }

    @Override
    protected void onDestroy() {
        ++generation;
        main.removeCallbacks(livePoller);
        stopActiveTypewriter();
        if (voiceDialog != null) voiceDialog.dismissAndHangUp();
        jobs.shutdownNow();
        super.onDestroy();
    }

    private static final class SimpleWatcher implements TextWatcher {
        private final Runnable callback;
        SimpleWatcher(Runnable callback) { this.callback = callback; }
        @Override public void beforeTextChanged(CharSequence s, int start, int count, int after) {}
        @Override public void onTextChanged(CharSequence s, int start, int before, int count) {}
        @Override public void afterTextChanged(Editable s) { callback.run(); }
    }
}
