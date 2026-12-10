package app.agy.workbench;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Typeface;
import android.view.View;

/**
 * 深渊星轨栏（Nav Rail）与顶栏使用的纯 Canvas 矢量图标控件（零绿色，星云紫蓝高光）。
 */
final class NavIconView extends View {
    static final int KIND_BRAND = 0;
    static final int KIND_CHAT = 1;
    static final int KIND_TASKS = 2;
    static final int KIND_VOICE = 3;
    static final int KIND_LINK = 4;
    static final int KIND_DRAWER = 5;

    private final int kind;
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint badgePaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint badgeTextPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF rect = new RectF();
    private final Path path = new Path();

    private boolean active = false;
    private int badgeCount = 0;
    private boolean badgeWarning = false;

    NavIconView(Context context, int kind) {
        super(context);
        this.kind = kind;
        paint.setStrokeCap(Paint.Cap.ROUND);
        paint.setStrokeJoin(Paint.Join.ROUND);
        badgeTextPaint.setColor(0xFFFFFFFF);
        badgeTextPaint.setTextAlign(Paint.Align.CENTER);
        badgeTextPaint.setTypeface(Typeface.DEFAULT_BOLD);
        StudioTheme.attachTouchSpring(this);
    }

    void setActive(boolean active) {
        if (this.active != active) {
            this.active = active;
            invalidate();
        }
    }

    void setBadge(int count, boolean warning) {
        if (this.badgeCount != count || this.badgeWarning != warning) {
            this.badgeCount = count;
            this.badgeWarning = warning;
            invalidate();
        }
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        float w = getWidth();
        float h = getHeight();
        if (w <= 0 || h <= 0) return;

        if (kind == KIND_BRAND) {
            drawBrand(canvas, w, h);
            return;
        }

        if (active && kind != KIND_DRAWER) {
            paint.setStyle(Paint.Style.FILL);
            paint.setColor(StudioTheme.NAV_ACTIVE);
            rect.set(w * 0.08f, h * 0.08f, w * 0.92f, h * 0.92f);
            float rad = Math.min(w, h) * 0.28f;
            canvas.drawRoundRect(rect, rad, rad, paint);

            // 左侧星云紫激活指示条 #7C5CFF
            paint.setColor(StudioTheme.NEBULA_END);
            rect.set(0f, h * 0.24f, StudioTheme.dp(getContext(), 3.2f), h * 0.76f);
            canvas.drawRoundRect(rect, 4f, 4f, paint);
        }

        float size = Math.min(w, h);
        canvas.save();
        canvas.translate((w - size) * 0.5f, (h - size) * 0.5f);
        float s = size / 48f;
        canvas.scale(s, s);

        paint.setStyle(Paint.Style.STROKE);
        paint.setStrokeWidth(2.4f);
        if (kind == KIND_DRAWER) {
            paint.setColor(StudioTheme.TEXT_PRIMARY);
        } else {
            paint.setColor(active ? StudioTheme.TEXT_PRIMARY : StudioTheme.TEXT_SECONDARY);
        }

        switch (kind) {
            case KIND_CHAT:
                rect.set(13f, 14f, 35f, 30f);
                canvas.drawRoundRect(rect, 5f, 5f, paint);
                path.reset();
                path.moveTo(19f, 30f);
                path.lineTo(16f, 35f);
                path.lineTo(24f, 30f);
                canvas.drawPath(path, paint);
                canvas.drawLine(18.5f, 20.5f, 29.5f, 20.5f, paint);
                canvas.drawLine(18.5f, 24.8f, 26f, 24.8f, paint);
                break;
            case KIND_TASKS:
                rect.set(14f, 13f, 34f, 35f);
                canvas.drawRoundRect(rect, 4.5f, 4.5f, paint);
                canvas.drawLine(19f, 20f, 29f, 20f, paint);
                canvas.drawLine(19f, 25f, 29f, 25f, paint);
                canvas.drawLine(19f, 30f, 25f, 30f, paint);
                break;
            case KIND_VOICE:
                paint.setColor(active ? StudioTheme.CELESTIAL : 0xFF7DD3FC);
                canvas.drawLine(15f, 22f, 15f, 26f, paint);
                canvas.drawLine(19.5f, 17f, 19.5f, 31f, paint);
                canvas.drawLine(24f, 13f, 24f, 35f, paint);
                canvas.drawLine(28.5f, 17f, 28.5f, 31f, paint);
                canvas.drawLine(33f, 21f, 33f, 27f, paint);
                break;
            case KIND_LINK:
                canvas.drawCircle(19f, 24f, 5.2f, paint);
                canvas.drawCircle(29f, 24f, 5.2f, paint);
                canvas.drawLine(22f, 24f, 26f, 24f, paint);
                break;
            case KIND_DRAWER:
                rect.set(12f, 13f, 36f, 35f);
                canvas.drawRoundRect(rect, 4.5f, 4.5f, paint);
                canvas.drawLine(27f, 13f, 27f, 35f, paint);
                break;
        }

        if (badgeCount > 0) {
            badgePaint.setStyle(Paint.Style.FILL);
            badgePaint.setColor(badgeWarning ? StudioTheme.STARLIGHT_GOLD : StudioTheme.NEBULA_END);
            rect.set(27f, 9f, 40f, 20f);
            canvas.drawRoundRect(rect, 6f, 6f, badgePaint);
            badgeTextPaint.setTextSize(8.2f);
            String txt = badgeCount > 9 ? "9+" : String.valueOf(badgeCount);
            canvas.drawText(txt, 33.5f, 17.2f, badgeTextPaint);
        }
        canvas.restore();
    }

    private void drawBrand(Canvas canvas, float w, float h) {
        float size = Math.min(w, h);
        canvas.save();
        canvas.translate((w - size) * 0.5f, (h - size) * 0.5f);
        float s = size / 64f;
        canvas.scale(s, s);

        paint.setStyle(Paint.Style.FILL);
        paint.setColor(0xFF151D3B);
        rect.set(4f, 4f, 60f, 60f);
        canvas.drawRoundRect(rect, 16f, 16f, paint);

        paint.setStyle(Paint.Style.STROKE);
        paint.setStrokeWidth(1.5f);
        paint.setColor(0xFF36488E);
        canvas.drawRoundRect(rect, 16f, 16f, paint);

        paint.setStyle(Paint.Style.FILL);
        paint.setColor(0xFF7C5CFF);
        rect.set(15f, 16f, 33f, 30f);
        canvas.drawRoundRect(rect, 4f, 4f, paint);

        paint.setColor(0xFF38BDF8);
        rect.set(36f, 16f, 49f, 30f);
        canvas.drawRoundRect(rect, 4f, 4f, paint);

        paint.setColor(0xFFC084FC);
        rect.set(15f, 34f, 28f, 48f);
        canvas.drawRoundRect(rect, 4f, 4f, paint);

        paint.setColor(0xFF5B4CF5);
        rect.set(31f, 34f, 49f, 48f);
        canvas.drawRoundRect(rect, 4f, 4f, paint);

        // 右上星芒四芒星
        paint.setColor(0xFFFCD34D);
        path.reset();
        path.moveTo(49f, 9f);
        path.lineTo(50.3f, 12.2f);
        path.lineTo(53.5f, 13.5f);
        path.lineTo(50.3f, 14.8f);
        path.lineTo(49f, 18f);
        path.lineTo(47.7f, 14.8f);
        path.lineTo(44.5f, 13.5f);
        path.lineTo(47.7f, 12.2f);
        path.close();
        canvas.drawPath(path, paint);

        canvas.restore();
    }
}
