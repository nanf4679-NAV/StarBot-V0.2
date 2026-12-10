package app.agy.workbench;

import android.animation.ValueAnimator;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.RadialGradient;
import android.graphics.Shader;
import android.view.View;
import android.view.animation.LinearInterpolator;
import java.util.Random;

/**
 * 深邃神秘星空背景视图（StarfieldView）：
 * - 绘制 #090D1C -> #0D132B 深空渐变底与两团微弱星云柔光；
 * - 绘制 46 颗缓慢呼吸闪烁的微光星点（透明度 0.12 ~ 0.55），零 GC 丝滑动画。
 */
final class StarfieldView extends View {
    private static final int STAR_COUNT = 56;

    private final float[] sx = new float[STAR_COUNT];
    private final float[] sy = new float[STAR_COUNT];
    private final float[] sz = new float[STAR_COUNT];
    private final float[] sr = new float[STAR_COUNT];
    private final float[] phaseOffset = new float[STAR_COUNT];
    private final float[] speedMul = new float[STAR_COUNT];
    private final int[] starRgb = new int[STAR_COUNT];
    private float warpBoost = 0f;

    private final Paint bgPaint = new Paint();
    private final Paint nebulaPaintA = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint nebulaPaintB = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint starPaint = new Paint(Paint.ANTI_ALIAS_FLAG);

    private ValueAnimator animator;
    private float clockRad = 0f;
    private int cachedW = -1;
    private int cachedH = -1;

    StarfieldView(Context context) {
        super(context);
        Random rng = new Random(20261203L);
        int[] palette = new int[]{
                0xFFEEF2FF, // 星光白
                0xFFC4B5FD, // 星云淡紫
                0xFF93C5FD, // 星河冰蓝
                0xFFFDE68A, // 遥远星芒淡金
                0xFFA5B4FC  // 星辉靛蓝
        };
        for (int i = 0; i < STAR_COUNT; i++) {
            sx[i] = (rng.nextFloat() - 0.5f) * 2.0f;
            sy[i] = (rng.nextFloat() - 0.5f) * 2.0f;
            sz[i] = 0.20f + rng.nextFloat() * 0.80f;
            sr[i] = 0.90f + rng.nextFloat() * 1.75f;
            phaseOffset[i] = rng.nextFloat() * 6.283185f;
            speedMul[i] = 0.65f + rng.nextFloat() * 1.15f;
            starRgb[i] = palette[i % palette.length] & 0x00FFFFFF;
        }
        starPaint.setStyle(Paint.Style.FILL);
    }

    void triggerWarp() {
        warpBoost = Math.min(1.5f, warpBoost + 1.0f);
    }

    @Override
    protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        startTwinkle();
    }

    @Override
    protected void onDetachedFromWindow() {
        stopTwinkle();
        super.onDetachedFromWindow();
    }

    @Override
    protected void onWindowVisibilityChanged(int visibility) {
        super.onWindowVisibilityChanged(visibility);
        if (visibility == VISIBLE) {
            startTwinkle();
        } else {
            stopTwinkle();
        }
    }

    private void startTwinkle() {
        if (animator != null && animator.isRunning()) return;
        if (animator == null) {
            animator = ValueAnimator.ofFloat(0f, 62.83185f);
            animator.setDuration(42000L);
            animator.setRepeatCount(ValueAnimator.INFINITE);
            animator.setInterpolator(new LinearInterpolator());
            animator.addUpdateListener(a -> {
                clockRad = (Float) a.getAnimatedValue();
                postInvalidateOnAnimation();
            });
        }
        animator.start();
    }

    private void stopTwinkle() {
        if (animator != null) {
            animator.cancel();
        }
    }

    @Override
    protected void onSizeChanged(int w, int h, int oldw, int oldh) {
        super.onSizeChanged(w, h, oldw, oldh);
        if (w <= 0 || h <= 0) return;
        if (w == cachedW && h == cachedH) return;
        cachedW = w;
        cachedH = h;

        bgPaint.setShader(new LinearGradient(
                0f, 0f, w * 0.35f, h,
                StudioTheme.STAGE_TOP, StudioTheme.STAGE_BOTTOM,
                Shader.TileMode.CLAMP
        ));

        float rA = Math.max(w, h) * 0.48f;
        nebulaPaintA.setShader(new RadialGradient(
                w * 0.78f, h * 0.18f, rA,
                new int[]{0x247C5CFF, 0x0E5B4CF5, 0x00090D1C},
                new float[]{0f, 0.55f, 1f},
                Shader.TileMode.CLAMP
        ));

        float rB = Math.max(w, h) * 0.45f;
        nebulaPaintB.setShader(new RadialGradient(
                w * 0.20f, h * 0.82f, rB,
                new int[]{0x1D38BDF8, 0x0A5B8DEF, 0x000D132B},
                new float[]{0f, 0.55f, 1f},
                Shader.TileMode.CLAMP
        ));
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        int w = getWidth();
        int h = getHeight();
        if (w <= 0 || h <= 0) return;

        canvas.drawRect(0f, 0f, w, h, bgPaint);
        canvas.drawRect(0f, 0f, w, h, nebulaPaintA);
        canvas.drawRect(0f, 0f, w, h, nebulaPaintB);

        float density = getResources().getDisplayMetrics().density;
        float halfW = w * 0.5f;
        float halfH = h * 0.5f;
        float dz = 0.0011f + warpBoost * 0.012f;
        warpBoost *= 0.93f;
        if (warpBoost < 0.005f) warpBoost = 0f;

        for (int i = 0; i < STAR_COUNT; i++) {
            sz[i] -= dz;
            if (sz[i] < 0.16f) sz[i] = 1.0f;
            float depthScale = 0.45f + (0.55f / sz[i]) * 0.42f;
            float cx = halfW + sx[i] * halfW * 0.92f * depthScale;
            float cy = halfH + sy[i] * halfH * 0.92f * depthScale;
            float radius = sr[i] * density * (0.65f + (1.0f - sz[i]) * 0.90f);

            float wave = 0.5f + 0.5f * (float) Math.sin(clockRad * speedMul[i] + phaseOffset[i]);
            float proximity = 0.45f + (1.0f - sz[i]) * 0.55f;
            float alphaNorm = Math.min(0.88f, (0.16f + wave * 0.48f) * proximity + warpBoost * 0.20f);
            int alpha = Math.round(alphaNorm * 255f);

            if (radius > 2.2f * density) {
                int haloAlpha = Math.max(10, alpha / 4);
                starPaint.setColor((haloAlpha << 24) | starRgb[i]);
                canvas.drawCircle(cx, cy, radius * 2.2f, starPaint);
            }
            starPaint.setColor((alpha << 24) | starRgb[i]);
            canvas.drawCircle(cx, cy, radius, starPaint);
        }
    }
}
