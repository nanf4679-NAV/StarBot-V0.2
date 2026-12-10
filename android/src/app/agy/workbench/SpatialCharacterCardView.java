package app.agy.workbench;

import android.animation.ValueAnimator;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.RadialGradient;
import android.graphics.Shader;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.animation.LinearInterpolator;
import android.widget.FrameLayout;
import android.widget.TextView;

/**
 * 极简高级空间玻璃 2.5D 活角色立体卡（100% 纯原生 Android View / Canvas）。
 * 四层错位视差：深层星云极光轨（慢速反向） + 中景旋转光环底座 + 前景高清活角色（快速随手指倾角漂浮）
 * + 表层冷白镜面玻璃高光折射；按压滑动 2.5D 立体倾斜，轻点触发温柔弹跳与光环涟漪。
 */
final class SpatialCharacterCardView extends FrameLayout {
    private final SpatialBackdropLayer backdropLayer;
    private final FrameLayout heroWrap;
    private final AvatarView avatarView;
    private final TextView tagPill;
    private final View sheenView;
    private final ValueAnimator breatheAnim;

    private float targetNx = 0f, targetNy = 0f;
    private float curNx = 0f, curNy = 0f;
    private float pokeEnergy = 0f;
    private float clock = 0f;
    private float downX, downY;
    private int accentColor = 0xFF7C5CFF;
    private Runnable onPoke;

    SpatialCharacterCardView(Context context, String roleKey, String displayName, String roleTag, boolean compact) {
        super(context);
        float density = context.getResources().getDisplayMetrics().density;
        setCameraDistance(5600f * density);
        setClipChildren(true);
        setClipToOutline(true);

        accentColor = resolveAccent(roleKey);
        GradientDrawable bg = new GradientDrawable(
                GradientDrawable.Orientation.TL_BR,
                new int[]{0xCC131B3A, 0xB80D122A, 0xC4111532}
        );
        bg.setCornerRadius(StudioTheme.dp(context, compact ? 22f : 26f));
        bg.setStroke(Math.max(1, StudioTheme.dp(context, 1.1f)), 0x42DCEBFF);
        setBackground(bg);

        // Layer 0 & 1: 背景极光、虚线星轨、旋转折射环与涟漪层
        backdropLayer = new SpatialBackdropLayer(context, accentColor, compact);
        addView(backdropLayer, new LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        // Layer 2: 前景活角色主体
        int avSize = StudioTheme.dp(context, compact ? 64f : 82f);
        int haloSize = avSize + StudioTheme.dp(context, 10f);
        heroWrap = new FrameLayout(context);
        GradientDrawable haloBg = new GradientDrawable();
        haloBg.setColor(0x28FFFFFF);
        haloBg.setCornerRadius(haloSize * 0.34f);
        haloBg.setStroke(Math.max(1, StudioTheme.dp(context, 1.3f)), 0x6EE0ECFF);
        heroWrap.setBackground(haloBg);

        avatarView = new AvatarView(context);
        avatarView.setArtKey(roleKey);
        heroWrap.addView(avatarView, new LayoutParams(avSize, avSize, Gravity.CENTER));

        LayoutParams hlp = new LayoutParams(haloSize, haloSize, Gravity.CENTER);
        if (!compact) hlp.bottomMargin = StudioTheme.dp(context, 14f);
        addView(heroWrap, hlp);

        // 底部极简名牌微胶囊
        tagPill = new TextView(context);
        tagPill.setText((roleTag == null || roleTag.isEmpty()) ? displayName : (displayName + " · " + roleTag));
        tagPill.setTextColor(StudioTheme.TEXT_SECONDARY);
        tagPill.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.2f);
        tagPill.setTypeface(Typeface.DEFAULT_BOLD);
        tagPill.setPadding(StudioTheme.dp(context, 11), StudioTheme.dp(context, 3),
                StudioTheme.dp(context, 11), StudioTheme.dp(context, 3));
        tagPill.setBackground(StudioTheme.roundRect(context, 0x940C1228, 0x38DCEBFF, 999f, 1f));
        LayoutParams tlp = new LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL);
        tlp.bottomMargin = StudioTheme.dp(context, 12);
        if (compact) tagPill.setVisibility(GONE);
        addView(tagPill, tlp);

        // Layer 3: 顶部玻璃冷光折射扫光层
        sheenView = new View(context);
        GradientDrawable sheen = new GradientDrawable(
                GradientDrawable.Orientation.TL_BR,
                new int[]{0x28F0F8FF, 0x0AFFFFFF, 0x00000000}
        );
        sheen.setCornerRadius(StudioTheme.dp(context, compact ? 22f : 26f));
        sheenView.setBackground(sheen);
        addView(sheenView, new LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        setClickable(true);

        breatheAnim = ValueAnimator.ofFloat(0f, 1f);
        breatheAnim.setDuration(1000L);
        breatheAnim.setRepeatCount(ValueAnimator.INFINITE);
        breatheAnim.setInterpolator(new LinearInterpolator());
        breatheAnim.addUpdateListener(a -> stepPhysics());
    }

    void setOnPokeListener(Runnable r) {
        this.onPoke = r;
    }

    void bindRole(Models.RoleItem role, String fallbackKey) {
        if (role != null) {
            avatarView.setRole(role);
            accentColor = resolveAccent(role.id);
        } else {
            avatarView.setArtKey(fallbackKey);
            accentColor = resolveAccent(fallbackKey);
        }
        backdropLayer.setAccent(accentColor);
    }

    void poke() {
        pokeEnergy = 1.0f;
    }

    @Override
    protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        if (!breatheAnim.isRunning()) breatheAnim.start();
    }

    @Override
    protected void onDetachedFromWindow() {
        breatheAnim.cancel();
        super.onDetachedFromWindow();
    }

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        int action = event.getActionMasked();
        float w = Math.max(1f, getWidth());
        float h = Math.max(1f, getHeight());
        if (action == MotionEvent.ACTION_DOWN) {
            downX = event.getX();
            downY = event.getY();
            targetNx = Math.max(-1f, Math.min(1f, (event.getX() / w - 0.5f) * 2f));
            targetNy = Math.max(-1f, Math.min(1f, (event.getY() / h - 0.5f) * 2f));
            animate().scaleX(0.975f).scaleY(0.975f).setDuration(90L).start();
            return true;
        } else if (action == MotionEvent.ACTION_MOVE) {
            targetNx = Math.max(-1f, Math.min(1f, (event.getX() / w - 0.5f) * 2f));
            targetNy = Math.max(-1f, Math.min(1f, (event.getY() / h - 0.5f) * 2f));
            return true;
        } else if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
            targetNx = 0f;
            targetNy = 0f;
            animate().scaleX(1f).scaleY(1f).setDuration(220L).setInterpolator(StudioTheme.SPRING_UP_INTERP).start();
            float dist = (float) Math.hypot(event.getX() - downX, event.getY() - downY);
            if (action == MotionEvent.ACTION_UP && dist < StudioTheme.dp(getContext(), 14)) {
                poke();
                if (onPoke != null) onPoke.run();
            }
            return true;
        }
        return super.onTouchEvent(event);
    }

    private void stepPhysics() {
        clock += 0.042f;
        curNx += (targetNx - curNx) * 0.14f;
        curNy += (targetNy - curNy) * 0.14f;

        // 硬件 3D 卡面微倾角
        setRotationY(curNx * 8.5f);
        setRotationX(-curNy * 6.5f);

        // 前景活角色独立快速视差 + 呼吸漂浮 + 戳一戳阻尼弹跳
        float d = getResources().getDisplayMetrics().density;
        float breathe = (float) Math.sin(clock * 1.15f) * 3.0f * d;
        float lift = (float) Math.sin(pokeEnergy * Math.PI) * -7.0f * d;
        heroWrap.setTranslationX(curNx * 11f * d);
        heroWrap.setTranslationY(curNy * 7.5f * d + breathe + lift);
        heroWrap.setRotation(curNx * 6f + (float) Math.sin(pokeEnergy * Math.PI * 2f) * 5f * pokeEnergy);
        float bounce = 1f + (float) Math.sin(pokeEnergy * Math.PI) * 0.08f;
        heroWrap.setScaleX(bounce);
        heroWrap.setScaleY(bounce);

        backdropLayer.updateState(curNx, curNy, clock, pokeEnergy);

        if (pokeEnergy > 0.01f) {
            pokeEnergy *= 0.91f;
            if (pokeEnergy < 0.01f) pokeEnergy = 0f;
        }
    }

    private static int resolveAccent(String key) {
        String k = key == null ? "lead" : key.toLowerCase();
        if (k.startsWith("role:")) k = k.substring(5);
        if (k.startsWith("group:")) k = "group";
        if ("pal".equals(k) || "voice".equals(k) || "planner".equals(k)) return 0xFF38BDF8;
        if ("writer".equals(k)) return 0xFFFBBF24;
        if ("companion".equals(k)) return 0xFFF472B6;
        if ("companion2".equals(k) || "spark".equals(k)) return 0xFFC084FC;
        if ("builder".equals(k) || "group".equals(k)) return 0xFFA78BFA;
        if ("research".equals(k)) return 0xFF818CF8;
        if ("verifier".equals(k)) return 0xFF93C5FD;
        return 0xFFFB923C;
    }

    private static final class SpatialBackdropLayer extends View {
        private final Paint glowPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint ringPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint dotPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final boolean compact;
        private int accent;
        private float nx, ny, clock, poke;

        SpatialBackdropLayer(Context context, int accent, boolean compact) {
            super(context);
            this.accent = accent;
            this.compact = compact;
            ringPaint.setStyle(Paint.Style.STROKE);
            dotPaint.setStyle(Paint.Style.FILL);
        }

        void setAccent(int nextAccent) {
            this.accent = nextAccent;
            invalidate();
        }

        void updateState(float nx, float ny, float clock, float poke) {
            this.nx = nx;
            this.ny = ny;
            this.clock = clock;
            this.poke = poke;
            postInvalidateOnAnimation();
        }

        @Override
        protected void onDraw(Canvas canvas) {
            super.onDraw(canvas);
            float w = getWidth();
            float h = getHeight();
            if (w <= 0 || h <= 0) return;

            float d = getResources().getDisplayMetrics().density;
            float cx = w * 0.5f - nx * 6f * d;
            float cy = h * 0.5f - (compact ? 0f : 14f * d) - ny * 4.5f * d;
            float baseR = Math.min(w, h) * (compact ? 0.36f : 0.37f);

            // 极克制柔和极光底晕
            glowPaint.setShader(new RadialGradient(
                    cx, cy, baseR * 1.9f,
                    new int[]{(0x42 << 24) | (accent & 0xFFFFFF), 0x00000000},
                    new float[]{0f, 1f},
                    Shader.TileMode.CLAMP
            ));
            canvas.drawCircle(cx, cy, baseR * 1.9f, glowPaint);

            // 外圈细腻刻度轨道
            ringPaint.setStrokeWidth(1.0f * d);
            ringPaint.setColor(0x28B4C8FF);
            canvas.drawCircle(cx, cy, baseR * 1.35f, ringPaint);

            // 中景旋转光环 + 绕轨高光微星
            float mcx = w * 0.5f + nx * 4f * d;
            float mcy = h * 0.5f - (compact ? 0f : 14f * d) + ny * 3f * d;
            float mr = baseR * 1.12f;
            ringPaint.setStrokeWidth(1.2f * d);
            ringPaint.setColor((0x48 << 24) | (accent & 0xFFFFFF));
            canvas.drawCircle(mcx, mcy, mr, ringPaint);

            float ang = clock * (0.45f + poke * 1.8f);
            dotPaint.setColor(accent);
            canvas.drawCircle(mcx + (float) Math.cos(ang) * mr, mcy + (float) Math.sin(ang) * mr, 3.0f * d, dotPaint);

            // 戳一戳玻璃折射涟漪
            if (poke > 0.02f) {
                int pa = Math.min(200, Math.round(poke * 195f));
                ringPaint.setStrokeWidth(1.6f * d);
                ringPaint.setColor((pa << 24) | (accent & 0xFFFFFF));
                canvas.drawCircle(mcx, mcy, baseR * (0.95f + (1f - poke) * 0.75f), ringPaint);
            }
        }
    }
}
