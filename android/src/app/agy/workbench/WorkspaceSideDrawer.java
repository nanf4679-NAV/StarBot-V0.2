package app.agy.workbench;

import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.net.Uri;
import android.os.Handler;
import android.util.Base64;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import org.json.JSONObject;

/**
 * 右侧丝滑滑出面板控制器（支持「参与成员 / 交付成稿」详情面板与「任务看板」面板）。
 * 采用 translationX + 半透明深空遮罩渐显滑入滑出，零生硬闪现。
 */
final class WorkspaceSideDrawer {
    static final String MODE_NONE = "";
    static final String MODE_DETAILS = "details";
    static final String MODE_INBOX = "inbox";

    interface Host {
        Link link();
        ExecutorService executor();
        Handler mainHandler();
        Map<String, Models.RoleItem> roleMap();
        List<String> currentParticipantIds();
        Models.RunData currentRun();
        List<Models.RunData> activeRuns();
        List<Models.RunData> recentRuns();
        void onSelectTaskRun(String runId);
        void requestSaveDocument(String fileName, String mimeType, byte[] bytes);
        void onDrawerModeChanged(String mode);
        String reason(Exception e);
    }

    private final Context ctx;
    private final Host host;
    private final View scrim;
    private final FrameLayout panelRoot;

    // Details 视图
    private final LinearLayout detailsContainer;
    private final TextView tabMembersBtn;
    private final TextView tabResultBtn;
    private final LinearLayout membersList;
    private final LinearLayout resultBox;
    private final LinearLayout artifactChipsRow;
    private final LinearLayout resultActionRow;
    private final TextView copyBtn;
    private final LinearLayout deliverableMarkdownBox;
    private final TextView emptyResultTv;

    // 附件文件预览区
    private final LinearLayout filePreviewBox;
    private final TextView fileNameTv;
    private final ImageView fileImageView;
    private final TextView fileTextView;

    // Inbox 任务看板视图
    private final LinearLayout inboxContainer;
    private final TextView inboxSummaryTv;
    private final LinearLayout inboxList;

    private String drawerMode = MODE_NONE;
    private boolean showingResultTab = false;
    private Models.RunData pinnedDetailRun = null;
    private JSONObject activeArtifactFile = null;
    private int artifactLoadSeq = 0;

    WorkspaceSideDrawer(Context ctx, Host host, View scrim) {
        this.ctx = ctx;
        this.host = host;
        this.scrim = scrim;

        panelRoot = new FrameLayout(ctx);
        panelRoot.setVisibility(View.GONE);
        panelRoot.setClickable(true);
        panelRoot.setBackground(StudioTheme.roundRect(ctx, StudioTheme.SIDEBAR_BG, StudioTheme.SIDEBAR_DIVIDER, 0f, 0f));

        // 左侧竖向分割线
        View leftBorder = new View(ctx);
        leftBorder.setBackgroundColor(StudioTheme.SIDEBAR_DIVIDER);

        FrameLayout contentWrap = new FrameLayout(ctx);
        detailsContainer = buildDetailsView();
        inboxContainer = buildInboxView();
        contentWrap.addView(detailsContainer, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        contentWrap.addView(inboxContainer, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        panelRoot.addView(contentWrap, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        panelRoot.addView(leftBorder, new FrameLayout.LayoutParams(
                Math.max(1, StudioTheme.dp(ctx, 1)), ViewGroup.LayoutParams.MATCH_PARENT, Gravity.START));

        // 初始化成员字段引用由 buildDetailsView 完成
        tabMembersBtn = (TextView) detailsContainer.findViewWithTag("tab_members");
        tabResultBtn = (TextView) detailsContainer.findViewWithTag("tab_result");
        membersList = (LinearLayout) detailsContainer.findViewWithTag("members_list");
        resultBox = (LinearLayout) detailsContainer.findViewWithTag("result_box");
        artifactChipsRow = (LinearLayout) detailsContainer.findViewWithTag("artifact_chips");
        resultActionRow = (LinearLayout) detailsContainer.findViewWithTag("result_actions");
        copyBtn = (TextView) detailsContainer.findViewWithTag("copy_btn");
        deliverableMarkdownBox = (LinearLayout) detailsContainer.findViewWithTag("deliverable_md");
        emptyResultTv = (TextView) detailsContainer.findViewWithTag("empty_result");
        filePreviewBox = (LinearLayout) detailsContainer.findViewWithTag("file_preview_box");
        fileNameTv = (TextView) detailsContainer.findViewWithTag("file_name_tv");
        fileImageView = (ImageView) detailsContainer.findViewWithTag("file_img");
        fileTextView = (TextView) detailsContainer.findViewWithTag("file_txt");

        inboxSummaryTv = (TextView) inboxContainer.findViewWithTag("inbox_summary");
        inboxList = (LinearLayout) inboxContainer.findViewWithTag("inbox_list");

        if (this.scrim != null) {
            this.scrim.setOnClickListener(v -> close());
        }
    }

    View view() {
        return panelRoot;
    }

    String mode() {
        return drawerMode;
    }

    boolean isOpen() {
        return !MODE_NONE.equals(drawerMode);
    }

    void openDetails(Models.RunData specificRun, boolean showDeliverableTab, boolean useScrim) {
        this.pinnedDetailRun = specificRun;
        this.activeArtifactFile = null;
        this.showingResultTab = showDeliverableTab;
        detailsContainer.setVisibility(View.VISIBLE);
        inboxContainer.setVisibility(View.GONE);
        renderDetailsContent();
        setModeInternal(MODE_DETAILS, useScrim);
    }

    void toggleDetails(boolean showDeliverableTab, boolean useScrim) {
        if (MODE_DETAILS.equals(drawerMode) && showingResultTab == showDeliverableTab) {
            close();
        } else {
            openDetails(null, showDeliverableTab, useScrim);
        }
    }

    void toggleInbox(boolean useScrim) {
        if (MODE_INBOX.equals(drawerMode)) {
            close();
        } else {
            detailsContainer.setVisibility(View.GONE);
            inboxContainer.setVisibility(View.VISIBLE);
            renderInboxContent();
            setModeInternal(MODE_INBOX, useScrim);
        }
    }

    void openArtifactPreview(final Models.RunData run, final String artifactName, boolean useScrim) {
        if (run == null || artifactName == null) return;
        openDetails(run, true, useScrim);
        final int seq = ++artifactLoadSeq;
        filePreviewBox.setVisibility(View.VISIBLE);
        deliverableMarkdownBox.setVisibility(View.GONE);
        resultActionRow.setVisibility(View.GONE);
        emptyResultTv.setVisibility(View.GONE);
        fileNameTv.setText("正在加载 " + artifactName + " …");
        fileImageView.setVisibility(View.GONE);
        fileTextView.setVisibility(View.GONE);

        host.executor().execute(() -> {
            try {
                final JSONObject file = host.link().request(
                        "/api/artifact?id=" + Uri.encode(run.id) + "&name=" + Uri.encode(artifactName),
                        null, true);
                host.mainHandler().post(() -> {
                    if (seq != artifactLoadSeq || !MODE_DETAILS.equals(drawerMode)) return;
                    showLoadedArtifact(file);
                });
            } catch (Exception e) {
                final String msg = host.reason(e);
                host.mainHandler().post(() -> {
                    if (seq != artifactLoadSeq) return;
                    Toast.makeText(ctx, msg, Toast.LENGTH_SHORT).show();
                    closeArtifactPreview();
                });
            }
        });
    }

    void close() {
        if (MODE_NONE.equals(drawerMode)) return;
        drawerMode = MODE_NONE;
        pinnedDetailRun = null;
        activeArtifactFile = null;
        float w = panelRoot.getWidth() > 0 ? panelRoot.getWidth() : StudioTheme.dp(ctx, 350);
        StudioTheme.slideHorizontal(panelRoot, scrim, false, w);
        host.onDrawerModeChanged(MODE_NONE);
    }

    void refreshIfVisible() {
        if (MODE_DETAILS.equals(drawerMode) && activeArtifactFile == null) {
            renderDetailsContent();
        } else if (MODE_INBOX.equals(drawerMode)) {
            renderInboxContent();
        }
    }

    private void setModeInternal(String nextMode, boolean useScrim) {
        drawerMode = nextMode;
        float w = panelRoot.getWidth() > 0 ? panelRoot.getWidth() : StudioTheme.dp(ctx, 350);
        if (!useScrim && scrim != null) {
            scrim.setVisibility(View.GONE);
        }
        StudioTheme.slideHorizontal(panelRoot, useScrim ? scrim : null, true, w);
        host.onDrawerModeChanged(nextMode);
    }

    private LinearLayout buildDetailsView() {
        LinearLayout root = new LinearLayout(ctx);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(StudioTheme.dp(ctx, 16), StudioTheme.dp(ctx, 14),
                StudioTheme.dp(ctx, 16), StudioTheme.dp(ctx, 16));

        // 顶栏
        LinearLayout top = new LinearLayout(ctx);
        top.setOrientation(LinearLayout.HORIZONTAL);
        top.setGravity(Gravity.CENTER_VERTICAL);

        LinearLayout seg = new LinearLayout(ctx);
        seg.setOrientation(LinearLayout.HORIZONTAL);
        seg.setPadding(StudioTheme.dp(ctx, 3), StudioTheme.dp(ctx, 3),
                StudioTheme.dp(ctx, 3), StudioTheme.dp(ctx, 3));
        seg.setBackground(StudioTheme.roundRect(ctx, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, 12f, 1f));

        TextView mTab = makeTabBtn("参与成员");
        mTab.setTag("tab_members");
        mTab.setOnClickListener(v -> {
            showingResultTab = false;
            activeArtifactFile = null;
            renderDetailsContent();
        });

        TextView rTab = makeTabBtn("交付成稿");
        rTab.setTag("tab_result");
        rTab.setOnClickListener(v -> {
            showingResultTab = true;
            renderDetailsContent();
        });

        seg.addView(mTab);
        seg.addView(rTab);
        top.addView(seg);

        View spacer = new View(ctx);
        top.addView(spacer, new LinearLayout.LayoutParams(0, 1, 1f));

        TextView closeBtn = StudioTheme.pillButton(ctx, "✕",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 10f);
        closeBtn.setOnClickListener(v -> close());
        top.addView(closeBtn);
        root.addView(top);

        // 内容滚动区
        ScrollView scroll = new ScrollView(ctx);
        scroll.setFillViewport(true);
        LinearLayout scrollBody = new LinearLayout(ctx);
        scrollBody.setOrientation(LinearLayout.VERTICAL);
        scrollBody.setPadding(0, StudioTheme.dp(ctx, 14), 0, StudioTheme.dp(ctx, 14));
        scroll.addView(scrollBody);
        root.addView(scroll, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        // 1. 成员列表容器
        LinearLayout mList = new LinearLayout(ctx);
        mList.setOrientation(LinearLayout.VERTICAL);
        mList.setTag("members_list");
        scrollBody.addView(mList);

        // 2. 交付成稿容器
        LinearLayout rBox = new LinearLayout(ctx);
        rBox.setOrientation(LinearLayout.VERTICAL);
        rBox.setTag("result_box");
        rBox.setVisibility(View.GONE);
        scrollBody.addView(rBox);

        // 附件芯片横向栏
        HorizontalScrollView artScroll = new HorizontalScrollView(ctx);
        artScroll.setHorizontalScrollBarEnabled(false);
        LinearLayout artRow = new LinearLayout(ctx);
        artRow.setOrientation(LinearLayout.HORIZONTAL);
        artRow.setTag("artifact_chips");
        artScroll.addView(artRow);
        rBox.addView(artScroll);

        // 复制 / 保存 .md 按钮行
        LinearLayout actRow = new LinearLayout(ctx);
        actRow.setOrientation(LinearLayout.HORIZONTAL);
        actRow.setTag("result_actions");
        LinearLayout.LayoutParams arLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        arLp.topMargin = StudioTheme.dp(ctx, 8);
        arLp.bottomMargin = StudioTheme.dp(ctx, 12);

        final TextView cBtn = StudioTheme.pillButton(ctx, "复制成稿",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 999f);
        cBtn.setTag("copy_btn");
        cBtn.setOnClickListener(v -> copyDeliverable());
        actRow.addView(cBtn);

        TextView saveMdBtn = StudioTheme.nebulaButton(ctx, "保存 .md", 999f);
        LinearLayout.LayoutParams smLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        smLp.leftMargin = StudioTheme.dp(ctx, 8);
        saveMdBtn.setOnClickListener(v -> saveDeliverableMarkdown());
        actRow.addView(saveMdBtn, smLp);
        rBox.addView(actRow, arLp);

        // 附件详情预览框
        LinearLayout fpBox = new LinearLayout(ctx);
        fpBox.setOrientation(LinearLayout.VERTICAL);
        fpBox.setTag("file_preview_box");
        fpBox.setVisibility(View.GONE);
        fpBox.setPadding(StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 12),
                StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 12));
        fpBox.setBackground(StudioTheme.roundRect(ctx, StudioTheme.CARD_SLATE, StudioTheme.BORDER, 14f, 1f));

        LinearLayout fpHead = new LinearLayout(ctx);
        fpHead.setOrientation(LinearLayout.HORIZONTAL);
        fpHead.setGravity(Gravity.CENTER_VERTICAL);
        TextView backBtn = StudioTheme.pillButton(ctx, "‹ 返回成稿",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 999f);
        backBtn.setOnClickListener(v -> closeArtifactPreview());
        fpHead.addView(backBtn);

        TextView fnTv = new TextView(ctx);
        fnTv.setTag("file_name_tv");
        fnTv.setTextColor(StudioTheme.TEXT_PRIMARY);
        fnTv.setTypeface(Typeface.DEFAULT_BOLD);
        fnTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
        fnTv.setSingleLine(true);
        fnTv.setPadding(StudioTheme.dp(ctx, 8), 0, StudioTheme.dp(ctx, 8), 0);
        fpHead.addView(fnTv, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        TextView dlFileBtn = StudioTheme.pillButton(ctx, "保存文件",
                StudioTheme.NEBULA_SOFT, StudioTheme.NEBULA_END, StudioTheme.TEXT_PRIMARY, 999f);
        dlFileBtn.setOnClickListener(v -> saveActiveArtifact());
        fpHead.addView(dlFileBtn);
        fpBox.addView(fpHead);

        ImageView fImg = new ImageView(ctx);
        fImg.setTag("file_img");
        fImg.setAdjustViewBounds(true);
        fImg.setVisibility(View.GONE);
        LinearLayout.LayoutParams imgLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        imgLp.topMargin = StudioTheme.dp(ctx, 10);
        fpBox.addView(fImg, imgLp);

        TextView fTxt = new TextView(ctx);
        fTxt.setTag("file_txt");
        fTxt.setTypeface(Typeface.MONOSPACE);
        fTxt.setTextColor(StudioTheme.TEXT_PRIMARY);
        fTxt.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        fTxt.setTextIsSelectable(true);
        fTxt.setVisibility(View.GONE);
        LinearLayout.LayoutParams txtLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        txtLp.topMargin = StudioTheme.dp(ctx, 10);
        fpBox.addView(fTxt, txtLp);
        rBox.addView(fpBox);

        // 成稿富文本区
        LinearLayout mdBox = new LinearLayout(ctx);
        mdBox.setOrientation(LinearLayout.VERTICAL);
        mdBox.setTag("deliverable_md");
        mdBox.setPadding(StudioTheme.dp(ctx, 14), StudioTheme.dp(ctx, 14),
                StudioTheme.dp(ctx, 14), StudioTheme.dp(ctx, 14));
        mdBox.setBackground(StudioTheme.roundRect(ctx, StudioTheme.CARD_SLATE, StudioTheme.BORDER, 16f, 1f));
        rBox.addView(mdBox);

        TextView emptyTv = new TextView(ctx);
        emptyTv.setTag("empty_result");
        emptyTv.setText("当小队完成派单、修订或产出文件时，这里会汇总完整的交付成稿，支持一键复制或导出 Markdown。");
        emptyTv.setTextColor(StudioTheme.TEXT_MUTED);
        emptyTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
        emptyTv.setLineSpacing(StudioTheme.dp(ctx, 4), 1f);
        emptyTv.setPadding(StudioTheme.dp(ctx, 8), StudioTheme.dp(ctx, 24),
                StudioTheme.dp(ctx, 8), StudioTheme.dp(ctx, 24));
        rBox.addView(emptyTv);

        return root;
    }

    private LinearLayout buildInboxView() {
        LinearLayout root = new LinearLayout(ctx);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setVisibility(View.GONE);
        root.setPadding(StudioTheme.dp(ctx, 16), StudioTheme.dp(ctx, 14),
                StudioTheme.dp(ctx, 16), StudioTheme.dp(ctx, 16));

        LinearLayout top = new LinearLayout(ctx);
        top.setOrientation(LinearLayout.HORIZONTAL);
        top.setGravity(Gravity.CENTER_VERTICAL);

        LinearLayout titleCol = new LinearLayout(ctx);
        titleCol.setOrientation(LinearLayout.VERTICAL);
        TextView t = new TextView(ctx);
        t.setText("任务看板");
        t.setTextColor(StudioTheme.TEXT_PRIMARY);
        t.setTypeface(Typeface.DEFAULT_BOLD);
        t.setTextSize(TypedValue.COMPLEX_UNIT_SP, 17.5f);

        TextView sum = new TextView(ctx);
        sum.setTag("inbox_summary");
        sum.setTextColor(StudioTheme.TEXT_SECONDARY);
        sum.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        sum.setPadding(0, StudioTheme.dp(ctx, 2), 0, 0);
        titleCol.addView(t);
        titleCol.addView(sum);
        top.addView(titleCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        TextView closeBtn = StudioTheme.pillButton(ctx, "✕",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 10f);
        closeBtn.setOnClickListener(v -> close());
        top.addView(closeBtn);
        root.addView(top);

        ScrollView scroll = new ScrollView(ctx);
        LinearLayout list = new LinearLayout(ctx);
        list.setOrientation(LinearLayout.VERTICAL);
        list.setTag("inbox_list");
        list.setPadding(0, StudioTheme.dp(ctx, 12), 0, StudioTheme.dp(ctx, 12));
        scroll.addView(list);
        root.addView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        return root;
    }

    private TextView makeTabBtn(String label) {
        TextView tv = new TextView(ctx);
        tv.setText(label);
        tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
        tv.setTypeface(Typeface.DEFAULT_BOLD);
        tv.setPadding(StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 6.5f),
                StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 6.5f));
        StudioTheme.attachTouchSpring(tv);
        return tv;
    }

    private void renderDetailsContent() {
        tabMembersBtn.setTextColor(!showingResultTab ? StudioTheme.BUBBLE_TEXT : StudioTheme.TEXT_SECONDARY);
        tabMembersBtn.setBackground(!showingResultTab
                ? StudioTheme.nebulaDrawable(ctx, 9f)
                : new ColorDrawable(Color.TRANSPARENT));

        tabResultBtn.setTextColor(showingResultTab ? StudioTheme.BUBBLE_TEXT : StudioTheme.TEXT_SECONDARY);
        tabResultBtn.setBackground(showingResultTab
                ? StudioTheme.nebulaDrawable(ctx, 9f)
                : new ColorDrawable(Color.TRANSPARENT));

        membersList.setVisibility(!showingResultTab ? View.VISIBLE : View.GONE);
        resultBox.setVisibility(showingResultTab ? View.VISIBLE : View.GONE);

        if (!showingResultTab) {
            renderMembersList();
        } else {
            renderDeliverablePane();
        }
    }

    private void renderMembersList() {
        membersList.removeAllViews();
        Models.RunData cur = host.currentRun();
        Map<String, String> activityMap = new HashMap<>();
        if (cur != null) {
            for (Models.EventItem ev : cur.events) {
                if ("active".equals(ev.phase)) activityMap.put(ev.role, "执行中");
                else if ("verification_required".equals(ev.phase) || "verification_skipped".equals(ev.phase)) {
                    activityMap.put(ev.role, "待验证");
                } else if ("error".equals(ev.phase)) activityMap.put(ev.role, "失败");
                else if (!Models.PROCESS_PHASES.contains(ev.phase)) activityMap.put(ev.role, "已回复");
            }
        }

        List<String> ids = host.currentParticipantIds();
        for (int i = 0; i < ids.size(); i++) {
            Models.RoleItem member = host.roleMap().get(ids.get(i));
            if (member == null) continue;

            LinearLayout card = new LinearLayout(ctx);
            card.setOrientation(LinearLayout.HORIZONTAL);
            card.setPadding(StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 12),
                    StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 12));
            card.setBackground(StudioTheme.roundRect(ctx, StudioTheme.CARD_SLATE, StudioTheme.BORDER, 14f, 1f));

            AvatarView av = new AvatarView(ctx).setRole(member);
            card.addView(av, new LinearLayout.LayoutParams(StudioTheme.dp(ctx, 42), StudioTheme.dp(ctx, 42)));

            LinearLayout body = new LinearLayout(ctx);
            body.setOrientation(LinearLayout.VERTICAL);
            body.setPadding(StudioTheme.dp(ctx, 11), 0, 0, 0);

            LinearLayout nameRow = new LinearLayout(ctx);
            nameRow.setOrientation(LinearLayout.HORIZONTAL);
            nameRow.setGravity(Gravity.CENTER_VERTICAL);
            TextView nTv = new TextView(ctx);
            nTv.setText(member.name);
            nTv.setTextColor(StudioTheme.TEXT_PRIMARY);
            nTv.setTypeface(Typeface.DEFAULT_BOLD);
            nTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14.5f);
            nameRow.addView(nTv);

            TextView idTv = new TextView(ctx);
            idTv.setText("  @" + member.id);
            idTv.setTextColor(StudioTheme.TEXT_MUTED);
            idTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
            nameRow.addView(idTv);

            String st = activityMap.get(member.id);
            if (st != null) {
                View sp = new View(ctx);
                nameRow.addView(sp, new LinearLayout.LayoutParams(0, 1, 1f));
                int bg = "执行中".equals(st) ? StudioTheme.CELESTIAL_BG
                        : "失败".equals(st) ? StudioTheme.ERROR_BG : StudioTheme.NEBULA_SOFT;
                int fg = "执行中".equals(st) ? StudioTheme.CELESTIAL
                        : "失败".equals(st) ? StudioTheme.ERROR_TEXT : 0xFFC4B5FD;
                nameRow.addView(StudioTheme.makeBadge(ctx, st, bg, 0, fg));
            }
            body.addView(nameRow);

            TextView descTv = new TextView(ctx);
            descTv.setText(member.description);
            descTv.setTextColor(StudioTheme.TEXT_SECONDARY);
            descTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
            descTv.setPadding(0, StudioTheme.dp(ctx, 4), 0, StudioTheme.dp(ctx, 4));
            body.addView(descTv);

            TextView routeTv = new TextView(ctx);
            routeTv.setText(Models.formatRoute(member));
            routeTv.setTextColor(StudioTheme.CELESTIAL);
            routeTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
            body.addView(routeTv);

            card.addView(body, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            if (i > 0) lp.topMargin = StudioTheme.dp(ctx, 8);
            membersList.addView(card, lp);
        }
    }

    private void renderDeliverablePane() {
        final Models.RunData run = pinnedDetailRun != null ? pinnedDetailRun : host.currentRun();
        String text = Models.deliverableText(run, host.roleMap());
        boolean hasArtifacts = run != null && !run.artifacts.isEmpty();
        boolean hasText = !text.trim().isEmpty();

        artifactChipsRow.removeAllViews();
        if (hasArtifacts) {
            for (int i = 0; i < run.artifacts.size(); i++) {
                final String name = run.artifacts.get(i);
                TextView chip = StudioTheme.pillButton(ctx, "📄 " + name,
                        StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER, StudioTheme.TEXT_PRIMARY, 999f);
                chip.setOnClickListener(v -> openArtifactPreview(run, name, scrim != null && scrim.getVisibility() == View.VISIBLE));
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                if (i > 0) lp.leftMargin = StudioTheme.dp(ctx, 8);
                artifactChipsRow.addView(chip, lp);
            }
        }

        if (activeArtifactFile != null) {
            showLoadedArtifact(activeArtifactFile);
            return;
        }

        filePreviewBox.setVisibility(View.GONE);
        resultActionRow.setVisibility(hasText ? View.VISIBLE : View.GONE);
        deliverableMarkdownBox.setVisibility(hasText ? View.VISIBLE : View.GONE);
        emptyResultTv.setVisibility((hasText || hasArtifacts) ? View.GONE : View.VISIBLE);

        if (hasText) {
            StudioTheme.renderMarkdown(ctx, deliverableMarkdownBox, text, false, host.roleMap());
        } else {
            deliverableMarkdownBox.removeAllViews();
        }
    }

    private void showLoadedArtifact(JSONObject file) {
        activeArtifactFile = file;
        filePreviewBox.setVisibility(View.VISIBLE);
        deliverableMarkdownBox.setVisibility(View.GONE);
        resultActionRow.setVisibility(View.GONE);
        emptyResultTv.setVisibility(View.GONE);

        String name = file.optString("name", "附件");
        String mime = file.optString("mime", "");
        fileNameTv.setText(name);

        if (!mime.isEmpty() && file.has("base64")) {
            try {
                byte[] raw = Base64.decode(file.getString("base64"), Base64.DEFAULT);
                Bitmap bmp = BitmapFactory.decodeByteArray(raw, 0, raw.length);
                if (bmp != null) {
                    fileImageView.setImageBitmap(bmp);
                    fileImageView.setVisibility(View.VISIBLE);
                    fileTextView.setVisibility(View.GONE);
                    return;
                }
            } catch (Exception ignored) {}
        }
        fileImageView.setVisibility(View.GONE);
        fileTextView.setVisibility(View.VISIBLE);
        fileTextView.setText(file.optString("text", ""));
    }

    private void closeArtifactPreview() {
        activeArtifactFile = null;
        ++artifactLoadSeq;
        renderDeliverablePane();
    }

    private void copyDeliverable() {
        Models.RunData run = pinnedDetailRun != null ? pinnedDetailRun : host.currentRun();
        String text = Models.deliverableText(run, host.roleMap());
        if (text.isEmpty()) return;
        ClipboardManager cm = (ClipboardManager) ctx.getSystemService(Context.CLIPBOARD_SERVICE);
        if (cm != null) {
            cm.setPrimaryClip(ClipData.newPlainText("Agy Deliverable", text));
            copyBtn.setText("已复制 ✓");
            host.mainHandler().postDelayed(() -> copyBtn.setText("复制成稿"), 1300L);
        }
    }

    private void saveDeliverableMarkdown() {
        Models.RunData run = pinnedDetailRun != null ? pinnedDetailRun : host.currentRun();
        if (run == null) return;
        String text = Models.deliverableText(run, host.roleMap());
        if (text.isEmpty()) return;
        String shortId = run.id.length() >= 8 ? run.id.substring(0, 8) : run.id;
        host.requestSaveDocument("agy-" + shortId + ".md", "text/markdown", text.getBytes(StandardCharsets.UTF_8));
    }

    private void saveActiveArtifact() {
        if (activeArtifactFile == null) return;
        try {
            String name = activeArtifactFile.optString("name", "artifact.txt");
            String mime = activeArtifactFile.optString("mime", "text/plain");
            if (mime.isEmpty()) mime = "text/plain";
            byte[] bytes = activeArtifactFile.has("base64")
                    ? Base64.decode(activeArtifactFile.getString("base64"), Base64.DEFAULT)
                    : activeArtifactFile.optString("text", "").getBytes(StandardCharsets.UTF_8);
            host.requestSaveDocument(name, mime, bytes);
        } catch (Exception e) {
            Toast.makeText(ctx, "读取附件内容失败。", Toast.LENGTH_SHORT).show();
        }
    }

    private void renderInboxContent() {
        inboxList.removeAllViews();
        List<Models.RunData> activeTasks = new ArrayList<>();
        int waitingApproval = 0;
        int waitingPc = 0;
        for (Models.RunData r : host.activeRuns()) {
            if (isTaskRun(r)) {
                activeTasks.add(r);
                if (r.awaitingApproval) waitingApproval++;
                if ("waiting_pc".equals(r.status)) waitingPc++;
            }
        }
        String summary = waitingApproval > 0 ? (waitingApproval + " 项等你批准")
                : waitingPc > 0 ? (waitingPc + " 项等待电脑上线")
                : !activeTasks.isEmpty() ? (activeTasks.size() + " 项正在执行")
                : "当前没有正在执行的后台任务";
        inboxSummaryTv.setText(summary);

        if (!activeTasks.isEmpty()) {
            inboxList.addView(makeInboxHeading("进行中"));
            for (Models.RunData r : activeTasks) {
                inboxList.addView(makeInboxCard(r));
            }
        }

        inboxList.addView(makeInboxHeading("最近任务"));
        int finishedCount = 0;
        for (Models.RunData r : host.recentRuns()) {
            if (!"running".equals(r.status) && !"waiting_pc".equals(r.status) && isTaskRun(r)) {
                inboxList.addView(makeInboxCard(r));
                finishedCount++;
            }
        }
        if (finishedCount == 0) {
            TextView empty = new TextView(ctx);
            empty.setText("暂无派单或协作任务记录");
            empty.setTextColor(StudioTheme.TEXT_MUTED);
            empty.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
            empty.setPadding(StudioTheme.dp(ctx, 4), StudioTheme.dp(ctx, 8), 0, 0);
            inboxList.addView(empty);
        }
    }

    private boolean isTaskRun(Models.RunData r) {
        return (!"chat".equals(r.mode) && !"group".equals(r.mode))
                || r.awaitingApproval
                || "waiting_pc".equals(r.status)
                || "failed".equals(r.status);
    }

    private TextView makeInboxHeading(String title) {
        TextView tv = new TextView(ctx);
        tv.setText(title);
        tv.setTextColor(StudioTheme.TEXT_MUTED);
        tv.setTypeface(Typeface.DEFAULT_BOLD);
        tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
        tv.setPadding(0, StudioTheme.dp(ctx, 10), 0, StudioTheme.dp(ctx, 6));
        return tv;
    }

    private View makeInboxCard(final Models.RunData run) {
        LinearLayout card = new LinearLayout(ctx);
        card.setOrientation(LinearLayout.HORIZONTAL);
        card.setGravity(Gravity.CENTER_VERTICAL);
        card.setPadding(StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 11),
                StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 11));
        card.setBackground(StudioTheme.rippleCard(ctx, StudioTheme.CARD_SLATE, StudioTheme.BORDER, 13f, 1f));
        StudioTheme.attachTouchSpring(card);

        LinearLayout info = new LinearLayout(ctx);
        info.setOrientation(LinearLayout.VERTICAL);

        TextView promptTv = new TextView(ctx);
        promptTv.setText(run.prompt);
        promptTv.setTextColor(StudioTheme.TEXT_PRIMARY);
        promptTv.setTypeface(Typeface.DEFAULT_BOLD);
        promptTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.8f);
        promptTv.setMaxLines(2);
        info.addView(promptTv);

        List<String> meta = new ArrayList<>();
        String execNote = !run.executionLabel.isEmpty() ? run.executionLabel
                : ("server".equals(run.executionHost) ? "云端服务器"
                : "desktop".equals(run.executionHost) ? "本机电脑" : "");
        if (!execNote.isEmpty()) meta.add(execNote);
        String modeLabel = Models.MODE_NAMES.containsKey(run.mode) ? Models.MODE_NAMES.get(run.mode) : run.mode;
        meta.add(modeLabel);
        for (String rid : run.roles) {
            Models.RoleItem ri = host.roleMap().get(rid);
            meta.add(ri != null ? ri.name : rid);
        }
        String tm = Models.displayTime(run.created);
        if (!tm.isEmpty()) meta.add(tm);

        TextView metaTv = new TextView(ctx);
        metaTv.setText(Models.join(" · ", meta));
        metaTv.setTextColor(StudioTheme.TEXT_SECONDARY);
        metaTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        metaTv.setPadding(0, StudioTheme.dp(ctx, 4), StudioTheme.dp(ctx, 8), 0);
        info.addView(metaTv);

        card.addView(info, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        String stText = run.awaitingApproval ? "等你批准"
                : (Models.STATE_NAMES.containsKey(run.status) ? Models.STATE_NAMES.get(run.status) : run.status);
        int bg = (run.awaitingApproval || "waiting_pc".equals(run.status)) ? StudioTheme.WAITING_BG
                : "running".equals(run.status) ? StudioTheme.CELESTIAL_BG
                : "failed".equals(run.status) ? StudioTheme.ERROR_BG : StudioTheme.NEBULA_SOFT;
        int fg = (run.awaitingApproval || "waiting_pc".equals(run.status)) ? StudioTheme.WAITING_TEXT
                : "running".equals(run.status) ? StudioTheme.CELESTIAL
                : "failed".equals(run.status) ? StudioTheme.ERROR_TEXT : 0xFFC4B5FD;
        card.addView(StudioTheme.makeBadge(ctx, stText, bg, 0, fg));

        card.setOnClickListener(v -> {
            close();
            host.onSelectTaskRun(run.id);
        });

        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = StudioTheme.dp(ctx, 8);
        card.setLayoutParams(lp);
        return card;
    }
}
