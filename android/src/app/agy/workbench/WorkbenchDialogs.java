package app.agy.workbench;

import android.app.Activity;
import android.app.Dialog;
import android.content.Context;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.net.Uri;
import android.os.Handler;
import android.text.InputType;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowManager;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import org.json.JSONArray;
import org.json.JSONObject;

/**
 * 原生深邃星空风格弹窗与底部丝滑 HUD 抽屉集合：
 * 1. HudSheet：输入框正下方短线触控条唤出的「本轮用量 / 模型与思考」丝滑上浮抽屉；
 * 2. 建群 / 管理群聊原生 Dialog；
 * 3. 接力服务器国产大模型配置原生 Dialog；
 * 4. 聊天权限与路由设置原生 Dialog。
 */
final class WorkbenchDialogs {
    private WorkbenchDialogs() {}

    interface HostCallbacks {
        Link link();
        ExecutorService executor();
        Handler mainHandler();
        List<Models.RoleItem> roles();
        Map<String, Models.RoleItem> roleMap();
        Models.RunData currentRun();
        List<String> activeParticipantIds();
        void onRoleTuningUpdated(String roleId, String model, Object thinking);
        void onGroupSaved(Models.GroupItem group, boolean isEdit);
        void onAskLeadBuildTeam(String groupName);
        void onServerModelSaved();
        void onAccessChanged(boolean localOnly, boolean allowCloudTools, boolean allowEdits);
        String reason(Exception e);
    }

    /**
     * 底部短线 HUD 抽屉：带半透明深空遮罩渐显与卡片 translationY 丝滑上浮/下沉动画。
     */
    static final class HudSheet {
        private final Context ctx;
        private final HostCallbacks host;
        private final FrameLayout overlayRoot;
        private final View scrim;
        private final LinearLayout card;

        private final TextView tabUsageBtn;
        private final TextView tabModelBtn;
        private final LinearLayout usagePane;
        private final LinearLayout statsGrid;
        private final TextView usageNoteTv;

        private final LinearLayout modelPane;
        private final LinearLayout roleRow;
        private final LinearLayout modelChoicesBox;
        private final LinearLayout levelRow;
        private final TextView actualModelTv;
        private final TextView statusNoteTv;

        private boolean isOpen = false;
        private String activeTab = "usage";
        private String selectedRoleId = "";
        private int loadVersion = 0;
        private boolean saving = false;

        private String loadedCatalogModel = "";
        private Object loadedCatalogThinking = null;
        private final List<ModelChoice> choices = new ArrayList<>();

        private static final class ModelChoice {
            final String id;
            final String label;
            final List<Object> levels;

            ModelChoice(String id, String label, List<Object> levels) {
                this.id = id;
                this.label = label;
                this.levels = levels;
            }
        }

        HudSheet(Context ctx, HostCallbacks host) {
            this.ctx = ctx;
            this.host = host;

            overlayRoot = new FrameLayout(ctx);
            overlayRoot.setVisibility(View.GONE);

            scrim = new View(ctx);
            scrim.setBackgroundColor(0x96050814);
            scrim.setOnClickListener(v -> close());
            overlayRoot.addView(scrim, new FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

            card = new LinearLayout(ctx);
            card.setOrientation(LinearLayout.VERTICAL);
            card.setClickable(true);
            card.setPadding(StudioTheme.dp(ctx, 20), StudioTheme.dp(ctx, 12),
                    StudioTheme.dp(ctx, 20), StudioTheme.dp(ctx, 20));
            card.setBackground(StudioTheme.roundRect(ctx, StudioTheme.CARD_SLATE, StudioTheme.BORDER, 22f, 1.2f));

            FrameLayout.LayoutParams clp = new FrameLayout.LayoutParams(
                    Math.min(ctx.getResources().getDisplayMetrics().widthPixels - StudioTheme.dp(ctx, 24),
                            StudioTheme.dp(ctx, 560)),
                    ViewGroup.LayoutParams.WRAP_CONTENT,
                    Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL
            );
            clp.bottomMargin = StudioTheme.dp(ctx, 16);
            clp.leftMargin = StudioTheme.dp(ctx, 12);
            clp.rightMargin = StudioTheme.dp(ctx, 12);
            overlayRoot.addView(card, clp);

            // 顶部星光短线把手
            View handleBar = new View(ctx);
            handleBar.setBackground(StudioTheme.roundRect(ctx, 0xFF53649E, 0, 99f, 0));
            LinearLayout.LayoutParams hlp = new LinearLayout.LayoutParams(
                    StudioTheme.dp(ctx, 42), StudioTheme.dp(ctx, 4));
            hlp.gravity = Gravity.CENTER_HORIZONTAL;
            hlp.bottomMargin = StudioTheme.dp(ctx, 12);
            card.addView(handleBar, hlp);

            // 顶部分段标签栏
            LinearLayout header = new LinearLayout(ctx);
            header.setOrientation(LinearLayout.HORIZONTAL);
            header.setGravity(Gravity.CENTER_VERTICAL);

            LinearLayout segWrap = new LinearLayout(ctx);
            segWrap.setOrientation(LinearLayout.HORIZONTAL);
            segWrap.setPadding(StudioTheme.dp(ctx, 3), StudioTheme.dp(ctx, 3),
                    StudioTheme.dp(ctx, 3), StudioTheme.dp(ctx, 3));
            segWrap.setBackground(StudioTheme.roundRect(ctx, StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, 14f, 1f));

            tabUsageBtn = makeSegTab("本轮用量");
            tabModelBtn = makeSegTab("模型与思考");
            tabUsageBtn.setOnClickListener(v -> switchTab("usage"));
            tabModelBtn.setOnClickListener(v -> switchTab("model"));
            segWrap.addView(tabUsageBtn);
            segWrap.addView(tabModelBtn);
            header.addView(segWrap);

            View spacer = new View(ctx);
            header.addView(spacer, new LinearLayout.LayoutParams(0, 1, 1f));

            TextView closeBtn = StudioTheme.pillButton(ctx, "收起",
                    StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 12f);
            closeBtn.setOnClickListener(v -> close());
            header.addView(closeBtn);
            card.addView(header);

            // 1. 本轮用量页
            usagePane = new LinearLayout(ctx);
            usagePane.setOrientation(LinearLayout.VERTICAL);
            LinearLayout.LayoutParams upLp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            upLp.topMargin = StudioTheme.dp(ctx, 14);
            card.addView(usagePane, upLp);

            statsGrid = new LinearLayout(ctx);
            statsGrid.setOrientation(LinearLayout.VERTICAL);
            usagePane.addView(statsGrid);

            usageNoteTv = new TextView(ctx);
            usageNoteTv.setTextColor(StudioTheme.TEXT_SECONDARY);
            usageNoteTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
            LinearLayout.LayoutParams unLp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            unLp.topMargin = StudioTheme.dp(ctx, 10);
            usagePane.addView(usageNoteTv, unLp);

            // 2. 模型与思考页
            modelPane = new LinearLayout(ctx);
            modelPane.setOrientation(LinearLayout.VERTICAL);
            modelPane.setVisibility(View.GONE);
            LinearLayout.LayoutParams mpLp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            mpLp.topMargin = StudioTheme.dp(ctx, 14);
            card.addView(modelPane, mpLp);

            TextView roleTitle = makeSectionLabel("选择成员");
            modelPane.addView(roleTitle);

            HorizontalScrollView roleScroll = new HorizontalScrollView(ctx);
            roleScroll.setHorizontalScrollBarEnabled(false);
            roleRow = new LinearLayout(ctx);
            roleRow.setOrientation(LinearLayout.HORIZONTAL);
            roleScroll.addView(roleRow);
            LinearLayout.LayoutParams rsLp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            rsLp.topMargin = StudioTheme.dp(ctx, 6);
            rsLp.bottomMargin = StudioTheme.dp(ctx, 12);
            modelPane.addView(roleScroll, rsLp);

            TextView modelTitle = makeSectionLabel("可用模型（点击切换）");
            modelPane.addView(modelTitle);

            ScrollView mScroll = new ScrollView(ctx);
            modelChoicesBox = new LinearLayout(ctx);
            modelChoicesBox.setOrientation(LinearLayout.VERTICAL);
            mScroll.addView(modelChoicesBox);
            LinearLayout.LayoutParams msLp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, StudioTheme.dp(ctx, 150));
            msLp.topMargin = StudioTheme.dp(ctx, 6);
            msLp.bottomMargin = StudioTheme.dp(ctx, 12);
            modelPane.addView(mScroll, msLp);

            TextView levelTitle = makeSectionLabel("思考强度");
            modelPane.addView(levelTitle);

            HorizontalScrollView levelScroll = new HorizontalScrollView(ctx);
            levelScroll.setHorizontalScrollBarEnabled(false);
            levelRow = new LinearLayout(ctx);
            levelRow.setOrientation(LinearLayout.HORIZONTAL);
            levelScroll.addView(levelRow);
            LinearLayout.LayoutParams lsLp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            lsLp.topMargin = StudioTheme.dp(ctx, 6);
            modelPane.addView(levelScroll, lsLp);

            actualModelTv = new TextView(ctx);
            actualModelTv.setTextColor(StudioTheme.CELESTIAL);
            actualModelTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
            LinearLayout.LayoutParams amLp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            amLp.topMargin = StudioTheme.dp(ctx, 10);
            modelPane.addView(actualModelTv, amLp);

            statusNoteTv = new TextView(ctx);
            statusNoteTv.setTextColor(StudioTheme.TEXT_SECONDARY);
            statusNoteTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
            LinearLayout.LayoutParams snLp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            snLp.topMargin = StudioTheme.dp(ctx, 4);
            modelPane.addView(statusNoteTv, snLp);
        }

        View view() {
            return overlayRoot;
        }

        boolean isOpen() {
            return isOpen;
        }

        void toggle() {
            if (isOpen) close();
            else open("usage");
        }

        void open(String initialTab) {
            isOpen = true;
            activeTab = initialTab != null ? initialTab : activeTab;
            int widthLimit = Math.min(ctx.getResources().getDisplayMetrics().widthPixels - StudioTheme.dp(ctx, 24),
                    StudioTheme.dp(ctx, 560));
            card.getLayoutParams().width = widthLimit;

            overlayRoot.setVisibility(View.VISIBLE);
            scrim.animate().cancel();
            card.animate().cancel();
            scrim.setAlpha(0f);
            card.setAlpha(0.3f);
            card.setTranslationY(StudioTheme.dp(ctx, 180));

            scrim.animate().alpha(1f).setDuration(210L).withEndAction(null).start();
            card.animate()
                    .alpha(1f)
                    .translationY(0f)
                    .setDuration(240L)
                    .setInterpolator(StudioTheme.ENTER_INTERP)
                    .withEndAction(null)
                    .start();

            switchTab(activeTab);
        }

        void close() {
            if (!isOpen) return;
            isOpen = false;
            ++loadVersion;
            scrim.animate().cancel();
            card.animate().cancel();
            scrim.animate().alpha(0f).setDuration(180L).start();
            card.animate()
                    .alpha(0f)
                    .translationY(StudioTheme.dp(ctx, 160))
                    .setDuration(190L)
                    .setInterpolator(StudioTheme.PRESS_DOWN_INTERP)
                    .withEndAction(() -> {
                        if (!isOpen) {
                            overlayRoot.setVisibility(View.GONE);
                            card.setTranslationY(0f);
                        }
                    })
                    .start();
        }

        void refreshIfOpen() {
            if (!isOpen) return;
            if ("usage".equals(activeTab)) {
                renderUsage();
            } else {
                updateActualModelLine();
            }
        }

        private TextView makeSegTab(String text) {
            TextView tv = new TextView(ctx);
            tv.setText(text);
            tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
            tv.setTypeface(Typeface.DEFAULT_BOLD);
            tv.setPadding(StudioTheme.dp(ctx, 14), StudioTheme.dp(ctx, 7),
                    StudioTheme.dp(ctx, 14), StudioTheme.dp(ctx, 7));
            StudioTheme.attachTouchSpring(tv);
            return tv;
        }

        private TextView makeSectionLabel(String text) {
            TextView tv = new TextView(ctx);
            tv.setText(text);
            tv.setTextColor(StudioTheme.TEXT_MUTED);
            tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
            tv.setTypeface(Typeface.DEFAULT_BOLD);
            return tv;
        }

        private void switchTab(String tab) {
            activeTab = tab;
            boolean isUsage = "usage".equals(tab);
            tabUsageBtn.setTextColor(isUsage ? StudioTheme.BUBBLE_TEXT : StudioTheme.TEXT_SECONDARY);
            tabUsageBtn.setBackground(isUsage
                    ? StudioTheme.nebulaDrawable(ctx, 11f)
                    : new ColorDrawable(Color.TRANSPARENT));

            tabModelBtn.setTextColor(!isUsage ? StudioTheme.BUBBLE_TEXT : StudioTheme.TEXT_SECONDARY);
            tabModelBtn.setBackground(!isUsage
                    ? StudioTheme.nebulaDrawable(ctx, 11f)
                    : new ColorDrawable(Color.TRANSPARENT));

            usagePane.setVisibility(isUsage ? View.VISIBLE : View.GONE);
            modelPane.setVisibility(!isUsage ? View.VISIBLE : View.GONE);

            if (isUsage) {
                renderUsage();
            } else {
                List<String> ids = host.activeParticipantIds();
                if (ids.isEmpty() && !host.roles().isEmpty()) {
                    ids = new ArrayList<>();
                    ids.add(host.roles().get(0).id);
                }
                if (!ids.contains(selectedRoleId)) {
                    selectedRoleId = ids.isEmpty() ? "lead" : ids.get(0);
                }
                renderRoleChips(ids);
                loadModelsForSelectedRole();
            }
        }

        private void renderUsage() {
            statsGrid.removeAllViews();
            Models.RunData run = host.currentRun();
            Models.UsageInfo u = run != null ? run.usage : null;

            String hitText = "—";
            if (u != null && u.hitRate != null) {
                hitText = String.format(Locale.CHINA, "%.1f%%", u.hitRate);
            }

            String[][] cells = new String[][]{
                    {"缓存命中率", hitText},
                    {"输入 Token", metricText(u, "input")},
                    {"输出 Token", metricText(u, "output")},
                    {"缓存读取", metricText(u, "read")},
                    {"缓存写入", metricText(u, "write")},
                    {"缓存输出 / 思考", metricText(u, "cached_output")}
            };

            for (int r = 0; r < 2; r++) {
                LinearLayout row = new LinearLayout(ctx);
                row.setOrientation(LinearLayout.HORIZONTAL);
                LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                if (r > 0) rlp.topMargin = StudioTheme.dp(ctx, 8);
                for (int c = 0; c < 3; c++) {
                    int idx = r * 3 + c;
                    LinearLayout box = new LinearLayout(ctx);
                    box.setOrientation(LinearLayout.VERTICAL);
                    box.setPadding(StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 10),
                            StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 10));
                    box.setBackground(StudioTheme.roundRect(ctx, StudioTheme.PANEL_SECONDARY,
                            idx == 0 ? StudioTheme.NEBULA_BORDER : StudioTheme.BORDER_SUBTLE, 12f, 1f));

                    TextView label = new TextView(ctx);
                    label.setText(cells[idx][0]);
                    label.setTextColor(StudioTheme.TEXT_MUTED);
                    label.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);

                    TextView val = new TextView(ctx);
                    val.setText(cells[idx][1]);
                    val.setTextColor(idx == 0 ? StudioTheme.CELESTIAL : StudioTheme.TEXT_PRIMARY);
                    val.setTypeface(Typeface.DEFAULT_BOLD);
                    val.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16f);
                    val.setPadding(0, StudioTheme.dp(ctx, 4), 0, 0);

                    box.addView(label);
                    box.addView(val);

                    LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                    if (c > 0) clp.leftMargin = StudioTheme.dp(ctx, 8);
                    row.addView(box, clp);
                }
                statsGrid.addView(row, rlp);
            }

            if (run == null) {
                usageNoteTv.setText("发送一条消息后，这里实时展示本轮 Token 用量与加权缓存命中率。");
            } else if ("demo".equals(run.runtime) || "manual".equals(run.runtime)) {
                usageNoteTv.setText("这一轮没有调用大模型接口。");
            } else if ((u == null || u.calls == 0) && "running".equals(run.status)) {
                usageNoteTv.setText("正在等待模型返回用量报告…");
            } else if (u == null || u.metrics.isEmpty()) {
                usageNoteTv.setText("本轮后端未返回细粒度 Token 统计。");
            } else {
                usageNoteTv.setText("本轮 · " + u.calls + " 次模型调用 · 单位为 Token（— 缺少数据，≥ 为已上报部分）。");
            }
        }

        private String metricText(Models.UsageInfo u, String key) {
            if (u == null) return "—";
            Models.MetricVal mv = u.metrics.get(key);
            if (mv == null) return "—";
            return (mv.partial ? "≥ " : "") + Models.formatNumber(mv.value);
        }

        private void renderRoleChips(final List<String> ids) {
            roleRow.removeAllViews();
            for (int i = 0; i < ids.size(); i++) {
                final String rid = ids.get(i);
                Models.RoleItem r = host.roleMap().get(rid);
                String name = r != null ? r.name : rid;
                boolean active = rid.equals(selectedRoleId);
                TextView chip = StudioTheme.pillButton(
                        ctx,
                        name,
                        active ? StudioTheme.NEBULA_SOFT : StudioTheme.PANEL_SECONDARY,
                        active ? StudioTheme.NEBULA_END : StudioTheme.BORDER_SUBTLE,
                        active ? StudioTheme.TEXT_PRIMARY : StudioTheme.TEXT_SECONDARY,
                        999f
                );
                chip.setOnClickListener(v -> {
                    if (saving || rid.equals(selectedRoleId)) return;
                    selectedRoleId = rid;
                    renderRoleChips(ids);
                    loadModelsForSelectedRole();
                });
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                if (i > 0) lp.leftMargin = StudioTheme.dp(ctx, 8);
                roleRow.addView(chip, lp);
            }
        }

        private void loadModelsForSelectedRole() {
            final int ver = ++loadVersion;
            final String rid = selectedRoleId;
            choices.clear();
            modelChoicesBox.removeAllViews();
            levelRow.removeAllViews();
            updateActualModelLine();
            statusNoteTv.setText("正在读取可选模型列表…");

            host.executor().execute(() -> {
                try {
                    JSONObject data = host.link().request("/api/models?role=" + Uri.encode(rid), null, true);
                    final String currentModel = data.isNull("model") ? "" : data.optString("model", "");
                    final Object currentThinking = Models.parseThinking(data.opt("thinking"));
                    final List<ModelChoice> parsed = new ArrayList<>();
                    JSONArray arr = data.optJSONArray("choices");
                    if (arr != null) {
                        for (int i = 0; i < arr.length(); i++) {
                            JSONObject item = arr.optJSONObject(i);
                            if (item == null) continue;
                            String mid = item.optString("id", "");
                            String mlabel = item.optString("label", mid);
                            List<Object> lvls = new ArrayList<>();
                            JSONArray lArr = item.optJSONArray("levels");
                            if (lArr != null) {
                                for (int j = 0; j < lArr.length(); j++) {
                                    lvls.add(Models.parseThinking(lArr.opt(j)));
                                }
                            }
                            parsed.add(new ModelChoice(mid, mlabel, lvls));
                        }
                    }
                    host.mainHandler().post(() -> {
                        if (ver != loadVersion || !isOpen) return;
                        loadedCatalogModel = currentModel;
                        loadedCatalogThinking = currentThinking;
                        choices.clear();
                        choices.addAll(parsed);
                        Models.RoleItem role = host.roleMap().get(rid);
                        if (role != null) {
                            role.model = currentModel;
                            role.thinking = currentThinking;
                        }
                        statusNoteTv.setText("");
                        renderModelAndLevelSelectors();
                    });
                } catch (Exception e) {
                    host.mainHandler().post(() -> {
                        if (ver != loadVersion || !isOpen) return;
                        statusNoteTv.setText(host.reason(e));
                    });
                }
            });
        }

        private void renderModelAndLevelSelectors() {
            modelChoicesBox.removeAllViews();
            levelRow.removeAllViews();
            final Models.RoleItem role = host.roleMap().get(selectedRoleId);
            if (role == null) return;

            ModelChoice matchedChoice = null;
            for (int i = 0; i < choices.size(); i++) {
                final ModelChoice mc = choices.get(i);
                boolean selected = mc.id.equals(role.model);
                if (selected) matchedChoice = mc;
                TextView itemBtn = new TextView(ctx);
                itemBtn.setText((selected ? "✦  " : "    ") + mc.label);
                itemBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
                itemBtn.setTextColor(selected ? StudioTheme.TEXT_PRIMARY : StudioTheme.TEXT_SECONDARY);
                itemBtn.setTypeface(selected ? Typeface.DEFAULT_BOLD : Typeface.DEFAULT);
                itemBtn.setPadding(StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 9),
                        StudioTheme.dp(ctx, 12), StudioTheme.dp(ctx, 9));
                itemBtn.setBackground(StudioTheme.rippleCard(ctx,
                        selected ? StudioTheme.NEBULA_SOFT : StudioTheme.PANEL_SECONDARY,
                        selected ? StudioTheme.NEBULA_END : StudioTheme.BORDER_SUBTLE,
                        10f, 1f));
                StudioTheme.attachTouchSpring(itemBtn);
                itemBtn.setOnClickListener(v -> {
                    if (saving) return;
                    Object keepThinking = mc.levels.contains(role.thinking) ? role.thinking : null;
                    saveTuning(role, mc.id, keepThinking);
                });
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                if (i > 0) lp.topMargin = StudioTheme.dp(ctx, 6);
                modelChoicesBox.addView(itemBtn, lp);
            }

            List<Object> allLevels = new ArrayList<>();
            allLevels.add(null);
            if (matchedChoice != null) {
                for (Object lv : matchedChoice.levels) {
                    if (!allLevels.contains(lv)) allLevels.add(lv);
                }
            }
            for (int i = 0; i < allLevels.size(); i++) {
                final Object lv = allLevels.get(i);
                boolean active = (lv == null && role.thinking == null)
                        || (lv != null && lv.equals(role.thinking));
                TextView lvChip = StudioTheme.pillButton(
                        ctx,
                        Models.thinkingLabel(lv),
                        active ? StudioTheme.CELESTIAL_BG : StudioTheme.PANEL_SECONDARY,
                        active ? StudioTheme.CELESTIAL : StudioTheme.BORDER_SUBTLE,
                        active ? StudioTheme.CELESTIAL : StudioTheme.TEXT_SECONDARY,
                        999f
                );
                lvChip.setEnabled(!saving && allLevels.size() > 1);
                lvChip.setOnClickListener(v -> {
                    if (saving) return;
                    saveTuning(role, role.model, lv);
                });
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                if (i > 0) lp.leftMargin = StudioTheme.dp(ctx, 8);
                levelRow.addView(lvChip, lp);
            }

            updateActualModelLine();
        }

        private void saveTuning(final Models.RoleItem role, final String nextModel, final Object nextThinking) {
            final int ver = loadVersion;
            saving = true;
            statusNoteTv.setText("正在同步模型与思考设置…");
            host.executor().execute(() -> {
                try {
                    JSONObject payload = new JSONObject()
                            .put("id", role.id)
                            .put("provider", role.provider)
                            .put("model", nextModel)
                            .put("thinking", nextThinking == null ? JSONObject.NULL : nextThinking)
                            .put("previous_model", loadedCatalogModel.isEmpty() ? JSONObject.NULL : loadedCatalogModel)
                            .put("previous_thinking", loadedCatalogThinking == null ? JSONObject.NULL : loadedCatalogThinking);
                    JSONObject applied = host.link().request("/api/tuning", payload, true);
                    final String appliedModel = applied.isNull("model") ? nextModel : applied.optString("model", nextModel);
                    final Object appliedThinking = Models.parseThinking(applied.opt("thinking"));
                    host.mainHandler().post(() -> {
                        saving = false;
                        loadedCatalogModel = appliedModel;
                        loadedCatalogThinking = appliedThinking;
                        host.onRoleTuningUpdated(role.id, appliedModel, appliedThinking);
                        if (ver == loadVersion && isOpen) {
                            statusNoteTv.setText("已保存，下一轮对话立即生效。");
                            renderModelAndLevelSelectors();
                        }
                    });
                } catch (Exception e) {
                    host.mainHandler().post(() -> {
                        saving = false;
                        if (ver == loadVersion && isOpen) {
                            statusNoteTv.setText(host.reason(e));
                            loadModelsForSelectedRole();
                        }
                    });
                }
            });
        }

        private void updateActualModelLine() {
            Models.RunData run = host.currentRun();
            List<String> confirmed = new ArrayList<>();
            if (run != null && run.usage != null) {
                for (String[] pair : run.usage.roleModels) {
                    if (selectedRoleId.equals(pair[0]) && !confirmed.contains(pair[1])) {
                        confirmed.add(pair[1]);
                    }
                }
            }
            actualModelTv.setText(confirmed.isEmpty()
                    ? "本轮接口尚未确认具体型号"
                    : "本轮接口确认 · " + Models.join("、", confirmed));
        }
    }

    /**
     * 原生建群 / 管理群聊 Dialog。
     */
    static void showGroupDialog(final Activity activity, final HostCallbacks host, final Models.GroupItem editing) {
        final Dialog dialog = createCosmosDialog(activity);
        LinearLayout card = makeDialogCard(activity, 460);

        TextView title = new TextView(activity);
        title.setText(editing != null ? "管理群聊" : "新建星空协作群");
        title.setTextColor(StudioTheme.TEXT_PRIMARY);
        title.setTextSize(TypedValue.COMPLEX_UNIT_SP, 19f);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        card.addView(title);

        TextView sub = new TextView(activity);
        sub.setText("勾选入群伙伴，发消息时全群成员可接力讨论，也可 @ 点名某位伙伴。");
        sub.setTextColor(StudioTheme.TEXT_SECONDARY);
        sub.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
        sub.setPadding(0, StudioTheme.dp(activity, 4), 0, StudioTheme.dp(activity, 12));
        card.addView(sub);

        final EditText nameInput = StudioTheme.styledInput(activity, "群聊名称，例如：产品方案评审组");
        nameInput.setSingleLine(true);
        if (editing != null) nameInput.setText(editing.name);
        card.addView(nameInput);

        final Set<String> chosen = new HashSet<>();
        if (editing != null) chosen.addAll(editing.members);

        ScrollView scroll = new ScrollView(activity);
        LinearLayout list = new LinearLayout(activity);
        list.setOrientation(LinearLayout.VERTICAL);
        scroll.addView(list);
        LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, StudioTheme.dp(activity, 240));
        slp.topMargin = StudioTheme.dp(activity, 12);
        card.addView(scroll, slp);

        for (int i = 0; i < host.roles().size(); i++) {
            final Models.RoleItem role = host.roles().get(i);
            final LinearLayout row = new LinearLayout(activity);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(StudioTheme.dp(activity, 10), StudioTheme.dp(activity, 9),
                    StudioTheme.dp(activity, 12), StudioTheme.dp(activity, 9));

            AvatarView av = new AvatarView(activity).setRole(role);
            row.addView(av, new LinearLayout.LayoutParams(StudioTheme.dp(activity, 36), StudioTheme.dp(activity, 36)));

            LinearLayout copy = new LinearLayout(activity);
            copy.setOrientation(LinearLayout.VERTICAL);
            copy.setPadding(StudioTheme.dp(activity, 10), 0, StudioTheme.dp(activity, 8), 0);
            TextView rName = new TextView(activity);
            rName.setText(role.name);
            rName.setTextColor(StudioTheme.TEXT_PRIMARY);
            rName.setTypeface(Typeface.DEFAULT_BOLD);
            rName.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f);
            TextView rDesc = new TextView(activity);
            rDesc.setText(role.description);
            rDesc.setTextColor(StudioTheme.TEXT_SECONDARY);
            rDesc.setSingleLine(true);
            rDesc.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
            copy.addView(rName);
            copy.addView(rDesc);
            row.addView(copy, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

            final TextView checkMark = new TextView(activity);
            checkMark.setGravity(Gravity.CENTER);
            checkMark.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
            checkMark.setTypeface(Typeface.DEFAULT_BOLD);
            row.addView(checkMark, new LinearLayout.LayoutParams(StudioTheme.dp(activity, 26), StudioTheme.dp(activity, 26)));

            final Runnable syncVisual = () -> {
                boolean on = chosen.contains(role.id);
                row.setBackground(StudioTheme.rippleCard(activity,
                        on ? StudioTheme.NEBULA_SOFT : StudioTheme.PANEL_SECONDARY,
                        on ? StudioTheme.NEBULA_END : StudioTheme.BORDER_SUBTLE, 12f, 1f));
                checkMark.setText(on ? "✓" : "");
                checkMark.setTextColor(StudioTheme.BUBBLE_TEXT);
                checkMark.setBackground(StudioTheme.roundRect(activity,
                        on ? StudioTheme.NEBULA_END : StudioTheme.CARD_SLATE,
                        on ? 0 : StudioTheme.BORDER, 8f, 1f));
            };
            syncVisual.run();
            StudioTheme.attachTouchSpring(row);
            row.setOnClickListener(v -> {
                if (chosen.contains(role.id)) chosen.remove(role.id);
                else chosen.add(role.id);
                syncVisual.run();
            });

            LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            if (i > 0) rlp.topMargin = StudioTheme.dp(activity, 6);
            list.addView(row, rlp);
        }

        final TextView notice = new TextView(activity);
        notice.setTextColor(StudioTheme.ERROR_TEXT);
        notice.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
        notice.setVisibility(View.GONE);
        LinearLayout.LayoutParams nlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        nlp.topMargin = StudioTheme.dp(activity, 8);
        card.addView(notice, nlp);

        LinearLayout actions = new LinearLayout(activity);
        actions.setOrientation(LinearLayout.HORIZONTAL);
        actions.setGravity(Gravity.END | Gravity.CENTER_VERTICAL);
        LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        alp.topMargin = StudioTheme.dp(activity, 14);

        if (editing == null) {
            TextView askLead = StudioTheme.pillButton(activity, "请总管挑人组队",
                    StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 999f);
            askLead.setOnClickListener(v -> {
                String gName = nameInput.getText().toString().trim();
                dialog.dismiss();
                host.onAskLeadBuildTeam(gName);
            });
            actions.addView(askLead);
        }

        View spacer = new View(activity);
        actions.addView(spacer, new LinearLayout.LayoutParams(0, 1, 1f));

        TextView cancelBtn = StudioTheme.pillButton(activity, "取消",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 999f);
        cancelBtn.setOnClickListener(v -> dialog.dismiss());
        actions.addView(cancelBtn);

        final TextView saveBtn = StudioTheme.nebulaButton(activity, editing != null ? "保存群聊" : "创建群聊", 999f);
        LinearLayout.LayoutParams sblp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        sblp.leftMargin = StudioTheme.dp(activity, 8);
        actions.addView(saveBtn, sblp);

        saveBtn.setOnClickListener(v -> {
            final String gName = nameInput.getText().toString().trim();
            if (gName.isEmpty()) {
                notice.setText("请填写群聊名称。");
                notice.setVisibility(View.VISIBLE);
                return;
            }
            if (chosen.isEmpty()) {
                notice.setText("请至少选择一位群成员。");
                notice.setVisibility(View.VISIBLE);
                return;
            }
            saveBtn.setEnabled(false);
            notice.setVisibility(View.GONE);
            final List<String> orderedMembers = new ArrayList<>();
            for (Models.RoleItem r : host.roles()) {
                if (chosen.contains(r.id)) orderedMembers.add(r.id);
            }
            host.executor().execute(() -> {
                try {
                    JSONObject req = new JSONObject()
                            .put("name", gName)
                            .put("members", new JSONArray(orderedMembers));
                    if (editing != null) req.put("id", editing.id);
                    JSONObject res = host.link().request("/api/groups", req, true);
                    final Models.GroupItem saved = Models.GroupItem.fromJson(res);
                    host.mainHandler().post(() -> {
                        dialog.dismiss();
                        host.onGroupSaved(saved, editing != null);
                    });
                } catch (Exception e) {
                    host.mainHandler().post(() -> {
                        saveBtn.setEnabled(true);
                        notice.setText(host.reason(e));
                        notice.setVisibility(View.VISIBLE);
                    });
                }
            });
        });

        card.addView(actions, alp);
        presentDialogCard(dialog, card);
    }

    /**
     * 原生接力服务器国产大模型配置 Dialog（GET / POST /api/server-model）。
     */
    static void showServerModelDialog(final Activity activity, final HostCallbacks host) {
        final Dialog dialog = createCosmosDialog(activity);
        LinearLayout card = makeDialogCard(activity, 490);

        TextView title = new TextView(activity);
        title.setText("🔑 官方 API 与接力模型配置");
        title.setTextColor(StudioTheme.TEXT_PRIMARY);
        title.setTextSize(TypedValue.COMPLEX_UNIT_SP, 19f);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        card.addView(title);

        TextView sub = new TextView(activity);
        sub.setText("选择模型厂商自动对齐官方地址；内置常用型号可直接点选，填好 API Key 后还可点「🔄 获取模型」实时拉取。");
        sub.setTextColor(StudioTheme.TEXT_SECONDARY);
        sub.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.6f);
        sub.setPadding(0, StudioTheme.dp(activity, 4), 0, StudioTheme.dp(activity, 10));
        card.addView(sub);

        HorizontalScrollView presetScroll = new HorizontalScrollView(activity);
        presetScroll.setHorizontalScrollBarEnabled(false);
        final LinearLayout presetRow = new LinearLayout(activity);
        presetRow.setOrientation(LinearLayout.HORIZONTAL);
        presetScroll.addView(presetRow);
        card.addView(presetScroll);

        LinearLayout modelBar = new LinearLayout(activity);
        modelBar.setOrientation(LinearLayout.HORIZONTAL);
        modelBar.setGravity(Gravity.CENTER_VERTICAL);
        LinearLayout.LayoutParams mblp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        mblp.topMargin = StudioTheme.dp(activity, 10);

        final HorizontalScrollView modelChipsScroll = new HorizontalScrollView(activity);
        modelChipsScroll.setHorizontalScrollBarEnabled(false);
        final LinearLayout modelChipsRow = new LinearLayout(activity);
        modelChipsRow.setOrientation(LinearLayout.HORIZONTAL);
        modelChipsScroll.addView(modelChipsRow);
        modelBar.addView(modelChipsScroll, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        final TextView fetchModelsBtn = StudioTheme.pillButton(activity, "🔄 获取模型",
                StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL, 999f);
        LinearLayout.LayoutParams fblp = new LinearLayout.LayoutParams(-2, -2);
        fblp.leftMargin = StudioTheme.dp(activity, 8);
        modelBar.addView(fetchModelsBtn, fblp);
        card.addView(modelBar, mblp);

        final EditText modelEt = StudioTheme.styledInput(activity, "模型型号（跟随上方点选，也可手填）");
        modelEt.setSingleLine(true);
        LinearLayout.LayoutParams mlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        mlp.topMargin = StudioTheme.dp(activity, 8);
        card.addView(modelEt, mlp);

        final EditText endpointEt = StudioTheme.styledInput(activity, "官方 API 地址（选厂商已自动对齐）");
        endpointEt.setSingleLine(true);
        LinearLayout.LayoutParams elp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        elp.topMargin = StudioTheme.dp(activity, 8);
        card.addView(endpointEt, elp);

        final EditText keyEt = StudioTheme.styledInput(activity, "直接填写该厂商 API Key");
        keyEt.setSingleLine(true);
        keyEt.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
        LinearLayout.LayoutParams klp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        klp.topMargin = StudioTheme.dp(activity, 8);
        card.addView(keyEt, klp);

        final TextView keyStateTv = new TextView(activity);
        keyStateTv.setTextColor(StudioTheme.TEXT_MUTED);
        keyStateTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
        keyStateTv.setText("正在读取服务器配置…");
        keyStateTv.setPadding(0, StudioTheme.dp(activity, 6), 0, 0);
        card.addView(keyStateTv);

        final TextView noticeTv = new TextView(activity);
        noticeTv.setTextColor(StudioTheme.ERROR_TEXT);
        noticeTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.6f);
        noticeTv.setVisibility(View.GONE);
        noticeTv.setPadding(0, StudioTheme.dp(activity, 6), 0, 0);
        card.addView(noticeTv);

        LinearLayout actions = new LinearLayout(activity);
        actions.setOrientation(LinearLayout.HORIZONTAL);
        actions.setGravity(Gravity.END | Gravity.CENTER_VERTICAL);
        LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        alp.topMargin = StudioTheme.dp(activity, 14);

        TextView cancelBtn = StudioTheme.pillButton(activity, "关闭",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_SECONDARY, 999f);
        cancelBtn.setOnClickListener(v -> dialog.dismiss());
        actions.addView(cancelBtn);

        final TextView saveBtn = StudioTheme.nebulaButton(activity, "保存并生效", 999f);
        LinearLayout.LayoutParams sblp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        sblp.leftMargin = StudioTheme.dp(activity, 8);
        actions.addView(saveBtn, sblp);
        card.addView(actions, alp);

        final String[] selectedProvider = new String[]{"deepseek"};
        final Map<String, String[]> presets = new LinkedHashMap<>();
        final Map<String, List<String>> presetModels = new LinkedHashMap<>();
        final List<String> activeModels = new ArrayList<>();

        final Runnable renderModelChips = new Runnable() {
            @Override
            public void run() {
                modelChipsRow.removeAllViews();
                String cur = modelEt.getText().toString().trim();
                int idx = 0;
                for (final String mid : activeModels) {
                    boolean active = mid.equals(cur);
                    TextView chip = StudioTheme.pillButton(activity, mid,
                            active ? StudioTheme.NEBULA_SOFT : StudioTheme.PANEL_SECONDARY,
                            active ? StudioTheme.NEBULA_END : StudioTheme.BORDER_SUBTLE,
                            active ? StudioTheme.TEXT_PRIMARY : StudioTheme.TEXT_SECONDARY,
                            999f);
                    chip.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.8f);
                    chip.setOnClickListener(v -> {
                        modelEt.setText(mid);
                        run();
                    });
                    LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(-2, -2);
                    if (idx++ > 0) clp.leftMargin = StudioTheme.dp(activity, 6);
                    modelChipsRow.addView(chip, clp);
                }
            }
        };

        final Runnable renderChips = new Runnable() {
            @Override
            public void run() {
                presetRow.removeAllViews();
                int idx = 0;
                for (Map.Entry<String, String[]> entry : presets.entrySet()) {
                    final String pid = entry.getKey();
                    final String[] meta = entry.getValue(); // [name, endpoint, model]
                    boolean active = pid.equals(selectedProvider[0]);
                    TextView chip = StudioTheme.pillButton(activity, meta[0],
                            active ? StudioTheme.NEBULA_SOFT : StudioTheme.PANEL_SECONDARY,
                            active ? StudioTheme.NEBULA_END : StudioTheme.BORDER_SUBTLE,
                            active ? StudioTheme.TEXT_PRIMARY : StudioTheme.TEXT_SECONDARY,
                            999f);
                    chip.setOnClickListener(v -> {
                        selectedProvider[0] = pid;
                        endpointEt.setText(meta[1]);
                        if (!meta[2].isEmpty()) modelEt.setText(meta[2]);
                        activeModels.clear();
                        List<String> builtIn = presetModels.get(pid);
                        if (builtIn != null) activeModels.addAll(builtIn);
                        renderModelChips.run();
                        run();
                    });
                    LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(
                            ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                    if (idx++ > 0) clp.leftMargin = StudioTheme.dp(activity, 8);
                    presetRow.addView(chip, clp);
                }
            }
        };

        fetchModelsBtn.setOnClickListener(v -> {
            fetchModelsBtn.setEnabled(false);
            noticeTv.setVisibility(View.VISIBLE);
            noticeTv.setTextColor(StudioTheme.CELESTIAL);
            noticeTv.setText("⏳ 正在从官方接口拉取最新可用模型…");
            final String prov = selectedProvider[0];
            final String ep = endpointEt.getText().toString().trim();
            final String key = keyEt.getText().toString().trim();
            host.executor().execute(() -> {
                try {
                    JSONObject res = host.link().request("/api/provider-models", new JSONObject()
                            .put("provider", prov)
                            .put("endpoint", ep)
                            .put("key", key), true);
                    JSONArray arr = res.optJSONArray("models");
                    final List<String> fetched = new ArrayList<>();
                    if (arr != null) {
                        for (int i = 0; i < arr.length(); i++) {
                            String m = arr.optString(i, "").trim();
                            if (!m.isEmpty()) fetched.add(m);
                        }
                    }
                    host.mainHandler().post(() -> {
                        fetchModelsBtn.setEnabled(true);
                        if (!dialog.isShowing()) return;
                        if (!fetched.isEmpty()) {
                            activeModels.clear();
                            activeModels.addAll(fetched);
                            String cur = modelEt.getText().toString().trim();
                            if (!fetched.contains(cur)) modelEt.setText(fetched.get(0));
                            renderModelChips.run();
                            noticeTv.setTextColor(StudioTheme.CELESTIAL);
                            noticeTv.setText("✓ 已实时获取 " + fetched.size() + " 个可用模型，可在上方直接点选！");
                        }
                    });
                } catch (Exception e) {
                    host.mainHandler().post(() -> {
                        fetchModelsBtn.setEnabled(true);
                        if (!dialog.isShowing()) return;
                        noticeTv.setTextColor(StudioTheme.ERROR_TEXT);
                        noticeTv.setText(host.reason(e));
                    });
                }
            });
        });

        host.executor().execute(() -> {
            try {
                final JSONObject cfg = host.link().request("/api/server-model", null, true);
                host.mainHandler().post(() -> {
                    if (!dialog.isShowing()) return;
                    selectedProvider[0] = cfg.optString("provider", "deepseek");
                    JSONObject provs = cfg.optJSONObject("providers");
                    if (provs != null) {
                        Iterator<String> keys = provs.keys();
                        while (keys.hasNext()) {
                            String k = keys.next();
                            JSONObject p = provs.optJSONObject(k);
                            if (p != null) {
                                presets.put(k, new String[]{
                                        p.optString("name", k),
                                        p.optString("endpoint", ""),
                                        p.optString("model", "")
                                });
                                List<String> ml = new ArrayList<>();
                                JSONArray ma = p.optJSONArray("models");
                                if (ma != null) {
                                    for (int i = 0; i < ma.length(); i++) {
                                        String mv = ma.optString(i, "").trim();
                                        if (!mv.isEmpty()) ml.add(mv);
                                    }
                                }
                                presetModels.put(k, ml);
                            }
                        }
                    }
                    endpointEt.setText(cfg.optString("endpoint", ""));
                    modelEt.setText(cfg.optString("model", ""));
                    activeModels.clear();
                    List<String> initModels = presetModels.get(selectedProvider[0]);
                    if (initModels != null) activeModels.addAll(initModels);
                    boolean keyOk = cfg.optBoolean("key_configured", false);
                    keyEt.setHint(keyOk ? "服务器端已保存密钥（留空沿用）" : "直接填写该厂商 API Key");
                    keyStateTv.setText(keyOk ? "✓ 服务器已安全保存 API Key，留空将沿用原密钥。" : "首次使用直接粘贴 API Key 即可。");
                    renderChips.run();
                    renderModelChips.run();
                });
            } catch (Exception e) {
                host.mainHandler().post(() -> {
                    if (!dialog.isShowing()) return;
                    noticeTv.setTextColor(StudioTheme.ERROR_TEXT);
                    noticeTv.setText(host.reason(e));
                    noticeTv.setVisibility(View.VISIBLE);
                });
            }
        });

        saveBtn.setOnClickListener(v -> {
            saveBtn.setEnabled(false);
            noticeTv.setVisibility(View.GONE);
            final String prov = selectedProvider[0];
            final String ep = endpointEt.getText().toString().trim();
            final String mdl = modelEt.getText().toString().trim();
            final String key = keyEt.getText().toString().trim();
            host.executor().execute(() -> {
                try {
                    JSONObject req = new JSONObject()
                            .put("provider", prov)
                            .put("endpoint", ep)
                            .put("model", mdl)
                            .put("key", key);
                    host.link().request("/api/server-model", req, true);
                    host.mainHandler().post(() -> {
                        dialog.dismiss();
                        host.onServerModelSaved();
                    });
                } catch (Exception e) {
                    host.mainHandler().post(() -> {
                        saveBtn.setEnabled(true);
                        noticeTv.setText(host.reason(e));
                        noticeTv.setVisibility(View.VISIBLE);
                    });
                }
            });
        });

        presentDialogCard(dialog, card);
    }

    /**
     * 原生聊天权限与路由设置 Dialog。
     */
    static void showAccessDialog(final Activity activity, final HostCallbacks host,
                                 boolean initLocal, boolean initCloudTools, boolean initEdits,
                                 String currentScopeSummary) {
        final Dialog dialog = createCosmosDialog(activity);
        LinearLayout card = makeDialogCard(activity, 440);

        TextView title = new TextView(activity);
        title.setText("聊天与本机工具权限");
        title.setTextColor(StudioTheme.TEXT_PRIMARY);
        title.setTextSize(TypedValue.COMPLEX_UNIT_SP, 18.5f);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        card.addView(title);

        TextView scopeTv = new TextView(activity);
        scopeTv.setText(currentScopeSummary);
        scopeTv.setTextColor(StudioTheme.CELESTIAL);
        scopeTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        scopeTv.setPadding(0, StudioTheme.dp(activity, 4), 0, StudioTheme.dp(activity, 12));
        card.addView(scopeTv);

        final boolean[] state = new boolean[]{initLocal, initCloudTools, initEdits};
        String[][] items = new String[][]{
                {"仅使用电脑本地模型", "开启后对话仅发往电脑本机离线模型，不经过外部云端接口。"},
                {"允许回传本机工具结果", "允许成员读取工作区只读信息并将结果用于回答。"},
                {"允许申请文件改动或命令", "允许成员发起写文件或执行命令申请（每次仍需你点击批准）。"}
        };

        final Runnable[] refreshers = new Runnable[3];
        for (int i = 0; i < 3; i++) {
            final int idx = i;
            final LinearLayout row = new LinearLayout(activity);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(StudioTheme.dp(activity, 12), StudioTheme.dp(activity, 11),
                    StudioTheme.dp(activity, 12), StudioTheme.dp(activity, 11));

            LinearLayout copy = new LinearLayout(activity);
            copy.setOrientation(LinearLayout.VERTICAL);
            TextView t = new TextView(activity);
            t.setText(items[i][0]);
            t.setTextColor(StudioTheme.TEXT_PRIMARY);
            t.setTypeface(Typeface.DEFAULT_BOLD);
            t.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f);
            TextView d = new TextView(activity);
            d.setText(items[i][1]);
            d.setTextColor(StudioTheme.TEXT_SECONDARY);
            d.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
            d.setPadding(0, StudioTheme.dp(activity, 3), StudioTheme.dp(activity, 8), 0);
            copy.addView(t);
            copy.addView(d);
            row.addView(copy, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

            final TextView toggleBadge = new TextView(activity);
            toggleBadge.setGravity(Gravity.CENTER);
            toggleBadge.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
            toggleBadge.setTypeface(Typeface.DEFAULT_BOLD);
            toggleBadge.setPadding(StudioTheme.dp(activity, 10), StudioTheme.dp(activity, 5),
                    StudioTheme.dp(activity, 10), StudioTheme.dp(activity, 5));
            row.addView(toggleBadge);

            refreshers[i] = () -> {
                boolean on = state[idx];
                row.setBackground(StudioTheme.rippleCard(activity,
                        on ? StudioTheme.NEBULA_SOFT : StudioTheme.PANEL_SECONDARY,
                        on ? StudioTheme.NEBULA_END : StudioTheme.BORDER_SUBTLE, 12f, 1f));
                toggleBadge.setText(on ? "已开启" : "已关闭");
                toggleBadge.setTextColor(on ? StudioTheme.BUBBLE_TEXT : StudioTheme.TEXT_MUTED);
                toggleBadge.setBackground(StudioTheme.roundRect(activity,
                        on ? StudioTheme.NEBULA_END : StudioTheme.CARD_SLATE,
                        on ? 0 : StudioTheme.BORDER, 999f, 1f));
            };
            refreshers[i].run();
            StudioTheme.attachTouchSpring(row);
            row.setOnClickListener(v -> {
                state[idx] = !state[idx];
                if (idx == 2 && state[2] && !state[0] && !state[1]) {
                    state[1] = true;
                }
                for (Runnable r : refreshers) if (r != null) r.run();
                host.onAccessChanged(state[0], state[1], state[2]);
            });

            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            if (i > 0) lp.topMargin = StudioTheme.dp(activity, 8);
            card.addView(row, lp);
        }

        TextView doneBtn = StudioTheme.nebulaButton(activity, "完成", 999f);
        LinearLayout.LayoutParams dlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        dlp.gravity = Gravity.END;
        dlp.topMargin = StudioTheme.dp(activity, 16);
        doneBtn.setOnClickListener(v -> dialog.dismiss());
        card.addView(doneBtn, dlp);

        presentDialogCard(dialog, card);
    }

    /**
     * 原生「小伴记忆本」弹窗（GET / POST /api/memories）：支持分类添加、置顶与删除。
     */
    static void showMemoryDialog(final Activity activity, final HostCallbacks host) {
        final Dialog dialog = createCosmosDialog(activity);
        LinearLayout card = makeDialogCard(activity, 500);

        TextView title = new TextView(activity);
        title.setText("🧠 小伴记忆本");
        title.setTextColor(StudioTheme.TEXT_PRIMARY);
        title.setTextSize(TypedValue.COMPLEX_UNIT_SP, 19f);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        card.addView(title);

        TextView sub = new TextView(activity);
        sub.setText("文字聊天和打语音电话都会记住这里的内容；在聊天里说「记住我叫…」也会自动收进来。");
        sub.setTextColor(StudioTheme.TEXT_SECONDARY);
        sub.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.2f);
        sub.setPadding(0, StudioTheme.dp(activity, 4), 0, StudioTheme.dp(activity, 12));
        card.addView(sub);

        final String[] cats = new String[]{"称呼与身份", "喜好与习惯", "正在做的事", "通话要点", "其他"};
        final int[] catIdx = new int[]{0};

        LinearLayout addRow = new LinearLayout(activity);
        addRow.setGravity(Gravity.CENTER_VERTICAL);
        final TextView catBtn = StudioTheme.pillButton(activity, cats[0] + " ▾",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.CELESTIAL, 12f);
        catBtn.setOnClickListener(v -> {
            catIdx[0] = (catIdx[0] + 1) % cats.length;
            catBtn.setText(cats[catIdx[0]] + " ▾");
        });
        addRow.addView(catBtn);

        final EditText memInput = StudioTheme.styledInput(activity, "例如：以后叫我阿星…");
        LinearLayout.LayoutParams mlp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        mlp.leftMargin = StudioTheme.dp(activity, 6);
        mlp.rightMargin = StudioTheme.dp(activity, 6);
        addRow.addView(memInput, mlp);

        final TextView addBtn = StudioTheme.nebulaButton(activity, "记住", 14f);
        addRow.addView(addBtn);
        card.addView(addRow);

        final TextView statusTv = new TextView(activity);
        statusTv.setTextColor(StudioTheme.TEXT_MUTED);
        statusTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f);
        statusTv.setPadding(0, StudioTheme.dp(activity, 6), 0, StudioTheme.dp(activity, 8));
        card.addView(statusTv);

        ScrollView scroll = new ScrollView(activity);
        final LinearLayout listBox = new LinearLayout(activity);
        listBox.setOrientation(LinearLayout.VERTICAL);
        scroll.addView(listBox);
        LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, StudioTheme.dp(activity, 280));
        card.addView(scroll, slp);

        final Runnable[] renderHolder = new Runnable[1];
        final List<JSONObject> itemsRef = new ArrayList<>();
        renderHolder[0] = () -> {
            listBox.removeAllViews();
            if (itemsRef.isEmpty()) {
                TextView empty = new TextView(activity);
                empty.setText("记忆本还是空的哦 ✨\n在上面写下希望小伴记住的昵称、习惯或目标吧！");
                empty.setTextColor(StudioTheme.TEXT_MUTED);
                empty.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.8f);
                empty.setGravity(Gravity.CENTER);
                empty.setPadding(0, StudioTheme.dp(activity, 26), 0, StudioTheme.dp(activity, 26));
                listBox.addView(empty);
                return;
            }
            for (final JSONObject item : itemsRef) {
                final String id = item.optString("id", "");
                String cat = item.optString("category", "其他");
                String content = item.optString("content", "");
                String src = item.optString("source", "手动记录");
                boolean pinned = item.optBoolean("pinned", false);

                LinearLayout row = new LinearLayout(activity);
                row.setOrientation(LinearLayout.VERTICAL);
                row.setBackground(StudioTheme.roundRect(activity,
                        pinned ? StudioTheme.NEBULA_SOFT : StudioTheme.PANEL_SECONDARY,
                        pinned ? StudioTheme.CELESTIAL_BORDER : StudioTheme.BORDER_SUBTLE, 12f, 1f));
                int rp = StudioTheme.dp(activity, 11);
                row.setPadding(rp, StudioTheme.dp(activity, 8), rp, StudioTheme.dp(activity, 8));

                LinearLayout head = new LinearLayout(activity);
                head.setGravity(Gravity.CENTER_VERTICAL);
                head.addView(StudioTheme.makeBadge(activity, cat, StudioTheme.CELESTIAL_BG, StudioTheme.CELESTIAL_BORDER, StudioTheme.CELESTIAL));
                TextView srcTv = new TextView(activity);
                srcTv.setText(" · " + src);
                srcTv.setTextColor(StudioTheme.TEXT_MUTED);
                srcTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11f);
                head.addView(srcTv, new LinearLayout.LayoutParams(0, -2, 1f));

                TextView pinBtn = StudioTheme.pillButton(activity, pinned ? "📌 已置顶" : "📌",
                        StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, pinned ? StudioTheme.CELESTIAL : StudioTheme.TEXT_MUTED, 9f);
                pinBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11f);
                pinBtn.setOnClickListener(v -> host.executor().execute(() -> {
                    try {
                        JSONObject res = host.link().request("/api/memories",
                                new JSONObject().put("action", "pin").put("id", id), true);
                        JSONArray arr = res.optJSONArray("memories");
                        host.mainHandler().post(() -> {
                            itemsRef.clear();
                            if (arr != null) for (int i = 0; i < arr.length(); i++) if (arr.optJSONObject(i) != null) itemsRef.add(arr.optJSONObject(i));
                            renderHolder[0].run();
                        });
                    } catch (Exception ignored) {}
                }));
                head.addView(pinBtn);

                TextView delBtn = StudioTheme.pillButton(activity, "🗑️",
                        StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_MUTED, 9f);
                delBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11f);
                LinearLayout.LayoutParams dlp2 = new LinearLayout.LayoutParams(-2, -2);
                dlp2.leftMargin = StudioTheme.dp(activity, 5);
                delBtn.setOnClickListener(v -> host.executor().execute(() -> {
                    try {
                        JSONObject res = host.link().request("/api/memories",
                                new JSONObject().put("action", "delete").put("id", id), true);
                        JSONArray arr = res.optJSONArray("memories");
                        host.mainHandler().post(() -> {
                            itemsRef.clear();
                            if (arr != null) for (int i = 0; i < arr.length(); i++) if (arr.optJSONObject(i) != null) itemsRef.add(arr.optJSONObject(i));
                            renderHolder[0].run();
                        });
                    } catch (Exception ignored) {}
                }));
                head.addView(delBtn, dlp2);
                row.addView(head);

                TextView bodyTv = new TextView(activity);
                bodyTv.setText(content);
                bodyTv.setTextColor(StudioTheme.TEXT_PRIMARY);
                bodyTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.2f);
                bodyTv.setPadding(0, StudioTheme.dp(activity, 5), 0, 0);
                row.addView(bodyTv);

                LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(-1, -2);
                rlp.bottomMargin = StudioTheme.dp(activity, 7);
                listBox.addView(row, rlp);
            }
        };

        addBtn.setOnClickListener(v -> {
            final String txt = memInput.getText().toString().trim();
            if (txt.isEmpty()) return;
            addBtn.setEnabled(false);
            host.executor().execute(() -> {
                try {
                    JSONObject res = host.link().request("/api/memories",
                            new JSONObject().put("action", "add").put("category", cats[catIdx[0]]).put("content", txt), true);
                    JSONArray arr = res.optJSONArray("memories");
                    host.mainHandler().post(() -> {
                        addBtn.setEnabled(true);
                        memInput.setText("");
                        statusTv.setText("✓ 已记入小伴记忆本！");
                        statusTv.setTextColor(StudioTheme.CELESTIAL);
                        itemsRef.clear();
                        if (arr != null) for (int i = 0; i < arr.length(); i++) if (arr.optJSONObject(i) != null) itemsRef.add(arr.optJSONObject(i));
                        renderHolder[0].run();
                    });
                } catch (Exception e) {
                    host.mainHandler().post(() -> {
                        addBtn.setEnabled(true);
                        statusTv.setText(host.reason(e));
                        statusTv.setTextColor(StudioTheme.ERROR_TEXT);
                    });
                }
            });
        });

        TextView doneBtn = StudioTheme.pillButton(activity, "完成",
                StudioTheme.PANEL_SECONDARY, StudioTheme.BORDER_SUBTLE, StudioTheme.TEXT_PRIMARY, 999f);
        LinearLayout.LayoutParams dlp = new LinearLayout.LayoutParams(-2, -2);
        dlp.gravity = Gravity.END;
        dlp.topMargin = StudioTheme.dp(activity, 12);
        doneBtn.setOnClickListener(v -> dialog.dismiss());
        card.addView(doneBtn, dlp);

        presentDialogCard(dialog, card);
        host.executor().execute(() -> {
            try {
                JSONObject res = host.link().request("/api/memories", null, true);
                JSONArray arr = res.optJSONArray("memories");
                host.mainHandler().post(() -> {
                    itemsRef.clear();
                    if (arr != null) for (int i = 0; i < arr.length(); i++) if (arr.optJSONObject(i) != null) itemsRef.add(arr.optJSONObject(i));
                    renderHolder[0].run();
                });
            } catch (Exception ignored) {}
        });
    }

    static Dialog createCosmosDialog(Activity activity) {
        Dialog dialog = new Dialog(activity);
        dialog.requestWindowFeature(Window.FEATURE_NO_TITLE);
        if (dialog.getWindow() != null) {
            dialog.getWindow().setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            dialog.getWindow().addFlags(WindowManager.LayoutParams.FLAG_DIM_BEHIND);
            dialog.getWindow().setDimAmount(0.68f);
        }
        return dialog;
    }

    static LinearLayout makeDialogCard(Activity activity, int maxWidthDp) {
        LinearLayout card = new LinearLayout(activity);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setPadding(StudioTheme.dp(activity, 22), StudioTheme.dp(activity, 20),
                StudioTheme.dp(activity, 22), StudioTheme.dp(activity, 20));
        card.setBackground(StudioTheme.roundRect(activity, StudioTheme.CARD_SLATE, StudioTheme.BORDER, 20f, 1.2f));
        int screenW = activity.getResources().getDisplayMetrics().widthPixels;
        int w = Math.min(screenW - StudioTheme.dp(activity, 32), StudioTheme.dp(activity, maxWidthDp));
        card.setLayoutParams(new FrameLayout.LayoutParams(w, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.CENTER));
        return card;
    }

    static void presentDialogCard(Dialog dialog, View card) {
        FrameLayout wrap = new FrameLayout(dialog.getContext());
        wrap.addView(card);
        dialog.setContentView(wrap);
        card.setScaleX(0.94f);
        card.setScaleY(0.94f);
        card.setAlpha(0f);
        dialog.show();
        card.animate()
                .scaleX(1f)
                .scaleY(1f)
                .alpha(1f)
                .setDuration(210L)
                .setInterpolator(StudioTheme.ENTER_INTERP)
                .start();
    }
}
