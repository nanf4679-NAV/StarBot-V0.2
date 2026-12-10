package app.agy.workbench;

import android.animation.TimeInterpolator;
import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.text.SpannableStringBuilder;
import android.text.Spanned;
import android.text.style.BackgroundColorSpan;
import android.text.style.ForegroundColorSpan;
import android.text.style.StyleSpan;
import android.text.style.TypefaceSpan;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.animation.DecelerateInterpolator;
import android.view.animation.OvershootInterpolator;
import android.widget.EditText;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.TextView;
import java.util.Locale;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Starry Cosmos 深邃神秘星空色板、原生渐变控件工厂、60/120fps 丝滑动效与富文本 Markdown 渲染器。
 * 严格遵循零绿色规范。
 */
final class StudioTheme {
    private StudioTheme() {}

    // 1. 全局深邃神秘星空色板（零绿色）
    static final int STATUS_BAR = 0xFF070A16;         // 状态栏深空底 #070A16
    static final int STAGE_TOP = 0xFF090D1C;          // 舞台深空顶色 #090D1C
    static final int STAGE_BOTTOM = 0xFF0D132B;       // 舞台深空底色 #0D132B
    static final int NAV_RAIL = 0xFF060913;           // 最左深渊星轨栏 #060913
    static final int NAV_ACTIVE = 0xFF1A2142;         // 导航选中态 #1A2142
    static final int SIDEBAR_BG = 0xFF0E1429;         // 左侧星云会话栏 #0E1429
    static final int SIDEBAR_DIVIDER = 0xFF1E294F;    // 分割线 #1E294F

    static final int CARD_SLATE = 0xFF151D3B;         // 卡片与助手气泡 #151D3B
    static final int CARD_ELEVATED = 0xFF192347;      // 悬浮卡片深星岩
    static final int PANEL_SECONDARY = 0xFF111833;    // 次级面板 #111833
    static final int CODE_BG = 0xFF0B1024;            // 代码块深渊底
    static final int BORDER = 0xFF273469;             // 卡片主描边 #273469
    static final int BORDER_SUBTLE = 0xFF1E294F;      // 次级描边 #1E294F
    static final int BORDER_GLOW = 0xFF4338CA;        // 星云发光描边

    // 主强调色 & 用户发送气泡（星云紫蓝渐变）
    static final int NEBULA_START = 0xFF5B4CF5;       // #5B4CF5
    static final int NEBULA_END = 0xFF7C5CFF;         // #7C5CFF
    static final int NEBULA_SOFT = 0xFF1E1B4B;        // 星云紫浅衬底
    static final int NEBULA_BORDER = 0xFF4C3FD9;      // 星云紫描边
    static final int BUBBLE_TEXT = 0xFFF4F6FF;        // 用户气泡纯白字 #F4F6FF

    // 小伴语音 & 辅助高光（星河冰蓝）
    static final int CELESTIAL = 0xFF38BDF8;          // #38BDF8
    static final int CELESTIAL_INDIGO = 0xFF5B8DEF;   // #5B8DEF
    static final int CELESTIAL_BG = 0xFF142448;       // #142448
    static final int CELESTIAL_BORDER = 0xFF26498A;

    // 派单 / 协作强调色（星芒琥珀紫）
    static final int STARLIGHT_GOLD = 0xFFF59E0B;     // #F59E0B
    static final int STARLIGHT_ROSE = 0xFFC084FC;     // #C084FC
    static final int ASSIGN_BG = 0xFF251D3D;          // #251D3D
    static final int ASSIGN_BORDER = 0xFF4D3880;

    // 交付 / 验收卡片（深空星辉蓝紫，零绿色）
    static final int WORK_BG = 0xFF162044;
    static final int WORK_BORDER = 0xFF39519E;
    static final int VERIFY_BG = 0xFF181F3E;
    static final int VERIFY_BORDER = 0xFF3D4B85;

    // 在线状态圆点
    static final int DOT_ONLINE = 0xFF818CF8;         // 星光蓝紫 #818CF8
    static final int DOT_ICE = 0xFF38BDF8;            // 星河冰蓝 #38BDF8

    // 等待电脑上线卡片（深星金）
    static final int WAITING_BG = 0xFF261F14;         // #261F14
    static final int WAITING_BORDER = 0xFF8A6826;     // #8A6826
    static final int WAITING_TEXT = 0xFFFCD34D;       // #FCD34D

    // 错误卡片（绯红星云）
    static final int ERROR_BG = 0xFF2B1422;
    static final int ERROR_BORDER = 0xFF88294B;
    static final int ERROR_TEXT = 0xFFFDA4AF;

    // 文字层级
    static final int TEXT_PRIMARY = 0xFFEEF2FF;       // 星光白 #EEF2FF
    static final int TEXT_SECONDARY = 0xFF9AA6CC;     // 次级月银 #9AA6CC
    static final int TEXT_MUTED = 0xFF68759E;         // 星雾灰蓝 #68759E

    // 2. 动画插值器
    static final TimeInterpolator ENTER_INTERP = new DecelerateInterpolator(1.8f);
    static final TimeInterpolator PRESS_DOWN_INTERP = new DecelerateInterpolator(1.5f);
    static final TimeInterpolator SPRING_UP_INTERP = new OvershootInterpolator(1.6f);

    private static final Pattern INLINE_TOKEN = Pattern.compile(
            "(`[^`\\n]+`|\\*\\*[^*\\n]+\\*\\*|@[a-z][a-z0-9_-]*)",
            Pattern.CASE_INSENSITIVE
    );
    private static final Pattern HEADING_LINE = Pattern.compile("^(#{1,6})\\s+(.+)$");
    private static final Pattern LIST_LINE = Pattern.compile("^(\\d+[.)]|[-*•])\\s+(.+)$");

    static int dp(Context ctx, float value) {
        return Math.round(ctx.getResources().getDisplayMetrics().density * value);
    }

    static GradientDrawable roundRect(Context ctx, int fillColor, int strokeColor, float radiusDp, float strokeDp) {
        GradientDrawable gd = new GradientDrawable();
        gd.setShape(GradientDrawable.RECTANGLE);
        gd.setColor(fillColor);
        gd.setCornerRadius(dp(ctx, radiusDp));
        if (strokeDp > 0 && strokeColor != 0) {
            gd.setStroke(Math.max(1, dp(ctx, strokeDp)), strokeColor);
        }
        return gd;
    }

    static GradientDrawable gradientRect(Context ctx, int startColor, int endColor,
                                         GradientDrawable.Orientation orientation,
                                         int strokeColor, float radiusDp, float strokeDp) {
        GradientDrawable gd = new GradientDrawable(orientation, new int[]{startColor, endColor});
        gd.setShape(GradientDrawable.RECTANGLE);
        gd.setCornerRadius(dp(ctx, radiusDp));
        if (strokeDp > 0 && strokeColor != 0) {
            gd.setStroke(Math.max(1, dp(ctx, strokeDp)), strokeColor);
        }
        return gd;
    }

    static Drawable nebulaDrawable(Context ctx, float radiusDp) {
        GradientDrawable content = gradientRect(ctx, NEBULA_START, NEBULA_END,
                GradientDrawable.Orientation.TL_BR, 0xFF9179FF, radiusDp, 0.8f);
        GradientDrawable mask = roundRect(ctx, Color.WHITE, 0, radiusDp, 0);
        return new RippleDrawable(ColorStateList.valueOf(0x40FFFFFF), content, mask);
    }

    static Drawable rippleCard(Context ctx, int fillColor, int strokeColor, float radiusDp, float strokeDp) {
        GradientDrawable content = roundRect(ctx, fillColor, strokeColor, radiusDp, strokeDp);
        GradientDrawable mask = roundRect(ctx, Color.WHITE, 0, radiusDp, 0);
        return new RippleDrawable(ColorStateList.valueOf(0x337C5CFF), content, mask);
    }

    static TextView nebulaButton(Context ctx, String label, float radiusDp) {
        TextView tv = new TextView(ctx);
        tv.setText(label);
        tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
        tv.setTextColor(BUBBLE_TEXT);
        tv.setTypeface(Typeface.DEFAULT_BOLD);
        tv.setGravity(Gravity.CENTER);
        tv.setSingleLine(true);
        tv.setPadding(dp(ctx, 16), dp(ctx, 9), dp(ctx, 16), dp(ctx, 9));
        tv.setBackground(nebulaDrawable(ctx, radiusDp));
        tv.setClickable(true);
        tv.setFocusable(true);
        attachTouchSpring(tv);
        return tv;
    }

    static TextView pillButton(Context ctx, String label, int fillColor, int strokeColor, int textColor, float radiusDp) {
        TextView tv = new TextView(ctx);
        tv.setText(label);
        tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
        tv.setTextColor(textColor);
        tv.setTypeface(Typeface.DEFAULT_BOLD);
        tv.setGravity(Gravity.CENTER);
        tv.setSingleLine(true);
        tv.setPadding(dp(ctx, 13), dp(ctx, 7.5f), dp(ctx, 13), dp(ctx, 7.5f));
        tv.setBackground(rippleCard(ctx, fillColor, strokeColor, radiusDp, strokeColor == 0 ? 0 : 1f));
        tv.setClickable(true);
        tv.setFocusable(true);
        attachTouchSpring(tv);
        return tv;
    }

    static EditText styledInput(Context ctx, String hintText) {
        EditText et = new EditText(ctx);
        et.setHint(hintText);
        et.setHintTextColor(TEXT_MUTED);
        et.setTextColor(TEXT_PRIMARY);
        et.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14.5f);
        et.setPadding(dp(ctx, 13), dp(ctx, 10), dp(ctx, 13), dp(ctx, 10));
        et.setBackground(roundRect(ctx, PANEL_SECONDARY, BORDER, 12f, 1f));
        return et;
    }

    static TextView makeBadge(Context ctx, String label, int bgColor, int strokeColor, int textColor) {
        TextView tv = new TextView(ctx);
        tv.setText(label);
        tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11f);
        tv.setTextColor(textColor);
        tv.setTypeface(Typeface.DEFAULT_BOLD);
        tv.setSingleLine(true);
        tv.setPadding(dp(ctx, 8), dp(ctx, 3), dp(ctx, 8), dp(ctx, 3));
        tv.setBackground(roundRect(ctx, bgColor, strokeColor, 999f, strokeColor == 0 ? 0 : 1f));
        return tv;
    }

    static View divider(Context ctx, int color, boolean vertical) {
        View v = new View(ctx);
        v.setBackgroundColor(color);
        if (vertical) {
            v.setLayoutParams(new LinearLayout.LayoutParams(Math.max(1, dp(ctx, 1)), LinearLayout.LayoutParams.MATCH_PARENT));
        } else {
            v.setLayoutParams(new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, Math.max(1, dp(ctx, 1))));
        }
        return v;
    }

    static View statusDot(Context ctx, int color, float sizeDp) {
        View dot = new View(ctx);
        int px = dp(ctx, sizeDp);
        dot.setLayoutParams(new LinearLayout.LayoutParams(px, px));
        GradientDrawable gd = new GradientDrawable();
        gd.setShape(GradientDrawable.OVAL);
        gd.setColor(color);
        dot.setBackground(gd);
        return dot;
    }

    // 3. 丝滑原生 UI 动效与真 3D 触控倾角辅助器
    static void attachTilt3D(final View view) {
        float density = view.getResources().getDisplayMetrics().density;
        view.setCameraDistance(5200f * density);
        view.setOnTouchListener((v, event) -> {
            if (!v.isEnabled()) return false;
            int action = event.getActionMasked();
            if (action == MotionEvent.ACTION_DOWN || action == MotionEvent.ACTION_MOVE) {
                float w = Math.max(1f, v.getWidth());
                float h = Math.max(1f, v.getHeight());
                float nx = Math.max(-1f, Math.min(1f, (event.getX() / w - 0.5f) * 2f));
                float ny = Math.max(-1f, Math.min(1f, (event.getY() / h - 0.5f) * 2f));
                v.animate().cancel();
                v.animate()
                        .rotationY(nx * 8.5f)
                        .rotationX(-ny * 8.5f)
                        .scaleX(0.965f)
                        .scaleY(0.965f)
                        .translationZ(dp(v.getContext(), 6f))
                        .setDuration(action == MotionEvent.ACTION_DOWN ? 95L : 45L)
                        .setInterpolator(PRESS_DOWN_INTERP)
                        .start();
            } else if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
                v.animate().cancel();
                v.animate()
                        .rotationX(0f)
                        .rotationY(0f)
                        .scaleX(1f)
                        .scaleY(1f)
                        .translationZ(0f)
                        .setDuration(220L)
                        .setInterpolator(SPRING_UP_INTERP)
                        .start();
            }
            return false;
        });
    }

    static void attachTouchSpring(final View view) {
        view.setOnTouchListener((v, event) -> {
            if (!v.isEnabled()) return false;
            int action = event.getActionMasked();
            if (action == MotionEvent.ACTION_DOWN) {
                v.animate().cancel();
                v.animate()
                        .scaleX(0.96f)
                        .scaleY(0.96f)
                        .setDuration(100L)
                        .setInterpolator(PRESS_DOWN_INTERP)
                        .start();
            } else if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
                v.animate().cancel();
                v.animate()
                        .scaleX(1f)
                        .scaleY(1f)
                        .setDuration(180L)
                        .setInterpolator(SPRING_UP_INTERP)
                        .start();
            }
            return false;
        });
    }

    static void animateEntrance(View view, int staggerOrder) {
        float offsetPx = dp(view.getContext(), 24f);
        view.setAlpha(0f);
        view.setTranslationY(offsetPx);
        long delay = Math.min(Math.max(0, staggerOrder) * 28L, 168L);
        view.animate()
                .alpha(1f)
                .translationY(0f)
                .setStartDelay(delay)
                .setDuration(220L)
                .setInterpolator(ENTER_INTERP)
                .start();
    }

    static void slideHorizontal(final View panel, final View scrim, boolean open, float closedTranslationX) {
        panel.animate().cancel();
        if (scrim != null) scrim.animate().cancel();
        if (open) {
            if (panel.getVisibility() != View.VISIBLE) {
                panel.setVisibility(View.VISIBLE);
                panel.setTranslationX(closedTranslationX);
                panel.setAlpha(0.4f);
            }
            panel.animate()
                    .translationX(0f)
                    .alpha(1f)
                    .setDuration(240L)
                    .setInterpolator(ENTER_INTERP)
                    .withEndAction(null)
                    .start();
            if (scrim != null) {
                if (scrim.getVisibility() != View.VISIBLE) {
                    scrim.setVisibility(View.VISIBLE);
                    scrim.setAlpha(0f);
                }
                scrim.animate().alpha(1f).setDuration(220L).withEndAction(null).start();
            }
        } else {
            if (panel.getVisibility() != View.VISIBLE) {
                if (scrim != null) scrim.setVisibility(View.GONE);
                return;
            }
            panel.animate()
                    .translationX(closedTranslationX)
                    .alpha(0f)
                    .setDuration(190L)
                    .setInterpolator(PRESS_DOWN_INTERP)
                    .withEndAction(() -> {
                        panel.setVisibility(View.GONE);
                        panel.setTranslationX(0f);
                        panel.setAlpha(1f);
                    })
                    .start();
            if (scrim != null && scrim.getVisibility() == View.VISIBLE) {
                scrim.animate()
                        .alpha(0f)
                        .setDuration(180L)
                        .withEndAction(() -> scrim.setVisibility(View.GONE))
                        .start();
            }
        }
    }

    /**
     * 将消息或交付成稿的 Markdown 文本渲染为纯原生深空风格视图树。
     */
    static void renderMarkdown(Context ctx, LinearLayout target, String rawText, boolean isUserBubble,
                               Map<String, Models.RoleItem> roleMap) {
        target.removeAllViews();
        String text = rawText == null ? "" : rawText.trim();
        if (text.isEmpty()) return;

        int baseColor = isUserBubble ? BUBBLE_TEXT : TEXT_PRIMARY;
        if (isUserBubble) {
            TextView tv = makeBodyText(ctx, formatInline(text, true, roleMap), baseColor, 15f);
            target.addView(tv);
            return;
        }

        String[] parts = text.split("```", -1);
        for (int i = 0; i < parts.length; i++) {
            String chunk = parts[i];
            if (i % 2 == 1) {
                String code = chunk;
                String langLabel = "代码";
                int nl = code.indexOf('\n');
                if (nl >= 0) {
                    String firstLine = code.substring(0, nl).trim();
                    if (firstLine.length() <= 24 && !firstLine.contains(" ")) {
                        if (!firstLine.isEmpty()) langLabel = firstLine.toUpperCase(Locale.ROOT);
                        code = code.substring(nl + 1);
                    }
                }
                final String finalCode = trimTrailingNewlines(code);
                LinearLayout codeBox = new LinearLayout(ctx);
                codeBox.setOrientation(LinearLayout.VERTICAL);
                codeBox.setBackground(roundRect(ctx, CODE_BG, BORDER, 10f, 1f));
                LinearLayout.LayoutParams hlp = new LinearLayout.LayoutParams(
                        LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
                if (target.getChildCount() > 0) hlp.topMargin = dp(ctx, 8);

                LinearLayout headBar = new LinearLayout(ctx);
                headBar.setGravity(Gravity.CENTER_VERTICAL);
                headBar.setBackgroundColor(0xFF101733);
                headBar.setPadding(dp(ctx, 11), dp(ctx, 5), dp(ctx, 8), dp(ctx, 5));
                TextView langTv = new TextView(ctx);
                langTv.setText(langLabel);
                langTv.setTypeface(Typeface.MONOSPACE);
                langTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 10.5f);
                langTv.setTextColor(TEXT_MUTED);
                headBar.addView(langTv, new LinearLayout.LayoutParams(0, -2, 1f));

                final TextView copyBtn = pillButton(ctx, "📋 复制代码", 0xFF18224A, 0xFF2F3F7A, TEXT_SECONDARY, 8f);
                copyBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11f);
                copyBtn.setPadding(dp(ctx, 8), dp(ctx, 3), dp(ctx, 8), dp(ctx, 3));
                copyBtn.setOnClickListener(v -> {
                    android.content.ClipboardManager cm = (android.content.ClipboardManager) ctx.getSystemService(Context.CLIPBOARD_SERVICE);
                    if (cm != null) {
                        cm.setPrimaryClip(android.content.ClipData.newPlainText("code", finalCode));
                    }
                    copyBtn.setText("✓ 已复制");
                    copyBtn.setTextColor(CELESTIAL);
                    copyBtn.postDelayed(() -> {
                        copyBtn.setText("📋 复制代码");
                        copyBtn.setTextColor(TEXT_SECONDARY);
                    }, 1500L);
                });
                headBar.addView(copyBtn);
                codeBox.addView(headBar);

                HorizontalScrollView hsv = new HorizontalScrollView(ctx);
                hsv.setHorizontalScrollBarEnabled(true);
                TextView codeTv = new TextView(ctx);
                codeTv.setText(finalCode);
                codeTv.setTypeface(Typeface.MONOSPACE);
                codeTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
                codeTv.setTextColor(0xFFDCE4FF);
                codeTv.setLineSpacing(dp(ctx, 3), 1f);
                codeTv.setPadding(dp(ctx, 12), dp(ctx, 9), dp(ctx, 12), dp(ctx, 10));
                codeTv.setTextIsSelectable(true);
                hsv.addView(codeTv);
                codeBox.addView(hsv);
                target.addView(codeBox, hlp);
            } else {
                renderParagraphBlocks(ctx, target, chunk, baseColor, roleMap);
            }
        }
    }

    private static void renderParagraphBlocks(Context ctx, LinearLayout target, String block, int baseColor,
                                              Map<String, Models.RoleItem> roleMap) {
        String[] paragraphs = block.split("\\n\\s*\\n");
        for (String rawPara : paragraphs) {
            String para = rawPara.trim();
            if (para.isEmpty()) continue;
            String[] lines = para.split("\\n");
            for (int idx = 0; idx < lines.length; idx++) {
                String line = lines[idx].trim();
                if (line.isEmpty()) continue;
                Matcher hm = HEADING_LINE.matcher(line);
                if (hm.matches()) {
                    int level = hm.group(1).length();
                    TextView hTv = new TextView(ctx);
                    hTv.setText(formatInline(hm.group(2), false, roleMap));
                    hTv.setTextColor(0xFFF8FAFC);
                    hTv.setTypeface(Typeface.DEFAULT_BOLD);
                    hTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, level <= 2 ? 16.5f : 15f);
                    hTv.setTextIsSelectable(true);
                    LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                            LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
                    if (target.getChildCount() > 0) lp.topMargin = dp(ctx, 10);
                    target.addView(hTv, lp);
                    continue;
                }
                Matcher lm = LIST_LINE.matcher(line);
                if (lm.matches()) {
                    LinearLayout row = new LinearLayout(ctx);
                    row.setOrientation(LinearLayout.HORIZONTAL);
                    LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(
                            LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
                    if (target.getChildCount() > 0) rlp.topMargin = dp(ctx, 4);

                    String bulletRaw = lm.group(1);
                    String bullet = Character.isDigit(bulletRaw.charAt(0)) ? bulletRaw + " " : "✦  ";
                    TextView bTv = new TextView(ctx);
                    bTv.setText(bullet);
                    bTv.setTextColor(NEBULA_END);
                    bTv.setTypeface(Typeface.DEFAULT_BOLD);
                    bTv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
                    bTv.setPadding(dp(ctx, 2), 0, dp(ctx, 5), 0);

                    TextView cTv = makeBodyText(ctx, formatInline(lm.group(2), false, roleMap), baseColor, 14.5f);
                    LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f);
                    row.addView(bTv);
                    row.addView(cTv, clp);
                    target.addView(row, rlp);
                    continue;
                }

                StringBuilder normalBuf = new StringBuilder(line);
                while (idx + 1 < lines.length) {
                    String peek = lines[idx + 1].trim();
                    if (peek.isEmpty() || HEADING_LINE.matcher(peek).matches() || LIST_LINE.matcher(peek).matches()) {
                        break;
                    }
                    normalBuf.append('\n').append(lines[++idx].trim());
                }
                TextView pTv = makeBodyText(ctx, formatInline(normalBuf.toString(), false, roleMap), baseColor, 14.8f);
                LinearLayout.LayoutParams plp = new LinearLayout.LayoutParams(
                        LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
                if (target.getChildCount() > 0) plp.topMargin = dp(ctx, 6);
                target.addView(pTv, plp);
            }
        }
    }

    private static TextView makeBodyText(Context ctx, CharSequence text, int color, float sp) {
        TextView tv = new TextView(ctx);
        tv.setText(text);
        tv.setTextColor(color);
        tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, sp);
        tv.setLineSpacing(dp(ctx, 4), 1f);
        tv.setTextIsSelectable(true);
        return tv;
    }

    static CharSequence formatInline(String input, boolean isUserBubble, Map<String, Models.RoleItem> roleMap) {
        if (input == null || input.isEmpty()) return "";
        SpannableStringBuilder sb = new SpannableStringBuilder();
        Matcher m = INLINE_TOKEN.matcher(input);
        int last = 0;
        while (m.find()) {
            if (m.start() > last) {
                sb.append(input.substring(last, m.start()));
            }
            String tok = m.group(1);
            if (tok.startsWith("`") && tok.endsWith("`") && tok.length() >= 2) {
                int start = sb.length();
                sb.append(" ").append(tok.substring(1, tok.length() - 1)).append(" ");
                int end = sb.length();
                sb.setSpan(new TypefaceSpan("monospace"), start, end, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                sb.setSpan(new BackgroundColorSpan(isUserBubble ? 0x33070A16 : 0xFF0C132B),
                        start, end, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                sb.setSpan(new ForegroundColorSpan(isUserBubble ? 0xFFE0E7FF : CELESTIAL),
                        start, end, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
            } else if (tok.startsWith("**") && tok.endsWith("**") && tok.length() >= 4) {
                int start = sb.length();
                sb.append(tok.substring(2, tok.length() - 2));
                int end = sb.length();
                sb.setSpan(new StyleSpan(Typeface.BOLD), start, end, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
            } else if (tok.startsWith("@")) {
                String rid = tok.substring(1).toLowerCase(Locale.ROOT);
                Models.RoleItem role = roleMap != null ? roleMap.get(rid) : null;
                if (role != null) {
                    int start = sb.length();
                    sb.append("@").append(role.name);
                    int end = sb.length();
                    sb.setSpan(new StyleSpan(Typeface.BOLD), start, end, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                    sb.setSpan(new ForegroundColorSpan(isUserBubble ? 0xFFFDE68A : STARLIGHT_ROSE),
                            start, end, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                } else {
                    sb.append(tok);
                }
            } else {
                sb.append(tok);
            }
            last = m.end();
        }
        if (last < input.length()) {
            sb.append(input.substring(last));
        }
        return sb;
    }

    private static String trimTrailingNewlines(String s) {
        int end = s.length();
        while (end > 0 && (s.charAt(end - 1) == '\n' || s.charAt(end - 1) == '\r')) {
            end--;
        }
        return s.substring(0, end);
    }
}
